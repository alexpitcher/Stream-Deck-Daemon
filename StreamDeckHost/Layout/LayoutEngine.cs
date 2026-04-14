using StreamDeckHost.Persistence;
using StreamDeckHost.Persistence.Models;
using StreamDeckHost.State;

namespace StreamDeckHost.Layout;

/// <summary>
/// Decides which physical slot each button gets.
///
/// Strategy:
///   1. If the button appears in the layout manifest with a preferred slot that is currently free, use it.
///   2. Otherwise assign the next free sequential slot.
///
/// Writes the manifest back whenever assignments change.
/// </summary>
internal sealed class LayoutEngine
{
    private readonly PersistenceManager _persistence;
    private readonly StateStore         _state;
    private readonly object             _lock = new();

    // slot counter — monotonically advances; reset to 0 when all clients release
    private int _nextSlot = 0;

    public LayoutEngine(PersistenceManager persistence, StateStore state)
    {
        _persistence = persistence;
        _state       = state;
    }

    /// <summary>
    /// Assign physical slots to a set of buttons for <paramref name="clientId"/>.
    /// Returns the new assignments and persists them to the manifest.
    /// </summary>
    public IReadOnlyList<SlotAssignment> AssignSlots(
        string clientId,
        IEnumerable<(string ButtonId, int? PreferredSlot)> buttons,
        LayoutManifest manifest)
    {
        lock (_lock)
        {
            // Build a set of currently occupied slots.
            var occupied = new HashSet<int>(
                _state.GetClientSlots(clientId).Select(a => a.Slot)
                    .Concat(GetAllOccupiedSlots()));

            // Build a lookup of manifest-suggested slots for this client.
            var manifestHints = manifest.Assignments
                .Where(e => e.ClientId == clientId)
                .ToDictionary(e => e.ButtonId, e => e.Slot);

            var assignments = new List<SlotAssignment>();

            foreach (var (buttonId, preferredSlot) in buttons)
            {
                int slot;

                // Priority: preferred_slot hint from wire → manifest hint → sequential
                var hint = preferredSlot
                    ?? (manifestHints.TryGetValue(buttonId, out var ms) ? ms : (int?)null);

                if (hint.HasValue && !occupied.Contains(hint.Value))
                {
                    slot = hint.Value;
                }
                else
                {
                    // Find next free slot, skipping any occupied
                    while (occupied.Contains(_nextSlot))
                        _nextSlot++;
                    slot = _nextSlot++;
                }

                occupied.Add(slot);
                var assignment = new SlotAssignment(clientId, buttonId, slot);
                assignments.Add(assignment);
                _state.SetSlot(assignment);
            }

            PersistAssignments(manifest, assignments);
            return assignments;
        }
    }

    /// <summary>
    /// Restore previously-assigned slots for a reconnecting client (tombstone window).
    /// The slots are already in StateStore; this just advances _nextSlot past them.
    /// </summary>
    public void SyncNextSlotFromState()
    {
        lock (_lock)
        {
            var nextFree = _state.NextFreeSlot;
            if (nextFree > _nextSlot)
                _nextSlot = nextFree;
        }
    }

    /// <summary>Reset slot counter when all clients have released.</summary>
    public void ResetIfEmpty()
    {
        lock (_lock)
        {
            if (_state.ClientCount == 0)
                _nextSlot = 0;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private IEnumerable<int> GetAllOccupiedSlots()
    {
        // Walk all known slots via NextFreeSlot as an upper bound.
        for (int s = 0; s < _state.NextFreeSlot; s++)
            if (_state.GetSlotOwner(s) is not null)
                yield return s;
    }

    private void PersistAssignments(LayoutManifest manifest, IReadOnlyList<SlotAssignment> newAssignments)
    {
        // Remove old entries for the clients whose buttons we just (re)assigned.
        var clientIds = newAssignments.Select(a => a.ClientId).ToHashSet();
        manifest.Assignments.RemoveAll(e => clientIds.Contains(e.ClientId));

        foreach (var a in newAssignments)
            manifest.Assignments.Add(new ManifestEntry
            {
                ClientId = a.ClientId,
                ButtonId = a.ButtonId,
                Slot     = a.Slot,
            });

        _persistence.SaveLayoutManifest(manifest);
    }
}
