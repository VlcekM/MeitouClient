using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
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
}
