using CaratFlow.Api.Inventory.Counts;
using CaratFlow.Api.Purchases;
using CaratFlow.Api.Sales.Estimates;
using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Summary;

/// <summary>
/// The day summary's SQL (D23). The sums of the bills list, the day close, the estimates list and the stock counts are used as
/// they are; only what no screen had yet (weights, old gold, discounts) is written here.
/// </summary>
public static class SummarySql
{
    /// <summary>
    /// How far back "late" looks. A document is dated the day it is written and every day gets its summary in order, so a late
    /// one is hours old, not weeks; the bound only keeps the search as small after ten years as in the first month.
    /// </summary>
    public const int LateDays = 31;

    /// <summary>
    /// What is due at a client, one row per active branch: a handful of index look-ups, asked every 30 seconds
    /// (<c>ux_day_summary_day</c> backwards for the last day, <c>ux_cash_closing_day</c> for "closed today").
    /// </summary>
    public const string Due = """
        SELECT b.id AS "BranchId", s.starts_on AS "StartsOn", l.business_day AS "LastDay", t.send_at AS "SendAt",
               EXISTS (SELECT 1 FROM cash.closing cl WHERE cl.branch_id = b.id AND cl.business_day = @today) AS "ClosedToday"
        FROM core.branches b
        LEFT JOIN summary.branch_start s ON s.branch_id = b.id
        LEFT JOIN summary.setting t ON t.branch_id = b.id
        LEFT JOIN LATERAL (SELECT d.business_day FROM summary.day_summary d WHERE d.branch_id = b.id
                           ORDER BY d.business_day DESC LIMIT 1) l ON TRUE
        WHERE b.is_active
        ORDER BY b.id
        """;

    private static string NotCounted(string kind, string id) =>
        $"NOT EXISTS (SELECT 1 FROM summary.day_item x WHERE x.kind = '{kind}' AND x.ref_id = {id})";

    /// <summary>
    /// Every document dated <c>@lo</c>..<c>@day</c> that no summary has counted yet. Each part walks its own (branch, date)
    /// index over at most <see cref="LateDays"/> days, and looks each hit up in <c>day_item</c>'s primary key:
    /// <c>idx_sales_invoice_branch_date</c>, <c>idx_sales_invoice_voided</c>, <c>ux_cash_closing_day</c>,
    /// <c>idx_stock_count_branch</c> (a shop's counts are few), <c>idx_sales_estimate_branch_date</c>, <c>idx_receipt_branch_date</c>, <c>idx_account_entry_day</c>, <c>idx_lot_check_day</c>, <c>idx_batch_day</c>, <c>idx_batch_result_day</c>, <c>idx_lot_use_day</c>, <c>idx_purchase_bill_day</c>, <c>idx_purchase_cancel_day</c>, <c>idx_purchase_close_day</c>, <c>idx_supplier_payment_day</c>, <c>idx_supplier_opening_day</c>, <c>idx_goods_return_day</c>, <c>idx_credit_note_day</c>, <c>idx_money_back_day</c>.
    /// <c>@lo</c> is never before the branch's start day. A void is dated the day it was made, not the bill's day.
    /// </summary>
    public static readonly string Uncounted = $"""
        SELECT 'BILL' AS "Kind", i.id AS "Id", i.invoice_date AS "Day"
        FROM sales.invoice i WHERE {DrawerSums.BranchBills} AND i.invoice_date BETWEEN @lo AND @day AND {NotCounted("BILL", "i.id")}
        UNION ALL
        SELECT 'VOID', i.id, (i.voided_at AT TIME ZONE 'Asia/Kolkata')::date
        FROM sales.invoice i WHERE i.branch_id = @cf_branch AND i.status = 'VOID' AND i.voided_at >= @loAt AND i.voided_at < @endAt AND {NotCounted("VOID", "i.id")}
        UNION ALL
        SELECT 'CLOSING', cl.id, cl.business_day
        FROM cash.closing cl WHERE cl.branch_id = @cf_branch AND cl.business_day BETWEEN @lo AND @day AND {NotCounted("CLOSING", "cl.id")}
        UNION ALL
        SELECT 'COUNT', c.id, c.ended_on
        FROM inventory.stock_count c WHERE c.branch_id = @cf_branch AND c.status <> 'OPEN' AND c.ended_on BETWEEN @lo AND @day AND {NotCounted("COUNT", "c.id")}
        UNION ALL
        SELECT 'ESTIMATE', e.id, e.estimate_date
        FROM sales.estimate e WHERE e.branch_id = @cf_branch AND e.estimate_date BETWEEN @lo AND @day AND {NotCounted("ESTIMATE", "e.id")}
        UNION ALL
        SELECT 'RECEIPT', rc.id, rc.receipt_date
        FROM ledger.receipt rc WHERE {DrawerSums.BranchReceipts} AND rc.receipt_date BETWEEN @lo AND @day AND {NotCounted("RECEIPT", "rc.id")}
        UNION ALL
        SELECT 'OPENING', o.id, o.business_day
        FROM ledger.account_entry o WHERE o.branch_id = @cf_branch AND o.kind = 'OPENING' AND o.business_day BETWEEN @lo AND @day AND {NotCounted("OPENING", "o.id")}
        UNION ALL
        SELECT 'WEIGHING', k.id, k.business_day
        FROM oldgold.lot_check k JOIN oldgold.lot l ON l.id = k.lot_id
        WHERE l.branch_id = @cf_branch AND k.business_day BETWEEN @lo AND @day AND {NotCounted("WEIGHING", "k.id")}
        UNION ALL
        SELECT 'SENT_OUT', g.id, g.business_day
        FROM oldgold.batch g WHERE g.branch_id = @cf_branch AND g.business_day BETWEEN @lo AND @day AND {NotCounted("SENT_OUT", "g.id")}
        UNION ALL
        SELECT 'GOLD_BACK', w.batch_id, w.business_day
        FROM oldgold.batch_result w JOIN oldgold.batch g ON g.id = w.batch_id
        WHERE g.branch_id = @cf_branch AND w.business_day BETWEEN @lo AND @day AND {NotCounted("GOLD_BACK", "w.batch_id")}
        UNION ALL
        SELECT 'GOLD_USED', e.lot_id, e.business_day
        FROM oldgold.lot_use e JOIN oldgold.lot l ON l.id = e.lot_id
        WHERE l.branch_id = @cf_branch AND e.business_day BETWEEN @lo AND @day AND {NotCounted("GOLD_USED", "e.lot_id")}
        UNION ALL
        SELECT 'PURCHASE', pb.id, pb.business_day
        FROM purchase.bill pb WHERE pb.branch_id = @cf_branch AND pb.business_day BETWEEN @lo AND @day AND {NotCounted("PURCHASE", "pb.id")}
        UNION ALL
        SELECT 'PURCHASE_CANCEL', pc.bill_id, pc.business_day
        FROM purchase.bill_cancel pc JOIN purchase.bill pb ON pb.id = pc.bill_id
        WHERE pb.branch_id = @cf_branch AND pc.business_day BETWEEN @lo AND @day AND {NotCounted("PURCHASE_CANCEL", "pc.bill_id")}
        UNION ALL
        SELECT 'LINE_CLOSED', lc.line_id, lc.business_day
        FROM purchase.line_close lc JOIN purchase.bill_line pl ON pl.id = lc.line_id JOIN purchase.bill pb ON pb.id = pl.bill_id
        WHERE pb.branch_id = @cf_branch AND lc.business_day BETWEEN @lo AND @day AND {NotCounted("LINE_CLOSED", "lc.line_id")}
        UNION ALL
        SELECT 'SUPPLIER_PAYMENT', sp.id, sp.business_day
        FROM purchase.payment sp WHERE {DrawerSums.BranchSupplierPayments} AND sp.business_day BETWEEN @lo AND @day AND {NotCounted("SUPPLIER_PAYMENT", "sp.id")}
        UNION ALL
        SELECT 'SUPPLIER_OPENING', so.id, so.business_day
        FROM purchase.opening so WHERE so.branch_id = @cf_branch AND so.business_day BETWEEN @lo AND @day AND {NotCounted("SUPPLIER_OPENING", "so.id")}
        UNION ALL
        SELECT 'SUPPLIER_RETURN', gr.id, gr.business_day
        FROM purchase.goods_return gr WHERE gr.branch_id = @cf_branch AND gr.business_day BETWEEN @lo AND @day AND {NotCounted("SUPPLIER_RETURN", "gr.id")}
        UNION ALL
        SELECT 'CREDIT_NOTE', cn.id, cn.business_day
        FROM purchase.credit_note cn JOIN purchase.goods_return gr ON gr.id = cn.return_id
        WHERE gr.branch_id = @cf_branch AND cn.business_day BETWEEN @lo AND @day AND {NotCounted("CREDIT_NOTE", "cn.id")}
        UNION ALL
        SELECT 'SUPPLIER_MONEY_BACK', mb.id, mb.business_day
        FROM purchase.money_back mb WHERE {DrawerSums.BranchMoneyBack} AND mb.business_day BETWEEN @lo AND @day AND {NotCounted("SUPPLIER_MONEY_BACK", "mb.id")}
        """;

    // ---- one block: @bills (every bill), @sold (those that are sales), @voids, @estimates, @counts, @receipts, @openings, @weighings, @sentOut, @goldBack, @goldUsed, @purchases, @purchaseCancels, @linesClosed, @supplierPayments, @supplierOpenings, @returns, @creditNotes, @moneyBack ------------------------

    public static readonly string Sales = DrawerSums.Sales("i.id = ANY(@sold)");
    public static readonly string Received = DrawerSums.Received("i.id = ANY(@bills)", "TRUE") + " ORDER BY 1";
    public static readonly string Refunded = DrawerSums.Refunded("i.id = ANY(@voids)", "TRUE") + " ORDER BY 1";

    public const string SoldWeight = """
        SELECT p.metal_type AS "Metal", sum(l.net_wt) AS "Weight", 0::numeric AS "Amount"
        FROM sales.invoice_line l JOIN core.metal_purities p ON p.id = l.purity_id
        WHERE l.invoice_id = ANY(@sold) GROUP BY p.metal_type ORDER BY 1
        """;

    public const string OldGold = """
        SELECT o.metal_type AS "Metal", sum(o.net_wt) AS "Weight", sum(o.amount) AS "Amount"
        FROM sales.invoice_old_gold o WHERE o.invoice_id = ANY(@sold) GROUP BY o.metal_type ORDER BY 1
        """;

    // ---- purchases (D27). A supplier's name is never read here.

    public const string Purchases = "SELECT count(*)::int, COALESCE(sum(b.total_amount), 0) FROM purchase.bill b WHERE b.id = ANY(@purchases)";

    public const string PurchaseEvents = """
        SELECT * FROM (
            SELECT 'CANCELLED' AS "Kind", b.id AS "BillId", b.bill_no AS "No", 0 AS "Pieces", 0::numeric AS "Weight", b.total_amount AS "Amount",
                   (SELECT u.full_name FROM core.users u WHERE u.id = c.cancelled_by) AS "By"
            FROM purchase.bill_cancel c JOIN purchase.bill b ON b.id = c.bill_id WHERE c.bill_id = ANY(@purchaseCancels)
            UNION ALL
            SELECT 'LINE_CLOSED', b.id, b.bill_no, c.left_pieces, c.left_net_wt, 0, (SELECT u.full_name FROM core.users u WHERE u.id = c.closed_by)
            FROM purchase.line_close c JOIN purchase.bill_line l ON l.id = c.line_id JOIN purchase.bill b ON b.id = l.bill_id
            WHERE c.line_id = ANY(@linesClosed)) e
        ORDER BY 1, 2
        """;

    /// <summary>
    /// A reading of the moment, like <see cref="OldGoldOpen"/>: bills that have waited long for their tags, and pieces tagged without a
    /// bill since the last summary (it stored the newest tag's id; the first summary only stores it). Imported stock has no bill by nature.
    /// </summary>
    public const string PurchasesOpen = """
        WITH waiting AS (
            SELECT b.id, b.bill_no, b.business_day FROM purchase.bill b
            WHERE b.branch_id = @cf_branch AND b.business_day <= @day - @waiting
              AND NOT EXISTS (SELECT 1 FROM purchase.bill_cancel c WHERE c.bill_id = b.id)
              AND EXISTS (SELECT 1 FROM purchase.bill_line l WHERE l.bill_id = b.id
                            AND NOT EXISTS (SELECT 1 FROM purchase.line_close c WHERE c.line_id = l.id)
                            AND l.pieces > (SELECT u.pieces FROM purchase.line_used(l.id) u))), -- tagged, or gone back untagged (135)
        last AS (
            SELECT (d.content #>> '{purchasesOpen,lastTagId}')::bigint AS id FROM summary.day_summary d
            WHERE d.branch_id = @cf_branch ORDER BY d.business_day DESC LIMIT 1)
        SELECT (SELECT count(*)::int FROM waiting) AS "Waiting",
               (SELECT w.bill_no FROM waiting w ORDER BY w.business_day, w.id LIMIT 1) AS "OldestNo",
               (SELECT count(*)::int FROM inventory.tag t JOIN inventory.stock_movement m ON m.tag_id = t.id AND m.movement_type = 'ENTRY'
                WHERE t.id > (SELECT id FROM last) AND t.purchase_line_id IS NULL AND m.ref_doc_type IS NULL AND m.to_branch_id = @cf_branch
                  AND EXISTS (SELECT 1 FROM purchase.bill b WHERE b.branch_id = @cf_branch)) AS "TagsWithoutBill",
               (SELECT COALESCE(max(t.id), 0) FROM inventory.tag t) AS "LastTagId"
        """;

    // ---- payments to suppliers (D27, step 2). A supplier's name or a typed reason is never read here.

    /// <summary>The day close's own query, over the payments that are no correction.</summary>
    public static readonly string SuppliersPaid = DrawerSums.SupplierPayments("sp.id = ANY(@supplierPayments) AND sp.corrects_id IS NULL", "TRUE") + " ORDER BY 1";

    public const string SupplierCash = """
        SELECT sp.id AS "Id", sp.payment_no AS "No", sp.amount AS "Amount", sp.cash_day_total AS "DayTotal",
               (SELECT u.full_name FROM core.users u WHERE u.id = sp.created_by) AS "By"
        FROM purchase.payment sp WHERE sp.id = ANY(@supplierPayments) AND sp.mode = 'CASH' AND sp.corrects_id IS NULL ORDER BY sp.id
        """;

    public const string SuppliersCorrected = """
        SELECT sp.id AS "Id", sp.payment_no AS "No", sp.mode AS "Mode", sp.amount AS "Amount", f.payment_no AS "CorrectsNo",
               (SELECT u.full_name FROM core.users u WHERE u.id = sp.created_by) AS "By"
        FROM purchase.payment sp JOIN purchase.payment f ON f.id = sp.corrects_id WHERE sp.id = ANY(@supplierPayments) ORDER BY sp.id
        """;

    public const string SupplierOpenings = """
        SELECT count(*)::int, COALESCE(sum(o.amount) FILTER (WHERE o.amount > 0), 0), COALESCE(-sum(o.amount) FILTER (WHERE o.amount < 0), 0)
        FROM purchase.opening o WHERE o.id = ANY(@supplierOpenings) AND o.corrects_id IS NULL
        """;

    public const string SupplierOpeningsCorrected = """
        SELECT -o.amount AS "Amount", (SELECT u.full_name FROM core.users u WHERE u.id = o.created_by) AS "By"
        FROM purchase.opening o WHERE o.id = ANY(@supplierOpenings) AND o.corrects_id IS NOT NULL ORDER BY o.id
        """;

    /// <summary>Cheques the bank will be asked to pay soon, so that the owner keeps enough in the account.</summary>
    public const string ChequesSoon = """
        SELECT count(*)::int, COALESCE(sum(sp.amount), 0) FROM purchase.payment sp
        WHERE sp.branch_id = @cf_branch AND sp.cheque_date BETWEEN @day AND @day + @soon AND sp.business_day <= @day AND sp.corrects_id IS NULL
          AND NOT EXISTS (SELECT 1 FROM purchase.payment c WHERE c.corrects_id = sp.id)
        """;

    // ---- returns to suppliers (D27, step 3). The number leads to whose they are and why; neither is read here.

    /// <summary>
    /// Every return, also one taken back later, and every taking back (its pieces are those of the first). Weights off the scales against the tag
    /// or the bill: only lines beyond the limit that asked for a reason, what was too little and what was too much apart, so they can't hide each other.
    /// </summary>
    public const string Returns = """
        SELECT r.id AS "Id", r.return_no AS "No", first.return_no AS "CorrectsNo",
               s.pieces AS "Pieces", s.weight AS "Weight", s.amount AS "Amount", s.missing AS "Missing", s.missing_weight AS "MissingWeight", s.missing_amount AS "MissingAmount",
               s.less AS "Less", s.more AS "More", s.below AS "BelowShare", (SELECT u.full_name FROM core.users u WHERE u.id = r.created_by) AS "By"
        FROM purchase.goods_return r
        LEFT JOIN purchase.goods_return first ON first.id = r.corrects_id
        CROSS JOIN LATERAL (
            SELECT COALESCE(sum(x.pieces) FILTER (WHERE x.kind <> 'MISSING'), 0)::int AS pieces, COALESCE(sum(x.gross_wt) FILTER (WHERE x.kind <> 'MISSING'), 0) AS weight,
                   COALESCE(sum(x.goods_amount + x.gst_amount) FILTER (WHERE x.kind <> 'MISSING'), 0) AS amount,
                   COALESCE(sum(x.pieces) FILTER (WHERE x.kind = 'MISSING'), 0)::int AS missing, COALESCE(sum(x.gross_wt) FILTER (WHERE x.kind = 'MISSING'), 0) AS missing_weight,
                   COALESCE(sum(x.goods_amount + x.gst_amount) FILTER (WHERE x.kind = 'MISSING'), 0) AS missing_amount,
                   COALESCE(sum(x.expected_gross_wt - x.gross_wt) FILTER (WHERE x.kind <> 'MISSING' AND x.expected_gross_wt - x.gross_wt > @tolerance * x.pieces), 0) AS less,
                   COALESCE(sum(x.gross_wt - x.expected_gross_wt) FILTER (WHERE x.kind <> 'MISSING' AND x.gross_wt - x.expected_gross_wt > @tolerance * x.pieces), 0) AS more,
                   COALESCE(sum(x.share_goods + x.share_gst - x.goods_amount - x.gst_amount), 0) AS below
            FROM purchase.goods_return_line x WHERE x.return_id = COALESCE(r.corrects_id, r.id)) s
        WHERE r.id = ANY(@returns) ORDER BY r.id
        """;

    /// <summary>Notes entered, and those withdrawn again.</summary>
    public const string CreditNotes = """
        SELECT r.id AS "ReturnId", r.return_no AS "No", n.withdraws_id IS NOT NULL AS "Withdrawn", n.taxable_amount + n.gst_amount AS "Amount",
               (n.taxable_amount, n.gst_amount) <> (r.goods_amount, r.gst_amount) AS "Differs", r.total_amount AS "Ours",
               (SELECT u.full_name FROM core.users u WHERE u.id = n.created_by) AS "By"
        FROM purchase.credit_note n JOIN purchase.goods_return r ON r.id = n.return_id
        WHERE n.id = ANY(@creditNotes) ORDER BY n.id
        """;

    /// <summary>The day close's own query, over the money back that is no correction.</summary>
    public static readonly string MoneyBack = DrawerSums.SupplierMoneyBack("mb.id = ANY(@moneyBack) AND mb.corrects_id IS NULL", "TRUE") + " ORDER BY 1";

    public const string MoneyBackCorrected = """
        SELECT mb.id AS "Id", mb.money_back_no AS "No", mb.mode AS "Mode", mb.amount AS "Amount", f.money_back_no AS "CorrectsNo",
               (SELECT u.full_name FROM core.users u WHERE u.id = mb.created_by) AS "By"
        FROM purchase.money_back mb JOIN purchase.money_back f ON f.id = mb.corrects_id WHERE mb.id = ANY(@moneyBack) ORDER BY mb.id
        """;

    /// <summary>
    /// A reading of the moment: returns that have waited long for the supplier's credit note, as the list shows them. It comes every evening,
    /// so it is ONE line with a sum, never one per return.
    /// </summary>
    public const string ReturnsOpen = $"""
        SELECT count(*)::int AS "Waiting", COALESCE(sum(r.total_amount), 0) AS "Amount", min(r.business_day) AS "OldestDay"
        FROM purchase.goods_return r
        WHERE r.branch_id = @cf_branch AND r.business_day <= @day - @remind AND r.corrects_id IS NULL
          AND NOT EXISTS (SELECT 1 FROM purchase.goods_return c WHERE c.corrects_id = r.id)
          AND NOT EXISTS (SELECT 1 FROM purchase.credit_note n WHERE n.return_id = r.id AND {CreditNoteService.Valid})
        """;

    // ---- customers' accounts (D24). A receipt's customer is never read here.

    public const string OnUdhaar = """
        SELECT count(*)::int, COALESCE(sum(i.net_payable - i.paid_total), 0) FROM sales.invoice i
        WHERE i.id = ANY(@sold) AND i.net_payable <> i.paid_total
        """;

    /// <summary>The bills list's own query, over the receipts that are no correction.</summary>
    public static readonly string UdhaarReceived =
        DrawerSums.Receipts("rc.id = ANY(@receipts) AND rc.corrects_id IS NULL AND rc.direction = 'IN'", "TRUE") + " ORDER BY 1";

    public const string ReceiptsToSee = """
        SELECT rc.id AS "Id", rc.receipt_no AS "No", rc.mode AS "Mode", rc.amount AS "Amount",
               (SELECT f.receipt_no FROM ledger.receipt f WHERE f.id = rc.corrects_id) AS "CorrectsNo",
               (SELECT u.full_name FROM core.users u WHERE u.id = rc.created_by) AS "By"
        FROM ledger.receipt rc WHERE rc.id = ANY(@receipts) AND (rc.corrects_id IS NOT NULL OR rc.direction = 'OUT') ORDER BY rc.id
        """;

    public const string Openings = """
        SELECT count(*)::int, COALESCE(sum(o.amount) FILTER (WHERE o.amount > 0), 0), COALESCE(-sum(o.amount) FILTER (WHERE o.amount < 0), 0)
        FROM ledger.account_entry o WHERE o.id = ANY(@openings) AND o.corrects_id IS NULL
        """;

    public const string OpeningsCorrected = """
        SELECT -o.amount AS "Amount", (SELECT u.full_name FROM core.users u WHERE u.id = o.created_by) AS "By"
        FROM ledger.account_entry o WHERE o.id = ANY(@openings) AND o.corrects_id IS NOT NULL ORDER BY o.id
        """;

    /// <summary>
    /// Packets nobody handed over by now, and those missing since before this day (one reported missing on the day has its own
    /// line). A reading of the moment, not of the day's documents: it comes again every evening until somebody acts (D22).
    /// </summary>
    public const string OldGoldOpen = """
        SELECT (count(*) FILTER (WHERE l.place = 'COUNTER'))::int AS "Waiting",
               (array_agg(l.lot_no ORDER BY l.taken_on, l.id) FILTER (WHERE l.place = 'COUNTER'))[1] AS "OldestNo",
               min(l.taken_on) FILTER (WHERE l.place = 'COUNTER') AS "OldestDay",
               (count(*) FILTER (WHERE l.place = 'MISSING' AND NOT EXISTS (
                    SELECT 1 FROM oldgold.lot_check k WHERE k.lot_id = l.id AND NOT k.found AND k.business_day = @day)))::int AS "StillMissing",
               (SELECT count(*)::int FROM oldgold.batch g WHERE g.branch_id = @cf_branch AND g.business_day <= @day - @longOut
                  AND NOT EXISTS (SELECT 1 FROM oldgold.batch_result w WHERE w.batch_id = g.id)) AS "LongOut",
               (SELECT g.batch_no FROM oldgold.batch g WHERE g.branch_id = @cf_branch AND g.business_day <= @day - @longOut
                  AND NOT EXISTS (SELECT 1 FROM oldgold.batch_result w WHERE w.batch_id = g.id) ORDER BY g.business_day, g.id LIMIT 1) AS "LongOutNo"
        FROM oldgold.lot l WHERE l.branch_id = @cf_branch AND l.place IN ('COUNTER', 'MISSING') AND l.taken_on <= @day
        """;

    /// <summary>The weighings that need a reason: not found, or a difference above the shop's limit. The reason itself is never stored here.</summary>
    public const string Weighings = """
        SELECT l.id AS "LotId", l.lot_no AS "No", k.found AS "Found", k.diff_amount AS "Difference",
               (SELECT u.full_name FROM core.users u WHERE u.id = l.taken_by) AS "TakenBy",
               (SELECT u.full_name FROM core.users u WHERE u.id = k.checked_by) AS "By"
        FROM oldgold.lot_check k JOIN oldgold.lot l ON l.id = k.lot_id
        WHERE k.id = ANY(@weighings) AND k.needs_reason ORDER BY k.diff_amount, k.id
        """;

    /// <summary>
    /// Old gold that left the safe, and what became of it. Fine weights: what the second weighings promised, and what came back.
    /// Never the refiner's name or a typed reason: the link leads to them.
    /// </summary>
    public const string GoldMoves = """
        SELECT * FROM (
            SELECT 'SENT' AS "Kind", g.id AS "Id", g.batch_no AS "No", s.packets AS "Packets", s.fine AS "Fine", NULL::numeric AS "Back",
                   NULL::numeric AS "Amount", (SELECT u.full_name FROM core.users u WHERE u.id = g.sent_by) AS "By"
            FROM oldgold.batch g
            CROSS JOIN LATERAL (SELECT count(*)::int AS packets, sum(x.fine_wt) AS fine FROM oldgold.batch_lot x WHERE x.batch_id = g.id) s
            WHERE g.id = ANY(@sentOut)
            UNION ALL
            SELECT w.outcome, g.id, g.batch_no, 0, w.expected_fine_wt, w.fine_wt, w.sale_amount, (SELECT u.full_name FROM core.users u WHERE u.id = w.done_by)
            FROM oldgold.batch_result w JOIN oldgold.batch g ON g.id = w.batch_id WHERE w.batch_id = ANY(@goldBack)
            UNION ALL
            SELECT 'USED', l.id, l.lot_no, 1, l.fine_wt, NULL, l.amount, (SELECT u.full_name FROM core.users u WHERE u.id = e.used_by)
            FROM oldgold.lot_use e JOIN oldgold.lot l ON l.id = e.lot_id WHERE e.lot_id = ANY(@goldUsed)) m
        ORDER BY m."No", m."Kind"
        """;

    public const string Discounts = """
        SELECT i.id AS "BillId", i.invoice_no AS "BillNo", d.amount AS "Amount",
               (SELECT u.full_name FROM core.users u WHERE u.id = i.posted_by) AS "By"
        FROM (SELECT l.invoice_id, sum(l.discount_amount) AS amount FROM sales.invoice_line l
              WHERE l.invoice_id = ANY(@sold) GROUP BY l.invoice_id) d
        JOIN sales.invoice i ON i.id = d.invoice_id
        WHERE d.amount > @limit ORDER BY d.amount DESC, i.id
        """;

    public const string Voids = """
        SELECT i.id AS "BillId", i.invoice_no AS "BillNo", i.invoice_date AS "BillDate", i.net_payable AS "Net",
               (SELECT u.full_name FROM core.users u WHERE u.id = i.voided_by) AS "By"
        FROM sales.invoice i WHERE i.id = ANY(@voids) ORDER BY i.voided_at, i.id
        """;

    public static readonly string Estimates = $"""
        SELECT count(*)::int, (count(*) FILTER (WHERE {EstimateStatus.NeverBilled}))::int
        FROM {EstimateStatus.From} WHERE e.id = ANY(@estimates)
        """;

    /// <summary>The stored result of an ended count (D20): the same rows its own page shows.</summary>
    public static readonly string Missing = $"""
        SELECT c.id AS "Id", c.status = '{StockCountStatus.Cancelled}' AS "Cancelled", COALESCE(m.pieces, 0) AS "Missing",
               COALESCE(m.weight, 0) AS "MissingWeight", (SELECT u.full_name FROM core.users u WHERE u.id = c.ended_by) AS "By"
        FROM inventory.stock_count c
        LEFT JOIN LATERAL (SELECT count(*)::int AS pieces, sum(net_wt) AS weight
                           FROM ({StockCountSql.Stored.Replace("@Count", "c.id", StringComparison.Ordinal)}) r
                           WHERE r.outcome = '{CountOutcome.Missing}') m ON TRUE
        WHERE c.id = ANY(@counts) ORDER BY c.id
        """;

    /// <summary>Did cash come in or go out by hand on the day? (Bills and refunds are asked separately.) A cash receipt, a cash payment to a supplier and cash back from one move the drawer too.</summary>
    public const string HasEntries = """
        SELECT EXISTS (SELECT 1 FROM cash.movement m WHERE m.branch_id = @cf_branch AND m.business_day = @day AND m.closing_id IS NULL)
            OR EXISTS (SELECT 1 FROM ledger.receipt rc WHERE rc.branch_id = @cf_branch AND rc.receipt_date = @day AND rc.mode = 'CASH')
            OR EXISTS (SELECT 1 FROM purchase.payment sp WHERE sp.branch_id = @cf_branch AND sp.business_day = @day AND sp.mode = 'CASH')
            OR EXISTS (SELECT 1 FROM purchase.money_back mb WHERE mb.branch_id = @cf_branch AND mb.business_day = @day AND mb.mode = 'CASH')
        """;

    /// <summary>
    /// What became of the message before this one. MISSED: messages are sent here, but that summary was written so late
    /// (the server was off) that none was made for it.
    /// </summary>
    public const string Previous = """
        SELECT d.business_day AS "Day",
               CASE WHEN m.id IS NULL THEN 'MISSED' WHEN m.status = 'SENDING' THEN 'WAITING' ELSE m.status END AS "State"
        FROM summary.day_summary d LEFT JOIN summary.message m ON m.summary_id = d.id
        WHERE d.branch_id = @cf_branch AND d.business_day = @day - 1
          AND (m.status <> 'SENT'
               OR (m.id IS NULL AND d.written_because = 'LATER'
                   AND EXISTS (SELECT 1 FROM summary.message o WHERE o.branch_id = d.branch_id AND o.summary_id < d.id)))
        """;
}
