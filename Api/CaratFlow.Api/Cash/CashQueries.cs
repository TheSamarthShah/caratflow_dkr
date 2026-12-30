using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Cash;

/// <summary>Reads of the day close (D21), this branch only. A count's figures leave the server only as described in D21.</summary>
[Scoped]
public sealed class CashQueries(IClientDb db, IClientContext context, IUserAccessService access, TimeProvider clock)
{
    private const int MaxDays = 366;

    public sealed class Closing
    {
        public long Id { get; set; }
        public DateOnly Day { get; set; }
        public DateOnly FromDay { get; set; }
        public string By { get; set; } = "";
        public DateTimeOffset At { get; set; }
    }

    // ---- used inside the writing transactions ----------------------------------------------------------------------------

    internal async Task<Closing?> LastClosingAsync(ClientWriteScope scope, CancellationToken ct) =>
        await LastClosingAsync(scope.Connection, scope.Transaction, ct);

    private async Task<Closing?> LastClosingAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<Closing>(new CommandDefinition(
            CashSql.LastClosing, new { cf_branch = context.BranchId }, tx, cancellationToken: ct));

    /// <summary>
    /// The first day a closing of <paramref name="day"/> covers: the day after the last closing; for the first closing, the
    /// day of the branch's first cash entry (usually its opening money) if that is earlier, else the day itself.
    /// </summary>
    internal async Task<DateOnly> RangeAsync(DateOnly day, Closing? last, ClientWriteScope scope, CancellationToken ct) =>
        await RangeAsync(day, last, scope.Connection, scope.Transaction, ct);

    private async Task<DateOnly> RangeAsync(DateOnly day, Closing? last, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        if (last is not null) return last.Day.AddDays(1);
        var first = await conn.ExecuteScalarAsync<DateOnly?>(new CommandDefinition(
            "SELECT min(business_day) FROM cash.movement WHERE branch_id = @Branch", new { Branch = context.BranchId }, tx, cancellationToken: ct));
        return first is { } f && f < day ? f : day;
    }

    internal async Task<CashClosedBy?> ClosedByAsync(DateOnly day, ClientWriteScope scope, CancellationToken ct) =>
        await ClosedByAsync(day, scope.Connection, scope.Transaction, ct);

    private async Task<CashClosedBy?> ClosedByAsync(DateOnly day, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<CashClosedBy>(new CommandDefinition("""
            SELECT cl.business_day AS "Day", (SELECT u.full_name FROM core.users u WHERE u.id = cl.created_by) AS "By", cl.created_at AS "At"
            FROM cash.closing cl WHERE cl.branch_id = @Branch AND cl.business_day = @day
            """, new { Branch = context.BranchId, day }, tx, cancellationToken: ct));

    internal async Task<decimal> LimitAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        CashSettings.Limit(await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value #>> '{}' FROM core.system_settings WHERE key = @Key", new { Key = CashSettings.DifferenceLimitKey }, tx, cancellationToken: ct)));

    internal async Task<CashMovementDto?> MovementByKeyAsync(Guid key, ClientWriteScope scope, CancellationToken ct) =>
        (await MovementsAsync("m.entry_key = @key AND m.created_by = @User", new { key, User = context.UserId }, scope.Connection, scope.Transaction, ct))
        .SingleOrDefault();

    internal Task<List<CashMovementDto>> MovementsAsync(string where, object args, ClientWriteScope scope, CancellationToken ct) =>
        MovementsAsync(where, args, scope.Connection, scope.Transaction, ct);

    /// <param name="where">Our own condition on <c>m</c>; every value in <paramref name="args"/>.</param>
    private async Task<List<CashMovementDto>> MovementsAsync(string where, object args, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var p = new DynamicParameters(args);
        p.Add("cf_branch", context.BranchId);
        return (await conn.QueryAsync<CashMovementDto>(new CommandDefinition($"""
            SELECT {CashSql.MovementColumns} FROM cash.movement m
            WHERE m.branch_id = @cf_branch AND {where}
            ORDER BY m.created_at, m.id
            """, p, tx, cancellationToken: ct))).AsList();
    }

    // ---- answers ---------------------------------------------------------------------------------------------------------

    public async Task<CashCountResult> CountResultAsync(long id, CancellationToken ct, bool alreadySaved = false)
    {
        await using var conn = await db.OpenAsync(ct);
        return await CountResultAsync(id, conn, ct, alreadySaved);
    }

    private async Task<CashCountResult> CountResultAsync(long id, NpgsqlConnection conn, CancellationToken ct, bool alreadySaved = false)
    {
        var count = await conn.QuerySingleOrDefaultAsync<CashCountDto>(new CommandDefinition(
            $"SELECT {CashSql.CountColumns} FROM cash.count k WHERE k.id = @id AND k.branch_id = @Branch",
            new { id, Branch = context.BranchId }, cancellationToken: ct));
        if (count is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });

        var limit = await LimitAsync(conn, null, ct);
        var first = count.CountNo == 1 ? null : await conn.QuerySingleOrDefaultAsync<(decimal Difference, DateTimeOffset At)?>(new CommandDefinition("""
            SELECT difference, created_at FROM cash.count WHERE branch_id = @Branch AND business_day = @Day AND count_no = 1
            """, new { Branch = context.BranchId, Day = count.BusinessDay }, cancellationToken: ct));
        var entries = (await MovementsAsync("m.business_day BETWEEN @From AND @Day", new { From = count.FromDay, Day = count.BusinessDay }, conn, null, ct))
            .Where(m => m.AfterFirstCount).ToList();
        var now = await conn.QuerySingleAsync<CashSinceCount>(new CommandDefinition(CashSql.SeenNow, new
        {
            cf_branch = context.BranchId, d_from = count.FromDay, d_to = count.BusinessDay, prev = (long?)null,
            p_from = (DateOnly?)null, p_to = (DateOnly?)null,
        }, cancellationToken: ct));
        var since = new CashSinceCount(now.Bills - count.BillsSeen, now.Refunds - count.RefundsSeen, now.Entries - count.EntriesSeen,
            now.Receipts - count.ReceiptsSeen, now.Suppliers - count.SuppliersSeen, now.MoneyBack - count.MoneyBackSeen);
        var suppliers = (await SupplierCashAsync(count.FromDay, count.BusinessDay, conn, ct)).Where(s => s.AfterFirstCount).ToList();
        foreach (var s in suppliers) (s.Id, s.PaymentNo) = (0, null); // a cashier reads this too: that and how much, never which
        return new CashCountResult(count, limit, Math.Abs(count.Difference) > limit, first?.Difference, entries, suppliers, since, alreadySaved);
    }

    private async Task<List<CashSupplierPayment>> SupplierCashAsync(DateOnly from, DateOnly day, NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<CashSupplierPayment>(new CommandDefinition(CashSql.SupplierCash, new { cf_branch = context.BranchId, from, day }, cancellationToken: ct))).AsList();

    public async Task<CashCloseResult> CloseResultAsync(long id, bool already, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var closing = await conn.QuerySingleAsync<CashClosingDto>(new CommandDefinition(
            $"SELECT {CashSql.ClosingColumns} FROM cash.closing cl WHERE cl.id = @id AND cl.branch_id = @Branch",
            new { id, Branch = context.BranchId }, cancellationToken: ct));
        return new CashCloseResult(closing, await CountResultAsync(closing.CountId, conn, ct), already);
    }

    /// <summary>
    /// The closing screen's start for a day (blank: today). Before the first count of that day it holds no expected amount
    /// and no cash sum (D21): <see cref="CashDayState.LatestCount"/> is null then.
    /// </summary>
    public async Task<CashDayState> DayStateAsync(DateOnly? requested, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var day = requested ?? today;
        if (day > today || day < today.AddDays(-1)) AppErrors.Validation(MessageCodes.CashDayNotClosable, "day");

        await using var conn = await db.OpenAsync(ct);
        var last = await LastClosingAsync(conn, null, ct);
        var closable = new[] { today, today.AddDays(-1) }.Where(d => last is null || d > last.Day).ToList();
        var closed = await ClosedByAsync(day, conn, null, ct);
        // A day on or before the last closing that has no closing of its own was covered by a later one's range.
        if (closed is null && last is not null && day <= last.Day) closed = new CashClosedBy { Day = day, By = last.By, At = last.At };
        var from = await RangeAsync(day, last, conn, null, ct);

        // Counts of this day made after the last closing: earlier ones belong to a closing that came between.
        var latest = closed is not null ? null : await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT id FROM cash.count WHERE branch_id = @Branch AND business_day = @day AND prev_closing_id IS NOT DISTINCT FROM @prev
            ORDER BY count_no DESC LIMIT 1
            """, new { Branch = context.BranchId, day, prev = last?.Id }, cancellationToken: ct));
        var counts = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM cash.count WHERE branch_id = @Branch AND business_day = @day", new { Branch = context.BranchId, day }, cancellationToken: ct));
        var (todaysBills, todaysReceipts) = day == today ? (0, 0) : await conn.QuerySingleAsync<(int, int)>(new CommandDefinition("""
            SELECT (SELECT count(DISTINCT i.id)::int FROM sales.invoice i JOIN sales.invoice_payment pm ON pm.invoice_id = i.id
                    WHERE i.branch_id = @Branch AND i.status IN ('POSTED', 'VOID') AND i.invoice_date = @today AND pm.mode = 'CASH'),
                   (SELECT count(*)::int FROM ledger.receipt rc WHERE rc.branch_id = @Branch AND rc.receipt_date = @today AND rc.mode = 'CASH')
            """, new { Branch = context.BranchId, today }, cancellationToken: ct));

        var suppliers = await conn.QuerySingleAsync<CashSupplierCounts>(new CommandDefinition(
            CashSql.SupplierCashSince, new { cf_branch = context.BranchId, from, day, prev = last?.Id }, cancellationToken: ct));

        return new CashDayState(day, today, closable, from, last is null ? null : new CashClosedBy { Day = last.Day, By = last.By, At = last.At }, closed,
            OpeningAllowed: last is null, counts, latest is { } id ? await CountResultAsync(id, conn, ct) : null, todaysBills, todaysReceipts, suppliers);
    }

    /// <summary>Entries of a range (blank: today). Without <c>cash.view</c> only today and yesterday.</summary>
    public async Task<IReadOnlyList<CashMovementDto>> MovementListAsync(CashMovementListRequest r, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var (from, to) = Range(r.From, r.To, today);
        if (!(await access.GetAsync(ct)).Has(Permissions.CashView) && from < today.AddDays(-1))
            AppErrors.Forbidden(MessageCodes.Forbidden, field: "from");
        await using var conn = await db.OpenAsync(ct);
        return await MovementsAsync("m.business_day BETWEEN @from AND @to", new { from, to }, conn, null, ct);
    }

    public async Task<IReadOnlyList<CashDayRow>> DayListAsync(CashDayListRequest r, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var (from, to) = Range(r.From ?? today.AddDays(-30), r.To, today);
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync<CashDayRow>(new CommandDefinition(CashSql.DayRows,
            new { cf_branch = context.BranchId, from, to }, cancellationToken: ct))).AsList();
    }

    public async Task<CashDayReport> DayReportAsync(DateOnly day, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<CashDayRow>(new CommandDefinition(CashSql.DayRows,
            new { cf_branch = context.BranchId, from = day, to = day }, cancellationToken: ct));
        if (row is null) AppErrors.NotFound(MessageCodes.NotFound, new { Day = day });
        var counts = (await conn.QueryAsync<CashCountDto>(new CommandDefinition(
            $"SELECT {CashSql.CountColumns} FROM cash.count k WHERE k.branch_id = @Branch AND k.business_day = @day ORDER BY k.count_no",
            new { Branch = context.BranchId, day }, cancellationToken: ct))).AsList();
        var closing = row.ClosingId is { } id
            ? await conn.QuerySingleAsync<CashClosingDto>(new CommandDefinition($"SELECT {CashSql.ClosingColumns} FROM cash.closing cl WHERE cl.id = @id",
                new { id }, cancellationToken: ct))
            : null;
        var entries = await MovementsAsync("m.business_day BETWEEN @From AND @day", new { From = row.FromDay, day }, conn, null, ct);
        var suppliers = await SupplierCashAsync(row.FromDay, day, conn, ct);
        return new CashDayReport(row, counts, closing, entries, suppliers, await LimitAsync(conn, null, ct));
    }

    private static (DateOnly From, DateOnly To) Range(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var (f, t) = (from ?? today, to ?? today);
        var errors = new FieldErrors();
        if (t < f) errors.Add(MessageCodes.DateRangeInvalid, "to");
        else if (t.DayNumber - f.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
        errors.ThrowIfAny();
        return (f, t);
    }
}
