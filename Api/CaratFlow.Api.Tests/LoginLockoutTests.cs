using Dapper;
using System.Net;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Sign-in slow-down and temporary block (LoginThrottle). The answer is always 401 LOGIN_FAILED, blocked or not.
/// A shop shares one IP: one person's mistakes block only that login from that IP. Only the trusted proxy may
/// say who the client is (X-Forwarded-For). Each test has its own host with a fake clock and its own logins.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class LoginLockoutTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private CaratFlowApp _app = null!;
    private HttpClient _http = null!;
    private TestClient Client => db.ClientA;

    public Task InitializeAsync()
    {
        _app = db.CreateClockedApp(_clock);
        _http = _app.CreateHttpsClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>Unique documentation-range addresses per test, so counters never mix between tests.</summary>
    private static string NewIp() => $"198.18.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(1, 254)}";

    private async Task<HttpStatusCode> TryAsync(string login, string password, string ip, string? forwardedFor = null)
    {
        var response = await _http.PostLoginFromAsync(Client.Code, login, password, ip, forwardedFor);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            Assert.Equal(MessageCodes.LoginFailed, (await response.ReadAsync<object>()).Messages.Single().Code);
        return response.StatusCode;
    }

    private async Task FailAsync(string login, string ip, int times, string? forwardedFor = null)
    {
        for (var i = 0; i < times; i++) Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(login, "wrong-password", ip, forwardedFor));
    }

    [Fact]
    public async Task Ten_failures_block_that_login_from_that_ip_only_and_the_block_expires()
    {
        var cashier = await db.CreateLoginAsync(Client, "CASHIER");
        var colleague = await db.CreateLoginAsync(Client, "CASHIER");
        var shopIp = NewIp();

        await FailAsync(cashier, shopIp, LoginThrottlePolicy.LoginIp.BlockAfter);

        // Blocked: even the right password gets the same 401 as a wrong one.
        Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(cashier, Client.Password, shopIp));
        // The colleague at the next counter (same shop IP) is not affected.
        Assert.Equal(HttpStatusCode.OK, await TryAsync(colleague, Client.Password, shopIp));
        // Nor is the cashier from another place (e.g. the owner's phone).
        Assert.Equal(HttpStatusCode.OK, await TryAsync(cashier, Client.Password, NewIp()));

        _clock.Advance(LoginThrottlePolicy.BlockFor + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(cashier, Client.Password, shopIp));
    }

    [Fact]
    public async Task One_login_attacked_from_many_ips_slows_down_then_blocks()
    {
        var owner = await db.CreateLoginAsync(Client, "OWNER");
        var ips = Enumerable.Range(0, 7).Select(_ => NewIp()).ToArray();

        // 20 failures spread so no single IP reaches its own block (≤ 9 per login + IP).
        for (var i = 0; i < LoginThrottlePolicy.Login.DelayAfter; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(owner, "wrong-password", ips[i % ips.Length]));
        Assert.Empty(_app.Delays.Requested);

        Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(owner, "wrong-password", ips[0]));
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(_app.Delays.Requested));

        for (var i = LoginThrottlePolicy.Login.DelayAfter + 1; i < LoginThrottlePolicy.Login.BlockAfter; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(owner, "wrong-password", ips[i % ips.Length]));
        Assert.Equal(LoginThrottlePolicy.MaxDelay, _app.Delays.Requested.Max());

        // Blocked everywhere now, even with the right password from a fresh address.
        Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(owner, Client.Password, NewIp()));

        _clock.Advance(LoginThrottlePolicy.BlockFor + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(owner, Client.Password, NewIp()));
    }

    [Fact]
    public async Task Guesses_sent_all_at_once_try_no_more_passwords_than_the_rule_allows()
    {
        var cashier = await db.CreateLoginAsync(Client, "CASHIER");
        var ip = NewIp();
        var (real, all) = (_app.PasswordChecks.Real, _app.PasswordChecks.All);

        // 40 in flight at a time: the test database allows 100 connections, and each attempt holds two.
        await using var diag = db.OpenControl(); // DIAG
        await diag.OpenAsync();
        async Task Note(string when) => await File.AppendAllTextAsync("/tmp/diag.txt", when + ": " + string.Join("; ",
            await diag.QueryAsync<string>("SELECT coalesce(datname,'-') || '/' || coalesce(usename,'-') || ' ' || state || ' ' || count(*) FROM pg_stat_activity WHERE backend_type = 'client backend' GROUP BY datname, usename, state ORDER BY count(*) DESC")) + "\n");
        await Note("before");
        using var gate = new SemaphoreSlim(40);
        var answers = await Task.WhenAll(Enumerable.Range(0, 100).Select(async _ =>
        {
            await gate.WaitAsync();
            try { return await TryAsync(cashier, "wrong-password", ip); }
            finally { gate.Release(); }
        }));

        await Note("after " + answers.Count(x => x != HttpStatusCode.Unauthorized) + " bad"); // DIAG
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Unauthorized, a));
        Assert.Equal(LoginThrottlePolicy.LoginIp.BlockAfter, _app.PasswordChecks.Real - real);
        // Blocked now: even the right password is not tried, and the answer is the same 401.
        Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(cashier, Client.Password, ip));
        Assert.Equal(LoginThrottlePolicy.LoginIp.BlockAfter, _app.PasswordChecks.Real - real);
        // Same work for every attempt, blocked or not (timing tells nothing): one comparison each.
        Assert.Equal(101, _app.PasswordChecks.All - all);
    }

    [Fact]
    public async Task A_busy_shop_behind_one_address_never_blocks_itself()
    {
        var counters = new List<string>();
        for (var i = 0; i < 10; i++) counters.Add(await db.CreateLoginAsync(Client, "CASHIER"));
        var shopIp = NewIp();

        // More correct sign-ins from one address than the per-address block (200), plus a few typing mistakes
        // that stay under the per-login block: a correct password takes its own count back.
        var perCounter = LoginThrottlePolicy.Ip.BlockAfter / counters.Count + 2;
        await Task.WhenAll(counters.Select(async login =>
        {
            for (var i = 0; i < perCounter; i++)
            {
                if (i % 5 == 0) Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(login, "typo-password", shopIp));
                Assert.Equal(HttpStatusCode.OK, await TryAsync(login, Client.Password, shopIp));
            }
        }));
    }

    [Fact]
    public async Task Only_the_trusted_proxy_may_name_the_client_ip()
    {
        var cashier = await db.CreateLoginAsync(Client, "CASHIER");
        const string blockedClient = "203.0.113.5";

        // Through NGINX (the trusted proxy): the forwarded address counts.
        await FailAsync(cashier, CaratFlowApp.TrustedProxy, LoginThrottlePolicy.LoginIp.BlockAfter, forwardedFor: blockedClient);
        Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(cashier, Client.Password, CaratFlowApp.TrustedProxy, blockedClient));
        // Another client behind the same proxy is someone else, not "the proxy's IP".
        Assert.Equal(HttpStatusCode.OK, await TryAsync(cashier, Client.Password, CaratFlowApp.TrustedProxy, "203.0.113.6"));

        // A direct caller cannot pick its address: its own header is ignored, its TCP address counts.
        var direct = NewIp();
        Assert.Equal(HttpStatusCode.OK, await TryAsync(cashier, Client.Password, direct, forwardedFor: "203.0.113.77"));
        await FailAsync(cashier, direct, LoginThrottlePolicy.LoginIp.BlockAfter, forwardedFor: "203.0.113.88");
        Assert.Equal(HttpStatusCode.Unauthorized, await TryAsync(cashier, Client.Password, direct, forwardedFor: "203.0.113.99"));
    }

    [Fact]
    public async Task Many_logins_tried_from_one_ip_block_that_ip()
    {
        var throttle = new LoginThrottle(new ControlDb(db.ControlConnectionString), _clock, new RecordingLoginDelay());
        var attacker = System.Net.IPAddress.Parse(NewIp());

        for (var i = 0; i < LoginThrottlePolicy.Ip.BlockAfter; i++)
            await throttle.CountAttemptAsync(LoginThrottle.KeysFor(Client.Code, $"guess{i}", attacker), CancellationToken.None);

        Assert.True((await throttle.CountAttemptAsync(LoginThrottle.KeysFor(Client.Code, "someone", attacker), CancellationToken.None)).Blocked);
        Assert.False((await throttle.CountAttemptAsync(
            LoginThrottle.KeysFor(Client.Code, "someone", System.Net.IPAddress.Parse(NewIp())), CancellationToken.None)).Blocked);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(19, 0)]
    [InlineData(20, 1)]
    [InlineData(21, 2)]
    [InlineData(22, 4)]
    [InlineData(23, 8)]
    [InlineData(49, 8)]
    public void Slow_down_doubles_from_the_threshold_up_to_eight_seconds(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), LoginThrottlePolicy.DelayFor(LoginThrottlePolicy.Login, failures));

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    public void Ip_keys_count_ipv6_by_its_64_prefix(string ip, string key) =>
        Assert.Equal(key, LoginThrottle.IpKey(System.Net.IPAddress.Parse(ip)));
}
