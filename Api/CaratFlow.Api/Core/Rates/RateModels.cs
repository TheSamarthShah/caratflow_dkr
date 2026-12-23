using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Rates;

/// <summary>One row of core.daily_rates: the price of one purity from <see cref="EffectiveFrom"/> on.</summary>
public sealed class DailyRate : IHasRowVersion
{
    public long Id { get; set; }
    /// <summary>NULL = applies to every branch; otherwise only to that branch (D12).</summary>
    public long? BranchId { get; set; }
    public long PurityId { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; }
    public decimal SellRatePerGram { get; set; }   // NUMERIC(12,4) (D5: a rate, not money)
    public decimal BuyRatePerGram { get; set; }    // NUMERIC(12,4)
    public DateTimeOffset CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public int? RowVersion { get; set; }
}

/// <summary>The rate in force for a purity at one moment (<see cref="RateRepository.CurrentAsync"/>).</summary>
public sealed record CurrentRate(long Id, long PurityId, decimal SellRatePerGram, decimal BuyRatePerGram, DateTimeOffset EffectiveFrom);

/// <summary>
/// One chip of the top bar (M3): the SELLING rate per gram in force now, or null when the purity has none yet.
/// <c>StartedToday</c>: it took effect on today's Indian calendar day; otherwise the counter says "Set today's rate".
/// Display only: a bill always gets its rate from the server's pricing (<see cref="RateRepository.CurrentAsync"/>).
/// </summary>
public sealed record TopBarRate(
    string PurityCode,
    string PurityName,
    string MetalType,
    decimal? RatePerGram,
    DateTimeOffset? EffectiveFrom,
    bool StartedToday);

/// <summary>The top bar's rates and the server time they were read at.</summary>
public sealed record CurrentRatesResponse(DateTimeOffset At, IReadOnlyList<TopBarRate> Rates);

/// <summary>A purity's identity, for the top bar.</summary>
public sealed record PurityRef(long Id, string Code, string Name, string MetalType);

/// <summary>A row of the rates list and of the rate history report.</summary>
public sealed record RateListItem(
    long Id,
    DateTimeOffset EffectiveFrom,
    long PurityId,
    string PurityCode,
    string PurityName,
    string MetalType,
    decimal SellRatePerGram,
    decimal BuyRatePerGram,
    bool AllBranches,
    string? BranchName,
    string? CreatedBy);

/// <summary>What the rate form shows. Read-only after save: a correction is a newer entry (D12).</summary>
public sealed record RateDto(
    long Id,
    long PurityId,
    string PurityCode,
    string PurityName,
    DateTimeOffset EffectiveFrom,
    decimal SellRatePerGram,
    decimal BuyRatePerGram,
    bool AllBranches,
    string? BranchName,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    int RowVersion);

/// <summary>A new rate. <c>EffectiveFrom</c> null = now (server clock).</summary>
public sealed record RateSaveItem(
    long? PurityId,
    decimal? SellRatePerGram,
    decimal? BuyRatePerGram,
    DateTimeOffset? EffectiveFrom,
    bool AllBranches);

/// <summary>Rate history filters. Dates are Indian calendar days (business dates), both inclusive.</summary>
public sealed record RateHistoryRequest(
    long? PurityId,
    DateOnly? FromDate,
    DateOnly? ToDate,
    GridQueryRequest? Query);

/// <summary>A page of history rows plus footer totals over ALL matching rows (field → value).</summary>
public sealed record RateHistoryResponse(
    IReadOnlyList<RateListItem> Rows,
    IReadOnlyDictionary<string, decimal?> Totals);
