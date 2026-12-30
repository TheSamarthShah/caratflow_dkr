using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Sales.Estimates;

// ---- Request -----------------------------------------------------------------------------------------------------

/// <summary>
/// What the counter sends to save an estimate (D19): the bill's fields, WITHOUT any payment. An estimate has no paid
/// amount anywhere, so there is nothing here that could carry one.
/// </summary>
/// <param name="SourceInvoiceId">The held bill on the screen, if any. It stays as it was last held.</param>
/// <param name="SaveKey">Required: the counter's random key for this estimate. A repeat answers the estimate already saved.</param>
/// <param name="Shown">
/// The totals on the screen. Compared, never stored: if the server's price differs, nothing is saved (409
/// ESTIMATE_PRICE_CHANGED), because an estimate is a price the customer has SEEN and it can't be corrected afterwards.
/// </param>
public sealed record EstimateRequest(
    long? PartyId,
    string? CustName,
    string? CustPhone,
    string? CustAddress,
    string? CustStateCode,
    IReadOnlyList<InvoiceLineInput?>? Lines,
    IReadOnlyList<InvoiceOldGoldInput?>? OldGold,
    long? SourceInvoiceId,
    Guid? SaveKey,
    EstimateTotals? Shown);

// ---- Response ----------------------------------------------------------------------------------------------------

/// <summary>The bill's totals without <c>paidTotal</c>.</summary>
public sealed record EstimateTotals(
    bool IsInterState, decimal TaxableTotal, decimal CgstTotal, decimal SgstTotal, decimal IgstTotal, decimal InvoiceTotal,
    decimal OldGoldTotal, decimal RoundOff, decimal NetPayable)
{
    public static EstimateTotals Of(BillTotals t) => new(t.IsInterState, t.TaxableTotal, t.CgstTotal, t.SgstTotal, t.IgstTotal,
        t.InvoiceTotal, t.OldGoldTotal, t.RoundOff, t.NetPayable);
}

/// <summary>The shop as the estimate shows it. No GSTIN or BIS number: an estimate is no tax document.</summary>
public sealed record EstimateSeller(string Name, string? LegalName, string Address, string? Phone);

/// <summary>An estimate as stored, plus its status now.</summary>
/// <param name="Status">See <see cref="EstimateStatus"/>.</param>
/// <param name="PanNeededAbove">
/// Set when a bill with these totals would need a PAN the customer has not given yet: the legal limit. The estimate itself
/// never needs one, but the customer is glad to hear it before they come back.
/// </param>
/// <param name="Bills">The bills made from it, held ones included, newest first.</param>
public sealed record EstimateDto(
    long Id, string EstimateNo, DateOnly EstimateDate, DateOnly ValidUntil, string Status, int Pieces, int PiecesSold,
    EstimateSeller Seller, long? PartyId, string? CustName, string? CustPhone, string? CustAddress, string CustStateCode,
    EstimateTotals Totals, IReadOnlyList<InvoiceLineDto> Lines, IReadOnlyList<InvoiceOldGoldDto> OldGold,
    DateTimeOffset CreatedAt, string CreatedBy, decimal? PanNeededAbove, IReadOnlyList<EstimateBill> Bills);

/// <param name="InvoiceNo">Null on a held bill.</param>
public sealed record EstimateBill(long Id, string Status, string? InvoiceNo, DateOnly InvoiceDate, decimal OldGoldTotal);

/// <param name="AlreadySaved">An estimate with this save key existed before this request; nothing was written now.</param>
public sealed record EstimateSaveResponse(EstimateDto Estimate, bool AlreadySaved);

/// <summary>The estimate with the two groupings the print page shows, summed as the tax invoice's are.</summary>
public sealed record EstimatePrintResponse(EstimateDto Estimate, IReadOnlyList<TaxSummaryRow> TaxSummary, LineSums Sums);

// ---- Turning it into a bill --------------------------------------------------------------------------------------

/// <summary>Why a piece of the estimate can't be on a new bill.</summary>
public static class LeftOutReasons
{
    public const string Sold = "SOLD";
    public const string Removed = "REMOVED";
    public const string OtherBranch = "OTHER_BRANCH";
    /// <summary>Back to its supplier (135).</summary>
    public const string SentBack = "SENT_BACK";
}

/// <summary>What changed on a piece since the estimate, where it changes the price.</summary>
public static class PieceChanges
{
    public const string Weight = "WEIGHT";
    public const string Purity = "PURITY";
    public const string Making = "MAKING";
    public const string Stones = "STONES";
}

/// <summary>
/// What a new bill starts from (D19). Read only: nothing is reserved, and the counter prices the pieces at today's rate
/// with <c>calculate</c>, like scanned ones.
/// </summary>
/// <param name="OldNet">What the estimate said, to show next to the new total.</param>
/// <param name="PartyInactive">The customer's account can't be billed any more: the name on the estimate is used as a walk-in's.</param>
/// <param name="Lines">The pieces still in stock here, in the estimate's order, at their versions NOW.</param>
/// <param name="OldGoldTakenOn">
/// The posted bill that already took this estimate's old gold: <c>OldGold</c> is then empty, or the shop would pay for the
/// same gold twice.
/// </param>
public sealed record EstimateForBill(
    long Id, string EstimateNo, DateOnly EstimateDate, DateOnly ValidUntil, bool Expired, decimal OldNet,
    long? PartyId, bool PartyInactive, string? CustName, string? CustPhone, string? CustAddress, string? CustStateCode, string? CustGstin,
    IReadOnlyList<EstimateBillLine> Lines, IReadOnlyList<LeftOutPiece> LeftOut, IReadOnlyList<ChangedPiece> Changed,
    IReadOnlyList<InvoiceOldGoldDto> OldGold, string? OldGoldTakenOn, IReadOnlyList<EstimateBill> Bills);

public sealed record EstimateBillLine(long TagId, string TagNo, int TagRowVersion, decimal DiscountAmount);

/// <param name="InvoiceNo">SOLD in this branch: the bill it is on.</param>
public sealed record LeftOutPiece(string TagNo, string Reason, string? InvoiceNo);
public sealed record ChangedPiece(string TagNo, IReadOnlyList<string> Changes);

// ---- List --------------------------------------------------------------------------------------------------------

/// <summary>
/// The estimates list's filters. Blank dates mean today (IST), except with a customer, a phone or "never billed" and BOTH
/// dates blank: then the last 366 days. An estimate number or tag finds an estimate whatever its date.
/// </summary>
/// <param name="Number">Digits only (at most 6): the end of the number. Otherwise the whole number.</param>
/// <param name="Status">OPEN, PART_SOLD, SOLD or EXPIRED; blank = all.</param>
/// <param name="NeverBilled">Only estimates with at least one piece that is on no POSTED bill at all (a void bill doesn't count).</param>
public sealed record EstimateListRequest(
    DateOnly? From, DateOnly? To, string? Number, string? Customer, string? Phone, string? TagNo, string? Status, bool? NeverBilled,
    IReadOnlyList<GridSort>? Sort, GridPage? Page);

/// <param name="PiecesBilled">Pieces that are on a POSTED bill, this estimate's or any other.</param>
/// <param name="BillNos">The posted bills made from this estimate.</param>
/// <param name="RemovedTags">Pieces taken out of stock without a sale (not those that went back to their supplier, which have a paper of their own): worth a question when the estimate was never billed.</param>
public sealed record EstimateListItem(
    long Id, string EstimateNo, DateOnly EstimateDate, DateOnly ValidUntil, string? CustName, string? CustPhone,
    decimal NetPayable, string Status, int Pieces, int PiecesBilled, string? BillNos, string? RemovedTags, string CreatedBy);

public sealed record EstimateListResponse(IReadOnlyList<EstimateListItem> Rows, DateOnly? From, DateOnly? To, bool AllDates);
