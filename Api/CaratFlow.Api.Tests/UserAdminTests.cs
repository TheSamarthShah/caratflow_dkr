using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Audit;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Core.Users;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Staff users and passwords (D14) over HTTP, on a client of their own: these tests add owners, demote them and
/// reset passwords, which must not disturb the shared clients A-C. The API runs on a clock the test controls,
/// because an access token issued in the same second as a password change still passes the cut-off.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class UserAdminTests(PostgresFixture db) : IAsyncLifetime
{
    private const string NewPassword = "counter-gold-42";

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private CaratFlowApp _app = null!;
    private HttpClient _http = null!;
    private TestClient _client = null!;

    // xUnit makes a new instance per test: provision the client once per run, not once per test (each client
    // is a database with its own connection pools).
    private static readonly SemaphoreSlim ProvisionLock = new(1, 1);
    private static TestClient? _shared;

    public async Task InitializeAsync()
    {
        await ProvisionLock.WaitAsync();
        try { _shared ??= await db.ProvisionClientAsync($"U{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}"); }
        finally { ProvisionLock.Release(); }
        _client = _shared;
        _app = db.CreateClockedApp(_clock);
        _http = _app.CreateHttpsClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    // ---- helpers ----------------------------------------------------------------------------------------

    private static string NewLogin(string prefix = "u") => $"{prefix}{Guid.NewGuid().ToString("N")[..10]}";

    private async Task<string> TokenAsync(string login) => (await _http.LoginAsAsync(_client, login)).AccessToken;

    private static object Item(string id, string role, long branchId, bool active = true, string name = "Staff Member", int rowVersion = 0) =>
        new { id, fullName = name, role, branchId, isActive = active, rowVersion };

    private Task<HttpResponseMessage> AddAsync(string token, string id, string role = "CASHIER") =>
        _http.SendJsonAsync("/api/users/save", new { add = new[] { Item(id, role, _client.HomeBranchId) } }, token);

    private async Task<HttpResponseMessage> UpdateAsync(string token, string id, string? role = null, bool? active = null)
    {
        var current = (await (await _http.SendJsonAsync($"/api/users/{id}", null, token, HttpMethod.Get)).ReadAsync<UserDto>()).Data!;
        return await _http.SendJsonAsync("/api/users/save", new
        {
            update = new[] { Item(id, role ?? current.Role, current.BranchId, active ?? current.IsActive, current.FullName, current.RowVersion) },
        }, token);
    }

    private Task<HttpResponseMessage> ResetAsync(string token, string id) =>
        _http.SendJsonAsync($"/api/users/{id}/reset-password", null, token);

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.ReadAsync<object>()).Messages.FirstOrDefault()?.Code;

    private Task<HttpResponseMessage> SignInAsync(string login, string password) =>
        _http.PostLoginAsync(_client.Code, login, password);

    private Task<HttpResponseMessage> ChangeExpiredAsync(string login, string temporary, string newPassword) =>
        _http.PostAsJsonAsync("/api/auth/password/expired", new ExpiredPasswordRequest(_client.Code, login, temporary, newPassword));

    private Task<HttpResponseMessage> ChangeOwnAsync(string token, string current, string newPassword) =>
        _http.SendJsonAsync("/api/auth/password", new ChangePasswordRequest(current, newPassword), token);

    /// <summary>A user with a usable password: added as <paramref name="role"/>, reset by the owner, then changed.</summary>
    private async Task<string> ReadyUserAsync(string role, string password = NewPassword)
    {
        var owner = await TokenAsync(RoleLogins.Owner);
        var login = NewLogin();
        var added = await AddAsync(owner, login, role);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var temporary = (await added.ReadAsync<UserSaveResponse>()).Data!.TemporaryPassword!;
        Assert.Equal(HttpStatusCode.OK, (await ChangeExpiredAsync(login, temporary, password)).StatusCode);
        return login;
    }

    private async Task<bool> MustChangeAsync(string login)
    {
        await using var conn = db.OpenControl();
        return await conn.ExecuteScalarAsync<bool>(
            "SELECT must_change_password FROM control.client_login WHERE client_id = @C AND login_name = @L",
            new { C = _client.Id, L = login });
    }

    // ---- who may use the endpoints ----------------------------------------------------------------------

    [Theory]
    [InlineData(RoleLogins.Owner, true)]
    [InlineData(RoleLogins.Admin, true)]
    [InlineData(RoleLogins.Manager, false)]
    [InlineData(RoleLogins.Cashier, false)]
    [InlineData(RoleLogins.Auditor, false)]
    [InlineData(RoleLogins.Staff, false)]
    public async Task Only_owner_and_admin_manage_users(string login, bool allowed)
    {
        var token = await TokenAsync(login);
        // A cashier added by the owner: the target of the edit and the reset.
        var target = NewLogin();
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(await TokenAsync(RoleLogins.Owner), target)).StatusCode);
        var row = (await (await _http.SendJsonAsync($"/api/users/{target}", null, await TokenAsync(RoleLogins.Owner), HttpMethod.Get))
            .ReadAsync<UserDto>()).Data!;

        HttpResponseMessage[] responses =
        [
            await _http.SendJsonAsync("/api/users/list", new { }, token),
            await _http.SendJsonAsync($"/api/users/{target}", null, token, HttpMethod.Get),
            await AddAsync(token, NewLogin()),
            await _http.SendJsonAsync("/api/users/save",
                new { update = new[] { Item(target, "MANAGER", row.BranchId, true, "Renamed", row.RowVersion) } }, token),
            await ResetAsync(token, target),
        ];

        foreach (var response in responses)
        {
            if (allowed)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{login}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }
            else
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal(MessageCodes.PermissionDenied, await CodeOf(response));
            }
        }
    }

    [Fact]
    public async Task Adding_a_user_creates_a_login_that_must_set_a_password_and_users_are_never_deleted()
    {
        var owner = await TokenAsync(RoleLogins.Owner);
        var login = NewLogin();

        var added = await AddAsync(owner, login.ToUpperInvariant()); // stored lower-case
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal("no-store", added.Headers.CacheControl?.ToString());
        var first = (await added.ReadAsync<UserSaveResponse>()).Data!;
        Assert.Equal([login], first.InsertedKeys);
        Assert.True(first.TemporaryPassword is { Length: >= PasswordPolicy.MinLength });

        // The first password signs in only to choose a new one.
        var withFirst = await SignInAsync(login, first.TemporaryPassword!);
        Assert.Equal((HttpStatusCode.Forbidden, MessageCodes.PasswordChangeRequired), (withFirst.StatusCode, await CodeOf(withFirst)));
        var user = (await (await _http.SendJsonAsync($"/api/users/{login}", null, owner, HttpMethod.Get)).ReadAsync<UserDto>()).Data!;
        Assert.Equal((login, "CASHIER", true, true, true), (user.Id, user.Role, user.IsActive, user.HasLogin, user.MustChangePassword));

        // An edit hands out no password.
        var edited = await UpdateAsync(owner, login, role: "MANAGER");
        Assert.Null((await edited.ReadAsync<UserSaveResponse>()).Data!.TemporaryPassword);

        var duplicate = await AddAsync(owner, login);
        Assert.Equal(MessageCodes.UserLoginExists, await CodeOf(duplicate));

        var delete = await _http.SendJsonAsync("/api/users/save",
            new { delete = new[] { Item(login, "CASHIER", _client.HomeBranchId, rowVersion: user.RowVersion) } }, owner);
        Assert.Equal(MessageCodes.MasterDeleteNotAllowed, await CodeOf(delete));

        Assert.Equal(MessageCodes.UserRoleInvalid, await CodeOf(await AddAsync(owner, NewLogin(), "BOSS")));
        Assert.Equal(MessageCodes.UserLoginInvalid, await CodeOf(await AddAsync(owner, "a b")));
    }

    // ---- owner rules ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_an_owner_creates_changes_or_resets_an_owner()
    {
        var owner = await TokenAsync(RoleLogins.Owner);
        var admin = await TokenAsync(RoleLogins.Admin);

        var adminAddsOwner = await AddAsync(admin, NewLogin(), "OWNER");
        Assert.Equal((HttpStatusCode.Forbidden, MessageCodes.UserOwnerOnly), (adminAddsOwner.StatusCode, await CodeOf(adminAddsOwner)));

        var secondOwner = NewLogin();
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(owner, secondOwner, "OWNER")).StatusCode);

        var adminDemotes = await UpdateAsync(admin, secondOwner, role: "CASHIER");
        Assert.Equal(MessageCodes.UserOwnerOnly, await CodeOf(adminDemotes));
        var adminPromotes = await UpdateAsync(admin, _client.UserId, role: "OWNER");
        Assert.Equal(MessageCodes.UserOwnerOnly, await CodeOf(adminPromotes));
        var adminResets = await ResetAsync(admin, secondOwner);
        Assert.Equal((HttpStatusCode.Forbidden, MessageCodes.UserOwnerOnly), (adminResets.StatusCode, await CodeOf(adminResets)));

        // An admin still manages everyone else.
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(admin, _client.UserId, role: "MANAGER")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(admin, _client.UserId, role: "CASHIER")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(owner, secondOwner, active: false)).StatusCode);
    }

    [Fact]
    public async Task Nobody_changes_their_own_role_deactivates_or_resets_themselves()
    {
        var owner = await TokenAsync(RoleLogins.Owner);
        var admin = await TokenAsync(RoleLogins.Admin);

        Assert.Equal(MessageCodes.UserOwnRole, await CodeOf(await UpdateAsync(owner, RoleLogins.Owner, role: "ADMIN")));
        Assert.Equal(MessageCodes.UserOwnRole, await CodeOf(await UpdateAsync(admin, $"{_client.Code.ToLowerInvariant()}-admin", role: "MANAGER")));
        Assert.Equal(MessageCodes.UserSelfDeactivate, await CodeOf(await UpdateAsync(admin, $"{_client.Code.ToLowerInvariant()}-admin", active: false)));
        Assert.Equal(MessageCodes.PasswordResetSelf, await CodeOf(await ResetAsync(owner, RoleLogins.Owner)));
    }

    /// <summary>
    /// With the own-role and self-deactivate rules, the last active owner can only be lost by two owners demoting
    /// each other at the same time. The owner rows are locked, so one change waits for the other and is refused.
    /// </summary>
    [Fact]
    public async Task Two_owners_demoting_each_other_at_once_leave_one_active_owner()
    {
        var owner = await TokenAsync(RoleLogins.Owner);
        var second = await ReadyUserAsync("OWNER");
        var other = (await (await SignInAsync(second, NewPassword)).ReadAsync<LoginResponse>()).Data!.AccessToken;

        // Owners are exactly these two (the fixture's owner and the new one).
        await using (var conn = db.OpenClient(_client))
        {
            await conn.ExecuteAsync("UPDATE core.users SET is_active = FALSE WHERE upper(role) = 'OWNER' AND id NOT IN (@A, @B)",
                new { A = RoleLogins.Owner, B = second });
        }

        var current = async (string token, string id) =>
            (await (await _http.SendJsonAsync($"/api/users/{id}", null, token, HttpMethod.Get)).ReadAsync<UserDto>()).Data!;
        var ownerRow = await current(owner, RoleLogins.Owner);
        var secondRow = await current(owner, second);
        Task<HttpResponseMessage> Demote(string token, UserDto row) => _http.SendJsonAsync("/api/users/save",
            new { update = new[] { Item(row.Id, "ADMIN", row.BranchId, true, row.FullName, row.RowVersion) } }, token);

        var results = await Task.WhenAll(Demote(owner, secondRow), Demote(other, ownerRow));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var refused = results.Single(r => r.StatusCode != HttpStatusCode.OK);
        // The loser either sees the target as the last owner, or (if its own demotion was already visible) is
        // no longer an owner at all. Either way nothing changed for it.
        Assert.Contains(await CodeOf(refused), new[] { MessageCodes.UserLastOwner, MessageCodes.UserOwnerOnly });

        await using var check = db.OpenClient(_client);
        Assert.Equal(1, await check.ExecuteScalarAsync<int>("SELECT count(*) FROM core.users WHERE upper(role) = 'OWNER' AND is_active"));

        // Put the class's owner back for the other tests (each test starts a new API, so no cache to clear).
        await check.ExecuteAsync("UPDATE core.users SET role = 'OWNER', is_active = TRUE WHERE id = @A", new { A = RoleLogins.Owner });
    }

    [Fact]
    public async Task Deactivating_a_user_ends_their_sessions()
    {
        var login = await ReadyUserAsync("CASHIER");
        var signIn = await SignInAsync(login, NewPassword);
        var token = (await signIn.ReadAsync<LoginResponse>()).Data!.AccessToken;
        var cookie = signIn.RefreshCookie();

        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(await TokenAsync(RoleLogins.Admin), login, active: false)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetMeAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(login, NewPassword)).StatusCode);
    }

    // ---- passwords -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reset_forces_a_new_password_at_the_next_sign_in()
    {
        var login = await ReadyUserAsync("CASHIER");
        var admin = await TokenAsync(RoleLogins.Admin);

        var reset = await ResetAsync(admin, login);
        Assert.Equal("no-store", reset.Headers.CacheControl?.ToString());
        var temporary = (await reset.ReadAsync<PasswordResetResponse>()).Data!.TemporaryPassword;
        Assert.True(temporary.Length >= PasswordPolicy.MinLength);
        Assert.True(await MustChangeAsync(login));

        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(login, NewPassword)).StatusCode); // old one is gone
        var withTemporary = await SignInAsync(login, temporary);
        Assert.Equal((HttpStatusCode.Forbidden, MessageCodes.PasswordChangeRequired), (withTemporary.StatusCode, await CodeOf(withTemporary)));
        Assert.Null(withTemporary.RefreshCookie());

        var tooShort = await ChangeExpiredAsync(login, temporary, "short");
        Assert.Equal(MessageCodes.PasswordTooShort, await CodeOf(tooShort));
        var same = await ChangeExpiredAsync(login, temporary, temporary);
        Assert.Equal(MessageCodes.PasswordSameAsCurrent, await CodeOf(same));
        Assert.Equal(HttpStatusCode.Unauthorized, (await ChangeExpiredAsync(login, "wrong-password", "another-pass-1")).StatusCode);

        var changed = await ChangeExpiredAsync(login, temporary, "another-pass-1");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotNull(changed.RefreshCookie());
        Assert.Equal(HttpStatusCode.OK, (await _http.GetMeAsync((await changed.ReadAsync<LoginResponse>()).Data!.AccessToken)).StatusCode);
        Assert.False(await MustChangeAsync(login));

        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(login, temporary)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(login, "another-pass-1")).StatusCode);
        // The expired-password door is only for a forced change.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ChangeExpiredAsync(login, "another-pass-1", "yet-another-2")).StatusCode);
    }

    [Fact]
    public async Task A_reset_ends_every_session_of_the_user()
    {
        var login = await ReadyUserAsync("CASHIER");
        var signIn = await SignInAsync(login, NewPassword);
        var token = (await signIn.ReadAsync<LoginResponse>()).Data!.AccessToken;
        var cookie = signIn.RefreshCookie();
        _clock.Advance(TimeSpan.FromSeconds(2)); // the cut-off has whole seconds

        Assert.Equal(HttpStatusCode.OK, (await ResetAsync(await TokenAsync(RoleLogins.Owner), login)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetMeAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
    }

    [Fact]
    public async Task Changing_my_password_keeps_this_device_and_signs_out_the_others()
    {
        var login = await ReadyUserAsync("MANAGER");
        var here = await SignInAsync(login, NewPassword);
        var there = await SignInAsync(login, NewPassword);
        var hereToken = (await here.ReadAsync<LoginResponse>()).Data!.AccessToken;
        var thereToken = (await there.ReadAsync<LoginResponse>()).Data!.AccessToken;
        _clock.Advance(TimeSpan.FromSeconds(2));

        var wrong = await ChangeOwnAsync(hereToken, "not-my-password", "fresh-password-9");
        var wrongMessage = (await wrong.ReadAsync<object>()).Messages.Single();
        Assert.Equal((HttpStatusCode.UnprocessableEntity, MessageCodes.PasswordCurrentWrong, "currentPassword"),
            (wrong.StatusCode, wrongMessage.Code, wrongMessage.Field));
        Assert.Equal(MessageCodes.PasswordTooShort, await CodeOf(await ChangeOwnAsync(hereToken, NewPassword, "1234567")));

        var changed = await ChangeOwnAsync(hereToken, NewPassword, "fresh-password-9");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var newToken = (await changed.ReadAsync<LoginResponse>()).Data!.AccessToken;
        var newCookie = changed.RefreshCookie();
        Assert.NotNull(newCookie);

        // Every older token and session of this login is gone, including this device's old ones.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetMeAsync(thereToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", there.RefreshCookie())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", here.RefreshCookie())).StatusCode);
        // This device carries on with what the change returned.
        Assert.Equal(HttpStatusCode.OK, (await _http.GetMeAsync(newToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAuthCookieAsync("refresh", newCookie)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(login, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(login, "fresh-password-9")).StatusCode);
    }

    // ---- two databases ----------------------------------------------------------------------------------

    /// <summary>
    /// The control-DB write (the login) fails after the client-DB user row was committed: the user exists but
    /// cannot sign in, the API says so, and saving the same user again creates just the login.
    /// </summary>
    [Fact]
    public async Task A_failed_login_write_leaves_a_user_without_sign_in_and_a_second_save_repairs_it()
    {
        var owner = await TokenAsync(RoleLogins.Owner);
        var login = NewLogin("nologin");
        // Test-only trigger: refuses logins with this one name, nothing else (the control DB is shared).
        var trigger = $"t_fail_{login}";
        await using (var conn = db.OpenControl())
        {
            await conn.ExecuteAsync($"""
                CREATE FUNCTION control.{trigger}() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'simulated control DB failure'; END $$;
                CREATE TRIGGER {trigger} BEFORE INSERT ON control.client_login
                FOR EACH ROW WHEN (NEW.login_name = '{login}') EXECUTE FUNCTION control.{trigger}();
                """);
        }
        try
        {
            var failed = await AddAsync(owner, login);
            Assert.Equal((HttpStatusCode.ServiceUnavailable, MessageCodes.UserLoginNotCreated), (failed.StatusCode, await CodeOf(failed)));
        }
        finally
        {
            await using var conn = db.OpenControl();
            await conn.ExecuteAsync($"DROP TRIGGER {trigger} ON control.client_login; DROP FUNCTION control.{trigger}();");
        }

        var user = (await (await _http.SendJsonAsync($"/api/users/{login}", null, owner, HttpMethod.Get)).ReadAsync<UserDto>()).Data!;
        Assert.False(user.HasLogin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(login, NewPassword)).StatusCode);

        var again = await AddAsync(owner, login);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        user = (await (await _http.SendJsonAsync($"/api/users/{login}", null, owner, HttpMethod.Get)).ReadAsync<UserDto>()).Data!;
        Assert.True(user.HasLogin);

        // The repairing save created the login, so it hands out the first password.
        var temporary = (await again.ReadAsync<UserSaveResponse>()).Data!.TemporaryPassword!;
        Assert.Equal(HttpStatusCode.OK, (await ChangeExpiredAsync(login, temporary, NewPassword)).StatusCode);
    }

    // ---- change history of passwords (D15) ---------------------------------------------------------------

    /// <summary>
    /// The history rows that record a password write for <paramref name="login"/>: tokens_valid_after moved
    /// (stored only as "changed"). Returns who did it, from where.
    /// </summary>
    private async Task<List<(string? UserId, long? BranchId, string Changes)>> PasswordTracesAsync(string login)
    {
        await using var conn = db.OpenClient(_client);
        return (await conn.QueryAsync<(string? UserId, long? BranchId, string Changes)>("""
            SELECT user_id, branch_id, changes::text FROM audit.row_change
            WHERE table_name = 'core.users' AND row_key = @L AND changes ? 'tokens_valid_after'
            ORDER BY id
            """, new { L = login })).AsList();
    }

    private static void AssertOnlyChanged(string changes) =>
        Assert.Equal("""{"changed":true}""",
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(changes)!["tokens_valid_after"].GetRawText().Replace(" ", ""));

    [Fact]
    public async Task Changing_my_password_leaves_a_trace_by_me()
    {
        var login = await ReadyUserAsync("CASHIER");
        var before = (await PasswordTracesAsync(login)).Count;

        var token = (await (await SignInAsync(login, NewPassword)).ReadAsync<LoginResponse>()).Data!.AccessToken;
        // The test clock stands still: without this the change would write the same tokens_valid_after again,
        // which is no change and so no history row (a real clock always moves on).
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, (await ChangeOwnAsync(token, NewPassword, "another-pass-77")).StatusCode);

        var traces = await PasswordTracesAsync(login);
        Assert.Equal(before + 1, traces.Count);
        Assert.Equal((login, _client.HomeBranchId), (traces[^1].UserId, traces[^1].BranchId));
        AssertOnlyChanged(traces[^1].Changes);
    }

    [Fact]
    public async Task A_reset_by_an_admin_shows_who_reset_whose_password_in_the_report()
    {
        var login = await ReadyUserAsync("CASHIER");
        var admin = await TokenAsync(RoleLogins.Admin);
        _clock.Advance(TimeSpan.FromSeconds(2)); // a new tokens_valid_after value (see the test above)
        Assert.Equal(HttpStatusCode.OK, (await ResetAsync(admin, login)).StatusCode);

        var traces = await PasswordTracesAsync(login);
        var adminId = $"{_client.Code.ToLowerInvariant()}-{RoleLogins.Admin}";
        Assert.Equal(adminId, traces[^1].UserId);
        AssertOnlyChanged(traces[^1].Changes);

        // The report labels it as a password line, with no values (none are stored).
        var report = await _http.SendJsonAsync("/api/audit/history", new { tableName = "core.users", rowKey = login }, admin);
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        var newest = (await report.ReadAsync<List<ChangeHistoryRow>>()).Data!.First();
        Assert.Equal((ChangeHistoryActions.Password, adminId, null, null), (newest.Action, newest.UserId, newest.OldValue, newest.NewValue));
    }

    [Fact]
    public async Task A_cli_reset_is_recorded_as_a_system_change()
    {
        var login = await ReadyUserAsync("CASHIER");
        var exit = await CaratFlowCli.RunAsync(
            ["user", "reset-password", "--client", _client.Code, "--login", login],
            new CliContext(db.ControlConnectionString, db.ClientTemplate, new StringWriter(), new StringWriter(), new StringReader(""), TimeProvider.System));
        Assert.Equal(CaratFlowCli.ExitOk, exit);

        var traces = await PasswordTracesAsync(login);
        Assert.Equal((null, null), (traces[^1].UserId, traces[^1].BranchId));
        AssertOnlyChanged(traces[^1].Changes);
    }

    // ---- CLI ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cli_reset_gives_a_locked_out_owner_a_temporary_password()
    {
        var owner = await ReadyUserAsync("OWNER");
        var signIn = await SignInAsync(owner, NewPassword);
        var cookie = signIn.RefreshCookie();

        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await CaratFlowCli.RunAsync(
            ["user", "reset-password", "--client", _client.Code.ToLowerInvariant(), "--login", owner],
            new CliContext(db.ControlConnectionString, db.ClientTemplate, output, error, new StringReader(""), TimeProvider.System));

        Assert.True(exit == CaratFlowCli.ExitOk, output + error.ToString());
        var temporary = output.ToString().Split("(shown once): ")[1].Split(Environment.NewLine)[0].Trim();
        Assert.True(await MustChangeAsync(owner));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAuthCookieAsync("refresh", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChangeExpiredAsync(owner, temporary, "owner-is-back-1")).StatusCode);

        var unknown = await CaratFlowCli.RunAsync(
            ["user", "reset-password", "--client", _client.Code, "--login", "nobody-here"],
            new CliContext(db.ControlConnectionString, db.ClientTemplate, new StringWriter(), error, new StringReader(""), TimeProvider.System));
        Assert.Equal(CaratFlowCli.ExitUsage, unknown);
    }
}
