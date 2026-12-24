using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Sales.Estimates;

/// <summary>
/// sales.estimate and its rows (D19). Only inserts and reads: nothing here extends BaseRepository, because there is no
/// update, delete or row version to handle. Every read is limited to one branch (D2).
/// </summary>
[Scoped]
public sealed class EstimateRepository(IClientDb db)
{
    // ---- writes (inside the save's transaction) ------------------------------------------------------------------

    /// <summary>The branch's next estimate number of this financial year, or null when 999999 is used up. As the bills' (112).</summary>
    public static Task<int?> NextNumberAsync(long branchId, short fiscalYear, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO sales.estimate_number_series AS s (branch_id, fiscal_year, last_no) VALUES (@Branch, @Year, 1)
            ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 WHERE s.last_no < 999999
            RETURNING last_no
            """, new { Branch = branchId, Year = fiscalYear }, scope.Transaction, cancellationToken: ct));

    /// <summary>The stored JSON of the setting as text, or null.</summary>
    public static Task<string?> ValidDaysAsync(ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value::text FROM core.system_settings WHERE key = @Key",
            new { Key = EstimateSettings.ValidDaysKey }, scope.Transaction, cancellationToken: ct));

    /// <param name="priced">From InvoicePricer: its header holds the customer and totals as they are stored on a bill.</param>
    /// <param name="sourceInvoiceId">Kept only when it is a held bill of this branch; a bill deleted meanwhile leaves no link.</param>
    public static async Task<long> InsertAsync(
        PricedBill priced, BillingBranch branch, string estimateNo, DateOnly validUntil, long? sourceInvoiceId, Guid saveKey,
        ClientWriteScope scope, CancellationToken ct)
    {
        var h = priced.Header;
        var id = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO sales.estimate (branch_id, estimate_no, fiscal_year, estimate_date, valid_until,
                seller_name, seller_legal_name, seller_address, seller_phone,
                party_id, cust_name, cust_phone, cust_address, cust_state_code, is_inter_state, tax_rule_version,
                taxable_total, cgst_total, sgst_total, igst_total, invoice_total, old_gold_total, round_off, net_payable,
                source_invoice_id, save_key)
            VALUES (@BranchId, @estimateNo, @Year, @InvoiceDate, @validUntil,
                @SellerName, @LegalName, @SellerAddress, @SellerPhone,
                @PartyId, @CustName, @CustPhone, @CustAddress, @CustStateCode, @IsInterState, @TaxRuleVersion,
                @TaxableTotal, @CgstTotal, @SgstTotal, @IgstTotal, @InvoiceTotal, @OldGoldTotal, @RoundOff, @NetPayable,
                (SELECT i.id FROM sales.invoice i WHERE i.id = @sourceInvoiceId AND i.branch_id = @BranchId AND i.status = 'DRAFT'),
                @saveKey)
            RETURNING id
            """, new
        {
            h.BranchId, estimateNo, Year = h.InvoiceDate.FiscalYear(), h.InvoiceDate, validUntil,
            SellerName = branch.Name, branch.LegalName, SellerAddress = ShopDetails.PrintedAddress(branch), SellerPhone = branch.Phone,
            h.PartyId, h.CustName, h.CustPhone, h.CustAddress, h.CustStateCode, h.IsInterState, h.TaxRuleVersion,
            h.TaxableTotal, h.CgstTotal, h.SgstTotal, h.IgstTotal, h.InvoiceTotal, h.OldGoldTotal, h.RoundOff, h.NetPayable,
            sourceInvoiceId, saveKey,
        }, scope.Transaction, cancellationToken: ct));

        foreach (var line in priced.Bill.Lines) // each with its tag number, names and HUIDs
        {
            await InsertRowAsync("""
                INSERT INTO sales.estimate_line (estimate_id, line_no, tag_id, tag_row_version, tag_no, item_name, purity_id,
                    purity_code, purity_name, huids, touch_percent, hsn_code, gross_wt, stone_wt, net_wt, fine_wt,
                    daily_rate_id, rate_per_gram, metal_value, making_type, making_value, making_amount, stone_amount,
                    discount_amount, taxable_value, tax_rule_id, cgst_percent, sgst_percent, igst_percent,
                    cgst_amount, sgst_amount, igst_amount, line_total)
                VALUES (@EstimateId, @LineNo, @TagId, @TagRowVersion, @TagNo, @ItemName, @PurityId,
                    @PurityCode, @PurityName, @Huids, @TouchPercent, @HsnCode, @GrossWt, @StoneWt, @NetWt, @FineWt,
                    @DailyRateId, @RatePerGram, @MetalValue, @MakingType, @MakingValue, @MakingAmount, @StoneAmount,
                    @DiscountAmount, @TaxableValue, @TaxRuleId, @CgstPercent, @SgstPercent, @IgstPercent,
                    @CgstAmount, @SgstAmount, @IgstAmount, @LineTotal)
                """, line);
        }
        foreach (var old in priced.Bill.OldGold)
        {
            await InsertRowAsync("""
                INSERT INTO sales.estimate_old_gold (estimate_id, line_no, description, metal_type, gross_wt, less_wt, net_wt,
                    touch_percent, fine_wt, daily_rate_id, rate_per_gram, amount)
                VALUES (@EstimateId, @LineNo, @Description, @MetalType, @GrossWt, @LessWt, @NetWt,
                    @TouchPercent, @FineWt, @DailyRateId, @RatePerGram, @Amount)
                """, old);
        }
        return id;

        Task InsertRowAsync(string sql, object row)
        {
            var parameters = new DynamicParameters(row);
            parameters.Add("EstimateId", id);
            return scope.Connection.ExecuteAsync(new CommandDefinition(sql, parameters, scope.Transaction, cancellationToken: ct));
        }
    }

    // ---- reads ---------------------------------------------------------------------------------------------------

    /// <summary>The estimate a save key made, of ANY branch (the caller refuses another branch's), or null.</summary>
    public async Task<(long Id, long BranchId)?> FindBySaveKeyAsync(Guid saveKey, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<(long, long)?>(new CommandDefinition(
            "SELECT id, branch_id FROM sales.estimate WHERE save_key = @Key", new { Key = saveKey }, cancellationToken: ct));
    }

    /// <summary>One estimate with its status now, or null when this branch has none with that id. One snapshot for all of it.</summary>
    public async Task<StoredEstimate?> GetAsync(long id, long branchId, DateOnly today, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var header = await conn.QuerySingleOrDefaultAsync<EstimateHeader>(new CommandDefinition($"""
            SELECT e.*, {EstimateStatus.Sql} AS status, pc.pieces, pc.sold AS pieces_sold,
                   EXISTS (SELECT 1 FROM core.parties p WHERE p.id = e.party_id AND p.pan_hmac IS NOT NULL) AS has_pan
            FROM {EstimateStatus.From}
            WHERE e.id = @Id AND e.branch_id = @Branch
            """, new { Id = id, Branch = branchId, cf_today = today }, tx, cancellationToken: ct));
        if (header is null) return null;

        // Two objects per row: Dapper starts the second one at the "splitOn" column (as InvoiceRepository).
        var lines = (await conn.QueryAsync<BillLine, LineExtra, InvoiceLineDto>(new CommandDefinition("""
            SELECT l.line_no AS "LineNo", l.tag_id AS "TagId", l.tag_row_version AS "TagRowVersion", l.purity_id AS "PurityId",
                   l.touch_percent AS "TouchPercent", l.hsn_code AS "HsnCode", l.gross_wt AS "GrossWt", l.stone_wt AS "StoneWt",
                   l.net_wt AS "NetWt", l.fine_wt AS "FineWt", l.daily_rate_id AS "DailyRateId", l.rate_per_gram AS "RatePerGram",
                   l.metal_value AS "MetalValue", l.making_type AS "MakingType", l.making_value AS "MakingValue",
                   l.making_amount AS "MakingAmount", l.stone_amount AS "StoneAmount", l.discount_amount AS "DiscountAmount",
                   l.taxable_value AS "TaxableValue", l.tax_rule_id AS "TaxRuleId", l.cgst_percent AS "CgstPercent",
                   l.sgst_percent AS "SgstPercent", l.igst_percent AS "IgstPercent", l.cgst_amount AS "CgstAmount",
                   l.sgst_amount AS "SgstAmount", l.igst_amount AS "IgstAmount", l.line_total AS "LineTotal",
                   l.tag_no AS "TagNo", l.purity_code AS "PurityCode", l.item_name AS "ItemName", l.purity_name AS "PurityName",
                   l.huids AS "Huids", r.effective_from AS "RateFrom"
            FROM sales.estimate_line l JOIN core.daily_rates r ON r.id = l.daily_rate_id
            WHERE l.estimate_id = @Id ORDER BY l.line_no
            """, new { Id = id }, tx, cancellationToken: ct),
            (line, x) => new InvoiceLineDto(line)
            {
                TagNo = x.TagNo, PurityCode = x.PurityCode, ItemName = x.ItemName, PurityName = x.PurityName, Huids = x.Huids,
                RateNotToday = x.RateFrom.ToIstDate() != header.EstimateDate, // "today" is the estimate's own day
            }, splitOn: "TagNo")).AsList();

        var oldGold = (await conn.QueryAsync<OldGoldLine>(new CommandDefinition("""
            SELECT line_no AS "LineNo", description AS "Description", metal_type AS "MetalType", gross_wt AS "GrossWt",
                   less_wt AS "LessWt", net_wt AS "NetWt", touch_percent AS "TouchPercent", fine_wt AS "FineWt",
                   daily_rate_id AS "DailyRateId", rate_per_gram AS "RatePerGram", amount AS "Amount"
            FROM sales.estimate_old_gold WHERE estimate_id = @Id ORDER BY line_no
            """, new { Id = id }, tx, cancellationToken: ct)))
            .Select(o => new InvoiceOldGoldDto(o) { RateNotToday = false }).ToList();

        // Made from this estimate, or the held bill it came from (which may be posted, void or gone by now).
        var bills = (await conn.QueryAsync<EstimateBill>(new CommandDefinition("""
            SELECT id AS "Id", status AS "Status", invoice_no AS "InvoiceNo", invoice_date AS "InvoiceDate", old_gold_total AS "OldGoldTotal"
            FROM sales.invoice WHERE branch_id = @Branch AND (estimate_id = @Id OR id = @Source) ORDER BY id DESC
            """, new { Branch = branchId, Id = id, Source = header.SourceInvoiceId }, tx, cancellationToken: ct))).AsList();

        // The pieces as they are NOW, for turning the estimate into a bill. Whatever their branch or status.
        var pieces = (await conn.QueryAsync<PieceNow>(new CommandDefinition("""
            SELECT t.id, t.branch_id, t.status, t.row_version, t.purity_id, t.touch_percent, t.gross_wt, t.stone_wt, t.net_wt,
                   t.making_type, t.making_value,
                   (SELECT COALESCE(sum(s.amount), 0) FROM inventory.tag_stone s WHERE s.tag_id = t.id) AS stone_amount,
                   (SELECT i.invoice_no FROM sales.invoice_line il JOIN sales.invoice i ON i.id = il.invoice_id
                    WHERE il.tag_id = t.id AND i.status = 'POSTED' AND i.branch_id = @Branch ORDER BY i.id DESC LIMIT 1) AS sold_on
            FROM inventory.tag t JOIN sales.estimate_line l ON l.tag_id = t.id WHERE l.estimate_id = @Id
            """, new { Id = id, Branch = branchId }, tx, cancellationToken: ct))).ToDictionary(p => p.Id);

        return new StoredEstimate(header, lines, oldGold, bills, pieces);
    }

    private sealed class LineExtra
    {
        public string TagNo { get; set; } = "";
        public string PurityCode { get; set; } = "";
        public string ItemName { get; set; } = "";
        public string PurityName { get; set; } = "";
        public string? Huids { get; set; }
        public DateTimeOffset RateFrom { get; set; }
    }
}

public sealed record StoredEstimate(
    EstimateHeader Header, IReadOnlyList<InvoiceLineDto> Lines, IReadOnlyList<InvoiceOldGoldDto> OldGold,
    IReadOnlyList<EstimateBill> Bills, IReadOnlyDictionary<long, PieceNow> Pieces);

/// <summary>Row of sales.estimate (snake_case columns, MatchNamesWithUnderscores) plus what is worked out with it.</summary>
public sealed class EstimateHeader
{
    public long Id { get; set; }
    public string EstimateNo { get; set; } = "";
    public DateOnly EstimateDate { get; set; }
    public DateOnly ValidUntil { get; set; }
    public string SellerName { get; set; } = "";
    public string? SellerLegalName { get; set; }
    public string SellerAddress { get; set; } = "";
    public string? SellerPhone { get; set; }
    public long? PartyId { get; set; }
    public string? CustName { get; set; }
    public string? CustPhone { get; set; }
    public string? CustAddress { get; set; }
    public string CustStateCode { get; set; } = "";
    public bool IsInterState { get; set; }
    public string TaxRuleVersion { get; set; } = "";
    public decimal TaxableTotal { get; set; }
    public decimal CgstTotal { get; set; }
    public decimal SgstTotal { get; set; }
    public decimal IgstTotal { get; set; }
    public decimal InvoiceTotal { get; set; }
    public decimal OldGoldTotal { get; set; }
    public decimal RoundOff { get; set; }
    public decimal NetPayable { get; set; }
    public long? SourceInvoiceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public string Status { get; set; } = "";
    public int Pieces { get; set; }
    public int PiecesSold { get; set; }
    /// <summary>The customer's account has a PAN today. Whether, never which (D7).</summary>
    public bool HasPan { get; set; }
}

/// <summary>A piece of the estimate as it is in stock now.</summary>
public sealed class PieceNow
{
    public long Id { get; set; }
    public long BranchId { get; set; }
    public string Status { get; set; } = "";
    public int RowVersion { get; set; }
    public long PurityId { get; set; }
    public decimal TouchPercent { get; set; }
    public decimal GrossWt { get; set; }
    public decimal StoneWt { get; set; }
    public decimal NetWt { get; set; }
    public string MakingType { get; set; } = "";
    public decimal MakingValue { get; set; }
    public decimal StoneAmount { get; set; }
    public string? SoldOn { get; set; }
}
