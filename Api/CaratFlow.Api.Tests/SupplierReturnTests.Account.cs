using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>What a return pays, the supplier's credit note, money back and section 186.</summary>
public sealed partial class SupplierReturnTests
{
    private async Task<JsonNode> AccountAsync(long? supplier = null) =>
        await DataAsync(await _shop.SendJsonAsync($"{Url}/accounts/{supplier ?? _supplier}", null, _manager, HttpMethod.Get));
    private static (string?, decimal)[] Open(JsonNode account) => account["open"]!.AsArray().Select(d => ((string?)d!["docNo"], Dec(d, "due"))).ToArray();

    private async Task<JsonNode> PayAsync(decimal amount, string mode = "BANK", (long Entry, decimal Amount, decimal Due)[]? parts = null, decimal? advance = null) =>
        (await DataAsync(await _shop.SendJsonAsync($"{Url}/payments", new
        {
            saveKey = Guid.NewGuid(), supplierId = _supplier, mode, amount, reference = mode == "CASH" ? null : "UTR 1", advance, cashDayTotal = mode == "CASH" ? amount : (decimal?)null,
            bills = (parts ?? []).Select(p => new { entryId = p.Entry, amount = p.Amount, due = p.Due }),
        }, _manager)))["payment"]!;

    private Task<HttpResponseMessage> SendMoneyBackAsync(decimal amount, string mode = "BANK", Guid? key = null, long? supplier = null, string? token = null) =>
        _shop.SendJsonAsync($"{Url}/money-back", new { saveKey = key ?? Guid.NewGuid(), supplierId = supplier ?? _supplier, mode, amount, reference = mode == "CASH" ? null : "NEFT 77" }, token ?? _manager);
    private async Task<JsonNode> MoneyBackAsync(decimal amount, string mode = "BANK") => (await DataAsync(await SendMoneyBackAsync(amount, mode)))["moneyBack"]!;
    private Task<HttpResponseMessage> CorrectMoneyBackAsync(long id) => _shop.SendJsonAsync($"{Url}/money-back/{id}/correct", new { saveKey = Guid.NewGuid(), note = "Cheque bounced" }, _manager);
    private Task<HttpResponseMessage> NoteAsync(long id, string? no, string? date, decimal? taxable, decimal? gst) =>
        _shop.SendJsonAsync($"{Returns}/{id}/credit-note", new { noteNo = no, noteDate = date, taxableAmount = taxable, gstAmount = gst }, _manager);
    private Task<HttpResponseMessage> WithdrawAsync(long id, string reason = "Typed wrong") => _shop.SendJsonAsync($"{Returns}/{id}/credit-note/withdraw", new { reason }, _manager);

    /// <summary>An advance of this size: a piece without a bill goes back, no GST.</summary>
    private async Task<JsonNode> AdvanceAsync(decimal amount, long? supplier = null)
    {
        var tag = await TagAsync(null, 5m, supplier: supplier ?? _supplier);
        return (await DataAsync(await SendReturnAsync(await FilledAsync([Piece(tag, 5m, amount, 0m)], supplier), supplier: supplier)))["return"]!;
    }

    [Fact]
    public async Task A_return_pays_the_bill_its_pieces_came_from_then_the_earliest_due_and_the_rest_is_an_advance()
    {
        var early = await BillAsync([(1, 10m, 10000m)], gst: 0m, payBy: "2027-06-15");
        var own = await BillAsync([(2, 20m, 20000m)], gst: 0m, payBy: "2027-08-01");
        var late = await BillAsync([(1, 10m, 5000m)], gst: 0m, payBy: "2027-07-01");
        await ReturnAsync(Loose(own.Lines[0], 1, 10m)); // 10,000 for its own bill although two are due earlier
        Assert.Equal([(early.No, 10000m), (late.No, 5000m), (own.No, 10000m)], Open(await AccountAsync()));
        await PayAsync(4000m, parts: [(await EntryAsync(own), 4000m, 10000m)]);
        await ReturnAsync(Loose(own.Lines[0], 1, 10m)); // 6,000 for its own, 4,000 for the earliest
        Assert.Equal([(early.No, 6000m), (late.No, 5000m)], Open(await AccountAsync()));
        await AdvanceAsync(12000m);
        var account = await AccountAsync();
        Assert.Empty(Open(account));
        Assert.Equal(-1000m, Dec(account, "balance"));
        Assert.Equal(["RETURN", "PAYMENT", "RETURN", "RETURN"], account["lines"]!.AsArray().Skip(3).Select(l => (string)l!["kind"]!));
    }

    /// <summary>The trap: the settler finds named money by a receipt's id. A payment and a return are numbered apart, so both can be 5000.</summary>
    [Fact]
    public async Task A_return_and_a_payment_with_the_same_id_are_never_mixed_up()
    {
        var (a, b) = (await BillAsync([(1, 10m, 10000m)], gst: 0m, payBy: "2027-08-01"), await BillAsync([(1, 10m, 10000m)], gst: 0m, payBy: "2027-09-01"));
        var c = await BillAsync([(1, 10m, 10000m)], gst: 0m, payBy: "2027-07-01");
        await using (var conn = Db.OpenClient(Client))
        {
            await conn.ExecuteAsync("""
                SELECT setval(pg_get_serial_sequence('purchase.goods_return', 'id'), n), setval(pg_get_serial_sequence('purchase.payment', 'id'), n)
                FROM (SELECT GREATEST((SELECT max(id) FROM purchase.goods_return), (SELECT max(id) FROM purchase.payment), 0) + 1000 AS n) x
                """);
        }
        var payment = await PayAsync(3000m, parts: [(await EntryAsync(b), 3000m, 10000m)]);
        var back = await ReturnAsync(Loose(a.Lines[0], 1, 10m));
        Assert.Equal(Id(payment), Id(back));
        // Mixed up, the return would pay 3,000 of B, or the payment would pay A.
        Assert.Equal([(c.No, 10000m), (b.No, 7000m)], Open(await AccountAsync()));
    }

    [Fact]
    public async Task Money_back_never_exceeds_the_advance_and_becomes_a_debt_when_the_return_is_taken_back()
    {
        await RefusedFieldAsync(await SendMoneyBackAsync(1m), "MONEY_BACK_TOO_MUCH", "amount");
        var r = await AdvanceAsync(50000m);
        await RefusedFieldAsync(await SendMoneyBackAsync(50000.01m), "MONEY_BACK_TOO_MUCH", "amount");
        await RefusedFieldAsync(await SendMoneyBackAsync(100m, "CARD"), "VALIDATION_ERROR", "mode");
        var key = Guid.NewGuid();
        var first = await DataAsync(await SendMoneyBackAsync(20000m, key: key));
        var again = await DataAsync(await SendMoneyBackAsync(20000m, key: key));
        Assert.Equal((Id(first["moneyBack"]!), true, false), (Id(again["moneyBack"]!), (bool)again["alreadySaved"]!, (bool)again["different"]!));
        Assert.Equal(($"{_prefix}/M2728/000001", -30000m), ((string)first["moneyBack"]!["moneyBackNo"]!, Dec(first["moneyBack"]!, "balanceAfter")));
        var bounced = await MoneyBackAsync(30000m, "UPI");
        Assert.Equal(0m, await BalanceAsync());
        await DataAsync(await CorrectMoneyBackAsync(Id(bounced)));
        await RefusedAsync(await CorrectMoneyBackAsync(Id(bounced)), Clash, "SUPPLIER_ALREADY_CORRECTED");
        Assert.Equal(-30000m, await BalanceAsync());

        // The return was wrong: the goods are here again, and the shop holds ₹20,000 it must give back.
        await TakeBackAsync(r);
        var no = (string)first["moneyBack"]!["moneyBackNo"]!;
        var account = await AccountAsync();
        var debt = Assert.Single(account["open"]!.AsArray())!;
        Assert.Equal(("MONEY_BACK", no, 20000m), ((string)debt["kind"]!, (string)debt["docNo"]!, Dec(debt, "due")));
        var name = $"Zq {_suffix}";
        await using (var conn = Db.OpenClient(Client)) await conn.ExecuteAsync("UPDATE core.parties SET name = @name WHERE id = @_supplier", new { name, _supplier });
        Task<JsonNode> DueAsync() => DueListAsync(name);
        var due = Assert.Single((await DueAsync())["bills"]!.AsArray())!;
        Assert.Equal(("MONEY_BACK", no, "NONE", 20000m), ((string)due["kind"]!, (string)due["docNo"]!, (string)due["when"]!, Dec(due, "due")));
        var paid = await PayAsync(20000m, parts: [((long)debt["entryId"]!, 20000m, 20000m)]);
        Assert.Equal((no, "MONEY_BACK"), ((string)paid["parts"]![0]!["docNo"]!, (string)paid["parts"]![0]!["kind"]!));
        Assert.Empty((await DueAsync())["bills"]!.AsArray());
        Assert.Equal(0m, await BalanceAsync());

        // On the list for the bank statement, each on its own row; the sums of payments are not touched.
        var list = await DataAsync(await _shop.SendJsonAsync($"{Url}/payments/list", new { supplierId = _supplier }, _manager));
        Assert.Equal([-30000m, 30000m, 20000m], list["moneyBack"]!.AsArray().Select(m => Dec(m!, "amount")));
        Assert.Equal(20000m, Dec(Assert.Single(list["sums"]!.AsArray())!, "paid"));
    }

    private async Task<JsonNode> DueListAsync(string text) => await DataAsync(await _shop.SendJsonAsync($"{Url}/due", new { text }, _manager));

    [Fact]
    public async Task Two_people_enter_money_back_and_only_the_advance_comes()
    {
        await AdvanceAsync(1000m);
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => SendMoneyBackAsync(700m, token: i % 2 == 0 ? _owner : _manager)));
        NoCircle(answers);
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(-300m, await BalanceAsync());
    }

    /// <summary>Section 186: below ₹2,00,000 from one person in a day, whoever they are to the shop, and for one advance on all days.</summary>
    [Fact]
    public async Task Cash_back_counts_with_what_the_same_person_paid_as_a_customer()
    {
        var both = await NewSupplierAsync(customer: true, phone: $"98{Random.Shared.Next(10_000_000, 99_999_999)}");
        await AdvanceAsync(500000m, both);
        // ₹50,000 as a customer, on account; then 1,49,999.99 as a supplier is the last rupee below the limit.
        await DataAsync(await _shop.SendJsonAsync("/api/receipts", new { receiptKey = Guid.NewGuid(), partyId = both, mode = "CASH", amount = 50000m, keepAsCredit = true }, _token));
        await RefusedFieldAsync(await SendMoneyBackAsync(150000m, "CASH", supplier: both), "MONEY_BACK_CASH_LIMIT", "amount");
        await DataAsync(await SendMoneyBackAsync(149999.99m, "CASH", supplier: both));
        await RefusedFieldAsync(await SendMoneyBackAsync(0.01m, "CASH", supplier: both), "MONEY_BACK_CASH_LIMIT", "amount");
        await DataAsync(await SendMoneyBackAsync(10000m, "UPI", supplier: both)); // another way is no question of cash
        // As a customer they can't bring more cash today either: one sum.
        Assert.Equal(Bad, (await _shop.SendJsonAsync("/api/receipts", new { receiptKey = Guid.NewGuid(), partyId = both, mode = "CASH", amount = 1m, keepAsCredit = true }, _token)).StatusCode);

        // The next day the day's sum starts again, but it is the same advance.
        At(11, 10);
        var text = (await RefusedAsync(await SendMoneyBackAsync(50000.01m, "CASH", supplier: both), Bad, "CASH_BILL_LIMIT_REACHED"))[0].Text;
        Assert.Contains("the advance of this supplier", text);
        await DataAsync(await SendMoneyBackAsync(50000m, "CASH", supplier: both));
    }

    [Fact]
    public async Task The_suppliers_credit_note_is_entered_once_withdrawn_and_entered_again()
    {
        var (_, tags) = await BillRAsync();
        var (one, two) = (await ReturnAsync(Piece(tags[0], 4.120m)), await ReturnAsync(Piece(tags[1], 5.350m)));
        Assert.True((bool)one["waits"]!);
        await RefusedFieldAsync(await NoteAsync(Id(one), null, null, 26276.79m, 788.30m), "FIELD_REQUIRED", "noteNo");
        await RefusedFieldAsync(await NoteAsync(Id(one), "CN-7", "2027-06-11", 26276.79m, 788.30m), "PURCHASE_DATE_FUTURE", "noteDate");
        var entered = await DataAsync(await NoteAsync(Id(one), "CN-7", "2027-06-10", 26000m, 780m)); // another amount: stored as it is on the paper
        Assert.False((bool)entered["waits"]!);
        await DataAsync(await NoteAsync(Id(one), "CN-7", "2027-06-10", 26000m, 780m)); // the lost answer
        await RefusedAsync(await NoteAsync(Id(one), "CN-7", "2027-06-10", 26276.79m, 788.30m), Clash, "CREDIT_NOTE_EXISTS");
        await RefusedAsync(await SendTakeBackAsync(Id(one)), Clash, "CREDIT_NOTE_EXISTS");

        await RefusedFieldAsync(await WithdrawAsync(Id(one), " "), "FIELD_REQUIRED", "reason");
        await DataAsync(await WithdrawAsync(Id(one)));
        Assert.True((bool)(await DataAsync(await WithdrawAsync(Id(one))))["waits"]!);
        await RefusedAsync(await WithdrawAsync(Id(two)), Clash, "SUPPLIER_ALREADY_CORRECTED"); // nothing to withdraw
        // One note may cover two returns: allowed, and each says so.
        await DataAsync(await NoteAsync(Id(two), "cn 7", "2027-06-10", 34120.59m, 1023.62m));
        var last = await DataAsync(await NoteAsync(Id(one), "CN-7", "2027-06-10", 26276.79m, 788.30m));
        var notes = last["creditNotes"]!.AsArray();
        Assert.Equal((2, "Typed wrong", (string)two["returnNo"]!), (notes.Count, (string)notes[0]!["withdrawReason"]!, (string)notes[1]!["alsoOn"]!));
        // Withdrawn, the return can be taken back; a note for it is refused then.
        await DataAsync(await WithdrawAsync(Id(one), "Pieces came back"));
        await TakeBackAsync(one);
        await RefusedAsync(await NoteAsync(Id(one), "CN-8", "2027-06-10", 1m, 0m), Clash, "SUPPLIER_RETURN_INVALID");
    }

    [Fact]
    public async Task Returns_wait_for_a_note_oldest_first_and_a_supplier_without_gstin_confirms_in_writing()
    {
        var plain = await NewSupplierAsync(gstin: false);
        var confirm = await AdvanceAsync(800m, plain);
        At(12, 10);
        var normal = await AdvanceAsync(500m);
        var gone = await AdvanceAsync(300m);
        await TakeBackAsync(gone);
        At(22, 10);
        async Task<JsonNode> ListAsync(string show) => await DataAsync(await _shop.SendJsonAsync($"{Returns}/list", new { show }, _manager));
        var waiting = await ListAsync("WAITING");
        Assert.Equal([(Id(confirm), 12, true), (Id(normal), 10, false)], waiting["rows"]!.AsArray().Select(r => (Id(r!), (int)r!["days"]!, (bool)r["isConfirmation"]!)));
        Assert.Equal((2, 1300m), ((int)waiting["waiting"]!, Dec(waiting, "waitingAmount")));
        Assert.Equal(4, (await ListAsync("ALL"))["rows"]!.AsArray().Count);

        await RefusedFieldAsync(await NoteAsync(Id(confirm), null, null, 800m, null), "CREDIT_NOTE_PAPER", "noteNo");
        await RefusedFieldAsync(await NoteAsync(Id(confirm), "Letter 3", null, 800m, 24m), "PURCHASE_GST_NO_GSTIN", "gstAmount");
        await DataAsync(await NoteAsync(Id(confirm), null, "2027-06-20", 800m, null));
        Assert.Equal(Id(normal), Id(Assert.Single((await ListAsync("WAITING"))["rows"]!.AsArray())!));
    }

    private Task<long> EntryAsync(Billed bill) => ScalarAsync<long>("SELECT id FROM purchase.account_entry WHERE bill_id = @Id AND kind = 'BILL'", new { bill.Id });
}
