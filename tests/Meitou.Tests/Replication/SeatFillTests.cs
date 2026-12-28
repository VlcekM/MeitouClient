using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// A capture fills a character once for each seat that requested it, with that seat's private state.
/// </summary>
public class SeatFillTests
{
    /// <summary>
    /// Slot order and duplicate requests must not cross the selection and inspection of two different seats.
    /// </summary>
    [Fact]
    public void Shared_slot_keeps_distinct_seat_views_and_rejects_stale_handles()
    {
        using var scene = new ReplicaScene();
        var shared = scene.Sneaker;
        var other = scene.Walker;
        var stale = scene.Looker with { Generation = scene.Looker.Generation + 1 };
        scene.First.Selection.Clear();
        scene.First.Selection.AddRange([other, shared]);
        scene.First.InventoryShown.Add(shared);
        scene.First.InventoryShown.Add(stale);
        scene.Second.Inspected = shared;

        var parts = scene.World.PublishedParts;
        parts.CountFactions([scene.First.Faction, scene.Second.Faction]);
        parts.PrepareSeats([scene.First, scene.Second]);

        var first = parts.SeatOf(scene.First).Characters;
        var second = parts.SeatOf(scene.Second).Characters;
        Assert.Equal(first.Select(c => c.Id.Slot).Distinct().Order(), first.Select(c => c.Id.Slot));
        Assert.DoesNotContain(first, c => c.Id.Slot == stale.Slot);
        Assert.Contains(first, c => c.Id == other && c.Selected);
        Assert.Contains(first, c => c.Id == shared && c.Selected && !c.Inspected);
        Assert.Contains(second, c => c.Id == shared && c.Inspected && !c.Selected);
    }

    /// <summary>
    /// A reused slot index starts empty even when the new batch asks in a different order or grows the slot table.
    /// </summary>
    [Fact]
    public void Slot_groups_discard_every_previous_destination()
    {
        var index = new SeatFillIndex();
        index.Begin(8);
        index.Add(7, 0, 0);
        index.Add(1, 0, 1);
        index.Add(7, 1, 0);
        Assert.Equal(2, index.Count);
        Assert.Equal([(0, 0), (1, 0)], index[0]);

        index.Begin(8);
        index.Add(1, 0, 0);
        Assert.Equal(1, index.Count);
        Assert.Equal((0, 0), Assert.Single(index[0]));

        index.Begin(16);
        index.Add(12, 0, 0);
        index.Add(1, 1, 0);
        Assert.Equal(2, index.Count);
        Assert.Equal((1, 0), Assert.Single(index[1]));
    }
}
