using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;

namespace WashGo.HttpApi.Host;

/// <summary>
/// Trusts X-Forwarded-For/Proto set by the hosting platform's reverse proxy, so rate limits, audit logs, terms
/// consent and the payment gateway see the client's IP instead of the proxy's.
/// </summary>
internal static class ProxyHeaders
{
    /// <summary>On by default on Render (which sets RENDER=true); override with ForwardedHeaders:Enabled.</summary>
    public static bool Enabled(IConfiguration configuration) =>
        configuration.GetValue<bool?>("ForwardedHeaders:Enabled")
        ?? string.Equals(Environment.GetEnvironmentVariable("RENDER"), "true", StringComparison.OrdinalIgnoreCase);

    public static void Configure(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        // Only the hops the platform appends are trusted; earlier X-Forwarded-For entries come from the client.
        options.ForwardLimit = Math.Clamp(configuration.GetValue("ForwardedHeaders:ForwardLimit", 1), 1, 5);
        // The platform proxy has no fixed address and the app is reachable only through it.
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    }
}
