using System.Globalization;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Inventory.Counts;

/// <summary>
/// Stock counts (D20): start, scan, close, cancel. A count never changes stock. Everything is limited to the signed-in
/// branch (D2); another branch's count is a 404.
/// </summary>
[Scoped]
public sealed class StockCountService(TransactionRunner transactions, IClientContext context, TimeProvider clock)
{
    /// <summary>Starts a count. Its start list, one statement, is the moment "expected" is worked out from.</summary>
    public async Task<long> StartAsync(StockCountStartRequest request, CancellationToken ct)
    {
        try
        {
            return await transactions.ExecuteAsync(async (scope, token) =>
            {
                if (request.CategoryId is { } category && !await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                        "SELECT EXISTS (SELECT 1 FROM inventory.item_category WHERE id = @category)", new { category }, scope.Transaction, cancellationToken: token)))
                    AppErrors.Validation(MessageCodes.CategoryNotFound, field: "categoryId");

                var id = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition(
                    "INSERT INTO inventory.stock_count (branch_id, category_id, started_on) VALUES (@Branch, @CategoryId, @Today) RETURNING id",
                    new { Branch = context.BranchId, request.CategoryId, Today = clock.TodayIst() }, scope.Transaction, cancellationToken: token));
                await scope.Connection.ExecuteAsync(new CommandDefinition(
                    StockCountSql.InsertStart, new { Count = id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
                return id;
            }, ct);
        }
        // Two people starting at the same moment: the second insert waits for the first, then meets the index.
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == "ux_stock_count_open")
        {
            AppErrors.Conflict(MessageCodes.StockCountAlreadyOpen, inner: pg);
            throw; // unreachable
        }
    }

    /// <summary>
    /// One scan. Safe to send again: the same key answers what was stored. The same code again is stored as a repeat and
    /// not counted.
    /// </summary>
    public async Task<StockCountScanAnswer> ScanAsync(long id, StockCountScanRequest request, CancellationToken ct)
    {
        var code = StockCountCodes.Clean(request.Code);
        var errors = new FieldErrors();
        if (request.ScanKey is not { } key || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "scanKey");
        if (code is null) errors.Add(MessageCodes.FieldRequired, "code");
        errors.ThrowIfAny();

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            // The shared lock: any number of scans together, but never beside the closing, which locks FOR UPDATE.
            var head = await LockAsync(id, "SHARE", scope, token);

            // The key FIRST, before the status: a scan that was counted and whose answer was lost is counted, also when
            // the count was closed meanwhile.
            if (await ReadAnswerAsync(id, request.ScanKey!.Value, scope, token) is { } stored) return stored;
            if (head.Status != StockCountStatus.Open) ThrowEnded(id, head);

            // 0 rows = someone scanned this code before, or is saving it right now (then we waited for them): a repeat.
            // 0 rows again = the same key arrived twice at once: the other one stored it.
            if (await InsertAsync(false) == 0) await InsertAsync(true);
            return (await ReadAnswerAsync(id, request.ScanKey.Value, scope, token))!;

            Task<int> InsertAsync(bool repeat) => scope.Connection.ExecuteAsync(new CommandDefinition(StockCountSql.InsertScan, new
            {
                Count = id, request.ScanKey, CodeRead = code!.Value.Read, code.Value.Code, Repeat = repeat, request.Typed,
                WaitedMs = Math.Clamp(request.WaitedMs, 0, (long)TimeSpan.FromDays(30).TotalMilliseconds),
            }, scope.Transaction, cancellationToken: token));
        }, ct);
    }

    /// <summary>Closes the count and stores its result. True: it was closed before, nothing changed.</summary>
    public Task<bool> CloseAsync(long id, CancellationToken ct) => EndAsync(id, StockCountStatus.Closed, null, ct);

    /// <summary>
    /// Cancels the count. It stores the result too: otherwise somebody could cancel a count that looks bad and leave no trace.
    /// </summary>
    public Task<bool> CancelAsync(long id, StockCountCancelRequest request, CancellationToken ct)
    {
        var reason = FieldErrors.Clean(request.Reason);
        var errors = new FieldErrors();
        if (reason is null) errors.Add(MessageCodes.StockCountReasonRequired, "reason");
        errors.MaxLength("reason", reason, 200);
        errors.ThrowIfAny();
        return EndAsync(id, StockCountStatus.Cancelled, reason, ct);
    }

    /// <summary>
    /// One transaction, which must stay READ COMMITTED (PostgreSQL's and TransactionRunner's default):
    /// <list type="number">
    /// <item>lock the count FOR UPDATE: waits for every scan that is being saved. Scans that come while it waits share
    /// their lock and are saved too; from the moment it HAS the lock a new scan waits and is then refused;</item>
    /// <item>set the status;</item>
    /// <item>store the result with ONE <c>INSERT .. SELECT</c>. Under READ COMMITTED each statement gets its own fresh
    /// snapshot, so this one is taken AFTER the wait and sees those last scans, and all of it is one moment.</item>
    /// </list>
    /// Under REPEATABLE READ the snapshot would be the transaction's first statement (the set_config of D3), older than the
    /// lock: scans that committed while we waited would be lost from the result. No tag is locked: a sale at the same
    /// moment neither waits for this nor breaks it, it is simply before or after that snapshot.
    /// </summary>
    private Task<bool> EndAsync(long id, string status, string? reason, CancellationToken ct) =>
        transactions.ExecuteAsync(async (scope, token) =>
        {
            var head = await LockAsync(id, "UPDATE", scope, token);
            if (head.Status == status) return true;
            if (head.Status != StockCountStatus.Open) ThrowEnded(id, head);

            // ended_at and ended_by are set by the guard (migration 119).
            await scope.Connection.ExecuteAsync(new CommandDefinition(
                "UPDATE inventory.stock_count SET status = @status, ended_on = @Today, cancel_reason = @reason WHERE id = @id",
                new { id, status, reason, Today = clock.TodayIst() }, scope.Transaction, cancellationToken: token));
            await scope.Connection.ExecuteAsync(new CommandDefinition(
                StockCountSql.InsertResult, new { Count = id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
            return false;
        }, ct);

    private sealed record LockedCount(string Status, string? EndedBy, DateTimeOffset? EndedAt);

    /// <param name="mode">SHARE or UPDATE: ours, never input.</param>
    private async Task<LockedCount> LockAsync(long id, string mode, ClientWriteScope scope, CancellationToken ct)
    {
        // OF c: only the count is locked, not the user's row.
        var head = await scope.Connection.QuerySingleOrDefaultAsync<LockedCount>(new CommandDefinition($"""
            SELECT c.status AS "Status", (SELECT u.full_name FROM core.users u WHERE u.id = c.ended_by) AS "EndedBy", c.ended_at AS "EndedAt"
            FROM inventory.stock_count c WHERE c.id = @id AND c.branch_id = @Branch FOR {mode} OF c
            """, new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: ct));
        if (head is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return head;
    }

    private static readonly TimeZoneInfo India = TimeZoneInfo.FindSystemTimeZoneById(GridQuerySql.BusinessTimeZone);

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowEnded(long id, LockedCount head) => AppErrors.Conflict(MessageCodes.StockCountEnded, new
    {
        no = id, by = head.EndedBy,
        at = head.EndedAt is { } at ? TimeZoneInfo.ConvertTime(at, India).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "",
    });

    /// <summary>The stored scan with this key as its answer, or null. Details only of this branch's pieces.</summary>
    private Task<StockCountScanAnswer?> ReadAnswerAsync(long id, Guid key, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.QuerySingleOrDefaultAsync<StockCountScanAnswer>(new CommandDefinition($"""
            SELECT s.code AS "Code", s.answer AS "Answer", s.is_repeat AS "Repeat", first.read_at AS "FirstAt", u.full_name AS "FirstBy",
                   cat.name AS "CategoryName", p.code AS "PurityCode", t.gross_wt AS "GrossWt",
                   CASE WHEN s.answer = 'SOLD' THEN
                       (SELECT i.invoice_no FROM sales.invoice i WHERE mv.ref_doc_type = 'sales.invoice' AND i.id = mv.ref_doc_id)
                        WHEN s.answer = 'SENT_BACK' THEN
                       (SELECT r.return_no FROM purchase.goods_return r WHERE mv.ref_doc_type = 'purchase.goods_return' AND r.id = mv.ref_doc_id) END AS "BillNo",
                   CASE WHEN s.answer = 'REMOVED' THEN t.removed_reason END AS "RemovedReason"
            FROM inventory.stock_count_scan s
            LEFT JOIN inventory.stock_count_scan first ON s.is_repeat AND first.count_id = s.count_id AND first.code = s.code AND NOT first.is_repeat
            LEFT JOIN core.users u ON u.id = first.created_by
            LEFT JOIN inventory.tag t ON t.id = s.tag_id AND t.branch_id = @Branch AND s.answer <> 'OTHER_BRANCH'
            LEFT JOIN inventory.item_category cat ON cat.id = t.category_id
            LEFT JOIN core.metal_purities p ON p.id = t.purity_id
            LEFT JOIN LATERAL ({StockCountSql.LatestMovement}) mv ON TRUE
            WHERE s.count_id = @id AND s.scan_key = @key
            """, new { id, key, Branch = context.BranchId }, scope.Transaction, cancellationToken: ct));
}
