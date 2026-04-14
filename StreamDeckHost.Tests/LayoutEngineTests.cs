using StreamDeckHost.Layout;
using StreamDeckHost.Persistence;
using StreamDeckHost.Persistence.Models;
using StreamDeckHost.State;

namespace StreamDeckHost.Tests;

public class LayoutEngineTests : IDisposable
{
    private readonly string _dir;
    private readonly PersistenceManager _persistence;
    private readonly StateStore _state;
    private readonly LayoutEngine _layout;

    public LayoutEngineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"sdhost_layout_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _persistence = new PersistenceManager(_dir);
        _state       = new StateStore();
        _layout      = new LayoutEngine(_persistence, _state);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void AssignSlots_FreshClient_AssignsSequentially()
    {
        var manifest = new LayoutManifest();
        var buttons  = new[] { ("btn_a", (int?)null), ("btn_b", (int?)null), ("btn_c", (int?)null) };

        var result = _layout.AssignSlots("c1", buttons, manifest);

        Assert.Equal(3, result.Count);
        Assert.Equal(0, result[0].Slot);
        Assert.Equal(1, result[1].Slot);
        Assert.Equal(2, result[2].Slot);
        Assert.All(result, a => Assert.Equal("c1", a.ClientId));
    }

    [Fact]
    public void AssignSlots_RespectsManifestHint()
    {
        var manifest = new LayoutManifest
        {
            Assignments = new List<ManifestEntry>
            {
                new() { ClientId = "c1", ButtonId = "btn_a", Slot = 5 },
            }
        };
        var buttons = new[] { ("btn_a", (int?)null) };

        var result = _layout.AssignSlots("c1", buttons, manifest);

        Assert.Equal(5, result[0].Slot);
    }

    [Fact]
    public void AssignSlots_ManifestHintOccupied_FallsBackToSequential()
    {
        // Pre-occupy slot 5 with another client.
        _state.SetSlot(new SlotAssignment("c2", "btn_x", 5));

        var manifest = new LayoutManifest
        {
            Assignments = new List<ManifestEntry>
            {
                new() { ClientId = "c1", ButtonId = "btn_a", Slot = 5 },
            }
        };
        var buttons = new[] { ("btn_a", (int?)null) };

        var result = _layout.AssignSlots("c1", buttons, manifest);

        // Slot 5 is taken; should get the next free slot (6).
        Assert.NotEqual(5, result[0].Slot);
    }

    [Fact]
    public void AssignSlots_WritesManifest()
    {
        var manifest = new LayoutManifest();
        var buttons  = new[] { ("btn_a", (int?)null) };

        _layout.AssignSlots("c1", buttons, manifest);

        var saved = _persistence.LoadLayoutManifest();
        Assert.Contains(saved.Assignments, e => e.ClientId == "c1" && e.ButtonId == "btn_a");
    }

    [Fact]
    public void ResetIfEmpty_ResetsWhenNoClients()
    {
        var manifest = new LayoutManifest();
        _layout.AssignSlots("c1", new[] { ("btn_a", (int?)null) }, manifest);
        _state.RemoveClient("c1");

        // After removing c1, ClientCount is 0, so reset should bring _nextSlot back to 0.
        _layout.ResetIfEmpty();

        // Assign fresh — should start from slot 0 again.
        var result = _layout.AssignSlots("c2", new[] { ("btn_x", (int?)null) }, new LayoutManifest());
        Assert.Equal(0, result[0].Slot);
    }
}
