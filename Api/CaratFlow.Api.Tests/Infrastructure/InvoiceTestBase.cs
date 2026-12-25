using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Tests.Billing;
using Dapper;

namespace CaratFlow.Api.Tests.Infrastructure;

/// <summary>
/// What the billing tests share: one branch, purity and rate per test (so number series and drafts never mix), signed in
/// as a cashier, and helpers for tags, rates, parties and calls. The owner login only creates test data.
/// </summary>
public abstract class InvoiceTestBase(PostgresFixture db) : IAsyncLifetime
{
    protected const string Base = "/api/sales/invoices";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected readonly HttpClient _http = db.App.CreateClient();
    protected PostgresFixture Db => db;
    protected TestClient Client => db.ClientA;
    protected string _token = "", _suffix = "", _prefix = "";
    protected long _branch, _category, _purity, _stoneType;
    private int _tagCount, _partyCount;

    public async Task InitializeAsync()
    {
        _suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await using var conn = db.OpenClient(Client);
        _prefix = NewPrefix();
        _branch = await NewBranchAsync($"DB{_suffix}", "24", _prefix);
        _category = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix) VALUES (@C, 'Draft ring', 'GOLD', 'DRFT') RETURNING id
            """, new { C = $"DC{_suffix}" });
        _stoneType = await conn.ExecuteScalarAsync<long>(
            "INSERT INTO inventory.stone_type (code, name, default_unit) VALUES (@C, 'Draft stone', 'G') RETURNING id", new { C = $"DS{_suffix}" });
        _purity = await NewPurityAsync(91.6m);
        await NewRateAsync(_purity, 6000m, 5900m);
        _token = await SignInAsync(RoleLogins.Cashier, _branch);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- helpers: golden bills --------------------------------------------------------------------------------

    /// <summary>
    /// Creates the fixture's tags, purities and rates. The server has ONE buy rate per metal, and golden bill 6 values
    /// two pieces of old gold at two rates: there both use the first rate, and BillCalculator (proven on the fixture
    /// itself by GoldenBillTests) gives the changed amounts. Its lines still come from the fixture.
    /// </summary>
    protected async Task<(object Request, JsonNode Expected)> PrepareGoldenAsync(string file)
    {
        var fixture = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Billing", "GoldenBills", file)))!;
        var input = fixture["input"].Deserialize<BillInput>(Json)!;
        var expected = fixture["expected"]!;

        var lines = new List<object>();
        foreach (var line in input.Lines)
        {
            var purity = await NewPurityAsync(line.Tag.TouchPercent);
            await NewRateAsync(purity, line.RatePerGram, line.RatePerGram);
            var tag = await NewTagAsync(line.Tag.GrossWt, line.Tag.MakingType, line.Tag.MakingValue, purity, line.Tag.TouchPercent,
                line.Tag.StoneWt, line.StoneAmount);
            lines.Add(new { tagId = tag, tagRowVersion = 1, discountAmount = line.DiscountAmount });
        }
        if (input.OldGold.Count > 0)
        {
            var rate = input.OldGold[0].RatePerGram;
            await NewRateAsync(await FineGoldAsync(), rate, rate);
            if (input.OldGold.Any(o => o.RatePerGram != rate))
            {
                var oneRate = input with { OldGold = input.OldGold.Select(o => o with { RatePerGram = rate }).ToList() };
                var recalculated = JsonSerializer.SerializeToNode(BillCalculator.Calculate(oneRate, BillRules.V1Assumed), Json)!;
                expected["totals"] = recalculated["totals"]!.DeepClone();
                for (var i = 0; i < input.OldGold.Count; i++)
                    foreach (var field in new[] { "ratePerGram", "amount" })
                        expected["oldGold"]![i]![field] = recalculated["oldGold"]![i]![field]!.DeepClone();
            }
        }
        var request = new
        {
            custName = "Golden", custAddress = "1 Ring Road", custStateCode = input.IsInterState ? "27" : null, lines,
            oldGold = input.OldGold.Select(o => new { o.Description, o.MetalType, o.GrossWt, o.LessWt, o.TouchPercent }),
            payments = input.Payments,
        };
        return (request, expected);
    }

    // ---- helpers: calls ----------------------------------------------------------------------------------------

    protected static object Bill(params long[] tags) => new { lines = tags.Select(t => new { tagId = t, tagRowVersion = 1 }) };

    protected async Task<string> SignInAsync(string login, long branch)
    {
        var response = await _http.PostLoginAsync(Client.Code, login, Client.Password, branch);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadAsync<LoginResponse>()).Data!.AccessToken;
    }

    protected static async Task<JsonNode> DataAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!["data"]!;
    }

    protected async Task<JsonNode> OkAsync(string action, object body, HttpClient? http = null, string? token = null) =>
        await DataAsync(await (http ?? _http).SendJsonAsync($"{Base}/{action}", body, token ?? _token));

    protected async Task<List<Common.Models.ApiMessage>> RefusedAsync(HttpStatusCode status, string action, object body)
    {
        var response = await _http.SendJsonAsync($"{Base}/{action}", body, _token);
        Assert.True(response.StatusCode == status, await response.Content.ReadAsStringAsync());
        var messages = (await response.ReadAsync<object>()).Messages;
        Assert.All(messages, m => Assert.NotEqual(m.Code, m.Text)); // a code without a seeded text comes back as itself
        return messages;
    }

    protected async Task<JsonNode> GetAsync(long id) =>
        await DataAsync(await _http.SendJsonAsync($"{Base}/{id}", null, _token, HttpMethod.Get));

    protected Task<HttpResponseMessage> DeleteAsync(long id, int rowVersion, string token) =>
        _http.SendJsonAsync($"{Base}/{id}?rowVersion={rowVersion}", null, token, HttpMethod.Delete);

    protected async Task<JsonArray> DraftsAsync(string token) =>
        (await DataAsync(await _http.SendJsonAsync($"{Base}/drafts/list", new { }, token))).AsArray();

    protected static List<(int, long)> LineTags(JsonNode bill) =>
        bill["lines"]!.AsArray().Select(l => ((int)l!["lineNo"]!, (long)l["tagId"]!)).ToList();

    protected static List<(string, string?, string)> Warnings(JsonNode result) =>
        result["warnings"]!.AsArray().Select(w => ((string)w!["code"]!, (string?)w["field"], (string)w["severity"]!)).ToList();

    protected static void AssertMatches(JsonNode expected, JsonNode bill)
    {
        var mismatches = new List<string>();
        GoldenBillTests.Compare("", expected, bill, mismatches);
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
    }

    // ---- helpers: data -----------------------------------------------------------------------------------------

    /// <summary>A branch with every detail a tax invoice needs (D18), and a fake GSTIN of its state.</summary>
    protected async Task<long> NewBranchAsync(string code, string? state, string? prefix = null)
    {
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.branches (code, name, legal_name, address, city, pincode, phone, gstin, bis_license_no, state_code, invoice_prefix)
            VALUES (@code, @code, @Legal, '1 Test Bazaar', 'Ahmedabad', '380001', '07912345678', @Gstin, 'HM/C-0000000', @state, @prefix)
            RETURNING id
            """, new { code, state, prefix, Legal = $"{code} Jewellers Pvt Ltd", Gstin = PostgresFixture.FakeGstin(state) });
    }

    /// <summary>
    /// Four capital letters, never the same twice in one test run (prefixes are unique in the shared database, and random
    /// ones collided now and then): a counter from a random start, written in base 26.
    /// </summary>
    internal static string NewPrefix()
    {
        while (true)
        {
            var n = Interlocked.Increment(ref _prefixCounter) % (26 * 26 * 26 * 26);
            var letters = new char[4];
            for (var i = 3; i >= 0; i--, n /= 26) letters[i] = (char)('A' + n % 26);
            var prefix = new string(letters);
            if (prefix != "MAIN") return prefix; // the seeded branch's
        }
    }

    private static int _prefixCounter = Random.Shared.Next(26 * 26 * 26 * 26);

    protected async Task<long> NewPurityAsync(decimal touch)
    {
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>(
            "INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@Code, 'Draft gold', 'GOLD', @touch) RETURNING id",
            new { Code = $"DP{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}", touch });
    }

    protected async Task<long> FineGoldAsync()
    {
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("SELECT id FROM core.metal_purities WHERE code = 'AU999'");
    }

    /// <summary>A rate for this test's branch, in force since a minute ago unless told otherwise.</summary>
    protected async Task NewRateAsync(long purity, decimal sell, decimal buy, DateTimeOffset? from = null, long? branch = null, bool allBranches = false)
    {
        await using var conn = db.OpenClient(Client);
        await conn.ExecuteAsync("""
            INSERT INTO core.daily_rates (branch_id, purity_id, effective_from, sell_rate_per_gram, buy_rate_per_gram)
            VALUES (@Branch, @purity, @From, @sell, @buy)
            """, new { Branch = allBranches ? (long?)null : branch ?? _branch, purity, From = from ?? DateTimeOffset.UtcNow.AddMinutes(-1), sell, buy });
    }

    /// <summary>Never by chance in an answer: tag numbers and codes are random hex, which has no K (it was 123A once).</summary>
    protected const string PanLast4 = "123K";

    protected async Task<long> NewPartyAsync(string? state, string? gstin, bool pan = false, string phone = "9876543210")
    {
        await using var conn = db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, phone, address, state_code, gstin, is_customer, pan_enc, pan_hmac, pan_last4)
            VALUES (@Code, 'Draft party', @phone, '5 MG Road', @state, @gstin, TRUE, @Pan, @Pan, @Last4) RETURNING id
            """, new { Code = $"DU{_suffix}{++_partyCount}", state, gstin, phone, Pan = pan ? new byte[] { 1 } : null, Last4 = pan ? PanLast4 : null });
    }

    /// <summary>An IN_STOCK tag at row_version 1, with one stone line when it has a stone weight.</summary>
    protected async Task<long> NewTagAsync(decimal gross, string makingType = "FIXED", decimal making = 100m, long? purity = null, decimal touch = 91.6m,
        decimal stoneWt = 0m, decimal stoneAmount = 0m, long? branch = null)
    {
        await using var conn = db.OpenClient(Client);
        await using var tx = await OpenTransactionAsync(conn); // the stone total is checked at COMMIT
        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt,
                                       making_type, making_value, received_on)
            VALUES (@No, @Branch, @_category, @Purity, @touch, @gross, @stoneWt, @gross - @stoneWt,
                    round((@gross - @stoneWt) * @touch / 100, 3), @makingType, @making, CURRENT_DATE)
            RETURNING id
            """, new
        {
            No = $"DT{_suffix}{++_tagCount}", Branch = branch ?? _branch, _category, Purity = purity ?? _purity, touch, gross, stoneWt, makingType, making,
        }, tx);
        if (stoneWt > 0)
        {
            await conn.ExecuteAsync("""
                INSERT INTO inventory.tag_stone (tag_id, line_no, stone_type_id, pieces, weight, weight_unit, weight_g, amount)
                VALUES (@id, 1, @_stoneType, 1, @stoneWt, 'G', @stoneWt, @stoneAmount)
                """, new { id, _stoneType, stoneWt, stoneAmount }, tx);
        }
        await tx.CommitAsync();
        return id;

        static async Task<Npgsql.NpgsqlTransaction> OpenTransactionAsync(Npgsql.NpgsqlConnection conn)
        {
            await conn.OpenAsync();
            return await conn.BeginTransactionAsync();
        }
    }
}
