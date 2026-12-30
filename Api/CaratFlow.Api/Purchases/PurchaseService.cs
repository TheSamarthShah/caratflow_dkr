using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// Suppliers' bills (D27). This class checks what was typed, says everything that is wrong at once, and adds rows. The database numbers
/// the bill, copies the supplier, works out weights, writes the account and counts the pieces (migration 132), so a second counter or
/// another code path can't get around it.
/// </summary>
[Scoped]
public sealed class PurchaseService(
    IClientDb db, TransactionRunner transactions, IClientContext context, InvoiceRepository invoices, BillingSettings settings, TimeProvider clock)
{
    private const int MaxLines = 200, MaxPieces = 10_000, MaxDays = 366, DefaultDays = 90;
    private const decimal MaxRoundOff = 10m;

    /// <summary>
    /// One row per bill with what became of its pieces, each in one place only: a tagged piece that went back counts as returned, and so
    /// does one of a closed line. @Branch is always bound.
    /// </summary>
    private const string BillSelect = """
        SELECT b.id AS "Id", b.bill_no AS "BillNo", b.business_day AS "EnteredOn", (SELECT u.full_name FROM core.users u WHERE u.id = b.created_by) AS "EnteredBy",
               b.supplier_id AS "SupplierId", b.supplier_name AS "SupplierName", b.supplier_gstin AS "SupplierGstin", b.supplier_bill_no AS "SupplierBillNo",
               b.supplier_bill_date AS "SupplierBillDate", b.pay_by AS "PayBy", b.goods_amount AS "GoodsAmount", b.other_amount AS "OtherAmount",
               b.gst_amount AS "GstAmount", b.gst_kind AS "GstKind", b.round_off AS "RoundOff", b.total_amount AS "TotalAmount", b.note AS "Note",
               s.pieces AS "Pieces", s.tagged AS "TaggedPieces", s.closed AS "ClosedPieces", s.returned AS "ReturnedPieces", s.net AS "NetWt",
               x.business_day AS "CancelledOn", (SELECT u.full_name FROM core.users u WHERE u.id = x.cancelled_by) AS "CancelledBy", x.reason AS "CancelReason"
        FROM purchase.bill b
        LEFT JOIN purchase.bill_cancel x ON x.bill_id = b.id
        CROSS JOIN LATERAL (
            SELECT sum(l.pieces)::int AS pieces, sum(l.net_wt) AS net, COALESCE(sum(l.pieces - u.pieces) FILTER (WHERE c.line_id IS NOT NULL), 0)::int AS closed,
                   sum(u.tagged - k.pieces)::int AS tagged, sum(u.returned + k.pieces)::int AS returned
            FROM purchase.bill_line l LEFT JOIN purchase.line_close c ON c.line_id = l.id
            CROSS JOIN LATERAL purchase.line_used(l.id) u
            CROSS JOIN LATERAL (SELECT count(*)::int AS pieces FROM inventory.tag t WHERE t.purchase_line_id = l.id AND t.status = 'SENT_BACK') k
            WHERE l.bill_id = b.id) s
        WHERE b.branch_id = @Branch
        """;

    public async Task<PurchaseSetup> SetupAsync(CancellationToken ct)
    {
        var rule = await invoices.TaxRuleAsync(settings.TaxRuleCode, null, ct);
        return new PurchaseSetup(clock.TodayIst(), rule is null ? null : rule.CgstPercent + rule.SgstPercent);
    }

    // ---- save ------------------------------------------------------------------------------------------------------------

    public async Task<PurchaseSaveAnswer> SaveAsync(PurchaseSaveRequest r, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var errors = new FieldErrors();
        var h = r.Header ?? new PurchaseHeaderInput(null, null, null, null, null);
        var t = r.Totals ?? new PurchaseTotalsInput(null, null, null, null);
        var lines = r.Lines?.Add ?? [];
        if (r.SaveKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "saveKey");
        var (supplierBillNo, note) = (FieldErrors.Clean(h.SupplierBillNo), FieldErrors.Clean(h.Note));
        if (h.SupplierId is null) errors.Add(MessageCodes.FieldRequired, "header.supplierId");
        errors.Required("header.supplierBillNo", supplierBillNo);
        errors.MaxLength("header.supplierBillNo", supplierBillNo, 40);
        errors.MaxLength("header.note", note, 200);
        if (h.SupplierBillDate is not { } billDate) errors.Add(MessageCodes.FieldRequired, "header.supplierBillDate");
        else if (billDate > today) errors.Add(MessageCodes.PurchaseDateFuture, "header.supplierBillDate");
        else if (h.PayBy < billDate) errors.Add(MessageCodes.DateRangeInvalid, "header.payBy");
        if (lines.Count == 0) errors.Add(MessageCodes.PurchaseNoLines, "lines");
        else if (lines.Count > MaxLines) errors.Add(MessageCodes.ValidationError, "lines");
        for (var i = 0; i < Math.Min(lines.Count, MaxLines); i++) CheckLine(errors, $"lines.add[{i}]", lines[i]);
        errors.Decimal("totals.otherAmount", t.OtherAmount, 14, 2);
        errors.Decimal("totals.gstAmount", t.GstAmount, 14, 2);
        errors.Decimal("totals.roundOff", t.RoundOff, 14, 2, allowNegative: true);
        if (Math.Abs(t.RoundOff ?? 0m) > MaxRoundOff) errors.Add(MessageCodes.PurchaseRoundOff, "totals.roundOff", new { max = MaxRoundOff });
        Positive(errors, "totals.totalAmount", t.TotalAmount, 14, 2);
        errors.ThrowIfAny();

        const string stored = "SELECT b.id FROM purchase.bill b WHERE b.save_key = @Key AND b.created_by = @User AND b.branch_id = @Branch";
        async Task<long?> StoredAsync()
        {
            await using var conn = await db.OpenAsync(ct);
            return await conn.ExecuteScalarAsync<long?>(new CommandDefinition(stored, new { Key = r.SaveKey, User = context.UserId, Branch = context.BranchId }, cancellationToken: ct));
        }

        if (await StoredAsync() is { } before) return new PurchaseSaveAnswer(await GetAsync(before, ct), true);
        try
        {
            var id = await transactions.ExecuteAsync((scope, token) => InsertAsync(r.SaveKey!.Value, h, supplierBillNo!, note, lines, t, today, scope, token), ct);
            return new PurchaseSaveAnswer(await GetAsync(id, ct), false);
        }
        catch (Exception ex) when (ex is PostgresException or AppException)
        {
            // The same save at the same moment: this one failed on what the first one stored, and the key is there now.
            if (await StoredAsync() is { } first) return new PurchaseSaveAnswer(await GetAsync(first, ct), true);
            if (ex is PostgresException { SqlState: PostgresErrorMap.PurchaseBillExists }) await RefuseSecondAsync(h.SupplierId!.Value, supplierBillNo!, h.SupplierBillDate!.Value, ct);
            throw;
        }
    }

    private async Task<long> InsertAsync(
        Guid key, PurchaseHeaderInput h, string supplierBillNo, string? note, IReadOnlyList<PurchaseLineInput> lines, PurchaseTotalsInput t, DateOnly today,
        ClientWriteScope scope, CancellationToken ct)
    {
        var (conn, tx) = (scope.Connection, scope.Transaction);
        var errors = new FieldErrors();
        var supplier = await conn.QuerySingleOrDefaultAsync<(long Id, string? Gstin)?>(new CommandDefinition(
            $"SELECT id, gstin FROM core.parties WHERE id = @Id AND {TagRepository.SupplierRule}", new { Id = h.SupplierId, Branch = context.BranchId }, tx, cancellationToken: ct));
        if (supplier is null) errors.Add(MessageCodes.SupplierNotFound, "header.supplierId");
        else if (t.GstAmount > 0 && string.IsNullOrWhiteSpace(supplier.Value.Gstin)) errors.Add(MessageCodes.PurchaseGstNoGstin, "totals.gstAmount");

        var categories = (await conn.QueryAsync<(long Id, string Metal)>(new CommandDefinition(
            "SELECT id, metal_type FROM inventory.item_category WHERE is_active AND id = ANY(@Ids)", new { Ids = lines.Select(l => l.CategoryId!.Value).Distinct().ToArray() },
            tx, cancellationToken: ct))).ToDictionary(c => c.Id, c => c.Metal);
        var purities = (await conn.QueryAsync<(long Id, string Metal, decimal Touch)>(new CommandDefinition(
            "SELECT id, metal_type, touch_percent FROM core.metal_purities WHERE is_active AND id = ANY(@Ids)", new { Ids = lines.Select(l => l.PurityId!.Value).Distinct().ToArray() },
            tx, cancellationToken: ct))).ToDictionary(p => p.Id, p => (p.Metal, p.Touch));

        var goods = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            var (l, path) = (lines[i], $"lines.add[{i}]");
            var category = categories.GetValueOrDefault(l.CategoryId!.Value);
            if (category is null) errors.Add(MessageCodes.CategoryNotFound, $"{path}.categoryId");
            if (!purities.TryGetValue(l.PurityId!.Value, out var purity)) { errors.Add(MessageCodes.PurityNotFound, $"{path}.purityId"); continue; }
            if (category is not null && category != purity.Metal) errors.Add(MessageCodes.PurityMetalMismatch, $"{path}.purityId", new { metal = category });
            // Rounded where the CHECK in 132 rounds: the charged fine weight, then the metal's amount.
            if (l.RatePerGram is { } rate)
            {
                var fine = TagWeights.Fine(TagWeights.Net(l.GrossWt!.Value, l.StoneWt ?? 0m), l.ChargedPercent ?? purity.Touch);
                var expected = Math.Round(fine * rate, 2, MidpointRounding.AwayFromZero) + (l.ExtraAmount ?? 0m);
                if (l.Amount != expected) errors.Add(MessageCodes.PurchaseAmountMismatch, $"{path}.amount", new { expected });
            }
            goods += l.Amount!.Value;
        }
        var (other, gst, roundOff) = (t.OtherAmount ?? 0m, t.GstAmount ?? 0m, t.RoundOff ?? 0m);
        var total = goods + other + gst + roundOff;
        if (!errors.Any && total != t.TotalAmount) errors.Add(MessageCodes.PurchaseTotalMismatch, "totals.totalAmount", new { expected = total, difference = t.TotalAmount!.Value - total });
        errors.ThrowIfAny();

        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO purchase.bill (branch_id, save_key, business_day, supplier_id, supplier_bill_no, supplier_bill_date, pay_by,
                                       goods_amount, other_amount, gst_amount, round_off, total_amount, note)
            VALUES (@Branch, @key, @today, @SupplierId, @supplierBillNo, @SupplierBillDate, @PayBy, @goods, @other, @gst, @roundOff, @total, @note) RETURNING id
            """, new { Branch = context.BranchId, key, today, h.SupplierId, supplierBillNo, h.SupplierBillDate, h.PayBy, goods, other, gst, roundOff, total, note },
            tx, cancellationToken: ct));
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO purchase.bill_line (bill_id, line_no, category_id, purity_id, pieces, gross_wt, stone_wt, charged_percent, rate_per_gram, extra_amount, amount)
                VALUES (@id, @no, @CategoryId, @PurityId, @Pieces, @GrossWt, @stone, @ChargedPercent, @RatePerGram, @extra, @Amount)
                """, new { id, no = i + 1, l.CategoryId, l.PurityId, l.Pieces, l.GrossWt, stone = l.StoneWt ?? 0m, l.ChargedPercent, l.RatePerGram, extra = l.ExtraAmount ?? 0m, l.Amount },
                tx, cancellationToken: ct));
        }
        return id;
    }

    private static void CheckLine(FieldErrors errors, string path, PurchaseLineInput l)
    {
        if (l.CategoryId is null) errors.Add(MessageCodes.FieldRequired, $"{path}.categoryId");
        if (l.PurityId is null) errors.Add(MessageCodes.FieldRequired, $"{path}.purityId");
        if (l.Pieces is null) errors.Add(MessageCodes.FieldRequired, $"{path}.pieces");
        else if (l.Pieces <= 0) errors.Add(MessageCodes.ValueMustBePositive, $"{path}.pieces");
        else if (l.Pieces > MaxPieces) errors.Add(MessageCodes.ValueTooLarge, $"{path}.pieces");
        Positive(errors, $"{path}.grossWt", l.GrossWt, 12, 3);
        errors.Decimal($"{path}.stoneWt", l.StoneWt, 12, 3);
        if (l.GrossWt > 0 && l.StoneWt >= l.GrossWt) errors.Add(MessageCodes.NetWeightNotPositive, $"{path}.stoneWt");
        if (l.ChargedPercent is not null) Positive(errors, $"{path}.chargedPercent", l.ChargedPercent, 6, 3);
        if (l.ChargedPercent > 150) errors.Add(MessageCodes.ValueTooLarge, $"{path}.chargedPercent");
        if (l.RatePerGram is not null) Positive(errors, $"{path}.ratePerGram", l.RatePerGram, 12, 4);
        errors.Decimal($"{path}.extraAmount", l.ExtraAmount, 14, 2);
        Positive(errors, $"{path}.amount", l.Amount, 14, 2);
    }

    private static void Positive(FieldErrors errors, string field, decimal? value, int precision, int scale)
    {
        if (value is null) errors.Add(MessageCodes.FieldRequired, field);
        else if (value <= 0) errors.Add(MessageCodes.ValueMustBePositive, field);
        else errors.Decimal(field, value, precision, scale);
    }

    /// <summary>The bill is stored already: says under which of our numbers.</summary>
    private async Task RefuseSecondAsync(long supplierId, string supplierBillNo, DateOnly date, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        // Compared as the guard does; another branch's number is no secret from the people who may enter purchases.
        var no = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT b.bill_no FROM purchase.bill b
            WHERE b.supplier_id = @supplierId AND b.supplier_bill_year = @year
              AND b.supplier_bill_key = COALESCE(NULLIF(btrim(regexp_replace(upper(@supplierBillNo), '[^[:alnum:]]+', '-', 'g'), '-'), ''), @supplierBillNo)
              AND NOT EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = b.id) LIMIT 1
            """, new { supplierId, supplierBillNo, year = date.FiscalYear() }, cancellationToken: ct));
        AppErrors.Validation(MessageCodes.PurchaseBillExists, "header.supplierBillNo", new { no = no ?? "—" });
    }

    // ---- read ------------------------------------------------------------------------------------------------------------

    public async Task<PurchaseDetail> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var p = new { id, Branch = context.BranchId };
        var bill = await conn.QuerySingleOrDefaultAsync<PurchaseBillDto>(new CommandDefinition($"{BillSelect} AND b.id = @id", p, cancellationToken: ct));
        if (bill is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        var lines = (await conn.QueryAsync<PurchaseLineDto>(new CommandDefinition("""
            SELECT l.id AS "Id", l.line_no AS "LineNo", c.name AS "CategoryName", m.code AS "PurityCode", l.metal_type AS "MetalType", l.pieces AS "Pieces",
                   l.gross_wt AS "GrossWt", l.stone_wt AS "StoneWt", l.net_wt AS "NetWt", l.fine_wt AS "FineWt", l.charged_percent AS "ChargedPercent",
                   l.charged_fine_wt AS "ChargedFineWt", l.rate_per_gram AS "RatePerGram", l.extra_amount AS "ExtraAmount", l.amount AS "Amount",
                   u.tagged - k.pieces AS "TaggedPieces", k.tagged_net - k.net AS "TaggedNetWt", u.returned + k.pieces AS "ReturnedPieces", u.net - k.tagged_net + k.net AS "ReturnedNetWt",
                   x.business_day AS "ClosedOn", x.reason AS "CloseReason", CASE WHEN x.line_id IS NOT NULL THEN l.pieces - u.pieces END AS "ClosedPieces",
                   (SELECT u.full_name FROM core.users u WHERE u.id = x.closed_by) AS "ClosedBy"
            FROM purchase.bill_line l
            JOIN inventory.item_category c ON c.id = l.category_id
            JOIN core.metal_purities m ON m.id = l.purity_id
            LEFT JOIN purchase.line_close x ON x.line_id = l.id
            CROSS JOIN LATERAL purchase.line_used(l.id) u
            CROSS JOIN LATERAL (SELECT count(*) FILTER (WHERE t.status = 'SENT_BACK')::int AS pieces, COALESCE(sum(t.net_wt) FILTER (WHERE t.status = 'SENT_BACK'), 0) AS net,
                                       COALESCE(sum(t.net_wt), 0) AS tagged_net FROM inventory.tag t WHERE t.purchase_line_id = l.id) k
            WHERE l.bill_id = @id ORDER BY l.line_no
            """, p, cancellationToken: ct))).AsList();
        var tags = (await conn.QueryAsync<PurchaseTagDto>(new CommandDefinition("""
            SELECT t.id AS "Id", t.tag_no AS "TagNo", l.line_no::int AS "LineNo", t.gross_wt AS "GrossWt", t.net_wt AS "NetWt", t.cost_amount AS "CostAmount",
                   t.status AS "Status", t.branch_id = @Branch AS "Here"
            FROM inventory.tag t JOIN purchase.bill_line l ON l.id = t.purchase_line_id WHERE l.bill_id = @id ORDER BY l.line_no, t.id
            """, p, cancellationToken: ct))).AsList();
        var returns = (await conn.QueryAsync<PurchaseReturnDto>(new CommandDefinition("""
            SELECT r.id AS "Id", r.return_no AS "ReturnNo", r.business_day AS "Day", sum(x.pieces) FILTER (WHERE x.kind <> 'MISSING')::int AS "Pieces",
                   sum(x.pieces) FILTER (WHERE x.kind = 'MISSING')::int AS "MissingPieces", sum(x.goods_amount + x.gst_amount) AS "Amount", c.return_no AS "TakenBackWith"
            FROM purchase.goods_return_line x JOIN purchase.goods_return r ON r.id = x.return_id LEFT JOIN purchase.goods_return c ON c.corrects_id = r.id
            WHERE x.bill_id = @id GROUP BY r.id, c.return_no ORDER BY r.id
            """, p, cancellationToken: ct))).AsList();
        return new PurchaseDetail(bill, lines, tags, returns);
    }

    public async Task<PurchaseList> ListAsync(PurchaseListRequest r, CancellationToken ct)
    {
        var show = FieldErrors.Clean(r.Show)?.ToUpperInvariant() ?? "OPEN";
        var today = clock.TodayIst();
        var to = r.To ?? today;
        var from = r.From ?? to.AddDays(-DefaultDays);
        var errors = new FieldErrors();
        if (show is not ("OPEN" or "ALL")) errors.Add(MessageCodes.ValidationError, "show");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
        errors.ThrowIfAny();

        await using var conn = await db.OpenAsync(ct);
        // Open, oldest first: what has waited longest is what somebody should look at.
        var where = show == "OPEN"
            ? "AND x.bill_id IS NULL AND s.pieces > s.tagged + s.closed + s.returned ORDER BY b.business_day, b.id"
            : "AND b.business_day BETWEEN @from AND @to ORDER BY b.business_day DESC, b.id DESC";
        var bills = (await conn.QueryAsync<PurchaseBillDto>(new CommandDefinition($"{BillSelect} {where}", new { Branch = context.BranchId, from, to }, cancellationToken: ct))).AsList();
        return new PurchaseList(today, bills);
    }

    public async Task<PurchaseLineForTag> LineAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var line = await conn.QuerySingleOrDefaultAsync<PurchaseLineForTag>(new CommandDefinition("""
            SELECT l.id AS "LineId", l.line_no::int AS "LineNo", b.id AS "BillId", b.bill_no AS "BillNo", b.supplier_id AS "SupplierId", b.supplier_name AS "SupplierName",
                   l.category_id AS "CategoryId", c.name AS "CategoryName", l.purity_id AS "PurityId", m.code AS "PurityCode", l.metal_type AS "MetalType",
                   l.touch_percent AS "TouchPercent", c.default_making_type AS "DefaultMakingType", c.default_making_value AS "DefaultMakingValue", l.pieces AS "Pieces",
                   CASE WHEN g.gone THEN 0 ELSE l.pieces - s.pieces END AS "PiecesLeft", CASE WHEN g.gone THEN 0 ELSE l.net_wt - s.net END AS "NetWtLeft"
            FROM purchase.bill_line l
            JOIN purchase.bill b ON b.id = l.bill_id
            JOIN inventory.item_category c ON c.id = l.category_id
            JOIN core.metal_purities m ON m.id = l.purity_id
            CROSS JOIN LATERAL purchase.line_used(l.id) s
            CROSS JOIN LATERAL (SELECT EXISTS (SELECT 1 FROM purchase.bill_cancel x WHERE x.bill_id = b.id)
                                    OR EXISTS (SELECT 1 FROM purchase.line_close x WHERE x.line_id = l.id) AS gone) g
            WHERE l.id = @id AND b.branch_id = @Branch
            """, new { id, Branch = context.BranchId }, cancellationToken: ct));
        if (line is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return line;
    }

    /// <summary>One supplier's account across all branches of the shop, as a customer's (D24): the supplier has one shop to deal with.</summary>
    public async Task<SupplierAccount> AccountAsync(long supplierId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        // One snapshot: a payment saved between two of these queries is in all of them or in none.
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var party = await conn.QuerySingleOrDefaultAsync<(string Name, string Code, string? Phone, bool Active)?>(new CommandDefinition("""
            SELECT p.name, p.party_code, p.phone, p.is_active AND p.is_supplier FROM core.parties p
            WHERE p.id = @supplierId AND (p.branch_id IS NULL OR p.branch_id = @Branch)
              AND (p.is_supplier OR EXISTS (SELECT 1 FROM purchase.account_entry e WHERE e.supplier_id = p.id))
            """, new { supplierId, Branch = context.BranchId }, tx, cancellationToken: ct));
        if (party is null) { AppErrors.NotFound(MessageCodes.NotFound, new { Id = supplierId }); return default!; }
        var account = await SupplierAccounts.ReadOneAsync(supplierId, conn, tx, ct);
        var asCustomer = await AccountRepository.BalanceAsync(supplierId, conn, tx, ct);
        var today = clock.TodayIst();
        var cash = await SupplierAccounts.CashOfDayAsync(supplierId, today, conn, tx, ct);
        await tx.CommitAsync(ct);

        var takenBack = account.TakenBack;
        var balance = 0m;
        var lines = account.Rows.Select(r =>
        {
            balance += r.Amount;
            var ours = r.BranchId == context.BranchId;
            return new SupplierAccountLine
            {
                Id = r.Id, Day = r.BusinessDay, Kind = r.Kind, DocNo = r.DocNo, BillId = ours ? r.BillId : null, PaymentId = ours ? r.PaymentId : null,
                ReturnId = ours ? r.ReturnId : null, MoneyBackId = ours ? r.MoneyBackId : null,
                BranchName = r.BranchName, SupplierBillNo = r.SupplierBillNo, PayBy = r.PayBy, Mode = r.Mode, Reference = r.Reference,
                ChequeDate = r.ChequeDate, StoodOn = r.StoodOn, Note = r.Note, TakesBack = r.CorrectsId is not null, TakenBack = takenBack.Contains(r.Id),
                Amount = r.Amount, Balance = balance,
            };
        }).ToList();
        var (name, code, phone, active) = party.Value;
        return new SupplierAccount(supplierId, name, code, phone, active, today, balance, asCustomer, cash, SupplierCashRule.DayLimit,
            account.Opening is not null, account.OpenDebts(context.BranchId), lines);
    }

    // ---- taken back ------------------------------------------------------------------------------------------------------

    public async Task<PurchaseDetail> CancelAsync(long id, PurchaseReasonRequest r, CancellationToken ct)
    {
        try
        {
            return await WithReasonAsync(id, r, MessageCodes.PurchaseCancelled,
                "SELECT b.id FROM purchase.bill b WHERE b.id = @id AND b.branch_id = @Branch",
                "INSERT INTO purchase.bill_cancel (bill_id, business_day, reason) VALUES (@id, @day, @reason)",
                "SELECT reason FROM purchase.bill_cancel WHERE bill_id = @id", ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorMap.PurchaseHasTags)
        {
            // One code for both, because the previous version knows no other (135). Tagged pieces are named first: they never untag.
            await using var conn = await db.OpenAsync(ct);
            var tagged = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM inventory.tag t JOIN purchase.bill_line l ON l.id = t.purchase_line_id WHERE l.bill_id = @id)", new { id }, cancellationToken: ct));
            if (!tagged) AppErrors.Conflict(MessageCodes.PurchaseHasReturns, inner: ex);
            throw;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorMap.PurchaseBillInvalid)
        {
            // The one reason guard_cancel gives with this code (migration 134).
            throw new AppException(MessageCodes.SupplierInactive, StatusCodes.Status409Conflict, innerException: ex);
        }
    }

    public Task<PurchaseDetail> CloseLineAsync(long id, PurchaseReasonRequest r, CancellationToken ct) => WithReasonAsync(id, r, MessageCodes.PurchaseLineClosed,
        "SELECT b.id FROM purchase.bill_line l JOIN purchase.bill b ON b.id = l.bill_id WHERE l.id = @id AND b.branch_id = @Branch",
        "INSERT INTO purchase.line_close (line_id, business_day, reason) VALUES (@id, @day, @reason)",
        "SELECT reason FROM purchase.line_close WHERE line_id = @id", ct);

    /// <summary>One row with a reason, once. The same words again: it is done already. Other words: somebody was first.</summary>
    private async Task<PurchaseDetail> WithReasonAsync(long id, PurchaseReasonRequest r, string done, string billSql, string insertSql, string storedSql, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var reason = FieldErrors.Clean(r.Reason);
        errors.Required("reason", reason);
        errors.MaxLength("reason", reason, 200);
        errors.ThrowIfAny();
        var day = clock.TodayIst();
        long? billId;
        await using (var conn = await db.OpenAsync(ct))
            billId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(billSql, new { id, Branch = context.BranchId }, cancellationToken: ct));
        if (billId is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        try
        {
            await transactions.ExecuteAsync((scope, token) => scope.Connection.ExecuteAsync(
                new CommandDefinition(insertSql, new { id, day, reason }, scope.Transaction, cancellationToken: token)), ct);
        }
        catch (PostgresException)
        {
            await using var conn = await db.OpenAsync(ct);
            if (await conn.ExecuteScalarAsync<string?>(new CommandDefinition(storedSql, new { id }, cancellationToken: ct)) is not { } stored) throw;
            if (stored != reason) AppErrors.Conflict(done);
        }
        return await GetAsync(billId.Value, ct);
    }
}
