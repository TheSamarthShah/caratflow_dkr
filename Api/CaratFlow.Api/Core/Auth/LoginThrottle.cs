using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.DI;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Core.Auth;

/// <param name="DelayAfter">From this many failures in the window, each attempt waits (1 s, 2 s, 4 s, then 8 s).</param>
/// <param name="BlockAfter">At this many failures, every attempt fails for <see cref="LoginThrottlePolicy.BlockFor"/>.</param>
public sealed record ThrottleRule(string Scope, int DelayAfter, int BlockAfter);

/// <summary>
/// Thresholds. A shop's counters share one public IP, so only "this login from this IP" blocks quickly: a
/// cashier mistyping their own password never locks colleagues out. "This login from anywhere" slows down early
/// but blocks late, so a stranger cannot easily lock the owner out on purpose. "This IP, any login" catches
/// someone trying many logins.
/// </summary>
public static class LoginThrottlePolicy
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan BlockFor = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(8);

    public static readonly ThrottleRule LoginIp = new("LOGIN_IP", int.MaxValue, 10);
    public static readonly ThrottleRule Login = new("LOGIN", 20, 50);
    public static readonly ThrottleRule Ip = new("IP", 30, 200);

    public static readonly ThrottleRule[] All = [LoginIp, Login, Ip];

    public static TimeSpan DelayFor(ThrottleRule rule, int failures)
    {
        if (failures < rule.DelayAfter) return TimeSpan.Zero;
        var seconds = 1 << Math.Min(failures - rule.DelayAfter, 3); // 1, 2, 4, 8
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxDelay.TotalSeconds));
    }
}

/// <summary>How a slow-down waits. Replaced in tests so they don't sleep.</summary>
public interface ILoginDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken ct);
}

[Singleton]
public sealed class LoginDelay(TimeProvider time) : ILoginDelay
{
    // Task.Delay with a TimeProvider (.NET 8+): an async wait, no thread is blocked meanwhile.
    public Task DelayAsync(TimeSpan delay, CancellationToken ct) =>
        delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, time, ct);
}

/// <summary>The three counter keys of one attempt (SHA-256, see migration 004).</summary>
public sealed record ThrottleKeys(byte[] LoginIp, byte[] Login, byte[] Ip)
{
    public byte[] For(ThrottleRule rule) =>
        rule == LoginThrottlePolicy.LoginIp ? LoginIp : rule == LoginThrottlePolicy.Login ? Login : Ip;
}

/// <summary>
/// What counting one attempt answered: blocked or not (decided BEFORE any password is tried), and for which keys this very
/// attempt started a block (so a correct password can undo a block it started itself).
/// </summary>
public sealed record ThrottleGate(bool Blocked, IReadOnlySet<string> BlocksStarted)
{
    public bool Started(ThrottleRule rule) => BlocksStarted.Contains(rule.Scope);
}

/// <summary>
/// Sign-in counters in the control DB (they survive a restart and are shared by every API instance).
/// <para>
/// COUNT FIRST: every attempt is counted on its three keys in ONE statement before its password is checked, and the same
/// statement answers whether the keys were already blocked. Attempts that arrive at the same moment are counted one after the
/// other on the counter rows' locks, so no more passwords are tried than <see cref="LoginThrottlePolicy"/> allows. A correct
/// password then takes its own count back (<see cref="RecordSuccessAsync"/>): the counters still hold failures only, and a
/// busy shop behind one address never blocks itself.
/// </para>
/// The caller always answers the same 401 LOGIN_FAILED and does the same hashing work while blocked (against a stand-in
/// hash), so neither the message nor the timing reveals a block.
/// </summary>
[Scoped]
public sealed class LoginThrottle(ControlDb controlDb, TimeProvider time, ILoginDelay delay)
{
    private sealed record GateRow(string Scope, int PrevFailures, DateTimeOffset? PrevBlockedUntil, bool StartedBlock);

    /// <param name="ip">The client address AFTER forwarded-header processing (only the trusted proxy may set it).</param>
    public static ThrottleKeys KeysFor(string? clientCode, string? loginName, IPAddress? ip)
    {
        var login = $"{clientCode?.Trim().ToUpperInvariant()}/{loginName?.Trim().ToLowerInvariant()}";
        var address = IpKey(ip);
        return new ThrottleKeys(Hash($"LOGIN_IP|{login}|{address}"), Hash($"LOGIN|{login}"), Hash($"IP|{address}"));
    }

    // The count this attempt makes on an existing row: 1 when its window is over, else one more.
    private const string Counted = "(CASE WHEN t.window_start <= @WindowFloor THEN 1 ELSE t.failures + 1 END)";
    private const string BlockAt = "(CASE t.scope WHEN 'LOGIN_IP' THEN @BlockLoginIp WHEN 'LOGIN' THEN @BlockLogin ELSE @BlockIp END)";

    /// <summary>
    /// Counts the attempt on all three keys and says whether it is blocked, in ONE statement. The rows are locked in the order of
    /// the VALUES list (LOGIN_IP, LOGIN, IP), the same for every attempt, so two attempts never wait for each other in a circle.
    /// Reaching a block threshold starts the block and a fresh count, as before. <c>RETURNING old.*</c> (PostgreSQL 18: the row
    /// as it was before this statement) is what the block and the slow-down are decided from, exactly as when the counters were
    /// read first. Then waits the slow-down, if any.
    /// </summary>
    public async Task<ThrottleGate> CountAttemptAsync(ThrottleKeys keys, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<GateRow> rows;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            rows = (await conn.QueryAsync<GateRow>(new CommandDefinition($"""
                INSERT INTO control.login_throttle AS t (scope, key_hash, failures, window_start)
                VALUES ('LOGIN_IP', @LoginIp, 1, @Now), ('LOGIN', @Login, 1, @Now), ('IP', @Ip, 1, @Now)
                ON CONFLICT (scope, key_hash) DO UPDATE SET
                    failures      = CASE WHEN {Counted} >= {BlockAt} THEN 0 ELSE {Counted} END,
                    window_start  = CASE WHEN {Counted} >= {BlockAt} OR t.window_start <= @WindowFloor THEN @Now ELSE t.window_start END,
                    blocked_until = CASE WHEN {Counted} >= {BlockAt} THEN @BlockedUntil ELSE t.blocked_until END
                RETURNING new.scope AS "Scope",
                          CASE WHEN old.failures IS NULL OR old.window_start <= @WindowFloor THEN 0 ELSE old.failures END AS "PrevFailures",
                          old.blocked_until AS "PrevBlockedUntil",
                          (old.failures IS NOT NULL AND new.failures = 0) AS "StartedBlock"
                """, new
            {
                keys.LoginIp, keys.Login, keys.Ip,
                Now = now,
                WindowFloor = now - LoginThrottlePolicy.Window,
                BlockedUntil = now + LoginThrottlePolicy.BlockFor,
                BlockLoginIp = LoginThrottlePolicy.LoginIp.BlockAfter,
                BlockLogin = LoginThrottlePolicy.Login.BlockAfter,
                BlockIp = LoginThrottlePolicy.Ip.BlockAfter,
            }, cancellationToken: ct))).ToList();
        }

        var blocked = rows.Any(r => r.PrevBlockedUntil > now);
        var wait = TimeSpan.Zero;
        foreach (var rule in LoginThrottlePolicy.All)
        {
            var d = LoginThrottlePolicy.DelayFor(rule, rows.FirstOrDefault(r => r.Scope == rule.Scope)?.PrevFailures ?? 0);
            if (d > wait) wait = d;
        }
        await delay.DelayAsync(wait, ct);
        return new ThrottleGate(blocked, rows.Where(r => r.StartedBlock).Select(r => r.Scope).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// A correct password: this login's counters are cleared (as before), and the address takes back the one count this attempt
    /// made, so many correct sign-ins from one shop never add up to a block. A block this attempt started is undone.
    /// Same lock order as <see cref="CountAttemptAsync"/>, in one transaction.
    /// </summary>
    public async Task RecordSuccessAsync(ThrottleKeys keys, ThrottleGate gate, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var conn = await controlDb.OpenAsync(ct);
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM control.login_throttle WHERE scope = 'LOGIN_IP' AND key_hash = @LoginIp",
                new { keys.LoginIp }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM control.login_throttle WHERE scope = 'LOGIN' AND key_hash = @Login",
                new { keys.Login }, tx, cancellationToken: ct));
            await TakeBackAsync(conn, tx, LoginThrottlePolicy.Ip, keys.Ip, gate, ct);
            await tx.CommitAsync(ct);
        }
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM control.login_throttle
            WHERE window_start < @Stale AND (blocked_until IS NULL OR blocked_until < @Now)
            """, new { Now = now, Stale = now - TimeSpan.FromDays(1) }, cancellationToken: ct));
    }

    /// <summary>
    /// The password was right but sign-in stops for another reason (client suspended, branch not available): the attempt's own
    /// count goes back on all three keys and nothing else changes, as if it had never been counted.
    /// </summary>
    public async Task TakeBackAsync(ThrottleKeys keys, ThrottleGate gate, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var rule in LoginThrottlePolicy.All) await TakeBackAsync(conn, tx, rule, keys.For(rule), gate, ct);
        await tx.CommitAsync(ct);
    }

    private static Task TakeBackAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, ThrottleRule rule, byte[] key, ThrottleGate gate, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            UPDATE control.login_throttle
            SET failures      = CASE WHEN @Started THEN @BlockAfter - 1 ELSE GREATEST(failures - 1, 0) END,
                blocked_until = CASE WHEN @Started THEN NULL ELSE blocked_until END
            WHERE scope = @Scope AND key_hash = @Key
            """, new { rule.Scope, Key = key, Started = gate.Started(rule), rule.BlockAfter }, tx, cancellationToken: ct));

    /// <summary>IPv4 as is; IPv6 by its /64 prefix (one household or phone usually owns a whole /64, so
    /// counting single IPv6 addresses would let one attacker rotate through billions of them).</summary>
    public static string IpKey(IPAddress? ip)
    {
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}
