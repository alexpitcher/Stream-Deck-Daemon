using OpenMacroBoard.SDK;
using StreamDeckSharp;

Console.WriteLine("=== Stream Deck MK.2 Hardware PoC ===");
Console.WriteLine();

// ── 1. Enumerate ────────────────────────────────────────────────────────────
var infos = StreamDeck.EnumerateDevices().ToList();

if (infos.Count == 0)
{
    Console.WriteLine("ERROR: No Stream Deck devices found.");
    Console.WriteLine("  • Is the Elgato Stream Deck software still running? Close it and retry.");
    Console.WriteLine("  • Check the USB connection and try a different port.");
    return 1;
}

Console.WriteLine($"Devices found: {infos.Count}");
foreach (var info in infos)
    Console.WriteLine($"  {info.DeviceName}  (keys={info.Keys.Count})");

Console.WriteLine();

// ── 2. Open first device ────────────────────────────────────────────────────
var target = infos[0];
Console.WriteLine($"Opening: {target.DeviceName} ...");

using var deck = target.Open();
Console.WriteLine("Device opened successfully.");
Console.WriteLine();

// ── 3. Render ───────────────────────────────────────────────────────────────
deck.SetBrightness(70);

var red = KeyBitmap.Create.FromRgb(220, 30, 30);
for (int i = 0; i < deck.Keys.Count; i++)
    deck.SetKeyBitmap(i, red);

Console.WriteLine($"Rendered solid red to all {deck.Keys.Count} keys at 70% brightness.");
Console.WriteLine();

// ── 4. Key press events ─────────────────────────────────────────────────────
deck.KeyStateChanged += (_, e) =>
    Console.WriteLine($"  Key {e.Key,2} {(e.IsDown ? "PRESSED " : "released")}  [{DateTime.Now:HH:mm:ss.fff}]");

Console.WriteLine("Listening for key events — press any key on the deck.");
Console.WriteLine("Press Enter here to quit.");
Console.ReadLine();

deck.ClearKeys();
Console.WriteLine("Keys cleared. Goodbye.");
return 0;
