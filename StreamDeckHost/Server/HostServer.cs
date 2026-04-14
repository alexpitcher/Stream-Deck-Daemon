using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using StreamDeckHost.Deck;
using StreamDeckHost.Protocol;

namespace StreamDeckHost.Server;

/// <summary>
/// HTTP/WebSocket listener. Accepts one client at a time.
/// A second connection while one is active receives an Error message and is closed.
/// </summary>
internal sealed class HostServer
{
    private readonly Config      _config;
    private readonly DeckManager _deck;

    private volatile bool _sessionActive = false;

    public HostServer(Config config, DeckManager deck)
    {
        _config = config;
        _deck   = deck;
    }

    /// <summary>
    /// Run the accept loop until <paramref name="ct"/> is cancelled.
    /// </summary>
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
        Console.WriteLine("Waiting for a client...");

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
        try { wsCtx = await ctx.AcceptWebSocketAsync(subProtocol: null); }
        catch (Exception ex)
        {
            Console.WriteLine($"WebSocket upgrade failed: {ex.Message}");
            ctx.Response.Close();
            return;
        }

        var ws = wsCtx.WebSocket;

        if (_sessionActive)
        {
            // Reject — one client at a time in Phase 1.
            var error = Encoding.UTF8.GetBytes(Msg.Error("busy", "A client is already connected"));
            await ws.SendAsync(error, WebSocketMessageType.Text, true, CancellationToken.None);
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "busy", CancellationToken.None);
            Console.WriteLine("Rejected extra connection (already have one client).");
            return;
        }

        _sessionActive = true;
        Console.WriteLine($"Client connected from {ctx.Request.RemoteEndPoint}");

        try
        {
            var session = new ClientSession(ws, _config, _deck);
            await session.RunAsync(ct);
        }
        finally
        {
            _sessionActive = false;
            ws.Dispose();
            Console.WriteLine("Client disconnected. Ready for next connection.");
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
