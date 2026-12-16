using CaratFlow.Api.Common.DI;
using Dapper;
using Microsoft.Extensions.Caching.Memory;

namespace CaratFlow.Api.Common.Clients;

public static class ClientStatus
{
    public const string Active = "ACTIVE";
    public const string Suspended = "SUSPENDED";
}

/// <summary>One row of <c>control.client</c>: what a request needs to open the right database.</summary>
public sealed record ClientRecord(long Id, string Code, string DbName, string Status)
{
    public bool IsActive => Status == ClientStatus.Active;
}

/// <summary>
/// Reads <c>control.client</c> with a short in-memory cache, so every request does not hit the
/// control database. A suspension therefore takes effect within <see cref="CacheFor"/>
/// (or at once after <see cref="Invalidate"/>).
/// </summary>
[Singleton]
public sealed class ClientDirectory(ControlDb controlDb, IMemoryCache cache)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

    private static string CacheKey(long clientId) => $"caratflow:client:{clientId}";

    public async ValueTask<ClientRecord?> GetAsync(long clientId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(CacheKey(clientId), out ClientRecord? cached)) return cached;

        const string sql = "SELECT id, code, db_name, status FROM control.client WHERE id = @Id";
        await using var conn = await controlDb.OpenAsync(ct);
        var record = await conn.QuerySingleOrDefaultAsync<ClientRecord>(
            new CommandDefinition(sql, new { Id = clientId }, cancellationToken: ct));

        // Unknown ids are cached too (as null), so a flood of bad-but-signed tokens cannot hammer the DB.
        cache.Set(CacheKey(clientId), record, CacheFor);
        return record;
    }

    /// <summary>Call after changing a client's status or db_name.</summary>
    public void Invalidate(long clientId) => cache.Remove(CacheKey(clientId));
}
