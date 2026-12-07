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

    sealed class OnRemove(Action<SimWorld, CharacterRemoved> read) : ICharacterRemovedObserver
    {
        public void Removed(SimWorld world, in CharacterRemoved notice) => read(world, notice);
    }

    static SimWorld Bare(params ITickSystem[] systems) =>
        new(new WorldSettings { Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability(SyntheticTown.Ground), systems);

    static CharacterId Spawn(SimWorld world, string name) =>
        world.Characters.Spawn(default, new CharacterCold { Name = name }, world.Tick);

    /// <summary>
    /// The generated slave squad receives its shackles after its members enter the table. Both the immediate and worker plans must expose them.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generated_residents_have_their_squad_and_post_spawn_equipment_on_the_simulation_owner(bool background)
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
        using var world = SyntheticTown.World(5, 1, db: db, settings: new PopulationSettings { Background = background }, extra: [observer]);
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
    /// A stored NPC returns under another live id carrying its existing lasting id. Merely observing the first visit issues no ids.
    /// </summary>
    [Fact]
    public void Streaming_a_stored_character_back_preserves_only_its_lasting_identity()
    {
        List<(CharacterId Live, LastingId Lasting)> seen = [];
        var observer = new OnLoad((w, n) => seen.Add((n.Character, w.Characters.Cold(n.Character.Slot)!.LastingId)));
        using var world = SyntheticTown.World(5, 1, settings: new PopulationSettings { CheckEveryTicks = 1 }, extra: [observer]);
        world.TellReady(false);
        world.RunTicks(2);
        Assert.NotEmpty(seen);
        Assert.All(seen, e => Assert.True(e.Lasting.IsNone));

        var first = world.Squads.All.First().Members[0];
        var persistent = world.LastingIds.GetOrGive(first);
        Assert.False(persistent.IsNone);
        seen.Clear();
        world.Commands.Enqueue(new FocusCommand(new Vector3(-50000, 0, -50000)) { Tick = world.Tick });
        world.RunTicks(180);
        Assert.False(world.Characters.IsAlive(first));
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(180);

        var again = Assert.Single(seen, e => e.Lasting == persistent);
        Assert.NotEqual(first, again.Live);
        Assert.True(world.Characters.IsAlive(again.Live));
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

    [Fact]
    public void Slot_reuse_skips_the_transient_load_and_keeps_the_original_pre_removal_callback()
    {
        List<(CharacterId Id, bool Alive)> removed = [];
        List<(CharacterId Id, string Name, bool NoInventory)> loaded = [];
        var leaving = new OnRemove((w, n) => removed.Add((n.Character, w.Characters.TryResolveNext(n.Character, out _))));
        var entering = new OnLoad((w, n) =>
        {
            var cold = w.Characters.Cold(n.Character.Slot)!;
            loaded.Add((n.Character, cold.Name, cold.Inventory is null));
        });
        using var world = Bare(leaving, entering);
        world.TellReady(false);
        var transient = Spawn(world, "Transient");
        Assert.True(world.Characters.Remove(transient));
        var replacement = Spawn(world, "Replacement");
        Assert.Equal(transient.Slot, replacement.Slot);
        Assert.NotEqual(transient.Generation, replacement.Generation);
        Assert.Empty(loaded);
        world.ApplyPausedInterfaceCommands();
        world.ApplyPausedInterfaceCommands();
        world.RunTick();

        Assert.Equal((transient, true), Assert.Single(removed));
        Assert.Equal((replacement, "Replacement", true), Assert.Single(loaded));
    }

    sealed record MakeCharacter : SimCommand, IPausedCommand;

    sealed class PausedSetup(bool fail) : IPausedCommandHandler
    {
        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            if (!commands.Any(c => c is MakeCharacter)) return;

            var who = Spawn(world, "Placing");
            if (fail) throw new InvalidOperationException("interrupted setup");

            world.Characters.Cold(who.Slot)!.Name = "Placed";
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paused_steps_publish_only_completed_setup_and_preserve_prior_admissions(bool fail)
    {
        List<string> names = [];
        using var world = Bare(new PausedSetup(fail), new OnLoad((w, n) => names.Add(w.Characters.Cold(n.Character.Slot)!.Name)));
        world.TellReady(false);
        Spawn(world, "Before");
        world.Commands.Enqueue(new MakeCharacter { Tick = world.Tick });

        if (fail) Assert.Throws<InvalidOperationException>(world.ApplyPausedInterfaceCommands);
        else world.ApplyPausedInterfaceCommands();
        world.ApplyPausedInterfaceCommands();
        Assert.Equal(0, world.Tick);
        Assert.Equal(fail ? new[] { "Before" } : ["Before", "Placed"], names);
    }

    sealed class SecondTownFails(TownLifecycleTrace towns) : IAppearanceSource
    {
        public CharacterAppearance? Create(string recordId, string? factionId, int seed) =>
            towns.Events.Count == 0 ? null : throw new InvalidOperationException("second town build failed");
    }

    [Fact]
    public void A_committed_towns_characters_are_reported_after_a_later_town_fails_in_the_same_loading_step()
    {
        var towns = new TownLifecycleTrace();
        var db = SyntheticTown.Database();
        var at = SyntheticTown.Centre;
        var data = PopulationData.Create(db, [new("first", "30-t", at, null), new("second", "30-t", at + Vector3.UnitX * 500, null)],
            appearances: new SecondTownFails(towns));
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population).Systems;
        List<CharacterId> seen = [];
        using var world = Bare([.. systems, towns, new OnLoad((_, n) => seen.Add(n.Character))]);
        using var population = world.SystemOf<PopulationSystem>()!;
        world.TellReady(false);

        var error = Assert.Throws<InvalidOperationException>(() => world.PreparePopulation(at));
        Assert.Equal("second town build failed", error.Message);
        Assert.Equal("first", Assert.Single(towns.Events).Placement);
        Assert.Equal(SiteStatus.Loading, population.StatusOf(1));
        var residents = world.Squads.All.SelectMany(s => s.Members).ToArray();
        Assert.NotEmpty(residents);
        Assert.All(residents, id => Assert.True(world.Characters.IsAlive(id)));
        Assert.Empty(seen);

        world.ApplyPausedInterfaceCommands();
        world.ApplyPausedInterfaceCommands();
        Assert.Equal(residents, seen);
    }

    [Fact]
    public void A_registered_paused_handler_that_faults_cannot_publish_its_partial_character()
    {
        var extensions = new SimulationExtensions();
        extensions.Systems.Add(new("test", "faulting setup", SystemAnchor.End, _ => new PausedSetup(true)));
        extensions.Systems.Add(new("test", "completed setup", SystemAnchor.End, _ => new PausedSetup(false)));
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = StandardSystems.Build(SyntheticTown.Data(SyntheticTown.Database()), walk,
            new StandardSystemOptions { Parts = StandardParts.None, Extensions = extensions }).Systems;
        List<string> seen = [];
        using var world = Bare([.. systems, new OnLoad((w, n) => seen.Add(w.Characters.Cold(n.Character.Slot)!.Name))]);
        world.TellReady(false);
        Spawn(world, "Before");
        world.Commands.Enqueue(new MakeCharacter { Tick = world.Tick });

        world.ApplyPausedInterfaceCommands();
        Assert.True(world.TryTakeModFaultNotice(out _));
        Assert.Equal(3, world.Characters.Count);
        Assert.Equal("Placing", world.Characters.Cold(1)!.Name);
        world.ApplyPausedInterfaceCommands();
        Assert.Equal(["Before", "Placed"], seen);
    }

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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nested_native_setup_keeps_insertion_order_and_survives_an_enclosing_handler_fault(bool fail)
    {
        List<CharacterId> inserted = [], seen = [];
        var handler = new OnPaused(w =>
        {
            inserted.Add(Spawn(w, "First"));
            inserted.Add(w.SystemOf<PopulationSystem>()!.SpawnSandbox(w, "2-t", Vector2.Zero, player: false));
            inserted.Add(Spawn(w, "Last"));
            if (fail) throw new InvalidOperationException("outer setup failed");
        });
        using var world = Registered(handler, new OnLoad((_, n) => seen.Add(n.Character)), StandardParts.Population);
        using var population = world.SystemOf<PopulationSystem>()!;
        world.TellReady(false);
        world.Commands.Enqueue(new MakeCharacter { Tick = 0 });
        world.ApplyPausedInterfaceCommands();
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(3, inserted.Count);
        Assert.All(inserted, id => Assert.True(world.Characters.IsAlive(id)));
        Assert.Equal(fail, world.TryTakeModFaultNotice(out _));
        Assert.Equal(fail ? [inserted[1]] : inserted, seen);
    }

    /// <summary>
    /// A mod that inserts and throws at one of the serial boundaries which can consume its fault.
    /// </summary>
    sealed class FaultAt(string phase) : IWorldReady, IOrderTaker, ISnapshotSource, ITaskOwner, ITaskHandler
    {
        internal CharacterId Partial { get; private set; } = CharacterId.None;

        void Check(SimWorld world, string where)
        {
            if (phase != where) return;
            Partial = Spawn(world, "Incomplete");
            throw new InvalidOperationException(where);
        }

        public void Ready(SimWorld world, bool fromSave) => Check(world, "ready");
        public IReadOnlyList<SimCommand> Take(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            Check(world, "orders");
            return commands;
        }

        public void RegisterTasks(TaskHandlers tasks) => tasks.Register(CharacterTask.Operate, this);
        public void Start(SimWorld world, int slot, in TaskRequest request) => Check(world, "task start");
        public void End(SimWorld world, int slot, CharacterTask task, TaskEnd reason) => Check(world, "task end");
        public bool Done(SimWorld world, int slot, CharacterTask task)
        {
            Check(world, "task done");
            return true;
        }

        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            Check(world, "inputs");
            var handler = world.Tasks.Of(CharacterTask.Operate)!;
            if (phase == "task start") handler.Start(world, 0, default);
            if (phase == "task end") handler.End(world, 0, CharacterTask.Operate, TaskEnd.Stopped);
            if (phase == "task done") handler.Done(world, 0, CharacterTask.Operate);
        }
        public void Schedule(SimWorld world) => Check(world, "schedule");
        public void Act(SimWorld world, Partition partition, EffectBuffer effects)
        {
            if (phase == "apply" && partition.Index == 0) effects.Emit(0, 0, 0);
        }

        public void Apply(SimWorld world, in Effect effect) => Check(world, "apply");
        public void SlowWorld(SimWorld world) => Check(world, "slow world");
        public object? Publish(SimWorld world)
        {
            Check(world, "publish");
            return null;
        }
    }

    /// <summary>
    /// The native fault notice and resident survive. Initial reconciliation, the committing tick and later steps all skip the incomplete id.
    /// </summary>
    [Theory]
    [InlineData("ready")]
    [InlineData("orders")]
    [InlineData("inputs")]
    [InlineData("schedule")]
    [InlineData("apply")]
    [InlineData("slow world")]
    [InlineData("publish")]
    [InlineData("task start")]
    [InlineData("task end")]
    [InlineData("task done")]
    public void A_caught_serial_fault_excludes_only_its_incomplete_generation(string phase)
    {
        List<CharacterId> seen = [];
        var fault = new FaultAt(phase);
        using var world = Registered(fault, new OnLoad((_, n) => seen.Add(n.Character)));
        var before = Spawn(world, "Before");
        world.TellReady(false);
        world.Commands.Enqueue(new MakeCharacter { Tick = 0 });
        world.RunTick();
        if (phase == "publish") world.Publish();
        world.ApplyPausedInterfaceCommands();

        Assert.True(world.TryTakeModFaultNotice(out _));
        Assert.True(world.Characters.IsAlive(fault.Partial));
        Assert.Equal(before, Assert.Single(seen));
        world.RunTick();   // removal resolves against the writable buffer
        Assert.True(world.Characters.Remove(fault.Partial));
        var replacement = Spawn(world, "Replacement");
        Assert.Equal(fault.Partial.Slot, replacement.Slot);
        Assert.NotEqual(fault.Partial.Generation, replacement.Generation);
        world.ApplyPausedInterfaceCommands();
        Assert.Equal([before, replacement], seen);
    }

    /// <summary>
    /// A just-swapped generation reads through Previous and Cold. The write-side lookup helpers catch up on the following tick.
    /// </summary>
    [Fact]
    public void The_committed_name_and_existing_lasting_id_are_readable_at_delivery()
    {
        CharacterId who = CharacterId.None;
        LastingId lasting = LastingId.None;
        var make = new OnPaused(w =>
        {
            who = Spawn(w, "Placed");
            lasting = w.LastingIds.GetOrGive(who);
        });
        List<(bool Alive, int Generation, string Name, LastingId Lasting, string NextName, CharacterId NextId)> reads = [];
        var read = new OnLoad((w, n) =>
        {
            var table = w.Characters;
            var cold = table.Cold(n.Character.Slot)!;
            reads.Add((table.IsAlive(n.Character), table.Previous[n.Character.Slot].Generation, cold.Name, cold.LastingId,
                table.NameOf(n.Character), w.LastingIds.Find(cold.LastingId)));
        });
        using var world = Bare(make, read);
        world.TellReady(false);
        world.Commands.Enqueue(new MakeCharacter { Tick = 0 });
        world.ApplyPausedInterfaceCommands();

        Assert.False(lasting.IsNone);
        Assert.Equal((true, who.Generation, "Placed", lasting, "", CharacterId.None), Assert.Single(reads));
        world.RunTick();
        Assert.Equal("Placed", world.Characters.NameOf(who));
        Assert.Equal(who, world.LastingIds.Find(lasting));
    }

    [Fact]
    public void Failures_are_isolated_in_registration_order_and_an_unobserved_world_needs_no_holder_or_watch()
    {
        List<string> calls = [];
        var bad = new OnLoad((_, _) =>
        {
            calls.Add("bad");
            throw new InvalidOperationException("test observer");
        });
        var good = new OnLoad((w, n) => calls.Add(w.Characters.Cold(n.Character.Slot)!.Name));
        using var plain = Bare();
        using var world = Bare(bad, good);
        Assert.Null(plain.StateObservers.Loaded);
        Assert.Null(plain.Characters.Watch);
        Spawn(world, "first");
        world.TellReady(false);
        Spawn(world, "second");
        world.RunTick();
        Assert.Equal(["bad", "first", "second"], calls);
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

    [Fact]
    public void Discarded_worlds_and_their_pending_admissions_stay_silent()
    {
        List<string> calls = [];
        OnLoad Probe() => new((w, n) => calls.Add(w.Characters.Cold(n.Character.Slot)!.Name));
        using (var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), SyntheticTown.Ground, systems: [Probe()]))
        {
            session.World.TellReady(false);
            Spawn(session.World, "pending in old world");
            Assert.Throws<InvalidOperationException>(() => session.ReplaceWorld([Probe()], w =>
            {
                Spawn(w, "failed candidate");
                w.ApplyPausedInterfaceCommands();
                throw new InvalidOperationException("failed setup");
            }));
            var accepted = session.ReplaceWorld([Probe()], w => Spawn(w, "accepted"));
            Assert.Empty(calls);
            accepted.TellReady(true);
            accepted.ApplyPausedInterfaceCommands();
            Spawn(accepted, "pending at shutdown");
        }

        Assert.Equal(["accepted"], calls);
    }
}
