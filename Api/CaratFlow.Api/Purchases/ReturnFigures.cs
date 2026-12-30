using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Tags;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// Works out a return line by line, for the screen and once more before it is saved. The shares come from the SQL functions of migration
/// 135 (<c>purchase.goods_share</c>, <c>gst_share</c>, <c>gst_of_agreed</c>), the same ones its guard uses: there is no second formula.
/// </summary>
internal static class ReturnFigures
{
    public const int MaxLines = 200;

    /// <summary>One line with everything the INSERT needs. <paramref name="Index"/>: its place in the request, for messages.</summary>
    public sealed record Line(int Index, ReturnLineInput Input, string Kind, int Pieces, decimal? GrossWt, decimal StoneWt, ReturnLineFigures Figures);

    private sealed class TagRow
    {
        public long Id { get; set; }
        public string TagNo { get; set; } = "";
        public string Status { get; set; } = "";
        public int RowVersion { get; set; }
        public long? SupplierId { get; set; }
        public string? SupplierName { get; set; }
        public decimal GrossWt { get; set; }
        public decimal? CostAmount { get; set; }
        public long? BillId { get; set; }
        public long? BillBranchId { get; set; }
        public string? SentBackWith { get; set; }
    }

    private sealed class BillLineRow
    {
        public long Id { get; set; }
        public long BillId { get; set; }
        public int Pieces { get; set; }
        public decimal GrossWt { get; set; }
        public decimal NetWt { get; set; }
        public decimal Amount { get; set; }
        public int Used { get; set; }
        public decimal UsedGross { get; set; }
        public decimal UsedNet { get; set; }
        public decimal UsedCost { get; set; }
    }

    private sealed class BillRow
    {
        public long Id { get; set; }
        public decimal Goods { get; set; }
        public decimal Other { get; set; }
        public decimal Gst { get; set; }
        public decimal Back { get; set; }
        public decimal BackGst { get; set; }
    }

    private const string TagSelect = """
        SELECT t.id AS "Id", t.tag_no AS "TagNo", t.status AS "Status", t.row_version AS "RowVersion", t.supplier_id AS "SupplierId", p.name AS "SupplierName",
               t.gross_wt AS "GrossWt", t.cost_amount AS "CostAmount", b.id AS "BillId", b.branch_id AS "BillBranchId",
               CASE WHEN t.status = 'SENT_BACK' THEN (SELECT r.return_no FROM purchase.valid_return_line x JOIN purchase.goods_return r ON r.id = x.return_id
                                                      WHERE x.tag_id = t.id LIMIT 1) END AS "SentBackWith"
        FROM inventory.tag t
        LEFT JOIN core.parties p ON p.id = t.supplier_id
        LEFT JOIN purchase.bill_line l ON l.id = t.purchase_line_id
        LEFT JOIN purchase.bill b ON b.id = l.bill_id
        """;

    /// <summary>A tag of this branch by its number, or why it can't go back (field <c>tagNo</c>).</summary>
    public static async Task<long> FindTagAsync(string tagNo, long? supplierId, long branchId, NpgsqlConnection conn, CancellationToken ct)
    {
        // Tag numbers are stored in capitals, so the unique index is used (see TagQueries.HeadByNo).
        var tag = await conn.QuerySingleOrDefaultAsync<TagRow>(new CommandDefinition($"{TagSelect} WHERE t.tag_no = upper(@tagNo) AND t.branch_id = @branchId",
            new { tagNo, branchId }, cancellationToken: ct));
        var problem = tag is null ? AppErrors.Detail(MessageCodes.ReturnTagUnknown, "tagNo", new { no = tagNo }) : WhyNot(tag, supplierId, branchId, "tagNo");
        if (problem is not null) AppErrors.ValidationMany([problem]);
        return tag!.Id;
    }

    private static AppErrorDetail? WhyNot(TagRow t, long? supplierId, long branchId, string field)
    {
        var no = t.TagNo;
        if (t.Status == TagStatus.Sold) return AppErrors.Detail(MessageCodes.ReturnTagSold, field, new { no });
        if (t.Status == TagStatus.SentBack) return AppErrors.Detail(MessageCodes.ReturnTagSentBack, field, new { no, doc = t.SentBackWith });
        if (t.Status != TagStatus.InStock) return AppErrors.Detail(MessageCodes.ReturnTagRemoved, field, new { no });
        if (t.SupplierId is null) return AppErrors.Detail(MessageCodes.ReturnTagNoSupplier, field, new { no });
        if (supplierId is not null && t.SupplierId != supplierId) return AppErrors.Detail(MessageCodes.ReturnTagOtherSupplier, field, new { no, supplier = t.SupplierName });
        if (t.BillBranchId is { } b && b != branchId) return AppErrors.Detail(MessageCodes.ReturnTagOtherBranchBill, field, new { no });
        return null;
    }

    /// <summary>
    /// The lines in the order they are stored: tagged pieces as scanned, then the others by bill line. That is the order of the locks, and
    /// the GST shares are given out in it, so screen, save and guard must all use it.
    /// </summary>
    private static IEnumerable<(ReturnLineInput Line, int Index)> InOrder(IReadOnlyList<ReturnLineInput> lines) => lines.Select((l, i) => (Line: l, Index: i))
        .OrderBy(x => x.Line.Kind == ReturnKinds.Tag ? 0 : 1).ThenBy(x => x.Line.Kind == ReturnKinds.Tag ? 0 : x.Line.BillLineId)
        .ThenBy(x => x.Line.Kind, StringComparer.Ordinal).ThenBy(x => x.Index);

    /// <param name="errors">Gets everything a save would refuse. A line with an unusable piece has no figures.</param>
    public static async Task<IReadOnlyList<Line>> WorkOutAsync(
        long supplierId, bool hasGstin, IReadOnlyList<ReturnLineInput> lines, long branchId, FieldErrors errors, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var tags = (await conn.QueryAsync<TagRow>(new CommandDefinition($"{TagSelect} WHERE t.id = ANY(@Ids) AND t.branch_id = @branchId",
            new { Ids = lines.Where(l => l.TagId is not null).Select(l => l.TagId!.Value).Distinct().ToArray(), branchId }, tx, cancellationToken: ct))).ToDictionary(t => t.Id);
        var billLines = (await conn.QueryAsync<BillLineRow>(new CommandDefinition("""
            SELECT l.id AS "Id", l.bill_id AS "BillId", l.pieces AS "Pieces", l.gross_wt AS "GrossWt", l.net_wt AS "NetWt", l.amount AS "Amount",
                   u.pieces AS "Used", u.gross AS "UsedGross", u.net AS "UsedNet", u.cost AS "UsedCost"
            FROM purchase.bill_line l JOIN purchase.bill b ON b.id = l.bill_id CROSS JOIN LATERAL purchase.line_used(l.id) u
            WHERE l.id = ANY(@Ids) AND b.branch_id = @branchId AND b.supplier_id = @supplierId
              AND NOT EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = b.id)
            """, new { Ids = lines.Where(l => l.BillLineId is not null).Select(l => l.BillLineId!.Value).Distinct().ToArray(), branchId, supplierId }, tx, cancellationToken: ct)))
            .ToDictionary(l => l.Id);
        var bills = (await conn.QueryAsync<BillRow>(new CommandDefinition("""
            SELECT b.id AS "Id", b.goods_amount AS "Goods", b.other_amount AS "Other", b.gst_amount AS "Gst", COALESCE(sum(x.share_goods), 0) AS "Back", COALESCE(sum(x.share_gst), 0) AS "BackGst"
            FROM purchase.bill b LEFT JOIN purchase.valid_return_line x ON x.bill_id = b.id WHERE b.id = ANY(@Ids) GROUP BY b.id
            """, new { Ids = tags.Values.Where(t => t.BillId is not null).Select(t => t.BillId!.Value).Concat(billLines.Values.Select(l => l.BillId)).Distinct().ToArray() },
            tx, cancellationToken: ct))).ToDictionary(b => b.Id);

        var done = new List<Line>();
        var seen = new HashSet<(string?, long?)>();
        foreach (var (l, i) in InOrder(lines))
        {
            var path = $"lines[{i}]";
            if (l.Kind is not (ReturnKinds.Tag or ReturnKinds.Untagged or ReturnKinds.Missing) || !seen.Add((l.Kind, l.Kind == ReturnKinds.Tag ? l.TagId : l.BillLineId)))
            {
                errors.Add(MessageCodes.ValidationError, path);
                continue;
            }
            var reason = FieldErrors.Clean(l.Reason);
            errors.MaxLength($"{path}.reason", reason, 200);
            errors.Decimal($"{path}.goodsAmount", l.GoodsAmount, 14, 2);
            errors.Decimal($"{path}.gstAmount", l.GstAmount, 14, 2);
            errors.Decimal($"{path}.grossWt", l.GrossWt, 12, 3);
            errors.Decimal($"{path}.stoneWt", l.StoneWt, 12, 3);

            var (pieces, gross, stone, expected) = (1, l.GrossWt, 0m, (decimal?)null);
            BillRow? bill = null;
            BillLineRow? row = null;
            var (goods, counted) = ((decimal?)null, 0m);
            if (l.Kind == ReturnKinds.Tag)
            {
                var tag = tags.GetValueOrDefault(l.TagId ?? 0);
                var problem = tag is null ? AppErrors.Detail(MessageCodes.ReturnTagUnknown, $"{path}.tagId", new { no = "?" })
                    : WhyNot(tag, supplierId, branchId, $"{path}.tagId")
                      ?? (l.RowVersion != tag.RowVersion ? AppErrors.Detail(MessageCodes.ReturnTagChanged, $"{path}.tagId", new { no = tag.TagNo }) : null);
                if (problem is not null) { errors.Add(problem); continue; }
                expected = tag!.GrossWt;
                if (tag.BillId is { } billId) (bill, goods) = (bills[billId], tag.CostAmount ?? 0m);
            }
            else
            {
                if (!billLines.TryGetValue(l.BillLineId ?? 0, out row)) { errors.Add(MessageCodes.ValidationError, $"{path}.billLineId"); continue; }
                var (left, netLeft) = (row.Pieces - row.Used, Math.Max(row.NetWt - row.UsedNet, 0m));
                pieces = l.Pieces ?? 0;
                if (pieces <= 0) { errors.Add(l.Pieces is null ? MessageCodes.FieldRequired : MessageCodes.ValueMustBePositive, $"{path}.pieces"); continue; }
                if (pieces > left || netLeft == 0) { errors.Add(MessageCodes.SupplierReturnNoPieces, $"{path}.pieces", new { pieces = left }); continue; }
                stone = l.StoneWt ?? 0m;
                if (l.Kind == ReturnKinds.Missing && pieces == left)
                {
                    stone = Math.Max(row.GrossWt - row.UsedGross - netLeft, 0m); // nothing to weigh: what the bill has left
                    gross = netLeft + stone;
                }
                else if (l.Kind == ReturnKinds.Untagged && pieces == left) expected = row.GrossWt - row.UsedGross;
                if (gross > 0 && stone >= gross) { errors.Add(MessageCodes.NetWeightNotPositive, $"{path}.stoneWt"); continue; }
                var net = (gross ?? 0m) - stone;
                if (pieces < left && net > netLeft + ReturnWeights.TolerancePerPiece * pieces) { errors.Add(MessageCodes.SupplierReturnNoPieces, $"{path}.grossWt", new { pieces = left }); continue; }
                counted = pieces == left ? netLeft : Math.Min(net, netLeft);
                bill = bills[row.BillId];
            }
            if (gross is null) errors.Add(MessageCodes.FieldRequired, $"{path}.grossWt");
            else if (gross <= 0) errors.Add(MessageCodes.ValueMustBePositive, $"{path}.grossWt");
            var differs = gross is { } w && ReturnWeights.Differs(w, expected, pieces);

            if (bill is null) // without a bill: both amounts are typed
            {
                if (l.GoodsAmount is null) errors.Add(MessageCodes.FieldRequired, $"{path}.goodsAmount");
                if (l.GstAmount is null) errors.Add(MessageCodes.FieldRequired, $"{path}.gstAmount");
                else if (l.GstAmount > 0 && !hasGstin) errors.Add(MessageCodes.PurchaseGstNoGstin, $"{path}.gstAmount");
                else if (l.GstAmount > l.GoodsAmount) errors.Add(MessageCodes.ValueTooLarge, $"{path}.gstAmount");
                if (differs && reason is null) errors.Add(MessageCodes.SupplierReturnReason, $"{path}.reason");
                done.Add(new Line(i, l, l.Kind, 1, gross, 0m, new ReturnLineFigures(null, null, null, l.GoodsAmount, l.GstAmount, gross, gross is null ? null : expected, differs, differs)));
                continue;
            }
            if (row is not null && pieces < row.Pieces - row.Used && gross is not > 0) // its share needs its weight
            {
                done.Add(new Line(i, l, l.Kind, pieces, gross, stone, new ReturnLineFigures(null, null, null, l.GoodsAmount, l.GstAmount, gross, null, false, l.Kind == ReturnKinds.Missing)));
                continue;
            }
            var share = await conn.QuerySingleAsync<(decimal Goods, decimal Gst, decimal Most)>(new CommandDefinition("""
                SELECT s.goods, s.gst, purchase.gst_of_agreed(s.goods, s.gst, COALESCE(@agreed, s.goods))
                FROM (SELECT g.goods, purchase.gst_share(@Gst, @Goods, @Other, @Back, @BackGst, g.goods) AS gst
                      FROM (SELECT COALESCE(@known, purchase.goods_share(@amount, @total, @net, @used, @usedNet, @usedCost, @pieces, @counted)) AS goods) g) s
                """, new
            {
                agreed = l.GoodsAmount, bill.Gst, bill.Goods, bill.Other, bill.Back, bill.BackGst, known = goods, amount = row?.Amount ?? 0m, total = row?.Pieces ?? 1,
                net = row?.NetWt ?? 1m, used = row?.Used ?? 0, usedNet = row?.UsedNet ?? 0m, usedCost = row?.UsedCost ?? 0m, pieces, counted,
            }, tx, cancellationToken: ct));
            (bill.Back, bill.BackGst) = (bill.Back + share.Goods, bill.BackGst + share.Gst); // the next line of this bill goes on from here
            if (row is not null)
            {
                row.Used += pieces;
                row.UsedGross += gross ?? 0m;
                row.UsedNet += counted;
                row.UsedCost += share.Goods;
            }
            var (agreedGoods, agreedGst) = (l.GoodsAmount ?? share.Goods, l.GstAmount ?? share.Most);
            if (agreedGoods > share.Goods) errors.Add(MessageCodes.ReturnAboveShare, $"{path}.goodsAmount", new { most = share.Goods });
            else if (agreedGst > share.Most) errors.Add(MessageCodes.ReturnAboveShare, $"{path}.gstAmount", new { most = share.Most });
            var needs = l.Kind == ReturnKinds.Missing || differs || agreedGoods != share.Goods || agreedGst != share.Gst;
            if (needs && reason is null) errors.Add(MessageCodes.SupplierReturnReason, $"{path}.reason");
            done.Add(new Line(i, l, l.Kind, pieces, gross, stone,
                new ReturnLineFigures(share.Goods, share.Gst, share.Most, agreedGoods, agreedGst, gross, gross is null ? null : expected, differs, needs)));
        }
        return done;
    }
}
