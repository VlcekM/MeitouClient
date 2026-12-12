using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using static Meitou.Tests.Combat.CombatFixtures;

namespace Meitou.Tests.Combat;

/// <summary>
/// A duel between two base-game characters with real gear, race, techniques, clip lengths and constants ([Slow]).
/// </summary>
[Slow]
public class RealDuelTests(ITestOutputHelper output)
{
    static readonly Lock Gate = new();
    static (GameDatabase Db, CombatDatabase Combat, AnimationLengths Lengths, RaceData Race, GameInstall Install)? s_cached;

    static (GameDatabase Db, CombatDatabase Combat, AnimationLengths Lengths, RaceData Race, GameInstall Install) Data()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "Kenshi install not found");

        lock (Gate)
        {
            if (s_cached is { } c) return c;

            var db = InstallData.BaseGame!;
            var race = RaceData.From(db.OfType(FcsRecordType.Race).First(r => r.Name == "Greenlander"), db);
            return (s_cached = (db, CombatDatabase.From(db), AnimationLengths.Load(install!.Root), race, install!)).Value;
        }
    }

    static (Meitou.Simulation.World World, CombatSystem Combat, CharacterId A, CharacterId B) Build(int threads, ulong seed)
    {
        var (db, data, lengths, race, _) = Data();
        var katana = data.Weapon("476-gamedata.base")!;
        var maker = data.Manufacturers.First(m => m.Models.Any(e => e.Level == 50));
        var model = data.WeaponMaterial(maker.Models.First(e => e.Level == 50).ModelStringId)!;
        var chest = db.OfType(FcsRecordType.LocationalDamage).First(r => r.Name == "Chest").StringId;
        var armour = data.Armours.Where(a => a.Class == ArmourClass.Heavy && a.CoverageOf(chest) >= 90).OrderBy(a => a.StringId,
            StringComparer.Ordinal).First();
        var constants = GameConstants.FromDatabase(db);
        var combat = new CombatSystem(data.Techniques, data.Constants, constants, BodyOptions.Default, lengths, new CombatOptions { RecordLog = true });
        var world = new Meitou.Simulation.World(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 },
            new OpenGroundWalkability((_, _) => 150), [combat]);

        CharacterId Spawn(string name, float skill, ArmourData? worn, float x)
        {
            var stats = new CharacterStats();
            var skills = new[] { StatsEnumerated.MeleeAttack, StatsEnumerated.MeleeDefence, StatsEnumerated.Katanas, StatsEnumerated.Dexterity,
                StatsEnumerated.Strength, StatsEnumerated.Toughness };
            foreach (var s in skills) stats[s] = skill;

            var fighter = new Fighter(WeaponInstance.Create(0.5f, katana, maker, model, data.Constants),
                worn is null ? [] : [ArmourPiece.Create(worn, 0.6f)]);
            var cold = new CharacterCold { Name = name, Stats = stats, Race = race, Medical = MedicalState.Create(race, stats.Strength),
                Fighter = fighter };
            return world.Characters.Spawn(new CharacterHot { Position = new(x, 150, 1000), Health = 100 }, cold, 0);
        }

        var a = Spawn("Plated", 45, armour, 1000);
        var b = Spawn("Bare", 55, null, 1014);
        world.Commands.Enqueue(new AttackOrder([a], b) { Tick = 0 });
        world.Commands.Enqueue(new AttackOrder([b], a) { Tick = 0 });
        return (world, combat, a, b);
    }

    [Fact]
    public void Real_gear_duel_resolves_and_matches_at_every_thread_count()
    {
        var (_, data, lengths, _, _) = Data();

        // The clips the human sword, block and dodge techniques name are all known to the skeletons (otherwise they would play 1 second).
        var human = data.Techniques.Where(t => t.Animal == 0 && !t.Disabled && (t.Kinds & WeaponKinds.Unarmed) == 0).ToList();
        output.WriteLine("clip lengths: " + string.Join(", ", human.Select(t => $"{t.AnimName} {lengths.Of(t.AnimName):0.00}")));

        List<CombatLogEntry>? first = null;
        ulong hash = 0;

        foreach (int threads in new[] { 1, 4, 16 })
        {
            var (world, combat, a, b) = Build(threads, 99);

            using (world)
            {
                int ticks = 0;

                while (ticks < 20000 && !world.Characters.Cold(a.Slot)!.Medical!.Incapacitated
                    && !world.Characters.Cold(b.Slot)!.Medical!.Incapacitated)
                {
                    world.RunTick();
                    ticks++;
                }

                var sa = combat.StateOf(a);
                var sb = combat.StateOf(b);
                output.WriteLine($"threads {threads}: {ticks} ticks ({ticks / 30f:0.0} s); "
                    + $"plated thrown {sa.Thrown} landed {sa.Landed} taken {sa.Taken}; bare thrown {sb.Thrown} landed {sb.Landed} taken {sb.Taken}");

                Assert.True(world.Characters.Cold(a.Slot)!.Medical!.Incapacitated != world.Characters.Cold(b.Slot)!.Medical!.Incapacitated);

                if (first is null)
                {
                    first = [.. combat.Log];
                    hash = world.StateHash();
                }
                else
                {
                    Assert.Equal(first, combat.Log);
                    Assert.Equal(hash, world.StateHash());
                }
            }
        }

        Assert.InRange(first!.Count, 4, 400);
    }
}
