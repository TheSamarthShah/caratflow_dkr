using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Rotating refresh tokens over HTTP: the cookie, rotation, reuse detection, two tabs at once, sign-out and the
/// events that end a session (password change, disabled login, idle). Each test runs its own API host with a
/// fake clock (to jump past the grace window or the idle timeout) and its own throwaway login.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RefreshTokenTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private CaratFlowApp _app = null!;
    private HttpClient _http = null!;
    private string _login = "";
    private TestClient Client => db.ClientA;

    public async Task InitializeAsync()
    {
        _app = db.CreateClockedApp(_clock);
        _http = _app.CreateHttpsClient();
        _login = await db.CreateLoginAsync(Client, "CASHIER");
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<(LoginResponse Login, string Cookie, HttpResponseMessage Response)> SignInAsync()
    {
        var response = await _http.PostLoginAsync(Client.Code, _login, Client.Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.RefreshCookie();
        Assert.NotNull(cookie);
        return ((await response.ReadAsync<LoginResponse>()).Data!, cookie, response);
    }

    private async Task<string> RefreshOkAsync(string cookie)
    {
        var response = await _http.PostAuthCookieAsync("refresh", cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.RefreshCookie() ?? throw new Xunit.Sdk.XunitException("refresh set no cookie");
    }

    private async Task<string?> RevokedReasonAsync(string cookie)
    {
        await using var conn = db.OpenControl();
        return await conn.ExecuteScalarAsync<string?>("""
            SELECT s.revoked_reason FROM control.refresh_session s
            JOIN control.client_login l ON l.id = s.login_id
            WHERE l.login_name = @L AND l.client_id = @C
            ORDER BY s.id DESC LIMIT 1
            """, new { L = _login, C = Client.Id });
    }

    [Fact]
    public async Task Sign_in_sets_a_locked_down_cookie_and_refresh_rotates_it()
    {
        var (_, first, response) = await SignInAsync();

        var setCookie = response.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith(RefreshTokenService.CookieName + "=")).ToLowerInvariant();
        Assert.Contains("httponly", setCookie);
        Assert.Contains("secure", setCookie);
        Assert.Contains("samesite=strict", setCookie);
        Assert.Contains("path=/api/auth", setCookie);
        // The refresh token is never in the JSON body (scripts must not be able to read it).
        Assert.DoesNotContain(first, await response.Content.ReadAsStringAsync());

        var refresh = await _http.PostAuthCookieAsync("refresh", first);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var second = refresh.RefreshCookie();
        Assert.NotNull(second);
        Assert.NotEqual(first, second);

        var access = (await refresh.ReadAsync<LoginResponse>()).Data!;
        Assert.Equal(HttpStatusCode.OK, (await _http.GetMeAsync(access.AccessToken)).StatusCode);

        // Only the SHA-256 of the token is stored, never the token itself.
        var raw = Base64Url.DecodeFromChars(second);
        await using var conn = db.OpenControl();
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM control.refresh_token WHERE token_hash = @H", new { H = SHA256.HashData(raw) }));
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM control.refresh_token WHERE token_hash = @H", new { H = raw }));
    }

    [Fact]
    public async Task A_replaced_token_after_the_grace_window_revokes_the_whole_session()
    {
        var (_, first, _) = await SignInAsync();
        var second = await RefreshOkAsync(first);

        _clock.Advance(TimeSpan.FromSeconds(61));
        var reuse = await _http.PostAuthCookieAsync("refresh", first);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Contains(reuse.Headers.GetValues("Set-Cookie"), v => v.StartsWith(RefreshTokenService.CookieName + "=;")); // cookie dropped

        // The thief's copy and the user's newest token are both dead now.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", second)).StatusCode);
        Assert.Equal(SessionRevokeReason.Reuse, await RevokedReasonAsync(first));
    }

    [Fact]
    public async Task Lost_response_retried_after_30_seconds_keeps_the_session()
    {
        // The server rotated A to B, but the response never reached the browser (Wi-Fi drop): it still holds A.
        var (_, first, _) = await SignInAsync();
        await RefreshOkAsync(first); // B is lost

        _clock.Advance(TimeSpan.FromSeconds(30)); // the client's last retry step
        var retry = await _http.PostAuthCookieAsync("refresh", first);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.NotNull(retry.RefreshCookie());
        Assert.Null(await RevokedReasonAsync(first));
    }

    [Fact]
    public async Task Lost_response_retried_inside_the_grace_window_gets_a_cookie_that_keeps_working()
    {
        var (_, first, _) = await SignInAsync();
        await RefreshOkAsync(first); // B is lost

        _clock.Advance(TimeSpan.FromSeconds(5));
        var retry = await _http.PostAuthCookieAsync("refresh", first);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var replacement = retry.RefreshCookie();
        Assert.NotNull(replacement); // without it the browser keeps A, and the next renewal looks like theft

        _clock.Advance(TimeSpan.FromMinutes(28)); // the next scheduled renewal
        await RefreshOkAsync(replacement);
        Assert.Null(await RevokedReasonAsync(first));
    }

    [Fact]
    public async Task Once_the_replacement_was_used_an_old_token_in_the_window_gets_no_cookie()
    {
        var (_, first, _) = await SignInAsync();
        var second = await RefreshOkAsync(first);
        _clock.Advance(TimeSpan.FromSeconds(2));
        var third = await RefreshOkAsync(second); // B was used: the browser clearly has it

        _clock.Advance(TimeSpan.FromSeconds(5));
        var late = await _http.PostAuthCookieAsync("refresh", first);
        Assert.Equal(HttpStatusCode.OK, late.StatusCode); // a straggler: access token only, as before
        Assert.Null(late.RefreshCookie());
        Assert.False(string.IsNullOrEmpty((await late.ReadAsync<LoginResponse>()).Data!.AccessToken));

        await RefreshOkAsync(third); // the session is intact
    }

    [Fact]
    public async Task A_grace_cookie_does_not_extend_the_window()
    {
        var (_, first, _) = await SignInAsync();
        await RefreshOkAsync(first);

        _clock.Advance(TimeSpan.FromSeconds(40));
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAuthCookieAsync("refresh", first)).StatusCode);
        _clock.Advance(TimeSpan.FromSeconds(21)); // 61 s after A was replaced
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", first)).StatusCode);
        Assert.Equal(SessionRevokeReason.Reuse, await RevokedReasonAsync(first));
    }

    [Fact]
    public async Task When_one_copy_is_used_the_other_copy_counts_as_reuse_later()
    {
        // A thief replays A inside the window and gets a cookie; the cashier's browser holds B.
        // Once one side rotates, the other side's next refresh (after the window) ends the session for both.
        var (_, first, _) = await SignInAsync();
        var cashier = await RefreshOkAsync(first);
        _clock.Advance(TimeSpan.FromSeconds(10));
        var thief = (await _http.PostAuthCookieAsync("refresh", first)).RefreshCookie();
        Assert.NotNull(thief);

        _clock.Advance(TimeSpan.FromSeconds(5));
        await RefreshOkAsync(thief); // the thief rotates first

        _clock.Advance(TimeSpan.FromMinutes(28));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cashier)).StatusCode);
        Assert.Equal(SessionRevokeReason.Reuse, await RevokedReasonAsync(first));
    }

    [Fact]
    public async Task Two_tabs_refreshing_with_the_same_cookie_at_once_both_succeed()
    {
        var (_, cookie, _) = await SignInAsync();

        for (var round = 0; round < 5; round++)
        {
            var responses = await Task.WhenAll(
                _http.PostAuthCookieAsync("refresh", cookie),
                _http.PostAuthCookieAsync("refresh", cookie));

            Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            // The session row lock makes them run one after the other: one rotates, the other takes the grace
            // path. Both get a cookie and either works, since the two responses can reach the browser in any order.
            var newCookies = responses.Select(r => r.RefreshCookie()).OfType<string>().ToList();
            Assert.Equal(2, newCookies.Count);
            cookie = newCookies[round % 2];
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        await RefreshOkAsync(cookie);
        Assert.Null(await RevokedReasonAsync(cookie));
    }

    [Fact]
    public async Task Sign_out_ends_the_session_on_the_server()
    {
        var (_, cookie, _) = await SignInAsync();

        var logout = await _http.PostAuthCookieAsync("logout", cookie);
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(SessionRevokeReason.SignOut, await RevokedReasonAsync(cookie));
    }

    [Fact]
    public async Task A_password_change_revokes_sessions_but_a_hash_upgrade_does_not()
    {
        var (_, cookie, _) = await SignInAsync();

        // Same password re-hashed by sign-in (it sets app.password_rehash): sessions stay.
        await using (var conn = db.OpenControl())
        {
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await conn.ExecuteAsync("""
                SELECT set_config('app.password_rehash', '1', true);
                UPDATE control.client_login SET password_hash = @H WHERE login_name = @L AND client_id = @C;
                """, new { L = _login, C = Client.Id, H = LoginService.HashPassword(Client.Password) }, tx);
            await tx.CommitAsync();
        }
        cookie = await RefreshOkAsync(cookie);

        // A real change (any UPDATE of the hash without the flag): every session of the login ends.
        await using (var conn = db.OpenControl())
        {
            await conn.ExecuteAsync("UPDATE control.client_login SET password_hash = @H WHERE login_name = @L AND client_id = @C",
                new { L = _login, C = Client.Id, H = LoginService.HashPassword("New@54321") });
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(SessionRevokeReason.PasswordChanged, await RevokedReasonAsync(cookie));
    }

    [Fact]
    public async Task Disabling_the_login_revokes_its_sessions()
    {
        var (_, cookie, _) = await SignInAsync();

        await using (var conn = db.OpenControl())
        {
            await conn.ExecuteAsync("UPDATE control.client_login SET is_active = FALSE WHERE login_name = @L AND client_id = @C",
                new { L = _login, C = Client.Id });
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(SessionRevokeReason.Disabled, await RevokedReasonAsync(cookie));
    }

    [Fact]
    public async Task RevokeAllForLogin_is_the_hook_for_password_change_and_disable_endpoints()
    {
        var (_, first, _) = await SignInAsync();
        var (_, second, _) = await SignInAsync(); // a second device

        await using var scope = _app.Services.CreateAsyncScope();
        long loginId;
        await using (var conn = db.OpenControl())
        {
            loginId = await conn.ExecuteScalarAsync<long>(
                "SELECT id FROM control.client_login WHERE login_name = @L AND client_id = @C", new { L = _login, C = Client.Id });
        }
        var revoked = await scope.ServiceProvider.GetRequiredService<RefreshTokenService>()
            .RevokeAllForLoginAsync(loginId, SessionRevokeReason.PasswordChanged, CancellationToken.None);

        Assert.Equal(2, revoked);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", first)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", second)).StatusCode);
    }

    [Fact]
    public async Task A_session_ends_after_the_idle_time()
    {
        var (_, cookie, _) = await SignInAsync();
        cookie = await RefreshOkAsync(cookie);

        _clock.Advance(TimeSpan.FromHours(12) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(SessionRevokeReason.Expired, await RevokedReasonAsync(cookie));
    }

    [Fact]
    public async Task Refresh_needs_the_header_and_a_valid_cookie()
    {
        var (_, cookie, _) = await SignInAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie, withHeader: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", "not-a-token")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", new string('A', 43))).StatusCode);

        await RefreshOkAsync(cookie); // none of that hurt the real session
    }
}
