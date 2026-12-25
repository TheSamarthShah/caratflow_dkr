using System.Threading.RateLimiting;
using CaratFlow.Api.Core.Auth;
using Microsoft.AspNetCore.RateLimiting;

namespace CaratFlow.Api.Common.Services;

/// <summary>
/// Per-address limit for POST api/common/client-log: <see cref="ClientLogText.PerAddressPerMinute"/> reports a minute,
/// then 429 until the minute is over. The browser sends the same error only once (ClientLogService), so a shop never
/// comes near it; it only stops one address from filling the disk. Kept in this API instance's memory (a restart
/// starts again): enough for a disk guard, unlike the sign-in counters, which are shared in the control DB.
/// </summary>
public static class ClientLogPolicy
{
    public const string Name = "client-log";

    // AddRateLimiter / RateLimitPartition (System.Threading.RateLimiting, built into ASP.NET Core since .NET 7): one
    // fixed-window counter per partition key. The key is the address AFTER the forwarded-headers middleware (only the
    // trusted proxy may name it), IPv6 by its /64 as for the sign-in counters.
    public static IServiceCollection AddClientLogLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Name, context => RateLimitPartition.GetFixedWindowLimiter(
                LoginThrottle.IpKey(context.Connection.RemoteIpAddress),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = ClientLogText.PerAddressPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });
}
