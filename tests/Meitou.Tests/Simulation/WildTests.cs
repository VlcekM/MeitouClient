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
    static readonly Vector3 Sector3 = new(9000, 300, 9000), Sector2 = new(-9000, 300, 9000), FarAway = new(60000, 300, 60000);

    /// <summary>
    /// Moves the camera to <paramref name="at"/> and runs long enough for the sites to load or unload.
    /// </summary>
    static void Look(SimWorld world, Vector3 at, int ticks = 900)
    {
        world.Commands.Enqueue(new FocusCommand(at) { Tick = world.Tick + 1 });
        world.RunTicks(ticks);
    }

    /// <summary>
    /// <see cref="WildData"/> with the <c>Patrol</c> template, a homeless spawn, of the Testfolk faction (a squad of no faction is never saved).
    /// </summary>
    static PopulationData FactionWildData() => WildData(changePatrol: t => t.References["faction"] = [new FcsReference("20-t", 0, 0, 0)]);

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

    /// <summary>
    /// A mod takes a wild squad in the world into a platoon of its own: loaded, the same squad and characters, out of its sector's list; asked again
    /// it gives the same platoon. It is kept when the sector unloads (not among the sector's kept squads), and a save writes it as a mod's platoon
    /// that loads back. Catches a taken squad left in the sector's list (filed twice), dropped or kept by the sector at unload, or lost on a save.
    /// </summary>
    [Fact]
    public void A_mod_takes_a_loaded_wild_squad_into_its_own_platoon()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (site, squad) = LoadedWildSquad(world, population);
        var leader = squad.Leader;
        var members = squad.Members.ToArray();
        var id = world.LastingIds.GetOrGive(leader);

        int taken = population.TakeWildSquad(world, id, 0);

        var p = world.Platoons.Find(taken)!;
        Assert.Equal((PlatoonState.Loaded, squad.Id, true, false), (p.State, p.SquadId, p.ModSpawned, p.Pinned));
        Assert.Equal(taken, squad.PlatoonId);
        Assert.Equal(members, squad.Members);
        Assert.DoesNotContain(squad.Id, population.WildSquadsOf(site));
        Assert.Equal(taken, population.TakeWildSquad(world, id, 0));

        Look(world, FarAway, 1800);

        Assert.Same(p, world.Platoons.Find(taken));
        Assert.Equal(PlatoonState.Unloaded, p.State);
        Assert.Contains(p.Stored!.Members, m => m.Cold.LastingId == id);
        Assert.DoesNotContain(population.KeptWildOf(site), k => k.Stored.Members.Any(m => m.Cold.LastingId == id));

        var game = SaveCapture.Capture(world, population.Data, new SaveClock(1, 13, 0));
        var (w2, population2) = WildWorld(FactionWildData(), 1);
        using var back = w2;
        SaveLoader.Load(w2, game, population2.Data, new SaveLoadOptions { ApplyRelations = false });
        var again = Assert.Single(w2.Platoons.All, x => x.ModSpawned);

        Assert.Equal((p.TemplateId, p.Faction, p.Size, false), (again.TemplateId, again.Faction, again.Size, again.Pinned));
    }

    /// <summary>
    /// A mod takes a squad an unloaded sector keeps: it leaves the kept list as an unloaded platoon of the same characters where they stood, and
    /// comes back into the world as that platoon's squad when the camera returns. Catches a kept squad made twice (by its sector and its platoon),
    /// a platoon pinned to stay put, or characters made afresh instead of the kept ones.
    /// </summary>
    [Fact]
    public void A_mod_takes_a_kept_wild_squad_and_it_comes_back_as_its_platoon()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (site, squad) = LoadedWildSquad(world, population);
        var id = world.LastingIds.GetOrGive(squad.Leader);
        Look(world, FarAway);
        int kept = population.KeptWildOf(site).Count;
        var anchor = population.KeptWildOf(site).Single(k => k.Stored.Members.Any(m => m.Cold.LastingId == id)).Stored.Anchor;

        int taken = population.TakeWildSquad(world, id, 0);

        var p = world.Platoons.Find(taken)!;
        Assert.Equal((PlatoonState.Unloaded, true, false), (p.State, p.ModSpawned, p.Pinned));
        Assert.Equal(anchor, p.Position);
        Assert.Equal(kept - 1, population.KeptWildOf(site).Count);
        Assert.Contains(p.Stored!.Members, m => m.Cold.LastingId == id);

        Look(world, Origin, 1800);

        var back = world.LastingIds.Find(id);
        Assert.False(back.IsNone);
        Assert.True(world.Characters.TryResolveNext(back, out int slot));
        Assert.Equal(PlatoonState.Loaded, p.State);
        Assert.Equal(p.SquadId, world.Characters.Cold(slot)!.SquadId);
        Assert.DoesNotContain(p.SquadId, population.WildSquadsOf(site));
    }

    /// <summary>
    /// A take refused changes nothing: an id no character has, a home site out of range, a nest's squad, a squad of no faction and the empty id.
    /// Catches a refusal that still takes a platoon id or moves the squad, which would put a world out of step with the server's.
    /// </summary>
    [Fact]
    public void A_refused_take_changes_nothing()
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, squad) = LoadedWildSquad(world, population, faction: false);
        var id = world.LastingIds.GetOrGive(squad.Leader);
        int nest = population.WildSites.First(s => s.Kind == WildKind.Nest).Index;
        var dog = world.Squads.Find(population.WildSquadsOf(nest)[0])!.Leader;
        var nestId = world.LastingIds.GetOrGive(dog);
        ulong before = world.StateHash();

        Assert.Equal(-1, population.TakeWildSquad(world, new LastingId(0xDEAD_BEEFUL), 0));
        Assert.Equal(-1, population.TakeWildSquad(world, id, -1));
        Assert.Equal(-1, population.TakeWildSquad(world, id, population.Data.Sites.Count));
        Assert.Equal(-1, population.TakeWildSquad(world, nestId, 0));
        Assert.Equal(-1, population.TakeWildSquad(world, id, 0));
        Assert.Equal(-1, population.TakeWildSquad(world, LastingId.None, 0));

        Assert.Equal(before, world.StateHash());
    }
}
