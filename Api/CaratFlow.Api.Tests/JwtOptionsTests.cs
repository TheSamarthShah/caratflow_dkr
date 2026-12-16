using CaratFlow.Api.Core.Auth;

namespace CaratFlow.Api.Tests;

/// <summary>Startup refuses a missing, placeholder or short signing key, and the message names the setting.</summary>
public sealed class JwtOptionsTests
{
    [Theory]
    [InlineData("", "missing")]
    [InlineData("   ", "missing")]
    [InlineData("replace_with_base64_48_bytes", "placeholder")]
    [InlineData("too-short-key", "at least 32 bytes")]
    public void Unusable_key_stops_startup_with_a_clear_message(string key, string expected)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new JwtOptions { SigningKey = key }.EnsureValid());
        Assert.Contains(expected, ex.Message);
        Assert.Contains("JWT_SIGNING_KEY", ex.Message);
        if (key.Trim().Length > 0) Assert.DoesNotContain(key, ex.Message); // never echo the value
    }

    [Fact]
    public void A_32_byte_key_is_accepted() =>
        new JwtOptions { SigningKey = new string('k', 32) }.EnsureValid();
}
