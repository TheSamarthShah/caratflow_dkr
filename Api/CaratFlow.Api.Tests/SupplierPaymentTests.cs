using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Payments to suppliers (D27 step 2, migration 134) through the endpoints, with the API running as <c>caratflow_app</c> (D17). The
/// figures are those of the plan's tables. Every test has its own branch and supplier, and its own clock in June 2027.
/// Other parts: <c>.Rules</c> (cash, cheques, rights, the database), <c>.Moments</c> (two at once), <c>.Cash</c> (day close),
/// <c>.Due</c> (lists), <c>.Summary</c>.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class SupplierPaymentTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private const string Url = "/api/purchases";
    private FakeTimeProvider _clock = null!;
    private CaratFlowApp _app = null!;
    private HttpClient _shop = null!;
    private string _manager = "", _owner = "";
    private long _supplier;
    private int _billCount;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _clock = new FakeTimeProvider(Ist(10, 10));
        _app = Db.CreateClockedApp(_clock);
        _shop = _app.CreateClient();
        _manager = await SignInAsync(RoleLogins.Manager, _branch);
        _owner = await SignInAsync(RoleLogins.Owner, _branch);
        _supplier = await NewSupplierAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        // The rule for every test: the account is bills - cancels - payments + payments taken back + openings, to the paisa.
        await using (var conn = Db.OpenClient(Client))
        {
            var wrong = await conn.ExecuteScalarAsync<decimal>("""
                SELECT (SELECT COALESCE(sum(amount), 0) FROM purchase.account_entry) - (SELECT COALESCE(sum(total_amount), 0) FROM purchase.bill)
                     + (SELECT COALESCE(sum(b.total_amount), 0) FROM purchase.bill_cancel c JOIN purchase.bill b ON b.id = c.bill_id)
                     + (SELECT COALESCE(sum(CASE WHEN corrects_id IS NULL THEN amount ELSE -amount END), 0) FROM purchase.payment)
                     - (SELECT COALESCE(sum(amount), 0) FROM purchase.opening)
                """);
            Assert.Equal(0m, wrong);
        }
        _shop.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>June 2027, Indian time.</summary>
    private static DateTimeOffset Ist(int day, int hour, int minute = 0) => new DateTimeOffset(2027, 6, day, hour, minute, 0, TimeSpan.FromMinutes(330)).ToUniversalTime();
    private static DateOnly June(int day) => new(2027, 6, day);
    private void At(int day, int hour, int minute = 0) => _clock.SetUtcNow(Ist(day, hour, minute));

    // ---- which bills are paid --------------------------------------------------------------------------------------------

    /// <summary>A 1,00,000 to pay by the 20th, B 60,000 by the 30th, C 40,000 without a day.</summary>
    private async Task<(long A, long B, long C)> ThreeBillsAsync()
    {
        // B is entered first: the day to pay by decides, not the order.
        var b = await BillAsync(60000m, June(30));
        var c = await BillAsync(40000m, null);
        var a = await BillAsync(100000m, June(20));
        return (a, b, c);
    }

    [Fact]
    public async Task Part_payment_and_one_payment_for_three_bills()
    {
        var (a, b, c) = await ThreeBillsAsync();
        var part = await PayAsync(30000m, bills: [(a, 30000m, 100000m)]);
        Assert.Matches($"^{_prefix}/V2728/000001$", (string)part["paymentNo"]!);
        Assert.Equal((170000m, "Draft Wholesale", "BANK"), (Dec(part, "balanceAfter"), (string)part["supplierName"]!, (string)part["mode"]!));
        await DuesAsync(170000m, (a, 70000m), (b, 60000m), (c, 40000m));

        var all = await PayAsync(170000m, bills: [(a, 70000m, 70000m), (b, 60000m, 60000m), (c, 40000m, 40000m)]);
        Assert.Equal((3, 0m), (all["parts"]!.AsArray().Count, Dec(all, "balanceAfter")));
        await DuesAsync(0m);
    }

    [Fact]
    public async Task On_account_pays_the_earliest_day_first_and_bills_without_a_day_last()
    {
        var (a, b, c) = await ThreeBillsAsync();
        await PayAsync(50000m);
        await DuesAsync(150000m, (a, 50000m), (b, 60000m), (c, 40000m));
        await PayAsync(120000m);
        await DuesAsync(30000m, (c, 30000m));
        // A named bill is paid whatever its day.
        var late = await BillAsync(10000m, June(12));
        await PayAsync(5000m, bills: [(c, 5000m, 30000m)]);
        await DuesAsync(35000m, (late, 10000m), (c, 25000m));
    }

    [Fact]
    public async Task An_advance_is_asked_for_used_by_the_next_bill_and_comes_back_with_a_correction()
    {
        var c = await BillAsync(40000m, null);
        var question = Assert.Single(await RefusedAsync(await SendPayAsync(50000m), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierMoreThanOwed));
        Assert.Equal("advance", question.Field);
        Assert.Contains("10,000.00", question.Text);
        await RefusedAsync(await SendPayAsync(50000m, advance: 9999m), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierMoreThanOwed); // yes to another sum
        var paid = await PayAsync(50000m, advance: 10000m);
        await DuesAsync(-10000m);
        var d = await BillAsync(25000m, June(25));
        await DuesAsync(15000m, (d, 15000m));
        var back = await CorrectAsync(paid, "Paid the wrong supplier");
        Assert.Equal(((string)paid["paymentNo"]!, 65000m, 50000m, "BANK"), ((string)back["correctsNo"]!, Dec(back, "balanceAfter"), Dec(back, "amount"), (string)back["mode"]!));
        await DuesAsync(65000m, (d, 25000m), (c, 40000m));
    }

    [Fact]
    public async Task A_correction_opens_both_bills_again()
    {
        var (a, b, c) = await ThreeBillsAsync();
        var paid = await PayAsync(160000m, bills: [(a, 100000m, 100000m), (b, 60000m, 60000m)]);
        await DuesAsync(40000m, (c, 40000m));
        await CorrectAsync(paid, "Cheque book mixed up");
        await DuesAsync(200000m, (a, 100000m), (b, 60000m), (c, 40000m));
        await RefusedAsync(await SendCorrectAsync(paid, "Again"), HttpStatusCode.Conflict, MessageCodes.SupplierAlreadyCorrected);
        var back = (await AccountAsync())["lines"]!.AsArray().Last()!;
        await RefusedAsync(await _shop.SendJsonAsync($"{Url}/payments/{(long)back["paymentId"]!}/correct", new { saveKey = Guid.NewGuid(), note = "x" }, _manager),
            HttpStatusCode.Conflict, MessageCodes.SupplierPaymentInvalid); // a correction is never corrected
    }

    [Fact]
    public async Task A_paid_bill_that_is_cancelled_leaves_an_advance_that_pays_the_next_debt()
    {
        var e = await BillAsync(80000m, June(20));
        var paid = await PayAsync(80000m, bills: [(e, 80000m, 80000m)]);
        await DataAsync(await CancelAsync(e));
        await DuesAsync(-80000m);
        var f = await BillAsync(50000m, null);
        await DuesAsync(-30000m);
        await CorrectAsync(paid, "The bank sent it back");
        await DuesAsync(50000m, (f, 50000m));
    }

    [Fact]
    public async Task With_another_bill_open_the_money_of_a_cancelled_one_pays_it()
    {
        var f = await BillAsync(50000m, null);
        var e = await BillAsync(80000m, June(20));
        await PayAsync(80000m, bills: [(e, 80000m, 80000m)]);
        await DuesAsync(50000m, (f, 50000m));
        await DataAsync(await CancelAsync(e));
        await DuesAsync(-30000m);
    }

    // ---- opening balances ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_opening_balance_is_a_debt_like_a_bill_once_and_can_be_taken_back()
    {
        var bill = await BillAsync(20000m, June(30));
        var key = Guid.NewGuid();
        var account = await DataAsync(await OpeningAsync(75000m, key: key, payBy: "2027-06-15"));
        Assert.Equal((95000m, true), (Dec(account, "balance"), (bool)account["hasOpening"]!));
        Assert.Equal(95000m, Dec(await DataAsync(await OpeningAsync(75000m, key: key, payBy: "2027-06-15")), "balance")); // a lost answer
        await RefusedAsync(await OpeningAsync(1m), HttpStatusCode.Conflict, MessageCodes.SupplierOpeningExists);
        var opening = (await AccountAsync())["open"]!.AsArray()[0]!;
        Assert.Equal(("OPENING", 75000m, "2027-06-15"), ((string)opening["kind"]!, Dec(opening, "due"), (string)opening["payBy"]!));
        var paid = await PayAsync(75000m, entries: [((long)opening["entryId"]!, 75000m, 75000m)]);
        Assert.Null(paid["parts"]![0]!["docNo"]);
        await DuesAsync(20000m, (bill, 20000m));

        // Taken back although it is paid: the money pays the bill, and the rest is an advance. Then a right one can be entered.
        await RefusedAsync(await TakeOpeningBackAsync(" "), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired);
        var takeBack = Guid.NewGuid();
        for (var i = 0; i < 2; i++) Assert.Equal(-55000m, Dec(await DataAsync(await TakeOpeningBackAsync("Was on a bill too", takeBack)), "balance"));
        await RefusedAsync(await TakeOpeningBackAsync("Again"), HttpStatusCode.Conflict, MessageCodes.SupplierAlreadyCorrected);
        Assert.Equal(-65000m, Dec(await DataAsync(await OpeningAsync(10000m, weOwe: false)), "balance"));
    }

    [Fact]
    public async Task What_makes_no_sense_in_an_opening_balance_is_refused_at_its_field()
    {
        async Task FailsAsync(string code, string field, Task<HttpResponseMessage> send) =>
            Assert.Equal(field, Assert.Single(await RefusedAsync(await send, HttpStatusCode.UnprocessableEntity, code)).Field);
        await FailsAsync(MessageCodes.PurchaseDateFuture, "stoodOn", OpeningAsync(1m, stoodOn: "2027-06-11"));
        await FailsAsync(MessageCodes.DateRangeInvalid, "payBy", OpeningAsync(1m, payBy: "2027-05-30"));
        await FailsAsync(MessageCodes.ValidationError, "payBy", OpeningAsync(1m, weOwe: false, payBy: "2027-06-30"));
        await FailsAsync(MessageCodes.TooManyDecimals, "amount", OpeningAsync(1.001m));
        await FailsAsync(MessageCodes.ValueMustBePositive, "amount", OpeningAsync(0m));
        await DuesAsync(0m);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static decimal Dec(JsonNode node, string field) => (decimal)node[field]!;

    private async Task<long> NewSupplierAsync(string name = "Draft Wholesale", bool customer = false, long? branch = null)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, phone, is_supplier, is_customer, branch_id) VALUES (@Code, @name, '9876500000', TRUE, @customer, @branch) RETURNING id
            """, new { Code = $"SP{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}", name, customer, branch });
    }

    private Task<HttpResponseMessage> SendBillAsync(decimal total, DateOnly? payBy, long? supplier = null, string? token = null) => _shop.SendJsonAsync(Url, new
    {
        saveKey = Guid.NewGuid(),
        header = new { supplierId = supplier ?? _supplier, supplierBillNo = $"B-{Interlocked.Increment(ref _billCount)}", supplierBillDate = "2027-06-01", payBy = payBy?.ToString("yyyy-MM-dd") },
        lines = new { add = new[] { new { categoryId = _category, purityId = _purity, pieces = 2, grossWt = 10m, amount = total } } },
        totals = new { totalAmount = total },
    }, token ?? _manager);

    private async Task<long> BillAsync(decimal total, DateOnly? payBy, long? supplier = null, string? token = null) =>
        (long)(await DataAsync(await SendBillAsync(total, payBy, supplier, token)))["detail"]!["bill"]!["id"]!;

    private Task<HttpResponseMessage> CancelAsync(long bill) => _shop.SendJsonAsync($"{Url}/{bill}/cancel", new { reason = "Typed wrong" }, _manager);

    private async Task<long> EntryAsync(long bill)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("SELECT id FROM purchase.account_entry WHERE bill_id = @bill AND kind = 'BILL'", new { bill });
    }

    /// <param name="bills">Bill, what it gets, and what the screen showed as due.</param>
    /// <param name="entries">The same with account rows.</param>
    private async Task<HttpResponseMessage> SendPayAsync(
        decimal amount, string mode = "BANK", (long Bill, decimal Amount, decimal Due)[]? bills = null, (long Entry, decimal Amount, decimal Due)[]? entries = null,
        decimal? advance = null, decimal? cashDayTotal = null, Guid? key = null, long? supplier = null, string? token = null, string? chequeDate = null,
        string? reference = "UTR 5521", string? note = null)
    {
        var parts = (entries ?? []).ToList();
        foreach (var (bill, part, due) in bills ?? []) parts.Add((await EntryAsync(bill), part, due));
        return await _shop.SendJsonAsync($"{Url}/payments", new
        {
            saveKey = key ?? Guid.NewGuid(), supplierId = supplier ?? _supplier, mode, amount, reference = mode == "CASH" ? null : reference, chequeDate, note, advance, cashDayTotal,
            bills = parts.Select(p => new { entryId = p.Entry, amount = p.Amount, due = p.Due }),
        }, token ?? _manager);
    }

    private async Task<JsonNode> PayAsync(
        decimal amount, string mode = "BANK", (long Bill, decimal Amount, decimal Due)[]? bills = null, (long Entry, decimal Amount, decimal Due)[]? entries = null,
        decimal? advance = null, decimal? cashDayTotal = null, long? supplier = null, string? token = null, string? chequeDate = null)
    {
        var saved = await DataAsync(await SendPayAsync(amount, mode, bills, entries, advance, cashDayTotal, null, supplier, token, chequeDate));
        Assert.False((bool)saved["alreadySaved"]!);
        return saved["payment"]!;
    }

    private Task<HttpResponseMessage> SendCorrectAsync(JsonNode payment, string note, Guid? key = null, string? token = null) =>
        _shop.SendJsonAsync($"{Url}/payments/{(long)payment["id"]!}/correct", new { saveKey = key ?? Guid.NewGuid(), note }, token ?? _manager);

    private async Task<JsonNode> CorrectAsync(JsonNode payment, string note) => (await DataAsync(await SendCorrectAsync(payment, note)))["payment"]!;

    private Task<HttpResponseMessage> OpeningAsync(
        decimal amount, bool weOwe = true, string stoodOn = "2027-05-31", string? payBy = null, Guid? key = null, string? token = null, long? supplier = null) =>
        _shop.SendJsonAsync($"{Url}/accounts/{supplier ?? _supplier}/opening", new { saveKey = key ?? Guid.NewGuid(), weOwe, amount, stoodOn, payBy }, token ?? _owner);

    private Task<HttpResponseMessage> TakeOpeningBackAsync(string note, Guid? key = null, string? token = null) =>
        _shop.SendJsonAsync($"{Url}/accounts/{_supplier}/opening/correct", new { saveKey = key ?? Guid.NewGuid(), note }, token ?? _owner);

    private async Task<JsonNode> AccountAsync(string? token = null, long? supplier = null) =>
        await DataAsync(await _shop.SendJsonAsync($"{Url}/accounts/{supplier ?? _supplier}", null, token ?? _manager, HttpMethod.Get));

    /// <summary>The balance, and exactly these open bills in this order.</summary>
    private async Task DuesAsync(decimal balance, params (long Bill, decimal Due)[] open)
    {
        var account = await AccountAsync();
        Assert.Equal(balance, Dec(account, "balance"));
        Assert.Equal(open, account["open"]!.AsArray().Select(o => ((long)o!["billId"]!, Dec(o, "due"))));
        Assert.Equal(Math.Max(balance, 0m), account["open"]!.AsArray().Sum(o => Dec(o!, "due")));
        if (account["lines"]!.AsArray().LastOrDefault() is { } last) Assert.Equal(balance, Dec(last, "balance"));
    }

    /// <summary>Refused with this status; the first message has this code, and every message has a seeded text.</summary>
    private static async Task<List<ApiMessage>> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var messages = (await response.ReadAsync<object>()).Messages;
        Assert.Equal(code, messages[0].Code);
        Assert.All(messages, m => Assert.NotEqual(m.Code, m.Text));
        return messages;
    }
}
