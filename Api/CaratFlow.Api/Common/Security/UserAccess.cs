using System.Collections.Concurrent;
using System.Collections.Frozen;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using Dapper;

namespace CaratFlow.Api.Common.Security;

/// <summary>The acting user's role and permissions, read from <c>core.users</c> in the client database.</summary>
public sealed record UserAccess(string Role, bool IsActive, FrozenSet<string> Permissions)
{
    public bool Has(string permission) => IsActive && Permissions.Contains(permission);
}

/// <summary>
/// Role and <c>is_active</c> per (client, user), kept for <see cref="CacheFor"/>. Deliberately NOT a JWT claim:
/// a claim would live as long as the token (30 min) and refresh, while this re-reads the database, so a demoted
/// or disabled user loses access within <see cref="CacheFor"/>. Uses <see cref="TimeProvider"/> so tests can
/// move time forward. One entry per user who called the API: a client has tens of users, so no eviction pass.
/// </summary>
[Singleton]
public sealed class UserAccessCache(TimeProvider time)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<(long ClientId, string UserId), (UserAccess Access, DateTimeOffset Until)> _entries = new();

    public bool TryGet(long clientId, string userId, out UserAccess access)
    {
        if (_entries.TryGetValue((clientId, userId), out var entry) && entry.Until > time.GetUtcNow())
        {
            access = entry.Access;
            return true;
        }
        access = null!;
        return false;
    }

    public void Set(long clientId, string userId, UserAccess access) =>
        _entries[(clientId, userId)] = (access, time.GetUtcNow() + CacheFor);

    /// <summary>Call after changing a user's role or is_active, so this instance applies it at once.</summary>
    public void Invalidate(long clientId, string userId) => _entries.TryRemove((clientId, userId), out _);
}

public interface IUserAccessService
{
    /// <summary>The current request's user. A user missing from <c>core.users</c> comes back inactive.</summary>
    ValueTask<UserAccess> GetAsync(CancellationToken ct = default);

    /// <summary>403 <c>PERMISSION_DENIED</c> (with <paramref name="field"/> for a field-level right) unless allowed.</summary>
    ValueTask RequireAsync(string permission, string? field = null, CancellationToken ct = default);
}

[Scoped]
public sealed class UserAccessService(IClientContext context, IClientDb db, UserAccessCache cache) : IUserAccessService
{
    private UserAccess? _current;

    public async ValueTask<UserAccess> GetAsync(CancellationToken ct = default)
    {
        if (_current is not null) return _current;
        if (cache.TryGet(context.ClientId, context.UserId, out var cached)) return _current = cached;

        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(string Role, bool IsActive)?>(new CommandDefinition(
            "SELECT role, is_active FROM core.users WHERE id = @Id",
            new { Id = context.UserId }, cancellationToken: ct));

        var access = row is { } r
            ? new UserAccess(r.Role, r.IsActive, RolePermissions.For(r.Role))
            : new UserAccess("", false, FrozenSet<string>.Empty);
        cache.Set(context.ClientId, context.UserId, access);
        return _current = access;
    }

    public async ValueTask RequireAsync(string permission, string? field = null, CancellationToken ct = default)
    {
        var access = await GetAsync(ct);
        if (!access.Has(permission)) AppErrors.Forbidden(MessageCodes.PermissionDenied, field: field);
    }
}

/// <summary>
/// Runs after <see cref="ClientStatusMiddleware"/>: a signed-in user who was disabled (or deleted) gets
/// 401 on every endpoint within <see cref="UserAccessCache.CacheFor"/>, even with a token that is still valid.
/// The UI then goes to sign-in; refresh refuses the session too (see RefreshTokenService).
/// </summary>
public sealed class UserStatusMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IUserAccessService access)
    {
        if (context.User.Identity?.IsAuthenticated == true && !(await access.GetAsync(context.RequestAborted)).IsActive)
        {
            AppErrors.Unauthorized(MessageCodes.Unauthorized);
        }
        await next(context);
    }
}
