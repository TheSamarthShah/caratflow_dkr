using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Inventory.Tags;
using Dapper;

namespace CaratFlow.Api.Inventory.Import;

/// <summary>
/// The SQL of a stock import (D25). Sets, not rows: 5,000 pieces one by one are tens of thousands of round trips while other
/// counters wait for the tag number series. The database's own CHECKs and triggers see every row all the same.
/// </summary>
[Scoped]
public sealed class StockImportRepository(IClientDb db, IClientContext context)
{
    /// <summary><c>ref_doc_type</c> of the ENTRY movements. Migration 125 has the same text.</summary>
    public const string RefDocType = "stock.import";
    /// <summary>First key of the advisory lock (as InvoiceRepository's 186_1): one import at a time per client database.</summary>
    private const int ImportLock = 125_1;
    /// <summary>Seconds for one statement of an import. The default of 30 is meant for a counter.</summary>
    private const int WriteTimeout = 120;

    // ---- reads for the rules -----------------------------------------------------------------------------------------

    /// <summary>
    /// Waits for another import to end. Everything read after it (READ COMMITTED: a fresh snapshot per statement) contains
    /// what that import wrote, so two people with overlapping files can't both pass. Released at commit or rollback.
    /// </summary>
    public static Task LockImportsAsync(ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(@ImportLock, 0)", new { ImportLock }, scope.Transaction, WriteTimeout, cancellationToken: ct));

    /// <param name="lockRows">FOR SHARE, as in TagService: a touch or a prefix can't change until this import has committed.</param>
    public static async Task<(List<CategoryRef> Categories, List<PurityRef> Purities, List<StoneTypeRef> StoneTypes)> MastersAsync(
        ClientWriteScope scope, bool lockRows, CancellationToken ct)
    {
        var share = lockRows ? "FOR SHARE" : "";
        var categories = await QueryAsync<CategoryRef>($"""
            SELECT id AS "Id", code AS "Code", name AS "Name", metal_type AS "MetalType", tag_prefix AS "TagPrefix",
                   default_making_type AS "DefaultMakingType", default_making_value AS "DefaultMakingValue", is_active AS "IsActive"
            FROM inventory.item_category ORDER BY id {share}
            """, null, scope, ct);
        var purities = await QueryAsync<PurityRef>($"""
            SELECT id AS "Id", code AS "Code", metal_type AS "MetalType", touch_percent AS "TouchPercent", is_active AS "IsActive"
            FROM core.metal_purities ORDER BY id {share}
            """, null, scope, ct);
        var stoneTypes = await QueryAsync<StoneTypeRef>(
            """SELECT id AS "Id", code AS "Code", is_active AS "IsActive" FROM inventory.stone_type ORDER BY id""", null, scope, ct);
        return (categories, purities, stoneTypes);
    }

    /// <summary>The usable suppliers among these party codes (capitals), by code.</summary>
    public async Task<Dictionary<string, long>> SuppliersAsync(string[] codes, ClientWriteScope scope, CancellationToken ct) =>
        codes.Length == 0 ? [] : (await QueryAsync<(string Code, long Id)>(
            $"SELECT upper(party_code), id FROM core.parties WHERE upper(party_code) = ANY(@codes) AND {TagRepository.SupplierRule} ORDER BY id",
            new { codes, Branch = context.BranchId }, scope, ct)).DistinctBy(s => s.Code).ToDictionary(s => s.Code, s => s.Id, StringComparer.Ordinal);

    /// <summary>Numbers that any tag of the client has, whatever its branch or status: a number is never given twice.</summary>
    public static async Task<HashSet<string>> UsedTagNosAsync(string[] tagNos, ClientWriteScope scope, CancellationToken ct) =>
        tagNos.Length == 0 ? [] : (await QueryAsync<string>("SELECT tag_no FROM inventory.tag WHERE tag_no = ANY(@tagNos)", new { tagNos }, scope, ct)).ToHashSet(StringComparer.Ordinal);

    public static async Task<Dictionary<string, long>> CountersAsync(string[] prefixes, ClientWriteScope scope, CancellationToken ct) =>
        prefixes.Length == 0 ? [] : (await QueryAsync<(string Prefix, long LastNo)>(
            "SELECT prefix, last_no FROM inventory.tag_number_series WHERE prefix = ANY(@prefixes)", new { prefixes }, scope, ct))
            .ToDictionary(s => s.Prefix, s => s.LastNo, StringComparer.Ordinal);

    /// <summary>What the branch's pieces in stock look like, one entry per kind.</summary>
    public async Task<HashSet<Lookalike>> LookalikesAsync(long[] categories, ClientWriteScope scope, CancellationToken ct) =>
        (await QueryAsync<Lookalike>("""
            SELECT DISTINCT category_id AS "CategoryId", purity_id AS "PurityId", gross_wt AS "GrossWt", stone_wt AS "StoneWt"
            FROM inventory.tag WHERE branch_id = @Branch AND status = 'IN_STOCK' AND category_id = ANY(@categories)
            """, new { categories, Branch = context.BranchId }, scope, ct)).ToHashSet();

    public async Task<OpenCountRow?> OpenCountAsync(ClientWriteScope scope, CancellationToken ct) =>
        (await QueryAsync<OpenCountRow>("""
            SELECT c.id AS "Id", c.started_at AS "StartedAt", u.full_name AS "StartedBy"
            FROM inventory.stock_count c JOIN core.users u ON u.id = c.started_by WHERE c.branch_id = @Branch AND c.status = 'OPEN'
            """, new { Branch = context.BranchId }, scope, ct)).SingleOrDefault();

    /// <summary>An earlier import with this request's key or with the same rows.</summary>
    public static async Task<EarlierImport?> EarlierAsync(Guid? key, string contentHash, ClientWriteScope scope, CancellationToken ct) =>
        (await QueryAsync<EarlierImport>("""
            SELECT i.id AS "Id", i.import_key AS "ImportKey", i.branch_id AS "BranchId", i.pieces AS "Pieces", i.created_at AS "CreatedAt",
                   u.full_name AS "CreatedBy", i.content_hash = @contentHash AS "SameRows"
            FROM inventory.stock_import i JOIN core.users u ON u.id = i.created_by
            WHERE i.import_key = @key OR i.content_hash = @contentHash
            ORDER BY (i.import_key = @key) IS TRUE DESC LIMIT 1
            """, new { key, contentHash }, scope, ct)).SingleOrDefault();

    // ---- writes --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Moves one prefix's counter to at least <paramref name="highestOld"/> and then takes <paramref name="count"/> numbers.
    /// Returns the last one. Its row lock makes a counter that saves a tag of this prefix wait until we commit; and we wait
    /// here for one that is saving now, so the numbers read AFTER this call include its number.
    /// </summary>
    public static Task<long> TakeNumbersAsync(string prefix, long highestOld, int count, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO inventory.tag_number_series AS s (prefix, last_no) VALUES (@prefix, @highestOld + @count)
            ON CONFLICT (prefix) DO UPDATE SET last_no = GREATEST(s.last_no, @highestOld) + @count
            RETURNING last_no
            """, new { prefix, highestOld, count }, scope.Transaction, WriteTimeout, cancellationToken: ct));

    /// <summary>Tags, stones, HUIDs, one ENTRY movement each, and the import itself, in the caller's transaction.</summary>
    public async Task<long> InsertAsync(Guid key, string fileName, string contentHash, IReadOnlyList<PlannedPiece> pieces, ClientWriteScope scope, CancellationToken ct)
    {
        var importId = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO inventory.stock_import (import_key, branch_id, file_name, content_hash, pieces)
            VALUES (@key, @Branch, @fileName, @contentHash, @Pieces) RETURNING id
            """, new { key, Branch = context.BranchId, fileName, contentHash, Pieces = pieces.Count }, scope.Transaction, cancellationToken: ct));

        // unnest(a, b, …) zips the arrays into rows; WITH ORDINALITY numbers them, so ids follow the file. RETURNING gives no
        // promise about order, so the ids come back with their number.
        T[] Of<T>(Func<Tag, T> value) => [.. pieces.Select(p => value(p.Tag))];
        var ids = (await scope.Connection.QueryAsync<(string TagNo, long Id)>(new CommandDefinition("""
            INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt,
                                       making_type, making_value, supplier_id, cost_amount, status, received_on, remarks)
            SELECT r.tag_no, @Branch, r.category_id, r.purity_id, r.touch, r.gross, r.stone, r.net, r.fine,
                   r.making_type, r.making_value, r.supplier_id, r.cost, 'IN_STOCK', r.received_on, r.remarks
            FROM unnest(@TagNo::text[], @Category::bigint[], @Purity::bigint[], @Touch::numeric[], @Gross::numeric[], @Stone::numeric[], @Net::numeric[], @Fine::numeric[],
                        @MakingType::text[], @MakingValue::numeric[], @Supplier::bigint[], @Cost::numeric[], @ReceivedOn::date[], @Remarks::text[])
                 WITH ORDINALITY AS r(tag_no, category_id, purity_id, touch, gross, stone, net, fine, making_type, making_value, supplier_id, cost, received_on, remarks, ord)
            ORDER BY r.ord
            RETURNING tag_no, id
            """, new
        {
            Branch = context.BranchId, TagNo = Of(t => t.TagNo), Category = Of(t => t.CategoryId), Purity = Of(t => t.PurityId), Touch = Of(t => t.TouchPercent),
            Gross = Of(t => t.GrossWt), Stone = Of(t => t.StoneWt), Net = Of(t => t.NetWt), Fine = Of(t => t.FineWt), MakingType = Of(t => t.MakingType),
            MakingValue = Of(t => t.MakingValue), Supplier = Of(t => t.SupplierId), Cost = Of(t => t.CostAmount), ReceivedOn = Of(t => t.ReceivedOn), Remarks = Of(t => t.Remarks),
        }, scope.Transaction, WriteTimeout, cancellationToken: ct))).ToDictionary(r => r.TagNo, r => r.Id, StringComparer.Ordinal);
        foreach (var p in pieces) p.Tag.Id = ids[p.Tag.TagNo];

        var stones = pieces.SelectMany(p => p.Stones.Select(s => (TagId: p.Tag.Id, Stone: s))).ToList();
        if (stones.Count > 0)
        {
            T[] S<T>(Func<TagStone, T> value) => [.. stones.Select(s => value(s.Stone))];
            await scope.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO inventory.tag_stone (tag_id, line_no, stone_type_id, pieces, weight, weight_unit, weight_g, rate, amount)
                SELECT * FROM unnest(@Tag::bigint[], @LineNo::smallint[], @Type::bigint[], @Pieces::int[], @Weight::numeric[], @Unit::text[], @Grams::numeric[], @Rate::numeric[], @Amount::numeric[])
                """, new
            {
                Tag = stones.Select(s => s.TagId).ToArray(), LineNo = S(s => s.LineNo), Type = S(s => s.StoneTypeId), Pieces = S(s => s.Pieces), Weight = S(s => s.Weight),
                Unit = S(s => s.WeightUnit), Grams = S(s => s.WeightG), Rate = S(s => s.Rate), Amount = S(s => s.Amount),
            }, scope.Transaction, WriteTimeout, cancellationToken: ct));
        }

        var huids = pieces.SelectMany(p => p.Huids.Select(h => (TagId: p.Tag.Id, Huid: h))).ToList();
        if (huids.Count > 0)
            await scope.Connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO inventory.tag_huid (tag_id, huid) SELECT * FROM unnest(@Tag::bigint[], @Huid::text[])",
                new { Tag = huids.Select(h => h.TagId).ToArray(), Huid = huids.Select(h => h.Huid).ToArray() }, scope.Transaction, WriteTimeout, cancellationToken: ct));

        // From the stored tags, not from our lists: the ledger can't differ from them. After the tags, as D20 asks.
        await scope.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO inventory.stock_movement (tag_id, movement_type, to_branch_id, gross_wt, net_wt, fine_wt, ref_doc_type, ref_doc_id)
            SELECT t.id, @Entry, t.branch_id, t.gross_wt, t.net_wt, t.fine_wt, @RefDocType, @importId
            FROM inventory.tag t WHERE t.id = ANY(@Ids) ORDER BY t.id
            """, new { MovementTypes.Entry, RefDocType, importId, Ids = ids.Values.ToArray() }, scope.Transaction, WriteTimeout, cancellationToken: ct));
        return importId;
    }

    // ---- past imports ----------------------------------------------------------------------------------------------------

    /// <summary>What an import brought in, per purity, from its movements: later corrections of a piece don't change it.</summary>
    public static async Task<IReadOnlyList<StockImportTotal>> TotalsAsync(long importId, ClientWriteScope scope, CancellationToken ct) =>
        await QueryAsync<StockImportTotal>("""
            SELECT p.code AS "PurityCode", p.metal_type AS "MetalType", count(*)::int AS "Pieces", sum(m.gross_wt) AS "GrossWt",
                   sum(m.net_wt) AS "NetWt", sum(m.fine_wt) AS "FineWt"
            FROM inventory.stock_movement m JOIN inventory.tag t ON t.id = m.tag_id JOIN core.metal_purities p ON p.id = t.purity_id
            WHERE m.ref_doc_type = 'stock.import' AND m.ref_doc_id = @importId
            GROUP BY p.id, p.code, p.metal_type ORDER BY p.metal_type, p.code
            """, new { importId }, scope, ct);

    private static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["id"] = new("i.id", GridColumnType.Number, Filterable: false),
    }, defaultOrder: "i.id DESC", tieBreaker: "i.id DESC");

    private static readonly GridQueryMap PieceMap = new(new Dictionary<string, GridColumn>
    {
        ["tagNo"] = new("t.tag_no", GridColumnType.Text, Filterable: false),
        ["categoryName"] = new("c.name", GridColumnType.Text, Filterable: false),
        ["purityCode"] = new("p.code", GridColumnType.Text, Filterable: false),
        ["grossWt"] = new("m.gross_wt", GridColumnType.Number, Filterable: false),
    }, defaultOrder: "m.id", tieBreaker: "m.id"); // the order of the file

    public async Task<PagedResult<StockImportListItem>> ListAsync(StockImportListRequest request, CancellationToken ct)
    {
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), ListMap, new DynamicParameters(new { Branch = context.BranchId }));
        await using var conn = await db.OpenAsync(ct);
        return await conn.QueryPageAsync<StockImportListItem>(
            """i.id AS "Id", i.file_name AS "FileName", i.pieces AS "Pieces", i.created_at AS "CreatedAt", u.full_name AS "CreatedBy" """,
            "inventory.stock_import i JOIN core.users u ON u.id = i.created_by", "i.branch_id = @Branch", grid, ct);
    }

    /// <summary>The pieces of one import, or null when this branch has no such import.</summary>
    public async Task<PagedResult<StockImportPiece>?> PiecesAsync(long id, StockImportListRequest request, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var mine = new { Branch = context.BranchId, Import = id };
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM inventory.stock_import WHERE id = @Import AND branch_id = @Branch)", mine, cancellationToken: ct))) return null;
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), PieceMap, new DynamicParameters(mine));
        return await conn.QueryPageAsync<StockImportPiece>("""
            CASE WHEN t.branch_id = @Branch THEN t.id END AS "TagId", t.tag_no AS "TagNo", c.name AS "CategoryName", p.code AS "PurityCode",
            m.gross_wt AS "GrossWt", m.net_wt AS "NetWt", m.fine_wt AS "FineWt",
            CASE WHEN t.branch_id = @Branch THEN t.status ELSE 'OTHER_BRANCH' END AS "Status"
            """, """
            inventory.stock_movement m JOIN inventory.tag t ON t.id = m.tag_id JOIN inventory.item_category c ON c.id = t.category_id
            JOIN core.metal_purities p ON p.id = t.purity_id
            """, "m.ref_doc_type = 'stock.import' AND m.ref_doc_id = @Import", grid, ct);
    }

    public async Task<StockImportSetup> SetupAsync(bool withCost, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        async Task<IReadOnlyList<ImportCode>> Codes(string sql) => (await conn.QueryAsync<ImportCode>(new CommandDefinition(sql, cancellationToken: ct))).AsList();
        return new StockImportSetup(
            withCost ? StockImportFile.Columns : [.. StockImportFile.Columns.Where(c => c != "cost")], StockImportFile.Required, StockImportFile.MaxBytes, StockImportFile.MaxRows,
            await Codes("""SELECT code AS "Code", name AS "Name", metal_type AS "MetalType" FROM inventory.item_category WHERE is_active ORDER BY name, code"""),
            await Codes("""SELECT code AS "Code", name AS "Name", metal_type AS "MetalType" FROM core.metal_purities WHERE is_active ORDER BY metal_type, touch_percent DESC"""),
            await Codes("""SELECT code AS "Code", name AS "Name", NULL::text AS "MetalType" FROM inventory.stone_type WHERE is_active ORDER BY name, code"""));
    }

    private static async Task<List<T>> QueryAsync<T>(string sql, object? parameters, ClientWriteScope scope, CancellationToken ct) =>
        (await scope.Connection.QueryAsync<T>(new CommandDefinition(sql, parameters, scope.Transaction, cancellationToken: ct))).AsList();
}

public sealed record OpenCountRow(long Id, DateTimeOffset StartedAt, string StartedBy);
public sealed record EarlierImport(long Id, Guid ImportKey, long BranchId, int Pieces, DateTimeOffset CreatedAt, string CreatedBy, bool SameRows);
