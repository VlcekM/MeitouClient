using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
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
using Meitou.Simulation.Locks;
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
            StandardParts parts = StandardParts.Population | StandardParts.Movement, ulong seed = 3, Func<float, float, float>? ground = null,
            params ITickSystem[] extra)
    {
        var walk = new OpenGroundWalkability(ground ?? SyntheticTown.Ground);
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

    // ---- a code mod drafting a homeless squad (PopulationSystem.DraftSquad) ----

    /// <summary>
    /// The Testfolk's sector squad nearest the origin, with the lasting id of its leader.
    /// </summary>
    static (int Site, Squad Squad, LastingId Id) Draftee(SimWorld world, PopulationSystem population)
    {
        var (site, squad) = LoadedSquads(world, population, faction: true).Where(x => x.Squad.TemplateId == "10-t")
            .MinBy(x => world.Characters.Previous[x.Squad.Leader.Slot].Position.LengthSquared());
        return (site, squad, world.LastingIds.GetOrGive(squad.Leader));
    }

    /// <summary>
    /// A drafted homeless squad is a loaded platoon of the mod's with the same characters where they stood, filed in no sector; the mod may hold and
    /// send it; it leaves the world as a stand-in that travels, with kept wild squads and roamers off too, and comes back as the same characters
    /// where it was sent. Catches a mod's squad that stays tied to its sector, or is dropped or replaced off screen.
    /// </summary>
    [Fact]
    public void A_drafted_homeless_squad_travels_off_screen_and_comes_back_itself()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        population.KeepWild = false;
        population.KeepRoamers = false;
        world.RunTicks(300);
        var (site, squad, id) = Draftee(world, population);
        var members = squad.Members.Select(m => world.LastingIds.GetOrGive(m)).ToArray();
        var stood = squad.Members.Select(m => world.Characters.Previous[m.Slot].Position).ToArray();

        int platoon = population.DraftSquad(world, squad.Leader);

        var p = world.Platoons.Find(platoon)!;
        Assert.Equal((PlatoonState.Loaded, squad.Id, -1, squad.Faction), (p.State, p.SquadId, p.Origin, p.Faction));
        Assert.True(p.ModSpawned);
        Assert.Equal(platoon, squad.PlatoonId);
        Assert.DoesNotContain(squad.Id, population.WildSquadsOf(site));
        Assert.Equal(stood, squad.Members.Select(m => world.Characters.Previous[m.Slot].Position));
        Assert.Equal(platoon, population.DraftSquad(world, squad.Members[^1]));

        Assert.True(PopulationSystem.HoldPlatoon(world, platoon, "test.mod", true));
        Look(world, FarAway);
        Assert.Equal(PlatoonState.Unloaded, p.State);
        Assert.Empty(population.KeptWildOf(site));
        var from = p.Position;
        var goal = from + new Vector2(20000, 0);
        Assert.True(PopulationSystem.SendPlatoon(world, platoon, "test.mod", goal));
        world.RunTicks(3000);
        Assert.Same(p, world.Platoons.Find(platoon));
        Assert.True(Vector2.Distance(p.Position, goal) < Vector2.Distance(from, goal) - 500, $"{from} to {p.Position}");

        // let go, it stays where it is
        Assert.True(PopulationSystem.SendPlatoon(world, platoon, "test.mod", null));
        Assert.True(PopulationSystem.HoldPlatoon(world, platoon, "test.mod", false));
        var let = p.Position;
        world.RunTicks(3000);
        Assert.Equal(let, p.Position);

        Look(world, new Vector3(p.Position.X, 300, p.Position.Y));
        Assert.Equal(PlatoonState.Loaded, p.State);
        Assert.Equal(members, SquadOf(world, id).Members.Select(m => world.LastingIds.GetOrGive(m)));
    }

    /// <summary>
    /// A drafted squad saved in the world comes back from the save as the mod's platoon, held as it was, with the same characters.
    /// Catches a draft forgotten by a save, or a squad with no home that a save leaves out.
    /// </summary>
    [Fact]
    public void A_drafted_homeless_squad_is_the_mods_platoon_after_a_load()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, squad, id) = Draftee(world, population);
        int count = squad.Members.Count;
        int platoon = population.DraftSquad(world, squad.Leader);
        Assert.True(PopulationSystem.HoldPlatoon(world, platoon, "test.mod", true));

        Loaded(world, population, null, (again, wild, save) =>
        {
            var p = Assert.Single(again.Platoons.All, x => x.Saved?.Members.Any(m => again.LastingIds.IdOf(m) == id) == true);
            Assert.Equal((true, -1), (p.ModSpawned, p.Origin));
            Assert.Equal("test.mod", p.HoldOwner);
            again.RunTicks(300);
            var back = SquadOf(again, id);
            Assert.Equal((p.Id, count), (back.PlatoonId, back.Members.Count));
            Assert.Equal(p.Id, wild.DraftSquad(again, back.Leader));
        });
    }

    /// <summary>
    /// A drafted squad, new or a save's own, saved while it is on its way goes on from where it was, its characters with it, and comes into the
    /// world there on ground it can walk on. Catches a load that puts it, or its characters, back where it set out, or stands them in a lake.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_drafted_squad_saved_on_its_way_goes_on_from_there(bool saves)
    {
        const float lakeRadius = 40;
        Vector2? lake = null;
        float Ground(float x, float z) =>
            lake is { } l && Vector2.Distance(l, new Vector2(x, z)) < lakeRadius ? WorldWater.Height - 100 : SyntheticTown.Ground(x, z);
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, _, id) = Draftee(world, population);

        if (saves) Loaded(world, population, null, (again, wild, save) => Sent(again, wild, save));
        else Sent(world, population, null);

        void Sent(SimWorld first, PopulationSystem wild, LoadedSave? save)
        {
            wild.KeepWild = false;
            first.RunTicks(300);
            var squad = SquadOf(first, id);
            int own = squad.PlatoonId;
            var members = squad.Members.Select(m => first.LastingIds.GetOrGive(m)).ToArray();
            var p = first.Platoons.Find(wild.DraftSquad(first, squad.Leader))!;
            Assert.Equal(saves, p.Id == own);   // a save's squad keeps the platoon it has
            Assert.True(PopulationSystem.HoldPlatoon(first, p.Id, "test.mod", true));
            Look(first, FarAway);
            Assert.Equal(PlatoonState.Unloaded, p.State);
            var from = p.Position;
            var goal = from + new Vector2(20000, 0);
            Assert.True(PopulationSystem.SendPlatoon(first, p.Id, "test.mod", goal));
            first.RunTicks(3000);
            var at = p.Position;
            Assert.True(at.X > from.X + 500, $"{from} to {at}");

            Loaded(first, wild, save, (second, wild2, save2) =>
            {
                Look(second, FarAway, 1);
                var on = Drafted(second);
                Assert.True(Vector2.Distance(at, on.Position) < 1, $"{at} saved, {on.Position} loaded");
                second.RunTicks(3000);
                Assert.True(on.Position.X > at.X + 500, $"{at} to {on.Position}");
                at = on.Position;

                // and once more, from a save that was itself loaded on the way
                Loaded(second, wild2, save2, (third, wild3, save3) =>
                {
                    var last = Drafted(third);
                    Assert.True(Vector2.Distance(at, last.Position) < 1, $"{at} saved, {last.Position} loaded");
                    Assert.True(PopulationSystem.SendPlatoon(third, last.Id, "test.mod", null));
                    lake = at;
                    Look(third, new Vector3(at.X, 300, at.Y));

                    var back = SquadOf(third, id);
                    Assert.Equal(last.Id, back.PlatoonId);
                    Assert.Equal(members, back.Members.Select(m => third.LastingIds.GetOrGive(m)));
                    var stood = Places(third, back);
                    foreach (var place in stood)
                        Assert.True(Vector2.Distance(at, place) is >= lakeRadius - 1 and < 400, $"{place}, sent to {at}");

                    // saved where it stands now, it is there again
                    Loaded(third, wild3, save3, (fourth, _, _) =>
                    {
                        Look(fourth, new Vector3(at.X, 300, at.Y), 1);
                        for (int i = 0; i < 900 && Drafted(fourth).State != PlatoonState.Loaded; i++) fourth.RunTicks(1);
                        fourth.RunTicks(2);   // its members can be found by their ids
                        foreach (var (was, now) in stood.Zip(Places(fourth, SquadOf(fourth, id))))
                            Assert.True(Vector2.Distance(was, now) < 60, $"{was} saved, {now} loaded");   // the first steps it takes
                    }, ground: Ground, edit: g => Assert.DoesNotContain(g.Platoons, x => x.Record.Vector3S.ContainsKey(SavedPlatoon.GuestAnchorKey)));
                }, ground: Ground);
            });
        }

        static Vector2[] Places(SimWorld w, Squad squad) =>
            [.. squad.Members.Select(m => w.Characters.Previous[m.Slot].Position).Select(p => new Vector2(p.X, p.Z))];

        Platoon Drafted(SimWorld w) => Assert.Single(w.Platoons.All, x => x.Saved?.Members.Any(m => w.LastingIds.IdOf(m) == id) == true);
    }

    /// <summary>
    /// Sectors make new squads once a mod drafted those the save brought back to them.
    /// Catches drafted squads that keep their old places, so the country they left stays emptier.
    /// </summary>
    [Fact]
    public void Sectors_make_squads_in_the_places_of_a_saves_drafted_ones()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);

        (int Made, int Taken) Fill(bool draft)
        {
            int made = 0, taken = 0;
            Loaded(world, population, null, (again, wild, _) =>
            {
                again.RunTicks(300);
                foreach (var p in again.Platoons.All.Where(p => p is { Saved.Wild: WildKind.Sector, State: PlatoonState.Loaded }).ToArray())
                {
                    if (draft) Assert.Equal(p.Id, wild.DraftSquad(again, again.Squads.Find(p.SquadId)!.Leader));
                    taken++;
                }

                Look(again, FarAway);
                Look(again, Origin);
                made = LoadedSquads(again, wild).Count;
            });
            return (made, taken);
        }

        var (left, saved) = Fill(false);
        Assert.True(saved > 0);
        var (filled, drafted) = Fill(true);
        Assert.Equal(saved, drafted);
        // not all: those loaded weigh on what is made
        Assert.True(filled > left, $"{filled} made with the save's {saved} drafted, {left} without");
    }

    /// <summary>
    /// Each squad a mod may not draft is refused with the world as it was (the same state hash). Catches a refusal that leaves a squad half taken.
    /// </summary>
    [Fact]
    public void A_refused_draft_changes_nothing()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population, faction: true);
        var (squad, other) = (loaded[0].Squad, loaded[1].Squad);
        var town = world.Squads.All.First(s => s.Town >= 0 && s.Members.Count > 0);
        var nest = population.WildSites.Where(s => s.Kind == WildKind.Nest).SelectMany(s => population.WildSquadsOf(s.Index))
            .Select(i => world.Squads.Find(i)!).First(s => s.Members.Count > 0);

        void Refused(CharacterId member)
        {
            ulong before = world.StateHash();
            Assert.Equal(-1, population.DraftSquad(world, member));
            Assert.Equal(before, world.StateHash());
        }

        Refused(CharacterId.None);
        Refused(town.Leader);
        Refused(nest.Leader);

        Enslave(world, other, squad);
        Refused(squad.Leader);   // a master
        Refused(other.Leader);   // his slaves
        foreach (var m in other.Members) (world.Characters.Cold(m.Slot)!.SlaveState, world.Characters.Cold(m.Slot)!.SlaveMaster) = (0, -1);

        other.SlaveCreated = true;
        Refused(other.Leader);   // his slaves' squad, though set free
        other.SlaveCreated = false;

        var board = squad.Ai;
        squad.Ai = new Blackboard([new(0, new AiPackage { Id = "p", Name = "occupy", Signal = 30, Roles = [[], [], [], [], []] })]);
        squad.Ai.Update();
        Assert.Equal(PackageClass.OccupyTown, squad.Ai.CurrentClass);
        Refused(squad.Leader);
        squad.Ai = board;

        foreach (var m in other.Members) world.Characters.Cold(m.Slot)!.InSomething = HeldState.Imprisoned;
        Refused(other.Leader);   // nobody in it is free to go
        foreach (var m in other.Members) world.Characters.Cold(m.Slot)!.InSomething = HeldState.None;

        Kill(world, other);
        Refused(other.Leader);

        var phase = world.Characters.Phase;
        world.Characters.Phase = TablePhase.Parallel;
        Assert.Equal(-1, population.DraftSquad(world, squad.Leader));
        world.Characters.Phase = phase;
        Assert.NotEqual(-1, population.DraftSquad(world, squad.Leader));

        // One of no faction is never saved: it would be gone after a load.
        var (plain, wild) = WildWorld(WildData(), 1);
        using var ___ = plain;
        plain.RunTicks(300);
        var lone = LoadedSquads(plain, wild).First(x => x.Squad.Faction < 0).Squad;
        ulong hash = plain.StateHash();
        Assert.Equal(-1, wild.DraftSquad(plain, lone.Leader));
        Assert.Equal(hash, plain.StateHash());
    }

    /// <summary>
    /// After a load every squad has a platoon: a town's, a nest's and a homeless one on a campaign or the player's are refused still. Catches a mod
    /// taking over any squad once the game was saved and loaded.
    /// </summary>
    [Fact]
    public void A_save_does_not_make_other_squads_draftable()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, squad, id) = Draftee(world, population);
        var freed = LoadedSquads(world, population, faction: true).First(x => x.Squad != squad).Squad;
        var freedId = world.LastingIds.GetOrGive(freed.Leader);
        freed.SlaveCreated = true;   // a slaver's squad, though set free

        Loaded(world, population, null, (again, wild, _) =>
        {
            again.RunTicks(300);
            Assert.Equal(-1, wild.DraftSquad(again, SquadOf(again, freedId).Leader));
            int asked = 0;
            foreach (var p in again.Platoons.All.Where(p => p is { State: PlatoonState.Loaded, Saved: { Wild: not WildKind.Sector } }).ToArray())
            {
                var other = again.Squads.Find(p.SquadId)!;
                if (other.Members.Count == 0) continue;

                asked++;
                Assert.Equal(-1, wild.DraftSquad(again, other.Leader));
                Assert.False(p.ModSpawned);
            }

            Assert.True(asked > 1, $"{asked} asked");
            var back = SquadOf(again, id);
            var own = again.Platoons.Find(back.PlatoonId)!;
            own.Campaign = new CampaignInstance { Faction = back.Faction, Id = 1, CampaignId = "95-t" };
            Assert.Equal(-1, wild.DraftSquad(again, back.Leader));
            own.Campaign = null;
            own.SeparatedFromSquad = back.Id;   // members split off a squad go back to it
            Assert.Equal(-1, wild.DraftSquad(again, back.Leader));
            own.SeparatedFromSquad = -1;
            own.State = PlatoonState.Activating;   // still being made: its slaves come last
            Assert.Equal(-1, wild.DraftSquad(again, back.Leader));
            own.State = PlatoonState.Loaded;

            var member = again.Characters.Cold(back.Leader.Slot)!;
            int player = wild.Data.PlayerFaction;
            var players = new Squad { Id = again.Squads.NextId(), TemplateId = back.TemplateId, Faction = player, PlatoonId = own.Id };
            players.Members.Add(back.Leader);
            again.Squads.Add(players);
            member.SquadId = players.Id;
            Assert.Equal(-1, wild.DraftSquad(again, back.Leader));
            member.SquadId = back.Id;
            Assert.Equal(own.Id, wild.DraftSquad(again, back.Leader));
        });
    }

    /// <summary>
    /// Asked again for a drafted squad, whatever has become of it, a mod is given the same platoon. Catches a second mod told that the squad cannot
    /// be drafted, though it is.
    /// </summary>
    [Fact]
    public void A_drafted_squad_is_the_same_platoon_when_asked_again()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var loaded = LoadedSquads(world, population, faction: true);
        var (squad, other) = (loaded[0].Squad, loaded[1].Squad);
        int platoon = population.DraftSquad(world, squad.Leader);
        Assert.NotEqual(-1, platoon);

        Enslave(world, other, squad);
        Assert.Equal(platoon, population.DraftSquad(world, squad.Leader));
        Kill(world, squad);
        Assert.Equal(platoon, population.DraftSquad(world, squad.Members[0]));
    }

    /// <summary>
    /// A mod's fight rule cannot draft while the off-screen fights are settled. Catches a platoon added to the list the fights go through.
    /// </summary>
    [Fact]
    public void A_draft_waits_while_the_offscreen_fights_are_settled()
    {
        var raiders = Rec("96-t", FcsRecordType.Faction, "Raiders");
        raiders.Ints["default relation"] = -100;
        var data = WildData(changePatrol: t => t.References["faction"] = [new FcsReference("20-t", 0, 0, 0)], extra: raiders);
        var rule = new DraftingRule();
        var (world, population) = WildWorld(data, 1, extra: rule);
        using var __ = world;
        world.RunTicks(300);
        var (_, squad, _) = Draftee(world, population);
        rule.Draft = () => population.DraftSquad(world, squad.Leader);
        foreach (int faction in new[] { data.FactionIndex("20-t"), data.FactionIndex("96-t") })
        {
            int fighters = population.SpawnPlatoon(world, faction, "10-t", 0, new Vector2(20000, 20000), 0, 50);
            Assert.True(PopulationSystem.HoldPlatoon(world, fighters, true));
        }

        world.RunTicks(600);

        Assert.Equal(-1, rule.Drafted);
        Assert.NotEqual(-1, population.DraftSquad(world, squad.Leader));
    }

    /// <summary>
    /// An off-screen fight rule that tries a draft when it is asked, and lets the fight go on.
    /// </summary>
    sealed class DraftingRule : ITickSystem, IOffscreenFightRule
    {
        /// <summary>
        /// The draft to try, once the world runs.
        /// </summary>
        public Func<int>? Draft { get; set; }

        /// <summary>
        /// What the draft gave (null: never asked).
        /// </summary>
        public int? Drafted { get; private set; }

        /// <inheritdoc/>
        public OffscreenFightVerdict Judge(SimWorld world, Platoon first, Platoon second)
        {
            Drafted ??= Draft?.Invoke();
            return OffscreenFightVerdict.Fight;
        }
    }

    /// <summary>
    /// <see cref="FactionWildData"/> with a trader campaign the Testfolk run against their own town, wanting <paramref name="men"/> men,
    /// led by <paramref name="leader"/>.
    /// </summary>
    static PopulationData CampaignWildData(int men, string? leader = null)
    {
        var campaign = Rec("95-t", FcsRecordType.FactionCampaign, "Visit");
        campaign.Ints["num forces"] = men;
        campaign.Ints["key"] = (int)CampaignKey.TraderVisit;
        if (leader is not null) campaign.References["special leader"] = [new FcsReference(leader, 0, 0, 0)];
        return WildData(changePatrol: t => t.References["faction"] = [new FcsReference("20-t", 0, 0, 0)], extra: campaign);
    }

    /// <summary>
    /// A campaign leaves a drafted squad to its mod, where it takes a homeless one of a sector. Catches a mod's squad
    /// marched off by its faction.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_campaign_leaves_a_drafted_squad_alone(bool drafts)
    {
        var (world, population) = WildWorld(CampaignWildData(1), 1);
        using var __ = world;
        world.RunTicks(300);
        var squads = LoadedSquads(world, population, faction: true).Where(x => x.Squad.TemplateId == "10-t").Select(x => x.Squad).ToArray();
        if (drafts)
            foreach (var squad in squads) Assert.NotEqual(-1, population.DraftSquad(world, squad.Leader));

        Assert.True(population.RequestCampaign(world, squads[0].Faction, "95-t", CampaignTown.OfSite(0)));
        bool taken = false;
        for (int i = 0; i < 40 && !taken; i++)
        {
            world.RunTicks(15);
            taken = squads.Any(s => world.Platoons.Find(s.PlatoonId)?.Campaign is not null);
        }

        Assert.Equal(!drafts, taken);
    }

    /// <summary>
    /// A drafted squad, new or a save's own, saved with only its dead stays dead after a load, though its template regenerates. Catches the load
    /// making strangers of its template into the mod's platoon.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_drafted_squad_of_only_dead_is_not_made_afresh_by_a_load(bool saves)
    {
        var (world, population) = WildWorld(WildData(changePatrol: Regenerating), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, _, id) = Draftee(world, population);

        if (saves) Loaded(world, population, null, (again, wild, save) => Dead(again, wild, save), Regenerating);
        else Dead(world, population, null);

        void Dead(SimWorld first, PopulationSystem wild, LoadedSave? save)
        {
            first.RunTicks(300);
            Assert.NotEqual(-1, wild.DraftSquad(first, SquadOf(first, id).Leader));
            Loaded(first, wild, save, (again, _, _) =>
            {
                var p = Assert.Single(again.Platoons.All, x => x.ModSpawned);
                // These worlds have no bodies: the dead are written into the save's medical records.
                foreach (var m in p.Saved!.Members)
                {
                    m.Source.Medical ??= new FcsRecord { StringId = "", Name = "", RecordType = FcsRecordType.MedicalState };
                    m.Source.Medical.Bools["dead"] = true;
                }

                again.RunTicks(300);
                Assert.False(p.Regenerate);
                Look(again, FarAway);
                Look(again, Origin);
                Assert.DoesNotContain(again.Squads.All, s => s.PlatoonId == p.Id && s.Members.Any(m => again.Characters.Cold(m.Slot)!.DiedTick < 0));
            }, Regenerating);
        }

        static void Regenerating(FcsRecord t)
        {
            t.References["faction"] = [new FcsReference("20-t", 0, 0, 0)];
            t.Bools["regenerates"] = true;
            t.References.Remove("animals");   // the synthetic dog has no race, so no medical record
        }
    }

    /// <summary>
    /// A campaign whose <c>special leader</c> is in a drafted squad goes without, where it takes him from the platoon of a save. Catches a mod's
    /// squad led off by its faction, and dropped into a sector, its platoon gone, when the campaign ends.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_campaign_does_not_take_its_leader_from_a_drafted_squad(bool drafts)
    {
        PopulationData Data() => CampaignWildData(1, leader: "3-t");
        var (world, population) = WildWorld(Data(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, _, id) = Draftee(world, population);

        Loaded(world, population, null, (again, wild, _) =>
        {
            again.RunTicks(300);
            var squad = SquadOf(again, id);
            Assert.Equal("3-t", again.Characters.Cold(squad.Leader.Slot)!.RecordId);
            var p = again.Platoons.Find(squad.PlatoonId)!;
            if (drafts) Assert.Equal(p.Id, wild.DraftSquad(again, squad.Leader));
            Look(again, FarAway, 3000);
            Assert.Equal(PlatoonState.Unloaded, p.State);
            foreach (var other in again.Platoons.All.Where(o => o != p).ToArray()) again.Platoons.Remove(other.Id, PlatoonGone.Other);

            Assert.True(wild.RequestCampaign(again, p.Faction, "95-t", CampaignTown.OfSite(0)));
            bool taken = false;
            for (int k = 0; k < 40 && !taken; k++)
            {
                again.RunTicks(15);
                taken = p.Campaign is not null;
            }

            Assert.Equal(!drafts, taken);
        }, data: Data);
    }

    /// <summary>
    /// A drafted squad a save brought back and is sent on, saved again before anyone sees it, is where it had got to after the load, its characters
    /// with it: also while its characters are being made. Catches one put back at the place it was first saved, or its characters left there.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_drafted_squad_saved_on_its_way_twice_is_where_it_had_got_to(bool making)
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, squad, id) = Draftee(world, population);
        Assert.True(PopulationSystem.HoldPlatoon(world, population.DraftSquad(world, squad.Leader), "test.mod", true));
        Look(world, FarAway);

        Loaded(world, population, null, (first, wild, save) =>
        {
            var p = Mine(first);
            Look(first, FarAway, 1);
            Assert.True(PopulationSystem.SendPlatoon(first, p.Id, "test.mod", p.Position + new Vector2(20000, 0)));
            var from = p.Position;
            first.RunTicks(3000);
            Assert.True(p.Position.X > from.X + 500, $"{from} to {p.Position}");
            if (making) p.State = PlatoonState.Activating;   // these worlds make characters at once, a game on another thread

            Loaded(first, wild, save, (second, _, _) =>
            {
                Assert.True(Vector2.Distance(p.Position, Mine(second).Position) < 1, $"{p.Position} saved, {Mine(second).Position} loaded");
                ComesBackAt(second, p.Position, id);
            });
        });
    }

    /// <summary>
    /// A drafted squad saved in the world by an older Meitou, which leaves the place it once set out from in the save, comes back where it stands.
    /// Catches characters moved by a trip they already made.
    /// </summary>
    [Fact]
    public void A_drafted_squad_an_older_version_saved_stands_where_it_stood()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, squad, id) = Draftee(world, population);
        var p = world.Platoons.Find(population.DraftSquad(world, squad.Leader))!;
        Assert.True(PopulationSystem.HoldPlatoon(world, p.Id, "test.mod", true));
        world.RunTicks(30);
        var at = p.Position;

        Loaded(world, population, null, (again, _, _) => ComesBackAt(again, at, id), edit: save =>
        {
            var record = Assert.Single(save.Platoons, x => ModPlatoonSave.Spawned(x.Record)).Record;
            Assert.False(record.Vector3S.ContainsKey(SavedPlatoon.GuestAnchorKey));
            record.Vector3S[SavedPlatoon.GuestAnchorKey] = new Vector3(at.X - 5000, 0, at.Y);
        });
    }

    /// <summary>
    /// A squad a mod made is saved as any traveller, its characters where they left (docs/simulation.md "Hand-off"). Catches the drafted squads'
    /// rule changing the platoons mods have had all along.
    /// </summary>
    [Fact]
    public void A_mods_own_spawn_is_saved_as_before()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        int id = population.SpawnPlatoon(world, population.Data.FactionIndex("20-t"), "10-t", 0, new Vector2(500, 500), 0, 50);
        Assert.True(PopulationSystem.HoldPlatoon(world, id, "test.mod", true));
        world.RunTicks(300);
        Look(world, FarAway);
        Assert.NotNull(world.Platoons.Find(id)!.Stored);

        Loaded(world, population, null, (again, _, _) => Mine(again), edit: save => Assert.False(
            Assert.Single(save.Platoons, x => ModPlatoonSave.Spawned(x.Record)).Record.Vector3S.ContainsKey(SavedPlatoon.GuestAnchorKey)));
    }

    /// <summary>
    /// The one platoon of a mod's.
    /// </summary>
    static Platoon Mine(SimWorld world) => Assert.Single(world.Platoons.All, x => x.ModSpawned);

    /// <summary>
    /// Lets the mod's platoon go where it is and looks there: the character <paramref name="id"/> stands near <paramref name="at"/>.
    /// </summary>
    static void ComesBackAt(SimWorld world, Vector2 at, LastingId id)
    {
        Assert.True(PopulationSystem.SendPlatoon(world, Mine(world).Id, "test.mod", null));
        Look(world, new Vector3(at.X, 300, at.Y));
        var stands = world.Characters.Previous[world.LastingIds.Find(id).Slot].Position;
        Assert.True(Vector2.Distance(at, new Vector2(stands.X, stands.Z)) < 400, $"{at} saved, stands at {stands}");
    }

    /// <summary>
    /// A drafted squad, new or a save's own, sent out of a town while off screen is in that town no more. Catches a save's squad that still counts
    /// its stay in the town it left.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_drafted_squad_sent_out_of_a_town_has_left_it(bool saves)
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, _, id) = Draftee(world, population);
        if (saves) Loaded(world, population, null, (again, wild, _) => Sent(again, wild));
        else Sent(world, population);

        void Sent(SimWorld w, PopulationSystem wild)
        {
            w.RunTicks(300);
            var p = w.Platoons.Find(wild.DraftSquad(w, SquadOf(w, id).Leader))!;
            Look(w, FarAway, 3000);
            Assert.Equal(PlatoonState.Unloaded, p.State);
            p.Stay = new Meitou.Simulation.Ai.TownStay(CampaignTown.OfSite(0), 1);
            Assert.True(PopulationSystem.HoldPlatoon(w, p.Id, "test.mod", true));
            Assert.True(PopulationSystem.SendPlatoon(w, p.Id, "test.mod", p.Position + new Vector2(20000, 0)));
            w.RunTicks(3000);
            Assert.Null(p.Stay);
        }
    }

    /// <summary>
    /// A master is refused also while his slaves are kept by a sector out of the world. Catches a draft that takes him from slaves it cannot see.
    /// </summary>
    [Fact]
    public void A_master_whose_slaves_a_sector_keeps_is_refused()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        int site = population.WildSites.First(s => s.Kind == WildKind.Sector && s.Zone == new ZoneCoordinate(31, 32)).Index;
        var loaded = LoadedSquads(world, population, faction: true);
        var master = loaded.First(x => x.Site == site).Squad;
        var slaves = loaded.First(x => x.Site != site).Squad;
        Look(world, Sector2);
        Assert.Equal(SiteStatus.Loaded, population.WildStatusOf(site));
        var kept = population.StoredSquads(world).First(s => s.SquadId == slaves.Id);
        Assert.NotEqual(-1, population.DraftSquad(world, loaded.First(x => x.Site == site && x.Squad != master).Squad.Leader));

        foreach (var m in kept.Members) (m.Cold.SlaveState, m.Cold.SlaveMaster) = (1, master.Id);

        Assert.Equal(-1, population.DraftSquad(world, master.Leader));
    }

    /// <summary>
    /// The same after a load, while the save's slaves are not made yet, but not for those who ran from him. Catches a master taken as the game comes
    /// back, before his slaves do.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_master_whose_slaves_a_save_has_not_brought_back_yet_is_refused(byte state)
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var near = LoadedSquads(world, population, faction: true).Select(x => x.Squad)
            .OrderBy(s => world.Characters.Previous[s.Leader.Slot].Position.LengthSquared()).ToArray();
        var (master, slaves) = (near[0], near[1]);
        var (masterId, slaveId) = (world.LastingIds.GetOrGive(master.Leader), world.LastingIds.GetOrGive(slaves.Leader));
        Enslave(world, slaves, master);
        foreach (var m in slaves.Members)
            (world.Characters.Cold(m.Slot)!.SlaveOwner, world.Characters.Cold(m.Slot)!.SlaveState) = (master.Faction, state);

        Loaded(world, population, null, (again, wild, _) =>
        {
            var theirs = Assert.Single(again.Platoons.All, x => x.Saved?.Members.Any(m => again.LastingIds.IdOf(m) == slaveId) == true);
            theirs.Position = new Vector2(FarAway.X, FarAway.Z);
            again.RunTicks(300);
            Assert.Equal(PlatoonState.Unloaded, theirs.State);
            Assert.Equal(state == 1, wild.DraftSquad(again, SquadOf(again, masterId).Leader) == -1);
        });
    }

    /// <summary>
    /// The same for slaves made since the load who still wait for the master their save names (the captive system, not in these worlds, gives him to
    /// them), beside him or out of the world again. Catches a master taken in the moment before they are his.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_master_whose_slaves_wait_for_him_after_a_load_is_refused(bool left)
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var near = LoadedSquads(world, population, faction: true).Select(x => x.Squad)
            .OrderBy(s => world.Characters.Previous[s.Leader.Slot].Position.LengthSquared()).ToArray();
        var (master, slaves) = (near[0], near[1]);
        var (masterId, slaveId) = (world.LastingIds.GetOrGive(master.Leader), world.LastingIds.GetOrGive(slaves.Leader));
        Enslave(world, slaves, master);
        foreach (var m in slaves.Members) world.Characters.Cold(m.Slot)!.SlaveOwner = master.Faction;

        Loaded(world, population, null, (again, wild, _) =>
        {
            Platoon Of(LastingId id) => Assert.Single(again.Platoons.All, x => x.Saved?.Members.Any(m => again.LastingIds.IdOf(m) == id) == true);
            var (his, theirs) = (Of(masterId), Of(slaveId));
            if (left) his.Position = new Vector2(FarAway.X, FarAway.Z);
            again.RunTicks(300);
            Assert.Equal(PlatoonState.Loaded, theirs.State);
            if (left) Look(again, FarAway, 3000);
            Assert.Equal((PlatoonState.Loaded, left ? PlatoonState.Unloaded : PlatoonState.Loaded), (his.State, theirs.State));
            Assert.Same(theirs, again.Platoons.Find(theirs.Id));
            Assert.All(theirs.Saved!.Members, m => Assert.True(m.Cold is null or { SlaveMaster: < 0 }));

            Assert.Equal(-1, wild.DraftSquad(again, SquadOf(again, masterId).Leader));
        });
    }

    /// <summary>
    /// The same for a new squad and slaves a save brought, seen since and out of the world again. Catches a draft that goes by what the save said of
    /// them, or asks only of the squads a save names.
    /// </summary>
    [Fact]
    public void A_master_whose_saved_slaves_left_the_world_is_refused()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);

        Loaded(world, population, null, (again, wild, _) =>
        {
            again.RunTicks(300);
            Look(again, FarAway, 3000);
            var slaves = again.Platoons.All.First(p => p is { State: PlatoonState.Unloaded, Saved: { Wild: WildKind.Sector } sp }
                && sp.Members[0].Cold is not null);
            slaves.Position = new Vector2(-60000, -60000);
            Look(again, Origin);
            var master = LoadedSquads(again, wild, faction: true).First(x => x.Squad.PlatoonId < 0).Squad;
            Assert.Equal(PlatoonState.Unloaded, slaves.State);
            foreach (var m in slaves.Saved!.Members) (m.Cold!.SlaveState, m.Cold.SlaveMaster) = (1, master.Id);
            Assert.Equal(-1, wild.DraftSquad(again, master.Leader));
            foreach (var m in slaves.Saved.Members) m.Cold!.SlaveState = 0;
            Assert.NotEqual(-1, wild.DraftSquad(again, master.Leader));
        });
    }

    /// <summary>
    /// A save's drafted squad that is hired follows its employer off screen once its mod lets it go. Catches hired guards who stand where the mod
    /// left them.
    /// </summary>
    [Fact]
    public void A_hired_drafted_squad_let_go_follows_its_employer()
    {
        var hired = Rec("97-t", FcsRecordType.AiPackage, "Hired");
        (hired.Ints["signal func"], hired.Ints["unloaded func"]) = (12, (int)PlatoonJob.TravelTarget);
        PopulationData Data() => WildData(changePatrol: t => t.References["faction"] = [new FcsReference("20-t", 0, 0, 0)], extra: hired);
        var (world, population) = WildWorld(Data(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, _, id) = Draftee(world, population);

        Loaded(world, population, null, (again, wild, _) =>
        {
            again.RunTicks(300);
            var p = again.Platoons.Find(wild.DraftSquad(again, SquadOf(again, id).Leader))!;
            Look(again, FarAway, 3000);
            Assert.Equal(PlatoonState.Unloaded, p.State);
            var employer = again.Characters.Spawn(
                new CharacterHot { Position = new Vector3(p.Position.X + 20000, 300, p.Position.Y), Health = 100 },
                new CharacterCold { Name = "Boss" }, 0);
            p.Saved!.Ai = new AiSave("97-t", 1e9, null) { Target = employer };
            var from = p.Position;
            again.RunTicks(3000);
            Assert.True(p.Position.X > from.X + 500, $"{from} to {p.Position}");
        }, data: Data);
    }

    /// <summary>
    /// A drafted squad may change faction, one a save brought back too, and keeps it through the next save. Catches a rule for the squads of wild
    /// sites that still binds a mod's.
    /// </summary>
    [Fact]
    public void A_saves_drafted_squad_may_defect()
    {
        var (world, population) = WildWorld(FactionWildData(), 1);
        using var __ = world;
        world.RunTicks(300);
        var (_, _, id) = Draftee(world, population);

        Loaded(world, population, null, (again, wild, save) =>
        {
            again.RunTicks(300);
            var squad = SquadOf(again, id);
            int to = wild.Data.FactionIndex("53-t");
            Assert.False(wild.DefectSquad(again, squad.Id, to));   // a sector's
            Assert.NotEqual(-1, wild.DraftSquad(again, squad.Leader));
            Assert.True(wild.DefectSquad(again, squad.Id, to));

            Loaded(again, wild, save, (last, _, _) => Assert.Equal(to, Assert.Single(last.Platoons.All, x => x.ModSpawned).Faction));
        });
    }

    /// <summary>
    /// Saves <paramref name="world"/> over <paramref name="loaded"/>, the save it came from (null: a new game), and hands <paramref name="check"/>
    /// a new world that loaded it, with its save, its data <see cref="FactionWildData"/> or with <paramref name="changePatrol"/>
    /// or <paramref name="data"/>. <paramref name="edit"/> changes the save first.
    /// </summary>
    static void Loaded(SimWorld world, PopulationSystem population, LoadedSave? loaded,
            Action<SimWorld, PopulationSystem, LoadedSave> check, Action<FcsRecord>? changePatrol = null, Func<float, float, float>? ground = null,
            Func<PopulationData>? data = null, Action<SaveGame>? edit = null)
    {
        string root = SaveSamples.Temp("wild-draft");
        try
        {
            string folder = Path.Combine(root, QuickSave.Name);
            SaveCapture.Capture(world, population.Data, new SaveClock(1, 13, 0), loaded).Write(folder);
            var content = data is not null ? data() : changePatrol is null ? FactionWildData() : WildData(changePatrol);
            var (again, wild) = WildWorld(content, 1, ground: ground);
            using var __ = again;
            var game = SaveGame.Load(folder);
            edit?.Invoke(game);
            var save = SaveLoader.Load(again, game, wild.Data, new SaveLoadOptions { ApplyRelations = false });
            check(again, wild, save);
        }
        finally
        {
            Directory.Delete(root, true);
        }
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