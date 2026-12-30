using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// The supplier's credit note for a return (D27 step 3). Under GST the SUPPLIER issues it (section 34 of the CGST Act); our paper is no
/// credit note. When the shop must reverse its input tax, and until when a note may come, is a question for the CA: the assumptions stand
/// in D27, in one place, and nothing here decides it.
/// </summary>
public static class CreditNoteRule
{
    /// <summary>A return that waited this long for its note is named in the evening summary. No legal limit, only a reminder.</summary>
    public const int RemindAfterDays = 30;
}

/// <param name="TaxableAmount">As on the supplier's note. A difference from the return is shown, never corrected by itself.</param>
public sealed record CreditNoteRequest(string? NoteNo, DateOnly? NoteDate, decimal? TaxableAmount, decimal? GstAmount);

public sealed record CreditNoteWithdrawRequest(string? Reason);

/// <summary>One entered note. A supplier without a GSTIN gives a written confirmation instead: a number or a date, no GST.</summary>
/// <param name="AlsoOn">Other valid returns with the same note number: one note may cover several, or it was typed twice.</param>
/// <param name="WithdrawnOn">Set: it was typed wrong and counts no longer.</param>
public sealed record CreditNoteDto(
    long Id, bool IsConfirmation, string? NoteNo, DateOnly? NoteDate, decimal TaxableAmount, decimal GstAmount, DateOnly EnteredOn, string EnteredBy, string? AlsoOn,
    DateOnly? WithdrawnOn, string? WithdrawnBy, string? WithdrawReason);

/// <param name="Show">WAITING (default): valid returns without a note, oldest first, whatever the day. ALL: by the days asked for.</param>
public sealed record ReturnListRequest(string? Show, DateOnly? From, DateOnly? To, long? SupplierId);

public sealed class ReturnListRow
{
    public long Id { get; set; }
    public string ReturnNo { get; set; } = "";
    public DateOnly Day { get; set; }
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public int Pieces { get; set; }
    public int MissingPieces { get; set; }
    public decimal GoodsAmount { get; set; }
    public decimal GstAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? CorrectsNo { get; set; }
    public string? CorrectedByNo { get; set; }
    public bool IsConfirmation { get; set; }
    public string? NoteNo { get; set; }
    public DateOnly? NoteDate { get; set; }
    public decimal? NoteTotal { get; set; }
    /// <summary>A valid return without a note.</summary>
    public bool Waits { get; set; }
    /// <summary>Days since the return; only while it waits.</summary>
    public int? Days { get; set; }
}

public sealed record ReturnList(DateOnly Today, DateOnly From, DateOnly To, IReadOnlyList<ReturnListRow> Rows, int Waiting, decimal WaitingAmount);

[Scoped]
public sealed class CreditNoteService(SupplierReturnService returns, TransactionRunner transactions, IClientDb db, IClientContext context, TimeProvider clock)
{
    private const int MaxDays = 366, DefaultDays = 90;

    /// <summary>The note counts: not a withdrawal, and not withdrawn. <c>n</c> is <c>purchase.credit_note</c>.</summary>
    internal const string Valid = "n.withdraws_id IS NULL AND NOT EXISTS (SELECT 1 FROM purchase.credit_note w WHERE w.withdraws_id = n.id)";

    private sealed record Stored(long Id, string? NoteNo, DateOnly? NoteDate, decimal TaxableAmount, decimal GstAmount);

    /// <summary>The same note sent again is no error; another one while a valid note stands is refused by the database (CFB17).</summary>
    public async Task<SupplierReturnDto> EnterAsync(long returnId, CreditNoteRequest r, CancellationToken ct)
    {
        var document = await returns.GetAsync(returnId, ct); // 404 for another branch's
        var today = clock.TodayIst();
        var errors = new FieldErrors();
        var no = FieldErrors.Clean(r.NoteNo);
        errors.MaxLength("noteNo", no, 40);
        if (document.IsConfirmation)
        {
            if (no is null && r.NoteDate is null) errors.Add(MessageCodes.CreditNotePaper, "noteNo");
            if (r.GstAmount is > 0) errors.Add(MessageCodes.PurchaseGstNoGstin, "gstAmount");
        }
        else
        {
            errors.Required("noteNo", no);
            if (r.NoteDate is null) errors.Add(MessageCodes.FieldRequired, "noteDate");
            if (r.GstAmount is null) errors.Add(MessageCodes.FieldRequired, "gstAmount");
        }
        if (r.NoteDate > today) errors.Add(MessageCodes.PurchaseDateFuture, "noteDate");
        if (r.TaxableAmount is null) errors.Add(MessageCodes.FieldRequired, "taxableAmount");
        else if (r.TaxableAmount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "taxableAmount");
        else errors.Decimal("taxableAmount", r.TaxableAmount, 14, 2);
        errors.Decimal("gstAmount", r.GstAmount, 14, 2);
        errors.ThrowIfAny();
        try
        {
            await transactions.ExecuteAsync((scope, token) => scope.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO purchase.credit_note (return_id, business_day, note_no, note_date, taxable_amount, gst_amount)
                VALUES (@returnId, @today, @no, @NoteDate, @TaxableAmount, @gst)
                """, new { returnId, today, no, r.NoteDate, r.TaxableAmount, gst = r.GstAmount ?? 0m }, scope.Transaction, cancellationToken: token)), ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorMap.CreditNoteExists)
        {
            if (await ValidAsync(returnId, ct) is not { } n || (n.NoteNo, n.NoteDate, n.TaxableAmount, n.GstAmount) != (no, r.NoteDate, r.TaxableAmount!.Value, r.GstAmount ?? 0m)) throw;
        }
        return await returns.GetAsync(returnId, ct);
    }

    /// <summary>Typed wrong: withdrawn with a reason, then the right one is entered. The same words again are no error.</summary>
    public async Task<SupplierReturnDto> WithdrawAsync(long returnId, CreditNoteWithdrawRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var reason = FieldErrors.Clean(r.Reason);
        errors.Required("reason", reason);
        errors.MaxLength("reason", reason, 200);
        errors.ThrowIfAny();
        var document = await returns.GetAsync(returnId, ct);
        if (await ValidAsync(returnId, ct) is not { } note)
        {
            if (document.CreditNotes.LastOrDefault()?.WithdrawReason == reason) return document; // the lost answer of the first try
            AppErrors.Conflict(MessageCodes.SupplierAlreadyCorrected);
            throw null!;
        }
        // Amounts are placeholders: the guard copies the note.
        await transactions.ExecuteAsync((scope, token) => scope.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO purchase.credit_note (return_id, business_day, taxable_amount, gst_amount, reason, withdraws_id) VALUES (@returnId, @Today, 1, 0, @reason, @Id)
            """, new { returnId, Today = clock.TodayIst(), reason, note.Id }, scope.Transaction, cancellationToken: token)), ct);
        return await returns.GetAsync(returnId, ct);
    }

    private async Task<Stored?> ValidAsync(long returnId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<Stored>(new CommandDefinition($"""
            SELECT n.id AS "Id", n.note_no AS "NoteNo", n.note_date AS "NoteDate", n.taxable_amount AS "TaxableAmount", n.gst_amount AS "GstAmount"
            FROM purchase.credit_note n WHERE n.return_id = @returnId AND {Valid}
            """, new { returnId }, cancellationToken: ct));
    }

    /// <summary>This branch's returns: those that wait for a note, or all of some days.</summary>
    public async Task<ReturnList> ListAsync(ReturnListRequest r, CancellationToken ct)
    {
        var show = FieldErrors.Clean(r.Show)?.ToUpperInvariant() ?? "WAITING";
        var today = clock.TodayIst();
        var to = r.To ?? today;
        var from = r.From ?? to.AddDays(-DefaultDays);
        var errors = new FieldErrors();
        if (show is not ("WAITING" or "ALL")) errors.Add(MessageCodes.ValidationError, "show");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
        errors.ThrowIfAny();
        await using var conn = await db.OpenAsync(ct);
        var rows = (await conn.QueryAsync<ReturnListRow>(new CommandDefinition($"""
            SELECT * FROM (
                SELECT r.id, r.return_no, r.business_day AS day, r.supplier_id, r.supplier_name, r.pieces, r.missing_pieces, r.goods_amount, r.gst_amount, r.total_amount,
                       (SELECT u.full_name FROM core.users u WHERE u.id = r.created_by) AS created_by, first.return_no AS corrects_no, second.return_no AS corrected_by_no,
                       r.supplier_gstin IS NULL AND r.gst_amount = 0 AS is_confirmation, n.note_no, n.note_date, n.taxable_amount + n.gst_amount AS note_total,
                       r.corrects_id IS NULL AND second.id IS NULL AND n.id IS NULL AS waits
                FROM purchase.goods_return r
                LEFT JOIN purchase.goods_return first ON first.id = r.corrects_id
                LEFT JOIN purchase.goods_return second ON second.corrects_id = r.id
                LEFT JOIN purchase.credit_note n ON n.return_id = r.id AND {Valid}
                WHERE r.branch_id = @Branch AND (@SupplierId::bigint IS NULL OR r.supplier_id = @SupplierId)) x
            WHERE {(show == "WAITING" ? "x.waits ORDER BY x.day, x.id" : "x.day BETWEEN @from AND @to ORDER BY x.day DESC, x.id DESC")}
            """, new { Branch = context.BranchId, r.SupplierId, from, to }, cancellationToken: ct))).AsList();
        foreach (var row in rows.Where(x => x.Waits)) row.Days = today.DayNumber - row.Day.DayNumber;
        return new ReturnList(today, from, to, rows, rows.Count(x => x.Waits), rows.Where(x => x.Waits).Sum(x => x.TotalAmount));
    }
}
