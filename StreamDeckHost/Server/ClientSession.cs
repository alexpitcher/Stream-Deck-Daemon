using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using StreamDeckHost.Protocol;

namespace StreamDeckHost.Server;

/// <summary>
/// Manages one WebSocket connection through its full lifecycle.
///
/// State machine:
///   Authenticating — waiting for the first Identify message
///   Active         — normal operation: accepting post-auth messages
///   Closed         — connection ended
///
/// Callbacks (set before calling RunAsync):
///   <see cref="OnAuthenticated"/>   — fired once Identify succeeds; return false to reject
///   <see cref="OnMessageReceived"/> — fired for every message after auth (receives full ParsedMessage)
///   <see cref="OnDisconnected"/>    — fired exactly once when session ends
///
/// WS-level ping/pong is handled by the OS via KeepAliveInterval set on AcceptWebSocketAsync.
/// </summary>
internal sealed class ClientSession
{
    public enum SessionPhase { Authenticating, Active, Closed }

    private readonly WebSocket       _ws;
    private readonly Config          _config;
    private readonly Channel<string> _sendQueue = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true });

    private SessionPhase _phase    = SessionPhase.Authenticating;
    private string       _clientId = "(unknown)";
    private bool         _cleanClose;

    // ── Public surface ────────────────────────────────────────────────────────

    /// <summary>The authenticated client_id. Valid only after <see cref="OnAuthenticated"/> fires.</summary>
    public string ClientId => _clientId;

    public SessionPhase Phase => _phase;

    /// <summary>
    /// Fired when Identify is validated. Return true to accept; false to reject (session closes).
    /// </summary>
    public Func<string, Task<bool>>? OnAuthenticated;

    /// <summary>
    /// Fired for each message received after authentication.
    /// Passes the full parsed envelope so the owner can use req_id for error correlation.
    /// </summary>
    public Func<string, ParsedMessage, Task>? OnMessageReceived;

    /// <summary>Fired exactly once when the session ends. bool = wasClean.</summary>
    public event Action<bool>? OnDisconnected;

    public ClientSession(WebSocket ws, Config config)
    {
        _ws     = ws;
        _config = config;
    }

    /// <summary>Thread-safe. Enqueues a JSON string to be sent to the client.</summary>
    public void EnqueueMessage(string json) =>
        _sendQueue.Writer.TryWrite(json);

    /// <summary>Runs the session until the WebSocket closes or <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool wasClean = false;

        var sendTask = SendLoopAsync(linkedCts.Token);
        var recvTask = ReceiveLoopAsync(linkedCts.Token);

        try
        {
            await Task.WhenAny(sendTask, recvTask);
        }
        finally
        {
            linkedCts.Cancel();
            _sendQueue.Writer.TryComplete();
            wasClean = _cleanClose;
            _phase   = SessionPhase.Closed;

            if (_ws.State == WebSocketState.Open || _ws.State == WebSocketState.CloseReceived)
            {
                try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
                catch { /* best-effort */ }
            }

            try { await Task.WhenAll(sendTask, recvTask); }
            catch { /* surface nothing */ }
        }

        OnDisconnected?.Invoke(wasClean);
    }

    // ── Receive loop ──────────────────────────────────────────────────────────

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];

        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _cleanClose = true;
                        Console.WriteLine($"[{_clientId}] Client closed connection cleanly.");
                        return;
                    }
                    if (result.MessageType == WebSocketMessageType.Text)
                        ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (ms.Length == 0) continue;

                var json = Encoding.UTF8.GetString(ms.ToArray());
                await HandleMessageAsync(json);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
        {
            Console.WriteLine($"[{_clientId}] Client disconnected abruptly (no close frame).");
        }
        catch (WebSocketException ex)
        {
            // Includes ping timeout when KeepAliveInterval fires and no pong is received.
            Console.WriteLine($"[{_clientId}] WebSocket error: {ex.WebSocketErrorCode} — {ex.Message}");
        }
    }

    private async Task HandleMessageAsync(string json)
    {
        ParsedMessage? parsed;
        try { parsed = MessageParser.Parse(json); }
        catch (Exception ex)
        {
            Console.WriteLine($"[{_clientId}] JSON parse error: {ex.Message}");
            EnqueueMessage(Msg.Error(null, null, Msg.ErrParseError, "Invalid JSON"));
            return;
        }

        switch (_phase)
        {
            case SessionPhase.Authenticating:
                await HandleAuthenticatingAsync(parsed);
                break;

            case SessionPhase.Active:
                if (parsed is null || parsed.Payload is null)
                {
                    EnqueueMessage(Msg.Error(_clientId, parsed?.ReqId, Msg.ErrUnknownType, "Unrecognised message type"));
                    return;
                }
                if (OnMessageReceived is { } handler)
                    await handler(_clientId, parsed);
                break;
        }
    }

    private async Task HandleAuthenticatingAsync(ParsedMessage? parsed)
    {
        // Must be an Identify with token in payload.
        if (parsed is null || parsed.Payload is not IdentifyPayload identify)
        {
            EnqueueMessage(Msg.Error(null, parsed?.ReqId, Msg.ErrAuthFailed, "First message must be Identify"));
            await Task.Delay(200);
            _sendQueue.Writer.TryComplete();
            return;
        }

        // client_id is a top-level envelope field.
        var clientId = parsed.ClientId;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            EnqueueMessage(Msg.Error(null, parsed.ReqId, Msg.ErrAuthFailed, "client_id is required in the envelope"));
            await Task.Delay(200);
            _sendQueue.Writer.TryComplete();
            return;
        }

        if (identify.Token != _config.Psk)
        {
            Console.WriteLine($"[{clientId}] Auth failed — wrong token.");
            EnqueueMessage(Msg.Error(null, parsed.ReqId, Msg.ErrAuthFailed, "Invalid token"));
            await Task.Delay(200);
            _sendQueue.Writer.TryComplete();
            return;
        }

        _clientId = clientId;
        _phase    = SessionPhase.Active;

        Console.WriteLine($"[{_clientId}] Authenticated.");

        if (OnAuthenticated is { } authHandler)
        {
            bool accepted = await authHandler(_clientId);
            if (!accepted)
                _sendQueue.Writer.TryComplete();
        }
    }

    // ── Send loop ─────────────────────────────────────────────────────────────

    private async Task SendLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var json in _sendQueue.Reader.ReadAllAsync(ct))
            {
                if (_ws.State != WebSocketState.Open) break;
                var bytes = Encoding.UTF8.GetBytes(json);
                await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException ex)
        {
            Console.WriteLine($"[{_clientId}] Send error: {ex.Message}");
        }
    }
}
