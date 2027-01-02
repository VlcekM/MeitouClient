using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation;

/// <summary>
/// A path from a query: world positions from the start to the goal, both included; empty when none was found.
/// </summary>
public sealed record PathResult(IReadOnlyList<Vector3> Points)
{
    /// <summary>
    /// No path.
    /// </summary>
    public static readonly PathResult NotFound = new([]);
    /// <summary>
    /// No path: the goal lies on loaded ground the walker's own cannot reach (shut in or out, a locked door on the only way). The original moves
    /// no walker towards such a goal (docs/game/pathfinding.md "Unreachable goals").
    /// </summary>
    public static readonly PathResult ShutOff = new([]) { Unreachable = true };
    /// <summary>
    /// Whether this no-path answer is <see cref="ShutOff"/>: the goal is on loaded ground and cannot be reached, so nothing walks at it.
    /// </summary>
    public bool Unreachable { get; init; }
    /// <summary>
    /// No path, and the walker goes on along the one it has.
    /// </summary>
    internal static readonly PathResult GoOn = new([]);
    /// <summary>
    /// Whether the search was cut short by its limit and may go on where it stopped: asked again, it uses what it learned so far.
    /// </summary>
    internal bool GoesOn { get; init; }
    /// <summary>
    /// Whether a path was found.
    /// </summary>
    public bool Found => Points.Count > 0;
    /// <summary>
    /// How many of the points, from the start, follow the real walkable surface; the rest are a provisional long-range route over the terrain through
    /// zones whose navmesh is not loaded, to be asked for again on the way (all of them for an ordinary path).
    /// </summary>
    public int Exact { get; init; } = int.MaxValue;
    /// <summary>
    /// Whether part of the path is provisional (see <see cref="Exact"/>).
    /// </summary>
    public bool IsProvisional => Exact < Points.Count;

    /// <summary>
    /// Whether the navmesh part only leads to the reachable point nearest a goal not proven unreachable yet: no way on toward the goal is known.
    /// </summary>
    internal bool IsDeadEnd { get; init; }

    /// <summary>
    /// Full road waypoints for the active road trip (ending at the final goal, each carrying its road's <c>width</c> or 0 for off-road points) when
    /// this path follows the road network; null for non-road paths.
    /// </summary>
    internal RoadWaypoint[]? RoadWaypoints { get; init; }

    /// <summary>
    /// Index in <see cref="RoadWaypoints"/> that <see cref="RoadStopCursors"/> starts from (0 for a fresh road route, the continuation index when
    /// continuing an existing route without slicing <see cref="RoadWaypoints"/>).
    /// </summary>
    internal int RoadStartIndex { get; init; }

    /// <summary>
    /// For each resolved prefix entry of <see cref="RoadWaypoints"/> starting at <see cref="RoadStartIndex"/>, the index in <c>Points.Skip(1)</c>
    /// (movement's <c>Path</c>) where that waypoint's exact navmesh leg ends.
    /// </summary>
    internal int[]? RoadStopCursors { get; init; }

    /// <summary>
    /// The navmesh snapshot and door version on which exit-to-goal reachability was already proved for this road trip, so continuations on an
    /// unchanged world do not repeat the exit reachability search.
    /// </summary>
    internal RoadExitProof RoadExitChecked { get; init; }
}

/// <summary>
/// One waypoint of an active road route: its world position and the ROAD <c>width</c> used as its X/Z arrival radius (<b>Verified</b>,
/// <c>FUN_14045b850</c> checks X/Z distance below road <c>+0x30</c>, loaded from ROAD <c>width</c> in <c>FUN_14045e760</c>; 0 for off-road detour
/// points and the final goal).
/// </summary>
internal readonly record struct RoadWaypoint(Vector3 Position, float Width);

/// <summary>
/// Cached proof that the road exit reaches the final goal on a specific navmesh snapshot (<see cref="WorldStamp"/>) and door table version
/// (<see cref="DoorsVersion"/>); transient, never saved or hashed.
/// </summary>
internal readonly record struct RoadExitProof(long WorldStamp, int DoorsVersion);

/// <summary>
/// Where characters can stand and walk (docs/simulation.md, "Movement and paths"). The open-ground stand-in comes first;
/// the navmesh replaces it. <see cref="GroundHeight"/> and <see cref="IsWalkable"/> are cheap and safe from any thread;
/// <see cref="FindPath"/> may be slow and is only called from the path service's threads, never inside a tick's phases.
/// </summary>
public interface IWalkability
{
    /// <summary>
    /// Height a character stands at, at world X/Z.
    /// </summary>
    float GroundHeight(float x, float z);
    /// <summary>
    /// Whether a character may stand at world X/Z.
    /// </summary>
    bool IsWalkable(float x, float z);
    /// <summary>
    /// A path from <paramref name="from"/> to <paramref name="to"/> (<see cref="PathResult.NotFound"/>: none).
    /// </summary>
    PathResult FindPath(Vector3 from, Vector3 to);
    /// <summary>
    /// Height a character now at height <paramref name="nearY"/> stands at: where floors are stacked (a walkway over a street, an upper storey), the
    /// one under it, not the highest.
    /// </summary>
    float GroundHeight(float x, float z, float nearY) => GroundHeight(x, z);
    /// <summary>
    /// Whether a character now at height <paramref name="nearY"/> may stand at world X/Z (a surface only far above it, such as a wall top, does not
    /// count).
    /// </summary>
    bool IsWalkable(float x, float z, float nearY) => IsWalkable(x, z);
    /// <summary>
    /// As <see cref="IsWalkable(float, float, float)"/>, on a surface at X/Z itself: not one only grazed at the edge of a hole beside it (furniture
    /// cuts holes in a floor), which <see cref="IsWalkable(float, float, float)"/> lets a walker stand on.
    /// </summary>
    bool IsOnSurface(float x, float z, float nearY) => IsWalkable(x, z, nearY);

    /// <summary>
    /// Where a walker at <paramref name="at"/> stands on the surface: <paramref name="at"/> itself, or for one standing off the surface beside a
    /// polygon (<see cref="IsWalkable(float, float, float)"/> but not <see cref="IsOnSurface"/>) the nearest point of that polygon,
    /// <paramref name="inset"/> inside its edge, at the walker's height. Default: <paramref name="at"/>.
    /// </summary>
    Vector3 SurfacePoint(Vector3 at, float inset) => at;

    /// <summary>
    /// <see cref="IsWalkable(float, float, float)"/> and, in <paramref name="y"/>, <see cref="GroundHeight(float, float, float)"/> (also when not
    /// walkable), answered together: a step asks both of the same spot.
    /// </summary>
    bool TryStand(float x, float z, float nearY, out float y)
    {
        y = GroundHeight(x, z, nearY);
        return IsWalkable(x, z, nearY);
    }

    /// <summary>
    /// Whether the answers at world X/Z are a stand-in until the walkable surface there loads (the navmesh's open ground in a zone whose mesh is not
    /// live yet): a spot found there is to be found again once it is. Default: false.
    /// </summary>
    bool AwaitsMesh(float x, float z) => false;

    /// <summary>
    /// The faces of the walkable surface within <paramref name="reach"/> units of <paramref name="centre"/> (a cube round it), for a 3D snap onto the
    /// surface (<see cref="Construction.RefitSnap"/>); null when the surface there is not known (an open-ground stand-in, a zone not loaded), so the
    /// caller falls back to the 2D walkability.
    /// </summary>
    IReadOnlyList<SurfaceFace>? SurfaceFaces(Vector3 centre, float reach) => null;

    /// <summary>
    /// The part of a free move (root motion, combat footwork) a body of <paramref name="radius"/> at <paramref name="from"/> can make along
    /// <paramref name="step"/> (X, Z): the original's nav agent sweeps its circle against the walls of the walkable surface and slides along the one
    /// it meets (docs/game/pathfinding.md "Walls"). Default: the whole step (the caller still tests where it ends).
    /// </summary>
    Vector2 Slide(Vector3 from, Vector2 step, float radius) => step;

    /// <summary>
    /// Whether the walkable surface runs unbroken along the straight line from <paramref name="from"/> to <paramref name="to"/> (the navmesh line of
    /// sight a fight's chase test asks, docs/game/combat.md "Combat stance"). Default: clear.
    /// </summary>
    bool LineOfSight(Vector3 from, Vector3 to) => true;

    /// <summary>
    /// <see cref="LineOfSight(Vector3, Vector3)"/> to a body that may lie off the surface (a sleeper over the hole its bed cuts): such a goal is
    /// taken at the surface's point nearest it, when that lies within <paramref name="beside"/> units of it. A path to it may end elsewhere.
    /// </summary>
    bool LineOfSight(Vector3 from, Vector3 to, float beside) => LineOfSight(from, to);

    /// <summary>
    /// The building whose interior navmesh holds the walkable face nearest <paramref name="at"/> within <paramref name="reach"/>, water and closed
    /// doors left out (the original's closest-point query with its door and water filter, docs/game/factions-squads-towns.md "Patrol draws"); null
    /// for an outdoor face, none in reach, or no navmesh. Default: null.
    /// </summary>
    string? InteriorNear(Vector3 at, float reach) => null;

    /// <summary>
    /// The terrain's own height at world X/Z, also under the water (where <see cref="GroundHeight(float, float)"/> is the flat water surface): the
    /// depth of the water is the water level minus this.
    /// </summary>
    float TerrainHeight(float x, float z) => GroundHeight(x, z);

    /// <summary>
    /// The ground the original stands an outdoor building on at world X/Z, which a save's instance Y counts from (docs/formats/zones.md "Placement
    /// height"): a coarser grid than <see cref="TerrainHeight"/>, and never under the water floor. Default: the terrain, at least that floor.
    /// </summary>
    float BuildingGround(float x, float z) => MathF.Max(TerrainHeight(x, z), TerrainHeightmap.BuildingGroundFloor);

    /// <summary>
    /// What a character at height <paramref name="y"/> on the water stands on, as the original's water state reads it (docs/game/pathfinding.md
    /// "Water states"): a walkable floor or deck just under it (a building whose ground floor lies under the water level, #345), else the terrain
    /// under the water. Default: the terrain.
    /// </summary>
    float WaterBed(float x, float z, float y) => TerrainHeight(x, z);

    /// <summary>
    /// The floor point at or next to a spot on a floor at height <paramref name="y"/>: the spot itself where the floor under it is within
    /// <paramref name="slack"/>, else the first such point on rings of 2..<see cref="FloorSearch"/> units round it (8 directions each); null when
    /// there is none. Furniture cuts holes in a building's floor mesh and the ground below shows through them (Observed: the Hub's Storm House, its
    /// counter, tables and stools), so a node or chair there would otherwise be stood on the ground under the floor.
    /// </summary>
    Vector3? FloorNear(float x, float z, float y, float slack) => ScanFloor(this, x, z, y, slack);

    /// <summary>
    /// The height a character made at (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) is seated at
    /// (docs/game/pathfinding.md "Made on the mesh"): the walkable surface of its column nearest <paramref name="y"/> in height, however far up or
    /// down, but from a hill hidden inside a building its floor (<see cref="WalkableSpots.HiddenHillFloor"/>); null where it stands on one already,
    /// is over all of them or the column has none (it keeps its height).
    /// </summary>
    float? SeatHeight(float x, float z, float y) => null;

    /// <summary>
    /// Told by the world as each tick starts: the tick's number and its length in game seconds, for what the surface times in game time (the
    /// navmesh's unreachable goals). Default: nothing.
    /// </summary>
    void TickStarts(long tick, float tickSeconds) { }

    /// <summary>
    /// The search of <see cref="FloorNear"/>, for an implementation that keeps its answers; uncached out to <paramref name="reach"/> for a wider one.
    /// </summary>
    static Vector3? ScanFloor(IWalkability walk, float x, float z, float y, float slack, float reach = FloorSearch) =>
        FloorRings.First(walk, new Vector3(x, y, z), slack, reach);

    /// <summary>
    /// How far (units) <see cref="FloorNear"/> looks round a spot (engine choice: more than a table's half width).
    /// </summary>
    public const float FloorSearch = 12;
}

/// <summary>
/// The ring search behind <see cref="IWalkability.ScanFloor"/>.
/// </summary>
static class FloorRings
{
    /// <summary>
    /// The first point on the rings round <paramref name="at"/>, out to <paramref name="reach"/>, with a floor within <paramref name="slack"/> of its
    /// height that passes <paramref name="keep"/>; null when there is none.
    /// </summary>
    public static Vector3? First(IWalkability walk, Vector3 at, float slack, float reach, Func<Vector3, bool>? keep = null)
    {
        for (float r = 0; r <= reach; r += 2)
        {
            for (int k = 0; k < (r == 0 ? 1 : 8); k++)
            {
                float px = at.X + r * StrictMathF.Cos(k * MathF.PI / 4), pz = at.Z + r * StrictMathF.Sin(k * MathF.PI / 4);
                if (!walk.TryStand(px, pz, at.Y, out float g) || !(MathF.Abs(g - at.Y) <= slack)) continue;

                var floor = new Vector3(px, g, pz);
                if (keep is null || keep(floor)) return floor;
            }
        }

        return null;
    }
}

/// <summary>
/// The stand-in until the navmesh exists: the terrain everywhere above the water, no buildings or other obstacles, paths straight.
/// A path is refused when the straight line dips under the water (sampled every <see cref="SampleStep"/> units).
/// </summary>
public sealed class OpenGroundWalkability(Func<float, float, float> ground) : IWalkability
{
    /// <summary>
    /// Spacing of the water test along a straight path (engine choice).
    /// </summary>
    public const float SampleStep = 50f;

    /// <summary>
    /// The terrain height.
    /// </summary>
    public float GroundHeight(float x, float z) => ground(x, z);

    /// <summary>
    /// Whether the terrain is above the water.
    /// </summary>
    public bool IsWalkable(float x, float z) => ground(x, z) > WorldWater.Height;

    /// <summary>
    /// A straight path, refused when either end or a sample on the way is under the water.
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to)
    {
        if (!IsWalkable(from.X, from.Z) || !IsWalkable(to.X, to.Z)) return PathResult.NotFound;

        float length = Vector2.Distance(new(from.X, from.Z), new(to.X, to.Z));
        int steps = (int)MathF.Ceiling(length / SampleStep);

        for (int i = 1; i < steps; i++)
        {
            var p = Vector3.Lerp(from, to, i / (float)steps);
            if (!IsWalkable(p.X, p.Z)) return PathResult.NotFound;
        }

        var start = new Vector3(from.X, GroundHeight(from.X, from.Z), from.Z);
        var goal = new Vector3(to.X, GroundHeight(to.X, to.Z), to.Z);
        return new([start, goal]);
    }
}

/// <summary>
/// A walkability that answers paths for a given footprint radius (RACE <c>pathfind footprint radius</c>: the clearance across portals is twice it).
/// </summary>
public interface IAgentWalkability : IWalkability
{
    /// <summary>
    /// A path for an agent of <paramref name="footprintRadius"/> units; 0 or less means the default human, and the water cost factors
    /// <paramref name="water"/> (unset: the default). A long trip takes the roads by the original's rule for FACTION <c>road preference</c>
    /// <paramref name="roadPreference"/> (0: never).
    /// </summary>
    PathResult FindPath(Vector3 from, Vector3 to, float footprintRadius, WaterCost water, float roadPreference = 0);
}

/// <summary>
/// What a unit of path through water costs a character, by depth: the wet water states 1 shallow, 2 waist-deep, 3 deep
/// (<see cref="Bodies.Speed.WaterState"/>). The original charges every depth the same, the character's water factor; a character's paths here
/// are charged no less than the time the water takes it (<see cref="Of(CharacterCold)"/>, docs/game/pathfinding.md "Water costs"). Default: unset.
/// </summary>
public readonly record struct WaterCost(float Shallow, float Waist, float Deep)
{
    /// <summary>
    /// Whether the costs are set.
    /// </summary>
    public bool IsSet => Shallow > 0;
    /// <summary>
    /// The lowest of the three costs.
    /// </summary>
    public float Min => MathF.Min(Shallow, MathF.Min(Waist, Deep));
    /// <summary>
    /// The cost of water state <paramref name="state"/> (3 deep, 2 waist-deep, else shallow).
    /// </summary>
    public float this[int state] => state switch { 3 => Deep, 2 => Waist, _ => Shallow };
    /// <summary>
    /// The same cost at every depth.
    /// </summary>
    public static WaterCost Uniform(float factor) => new(factor, factor, factor);

    /// <summary>
    /// The original's costs for the character's water factor <paramref name="avoidance"/> (<see cref="CharacterCold.WaterFactor"/>; 0 or less:
    /// unset): that factor at every depth, with no speed term (<b>Verified</b>, <c>WaterCostModifier</c> <c>FUN_1403b57e0</c> multiplies a water
    /// face's cost, material 3, by the one factor its path request <c>FUN_1403aad30</c> sets).
    /// </summary>
    public static WaterCost Of(float avoidance) => avoidance <= 0 ? default : Uniform(avoidance);

    /// <summary>
    /// The costs of <paramref name="cold"/>'s paths (engine choice, docs/game/pathfinding.md "Water costs"): at each depth its water factor
    /// (<see cref="Of(float)"/>; unset without one), or the time a unit of that water takes it (<see cref="CharacterCold.WaterTime"/>) where that
    /// is more, so a path never swims where walking round is faster. On the factor alone a race that water costs less than land (a player's
    /// Fogman, 0.5) swims beside a bridge that the original has it walk (#2104).
    /// </summary>
    public static WaterCost Of(CharacterCold cold)
    {
        var flat = Of(cold.WaterFactor);
        if (!flat.IsSet) return flat;

        var time = cold.WaterTime;
        return new(MathF.Max(flat.Shallow, time.Shallow), MathF.Max(flat.Waist, time.Waist), MathF.Max(flat.Deep, time.Deep));
    }
}

/// <summary>
/// Finding a walkable spot near a point (a stand-in's characters coming back into the world, docs/simulation.md "Off-screen tier").
/// </summary>
public static class WalkableSpots
{
    /// <summary>
    /// The ring radii of the search.
    /// </summary>
    static readonly float[] Radii = [4, 8, 16, 32, 64, 128];
    /// <summary>
    /// The eight directions of each ring.
    /// </summary>
    static readonly Vector2[] Directions =
        [.. Enumerable.Range(0, 8).Select(k => new Vector2(StrictMathF.Cos(k * MathF.PI / 4), StrictMathF.Sin(k * MathF.PI / 4)))];

    /// <summary>
    /// How far round a moved character's spot a walkable point is looked for (<see cref="Moved"/>; engine choice).
    /// </summary>
    const float MovedReach = 32;

    /// <summary>
    /// The walkable surface at ground level at a spot: the one a character standing on the terrain there would stand on, or null where the only
    /// surfaces are far above the terrain (a ruin's raised floors, a rock's top, a wall's top). The original sets a wild spot on the terrain and snaps
    /// it to the navmesh from there (<c>FUN_1408f50d0</c>, <b>Verified</b>), so it starts on the surface nearest the terrain, not the highest (#731: a
    /// beak thing made on a ruin's top floor). In a building sunk into a hill, whose terrain is hidden inside the room, its floor
    /// (<see cref="HiddenHillFloor"/>).
    /// </summary>
    public static float? GroundLevel(IWalkability walk, Vector2 p)
    {
        float terrain = walk.TerrainHeight(p.X, p.Y);
        return walk.TryStand(p.X, p.Y, terrain, out float y) ? y : HiddenHillFloor(walk, new Vector3(p.X, terrain, p.Y));
    }

    /// <summary>
    /// The floor for one at <paramref name="at"/> when that is on the terrain where nobody can stand on it, a hill hidden inside a building (placed
    /// there before the building's mesh was loaded, #4187): the building's lowest floor there (engine choice: nobody gets up there in the original,
    /// so it has no rule for it; the surface nearest in height can be the roof). Null anywhere else.
    /// </summary>
    internal static float? HiddenHillFloor(IWalkability walk, Vector3 at) =>
        MovementSystem.OnTerrain(walk, at) && !walk.TryStand(at.X, at.Z, at.Y, out float floor) && floor < at.Y
            && walk.InteriorNear(at with { Y = floor }, MovementSystem.FloorSlack) is not null ? floor : null;

    /// <summary>
    /// Where a kept member of a stand-in that travelled <paramref name="delta"/> is made (docs/simulation.md, "Hand-off"): its kept spot moved along,
    /// on the ground there (<see cref="GroundLevel"/>: not the top floor of a ruin or the top of a wall the stand-in walked under off screen, #731,
    /// #1570), else on the ground of the nearest walkable point within <see cref="MovedReach"/>, else at the stand-in's <paramref name="standIn"/>.
    /// </summary>
    public static Vector3 Moved(IWalkability walk, Vector3 kept, Vector2 delta, Vector2 standIn)
    {
        var p = new Vector2(kept.X + delta.X, kept.Z + delta.Y);
        if (GroundLevel(walk, p) is { } y) return new Vector3(p.X, y, p.Y);
        if (Nearest(walk, p, out var near, MovedReach) && GroundLevel(walk, near) is { } nearY) return new Vector3(near.X, nearY, near.Y);

        float standY = GroundLevel(walk, standIn) ?? walk.GroundHeight(standIn.X, standIn.Y);
        return new Vector3(standIn.X, standY, standIn.Y);
    }

    /// <summary>
    /// <paramref name="at"/> when it is walkable, else the first walkable point on rings of 4 to <paramref name="maxRadius"/> units round it (eight
    /// directions each, nearest ring first, a fixed order); false (and <paramref name="spot"/> = <paramref name="at"/>) when there is none.
    /// </summary>
    public static bool Nearest(IWalkability walk, Vector2 at, out Vector2 spot, float maxRadius = 128)
    {
        spot = at;
        if (walk.IsWalkable(at.X, at.Y)) return true;

        foreach (float r in Radii)
        {
            if (r > maxRadius) break;

            foreach (var dir in Directions)
            {
                var p = at + dir * r;
                if (!walk.IsWalkable(p.X, p.Y)) continue;

                spot = p;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The closest walkable point to <paramref name="at"/> inside the square of half size <paramref name="reach"/> round it (the original's closest
    /// navmesh point query of a town's centre, <b>Verified</b>, <c>FUN_1403a3ac0</c>): <paramref name="at"/> itself when it is walkable, else the first
    /// walkable point on rings of growing radius (a fixed order, a ring's points spaced about <see cref="ClosestStep"/> apart); false (and
    /// <paramref name="spot"/> = <paramref name="at"/>) when there is none. Engine choice: the walkability model is 2D, the original's query is 3D.
    /// </summary>
    public static bool Closest(IWalkability walk, Vector2 at, float reach, out Vector2 spot)
    {
        spot = at;
        if (walk.IsWalkable(at.X, at.Y)) return true;

        for (float r = ClosestStep; r <= reach * MathF.Sqrt(2); r += ClosestStep)
        {
            int count = Math.Max(8, (int)MathF.Ceiling(MathF.Tau * r / ClosestStep));
            for (int k = 0; k < count; k++)
            {
                var p = at + new Vector2(StrictMathF.Cos(k * MathF.Tau / count), StrictMathF.Sin(k * MathF.Tau / count)) * r;
                if (MathF.Abs(p.X - at.X) > reach || MathF.Abs(p.Y - at.Y) > reach || !walk.IsWalkable(p.X, p.Y)) continue;

                spot = p;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The ring spacing of <see cref="Closest"/>.
    /// </summary>
    const float ClosestStep = 8;
}