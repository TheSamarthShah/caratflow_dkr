using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Inventory.Counts;

/// <param name="CategoryId">Null: the whole branch.</param>
public sealed record StockCountStartRequest(long? CategoryId);

public sealed record StockCountCancelRequest(string? Reason);

/// <param name="ScanKey">Made by the browser per scan. The same key again is the same scan.</param>
/// <param name="Typed">The keys came too slowly for a scanner, or the text was pasted. A hint: the browser says so.</param>
/// <param name="WaitedMs">How long the scan waited on the PC for a connection.</param>
public sealed record StockCountScanRequest(Guid? ScanKey, string? Code, bool Typed, long WaitedMs);

/// <summary>
/// The answer to one scan: what was true at that moment. For another branch's piece and an unknown code only
/// <see cref="Code"/> is filled. Never anything about what is expected or missing.
/// </summary>
public sealed class StockCountScanAnswer
{
    public string Code { get; set; } = "";
    /// <summary>FOUND, SOLD, REMOVED, SENT_BACK, OTHER_BRANCH, OTHER_CATEGORY or UNKNOWN.</summary>
    public string Answer { get; set; } = "";
    /// <summary>This code was scanned before in this count: it is not counted again.</summary>
    public bool Repeat { get; set; }
    public string? FirstBy { get; set; }
    public DateTimeOffset? FirstAt { get; set; }
    public string? CategoryName { get; set; }
    public string? PurityCode { get; set; }
    public decimal? GrossWt { get; set; }
    /// <summary>SOLD: the bill. SENT_BACK: the return.</summary>
    public string? BillNo { get; set; }
    public string? RemovedReason { get; set; }
}

/// <summary>The branch's open count, for the scanning screen. <see cref="Count"/> is null when none is open.</summary>
public sealed record OpenStockCountResponse(OpenStockCount? Count);

/// <summary>What everyone who scans may see: how many were scanned, never how many are expected.</summary>
public sealed class OpenStockCount
{
    public long Id { get; set; }
    public string? CategoryName { get; set; }
    public DateOnly StartedOn { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public string StartedBy { get; set; } = "";
    /// <summary>Started on an earlier Indian day: the longer it stays open, the less its result says.</summary>
    public bool FromEarlierDay { get; set; }
    /// <summary>Different codes scanned so far, by everyone.</summary>
    public int Scanned { get; set; }
    public int ScannedByMe { get; set; }
}

public sealed class StockCountHead
{
    public long Id { get; set; }
    public string? CategoryName { get; set; }
    public string Status { get; set; } = "";
    public DateOnly StartedOn { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public string StartedBy { get; set; } = "";
    public DateOnly? EndedOn { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? EndedBy { get; set; }
    public string? CancelReason { get; set; }
    public bool FromEarlierDay { get; set; }
}

/// <summary>Pieces and weights of one group in one purity. PurityCode is null for codes without details: no weights then.</summary>
public sealed record StockCountTotal(string Outcome, string? PurityCode, int Pieces, decimal GrossWt, decimal NetWt, decimal FineWt);

/// <summary>Who scanned: a last look before closing that nobody is still at it.</summary>
public sealed record StockCountScanner(string Name, int Pieces, DateTimeOffset LastAt);

/// <param name="Totals">Null while the count is open, for someone who may not close it.</param>
/// <param name="Typed">Pieces that nobody read with a scanner.</param>
/// <param name="Moved">Found pieces that arrived or moved during the count.</param>
/// <param name="Relabelled">Found pieces whose label had been printed more than once by then (D26).</param>
public sealed record StockCountDto(
    StockCountHead Head, IReadOnlyList<StockCountTotal>? Totals, int? Typed, int? Moved, int? Relabelled,
    IReadOnlyList<StockCountScanner>? Scanners);

/// <param name="AlreadyEnded">Someone (or this same request, whose answer was lost) ended it before. Nothing changed now.</param>
public sealed record StockCountEndResponse(StockCountDto Count, bool AlreadyEnded);

public sealed record StockCountListRequest(IReadOnlyList<GridSort>? Sort, GridPage? Page);

/// <summary>The three numbers are null while the count is open.</summary>
public sealed class StockCountListItem
{
    public long Id { get; set; }
    public string? CategoryName { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public string StartedBy { get; set; } = "";
    public DateTimeOffset? EndedAt { get; set; }
    public string? EndedBy { get; set; }
    public string? CancelReason { get; set; }
    public bool FromEarlierDay { get; set; }
    public int? Missing { get; set; }
    public int? ToCheck { get; set; }
    public int? Unexpected { get; set; }
}

/// <param name="Group">An outcome, TYPED, MOVED or RELABELLED; null: every row that is not a plain found piece (for the print).</param>
public sealed record StockCountPiecesRequest(string? Group, IReadOnlyList<GridSort>? Sort, GridPage? Page);

public sealed class StockCountPieceDto
{
    public string Code { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string? Why { get; set; }
    public bool Moved { get; set; }
    public bool Typed { get; set; }
    public long? TagId { get; set; }
    public string? CategoryName { get; set; }
    public string? PurityCode { get; set; }
    public decimal? GrossWt { get; set; }
    public decimal? NetWt { get; set; }
    public decimal? FineWt { get; set; }
    public DateTimeOffset? ScannedAt { get; set; }
    public string? ScannedBy { get; set; }
    /// <summary>The latest movement when the count ended (now, while it is open), with who, when, why and the bill.</summary>
    public string? MovementType { get; set; }
    public DateTimeOffset? MovementAt { get; set; }
    public string? MovementBy { get; set; }
    public string? MovementReason { get; set; }
    public string? MovementBillNo { get; set; }
    /// <summary>MISSING and TO_CHECK: what happened to it AFTER the count ended. As of now, never stored.</summary>
    public string? SinceType { get; set; }
    public DateTimeOffset? SinceAt { get; set; }
    public string? SinceBillNo { get; set; }
    /// <summary>MISSING: estimates it is on that never became a bill for it (D19), as of now.</summary>
    public string? Estimates { get; set; }
    /// <summary>How often its label was printed until the count ended (D26), and the last time. Null: not known (an older count).</summary>
    public int? LabelPrints { get; set; }
    public DateTimeOffset? LabelLastAt { get; set; }
    public string? LabelLastBy { get; set; }
}
