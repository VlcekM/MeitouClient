using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using static Meitou.Tests.Save.SaveSamples;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// The defection calls for code mods (docs/modding.md, <c>PopulationSystem.Defect</c> and <c>DefectSquad</c>) on the synthetic town, with a second
/// NPC faction to defect to.
/// </summary>
public class DefectionTests
{
    /// <summary>
    /// The synthetic town's faction (<c>20-t</c>, Testfolk).
    /// </summary>
    const string Town = "20-t";

    /// <summary>
    /// The faction defectors go to (<c>95-t</c>, Testfolk (Vassal)): a copy of the town's faction, as a mod's vassal is.
    /// </summary>
    const string Vassal = "95-t";

    /// <summary>
    /// The synthetic town's data with the vassal faction added.
    /// </summary>
    static PopulationData Data()
    {
        var vassal = SyntheticTown.Rec(Vassal, FcsRecordType.Faction, "Testfolk (Vassal)");
        vassal.Ints["default relation"] = 0;
        return SyntheticTown.Data(SyntheticTown.Database(anatomy: true, extra: [vassal]));
    }

    /// <summary>
    /// A world of the synthetic town with the player started, the camera on the town and its residents loaded.
    /// </summary>
    static (SimWorld World, PopulationSystem Population) Start(PopulationData data)
    {
        var world = NewWorld(data);
        var population = world.Systems.OfType<PopulationSystem>().Single();
        population.StartPlayer(world, NewGameStart.From(data.Db.Find("40-t")!));
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        world.RunTicks(40);
        return (world, population);
    }

    /// <summary>
    /// A world with population, player, movement and bodies on open ground.
    /// </summary>
    static SimWorld NewWorld(PopulationData data)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk,
            StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 10 });
        return new SimWorld(new WorldSettings { Seed = 11, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
    }

    /// <summary>
    /// Disposes the world and its systems.
    /// </summary>
    static void Dispose(SimWorld world)
    {
        world.Dispose();
        foreach (var s in world.Systems) (s as IDisposable)?.Dispose();
    }

    /// <summary>
    /// A loaded town squad of the town's faction with at least two members.
    /// </summary>
    static Squad TownSquad(SimWorld world, PopulationData data) =>
        world.Squads.All.First(s => s.Town >= 0 && s.Faction == data.FactionIndex(Town) && s.Members.Count >= 2);

    /// <summary>
    /// Asserts each of <paramref name="who"/> is of <paramref name="faction"/> and a member of <paramref name="squad"/> alone.
    /// </summary>
    static void AssertIn(SimWorld world, IEnumerable<CharacterId> who, Squad squad, int faction)
    {
        foreach (var id in who)
        {
            var cold = world.Characters.Cold(id.Slot)!;
            Assert.Equal(faction, cold.Faction);
            Assert.Equal(squad.Id, cold.SquadId);
            Assert.Single(world.Squads.All, s => s.Members.Contains(id));
        }
    }

    /// <summary>
    /// A defector into a squad of its own takes the new faction and leaves its old squad; one into an existing squad of that faction is a member
    /// of exactly that one; and that vassal squad, moved whole back to the faction the vassal was copied from, is that faction's with the same
    /// members. Catches a defector kept in two squads' member lists, one whose squad and faction disagree, or a move back to a former faction
    /// refused or half made.
    /// </summary>
    [Fact]
    public void A_defector_ends_in_exactly_one_squad_of_the_new_faction()
    {
        var data = Data();
        var (world, population) = Start(data);
        try
        {
            int vassal = data.FactionIndex(Vassal), town = data.FactionIndex(Town);
            var old = TownSquad(world, data);
            var (first, second) = (old.Members[0], old.Members[1]);

            Assert.True(population.Defect(world, first, vassal));
            var own = world.Squads.Find(world.Characters.Cold(first.Slot)!.SquadId)!;
            Assert.True(population.Defect(world, second, vassal, own.Id));

            AssertIn(world, [first, second], own, vassal);
            Assert.Equal(vassal, own.Faction);
            Assert.Equal(first, own.Leader);

            // The vassal squad goes back to its parent faction.
            Assert.True(population.DefectSquad(world, own.Id, town));
            AssertIn(world, [first, second], own, town);
            Assert.Equal(town, own.Faction);
        }
        finally
        {
            Dispose(world);
        }
    }

    /// <summary>
    /// Every refused call changes nothing: the player's faction, no faction or the current one as target, an unknown squad, a squad of another
    /// faction, and a squad of the player's. Catches a refusal that already moved the character or the squad.
    /// </summary>
    [Fact]
    public void Refused_defections_leave_the_world_unchanged()
    {
        var data = Data();
        var (world, population) = Start(data);
        try
        {
            int vassal = data.FactionIndex(Vassal), town = data.FactionIndex(Town);
            var squad = TownSquad(world, data);
            var who = squad.Members[0];
            var player = world.Squads.Find(world.Player.Squad)!;
            ulong before = world.StateHash();

            Assert.False(population.Defect(world, who, data.PlayerFaction));
            Assert.False(population.Defect(world, who, -1));
            Assert.False(population.Defect(world, who, data.Factions.Count));
            Assert.False(population.Defect(world, who, town));
            Assert.False(population.Defect(world, who, vassal, 99999));
            Assert.False(population.Defect(world, who, vassal, squad.Id));
            Assert.False(population.Defect(world, player.Members[0], vassal));
            Assert.False(population.DefectSquad(world, squad.Id, data.PlayerFaction));
            Assert.False(population.DefectSquad(world, squad.Id, town));
            Assert.False(population.DefectSquad(world, 99999, vassal));
            Assert.False(population.DefectSquad(world, player.Id, vassal));

            Assert.Equal(before, world.StateHash());
        }
        finally
        {
            Dispose(world);
        }
    }

    /// <summary>
    /// A town squad moved whole keeps its members, and they and its shop take the new faction; it keeps it when its town unloads (the platoon that
    /// stores it takes the squad's faction) and loads again. Catches a squad made anew with its template's or town's faction.
    /// </summary>
    [Fact]
    public void A_defected_town_squad_keeps_its_new_faction_through_an_unload()
    {
        var data = Data();
        var (world, population) = Start(data);
        try
        {
            int vassal = data.FactionIndex(Vassal);
            var squad = TownSquad(world, data);
            var members = squad.Members.ToList();
            int residents = world.Squads.All.Count(s => s.Town >= 0);

            Assert.True(population.DefectSquad(world, squad.Id, vassal));
            Assert.Equal(vassal, squad.Faction);
            Assert.All(members, m => Assert.Equal(vassal, world.Characters.Cold(m.Slot)!.Faction));
            if (squad.Shop is { } shop) Assert.Equal(vassal, shop.Terms.Faction);

            Reload(world);

            Assert.Equal(residents, world.Squads.All.Count(s => s.Town >= 0));
            var again = Assert.Single(world.Squads.All, s => s.Town >= 0 && s.Faction == vassal);
            Assert.Equal(members.Count, again.Members.Count);
            Assert.All(again.Members, m => Assert.Equal(vassal, world.Characters.Cold(m.Slot)!.Faction));
        }
        finally
        {
            Dispose(world);
        }
    }

    /// <summary>
    /// Moves the camera and the player's squad far away until the town unloads, then back until it loads again.
    /// </summary>
    static void Reload(SimWorld world)
    {
        var far = new System.Numerics.Vector3(-50000, 0, -50000);
        var player = world.Squads.Find(world.Player.Squad)!;
        world.Commands.Enqueue(new FocusCommand(far) { Tick = world.Tick });
        world.RunTick();
        foreach (var m in player.Members) world.Characters.Place(m.Slot, far, 0);
        world.RunTicks(400);

        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTick();
        foreach (var m in player.Members) world.Characters.Place(m.Slot, SyntheticTown.Centre, 0);
        world.RunTicks(400);
    }

    /// <summary>
    /// A squad of a loaded save's own platoon moved to another faction is that faction's after the next save and load, the platoon and each
    /// member. Catches the save writing the platoon's <c>faction stringID</c> or a member's <c>owner faction ID</c> as the save had them.
    /// </summary>
    [Fact]
    public void A_save_platoon_that_defected_keeps_its_new_faction_through_a_save_round_trip()
    {
        var data = Data();
        string root = Temp("defect");
        var (a, _) = Start(data);
        var b = NewWorld(data);
        var c = NewWorld(data);
        try
        {
            int vassal = data.FactionIndex(Vassal);
            var (population, first) = RoundTrip(a, null, b, data, Path.Combine(root, "first"));
            var squad = b.Squads.All.First(s => s.Town >= 0 && s.PlatoonId >= 0 && b.Platoons.Find(s.PlatoonId) is { Saved: not null });
            string name = b.Platoons.Find(squad.PlatoonId)!.Saved!.Name;

            Assert.True(population.DefectSquad(b, squad.Id, vassal));
            RoundTrip(b, first, c, data, Path.Combine(root, "second"));

            var platoon = c.Platoons.All.Single(p => p.Saved?.Name == name);
            Assert.Equal(vassal, platoon.Faction);
            var loaded = c.Squads.Find(platoon.SquadId)!;
            Assert.Equal(vassal, loaded.Faction);
            Assert.All(loaded.Members, m => Assert.Equal(vassal, c.Characters.Cold(m.Slot)!.Faction));
        }
        finally
        {
            Dispose(a);
            Dispose(b);
            Dispose(c);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Saves <paramref name="from"/> (loaded from <paramref name="source"/>, or null for a new game) into <paramref name="folder"/> and loads it
    /// into <paramref name="into"/>, the town loaded; returns its population and the loaded save.
    /// </summary>
    static (PopulationSystem Population, LoadedSave Loaded) RoundTrip(SimWorld from, LoadedSave? source, SimWorld into, PopulationData data,
        string folder)
    {
        string save = Path.Combine(folder, QuickSave.Name);
        SaveCapture.Capture(from, data, new SaveClock(3, 7, 45), source).Write(save);
        var loaded = SaveLoader.Load(into, SaveGame.Load(save), data);
        Assert.NotNull(loaded);

        into.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = into.Tick });
        for (int i = 0; i < 20 && !into.PreparePopulation(SyntheticTown.Centre); i++) { }
        into.RunTicks(40);
        return (into.Systems.OfType<PopulationSystem>().Single(), loaded);
    }
}
