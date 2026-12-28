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
    /// <summary>
    /// The dead of a squad an unloaded wild site keeps are saved with it, by the switch or a veto: after a load they lie where they did, dead, and
    /// the squad's living are alive, one of them its leader; a second save, before the squad was in the world again, still holds them. Catches a
    /// kept squad's dead lost by a save, and one written alive or as its squad's leader.
    /// </summary>
    [Theory]
    [InlineData(true)]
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