using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Ledger;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>What a row of <c>purchase.account_entry</c> is (migrations 132, 134 and 135, D27).</summary>
public static class SupplierEntryKinds
{
    public const string Bill = "BILL", BillCancel = "BILL_CANCEL", Payment = "PAYMENT", Opening = "OPENING", Return = "RETURN", MoneyBack = "MONEY_BACK";
}

/// <summary>
/// Section 36(4) of the Income-tax Act 2025 (before it section 40A(3)): cash above this sum to one person in one day is no expense for
/// tax. OPEN QUESTION FOR THE CA (D27): does it hold for goods as we read it, is "above" right (10,000 itself is allowed), and which
/// exceptions (rule 6DD before) does a jeweller have? So the shop is warned and never refused. The ONE place this sum is written.
/// </summary>
public static class SupplierCashRule
{
    public const decimal DayLimit = 10_000m;
    public static bool IsAbove(decimal cashOfDay) => cashOfDay > DayLimit;
}

/// <summary>
/// The date written on a cheque: a bank takes a cheque for three months from it, and more than a year ahead is a slip of the finger.
/// The same limits as <c>ck_supplier_payment_cheque_date</c> in migration 134.
/// </summary>
public static class ChequeDates
{
    public static DateOnly Earliest(DateOnly today) => today.AddMonths(-3);
    public static DateOnly Latest(DateOnly today) => today.AddYears(1);
}

/// <summary>One row of a supplier's account with the document behind it.</summary>
public sealed class SupplierEntry
{
    public long Id { get; set; }
    public long SupplierId { get; set; }
    public long BranchId { get; set; }
    public string BranchName { get; set; } = "";
    public DateOnly BusinessDay { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>+ the shop owes more, - less.</summary>
    public decimal Amount { get; set; }
    public long? BillId { get; set; }
    public long? PaymentId { get; set; }
    public long? ReturnId { get; set; }
    public long? MoneyBackId { get; set; }
    /// <summary>The row this one takes back. For a cancelled bill it is found through the bill: 132 stored no link.</summary>
    public long? CorrectsId { get; set; }
    public string? DocNo { get; set; }
    public string? SupplierBillNo { get; set; }
    public DateOnly? PayBy { get; set; }
    public string? Mode { get; set; }
    public string? Reference { get; set; }
    public DateOnly? ChequeDate { get; set; }
    public DateOnly? StoodOn { get; set; }
    public string? Note { get; set; }
}

/// <summary>One supplier's rows, and what their payments and returns are for. The money is named by its ACCOUNT ROW: a payment and a return may have the same id.</summary>
public sealed class SupplierRows(IReadOnlyList<SupplierEntry> rows, IReadOnlyList<NamedMoney> named)
{
    public IReadOnlyList<SupplierEntry> Rows { get; } = rows;
    public IReadOnlySet<long> TakenBack { get; } = rows.Where(r => r.CorrectsId is not null).Select(r => r.CorrectsId!.Value).ToHashSet();
    /// <summary>The valid opening balance, if any.</summary>
    public SupplierEntry? Opening => Rows.FirstOrDefault(r => r is { Kind: SupplierEntryKinds.Opening, CorrectsId: null } && !TakenBack.Contains(r.Id));

    /// <summary>
    /// Which debts are paid: <see cref="AccountSettler"/>, the same code as a customer's account, with the roles swapped. Money on account
    /// goes to the earliest day to pay by; a debt without one comes last, in the order it was entered. A return is money for the bills its
    /// pieces came from. Money the supplier gave back uses up the advance; if that advance was a return taken back since, it is a debt again.
    /// </summary>
    public AccountState Settle() => AccountSettler.Settle(Rows.Select(r => new EntryRow
    {
        Id = r.Id, BranchId = r.BranchId, BusinessDay = r.BusinessDay, Amount = r.Amount, ReceiptId = r.PaymentId is null && r.ReturnId is null ? null : r.Id, CorrectsId = r.CorrectsId, DocNo = r.DocNo,
        DueOn = r.PayBy ?? DateOnly.MaxValue,
        Kind = r.Kind switch
        {
            SupplierEntryKinds.Payment or SupplierEntryKinds.Return => EntryKinds.Receipt,
            SupplierEntryKinds.MoneyBack => EntryKinds.PaidBack,
            SupplierEntryKinds.BillCancel => EntryKinds.BillVoid,
            SupplierEntryKinds.Opening => EntryKinds.Opening,
            _ => EntryKinds.Bill,
        },
    }).ToList(), named);

    /// <summary>
    /// Cash the supplier has given back of the advance they hold now, on all days: one transaction for section 186 (a question for the CA,
    /// D27). It starts again once the account was at 0 or above.
    /// </summary>
    public decimal CashBackOfThisAdvance()
    {
        var (balance, cash) = (0m, 0m);
        foreach (var r in Rows.Where(r => r.CorrectsId is null && !TakenBack.Contains(r.Id)))
        {
            balance += r.Amount;
            if (r is { Kind: SupplierEntryKinds.MoneyBack, Mode: Sales.Billing.PaymentModes.Cash }) cash += r.Amount;
            if (balance >= 0) cash = 0;
        }
        return cash;
    }

    /// <summary>What is still due, over ALL branches: a payment made at another branch pays this one's bill too.</summary>
    /// <param name="branchId">The branch that asks: only its own bills can be opened (D2).</param>
    /// <param name="only">Cut to the debts of this branch, AFTER settling.</param>
    public IReadOnlyList<SupplierDebt> OpenDebts(long branchId, long? only = null)
    {
        var byId = Rows.ToDictionary(r => r.Id);
        return Settle().Open.Where(d => only is null || d.Entry.BranchId == only).Select(d =>
        {
            var r = byId[d.Entry.Id];
            return new SupplierDebt(r.Id, r.Kind, r.DocNo, r.BranchId == branchId ? r.BillId : null, r.SupplierBillNo, r.BranchName, r.PayBy, r.Amount, d.Due);
        }).ToList();
    }
}

/// <summary>
/// The SQL of <c>purchase.account_entry</c>. An account is one supplier's in EVERY branch, as a customer's (D24); callers decide what they
/// show of another branch's documents.
/// </summary>
public static class SupplierAccounts
{
    public static Task<decimal> BalanceAsync(long supplierId, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        conn.ExecuteScalarAsync<decimal>(new CommandDefinition(
            "SELECT COALESCE(sum(amount), 0) FROM purchase.account_entry WHERE supplier_id = @supplierId", new { supplierId }, tx, cancellationToken: ct));

    /// <summary>
    /// Cash given to this supplier on one Indian day, all branches, without payments taken back by now. The guard of migration 134 works
    /// out the same sum when it stores a payment; this one only lets the shop be warned before.
    /// </summary>
    public static Task<decimal> CashOfDayAsync(long supplierId, DateOnly day, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        conn.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT COALESCE(sum(p.amount), 0) FROM purchase.payment p
            WHERE p.supplier_id = @supplierId AND p.business_day = @day AND p.mode = 'CASH' AND p.corrects_id IS NULL
              AND NOT EXISTS (SELECT 1 FROM purchase.payment c WHERE c.corrects_id = p.id)
            """, new { supplierId, day }, tx, cancellationToken: ct));

    /// <summary>All rows and named money of these suppliers: two queries, however many suppliers.</summary>
    public static async Task<IReadOnlyDictionary<long, SupplierRows>> ReadAsync(
        IReadOnlyCollection<long> supplierIds, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        if (supplierIds.Count == 0) return new Dictionary<long, SupplierRows>();
        var parameters = new { Suppliers = supplierIds.ToArray() };
        var rows = await conn.QueryAsync<SupplierEntry>(new CommandDefinition("""
            SELECT e.id AS "Id", e.supplier_id AS "SupplierId", e.branch_id AS "BranchId", r.name AS "BranchName", e.business_day AS "BusinessDay",
                   e.kind AS "Kind", e.amount AS "Amount", e.bill_id AS "BillId", e.payment_id AS "PaymentId", e.return_id AS "ReturnId",
                   e.money_back_id AS "MoneyBackId", COALESCE(e.corrects_id, x.id) AS "CorrectsId", COALESCE(b.bill_no, p.payment_no, g.return_no, m.money_back_no) AS "DocNo", b.supplier_bill_no AS "SupplierBillNo", COALESCE(b.pay_by, o.pay_by) AS "PayBy",
                   COALESCE(p.mode, m.mode) AS "Mode", COALESCE(p.reference, m.reference) AS "Reference", COALESCE(p.cheque_date, m.cheque_date) AS "ChequeDate",
                   o.stood_on AS "StoodOn", COALESCE(p.note, o.note, g.note, m.note) AS "Note"
            FROM purchase.account_entry e
            JOIN core.branches r ON r.id = e.branch_id
            LEFT JOIN purchase.bill b ON b.id = e.bill_id
            LEFT JOIN purchase.payment p ON p.id = e.payment_id
            LEFT JOIN purchase.opening o ON o.id = e.opening_id
            LEFT JOIN purchase.goods_return g ON g.id = e.return_id
            LEFT JOIN purchase.money_back m ON m.id = e.money_back_id
            LEFT JOIN purchase.account_entry x ON e.kind = 'BILL_CANCEL' AND x.bill_id = e.bill_id AND x.kind = 'BILL'
            WHERE e.supplier_id = ANY(@Suppliers)
            ORDER BY e.supplier_id, e.id
            """, parameters, tx, cancellationToken: ct));
        var named = await conn.QueryAsync<(long SupplierId, long MoneyRow, long EntryId, decimal Amount)>(new CommandDefinition("""
            SELECT m.supplier_id, m.id, b.entry_id, b.amount
            FROM purchase.account_entry m JOIN purchase.payment_bill b ON b.payment_id = m.payment_id
            WHERE m.supplier_id = ANY(@Suppliers)
            UNION ALL
            SELECT m.supplier_id, m.id, d.id, sum(x.goods_amount + x.gst_amount)
            FROM purchase.account_entry m
            JOIN purchase.goods_return_line x ON x.return_id = m.return_id
            JOIN purchase.account_entry d ON d.bill_id = x.bill_id AND d.kind = 'BILL'
            WHERE m.supplier_id = ANY(@Suppliers)
            GROUP BY m.supplier_id, m.id, d.id
            """, parameters, tx, cancellationToken: ct));
        var namedOf = named.ToLookup(n => n.SupplierId, n => new NamedMoney(n.MoneyRow, n.EntryId, n.Amount));
        return rows.GroupBy(r => r.SupplierId).ToDictionary(g => g.Key, g => new SupplierRows(g.ToList(), namedOf[g.Key].ToList()));
    }

    public static async Task<SupplierRows> ReadOneAsync(long supplierId, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        (await ReadAsync([supplierId], conn, tx, ct)).GetValueOrDefault(supplierId) ?? new SupplierRows([], []);
}
