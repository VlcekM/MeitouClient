using System.Numerics;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Captures values during the callback, while the site and its residents are accessible.
/// </summary>
sealed class TownLifecycleTrace : ITownLifecycleObserver
{
    internal readonly List<(bool Loaded, int Site, string Placement, SiteStatus Status, int Residents, long Tick, int Thread)> Events = [];

    public void TownLoaded(SimWorld world, in TownSiteNotice notice) => Record(world, notice, true);

    public void TownUnloading(SimWorld world, in TownSiteNotice notice) => Record(world, notice, false);

    void Record(SimWorld world, in TownSiteNotice notice, bool loaded)
    {
        var population = world.SystemOf<PopulationSystem>()!;
        Events.Add((loaded, notice.Site, population.Data.Sites[notice.Site].InstanceId, population.StatusOf(notice.Site),
            world.Characters.Count, notice.Tick, Environment.CurrentManagedThreadId));
    }
}

public class TownLifecycleTests
{
    static readonly Vector3 Far = new(-50000, 0, -50000);

    static void Move(SimWorld world, Vector3 point)
    {
        world.Commands.Enqueue(new FocusCommand(point) { Tick = world.Tick });
        world.RunTicks(180);
    }

    [Fact]
    public void Repeated_visits_keep_the_placement_and_notify_before_resident_teardown()
    {
        var trace = new TownLifecycleTrace();
        using var world = SyntheticTown.World(5, 1, settings: new PopulationSettings { CheckEveryTicks = 1 }, extra: [trace]);
        world.TellReady(false);
        world.RunTick();
        Move(world, Far);
        Move(world, SyntheticTown.Centre);
        Move(world, Far);

        Assert.Equal([true, false, true, false], trace.Events.Select(e => e.Loaded));
        Assert.All(trace.Events, e => Assert.Equal((0, "inst", SiteStatus.Loaded), (e.Site, e.Placement, e.Status)));
        Assert.All(trace.Events.Where(e => !e.Loaded), e => Assert.True(e.Residents > 0));
        Assert.Equal(0, world.Characters.Count);
    }

    [Fact]
    public void An_empty_site_commits_and_a_passive_observer_preserves_the_state_hash()
    {
        var db = SyntheticTown.Database(overrideFlag: true, changeTown: t => t.References.Remove("residents"));
        var trace = new TownLifecycleTrace();
        using var observed = SyntheticTown.World(5, 1, db: db, extra: [trace]);
        using var plain = SyntheticTown.World(5, 1, db: db);
        observed.TellReady(false);
        plain.TellReady(false);
        observed.RunTick();
        plain.RunTick();

        var visit = Assert.Single(trace.Events);
        Assert.Equal((true, 0, SiteStatus.Loaded), (visit.Loaded, visit.Residents, visit.Status));
        Assert.Null(plain.TownSwitchObservers.Lifecycle);
        Assert.Equal(plain.StateHash(), observed.StateHash());
    }

    sealed class PrepareOnReady(TownLifecycleTrace trace) : IWorldReady
    {
        internal int? NoticesInsideReady;

        public void Ready(SimWorld world, bool fromSave)
        {
            world.PreparePopulation(SyntheticTown.Centre);
            NoticesInsideReady = trace.Events.Count;
        }
    }

    [Fact]
    public void A_town_prepared_during_ready_is_reported_after_ready_and_shutdown_is_silent()
    {
        var trace = new TownLifecycleTrace();
        var prepare = new PrepareOnReady(trace);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(SyntheticTown.Data(SyntheticTown.Database()), walk, StandardParts.Population).Systems;
        using (var session = new WorldSession(SyntheticTown.Centre, (-50000, -50000, 50000, 50000), SyntheticTown.Ground,
            systems: [.. systems, trace, prepare], walkability: walk))
        {
            session.World.TellReady(false);
            Assert.Equal(0, prepare.NoticesInsideReady);
            Assert.True(Assert.Single(trace.Events).Loaded);
        }

        Assert.True(Assert.Single(trace.Events).Loaded);
    }

    [Fact]
    public void Late_observers_hear_the_next_departure_and_an_offscreen_override_keeps_placement_identity()
    {
        using var world = SyntheticTown.World(5, 1, db: PopulationTests.OverrideDb(), settings: new PopulationSettings { CheckEveryTicks = 1 });
        var population = world.SystemOf<PopulationSystem>()!;
        population.HoldTown(0, true);
        world.PreparePopulation(SyntheticTown.Centre);
        world.TellReady(false);

        var late = new TownLifecycleTrace();
        world.AddSystem(late);
        Assert.Empty(late.Events);
        Move(world, Far);
        Assert.False(Assert.Single(late.Events).Loaded);
        Assert.True(population.ApplyTownVersion(world, 0, "50-t"));
        Assert.Single(late.Events);
        Move(world, SyntheticTown.Centre);

        Assert.Equal("50-t", population.Data.Sites[0].Replacement?.Id);
        Assert.Equal([false, true], late.Events.Select(e => e.Loaded));
        Assert.All(late.Events, e => Assert.Equal((0, "inst"), (e.Site, e.Placement)));
    }

    sealed class FailedAppearance : IAppearanceSource
    {
        public Meitou.Data.Characters.CharacterAppearance? Create(string recordId, string? factionId, int seed) =>
            throw new InvalidOperationException("synthetic appearance failure");
    }

    [Fact]
    public void A_failed_population_build_does_not_announce_a_placement()
    {
        var data = PopulationTests.WithStates(SyntheticTown.Data(SyntheticTown.Database()), new PopulationTests.FixedStates(), new FailedAppearance());
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var trace = new TownLifecycleTrace();
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population).Systems;
        using var world = new SimWorld(new WorldSettings { Threads = 1 }, walk, [.. systems, trace]);
        world.TellReady(false);

        var error = Assert.Throws<InvalidOperationException>(() => world.PreparePopulation(SyntheticTown.Centre));
        Assert.Equal("synthetic appearance failure", error.Message);
        Assert.Empty(trace.Events);
        Assert.Equal(SiteStatus.Loading, world.SystemOf<PopulationSystem>()!.StatusOf(0));
    }

    [Fact]
    public void A_system_added_after_readiness_before_the_first_tick_hears_future_transitions()
    {
        using var world = SyntheticTown.World(5, 1);
        world.TellReady(false);
        var trace = new TownLifecycleTrace();
        world.AddSystem(trace);
        world.RunTick();

        Assert.True(Assert.Single(trace.Events).Loaded);
    }

    sealed class Fault(bool onLoad) : ITownLifecycleObserver
    {
        internal int Calls;

        public void TownLoaded(SimWorld world, in TownSiteNotice notice) => Visit(true);
        public void TownUnloading(SimWorld world, in TownSiteNotice notice) => Visit(false);

        void Visit(bool loaded)
        {
            Calls++;
            if (loaded == onLoad) throw new InvalidOperationException("probe callback");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_callback_failure_disables_that_registration_and_other_observers_continue(bool onLoad)
    {
        var fault = new Fault(onLoad);
        var trace = new TownLifecycleTrace();
        using var world = SyntheticTown.World(5, 1, settings: new PopulationSettings { CheckEveryTicks = 1 }, extra: [fault, trace]);
        world.TellReady(false);
        world.RunTick();
        Move(world, Far);
        Move(world, SyntheticTown.Centre);

        Assert.Equal(onLoad ? 1 : 2, fault.Calls);
        Assert.Equal([true, false, true], trace.Events.Select(e => e.Loaded));
    }

    [Fact]
    public void A_failed_swap_is_silent_and_disposing_the_old_world_emits_no_stream_out()
    {
        var oldTrace = new TownLifecycleTrace();
        var failedTrace = new TownLifecycleTrace();
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        ITickSystem[] Systems(TownLifecycleTrace trace) =>
            [.. SyntheticTown.Standard(SyntheticTown.Data(SyntheticTown.Database()), walk, StandardParts.Population).Systems, trace];

        using var session = new WorldSession(SyntheticTown.Centre, (-50000, -50000, 50000, 50000), SyntheticTown.Ground,
            systems: Systems(oldTrace), walkability: walk);
        var original = session.World;
        original.TellReady(false);
        original.PreparePopulation(SyntheticTown.Centre);

        Assert.Throws<InvalidOperationException>(() => session.ReplaceWorld(Systems(failedTrace), candidate =>
        {
            candidate.PreparePopulation(SyntheticTown.Centre);
            Assert.Equal(SiteStatus.Loaded, candidate.SystemOf<PopulationSystem>()!.StatusOf(0));
            throw new InvalidOperationException("synthetic setup failure");
        }));
        Assert.Same(original, session.World);
        Assert.Empty(failedTrace.Events);

        var acceptedTrace = new TownLifecycleTrace();
        var accepted = session.ReplaceWorld(Systems(acceptedTrace), w => w.PreparePopulation(SyntheticTown.Centre));
        Assert.Empty(acceptedTrace.Events);
        accepted.TellReady(true);
        accepted.TellReady(true);
        Assert.True(Assert.Single(acceptedTrace.Events).Loaded);
        Assert.True(Assert.Single(oldTrace.Events).Loaded);
    }
}
