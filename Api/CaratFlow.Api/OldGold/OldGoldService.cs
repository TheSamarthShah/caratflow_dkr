using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.OldGold;

/// <summary>
/// The old gold book (D22), this branch only (D2). Thin on purpose: migration 130 decides who may weigh which packet, works out
/// the differences and moves the packet, all under the packet's lock. The API's login may only add weighings and reasons, so
/// this class can't get a difference wrong or lose a packet. Refusals come back as CFG02..CFG12 (PostgresErrorMap).
/// </summary>
[Scoped]
public sealed class OldGoldService(IClientDb db, TransactionRunner transactions, IClientContext context, TimeProvider clock)
{
    private const int MaxReason = 500, MaxDays = 366, DefaultDays = 30;

    private const string LotColumns = """
        l.id AS "Id", l.lot_no AS "LotNo", l.invoice_id AS "InvoiceId", l.batch_id AS "FromBatchId", l.taken_on AS "TakenOn",
        (SELECT u.full_name FROM core.users u WHERE u.id = l.taken_by) AS "TakenBy", l.description AS "Description",
        l.metal_type AS "MetalType", l.gross_wt AS "GrossWt", l.less_wt AS "LessWt", l.net_wt AS "NetWt",
        l.touch_percent AS "TouchPercent", l.fine_wt AS "FineWt", l.amount AS "Amount", l.place AS "Place",
        COALESCE(k.check_no, 0)::int AS "Checks", (SELECT u.full_name FROM core.users u WHERE u.id = k.checked_by) AS "CheckedBy",
        k.fine_diff_wt AS "FineDiffWt", k.diff_amount AS "DiffAmount",
        CASE WHEN k.check_no > 1 THEN (SELECT f.diff_amount FROM oldgold.lot_check f WHERE f.lot_id = l.id AND f.check_no = 1) END AS "FirstDiffAmount",
        COALESCE(k.needs_reason AND NOT EXISTS (SELECT 1 FROM oldgold.lot_note n WHERE n.check_id = k.id), FALSE) AS "ReasonMissing",
        COALESCE(k.same_person, FALSE) AS "SamePerson",
        (SELECT max(x.batch_id) FROM oldgold.batch_lot x WHERE x.lot_id = l.id) AS "SentBatchId",
        (SELECT e.reason FROM oldgold.lot_use e WHERE e.lot_id = l.id) AS "UseReason"
        """;

    // LATERAL: a subquery that may use the row before it. Here: the latest weighing of each packet, from ux_lot_check_no.
    private const string LotFrom = """
        FROM oldgold.lot l
        LEFT JOIN LATERAL (SELECT c.* FROM oldgold.lot_check c WHERE c.lot_id = l.id ORDER BY c.check_no DESC LIMIT 1) k ON TRUE
        """;

    private const string CheckSelect = """
        SELECT c.id AS "Id", c.check_no::int AS "CheckNo", c.found AS "Found", c.gross_wt AS "GrossWt", c.less_wt AS "LessWt",
               c.net_wt AS "NetWt", c.touch_percent AS "TouchPercent", c.fine_wt AS "FineWt", c.gross_diff_wt AS "GrossDiffWt",
               c.fine_diff_wt AS "FineDiffWt", c.diff_amount AS "DiffAmount", c.limit_amount AS "LimitAmount",
               c.needs_reason AS "NeedsReason", c.same_person AS "SamePerson", c.checked_at AS "CheckedAt",
               (SELECT u.full_name FROM core.users u WHERE u.id = c.checked_by) AS "CheckedBy", n.note AS "Reason"
        FROM oldgold.lot_check c
        JOIN oldgold.lot l ON l.id = c.lot_id
        LEFT JOIN oldgold.lot_note n ON n.check_id = c.id
        """;

    public async Task<IReadOnlyList<OldGoldWaiting>> WaitingAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync<OldGoldWaiting>(new CommandDefinition("""
            SELECT l.id AS "Id", l.lot_no AS "LotNo", l.metal_type AS "MetalType", l.taken_on AS "TakenOn",
                   (SELECT u.full_name FROM core.users u WHERE u.id = l.taken_by) AS "TakenBy",
                   COALESCE(l.taken_by = @User, FALSE) AS "Mine", l.place = 'MISSING' AS "Missing"
            FROM oldgold.lot l
            WHERE l.branch_id = @Branch AND l.place IN ('COUNTER', 'MISSING')
            ORDER BY l.taken_on, l.id
            """, new { Branch = context.BranchId, User = context.UserId }, cancellationToken: ct))).AsList();
    }

    /// <summary>Stores one weighing. The same key again answers the stored one, so a lost answer never weighs twice.</summary>
    public async Task<OldGoldCheckResult> CheckAsync(OldGoldCheckRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.CheckKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "checkKey");
        if (r.LotId is null) errors.Add(MessageCodes.FieldRequired, "lotId");
        if (r.Found is null) errors.Add(MessageCodes.FieldRequired, "found");
        if (r.Found == true)
        {
            Positive("grossWt", r.GrossWt, 12, 3);
            errors.Decimal("lessWt", r.LessWt, 12, 3);
            Positive("touchPercent", r.TouchPercent, 6, 3);
            if (r.TouchPercent > 100) errors.Add(MessageCodes.ValidationError, "touchPercent");
            if (r is { GrossWt: { } gross, LessWt: { } less } && gross > 0 && less >= gross) errors.Add(MessageCodes.ValidationError, "lessWt");
        }
        errors.ThrowIfAny();

        void Positive(string field, decimal? value, int precision, int scale)
        {
            if (value is null) errors.Add(MessageCodes.FieldRequired, field);
            else if (value <= 0) errors.Add(MessageCodes.ValueMustBePositive, field);
            else errors.Decimal(field, value, precision, scale);
        }

        if (await StoredAsync(r.CheckKey!.Value, ct) is { } stored) return stored;
        var day = clock.TodayIst();
        long id;
        try
        {
            id = await transactions.ExecuteAsync(async (scope, token) =>
            {
                // Another branch's packet reads as missing. Which packet it is never changes, so no lock is needed to ask.
                if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                        "SELECT EXISTS (SELECT 1 FROM oldgold.lot WHERE id = @LotId AND branch_id = @Branch)",
                        new { r.LotId, Branch = context.BranchId }, scope.Transaction, cancellationToken: token)))
                    AppErrors.NotFound(MessageCodes.NotFound, new { Id = r.LotId });
                var found = r.Found!.Value;
                return await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
                    INSERT INTO oldgold.lot_check (lot_id, check_key, business_day, found, gross_wt, less_wt, touch_percent)
                    VALUES (@LotId, @CheckKey, @day, @found, @GrossWt, @LessWt, @TouchPercent) RETURNING id
                    """, new
                {
                    r.LotId, r.CheckKey, day, found, GrossWt = found ? r.GrossWt : null,
                    LessWt = found ? r.LessWt ?? 0m : (decimal?)null, TouchPercent = found ? r.TouchPercent : null,
                }, scope.Transaction, cancellationToken: token));
            }, ct);
        }
        catch (Exception ex) when (ex is PostgresException or AppException)
        {
            // The same request twice at the same moment: the first one is stored now, whatever the second was refused for.
            if (await StoredAsync(r.CheckKey!.Value, ct) is { } first) return first;
            throw;
        }
        return await ResultAsync(id, false, ct);
    }

    private async Task<OldGoldCheckResult?> StoredAsync(Guid key, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT c.id FROM oldgold.lot_check c JOIN oldgold.lot l ON l.id = c.lot_id
            WHERE c.check_key = @key AND c.checked_by = @User AND l.branch_id = @Branch
            """, new { key, User = context.UserId, Branch = context.BranchId }, cancellationToken: ct));
        return id is { } found ? await ResultAsync(found, true, ct) : null;
    }

    private async Task<OldGoldCheckResult> ResultAsync(long checkId, bool already, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var check = await conn.QuerySingleAsync<OldGoldCheckDto>(new CommandDefinition($"{CheckSelect} WHERE c.id = @checkId", new { checkId }, cancellationToken: ct));
        var lot = await conn.QuerySingleAsync<OldGoldLotDto>(new CommandDefinition(
            $"SELECT {LotColumns} {LotFrom} WHERE l.id = (SELECT c.lot_id FROM oldgold.lot_check c WHERE c.id = @checkId)", new { checkId }, cancellationToken: ct));
        return new OldGoldCheckResult(lot, check, already);
    }

    public async Task<OldGoldCheckDto> AddReasonAsync(long id, OldGoldReasonRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var reason = FieldErrors.Clean(request.Reason);
        errors.Required("reason", reason);
        errors.MaxLength("reason", reason, MaxReason);
        errors.ThrowIfAny();

        await transactions.ExecuteAsync(async (scope, token) =>
        {
            if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT EXISTS (SELECT 1 FROM oldgold.lot_check c JOIN oldgold.lot l ON l.id = c.lot_id WHERE c.id = @id AND l.branch_id = @Branch)
                    """, new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token)))
                AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
            // ON CONFLICT DO NOTHING waits for a reason being written at the same moment, then writes none; the next read sees it.
            await scope.Connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO oldgold.lot_note (check_id, note) VALUES (@id, @reason) ON CONFLICT (check_id) DO NOTHING",
                new { id, reason }, scope.Transaction, cancellationToken: token));
            var stored = await scope.Connection.ExecuteScalarAsync<string>(new CommandDefinition(
                "SELECT note FROM oldgold.lot_note WHERE check_id = @id", new { id }, scope.Transaction, cancellationToken: token));
            if (stored != reason) AppErrors.Conflict(MessageCodes.OldGoldNoted);
            return true;
        }, ct);

        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleAsync<OldGoldCheckDto>(new CommandDefinition($"{CheckSelect} WHERE c.id = @id", new { id }, cancellationToken: ct));
    }

    public async Task<OldGoldList> ListAsync(OldGoldListRequest r, CancellationToken ct)
    {
        var show = FieldErrors.Clean(r.Show)?.ToUpperInvariant() ?? OldGoldShow.Open;
        var to = r.To ?? clock.TodayIst();
        var from = r.From ?? to.AddDays(-DefaultDays);
        var errors = new FieldErrors();
        if (!OldGoldShow.Values.Contains(show)) errors.Add(MessageCodes.ValidationError, "show");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
        errors.ThrowIfAny();

        // An open packet is listed whatever its day: the old ones are exactly those the owner must not miss.
        var where = show switch
        {
            OldGoldShow.Open => "l.place IN ('COUNTER', 'MISSING')",
            OldGoldShow.Difference => "l.taken_on BETWEEN @from AND @to AND k.needs_reason",
            OldGoldShow.All => "l.taken_on BETWEEN @from AND @to",
            OldGoldShow.Gone => "l.taken_on BETWEEN @from AND @to AND l.place IN ('MELTED', 'SOLD', 'USED')",
            _ => "l.taken_on BETWEEN @from AND @to AND l.place = @show", // SAFE, RETURNED, SENT: the values are the places
        };
        await using var conn = await db.OpenAsync(ct);
        var p = new { Branch = context.BranchId, from, to, show };
        var lots = (await conn.QueryAsync<OldGoldLotDto>(new CommandDefinition(
            $"SELECT {LotColumns} {LotFrom} WHERE l.branch_id = @Branch AND {where} ORDER BY l.taken_on DESC, l.id DESC", p, cancellationToken: ct))).AsList();
        // Per person over the days asked for, whatever the filter: a share of all they took, not of what is shown. Without bars:
        // their value is that of the packets in them, which are counted already.
        var people = (await conn.QueryAsync<OldGoldPerson>(new CommandDefinition($"""
            SELECT (SELECT u.full_name FROM core.users u WHERE u.id = l.taken_by) AS "Name", count(*)::int AS "Packets", sum(l.amount) AS "Amount",
                   (count(*) FILTER (WHERE l.place IN ('COUNTER', 'MISSING')))::int AS "Open", COALESCE(sum(k.diff_amount), 0) AS "DiffAmount"
            {LotFrom}
            WHERE l.branch_id = @Branch AND l.taken_on BETWEEN @from AND @to AND l.place <> 'RETURNED' AND l.invoice_id IS NOT NULL
            GROUP BY l.taken_by ORDER BY COALESCE(sum(k.diff_amount), 0), 1
            """, p, cancellationToken: ct))).AsList();
        return new OldGoldList(lots, people);
    }

    public async Task<OldGoldDetail> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var lot = await conn.QuerySingleOrDefaultAsync<OldGoldLotDto>(new CommandDefinition(
            $"SELECT {LotColumns} {LotFrom} WHERE l.id = @id AND l.branch_id = @Branch", new { id, Branch = context.BranchId }, cancellationToken: ct));
        if (lot is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        var checks = (await conn.QueryAsync<OldGoldCheckDto>(new CommandDefinition(
            $"{CheckSelect} WHERE c.lot_id = @id ORDER BY c.check_no", new { id }, cancellationToken: ct))).AsList();
        var moves = (await conn.QueryAsync<OldGoldMoveDto>(new CommandDefinition("""
            SELECT m.from_place AS "FromPlace", m.to_place AS "ToPlace", m.moved_at AS "MovedAt",
                   (SELECT u.full_name FROM core.users u WHERE u.id = m.moved_by) AS "MovedBy"
            FROM oldgold.lot_move m WHERE m.lot_id = @id ORDER BY m.id
            """, new { id }, cancellationToken: ct))).AsList();
        return new OldGoldDetail(lot, checks, moves);
    }
}
