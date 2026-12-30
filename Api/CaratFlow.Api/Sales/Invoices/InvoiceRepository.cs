using System.Data;
using System.Globalization;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Sales.Billing;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// sales.invoice and its lines, old gold and payments. <see cref="InvoicePostService"/> decides the order of a post (D18).
/// <para>
/// DO NOT extend <see cref="DocumentRepository{TEntity}"/> or implement <see cref="IVoidableDocument"/>. A [Scoped] one is
/// registered automatically and switches on <c>POST api/documents/sales.invoice/{id}/void</c>, which knows nothing of
/// refunds or tags. A sales bill is voided only by <see cref="InvoiceVoidService"/> (migration 116).
/// </para>
/// </summary>
[Scoped]
public sealed class InvoiceRepository(IClientDb db) : BaseRepository<Invoice, long>(db)
{
    private static readonly string[] Editable =
    [
        "invoice_date", "party_id", "cust_name", "cust_phone", "cust_address", "cust_state_code", "cust_gstin", "is_inter_state",
        "tax_rule_version", "taxable_total", "cgst_total", "sgst_total", "igst_total", "invoice_total", "old_gold_total",
        "round_off", "net_payable", "paid_total", "rest_on_udhaar",
    ];

    protected override string TableName => "sales.invoice";
    protected override string KeyColumn => "id";

    /// <summary>No status (the column default is DRAFT), number or financial year: only posting sets those.</summary>
    protected override IReadOnlyList<string> InsertColumns { get; } = ["branch_id", "save_key", "estimate_id", .. Editable];

    /// <summary>
    /// No branch_id: a bill never moves to another branch. No save_key or estimate_id: a bill keeps the ones it was
    /// inserted with.
    /// </summary>
    protected override IReadOnlyList<string> UpdateColumns { get; } = Editable;

    protected override long GetKey(Invoice entity) => entity.Id;

    protected override object MapToParameters(Invoice i) => new
    {
        id = i.Id,
        branch_id = i.BranchId,
        save_key = i.SaveKey,
        estimate_id = i.EstimateId,
        invoice_date = i.InvoiceDate,
        party_id = i.PartyId,
        cust_name = i.CustName,
        cust_phone = i.CustPhone,
        cust_address = i.CustAddress,
        cust_state_code = i.CustStateCode,
        cust_gstin = i.CustGstin,
        is_inter_state = i.IsInterState,
        tax_rule_version = i.TaxRuleVersion,
        taxable_total = i.TaxableTotal,
        cgst_total = i.CgstTotal,
        sgst_total = i.SgstTotal,
        igst_total = i.IgstTotal,
        invoice_total = i.InvoiceTotal,
        old_gold_total = i.OldGoldTotal,
        round_off = i.RoundOff,
        net_payable = i.NetPayable,
        paid_total = i.PaidTotal,
        rest_on_udhaar = i.RestOnUdhaar,
    };

    // ---- draft writes (inside the caller's transaction) ------------------------------------------------------

    /// <summary>The number of this branch's estimate (D19), or null when the branch has none with this id. An estimate never changes, so no lock.</summary>
    public static Task<string?> EstimateNoAsync(long estimateId, long branchId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT estimate_no FROM sales.estimate WHERE id = @Id AND branch_id = @Branch",
            new { Id = estimateId, Branch = branchId }, scope.Transaction, cancellationToken: ct));

    /// <summary>The estimate this bill was inserted with, if any.</summary>
    public static Task<long?> EstimateOfAsync(long id, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT estimate_id FROM sales.invoice WHERE id = @Id", new { Id = id }, scope.Transaction, cancellationToken: ct));

    /// <summary>Whether the bill is this branch's (D2). Its branch never changes, so no lock is needed.</summary>
    public static Task<bool> ExistsAsync(long id, long branchId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM sales.invoice WHERE id = @Id AND branch_id = @Branch)",
            new { Id = id, Branch = branchId }, scope.Transaction, cancellationToken: ct));

    /// <summary>
    /// Replaces everything under a draft header. Call it after the header was written: that row lock keeps a second
    /// save of the same draft waiting. Deleting first avoids clashes on (invoice_id, line_no) and (invoice_id, tag_id)
    /// when lines were removed or re-ordered.
    /// </summary>
    /// <param name="names">Posting only, one per line in order: the names a posted line keeps. A draft passes null and stores none.</param>
    public static async Task ReplaceChildrenAsync(
        long invoiceId, BillResult bill, IReadOnlyList<BillPayment> payments, ClientWriteScope scope, CancellationToken ct,
        IReadOnlyList<LineNames>? names = null)
    {
        await RunAsync("""
            DELETE FROM sales.invoice_line WHERE invoice_id = @InvoiceId;
            DELETE FROM sales.invoice_old_gold WHERE invoice_id = @InvoiceId;
            DELETE FROM sales.invoice_payment WHERE invoice_id = @InvoiceId;
            """, null);

        for (var i = 0; i < bill.Lines.Count; i++)
        {
            var parameters = new DynamicParameters(bill.Lines[i]);
            parameters.Add("ItemName", names?[i].ItemName);
            parameters.Add("PurityName", names?[i].PurityName);
            parameters.Add("Huids", names?[i].Huids);
            await RunAsync("""
                INSERT INTO sales.invoice_line (invoice_id, line_no, tag_id, tag_row_version, purity_id, touch_percent, hsn_code,
                    gross_wt, stone_wt, net_wt, fine_wt, daily_rate_id, rate_per_gram, metal_value,
                    making_type, making_value, making_amount, stone_amount, discount_amount, taxable_value,
                    tax_rule_id, cgst_percent, sgst_percent, igst_percent, cgst_amount, sgst_amount, igst_amount, line_total,
                    item_name, purity_name, huids)
                VALUES (@InvoiceId, @LineNo, @TagId, @TagRowVersion, @PurityId, @TouchPercent, @HsnCode,
                    @GrossWt, @StoneWt, @NetWt, @FineWt, @DailyRateId, @RatePerGram, @MetalValue,
                    @MakingType, @MakingValue, @MakingAmount, @StoneAmount, @DiscountAmount, @TaxableValue,
                    @TaxRuleId, @CgstPercent, @SgstPercent, @IgstPercent, @CgstAmount, @SgstAmount, @IgstAmount, @LineTotal,
                    @ItemName, @PurityName, @Huids)
                """, parameters);
        }
        foreach (var old in bill.OldGold)
        {
            await RunAsync("""
                INSERT INTO sales.invoice_old_gold (invoice_id, line_no, description, metal_type, gross_wt, less_wt, net_wt,
                    touch_percent, fine_wt, daily_rate_id, rate_per_gram, amount)
                VALUES (@InvoiceId, @LineNo, @Description, @MetalType, @GrossWt, @LessWt, @NetWt,
                    @TouchPercent, @FineWt, @DailyRateId, @RatePerGram, @Amount)
                """, old);
        }
        for (var i = 0; i < payments.Count; i++)
        {
            await RunAsync("""
                INSERT INTO sales.invoice_payment (invoice_id, line_no, mode, amount, reference)
                VALUES (@InvoiceId, @LineNo, @Mode, @Amount, @Reference)
                """, new { LineNo = (short)(i + 1), payments[i].Mode, payments[i].Amount, payments[i].Reference });
        }

        // DynamicParameters(row) exposes the row's properties as parameters; the invoice id is added to them.
        Task RunAsync(string sql, object? row)
        {
            var parameters = new DynamicParameters(row);
            parameters.Add("InvoiceId", invoiceId);
            return scope.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, scope.Transaction, cancellationToken: ct));
        }
    }

    /// <summary>
    /// The bill a save key was inserted with, of ANY branch (the caller refuses another branch's), or null. Its own
    /// connection: after the unique violation the save's transaction is aborted and can't be used for this.
    /// </summary>
    public async Task<SavedKey?> FindBySaveKeyAsync(Guid saveKey, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<SavedKey>(new CommandDefinition(
            """SELECT id AS "Id", branch_id AS "BranchId" FROM sales.invoice WHERE save_key = @Key""",
            new { Key = saveKey }, cancellationToken: ct));
    }

    public sealed record SavedKey(long Id, long BranchId);

    // ---- posting (inside the post's transaction) ---------------------------------------------------------------

    /// <summary>Locks the bill's row and reads it as it is NOW: FOR UPDATE waits for another post, then re-reads.</summary>
    public static Task<StoredState?> LockAsync(long id, long branchId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.QuerySingleOrDefaultAsync<StoredState>(new CommandDefinition("""
            SELECT status AS "Status", row_version AS "RowVersion" FROM sales.invoice
            WHERE id = @Id AND branch_id = @Branch FOR UPDATE
            """, new { Id = id, Branch = branchId }, scope.Transaction, cancellationToken: ct));

    public sealed record StoredState(string Status, int RowVersion);

    /// <summary>First key of the cash advisory locks. The two-integer form never meets the migrator's one-bigint lock.</summary>
    private const int CashPartyLock = 186_1, CashPhoneLock = 186_2;

    /// <summary>
    /// Makes posts that take cash from the same person wait for each other, whichever counter or branch they are at. An
    /// advisory lock (a lock on a number, not a row) because the thing to lock is a sum over bills that may not exist yet.
    /// Released at commit or rollback. Party always before phone: a fixed order. Two people whose hashes collide only
    /// wait a moment for each other.
    /// </summary>
    public static async Task LockCashAsync(long? partyId, string? phone, ClientWriteScope scope, CancellationToken ct)
    {
        if (partyId is { } party) await LockAsync(CashPartyLock, party.ToString(CultureInfo.InvariantCulture));
        if (phone is not null) await LockAsync(CashPhoneLock, PhoneNumbers.Canonical(phone));

        Task LockAsync(int kind, string key) => scope.Connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(@kind, hashtext(@key))", new { kind, key }, scope.Transaction, cancellationToken: ct));
    }

    /// <summary>
    /// Cash taken on <paramref name="day"/> from this party OR this phone (in any spelling): THE one place section 186's
    /// daily count is made.
    /// <para>
    /// ALL BRANCHES, a deliberate exception to branch isolation (D2): section 186 limits what the shop takes from one
    /// person in a day, and a branch is not another shop. Only the sum leaves this query, never the other branch's bills.
    /// </para>
    /// <para>
    /// ASSUMPTION, CA question 12 (D18 "Void"): a voided bill's cash still counts as received, minus the cash handed back
    /// on the same day. Else a wrong bill could not be made again for the same customer. Per bill, at most the cash PAID
    /// on that bill is subtracted (a UPI bill refunded in cash took no cash in), and only refunds of bills dated
    /// <paramref name="day"/>, made on that day: refunding yesterday's bill must not make room for more cash today.
    /// </para>
    /// <para>
    /// Receipts (D24) count with the bills. A corrected one never happened, so it comes off the day it was DATED, whenever it
    /// was corrected. Credit paid back takes nothing off: the cash did come in.
    /// </para>
    /// <para>
    /// Cash a SUPPLIER gives back (D27 step 3) counts too, by the same rule: a person who is a customer and a supplier is one person, and
    /// what they hand over as either is one sum. Cash the shop PAYS them is another rule (<c>SupplierCashRule</c>) and never takes anything off.
    /// </para>
    /// </summary>
    public static Task<decimal> CashTakenAsync(long? partyId, string? phone, DateOnly day, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT COALESCE(sum(b.paid - LEAST(b.refunded, b.paid)), 0)
                   + (SELECT COALESCE(sum(c.amount), 0) FROM ledger.receipt c
                      WHERE c.receipt_date = @Day AND c.mode = 'CASH' AND c.direction = 'IN' AND c.corrects_id IS NULL
                        AND (c.party_id = @PartyId OR c.party_phone = ANY(@Phones))
                        AND NOT EXISTS (SELECT 1 FROM ledger.receipt x WHERE x.corrects_id = c.id))
                   + (SELECT COALESCE(sum(m.amount), 0) FROM purchase.money_back m
                      WHERE m.business_day = @Day AND m.mode = 'CASH' AND m.corrects_id IS NULL
                        AND (m.supplier_id = @PartyId OR m.supplier_phone = ANY(@Phones))
                        AND NOT EXISTS (SELECT 1 FROM purchase.money_back x WHERE x.corrects_id = m.id))
            FROM (
                SELECT (SELECT COALESCE(sum(p.amount), 0) FROM sales.invoice_payment p
                        WHERE p.invoice_id = i.id AND p.mode = 'CASH') AS paid,
                       (SELECT COALESCE(sum(r.amount), 0) FROM sales.invoice_refund r
                        WHERE r.invoice_id = i.id AND r.mode = 'CASH' AND r.refunded_on = @Day) AS refunded
                FROM sales.invoice i
                WHERE i.status IN ('POSTED', 'VOID') AND i.invoice_date = @Day
                  AND (i.party_id = @PartyId OR i.cust_phone = ANY(@Phones))
            ) b
            """, new { Day = day, PartyId = partyId, Phones = phone is null ? [] : PhoneNumbers.Spellings(phone) },
            scope.Transaction, cancellationToken: ct));

    /// <summary>
    /// The branch's next number in this financial year, or null when 999999 is used up. The row stays locked until the
    /// commit, so numbers are consecutive, and a rollback gives the number back (no gap).
    /// </summary>
    public static Task<int?> NextNumberAsync(long branchId, short fiscalYear, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO sales.invoice_number_series AS s (branch_id, fiscal_year, last_no) VALUES (@Branch, @Year, 1)
            ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 WHERE s.last_no < 999999
            RETURNING last_no
            """, new { Branch = branchId, Year = fiscalYear }, scope.Transaction, cancellationToken: ct));

    /// <summary>
    /// Copies the seller onto the header (D18 "Seller snapshot") while it is still DRAFT: the D6 guard refuses it later.
    /// <paramref name="branch"/> is the row read under the post's FOR SHARE lock.
    /// </summary>
    public static Task WriteSellerAsync(long id, BillingBranch branch, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteAsync(new CommandDefinition("""
            UPDATE sales.invoice SET seller_name = @Name, seller_legal_name = @LegalName, seller_address = @Address,
                   seller_phone = @Phone, seller_state_code = @StateCode, seller_gstin = @Gstin, seller_bis_no = @BisNo
            WHERE id = @Id AND status = 'DRAFT'
            """, new
        {
            Id = id, branch.Name, branch.LegalName, Address = ShopDetails.PrintedAddress(branch), branch.Phone, branch.StateCode,
            branch.Gstin, BisNo = branch.BisLicenseNo,
        }, scope.Transaction, cancellationToken: ct));

    /// <summary>The LAST statement of a post: afterwards the D6 guard refuses every change. Also records who posted it, and when.</summary>
    public static Task SetPostedAsync(
        long id, string invoiceNo, short fiscalYear, DateTimeOffset postedAt, string postedBy, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteAsync(new CommandDefinition("""
            UPDATE sales.invoice SET status = 'POSTED', invoice_no = @No, fiscal_year = @Year, posted_at = @At, posted_by = @By
            WHERE id = @Id
            """, new { Id = id, No = invoiceNo, Year = fiscalYear, At = postedAt, By = postedBy }, scope.Transaction, cancellationToken: ct));

    // ---- reads: always one branch (D2) -----------------------------------------------------------------------

    /// <summary>The bill as stored, whatever its status, or null when this branch has none with that id.</summary>
    public async Task<InvoiceDto?> GetStoredAsync(long id, long branchId, DateOnly today, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        // REPEATABLE READ: all four queries see one snapshot, so a save committed in between can't mix two versions.
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        return await ReadStoredAsync(id, branchId, today, conn, tx, ct);
    }

    /// <summary>As <see cref="GetStoredAsync"/>, in the caller's transaction. Posting calls it holding the header's lock, so nothing moves between the queries.</summary>
    public static async Task<InvoiceDto?> ReadStoredAsync(
        long id, long branchId, DateOnly today, NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var h = await conn.QuerySingleOrDefaultAsync<Invoice>(new CommandDefinition("""
            SELECT i.*, (SELECT e.estimate_no FROM sales.estimate e WHERE e.id = i.estimate_id) AS estimate_no
            FROM sales.invoice i WHERE i.id = @Id AND i.branch_id = @Branch
            """, new { Id = id, Branch = branchId }, tx, cancellationToken: ct));
        if (h is null) return null;

        // Two objects per row: Dapper starts the second one at the "splitOn" column.
        var lines = (await conn.QueryAsync<BillLine, LineExtra, InvoiceLineDto>(new CommandDefinition("""
            SELECT l.line_no AS "LineNo", l.tag_id AS "TagId", l.tag_row_version AS "TagRowVersion", l.purity_id AS "PurityId",
                   l.touch_percent AS "TouchPercent", l.hsn_code AS "HsnCode", l.gross_wt AS "GrossWt", l.stone_wt AS "StoneWt",
                   l.net_wt AS "NetWt", l.fine_wt AS "FineWt", l.daily_rate_id AS "DailyRateId", l.rate_per_gram AS "RatePerGram",
                   l.metal_value AS "MetalValue", l.making_type AS "MakingType", l.making_value AS "MakingValue",
                   l.making_amount AS "MakingAmount", l.stone_amount AS "StoneAmount", l.discount_amount AS "DiscountAmount",
                   l.taxable_value AS "TaxableValue", l.tax_rule_id AS "TaxRuleId", l.cgst_percent AS "CgstPercent",
                   l.sgst_percent AS "SgstPercent", l.igst_percent AS "IgstPercent", l.cgst_amount AS "CgstAmount",
                   l.sgst_amount AS "SgstAmount", l.igst_amount AS "IgstAmount", l.line_total AS "LineTotal",
                   t.tag_no AS "TagNo", m.code AS "PurityCode", r.effective_from AS "RateFrom",
                   -- A posted (or void) bill shows only what it stored: never today's category or purity name.
                   CASE WHEN @Draft THEN c.name ELSE l.item_name END AS "ItemName",
                   CASE WHEN @Draft THEN m.name ELSE l.purity_name END AS "PurityName",
                   CASE WHEN @Draft
                        THEN (SELECT string_agg(hu.huid, ', ' ORDER BY hu.id) FROM inventory.tag_huid hu WHERE hu.tag_id = l.tag_id)
                        ELSE l.huids END AS "Huids"
            FROM sales.invoice_line l
            JOIN inventory.tag t ON t.id = l.tag_id
            JOIN inventory.item_category c ON c.id = t.category_id
            JOIN core.metal_purities m ON m.id = l.purity_id
            JOIN core.daily_rates r ON r.id = l.daily_rate_id
            WHERE l.invoice_id = @Id ORDER BY l.line_no
            """, new { Id = id, Draft = h.Status == DocumentStatus.Draft }, tx, cancellationToken: ct),
            (line, extra) => new InvoiceLineDto(line)
            {
                TagNo = extra.TagNo, PurityCode = extra.PurityCode, RateNotToday = extra.RateFrom.ToIstDate() != today,
                ItemName = extra.ItemName, PurityName = extra.PurityName, Huids = extra.Huids,
            }, splitOn: "TagNo")).AsList();

        var oldGold = (await conn.QueryAsync<OldGoldLine, OldGoldExtra?, InvoiceOldGoldDto>(new CommandDefinition("""
            SELECT o.line_no AS "LineNo", o.description AS "Description", o.metal_type AS "MetalType", o.gross_wt AS "GrossWt",
                   o.less_wt AS "LessWt", o.net_wt AS "NetWt", o.touch_percent AS "TouchPercent", o.fine_wt AS "FineWt",
                   o.daily_rate_id AS "DailyRateId", o.rate_per_gram AS "RatePerGram", o.amount AS "Amount",
                   r.effective_from AS "RateFrom"
            FROM sales.invoice_old_gold o
            LEFT JOIN core.daily_rates r ON r.id = o.daily_rate_id
            WHERE o.invoice_id = @Id ORDER BY o.line_no
            """, new { Id = id }, tx, cancellationToken: ct),
            // No rate row (extra is null): nothing says the rate is today's.
            (line, extra) => new InvoiceOldGoldDto(line) { RateNotToday = extra?.RateFrom.ToIstDate() != today },
            splitOn: "RateFrom")).AsList();

        var payments = (await conn.QueryAsync<BillPayment>(new CommandDefinition("""
            SELECT mode AS "Mode", amount AS "Amount", reference AS "Reference"
            FROM sales.invoice_payment WHERE invoice_id = @Id ORDER BY line_no
            """, new { Id = id }, tx, cancellationToken: ct))).AsList();

        InvoiceVoid? voided = null;
        if (h.Status == DocumentStatus.Void)
        {
            var refunds = (await conn.QueryAsync<InvoiceRefundDto>(new CommandDefinition("""
                SELECT mode AS "Mode", amount AS "Amount", reference AS "Reference", refunded_on AS "RefundedOn"
                FROM sales.invoice_refund WHERE invoice_id = @Id ORDER BY line_no
                """, new { Id = id }, tx, cancellationToken: ct))).AsList();
            // The guard (103 / 116) always sets all three on a void.
            voided = new InvoiceVoid(h.VoidReason!, h.VoidedAt!.Value, h.VoidedBy!, h.VoidOldGoldReturned, refunds);
        }

        var totals = new BillTotals(h.IsInterState, h.TaxRuleVersion, h.TaxableTotal, h.CgstTotal, h.SgstTotal, h.IgstTotal,
            h.InvoiceTotal, h.OldGoldTotal, h.RoundOff, h.NetPayable, h.PaidTotal);
        var posted = h.Status != DocumentStatus.Draft;
        return new InvoiceDto(h.Id, h.RowVersion, h.Status, h.InvoiceNo, h.InvoiceDate, h.PartyId, h.CustName, h.CustPhone,
            h.CustAddress, h.CustStateCode, h.CustGstin, totals, lines, oldGold, payments,
            RateNotToday: lines.Any(l => l.RateNotToday) || oldGold.Any(o => o.RateNotToday))
        {
            // The bill's own snapshot only; a bill posted before migration 113 has none and shows none.
            Seller = posted && h.SellerName is not null
                ? new InvoiceSeller(h.SellerName, h.SellerLegalName, h.SellerAddress, h.SellerPhone, h.SellerStateCode, h.SellerGstin, h.SellerBisNo)
                : null,
            PostedAt = posted ? h.PostedAt : null,
            // Before 113 nothing stored the poster. Nothing but a void writes a posted row, so the last writer of a POSTED row
            // is the poster; a VOID row's last writer is whoever voided it, so it names nobody (never the voider as poster).
            PostedBy = posted ? h.PostedBy ?? (h.Status == DocumentStatus.Posted ? h.UpdatedBy : null) : null,
            Void = voided,
            EstimateId = h.EstimateId,
            EstimateNo = h.EstimateNo,
            RestOnUdhaar = h.RestOnUdhaar,
        };
    }

    private sealed class LineExtra
    {
        public string TagNo { get; set; } = "";
        public string PurityCode { get; set; } = "";
        public DateTimeOffset RateFrom { get; set; }
        public string? ItemName { get; set; }
        public string? PurityName { get; set; }
        public string? Huids { get; set; }
    }

    private sealed class OldGoldExtra
    {
        public DateTimeOffset RateFrom { get; set; }
    }

    private static readonly GridQueryMap DraftMap = new(new Dictionary<string, GridColumn>
    {
        ["invoiceDate"] = new("i.invoice_date", GridColumnType.Date),
        ["custName"] = new("i.cust_name", GridColumnType.Text),
        ["custPhone"] = new("i.cust_phone", GridColumnType.Text),
        ["netPayable"] = new("i.net_payable", GridColumnType.Number),
        ["updatedAt"] = new("i.updated_at", GridColumnType.TimestampAsIstDate),
        ["updatedBy"] = new("i.updated_by", GridColumnType.Text),
    }, defaultOrder: "i.updated_at DESC", tieBreaker: "i.id DESC");

    /// <summary>This branch's held drafts, last saved first.</summary>
    public async Task<PagedResult<DraftListItem>> ListDraftsAsync(GridQueryRequest query, long branchId, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("cf_branch", branchId);
        var grid = GridQuerySql.Build(query, DraftMap, p);

        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<DraftListItem>("""
            i.id AS "Id", i.row_version AS "RowVersion", i.invoice_date AS "InvoiceDate", i.party_id AS "PartyId",
            i.cust_name AS "CustName", i.cust_phone AS "CustPhone",
            (SELECT count(*)::int FROM sales.invoice_line l WHERE l.invoice_id = i.id) AS "Items",
            i.net_payable AS "NetPayable", i.updated_at AS "UpdatedAt", i.updated_by AS "UpdatedBy"
            """, "sales.invoice i", "i.branch_id = @cf_branch AND i.status = 'DRAFT'", grid, ct);
    }

    // ---- what pricing needs from the masters -----------------------------------------------------------------

    /// <summary>
    /// With a scope (posting) the row is locked FOR SHARE until the commit: other posts can share it, but
    /// <c>client set-branch-state</c> and a branch save (FOR UPDATE) wait and then see the posted bill; without it both
    /// could succeed at once. The seller details come from this same row read, so a bill never mixes two versions.
    /// </summary>
    public Task<BillingBranch> BillingBranchAsync(long branchId, ClientWriteScope? scope, CancellationToken ct) =>
        Db.ReadAsync(scope, (conn, tx) => conn.QuerySingleAsync<BillingBranch>(new CommandDefinition(
            """
            SELECT name AS "Name", state_code AS "StateCode", invoice_prefix AS "InvoicePrefix", is_active AS "IsActive",
                   legal_name AS "LegalName", address AS "Address", city AS "City", pincode AS "Pincode", phone AS "Phone",
                   gstin AS "Gstin", bis_license_no AS "BisLicenseNo"
            FROM core.branches WHERE id = @Id
            """ + (tx is null ? "" : " FOR SHARE"),
            new { Id = branchId }, tx, cancellationToken: ct)), ct);

    /// <summary>The ACTIVE tax rule with this code, or null.</summary>
    public Task<BillTaxRule?> TaxRuleAsync(string code, ClientWriteScope? scope, CancellationToken ct) =>
        Db.ReadAsync(scope, (conn, tx) => conn.QuerySingleOrDefaultAsync<BillTaxRule>(new CommandDefinition("""
            SELECT id AS "Id", hsn_sac_code AS "HsnCode", cgst_percent AS "CgstPercent", sgst_percent AS "SgstPercent", igst_percent AS "IgstPercent"
            FROM core.tax_rules WHERE code = @Code AND is_active
            """, new { Code = code }, tx, cancellationToken: ct)), ct);

    /// <summary>Active fine-reference purities of these metals. Nothing in the database stops a metal having two.</summary>
    public async Task<IReadOnlyList<FinePurity>> FinePuritiesAsync(
        IReadOnlyCollection<string> metals, ClientWriteScope? scope, CancellationToken ct)
    {
        if (metals.Count == 0) return [];

        return (await Db.ReadAsync(scope, (conn, tx) => conn.QueryAsync<FinePurity>(new CommandDefinition("""
            SELECT id AS "Id", code AS "Code", metal_type AS "MetalType"
            FROM core.metal_purities WHERE is_fine_reference AND is_active AND metal_type = ANY(@Metals)
            """, new { Metals = metals.ToArray() }, tx, cancellationToken: ct)), ct)).AsList();
    }
}

/// <summary>What a posted line keeps of its tag's names (migration 113).</summary>
public sealed record LineNames(string? ItemName, string? PurityName, string? Huids);
