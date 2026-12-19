using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.DI;
using Dapper;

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
/// Failed sign-in counters in the control DB (they survive a restart and are shared by every API instance).
/// The caller always answers the same 401 LOGIN_FAILED and still verifies the password while blocked,
/// so neither the message nor the timing reveals a block.
/// </summary>
[Scoped]
public sealed class LoginThrottle(ControlDb controlDb, TimeProvider time, ILoginDelay delay)
{
    private sealed record Row(string Scope, int Failures, DateTimeOffset WindowStart, DateTimeOffset? BlockedUntil);

    /// <param name="ip">The client address AFTER forwarded-header processing (only the trusted proxy may set it).</param>
    public static ThrottleKeys KeysFor(string? clientCode, string? loginName, IPAddress? ip)
    {
        var login = $"{clientCode?.Trim().ToUpperInvariant()}/{loginName?.Trim().ToLowerInvariant()}";
        var address = IpKey(ip);
        return new ThrottleKeys(Hash($"LOGIN_IP|{login}|{address}"), Hash($"LOGIN|{login}"), Hash($"IP|{address}"));
    }

    /// <summary>Waits the slow-down (if any) and says whether this attempt is blocked.</summary>
    public async Task<bool> BeforeAttemptAsync(ThrottleKeys keys, CancellationToken ct)
    {
        List<Row> rows;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            rows = (await conn.QueryAsync<Row>(new CommandDefinition("""
                SELECT scope, failures, window_start, blocked_until FROM control.login_throttle
                WHERE (scope = 'LOGIN_IP' AND key_hash = @LoginIp)
                   OR (scope = 'LOGIN' AND key_hash = @Login)
                   OR (scope = 'IP' AND key_hash = @Ip)
                """, new { keys.LoginIp, keys.Login, keys.Ip }, cancellationToken: ct))).ToList();
        }

        var now = time.GetUtcNow();
        var blocked = rows.Any(r => r.BlockedUntil > now);
        var wait = TimeSpan.Zero;
        foreach (var rule in LoginThrottlePolicy.All)
        {
            var row = rows.FirstOrDefault(r => r.Scope == rule.Scope);
            var failures = row is not null && row.WindowStart > now - LoginThrottlePolicy.Window ? row.Failures : 0;
            var d = LoginThrottlePolicy.DelayFor(rule, failures);
            if (d > wait) wait = d;
        }
        await delay.DelayAsync(wait, ct);
        return blocked;
    }

    /// <summary>Counts a failure on all three keys; reaching a block threshold starts a block and a fresh count.</summary>
    public async Task RecordFailureAsync(ThrottleKeys keys, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var conn = await controlDb.OpenAsync(ct);
        foreach (var rule in LoginThrottlePolicy.All)
        {
            // One atomic upsert per key, so parallel failures never lose a count. A window that has passed
            // starts again at 1. The block resets the count: after it, the user gets the full allowance again.
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO control.login_throttle AS t (scope, key_hash, failures, window_start)
                VALUES (@Scope, @Key, 1, @Now)
                ON CONFLICT (scope, key_hash) DO UPDATE SET
                    failures     = CASE WHEN t.window_start <= @WindowFloor THEN 1 ELSE t.failures + 1 END,
                    window_start = CASE WHEN t.window_start <= @WindowFloor THEN @Now ELSE t.window_start END;
                UPDATE control.login_throttle
                SET blocked_until = @BlockedUntil, failures = 0, window_start = @Now
                WHERE scope = @Scope AND key_hash = @Key AND failures >= @BlockAfter;
                """, new
            {
                rule.Scope,
                Key = keys.For(rule),
                Now = now,
                WindowFloor = now - LoginThrottlePolicy.Window,
                BlockedUntil = now + LoginThrottlePolicy.BlockFor,
                rule.BlockAfter,
            }, cancellationToken: ct));
        }
    }

    /// <summary>A correct sign-in clears this login's counters (not the IP's) and tidies long-dead rows.</summary>
    public async Task RecordSuccessAsync(ThrottleKeys keys, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var conn = await controlDb.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM control.login_throttle
            WHERE (scope = 'LOGIN_IP' AND key_hash = @LoginIp) OR (scope = 'LOGIN' AND key_hash = @Login);
            DELETE FROM control.login_throttle
            WHERE window_start < @Stale AND (blocked_until IS NULL OR blocked_until < @Now);
            """, new { keys.LoginIp, keys.Login, Now = now, Stale = now - TimeSpan.FromDays(1) }, cancellationToken: ct));
    }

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
