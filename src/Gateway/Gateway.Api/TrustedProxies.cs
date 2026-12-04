using Microsoft.AspNetCore.HttpOverrides;

namespace Gateway.Api;

/// <summary>
/// The gateway sits behind proxies (the web pod's nginx, a cloud load balancer). It takes the client address from
/// X-Forwarded-For only when the connecting peer is in "Gateway:TrustedProxies" (CIDRs), so per-address rate
/// limits apply to the real client and a caller can't spoof one. Nothing is trusted by default.
/// </summary>
internal static class TrustedProxies
{
    public const string Section = "Gateway:TrustedProxies";

    public static IServiceCollection AddTrustedProxies(this IServiceCollection services, IConfiguration configuration)
    {
        var networks = configuration.GetSection(Section).Get<string[]>() ?? [];
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownProxies.Clear(); // the default trusts loopback; be explicit instead
            options.KnownNetworks.Clear();
            foreach (var network in networks)
            {
                options.KnownNetworks.Add(Microsoft.AspNetCore.HttpOverrides.IPNetwork.Parse(network));
            }
        });
        return services;
    }
}
