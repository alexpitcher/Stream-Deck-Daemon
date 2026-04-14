using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using StreamDeckHost.Sessions;

namespace StreamDeckHost.Server;

/// <summary>
/// HTTP/WebSocket listener.
/// Accepts all incoming connections and hands each WebSocket to <see cref="SessionManager"/>.
/// Session-level access control (one-at-a-time, supersede, tombstone) is handled there.
/// </summary>
internal sealed class HostServer
{
    private readonly Config         _config;
    private readonly SessionManager _sessions;

    public HostServer(Config config, SessionManager sessions)
    {
        _config   = config;
        _sessions = sessions;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://+:{_config.Port}/");

        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            Console.Error.WriteLine($"ERROR: Cannot bind to all interfaces on port {_config.Port}.");
            Console.Error.WriteLine($"  ({ex.Message})");
            Console.Error.WriteLine();
            Console.Error.WriteLine("Fix option 1 — run as Administrator.");
            Console.Error.WriteLine($"Fix option 2 — register a URL reservation once (no admin needed after):");
            Console.Error.WriteLine($"  netsh http add urlacl url=http://+:{_config.Port}/ user=Everyone");
            throw;
        }

        Console.WriteLine($"Listening on port {_config.Port} (all interfaces)");
        foreach (var ip in GetLanIPs())
            Console.WriteLine($"  ws://{ip}:{_config.Port}");
        Console.WriteLine($"  ws://localhost:{_config.Port}");
        Console.WriteLine();
        Console.WriteLine("Waiting for clients...");

        ct.Register(() => listener.Stop());

        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }

            _ = HandleContextAsync(ctx, ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        if (!ctx.Request.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            ctx.Response.Close();
            return;
        }

        HttpListenerWebSocketContext wsCtx;
        try
        {
            // Set KeepAliveInterval so the OS sends WebSocket-level Ping frames and
            // closes the connection if no Pong is received within the timeout window.
            // The receive loop in ClientSession will surface this as a WebSocketException.
            wsCtx = await ctx.AcceptWebSocketAsync(
                subProtocol:       null,
                keepAliveInterval: TimeSpan.FromSeconds(_config.PingIntervalSeconds));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"WebSocket upgrade failed: {ex.Message}");
            ctx.Response.Close();
            return;
        }

        Console.WriteLine($"Client connected from {ctx.Request.RemoteEndPoint}");

        try
        {
            await _sessions.AcceptAsync(wsCtx.WebSocket, ct);
        }
        finally
        {
            wsCtx.WebSocket.Dispose();
        }
    }

    private static IEnumerable<string> GetLanIPs() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString());
}
