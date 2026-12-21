using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;

namespace CaratFlow.Api.Sales.Billing;

/// <summary>What the legal checks need to know about the buyer. Whether a PAN exists, never the PAN itself (D7).</summary>
/// <param name="HasPartyOrPhone">The buyer can be recognised on another bill of the day.</param>
public sealed record BillBuyer(string? Name, string? Address, string? StateCode, string? Gstin, bool HasPan, bool HasPartyOrPhone);

/// <summary>
/// The legal limits of a bill, apart from its maths. Pure. Returns every problem found (message code, field, limit)
/// instead of throwing, so the counter can warn while the bill is being built and POST can refuse.
/// </summary>
public static class BillComplianceChecker
{
    /// <param name="earlierCashToday">
    /// Cash already taken today from this person on other bills. Posting finds the person by party or phone. A walk-in with
    /// neither can't be recognised, so only this bill is checked; that is why <see cref="BillComplianceSettings.CashNeedsPhoneFrom"/> exists.
    /// </param>
    /// <remarks>
    /// Section 186 also counts cash for ONE transaction taken on different days. All payments here are taken at POST, so
    /// that can't happen yet; later receipts against a bill's balance will need their own check.
    /// </remarks>
    public static IReadOnlyList<AppErrorDetail> Check(
        BillTotals totals, IEnumerable<BillPayment> payments, BillBuyer buyer, decimal earlierCashToday, BillComplianceSettings settings)
    {
        var problems = new List<AppErrorDetail>();

        // A bill that takes no cash is fine, whatever was taken earlier.
        var cash = payments.Where(p => p.Mode == PaymentModes.Cash).Sum(p => p.Amount);
        if (cash > 0 && earlierCashToday + cash >= settings.CashPerPersonPerDayLimit)
        {
            problems.Add(AppErrors.Detail(MessageCodes.CashLimitReached, "payments",
                new { limit = settings.CashPerPersonPerDayLimit, earlier = earlierCashToday, cash }));
        }

        if (cash > 0 && cash >= settings.CashNeedsPhoneFrom && !buyer.HasPartyOrPhone)
        {
            problems.Add(AppErrors.Detail(MessageCodes.CashNeedsPhone, "custPhone", new { limit = settings.CashNeedsPhoneFrom }));
        }

        var panAmount = settings.PanTestAfterOldGold ? totals.InvoiceTotal - totals.OldGoldTotal : totals.InvoiceTotal;
        if (panAmount > settings.PanAbove && !buyer.HasPan)
        {
            problems.Add(AppErrors.Detail(MessageCodes.PanRequired, "pan", new { limit = settings.PanAbove }));
        }

        if (string.IsNullOrWhiteSpace(buyer.Gstin) && totals.TaxableTotal >= settings.BuyerDetailsFrom)
        {
            Needed("custName", buyer.Name);
            Needed("custAddress", buyer.Address);
            Needed("custStateCode", buyer.StateCode);
        }
        return problems;

        void Needed(string field, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                problems.Add(AppErrors.Detail(MessageCodes.BuyerDetailsRequired, field, new { limit = settings.BuyerDetailsFrom }));
        }
    }
}
