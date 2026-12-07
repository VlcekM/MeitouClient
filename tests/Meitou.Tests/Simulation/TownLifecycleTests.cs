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
}
