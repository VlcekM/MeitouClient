using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// Delayed private overlays must preserve the state the simulation captured.
/// </summary>
public class SnapshotCaptureTests
{
    /// <summary>
    /// A later seat transfer cannot move the old seat's selected details or pair its overlay with another encoded faction.
    /// </summary>
    [Fact]
    public void A_captured_seat_keeps_its_original_faction_until_the_next_publish()
    {
        using var scene = new ReplicaScene();
        scene.Perform(2);
        scene.World.RunTicks(1);

        var first = scene.First;
        var second = scene.Second;
        int original = first.Faction.Index;
        int other = second.Faction.Index;
        var selected = scene.Sneaker;
        var capture = ReplicationCapture.Take(scene.World, [first.Id, second.Id]);
        first.Faction = second.Faction;

        var send = ReplicationSend.Encode(capture, null, false, scene.World.ParallelFor);

        Assert.Contains(capture.DetailsOf(original), c => c.Id == selected);
        Assert.DoesNotContain(capture.DetailsOf(other), c => c.Id == selected);
        Assert.True(send.Holds(first.Id, original));
        Assert.True(send.Holds(second.Id, other));
        Assert.False(send.Holds(first.Id, other));
    }

    /// <summary>
    /// A faction can own one sneaker and spot a second. Only the owner sees private readings and uninvolved viewers see neither.
    /// </summary>
    [Fact]
    public void The_visibility_index_keeps_owners_and_spotters_separate()
    {
        var owned = new CharacterSnapshot { Id = new(1, 1), Stealth = StealthExposure.Unobserved };
        var spotted = new CharacterSnapshot
        {
            Id = new(2, 1),
            Stealth = StealthExposure.Detected,
            Light = 0.5f,
            Watchers = [new(default, StealthExposure.Detected)],
        };
        var masks = new StealthMasks([new(owned, [1], []), new(spotted, [2], [1, 3])]);

        var views = masks.RevealedTo(1);

        Assert.Equal(2, views.Count);
        Assert.Same(owned, views[0]);
        Assert.Equal(spotted.Id, views[1].Id);
        Assert.Null(views[1].Stealth);
        Assert.Equal(1f, views[1].Light);
        Assert.Empty(views[1].Watchers);
        Assert.Same(spotted, Assert.Single(masks.RevealedTo(2)));
        Assert.Same(views[1], Assert.Single(masks.RevealedTo(3)));
        Assert.Empty(masks.RevealedTo(4));
        Assert.Empty(masks.VisibleTo(4, [owned, spotted]));
    }

    /// <summary>
    /// A private copy replaces the common view in place. Other private characters keep slot order and unrelated factions reuse the common list.
    /// </summary>
    [Fact]
    public void Faction_copies_merge_once_and_keep_the_shared_wearers_unchanged()
    {
        var before = new CharacterSnapshot { Id = new(1, 1) };
        var shared = new CharacterSnapshot { Id = new(2, 1) };
        var replacement = new CharacterSnapshot { Id = shared.Id };
        var unchanged = new CharacterSnapshot { Id = new(3, 1) };
        var after = new CharacterSnapshot { Id = new(4, 1) };
        CharacterSnapshot[] wearers = [shared, unchanged];
        var faction = new FactionCharacters([before, replacement, after], wearers, 2);
        var stranger = new FactionCharacters([], wearers, 0);
        IReadOnlyList<CharacterSnapshot>? cached = null;
        IReadOnlyList<CharacterSnapshot>? common = null;

        var merged = faction.Resolve(ref cached);

        Assert.Equal([before, replacement, unchanged, after], merged);
        Assert.Same(merged, faction.Resolve(ref cached));
        Assert.Same(wearers, stranger.Resolve(ref common));
        Assert.Same(shared, wearers[0]);
    }
}
