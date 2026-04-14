using StreamDeckHost.State;

namespace StreamDeckHost.Tests;

public class StateStoreTests
{
    private static ButtonState MakeButton(string clientId, string buttonId, string? label = "Test") =>
        new(clientId, buttonId, label, null, "");

    [Fact]
    public void SetAndGet_RoundTrip()
    {
        var store = new StateStore();
        var btn   = MakeButton("c1", "btn_a", "Hello");
        store.SetButton(btn);

        var result = store.GetButton("c1", "btn_a");
        Assert.NotNull(result);
        Assert.Equal("Hello", result.Label);
    }

    [Fact]
    public void GetButton_Missing_ReturnsNull()
    {
        var store = new StateStore();
        Assert.Null(store.GetButton("c1", "nonexistent"));
    }

    [Fact]
    public void SetSlot_ThenGetSlotOwner()
    {
        var store = new StateStore();
        var assignment = new SlotAssignment("c1", "btn_a", 3);
        store.SetSlot(assignment);

        var owner = store.GetSlotOwner(3);
        Assert.NotNull(owner);
        Assert.Equal("c1", owner.ClientId);
        Assert.Equal("btn_a", owner.ButtonId);
    }

    [Fact]
    public void GetSlotOwner_Empty_ReturnsNull()
    {
        var store = new StateStore();
        Assert.Null(store.GetSlotOwner(99));
    }

    [Fact]
    public void RemoveClient_ClearsButtonsAndSlots()
    {
        var store = new StateStore();
        store.SetButton(MakeButton("c1", "btn_a"));
        store.SetButton(MakeButton("c1", "btn_b"));
        store.SetSlot(new SlotAssignment("c1", "btn_a", 0));
        store.SetSlot(new SlotAssignment("c1", "btn_b", 1));

        var clearedSlots = store.RemoveClient("c1");

        Assert.Equal(2, clearedSlots.Count);
        Assert.Contains(0, clearedSlots);
        Assert.Contains(1, clearedSlots);
        Assert.Null(store.GetButton("c1", "btn_a"));
        Assert.Null(store.GetSlotOwner(0));
    }

    [Fact]
    public void RemoveClient_Nonexistent_ReturnsEmpty()
    {
        var store = new StateStore();
        var result = store.RemoveClient("nobody");
        Assert.Empty(result);
    }

    [Fact]
    public void ClientCount_TracksCorrectly()
    {
        var store = new StateStore();
        Assert.Equal(0, store.ClientCount);

        store.SetSlot(new SlotAssignment("c1", "btn_a", 0));
        Assert.Equal(1, store.ClientCount);

        store.SetSlot(new SlotAssignment("c2", "btn_x", 1));
        Assert.Equal(2, store.ClientCount);

        store.RemoveClient("c1");
        Assert.Equal(1, store.ClientCount);
    }

    [Fact]
    public async Task ThreadSafety_ConcurrentSetAndGet()
    {
        var store = new StateStore();
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(() =>
        {
            try
            {
                var clientId  = $"c{i % 4}";
                var buttonId  = $"btn_{i}";
                store.SetButton(MakeButton(clientId, buttonId, $"label{i}"));
                store.SetSlot(new SlotAssignment(clientId, buttonId, i));
                _ = store.GetButton(clientId, buttonId);
                _ = store.GetSlotOwner(i);
            }
            catch (Exception ex) { exceptions.Add(ex); }
        })).ToArray();

        await Task.WhenAll(tasks);
        Assert.Empty(exceptions);
    }
}
