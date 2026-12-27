using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Meitou.Services;

/// <summary>
/// The tunnel overwrites CF-Connecting-IP. Only a configured, dedicated tunnel peer may supply it, before rate limiting and routing.
/// </summary>
static class ClientAddress
{
    /// <summary>
    /// Trust one hop from the named peer. With no tunnel configured all headers are ignored.
    /// </summary>
    public static void Configure(WebApplication app)
    {
        if (app.Configuration["REPORTS_TUNNEL_PROXY"] is not { Length: > 0 } peer) return;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor,
            ForwardedForHeaderName = "CF-Connecting-IP",
            ForwardLimit = 1,
        };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(IPAddress.Parse(peer));
        app.UseForwardedHeaders(options);
    }

    /// <summary>
    /// One canonical address for rate limits, reports and server ownership, including on dual-stack sockets.
    /// </summary>
    public static string Of(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null) return "unknown";

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
