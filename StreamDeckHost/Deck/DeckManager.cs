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
    private readonly IMacroBoard _deck;
    private readonly object _lock = new();

    // slot → (clientId, buttonId)
    private readonly Dictionary<int, (string ClientId, string ButtonId)> _slotMap = new();
    // "clientId:buttonId" → slot
    private readonly Dictionary<string, int> _buttonSlot = new();

    private int _nextSlot = 0;
    private ClientSession? _activeSession;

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

    /// <summary>
    /// Called by ClientSession once authentication succeeds.
    /// Key events will be routed to this session until it disconnects.
    /// </summary>
    public void SetActiveSession(ClientSession session)
    {
        lock (_lock) { _activeSession = session; }
    }

    /// <summary>
    /// Called by ClientSession when the connection closes.
    /// </summary>
    public void ClearSession()
    {
        lock (_lock)
        {
            _activeSession = null;
            // Clear all assignments so the next client starts fresh.
            _slotMap.Clear();
            _buttonSlot.Clear();
            _nextSlot = 0;
            _deck.ClearKeys();
            Console.WriteLine("Session cleared; deck reset.");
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
            assignments = new AssignmentEntry[actions.Length];

            for (int i = 0; i < actions.Length; i++)
            {
                var key   = $"{clientId}:{actions[i].ButtonId}";
                var slot  = _nextSlot++;
                _slotMap[slot]  = (clientId, actions[i].ButtonId);
                _buttonSlot[key] = slot;
                assignments[i]  = new AssignmentEntry(actions[i].ButtonId, slot);

                var bitmap = actions[i].ImageBase64 is { } b64
                    ? TextRenderer.RenderImage(Convert.FromBase64String(b64))
                    : TextRenderer.Render(actions[i].Label);
                _deck.SetKeyBitmap(slot, bitmap);
                var kind = actions[i].ImageBase64 is not null ? "image" : $"label='{actions[i].Label}'";
                Console.WriteLine($"  Slot {slot} → {key}  {kind}");
            }
        }

        // Send AssignmentUpdate outside the lock (enqueue is thread-safe).
        _activeSession?.EnqueueMessage(Msg.AssignmentUpdate(assignments));
        Console.WriteLine($"Registered {actions.Length} action(s) for client '{clientId}'.");
    }

    /// <summary>
    /// Re-renders an existing button's key with a new label or image.
    /// Pass <paramref name="imageData"/> to display an image; otherwise <paramref name="label"/> is used.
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
            if (!_slotMap.TryGetValue(e.Key, out var identity))
                return; // unmapped slot

            (clientId, buttonId) = identity;
            session = _activeSession;
        }

        if (session is null) return;

        Console.WriteLine($"  Key {e.Key} pressed → {clientId}:{buttonId}");
        session.EnqueueMessage(Msg.ActionTriggered(clientId, buttonId));
    }

    public void Dispose()
    {
        _deck.KeyStateChanged -= OnKeyStateChanged;
        _deck.ClearKeys();
        _deck.Dispose();
    }
}
