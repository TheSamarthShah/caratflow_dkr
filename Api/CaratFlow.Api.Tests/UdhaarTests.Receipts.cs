using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>Receipts, credit paid back, corrections, opening balances, and the void of a bill with a rest on udhaar (D24).</summary>
public sealed partial class UdhaarTests
{
    // ---- receipts ------------------------------------------------------------------------------------------------------------

    /// <summary>A 30,000 due since the 14th, B 50,000 since the 15th.</summary>
    [Fact]
    public async Task A_receipt_pays_the_oldest_bill_first_or_the_named_ones()
    {
        var (party, a, b) = await TwoBillsAsync();
        var first = (await DataAsync(await ReceiveAsync(party, 45000m)))["receipt"]!;
        Assert.Equal(($"{_prefix}/R2728/000001", "RECEIPT", 35000m, "2027-06-16"),
            ((string)first["receiptNo"]!, (string)first["kind"]!, (decimal)first["balanceAfter"]!, (string)first["receiptDate"]!));
        Assert.Equal([(b, 35000m)], await DueAsync(party));

        await CorrectAsync(first);
        var named = (await DataAsync(await ReceiveAsync(party, 45000m, bills: [(b, 40000m, 50000m)])))["receipt"]!;
        Assert.Equal([(a, 25000m), (b, 10000m)], await DueAsync(party)); // the 5,000 not named went to the oldest
        Assert.Equal((b, 40000m), ((long)named["parts"]![0]!["entryId"]!, (decimal)named["parts"]![0]!["amount"]!));
        Assert.Equal($"{_prefix}/R2728/000003", (string)named["receiptNo"]!); // the correction took number 2
    }

    [Fact]
    public async Task More_than_owed_needs_a_second_yes_and_becomes_credit_the_next_bill_uses()
    {
        var (party, _, _) = await TwoBillsAsync();
        var message = await RefusedAsync(await ReceiveAsync(party, 100000m), HttpStatusCode.UnprocessableEntity, MessageCodes.ReceiptMoreThanOwed);
        Assert.Equal((80000m, 20000m), (Param(message, "owes"), Param(message, "extra")));
        Assert.Equal(80000m, await BalanceAsync(party));

        await DataAsync(await ReceiveAsync(party, 100000m, keep: true));
        Assert.Equal(-20000m, await BalanceAsync(party));
        At(17);
        var bill = await PostedAsync(party, 50000m, 50000m);
        Assert.Equal([(await EntryAsync(bill), 30000m)], await DueAsync(party));
    }

    [Fact]
    public async Task A_repeated_receipt_is_stored_once_and_a_different_one_says_so()
    {
        var (party, _, _) = await TwoBillsAsync();
        var key = Guid.NewGuid();
        var first = await DataAsync(await ReceiveAsync(party, 30000m, key: key));
        var again = await DataAsync(await ReceiveAsync(party, 30000m, key: key));
        var other = await DataAsync(await ReceiveAsync(party, 40000m, key: key));
        Assert.Equal((false, true, false, true, true), ((bool)first["alreadySaved"]!, (bool)again["alreadySaved"]!, (bool)again["different"]!,
            (bool)other["alreadySaved"]!, (bool)other["different"]!));
        Assert.True(JsonNode.DeepEquals(first["receipt"], other["receipt"]));
        Assert.Equal(50000m, await BalanceAsync(party));

        // The key of another branch's receipt says nothing about it.
        var elsewhere = await SignInAsync(RoleLogins.Cashier, Client.HomeBranchId);
        await RefusedAsync(await ReceiveAsync(party, 30000m, key: key, token: elsewhere), HttpStatusCode.Conflict, MessageCodes.ReceiptKeyOtherBranch);
    }

    [Fact]
    public async Task The_same_receipt_sent_twice_at_once_is_one_receipt()
    {
        var (party, _, _) = await TwoBillsAsync();
        var key = Guid.NewGuid();
        var answers = await WhilePartyLockedAsync(party, () => ReceiveAsync(party, 30000m, key: key), () => ReceiveAsync(party, 30000m, key: key));
        var saved = new List<bool>();
        foreach (var answer in answers) saved.Add((bool)(await DataAsync(answer))["alreadySaved"]!);
        Assert.Equal([false, true], saved);
        Assert.Equal(50000m, await BalanceAsync(party));
    }

    /// <summary>Two counters take the same 30,000 for one bill: the second is told that nothing is due any more.</summary>
    [Fact]
    public async Task What_was_shown_as_due_must_still_be_due()
    {
        var (party, a, _) = await TwoBillsAsync();
        var answers = await WhilePartyLockedAsync(party,
            () => ReceiveAsync(party, 30000m, bills: [(a, 30000m, 30000m)]), () => ReceiveAsync(party, 30000m, bills: [(a, 30000m, 30000m)]));
        await DataAsync(answers[0]);
        Assert.Equal(0m, Param(await RefusedAsync(answers[1], HttpStatusCode.Conflict, MessageCodes.ReceiptDueChanged), "due"));
        Assert.Equal(50000m, await BalanceAsync(party));
    }

    [Fact]
    public async Task A_receipt_is_checked_field_by_field()
    {
        var (party, a, _) = await TwoBillsAsync();
        await RefusedAsync(await ReceiveAsync(party, 10m, mode: "CHEQUE", reference: null), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired);
        await RefusedAsync(await ReceiveAsync(party, 10.001m), HttpStatusCode.UnprocessableEntity, MessageCodes.TooManyDecimals);
        await RefusedAsync(await ReceiveAsync(party, 0m), HttpStatusCode.UnprocessableEntity, MessageCodes.ValueMustBePositive);
        await RefusedAsync(await ReceiveAsync(party, 10m, key: Guid.Empty), HttpStatusCode.UnprocessableEntity, MessageCodes.ValidationError);
        await RefusedAsync(await ReceiveAsync(party, 10m, bills: [(a, 20m, 30000m)]), HttpStatusCode.UnprocessableEntity, MessageCodes.ReceiptPartsTooMuch);
        await RefusedAsync(await ReceiveAsync(0, 10m), HttpStatusCode.UnprocessableEntity, MessageCodes.PartyNotFound);
        Assert.Equal(80000m, await BalanceAsync(party));
    }

    /// <summary>Money may be taken at any branch for any branch's bill. The receipt is that branch's: number, opening and correcting.</summary>
    [Fact]
    public async Task Another_branch_takes_the_money_and_keeps_its_own_receipt()
    {
        var (party, a, _) = await TwoBillsAsync();
        var prefix = NewPrefix();
        var branch = await NewBranchAsync($"U2{_suffix}", "24", prefix);
        var elsewhere = await SignInAsync(RoleLogins.Manager, branch);
        var receipt = (await DataAsync(await ReceiveAsync(party, 30000m, bills: [(a, 30000m, 30000m)], token: elsewhere)))["receipt"]!;
        Assert.Equal($"{prefix}/R2728/000001", (string)receipt["receiptNo"]!);
        Assert.Equal(50000m, await BalanceAsync(party));
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync($"/api/receipts/{Id(receipt)}", null, manager, HttpMethod.Get)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendCorrectAsync(Id(receipt), manager)).StatusCode);
        await DataAsync(await SendCorrectAsync(Id(receipt), elsewhere));
    }

    // ---- section 186 ------------------------------------------------------------------------------------------------------------

    /// <summary>90,000 on Monday and 60,000 on Tuesday in cash for one bill: 50,000 on Wednesday would make it 2,00,000.</summary>
    [Fact]
    public async Task Cash_for_one_bill_on_three_days_stays_below_the_limit()
    {
        var party = await CustomerAsync(300000m, pan: true);
        var bill = await EntryAsync(await PostedAsync(party, 250000m, 250000m));
        await DataAsync(await ReceiveAsync(party, 90000m, "CASH", bills: [(bill, 90000m, 250000m)]));
        At(15);
        await DataAsync(await ReceiveAsync(party, 60000m, "CASH")); // on account: it pays this bill, so it counts for it
        At(16);
        var message = await RefusedAsync(await ReceiveAsync(party, 50000m, "CASH", bills: [(bill, 50000m, 100000m)]),
            HttpStatusCode.UnprocessableEntity, MessageCodes.CashBillLimitReached);
        Assert.Equal(200000m, Param(message, "total"));
        await RefusedAsync(await ReceiveAsync(party, 50000m, "CASH"), HttpStatusCode.UnprocessableEntity, MessageCodes.CashBillLimitReached);
        await DataAsync(await ReceiveAsync(party, 49999.99m, "CASH"));
        await DataAsync(await ReceiveAsync(party, 50000.01m, "UPI"));
        Assert.Equal(0m, await BalanceAsync(party));
    }

    [Fact]
    public async Task Bills_and_receipts_of_one_day_count_together_by_customer_or_phone()
    {
        var phone = NewPhone();
        var party = await CustomerAsync(300000m, phone: phone);
        await PostedAsync(party, 120000m, 60000m, mode: "CASH");
        await PostedAsync(party, 80000m, 80000m);
        await DataAsync(await ReceiveAsync(party, 100000m, "CASH")); // 1,60,000 today
        var message = await RefusedAsync(await ReceiveAsync(party, 40000m, "CASH"), HttpStatusCode.UnprocessableEntity, MessageCodes.CashReceiptLimitReached);
        // Said about the receipt, with amounts as on the screens.
        Assert.StartsWith("Cash from one customer in a day must stay below ₹2,00,000.00. Already taken today: ₹1,60,000.00; with this receipt: ₹40,000.00 more.", message.Text);
        Assert.Equal((160000m, 40000m), (Param(message, "earlier"), Param(message, "cash")));

        // The same person as another record with the same phone, on a bill.
        var twin = await CustomerAsync(0m, phone: $"0{phone}");
        await RefusedAsync(await PostAsync(await DraftAsync(twin, 40000m, 0m, mode: "CASH")), HttpStatusCode.UnprocessableEntity, MessageCodes.CashLimitReached);
        At(15);
        await DataAsync(await ReceiveAsync(party, 40000m, "CASH")); // tomorrow it is allowed
    }

    /// <summary>
    /// 1,50,000 cash on the 14th, corrected on the 16th: it comes off the 14th and the bill, not off the 16th. On the 16th the
    /// limit of that day is untouched, and in the drawer the money goes out on the 16th.
    /// </summary>
    [Fact]
    public async Task A_receipt_corrected_later_comes_off_its_own_day_and_bill()
    {
        var party = await CustomerAsync(400000m, pan: true);
        var bill = await EntryAsync(await PostedAsync(party, 300000m, 300000m));
        var first = (await DataAsync(await ReceiveAsync(party, 150000m, "CASH", bills: [(bill, 150000m, 300000m)])))["receipt"]!;
        At(16);
        await DataAsync(await ReceiveAsync(party, 40000m, "CASH", bills: [(bill, 40000m, 150000m)]));  // the bill: 1,90,000
        await RefusedAsync(await ReceiveAsync(party, 10000m, "CASH"), HttpStatusCode.UnprocessableEntity, MessageCodes.CashBillLimitReached);
        await CorrectAsync(first);
        Assert.Equal(260000m, await BalanceAsync(party));
        // The bill has 40,000 again. The 16th still has its 40,000: 1,60,000 more would reach the day's limit.
        await RefusedAsync(await ReceiveAsync(party, 160000m, "CASH", bills: [(bill, 100000m, 260000m)]), HttpStatusCode.UnprocessableEntity, MessageCodes.CashReceiptLimitReached, more: true);
        await DataAsync(await ReceiveAsync(party, 150000m, "CASH", bills: [(bill, 150000m, 260000m)]));

        // The 14th has room again: checked with the sum itself, since nobody can write a receipt for a day that is over.
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(0m, await conn.ExecuteScalarAsync<decimal>("""
            SELECT COALESCE(sum(r.amount), 0) FROM ledger.receipt r WHERE r.party_id = @party AND r.receipt_date = '2027-06-14' AND r.direction = 'IN'
              AND r.corrects_id IS NULL AND NOT EXISTS (SELECT 1 FROM ledger.receipt x WHERE x.corrects_id = r.id)
            """, new { party }));
    }

    // ---- corrections and credit paid back ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_receipt_is_corrected_once_by_its_opposite()
    {
        var (party, a, _) = await TwoBillsAsync();
        var first = (await DataAsync(await ReceiveAsync(party, 30000m, "CASH", bills: [(a, 30000m, 30000m)])))["receipt"]!;
        Assert.Equal(HttpStatusCode.Forbidden, (await SendCorrectAsync(Id(first), _token)).StatusCode); // a cashier
        var key = Guid.NewGuid();
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        var correction = await DataAsync(await SendCorrectAsync(Id(first), manager, key));
        Assert.True((bool)(await DataAsync(await SendCorrectAsync(Id(first), manager, key)))["alreadySaved"]!);
        var r = correction["receipt"]!;
        Assert.Equal(("OUT", "CASH", 30000m, "RECEIPT", (string)first["receiptNo"]!, 80000m),
            ((string)r["direction"]!, (string)r["mode"]!, (decimal)r["amount"]!, (string)r["kind"]!, (string)r["correctsNo"]!, (decimal)r["balanceAfter"]!));
        await RefusedAsync(await SendCorrectAsync(Id(first), manager), HttpStatusCode.Conflict, MessageCodes.ReceiptAlreadyCorrected);
        await RefusedAsync(await SendCorrectAsync(Id(r), manager), HttpStatusCode.UnprocessableEntity, MessageCodes.AccountCorrectionInvalid);
        var now = await DataAsync(await _shop.SendJsonAsync($"/api/receipts/{Id(first)}", null, _token, HttpMethod.Get));
        Assert.Equal(((string)r["receiptNo"]!, 50000m), ((string)now["correctedByNo"]!, (decimal)now["balanceAfter"]!)); // what it printed then
    }

    [Fact]
    public async Task Only_credit_is_paid_back_and_never_by_a_cashier()
    {
        var party = await CustomerAsync(0m);
        await DataAsync(await ReceiveAsync(party, 25000m, keep: true));
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        Assert.Equal(HttpStatusCode.Forbidden, (await PayBackAsync(party, 25000m, _token)).StatusCode);
        Assert.Equal(25000m, Param(await RefusedAsync(await PayBackAsync(party, 25000.01m, manager), HttpStatusCode.UnprocessableEntity, MessageCodes.PayBackTooMuch), "credit"));
        var back = (await DataAsync(await PayBackAsync(party, 25000m, manager)))["receipt"]!;
        Assert.Equal(("OUT", "PAID_BACK", 0m), ((string)back["direction"]!, (string)back["kind"]!, (decimal)back["balanceAfter"]!));
        await DataAsync(await SendCorrectAsync(Id(back), manager));
        Assert.Equal(-25000m, await BalanceAsync(party));
    }

    // ---- void ------------------------------------------------------------------------------------------------------------------------

    /// <summary>The table of cases of D24: a bill of 1,00,000 with <paramref name="paid"/> at the counter, the rest on udhaar.</summary>
    [Theory]
    [InlineData(40000, 0, 0, 60000, 0)]             // nothing received since
    [InlineData(40000, 25000, 0, 35000, -25000)]    // the 25,000 stays as credit
    [InlineData(40000, 60000, 0, 0, -60000)]        // paid in full since
    [InlineData(40000, 25000, 30000, 65000, 5000)]  // the credit pays bill B first
    [InlineData(0, 0, 0, 100000, 0)]                // nothing paid at the counter: nothing to refund
    public async Task A_void_refunds_the_counter_and_keeps_receipts_as_credit(decimal paid, decimal received, decimal otherBill, decimal before, decimal after)
    {
        var party = await CustomerAsync(200000m);
        var bill = await PostedAsync(party, 100000m, 100000m - paid);
        if (received > 0) await DataAsync(await ReceiveAsync(party, received, bills: [(await EntryAsync(bill), received, 100000m - paid)]));
        var b = otherBill > 0 ? await PostedAsync(party, otherBill, otherBill) : null;
        Assert.Equal(before, await BalanceAsync(party));
        var told = await DataAsync(await _shop.SendJsonAsync($"{Base}/{Id(bill)}/on-account", null, _token, HttpMethod.Get));
        Assert.Equal((received, before, after), ((decimal)told["received"]!, (decimal)told["balance"]!, (decimal)told["balanceAfterVoid"]!));

        if (received > 0) // never more than was paid at the counter (migration 116)
            await RefusedAsync(await VoidAsync(bill, paid + received), HttpStatusCode.UnprocessableEntity, MessageCodes.VoidRefundMismatch);
        await DataAsync(await VoidAsync(bill, paid));
        Assert.True((bool)(await DataAsync(await VoidAsync(bill, paid)))["alreadyVoided"]!); // a lost answer

        Assert.Equal(after, await BalanceAsync(party));
        Assert.Equal(b is null ? [] : [(await EntryAsync(b), after)], await DueAsync(party));
        if (after < 0)
        {
            await DataAsync(await PayBackAsync(party, -after, await SignInAsync(RoleLogins.Manager, _branch)));
            Assert.Equal(0m, await BalanceAsync(party));
        }
    }

    [Fact]
    public async Task A_void_gives_back_credit_the_bill_had_used()
    {
        var party = await CustomerAsync(0m);
        await DataAsync(await ReceiveAsync(party, 30000m, keep: true));
        var bill = await PostedAsync(party, 50000m, 30000m, mode: "CASH");
        Assert.Equal(0m, await BalanceAsync(party));
        await DataAsync(await VoidAsync(bill, 20000m));
        Assert.Equal(-30000m, await BalanceAsync(party));
    }

    /// <summary>Whoever gets the customer's row first is right, and the other sees it: the money is credit, or it is not taken.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_receipt_and_a_void_at_the_same_moment(bool receiptFirst)
    {
        var party = await CustomerAsync(100000m);
        var bill = await PostedAsync(party, 50000m, 30000m);
        var entry = await EntryAsync(bill);
        Func<Task<HttpResponseMessage>> receive = () => ReceiveAsync(party, 30000m, bills: [(entry, 30000m, 30000m)]);
        Func<Task<HttpResponseMessage>> cancel = () => VoidAsync(bill, 20000m);
        var answers = await WhilePartyLockedAsync(party, receiptFirst ? [receive, cancel] : [cancel, receive]);
        await DataAsync(answers[0]);
        if (receiptFirst) await DataAsync(answers[1]);
        else await RefusedAsync(answers[1], HttpStatusCode.Conflict, MessageCodes.ReceiptDueChanged);
        Assert.Equal(receiptFirst ? -30000m : 0m, await BalanceAsync(party));
    }

    /// <summary>What the previous API version does: it voids without knowing the account. Refused at COMMIT with a code it knows.</summary>
    [Fact]
    public async Task A_void_that_leaves_the_debt_is_refused_by_the_database()
    {
        var bill = await PostedAsync(await CustomerAsync(100000m), 20000m, 20000m);
        await DbRefusesAsync("CFV07", $"""
            UPDATE sales.invoice SET status = 'VOID', void_reason = 'x' WHERE id = {Id(bill)};
            UPDATE inventory.tag SET status = 'IN_STOCK' WHERE id = {(long)bill["lines"]![0]!["tagId"]!};
            INSERT INTO inventory.stock_movement (tag_id, movement_type, to_branch_id, gross_wt, net_wt, fine_wt, ref_doc_type, ref_doc_id)
            SELECT id, 'SALE_VOID', branch_id, gross_wt, net_wt, fine_wt, 'sales.invoice', {Id(bill)} FROM inventory.tag WHERE id = {(long)bill["lines"]![0]!["tagId"]!};
            """);
    }

    [Fact]
    public async Task The_print_says_what_was_received_since()
    {
        var party = await CustomerAsync(100000m);
        var bill = await PostedAsync(party, 50000m, 30000m);
        Assert.Equal((0m, 30000m), await PrintedAsync(bill));
        await DataAsync(await ReceiveAsync(party, 12000m));
        Assert.Equal((12000m, 18000m), await PrintedAsync(bill));
        var full = await PostedAsync(party, 20000m, 0m);
        Assert.Null((await DataAsync(await _shop.SendJsonAsync($"{Base}/{Id(full)}/print", new { }, _token)))["onAccount"]);
    }

    private async Task<(decimal, decimal)> PrintedAsync(JsonNode bill)
    {
        var on = (await DataAsync(await _shop.SendJsonAsync($"{Base}/{Id(bill)}/print", new { }, _token)))["onAccount"]!;
        return ((decimal)on["received"]!, (decimal)on["due"]!);
    }

    // ---- opening balances ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_opening_balance_is_entered_once_and_corrected_by_its_opposite()
    {
        var party = await CustomerAsync(0m); // it may be above the limit: the debt exists
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        await DataAsync(await OpeningAsync(party, 40000m, admin));
        Assert.Equal(40000m, (decimal)(await DataAsync(await OpeningAsync(party, 40000m, admin)))["balance"]!); // a lost answer
        await RefusedAsync(await OpeningAsync(party, 50000m, admin), HttpStatusCode.Conflict, MessageCodes.OpeningExists);
        Assert.Equal(HttpStatusCode.Forbidden, (await OpeningAsync(party, 50000m, await SignInAsync(RoleLogins.Manager, _branch))).StatusCode);

        for (var i = 0; i < 2; i++) // and its repeat
            Assert.Equal(0m, (decimal)(await DataAsync(await _shop.SendJsonAsync($"/api/accounts/{party}/opening/correct", new { note = "Typed wrong" }, admin)))["balance"]!);
        await RefusedAsync(await _shop.SendJsonAsync($"/api/accounts/{party}/opening/correct", new { note = "Again" }, admin), HttpStatusCode.Conflict, MessageCodes.ReceiptAlreadyCorrected);
        Assert.Equal(-5000m, (decimal)(await DataAsync(await OpeningAsync(party, 5000m, admin, owes: false)))["balance"]!);
        await RefusedAsync(await OpeningAsync(await CustomerAsync(0m), 1m, admin, since: "2027-06-15"), HttpStatusCode.UnprocessableEntity, MessageCodes.ValidationError);
    }

    [Theory]
    [InlineData(null, MessageCodes.FieldRequired)]        // an advance: it must be said, 0 included
    [InlineData(5000.01, MessageCodes.OpeningCashTooMuch)]
    [InlineData(-1.0, MessageCodes.ValidationError)]
    public async Task The_cash_of_an_opening_advance_must_be_said_and_make_sense(double? cash, string code)
    {
        var party = await CustomerAsync(0m);
        var response = await OpeningAsync(party, 5000m, await SignInAsync(RoleLogins.Admin, _branch), owes: false, cash: cash is { } c ? Paise((decimal)c) : null);
        Assert.Equal("cash", (await RefusedAsync(response, HttpStatusCode.UnprocessableEntity, code)).Field);
        Assert.Equal(0m, await BalanceAsync(party));
    }

    /// <summary>Section 186: the cash in an old advance counts for the bill that uses it, the rest of the advance doesn't.</summary>
    [Theory]
    [InlineData(50000, false)]      // 1,50,000 cash of the advance + 50,000 = the limit
    [InlineData(49999.99, true)]
    public async Task Cash_in_an_opening_advance_counts_for_the_bill_that_uses_it(decimal cashNow, bool allowed)
    {
        cashNow = Paise(cashNow);
        var party = await CustomerAsync(100000m, pan: true);
        var account = await DataAsync(await OpeningAsync(party, 180000m, await SignInAsync(RoleLogins.Admin, _branch), owes: false, cash: 150000m));
        Assert.Equal(150000m, (decimal)account["lines"]![0]!["cashPart"]!);

        var response = await PostAsync(await DraftAsync(party, 250000m, 250000m - cashNow, mode: "CASH"));
        if (allowed) await DataAsync(response);
        else Assert.Equal(200000m, Param(await RefusedAsync(response, HttpStatusCode.UnprocessableEntity, MessageCodes.CashThisBillLimitReached), "total"));
    }

    [Fact]
    public async Task Every_print_of_a_receipt_is_counted_and_nobody_can_count_it_wrong()
    {
        var party = await CustomerAsync(0m);
        var receipt = (await DataAsync(await ReceiveAsync(party, 500m, keep: true)))["receipt"]!;
        Assert.Equal(0, (int)receipt["copies"]!);
        var id = Id(receipt);

        var first = await DataAsync(await PrintReceiptAsync(id));
        Assert.Equal((1, Client.UserId, 1), ((int)first["copyNo"]!, (string)first["printedBy"]!, (int)first["receipt"]!["copies"]!));

        // Two counters at once: each waits for the customer's row, and they get different numbers.
        var two = await WhilePartyLockedAsync(party, () => PrintReceiptAsync(id), () => PrintReceiptAsync(id));
        var (second, third) = (await DataAsync(two[0]), await DataAsync(two[1]));
        Assert.Equal((2, 3), ((int)second["copyNo"]!, (int)third["copyNo"]!));

        // Another branch gets nothing and counts nothing; an auditor only looks.
        Assert.Equal(HttpStatusCode.NotFound, (await PrintReceiptAsync(id, await SignInAsync(RoleLogins.Cashier, Client.HomeBranchId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PrintReceiptAsync(id, await SignInAsync(RoleLogins.Auditor, _branch))).StatusCode);

        // Taken back meanwhile: the next paper says so.
        await CorrectAsync(receipt);
        var last = await DataAsync(await PrintReceiptAsync(id));
        Assert.Equal(4, (int)last["copyNo"]!);
        Assert.NotNull((string?)last["receipt"]!["correctedByNo"]);

        await DbRefusesAsync("42501", "DELETE FROM ledger.receipt_print");
        await DbRefusesAsync("CFL01", "UPDATE ledger.receipt_print SET copy_no = 9", owner: true);
        await DbRefusesAsync("CFL02", $"INSERT INTO ledger.receipt_print (receipt_id) VALUES ({id})", user: "");
        // The app's own login can't write a second "copy 1" or another name: the database sets both.
        await using var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx);
        var (no, by) = await conn.QuerySingleAsync<(int No, string By)>(
            "INSERT INTO ledger.receipt_print (receipt_id, copy_no, printed_by, printed_at) VALUES (@id, 1, @Owner, '2020-01-01') RETURNING copy_no, printed_by", new { id, Owner }, tx);
        Assert.Equal((5, Client.UserId), (no, by));
    }

    private Task<HttpResponseMessage> PrintReceiptAsync(long id, string? token = null) =>
        _shop.SendJsonAsync($"/api/receipts/{id}/print", new { }, token ?? _token);

    // ---- helpers ----------------------------------------------------------------------------------------------------------------------------

    private Task<HttpResponseMessage> OpeningAsync(long party, decimal amount, string token, bool owes = true, string since = "2027-01-31", decimal? cash = 0m) =>
        _shop.SendJsonAsync($"/api/accounts/{party}/opening", new { owes, amount, since, note = "From the old book", cash }, token);

    /// <summary>A customer with 30,000 due on A (14 June) and 50,000 on B (15 June); today is the 16th. The ids are account rows.</summary>
    private async Task<(long Party, long A, long B)> TwoBillsAsync()
    {
        var party = await CustomerAsync(500000m);
        var a = await EntryAsync(await PostedAsync(party, 40000m, 30000m));
        At(15);
        var b = await EntryAsync(await PostedAsync(party, 50000m, 50000m));
        At(16);
        return (party, a, b);
    }

    private async Task<JsonNode> PostedAsync(long party, decimal net, decimal rest, string mode = "UPI") =>
        (await DataAsync(await PostAsync(await DraftAsync(party, net, rest, mode))))["bill"]!;

    /// <summary>The account row of a bill.</summary>
    private async Task<long> EntryAsync(JsonNode bill)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("SELECT id FROM ledger.account_entry WHERE invoice_id = @Id AND kind = 'BILL'", new { Id = Id(bill) });
    }

    private async Task<List<(long, decimal)>> DueAsync(long party) =>
        (await AccountAsync(party))["open"]!.AsArray().Select(d => ((long)d!["id"]!, (decimal)d["due"]!)).ToList();

    private Task<HttpResponseMessage> ReceiveAsync(long party, decimal amount, string mode = "UPI", (long Entry, decimal Amount, decimal Due)[]? bills = null,
        bool keep = false, Guid? key = null, string? token = null, string? reference = "UTR1") =>
        _shop.SendJsonAsync("/api/receipts", new
        {
            receiptKey = key ?? Guid.NewGuid(), partyId = party, mode, amount, reference = mode == "CASH" ? null : reference, keepAsCredit = keep,
            bills = bills?.Select(b => new { entryId = b.Entry, amount = b.Amount, due = b.Due }),
        }, token ?? _token);

    private Task<HttpResponseMessage> PayBackAsync(long party, decimal amount, string token, string mode = "UPI") =>
        _shop.SendJsonAsync("/api/receipts/pay-back", new { receiptKey = Guid.NewGuid(), partyId = party, mode, amount, reference = mode == "CASH" ? null : "UTR2", note = "Wants it back" }, token);

    private Task<HttpResponseMessage> SendCorrectAsync(long receipt, string token, Guid? key = null) =>
        _shop.SendJsonAsync($"/api/receipts/{receipt}/correct", new { receiptKey = key ?? Guid.NewGuid(), note = "Cheque bounced" }, token);

    private async Task CorrectAsync(JsonNode receipt) => await DataAsync(await SendCorrectAsync(Id(receipt), await SignInAsync(RoleLogins.Manager, _branch)));

    private Task<HttpResponseMessage> VoidAsync(JsonNode bill, decimal refund) => _shop.SendJsonAsync($"{Base}/{Id(bill)}/void", new
    {
        rowVersion = (int)bill["rowVersion"]!, reason = "Wrong piece", oldGoldReturned = false,
        refunds = refund == 0 ? [] : new[] { new { mode = "CASH", amount = refund } },
    }, _token);
}
