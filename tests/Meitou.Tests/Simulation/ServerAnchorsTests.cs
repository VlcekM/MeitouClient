using System.Numerics;
using System.Reflection;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// What a dedicated server keeps loaded and awake (docs/simulation.md "Server scaling", "Anchors, caps and sleepers"): the seats' cameras and their
/// leash, the host's own focus, the merged zone boxes of the human factions' characters, and the factions no seat plays going to sleep.
/// </summary>
public class ServerAnchorsTests
{
    #region Cameras

    /// <summary>
    /// The field production keeps the camera focus in (research costs follow it).
    /// </summary>
    static readonly FieldInfo ProductionFocusField = typeof(ProductionSystem).GetField("_focus", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("ProductionSystem._focus is gone: point this test at where production keeps its focus");

    /// <summary>
    /// How far inside or beyond the leash the camera of <see cref="A_seat_camera_loads_its_block_only_within_the_leash"/> is put.
    /// </summary>
    const float LeashMargin = 250;

    /// <summary>
    /// The block of 3 x 3 zones round the zone <paramref name="at"/> is in, as the original's camera block.
    /// </summary>
    static HashSet<ZoneCoordinate> BlockAround(Vector3 at)
    {
        var centre = WorldLayout.ZoneOf(at.X, at.Z);
        var block = new HashSet<ZoneCoordinate>();
        for (int x = centre.X - 1; x <= centre.X + 1; x++)
        {
            for (int y = centre.Y - 1; y <= centre.Y + 1; y++)
                block.Add(new ZoneCoordinate(x, y));
        }

        return block;
    }

    /// <summary>
    /// A clan seat's camera within <see cref="ServerScaling.CameraLeash"/> of its own faction's characters asks for the 3 x 3 block round it; one
    /// beyond the leash loads nothing: the zones asked for stay as they were. Catches a camera that loads anywhere, or one that never counts.
    /// </summary>
    [Theory]
    [InlineData(-LeashMargin, true)]
    [InlineData(LeashMargin, false)]
    public void A_seat_camera_loads_its_block_only_within_the_leash(float fromLeash, bool loads)
    {
        var (world, population, _, _) = ServerTown.Started(new ServerScaling());
        using var _ = world;
        var seat = ServerTown.JoinClan(world);
        world.RunTicks(2);
        var before = population.ActiveZones.ToHashSet();
        var camera = ServerTown.SquadPosition(world, seat) + new Vector3(world.Settings.Server!.CameraLeash + fromLeash, 0, 0);
        var block = BlockAround(camera);

        ServerTown.Give(world, new FocusCommand(camera) { Tick = world.Tick, Seat = seat.Id });
        world.RunTicks(2);

        Assert.False(block.IsSubsetOf(before), "the block must not be loaded already, or the case proves nothing");
        if (loads) Assert.True(block.IsSubsetOf(population.ActiveZones));
        else Assert.True(before.SetEquals(population.ActiveZones));
    }

    /// <summary>
    /// Where production last was told the camera looks (null: never); it has no public reader, so the test reads its field.
    /// </summary>
    static Vector3? ProductionFocus(SimWorld world) => (Vector3?)ProductionFocusField.GetValue(world.SystemOf<ProductionSystem>());

    /// <summary>
    /// On a server another seat's <see cref="FocusCommand"/> moves neither the population's <see cref="PopulationSystem.Focus"/> nor production's
    /// focus: both are the host's (seat 0's). In a single player's world the last focus wins, as before (the control row).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_seats_focus_does_not_move_the_hosts_on_a_server(bool server)
    {
        var (world, population, _, _) = ServerTown.Started(server ? new ServerScaling() : null);
        using var _ = world;
        var seat = ServerTown.JoinClan(world);
        var host = new Vector3(1000, 300, 2000);
        var other = host + new Vector3(3000, 0, 0);

        ServerTown.Give(world, new FocusCommand(host) { Tick = world.Tick });
        ServerTown.Give(world, new FocusCommand(other) { Tick = world.Tick, Seat = seat.Id });

        var expected = server ? host : other;
        Assert.Equal(expected, population.Focus);
        Assert.Equal(expected, ProductionFocus(world));
    }

    #endregion

    #region Zone anchors

    /// <summary>
    /// Points that stand in clusters (several characters in one place), on the edges of a zone's box (one unit either side of the box reaching the
    /// next zone), out near the edge of the world, and on a grid across four zones whose boxes reach one zone or two in each direction.
    /// </summary>
    static List<Vector3> AnchorPoints()
    {
        var random = new Random(7);
        var points = new List<Vector3>();
        for (int cluster = 0; cluster < 12; cluster++)
        {
            var centre = new Vector3(random.Next(-20000, 20000), 300, random.Next(-20000, 20000));
            for (int member = 0; member < 4; member++)
                points.Add(centre + new Vector3(random.Next(-8, 8), 0, random.Next(-8, 8)));
        }

        float edge = WorldLayout.ZoneSize - ZoneActivation.Box;
        points.AddRange([new(edge - 1, 300, 100), new(edge, 300, 100), new(edge + 1, 300, 100), new(100, 300, -edge), new(100, 300, -edge - 1),
            new(-100, 300, edge - 1), new(WorldLayout.HalfWorldSize - 50, 300, -WorldLayout.HalfWorldSize + 50)]);

        for (float x = -500; x <= 5300; x += 400)
        {
            for (float z = -500; z <= 5300; z += 400)
                points.Add(new Vector3(x, 300, z));
        }

        return points;
    }

    /// <summary>
    /// <see cref="ZoneAnchors.AskAround"/> over every character's position adds the zones asking for each alone would (<see cref="ZoneActivation"/>),
    /// at ring 0 and with fast zone hopping's ring 1, and works out each distinct area once, in a second round as in the first. Catches a merge that
    /// drops a zone, keys two areas as one, or keeps its areas from one round to the next.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Merged_boxes_give_the_zones_asking_for_each_character_would(int ring)
    {
        var points = AnchorPoints();
        var expected = new HashSet<ZoneCoordinate>();
        foreach (var p in points) ZoneActivation.AddZonesAround(p, ring, expected);
        int areas = points.Select(ZoneActivation.AreaAround).Distinct().Count();
        var anchors = new ZoneAnchors();

        for (int round = 0; round < 2; round++)
        {
            var merged = new HashSet<ZoneCoordinate>();
            anchors.BeginAsk();
            foreach (var p in points) anchors.AskAround(p, ring, merged);

            Assert.True(expected.SetEquals(merged), $"round {round}");
            Assert.Equal(areas, anchors.AreaCount);
        }

        Assert.True(areas < points.Count, "the points must share areas, or nothing is merged");
    }

    #endregion

    #region Sleepers

    /// <summary>
    /// The id the mod that put a squad to sleep goes by.
    /// </summary>
    const string ModOwner = "mod:test-sleeper";

    /// <summary>
    /// The ticks between the population's checks, which is when a faction is found to have no seat (the game's own 15).
    /// </summary>
    const int PopulationCheckTicks = 15;

    /// <summary>
    /// A server world that puts a faction no seat plays to sleep after 5 game seconds, with a clan founded from two of the player's characters that
    /// no seat plays (a loaded clan nobody has taken up again), and one more squad of the clan that a mod put to sleep.
    /// </summary>
    static (SimWorld World, PlayerFaction Clan, Squad ModSquad, int After) UnseatedClan()
    {
        var server = new ServerScaling { OfflineSleepSeconds = 5 };
        var (world, population, data, squad) = ServerTown.Started(server, parts: StandardParts.Player, checkEvery: PopulationCheckTicks);
        var moved = squad.Members.Skip(squad.Members.Count - 2).ToList();
        world.Players.Mode = PlayerMode.FreeClans;
        ServerTown.Give(world, new FoundClanCommand(ServerTown.ClanId, "Test Clan", moved) { Tick = world.Tick });

        var clan = world.Players.Of(data.Relations.IndexOf(ServerTown.ClanId))!;
        var sleeper = SquadManagement.NewSquad(world, clan, data.Db, world.Characters.Next[moved[0].Slot].Position, "Mod sleepers");
        sleeper.Dormant = true;
        sleeper.DormantOwner = ModOwner;
        int after = (int)Math.Ceiling(world.Settings.Server!.OfflineSleepSeconds / world.TickSeconds);

        return (world, clan, sleeper, after);
    }

    /// <summary>
    /// The squads of <paramref name="faction"/> the server's sleep touches: all but the mod's.
    /// </summary>
    static List<Squad> OwnSquads(SimWorld world, PlayerFaction faction, Squad modSquad) =>
        [.. world.Squads.All.Where(s => s.Faction == faction.Index && s != modSquad)];

    /// <summary>
    /// A faction no seat plays stays awake for <see cref="ServerScaling.OfflineSleepSeconds"/>, then each of its squads is <see
    /// cref="Squad.Dormant"/> under the server's owner; the host's faction, which a seat plays, is never put to sleep. Catches a sleep that comes
    /// too soon or late, one that misses a squad, or one that reaches a seated faction.
    /// </summary>
    [Fact]
    public void An_unseated_clan_goes_to_sleep_after_the_offline_seconds()
    {
        var (world, clan, modSquad, after) = UnseatedClan();
        using var _ = world;
        var squads = OwnSquads(world, clan, modSquad);
        var host = world.Players.Factions[0];

        world.RunTicks(after - 20);

        Assert.NotEmpty(squads);
        Assert.All(squads, s => Assert.False(s.Dormant));

        world.RunTicks(20 + 2 * PopulationCheckTicks);

        Assert.All(squads, s => Assert.Equal((true, OfflineSleepers.Owner), (s.Dormant, s.DormantOwner)));
        Assert.All(world.Squads.All.Where(s => s.Faction == host.Index), s => Assert.False(s.Dormant));
    }

    /// <summary>
    /// A seat joining the sleeping clan (<see cref="SeatJoinCommand"/> by its id) wakes its squads in the tick of the join, between two population
    /// checks, and clears the server's owner. Catches a join that seats the clan but leaves its squads asleep until the next check.
    /// </summary>
    [Fact]
    public void A_seat_joining_a_sleeping_clan_wakes_it()
    {
        var (world, clan, modSquad, after) = UnseatedClan();
        using var _ = world;
        var squads = OwnSquads(world, clan, modSquad);
        world.RunTicks(after + 2 * PopulationCheckTicks);
        Assert.All(squads, s => Assert.True(s.Dormant));

        // between two checks, so that the wake is the join's own and not the next check's
        while (world.Tick % PopulationCheckTicks != PopulationCheckTicks / 3) world.RunTick();

        world.Commands.Enqueue(new SeatJoinCommand(ServerTown.ClanId, "Joiners", "Test start") { Tick = world.Tick });
        world.RunTicks(1);

        Assert.Equal(1, world.Players.SeatsOf(clan));
        Assert.All(squads, s => Assert.Equal((false, (string?)null), (s.Dormant, s.DormantOwner)));
    }

    /// <summary>
    /// A squad a mod put to sleep is left as the mod made it, through the clan's sleep and its wake. Catches a sleeper that adopts the mod's squad
    /// and wakes it, or one that takes its owner.
    /// </summary>
    [Fact]
    public void A_squad_a_mod_put_to_sleep_is_left_untouched()
    {
        var (world, clan, modSquad, after) = UnseatedClan();
        using var _ = world;

        world.RunTicks(after + 2 * PopulationCheckTicks);

        Assert.Equal((true, ModOwner), (modSquad.Dormant, modSquad.DormantOwner));

        world.Commands.Enqueue(new SeatJoinCommand(ServerTown.ClanId, "Joiners", "Test start") { Tick = world.Tick });
        world.RunTicks(2 * PopulationCheckTicks);

        Assert.Equal(1, world.Players.SeatsOf(clan));
        Assert.Equal((true, ModOwner), (modSquad.Dormant, modSquad.DormantOwner));
    }

    #endregion
}
