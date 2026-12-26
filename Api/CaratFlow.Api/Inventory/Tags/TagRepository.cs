using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>
/// inventory.tag. Inserts and header updates go through <see cref="BaseRepository{TEntity,TKey}"/> (row_version, D4).
/// Status, branch and tag number are never in <see cref="UpdateColumns"/>: they change only through the
/// dedicated statements of <see cref="TagStockService"/> (claim, transfer, remove), each writing a movement.
/// </summary>
[Scoped]
public sealed class TagRepository(IClientDb db) : BaseRepository<Tag, long>(db)
{
    protected override string TableName => "inventory.tag";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } =
    [
        "tag_no", "branch_id", "category_id", "purity_id", "touch_percent", "gross_wt", "stone_wt", "net_wt", "fine_wt",
        "making_type", "making_value", "supplier_id", "cost_amount", "status", "received_on", "remarks", "save_key", "purchase_line_id",
    ];

    protected override IReadOnlyList<string> UpdateColumns { get; } =
    [
        "category_id", "purity_id", "touch_percent", "gross_wt", "stone_wt", "net_wt", "fine_wt",
        "making_type", "making_value", "supplier_id", "cost_amount", "received_on", "remarks",
    ];

    /// <summary>Who may be a tag's supplier in branch @Branch (a condition on core.parties). Shared with the stock import (D25).</summary>
    internal const string SupplierRule = "is_supplier AND is_active AND (branch_id IS NULL OR branch_id = @Branch)";

    protected override long GetKey(Tag entity) => entity.Id;

    protected override object MapToParameters(Tag t) => new
    {
        id = t.Id,
        tag_no = t.TagNo,
        branch_id = t.BranchId,
        category_id = t.CategoryId,
        purity_id = t.PurityId,
        touch_percent = t.TouchPercent,
        gross_wt = t.GrossWt,
        stone_wt = t.StoneWt,
        net_wt = t.NetWt,
        fine_wt = t.FineWt,
        making_type = t.MakingType,
        making_value = t.MakingValue,
        supplier_id = t.SupplierId,
        cost_amount = t.CostAmount,
        status = t.Status,
        received_on = t.ReceivedOn,
        remarks = t.Remarks,
        save_key = t.SaveKey,
        purchase_line_id = t.PurchaseLineId,
    };

    /// <summary>What a new piece takes from its purchase line (D27). Read without a lock: trigger 132 counts again under the line's lock.</summary>
    public static Task<PurchaseLineRow?> PurchaseLineAsync(long lineId, long branchId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.QuerySingleOrDefaultAsync<PurchaseLineRow>(new CommandDefinition("""
            SELECT l.category_id AS "CategoryId", l.purity_id AS "PurityId", b.supplier_id AS "SupplierId", l.pieces - s.pieces AS "PiecesLeft",
                   l.net_wt - s.net AS "NetWtLeft", 0.010 * l.pieces AS "Tolerance",
                   EXISTS (SELECT 1 FROM purchase.bill_cancel x WHERE x.bill_id = b.id) OR EXISTS (SELECT 1 FROM purchase.line_close x WHERE x.line_id = l.id) AS "Closed"
            FROM purchase.bill_line l JOIN purchase.bill b ON b.id = l.bill_id
            CROSS JOIN LATERAL (SELECT count(*)::int AS pieces, COALESCE(sum(t.net_wt), 0) AS net FROM inventory.tag t WHERE t.purchase_line_id = l.id) s
            WHERE l.id = @lineId AND b.branch_id = @branchId
            """, new { lineId, branchId }, scope.Transaction, cancellationToken: ct));

    /// <summary>The tag a save key made, if any (migration 121): its id and where it is now.</summary>
    public async Task<(long Id, long BranchId)?> FindBySaveKeyAsync(Guid saveKey, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<(long, long)?>(new CommandDefinition(
            "SELECT id, branch_id FROM inventory.tag WHERE save_key = @Key", new { Key = saveKey }, cancellationToken: ct));
    }

    /// <summary>
    /// The next number of <paramref name="prefix"/>'s series, as <c>RG00042</c> (at least 5 digits; RG100000 after RG99999).
    /// Runs inside the tag's own transaction: the upsert takes the series row's lock, so a second counter saving a
    /// tag with the same prefix waits here until the first commits (or rolls back, which also undoes the
    /// increment). Call it as late as possible in the save to keep that wait short.
    /// </summary>
    public static async Task<string> NextTagNoAsync(string prefix, ClientWriteScope scope, CancellationToken ct)
    {
        var next = await scope.Transaction.Connection!.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO inventory.tag_number_series (prefix, last_no) VALUES (@Prefix, 1)
            ON CONFLICT (prefix) DO UPDATE SET last_no = inventory.tag_number_series.last_no + 1
            RETURNING last_no
            """, new { Prefix = prefix }, scope.Transaction, cancellationToken: ct));
        return FormatTagNo(prefix, next);
    }

    /// <summary>D5 pads to at least 5 digits and never truncates (SQL lpad would cut 123456 to 12345).</summary>
    public static string FormatTagNo(string prefix, long no) => $"{prefix}{no:D5}";

    /// <summary>The stored tag of this branch, locked for this transaction (FOR UPDATE). Null: none, or another branch's.</summary>
    public static Task<Tag?> GetForUpdateAsync(long id, long branchId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Transaction.Connection!.QuerySingleOrDefaultAsync<Tag>(new CommandDefinition(
            "SELECT * FROM inventory.tag WHERE id = @Id AND branch_id = @Branch FOR UPDATE",
            new { Id = id, Branch = branchId }, scope.Transaction, cancellationToken: ct));

    /// <summary>Appends one row to the stock movement ledger, in the caller's transaction.</summary>
    public static Task InsertMovementAsync(
        ClientWriteScope scope, long tagId, string type, long? fromBranch, long? toBranch,
        decimal gross, decimal net, decimal fine, string? reason = null, string? refDocType = null, long? refDocId = null,
        CancellationToken ct = default) =>
        scope.Transaction.Connection!.ExecuteAsync(new CommandDefinition("""
            INSERT INTO inventory.stock_movement
                (tag_id, movement_type, from_branch_id, to_branch_id, gross_wt, net_wt, fine_wt, reason, ref_doc_type, ref_doc_id)
            VALUES (@TagId, @Type, @From, @To, @Gross, @Net, @Fine, @Reason, @RefType, @RefId)
            """,
            new { TagId = tagId, Type = type, From = fromBranch, To = toBranch, Gross = gross, Net = net, Fine = fine, Reason = reason, RefType = refDocType, RefId = refDocId },
            scope.Transaction, cancellationToken: ct));
}

/// <param name="Tolerance">Grams the pieces may weigh more together: a tray is weighed once, its pieces one by one.</param>
public sealed record PurchaseLineRow(
    long CategoryId, long PurityId, long SupplierId, int PiecesLeft, decimal NetWtLeft, decimal Tolerance, bool Closed);

[Scoped]
public sealed class TagStoneRepository(IClientDb db) : BaseRepository<TagStone, long>(db)
{
    protected override string TableName => "inventory.tag_stone";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } =
        ["tag_id", "line_no", "stone_type_id", "pieces", "weight", "weight_unit", "weight_g", "rate", "amount"];

    protected override IReadOnlyList<string> UpdateColumns { get; } =
        ["line_no", "stone_type_id", "pieces", "weight", "weight_unit", "weight_g", "rate", "amount"];

    protected override long GetKey(TagStone entity) => entity.Id;

    protected override object MapToParameters(TagStone s) => new
    {
        id = s.Id,
        tag_id = s.TagId,
        line_no = s.LineNo,
        stone_type_id = s.StoneTypeId,
        pieces = s.Pieces,
        weight = s.Weight,
        weight_unit = s.WeightUnit,
        weight_g = s.WeightG,
        rate = s.Rate,
        amount = s.Amount,
    };

    public static async Task<List<TagStone>> ForTagAsync(long tagId, ClientWriteScope scope, CancellationToken ct) =>
        (await scope.Transaction.Connection!.QueryAsync<TagStone>(new CommandDefinition(
            "SELECT * FROM inventory.tag_stone WHERE tag_id = @Id ORDER BY line_no, id", new { Id = tagId }, scope.Transaction, cancellationToken: ct))).AsList();
}

[Scoped]
public sealed class TagHuidRepository(IClientDb db) : BaseRepository<TagHuid, long>(db)
{
    protected override string TableName => "inventory.tag_huid";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } = ["tag_id", "huid"];
    protected override IReadOnlyList<string> UpdateColumns { get; } = ["huid"];

    protected override long GetKey(TagHuid entity) => entity.Id;

    protected override object MapToParameters(TagHuid h) => new { id = h.Id, tag_id = h.TagId, huid = h.Huid };

    public static async Task<List<TagHuid>> ForTagAsync(long tagId, ClientWriteScope scope, CancellationToken ct) =>
        (await scope.Transaction.Connection!.QueryAsync<TagHuid>(new CommandDefinition(
            "SELECT * FROM inventory.tag_huid WHERE tag_id = @Id ORDER BY id", new { Id = tagId }, scope.Transaction, cancellationToken: ct))).AsList();

    /// <summary>
    /// HUIDs among <paramref name="huids"/> that sit on another IN_STOCK tag, with that tag's number. A friendly
    /// pre-check; the partial unique index ux_tag_huid_in_stock is what actually stops two parallel saves.
    /// </summary>
    public static async Task<Dictionary<string, string>> InStockElsewhereAsync(
        IReadOnlyCollection<string> huids, long? tagId, ClientWriteScope scope, CancellationToken ct) =>
        (await scope.Transaction.Connection!.QueryAsync<(string Huid, string TagNo)>(new CommandDefinition("""
            SELECT h.huid, t.tag_no FROM inventory.tag_huid h JOIN inventory.tag t ON t.id = h.tag_id
            WHERE h.in_stock AND h.huid = ANY(@Huids) AND h.tag_id IS DISTINCT FROM @TagId
            """, new { Huids = huids.ToArray(), TagId = tagId }, scope.Transaction, cancellationToken: ct)))
            .ToDictionary(r => r.Huid, r => r.TagNo, StringComparer.Ordinal);
}
