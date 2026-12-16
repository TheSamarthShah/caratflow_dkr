using System.Collections.Frozen;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using Dapper;
using Microsoft.Extensions.Caching.Memory;

namespace CaratFlow.Api.Core.Auth.Access;

/// <summary>What the current user may do, as the databases say right now (not as a token said at sign-in).</summary>
public sealed record UserAccessInfo(string Role, FrozenSet<string> Permissions)
{
    public bool Has(string permission) => Permissions.Contains(permission);
}

/// <summary>The current request's role and permissions. Loaded once per request by <see cref="UserAccessMiddleware"/>.</summary>
public interface IUserAccess
{
    /// <summary>Throws 401 when the user or their login is disabled or gone.</summary>
    ValueTask<UserAccessInfo> GetAsync(CancellationToken ct = default);

    /// <summary>403 <c>PERMISSION_DENIED</c> unless the user has <paramref name="permission"/>.
    /// <paramref name="field"/> marks the offending field for a check inside a save payload.</summary>
    ValueTask RequireAsync(string permission, string? field = null, CancellationToken ct = default);
}

/// <summary>
/// Role and is_active are read from the databases with a short cache (<see cref="CacheFor"/>), never from a
/// claim: a token lives 30 minutes, so a claim would let a demoted or disabled user keep their rights that long.
/// Both the client login (control DB) and the user (client DB) must be active.
/// </summary>
[Scoped]
public sealed class UserAccess(IClientContext context, IClientDb clientDb, ControlDb controlDb, IMemoryCache cache) : IUserAccess
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private UserAccessInfo? _current;

    public static string CacheKey(long clientId, string userId) => $"caratflow:user-access:{clientId}:{userId}";

    public async ValueTask<UserAccessInfo> GetAsync(CancellationToken ct = default)
    {
        if (_current is not null) return _current;

        var key = CacheKey(context.ClientId, context.UserId);
        // Cached as a nullable "row" so a disabled user is not re-read on every request either.
        if (!cache.TryGetValue(key, out UserAccessInfo? info))
        {
            info = await LoadAsync(ct);
            cache.Set(key, info, CacheFor);
        }

        if (info is null) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        return _current = info;
    }

    public async ValueTask RequireAsync(string permission, string? field = null, CancellationToken ct = default)
    {
        var info = await GetAsync(ct);
        if (!info.Has(permission)) AppErrors.Forbidden(MessageCodes.PermissionDenied, field: field);
    }

    private async Task<UserAccessInfo?> LoadAsync(CancellationToken ct)
    {
        bool loginActive;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            loginActive = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM control.client_login
                               WHERE client_id = @ClientId AND user_id = @UserId AND is_active)
                """, new { context.ClientId, context.UserId }, cancellationToken: ct));
        }
        if (!loginActive) return null;

        await using var db = await clientDb.OpenAsync(ct);
        var user = await db.QuerySingleOrDefaultAsync<UserRoleRow>(new CommandDefinition(
            "SELECT role FROM core.users WHERE id = @Id AND is_active",
            new { Id = context.UserId }, cancellationToken: ct));

        // A NULL or unknown role is still an active user: read-only.
        return user is null ? null : new UserAccessInfo(user.Role ?? "", RolePermissions.For(user.Role));
    }

    private sealed record UserRoleRow(string? Role);
}

/// <summary>
/// Runs after authentication on every authenticated request: a disabled user gets 401 everywhere, not only on
/// endpoints that name a permission. It also loads the access info the permission handler then reads.
/// </summary>
public sealed class UserAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IUserAccess access)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            await access.GetAsync(context.RequestAborted);
        }
        await next(context);
    }
}
