namespace CaratFlow.Api.Cash;

// Day close (D21, migration 120). Read models are classes with setters, as Dapper fills them column by column.

public static class CashKinds
{
    public const string Opening = "OPENING", Added = "ADDED", Bank = "BANK", Expense = "EXPENSE", Owner = "OWNER", Other = "OTHER";
    public const string In = "IN", Out = "OUT";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Opening, Added, Bank, Expense, Owner, Other };

    /// <summary>Taken to the bank or by the owner: <c>cash.takeOut</c>, checked again by the database.</summary>
    public static bool IsTakeOut(string kind) => kind is Bank or Owner;

    /// <summary>The direction a NEW entry of this kind goes; null: either (OTHER). A correction goes the other way.</summary>
    public static string? DirectionOf(string kind) => kind switch
    {
        Opening or Added => In,
        Bank or Expense or Owner => Out,
        _ => null,
    };

    /// <summary>Money added, an expense, "other" and every correction say why.</summary>
    public static bool NeedsNote(string kind) => kind is Added or Expense or Other;
}

public static class CashSettings
{
    /// <summary>Set with <c>client set-cash-limit</c>; seeded as 100. Missing or broken: 0, so every difference needs a reason.</summary>
    public const string DifferenceLimitKey = "cash_difference_limit";
    public const decimal MaxLimit = 100_000m;

    public static decimal Limit(string? json) =>
        decimal.TryParse(json, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v)
        && v >= 0 && v <= MaxLimit ? v : 0m;
}

// ---- requests ------------------------------------------------------------------------------------------------------------

/// <summary>A new entry, or (with <c>CorrectsId</c>) the opposite of an earlier one: then only the note is read.</summary>
public sealed record CashMovementRequest(Guid? EntryKey, string? Direction, string? Kind, decimal? Amount, string? Note, long? CorrectsId);

public sealed record CashMovementListRequest(DateOnly? From, DateOnly? To);

/// <summary>The notes and coins counted, and the machine slips. Nothing else: the expected amount is never sent by the browser.</summary>
public sealed record CashCountRequest(
    Guid? CountKey, DateOnly? Day, int? Notes500, int? Notes200, int? Notes100, int? Notes50, int? Notes20, int? Notes10,
    decimal? Coins, decimal? CardSlip, decimal? UpiSlip);

public sealed record CashCloseRequest(Guid? CloseKey, long? CountId, string? Reason, decimal? ToBank, decimal? ByOwner);

public sealed record CashDayListRequest(DateOnly? From, DateOnly? To);

// ---- answers -------------------------------------------------------------------------------------------------------------

public sealed class CashMovementDto
{
    public long Id { get; set; }
    public DateOnly BusinessDay { get; set; }
    public string Direction { get; set; } = "";
    public string Kind { get; set; } = "";
    public decimal Amount { get; set; }
    public string? Note { get; set; }
    public long? CorrectsId { get; set; }
    /// <summary>The entry that corrects this one, if any.</summary>
    public long? CorrectedById { get; set; }
    /// <summary>Money taken out at that closing (not part of any expected amount: it is in carried_forward).</summary>
    public long? ClosingId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>Made after the first count of its day and before the day's closing (D21: shown, never refused).</summary>
    public bool AfterFirstCount { get; set; }
    /// <summary>Made after its day was closed: late cash, counted by the next closing.</summary>
    public bool AfterClosing { get; set; }
}

/// <summary>The answer to an entry: the row, and whether its day was already closed (then the next closing counts it).</summary>
public sealed record CashMovementResponse(CashMovementDto Entry, bool DayClosed, bool AlreadySaved);

/// <summary>What came after a count: bills with cash, cash refunds, entries, cash receipts (D24), cash payments to
/// suppliers and cash back from them (D27) the count's snapshot did not see.</summary>
public sealed record CashSinceCount(int Bills, int Refunds, int Entries, int Receipts, int Suppliers, int MoneyBack);

/// <summary>
/// Cash to a supplier, or back from one, on the closing's screens (D27). Never whose: a cashier closes the day and may not see purchases.
/// </summary>
public sealed class CashSupplierPayment
{
    public long Id { get; set; }
    /// <summary>Cash the supplier gave back (step 3); the ids of the two kinds are numbered apart.</summary>
    public bool IsMoneyBack { get; set; }
    public DateOnly Day { get; set; }
    /// <summary>Only in the day report (<c>cash.view</c>); null in the answer to a count.</summary>
    public string? PaymentNo { get; set; }
    /// <summary>Below 0: it left the drawer. Above 0: a payment taken back, or money back.</summary>
    public decimal Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public bool AfterFirstCount { get; set; }
    /// <summary>Entered after the closing that covers its day: late cash in the next one.</summary>
    public bool AfterClosing { get; set; }
}

/// <summary>
/// Said BEFORE the count, so that whoever counts does not look for that money: how many cash payments to suppliers were made since the
/// last closing and how many were taken back; and today's, when yesterday is being closed. The same for cash back from suppliers.
/// Never an amount (D21).
/// </summary>
public sealed record CashSupplierCounts(int Paid, int TakenBack, int PaidToday, int TakenBackToday,
    int MoneyBack, int MoneyBackUndone, int MoneyBackToday, int MoneyBackUndoneToday);

/// <summary>
/// One count with what was expected at that moment. Only ever in the answer to that count, to a later reading of the day by
/// someone who may count or close it, or in the day report (<c>cash.view</c>): never before the first count of the day.
/// </summary>
public sealed class CashCountDto
{
    public long Id { get; set; }
    public DateOnly BusinessDay { get; set; }
    public int CountNo { get; set; }
    public int Notes500 { get; set; }
    public int Notes200 { get; set; }
    public int Notes100 { get; set; }
    public int Notes50 { get; set; }
    public int Notes20 { get; set; }
    public int Notes10 { get; set; }
    public decimal Coins { get; set; }
    public decimal Counted { get; set; }
    public DateOnly FromDay { get; set; }
    public long? PrevClosingId { get; set; }
    public DateOnly? PrevDay { get; set; }
    public decimal Opening { get; set; }
    public decimal Late { get; set; }
    public decimal BillsCash { get; set; }
    public decimal RefundsCash { get; set; }
    /// <summary>Cash received from customers' accounts (D24).</summary>
    public decimal ReceiptsIn { get; set; }
    /// <summary>Cash credit paid back, and cash receipts taken back by a correction.</summary>
    public decimal ReceiptsOut { get; set; }
    /// <summary>Cash paid to suppliers (D27), and cash back from them that was taken back.</summary>
    public decimal SuppliersOut { get; set; }
    /// <summary>Cash back from suppliers, and payments to them taken back.</summary>
    public decimal SuppliersIn { get; set; }
    public decimal OtherIn { get; set; }
    public decimal OtherOut { get; set; }
    public decimal Expected { get; set; }
    public decimal Difference { get; set; }
    public decimal CardTotal { get; set; }
    public decimal UpiTotal { get; set; }
    public decimal BankTotal { get; set; }
    public decimal ChequeTotal { get; set; }
    public decimal? CardSlip { get; set; }
    public decimal? UpiSlip { get; set; }
    public int BillsSeen { get; set; }
    public int RefundsSeen { get; set; }
    public int EntriesSeen { get; set; }
    public int ReceiptsSeen { get; set; }
    public int SuppliersSeen { get; set; }
    public int MoneyBackSeen { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

public sealed class CashClosingDto
{
    public long Id { get; set; }
    public DateOnly BusinessDay { get; set; }
    public long CountId { get; set; }
    public string? Reason { get; set; }
    public decimal TakenOut { get; set; }
    public decimal CarriedForward { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>
/// A count with what goes with it on the screen: the limit, whether a reason is needed, the first count's difference when
/// this is not the first, entries and cash payments to suppliers made after the first count, and what came after this count.
/// </summary>
public sealed record CashCountResult(
    CashCountDto Count, decimal Limit, bool ReasonNeeded, decimal? FirstDifference,
    IReadOnlyList<CashMovementDto> EntriesAfterFirstCount, IReadOnlyList<CashSupplierPayment> SuppliersAfterFirstCount, CashSinceCount SinceCount, bool AlreadySaved);

public sealed record CashCloseResult(CashClosingDto Closing, CashCountResult Count, bool AlreadyClosed);

/// <summary>Who closed a day and when; never its figures (those need <c>cash.view</c>).</summary>
public sealed class CashClosedBy
{
    public DateOnly Day { get; set; }
    public string By { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// The closing screen's start. Before the first count of the day there is NO expected amount and NO cash sum in it
/// (D21 point 4); <see cref="LatestCount"/> exists only once somebody counted.
/// </summary>
/// <param name="ClosableDays">Today and yesterday, newest first, without the ones on or before the last closing.</param>
/// <param name="FromDay">The first day this closing covers (a range of several days says so before counting).</param>
/// <param name="TodaysCashBills">When closing yesterday: today's bills with cash, which are NOT part of it.</param>
/// <param name="TodaysCashReceipts">The same for today's cash receipts.</param>
/// <param name="Suppliers">Cash payments to suppliers, and cash back from them, since the last closing: how many, never how much.</param>
public sealed record CashDayState(
    DateOnly Day, DateOnly Today, IReadOnlyList<DateOnly> ClosableDays, DateOnly FromDay, CashClosedBy? LastClosing,
    CashClosedBy? Closed, bool OpeningAllowed, int Counts, CashCountResult? LatestCount, int TodaysCashBills, int TodaysCashReceipts,
    CashSupplierCounts Suppliers);

public sealed class CashDayRow
{
    public DateOnly BusinessDay { get; set; }
    public DateOnly FromDay { get; set; }
    public int Counts { get; set; }
    /// <summary>The first count's difference, when there was more than one count.</summary>
    public decimal? FirstDifference { get; set; }
    public decimal Expected { get; set; }
    public decimal Counted { get; set; }
    public decimal Difference { get; set; }
    public decimal Late { get; set; }
    public decimal? CardDiff { get; set; }
    public decimal? UpiDiff { get; set; }
    /// <summary>Cash payments to suppliers and cash back from them are in it too.</summary>
    public int EntriesAfterFirstCount { get; set; }
    public long? ClosingId { get; set; }
    public string? Reason { get; set; }
    public decimal? TakenOut { get; set; }
    public decimal? CarriedForward { get; set; }
    public string? ClosedBy { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

/// <summary>Everything about one day for the screen and the print (<c>cash.view</c>).</summary>
public sealed record CashDayReport(
    CashDayRow Row, IReadOnlyList<CashCountDto> Counts, CashClosingDto? Closing, IReadOnlyList<CashMovementDto> Entries,
    IReadOnlyList<CashSupplierPayment> Suppliers, decimal Limit);
