using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// A grid's batteries keep their totals while idle. Flowing banks integrate and sum in registry order every tick, reusing the rates until
/// the machines, their owners or their research change.
/// </summary>
sealed class BatteryBank
{
    /// <summary>
    /// Whether a machine write or membership change requires a fresh measurement. Parallel workers can only set this flag, never clear it.
    /// </summary>
    bool _dirty = true;

    /// <summary>
    /// A positive grant below capacity or a negative one above zero still moves the charge on the next tick.
    /// </summary>
    bool _flowing;

    /// <summary>
    /// The calculated rate of each battery in membership order.
    /// </summary>
    float[] _rates = [];

    /// <summary>
    /// Site sources and owner assignments when the rates were calculated.
    /// </summary>
    (long Sites, long Access) _stamp;

    /// <summary>
    /// Per owner, the research table consulted for its batteries. Completed research replaces this table.
    /// </summary>
    readonly Dictionary<int, IReadOnlyDictionary<string, BuildingUpgrade>?> _upgrades = [];

    /// <summary>
    /// Sites that can appear without advancing the source revisions.
    /// </summary>
    readonly List<(Machine, BuildSite?)> _pending = [];

    /// <summary>
    /// The town's stored charge after this tick.
    /// </summary>
    internal float Charge { get; private set; }

    /// <summary>
    /// The town's capacity at the start of this tick's power integration, before the next health update.
    /// </summary>
    internal float Capacity { get; private set; }

    /// <summary>
    /// Makes the next tick check the bank's rates, capacities and charge.
    /// </summary>
    internal void Invalidate() => _dirty = true;

    /// <summary>
    /// Integrates the previous grant between town frames and the new one on the town's frame.
    /// </summary>
    internal void Update(World world, ProductionSystem production, List<Machine> batteries, float dt)
    {
        var stamp = (production.SiteStamp(world), world.Buildings.AccessRevision);
        if (_dirty || _stamp != stamp || ResearchChanged(world) || !production.PendingSitesUnchanged(world, _pending))
        {
            _stamp = stamp;
            Measure(world, production, batteries);
        }
        else if (!_flowing) return;

        float charge = 0;
        _flowing = false;
        for (int i = 0; i < batteries.Count; i++)
        {
            var b = batteries[i];
            float rate = _rates[i];
            if (rate > 0)
            {
                b.Charge = Math.Clamp(b.Charge + b.Granted / rate * dt, 0, b.Store);
                if (b.Granted > 0 && b.Charge < b.Store || b.Granted < 0 && b.Charge > 0) _flowing = true;
            }

            charge += b.Charge;
        }

        Charge = charge;

        // The writes to Store and Charge above are already reflected in these totals.
        _dirty = false;
    }

    /// <summary>
    /// Reindexing factions can change whose upgrades apply even without a new completion.
    /// </summary>
    bool ResearchChanged(World world)
    {
        foreach (var (owner, upgrades) in _upgrades)
            if (world.Players.Of(owner)?.Research.Upgrades != upgrades) return true;

        return false;
    }

    /// <summary>
    /// Reads each battery's upgrades once for its rate and capacity, including those of different owners sharing the grid.
    /// </summary>
    void Measure(World world, ProductionSystem production, List<Machine> batteries)
    {
        if (_rates.Length < batteries.Count) _rates = new float[batteries.Capacity];

        _upgrades.Clear();
        _pending.Clear();
        float capacity = 0;
        for (int i = 0; i < batteries.Count; i++)
        {
            var b = batteries[i];
            int owner = production.TrackedSite(world, b, _pending)?.Owner ?? -1;
            _upgrades[owner] = world.Players.Of(owner)?.Research.Upgrades;

            var upgrade = world.Players.UpgradeOf(b.Data.Id, owner);
            _rates[i] = ProductionSystem.Rated(b, upgrade);
            b.Store = ProductionSystem.Capacity(b, upgrade);
            capacity += b.Store;
        }

        Capacity = capacity;
    }
}
