using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// The zones a server pre-bakes (<see cref="NavPrebakeZones.Select"/>, docs/simulation.md "Server scaling"): the towns' zones, with
/// <c>--nav-prebake-radius</c> the land zones round them, then for <c>all</c> the rest of the land.
/// </summary>
public class NavPrebakeZonesTests
{
    /// <summary>
    /// A square of land 20.20 to 29.29 with a lake (no land) at 24.24 to 25.25.
    /// </summary>
    static readonly HashSet<ZoneCoordinate> Land =
    [
        .. from y in Enumerable.Range(20, 10) from x in Enumerable.Range(20, 10)
           where !(x is 24 or 25 && y is 24 or 25)
           select new ZoneCoordinate(x, y),
    ];

    /// <summary>
    /// Two towns: one on land (22.22) and one by the lake (24.25, a zone with no land of its own); one town zone listed twice.
    /// </summary>
    static readonly ZoneCoordinate[] Towns = [new(22, 22), new(24, 25), new(22, 22)];

    /// <summary>
    /// Zones in grid order: by row, then column.
    /// </summary>
    static List<ZoneCoordinate> GridOrder(IEnumerable<ZoneCoordinate> zones) => [.. zones.OrderBy(z => z.Y).ThenBy(z => z.X)];

    /// <summary>
    /// The zones of the block of <paramref name="radius"/> zones round <paramref name="zone"/> (and it), land or not.
    /// </summary>
    static IEnumerable<ZoneCoordinate> Around(ZoneCoordinate zone, int radius) =>
        from dy in Enumerable.Range(-radius, 2 * radius + 1) from dx in Enumerable.Range(-radius, 2 * radius + 1)
        select new ZoneCoordinate(zone.X + dx, zone.Y + dy);

    /// <summary>
    /// <see cref="NavPrebakeSet.None"/> asks for no zone.
    /// </summary>
    [Fact]
    public void None_selects_no_zone()
    {
        Assert.Empty(NavPrebakeZones.Select(NavPrebakeSet.None, Land, Towns, townRadius: 2));
    }

    /// <summary>
    /// With radius 0 <see cref="NavPrebakeSet.Towns"/> is the towns' own zones, once each in grid order, whatever their ground (the town by the
    /// lake has no land in its zone and is kept), and a town outside the world's grid is left out.
    /// </summary>
    [Fact]
    public void Towns_with_radius_0_selects_the_towns_own_zones()
    {
        var selected = NavPrebakeZones.Select(NavPrebakeSet.Towns, Land, [.. Towns, new(-1, 5), new(64, 64)], townRadius: 0);

        Assert.Equal([new ZoneCoordinate(22, 22), new ZoneCoordinate(24, 25)], selected);
    }

    /// <summary>
    /// A negative radius is the same as 0.
    /// </summary>
    [Fact]
    public void A_negative_radius_selects_the_towns_own_zones()
    {
        Assert.Equal(
            NavPrebakeZones.Select(NavPrebakeSet.Towns, Land, Towns, townRadius: 0),
            NavPrebakeZones.Select(NavPrebakeSet.Towns, Land, Towns, townRadius: -3));
    }

    /// <summary>
    /// With a radius above 0 <see cref="NavPrebakeSet.Towns"/> adds the land zones within it of each town's zone (the lake's zones are not land
    /// and are left out, the lakeside town's own zone is kept), each zone once, in grid order.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Towns_with_a_radius_adds_the_land_zones_round_them(int radius)
    {
        var selected = NavPrebakeZones.Select(NavPrebakeSet.Towns, Land, Towns, radius);

        var expected = Towns.SelectMany(town => Around(town, radius).Where(Land.Contains).Append(town)).Distinct();
        Assert.Equal(GridOrder(expected), selected);
        Assert.DoesNotContain(new ZoneCoordinate(25, 24), selected);
        Assert.Contains(new ZoneCoordinate(24, 25), selected);
        Assert.Equal(selected.Count, selected.Distinct().Count());
    }

    /// <summary>
    /// The radius reaches the zones the radius-0 set has none of: more zones at radius 1 than 0, more at 2 than 1.
    /// </summary>
    [Fact]
    public void A_larger_radius_selects_more_zones()
    {
        int[] counts = [.. Enumerable.Range(0, 3).Select(r => NavPrebakeZones.Select(NavPrebakeSet.Towns, Land, Towns, r).Count)];

        Assert.True(counts[0] < counts[1] && counts[1] < counts[2], string.Join(", ", counts));
    }

    /// <summary>
    /// <see cref="NavPrebakeSet.All"/> is the towns' zones of the radius first, then every other land zone, each group in grid order, no zone twice.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void All_selects_the_towns_group_then_the_rest_of_the_land(int radius)
    {
        var towns = NavPrebakeZones.Select(NavPrebakeSet.Towns, Land, Towns, radius);
        var all = NavPrebakeZones.Select(NavPrebakeSet.All, Land, Towns, radius);

        Assert.Equal(towns, all.Take(towns.Count));
        Assert.Equal(GridOrder(Land.Except(towns)), all.Skip(towns.Count));
        Assert.Equal(Land.Count + 1, all.Count);   // the lakeside town's own zone is not land
    }
}
