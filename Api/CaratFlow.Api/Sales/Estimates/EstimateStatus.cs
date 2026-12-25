namespace CaratFlow.Api.Sales.Estimates;

/// <summary>
/// Whether an estimate became a sale. THE one place that decides it, for the list and for one estimate alike. Never
/// stored: a bill posted or voided tomorrow changes the answer, and an estimate can't be updated.
/// <list type="bullet">
/// <item><c>SOLD</c>: every piece is on a POSTED bill made from this estimate (or from the held bill it came from);</item>
/// <item><c>PART_SOLD</c>: some are. It stays so after its date: "expired" would hide that a part was sold;</item>
/// <item><c>EXPIRED</c>: none, and its last day is over (IST);</item>
/// <item><c>OPEN</c>: none yet.</item>
/// </list>
/// A piece sold to someone else is not this estimate's sale. A VOID bill counts as no sale.
/// </summary>
public static class EstimateStatus
{
    public const string Open = "OPEN";
    public const string PartSold = "PART_SOLD";
    public const string Sold = "SOLD";
    public const string Expired = "EXPIRED";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Open, PartSold, Sold, Expired };

    /// <summary>
    /// <c>FROM</c> for estimates <c>e</c> with their counts <c>pc</c>. A LATERAL subquery may use the row to its left (e),
    /// so it runs once per estimate. All of it is one statement, i.e. one snapshot: status and counts always agree.
    /// </summary>
    public const string From = """
        sales.estimate e
        CROSS JOIN LATERAL (
            SELECT count(*)::int AS pieces,
                   (count(*) FILTER (WHERE x.sold))::int AS sold,
                   (count(*) FILTER (WHERE x.billed))::int AS billed,
                   string_agg(x.tag_no, ', ' ORDER BY x.line_no) FILTER (WHERE x.removed) AS removed_tags
            FROM (
                SELECT l.line_no, l.tag_no, t.status = 'REMOVED' AS removed,
                       EXISTS (SELECT 1 FROM sales.invoice_line il JOIN sales.invoice i ON i.id = il.invoice_id
                               WHERE il.tag_id = l.tag_id AND i.status = 'POSTED'
                                 AND (i.estimate_id = e.id OR i.id = e.source_invoice_id)) AS sold,
                       EXISTS (SELECT 1 FROM sales.invoice_line il JOIN sales.invoice i ON i.id = il.invoice_id
                               WHERE il.tag_id = l.tag_id AND i.status = 'POSTED') AS billed
                FROM sales.estimate_line l JOIN inventory.tag t ON t.id = l.tag_id
                WHERE l.estimate_id = e.id
            ) x
        ) pc
        """;

    /// <summary>Never billed, over <see cref="From"/>: a piece of it is on no posted bill. The list's filter and the day summary (D23).</summary>
    public const string NeverBilled = "pc.billed < pc.pieces";

    /// <summary>The status over <see cref="From"/>. Needs the parameter <c>cf_today</c>: today in India.</summary>
    public const string Sql = """
        CASE WHEN pc.sold = pc.pieces THEN 'SOLD'
             WHEN pc.sold > 0 THEN 'PART_SOLD'
             WHEN e.valid_until < @cf_today THEN 'EXPIRED'
             ELSE 'OPEN' END
        """;
}

/// <summary>The shop's setting for estimates in <c>core.system_settings</c>.</summary>
public static class EstimateSettings
{
    /// <summary>Set with <c>client set-estimate-days</c>, which checks the range.</summary>
    public const string ValidDaysKey = "estimate_valid_days";
    public const int MaxValidDays = 30;

    /// <summary>Missing, not a whole number, or out of range: 0, the day itself. A bad setting must not stop the counter.</summary>
    public static int ValidDays(string? json) =>
        int.TryParse(json, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var days)
        && days <= MaxValidDays ? days : 0;
}
