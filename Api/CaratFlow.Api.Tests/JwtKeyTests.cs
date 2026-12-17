using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>The API refuses to start without a usable JWT signing key, and says which setting to fix.</summary>
public sealed class JwtKeyTests
{
    [Theory]
    [InlineData("", "missing")]
    [InlineData("   ", "missing")]
    [InlineData("replace_with_base64_32_bytes_replace_with_base64", "placeholder")]
    [InlineData("short-key", "too short")]
    public void A_bad_key_is_refused_with_a_clear_message(string key, string reason)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => JwtKeyCheck.Ensure(new JwtOptions { SigningKey = key }, isDevelopment: false));
        Assert.Contains(reason, ex.Message);
        Assert.Contains("JWT_SIGNING_KEY", ex.Message);
        if (key.Trim().Length > 0) Assert.DoesNotContain(key, ex.Message); // never echo the value
    }

    [Fact]
    public void The_development_key_works_only_in_development()
    {
        var dev = new JwtOptions { SigningKey = "dev-only-signing-key-change-me-0123456789abcdef" };
        JwtKeyCheck.Ensure(dev, isDevelopment: true);
        Assert.Throws<InvalidOperationException>(() => JwtKeyCheck.Ensure(dev, isDevelopment: false));
    }

    [Fact]
    public void A_generated_key_passes() =>
        JwtKeyCheck.Ensure(new JwtOptions { SigningKey = CaratFlowApp.NewKey() }, isDevelopment: false);

    [Fact]
    public void Startup_fails_when_the_key_is_missing()
    {
        // Fails before any database is touched, so no container is needed.
        using var app = new NoKeyApp();
        var ex = Assert.ThrowsAny<Exception>(() => app.Server);
        Assert.Contains("JWT signing key is missing", Flatten(ex));
    }

    private static string Flatten(Exception ex) => ex.InnerException is null ? ex.Message : ex.Message + " | " + Flatten(ex.InnerException);

    private sealed class NoKeyApp : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Control", "Host=127.0.0.1;Port=1;Database=none");
            builder.UseSetting("ConnectionStrings:ClientTemplate", "Host=127.0.0.1;Port=1");
            builder.UseSetting("Jwt:SigningKey", "");
        }
    }
}
