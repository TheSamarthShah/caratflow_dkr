using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Summary;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Tests;

/// <summary>The day close (D21) and the evening summary (D23) with returns, credit notes and money back.</summary>
public sealed partial class SupplierReturnTests
{
    // ---- day close -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cash_back_comes_into_the_drawer_once_and_no_other_way_of_paying_does()
    {
        await AdvanceAsync(100000m);
        await EnterCashAsync(50000m);
        await MoneyBackAsync(12000m, "CASH");
        await DataAsync(await CorrectMoneyBackAsync(Id(await MoneyBackAsync(700m, "CASH"))));
        foreach (var mode in new[] { "UPI", "BANK" }) await MoneyBackAsync(3000m, mode);
        await PayAsync(400m, "CASH", advance: 400m);

        var before = await CashDayAsync(10);
        Assert.Equal((1, 2, 1, 0, 0), ((int)before["suppliers"]!["paid"]!, (int)before["suppliers"]!["moneyBack"]!, (int)before["suppliers"]!["moneyBackUndone"]!,
            (int)before["suppliers"]!["moneyBackToday"]!, (int)before["suppliers"]!["moneyBackUndoneToday"]!));
        Blind(before, "12000");
        var count = await CountCashAsync(61600m, 10);
        var k = count["count"]!;
        Assert.Equal((12700m, 1100m, 61600m, 0m), (Dec(k, "suppliersIn"), Dec(k, "suppliersOut"), Dec(k, "expected"), Dec(k, "difference")));
        Assert.Equal((0m, 0m, 0m), (Dec(k, "upiTotal"), Dec(k, "bankTotal"), Dec(k, "chequeTotal")));
        Assert.Equal((1, 3), ((int)k["suppliersSeen"]!, (int)k["moneyBackSeen"]!));

        // After the count: told as something new; after the closing: late cash of the next one.
        At(10, 20);
        await MoneyBackAsync(500m, "CASH");
        var seen = (await CashDayAsync(10))["latestCount"]!;
        Assert.Equal((0, 1), ((int)seen["sinceCount"]!["suppliers"]!, (int)seen["sinceCount"]!["moneyBack"]!));
        var after = Assert.Single(seen["suppliersAfterFirstCount"]!.AsArray())!;
        Assert.Equal((500m, true, 0L), (Dec(after, "amount"), (bool)after["isMoneyBack"]!, (long)after["id"]!));
        Blind(seen);
        await CloseCashAsync(count);
        At(11, 10);
        var next = (await CountCashAsync(62100m, 11))["count"]!;
        Assert.Equal((500m, 0m, 0m), (Dec(next, "late"), Dec(next, "suppliersIn"), Dec(next, "difference")));

        var report = await ShopAsync("/api/cash/days/2027-06-10", null, HttpMethod.Get);
        Assert.Equal([12000m, 700m, -700m, -400m, 500m], report["suppliers"]!.AsArray().Select(s => Dec(s!, "amount")));
        Assert.Equal([true, true, true, false, true], report["suppliers"]!.AsArray().Select(s => (bool)s!["isMoneyBack"]!));
        Assert.Equal(1, (int)report["row"]!["entriesAfterFirstCount"]!);
        Assert.DoesNotContain("Mehta", report.ToJsonString());
    }

    /// <summary>20:00 UTC is 01:30 of the next Indian day, also at the turn of the financial year: the number, the drawer and the summary agree.</summary>
    [Fact]
    public async Task At_20_00_UTC_on_31_March_everything_belongs_to_the_first_of_April()
    {
        _clock.SetUtcNow(new DateTimeOffset(2028, 3, 31, 18, 0, 0, TimeSpan.Zero)); // 23:30
        var old = await AdvanceAsync(1000m);
        _clock.SetUtcNow(new DateTimeOffset(2028, 3, 31, 20, 0, 0, TimeSpan.Zero)); // 01:30 on 1 April
        var fresh = await AdvanceAsync(1000m);
        var money = await MoneyBackAsync(10m, "CASH");
        Assert.Equal(($"{_prefix}/G2728/000001", "2028-03-31"), ((string)old["returnNo"]!, (string)old["day"]!));
        Assert.Equal(($"{_prefix}/G2829/000001", "2028-04-01"), ((string)fresh["returnNo"]!, (string)fresh["day"]!));
        Assert.Equal(($"{_prefix}/M2829/000001", "2028-04-01"), ((string)money["moneyBackNo"]!, (string)money["day"]!));
        // Taken back in the new year: a number of the new year, the old one keeps its own.
        Assert.Equal($"{_prefix}/G2829/000002", (string)(await TakeBackAsync(old))["returnNo"]!);
    }

    // ---- evening summary -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_hears_of_each_return_once_with_its_grams_and_of_waiting_notes_in_one_line()
    {
        await SummaryAsync(); // the branch starts today
        var bill = await BillAsync([(3, 30m, 30000m)]);
        await PayAsync(30900m);
        long light = await TagAsync(null, 5m, supplier: _supplier), wrong = await TagAsync(null, 5m, supplier: _supplier);
        var first = await ReturnAsync(Piece(light, 4.75m, 9000m, 270m, "Secret stone fell out"), Loose(bill.Lines[0], 1, 10m), Missing(bill.Lines[0], 1, "Secret parcel", 10m));
        var second = await ReturnAsync(Piece(wrong, 5m, 1000m, 0m));
        var undone = await TakeBackAsync(second);
        await DataAsync(await NoteAsync(Id(first), "CN-SECRET", "2027-06-10", 1000m, 30m)); // not our figures
        await DataAsync(await WithdrawAsync(Id(first), "Secret typing"));
        await MoneyBackAsync(2000m, "CASH");
        await DataAsync(await CorrectMoneyBackAsync(Id(await MoneyBackAsync(100m, "UPI"))));
        At(10, 23, 50);
        await SummaryAsync();

        var (page, message, stored) = await EveningAsync(10);
        Assert.DoesNotContain("Secret", stored);
        Assert.DoesNotContain("SECRET", stored);
        Assert.DoesNotContain("Mehta", stored);
        var returns = page.Where(l => l.Code == "SUMMARY_SUPPLIER_RETURN").ToList();
        Assert.Equal([Id(first), Id(second)], returns.Select(l => l.Link.Id!.Value));
        Assert.All(returns, l => Assert.Equal("ATTENTION", l.Section));
        Assert.Equal((2, "14.750", (string)first["returnNo"]!), (returns[0].Params["pieces"], returns[0].Params["weight"], returns[0].Params["no"]));
        Assert.Equal("0.250", Assert.Single(returns[0].List).Params["weight"]);
        var claim = Assert.Single(page, l => l.Code == "SUMMARY_SHORT_SUPPLY");
        Assert.Equal((1, "10.000", "₹10,300.00"), (claim.Params["pieces"], claim.Params["weight"], claim.Params["amount"]));
        Assert.Equal((string)undone["returnNo"]!, Assert.Single(page, l => l.Code == "SUMMARY_RETURN_TAKEN_BACK").Params["no"]);
        Assert.Single(page, l => l.Code == "SUMMARY_CREDIT_NOTE_DIFFERS");
        Assert.Single(page, l => l.Code == "SUMMARY_CREDIT_NOTE_WITHDRAWN");
        Assert.Single(page, l => l.Code == "SUMMARY_MONEY_BACK_CORRECTED");
        Assert.Equal(["SUMMARY_PART_CASH", "SUMMARY_PART_UPI"], Assert.Single(page, l => l.Code == "SUMMARY_MONEY_BACK").List.Select(p => p.Code));
        Assert.Single(page, l => l.Code == "SUMMARY_NOT_CLOSED"); // cash came in
        Assert.DoesNotContain(page, l => l.Code == "SUMMARY_RETURNS_WAITING");
        // Two returns are one line of the message; it stays under a missing piece and above a void.
        Assert.Contains("Goods sent back to suppliers: returns 2, 3 pcs, 19.750 g", message);
        Assert.DoesNotContain("Goods sent back to a supplier:", message);

        // The next evening nothing of it again. On the 30th day one line, however many wait: the first one only, the second was taken back.
        _clock.SetUtcNow(Ist(10, 23, 50).AddDays(29));
        for (var run = 0; run < 6; run++) await SummaryAsync(); // a run writes only some days at a time
        Assert.DoesNotContain((await EveningAsync(11)).Page, l => l.Code.Contains("RETURN") || l.Code.Contains("CREDIT_NOTE") || l.Code.Contains("MONEY_BACK"));
        _clock.SetUtcNow(Ist(10, 23, 50).AddDays(30));
        await SummaryAsync();
        var waiting = Assert.Single((await EveningAsync(40)).Page, l => l.Code == "SUMMARY_RETURNS_WAITING");
        Assert.Equal((1, "₹29,870.00", 30, "RETURNS_WAITING"), (waiting.Params["count"], waiting.Params["amount"], waiting.Params["days"], waiting.Link.Kind));
        await DataAsync(await NoteAsync(Id(first), "CN-9", "2027-06-20", 29000m, 870m));
        _clock.SetUtcNow(Ist(10, 23, 50).AddDays(31));
        await SummaryAsync();
        Assert.DoesNotContain((await EveningAsync(41)).Page, l => l.Code == "SUMMARY_RETURNS_WAITING");
    }

    [Fact]
    public void In_the_message_a_missing_piece_comes_before_returns_and_returns_before_voids()
    {
        var day = new DateOnly(2027, 6, 10);
        var block = new SummaryBlock(day, day, 0, 0, [], [], [], [new(1, "B/1", day, 100m, "A")], [], [], [], 0, 0, [new(1, false, 1, 5m, "A")],
            Returns: new([new(1, "G/1", null, 1, 5m, 100m, 0, 0, 0, 0, 0, 0, "A")], [], [], []));
        var codes = SummaryLines.ForMessage(day, new(2000m, null, new(false, null), block, null)).Where(l => l.Section == "ATTENTION").Select(l => l.Code);
        Assert.Equal(["SUMMARY_COUNT_MISSING", "SUMMARY_SUPPLIER_RETURN", "SUMMARY_VOID"], codes);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private Task<JsonNode> CashDayAsync(int day) => CashierAsync($"/api/cash/day?day=2027-06-{day:D2}", null, HttpMethod.Get);
    private Task<JsonNode> EnterCashAsync(decimal amount) => CashierAsync("/api/cash/movements", new { entryKey = Guid.NewGuid(), kind = "OPENING", amount });
    private Task<JsonNode> CountCashAsync(decimal coins, int day) => CashierAsync("/api/cash/counts",
        new { countKey = Guid.NewGuid(), day = $"2027-06-{day:D2}", notes500 = 0, notes200 = 0, notes100 = 0, notes50 = 0, notes20 = 0, notes10 = 0, coins });
    private Task<JsonNode> CloseCashAsync(JsonNode count) => CashierAsync("/api/cash/closings", new { closeKey = Guid.NewGuid(), countId = Id(count["count"]!), toBank = 0m });
    private async Task<JsonNode> CashierAsync(string url, object? body, HttpMethod? method = null) => await DataAsync(await _shop.SendJsonAsync(url, body, _token, method));

    /// <summary>A cashier learns that and how much after the count, never which or whose.</summary>
    private static void Blind(JsonNode answer, string? amount = null)
    {
        var text = answer.ToJsonString();
        Assert.DoesNotContain("Mehta", text);
        Assert.DoesNotContain("/M2728/", text);
        if (amount is not null) Assert.DoesNotContain(amount, text);
    }

    private async Task SummaryAsync()
    {
        var s = _app.Services;
        await new SummaryJob(s.GetRequiredService<ControlDb>(), s.GetRequiredService<IDbConnectionFactory>(), s.GetRequiredService<SummaryOutbox>(),
                s.GetRequiredService<SummaryMessageText>(), s.GetRequiredService<IOptions<ClientModeOptions>>(), _clock, NullLogger<SummaryJob>.Instance)
            .RunClientAsync(new(Client.Id, Client.Code, Client.DbName), _branch, CancellationToken.None);
    }

    /// <summary>Day N counted from 1 June.</summary>
    private async Task<(IReadOnlyList<SummaryLine> Page, string Message, string Stored)> EveningAsync(int n)
    {
        var day = new DateOnly(2027, 6, 1).AddDays(n - 1);
        var stored = await ScalarAsync<string>("SELECT content::text FROM summary.day_summary WHERE branch_id = @_branch AND business_day = @day", new { _branch, day });
        var content = System.Text.Json.JsonSerializer.Deserialize<SummaryContent>(stored, System.Text.Json.JsonSerializerOptions.Web)!;
        return (SummaryLines.From(day, content), await _app.Services.GetRequiredService<SummaryMessageText>().WriteAsync("B", day, _clock.GetUtcNow(), content, default), stored);
    }
}
