using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Auth;
using Dapper;

namespace CaratFlow.Api.Core.Users;

/// <summary>
/// Staff users (D14). The endpoint requires <c>users.manage</c> (OWNER, ADMIN); this class adds the rules a
/// permission can't express:
/// <list type="bullet">
/// <item>Only an OWNER creates an OWNER or changes an OWNER's row.</item>
/// <item>Nobody changes their own role or deactivates themselves.</item>
/// <item>No change may leave the client without an active OWNER (checked under a lock on the owner rows).</item>
/// <item>Never hard-deleted: <c>is_active</c> deactivates, and revokes the user's sessions.</item>
/// </list>
/// <para>
/// Two databases, no distributed transaction. ADD writes the client DB row first, then the control-DB login.
/// Sign-in starts at the control DB, so a user row without a login can't be used. If the login write fails,
/// the API answers 503 USER_LOGIN_NOT_CREATED, the list shows the user without a login, and saving the same
/// user again (or resetting the password) creates just the login. Nothing is rolled back by deleting.
/// EDIT touches only the client DB, which sign-in, refresh and every request already check (is_active, role).
/// </para>
/// </summary>
[Scoped]
public sealed partial class UserService(
    UserRepository repository,
    TransactionRunner transactions,
    IClientContext context,
    IUserAccessService access,
    ControlDb controlDb,
    RefreshTokenService refreshTokens,
    UserAccessCache accessCache,
    TimeProvider time)
{
    public async Task<PagedResult<UserListItem>> ListAsync(GridQueryRequest query, CancellationToken ct)
    {
        var page = await repository.ListAsync(query, ct);
        var logins = await LoginsAsync(page.Rows.Select(r => r.Id), ct);
        var rows = page.Rows.Select(r => logins.TryGetValue(r.Id, out var l)
            ? r with { HasLogin = true, MustChangePassword = l.MustChangePassword }
            : r).ToList();
        return page with { Rows = rows };
    }

    public async Task<UserDto> GetAsync(string id, CancellationToken ct)
    {
        var u = await repository.GetWithBranchAsync(id, ct);
        if (u is null) AppErrors.NotFound(MessageCodes.UserNotFound, new { Id = id });
        var logins = await LoginsAsync([u.Id], ct);
        var login = logins.GetValueOrDefault(u.Id);
        return new UserDto(u.Id, u.FullName, u.Role, u.BranchId, u.BranchName, u.IsActive,
            login is not null, login?.MustChangePassword ?? false, login?.LastLoginAt, u.RowVersion);
    }

    public async Task<UserSaveResponse> SaveAsync(SaveObj<UserSaveItem> changes, CancellationToken ct)
    {
        if (changes.Delete.Count > 0) AppErrors.BusinessRule(MessageCodes.MasterDeleteNotAllowed);
        if (changes.Add.Count + changes.Update.Count != 1) AppErrors.Validation(MessageCodes.ValidationError, field: "changes");

        var isAdd = changes.Add.Count == 1;
        var item = isAdd ? changes.Add[0] : changes.Update[0];
        if (!isAdd && (string.IsNullOrWhiteSpace(item.Id) || item.RowVersion is null))
            AppErrors.Validation(MessageCodes.ValidationError, field: "rowVersion");

        var user = Normalize(item);
        Validate(user, isAdd);
        var actorIsOwner = Roles.IsOwner((await access.GetAsync(ct)).Role);
        var client = await context.GetClientAsync(ct);

        // Add: no login may use this name, or belong to a user with this id. A user row WITHOUT a login is the
        // remains of an add whose login write failed: that add is finished below.
        var needsLogin = false;
        if (isAdd && await LoginNameTakenAsync(client.Id, user.Id, ct))
        {
            AppErrors.Validation(MessageCodes.UserLoginExists, field: "id", new { login = user.Id });
        }

        StaffUser? before = null;
        var result = await transactions.ExecuteAsync(async (scope, token) =>
        {
            var owners = await repository.LockActiveOwnersAsync(scope, token);
            if (!await repository.BranchActiveAsync(user.BranchId, scope, token))
                AppErrors.Validation(MessageCodes.BranchNotAvailable, field: "branchId");

            if (isAdd)
            {
                var existing = await repository.GetForUpdateAsync(user.Id, scope, token);
                if (existing is not null)
                {
                    // The client-DB row of an earlier add whose login write failed: finish that add, change nothing.
                    if (Roles.IsOwner(existing.Role) && !actorIsOwner) AppErrors.Forbidden(MessageCodes.UserOwnerOnly);
                    needsLogin = true;
                    return new SaveResult<string>(0, [existing.Id], new Dictionary<string, int> { [existing.Id] = existing.RowVersion ?? 1 });
                }
                if (await repository.UsernameTakenAsync(user.Id, scope, token))
                    AppErrors.Validation(MessageCodes.UserLoginExists, field: "id", new { login = user.Id });
                if (Roles.IsOwner(user.Role) && !actorIsOwner) AppErrors.Forbidden(MessageCodes.UserOwnerOnly);
                needsLogin = true;
            }
            else
            {
                before = await repository.GetForUpdateAsync(user.Id, scope, token);
                if (before is null) AppErrors.NotFound(MessageCodes.UserNotFound, new { Id = user.Id });
                user.Username = before.Username;
                user.IsActive = item.IsActive ?? before.IsActive;
                CheckUpdateRules(before, user, owners, actorIsOwner);
            }

            var saveObj = new SaveObj<StaffUser>();
            (isAdd ? saveObj.Add : saveObj.Update).Add(user);
            return await repository.SaveAsync(saveObj, scope, token);
        }, ct);

        var temporary = needsLogin ? await CreateLoginAsync(client.Id, user.Id, ct) : null;
        if (before is not null) await AfterUpdateAsync(client.Id, before, user, ct);

        return new UserSaveResponse(
            result.InsertedKeys,
            (result.RowVersions ?? new Dictionary<string, int>()).ToDictionary(kv => kv.Key, kv => kv.Value),
            temporary);
    }

    /// <summary>The rules on an existing row; <paramref name="owners"/> are the active owners, locked.</summary>
    private void CheckUpdateRules(StaffUser before, StaffUser after, IReadOnlyList<string> owners, bool actorIsOwner)
    {
        var wasOwner = Roles.IsOwner(before.Role);
        if ((wasOwner || Roles.IsOwner(after.Role)) && !actorIsOwner) AppErrors.Forbidden(MessageCodes.UserOwnerOnly);

        if (string.Equals(before.Id, context.UserId, StringComparison.Ordinal))
        {
            if (!string.Equals(before.Role.Trim(), after.Role, StringComparison.OrdinalIgnoreCase))
                AppErrors.Validation(MessageCodes.UserOwnRole, field: "role");
            if (before.IsActive && !after.IsActive)
                AppErrors.Validation(MessageCodes.UserSelfDeactivate, field: "isActive");
        }

        var stopsBeingActiveOwner = wasOwner && before.IsActive && (!Roles.IsOwner(after.Role) || !after.IsActive);
        if (stopsBeingActiveOwner && !owners.Any(o => o != before.Id))
            AppErrors.BusinessRule(MessageCodes.UserLastOwner);
    }

    /// <summary>
    /// After the commit: a new role or a deactivation takes effect on this API instance at once (other instances
    /// within the 30 s cache), and a deactivated user's refresh sessions end. If that control-DB write fails the
    /// user is still locked out: is_active is checked on every request and every refresh.
    /// </summary>
    private async Task AfterUpdateAsync(long clientId, StaffUser before, StaffUser after, CancellationToken ct)
    {
        accessCache.Invalidate(clientId, after.Id);
        if (before.IsActive && !after.IsActive)
            await refreshTokens.RevokeAllForUserAsync(clientId, after.Id, SessionRevokeReason.Disabled, ct);
    }

    /// <summary>
    /// The control-DB login of a new user, with a temporary password that must be changed at the first sign-in.
    /// Returns that password so the screen shows it ONCE (only its hash is stored). Null when the login already
    /// existed (a parallel save created it first): "Reset password" then hands out a new one.
    /// </summary>
    private async Task<string?> CreateLoginAsync(long clientId, string userId, CancellationToken ct)
    {
        var temporary = PasswordPolicy.GenerateTemporary();
        try
        {
            await using var conn = await controlDb.OpenAsync(ct);
            // RETURNING id gives a row only when this INSERT created the login (DO NOTHING returns none).
            var created = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
                INSERT INTO control.client_login (client_id, login_name, user_id, password_hash, must_change_password, created_at, updated_at)
                VALUES (@ClientId, @UserId, @UserId, @Hash, TRUE, @Now, @Now)
                ON CONFLICT (client_id, user_id) DO NOTHING
                RETURNING id
                """,
                new
                {
                    ClientId = clientId,
                    UserId = userId,
                    Hash = LoginService.HashPassword(temporary),
                    Now = time.GetUtcNow(),
                },
                cancellationToken: ct));
            return created is null ? null : temporary;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AppException(MessageCodes.UserLoginNotCreated, StatusCodes.Status503ServiceUnavailable,
                new Dictionary<string, object?> { ["login"] = userId }, innerException: ex);
        }
    }

    private async Task<bool> LoginNameTakenAsync(long clientId, string loginName, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM control.client_login WHERE client_id = @ClientId AND (login_name = @Login OR user_id = @Login))",
            new { ClientId = clientId, Login = loginName }, cancellationToken: ct));
    }

    private async Task<Dictionary<string, LoginInfo>> LoginsAsync(IEnumerable<string> userIds, CancellationToken ct)
    {
        var ids = userIds.ToArray();
        if (ids.Length == 0) return [];
        var client = await context.GetClientAsync(ct);
        await using var conn = await controlDb.OpenAsync(ct);
        var rows = await conn.QueryAsync<LoginInfo>(new CommandDefinition("""
            SELECT user_id, must_change_password, last_login_at FROM control.client_login
            WHERE client_id = @ClientId AND user_id = ANY(@Ids)
            """, new { ClientId = client.Id, Ids = ids }, cancellationToken: ct));
        return rows.ToDictionary(r => r.UserId, StringComparer.Ordinal);
    }

    private static StaffUser Normalize(UserSaveItem i)
    {
        var id = FieldErrors.Clean(i.Id)?.ToLowerInvariant() ?? "";
        return new StaffUser
        {
            Id = id,
            Username = id,
            FullName = FieldErrors.Clean(i.FullName) ?? "",
            Role = FieldErrors.Clean(i.Role)?.ToUpperInvariant() ?? "",
            BranchId = i.BranchId ?? 0,
            IsActive = i.IsActive ?? true,
            RowVersion = i.RowVersion,
        };
    }

    private static void Validate(StaffUser u, bool isAdd)
    {
        var errors = new FieldErrors();
        if (isAdd)
        {
            errors.Required("id", u.Id);
            if (u.Id.Length > 0 && !LoginPattern().IsMatch(u.Id)) errors.Add(MessageCodes.UserLoginInvalid, "id");
        }
        errors.Required("fullName", u.FullName);
        errors.MaxLength("fullName", u.FullName, 150);
        if (!Roles.All.Contains(u.Role)) errors.Add(MessageCodes.UserRoleInvalid, "role");
        if (u.BranchId <= 0) errors.Required("branchId", null);
        errors.ThrowIfAny();
    }

    /// <summary>3-60 characters: lower-case letters, digits, dot, underscore, hyphen; starts with a letter or digit.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,59}$")]
    private static partial Regex LoginPattern();
}
