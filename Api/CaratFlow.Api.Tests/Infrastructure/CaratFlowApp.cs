using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using CaratFlow.Api.Core.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CaratFlow.Api.Tests.Infrastructure;

/// <summary>
/// The real API in memory (TestServer), pointed at the test container.
/// Environment "Testing": appsettings.Development.json and the DEV client seeder stay out.
/// </summary>
/// <param name="singleClientCode">Set: the app runs in single-client mode (D13) for that client.</param>
/// <param name="time">Set (a FakeTimeProvider): the app's clock, so tests can jump past a block or a grace window.</param>
public sealed class CaratFlowApp(
    string controlConnectionString, string clientTemplate, string? singleClientCode = null, TimeProvider? time = null)
    : WebApplicationFactory<Program>
{
    public const string SigningKey = "test-signing-key-0123456789-abcdefghijklmnop";

    /// <summary>The one address the test app trusts to send X-Forwarded-For (as NGINX in docker compose).</summary>
    public const string TrustedProxy = "10.0.0.2";

    /// <summary>Test-only header: the TCP peer address TestServer should pretend the request came from.</summary>
    public const string RemoteIpHeader = "X-Test-Remote-IP";

    /// <summary>Fresh random PAN keys per test run: nothing secret is ever committed, not even for tests.</summary>
    public static readonly string PanKey1 = NewKey();
    public static readonly string PanHmacKey = NewKey();

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>Slow-downs the login throttle asked for (never actually waited).</summary>
    public RecordingLoginDelay Delays { get; } = new();

    /// <summary>Every password comparison the app made: real ones and the stand-in for unknown or blocked attempts.</summary>
    public CountingPasswordCheck PasswordChecks { get; } = new();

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
        builder.UseSetting("ReverseProxy:TrustedProxies", TrustedProxy);
        builder.UseSetting("Summary:Worker", "false"); // D23: tests run the summary job themselves
        if (singleClientCode is not null) builder.UseSetting("Client:Code", singleClientCode);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILoginDelay>();
            services.AddSingleton<ILoginDelay>(Delays);
            services.RemoveAll<IPasswordHashCheck>();
            services.AddSingleton<IPasswordHashCheck>(PasswordChecks);
            if (time is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(time);
            }
            services.AddTransient<IStartupFilter, TestRemoteIpStartupFilter>();
        });
    }

    /// <summary>An HTTPS client that does NOT keep cookies: refresh tests send the cookie they choose.</summary>
    public HttpClient CreateHttpsClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
}

/// <summary>Never waits; remembers what it was asked to wait.</summary>
/// <summary>Counts password comparisons. "Real" = against a stored hash, i.e. a password really tried.</summary>
public sealed class CountingPasswordCheck : IPasswordHashCheck
{
    private readonly PasswordHashCheck _inner = new();
    private int _real, _all;

    public int Real => Volatile.Read(ref _real);
    public int All => Volatile.Read(ref _all);

    public Microsoft.AspNetCore.Identity.PasswordVerificationResult Verify(string storedHash, string password)
    {
        Interlocked.Increment(ref _all);
        if (!PasswordHashCheck.IsDummy(storedHash)) Interlocked.Increment(ref _real);
        return _inner.Verify(storedHash, password);
    }
}

public sealed class RecordingLoginDelay : ILoginDelay
{
    public ConcurrentQueue<TimeSpan> Requested { get; } = new();

    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero) Requested.Enqueue(delay);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Sets the connection's remote address from <see cref="CaratFlowApp.RemoteIpHeader"/>, BEFORE the app's own
/// pipeline (an IStartupFilter wraps Program.cs's middleware), so the forwarded-headers middleware sees it as
/// the TCP peer, exactly like a real proxy or a direct client.
/// </summary>
internal sealed class TestRemoteIpStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (HttpContext context, RequestDelegate nextMiddleware) =>
        {
            if (IPAddress.TryParse(context.Request.Headers[CaratFlowApp.RemoteIpHeader], out var ip))
                context.Connection.RemoteIpAddress = ip;
            await nextMiddleware(context);
        });
        next(app);
    };
}
