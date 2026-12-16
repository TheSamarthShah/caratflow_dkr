using System.Net;
using System.Text.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Lookup;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// POST /api/lookup/{id}: server-registered lookups only, with role, active and branch rules applied
/// by the server whatever the client sends (docs/cf-ui-design.md §6b).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class LookupTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly HttpClient _http = db.App.CreateClient();
    private TestClient Client => db.ClientB;
    private string _token = "";
    private long _inactiveId, _otherBranchId;

    public async Task InitializeAsync()
    {
        await using (var conn = db.OpenClient(Client))
        {
            await conn.ExecuteAsync("""
                INSERT INTO core.parties (party_code, name, phone, is_customer, is_supplier, is_active, branch_id) VALUES
                  ('LK-C1', 'Lkram Soni',    '9825011101', TRUE,  FALSE, TRUE,  NULL),
                  ('LK-C2', 'Lkram Old',     '9825011102', TRUE,  FALSE, FALSE, NULL),
                  ('LK-S1', 'Lkram Bullion', '9825011103', FALSE, TRUE,  TRUE,  NULL),
                  ('LK-O1', 'Lkram Other',   '9825011104', TRUE,  FALSE, TRUE,  @Other)
                ON CONFLICT (party_code) DO NOTHING
                """, new { Other = Client.OtherBranchId });
            _inactiveId = await conn.ExecuteScalarAsync<long>("SELECT id FROM core.parties WHERE party_code = 'LK-C2'");
            _otherBranchId = await conn.ExecuteScalarAsync<long>("SELECT id FROM core.parties WHERE party_code = 'LK-O1'");
        }
        _token = (await _http.LoginAsync(Client)).AccessToken; // the cashier works at the home branch
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<LookupSearchResponse> Search(string id, object body)
    {
        var response = await _http.SendJsonAsync($"/api/lookup/{id}", body, _token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadAsync<LookupSearchResponse>()).Data!;
    }

    private static string[] Codes(LookupSearchResponse r) =>
        r.Rows.Select(row => ((JsonElement)row["partyCode"]!).GetString()!).Order().ToArray();

    [Fact]
    public async Task Search_returns_active_customers_of_this_branch_only()
    {
        var result = await Search("party.customer", new { text = "lkram" });
        // Not the inactive one, not the supplier, not the other branch's customer.
        Assert.Equal(["LK-C1"], Codes(result));
        Assert.Equal(1, result.Total);
        Assert.Contains(result.Columns, c => c.Field == "partyCode" && c.Label == "PARTY_CODE");

        Assert.Equal(["LK-C1", "LK-S1"], Codes(await Search("party.any", new { text = "LKRAM" })));
    }

    [Fact]
    public async Task Exact_matches_code_or_phone_case_insensitively()
    {
        Assert.Equal(["LK-C1"], Codes(await Search("party.customer", new { text = "lk-c1", exact = true })));
        Assert.Equal(["LK-C1"], Codes(await Search("party.customer", new { text = "9825011101", exact = true })));
        Assert.Empty(Codes(await Search("party.customer", new { text = "Lkram", exact = true })));
    }

    [Fact]
    public async Task Like_wildcards_typed_by_the_user_are_literal()
    {
        Assert.Equal(0, (await Search("party.any", new { text = "%" })).Total);
        Assert.Equal(0, (await Search("party.any", new { text = "_" })).Total);
    }

    [Fact]
    public async Task Resolve_finds_an_inactive_party_but_never_another_branch()
    {
        var response = await _http.SendJsonAsync("/api/lookup/party.customer/resolve",
            new { values = new[] { _inactiveId, _otherBranchId } }, _token);
        var rows = (await response.ReadAsync<List<Dictionary<string, JsonElement>>>()).Data!;
        Assert.Equal(["LK-C2"], rows.Select(r => r["partyCode"].GetString()));
    }

    [Fact]
    public async Task Unknown_lookup_is_404_and_unknown_param_is_422()
    {
        var unknown = await _http.SendJsonAsync("/api/lookup/core.users", new { text = "a" }, _token);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(MessageCodes.LookupNotRegistered, (await unknown.ReadAsync<object>()).Messages[0].Code);

        var badParam = await _http.SendJsonAsync("/api/lookup/party.any",
            new { text = "a", @params = new { branchId = 99 } }, _token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badParam.StatusCode);
        Assert.Equal("params.branchId", (await badParam.ReadAsync<object>()).Messages[0].Field);
    }

    [Fact]
    public async Task Purity_lookup_filters_by_its_declared_param()
    {
        var silver = await Search("purity", new { text = "", @params = new { metalType = "SILVER" } });
        Assert.NotEmpty(silver.Rows);
        Assert.All(silver.Rows, r => Assert.Equal("SILVER", ((JsonElement)r["metalType"]!).GetString()));
    }

    [Fact]
    public async Task Lookup_requires_a_login()
    {
        var anonymous = await _http.PostAsync("/api/lookup/party.any", JsonContent(new { text = "a" }));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private static StringContent JsonContent(object body) =>
        new(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
}
