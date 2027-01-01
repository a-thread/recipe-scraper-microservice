using System.Net;
using System.Net.Sockets;

namespace RecipeScraper.Core.Security;

/// <summary>Keeps user-supplied URLs away from internal targets. <see cref="IsBlockedTarget"/> rejects
/// what can be told from the URL alone; <see cref="IsBlockedAddress"/> is what must be applied to every
/// address actually connected to, since any name can resolve to (or redirect to) an internal one.</summary>
public static class SsrfGuard
{
    private static readonly HashSet<string> BlockedHostnames = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost", "metadata.google.internal",
    };

    private static readonly string[] BlockedSuffixes = [".localhost", ".local", ".internal"];

    // Private, loopback, link-local and other ranges that are not public unicast.
    private static readonly IPNetwork[] BlockedIPv4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"), // carrier-grade NAT, also used for cloud metadata
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("224.0.0.0/4"), // multicast
        IPNetwork.Parse("240.0.0.0/4"), // reserved, including broadcast
    ];

    // IPv6 is allow-listed to global unicast, which leaves out loopback, link-local, unique-local,
    // multicast and NAT64. These are the ranges inside it that still must not be reached.
    private static readonly IPNetwork GlobalUnicastIPv6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork[] BlockedIPv6 =
    [
        IPNetwork.Parse("2001::/32"), // Teredo, tunnels to an embedded IPv4 address
        IPNetwork.Parse("2001:db8::/32"), // documentation
        IPNetwork.Parse("2002::/16"), // 6to4, tunnels to an embedded IPv4 address
    ];

    public static bool IsBlockedTarget(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) return true;

        // DnsSafeHost drops the brackets around an IPv6 literal.
        var hostname = url.DnsSafeHost.TrimEnd('.');
        if (BlockedHostnames.Contains(hostname)) return true;
        if (BlockedSuffixes.Any(suffix => hostname.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) return true;

        return IPAddress.TryParse(hostname, out var ip) && IsBlockedAddress(ip);
    }

    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return BlockedIPv4.Any(network => network.Contains(address));
        }

        return !GlobalUnicastIPv6.Contains(address) || BlockedIPv6.Any(network => network.Contains(address));
    }
}
