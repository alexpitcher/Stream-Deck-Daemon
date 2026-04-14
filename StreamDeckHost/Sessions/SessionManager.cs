using System.Net.WebSockets;
using System.Security.Cryptography;
using StreamDeckHost.Hardware;
using StreamDeckHost.Layout;
using StreamDeckHost.Persistence;
using StreamDeckHost.Persistence.Models;
using StreamDeckHost.Protocol;
using StreamDeckHost.Rendering;
using StreamDeckHost.Server;
using StreamDeckHost.State;

namespace StreamDeckHost.Sessions;

/// <summary>
/// Manages all client sessions: lifecycle, tombstone/reconnect, supersede, key routing.
///
/// Pre-auth connections are tracked by a temporary Guid until Identify arrives.
/// After auth, sessions are indexed by client_id.
/// </summary>
internal sealed class SessionManager : IDisposable
{
    private enum SessionPhase { Active, Tombstoned }

    private sealed class SessionRecord
    {
        public required string         ClientId;
        public          ClientSession? Session;      // null while tombstoned and WS is gone
        public          SessionPhase   Phase;
        public          CancellationTokenSource? TombstoneCts;
    }

    private readonly Config             _config;
    private readonly HardwareAdapter    _hw;
    private readonly StateStore         _state;
    private readonly LayoutEngine       _layout;
    private readonly RenderPipeline     _render;
    private readonly PersistenceManager _persistence;

    private readonly object _lock = new();

    // Pre-auth: temporary id → session (before Identify is received)
    private readonly Dictionary<Guid, ClientSession> _preAuth = new();

    // Active/tombstoned: client_id → record
    private readonly Dictionary<string, SessionRecord> _sessions = new();

    // Live manifest (kept in memory; saved on change)
    private LayoutManifest _manifest;

    public SessionManager(
        Config             config,
        HardwareAdapter    hw,
        StateStore         state,
        LayoutEngine       layout,
        RenderPipeline     render,
        PersistenceManager persistence,
        LayoutManifest     manifest)
    {
        _config      = config;
        _hw          = hw;
        _state       = state;
        _layout      = layout;
        _render      = render;
        _persistence = persistence;
        _manifest    = manifest;

        _hw.KeyEvent += OnKeyEvent;
    }

    /// <summary>
    /// Called by HostServer for every accepted WebSocket.
    /// Tracks the session as pre-auth, wires callbacks, then runs it.
    /// </summary>
    public async Task AcceptAsync(WebSocket ws, CancellationToken ct)
    {
        var tempId  = Guid.NewGuid();
        var session = new ClientSession(ws, _config);

        session.OnAuthenticated    = clientId => OnAuthenticatedAsync(tempId, clientId, session);
        session.OnMessageReceived  = OnMessageReceivedAsync;
        session.OnDisconnected    += wasClean  => OnDisconnected(session, wasClean);

        lock (_lock)
            _preAuth[tempId] = session;

        try
        {
            await session.RunAsync(ct);
        }
        finally
        {
            lock (_lock)
                _preAuth.Remove(tempId);
        }
    }

    // ── Auth callback ─────────────────────────────────────────────────────────

    private Task<bool> OnAuthenticatedAsync(Guid tempId, string clientId, ClientSession session)
    {
        bool isRestore    = false;
        bool isSupersede  = false;
        ClientSession? toSupersede = null;

        lock (_lock)
        {
            _preAuth.Remove(tempId);

            if (_sessions.TryGetValue(clientId, out var existing))
            {
                switch (existing.Phase)
                {
                    case SessionPhase.Active when existing.Session is not null:
                        // Supersede: disconnect the current active session.
                        toSupersede        = existing.Session;
                        isSupersede        = true;
                        existing.Session   = session;
                        // Phase stays Active; the old session cleanup will NOT trigger
                        // tombstone because we detach it first.
                        existing.TombstoneCts?.Cancel();
                        existing.TombstoneCts?.Dispose();
                        existing.TombstoneCts = null;
                        break;

                    case SessionPhase.Tombstoned:
                        // Reconnect within tombstone window.
                        CancelTombstone(existing);
                        existing.Phase   = SessionPhase.Active;
                        existing.Session = session;
                        isRestore = true;
                        break;

                    default:
                        // Shouldn't happen (Active with null session), replace cleanly.
                        existing.Session = session;
                        existing.Phase   = SessionPhase.Active;
                        break;
                }
            }
            else
            {
                _sessions[clientId] = new SessionRecord
                {
                    ClientId = clientId,
                    Session  = session,
                    Phase    = SessionPhase.Active,
                };
            }
        }

        // Supersede the old session outside the lock (EnqueueMessage is thread-safe).
        if (isSupersede && toSupersede is not null)
        {
            Console.WriteLine($"[{clientId}] Superseding existing active session.");
            toSupersede.EnqueueMessage(Msg.Error(clientId, null, Msg.ErrSuperseded, "New connection for same client_id"));
            // Close the old session's send queue so it tears down. OnDisconnected will fire
            // for it, but we guard against double-release in ReleaseClient.
        }

        if (isRestore)
        {
            Console.WriteLine($"[{clientId}] Reconnecting within tombstone — restoring slots.");
            RestoreClient(clientId, session);
        }
        else
        {
            // Fresh session or supersede: send IdentifyAck; RegisterActions will follow.
            session.EnqueueMessage(Msg.IdentifyAck(
                clientId:          clientId,
                status:            "ok",
                hardwareConnected: _hw.IsConnected,
                keyCount:          _hw.KeyCount,
                model:             _hw.ModelName));
        }

        return Task.FromResult(true);
    }

    // ── Message routing ───────────────────────────────────────────────────────

    private async Task OnMessageReceivedAsync(string clientId, ParsedMessage parsed)
    {
        switch (parsed.Payload)
        {
            case RegisterActionsPayload reg:
                HandleRegisterActions(clientId, reg);
                break;

            case StateUpdatePayload update:
                HandleStateUpdate(clientId, update);
                break;

            default:
                LookupActiveSession(clientId)?.EnqueueMessage(
                    Msg.Error(clientId, parsed.ReqId, Msg.ErrUnknownType, "Unrecognised message type"));
                break;
        }

        await Task.CompletedTask;
    }

    // ── RegisterActions ───────────────────────────────────────────────────────

    private void HandleRegisterActions(string clientId, RegisterActionsPayload reg)
    {
        Console.WriteLine($"[{clientId}] RegisterActions ({reg.Actions.Length} buttons)");

        // Validate: no duplicate button_id in the same registration.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in reg.Actions)
        {
            if (!seen.Add(a.ButtonId))
            {
                LookupActiveSession(clientId)?.EnqueueMessage(
                    Msg.Error(clientId, null, Msg.ErrInvalidRequest, $"Duplicate button_id: '{a.ButtonId}'"));
                Console.WriteLine($"[{clientId}] WARN: RegisterActions rejected — duplicate button_id '{a.ButtonId}'");
                return;
            }
        }

        // Clear any previous registration for this client (re-send = replace).
        var oldSlots = _state.RemoveClient(clientId);
        foreach (var slot in oldSlots)
            _render.ClearSlot(slot);

        var buttons     = reg.Actions.Select(a => (a.ButtonId, a.PreferredSlot)).ToList();
        var assignments = _layout.AssignSlots(clientId, buttons, _manifest);

        foreach (var (action, assignment) in reg.Actions.Zip(assignments))
        {
            var imageData = action.ImageBase64 is { } b64 ? Convert.FromBase64String(b64) : null;
            var imageHash = imageData is not null
                ? Convert.ToHexString(SHA256.HashData(imageData)).ToLowerInvariant()
                : "";

            var btnState = new ButtonState(
                ClientId:  clientId,
                ButtonId:  action.ButtonId,
                Label:     imageData is null ? action.Label : null,
                ImageData: imageData,
                ImageHash: imageHash);

            _state.SetButton(btnState);
            _render.Render(btnState, assignment.Slot, isGreyed: false);

            Console.WriteLine($"  Slot {assignment.Slot} → {clientId}:{action.ButtonId}");
        }

        var entries = assignments
            .Select(a => new AssignmentEntry(a.ButtonId, a.Slot))
            .ToArray();

        LookupActiveSession(clientId)?.EnqueueMessage(Msg.AssignmentUpdate(clientId, entries));
        Console.WriteLine($"Registered {reg.Actions.Length} action(s) for '{clientId}'.");
    }

    // ── StateUpdate ───────────────────────────────────────────────────────────

    private void HandleStateUpdate(string clientId, StateUpdatePayload update)
    {
        var imageData = update.ImageBase64 is { } b64 ? Convert.FromBase64String(b64) : null;
        var imageHash = imageData is not null
            ? Convert.ToHexString(SHA256.HashData(imageData)).ToLowerInvariant()
            : "";

        var existing = _state.GetButton(clientId, update.ButtonId);
        if (existing is null)
        {
            Console.WriteLine($"[{clientId}] WARN: StateUpdate for unknown button '{update.ButtonId}'");
            return;
        }

        var newState = existing with
        {
            Label     = imageData is null ? (update.Label ?? existing.Label) : existing.Label,
            ImageData = imageData ?? existing.ImageData,
            ImageHash = imageData is not null ? imageHash : existing.ImageHash,
        };

        _state.SetButton(newState);
        _render.Invalidate(clientId, update.ButtonId);

        var slotAssignment = _state.GetClientSlots(clientId)
            .FirstOrDefault(a => a.ButtonId == update.ButtonId);
        if (slotAssignment is null) return;

        _render.Render(newState, slotAssignment.Slot, isGreyed: false);

        var desc = imageData is not null ? "image" : $"label='{update.Label}'";
        Console.WriteLine($"[{clientId}] StateUpdate  {update.ButtonId} → {desc}");
    }

    // ── Disconnect ────────────────────────────────────────────────────────────

    private void OnDisconnected(ClientSession session, bool wasClean)
    {
        var clientId = session.ClientId;
        if (clientId == "(unknown)") return;

        bool isOwner;
        lock (_lock)
        {
            // Only the session currently registered under this client_id should trigger
            // lifecycle changes. A superseded old session must not.
            isOwner = _sessions.TryGetValue(clientId, out var rec)
                   && ReferenceEquals(rec.Session, session);
        }

        if (!isOwner) return;

        if (wasClean)
            ReleaseClient(clientId);
        else
            TombstoneClient(clientId);
    }

    private void ReleaseClient(string clientId)
    {
        Console.WriteLine($"[{clientId}] Clean disconnect — releasing slots.");
        var slots = _state.RemoveClient(clientId);
        foreach (var slot in slots)
            _render.ClearSlot(slot);

        lock (_lock)
        {
            if (_sessions.TryGetValue(clientId, out var rec))
            {
                CancelTombstone(rec);
                _sessions.Remove(clientId);
            }
        }

        _layout.ResetIfEmpty();
        Console.WriteLine($"Released {slots.Count} slot(s) for '{clientId}'. Deck ready.");
    }

    private void TombstoneClient(string clientId)
    {
        IReadOnlyList<SlotAssignment> clientSlots;

        lock (_lock)
        {
            if (!_sessions.TryGetValue(clientId, out var rec)) return;

            rec.Phase   = SessionPhase.Tombstoned;
            rec.Session = null;
            clientSlots = _state.GetClientSlots(clientId);

            var cts = new CancellationTokenSource();
            rec.TombstoneCts = cts;

            _ = Task.Delay(TimeSpan.FromSeconds(_config.TombstoneTimeoutSeconds), cts.Token)
                    .ContinueWith(_ => ReleaseClient(clientId),
                                  TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        foreach (var assignment in clientSlots)
        {
            var btnState = _state.GetButton(clientId, assignment.ButtonId);
            if (btnState is not null)
                _render.Render(btnState, assignment.Slot, isGreyed: true);
        }

        Console.WriteLine($"[{clientId}] Abrupt disconnect — greyed {clientSlots.Count} slot(s); releasing in {_config.TombstoneTimeoutSeconds}s.");
    }

    private void RestoreClient(string clientId, ClientSession session)
    {
        var assignments = _state.GetClientSlots(clientId);
        _layout.SyncNextSlotFromState();

        foreach (var assignment in assignments)
        {
            var btnState = _state.GetButton(clientId, assignment.ButtonId);
            if (btnState is not null)
            {
                _render.Invalidate(clientId, assignment.ButtonId);
                _render.Render(btnState, assignment.Slot, isGreyed: false);
            }
        }

        var entries = assignments
            .Select(a => new AssignmentEntry(a.ButtonId, a.Slot))
            .ToArray();

        session.EnqueueMessage(Msg.IdentifyAck(
            clientId:          clientId,
            status:            "ok",
            hardwareConnected: _hw.IsConnected,
            keyCount:          _hw.KeyCount,
            model:             _hw.ModelName));
        session.EnqueueMessage(Msg.AssignmentUpdate(clientId, entries));

        Console.WriteLine($"[{clientId}] Restored {assignments.Count} slot(s) after reconnect.");
    }

    // ── Key press routing ─────────────────────────────────────────────────────

    private void OnKeyEvent(int slot, bool isDown)
    {
        if (!isDown) return;

        var owner = _state.GetSlotOwner(slot);
        if (owner is null) return;

        ClientSession? session;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(owner.ClientId, out var rec)
                || rec.Phase != SessionPhase.Active
                || rec.Session is null)
                return;
            session = rec.Session;
        }

        Console.WriteLine($"  Key {slot} pressed → {owner.ClientId}:{owner.ButtonId}");
        session.EnqueueMessage(Msg.ActionTriggered(owner.ClientId, owner.ButtonId));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private ClientSession? LookupActiveSession(string clientId)
    {
        lock (_lock)
            return _sessions.TryGetValue(clientId, out var rec)
                   && rec.Phase == SessionPhase.Active
                ? rec.Session
                : null;
    }

    private static void CancelTombstone(SessionRecord rec)
    {
        rec.TombstoneCts?.Cancel();
        rec.TombstoneCts?.Dispose();
        rec.TombstoneCts = null;
    }

    public void Dispose()
    {
        _hw.KeyEvent -= OnKeyEvent;
    }
}
