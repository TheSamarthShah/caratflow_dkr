using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Cash;

/// <summary>
/// The day close's SQL (D21). Expected cash is built from <see cref="DrawerSums"/>, the bills list's own queries, never from
/// a second copy. Parameters: <c>@cf_branch</c>; the range <c>@d_from</c>..<c>@d_to</c>; the previous closing <c>@prev</c>
/// and its range <c>@p_from</c>..<c>@p_to</c> (NULL for the first closing: then nothing is late).
/// </summary>
public static class CashSql
{
    private const string Bills = DrawerSums.BranchBills;

    private static string Received(string from, string to) =>
        DrawerSums.Received(Bills, $"i.invoice_date BETWEEN {from}::date AND {to}::date");

    private static string Refunded(string from, string to) =>
        DrawerSums.Refunded(Bills, $"r.refunded_on BETWEEN {from}::date AND {to}::date");

    private static string Receipts(string from, string to) =>
        DrawerSums.Receipts(DrawerSums.BranchReceipts, $"rc.receipt_date BETWEEN {from}::date AND {to}::date");

    /// <summary>Payments to suppliers (D27). Only their CASH is used here, see <see cref="Total"/>.</summary>
    private static string Suppliers(string from, string to) =>
        DrawerSums.SupplierPayments(DrawerSums.BranchSupplierPayments, $"sp.business_day BETWEEN {from}::date AND {to}::date");

    /// <summary>Money back from suppliers (D27 step 3): its CASH comes into the same drawer, in suppliers_in.</summary>
    private static string MoneyBack(string from, string to) =>
        DrawerSums.SupplierMoneyBack(DrawerSums.BranchMoneyBack, $"mb.business_day BETWEEN {from}::date AND {to}::date");

    /// <summary>
    /// Entries of a range. Money taken out AT a closing (closing_id) is left out everywhere, also from late cash: the
    /// closing already took it off what it carried forward.
    /// </summary>
    private static string Entries(string from, string to) => $"""
        SELECT COALESCE(sum(amount) FILTER (WHERE direction = 'IN'), 0) AS amt_in,
               COALESCE(sum(amount) FILTER (WHERE direction = 'OUT'), 0) AS amt_out, count(*)::int AS n
        FROM cash.movement
        WHERE branch_id = @cf_branch AND closing_id IS NULL AND business_day BETWEEN {from}::date AND {to}::date
        """;

    private static string Mode(string cte, string mode, string column = "Amount") =>
        $"""COALESCE((SELECT "{column}" FROM {cte} WHERE "Mode" = '{mode}'), 0)""";

    /// <summary>One mode without cash: bills, refunds and receipts together, as the machine's slip or the bank shows it.
    /// Never the payments to suppliers or their money back: those move the shop's bank account and are on no slip of the counter's machines (D27).</summary>
    private static string Total(string mode) =>
        $"{Mode("rec", mode)} - {Mode("ref", mode)} + {Mode("rcp", mode, "In")} - {Mode("rcp", mode, "Out")}";

    /// <summary>
    /// The CTEs that end in <c>parts</c>: one row with every part of the expected amount and the rows it saw. Used in ONE
    /// statement, so it is one snapshot: as the count's <c>INSERT .. SELECT</c>, or to compare a count with now.
    /// <para>
    /// Late cash = the previous closing's days summed again now, minus what its count stored: a bill, a void, a receipt or an entry dated
    /// a day that was already counted. It is final once that day is over, because every date is the day of the write.
    /// </para>
    /// </summary>
    private static readonly string Parts = $"""
        rec AS ({Received("@d_from", "@d_to")}),
        ref AS ({Refunded("@d_from", "@d_to")}),
        rcp AS ({Receipts("@d_from", "@d_to")}),
        sup AS ({Suppliers("@d_from", "@d_to")}),
        mbk AS ({MoneyBack("@d_from", "@d_to")}),
        mv AS ({Entries("@d_from", "@d_to")}),
        prec AS ({Received("@p_from", "@p_to")}),
        pref AS ({Refunded("@p_from", "@p_to")}),
        prcp AS ({Receipts("@p_from", "@p_to")}),
        psup AS ({Suppliers("@p_from", "@p_to")}),
        pmbk AS ({MoneyBack("@p_from", "@p_to")}),
        pmv AS ({Entries("@p_from", "@p_to")}),
        prev AS (
            SELECT k.bills_cash, k.refunds_cash, k.receipts_in, k.receipts_out, k.suppliers_out, k.suppliers_in,
                   k.other_in, k.other_out, cl.carried_forward
            FROM cash.closing cl JOIN cash.count k ON k.id = cl.count_id
            WHERE cl.id = @prev::bigint AND cl.branch_id = @cf_branch),
        parts AS (
            SELECT COALESCE((SELECT carried_forward FROM prev), 0) AS opening,
                   CASE WHEN EXISTS (SELECT 1 FROM prev) THEN
                         ({Mode("prec", "CASH")} - (SELECT bills_cash FROM prev))
                       - ({Mode("pref", "CASH")} - (SELECT refunds_cash FROM prev))
                       + ({Mode("prcp", "CASH", "In")} - (SELECT receipts_in FROM prev))
                       - ({Mode("prcp", "CASH", "Out")} - (SELECT receipts_out FROM prev))
                       - ({Mode("psup", "CASH", "Out")} + {Mode("pmbk", "CASH", "Out")} - (SELECT suppliers_out FROM prev))
                       + ({Mode("psup", "CASH", "In")} + {Mode("pmbk", "CASH", "In")} - (SELECT suppliers_in FROM prev))
                       + ((SELECT amt_in FROM pmv) - (SELECT other_in FROM prev))
                       - ((SELECT amt_out FROM pmv) - (SELECT other_out FROM prev))
                   ELSE 0 END AS late,
                   {Mode("rec", "CASH")} AS bills_cash,
                   {Mode("ref", "CASH")} AS refunds_cash,
                   {Mode("rcp", "CASH", "In")} AS receipts_in,
                   {Mode("rcp", "CASH", "Out")} AS receipts_out,
                   {Mode("sup", "CASH", "Out")} + {Mode("mbk", "CASH", "Out")} AS suppliers_out,
                   {Mode("sup", "CASH", "In")} + {Mode("mbk", "CASH", "In")} AS suppliers_in,
                   (SELECT amt_in FROM mv) AS other_in,
                   (SELECT amt_out FROM mv) AS other_out,
                   {Total("CARD")} AS card_total,
                   {Total("UPI")} AS upi_total,
                   {Total("BANK")} AS bank_total,
                   {Total("CHEQUE")} AS cheque_total,
                   (SELECT count(DISTINCT i.id)::int FROM sales.invoice i JOIN sales.invoice_payment pm ON pm.invoice_id = i.id
                    WHERE {Bills} AND pm.mode = 'CASH' AND i.invoice_date BETWEEN @d_from::date AND @d_to::date) AS bills_seen,
                   (SELECT count(*)::int FROM sales.invoice_refund r JOIN sales.invoice i ON i.id = r.invoice_id
                    WHERE {Bills} AND r.mode = 'CASH' AND r.refunded_on BETWEEN @d_from::date AND @d_to::date) AS refunds_seen,
                   {Mode("rcp", "CASH", "Count")} AS receipts_seen,
                   {Mode("sup", "CASH", "Count")} AS suppliers_seen,
                   {Mode("mbk", "CASH", "Count")} AS money_back_seen,
                   (SELECT n FROM mv) AS entries_seen)
        """;

    /// <summary>The count: its notes, and the snapshot, in one statement under the branch lock.</summary>
    public static readonly string InsertCount = $"""
        WITH {Parts}
        INSERT INTO cash.count (branch_id, business_day, count_no, count_key, notes_500, notes_200, notes_100, notes_50, notes_20,
                                notes_10, coins, prev_closing_id, from_day, opening, late, bills_cash, refunds_cash,
                                receipts_in, receipts_out, suppliers_out, suppliers_in, other_in,
                                other_out, expected, bills_seen, refunds_seen, receipts_seen, suppliers_seen, money_back_seen, entries_seen, card_total, upi_total, bank_total,
                                cheque_total, card_slip, upi_slip)
        SELECT @cf_branch, @d_to::date, @CountNo, @CountKey, @Notes500, @Notes200, @Notes100, @Notes50, @Notes20, @Notes10, @Coins,
               @prev::bigint, @d_from::date, p.opening, p.late, p.bills_cash, p.refunds_cash,
               p.receipts_in, p.receipts_out, p.suppliers_out, p.suppliers_in, p.other_in, p.other_out,
               p.opening + p.late + p.bills_cash - p.refunds_cash + p.receipts_in - p.receipts_out
                 - p.suppliers_out + p.suppliers_in + p.other_in - p.other_out,
               p.bills_seen, p.refunds_seen, p.receipts_seen, p.suppliers_seen, p.money_back_seen, p.entries_seen, p.card_total, p.upi_total, p.bank_total, p.cheque_total,
               @CardSlip, @UpiSlip
        FROM parts p
        RETURNING id
        """;

    /// <summary>The rows a count's range holds now, to say what came after the count.</summary>
    public static readonly string SeenNow = $"""
        WITH {Parts}
        SELECT bills_seen AS "Bills", refunds_seen AS "Refunds", entries_seen AS "Entries", receipts_seen AS "Receipts",
               suppliers_seen AS "Suppliers", money_back_seen AS "MoneyBack"
        FROM parts
        """;

    /// <summary>Does <c>@from</c>..<c>@to</c> hold a day no closing covers? Closings' ranges never overlap (each starts the day
    /// after the one before), so the days covered can simply be added up.</summary>
    public const string TouchesOpenDay = """
        SELECT COALESCE(sum(LEAST(k.business_day, @to::date) - GREATEST(k.from_day, @from::date) + 1), 0) < (@to::date - @from::date + 1)
        FROM cash.closing cl JOIN cash.count k ON k.id = cl.count_id
        WHERE cl.branch_id = @cf_branch AND k.from_day <= @to::date AND k.business_day >= @from::date
        """;

    /// <summary>The branch's last closing, with its range.</summary>
    public const string LastClosing = """
        SELECT cl.id AS "Id", cl.business_day AS "Day", k.from_day AS "FromDay",
               (SELECT u.full_name FROM core.users u WHERE u.id = cl.created_by) AS "By", cl.created_at AS "At"
        FROM cash.closing cl JOIN cash.count k ON k.id = cl.count_id
        WHERE cl.branch_id = @cf_branch
        ORDER BY cl.business_day DESC LIMIT 1
        """;

    public const string CountColumns = """
        k.id AS "Id", k.business_day AS "BusinessDay", k.count_no::int AS "CountNo",
        k.notes_500 AS "Notes500", k.notes_200 AS "Notes200", k.notes_100 AS "Notes100", k.notes_50 AS "Notes50",
        k.notes_20 AS "Notes20", k.notes_10 AS "Notes10", k.coins AS "Coins", k.counted AS "Counted",
        k.from_day AS "FromDay", k.prev_closing_id AS "PrevClosingId",
        (SELECT pc.business_day FROM cash.closing pc WHERE pc.id = k.prev_closing_id) AS "PrevDay",
        k.opening AS "Opening", k.late AS "Late", k.bills_cash AS "BillsCash", k.refunds_cash AS "RefundsCash",
        k.receipts_in AS "ReceiptsIn", k.receipts_out AS "ReceiptsOut",
        k.suppliers_out AS "SuppliersOut", k.suppliers_in AS "SuppliersIn",
        k.other_in AS "OtherIn", k.other_out AS "OtherOut", k.expected AS "Expected", k.difference AS "Difference",
        k.card_total AS "CardTotal", k.upi_total AS "UpiTotal", k.bank_total AS "BankTotal", k.cheque_total AS "ChequeTotal",
        k.card_slip AS "CardSlip", k.upi_slip AS "UpiSlip",
        k.bills_seen AS "BillsSeen", k.refunds_seen AS "RefundsSeen", k.entries_seen AS "EntriesSeen", k.receipts_seen AS "ReceiptsSeen",
        k.suppliers_seen AS "SuppliersSeen", k.money_back_seen AS "MoneyBackSeen",
        k.created_at AS "CreatedAt", (SELECT u.full_name FROM core.users u WHERE u.id = k.created_by) AS "CreatedBy"
        """;

    public const string ClosingColumns = """
        cl.id AS "Id", cl.business_day AS "BusinessDay", cl.count_id AS "CountId", cl.reason AS "Reason",
        cl.taken_out AS "TakenOut", cl.carried_forward AS "CarriedForward", cl.created_at AS "CreatedAt",
        (SELECT u.full_name FROM core.users u WHERE u.id = cl.created_by) AS "CreatedBy"
        """;

    /// <summary>Made after the first count of its day and before the day's closing: see <see cref="MovementColumns"/>.</summary>
    /// <param name="row">The alias of a table with branch_id, business_day and created_at.</param>
    private static string AfterFirstCount(string row) => $"""
        (EXISTS (SELECT 1 FROM cash.count k WHERE k.branch_id = {row}.branch_id AND k.business_day = {row}.business_day AND k.created_at < {row}.created_at)
         AND NOT EXISTS (SELECT 1 FROM cash.closing cl WHERE cl.branch_id = {row}.branch_id AND cl.business_day = {row}.business_day AND cl.created_at < {row}.created_at))
        """;

    /// <summary>Made after the closing that covers its day: late cash in the next one.</summary>
    /// <param name="row">As in <see cref="AfterFirstCount"/>.</param>
    private static string AfterClosing(string row) => $"""
        EXISTS (SELECT 1 FROM cash.closing cl JOIN cash.count k ON k.id = cl.count_id
                WHERE cl.branch_id = {row}.branch_id AND {row}.business_day BETWEEN k.from_day AND cl.business_day AND cl.created_at < {row}.created_at)
        """;

    /// <summary>
    /// Cash payments to suppliers and cash back from them (D27) of <c>@from</c>..<c>@day</c>. No supplier's name, for anybody: whoever may see purchases opens
    /// the payment. The number is left out of the answer to a count (<see cref="CashQueries"/>).
    /// </summary>
    public static readonly string SupplierCash = $"""
        SELECT * FROM (
        SELECT sp.id AS "Id", FALSE AS "IsMoneyBack", sp.business_day AS "Day", sp.payment_no AS "PaymentNo", CASE WHEN sp.corrects_id IS NULL THEN -sp.amount ELSE sp.amount END AS "Amount",
               sp.created_at AS "CreatedAt", (SELECT u.full_name FROM core.users u WHERE u.id = sp.created_by) AS "CreatedBy",
               {AfterFirstCount("sp")} AS "AfterFirstCount", {AfterClosing("sp")} AS "AfterClosing"
        FROM purchase.payment sp
        WHERE {DrawerSums.BranchSupplierPayments} AND sp.mode = 'CASH' AND sp.business_day BETWEEN @from::date AND @day::date
        UNION ALL
        SELECT mb.id, TRUE, mb.business_day, mb.money_back_no, CASE WHEN mb.corrects_id IS NULL THEN mb.amount ELSE -mb.amount END,
               mb.created_at, (SELECT u.full_name FROM core.users u WHERE u.id = mb.created_by), {AfterFirstCount("mb")}, {AfterClosing("mb")}
        FROM purchase.money_back mb
        WHERE {DrawerSums.BranchMoneyBack} AND mb.mode = 'CASH' AND mb.business_day BETWEEN @from::date AND @day::date) x
        ORDER BY x."CreatedAt", x."Id"
        """;

    /// <summary>
    /// HOW MANY cash payments to suppliers were made and taken back since the last closing's count, up to <c>@day</c>, and those of today;
    /// then the same for cash back from suppliers.
    /// Never an amount: this is read before the count, which is blind (D21). "Since": also a payment made after that count on a day it
    /// covers, because that money too has left the drawer since. Without a closing: from <c>@from</c> on.
    /// </summary>
    public const string SupplierCashSince = """
        SELECT count(*) FILTER (WHERE sp.corrects_id IS NULL AND NOT sp.back AND sp.business_day <= @day::date)::int AS "Paid",
               count(*) FILTER (WHERE sp.corrects_id IS NOT NULL AND NOT sp.back AND sp.business_day <= @day::date)::int AS "TakenBack",
               count(*) FILTER (WHERE sp.corrects_id IS NULL AND NOT sp.back AND sp.business_day > @day::date)::int AS "PaidToday",
               count(*) FILTER (WHERE sp.corrects_id IS NOT NULL AND NOT sp.back AND sp.business_day > @day::date)::int AS "TakenBackToday",
               count(*) FILTER (WHERE sp.corrects_id IS NULL AND sp.back AND sp.business_day <= @day::date)::int AS "MoneyBack",
               count(*) FILTER (WHERE sp.corrects_id IS NOT NULL AND sp.back AND sp.business_day <= @day::date)::int AS "MoneyBackUndone",
               count(*) FILTER (WHERE sp.corrects_id IS NULL AND sp.back AND sp.business_day > @day::date)::int AS "MoneyBackToday",
               count(*) FILTER (WHERE sp.corrects_id IS NOT NULL AND sp.back AND sp.business_day > @day::date)::int AS "MoneyBackUndoneToday"
        FROM (SELECT branch_id, mode, business_day, created_at, corrects_id, FALSE AS back FROM purchase.payment
              UNION ALL
              SELECT branch_id, mode, business_day, created_at, corrects_id, TRUE FROM purchase.money_back) sp
        LEFT JOIN cash.closing cl ON cl.id = @prev::bigint LEFT JOIN cash.count k ON k.id = cl.count_id
        WHERE sp.branch_id = @cf_branch AND sp.mode = 'CASH'
          AND CASE WHEN k.id IS NULL THEN sp.business_day >= @from::date ELSE sp.business_day >= k.from_day AND sp.created_at > k.created_at END
        """;

    /// <summary>
    /// An entry with its marks. "After the first count": a count of its day came before it, and the day's closing did not.
    /// "After closing": its day was closed before it (late cash). Both compare clock_timestamp() values that were taken
    /// under the branch lock (entries FOR SHARE, counts and closings FOR NO KEY UPDATE), so their order is the commit order.
    /// </summary>
    public static readonly string MovementColumns = $"""
        m.id AS "Id", m.business_day AS "BusinessDay", m.direction AS "Direction", m.kind AS "Kind", m.amount AS "Amount",
        m.note AS "Note", m.corrects_id AS "CorrectsId",
        (SELECT c.id FROM cash.movement c WHERE c.corrects_id = m.id) AS "CorrectedById", m.closing_id AS "ClosingId",
        m.created_at AS "CreatedAt", (SELECT u.full_name FROM core.users u WHERE u.id = m.created_by) AS "CreatedBy",
        (m.closing_id IS NULL AND {AfterFirstCount("m")}) AS "AfterFirstCount",
        (m.closing_id IS NULL AND {AfterClosing("m")}) AS "AfterClosing"
        """;

    /// <summary>
    /// One row per day that has a count, with its latest count and its closing (if any). A day covered by a closing of
    /// several days is in that closing's row (FromDay).
    /// </summary>
    public const string DayRows = """
        SELECT k.business_day AS "BusinessDay", k.from_day AS "FromDay",
               (SELECT count(*)::int FROM cash.count a WHERE a.branch_id = k.branch_id AND a.business_day = k.business_day) AS "Counts",
               CASE WHEN k.count_no > 1 THEN (SELECT f.difference FROM cash.count f WHERE f.branch_id = k.branch_id
                                              AND f.business_day = k.business_day AND f.count_no = 1) END AS "FirstDifference",
               k.expected AS "Expected", k.counted AS "Counted", k.difference AS "Difference", k.late AS "Late",
               k.card_slip - k.card_total AS "CardDiff", k.upi_slip - k.upi_total AS "UpiDiff",
               (SELECT count(*)::int
                FROM (SELECT x.created_at FROM cash.movement x
                      WHERE x.branch_id = k.branch_id AND x.closing_id IS NULL AND x.business_day = k.business_day
                      UNION ALL -- cash to a supplier entered once the difference was known is just as worth a look (D27)
                      SELECT x.created_at FROM purchase.payment x
                      WHERE x.branch_id = k.branch_id AND x.mode = 'CASH' AND x.business_day = k.business_day
                      UNION ALL
                      SELECT x.created_at FROM purchase.money_back x
                      WHERE x.branch_id = k.branch_id AND x.mode = 'CASH' AND x.business_day = k.business_day) m
                WHERE m.created_at > (SELECT f.created_at FROM cash.count f WHERE f.branch_id = k.branch_id
                                      AND f.business_day = k.business_day AND f.count_no = 1)
                  AND (cl.id IS NULL OR m.created_at < cl.created_at)) AS "EntriesAfterFirstCount",
               cl.id AS "ClosingId", cl.reason AS "Reason", cl.taken_out AS "TakenOut", cl.carried_forward AS "CarriedForward",
               (SELECT u.full_name FROM core.users u WHERE u.id = cl.created_by) AS "ClosedBy", cl.created_at AS "ClosedAt"
        FROM cash.count k
        LEFT JOIN cash.closing cl ON cl.branch_id = k.branch_id AND cl.business_day = k.business_day
        WHERE k.branch_id = @cf_branch AND k.business_day BETWEEN @from::date AND @to::date
          -- the count the closing used, or the latest one of a day not closed
          AND (k.id = cl.count_id OR (cl.id IS NULL AND k.count_no = (SELECT max(a.count_no) FROM cash.count a
                                                                      WHERE a.branch_id = k.branch_id AND a.business_day = k.business_day)))
        ORDER BY k.business_day DESC
        """;
}
