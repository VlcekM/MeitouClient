using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The code mods' speed caps (docs/modding.md "Speed caps"): the lowest cap holds a walk out of combat, removing it frees the walk again, and the
/// caps enter the state hash.
/// </summary>
public class SpeedCapsTests
{
    /// <summary>
    /// A world with one player character on open ground, running, with the player and movement systems.
    /// </summary>
    sealed class Rig : IDisposable
    {
        readonly OpenGroundWalkability _walk = new(SyntheticTown.Ground);

        public SimWorld World { get; }

        public CharacterId Walker { get; }

        public Rig()
        {
            var systems = new List<ITickSystem> { new PlayerSystem(), new MovementSystem(new PathService(_walk, true)) };
            World = new SimWorld(new WorldSettings { Seed = 5, Threads = 1, PublishSnapshots = false }, _walk, systems);

            var cold = new CharacterCold
            {
                Name = "Walker", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50), IsPlayer = true,
                RunSpeed = SpeedMode.Run,
            };
            var hot = new CharacterHot { Position = new Vector3(1000, 300, 2000), MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
            Walker = World.Characters.Spawn(hot, cold, 0);
            World.Squads.Add(new Squad { Id = 0, TemplateId = "t", Members = { Walker } });
        }

        public CharacterCold Cold => World.Characters.Cold(Walker.Slot)!;

        public float X => World.Characters.Previous[Walker.Slot].Position.X;

        /// <summary>
        /// Orders the walker far east and lets it get up to speed.
        /// </summary>
        public void Send()
        {
            World.Commands.Enqueue(new MoveOrder([Walker], new Vector3(9000, 300, 2000)) { Tick = World.Tick });
            World.RunTicks(60);
        }

        /// <summary>
        /// The distance walked east over <paramref name="ticks"/> ticks, per second.
        /// </summary>
        public float Speed(int ticks)
        {
            float from = X;
            World.RunTicks(ticks);
            return (X - from) * 30 / ticks;
        }

        public void Dispose() => World.Dispose();
    }

    [Fact]
    public void The_lowest_cap_holds_a_running_walk_and_removing_it_frees_the_walk()
    {
        using var rig = new Rig();
        rig.Send();
        float free = rig.Speed(30);

        rig.Cold.SpeedCaps.Set("a.slow", 12);
        rig.Cold.SpeedCaps.Set("b.slower", 8);
        rig.World.RunTicks(30);
        float capped = rig.Speed(30);

        rig.Cold.SpeedCaps.Remove("b.slower");
        rig.World.RunTicks(30);
        float onceRemoved = rig.Speed(30);

        Assert.True(free > 20, $"the walker runs freely ({free})");
        Assert.InRange(capped, 7, 8.01f);
        Assert.InRange(onceRemoved, 11, 12.01f);
    }

    [Fact]
    public void A_cap_enters_the_state_hash_and_bad_caps_are_refused()
    {
        using var rig = new Rig();
        ulong before = rig.World.StateHash();

        rig.Cold.SpeedCaps.Set("mod.cap", 10);

        Assert.NotEqual(before, rig.World.StateHash());
        Assert.Throws<ArgumentOutOfRangeException>(() => rig.Cold.SpeedCaps.Set("mod.cap", float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => rig.Cold.SpeedCaps.Set("mod.cap", -1));
        Assert.Throws<ArgumentException>(() => rig.Cold.SpeedCaps.Set("", 5));

        rig.Cold.SpeedCaps.Remove("mod.cap");

        Assert.Equal(before, rig.World.StateHash());
        Assert.Null(rig.Cold.SpeedCaps.Lowest);
    }
}
