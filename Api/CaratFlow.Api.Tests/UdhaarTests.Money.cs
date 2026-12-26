using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Clients;
using CaratFlow.Api.Summary;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Tests;

/// <summary>Every place that counts money knows receipts (D24): the bills list, the day close, the evening summary, who owes.</summary>
public sealed partial class UdhaarTests
{
    /// <summary>One day with every kind of money, seen by the strip and the day close: they use the same sums.</summary>
    [Fact]
    public async Task Receipts_are_in_the_strip_and_in_the_expected_cash()
    {
        var phone = NewPhone();
        var party = await CustomerAsync(500000m, phone: phone);
        var bill = await PostedAsync(party, 50000m, 30000m, mode: "CASH");   // 20,000 cash
        await DataAsync(await ReceiveAsync(party, 12000m, "CASH"));
        await DataAsync(await ReceiveAsync(party, 5000m, "UPI"));
        await CorrectAsync((await DataAsync(await ReceiveAsync(party, 2000m, "CASH")))["receipt"]!);
        var manager = await SignInAsync(RoleLogins.Manager, _branch);

        var list = await ListAsync(new { }, manager);
        var sums = list["sums"]!;
        Assert.Equal((50000m, 30000m, 13000m), ((decimal)sums["netPayable"]!, (decimal)sums["onUdhaar"]!, (decimal)list["rows"]![0]!["due"]!));
        Assert.Equal([("CASH", 14000m, 2000m), ("UPI", 5000m, 0m)], sums["receipts"]!.AsArray().Select(r => ((string)r!["mode"]!, (decimal)r["in"]!, (decimal)r["out"]!)));
        Assert.Equal([("CASH", 32000m), ("UPI", 5000m)], sums["drawer"]!.AsArray().Select(r => ((string)r!["mode"]!, (decimal)r["amount"]!)));

        // By customer: only theirs. By bill number: a receipt has none.
        await DataAsync(await ReceiveAsync(await CustomerAsync(0m), 700m, keep: true));
        Assert.Equal(5700m, Upi((await ListAsync(new { }, manager))["sums"]!));
        Assert.Equal(5000m, Upi((await ListAsync(new { phone }, manager))["sums"]!));
        Assert.Null((await ListAsync(new { number = (string)bill["invoiceNo"]! }, manager))["sums"]!["receipts"]);

        // The day close: 20,000 + 14,000 - 2,000 in the drawer, three cash receipts seen, UPI for the slip.
        var count = await CountDayAsync(32000m);
        var k = count["count"]!;
        Assert.Equal((20000m, 14000m, 2000m, 32000m, 0m, 5700m, 3), ((decimal)k["billsCash"]!, (decimal)k["receiptsIn"]!, (decimal)k["receiptsOut"]!,
            (decimal)k["expected"]!, (decimal)k["difference"]!, (decimal)k["upiTotal"]!, (int)k["receiptsSeen"]!));

        // One more after the count is said, and is late cash of the next day.
        await DataAsync(await ReceiveAsync(party, 300m, "CASH"));
        var state = await DataAsync(await _shop.SendJsonAsync("/api/cash/day", null, _token, HttpMethod.Get));
        Assert.Equal(1, (int)state["latestCount"]!["sinceCount"]!["receipts"]!);
        await CloseDayAsync(count);
        At(15);
        await DataAsync(await ReceiveAsync(party, 400m, "CASH"));
        var next = (await CountDayAsync(32700m))["count"]!;
        Assert.Equal((32000m, 300m, 400m, 0m), ((decimal)next["opening"]!, (decimal)next["late"]!, (decimal)next["receiptsIn"]!, (decimal)next["difference"]!));
    }

    /// <summary>
    /// Change 3 and D21: before the count a cashier gets no cash figure, and nothing it could be worked out from: no cash
    /// receipts, and no total over the modes.
    /// </summary>
    [Fact]
    public async Task A_cashier_sees_no_cash_received_before_the_count()
    {
        var party = await CustomerAsync(500000m);
        await PostedAsync(party, 50000m, 30000m, mode: "CASH");
        await DataAsync(await ReceiveAsync(party, 12345m, "CASH"));
        await DataAsync(await ReceiveAsync(party, 5000m, "UPI"));

        var sums = (await ListAsync(new { }, _token))["sums"]!;
        Assert.True((bool)sums["cashHidden"]!);
        Assert.Null(sums["netPayable"]);
        Assert.Equal(["UPI"], sums["receipts"]!.AsArray().Select(r => (string)r!["mode"]!));
        Assert.Equal(["UPI"], sums["drawer"]!.AsArray().Select(r => (string)r!["mode"]!));
        // None of the numbers in the whole strip is the cash, or holds it.
        foreach (var hidden in new[] { "12345", "17345", "32345", "37345", "20000" }) Assert.DoesNotContain(hidden, sums.ToJsonString());

        var state = await DataAsync(await _shop.SendJsonAsync("/api/cash/day", null, _token, HttpMethod.Get));
        Assert.Null(state["latestCount"]);
        Assert.DoesNotContain("12345", state.ToJsonString());
    }

    [Fact]
    public async Task Closing_yesterday_says_how_many_of_todays_receipts_are_not_part_of_it()
    {
        var party = await CustomerAsync(0m);
        await DataAsync(await ReceiveAsync(party, 100m, "CASH", keep: true));
        At(15);
        await DataAsync(await ReceiveAsync(party, 200m, "CASH", keep: true));
        var state = await DataAsync(await _shop.SendJsonAsync("/api/cash/day?day=2027-06-14", null, _token, HttpMethod.Get));
        Assert.Equal((0, 1), ((int)state["todaysCashBills"]!, (int)state["todaysCashReceipts"]!));
        Assert.Equal(100m, (decimal)(await CountDayAsync(100m, "2027-06-14"))["count"]!["expected"]!);
    }

    // ---- who owes ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Who_owes_lists_the_oldest_open_debt_first()
    {
        var (early, _, _) = await TwoBillsAsync();                       // today the 16th
        await DataAsync(await ReceiveAsync(early, 30000m));              // A is paid: owed since the 15th now
        var old = await CustomerAsync(0m);
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        await DataAsync(await OpeningAsync(old, 7000m, admin, since: "2026-12-31"));
        var credit = await CustomerAsync(0m);
        await DataAsync(await ReceiveAsync(credit, 900m, keep: true));

        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        var rows = (await OwingAsync(new { page = new { index = 0, size = 500 } }, manager))["rows"]!.AsArray();
        var mine = rows.Where(r => (long)r!["partyId"]! == early || (long)r["partyId"]! == old || (long)r["partyId"]! == credit)
            .Select(r => ((long)r!["partyId"]!, (decimal)r["owes"]!, (string)r["since"]!, (int)r["days"]!, (string?)r["lastPaid"]));
        Assert.Equal([(old, 7000m, "2026-12-31", 167, null), (early, 50000m, "2027-06-15", 1, "2027-06-16")], mine);

        var code = (string)rows.Single(r => (long)r!["partyId"]! == old)!["partyCode"]!;
        var one = await OwingAsync(new { text = code.ToLowerInvariant() }, manager);
        Assert.Equal((1, 7000m, old), ((int)one["customers"]!, (decimal)one["total"]!, (long)one["rows"]![0]!["partyId"]!));
        Assert.Equal(0, (int)(await OwingAsync(new { text = code, minDays = 168 }, manager))["customers"]!);
    }

    /// <summary>The other side: credit the shop holds, the oldest first, and nobody who owes.</summary>
    [Fact]
    public async Task Customers_with_credit_have_their_own_list()
    {
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var owing = await CustomerAsync(0m);
        await DataAsync(await OpeningAsync(owing, 7000m, admin));
        var old = await CustomerAsync(0m);
        await DataAsync(await OpeningAsync(old, 5000m, admin, owes: false, since: "2027-01-31"));
        var recent = await CustomerAsync(0m);
        await DataAsync(await ReceiveAsync(recent, 900m, keep: true));
        await DataAsync(await PayBackAsync(recent, 200m, await SignInAsync(RoleLogins.Manager, _branch), "CASH"));

        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        var rows = (await OwingAsync(new { credit = true, page = new { index = 0, size = 500 } }, manager))["rows"]!.AsArray();
        long[] ours = [owing, old, recent];
        Assert.Equal([(old, 5000m, "2027-01-31"), (recent, 700m, "2027-06-14")],
            rows.Where(r => ours.Contains((long)r!["partyId"]!)).Select(r => ((long)r!["partyId"]!, (decimal)r["owes"]!, (string)r["since"]!)));
    }

    /// <summary>Another branch's own customer is in nobody else's list (D2).</summary>
    [Fact]
    public async Task Who_owes_leaves_out_another_branchs_own_customers()
    {
        var party = await CustomerAsync(100000m);
        await PostedAsync(party, 20000m, 20000m);
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("UPDATE core.parties SET branch_id = @_branch WHERE id = @party", new { _branch, party });
        var here = await OwingAsync(new { page = new { index = 0, size = 500 } }, await SignInAsync(RoleLogins.Manager, _branch));
        var there = await OwingAsync(new { page = new { index = 0, size = 500 } }, await SignInAsync(RoleLogins.Manager, Client.HomeBranchId));
        Assert.Contains(here["rows"]!.AsArray(), r => (long)r!["partyId"]! == party);
        Assert.DoesNotContain(there["rows"]!.AsArray(), r => (long)r!["partyId"]! == party);
    }

    // ---- evening summary -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_summary_tells_new_udhaar_receipts_and_what_was_taken_back()
    {
        await RunSummaryAsync(); // the branch starts today
        var party = await CustomerAsync(500000m);
        await PostedAsync(party, 50000m, 30000m, mode: "CASH");
        var first = (await DataAsync(await ReceiveAsync(party, 12000m, "CASH")))["receipt"]!;
        await DataAsync(await ReceiveAsync(party, 5000m, "UPI"));
        await CorrectAsync(first);
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var holder = await CustomerAsync(0m);
        await DataAsync(await OpeningAsync(holder, 8000m, admin, owes: false));
        var back = (await DataAsync(await PayBackAsync(holder, 3000m, manager, "CASH")))["receipt"]!;
        var wrong = await CustomerAsync(0m);
        await DataAsync(await OpeningAsync(wrong, 900m, admin));
        await DataAsync(await _shop.SendJsonAsync($"/api/accounts/{wrong}/opening/correct", new { note = "Other person" }, admin));

        await CloseDayAsync(await CountDayAsync(20000m - 3000m));
        await RunSummaryAsync();
        var page = await SummaryAsync(admin);
        string Said(string code, string param) => (string)Line(page, code)["params"]![param]!;
        Assert.Equal(("₹30,000.00", 1), (Said("SUMMARY_ON_UDHAAR", "amount"), (int)Line(page, "SUMMARY_ON_UDHAAR")["params"]!["bills"]!));
        Assert.Equal([("SUMMARY_PART_CASH", "₹12,000.00"), ("SUMMARY_PART_UPI", "₹5,000.00")],
            Line(page, "SUMMARY_UDHAAR_RECEIVED")["list"]!.AsArray().Select(l => ((string)l!["code"]!, (string)l["params"]!["amount"]!)));
        Assert.Equal(("ATTENTION", (string)first["receiptNo"]!), ((string)Line(page, "SUMMARY_RECEIPT_CORRECTED")["section"]!, Said("SUMMARY_RECEIPT_CORRECTED", "first")));
        Assert.Equal(("ATTENTION", Id(back)), ((string)Line(page, "SUMMARY_PAID_BACK")["section"]!, (long)Line(page, "SUMMARY_PAID_BACK")["link"]!["id"]!));
        Assert.Equal((2, "₹900.00", "₹8,000.00"), ((int)Line(page, "SUMMARY_OPENINGS")["params"]!["count"]!, Said("SUMMARY_OPENINGS", "owed"), Said("SUMMARY_OPENINGS", "advances")));
        Assert.Equal("₹900.00", Said("SUMMARY_OPENING_CORRECTED", "amount"));

        // Nothing of a customer is stored (D23), and what comes after the summary is in the next one, as late.
        await using (var conn = Db.OpenClient(Client))
        {
            var stored = await conn.QuerySingleAsync<(short Version, string Content)>(
                "SELECT content_version, content::text FROM summary.day_summary WHERE branch_id = @_branch AND business_day = '2027-06-14'", new { _branch });
            Assert.Equal(4, stored.Version); // 4: old gold sent out and melted (D22)
            Assert.DoesNotContain((string)first["partyName"]!, stored.Content);
            Assert.DoesNotContain("Cheque bounced", stored.Content);
        }
        await DataAsync(await ReceiveAsync(party, 77m));
        At(15);
        await CloseDayAsync(await CountDayAsync(17000m));
        await RunSummaryAsync();
        var late = Line(await SummaryAsync(admin), "SUMMARY_UDHAAR_RECEIVED");
        Assert.Equal(("LATE", "₹77.00"), ((string)late["section"]!, (string)late["list"]![0]!["params"]!["amount"]!));
    }

    /// <summary>Only a cash receipt all day: the drawer moved, so an unclosed day is said.</summary>
    [Fact]
    public async Task A_day_with_only_a_cash_receipt_needs_closing()
    {
        await RunSummaryAsync();
        await DataAsync(await ReceiveAsync(await CustomerAsync(0m), 500m, "CASH", keep: true));
        _clock.SetUtcNow(new DateTimeOffset(2027, 6, 14, 17, 5, 0, TimeSpan.Zero)); // 22:35 in India
        await RunSummaryAsync();
        Assert.Equal("ATTENTION", (string)Line(await SummaryAsync(await SignInAsync(RoleLogins.Admin, _branch)), "SUMMARY_NOT_CLOSED")["section"]!);
    }

    /// <summary>A summary stored before D24 has none of the new fields: it still opens, and says nothing of accounts.</summary>
    [Fact]
    public void A_summary_of_version_1_can_still_be_read()
    {
        const string old = """
            {"discountLimit":2000,"previous":null,"cash":{"moved":false,"countedDifference":null},"day":{"from":"2027-06-01","to":"2027-06-01","bills":1,
             "net":100,"sold":[],"received":[],"refunded":[],"voids":[],"closings":[],"oldGold":[],"discounts":[],"estimates":0,"estimatesNeverBilled":0,"counts":[]},"late":null}
            """;
        var content = System.Text.Json.JsonSerializer.Deserialize<SummaryContent>(old, System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.Null(content.Day.Udhaar);
        Assert.DoesNotContain(SummaryLines.From(new DateOnly(2027, 6, 1), content), l => l.Code.Contains("UDHAAR", StringComparison.Ordinal));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    private async Task<JsonNode> ListAsync(object filter, string token) => await DataAsync(await _shop.SendJsonAsync($"{Base}/list", filter, token));
    private async Task<JsonNode> OwingAsync(object filter, string token) => await DataAsync(await _shop.SendJsonAsync("/api/accounts/owing", filter, token));
    private static decimal Upi(JsonNode sums) => sums["receipts"]!.AsArray().Where(r => (string)r!["mode"]! == "UPI").Sum(r => (decimal)r!["in"]!);

    /// <summary>Counts exactly this much, in coins.</summary>
    private async Task<JsonNode> CountDayAsync(decimal counted, string? day = null) => await DataAsync(await _shop.SendJsonAsync("/api/cash/counts",
        new { countKey = Guid.NewGuid(), day = day ?? _clock.GetUtcNow().ToOffset(TimeSpan.FromMinutes(330)).ToString("yyyy-MM-dd"), coins = counted }, _token));

    private async Task CloseDayAsync(JsonNode count) => await DataAsync(await _shop.SendJsonAsync("/api/cash/closings",
        new { closeKey = Guid.NewGuid(), countId = (long)count["count"]!["id"]! }, _token));

    /// <summary>What the API's own job does every 30 seconds, for this branch. Nothing is sent.</summary>
    private async Task RunSummaryAsync()
    {
        var s = _app.Services;
        await new SummaryJob(s.GetRequiredService<ControlDb>(), s.GetRequiredService<IDbConnectionFactory>(),
            new SummaryOutbox(new OffSummarySender(), _clock, NullLogger<SummaryOutbox>.Instance), s.GetRequiredService<SummaryMessageText>(),
            s.GetRequiredService<IOptions<ClientModeOptions>>(), _clock, NullLogger<SummaryJob>.Instance)
            .RunClientAsync(new ClientDbRow(Client.Id, Client.Code, Client.DbName), _branch, CancellationToken.None);
    }

    private async Task<JsonNode> SummaryAsync(string token) => await DataAsync(await _shop.SendJsonAsync("/api/summary/day", null, token, HttpMethod.Get));
    private static JsonNode Line(JsonNode page, string code) => page["lines"]!.AsArray().Single(l => (string)l!["code"]! == code)!;
}
