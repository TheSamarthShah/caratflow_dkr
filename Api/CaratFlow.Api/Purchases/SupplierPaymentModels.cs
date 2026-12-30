using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Purchases;

// Payments to suppliers and opening balances (D27 step 2, migration 134).

// ---- requests ------------------------------------------------------------------------------------------------------------

/// <param name="SaveKey">The browser's random key for this payment: sent again after a lost answer, it answers the stored one.</param>
/// <param name="ChequeDate">The date written on a cheque; nothing for another mode.</param>
/// <param name="Bills">What it is for. The rest, or everything when empty, is on account and pays what is due first.</param>
/// <param name="Advance">What is more than owed, as the screen showed it when it asked once more. Another sum: asked again.</param>
/// <param name="CashDayTotal">Cash to this supplier today with this payment, as the screen showed it with the warning. Another sum: warned again.</param>
public sealed record SupplierPaymentRequest(
    Guid? SaveKey, long? SupplierId, string? Mode, decimal? Amount, string? Reference, DateOnly? ChequeDate, string? Note,
    IReadOnlyList<SupplierPartInput?>? Bills, decimal? Advance, decimal? CashDayTotal);

/// <param name="EntryId">The debt's account row.</param>
/// <param name="Due">What the screen showed as still due: if that moved meanwhile, nothing is saved.</param>
public sealed record SupplierPartInput(long? EntryId, decimal? Amount, decimal? Due);

/// <summary>The exact opposite of a payment. Only the reason is the user's.</summary>
public sealed record SupplierCorrectRequest(Guid? SaveKey, string? Note);

/// <param name="Show">DAYS: paid on the days asked for. CHEQUES: cheques dated today or later that were not taken back, whatever the day.</param>
public sealed record SupplierPaymentListRequest(string? Show, DateOnly? From, DateOnly? To, string? Mode, long? SupplierId);

/// <param name="WeOwe">True: the shop owed this; false: it had paid the supplier ahead.</param>
/// <param name="StoodOn">The day the balance stood at.</param>
public sealed record SupplierOpeningRequest(Guid? SaveKey, bool? WeOwe, decimal? Amount, DateOnly? StoodOn, DateOnly? PayBy, string? Note);

// ---- answers -------------------------------------------------------------------------------------------------------------

/// <param name="CashDayTotal">Set on a cash payment: what the supplier got in cash that day in all branches, by then.</param>
/// <param name="CorrectsNo">Set: this row only takes that payment back.</param>
/// <param name="CorrectedByNo">Set: this payment was taken back by that one.</param>
/// <param name="BalanceAfter">What the shop owed right after it: the voucher prints this, today and in a year. Below 0: an advance.</param>
/// <param name="Seller">The shop as it was then.</param>
/// <param name="Copies">How often its print was opened.</param>
public sealed record SupplierPaymentDto(
    long Id, string PaymentNo, DateOnly Day, long SupplierId, string SupplierName, string? SupplierGstin, string? SupplierPhone, string Mode, decimal Amount,
    string? Reference, DateOnly? ChequeDate, string? Note, decimal? CashDayTotal, long? CorrectsId, string? CorrectsNo, long? CorrectedById, string? CorrectedByNo,
    decimal BalanceAfter, IReadOnlyList<SupplierPaymentPart> Parts, InvoiceSeller Seller, DateTimeOffset CreatedAt, string CreatedBy, int Copies);

/// <param name="DocNo">Our number of the bill; or of money they gave back; null for an opening balance.</param>
public sealed record SupplierPaymentPart(long EntryId, string Kind, string? DocNo, string? SupplierBillNo, decimal Amount);

/// <param name="AlreadySaved">This key was saved before: nothing was written now, and this is the stored payment.</param>
/// <param name="Different">With <paramref name="AlreadySaved"/>: the stored payment is not what was sent now.</param>
public sealed record SupplierPaymentResponse(SupplierPaymentDto Payment, bool AlreadySaved, bool Different);

/// <param name="CopyNo">1 = the original; 2 and up = reprints, and the paper says so.</param>
public sealed record SupplierPaymentPrint(int CopyNo, DateTimeOffset PrintedAt, string PrintedBy, SupplierPaymentDto Payment);

public sealed class SupplierPaymentRow
{
    public long Id { get; set; }
    public DateOnly Day { get; set; }
    public string PaymentNo { get; set; } = "";
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public string Mode { get; set; } = "";
    public string? Reference { get; set; }
    public DateOnly? ChequeDate { get; set; }
    /// <summary>Below 0: this row takes a payment back.</summary>
    public decimal Amount { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? CorrectsNo { get; set; }
    public string? CorrectedByNo { get; set; }
}

/// <summary>Money a supplier gave back (step 3), on the same days: it stands on the same bank statement, but is in none of the sums above it.</summary>
public sealed class MoneyBackRow
{
    public long Id { get; set; }
    public DateOnly Day { get; set; }
    public string MoneyBackNo { get; set; } = "";
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public string Mode { get; set; } = "";
    public string? Reference { get; set; }
    public DateOnly? ChequeDate { get; set; }
    /// <summary>Below 0: this row takes one back.</summary>
    public decimal Amount { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? CorrectsNo { get; set; }
    public string? CorrectedByNo { get; set; }
}

/// <summary>One mode's payments of the list. A payment and its correction on another day are each in the sums of their own day.</summary>
public sealed record SupplierModeSum(string Mode, int Payments, decimal Paid, decimal TakenBack);

public sealed record SupplierPaymentList(DateOnly Today, DateOnly From, DateOnly To, IReadOnlyList<SupplierPaymentRow> Rows, IReadOnlyList<SupplierModeSum> Sums,
    IReadOnlyList<MoneyBackRow> MoneyBack);
