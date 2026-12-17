using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace CaratFlow.Api.Common.Security;

/// <summary>Which proxies may tell us the client's real IP (see Program.cs, step 9).</summary>
public static class ForwardedHeadersSetup
{
    /// <param name="trustedProxies">Comma-separated IPs or CIDRs, e.g. <c>172.30.0.10</c>. Empty: ASP.NET Core's
    /// default, loopback only (a proxy on the same machine). A malformed entry stops startup.</param>
    public static ForwardedHeadersOptions Build(string? trustedProxies)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };
        if (string.IsNullOrWhiteSpace(trustedProxies)) return options;

        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var entry in trustedProxies.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (entry.Contains('/')) options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(entry));
                else options.KnownProxies.Add(IPAddress.Parse(entry));
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException($"ReverseProxy:TrustedProxies: '{entry}' is not an IP address or CIDR.", ex);
            }
        }
        return options;
    }
}
