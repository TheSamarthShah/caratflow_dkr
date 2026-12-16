using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Core.Auth.Access;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Core.Auth;

/// <summary>Marker type for <see cref="PasswordHasher{TUser}"/>; the default hasher ignores the user object.</summary>
public sealed class ClientLoginUser;

/// <summary>
/// Login: control DB (client + login + password) → client DB (user + branch) → JWT.
/// Every "who are you" failure answers the same 401 LOGIN_FAILED, so the endpoint does not reveal
/// which client codes or login names exist.
/// TODO: lockout / rate limiting after repeated failures (per login and per IP).
/// </summary>
[Scoped]
public sealed class LoginService(
    ControlDb controlDb,
    IDbConnectionFactory connectionFactory,
    JwtTokenService tokens,
    TimeProvider time,
    IOptions<ClientModeOptions> clientMode)
{
    private static readonly PasswordHasher<ClientLoginUser> Hasher = new();
    private static readonly ClientLoginUser Marker = new();

    // Verified when the login does not exist, so that path costs the same PBKDF2 time as a wrong password
    // (otherwise response time would tell an attacker which login names exist).
    private static readonly Lazy<string> DummyHash = new(() => Hasher.HashPassword(Marker, Guid.NewGuid().ToString()));

    private sealed record LoginRow(
        long ClientId, string ClientCode, string DbName, string ClientStatus,
        long LoginId, string UserId, string PasswordHash, bool LoginActive);

    private sealed record UserRow(string Id, string FullName, long BranchId, bool IsActive, string? Role);

    private sealed record BranchRow(long Id, string Name);

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        // Single-client mode (D13): the capsule's own client; a different code typed by the user is refused.
        var requested = request.ClientCode?.Trim().ToUpperInvariant();
        var single = clientMode.Value.SingleClientCode;
        var clientCode = single is null || string.IsNullOrEmpty(requested) || requested == single ? single ?? requested : null;
        var loginName = request.LoginName?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(clientCode) || string.IsNullOrEmpty(loginName) || string.IsNullOrEmpty(request.Password))
        {
            AppErrors.Unauthorized(MessageCodes.LoginFailed);
        }

        // 1. Control DB: client + login
        const string loginSql = """
            SELECT c.id AS client_id, c.code AS client_code, c.db_name, c.status AS client_status,
                   l.id AS login_id, l.user_id, l.password_hash, l.is_active AS login_active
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

        var verify = Hasher.VerifyHashedPassword(Marker, row?.PasswordHash ?? DummyHash.Value, request.Password);
        if (row is null || verify == PasswordVerificationResult.Failed || !row.LoginActive)
        {
            AppErrors.Unauthorized(MessageCodes.LoginFailed);
        }

        // Only after the password is proven do we say the client is suspended.
        if (row.ClientStatus != ClientStatus.Active)
        {
            AppErrors.Forbidden(MessageCodes.ClientSuspended);
        }

        // 2. Client DB: the user, and the branch they want to work in (any active branch is allowed).
        UserRow? user;
        BranchRow? branch;
        await using (var conn = await connectionFactory.DataSourceFor(row.DbName).OpenConnectionAsync(ct))
        {
            user = await conn.QuerySingleOrDefaultAsync<UserRow>(new CommandDefinition(
                "SELECT id, full_name, branch_id, is_active, role FROM core.users WHERE id = @Id",
                new { Id = row.UserId }, cancellationToken: ct));

            if (user is null || !user.IsActive)
            {
                AppErrors.Unauthorized(MessageCodes.LoginFailed);
            }

            branch = await conn.QuerySingleOrDefaultAsync<BranchRow>(new CommandDefinition(
                "SELECT id, name FROM core.branches WHERE id = @Id AND is_active",
                new { Id = request.BranchId ?? user.BranchId }, cancellationToken: ct));
        }

        if (branch is null)
        {
            AppErrors.Validation(MessageCodes.BranchNotAvailable, field: "branchId");
        }

        // 3. Bookkeeping in the control DB: last login, and upgrade the hash if the hasher's defaults moved on.
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            var newHash = verify == PasswordVerificationResult.SuccessRehashNeeded
                ? Hasher.HashPassword(Marker, request.Password)
                : null;
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE control.client_login
                SET last_login_at = @Now,
                    password_hash = COALESCE(@NewHash, password_hash),
                    updated_at = CASE WHEN @NewHash IS NULL THEN updated_at ELSE @Now END
                WHERE id = @LoginId
                """,
                new { Now = time.GetUtcNow(), NewHash = newHash, row.LoginId }, cancellationToken: ct));
        }

        var (token, expiresAt) = tokens.Issue(row.ClientId, row.ClientCode, user.Id, branch.Id);
        return new LoginResponse(token, expiresAt, row.ClientCode, user.Id, user.FullName, branch.Id, branch.Name,
            user.Role ?? "", [.. RolePermissions.For(user.Role).Order(StringComparer.Ordinal)]);
    }

    /// <summary>Hash for a new or changed password (used by provisioning, the dev seeder and tests).</summary>
    public static string HashPassword(string password) => Hasher.HashPassword(Marker, password);
}
