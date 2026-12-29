using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Simulation.Bodies.StatusEffectChangeKind;

namespace Meitou.Tests.Modding;

/// <summary>
/// The effect registry is process-wide. Other worlds must not run while these tests install and clear their effects.
/// </summary>
[CollectionDefinition(nameof(StatusEffectCollection), DisableParallelization = true)]
public sealed class StatusEffectCollection { }

/// <summary>
/// Tests when observers are notified and which character each change belongs to.
/// </summary>
[Collection(nameof(StatusEffectCollection))]
public sealed class StatusEffectObserverTests : IDisposable
{
    /// <summary>
    /// Each stack adds five strength through both modifier paths.
    /// </summary>
    static readonly StatusEffect Tonic = new("observer.tonic", "Tonic")
    {
        Stacking = StatusEffectStacking.Stack,
        MaxStacks = 2,
        Modifiers = [new(StatsEnumerated.Strength, 2)],
        Terms = [new(ModifierTarget.Of(StatsEnumerated.Strength), ModifierOp.Add, 3)],
    };

    /// <summary>
    /// Registers the effect before any world starts.
    /// </summary>
    public StatusEffectObserverTests() => StatusEffects.Add(Tonic);

    /// <summary>
    /// Clears the shared registry before the next test.
    /// </summary>
    public void Dispose() => StatusEffects.Clear();

    /// <summary>
    /// A flat world with the observers in registration order.
    /// </summary>
    static SimWorld Start(params ITickSystem[] systems) =>
        new(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0), systems);

    /// <summary>
    /// Adds a character with the given stats.
    /// </summary>
    static CharacterId Spawn(SimWorld world, CharacterStats stats) =>
        world.Characters.Spawn(new CharacterHot { Health = 100 }, new CharacterCold { Stats = stats }, world.Tick);

    /// <summary>
    /// Runs a test's callback synchronously so it can record the state visible at delivery.
    /// </summary>
    sealed class Observer(Action<SimWorld, StatusEffectChange> hear) : IStatusEffectObserver
    {
        /// <summary>
        /// Forwards a single notification to the test.
        /// </summary>
        public void StatusEffectChanged(SimWorld world, in StatusEffectChange change) => hear(world, change);
    }

    /// <summary>
    /// A capped repeat still counts. Ordinary countdown is silent, expiry reports the last tick and explicit removal keeps its own cause.
    /// </summary>
    [Fact]
    public void Applications_and_endings_report_both_states_after_the_modifiers_change()
    {
        var stats = new CharacterStats { [StatsEnumerated.Strength] = 10 };
        var heard = new List<(StatusEffectChange Change, float Strength)>();
        using var world = Start(new Observer((_, change) => heard.Add((change, stats.Strength))));
        var id = Spawn(world, stats);
        double hours = 1.5 * world.TickSeconds / SimWorld.SecondsPerGameHour;   // rounded up to two ticks

        Assert.True(Tonic.Apply(world, id, hours));
        Assert.True(Tonic.Apply(world, id, hours));
        Assert.True(Tonic.Apply(world, id, hours));
        world.RunTicks(2);
        Assert.True(Tonic.Apply(world, id, double.PositiveInfinity));
        Assert.True(Tonic.Remove(world, id));

        var first = new ActiveStatusEffect(Tonic.Id, 2, 1);
        var capped = first with { Stacks = 2 };
        var lasting = new ActiveStatusEffect(Tonic.Id, -1, 1);
        Assert.Equal([
            (new StatusEffectChange(0, id, Applied, null, first), 15f),
            (new StatusEffectChange(0, id, Reapplied, first, capped), 20f),
            (new StatusEffectChange(0, id, Reapplied, capped, capped), 20f),
            (new StatusEffectChange(1, id, Expired, capped with { TicksLeft = 1 }, null), 10f),
            (new StatusEffectChange(2, id, Applied, null, lasting), 15f),
            (new StatusEffectChange(2, id, Removed, lasting, null), 10f),
        ], heard);
    }

    /// <summary>
    /// A Slowshift tick advances the game clock twice. Expiry preserves the whole remaining duration.
    /// </summary>
    [Fact]
    public void Expiry_reports_the_remaining_clock_steps_before_a_long_tick()
    {
        var heard = new List<StatusEffectChange>();
        using var world = Start(new Observer((_, change) => heard.Add(change)));
        var id = Spawn(world, new CharacterStats());
        double hours = 3.5 * world.Settings.TickSeconds / SimWorld.SecondsPerGameHour;
        Assert.True(Tonic.Apply(world, id, hours));

        world.SetTickSeconds(2 * world.Settings.TickSeconds);
        world.RunTicks(2);

        var first = new ActiveStatusEffect(Tonic.Id, 4, 1);
        Assert.Equal([
            new StatusEffectChange(0, id, Applied, null, first),
            new StatusEffectChange(1, id, Expired, first with { TicksLeft = 2 }, null),
        ], heard);
        Assert.Null(Tonic.On(world, id));
    }

    /// <summary>
    /// A fault disables only the observer that threw. A nested change takes effect at once, disables nobody and is told after the outer one, to every
    /// observer in the same order.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Throwing_observers_are_disabled_and_hashed_while_a_nested_change_is_told_after_the_outer_one(bool apply)
    {
        var stats = new CharacterStats();
        var calls = new List<string>();
        using var world = Start(new Observer((_, _) =>
        {
            calls.Add("throw");
            throw new InvalidOperationException();
        }), new Observer((w, change) =>
        {
            calls.Add($"nested {change.Kind}");
            if (change.Kind != Applied) return;

            if (apply) Tonic.Apply(w, change.Character, double.PositiveInfinity);
            else StatusEffects.Forget(stats, Tonic.Id);
        }), new Observer((_, change) => calls.Add(change.Kind.ToString())));
        using var control = Start();
        var id = Spawn(world, stats);
        var other = Spawn(control, new CharacterStats());
        Assert.Equal(control.StateHash(), world.StateHash());

        Assert.True(Tonic.Apply(world, id, 1));
        Assert.True(Tonic.Apply(control, other, 1));
        Assert.True(apply ? Tonic.Apply(control, other, double.PositiveInfinity) : Tonic.Remove(control, other));
        Assert.Equal(Tonic.On(control, other), Tonic.On(stats));
        Assert.NotEqual(control.StateHash(), world.StateHash());
        string second = apply ? "Reapplied" : "Removed";
        Assert.Equal(["throw", "nested Applied", "Applied", $"nested {second}", second], calls);
    }

    /// <summary>
    /// Registering after the character arrived does not replay its save. Only the successful Forget reports the unregistered id.
    /// </summary>
    [Fact]
    public void A_late_observer_sees_only_the_successful_removal_of_an_orphan()
    {
        const string orphan = "gone.effect";
        var stats = CharacterStats.ReadSave(new Dictionary<string, float> { [ActiveStatusEffects.SaveKeyPrefix + orphan] = 9 });
        using var world = Start();
        var id = Spawn(world, stats);
        var heard = new List<StatusEffectChange>();
        world.AddSystem(new Observer((_, change) => heard.Add(change)));

        Assert.False(Tonic.Apply(world, CharacterId.None, 1));
        Assert.False(new StatusEffect(orphan, "Missing").Apply(world, id, 1));
        Assert.False(Tonic.Remove(world, id));
        Assert.True(StatusEffects.Forget(stats, orphan));
        Assert.False(StatusEffects.Forget(stats, orphan));

        var removed = Assert.Single(heard);
        Assert.Equal(orphan, removed.EffectId);
        Assert.Equal(new StatusEffectChange(0, id, Removed, new ActiveStatusEffect(orphan, 9, 1), null), removed);
    }

    /// <summary>
    /// Changes made in a parallel phase take effect at once and are told at the commit, by slot and then in the order made.
    /// </summary>
    [Fact]
    public void Parallel_writes_are_told_at_the_commit_in_slot_order()
    {
        var heard = new List<(CharacterId, StatusEffectChangeKind)>();
        using var world = Start(new Observer((_, change) => heard.Add((change.Character, change.Kind))));
        var stats = new CharacterStats();
        var first = Spawn(world, stats);
        var second = Spawn(world, new CharacterStats());

        world.Characters.Phase = TablePhase.Parallel;
        try
        {
            Assert.True(Tonic.Apply(world, second, double.PositiveInfinity));
            Assert.True(Tonic.Apply(world, first, double.PositiveInfinity));
            Assert.True(StatusEffects.Forget(stats, Tonic.Id));
        }
        finally
        {
            world.Characters.Phase = TablePhase.Outside;
        }

        Assert.Null(Tonic.On(stats));
        Assert.NotNull(Tonic.On(world, second));
        Assert.Empty(heard);
        world.RunTicks(1);
        Assert.Equal([(first, Applied), (first, Removed), (second, Applied)], heard);
    }

    /// <summary>
    /// Forget reports the current owner between ticks. Calling it on detached stats sends no notification.
    /// </summary>
    [Fact]
    public void Forget_follows_the_attached_stats_across_a_tick_boundary_and_replacement()
    {
        var heard = new List<StatusEffectChange>();
        using var world = Start(new Observer((_, change) => heard.Add(change)));
        CharacterStats Saved() => CharacterStats.ReadSave(new Dictionary<string, float> { [ActiveStatusEffects.SaveKeyPrefix + Tonic.Id] = 7 });

        var stats = Saved();
        world.Characters.BeginTick();
        var id = Spawn(world, stats);
        world.Characters.EndTick();
        Assert.True(StatusEffects.Forget(stats, Tonic.Id));

        var old = Saved();
        var cold = world.Characters.Cold(id.Slot)!;
        cold.Stats = old;
        cold.Stats = Saved();
        Assert.True(StatusEffects.Forget(old, Tonic.Id));
        Assert.True(StatusEffects.Forget(cold.Stats, Tonic.Id));
        Assert.Equal([id, id], heard.Select(change => change.Character));
        Assert.All(heard, change => Assert.Equal(Removed, change.Kind));
    }

    /// <summary>
    /// Between ticks Next still knows the old generation, but the slot's stats already belong to its replacement.
    /// </summary>
    [Fact]
    public void A_stale_id_cannot_read_or_change_the_replacement_before_the_next_tick()
    {
        var heard = new List<StatusEffectChange>();
        using var world = Start(new Observer((_, change) => heard.Add(change)));
        var table = world.Characters;
        var old = Spawn(world, new CharacterStats());
        var stats = new CharacterStats();
        table.BeginTick();
        Assert.True(table.Remove(old));
        var next = Spawn(world, stats);
        Assert.True(Tonic.Apply(world, next, double.PositiveInfinity));
        table.EndTick();

        var held = new ActiveStatusEffect(Tonic.Id, -1, 1);
        Assert.Equal(old.Slot, next.Slot);
        Assert.NotEqual(old.Generation, next.Generation);
        Assert.Null(Tonic.On(world, old));
        Assert.False(Tonic.Apply(world, old, 1));
        Assert.False(Tonic.Remove(world, old));
        Assert.Equal(held, Tonic.On(stats));

        table.BeginTick();
        Assert.Equal(held, Tonic.On(world, next));
        Assert.True(Tonic.Remove(world, next));
        table.EndTick();
        Assert.Equal([
            new StatusEffectChange(0, next, Applied, null, held),
            new StatusEffectChange(0, next, Removed, held, null),
        ], heard);
    }

    /// <summary>
    /// Giving the stats to another character before clearing the source must preserve the new owner for either ending.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_transferred_effect_ends_on_its_new_owner(bool removeSource, bool expire)
    {
        var heard = new List<StatusEffectChange>();
        using var world = Start(new Observer((_, change) => heard.Add(change)));
        var stats = new CharacterStats();
        var from = Spawn(world, stats);
        var to = Spawn(world, new CharacterStats());
        Assert.True(Tonic.Apply(world, from, 0.5 * world.Settings.TickSeconds / SimWorld.SecondsPerGameHour));

        var source = world.Characters.Cold(from.Slot)!;
        world.Characters.Cold(to.Slot)!.Stats = source.Stats;
        if (removeSource) Assert.True(world.Characters.Remove(from));
        else source.Stats = null;

        if (expire) world.RunTicks(1);
        else Assert.True(StatusEffects.Forget(stats, Tonic.Id));

        var held = new ActiveStatusEffect(Tonic.Id, 1, 1);
        Assert.Null(Tonic.On(stats));
        Assert.Equal([
            new StatusEffectChange(0, from, Applied, null, held),
            new StatusEffectChange(0, to, expire ? Expired : Removed, held, null),
        ], heard);
    }

    /// <summary>
    /// A world taking over a table owns the event stream. The detached and disposed owners never receive later removals.
    /// </summary>
    [Fact]
    public void Only_the_current_world_observes_removals()
    {
        var heard = new List<SimWorld>();
        var listener = new Observer((world, _) => heard.Add(world));
        using var first = Start(listener);
        var stats = new CharacterStats();
        var id = Spawn(first, stats);
        Assert.True(Tonic.Apply(first, id, 1));
        using (var second = new SimWorld(first.Settings, first.Walkability, [listener], first.Characters))
        {
            Assert.True(StatusEffects.Forget(stats, Tonic.Id));
            Assert.True(Tonic.Apply(second, id, 1));
            Assert.Equal([first, second, second], heard);
        }

        Assert.True(StatusEffects.Forget(stats, Tonic.Id));
        Assert.Equal(3, heard.Count);
        Assert.Null(stats.EffectsOrNull!.Owner);
    }

    /// <summary>
    /// Without a listener even an active effect needs no owner. A late subscription must bind the store without changing simulation state.
    /// </summary>
    [Fact]
    public void Watching_is_lazy_and_removing_a_character_does_not_end_its_effects()
    {
        using var world = Start();
        var stats = new CharacterStats();
        var id = Spawn(world, stats);
        Assert.True(Tonic.Apply(world, id, 1));
        Assert.Null(stats.EffectsOrNull!.Owner);

        var heard = new List<StatusEffectChange>();
        ulong hash = world.StateHash();
        world.AddSystem(new Observer((_, change) => heard.Add(change)));
        Assert.Equal(hash, world.StateHash());
        Assert.True(world.Characters.Remove(id));
        Assert.Null(stats.EffectsOrNull.Owner);

        var next = Spawn(world, stats);
        Assert.NotEqual(id, next);
        Assert.True(StatusEffects.Forget(stats, Tonic.Id));
        Assert.Equal(next, Assert.Single(heard).Character);
    }

    /// <summary>
    /// A temporary suspension hides the character from the scheduler but preserves the stats and their owner.
    /// </summary>
    [Fact]
    public void Forget_on_suspended_stats_reports_the_attached_character()
    {
        var stats = new CharacterStats { [StatsEnumerated.Strength] = 10 };
        var heard = new List<(StatusEffectChange Change, bool Held, int Modifiers, int Terms)>();
        using var world = Start(new Observer((_, change) =>
            heard.Add((change, Tonic.On(stats) is not null, stats.Modifiers.All.Count, stats.TableModifiers!.All.Count))));
        var id = Spawn(world, stats);
        Assert.True(Tonic.Apply(world, id, double.PositiveInfinity));
        Assert.Equal(15f, stats.Strength);

        world.Characters.Suspend(id.Slot);
        world.Characters.BeginTick();
        Assert.True(StatusEffects.Forget(stats, Tonic.Id));
        world.Characters.Resume(id.Slot);
        world.Characters.EndTick();

        var held = new ActiveStatusEffect(Tonic.Id, -1, 1);
        Assert.Equal([
            (new StatusEffectChange(0, id, Applied, null, held), true, 1, 1),
            (new StatusEffectChange(0, id, Removed, held, null), false, 0, 0),
        ], heard);
        world.RunTicks(1);
        Assert.Equal(10f, stats.Strength);
    }
}
