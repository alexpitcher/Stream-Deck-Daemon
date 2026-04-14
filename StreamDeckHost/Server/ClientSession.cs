using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using StreamDeckHost.Deck;
using StreamDeckHost.Protocol;

namespace StreamDeckHost.Server;

/// <summary>
/// Manages one WebSocket connection through its full lifecycle.
///
/// State machine:
///   Authenticating  — waiting for the first Identify message
///   Active          — normal operation: accepting RegisterActions / StateUpdate
///   Closed          — connection ended (either side)
/// </summary>
internal sealed class ClientSession
{
    private enum State            { Authenticating, Active, Closed }
    private enum DisconnectReason { Unknown, Clean, Abrupt }

    private readonly WebSocket    _ws;
    private readonly Config       _config;
    private readonly DeckManager  _deck;
    private readonly Channel<string> _sendQueue = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true });

    private State            _state            = State.Authenticating;
    private DisconnectReason _disconnectReason = DisconnectReason.Unknown;
    private string           _clientId         = "(unknown)";

    public ClientSession(WebSocket ws, Config config, DeckManager deck)
    {
        _ws     = ws;
        _config = config;
        _deck   = deck;
    }

    /// <summary>
    /// Thread-safe. Enqueues a JSON string to be sent to the client.
    /// Safe to call from DeckManager's HID thread.
    /// </summary>
    public void EnqueueMessage(string json) =>
        _sendQueue.Writer.TryWrite(json);

    /// <summary>
    /// Runs the session until the WebSocket closes or <paramref name="ct"/> is cancelled.
    /// Starts two concurrent loops: one for reading, one for writing.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var sendTask = SendLoopAsync(ct);
        var recvTask = ReceiveLoopAsync(ct);

        await Task.WhenAny(sendTask, recvTask);

        // One loop ended — shut everything down.
        _sendQueue.Writer.TryComplete();
        var wasActive = _state == State.Active;
        _state = State.Closed;

        if (_ws.State == WebSocketState.Open)
        {
            try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
            catch { /* best-effort */ }
        }

        if (wasActive)
        {
            switch (_disconnectReason)
            {
                case DisconnectReason.Clean:
                    _deck.ReleaseClient(_clientId);
                    break;
                default: // Abrupt or Unknown (e.g. server-side cancel)
                    _deck.GreyOutClient(_clientId);
                    break;
            }
        }

        // Await both to surface any exceptions.
        await Task.WhenAll(sendTask, recvTask).ConfigureAwait(false);
    }

    // ── Receive loop ──────────────────────────────────────────────────────────

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];

        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                // Accumulate frames until EndOfMessage — handles messages larger than the buffer.
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _disconnectReason = DisconnectReason.Clean;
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
            _disconnectReason = DisconnectReason.Abrupt;
            Console.WriteLine($"[{_clientId}] Client disconnected abruptly (no close frame).");
        }
        catch (WebSocketException ex)
        {
            _disconnectReason = DisconnectReason.Abrupt;
            Console.WriteLine($"[{_clientId}] WebSocket error: {ex.WebSocketErrorCode} — {ex.Message}");
        }
    }

    private async Task HandleMessageAsync(string json)
    {
        object? msg;
        try { msg = MessageParser.Parse(json); }
        catch (Exception ex)
        {
            Console.WriteLine($"[{_clientId}] JSON parse error: {ex.Message}");
            EnqueueMessage(Msg.Error("parse_error", "Invalid JSON"));
            return;
        }

        switch (_state)
        {
            case State.Authenticating:
                await HandleAuthenticatingAsync(msg, json);
                break;
            case State.Active:
                HandleActive(msg);
                break;
        }
    }

    private async Task HandleAuthenticatingAsync(object? msg, string raw)
    {
        if (msg is not IdentifyMsg identify)
        {
            EnqueueMessage(Msg.Error("auth_failed", "First message must be Identify"));
            // Give the send loop a moment to flush before closing.
            await Task.Delay(200);
            _sendQueue.Writer.TryComplete();
            return;
        }

        if (identify.Token != _config.Psk)
        {
            Console.WriteLine($"[{identify.ClientId}] Auth failed — wrong token.");
            EnqueueMessage(Msg.Error("auth_failed", "Invalid token"));
            await Task.Delay(200);
            _sendQueue.Writer.TryComplete();
            return;
        }

        _clientId = identify.ClientId;
        _state    = State.Active;
        _deck.SetActiveSession(this);

        Console.WriteLine($"[{_clientId}] Authenticated.");
        EnqueueMessage(Msg.IdentifyAck("ok"));
    }

    private void HandleActive(object? msg)
    {
        switch (msg)
        {
            case RegisterActionsMsg reg:
                Console.WriteLine($"[{_clientId}] RegisterActions ({reg.Actions.Length} buttons)");
                _deck.Register(_clientId, reg.Actions);
                break;

            case StateUpdateMsg update:
                var imageData = update.ImageBase64 is { } b64 ? Convert.FromBase64String(b64) : null;
                var desc      = imageData is not null ? "image" : $"'{update.Label}'";
                Console.WriteLine($"[{_clientId}] StateUpdate  {update.ButtonId} → {desc}");
                _deck.UpdateKey(_clientId, update.ButtonId, update.Label, imageData);
                break;

            case null:
                EnqueueMessage(Msg.Error("unknown_type", "Unrecognised message type"));
                break;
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
