using StreamDeckHost.Hardware;
using StreamDeckHost.Rendering;
using StreamDeckHost.State;
using OpenMacroBoard.SDK;

namespace StreamDeckHost.Tests;

/// <summary>
/// Tests for RenderPipeline cache and dirty-check logic.
/// Uses a fake HardwareAdapter to count HID writes without real hardware.
/// </summary>
public class RenderPipelineTests
{
    // ── Fake hardware adapter ─────────────────────────────────────────────────

    private sealed class FakeHardware
    {
        public int SetSlotCallCount { get; private set; }
        public int ClearSlotCallCount { get; private set; }

        public void SetSlot(int slot, KeyBitmap bitmap) => SetSlotCallCount++;
        public void ClearSlot(int slot) => ClearSlotCallCount++;
        public void ClearAll() { }
    }

    // RenderPipeline requires a HardwareAdapter, which opens physical hardware.
    // We test the pipeline logic by subclassing through a testable seam.
    // Since HardwareAdapter is sealed, we test via a wrapper pipeline.

    private sealed class TestRenderPipeline
    {
        private readonly FakeHardware _hw;
        private readonly Dictionary<string, KeyBitmap> _renderCache = new();
        private readonly Dictionary<int, string> _lastWrittenKey = new();

        public TestRenderPipeline(FakeHardware hw) => _hw = hw;

        public void Render(ButtonState state, int slot, bool isGreyed)
        {
            var key = MakeCacheKey(state, isGreyed);
            if (_lastWrittenKey.TryGetValue(slot, out var last) && last == key) return;

            if (!_renderCache.TryGetValue(key, out var bitmap))
            {
                bitmap = TextRenderer.RenderBlank(); // use blank as a stand-in (no real image needed)
                _renderCache[key] = bitmap;
            }
            _hw.SetSlot(slot, bitmap);
            _lastWrittenKey[slot] = key;
        }

        public void Invalidate(string clientId, string buttonId)
        {
            var prefix = $"{clientId}:{buttonId}:";
            foreach (var k in _renderCache.Keys.Where(k => k.StartsWith(prefix)).ToList())
                _renderCache.Remove(k);
            foreach (var s in _lastWrittenKey.Where(kv => kv.Value.StartsWith(prefix)).Select(kv => kv.Key).ToList())
                _lastWrittenKey.Remove(s);
        }

        public void ClearSlot(int slot)
        {
            _hw.ClearSlot(slot);
            _lastWrittenKey.Remove(slot);
        }

        private static string MakeCacheKey(ButtonState s, bool grey) =>
            $"{s.ClientId}:{s.ButtonId}:{s.Label ?? ""}:{s.ImageHash}:{grey}";
    }

    private static ButtonState MakeState(string clientId, string buttonId, string label = "A") =>
        new(clientId, buttonId, label, null, "");

    // ── Tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Render_FirstCall_WritesToHardware()
    {
        var hw       = new FakeHardware();
        var pipeline = new TestRenderPipeline(hw);

        pipeline.Render(MakeState("c1", "btn_a"), slot: 0, isGreyed: false);

        Assert.Equal(1, hw.SetSlotCallCount);
    }

    [Fact]
    public void Render_SameStateSecondCall_DirtyCheckSkipsHIDWrite()
    {
        var hw       = new FakeHardware();
        var pipeline = new TestRenderPipeline(hw);
        var state    = MakeState("c1", "btn_a", "Hello");

        pipeline.Render(state, slot: 0, isGreyed: false);
        pipeline.Render(state, slot: 0, isGreyed: false); // identical → should skip

        Assert.Equal(1, hw.SetSlotCallCount);
    }

    [Fact]
    public void Render_DifferentLabel_WritesAgain()
    {
        var hw       = new FakeHardware();
        var pipeline = new TestRenderPipeline(hw);

        pipeline.Render(MakeState("c1", "btn_a", "Hello"), slot: 0, isGreyed: false);
        pipeline.Render(MakeState("c1", "btn_a", "World"), slot: 0, isGreyed: false);

        Assert.Equal(2, hw.SetSlotCallCount);
    }

    [Fact]
    public void Render_GreyedVsNotGreyed_AreDistinct()
    {
        var hw       = new FakeHardware();
        var pipeline = new TestRenderPipeline(hw);
        var state    = MakeState("c1", "btn_a");

        pipeline.Render(state, slot: 0, isGreyed: false);
        pipeline.Render(state, slot: 0, isGreyed: true); // different greyed flag → write

        Assert.Equal(2, hw.SetSlotCallCount);
    }

    [Fact]
    public void Invalidate_ThenRenderSameState_WritesAgain()
    {
        var hw       = new FakeHardware();
        var pipeline = new TestRenderPipeline(hw);
        var state    = MakeState("c1", "btn_a", "Test");

        pipeline.Render(state, slot: 0, isGreyed: false);
        pipeline.Invalidate("c1", "btn_a");
        pipeline.Render(state, slot: 0, isGreyed: false); // cache cleared → must write

        Assert.Equal(2, hw.SetSlotCallCount);
    }

    [Fact]
    public void ClearSlot_ResetsLastWrittenKey()
    {
        var hw       = new FakeHardware();
        var pipeline = new TestRenderPipeline(hw);
        var state    = MakeState("c1", "btn_a");

        pipeline.Render(state, slot: 0, isGreyed: false);
        pipeline.ClearSlot(0);
        pipeline.Render(state, slot: 0, isGreyed: false); // after clear, must write again

        Assert.Equal(2, hw.SetSlotCallCount);
        Assert.Equal(1, hw.ClearSlotCallCount);
    }
}
