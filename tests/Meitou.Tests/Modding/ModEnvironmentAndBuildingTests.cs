using System.Numerics;
using System.Reflection;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation.Construction;

namespace Meitou.Tests.Modding;

/// <summary>
/// Unit tests for read-only environment queries on <see cref="ModFrame"/> and <see cref="ModBuildingEvents"/> lifecycle transitions.
/// </summary>
public class ModEnvironmentAndBuildingTests
{
    static BuildingSnapshot Building(string id, bool complete, bool destroyed = false) =>
        new(id, "10-b", new Vector3(10, 0, 20), Quaternion.Identity, 0, null, 0, complete ? 10 : 0, 10, [], complete, false)
        {
            Name = "Small Shack",
            Destroyed = destroyed,
        };

    [Fact]
    public void ModFrame_exposes_environment_queries()
    {
        var weather = typeof(ModFrame).GetProperty(nameof(ModFrame.Weather), BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(weather);
        Assert.Equal(typeof(WeatherState), weather!.PropertyType);
        Assert.False(weather.CanWrite);

        var wetness = typeof(ModFrame).GetProperty(nameof(ModFrame.SurfaceWetness), BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(wetness);
        Assert.Equal(typeof(float), wetness!.PropertyType);

        Assert.NotNull(typeof(ModFrame).GetMethod(nameof(ModFrame.RegionNameAt), [typeof(Vector3)]));
        Assert.NotNull(typeof(ModFrame).GetMethod(nameof(ModFrame.IsInteriorAt), [typeof(Vector3)]));
    }

    [Fact]
    public void BuildingEvents_seeds_silently_and_emits_lifecycle_transitions()
    {
        var seen = new List<BuildingLifecycleEvent>();
        var feed = new ModBuildingEvents();
        feed.Add("mod.test", [batch => seen.AddRange(batch)]);

        // Initial seed does not emit Placed for existing buildings
        feed.Advance([Building("b1", complete: true)]);
        Assert.Empty(seen);

        // Place new incomplete site
        feed.Advance([Building("b1", complete: true), Building("b2", complete: false)]);
        Assert.Equal(BuildingLifecycleEventKind.Placed, Assert.Single(seen).Kind);
        seen.Clear();

        // Complete b2 and destroy b1
        feed.Advance([Building("b1", complete: true, destroyed: true), Building("b2", complete: true)]);
        Assert.Contains(seen, e => e.Id == "b1" && e.Kind == BuildingLifecycleEventKind.Destroyed);
        Assert.Contains(seen, e => e.Id == "b2" && e.Kind == BuildingLifecycleEventKind.Completed);
        seen.Clear();

        // Repair b1 and remove b2
        feed.Advance([Building("b1", complete: true, destroyed: false)]);
        Assert.Contains(seen, e => e.Id == "b1" && e.Kind == BuildingLifecycleEventKind.Repaired);
        Assert.Contains(seen, e => e.Id == "b2" && e.Kind == BuildingLifecycleEventKind.Removed);
    }

    [Fact]
    public void BuildingEvents_faulting_subscriber_is_disabled_without_blocking_others()
    {
        int badCalls = 0, goodCalls = 0;
        var feed = new ModBuildingEvents();
        feed.Add("mod.bad", [_ => { badCalls++; throw new InvalidOperationException("boom"); }]);
        feed.Add("mod.good", [_ => goodCalls++]);

        feed.Advance([]);
        feed.Advance([Building("b1", complete: false)]);
        feed.Advance([Building("b1", complete: true)]);

        Assert.Equal(1, badCalls);
        Assert.Equal(2, goodCalls);
    }
}
