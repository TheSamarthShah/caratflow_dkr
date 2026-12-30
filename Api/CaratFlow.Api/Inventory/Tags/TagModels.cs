using System.Text.Json.Serialization;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Inventory.Labels;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>Values of <c>inventory.tag.status</c>. Only billing sets SOLD (through <see cref="TagStockService.ClaimAsync"/>), only a return to the supplier SENT_BACK (migration 135).</summary>
public static class TagStatus
{
    public const string InStock = "IN_STOCK";
    public const string Sold = "SOLD";
    public const string Removed = "REMOVED";
    public const string SentBack = "SENT_BACK";
}

/// <summary>Values of <c>inventory.stock_movement.movement_type</c>.</summary>
public static class MovementTypes
{
    public const string Entry = "ENTRY";
    /// <summary>A weight correction of an IN_STOCK tag; its weights are new minus old.</summary>
    public const string Adjust = "ADJUST";
    public const string Transfer = "TRANSFER";
    public const string Remove = "REMOVE";
    public const string Sale = "SALE";
    /// <summary>A voided bill's piece back in stock (migration 116). Its ref_doc_* name the voided bill.</summary>
    public const string SaleVoid = "SALE_VOID";
    /// <summary>Back to its supplier, and that return taken back (migration 135). ref_doc_* name the document.</summary>
    public const string SentBack = "SENT_BACK", BackVoid = "BACK_VOID";
}

/// <summary>Row of <c>inventory.tag</c>: one physical piece.</summary>
public sealed class Tag : IHasRowVersion
{
    public long Id { get; set; }
    public string TagNo { get; set; } = "";
    public long BranchId { get; set; }
    public long CategoryId { get; set; }
    public long PurityId { get; set; }
    public decimal TouchPercent { get; set; }   // copied from the purity at save
    public decimal GrossWt { get; set; }        // NUMERIC(12,3) grams, entered
    public decimal StoneWt { get; set; }        // sum of the stone lines' rounded grams
    public decimal NetWt { get; set; }          // gross − stone, exact
    public decimal FineWt { get; set; }         // round(net × touch / 100, 3)
    public string MakingType { get; set; } = "";
    public decimal MakingValue { get; set; }
    public long? SupplierId { get; set; }
    public decimal? CostAmount { get; set; }    // NUMERIC(14,2); only for stock.viewCost
    public string Status { get; set; } = TagStatus.InStock;
    public DateOnly ReceivedOn { get; set; }
    public string? RemovedReason { get; set; }
    public string? Remarks { get; set; }
    /// <summary>The key of the save that made this tag (migration 121); never changed afterwards.</summary>
    public Guid? SaveKey { get; set; }
    /// <summary>The purchase bill's line it was tagged from (migration 132); never changed afterwards.</summary>
    public long? PurchaseLineId { get; set; }
    public int? RowVersion { get; set; }
}

/// <summary>Row of <c>inventory.tag_stone</c>.</summary>
public sealed class TagStone : IHasRowVersion
{
    public long Id { get; set; }
    public long TagId { get; set; }
    public short LineNo { get; set; }
    public long StoneTypeId { get; set; }
    public int Pieces { get; set; }
    public decimal Weight { get; set; }         // in WeightUnit, 3 decimals
    public string WeightUnit { get; set; } = "";
    public decimal WeightG { get; set; }        // grams, rounded per line
    public decimal? Rate { get; set; }          // per WeightUnit, NUMERIC(12,4)
    public decimal Amount { get; set; }         // NUMERIC(14,2)
    public int? RowVersion { get; set; }
}

/// <summary>Row of <c>inventory.tag_huid</c>.</summary>
public sealed class TagHuid : IHasRowVersion
{
    public long Id { get; set; }
    public long TagId { get; set; }
    public string Huid { get; set; } = "";
    public int? RowVersion { get; set; }
}

// ---- Save: one payload per tag, as CfScreenParts.saveObj() builds it --------------------------------------

/// <summary>
/// The tag screen's save: the header form's value plus the two grids' changes. Messages come back with paths
/// the screen routes to the right part: <c>header.grossWt</c>, <c>stones.add[1].weight</c>, <c>huids.add[0].huid</c>.
/// </summary>
public sealed record TagSaveRequest(TagHeaderInput? Header, SaveObj<TagStoneInput>? Stones, SaveObj<TagHuidInput>? Huids);

/// <summary>
/// <c>StoneWt</c>, <c>NetWt</c>, <c>FineWt</c> are what the screen calculated: optional, and refused when they differ
/// from the server's (<c>WEIGHT_MISMATCH</c>), which means the screen and server formulas disagree.
/// <c>Id</c> null = a new tag; the server assigns the tag number.
/// <c>SaveKey</c>: the screen's random key for a NEW piece, the same on every repeat of its save; a repeat answers the
/// tag already stored (migration 121). Ignored on an edit.
/// <c>PurchaseLineId</c>: a NEW piece of this purchase line (D27). Supplier and cost then come from the bill, whatever is sent.
/// </summary>
public sealed record TagHeaderInput(
    long? Id,
    int? RowVersion,
    long? CategoryId,
    long? PurityId,
    decimal? GrossWt,
    decimal? StoneWt,
    decimal? NetWt,
    decimal? FineWt,
    string? MakingType,
    decimal? MakingValue,
    long? SupplierId,
    decimal? CostAmount,
    DateOnly? ReceivedOn,
    string? Remarks,
    Guid? SaveKey = null,
    long? PurchaseLineId = null);

/// <summary>A stone line. <c>WeightG</c> and (with a rate) <c>Amount</c> are checked like the header weights.</summary>
public sealed record TagStoneInput(
    long? Id, int? RowVersion, long? StoneTypeId, int? Pieces, decimal? Weight, string? WeightUnit, decimal? WeightG,
    decimal? Rate, decimal? Amount);

public sealed record TagHuidInput(long? Id, int? RowVersion, string? Huid);

/// <summary>The saved tag as it is now, plus non-blocking warnings (message codes, e.g. HUID_MISSING).</summary>
public sealed record TagSaveResponse(TagDto Tag, IReadOnlyList<string> Warnings);

// ---- Read --------------------------------------------------------------------------------------------------

/// <summary>
/// A tag as the screen loads it. <c>CostAmount</c> is left out of the JSON entirely (not sent as null) for a user
/// without <c>stock.viewCost</c>: the service never fills it for them.
/// </summary>
public sealed record TagDto(
    long Id,
    string TagNo,
    long BranchId,
    string BranchName,
    long CategoryId,
    string CategoryName,
    long PurityId,
    string PurityCode,
    string MetalType,
    decimal TouchPercent,
    decimal GrossWt,
    decimal StoneWt,
    decimal NetWt,
    decimal FineWt,
    string MakingType,
    decimal MakingValue,
    long? SupplierId,
    string? SupplierName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CostAmount,
    string Status,
    DateOnly ReceivedOn,
    string? RemovedReason,
    string? Remarks,
    int RowVersion,
    IReadOnlyList<TagStoneDto> Stones,
    IReadOnlyList<TagHuidDto> Huids,
    IReadOnlyList<StockMovementDto> Movements,
    // Labels printed for it, newest first, and whether the last one is out of date (D26). Like the cost, left out of the
    // JSON for whoever may not see them (stock.countView): a cashier is not told what is noticed.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<TagLabelCopy>? Labels,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? LabelOutdated,
    // The purchase bill it was tagged from (D27), for who may see its cost. The id only when it is this branch's bill.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PurchaseLineId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PurchaseBillId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PurchaseBillNo);

public sealed record TagStoneDto(
    long Id, short LineNo, long StoneTypeId, string StoneTypeName, int Pieces, decimal Weight, string WeightUnit,
    decimal WeightG, decimal? Rate, decimal Amount, int RowVersion);

public sealed record TagHuidDto(long Id, string Huid, int RowVersion);

/// <param name="RefDocNo">The number of the bill, or of the return to the supplier.</param>
public sealed record StockMovementDto(
    long Id, string MovementType, string? FromBranchName, string? ToBranchName, decimal GrossWt, decimal NetWt,
    decimal FineWt, string? Reason, string? RefDocType, long? RefDocId, string? RefDocNo, DateTimeOffset CreatedAt, string? CreatedBy);

/// <summary>One row of the stock list. <c>CostAmount</c>: as in <see cref="TagDto"/>.</summary>
public sealed record TagListItem(
    long Id,
    string TagNo,
    long CategoryId,
    string CategoryName,
    long PurityId,
    string PurityCode,
    decimal GrossWt,
    decimal StoneWt,
    decimal NetWt,
    decimal FineWt,
    string MakingType,
    decimal MakingValue,
    string? SupplierName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CostAmount,
    string Status,
    DateOnly ReceivedOn,
    string? Huids,
    int RowVersion);

/// <summary>
/// Totals of every tag matching the list's filters (not just the page), one row per purity. Fine weight is only
/// ever added up within one purity: grams of gold and grams of silver don't add.
/// Sums of stored 3-decimal values: exact, nothing rounded.
/// </summary>
public sealed record PurityStockTotal(
    long PurityId, string PurityCode, string PurityName, string MetalType, int Pieces, decimal GrossWt, decimal NetWt, decimal FineWt);

/// <summary>A page of the stock list plus the per-purity totals over all matching rows.</summary>
public sealed record StockListResponse(IReadOnlyList<TagListItem> Rows, IReadOnlyList<PurityStockTotal> ByPurity);

public sealed record TagTransferRequest(int? RowVersion, long? ToBranchId);
public sealed record TagRemoveRequest(int? RowVersion, string? Reason);

/// <summary>Result of a transfer or removal: the tag's new row version.</summary>
public sealed record TagMoveResponse(long Id, int RowVersion);

/// <summary>
/// One tag billing wants to sell, with the <c>row_version</c> the counter read when it scanned and priced it
/// (stored on the line as <c>tag_row_version</c>). The claim refuses the tag if that version has moved on.
/// </summary>
public sealed record TagClaim(long TagId, int RowVersion);

/// <summary>
/// A tag as billing prices it before anything is claimed. <c>StoneAmount</c> is the sum of its stone lines' amounts
/// (each already rounded). <c>CategoryName</c>, <c>PurityName</c> and <c>Huids</c> ('ABC123, DEF456', null when none)
/// are what a posted line copies (D18 "Seller snapshot").
/// </summary>
public sealed record BillableTag(
    long Id, string TagNo, long CategoryId, long PurityId, string PurityCode, decimal TouchPercent, decimal GrossWt,
    decimal StoneWt, decimal NetWt, decimal FineWt, string MakingType, decimal MakingValue, string Status, int RowVersion,
    decimal StoneAmount, string CategoryName, string PurityName, string? Huids)
{
    public ClaimedTag ToClaimed() => new(
        Id, TagNo, CategoryId, PurityId, TouchPercent, GrossWt, StoneWt, NetWt, FineWt, MakingType, MakingValue);
}

/// <summary>What billing gets back for a claimed tag: the stored values the invoice line is built from.</summary>
public sealed record ClaimedTag(
    long Id, string TagNo, long CategoryId, long PurityId, decimal TouchPercent, decimal GrossWt, decimal StoneWt,
    decimal NetWt, decimal FineWt, string MakingType, decimal MakingValue);
