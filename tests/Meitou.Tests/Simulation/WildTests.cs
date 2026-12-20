using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The wild population: homeless squads of the area sectors (6.2) and nests (6.3).
/// </summary>
public class WildTests
{
    // ---- a synthetic wilderness ----

    const uint New = 0x10;
    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = New, Name = name, RecordType = type };

    /// <summary>
    /// The synthetic town's data plus a biome group with homeless spawns and a dog nest; the group covers the four zones round the world's origin.
    /// <paramref name="changePatrol"/> changes the <c>Patrol</c> template (<c>10-t</c>, also a homeless spawn), <paramref name="changeDen"/> the
    /// nest's TOWN and <paramref name="extra"/> adds records.
    /// </summary>
    static PopulationData WildData(Action<FcsRecord>? changePatrol = null, Action<FcsRecord>? changeDen = null, params FcsRecord[] extra)
    {
        // A town of radius 300 (0.12 x 2500), so the spots pushed out of it (2 x radius) stay in the four zones.
        var db = SyntheticTown.Database(residentSquads: 1, changePatrol: changePatrol, changeTown: t => t.Floats["town radius mult"] = 0.12f);
        var dogs = Rec("52-t", FcsRecordType.SquadTemplate, "Dog pack");
        dogs.References["animals"] = [new FcsReference("4-t", 3, 0, 50)];
        dogs.References["faction"] = [new FcsReference("53-t", 0, 0, 0)];
        var beasts = Rec("53-t", FcsRecordType.Faction, "Beasts");
        beasts.Ints["default relation"] = -50;
        var nest = Rec("51-t", FcsRecordType.Town, "Dog Den");
        nest.Ints["type"] = 0;
        nest.Ints["nest resident population"] = 10;
        nest.Floats["size radius"] = 200;
        nest.Floats["town radius mult"] = 1;
        nest.References["faction"] = [new FcsReference("53-t", 0, 0, 0)];
        nest.References["roaming squads"] = [new FcsReference("52-t", 100, 0, 0)];
        changeDen?.Invoke(nest);
        var group = Rec("50-t", FcsRecordType.BiomeGroup, "Wilds");
        group.Ints["index"] = 0x123456;
        group.Ints["num nests"] = 1;
        group.Floats["homeless spawn amount"] = 1.5f;
        group.References["homeless spawns"] = [new FcsReference("10-t", 30, 0, 0), new FcsReference("52-t", 10, 0, 0),
                new FcsReference("11-t", 50, 0, 0)];
        group.References["nests"] = [new FcsReference("51-t", 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([dogs, beasts, nest, group, .. extra]);
        db.Apply(file, "wild.mod");

        var groups = BiomeGroupData.LoadAll(db);
        var cells = new int[WeatherAreas.Cells * WeatherAreas.Cells];
        Array.Fill(cells, -1);
        for (int z = 31; z <= 32; z++)
            for (int x = 31; x <= 32; x++) cells[z * WeatherAreas.Cells + x] = 0;
        return PopulationData.Create(db, [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null)], biomes: new BiomeMap(groups, cells));
    }

    static readonly Vector3 Origin = new(0, 300, 0);   // the corner of four zones: all four are active

    static (SimWorld World, PopulationSystem Population) WildWorld(PopulationData data, int threads,
            StandardParts parts = StandardParts.Population | StandardParts.Movement, ulong seed = 3)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Parts = parts, SynchronousPaths = true,
            Population = new PopulationSettings { CheckEveryTicks = 15, UnloadGraceSeconds = 2 },
        });
        var world = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = 4 }, walk,
                systems.Systems);
        world.Commands.Enqueue(new FocusCommand(Origin) { Tick = 0 });
        return (world, systems.Population!);
    }

    /// <summary>
    /// The wild round the origin for 600 ticks; pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        var (world, _) = WildWorld(WildData(), threads);
        using var __ = world;
        var hashes = new List<ulong>();
        for (int c = 0; c < 4; c++)
        {
            world.RunTicks(150);
            hashes.Add(world.StateHash());
        }
        return hashes;
    }

    // ---- a code mod's wild squads ----

    /// <summary>
    /// The camera at the corner of the four zones loads every sector; at <see cref="Sector3"/> only the sector of zone 32.32 (which makes no squads),
    /// so the others unload and keep theirs; at <see cref="Sector2"/> only the sector of zone 31.32.
    /// </summary>
    static readonly Vector3 Sector3 = new(9000, 300, 9000), Sector2 = new(-9000, 300, 9000);

    /// <summary>
    /// Moves the camera to <paramref name="at"/> and runs long enough for the sites to load or unload.
    /// </summary>
    static void Look(SimWorld world, Vector3 at, int ticks = 900)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick + 1 });
        world.RunTicks(ticks);
    }

    /// <summary>
    /// The first loaded sector with a squad of a faction (<paramref name="faction"/> true) or of none, and that squad.
    /// </summary>
    static (int Site, Squad Squad) LoadedWildSquad(SimWorld world, PopulationSystem population, bool faction = true)
    {
        foreach (var site in population.WildSites)
        {
            if (site.Kind != WildKind.Sector || population.WildStatusOf(site.Index) != SiteStatus.Loaded) continue;

            foreach (int id in population.WildSquadsOf(site.Index))
                if (world.Squads.Find(id) is { Members.Count: > 0 } squad && squad.Faction >= 0 == faction) return (site.Index, squad);
        }

        throw new InvalidOperationException("no loaded sector made such a squad");
    }

    /// <summary>
    /// A homeless squad that walks into an unloaded sector whose kept list is full is kept there when a member has a lasting id (a code mod keeps data
    /// on it), and dropped as before when none has. Catches the refile deleting for good the characters a mod gave an id.
    /// </summary>
    [Fact]
    public void A_homeless_squad_holding_a_lasting_id_is_kept_past_a_full_sector()
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        Look(world, Sector3);
        Look(world, Sector2);   // sector 2 loads its kept squads again; sector 1 keeps its own, a full count
        var (from, plain) = LoadedWildSquad(world, population);
        int to = population.WildSites.First(s => s.Kind == WildKind.Sector && s.Index != from && population.KeptWildOf(s.Index).Count > 0).Index;
        int full = population.KeptWildOf(to).Count;
        var marked = world.Squads.Find(population.WildSquadsOf(from).First(id => id != plain.Id))!;
        var id = world.LastingIds.GetOrGive(marked.Leader);

        population.Refile(world, plain.Id, from, to);
        population.Refile(world, marked.Id, from, to);

        Assert.Equal(full + 1, population.KeptWildOf(to).Count);
        Assert.Contains(population.KeptWildOf(to), k => k.Stored.Members.Any(m => m.Cold.LastingId == id));
        Assert.Null(world.Squads.Find(plain.Id));
    }
}
