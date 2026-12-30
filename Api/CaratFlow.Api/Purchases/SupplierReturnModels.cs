using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Purchases;

// Goods that go back to a supplier (D27 step 3, migration 135). Everything here shows cost prices: never for a cashier.

/// <summary>What a line of a return is.</summary>
public static class ReturnKinds
{
    /// <summary>A tagged piece.</summary>
    public const string Tag = "TAG";
    /// <summary>Pieces of a bill line that never got a tag: the tray goes straight back.</summary>
    public const string Untagged = "UNTAGGED";
    /// <summary>On the bill, never in the parcel: a claim, no goods move.</summary>
    public const string Missing = "MISSING";
}

/// <summary>The scales may differ from the books by this much per piece without a reason: what 132 allows, and the CHECK of 135.</summary>
public static class ReturnWeights
{
    public const decimal TolerancePerPiece = 0.010m;
    public static bool Differs(decimal gross, decimal? expected, int pieces) => expected is { } e && Math.Abs(gross - e) > TolerancePerPiece * pieces;
}

// ---- requests ------------------------------------------------------------------------------------------------------------

/// <param name="SupplierId">Whose return this is; null on the first scan, which decides it.</param>
public sealed record ReturnTagRequest(string? TagNo, long? SupplierId);

/// <param name="TagId">TAG only, with <paramref name="RowVersion"/>: edited since it was scanned means scan again.</param>
/// <param name="BillLineId">UNTAGGED and MISSING.</param>
/// <param name="GrossWt">Off the scales. MISSING: from the bill, and only when not everything that is left is claimed.</param>
/// <param name="GoodsAmount">Agreed with the supplier: at most the share.</param>
/// <param name="ShareGoods">The share as the screen showed it: if it moved meanwhile, nothing is saved.</param>
/// <param name="Reason">For whatever differs: weight, amount, or that it never came.</param>
public sealed record ReturnLineInput(
    string? Kind, long? TagId, int? RowVersion, long? BillLineId, int? Pieces, decimal? GrossWt, decimal? StoneWt, decimal? GoodsAmount, decimal? GstAmount,
    decimal? ShareGoods, decimal? ShareGst, string? Reason);

public sealed record ReturnPreviewRequest(long? SupplierId, IReadOnlyList<ReturnLineInput?>? Lines);

/// <param name="SaveKey">The browser's random key for this return: sent again after a lost answer, it answers the stored one.</param>
public sealed record SupplierReturnRequest(Guid? SaveKey, long? SupplierId, string? Note, IReadOnlyList<ReturnLineInput?>? Lines);

// ---- answers -------------------------------------------------------------------------------------------------------------

/// <summary>A scanned piece that may go back. Its weight is not in here: the scales are read first, then the screen shows the difference.</summary>
public sealed class ReturnPiece
{
    public long TagId { get; set; }
    public int RowVersion { get; set; }
    public string TagNo { get; set; } = "";
    public string? Huids { get; set; }
    public string CategoryName { get; set; } = "";
    public string PurityCode { get; set; } = "";
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    /// <summary>Null: imported or tagged by hand, so the amounts are typed.</summary>
    public long? BillId { get; set; }
    public string? BillNo { get; set; }
    public string? SupplierBillNo { get; set; }
}

/// <summary>A bill line with pieces that never got a tag.</summary>
public sealed class ReturnableLine
{
    public long BillLineId { get; set; }
    public long BillId { get; set; }
    public string BillNo { get; set; } = "";
    public string SupplierBillNo { get; set; } = "";
    public DateOnly SupplierBillDate { get; set; }
    public int LineNo { get; set; }
    public string CategoryName { get; set; } = "";
    public string PurityCode { get; set; } = "";
    public int PiecesLeft { get; set; }
    /// <summary>Closed with a reason before: these pieces may still go back, then they count as returned.</summary>
    public bool Closed { get; set; }
}

/// <param name="IsActive">Only an active supplier can get a return.</param>
/// <param name="HasGstin">No GSTIN: no GST credit note, and no GST on a piece without a bill.</param>
public sealed record ReturnSupplier(long SupplierId, string Name, bool IsActive, bool HasGstin, IReadOnlyList<ReturnableLine> Lines);

/// <summary>One line, worked out as the database will when it is saved.</summary>
/// <param name="ShareGoods">Null: a piece without a bill.</param>
/// <param name="MostGst">For the agreed goods amount: a hand may lower the GST, never raise it.</param>
/// <param name="ExpectedGrossWt">Only once a weight was sent: the scales decide, not the tag.</param>
/// <param name="NeedsReason">Something differs, so a reason must be given.</param>
public sealed record ReturnLineFigures(
    decimal? ShareGoods, decimal? ShareGst, decimal? MostGst, decimal? GoodsAmount, decimal? GstAmount, decimal? GrossWt, decimal? ExpectedGrossWt, bool WeightDiffers, bool NeedsReason);

/// <param name="Loss">The shares of the lines minus what the supplier gives for them.</param>
/// <param name="Problems">What a save would refuse now, with paths like <c>lines[2].grossWt</c>.</param>
public sealed record ReturnPreview(
    IReadOnlyList<ReturnLineFigures> Lines, int Pieces, int MissingPieces, decimal GrossWt, decimal GoodsAmount, decimal GstAmount, decimal TotalAmount, decimal Loss,
    IReadOnlyList<AppErrorDetail> Problems);

/// <param name="ExpectedGrossWt">The tag's weight then, or all that was left of the bill line; null: nobody knew.</param>
public sealed record SupplierReturnLineDto(
    int LineNo, string Kind, long? TagId, string? TagNo, string? Huids, long? BillLineId, long? BillId, string? BillNo, string? SupplierBillNo, DateOnly? SupplierBillDate,
    string CategoryName, string PurityCode, int Pieces, decimal GrossWt, decimal StoneWt, decimal NetWt, decimal? ExpectedGrossWt, bool WeightDiffers,
    decimal? ShareGoods, decimal? ShareGst, decimal GoodsAmount, decimal GstAmount, string? Reason);

/// <param name="CorrectsNo">Set: this document only takes that return back.</param>
/// <param name="CorrectedByNo">Set: this return was taken back by that one.</param>
/// <param name="GrossWt">Weighed, of the pieces that were sent: what the supplier signs for.</param>
/// <param name="Loss">Shares minus agreed amounts.</param>
/// <param name="IsConfirmation">The supplier had no GSTIN and there is no GST: a written confirmation closes it, not a GST credit note.</param>
/// <param name="Waits">Valid, and no valid note yet.</param>
/// <param name="CreditNotes">All that were entered, withdrawn ones too, in order.</param>
public sealed record SupplierReturnDto(
    long Id, string ReturnNo, DateOnly Day, long SupplierId, string SupplierName, string? SupplierGstin, string? SupplierPhone, string? SupplierAddress,
    int Pieces, int MissingPieces, decimal GrossWt, decimal GoodsAmount, decimal GstAmount, decimal TotalAmount, decimal Loss, string? Note,
    long? CorrectsId, string? CorrectsNo, long? CorrectedById, string? CorrectedByNo, IReadOnlyList<SupplierReturnLineDto> Lines,
    bool IsConfirmation, bool Waits, int WaitingDays, IReadOnlyList<CreditNoteDto> CreditNotes, InvoiceSeller Seller, DateTimeOffset CreatedAt, string CreatedBy, int Copies);

/// <param name="AlreadySaved">This key was saved before: nothing was written now, and this is the stored return.</param>
/// <param name="Different">With <paramref name="AlreadySaved"/>: the stored return is not what was sent now.</param>
public sealed record SupplierReturnResponse(SupplierReturnDto Return, bool AlreadySaved, bool Different);

/// <param name="CopyNo">1 = the original; 2 and up = reprints, and the paper says so.</param>
public sealed record SupplierReturnPrint(int CopyNo, DateTimeOffset PrintedAt, string PrintedBy, SupplierReturnDto Return);
