using CaratFlow.Api.Common.Utils;

namespace CaratFlow.Api.Tests;

public sealed class MessageUtilTests
{
    private static string Format(string template, object? value) =>
        MessageUtil.Format(template, new Dictionary<string, object?> { ["x"] = value });

    public static TheoryData<object, string> Amounts => new()
    {
        { 200000, "₹2,00,000.00" },
        { 100000.00m, "₹1,00,000.00" },
        { 999999999.99m, "₹99,99,99,999.99" },
        { 0m, "₹0.00" },
        { -500m, "₹-500.00" },
        { 7250.1234m, "₹7,250.1234" }, // a third decimal is never hidden
        { "12,463.00", "₹12,463.00" }, // already text: as it is
    };

    [Theory, MemberData(nameof(Amounts))]
    public void A_number_after_the_rupee_sign_is_written_as_on_the_screens(object value, string expected) =>
        Assert.Equal(expected, Format("₹{{x}}", value));

    [Fact]
    public void Other_numbers_and_missing_values_stay_as_they_were()
    {
        Assert.Equal("Copy 12345", Format("Copy {{x}}", 12345));
        Assert.Equal("₹{{y}}", Format("₹{{y}}", 1));
        Assert.Equal("₹{{x}}", Format("₹{{x}}", null));
    }
}
