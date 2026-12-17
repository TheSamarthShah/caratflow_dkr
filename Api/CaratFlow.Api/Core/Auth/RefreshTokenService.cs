using System.Buffers.Text;
using System.Security.Cryptography;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CaratFlow.Api.Core.Auth;

/// <summary>What sign-in and refresh hand to the controller: the JSON body plus the cookie to set (if any).</summary>
/// <param name="RefreshToken">Raw token for the cookie; null = keep the cookie the browser already has.</param>
public sealed record SignInResult(LoginResponse Response, string? RefreshToken, DateTimeOffset RefreshExpiresAt);

/// <summary>Why a session ended (control.refresh_session.revoked_reason).</summary>
public static class SessionRevokeReason
{
    public const string SignOut = "SIGN_OUT";
    public const string Reuse = "REUSE";
    public const string Expired = "EXPIRED";
    public const string Disabled = "DISABLED";
    public const string PasswordChanged = "PASSWORD_CHANGED";
}

/// <summary>
/// Rotating refresh tokens. The access token stays short (30 min); this keeps the cashier signed in for the
/// working day without a long-lived bearer token.
/// <list type="bullet">
/// <item>A token is 32 random bytes, sent only in an HttpOnly cookie. The control DB stores its SHA-256 hash.</item>
/// <item>Every refresh replaces it (rotation). A replaced token coming back within
/// <see cref="RefreshSessionOptions.ReuseGrace"/> gets a new access token but no new refresh token: that is two tabs,
/// or a retry, sending the same cookie at the same moment, and the browser already holds the newer cookie from
/// the other response. Later than that it is reuse, i.e. a stolen copy: the whole session is revoked.</item>
/// <item>The session row is locked (<c>FOR UPDATE</c>) for the rotation, so two refreshes of one session run
/// one after the other, never interleaved.</item>
/// <item>Each refresh re-checks the login, the client, the user and the branch, so a disabled user cannot
/// refresh even with a valid cookie.</item>
/// </list>
/// </summary>
[Scoped]
public sealed class RefreshTokenService(
    ControlDb controlDb,
    IDbConnectionFactory connectionFactory,
    JwtTokenService tokens,
    TimeProvider time,
    RefreshSessionOptions options,
    IOptions<ClientModeOptions> clientMode,
    UserAccessCache accessCache,
    ILogger<RefreshTokenService> logger)
{
    public const string CookieName = "cf_rt";

    /// <summary>Revoked and expired sessions are kept this long for investigation, then deleted at sign-in.</summary>
    private static readonly TimeSpan KeepEndedSessions = TimeSpan.FromDays(7);

    private sealed record TokenRow(
        long TokenId, long SessionId, DateTimeOffset? ReplacedAt,
        DateTimeOffset LastUsedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt, long BranchId,
        long LoginId, string UserId, bool LoginActive,
        long ClientId, string ClientCode, string DbName, string ClientStatus);

    /// <summary>Starts a session at sign-in, in the caller's control-DB transaction.</summary>
    public async Task<(string Token, DateTimeOffset ExpiresAt)> CreateSessionAsync(
        NpgsqlTransaction tx, long loginId, long branchId, CancellationToken ct)
    {
        var conn = tx.Connection!;
        var now = time.GetUtcNow();
        var expiresAt = now + options.Absolute;

        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM control.refresh_session
            WHERE login_id = @LoginId AND (expires_at < @Cutoff OR revoked_at < @Cutoff)
            """, new { LoginId = loginId, Cutoff = now - KeepEndedSessions }, tx, cancellationToken: ct));

        var sessionId = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO control.refresh_session (login_id, branch_id, created_at, last_used_at, expires_at)
            VALUES (@LoginId, @BranchId, @Now, @Now, @ExpiresAt)
            RETURNING id
            """, new { LoginId = loginId, BranchId = branchId, Now = now, ExpiresAt = expiresAt }, tx, cancellationToken: ct));

        var token = await InsertTokenAsync(tx, sessionId, now, ct);
        return (token, expiresAt);
    }

    /// <summary>Exchanges a refresh token for a new access token (and normally a new refresh token).</summary>
    public async Task<SignInResult> RotateAsync(string rawToken, CancellationToken ct)
    {
        var hash = HashOf(rawToken);
        if (hash is null) AppErrors.Unauthorized(MessageCodes.Unauthorized);

        await using var conn = await controlDb.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // FOR UPDATE OF s: one refresh per session at a time. A parallel refresh waits here, then sees the
        // rotation the first one committed and takes the grace path instead of being mistaken for reuse.
        var row = await conn.QuerySingleOrDefaultAsync<TokenRow>(new CommandDefinition("""
            SELECT t.id AS token_id, t.session_id, t.replaced_at,
                   s.last_used_at, s.expires_at, s.revoked_at, s.branch_id,
                   l.id AS login_id, l.user_id, l.is_active AS login_active,
                   c.id AS client_id, c.code AS client_code, c.db_name, c.status AS client_status
            FROM control.refresh_token t
            JOIN control.refresh_session s ON s.id = t.session_id
            JOIN control.client_login l ON l.id = s.login_id
            JOIN control.client c ON c.id = l.client_id
            WHERE t.token_hash = @Hash
            FOR UPDATE OF s, t
            """, new { Hash = hash }, tx, cancellationToken: ct));

        if (row is null || row.RevokedAt is not null) AppErrors.Unauthorized(MessageCodes.Unauthorized);

        var now = time.GetUtcNow();
        if (now >= row.ExpiresAt || now - row.LastUsedAt >= options.Idle)
            await RevokeAndFailAsync(tx, row.SessionId, SessionRevokeReason.Expired, ct);

        var grace = false;
        if (row.ReplacedAt is { } replacedAt)
        {
            if (now - replacedAt > options.ReuseGrace)
            {
                logger.LogWarning("Refresh token reuse: session {SessionId} of login {LoginId} revoked", row.SessionId, row.LoginId);
                await RevokeAndFailAsync(tx, row.SessionId, SessionRevokeReason.Reuse, ct);
            }
            grace = true;
        }

        if (!row.LoginActive) await RevokeAndFailAsync(tx, row.SessionId, SessionRevokeReason.Disabled, ct);
        var single = clientMode.Value.SingleClientCode;
        if (single is not null && single != row.ClientCode) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        if (row.ClientStatus != ClientStatus.Active) AppErrors.Forbidden(MessageCodes.ClientSuspended); // not revoked: may be reactivated

        ClientUsers.UserRow? user;
        ClientUsers.BranchRow? branch;
        await using (var clientConn = await connectionFactory.DataSourceFor(row.DbName).OpenConnectionAsync(ct))
        {
            (user, branch) = await ClientUsers.LoadAsync(clientConn, row.UserId, row.BranchId, ct);
        }
        if (user is null || !user.IsActive || branch is null)
        {
            accessCache.Invalidate(row.ClientId, row.UserId);
            await RevokeAndFailAsync(tx, row.SessionId, SessionRevokeReason.Disabled, ct);
        }

        string? newToken = null;
        if (!grace)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE control.refresh_token SET replaced_at = @Now WHERE id = @Id",
                new { Now = now, Id = row.TokenId }, tx, cancellationToken: ct));
            newToken = await InsertTokenAsync(tx, row.SessionId, now, ct);
        }
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE control.refresh_session SET last_used_at = @Now WHERE id = @Id",
            new { Now = now, Id = row.SessionId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);

        // user and branch are non-null here: RevokeAndFailAsync above always throws.
        var response = ClientUsers.BuildResponse(tokens, row.ClientId, row.ClientCode, user!, branch!);
        return new SignInResult(response, newToken, row.ExpiresAt);
    }

    /// <summary>Sign-out: revokes the session the token belongs to (also when that token was already replaced).</summary>
    public async Task SignOutAsync(string rawToken, CancellationToken ct)
    {
        var hash = HashOf(rawToken);
        if (hash is null) return;
        await using var conn = await controlDb.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE control.refresh_session s
            SET revoked_at = @Now, revoked_reason = @Reason
            FROM control.refresh_token t
            WHERE t.session_id = s.id AND t.token_hash = @Hash AND s.revoked_at IS NULL
            """, new { Now = time.GetUtcNow(), Reason = SessionRevokeReason.SignOut, Hash = hash }, cancellationToken: ct));
    }

    /// <summary>
    /// Ends every open session of a login. Call it from password change and from disabling a login (the
    /// control-DB trigger does the same for direct UPDATEs). Returns how many sessions were revoked.
    /// </summary>
    public async Task<int> RevokeAllForLoginAsync(long loginId, string reason, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE control.refresh_session SET revoked_at = @Now, revoked_reason = @Reason
            WHERE login_id = @LoginId AND revoked_at IS NULL
            """, new { Now = time.GetUtcNow(), Reason = reason, LoginId = loginId }, cancellationToken: ct));
    }

    /// <summary>Same, by the client DB user (disabling <c>core.users</c>). Also drops the cached role at once.</summary>
    public async Task<int> RevokeAllForUserAsync(long clientId, string userId, string reason, CancellationToken ct)
    {
        accessCache.Invalidate(clientId, userId);
        await using var conn = await controlDb.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE control.refresh_session s SET revoked_at = @Now, revoked_reason = @Reason
            FROM control.client_login l
            WHERE l.id = s.login_id AND l.client_id = @ClientId AND l.user_id = @UserId AND s.revoked_at IS NULL
            """, new { Now = time.GetUtcNow(), Reason = reason, ClientId = clientId, UserId = userId }, cancellationToken: ct));
    }

    private static async Task<string> InsertTokenAsync(NpgsqlTransaction tx, long sessionId, DateTimeOffset now, CancellationToken ct)
    {
        var raw = RandomNumberGenerator.GetBytes(32);
        await tx.Connection!.ExecuteAsync(new CommandDefinition("""
            INSERT INTO control.refresh_token (session_id, token_hash, created_at) VALUES (@SessionId, @Hash, @Now)
            """, new { SessionId = sessionId, Hash = SHA256.HashData(raw), Now = now }, tx, cancellationToken: ct));
        // Base64Url (System.Buffers.Text, .NET 9+): URL- and cookie-safe base64 without padding.
        return Base64Url.EncodeToString(raw);
    }

    /// <summary>SHA-256 of the decoded token. A plain hash (no salt, no PBKDF2) is enough: the input is 256 random
    /// bits, not a password, so there is nothing to guess. Anything not 32 bytes of base64url is rejected.</summary>
    private static byte[]? HashOf(string? rawToken)
    {
        if (string.IsNullOrEmpty(rawToken) || rawToken.Length > 64) return null;
        byte[] decoded;
        try
        {
            // "Try" only covers a too-small buffer: malformed input still throws FormatException.
            decoded = Base64Url.DecodeFromChars(rawToken);
        }
        catch (FormatException)
        {
            return null;
        }
        return decoded.Length == 32 ? SHA256.HashData(decoded) : null;
    }

    /// <summary>Commits the revocation (so it survives the error) and answers 401.</summary>
    private async Task RevokeAndFailAsync(NpgsqlTransaction tx, long sessionId, string reason, CancellationToken ct)
    {
        await tx.Connection!.ExecuteAsync(new CommandDefinition("""
            UPDATE control.refresh_session SET revoked_at = @Now, revoked_reason = @Reason
            WHERE id = @Id AND revoked_at IS NULL
            """, new { Id = sessionId, Reason = reason, Now = time.GetUtcNow() }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        AppErrors.Unauthorized(MessageCodes.Unauthorized);
    }
}
