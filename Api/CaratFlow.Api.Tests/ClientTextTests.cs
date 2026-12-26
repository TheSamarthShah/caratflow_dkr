using System.Reflection;
using CaratFlow.Api.Cash;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Core.Rates;
using CaratFlow.Api.Inventory.Counts;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Estimates;
using CaratFlow.Api.Summary;
using CaratFlow.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Codes the server sends WITHOUT their text, which the browser turns into words from its own texts (D9): a warning code
/// (a tag saved without HUID), or a stored value the screen shows through a prefix (`TAG_STATUS_IN_STOCK`). The browser
/// only gets texts of scope CLIENT or BOTH (`api/common/messages`); a SERVER-only text shows as the bare code. Every value
/// the server can send must therefore have such a text. Where a value set is a C# class its constants are read by
/// reflection, so a new constant without a text fails here.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ClientTextTests(PostgresFixture db)
{
    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    /// <summary>Where the browser resolves a code the server sent, and every code it can get there.</summary>
    public static TheoryData<string, string[]> Sent() => new()
    {
        // Tag save: TagSaveResponse.Warnings (TagService), shown by the tag screen.
        { "tag save warnings", [MessageCodes.HuidMissing] },
        { "tag status (bill scan, tag screen)", Constants(typeof(TagStatus)).Select(v => $"TAG_STATUS_{v}").ToArray() },
        { "payment and refund modes", PaymentModes.All.Select(v => $"PAY_MODE_{v}").ToArray() },
        { "estimate status (estimates list)", EstimateStatus.All.Select(v => $"ESTIMATE_STATUS_{v}").ToArray() },
        { "estimate piece changes (turning it into a bill)", Constants(typeof(PieceChanges)).Select(v => $"ESTIMATE_CHANGE_{v}").ToArray() },
        { "estimate pieces left out", Constants(typeof(LeftOutReasons)).Select(v => $"ESTIMATE_LEFT_OUT_{v}").ToArray() },
        { "stock movements (tag screen)", Constants(typeof(MovementTypes)).Select(v => $"MOVEMENT_{v}").ToArray() },
        { "stock count status", Constants(typeof(StockCountStatus)).Select(v => $"COUNT_STATUS_{v}").ToArray() },
        { "stock count result groups", Constants(typeof(CountOutcome)).Select(v => $"COUNT_GROUP_{v}").ToArray() },
        // TYPED, MOVED and RELABELLED (D26) are groups of the screen (count-result.ts GROUPS), not outcomes.
        { "stock count result groups across outcomes", ["COUNT_GROUP_TYPED", "COUNT_GROUP_MOVED", "COUNT_GROUP_RELABELLED"] },
        // Movement types of a count's result: StockCountSql.LatestMovement leaves out ADJUST.
        { "stock count movements", Constants(typeof(MovementTypes)).Where(v => v != MovementTypes.Adjust).Select(v => $"COUNT_MOVE_{v}").ToArray() },
        // Literals of StockCountSql (scan answers, result reasons): not a C# class, so listed here.
        { "stock count scan answers", new[] { "FOUND", "SOLD", "REMOVED", "OTHER_BRANCH", "OTHER_CATEGORY", "UNKNOWN" }.Select(v => $"COUNT_ANSWER_{v}").ToArray() },
        { "stock count reasons", new[] { "REMOVED", "MOVED_OUT", "MOVED_IN", "SALE_VOID", "ENTRY", "CATEGORY", "OTHER_BRANCH", "OTHER_CATEGORY", "UNKNOWN", "MOVED" }
            .Select(v => $"COUNT_WHY_{v}").ToArray() },
        // StockImportRepository.PiecesAsync: a piece that is in another branch now.
        { "stock import pieces", ["IMPORT_STATUS_OTHER_BRANCH"] },
        { "top bar rate chips", RateService.TopBarPurityCodes.Select(v => $"RATE_CHIP_{v}").ToArray() },
        // Day close (D21). The entry kinds the server stores (cash entries, closing screen, day page).
        { "cash entry kinds", CashKinds.All.Select(v => $"CASH_KIND_{v}").ToArray() },
        // Lists of the browser itself (cash.defs.ts ENTRY_CHOICES and NOTES): the screen builds the code from them.
        { "cash entry choices", new[] { "OPENING", "ADDED", "EXPENSE", "OTHER_IN", "OTHER_OUT", "BANK", "OWNER" }.Select(v => $"CASH_CHOICE_{v}").ToArray() },
        { "cash count notes", new[] { 500, 200, 100, 50, 20, 10 }.Select(v => $"CASH_NOTES_{v}").ToArray() },
        // Marks on an entry, from its correctsId / correctedById / closingId / afterFirstCount / afterClosing.
        { "cash entry marks", ["CASH_MARK_CORRECTS", "CASH_MARK_CORRECTED", "CASH_MARK_AT_CLOSING", "CASH_MARK_AFTER_FIRST_COUNT", "CASH_MARK_AFTER_CLOSING"] },
        // Day summary (D23): SummaryLines' codes with the values they are built from, and the page's own prefixes.
        { "summary lines", ["SUMMARY_NOT_CLOSED", "SUMMARY_COUNTED_NOT_CLOSED", "SUMMARY_CLOSED_SHORT", "SUMMARY_CLOSED_OVER", "SUMMARY_CLOSED_EVEN",
            "SUMMARY_NOTHING_TO_CLOSE", "SUMMARY_VOID", "SUMMARY_DISCOUNT", "SUMMARY_COUNT_MISSING", "SUMMARY_COUNT_CANCELLED", "SUMMARY_COUNT_COMPLETE",
            "SUMMARY_NO_SALES", "SUMMARY_SALES", "SUMMARY_RECEIVED", "SUMMARY_REFUNDED", "SUMMARY_OLD_GOLD", "SUMMARY_ESTIMATES",
            "SUMMARY_PART_COUNTED", "SUMMARY_PART_LATE_CASH", "SUMMARY_PART_SINCE"] },
        { "summary lines of customers' accounts", ["SUMMARY_ON_UDHAAR", "SUMMARY_UDHAAR_RECEIVED", "SUMMARY_RECEIPT_CORRECTED", "SUMMARY_PAID_BACK",
            "SUMMARY_OPENINGS", "SUMMARY_OPENING_CORRECTED"] },
        { "customer account rows", Ledger.EntryKinds.All.Select(v => $"UDHAAR_KIND_{v}").ToArray() },
        { "summary parts", PaymentModes.All.Concat(["GOLD", "SILVER", "PLATINUM"]).Select(v => $"SUMMARY_PART_{v}").ToArray() },
        { "summary, the message before", new[] { "GIVEN_UP", "UNKNOWN", "WAITING", "MISSED" }.Select(v => $"SUMMARY_PREV_{v}").ToArray() },
        { "summary message status", Constants(typeof(MessageStatus)).Select(v => $"SUMMARY_MESSAGE_{v}").ToArray() },
        { "summary sections and reasons", ["SUMMARY_SECTION_ATTENTION", "SUMMARY_SECTION_LATE", "SUMMARY_SECTION_DAY",
            "SUMMARY_WRITTEN_CLOSED", "SUMMARY_WRITTEN_TIME", "SUMMARY_WRITTEN_LATER"] },
        // InvoiceListSums.CashHidden: the bills strip says why the cash and net payable are missing.
        { "bills strip, cash hidden", ["BILLS_CASH_HIDDEN", "BILLS_NET_HIDDEN"] },
    };

    [Theory]
    [MemberData(nameof(Sent))]
    public async Task Every_code_the_browser_must_put_in_words_has_a_browser_text(string where, string[] codes)
    {
        using var scope = db.App.Services.CreateScope();
        var bundle = await scope.ServiceProvider.GetRequiredService<MessageService>().GetClientBundleAsync("en");
        var missing = codes.Where(c => !bundle.Messages.ContainsKey(c)).ToList();
        Assert.True(missing.Count == 0, $"{where}: no browser text (scope CLIENT or BOTH) for {string.Join(", ", missing)}");
    }
}
