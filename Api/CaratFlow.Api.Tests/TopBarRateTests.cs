using System.Net;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Rates;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// GET /api/rates/current (M3): the top bar's rates in force now for this branch, through RateRepository.CurrentAsync.
/// The top-bar purities are fixed (22K, 18K, fine silver) and shared by the whole test run, and rates are add-only. So
/// each test runs on its own clock, years away from real time and from the other tests, and on its own new branch:
/// what a test adds for its branch is newer than anything else that branch can see, and never reaches another test.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TopBarRateTests(PostgresFixture db)
{
    private TestClient Client => db.ClientA;
    private static readonly string[] Codes = ["AU916", "AU750", "AG999"];

    /// <summary>A day far ahead, one per test, at 12:00 UTC (17:30 IST: the same calendar day in India).</summary>
    private static DateTimeOffset Window(int year) => new(year, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private async Task<long> NewBranchAsync()
    {
        var code = $"TB{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>(
            "INSERT INTO core.branches (code, name, state_code) VALUES (@code, @code, '24') RETURNING id", new { code });
    }

    private async Task AddRateAsync(string code, DateTimeOffset from, decimal sell, long? branchId)
    {
        await using var conn = db.OpenClient(Client);
        await conn.ExecuteAsync("""
            INSERT INTO core.daily_rates (branch_id, purity_id, effective_from, sell_rate_per_gram, buy_rate_per_gram)
            SELECT @B, id, @At, @S, round(@S * 0.9, 4) FROM core.metal_purities WHERE code = @code
            """, new { B = branchId, code, At = from, S = sell });
    }

    /// <summary>
    /// The rates as the given branch sees them at <paramref name="now"/>. The clock is ahead of (or behind) real time, so
    /// the token is issued on the real one (as in InvoicePostTests).
    /// </summary>
    private async Task<CurrentRatesResponse> CurrentAsync(DateTimeOffset now, long branchId)
    {
        await using var app = db.CreateClockedApp(new FakeTimeProvider(now));
        var (token, _) = new JwtTokenService(new JwtOptions { SigningKey = CaratFlowApp.SigningKey }, TimeProvider.System)
            .Issue(Client.Id, Client.Code, Client.UserId, branchId);
        var response = await app.CreateClient().SendJsonAsync("/api/rates/current", null, token, HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadAsync<CurrentRatesResponse>()).Data!;
    }

    private static TopBarRate Chip(CurrentRatesResponse r, string code) => Assert.Single(r.Rates, x => x.PurityCode == code);

    [Fact]
    public async Task Gives_the_three_purities_in_chip_order_with_the_selling_rate_started_today()
    {
        var now = Window(2091);
        var branch = await NewBranchAsync();
        await AddRateAsync("AU916", now.AddHours(-2), 7123.4567m, branch);
        await AddRateAsync("AU750", now.AddHours(-2), 5830m, branch);
        await AddRateAsync("AG999", now.AddHours(-2), 96.5m, branch);

        var result = await CurrentAsync(now, branch);

        Assert.Equal(Codes, result.Rates.Select(r => r.PurityCode));
        Assert.Equal((7123.4567m, true), (Chip(result, "AU916").RatePerGram, Chip(result, "AU916").StartedToday));
        Assert.Equal("SILVER", Chip(result, "AG999").MetalType);
        Assert.Equal(now, result.At);
    }

    [Fact]
    public async Task Another_branchs_own_rate_is_not_shown()
    {
        var now = Window(2092);
        var (mine, other) = (await NewBranchAsync(), await NewBranchAsync());
        await AddRateAsync("AU916", now.AddHours(-3), 7000m, mine);
        await AddRateAsync("AU916", now.AddHours(-1), 9999.9999m, other); // newer, but the other branch's own

        Assert.Equal(7000m, Chip(await CurrentAsync(now, mine), "AU916").RatePerGram);
        Assert.Equal(9999.9999m, Chip(await CurrentAsync(now, other), "AU916").RatePerGram);
    }

    [Fact]
    public async Task A_newer_all_branches_rate_replaces_the_branchs_own()
    {
        // The latest window of this class: its all-branches rate is newer than what any other test here can see.
        var now = Window(2099);
        var branch = await NewBranchAsync();
        await AddRateAsync("AU750", now.AddHours(-3), 5800m, branch);
        await AddRateAsync("AU750", now.AddHours(-1), 5811.5m, null);

        var chip = Chip(await CurrentAsync(now, branch), "AU750");
        Assert.Equal((5811.5m, true), (chip.RatePerGram, chip.StartedToday));
    }

    [Fact]
    public async Task A_rate_that_starts_later_is_not_shown_yet()
    {
        var now = Window(2093);
        var branch = await NewBranchAsync();
        await AddRateAsync("AU916", now.AddHours(-1), 7100m, branch);
        await AddRateAsync("AU916", now.AddMinutes(1), 7200m, branch); // entered ahead, starts in a minute

        Assert.Equal(7100m, Chip(await CurrentAsync(now, branch), "AU916").RatePerGram);
        Assert.Equal(7200m, Chip(await CurrentAsync(now.AddMinutes(2), branch), "AU916").RatePerGram);
    }

    /// <summary>20:00 UTC is 01:30 the next day in India: a rate from 00:30 IST is today's, one from 23:30 IST is not.</summary>
    [Fact]
    public async Task At_20_00_utc_today_is_the_indian_calendar_day()
    {
        var now = new DateTimeOffset(2094, 3, 10, 20, 0, 0, TimeSpan.Zero); // 11 March 01:30 IST
        var (afterMidnight, beforeMidnight) = (await NewBranchAsync(), await NewBranchAsync());
        await AddRateAsync("AU916", now.AddHours(-1), 7300m, afterMidnight);  // 19:00 UTC = 11 March 00:30 IST
        await AddRateAsync("AU916", now.AddHours(-2), 7300m, beforeMidnight); // 18:00 UTC = 10 March 23:30 IST

        Assert.True(Chip(await CurrentAsync(now, afterMidnight), "AU916").StartedToday);
        var yesterdays = Chip(await CurrentAsync(now, beforeMidnight), "AU916");
        Assert.Equal((7300m, false), (yesterdays.RatePerGram, yesterdays.StartedToday));
    }

    [Fact]
    public async Task Without_any_rate_the_chip_has_no_rate()
    {
        // Long before any rate of this run: every rate is in this clock's future.
        var result = await CurrentAsync(new DateTimeOffset(2001, 1, 1, 6, 0, 0, TimeSpan.Zero), await NewBranchAsync());

        Assert.Equal(Codes, result.Rates.Select(r => r.PurityCode));
        Assert.All(result.Rates, r => Assert.Equal(((decimal?)null, (DateTimeOffset?)null, false), (r.RatePerGram, r.EffectiveFrom, r.StartedToday)));
    }

    [Fact]
    public async Task Needs_a_signed_in_user()
    {
        var response = await db.App.CreateClient().GetAsync("/api/rates/current");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
