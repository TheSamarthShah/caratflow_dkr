using System.Globalization;
using System.Text;
using System.Text.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using Dapper;

namespace CaratFlow.Api.Common.Data;

// ============================================================================================
// The grid's query object as the UI sends it (docs/cf-ui-design.md §3, GridQuery): sort, filters,
// match, page. Field names are the UI's names (partyCode); the server maps them to SQL through a
// per-slice WHITELIST. Nothing the client sends is ever pasted into SQL: unknown fields and operators
// are rejected with 422, values always travel as parameters.
// ============================================================================================

public sealed record GridQueryRequest(
    IReadOnlyList<GridSort>? Sort,
    IReadOnlyDictionary<string, GridFilter>? Filters,
    string? Match,
    GridPage? Page);

public sealed record GridSort(string Field, string Dir);

/// <summary>Value/Value2 stay JSON until the column's declared type says how to read them.</summary>
public sealed record GridFilter(string Op, JsonElement? Value = null, JsonElement? Value2 = null);

public sealed record GridPage(int Index, int Size);

/// <summary>How a filter value is read and compared.</summary>
public enum GridColumnType
{
    Text,
    Number,
    Boolean,
    /// <summary>A <c>DATE</c> column; values are 'YYYY-MM-DD'.</summary>
    Date,
    /// <summary>A <c>TIMESTAMPTZ</c> column filtered by business date: compared as the IST calendar date.</summary>
    TimestampAsIstDate,
}

/// <param name="Sql">A server-owned SQL expression (e.g. <c>p.party_code</c>). Never built from input.</param>
public sealed record GridColumn(string Sql, GridColumnType Type, bool Sortable = true, bool Filterable = true);

/// <summary>The whitelist of one list endpoint: UI field name → SQL column.</summary>
/// <param name="TieBreaker">Unique column appended to every ORDER BY, so paging is stable (no row on two pages).</param>
public sealed class GridQueryMap(IReadOnlyDictionary<string, GridColumn> columns, string defaultOrder, string tieBreaker)
{
    public IReadOnlyDictionary<string, GridColumn> Columns { get; } =
        new Dictionary<string, GridColumn>(columns, StringComparer.OrdinalIgnoreCase);
    public string DefaultOrder { get; } = defaultOrder;
    public string TieBreaker { get; } = tieBreaker;
}

/// <summary>SQL fragments for one query. <see cref="Where"/> has no WHERE keyword (TRUE when empty).</summary>
public sealed record GridSql(string Where, string OrderBy, int Limit, int Offset, DynamicParameters Parameters);

public static class GridQuerySql
{
    public const int MaxPageSize = 500;
    public const int DefaultPageSize = 50;
    private const int MaxFilters = 20;
    private const int MaxInValues = 100;
    private const int MaxTextLength = 200;

    /// <summary>Business dates are Indian calendar dates (PostgreSQL itself runs in UTC).</summary>
    public const string BusinessTimeZone = "Asia/Kolkata";

    /// <summary>
    /// Builds WHERE / ORDER BY / paging for <paramref name="query"/>. <paramref name="parameters"/> may already
    /// hold the caller's own parameters (branch id…); ours are named <c>gq0</c>, <c>gq1</c>… so they never clash.
    /// </summary>
    public static GridSql Build(GridQueryRequest? query, GridQueryMap map, DynamicParameters? parameters = null)
    {
        query ??= new GridQueryRequest(null, null, null, null);
        var p = parameters ?? new DynamicParameters();
        var counter = 0;
        string Param(object? value)
        {
            var name = $"gq{counter++}";
            p.Add(name, value);
            return "@" + name;
        }

        // ---- filters
        var filters = query.Filters ?? new Dictionary<string, GridFilter>();
        if (filters.Count > MaxFilters) Fail("filters");
        var conditions = new List<string>();
        foreach (var (field, filter) in filters)
        {
            if (!map.Columns.TryGetValue(field, out var column) || !column.Filterable) Fail($"filters.{field}");
            conditions.Add(Condition(field, column, filter, Param));
        }
        var match = query.Match ?? "all";
        if (match is not ("all" or "any")) Fail("match");
        var where = conditions.Count == 0 ? "TRUE" : "(" + string.Join(match == "all" ? " AND " : " OR ", conditions) + ")";

        // ---- sort (whitelisted expressions only, then the tie-breaker)
        var order = new List<string>();
        foreach (var sort in query.Sort ?? [])
        {
            if (!map.Columns.TryGetValue(sort.Field ?? "", out var column) || !column.Sortable) Fail("sort");
            var dir = sort.Dir?.ToLowerInvariant() switch { "asc" => "ASC", "desc" => "DESC", _ => null };
            if (dir is null) Fail("sort");
            order.Add($"{column.Sql} {dir}");
        }
        if (order.Count == 0) order.Add(map.DefaultOrder);
        order.Add(map.TieBreaker);

        // ---- page
        var size = query.Page?.Size ?? DefaultPageSize;
        var index = query.Page?.Index ?? 0;
        if (size is < 1 or > MaxPageSize || index < 0) Fail("page");

        return new GridSql(where, string.Join(", ", order), size, checked(index * size), p);
    }

    private static string Condition(string field, GridColumn column, GridFilter filter, Func<object?, string> param)
    {
        var path = $"filters.{field}";
        var col = column.Type == GridColumnType.TimestampAsIstDate
            ? $"({column.Sql} AT TIME ZONE '{BusinessTimeZone}')::date"
            : column.Sql;
        var isText = column.Type == GridColumnType.Text;

        switch (filter.Op)
        {
            case "contains" or "startsWith" or "endsWith":
                if (!isText) Fail(path);
                var text = EscapeLike(ReadText(filter.Value, path));
                var pattern = filter.Op switch
                {
                    "contains" => $"%{text}%",
                    "startsWith" => $"{text}%",
                    _ => $"%{text}",
                };
                return $"{col} ILIKE {param(pattern)} ESCAPE '\\'";
            case "eq":
                return isText
                    ? $"lower({col}) = lower({param(Read(column.Type, filter.Value, path))})"
                    : $"{col} = {param(Read(column.Type, filter.Value, path))}";
            case "ne":
                return $"{col} IS DISTINCT FROM {param(Read(column.Type, filter.Value, path))}";
            case "gt":
                return $"{col} > {param(Read(column.Type, filter.Value, path))}";
            case "lt":
                return $"{col} < {param(Read(column.Type, filter.Value, path))}";
            case "between" when isText: // ignores case, as "eq" does
                return $"lower({col}) BETWEEN lower({param(Read(column.Type, filter.Value, path))}) AND lower({param(Read(column.Type, filter.Value2, path))})";
            case "between":
                return $"{col} BETWEEN {param(Read(column.Type, filter.Value, path))} AND {param(Read(column.Type, filter.Value2, path))}";
            case "in":
                var array = filter.Value ?? default;
                if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is 0 or > MaxInValues) Fail(path);
                var values = array.EnumerateArray().Select(v => Read(column.Type, v, path)).ToArray();
                // One typed array parameter: `= ANY(@p)` needs an array of the column's type, not object[].
                return $"{col} = ANY({param(TypedArray(column.Type, values))})";
            case "empty":
                return isText ? $"({col} IS NULL OR {col} = '')" : $"{col} IS NULL";
            default:
                Fail(path);
                return null!;
        }
    }

    /// <summary>Reads one JSON value as the column type declares it; 422 on <paramref name="path"/> if it doesn't fit.</summary>
    public static object Read(GridColumnType type, JsonElement? value, string path)
    {
        var v = value ?? default; // default(JsonElement) has ValueKind Undefined
        if (v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) Fail(path);
        try
        {
            switch (type)
            {
                case GridColumnType.Text:
                    return ReadText(v, path);
                case GridColumnType.Number:
                    // Decimal, never double: a weight filter of 12.345 must stay 12.345.
                    return v.ValueKind == JsonValueKind.Number
                        ? v.GetDecimal()
                        : decimal.Parse(v.GetString()!, NumberStyles.Number, CultureInfo.InvariantCulture);
                case GridColumnType.Boolean:
                    if (v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean();
                    Fail(path);
                    return null!;
                default: // Date, TimestampAsIstDate: a business date 'YYYY-MM-DD'
                    return DateOnly.ParseExact(v.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or OverflowException or ArgumentNullException)
        {
            Fail(path);
            return null!;
        }
    }

    private static string ReadText(JsonElement? value, string path)
    {
        var v = value ?? default;
        if (v.ValueKind != JsonValueKind.String) Fail(path);
        var text = v.GetString()!;
        if (text.Length > MaxTextLength) Fail(path);
        return text;
    }

    /// <summary>A typed array for <c>= ANY(@p)</c> (Npgsql needs string[], decimal[]…, not object[]).</summary>
    public static object TypedArray(GridColumnType type, object[] values) => type switch
    {
        GridColumnType.Text => values.Cast<string>().ToArray(),
        GridColumnType.Number => values.Cast<decimal>().ToArray(),
        GridColumnType.Boolean => values.Cast<bool>().ToArray(),
        _ => values.Cast<DateOnly>().ToArray(),
    };

    /// <summary>Makes % _ and \ literal inside a LIKE pattern (used with ESCAPE '\').</summary>
    public static string EscapeLike(string text)
    {
        var sb = new StringBuilder(text.Length + 4);
        foreach (var c in text)
        {
            if (c is '%' or '_' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string field) => AppErrors.Validation(MessageCodes.ValidationError, field: field);
}
