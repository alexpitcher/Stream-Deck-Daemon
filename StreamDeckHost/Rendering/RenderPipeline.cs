using OpenMacroBoard.SDK;
using StreamDeckHost.Hardware;
using StreamDeckHost.State;

namespace StreamDeckHost.Rendering;

/// <summary>
/// Owns the render cache and dirty-check logic.
///
/// Cache key: "{clientId}:{buttonId}:{label}:{imageHash}:{isGreyed}"
/// Dirty check: stores the last-written cache key per slot; skips HID write when key is unchanged.
/// </summary>
internal sealed class RenderPipeline
{
    private readonly HardwareAdapter _hw;
    private readonly object          _lock = new();

    // cache key → rendered KeyBitmap
    private readonly Dictionary<string, KeyBitmap> _renderCache = new();

    // slot → last cache key written to HID for that slot
    private readonly Dictionary<int, string> _lastWrittenKey = new();

    public RenderPipeline(HardwareAdapter hw)
    {
        _hw = hw;
    }

    /// <summary>
    /// Render <paramref name="state"/> and push to hardware slot if the output changed.
    /// </summary>
    public void Render(ButtonState state, int slot, bool isGreyed)
    {
        var cacheKey = MakeCacheKey(state, isGreyed);

        lock (_lock)
        {
            // Dirty check: same visual content already on this slot → skip HID write.
            if (_lastWrittenKey.TryGetValue(slot, out var last) && last == cacheKey)
                return;

            if (!_renderCache.TryGetValue(cacheKey, out var bitmap))
            {
                bitmap = Produce(state, isGreyed);
                _renderCache[cacheKey] = bitmap;
            }

            _hw.SetSlot(slot, bitmap);
            _lastWrittenKey[slot] = cacheKey;
        }
    }

    /// <summary>
    /// Invalidate cached renders for <paramref name="clientId"/>/<paramref name="buttonId"/>.
    /// Call before re-rendering after a StateUpdate.
    /// </summary>
    public void Invalidate(string clientId, string buttonId)
    {
        lock (_lock)
        {
            var prefix = $"{clientId}:{buttonId}:";
            var keys   = _renderCache.Keys.Where(k => k.StartsWith(prefix)).ToList();
            foreach (var k in keys)
                _renderCache.Remove(k);

            // Also clear the per-slot dirty-check for any slot this button occupies,
            // so the next Render call unconditionally writes fresh pixels.
            var slots = _lastWrittenKey
                .Where(kv => kv.Value.StartsWith(prefix))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var s in slots)
                _lastWrittenKey.Remove(s);
        }
    }

    /// <summary>Blank a slot and clear its dirty-check entry.</summary>
    public void ClearSlot(int slot)
    {
        _hw.ClearSlot(slot);
        lock (_lock) _lastWrittenKey.Remove(slot);
    }

    /// <summary>Blank all slots and reset dirty-check state.</summary>
    public void ClearAll()
    {
        _hw.ClearAll();
        lock (_lock) _lastWrittenKey.Clear();
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private static string MakeCacheKey(ButtonState state, bool isGreyed) =>
        $"{state.ClientId}:{state.ButtonId}:{state.Label ?? ""}:{state.ImageHash}:{isGreyed}";

    private static KeyBitmap Produce(ButtonState state, bool isGreyed)
    {
        bool hasImage = state.ImageData is { Length: > 0 };
        bool hasLabel = !string.IsNullOrEmpty(state.Label);

        if (isGreyed)
            return hasImage
                ? TextRenderer.RenderImageGrey(state.ImageData!)
                : TextRenderer.RenderGrey(state.Label);

        if (hasImage && hasLabel)
            return TextRenderer.RenderComposed(state.ImageData!, state.Label!);

        if (hasImage)
            return TextRenderer.RenderImage(state.ImageData!);

        return TextRenderer.Render(state.Label ?? state.ButtonId);
    }
}
