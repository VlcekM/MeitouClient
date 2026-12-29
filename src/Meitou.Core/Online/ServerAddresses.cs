using System.Net;
using System.Net.Sockets;

namespace Meitou.Online;

/// <summary>
/// Limits shared by the public listing service and its readers. Direct connections and LAN discovery can still use private addresses.
/// </summary>
static class ServerAddresses
{
    /// <summary>
    /// The most entries published or read.
    /// </summary>
    public const int MaxServers = 2000;

    /// <summary>
    /// The most servers listed under one address, and the most ports a browser asks one gateway on.
    /// </summary>
    public const int MaxPerAddress = 8;

    /// <summary>
    /// Special-use IPv4 blocks (IANA IPv4 Special-Purpose Address Registry), multicast and reserved space.
    /// Exclude whole protocol-assignment blocks, including their anycast exceptions, from game server probes.
    /// </summary>
    static readonly IPNetwork[] Excluded =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.31.196.0/24"), IPNetwork.Parse("192.52.193.0/24"), IPNetwork.Parse("192.88.99.0/24"), IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("192.175.48.0/24"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"), IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/4"), IPNetwork.Parse("240.0.0.0/4"),
    ];

    /// <summary>
    /// A fully qualified ASCII DNS name with no port, URL syntax, IP literals or single-label search names.
    /// </summary>
    public static string? DnsName(string? name)
    {
        if (name is null || name.Length is 0 or > 254) return null;
        if (name.EndsWith('.')) name = name[..^1];
        if (name.Length > 253 || !name.Contains('.') || IPAddress.TryParse(name, out _)) return null;

        foreach (string label in name.Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-') return null;
            if (label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return null;
        }

        string suffix = name[(name.LastIndexOf('.') + 1)..].ToLowerInvariant();
        if (suffix is "local" or "localhost" or "internal" || !suffix.Any(char.IsAsciiLetter)) return null;

        return name.ToLowerInvariant();
    }

    /// <summary>
    /// The IPv4 addresses <paramref name="name"/> (a <see cref="DnsName"/>) resolves to from here; empty when it resolves to none in
    /// <paramref name="timeout"/>. The final dot keeps local search suffixes from changing the name.
    /// </summary>
    public static async Task<IPAddress[]> ResolveAsync(string name, TimeSpan timeout, CancellationToken cancel)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        waiting.CancelAfter(timeout);
        try
        {
            return await Dns.GetHostAddressesAsync(name + ".", AddressFamily.InterNetwork, waiting.Token).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return [];
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return [];
        }
    }

    /// <summary>
    /// Whether a public listing may send a UDP query to this address.
    /// </summary>
    public static bool Public(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && !Excluded.Any(network => network.Contains(address));
}
