using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Core.Rates;

/// <summary>
/// Daily metal rates (D12): add-only. A wrong rate is corrected by entering a newer one, so the rate a bill
/// was made with stays in the history exactly as it was. New rates belong to the current branch unless marked
/// "all branches" (branch_id NULL).
/// </summary>
[Scoped]
public sealed class RateService(
    RateRepository repository, TransactionRunner transactions, IClientContext context, TimeProvider clock, IUserAccessService access)
{
    /// <summary>Clock skew allowed between "now" on the counter and on the server for effectiveFrom.</summary>
    private static readonly TimeSpan BackdateTolerance = TimeSpan.FromMinutes(5);

    /// <summary>The longest history one report may span (keeps the report a quick indexed range read).</summary>
    private const int MaxHistoryDays = 366;
    private const int DefaultHistoryDays = 30;

    /// <summary>
    /// The top bar's purities, in chip order: 22K and 18K gold, fine silver. Fixed for now (no setting, M3); the
    /// UI shows gold per 10 g and silver per kg.
    /// </summary>
    public static readonly IReadOnlyList<string> TopBarPurityCodes = ["AU916", "AU750", "AG999"];

    /// <summary>
    /// The rate in force NOW for each top-bar purity, through <see cref="RateRepository.CurrentAsync"/>: the same rule
    /// as bill pricing (this branch's own or an all-branches rate, newest start not in the future), never a copy.
    /// </summary>
    public async Task<CurrentRatesResponse> CurrentAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = now.ToIstDate();
        var purities = (await repository.ActivePuritiesAsync(TopBarPurityCodes, ct)).ToDictionary(p => p.Code);
        var current = await repository.CurrentAsync(purities.Values.Select(p => p.Id).ToArray(), context.BranchId, now, null, ct);

        var rates = new List<TopBarRate>();
        foreach (var code in TopBarPurityCodes)
        {
            if (!purities.TryGetValue(code, out var purity)) continue; // discontinued: no chip that could never be set
            var rate = current.GetValueOrDefault(purity.Id);
            rates.Add(new TopBarRate(purity.Code, purity.Name, purity.MetalType, rate?.SellRatePerGram, rate?.EffectiveFrom,
                rate is not null && rate.EffectiveFrom.ToIstDate() == today));
        }
        return new CurrentRatesResponse(now, rates);
    }

    public Task<PagedResult<RateListItem>> ListAsync(GridQueryRequest query, CancellationToken ct) =>
        repository.ListAsync(query, context.BranchId, ct);

    public async Task<RateDto> GetAsync(long id, CancellationToken ct)
    {
        var rate = await repository.GetVisibleAsync(id, context.BranchId, ct);
        if (rate is null) AppErrors.NotFound(MessageCodes.RateNotFound, new { Id = id });
        return rate;
    }

    public async Task<MasterSaveResponse<long>> SaveAsync(SaveObj<RateSaveItem> changes, CancellationToken ct)
    {
        if (changes.Update.Count > 0 || changes.Delete.Count > 0) AppErrors.BusinessRule(MessageCodes.RateAddOnly);
        if (changes.Add.Count != 1) AppErrors.Validation(MessageCodes.ValidationError, field: "changes");

        var item = changes.Add[0];
        var now = clock.GetUtcNow();
        Validate(item, now);
        // "rates.add" was checked by the endpoint; a rate for every branch needs more (OWNER / ADMIN).
        if (item.AllBranches) await access.RequireAsync(Permissions.RatesAddAllBranches, field: "allBranches", ct);

        var rate = new DailyRate
        {
            PurityId = item.PurityId!.Value,
            SellRatePerGram = item.SellRatePerGram!.Value,
            BuyRatePerGram = item.BuyRatePerGram!.Value,
            // Stored as an instant (TIMESTAMPTZ, UTC); the UI shows it in IST.
            EffectiveFrom = (item.EffectiveFrom ?? now).ToUniversalTime(),
            BranchId = item.AllBranches ? null : context.BranchId,
        };

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            if (!await repository.PurityIsActiveAsync(rate.PurityId, scope, token))
                AppErrors.Validation(MessageCodes.PurityNotFound, field: "purityId");

            var saveObj = new SaveObj<DailyRate>();
            saveObj.Add.Add(rate);
            var result = await repository.SaveAsync(saveObj, scope, token);
            return new MasterSaveResponse<long>(
                result.InsertedKeys,
                (result.RowVersions ?? new Dictionary<long, int>()).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value));
        }, ct);
    }

    public async Task<(RateHistoryResponse Result, PaginationMeta Meta)> HistoryAsync(RateHistoryRequest request, CancellationToken ct)
    {
        // Blank dates: "to" = today on the Indian calendar, "from" = 30 days before "to" (DefaultHistoryDays).
        var to = request.ToDate ?? clock.TodayIst();
        var from = request.FromDate ?? to.AddDays(-(DefaultHistoryDays - 1));

        var errors = new FieldErrors();
        if (request.PurityId is null) errors.Add(MessageCodes.FieldRequired, "purityId");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "toDate");
        else if (to.DayNumber - from.DayNumber >= MaxHistoryDays) errors.Add(MessageCodes.DateRangeTooLong, "toDate", new { days = MaxHistoryDays });
        errors.ThrowIfAny();

        var (page, avgSell, avgBuy) = await repository.HistoryAsync(
            request.PurityId!.Value, from, to,
            request.Query ?? new GridQueryRequest(null, null, null, null), context.BranchId, ct);

        // A calculated value: rounded to the column's scale (4), half away from zero (AGENTS.md).
        // An average of ENTRIES, not time-weighted: a rate that stood for a week counts once.
        static decimal? Round4(decimal? v) => v is { } d ? Math.Round(d, 4, MidpointRounding.AwayFromZero) : null;
        return (new RateHistoryResponse(page.Rows, new Dictionary<string, decimal?>
        {
            ["sellRatePerGram"] = Round4(avgSell),
            ["buyRatePerGram"] = Round4(avgBuy),
        }), page.Meta);
    }

    private static void Validate(RateSaveItem item, DateTimeOffset now)
    {
        var errors = new FieldErrors();
        if (item.PurityId is null) errors.Add(MessageCodes.FieldRequired, "purityId");
        RateField(errors, "sellRatePerGram", item.SellRatePerGram);
        RateField(errors, "buyRatePerGram", item.BuyRatePerGram);

        // Buying old metal above the selling rate is a typing slip (swapped fields), never a business case.
        if (!errors.Has("sellRatePerGram") && !errors.Has("buyRatePerGram") && item.BuyRatePerGram > item.SellRatePerGram)
            errors.Add(MessageCodes.RateBuyAboveSell, "buyRatePerGram");

        // Backdating would rewrite which rate was "current" when earlier bills were made.
        if (item.EffectiveFrom is { } at && at < now - BackdateTolerance)
            errors.Add(MessageCodes.RateBackdated, "effectiveFrom");

        errors.ThrowIfAny();
    }

    private static void RateField(FieldErrors errors, string field, decimal? value)
    {
        if (value is null) { errors.Add(MessageCodes.FieldRequired, field); return; }
        if (value == 0) { errors.Add(MessageCodes.ValueMustBePositive, field); return; }
        errors.Decimal(field, value, precision: 12, scale: 4); // NUMERIC(12,4): negative / >4 decimals / too large
    }
}
