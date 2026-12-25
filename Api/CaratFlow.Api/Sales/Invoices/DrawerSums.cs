namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// The cash-drawer sums, written ONCE: the posted bills list's strip (<see cref="InvoiceList"/>) and the day close's expected
/// cash (<c>Cash/CashSql</c>, D21) both use these queries, so the two can never count money differently.
/// <list type="bullet">
/// <item><see cref="Received"/>: payments of bills whose own date is in the range, POSTED or VOID (a bill voided later was
/// still paid that day);</item>
/// <item><see cref="Refunded"/>: refunds made on those days (<c>refunded_on</c>), whatever the bill's date;</item>
/// <item><see cref="Drawer"/>: received minus refunded, per mode.</item>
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

    /// <summary>In the drawer = received − refunded, per mode. A subtraction of stored two-decimal sums: nothing to round.</summary>
    public static List<ModeTotal> Drawer(IReadOnlyList<ModeTotal> received, IReadOnlyList<ModeTotal> refunded) =>
        received.Select(m => m.Mode).Union(refunded.Select(m => m.Mode)).Order(StringComparer.Ordinal)
            .Select(mode => new ModeTotal(mode,
                received.Where(m => m.Mode == mode).Sum(m => m.Amount) - refunded.Where(m => m.Mode == mode).Sum(m => m.Amount)))
            .ToList();
}
