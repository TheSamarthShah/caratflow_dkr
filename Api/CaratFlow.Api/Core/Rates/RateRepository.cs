using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Core.Rates;

/// <summary>
/// core.daily_rates. Add-only (D12): <see cref="UpdateColumns"/> is empty and migration 107 refuses UPDATE and
/// DELETE in the database too, so a rate that bills were made with can never change afterwards.
/// </summary>
[Scoped]
public sealed class RateRepository(IClientDb db) : BaseRepository<DailyRate, long>(db)
{
    protected override string TableName => "core.daily_rates";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } =
        ["branch_id", "purity_id", "effective_from", "sell_rate_per_gram", "buy_rate_per_gram"];

    protected override IReadOnlyList<string> UpdateColumns { get; } = [];

    protected override long GetKey(DailyRate entity) => entity.Id;

    protected override object MapToParameters(DailyRate r) => new
    {
        id = r.Id,
        branch_id = r.BranchId,
        purity_id = r.PurityId,
        effective_from = r.EffectiveFrom,
        sell_rate_per_gram = r.SellRatePerGram,
        buy_rate_per_gram = r.BuyRatePerGram,
    };

    /// <summary>List and report whitelist: UI field → SQL. Dates filter by the Indian calendar day.</summary>
    public static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["effectiveFrom"] = new("r.effective_from", GridColumnType.TimestampAsIstDate),
        ["purityId"] = new("r.purity_id", GridColumnType.Number),
        ["purityCode"] = new("m.code", GridColumnType.Text),
        ["purityName"] = new("m.name", GridColumnType.Text),
        ["metalType"] = new("m.metal_type", GridColumnType.Text),
        ["sellRatePerGram"] = new("r.sell_rate_per_gram", GridColumnType.Number),
        ["buyRatePerGram"] = new("r.buy_rate_per_gram", GridColumnType.Number),
        ["allBranches"] = new("(r.branch_id IS NULL)", GridColumnType.Boolean),
        ["branchName"] = new("b.name", GridColumnType.Text),
        ["createdBy"] = new("r.created_by", GridColumnType.Text),
    }, defaultOrder: "r.effective_from DESC", tieBreaker: "r.id DESC");

    private const string From = """
        core.daily_rates r
        JOIN core.metal_purities m ON m.id = r.purity_id
        LEFT JOIN core.branches b ON b.id = r.branch_id
        """;

    // Column order = RateListItem's constructor (Dapper maps a positional record by its constructor).
    private const string ListSelect = """
        r.id AS "Id", r.effective_from AS "EffectiveFrom", r.purity_id AS "PurityId", m.code AS "PurityCode",
        m.name AS "PurityName", m.metal_type AS "MetalType", r.sell_rate_per_gram AS "SellRatePerGram",
        r.buy_rate_per_gram AS "BuyRatePerGram", (r.branch_id IS NULL) AS "AllBranches", b.name AS "BranchName",
        r.created_by AS "CreatedBy"
        """;

    /// <summary>Branch isolation (D2): rates for every branch plus this branch's own.</summary>
    private const string Visible = "(r.branch_id IS NULL OR r.branch_id = @cf_branch)";

    public async Task<PagedResult<RateListItem>> ListAsync(GridQueryRequest query, long branchId, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("cf_branch", branchId);
        var grid = GridQuerySql.Build(query, ListMap, p);

        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<RateListItem>(ListSelect, From, Visible, grid, ct);
    }

    public async Task<RateDto?> GetVisibleAsync(long id, long branchId, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<RateDto>(new CommandDefinition($"""
            SELECT r.id AS "Id", r.purity_id AS "PurityId", m.code AS "PurityCode", m.name AS "PurityName",
                   r.effective_from AS "EffectiveFrom", r.sell_rate_per_gram AS "SellRatePerGram",
                   r.buy_rate_per_gram AS "BuyRatePerGram", (r.branch_id IS NULL) AS "AllBranches",
                   b.name AS "BranchName", r.created_at AS "CreatedAt", r.created_by AS "CreatedBy",
                   r.row_version AS "RowVersion"
            FROM {From}
            WHERE r.id = @Id AND {Visible}
            """, new { Id = id, cf_branch = branchId }, cancellationToken: ct));
    }

    /// <summary>
    /// The rate in force at <paramref name="at"/> for each purity: the newest <c>effective_from</c> that is not in the
    /// future, among this branch's rates and those for all branches. A purity without one is missing from the result.
    /// Whichever was entered to start later wins, so a newer all-branches rate replaces the branch's own.
    /// </summary>
    public async Task<IReadOnlyDictionary<long, CurrentRate>> CurrentAsync(
        IReadOnlyCollection<long> purityIds, long branchId, DateTimeOffset at, ClientWriteScope? scope, CancellationToken ct)
    {
        if (purityIds.Count == 0) return new Dictionary<long, CurrentRate>();

        // DISTINCT ON (PostgreSQL): keeps the first row of each purity in the ORDER BY.
        var rates = await Db.ReadAsync(scope, (conn, tx) => conn.QueryAsync<CurrentRate>(new CommandDefinition($"""
            SELECT DISTINCT ON (r.purity_id)
                   r.id AS "Id", r.purity_id AS "PurityId", r.sell_rate_per_gram AS "SellRatePerGram",
                   r.buy_rate_per_gram AS "BuyRatePerGram", r.effective_from AS "EffectiveFrom"
            FROM core.daily_rates r
            WHERE r.purity_id = ANY(@Ids) AND r.effective_from <= @At AND {Visible}
            ORDER BY r.purity_id, r.effective_from DESC, r.id DESC
            """, new { Ids = purityIds.ToArray(), At = at, cf_branch = branchId }, tx, cancellationToken: ct)), ct);
        return rates.ToDictionary(r => r.PurityId);
    }

    /// <summary>The active purities among <paramref name="codes"/>; a discontinued or unknown code is left out.</summary>
    public async Task<IReadOnlyList<PurityRef>> ActivePuritiesAsync(IReadOnlyCollection<string> codes, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return (await conn.QueryAsync<PurityRef>(new CommandDefinition("""
            SELECT id AS "Id", code AS "Code", name AS "Name", metal_type AS "MetalType"
            FROM core.metal_purities WHERE code = ANY(@Codes) AND is_active
            """, new { Codes = codes.ToArray() }, cancellationToken: ct))).ToList();
    }

    /// <summary>True when the purity exists and is active: a discontinued purity gets no new rates.</summary>
    public async Task<bool> PurityIsActiveAsync(long purityId, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Transaction.Connection!.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.metal_purities WHERE id = @Id AND is_active)",
            new { Id = purityId }, scope.Transaction, cancellationToken: ct));

    /// <summary>
    /// Rate history of one purity between two Indian calendar days (inclusive). The day range becomes a UTC
    /// instant range in SQL (<c>day AT TIME ZONE 'Asia/Kolkata'</c>), so the index on effective_from is used
    /// and an entry at 00:30 IST lands on the right day. Totals cover every matching row, not just the page.
    /// </summary>
    public async Task<(PagedResult<RateListItem> Page, decimal? AvgSell, decimal? AvgBuy)> HistoryAsync(
        long purityId, DateOnly from, DateOnly to, GridQueryRequest query, long branchId, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("cf_branch", branchId);
        p.Add("h_purity", purityId);
        p.Add("h_from", from);
        p.Add("h_to", to);
        var grid = GridQuerySql.Build(query, ListMap, p);
        var baseWhere = $"""
            {Visible} AND r.purity_id = @h_purity
            AND r.effective_from >= (@h_from::date::timestamp AT TIME ZONE '{GridQuerySql.BusinessTimeZone}')
            AND r.effective_from <  ((@h_to::date + 1)::timestamp AT TIME ZONE '{GridQuerySql.BusinessTimeZone}')
            """;

        await using var conn = await Db.OpenAsync(ct);
        var page = await conn.QueryPageAsync<RateListItem>(ListSelect, From, baseWhere, grid, ct);
        var totals = await conn.QuerySingleAsync<(decimal? AvgSell, decimal? AvgBuy)>(new CommandDefinition(
            $"SELECT avg(r.sell_rate_per_gram), avg(r.buy_rate_per_gram) FROM {From} WHERE ({baseWhere}) AND {grid.Where}",
            grid.Parameters, cancellationToken: ct));
        return (page, totals.AvgSell, totals.AvgBuy);
    }
}
