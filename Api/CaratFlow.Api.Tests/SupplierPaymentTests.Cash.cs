using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// The day close with cash paid to suppliers (D21, D27): what is expected in the drawer, and what a cashier learns. The drawer starts
/// with ₹50,000 of opening money.
/// </summary>
public sealed partial class SupplierPaymentTests
{
    [Fact]
    public async Task Cash_paid_before_the_count_is_expected_out_of_the_drawer_and_nothing_else_is()
    {
        await OpenDrawerAsync();
        await PayAsync(12000m, "CASH", cashDayTotal: 12000m);
        foreach (var mode in new[] { "UPI", "BANK" }) await PayAsync(3000m, mode);
        await PayAsync(3000m, "CHEQUE", chequeDate: "2027-06-10");

        // Before the count the cashier is told how many, and nothing that gives away the expected amount or the supplier.
        var before = await DayStateAsync(10);
        Assert.Equal((1, 0, 0, 0), Counts(before));
        Assert.Null(before["latestCount"]);
        AssertBlind(before, "12000");

        var count = await CountAsync(38000m, 10);
        var k = count["count"]!;
        Assert.Equal((50000m, 12000m, 0m, 38000m, 0m), (Dec(k, "otherIn"), Dec(k, "suppliersOut"), Dec(k, "suppliersIn"), Dec(k, "expected"), Dec(k, "difference")));
        // Paid from the bank account: on no slip of the counter's machines.
        Assert.Equal((0m, 0m, 0m, 0m), (Dec(k, "cardTotal"), Dec(k, "upiTotal"), Dec(k, "bankTotal"), Dec(k, "chequeTotal")));
        AssertBlind(count);

        // The bills list's strip is what customers brought, as before; the count's own parts still agree with it.
        var strip = (await DataAsync(await _shop.SendJsonAsync($"{Base}/list", new { }, _manager)))["sums"]!;
        Assert.DoesNotContain(strip["drawer"]!.AsArray(), m => Dec(m!, "amount") != 0m);
        Assert.Equal(0m, Dec(k, "billsCash") - Dec(k, "refundsCash") + Dec(k, "receiptsIn") - Dec(k, "receiptsOut"));
        await CloseAsync(count);
    }

    [Fact]
    public async Task Paid_after_the_count_it_is_told_then_late_cash_and_taken_back_the_next_day_it_comes_in_again()
    {
        await OpenDrawerAsync();
        var count = await CountAsync(50000m, 10);
        At(10, 20);
        var late = await PayAsync(8000m, "CASH");
        var seen = (await DayStateAsync(10))["latestCount"]!;
        Assert.Equal(1, (int)seen["sinceCount"]!["suppliers"]!);
        var after = Assert.Single(seen["suppliersAfterFirstCount"]!.AsArray())!;
        Assert.Equal((-8000m, 0L, true), (Dec(after, "amount"), (long)after["id"]!, after["paymentNo"] is null));
        AssertBlind(seen);
        await CloseAsync(count);
        // Paid and taken back after the closing: on the closed day's page both say so. Together they move nothing.
        At(10, 21);
        await CorrectAsync(await PayAsync(300m, "CASH"), "Typed twice");

        // The 11th: that money left after the last closing's count, so it is announced; then it is taken back and another one paid.
        At(11, 10);
        await CorrectAsync(late, "Never collected");
        await PayAsync(500m, "CASH");
        Assert.Equal((3, 2, 0, 0), Counts(await DayStateAsync(11)));
        var next = (await CountAsync(49500m, 11))["count"]!;
        Assert.Equal((50000m, -8000m, 500m, 8000m, 0m),
            (Dec(next, "opening"), Dec(next, "late"), Dec(next, "suppliersOut"), Dec(next, "suppliersIn"), Dec(next, "difference")));

        // The day's page (cash.view) names the payment, and the list of days counts it as entered after the first count.
        var report = await DataAsync(await _shop.SendJsonAsync("/api/cash/days/2027-06-10", null, _manager, HttpMethod.Get));
        var rows = report["suppliers"]!.AsArray();
        Assert.Equal(((string)late["paymentNo"]!, 1), ((string)rows[0]!["paymentNo"]!, (int)report["row"]!["entriesAfterFirstCount"]!));
        Assert.Equal([(true, false), (false, true), (false, true)], rows.Select(r => ((bool)r!["afterFirstCount"]!, (bool)r["afterClosing"]!)));
        AssertBlind(report, number: false);
    }

    [Fact]
    public async Task A_closing_of_several_days_tells_all_of_them_and_yesterdays_closing_names_todays_apart()
    {
        await OpenDrawerAsync();
        var first = await PayAsync(1000m, "CASH");
        At(11, 10);
        await PayAsync(2000m, "CASH");
        At(12, 10);
        await CorrectAsync(first, "Typed twice");
        Assert.Equal((2, 1, 0, 0), Counts(await DayStateAsync(12)));  // since the 10th: two paid, one of them taken back
        Assert.Equal((2, 0, 0, 1), Counts(await DayStateAsync(11)));  // closing yesterday: today's is not part of it
        var count = await CountAsync(47000m, 11);
        Assert.Equal((3000m, 0m, 0m), (Dec(count["count"]!, "suppliersOut"), Dec(count["count"]!, "suppliersIn"), Dec(count["count"]!, "difference")));
        await CloseAsync(count);
        Assert.Equal(0m, Dec((await CountAsync(48000m, 12))["count"]!, "difference"));
    }

    [Fact]
    public async Task A_count_waits_for_a_payment_that_is_being_saved_and_then_sees_it()
    {
        await OpenDrawerAsync();
        await using var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.SecondUserId }, tx);
        await conn.ExecuteAsync(PaymentSql("CASH"), transaction: tx);
        var counting = CountAsync(49995m, 10);
        await using (var monitor = Db.OpenClient(Client))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (await monitor.ExecuteScalarAsync<int>("SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < 1)
            {
                Assert.False(counting.IsCompleted, "It counted without waiting.");
                await Task.Delay(10, timeout.Token);
            }
        }
        await tx.CommitAsync();
        Assert.Equal((5m, 0m), (Dec((await counting)["count"]!, "suppliersOut"), Dec((await counting)["count"]!, "difference")));
    }

    /// <summary>
    /// The release before this one on this schema: its INSERT names no supplier columns. It expects ₹12,000 too much, so the drawer looks
    /// short; this version's next closing takes the ₹12,000 off as late cash, so it looks over by the same sum. Nothing is lost (D27).
    /// </summary>
    [Fact]
    public async Task A_day_closed_by_the_previous_version_is_short_by_the_payment_and_the_next_one_over_by_it()
    {
        await OpenDrawerAsync();
        await PayAsync(12000m, "CASH", cashDayTotal: 12000m);
        await using (var conn = Db.OpenAppClient(Client))
        {
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.UserId }, tx);
            await conn.ExecuteAsync("""
                INSERT INTO cash.count (branch_id, business_day, count_no, count_key, notes_500, notes_200, notes_100, notes_50, notes_20, notes_10, coins,
                                        prev_closing_id, from_day, opening, late, bills_cash, refunds_cash, receipts_in, receipts_out, other_in, other_out, expected,
                                        bills_seen, refunds_seen, receipts_seen, entries_seen, card_total, upi_total, bank_total, cheque_total)
                VALUES (@_branch, '2027-06-10', 1, gen_random_uuid(), 76, 0, 0, 0, 0, 0, 0, NULL, '2027-06-10', 0, 0, 0, 0, 0, 0, 50000, 0, 50000, 0, 0, 0, 1, 0, 0, 0, 0)
                """, new { _branch }, tx);
            await tx.CommitAsync();
        }
        var old = (await DayStateAsync(10))["latestCount"]!;
        Assert.Equal((-12000m, 1), (Dec(old["count"]!, "difference"), (int)old["sinceCount"]!["suppliers"]!));
        await CloseAsync(old, "The release before did not know the payment");
        At(11, 10);
        var next = (await CountAsync(38000m, 11))["count"]!;
        Assert.Equal((38000m, -12000m, 12000m), (Dec(next, "opening"), Dec(next, "late"), Dec(next, "difference")));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>A bill to pay, and ₹50,000 in the drawer.</summary>
    private async Task OpenDrawerAsync()
    {
        await BillAsync(500000m, null);
        await DataAsync(await _shop.SendJsonAsync("/api/cash/movements", new { entryKey = Guid.NewGuid(), kind = "OPENING", amount = 50000m }, _token));
    }

    private static (int, int, int, int) Counts(JsonNode state) => ((int)state["suppliers"]!["paid"]!, (int)state["suppliers"]!["takenBack"]!,
        (int)state["suppliers"]!["paidToday"]!, (int)state["suppliers"]!["takenBackToday"]!);

    /// <summary>What a cashier must not learn from any answer of the day close.</summary>
    private static void AssertBlind(JsonNode answer, string? amount = null, bool number = true)
    {
        var text = answer.ToJsonString();
        Assert.DoesNotContain("Draft Wholesale", text);
        if (number) Assert.DoesNotContain("/V2728/", text);
        if (amount is not null) Assert.DoesNotContain(amount, text);
    }

    private async Task<JsonNode> DayStateAsync(int day) =>
        await DataAsync(await _shop.SendJsonAsync($"/api/cash/day?day={June(day):yyyy-MM-dd}", null, _token, HttpMethod.Get));

    /// <summary>The cashier counts.</summary>
    private async Task<JsonNode> CountAsync(decimal counted, int day) => await DataAsync(await _shop.SendJsonAsync("/api/cash/counts", new
    {
        countKey = Guid.NewGuid(), day = June(day), notes500 = 0, notes200 = 0, notes100 = 0, notes50 = 0, notes20 = 0, notes10 = 0, coins = counted,
    }, _token));

    private async Task<JsonNode> CloseAsync(JsonNode count, string? reason = null) => await DataAsync(await _shop.SendJsonAsync("/api/cash/closings",
        new { closeKey = Guid.NewGuid(), countId = (long)count["count"]!["id"]!, reason, toBank = 0m }, _token));
}
