using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Ledger;

/// <summary>Money received from a customer (D24).</summary>
/// <param name="ReceiptKey">The browser's random key for this receipt: sent again after a lost answer, it answers the stored one.</param>
/// <param name="Bills">What it is for. The rest, or everything when empty, is "on account" and pays the oldest debt first.</param>
/// <param name="KeepAsCredit">The counter confirmed that what is more than owed stays as the customer's credit.</param>
public sealed record ReceiptRequest(
    Guid? ReceiptKey, long? PartyId, string? Mode, decimal? Amount, string? Reference, string? Note,
    IReadOnlyList<ReceiptPartInput?>? Bills, bool? KeepAsCredit);

/// <param name="EntryId">The debt's account row.</param>
/// <param name="Due">What the screen showed as still due: if that moved meanwhile, nothing is saved and the counter looks again.</param>
public sealed record ReceiptPartInput(long? EntryId, decimal? Amount, decimal? Due);

/// <summary>A customer's credit paid back.</summary>
public sealed record PayBackRequest(Guid? ReceiptKey, long? PartyId, string? Mode, decimal? Amount, string? Reference, string? Note);

/// <summary>The exact opposite of a receipt, with its own number. Only the note is the user's.</summary>
public sealed record CorrectReceiptRequest(Guid? ReceiptKey, string? Note);

/// <param name="Owes">True: the customer owes this; false: the shop holds an advance of theirs.</param>
/// <param name="Cash">An advance: how much of it the shop took in cash, 0 included. Nothing for a debt.</param>
public sealed record OpeningRequest(bool? Owes, decimal? Amount, DateOnly? Since, string? Note, decimal? Cash = null);

public sealed record CorrectOpeningRequest(string? Note);

/// <param name="Kind">RECEIPT or PAID_BACK, also for the correction of one.</param>
/// <param name="CorrectsNo">Set: this receipt only takes that one back.</param>
/// <param name="CorrectedByNo">Set: this receipt was taken back by that one.</param>
/// <param name="BalanceAfter">The customer's balance right after this receipt: what it prints, today and in a year.</param>
/// <param name="Seller">The shop as it was then.</param>
/// <param name="Copies">How often its print was opened (migration 129).</param>
public sealed record ReceiptDto(
    long Id, string ReceiptNo, DateOnly ReceiptDate, string Kind, string Direction, long PartyId, string PartyName, string? PartyPhone,
    string Mode, decimal Amount, string? Reference, string? Note, long? CorrectsId, string? CorrectsNo, long? CorrectedById,
    string? CorrectedByNo, decimal BalanceAfter, IReadOnlyList<ReceiptPart> Parts, InvoiceSeller Seller,
    DateTimeOffset CreatedAt, string CreatedBy, int Copies);

/// <summary>Answer of <c>POST api/receipts/{id}/print</c>.</summary>
/// <param name="CopyNo">1 = the original; 2 and up = reprints, and the paper says so.</param>
public sealed record ReceiptPrintResponse(int CopyNo, DateTimeOffset PrintedAt, string PrintedBy, ReceiptDto Receipt);

/// <param name="DocNo">The bill's number; null for an opening balance.</param>
public sealed record ReceiptPart(long EntryId, string Kind, string? DocNo, DateOnly Since, decimal Amount);

/// <param name="AlreadySaved">This key was saved before: nothing was written now, and this is the stored receipt.</param>
/// <param name="Different">With <paramref name="AlreadySaved"/>: the stored receipt is not what was sent now (the screen says so).</param>
public sealed record ReceiptResponse(ReceiptDto Receipt, bool AlreadySaved, bool Different);

/// <summary>A bill with a rest on udhaar, as it stands now: for its print and for the void.</summary>
/// <param name="Rest">What went on the account when it was posted.</param>
/// <param name="Received">Paid of it since, or by credit the customer had.</param>
/// <param name="Balance">The customer's whole balance now.</param>
/// <param name="BalanceAfterVoid">What it would be if this bill were voided: below 0, the money received for it stays as credit.</param>
public sealed record BillOnAccount(decimal Rest, decimal Received, decimal Due, decimal Balance, decimal BalanceAfterVoid, DateOnly AsOf);
