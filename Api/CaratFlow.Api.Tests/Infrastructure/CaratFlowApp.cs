using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CaratFlow.Api.Tests.Infrastructure;

/// <summary>
/// The real API in memory (TestServer), pointed at the test container.
/// Environment "Testing": appsettings.Development.json and the DEV client seeder stay out.
/// </summary>
/// <param name="singleClientCode">Set: the app runs in single-client mode (D13) for that client.</param>
public sealed class CaratFlowApp(string controlConnectionString, string clientTemplate, string? singleClientCode = null)
    : WebApplicationFactory<Program>
{
    public const string SigningKey = "test-signing-key-0123456789-abcdefghijklmnop";

    /// <summary>Fresh random PAN keys per test run: nothing secret is ever committed, not even for tests.</summary>
    public static readonly string PanKey1 = NewKey();
    public static readonly string PanHmacKey = NewKey();

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting values are visible to Program.cs before Build(), unlike ConfigureAppConfiguration.
        builder.UseSetting("ConnectionStrings:Control", controlConnectionString);
        builder.UseSetting("ConnectionStrings:ClientTemplate", clientTemplate);
        builder.UseSetting("Jwt:SigningKey", SigningKey);
        builder.UseSetting("Pan:ActiveKeyId", "1");
        builder.UseSetting("Pan:Keys:1", PanKey1);
        builder.UseSetting("Pan:HmacKey", PanHmacKey);
        if (singleClientCode is not null) builder.UseSetting("Client:Code", singleClientCode);
    }
}
