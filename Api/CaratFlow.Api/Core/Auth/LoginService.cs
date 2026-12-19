using System.Net;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Core.Auth;

/// <summary>Marker type for <see cref="PasswordHasher{TUser}"/>; the default hasher ignores the user object.</summary>
public sealed class ClientLoginUser;

/// <summary>
/// Login: throttle check → control DB (client + login + password) → client DB (user + branch) → refresh session
/// + JWT. Every "who are you" failure answers the same 401 LOGIN_FAILED, so the endpoint does not reveal which
/// client codes or login names exist, nor whether the login is currently blocked (<see cref="LoginThrottle"/>).
/// </summary>
[Scoped]
public sealed class LoginService(
    ControlDb controlDb,
    IDbConnectionFactory connectionFactory,
    JwtTokenService tokens,
    TimeProvider time,
    IOptions<ClientModeOptions> clientMode,
    LoginThrottle throttle,
    RefreshTokenService refreshTokens,
    UserAccessCache accessCache)
{
    private static readonly PasswordHasher<ClientLoginUser> Hasher = new();
    private static readonly ClientLoginUser Marker = new();

    // Verified when the login does not exist, so that path costs the same PBKDF2 time as a wrong password
    // (otherwise response time would tell an attacker which login names exist).
    private static readonly Lazy<string> DummyHash = new(() => Hasher.HashPassword(Marker, Guid.NewGuid().ToString()));

    private sealed record LoginRow(
        long ClientId, string ClientCode, string DbName, string ClientStatus,
        long LoginId, string UserId, string PasswordHash, bool LoginActive, bool MustChangePassword);

    /// <summary>Who signed in, once the password, the login, the client, the user and the branch all check out.</summary>
    private sealed record Authenticated(
        LoginRow Row, ClientUsers.UserRow User, ClientUsers.BranchRow Branch, PasswordVerificationResult Verify);

    /// <param name="ip">The caller's address after forwarded-header processing (see Program.cs).</param>
    public async Task<SignInResult> LoginAsync(LoginRequest request, IPAddress? ip, CancellationToken ct)
    {
        var (row, user, branch, verify) = await AuthenticateAsync(request, ip, ct);

        // A reset password is temporary: it proves who you are, but only to set your own (D14). No session.
        if (row.MustChangePassword) AppErrors.Forbidden(MessageCodes.PasswordChangeRequired);

        // 3. Control DB, one transaction: last login, hash upgrade if the hasher's defaults moved on, new session.
        string refreshToken;
        DateTimeOffset refreshExpiresAt;
        await using (var conn = await controlDb.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var newHash = verify == PasswordVerificationResult.SuccessRehashNeeded
                ? Hasher.HashPassword(Marker, request.Password)
                : null;
            // Same password, new hash format: tell the control.client_login trigger (migration 003) not to treat
            // it as a password change. set_config(..., true) = only for this transaction (D3).
            await conn.ExecuteAsync(new CommandDefinition("""
                SELECT set_config('app.password_rehash', '1', true);
                UPDATE control.client_login
                SET last_login_at = @Now,
                    password_hash = COALESCE(@NewHash, password_hash),
                    updated_at = CASE WHEN @NewHash IS NULL THEN updated_at ELSE @Now END
                WHERE id = @LoginId
                """,
                new { Now = time.GetUtcNow(), NewHash = newHash, row.LoginId }, tx, cancellationToken: ct));

            (refreshToken, refreshExpiresAt) = await refreshTokens.CreateSessionAsync(tx, row.LoginId, branch.Id, ct);
            await tx.CommitAsync(ct);
        }

        var response = ClientUsers.BuildResponse(tokens, row.ClientId, row.ClientCode, user, branch);
        return new SignInResult(response, refreshToken, refreshExpiresAt);
    }

    /// <summary>
    /// Sign-in after a reset: the temporary password once more, plus the new one. Same checks and throttle as
    /// sign-in, so this anonymous endpoint is no easier to guess against. Signs in with the new password.
    /// </summary>
    public async Task<SignInResult> ChangeExpiredPasswordAsync(ExpiredPasswordRequest request, IPAddress? ip, CancellationToken ct)
    {
        var (row, user, branch, _) = await AuthenticateAsync(
            new LoginRequest(request.ClientCode, request.LoginName, request.Password, request.BranchId), ip, ct);
        if (!row.MustChangePassword) AppErrors.Validation(MessageCodes.ValidationError);
        PasswordPolicy.Validate(request.NewPassword, request.Password);

        await PasswordWriter.WriteAsync(controlDb, connectionFactory, time, row.ClientId, row.DbName, row.UserId,
            request.NewPassword, mustChange: false, new PasswordActor(user.Id, branch.Id), ct);
        accessCache.Invalidate(row.ClientId, row.UserId);
        return await refreshTokens.SignInAsync(row.LoginId, row.ClientId, row.ClientCode, user, branch, ct);
    }

    private async Task<Authenticated> AuthenticateAsync(LoginRequest request, IPAddress? ip, CancellationToken ct)
    {
        // Single-client mode (D13): the capsule's own client; a different code typed by the user is refused.
        var requested = request.ClientCode?.Trim().ToUpperInvariant();
        var single = clientMode.Value.SingleClientCode;
        var clientCode = single is null || string.IsNullOrEmpty(requested) || requested == single ? single ?? requested : null;
        var loginName = request.LoginName?.Trim().ToLowerInvariant();

        var keys = LoginThrottle.KeysFor(clientCode ?? requested, loginName, ip);
        var blocked = await throttle.BeforeAttemptAsync(keys, ct); // waits the slow-down, if any

        if (string.IsNullOrEmpty(clientCode) || string.IsNullOrEmpty(loginName) || string.IsNullOrEmpty(request.Password))
        {
            await throttle.RecordFailureAsync(keys, ct);
            AppErrors.Unauthorized(MessageCodes.LoginFailed);
        }

        // 1. Control DB: client + login
        const string loginSql = """
            SELECT c.id AS client_id, c.code AS client_code, c.db_name, c.status AS client_status,
                   l.id AS login_id, l.user_id, l.password_hash, l.is_active AS login_active, l.must_change_password
            FROM control.client c
            JOIN control.client_login l ON l.client_id = c.id
            WHERE c.code = @ClientCode AND l.login_name = @LoginName
            """;

        LoginRow? row;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            row = await conn.QuerySingleOrDefaultAsync<LoginRow>(new CommandDefinition(
                loginSql, new { ClientCode = clientCode, LoginName = loginName }, cancellationToken: ct));
        }

        // The hash is verified even while blocked: same work, same timing, same answer.
        var verify = Hasher.VerifyHashedPassword(Marker, row?.PasswordHash ?? DummyHash.Value, request.Password);
        var credentialsOk = row is not null && verify != PasswordVerificationResult.Failed && row.LoginActive;
        if (!credentialsOk) await throttle.RecordFailureAsync(keys, ct);
        if (!credentialsOk || blocked) AppErrors.Unauthorized(MessageCodes.LoginFailed);

        // Only after the password is proven do we say the client is suspended.
        if (row!.ClientStatus != ClientStatus.Active)
        {
            AppErrors.Forbidden(MessageCodes.ClientSuspended);
        }

        // 2. Client DB: the user, and the branch they want to work in (any active branch is allowed).
        ClientUsers.UserRow? user;
        ClientUsers.BranchRow? branch;
        await using (var conn = await connectionFactory.DataSourceFor(row.DbName).OpenConnectionAsync(ct))
        {
            (user, branch) = await ClientUsers.LoadAsync(conn, row.UserId, request.BranchId, ct);
        }

        if (user is null || !user.IsActive)
        {
            await throttle.RecordFailureAsync(keys, ct);
            AppErrors.Unauthorized(MessageCodes.LoginFailed);
        }
        if (branch is null)
        {
            AppErrors.Validation(MessageCodes.BranchNotAvailable, field: "branchId");
        }

        await throttle.RecordSuccessAsync(keys, ct);
        return new Authenticated(row, user, branch, verify);
    }

    /// <summary>Checks a password against a stored hash (change-my-password). Constant work either way.</summary>
    internal static bool Verify(string? storedHash, string? password) =>
        !string.IsNullOrEmpty(password) &&
        Hasher.VerifyHashedPassword(Marker, storedHash ?? DummyHash.Value, password) != PasswordVerificationResult.Failed &&
        storedHash is not null;

    /// <summary>Hash for a new or changed password (used by provisioning, the dev seeder and tests).</summary>
    public static string HashPassword(string password) => Hasher.HashPassword(Marker, password);
}
