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
    /// <summary>Ended by restore.sh: the session came back with a restored backup (control script 009). Never written by the API.</summary>
    public const string Restored = "RESTORED";
}

/// <summary>
/// Rotating refresh tokens. The access token stays short (30 min); this keeps the cashier signed in for the
/// working day without a long-lived bearer token.
/// <list type="bullet">
/// <item>A token is 32 random bytes, sent only in an HttpOnly cookie. The control DB stores its SHA-256 hash.</item>
/// <item>Every refresh replaces it (rotation): the new token is minted and every other live token of the session
/// is marked replaced.</item>
/// <item>A replaced token coming back within <see cref="RefreshSessionOptions.ReuseGrace"/> (counted from its
/// rotation, never extended) gets a new access token. If its replacement was never used, the response that
/// carried it was probably lost (Wi-Fi drop, reload), so it also gets a new cookie, minted NEXT TO the unused
/// replacement (both stay live until one is used): two responses can reach the browser in either order, and
/// whichever cookie it keeps must work. If the replacement was used, the browser has it: access token only.
/// Later than the window it is reuse, i.e. a stolen copy: the whole session is revoked.</item>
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

    /// <summary>
    /// Most live tokens one session may hold. Normally 1; a lost-response retry (or two tabs without Web Locks)
    /// adds one each. The cap stops a replayed old token from minting cookies without end inside the window.
    /// </summary>
    private const int MaxLiveTokens = 4;

    /// <param name="SuccessorLive">This (replaced) token's replacement has never been used.</param>
    /// <param name="LiveTokens">How many of the session's tokens are still live.</param>
    private sealed record TokenRow(
        long TokenId, long SessionId, DateTimeOffset? ReplacedAt, bool SuccessorLive, int LiveTokens,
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

        var (_, token) = await InsertTokenAsync(tx, sessionId, now, ct);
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
        // The lock is its own statement: after waiting, PostgreSQL re-reads only the locked rows, while the
        // joined replacement token and the live count would still come from the snapshot taken before the wait.
        // READ COMMITTED gives the next statement a fresh snapshot that includes the other refresh's commit.
        await conn.ExecuteAsync(new CommandDefinition("""
            SELECT s.id FROM control.refresh_session s
            JOIN control.refresh_token t ON t.session_id = s.id
            WHERE t.token_hash = @Hash
            FOR UPDATE OF s
            """, new { Hash = hash }, tx, cancellationToken: ct));

        var row = await conn.QuerySingleOrDefaultAsync<TokenRow>(new CommandDefinition("""
            SELECT t.id AS token_id, t.session_id, t.replaced_at,
                   (n.id IS NOT NULL AND n.replaced_at IS NULL) AS successor_live,
                   (SELECT count(*)::int FROM control.refresh_token x
                    WHERE x.session_id = t.session_id AND x.replaced_at IS NULL) AS live_tokens,
                   s.last_used_at, s.expires_at, s.revoked_at, s.branch_id,
                   l.id AS login_id, l.user_id, l.is_active AS login_active,
                   c.id AS client_id, c.code AS client_code, c.db_name, c.status AS client_status
            FROM control.refresh_token t
            JOIN control.refresh_session s ON s.id = t.session_id
            JOIN control.client_login l ON l.id = s.login_id
            JOIN control.client c ON c.id = l.client_id
            LEFT JOIN control.refresh_token n ON n.id = t.replaced_by_id
            WHERE t.token_hash = @Hash
            FOR UPDATE OF s, t
            """, new { Hash = hash }, tx, cancellationToken: ct));

        if (row is null || row.RevokedAt is not null) AppErrors.Unauthorized(MessageCodes.Unauthorized);

        var now = time.GetUtcNow();
        if (now >= row.ExpiresAt || now - row.LastUsedAt >= options.Idle)
            await RevokeAndFailAsync(tx, row.SessionId, SessionRevokeReason.Expired, ct);

        // rotate: the presented token is live (normal refresh). sibling: a lost response (see the class remarks).
        var rotate = row.ReplacedAt is null;
        var sibling = false;
        if (row.ReplacedAt is { } replacedAt)
        {
            // Counted from A's own rotation: a grace cookie never extends the window.
            if (now - replacedAt > options.ReuseGrace)
            {
                logger.LogWarning("Refresh token reuse: session {SessionId} of login {LoginId} revoked", row.SessionId, row.LoginId);
                await RevokeAndFailAsync(tx, row.SessionId, SessionRevokeReason.Reuse, ct);
            }
            sibling = row.SuccessorLive && row.LiveTokens < MaxLiveTokens;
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
        if (rotate)
        {
            (var newId, newToken) = await InsertTokenAsync(tx, row.SessionId, now, ct);
            // Every live token of the session, not only the presented one: an unused sibling from a grace
            // window now counts as replaced, so a copy of it coming back later is reuse.
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE control.refresh_token SET replaced_at = @Now, replaced_by_id = @NewId
                WHERE session_id = @SessionId AND replaced_at IS NULL AND id <> @NewId
                """, new { Now = now, NewId = newId, row.SessionId }, tx, cancellationToken: ct));
        }
        else if (sibling)
        {
            // Next to the unused replacement, which stays live: the presented token keeps its replaced_at
            // and replaced_by_id, so its window stays where it was.
            (_, newToken) = await InsertTokenAsync(tx, row.SessionId, now, ct);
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
    public Task<int> RevokeAllForLoginAsync(long loginId, string reason, CancellationToken ct) =>
        RevokeAllForLoginAsync(controlDb, time, loginId, reason, ct);

    /// <summary>The same, without DI: the CLI (<c>user reset-password</c>) runs outside the web host.</summary>
    public static async Task<int> RevokeAllForLoginAsync(
        ControlDb controlDb, TimeProvider time, long loginId, string reason, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE control.refresh_session SET revoked_at = @Now, revoked_reason = @Reason
            WHERE login_id = @LoginId AND revoked_at IS NULL
            """, new { Now = time.GetUtcNow(), Reason = reason, LoginId = loginId }, cancellationToken: ct));
    }

    /// <summary>
    /// A new session plus access token for a user who just proved who they are (a password change keeps the
    /// device that made it signed in, after every session of the login was revoked).
    /// </summary>
    internal async Task<SignInResult> SignInAsync(
        long loginId, long clientId, string clientCode, ClientUsers.UserRow user, ClientUsers.BranchRow branch, CancellationToken ct)
    {
        string token;
        DateTimeOffset expiresAt;
        await using (var conn = await controlDb.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            (token, expiresAt) = await CreateSessionAsync(tx, loginId, branch.Id, ct);
            await tx.CommitAsync(ct);
        }
        return new SignInResult(ClientUsers.BuildResponse(tokens, clientId, clientCode, user, branch), token, expiresAt);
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

    private static async Task<(long Id, string Raw)> InsertTokenAsync(NpgsqlTransaction tx, long sessionId, DateTimeOffset now, CancellationToken ct)
    {
        var raw = RandomNumberGenerator.GetBytes(32);
        var id = await tx.Connection!.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO control.refresh_token (session_id, token_hash, created_at) VALUES (@SessionId, @Hash, @Now)
            RETURNING id
            """, new { SessionId = sessionId, Hash = SHA256.HashData(raw), Now = now }, tx, cancellationToken: ct));
        // Base64Url (System.Buffers.Text, .NET 9+): URL- and cookie-safe base64 without padding.
        return (id, Base64Url.EncodeToString(raw));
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
