using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Hand-made characters in a bare world for the server-scaling equivalence tests (each compares a faster path of the slow world with a plain scan,
/// so what they need is thousands of characters at chosen slots, factions and places, and a world with a chosen number of worker threads).
/// </summary>
static class ScalingCrowd
{
    /// <summary>
    /// A carriable race of the Greenlander anatomy.
    /// </summary>
    public static readonly RaceData Person = new() { StringId = "17-c", Name = "Greenlander", StatMultipliers = Human.StatMultipliers,
            Anatomy = Human.Anatomy, Carriable = true };

    /// <summary>
    /// <see cref="Person"/> as a robot.
    /// </summary>
    public static readonly RaceData Robot = Person with { StringId = "18-c", Name = "Skeleton", IsRobot = true };

    /// <summary>
    /// A world with no systems on open ground, its workers <paramref name="threads"/> in all.
    /// </summary>
    public static SimWorld World(int threads) =>
        new(new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = false }, new OpenGroundWalkability(SyntheticTown.Ground), []);

    /// <summary>
    /// Adds a character of <paramref name="faction"/> at (<paramref name="x"/>, <paramref name="z"/>), alive in both states of the table; the next
    /// free slot is its slot.
    /// </summary>
    public static CharacterId Spawn(SimWorld world, float x, float z, int faction = 0, bool player = false, RaceData? race = null)
    {
        race ??= Person;
        var cold = new CharacterCold { Name = "C" + world.Characters.HighWater, Race = race, Faction = faction, IsPlayer = player };
        var hot = new CharacterHot { Position = new Vector3(x, 300, z), Health = 100 };
        return world.Characters.Spawn(hot, cold, 0);
    }

    /// <summary>
    /// The medical state of <paramref name="id"/>'s character, made when it has none.
    /// </summary>
    public static MedicalState Body(SimWorld world, CharacterId id) =>
        world.Characters.Cold(id.Slot)!.Medical ??= MedicalState.Create(world.Characters.Cold(id.Slot)!.Race!, 50);
}
