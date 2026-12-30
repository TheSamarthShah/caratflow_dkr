using CaratFlow.Api.Purchases;
using CaratFlow.Api.Sales.Invoices;

namespace CaratFlow.Api.Summary;

/// <summary>
/// What <c>summary.day_summary.content</c> stores: numbers, ids, bill numbers and staff names. Never a sentence (the page and
/// the message make those from <see cref="SummaryLines"/>), and never a customer's name, phone or PAN, nor a reason somebody
/// typed: this row can't be changed, and a reason may name a customer. The page reads a void's reason from the bill.
/// </summary>
/// <param name="Previous">What became of the message before this one, when it did not simply arrive.</param>
/// <param name="Late">What is dated an earlier day but was in no summary yet. Null: nothing.</param>
public sealed record SummaryContent(
    decimal DiscountLimit, SummaryPrevious? Previous, SummaryDayCash Cash, SummaryBlock Day, SummaryBlock? Late,
    SummaryOldGoldOpen? OldGoldOpen = null, SummaryPurchasesOpen? PurchasesOpen = null,
    SummarySuppliersOpen? SuppliersOpen = null, SummaryReturnsOpen? ReturnsOpen = null)
{
    /// <summary>Goes up when the shape changes; an old row keeps its number, so the reader can tell.</summary>
    /// <remarks>2: customers' accounts (D24). A row of version 1 has none of those fields: they are null, and nothing is said of them.
    /// 3: the old gold book (D22), null in rows before it. 4: old gold sent out, melted, sold or used.
    /// 5: purchases (D27). 6: payments to suppliers and what is due to them (D27, step 2).
    /// 7: goods returned to suppliers, their credit notes and money back (D27, step 3).</remarks>
    public const short Version = 7;
}

/// <param name="State">GIVEN_UP, UNKNOWN, WAITING, or MISSED: no message was made, because the server was off too long.</param>
public sealed record SummaryPrevious(DateOnly Day, string State);

/// <summary>The old gold book at the moment of writing (D22).</summary>
/// <param name="Waiting">Packets nobody has weighed a second time yet.</param>
/// <param name="StillMissing">Marked missing on an earlier day and not found since.</param>
/// <param name="LongOut">Batches sent out <see cref="LongOutDays"/> days ago or more, with no result yet (from version 4).</param>
public sealed record SummaryOldGoldOpen(int Waiting, string? OldestNo, DateOnly? OldestDay, int StillMissing, int LongOut = 0, string? LongOutNo = null)
{
    public const int LongOutDays = 7;
}

/// <summary>Old gold that left the safe, or what became of it.</summary>
/// <param name="Kind">SENT, MELTED, SOLD, BACK, USED.</param>
/// <param name="Id">The batch; for USED the packet.</param>
/// <param name="Fine">Fine grams by the second weighings.</param>
/// <param name="Back">MELTED: fine grams in the bar.</param>
/// <param name="Amount">SOLD: the price. USED: what the shop gave for it.</param>
public sealed record SummaryGoldMove(string Kind, long Id, string No, int Packets, decimal Fine, decimal? Back, decimal? Amount, string? By);

/// <summary>A second weighing above the shop's limit, or a packet not found.</summary>
/// <param name="Difference">Weighed minus bill, in rupees: below 0 the shop paid for more than it got.</param>
public sealed record SummaryWeighing(long LotId, string No, bool Found, decimal Difference, string? TakenBy, string? By);

/// <param name="Moved">Cash came in or went out on the day, so there was something to close.</param>
/// <param name="CountedDifference">Counted but not closed: the last count's difference.</param>
public sealed record SummaryDayCash(bool Moved, decimal? CountedDifference);

/// <summary>One set of documents summed up: the day's own, or the late ones. The same code makes both.</summary>
/// <param name="From">The days the documents are dated (one day for the day's own).</param>
/// <param name="Bills">Bills that are sales: not those voided in this same block.</param>
/// <param name="Received">Payments of every bill of the block, also a voided one: the money did come in.</param>
/// <param name="Refunded">What the block's voids paid back.</param>
public sealed record SummaryBlock(
    DateOnly From, DateOnly To, int Bills, decimal Net, IReadOnlyList<MetalWeight> Sold,
    IReadOnlyList<ModeTotal> Received, IReadOnlyList<ModeTotal> Refunded, IReadOnlyList<SummaryVoid> Voids,
    IReadOnlyList<SummaryClosing> Closings, IReadOnlyList<MetalWeight> OldGold, IReadOnlyList<SummaryDiscount> Discounts,
    int Estimates, int EstimatesNeverBilled, IReadOnlyList<SummaryCount> Counts,
    // From version 2 (D24): null in a row of version 1. System.Text.Json leaves a missing constructor parameter at its default.
    SummaryUdhaar? Udhaar = null,
    // From version 3 (D22).
    IReadOnlyList<SummaryWeighing>? Weighings = null,
    // From version 4 (D22, step 2).
    IReadOnlyList<SummaryGoldMove>? GoldMoves = null,
    // From version 5 (D27).
    SummaryPurchases? Purchases = null,
    // From version 6 (D27, step 2).
    SummarySuppliers? Suppliers = null,
    // From version 7 (D27, step 3).
    SummaryReturns? Returns = null);

/// <summary>Goods that went back to suppliers and what came for them. Never a supplier's name or a typed reason: the numbers lead there.</summary>
/// <param name="MoneyBack">Per mode, also one taken back later: it did come.</param>
/// <param name="Corrected">Money back that was taken back.</param>
public sealed record SummaryReturns(
    IReadOnlyList<SummaryReturn> Returns, IReadOnlyList<SummaryCreditNote> CreditNotes, IReadOnlyList<ModeTotal> MoneyBack, IReadOnlyList<SummaryReceipt> Corrected);

/// <param name="CorrectsNo">Set: this one takes that return back, and the figures are its.</param>
/// <param name="Pieces">Sent back, with their weight off the scales. Pieces claimed as never received are apart, in <paramref name="Missing"/>.</param>
/// <param name="Less">Grams the scales showed less than the tags or the bill, over the lines beyond the limit; <paramref name="More"/>: more.</param>
/// <param name="BelowShare">What the supplier gave less than the pieces' share of their bills.</param>
public sealed record SummaryReturn(
    long Id, string No, string? CorrectsNo, int Pieces, decimal Weight, decimal Amount, int Missing, decimal MissingWeight, decimal MissingAmount,
    decimal Less, decimal More, decimal BelowShare, string? By);

/// <param name="Differs">The supplier's taxable amount or GST is not ours.</param>
/// <param name="Ours">The return's total.</param>
public sealed record SummaryCreditNote(long ReturnId, string No, bool Withdrawn, decimal Amount, bool Differs, decimal Ours, string? By);

/// <summary>Returns that have waited <see cref="CreditNoteRule.RemindAfterDays"/> days or more for a credit note, at the moment of writing.</summary>
public sealed record SummaryReturnsOpen(int Waiting, decimal Amount, DateOnly? OldestDay);

/// <summary>Money to and from suppliers. Never a supplier's name: the voucher's number leads to it.</summary>
/// <param name="Paid">Payments per mode, also one taken back later: it was given.</param>
/// <param name="Cash">Every CASH payment, because cash is what leaves no trace at a bank.</param>
/// <param name="CashLimit">The day limit the warning used then (section 36(4)); it may change one day, this row does not.</param>
/// <param name="Corrected">Every payment taken back, whatever its mode.</param>
/// <param name="Owed">Opening balances entered: what the shop owed before.</param>
/// <param name="Advances">Opening balances entered: what it had paid ahead.</param>
public sealed record SummarySuppliers(
    IReadOnlyList<ModeTotal> Paid, IReadOnlyList<SummarySupplierCash> Cash, decimal CashLimit, IReadOnlyList<SummaryReceipt> Corrected,
    int Openings, decimal Owed, decimal Advances, IReadOnlyList<SummaryOpening> OpeningsCorrected);

/// <param name="DayTotal">Cash to the same supplier that day in all branches, by then. Above the limit: said on the line.</param>
public sealed record SummarySupplierCash(long Id, string No, decimal Amount, decimal DayTotal, string? By);

/// <summary>What this branch must pay, at the moment of writing (D27).</summary>
/// <param name="Cheques">Cheques given and not taken back that are dated on the day or in the seven days after it.</param>
/// <param name="Soon">Debts to pay by the day itself or in the seven days after it.</param>
public sealed record SummarySuppliersOpen(int Cheques, decimal ChequeAmount, int Overdue, decimal OverdueAmount, int Soon, decimal SoonAmount);

/// <summary>Suppliers' bills entered. Never a supplier's name or a typed reason: the link leads to them.</summary>
/// <param name="Bills">Without those cancelled in this same block.</param>
public sealed record SummaryPurchases(int Bills, decimal Amount, IReadOnlyList<SummaryPurchaseEvent> Attention);

/// <param name="Kind">CANCELLED, or LINE_CLOSED: pieces on the bill that never got a tag.</param>
public sealed record SummaryPurchaseEvent(string Kind, long BillId, string No, int Pieces, decimal Weight, decimal Amount, string? By);

/// <summary>Purchases at the moment of writing (D27).</summary>
/// <param name="Waiting">Bills entered <see cref="WaitingDays"/> days ago or more that still have pieces without a tag.</param>
/// <param name="TagsWithoutBill">Pieces tagged without a bill since the summary before; 0 for a branch that never entered one.</param>
/// <param name="LastTagId">Where the next summary goes on counting: ids, because no clock is needed for them.</param>
public sealed record SummaryPurchasesOpen(int Waiting, string? OldestNo, int TagsWithoutBill, long LastTagId)
{
    public const int WaitingDays = 7;
}

/// <summary>Customers' accounts. Never a customer's name: the receipt's number leads to it.</summary>
/// <param name="Bills">Bills that are sales and put a rest on udhaar, and how much.</param>
/// <param name="Received">Receipts per mode, also one corrected later: the money did come in.</param>
/// <param name="Attention">Credit paid back, and every correction: money that left, or was never there.</param>
/// <param name="Owed">Opening balances entered: what customers owed before.</param>
/// <param name="Advances">Opening balances entered: what the shop held for customers.</param>
/// <param name="OpeningsCorrected">Opening balances taken back.</param>
public sealed record SummaryUdhaar(
    int Bills, decimal Amount, IReadOnlyList<ModeTotal> Received, IReadOnlyList<SummaryReceipt> Attention,
    int Openings, decimal Owed, decimal Advances, IReadOnlyList<SummaryOpening> OpeningsCorrected);

/// <param name="CorrectsNo">Null: credit paid back. Else the receipt this one took back.</param>
public sealed record SummaryReceipt(long Id, string No, string Mode, decimal Amount, string? CorrectsNo, string? By);

/// <param name="Amount">What was taken back: above 0 the customer no longer owes it, below 0 it was their advance.</param>
public sealed record SummaryOpening(decimal Amount, string? By);

/// <param name="Weight">Net weight in grams.</param>
/// <param name="Amount">Old gold: what the shop gave for it. Sold pieces: 0 (the bills' amount says it).</param>
public sealed record MetalWeight(string Metal, decimal Weight, decimal Amount);

public sealed record SummaryVoid(long BillId, string BillNo, DateOnly BillDate, decimal Net, string? By);

public sealed record SummaryClosing(DateOnly Day, DateOnly FromDay, decimal Difference, int Counts, decimal? FirstDifference, decimal Late, string? By);

public sealed record SummaryDiscount(long BillId, string BillNo, decimal Amount, string? By);

/// <param name="Missing">Pieces the closed count did not find.</param>
public sealed record SummaryCount(long Id, bool Cancelled, int Missing, decimal MissingWeight, string? By);
