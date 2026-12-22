using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using Dapper;
using Microsoft.Extensions.Caching.Memory;

namespace CaratFlow.Api.Common.Services;

public sealed record ClientMessageItem(
    string Severity,
    string DisplayType,
    string? Title,
    string Text);

public sealed record ClientMessageBundle(
    string Lang,
    DateTimeOffset Version,
    IReadOnlyDictionary<string, ClientMessageItem> Messages);
/// <summary>System-wide messages, read from the control database (shared by all clients).</summary>
[Singleton]
public sealed class MessageService(
    ControlDb controlDb,
    IMemoryCache cache)
{
    private const string CacheKey = "caratflow:app_messages_cache";

    private sealed record CachedMessageRow(
        string Code,
        string Scope,
        string Severity,
        string DisplayType,
        string LangCode,
        string? Title,
        string MessageText,
        DateTimeOffset UpdatedAt);

    private sealed record MessageCachePayload(
        Dictionary<(string Code, string Lang), CachedMessageRow> Lookup,
        DateTimeOffset Version);

    public async Task<ApiMessage> GetAsync(
        string code,
        string lang = "en",
        string? field = null,
        IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken ct = default)
    {
        var payload = await GetCacheAsync(ct);
        var normalizedLang = MessageUtil.NormalizeLang(lang);

        if (!payload.Lookup.TryGetValue((code, normalizedLang), out var row) &&
            !payload.Lookup.TryGetValue((code, "en"), out row))
        {
            return new ApiMessage(code, "ERROR", "TOAST", null, code, field, parameters);
        }

        parameters = ResolveKeys(parameters, payload, normalizedLang);
        var formattedText = MessageUtil.Format(row.MessageText, parameters);

        return new ApiMessage(
            row.Code,
            row.Severity,
            row.DisplayType,
            row.Title,
            formattedText,
            field,
            parameters);
    }

    /// <summary>
    /// A <see cref="MessageKeys"/> parameter becomes its captions in the message's language, joined by ", ": a message can
    /// name several fields ("Legal name, GSTIN") without English text in the code. The answer carries the joined text.
    /// </summary>
    private static IReadOnlyDictionary<string, object?>? ResolveKeys(
        IReadOnlyDictionary<string, object?>? parameters, MessageCachePayload payload, string lang)
    {
        if (parameters is null || !parameters.Values.Any(v => v is MessageKeys)) return parameters;

        return parameters.ToDictionary(kv => kv.Key, kv => kv.Value is MessageKeys keys
            ? string.Join(", ", keys.Codes.Select(code =>
                payload.Lookup.TryGetValue((code, lang), out var row) || payload.Lookup.TryGetValue((code, "en"), out row)
                    ? row.MessageText
                    : code))
            : kv.Value);
    }

    public async Task<ClientMessageBundle> GetClientBundleAsync(string lang = "en", CancellationToken ct = default)
    {
        var payload = await GetCacheAsync(ct);
        var normalizedLang = MessageUtil.NormalizeLang(lang);

        var result = new Dictionary<string, ClientMessageItem>();

        foreach (var row in payload.Lookup.Values.Where(r => r.Scope is "CLIENT" or "BOTH" && r.LangCode == "en"))
        {
            result[row.Code] = new ClientMessageItem(row.Severity, row.DisplayType, row.Title, row.MessageText);
        }

        if (normalizedLang != "en")
        {
            foreach (var row in payload.Lookup.Values.Where(r => r.Scope is "CLIENT" or "BOTH" && r.LangCode == normalizedLang))
            {
                result[row.Code] = new ClientMessageItem(row.Severity, row.DisplayType, row.Title, row.MessageText);
            }
        }

        return new ClientMessageBundle(normalizedLang, payload.Version, result);
    }

    public void InvalidateCache() => cache.Remove(CacheKey);

    private async Task<MessageCachePayload> GetCacheAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out MessageCachePayload? cached) && cached is not null)
            return cached;

        const string sql = """
            SELECT
                m.code,
                m.scope,
                m.severity,
                m.display_type,
                t.lang_code,
                t.title,
                t.message_text,
                GREATEST(m.updated_at, t.updated_at) AS updated_at
            FROM core.app_messages m
            JOIN core.app_message_translations t ON t.message_code = m.code
            JOIN core.languages l ON l.code = t.lang_code
            WHERE m.is_active = TRUE
              AND l.is_active = TRUE;
            """;

        await using var conn = await controlDb.OpenAsync(ct);
        var rows = (await conn.QueryAsync<CachedMessageRow>(
            new CommandDefinition(sql, cancellationToken: ct))).ToList();

        var lookup = rows.ToDictionary(r => (r.Code, r.LangCode.ToLowerInvariant()));
        var version = rows.Count > 0 ? rows.Max(r => r.UpdatedAt) : DateTimeOffset.UtcNow;

        var payload = new MessageCachePayload(lookup, version);
        cache.Set(CacheKey, payload, TimeSpan.FromHours(12));
        return payload;
    }
}