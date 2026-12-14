using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Tests.Bodies;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Stage 7 in the world: stats and medical states at spawn, the medical tick, the speed chain, limping, lying down and determinism.
/// </summary>
public class BodyWiringTests
{
    /// <summary>
    /// Hurts every second character's left leg at tick 20 and knocks the others out at tick 60 (a scripted serial input).
    /// </summary>
    sealed class Hitter : ITickSystem
    {
        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            if (world.Tick != 20 && world.Tick != 60) return;
            var table = world.Characters;
            for (int s = 0; s < table.Next.Length; s++)
            {
                if (!table.Next[s].Alive || table.Cold(s) is not { Medical: { } medical, Race: { } race, Stats: { } stats })
                    continue;
                var ctx = new MedicalContext(GameConstants.Default, BodyOptions.Default, race)
                {
                    Toughness = stats.Toughness, Strength = stats.Strength, Seed = world.Seed, CharacterKey = Rng.Key(table.IdOf(s)),
                };
                if (world.Tick == 20 && s % 2 == 0) medical.ApplyHit(1, new HitDamage(60, 10, 0), ctx);
                if (world.Tick == 60 && s % 2 == 1) medical.ApplyHit(0, new HitDamage(0, 150, 0), ctx);
            }
        }
    }

    static SimWorld World(ulong seed, int threads, float timeScale = 1, bool hit = false)
    {
        var db = SyntheticTown.Database(anatomy: true);
        return SyntheticTown.World(seed, threads, db: db, bodies: true, bodyTimeScale: timeScale, extra: hit ? [new Hitter()] : []);
    }

    internal static List<ulong> Hashes(ulong seed, int threads, float timeScale)
    {
        using var world = World(seed, threads, timeScale, hit: true);
        var hashes = new List<ulong>();
        int ran = 0;
        foreach (int target in new[] { 1, 19, 21, 59, 61, 200, 600 })
        {
            world.RunTicks(target - ran);
            ran = target;
            hashes.Add(world.StateHash());
        }
        return hashes;
    }

    /// <summary>
    /// On a multiplayer server with many loaded characters, toggling Sneak must update <see cref="CharacterHot.MaxSpeed"/> promptly rather than
    /// waiting multiple seconds for the fixed 8-character single-player periodic budget to wrap around (#2394).
    /// </summary>
    [Fact]
    public void Server_periodic_budget_updates_sneak_speed_promptly_with_many_characters()
    {
        var walk = new OpenGroundWalkability((_, _) => 0);
        var settings = new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1, Server = new ServerScaling() };
        using var world = new SimWorld(settings, walk, [new PlayerSystem(), new BodySystem(GameConstants.Default, BodyOptions.Default)]);

        const int total = 600;
        CharacterId player = default;
        for (int i = 0; i < total; i++)
        {
            bool isPlayer = i == total - 1;
            var stats = new CharacterStats();
            stats[StatsEnumerated.Athletics] = 50;
            stats[StatsEnumerated.Stealth] = 1;
            var cold = new CharacterCold
            {
                Name = isPlayer ? "Player" : "Npc" + i,
                Race = Human,
                Stats = stats,
                Medical = MedicalState.Create(Human, 50),
                Inventory = new Inventory(),
                Faction = isPlayer ? 0 : 1,
                IsPlayer = isPlayer,
                SquadId = isPlayer ? 1 : 2,
            };
            var id = world.Characters.Spawn(new CharacterHot { Position = new Vector3(i * 5, 0, 0), MaxSpeed = 40, WalkSpeed = 15 }, cold, 0);
            if (isPlayer) player = id;
        }

        // Let initial periodic turns settle so the player has its normal standing MaxSpeed.
        world.RunTicks(100);
        var playerCold = world.Characters.Cold(player.Slot)!;
        float standingSpeed = world.Characters.Previous[player.Slot].MaxSpeed;
        Assert.True(standingSpeed > 40, $"expected standing speed > 40, got {standingSpeed}");

        // Toggle Sneak on and verify MaxSpeed drops to the sneak speed within 1 second (30 ticks), not 2.5+ seconds.
        Orders.SneakOn(playerCold);
        world.RunTicks(30);
        float sneakTarget = playerCold.TopSpeedNow!.Value;
        float sneakSpeed = world.Characters.Previous[player.Slot].MaxSpeed;

        Assert.True(sneakTarget < standingSpeed * 0.7f, $"expected sneak target ({sneakTarget}) well below standing ({standingSpeed})");
        Assert.True(sneakSpeed <= sneakTarget + 0.05f,
            $"expected MaxSpeed to reach sneak target {sneakTarget:F2} within 30 ticks, but still {sneakSpeed:F2} (standing was {standingSpeed:F2})");
    }
}
