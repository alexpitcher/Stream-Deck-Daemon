using OpenMacroBoard.SDK;
using StreamDeck = StreamDeckSharp.StreamDeck;

namespace StreamDeckHost.Hardware;

/// <summary>
/// Thin wrapper around the physical Stream Deck device.
/// Owns open/close lifecycle and exposes a simple slot-based API.
/// Key events are raised on the StreamDeckSharp poll thread.
/// </summary>
internal sealed class HardwareAdapter : IDisposable
{
    private readonly IMacroBoard _deck;

    /// <summary>
    /// Raised on the HID poll thread when a key is pressed or released.
    /// Args: (slot, isDown)
    /// </summary>
    public event Action<int, bool>? KeyEvent;

    public int KeyCount { get; }
    public string ModelName { get; }

    public HardwareAdapter()
    {
        var devices = StreamDeck.EnumerateDevices().ToList();
        if (devices.Count == 0)
        {
            Console.Error.WriteLine("ERROR: No Stream Deck devices found.");
            Console.Error.WriteLine("  • Is Elgato Stream Deck software running? Close it and retry.");
            Console.Error.WriteLine("  • Check the USB connection.");
            Environment.Exit(1);
        }

        var info = devices[0];
        ModelName = info.DeviceName;
        KeyCount  = info.Keys.Count;

        Console.WriteLine($"Found device: {ModelName}  (keys={KeyCount})");

        _deck = info.Open();
        _deck.SetBrightness(70);
        _deck.ClearKeys();
        _deck.KeyStateChanged += OnKeyStateChanged;

        Console.WriteLine("Deck ready.");
    }

    /// <summary>Write a rendered bitmap to a specific physical slot.</summary>
    public void SetSlot(int slot, KeyBitmap bitmap) =>
        _deck.SetKeyBitmap(slot, bitmap);

    /// <summary>Blank (black) a specific slot.</summary>
    public void ClearSlot(int slot) =>
        _deck.SetKeyBitmap(slot, KeyBitmap.Create.FromBgr24Array(72, 72, new byte[72 * 72 * 3]));

    /// <summary>Blank all keys.</summary>
    public void ClearAll() => _deck.ClearKeys();

    public bool IsConnected => _deck.IsConnected;

    private void OnKeyStateChanged(object? sender, KeyEventArgs e) =>
        KeyEvent?.Invoke(e.Key, e.IsDown);

    public void Dispose()
    {
        _deck.KeyStateChanged -= OnKeyStateChanged;
        _deck.ClearKeys();
        _deck.Dispose();
    }
}
