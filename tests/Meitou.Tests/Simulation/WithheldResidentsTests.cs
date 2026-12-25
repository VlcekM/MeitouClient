using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Save;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Town residents a code mod withholds (docs/modding.md "Withheld residents") on the synthetic town: out of the world but kept by their squad,
/// made without them when the town loads again, written by a save, and given back.
/// </summary>
public class WithheldResidentsTests
{
    const string Mod = "test.mod";
    static readonly Vector3 Far = new(-50000, 0, -50000);

    /// <summary>
    /// Runs a step in the serial phase of the next tick, where the hook is called.
    /// </summary>
    sealed class Serial : ITickSystem
    {
        internal Func<SimWorld, int>? Step;
        internal int Result;

        public void SlowWorld(SimWorld world)
        {
            if (Step is null) return;

            Result = Step(world);
            Step = null;
        }
    }

    static readonly ConditionalWeakTable<SimWorld, Serial> SerialSteps = [];

    static SimWorld Loaded()
    {
        var serial = new Serial();
        var world = SyntheticTown.World(5, 1, settings: new PopulationSettings { CheckEveryTicks = 1 }, extra: [serial]);
        SerialSteps.Add(world, serial);
        world.TellReady(false);
        world.RunTick();
        return world;
    }

    static int Run(SimWorld world, Func<SimWorld, int> step)
    {
        var serial = SerialSteps.GetValue(world, _ => throw new InvalidOperationException());
        serial.Step = step;
        world.RunTick();
        return serial.Result;
    }

    static bool Withhold(SimWorld world, CharacterId member, string mod) =>
        Run(world, w => WithheldResidents.Withhold(w, member, mod) ? 1 : 0) == 1;

    static int Release(SimWorld world, string mod) => Run(world, w => WithheldResidents.Release(w, mod));

    static void Move(SimWorld world, Vector3 point)
    {
        world.Commands.Enqueue(new FocusCommand(point) { Tick = world.Tick });
        world.RunTicks(180);
    }

    /// <summary>
    /// A resident that does not lead its squad, with its squad.
    /// </summary>
    static (Squad Squad, CharacterId Member) Resident(SimWorld world)
    {
        var squad = world.Squads.All.First(s => s.Town >= 0 && s.Members.Count >= 2);
        return (squad, squad.Members.First(m => m != squad.Leader));
    }

    static CharacterCold Cold(SimWorld world, CharacterId id) => world.Characters.Cold(id.Slot)!;

    /// <summary>
    /// Catches a withheld resident left standing in the world, killed instead of kept, or made again when its town comes back into the world.
    /// </summary>
    [Fact]
    public void A_withheld_resident_leaves_the_world_and_stays_withheld_across_an_unload()
    {
        using var world = Loaded();
        var (squad, member) = Resident(world);
        var cold = Cold(world, member);
        int people = world.Characters.Count;

        Assert.True(Withhold(world, member, Mod));

        Assert.False(world.Characters.IsAlive(member));
        Assert.Equal(people - 1, world.Characters.Count);
        Assert.DoesNotContain(member, squad.Members);
        Assert.Same(cold, Assert.Single(WithheldResidents.Of(world, Mod)).Member.Member.Cold);
        Assert.True(cold.DiedTick < 0);

        Move(world, Far);
        Move(world, SyntheticTown.Centre);

        var (back, withheld) = Assert.Single(WithheldResidents.Of(world, Mod));
        Assert.Same(cold, withheld.Member.Cold);
        Assert.DoesNotContain(back.Members, m => ReferenceEquals(Cold(world, m), cold));
        Assert.Equal(people - 1, world.Characters.Count);
    }

    /// <summary>
    /// Catches a release that leaves the resident out of the world, outside its squad, or that hands back another mod's.
    /// </summary>
    [Fact]
    public void Release_gives_back_the_mods_residents_into_their_squads()
    {
        using var world = Loaded();
        var (squad, member) = Resident(world);
        var cold = Cold(world, member);
        int people = world.Characters.Count;
        Withhold(world, member, Mod);

        Assert.Equal(0, Release(world, "other.mod"));
        Assert.Equal(1, Release(world, Mod));

        Assert.Equal(people, world.Characters.Count);
        Assert.Empty(WithheldResidents.Of(world, Mod));
        Assert.Contains(squad.Members, m => ReferenceEquals(Cold(world, m), cold));
    }

    /// <summary>
    /// Catches a release while the town is away losing the resident, or the town still making its squad without it.
    /// </summary>
    [Fact]
    public void A_resident_released_while_its_town_is_away_comes_back_with_its_squad()
    {
        using var world = Loaded();
        var (_, member) = Resident(world);
        var cold = Cold(world, member);
        int people = world.Characters.Count;
        Withhold(world, member, Mod);
        Move(world, Far);

        Assert.Equal(1, Release(world, Mod));
        Move(world, SyntheticTown.Centre);

        Assert.Equal(people, world.Characters.Count);
        Assert.Contains(world.Squads.All.SelectMany(s => s.Members), m => ReferenceEquals(Cold(world, m), cold));
    }

    /// <summary>
    /// Catches a save that drops a withheld resident, so turning the mod off would not bring it back.
    /// </summary>
    [Fact]
    public void A_save_writes_a_withheld_resident_as_a_member()
    {
        using var world = Loaded();
        var data = world.SystemOf<PopulationSystem>()!.Data;
        var options = new SaveCaptureOptions { Placements = [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null)] };
        int written = SaveCapture.Capture(world, data, new SaveClock(1, 12, 0), null, options).Characters.Count();

        Withhold(world, Resident(world).Member, Mod);

        Assert.Equal(written, SaveCapture.Capture(world, data, new SaveClock(1, 12, 0), null, options).Characters.Count());
    }

    /// <summary>
    /// Catches the hook taking a player's character, a roaming squad's, or acting with no mod named.
    /// </summary>
    [Fact]
    public void Only_a_named_mod_withholds_and_only_a_town_squads_living_member()
    {
        using var world = Loaded();
        var (_, member) = Resident(world);

        Assert.False(Withhold(world, member, ""));
        Assert.False(Withhold(world, CharacterId.None, Mod));
        Assert.Empty(WithheldResidents.Of(world, Mod));
    }

    /// <summary>
    /// Catches a squad whose every member is withheld taken for wiped: removed with its withheld members, or made afresh beside them.
    /// </summary>
    [Fact]
    public void A_squad_whose_every_member_is_withheld_stays_and_gets_them_back()
    {
        using var world = Loaded();
        var (squad, _) = Resident(world);
        var colds = squad.Members.Select(m => Cold(world, m)).ToList();
        int people = world.Characters.Count;
        foreach (var m in squad.Members.ToList()) Assert.True(Withhold(world, m, Mod));

        world.RunTicks(120);

        Assert.Same(squad, world.Squads.Find(squad.Id));
        Assert.Empty(squad.Members);
        Assert.Equal(colds.Count, WithheldResidents.Of(world, Mod).Count());
        Assert.Equal(people - colds.Count, world.Characters.Count);

        Assert.Equal(colds.Count, Release(world, Mod));

        Assert.Equal(people, world.Characters.Count);
        Assert.Equal(colds.Count, squad.Members.Count);
        Assert.False(squad.Leader.IsNone);
    }

    /// <summary>
    /// Catches a squad whose every member is withheld lost when its town leaves the world, made afresh, or not made again once they are given back.
    /// </summary>
    [Fact]
    public void A_squad_whose_every_member_is_withheld_keeps_them_across_an_unload()
    {
        using var world = Loaded();
        var (squad, _) = Resident(world);
        var colds = squad.Members.Select(m => Cold(world, m)).ToList();
        int people = world.Characters.Count;
        foreach (var m in squad.Members.ToList()) Withhold(world, m, Mod);

        Move(world, Far);
        Move(world, SyntheticTown.Centre);

        // Out of the world as a stand-in until one is given back: not listed, not made afresh.
        Assert.Empty(WithheldResidents.Of(world, Mod));
        Assert.Equal(people - colds.Count, world.Characters.Count);

        Assert.Equal(colds.Count, Release(world, Mod));
        world.RunTicks(180);

        Assert.Equal(people, world.Characters.Count);
        foreach (var cold in colds) Assert.Contains(world.Squads.All.SelectMany(s => s.Members), m => ReferenceEquals(Cold(world, m), cold));
    }

    /// <summary>
    /// Catches a squad left without a leader when its leader is withheld.
    /// </summary>
    [Fact]
    public void Withholding_the_leader_hands_the_squad_to_another_member()
    {
        using var world = Loaded();
        var (squad, _) = Resident(world);
        var leader = squad.Leader;

        Assert.True(Withhold(world, leader, Mod));

        Assert.False(squad.Leader.IsNone);
        Assert.NotEqual(leader, squad.Leader);
        Assert.Contains(squad.Leader, squad.Members);
    }

    /// <summary>
    /// Catches the hook taking a member of a squad of the player's faction.
    /// </summary>
    [Fact]
    public void A_member_of_the_players_faction_is_refused()
    {
        using var world = Loaded();
        var (squad, member) = Resident(world);
        world.Player.Faction = squad.Faction;

        Assert.False(Withhold(world, member, Mod));
        Assert.Contains(member, squad.Members);
        Assert.Empty(WithheldResidents.Of(world, Mod));
    }

    /// <summary>
    /// A world of the synthetic town with the player's squad, a serial step to call the hook in, loaded from a save of one made afresh, so the
    /// town's squads are a loaded save's platoons. The save's folder is deleted once loaded.
    /// </summary>
    static SimWorld LoadedFromSave()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database(anatomy: true));
        using var first = SaveWorld(data, new Serial());
        first.Systems.OfType<PopulationSystem>().Single().StartPlayer(first, NewGameStart.From(data.Db.Find("40-t")!));
        first.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        first.RunTicks(40);

        string root = SaveSamples.Temp("withheld");
        var serial = new Serial();
        var world = SaveWorld(data, serial);
        try
        {
            string folder = Path.Combine(root, QuickSave.Name);
            SaveCapture.Capture(first, data, new SaveClock(3, 7, 45), null).Write(folder);
            SaveLoader.Load(world, SaveGame.Load(folder), data);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        SerialSteps.Add(world, serial);
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        for (int i = 0; i < 20 && !world.PreparePopulation(SyntheticTown.Centre); i++) { }
        world.RunTicks(40);
        return world;
    }

    /// <summary>
    /// A world of the synthetic town with the player's systems and <paramref name="serial"/>.
    /// </summary>
    static SimWorld SaveWorld(PopulationData data, Serial serial)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Body,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 1, TownUnloadGraceSeconds = 1 });
        return new SimWorld(new WorldSettings { Seed = 11, Threads = 1, PublishSnapshots = false }, walk, systems.Systems.Append(serial));
    }

    /// <summary>
    /// Takes the player's squad and view to <paramref name="point"/> and waits, so the town leaves the world when it is far and comes back when near.
    /// </summary>
    static void Travel(SimWorld world, Vector3 point)
    {
        int faction = world.SystemOf<PopulationSystem>()!.Data.PlayerFaction;
        foreach (var m in world.Squads.All.Where(s => s.Faction == faction).SelectMany(s => s.Members).ToList())
            world.Characters.Place(m.Slot, point + new Vector3(30, 0, 0), 0);

        Move(world, point);
        world.RunTicks(600);   // a loaded save's town platoons leave with their town's grace
    }

    /// <summary>
    /// A town squad of a loaded save's platoon with two members or more.
    /// </summary>
    static Squad SavedResident(SimWorld world) =>
        world.Squads.All.First(s => s.Town >= 0 && s.Members.Count >= 2 && world.Platoons.Find(s.PlatoonId) is { Saved: not null, Stored: null });

    /// <summary>
    /// Catches a loaded save's town platoon making its withheld resident again when its town comes back into the world.
    /// </summary>
    [Fact]
    public void A_loaded_saves_platoon_comes_back_without_its_withheld_resident()
    {
        using var world = LoadedFromSave();
        var squad = SavedResident(world);
        var member = squad.Members.First(m => m != squad.Leader);
        var cold = Cold(world, member);
        int people = world.Characters.Count;

        Assert.True(Withhold(world, member, Mod));
        Travel(world, Far);
        Travel(world, SyntheticTown.Centre);

        Assert.Equal(people - 1, world.Characters.Count);
        Assert.Same(cold, Assert.Single(WithheldResidents.Of(world, Mod)).Member.Member.Cold);

        Assert.Equal(1, Release(world, Mod));

        Assert.Equal(people, world.Characters.Count);
        Assert.Contains(world.Squads.All.SelectMany(s => s.Members), m => ReferenceEquals(Cold(world, m), cold));
    }

    /// <summary>
    /// Catches a loaded save's town platoon whose every member is withheld lost or made afresh while its town is away, or not made again once
    /// they are given back.
    /// </summary>
    [Fact]
    public void A_loaded_saves_platoon_whose_every_member_is_withheld_waits_for_them()
    {
        using var world = LoadedFromSave();
        var squad = SavedResident(world);
        int size = squad.Members.Count;
        int people = world.Characters.Count;
        foreach (var m in squad.Members.ToList()) Assert.True(Withhold(world, m, Mod));

        Travel(world, Far);
        Travel(world, SyntheticTown.Centre);

        Assert.Equal(people - size, world.Characters.Count);

        Assert.Equal(size, Release(world, Mod));
        world.RunTicks(180);

        Assert.Equal(people, world.Characters.Count);
    }

    /// <summary>
    /// Catches a second mod taking over (or withholding twice) a resident another mod withholds, or its release handing back the other's.
    /// </summary>
    [Fact]
    public void A_resident_one_mod_withholds_is_not_another_mods()
    {
        using var world = Loaded();
        var (squad, member) = Resident(world);
        var cold = Cold(world, member);
        Assert.True(Withhold(world, member, Mod));

        Assert.False(Withhold(world, member, "other.mod"));
        Assert.Empty(WithheldResidents.Of(world, "other.mod"));
        Assert.Equal(0, Release(world, "other.mod"));

        Assert.Equal(1, Release(world, Mod));
        Assert.Contains(squad.Members, m => ReferenceEquals(Cold(world, m), cold));
    }
}
