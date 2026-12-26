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
/// Old gold that leaves the safe (D22, step 2), this branch only. As in <see cref="OldGoldService"/> the database decides: migration
/// 131 numbers a batch, copies the last weighings, works out the loss, moves the packets and makes the bar's packet. No money is
/// booked here: a sale needs its own tax invoice, and a refiner's charge its own payment.
/// </summary>
[Scoped]
public sealed class OldGoldBatchService(IClientDb db, TransactionRunner transactions, IClientContext context, TimeProvider clock)
{
    private const int YoungDays = 7, MaxLots = 500, MaxDays = 366, DefaultDays = 90;

    private const string BatchSelect = """
        SELECT g.id AS "Id", g.batch_no AS "BatchNo", p.name AS "PartyName", g.metal_type AS "MetalType", g.business_day AS "SentOn",
               (SELECT u.full_name FROM core.users u WHERE u.id = g.sent_by) AS "SentBy", g.paper_no AS "PaperNo", g.note AS "Note",
               s.packets AS "Packets", s.gross AS "GrossWt", s.fine AS "FineWt", s.amount AS "Amount",
               w.outcome AS "Outcome", w.business_day AS "DoneOn", (SELECT u.full_name FROM core.users u WHERE u.id = w.done_by) AS "DoneBy",
               w.bar_wt AS "BarWt", w.touch_percent AS "TouchPercent", w.fine_wt AS "FineBackWt", w.loss_wt AS "LossWt",
               round(w.loss_wt * 100 / NULLIF(w.expected_fine_wt, 0), 2) AS "LossPercent", w.charges AS "Charges", w.sale_amount AS "SaleAmount",
               w.paper_no AS "ResultPaperNo", w.note AS "ResultNote", (SELECT l.lot_no FROM oldgold.lot l WHERE l.batch_id = g.id) AS "BarNo"
        FROM oldgold.batch g
        JOIN core.parties p ON p.id = g.party_id
        CROSS JOIN LATERAL (SELECT count(*)::int AS packets, sum(x.gross_wt) AS gross, sum(x.fine_wt) AS fine, sum(x.amount) AS amount
                            FROM oldgold.batch_lot x WHERE x.batch_id = g.id) s
        LEFT JOIN oldgold.batch_result w ON w.batch_id = g.id
        """;

    public async Task<OldGoldSafe> SafeAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var lots = (await conn.QueryAsync<OldGoldSafeLot>(new CommandDefinition("""
            SELECT l.id AS "Id", l.lot_no AS "LotNo", l.metal_type AS "MetalType", l.taken_on AS "TakenOn", l.description AS "Description",
                   l.batch_id IS NOT NULL AS "Bar", k.gross_wt AS "GrossWt", k.fine_wt AS "FineWt", l.amount AS "Amount"
            FROM oldgold.lot l
            CROSS JOIN LATERAL (SELECT c.gross_wt, c.fine_wt FROM oldgold.lot_check c WHERE c.lot_id = l.id AND c.found ORDER BY c.check_no DESC LIMIT 1) k
            WHERE l.branch_id = @Branch AND l.place = 'SAFE'
            ORDER BY l.metal_type, l.taken_on, l.id
            """, new { Branch = context.BranchId }, cancellationToken: ct))).AsList();
        return new OldGoldSafe(clock.TodayIst(), YoungDays, lots);
    }

    /// <summary>Packets out of the safe, all or none. The same key again answers the stored batch.</summary>
    public async Task<OldGoldBatchAnswer> SendAsync(OldGoldSendRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.BatchKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "batchKey");
        if (r.PartyId is null) errors.Add(MessageCodes.FieldRequired, "partyId");
        // Sorted: every batch locks its packets in id order, as a void does (migration 131, "LOCKS").
        var lotIds = (r.LotIds ?? []).Distinct().Order().ToArray();
        if (lotIds.Length == 0) errors.Add(MessageCodes.FieldRequired, "lotIds");
        else if (lotIds.Length > MaxLots) errors.Add(MessageCodes.ValidationError, "lotIds");
        var (paperNo, note) = (FieldErrors.Clean(r.PaperNo), FieldErrors.Clean(r.Note));
        errors.MaxLength("paperNo", paperNo, 60);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();

        const string stored = "SELECT g.id FROM oldgold.batch g WHERE g.batch_key = @key AND g.sent_by = @User AND g.branch_id = @Branch";
        var day = clock.TodayIst();
        return await OnceAsync(stored, r.BatchKey!.Value, ct, async (scope, token) =>
        {
            if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT EXISTS (SELECT 1 FROM core.parties p WHERE p.id = @PartyId AND p.is_active AND (p.branch_id IS NULL OR p.branch_id = @Branch))
                    """, new { r.PartyId, Branch = context.BranchId }, scope.Transaction, cancellationToken: token)))
                AppErrors.Validation(MessageCodes.OldGoldPartyInvalid, "partyId");
            var metals = (await scope.Connection.QueryAsync<string>(new CommandDefinition(
                "SELECT l.metal_type FROM oldgold.lot l WHERE l.id = ANY(@lotIds) AND l.branch_id = @Branch",
                new { lotIds, Branch = context.BranchId }, scope.Transaction, cancellationToken: token))).AsList();
            if (metals.Count != lotIds.Length) AppErrors.NotFound(MessageCodes.NotFound); // another branch's packet reads as missing
            if (metals.Distinct().Count() > 1) AppErrors.Validation(MessageCodes.OldGoldOneMetal, "lotIds");

            var id = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO oldgold.batch (branch_id, batch_key, party_id, metal_type, paper_no, note, business_day)
                VALUES (@Branch, @BatchKey, @PartyId, @Metal, @paperNo, @note, @day) RETURNING id
                """, new { Branch = context.BranchId, r.BatchKey, r.PartyId, Metal = metals[0], paperNo, note, day }, scope.Transaction, cancellationToken: token));
            // One statement per packet keeps the order of the locks; a shop sends a handful, not thousands.
            foreach (var lotId in lotIds)
                await scope.Connection.ExecuteAsync(new CommandDefinition("INSERT INTO oldgold.batch_lot (batch_id, lot_id) VALUES (@id, @lotId)",
                    new { id, lotId }, scope.Transaction, cancellationToken: token));
            return id;
        });
    }

    /// <summary>What became of a batch. A second, different result is refused; the same key again answers the stored one.</summary>
    public async Task<OldGoldBatchAnswer> FinishAsync(long id, OldGoldResultRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (r.ResultKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "resultKey");
        var outcome = FieldErrors.Clean(r.Outcome)?.ToUpperInvariant();
        if (outcome is null) errors.Add(MessageCodes.FieldRequired, "outcome");
        else if (!OldGoldOutcomes.All.Contains(outcome)) errors.Add(MessageCodes.ValidationError, "outcome");
        var (melted, sold) = (outcome == OldGoldOutcomes.Melted, outcome == OldGoldOutcomes.Sold);
        if (melted)
        {
            Positive("barWt", r.BarWt, 12, 3);
            Positive("touchPercent", r.TouchPercent, 6, 3);
            if (r.TouchPercent > 100) errors.Add(MessageCodes.ValidationError, "touchPercent");
        }
        if (sold) Positive("saleAmount", r.SaleAmount, 14, 2);
        errors.Decimal("charges", r.Charges, 14, 2);
        var (paperNo, note) = (FieldErrors.Clean(r.PaperNo), FieldErrors.Clean(r.Note));
        errors.MaxLength("paperNo", paperNo, 60);
        errors.MaxLength("note", note, 500);
        errors.ThrowIfAny();

        void Positive(string field, decimal? value, int precision, int scale)
        {
            if (value is null) errors.Add(MessageCodes.FieldRequired, field);
            else if (value <= 0) errors.Add(MessageCodes.ValueMustBePositive, field);
            else errors.Decimal(field, value, precision, scale);
        }

        const string stored = """
            SELECT w.batch_id FROM oldgold.batch_result w JOIN oldgold.batch g ON g.id = w.batch_id
            WHERE w.result_key = @key AND w.done_by = @User AND g.branch_id = @Branch
            """;
        var day = clock.TodayIst();
        return await OnceAsync(stored, r.ResultKey!.Value, ct, async (scope, token) =>
        {
            if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM oldgold.batch WHERE id = @id AND branch_id = @Branch)", new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token)))
                AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
            // Only the figures that belong to the outcome: a weight left in the form when "sold" was chosen is not stored.
            await scope.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO oldgold.batch_result (batch_id, result_key, business_day, outcome, bar_wt, touch_percent, charges, sale_amount, paper_no, note)
                VALUES (@id, @ResultKey, @day, @outcome, @BarWt, @TouchPercent, @Charges, @SaleAmount, @paperNo, @note)
                """, new
            {
                id, r.ResultKey, day, outcome, BarWt = melted ? r.BarWt : null, TouchPercent = melted ? r.TouchPercent : null,
                Charges = r.Charges ?? 0m, SaleAmount = sold ? r.SaleAmount : null, paperNo, note,
            }, scope.Transaction, cancellationToken: token));
            return id;
        });
    }

    /// <summary>
    /// One write that can be sent again: a stored key is answered, also when it was stored by the same request at the same moment
    /// (then this one fails on whatever the first one changed, and the key is there).
    /// </summary>
    private async Task<OldGoldBatchAnswer> OnceAsync(string storedSql, Guid key, CancellationToken ct, Func<ClientWriteScope, CancellationToken, Task<long>> write)
    {
        async Task<long?> StoredAsync()
        {
            await using var conn = await db.OpenAsync(ct);
            return await conn.ExecuteScalarAsync<long?>(new CommandDefinition(storedSql, new { key, User = context.UserId, Branch = context.BranchId }, cancellationToken: ct));
        }

        if (await StoredAsync() is { } before) return new OldGoldBatchAnswer(await GetAsync(before, ct), true);
        try
        {
            return new OldGoldBatchAnswer(await GetAsync(await transactions.ExecuteAsync(write, ct), ct), false);
        }
        catch (Exception ex) when (ex is PostgresException or AppException)
        {
            if (await StoredAsync() is { } first) return new OldGoldBatchAnswer(await GetAsync(first, ct), true);
            throw;
        }
    }

    public async Task<OldGoldBatchDetail> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var batch = await conn.QuerySingleOrDefaultAsync<OldGoldBatchDto>(new CommandDefinition(
            $"{BatchSelect} WHERE g.id = @id AND g.branch_id = @Branch", new { id, Branch = context.BranchId }, cancellationToken: ct));
        if (batch is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        var lots = (await conn.QueryAsync<OldGoldBatchLot>(new CommandDefinition("""
            SELECT x.lot_id AS "LotId", l.lot_no AS "LotNo", l.taken_on AS "TakenOn", x.gross_wt AS "GrossWt", x.fine_wt AS "FineWt", x.amount AS "Amount"
            FROM oldgold.batch_lot x JOIN oldgold.lot l ON l.id = x.lot_id WHERE x.batch_id = @id ORDER BY x.lot_id
            """, new { id }, cancellationToken: ct))).AsList();
        return new OldGoldBatchDetail(batch, lots);
    }

    public async Task<OldGoldBatchList> ListAsync(OldGoldBatchListRequest r, CancellationToken ct)
    {
        var show = FieldErrors.Clean(r.Show)?.ToUpperInvariant() ?? "OUT";
        var today = clock.TodayIst();
        var to = r.To ?? today;
        var from = r.From ?? to.AddDays(-DefaultDays);
        var errors = new FieldErrors();
        if (show is not ("OUT" or "ALL")) errors.Add(MessageCodes.ValidationError, "show");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
        errors.ThrowIfAny();

        await using var conn = await db.OpenAsync(ct);
        var p = new { Branch = context.BranchId, from, to };
        var batches = (await conn.QueryAsync<OldGoldBatchDto>(new CommandDefinition(
            $"{BatchSelect} WHERE g.branch_id = @Branch AND {(show == "OUT" ? "w.batch_id IS NULL" : "g.business_day BETWEEN @from AND @to")} ORDER BY g.business_day DESC, g.id DESC",
            p, cancellationToken: ct))).AsList();
        // The percentage is of the sums, never an average of percentages: a big batch must weigh more than a small one.
        var receivers = (await conn.QueryAsync<OldGoldReceiver>(new CommandDefinition("""
            SELECT p.name AS "Name", count(*)::int AS "Batches", sum(w.expected_fine_wt) AS "ExpectedWt", sum(w.fine_wt) AS "BackWt", sum(w.loss_wt) AS "LossWt",
                   round(sum(w.loss_wt) * 100 / NULLIF(sum(w.expected_fine_wt), 0), 2) AS "LossPercent"
            FROM oldgold.batch g JOIN oldgold.batch_result w ON w.batch_id = g.id JOIN core.parties p ON p.id = g.party_id
            WHERE g.branch_id = @Branch AND g.business_day BETWEEN @from AND @to AND w.outcome = 'MELTED'
            GROUP BY p.id, p.name ORDER BY 6 DESC NULLS LAST, 1
            """, p, cancellationToken: ct))).AsList();
        return new OldGoldBatchList(today, batches, receivers);
    }

    public async Task UseAsync(long id, OldGoldReasonRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var reason = FieldErrors.Clean(request.Reason);
        errors.Required("reason", reason);
        errors.MaxLength("reason", reason, 500);
        errors.ThrowIfAny();
        var day = clock.TodayIst();

        async Task<string?> StoredAsync()
        {
            await using var conn = await db.OpenAsync(ct);
            return await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
                SELECT e.reason FROM oldgold.lot_use e JOIN oldgold.lot l ON l.id = e.lot_id WHERE e.lot_id = @id AND l.branch_id = @Branch
                """, new { id, Branch = context.BranchId }, cancellationToken: ct));
        }

        try
        {
            await transactions.ExecuteAsync(async (scope, token) =>
            {
                if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                        "SELECT EXISTS (SELECT 1 FROM oldgold.lot WHERE id = @id AND branch_id = @Branch)", new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token)))
                    AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
                await scope.Connection.ExecuteAsync(new CommandDefinition("INSERT INTO oldgold.lot_use (lot_id, business_day, reason) VALUES (@id, @day, @reason)",
                    new { id, day, reason }, scope.Transaction, cancellationToken: token));
            }, ct);
        }
        catch (Exception ex) when (ex is PostgresException or AppException)
        {
            if (await StoredAsync() is not { } stored) throw;
            if (stored != reason) AppErrors.Conflict(MessageCodes.OldGoldAlreadyUsed); // a repeat with the same words: it is done
        }
    }
}
