# Stream Deck Daemon

A client-server system that lets a Stream Deck physically connected to one machine be controlled by clients on other machines.

- **Host (Windows):** owns the hardware, runs the WebSocket server, renders button labels, routes key presses
- **Clients (Mac/Windows/Linux):** connect over WebSocket, register buttons, handle key events

---

## Repository layout

```text
StreamDeckHost/    — Windows host (.NET 8, C#)
StreamDeckClient/  — Mac CLI client (Swift) — built by separate agent
docs/PROTOCOL.md   — Wire protocol reference
client-agent-prompt.md — Prompt for the Mac client agent
```

---

## Phase 1 — Quick start (host)

### Prerequisites

- .NET 8 SDK
- Stream Deck MK.2 connected via USB
- **Elgato Stream Deck software must be closed** (it holds exclusive HID access)

### Run

```bash
# Windows PowerShell
$env:SDHOST_PSK = "mysecret"
dotnet run --project StreamDeckHost

# Windows cmd
set SDHOST_PSK=mysecret
dotnet run --project StreamDeckHost

# bash / Git Bash
SDHOST_PSK=mysecret dotnet run --project StreamDeckHost
```

Optional: override the port (default 8765):

```bash
$env:SDHOST_PORT = "9000"
```

Expected output:

```text
=== Stream Deck Host — Phase 1 ===

PSK loaded. Port: 8765

Found device: Stream Deck MK.2  (keys=15)
Deck ready.

Listening on ws://localhost:8765
Waiting for a client...
```

### Environment variables

| Variable      | Required | Default | Description                         |
|---------------|----------|---------|-------------------------------------|
| `SDHOST_PSK`  | Yes      | —       | Pre-shared token for authentication |
| `SDHOST_PORT` | No       | `8765`  | TCP port for the WebSocket server   |

---

## Verification checklist

After both host and client are running:

1. Host prints `Listening on ws://localhost:8765`
2. Client connects and host logs `[mac-client-1] Authenticated`
3. Stream Deck shows 3 labelled keys: `Mute`, `Rec`, `Stop`
4. Press physical key 0 → client logs `ActionTriggered: btn_mute`
5. Deck key 0 label changes to `MUTED`
6. Press keys 1 and 2 → `btn_rec` and `btn_stop` logged on client

---

## What works (Phase 1)

- WebSocket server with PSK authentication
- Button registration → sequential slot assignment (0, 1, 2, …)
- Text-only label rendering to physical keys
- Key press routing by `(client_id, button_id)` identity
- `StateUpdate` label refresh

## What is stubbed

- One client at a time (second connection rejected with `Error { code: "busy" }`)
- No TLS — plain WebSocket only
- Text renderer uses Segoe UI; no icon support

## What remains for Phase 2

- Multi-client support and layout conflict resolution
- Pages / button groups
- Persistent layout/manifest storage
- Tray UI and button editor
- Icon/asset pipeline
- mDNS discovery
- TLS
- Windows and Linux native clients

---

## Protocol

See [docs/PROTOCOL.md](docs/PROTOCOL.md) for the full wire format.
