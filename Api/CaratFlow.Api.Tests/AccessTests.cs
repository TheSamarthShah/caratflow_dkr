using System.Net;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Auth.Access;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace CaratFlow.Api.Tests;

/// <summary>
/// D14 roles over HTTP: every role against every endpoint, checks inside a save payload (limits, deactivate,
/// all-branches rate), and a demoted or disabled user losing access without signing out.
/// <para>
/// The expected matrix is written out HERE, not read from <see cref="RolePermissions"/>: a test that asked
/// the code what is allowed would pass whatever the code said.
/// </para>
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AccessTests(PostgresFixture db) : IAsyncLifetime
{
    private const string O = RoleLogins.Owner, A = RoleLogins.Admin, M = RoleLogins.Manager,
        C = RoleLogins.Cashier, Au = RoleLogins.Auditor, S = RoleLogins.Staff;

    private static readonly string[] AllRoles = [O, A, M, C, Au, S];

    /// <summary>Endpoint → the roles that may call it. Everyone else must get 403 PERMISSION_DENIED.</summary>
    private static readonly Dictionary<string, string[]> Expected = new()
    {
        ["rates.list"] = AllRoles,
        ["rates.get"] = AllRoles,
        ["rates.history"] = AllRoles,
        ["rates.add"] = [O, A, M],
        ["rates.addAllBranches"] = [O, A],
        ["parties.list"] = AllRoles,
        ["parties.get"] = AllRoles,
        ["parties.add"] = [O, A, M, C],
        ["parties.addWithLimits"] = [O, A, M],
        ["lookup.search"] = AllRoles,
        ["lookup.resolve"] = AllRoles,
        ["documents.void"] = [O],
    };

    private readonly HttpClient _http = db.App.CreateClient();
    private TestClient Client => db.ClientA;
    private readonly Dictionary<string, string> _tokens = [];
    private long _purity;
    private long _rate;
    private long _party;

    public async Task InitializeAsync()
    {
        foreach (var role in AllRoles) _tokens[role] = (await _http.LoginAsAsync(Client, role)).AccessToken;

        var suffix = Suffix();
        await using var conn = db.OpenClient(Client);
        _purity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Acc 22K', 'GOLD', 91.6) RETURNING id
            """, new { C = $"A{suffix}" });
        _rate = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.daily_rates (branch_id, purity_id, effective_from, sell_rate_per_gram, buy_rate_per_gram)
            VALUES (NULL, @P, now() - interval '1 day', 6500, 6400) RETURNING id
            """, new { P = _purity });
        _party = await InsertPartyAsync(credit: 1000m);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var endpoint in Expected.Keys)
            foreach (var role in AllRoles)
                data.Add(endpoint, role);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_against_each_endpoint(string endpoint, string role)
    {
        var response = await Call(endpoint, _tokens[role]);

        if (Expected[endpoint].Contains(role))
        {
            // Allowed: whatever the business answer (200, or 404 for the void stub), never 401/403.
            Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(MessageCodes.PermissionDenied, (await response.ReadAsync<object>()).Messages.Single().Code);
        }
    }

    [Theory]
    [InlineData(RoleLogins.Owner, "OWNER")]
    [InlineData(RoleLogins.Cashier, "CASHIER")]
    [InlineData(RoleLogins.Staff, "STAFF")]
    public async Task Login_and_session_tell_the_ui_the_role_and_its_permissions(string login, string role)
    {
        var signedIn = await _http.LoginAsAsync(Client, login);
        Assert.Equal(role, signedIn.Role);

        var me = (await (await _http.GetMeAsync(signedIn.AccessToken)).ReadAsync<SessionInfo>()).Data!;
        Assert.Equal(role, me.Role);
        Assert.Equal(signedIn.Permissions, me.Permissions);
        Assert.Equal(login == RoleLogins.Owner, me.Permissions.Contains(Permissions.DocumentsVoid));
        Assert.Equal(login != RoleLogins.Staff, me.Permissions.Contains(Permissions.PartiesEdit)); // unknown role: read-only
    }

    // ---------------------------------------------------------------- checks inside a save payload

    [Fact]
    public async Task A_cashier_edits_a_party_but_not_its_limits_or_active_flag()
    {
        var cashier = _tokens[C];
        var id = await InsertPartyAsync(credit: 5000m, metal: 10m);

        // Ordinary edit: the form sends the stored limits back unchanged → allowed.
        Assert.Equal(HttpStatusCode.OK, (await SaveParty(cashier, update: PartyUpdate(id, 1, credit: 5000m, metal: 10m))).StatusCode);

        await AssertDenied(await SaveParty(cashier, update: PartyUpdate(id, 2, credit: 9000m, metal: 10m)), "creditLimitInr");
        await AssertDenied(await SaveParty(cashier, update: PartyUpdate(id, 2, credit: 5000m, metal: 11m)), "metalLimitGrams");
        await AssertDenied(await SaveParty(cashier, update: PartyUpdate(id, 2, credit: 5000m, metal: 10m, active: false)), "isActive");

        // A manager may do all three.
        Assert.Equal(HttpStatusCode.OK,
            (await SaveParty(_tokens[M], update: PartyUpdate(id, 2, credit: 9000m, metal: 11m, active: false))).StatusCode);
    }

    [Fact]
    public async Task A_refused_save_changes_nothing()
    {
        var id = await InsertPartyAsync(credit: 5000m);
        await AssertDenied(await SaveParty(_tokens[C], update: PartyUpdate(id, 1, credit: 1m, metal: 0m, name: "Changed")), "creditLimitInr");

        await using var conn = db.OpenClient(Client);
        var row = await conn.QuerySingleAsync<(string Name, decimal Credit)>(
            "SELECT name, credit_limit_inr FROM core.parties WHERE id = @id", new { id });
        Assert.NotEqual("Changed", row.Name);
        Assert.Equal(5000m, row.Credit);
    }

    // ---------------------------------------------------------------- demoted / disabled users

    [Fact]
    public async Task A_demoted_user_loses_the_right_within_the_cache_period_without_signing_out()
    {
        var (userId, login) = await CreateUserAsync("MANAGER");
        var token = (await _http.LoginAsAsync(Client, login)).AccessToken;
        Assert.Equal(HttpStatusCode.OK, (await AddRate(token, allBranches: false)).StatusCode);

        await ExecClientAsync("UPDATE core.users SET role = 'CASHIER' WHERE id = @userId", new { userId });
        ExpireAccessCache(userId); // stands in for the 30 s cache running out

        var refused = await AddRate(token, allBranches: false); // same token, still valid for ~30 minutes
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(MessageCodes.PermissionDenied, (await refused.ReadAsync<object>()).Messages.Single().Code);

        var me = (await (await _http.GetMeAsync(token)).ReadAsync<SessionInfo>()).Data!;
        Assert.Equal("CASHIER", me.Role);
        Assert.DoesNotContain(Permissions.RatesAdd, me.Permissions);
    }

    [Fact]
    public async Task A_disabled_user_gets_401_everywhere()
    {
        var (userId, login) = await CreateUserAsync("ADMIN");
        var token = (await _http.LoginAsAsync(Client, login)).AccessToken;

        await ExecClientAsync("UPDATE core.users SET is_active = FALSE WHERE id = @userId", new { userId });
        ExpireAccessCache(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetMeAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call("parties.list", token)).StatusCode);
    }

    [Fact]
    public async Task A_disabled_login_gets_401_everywhere()
    {
        var (userId, login) = await CreateUserAsync("ADMIN");
        var token = (await _http.LoginAsAsync(Client, login)).AccessToken;

        await using (var control = db.OpenControl())
        {
            await control.ExecuteAsync("UPDATE control.client_login SET is_active = FALSE WHERE client_id = @C AND login_name = @L",
                new { C = Client.Id, L = login });
        }
        ExpireAccessCache(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Call("rates.list", token)).StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private Task<HttpResponseMessage> Call(string endpoint, string token) => endpoint switch
    {
        "rates.list" => _http.SendJsonAsync("/api/rates/list", new { page = new { index = 0, size = 5 } }, token),
        "rates.get" => _http.SendJsonAsync($"/api/rates/{_rate}", null, token, HttpMethod.Get),
        "rates.history" => _http.SendJsonAsync("/api/rates/history", new { purityId = _purity }, token),
        "rates.add" => AddRate(token, allBranches: false),
        "rates.addAllBranches" => AddRate(token, allBranches: true),
        "parties.list" => _http.SendJsonAsync("/api/parties/list", new { page = new { index = 0, size = 5 } }, token),
        "parties.get" => _http.SendJsonAsync($"/api/parties/{_party}", null, token, HttpMethod.Get),
        "parties.add" => SaveParty(token, add: NewParty(credit: 0m)),
        "parties.addWithLimits" => SaveParty(token, add: NewParty(credit: 2500m)),
        "lookup.search" => _http.SendJsonAsync("/api/lookup/party.any", new { text = "A" }, token),
        "lookup.resolve" => _http.SendJsonAsync("/api/lookup/party.any/resolve", new { values = new[] { _party } }, token),
        "documents.void" => _http.SendJsonAsync("/api/documents/sale.invoice/1/void", new { reason = "test", rowVersion = 1 }, token),
        _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, null),
    };

    private Task<HttpResponseMessage> AddRate(string token, bool allBranches) =>
        _http.SendJsonAsync("/api/rates/save", new
        {
            add = new[] { new { purityId = _purity, sellRatePerGram = 6600m, buyRatePerGram = 6500m, allBranches } },
            update = Array.Empty<object>(),
            delete = Array.Empty<object>(),
        }, token);

    private Task<HttpResponseMessage> SaveParty(string token, object? add = null, object? update = null) =>
        _http.SendJsonAsync("/api/parties/save", new
        {
            add = add is null ? Array.Empty<object>() : [add],
            update = update is null ? Array.Empty<object>() : [update],
            delete = Array.Empty<object>(),
        }, token);

    private static object NewParty(decimal credit) => new
    {
        partyCode = $"AC-{Suffix()}", name = "Access test", isCustomer = true, isActive = true,
        creditLimitInr = credit, metalLimitGrams = 0m,
    };

    private static object PartyUpdate(long id, int rowVersion, decimal credit, decimal metal, bool active = true, string name = "Access test") => new
    {
        id, rowVersion, name, isCustomer = true, isActive = active, creditLimitInr = credit, metalLimitGrams = metal,
    };

    private static async Task AssertDenied(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var message = (await response.ReadAsync<object>()).Messages.Single();
        Assert.Equal(MessageCodes.PermissionDenied, message.Code);
        Assert.Equal(field, message.Field);
    }

    private async Task<long> InsertPartyAsync(decimal credit, decimal metal = 0m)
    {
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, is_customer, credit_limit_inr, metal_limit_grams)
            VALUES (@Code, 'Access test', TRUE, @credit, @metal) RETURNING id
            """, new { Code = $"AC-{Suffix()}", credit, metal });
    }

    /// <summary>A user + login of its own, so changing it never affects another test.</summary>
    private async Task<(string UserId, string Login)> CreateUserAsync(string role)
    {
        var login = $"acc-{Suffix().ToLowerInvariant()}";
        var userId = $"{Client.Code.ToLowerInvariant()}-{login}";
        await ExecClientAsync("""
            INSERT INTO core.users (id, branch_id, username, full_name, role) VALUES (@userId, @B, @userId, 'Access test', @role)
            """, new { userId, B = Client.HomeBranchId, role });
        await using var control = db.OpenControl();
        await control.ExecuteAsync("""
            INSERT INTO control.client_login (client_id, login_name, user_id, password_hash) VALUES (@C, @login, @userId, @H)
            """, new { C = Client.Id, login, userId, H = LoginService.HashPassword(Client.Password) });
        return (userId, login);
    }

    private async Task ExecClientAsync(string sql, object args)
    {
        await using var conn = db.OpenClient(Client);
        await conn.ExecuteAsync(sql, args);
    }

    private void ExpireAccessCache(string userId) =>
        db.App.Services.GetRequiredService<IMemoryCache>().Remove(UserAccess.CacheKey(Client.Id, userId));

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
}
