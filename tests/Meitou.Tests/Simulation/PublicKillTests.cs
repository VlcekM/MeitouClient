using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Public body placement via <see cref="Deaths.Kill(SimWorld, CharacterId)"/> and <see cref="Deaths.Kill(SimWorld, IEnumerable{CharacterId})"/>.
/// </summary>
public class PublicKillTests
{
    /// <summary>
    /// Records every death reported to <see cref="ICharacterDeathObserver"/>.
    /// </summary>
    sealed class DeathRecorder : ICharacterDeathObserver
    {
        /// <summary>
        /// Deaths reported so far.
        /// </summary>
        public List<CharacterDeath> Events { get; } = [];

        /// <summary>
        /// Captures the death event.
        /// </summary>
        public void Died(SimWorld world, in CharacterDeath death) => Events.Add(death);
    }

    /// <summary>
    /// Runs a scheduled callback during <see cref="ITickSystem.Inputs"/> so <see cref="Deaths.Kill(SimWorld, CharacterId)"/> executes inside a real
    /// serial tick phase.
    /// </summary>
    sealed class InputsRunner : ITickSystem
    {
        /// <summary>
        /// Action to run on the next tick's <see cref="Inputs"/> phase; cleared after running.
        /// </summary>
        public Action<SimWorld>? Pending { get; set; }

        /// <summary>
        /// Runs <see cref="Pending"/> once when set.
        /// </summary>
        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            var run = Pending;
            Pending = null;
            run?.Invoke(world);
        }
    }

    /// <summary>
    /// Verifies in-tick <see cref="Deaths.Kill(SimWorld, CharacterId)"/> places corpses cleanly without blaming a prior attacker, respects parallel
    /// phase refusal, and reports deaths with <see cref="DeathSite.Other"/> and no killer.
    /// </summary>
    [Fact]
    public void Kill_places_corpse_in_tick_without_blaming_prior_attacker()
    {
        var db = SyntheticTown.Database(anatomy: true);
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var recorder = new DeathRecorder();
        var runner = new InputsRunner();
        var parts = StandardParts.Population | StandardParts.Movement | StandardParts.Body | StandardParts.Combat | StandardParts.Crime;
        var std = SyntheticTown.Standard(data, walk, parts, new PopulationSettings { CheckEveryTicks = 1 });
        using var world = new SimWorld(new WorldSettings { Seed = 19, PublishSnapshots = false }, walk, [.. std.Systems, recorder, runner]);

        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(6);

        var squad = world.Squads.All.First(s => s.Members.Count >= 3);
        var victimA = squad.Members[0];
        var victimB = squad.Members[1];
        var priorAttacker = squad.Members[2];

        // Seed a stale prior DefeatedBy attacker on victimA; Deaths.Kill must not blame them for a kill.
        int attackerFaction = data.PlayerFaction;
        world.Characters.Cold(priorAttacker.Slot)!.Faction = attackerFaction;
        world.Characters.Cold(victimA.Slot)!.DefeatedBy = priorAttacker;
        long relChangesBefore = data.Relations.Changes;

        // Refused in parallel phase.
        world.Characters.Phase = TablePhase.Parallel;
        Assert.False(Deaths.Kill(world, victimA));
        Assert.Equal(0, Deaths.Kill(world, [victimA, victimB]));
        world.Characters.Phase = TablePhase.Inputs;

        // Execute Deaths.Kill inside a real serial Inputs tick phase on moving/wandering characters.
        bool killedNone = true, killedA = false, killedAgain = true;
        int batchCount = -1;
        runner.Pending = w =>
        {
            killedNone = Deaths.Kill(w, CharacterId.None);
            killedA = Deaths.Kill(w, victimA);
            killedAgain = Deaths.Kill(w, victimA);
            batchCount = Deaths.Kill(w, [victimA, victimB, CharacterId.None]);
        };
        world.RunTicks(3);

        Assert.False(killedNone);
        Assert.True(killedA);
        Assert.False(killedAgain);
        Assert.Equal(1, batchCount);

        foreach (var id in new[] { victimA, victimB })
        {
            var cold = world.Characters.Cold(id.Slot)!;
            Assert.True(cold.Medical!.Dead);
            Assert.True(cold.Medical.DeathCharged);
            Assert.True(cold.DiedTick >= 0);
            Assert.Equal(Vector3.Zero, world.Characters.Previous[id.Slot].Velocity);
            Assert.Null(cold.Pending);
        }

        Assert.Equal(relChangesBefore, data.Relations.Changes);
        Assert.Equal(2, recorder.Events.Count);
        Assert.All(recorder.Events, e =>
        {
            Assert.Equal(DeathSite.Other, e.Site);
            Assert.Equal(CharacterId.None, e.Killer);
            Assert.Equal(-1, e.KillerFaction);
        });
    }
}
