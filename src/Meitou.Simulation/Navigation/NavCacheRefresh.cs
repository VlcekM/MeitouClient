using System.Diagnostics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A dedicated server's gradual replacement of compatible older navmeshes. Readers keep using the old file until the new one is complete.
/// </summary>
internal sealed class NavCacheRefresh(NavMeshService service, NavBuildQueue queue, Lazy<uint> currentStamp)
{
    /// <summary>
    /// Pause between builds. While players wait for missing meshes, check once a second for a lull.
    /// </summary>
    const int PauseMilliseconds = 1000;

    /// <summary>
    /// Interrupts the pause and prevents starting further work during shutdown.
    /// </summary>
    readonly ManualResetEventSlim _stop = new();

    /// <summary>
    /// The one pass over the cache, started on the first server ranking.
    /// </summary>
    Thread? _worker;

    /// <summary>
    /// Starts once, even when called every frame.
    /// </summary>
    public void Start()
    {
        if (_worker is not null) return;

        _worker = new Thread(Run) { Name = "NavMeshRefresh", IsBackground = true };
        _worker.Start();
    }

    /// <summary>
    /// Stops the scan or wakes the worker if it is between zones.
    /// </summary>
    public void Stop() => _stop.Set();

    /// <summary>
    /// Waits for the worker within the service's remaining shutdown time.
    /// </summary>
    public void Join(TimeSpan remaining)
    {
        if (remaining > TimeSpan.Zero) _worker?.Join(remaining);
    }

    /// <summary>
    /// Scans once per boot. A restart picks up where the cache stamps say to resume.
    /// </summary>
    void Run()
    {
        Platform.LinuxAffinity.PinCurrentToBackground();
        try
        {
            var remaining = Candidates();
            if (remaining.Count == 0 || _stop.IsSet) return;

            int total = remaining.Count;
            Console.WriteLine($"navmesh   background rebuild: {total} older zone(s)");
            using var gatherer = service.CreateGatherer();
            int refreshed = 0;
            long last = Stopwatch.GetTimestamp();
            while (remaining.Count > 0 && !_stop.Wait(PauseMilliseconds))
            {
                double elapsed = Stopwatch.GetElapsedTime(last).TotalSeconds;
                if (!service.BackgroundBudget.RefreshDue(elapsed) || service.PlayersWaiting) continue;

                var zone = queue.NextRefresh(remaining, service.Walkability.World);
                if (Refresh(gatherer, zone)) refreshed++;

                last = Stopwatch.GetTimestamp();
            }

            Console.WriteLine($"navmesh   background rebuild: replaced {refreshed} of {total} zone(s), {remaining.Count} unprocessed");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"navmesh   background rebuild stopped: {e.GetBaseException()}");
        }
    }

    /// <summary>
    /// Finds stale files without loading their meshes or consuming the server's live zone budget.
    /// </summary>
    List<ZoneCoordinate> Candidates()
    {
        var zones = new List<ZoneCoordinate>();
        for (int y = 0; y < WorldLayout.ZoneCount && !_stop.IsSet; y++)
        {
            for (int x = 0; x < WorldLayout.ZoneCount; x++)
            {
                var zone = new ZoneCoordinate(x, y);
                if (service.Cache.IsStale(zone, currentStamp.Value, out _)) zones.Add(zone);
            }
        }

        return zones;
    }

    /// <summary>
    /// Rebuilds from the current geometry. Changed buildings and terrain stay on the ordinary demand path. A failure leaves the old file intact.
    /// </summary>
    bool Refresh(ZoneGeometryGatherer gatherer, ZoneCoordinate zone)
    {
        try
        {
            if (!service.Cache.IsStale(zone, currentStamp.Value, out uint hash) || gatherer.BuildingHash(zone) != hash) return false;

            var geometry = gatherer.Gather(zone, buildingHash: hash, serialFoliage: service.BackgroundBudget.Limited);
            var settings = service.Settings with { Threads = 1 };
            var mesh = NavMeshPipeline.BuildZone(gatherer, geometry, settings, out _);

            if (_stop.IsSet || gatherer.BuildingHash(zone) != hash) return false;

            return Install(zone, hash, mesh);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"navmesh   background rebuild of {zone.X}.{zone.Y} failed: {e.GetBaseException()}");
            return false;
        }
    }

    /// <summary>
    /// Serializes the replacement with demand loads and rebuilds. A newer file written during our build wins.
    /// </summary>
    bool Install(ZoneCoordinate zone, uint hash, ZoneNavMesh mesh)
    {
        if (!queue.ClaimSave(zone)) return false;

        try
        {
            if (!service.Cache.IsStale(zone, currentStamp.Value, out uint stored) || stored != hash) return false;

            service.Cache.Save(mesh, hash, currentStamp.Value);
            service.ReloadIfLive(zone);

            return true;
        }
        finally
        {
            queue.Finish(zone);
        }
    }
}
