using System.Text.Json.Nodes;
using CaratFlow.Api.Tests.Infrastructure;

namespace CaratFlow.Api.Tests;

/// <summary>What is due to suppliers and when (D27). Every call filters by a name of its own, because the test database is shared.</summary>
public sealed partial class SupplierPaymentTests
{
    [Fact]
    public async Task What_is_due_is_cut_into_four_parts_by_the_day_to_pay_by()
    {
        var name = await NamedAsync();
        var bills = new Dictionary<string, long>();
        foreach (var (key, day) in new (string, DateOnly?)[] { ("old", June(9)), ("today", June(10)), ("week", June(17)), ("later", June(18)), ("none", null) })
            bills[key] = await BillAsync(100m, day);
        await PayAsync(130m); // the overdue one, and 30 of today's

        var list = await DueAsync(name);
        Assert.Equal([(bills["today"], "SOON", 0, 70m), (bills["week"], "SOON", 7, 100m), (bills["later"], "LATER", 8, 100m), (bills["none"], "NONE", (int?)null, 100m)],
            list["bills"]!.AsArray().Select(b => ((long)b!["billId"]!, (string)b["when"]!, (int?)b["days"], Dec(b, "due"))));
        Assert.Equal([("OVERDUE", 0, 0m), ("SOON", 2, 170m), ("LATER", 1, 100m), ("NONE", 1, 100m)], Sums(list));
        Assert.Equal(370m, Dec(list, "total"));

        // Two days on: today's is overdue. A filter keeps the four sums.
        At(12, 9);
        var late = await DueAsync(name, when: "OVERDUE");
        Assert.Equal((bills["today"], -2, 70m), Assert.Single(late["bills"]!.AsArray().Select(b => ((long)b!["billId"]!, (int)b["days"]!, Dec(b, "due")))));
        Assert.Equal(("SOON", 2, 200m), Sums(late)[1]);

        var row = Assert.Single((await DueAsync(name, show: "SUPPLIER"))["suppliers"]!.AsArray())!;
        Assert.Equal((70m, 200m, 0m, 100m, 370m, "2027-06-10"),
            (Dec(row, "overdue"), Dec(row, "soon"), Dec(row, "later"), Dec(row, "noDay"), Dec(row, "due"), (string)row["firstPayBy"]!));
    }

    [Fact]
    public async Task A_payment_at_another_branch_pays_this_branchs_bill()
    {
        var name = await NamedAsync();
        var ours = await BillAsync(100m, June(20));
        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"DU{_suffix}", "24", NewPrefix()));
        await BillAsync(300m, June(25), token: other);
        await PayAsync(60m, token: other);
        Assert.Equal((ours, 40m), Assert.Single((await DueAsync(name))["bills"]!.AsArray().Select(b => ((long)b!["billId"]!, Dec(b, "due")))));
        await PayAsync(40m, token: other);
        Assert.Empty((await DueAsync(name))["bills"]!.AsArray()); // paid, although this branch paid nothing
        var all = Assert.Single((await DueAsync(name, allBranches: true))["bills"]!.AsArray())!;
        Assert.Equal((300m, true), (Dec(all, "due"), all["billId"] is null)); // seen, not opened
        Assert.Equal(300m, Dec(await DueAsync(name, token: other), "total"));
    }

    [Fact]
    public async Task An_advance_is_its_own_filter_and_an_inactive_supplier_stays_in_the_list()
    {
        var name = await NamedAsync();
        await PayAsync(500m, advance: 500m);
        Assert.Empty((await DueAsync(name))["bills"]!.AsArray());
        var advance = Assert.Single((await DueAsync(name, show: "ADVANCE"))["advances"]!.AsArray())!;
        Assert.Equal((500m, "2027-06-10", true), (Dec(advance, "advance"), (string)advance["lastPaid"]!, (bool)advance["isActive"]!));

        await DataAsync(await OpeningAsync(800m, payBy: "2027-06-05"));
        Assert.Empty((await DueAsync(name, show: "ADVANCE"))["advances"]!.AsArray());
        await SqlAsync($"UPDATE core.parties SET is_active = FALSE WHERE id = {_supplier}");
        var debt = Assert.Single((await DueAsync(name))["bills"]!.AsArray())!;
        Assert.Equal(("OPENING", "OVERDUE", 300m, false), ((string)debt["kind"]!, (string)debt["when"]!, Dec(debt, "due"), (bool)debt["isActive"]!));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private async Task<string> NamedAsync()
    {
        var name = $"Due {_suffix}";
        await SqlAsync($"UPDATE core.parties SET name = '{name}' WHERE id = {_supplier}");
        return name;
    }

    private async Task<JsonNode> DueAsync(string text, string show = "BILL", string? when = null, bool allBranches = false, string? token = null) =>
        await DataAsync(await _shop.SendJsonAsync($"{Url}/due", new { show, when, text, allBranches }, token ?? _manager));

    private static List<(string, int, decimal)> Sums(JsonNode list) =>
        list["sums"]!.AsArray().Select(s => ((string)s!["when"]!, (int)s["debts"]!, Dec(s, "amount"))).ToList();
}
