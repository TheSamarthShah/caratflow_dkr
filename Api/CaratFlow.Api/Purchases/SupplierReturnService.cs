using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// Goods returned to a supplier (D27 step 3): written once, taken back only whole, by an exact opposite. This class checks what was typed
/// and says everything that is wrong at once; numbers, shares, the tag's status, its movement and the account row come from the database
/// (migration 135), which checks the same again.
/// <para>LOCK ORDER: branch (shared) → supplier → tags by id → bill lines by id → number series. The lines are locked by the guard: this login may not.</para>
/// </summary>
[Scoped]
public sealed class SupplierReturnService(SupplierSave save, TransactionRunner transactions, IClientDb db, IClientContext context, TimeProvider clock)
{
    private const string HuidIndex = "ux_tag_huid_in_stock";

    // ---- what can go back --------------------------------------------------------------------------------------------------

    /// <summary>A scanned tag that may go back, or the reason why not.</summary>
    public async Task<ReturnPiece> TagAsync(ReturnTagRequest r, CancellationToken ct)
    {
        var no = FieldErrors.Clean(r.TagNo);
        if (no is null) AppErrors.Validation(MessageCodes.FieldRequired, "tagNo");
        await using var conn = await db.OpenAsync(ct);
        var id = await ReturnFigures.FindTagAsync(no!, r.SupplierId, context.BranchId, conn, ct);
        return await conn.QuerySingleAsync<ReturnPiece>(new CommandDefinition("""
            SELECT t.id AS "TagId", t.row_version AS "RowVersion", t.tag_no AS "TagNo", c.name AS "CategoryName", m.code AS "PurityCode",
                   (SELECT string_agg(h.huid, ', ' ORDER BY h.id) FROM inventory.tag_huid h WHERE h.tag_id = t.id) AS "Huids",
                   p.id AS "SupplierId", p.name AS "SupplierName", b.id AS "BillId", b.bill_no AS "BillNo", b.supplier_bill_no AS "SupplierBillNo"
            FROM inventory.tag t
            JOIN inventory.item_category c ON c.id = t.category_id
            JOIN core.metal_purities m ON m.id = t.purity_id
            JOIN core.parties p ON p.id = t.supplier_id
            LEFT JOIN purchase.bill_line l ON l.id = t.purchase_line_id
            LEFT JOIN purchase.bill b ON b.id = l.bill_id
            WHERE t.id = @id
            """, new { id }, cancellationToken: ct));
    }

    /// <summary>The supplier, and their bill lines of this branch with pieces that never got a tag.</summary>
    public async Task<ReturnSupplier> SupplierAsync(long supplierId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<(string Name, bool Active, string? Gstin)?>(new CommandDefinition("""
            SELECT name, is_active AND is_supplier, gstin FROM core.parties WHERE id = @supplierId AND (branch_id IS NULL OR branch_id = @Branch)
            """, new { supplierId, Branch = context.BranchId }, cancellationToken: ct));
        if (p is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = supplierId });
        var lines = (await conn.QueryAsync<ReturnableLine>(new CommandDefinition("""
            SELECT l.id AS "BillLineId", b.id AS "BillId", b.bill_no AS "BillNo", b.supplier_bill_no AS "SupplierBillNo", b.supplier_bill_date AS "SupplierBillDate",
                   l.line_no::int AS "LineNo", c.name AS "CategoryName", m.code AS "PurityCode", l.pieces - u.pieces AS "PiecesLeft",
                   EXISTS (SELECT 1 FROM purchase.line_close x WHERE x.line_id = l.id) AS "Closed"
            FROM purchase.bill b
            JOIN purchase.bill_line l ON l.bill_id = b.id
            JOIN inventory.item_category c ON c.id = l.category_id
            JOIN core.metal_purities m ON m.id = l.purity_id
            CROSS JOIN LATERAL purchase.line_used(l.id) u
            WHERE b.supplier_id = @supplierId AND b.branch_id = @Branch AND l.pieces > u.pieces
              AND NOT EXISTS (SELECT 1 FROM purchase.bill_cancel x WHERE x.bill_id = b.id)
            ORDER BY b.supplier_bill_date DESC, b.id DESC, l.line_no
            """, new { supplierId, Branch = context.BranchId }, cancellationToken: ct))).AsList();
        return new ReturnSupplier(supplierId, p!.Value.Name, p.Value.Active, !string.IsNullOrWhiteSpace(p.Value.Gstin), lines);
    }

    /// <summary>What a save would store now. Nothing is locked: another counter may still be faster.</summary>
    public async Task<ReturnPreview> PreviewAsync(ReturnPreviewRequest r, CancellationToken ct)
    {
        var lines = Lines(r.Lines, r.SupplierId);
        await using var conn = await db.OpenAsync(ct);
        // One snapshot: a return saved between two of the queries is in all of them or in none.
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var hasGstin = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT btrim(COALESCE(gstin, '')) <> '' FROM core.parties WHERE id = @SupplierId", new { r.SupplierId }, tx, cancellationToken: ct));
        var errors = new FieldErrors();
        var done = await ReturnFigures.WorkOutAsync(r.SupplierId!.Value, hasGstin, lines, context.BranchId, errors, conn, tx, ct);
        await tx.CommitAsync(ct);

        var figures = Enumerable.Repeat(new ReturnLineFigures(null, null, null, null, null, null, null, false, false), lines.Count).ToArray();
        foreach (var l in done) figures[l.Index] = l.Figures;
        var (goods, gst) = (done.Sum(l => l.Figures.GoodsAmount ?? 0m), done.Sum(l => l.Figures.GstAmount ?? 0m));
        var loss = done.Where(l => l.Figures.ShareGoods is not null).Sum(l => l.Figures.ShareGoods!.Value + l.Figures.ShareGst!.Value - l.Figures.GoodsAmount!.Value - l.Figures.GstAmount!.Value);
        return new ReturnPreview(figures, done.Where(l => l.Kind != ReturnKinds.Missing).Sum(l => l.Pieces), done.Where(l => l.Kind == ReturnKinds.Missing).Sum(l => l.Pieces),
            done.Where(l => l.Kind != ReturnKinds.Missing).Sum(l => l.GrossWt ?? 0m), goods, gst, goods + gst, loss, errors.Details);
    }

    private static List<ReturnLineInput> Lines(IReadOnlyList<ReturnLineInput?>? lines, long? supplierId)
    {
        if (supplierId is null) AppErrors.Validation(MessageCodes.FieldRequired, "supplierId");
        if (lines is null || lines.Count == 0) AppErrors.Validation(MessageCodes.ReturnNothing, "lines");
        if (lines!.Count > ReturnFigures.MaxLines || lines.Any(l => l is null)) AppErrors.Validation(MessageCodes.ValidationError, "lines");
        return lines.Select(l => l! with { Kind = FieldErrors.Clean(l.Kind)?.ToUpperInvariant() }).ToList();
    }

    // ---- writing -----------------------------------------------------------------------------------------------------------

    public async Task<SupplierReturnResponse> SaveAsync(SupplierReturnRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = SupplierSave.Key(r.SaveKey, errors);
        var note = FieldErrors.Clean(r.Note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();
        var lines = Lines(r.Lines, r.SupplierId);

        var a = await save.RunAsync(SupplierDocument.GoodsReturn, key, id => GetAsync(id, ct), stored => IsSame(stored, r.SupplierId!.Value, note, lines),
            async (branch, today, scope, token) =>
        {
            var (conn, tx) = (scope.Connection, scope.Transaction);
            var hasGstin = await save.LockSupplierAsync(r.SupplierId!.Value, scope, token);
            if (await SupplierSave.ExistsAsync(SupplierDocument.GoodsReturn, key, scope, token)) return null; // the twin committed while we waited
            // All pieces in one statement, by id: a sale or a second return of some of them waits here, or we for it, never in a circle.
            await conn.ExecuteAsync(new CommandDefinition("SELECT 1 FROM inventory.tag WHERE id = ANY(@Ids) ORDER BY id FOR NO KEY UPDATE",
                new { Ids = lines.Where(l => l.TagId is not null).Select(l => l.TagId!.Value).ToArray() }, tx, cancellationToken: token));

            var wrong = new FieldErrors();
            var done = await ReturnFigures.WorkOutAsync(r.SupplierId.Value, hasGstin, lines, context.BranchId, wrong, conn, tx, token);
            // Another return of the same bill was first, or a weight was corrected: whoever agreed on the amounts must see the new ones.
            if (done.Any(l => (l.Input.ShareGoods, l.Input.ShareGst) != (l.Figures.ShareGoods, l.Figures.ShareGst) && l.Figures.ShareGoods is not null))
                AppErrors.Conflict(MessageCodes.SupplierShareChanged);
            var (goods, gst) = (done.Sum(l => l.Figures.GoodsAmount ?? 0m), done.Sum(l => l.Figures.GstAmount ?? 0m));
            if (!wrong.Any && goods + gst <= 0) wrong.Add(MessageCodes.ReturnNothing, "lines");
            wrong.ThrowIfAny();

            var id = await InsertAsync(key, r.SupplierId, note, correctsId: null, branch, today, scope, token, new
            {
                Pieces = done.Where(l => l.Kind != ReturnKinds.Missing).Sum(l => l.Pieces), Missing = done.Where(l => l.Kind == ReturnKinds.Missing).Sum(l => l.Pieces),
                Goods = goods, Gst = gst,
            });
            for (var i = 0; i < done.Count; i++)
            {
                var l = done[i];
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO purchase.goods_return_line (return_id, line_no, kind, tag_id, bill_line_id, pieces, gross_wt, stone_wt, goods_amount, gst_amount, reason)
                    VALUES (@id, @no, @Kind, @TagId, @BillLineId, @Pieces, @GrossWt, @StoneWt, @GoodsAmount, @GstAmount, @Reason)
                    """, new
                {
                    id, no = i + 1, l.Kind, TagId = l.Kind == ReturnKinds.Tag ? l.Input.TagId : null, BillLineId = l.Kind == ReturnKinds.Tag ? null : l.Input.BillLineId,
                    l.Pieces, l.GrossWt, l.StoneWt, l.Figures.GoodsAmount, l.Figures.GstAmount, Reason = FieldErrors.Clean(l.Input.Reason),
                }, tx, cancellationToken: token));
            }
            return id;
        }, ct);
        return new SupplierReturnResponse(a.Document, a.AlreadySaved, a.Different);
    }

    /// <summary>
    /// The whole return taken back, dated today: the pieces are in stock again and the account is as before. Not while the supplier's note
    /// is entered, and not when one of the HUIDs is in stock under another tag. If the supplier paid the advance out meanwhile, the shop
    /// owes that money again: a debt a payment can name.
    /// </summary>
    public async Task<SupplierReturnResponse> TakeBackAsync(long id, SupplierCorrectRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = SupplierSave.Key(r.SaveKey, errors);
        var note = FieldErrors.Clean(r.Note);
        errors.Required("note", note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();
        try
        {
            var a = await save.RunAsync(SupplierDocument.GoodsReturn, key, x => GetAsync(x, ct), stored => stored.CorrectsId == id && stored.Note == note,
                async (branch, today, scope, token) =>
            {
                await save.EnsureOwnAsync(SupplierDocument.GoodsReturn, id, scope, token);
                return await InsertAsync(key, supplierId: null, note, id, branch, today, scope, token, new { Pieces = 1, Missing = 0, Goods = 1m, Gst = 0m }); // replaced by the guard
            }, ct);
            return new SupplierReturnResponse(a.Document, a.AlreadySaved, a.Different);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == HuidIndex)
        {
            await using var conn = await db.OpenAsync(ct);
            var clash = await conn.QueryFirstOrDefaultAsync<(string Huid, string TagNo, long BranchId)?>(new CommandDefinition("""
                SELECT h.huid, o.tag_no, o.branch_id
                FROM purchase.goods_return_line l
                JOIN inventory.tag_huid h  ON h.tag_id = l.tag_id
                JOIN inventory.tag_huid oh ON oh.huid = h.huid AND oh.in_stock AND oh.tag_id <> h.tag_id
                JOIN inventory.tag o       ON o.id = oh.tag_id
                WHERE l.return_id = @id ORDER BY h.huid LIMIT 1
                """, new { id }, cancellationToken: ct));
            if (clash is not { } c) throw; // sold a moment ago: trying again works
            if (c.BranchId == context.BranchId) AppErrors.Conflict(MessageCodes.ReturnHuidInStock, new { huid = c.Huid, tagNo = c.TagNo }, ex);
            AppErrors.Conflict(MessageCodes.ReturnHuidInStockOtherBranch, new { huid = c.Huid }, ex);
            throw;
        }
    }

    private async Task<long?> InsertAsync(
        Guid key, long? supplierId, string? note, long? correctsId, BillingBranch branch, DateOnly today, ClientWriteScope scope, CancellationToken ct, object sums)
    {
        var p = new DynamicParameters(sums);
        p.AddDynamicParams(new
        {
            Branch = context.BranchId, key, today, supplierId, note, correctsId, branch.Name, branch.LegalName, Address = ShopDetails.PrintedAddress(branch), branch.Phone, branch.Gstin,
        });
        return await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO purchase.goods_return (branch_id, save_key, business_day, supplier_id, pieces, missing_pieces, goods_amount, gst_amount, total_amount, note, corrects_id,
                                               seller_name, seller_legal_name, seller_address, seller_phone, seller_gstin)
            VALUES (@Branch, @key, @today, @supplierId, @Pieces, @Missing, @Goods, @Gst, @Goods + @Gst, @note, @correctsId, @Name, @LegalName, @Address, @Phone, @Gstin)
            RETURNING id
            """, p, scope.Transaction, cancellationToken: ct));
    }

    private static bool IsSame(SupplierReturnDto stored, long supplierId, string? note, IReadOnlyList<ReturnLineInput> lines) =>
        stored.CorrectsId is null && stored.SupplierId == supplierId && stored.Note == note
        && stored.Lines.Select(l => (l.Kind, l.TagId ?? l.BillLineId, l.Pieces, l.GoodsAmount, l.GstAmount, l.Reason)).ToHashSet().SetEquals(
            lines.Select(l => (l.Kind!, l.Kind == ReturnKinds.Tag ? l.TagId : l.BillLineId, l.Kind == ReturnKinds.Tag ? 1 : l.Pieces ?? 0, l.GoodsAmount ?? -1m, l.GstAmount ?? -1m, FieldErrors.Clean(l.Reason))))
        && stored.Lines.All(l => l.Kind == ReturnKinds.Missing || lines.Any(x => x.GrossWt == l.GrossWt && (l.TagId is null ? x.BillLineId == l.BillLineId : x.TagId == l.TagId)));

    // ---- reading: this branch's returns (D2) ----------------------------------------------------------------------------------

    /// <summary>The next copy of the paper. Its number, user and time come from the database, which queues two people on the supplier's lock.</summary>
    public Task<SupplierReturnPrint> PrintAsync(long id, CancellationToken ct) => transactions.ExecuteAsync(async (scope, token) =>
    {
        // INSERT ... SELECT: no row for another branch's return, so no copy is counted for it.
        var copy = await scope.Connection.QuerySingleOrDefaultAsync<Copy>(new CommandDefinition("""
            INSERT INTO purchase.goods_return_print (return_id) SELECT id FROM purchase.goods_return WHERE id = @id AND branch_id = @Branch
            RETURNING copy_no AS "No", printed_at AS "At", (SELECT u.full_name FROM core.users u WHERE u.id = printed_by) AS "By"
            """, new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
        if (copy is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return new SupplierReturnPrint(copy.No, copy.At, copy.By, await ReadAsync(id, scope.Connection, scope.Transaction, token));
    }, ct);

    private sealed class Copy
    {
        public int No { get; set; }
        public DateTimeOffset At { get; set; }
        public string By { get; set; } = "";
    }

    public async Task<SupplierReturnDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await ReadAsync(id, conn, null, ct);
    }

    private async Task<SupplierReturnDto> ReadAsync(long id, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var r = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT r.*, (SELECT u.full_name FROM core.users u WHERE u.id = r.created_by) AS created_by_name,
                   first.return_no AS corrects_no, second.id AS corrected_by_id, second.return_no AS corrected_by_no,
                   (SELECT count(*)::int FROM purchase.goods_return_print x WHERE x.return_id = r.id) AS copies
            FROM purchase.goods_return r
            LEFT JOIN purchase.goods_return first ON first.id = r.corrects_id
            LEFT JOIN purchase.goods_return second ON second.corrects_id = r.id
            WHERE r.id = @id AND r.branch_id = @Branch
            """, new { id, Branch = context.BranchId }, tx, cancellationToken: ct));
        if (r is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        // A taking back has no lines of its own: it shows the first return's.
        var rows = await conn.QueryAsync<LineRow>(new CommandDefinition("""
            SELECT x.*, b.bill_no, b.supplier_bill_no, b.supplier_bill_date
            FROM purchase.goods_return_line x LEFT JOIN purchase.bill b ON b.id = x.bill_id WHERE x.return_id = @Id ORDER BY x.line_no
            """, new { Id = r.CorrectsId ?? r.Id }, tx, cancellationToken: ct));
        var lines = rows.Select(l => new SupplierReturnLineDto(l.LineNo, l.Kind, l.TagId, l.TagNo, l.Huids, l.BillLineId, l.BillId, l.BillNo, l.SupplierBillNo, l.SupplierBillDate,
            l.CategoryName, l.PurityCode, l.Pieces, l.GrossWt, l.StoneWt, l.NetWt, l.ExpectedGrossWt, ReturnWeights.Differs(l.GrossWt, l.ExpectedGrossWt, l.Pieces),
            l.ShareGoods, l.ShareGst, l.GoodsAmount, l.GstAmount, l.Reason)).ToList();
        var notes = (await conn.QueryAsync<CreditNoteDto>(new CommandDefinition("""
            SELECT n.id AS "Id", n.is_confirmation AS "IsConfirmation", n.note_no AS "NoteNo", n.note_date AS "NoteDate", n.taxable_amount AS "TaxableAmount",
                   n.gst_amount AS "GstAmount", n.business_day AS "EnteredOn", (SELECT u.full_name FROM core.users u WHERE u.id = n.created_by) AS "EnteredBy",
                   (SELECT string_agg(g.return_no, ', ' ORDER BY g.id) FROM purchase.credit_note o JOIN purchase.goods_return g ON g.id = o.return_id
                    WHERE o.note_key = n.note_key AND o.return_id <> n.return_id AND g.supplier_id = @SupplierId AND o.withdraws_id IS NULL
                      AND NOT EXISTS (SELECT 1 FROM purchase.credit_note z WHERE z.withdraws_id = o.id)) AS "AlsoOn",
                   w.business_day AS "WithdrawnOn", (SELECT u.full_name FROM core.users u WHERE u.id = w.created_by) AS "WithdrawnBy", w.reason AS "WithdrawReason"
            FROM purchase.credit_note n LEFT JOIN purchase.credit_note w ON w.withdraws_id = n.id
            WHERE n.return_id = @Id AND n.withdraws_id IS NULL ORDER BY n.id
            """, new { r.Id, r.SupplierId }, tx, cancellationToken: ct))).AsList();
        var waits = r.CorrectsId is null && r.CorrectedById is null && notes.All(n => n.WithdrawnOn is not null);
        return new SupplierReturnDto(r.Id, r.ReturnNo, r.BusinessDay, r.SupplierId, r.SupplierName, r.SupplierGstin, r.SupplierPhone, r.SupplierAddress, r.Pieces, r.MissingPieces,
            lines.Where(l => l.Kind != ReturnKinds.Missing).Sum(l => l.GrossWt), r.GoodsAmount, r.GstAmount, r.TotalAmount,
            lines.Sum(l => l.ShareGoods is null ? 0m : l.ShareGoods.Value + l.ShareGst!.Value - l.GoodsAmount - l.GstAmount), r.Note,
            r.CorrectsId, r.CorrectsNo, r.CorrectedById, r.CorrectedByNo, lines,
            IsConfirmation: r.SupplierGstin is null && r.GstAmount == 0, waits, waits ? clock.TodayIst().DayNumber - r.BusinessDay.DayNumber : 0, notes,
            new InvoiceSeller(r.SellerName, r.SellerLegalName, r.SellerAddress, r.SellerPhone, StateCode: null, r.SellerGstin, BisNo: null), r.CreatedAt, r.CreatedByName, r.Copies);
    }

    private sealed class Row
    {
        public long Id { get; set; }
        public string ReturnNo { get; set; } = "";
        public DateOnly BusinessDay { get; set; }
        public long SupplierId { get; set; }
        public string SupplierName { get; set; } = "";
        public string? SupplierGstin { get; set; }
        public string? SupplierPhone { get; set; }
        public string? SupplierAddress { get; set; }
        public int Pieces { get; set; }
        public int MissingPieces { get; set; }
        public decimal GoodsAmount { get; set; }
        public decimal GstAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string? Note { get; set; }
        public long? CorrectsId { get; set; }
        public string? CorrectsNo { get; set; }
        public long? CorrectedById { get; set; }
        public string? CorrectedByNo { get; set; }
        public string? SellerName { get; set; }
        public string? SellerLegalName { get; set; }
        public string? SellerAddress { get; set; }
        public string? SellerPhone { get; set; }
        public string? SellerGstin { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string CreatedByName { get; set; } = "";
        public int Copies { get; set; }
    }

    private sealed class LineRow
    {
        public int LineNo { get; set; }
        public string Kind { get; set; } = "";
        public long? TagId { get; set; }
        public string? TagNo { get; set; }
        public string? Huids { get; set; }
        public long? BillLineId { get; set; }
        public long? BillId { get; set; }
        public string? BillNo { get; set; }
        public string? SupplierBillNo { get; set; }
        public DateOnly? SupplierBillDate { get; set; }
        public string CategoryName { get; set; } = "";
        public string PurityCode { get; set; } = "";
        public int Pieces { get; set; }
        public decimal GrossWt { get; set; }
        public decimal StoneWt { get; set; }
        public decimal NetWt { get; set; }
        public decimal? ExpectedGrossWt { get; set; }
        public decimal? ShareGoods { get; set; }
        public decimal? ShareGst { get; set; }
        public decimal GoodsAmount { get; set; }
        public decimal GstAmount { get; set; }
        public string? Reason { get; set; }
    }
}
