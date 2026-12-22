using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>The branch master (D18 "Branch state and prefix") through the endpoint, as <c>caratflow_app</c>.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class BranchTests(PostgresFixture db) : InvoiceTestBase(db)
{
    private const string Branches = "/api/branches";

    [Theory]
    [InlineData(RoleLogins.Cashier)]
    [InlineData(RoleLogins.Manager)]
    [InlineData(RoleLogins.Auditor)]
    public async Task Only_owner_and_admin_may_manage_branches(string login)
    {
        var token = await SignInAsync(login, _branch);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendJsonAsync($"{Branches}/save", Update(await GetBranchAsync(), b => b["name"] = "X"), token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendJsonAsync($"{Branches}/list", new { }, token)).StatusCode);
        Assert.Equal("DB" + _suffix, (string)(await GetBranchAsync())["name"]!); // nothing changed
    }

    [Fact]
    public async Task An_admin_adds_a_branch_and_its_state_and_code_never_change_afterwards()
    {
        var code = $"NB{_suffix}";
        var saved = await SaveOkAsync(new
        {
            add = new[] { new { code = code.ToLowerInvariant(), name = "New", legalName = "New Jewellers", stateCode = "27",
                gstin = "27aaaaa0000a1z5", pincode = "400001", invoicePrefix = NewPrefix() } },
        });
        var id = (long)saved["insertedKeys"]![0]!;
        var branch = await GetBranchAsync(id);
        Assert.Equal((code, "27", "27AAAAA0000A1Z5", true, false),
            ((string)branch["code"]!, (string)branch["stateCode"]!, (string)branch["gstin"]!, (bool)branch["isActive"]!, (bool)branch["isDefault"]!));

        await SaveOkAsync(Update(branch, b => { b["stateCode"] = "24"; b["code"] = "OTHER"; b["name"] = "Renamed"; }));
        branch = await GetBranchAsync(id);
        Assert.Equal((code, "27", "Renamed"), ((string)branch["code"]!, (string)branch["stateCode"]!, (string)branch["name"]!));
    }

    [Fact]
    public async Task The_rules_on_add_are_reported_together()
    {
        var messages = await SaveRefusedAsync(new
        {
            add = new[] { new { code = "MAIN", name = "", stateCode = (string?)null, gstin = "27AAAAA0000A1Z", pincode = "012345",
                invoicePrefix = "AB1", phone = "12" } },
        });
        (string, string)[] expected =
        [
            (MessageCodes.BranchCodeExists, "code"), (MessageCodes.FieldRequired, "name"), (MessageCodes.FieldRequired, "stateCode"),
            (MessageCodes.GstinInvalid, "gstin"), (MessageCodes.InvoicePrefixInvalid, "invoicePrefix"), (MessageCodes.PhoneInvalid, "phone"),
            (MessageCodes.PincodeInvalid, "pincode"),
        ];
        Assert.Equal(expected.Order(), messages.Select(m => (m.Code, m.Field!)).Order());
    }

    [Fact]
    public async Task A_gstin_of_another_state_is_refused()
    {
        var message = Assert.Single(await SaveRefusedAsync(Update(await GetBranchAsync(), b => b["gstin"] = "27AAAAA0000A1Z5")));
        Assert.Equal((MessageCodes.GstinStateMismatch, "gstin"), (message.Code, message.Field));
        Assert.Contains("27", message.Text);
    }

    [Fact]
    public async Task A_prefix_another_branch_uses_is_refused()
    {
        var other = await NewBranchAsync($"PX{_suffix}", "24", NewPrefix());
        var otherPrefix = (string)(await GetBranchAsync(other))["invoicePrefix"]!;
        var message = Assert.Single(await SaveRefusedAsync(Update(await GetBranchAsync(), b => b["invoicePrefix"] = otherPrefix.ToLowerInvariant())));
        Assert.Equal((MessageCodes.InvoicePrefixExists, "invoicePrefix"), (message.Code, message.Field));
    }

    [Fact]
    public async Task The_prefix_is_locked_after_the_first_bill_of_the_year_but_other_details_still_change()
    {
        var before = NewPrefix();
        await SaveOkAsync(Update(await GetBranchAsync(), b => b["invoicePrefix"] = before)); // no bill yet: allowed
        await PostBillAsync();

        var message = Assert.Single(await SaveRefusedAsync(Update(await GetBranchAsync(), b => b["invoicePrefix"] = NewPrefix())));
        Assert.Equal((MessageCodes.InvoicePrefixLocked, "invoicePrefix"), (message.Code, message.Field));
        Assert.Single(await SaveRefusedAsync(Update(await GetBranchAsync(), b => b["invoicePrefix"] = null))); // clearing it too

        await SaveOkAsync(Update(await GetBranchAsync(), b => b["legalName"] = "Renamed Jewellers"));
        Assert.Equal(before, (string)(await GetBranchAsync())["invoicePrefix"]!);
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict()
    {
        var branch = await GetBranchAsync();
        await SaveOkAsync(Update(branch, b => b["city"] = "Surat"));
        var response = await _http.SendJsonAsync($"{Branches}/save", Update(branch, b => b["city"] = "Rajkot"), await AdminAsync());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(MessageCodes.ConcurrencyConflict, Assert.Single((await response.ReadAsync<object>()).Messages).Code);
    }

    [Fact]
    public async Task A_branch_is_never_deleted()
    {
        var response = await _http.SendJsonAsync($"{Branches}/save", new { delete = new[] { new { id = _branch, rowVersion = 1 } } }, await AdminAsync());
        Assert.Equal(MessageCodes.MasterDeleteNotAllowed, Assert.Single((await response.ReadAsync<object>()).Messages).Code);
    }

    [Fact]
    public async Task The_default_branch_cannot_be_deactivated()
    {
        // Its stock, drafts or home users may be reported too; the default rule always is.
        var messages = await SaveRefusedAsync(Update(await GetBranchAsync(Client.HomeBranchId), b => b["isActive"] = false));
        Assert.Equal("isActive", messages.Single(m => m.Code == MessageCodes.BranchDefaultActive).Field);
        Assert.True((bool)(await GetBranchAsync(Client.HomeBranchId))["isActive"]!);
    }

    [Fact]
    public async Task A_branch_with_stock_drafts_or_home_users_cannot_be_deactivated_and_says_why()
    {
        var tag = await NewTagAsync(2m);
        await OkAsync("save", Bill(tag));
        await using (var conn = Db.OpenClient(Client))
        {
            await conn.ExecuteAsync("UPDATE core.users SET branch_id = @_branch WHERE id = @Id", new { _branch, Id = Client.SecondUserId });
        }
        try
        {
            var messages = await SaveRefusedAsync(Update(await GetBranchAsync(), b => b["isActive"] = false));
            Assert.Equal([MessageCodes.BranchHasDrafts, MessageCodes.BranchHasStock, MessageCodes.BranchHasUsers], messages.Select(m => m.Code).Order());
            Assert.All(messages, m => Assert.Equal("isActive", m.Field));
            Assert.Contains("manager", messages.Single(m => m.Code == MessageCodes.BranchHasUsers).Text);
        }
        finally
        {
            await using var conn = Db.OpenClient(Client);
            await conn.ExecuteAsync("UPDATE core.users SET branch_id = @B WHERE id = @Id", new { B = Client.HomeBranchId, Id = Client.SecondUserId });
        }
    }

    [Fact]
    public async Task An_empty_branch_is_deactivated_and_its_counter_can_no_longer_bill()
    {
        var empty = await NewBranchAsync($"EB{_suffix}", "24", NewPrefix());
        var cashier = await SignInAsync(RoleLogins.Cashier, empty); // an access token issued before the deactivation
        await SaveOkAsync(Update(await GetBranchAsync(empty), b => b["isActive"] = false));
        Assert.False((bool)(await GetBranchAsync(empty))["isActive"]!);

        var response = await _http.SendJsonAsync($"{Base}/calculate", new { }, cashier);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(MessageCodes.BranchInactive, Assert.Single((await response.ReadAsync<object>()).Messages).Code);
    }

    [Fact]
    public async Task The_cli_refuses_a_state_that_contradicts_the_gstin()
    {
        var error = new StringWriter();
        var context = new CliContext(Db.ControlConnectionString, Db.ClientTemplate, new StringWriter(), error, TextReader.Null, TimeProvider.System);
        var exit = await CaratFlowCli.RunAsync(["client", "set-branch-state", "--client", Client.Code, "--branch", $"DB{_suffix}", "--state-code", "27"], context);

        Assert.Equal(CaratFlowCli.ExitFailed, exit);
        Assert.Contains("GSTIN 24AAAAA0000A1Z5", error.ToString());
        Assert.Equal("24", (string)(await GetBranchAsync())["stateCode"]!);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private string? _admin;
    private async Task<string> AdminAsync() => _admin ??= await SignInAsync(RoleLogins.Admin, _branch);

    private async Task<JsonNode> GetBranchAsync(long? id = null) =>
        await DataAsync(await _http.SendJsonAsync($"{Branches}/{id ?? _branch}", null, await AdminAsync(), HttpMethod.Get));

    /// <summary>The loaded branch with one change, as an update.</summary>
    private static object Update(JsonNode branch, Action<JsonObject> change)
    {
        var copy = branch.DeepClone().AsObject();
        change(copy);
        return new { update = new[] { copy } };
    }

    private async Task<JsonNode> SaveOkAsync(object body) => await DataAsync(await _http.SendJsonAsync($"{Branches}/save", body, await AdminAsync()));

    private async Task<List<ApiMessage>> SaveRefusedAsync(object body)
    {
        var response = await _http.SendJsonAsync($"{Branches}/save", body, await AdminAsync());
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        var messages = (await response.ReadAsync<object>()).Messages;
        Assert.All(messages, m => Assert.DoesNotContain("{{", m.Text));
        return messages;
    }

    /// <summary>Prices, holds and posts a one-tag bill paid by card at this test's branch.</summary>
    private async Task PostBillAsync()
    {
        var body = JsonSerializer.SerializeToNode(Bill(await NewTagAsync(2m)), JsonSerializerOptions.Web)!;
        var net = (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "CARD", amount = net } });
        var draft = (await OkAsync("save", body))["bill"]!;
        await OkAsync($"{(long)draft["id"]!}/post", new { rowVersion = (int)draft["rowVersion"]! });
    }
}
