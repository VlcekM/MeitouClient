using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A walker that reaches a stair's foot moving away from the stair's first steps turns back and climbs, rather than passing those steps as
/// corners its velocity carried past and running on along the ground under the stair (#1671; Observed: a bughouse stair in a player outpost,
/// zone 53.40, whose workers ran under the stair toward the point below its top).
/// </summary>
public class StairFootTests
{
    /// <summary>
    /// A ground floor at 0, a stair 6 wide along +X from its foot at x = 8 (rising 1 per unit; no ground under it while it is under 20 high) and an
    /// upper floor at 100 from x = 108. Each stand takes the surface nearest the height asked from, as the navmesh's layers do.
    /// </summary>
    sealed class Bughouse(Vector3[] path) : IWalkability
    {
        /// <summary>
        /// The ground floor everywhere.
        /// </summary>
        public float GroundHeight(float x, float z) => 0;

        /// <summary>
        /// Everywhere is walkable.
        /// </summary>
        public bool IsWalkable(float x, float z) => true;

        /// <summary>
        /// The fixed path the test gives, from anywhere.
        /// </summary>
        public PathResult FindPath(Vector3 from, Vector3 to) => new(path);

        /// <summary>
        /// The surface at (<paramref name="x"/>, <paramref name="z"/>) nearest <paramref name="nearY"/>.
        /// </summary>
        public float GroundHeight(float x, float z, float nearY)
        {
            float best = float.NaN;
            foreach (float y in Layers(x, z))
                if (float.IsNaN(best) || MathF.Abs(y - nearY) < MathF.Abs(best - nearY)) best = y;

            return best;
        }

        /// <summary>
        /// Stands on the surface nearest <paramref name="nearY"/>.
        /// </summary>
        public bool TryStand(float x, float z, float nearY, out float y)
        {
            y = GroundHeight(x, z, nearY);
            return true;
        }

        /// <summary>
        /// The heights of every surface at (<paramref name="x"/>, <paramref name="z"/>).
        /// </summary>
        static IEnumerable<float> Layers(float x, float z)
        {
            bool stair = x >= 8 && x <= 108 && MathF.Abs(z) <= 3;
            if (stair) yield return x - 8;
            if (!stair || x > 28) yield return 0;
            if (x > 108 && x <= 200 && MathF.Abs(z) <= 50) yield return 100;
        }
    }

    /// <summary>
    /// The foot and first step lie behind a walker still running away from them: it turns back and climbs.
    /// </summary>
    [Fact]
    public void A_walker_at_the_foot_moving_away_from_the_first_steps_turns_back_and_climbs()
    {
        // The path starts at the walker, which is still running west from its last walk; the foot and the first step lie behind it, within reach.
        Vector3[] path = [new(4, 0, 8), new(8, 0, 1), new(10, 2, 0.5f), new(108, 100, 0), new(150, 100, 0)];

        AssertClimbs(path, new(-40, 0, 0), 80);
    }

    /// <summary>
    /// A fast walker coming at the foot from beside the stair climbs it rather than cutting along the ground beside it.
    /// </summary>
    [Fact]
    public void A_fast_walker_coming_at_the_foot_from_beside_the_stair_climbs_it()
    {
        // At 120 the walker passes corners from 20 or more away; the first 40 units of the cut from there to the top run beside the stair.
        Vector3[] path = [new(-40, 0, 40), new(8, 0, 1), new(10, 2, 0.5f), new(108, 100, 0), new(150, 100, 0)];

        AssertClimbs(path, Vector3.Zero, 120);
    }

    /// <summary>
    /// Walks a character ordered along <paramref name="path"/> through the <see cref="Bughouse"/> for ten seconds from its first point at
    /// <paramref name="velocity"/>, and checks it went up the stair and ended on the upper floor at the path's end.
    /// </summary>
    static void AssertClimbs(Vector3[] path, Vector3 velocity, float maxSpeed)
    {
        var walk = new Bughouse(path);
        using var w = new SimWorld(new WorldSettings { Threads = 1, PublishSnapshots = false }, walk,
            [new MovementSystem(new PathService(walk, synchronous: true))]);
        var squad = new Squad { Id = w.Squads.NextId(), TemplateId = "t" };
        w.Squads.Add(squad);
        var hot = new CharacterHot
        {
            Position = path[0], Velocity = velocity, Health = 100, Task = (byte)CharacterTask.Idle, MaxSpeed = maxSpeed, WalkSpeed = 15,
            Mode = SpeedMode.Free,
        };
        var id = w.Characters.Spawn(hot, new CharacterCold { SquadId = squad.Id, RunSpeed = SpeedMode.Free }, 0);
        squad.Members.Add(id);
        squad.Leader = id;

        w.Commands.Enqueue(new MoveOrder([id], path[^1]) { Tick = 0 });
        float lowestUnderTheFloor = float.MaxValue;

        for (int k = 0; k < 30 * 10; k++)
        {
            w.RunTick();
            var at = w.Characters.Previous[id.Slot].Position;
            if (at.X > 60) lowestUnderTheFloor = MathF.Min(lowestUnderTheFloor, at.Y);
        }

        var end = w.Characters.Previous[id.Slot].Position;

        Assert.True(lowestUnderTheFloor > 40, $"walked on the ground under the stair: {lowestUnderTheFloor} high past x 60");
        Assert.InRange(Vector2.Distance(new(end.X, end.Z), new(150, 0)), 0, MovementSystem.ArriveRadius + 1);
        Assert.Equal(100, end.Y, 1);
    }
}
