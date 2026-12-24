using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Cash;

/// <summary>
/// Day close (D21): cash entries, counts and closings of the signed-in branch (D2). Every write locks the branch row:
/// entries FOR SHARE (many at once), counts and closings FOR NO KEY UPDATE (one at a time, and not beside an entry or a
/// bill being posted, which takes FOR SHARE too). NO KEY: the foreign keys of other inserts (FOR KEY SHARE) never wait.
/// <para>
/// Each count and each closing is ONE transaction under READ COMMITTED, so the statement after the lock gets a fresh snapshot
/// that sees everything committed while we waited (as in D20's closing). The count's <c>INSERT .. SELECT</c> is the snapshot.
/// </para>
/// </summary>
[Scoped]
public sealed class CashService(TransactionRunner transactions, IClientContext context, IUserAccessService access, TimeProvider clock, CashQueries queries)
{
    private const int MaxNote = 200, MaxReason = 500, MaxNotes = 100_000;

    // ---- entries -------------------------------------------------------------------------------------------------------

    public async Task<CashMovementResponse> AddMovementAsync(CashMovementRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (request.EntryKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "entryKey");
        var note = FieldErrors.Clean(request.Note);
        errors.MaxLength("note", note, MaxNote);
        string? kind = null, direction = null;
        if (request.CorrectsId is null)
        {
            kind = FieldErrors.Clean(request.Kind)?.ToUpperInvariant();
            direction = FieldErrors.Clean(request.Direction)?.ToUpperInvariant();
            if (kind is null) errors.Add(MessageCodes.FieldRequired, "kind");
            else if (!CashKinds.All.Contains(kind)) errors.Add(MessageCodes.ValidationError, "kind");
            else
            {
                direction ??= CashKinds.DirectionOf(kind);
                if (direction is not (CashKinds.In or CashKinds.Out)) errors.Add(MessageCodes.FieldRequired, "direction");
                else if (CashKinds.DirectionOf(kind) is { } fixedWay && fixedWay != direction) errors.Add(MessageCodes.CashKindInvalid, "kind");
                if (CashKinds.NeedsNote(kind)) errors.Required("note", note);
            }
            if (request.Amount is null) errors.Add(MessageCodes.FieldRequired, "amount");
            else if (request.Amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "amount");
            else errors.Decimal("amount", request.Amount, 14, 2);
        }
        else errors.Required("note", note); // a correction says why
        errors.ThrowIfAny();

        var me = await access.GetAsync(ct);
        var today = clock.TodayIst();
        try
        {
            return await transactions.ExecuteAsync(async (scope, token) =>
            {
                await LockBranchAsync("SHARE", scope, token);
                if (await queries.MovementByKeyAsync(request.EntryKey!.Value, scope, token) is { } stored)
                    return new CashMovementResponse(stored, false, true);

                var amount = request.Amount;
                if (request.CorrectsId is { } original)
                {
                    var o = await scope.Connection.QuerySingleOrDefaultAsync<(string Kind, string Direction, decimal Amount, long? CorrectsId, long? CorrectedBy)?>(new CommandDefinition("""
                        SELECT m.kind, m.direction, m.amount, m.corrects_id, (SELECT c.id FROM cash.movement c WHERE c.corrects_id = m.id)
                        FROM cash.movement m WHERE m.id = @original AND m.branch_id = @Branch
                        """, new { original, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
                    if (o is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = original });
                    if (o.Value.CorrectsId is not null) AppErrors.Validation(MessageCodes.CashCorrectionInvalid, "correctsId");
                    if (o.Value.CorrectedBy is not null) AppErrors.Validation(MessageCodes.CashAlreadyCorrected, "correctsId");
                    (kind, amount) = (o.Value.Kind, o.Value.Amount);
                    direction = o.Value.Direction == CashKinds.In ? CashKinds.Out : CashKinds.In;
                }
                if (CashKinds.IsTakeOut(kind!) && !me.Has(Permissions.CashTakeOut))
                    AppErrors.Forbidden(MessageCodes.CashRoleNotAllowed, field: "kind");
                if (kind == CashKinds.Opening && request.CorrectsId is null && await queries.LastClosingAsync(scope, token) is not null)
                    AppErrors.Validation(MessageCodes.CashOpeningAfterClosing, "kind");

                var id = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
                    INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, note, corrects_id, entry_key)
                    VALUES (@Branch, @today, @direction, @kind, @amount, @note, @CorrectsId, @EntryKey) RETURNING id
                    """, new { Branch = context.BranchId, today, direction, kind, amount, note, request.CorrectsId, request.EntryKey },
                    scope.Transaction, cancellationToken: token));
                var row = (await queries.MovementsAsync("m.id = @id", new { id }, scope, token)).Single();
                return new CashMovementResponse(row, row.AfterClosing, false);
            }, ct);
        }
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == "movement_corrects_id_key")
        {
            AppErrors.Validation(MessageCodes.CashAlreadyCorrected, "correctsId"); // two corrections at the same moment
            throw;
        }
    }

    // ---- count ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Stores a count with what was expected at that moment. Safe to send again: the same key answers the stored count.
    /// The browser sends only notes, coins and slips; the expected amount exists only from here on.
    /// </summary>
    public async Task<CashCountResult> CountAsync(CashCountRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.CountKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "countKey");
        if (r.Day is null) errors.Add(MessageCodes.FieldRequired, "day");
        foreach (var (field, value) in new[] { ("notes500", r.Notes500), ("notes200", r.Notes200), ("notes100", r.Notes100),
                                              ("notes50", r.Notes50), ("notes20", r.Notes20), ("notes10", r.Notes10) })
            if (value is < 0 or > MaxNotes) errors.Add(MessageCodes.ValidationError, field);
        if (r.Coins < 0) errors.Add(MessageCodes.ValidationError, "coins"); else errors.Decimal("coins", r.Coins, 14, 2);
        if (r.CardSlip < 0) errors.Add(MessageCodes.ValidationError, "cardSlip"); else errors.Decimal("cardSlip", r.CardSlip, 14, 2);
        if (r.UpiSlip < 0) errors.Add(MessageCodes.ValidationError, "upiSlip"); else errors.Decimal("upiSlip", r.UpiSlip, 14, 2);
        errors.ThrowIfAny();
        var today = clock.TodayIst();

        var (id, already) = await transactions.ExecuteAsync(async (scope, token) =>
        {
            await LockBranchAsync("NO KEY UPDATE", scope, token);
            if (await scope.Connection.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT id FROM cash.count WHERE count_key = @CountKey AND branch_id = @Branch AND created_by = @User",
                    new { r.CountKey, Branch = context.BranchId, User = context.UserId }, scope.Transaction, cancellationToken: token)) is { } stored)
                return (stored, true);

            var day = r.Day!.Value;
            var last = await queries.LastClosingAsync(scope, token);
            RequireClosable(day, today, last);
            var range = await queries.RangeAsync(day, last, scope, token);
            var no = await scope.Connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COALESCE(max(count_no), 0) + 1 FROM cash.count WHERE branch_id = @Branch AND business_day = @day",
                new { Branch = context.BranchId, day }, scope.Transaction, cancellationToken: token));
            return (await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition(CashSql.InsertCount, new
            {
                cf_branch = context.BranchId, d_from = range, d_to = day, prev = last?.Id, p_from = last?.FromDay, p_to = last?.Day,
                CountNo = (short)no, r.CountKey,
                Notes500 = r.Notes500 ?? 0, Notes200 = r.Notes200 ?? 0, Notes100 = r.Notes100 ?? 0, Notes50 = r.Notes50 ?? 0,
                Notes20 = r.Notes20 ?? 0, Notes10 = r.Notes10 ?? 0, Coins = r.Coins ?? 0m, r.CardSlip, r.UpiSlip,
            }, scope.Transaction, cancellationToken: token)), false);
        }, ct);
        return await queries.CountResultAsync(id, ct, already);
    }

    // ---- closing -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Closes the day with its latest count. Two people at once: the branch lock and the unique day let one through; the
    /// other is told who closed it. The same key again answers the stored closing.
    /// </summary>
    public async Task<CashCloseResult> CloseAsync(CashCloseRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.CloseKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "closeKey");
        if (r.CountId is null) errors.Add(MessageCodes.FieldRequired, "countId");
        var reason = FieldErrors.Clean(r.Reason);
        errors.MaxLength("reason", reason, MaxReason);
        foreach (var (field, value) in new[] { ("toBank", r.ToBank), ("byOwner", r.ByOwner) })
            if (value < 0) errors.Add(MessageCodes.ValidationError, field); else errors.Decimal(field, value, 14, 2);
        errors.ThrowIfAny();
        var (toBank, byOwner) = (r.ToBank ?? 0m, r.ByOwner ?? 0m);
        var me = await access.GetAsync(ct);
        if ((toBank > 0 || byOwner > 0) && !me.Has(Permissions.CashTakeOut))
            AppErrors.Forbidden(MessageCodes.CashRoleNotAllowed, field: toBank > 0 ? "toBank" : "byOwner");
        var today = clock.TodayIst();

        var (closingId, already) = await transactions.ExecuteAsync(async (scope, token) =>
        {
            await LockBranchAsync("NO KEY UPDATE", scope, token);
            if (await scope.Connection.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT id FROM cash.closing WHERE close_key = @CloseKey AND branch_id = @Branch AND created_by = @User",
                    new { r.CloseKey, Branch = context.BranchId, User = context.UserId }, scope.Transaction, cancellationToken: token)) is { } stored)
                return (stored, true);

            var count = await scope.Connection.QuerySingleOrDefaultAsync<(DateOnly Day, int No, decimal Counted, decimal Difference, long? Prev)?>(new CommandDefinition("""
                SELECT business_day, count_no::int, counted, difference, prev_closing_id FROM cash.count WHERE id = @CountId AND branch_id = @Branch
                """, new { r.CountId, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
            if (count is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = r.CountId });
            var (day, no, counted, difference, prev) = count.Value;

            // Someone else closed this day: never a success, so nobody hands over or banks the money twice.
            if (await queries.ClosedByAsync(day, scope, token) is { } other)
                AppErrors.Conflict(MessageCodes.CashAlreadyClosed, new { day = day.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture), by = other.By, at = Ist(other.At) });
            var last = await queries.LastClosingAsync(scope, token);
            RequireClosable(day, today, last);
            var latest = await scope.Connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT max(count_no) FROM cash.count WHERE branch_id = @Branch AND business_day = @day",
                new { Branch = context.BranchId, day }, scope.Transaction, cancellationToken: token));
            if (no != latest || prev != last?.Id) AppErrors.Conflict(MessageCodes.CashCountNotLatest);

            var limit = await queries.LimitAsync(scope.Connection, scope.Transaction, token);
            var fail = new FieldErrors();
            if (Math.Abs(difference) > limit && reason is null) fail.Add(MessageCodes.CashReasonRequired, "reason", new { limit });
            if (toBank + byOwner > counted) fail.Add(MessageCodes.CashTakeOutTooMuch, "toBank", new { counted });
            fail.ThrowIfAny();

            var id = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO cash.closing (branch_id, business_day, count_id, close_key, reason, taken_out, carried_forward)
                VALUES (@Branch, @day, @CountId, @CloseKey, @reason, @out, 0) RETURNING id
                """, new { Branch = context.BranchId, day, r.CountId, r.CloseKey, reason, @out = toBank + byOwner },
                scope.Transaction, cancellationToken: token)); // carried_forward is set by the guard: counted - taken_out
            foreach (var (kind, amount) in new[] { (CashKinds.Bank, toBank), (CashKinds.Owner, byOwner) }.Where(t => t.Item2 > 0))
                await scope.Connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO cash.movement (branch_id, business_day, direction, kind, amount, closing_id, entry_key)
                    VALUES (@Branch, @day, 'OUT', @kind, @amount, @id, @key)
                    """, new { Branch = context.BranchId, day, kind, amount, id, key = Guid.NewGuid() }, scope.Transaction, cancellationToken: token));
            return (id, false);
        }, ct);
        return await queries.CloseResultAsync(closingId, already, ct);
    }

    /// <summary>Only today or yesterday (Indian days), never a future day, never one on or before the last closing.</summary>
    internal static void RequireClosable(DateOnly day, DateOnly today, CashQueries.Closing? last)
    {
        if (last is not null && day <= last.Day)
            AppErrors.Conflict(MessageCodes.CashDayClosed, new { day = last.Day.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) });
        if (day > today || day < today.AddDays(-1))
            AppErrors.Validation(MessageCodes.CashDayNotClosable, "day");
    }

    internal static string Ist(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, IndiaZone).ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly TimeZoneInfo IndiaZone = TimeZoneInfo.FindSystemTimeZoneById(GridQuerySql.BusinessTimeZone);

    /// <param name="mode">SHARE or NO KEY UPDATE: ours, never input.</param>
    private Task LockBranchAsync(string mode, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteAsync(new CommandDefinition($"SELECT 1 FROM core.branches WHERE id = @Branch FOR {mode}",
            new { Branch = context.BranchId }, scope.Transaction, cancellationToken: ct));
}
