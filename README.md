# Stream Deck Daemon

A client-server system designed to allow a Stream Deck to control multiple hosts
while being physically connected to only one.

---

## Phase 0 — Hardware PoC (`StreamDeckPoC/`)

A minimal .NET 8 console app that proves direct hardware control of the Stream
Deck MK.2 **without** Elgato software. No networking, no persistence, no UI.

### Prerequisites

| Requirement | Notes |
|---|---|
| [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) | `dotnet --version` should show `8.x.x` |
| Stream Deck MK.2 | Plugged in via USB |
| **Elgato Stream Deck software closed** | It holds exclusive HID access — the PoC cannot open the device while it is running |

### Package dependencies

`StreamDeckSharp` v6.1.0 (single direct dependency) pulls in:

| Package | Version |
|---|---|
| `OpenMacroBoard.SDK` | 6.1.0 |
| `HidSharp` | 2.1.0 |
| `SixLabors.ImageSharp` | 2.1.11 |

No manual NuGet installs needed — `dotnet restore` handles everything.

### Build & run

```bash
cd StreamDeckPoC
dotnet run
```

Or from the repo root:

```bash
dotnet run --project StreamDeckPoC
```

### Expected output

```
=== Stream Deck MK.2 Hardware PoC ===

Devices found: 1
  Stream Deck MK.2  (keys=15)

Opening: Stream Deck MK.2 ...
Device opened successfully.

Rendered solid red to all 15 keys at 70% brightness.

Listening for key events — press any key on the deck.
Press Enter here to quit.
  Key  0 PRESSED   [14:32:01.123]
  Key  0 released  [14:32:01.287]
  Key  7 PRESSED   [14:32:02.441]
  Key  7 released  [14:32:02.598]

Keys cleared. Goodbye.
```

---

### Verification checklist

- [ ] Device line printed showing `keys=15`
- [ ] All 15 keys illuminate solid red
- [ ] Pressing a key logs `Key  N PRESSED` followed by `Key  N released`
- [ ] Enter clears all keys and exits cleanly

---

### Troubleshooting

**No devices found / empty device list**
- Close the Elgato Stream Deck software (check the system tray)
- Unplug and replug the USB cable
- Try a different USB port or cable
- On Windows, check Device Manager — the deck should appear under *Human Interface Devices*

**`System.IO.IOException` / access denied / sharing violation**
- Another process has exclusive HID access (Elgato software, OBS Stream Deck plugin, companion apps)
- Kill all Stream Deck-related processes and retry

**Keys don't light up but device is detected**
- `StreamDeckSharp` handles 180° rotation and JPEG encoding internally — no image prep needed
- Confirm `SetBrightness` is called before `SetKeyBitmap`

**`HidSharp` version conflict at restore**
- Pin `HidSharp` explicitly in the `.csproj`:
  ```xml
  <PackageReference Include="HidSharp" Version="2.1.0" />
  ```

**Build targets wrong framework**
- Confirm `dotnet --version` returns `8.x.x`; the project targets `net8.0`

---

### HID protocol reference

The Elgato HID spec for this module is at:
<https://docs.elgato.com/streamdeck/hid/module-15_32>

Key facts used by this PoC (handled transparently by StreamDeckSharp):

| Detail | Value |
|---|---|
| USB VID / PID | `0x0FD9` / `0x00B9` |
| Key count | 15 (5 × 3) |
| Key image size | 72 × 72 px JPEG, rotated 180° |
| Image report | ID `0x02`, cmd `0x07`, 1024-byte chunks |
| Key press report | ID `0x01`, `0x00` released / `0x01` pressed |
| Brightness report | ID `0x03`, cmd `0x08`, range `0x00`–`0x64` |

---

### PoC outcome

| Item | Status |
|---|---|
| Device enumerated (`keys=15`) | PASS |
| Device opened | PASS |
| Render (all 15 keys, solid red) | PASS |
| Key press events | PASS — keys 0–13 detected with press/release timestamps |
| Blockers remaining | None |
| Clear to move to Phase 1 | Yes |
