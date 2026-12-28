using System.Diagnostics;
using Meitou.Data.World;
using Meitou.Simulation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// A server's navmesh zone budget (docs/simulation.md "Navmesh on a server"; <b>Engine</b>): how many zones may stay loaded and, past that,
/// which of the unwanted ones are dropped next. It holds no zone state: <see cref="NavStreamer"/> hands it the loaded zones with the time each
/// was last wanted, and drops what it picks.
/// </summary>
sealed class ServerNavBudget
{
    /// <summary>
    /// A zone is dropped only once it has been unwanted this many seconds (engine choice: five minutes, so a squad that turns back, or a route
    /// asked for again, finds its zones still loaded).
    /// </summary>
    public const double UnwantedSeconds = 300;

    /// <summary>
    /// The fewest zones worth a batch (engine choice): each batch works the kept sets round the dropped zones out again and asks for a gate
    /// labelling, so fewer droppable zones than this wait for more.
    /// </summary>
    public const int MinBatch = 32;

    /// <summary>
    /// The most zones dropped in one batch (engine choice): the publish lock is held for the whole batch, and zone publishes and the path
    /// threads' <c>KeepAt</c> wait behind it.
    /// </summary>
    public const int MaxBatch = 128;

    /// <summary>
    /// The seconds between two looks at the budget (engine choice): zones load one at a time, so the loaded set moves slowly.
    /// </summary>
    public const double CheckSeconds = 5;

    /// <summary>
    /// A budget of <paramref name="zones"/> loaded zones.
    /// </summary>
    public ServerNavBudget(int zones)
    {
        Zones = zones;
    }

    /// <summary>
    /// The most zones that stay loaded: one more starts a batch (the high-water mark). <see cref="ServerScaling.NoNavZoneBudget"/>: no limit.
    /// </summary>
    public int Zones { get; }

    /// <summary>
    /// Whether nothing is ever dropped.
    /// </summary>
    public bool Unlimited => Zones == ServerScaling.NoNavZoneBudget;

    /// <summary>
    /// How far under <see cref="Zones"/> a batch brings the loaded zones: an eighth of the budget, from <see cref="MinBatch"/> to
    /// <see cref="MaxBatch"/> zones (engine choice), so the next batch is that many newly loaded zones away.
    /// </summary>
    public int Band => Math.Clamp(Zones / 8, MinBatch, MaxBatch);

    /// <summary>
    /// The loaded zones a batch drops down to (the low-water mark); the pre-bake asks for no zone past it.
    /// </summary>
    public int LowWater => Math.Max(0, Zones - Band);

    /// <summary>
    /// The budget of <paramref name="server"/>: its <see cref="ServerScaling.NavZoneBudget"/>, else worked out from the memory the process may
    /// use (<see cref="ServerScaling.NavZoneBudgetFor"/>), which is logged.
    /// </summary>
    public static ServerNavBudget For(ServerScaling server)
    {
        if (server.NavZoneBudget is { } set)
        {
            var configured = new ServerNavBudget(set);
            if (!configured.Unlimited)
                Console.WriteLine($"navmesh   zone budget {set} (configured), batches drop to {configured.LowWater}");

            return configured;
        }

        long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var budget = new ServerNavBudget(ServerScaling.NavZoneBudgetFor(available));
        if (budget.Unlimited)
        {
            Console.WriteLine("navmesh   no zone budget: the runtime gives no memory figure");
            return budget;
        }

        Console.WriteLine($"navmesh   zone budget {budget.Zones} (1/{ServerScaling.NavMemoryParts} of {available / 1e9:0.0} GB at " +
            $"{ServerScaling.NavZoneBytes >> 20} MiB a zone), batches drop to {budget.LowWater}");
        return budget;
    }

    /// <summary>
    /// The zones to drop now, the longest unwanted first; none while <paramref name="lastWanted"/> (every loaded zone and the timestamp it was
    /// last wanted at) is within the budget. Past it: the zones unwanted for <see cref="UnwantedSeconds"/> as of <paramref name="now"/>, as
    /// many as bring the loaded zones down to <see cref="LowWater"/>, at most <see cref="MaxBatch"/>; none while fewer than
    /// <see cref="MinBatch"/> of them (or than are needed, when that is less) are that old. A zone wanted now is never among them.
    /// </summary>
    public List<ZoneCoordinate> Stale(IReadOnlyDictionary<ZoneCoordinate, long> lastWanted, long now)
    {
        if (lastWanted.Count <= Zones) return [];

        var aged = lastWanted
            .Where(e => Stopwatch.GetElapsedTime(e.Value, now).TotalSeconds >= UnwantedSeconds)
            .OrderBy(e => e.Value)
            .Select(e => e.Key)
            .ToList();
        int wanted = Math.Min(lastWanted.Count - LowWater, MaxBatch);
        if (aged.Count < Math.Min(wanted, MinBatch)) return [];

        if (aged.Count > wanted) aged.RemoveRange(wanted, aged.Count - wanted);

        return aged;
    }
}
