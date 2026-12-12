using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// The incremental kept-set solver (<see cref="ZoneKeptSolver"/>, docs/simulation.md "Server scaling") gives the sets the full
/// <see cref="ZoneKeptClosure.Resolve"/> it replaces gives, whatever changed since it last ran, on synthetic zones.
/// </summary>
public class ZoneKeptSolverTests
{
    /// <summary>
    /// The build settings of the closure (the default seed distance).
    /// </summary>
    static readonly NavBuildSettings Settings = new();

    /// <summary>
    /// The zones a test starts from: a 3 x 3 block and a tail of three more along +X, so that a change reaches zones a few borders away.
    /// </summary>
    static readonly ZoneCoordinate[] Start =
    [
        .. from y in new[] { 10, 11, 12 } from x in new[] { 10, 11, 12 } select new ZoneCoordinate(x, y),
        new(13, 11), new(14, 11), new(15, 11),
    ];

    /// <summary>
    /// Zones in grid order.
    /// </summary>
    static readonly Comparer<ZoneCoordinate> Order = Comparer<ZoneCoordinate>.Create((a, b) => (a.Y, a.X).CompareTo((b.Y, b.X)));

    /// <summary>
    /// A zone as <see cref="SyntheticZoneGrid.Zone"/> makes it, another one for each variant.
    /// </summary>
    static ZoneNavMesh Mesh(ZoneCoordinate zone, int variant = 0) => SyntheticZoneGrid.Zone(zone, variant, SyntheticZoneGrid.Apart);

    /// <summary>
    /// The loaded zones with the variant each is of.
    /// </summary>
    static Dictionary<ZoneCoordinate, ZoneNavMesh> Loaded(IEnumerable<ZoneCoordinate> zones, int variant = 0) =>
        zones.ToDictionary(zone => zone, zone => Mesh(zone, variant));

    /// <summary>
    /// A solver that has worked the zones of <paramref name="full"/> out, as a server's after loading them.
    /// </summary>
    static ZoneKeptSolver Solved(Dictionary<ZoneCoordinate, ZoneNavMesh> full, Dictionary<ZoneCoordinate, List<Vector3>> standing)
    {
        var solver = new ZoneKeptSolver(Settings);
        solver.Update(full, standing, full.Keys);
        return solver;
    }

    /// <summary>
    /// A set as a line of 0 and 1, for the failure message.
    /// </summary>
    static string Show(bool[] keep) => string.Concat(keep.Select(k => k ? '1' : '0'));

    /// <summary>
    /// Fails when the solver's sets are not those <see cref="ZoneKeptClosure.Resolve"/> gives for the same zones.
    /// </summary>
    static void AssertResolved(
        ZoneKeptSolver solver, Dictionary<ZoneCoordinate, ZoneNavMesh> full, Dictionary<ZoneCoordinate, List<Vector3>> standing)
    {
        var expected = ZoneKeptClosure.Resolve(full, Settings, standing);

        Assert.Equal(expected.Keys.Order(Order), solver.Keep.Keys.Order(Order));
        foreach (var (zone, keep) in expected)
            Assert.True(keep.AsSpan().SequenceEqual(solver.Keep[zone]), $"{zone}: resolved {Show(keep)}, solver {Show(solver.Keep[zone])}");
    }

    /// <summary>
    /// Whether any zone's resolved set holds a polygon that its own seeds did not (the borders carried a region across).
    /// </summary>
    static bool GrewPastOwnSeeds(Dictionary<ZoneCoordinate, ZoneNavMesh> full, IReadOnlyDictionary<ZoneCoordinate, bool[]> keep) =>
        full.Any(e => keep[e.Key].Count(k => k) > e.Value.Kept.Count(k => k));

    /// <summary>
    /// A solver that has not been run takes every zone loaded as its first change and gives the full closure's sets (here with the standing point
    /// of a walker).
    /// </summary>
    [Fact]
    public void The_first_update_gives_the_full_closures_sets()
    {
        var full = Loaded(Start);
        var standing = new Dictionary<ZoneCoordinate, List<Vector3>> { [new(11, 11)] = [SyntheticZoneGrid.Middle(full[new(11, 11)], 5)] };
        var solver = new ZoneKeptSolver(Settings);

        var changed = solver.Update(full, standing, full.Keys);

        AssertResolved(solver, full, standing);
        Assert.True(GrewPastOwnSeeds(full, solver.Keep), "the synthetic zones must carry regions across their borders");
        Assert.Equal(full.Keys.Order(Order), changed.Order(Order));
    }

    /// <summary>
    /// After a zone was added, removed, replaced by another mesh, or none of that (a zone touched that did not change), the solver's sets are the
    /// full closure's for the new zones, and only the zones it reports have a set other than before (removing the middle zone, or replacing one,
    /// changes the sets of zones that were left).
    /// </summary>
    [Theory]
    [InlineData("added next to the block")]
    [InlineData("added at the end of the tail")]
    [InlineData("added in a gap")]
    [InlineData("removed from the middle of the block")]
    [InlineData("removed from the tail")]
    [InlineData("replaced by another mesh")]
    [InlineData("unchanged")]
    public void An_update_after_a_change_gives_the_full_closures_sets(string change)
    {
        var standing = new Dictionary<ZoneCoordinate, List<Vector3>>();
        var before = Loaded(change == "added in a gap" ? Start.Where(z => z != new ZoneCoordinate(11, 11)) : Start);
        var solver = Solved(before, standing);
        var sets = solver.Keep.ToDictionary(e => e.Key, e => e.Value);
        var after = Change(before, change, out var touched);

        var changed = solver.Update(after, standing, [touched]);

        AssertResolved(solver, after, standing);
        AssertOnlyReportedZonesChanged(sets, solver.Keep, changed);
        if (change is "removed from the middle of the block" or "replaced by another mesh")
            Assert.Contains(sets, e => solver.Keep.TryGetValue(e.Key, out var now) && !now.AsSpan().SequenceEqual(e.Value));
    }

    /// <summary>
    /// The zones after <paramref name="change"/> to <paramref name="before"/>, and the zone it touched.
    /// </summary>
    static Dictionary<ZoneCoordinate, ZoneNavMesh> Change(Dictionary<ZoneCoordinate, ZoneNavMesh> before, string change, out ZoneCoordinate touched)
    {
        var after = new Dictionary<ZoneCoordinate, ZoneNavMesh>(before);
        touched = change switch
        {
            "added next to the block" => new(10, 9),
            "added at the end of the tail" => new(16, 11),
            "added in a gap" => new(11, 11),
            "removed from the middle of the block" => new(11, 11),
            "removed from the tail" => new(13, 11),
            _ => new(12, 11),
        };

        if (change.StartsWith("added")) after[touched] = Mesh(touched);
        else if (change.StartsWith("removed")) after.Remove(touched);
        else if (change.StartsWith("replaced")) after[touched] = Mesh(touched, variant: 1);

        return after;
    }

    /// <summary>
    /// A zone whose set is not in <paramref name="reported"/> has the set it had.
    /// </summary>
    static void AssertOnlyReportedZonesChanged(
        Dictionary<ZoneCoordinate, bool[]> before, IReadOnlyDictionary<ZoneCoordinate, bool[]> after, HashSet<ZoneCoordinate> reported)
    {
        foreach (var (zone, keep) in after.Where(e => !reported.Contains(e.Key)))
            Assert.True(keep.AsSpan().SequenceEqual(before[zone]), $"{zone} changed to {Show(keep)} without being reported");
    }

    /// <summary>
    /// A walker standing in a zone keeps the region it stands on, and what that region reaches in the zones beside; the solver gives the full
    /// closure's sets once the point is added.
    /// </summary>
    [Fact]
    public void An_update_after_a_standing_point_gives_the_full_closures_sets()
    {
        var full = Loaded(Start);
        var standing = new Dictionary<ZoneCoordinate, List<Vector3>>();
        var solver = Solved(full, standing);

        foreach (int cell in new[] { 5, 10, 0 })
        {
            var zone = new ZoneCoordinate(11, 11);
            standing[zone] = [.. standing.GetValueOrDefault(zone) ?? [], SyntheticZoneGrid.Middle(full[zone], cell)];
            solver.Update(full, standing, [zone]);

            AssertResolved(solver, full, standing);
        }
    }

    /// <summary>
    /// A long run of random changes (zones added, removed or replaced and standing points added) never takes the solver off the full closure.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void A_run_of_changes_stays_on_the_full_closures_sets(int seed)
    {
        var random = new Random(seed);
        var area = (from y in Enumerable.Range(10, 4) from x in Enumerable.Range(10, 4) select new ZoneCoordinate(x, y)).ToArray();
        var full = Loaded(area.Where(_ => random.Next(2) == 0));
        var standing = new Dictionary<ZoneCoordinate, List<Vector3>>();
        var solver = Solved(full, standing);

        for (int step = 0; step < 25; step++)
        {
            var sets = solver.Keep.ToDictionary(e => e.Key, e => e.Value);
            var touched = RandomChange(random, area, full, standing);

            var changed = solver.Update(full, standing, [touched]);

            AssertResolved(solver, full, standing);
            AssertOnlyReportedZonesChanged(sets, solver.Keep.Where(e => sets.ContainsKey(e.Key)).ToDictionary(), changed);
        }
    }

    /// <summary>
    /// Changes <paramref name="full"/> or <paramref name="standing"/> at random in one zone of <paramref name="area"/> and returns the zone.
    /// </summary>
    static ZoneCoordinate RandomChange(
        Random random, ZoneCoordinate[] area, Dictionary<ZoneCoordinate, ZoneNavMesh> full, Dictionary<ZoneCoordinate, List<Vector3>> standing)
    {
        var zone = area[random.Next(area.Length)];
        if (!full.TryGetValue(zone, out var mesh)) full[zone] = Mesh(zone, random.Next(3));
        else if (random.Next(3) == 0) full.Remove(zone);
        else if (random.Next(2) == 0) full[zone] = Mesh(zone, random.Next(3));
        else standing[zone] = [.. standing.GetValueOrDefault(zone) ?? [], SyntheticZoneGrid.Middle(mesh, random.Next(16))];

        return zone;
    }
}
