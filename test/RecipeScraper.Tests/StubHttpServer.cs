using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RecipeScraper.Tests;

/// <summary>A minimal loopback HTTP server: answers each connection with whatever the handler returns
/// for the request path.</summary>
internal sealed class StubHttpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Func<string, string> _respond;
    private int _requestCount;

    public StubHttpServer(Func<string, string> respond)
    {
        _respond = respond;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int RequestCount => Volatile.Read(ref _requestCount);

    public static string Ok(string body) =>
        $"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    public static string Redirect(string location) =>
        $"HTTP/1.1 302 Found\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync() ?? "";
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }

                Interlocked.Increment(ref _requestCount);
                var path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "/";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(_respond(path)));
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
        {
            // The listener was disposed, or a client hung up.
        }
    }

    public void Dispose() => _listener.Stop();
}
