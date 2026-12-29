namespace CaratFlow.Api.Ledger;

/// <summary>What a row of <c>ledger.account_entry</c> is (migration 124, D24).</summary>
public static class EntryKinds
{
    /// <summary>What the customer owed, or had as an advance, before CaratFlow.</summary>
    public const string Opening = "OPENING";
    public const string Bill = "BILL";
    public const string BillVoid = "BILL_VOID";
    public const string Receipt = "RECEIPT";
    public const string PaidBack = "PAID_BACK";

    public static readonly string[] All = [Opening, Bill, BillVoid, Receipt, PaidBack];
}

/// <summary>One row of a customer's account as the database holds it, with the document behind it.</summary>
public sealed class EntryRow
{
    public long Id { get; set; }
    public long PartyId { get; set; }
    public long BranchId { get; set; }
    public string BranchName { get; set; } = "";
    public DateOnly BusinessDay { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>+ the customer owes more, - less.</summary>
    public decimal Amount { get; set; }
    public long? InvoiceId { get; set; }
    public long? ReceiptId { get; set; }
    public long? CorrectsId { get; set; }
    public DateOnly? OwedSince { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>Number of the bill or receipt; null for an opening balance.</summary>
    public string? DocNo { get; set; }
    /// <summary>A receipt's payment mode.</summary>
    public string? Mode { get; set; }
    /// <summary>An opening ADVANCE: how much of it the shop took in cash (migration 129). 0 on every other row.</summary>
    public decimal CashPart { get; set; }
    /// <summary>BILL: cash paid at the counter when it was posted. 0 where the reader did not ask for it.</summary>
    public decimal CounterCash { get; set; }

    /// <summary>The age of a debt: an opening balance is as old as the shop says, a bill as its date.</summary>
    public DateOnly Since => OwedSince ?? BusinessDay;

    /// <summary>
    /// Only in a SUPPLIER's account (D27): the day a debt must be paid by, which decides what money "on account" pays first. Null on
    /// every customer's row: customers' debts go by their age.
    /// </summary>
    public DateOnly? DueOn { get; set; }
    /// <summary>The place in that order; equal ones go by their row.</summary>
    public DateOnly PaidInOrderOf => DueOn ?? Since;
}

/// <summary>Part of a receipt given for one debt (<c>ledger.receipt_bill</c>).</summary>
public sealed record NamedMoney(long ReceiptId, long EntryId, decimal Amount);

/// <summary>One debt that still stands (not voided, not corrected).</summary>
/// <param name="Due">Still to be paid.</param>
/// <param name="Cash">Cash paid for it so far, on all days together: at the counter, on receipts, and credit that came as cash (section 186).</param>
public sealed record DebtState(EntryRow Entry, decimal Due, decimal Cash);

/// <param name="Balance">Always the plain sum of the rows. Below 0 the shop owes the customer.</param>
public sealed record AccountState(decimal Balance, IReadOnlyList<DebtState> Debts)
{
    /// <summary>Debts with something still to pay, in the order money "on account" pays them.</summary>
    public IEnumerable<DebtState> Open => Debts.Where(d => d.Due > 0);
}

/// <summary>The customer's row, read under its lock.</summary>
public sealed record LockedParty(
    long Id, long? BranchId, string Name, string? Phone, bool IsActive, bool IsCustomer, decimal CreditLimitInr);

// ---- answers ---------------------------------------------------------------------------------------------------------

/// <summary>What the bill screen shows once a customer is picked.</summary>
public sealed record AccountBrief(
    long PartyId, decimal Balance, decimal CreditLimit, DateOnly? OwesSince, IReadOnlyList<SamePhoneParty> SamePhone);

/// <summary>Another customer record with the same phone: it has its own limit, so the shop is warned (never refused).</summary>
/// <param name="Name">Null when the record belongs to another branch (D2): only what it owes is told.</param>
public sealed record SamePhoneParty(string? Name, string? PartyCode, decimal Balance);

/// <summary>A customer's whole account, of every branch of the shop (D24: a deliberate exception to D2).</summary>
/// <param name="SupplierBalance">The same party as a supplier (D27): above 0 the shop owes them. Beside, never netted. Null: nothing there, or the caller may not see purchases.</param>
public sealed record AccountDto(
    long PartyId, string PartyCode, string Name, string? Phone, string? Address, decimal CreditLimit, decimal Balance, DateOnly Today,
    IReadOnlyList<AccountLine> Lines, IReadOnlyList<OpenDebt> Open, IReadOnlyList<SamePhoneParty> SamePhone, decimal? SupplierBalance);

/// <param name="Balance">The running balance after this row.</param>
/// <param name="CashPart">An opening advance: how much of it came in cash. 0 on every other row.</param>
/// <param name="InvoiceId">Only of the signed-in branch: another branch's bill can't be opened (D2).</param>
/// <param name="ReceiptId">Only of the signed-in branch, as <paramref name="InvoiceId"/>.</param>
public sealed record AccountLine(
    long Id, DateOnly Day, string Kind, string? DocNo, string? Mode, string BranchName, decimal Amount, decimal Balance,
    long? InvoiceId, long? ReceiptId, long? CorrectsId, long? CorrectedById, DateOnly? OwedSince, string? Note,
    DateTimeOffset CreatedAt, string CreatedBy, decimal CashPart);

/// <param name="Id">The account row: what a receipt names.</param>
public sealed record OpenDebt(long Id, string Kind, string? DocNo, string BranchName, DateOnly Since, int Days, decimal Amount, decimal Due);
