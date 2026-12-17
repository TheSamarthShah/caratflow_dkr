using System.Net;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Role and is_active are read from the client DB (30 s cache), not from the token: a demoted user loses a right,
/// and a disabled user loses all access and their refresh session, within 30 s, with a token that is still valid.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class UserChangeTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private CaratFlowApp _app = null!;
    private HttpClient _http = null!;
    private TestClient Client => db.ClientA;
    private long _purity;

    public async Task InitializeAsync()
    {
        _app = db.CreateClockedApp(_clock);
        _http = _app.CreateHttpsClient();
        await using var conn = db.OpenClient(Client);
        _purity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Demo 22K', 'GOLD', 91.6) RETURNING id
            """, new { C = $"D{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}" });
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private Task<HttpResponseMessage> AddRate(string token) =>
        _http.SendJsonAsync("/api/rates/save", new
        {
            add = new[] { new { purityId = _purity, sellRatePerGram = 100m, buyRatePerGram = 90m } },
            update = Array.Empty<object>(),
            delete = Array.Empty<object>(),
        }, token);

    private async Task SetUserAsync(string userId, string column, object value)
    {
        await using var conn = db.OpenClient(Client);
        // column is one of two literals chosen by the test, never input.
        await conn.ExecuteAsync($"UPDATE core.users SET {column} = @V WHERE id = @U", new { V = value, U = userId });
    }

    [Fact]
    public async Task A_demoted_manager_loses_the_right_within_the_cache_time()
    {
        var login = await db.CreateLoginAsync(Client, "MANAGER");
        var token = (await _http.LoginAsAsync(Client, login)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await AddRate(token)).StatusCode);

        await SetUserAsync(login, "role", "CASHIER");
        _clock.Advance(UserAccessCacheFor + TimeSpan.FromSeconds(1));

        var refused = await AddRate(token); // same, still valid token
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(MessageCodes.PermissionDenied, (await refused.ReadAsync<object>()).Messages.Single().Code);

        var me = (await (await _http.GetMeAsync(token)).ReadAsync<SessionInfo>()).Data!;
        Assert.Equal("CASHIER", me.Role);
        Assert.DoesNotContain("rates.add", me.Permissions); // the UI hides "Add rate" after its next session/me
    }

    [Fact]
    public async Task A_disabled_user_gets_401_everywhere_and_cannot_refresh()
    {
        var login = await db.CreateLoginAsync(Client, "CASHIER");
        var signIn = await _http.PostLoginAsync(Client.Code, login, Client.Password);
        var token = (await signIn.ReadAsync<LoginResponse>()).Data!.AccessToken;
        var cookie = signIn.RefreshCookie();
        Assert.Equal(HttpStatusCode.OK, (await _http.GetMeAsync(token)).StatusCode);

        await SetUserAsync(login, "is_active", false);
        _clock.Advance(UserAccessCacheFor + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetMeAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendJsonAsync("/api/parties/list", new { }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostLoginAsync(Client.Code, login, Client.Password)).StatusCode);
    }

    private static readonly TimeSpan UserAccessCacheFor = Common.Security.UserAccessCache.CacheFor;
}
