using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.DI;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Summary;

/// <summary>Values of <c>summary.message.status</c>.</summary>
public static class MessageStatus
{
    public const string Waiting = "WAITING";
    public const string Sending = "SENDING";
    public const string Sent = "SENT";
    public const string GivenUp = "GIVEN_UP";
    /// <summary>The API stopped in the middle and the sender can't tell what became of it. Never tried again.</summary>
    public const string Unknown = "UNKNOWN";
}

/// <summary>
/// The outbox of one client (D23). A try has three steps: claim the message (committed), send it, store the answer. So:
/// <list type="bullet">
/// <item>two API instances never send the same one: the claim locks the row, and the other skips it;</item>
/// <item>stopped after the claim: the claim runs out after <see cref="Claim"/>, and the sender is ASKED what became of the
/// message before anything is sent again. If it can't tell, the message ends as UNKNOWN and is never repeated;</item>
/// <item>a failure waits longer each time (<see cref="Pauses"/>) and is given up <see cref="GiveUpAfter"/> after the summary.</item>
/// </list>
/// </summary>
[Singleton]
public sealed class SummaryOutbox(ISummarySender sender, TimeProvider clock, ILogger<SummaryOutbox> logger)
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);
    /// <summary>Much longer than <see cref="SendLimit"/>, so a slow send is over before anyone else takes the message.</summary>
    public static readonly TimeSpan Claim = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SendLimit = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan[] Pauses =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3)];

    private sealed record Row(long Id, long BranchId, Guid MessageKey, string Body, string Status, int Tries, DateTimeOffset GiveUpAt, string? LastError, bool SendOn, string? Phone);

    /// <summary>Everything due now. An error in one message is logged and the next one goes on.</summary>
    public async Task RunAsync(NpgsqlDataSource client, string clientCode, long? onlyBranch, CancellationToken ct)
    {
        List<long> due;
        await using (var conn = await client.OpenConnectionAsync(ct))
        {
            // idx_summary_message_open holds only open messages.
            due = (await conn.QueryAsync<long>(new CommandDefinition("""
                SELECT id FROM summary.message
                WHERE status IN ('WAITING', 'SENDING') AND next_try_at <= @now AND (@onlyBranch::bigint IS NULL OR branch_id = @onlyBranch)
                ORDER BY next_try_at LIMIT 200
                """, new { now = clock.GetUtcNow(), onlyBranch }, cancellationToken: ct))).AsList();
        }
        foreach (var id in due)
        {
            try { await TryAsync(client, id, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError("Summary message {Id} of client {Client} failed: {Error}", id, clientCode, SummaryJob.Describe(e));
            }
        }
    }

    private async Task TryAsync(NpgsqlDataSource client, long id, CancellationToken ct)
    {
        if (await ClaimAsync(client, id, ct) is not { } message) return;

        SendResult result;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SendLimit);
        try
        {
            result = await sender.SendAsync(new OutgoingSummary(message.MessageKey, message.Phone!, message.Body), limit.Token);
        }
        // The API is stopping: store nothing, the claim runs out and the sender is asked.
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Only the kind of error: a provider's message may hold the number.
            result = new(await sender.FindAsync(message.MessageKey, ct), "SENDER_ERROR");
        }

        await using var conn = await client.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await ActAsync(tx, message.BranchId, ct);
        // Still our try? (Then nobody else touched it.)
        if (await LockAsync(tx, id, ct) is { Status: MessageStatus.Sending } now && now.Tries == message.Tries)
            await StoreAsync(tx, now, result, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Takes the message for one try; null when there is nothing to send (taken, ended, or sending is off).</summary>
    private async Task<Row?> ClaimAsync(NpgsqlDataSource client, long id, CancellationToken ct)
    {
        await using var conn = await client.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        if (await LockAsync(tx, id, ct, dueAt: now) is not { } row) return null;
        await ActAsync(tx, row.BranchId, ct);

        if (row.Status == MessageStatus.Sending)
        {
            // A claim that ran out: the API stopped in the middle. Ask, never guess. Under the row lock, so once.
            await StoreAsync(tx, row, new(await sender.FindAsync(row.MessageKey, ct), "INTERRUPTED"), ct);
            await tx.CommitAsync(ct);
            return null; // if it was not sent, it waits for its next try like after any other failure
        }
        if (now >= row.GiveUpAt)
        {
            await MoveAsync(tx, row, MessageStatus.GivenUp, now, row.LastError ?? "SENDING_OFF", ct);
            await tx.CommitAsync(ct);
            return null;
        }
        // Switched off meanwhile, or this server can't send: it waits, and is given up like any other.
        if (!sender.CanSend || !row.SendOn || row.Phone is null) return null;

        var claimed = row with { Tries = row.Tries + 1, Status = MessageStatus.Sending };
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE summary.message SET status = 'SENDING', tries = @Tries, next_try_at = @until WHERE id = @Id
            """, new { claimed.Tries, until = now + Claim, claimed.Id }, tx, cancellationToken: ct));
        await EventAsync(tx, claimed, "STARTED", null, now, ct);
        await tx.CommitAsync(ct);
        return claimed;
    }

    private async Task StoreAsync(NpgsqlTransaction tx, Row row, SendResult result, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        switch (result.State)
        {
            case SendState.Sent: await MoveAsync(tx, row, MessageStatus.Sent, now, null, ct); break;
            case SendState.Unknown: await MoveAsync(tx, row, MessageStatus.Unknown, now, result.Error, ct); break;
            case var _ when now >= row.GiveUpAt: await MoveAsync(tx, row, MessageStatus.GivenUp, now, result.Error, ct); break;
            default:
                var next = now + Pauses[Math.Min(Math.Max(row.Tries, 1), Pauses.Length) - 1];
                await tx.Connection!.ExecuteAsync(new CommandDefinition("""
                    UPDATE summary.message SET status = 'WAITING', next_try_at = @next, last_error = @Error WHERE id = @Id
                    """, new { next = next < row.GiveUpAt ? next : row.GiveUpAt, result.Error, row.Id }, tx, cancellationToken: ct));
                await EventAsync(tx, row, "FAILED", result.Error, now, ct);
                break;
        }
    }

    private static async Task MoveAsync(NpgsqlTransaction tx, Row row, string status, DateTimeOffset now, string? error, CancellationToken ct)
    {
        await tx.Connection!.ExecuteAsync(new CommandDefinition(
            "UPDATE summary.message SET status = @status, ended_at = @now, last_error = @error WHERE id = @Id",
            new { status, now, error, row.Id }, tx, cancellationToken: ct));
        await EventAsync(tx, row, status, error, now, ct);
    }

    private static Task EventAsync(NpgsqlTransaction tx, Row row, string name, string? error, DateTimeOffset now, CancellationToken ct) =>
        tx.Connection!.ExecuteAsync(new CommandDefinition(
            "INSERT INTO summary.message_event (message_id, try_no, event, error, at) VALUES (@Id, @Tries, @name, @error, @now)",
            new { row.Id, row.Tries, name, error, now }, tx, cancellationToken: ct));

    /// <summary>
    /// The row, locked. SKIP LOCKED: when another instance is busy with it, this one gets nothing instead of waiting. The
    /// phone is read here, from the settings as they are now; the message never stores it.
    /// </summary>
    private static Task<Row?> LockAsync(NpgsqlTransaction tx, long id, CancellationToken ct, DateTimeOffset? dueAt = null) =>
        tx.Connection!.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT m.id AS "Id", m.branch_id AS "BranchId", m.message_key AS "MessageKey", m.body AS "Body", m.status AS "Status",
                   m.tries AS "Tries", m.give_up_at AS "GiveUpAt", m.last_error AS "LastError",
                   COALESCE(s.send_on, FALSE) AS "SendOn", s.owner_phone AS "Phone"
            FROM summary.message m LEFT JOIN summary.setting s ON s.branch_id = m.branch_id
            WHERE m.id = @id AND m.status IN ('WAITING', 'SENDING') AND (@dueAt::timestamptz IS NULL OR m.next_try_at <= @dueAt)
            FOR UPDATE OF m SKIP LOCKED
            """, new { id, dueAt }, tx, cancellationToken: ct))!;

    private static Task ActAsync(NpgsqlTransaction tx, long branchId, CancellationToken ct) =>
        ClientDb.SetSessionContextAsync(tx, SummaryJob.Actor, branchId, ct);
}
