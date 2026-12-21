using CaratFlow.Api.Inventory.Tags;

namespace CaratFlow.Api.Sales.Billing;

/// <summary>Values of <c>sales.invoice_payment.mode</c>.</summary>
public static class PaymentModes
{
    public const string Cash = "CASH";
    public const string Card = "CARD";
    public const string Upi = "UPI";
    public const string Bank = "BANK";
    public const string Cheque = "CHEQUE";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Cash, Card, Upi, Bank, Cheque };

    /// <summary>These are traced by their reference, so they can't be stored without one (CHECK in migration 112).</summary>
    public static bool NeedsReference(string mode) => mode is Upi or Bank or Cheque;
}

// ---- Input ---------------------------------------------------------------------------------------------------

/// <summary>Everything the bill maths needs. Customer, date and number are not maths: they stay with the POST service.</summary>
public sealed record BillInput(
    bool IsInterState,
    IReadOnlyList<BillLineInput> Lines,
    IReadOnlyList<OldGoldInput> OldGold,
    IReadOnlyList<BillPayment> Payments);

/// <summary>One tag on the bill.</summary>
/// <param name="Tag">The tag as claimed. For a preview (nothing claimed yet) build it from the tag row.</param>
/// <param name="TagRowVersion">The version the counter SCANNED, not the one after the claim (the claim itself moves it).</param>
/// <param name="RatePerGram">Selling rate for the line's purity, up to 4 decimals.</param>
/// <param name="StoneAmount">Sum of the tag's stone line amounts (each already rounded by <see cref="TagWeights.LineAmount"/>).</param>
/// <param name="DiscountAmount">Rupees off this line. A discount on the whole bill must be split by the caller.</param>
public sealed record BillLineInput(
    ClaimedTag Tag, int TagRowVersion, long DailyRateId, decimal RatePerGram, decimal StoneAmount, decimal DiscountAmount, BillTaxRule TaxRule);

/// <summary>The row of <c>core.tax_rules</c> for the line. The GST percentages come ONLY from here.</summary>
public sealed record BillTaxRule(long Id, string HsnCode, decimal CgstPercent, decimal SgstPercent, decimal IgstPercent);

/// <summary>Old gold taken in exchange. <c>TouchPercent</c> is what the shop tested; the rate is per gram of FINE metal.</summary>
public sealed record OldGoldInput(
    string Description, string MetalType, decimal GrossWt, decimal LessWt, decimal TouchPercent, long? DailyRateId, decimal RatePerGram);

public sealed record BillPayment(string Mode, decimal Amount, string? Reference = null);

// ---- Output: the same names as the columns of migration 112 ----------------------------------------------------

public sealed record BillResult(BillTotals Totals, IReadOnlyList<BillLine> Lines, IReadOnlyList<OldGoldLine> OldGold);

/// <summary>
/// The calculated columns of <c>sales.invoice</c>. <c>NetPayable</c> is negative when the old gold is worth more than
/// the bill; migration 112 refuses to post that (paid can't be below 0). Whether the shop pays the difference out,
/// or keeps it as the customer's credit, is an open jeweller question.
/// </summary>
public sealed record BillTotals(
    bool IsInterState, string TaxRuleVersion,
    decimal TaxableTotal, decimal CgstTotal, decimal SgstTotal, decimal IgstTotal, decimal InvoiceTotal,
    decimal OldGoldTotal, decimal RoundOff, decimal NetPayable, decimal PaidTotal);

/// <summary>A row of <c>sales.invoice_line</c>. Not sealed: the invoice API adds display fields (InvoiceLineDto).</summary>
public record BillLine(
    short LineNo, long TagId, int TagRowVersion, long PurityId, decimal TouchPercent, string HsnCode,
    decimal GrossWt, decimal StoneWt, decimal NetWt, decimal FineWt,
    long DailyRateId, decimal RatePerGram, decimal MetalValue,
    string MakingType, decimal MakingValue, decimal MakingAmount,
    decimal StoneAmount, decimal DiscountAmount, decimal TaxableValue,
    long TaxRuleId, decimal CgstPercent, decimal SgstPercent, decimal IgstPercent,
    decimal CgstAmount, decimal SgstAmount, decimal IgstAmount, decimal LineTotal);

/// <summary>A row of <c>sales.invoice_old_gold</c>. Not sealed, as <see cref="BillLine"/>.</summary>
public record OldGoldLine(
    short LineNo, string Description, string MetalType, decimal GrossWt, decimal LessWt, decimal NetWt,
    decimal TouchPercent, decimal FineWt, long? DailyRateId, decimal RatePerGram, decimal Amount);
