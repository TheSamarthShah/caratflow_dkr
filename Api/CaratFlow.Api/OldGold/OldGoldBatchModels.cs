namespace CaratFlow.Api.OldGold;

// Old gold that leaves the safe (D22, step 2, migration 131).

public static class OldGoldOutcomes
{
    /// <summary>A bar came back, it was sold, or it came back as it was.</summary>
    public const string Melted = "MELTED", Sold = "SOLD", Back = "BACK";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Melted, Sold, Back };
}

// ---- requests ------------------------------------------------------------------------------------------------------------

/// <param name="PartyId">Who gets it: a refiner, karigar or buyer from the party master.</param>
/// <param name="PaperNo">The delivery challan or other paper that goes along.</param>
public sealed record OldGoldSendRequest(Guid? BatchKey, long? PartyId, IReadOnlyList<long>? LotIds, string? PaperNo, string? Note);

/// <param name="Show">OUT: no result yet, whatever the day. ALL: sent on the days asked for.</param>
public sealed record OldGoldBatchListRequest(string? Show, DateOnly? From, DateOnly? To);

/// <summary>What became of a batch. The expected weight, the loss and the bar's packet are worked out by the database.</summary>
public sealed record OldGoldResultRequest(
    Guid? ResultKey, string? Outcome, decimal? BarWt, decimal? TouchPercent, decimal? Charges, decimal? SaleAmount, string? PaperNo, string? Note);

// ---- answers -------------------------------------------------------------------------------------------------------------

/// <summary>A packet or bar in the safe. Weights: its last weighing, which is what must come back.</summary>
public sealed class OldGoldSafeLot
{
    public long Id { get; set; }
    public string LotNo { get; set; } = "";
    public string MetalType { get; set; } = "";
    public DateOnly TakenOn { get; set; }
    public string Description { get; set; } = "";
    public bool Bar { get; set; }
    public decimal GrossWt { get; set; }
    public decimal FineWt { get; set; }
    public decimal Amount { get; set; }
}

/// <param name="YoungDays">A packet younger than this gets a warning, never a refusal: once it is melted, its bill can't be voided.</param>
public sealed record OldGoldSafe(DateOnly Today, int YoungDays, IReadOnlyList<OldGoldSafeLot> Lots);

public sealed class OldGoldBatchDto
{
    public long Id { get; set; }
    public string BatchNo { get; set; } = "";
    public string PartyName { get; set; } = "";
    public string MetalType { get; set; } = "";
    public DateOnly SentOn { get; set; }
    public string SentBy { get; set; } = "";
    public string? PaperNo { get; set; }
    public string? Note { get; set; }
    public int Packets { get; set; }
    public decimal GrossWt { get; set; }
    /// <summary>Fine grams by the last weighings: what must come back.</summary>
    public decimal FineWt { get; set; }
    /// <summary>What the shop gave for the packets.</summary>
    public decimal Amount { get; set; }

    // The result; Outcome null: still out.
    public string? Outcome { get; set; }
    public DateOnly? DoneOn { get; set; }
    public string? DoneBy { get; set; }
    public decimal? BarWt { get; set; }
    public decimal? TouchPercent { get; set; }
    public decimal? FineBackWt { get; set; }
    /// <summary>Expected minus came back, in fine grams; below 0 more came back than expected.</summary>
    public decimal? LossWt { get; set; }
    public decimal? LossPercent { get; set; }
    public decimal? Charges { get; set; }
    public decimal? SaleAmount { get; set; }
    public string? ResultPaperNo { get; set; }
    public string? ResultNote { get; set; }
    /// <summary>The bar's packet number, to be written on it.</summary>
    public string? BarNo { get; set; }
}

/// <summary>One receiver's meltings over the listed days: a loss that keeps coming back shows here, not in one batch.</summary>
public sealed class OldGoldReceiver
{
    public string Name { get; set; } = "";
    public int Batches { get; set; }
    public decimal ExpectedWt { get; set; }
    public decimal BackWt { get; set; }
    public decimal LossWt { get; set; }
    public decimal? LossPercent { get; set; }
}

public sealed record OldGoldBatchList(DateOnly Today, IReadOnlyList<OldGoldBatchDto> Batches, IReadOnlyList<OldGoldReceiver> Receivers);

public sealed class OldGoldBatchLot
{
    public long LotId { get; set; }
    public string LotNo { get; set; } = "";
    public DateOnly TakenOn { get; set; }
    public decimal GrossWt { get; set; }
    public decimal FineWt { get; set; }
    public decimal Amount { get; set; }
}

public sealed record OldGoldBatchDetail(OldGoldBatchDto Batch, IReadOnlyList<OldGoldBatchLot> Lots);
public sealed record OldGoldBatchAnswer(OldGoldBatchDetail Detail, bool AlreadySaved);
