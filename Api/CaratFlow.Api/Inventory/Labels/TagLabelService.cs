using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Inventory.Tags;
using Dapper;

namespace CaratFlow.Api.Inventory.Labels;

/// <summary>
/// Opening the print of labels (D26, migration 126). Every label is counted when the server answers, because the browser can't
/// tell whether paper came out: a cancelled dialog or a lost answer uses a number too (as bills do, D18 "Printing").
/// All or nothing: when one piece can't be printed, none is, and the answer names it.
/// </summary>
[Scoped]
public sealed class TagLabelService(IClientDb db, TransactionRunner transactions, IClientContext context, IUserAccessService access,
    TagLabelSettingsService settings)
{
    /// <summary>One browser print. More than this makes Chrome's print preview slow.</summary>
    public const int MaxLabels = 500;
    private const int NamedTags = 10;

    /// <summary>How many labels a print of the filtered list would be. Changes nothing.</summary>
    public async Task<TagLabelCheck> CheckAsync(TagLabelCheckRequest request, CancellationToken ct)
    {
        var p = new DynamicParameters(new { Branch = context.BranchId, request.Reprints, Max = MaxLabels });
        var query = request.Query ?? new GridQueryRequest(null, null, null, null);
        // A filter on the cost is only for whoever may see it. The label itself has nothing to do with it.
        var withCost = (await access.GetAsync(ct)).Has(Permissions.StockViewCost);
        var grid = GridQuerySql.Build(query with { Page = null, Sort = null }, withCost ? TagQueries.ListMapWithCost : TagQueries.ListMap, p);
        await using var conn = await db.OpenAsync(ct);
        // One statement, so the three numbers and the list are of the same moment. MATERIALIZED (PostgreSQL 12+): the
        // filtered tags are worked out once, not again for each part that reads them.
        var rows = (await conn.QueryAsync<CheckRow>(new CommandDefinition($"""
            WITH m AS MATERIALIZED (
                SELECT t.id, t.tag_no, t.status = 'IN_STOCK' AS here,
                       COALESCE((SELECT max(lp.copy_no) FROM inventory.tag_label_print lp WHERE lp.tag_id = t.id), 0) AS prints
                FROM {TagQueries.From} WHERE t.branch_id = @Branch AND {grid.Where}
            ), n AS (
                SELECT (count(*) FILTER (WHERE here AND prints = 0))::int AS without, (count(*) FILTER (WHERE here AND prints > 0))::int AS with_label,
                       (count(*) FILTER (WHERE NOT here))::int AS not_in_stock
                FROM m
            )
            SELECT n.without, n.with_label, n.not_in_stock, x.id AS tag_id, x.tag_no, x.prints
            FROM n LEFT JOIN LATERAL (
                SELECT id, tag_no, prints FROM m WHERE here AND (@Reprints OR prints = 0) ORDER BY tag_no LIMIT @Max) x ON TRUE
            ORDER BY x.tag_no
            """, p, cancellationToken: ct))).AsList();
        var first = rows[0]; // n is always one row, also when nothing matches
        return new TagLabelCheck(first.Without, first.WithLabel, first.NotInStock, MaxLabels,
            rows.Where(r => r.TagId is not null).Select(r => new TagLabelItem(r.TagId!.Value, r.Prints ?? 0)).ToList(),
            first.TagNo, rows[^1].TagNo);
    }

    public async Task<TagLabelPrintResponse> PrintAsync(TagLabelPrintRequest request, CancellationToken ct)
    {
        var items = request.Items ?? [];
        if (items.Count == 0 || items.DistinctBy(i => i.TagId).Count() != items.Count) AppErrors.Validation(MessageCodes.ValidationError, field: "items");
        if (items.Count > MaxLabels) AppErrors.Validation(MessageCodes.LabelTooMany, field: null, new { max = MaxLabels });
        return await transactions.ExecuteAsync((scope, token) => PrintAsync(items, scope, token), ct);
    }

    private async Task<TagLabelPrintResponse> PrintAsync(IReadOnlyList<TagLabelItem> items, ClientWriteScope scope, CancellationToken ct)
    {
        var conn = scope.Connection;
        var ids = items.Select(i => i.TagId).ToArray();

        // 1. Lock the pieces, lowest id first, the order in which billing claims and a void returns them: two transactions
        //    that take the same pieces in the same order can wait for each other but never deadlock.
        //    FOR NO KEY UPDATE is the lock a plain UPDATE takes. It stops a sale, an edit and a second print, but not a
        //    foreign key check (FOR KEY SHARE), so saving an estimate with one of these pieces does not wait.
        var locked = (await conn.QueryAsync<Locked>(new CommandDefinition("""
            SELECT id, tag_no, status FROM inventory.tag WHERE id = ANY(@ids) AND branch_id = @Branch ORDER BY id FOR NO KEY UPDATE
            """, new { ids, Branch = context.BranchId }, scope.Transaction, cancellationToken: ct))).ToDictionary(t => t.Id);

        // Another branch's piece is not named (D16): it reads as missing.
        if (locked.Count != ids.Length) AppErrors.NotFound(MessageCodes.TagNotFound, new { Ids = ids.Where(id => !locked.ContainsKey(id)).ToArray() });
        var gone = items.Where(i => locked[i.TagId].Status != TagStatus.InStock).ToList();
        if (gone.Count > 0) AppErrors.Conflict(MessageCodes.LabelNotInStock, new { tags = Names(gone) });

        // 2. A new statement, so (READ COMMITTED) it sees what was committed while step 1 waited.
        var now = (await conn.QueryAsync<LabelRow>(new CommandDefinition($"""
            SELECT t.id, t.row_version, {Content},
                   COALESCE((SELECT max(lp.copy_no) FROM inventory.tag_label_print lp WHERE lp.tag_id = t.id), 0) AS prints
            FROM inventory.tag t JOIN core.metal_purities m ON m.id = t.purity_id WHERE t.id = ANY(@ids)
            """, new { ids }, scope.Transaction, cancellationToken: ct))).ToDictionary(t => t.Id);
        var printed = items.Where(i => now[i.TagId].Prints != i.PrintedBefore).ToList();
        if (printed.Count > 0) AppErrors.Conflict(MessageCodes.LabelPrintedMeanwhile, new { tags = Names(printed) });

        // 3. Count them. unnest() of several arrays makes one row per position: 500 rows in one statement.
        var rows = items.Select(i => now[i.TagId]).ToList();
        var printedAt = await conn.ExecuteScalarAsync<DateTimeOffset>(new CommandDefinition("""
            WITH added AS (
                INSERT INTO inventory.tag_label_print (tag_id, copy_no, row_version, purity_code, gross_wt, stone_wt, net_wt, huids)
                SELECT * FROM unnest(@ids, @copies, @versions, @purities, @gross, @stone, @net, @huids)
                RETURNING printed_at)
            SELECT max(printed_at) FROM added
            """, new
        {
            ids, copies = rows.Select(r => r.Prints + 1).ToArray(), versions = rows.Select(r => r.RowVersion).ToArray(),
            purities = rows.Select(r => r.PurityCode).ToArray(), gross = rows.Select(r => r.GrossWt).ToArray(),
            stone = rows.Select(r => r.StoneWt).ToArray(), net = rows.Select(r => r.NetWt).ToArray(), huids = rows.Select(r => r.Huids).ToArray(),
        }, scope.Transaction, cancellationToken: ct));

        var label = await settings.ReadAsync(conn, scope.Transaction, ct);
        var by = await conn.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT full_name FROM core.users WHERE id = @User", new { User = context.UserId }, scope.Transaction, cancellationToken: ct));
        return new TagLabelPrintResponse(
            rows.Select(r => new TagLabelDto(r.Id, locked[r.Id].TagNo, r.PurityCode, r.GrossWt, r.StoneWt, r.NetWt,
                r.Huids.Split(", ", StringSplitOptions.RemoveEmptyEntries), r.Prints + 1)).ToList(),
            label.Format, label.ShopName ?? label.BranchName, printedAt, by ?? "");

        string Names(List<TagLabelItem> some) =>
            string.Join(", ", some.Take(NamedTags).Select(i => locked[i.TagId].TagNo)) + (some.Count > NamedTags ? $" (+{some.Count - NamedTags})" : "");
    }

    /// <summary>What stands on a label, as columns of a tag <c>t</c> with its purity <c>m</c>; the same names as in the prints table.</summary>
    private const string Content = """
        m.code AS purity_code, t.gross_wt, t.stone_wt, t.net_wt,
        COALESCE((SELECT string_agg(h.huid, ', ' ORDER BY h.id) FROM inventory.tag_huid h WHERE h.tag_id = t.id), '') AS huids
        """;

    /// <summary>A piece's prints, newest first, with <c>outdated</c> on each: something that stands on it is different now.</summary>
    public const string History = $"""
        SELECT lp.copy_no, lp.printed_at, u.full_name AS printed_by,
               -- The same version: nothing changed. Another one: compare what is on the label, since a changed cost isn't.
               lp.row_version <> c.row_version AND (lp.purity_code, lp.gross_wt, lp.stone_wt, lp.net_wt, lp.huids)
                   IS DISTINCT FROM (c.purity_code, c.gross_wt, c.stone_wt, c.net_wt, c.huids) AS outdated
        FROM inventory.tag_label_print lp
        JOIN core.users u ON u.id = lp.printed_by
        CROSS JOIN (SELECT t.row_version, {Content} FROM inventory.tag t JOIN core.metal_purities m ON m.id = t.purity_id WHERE t.id = @Id) c
        WHERE lp.tag_id = @Id ORDER BY lp.copy_no DESC
        """;

    // Dapper targets (snake_case columns, MatchNamesWithUnderscores).
    private sealed class CheckRow
    {
        public int Without { get; set; }
        public int WithLabel { get; set; }
        public int NotInStock { get; set; }
        public long? TagId { get; set; }
        public string? TagNo { get; set; }
        public int? Prints { get; set; }
    }

    private sealed class Locked
    {
        public long Id { get; set; }
        public string TagNo { get; set; } = "";
        public string Status { get; set; } = "";
    }

    private sealed class LabelRow
    {
        public long Id { get; set; }
        public int RowVersion { get; set; }
        public string PurityCode { get; set; } = "";
        public decimal GrossWt { get; set; }
        public decimal StoneWt { get; set; }
        public decimal NetWt { get; set; }
        public string Huids { get; set; } = "";
        public int Prints { get; set; }
    }
}
