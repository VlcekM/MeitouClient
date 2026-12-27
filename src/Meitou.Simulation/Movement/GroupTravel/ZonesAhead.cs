using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The zones the way of each group's front leads through as far as its ghosts may go: the host loads their map besides those it loads by its own
/// rules (<see cref="NavmeshWalkability.GroupZones"/>).
/// </summary>
static class ZonesAhead
{
    /// <summary>
    /// Ticks between two looks.
    /// </summary>
    internal const int LookTicks = 10;

    /// <summary>
    /// The least way ahead (units) whose zones are asked for: the farthest the ghosts can be set to go, so a zone is ready before they need it.
    /// </summary>
    const float Least = GroupTravelRules.MaxCheckMetres * 10;

    /// <summary>
    /// The way beyond the ghosts' reach whose zones are asked for: a detailed stretch ends short of ground that is not loaded.
    /// </summary>
    const float Past = 2 * NavmeshWalkability.HandoverStep;

    /// <summary>
    /// The distance between two places whose zone is looked up.
    /// </summary>
    const float SampleStep = 100;

    /// <summary>
    /// The longest stretch of a road planned in detail at once, and what it has beyond the ghosts' reach, to walk before the next is asked for.
    /// </summary>
    const float MostRoad = 5000, RoadPast = 1000;

    /// <summary>
    /// The detailed stretch of a road trip that a check <paramref name="reach"/> units ahead needs.
    /// </summary>
    public static float RoadFor(float reach) => Math.Clamp(reach + RoadPast, NavmeshWalkability.RoadHandover, MostRoad);

    /// <summary>
    /// The zones for the fronts' ways, and <paramref name="others"/>.
    /// </summary>
    public static ZoneCoordinate[] Of(IEnumerable<(Vector3 At, Vector3[] Path, int Cursor, float Reach)> fronts, IEnumerable<ZoneCoordinate> others)
    {
        var zones = new HashSet<ZoneCoordinate>(others);
        foreach (var (at, path, cursor, reach) in fronts) Along(at, path, cursor, MathF.Max(Least, reach) + Past, zones);

        return [.. zones];
    }

    /// <summary>
    /// Adds the zones within <paramref name="length"/> units along the path from <paramref name="at"/> on, with those its detailed part needs beside
    /// it: that part ends where a zone nearby is not loaded.
    /// </summary>
    static void Along(Vector3 at, Vector3[] path, int cursor, float length, HashSet<ZoneCoordinate> into)
    {
        for (int i = cursor; i < path.Length && length > 0; i++)
        {
            float leg = Vector2.Distance(new(at.X, at.Z), new(path[i].X, path[i].Z)), walked = MathF.Min(leg, length);
            for (float d = 0; ; d = MathF.Min(d + SampleStep, walked))
            {
                AddRound(Vector3.Lerp(at, path[i], d / MathF.Max(leg, 1e-3f)), NavmeshWalkability.HandoverMargin, into);
                if (d >= walked) break;
            }

            length -= leg;
            at = path[i];
        }
    }

    /// <summary>
    /// Adds the zones of the world within <paramref name="reach"/> of a place.
    /// </summary>
    internal static void AddRound(Vector3 at, float reach, ICollection<ZoneCoordinate> into)
    {
        for (int dz = -1; dz <= 1; dz += 2)
            for (int dx = -1; dx <= 1; dx += 2)
                if (WorldLayout.ZoneOf(at.X + dx * reach, at.Z + dz * reach) is { IsInsideGrid: true } zone && !into.Contains(zone)) into.Add(zone);
    }
}
