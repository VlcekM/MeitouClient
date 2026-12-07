using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// Character admission is recorded at insertion, then reported only once its live generation is committed and its setup has finished.
/// </summary>
public class CharacterLoadedTests
{
    sealed class OnLoad(Action<SimWorld, CharacterLoaded> read) : ICharacterLoadedObserver
    {
        public void Loaded(SimWorld world, in CharacterLoaded notice) => read(world, notice);
    }

    static SimWorld Bare(params ITickSystem[] systems) =>
        new(new WorldSettings { Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability(SyntheticTown.Ground), systems);

    static CharacterId Spawn(SimWorld world, string name) =>
        world.Characters.Spawn(default, new CharacterCold { Name = name }, world.Tick);

    /// <summary>
    /// The generated slave squad receives its shackles after its members enter the table. The worker plan must expose them.
    /// </summary>
    [Fact]
    public void Generated_residents_have_their_squad_and_post_spawn_equipment_on_the_simulation_owner()
    {
        var slaves = SyntheticTown.Rec("slaves-t", FcsRecordType.SquadTemplate, "Workers");
        slaves.References["squad"] = [SyntheticTown.Ref("2-t", 1)];
        var shackles = SyntheticTown.Rec("SHACKLES", FcsRecordType.Armour, "Shackles");
        shackles.Ints["slot"] = (int)AttachSlot.Boots;
        shackles.Bools["is locked"] = true;
        var db = SyntheticTown.Database(residentSquads: 1, overrideFlag: true, anatomy: true, extra: [slaves, shackles],
            changePatrol: t => t.References["slaves"] = [SyntheticTown.Ref("slaves-t", 1)]);
        List<(CharacterId Id, bool Member, bool Slave, bool Chained, int Thread, long Tick)> seen = [];
        var observer = new OnLoad((w, n) =>
        {
            var cold = w.Characters.Cold(n.Character.Slot)!;
            bool member = w.Squads.Find(cold.SquadId)?.Members.Contains(n.Character) == true;
            bool chained = cold.Inventory?.Items.Any(i => i.Record == "SHACKLES" && i.Section == "boots") == true;
            seen.Add((n.Character, member, cold.SlaveState == 1, chained, Environment.CurrentManagedThreadId, n.Tick));
        });
        using var world = SyntheticTown.World(5, 1, db: db, settings: new PopulationSettings { Background = true }, extra: [observer]);
        using var population = world.SystemOf<PopulationSystem>()!;
        world.TellReady(false);

        Assert.True(SpinWait.SpinUntil(() => world.PreparePopulation(SyntheticTown.Centre), TimeSpan.FromSeconds(10)));
        world.PreparePopulation(SyntheticTown.Centre);
        Assert.Equal(world.Characters.Count, seen.Count);
        Assert.Equal(seen.Count, seen.Select(e => e.Id).Distinct().Count());
        Assert.All(seen, e => Assert.Equal((true, Environment.CurrentManagedThreadId, 0L), (e.Member, e.Thread, e.Tick)));
        Assert.Contains(seen, e => e.Slave && e.Chained);
    }

    /// <summary>
    /// SaveLoader initially restores the player, then the NPC when its platoon returns. The real captured id sidecar supplies both identities.
    /// </summary>
    [Fact]
    public void Save_restore_publishes_the_player_at_readiness_and_the_NPC_when_its_platoon_materializes()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        using var original = SyntheticTown.World(5, 1, db: db, bodies: true);
        var population = original.SystemOf<PopulationSystem>()!;
        var player = population.StartPlayer(original, NewGameStart.From(db.Find("40-t")!));
        original.TellReady(false);
        original.RunTicks(5);
        var npc = original.Squads.All.First(s => s.Town >= 0 && s.Id != player.Id).Members[0];
        var playerId = original.LastingIds.GetOrGive(player.Members[0]);
        var npcId = original.LastingIds.GetOrGive(npc);
        Assert.False(playerId.IsNone || npcId.IsNone);
        var save = SaveCapture.Capture(original, population.Data, new SaveClock(1, 13, 0));

        List<(LastingId Id, bool Member, bool HasInventory)> seen = [];
        var observer = new OnLoad((w, n) =>
        {
            var cold = w.Characters.Cold(n.Character.Slot)!;
            seen.Add((cold.LastingId, w.Squads.Find(cold.SquadId)?.Members.Contains(n.Character) == true, cold.Inventory is not null));
        });
        using var restored = SyntheticTown.World(5, 1, db: db, bodies: true, extra: [observer]);
        SaveLoader.Load(restored, save, restored.SystemOf<PopulationSystem>()!.Data);
        Assert.Empty(seen);
        restored.TellReady(true);
        restored.TellReady(true);
        Assert.Single(seen, e => e.Id == playerId && e.Member && e.HasInventory);
        Assert.DoesNotContain(seen, e => e.Id == npcId);

        restored.PreparePopulation(SyntheticTown.Centre);
        restored.RunTicks(200);
        Assert.Single(seen, e => e.Id == npcId && e.Member && e.HasInventory);
        Assert.Single(seen, e => e.Id == playerId);
    }

    sealed record MakeCharacter : SimCommand, IPausedCommand;

    /// <summary>
    /// Builds a real registered system so faults go through the engine's per-mod boundary.
    /// </summary>
    static SimWorld Registered(ITickSystem system, OnLoad observer, StandardParts parts = StandardParts.None)
    {
        var extensions = new SimulationExtensions();
        extensions.Systems.Add(new("test", "setup", SystemAnchor.End, _ => system));
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = StandardSystems.Build(SyntheticTown.Data(SyntheticTown.Database()), walk,
            new StandardSystemOptions { Parts = parts, Extensions = extensions }).Systems;
        return Bare([.. systems, observer]);
    }

    /// <summary>
    /// Runs the test's setup when a paused make command is due.
    /// </summary>
    sealed class OnPaused(Action<SimWorld> make) : IPausedCommandHandler
    {
        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            if (commands.Any(c => c is MakeCharacter)) make(world);
        }
    }

    /// <summary>
    /// Raw table inserts belong to their handler. A completed native spawn between them owns a separate admission.
    /// </summary>
    [Fact]
    public void Nested_native_setup_keeps_insertion_order_and_survives_an_enclosing_handler_fault()
    {
        List<CharacterId> inserted = [], seen = [];
        var handler = new OnPaused(w =>
        {
            inserted.Add(Spawn(w, "First"));
            inserted.Add(w.SystemOf<PopulationSystem>()!.SpawnSandbox(w, "2-t", Vector2.Zero, player: false));
            inserted.Add(Spawn(w, "Last"));
            throw new InvalidOperationException("outer setup failed");
        });
        using var world = Registered(handler, new OnLoad((_, n) => seen.Add(n.Character)), StandardParts.Population);
        using var population = world.SystemOf<PopulationSystem>()!;
        world.TellReady(false);
        world.Commands.Enqueue(new MakeCharacter { Tick = 0 });
        world.ApplyPausedInterfaceCommands();
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(3, inserted.Count);
        Assert.All(inserted, id => Assert.True(world.Characters.IsAlive(id)));
        Assert.True(world.TryTakeModFaultNotice(out _));
        Assert.Equal([inserted[1]], seen);
    }

    [Fact]
    public void A_passive_load_observer_leaves_the_hash_and_state_watch_alone_and_releases_the_table_on_disposal()
    {
        using var plain = Bare();
        var calls = new List<CharacterId>();
        CharacterTable table;
        using (var observed = Bare(new OnLoad((_, n) => calls.Add(n.Character))))
        {
            table = observed.Characters;
            plain.TellReady(false);
            observed.TellReady(false);
            Spawn(plain, "Resident");
            var who = Spawn(observed, "Resident");
            plain.RunTick();
            observed.RunTick();

            Assert.Equal(who, Assert.Single(calls));
            Assert.Null(table.Cold(who.Slot)!.StateWatch);
            Assert.Equal(plain.StateHash(), observed.StateHash());
            Assert.NotNull(table.Watch);
        }

        Assert.Null(table.Watch);
    }
}
