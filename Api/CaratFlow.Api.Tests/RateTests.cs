using System.Net;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Rates;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Daily rates end to end over HTTP: add-only (D12) in the API and in the database (migration 107), branch
/// ownership (this branch or all branches), validation without silent rounding, and the rate history report
/// with Indian calendar days and server averages. Rates are never deleted, so each run uses its own purity.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RateTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly HttpClient _http = db.App.CreateClient();
    private TestClient Client => db.ClientA;
    private string _token = "";
    private string _userId = "";
    private long _purity;
    private long _inactivePurity;

    public async Task InitializeAsync()
    {
        // The owner: these tests add "all branches" rates (D14: OWNER/ADMIN). Roles are covered in AccessTests.
        var login = await _http.LoginAsAsync(Client, RoleLogins.Owner);
        (_token, _userId) = (login.AccessToken, login.UserId);
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await using var conn = db.OpenClient(Client);
        _purity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Test 22K', 'GOLD', 91.6) RETURNING id
            """, new { C = $"T{suffix}" });
        _inactivePurity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent, is_active) VALUES (@C, 'Old', 'GOLD', 75, FALSE) RETURNING id
            """, new { C = $"X{suffix}" });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> Save(object? add = null, object? update = null, object? delete = null) =>
        _http.SendJsonAsync("/api/rates/save", new
        {
            add = add is null ? Array.Empty<object>() : [add],
            update = update is null ? Array.Empty<object>() : [update],
            delete = delete is null ? Array.Empty<object>() : [delete],
        }, _token);

    private async Task<long> AddOk(object add)
    {
        var response = await Save(add);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single((await response.ReadAsync<MasterSaveResponse<long>>()).Data!.InsertedKeys);
    }

    private static async Task<List<(string Code, string? Field)>> Errors(HttpResponseMessage response) =>
        (await response.ReadAsync<object>()).Messages.Select(m => (m.Code, m.Field)).ToList();

    private async Task<long> InsertRaw(string effectiveFromUtc, decimal sell, decimal buy, long? branchId)
    {
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.daily_rates (branch_id, purity_id, effective_from, sell_rate_per_gram, buy_rate_per_gram)
            VALUES (@B, @P, @At::timestamptz, @S, @Buy) RETURNING id
            """, new { B = branchId, P = _purity, At = effectiveFromUtc, S = sell, Buy = buy });
    }

    [Fact]
    public async Task A_rate_belongs_to_this_branch_unless_marked_all_branches()
    {
        var own = await AddOk(new { purityId = _purity, sellRatePerGram = 6500.1234m, buyRatePerGram = 6400m });
        var shared = await AddOk(new { purityId = _purity, sellRatePerGram = 6501m, buyRatePerGram = 6401m, allBranches = true });

        await using var conn = db.OpenClient(Client);
        var rows = (await conn.QueryAsync<(long Id, long? BranchId, string? CreatedBy)>(
            "SELECT id, branch_id, created_by FROM core.daily_rates WHERE id = ANY(@Ids) ORDER BY id", new { Ids = new[] { own, shared } })).ToList();
        Assert.NotNull(rows[0].BranchId);                  // the login's branch
        Assert.Null(rows[1].BranchId);                     // D12: "all branches"
        Assert.All(rows, r => Assert.Equal(_userId, r.CreatedBy)); // audit trigger fills it

        var dto = (await (await _http.SendJsonAsync($"/api/rates/{own}", null, _token, HttpMethod.Get)).ReadAsync<RateDto>()).Data!;
        Assert.Equal((6500.1234m, 6400m, false), (dto.SellRatePerGram, dto.BuyRatePerGram, dto.AllBranches));
        Assert.True(dto.EffectiveFrom > DateTimeOffset.UtcNow.AddMinutes(-5)); // blank = now
    }

    [Fact]
    public async Task Rates_are_add_only_in_the_api_and_in_the_database()
    {
        var id = await AddOk(new { purityId = _purity, sellRatePerGram = 100m, buyRatePerGram = 90m });

        var update = await Save(update: new { id, purityId = _purity, sellRatePerGram = 1m, buyRatePerGram = 1m });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, update.StatusCode);
        Assert.Equal(MessageCodes.RateAddOnly, (await Errors(update))[0].Code);
        var delete = await Save(delete: new { id });
        Assert.Equal(MessageCodes.RateAddOnly, (await Errors(delete))[0].Code);

        // Raw SQL is refused too (migration 107), including TRUNCATE, which skips row triggers.
        await using var conn = db.OpenClient(Client);
        foreach (var sql in new[]
        {
            "UPDATE core.daily_rates SET sell_rate_per_gram = 1 WHERE id = @id",
            "DELETE FROM core.daily_rates WHERE id = @id",
            "TRUNCATE core.daily_rates CASCADE",
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { id }));
            Assert.Equal(PostgresErrorMap.AddOnly, ex.SqlState);
        }
        Assert.Equal(100m, await conn.ExecuteScalarAsync<decimal>("SELECT sell_rate_per_gram FROM core.daily_rates WHERE id = @id", new { id }));
    }

    [Fact]
    public async Task Every_input_error_comes_back_at_once_and_nothing_is_rounded()
    {
        var bad = await Save(new { sellRatePerGram = 0m, buyRatePerGram = 6400.12345m });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal(
            new[] { (MessageCodes.FieldRequired, (string?)"purityId"), (MessageCodes.ValueMustBePositive, "sellRatePerGram"), (MessageCodes.TooManyDecimals, "buyRatePerGram") },
            (await Errors(bad)).ToArray());

        Assert.Equal((MessageCodes.RateBuyAboveSell, "buyRatePerGram"),
            Assert.Single(await Errors(await Save(new { purityId = _purity, sellRatePerGram = 6400m, buyRatePerGram = 6500m }))));
        Assert.Equal((MessageCodes.RateBackdated, "effectiveFrom"),
            Assert.Single(await Errors(await Save(new { purityId = _purity, sellRatePerGram = 2m, buyRatePerGram = 1m, effectiveFrom = DateTimeOffset.UtcNow.AddHours(-1) }))));
        Assert.Equal((MessageCodes.PurityNotFound, "purityId"),
            Assert.Single(await Errors(await Save(new { purityId = _inactivePurity, sellRatePerGram = 2m, buyRatePerGram = 1m }))));
    }

    [Fact]
    public async Task Another_branchs_rate_is_invisible()
    {
        var other = await InsertRaw("2026-01-05 05:00:00+00", 50m, 40m, Client.OtherBranchId);
        var list = await _http.SendJsonAsync("/api/rates/list",
            new { filters = new { purityId = new { op = "eq", value = _purity } }, page = new { index = 0, size = 500 } }, _token);
        Assert.DoesNotContain((await list.ReadAsync<List<RateListItem>>()).Data!, r => r.Id == other);

        var get = await _http.SendJsonAsync($"/api/rates/{other}", null, _token, HttpMethod.Get);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
    }

    [Fact]
    public async Task History_uses_indian_calendar_days_and_server_averages_rounded_half_away_from_zero()
    {
        // 18:29 UTC = 23:59 IST on the 10th; 18:31 UTC = 00:01 IST on the 11th.
        await InsertRaw("2025-03-10 18:29:00+00", 1.0000m, 0.5000m, branchId: null);
        var first = await InsertRaw("2025-03-10 18:31:00+00", 1.0000m, 0.5000m, branchId: null);
        var second = await InsertRaw("2025-03-11 10:00:00+00", 1.0001m, 0.5001m, branchId: null);
        await InsertRaw("2025-03-11 18:30:00+00", 9m, 8m, branchId: null); // 00:00 IST on the 12th: outside

        var response = await _http.SendJsonAsync("/api/rates/history",
            new { purityId = _purity, fromDate = "2025-03-11", toDate = "2025-03-11", query = new { page = new { index = 0, size = 1 } } }, _token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.ReadAsync<RateHistoryResponse>();

        Assert.Equal(2, body.Pagination!.TotalCount);                    // totals cover every row,
        Assert.Equal(second, Assert.Single(body.Data!.Rows).Id);          // not just this page (newest first)
        Assert.Equal(1.0001m, body.Data.Totals["sellRatePerGram"]);       // avg 1.00005 → 1.0001 (not banker's 1.0000)
        Assert.Equal(0.5001m, body.Data.Totals["buyRatePerGram"]);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task History_needs_a_purity_and_a_sane_date_range()
    {
        var missing = await _http.SendJsonAsync("/api/rates/history", new { fromDate = "2025-03-01", toDate = "2025-03-11" }, _token);
        Assert.Equal((MessageCodes.FieldRequired, "purityId"), Assert.Single(await Errors(missing)));

        var backwards = await _http.SendJsonAsync("/api/rates/history", new { purityId = _purity, fromDate = "2025-03-11", toDate = "2025-03-01" }, _token);
        Assert.Equal((MessageCodes.DateRangeInvalid, "toDate"), Assert.Single(await Errors(backwards)));

        var tooLong = await _http.SendJsonAsync("/api/rates/history", new { purityId = _purity, fromDate = "2024-01-01", toDate = "2025-03-01" }, _token);
        Assert.Equal((MessageCodes.DateRangeTooLong, "toDate"), Assert.Single(await Errors(tooLong)));

        var blank = await _http.SendJsonAsync("/api/rates/history", new { purityId = _purity }, _token); // last 30 days
        Assert.Equal(HttpStatusCode.OK, blank.StatusCode);
    }
}
