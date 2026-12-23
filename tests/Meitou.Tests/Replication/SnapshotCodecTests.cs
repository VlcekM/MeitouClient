using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// The payloads of a server send read back (docs/replication.md "Zone chunks and overlays"): what is decoded from a stream's keyframe, and from its
/// deltas over many sends, is what the server holds.
/// </summary>
public class SnapshotCodecTests
{
    /// <summary>
    /// A chain of deltas and a keyframe made at each send of a server with two clans (characters teleported across zones, a sneaker spotted, a selection)
    /// read back to the same data, which is the server's: the public characters of every zone (without the sneaker), the global members, each
    /// faction's overlay (its members, its relation row, the characters it singles out, the sneakers it may see) and each seat's.
    /// </summary>
    [Fact]
    public void Zone_chunks_overlays_and_the_global_part_read_back_as_the_server_holds_them_through_deltas_and_keyframes()
    {
        using var scene = new ReplicaScene();
        var seats = new[] { scene.First, scene.Second };
        var chain = seats.ToDictionary(static s => s.Id, static _ => new StreamDecoder());
        bool zonesChanged = false;

        for (int tick = 1; tick <= 90; tick++)
        {
            scene.Perform(tick);
            var send = scene.Tick();
            var parts = scene.World.PublishedParts;
            zonesChanged |= send.Zones.Any(z => !send.ZoneDelta(z).IsEmpty && !send.ZoneDelta(z).Span.SequenceEqual(send.ZoneKeyframe(z).Span));

            foreach (var seat in seats)
            {
                var whole = new StreamDecoder();
                Feed(whole, send, seat, keyframes: true);
                Feed(chain[seat.Id], send, seat, keyframes: tick == 1);

                string where = $"seat {seat.Id} tick {tick}";
                AssertZones(parts, whole, where + " keyframes");
                AssertZones(parts, chain[seat.Id], where + " deltas");
                AssertOverlays(scene, parts, seat, whole, tick, where + " keyframes");
                AssertOverlays(scene, parts, seat, chain[seat.Id], tick, where + " deltas");
            }
        }

        Assert.True(zonesChanged, "no zone's delta differed from its keyframe: the script moved nothing");
        AssertQuietSetCostsNothing(scene);
    }

    /// <summary>
    /// A character set whose characters did not change makes an empty delta however it is made again, and a change to one character is the only record
    /// of the next: the quiet crowd costs no bytes.
    /// </summary>
    static void AssertQuietSetCostsNothing(ReplicaScene scene)
    {
        var characters = scene.World.PublishedParts.Characters.Select(static c => c.Copy()).ToList();
        var tables = new WireTables();

        var before = CharSetEncoder.Encode(PublicUnits.Table, tables, characters);
        var again = CharSetEncoder.Encode(PublicUnits.Table, tables, characters.Select(static c => c.Copy()).ToList());
        Assert.True(CharSetCodec.WriteDelta(before, again).Length == 0, "a crowd that did not change has a delta");

        var next = characters.Select(static c => c.Copy()).ToList();
        next[1].Task = Meitou.Simulation.Movement.CharacterTask.Attack;
        var changed = CharSetEncoder.Encode(PublicUnits.Table, tables, next);
        var held = new Dictionary<CharacterId, CharacterSnapshot>();
        var reader = new WireReader();
        reader.Reset(CharSetCodec.WriteKeyframe(before));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);
        var untouched = held.ToDictionary(static p => p.Key, static p => p.Value);

        reader.Reset(CharSetCodec.WriteDelta(before, changed));
        CharSetCodec.Apply(reader, PublicUnits.Table, tables, held);

        Assert.Equal(characters.Count, held.Count);
        Assert.Equal(1, held.Count(p => !ReferenceEquals(p.Value, untouched[p.Key])));
        Assert.Equal(Meitou.Simulation.Movement.CharacterTask.Attack, held[characters[1].Id].Task);
    }

    /// <summary>
    /// Reads the send's streams for a seat into <paramref name="decoder"/>: whole when <paramref name="keyframes"/>, else as deltas.
    /// </summary>
    static void Feed(StreamDecoder decoder, ReplicationSend send, Meitou.Simulation.Player.PlayerSeat seat, bool keyframes)
    {
        Overlay(keyframes ? send.GlobalKeyframe() : send.Global(), decoder.Global);
        Overlay(keyframes ? send.FactionKeyframe(seat.Faction.Index) : send.Faction(seat.Faction.Index), payload => decoder.Faction(payload, keyframes));
        Overlay(keyframes ? send.SeatKeyframe(seat.Id) : send.Seat(seat.Id), payload => decoder.Seat(payload, keyframes));

        foreach (int zone in send.Zones)
        {
            var payload = keyframes ? send.ZoneKeyframe(zone) : send.ZoneDelta(zone);
            if (!payload.IsEmpty) decoder.Zone(zone, payload, keyframes);
        }

        if (keyframes) return;

        foreach (int zone in decoder.Zones.Keys.Where(z => !send.Zones.Contains(z)).ToList()) decoder.Zones.Remove(zone);
    }

    /// <summary>
    /// Reads an overlay payload unless it is empty (nothing changed).
    /// </summary>
    static void Overlay(ReadOnlyMemory<byte> payload, Action<ReadOnlyMemory<byte>> read)
    {
        if (!payload.IsEmpty) read(payload);
    }

    /// <summary>
    /// The decoded zones hold the server's public characters of every zone, the sneakers excluded.
    /// </summary>
    static void AssertZones(ReplicationParts parts, StreamDecoder decoder, string where)
    {
        var expected = parts.ByZone.ToDictionary(static z => ZoneKeys.KeyOf(z.Key),
            static z => z.Value.Where(static c => c.Stealth is null).ToDictionary(static c => c.Id));

        foreach (var (zone, characters) in expected.Where(static z => z.Value.Count > 0))
        {
            Assert.True(decoder.Zones.TryGetValue(zone, out var held), $"{where}: zone {zone} is missing");
            Assert.True(held!.Count == characters.Count, $"{where}: zone {zone} holds {held.Count} characters, expected {characters.Count}");

            foreach (var (id, server) in characters)
            {
                Assert.True(held.TryGetValue(id, out var read), $"{where}: {id} is missing from zone {zone}");
                Assert.True(SnapshotCompare.FirstDifference(server.CloneNeutral(), read!) is null,
                    $"{where}: {id} differs in {SnapshotCompare.FirstDifference(server.CloneNeutral(), read!)}");
            }
        }

        Assert.All(decoder.Zones.Where(z => !expected.ContainsKey(z.Key) || expected[z.Key].Count == 0), z => Assert.Empty(z.Value));
    }

    /// <summary>
    /// The decoded global members and the seat's and its faction's overlays are the server's.
    /// </summary>
    static void AssertOverlays(ReplicaScene scene, ReplicationParts parts, Meitou.Simulation.Player.PlayerSeat seat, StreamDecoder decoder, int tick,
        string where)
    {
        var faction = parts.FactionOf(seat.Faction);
        var part = parts.SeatOf(seat);

        AssertMembers(SpatialMembers.Global, parts.Snapshot, decoder, where + " global");
        AssertSpatial(parts, decoder, where + " zones");
        AssertMembers(WorldMembers.Faction, faction.Views, decoder, where + " faction");
        AssertMembers(WorldMembers.Seat, part.Views, decoder, where + " seat");
        Assert.Equal(faction.HostileRow, decoder.Hostile!.Value.Row);
        Assert.Equal(faction.HostileToAll, decoder.Hostile.Value.HostileToAll);
        Assert.Equal(part.KoAttacker, decoder.KnockOut);
        AssertHolders(faction.Characters, decoder.FactionCharacters, OverlayUnits.Faction, where + " faction characters");
        AssertHolders(part.Characters, decoder.SeatCharacters, OverlayUnits.Seat, where + " seat characters");
        AssertHolders(parts.DetailsOf(seat.Faction), decoder.FactionDetails, OverlayUnits.Details, where + " faction details");
        AssertSneaker(scene, seat, decoder, tick, where);
    }

    /// <summary>
    /// The elements of each spatial member the zones hold, all zones together, are the server's (in some order: a zone chunk holds its own).
    /// </summary>
    static void AssertSpatial(ReplicationParts parts, StreamDecoder decoder, string where)
    {
        foreach (var spatial in SpatialMembers.All)
        {
            var server = spatial.Source(parts);
            var held = decoder.Items.Values.SelectMany(i => i.Held[spatial.Ordinal] ?? []).ToList();
            var expected = spatial.Member.Shape!.Split(server).Select(SnapshotCompare.Dump).Order(StringComparer.Ordinal);

            Assert.True(expected.SequenceEqual(held.Select(SnapshotCompare.Dump).Order(StringComparer.Ordinal)), $"{where}: member {spatial.Member.Name} differs");
        }
    }

    /// <summary>
    /// Each of the members decoded is the snapshot's.
    /// </summary>
    static void AssertMembers(IReadOnlyList<WorldMember> members, WorldSnapshot server, StreamDecoder decoder, string where)
    {
        foreach (var member in members)
        {
            bool same = SnapshotCompare.Dump(member.Get(server)) == SnapshotCompare.Dump(decoder.Values[member.Index]);
            Assert.True(same, $"{where}: member {member.Name} differs");
        }
    }

    /// <summary>
    /// The overlay characters held are exactly the server's, equal in the members of the units.
    /// </summary>
    static void AssertHolders(IReadOnlyList<CharacterSnapshot> server, Dictionary<CharacterId, CharacterSnapshot> held, UnitTable table, string where)
    {
        Assert.True(server.Count == held.Count, $"{where}: {held.Count} held, {server.Count} expected");

        foreach (var c in server)
        {
            Assert.True(held.TryGetValue(c.Id, out var read), $"{where}: {c.Id} is missing");
            var different = SnapshotCompare.SentMembers(typeof(CharacterSnapshot)).Where(p => table.Members.Contains(p.Name))
                .FirstOrDefault(p => SnapshotCompare.Dump(p.GetValue(c)) != SnapshotCompare.Dump(p.GetValue(read)));
            Assert.True(different is null, $"{where}: {c.Id} differs in {different?.Name}");
        }
    }

    /// <summary>
    /// Once sneaking, the sneaker is in no zone chunk and in the revealed set of its own faction, and of the other while a character of that
    /// faction has it detected (<see cref="ReplicaScene.SecondDetects"/>), then without the tag.
    /// </summary>
    static void AssertSneaker(ReplicaScene scene, Meitou.Simulation.Player.PlayerSeat seat, StreamDecoder decoder, int tick, string where)
    {
        bool sneaking = tick >= 10;
        bool own = seat == scene.First;
        bool shown = sneaking && (own || scene.SecondDetects());

        bool revealed = decoder.Revealed.ContainsKey(scene.Sneaker);
        Assert.True(revealed == shown, $"{where}: the sneaker is {(shown ? "missing from" : "in")} the revealed characters");
        bool inZone = decoder.Zones.Values.Any(z => z.ContainsKey(scene.Sneaker));
        Assert.True(inZone == !sneaking, $"{where}: the sneaker is {(inZone ? "in" : "missing from")} a zone chunk");

        if (shown) Assert.Equal(own, decoder.Revealed[scene.Sneaker].Stealth is not null);
    }
}
