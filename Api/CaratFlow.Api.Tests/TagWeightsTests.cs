using CaratFlow.Api.Inventory.Tags;

namespace CaratFlow.Api.Tests;

/// <summary>The weight math alone (no database): where it rounds, and that it rounds half away from zero.</summary>
public sealed class TagWeightsTests
{
    [Theory]
    [InlineData("0.013", "0.003")] // 0.0026 → up
    [InlineData("0.012", "0.002")] // 0.0024 → down
    [InlineData("0.125", "0.025")] // exact
    [InlineData("1.000", "0.200")]
    [InlineData("0.001", "0.000")] // 0.0002: a 1/1000 ct stone weighs nothing at 3 decimals
    public void Carats_become_grams_rounded_per_line(string carats, string grams) =>
        Assert.Equal(decimal.Parse(grams), TagWeights.LineGrams(decimal.Parse(carats), "CT"));

    [Fact]
    public void Grams_pass_through_unchanged() => Assert.Equal(1.234m, TagWeights.LineGrams(1.234m, "G"));

    [Fact]
    public void Stone_weight_sums_the_rounded_lines_not_the_carats()
    {
        // Three lines of 0.012 ct: per line 0.002 g → 0.006 g. Converting the 0.036 ct total would give 0.007 g.
        var lines = Enumerable.Repeat(TagWeights.LineGrams(0.012m, "CT"), 3);
        Assert.Equal(0.006m, TagWeights.StoneWeight(lines));
    }

    [Theory]
    [InlineData("0.125", "91.6", "0.115")]  // 0.1145: an exact tie, away from zero (banker's rounding would give 0.114)
    [InlineData("10.000", "91.6", "9.160")]
    [InlineData("1.234", "91.6", "1.130")]  // 1.130344
    [InlineData("0.001", "50", "0.001")]    // 0.0005: tie → up
    [InlineData("7.777", "75", "5.833")]    // 5.83275
    public void Fine_weight_is_rounded_once_half_away_from_zero(string net, string touch, string fine) =>
        Assert.Equal(decimal.Parse(fine), TagWeights.Fine(decimal.Parse(net), decimal.Parse(touch)));

    [Theory]
    [InlineData("0.135", "45000", "6075.00")]
    [InlineData("0.333", "1234.5678", "411.11")]   // 411.1110774
    [InlineData("0.005", "1", "0.01")]             // 0.005 → tie → up
    public void Stone_amount_is_money_rounded_per_line(string weight, string rate, string amount) =>
        Assert.Equal(decimal.Parse(amount), TagWeights.LineAmount(decimal.Parse(weight), decimal.Parse(rate)));

    [Fact]
    public void No_rate_means_the_amount_is_typed_in() => Assert.Null(TagWeights.LineAmount(1m, null));
}
