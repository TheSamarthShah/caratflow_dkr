using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Tests.Billing;

/// <summary>
/// The golden bills (docs/golden-invoices.xlsx, for the CA's review) as JSON fixtures. A mismatch lists every wrong
/// field. When the CA corrects a bill, change its fixture and <see cref="BillRules"/>.
/// </summary>
public sealed class GoldenBillTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Billing", "GoldenBills");

    public static TheoryData<string> Files()
    {
        var files = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(Folder, "*.json").Order()) files.Add(Path.GetFileName(path));
        return files;
    }

    [Fact]
    public void Every_golden_bill_is_there() => Assert.Equal(6, Files().Count);

    [Theory]
    [MemberData(nameof(Files))]
    public void Golden_bill_is_calculated_to_the_paisa(string file)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!;
        var bill = BillCalculator.Calculate(fixture["input"].Deserialize<BillInput>(Json)!, BillRules.V1Assumed);

        var mismatches = new List<string>();
        Compare("", fixture["expected"]!, JsonSerializer.SerializeToNode(bill, Json), mismatches);
        Assert.True(mismatches.Count == 0, $"{fixture["name"]}\n{string.Join("\n", mismatches)}");
        BillChecks.AssertSatisfies112(bill);
    }

    /// <summary>The comparison itself: a test that can't fail proves nothing.</summary>
    [Fact]
    public void A_mismatch_names_the_field_and_both_values()
    {
        var mismatches = new List<string>();
        Compare("", JsonNode.Parse("""{"lines":[{"cgstAmount":1.50,"igstAmount":0}]}""")!,
            JsonNode.Parse("""{"lines":[{"cgstAmount":1.51,"igstAmount":0.00}]}"""), mismatches);
        Assert.Equal(["lines[0].cgstAmount: expected 1.50, actual 1.51"], mismatches);
    }

    /// <summary>Every value in <paramref name="expected"/> must be in <paramref name="actual"/>. Numbers compare as decimals: 0 = 0.00.</summary>
    internal static void Compare(string path, JsonNode expected, JsonNode? actual, List<string> mismatches)
    {
        switch (expected)
        {
            case JsonObject o:
                foreach (var (name, value) in o)
                    Compare(path.Length == 0 ? name : $"{path}.{name}", value!, (actual as JsonObject)?[name], mismatches);
                break;
            case JsonArray a:
                var rows = actual as JsonArray;
                if (rows?.Count != a.Count) { Add($"{a.Count} rows", $"{rows?.Count ?? 0} rows"); break; }
                for (var i = 0; i < a.Count; i++) Compare($"{path}[{i}]", a[i]!, rows[i], mismatches);
                break;
            default:
                var same = expected.GetValueKind() == JsonValueKind.Number && actual?.GetValueKind() == JsonValueKind.Number
                    ? Number(expected) == Number(actual)
                    : JsonNode.DeepEquals(expected, actual);
                if (!same) Add(expected.ToJsonString(), actual?.ToJsonString() ?? "(missing)");
                break;
        }

        void Add(string want, string got) => mismatches.Add($"{path}: expected {want}, actual {got}");
        static decimal Number(JsonNode n) => decimal.Parse(n.ToJsonString(), CultureInfo.InvariantCulture);
    }
}
