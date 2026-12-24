using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>The posted bills list (POST api/sales/invoices/list) and its cash-drawer sums, as <c>caratflow_app</c>.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class InvoiceListTests(PostgresFixture db) : InvoiceTestBase(db)
{
    private static readonly DateOnly TodayIst = DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));

    [Fact]
    public async Task Only_posted_and_void_bills_of_this_branch_newest_first()
    {
        await OkAsync("save", Bill(await NewTagAsync(2m))); // a draft is never listed
        var first = await PostBillAsync([await NewTagAsync(2m)]);
        var second = await PostBillAsync([await NewTagAsync(3m)]);

        var list = await ListAsync(new { });
        Assert.Equal([Id(second), Id(first)], Rows(list).Select(r => (long)r["id"]!));
        var row = Rows(list)[0];
        Assert.Equal(((string)second["invoiceNo"]!, 1, "CARD", "POSTED", Client.UserId),
            ((string)row["invoiceNo"]!, (int)row["items"]!, (string)row["paymentModes"]!, (string)row["status"]!, (string)row["postedBy"]!));
        Assert.Equal((TodayIst.ToString("yyyy-MM-dd"), false), ((string)list["from"]!, (bool)list["allDates"]!));
    }

    [Fact]
    public async Task Another_branchs_bills_are_not_listed_found_by_tag_or_huid_nor_summed()
    {
        var other = await NewBranchAsync($"LO{_suffix}", "24", NewPrefix());
        await NewRateAsync(_purity, 6000m, 5900m, branch: other);
        var tag = await NewTagAsync(2m, branch: other);
        await AddHuidAsync(tag, out var huid);
        var token = await SignInAsync(RoleLogins.Cashier, other);
        var theirs = await PostBillAsync([tag], token: token);
        var mine = await PostBillAsync([await NewTagAsync(2m)]);

        var list = await ListAsync(new { }, await SignInAsync(RoleLogins.Manager, _branch)); // the sums: as one who may see them (D21)
        Assert.Equal([Id(mine)], Rows(list).Select(r => (long)r["id"]!));
        Assert.Equal((1, Net(mine)), ((int)list["sums"]!["bills"]!, (decimal)list["sums"]!["netPayable"]!));
        Assert.Empty(Rows(await ListAsync(new { tagNo = await TagNoAsync(tag) })));
        Assert.Empty(Rows(await ListAsync(new { huid })));
        Assert.Empty(Rows(await ListAsync(new { number = (string)theirs["invoiceNo"]! })));
        Assert.Single(Rows(await ListAsync(new { huid }, token))); // the other branch does find it
    }

    [Fact]
    public async Task A_bill_paid_three_ways_with_several_lines_is_summed_once()
    {
        var bill = await PostBillAsync([await NewTagAsync(2m), await NewTagAsync(3m), await NewTagAsync(4m)], split: true,
            customer: new { custName = "Meena", custAddress = "4 Ring Road" }); // above the rule 46 limit
        var net = Net(bill);

        // A manager may see the day close's figures (cash.view): every mode. The cashier gets no CASH row while the day is
        // not closed (D21), decided by the server.
        var sums = (await ListAsync(new { }, await SignInAsync(RoleLogins.Manager, _branch)))["sums"]!;
        Assert.Equal((1, net), ((int)sums["bills"]!, (decimal)sums["netPayable"]!));
        var received = sums["received"]!.AsArray().ToDictionary(m => (string)m!["mode"]!, m => (decimal)m!["amount"]!);
        Assert.Equal(["CARD", "CASH", "UPI"], received.Keys.Order());
        Assert.Equal((1000m, 2000m, net - 3000m), (received["CASH"], received["UPI"], received["CARD"]));
        var cashier = (await ListAsync(new { }))["sums"]!;
        Assert.True((bool)cashier["cashHidden"]!);
        Assert.Equal(["CARD", "UPI"], cashier["received"]!.AsArray().Select(m => (string)m!["mode"]!).Order());
        Assert.DoesNotContain("CASH", cashier["drawer"]!.ToJsonString());
        Assert.Equal("CARD, CASH, UPI", (string)Rows(await ListAsync(new { }))[0]["paymentModes"]!);
    }

    /// <summary>
    /// D21: a cashier (no <c>cash.view</c>) must not be able to work out the day's cash from the sums. Not one amount in
    /// the answer's sums, nor one amount minus any of the others, may equal the cash: net payable minus the other modes
    /// IS the cash, so with the cash hidden the net payable goes too. (Single bills stay visible: a known limit in D21.)
    /// </summary>
    [Fact]
    public async Task From_the_sums_a_cashier_gets_the_cash_cannot_be_worked_out()
    {
        await PostBillAsync([await NewTagAsync(2m), await NewTagAsync(3m)], split: true,
            customer: new { custName = "Meena", custAddress = "4 Ring Road" }); // ₹1,000 cash, ₹2,000 UPI, the rest by card
        var manager = (await ListAsync(new { }, await SignInAsync(RoleLogins.Manager, _branch)))["sums"]!;
        var cash = manager["drawer"]!.AsArray().Where(m => (string)m!["mode"]! == "CASH").Sum(m => (decimal)m!["amount"]!);
        Assert.True(cash >= 1000m);

        var sums = (await ListAsync(new { }))["sums"]!;
        Assert.True((bool)sums["cashHidden"]!);
        Assert.Null(sums["netPayable"]);
        var amounts = Amounts(sums).ToList();
        Assert.DoesNotContain(cash, amounts);
        for (var mask = 1; mask < 1 << amounts.Count; mask++)
        for (var i = 0; i < amounts.Count; i++)
        {
            if ((mask & (1 << i)) != 0) continue;
            var others = amounts.Where((_, j) => (mask & (1 << j)) != 0).Sum();
            Assert.False(amounts[i] - others == cash, $"{amounts[i]} minus {others} is the cash: {sums.ToJsonString()}");
        }

        // Every money amount in the sums (counts of bills are not money).
        static IEnumerable<decimal> Amounts(JsonNode node) => node switch
        {
            JsonObject o => o.Where(kv => kv.Key is not ("bills" or "voided")).SelectMany(kv => kv.Value is null ? [] : Amounts(kv.Value)),
            JsonArray a => a.SelectMany(n => n is null ? [] : Amounts(n)),
            JsonValue v when v.TryGetValue(out decimal d) => [d],
            _ => [],
        };
    }

    [Fact]
    public async Task The_sums_cover_every_page_and_equal_the_rows()
    {
        for (var i = 0; i < 5; i++) await PostBillAsync([await NewTagAsync(2m + i)]);

        var rows = new List<JsonNode>();
        JsonNode? first = null;
        var manager = await SignInAsync(RoleLogins.Manager, _branch); // the sums: as one who may see them (D21)
        for (var page = 0; page < 3; page++)
        {
            var list = await ListAsync(new { page = new { index = page, size = 2 } }, manager);
            first ??= list;
            Assert.True(JsonNode.DeepEquals(first["sums"], list["sums"])); // the same on every page
            rows.AddRange(Rows(list));
        }
        Assert.Equal(5, rows.Select(r => (long)r["id"]!).Distinct().Count());
        Assert.Equal((5, rows.Sum(r => (decimal)r["netPayable"]!)), ((int)first!["sums"]!["bills"]!, (decimal)first["sums"]!["netPayable"]!));
        Assert.Equal(rows.Sum(r => (decimal)r["netPayable"]!), first["sums"]!["received"]!.AsArray().Sum(m => (decimal)m!["amount"]!));
    }

    /// <summary>
    /// A bill voided the same day (by a manager, through the endpoint): listed, not in the bill count or net, its payment
    /// still received, its refund given back, and the drawer holds only the kept bill (D18 "Posted bills list").
    /// </summary>
    [Fact]
    public async Task A_void_bill_is_listed_counted_as_voided_and_its_refund_comes_off_the_drawer()
    {
        var kept = await PostBillAsync([await NewTagAsync(2m)]);
        var voided = await PostBillAsync([await NewTagAsync(3m)]);
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        await DataAsync(await _http.SendJsonAsync($"{Base}/{Id(voided)}/void", new
        {
            rowVersion = (int)voided["rowVersion"]!, reason = "test", refunds = new[] { new { mode = "CARD", amount = Net(voided) } },
        }, manager));

        var list = await ListAsync(new { }, manager); // the sums: as one who may see them (D21)
        var sums = list["sums"]!;
        Assert.Equal(["VOID", "POSTED"], Rows(list).Select(r => (string)r["status"]!));
        Assert.Equal((1, Net(kept), 1), ((int)sums["bills"]!, (decimal)sums["netPayable"]!, (int)sums["voided"]!));
        Assert.Equal(Net(kept) + Net(voided), sums["received"]!.AsArray().Sum(m => (decimal)m!["amount"]!));
        Assert.Equal(Net(voided), sums["refunded"]!.AsArray().Sum(m => (decimal)m!["amount"]!));
        Assert.Equal(Net(kept), sums["drawer"]!.AsArray().Sum(m => (decimal)m!["amount"]!));
        Assert.Equal([Id(voided)], Rows(await ListAsync(new { status = "VOID" })).Select(r => (long)r["id"]!));
        var row = Rows(list)[0];
        Assert.Equal(Client.UserId, (string)row["postedBy"]!); // still who posted it, not who voided it
        Assert.Equal(("test", false), ((string)row["voidReason"]!, (bool)row["voidedByPoster"]!));
        Assert.NotEqual(Client.UserId, (string)row["voidedBy"]!);

        // The other filters narrow the refunds too, and never count one twice: a phone nobody used finds none.
        var nobody = await ListAsync(new { phone = "9000000001" });
        Assert.Empty(nobody["sums"]!["refunded"]!.AsArray());
        Assert.Equal(0, (int)nobody["sums"]!["voided"]!);
    }

    [Fact]
    public async Task A_bill_posted_at_20_00_utc_is_in_the_next_days_list()
    {
        // 01:30 IST today = 20:00 UTC the day before. Built from TODAY IN IST, not from the UTC date: between 18:30 and
        // 24:00 UTC those are different days.
        var evening = new DateTimeOffset(TodayIst.ToDateTime(new TimeOnly(1, 30)), TimeSpan.FromMinutes(330)).ToUniversalTime();
        Assert.Equal(20, evening.Hour);
        var clock = new FakeTimeProvider(evening);
        await NewRateAsync(_purity, 6000m, 5900m, evening.AddHours(-1));
        await using var app = Db.CreateClockedApp(clock);
        var bill = await PostBillAsync([await NewTagAsync(2m)], http: app.CreateClient());

        Assert.Equal(TodayIst.ToString("yyyy-MM-dd"), (string)bill["invoiceDate"]!);
        Assert.Equal([Id(bill)], Rows(await ListAsync(new { })).Select(r => (long)r["id"]!));
        var yesterday = TodayIst.AddDays(-1).ToString("yyyy-MM-dd");
        Assert.Empty(Rows(await ListAsync(new { from = yesterday, to = yesterday })));
    }

    [Fact]
    public async Task A_short_number_finds_the_bill_in_every_financial_year_newest_first_and_more_than_6_digits_is_refused()
    {
        // Number 000001 of last financial year (posted on a clock a year back), then 000001 of this one.
        var lastYear = DateTimeOffset.UtcNow.AddYears(-1);
        await NewRateAsync(_purity, 6000m, 5900m, lastYear.AddHours(-1));
        var clock = new FakeTimeProvider(lastYear);
        await using var app = Db.CreateClockedApp(clock);
        var old = await PostBillAsync([await NewTagAsync(2m)], http: app.CreateClient());
        var now = await PostBillAsync([await NewTagAsync(2m)]);
        Assert.EndsWith("/000001", (string)old["invoiceNo"]!);
        Assert.EndsWith("/000001", (string)now["invoiceNo"]!);

        var found = await ListAsync(new { number = "1" });
        Assert.Equal([Id(now), Id(old)], Rows(found).Select(r => (long)r["id"]!));
        Assert.True((bool)found["allDates"]!);
        Assert.Equal([Id(now)], Rows(await ListAsync(new { number = ((string)now["invoiceNo"]!).ToLowerInvariant() })).Select(r => (long)r["id"]!));
        Assert.Equal(2, Rows(await ListAsync(new { number = "000001" })).Count);

        // lpad('1000001', 6, '0') would be '100000': refused, not a wrong bill.
        var message = Assert.Single(await RefusedListAsync(new { number = "1000001" }));
        Assert.Equal((MessageCodes.InvoiceNumberTooLong, "number"), (message.Code, message.Field));
    }

    [Fact]
    public async Task Phone_customer_tag_and_huid_filters()
    {
        var phone = $"9{Random.Shared.NextInt64(100_000_000, 1_000_000_000)}";
        var tag = await NewTagAsync(2m);
        await AddHuidAsync(tag, out var huid);
        var asha = await PostBillAsync([tag], customer: new { custName = "Asha Patel", custPhone = "0" + phone });
        await PostBillAsync([await NewTagAsync(2m)], customer: new { custName = "Ravi", custPhone = (string?)null });

        foreach (var spelling in new[] { phone, "+91" + phone, $"{phone[..5]} {phone[5..]}", "0091" + phone })
            Assert.Equal([Id(asha)], Rows(await ListAsync(new { phone = spelling })).Select(r => (long)r["id"]!));
        Assert.Equal([Id(asha)], Rows(await ListAsync(new { customer = "pAtEl" })).Select(r => (long)r["id"]!));
        Assert.Empty(Rows(await ListAsync(new { customer = "%" }))); // LIKE wildcards are plain text
        Assert.Equal([Id(asha)], Rows(await ListAsync(new { tagNo = (await TagNoAsync(tag)).ToLowerInvariant() })).Select(r => (long)r["id"]!));
        Assert.Equal([Id(asha)], Rows(await ListAsync(new { huid = huid.ToLowerInvariant() })).Select(r => (long)r["id"]!));
    }

    /// <summary>A line posted before migration 113 stored no HUIDs: the tag's are searched instead.</summary>
    [Fact]
    public async Task A_huid_of_a_bill_posted_before_113_is_found_through_its_tag()
    {
        var tag = await NewTagAsync(2m);
        await AddHuidAsync(tag, out var huid);
        var bill = await PostBillAsync([tag]);
        await using (var conn = Db.OpenClient(Client))
        {
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            // The superuser skips the D6 trigger to make the row look like one posted before 113.
            await conn.ExecuteAsync("SET LOCAL session_replication_role = replica", transaction: tx);
            await conn.ExecuteAsync("UPDATE sales.invoice_line SET huids = NULL WHERE invoice_id = @Id", new { Id = Id(bill) }, tx);
            await tx.CommitAsync();
        }
        Assert.Equal([Id(bill)], Rows(await ListAsync(new { huid })).Select(r => (long)r["id"]!));
    }

    /// <summary>
    /// A customer back with last month's bill: a name or phone with BOTH dates blank searches the last 366 days, not
    /// only today. Without a name or phone, or with one date given, a blank date is still today.
    /// </summary>
    [Fact]
    public async Task A_name_or_phone_with_blank_dates_searches_the_last_366_days()
    {
        var name = $"Kiran {Guid.NewGuid():N}";
        var phone = $"9{Random.Shared.NextInt64(100_000_000, 1_000_000_000)}";
        var customer = new { custName = name, custPhone = phone };
        async Task<JsonNode> PostDaysAgoAsync(int days)
        {
            var at = DateTimeOffset.UtcNow.AddDays(-days);
            await NewRateAsync(_purity, 6000m, 5900m, at.AddHours(-1));
            await using var app = Db.CreateClockedApp(new FakeTimeProvider(at));
            return await PostBillAsync([await NewTagAsync(2m)], customer: customer, http: app.CreateClient());
        }
        var tooOld = await PostDaysAgoAsync(400);
        var lastMonth = await PostDaysAgoAsync(300);
        var today = await PostBillAsync([await NewTagAsync(2m)], customer: customer);
        var day = (DateOnly d) => d.ToString("yyyy-MM-dd");

        foreach (var filter in new object[] { new { customer = name }, new { phone }, new { customer = name, from = (string?)null, to = (string?)null } })
        {
            var list = await ListAsync(filter);
            Assert.Equal([Id(today), Id(lastMonth)], Rows(list).Select(r => (long)r["id"]!));
            Assert.Equal((day(TodayIst.AddDays(-365)), day(TodayIst)), ((string)list["from"]!, (string)list["to"]!));
        }
        Assert.DoesNotContain(Id(tooOld), Rows(await ListAsync(new { customer = name })).Select(r => (long)r["id"]!));

        // Without a name or phone, blank dates are today.
        var all = await ListAsync(new { });
        Assert.DoesNotContain(Id(lastMonth), Rows(all).Select(r => (long)r["id"]!));
        Assert.Equal((day(TodayIst), day(TodayIst)), ((string)all["from"]!, (string)all["to"]!));
        // One date given: the blank one is still today.
        var onlyTo = await ListAsync(new { customer = name, to = day(TodayIst) });
        Assert.Equal([Id(today)], Rows(onlyTo).Select(r => (long)r["id"]!));
        Assert.Equal(day(TodayIst), (string)onlyTo["from"]!);
        var onlyFrom = await ListAsync(new { customer = name, from = day(TodayIst.AddDays(-310)) });
        Assert.Equal([Id(today), Id(lastMonth)], Rows(onlyFrom).Select(r => (long)r["id"]!));
        Assert.Equal(day(TodayIst), (string)onlyFrom["to"]!);
    }

    [Fact]
    public async Task Bad_dates_are_refused()
    {
        Assert.Equal(MessageCodes.DateRangeInvalid, Assert.Single(await RefusedListAsync(new { from = "2026-05-02", to = "2026-05-01" })).Code);
        Assert.Equal(MessageCodes.DateRangeTooLong, Assert.Single(await RefusedListAsync(new { from = "2025-01-01", to = "2026-01-02" })).Code);
        Assert.Equal(HttpStatusCode.OK, (await _http.SendJsonAsync($"{Base}/list", new { from = "2025-01-01", to = "2025-12-31" }, _token)).StatusCode);
    }

    [Fact]
    public async Task Every_role_with_sales_view_may_list()
    {
        var auditor = await SignInAsync(RoleLogins.Auditor, _branch);
        Assert.Equal(HttpStatusCode.OK, (await _http.SendJsonAsync($"{Base}/list", new { }, auditor)).StatusCode);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private static long Id(JsonNode bill) => (long)bill["id"]!;

    private static decimal Net(JsonNode bill) => (decimal)bill["totals"]!["netPayable"]!;
    private static List<JsonNode> Rows(JsonNode list) => list["rows"]!.AsArray().Select(r => r!).ToList();

    private async Task<JsonNode> ListAsync(object body, string? token = null) =>
        await DataAsync(await _http.SendJsonAsync($"{Base}/list", body, token ?? _token));

    private async Task<List<Common.Models.ApiMessage>> RefusedListAsync(object body)
    {
        var response = await _http.SendJsonAsync($"{Base}/list", body, _token);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        return (await response.ReadAsync<object>()).Messages;
    }

    private async Task<string> TagNoAsync(long tag)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @tag", new { tag }) ?? "";
    }

    private Task AddHuidAsync(long tag, out string huid)
    {
        var value = huid = new string(Enumerable.Range(0, 6).Select(_ => "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"[Random.Shared.Next(32)]).ToArray());
        return AddAsync();

        async Task AddAsync()
        {
            await using var conn = Db.OpenClient(Client);
            await conn.ExecuteAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@tag, @value)", new { tag, value });
        }
    }

    /// <summary>Prices, holds and posts a bill; paid by card, or (split) ₹1,000 cash + ₹2,000 UPI + the rest by card.</summary>
    private async Task<JsonNode> PostBillAsync(long[] tags, bool split = false, object? customer = null, string? token = null, HttpClient? http = null)
    {
        var body = JsonSerializer.SerializeToNode(customer ?? new { }, JsonSerializerOptions.Web)!;
        body["lines"] = JsonSerializer.SerializeToNode(tags.Select(t => new { tagId = t, tagRowVersion = 1 }));
        var net = (decimal)(await OkAsync("calculate", body, http, token))["bill"]!["totals"]!["netPayable"]!;
        object[] payments = split
            ? [new { mode = "CASH", amount = 1000m }, new { mode = "UPI", amount = 2000m, reference = "UPI123" }, new { mode = "CARD", amount = net - 3000m }]
            : [new { mode = "CARD", amount = net }];
        body["payments"] = JsonSerializer.SerializeToNode(payments);
        var draft = (await OkAsync("save", body, http, token))["bill"]!;
        return (await OkAsync($"{Id(draft)}/post", new { rowVersion = (int)draft["rowVersion"]! }, http, token))["bill"]!;
    }
}
