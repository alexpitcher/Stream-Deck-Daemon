using OpenMacroBoard.SDK;
using StreamDeck = StreamDeckSharp.StreamDeck;
using StreamDeckHost.Protocol;
using StreamDeckHost.Server;

namespace StreamDeckHost.Deck;

/// <summary>
/// Owns the physical Stream Deck device.
/// Manages slot assignment, key rendering, and routing key presses to the active client session.
/// </summary>
internal sealed class DeckManager : IDisposable
{
    // Slot state — stores the current label so we can grey it out on abrupt disconnect.
    private record SlotInfo(string ClientId, string ButtonId, string? Label);

    private readonly IMacroBoard _deck;
    private readonly object _lock = new();

    // slot → info
    private readonly Dictionary<int, SlotInfo>              _slotMap     = new();
    // "clientId:buttonId" → slot
    private readonly Dictionary<string, int>                _buttonSlot  = new();
    // clientId → owned slots
    private readonly Dictionary<string, HashSet<int>>       _clientSlots = new();
    // clientId → pending grey-out timer (abrupt disconnect)
    private readonly Dictionary<string, CancellationTokenSource> _greyTimers = new();

    private int            _nextSlot      = 0;
    private ClientSession? _activeSession;

    private static readonly TimeSpan GreyTimeout = TimeSpan.FromSeconds(30);

    public DeckManager()
    {
        var devices = StreamDeck.EnumerateDevices().ToList();
        if (devices.Count == 0)
        {
            Console.Error.WriteLine("ERROR: No Stream Deck devices found.");
            Console.Error.WriteLine("  • Is Elgato Stream Deck software running? Close it and retry.");
            Console.Error.WriteLine("  • Check the USB connection.");
            Environment.Exit(1);
        }

        Console.WriteLine($"Found device: {devices[0].DeviceName}  (keys={devices[0].Keys.Count})");
        _deck = devices[0].Open();
        _deck.SetBrightness(70);
        _deck.ClearKeys();

        _deck.KeyStateChanged += OnKeyStateChanged;
        Console.WriteLine("Deck ready.");
    }

    /// <summary>Called by ClientSession once authentication succeeds.</summary>
    public void SetActiveSession(ClientSession session)
    {
        lock (_lock) { _activeSession = session; }
    }

    /// <summary>
    /// Clean disconnect: immediately remove this client's slots and blank those keys.
    /// </summary>
    public void ReleaseClient(string clientId)
    {
        lock (_lock)
        {
            CancelGreyTimer(clientId);

            if (!_clientSlots.TryGetValue(clientId, out var slots)) return;

            foreach (var slot in slots)
            {
                if (_slotMap.TryGetValue(slot, out var info))
                    _buttonSlot.Remove($"{info.ClientId}:{info.ButtonId}");
                _slotMap.Remove(slot);
                _deck.SetKeyBitmap(slot, TextRenderer.RenderBlank());
            }
            _clientSlots.Remove(clientId);

            if (_activeSession is not null)
            {
                _activeSession = null;
            }

            // If no clients remain, reset the slot counter.
            if (_clientSlots.Count == 0) _nextSlot = 0;

            Console.WriteLine($"Released {slots.Count} slot(s) for '{clientId}'. Deck ready.");
        }
    }

    /// <summary>
    /// Abrupt disconnect: grey out this client's buttons for <see cref="GreyTimeout"/>,
    /// then release them if the client hasn't reconnected.
    /// </summary>
    public void GreyOutClient(string clientId)
    {
        lock (_lock)
        {
            CancelGreyTimer(clientId);

            if (!_clientSlots.TryGetValue(clientId, out var slots)) return;

            // Clear the active session so key presses don't route to a dead socket.
            _activeSession = null;

            foreach (var slot in slots)
            {
                if (_slotMap.TryGetValue(slot, out var info))
                    _deck.SetKeyBitmap(slot, TextRenderer.RenderGrey(info.Label));
            }

            Console.WriteLine($"Greyed out {slots.Count} slot(s) for '{clientId}' — releasing in {GreyTimeout.TotalSeconds:0}s if no reconnect.");

            var cts = new CancellationTokenSource();
            _greyTimers[clientId] = cts;

            _ = Task.Delay(GreyTimeout, cts.Token)
                    .ContinueWith(_ => ReleaseClient(clientId),
                                  TaskContinuationOptions.OnlyOnRanToCompletion);
        }
    }

    /// <summary>
    /// Assigns physical slots to the provided actions, renders labels, and
    /// enqueues an AssignmentUpdate back to the active session.
    /// </summary>
    public void Register(string clientId, ActionEntry[] actions)
    {
        AssignmentEntry[] assignments;

        lock (_lock)
        {
            // If the client is reconnecting while greyed out, cancel the release timer.
            CancelGreyTimer(clientId);

            if (!_clientSlots.TryGetValue(clientId, out var existingSlots))
            {
                existingSlots = new HashSet<int>();
                _clientSlots[clientId] = existingSlots;
            }

            assignments = new AssignmentEntry[actions.Length];

            for (int i = 0; i < actions.Length; i++)
            {
                var buttonKey = $"{clientId}:{actions[i].ButtonId}";
                var slot      = _nextSlot++;
                var label     = actions[i].ImageBase64 is null ? actions[i].Label : null;

                _slotMap[slot]       = new SlotInfo(clientId, actions[i].ButtonId, label);
                _buttonSlot[buttonKey] = slot;
                existingSlots.Add(slot);
                assignments[i] = new AssignmentEntry(actions[i].ButtonId, slot);

                var bitmap = actions[i].ImageBase64 is { } b64
                    ? TextRenderer.RenderImage(Convert.FromBase64String(b64))
                    : TextRenderer.Render(actions[i].Label);
                _deck.SetKeyBitmap(slot, bitmap);

                var kind = actions[i].ImageBase64 is not null ? "image" : $"label='{actions[i].Label}'";
                Console.WriteLine($"  Slot {slot} → {buttonKey}  {kind}");
            }
        }

        _activeSession?.EnqueueMessage(Msg.AssignmentUpdate(assignments));
        Console.WriteLine($"Registered {actions.Length} action(s) for client '{clientId}'.");
    }

    /// <summary>
    /// Re-renders an existing button's key with a new label or image.
    /// </summary>
    public void UpdateKey(string clientId, string buttonId, string? label, byte[]? imageData = null)
    {
        int slot;
        lock (_lock)
        {
            var key = $"{clientId}:{buttonId}";
            if (!_buttonSlot.TryGetValue(key, out slot))
            {
                Console.WriteLine($"  WARN: UpdateKey — unknown button '{key}'");
                return;
            }

            // Update stored label so grey-out can show the latest text.
            if (_slotMap.TryGetValue(slot, out var info))
                _slotMap[slot] = info with { Label = imageData is null ? label : null };

            var bitmap = imageData is not null
                ? TextRenderer.RenderImage(imageData)
                : TextRenderer.Render(label ?? buttonId);
            _deck.SetKeyBitmap(slot, bitmap);
        }
        var desc = imageData is not null ? "image" : $"label='{label}'";
        Console.WriteLine($"  Updated slot {slot} → {desc}");
    }

    // Fires on the HID poll thread — keep the lock scope tight.
    private void OnKeyStateChanged(object? sender, KeyEventArgs e)
    {
        if (!e.IsDown) return;

        ClientSession? session;
        string clientId, buttonId;

        lock (_lock)
        {
            if (!_slotMap.TryGetValue(e.Key, out var info))
                return; // unmapped or greyed-out slot

            (clientId, buttonId) = (info.ClientId, info.ButtonId);
            session = _activeSession;
        }

        if (session is null) return;

        Console.WriteLine($"  Key {e.Key} pressed → {clientId}:{buttonId}");
        session.EnqueueMessage(Msg.ActionTriggered(clientId, buttonId));
    }

    private void CancelGreyTimer(string clientId)
    {
        if (_greyTimers.TryGetValue(clientId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
            _greyTimers.Remove(clientId);
        }
    }

    public void Dispose()
    {
        _deck.KeyStateChanged -= OnKeyStateChanged;
        _deck.ClearKeys();
        _deck.Dispose();
    }
}
