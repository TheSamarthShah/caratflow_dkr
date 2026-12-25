using System.Text.Json;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// GridQuery → SQL. The client chooses fields, operators and values; only whitelisted SQL and
/// parameters may come out. Unit tests check the text, the database test checks it really runs.
/// </summary>
public sealed class GridQuerySqlTests
{
    internal static readonly GridQueryMap Map = new(new Dictionary<string, GridColumn>
    {
        ["partyCode"] = new("p.party_code", GridColumnType.Text),
        ["name"] = new("p.name", GridColumnType.Text),
        ["isCustomer"] = new("p.is_customer", GridColumnType.Boolean),
        ["creditLimit"] = new("p.credit_limit_inr", GridColumnType.Number),
        ["createdOn"] = new("p.created_at", GridColumnType.TimestampAsIstDate),
        ["phone"] = new("p.phone", GridColumnType.Text, Sortable: false),
    }, defaultOrder: "p.name", tieBreaker: "p.id");

    private static GridQueryRequest Query(string json) =>
        JsonSerializer.Deserialize<GridQueryRequest>(json, JsonSerializerOptions.Web)!;

    private static string FieldOf(Action act) => Assert.Throws<AppException>(act).Errors[0].Field!;

    [Fact]
    public void Empty_query_uses_the_default_order_plus_tie_breaker_and_first_page()
    {
        var sql = GridQuerySql.Build(null, Map);
        Assert.Equal("TRUE", sql.Where);
        Assert.Equal("p.name, p.id", sql.OrderBy);
        Assert.Equal((GridQuerySql.DefaultPageSize, 0), (sql.Limit, sql.Offset));
    }

    [Fact]
    public void Filters_become_parameters_never_sql_text()
    {
        var sql = GridQuerySql.Build(Query("""
            { "filters": { "name": { "op": "contains", "value": "50%_off\\" },
                           "isCustomer": { "op": "eq", "value": true },
                           "creditLimit": { "op": "between", "value": "1000.50", "value2": 5000 } },
              "match": "all", "sort": [{ "field": "partyCode", "dir": "desc" }], "page": { "index": 2, "size": 25 } }
            """), Map);

        Assert.Equal(
            "(p.name ILIKE @gq0 ESCAPE '\\' AND p.is_customer = @gq1 AND p.credit_limit_inr BETWEEN @gq2 AND @gq3)",
            sql.Where);
        Assert.Equal("%50\\%\\_off\\\\%", sql.Parameters.Get<string>("gq0")); // % _ \ are literal
        Assert.True(sql.Parameters.Get<bool>("gq1"));
        Assert.Equal(1000.50m, sql.Parameters.Get<decimal>("gq2"));
        Assert.Equal("p.party_code DESC, p.id", sql.OrderBy);
        Assert.Equal((25, 50), (sql.Limit, sql.Offset));
    }

    [Fact]
    public void Match_any_joins_with_or_and_text_eq_ignores_case()
    {
        var sql = GridQuerySql.Build(Query("""
            { "filters": { "partyCode": { "op": "eq", "value": "p001" }, "phone": { "op": "empty" } }, "match": "any" }
            """), Map);
        Assert.Equal("(lower(p.party_code) = lower(@gq0) OR (p.phone IS NULL OR p.phone = ''))", sql.Where);
    }

    [Fact]
    public void Text_between_ignores_case_too()
    {
        var sql = GridQuerySql.Build(Query("""{ "filters": { "partyCode": { "op": "between", "value": "p001", "value2": "p040" } } }"""), Map);
        Assert.Equal("(lower(p.party_code) BETWEEN lower(@gq0) AND lower(@gq1))", sql.Where);
    }

    [Theory]
    [InlineData("""{ "filters": { "password_hash": { "op": "eq", "value": "x" } } }""", "filters.password_hash")]
    [InlineData("""{ "filters": { "name": { "op": "regex", "value": "x" } } }""", "filters.name")]
    [InlineData("""{ "filters": { "creditLimit": { "op": "contains", "value": "1" } } }""", "filters.creditLimit")]
    [InlineData("""{ "filters": { "creditLimit": { "op": "gt", "value": "lots" } } }""", "filters.creditLimit")]
    [InlineData("""{ "filters": { "createdOn": { "op": "eq", "value": "16/12/2026" } } }""", "filters.createdOn")]
    [InlineData("""{ "filters": { "isCustomer": { "op": "eq", "value": "yes" } } }""", "filters.isCustomer")]
    [InlineData("""{ "filters": { "name": { "op": "eq" } } }""", "filters.name")]
    [InlineData("""{ "sort": [{ "field": "name; DROP TABLE core.parties", "dir": "asc" }] }""", "sort")]
    [InlineData("""{ "sort": [{ "field": "name", "dir": "asc; --" }] }""", "sort")]
    [InlineData("""{ "sort": [{ "field": "phone", "dir": "asc" }] }""", "sort")]
    [InlineData("""{ "match": "none" }""", "match")]
    [InlineData("""{ "page": { "index": 0, "size": 501 } }""", "page")]
    [InlineData("""{ "page": { "index": -1, "size": 10 } }""", "page")]
    public void Anything_off_the_whitelist_is_a_422_on_its_path(string json, string field) =>
        Assert.Equal(field, FieldOf(() => GridQuerySql.Build(Query(json), Map)));

    [Fact]
    public void In_uses_one_typed_array_parameter()
    {
        var sql = GridQuerySql.Build(Query("""{ "filters": { "creditLimit": { "op": "in", "value": [1, "2.5"] } } }"""), Map);
        Assert.Equal("(p.credit_limit_inr = ANY(@gq0))", sql.Where);
        Assert.Equal([1m, 2.5m], sql.Parameters.Get<decimal[]>("gq0"));
    }
}

/// <summary>The generated SQL runs on PostgreSQL, and the slice's base filter can't be widened by "any".</summary>
[Collection(DatabaseCollection.Name)]
public sealed class GridPagingDbTests(PostgresFixture db)
{
    [Fact]
    public async Task Builds_runnable_sql_for_every_operator_and_keeps_the_base_filter()
    {
        await using var conn = db.OpenClient(db.ClientC);
        await conn.OpenAsync();
        await conn.ExecuteAsync("""
            INSERT INTO core.parties (party_code, name, phone, is_customer, credit_limit_inr) VALUES
              ('GQ-1', 'Gq Alpha', '111', TRUE, 100), ('GQ-2', 'Gq Beta', NULL, TRUE, 200), ('GQ-3', 'Gq Gamma', '333', FALSE, 300)
            ON CONFLICT (party_code) DO NOTHING
            """);
        var today = DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");

        var grid = GridQuerySql.Build(JsonSerializer.Deserialize<GridQueryRequest>($$"""
            { "filters": {
                "name": { "op": "startsWith", "value": "gq" },
                "creditLimit": { "op": "in", "value": [100, 200, 300] },
                "createdOn": { "op": "between", "value": "{{today}}", "value2": "{{today}}" },
                "partyCode": { "op": "ne", "value": "GQ-9" } },
              "match": "all", "sort": [{ "field": "creditLimit", "dir": "desc" }], "page": { "index": 0, "size": 2 } }
            """, JsonSerializerOptions.Web), GridQuerySqlTests.Map);
        var page = await conn.QueryPageAsync<string>("p.party_code", "core.parties p", "p.party_code LIKE 'GQ-%'", grid);
        Assert.Equal(3, page.Total);
        Assert.Equal(["GQ-3", "GQ-2"], page.Rows);
        Assert.Equal(new Common.Models.PaginationMeta(1, 2, 3, 2), page.Meta);

        // match:any with a filter that matches every party still stays inside the base filter.
        var any = GridQuerySql.Build(JsonSerializer.Deserialize<GridQueryRequest>("""
            { "filters": { "phone": { "op": "empty" }, "isCustomer": { "op": "eq", "value": false } }, "match": "any" }
            """, JsonSerializerOptions.Web), GridQuerySqlTests.Map);
        var anyPage = await conn.QueryPageAsync<string>("p.party_code", "core.parties p", "p.party_code LIKE 'GQ-%'", any);
        Assert.Equal(["GQ-2", "GQ-3"], anyPage.Rows.Order());
    }
}
