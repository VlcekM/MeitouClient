using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Population;
using static Meitou.Tests.Gameplay.EconomyTests;

namespace Meitou.Tests.Simulation;

/// <summary>
/// <see cref="TownSiteIndex"/> (docs/simulation.md "Server scaling"): the nearest town it answers is the one a plain scan of the placed sites finds,
/// the lowest site of equal ones, also after towns are replaced by nest markers or put back (<see cref="PopulationData.SetReplacement"/>).
/// </summary>
public class TownSiteIndexTests
{
    /// <summary>
    /// How many sites the random layout places.
    /// </summary>
    const int SiteCount = 160;

    /// <summary>
    /// How many points are asked about.
    /// </summary>
    const int QueryCount = 400;

    /// <summary>
    /// The side of the index's cell, which the layout puts sites on the borders of.
    /// </summary>
    const float Cell = 2000;

    /// <summary>
    /// The TOWN record of a type: <c>tt-</c> and the type's number.
    /// </summary>
    static string RecordOf(TownType type) => "tt-" + (int)type;

    /// <summary>
    /// A database with one TOWN record of each type.
    /// </summary>
    static GameDatabase Types()
    {
        var records = new List<FcsRecord> { Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless") };
        foreach (var type in Enum.GetValues<TownType>()) records.Add(Rec(RecordOf(type), FcsRecordType.Town, r => r.Ints["type"] = (int)type));

        return Db([.. records]);
    }

    /// <summary>
    /// Whether a town of the type is one the index holds: not a nest marker, not a null one.
    /// </summary>
    static bool Counts(TownType type) => type is not (TownType.NestMarker or TownType.Null);

    /// <summary>
    /// The placements of the random layout: every type, positions at random, on the borders of the index's cells, at the origin's side and past it
    /// (negative), two sites in one place and two equally far from the point (2000, 0).
    /// </summary>
    static List<TownPlacement> Layout()
    {
        var random = new Random(23);
        var types = Enum.GetValues<TownType>();
        var placements = new List<TownPlacement>();
        void Place(TownType type, float x, float z) => placements.Add(new TownPlacement("i" + placements.Count, RecordOf(type), new Vector3(x, 0, z), null));

        for (int k = 0; k < SiteCount; k++)
        {
            float x = random.Next(-15, 16) * Cell + (random.Next(3) == 0 ? 0 : random.Next((int)Cell));
            float z = random.Next(-15, 16) * Cell + (random.Next(3) == 0 ? 0 : random.Next((int)Cell));
            Place(types[random.Next(types.Length)], x, z);
        }

        Place(TownType.Town, 7 * Cell + 5, 3 * Cell + 5);
        Place(TownType.Village, 7 * Cell + 5, 3 * Cell + 5);
        Place(TownType.Town, 0, 40 * Cell);
        Place(TownType.Town, 4 * Cell, 40 * Cell);
        return placements;
    }

    /// <summary>
    /// The points the tests ask about: random ones inside and well outside the sites' area, every site's own place, the cell borders and the point
    /// equally far from two of the sites.
    /// </summary>
    static List<Vector2> Queries(IReadOnlyList<TownSite> sites)
    {
        var random = new Random(29);
        var points = new List<Vector2> { new(2 * Cell, 40 * Cell), new(0, 0), new(-1, -1), new(Cell, Cell), new(-Cell, 3 * Cell) };
        for (int k = 0; k < QueryCount; k++) points.Add(new Vector2(random.Next(-40000, 40000), random.Next(-40000, 40000)));
        for (int k = 0; k < 30; k++) points.Add(new Vector2(random.Next(-20, 21) * Cell, random.Next(-20, 21) * Cell));

        points.AddRange(sites.Select(site => new Vector2(site.Position.X, site.Position.Z)));
        points.Add(new Vector2(500_000, -500_000));
        return points;
    }

    /// <summary>
    /// The scan the index replaced: every site that counts as a town, the first of the nearest by squared distance to the centre.
    /// </summary>
    static (int Position, float D2) PlainScan(IReadOnlyList<TownSite> sites, Vector2 at)
    {
        var best = (Position: -1, D2: float.MaxValue);
        for (int i = 0; i < sites.Count; i++)
        {
            if (!Counts(sites[i].Town.Type)) continue;

            float d2 = Vector2.DistanceSquared(at, new Vector2(sites[i].Position.X, sites[i].Position.Z));
            if (d2 < best.D2) best = (i, d2);
        }

        return best;
    }

    /// <summary>
    /// Asserts that the data's index answers every query as the plain scan does, and that some of the answers are towns (not all "none").
    /// </summary>
    static void AssertMatchesScan(PopulationData data)
    {
        var index = data.TownIndex;
        int answered = 0;
        foreach (var at in Queries(data.Sites))
        {
            var expected = PlainScan(data.Sites, at);

            Assert.Equal(expected, index.Nearest(at));
            if (expected.Position >= 0) answered++;
        }

        Assert.True(answered > QueryCount);
    }

    /// <summary>
    /// A layout of every town type, with sites on cell borders, in negative coordinates, in one place and equally far from a point: the index finds
    /// the nearest town (the lowest site of equal ones) from every point, the exact (position, squared distance) pair of the scan.
    /// </summary>
    [Fact]
    public void The_index_answers_as_a_scan_of_the_sites_does()
    {
        var data = PopulationData.Create(Types(), Layout());

        AssertMatchesScan(data);
    }

    /// <summary>
    /// The index is made again when towns are replaced: towns replaced by a nest marker or a null one leave it (their neighbours answer), a marker
    /// replaced by a town joins it, and putting every town back restores the first answers.
    /// </summary>
    [Fact]
    public void The_index_follows_towns_replaced_and_put_back()
    {
        var db = Types();
        var data = PopulationData.Create(db, Layout());
        var marker = TownData.From(db.Find(RecordOf(TownType.NestMarker))!);
        var town = TownData.From(db.Find(RecordOf(TownType.Town))!);
        var before = data.TownIndex;
        var eligible = data.Sites.Where(s => Counts(s.Town.Type)).Select(s => s.Index).ToList();
        var ineligible = data.Sites.Where(s => !Counts(s.Town.Type)).Select(s => s.Index).ToList();

        // Every third town becomes a marker: it leaves the answers of the points it was nearest to.
        foreach (int site in eligible.Where(s => s % 3 == 0)) data.SetReplacement(site, marker);

        Assert.NotSame(before, data.TownIndex);
        AssertMatchesScan(data);

        // Markers and null towns become towns.
        foreach (int site in ineligible.Where(s => s % 2 == 0)) data.SetReplacement(site, town);

        AssertMatchesScan(data);

        // Every site is a marker, so there is no town to find.
        foreach (int site in data.Sites.Select(s => s.Index).ToList()) data.SetReplacement(site, marker);

        Assert.Equal((-1, float.MaxValue), data.TownIndex.Nearest(new Vector2(100, 100)));

        // All back as they were.
        data.ClearReplacements();

        AssertMatchesScan(data);
    }

    /// <summary>
    /// Without a site that counts (none placed, or only nest markers and null towns) the index finds none, as the scan does.
    /// </summary>
    [Fact]
    public void An_index_without_a_town_finds_none()
    {
        var db = Types();
        var onlyMarkers = new List<TownPlacement>
        {
            new("a", RecordOf(TownType.NestMarker), new Vector3(10, 0, 10), null),
            new("b", RecordOf(TownType.Null), new Vector3(-5000, 0, 7000), null),
        };

        foreach (var placements in new[] { new List<TownPlacement>(), onlyMarkers })
        {
            var data = PopulationData.Create(db, placements);

            Assert.Equal((-1, float.MaxValue), data.TownIndex.Nearest(new Vector2(0, 0)));
            Assert.Equal(PlainScan(data.Sites, new Vector2(3, 4)), data.TownIndex.Nearest(new Vector2(3, 4)));
        }
    }
}
