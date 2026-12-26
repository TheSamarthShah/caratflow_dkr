namespace CaratFlow.Api.OldGold;

// The old gold book (D22, migration 130). Read models are classes with setters, as Dapper fills them column by column.

/// <summary>Where a packet is. Only the database moves it: a weighing, or the void of its bill.</summary>
public static class OldGoldPlaces
{
    public const string Counter = "COUNTER", Safe = "SAFE", Missing = "MISSING", Returned = "RETURNED";
    /// <summary>Migration 131: with a refiner or buyer, and what became of it.</summary>
    public const string Sent = "SENT", Melted = "MELTED", Sold = "SOLD", Used = "USED";
}

/// <summary>What the book lists. <c>OPEN</c>: still at the counter or missing, whatever the day. <c>GONE</c>: melted, sold or used.</summary>
public static class OldGoldShow
{
    public const string Open = "OPEN", Difference = "DIFFERENCE", Safe = "SAFE", Returned = "RETURNED", Sent = "SENT", Gone = "GONE", All = "ALL";
    public static readonly IReadOnlySet<string> Values = new HashSet<string>(StringComparer.Ordinal) { Open, Difference, Safe, Returned, Sent, Gone, All };
}

public static class OldGoldSettings
{
    /// <summary>Set with <c>client set-old-gold-limit</c>; seeded as 500. Missing or broken: 0, so every difference needs a reason.</summary>
    public const string DifferenceLimitKey = "old_gold_difference_limit";
    public const decimal MaxLimit = 100_000m;
}

// ---- requests ------------------------------------------------------------------------------------------------------------

/// <summary>What the second person found. Nothing else: the bill's figures are never sent by the browser, nor known to it yet.</summary>
/// <param name="Found">False: there is no such packet; the figures stay empty.</param>
public sealed record OldGoldCheckRequest(Guid? CheckKey, long? LotId, bool? Found, decimal? GrossWt, decimal? LessWt, decimal? TouchPercent);

public sealed record OldGoldReasonRequest(string? Reason);

public sealed record OldGoldListRequest(string? Show, DateOnly? From, DateOnly? To);

// ---- answers -------------------------------------------------------------------------------------------------------------

/// <summary>
/// A packet to be weighed. Deliberately WITHOUT weight, touch, value or description: the second person must not see what the
/// cashier typed (D22). <c>OldGoldTests</c> checks the answer's field names.
/// </summary>
public sealed class OldGoldWaiting
{
    public long Id { get; set; }
    public string LotNo { get; set; } = "";
    public string MetalType { get; set; } = "";
    public DateOnly TakenOn { get; set; }
    public string? TakenBy { get; set; }
    /// <summary>The signed-in user took it: somebody else must weigh it (only the owner may do it alone).</summary>
    public bool Mine { get; set; }
    public bool Missing { get; set; }
}

/// <summary>One weighing with the bill's figures beside it. It exists only once the weighing is stored.</summary>
public sealed class OldGoldCheckDto
{
    public long Id { get; set; }
    public int CheckNo { get; set; }
    public bool Found { get; set; }
    public decimal? GrossWt { get; set; }
    public decimal? LessWt { get; set; }
    public decimal? NetWt { get; set; }
    public decimal? TouchPercent { get; set; }
    public decimal? FineWt { get; set; }
    /// <summary>Weighed minus bill: below 0 the shop paid for more than it got.</summary>
    public decimal GrossDiffWt { get; set; }
    public decimal FineDiffWt { get; set; }
    public decimal DiffAmount { get; set; }
    public decimal LimitAmount { get; set; }
    public bool NeedsReason { get; set; }
    public bool SamePerson { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    public string CheckedBy { get; set; } = "";
    public string? Reason { get; set; }
}

public sealed class OldGoldMoveDto
{
    public string? FromPlace { get; set; }
    public string ToPlace { get; set; } = "";
    public DateTimeOffset MovedAt { get; set; }
    public string? MovedBy { get; set; }
}

/// <summary>A packet with the bill's figures, and its latest weighing if there is one.</summary>
public sealed class OldGoldLotDto
{
    public long Id { get; set; }
    public string LotNo { get; set; } = "";
    /// <summary>The bill it came with; null: a bar, melted from <see cref="FromBatchId"/>.</summary>
    public long? InvoiceId { get; set; }
    public long? FromBatchId { get; set; }
    /// <summary>The batch it was last sent out with.</summary>
    public long? SentBatchId { get; set; }
    /// <summary>Why it was taken out of the safe (place USED).</summary>
    public string? UseReason { get; set; }
    public DateOnly TakenOn { get; set; }
    public string? TakenBy { get; set; }
    public string Description { get; set; } = "";
    public string MetalType { get; set; } = "";
    public decimal GrossWt { get; set; }
    public decimal LessWt { get; set; }
    public decimal NetWt { get; set; }
    public decimal TouchPercent { get; set; }
    public decimal FineWt { get; set; }
    public decimal Amount { get; set; }
    public string Place { get; set; } = "";
    public int Checks { get; set; }
    public string? CheckedBy { get; set; }
    public decimal? FineDiffWt { get; set; }
    public decimal? DiffAmount { get; set; }
    /// <summary>The first weighing's difference, when there was more than one.</summary>
    public decimal? FirstDiffAmount { get; set; }
    /// <summary>The latest weighing needs a reason and has none yet.</summary>
    public bool ReasonMissing { get; set; }
    public bool SamePerson { get; set; }
}

/// <summary>What one person took in, over the listed days: how the owner sees a pattern, not one packet.</summary>
public sealed class OldGoldPerson
{
    public string? Name { get; set; }
    public int Packets { get; set; }
    public decimal Amount { get; set; }
    public int Open { get; set; }
    public decimal DiffAmount { get; set; }
}

public sealed record OldGoldList(IReadOnlyList<OldGoldLotDto> Lots, IReadOnlyList<OldGoldPerson> People);

public sealed record OldGoldDetail(OldGoldLotDto Lot, IReadOnlyList<OldGoldCheckDto> Checks, IReadOnlyList<OldGoldMoveDto> Moves);

/// <summary>The answer to a weighing: the first moment the second person sees the bill's figures.</summary>
public sealed record OldGoldCheckResult(OldGoldLotDto Lot, OldGoldCheckDto Check, bool AlreadySaved);
