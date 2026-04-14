namespace StreamDeckHost.State;

/// <summary>Visual + identity state for a single registered button.</summary>
internal sealed record ButtonState(
    string  ClientId,
    string  ButtonId,
    string? Label,
    byte[]? ImageData,
    string  ImageHash);   // SHA256 hex of ImageData, or "" if no image

/// <summary>
/// Maps a physical slot to a (ClientId, ButtonId) pair.
/// Slot numbers are host-assigned and never exposed as identity.
/// </summary>
internal sealed record SlotAssignment(string ClientId, string ButtonId, int Slot);

/// <summary>
/// Thread-safe in-memory store for button state and slot assignments.
/// All public members are safe to call from any thread.
/// </summary>
internal sealed class StateStore
{
    private readonly object _lock = new();

    // (clientId, buttonId) → ButtonState
    private readonly Dictionary<(string, string), ButtonState> _buttons = new();

    // slot → SlotAssignment
    private readonly Dictionary<int, SlotAssignment> _slotMap = new();

    // clientId → set of assigned slots
    private readonly Dictionary<string, HashSet<int>> _clientSlots = new();

    // ── Button state ──────────────────────────────────────────────────────────

    public void SetButton(ButtonState state)
    {
        lock (_lock)
            _buttons[(state.ClientId, state.ButtonId)] = state;
    }

    public ButtonState? GetButton(string clientId, string buttonId)
    {
        lock (_lock)
            return _buttons.GetValueOrDefault((clientId, buttonId));
    }

    // ── Slot assignments ──────────────────────────────────────────────────────

    public void SetSlot(SlotAssignment assignment)
    {
        lock (_lock)
        {
            _slotMap[assignment.Slot] = assignment;
            if (!_clientSlots.TryGetValue(assignment.ClientId, out var set))
            {
                set = new HashSet<int>();
                _clientSlots[assignment.ClientId] = set;
            }
            set.Add(assignment.Slot);
        }
    }

    public SlotAssignment? GetSlotOwner(int slot)
    {
        lock (_lock)
            return _slotMap.GetValueOrDefault(slot);
    }

    /// <summary>Returns all slot assignments for <paramref name="clientId"/>, or empty list.</summary>
    public IReadOnlyList<SlotAssignment> GetClientSlots(string clientId)
    {
        lock (_lock)
        {
            if (!_clientSlots.TryGetValue(clientId, out var slots))
                return Array.Empty<SlotAssignment>();

            var result = new List<SlotAssignment>(slots.Count);
            foreach (var slot in slots)
                if (_slotMap.TryGetValue(slot, out var a))
                    result.Add(a);
            return result;
        }
    }

    public bool HasClient(string clientId)
    {
        lock (_lock)
            return _clientSlots.ContainsKey(clientId);
    }

    /// <summary>
    /// Remove all state for <paramref name="clientId"/>.
    /// Returns the slots that were cleared so the caller can blank the hardware keys.
    /// </summary>
    public IReadOnlyList<int> RemoveClient(string clientId)
    {
        lock (_lock)
        {
            if (!_clientSlots.TryGetValue(clientId, out var slots))
                return Array.Empty<int>();

            foreach (var slot in slots)
                _slotMap.Remove(slot);

            _clientSlots.Remove(clientId);

            // Remove button states for this client
            var keys = _buttons.Keys.Where(k => k.Item1 == clientId).ToList();
            foreach (var k in keys)
                _buttons.Remove(k);

            return slots.ToList();
        }
    }

    /// <summary>Returns the total number of clients with assigned slots.</summary>
    public int ClientCount
    {
        get { lock (_lock) return _clientSlots.Count; }
    }

    /// <summary>Highest used slot + 1, or 0 if empty.</summary>
    public int NextFreeSlot
    {
        get
        {
            lock (_lock)
                return _slotMap.Count == 0 ? 0 : _slotMap.Keys.Max() + 1;
        }
    }
}
