using System.Numerics;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Tests.Combat;
using static Meitou.Tests.Combat.CombatFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Engine;

/// <summary>
/// The dedicated server's anonymous combat data (<c>--combat-data</c>).
/// </summary>
public sealed class CombatDataTests : IDisposable
{
    /// <summary>
    /// Two clans' places in the faction list, high enough to be told from the numbers in the file.
    /// </summary>
    const int North = 71, South = 72;

    /// <summary>
    /// A folder of the test's own.
    /// </summary>
    readonly string _folder = Path.Combine(Path.GetTempPath(), "meitou-combat-" + Guid.NewGuid().ToString("N"));

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>
    /// A world with the duel's systems and, with <paramref name="data"/>, its recorder last.
    /// </summary>
    static SimWorld World(CombatData? data, int threads = 1)
    {
        var combat = new CombatSystem(KatanaTechniques(), Constants, Meitou.Tests.Bodies.BodyFixtures.BaseGame, BodyOptions.Default,
            DuelFixture.Lengths, new CombatOptions());
        var settings = new WorldSettings { Seed = 11, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 };
        ITickSystem[] recorder = data is null ? [] : [data.System.Create(new SystemBuildContext(null!, []))!];
        var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), [combat, Senses(combat), .. recorder]);
        world.Players.AddFaction(North);
        world.Players.AddFaction(South);
        return world;
    }

    /// <summary>
    /// A character of a clan (or an NPC of the same faction number).
    /// </summary>
    static CharacterId Spawn(SimWorld world, string name, int faction, float x, bool player = true, float skill = 50)
    {
        var cold = new Combatant { Name = name, Attack = skill, WeaponSkill = skill, Strength = skill }.MakeCold();
        cold.Faction = faction;
        cold.IsPlayer = player;
        return world.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 150, -2000), Health = 100 }, cold, 0);
    }

    /// <summary>
    /// Two rivals fighting until one is down, then on until both are quiet for long enough to end the fight.
    /// </summary>
    static ulong Duel(CombatData? data, int threads = 1)
    {
        using var world = World(data, threads);
        var a = Spawn(world, "Secret Alice", North, 1000, skill: 80);
        var b = Spawn(world, "Secret Bob", South, 1014, skill: 20);
        Spawn(world, "Secret Carol", North, 1500);
        Spawn(world, "Secret Dan", North, 5000);
        world.Commands.Enqueue(new AttackOrder([a], b) { Tick = 0 });
        world.Commands.Enqueue(new AttackOrder([b], a) { Tick = 0 });

        DuelFixture.RunToEnd(world, a, b);
        Assert.True(DuelFixture.Down(world, b));
        world.RunTicks(1200);
        return world.StateHash();
    }

    /// <summary>
    /// The rows of the only file, split at the commas.
    /// </summary>
    string[][] Rows()
    {
        string[] lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(_folder)));
        Assert.Equal(CombatDataFile.Header, lines[0]);
        return [.. lines.Skip(1).Select(l => l.Split(','))];
    }

    /// <summary>
    /// A real duel writes its start, its knockout by the winner and its end, with the clan mate nearby counted and the far one not, and no name.
    /// Catches a wrong attacker, clan or group, a fight that never ends, and a name reaching the file.
    /// </summary>
    [Fact]
    public void A_duel_is_recorded_without_names()
    {
        using (var data = new CombatData(new CombatDataFile(_folder))) Duel(data);

        var rows = Rows();
        var start = Assert.Single(rows, r => r[1] == "fight_start");
        Assert.Equal(["2", "1"], start[8..10].Order().Reverse());   // North has two within 100 m, South one

        var down = rows.First(r => r[1] == "knockout");
        Assert.NotEqual(down[2], down[4]);
        Assert.NotEqual(down[3], down[5]);
        Assert.Equal("-2000", down[7]);
        Assert.Contains(rows, r => r[1] == "fight_end");

        Assert.All(rows, r => Assert.Equal(12, r.Length));
        Assert.DoesNotContain("Secret", File.ReadAllText(Directory.GetFiles(_folder)[0]));
        Assert.All(rows, r => Assert.DoesNotContain(r[3], new[] { "71", "72" }));
    }

    /// <summary>
    /// The recorder changes nothing: the same fight ends in the same state with and without it, on one thread and on four.
    /// </summary>
    [Fact]
    public void Recording_leaves_the_world_as_it_was()
    {
        ulong plain = Duel(null);
        using var data = new CombatData(new CombatDataFile(_folder));

        Assert.Equal(plain, Duel(data));
        Assert.Equal(plain, Duel(data, threads: 4));
    }

    /// <summary>
    /// Clan mates sparring and NPCs fighting are no fights; a death names its killer, an NPC as 0; goods count only from another clan's, by hand
    /// and not when caught.
    /// </summary>
    [Fact]
    public void Only_events_between_clans_are_kept()
    {
        using (var data = new CombatData(new CombatDataFile(_folder)))
        {
            using var world = World(null);
            var recorder = (CombatRecorder)data.System.Create(new SystemBuildContext(null!, []))!;
            var a = Spawn(world, "a", North, 0);
            var mate = Spawn(world, "mate", North, 10);
            var rival = Spawn(world, "rival", South, 20);
            var npc = Spawn(world, "npc", 5, 30, player: false);

            recorder.HitResolved(world, Hit(a, mate));
            recorder.HitResolved(world, Hit(npc, a));
            recorder.HitResolved(world, Hit(a, npc));
            recorder.Died(world, new CharacterDeath { Victim = a, Killer = npc });
            recorder.Died(world, new CharacterDeath { Victim = npc, Killer = a });

            recorder.GoodsTaken(world, Take(rival, North, a, caught: false));
            recorder.GoodsTaken(world, Take(rival, North, CharacterId.None, caught: false));
            recorder.GoodsTaken(world, Take(rival, North, a, caught: true));
            recorder.GoodsTaken(world, Take(mate, North, a, caught: false));
            recorder.GoodsTaken(world, Take(rival, 5, npc, caught: false));
        }

        var rows = Rows();
        Assert.Equal(["death", "goods_taken", "goods_taken"], rows.Select(r => r[1]));
        Assert.Equal(["0", "0", "2", "1"], rows[0][2..6]);
        Assert.Equal(["3", "2", "2", "1"], rows[1][2..6]);
        Assert.Equal(["3", "2", "", "1"], rows[2][2..6]);
        Assert.Equal(["12-t", "3"], rows[1][10..12]);

        static CombatHit Hit(CharacterId attacker, CharacterId victim) => new() { Attacker = attacker, Victim = victim };

        static GoodsTaken Take(CharacterId taker, int faction, CharacterId owner, bool caught) =>
            new() { Taker = taker, OwnerFaction = faction, Owner = owner, Site = "", Record = "12-t", Units = 3, Caught = caught };
    }

    /// <summary>
    /// The folder never passes its limit over several runs, each run gets the next number, and every line written is whole.
    /// </summary>
    [Fact]
    public void The_folder_stays_under_its_limit()
    {
        for (int run = 0; run < 3; run++)
        {
            using var file = new CombatDataFile(_folder, maxBytes: 500);
            for (int i = 0; i < 6; i++) file.Add("0123456789,0123456789,0123456789");
        }

        var files = new DirectoryInfo(_folder).GetFiles();
        Assert.True(files.Sum(f => f.Length) <= 500);
        Assert.Equal(["combat-0001.csv", "combat-0002.csv"], files.Select(f => f.Name).Order());
        Assert.All(files.SelectMany(f => File.ReadAllLines(f.FullName)),
            l => Assert.True(l == CombatDataFile.Header || l == "0123456789,0123456789,0123456789"));
    }

    /// <summary>
    /// The switch needs a dedicated server that listens, on the command line and in meitou.server.json.
    /// </summary>
    [Fact]
    public void The_switch_needs_a_dedicated_server()
    {
        Assert.False(GameOptions.Split(["--server", "--no-gpu", "--listen", "27800"]).Item1.CombatData);
        Assert.True(GameOptions.Split(["--server", "--no-gpu", "--listen", "27800", "--combat-data"]).Item1.CombatData);
        Assert.Throws<ArgumentException>(() => GameOptions.Split(["--combat-data"]));
        Assert.Throws<ArgumentException>(() => GameOptions.Split(["--server", "--listen", "27800", "--stop-with-host", "--combat-data"]));
    }
}
