using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Inventory.Labels;
using Dapper;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>Reads for the stock list and the tag screen. Always limited to one branch (D2).</summary>
[Scoped]
public sealed class TagQueries(IClientDb db)
{
    private static readonly Dictionary<string, GridColumn> Columns = new()
    {
        ["tagNo"] = new("t.tag_no", GridColumnType.Text),
        ["categoryId"] = new("t.category_id", GridColumnType.Number),
        ["categoryName"] = new("c.name", GridColumnType.Text),
        ["purityId"] = new("t.purity_id", GridColumnType.Number),
        ["purityCode"] = new("m.code", GridColumnType.Text),
        ["grossWt"] = new("t.gross_wt", GridColumnType.Number),
        ["stoneWt"] = new("t.stone_wt", GridColumnType.Number),
        ["netWt"] = new("t.net_wt", GridColumnType.Number),
        ["fineWt"] = new("t.fine_wt", GridColumnType.Number),
        ["makingType"] = new("t.making_type", GridColumnType.Text),
        ["makingValue"] = new("t.making_value", GridColumnType.Number),
        ["supplierName"] = new("p.name", GridColumnType.Text),
        ["status"] = new("t.status", GridColumnType.Text),
        ["receivedOn"] = new("t.received_on", GridColumnType.Date),
        // A HUID filter finds the tag carrying it (any of its HUIDs).
        ["huids"] = new("(SELECT string_agg(h.huid, ', ' ORDER BY h.id) FROM inventory.tag_huid h WHERE h.tag_id = t.id)", GridColumnType.Text, Sortable: false),
    };

    /// <summary>Without cost: a user without stock.viewCost can't sort or filter by it either (that would reveal it).</summary>
    public static readonly GridQueryMap ListMap = new(Columns, defaultOrder: "t.tag_no", tieBreaker: "t.id");

    public static readonly GridQueryMap ListMapWithCost = new(
        new Dictionary<string, GridColumn>(Columns) { ["costAmount"] = new("t.cost_amount", GridColumnType.Number) },
        defaultOrder: "t.tag_no", tieBreaker: "t.id");

    public const string From = """
        inventory.tag t
        JOIN inventory.item_category c ON c.id = t.category_id
        JOIN core.metal_purities m ON m.id = t.purity_id
        LEFT JOIN core.parties p ON p.id = t.supplier_id
        """;

    public async Task<(StockListResponse Response, PaginationMeta Meta)> ListPageAsync(
        GridQueryRequest query, long branchId, bool withCost, CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.Add("cf_branch", branchId);
        var grid = GridQuerySql.Build(query, withCost ? ListMapWithCost : ListMap, parameters);
        const string baseWhere = "t.branch_id = @cf_branch";
        var cost = withCost ? "t.cost_amount" : "NULL::numeric";

        await using var conn = await db.OpenAsync(ct);
        var page = await conn.QueryPageAsync<TagListItem>($"""
            t.id AS "Id", t.tag_no AS "TagNo", t.category_id AS "CategoryId", c.name AS "CategoryName",
            t.purity_id AS "PurityId", m.code AS "PurityCode", t.gross_wt AS "GrossWt", t.stone_wt AS "StoneWt",
            t.net_wt AS "NetWt", t.fine_wt AS "FineWt", t.making_type AS "MakingType", t.making_value AS "MakingValue",
            p.name AS "SupplierName", {cost} AS "CostAmount", t.status AS "Status", t.received_on AS "ReceivedOn",
            {Columns["huids"].Sql} AS "Huids", t.row_version AS "RowVersion"
            """, From, baseWhere, grid, ct);

        // Same FROM and WHERE as the page (grid.Where already holds the filters' parameters), no paging.
        var totals = await conn.QueryAsync<PurityStockTotal>(new CommandDefinition($"""
            SELECT t.purity_id AS "PurityId", m.code AS "PurityCode", m.name AS "PurityName", m.metal_type AS "MetalType",
                   count(*)::int AS "Pieces", sum(t.gross_wt) AS "GrossWt", sum(t.net_wt) AS "NetWt", sum(t.fine_wt) AS "FineWt"
            FROM {From}
            WHERE ({baseWhere}) AND {grid.Where}
            GROUP BY t.purity_id, m.code, m.name, m.metal_type
            ORDER BY m.metal_type, m.code
            """, grid.Parameters, cancellationToken: ct));

        return (new StockListResponse(page.Rows, totals.AsList()), page.Meta);
    }

    private const string Head = $"""
        SELECT t.id, t.tag_no, t.branch_id, b.name AS branch_name, t.category_id, c.name AS category_name,
               t.purity_id, m.code AS purity_code, m.metal_type, t.touch_percent, t.gross_wt, t.stone_wt, t.net_wt,
               t.fine_wt, t.making_type, t.making_value, t.supplier_id, p.name AS supplier_name, t.cost_amount,
               t.status, t.received_on, t.removed_reason, t.remarks, t.row_version, t.purchase_line_id,
               pb.bill_no AS purchase_bill_no, CASE WHEN pb.branch_id = t.branch_id THEN pb.id END AS purchase_bill_id
        FROM {From} JOIN core.branches b ON b.id = t.branch_id
        LEFT JOIN purchase.bill_line pl ON pl.id = t.purchase_line_id LEFT JOIN purchase.bill pb ON pb.id = pl.bill_id
        """;

    /// <summary>The head by id.</summary>
    public const string HeadById = Head + "\nWHERE t.branch_id = @Branch AND t.id = @Id";

    /// <summary>
    /// The head by a scanned or typed tag number, in any case. Tag numbers are stored in capitals (the category prefix is
    /// <c>^[A-Z]{1,6}$</c> plus digits, and never change), so <c>tag_no = upper(@TagNo)</c> uses the unique index;
    /// <c>upper(tag_no)</c> would read every tag.
    /// </summary>
    public const string HeadByNo = Head + "\nWHERE t.branch_id = @Branch AND t.tag_no = upper(@TagNo)";

    /// <summary>The tag with its lines and movements, or null when it is not in this branch.</summary>
    public async Task<TagDto?> GetAsync(long? id, string? tagNo, long branchId, bool withCost, bool withLabels, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var head = await conn.QuerySingleOrDefaultAsync<TagHead>(new CommandDefinition(id is not null ? HeadById : HeadByNo,
            new { Id = id, TagNo = tagNo, Branch = branchId }, cancellationToken: ct));
        if (head is null) return null;

        var stones = await conn.QueryAsync<TagStoneDto>(new CommandDefinition("""
            SELECT s.id AS "Id", s.line_no AS "LineNo", s.stone_type_id AS "StoneTypeId", st.name AS "StoneTypeName",
                   s.pieces AS "Pieces", s.weight AS "Weight", s.weight_unit AS "WeightUnit", s.weight_g AS "WeightG",
                   s.rate AS "Rate", s.amount AS "Amount", s.row_version AS "RowVersion"
            FROM inventory.tag_stone s JOIN inventory.stone_type st ON st.id = s.stone_type_id
            WHERE s.tag_id = @Id ORDER BY s.line_no, s.id
            """, new { head.Id }, cancellationToken: ct));
        var huids = await conn.QueryAsync<TagHuidDto>(new CommandDefinition("""
            SELECT id AS "Id", huid AS "Huid", row_version AS "RowVersion" FROM inventory.tag_huid WHERE tag_id = @Id ORDER BY id
            """, new { head.Id }, cancellationToken: ct));
        var movements = await conn.QueryAsync<StockMovementDto>(new CommandDefinition("""
            SELECT sm.id AS "Id", sm.movement_type AS "MovementType", fb.name AS "FromBranchName", tb.name AS "ToBranchName",
                   sm.gross_wt AS "GrossWt", sm.net_wt AS "NetWt", sm.fine_wt AS "FineWt", sm.reason AS "Reason",
                   sm.ref_doc_type AS "RefDocType", sm.ref_doc_id AS "RefDocId",
                   CASE sm.ref_doc_type WHEN 'sales.invoice' THEN (SELECT i.invoice_no FROM sales.invoice i WHERE i.id = sm.ref_doc_id)
                                        WHEN 'purchase.goods_return' THEN (SELECT r.return_no FROM purchase.goods_return r WHERE r.id = sm.ref_doc_id) END AS "RefDocNo",
                   sm.created_at AS "CreatedAt", sm.created_by AS "CreatedBy"
            FROM inventory.stock_movement sm
            LEFT JOIN core.branches fb ON fb.id = sm.from_branch_id
            LEFT JOIN core.branches tb ON tb.id = sm.to_branch_id
            WHERE sm.tag_id = @Id ORDER BY sm.id
            """, new { head.Id }, cancellationToken: ct));

        var labels = !withLabels ? null : (await conn.QueryAsync<(int CopyNo, DateTimeOffset PrintedAt, string PrintedBy, bool Outdated)>(
            new CommandDefinition(TagLabelService.History, new { head.Id }, cancellationToken: ct))).AsList();

        return new TagDto(
            head.Id, head.TagNo, head.BranchId, head.BranchName, head.CategoryId, head.CategoryName, head.PurityId,
            head.PurityCode, head.MetalType, head.TouchPercent, head.GrossWt, head.StoneWt, head.NetWt, head.FineWt,
            head.MakingType, head.MakingValue, head.SupplierId, head.SupplierName, withCost ? head.CostAmount : null,
            head.Status, head.ReceivedOn, head.RemovedReason, head.Remarks, head.RowVersion,
            stones.AsList(), huids.AsList(), movements.AsList(),
            labels?.Select(l => new TagLabelCopy(l.CopyNo, l.PrintedAt, l.PrintedBy)).ToList(), labels is null ? null : labels is [{ Outdated: true }, ..],
            withCost ? head.PurchaseLineId : null, withCost ? head.PurchaseBillId : null, withCost ? head.PurchaseBillNo : null);
    }

    /// <summary>
    /// This branch's tags among <paramref name="ids"/>, whatever their status, for pricing a bill. Reads only: a draft
    /// claims nothing (D18). ONE statement for the tag and its stone total: each statement sees one snapshot, so a tag
    /// edit committed meanwhile can't give the old row version with the new stone price.
    /// </summary>
    public async Task<IReadOnlyDictionary<long, BillableTag>> ForBillingAsync(
        IReadOnlyCollection<long> ids, long branchId, ClientWriteScope? scope, CancellationToken ct)
    {
        if (ids.Count == 0) return new Dictionary<long, BillableTag>();

        var tags = await db.ReadAsync(scope, (conn, tx) => conn.QueryAsync<BillableTag>(new CommandDefinition($"""
            SELECT t.id AS "Id", t.tag_no AS "TagNo", t.category_id AS "CategoryId", t.purity_id AS "PurityId", m.code AS "PurityCode",
                   t.touch_percent AS "TouchPercent", t.gross_wt AS "GrossWt", t.stone_wt AS "StoneWt", t.net_wt AS "NetWt",
                   t.fine_wt AS "FineWt", t.making_type AS "MakingType", t.making_value AS "MakingValue", t.status AS "Status",
                   t.row_version AS "RowVersion",
                   (SELECT COALESCE(sum(s.amount), 0) FROM inventory.tag_stone s WHERE s.tag_id = t.id) AS "StoneAmount",
                   c.name AS "CategoryName", m.name AS "PurityName", {Columns["huids"].Sql} AS "Huids"
            FROM inventory.tag t JOIN core.metal_purities m ON m.id = t.purity_id
            JOIN inventory.item_category c ON c.id = t.category_id
            WHERE t.id = ANY(@Ids) AND t.branch_id = @Branch
            """, new { Ids = ids.ToArray(), Branch = branchId }, tx, cancellationToken: ct)), ct);
        return tags.ToDictionary(t => t.Id);
    }

    /// <summary>Dapper target for the header query (snake_case columns, MatchNamesWithUnderscores).</summary>
    private sealed class TagHead
    {
        public long Id { get; set; }
        public string TagNo { get; set; } = "";
        public long BranchId { get; set; }
        public string BranchName { get; set; } = "";
        public long CategoryId { get; set; }
        public string CategoryName { get; set; } = "";
        public long PurityId { get; set; }
        public string PurityCode { get; set; } = "";
        public string MetalType { get; set; } = "";
        public decimal TouchPercent { get; set; }
        public decimal GrossWt { get; set; }
        public decimal StoneWt { get; set; }
        public decimal NetWt { get; set; }
        public decimal FineWt { get; set; }
        public string MakingType { get; set; } = "";
        public decimal MakingValue { get; set; }
        public long? SupplierId { get; set; }
        public string? SupplierName { get; set; }
        public decimal? CostAmount { get; set; }
        public string Status { get; set; } = "";
        public DateOnly ReceivedOn { get; set; }
        public string? RemovedReason { get; set; }
        public string? Remarks { get; set; }
        public int RowVersion { get; set; }
        public long? PurchaseLineId { get; set; }
        public long? PurchaseBillId { get; set; }
        public string? PurchaseBillNo { get; set; }
    }
}
