using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Migration 116: voiding a POSTED bill (D6, D18 "Void"). Every call runs the API as caratflow_app, and the database
/// guards are tried as caratflow_app too (<see cref="PostgresFixture.OpenAppClient"/>); the owner login only prepares
/// data, reads rows, and (once, in a rolled-back transaction) re-runs attach_posted_guard.
/// </summary>
public sealed partial class InvoicePostTests
{
    private static readonly DateOnly TodayIst = DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));

    // ---- the void itself -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_void_returns_the_pieces_records_the_refunds_and_the_piece_sells_again()
    {
        var (a, b) = (await NewTagAsync(2m), await NewTagAsync(3m));
        var posted = (await PostOkAsync(await PaidDraftAsync([a, b], cash: 1000m)))["bill"]!;
        var refunds = RefundsLike(posted);

        var voided = await VoidOkAsync(posted, "Wrong customer", refunds);

        Assert.False((bool)voided["alreadyVoided"]!);
        var bill = voided["bill"]!;
        Assert.Equal(("VOID", (string)posted["invoiceNo"]!), ((string)bill["status"]!, (string)bill["invoiceNo"]!)); // the number stays used
        var info = bill["void"]!;
        Assert.Equal(("Wrong customer", Client.UserId), ((string)info["reason"]!, (string)info["voidedBy"]!));
        Assert.Equal(Client.UserId, (string)bill["postedBy"]!); // still the poster, never the voider
        Assert.Equal(
            [("CASH", 1000m, null, TodayIst), ("CARD", Net(posted) - 1000m, null, TodayIst)],
            info["refunds"]!.AsArray().Select(r => ((string)r!["mode"]!, (decimal)r["amount"]!, (string?)r["reference"], DateOnly.Parse((string)r["refundedOn"]!))));
        Assert.Equal(("IN_STOCK", 3), await TagAsync(a)); // entered 1, sold 2, back 3
        Assert.Equal(("IN_STOCK", 3), await TagAsync(b));
        Assert.Equal([(MovementTypes.Sale, Id(posted)), (MovementTypes.SaleVoid, Id(posted))], await MovementsAsync(a));

        // The piece sells again on a new bill (its scan sees row_version 3); the voided bill can't change any more.
        var again = await PaidDraftOfVersionAsync(a, 3);
        Assert.Equal("POSTED", (string)(await PostOkAsync(again))["bill"]!["status"]!);
        await using var conn = Db.OpenAppClient(Client);
        await AssertDbRefusedAsync(conn, "CFP01", "UPDATE sales.invoice SET cust_name = 'Other' WHERE id = @id", new { id = Id(posted) });
    }

    [Fact]
    public async Task The_refunds_must_equal_what_was_paid_to_the_paisa_and_nothing_changes_otherwise()
    {
        var tag = await NewTagAsync(2m);
        var posted = (await PostOkAsync(await PaidDraftAsync(tag)))["bill"]!;
        var shortBy = new[] { new { mode = "CARD", amount = Net(posted) - 0.01m, reference = (string?)null } };

        var message = await AssertRefusedAsync(await SendVoidAsync(posted, "Typo", shortBy), HttpStatusCode.UnprocessableEntity, MessageCodes.VoidRefundMismatch);
        Assert.Equal(("refunds", Net(posted), Net(posted) - 0.01m), (message.Field, Param(message, "paid"), Param(message, "refunded")));
        await AssertNotVoidedAsync(posted, tag);

        // Any mode may give it back, split any way.
        var split = new object[] { new { mode = "CASH", amount = 100m }, new { mode = "UPI", amount = Net(posted) - 100m, reference = "UTR 4471" } };
        await VoidOkAsync(posted, "Typo", split);
    }

    [Fact]
    public async Task A_void_needs_a_reason_rights_this_branch_and_a_posted_bill()
    {
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        await AssertRefusedAsync(await SendVoidAsync(draft, "Draft", []), HttpStatusCode.Conflict, MessageCodes.InvoiceVoidNotPosted);

        var posted = (await PostOkAsync(draft))["bill"]!;
        var refunds = RefundsLike(posted);
        var reason = await AssertRefusedAsync(await SendVoidAsync(posted, "  ", refunds), HttpStatusCode.UnprocessableEntity, MessageCodes.VoidReasonRequired);
        Assert.Equal("reason", reason.Field);

        var auditor = await SignInAsync(RoleLogins.Auditor, _branch); // sales.view, not sales.void
        Assert.Equal(HttpStatusCode.Forbidden, (await SendVoidAsync(posted, "No", refunds, auditor)).StatusCode);
        var other = await SignInAsync(RoleLogins.Owner, Client.HomeBranchId); // even the owner, at another branch
        await AssertRefusedAsync(await SendVoidAsync(posted, "No", refunds, other), HttpStatusCode.NotFound, MessageCodes.NotFound);
        await AssertRefusedAsync(await SendVoidAsync(posted, "Old version", refunds, rowVersion: Version(posted) - 1),
            HttpStatusCode.Conflict, MessageCodes.ConcurrencyConflict);
        await AssertNotVoidedAsync(posted, tag);

        // A manager may (sales.void: OWNER, ADMIN, MANAGER, CASHIER).
        await VoidOkAsync(posted, "Manager", refunds, await SignInAsync(RoleLogins.Manager, _branch));
    }

    // ---- a repeat: never a second refund ------------------------------------------------------------------------------

    [Fact]
    public async Task The_same_void_again_is_already_voided_and_any_other_is_a_loud_stop()
    {
        var posted = (await PostOkAsync(await PaidDraftAsync([await NewTagAsync(2m)], cash: 500m)))["bill"]!;
        var refunds = RefundsLike(posted);
        var first = await VoidOkAsync(posted, "Duplicate", refunds);

        // The lost answer repeated: same user, reason and refunds (and the old row version) → the stored void.
        var again = await VoidOkAsync(posted, "Duplicate", refunds);
        Assert.True((bool)again["alreadyVoided"]!);
        Assert.True(JsonNode.DeepEquals(first["bill"], again["bill"]));
        Assert.Equal(2, await RefundCountAsync(Id(posted)));

        // Someone else, or other refunds: the money may have gone back already. Never a success.
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        var stop = await AssertRefusedAsync(await SendVoidAsync(posted, "Duplicate", refunds, manager), HttpStatusCode.Conflict, MessageCodes.InvoiceAlreadyVoided);
        Assert.Contains(Client.UserId, stop.Text);
        Assert.Contains("CASH ₹500.00", stop.Text);
        Assert.Contains("Do not give money back again", stop.Text);
        var otherRefunds = new[] { new { mode = "CASH", amount = Net(posted), reference = (string?)null } };
        await AssertRefusedAsync(await SendVoidAsync(posted, "Duplicate", otherRefunds), HttpStatusCode.Conflict, MessageCodes.InvoiceAlreadyVoided);
        await AssertRefusedAsync(await SendVoidAsync(posted, "Another reason", refunds), HttpStatusCode.Conflict, MessageCodes.InvoiceAlreadyVoided);
        Assert.Equal(2, await RefundCountAsync(Id(posted)));
    }

    /// <summary>Both counters are proven to wait on the bill row before the test lets go: one void, one repeat.</summary>
    [Fact]
    public async Task Two_voids_at_once_give_one_set_of_refunds()
    {
        var posted = (await PostOkAsync(await PaidDraftAsync([await NewTagAsync(2m)], cash: 500m)))["bill"]!;
        var refunds = RefundsLike(posted);

        var responses = await PostWhileLockedAsync(BillLock, Id(posted),
            () => SendVoidAsync(posted, "Twice", refunds), () => SendVoidAsync(posted, "Twice", refunds));

        var (first, second) = (await DataAsync(responses[0]), await DataAsync(responses[1]));
        Assert.Equal((false, true), ((bool)first["alreadyVoided"]!, (bool)second["alreadyVoided"]!));
        Assert.Equal(2, await RefundCountAsync(Id(posted)));
    }

    [Fact]
    public async Task A_print_and_a_void_at_once_both_finish_and_the_copy_is_counted()
    {
        var posted = (await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m))))["bill"]!;
        var manager = await SignInAsync(RoleLogins.Manager, _branch);

        var responses = await PostWhileLockedAsync(BillLock, Id(posted),
            () => SendPrintAsync(Id(posted)), () => SendVoidAsync(posted, "Printed", RefundsLike(posted), manager));

        var print = await DataAsync(responses[0]);
        await DataAsync(responses[1]);
        Assert.Equal((1, "POSTED"), ((int)print["copyNo"]!, (string)print["bill"]!["status"]!)); // printed before the void
        Assert.Equal("VOID", (string)(await PrintOkAsync(Id(posted)))["bill"]!["status"]!); // the next copy is the VOID one
    }

    /// <summary>The old bill's void can never take back a piece sold again on a new bill.</summary>
    [Fact]
    public async Task Voiding_the_old_bill_again_after_the_piece_was_resold_leaves_the_new_sale_alone()
    {
        var tag = await NewTagAsync(2m);
        var old = (await PostOkAsync(await PaidDraftAsync(tag)))["bill"]!;
        await VoidOkAsync(old, "Resold", RefundsLike(old));
        var resold = (await PostOkAsync(await PaidDraftOfVersionAsync(tag, 3)))["bill"]!;

        Assert.True((bool)(await VoidOkAsync(old, "Resold", RefundsLike(old)))["alreadyVoided"]!);
        Assert.Equal(("SOLD", 4), await TagAsync(tag));

        // Nor can SQL: the tag's latest sale is the new, POSTED bill.
        await using var conn = Db.OpenAppClient(Client);
        await AssertDbRefusedAsync(conn, "CFS01", "UPDATE inventory.tag SET status = 'IN_STOCK' WHERE id = @tag", new { tag });
        Assert.Equal("POSTED", (string)(await GetAsync(Id(resold)))["status"]!);
    }

    [Fact]
    public async Task A_returning_huid_already_on_another_piece_in_stock_is_named_and_nothing_changes()
    {
        var tag = await NewTagAsync(2m);
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@tag, @Huid)", new { tag, Huid = $"V{_suffix[..5]}" });
        var posted = (await PostOkAsync(await PaidDraftAsync(tag)))["bill"]!;
        var copy = await NewTagAsync(2m); // the HUID moved to a new tag meanwhile (allowed: the sold one is out of stock)
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@copy, @Huid)", new { copy, Huid = $"V{_suffix[..5]}" });

        var message = await AssertRefusedAsync(await SendVoidAsync(posted, "Clash", RefundsLike(posted)), HttpStatusCode.Conflict, MessageCodes.VoidHuidInStock);
        Assert.Contains($"V{_suffix[..5]}", message.Text);
        Assert.Contains(await TagNoAsync(copy), message.Text);
        await AssertNotVoidedAsync(posted, tag);
    }

    // ---- old gold and a bill of 0 -----------------------------------------------------------------------------------------

    /// <summary>Old gold worth exactly the bill: nothing paid, so no refund rows, but the old gold must be confirmed.</summary>
    [Fact]
    public async Task A_bill_paid_with_old_gold_only_is_voided_without_refunds_once_the_gold_is_confirmed()
    {
        await NewRateAsync(await FineGoldAsync(), 12463m, 12463m); // 1 g fine = the bill's 12,463
        var tag = await NewTagAsync(2m);
        var draft = await SaveAsync(new
        {
            lines = new[] { new { tagId = tag, tagRowVersion = 1 } },
            oldGold = new[] { new { description = "Old ring", metalType = "GOLD", grossWt = 1m, touchPercent = 100m } },
        });
        var posted = (await PostOkAsync(draft))["bill"]!;
        Assert.Equal((0m, 12463m), ((decimal)posted["totals"]!["paidTotal"]!, (decimal)posted["totals"]!["oldGoldTotal"]!));

        var message = await AssertRefusedAsync(await SendVoidAsync(posted, "Gold", []), HttpStatusCode.UnprocessableEntity, MessageCodes.VoidOldGoldNotConfirmed);
        Assert.Equal("oldGoldReturned", message.Field);
        await AssertNotVoidedAsync(posted, tag);

        var bill = (await VoidOkAsync(posted, "Gold", [], oldGoldReturned: true))["bill"]!;
        Assert.Empty(bill["void"]!["refunds"]!.AsArray());
        Assert.True((bool)bill["void"]!["oldGoldReturned"]!);
        Assert.Equal(0, await RefundCountAsync(Id(posted)));
    }

    // ---- the database guards, as caratflow_app ----------------------------------------------------------------------------

    [Fact]
    public async Task The_database_refuses_refunds_and_returns_without_a_void()
    {
        var tag = await NewTagAsync(2m);
        var posted = (await PostOkAsync(await PaidDraftAsync(tag)))["bill"]!;
        await using var conn = Db.OpenAppClient(Client);
        const string Refund = "INSERT INTO sales.invoice_refund (invoice_id, line_no, mode, amount, refunded_on) VALUES (@id, @line, 'CASH', 1, CURRENT_DATE)";

        await AssertDbRefusedAsync(conn, "CFV06", Refund, new { id = Id(posted), line = 1 }); // a POSTED bill
        await AssertDbRefusedAsync(conn, "CFS01", "UPDATE inventory.tag SET status = 'IN_STOCK' WHERE id = @tag", new { tag });
        // A void without its refunds and pieces fails at COMMIT.
        await AssertDbRefusedAsync(conn, "CFV07", "UPDATE sales.invoice SET status = 'VOID', void_reason = 'SQL' WHERE id = @id", new { id = Id(posted) });
        // AUDITOR may never void, whatever the API says.
        await AssertDbRefusedAsync(conn, "CFP04", "UPDATE sales.invoice SET status = 'VOID', void_reason = 'SQL' WHERE id = @id", new { id = Id(posted) },
            user: await AuditorIdAsync());
        await AssertNotVoidedAsync(posted, tag);

        // After the void, a refund added later by another transaction is refused, and the stored ones never change.
        await VoidOkAsync(posted, "Then SQL", RefundsLike(posted));
        await AssertDbRefusedAsync(conn, "CFV06", Refund, new { id = Id(posted), line = 2 });
        await AssertDbRefusedAsync(conn, "42501", "UPDATE sales.invoice_refund SET amount = 1 WHERE invoice_id = @id", new { id = Id(posted) }); // D17 REVOKE
        await using var owner = Db.OpenClient(Client);
        await AssertDbRefusedAsync(owner, "CFV05", "DELETE FROM sales.invoice_refund WHERE invoice_id = @id", new { id = Id(posted) });
        Assert.Equal(1, await RefundCountAsync(Id(posted)));
    }

    /// <summary>
    /// SAFE FALLBACK (116 step 1): re-running core.attach_posted_guard('sales.invoice') drops the role argument, so a
    /// cashier's void is refused as owner-only (CFP03). In a transaction that is rolled back: the DDL is undone too.
    /// </summary>
    [Fact]
    public async Task Attaching_the_posted_guard_again_falls_back_to_owner_only()
    {
        var posted = (await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m))))["bill"]!;
        await using var owner = Db.OpenClient(Client);
        await owner.OpenAsync();
        await using (var tx = await owner.BeginTransactionAsync())
        {
            await owner.ExecuteAsync("CALL core.attach_posted_guard('sales.invoice')", transaction: tx);
            await owner.ExecuteAsync("SELECT set_config('app.current_user_id', @u, true)", new { u = Client.UserId }, tx);
            var error = await Assert.ThrowsAsync<PostgresException>(() => owner.ExecuteAsync(
                "UPDATE sales.invoice SET status = 'VOID', void_reason = 'x' WHERE id = @id", new { id = Id(posted) }, tx));
            Assert.Equal("CFP03", error.SqlState);
            await tx.RollbackAsync();
        }
        Assert.Equal(1, await owner.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM pg_trigger WHERE tgname = 'trg_posted_guard' AND tgrelid = 'sales.invoice'::regclass AND tgnargs = 1"));
    }

    // ---- the posted bills list and the cash limit --------------------------------------------------------------------------

    /// <summary>Yesterday's bill voided today: yesterday's strip keeps its payment, today's has the refund and the void.</summary>
    [Fact]
    public async Task Yesterdays_bill_voided_today_shows_on_both_days_strips()
    {
        var at = DateTimeOffset.UtcNow.AddDays(-1);
        await NewRateAsync(_purity, 6000m, 5900m, at.AddHours(-1));
        await using var app = Db.CreateClockedApp(new FakeTimeProvider(at));
        var http = app.CreateClient();
        var posted = (await PostOkAsync(await PaidDraftAsync([await NewTagAsync(2m)], http: http), http: http))["bill"]!;
        var yesterday = (string)posted["invoiceDate"]!;
        await VoidOkAsync(posted, "Yesterday", RefundsLike(posted));

        var then = await ListAsync(new { from = yesterday, to = yesterday });
        Assert.Equal((0, 0), ((int)then["sums"]!["bills"]!, (int)then["sums"]!["voided"]!));
        Assert.Equal([("CARD", Net(posted))], Modes(then["sums"]!["received"]!)); // received that day, voided later
        Assert.Empty(Modes(then["sums"]!["refunded"]!));
        Assert.Equal([Id(posted)], ListIds(then)); // listed on its own date, as VOID

        var today = await ListAsync(new { });
        Assert.Equal((0, 1), ((int)today["sums"]!["bills"]!, (int)today["sums"]!["voided"]!));
        Assert.Empty(Modes(today["sums"]!["received"]!));
        Assert.Equal([("CARD", Net(posted))], Modes(today["sums"]!["refunded"]!));
        Assert.Equal([("CARD", -Net(posted))], Modes(today["sums"]!["drawer"]!));
        Assert.Equal([Id(posted)], ListIds(await ListAsync(new { status = "VOID" }))); // the VOID filter: the day of the void
        Assert.Empty(ListIds(await ListAsync(new { status = "VOID", from = yesterday, to = yesterday })));
    }

    [Fact]
    public async Task The_list_shows_the_void_and_the_owners_two_signals()
    {
        var mine = (await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m))))["bill"]!;
        await PrintOkAsync(Id(mine));
        await PrintOkAsync(Id(mine));
        await VoidOkAsync(mine, "Own bill", RefundsLike(mine));
        var theirs = (await PostOkAsync(await PaidDraftAsync(await NewTagAsync(3m))))["bill"]!;
        await VoidOkAsync(theirs, "Manager", RefundsLike(theirs), await SignInAsync(RoleLogins.Manager, _branch));

        var rows = Rows(await ListAsync(new { status = "VOID" })).ToDictionary(r => (long)r["id"]!);
        var own = rows[Id(mine)];
        Assert.Equal(("Own bill", Client.UserId, Client.UserId, 2, true),
            ((string)own["voidReason"]!, (string)own["voidedBy"]!, (string)own["postedBy"]!, (int)own["copiesBeforeVoid"]!, (bool)own["voidedByPoster"]!));
        Assert.NotNull(own["voidedAt"]);
        var other = rows[Id(theirs)];
        Assert.Equal((0, false), ((int)other["copiesBeforeVoid"]!, (bool)other["voidedByPoster"]!));
        Assert.NotEqual((string)other["postedBy"]!, (string)other["voidedBy"]!);
    }

    /// <summary>
    /// Section 186 per person per day: cash returned that day by a void comes off the cash received, per bill at most what
    /// that bill took in cash (ASSUMPTION, CA question 12). A cash refund of a UPI bill must not open room for more cash.
    /// </summary>
    [Fact]
    public async Task Cash_returned_by_a_void_the_same_day_comes_off_but_never_more_than_the_bill_took_in_cash()
    {
        var phone = NewPhone('5');
        var party = await NewPartyAsync("24", null, pan: true, phone: phone);
        var buyer = new { partyId = party };

        // Cash 1,50,000, voided with the cash given back: another 1,50,000 in cash is allowed.
        var first = (await PostOkAsync(await DraftPaidAsync(await NewTagAsync(25m), buyer, ("CASH", 150000m, null))))["bill"]!;
        await VoidOkAsync(first, "Cash back", RefundsLike(first));
        await PostOkAsync(await DraftPaidAsync(await NewTagAsync(25m), buyer, ("CASH", 150000m, null)));

        // Someone else: UPI 1,50,000 voided with the money given back in CASH. Then 2,00,000 in cash is still refused.
        var other = new { partyId = await NewPartyAsync("24", null, pan: true, phone: NewPhone('4')) };
        var upi = (await PostOkAsync(await DraftPaidAsync(await NewTagAsync(25m), other, ("UPI", 150000m, "UTR 1"))))["bill"]!;
        await VoidOkAsync(upi, "UPI back as cash",
            [new { mode = "CASH", amount = 150000m }, new { mode = "CARD", amount = Net(upi) - 150000m }]);
        var big = await DraftPaidAsync(await NewTagAsync(35m), other, ("CASH", 200000m, null));
        var message = await AssertRefusedAsync(await PostAsync(big), HttpStatusCode.UnprocessableEntity, MessageCodes.CashLimitReached);
        Assert.Equal(0m, Param(message, "earlier"));
    }

    /// <summary>01:30 IST is 20:00 UTC the day before: the refund is dated the Indian day.</summary>
    [Fact]
    public async Task A_void_at_20_00_utc_is_refunded_on_the_next_indian_day()
    {
        var evening = new DateTimeOffset(TodayIst.ToDateTime(new TimeOnly(1, 30)), TimeSpan.FromMinutes(330)).ToUniversalTime();
        Assert.Equal(20, evening.Hour);
        await NewRateAsync(_purity, 6000m, 5900m, evening.AddHours(-1));
        await using var app = Db.CreateClockedApp(new FakeTimeProvider(evening));
        var http = app.CreateClient();
        var posted = (await PostOkAsync(await PaidDraftAsync([await NewTagAsync(2m)], http: http), http: http))["bill"]!;

        var bill = (await DataAsync(await SendVoidAsync(posted, "Night", RefundsLike(posted), http: http)))["bill"]!;

        Assert.Equal(TodayIst.ToString("yyyy-MM-dd"), (string)bill["void"]!["refunds"]![0]!["refundedOn"]!);
    }

    [Fact]
    public async Task Every_movement_type_has_a_text()
    {
        var types = typeof(MovementTypes).GetFields().Where(f => f.IsLiteral).Select(f => "MOVEMENT_" + (string)f.GetRawConstantValue()!).ToArray();
        await using var conn = Db.OpenControl();
        var texts = await conn.QueryAsync<string>(
            "SELECT message_code FROM core.app_message_translations WHERE lang_code = 'en' AND message_code = ANY(@types)", new { types });
        Assert.Equal(types.Order(), texts.Order());
        Assert.Contains("MOVEMENT_SALE_VOID", types);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------------

    private const string BillLock = "SELECT 1 FROM sales.invoice WHERE id = @id FOR UPDATE";

    private static decimal Net(JsonNode bill) => (decimal)bill["totals"]!["netPayable"]!;

    /// <summary>The bill's payments as refunds: same mode and amount, the refund's own reference for UPI/BANK/CHEQUE.</summary>
    private static object[] RefundsLike(JsonNode bill) =>
        bill["payments"]!.AsArray().Select(p => (object)new
        {
            mode = (string)p!["mode"]!, amount = (decimal)p["amount"]!,
            reference = (string)p["mode"]! is "UPI" or "BANK" or "CHEQUE" ? "REFUND 1" : null,
        }).ToArray();

    private Task<HttpResponseMessage> SendVoidAsync(JsonNode bill, string reason, object[] refunds, string? token = null, int? rowVersion = null,
        bool oldGoldReturned = false, HttpClient? http = null) =>
        (http ?? _http).SendJsonAsync($"{Base}/{Id(bill)}/void",
            new { rowVersion = rowVersion ?? Version(bill), reason, refunds, oldGoldReturned }, token ?? _token);

    private async Task<JsonNode> VoidOkAsync(JsonNode bill, string reason, object[] refunds, string? token = null, bool oldGoldReturned = false) =>
        await DataAsync(await SendVoidAsync(bill, reason, refunds, token, oldGoldReturned: oldGoldReturned));

    /// <summary>A draft of one tag that came back from a void (its row version is no longer 1), paid by card.</summary>
    private async Task<JsonNode> PaidDraftOfVersionAsync(long tag, int version)
    {
        var lines = new[] { new { tagId = tag, tagRowVersion = version } };
        var net = (decimal)(await OkAsync("calculate", new { lines }))["bill"]!["totals"]!["netPayable"]!;
        return await SaveAsync(new { lines, payments = new[] { new { mode = "CARD", amount = net } } });
    }

    /// <summary>A draft of one tag paid with <paramref name="payment"/>, and the rest by card.</summary>
    private async Task<JsonNode> DraftPaidAsync(long tag, object buyer, (string Mode, decimal Amount, string? Reference) payment)
    {
        var body = JsonSerializer.SerializeToNode(buyer, JsonSerializerOptions.Web)!;
        body["lines"] = JsonSerializer.SerializeToNode(new[] { new { tagId = tag, tagRowVersion = 1 } });
        var net = (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new object[]
        {
            new { mode = payment.Mode, amount = payment.Amount, reference = payment.Reference },
            new { mode = "CARD", amount = net - payment.Amount },
        });
        return await SaveAsync(body);
    }

    private async Task AssertNotVoidedAsync(JsonNode posted, long tag)
    {
        var now = await GetAsync(Id(posted));
        Assert.Equal(("POSTED", Version(posted)), ((string)now["status"]!, Version(now)));
        Assert.Equal("SOLD", (await TagAsync(tag)).Status);
        Assert.Equal(0, await RefundCountAsync(Id(posted)));
    }

    /// <summary>Runs <paramref name="sql"/> in its own transaction as the given user, and expects it refused with <paramref name="state"/>.</summary>
    private async Task AssertDbRefusedAsync(NpgsqlConnection conn, string state, string sql, object args, string? user = null)
    {
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @u, true)", new { u = user ?? Client.UserId }, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await conn.ExecuteAsync(sql, args, tx);
            await tx.CommitAsync(); // a deferred check fails here
        });
        Assert.Equal(state, error.SqlState);
    }

    private async Task<string> AuditorIdAsync()
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<string>("SELECT id FROM core.users WHERE role = 'AUDITOR' AND is_active LIMIT 1") ?? "";
    }

    private async Task<int> RefundCountAsync(long id)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM sales.invoice_refund WHERE invoice_id = @id", new { id });
    }

    private async Task<List<(string, long)>> MovementsAsync(long tag)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.QueryAsync<(string, long)>(
            "SELECT movement_type, ref_doc_id FROM inventory.stock_movement WHERE tag_id = @tag AND ref_doc_id IS NOT NULL ORDER BY id", new { tag })).AsList();
    }

    private async Task<string> TagNoAsync(long tag)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @tag", new { tag }) ?? "";
    }

    private async Task<JsonNode> ListAsync(object body) => await DataAsync(await _http.SendJsonAsync($"{Base}/list", body, _token));
    private static List<JsonNode> Rows(JsonNode list) => list["rows"]!.AsArray().Select(r => r!).ToList();
    private static List<long> ListIds(JsonNode list) => Rows(list).Select(r => (long)r["id"]!).ToList();
    private static List<(string, decimal)> Modes(JsonNode sums) => sums.AsArray().Select(m => ((string)m!["mode"]!, (decimal)m["amount"]!)).ToList();
}
