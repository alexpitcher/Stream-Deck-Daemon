# Stream Deck Daemon — Wire Protocol (Phase 2A)

All messages are UTF-8 JSON objects sent over a plain WebSocket connection.
Every object has a `"type"` string field that identifies the message kind.

Host-sent messages also include `"v": 1` (protocol version).

---

## Connection flow

```
Client                                    Host
  |                                         |
  |──── WebSocket connect ────────────────>|
  |──── Identify ─────────────────────────>|
  |<─── IdentifyAck (ok) ─────────────────|
  |──── RegisterActions ──────────────────>|
  |<─── AssignmentUpdate ─────────────────|
  |                                         |   [user presses key]
  |<─── ActionTriggered ──────────────────|
  |──── StateUpdate ──────────────────────>|   (optional, update label/image)
```

---

## Envelope

All host-sent messages carry `"v": 1` at the top level.
Client-sent messages may include `"v"` but it is not required.
Unknown top-level fields are silently ignored in both directions.

---

## Messages

### `Identify`  — Client → Host

First message sent after connecting. Must arrive before any other message.

```json
{
  "type":      "Identify",
  "client_id": "mac-client-1",
  "token":     "your-psk-here"
}
```

| Field       | Type   | Description                               |
|-------------|--------|-------------------------------------------|
| `client_id` | string | Stable identifier for this client         |
| `token`     | string | Pre-shared secret (must match SDHOST_PSK) |

---

### `IdentifyAck`  — Host → Client

```json
{
  "v": 1,
  "type": "IdentifyAck",
  "status": "ok",
  "hardware_connected": true,
  "deck": { "key_count": 15, "model": "Stream Deck MK.2  " }
}
```

```json
{ "v": 1, "type": "IdentifyAck", "status": "error", "hardware_connected": false, "message": "Invalid token" }
```

| Field                | Type    | Description                          |
|----------------------|---------|--------------------------------------|
| `status`             | string  | `"ok"` or `"error"`                  |
| `hardware_connected` | bool    | Whether a deck is physically present |
| `deck`               | object  | Present when status=ok               |
| `deck.key_count`     | integer | Number of physical keys              |
| `deck.model`         | string  | Device model name                    |
| `message`            | string  | Present when status=error            |

---

### `RegisterActions`  — Client → Host

Register the set of buttons this client owns. May be sent once after authentication.
Sending it again replaces the client's registration (slots may change).

```json
{
  "type": "RegisterActions",
  "actions": [
    { "button_id": "btn_mute", "label": "Mute" },
    { "button_id": "btn_rec",  "label": "Rec", "image_base64": "..." },
    { "button_id": "btn_stop", "label": "Stop" }
  ]
}
```

| Field          | Type   | Description                             |
|----------------|--------|-----------------------------------------|
| `button_id`    | string | Stable identifier owned by client       |
| `label`        | string | Short display label (1–2 words)         |
| `image_base64` | string | Optional base64-encoded PNG/JPEG/BMP    |

---

### `AssignmentUpdate`  — Host → Client

Sent after `RegisterActions` (or on reconnect restore). Maps each `button_id` to a physical key slot.
Slot numbers are informational — never use them as identity.

```json
{
  "v": 1,
  "type": "AssignmentUpdate",
  "assignments": [
    { "button_id": "btn_mute", "slot": 0 },
    { "button_id": "btn_rec",  "slot": 1 },
    { "button_id": "btn_stop", "slot": 2 }
  ]
}
```

---

### `ActionTriggered`  — Host → Client

Sent when the user presses a physical key assigned to one of the client's buttons.

```json
{
  "v": 1,
  "type":      "ActionTriggered",
  "client_id": "mac-client-1",
  "button_id": "btn_mute"
}
```

---

### `StateUpdate`  — Client → Host

Update the label and/or image displayed on a button. The host re-renders the key immediately.
Identify the button by `button_id` only — never by slot number.

```json
{ "type": "StateUpdate", "button_id": "btn_mute", "label": "MUTED" }
{ "type": "StateUpdate", "button_id": "btn_rec",  "image_base64": "..." }
{ "type": "StateUpdate", "button_id": "btn_rec",  "label": "REC", "image_base64": "..." }
```

---

### `Error`  — Either direction

```json
{ "v": 1, "type": "Error", "code": "auth_failed", "message": "Invalid token" }
```

| Code           | Sent by | Meaning                                         |
|----------------|---------|-------------------------------------------------|
| `auth_failed`  | Host    | Wrong token or non-Identify first message       |
| `unknown_type` | Host    | Unrecognised `type` field                       |
| `parse_error`  | Host    | Message is not valid JSON                       |
| `superseded`   | Host    | A new connection from the same `client_id` took over |

The `busy` error code from Phase 1 is no longer sent (multiple clients are now supported), but clients should handle it gracefully for backwards compatibility.

---

## Identity model

Button identity is always `(client_id, button_id)` — never a slot number.
The host assigns and may reassign slots; clients must never hardcode slot numbers.

---

## Session liveness (Phase 2A)

The host sets a WebSocket `KeepAliveInterval` (default 10 s) on the server side.
The OS sends WebSocket-level Ping frames and closes the connection if no Pong is received.
No application-level ping messages are used.

On abrupt disconnect, the host greys out the client's buttons and starts a tombstone timer
(default 30 s). If the client reconnects within the tombstone window, it receives `IdentifyAck`
and `AssignmentUpdate` restoring its previous slot assignments — it does not need to re-send
`RegisterActions`. If the tombstone expires, the slots are released and the next connection
starts fresh.

---

## Persistence

The host persists two JSON files alongside the executable:

- `host-settings.json` — tombstone timeout, ping interval, etc.
- `layout-manifest.json` — stable `(client_id, button_id, slot)` assignments

Client-owned transient state (labels, images) is never persisted by the host.
