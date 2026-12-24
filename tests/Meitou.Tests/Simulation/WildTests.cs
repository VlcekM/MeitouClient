using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Trading;
using Meitou.Tests.Save;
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
            StandardParts parts = StandardParts.Population | StandardParts.Movement, ulong seed = 3, params ITickSystem[] extra)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Parts = parts, SynchronousPaths = true,
            Population = new PopulationSettings { CheckEveryTicks = 15, UnloadGraceSeconds = 2 },
        });
        var world = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = 4 }, walk,
                extra.Length == 0 ? systems.Systems : [.. systems.Systems, .. extra]);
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

    // ---- a code mod's veto on a wild squad leaving the world (RemovalKind.WildSquadDropped) ----

    /// <summary>
    /// The camera far from the four zones: every site unloads. At <see cref="Sector3"/> only the sector of zone 32.32 stays (it makes no squads),
    /// at <see cref="Sector2"/> only the sector of zone 31.32.
    /// </summary>
    static readonly Vector3 FarAway = new(60000, 300, 60000), Sector3 = new(9000, 300, 9000), Sector2 = new(-9000, 300, 9000);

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
    /// Every squad with members filed under a loaded sector, with its sector (of a faction only, when <paramref name="faction"/>).
    /// </summary>
    static List<(int Site, Squad Squad)> LoadedSquads(SimWorld world, PopulationSystem population, bool faction = false)
    {
        var found = new List<(int, Squad)>();
        foreach (var site in population.WildSites)
        {
            if (site.Kind != WildKind.Sector || population.WildStatusOf(site.Index) != SiteStatus.Loaded) continue;

            foreach (int id in population.WildSquadsOf(site.Index))
            {
                if (world.Squads.Find(id) is { Members.Count: > 0 } squad && (!faction || squad.Faction >= 0))
                    found.Add((site.Index, squad));
            }
        }

        Assert.NotEmpty(found);
        return found;
    }

    /// <summary>
    /// The first site holding two or more of <paramref name="loaded"/>.
    /// </summary>
    static int SharedSite(List<(int Site, Squad Squad)> loaded) => loaded.First(x => loaded.Count(y => y.Site == x.Site) >= 2).Site;

    /// <summary>
    /// The squads of <paramref name="loaded"/> filed under <paramref name="site"/>, in order.
    /// </summary>
    static Squad[] SquadsAt(List<(int Site, Squad Squad)> loaded, int site) =>
        [.. from x in loaded where x.Site == site select x.Squad];

    /// <summary>
    /// The first two of <paramref name="loaded"/> filed elsewhere than <paramref name="site"/>.
    /// </summary>
    static (int Site, Squad Squad)[] TwoFromElsewhere(List<(int Site, Squad Squad)> loaded, int site)
    {
        var elsewhere = loaded.FindAll(x => x.Site != site);
        Assert.True(elsewhere.Count >= 2, $"{elsewhere.Count} squads elsewhere");
        return [elsewhere[0], elsewhere[1]];
    }

    /// <summary>
    /// Whether a site keeps a squad holding the character with lasting id <paramref name="id"/>.
    /// </summary>
    static bool KeepsId(PopulationSystem population, int site, LastingId id) =>
        population.KeptWildOf(site).Any(k => k.Stored.Members.Any(m => m.Cold.LastingId == id));

    /// <summary>
    /// A code mod's veto keeping every character it marked (by lasting id), dead or alive, and the squads holding one: in the world, stored off
    /// screen (<see cref="RemovalAsk.Stored"/>, <see cref="Platoon.Stored"/>) or still a save's record (<see cref="Platoon.Saved"/>,
    /// <see cref="LastingIds.IdOf"/>); it records what it is asked.
    /// </summary>
    sealed class KeepsMarked : IRemovalVeto
    {
        /// <summary>
        /// The characters it keeps.
        /// </summary>
        public readonly HashSet<LastingId> Marked = [];
        /// <summary>
        /// Every ask, in order (locked: <see cref="RemovalKind.PlatoonOrphaned"/> is asked on any thread).
        /// </summary>
        public readonly List<RemovalAsk> Asks = [];

        /// <summary>
        /// Records the ask and keeps a marked character or a platoon holding one.
        /// </summary>
        public bool Keep(SimWorld world, in RemovalAsk ask)
        {
            lock (Asks) Asks.Add(ask);
            if (!ask.Character.IsNone) return Marks(world, ask.Character);
            if (ask.Stored is { } gone) return Marks(gone);
            if (world.Platoons.Find(ask.Platoon) is not { } p) return false;

            return world.Squads.Find(p.SquadId) is { } squad && squad.Members.Any(m => Marks(world, m))
                || p.Stored is { } stored && Marks(stored)
                || p.Saved is { } saved && saved.Members.Any(m => Marked.Contains(world.LastingIds.IdOf(m)));
        }

        /// <summary>
        /// Whether a character in the world is marked.
        /// </summary>
        bool Marks(SimWorld world, CharacterId id) =>
            world.Characters.TryResolveNext(id, out int slot) && Marked.Contains(world.Characters.Cold(slot)!.LastingId);

        /// <summary>
        /// Whether a squad out of the world holds a marked character.
        /// </summary>
        bool Marks(StoredSquad stored) =>
            stored.Members.Exists(m => Marked.Contains(m.Cold.LastingId)) || stored.Dead.Exists(m => Marked.Contains(m.Cold.LastingId));
    }

    /// <summary>
    /// Kills every member of <paramref name="squad"/> (marks its death tick: these worlds have no bodies).
    /// </summary>
    static void Kill(SimWorld world, Squad squad)
    {
        foreach (var m in squad.Members)
            world.Characters.Cold(m.Slot)!.DiedTick = world.Tick;
    }

    /// <summary>
    /// Makes every member of <paramref name="slaves"/> a slave of <paramref name="master"/>'s squad.
    /// </summary>
    static void Enslave(SimWorld world, Squad slaves, Squad master)
    {
        foreach (var m in slaves.Members)
            if (world.Characters.Cold(m.Slot) is { } c) (c.SlaveState, c.SlaveMaster) = (1, master.Id);
    }

    /// <summary>
    /// Walks <paramref name="walkers"/> into loaded sector <paramref name="to"/>, next to <paramref name="host"/>, in order: that sector's, last.
    /// </summary>
    static void Gather(SimWorld world, PopulationSystem population, IEnumerable<(int Site, Squad Squad)> walkers, int to, Squad host)
    {
        var spot = world.Characters.Previous[host.Leader.Slot].Position;
        foreach (var (from, squad) in walkers)
        {
            foreach (var m in squad.Members) world.Characters.Place(m.Slot, spot, 0);
            population.Refile(world, squad.Id, from, to);
        }
    }

    /// <summary>
    /// Leaves only the sector at <see cref="Sector2"/> loaded, with three squads in it: a master, his slaves and theirs (<c>Last</c>).
    /// </summary>
    static (int Site, Squad Last, Squad Middle, Squad Master) ChainAtSector2(SimWorld world, PopulationSystem population)
    {
        var loaded = LoadedSquads(world, population);
        int site = population.WildSites.First(s => s.Kind == WildKind.Sector && s.Zone == new ZoneCoordinate(31, 32)).Index;
        var own = SquadsAt(loaded, site);
        var walker = loaded.First(x => x.Site != site);
        Gather(world, population, [walker], site, own[0]);
        Look(world, Sector2);
        Assert.Equal(SiteStatus.Loaded, population.WildStatusOf(site));
        Assert.Subset(population.WildSquadsOf(site).ToHashSet(), new HashSet<int> { own[0].Id, own[1].Id, walker.Squad.Id });
        Enslave(world, own[0], own[1]);
        Enslave(world, own[1], walker.Squad);
        return (site, own[0], own[1], walker.Squad);
    }

    /// <summary>
    /// Puts the leader of <paramref name="squad"/> (of fewer than 4) down, carried by a squadmate (these worlds have no bodies to knock out): the
    /// squad is not intact. Returns the carrier.
    /// </summary>
    static CharacterId Down(SimWorld world, Squad squad)
    {
        Assert.InRange(squad.Members.Count, 2, SquadIntact.MinForRatio - 1);
        var carrier = squad.Members.First(m => m != squad.Leader);
        world.Characters.Cold(squad.Leader.Slot)!.CarriedBy = carrier;
        return carrier;
    }

    /// <summary>
    /// The <see cref="RemovalKind.WildSquadDropped"/> asks <paramref name="veto"/> had for one of <paramref name="members"/>.
    /// </summary>
    static List<RemovalAsk> AsksFor(KeepsMarked veto, IReadOnlyCollection<CharacterId> members)
    {
        lock (veto.Asks)
            return [.. veto.Asks.Where(a => a.Kind == RemovalKind.WildSquadDropped && members.Contains(a.Character))];
    }

    /// <summary>
    /// Whether any site keeps a squad.
    /// </summary>
    static bool KeepsAny(PopulationSystem population) => population.WildSites.Any(s => population.KeptWildOf(s.Index).Count > 0);

    /// <summary>
    /// The squad the character <paramref name="id"/> is in now (it is in the world).
    /// </summary>
    static Squad SquadOf(SimWorld world, LastingId id)
    {
        var character = world.LastingIds.Find(id);
        Assert.False(character.IsNone);
        return world.Squads.All.First(s => s.Members.Contains(character));
    }

    /// <summary>
    /// With kept wild squads off (Faithful), a sector that unloads keeps the squad a veto keeps (asked once per member until one is kept, the
    /// platoon -1) and drops the rest; the kept squad comes back, the same character where it stood, when the sector loads. A veto keeping nothing
    /// is asked and leaves the world as without one. Catches the Faithful unload deleting for good a character a code mod keeps data on, and a
    /// veto that changes unmodded play.
    /// </summary>
    [Fact]
    public void A_faithful_unload_keeps_the_wild_squad_a_veto_keeps()
    {
        var veto = new KeepsMarked();
        var none = new KeepsMarked();
        var (world, population) = WildWorld(FactionWildData(), 1, extra: veto);
        var (idle, idlePopulation) = WildWorld(FactionWildData(), 1, extra: none);
        var (plain, plainPopulation) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        using var ___ = idle;
        using var ____ = plain;
        population.KeepWild = idlePopulation.KeepWild = plainPopulation.KeepWild = false;
        foreach (var w in new[] { world, idle, plain }) w.RunTicks(300);
        Assert.Equal(plain.StateHash(), world.StateHash());

        var loaded = LoadedSquads(world, population, faction: true);
        var (site, squad) = loaded[0];
        CharacterId[][] others = [.. loaded.Skip(1).Select(x => x.Squad.Members.ToArray())];
        Assert.NotEmpty(others);
        var id = world.LastingIds.GetOrGive(squad.Leader);
        veto.Marked.Add(id);
        var members = squad.Members.ToArray();

        foreach (var w in new[] { world, idle, plain }) Look(w, FarAway);

        var kept = Assert.Single(population.WildSites.SelectMany(s => population.KeptWildOf(s.Index)));
        var stood = Assert.Single(kept.Stored.Members, m => m.Cold.LastingId == id);
        Assert.All(population.WildSites, s => Assert.NotEqual(SiteStatus.Loaded, population.WildStatusOf(s.Index)));

        // Asked member by member until one is kept: the leader, first, is; a squad nobody keeps is asked for every member.
        Assert.All(veto.Asks, a => Assert.Equal(-1, a.Platoon));
        Assert.Equal(members[0], Assert.Single(AsksFor(veto, members)).Character);
        foreach (var other in others)
            Assert.Equal(other.Length, AsksFor(veto, other).Count);
        Assert.Contains(id, world.LastingIds.KeptIds());

        // Keeping nothing: asked, and the world is the one without a veto.
        Assert.Contains(none.Asks, a => a.Kind == RemovalKind.WildSquadDropped);
        Assert.False(KeepsAny(idlePopulation));
        Assert.False(KeepsAny(plainPopulation));
        Assert.Equal(plain.StateHash(), idle.StateHash());

        // Back where it stood, on the tick it comes back.
        world.Commands.Enqueue(new FocusCommand(Origin) { Tick = world.Tick + 1 });
        while (world.LastingIds.Find(id).IsNone && world.Tick < 6000) world.RunTicks(1);

        Assert.True(world.Characters.TryResolveNext(world.LastingIds.Find(id), out int slot));
        var at = world.Characters.Next[slot].Position;
        Assert.InRange(Vector2.Distance(new Vector2(at.X, at.Z), new Vector2(stood.Position.X, stood.Position.Z)), 0, 1);
        Assert.Empty(population.KeptWildOf(site));
    }

    /// <summary>
    /// A nest squad a veto keeps, not intact (its leader down), as its nest unloads (Faithful) is not charged to the nest's roaming pool, as a
    /// dropped one is, and comes back a squad of the nest. A wild squad nobody in lives is not asked and goes. Catches a kept squad paid for as
    /// despawned, a kept nest squad unbound from its nest, and corpses asked about.
    /// </summary>
    [Fact]
    public void A_kept_nest_squad_is_not_paid_for_and_a_dead_squad_is_not_asked()
    {
        var results = new List<(float Before, float After, int Charged)>();
        foreach (bool vetoed in new[] { true, false })
        {
            var veto = new KeepsMarked();
            var (world, population) = WildWorld(FactionWildData(), 1, extra: vetoed ? [veto] : []);
            using var __ = world;
            population.KeepWild = false;
            world.RunTicks(300);
            int nest = population.WildSites.First(s => s.Kind == WildKind.Nest).Index;
            Assert.Equal(SiteStatus.Loaded, population.WildStatusOf(nest));
            var hurt = population.WildSquadsOf(nest).Select(world.Squads.Find).First(s => s is { Members.Count: > 1 })!;
            var id = world.LastingIds.GetOrGive(Down(world, hurt));
            veto.Marked.Add(id);
            var (_, dead) = LoadedSquads(world, population, faction: true)[0];
            var deadMembers = dead.Members.ToArray();
            veto.Marked.Add(world.LastingIds.GetOrGive(dead.Leader));
            Kill(world, dead);
            var pools = population.NestPoolsOf(nest)!;
            float before = pools.Roaming.Current;

            Look(world, FarAway);

            results.Add((before, pools.Roaming.Current, hurt.Members.Count));   // all alive, the leader down
            if (!vetoed) continue;

            Assert.Empty(AsksFor(veto, deadMembers));
            var kept = Assert.Single(population.WildSites.SelectMany(s => population.KeptWildOf(s.Index)));
            Assert.Contains(kept.Stored.Members, m => m.Cold.LastingId == id);

            Look(world, Origin);

            Assert.NotNull(population.NestOf(SquadOf(world, id).Id));
        }

        // The pool grows back alike in both; the dropped squad's living members came off the plain one.
        Assert.Equal(results[0].Before, results[1].Before);
        Assert.Equal(results[0].Charged, results[0].After - results[1].After, 3);
    }

    /// <summary>
    /// A veto that throws on a wild squad lets the Faithful unload drop it, as without a veto, and the world runs on; a keeping veto gives the same
    /// world on 1 and 4 threads. Catches a broken mod stopping the population step, and an ask that depends on the thread count.
    /// </summary>
    [Fact]
    public void A_throwing_veto_lets_the_wild_squad_go_and_a_keeping_one_is_the_same_on_four_threads()
    {
        var throws = new Throws();
        var (world, population) = WildWorld(FactionWildData(), 1, extra: throws);
        using var __ = world;
        population.KeepWild = false;
        world.RunTicks(300);
        Look(world, FarAway);

        Assert.True(throws.Asked > 0);
        Assert.False(KeepsAny(population));
        Assert.All(population.WildSites, s => Assert.NotEqual(SiteStatus.Loaded, population.WildStatusOf(s.Index)));
        world.RunTicks(30);

        var hashes = new List<ulong>();
        foreach (int threads in new[] { 1, 4 })
        {
            var veto = new KeepsMarked();
            var (w, p) = WildWorld(FactionWildData(), threads, extra: veto);
            using var ___ = w;
            p.KeepWild = false;
            w.RunTicks(300);
            veto.Marked.Add(w.LastingIds.GetOrGive(LoadedSquads(w, p, faction: true)[0].Squad.Leader));
            Look(w, FarAway);
            Assert.Single(p.WildSites.SelectMany(s => p.KeptWildOf(s.Index)));
            hashes.Add(w.StateHash());
        }

        Assert.Equal(hashes[0], hashes[1]);
    }

    /// <summary>
    /// A veto that throws when asked about a wild squad, and keeps nothing else.
    /// </summary>
    sealed class Throws : IRemovalVeto
    {
        /// <summary>
        /// How often it was asked about a wild squad.
        /// </summary>
        public int Asked;

        /// <summary>
        /// Throws when asked about a wild squad, else keeps nothing.
        /// </summary>
        public bool Keep(SimWorld world, in RemovalAsk ask)
        {
            if (ask.Kind != RemovalKind.WildSquadDropped) return false;

            Interlocked.Increment(ref Asked);
            throw new InvalidOperationException("a broken mod");
        }
    }

    /// <summary>
    /// <c>Refile</c> called directly (past <c>MayRefile</c>), kept wild squads on: into an unloaded sector with room the squad is kept unasked; into
    /// one whose kept list is full it is kept past the count when a veto keeps it, and asked for and dropped as before when none does. With kept wild
    /// squads off a refile into any unloaded sector asks too. Catches the refile deleting for good a character a code mod keeps.
    /// </summary>
    [Fact]
    public void A_refile_into_a_full_sector_keeps_the_wild_squad_a_veto_keeps()
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        Look(world, Sector3);
        Look(world, Sector2);   // sector 2 loads its kept squads again; the others keep their own, a full count, but sector 3 has none
        var loaded = LoadedSquads(world, population);
        Assert.True(loaded.Count >= 2, $"{loaded.Count} loaded squads");
        var ((fromPlain, plain), (fromMarked, marked)) = (loaded[0], loaded[1]);
        bool Unloaded(WildSite s) => s.Kind == WildKind.Sector && population.WildStatusOf(s.Index) != SiteStatus.Loaded;
        int empty = population.WildSites.First(s => Unloaded(s) && population.KeptWildOf(s.Index).Count == 0).Index;
        int to = population.WildSites.First(s => Unloaded(s) && population.KeptWildOf(s.Index).Count > 0).Index;
        int full = population.KeptWildOf(to).Count;
        var plainMembers = plain.Members.ToArray();
        var id = world.LastingIds.GetOrGive(marked.Leader);
        veto.Marked.Add(id);

        population.Refile(world, plain.Id, fromPlain, to);
        population.Refile(world, marked.Id, fromMarked, to);

        Assert.Equal(plainMembers.Length, AsksFor(veto, plainMembers).Count);
        Assert.Null(world.Squads.Find(plain.Id));
        Assert.Equal(full + 1, population.KeptWildOf(to).Count);
        Assert.True(KeepsId(population, to, id));

        // The loaded sector makes more; one refiled into the sector that keeps none is kept unasked.
        world.RunTicks(300);
        var (fromRoom, room) = LoadedSquads(world, population)[0];
        var roomMembers = room.Members.ToArray();
        population.Refile(world, room.Id, fromRoom, empty);

        Assert.Single(population.KeptWildOf(empty));
        Assert.Empty(AsksFor(veto, roomMembers));

        // Faithful, a refile into any unloaded sector drops the squad: the veto is asked there too.
        population.KeepWild = false;
        Look(world, Origin);
        Look(world, Sector2);
        var (fromLast, last) = LoadedSquads(world, population)[0];
        int unloaded = population.WildSites.First(Unloaded).Index;
        var id2 = world.LastingIds.GetOrGive(last.Leader);
        veto.Marked.Add(id2);
        population.Refile(world, last.Id, fromLast, unloaded);

        Assert.True(KeepsId(population, unloaded, id2));
    }

    /// <summary>
    /// A slave squad refiled with its master, with kept wild squads off or into a full sector: a veto keeping a slave keeps the slave squad though
    /// the master is dropped, and one keeping the master keeps the slaves with it unasked. Catches the slaves' refile following the master's drop
    /// without asking, slaves left behind by a kept master, and slaves just kept dropped again with those out of the world already.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_slave_squad_is_kept_with_a_kept_master_or_for_itself(bool keepMaster, bool keepWild)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = keepWild;
        world.RunTicks(300);
        Look(world, Sector2);
        var loaded = LoadedSquads(world, population);
        int from = SharedSite(loaded);
        var squads = SquadsAt(loaded, from);
        int to = population.WildSites.First(s => s.Kind == WildKind.Sector && population.WildStatusOf(s.Index) != SiteStatus.Loaded
            && population.KeptWildOf(s.Index).Count > 0 == keepWild).Index;
        var (master, slaves) = (squads[0], squads[1]);
        Enslave(world, slaves, master);
        var slaveMembers = slaves.Members.ToArray();
        var masterId = world.LastingIds.GetOrGive(master.Leader);
        var slaveId = world.LastingIds.GetOrGive(slaves.Leader);
        veto.Marked.Add(keepMaster ? masterId : slaveId);

        population.Refile(world, master.Id, from, to);

        Assert.Null(world.Squads.Find(master.Id));
        Assert.Equal(keepMaster, KeepsId(population, to, masterId));
        Assert.True(KeepsId(population, to, slaveId));
        Assert.DoesNotContain(slaves.Id, population.WildSquadsOf(from));
        if (keepMaster) Assert.Empty(AsksFor(veto, slaveMembers));
        Assert.DoesNotContain(veto.Asks, a => a.Stored is not null);
    }

    /// <summary>
    /// With kept wild squads on, a master dropped by a full sector takes the slave squad an unloaded sector keeps for it: the veto is asked once for
    /// that squad, by its characters (<see cref="RemovalAsk.Stored"/>), and keeps or drops it. Catches a character a code mod keeps deleted
    /// unasked while off screen.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_slave_squad_out_of_the_world_is_asked_for_as_its_master_is_dropped(bool keep)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        Look(world, Sector2);
        var loaded = LoadedSquads(world, population);
        var ((fromMaster, master), (fromSlaves, slaves)) = (loaded[0], loaded[1]);
        int full = population.WildSites.First(
            s => population.WildStatusOf(s.Index) != SiteStatus.Loaded && population.KeptWildOf(s.Index).Count > 0).Index;
        Enslave(world, slaves, master);
        var slaveId = world.LastingIds.GetOrGive(slaves.Leader);
        if (keep) veto.Marked.Add(slaveId);

        // Its master in the world, the slave squad is kept past the count, unasked.
        population.Refile(world, slaves.Id, fromSlaves, full);

        Assert.True(KeepsId(population, full, slaveId));
        Assert.Empty(veto.Asks);

        population.Refile(world, master.Id, fromMaster, full);

        var ask = Assert.Single(veto.Asks, a => a.Stored is not null);
        Assert.Equal((RemovalKind.WildSquadDropped, -1, true), (ask.Kind, ask.Platoon, ask.Character.IsNone));
        Assert.Contains(ask.Stored!.Members, m => m.Cold.LastingId == slaveId);
        Assert.Equal(keep, KeepsId(population, full, slaveId));
        Assert.Equal(keep, world.LastingIds.KeptIds().Contains(slaveId));
    }

    /// <summary>
    /// With kept wild squads on, a sector that unloads with more squads than it keeps: those within the count are kept unasked, and of the rest the
    /// one a veto keeps stays and comes back, the other is asked for and dropped. Catches the unload's limit deleting for good a character a code
    /// mod keeps.
    /// </summary>
    [Fact]
    public void An_unload_past_the_sectors_count_keeps_the_wild_squad_a_veto_keeps()
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);
        int to = loaded[0].Site;
        var walkers = TwoFromElsewhere(loaded, to);
        var hosts = SquadsAt(loaded, to);
        Squad[] inOrder = [.. hosts, walkers[0].Squad, walkers[1].Squad];
        var ids = Array.ConvertAll(inOrder, s => world.LastingIds.GetOrGive(s.Leader));
        CharacterId[] ownMembers = [.. hosts.SelectMany(s => s.Members)];
        var plainMembers = walkers[0].Squad.Members.ToArray();
        Gather(world, population, walkers, to, loaded[0].Squad);
        veto.Marked.Add(ids[hosts.Length + 1]);

        Look(world, FarAway);

        Assert.Empty(AsksFor(veto, ownMembers));
        Assert.Equal(plainMembers.Length, AsksFor(veto, plainMembers).Count);
        Assert.Equal([.. Enumerable.Repeat(true, hosts.Length), false, true], ids.Select(id => KeepsId(population, to, id)));

        Look(world, Origin);

        Assert.False(world.LastingIds.Find(ids[hosts.Length + 1]).IsNone);
        Assert.True(world.LastingIds.Find(ids[hosts.Length]).IsNone);
    }

    /// <summary>
    /// A Faithful site unload keeps the slave squads that obey a squad a veto keeps with it (unasked), as a refile does, and asks for a slave squad
    /// itself when its master goes. Catches a kept master coming back without its slaves, and slaves dropped unasked with their master.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_faithful_unload_keeps_the_slaves_of_a_kept_master_or_for_themselves(bool keepMaster)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = false;
        world.RunTicks(300);
        Look(world, Sector2);
        var loaded = LoadedSquads(world, population);
        int site = SharedSite(loaded);
        var atSite = SquadsAt(loaded, site);
        var (master, slaves) = (atSite[0], atSite[1]);
        Enslave(world, slaves, master);
        var masterId = world.LastingIds.GetOrGive(master.Leader);
        var slaveId = world.LastingIds.GetOrGive(slaves.Leader);
        veto.Marked.Add(keepMaster ? masterId : slaveId);
        var slaveMembers = slaves.Members.ToArray();

        Look(world, FarAway);

        Assert.Equal(keepMaster, KeepsId(population, site, masterId));
        Assert.True(KeepsId(population, site, slaveId));
        if (keepMaster) Assert.Empty(AsksFor(veto, slaveMembers));
    }

    /// <summary>
    /// With kept wild squads on, slaves of slaves whose turn comes first: a sector that unloads keeps them with their master, without a veto and
    /// unasked with one, and drops them with him when it is full, asking for each. Catches the last squad of such a chain dropped though its master
    /// is kept.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void An_unload_keeps_or_drops_slaves_of_slaves_with_their_master(bool room, bool asks)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, seed: room ? 3ul : 5, extra: asks ? [veto] : []);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);

        // The chain in the order the sector gets it: its last slaves first, their master last. Without room, the sector's own squads come before.
        var (to, host) = room ? loaded[0] : loaded[^1];
        var walkers = loaded.Where(x => x.Site != to).Take(room ? 2 : 3).ToArray();
        Gather(world, population, walkers, to, host);
        Squad[] chain = room ? [host, .. walkers.Select(x => x.Squad)] : [.. walkers.Select(x => x.Squad)];
        Enslave(world, chain[0], chain[1]);
        Enslave(world, chain[1], chain[2]);
        var ids = Array.ConvertAll(chain, s => world.LastingIds.GetOrGive(s.Leader));
        var members = Array.ConvertAll(chain, s => s.Members.ToArray());

        Look(world, FarAway);

        Assert.All(ids, id => Assert.Equal(room, KeepsId(population, to, id)));
        if (asks) Assert.All(members, m => Assert.Equal(!room, AsksFor(veto, m).Count > 0));

        Look(world, Origin);

        Assert.All(ids, id => Assert.Equal(room, !world.LastingIds.Find(id).IsNone));
        if (!room) return;

        // Each obeys the squad its master came back as.
        for (int i = 0; i < 2; i++)
            Assert.Equal(SquadOf(world, ids[i + 1]).Id, world.Characters.Cold(world.LastingIds.Find(ids[i]).Slot)!.SlaveMaster);
    }

    /// <summary>
    /// With kept wild squads on, a master and his slaves a sector keeps come back together, whichever it got first: the slaves obey the squad he came
    /// back as. Catches slaves made after their master left with the id of the squad he was.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Kept_slaves_obey_the_squad_their_master_comes_back_as(bool masterFirst)
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);
        var (to, host) = loaded[0];
        var walker = loaded.First(x => x.Site != to);
        Gather(world, population, [walker], to, host);
        var (master, slaves) = masterFirst ? (host, walker.Squad) : (walker.Squad, host);
        Enslave(world, slaves, master);
        var (masterId, slaveId) = (world.LastingIds.GetOrGive(master.Leader), world.LastingIds.GetOrGive(slaves.Leader));

        Look(world, FarAway);
        Look(world, Origin);

        Assert.Equal(SquadOf(world, masterId).Id, world.Characters.Cold(world.LastingIds.Find(slaveId).Slot)!.SlaveMaster);
    }

    /// <summary>
    /// A master and his slaves a sector keeps, saved there: after a load the slaves wait for the platoon he is in (the captive system, not in these
    /// worlds, hands them to its squad). Catches a kept slave squad saved without its owner.
    /// </summary>
    [Fact]
    public void Kept_slaves_name_their_master_after_a_save_and_a_load()
    {
        var (world, population) = WildWorld(FactionWildData(), 1, seed: 5);
        using var __ = world;
        world.RunTicks(300);

        // The two nearest, so both load after the save's load too.
        var near = LoadedSquads(world, population, faction: true).Select(x => x.Squad)
            .OrderBy(s => world.Characters.Previous[s.Leader.Slot].Position.LengthSquared()).ToArray();
        var (master, slaves) = (near[0], near[1]);
        Enslave(world, slaves, master);
        foreach (var m in slaves.Members) world.Characters.Cold(m.Slot)!.SlaveOwner = master.Faction;
        var (masterId, slaveId) = (world.LastingIds.GetOrGive(master.Leader), world.LastingIds.GetOrGive(slaves.Leader));

        Look(world, FarAway);

        string root = SaveSamples.Temp("wild-slaves");
        try
        {
            string folder = Path.Combine(root, QuickSave.Name);
            SaveCapture.Capture(world, population.Data, new SaveClock(1, 13, 0)).Write(folder);
            var (again, wild) = WildWorld(FactionWildData(), 1);
            using var ___ = again;
            SaveLoader.Load(again, SaveGame.Load(folder), wild.Data, new SaveLoadOptions { ApplyRelations = false });
            again.RunTicks(300);
            var slave = again.Characters.Cold(again.LastingIds.Find(slaveId).Slot)!;
            Assert.Equal(1, slave.SlaveState);
            Assert.Equal(SquadOf(again, masterId).Id, ArrestSystem.SavedOwnerPlatoon(again, slave)?.SquadId);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// A master a veto keeps as he walks into an unloaded sector (Faithful) takes his slaves with him and theirs, unasked. Catches the last squad of
    /// such a chain left behind without its master.
    /// </summary>
    [Fact]
    public void A_refile_takes_the_slaves_of_slaves_of_a_kept_squad()
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = false;
        world.RunTicks(300);
        var (from, last, middle, master) = ChainAtSector2(world, population);
        var lastMembers = last.Members.ToArray();
        var ids = Array.ConvertAll(new[] { last, middle, master }, s => world.LastingIds.GetOrGive(s.Leader));
        veto.Marked.Add(ids[2]);
        int to = population.WildSites.First(s => s.Kind == WildKind.Sector && population.WildStatusOf(s.Index) != SiteStatus.Loaded).Index;

        population.Refile(world, master.Id, from, to);

        Assert.All(ids, id => Assert.True(KeepsId(population, to, id)));
        Assert.Empty(AsksFor(veto, lastMembers));
    }

    /// <summary>
    /// A master who walks into another loaded sector is filed there with his slaves and theirs. Catches the last squad of such a chain left in the
    /// old sector, to unload without its master.
    /// </summary>
    [Fact]
    public void A_refile_files_the_slaves_of_slaves_with_their_master()
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);
        var (from, last) = loaded[0];
        var walkers = TwoFromElsewhere(loaded, from);
        Gather(world, population, walkers, from, last);
        Enslave(world, last, walkers[0].Squad);
        Enslave(world, walkers[0].Squad, walkers[1].Squad);

        population.Refile(world, walkers[1].Squad.Id, from, walkers[1].Site);

        Assert.All(new[] { last, walkers[0].Squad, walkers[1].Squad }, s => Assert.Contains(s.Id, population.WildSquadsOf(walkers[1].Site)));
    }

    /// <summary>
    /// With kept wild squads on, a master dropped by a full sector takes his slaves and theirs with him wherever they are: all out of the world
    /// already, or only the last. Catches the last squad of such a chain kept without its master.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_dropped_master_takes_the_slaves_of_slaves_out_of_the_world(bool middleOut)
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (from, last, middle, master) = ChainAtSector2(world, population);
        var ids = Array.ConvertAll(new[] { last, middle, master }, s => world.LastingIds.GetOrGive(s.Leader));
        int full = population.WildSites.First(
            s => population.WildStatusOf(s.Index) != SiteStatus.Loaded && population.KeptWildOf(s.Index).Count > 0).Index;
        population.Refile(world, last.Id, from, full);
        if (middleOut) population.Refile(world, middle.Id, from, full);
        Assert.Equal((true, middleOut), (KeepsId(population, full, ids[0]), KeepsId(population, full, ids[1])));

        population.Refile(world, master.Id, from, full);

        Assert.All(ids, id => Assert.False(KeepsId(population, full, id)));
        Assert.All(ids, id => Assert.True(world.LastingIds.Find(id).IsNone));
    }

    /// <summary>
    /// A squad holding slaves of a dropped master and of his slaves, whom a veto keeps, stays with those, unasked, whichever the sector got first.
    /// Catches it asked for, and dropped, for the master who goes.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Slaves_of_two_masters_stay_with_the_one_a_veto_keeps(bool keepWild, bool lastFirst)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        var (from, last, middle, master) = ChainAtSector2(world, population);
        world.Characters.Cold(last.Members[^1].Slot)!.SlaveMaster = master.Id;
        var lastMembers = last.Members.ToArray();
        var (lastId, middleId) = (world.LastingIds.GetOrGive(last.Leader), world.LastingIds.GetOrGive(middle.Leader));
        veto.Marked.Add(middleId);
        int full = population.WildSites.First(
            s => population.WildStatusOf(s.Index) != SiteStatus.Loaded && population.KeptWildOf(s.Index).Count > 0).Index;
        population.KeepWild = keepWild;
        Assert.Equal(last.Id, population.WildSquadsOf(from)[0]);
        if (!lastFirst) population.Refile(world, last.Id, from, from);

        population.Refile(world, master.Id, from, full);

        Assert.True(KeepsId(population, full, middleId));
        Assert.True(KeepsId(population, full, lastId));
        Assert.Empty(AsksFor(veto, lastMembers));
        Assert.DoesNotContain(veto.Asks, a => a.Stored is not null);
    }

    /// <summary>
    /// With kept wild squads on, the last squad of a chain a full sector drops is kept for itself, asked for once. Catches it asked for again among
    /// the slaves out of the world.
    /// </summary>
    [Fact]
    public void Slaves_of_slaves_a_veto_keeps_are_asked_for_once()
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        var (from, last, middle, master) = ChainAtSector2(world, population);
        var ids = Array.ConvertAll(new[] { last, middle, master }, s => world.LastingIds.GetOrGive(s.Leader));
        veto.Marked.Add(ids[0]);
        int full = population.WildSites.First(
            s => population.WildStatusOf(s.Index) != SiteStatus.Loaded && population.KeptWildOf(s.Index).Count > 0).Index;

        population.Refile(world, master.Id, from, full);

        Assert.Equal([true, false, false], ids.Select(id => KeepsId(population, full, id)));
        Assert.DoesNotContain(veto.Asks, a => a.Stored is { } gone && gone.Members.Exists(m => m.Cold.LastingId == ids[0]));
    }

    /// <summary>
    /// A squad holding slaves of two masters, one of whom a full sector drops: with kept wild squads on it stays for the other, in the world or out,
    /// and goes with him; in Faithful it goes with the first. Catches the slaves of a master who stays dropped with another.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Slaves_of_two_masters_go_with_the_last_of_them(bool keepWild, bool slavesOut)
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (from, other, slaves, master) = ChainAtSector2(world, population);
        foreach (var m in other.Members) world.Characters.Cold(m.Slot)!.SlaveState = 0;
        world.Characters.Cold(slaves.Members[^1].Slot)!.SlaveMaster = other.Id;
        var slaveId = world.LastingIds.GetOrGive(slaves.Leader);
        int full = population.WildSites.First(
            s => population.WildStatusOf(s.Index) != SiteStatus.Loaded && population.KeptWildOf(s.Index).Count > 0).Index;
        population.KeepWild = keepWild;
        if (slavesOut) population.Refile(world, slaves.Id, from, full);

        population.Refile(world, master.Id, from, full);

        Assert.Equal(slavesOut, KeepsId(population, full, slaveId));
        Assert.Equal(keepWild && !slavesOut, population.WildSquadsOf(from).Contains(slaves.Id));

        population.Refile(world, other.Id, from, full);

        Assert.False(KeepsId(population, full, slaveId));
        Assert.True(world.LastingIds.Find(slaveId).IsNone);
        Assert.DoesNotContain(slaves.Id, population.WildSquadsOf(from));
    }

    /// <summary>
    /// A full sector's unload with a squad holding slaves of two masters, one kept and one dropped, in any order the sector got them: it stays with
    /// the one kept. Catches it dropped with the other.
    /// </summary>
    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public void An_unload_keeps_slaves_of_two_masters_with_the_one_it_keeps(int kept, int dropped, int slave)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, seed: 5, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);
        var (to, host) = loaded[^1];
        var walkers = loaded.Where(x => x.Site != to).Take(3).ToArray();
        Gather(world, population, walkers, to, host);
        var squads = Array.ConvertAll(walkers, x => x.Squad);
        Enslave(world, squads[slave], squads[dropped]);
        world.Characters.Cold(squads[slave].Members[^1].Slot)!.SlaveMaster = squads[kept].Id;
        var ids = Array.ConvertAll(squads, s => world.LastingIds.GetOrGive(s.Leader));
        var slaveMembers = squads[slave].Members.ToArray();
        veto.Marked.Add(ids[kept]);

        Look(world, FarAway);

        Assert.Equal([true, false, true], new[] { kept, dropped, slave }.Select(i => KeepsId(population, to, ids[i])));
        Assert.Empty(AsksFor(veto, slaveMembers));
    }

    /// <summary>
    /// A save's homeless platoons in a full sector: slaves of two masters stay with the one a veto keeps, unasked, whichever leaves first. Catches a
    /// platoon of slaves despawned with the other.
    /// </summary>
    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 1, 0)]
    public void A_saves_slaves_of_two_masters_stay_with_the_one_kept(int first, int second, int slave)
    {
        var (world, population) = WildWorld(FactionWildData(), 1, seed: 5);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population, faction: true);
        var (to, host) = loaded.MinBy(x => world.Characters.Previous[x.Squad.Leader.Slot].Position.LengthSquared());
        Gather(world, population, TwoFromElsewhere(loaded, to), to, host);
        string root = SaveSamples.Temp("wild-two-masters");
        try
        {
            string folder = Path.Combine(root, QuickSave.Name);
            SaveCapture.Capture(world, population.Data, new SaveClock(1, 13, 0)).Write(folder);
            var veto = new KeepsMarked();
            var (again, wild) = WildWorld(FactionWildData(), 1, extra: veto);
            using var ___ = again;
            wild.OffscreenFights = false;
            SaveLoader.Load(again, SaveGame.Load(folder), wild.Data, new SaveLoadOptions { ApplyRelations = false });
            again.RunTicks(300);
            var spot = world.Characters.Previous[host.Leader.Slot].Position;
            bool Near(Squad s) => Vector3.Distance(again.Characters.Previous[s.Leader.Slot].Position, spot) < 1500;
            var here = again.Platoons.All.Where(p => p is { State: PlatoonState.Loaded, Saved.Wild: WildKind.Sector }
                && again.Squads.Find(p.SquadId) is { } s && Near(s)).ToArray();
            Assert.True(here.Length >= 3, $"{here.Length} platoons at the spot");
            var squads = Array.ConvertAll(here, p => again.Squads.Find(p.SquadId)!);
            Enslave(again, squads[slave], squads[second]);
            again.Characters.Cold(squads[slave].Members[^1].Slot)!.SlaveMaster = squads[first].Id;

            veto.Marked.Add(again.LastingIds.GetOrGive(squads[first].Leader));

            Look(again, FarAway);

            Assert.Equal([true, false, true], new[] { first, second, slave }.Select(i => again.Platoons.All.Contains(here[i])));
            Assert.DoesNotContain(veto.Asks, a => a.Platoon == here[slave].Id);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// With kept wild squads on, two squads that are slaves of each other: a sector's unload keeps both and ends. Catches squads no master's turn
    /// takes dropped, or gone round for ever.
    /// </summary>
    [Fact]
    public void An_unload_keeps_squads_that_are_slaves_of_each_other()
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);
        var (to, one) = loaded[0];
        var other = loaded.First(x => x.Site != to);
        Gather(world, population, [other], to, one);
        Enslave(world, one, other.Squad);
        Enslave(world, other.Squad, one);
        LastingId[] ids = [world.LastingIds.GetOrGive(one.Leader), world.LastingIds.GetOrGive(other.Squad.Leader)];

        Look(world, FarAway);

        Assert.All(ids, id => Assert.True(KeepsId(population, to, id)));
    }

    /// <summary>
    /// A Faithful unload keeps the slaves of the slaves of a squad a veto keeps, unasked, whichever comes first, and those of slaves kept for
    /// themselves. Catches the last squad of such a chain dropped though its master is kept.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public void A_faithful_unload_keeps_the_slaves_of_slaves_of_a_kept_squad(int marked)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(WildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = false;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population);
        var (to, first) = loaded[0];
        var walkers = TwoFromElsewhere(loaded, to);
        Gather(world, population, walkers, to, first);
        Squad[] chain = [first, walkers[0].Squad, walkers[1].Squad];
        Enslave(world, chain[0], chain[1]);
        Enslave(world, chain[1], chain[2]);
        var ids = Array.ConvertAll(chain, s => world.LastingIds.GetOrGive(s.Leader));
        var last = chain[0].Members.ToArray();
        veto.Marked.Add(ids[marked]);

        Look(world, FarAway);

        for (int i = 0; i < 3; i++) Assert.Equal(i <= marked, KeepsId(population, to, ids[i]));
        Assert.Empty(AsksFor(veto, last));
    }

    /// <summary>
    /// The dead of a squad an unloaded wild site keeps are saved with it, by the switch or a veto: after a load they lie where they did, dead, and
    /// the squad's living are alive, one of them its leader; a second save, before the squad was in the world again, still holds them. Catches a
    /// kept squad's dead lost by a save, and one written alive or as its squad's leader.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_kept_squads_dead_survive_a_save_and_a_load(bool keepWild)
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(FactionWildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = keepWild;
        world.RunTicks(300);
        var (site, squad) = LoadedSquads(world, population, faction: true).First(x => x.Squad.Members.Count >= 2);
        var (deadId, livingId) = (world.LastingIds.GetOrGive(squad.Leader), world.LastingIds.GetOrGive(squad.Members.First(m => m != squad.Leader)));
        veto.Marked.Add(livingId);
        var fallen = world.Characters.Cold(squad.Leader.Slot)!;
        fallen.DiedTick = world.Tick;
        (fallen.Medical ??= MedicalState.Create(fallen.Race!, 50)).Kill();
        int members = squad.Members.Count;

        Look(world, FarAway);

        var stored = Assert.Single(population.KeptWildOf(site), k => k.Stored.Dead.Any(m => m.Cold.LastingId == deadId)).Stored;
        Assert.Equal(members, stored.Members.Count + stored.Dead.Count);
        var lay = Assert.Single(stored.Dead).Position;

        // As when it leaves the tick its leader dies: the save leads it by one of the living.
        for (int i = 0; i < stored.Members.Count; i++) stored.Members[i] = stored.Members[i] with { Leader = false };
        string root = SaveSamples.Temp("wild-dead");
        try
        {
            string folder = Path.Combine(root, "one", QuickSave.Name), again = Path.Combine(root, "two", QuickSave.Name);
            SaveCapture.Capture(world, population.Data, new SaveClock(1, 13, 0)).Write(folder);
            LoadsItsDead(folder, FarAway, again);
            LoadsItsDead(folder, Origin, null);
            LoadsItsDead(again, Origin, null);
        }
        finally
        {
            Directory.Delete(root, true);
        }

        void LoadsItsDead(string folder, Vector3 at, string? next)
        {
            var (loaded, wild) = WildWorld(FactionWildData(), 1);
            using var __ = loaded;
            var save = SaveLoader.Load(loaded, SaveGame.Load(folder), wild.Data, new SaveLoadOptions { ApplyRelations = false });
            var platoon = Assert.Single(loaded.Platoons.All, p => p.Saved?.Members.Any(m => loaded.LastingIds.IdOf(m) == deadId) == true);
            Assert.Equal(members, platoon.Saved!.Members.Count);
            Assert.True(platoon.Saved.Members.Single(m => loaded.LastingIds.IdOf(m) == deadId).IsDead);
            Assert.False(platoon.Saved.Members.Single(m => m.Source.IsLeader).IsDead);
            if (next is not null)
            {
                Look(loaded, at, 60);
                Assert.Equal(PlatoonState.Unloaded, platoon.State);
                SaveCapture.Capture(loaded, wild.Data, new SaveClock(1, 14, 0), save).Write(next);
                return;
            }

            loaded.RunTicks(300);
            var back = SquadOf(loaded, livingId);
            var (dead, living) = (loaded.LastingIds.Find(deadId), loaded.LastingIds.Find(livingId));
            Assert.Equal(members, back.Members.Count);
            Assert.Contains(dead, back.Members);
            Assert.True(loaded.Characters.Cold(dead.Slot)!.DiedTick >= 0);
            Assert.True(loaded.Characters.Cold(living.Slot)!.DiedTick < 0);
            Assert.NotEqual(dead, back.Leader);
            Assert.InRange(Vector3.Distance(loaded.Characters.Next[dead.Slot].Position, lay), 0, 1);
        }
    }

    /// <summary>
    /// What the squads an unloaded wild site keeps carry, the dead too, is counted among the world's items (<see cref="ItemCensus"/>), and a shop's
    /// replaced vendor among them is retired. Catches a blueprint a kept squad carries taken for lost, and a second vendor coming back.
    /// </summary>
    [Fact]
    public void A_kept_squads_items_are_counted_and_its_replaced_vendor_retired()
    {
        var (world, population) = WildWorld(WildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (site, squad) = LoadedSquads(world, population).First(x => x.Squad.Members.Count >= 2);
        var ids = new List<LastingId>();
        foreach (var m in squad.Members.ToArray())
        {
            var cold = world.Characters.Cold(m.Slot)!;
            (cold.Inventory ??= new Inventory()).Items.Add(new ItemInstance { Record = "census-t" });
            ids.Add(world.LastingIds.GetOrGive(m));
        }

        world.Characters.Cold(squad.Leader.Slot)!.DiedTick = world.Tick;
        int held = squad.Members.Count;

        Look(world, FarAway);

        int counted = 0;
        ItemCensus.Walk(world, item => counted += item.Record == "census-t" ? 1 : 0, _ => { });
        Assert.Equal(held, counted);

        foreach (var id in ids) ShopVendorRespawn.RetireStored(world, id);

        var stored = Assert.Single(population.KeptWildOf(site), k => k.Stored.Members.Any(m => ids.Contains(m.Cold.LastingId))).Stored;
        Assert.Single(stored.Dead);
        Assert.All(stored.Members.Concat(stored.Dead), m => Assert.True(m.Cold.FormerVendor));

        // The dead count in the state hash.
        ulong hash = world.StateHash();
        stored.Dead.Clear();
        Assert.NotEqual(hash, world.StateHash());
    }

    /// <summary>
    /// Two code mods, one whose veto throws, and a marked character that is dead in a living squad (Faithful): the other veto is still asked, about
    /// the dead one too, and keeps the squad. Catches one broken mod undoing what another keeps, and a dead member not asked about.
    /// </summary>
    [Fact]
    public void A_broken_veto_does_not_undo_another_that_keeps_a_dead_member()
    {
        var throws = new Throws();
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(FactionWildData(), 1, extra: [throws, veto]);
        using var __ = world;
        population.KeepWild = false;
        world.RunTicks(300);
        var (site, squad) = LoadedSquads(world, population, faction: true).First(x => x.Squad.Members.Count >= 2);
        var dead = squad.Members.Last(m => m != squad.Leader);
        var id = world.LastingIds.GetOrGive(dead);
        veto.Marked.Add(id);
        world.Characters.Cold(dead.Slot)!.DiedTick = world.Tick;

        Look(world, FarAway);

        Assert.True(throws.Asked > 0);
        Assert.Contains(Assert.Single(population.KeptWildOf(site)).Stored.Dead, m => m.Cold.LastingId == id);
        Assert.Contains(id, world.LastingIds.KeptIds());
    }

    /// <summary>
    /// With kept wild squads on, a sector that unloads past its count, slaves and all, is the same world after each move of the camera with a veto
    /// that keeps nothing as without one. Catches a veto, or being able to ask one, changing default play.
    /// </summary>
    [Fact]
    public void An_unload_past_the_sectors_count_is_the_same_without_a_veto_as_with_one_keeping_nothing()
    {
        var veto = new KeepsMarked();
        List<ulong> Run(params ITickSystem[] extra)
        {
            var (world, population) = WildWorld(WildData(), 1, extra: extra);
            using var __ = world;
            world.RunTicks(300);
            var loaded = LoadedSquads(world, population);
            var walkers = TwoFromElsewhere(loaded, loaded[0].Site);
                Gather(world, population, walkers, loaded[0].Site, loaded[0].Squad);
            Enslave(world, walkers[1].Squad, walkers[0].Squad);
            var hashes = new List<ulong>();
            foreach (var at in new[] { FarAway, Origin, Sector2, FarAway })
            {
                Look(world, at);
                hashes.Add(world.StateHash());
            }

            return hashes;
        }

        Assert.Equal(Run(), Run(veto));
        Assert.Contains(veto.Asks, a => a.Kind == RemovalKind.WildSquadDropped);
    }

    /// <summary>
    /// <see cref="LastingIds.KeptIds"/> lists the characters of the squads an unloaded wild site keeps, and with kept wild squads on (the default)
    /// the unload asks no veto. Catches a mod dropping the data of a character the game still keeps, as gone for good, and asks where nothing goes.
    /// </summary>
    [Fact]
    public void Kept_ids_include_the_squads_an_unloaded_wild_site_keeps()
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(FactionWildData(), 1, extra: veto);
        using var __ = world;
        world.RunTicks(300);
        var (site, squad) = LoadedSquads(world, population)[0];
        var id = world.LastingIds.GetOrGive(squad.Leader);

        Look(world, FarAway);

        Assert.True(KeepsId(population, site, id));
        Assert.True(world.LastingIds.Find(id).IsNone);
        Assert.Contains(id, world.LastingIds.KeptIds());
        Assert.DoesNotContain(veto.Asks, a => a.Kind == RemovalKind.WildSquadDropped);
    }

    /// <summary>
    /// Faithful, both ways round a save. Saved while its sector was unloaded, a squad a veto kept is written and comes back, the same character,
    /// after a load, and one dropped does not; saved while it was in the world, it comes back in it. Either way it is then a save's wild platoon,
    /// which the veto is asked about by its platoon id and keeps, stored, as it leaves (<see cref="RemovalKind.PlatoonDespawned"/>); loaded far
    /// from it, the veto finds its character in the save's record (<see cref="LastingIds.IdOf"/>) and keeps it past the orphan timer. Catches a
    /// kept squad or its lasting id lost by a save, and a mod's character deleted after a load.
    /// </summary>
    [Fact]
    public void A_vetoed_wild_squad_survives_a_save_and_a_load_either_side()
    {
        var veto = new KeepsMarked();
        var (world, population) = WildWorld(FactionWildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = false;
        world.RunTicks(300);
        var keptId = world.LastingIds.GetOrGive(LoadedSquads(world, population, faction: true)[0].Squad.Leader);
        veto.Marked.Add(keptId);
        Look(world, FarAway);
        Look(world, Origin);
        var inWorld = world.LastingIds.Find(keptId);
        var other = LoadedSquads(world, population, faction: true).Select(x => x.Squad).First(q => !q.Members.Contains(inWorld));
        var droppedId = world.LastingIds.GetOrGive(other.Leader);

        string root = SaveSamples.Temp("wild-veto");
        try
        {
            string inTheWorld = Path.Combine(root, "in", QuickSave.Name);
            SaveCapture.Capture(world, population.Data, new SaveClock(1, 13, 0)).Write(inTheWorld);
            Look(world, FarAway);
            Assert.Contains(keptId, world.LastingIds.KeptIds());
            string unloaded = Path.Combine(root, "out", QuickSave.Name);
            SaveCapture.Capture(world, population.Data, new SaveClock(1, 14, 0)).Write(unloaded);

            LoadAndLeave(unloaded, keptId, droppedId);
            LoadAndLeave(inTheWorld, keptId, null);
            LoadFarAway(unloaded, keptId, 1);
            LoadFarAway(unloaded, keptId, 4);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// Loads the save in <paramref name="folder"/> into a Faithful world with a veto keeping <paramref name="keptId"/>, brings it into the world and
    /// walks away: the veto keeps the platoon holding it, asked by that platoon's id, past the orphan timer, and the character is stored in it.
    /// <paramref name="droppedId"/> (when given) is not kept by the save.
    /// </summary>
    static void LoadAndLeave(string folder, LastingId keptId, LastingId? droppedId)
    {
        var veto = new KeepsMarked();
        veto.Marked.Add(keptId);
        var (world, population) = WildWorld(FactionWildData(), 1, extra: veto);
        using var __ = world;
        population.KeepWild = false;
        SaveLoader.Load(world, SaveGame.Load(folder), population.Data, new SaveLoadOptions { ApplyRelations = false });

        Assert.Contains(keptId, world.LastingIds.KeptIds());
        if (droppedId is { } dropped) Assert.DoesNotContain(dropped, world.LastingIds.KeptIds());

        world.RunTicks(300);
        int squad = SquadOf(world, keptId).Id;
        var platoon = Assert.Single(world.Platoons.All, p => p.SquadId == squad);

        Look(world, FarAway, 3600);   // past the 60 s orphan timer

        Assert.Contains(veto.Asks, a => a.Kind == RemovalKind.PlatoonDespawned && a.Platoon == platoon.Id);
        Assert.Contains(veto.Asks, a => a.Kind == RemovalKind.PlatoonOrphaned && a.Platoon == platoon.Id);
        Assert.Equal(platoon, world.Platoons.Find(platoon.Id));
        Assert.True(platoon.Saved is { StoredTick: >= 0 } || platoon.Stored is { StoredTick: >= 0 });
        Assert.True(world.LastingIds.Find(keptId).IsNone);
        Assert.Contains(keptId, world.LastingIds.KeptIds());
    }

    /// <summary>
    /// Loads the save in <paramref name="folder"/> into a Faithful world with a veto keeping <paramref name="keptId"/> and the camera far from its
    /// squad, on <paramref name="threads"/> threads: the save's platoon holding it stays off screen past the 60 s orphan timer (asked by its platoon
    /// id), and the character comes back when the camera does.
    /// </summary>
    static void LoadFarAway(string folder, LastingId keptId, int threads)
    {
        var veto = new KeepsMarked();
        veto.Marked.Add(keptId);
        var (world, population) = WildWorld(FactionWildData(), threads, extra: veto);
        using var __ = world;
        population.KeepWild = false;
        SaveLoader.Load(world, SaveGame.Load(folder), population.Data, new SaveLoadOptions { ApplyRelations = false });
        var platoon = Assert.Single(world.Platoons.All, p => p.Saved?.Members.Any(m => world.LastingIds.IdOf(m) == keptId) == true);

        Look(world, FarAway, 3600);

        Assert.Contains(veto.Asks, a => a.Kind == RemovalKind.PlatoonOrphaned && a.Platoon == platoon.Id);
        Assert.Equal(platoon, world.Platoons.Find(platoon.Id));
        Assert.True(world.LastingIds.Find(keptId).IsNone);
        Assert.Contains(keptId, world.LastingIds.KeptIds());

        Look(world, Origin);

        Assert.Equal(platoon.SquadId, SquadOf(world, keptId).Id);
    }
}
