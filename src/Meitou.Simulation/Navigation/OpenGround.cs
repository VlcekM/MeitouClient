using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Why <see cref="OpenGround.Check"/> refuses a place.
/// </summary>
public enum OpenGroundProblem
{
    /// <summary>
    /// The place is open ground.
    /// </summary>
    None,
    /// <summary>
    /// Off the map, or in its outermost zones.
    /// </summary>
    OffMap,
    /// <summary>
    /// Under water deep enough to swim (<see cref="Speed.DeepWaterDepth"/>).
    /// </summary>
    DeepWater,
    /// <summary>
    /// Walled in by slopes too steep to walk: no walkable way leads <see cref="OpenGround.OpenRadius"/> away.
    /// </summary>
    Enclosed,
}

/// <summary>
/// Meitou: whether a place picked on the map for a custom start's squad (<see cref="Meitou.Data.Gameplay.CustomStart.Position"/>) is ground the
/// squad can walk away from: on the map, not in deep water, and joined over the terrain's walkable slopes (<see cref="CoarseRoute"/>'s rule) to
/// ground at least <see cref="OpenRadius"/> away, so a pit, a ledge or a rock column is refused. The terrain alone: buildings, rocks and foliage are
/// left to the spawn's walkable search (<see cref="Movement.CharacterPlacement.WalkableNear"/>). Engine choice; the original has no picked start
/// place.
/// </summary>
public static class OpenGround
{
    /// <summary>
    /// The band along the map's edge that is refused: one zone, beyond which the world has no towns or roads.
    /// </summary>
    public const float Margin = WorldLayout.ZoneSize;

    /// <summary>
    /// How far a walkable way must lead from the place (engine choice: wider than the spawn's walkable search, 20 discs of
    /// <see cref="Movement.CharacterPlacement.SearchStep"/>).
    /// </summary>
    public const float OpenRadius = 1500;

    /// <summary>
    /// The edge of the flood's cells: the slope rule's sample spacing.
    /// </summary>
    const float Step = CoarseRoute.SlopeStep;

    /// <summary>
    /// The four steps between neighbouring cells.
    /// </summary>
    static readonly (int Dx, int Dz)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>
    /// What, if anything, makes <paramref name="at"/> (world X/Z) no place to start on <paramref name="terrain"/> (height at X/Z), which must cover
    /// <see cref="Window"/>.
    /// </summary>
    public static OpenGroundProblem Check(Func<float, float, float> terrain, Vector2 at)
    {
        if (!OnMap(at)) return OpenGroundProblem.OffMap;
        if (WorldWater.Height - terrain(at.X, at.Y) >= Speed.DeepWaterDepth) return OpenGroundProblem.DeepWater;

        return ReachesOpen(terrain, at) ? OpenGroundProblem.None : OpenGroundProblem.Enclosed;
    }

    /// <summary>
    /// Whether <paramref name="at"/> is finite and inside the map less its <see cref="Margin"/>.
    /// </summary>
    public static bool OnMap(Vector2 at)
    {
        const float limit = WorldLayout.HalfWorldSize - Margin;
        return float.IsFinite(at.X) && float.IsFinite(at.Y) && MathF.Abs(at.X) <= limit && MathF.Abs(at.Y) <= limit;
    }

    /// <summary>
    /// The square of heightmap samples <see cref="Check"/> reads round <paramref name="at"/>: its first column and row and its side.
    /// </summary>
    public static (int Column, int Row, int Side) Window(Vector2 at)
    {
        var (column, row) = WorldLayout.ToSample(at.X, at.Y);
        int half = (int)MathF.Ceiling((OpenRadius + 2 * Step) / WorldLayout.SampleSpacing) + 1;
        return ((int)Math.Floor(column) - half, (int)Math.Floor(row) - half, 2 * half + 1);
    }

    /// <summary>
    /// Floods cells of <see cref="Step"/> from <paramref name="at"/> over steps no steeper than the walkable slope; true once a reached cell lies
    /// <see cref="OpenRadius"/> away.
    /// </summary>
    static bool ReachesOpen(Func<float, float, float> terrain, Vector2 at)
    {
        int half = (int)MathF.Ceiling(OpenRadius / Step);
        int side = 2 * half + 1;
        var seen = new bool[side * side];
        var queue = new Queue<(int X, int Z)>();
        seen[half * side + half] = true;
        queue.Enqueue((half, half));

        while (queue.TryDequeue(out var cell))
        {
            var here = CellCentre(at, cell.X - half, cell.Z - half);
            if (Vector2.DistanceSquared(here, at) >= OpenRadius * OpenRadius) return true;

            foreach (var (dx, dz) in Steps)
            {
                int x = cell.X + dx;
                int z = cell.Z + dz;
                if (x < 0 || z < 0 || x >= side || z >= side || seen[z * side + x]) continue;
                if (CoarseRoute.TooSteep(terrain, here, CellCentre(at, x - half, z - half), CoarseRoute.SteepestRise)) continue;

                seen[z * side + x] = true;
                queue.Enqueue((x, z));
            }
        }

        return false;
    }

    /// <summary>
    /// The centre of the cell <paramref name="dx"/>, <paramref name="dz"/> steps from <paramref name="at"/>'s.
    /// </summary>
    static Vector2 CellCentre(Vector2 at, int dx, int dz) => at + new Vector2(dx, dz) * Step;
}
