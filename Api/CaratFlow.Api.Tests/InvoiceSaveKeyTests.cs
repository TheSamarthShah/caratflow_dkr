using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// A save of a NEW bill is safe to repeat (migration 114, D18 "No answer"): the counter sends one key per new bill, and
/// a bill is held once per key. Through the endpoint, with the API running as <c>caratflow_app</c> (D17). The race test
/// is deterministic: a test connection holds the key in an uncommitted row until pg_stat_activity shows both saves
/// waiting on it.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class InvoiceSaveKeyTests(PostgresFixture db) : InvoiceTestBase(db)
{
    [Fact]
    public async Task The_same_key_twice_holds_one_bill_with_one_set_of_change_history()
    {
        var key = Guid.NewGuid();
        var body = await BillAsync(key);

        var first = await OkAsync("save", body);
        var second = await OkAsync("save", body);

        Assert.False((bool)first["alreadySaved"]!);
        Assert.True((bool)second["alreadySaved"]!);
        Assert.Empty(second["warnings"]!.AsArray());
        var id = Id(first);
        Assert.Equal(id, Id(second));
        Assert.Equal((int)first["bill"]!["rowVersion"]!, (int)second["bill"]!["rowVersion"]!); // nothing was written
        Assert.Equal([id], await BillsWithKeyAsync(key));
        Assert.Equal(1, await HistoryTransactionsAsync(id));
    }

    [Fact]
    public async Task Two_saves_with_one_key_at_the_same_moment_hold_one_bill_and_both_answers_name_it()
    {
        var key = Guid.NewGuid();
        var body = await BillAsync(key);
        var responses = new HttpResponseMessage[2];

        // An uncommitted row with the key: both saves miss it in the lookup, price, and then wait on the unique index.
        // When it rolls back, one save inserts; the other waits for that one, hits ux_invoice_save_key, and reads it.
        await using (var blocker = Db.OpenClient(Client))
        {
            await blocker.OpenAsync();
            await using var tx = await blocker.BeginTransactionAsync();
            await blocker.ExecuteAsync("SELECT set_config('app.current_user_id', 'owner', true)", transaction: tx);
            await blocker.ExecuteAsync("""
                INSERT INTO sales.invoice (branch_id, invoice_date, cust_state_code, is_inter_state, tax_rule_version, save_key)
                VALUES (@_branch, CURRENT_DATE, '24', FALSE, 'test', @key)
                """, new { _branch, key }, tx);

            await using var monitor = Db.OpenClient(Client);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var running = new List<Task>();
            for (var i = 0; i < 2; i++)
            {
                var n = i;
                running.Add(Task.Run(async () => responses[n] = await _http.SendJsonAsync($"{Base}/save", body, _token)));
                while (await monitor.ExecuteScalarAsync<int>(
                           "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < running.Count)
                {
                    Assert.False(running.Any(r => r.IsCompleted), "A save finished without waiting for the key.");
                    await Task.Delay(10, timeout.Token);
                }
            }
            await tx.RollbackAsync();
            await Task.WhenAll(running);
        }

        var answers = new List<JsonNode>();
        foreach (var response in responses) answers.Add(await DataAsync(response));
        var id = Assert.Single(await BillsWithKeyAsync(key));
        Assert.All(answers, a => Assert.Equal(id, Id(a)));
        Assert.Equal([false, true], answers.Select(a => (bool)a["alreadySaved"]!).Order());
        Assert.Equal(1, await HistoryTransactionsAsync(id));
    }

    [Fact]
    public async Task A_repeat_needs_no_rate_in_force_the_held_bill_is_answered()
    {
        var key = Guid.NewGuid();
        var body = await BillAsync(key);
        var held = await OkAsync("save", body);

        // Rates are add-only (107): "no rate any more" is a clock before the test's only rate began.
        await using var app = Db.CreateClockedApp(new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(-1)));
        var http = app.CreateClient();
        var fresh = await http.SendJsonAsync($"{Base}/save", await BillAsync(Guid.NewGuid()), _token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, fresh.StatusCode);
        Assert.Contains(MessageCodes.RateNotSet, await fresh.Content.ReadAsStringAsync());

        var repeat = await OkAsync("save", body, http);
        Assert.True((bool)repeat["alreadySaved"]!);
        Assert.Equal(Id(held), Id(repeat));
    }

    [Fact]
    public async Task A_repeat_after_the_tag_was_sold_answers_the_held_bill()
    {
        var key = Guid.NewGuid();
        var tag = await NewTagAsync(2m);
        var body = await BillAsync(key, tag);
        var held = await OkAsync("save", body);
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("UPDATE inventory.tag SET status = 'SOLD' WHERE id = @tag", new { tag });

        var repeat = await OkAsync("save", body);
        Assert.True((bool)repeat["alreadySaved"]!);
        Assert.Equal(Id(held), Id(repeat));
        Assert.Equal([Id(held)], await BillsWithKeyAsync(key));
    }

    [Fact]
    public async Task A_repeat_after_the_bill_was_posted_answers_the_posted_bill_unchanged()
    {
        var key = Guid.NewGuid();
        var body = await BillAsync(key);
        var held = (await OkAsync("save", body))["bill"]!;
        var posted = (await OkAsync($"{Id(held)}/post", new { rowVersion = (int)held["rowVersion"]! }))["bill"]!;
        var before = await RowAsync(Id(held));

        var repeat = await OkAsync("save", body);
        Assert.True((bool)repeat["alreadySaved"]!);
        Assert.Equal(("POSTED", (string)posted["invoiceNo"]!), ((string)repeat["bill"]!["status"]!, (string)repeat["bill"]!["invoiceNo"]!));
        Assert.Equal(before, await RowAsync(Id(held)));
    }

    [Fact]
    public async Task Another_branchs_key_is_refused_without_showing_its_bill()
    {
        var key = Guid.NewGuid();
        var other = await NewBranchAsync($"SK{_suffix}", "24", NewPrefix());
        await NewRateAsync(_purity, 6000m, 5900m, branch: other);
        var otherToken = await SignInAsync(RoleLogins.Cashier, other);
        var theirs = await OkAsync("save", await BillAsync(key, await NewTagAsync(2m, branch: other), otherToken), token: otherToken);

        var response = await _http.SendJsonAsync($"{Base}/save", await BillAsync(key), _token);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(MessageCodes.InvoiceSaveKeyOtherBranch, text);
        Assert.Null(JsonNode.Parse(text)!["data"]);
        Assert.DoesNotContain($"\"id\":{Id(theirs)}", text);
        Assert.Equal([Id(theirs)], await BillsWithKeyAsync(key));
    }

    [Fact]
    public async Task Without_a_key_every_save_holds_a_new_bill_as_before()
    {
        var body = Bill(await NewTagAsync(2m));
        var first = await OkAsync("save", body);
        var second = await OkAsync("save", body);
        Assert.NotEqual(Id(first), Id(second));
        Assert.False((bool)second["alreadySaved"]!);
    }

    [Fact]
    public async Task With_an_id_the_key_is_ignored_and_never_changes()
    {
        var key = Guid.NewGuid();
        var held = (await OkAsync("save", await BillAsync(key)))["bill"]!;
        var edit = await BillAsync(Guid.NewGuid());
        edit["id"] = Id(held);
        edit["rowVersion"] = (int)held["rowVersion"]!;

        var saved = await OkAsync("save", edit);
        Assert.False((bool)saved["alreadySaved"]!);
        Assert.Equal([Id(held)], await BillsWithKeyAsync(key));
    }

    [Fact]
    public async Task A_refused_first_save_writes_nothing_and_the_same_key_then_works()
    {
        var key = Guid.NewGuid();
        var tag = await NewTagAsync(2m);
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("UPDATE inventory.tag SET making_value = 150 WHERE id = @tag", new { tag }); // row_version 2

        var rescanned = await BillAsync(key, tag, tagRowVersion: 2);
        var stale = rescanned.DeepClone().AsObject();
        stale["lines"]![0]!["tagRowVersion"] = 1; // scanned before the change
        Assert.Contains(await RefusedAsync(HttpStatusCode.Conflict, "save", stale), m => m.Code == MessageCodes.TagChangedSinceScan);
        Assert.Empty(await BillsWithKeyAsync(key));

        var saved = await OkAsync("save", rescanned);
        Assert.False((bool)saved["alreadySaved"]!);
        Assert.Equal([Id(saved)], await BillsWithKeyAsync(key));
    }

    [Fact]
    public async Task An_all_zero_key_is_refused()
    {
        var message = Assert.Single(await RefusedAsync(HttpStatusCode.UnprocessableEntity, "save", await BillAsync(Guid.Empty)));
        Assert.Equal((MessageCodes.ValidationError, "saveKey"), (message.Code, message.Field));
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private static long Id(JsonNode answer) => (long)(answer["bill"] ?? answer)["id"]!;

    /// <summary>A new bill of one tag (scanned at <paramref name="tagRowVersion"/>), paid in full by card, with this save key.</summary>
    private async Task<JsonObject> BillAsync(Guid key, long? tag = null, string? token = null, int tagRowVersion = 1)
    {
        var line = new { tagId = tag ?? await NewTagAsync(2m), tagRowVersion };
        var body = JsonSerializer.SerializeToNode(new { lines = new[] { line } }, JsonSerializerOptions.Web)!.AsObject();
        var net = (decimal)(await OkAsync("calculate", body, token: token))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "CARD", amount = net } });
        body["saveKey"] = key;
        return body;
    }

    private async Task<List<long>> BillsWithKeyAsync(Guid key)
    {
        await using var conn = Db.OpenAppClient(Client);
        return (await conn.QueryAsync<long>("SELECT id FROM sales.invoice WHERE save_key = @key", new { key })).AsList();
    }

    /// <summary>How many transactions wrote change history for this bill: its header and every row under it.</summary>
    private async Task<int> HistoryTransactionsAsync(long id)
    {
        await using var conn = Db.OpenAppClient(Client);
        return await conn.ExecuteScalarAsync<int>("""
            SELECT count(DISTINCT tx_id)::int FROM audit.row_change
            WHERE (table_name = 'sales.invoice' AND row_key = @Key)
               OR (table_name IN ('sales.invoice_line', 'sales.invoice_payment', 'sales.invoice_old_gold')
                   AND changes -> 'invoice_id' ->> 'new' = @Key)
            """, new { Key = id.ToString() });
    }

    private async Task<string> RowAsync(long id)
    {
        await using var conn = Db.OpenAppClient(Client);
        return await conn.ExecuteScalarAsync<string>("SELECT to_jsonb(i)::text FROM sales.invoice i WHERE id = @id", new { id }) ?? "";
    }
}
