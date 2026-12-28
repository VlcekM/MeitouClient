using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement.GroupTravel;
using Meitou.Simulation.Navigation;
using static Meitou.Tests.Simulation.GroupTravelMap;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The player's groups on the move (docs/game/group-travel.md): one route for all, changed together; the way ahead tested; dead ends remembered;
/// slow members waited for; equal acceleration; nothing of it on a server.
/// </summary>
public class GroupTravelTests
{
    /// <summary>
    /// A wall across the way to <see cref="Goal"/>, nearly as long on both sides of the pack.
    /// </summary>
    static readonly GroupTravelMap Wall = new(1, 1, (1900, 1500, 1960, 2500));

    /// <summary>
    /// A wall whose one gap, straight ahead, is wide enough for people only.
    /// </summary>
    static readonly GroupTravelMap Gap = new(1, 1, (1900, 1200, 1960, 1988), (1900, 2012, 1960, 3400));

    /// <summary>
    /// One zone with nothing in the way.
    /// </summary>
    static readonly GroupTravelMap Open = new(1, 1);

    /// <summary>
    /// Straight ahead of the packs, behind the walls.
    /// </summary>
    static readonly Vector3 Goal = At(3000, 2000);

    /// <summary>
    /// Members in two files with <paramref name="z"/> in their middle.
    /// </summary>
    static List<Traveller> Pack(float x, float z, int count = 8) =>
        [.. Enumerable.Range(0, count).Select(i => new Traveller(At(x + i % 2 * 12, z + (i - (count - 1) / 2f) * 15)))];

    /// <summary>
    /// People and, last, a pack animal that takes long to speed up.
    /// </summary>
    static List<Traveller> WithAnimal(float footprint = 7) =>
        [.. Pack(800, 2000, 7), new Traveller(At(776, 2000), Footprint: footprint, Acceleration: 4)];

    /// <summary>
    /// The map loads again just after a pack before the middle of a wall set off, so everyone searches once more: each for itself they split up, a
    /// group goes round one end. Catches members who search on their own.
    /// </summary>
    [Fact]
    public void A_group_goes_round_a_wall_on_one_side()
    {
        Assert.Equal(2, SidesTaken(GroupTravelRig.Off));
        Assert.Equal(1, SidesTaken(new()));

        static int SidesTaken(GroupTravelRules rules)
        {
            using var rig = new GroupTravelRig(Wall, rules, Pack(800, 2000));
            rig.Order(Goal);
            rig.Run(8);
            rig.Change(Wall);
            Assert.True(rig.RunTo(Goal, 1200));
            return rig.Below(1930, 2000).Distinct().Count();
        }
    }

    /// <summary>
    /// The gap the group is heading for closes: everyone takes the same other way. Catches members who reroute on their own.
    /// </summary>
    [Fact]
    public void A_group_whose_way_closes_changes_its_route_together()
    {
        using var rig = new GroupTravelRig(new(1, 1, (1900, 1200, 1960, 1950), (1900, 2050, 1960, 2800)), new(), Pack(800, 2000));
        rig.Order(Goal);
        rig.Run(90);
        rig.Change(new(1, 1, (1900, 1200, 1960, 2800)));
        Assert.True(rig.RunTo(Goal, 1200));
        Assert.Single(rig.Below(1930, 2000).Distinct());
    }

    /// <summary>
    /// A member has a locked door to open first: it goes there although the group's route changes meanwhile, and comes along once the door is open.
    /// Catches a group that takes the member away from the door, or forgets it there.
    /// </summary>
    [Fact]
    public void A_member_opens_a_locked_door_before_it_goes_on()
    {
        using var rig = new GroupTravelRig(new(1, 1, (1900, 1200, 1960, 1950), (1900, 2050, 1960, 2800)), new(), Pack(800, 2000));
        rig.Order(Goal);
        rig.Run(30);
        var door = GroupTravelMap.At(700, 2300);
        rig.SendToDoor(0, door);
        rig.Run(60);
        rig.Change(new(1, 1, (1900, 1200, 1960, 2800)));
        rig.Run(60);
        Assert.InRange(Vector3.Distance(rig.Places[0], door), 0, 30);
        rig.SendToDoor(0, null);
        Assert.True(rig.RunTo(Goal, 1500));
        Assert.Single(rig.Below(1930, 2000).Distinct());
    }

    /// <summary>
    /// Only people fit through the gap straight ahead, and the map loads again just after the start: each for itself only the large animal goes round
    /// the wall, a group goes with it. Catches a route that suits only its leader.
    /// </summary>
    [Fact]
    public void A_group_takes_a_way_its_largest_member_fits_through()
    {
        Assert.Equal(1, WentRound(GroupTravelRig.Off));
        Assert.Equal(8, WentRound(new()));

        static int WentRound(GroupTravelRules rules)
        {
            using var rig = new GroupTravelRig(Gap, rules, WithAnimal(footprint: 12));
            rig.Order(Goal);
            rig.Run(8);
            rig.Change(Gap);
            Assert.True(rig.RunTo(Goal, 1500));
            return rig.Below(1930, 1300).Count(below => below == true);
        }
    }

    /// <summary>
    /// Two packs 120 m apart on one order each keep to their own end of the wall. Catches a group that takes in everyone on the order.
    /// </summary>
    [Fact]
    public void Members_who_start_far_apart_keep_routes_of_their_own()
    {
        using var rig = new GroupTravelRig(Wall, new(), [.. Pack(800, 1400, 4), .. Pack(800, 2600, 4)]);
        rig.Order(Goal);
        Assert.True(rig.RunTo(Goal, 1200));
        Assert.Equal([true, true, true, true, false, false, false, false], rig.Below(1930, 2000));
    }

    /// <summary>
    /// The tests of the way ahead are as many as set, for the largest member, and none is farther ahead than set. Catches a setting that does
    /// nothing.
    /// </summary>
    [Fact]
    public void The_way_ahead_is_tested_as_far_and_in_as_many_places_as_set()
    {
        using var rig = new GroupTravelRig(Open, new() { CheckMetres = 100, Ghosts = 5 }, WithAnimal());
        rig.Order(At(4300, 2000));
        rig.Run(150);
        float front = rig.Places.Max(p => p.X);
        Assert.Equal(5, rig.Ghosts.Count);
        Assert.All(rig.Ghosts, g => Assert.InRange(g.Radius, 7, 8));
        Assert.InRange(rig.Ghosts.Max(g => g.At.X) - front, 900, 1100);
    }

    /// <summary>
    /// A pocket too far off to be on the loaded map lies on the straight way, and the way ahead is not tested. The group does not follow it to its
    /// end, and on a second trip takes a shorter way, as it knows the pocket from the save. Catches dead ends walked into to the end, not saved or
    /// not used again.
    /// </summary>
    [Fact]
    public void A_dead_end_found_on_one_trip_is_avoided_on_the_next()
    {
        var pocket = new GroupTravelMap(4, 3, (7000, 3500, 7060, 11000), (3000, 3500, 7060, 3560), (3000, 10940, 7060, 11000));
        var goal = At(15000, 7000);
        var (first, saved) = Walk(null);
        Assert.NotNull(saved);
        Assert.InRange(first, 14200, 18500);
        Assert.InRange(Walk(saved).Walked, 14200, first - 300);

        (float Walked, byte[]? Saved) Walk(byte[]? known)
        {
            using var rig = new GroupTravelRig(pocket, new() { ChecksAhead = false }, Pack(800, 7000, 4));
            Assert.True(rig.World.DeadEnds.Load(known));
            rig.Order(goal);
            Assert.True(rig.RunTo(goal, 6000));
            return (rig.LongestWalk, rig.World.DeadEnds.Write());
        }
    }

    /// <summary>
    /// A file of dead ends that cannot be read gives none and says so. Catches a damaged file that stops the save from loading.
    /// </summary>
    [Fact]
    public void A_damaged_file_of_dead_ends_gives_none()
    {
        var ends = new DeadEnds();
        Assert.False(ends.Load([1, 2, 3]));
        Assert.Equal(0, ends.Count);
    }

    /// <summary>
    /// With nothing in the way, a route 4 % shorter is not worth a change and one 12 % shorter is. Catches a group that goes back and forth between
    /// two ways about as long.
    /// </summary>
    [Theory]
    [InlineData(0.04f, false)]
    [InlineData(0.12f, true)]
    public void Another_route_is_taken_only_for_a_real_gain(float longer, bool changes)
    {
        var nav = new NavmeshWalkability((_, _) => Ground);
        nav.SetWorld(NavWorld.Empty.With(Open.Meshes.Values.Single()));
        float aside = 1800 * MathF.Sqrt((1 + longer) * (1 + longer) - 1);
        var needs = new RouteNeeds(new(), [4], default, new HashSet<string>(), [], new WayMemory(new DeadEnds()));
        PathResult current = new([At(200, 2000), At(2000, 2000 + aside), At(3800, 2000)]), found = new([At(200, 2000), At(3800, 2000)]);
        Assert.Equal(changes, ReferenceEquals(found, RouteLoyalty.Choose(nav, needs, current, found, 4)));
    }

    /// <summary>
    /// People slow down for an animal that takes long to speed up. Catches pacing that looks at top speeds only.
    /// </summary>
    [Fact]
    public void Members_ahead_wait_for_a_slow_starter()
    {
        var alone = new GroupTravelRules { SameAcceleration = false, WaitsForSlow = false };
        float left = Behind(alone), waited = Behind(alone with { WaitsForSlow = true });
        Assert.True(waited < left * 0.7f, $"{waited} units behind, {left} when nobody waits");
    }

    /// <summary>
    /// The animal keeps up when everyone speeds up alike. Catches a race's own acceleration still in use.
    /// </summary>
    [Fact]
    public void An_animal_keeps_up_when_everyone_speeds_up_alike()
    {
        var own = new GroupTravelRules { SameAcceleration = false, WaitsForSlow = false };
        float left = Behind(own), alike = Behind(own with { SameAcceleration = true });
        Assert.True(alike < 60 && left > 150, $"{alike} units behind, {left} with its own acceleration");
    }

    /// <summary>
    /// How far the animal is behind the last of the people after five seconds.
    /// </summary>
    static float Behind(GroupTravelRules rules)
    {
        using var rig = new GroupTravelRig(Open, rules, WithAnimal());
        rig.Order(At(4300, 2000));
        rig.Run(150);
        return rig.Places.SkipLast(1).Min(p => p.X) - rig.Places[^1].X;
    }

    /// <summary>
    /// A server's world runs the same with the features on and off. Catches a feature without its server check.
    /// </summary>
    [Fact]
    public void Nothing_changes_on_a_server()
    {
        Assert.Equal(Hash(GroupTravelRig.Off, server: true), Hash(new(), server: true));
        Assert.NotEqual(Hash(GroupTravelRig.Off, server: false), Hash(new(), server: false));

        static ulong Hash(GroupTravelRules rules, bool server)
        {
            using var rig = new GroupTravelRig(Wall, rules, WithAnimal(), server);
            rig.Order(Goal);
            rig.Run(300);
            return rig.World.StateHash();
        }
    }
}
