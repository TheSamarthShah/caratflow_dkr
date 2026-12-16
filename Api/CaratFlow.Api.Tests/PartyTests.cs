using System.Net;
using System.Text.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Parties;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Party master end to end over HTTP: paged list, get, save (one record per call) with row_version (D4),
/// PAN encryption (D7), branch isolation (D2) and no hard delete (D12).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PartyTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly HttpClient _http = db.App.CreateClient();
    private TestClient Client => db.ClientA;
    private string _token = "";
    private long _otherBranchParty;

    public async Task InitializeAsync()
    {
        // A manager: these tests set credit/metal limits (D14). Roles are covered in AccessTests.
        _token = (await _http.LoginAsAsync(Client, RoleLogins.Manager)).AccessToken;
        await using var conn = db.OpenClient(Client);
        _otherBranchParty = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, is_customer, branch_id) VALUES ('PT-OTHER', 'Pt Other Branch', TRUE, @B)
            ON CONFLICT (party_code) DO UPDATE SET name = EXCLUDED.name RETURNING id
            """, new { B = Client.OtherBranchId });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static object NewParty(string code, object? overrides = null)
    {
        var item = new Dictionary<string, object?>
        {
            ["partyCode"] = code, ["name"] = $"Pt {code}", ["isCustomer"] = true, ["isActive"] = true,
            ["creditLimitInr"] = 50000.50m, ["metalLimitGrams"] = 25.125m,
        };
        foreach (var p in overrides?.GetType().GetProperties() ?? []) item[p.Name] = p.GetValue(overrides);
        return item;
    }

    private Task<HttpResponseMessage> Save(object? add = null, object? update = null, object? delete = null) =>
        _http.SendJsonAsync("/api/parties/save", new
        {
            add = add is null ? Array.Empty<object>() : [add],
            update = update is null ? Array.Empty<object>() : [update],
            delete = delete is null ? Array.Empty<object>() : [delete],
        }, _token);

    private async Task<MasterSaveResponse<long>> SaveOk(object? add = null, object? update = null)
    {
        var response = await Save(add, update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadAsync<MasterSaveResponse<long>>()).Data!;
    }

    private async Task<PartyDto> Get(long id) =>
        (await (await _http.SendJsonAsync($"/api/parties/{id}", null, _token, HttpMethod.Get)).ReadAsync<PartyDto>()).Data!;

    private static async Task<List<(string Code, string? Field)>> Errors(HttpResponseMessage response) =>
        (await response.ReadAsync<object>()).Messages.Select(m => (m.Code, m.Field)).ToList();

    [Fact]
    public async Task Add_normalises_derives_the_gst_state_and_encrypts_the_pan()
    {
        var saved = await SaveOk(NewParty("pt-add1", new { gstin = "24abcde1234f1z5", pan = "abcde1234f", panChanged = true, phone = "98250 11122" }));
        var id = Assert.Single(saved.InsertedKeys);
        Assert.Equal(1, saved.RowVersions[id.ToString()]);

        var party = await Get(id);
        Assert.Equal("PT-ADD1", party.PartyCode);          // codes are stored upper-case
        Assert.Equal("24ABCDE1234F1Z5", party.Gstin);
        Assert.Equal("24", party.StateCode);               // from the GSTIN's first two digits
        Assert.Equal("9825011122", party.Phone);           // separators removed: exact phone lookup works
        Assert.Equal("234F", party.PanLast4);
        Assert.Equal(50000.50m, party.CreditLimitInr);
        Assert.Equal(25.125m, party.MetalLimitGrams);

        await using var conn = db.OpenClient(Client);
        var row = await conn.QuerySingleAsync("SELECT pan_enc, pan_hmac, branch_id FROM core.parties WHERE id = @id", new { id });
        Assert.NotNull(row.pan_enc);
        Assert.DoesNotContain("ABCDE1234F", System.Text.Encoding.UTF8.GetString((byte[])row.pan_enc));
        Assert.Null(row.branch_id);                        // D12: new parties are shared by every branch
    }

    [Fact]
    public async Task Update_checks_row_version_keeps_the_pan_and_never_changes_the_code()
    {
        var id = (await SaveOk(NewParty("PT-UPD1", new { pan = "ABCDE1234F", panChanged = true }))).InsertedKeys[0];
        var loaded = await Get(id);

        var saved = await SaveOk(update: new
        {
            id, partyCode = "HACKED", name = "Pt renamed", isCustomer = true, isActive = true,
            creditLimitInr = 0, metalLimitGrams = 0, rowVersion = loaded.RowVersion, panChanged = false,
        });
        Assert.Equal(loaded.RowVersion + 1, saved.RowVersions[id.ToString()]);
        var after = await Get(id);
        Assert.Equal(("PT-UPD1", "Pt renamed", "234F"), (after.PartyCode, after.Name, after.PanLast4));

        // A second save with the OLD version: someone else saved in between → 409, nothing changes.
        var stale = await Save(update: new { id, name = "Pt stale", isCustomer = true, isActive = true, rowVersion = loaded.RowVersion });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(MessageCodes.ConcurrencyConflict, (await Errors(stale))[0].Code);
        Assert.Equal("Pt renamed", (await Get(id)).Name);
    }

    [Fact]
    public async Task Omitting_is_active_never_deactivates_a_party()
    {
        var add = new Dictionary<string, object?> { ["partyCode"] = "PT-ACT1", ["name"] = "Pt active", ["isCustomer"] = true };
        var id = (await SaveOk(add)).InsertedKeys[0];
        var loaded = await Get(id);
        Assert.True(loaded.IsActive);                       // omitted on add = active

        await SaveOk(update: new { id, name = "Pt still active", isCustomer = true, rowVersion = loaded.RowVersion });
        Assert.True((await Get(id)).IsActive);              // omitted on update = unchanged
    }

    [Fact]
    public async Task Duplicate_code_is_an_inline_error_whatever_the_case()
    {
        await SaveOk(NewParty("PT-DUP1"));
        var response = await Save(NewParty("pt-dup1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal([(MessageCodes.PartyCodeExists, "partyCode")], await Errors(response));
    }

    [Fact]
    public async Task Every_field_error_comes_back_at_once()
    {
        var response = await Save(new
        {
            partyCode = "PT BAD", name = "", isActive = true, gstin = "27ABCDE1234F1Z5", stateCode = "24",
            email = "nope", creditLimitInr = 10.005m, metalLimitGrams = -1m,
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            new (string, string?)[]
            {
                (MessageCodes.CodeInvalid, "partyCode"), (MessageCodes.FieldRequired, "name"), (MessageCodes.EmailInvalid, "email"),
                (MessageCodes.PartyRoleRequired, "isCustomer"), (MessageCodes.GstinStateMismatch, "stateCode"),
                (MessageCodes.TooManyDecimals, "creditLimitInr"), (MessageCodes.ValueNegative, "metalLimitGrams"),
            }.Order(),
            (await Errors(response)).Order());
    }

    [Fact]
    public async Task A_malformed_pan_is_refused_on_the_pan_field()
    {
        var response = await Save(NewParty("PT-PAN9", new { pan = "12345", panChanged = true }));
        Assert.Equal([(MessageCodes.PanInvalid, "pan")], await Errors(response));
    }

    [Fact]
    public async Task Masters_are_never_deleted()
    {
        var response = await Save(delete: new { id = 1, rowVersion = 1 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(MessageCodes.MasterDeleteNotAllowed, (await Errors(response))[0].Code);
    }

    [Fact]
    public async Task Another_branchs_party_is_invisible_for_list_get_and_update()
    {
        var list = await _http.SendJsonAsync("/api/parties/list",
            new { filters = new { partyCode = new { op = "startsWith", value = "PT-" } }, page = new { index = 0, size = 500 } }, _token);
        var rows = (await list.ReadAsync<List<PartyListItem>>()).Data!;
        Assert.DoesNotContain(rows, r => r.PartyCode == "PT-OTHER");

        var get = await _http.SendJsonAsync($"/api/parties/{_otherBranchParty}", null, _token, HttpMethod.Get);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        var update = await Save(update: new { id = _otherBranchParty, name = "x", isCustomer = true, isActive = true, rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
    }

    [Fact]
    public async Task List_pages_sorts_and_filters_through_the_whitelist()
    {
        await SaveOk(NewParty("PT-LST1"));
        await SaveOk(NewParty("PT-LST2"));
        await SaveOk(NewParty("PT-LST3", new { isActive = false }));

        var response = await _http.SendJsonAsync("/api/parties/list", new
        {
            sort = new[] { new { field = "partyCode", dir = "desc" } },
            filters = new Dictionary<string, object>
            {
                ["partyCode"] = new { op = "startsWith", value = "PT-LST" },
                ["isActive"] = new { op = "eq", value = true },
            },
            match = "all",
            page = new { index = 0, size = 1 },
        }, _token);
        var body = await response.ReadAsync<List<PartyListItem>>();
        Assert.Equal(["PT-LST2"], body.Data!.Select(r => r.PartyCode));
        Assert.Equal(2, body.Pagination!.TotalCount);

        var bad = await _http.SendJsonAsync("/api/parties/list",
            new { filters = new { panHmac = new { op = "eq", value = "x" } } }, _token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal("filters.panHmac", (await Errors(bad))[0].Field);
    }
}
