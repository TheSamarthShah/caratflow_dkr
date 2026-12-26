using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Header row of <c>sales.invoice</c>. <see cref="IPostedDocument"/> only makes BaseRepository refuse changes to a
/// POSTED or VOID row; it does not register the document for voiding (see <see cref="InvoiceRepository"/>).
/// </summary>
public sealed class Invoice : IPostedDocument
{
    public long Id { get; set; }
    public long BranchId { get; set; }
    public string Status { get; set; } = DocumentStatus.Draft;
    public string? InvoiceNo { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public long? PartyId { get; set; }
    public string? CustName { get; set; }
    public string? CustPhone { get; set; }
    public string? CustAddress { get; set; }
    public string CustStateCode { get; set; } = "";
    public string? CustGstin { get; set; }
    public bool IsInterState { get; set; }
    public string TaxRuleVersion { get; set; } = "";
    public decimal TaxableTotal { get; set; }
    public decimal CgstTotal { get; set; }
    public decimal SgstTotal { get; set; }
    public decimal IgstTotal { get; set; }
    public decimal InvoiceTotal { get; set; }
    public decimal OldGoldTotal { get; set; }
    public decimal RoundOff { get; set; }
    public decimal NetPayable { get; set; }
    public decimal PaidTotal { get; set; }
    /// <summary>The counter asked for the unpaid rest on udhaar (D24).</summary>
    public bool RestOnUdhaar { get; set; }
    // The seller as it was at POST (migration 113). NULL on a draft and on bills posted before 113.
    public string? SellerName { get; set; }
    public string? SellerLegalName { get; set; }
    public string? SellerAddress { get; set; }
    public string? SellerPhone { get; set; }
    public string? SellerStateCode { get; set; }
    public string? SellerGstin { get; set; }
    public string? SellerBisNo { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public string? PostedBy { get; set; }
    // The void (D6, migration 103 / 116). The guard sets voided_at and voided_by from the session.
    public string? VoidReason { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidedBy { get; set; }
    public bool? VoidOldGoldReturned { get; set; }
    public string? UpdatedBy { get; set; }
    public int? RowVersion { get; set; }
    /// <summary>The counter's key for a new bill (migration 114). Written by the insert only.</summary>
    public Guid? SaveKey { get; set; }
    /// <summary>The estimate this bill was made from (migration 118). Written by the insert only.</summary>
    public long? EstimateId { get; set; }
    /// <summary>Read only: sales.estimate.estimate_no of <see cref="EstimateId"/>.</summary>
    public string? EstimateNo { get; set; }
}

// ---- Request -----------------------------------------------------------------------------------------------

/// <summary>
/// Everything the counter may send, for both calculate and save. There is no field for a rate, weight, making, GST or
/// total: the server reads or calculates those, and JSON properties without a field here have no effect.
/// </summary>
/// <param name="Id">Save only. Null = a new draft; otherwise the draft to replace, with its <c>RowVersion</c> (D4).</param>
/// <param name="PartyId">Set: name, phone, address, state and GSTIN come from the party, and the Cust fields are ignored.</param>
/// <param name="Lines">In scan order.</param>
/// <param name="SaveKey">
/// Save of a NEW bill only (no <c>Id</c>): the counter's random key for this bill, the same for every save of it until it
/// has an id. A repeat of a save that already arrived answers the stored bill (<c>alreadySaved</c>) and writes nothing.
/// Ignored with an <c>Id</c>; never changed after the insert. Null: no repeat protection (the previous counter).
/// </param>
/// <param name="EstimateId">
/// Save of a NEW bill only: the estimate it was made from (D19), which must be this branch's. Ignored with an <c>Id</c>:
/// a bill keeps the estimate of its first save. Calculate ignores it.
/// </param>
/// <param name="RestOnUdhaar">
/// What is not paid now goes on the customer's account (D24). Without it a bill must be paid in full to be posted.
/// </param>
public sealed record InvoiceRequest(
    long? Id,
    int? RowVersion,
    long? PartyId,
    string? CustName,
    string? CustPhone,
    string? CustAddress,
    string? CustStateCode,
    IReadOnlyList<InvoiceLineInput?>? Lines,
    IReadOnlyList<InvoiceOldGoldInput?>? OldGold,
    IReadOnlyList<InvoicePaymentInput?>? Payments,
    Guid? SaveKey = null,
    long? EstimateId = null,
    bool RestOnUdhaar = false);

/// <param name="TagRowVersion">The tag's row_version as scanned.</param>
public sealed record InvoiceLineInput(long? TagId, int? TagRowVersion, decimal? DiscountAmount);

/// <param name="TouchPercent">What the shop tested.</param>
public sealed record InvoiceOldGoldInput(string? Description, string? MetalType, decimal? GrossWt, decimal? LessWt, decimal? TouchPercent);

public sealed record InvoicePaymentInput(string? Mode, decimal? Amount, string? Reference);

// ---- Response ----------------------------------------------------------------------------------------------

/// <summary>A bill: calculated now (<c>Id</c> null until saved) or as stored.</summary>
/// <param name="RateNotToday">At least one rate did not start today (IST): the counter warns, nothing is refused.</param>
public sealed record InvoiceDto(
    long? Id,
    int? RowVersion,
    string Status,
    string? InvoiceNo,
    DateOnly InvoiceDate,
    long? PartyId,
    string? CustName,
    string? CustPhone,
    string? CustAddress,
    string CustStateCode,
    string? CustGstin,
    BillTotals Totals,
    IReadOnlyList<InvoiceLineDto> Lines,
    IReadOnlyList<InvoiceOldGoldDto> OldGold,
    IReadOnlyList<BillPayment> Payments,
    bool RateNotToday)
{
    /// <summary>Who sold it, as printed: from the bill's own snapshot, never today's branch. Null on a draft and on bills posted before migration 113.</summary>
    public InvoiceSeller? Seller { get; init; }
    /// <summary>
    /// When it was posted and by whom. Before migration 113 there is no time, and a POSTED bill names the last user who
    /// wrote the row (nothing writes a posted row but the void). A VOID bill posted before 113 names nobody: its last writer
    /// is the user who voided it, never the poster.
    /// </summary>
    public DateTimeOffset? PostedAt { get; init; }
    public string? PostedBy { get; init; }
    /// <summary>A VOID bill's void: who, when, why, the refunds and the old-gold answer. Null on every other bill.</summary>
    public InvoiceVoid? Void { get; init; }
    /// <summary>The estimate the bill was made from (D19), once saved; a calculation doesn't know it.</summary>
    public long? EstimateId { get; init; }
    public string? EstimateNo { get; init; }
    /// <summary>The unpaid rest goes, or went, on the customer's account (D24).</summary>
    public bool RestOnUdhaar { get; init; }
}

/// <param name="OldGoldReturned">The cashier confirmed the old gold went back. Null: the bill took no old gold.</param>
public sealed record InvoiceVoid(
    string Reason, DateTimeOffset VoidedAt, string VoidedBy, bool? OldGoldReturned, IReadOnlyList<InvoiceRefundDto> Refunds);

/// <param name="RefundedOn">The Indian calendar day the money went back.</param>
public sealed record InvoiceRefundDto(string Mode, decimal Amount, string? Reference, DateOnly RefundedOn);

/// <param name="Address">Address, city and PIN code as printed.</param>
public sealed record InvoiceSeller(
    string? Name, string? LegalName, string? Address, string? Phone, string? StateCode, string? Gstin, string? BisNo);

/// <summary>A bill line plus what the screen shows. <c>base(line)</c> is the record's copy constructor: it copies every field.</summary>
public sealed record InvoiceLineDto : BillLine
{
    public InvoiceLineDto(BillLine line) : base(line) { }

    public required string TagNo { get; init; }
    public required string PurityCode { get; init; }
    public required bool RateNotToday { get; init; }
    /// <summary>
    /// The category's name, the purity's name and the HUIDs ('ABC123, DEF456'). A POSTED or VOID bill shows what it stored
    /// at POST (null before migration 113); a draft or a calculation shows them as they are now.
    /// </summary>
    public string? ItemName { get; init; }
    public string? PurityName { get; init; }
    public string? Huids { get; init; }
}

public sealed record InvoiceOldGoldDto : OldGoldLine
{
    public InvoiceOldGoldDto(OldGoldLine line) : base(line) { }

    public required bool RateNotToday { get; init; }
}

/// <summary>What the service hands the controller; the warnings still need their texts.</summary>
public sealed record PricedInvoice(InvoiceDto Bill, bool StateAssumed, IReadOnlyList<AppErrorDetail> Problems, bool AlreadySaved = false);

/// <summary>Answer of calculate and save.</summary>
/// <param name="StateAssumed">The customer has no state, so GST uses the branch's state.</param>
/// <param name="Warnings">Legal problems (cash limit, PAN, buyer details). A draft may be held with them.</param>
/// <param name="AlreadySaved">
/// Save only: a bill with this save key existed before this request. <c>Bill</c> is that bill AS STORED (it may be
/// POSTED, or hold other content), nothing was written now, and there are no warnings.
/// </param>
public sealed record InvoiceResponse(InvoiceDto Bill, bool StateAssumed, IReadOnlyList<ApiMessage> Warnings, bool AlreadySaved);

/// <param name="RowVersion">The draft's version as the counter shows it (D4).</param>
public sealed record PostInvoiceRequest(int? RowVersion);

/// <param name="AlreadyPosted">This bill was posted before this request: nothing happened now.</param>
public sealed record PostInvoiceResponse(InvoiceDto Bill, bool AlreadyPosted);

/// <summary>A void of a POSTED bill (D18 "Void"). Repeating it after a lost answer is safe.</summary>
/// <param name="RowVersion">The bill's version as the screen shows it (D4).</param>
/// <param name="Reason">Why: required, at most 500 characters. Kept on the bill for good.</param>
/// <param name="Refunds">The money handed back, in any mode; together exactly what was paid. None when nothing was paid.</param>
/// <param name="OldGoldReturned">Required as true when the bill took old gold: it goes back to the customer.</param>
public sealed record VoidInvoiceRequest(
    int? RowVersion, string? Reason, IReadOnlyList<InvoicePaymentInput?>? Refunds, bool? OldGoldReturned);

/// <param name="AlreadyVoided">
/// The bill was voided before this request, by this user with this same reason, refunds and old-gold answer: a repeat after
/// a lost answer. Nothing happened now. Any other earlier void answers 409 <c>INVOICE_ALREADY_VOIDED</c> instead.
/// </param>
public sealed record VoidInvoiceResponse(InvoiceDto Bill, bool AlreadyVoided);

/// <summary>One held draft in the list.</summary>
public sealed record DraftListItem(
    long Id, int RowVersion, DateOnly InvoiceDate, long? PartyId, string? CustName, string? CustPhone, int Items,
    decimal NetPayable, DateTimeOffset UpdatedAt, string? UpdatedBy);

// ---- Masters pricing reads ---------------------------------------------------------------------------------

/// <summary>The signed-in branch as pricing and posting read it, in ONE statement (posting: under its FOR SHARE lock).</summary>
/// <param name="InvoicePrefix">First part of the branch's invoice numbers. Null: this branch can't post yet.</param>
/// <param name="LegalName">The rest is the seller a posted bill copies (D18 "Seller snapshot").</param>
public sealed record BillingBranch(
    string Name, string? StateCode, string? InvoicePrefix, bool IsActive, string? LegalName, string? Address, string? City,
    string? Pincode, string? Phone, string? Gstin, string? BisLicenseNo);

/// <summary>A purity marked as its metal's fine reference: its buy rate values old gold.</summary>
public sealed record FinePurity(long Id, string Code, string MetalType);
