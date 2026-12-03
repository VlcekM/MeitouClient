using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Towns;

namespace Meitou.Tests.Towns;

/// <summary>
/// Which roads meet at a junction (<see cref="RoadNetwork.JunctionReach"/>, docs/game/factions-squads-towns.md "Off-screen world"): the base level
/// gives some junction numbers to two places far apart, and a route that took that number as one place hopped across the world.
/// </summary>
public class RoadJunctionTests
{
    /// <summary>
    /// A straight road from <paramref name="a"/> to <paramref name="b"/> (X/Z) between junction numbers <paramref name="start"/> and
    /// <paramref name="end"/>, its <c>length</c> its own.
    /// </summary>
    static RoadPath Road(string id, int start, int end, Vector2 a, Vector2 b) =>
        new(id, 40, start, end, Vector2.Distance(a, b), [new(a.X, 0, a.Y), new(b.X, 0, b.Y)]);

    /// <summary>
    /// Road "west" ends at junction 5 at (12000, 0); road "far" starts at a junction also numbered 5, but 40000 away (as the base level's 5 lies
    /// both by Rot and far south of it).
    /// </summary>
    static RoadPath[] FarNamesake() =>
    [
        Road("west", 1, 5, new(0, 0), new(12000, 0)),
        Road("far", 5, 6, new(12000, 40000), new(30000, 40000)),
    ];

    /// <summary>
    /// Roads naming one junction number at two places far apart get two junctions; the road whose end lies on the first one meets it.
    /// </summary>
    [Fact]
    public void Roads_naming_one_junction_number_meet_only_where_their_ends_touch()
    {
        var roads = new RoadNetwork([.. FarNamesake(), Road("east", 5, 7, new(12000, 0), new(12000, -9000))]);

        Assert.Equal(5, roads.JunctionCount);
        int west = roads.RoadAt(0).To, far = roads.RoadAt(1).From, east = roads.RoadAt(2).From;
        Assert.NotEqual(west, far);
        Assert.Equal(west, east);
        Assert.Equal(new Vector2(12000, 40000), roads.JunctionAt(far));
        Assert.Equal([0, 2], roads.RoadsAt(west).ToArray());
        Assert.Equal([1], roads.RoadsAt(far).ToArray());
    }

    /// <summary>
    /// A trip from the far road's start to its end's side no longer takes the near road and hops 40000 to the far one on the cheap
    /// <c>length</c>s: the two do not meet, so it goes straight.
    /// </summary>
    [Fact]
    public void A_trip_does_not_hop_between_two_places_of_one_junction_number()
    {
        var roads = new RoadNetwork(FarNamesake());

        Assert.Null(roads.Route(new(0, 500), new(30000, 40500), 0.3f));
    }

    /// <summary>
    /// The same trip over roads that do meet at junction 5 takes them: joining roads still works.
    /// </summary>
    [Fact]
    public void A_trip_takes_roads_that_meet_at_a_junction()
    {
        var roads = new RoadNetwork(
        [
            Road("west", 1, 5, new(0, 0), new(12000, 0)),
            Road("north", 5, 6, new(12000, 0), new(30000, 40000)),
        ]);

        var route = roads.Route(new(0, 500), new(30000, 40500), 0.3f);

        Assert.NotNull(route);
        Assert.Contains(new Vector2(12000, 0), route);
    }
}
