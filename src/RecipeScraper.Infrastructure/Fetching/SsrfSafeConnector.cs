using System.Net;
using System.Net.Sockets;
using RecipeScraper.Core.Security;

namespace RecipeScraper.Infrastructure.Fetching;

/// <summary>Thrown when a URL, or a redirect from it, leads to an address that must not be reached.</summary>
public sealed class BlockedAddressException() : IOException("The target resolves to a blocked address");

/// <summary>Opens the connections for recipe fetches, as a <see cref="SocketsHttpHandler.ConnectCallback"/>.
/// The host is resolved here and the socket connects to exactly the addresses that were checked, so a
/// name can't answer differently between the check and the connection (DNS rebinding), and every redirect
/// hop that needs a connection passes through the same check.</summary>
public sealed class SsrfSafeConnector(
    Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IPAddress, bool> isBlocked)
{
    public static SocketsHttpHandler CreateHandler() =>
        new SsrfSafeConnector(Dns.GetHostAddressesAsync, SsrfGuard.IsBlockedAddress).CreateGuardedHandler();

    public SocketsHttpHandler CreateGuardedHandler() => new()
    {
        ConnectCallback = ConnectAsync,
        // Through a proxy, the callback would only ever see the proxy's address.
        UseProxy = false,
    };

    private async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await resolve(host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(isBlocked)) throw new BlockedAddressException();

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
