using System.Data;
using System.Text.Json;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Core.Clients;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CaratFlow.Api.Summary;

/// <summary>
/// Writes what is due and sends what waits (D23), without a request and without a user: client and branch are handed in
/// explicitly, and every row is written as the system actor <see cref="Actor"/>, which nobody can sign in with.
/// <para>
/// Nothing is remembered between two runs: what is due is read from the database every time. So a restart needs nothing, a
/// server that was off writes the missing days in order, and two API instances are kept apart by the unique constraint on
/// (branch, day): the second one's insert fails and it goes on.
/// </para>
/// </summary>
[Singleton]
public sealed class SummaryJob(
    ControlDb control, IDbConnectionFactory factory, SummaryOutbox outbox, SummaryMessageText text,
    IOptions<ClientModeOptions> mode, TimeProvider clock, ILogger<SummaryJob> logger)
{
    /// <summary>core.users.id of the system actor (client seed 003).</summary>
    public const string Actor = "SYSTEM:SUMMARY";

    /// <summary>Missing days written per branch in one run; the next run (30 seconds later) goes on.</summary>
    private const int DaysPerRun = 7;

    private sealed record DueRow(long BranchId, DateOnly? StartsOn, DateOnly? LastDay, TimeOnly? SendAt, bool ClosedToday);

    /// <summary>Every active client. An error in one client, or one branch, never stops the others.</summary>
    /// <param name="onlyClients">The tests' own clients; null = all.</param>
    public async Task RunAsync(CancellationToken ct, params string[] onlyClients)
    {
        List<ClientDbRow> clients;
        await using (var conn = await control.OpenAsync(ct))
        {
            clients = (await conn.QueryAsync<ClientDbRow>(new CommandDefinition("""
                SELECT id, code, db_name FROM control.client
                WHERE status = 'ACTIVE' AND (@single::text IS NULL OR code = @single) ORDER BY id
                """, new { single = mode.Value.SingleClientCode }, cancellationToken: ct))).AsList();
        }
        foreach (var client in clients.Where(c => onlyClients.Length == 0 || onlyClients.Contains(c.Code)))
        {
            try { await RunClientAsync(client, null, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError("Day summaries of client {Client} failed: {Error}", client.Code, Describe(e));
            }
        }
    }

    /// <param name="onlyBranch">One branch (the tests); null = every active one.</param>
    public async Task RunClientAsync(ClientDbRow client, long? onlyBranch, CancellationToken ct)
    {
        var db = factory.DataSourceFor(client.DbName);
        // First what is waiting: a message given up now is named by the summary written next.
        await outbox.RunAsync(db, client.Code, onlyBranch, ct);

        List<DueRow> branches;
        await using (var conn = await db.OpenConnectionAsync(ct))
            branches = (await conn.QueryAsync<DueRow>(new CommandDefinition(SummarySql.Due, new { today = clock.TodayIst() }, cancellationToken: ct))).AsList();

        var written = 0;
        foreach (var branch in branches.Where(b => onlyBranch is null || b.BranchId == onlyBranch))
        {
            try { written += await RunBranchAsync(db, branch, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError("Day summary of client {Client}, branch {Branch} failed: {Error}", client.Code, branch.BranchId, Describe(e));
            }
        }
        if (written > 0) await outbox.RunAsync(db, client.Code, onlyBranch, ct);
    }

    private async Task<int> RunBranchAsync(NpgsqlDataSource db, DueRow branch, CancellationToken ct)
    {
        var now = clock.GetUtcNow().ToIst();
        var today = DateOnly.FromDateTime(now);
        if (branch.StartsOn is not { } startsOn)
        {
            await StartAsync(db, branch.BranchId, today, ct); // the next run finds it
            return 0;
        }

        var written = 0;
        var day = branch.LastDay?.AddDays(1) ?? startsOn;
        for (; day <= today && written < DaysPerRun; day = day.AddDays(1))
        {
            var because = day < today ? "LATER"
                : branch.ClosedToday ? "CLOSED"
                : TimeOnly.FromDateTime(now) >= (branch.SendAt ?? SummarySettings.DefaultSendAt) ? "TIME" : null;
            if (because is null || !await WriteAsync(db, branch.BranchId, startsOn, day, because, ct)) break;
            written++;
        }
        return written;
    }

    /// <summary>The branch's first day: never changed afterwards, whoever comes first.</summary>
    private static async Task StartAsync(NpgsqlDataSource db, long branchId, DateOnly today, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await ClientDb.SetSessionContextAsync(tx, Actor, branchId, ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO summary.branch_start (branch_id, starts_on) VALUES (@branchId, @today) ON CONFLICT DO NOTHING",
            new { branchId, today }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }

    /// <summary>One summary, what it counted and its message, in one transaction. False: another instance wrote it.</summary>
    private async Task<bool> WriteAsync(NpgsqlDataSource db, long branchId, DateOnly startsOn, DateOnly day, string because, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        // REPEATABLE READ: every query sees the same moment (SummaryBuilder).
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await ClientDb.SetSessionContextAsync(tx, Actor, branchId, ct);

        var setting = await conn.QuerySingleAsync<(string Branch, decimal? Limit, bool SendOn)>(new CommandDefinition("""
            SELECT b.name, s.discount_limit, COALESCE(s.send_on AND s.owner_phone IS NOT NULL, FALSE)
            FROM core.branches b LEFT JOIN summary.setting s ON s.branch_id = b.id WHERE b.id = @branchId
            """, new { branchId }, tx, cancellationToken: ct));
        var (content, items) = await SummaryBuilder.BuildAsync(
            tx, branchId, startsOn, day, setting.Limit ?? SummarySettings.DefaultDiscountLimit, setting.SendOn, ct);
        var now = clock.GetUtcNow();

        long id;
        try
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO summary.day_summary (branch_id, business_day, written_because, written_at, content_version, content)
                VALUES (@branchId, @day, @because, @now, @Version, @json::jsonb) RETURNING id
                """, new { branchId, day, because, now, SummaryContent.Version, json = JsonSerializer.Serialize(content, JsonSerializerOptions.Web) },
                tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure)
        {
            return false;
        }

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO summary.day_item (kind, ref_id, summary_id, late)
            SELECT k, r, @id, l FROM unnest(@kinds, @ids, @lates) AS t(k, r, l)
            """, new
        {
            id, kinds = items.Select(i => i.Kind).ToArray(), ids = items.Select(i => i.Id).ToArray(), lates = items.Select(i => i.Day < day).ToArray(),
        }, tx, cancellationToken: ct));

        // A quiet day is sent too: silence must mean that something is wrong. Only days long past get none: a server that
        // was off for a week must not send seven messages at once. The next message says that one is missing.
        if (setting.SendOn && day >= clock.TodayIst().AddDays(-1))
        {
            var body = await text.WriteAsync(setting.Branch, day, now, content, ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO summary.message (summary_id, branch_id, message_key, body, next_try_at, give_up_at, created_at)
                VALUES (@id, @branchId, @key, @body, @now, @giveUp, @now)
                """, new { id, branchId, key = Guid.NewGuid(), body, now, giveUp = now + SummaryOutbox.GiveUpAfter }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>For the log: the kind of error and PostgreSQL's own words, never a row's values or a provider's text.</summary>
    internal static string Describe(Exception e) =>
        e is PostgresException p ? $"{p.SqlState} {p.MessageText}" : e.GetType().Name;
}

/// <summary>Runs <see cref="SummaryJob"/> every 30 seconds while the API is up. BackgroundService: started after the host, stopped with it.</summary>
public sealed class SummaryWorker(SummaryJob job, TimeProvider clock, ILogger<SummaryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // PeriodicTimer: waits between runs, never starts a second run while one is still busy.
        using var timer = new PeriodicTimer(Every, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await job.RunAsync(stoppingToken); }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Day summaries: {Error}", SummaryJob.Describe(e)); // e.g. the control database is restarting
            }
        }
    }
}
