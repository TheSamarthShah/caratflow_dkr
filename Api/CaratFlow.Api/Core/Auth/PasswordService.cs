using System.Net;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using Dapper;

namespace CaratFlow.Api.Core.Auth;

/// <summary>
/// "Change my password" and "reset password" (D14). Both go through <see cref="PasswordWriter"/>: every refresh
/// session of the login is revoked (RevokeAllForLoginAsync), access tokens issued before stop working
/// (tokens_valid_after), and the cached role is dropped. Sign-in after a reset lives in <see cref="LoginService"/>.
/// </summary>
[Scoped]
public sealed class PasswordService(
    ControlDb controlDb,
    IDbConnectionFactory connectionFactory,
    TimeProvider time,
    IClientContext context,
    IUserAccessService access,
    UserAccessCache accessCache,
    LoginThrottle throttle,
    RefreshTokenService refreshTokens,
    IPasswordHashCheck passwords)
{
    private sealed record LoginRow(long Id, string LoginName, string PasswordHash);

    /// <summary>
    /// Signed in, knows the current password. Every other session ends; THIS device gets a new session and cookie
    /// (its old one was revoked with the rest). Wrong guesses count against the login like failed sign-ins, so a
    /// stolen 30-minute access token can't be used to brute-force the password here.
    /// </summary>
    public async Task<SignInResult> ChangeOwnAsync(ChangePasswordRequest request, IPAddress? ip, CancellationToken ct)
    {
        var client = await context.GetClientAsync(ct);
        LoginRow? login;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            login = await conn.QuerySingleOrDefaultAsync<LoginRow>(new CommandDefinition(
                "SELECT id, login_name, password_hash FROM control.client_login WHERE client_id = @ClientId AND user_id = @UserId",
                new { ClientId = client.Id, context.UserId }, cancellationToken: ct));
        }
        if (login is null) AppErrors.Unauthorized(MessageCodes.Unauthorized);

        var keys = LoginThrottle.KeysFor(client.Code, login.LoginName, ip);
        // Counted before the current password is tried, as at sign-in (LoginThrottle). Blocked: the stand-in hash, the same
        // work, and the same answer as a wrong password: no hint that the login is under attack.
        var gate = await throttle.CountAttemptAsync(keys, ct);
        var ok = !string.IsNullOrEmpty(request.CurrentPassword)
                 && passwords.Verify(gate.Blocked ? PasswordHashCheck.DummyHash : login.PasswordHash, request.CurrentPassword)
                    != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed
                 && !gate.Blocked;
        if (!ok) AppErrors.Validation(MessageCodes.PasswordCurrentWrong, field: "currentPassword");
        await throttle.RecordSuccessAsync(keys, gate, ct); // the right password takes its count back, also if the new one is refused

        PasswordPolicy.Validate(request.NewPassword, request.CurrentPassword);

        await PasswordWriter.WriteAsync(controlDb, connectionFactory, time, client.Id, client.DbName, context.UserId,
            request.NewPassword!, mustChange: false, new PasswordActor(context.UserId, context.BranchId), ct);
        accessCache.Invalidate(client.Id, context.UserId);

        ClientUsers.UserRow? user;
        ClientUsers.BranchRow? branch;
        await using (var conn = await connectionFactory.DataSourceFor(client.DbName).OpenConnectionAsync(ct))
        {
            (user, branch) = await ClientUsers.LoadAsync(conn, context.UserId, context.BranchId, ct);
        }
        if (user is null || !user.IsActive) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        if (branch is null) AppErrors.Validation(MessageCodes.BranchNotAvailable, field: "branchId");
        return await refreshTokens.SignInAsync(login.Id, client.Id, client.Code, user, branch, ct);
    }

    /// <summary>
    /// OWNER or ADMIN (users.manage, checked by the endpoint) sets a temporary password that must be changed at
    /// the next sign-in. An ADMIN cannot reset an OWNER. Nobody resets themselves: that would skip the current
    /// password, so it goes through <see cref="ChangeOwnAsync"/>. A user without a login gets one here.
    /// </summary>
    public async Task<string> ResetAsync(string userId, CancellationToken ct)
    {
        if (string.Equals(userId, context.UserId, StringComparison.Ordinal))
            AppErrors.Validation(MessageCodes.PasswordResetSelf);

        var client = await context.GetClientAsync(ct);
        string? targetRole;
        await using (var conn = await connectionFactory.DataSourceFor(client.DbName).OpenConnectionAsync(ct))
        {
            targetRole = await conn.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
                "SELECT role FROM core.users WHERE id = @Id", new { Id = userId }, cancellationToken: ct));
        }
        if (targetRole is null) AppErrors.NotFound(MessageCodes.UserNotFound, new { Id = userId });
        if (targetRole == Roles.System) AppErrors.Conflict(MessageCodes.UserSystemFixed); // a reset would create a login (D23)
        if (Roles.IsOwner(targetRole) && !Roles.IsOwner((await access.GetAsync(ct)).Role))
            AppErrors.Forbidden(MessageCodes.UserOwnerOnly);

        var temporary = PasswordPolicy.GenerateTemporary();
        await PasswordWriter.WriteAsync(controlDb, connectionFactory, time, client.Id, client.DbName, userId,
            temporary, mustChange: true, new PasswordActor(context.UserId, context.BranchId), ct);
        accessCache.Invalidate(client.Id, userId);
        return temporary;
    }
}
