using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Tests.Billing;

/// <summary>Each legal limit just below, at and just above its threshold. Cash and rule 46 start AT the limit, PAN above it.</summary>
public sealed class BillComplianceTests
{
    private static readonly BillBuyer Known = new("Asha", "12 Ring Road, Surat", "24", Gstin: null, HasPan: true, HasPartyOrPhone: true);

    // ---- cash (section 186) -------------------------------------------------------------------------------

    [Theory]
    [InlineData("0", "199999.99", false)]
    [InlineData("0", "200000.00", true)]
    [InlineData("0", "200000.01", true)]
    [InlineData("150000", "49999.99", false)]
    [InlineData("150000", "50000.00", true)]
    [InlineData("150000", "50000.01", true)]
    public void Cash_per_person_per_day(string earlier, string cash, bool refused) =>
        AssertProblem(refused, MessageCodes.CashLimitReached, "payments",
            Check(Totals(), Known, [new(PaymentModes.Cash, decimal.Parse(cash))], decimal.Parse(earlier)));

    [Fact]
    public void Split_cash_payments_count_together() =>
        AssertProblem(true, MessageCodes.CashLimitReached, "payments",
            Check(Totals(), Known, [new(PaymentModes.Cash, 100000m), new(PaymentModes.Cash, 100000m)]));

    [Fact]
    public void Only_cash_counts() =>
        Assert.Empty(Check(Totals(), Known,
            [new(PaymentModes.Cash, 199999.99m), new(PaymentModes.Upi, 500000m, "U1"), new(PaymentModes.Card, 500000m),
             new(PaymentModes.Bank, 500000m, "B1"), new(PaymentModes.Cheque, 500000m, "C1")]));

    [Fact]
    public void A_bill_without_cash_is_fine_whatever_was_taken_earlier() =>
        Assert.Empty(Check(Totals(), Known, [new(PaymentModes.Card, 5000m)], earlierCash: 250000m));

    [Theory]
    [InlineData("49999.99", false)]
    [InlineData("50000.00", true)]
    public void Cash_from_an_unknown_person_needs_a_phone_or_a_party(string cash, bool needed)
    {
        BillPayment[] payments = [new(PaymentModes.Cash, decimal.Parse(cash)), new(PaymentModes.Card, 90000m)];
        AssertProblem(needed, MessageCodes.CashNeedsPhone, "custPhone", Check(Totals(), Known with { HasPartyOrPhone = false }, payments));
        Assert.Empty(Check(Totals(), Known, payments));
    }

    // ---- PAN (Rule 159) -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("199999.99", false)]
    [InlineData("200000.00", false)]
    [InlineData("200000.01", true)]
    public void Pan_on_large_bills(string invoiceTotal, bool needed)
    {
        var totals = Totals(invoiceTotal: decimal.Parse(invoiceTotal));
        AssertProblem(needed, MessageCodes.PanRequired, "pan", Check(totals, Known with { HasPan = false }));
        Assert.Empty(Check(totals, Known));
    }

    [Theory]
    [InlineData("199999.99", false)]
    [InlineData("200000.00", false)]
    [InlineData("200000.01", true)]
    public void Old_gold_lowers_the_pan_amount_only_when_the_setting_says_so(string afterOldGold, bool needed)
    {
        var totals = Totals(invoiceTotal: decimal.Parse(afterOldGold) + 100000m, oldGold: 100000m);
        var noPan = Known with { HasPan = false };
        AssertProblem(true, MessageCodes.PanRequired, "pan", Check(totals, noPan));
        AssertProblem(needed, MessageCodes.PanRequired, "pan", Check(totals, noPan, settings: new() { PanTestAfterOldGold = true }));
    }

    // ---- buyer details (GST rule 46) ----------------------------------------------------------------------

    [Theory]
    [InlineData("49999.99", false)]
    [InlineData("50000.00", true)]
    [InlineData("50000.01", true)]
    public void Unregistered_buyer_details(string taxable, bool needed)
    {
        var totals = Totals(taxable: decimal.Parse(taxable));
        AssertProblem(needed, MessageCodes.BuyerDetailsRequired, "custName", Check(totals, Known with { Name = null }));
        AssertProblem(needed, MessageCodes.BuyerDetailsRequired, "custAddress", Check(totals, Known with { Address = "  " }));
        AssertProblem(needed, MessageCodes.BuyerDetailsRequired, "custStateCode", Check(totals, Known with { StateCode = "" }));
        Assert.Empty(Check(totals, Known));
    }

    [Fact]
    public void The_buyer_details_limit_is_only_for_unregistered_buyers() =>
        Assert.Empty(Check(Totals(taxable: 50000m), new BillBuyer(null, null, null, Gstin: "24ABCDE1234F1Z5", HasPan: true, HasPartyOrPhone: true)));

    // ---- together -----------------------------------------------------------------------------------------

    [Fact]
    public void Every_problem_is_reported_at_once()
    {
        var problems = Check(Totals(taxable: 300000m, invoiceTotal: 309000m), new BillBuyer(null, null, null, null, HasPan: false, HasPartyOrPhone: false),
            [new(PaymentModes.Cash, 200000m)]);
        Assert.Equal(["payments", "custPhone", "pan", "custName", "custAddress", "custStateCode"], problems.Select(p => p.Field!));
    }

    [Fact]
    public void The_limits_come_from_the_settings()
    {
        var settings = new BillComplianceSettings { CashPerPersonPerDayLimit = 10m, PanAbove = 10m, BuyerDetailsFrom = 10m };
        var problems = Check(Totals(taxable: 10m, invoiceTotal: 10.01m), new BillBuyer(null, "x", "24", null, HasPan: false, HasPartyOrPhone: true),
            [new(PaymentModes.Cash, 10m)], settings: settings);
        Assert.Equal(3, problems.Count);
        Assert.All(problems, p => Assert.Equal(10m, p.Parameters!["limit"]));
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    private static BillTotals Totals(decimal taxable = 0m, decimal invoiceTotal = 0m, decimal oldGold = 0m) =>
        new(false, "test", taxable, 0m, 0m, 0m, invoiceTotal, oldGold, 0m, invoiceTotal - oldGold, 0m);

    private static IReadOnlyList<AppErrorDetail> Check(
        BillTotals totals, BillBuyer buyer, BillPayment[]? payments = null, decimal earlierCash = 0m, BillComplianceSettings? settings = null) =>
        BillComplianceChecker.Check(totals, payments ?? [], buyer, earlierCash, settings ?? new BillComplianceSettings());

    private static void AssertProblem(bool expected, string code, string field, IReadOnlyList<AppErrorDetail> problems)
    {
        if (!expected) { Assert.Empty(problems); return; }
        var problem = Assert.Single(problems);
        Assert.Equal((code, field), (problem.MessageCode, problem.Field));
    }
}
