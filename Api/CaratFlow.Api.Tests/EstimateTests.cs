using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Sales.Estimates;
using CaratFlow.Api.Tests.Billing;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Estimates (D19, migration 118) through the endpoints, with the API running as <c>caratflow_app</c> (D17): saving,
/// the append-only guard, the status, turning one into a bill, and the list.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class EstimateTests(PostgresFixture db) : InvoiceTestBase(db)
{
    private const string Estimates = "/api/sales/estimates";

    // ---- saving ------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(GoldenBillTests.Files), MemberType = typeof(GoldenBillTests))]
    public async Task An_estimate_and_a_bill_of_the_same_pieces_give_the_same_figures(string file)
    {
        var (request, expected) = await PrepareGoldenAsync(file);
        var body = JsonSerializer.SerializeToNode(request, JsonSerializerOptions.Web)!;
        var estimate = await EstimateAsync(body); // PAN, cash and buyer details never refuse it
        var held = (await OkAsync("save", body))["bill"]!;

        foreach (var field in expected["totals"]!.AsObject().Select(p => p.Key).Except(["paidTotal", "taxRuleVersion"]))
            Assert.True(JsonNode.DeepEquals(held["totals"]![field], estimate["totals"]![field]), field);
        Assert.Null(estimate["totals"]!["paidTotal"]); // no paid amount anywhere on it
        Assert.Null(estimate["payments"]);
        for (var i = 0; i < held["lines"]!.AsArray().Count; i++)
            Assert.True(JsonNode.DeepEquals(held["lines"]![i], estimate["lines"]![i]), $"{held["lines"]![i]}\n{estimate["lines"]![i]}");
        Assert.Equal(held["oldGold"]!.AsArray().Select(o => (decimal)o!["amount"]!), estimate["oldGold"]!.AsArray().Select(o => (decimal)o!["amount"]!));
    }

    [Fact]
    public async Task It_has_its_own_number_series_claims_no_tag_and_is_good_for_today()
    {
        var tag = await NewTagAsync(2m);
        var first = await EstimateAsync(Body(tag));
        var second = await EstimateAsync(Body(tag)); // two estimates of one piece
        Assert.Equal([Number(1), Number(2)], [(string)first["estimateNo"]!, (string)second["estimateNo"]!]);
        Assert.Matches($"^{_prefix}/E[0-9]{{4}}/000001$", (string)first["estimateNo"]!);
        Assert.Equal((string)first["estimateDate"]!, (string)first["validUntil"]!);
        Assert.Equal(("OPEN", 1, 0), ((string)first["status"]!, (int)first["pieces"]!, (int)first["piecesSold"]!));
        Assert.Equal(("DB" + _suffix, "1 Test Bazaar\nAhmedabad - 380001"), ((string)first["seller"]!["name"]!, (string)first["seller"]!["address"]!));

        await using var conn = Db.OpenClient(Client);
        Assert.Equal(("IN_STOCK", 1), await conn.QuerySingleAsync<(string, int)>("SELECT status, row_version FROM inventory.tag WHERE id = @tag", new { tag }));
        // A bill takes number 1 of ITS series.
        Assert.Matches("/000001$", (string)(await PostAsync(await HoldPaidAsync(Body(tag))))["invoiceNo"]!);
    }

    [Fact]
    public async Task At_2000_utc_it_carries_the_next_indian_day_and_on_31_march_the_new_year()
    {
        await RateBeforeAsync(new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var tag = await NewTagAsync(2m);
        await using var app = Db.CreateClockedApp(new FakeTimeProvider(new DateTimeOffset(2027, 3, 31, 20, 0, 0, TimeSpan.Zero)));
        var http = app.CreateClient();
        var estimate = await EstimateAsync(Body(tag), http: http);
        Assert.Equal(("2027-04-01", "2027-04-01", $"{_prefix}/E2728/000001"),
            ((string)estimate["estimateDate"]!, (string)estimate["validUntil"]!, (string)estimate["estimateNo"]!));
    }

    [Fact]
    public async Task The_same_save_key_makes_one_estimate_also_after_the_piece_was_sold()
    {
        var tag = await NewTagAsync(2m);
        var body = await SaveBodyAsync(Body(tag));
        var first = await DataAsync(await SaveAsync(body));
        await PostAsync(await HoldPaidAsync(Body(tag)));
        var again = await DataAsync(await SaveAsync(body));

        Assert.Equal((false, true), ((bool)first["alreadySaved"]!, (bool)again["alreadySaved"]!));
        Assert.Equal(Id(first["estimate"]!), Id(again["estimate"]!));
        Assert.Equal(1, await CountAsync());

        // Another branch gets a refusal without a word about it.
        var other = await SignInAsync(RoleLogins.Cashier, Client.OtherBranchId);
        await RefusedAsync(await SaveAsync(body, token: other), HttpStatusCode.Conflict, MessageCodes.EstimateSaveKeyOtherBranch);
    }

    [Fact]
    public async Task Two_saves_with_one_key_at_the_same_moment_make_one_estimate_and_leave_no_gap()
    {
        var body = await SaveBodyAsync(Body(await NewTagAsync(2m)));
        var responses = new HttpResponseMessage[2];
        await using (var blocker = Db.OpenClient(Client))
        {
            // The number series row, locked: both saves have looked the key up and priced, and wait for a number.
            await blocker.OpenAsync();
            await blocker.ExecuteAsync("INSERT INTO sales.estimate_number_series (branch_id, fiscal_year, last_no) VALUES (@_branch, @Year, 41)",
                new { _branch, Year = await YearAsync() });
            await using var tx = await blocker.BeginTransactionAsync();
            await blocker.ExecuteAsync("SELECT 1 FROM sales.estimate_number_series WHERE branch_id = @_branch FOR UPDATE", new { _branch }, tx);
            await using var monitor = Db.OpenClient(Client);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var running = Enumerable.Range(0, 2).Select(n => Task.Run(async () => responses[n] = await SaveAsync(body))).ToList();
            while (await monitor.ExecuteScalarAsync<int>(
                       "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < 2)
            {
                Assert.False(running.Any(r => r.IsCompleted), "A save finished without waiting.");
                await Task.Delay(10, timeout.Token);
            }
            await tx.RollbackAsync();
            await Task.WhenAll(running);
        }
        var answers = new[] { await DataAsync(responses[0]), await DataAsync(responses[1]) };
        Assert.Equal([false, true], answers.Select(a => (bool)a["alreadySaved"]!).Order());
        Assert.All(answers, a => Assert.EndsWith("/000042", (string)a["estimate"]!["estimateNo"]!));
        Assert.EndsWith("/000043", (string)(await EstimateAsync(Body(await NewTagAsync(2m))))["estimateNo"]!); // the loser gave its number back
    }

    [Fact]
    public async Task A_price_that_moved_since_the_screen_saves_nothing_and_names_both_totals()
    {
        var body = await SaveBodyAsync(Body(await NewTagAsync(2m)));
        await NewRateAsync(_purity, 6100m, 6000m, DateTimeOffset.UtcNow);
        var message = await RefusedAsync(await SaveAsync(body), HttpStatusCode.Conflict, MessageCodes.EstimatePriceChanged);
        Assert.Equal((decimal)body["shown"]!["netPayable"]!, Param(message, "oldNet"));
        Assert.True(Param(message, "newNet") > Param(message, "oldNet"));
        Assert.Equal(0, await CountAsync());
        Assert.EndsWith("/000001", (string)(await EstimateAsync(Body(await NewTagAsync(2m))))["estimateNo"]!); // no number was used
    }

    [Fact]
    public async Task It_needs_a_piece_a_key_and_the_shown_price_and_never_owes_the_customer()
    {
        var tag = await NewTagAsync(2m);
        foreach (var (field, change) in new (string, Action<JsonNode>)[]
        {
            ("lines", b => b["lines"] = new JsonArray()), ("saveKey", b => b["saveKey"] = null),
            ("saveKey", b => b["saveKey"] = Guid.Empty.ToString()), ("shown", b => b["shown"] = null),
        })
        {
            var body = await SaveBodyAsync(Body(tag));
            change(body);
            var response = await SaveAsync(body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal(field, Assert.Single((await response.ReadAsync<object>()).Messages).Field);
        }

        await NewRateAsync(await FineGoldAsync(), 7000m, 7000m);
        var gold = Body(tag);
        gold["oldGold"] = Gold(50m);
        Assert.Equal("oldGold", (await RefusedAsync(await SaveAsync(await SaveBodyAsync(gold)), HttpStatusCode.UnprocessableEntity,
            MessageCodes.OldGoldExceedsBill)).Field);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task A_missing_gstin_is_fine_but_not_a_missing_prefix_address_or_state()
    {
        var tag = await NewTagAsync(2m);
        await SqlAsync("UPDATE core.branches SET gstin = NULL, legal_name = NULL WHERE id = @_branch");
        Assert.Null((await EstimateAsync(Body(tag)))["seller"]!["legalName"]); // the display name is enough

        await SqlAsync("UPDATE core.branches SET invoice_prefix = NULL, address = NULL WHERE id = @_branch");
        var message = await RefusedAsync(await SaveAsync(await SaveBodyAsync(Body(tag))), HttpStatusCode.UnprocessableEntity,
            MessageCodes.EstimateShopDetailsMissing);
        Assert.Contains("Address", message.Text);
        Assert.Contains("Invoice prefix", message.Text);
    }

    [Fact]
    public async Task A_big_estimate_without_a_pan_is_saved_and_says_the_bill_will_need_one()
    {
        var tag = await NewTagAsync(40m); // over 2 lakh
        Assert.Equal(200000m, (decimal)(await EstimateAsync(Body(tag)))["panNeededAbove"]!);
        var known = Body(tag);
        known["partyId"] = await NewPartyAsync("24", null, pan: true);
        var estimate = await EstimateAsync(known);
        Assert.Null(estimate["panNeededAbove"]);
        Assert.DoesNotContain(PanLast4, estimate.ToJsonString()); // not even the last four
        Assert.Null((await EstimateAsync(Body(await NewTagAsync(1m))))["panNeededAbove"]);
    }

    [Fact]
    public async Task It_keeps_the_shop_and_names_it_was_made_with()
    {
        var tag = await NewTagAsync(2m);
        await SqlAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@tag, @H)", new { tag, H = $"E{_suffix[..5]}" });
        var made = await EstimateAsync(Body(tag));
        await SqlAsync("UPDATE core.branches SET name = 'New name', address = 'Elsewhere', phone = NULL WHERE id = @_branch");
        await SqlAsync("UPDATE inventory.item_category SET name = 'Renamed' WHERE id = @_category");
        await SqlAsync("UPDATE core.metal_purities SET name = 'Renamed' WHERE id = @_purity");
        await SqlAsync("DELETE FROM inventory.tag_huid WHERE tag_id = @tag", new { tag });

        var now = await ReadAsync(Id(made));
        Assert.True(JsonNode.DeepEquals(made, now), $"{made}\n{now}");
        Assert.Equal(("Draft ring", "Draft gold", $"E{_suffix[..5]}"),
            ((string)now["lines"]![0]!["itemName"]!, (string)now["lines"]![0]!["purityName"]!, (string)now["lines"]![0]!["huids"]!));
    }

    [Fact]
    public async Task A_held_bill_stays_as_it_was_and_the_estimate_outlives_it()
    {
        var body = Body(await NewTagAsync(2m));
        var held = (await OkAsync("save", body))["bill"]!;
        var estimate = await EstimateAsync(body, sourceInvoiceId: Id(held));
        Assert.True(JsonNode.DeepEquals(held, await GetAsync(Id(held))));
        Assert.Equal([Id(held)], estimate["bills"]!.AsArray().Select(b => Id(b!)));

        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync(Id(held), (int)held["rowVersion"]!, _token)).StatusCode);
        var now = await ReadAsync(Id(estimate));
        Assert.Equal(("OPEN", 0), ((string)now["status"]!, now["bills"]!.AsArray().Count));
        Assert.Single((await ForBillAsync(Id(estimate)))["lines"]!.AsArray());
    }

    // ---- the prefix, the setting ---------------------------------------------------------------------------------------

    [Fact]
    public async Task An_estimate_of_this_year_locks_the_prefix()
    {
        await EstimateAsync(Body(await NewTagAsync(2m)));
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var branch = (await DataAsync(await _http.SendJsonAsync($"/api/branches/{_branch}", null, admin, HttpMethod.Get))).AsObject();
        branch["invoicePrefix"] = NewPrefix();
        var response = await _http.SendJsonAsync("/api/branches/save", new { update = new[] { branch } }, admin);
        var message = await RefusedAsync(response, HttpStatusCode.UnprocessableEntity, MessageCodes.InvoicePrefixLocked);
        Assert.Contains("estimates", message.Text);
    }

    [Theory]
    [InlineData("7", 7)]
    [InlineData("30", 30)]
    [InlineData("31", 0)]
    [InlineData("-1", 0)]
    [InlineData("2.5", 0)]
    [InlineData("\"5\"", 0)]
    [InlineData("null", 0)]
    [InlineData("{}", 0)]
    [InlineData(null, 0)] // no row at all
    public async Task A_missing_or_broken_valid_days_setting_means_today(string? json, int days)
    {
        try
        {
            await SqlAsync("DELETE FROM core.system_settings WHERE key = 'estimate_valid_days'");
            if (json is not null)
                await SqlAsync("INSERT INTO core.system_settings (key, value) VALUES ('estimate_valid_days', @json::jsonb)", new { json });
            var estimate = await EstimateAsync(Body(await NewTagAsync(2m)));
            Assert.Equal(Day(estimate, "estimateDate").AddDays(days), Day(estimate, "validUntil"));
        }
        finally { await SetDaysAsync("0"); }
    }

    [Fact]
    public async Task The_cli_sets_0_to_30_days_and_refuses_the_rest()
    {
        try
        {
            foreach (var bad in new[] { "31", "-1", "x", "1.5" }) Assert.Equal(CaratFlowCli.ExitUsage, await SetDaysAsync(bad));
            Assert.Equal(CaratFlowCli.ExitUsage, await SetDaysAsync("3", "NOSUCH"));
            Assert.Equal(CaratFlowCli.ExitOk, await SetDaysAsync("30"));
            var estimate = await EstimateAsync(Body(await NewTagAsync(2m)));
            Assert.Equal(Day(estimate, "estimateDate").AddDays(30), Day(estimate, "validUntil"));
        }
        finally { Assert.Equal(CaratFlowCli.ExitOk, await SetDaysAsync("0")); }
        await using var conn = Db.OpenClient(Client);
        Assert.Equal("0", await conn.ExecuteScalarAsync<string>("SELECT value::text FROM core.system_settings WHERE key = 'estimate_valid_days'"));
    }

    // ---- the database guard --------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_database_refuses_every_change_to_an_estimate()
    {
        await NewRateAsync(await FineGoldAsync(), 7000m, 7000m);
        var body = Body(await NewTagAsync(5m));
        body["oldGold"] = Gold(1m);
        var id = Id(await EstimateAsync(body));
        foreach (var (table, key, column) in new[] { ("estimate", "id", "cust_name = 'X'"), ("estimate_line", "estimate_id", "huids = 'X'"), ("estimate_old_gold", "estimate_id", "description = 'X'") })
        {
            foreach (var sql in new[] { $"UPDATE sales.{table} SET {column} WHERE {key} = @id", $"DELETE FROM sales.{table} WHERE {key} = @id", $"TRUNCATE sales.{table} CASCADE" })
            {
                await DbRefusesAsync(Db.OpenAppClient(Client), "42501", sql, new { id });
                await DbRefusesAsync(Db.OpenClient(Client), "CFV08", sql, new { id });
            }
        }
        // Nothing can be added afterwards either, by anybody.
        const string line = """
            INSERT INTO sales.estimate_old_gold (estimate_id, line_no, description, metal_type, gross_wt, less_wt, net_wt, touch_percent, fine_wt, rate_per_gram, amount)
            VALUES (@id, 9, 'late', 'GOLD', 1, 0, 1, 100, 1, 1, 1)
            """;
        await DbRefusesAsync(Db.OpenAppClient(Client), "CFV09", line, new { id });
        await DbRefusesAsync(Db.OpenClient(Client), "CFV09", line, new { id });
        await DbRefusesAsync(Db.OpenClient(Client), "CFV09",
            "INSERT INTO sales.estimate_line SELECT (l).* FROM (SELECT l FROM sales.estimate_line l WHERE estimate_id = @id) x", new { id });
        // An estimate without a line, or with other totals than its lines, fails at COMMIT.
        await DbRefusesAsync(Db.OpenAppClient(Client), "CFV10", """
            INSERT INTO sales.estimate (branch_id, estimate_no, fiscal_year, estimate_date, valid_until, seller_name, seller_address, cust_state_code,
                is_inter_state, tax_rule_version, taxable_total, cgst_total, sgst_total, igst_total, invoice_total, old_gold_total, round_off, net_payable, save_key)
            SELECT branch_id, left(estimate_no, -1) || '9', fiscal_year, estimate_date, valid_until, seller_name, seller_address, cust_state_code,
                is_inter_state, tax_rule_version, 0, 0, 0, 0, 0, 0, 0, 0, gen_random_uuid() FROM sales.estimate WHERE id = @id
            """, new { id });
    }

    /// <summary>What a later migration would do (D19, open legal question): one line of the guard changes. Rolled back here.</summary>
    [Fact]
    public async Task The_guard_can_later_allow_blanking_the_customer_and_nothing_else()
    {
        var body = Body(await NewTagAsync(2m));
        (body["custName"], body["custPhone"], body["custAddress"]) = ("Asha", "9876543210", "1 Ring Road");
        var id = Id(await EstimateAsync(body));
        await using var conn = Db.OpenClient(Client);
        await conn.OpenAsync();
        var source = await conn.ExecuteScalarAsync<string>("SELECT pg_get_functiondef('sales.guard_estimate'::regproc)");
        var later = source!.Replace("'{}'::text[]", "'{cust_name,cust_phone,cust_address}'::text[]");
        Assert.NotEqual(source, later);
        foreach (var (change, allowed) in new[]
        {
            ("cust_name = NULL, cust_phone = NULL, cust_address = NULL", true), ("cust_phone = NULL", true),
            ("cust_name = 'Other'", false), ("cust_name = NULL, seller_name = 'Other'", false), ("valid_until = valid_until + 1", false),
        })
        {
            await using var tx = await conn.BeginTransactionAsync();
            await conn.ExecuteAsync(later, transaction: tx);
            var error = await Record.ExceptionAsync(() => conn.ExecuteAsync($"UPDATE sales.estimate SET {change} WHERE id = @id", new { id }, tx));
            Assert.True(allowed ? error is null : (error as PostgresException)?.SqlState == "CFV08", $"{change}: {error?.Message}");
            await tx.RollbackAsync();
        }
    }

    // ---- turning it into a bill, and the status --------------------------------------------------------------------------

    [Fact]
    public async Task A_sold_a_removed_and_a_moved_piece_are_left_out_and_named_and_a_changed_one_is_marked()
    {
        long sold = await NewTagAsync(2m), removed = await NewTagAsync(2m), moved = await NewTagAsync(2m), reweighed = await NewTagAsync(2m), same = await NewTagAsync(2m);
        var body = Body(sold, removed, moved, reweighed, same);
        body["lines"]![4]!["discountAmount"] = 25m;
        var estimate = await EstimateAsync(body);
        var bill = await PostAsync(await HoldPaidAsync(Body(sold)));
        await SqlAsync("UPDATE inventory.tag SET status = 'REMOVED', removed_reason = 'Lost' WHERE id = @removed", new { removed });
        await SqlAsync("UPDATE inventory.tag SET branch_id = @B WHERE id = @moved", new { B = Client.OtherBranchId, moved });
        await SqlAsync("UPDATE inventory.tag SET gross_wt = 3, net_wt = 3, fine_wt = 2.748, making_value = 120 WHERE id = @reweighed", new { reweighed });
        await SqlAsync("UPDATE inventory.tag SET remarks = 'cleaned' WHERE id = @same", new { same }); // a new version, the same price

        var start = await ForBillAsync(Id(estimate));
        Assert.Equal([("SOLD", (string?)bill["invoiceNo"]), ("REMOVED", null), ("OTHER_BRANCH", null)],
            start["leftOut"]!.AsArray().Select(l => ((string)l!["reason"]!, (string?)l["invoiceNo"])));
        Assert.Equal([(reweighed, 2, 0m), (same, 2, 25m)],
            start["lines"]!.AsArray().Select(l => ((long)l!["tagId"]!, (int)l["tagRowVersion"]!, (decimal)l["discountAmount"]!)));
        var changed = Assert.Single(start["changed"]!.AsArray())!;
        Assert.Equal(["WEIGHT", "MAKING"], changed["changes"]!.AsArray().Select(c => (string)c!));
        Assert.Equal((decimal)estimate["totals"]!["netPayable"]!, (decimal)start["oldNet"]!);
        // The estimate still shows what was offered.
        Assert.Equal(2m, (decimal)(await ReadAsync(Id(estimate)))["lines"]![3]!["grossWt"]!);
        // The answer is what calculate takes, at today's rate.
        await NewRateAsync(_purity, 6100m, 6000m, DateTimeOffset.UtcNow);
        var priced = await OkAsync("calculate", new { lines = start["lines"], estimateId = Id(estimate) });
        Assert.All(priced["bill"]!["lines"]!.AsArray(), l => Assert.Equal(6100m, (decimal)l!["ratePerGram"]!));
    }

    [Fact]
    public async Task Status_part_sold_sold_and_open_again_after_a_void()
    {
        long a = await NewTagAsync(2m), b = await NewTagAsync(2m), c = await NewTagAsync(2m);
        var id = Id(await EstimateAsync(Body(a, b, c)));
        await PostAsync(await HoldPaidAsync(Body(c))); // sold to someone else: not this estimate's sale
        Assert.Equal(("OPEN", 0, 1), await StatusAsync(id));

        var held = await HoldPaidAsync(Body(a), id);
        Assert.Equal(("OPEN", 0, 1), await StatusAsync(id)); // a held bill sells nothing
        var first = await PostAsync(held);
        Assert.Equal((id, (long)first["estimateId"]!), ((long)held["estimateId"]!, id));
        Assert.Equal(("PART_SOLD", 1, 2), await StatusAsync(id));
        // Part sold stays part sold after its date; an untouched one expires.
        var untouched = Id(await EstimateAsync(Body(b)));
        await using (var tomorrow = Db.CreateClockedApp(new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(1))))
        {
            var http = tomorrow.CreateClient();
            async Task<JsonNode> Then(string path) => await DataAsync(await http.SendJsonAsync($"{Estimates}/{path}", null, _token, HttpMethod.Get));
            Assert.Equal(["PART_SOLD", "EXPIRED"], [(string)(await Then($"{id}"))["status"]!, (string)(await Then($"{untouched}"))["status"]!]);
            Assert.True((bool)(await Then($"{untouched}/for-bill"))["expired"]!); // and can still be used
        }

        await PostAsync(await HoldPaidAsync(Body(b), id)); // a second bill of one estimate
        Assert.Equal(("PART_SOLD", 2, 3), await StatusAsync(id));

        var whole = Id(await EstimateAsync(Body(await NewTagAsync(2m))));
        var tag = (long)(await ForBillAsync(whole))["lines"]![0]!["tagId"]!;
        var bill = await PostAsync(await HoldPaidAsync(Body(tag), whole));
        Assert.Equal(("SOLD", 1, 1), await StatusAsync(whole));
        await DataAsync(await _http.SendJsonAsync($"{Base}/{Id(bill)}/void", new
        {
            rowVersion = (int)bill["rowVersion"]!, reason = "Wrong", refunds = new[] { new { mode = "CARD", amount = (decimal)bill["totals"]!["netPayable"]! } },
        }, _token));
        Assert.Equal(("OPEN", 0, 0), await StatusAsync(whole));
    }

    [Fact]
    public async Task The_held_bill_it_came_from_counts_as_its_sale()
    {
        var body = Body(await NewTagAsync(2m));
        var held = await HoldPaidAsync(body);
        var id = Id(await EstimateAsync(body, sourceInvoiceId: Id(held)));
        await PostAsync(held);
        Assert.Equal(("SOLD", 1, 1), await StatusAsync(id));
    }

    [Fact]
    public async Task Old_gold_already_taken_by_a_posted_bill_is_not_offered_again()
    {
        await NewRateAsync(await FineGoldAsync(), 7000m, 7000m);
        long a = await NewTagAsync(5m), b = await NewTagAsync(5m);
        var body = Body(a, b);
        body["oldGold"] = Gold(1m);
        var id = Id(await EstimateAsync(body));
        Assert.Single((await ForBillAsync(id))["oldGold"]!.AsArray());

        var first = Body(a);
        first["oldGold"] = Gold(1m);
        var bill = await PostAsync(await HoldPaidAsync(first, id));
        var second = await ForBillAsync(id);
        Assert.Empty(second["oldGold"]!.AsArray());
        Assert.Equal((string)bill["invoiceNo"]!, (string)second["oldGoldTakenOn"]!);
        Assert.Equal(["POSTED"], second["bills"]!.AsArray().Select(x => (string)x!["status"]!));
    }

    [Fact]
    public async Task The_customer_is_read_again_and_a_closed_account_becomes_a_walk_in()
    {
        var body = Body(await NewTagAsync(2m));
        var party = await NewPartyAsync("24", null);
        body["partyId"] = party;
        var id = Id(await EstimateAsync(body));
        await SqlAsync("UPDATE core.parties SET name = 'Married name' WHERE id = @party", new { party });
        var start = await ForBillAsync(id);
        Assert.Equal((party, "Married name", false), ((long)start["partyId"]!, (string)start["custName"]!, (bool)start["partyInactive"]!));

        await SqlAsync("UPDATE core.parties SET is_active = FALSE WHERE id = @party", new { party });
        start = await ForBillAsync(id);
        Assert.Equal((null, "Draft party", true), ((long?)start["partyId"], (string)start["custName"]!, (bool)start["partyInactive"]!));
    }

    [Fact]
    public async Task A_bill_keeps_the_estimate_of_its_first_save_and_only_this_branchs()
    {
        var tag = await NewTagAsync(2m);
        long id = Id(await EstimateAsync(Body(tag))), other = Id(await EstimateAsync(Body(tag)));
        var held = await HoldPaidAsync(Body(tag), id);
        Assert.EndsWith("/000001", (string)held["estimateNo"]!);

        // Saved again with another estimate, and with none: still the first one.
        foreach (var claim in new long?[] { other, null })
        {
            var body = Body(tag);
            (body["id"], body["rowVersion"], body["estimateId"]) = (Id(held), (int)(await GetAsync(Id(held)))["rowVersion"]!, claim);
            body["payments"] = held["payments"]!.DeepClone();
            held = (await OkAsync("save", body))["bill"]!;
            Assert.Equal(id, (long)held["estimateId"]!);
        }

        // Another branch's estimate, or none at all.
        var elsewhere = await NewBranchAsync($"EL{_suffix}", "24", NewPrefix());
        await NewRateAsync(_purity, 6000m, 5900m, branch: elsewhere);
        var foreign = Id(await EstimateAsync(Body(await NewTagAsync(2m, branch: elsewhere)), token: await SignInAsync(RoleLogins.Cashier, elsewhere)));
        foreach (var bad in new[] { foreign, 999_999_999 })
        {
            var body = Body(tag);
            body["estimateId"] = bad;
            Assert.Equal("estimateId", (await RefusedAsync(await _http.SendJsonAsync($"{Base}/save", body, _token),
                HttpStatusCode.UnprocessableEntity, MessageCodes.EstimateNotFound)).Field);
        }

        // Post checks it again (only the owner's SQL could have put it there).
        await SqlAsync("UPDATE sales.invoice SET estimate_id = @foreign WHERE id = @Id", new { foreign, Id = Id(held) });
        var version = (int)(await GetAsync(Id(held)))["rowVersion"]!;
        await RefusedAsync(await _http.SendJsonAsync($"{Base}/{Id(held)}/post", new { rowVersion = version }, _token),
            HttpStatusCode.UnprocessableEntity, MessageCodes.EstimateNotFound);
    }

    // ---- rights and the list -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Another_branch_finds_nothing_and_an_auditor_only_looks()
    {
        var id = Id(await EstimateAsync(Body(await NewTagAsync(2m))));
        var other = await SignInAsync(RoleLogins.Owner, Client.OtherBranchId);
        foreach (var path in new[] { $"{id}", $"{id}/print", $"{id}/for-bill" })
            Assert.Equal(HttpStatusCode.NotFound, (await _http.SendJsonAsync($"{Estimates}/{path}", null, other, HttpMethod.Get)).StatusCode);
        Assert.DoesNotContain((await ListAsync(new { }, other))["rows"]!.AsArray(), r => Id(r!) == id);

        var auditor = await SignInAsync(RoleLogins.Auditor, _branch);
        Assert.Equal(HttpStatusCode.OK, (await _http.SendJsonAsync($"{Estimates}/{id}", null, auditor, HttpMethod.Get)).StatusCode);
        Assert.Single((await ListAsync(new { }, auditor))["rows"]!.AsArray());
        foreach (var path in new[] { $"{id}/print", $"{id}/for-bill" })
            Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendJsonAsync($"{Estimates}/{path}", null, auditor, HttpMethod.Get)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(await SaveBodyAsync(Body(await NewTagAsync(2m))), token: auditor)).StatusCode);
    }

    [Fact]
    public async Task The_list_finds_by_every_filter_and_never_billed_ignores_the_status()
    {
        long a = await NewTagAsync(2m), b = await NewTagAsync(2m), c = await NewTagAsync(2m);
        var body = Body(a, b);
        (body["custName"], body["custPhone"]) = ("Asha 100%", "+91 98765 43210");
        long first = Id(await EstimateAsync(body)), second = Id(await EstimateAsync(Body(c)));

        async Task Finds(object filter, params long[] ids) =>
            Assert.Equal(ids.ToList(), (await ListAsync(filter))["rows"]!.AsArray().Select(r => Id(r!)).ToList());
        await Finds(new { }, second, first);
        await Finds(new { number = "1" }, first);
        await Finds(new { number = Number(2) }, second);
        await Finds(new { customer = "100%" }, first);
        await Finds(new { phone = "9876543210" }, first);
        await Finds(new { tagNo = $"dt{_suffix}3" }, second);
        await Finds(new { from = "2020-01-01", to = "2020-01-31" });
        await Finds(new { status = "OPEN" }, second, first);
        await Finds(new { neverBilled = true }, second, first);
        await Finds(new { status = "SOLD" });
        await RefusedAsync(await _http.SendJsonAsync($"{Estimates}/list", new { number = "1234567" }, _token),
            HttpStatusCode.UnprocessableEntity, MessageCodes.EstimateNumberTooLong);

        // One of two pieces billed: part sold, and still an estimate with a piece that was never billed.
        var bill = await PostAsync(await HoldPaidAsync(Body(a), first));
        await PostAsync(await HoldPaidAsync(Body(c), second));
        await SqlAsync("UPDATE inventory.tag SET status = 'REMOVED', removed_reason = 'Lost' WHERE id = @b", new { b });
        var row = Assert.Single((await ListAsync(new { neverBilled = true }))["rows"]!.AsArray())!;
        Assert.Equal((first, "PART_SOLD", 2, 1, (string)bill["invoiceNo"]!, $"DT{_suffix}2"),
            (Id(row), (string)row["status"]!, (int)row["pieces"]!, (int)row["piecesBilled"]!, (string)row["billNos"]!, (string)row["removedTags"]!));
        await Finds(new { status = "SOLD" }, second);
        await Finds(new { status = "PART_SOLD" }, first);
    }

    [Fact]
    public async Task The_print_sums_are_those_of_a_tax_invoice()
    {
        var estimate = await EstimateAsync(Body(await NewTagAsync(2m), await NewTagAsync(3m)));
        var print = await DataAsync(await _http.SendJsonAsync($"{Estimates}/{Id(estimate)}/print", null, _token, HttpMethod.Get));
        Assert.Equal((2, 5m), ((int)print["sums"]!["pieces"]!, (decimal)print["sums"]!["grossWt"]!));
        Assert.Equal((decimal)estimate["totals"]!["cgstTotal"]!, (decimal)Assert.Single(print["taxSummary"]!.AsArray())!["cgstAmount"]!);
        Assert.True(JsonNode.DeepEquals(estimate, print["estimate"]));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static long Id(JsonNode node) => (long)node["id"]!;
    private static DateOnly Day(JsonNode node, string field) => DateOnly.Parse((string)node[field]!, System.Globalization.CultureInfo.InvariantCulture);
    private static decimal Param(ApiMessage message, string name) => ((JsonElement)message.Params![name]!).GetDecimal();
    private static JsonNode Body(params long[] tags) => JsonSerializer.SerializeToNode(Bill(tags), JsonSerializerOptions.Web)!;
    private static JsonNode Gold(decimal grams) =>
        JsonSerializer.SerializeToNode(new[] { new { description = "Old chain", metalType = "GOLD", grossWt = grams, lessWt = 0m, touchPercent = 90m } })!;

    private async Task<short> YearAsync()
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<short>("SELECT EXTRACT(YEAR FROM (NOW() AT TIME ZONE 'Asia/Kolkata')::date - INTERVAL '3 months')::smallint");
    }

    private string Number(int n)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
        var year = today.Month >= 4 ? today.Year : today.Year - 1;
        return $"{_prefix}/E{year % 100:D2}{(year + 1) % 100:D2}/{n:D6}";
    }

    /// <summary>The save request: the bill without payments, plus the totals the counter shows for it.</summary>
    private async Task<JsonNode> SaveBodyAsync(JsonNode bill, long? sourceInvoiceId = null, HttpClient? http = null, string? token = null)
    {
        var body = bill.DeepClone().AsObject();
        body.Remove("payments");
        body["shown"] = (await OkAsync("calculate", body, http, token))["bill"]!["totals"]!.DeepClone();
        body["saveKey"] = Guid.NewGuid().ToString();
        body["sourceInvoiceId"] = sourceInvoiceId;
        return body;
    }

    private Task<HttpResponseMessage> SaveAsync(JsonNode body, HttpClient? http = null, string? token = null) =>
        (http ?? _http).SendJsonAsync($"{Estimates}/save", body, token ?? _token);

    private async Task<JsonNode> EstimateAsync(JsonNode bill, long? sourceInvoiceId = null, HttpClient? http = null, string? token = null) =>
        (await DataAsync(await SaveAsync(await SaveBodyAsync(bill, sourceInvoiceId, http, token), http, token)))["estimate"]!;

    private async Task<JsonNode> ReadAsync(long id) => await DataAsync(await _http.SendJsonAsync($"{Estimates}/{id}", null, _token, HttpMethod.Get));
    private async Task<JsonNode> ForBillAsync(long id) => await DataAsync(await _http.SendJsonAsync($"{Estimates}/{id}/for-bill", null, _token, HttpMethod.Get));
    private async Task<JsonNode> ListAsync(object filter, string? token = null) =>
        await DataAsync(await _http.SendJsonAsync($"{Estimates}/list", filter, token ?? _token));

    /// <summary>Status and pieces sold of the estimate itself, and the list's billed count: one call each, one answer.</summary>
    private async Task<(string Status, int Sold, int Billed)> StatusAsync(long id)
    {
        var one = await ReadAsync(id);
        var row = (await ListAsync(new { number = (string)one["estimateNo"]! }))["rows"]!.AsArray().Single()!;
        Assert.Equal((string)one["status"]!, (string)row["status"]!);
        return ((string)one["status"]!, (int)one["piecesSold"]!, (int)row["piecesBilled"]!);
    }

    /// <summary>A held bill paid in full by card, made from an estimate or not. Uses the tags' current versions.</summary>
    private async Task<JsonNode> HoldPaidAsync(JsonNode bill, long? estimateId = null)
    {
        var body = bill.DeepClone();
        var net = (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "CARD", amount = net } });
        body["estimateId"] = estimateId;
        return (await OkAsync("save", body))["bill"]!;
    }

    private async Task<JsonNode> PostAsync(JsonNode held) =>
        (await OkAsync($"{Id(held)}/post", new { rowVersion = (int)held["rowVersion"]! }))["bill"]!;

    private static async Task<ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        Assert.NotEqual(code, message.Text);
        Assert.DoesNotContain("{{", message.Text);
        return message;
    }

    private async Task<int> CountAsync()
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM sales.estimate WHERE branch_id = @_branch", new { _branch });
    }

    private async Task SqlAsync(string sql, object? args = null)
    {
        await using var conn = Db.OpenClient(Client);
        var parameters = new DynamicParameters(args);
        parameters.AddDynamicParams(new { _branch, _category, _purity });
        await conn.ExecuteAsync(sql, parameters);
    }

    private Task RateBeforeAsync(DateTimeOffset from) => NewRateAsync(_purity, 6000m, 5900m, from);

    private async Task<int> SetDaysAsync(string days, string? client = null) => await CaratFlowCli.RunAsync(
        ["client", "set-estimate-days", "--client", client ?? Client.Code, $"--days={days}"],
        new CliContext(Db.ControlConnectionString, Db.ClientTemplate, new StringWriter(), new StringWriter(), TextReader.Null, TimeProvider.System));

    private async Task DbRefusesAsync(NpgsqlConnection conn, string state, string sql, object args)
    {
        await using var _ = conn;
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.UserId }, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await conn.ExecuteAsync(sql, args, tx);
            await tx.CommitAsync(); // a deferred check fails here
        });
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }
}
