using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// A replica client rebuilds what the server shows its seat (docs/replication.md "Zone chunks and overlays").
/// </summary>
public class ReplicaEqualityTests
{
    /// <summary>
    /// Two seats on different factions, a tick at a time for 90 ticks: the replica each is fed (frames of a keyframe, then deltas, with a zone left and
    /// entered) equals the server's full snapshot for the seat (<see cref="ReplicationParts.FullFor"/>) in the characters of the zones it holds and
    /// every world member, within the quantisation. A character that sneaks is in no zone: the second seat has no such character in its replica
    /// until a character of its faction spots it, then has it without the stealth tag; the first seat, its owner, has it throughout.
    /// </summary>
    [Fact]
    public void A_replica_equals_the_servers_snapshot_of_its_seat_across_zone_changes_and_stealth()
    {
        using var scene = new ReplicaScene();
        var clients = new[] { new FakeClient(scene.First), new FakeClient(scene.Second) };
        var sneaker = scene.Sneaker;
        var views = clients.ToDictionary(static c => c, c => c.ViewOf(scene.World));
        bool hiddenFromSecond = false, spotted = false;

        for (int tick = 1; tick <= 90; tick++)
        {
            scene.Perform(tick);
            var send = scene.Tick();

            foreach (var client in clients)
            {
                views[client] = client.ViewOf(scene.World);
                client.Receive(send, views[client]);
                AssertEqualsServer(scene, client, views[client], sneaker, tick);
            }

            if (tick is >= 10 and < 30) hiddenFromSecond |= Sees(clients[1], sneaker) is false;
            if (ReplicaScene.IsSpotted(tick)) spotted |= Sees(clients[1], sneaker) is true;
        }

        Assert.True(hiddenFromSecond, "the second seat saw the sneaker before anybody of its faction spotted it");
        Assert.True(spotted, "the second seat never saw the sneaker once its looker spotted it");
    }

    /// <summary>
    /// Whether the client's replica holds the character (null before it has a snapshot).
    /// </summary>
    static bool? Sees(FakeClient client, CharacterId id) => client.Replica.Current?.Characters.Any(c => c.Id == id);

    /// <summary>
    /// The replica's snapshot equals the server's for the seat: the same characters (those of the zones in view and the sneakers the seat may see), each
    /// equal member by member, and the same world members.
    /// </summary>
    static void AssertEqualsServer(ReplicaScene scene, FakeClient client, HashSet<int> view, CharacterId sneaker, int tick)
    {
        var full = scene.World.PublishedParts.FullFor(client.Seat);
        var current = client.Replica.Current!;
        var expected = full.Characters.Where(c => Expected(scene, client, view, c, sneaker)).ToList();
        var held = current.Characters.ToDictionary(static c => c.Id);
        string where = $"seat {client.Seat.Id} tick {tick}";

        Assert.Equal(current.Tick, scene.World.Tick);
        Assert.True(held.Count == expected.Count, $"{where}: {held.Count} characters held, {expected.Count} expected");

        foreach (var server in expected)
        {
            Assert.True(held.TryGetValue(server.Id, out var replica), $"{where}: {server.Id} is missing");
            var mirror = Seen(scene, client, server, sneaker, tick);
            string? different = SnapshotCompare.FirstDifference(mirror, replica!);
            Assert.True(different is null, $"{where}: {server.Id} differs in {different}");
        }

        var spatial = SpatialMembers.All.Select(static s => s.Member.Name).ToArray();
        Assert.Empty(SnapshotCompare.WorldDifferences(full, current, spatial));
        Assert.Empty(SpatialDifferences(scene.World.PublishedParts, client, view, full, current));
    }

    /// <summary>
    /// The names of the spatial members whose elements the replica holds differently from what the seat's view has of the server's: the elements in the
    /// zones of the view, and of the machines also the ones of the faction's and its allies' buildings and the seat's shown ones. A zone chunk holds its
    /// own elements, so the order is the zones' and the lists are compared as sets of what the elements say.
    /// </summary>
    static List<string> SpatialDifferences(ReplicationParts parts, FakeClient client, HashSet<int> view, WorldSnapshot full, WorldSnapshot replica)
    {
        var friendly = parts.FactionOf(client.Seat.Faction).Machines.Select(static m => m.Site).ToHashSet();
        var shown = parts.SeatOf(client.Seat).ShownMachines.ToHashSet();
        var neutral = parts.MachineSites.ToHashSet();
        var different = new List<string>();

        foreach (var spatial in SpatialMembers.All)
        {
            bool Held(object e) => view.Contains(spatial.ZoneOf(parts, e)) || (spatial.Member == WorldMembers.Machines && IsMachineWanted(e, friendly, shown, neutral));

            var expected = spatial.Member.Shape!.Split(spatial.Member.Get(full)).Where(Held).Select(SnapshotCompare.Dump).Order(StringComparer.Ordinal);
            var held = spatial.Member.Shape.Split(spatial.Member.Get(replica)).Select(SnapshotCompare.Dump).Order(StringComparer.Ordinal);
            if (!expected.SequenceEqual(held)) different.Add(spatial.Member.Name);
        }

        return different;
    }

    /// <summary>
    /// Whether a machine is one the replica holds wherever it stands: a friendly building's, a shown one, or one past the server's list.
    /// </summary>
    static bool IsMachineWanted(object machine, HashSet<string> friendly, HashSet<string> shown, HashSet<string> neutral)
    {
        string site = ((Meitou.Simulation.Production.MachineSnapshot)machine).Site;
        return friendly.Contains(site) || shown.Contains(site) || !neutral.Contains(site);
    }

    /// <summary>
    /// Whether the seat's replica holds the character: it is in a zone of the view by the server's position (a sneaker is in no zone), or it is a
    /// sneaker the seat's faction may see: its own, or the rival's once a character of that faction has detected it.
    /// </summary>
    static bool Expected(ReplicaScene scene, FakeClient client, HashSet<int> view, CharacterSnapshot c, CharacterId sneaker)
    {
        if (c.Stealth is null) return view.Contains(ZoneKeys.KeyAt(c.Position.X, c.Position.Z));

        return c.Id == sneaker && (client.Seat == scene.First || scene.SecondDetects());
    }

    /// <summary>
    /// The server's character as the seat's replica is to show it: a sneaker spotted by a faction not its own has no stealth tag, light or watchers.
    /// </summary>
    static CharacterSnapshot Seen(ReplicaScene scene, FakeClient client, CharacterSnapshot server, CharacterId sneaker, int tick)
    {
        if (server.Id != sneaker || client.Seat == scene.First || server.Stealth is null) return server;

        var stripped = server.Copy();
        stripped.Stealth = null;
        stripped.Light = 1;
        stripped.Watchers = [];
        return stripped;
    }
}
