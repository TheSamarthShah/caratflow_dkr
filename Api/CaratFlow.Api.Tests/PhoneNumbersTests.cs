using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Tests;

/// <summary>Comparing phones (the daily cash limit is added up by phone), and the financial year of a date.</summary>
public sealed class PhoneNumbersTests
{
    /// <summary>Each form must find a bill stored in any other form, or the cash limit can be walked around.</summary>
    [Theory]
    [InlineData("9876543210")]
    [InlineData("09876543210")]
    [InlineData("919876543210")]
    [InlineData("+919876543210")]
    [InlineData("00919876543210")]
    [InlineData("+91 98765-43210")]
    public void Every_way_to_type_an_indian_number_is_the_same_phone(string typed)
    {
        Assert.Equal("9876543210", PhoneNumbers.Canonical(typed));
        Assert.Contains(PhoneNumbers.Clean(typed), PhoneNumbers.Spellings("9876543210"));
        Assert.Equal(PhoneNumbers.Spellings("9876543210"), PhoneNumbers.Spellings(typed));
    }

    [Theory]
    [InlineData("9198765432", "9198765432")]      // 10 digits that start with 91: no country code
    [InlineData("+447911123456", "447911123456")] // another country keeps its code
    [InlineData("000000", "000000")]
    public void Other_numbers_keep_their_digits(string typed, string canonical)
    {
        Assert.Equal(canonical, PhoneNumbers.Canonical(typed));
        Assert.Contains(typed, PhoneNumbers.Spellings(typed));
    }

    [Theory]
    [InlineData(2027, 3, 31, 2026)]
    [InlineData(2027, 4, 1, 2027)]
    [InlineData(2027, 1, 1, 2026)]
    public void The_financial_year_starts_on_1_april(int year, int month, int day, int expected) =>
        Assert.Equal(expected, new DateOnly(year, month, day).FiscalYear());
}
