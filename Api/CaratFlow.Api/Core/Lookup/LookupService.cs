using System.Text.Json;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using Dapper;

namespace CaratFlow.Api.Core.Lookup;

public sealed record LookupPage(int Index, int Size);
public sealed record LookupSearchRequest(string? Text, bool Exact, Dictionary<string, JsonElement>? Params, LookupPage? Page);
public sealed record LookupResolveRequest(List<JsonElement>? Values, Dictionary<string, JsonElement>? Params);
public sealed record LookupColumnResponse(string Field, string Label, string Type, int? Width);
public sealed record LookupSearchResponse(IReadOnlyList<IDictionary<string, object?>> Rows, long Total, IReadOnlyList<LookupColumnResponse> Columns);

/// <summary>All registered lookups by id. Built once; a duplicate id is a startup error, not a silent override.</summary>
[Singleton]
public sealed class LookupRegistry
{
    private readonly Dictionary<string, LookupDefinition> _byId = new(StringComparer.Ordinal);

    public LookupRegistry(IEnumerable<ILookupProvider> providers)
    {
        foreach (var def in providers.SelectMany(p => p.Lookups))
        {
            if (!def.Columns.Any(c => c.Field == def.ValueField))
                throw new InvalidOperationException($"Lookup '{def.Id}': ValueField '{def.ValueField}' is not one of its columns.");
            if (def.SearchFields.Concat(def.ExactFields).Any(f => def.Columns.All(c => c.Field != f)))
                throw new InvalidOperationException($"Lookup '{def.Id}': a search/exact field is not one of its columns.");
            if (!_byId.TryAdd(def.Id, def))
                throw new InvalidOperationException($"Lookup '{def.Id}' is registered twice.");
        }
    }

    public LookupDefinition? Find(string id) => _byId.GetValueOrDefault(id);
}

/// <summary>Runs searches and resolves for <c>POST /api/lookup/{id}</c>. Read-only: never writes.</summary>
[Scoped]
public sealed class LookupService(LookupRegistry registry, IClientDb db, IClientContext context)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    private const int MaxResolveValues = 500;
    private const int MaxTextLength = 100;

    public async Task<LookupSearchResponse> SearchAsync(string id, LookupSearchRequest request, CancellationToken ct)
    {
        var def = Require(id);
        var size = request.Page?.Size ?? DefaultPageSize;
        var index = request.Page?.Index ?? 0;
        if (size is < 1 or > MaxPageSize || index < 0) AppErrors.Validation(MessageCodes.ValidationError, field: "page");
        var text = (request.Text ?? "").Trim();
        if (text.Length > MaxTextLength) AppErrors.Validation(MessageCodes.ValidationError, field: "text");

        var p = new DynamicParameters();
        var where = CommonWhere(def, request.Params, p);
        if (def.ActiveColumn is not null) where.Add($"{def.ActiveColumn} = TRUE");

        if (request.Exact)
        {
            // Exact: the code / phone / barcode the user typed and pressed Enter on. Case-insensitive.
            if (text.Length == 0 || def.ExactFields.Count == 0) return Empty(def);
            p.Add("lk_text", text);
            where.Add("(" + string.Join(" OR ", def.ExactFields.Select(f => $"lower({Sql(def, f)}) = lower(@lk_text)")) + ")");
        }
        else if (text.Length > 0)
        {
            p.Add("lk_text", $"%{GridQuerySql.EscapeLike(text)}%");
            where.Add("(" + string.Join(" OR ", def.SearchFields.Select(f => $"{Sql(def, f)} ILIKE @lk_text ESCAPE '\\'")) + ")");
        }

        await using var conn = await db.OpenAsync(ct);
        var page = await conn.QueryPageAsync<dynamic>(
            SelectList(def), def.From, string.Join(" AND ", where),
            new GridSql("TRUE", def.OrderBy, size, index * size, p), ct);

        return new LookupSearchResponse(page.Rows.Select(ToRow).ToList(), page.Total, Columns(def));
    }

    /// <summary>Rows for stored values (Edit/Detail load, grids): one call for all of them, never N calls.</summary>
    public async Task<IReadOnlyList<IDictionary<string, object?>>> ResolveAsync(string id, LookupResolveRequest request, CancellationToken ct)
    {
        var def = Require(id);
        var values = request.Values ?? [];
        if (values.Count == 0) return [];
        if (values.Count > MaxResolveValues) AppErrors.Validation(MessageCodes.ValidationError, field: "values");

        var p = new DynamicParameters();
        var where = CommonWhere(def, request.Params, p);
        var typed = values.Select(v => GridQuerySql.Read(def.ValueType, v, "values")).ToArray();
        p.Add("lk_values", GridQuerySql.TypedArray(def.ValueType, typed));
        where.Add($"{Sql(def, def.ValueField)} = ANY(@lk_values)");

        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync(new CommandDefinition(
            $"SELECT {SelectList(def)} FROM {def.From} WHERE {string.Join(" AND ", where)}", p, cancellationToken: ct));
        return rows.Select(r => (IDictionary<string, object?>)ToRow(r)).ToList();
    }

    private LookupDefinition Require(string id)
    {
        var def = registry.Find(id);
        if (def is null) AppErrors.NotFound(MessageCodes.LookupNotRegistered, new { Id = id });
        return def;
    }

    /// <summary>Base rule + branch isolation + declared params. Unknown params are refused, not ignored.</summary>
    private List<string> CommonWhere(LookupDefinition def, Dictionary<string, JsonElement>? sent, DynamicParameters p)
    {
        var where = new List<string>();
        if (def.BaseWhere is not null) where.Add(def.BaseWhere);
        if (def.BranchColumn is not null)
        {
            // From the JWT (IClientContext), never from the request.
            p.Add("lk_branch", context.BranchId);
            where.Add($"({def.BranchColumn} IS NULL OR {def.BranchColumn} = @lk_branch)");
        }

        var declared = def.Params ?? new Dictionary<string, LookupParamDef>();
        foreach (var name in (sent ?? []).Keys)
        {
            if (!declared.ContainsKey(name)) AppErrors.Validation(MessageCodes.ValidationError, field: $"params.{name}");
        }
        var i = 0;
        foreach (var (name, param) in declared)
        {
            var hasValue = sent is not null && sent.TryGetValue(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                && !(v.ValueKind == JsonValueKind.String && v.GetString() == "");
            if (!hasValue)
            {
                if (param.Required) AppErrors.Validation(MessageCodes.LookupParamRequired, field: $"params.{name}");
                continue;
            }
            var paramName = $"lk_p{i++}";
            p.Add(paramName, GridQuerySql.Read(param.Type, sent![name], $"params.{name}"));
            where.Add($"{param.Sql} = @{paramName}");
        }
        return where;
    }

    private static string Sql(LookupDefinition def, string field) => def.Columns.First(c => c.Field == field).Sql;

    // Aliases are double-quoted so PostgreSQL keeps their case: the row keys are the UI field names.
    private static string SelectList(LookupDefinition def) =>
        string.Join(", ", def.Columns.Select(c => $"{c.Sql} AS \"{c.Field}\""));

    private static IReadOnlyList<LookupColumnResponse> Columns(LookupDefinition def) =>
        def.Columns.Select(c => new LookupColumnResponse(c.Field, c.Label, c.Type, c.Width)).ToList();

    private static LookupSearchResponse Empty(LookupDefinition def) => new([], 0, Columns(def));

    /// <summary>Dapper's dynamic row is an IDictionary underneath; copy it so it serializes as a plain object.</summary>
    private static IDictionary<string, object?> ToRow(dynamic row) =>
        new Dictionary<string, object?>((IDictionary<string, object?>)row);
}
