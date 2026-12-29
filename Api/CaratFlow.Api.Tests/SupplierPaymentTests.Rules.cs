using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>Payments to suppliers: cash of the day, cheques, prints, rights, and what the database itself refuses.</summary>
public sealed partial class SupplierPaymentTests
{
    // ---- what is typed ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_is_missing_or_wrong_is_told_at_its_field_and_nothing_is_stored()
    {
        var a = await BillAsync(50000m, null);
        async Task FailsAsync(string code, string field, Task<HttpResponseMessage> send) =>
            Assert.Equal(field, Assert.Single(await RefusedAsync(await send, HttpStatusCode.UnprocessableEntity, code)).Field);
        await FailsAsync(MessageCodes.FieldRequired, "reference", SendPayAsync(1m, "UPI", reference: " "));
        await FailsAsync(MessageCodes.ValidationError, "mode", SendPayAsync(1m, "CARD"));
        await FailsAsync(MessageCodes.TooManyDecimals, "amount", SendPayAsync(1.005m));
        await FailsAsync(MessageCodes.ValueMustBePositive, "amount", SendPayAsync(0m));
        await FailsAsync(MessageCodes.FieldRequired, "chequeDate", SendPayAsync(1m, "CHEQUE"));
        await FailsAsync(MessageCodes.ValidationError, "chequeDate", SendPayAsync(1m, "BANK", chequeDate: "2027-06-10"));
        await FailsAsync(MessageCodes.SupplierPartsTooMuch, "bills", SendPayAsync(100m, bills: [(a, 101m, 50000m)]));
        await FailsAsync(MessageCodes.ValidationError, "bills", SendPayAsync(60000m, bills: [(a, 60000m, 50000m)], advance: 10000m)); // more than the bill
        await FailsAsync(MessageCodes.SupplierNotFound, "supplierId", SendPayAsync(1m, supplier: long.MaxValue));
        await DuesAsync(50000m, (a, 50000m));
    }

    // ---- cash above ₹10,000 in one day (section 36(4)) -------------------------------------------------------------------

    [Fact]
    public async Task Cash_above_ten_thousand_in_a_day_is_warned_of_over_all_branches_without_what_was_taken_back()
    {
        await BillAsync(500000m, null);
        async Task WarnsAsync(decimal amount, decimal total, string? token = null)
        {
            var warning = Assert.Single(await RefusedAsync(await SendPayAsync(amount, "CASH", token: token), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierCashWarning));
            Assert.Equal("cashDayTotal", warning.Field);
            Assert.Contains(total.ToString("N2", Common.Utils.MessageUtil.Indian), warning.Text);
        }

        await PayAsync(50000m, "UPI");
        var first = await PayAsync(10000m, "CASH"); // exactly the sum: no warning
        Assert.Equal(10000m, Dec(first, "cashDayTotal"));
        await WarnsAsync(0.01m, 10000.01m);
        await CorrectAsync(first, "Counted wrong"); // it comes off again
        await PayAsync(6000m, "CASH");

        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"SQ{_suffix}", "24", NewPrefix()));
        await WarnsAsync(4000.01m, 10000.01m, other);
        await RefusedAsync(await SendPayAsync(4000.01m, "CASH", cashDayTotal: 10000m, token: other), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierCashWarning);
        var above = await PayAsync(4000.01m, "CASH", cashDayTotal: 10000.01m, token: other);
        Assert.Equal(10000.01m, Dec(above, "cashDayTotal"));
        Assert.Equal((10000.01m, 10000m), (Dec(await AccountAsync(), "cashToday"), Dec(await AccountAsync(), "cashLimit")));

        // The next day starts at 0; yesterday's payment taken back today changes yesterday's sum, not today's.
        At(11, 9);
        await DataAsync(await SendCorrectAsync(above, "The box was short", token: other));
        Assert.Equal(9000m, Dec(await PayAsync(9000m, "CASH"), "cashDayTotal"));
    }

    // ---- cheques ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_post_dated_cheque_is_paid_when_given_and_a_bounced_one_opens_the_bill_with_its_old_day()
    {
        var a = await BillAsync(100000m, June(20));
        var paid = await PayAsync(100000m, "CHEQUE", [(a, 100000m, 100000m)], chequeDate: "2027-07-15");
        await DuesAsync(0m);
        var line = (await AccountAsync())["lines"]!.AsArray().Last()!;
        Assert.Equal(("CHEQUE", "2027-07-15", "UTR 5521"), ((string)line["mode"]!, (string)line["chequeDate"]!, (string)line["reference"]!));
        var old = await PayAsync(1m, "CHEQUE", advance: 1m, chequeDate: "2027-06-09"); // dated yesterday: no longer waited for
        Assert.Equal([(long)paid["id"]!], (await ListAsync(new { show = "CHEQUES" }))["rows"]!.AsArray().Select(r => (long)r!["id"]!));

        // Weeks later it bounces: the opposite repeats its date and reference, and the bill is overdue since the 20th.
        _clock.SetUtcNow(new DateTimeOffset(2027, 7, 18, 6, 0, 0, TimeSpan.Zero));
        var back = await CorrectAsync(paid, "Bounced: no funds");
        Assert.Equal(("2027-07-18", "2027-07-15", "Bounced: no funds"), ((string)back["day"]!, (string)back["chequeDate"]!, (string)back["note"]!));
        var open = Assert.Single((await AccountAsync())["open"]!.AsArray())!;
        Assert.Equal((a, "2027-06-20", 99999m), ((long)open["billId"]!, (string)open["payBy"]!, Dec(open, "due"))); // the ₹1 pays it
        Assert.Empty((await ListAsync(new { show = "CHEQUES" }))["rows"]!.AsArray());
        Assert.NotNull(old);
    }

    [Fact]
    public async Task A_cheque_is_dated_from_three_months_back_to_a_year_ahead()
    {
        await BillAsync(10m, null);
        foreach (var date in new[] { "2027-03-09", "2028-06-11" })
            Assert.Equal("chequeDate", Assert.Single(await RefusedAsync(await SendPayAsync(1m, "CHEQUE", chequeDate: date),
                HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierChequeDate)).Field);
        foreach (var date in new[] { "2027-03-10", "2028-06-10" }) await PayAsync(1m, "CHEQUE", chequeDate: date);
        await DbRefusesAsync("23514", PaymentSql("CHEQUE", chequeDate: "'2028-06-11'"));
    }

    // ---- the payments list, the voucher ----------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_shows_every_payment_on_its_day_with_the_sums_per_mode()
    {
        await BillAsync(100000m, null);
        var upi = await PayAsync(5000m, "UPI");
        await PayAsync(700m, "CASH");
        At(11, 10);
        await CorrectAsync(upi, "Wrong supplier");
        await PayAsync(2000m, "UPI");

        var list = await ListAsync(new { from = "2027-06-10", to = "2027-06-11" });
        Assert.Equal([2000m, -5000m, 700m, 5000m], list["rows"]!.AsArray().Select(r => Dec(r!, "amount")));
        Assert.Equal([("CASH", 1, 700m, 0m), ("UPI", 2, 7000m, 5000m)],
            list["sums"]!.AsArray().Select(x => ((string)x!["mode"]!, (int)x["payments"]!, Dec(x, "paid"), Dec(x, "takenBack"))));
        var first = list["rows"]!.AsArray().Last()!;
        Assert.Equal(((string)list["rows"]![1]!["paymentNo"]!, "Draft Wholesale"), ((string)first["correctedByNo"]!, (string)first["supplierName"]!));
        Assert.Equal([700m], (await ListAsync(new { mode = "cash" }))["rows"]!.AsArray().Select(r => Dec(r!, "amount")));
        Assert.Equal(2, (await ListAsync(new { from = "2027-06-11", to = "2027-06-11", supplierId = _supplier }))["rows"]!.AsArray().Count);
        Assert.Empty((await ListAsync(new { supplierId = await NewSupplierAsync() }))["rows"]!.AsArray());
    }

    [Fact]
    public async Task Every_print_is_counted_and_keeps_the_names_of_that_day()
    {
        await BillAsync(20000m, null);
        var paid = await PayAsync(12000m);
        await SqlAsync($"UPDATE core.parties SET name = 'New Name' WHERE id = {_supplier}");
        await BillAsync(500m, null);
        for (var copy = 1; copy <= 2; copy++)
        {
            var print = await DataAsync(await _shop.SendJsonAsync($"{Url}/payments/{(long)paid["id"]!}/print", null, _manager));
            Assert.Equal((copy, "Draft Wholesale", 8000m), ((int)print["copyNo"]!, (string)print["payment"]!["supplierName"]!, Dec(print["payment"]!, "balanceAfter")));
        }
        Assert.Equal(2, (int)(await PaymentAsync(paid))["copies"]!);
    }

    // ---- a repeat --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_same_save_again_answers_the_stored_payment_and_a_changed_one_says_so()
    {
        var a = await BillAsync(1000m, null);
        var (key, back) = (Guid.NewGuid(), Guid.NewGuid());
        var first = await DataAsync(await SendPayAsync(1000m, bills: [(a, 1000m, 1000m)], key: key));
        var again = await DataAsync(await SendPayAsync(1000m, bills: [(a, 1000m, 1000m)], key: key)); // the bill is paid by now
        var other = await DataAsync(await SendPayAsync(999m, key: key));
        Assert.Equal((false, true, true), ((bool)first["alreadySaved"]!, (bool)again["alreadySaved"]!, (bool)other["alreadySaved"]!));
        Assert.Equal((false, true), ((bool)again["different"]!, (bool)other["different"]!));
        Assert.Equal((long)first["payment"]!["id"]!, (long)other["payment"]!["id"]!);
        Assert.False((bool)(await DataAsync(await SendCorrectAsync(first["payment"]!, "Twice", back)))["alreadySaved"]!);
        Assert.True((bool)(await DataAsync(await SendCorrectAsync(first["payment"]!, "Twice", back)))["alreadySaved"]!);
        await RefusedAsync(await SendPayAsync(1m, key: Guid.Empty), HttpStatusCode.UnprocessableEntity, MessageCodes.ValidationError);
        var elsewhere = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"SK{_suffix}", "24", NewPrefix()));
        await RefusedAsync(await SendPayAsync(1000m, key: key, token: elsewhere), HttpStatusCode.Conflict, MessageCodes.SupplierKeyOtherBranch);
        await DuesAsync(1000m, (a, 1000m));
    }

    // ---- who, where, which day -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Another_branch_pays_the_same_account_but_opens_and_takes_back_only_its_own()
    {
        var a = await BillAsync(1000m, June(20));
        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"SB{_suffix}", "24", NewPrefix()));
        var paid = await PayAsync(400m, token: other); // on account: it pays the bill of the other branch
        await DuesAsync(600m, (a, 600m));
        await RefusedAsync(await SendCorrectAsync(paid, "x"), HttpStatusCode.NotFound, MessageCodes.NotFound);
        await RefusedAsync(await _shop.SendJsonAsync($"{Url}/payments/{(long)paid["id"]!}", null, _manager, HttpMethod.Get), HttpStatusCode.NotFound, MessageCodes.NotFound);
        await RefusedAsync(await _shop.SendJsonAsync($"{Url}/payments/{(long)paid["id"]!}/print", null, _manager), HttpStatusCode.NotFound, MessageCodes.NotFound);
        Assert.Empty((await ListAsync(new { }))["rows"]!.AsArray());
        // A supplier that belongs to one branch is not paid by another.
        var own = await NewSupplierAsync(branch: _branch);
        await RefusedAsync(await SendPayAsync(1m, supplier: own, token: other, advance: 1m), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierNotFound);
    }

    [Fact]
    public async Task The_indian_day_and_the_financial_year_count()
    {
        await BillAsync(1000m, null);
        _clock.SetUtcNow(new DateTimeOffset(2028, 3, 30, 20, 0, 0, TimeSpan.Zero)); // 01:30 on the 31st in India
        var last = await PayAsync(1m);
        _clock.SetUtcNow(new DateTimeOffset(2028, 3, 31, 20, 0, 0, TimeSpan.Zero)); // the new year has begun there
        var first = await PayAsync(1m);
        Assert.Equal(("2028-03-31", $"{_prefix}/V2728/000001", "2028-04-01", $"{_prefix}/V2829/000001"),
            ((string)last["day"]!, (string)last["paymentNo"]!, (string)first["day"]!, (string)first["paymentNo"]!));
    }

    [Fact]
    public async Task The_supplier_who_is_also_a_customer_has_two_balances_and_an_unsettled_one_stays_a_supplier()
    {
        var both = await NewSupplierAsync("Both Sides", customer: true);
        await BillAsync(1000m, null, both);
        var account = await AccountAsync(supplier: both);
        Assert.Equal((1000m, 0m), (Dec(account, "balance"), Dec(account, "customerBalance")));
        // Beside the customer's account too, but never for a cashier, who opens that page every day.
        async Task<JsonNode> CustomerAsync(string token) => await DataAsync(await _shop.SendJsonAsync($"/api/accounts/{both}", null, token, HttpMethod.Get));
        Assert.Equal((0m, 1000m), (Dec(await CustomerAsync(_manager), "balance"), Dec(await CustomerAsync(_manager), "supplierBalance")));
        Assert.Null((await CustomerAsync(await SignInAsync(RoleLogins.Cashier, _branch)))["supplierBalance"]);
        async Task<HttpResponseMessage> EditAsync(bool active, bool supplier) => await _shop.SendJsonAsync("/api/parties/save", await PartyEditAsync(both, active, supplier), _owner);
        Assert.EndsWith("isActive", Assert.Single(await RefusedAsync(await EditAsync(false, true), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierNotSettled)).Field);
        Assert.EndsWith("isSupplier", Assert.Single(await RefusedAsync(await EditAsync(true, false), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierNotSettled)).Field);
        await PayAsync(1500m, supplier: both, advance: 500m); // an advance holds them just the same
        await RefusedAsync(await EditAsync(false, true), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierNotSettled);
        await BillAsync(500m, null, both);
        await DataAsync(await EditAsync(false, true)); // settled
        await RefusedAsync(await SendPayAsync(1m, supplier: both, advance: 1m), HttpStatusCode.Conflict, MessageCodes.SupplierInactive);
        await RefusedAsync(await OpeningAsync(1m, supplier: both), HttpStatusCode.Conflict, MessageCodes.SupplierInactive);
    }

    /// <summary>Step 1 let such a supplier be deactivated: nothing moves on their account until they are active again.</summary>
    [Fact]
    public async Task An_inactive_supplier_with_a_balance_is_paid_after_being_made_active_again()
    {
        var a = await BillAsync(1000m, null);
        await SqlAsync($"UPDATE core.parties SET is_active = FALSE WHERE id = {_supplier}");
        await RefusedAsync(await SendPayAsync(1000m), HttpStatusCode.Conflict, MessageCodes.SupplierInactive);
        await RefusedAsync(await CancelAsync(a), HttpStatusCode.Conflict, MessageCodes.SupplierInactive);
        Assert.False((bool)(await AccountAsync())["isActive"]!);
        await SqlAsync($"UPDATE core.parties SET is_active = TRUE WHERE id = {_supplier}");
        await PayAsync(1000m);
    }

    // ---- the database itself, as caratflow_app ---------------------------------------------------------------------------

    [Fact]
    public async Task The_app_login_can_change_no_payment_and_invent_no_account_row_or_number()
    {
        var a = await BillAsync(1000m, null);
        await PayAsync(500m, bills: [(a, 500m, 1000m)]);
        await DataAsync(await OpeningAsync(10m));
        foreach (var sql in new[]
        {
            "UPDATE purchase.payment SET amount = 1", "DELETE FROM purchase.payment", "TRUNCATE purchase.payment CASCADE",
            "UPDATE purchase.payment_bill SET amount = 1", "DELETE FROM purchase.payment_print", "UPDATE purchase.opening SET amount = 1",
            "UPDATE purchase.payment_number_series SET last_no = 1", "INSERT INTO purchase.payment_number_series VALUES (1, 2030, 5)", "DELETE FROM purchase.payment_number_series",
            "INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, payment_id, created_at, created_by) SELECT supplier_id, branch_id, business_day, 'PAYMENT', -1, id, NOW(), created_by FROM purchase.payment LIMIT 1",
            "UPDATE purchase.account_entry SET amount = 1", "SELECT purchase.lock_supplier(1, 1)",
        }) await DbRefusesAsync("42501", sql);
        foreach (var sql in new[] { "UPDATE purchase.payment SET amount = 1", "DELETE FROM purchase.payment_bill", "TRUNCATE purchase.payment_print", "DELETE FROM purchase.opening" })
            await DbRefusesAsync("CFB01", sql, owner: true);
    }

    [Fact]
    public async Task The_database_checks_roles_corrections_and_parts_itself()
    {
        var a = await BillAsync(1000m, null);
        var paid = await PayAsync(500m);
        foreach (var login in new[] { RoleLogins.Cashier, RoleLogins.Auditor, RoleLogins.Staff }) await DbRefusesAsync("CFB02", PaymentSql("BANK"), login: login);
        await DbRefusesAsync("CFB02", OpeningSql, login: RoleLogins.Manager);
        await DbRefusesAsync("CFB09", PaymentSql("BANK").Replace(_supplier.ToString(), "0"));
        await DbRefusesAsync("23514", PaymentSql("BANK", reference: "''"));
        await DbRefusesAsync("23514", PaymentSql("CARD"));

        // A correction copies the first payment, whatever the statement says; without a reason it is refused.
        var correct = PaymentSql("CASH", corrects: (long)paid["id"]!, note: "'why'");
        Assert.Equal(("BANK", 500m), await AsAppAsync(conn => conn.QuerySingleAsync<(string, decimal)>(correct + " RETURNING mode, amount")));
        await DbRefusesAsync("23514", PaymentSql("CASH", corrects: (long)paid["id"]!));

        // A part: only a debt of this supplier, no more than it, and only in the payment's own transaction. All parts: no more than paid.
        var entry = await EntryAsync(a);
        var with = "WITH p AS (" + PaymentSql("BANK") + " RETURNING id) SELECT id FROM p";
        async Task PartFailsAsync(long target, decimal amount) => Assert.Equal("CFB09", (await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(async conn =>
        {
            var id = await conn.ExecuteScalarAsync<long>(with);
            await conn.ExecuteAsync("INSERT INTO purchase.payment_bill (payment_id, entry_id, amount) VALUES (@id, @target, @amount)", new { id, target, amount });
            return await conn.ExecuteAsync("SET CONSTRAINTS ALL IMMEDIATE"); // the check of COMMIT, now
        }))).SqlState);
        await PartFailsAsync(await EntryAsync(await BillAsync(1000m, null, await NewSupplierAsync())), 1m);
        await PartFailsAsync(entry, 1000.01m);
        await PartFailsAsync(entry, 5.01m); // PaymentSql pays ₹5
        await DbRefusesAsync("CFB09", $"INSERT INTO purchase.payment_bill (payment_id, entry_id, amount) VALUES ({(long)paid["id"]!}, {entry}, 1)");
        await DuesAsync(500m, (a, 500m));
    }

    /// <summary>Review of 132: the cost of a piece from a bill changes with its net weight, and with nothing else.</summary>
    [Fact]
    public async Task The_cost_of_a_piece_from_a_bill_stays_whatever_else_is_changed()
    {
        var bill = await BillAsync(100000m, null);
        var line = await ScalarAsync<long>($"SELECT id FROM purchase.bill_line WHERE bill_id = {bill}");
        var saved = await _shop.SendJsonAsync("/api/stock/tags/save", new
        {
            header = new { categoryId = _category, purityId = _purity, grossWt = 5m, makingType = "FIXED", makingValue = 100m, purchaseLineId = line },
        }, _manager);
        var tag = (long)(await DataAsync(saved))["tag"]!["id"]!;
        const string back = " RETURNING cost_amount, making_value";
        foreach (var change in new[] { "cost_amount = 1", "cost_amount = 1, making_value = 250", "cost_amount = NULL, net_wt = net_wt" })
            Assert.Equal(50000m, (await AsAppAsync(conn => conn.QuerySingleAsync<(decimal, decimal)>($"UPDATE inventory.tag SET {change} WHERE id = {tag}{back}"))).Item1);
        Assert.Equal(250m, (await AsAppAsync(conn => conn.QuerySingleAsync<(decimal, decimal)>($"UPDATE inventory.tag SET cost_amount = 1, making_value = 250 WHERE id = {tag}{back}"))).Item2);
        // Another weight: worked out again, whatever was typed. A piece of no bill: its cost is the shop's to change.
        Assert.Equal(40000m, (await AsAppAsync(conn => conn.QuerySingleAsync<(decimal, decimal)>($"UPDATE inventory.tag SET cost_amount = 1, gross_wt = 4, net_wt = 4, fine_wt = 3.664 WHERE id = {tag}{back}"))).Item1);
        var free = await NewTagAsync(5m);
        Assert.Equal(7m, (await AsAppAsync(conn => conn.QuerySingleAsync<(decimal, decimal)>($"UPDATE inventory.tag SET cost_amount = 7 WHERE id = {free}{back}"))).Item1);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private async Task<JsonNode> ListAsync(object request, string? token = null) => await DataAsync(await _shop.SendJsonAsync($"{Url}/payments/list", request, token ?? _manager));

    private async Task<JsonNode> PaymentAsync(JsonNode payment) =>
        await DataAsync(await _shop.SendJsonAsync($"{Url}/payments/{(long)payment["id"]!}", null, _manager, HttpMethod.Get));

    /// <summary>The party as the screen has it, with two flags changed.</summary>
    private async Task<object> PartyEditAsync(long id, bool active, bool supplier)
    {
        var p = (await DataAsync(await _shop.SendJsonAsync($"/api/parties/{id}", null, _owner, HttpMethod.Get))).AsObject();
        p["isActive"] = active;
        p["isSupplier"] = supplier;
        return new { add = Array.Empty<object>(), update = new[] { p }, delete = Array.Empty<object>() };
    }

    private string PaymentSql(string mode, string reference = "'R'", string chequeDate = "NULL", long? corrects = null, string note = "NULL") =>
        "INSERT INTO purchase.payment (branch_id, save_key, business_day, supplier_id, mode, amount, reference, cheque_date, corrects_id, note) "
        + $"VALUES ({_branch}, gen_random_uuid(), '2027-06-10', {_supplier}, '{mode}', 5, {reference}, {chequeDate}, {corrects?.ToString() ?? "NULL"}, {note})";

    private string OpeningSql =>
        $"INSERT INTO purchase.opening (supplier_id, branch_id, save_key, business_day, stood_on, amount) VALUES ({_supplier}, {_branch}, gen_random_uuid(), '2027-06-10', '2027-06-01', 5)";

    private async Task SqlAsync(string sql)
    {
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync(sql);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.ExecuteScalarAsync<T>(sql))!;
    }

    /// <summary>One statement as the API's own login and a user of this shop; always rolled back.</summary>
    private async Task<T> AsAppAsync<T>(Func<NpgsqlConnection, Task<T>> run, string login = RoleLogins.Owner, bool owner = false)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', (SELECT id FROM core.users WHERE lower(username) = lower(@login)), true)", new { login }, tx);
        return await run(conn);
    }

    private async Task DbRefusesAsync(string state, string sql, bool owner = false, string login = RoleLogins.Owner)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(conn => conn.ExecuteAsync(sql), login, owner));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }
}
