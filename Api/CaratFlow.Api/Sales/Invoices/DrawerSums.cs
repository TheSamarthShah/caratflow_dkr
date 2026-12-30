namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// The cash-drawer sums, written ONCE: the posted bills list's strip (<see cref="InvoiceList"/>) and the day close's expected
/// cash (<c>Cash/CashSql</c>, D21) both use these queries, so the two can never count money differently.
/// <list type="bullet">
/// <item><see cref="Received"/>: payments of bills whose own date is in the range, POSTED or VOID (a bill voided later was
/// still paid that day);</item>
/// <item><see cref="Refunded"/>: refunds made on those days (<c>refunded_on</c>), whatever the bill's date;</item>
/// <item><see cref="Receipts"/>: money from and to customers' accounts on those days (D24), its own table: a bill's payments
/// are never in it;</item>
/// <item><see cref="SupplierPayments"/>: money given to suppliers (D27). Only the day close's CASH uses it: the bills list's strip is
/// what the bills and accounts of customers brought in, and it says so;</item>
/// <item><see cref="SupplierMoneyBack"/>: money suppliers gave back (D27 step 3), also only for the day close's CASH;</item>
/// <item><see cref="Drawer"/>: received minus refunded, plus receipts in minus out, per mode.</item>
/// </list>
/// Each is its own query over payments or refunds, filtered by conditions on the bill only (<c>i</c>), so a bill paid in
/// several modes or refunded in two is counted once. Columns: <c>"Mode"</c>, <c>"Amount"</c>. No ORDER BY, so they can be
/// used as subqueries.
/// </summary>
public static class DrawerSums
{
    /// <summary>The bills every sum starts from: this branch (parameter <c>@cf_branch</c>), POSTED or VOID.</summary>
    public const string BranchBills = "(i.branch_id = @cf_branch AND i.status IN ('POSTED', 'VOID'))";

    /// <summary>Sales: how many bills, and their net payable. One row. The bills list's strip and the day summary (D23).</summary>
    /// <param name="billWhere">Conditions on the bill <c>i</c>, with its status and dates.</param>
    public static string Sales(string billWhere) =>
        $"SELECT count(*)::int, COALESCE(sum(i.net_payable), 0) FROM sales.invoice i WHERE {billWhere}";

    /// <param name="billWhere">Conditions on the bill <c>i</c>; must include <see cref="BranchBills"/>'s.</param>
    /// <param name="billDays">The range on <c>i.invoice_date</c> (or TRUE).</param>
    public static string Received(string billWhere, string billDays) => $"""
        SELECT pm.mode AS "Mode", sum(pm.amount) AS "Amount"
        FROM sales.invoice_payment pm JOIN sales.invoice i ON i.id = pm.invoice_id
        WHERE {billWhere} AND {billDays}
        GROUP BY pm.mode
        """;

    /// <param name="billWhere">Conditions on the bill <c>i</c>.</param>
    /// <param name="refundDays">The range on <c>r.refunded_on</c> (or TRUE).</param>
    public static string Refunded(string billWhere, string refundDays) => $"""
        SELECT r.mode AS "Mode", sum(r.amount) AS "Amount"
        FROM sales.invoice_refund r JOIN sales.invoice i ON i.id = r.invoice_id
        WHERE {billWhere} AND {refundDays}
        GROUP BY r.mode
        """;

    /// <summary>The receipts every sum starts from: this branch's (parameter <c>@cf_branch</c>).</summary>
    public const string BranchReceipts = "rc.branch_id = @cf_branch";

    /// <summary>
    /// Receipts (D24) per mode: <c>"In"</c> received, <c>"Out"</c> paid back or taken back by a correction, <c>"Count"</c> rows.
    /// A correction counts on the day it is MADE: that is when the money leaves this drawer.
    /// </summary>
    /// <param name="where">Conditions on the receipt <c>rc</c>; must include <see cref="BranchReceipts"/>.</param>
    /// <param name="days">The range on <c>rc.receipt_date</c> (or TRUE).</param>
    public static string Receipts(string where, string days) => $"""
        SELECT rc.mode AS "Mode", COALESCE(sum(rc.amount) FILTER (WHERE rc.direction = 'IN'), 0) AS "In",
               COALESCE(sum(rc.amount) FILTER (WHERE rc.direction = 'OUT'), 0) AS "Out", count(*)::int AS "Count"
        FROM ledger.receipt rc
        WHERE {where} AND {days}
        GROUP BY rc.mode
        """;

    /// <summary>The payments every sum starts from: this branch's (parameter <c>@cf_branch</c>).</summary>
    public const string BranchSupplierPayments = "sp.branch_id = @cf_branch";

    /// <summary>
    /// Payments to suppliers (D27) per mode: <c>"Out"</c> paid, <c>"In"</c> taken back by a correction, <c>"Count"</c> rows. A correction
    /// counts on the day it is MADE, as for receipts.
    /// </summary>
    /// <param name="where">Conditions on the payment <c>sp</c>; must include <see cref="BranchSupplierPayments"/>.</param>
    /// <param name="days">The range on <c>sp.business_day</c> (or TRUE).</param>
    public static string SupplierPayments(string where, string days) => $"""
        SELECT sp.mode AS "Mode", COALESCE(sum(sp.amount) FILTER (WHERE sp.corrects_id IS NULL), 0) AS "Out",
               COALESCE(sum(sp.amount) FILTER (WHERE sp.corrects_id IS NOT NULL), 0) AS "In", count(*)::int AS "Count"
        FROM purchase.payment sp
        WHERE {where} AND {days}
        GROUP BY sp.mode
        """;

    /// <summary>Money back from suppliers: this branch's.</summary>
    public const string BranchMoneyBack = "mb.branch_id = @cf_branch";

    /// <summary>Money back from suppliers per mode: <c>"In"</c> received, <c>"Out"</c> taken back by a correction, <c>"Count"</c> rows.</summary>
    /// <param name="where">Conditions on the money back <c>mb</c>; must include <see cref="BranchMoneyBack"/>.</param>
    /// <param name="days">The range on <c>mb.business_day</c> (or TRUE).</param>
    public static string SupplierMoneyBack(string where, string days) => $"""
        SELECT mb.mode AS "Mode", COALESCE(sum(mb.amount) FILTER (WHERE mb.corrects_id IS NOT NULL), 0) AS "Out",
               COALESCE(sum(mb.amount) FILTER (WHERE mb.corrects_id IS NULL), 0) AS "In", count(*)::int AS "Count"
        FROM purchase.money_back mb
        WHERE {where} AND {days}
        GROUP BY mb.mode
        """;

    /// <summary>In the drawer = received − refunded + receipts in − out, per mode. Stored two-decimal sums: nothing to round.</summary>
    public static List<ModeTotal> Drawer(IReadOnlyList<ModeTotal> received, IReadOnlyList<ModeTotal> refunded, IReadOnlyList<ReceiptTotal> receipts) =>
        received.Select(m => m.Mode).Union(refunded.Select(m => m.Mode)).Union(receipts.Select(m => m.Mode)).Order(StringComparer.Ordinal)
            .Select(mode => new ModeTotal(mode,
                received.Where(m => m.Mode == mode).Sum(m => m.Amount) - refunded.Where(m => m.Mode == mode).Sum(m => m.Amount)
                + receipts.Where(m => m.Mode == mode).Sum(m => m.In - m.Out)))
            .ToList();
}
