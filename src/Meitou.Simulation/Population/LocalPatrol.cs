using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// A server's preference for short trips by wild sector patrols. Only the choice of the next PATROL waypoint sees it.
/// </summary>
internal readonly record struct LocalPatrol((int X, int Z) Origin, (int X, int Z) Here)
{
    /// <summary>
    /// Number of sectors a patrol can move out from its origin before the return preference applies.
    /// </summary>
    const int Radius = 2;

    /// <summary>
    /// Only servers with local patrols keep a spawn point. Caravans with a trader template keep their normal range in every package.
    /// </summary>
    internal static bool Enabled(World world, SquadTemplate template) => world.Settings.Server?.LocalPatrols == true && !template.IsTrader;

    /// <summary>
    /// The original spawn is on the squad until saved, then on its platoon. Leave missions and mod-controlled squads alone.
    /// </summary>
    internal static LocalPatrol? For(World world, Squad squad, (int X, int Z) here)
    {
        if (world.Settings.Server?.LocalPatrols != true || squad.Town >= 0 || squad.SlaveCreated) return null;
        if (squad.Ai?.CurrentClass is not (null or PackageClass.Plain or PackageClass.Patrol or PackageClass.PatrolRunning)) return null;

        var platoon = squad.PlatoonId >= 0 ? world.Platoons.Find(squad.PlatoonId) : null;
        if (platoon is { Campaign: not null } or { ModSpawned: true } or { Held: true }) return null;

        if ((squad.PatrolOrigin ?? platoon?.Saved?.PatrolOrigin) is not { } point) return null;
        var origin = WeatherAreas.CellOf(point.X, point.Y);
        return WeatherAreas.InMap(origin.X, origin.Z) ? new LocalPatrol(origin, here) : null;
    }

    /// <summary>
    /// The patrol walks straight and diagonal neighbours, each one step.
    /// </summary>
    internal static int Distance((int X, int Z) a, (int X, int Z) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Z - b.Z));

    /// <summary>
    /// Preserve the normal crowd weights inside the radius and on level steps. Across each outer edge, favour returning by the square of
    /// one plus the excess distance, and reduce the weight of the reverse step by the same factor. No neighbour becomes forbidden.
    /// </summary>
    internal float Weight((int X, int Z) cell)
    {
        int from = Distance(Here, Origin);
        int to = Distance(cell, Origin);
        int excess = Math.Max(from, to) - Radius;
        if (excess <= 0 || from == to) return 1;

        float factor = (1 + excess) * (1 + excess);
        return to < from ? factor : 1 / factor;
    }
}
