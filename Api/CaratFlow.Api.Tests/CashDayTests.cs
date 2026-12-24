using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Day close (D21, migration 120) through the endpoints, with the API running as <c>caratflow_app</c> (D17). Bills are posted
/// and voided through their own endpoints, so the expected cash comes from real payments and refunds. Every test runs on its
/// own clock in June 2027 (Indian days are what matters) and its own branch.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class CashDayTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private FakeTimeProvider _clock = null!;
    private CaratFlowApp _app = null!;
    private HttpClient _shop = null!;
    private string? _manager;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _clock = new FakeTimeProvider(Ist(10, 10, 0));
        _app = Db.CreateClockedApp(_clock);
        _shop = _app.CreateClient();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        _shop.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>June 2027, Indian time.</summary>
    private static DateTimeOffset Ist(int day, int hour, int minute) => new DateTimeOffset(2027, 6, day, hour, minute, 0, TimeSpan.FromMinutes(330)).ToUniversalTime();
    private static DateOnly June(int day) => new(2027, 6, day);
    private void At(int day, int hour, int minute = 0) => _clock.SetUtcNow(Ist(day, hour, minute));
    private async Task<string> ManagerAsync() => _manager ??= await SignInAsync(RoleLogins.Manager, _branch);

    // ---- expected cash ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Expected_is_entries_plus_bills_minus_voids_and_uses_the_bills_strips_sums()
    {
        await EntryAsync("OPENING", 2000m, note: null);
        var kept = await CashBillAsync();
        var voided = await CashBillAsync(3m);
        await VoidAsync(voided);
        await EntryAsync("ADDED", 500m, "Change from the bank");
        await EntryAsync("EXPENSE", 300m, "Tea and courier");
        await EntryAsync("BANK", 1000m, "HDFC", token: await ManagerAsync());
        var expected = 2000m + Net(kept) + Net(voided) - Net(voided) + 500m - 300m - 1000m;

        var count = await CountAsync(expected - 50m);
        var k = count["count"]!;
        Assert.Equal((0m, 0m, Net(kept) + Net(voided), Net(voided), 2500m, 1300m),
            ((decimal)k["opening"]!, (decimal)k["late"]!, (decimal)k["billsCash"]!, (decimal)k["refundsCash"]!, (decimal)k["otherIn"]!, (decimal)k["otherOut"]!));
        Assert.Equal((expected, -50m, false), ((decimal)k["expected"]!, (decimal)k["difference"]!, (bool)count["reasonNeeded"]!));

        // The very same sums as the bills list's drawer strip (one copy of the SQL: DrawerSums).
        var strip = (await DataAsync(await _shop.SendJsonAsync($"{Base}/list", new { }, await ManagerAsync())))["sums"]!;
        Assert.Equal((decimal)k["billsCash"]! - (decimal)k["refundsCash"]!, ModeOf(strip["drawer"]!, "CASH"));

        var closed = await CloseAsync(CountId(count));
        Assert.Equal((expected - 50m, 0m), ((decimal)closed["closing"]!["carriedForward"]!, (decimal)closed["closing"]!["takenOut"]!));
        Assert.False((bool)closed["alreadyClosed"]!);
    }

    /// <summary>
    /// Points 3 and 4 of the brief: tomorrow's opening is what was counted less what was taken out; money taken to the bank at
    /// the closing, then a late bill and a late entry, then the next closing: nothing is counted twice. An entry between the
    /// last count and the closing is late cash too. A void today of yesterday's bill counts today.
    /// </summary>
    [Fact]
    public async Task Late_cash_and_take_out_at_closing_are_counted_once_and_the_opening_is_carried()
    {
        await EntryAsync("OPENING", 1000m, note: null);
        var first = await CashBillAsync();
        var count1 = await CountAsync(1000m + Net(first));
        Assert.Equal(0m, (decimal)count1["count"]!["difference"]!);
        await RefusedAsync(await SendCloseAsync(CountId(count1), toBank: 600m), HttpStatusCode.Forbidden, MessageCodes.CashRoleNotAllowed); // a cashier
        var closed = await CloseAsync(CountId(count1), toBank: 600m, token: await ManagerAsync());
        Assert.Equal((600m, 400m + Net(first)), ((decimal)closed["closing"]!["takenOut"]!, (decimal)closed["closing"]!["carriedForward"]!));

        // After the closing, still on the 10th: a bill and an expense (late), and no more opening money.
        At(10, 21);
        var late = await CashBillAsync();
        var expense = await EntryAsync("EXPENSE", 50m, "Late courier");
        Assert.True((bool)expense["dayClosed"]!);
        Assert.True((bool)expense["entry"]!["afterClosing"]!);
        await RefusedAsync(await SendEntryAsync("OPENING", 100m, null), HttpStatusCode.UnprocessableEntity, MessageCodes.CashOpeningAfterClosing);

        // The 11th: yesterday's first bill is voided (cash back today), a new bill.
        At(11, 10);
        await VoidAsync(first);
        var today = await CashBillAsync();
        var count2 = await CountAsync(400m + Net(first) + Net(late) - 50m + Net(today) - Net(first), June(11));
        var k = count2["count"]!;
        Assert.Equal((400m + Net(first), Net(late) - 50m, Net(today), Net(first), 0m, 0m),
            ((decimal)k["opening"]!, (decimal)k["late"]!, (decimal)k["billsCash"]!, (decimal)k["refundsCash"]!, (decimal)k["otherIn"]!, (decimal)k["otherOut"]!));
        Assert.Equal(0m, (decimal)k["difference"]!);

        // An entry between the count and the closing: the closing uses the count's snapshot, so it is late cash of the 11th.
        await EntryAsync("ADDED", 70m, "From the safe");
        await CloseAsync(CountId(count2));
        At(12, 10);
        var count3 = await CountAsync(400m + Net(late) - 50m + Net(today) + 70m, June(12));
        Assert.Equal((70m, 0m), ((decimal)count3["count"]!["late"]!, (decimal)count3["count"]!["difference"]!));

        // The 10th as it was: a closed day never changes.
        var days = await DaysAsync(June(10), June(12));
        Assert.Equal(1000m + Net(first), (decimal)days.Single(d => (string)d["businessDay"]! == "2027-06-10")["expected"]!);
    }

    [Fact]
    public async Task A_day_nobody_closed_is_covered_by_the_next_closing_and_the_cashier_then_sees_its_cash()
    {
        await EntryAsync("OPENING", 500m, note: null);
        await CloseAsync(CountId(await CountAsync(500m)));
        At(11, 12);
        var unclosed = await CashBillAsync();
        At(12, 18);
        var state = await DayStateAsync();
        Assert.Equal("2027-06-11", (string)state["fromDay"]!);
        Assert.Equal(["2027-06-12", "2027-06-11"], state["closableDays"]!.AsArray().Select(d => (string)d!));
        Assert.Null(state["latestCount"]);

        // The cashier gets no CASH figure of the 11th while it is not closed.
        Assert.True((bool)(await StripAsync(June(11), June(11)))["cashHidden"]!);
        var count = await CountAsync(500m + Net(unclosed), June(12));
        Assert.Equal(("2027-06-11", 0m), ((string)count["count"]!["fromDay"]!, (decimal)count["count"]!["difference"]!));
        await CloseAsync(CountId(count));
        var strip = await StripAsync(June(11), June(11));
        Assert.False((bool)strip["cashHidden"]!);
        Assert.Equal(Net(unclosed), ModeOf(strip["drawer"]!, "CASH"));
        Assert.True((bool)(await StripAsync(June(11), June(13)))["cashHidden"]!); // the 13th is open
        var row = Assert.Single(await DaysAsync(June(10), June(12)), d => (string)d["businessDay"]! == "2027-06-12");
        Assert.Equal("2027-06-11", (string)row["fromDay"]!);
    }

    [Fact]
    public async Task Around_midnight_the_indian_day_decides_and_only_today_or_yesterday_can_be_closed()
    {
        At(10, 23, 59);
        var before = await CashBillAsync();
        At(11, 0, 1);
        var after = await CashBillAsync();
        Assert.Equal(("2027-06-10", "2027-06-11"), ((string)before["invoiceDate"]!, (string)after["invoiceDate"]!));

        // Closing the 10th at 00:01: today's cash bill is not part of it, and the screen is told.
        var state = await DayStateAsync(June(10));
        Assert.Equal(1, (int)state["todaysCashBills"]!);
        var count = await CountAsync(Net(before), June(10));
        Assert.Equal((Net(before), 0m), ((decimal)count["count"]!["billsCash"]!, (decimal)count["count"]!["difference"]!));
        await CloseAsync(CountId(count));

        // 20:00 UTC is 01:30 the next morning in India.
        _clock.SetUtcNow(new DateTimeOffset(2027, 6, 11, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal("2027-06-12", (string)(await DayStateAsync())["day"]!);
        await RefusedAsync(await SendCountAsync(0m, June(13)), HttpStatusCode.UnprocessableEntity, MessageCodes.CashDayNotClosable); // future
        await RefusedAsync(await SendCountAsync(0m, June(10)), HttpStatusCode.Conflict, MessageCodes.CashDayClosed);              // closed
        At(13, 10);
        await RefusedAsync(await SendCountAsync(0m, June(11)), HttpStatusCode.UnprocessableEntity, MessageCodes.CashDayNotClosable); // 2 days ago
        var next = await CountAsync(Net(after), June(12));
        Assert.Equal(("2027-06-11", Net(after)), ((string)next["count"]!["fromDay"]!, (decimal)next["count"]!["billsCash"]!));
    }

    // ---- blind count -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nothing_about_the_expected_amount_leaves_the_server_before_the_first_count()
    {
        await EntryAsync("OPENING", 1000m, note: null);
        await CashBillAsync();
        var before = (await DayStateAsync()).ToJsonString();
        foreach (var word in new[] { "expected", "billsCash", "opening\"", "difference", "\"late\"" })
            Assert.DoesNotContain(word, before, StringComparison.OrdinalIgnoreCase);
        var strip = await StripAsync(null, null);
        Assert.True((bool)strip["cashHidden"]!);
        Assert.DoesNotContain("CASH", strip["received"]!.ToJsonString() + strip["refunded"] + strip["drawer"]);

        var count = await CountAsync(1000m);
        Assert.NotNull(count["count"]!["expected"]);
        Assert.Equal((long)count["count"]!["id"]!, (long)(await DayStateAsync())["latestCount"]!["count"]!["id"]!); // they saw it already
    }

    [Fact]
    public async Task A_second_count_never_replaces_the_first_and_entries_after_the_first_count_are_marked()
    {
        var bill = await CashBillAsync();
        var first = await CountAsync(Net(bill) - 500m);
        Assert.Equal((-500m, true), ((decimal)first["count"]!["difference"]!, (bool)first["reasonNeeded"]!));
        await EntryAsync("EXPENSE", 200m, "Taxi for the karigar");
        var second = await CountAsync(Net(bill) - 200m);
        Assert.Equal((2, 0m, -500m), ((int)second["count"]!["countNo"]!, (decimal)second["count"]!["difference"]!, (decimal)second["firstDifference"]!));
        var marked = Assert.Single(second["entriesAfterFirstCount"]!.AsArray());
        Assert.Equal(("EXPENSE", 200m), ((string)marked!["kind"]!, (decimal)marked["amount"]!));
        Assert.False(string.IsNullOrEmpty((string)marked["createdBy"]!));

        await RefusedAsync(await SendCloseAsync(CountId(first)), HttpStatusCode.Conflict, MessageCodes.CashCountNotLatest);
        await CloseAsync(CountId(second));
        var row = Assert.Single(await DaysAsync(June(10), June(10)));
        Assert.Equal((2, -500m, 1, 0m), ((int)row["counts"]!, (decimal)row["firstDifference"]!, (int)row["entriesAfterFirstCount"]!, (decimal)row["difference"]!));
        var report = await DataAsync(await _shop.SendJsonAsync("/api/cash/days/2027-06-10", null, await ManagerAsync(), HttpMethod.Get));
        Assert.Equal(2, report["counts"]!.AsArray().Count);
        Assert.True((bool)report["entries"]!.AsArray().Single()!["afterFirstCount"]!);
    }

    [Fact]
    public async Task A_difference_above_the_limit_needs_a_reason_and_bills_after_the_count_are_named()
    {
        var bill = await CashBillAsync();
        var count = await CountAsync(Net(bill) - 150m);
        Assert.Equal((100m, true), ((decimal)count["limit"]!, (bool)count["reasonNeeded"]!));
        await CashBillAsync();
        var state = await DayStateAsync();
        Assert.Equal((1, 0, 0), ((int)state["latestCount"]!["sinceCount"]!["bills"]!, (int)state["latestCount"]!["sinceCount"]!["refunds"]!, (int)state["latestCount"]!["sinceCount"]!["entries"]!));
        var refused = await RefusedAsync(await SendCloseAsync(CountId(count)), HttpStatusCode.UnprocessableEntity, MessageCodes.CashReasonRequired);
        Assert.Equal("reason", refused.Field);
        var closed = await CloseAsync(CountId(count), reason: "₹150 short, Ravi to check the UPI slips");
        Assert.Equal("₹150 short, Ravi to check the UPI slips", (string)closed["closing"]!["reason"]!);
    }

    [Fact]
    public async Task The_limit_is_set_with_the_cli_and_the_database_reads_it_too()
    {
        try
        {
            foreach (var bad in new[] { "-1", "x", "1.555", "100001" }) Assert.Equal(CaratFlowCli.ExitUsage, await SetLimitAsync(bad));
            Assert.Equal(CaratFlowCli.ExitUsage, await SetLimitAsync("5", "NOSUCH"));
            Assert.Equal(CaratFlowCli.ExitOk, await SetLimitAsync("200.50"));
            var bill = await CashBillAsync();
            var count = await CountAsync(Net(bill) - 150m);
            Assert.Equal((200.50m, false), ((decimal)count["limit"]!, (bool)count["reasonNeeded"]!));
            await CloseAsync(CountId(count)); // no reason needed
        }
        finally { Assert.Equal(CaratFlowCli.ExitOk, await SetLimitAsync("100")); }
    }

    private async Task<int> SetLimitAsync(string amount, string? client = null) => await CaratFlowCli.RunAsync(
        ["client", "set-cash-limit", "--client", client ?? Client.Code, $"--amount={amount}"],
        new CliContext(Db.ControlConnectionString, Db.ClientTemplate, new StringWriter(), new StringWriter(), TextReader.Null, TimeProvider.System));

    // ---- at the same moment, lost answers ----------------------------------------------------------------------------------

    [Fact]
    public async Task Two_people_closing_at_once_make_one_closing_and_a_lost_answer_can_be_repeated()
    {
        var bill = await CashBillAsync();
        var key = Guid.NewGuid();
        var count = await CountAsync(Net(bill), key: key);
        var again = await CountAsync(Net(bill), key: key);
        Assert.Equal((CountId(count), true), (CountId(again), (bool)again["alreadySaved"]!));

        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var manager = await ManagerAsync();
        var both = await Task.WhenAll(SendCloseAsync(CountId(count), key: a), SendCloseAsync(CountId(count), key: b, token: manager));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.OK);
        var message = await RefusedAsync(loser, HttpStatusCode.Conflict, MessageCodes.CashAlreadyClosed);
        Assert.Contains("10/06/2027", message.Text);
        var winnerKey = both[0].StatusCode == HttpStatusCode.OK ? (a, _token) : (b, manager);
        var repeat = await DataAsync(await SendCloseAsync(CountId(count), key: winnerKey.Item1, token: winnerKey.Item2));
        Assert.True((bool)repeat["alreadyClosed"]!);
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM cash.closing WHERE branch_id = @_branch", new { _branch }));
    }

    /// <summary>A count waits for an entry (or a bill post) that holds the branch row, and then sees it: one snapshot, after the lock.</summary>
    [Fact]
    public async Task A_count_waits_for_an_entry_being_saved_and_includes_it()
    {
        await using var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx);
        await conn.ExecuteAsync("""
            SELECT 1 FROM core.branches WHERE id = @_branch FOR SHARE;
            INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, note, entry_key)
            VALUES (@_branch, '2027-06-10', 'IN', 'ADDED', 250, 'From the safe', gen_random_uuid())
            """, new { _branch }, tx);
        var counting = CountAsync(250m);
        await WaitForLocksAsync(1, counting);
        await tx.CommitAsync();
        var count = await counting;
        Assert.Equal((250m, 0m), ((decimal)count["count"]!["otherIn"]!, (decimal)count["count"]!["difference"]!));
    }

    // ---- rights ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Each_role_does_what_the_table_says_and_only_in_its_branch()
    {
        var auditor = await SignInAsync(RoleLogins.Auditor, _branch);
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var owner = await SignInAsync(RoleLogins.Owner, _branch);
        var staff = await SignInAsync(RoleLogins.Staff, _branch);

        // CASHIER: counts and small entries; no bank, no owner, no list of days.
        await EntryAsync("EXPENSE", 10m, "Pens");
        await RefusedAsync(await SendEntryAsync("BANK", 10m, "x"), HttpStatusCode.Forbidden, MessageCodes.CashRoleNotAllowed);
        await RefusedAsync(await SendEntryAsync("OWNER", 10m, "x"), HttpStatusCode.Forbidden, MessageCodes.CashRoleNotAllowed);
        Assert.Equal(HttpStatusCode.Forbidden, (await _shop.SendJsonAsync("/api/cash/days/list", new { }, _token)).StatusCode);
        // AUDITOR: looks, never counts or enters.
        await DaysAsync(June(10), June(10), auditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendCountAsync(0m, June(10), token: auditor)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendEntryAsync("EXPENSE", 1m, "x", token: auditor)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _shop.SendJsonAsync("/api/cash/day", null, auditor, HttpMethod.Get)).StatusCode);
        // An unknown role: nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await _shop.SendJsonAsync("/api/cash/day", null, staff, HttpMethod.Get)).StatusCode);
        // MANAGER, ADMIN, OWNER: everything.
        foreach (var token in new[] { await ManagerAsync(), admin, owner })
        {
            await EntryAsync("BANK", 1m, "Deposit", token: token);
            await EntryAsync("OWNER", 1m, "Home", token: token);
            await DaysAsync(June(10), June(10), token);
        }
        // The database says the same for a cashier writing a bank entry directly.
        await DbRefusesAsync("CFC03", "INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, entry_key) VALUES (@_branch, '2027-06-10', 'OUT', 'BANK', 5, gen_random_uuid())");

        // Another branch: nothing of ours.
        var expense = (long)(await EntryAsync("EXPENSE", 20m, "Tea"))["entry"]!["id"]!;
        await CloseAsync(CountId(await CountAsync(0m - 10m - 20m + 0m, June(10), token: await ManagerAsync())), reason: "test", token: await ManagerAsync());
        var elsewhere = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"CO{_suffix}", "24"));
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync("/api/cash/days/2027-06-10", null, elsewhere, HttpMethod.Get)).StatusCode);
        Assert.Empty(await DaysAsync(June(10), June(10), elsewhere));
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync("/api/cash/movements",
            new { entryKey = Guid.NewGuid(), correctsId = expense, note = "wrong branch" }, elsewhere)).StatusCode);
    }

    // ---- what the database refuses ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nothing_is_updated_or_deleted_and_a_correction_names_one_uncorrected_entry()
    {
        var entry = (long)(await EntryAsync("EXPENSE", 40m, "Courier"))["entry"]!["id"]!;
        var fix = await DataAsync(await _shop.SendJsonAsync("/api/cash/movements", new { entryKey = Guid.NewGuid(), correctsId = entry, note = "Typed twice" }, _token));
        Assert.Equal(("IN", "EXPENSE", 40m, entry), ((string)fix["entry"]!["direction"]!, (string)fix["entry"]!["kind"]!, (decimal)fix["entry"]!["amount"]!, (long)fix["entry"]!["correctsId"]!));
        await RefusedAsync(await _shop.SendJsonAsync("/api/cash/movements", new { entryKey = Guid.NewGuid(), correctsId = entry, note = "again" }, _token),
            HttpStatusCode.UnprocessableEntity, MessageCodes.CashAlreadyCorrected);
        await RefusedAsync(await _shop.SendJsonAsync("/api/cash/movements", new { entryKey = Guid.NewGuid(), correctsId = (long)fix["entry"]!["id"]!, note = "undo" }, _token),
            HttpStatusCode.UnprocessableEntity, MessageCodes.CashCorrectionInvalid);
        var other = (long)(await EntryAsync("EXPENSE", 15m, "Tea"))["entry"]!["id"]!;
        await DbRefusesAsync("CFC02", $"INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, note, corrects_id, entry_key) VALUES (@_branch, '2027-06-10', 'OUT', 'EXPENSE', 15, 'same way', {other}, gen_random_uuid())");

        var count = await CountAsync(0m - 15m);
        var closing = (long)(await CloseAsync(CountId(count)))["closing"]!["id"]!;
        await DbRefusesAsync("CFC05", "INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, entry_key) VALUES (@_branch, '2027-06-11', 'IN', 'OPENING', 5, gen_random_uuid())");
        await DbRefusesAsync("CFC04", $"INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, closing_id, entry_key) VALUES (@_branch, '2027-06-10', 'OUT', 'OWNER', 5, {closing}, gen_random_uuid())", asManager: true);
        await DbRefusesAsync("CFC06", $"INSERT INTO cash.count (branch_id, business_day, count_no, count_key, notes_500, notes_200, notes_100, notes_50, notes_20, notes_10, coins, from_day, opening, late, bills_cash, refunds_cash, other_in, other_out, expected, bills_seen, refunds_seen, entries_seen, card_total, upi_total, bank_total, cheque_total) VALUES (@_branch, '2027-06-10', 9, gen_random_uuid(), 0, 0, 0, 0, 0, 0, 0, '2027-06-10', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)");

        foreach (var (table, id) in new[] { ("movement", entry), ("count", CountId(count)), ("closing", closing) })
        {
            // The app has no right at all (42501); the owner login meets the trigger (CFC01).
            await DbRefusesAsync("42501", $"UPDATE cash.{table} SET created_at = now() WHERE id = {id}");
            await DbRefusesAsync("42501", $"DELETE FROM cash.{table} WHERE id = {id}");
            await DbRefusesAsync("CFC01", $"UPDATE cash.{table} SET created_at = now() WHERE id = {id}", owner: true);
            await DbRefusesAsync("CFC01", $"DELETE FROM cash.{table} WHERE id = {id}", owner: true);
            await DbRefusesAsync("CFC01", $"TRUNCATE cash.{table} CASCADE", owner: true);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------

    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().ToOffset(TimeSpan.FromMinutes(330)).DateTime);
    private static decimal Net(JsonNode bill) => (decimal)bill["totals"]!["netPayable"]!;
    private static long CountId(JsonNode result) => (long)result["count"]!["id"]!;
    private static decimal ModeOf(JsonNode list, string mode) =>
        list.AsArray().Where(m => (string)m!["mode"]! == mode).Sum(m => (decimal)m!["amount"]!);

    /// <summary>A small piece (under every legal limit), paid fully in cash, posted on the shop's clock.</summary>
    private async Task<JsonNode> CashBillAsync(decimal gross = 2m)
    {
        var tag = await NewTagAsync(gross);
        var body = JsonSerializer.SerializeToNode(new { lines = new[] { new { tagId = tag, tagRowVersion = 1 } } }, JsonSerializerOptions.Web)!;
        var net = (decimal)(await OkAsync("calculate", body, _shop))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "CASH", amount = net } }, JsonSerializerOptions.Web);
        var draft = (await OkAsync("save", body, _shop))["bill"]!;
        return (await OkAsync($"{(long)draft["id"]!}/post", new { rowVersion = (int)draft["rowVersion"]! }, _shop))["bill"]!;
    }

    private Task<JsonNode> VoidAsync(JsonNode bill) => OkAsync($"{(long)bill["id"]!}/void", new
    {
        rowVersion = (int)bill["rowVersion"]!, reason = "Wrong piece", oldGoldReturned = false,
        refunds = new[] { new { mode = "CASH", amount = (decimal)bill["totals"]!["paidTotal"]! } },
    }, _shop);

    private Task<HttpResponseMessage> SendEntryAsync(string kind, decimal amount, string? note, string? token = null) =>
        _shop.SendJsonAsync("/api/cash/movements", new { entryKey = Guid.NewGuid(), kind, amount, note }, token ?? _token);

    private async Task<JsonNode> EntryAsync(string kind, decimal amount, string? note, string? token = null) =>
        await DataAsync(await SendEntryAsync(kind, amount, note, token));

    /// <summary>The notes for an amount: as many 500s as fit, the rest as coins (negative amounts are not counts: 0).</summary>
    private Task<HttpResponseMessage> SendCountAsync(decimal counted, DateOnly? day = null, Guid? key = null, string? token = null)
    {
        counted = Math.Max(counted, 0m);
        var fives = (int)Math.Floor(counted / 500m);
        return _shop.SendJsonAsync("/api/cash/counts", new
        {
            countKey = key ?? Guid.NewGuid(), day = day ?? Today, notes500 = fives, notes200 = 0, notes100 = 0, notes50 = 0, notes20 = 0,
            notes10 = 0, coins = counted - fives * 500m,
        }, token ?? _token);
    }

    private async Task<JsonNode> CountAsync(decimal counted, DateOnly? day = null, Guid? key = null, string? token = null) =>
        await DataAsync(await SendCountAsync(counted, day, key, token));

    private Task<HttpResponseMessage> SendCloseAsync(long countId, string? reason = null, decimal toBank = 0m, Guid? key = null, string? token = null) =>
        _shop.SendJsonAsync("/api/cash/closings", new { closeKey = key ?? Guid.NewGuid(), countId, reason, toBank }, token ?? _token);

    private async Task<JsonNode> CloseAsync(long countId, string? reason = null, decimal toBank = 0m, string? token = null) =>
        await DataAsync(await SendCloseAsync(countId, reason, toBank, token: token));

    private async Task<JsonNode> DayStateAsync(DateOnly? day = null) =>
        await DataAsync(await _shop.SendJsonAsync($"/api/cash/day{(day is { } d ? $"?day={d:yyyy-MM-dd}" : "")}", null, _token, HttpMethod.Get));

    private async Task<List<JsonNode>> DaysAsync(DateOnly from, DateOnly to, string? token = null) =>
        (await DataAsync(await _shop.SendJsonAsync("/api/cash/days/list", new { from, to }, token ?? await ManagerAsync()))).AsArray().Select(d => d!).ToList();

    /// <summary>The bills list's sums as the cashier sees them.</summary>
    private async Task<JsonNode> StripAsync(DateOnly? from, DateOnly? to) =>
        (await DataAsync(await _shop.SendJsonAsync($"{Base}/list", new { from, to }, _token)))["sums"]!;

    private static async Task<ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        Assert.NotEqual(code, message.Text); // it has a seeded text
        Assert.DoesNotContain("{{", message.Text);
        return message;
    }

    private Task ActAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? user = null) =>
        conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = user ?? Client.UserId }, tx);

    /// <summary>As the app login or the owner login, the fixture's cashier acting (or the manager), never committed.</summary>
    private async Task DbRefusesAsync(string state, string sql, bool owner = false, bool asManager = false)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx, asManager ? Client.SecondUserId : null);
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await conn.ExecuteAsync(sql, new { _branch }, tx);
            await tx.CommitAsync(); // deferred checks run here
        });
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }

    private async Task WaitForLocksAsync(int waiting, params Task[] running)
    {
        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await monitor.ExecuteScalarAsync<int>(
                   "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < waiting)
        {
            Assert.False(running.Any(r => r.IsCompleted), "It finished without waiting.");
            await Task.Delay(10, timeout.Token);
        }
    }
}
