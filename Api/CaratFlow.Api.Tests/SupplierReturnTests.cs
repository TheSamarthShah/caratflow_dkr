using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Goods going back to a supplier (D27 step 3, migration 135), with the API and the raw SQL running as <c>caratflow_app</c> (D17). The
/// figures are those of the plan's tables. Every test has its own branch and supplier, and its own clock.
/// Other parts: <c>.Database</c> (the guards themselves), <c>.Shares</c>, <c>.Moments</c> (two at once), <c>.Account</c> (settler, credit
/// note, money back), <c>.Stock</c> (counts, estimates, bills), <c>.Evening</c> (day close and summary).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class SupplierReturnTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private const string Url = "/api/purchases";
    private FakeTimeProvider _clock = null!;
    private CaratFlowApp _app = null!;
    private HttpClient _shop = null!;
    private string _manager = "", _owner = "";
    private long _supplier;
    private int _billCount;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _clock = new FakeTimeProvider(Ist(10, 10));
        _app = Db.CreateClockedApp(_clock);
        _shop = _app.CreateClient();
        _manager = await SignInAsync(RoleLogins.Manager, _branch);
        _owner = await SignInAsync(RoleLogins.Owner, _branch);
        _supplier = await NewSupplierAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using (var conn = Db.OpenClient(Client)) Assert.Equal(0m, await conn.ExecuteScalarAsync<decimal>(AccountRule));
        _shop.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>
    /// The rule for every test: all account rows together are bills - cancels - payments - returns + openings + money back, each with
    /// what was taken back. 0 = it holds, to the paisa.
    /// </summary>
    internal const string AccountRule = """
        SELECT (SELECT COALESCE(sum(amount), 0) FROM purchase.account_entry) - (SELECT COALESCE(sum(total_amount), 0) FROM purchase.bill)
             + (SELECT COALESCE(sum(b.total_amount), 0) FROM purchase.bill_cancel c JOIN purchase.bill b ON b.id = c.bill_id)
             + (SELECT COALESCE(sum(CASE WHEN corrects_id IS NULL THEN amount ELSE -amount END), 0) FROM purchase.payment)
             + (SELECT COALESCE(sum(CASE WHEN corrects_id IS NULL THEN total_amount ELSE -total_amount END), 0) FROM purchase.goods_return)
             - (SELECT COALESCE(sum(amount), 0) FROM purchase.opening)
             - (SELECT COALESCE(sum(CASE WHEN corrects_id IS NULL THEN amount ELSE -amount END), 0) FROM purchase.money_back)
        """;

    /// <summary>June 2027, Indian time.</summary>
    private static DateTimeOffset Ist(int day, int hour, int minute = 0) => new DateTimeOffset(2027, 6, day, hour, minute, 0, TimeSpan.FromMinutes(330)).ToUniversalTime();
    private void At(int day, int hour, int minute = 0) => _clock.SetUtcNow(Ist(day, hour, minute));
    private static decimal Dec(JsonNode node, string field) => (decimal)node[field]!;
    private static long Id(JsonNode node) => (long)node["id"]!;

    // ---- data ------------------------------------------------------------------------------------------------------------

    private async Task<long> NewSupplierAsync(string name = "Mehta Gold", bool gstin = true, bool customer = false, string phone = "9876500000")
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, phone, address, city, gstin, is_supplier, is_customer)
            VALUES (@Code, @name, @phone, '7 Zaveri Bazaar', 'Mumbai', @Gstin, TRUE, @customer) RETURNING id
            """, new { Code = $"SR{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}", name, customer, phone, Gstin = gstin ? PostgresFixture.FakeGstin("24") : null });
    }

    private sealed record Billed(long Id, string No, long[] Lines);

    /// <summary>A bill with a line per entry: pieces, net weight, price. By default 3 % GST on goods and other charges.</summary>
    private async Task<Billed> BillAsync((int Pieces, decimal Net, decimal Amount)[] lines, decimal other = 0m, decimal? gst = null, decimal roundOff = 0m,
        string? payBy = null, long? supplier = null, string? token = null)
    {
        var goods = lines.Sum(l => l.Amount);
        var tax = gst ?? Math.Round((goods + other) * 0.03m, 2, MidpointRounding.AwayFromZero);
        var saved = await DataAsync(await _shop.SendJsonAsync(Url, new
        {
            saveKey = Guid.NewGuid(),
            header = new { supplierId = supplier ?? _supplier, supplierBillNo = $"R-{Interlocked.Increment(ref _billCount)}", supplierBillDate = "2027-02-01", payBy },
            lines = new { add = lines.Select(l => new { categoryId = _category, purityId = _purity, pieces = l.Pieces, grossWt = l.Net, amount = l.Amount }) },
            totals = new { otherAmount = other, gstAmount = tax, roundOff, totalAmount = goods + other + tax + roundOff },
        }, token ?? _manager));
        var detail = saved["detail"]!;
        return new Billed(Id(detail["bill"]!), (string)detail["bill"]!["billNo"]!, detail["lines"]!.AsArray().Select(l => Id(l!)).ToArray());
    }

    private Task<HttpResponseMessage> SendTagAsync(long? line, decimal gross, string? huid = null, decimal? cost = null, long? supplier = null, string? token = null) =>
        _shop.SendJsonAsync("/api/stock/tags/save", new
        {
            header = new { categoryId = _category, purityId = _purity, grossWt = gross, makingType = "FIXED", makingValue = 100m, purchaseLineId = line, costAmount = cost, supplierId = supplier },
            huids = huid is null ? null : new { add = new[] { new { huid } } },
        }, token ?? _manager);

    private async Task<long> TagAsync(long? line, decimal gross, string? huid = null, decimal? cost = null, long? supplier = null) =>
        Id((await DataAsync(await SendTagAsync(line, gross, huid, cost, supplier)))["tag"]!);

    private async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.ExecuteScalarAsync<T>(sql, args))!;
    }

    private Task<string> StatusAsync(long tag) => ScalarAsync<string>("SELECT status FROM inventory.tag WHERE id = @tag", new { tag });

    /// <summary>Refused with this status; the first message has this code, and every message has a seeded text.</summary>
    private static async Task<List<ApiMessage>> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var messages = (await response.ReadAsync<object>()).Messages;
        Assert.Equal(code, messages[0].Code);
        Assert.All(messages, m => Assert.NotEqual(m.Code, m.Text));
        return messages;
    }
}
