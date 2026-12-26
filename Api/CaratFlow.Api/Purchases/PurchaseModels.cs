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
    /// <summary>On lines closed with a reason: they never got a tag.</summary>
    public int ClosedPieces { get; set; }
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
    // Closed with a reason although pieces were left.
    public DateOnly? ClosedOn { get; set; }
    public string? ClosedBy { get; set; }
    public string? CloseReason { get; set; }
    public int? ClosedPieces { get; set; }
}

/// <param name="Here">Still this branch's piece, so its page can be opened.</param>
public sealed record PurchaseTagDto(long Id, string TagNo, int LineNo, decimal GrossWt, decimal NetWt, decimal? CostAmount, string Status, bool Here);

public sealed record PurchaseDetail(PurchaseBillDto Bill, IReadOnlyList<PurchaseLineDto> Lines, IReadOnlyList<PurchaseTagDto> Tags);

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
    /// <summary>BILL or BILL_CANCEL; payments and returns come later.</summary>
    public string Kind { get; set; } = "";
    public string DocNo { get; set; } = "";
    /// <summary>Only for a bill of this branch: another branch's can't be opened (D2).</summary>
    public long? BillId { get; set; }
    public string BranchName { get; set; } = "";
    public string SupplierBillNo { get; set; } = "";
    public DateOnly? PayBy { get; set; }
    /// <summary>Above 0 the shop owes more.</summary>
    public decimal Amount { get; set; }
    public decimal Balance { get; set; }
}

/// <param name="CustomerBalance">The same party's account as a customer (D24; above 0 they owe the shop), 0 when there is none. Beside, never netted.</param>
public sealed record SupplierAccount(
    long SupplierId, string Name, string PartyCode, string? Phone, DateOnly Today, decimal Balance, decimal CustomerBalance, IReadOnlyList<SupplierAccountLine> Lines);
