using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Tests.Billing;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// The billing counter's API (api/sales/invoices) over HTTP, with the API running as <c>caratflow_app</c> (D17).
/// The owner login only creates test data. Each test gets its own branch, purity and rates, signed in as a cashier.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class InvoiceDraftTests(PostgresFixture db) : InvoiceTestBase(db)
{
    // ---- the golden bills ------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(GoldenBillTests.Files), MemberType = typeof(GoldenBillTests))]
    public async Task A_golden_bill_through_the_api_gives_the_same_paisa(string file)
    {
        var (request, expected) = await PrepareGoldenAsync(file);

        var calculated = (await OkAsync("calculate", request))["bill"]!;
        AssertMatches(expected, calculated);
        Assert.Null((long?)calculated["id"]);

        var saved = (await OkAsync("save", request))["bill"]!;
        AssertMatches(expected, saved);
        AssertMatches(expected, await GetAsync((long)saved["id"]!)); // and exactly that is stored
    }

    // ---- the client never decides a price ----------------------------------------------------------------------

    [Fact]
    public async Task Rates_and_totals_in_the_request_have_no_effect()
    {
        var tag = await NewTagAsync(10m, "PER_GRAM", 450.5m);
        var honest = (await OkAsync("calculate", new { lines = new[] { new { tagId = tag, tagRowVersion = 1 } } }))["bill"]!;
        Assert.Equal(64505m, (decimal)honest["totals"]!["taxableTotal"]!); // 10 g × (6000 + 450.5)

        var forged = (await OkAsync("save", new
        {
            status = "POSTED", invoiceNo = "MAIN/2627/000001", invoiceDate = "2020-01-01", isInterState = true,
            totals = new { taxableTotal = 1m, netPayable = 1m }, netPayable = 1m,
            lines = new[] { new { tagId = tag, tagRowVersion = 1, ratePerGram = 1m, netWt = 0.001m, makingAmount = 0m, makingValue = 0m, stoneAmount = 0m, cgstPercent = 0m, lineTotal = 1m } },
        }))["bill"]!;

        Assert.Equal(honest["totals"]!.ToJsonString(), forged["totals"]!.ToJsonString());
        Assert.Equal(honest["lines"]!.ToJsonString(), forged["lines"]!.ToJsonString());
        Assert.Equal(("DRAFT", null, (string)honest["invoiceDate"]!),
            ((string)forged["status"]!, (string?)forged["invoiceNo"], (string)forged["invoiceDate"]!));
    }

    [Fact]
    public async Task Calculate_writes_nothing()
    {
        var tag = await NewTagAsync(2m);
        await OkAsync("calculate", Bill(tag));
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM sales.invoice WHERE branch_id = @_branch", new { _branch }));
    }

    // ---- tags --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_unusable_tag_is_reported_at_once_and_nothing_is_saved()
    {
        var good = await NewTagAsync(2m);
        var edited = await NewTagAsync(2m);
        var sold = await NewTagAsync(2m);
        var elsewhere = await NewTagAsync(2m, branch: Client.HomeBranchId);
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE inventory.tag SET making_value = 999 WHERE id = @edited; UPDATE inventory.tag SET status = 'SOLD' WHERE id = @sold",
            new { edited, sold });
        // The sold tag is sent at its CURRENT version: its status refuses it, not a stale version.
        var body = new
        {
            lines = new[] { (good, 1), (edited, 1), (sold, 2), (elsewhere, 1) }.Select(t => new { tagId = t.Item1, tagRowVersion = t.Item2 }),
        };

        foreach (var action in new[] { "calculate", "save" })
        {
            var messages = await RefusedAsync(HttpStatusCode.Conflict, action, body);
            Assert.Equal(
                [(MessageCodes.TagChangedSinceScan, "lines[1].tagId"), (MessageCodes.TagNotAvailable, "lines[2].tagId"), (MessageCodes.TagNotAvailable, "lines[3].tagId")],
                messages.Select(m => (m.Code, m.Field)));
            // Another branch's tag number never leaks: its id stands in for it.
            Assert.Contains(elsewhere.ToString(), messages[2].Text);
            Assert.DoesNotContain("DT", messages[2].Text);
        }
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM sales.invoice WHERE branch_id = @_branch", new { _branch }));
    }

    [Fact]
    public async Task The_same_tag_twice_is_refused()
    {
        var tag = await NewTagAsync(2m);
        var messages = await RefusedAsync(HttpStatusCode.UnprocessableEntity, "calculate", Bill(tag, tag));
        Assert.Equal((MessageCodes.ValidationError, "lines[1].tagId"), Assert.Single(messages.Select(m => (m.Code, m.Field))));
    }

    [Fact]
    public async Task A_draft_does_not_claim_its_tag()
    {
        var tag = await NewTagAsync(2m);
        await OkAsync("save", Bill(tag));
        await OkAsync("save", Bill(tag)); // a second draft may hold it too: the first to post gets it
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(("IN_STOCK", 1), await conn.QuerySingleAsync<(string, int)>("SELECT status, row_version FROM inventory.tag WHERE id = @tag", new { tag }));
    }

    // ---- rates -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_rate_names_the_purity()
    {
        var purity = await NewPurityAsync(75m);
        var tag = await NewTagAsync(2m, purity: purity, touch: 75m);
        // A rate that starts tomorrow is not a rate yet, and one of another branch never counts.
        await NewRateAsync(purity, 5000m, 4900m, DateTimeOffset.UtcNow.AddDays(1));
        await NewRateAsync(purity, 5000m, 4900m, branch: Client.HomeBranchId);

        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "calculate", Bill(tag)));
        Assert.Equal((MessageCodes.RateNotSet, "lines[0].tagId"), (message.Code, message.Field));
        await using var conn = Db.OpenClient(Client);
        Assert.Contains(await conn.ExecuteScalarAsync<string>("SELECT code FROM core.metal_purities WHERE id = @purity", new { purity }) ?? "?", message.Text);
    }

    [Fact]
    public async Task The_newest_rate_that_has_started_is_used()
    {
        await NewRateAsync(_purity, 7000m, 6900m, DateTimeOffset.UtcNow.AddHours(1)); // future: not used
        var bill = (await OkAsync("calculate", Bill(await NewTagAsync(2m))))["bill"]!;
        Assert.Equal(6000m, (decimal)bill["lines"]![0]!["ratePerGram"]!);

        // A newer rate for all branches replaces the branch's own.
        await NewRateAsync(_purity, 6100m, 6000m, DateTimeOffset.UtcNow, allBranches: true);
        bill = (await OkAsync("calculate", Bill(await NewTagAsync(2m))))["bill"]!;
        Assert.Equal(6100m, (decimal)bill["lines"]![0]!["ratePerGram"]!);
    }

    /// <summary>20:00 UTC is 01:30 the next day in India. The clock is ahead of real time, so the token is issued on the real one.</summary>
    [Fact]
    public async Task At_20_00_utc_the_bill_has_the_next_days_date_and_yesterdays_rate_is_flagged()
    {
        var at = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(20), TimeSpan.Zero);
        await using var app = Db.CreateClockedApp(new FakeTimeProvider(at));
        var http = app.CreateClient();
        var (token, _) = new JwtTokenService(new JwtOptions { SigningKey = CaratFlowApp.SigningKey }, TimeProvider.System)
            .Issue(Client.Id, Client.Code, Client.UserId, _branch);
        var body = Bill(await NewTagAsync(2m));

        await NewRateAsync(_purity, 6200m, 6100m, at.AddHours(-2)); // 23:30 IST: yesterday's
        var bill = (await OkAsync("save", body, http, token))["bill"]!;
        Assert.Equal(DateOnly.FromDateTime(at.UtcDateTime).AddDays(1).ToString("yyyy-MM-dd"), (string)bill["invoiceDate"]!);
        Assert.Equal((6200m, true, true),
            ((decimal)bill["lines"]![0]!["ratePerGram"]!, (bool)bill["lines"]![0]!["rateNotToday"]!, (bool)bill["rateNotToday"]!));

        await NewRateAsync(_purity, 6300m, 6200m, at.AddHours(-1)); // 00:30 IST: today's
        bill = (await OkAsync("calculate", body, http, token))["bill"]!;
        Assert.Equal((6300m, false), ((decimal)bill["lines"]![0]!["ratePerGram"]!, (bool)bill["rateNotToday"]!));
    }

    // ---- old gold ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Old_platinum_is_refused()
    {
        var body = new { oldGold = new[] { new { description = "Old band", metalType = "PLATINUM", grossWt = 5m, touchPercent = 95m } } };
        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "calculate", body));
        Assert.Equal((MessageCodes.OldMetalNotAccepted, "oldGold[0].metalType"), (message.Code, message.Field));
    }

    [Fact]
    public async Task Two_fine_reference_purities_of_one_metal_are_refused_not_guessed()
    {
        await NewRateAsync(await FineGoldAsync(), 6550m, 6500m);
        var body = new { oldGold = new[] { new { description = "Old chain", metalType = "gold", grossWt = 5m, touchPercent = 90m } } };
        Assert.Equal(29250m, (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["oldGoldTotal"]!); // 4.5 g fine × the BUY rate

        await using var conn = Db.OpenClient(Client);
        var second = await NewPurityAsync(99.5m);
        await conn.ExecuteAsync("UPDATE core.metal_purities SET is_fine_reference = TRUE WHERE id = @second", new { second });
        try
        {
            var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "calculate", body));
            Assert.Equal(MessageCodes.FinePurityNotSet, message.Code);
        }
        finally
        {
            await conn.ExecuteAsync("UPDATE core.metal_purities SET is_fine_reference = FALSE WHERE id = @second", new { second }); // shared database
        }
    }

    // ---- customer and state --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_partys_details_come_from_the_database_not_the_request()
    {
        var party = await NewPartyAsync("27", "27ABCDE1234F1Z5");
        var result = await OkAsync("save", new
        {
            partyId = party, custName = "Someone else", custPhone = "1", custAddress = "Elsewhere", custStateCode = "24",
            lines = new[] { new { tagId = await NewTagAsync(2m), tagRowVersion = 1 } },
        });
        var bill = await GetAsync((long)result["bill"]!["id"]!);

        Assert.Equal(("Draft party", "9876543210", "5 MG Road", "27", "27ABCDE1234F1Z5"),
            ((string)bill["custName"]!, (string)bill["custPhone"]!, (string)bill["custAddress"]!, (string)bill["custStateCode"]!, (string)bill["custGstin"]!));
        Assert.True((bool)bill["totals"]!["isInterState"]!);
        Assert.False((bool)result["stateAssumed"]!);
    }

    [Fact]
    public async Task A_walk_ins_phone_is_cleaned_like_a_partys_and_a_bad_one_is_refused_only_on_save()
    {
        var tag = await NewTagAsync(2m);
        object With(string phone) => new { custPhone = phone, lines = new[] { new { tagId = tag, tagRowVersion = 1 } } };

        var bill = (await OkAsync("save", With(" +91 (98765)-43210 ")))["bill"]!;
        Assert.Equal("+919876543210", (string)bill["custPhone"]!);

        await OkAsync("calculate", With("98"));
        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "save", With("98")));
        Assert.Equal((MessageCodes.PhoneInvalid, "custPhone"), (message.Code, message.Field));
    }

    /// <summary>Taxable = 8 g × 6000 + a fixed making. The rule 46 limit is 50,000, inclusive.</summary>
    [Theory]
    [InlineData(1999.99, false)] // 49,999.99
    [InlineData(2000.00, true)]  // 50,000.00
    public async Task A_party_without_a_state_uses_the_branchs_and_is_warned_about_from_the_limit(double making, bool warned)
    {
        var body = new
        {
            partyId = await NewPartyAsync(state: null, gstin: null),
            lines = new[] { new { tagId = await NewTagAsync(8m, "FIXED", (decimal)making), tagRowVersion = 1 } },
        };
        foreach (var action in new[] { "calculate", "save" })
        {
            var result = await OkAsync(action, body);
            Assert.True((bool)result["stateAssumed"]!); // at any amount
            Assert.Equal(("24", false), ((string)result["bill"]!["custStateCode"]!, (bool)result["bill"]!["totals"]!["isInterState"]!));
            Assert.Equal(warned ? [(MessageCodes.BuyerDetailsRequired, "custStateCode", "WARNING")] : [], Warnings(result));
        }
    }

    [Fact]
    public async Task A_walk_in_without_a_state_uses_the_branchs_without_a_warning()
    {
        var tag = await NewTagAsync(8m, "FIXED", 2000m); // taxable 50,000.00
        object With(string? state) => new
        {
            custName = "Walk-in", custAddress = "2 Station Road", custStateCode = state,
            lines = new[] { new { tagId = tag, tagRowVersion = 1 } },
        };
        foreach (var action in new[] { "calculate", "save" })
        {
            var result = await OkAsync(action, With(null));
            Assert.True((bool)result["stateAssumed"]!);
            Assert.Equal("24", (string)result["bill"]!["custStateCode"]!);
            Assert.Empty(Warnings(result));
        }
        Assert.False((bool)(await OkAsync("calculate", With("24")))["stateAssumed"]!);
    }

    [Fact]
    public async Task Legal_limits_are_warnings_and_the_draft_is_still_saved()
    {
        var result = await OkAsync("save", new
        {
            lines = new[] { new { tagId = await NewTagAsync(40m), tagRowVersion = 1 } }, // 240,100 before GST
            payments = new[] { new { mode = "cash", amount = 200000m } },
        });
        Assert.NotNull((long?)result["bill"]!["id"]);
        Assert.Equal(
        [
            (MessageCodes.CashLimitReached, "payments", "WARNING"), (MessageCodes.CashNeedsPhone, "custPhone", "WARNING"), (MessageCodes.PanRequired, "pan", "WARNING"),
            (MessageCodes.BuyerDetailsRequired, "custName", "WARNING"), (MessageCodes.BuyerDetailsRequired, "custAddress", "WARNING"),
        ], Warnings(result));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("GJ")]
    public async Task A_branch_without_a_state_code_gets_a_clear_error(string? state)
    {
        var branch = await NewBranchAsync($"DX{_suffix}", state);
        var token = await SignInAsync(RoleLogins.Cashier, branch);
        var response = await _http.SendJsonAsync($"{Base}/calculate", new { }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(MessageCodes.BranchStateInvalid, message.Code);
        Assert.Contains($"DX{_suffix}", message.Text);
    }

    [Fact]
    public async Task An_inactive_tax_rule_stops_billing()
    {
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE core.tax_rules SET is_active = FALSE WHERE code = 'GST_3_JEWELLERY'");
        try
        {
            var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "calculate", new { }));
            Assert.Equal(MessageCodes.TaxRuleNotAvailable, message.Code);
        }
        finally
        {
            await conn.ExecuteAsync("UPDATE core.tax_rules SET is_active = TRUE WHERE code = 'GST_3_JEWELLERY'"); // shared database
        }
    }

    // ---- save checks -------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_empty_bill_can_be_previewed_but_not_held()
    {
        Assert.Equal(0m, (decimal)(await OkAsync("calculate", new { }))["bill"]!["totals"]!["netPayable"]!);
        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "save", new { }));
        Assert.Equal((MessageCodes.FieldRequired, "lines"), (message.Code, message.Field));
    }

    [Fact]
    public async Task A_upi_payment_needs_its_reference_only_on_save()
    {
        var body = new
        {
            lines = new[] { new { tagId = await NewTagAsync(2m), tagRowVersion = 1 } },
            payments = new[] { new { mode = "UPI", amount = 100m } },
        };
        await OkAsync("calculate", body);
        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "save", body));
        Assert.Equal((MessageCodes.FieldRequired, "payments[0].reference"), (message.Code, message.Field));
    }

    [Theory]
    [InlineData("""{"lines":[null]}""", "lines")]
    [InlineData("""{"payments":[{"mode":"BARTER","amount":1}]}""", "payments[0].mode")]
    [InlineData("""{"custStateCode":"GJ"}""", "custStateCode")]
    public async Task Bad_input_is_a_422_not_a_crash(string body, string field)
    {
        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "calculate", JsonNode.Parse(body)!));
        Assert.Equal(field, message.Field);
    }

    // ---- drafts ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_draft_is_held_reopened_changed_and_deleted()
    {
        var (first, second, third) = (await NewTagAsync(2m), await NewTagAsync(3m), await NewTagAsync(4m));
        var saved = (await OkAsync("save", new
        {
            custName = "Asha",
            lines = new[] { new { tagId = second, tagRowVersion = 1 }, new { tagId = first, tagRowVersion = 1 } },
            payments = new[] { new { mode = "CASH", amount = 500m } },
        }))["bill"]!;
        var id = (long)saved["id"]!;
        var stored = await GetAsync(id);
        Assert.True(JsonNode.DeepEquals(saved, stored), $"saved:  {saved.ToJsonString()}\nstored: {stored.ToJsonString()}"); // by value: 1.50 = 1.5
        Assert.Equal([(1, second), (2, first)], LineTags(stored)); // scan order

        // Re-ordered, one line replaced, payment gone.
        var changed = (await OkAsync("save", new
        {
            id, rowVersion = (int)saved["rowVersion"]!, custName = "Asha P",
            lines = new[] { new { tagId = first, tagRowVersion = 1 }, new { tagId = third, tagRowVersion = 1 } },
        }))["bill"]!;
        Assert.True((int)changed["rowVersion"]! > (int)saved["rowVersion"]!);
        stored = await GetAsync(id);
        Assert.Equal([(1, first), (2, third)], LineTags(stored));
        Assert.Empty(stored["payments"]!.AsArray());

        var draft = Assert.Single(await DraftsAsync(_token));
        Assert.Equal((id, "Asha P", 2, (decimal)stored["totals"]!["netPayable"]!),
            ((long)draft!["id"]!, (string)draft["custName"]!, (int)draft["items"]!, (decimal)draft["netPayable"]!));

        var stale = await DeleteAsync(id, (int)saved["rowVersion"]!, _token);
        Assert.Equal((HttpStatusCode.Conflict, MessageCodes.ConcurrencyConflict), (stale.StatusCode, (await stale.ReadAsync<object>()).Messages[0].Code));
        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync(id, (int)changed["rowVersion"]!, _token)).StatusCode);
        Assert.Empty(await DraftsAsync(_token));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.SendJsonAsync($"{Base}/{id}", null, _token, HttpMethod.Get)).StatusCode);

        // The deletion stays in the change history (D15), with who did it.
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(Client.UserId, await conn.ExecuteScalarAsync<string>(
            "SELECT user_id FROM audit.row_change WHERE table_name = 'sales.invoice' AND row_key = @Key AND operation = 'DELETE'", new { Key = id.ToString() }));
    }

    [Fact]
    public async Task Of_two_users_saving_one_draft_the_second_gets_409()
    {
        var saved = (await OkAsync("save", Bill(await NewTagAsync(2m))))["bill"]!;
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        // Same header values, only the line differs: the header must still be written, or this conflict would be missed.
        var bodies = new List<object>();
        foreach (var _ in new[] { 1, 2 })
        {
            bodies.Add(new
            {
                id = (long)saved["id"]!, rowVersion = (int)saved["rowVersion"]!,
                lines = new[] { new { tagId = await NewTagAsync(2m), tagRowVersion = 1 } },
            });
        }

        var responses = await Task.WhenAll(
            _http.SendJsonAsync($"{Base}/save", bodies[0], _token), _http.SendJsonAsync($"{Base}/save", bodies[1], manager));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(MessageCodes.ConcurrencyConflict, (await loser.ReadAsync<object>()).Messages[0].Code);
    }

    [Fact]
    public async Task Another_branchs_draft_is_not_found()
    {
        var saved = (await OkAsync("save", Bill(await NewTagAsync(2m))))["bill"]!;
        var (id, version) = ((long)saved["id"]!, (int)saved["rowVersion"]!);
        var other = await SignInAsync(RoleLogins.Owner, Client.HomeBranchId); // even the owner, at another branch
        var body = new { id, rowVersion = version, oldGold = Array.Empty<object>(), lines = new[] { new { tagId = await HomeTagAsync(), tagRowVersion = 1 } } };

        Assert.Equal(HttpStatusCode.NotFound, (await _http.SendJsonAsync($"{Base}/{id}", null, other, HttpMethod.Get)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.SendJsonAsync($"{Base}/save", body, other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(id, version, other)).StatusCode);
        Assert.DoesNotContain(await DraftsAsync(other), d => (long)d!["id"]! == id);
        Assert.Equal(version, (int)(await GetAsync(id))["rowVersion"]!); // untouched

        async Task<long> HomeTagAsync()
        {
            await NewRateAsync(_purity, 6000m, 5900m, branch: Client.HomeBranchId);
            return await NewTagAsync(2m, branch: Client.HomeBranchId);
        }
    }

    [Fact]
    public async Task An_auditor_can_look_but_not_save()
    {
        var body = Bill(await NewTagAsync(2m));
        var id = (long)(await OkAsync("save", body))["bill"]!["id"]!;
        var auditor = await SignInAsync(RoleLogins.Auditor, _branch);

        Assert.Equal(HttpStatusCode.OK, (await _http.SendJsonAsync($"{Base}/{id}", null, auditor, HttpMethod.Get)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendJsonAsync($"{Base}/save", body, auditor)).StatusCode);
    }
}
