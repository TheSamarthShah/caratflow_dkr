using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Inventory.Counts;

/// <summary>
/// Reads of stock counts (D20). What is expected or missing in an OPEN count leaves here only for someone who may close it
/// (<see cref="Permissions.StockCountManage"/>): hiding it on the screen would not be enough. Never a cost price.
/// </summary>
[Scoped]
public sealed class StockCountQueries(IClientDb db, IClientContext context, IUserAccessService access, TimeProvider clock)
{
    private static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["id"] = new("c.id", GridColumnType.Number, Filterable: false),
        ["startedAt"] = new("c.started_at", GridColumnType.TimestampAsIstDate, Filterable: false),
    }, defaultOrder: "c.id DESC", tieBreaker: "c.id DESC");

    private static readonly GridQueryMap PieceMap = new(new Dictionary<string, GridColumn>
    {
        ["code"] = new("p.code", GridColumnType.Text, Filterable: false),
        ["categoryName"] = new("p.category_name", GridColumnType.Text, Filterable: false),
        ["purityCode"] = new("p.purity_code", GridColumnType.Text, Filterable: false),
        ["grossWt"] = new("p.gross_wt", GridColumnType.Number, Filterable: false),
        ["netWt"] = new("p.net_wt", GridColumnType.Number, Filterable: false),
        ["fineWt"] = new("p.fine_wt", GridColumnType.Number, Filterable: false),
        ["scannedAt"] = new("p.scanned_at", GridColumnType.TimestampAsIstDate, Filterable: false),
    }, defaultOrder: "p.code", tieBreaker: "p.code");

    private const string Relabelled = "RELABELLED";

    private static readonly Dictionary<string, string> Groups = new(StringComparer.Ordinal)
    {
        [CountOutcome.Found] = "p.outcome = 'FOUND'", [CountOutcome.Missing] = "p.outcome = 'MISSING'",
        [CountOutcome.ToCheck] = "p.outcome = 'TO_CHECK'", [CountOutcome.Left] = "p.outcome = 'LEFT'",
        [CountOutcome.Unexpected] = "p.outcome = 'UNEXPECTED'",
        ["TYPED"] = "p.typed", ["MOVED"] = "p.outcome = 'FOUND' AND p.moved",
        // D26: a second label could stand in for a piece that is gone, and such a piece is FOUND, never missing.
        [Relabelled] = "p.outcome = 'FOUND' AND p.label_prints >= 2",
    };

    /// <summary>The branch's open count for the scanning screen, or null. Never says what is expected.</summary>
    public async Task<OpenStockCount?> OpenAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<OpenStockCount>(new CommandDefinition("""
            SELECT c.id, cat.name AS category_name, c.started_on, c.started_at, u.full_name AS started_by,
                   c.started_on < @Today AS from_earlier_day, n.scanned, n.scanned_by_me
            FROM inventory.stock_count c
            JOIN core.users u ON u.id = c.started_by
            LEFT JOIN inventory.item_category cat ON cat.id = c.category_id
            CROSS JOIN LATERAL (
                SELECT count(*)::int AS scanned, (count(*) FILTER (WHERE s.created_by = @User))::int AS scanned_by_me
                FROM inventory.stock_count_scan s WHERE s.count_id = c.id AND NOT s.is_repeat) n
            WHERE c.branch_id = @Branch AND c.status = 'OPEN'
            """, new { Branch = context.BranchId, User = context.UserId, Today = clock.TodayIst() }, cancellationToken: ct));
    }

    public async Task<(IReadOnlyList<StockCountListItem> Rows, PaginationMeta Meta)> ListAsync(StockCountListRequest request, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("Branch", context.BranchId);
        p.Add("Today", clock.TodayIst());
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), ListMap, p);
        await using var conn = await db.OpenAsync(ct);
        var page = await conn.QueryPageAsync<StockCountListItem>("""
            c.id, cat.name AS category_name, c.status, c.started_at, su.full_name AS started_by, c.ended_at, eu.full_name AS ended_by,
            c.cancel_reason, c.status = 'OPEN' AND c.started_on < @Today AS from_earlier_day,
            CASE WHEN c.status <> 'OPEN' THEN n.missing END AS missing, CASE WHEN c.status <> 'OPEN' THEN n.to_check END AS to_check,
            CASE WHEN c.status <> 'OPEN' THEN n.unexpected END AS unexpected
            """, """
            inventory.stock_count c
            JOIN core.users su ON su.id = c.started_by
            LEFT JOIN core.users eu ON eu.id = c.ended_by
            LEFT JOIN inventory.item_category cat ON cat.id = c.category_id
            CROSS JOIN LATERAL (
                SELECT (count(*) FILTER (WHERE x.outcome = 'MISSING'))::int AS missing, (count(*) FILTER (WHERE x.outcome = 'TO_CHECK'))::int AS to_check,
                       (count(*) FILTER (WHERE x.outcome = 'UNEXPECTED'))::int AS unexpected
                FROM inventory.stock_count_piece x WHERE x.count_id = c.id) n
            """, "c.branch_id = @Branch", grid, ct);
        return (page.Rows, page.Meta);
    }

    /// <summary>One count. While it is open its totals are worked out now, and only for someone who may close it.</summary>
    public async Task<StockCountDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await SnapshotAsync(conn, ct);
        var head = await HeadAsync(conn, tx, id, ct);
        if (head.Status == StockCountStatus.Open && !await MayManageAsync()) return new StockCountDto(head, null, null, null, null, null);

        var parameters = new { Count = id, Branch = context.BranchId };
        var rows = (await conn.QueryAsync<TotalRow>(new CommandDefinition($"""
            SELECT outcome, purity_code, count(*)::int AS pieces, COALESCE(sum(gross_wt), 0) AS gross_wt, COALESCE(sum(net_wt), 0) AS net_wt,
                   COALESCE(sum(fine_wt), 0) AS fine_wt, (count(*) FILTER (WHERE typed))::int AS typed,
                   (count(*) FILTER (WHERE outcome = 'FOUND' AND moved))::int AS moved,
                   (count(*) FILTER (WHERE outcome = 'FOUND' AND label_prints >= 2))::int AS relabelled
            FROM ({Source(head)}) p GROUP BY outcome, purity_code ORDER BY purity_code NULLS LAST, outcome
            """, parameters, tx, cancellationToken: ct))).AsList();
        var scanners = await conn.QueryAsync<StockCountScanner>(new CommandDefinition("""
            SELECT u.full_name AS "Name", (count(*) FILTER (WHERE NOT s.is_repeat))::int AS "Pieces", max(s.created_at) AS "LastAt"
            FROM inventory.stock_count_scan s JOIN core.users u ON u.id = s.created_by
            WHERE s.count_id = @Count GROUP BY u.id, u.full_name ORDER BY max(s.created_at) DESC
            """, parameters, tx, cancellationToken: ct));
        return new StockCountDto(head,
            rows.Select(r => new StockCountTotal(r.Outcome, r.PurityCode, r.Pieces, r.GrossWt, r.NetWt, r.FineWt)).ToList(),
            rows.Sum(r => r.Typed), rows.Sum(r => r.Moved), rows.Sum(r => r.Relabelled), scanners.AsList());
    }

    /// <summary>The pieces of one group, a page at a time, with their last movement and unbilled estimates.</summary>
    public async Task<(IReadOnlyList<StockCountPieceDto> Rows, PaginationMeta Meta)> PiecesAsync(long id, StockCountPiecesRequest request, CancellationToken ct)
    {
        var where = "p.outcome <> 'FOUND' OR p.typed OR p.moved";
        if (request.Group is { } group && !Groups.TryGetValue(group, out where!)) AppErrors.Validation(MessageCodes.ValidationError, field: "group");

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await SnapshotAsync(conn, ct);
        var head = await HeadAsync(conn, tx, id, ct);
        if (head.Status == StockCountStatus.Open && !await MayManageAsync()) AppErrors.Forbidden(MessageCodes.PermissionDenied);

        var parameters = new DynamicParameters(new { Count = id, Branch = context.BranchId });
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), PieceMap, parameters);
        // This group is read newest print first, unless a column was chosen.
        if (request.Group == Relabelled && request.Sort is not { Count: > 0 }) grid = grid with { OrderBy = "p.label_last_at DESC, p.code" };
        // "t" is what LatestMovement expects: here only the id of the piece.
        var page = await conn.QueryPageAsync<StockCountPieceDto>($"""
            p.code, p.outcome, p.why, p.moved, p.typed, p.tag_id, p.category_name, p.purity_code, p.gross_wt, p.net_wt, p.fine_wt,
            p.label_prints, p.label_last_at, (SELECT u.full_name FROM core.users u WHERE u.id = p.label_last_by) AS label_last_by,
            p.scanned_at, (SELECT u.full_name FROM core.users u WHERE u.id = p.scanned_by) AS scanned_by,
            lm.movement_type, lm.created_at AS movement_at, (SELECT u.full_name FROM core.users u WHERE u.id = lm.created_by) AS movement_by,
            lm.reason AS movement_reason, {BillNo("lm")} AS movement_bill_no,
            since.movement_type AS since_type, since.created_at AS since_at, {BillNo("since")} AS since_bill_no,
            CASE WHEN p.outcome = 'MISSING' THEN (
                SELECT string_agg(e.estimate_no || ' (' || to_char(e.estimate_date, 'DD/MM/YYYY') || COALESCE(', ' || e.cust_name, '') || ')', '; ' ORDER BY e.id)
                FROM sales.estimate_line l JOIN sales.estimate e ON e.id = l.estimate_id
                WHERE l.tag_id = p.tag_id AND e.branch_id = @Branch AND NOT EXISTS (
                    SELECT 1 FROM sales.invoice_line il JOIN sales.invoice i ON i.id = il.invoice_id
                    WHERE il.tag_id = l.tag_id AND i.status = 'POSTED' AND (i.estimate_id = e.id OR i.id = e.source_invoice_id))
            ) END AS estimates
            """, $"""
            ({Source(head)}) p
            LEFT JOIN inventory.stock_movement lm ON lm.id = p.last_movement_id
            LEFT JOIN LATERAL (
                SELECT now.* FROM (SELECT p.tag_id AS id) t CROSS JOIN LATERAL ({StockCountSql.LatestMovement}) now
                WHERE p.outcome IN ('MISSING', 'TO_CHECK') AND now.id IS DISTINCT FROM p.last_movement_id) since ON TRUE
            """, where, grid, ct, tx);
        return (page.Rows, page.Meta);
    }

    /// <summary>The number of the bill, or of the return to a supplier (135): a number only, never whose.</summary>
    private static string BillNo(string movement) =>
        $"""
        CASE {movement}.ref_doc_type WHEN 'sales.invoice' THEN (SELECT i.invoice_no FROM sales.invoice i WHERE i.id = {movement}.ref_doc_id)
                                     WHEN 'purchase.goods_return' THEN (SELECT r.return_no FROM purchase.goods_return r WHERE r.id = {movement}.ref_doc_id) END
        """;

    private static string Source(StockCountHead head) => head.Status == StockCountStatus.Open ? StockCountSql.Result : StockCountSql.Stored;

    private async Task<bool> MayManageAsync() => (await access.GetAsync()).Has(Permissions.StockCountManage);

    /// <summary>Several statements, one snapshot (read only, so REPEATABLE READ has no cost here).</summary>
    private static async Task<NpgsqlTransaction> SnapshotAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await conn.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY", transaction: tx, cancellationToken: ct));
        return tx;
    }

    private async Task<StockCountHead> HeadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, CancellationToken ct)
    {
        var head = await conn.QuerySingleOrDefaultAsync<StockCountHead>(new CommandDefinition("""
            SELECT c.id, cat.name AS category_name, c.status, c.started_on, c.started_at, su.full_name AS started_by,
                   c.ended_on, c.ended_at, eu.full_name AS ended_by, c.cancel_reason,
                   c.status = 'OPEN' AND c.started_on < @Today AS from_earlier_day
            FROM inventory.stock_count c JOIN core.users su ON su.id = c.started_by LEFT JOIN core.users eu ON eu.id = c.ended_by
            LEFT JOIN inventory.item_category cat ON cat.id = c.category_id
            WHERE c.id = @id AND c.branch_id = @Branch
            """, new { id, Branch = context.BranchId, Today = clock.TodayIst() }, tx, cancellationToken: ct));
        if (head is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return head;
    }

    private sealed class TotalRow
    {
        public string Outcome { get; set; } = "";
        public string? PurityCode { get; set; }
        public int Pieces { get; set; }
        public decimal GrossWt { get; set; }
        public decimal NetWt { get; set; }
        public decimal FineWt { get; set; }
        public int Typed { get; set; }
        public int Moved { get; set; }
        public int Relabelled { get; set; }
    }
}
