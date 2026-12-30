using CaratFlow.Api.Common.Models;

namespace CaratFlow.Api.Purchases;

// The supplier's bill (D27, migration 132). Everything here shows cost prices: never for a cashier.

// ---- requests ------------------------------------------------------------------------------------------------------------

/// <summary>
/// One new bill. The shape is the screen's three parts, so a message finds its box: <c>header.supplierBillNo</c>,
/// <c>lines.add[1].grossWt</c>, <c>totals.gstAmount</c>. A stored bill never changes, so only <c>lines.add</c> is read.
/// </summary>
/// <param name="SaveKey">Made by the browser per new bill; the same on every repeat.</param>
public sealed record PurchaseSaveRequest(Guid? SaveKey, PurchaseHeaderInput? Header, SaveObj<PurchaseLineInput>? Lines, PurchaseTotalsInput? Totals);

public sealed record PurchaseHeaderInput(long? SupplierId, string? SupplierBillNo, DateOnly? SupplierBillDate, DateOnly? PayBy, string? Note);

/// <param name="ChargedPercent">What the supplier charges, wastage included. Empty: the purity's touch.</param>
/// <param name="RatePerGram">Per gram of charged fine metal. With a rate, <paramref name="Amount"/> must be what it makes; without one it is typed.</param>
/// <param name="ExtraAmount">Stones and making of this line.</param>
public sealed record PurchaseLineInput(
    long? CategoryId, long? PurityId, int? Pieces, decimal? GrossWt, decimal? StoneWt, decimal? ChargedPercent, decimal? RatePerGram,
    decimal? ExtraAmount, decimal? Amount);

/// <param name="OtherAmount">Hallmarking, freight: on the bill, but not in a piece's cost.</param>
/// <param name="TotalAmount">As printed on the paper: it must be what the lines and these amounts make.</param>
public sealed record PurchaseTotalsInput(decimal? OtherAmount, decimal? GstAmount, decimal? RoundOff, decimal? TotalAmount);

/// <param name="Show">OPEN: pieces still to be tagged, whatever the day. ALL: entered on the days asked for.</param>
public sealed record PurchaseListRequest(string? Show, DateOnly? From, DateOnly? To);

public sealed record PurchaseReasonRequest(string? Reason);

// ---- answers -------------------------------------------------------------------------------------------------------------

/// <param name="GstPercent">What the shop's own GST rule charges, for a warning only: the paper decides.</param>
public sealed record PurchaseSetup(DateOnly Today, decimal? GstPercent);

public sealed class PurchaseBillDto
{
    public long Id { get; set; }
    public string BillNo { get; set; } = "";
    public DateOnly EnteredOn { get; set; }
    public string EnteredBy { get; set; } = "";
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public string? SupplierGstin { get; set; }
    public string SupplierBillNo { get; set; } = "";
    public DateOnly SupplierBillDate { get; set; }
    public DateOnly? PayBy { get; set; }
    public decimal GoodsAmount { get; set; }
    public decimal OtherAmount { get; set; }
    public decimal GstAmount { get; set; }
    /// <summary>NONE, INTRA (half CGST, half SGST) or INTER (IGST).</summary>
    public string GstKind { get; set; } = "";
    public decimal RoundOff { get; set; }
    public decimal TotalAmount { get; set; }
    public string? Note { get; set; }
    public int Pieces { get; set; }
    public int TaggedPieces { get; set; }
    /// <summary>On lines closed with a reason: they never got a tag. One that went back later counts as returned.</summary>
    public int ClosedPieces { get; set; }
    /// <summary>Gone back to the supplier, tagged or not, or claimed as never received (135).</summary>
    public int ReturnedPieces { get; set; }
    public decimal NetWt { get; set; }
    public DateOnly? CancelledOn { get; set; }
    public string? CancelledBy { get; set; }
    public string? CancelReason { get; set; }
}

public sealed class PurchaseLineDto
{
    public long Id { get; set; }
    public int LineNo { get; set; }
    public string CategoryName { get; set; } = "";
    public string PurityCode { get; set; } = "";
    public string MetalType { get; set; } = "";
    public int Pieces { get; set; }
    public decimal GrossWt { get; set; }
    public decimal StoneWt { get; set; }
    public decimal NetWt { get; set; }
    public decimal FineWt { get; set; }
    public decimal ChargedPercent { get; set; }
    public decimal ChargedFineWt { get; set; }
    public decimal? RatePerGram { get; set; }
    public decimal ExtraAmount { get; set; }
    public decimal Amount { get; set; }
    public int TaggedPieces { get; set; }
    public decimal TaggedNetWt { get; set; }
    public int ReturnedPieces { get; set; }
    public decimal ReturnedNetWt { get; set; }
    // Closed with a reason although pieces were left.
    public DateOnly? ClosedOn { get; set; }
    public string? ClosedBy { get; set; }
    public string? CloseReason { get; set; }
    public int? ClosedPieces { get; set; }
}

/// <param name="Here">Still this branch's piece, so its page can be opened.</param>
public sealed record PurchaseTagDto(long Id, string TagNo, int LineNo, decimal GrossWt, decimal NetWt, decimal? CostAmount, string Status, bool Here);

/// <summary>What of this bill one return took. A return may hold pieces of other bills too.</summary>
public sealed class PurchaseReturnDto
{
    public long Id { get; set; }
    public string ReturnNo { get; set; } = "";
    public DateOnly Day { get; set; }
    public int Pieces { get; set; }
    public int MissingPieces { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Set: it was taken back, so its pieces count no longer.</summary>
    public string? TakenBackWith { get; set; }
}

public sealed record PurchaseDetail(
    PurchaseBillDto Bill, IReadOnlyList<PurchaseLineDto> Lines, IReadOnlyList<PurchaseTagDto> Tags, IReadOnlyList<PurchaseReturnDto> Returns);

/// <param name="AlreadySaved">The save key was stored before: this is that bill, nothing was written now.</param>
public sealed record PurchaseSaveAnswer(PurchaseDetail Detail, bool AlreadySaved);

public sealed record PurchaseList(DateOnly Today, IReadOnlyList<PurchaseBillDto> Bills);

/// <summary>What the tag screen takes from a line, and what is left on it. Zero pieces left: nothing more to tag.</summary>
public sealed class PurchaseLineForTag
{
    public long LineId { get; set; }
    public int LineNo { get; set; }
    public long BillId { get; set; }
    public string BillNo { get; set; } = "";
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public long CategoryId { get; set; }
    public string CategoryName { get; set; } = "";
    public long PurityId { get; set; }
    public string PurityCode { get; set; } = "";
    public string MetalType { get; set; } = "";
    public decimal TouchPercent { get; set; }
    public string? DefaultMakingType { get; set; }
    public decimal? DefaultMakingValue { get; set; }
    public int Pieces { get; set; }
    public int PiecesLeft { get; set; }
    public decimal NetWtLeft { get; set; }
}

public sealed class SupplierAccountLine
{
    public long Id { get; set; }
    public DateOnly Day { get; set; }
    /// <summary>One of <see cref="SupplierEntryKinds"/>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Our number of the document; null for an opening balance.</summary>
    public string? DocNo { get; set; }
    /// <summary>Only for a bill of this branch: another branch's can't be opened (D2).</summary>
    public long? BillId { get; set; }
    public string BranchName { get; set; } = "";
    /// <summary>As <see cref="BillId"/>, for a payment.</summary>
    public long? PaymentId { get; set; }
    public long? ReturnId { get; set; }
    public long? MoneyBackId { get; set; }
    public string? SupplierBillNo { get; set; }
    public DateOnly? PayBy { get; set; }
    public string? Mode { get; set; }
    public string? Reference { get; set; }
    public DateOnly? ChequeDate { get; set; }
    /// <summary>OPENING: the day the balance stood at.</summary>
    public DateOnly? StoodOn { get; set; }
    /// <summary>A payment's or an opening balance's note; for a correction the reason.</summary>
    public string? Note { get; set; }
    /// <summary>This row takes an earlier one back.</summary>
    public bool TakesBack { get; set; }
    /// <summary>This row was taken back by a later one.</summary>
    public bool TakenBack { get; set; }
    /// <summary>Above 0 the shop owes more.</summary>
    public decimal Amount { get; set; }
    public decimal Balance { get; set; }
}

/// <summary>A debt that still stands: what a payment can name.</summary>
/// <param name="EntryId">Its account row.</param>
/// <param name="Kind">BILL, OPENING, or MONEY_BACK: the supplier gave money back for goods that are in stock again (step 3).</param>
/// <param name="BillId">Only for a bill of this branch (D2).</param>
/// <param name="Due">What is left after all payments, those on account included.</param>
public sealed record SupplierDebt(
    long EntryId, string Kind, string? DocNo, long? BillId, string? SupplierBillNo, string BranchName, DateOnly? PayBy, decimal Amount, decimal Due);

/// <param name="IsActive">An active supplier. If not, the account can't change until they are made active again.</param>
/// <param name="CashToday">Given to them in cash today in all branches, for the warning before saving (D27).</param>
/// <param name="CashLimit">Above this sum in one day the shop is warned: <see cref="SupplierCashRule.DayLimit"/>.</param>
/// <param name="Open">What is still due, in the order money on account pays it.</param>
/// <param name="HasOpening">There is a valid opening balance: a second one is refused.</param>
/// <param name="CustomerBalance">The same party's account as a customer (D24; above 0 they owe the shop), 0 when there is none. Beside, never netted.</param>
public sealed record SupplierAccount(
    long SupplierId, string Name, string PartyCode, string? Phone, bool IsActive, DateOnly Today, decimal Balance, decimal CustomerBalance, decimal CashToday, decimal CashLimit,
    bool HasOpening, IReadOnlyList<SupplierDebt> Open, IReadOnlyList<SupplierAccountLine> Lines);
