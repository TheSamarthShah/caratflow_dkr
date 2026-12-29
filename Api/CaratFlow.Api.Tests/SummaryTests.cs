using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Core.Clients;
using CaratFlow.Api.Summary;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// The owner's evening summary (D23, migration 123). Bills, voids, counts, estimates and closings are made through their own
/// endpoints; the summary job runs on the API's own services, so it is <c>caratflow_app</c> (D17) that reads and writes. Every
/// test has its own branch and clock. Voids are dated by the database clock, so the tests with voids run on real days and the
/// others in June 2027.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SummaryTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private const string Phone = "+919876501234", Customer = "Secret Customer";

    /// <summary>One per test: cash per person and day is limited by phone (section 186).</summary>
    private readonly string CustomerPhone = $"98{Random.Shared.Next(10_000_000, 99_999_999)}";
    private FakeTimeProvider _clock = null!;
    private CaratFlowApp _app = null!;
    private HttpClient _shop = null!;
    private readonly FakeSender _sender = new();
    private readonly ListLogger _log = new();
    private string? _manager, _owner;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        await StartAppAsync(Ist(10, 10, 0));
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        _shop.Dispose();
        await _app.DisposeAsync();
    }

    private async Task StartAppAsync(DateTimeOffset now)
    {
        if (_app is not null) { _shop.Dispose(); await _app.DisposeAsync(); }
        _clock = new FakeTimeProvider(now);
        _app = Db.CreateClockedApp(_clock);
        _shop = _app.CreateClient();
        _sender.Clock = _clock;
    }

    // ---- what it says ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Yesterday and today on the real calendar. Every figure is compared with the answers of the bills, day close, estimate
    /// and stock count endpoints, never with the summary's own SQL.
    /// </summary>
    [Fact]
    public async Task Every_line_agrees_with_what_was_done_and_attention_comes_first()
    {
        var noon = Noon(DateTimeOffset.UtcNow);
        await StartAppAsync(noon.AddDays(-1));
        await NewRateAsync(_purity, 6000m, 5900m, noon.AddDays(-4));
        await NewRateAsync(await FineGoldAsync(), 6000m, 5900m, noon.AddDays(-4));
        await RunAsync();
        var yesterdays = await BillAsync(2m, "CASH");
        await CloseDayAsync(Net(yesterdays));
        await RunAsync();
        Assert.Equal("CLOSED", (string)(await PageAsync(Today))["writtenBecause"]!);
        var afterClosing = await BillAsync(3m, "CARD"); // after yesterday's summary: late

        _clock.SetUtcNow(noon);
        var cash = await BillAsync(2m, "CASH");
        var discounted = await BillAsync(5m, "UPI", discount: 2500m, oldGold: 1m);
        await BillAsync(5m, "UPI", discount: 0m);
        var voided = await BillAsync(4m, "CASH");
        await VoidAsync(voided, "Bill was for Secret Customer");
        await VoidAsync(yesterdays, "Came back");
        await EstimateAsync(await NewTagAsync(2m));
        var missing = await NewTagAsync(7.5m);
        var count = await CountStockAsync(missing);
        var expected = Net(yesterdays) + Net(cash) - Net(yesterdays);
        await CloseDayAsync(expected - 40m);
        await RunAsync();

        var page = await PageAsync(Today);
        var strip = (await DataAsync(await _shop.SendJsonAsync($"{Base}/list", new { }, await ManagerAsync())))["sums"]!;
        Assert.Equal(("CLOSED", (string?)null), ((string)page["writtenBecause"]!, (string?)page["comesAt"]));

        // The bills list of today says the same.
        var sales = Line(page, "SUMMARY_SALES");
        Assert.Equal(((int)strip["bills"]!, Money((decimal)strip["netPayable"]!)), ((int)sales["params"]!["bills"]!, (string)sales["params"]!["amount"]!));
        Assert.Equal(3, (int)strip["bills"]!);
        Assert.Equal("12.000", Part(sales, "SUMMARY_PART_GOLD", "weight")); // 2 + 5 + 5 g, not the voided 4 g
        foreach (var (code, sums) in new[] { ("SUMMARY_RECEIVED", "received"), ("SUMMARY_REFUNDED", "refunded") })
        {
            var modes = strip[sums]!.AsArray();
            Assert.Equal(modes.Count, Line(page, code)["list"]!.AsArray().Count);
            foreach (var m in modes) Assert.Equal(Money((decimal)m!["amount"]!), Part(Line(page, code), $"SUMMARY_PART_{m["mode"]}", "amount"));
        }

        var gold = Line(page, "SUMMARY_OLD_GOLD");
        Assert.Equal((Money((decimal)discounted["totals"]!["oldGoldTotal"]!), "1.000"), ((string)gold["params"]!["amount"]!, Part(gold, "SUMMARY_PART_GOLD", "weight")));
        var discount = Assert.Single(Lines(page, "SUMMARY_DISCOUNT"));
        Assert.Equal(("₹2,500.00", Id(discounted)), ((string)discount["params"]!["amount"]!, (long)discount["link"]!["id"]!));
        Assert.Equal((1, 1), ((int)Line(page, "SUMMARY_ESTIMATES")["params"]!["made"]!, (int)Line(page, "SUMMARY_ESTIMATES")["params"]!["open"]!));
        var stock = Line(page, "SUMMARY_COUNT_MISSING");
        Assert.Equal((count, 1, "7.500"), ((long)stock["link"]!["id"]!, (int)stock["params"]!["pieces"]!, (string)stock["params"]!["weight"]!));
        Assert.Equal("₹40.00", (string)Line(page, "SUMMARY_CLOSED_SHORT")["params"]!["amount"]!);

        // Both voids: today's bill and yesterday's. Who is in the line; why comes from the bill, never from the summary.
        var voids = Lines(page, "SUMMARY_VOID");
        Assert.Equal([Id(voided), Id(yesterdays)], voids.Select(v => (long)v["link"]!["id"]!));
        Assert.All(voids, v => Assert.Equal("Test Cashier", (string)v["params"]!["by"]!));
        Assert.Equal("Bill was for Secret Customer", (string)page["voidReasons"]![Id(voided).ToString()]!);

        // Yesterday's late bill is here, named as late, and yesterday's summary did not change.
        var late = Lines(page, "SUMMARY_SALES", "LATE").Single();
        Assert.Equal((1, Money(Net(afterClosing))), ((int)late["params"]!["bills"]!, (string)late["params"]!["amount"]!));
        Assert.Equal(Iso(Today.AddDays(-1)), (string)page["lateFrom"]!);
        Assert.Equal(1, (int)Line(await PageAsync(Today.AddDays(-1)), "SUMMARY_SALES")["params"]!["bills"]!);

        var sections = page["lines"]!.AsArray().Select(l => (string)l!["section"]!).ToList();
        Assert.Equal(sections.OrderBy(s => s switch { "ATTENTION" => 0, "LATE" => 1, _ => 2 }), sections);

        // Nothing about a customer, and no typed reason, is stored.
        await using var conn = Db.OpenAppClient(Client);
        var stored = string.Join('\n', await conn.QueryAsync<string>("SELECT content::text FROM summary.day_summary WHERE branch_id = @_branch", new { _branch }));
        foreach (var secret in new[] { Customer, "Secret", CustomerPhone, "Came back", "reason" })
            Assert.DoesNotContain(secret, stored, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The old gold book (D22): a packet nobody handed over is named every evening until somebody does; a weighing above the limit
    /// is told once, on its own day, with both names; a missing packet has its own line first and then stays as "still missing".
    /// </summary>
    [Fact]
    public async Task Old_gold_not_handed_over_differing_or_missing_needs_attention()
    {
        await NewRateAsync(_purity, 6000m, 5900m, Ist(9, 10, 0));
        await NewRateAsync(await FineGoldAsync(), 6000m, 5900m, Ist(9, 10, 0));
        await RunAsync(); // the branch starts today
        var first = await BillAsync(5m, "UPI", oldGold: 1m);
        var second = await BillAsync(5m, "UPI", oldGold: 1m);
        _clock.SetUtcNow(Ist(10, 23, 0));
        await RunAsync();
        var page = await PageAsync(new DateOnly(2027, 6, 10));
        var waiting = Line(page, "SUMMARY_OLD_GOLD_WAITING");
        Assert.Equal(("ATTENTION", 2, $"{first["invoiceNo"]}-1", "10/06/2027"), ((string)waiting["section"]!, (int)waiting["params"]!["count"]!,
            (string)waiting["params"]!["no"]!, (string)waiting["params"]!["day"]!));

        _clock.SetUtcNow(Ist(11, 12, 0));
        var lots = (await DataAsync(await _shop.SendJsonAsync("/api/old-gold/waiting", null, await ManagerAsync(), HttpMethod.Get))).AsArray();
        Task<HttpResponseMessage> WeighAsync(int i, object body) => _shop.SendJsonAsync("/api/old-gold/checks", body, _manager);
        // 1 g at 91.6 was 0.916 g fine, ₹5,404.40; at 50 it is 0.500 g, ₹2,950.00.
        await DataAsync(await WeighAsync(0, new { checkKey = Guid.NewGuid(), lotId = (long)lots[0]!["id"]!, found = true, grossWt = 1m, touchPercent = 50m }));
        await DataAsync(await WeighAsync(1, new { checkKey = Guid.NewGuid(), lotId = (long)lots[1]!["id"]!, found = false }));
        _clock.SetUtcNow(Ist(11, 23, 0));
        await RunAsync();
        page = await PageAsync(new DateOnly(2027, 6, 11));
        Assert.Empty(Lines(page, "SUMMARY_OLD_GOLD_WAITING"));
        Assert.Empty(Lines(page, "SUMMARY_OLD_GOLD_MISSING")); // its own line says it today
        var differs = Line(page, "SUMMARY_OLD_GOLD_DIFFERS");
        Assert.Equal((Money(-2454.40m), "Test Cashier", (long)lots[0]!["id"]!), ((string)differs["params"]!["amount"]!, (string)differs["params"]!["taken"]!, (long)differs["link"]!["id"]!));
        Assert.Equal((Money(-5404.40m), $"{second["invoiceNo"]}-1"), ((string)Line(page, "SUMMARY_OLD_GOLD_NOT_FOUND")["params"]!["amount"]!,
            (string)Line(page, "SUMMARY_OLD_GOLD_NOT_FOUND")["params"]!["no"]!));

        _clock.SetUtcNow(Ist(12, 23, 0));
        await RunAsync();
        page = await PageAsync(new DateOnly(2027, 6, 12));
        Assert.Equal(1, (int)Line(page, "SUMMARY_OLD_GOLD_MISSING")["params"]!["count"]!);
        Assert.Empty(Lines(page, "SUMMARY_OLD_GOLD_DIFFERS"));
    }

    /// <summary>Old gold that leaves the safe (D22, step 2): sent out, long out, and what came back, each on its own day.</summary>
    [Fact]
    public async Task Old_gold_sent_out_and_melted_is_told_with_its_loss()
    {
        await NewRateAsync(_purity, 6000m, 5900m, Ist(9, 10, 0));
        await NewRateAsync(await FineGoldAsync(), 6000m, 5900m, Ist(9, 10, 0));
        await RunAsync(); // the branch starts today
        await BillAsync(5m, "UPI", oldGold: 1m);
        var manager = await ManagerAsync();
        var lot = (long)(await DataAsync(await _shop.SendJsonAsync("/api/old-gold/waiting", null, manager, HttpMethod.Get))).AsArray().Single()!["id"]!;
        await DataAsync(await _shop.SendJsonAsync("/api/old-gold/checks", new { checkKey = Guid.NewGuid(), lotId = lot, found = true, grossWt = 1m, touchPercent = 91.6m }, manager));
        var party = await NewPartyAsync("24", null);
        var batch = (await DataAsync(await _shop.SendJsonAsync("/api/old-gold/batches",
            new { batchKey = Guid.NewGuid(), partyId = party, lotIds = new[] { lot }, note = "Not for the summary" }, manager)))["detail"]!["batch"]!;
        _clock.SetUtcNow(Ist(10, 23, 0));
        await RunAsync();
        var page = await PageAsync(new DateOnly(2027, 6, 10));
        var sent = Line(page, "SUMMARY_GOLD_SENT");
        Assert.Equal(("DAY", (string)batch["batchNo"]!, 1, "0.916", (long)batch["id"]!), ((string)sent["section"]!, (string)sent["params"]!["no"]!,
            (int)sent["params"]!["count"]!, (string)sent["params"]!["weight"]!, (long)sent["link"]!["id"]!));
        Assert.Empty(Lines(page, "SUMMARY_OLD_GOLD_LONG_OUT"));

        // Seven days later nothing is back: said every evening until somebody records what became of it.
        _clock.SetUtcNow(Ist(17, 23, 0));
        await RunAsync();
        Assert.Equal((string)batch["batchNo"]!, (string)Line(await PageAsync(new DateOnly(2027, 6, 17)), "SUMMARY_OLD_GOLD_LONG_OUT")["params"]!["no"]!);

        _clock.SetUtcNow(Ist(18, 12, 0));
        await DataAsync(await _shop.SendJsonAsync($"/api/old-gold/batches/{batch["id"]}/result",
            new { resultKey = Guid.NewGuid(), outcome = "MELTED", barWt = 0.9m, touchPercent = 99.5m }, await SignInAsync(RoleLogins.Manager, _branch)));
        _clock.SetUtcNow(Ist(18, 23, 0));
        await RunAsync();
        page = await PageAsync(new DateOnly(2027, 6, 18));
        var melted = Line(page, "SUMMARY_GOLD_MELTED"); // 0.900 g at 99.5 % is 0.896 g (0.8955)
        Assert.Equal(("ATTENTION", "0.916", "0.896", "0.020", "2.18"), ((string)melted["section"]!, (string)melted["params"]!["weight"]!,
            (string)melted["params"]!["back"]!, (string)melted["params"]!["loss"]!, (string)melted["params"]!["percent"]!));
        Assert.Empty(Lines(page, "SUMMARY_OLD_GOLD_LONG_OUT"));
        Assert.Single(Lines(page, "SUMMARY_OLD_GOLD_WAITING")); // the bar: nobody has weighed it
    }

    /// <summary>Purchases (D27): bills entered, what was closed, what waits long for its tags, and pieces tagged without a bill.</summary>
    [Fact]
    public async Task Purchases_and_pieces_without_a_bill_are_told()
    {
        await RunAsync(); // the branch starts today
        var manager = await ManagerAsync();
        long supplier;
        await using (var conn = Db.OpenClient(Client))
            supplier = await conn.ExecuteScalarAsync<long>("INSERT INTO core.parties (party_code, name, is_supplier) VALUES (@Code, 'Secret Wholesale', TRUE) RETURNING id",
                new { Code = $"SQ{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}" });
        Task<HttpResponseMessage> BuyAsync(string no) => _shop.SendJsonAsync("/api/purchases", new
        {
            saveKey = Guid.NewGuid(), header = new { supplierId = supplier, supplierBillNo = no, supplierBillDate = "2027-06-01" },
            lines = new { add = new[] { new { categoryId = _category, purityId = _purity, pieces = 2, grossWt = 10m, amount = 50000m } } }, totals = new { totalAmount = 50000m },
        }, manager);
        Task<HttpResponseMessage> TagAsync(string token, long? line) => _shop.SendJsonAsync("/api/stock/tags/save",
            new { header = new { categoryId = _category, purityId = _purity, grossWt = 5m, makingType = "FIXED", makingValue = 1m, purchaseLineId = line } }, token);
        var first = (await DataAsync(await BuyAsync("S-1")))["detail"]!;
        var second = (await DataAsync(await BuyAsync("S-2")))["detail"]!;
        var line = (long)first["lines"]![0]!["id"]!;
        await DataAsync(await TagAsync(manager, line));
        await DataAsync(await TagAsync(manager, null));
        await DataAsync(await _shop.SendJsonAsync($"/api/purchases/lines/{line}/close", new { reason = "Meena has it" }, manager));
        _clock.SetUtcNow(Ist(10, 23, 0));
        await RunAsync();
        var page = await PageAsync(new DateOnly(2027, 6, 10));
        var bought = Line(page, "SUMMARY_PURCHASES");
        Assert.Equal((2, Money(100000m)), ((int)bought["params"]!["bills"]!, (string)bought["params"]!["amount"]!));
        var closed = Line(page, "SUMMARY_PURCHASE_LINE_CLOSED");
        Assert.Equal(("ATTENTION", 1, "5.000", (long)first["bill"]!["id"]!), ((string)closed["section"]!, (int)closed["params"]!["pieces"]!,
            (string)closed["params"]!["weight"]!, (long)closed["link"]!["id"]!));
        Assert.Empty(Lines(page, "SUMMARY_PURCHASE_WAITING"));
        Assert.Empty(Lines(page, "SUMMARY_TAGS_NO_BILL")); // the first summary only notes where it starts
        await using (var conn = Db.OpenClient(Client))
        {
            var stored = await conn.ExecuteScalarAsync<string>("SELECT content::text FROM summary.day_summary WHERE branch_id = @_branch AND business_day = '2027-06-10'", new { _branch });
            Assert.DoesNotContain("Secret Wholesale", stored);
            Assert.DoesNotContain("Meena has it", stored);
        }

        _clock.SetUtcNow(Ist(17, 12, 0));
        await RunAsync(); // the quiet days in between
        await DataAsync(await TagAsync(await SignInAsync(RoleLogins.Manager, _branch), null));
        _clock.SetUtcNow(Ist(17, 23, 0));
        await RunAsync();
        page = await PageAsync(new DateOnly(2027, 6, 17));
        Assert.Equal((string)second["bill"]!["billNo"]!, (string)Line(page, "SUMMARY_PURCHASE_WAITING")["params"]!["no"]!);
        Assert.Equal(1, (int)Line(page, "SUMMARY_TAGS_NO_BILL")["params"]!["count"]!);
        Assert.Empty(Lines(page, "SUMMARY_PURCHASES"));
    }

    /// <summary>
    /// Suppliers (D27, step 2): each cash payment and each one taken back is a line of the page. In the message ten cash payments are ONE
    /// line, so a missing piece still gets there. A payment after the summary is late in the next one, and nothing is told twice.
    /// </summary>
    [Fact]
    public async Task Payments_to_suppliers_are_told_once_and_never_push_a_missing_piece_out_of_the_message()
    {
        await SendOnAsync();
        await RunAsync(); // the branch starts today
        var manager = await ManagerAsync();
        long supplier;
        await using (var conn = Db.OpenClient(Client))
            supplier = await conn.ExecuteScalarAsync<long>("INSERT INTO core.parties (party_code, name, is_supplier) VALUES (@Code, 'Secret Wholesale', TRUE) RETURNING id",
                new { Code = $"SR{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}" });
        await DataAsync(await _shop.SendJsonAsync($"/api/purchases/accounts/{supplier}/opening",
            new { saveKey = Guid.NewGuid(), weOwe = true, amount = 200000m, stoodOn = "2027-05-31", payBy = "2027-06-12" }, await OwnerAsync()));
        async Task<JsonNode> PayAsync(decimal amount, string mode, decimal? dayTotal = null, string? cheque = null) => (await DataAsync(await _shop.SendJsonAsync("/api/purchases/payments",
            new { saveKey = Guid.NewGuid(), supplierId = supplier, mode, amount, reference = mode == "CASH" ? null : "SECRET-REF", chequeDate = cheque, cashDayTotal = dayTotal }, manager)))["payment"]!;
        Task<JsonNode> TakeBackAsync(JsonNode p) => CorrectedAsync($"/api/purchases/payments/{Id(p)}/correct");
        async Task<JsonNode> CorrectedAsync(string url) => await DataAsync(await _shop.SendJsonAsync(url, new { saveKey = Guid.NewGuid(), note = "Secret Wholesale never came" }, manager));

        var cash = new List<JsonNode>();
        for (var i = 1; i <= 10; i++) cash.Add(await PayAsync(1500m, "CASH", i * 1500m)); // above ₹10,000 from the seventh on
        await PayAsync(30000m, "CHEQUE", cheque: "2027-06-17");
        await PayAsync(20000m, "CHEQUE", cheque: "2027-06-18"); // the eighth day: not yet
        await TakeBackAsync(await PayAsync(5000m, "UPI"));
        var missing = await NewTagAsync(7.5m);
        await NewTagAsync(1m);
        await CountStockAsync(missing);
        At(10, 22, 30);
        await RunAsync();

        var page = await PageAsync(June(10));
        var told = Lines(page, "SUMMARY_SUPPLIER_CASH", "ATTENTION");
        Assert.Equal(cash.Select(Id), told.Select(l => (long)l["link"]!["id"]!));
        Assert.Equal(4, told.Count(l => l["list"]!.AsArray().Count == 1));
        Assert.Equal((Money(10500m), Money(10000m)), (Part(told[6], "SUMMARY_PART_CASH_ABOVE", "total"), Part(told[6], "SUMMARY_PART_CASH_ABOVE", "limit")));
        Assert.Equal(Money(5000m), Part(Line(page, "SUMMARY_SUPPLIER_CORRECTED"), "SUMMARY_PART_UPI", "amount"));
        var paid = Line(page, "SUMMARY_SUPPLIERS_PAID");
        Assert.Equal((Money(15000m), Money(50000m), Money(5000m)),
            (Part(paid, "SUMMARY_PART_CASH", "amount"), Part(paid, "SUMMARY_PART_CHEQUE", "amount"), Part(paid, "SUMMARY_PART_UPI", "amount")));
        Assert.Equal((1, Money(30000m)), ((int)Line(page, "SUMMARY_CHEQUES_SOON")["params"]!["count"]!, (string)Line(page, "SUMMARY_CHEQUES_SOON")["params"]!["amount"]!));
        Assert.Equal(Money(135000m), (string)Line(page, "SUMMARY_SUPPLIERS_SOON")["params"]!["amount"]!);
        Assert.Equal(Money(200000m), (string)Line(page, "SUMMARY_SUPPLIER_OPENINGS")["params"]!["owed"]!);
        Assert.Single(Lines(page, "SUMMARY_NOT_CLOSED")); // cash went out, so there is something to close
        await using (var conn = Db.OpenClient(Client))
        {
            var stored = await conn.ExecuteScalarAsync<string>("SELECT content::text FROM summary.day_summary WHERE branch_id = @_branch AND business_day = '2027-06-10'", new { _branch });
            Assert.DoesNotContain("Secret", stored);
            Assert.DoesNotContain("SECRET", stored);
        }

        var message = Assert.Single(_sender.Sent).Body.Split('\n');
        Assert.Contains("missing", message[2], StringComparison.OrdinalIgnoreCase); // after the head and the open drawer
        Assert.Equal($"Cash to suppliers: payments 10, {Money(15000m)} (above {Money(10000m)} a day: 4)", message[3]);
        Assert.StartsWith("Payment to a supplier ", message[4]);
        Assert.DoesNotContain(message, l => l.StartsWith("Cash to a supplier", StringComparison.Ordinal));

        // After the summary: late in the next one, and only there. The debt is overdue then.
        At(10, 23);
        var late = await PayAsync(700m, "CASH", 15700m);
        At(13, 22, 30);
        await RunAsync();
        Assert.Equal(Id(late), (long)Assert.Single(Lines(await PageAsync(June(11)), "SUMMARY_SUPPLIER_CASH"))["link"]!["id"]!);
        Assert.Empty(Lines(await PageAsync(June(12)), "SUMMARY_SUPPLIER_CASH"));
        Assert.Equal(Money(134300m), (string)Line(await PageAsync(June(13)), "SUMMARY_SUPPLIERS_OVERDUE")["params"]!["amount"]!);
    }

    [Fact]
    public async Task A_void_after_the_summary_is_late_in_the_next_one()
    {
        var noon = Noon(DateTimeOffset.UtcNow);
        await StartAppAsync(noon);
        // The base class's rate starts a minute before the REAL time: after 12:01 IST that is later than this app's noon.
        await NewRateAsync(_purity, 6000m, 5900m, noon.AddDays(-4));
        await RunAsync();
        var bill = await BillAsync(2m, "CASH");
        await CloseDayAsync(Net(bill));
        await RunAsync();
        await VoidAsync(bill, "Wrong piece");
        _clock.SetUtcNow(noon.AddDays(1).AddHours(11));
        await RunAsync();
        var page = await PageAsync(Today);
        Assert.Equal(Id(bill), (long)Lines(page, "SUMMARY_VOID", "LATE").Single()["link"]!["id"]!);
        Assert.Equal(Money(Net(bill)), Part(Lines(page, "SUMMARY_REFUNDED", "LATE").Single(), "SUMMARY_PART_CASH", "amount"));
        Assert.Empty(Lines(page, "SUMMARY_VOID", "ATTENTION"));
        Assert.Equal(1, (int)Line(await PageAsync(Today.AddDays(-1)), "SUMMARY_SALES")["params"]!["bills"]!); // as it was
    }

    [Fact]
    public async Task A_quiet_day_is_three_lines_and_is_sent_too()
    {
        await SendOnAsync();
        await RunAsync();
        At(10, 22, 29);
        await RunAsync();
        Assert.Equal(("22:30", 0), ((string)(await PageAsync(June(10)))["comesAt"]!, _sender.Sent.Count));
        At(10, 22, 30);
        await RunAsync();
        var body = Assert.Single(_sender.Sent).Body;
        Assert.Equal([$"DB{_suffix}, 10/06/2027, up to 22:30", "No sales.", "Cash: nothing to close."], body.Split('\n'));
        var page = await PageAsync(June(10));
        Assert.Equal(("TIME", "SENT"), ((string)page["writtenBecause"]!, (string)page["message"]!["status"]!));
        Assert.Equal(2, page["lines"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_day_nobody_closed_says_so_and_the_shops_own_time_counts()
    {
        await SendOnAsync("21:15");
        await RunAsync();
        await BillAsync(2m, "CASH");
        At(10, 21, 14);
        await RunAsync();
        Assert.Null((await PageAsync(June(10)))["writtenAt"]);
        At(10, 21, 15);
        await RunAsync();
        var page = await PageAsync(June(10));
        Assert.Equal("SUMMARY_NOT_CLOSED", (string)page["lines"]![0]!["code"]!);
        Assert.Contains("NOT closed", _sender.Sent.Single().Body.Split('\n')[1]);

        // Closed later: the next summary says so, as late.
        await CloseDayAsync(0m, reason: "Counted late");
        At(11, 21, 15);
        await RunAsync();
        Assert.Single(Lines(await PageAsync(June(11)), "SUMMARY_CLOSED_SHORT", "LATE"));
        Assert.Contains("Late (10/06/2027): Cash at closing", _sender.Sent.Last().Body);
    }

    [Fact]
    public async Task Around_midnight_the_indian_day_decides()
    {
        await RunAsync();
        At(10, 23, 0);
        await RunAsync(); // the 10th is written
        At(10, 23, 59);
        var before = await BillAsync(2m, "CASH");
        At(11, 0, 1);
        var after = await BillAsync(3m, "CARD");
        await RunAsync();
        Assert.Null((await PageAsync(June(11)))["writtenAt"]); // 00:01 is not the evening of the 11th
        At(11, 22, 30);
        await RunAsync();
        var page = await PageAsync(June(11));
        Assert.Equal((Money(Net(before)), Money(Net(after))),
            ((string)Lines(page, "SUMMARY_SALES", "LATE").Single()["params"]!["amount"]!, (string)Lines(page, "SUMMARY_SALES", "DAY").Single()["params"]!["amount"]!));
        Assert.Equal("2027-06-10", (string)page["lateTo"]!);
    }

    // ---- when ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_branch_with_100_old_bills_starts_without_them()
    {
        var tags = new List<long>();
        for (var i = 0; i < 100; i++) tags.Add(await NewTagAsync(2m));
        await Parallel.ForEachAsync(tags, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (tag, _) => await BillOfAsync(tag, "CARD"));

        At(11, 9);
        await RunAsync();
        var bill = await BillAsync(3m, "UPI");
        At(11, 22, 30);
        await RunAsync();
        var page = await PageAsync(June(11));
        Assert.Equal(Money(Net(bill)), (string)Line(page, "SUMMARY_SALES")["params"]!["amount"]!);
        Assert.Null(page["lateFrom"]);
        Assert.Null(page["previous"]); // nothing before the start day
        await using var conn = Db.OpenAppClient(Client);
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM summary.day_item x JOIN summary.day_summary d ON d.id = x.summary_id WHERE d.branch_id = @_branch
            """, new { _branch }));
    }

    /// <summary>The post has its date and waits for a lock while the summary is written: the bill commits after it.</summary>
    [Fact]
    public async Task A_bill_of_the_start_day_that_commits_after_its_summary_is_in_the_next_one()
    {
        await RunAsync();
        At(10, 22, 30);
        var tag = await NewTagAsync(2m);
        var draft = await DraftAsync(tag, "CASH", 0m, 0m);
        await using var other = Db.OpenClient(Client);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await other.ExecuteAsync("SELECT 1 FROM inventory.tag WHERE id = @tag FOR UPDATE", new { tag }, tx);
        var posting = PostAsync(draft);
        await WaitForLockAsync(posting);
        await RunAsync();
        await tx.RollbackAsync();
        var bill = await posting;
        Assert.Equal("2027-06-10", (string)bill["invoiceDate"]!);
        Assert.Single(Lines(await PageAsync(June(10)), "SUMMARY_NO_SALES"));

        At(11, 22, 30);
        await RunAsync();
        Assert.Equal(Money(Net(bill)), (string)Lines(await PageAsync(June(11)), "SUMMARY_SALES", "LATE").Single()["params"]!["amount"]!);
    }

    /// <summary>
    /// The search for late documents walks each table's (branch, date) index and the primary key of what was counted. With
    /// sequential scans off, the plan shows whether those indexes CAN answer it: on the test's few rows PostgreSQL would
    /// rightly read the whole table.
    /// </summary>
    [Fact]
    public async Task The_search_for_late_documents_can_use_the_date_indexes()
    {
        await using var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SET LOCAL enable_seqscan = off; SET LOCAL enable_bitmapscan = off", transaction: tx);
        var args = new { cf_branch = _branch, lo = June(1), day = June(10), loAt = Ist(1, 0, 0), endAt = Ist(11, 0, 0), today = June(10) };
        var plan = string.Join('\n', await conn.QueryAsync<string>("EXPLAIN " + SummarySql.Uncounted, args, tx));
        foreach (var index in new[] { "idx_sales_invoice_branch_date", "idx_sales_invoice_voided", "idx_sales_estimate_branch_date", "ux_cash_closing_day", "day_item_pkey" })
            Assert.True(plan.Contains(index), $"{index}\n{plan}");
        Assert.Contains("invoice_date >=", plan);
        var due = string.Join('\n', await conn.QueryAsync<string>("EXPLAIN " + SummarySql.Due, args, tx));
        foreach (var index in new[] { "ux_day_summary_day", "ux_cash_closing_day" }) Assert.True(due.Contains(index), $"{index}\n{due}");
    }

    [Fact]
    public async Task After_days_without_a_server_the_missing_days_are_written_in_order_and_only_yesterday_is_sent()
    {
        await SendOnAsync();
        await RunAsync();
        At(10, 22, 30);
        await RunAsync();
        At(11, 12);
        var bill = await BillAsync(2m, "CASH");
        At(14, 9);
        await RunAsync();
        foreach (var day in new[] { 11, 12, 13 }) Assert.Equal("LATER", (string)(await PageAsync(June(day)))["writtenBecause"]!);
        Assert.Equal(Money(Net(bill)), (string)Line(await PageAsync(June(11)), "SUMMARY_SALES")["params"]!["amount"]!); // its own day, not late
        Assert.Null((await PageAsync(June(12)))["message"]);
        Assert.Equal(2, _sender.Sent.Count);
        var lines = _sender.Sent.Last().Body.Split('\n');
        Assert.Contains("13/06/2027, up to 14/06 09:00", lines[0]);
        Assert.Contains("no message for 12/06/2027", lines[1]);
        Assert.Null((await PageAsync(June(14)))["writtenAt"]);
    }

    [Fact]
    public async Task Two_instances_at_once_write_one_summary_and_send_one_message()
    {
        await SendOnAsync();
        await RunAsync();
        At(10, 22, 30);
        _sender.Delay = TimeSpan.FromMilliseconds(200); // long enough for the other to look for work
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Job().RunClientAsync(Row, _branch, CancellationToken.None)));
        Assert.Single(_sender.Sent);
        await using var conn = Db.OpenAppClient(Client);
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM summary.day_summary WHERE branch_id = @_branch", new { _branch }));
        Assert.Empty(_log.Lines);
    }

    /// <summary>
    /// "Closed twice at once": both presses are answered, there is one closing (D21), and the summary names it once.
    /// </summary>
    [Fact]
    public async Task A_day_closed_twice_at_once_gives_one_summary_with_one_closing()
    {
        await RunAsync();
        var bill = await BillAsync(2m, "CASH");
        var count = (long)(await CountCashAsync(Net(bill)))["count"]!["id"]!;
        await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await _shop.SendJsonAsync("/api/cash/closings", new { closeKey = Guid.NewGuid(), countId = count }, _token);
            await Job().RunClientAsync(Row, _branch, CancellationToken.None);
        }));
        await RunAsync();
        Assert.Single(Lines(await PageAsync(June(10)), "SUMMARY_CLOSED_EVEN"));
    }

    [Fact]
    public async Task An_error_in_one_branch_or_client_does_not_stop_the_others()
    {
        var one = await Db.ProvisionClientAsync($"S1{_suffix[..4]}");
        var two = await Db.ProvisionClientAsync($"S2{_suffix[..4]}");
        Task Run() => Job().RunAsync(CancellationToken.None, one.Code, two.Code);
        async Task<List<(long Branch, DateOnly Day)>> WrittenAsync(TestClient c)
        {
            await using var conn = Db.OpenAppClient(c);
            return (await conn.QueryAsync<(long, DateOnly)>("SELECT branch_id, business_day FROM summary.day_summary ORDER BY 2, 1")).AsList();
        }

        await Run();
        await using (var owner = Db.OpenClient(one))
        {
            await owner.ExecuteAsync($"""
                CREATE FUNCTION summary.test_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'test failure'; END $$;
                CREATE TRIGGER test_fail BEFORE INSERT ON summary.day_summary FOR EACH ROW WHEN (NEW.branch_id = {one.HomeBranchId}) EXECUTE FUNCTION summary.test_fail();
                """);
        }
        At(10, 22, 30);
        await Run();
        Assert.Equal([(one.OtherBranchId, June(10))], await WrittenAsync(one)); // the home branch comes first and fails
        Assert.Equal(2, (await WrittenAsync(two)).Count);
        Assert.Contains("test failure", Assert.Single(_log.Lines));

        // The whole client fails: the next one is still served.
        await using (var owner = Db.OpenClient(one)) await owner.ExecuteAsync("ALTER SCHEMA summary RENAME TO summary_gone");
        try
        {
            At(11, 22, 30);
            await Run();
            Assert.Equal(4, (await WrittenAsync(two)).Count);
        }
        finally
        {
            await using var owner = Db.OpenClient(one);
            await owner.ExecuteAsync("ALTER SCHEMA summary_gone RENAME TO summary; DROP TRIGGER test_fail ON summary.day_summary; DROP FUNCTION summary.test_fail()");
        }
        // Healed: nothing was lost, only later.
        await Run();
        Assert.Equal(4, (await WrittenAsync(one)).Count);
    }

    /// <summary>The real background worker: every 30 seconds, only for this server's own client (D13), with no request at all.</summary>
    [Fact]
    public async Task The_worker_runs_by_itself_every_30_seconds()
    {
        var own = await Db.ProvisionClientAsync($"S3{_suffix[..4]}");
        var clock = new FakeTimeProvider(Ist(10, 10, 0));
        await using var app = new CaratFlowApp(Db.AppControlConnectionString, Db.AppClientTemplate, own.Code, clock);
        await using var working = app.WithWebHostBuilder(b => b.UseSetting("Summary:Worker", "true"));
        _ = working.Server;
        await using var conn = Db.OpenAppClient(own);
        await UntilAsync("SELECT count(*)::int FROM summary.branch_start", 2);
        clock.SetUtcNow(Ist(10, 22, 30));
        await UntilAsync("SELECT count(*)::int FROM summary.day_summary", 2);

        async Task UntilAsync(string sql, int rows)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (await conn.ExecuteScalarAsync<int>(sql) < rows)
            {
                clock.Advance(TimeSpan.FromSeconds(30));
                await Task.Delay(50, timeout.Token);
            }
        }
    }

    // ---- sending ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_failing_sender_is_tried_with_growing_pauses_given_up_after_a_day_and_named_the_next_day()
    {
        await SendOnAsync();
        await RunAsync();
        _sender.Answer = _ => throw new HttpRequestException($"could not reach {Phone}"); // a provider's text may hold the number
        _sender.Found = SendState.NotSent;
        At(10, 22, 30);
        var start = _clock.GetUtcNow();
        while (_clock.GetUtcNow() < start.AddHours(23.9))
        {
            await Job().RunClientAsync(Row, _branch, CancellationToken.None);
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
        var tries = _sender.Tries.Select(t => t - start).ToList();
        Assert.Equal([0, 1, 6, 21, 81, 261], tries.Take(6).Select(t => (int)t.TotalMinutes));
        Assert.All(tries.Zip(tries.Skip(1)).Skip(5), p => Assert.Equal(180, (int)(p.Second - p.First).TotalMinutes));
        Assert.Equal("WAITING", (string)(await PageAsync(June(10)))["message"]!["status"]!);

        At(11, 22, 30);
        _sender.Answer = _ => new(SendState.Sent);
        await RunAsync();
        var message = (await PageAsync(June(10)))["message"]!;
        Assert.Equal(("GIVEN_UP", "SENDER_ERROR"), ((string)message["status"]!, (string)message["error"]!));
        Assert.Contains("10/06/2027 could not be sent", _sender.Sent.Last().Body.Split('\n')[1]);
        Assert.Equal("SUMMARY_PREV_GIVEN_UP", (string)(await PageAsync(June(11)))["lines"]![0]!["code"]!);

        // The number is nowhere but in the settings.
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Phone[3..], StringComparison.Ordinal));
        await using var conn = Db.OpenClient(Client);
        foreach (var table in new[] { "summary.message", "summary.message_event", "summary.day_summary", "audit.row_change" })
            Assert.Equal(0, await conn.ExecuteScalarAsync<int>($"SELECT count(*)::int FROM {table} t WHERE t::text LIKE '%9876501234%'"));
    }

    /// <summary>The API stops after the message left, before the answer was stored. After the restart the sender is asked.</summary>
    [Theory]
    [InlineData(SendState.Sent, "SENT", 1)]
    [InlineData(SendState.Unknown, "UNKNOWN", 1)]
    [InlineData(SendState.NotSent, "SENT", 2)]
    public async Task Stopped_in_the_middle_of_sending_the_message_never_goes_out_twice(SendState found, string status, int calls)
    {
        await SendOnAsync();
        await RunAsync();
        At(10, 22, 30);
        using var stop = new CancellationTokenSource();
        _sender.Answer = _ => { stop.Cancel(); throw new OperationCanceledException(stop.Token); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Job().RunClientAsync(Row, _branch, stop.Token));
        Assert.Equal("SENDING", (string)(await PageAsync(June(10)))["message"]!["status"]!);

        _sender.Answer = _ => new(SendState.Sent);
        _sender.Found = found;
        _clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(); // still claimed
        Assert.Single(_sender.Tries);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await RunAsync();
        _clock.Advance(TimeSpan.FromMinutes(2));
        await RunAsync();
        Assert.Equal((status, calls), ((string)(await PageAsync(June(10)))["message"]!["status"]!, _sender.Tries.Count));
        Assert.Single(_sender.Keys); // the same key both times
    }

    [Fact]
    public async Task Without_the_owners_yes_there_is_no_message_and_switching_off_stops_a_waiting_one()
    {
        await RunAsync();
        At(10, 22, 30);
        await RunAsync();
        Assert.Null((await PageAsync(June(10)))["message"]);

        await SendOnAsync();
        _sender.Answer = _ => new(SendState.NotSent, "BUSY");
        At(11, 22, 30);
        await RunAsync();
        await using (var conn = Db.OpenAppClient(Client)) await AsOwnerAsync(conn, "UPDATE summary.setting SET send_on = FALSE WHERE branch_id = @_branch");
        _clock.Advance(TimeSpan.FromHours(2));
        await RunAsync();
        Assert.Single(_sender.Tries);
    }

    [Fact]
    public async Task The_folder_sender_writes_one_file_without_the_phone_and_refuses_production()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cf-summary-{_suffix}");
        try
        {
            var sender = new SummaryOptions { Sender = "folder", Folder = folder }.CreateSender(new Env("Testing"));
            var message = new OutgoingSummary(Guid.NewGuid(), Phone, "Hello");
            Assert.Equal(SendState.NotSent, await sender.FindAsync(message.Key, default));
            for (var i = 0; i < 2; i++) Assert.Equal(SendState.Sent, (await sender.SendAsync(message, default)).State);
            Assert.Equal(SendState.Sent, await sender.FindAsync(message.Key, default));
            var file = Assert.Single(Directory.GetFiles(folder));
            Assert.Equal("Hello", await File.ReadAllTextAsync(file));
            Assert.DoesNotContain(Phone[3..], file + message); // all ten digits: five of them can be in a random key
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }

        foreach (var name in new[] { "Production", "Staging" })
            Assert.Contains("Development and tests only",
                Assert.Throws<InvalidOperationException>(() => new SummaryOptions { Sender = "folder", Folder = folder }.CreateSender(new Env(name))).Message);
        Assert.Throws<InvalidOperationException>(() => new SummaryOptions { Sender = "whatsapp" }.CreateSender(new Env("Production")));
        Assert.False(new SummaryOptions().CreateSender(new Env("Production")).CanSend); // the default
    }

    // ---- rights, settings, guards ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_owner_and_admin_read_and_only_the_owner_sees_and_changes_settings()
    {
        foreach (var role in new[] { RoleLogins.Owner, RoleLogins.Admin, RoleLogins.Manager, RoleLogins.Cashier, RoleLogins.Auditor, RoleLogins.Staff })
        {
            var token = await SignInAsync(role, _branch);
            var read = role is RoleLogins.Owner or RoleLogins.Admin ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            var set = role is RoleLogins.Owner ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            Assert.Equal(read, (await _shop.SendJsonAsync("/api/summary/day", null, token, HttpMethod.Get)).StatusCode);
            Assert.Equal(set, (await _shop.SendJsonAsync("/api/summary/settings", null, token, HttpMethod.Get)).StatusCode);
            Assert.Equal(set, (await SaveAsync(token, new { sendAt = "22:00", discountLimit = 500m, rowVersion = 0 })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await _shop.GetAsync("/api/summary/day")).StatusCode);
    }

    [Fact]
    public async Task Another_branch_sees_neither_the_summary_nor_the_settings()
    {
        await RunAsync();
        await BillAsync(2m, "CASH");
        At(10, 22, 30);
        await RunAsync();
        await DataAsync(await SaveAsync(await OwnerAsync(), new { sendAt = "20:00", discountLimit = 1m, phone = Phone, phoneAgain = Phone, rowVersion = 0 }));

        var other = await SignInAsync(RoleLogins.Owner, await NewBranchAsync($"DX{_suffix}", "24", NewPrefix()));
        var page = await DataAsync(await _shop.SendJsonAsync("/api/summary/day?day=2027-06-10", null, other, HttpMethod.Get));
        Assert.Equal((null, 0), ((string?)page["writtenAt"], page["lines"]!.AsArray().Count));
        var settings = await DataAsync(await _shop.SendJsonAsync("/api/summary/settings", null, other, HttpMethod.Get));
        Assert.Equal(("22:30", 2000m, null, 0), ((string)settings["sendAt"]!, (decimal)settings["discountLimit"]!, (string?)settings["phone"], (int)settings["rowVersion"]!));
    }

    [Fact]
    public async Task Settings_are_checked_and_the_phone_is_typed_twice_when_it_changes()
    {
        var token = await OwnerAsync();
        // This server has no sender: everything can be saved except switching on.
        await RefusedAsync(await SaveAsync(token, new { sendAt = "22:30", discountLimit = 1m, sendOn = true, phone = Phone, phoneAgain = Phone }),
            HttpStatusCode.UnprocessableEntity, MessageCodes.SummaryCannotSend, "sendOn");

        await using var sending = _app.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ISummarySender>(_sender)));
        using var http = sending.CreateClient();
        Task<HttpResponseMessage> Save(object body) => http.SendJsonAsync("/api/summary/settings", body, token);
        foreach (var bad in new[] { "11:59", "23:56", "9pm" })
            await RefusedAsync(await Save(new { sendAt = bad, discountLimit = 1m }), HttpStatusCode.UnprocessableEntity, MessageCodes.SummaryTimeInvalid, "sendAt");
        foreach (var bad in new[] { "12345", "05912345678", "+447911123456", "987650123x" })
            await RefusedAsync(await Save(new { sendAt = "22:30", discountLimit = 1m, phone = bad, phoneAgain = bad }), HttpStatusCode.UnprocessableEntity, MessageCodes.SummaryPhoneInvalid, "phone");
        await RefusedAsync(await Save(new { sendAt = "22:30", discountLimit = 1m, sendOn = true }), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired, "phone");
        await RefusedAsync(await Save(new { sendAt = "22:30", discountLimit = 1m, phone = Phone, phoneAgain = "9876501235" }), HttpStatusCode.UnprocessableEntity, MessageCodes.SummaryPhoneMismatch, "phoneAgain");
        await RefusedAsync(await Save(new { sendAt = "22:30", discountLimit = 1.555m }), HttpStatusCode.UnprocessableEntity, MessageCodes.TooManyDecimals, "discountLimit");

        var saved = await DataAsync(await Save(new { sendAt = "21:45", discountLimit = 750.5m, sendOn = true, phone = "098765 01234", phoneAgain = "+91 98765-01234" }));
        Assert.Equal(("21:45", 750.5m, true, Phone, 1), ((string)saved["sendAt"]!, (decimal)saved["discountLimit"]!, (bool)saved["sendOn"]!, (string)saved["phone"]!, (int)saved["rowVersion"]!));
        // The number stays: not typed again. An old row version is refused.
        saved = await DataAsync(await Save(new { sendAt = "21:50", discountLimit = 750.5m, sendOn = true, phone = Phone, rowVersion = 1 }));
        Assert.Equal(2, (int)saved["rowVersion"]!);
        await RefusedAsync(await Save(new { sendAt = "21:50", discountLimit = 1m, rowVersion = 1 }), HttpStatusCode.Conflict, MessageCodes.ConcurrencyConflict, null);

        await using var conn = Db.OpenClient(Client);
        var history = string.Join('\n', await conn.QueryAsync<string>("SELECT t::text FROM audit.row_change t WHERE table_name = 'summary.setting' AND row_key = @k", new { k = _branch.ToString() }));
        Assert.Contains("owner_phone", history);
        Assert.DoesNotContain("9876501234", history);
    }

    [Fact]
    public async Task The_database_refuses_changes_gaps_and_other_roles()
    {
        await SendOnAsync();
        await RunAsync();
        At(10, 22, 30);
        await BillAsync(2m, "CASH");
        await RunAsync(); // one summary, one sent message
        foreach (var table in new[] { "branch_start", "day_summary", "message_event", "day_item" })
        {
            var key = table switch { "message_event" => "message_id IN (SELECT id FROM summary.message WHERE branch_id = @_branch)", "day_item" => "summary_id IN (SELECT id FROM summary.day_summary WHERE branch_id = @_branch)", _ => "branch_id = @_branch" };
            var column = table switch { "day_item" => "late = NOT late", "message_event" => "error = 'X'", _ => "created_at = NOW()" };
            await DbRefusesAsync("42501", $"UPDATE summary.{table} SET {column} WHERE {key}"); // no right at all
            await DbRefusesAsync("42501", $"DELETE FROM summary.{table} WHERE {key}");
            await DbRefusesAsync("CFD01", $"UPDATE summary.{table} SET {column} WHERE {key}", owner: true);
            await DbRefusesAsync("CFD01", $"DELETE FROM summary.{table} WHERE {key}", owner: true);
            await DbRefusesAsync("CFD01", $"TRUNCATE summary.{table} CASCADE", owner: true);
        }
        await DbRefusesAsync("CFD04", "UPDATE summary.message SET status = 'WAITING', ended_at = NULL WHERE branch_id = @_branch"); // sent is final
        await DbRefusesAsync("CFD04", "UPDATE summary.message SET body = 'Other' WHERE branch_id = @_branch");
        await DbRefusesAsync("42501", "DELETE FROM summary.message WHERE branch_id = @_branch");
        await DbRefusesAsync("CFD04", "DELETE FROM summary.message WHERE branch_id = @_branch", owner: true);

        const string insert = "INSERT INTO summary.day_summary (branch_id, business_day, written_because, written_at, content_version, content) VALUES (@_branch, '{0}', 'TIME', NOW(), 1, '{{}}')";
        await DbRefusesAsync("CFD02", string.Format(insert, "2027-06-12")); // the 11th is missing
        await DbRefusesAsync("CFD02", string.Format(insert, "2027-06-09"));
        await DbRefusesAsync("23505", string.Format(insert, "2027-06-10"));
        await DbRefusesAsync("CFD03", "INSERT INTO summary.day_item (kind, ref_id, summary_id, late) SELECT 'BILL', -id, id, FALSE FROM summary.day_summary WHERE branch_id = @_branch");

        await DbRefusesAsync("CFD05", "UPDATE summary.setting SET discount_limit = 1 WHERE branch_id = @_branch"); // the cashier acts
        await DbRefusesAsync("CFD06", "UPDATE summary.setting SET owner_phone = NULL WHERE branch_id = @_branch", actor: OwnerId);
        await DbRefusesAsync("CFD06", "UPDATE summary.setting SET owner_phone = '12345' WHERE branch_id = @_branch", actor: OwnerId);
    }

    [Fact]
    public async Task Nobody_can_sign_in_as_the_system_actor_or_change_it()
    {
        await RunAsync();
        At(10, 22, 30);
        await RunAsync();
        await using var conn = Db.OpenAppClient(Client);
        Assert.Equal(SummaryJob.Actor, await conn.ExecuteScalarAsync<string>("SELECT created_by FROM summary.day_summary WHERE branch_id = @_branch", new { _branch }));

        foreach (var password in new[] { "", "x", Client.Password })
            Assert.NotEqual(HttpStatusCode.OK, (await _http.PostLoginAsync(Client.Code, SummaryJob.Actor, password, _branch)).StatusCode);
        var owner = await OwnerAsync();
        var reset = await _shop.SendJsonAsync($"/api/users/{Uri.EscapeDataString(SummaryJob.Actor)}/reset-password", new { }, owner);
        await RefusedAsync(reset, HttpStatusCode.Conflict, MessageCodes.UserSystemFixed, null);
        await using (var control = Db.OpenControl())
        {
            Assert.Equal(0, await control.ExecuteScalarAsync<int>("SELECT count(*)::int FROM control.client_login WHERE user_id = @a", new { a = SummaryJob.Actor }));

            // Even with a login row made by hand (and its password known), sign-in is refused: the user is not active.
            await control.ExecuteAsync("INSERT INTO control.client_login (client_id, login_name, user_id, password_hash) VALUES (@Id, 'system-test', @a, @h)",
                new { Client.Id, a = SummaryJob.Actor, h = Core.Auth.LoginService.HashPassword(Client.Password) });
            try { Assert.NotEqual(HttpStatusCode.OK, (await _http.PostLoginAsync(Client.Code, "system-test", Client.Password, _branch)).StatusCode); }
            finally { await control.ExecuteAsync("DELETE FROM control.client_login WHERE login_name = 'system-test'"); }
        }

        foreach (var change in new[] { "SET is_active = TRUE", "SET role = 'OWNER'", "SET full_name = 'Me'" })
            await DbRefusesAsync("CFD07", $"UPDATE core.users {change} WHERE id = '{SummaryJob.Actor}'", owner: true);
        await DbRefusesAsync("CFD07", $"UPDATE core.users SET role = 'SYSTEM' WHERE id = '{Client.UserId}'");
        var list = await (await _shop.SendJsonAsync("/api/users/list", new { page = new { index = 0, size = 200 } }, owner)).Content.ReadAsStringAsync();
        Assert.Contains(Client.UserId, list);
        Assert.DoesNotContain(SummaryJob.Actor, list);
    }

    /// <summary>The longest message still fits, whole lines only, and says how many are left out.</summary>
    [Fact]
    public async Task A_bad_day_is_cut_to_whole_lines_and_counts_the_rest()
    {
        var name = new string('N', 150);
        SummaryBlock Block() => new(June(9), June(9), 5, 12345678.9m, [new("GOLD", 1234.5m, 0), new("SILVER", 2m, 0)],
            PaymentModes().Select(m => new Sales.Invoices.ModeTotal(m, 9999999.99m)).ToList(), PaymentModes().Select(m => new Sales.Invoices.ModeTotal(m, 9999999.99m)).ToList(),
            Enumerable.Range(1, 12).Select(i => new SummaryVoid(i, $"MAIN/2728/{i:D6}", June(9), 1000m, name)).ToList(),
            [], [new("GOLD", 3m, 100m)], [], 3, 2, []);
        var text = await _app.Services.GetRequiredService<SummaryMessageText>().WriteAsync(name, June(10), Ist(10, 22, 30),
            new SummaryContent(2000m, new(June(9), "GIVEN_UP"), new(true, null), Block(), Block()), default);
        Assert.InRange(text.Length, 500, SummaryMessageText.MaxLength);
        Assert.Contains("₹1,23,45,678.90", text);
        Assert.Contains("could not be sent", text.Split('\n')[1]);
        Assert.Matches("^More on the summary page: [0-9]+$", text.Split('\n').Last());
        Assert.DoesNotContain("{{", text);

        static IEnumerable<string> PaymentModes() => Sales.Billing.PaymentModes.All;
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>June 2027, Indian time.</summary>
    private static DateTimeOffset Ist(int day, int hour, int minute) => new DateTimeOffset(2027, 6, day, hour, minute, 0, TimeSpan.FromMinutes(330)).ToUniversalTime();
    private static DateOnly June(int day) => new(2027, 6, day);
    private void At(int day, int hour, int minute = 0) => _clock.SetUtcNow(Ist(day, hour, minute));
    /// <summary>12:00 IST of the Indian day <paramref name="t"/> falls on.</summary>
    private static DateTimeOffset Noon(DateTimeOffset t)
    {
        var ist = t.ToOffset(TimeSpan.FromMinutes(330));
        return new DateTimeOffset(ist.Year, ist.Month, ist.Day, 12, 0, 0, ist.Offset).ToUniversalTime();
    }
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().ToOffset(TimeSpan.FromMinutes(330)).DateTime);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");
    private string OwnerId => "owner";
    private ClientDbRow Row => new(Client.Id, Client.Code, Client.DbName);
    private async Task<string> ManagerAsync() => _manager ??= await SignInAsync(RoleLogins.Manager, _branch);
    private async Task<string> OwnerAsync() => _owner ??= await SignInAsync(RoleLogins.Owner, _branch);

    private static string Money(decimal v) => (v < 0 ? "-\u2060₹" : "₹") + Math.Abs(v).ToString("N2", new System.Globalization.NumberFormatInfo { NumberGroupSizes = [3, 2] });
    private static decimal Net(JsonNode bill) => (decimal)bill["totals"]!["netPayable"]!;
    private static long Id(JsonNode bill) => (long)bill["id"]!;

    private static List<JsonNode> Lines(JsonNode page, string code, string? section = null) =>
        page["lines"]!.AsArray().Where(l => (string)l!["code"]! == code && (section is null || (string)l["section"]! == section)).Select(l => l!).ToList();
    /// <summary>The day's own line (not a late one).</summary>
    private static JsonNode Line(JsonNode page, string code) => Assert.Single(Lines(page, code), l => (string)l["section"]! != "LATE");
    private static string Part(JsonNode line, string code, string param) =>
        (string)Assert.Single(line["list"]!.AsArray(), p => (string)p!["code"]! == code)!["params"]![param]!;

    /// <summary>A new API instance's job: the API's own connections (caratflow_app) and clock, with the test's sender.</summary>
    private SummaryJob Job()
    {
        var s = _app.Services;
        return new SummaryJob(s.GetRequiredService<ControlDb>(), s.GetRequiredService<IDbConnectionFactory>(),
            new SummaryOutbox(_sender, _clock, _log.For<SummaryOutbox>()), s.GetRequiredService<SummaryMessageText>(),
            s.GetRequiredService<IOptions<ClientModeOptions>>(), _clock, _log.For<SummaryJob>());
    }

    private async Task RunAsync()
    {
        await Job().RunClientAsync(Row, _branch, CancellationToken.None);
        Assert.Empty(_log.Lines);
    }

    private async Task<JsonNode> PageAsync(DateOnly day) =>
        await DataAsync(await _shop.SendJsonAsync($"/api/summary/day?day={Iso(day)}", null, await OwnerAsync(), HttpMethod.Get));

    private Task<HttpResponseMessage> SaveAsync(string token, object body) => _shop.SendJsonAsync("/api/summary/settings", body, token);

    private async Task SendOnAsync(string at = "22:30")
    {
        await using var conn = Db.OpenAppClient(Client);
        await AsOwnerAsync(conn, $"INSERT INTO summary.setting (branch_id, send_at, discount_limit, send_on, owner_phone) VALUES (@_branch, '{at}', 2000, TRUE, '{Phone}')");
    }

    private async Task AsOwnerAsync(NpgsqlConnection conn, string sql)
    {
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @OwnerId, true)", new { OwnerId }, tx);
        await conn.ExecuteAsync(sql, new { _branch }, tx);
        await tx.CommitAsync();
    }

    private async Task<JsonNode> BillAsync(decimal gross, string mode, decimal discount = 0m, decimal oldGold = 0m) =>
        await PostAsync(await DraftAsync(await NewTagAsync(gross, making: 3000m), mode, discount, oldGold));

    private async Task<JsonNode> BillOfAsync(long tag, string mode) => await PostAsync(await DraftAsync(tag, mode, 0m, 0m));

    private async Task<JsonNode> DraftAsync(long tag, string mode, decimal discount, decimal oldGold)
    {
        var body = JsonSerializer.SerializeToNode(new
        {
            custName = Customer, custPhone = CustomerPhone, custAddress = "5 Secret Road",
            lines = new[] { new { tagId = tag, tagRowVersion = 1, discountAmount = discount } },
            oldGold = oldGold == 0 ? [] : new[] { new { description = "Old ring", metalType = "GOLD", grossWt = oldGold, touchPercent = 91.6m } },
        }, JsonSerializerOptions.Web)!;
        var net = Net((await OkAsync("calculate", body, _shop))["bill"]!);
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode, amount = net, reference = mode == "CASH" ? null : "R1" } }, JsonSerializerOptions.Web);
        return (await OkAsync("save", body, _shop))["bill"]!;
    }

    private async Task<JsonNode> PostAsync(JsonNode draft) =>
        (await OkAsync($"{Id(draft)}/post", new { rowVersion = (int)draft["rowVersion"]! }, _shop))["bill"]!;

    private Task<JsonNode> VoidAsync(JsonNode bill, string reason) => OkAsync($"{Id(bill)}/void", new
    {
        rowVersion = (int)bill["rowVersion"]!, reason, oldGoldReturned = false,
        refunds = new[] { new { mode = "CASH", amount = (decimal)bill["totals"]!["paidTotal"]! } },
    }, _shop);

    private async Task EstimateAsync(long tag)
    {
        var body = JsonSerializer.SerializeToNode(new { custName = Customer, lines = new[] { new { tagId = tag, tagRowVersion = 1 } } }, JsonSerializerOptions.Web)!;
        body["shown"] = (await OkAsync("calculate", body, _shop))["bill"]!["totals"]!.DeepClone();
        body["saveKey"] = Guid.NewGuid().ToString();
        await DataAsync(await _shop.SendJsonAsync("/api/sales/estimates/save", body, _token));
    }

    /// <summary>A whole-branch count in which everything in stock was scanned except <paramref name="missing"/>.</summary>
    private async Task<long> CountStockAsync(long missing)
    {
        const string counts = "/api/stock/counts";
        var id = (long)(await DataAsync(await _shop.SendJsonAsync($"{counts}/start", new { }, await ManagerAsync())))["head"]!["id"]!;
        await using var conn = Db.OpenAppClient(Client);
        foreach (var code in await conn.QueryAsync<string>("SELECT tag_no FROM inventory.tag WHERE branch_id = @_branch AND status = 'IN_STOCK' AND id <> @missing", new { _branch, missing }))
            await DataAsync(await _shop.SendJsonAsync($"{counts}/{id}/scans", new { scanKey = Guid.NewGuid(), code, typed = false, waitedMs = 0 }, _token));
        await DataAsync(await _shop.SendJsonAsync($"{counts}/{id}/close", new { }, await ManagerAsync()));
        return id;
    }

    private async Task<JsonNode> CountCashAsync(decimal counted)
    {
        counted = Math.Max(counted, 0m);
        var fives = (int)Math.Floor(counted / 500m);
        return await DataAsync(await _shop.SendJsonAsync("/api/cash/counts", new
        {
            countKey = Guid.NewGuid(), day = Today, notes500 = fives, notes200 = 0, notes100 = 0, notes50 = 0, notes20 = 0, notes10 = 0, coins = counted - fives * 500m,
        }, _token));
    }

    private async Task CloseDayAsync(decimal counted, string? reason = null)
    {
        var count = (long)(await CountCashAsync(counted))["count"]!["id"]!;
        await DataAsync(await _shop.SendJsonAsync("/api/cash/closings", new { closeKey = Guid.NewGuid(), countId = count, reason }, _token));
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code, string? field)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal((code, field), (message.Code, message.Field));
        Assert.NotEqual(code, message.Text); // it has a seeded text
    }

    /// <summary>As the app login (or the owner login), with the cashier acting unless told otherwise; never committed.</summary>
    private async Task DbRefusesAsync(string state, string sql, bool owner = false, string? actor = null)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = actor ?? Client.UserId }, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { _branch }, tx));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }

    private async Task WaitForLockAsync(Task running)
    {
        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await monitor.ExecuteScalarAsync<int>("SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < 1)
        {
            Assert.False(running.IsCompleted, "It finished without waiting.");
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>A sender the test controls. Thread-safe: several jobs share it.</summary>
    private sealed class FakeSender : ISummarySender
    {
        private readonly Lock _gate = new();
        public List<OutgoingSummary> Sent { get; } = [];
        public List<DateTimeOffset> Tries { get; } = [];
        public HashSet<Guid> Keys { get; } = [];
        public Func<OutgoingSummary, SendResult> Answer { get; set; } = _ => new(SendState.Sent);
        public SendState Found { get; set; } = SendState.Unknown;
        public TimeSpan Delay { get; set; }
        public TimeProvider? Clock { get; set; }
        public bool CanSend => true;

        public async Task<SendResult> SendAsync(OutgoingSummary message, CancellationToken ct)
        {
            lock (_gate) { Tries.Add((Clock ?? TimeProvider.System).GetUtcNow()); Keys.Add(message.Key); }
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            var result = Answer(message);
            Assert.Equal(Phone, message.Phone);
            if (result.State == SendState.Sent) lock (_gate) Sent.Add(message);
            return result;
        }

        public Task<SendState> FindAsync(Guid key, CancellationToken ct) => Task.FromResult(Found);
    }

    private sealed class ListLogger
    {
        public List<string> Lines { get; } = [];
        public ILogger<T> For<T>() => new Typed<T>(Lines);

        private sealed class Typed<T>(List<string> lines) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format)
            {
                lock (lines) lines.Add($"{format(state, e)} {e}");
            }
        }
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
