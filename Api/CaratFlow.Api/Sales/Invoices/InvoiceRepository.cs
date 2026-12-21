using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Sales.Billing;
using Dapper;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// sales.invoice and its lines, old gold and payments. Drafts only: posting has its own order (D18).
/// <para>
/// DO NOT extend <see cref="DocumentRepository{TEntity}"/> or implement <see cref="IVoidableDocument"/> before the void
/// migration. A [Scoped] one is registered automatically and switches on <c>POST api/documents/sales.invoice/{id}/void</c>:
/// the bill would become VOID while its tags stay SOLD forever.
/// </para>
/// </summary>
[Scoped]
public sealed class InvoiceRepository(IClientDb db) : BaseRepository<Invoice, long>(db)
{
    private static readonly string[] Editable =
    [
        "invoice_date", "party_id", "cust_name", "cust_phone", "cust_address", "cust_state_code", "cust_gstin", "is_inter_state",
        "tax_rule_version", "taxable_total", "cgst_total", "sgst_total", "igst_total", "invoice_total", "old_gold_total",
        "round_off", "net_payable", "paid_total",
    ];

    protected override string TableName => "sales.invoice";
    protected override string KeyColumn => "id";

    /// <summary>No status (the column default is DRAFT), number or financial year: only posting sets those.</summary>
    protected override IReadOnlyList<string> InsertColumns { get; } = ["branch_id", .. Editable];

    /// <summary>No branch_id: a bill never moves to another branch.</summary>
    protected override IReadOnlyList<string> UpdateColumns { get; } = Editable;

    protected override long GetKey(Invoice entity) => entity.Id;

    protected override object MapToParameters(Invoice i) => new
    {
        id = i.Id,
        branch_id = i.BranchId,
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
    };

    // ---- draft writes (inside the caller's transaction) ------------------------------------------------------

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
    public static async Task ReplaceChildrenAsync(
        long invoiceId, BillResult bill, IReadOnlyList<BillPayment> payments, ClientWriteScope scope, CancellationToken ct)
    {
        await RunAsync("""
            DELETE FROM sales.invoice_line WHERE invoice_id = @InvoiceId;
            DELETE FROM sales.invoice_old_gold WHERE invoice_id = @InvoiceId;
            DELETE FROM sales.invoice_payment WHERE invoice_id = @InvoiceId;
            """, null);

        foreach (var line in bill.Lines)
        {
            await RunAsync("""
                INSERT INTO sales.invoice_line (invoice_id, line_no, tag_id, tag_row_version, purity_id, touch_percent, hsn_code,
                    gross_wt, stone_wt, net_wt, fine_wt, daily_rate_id, rate_per_gram, metal_value,
                    making_type, making_value, making_amount, stone_amount, discount_amount, taxable_value,
                    tax_rule_id, cgst_percent, sgst_percent, igst_percent, cgst_amount, sgst_amount, igst_amount, line_total)
                VALUES (@InvoiceId, @LineNo, @TagId, @TagRowVersion, @PurityId, @TouchPercent, @HsnCode,
                    @GrossWt, @StoneWt, @NetWt, @FineWt, @DailyRateId, @RatePerGram, @MetalValue,
                    @MakingType, @MakingValue, @MakingAmount, @StoneAmount, @DiscountAmount, @TaxableValue,
                    @TaxRuleId, @CgstPercent, @SgstPercent, @IgstPercent, @CgstAmount, @SgstAmount, @IgstAmount, @LineTotal)
                """, line);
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

    // ---- reads: always one branch (D2) -----------------------------------------------------------------------

    /// <summary>The bill as stored, whatever its status, or null when this branch has none with that id.</summary>
    public async Task<InvoiceDto?> GetStoredAsync(long id, long branchId, DateOnly today, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        // REPEATABLE READ: all four queries see one snapshot, so a save committed in between can't mix two versions.
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var h = await conn.QuerySingleOrDefaultAsync<Invoice>(new CommandDefinition(
            "SELECT * FROM sales.invoice WHERE id = @Id AND branch_id = @Branch",
            new { Id = id, Branch = branchId }, tx, cancellationToken: ct));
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
                   t.tag_no AS "TagNo", m.code AS "PurityCode", r.effective_from AS "RateFrom"
            FROM sales.invoice_line l
            JOIN inventory.tag t ON t.id = l.tag_id
            JOIN core.metal_purities m ON m.id = l.purity_id
            JOIN core.daily_rates r ON r.id = l.daily_rate_id
            WHERE l.invoice_id = @Id ORDER BY l.line_no
            """, new { Id = id }, tx, cancellationToken: ct),
            (line, extra) => new InvoiceLineDto(line)
            {
                TagNo = extra.TagNo, PurityCode = extra.PurityCode, RateNotToday = extra.RateFrom.ToIstDate() != today,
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

        var totals = new BillTotals(h.IsInterState, h.TaxRuleVersion, h.TaxableTotal, h.CgstTotal, h.SgstTotal, h.IgstTotal,
            h.InvoiceTotal, h.OldGoldTotal, h.RoundOff, h.NetPayable, h.PaidTotal);
        return new InvoiceDto(h.Id, h.RowVersion, h.Status, h.InvoiceNo, h.InvoiceDate, h.PartyId, h.CustName, h.CustPhone,
            h.CustAddress, h.CustStateCode, h.CustGstin, totals, lines, oldGold, payments,
            RateNotToday: lines.Any(l => l.RateNotToday) || oldGold.Any(o => o.RateNotToday));
    }

    private sealed class LineExtra
    {
        public string TagNo { get; set; } = "";
        public string PurityCode { get; set; } = "";
        public DateTimeOffset RateFrom { get; set; }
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

    public async Task<BranchState> BranchStateAsync(long branchId, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleAsync<BranchState>(new CommandDefinition(
            """SELECT name AS "Name", state_code AS "StateCode" FROM core.branches WHERE id = @Id""",
            new { Id = branchId }, cancellationToken: ct));
    }

    /// <summary>The ACTIVE tax rule with this code, or null.</summary>
    public async Task<BillTaxRule?> TaxRuleAsync(string code, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<BillTaxRule>(new CommandDefinition("""
            SELECT id AS "Id", hsn_sac_code AS "HsnCode", cgst_percent AS "CgstPercent", sgst_percent AS "SgstPercent", igst_percent AS "IgstPercent"
            FROM core.tax_rules WHERE code = @Code AND is_active
            """, new { Code = code }, cancellationToken: ct));
    }

    /// <summary>Active fine-reference purities of these metals. Nothing in the database stops a metal having two.</summary>
    public async Task<IReadOnlyList<FinePurity>> FinePuritiesAsync(IReadOnlyCollection<string> metals, CancellationToken ct)
    {
        if (metals.Count == 0) return [];

        await using var conn = await Db.OpenAsync(ct);
        return (await conn.QueryAsync<FinePurity>(new CommandDefinition("""
            SELECT id AS "Id", code AS "Code", metal_type AS "MetalType"
            FROM core.metal_purities WHERE is_fine_reference AND is_active AND metal_type = ANY(@Metals)
            """, new { Metals = metals.ToArray() }, cancellationToken: ct))).AsList();
    }
}
