# Stream Deck Daemon — Wire Protocol (Phase 1)

All messages are UTF-8 JSON objects sent over a plain WebSocket connection.
Every object has a `"type"` string field that identifies the message kind.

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
  |──── StateUpdate ──────────────────────>|   (optional, update label)
```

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

| Field       | Type   | Description                            |
|-------------|--------|----------------------------------------|
| `client_id` | string | Stable identifier for this client      |
| `token`     | string | Pre-shared secret (must match SDHOST_PSK) |

---

### `IdentifyAck`  — Host → Client

```json
{ "type": "IdentifyAck", "status": "ok" }
{ "type": "IdentifyAck", "status": "error", "message": "Invalid token" }
```

| Field     | Type   | Description               |
|-----------|--------|---------------------------|
| `status`  | string | `"ok"` or `"error"`       |
| `message` | string | Present when status=error |

---

### `RegisterActions`  — Client → Host

Register the set of buttons this client owns. May be sent once after authentication.

```json
{
  "type": "RegisterActions",
  "actions": [
    { "button_id": "btn_mute", "label": "Mute" },
    { "button_id": "btn_rec",  "label": "Rec"  },
    { "button_id": "btn_stop", "label": "Stop" }
  ]
}
```

| Field       | Type   | Description                         |
|-------------|--------|-------------------------------------|
| `button_id` | string | Stable identifier owned by client   |
| `label`     | string | Short display label (1–2 words)     |

---

### `AssignmentUpdate`  — Host → Client

Sent after `RegisterActions`. Maps each `button_id` to a physical key slot.

```json
{
  "type": "AssignmentUpdate",
  "assignments": [
    { "button_id": "btn_mute", "slot": 0 },
    { "button_id": "btn_rec",  "slot": 1 },
    { "button_id": "btn_stop", "slot": 2 }
  ]
}
```

| Field       | Type    | Description                          |
|-------------|---------|--------------------------------------|
| `button_id` | string  | Client-provided identifier           |
| `slot`      | integer | Physical key index (0-based)         |

---

### `ActionTriggered`  — Host → Client

Sent when the user presses a physical key that is assigned to one of the client's buttons.

```json
{
  "type":      "ActionTriggered",
  "client_id": "mac-client-1",
  "button_id": "btn_mute"
}
```

---

### `StateUpdate`  — Client → Host

Update the label displayed on a button. The host re-renders the key immediately.

```json
{
  "type":      "StateUpdate",
  "button_id": "btn_mute",
  "label":     "MUTED"
}
```

---

### `Error`  — Either direction

```json
{
  "type":    "Error",
  "code":    "auth_failed",
  "message": "Invalid token"
}
```

| Code           | Sent by | Meaning                                      |
|----------------|---------|----------------------------------------------|
| `auth_failed`  | Host    | Wrong token or non-Identify first message    |
| `busy`         | Host    | Another client is already connected          |
| `unknown_type` | Host    | Unrecognised `type` field                    |
| `parse_error`  | Host    | Message is not valid JSON                    |

---

## Identity model

Button identity is always `(client_id, button_id)` — never a slot number.
The host assigns and may reassign slots; clients must never hardcode slot numbers.
