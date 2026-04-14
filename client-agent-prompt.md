# Agent Prompt — Phase 1 Stream Deck Mac Client (Swift CLI)

You are implementing the **Mac client** for Phase 1 of a Stream Deck control-plane system.

The Windows host is **already implemented** in `StreamDeckHost/`. Do not modify any file under that directory.

---

## Goal

Build the smallest Swift CLI that proves the full vertical slice end-to-end:

1. Connects to the Windows host over WebSocket
2. Authenticates with a pre-shared token
3. Registers three hardcoded buttons
4. Logs every `ActionTriggered` event
5. On the **first** `btn_mute` trigger: sends a `StateUpdate` that changes the label to `"MUTED"` — proving a visual round-trip on the physical deck

---

## Architecture rules

- Windows host = WebSocket **server**. Mac = WebSocket **client**.
- Host owns hardware, physical slots, and rendering.
- Client owns button identity (`button_id`), abstract meaning, and action handling.
- All messages are JSON over WebSocket (no binary frames).
- Never hardcode slot numbers — use `button_id` exclusively.

---

## Protocol

All messages are UTF-8 JSON with a `"type"` string discriminator.

### Client → Host

```json
// 1. First message after connecting
{ "type": "Identify", "client_id": "mac-client-1", "token": "YOUR_PSK" }

// 2. After receiving IdentifyAck ok
{
  "type": "RegisterActions",
  "actions": [
    { "button_id": "btn_mute", "label": "Mute" },
    { "button_id": "btn_rec",  "label": "Rec"  },
    { "button_id": "btn_stop", "label": "Stop" }
  ]
}

// 3. After first btn_mute ActionTriggered
{ "type": "StateUpdate", "button_id": "btn_mute", "label": "MUTED" }
```

### Host → Client

```json
// Authentication result
{ "type": "IdentifyAck", "status": "ok" }
{ "type": "IdentifyAck", "status": "error", "message": "Invalid token" }

// Physical slot assignments (informational — store but do not use slot numbers for routing)
{
  "type": "AssignmentUpdate",
  "assignments": [
    { "button_id": "btn_mute", "slot": 0 },
    { "button_id": "btn_rec",  "slot": 1 },
    { "button_id": "btn_stop", "slot": 2 }
  ]
}

// A physical key was pressed
{ "type": "ActionTriggered", "client_id": "mac-client-1", "button_id": "btn_mute" }

// Error
{ "type": "Error", "code": "auth_failed", "message": "..." }
```

---

## Implementation

### Target

- **Language:** Swift 5.9+
- **Platform:** macOS 13+
- **Package:** `swift package init --type executable` in `StreamDeckClient/`
- **WebSocket:** `URLSessionWebSocketTask` (Foundation, no third-party deps)
- **Concurrency:** Swift async/await

### Configuration

Accept host IP and PSK as command-line arguments:

```
swift run StreamDeckClient --host 192.168.1.100 --port 8765 --token mysecret
```

Defaults: `--host 127.0.0.1`, `--port 8765`.

### Exact behaviour

```
[connect]    → send Identify
[IdentifyAck ok] → log "Authenticated"  → send RegisterActions
[IdentifyAck error] → log error, exit 1
[AssignmentUpdate] → log each assignment: "btn_mute → slot 0"
[ActionTriggered]  → log "ActionTriggered: <button_id>"
                     if button_id == "btn_mute" AND first time:
                       send StateUpdate { button_id: "btn_mute", label: "MUTED" }
[Error]      → log "Error: <code> — <message>"
[disconnect] → log "Disconnected", exit 0
```

Run indefinitely (until Ctrl+C or the host closes the connection).

### File layout

```
StreamDeckClient/
├── Package.swift
└── Sources/
    └── StreamDeckClient/
        ├── main.swift          — entry point, arg parsing, run loop
        ├── DeckClient.swift    — WebSocket connection, send/receive loops
        └── Protocol.swift      — Codable structs matching the wire format
```

---

## Required deliverables

1. All Swift source files under `StreamDeckClient/`
2. `StreamDeckClient/README.md` with exact build and run instructions
3. No modifications to `StreamDeckHost/` or any other existing files

---

## Verification checklist (run after both sides are up)

1. `SDHOST_PSK=secret dotnet run --project StreamDeckHost` on Windows — prints `Listening on ws://localhost:8765`
2. `swift run StreamDeckClient --host <windows-ip> --token secret` on Mac — logs `Authenticated`
3. Stream Deck shows three labelled keys: `Mute`, `Rec`, `Stop`
4. Press physical key 0 → Mac terminal logs `ActionTriggered: btn_mute`
5. Key 0 label on the deck changes to `MUTED`
6. Press keys 1 and 2 → `btn_rec` and `btn_stop` logged on Mac

---

## At the end, report

- What works
- What is stubbed or skipped
- What remains for Phase 2
