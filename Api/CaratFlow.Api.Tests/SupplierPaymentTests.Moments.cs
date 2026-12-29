using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>Payments to suppliers at the same moment as something else (D27, lock order). Nothing may pass, and nobody waits in a circle.</summary>
public sealed partial class SupplierPaymentTests
{
    [Fact]
    public async Task Two_people_paying_the_same_bill_at_once_pay_it_once()
    {
        for (var i = 0; i < 4; i++)
        {
            var bill = await BillAsync(1000m, null);
            var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"M{i}{_suffix}", "24", NewPrefix()));
            var answers = await Task.WhenAll(SendPayAsync(1000m, bills: [(bill, 1000m, 1000m)]), SendPayAsync(1000m, bills: [(bill, 1000m, 1000m)], token: other));
            Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
            await RefusedAsync(answers.Single(a => a.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, MessageCodes.SupplierDueChanged);
            await DuesAsync(0m);
        }
    }

    [Fact]
    public async Task Cash_from_two_branches_at_once_never_misses_the_warning()
    {
        await BillAsync(100000m, null);
        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"MC{_suffix}", "24", NewPrefix()));
        var answers = await Task.WhenAll(SendPayAsync(6000m, "CASH"), SendPayAsync(6000m, "CASH", token: other));
        await RefusedAsync(Assert.Single(answers, a => a.StatusCode != HttpStatusCode.OK), HttpStatusCode.UnprocessableEntity, MessageCodes.SupplierCashWarning);
    }

    [Fact]
    public async Task The_same_save_five_times_at_once_is_one_payment()
    {
        await BillAsync(5000m, null);
        var key = Guid.NewGuid();
        var numbers = new HashSet<string>();
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendPayAsync(1000m, "CASH", key: key))))
            numbers.Add((string)(await DataAsync(answer))["payment"]!["paymentNo"]!);
        Assert.Single(numbers);
        await DuesBalanceAsync(4000m);
        var paid = (await ListAsync(new { }))["rows"]![0]!;
        var back = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => SendCorrectAsync(paid, $"Mistake {i}"))); // three people, three keys
        Assert.Single(back, a => a.StatusCode == HttpStatusCode.OK);
        foreach (var late in back.Where(a => a.StatusCode != HttpStatusCode.OK)) await RefusedAsync(late, HttpStatusCode.Conflict, MessageCodes.SupplierAlreadyCorrected);
        await DuesBalanceAsync(5000m);
    }

    [Fact]
    public async Task A_payment_beside_a_cancel_waits_for_it_and_sees_the_bill_gone()
    {
        for (var i = 0; i < 4; i++)
        {
            var bill = await BillAsync(1000m, null);
            var before = Dec(await AccountAsync(), "balance");
            var (pay, cancel) = (SendPayAsync(1000m, bills: [(bill, 1000m, before > 0 ? before : 0m)]), CancelAsync(bill));
            await Task.WhenAll(pay, cancel);
            await DataAsync(await cancel); // a paid bill can be cancelled too: the money becomes an advance
            if ((await pay).IsSuccessStatusCode) await CorrectAsync((await DataAsync(await pay))["payment"]!, "Back to the start");
            else await RefusedAsync(await pay, HttpStatusCode.Conflict, MessageCodes.SupplierDueChanged);
            await DuesAsync(0m);
        }
    }

    [Fact]
    public async Task A_payment_never_crosses_the_supplier_being_deactivated()
    {
        // The account is settled, so they may be deactivated; an advance at the same moment must see that, or stop it.
        for (var i = 0; i < 4; i++)
        {
            var supplier = await NewSupplierAsync($"Race {i}");
            var edit = await PartyEditAsync(supplier, active: false, supplier: true);
            var (pay, off) = (SendPayAsync(100m, supplier: supplier, advance: 100m), _shop.SendJsonAsync("/api/parties/save", edit, _owner));
            await Task.WhenAll(pay, off);
            Assert.True((await pay).IsSuccessStatusCode != (await off).IsSuccessStatusCode, $"pay {(await pay).StatusCode}, deactivate {(await off).StatusCode}");
        }
    }

    [Fact]
    public async Task Bills_payments_cancels_and_openings_of_one_supplier_never_wait_in_a_circle()
    {
        var bills = new List<long>();
        for (var i = 0; i < 6; i++) bills.Add(await BillAsync(100m, June(20 + i)));
        var paid = await PayAsync(10m);
        var work = new List<Task<HttpResponseMessage>> { SendCorrectAsync(paid, "x"), OpeningAsync(50m) };
        work.AddRange(bills.Take(3).Select(CancelAsync));
        work.AddRange(Enumerable.Range(0, 4).Select(_ => SendPayAsync(20m)));
        work.AddRange(Enumerable.Range(0, 4).Select(_ => SendBillAsync(100m, null)));
        foreach (var answer in await Task.WhenAll(work)) await DataAsync(answer); // a deadlock would be a 409 or 500
        await DuesBalanceAsync((600m - 300m) + 400m + 50m - 80m);
    }

    private async Task DuesBalanceAsync(decimal balance) => Assert.Equal(balance, Dec(await AccountAsync(), "balance"));
}
