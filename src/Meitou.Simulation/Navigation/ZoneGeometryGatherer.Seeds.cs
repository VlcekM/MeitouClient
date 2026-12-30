using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The seed points of a gather, what the pruner keeps regions from: seeds.def points, door seeds and markers, a ground grid where the file has none,
/// and linked-wall seeds.
/// </summary>
internal sealed partial class ZoneGeometryGatherer
{
    #region Seeds

    /// <summary>
    /// How far past a door's face its seed markers sit (engine choice).
    /// </summary>
    public const float DoorSeedOffset = 10;

    /// <summary>
    /// A seeds.def point lower than this has no authored height (the file uses −99).
    /// </summary>
    const float NoHeightBelow = -50;

    /// <summary>
    /// How far (units) outside the zone box a linked wall's placement may be and still give seeds (engine choice).
    /// </summary>
    const float WallReach = 400;

    /// <summary>
    /// How far over a linked wall's origin, along its own up axis, its top seeds' rays start (the original's <c>FUN_1403cbfa0</c>: 200).
    /// </summary>
    const float WallRayHeight = 200;

    /// <summary>
    /// How far to a linked wall's own -X side its top seeds lie, the side its walkway and ramps are on (the original: 30).
    /// </summary>
    const float WallTopSide = 30;

    /// <summary>
    /// How far in from each end of a linked wall its end top seeds lie (the original: 4).
    /// </summary>
    const float WallTopInset = 4;

    /// <summary>
    /// How far over the ground the ray of a ground seed starts (the original's <c>FUN_1403d8ac0</c>: 100).
    /// </summary>
    const float GroundRayHeight = 100;

    /// <summary>
    /// The offsets along a linked wall's own X axis from its middle of the ground seeds of a wall that leaves the zone (the original: 10, -30, -90).
    /// </summary>
    static readonly float[] WallGroundOffsets = [10, -30, -90];

    /// <summary>
    /// A ray down from above at (<paramref name="x"/>, <paramref name="z"/>): whether it hits a floor-0/1 building part, and in <paramref name="y"/>
    /// the highest hit.
    /// </summary>
    delegate bool BuildingRay(float x, float z, out float y);

    /// <summary>
    /// The seed points either side of a door: the door shape's centre moved across its width axis past its faces, then dropped to the ground (docs:
    /// the original takes the outer marker as an exterior seed and the inner one as the interior's). Only box doors are handled.
    /// </summary>
    void AddDoorSeeds(ZoneGeometry g, GameRecord door, PreparedShape shape, Matrix4x4 node)
    {
        if (!DoorMarkers(door, shape, node, out var behind, out var ahead)) return;

        foreach (var at in new[] { behind, ahead })
        {
            if (at.X < g.ZoneMin.X || at.X > g.ZoneMax.X || at.Z < g.ZoneMin.Y || at.Z > g.ZoneMax.Y) continue;

            g.DoorMarkers.Add(at);
            g.Stats.DoorSeeds++;
        }
    }

    /// <summary>
    /// A door marker's seed: the marker dropped from the door shape's centre height onto the terrain or a floor-0 building part, the nearest at or
    /// below it, as the original drops its outer marker (FUN_14029cc90, mask 0x204); none where that lands below the water level, as the original
    /// seeds no such door (docs/game/pathfinding.md, "Entrance seeds").
    /// </summary>
    void AddDoorMarkerSeeds(ZoneGeometry g)
    {
        foreach (var at in g.DoorMarkers)
        {
            if (!TerrainOrFloor0Below(g, at, out float y) || y < WorldWater.Height) continue;

            g.Seeds.Add(at with { Y = y });
            g.SurfaceSeeds++;
        }
    }

    /// <summary>
    /// A downward ray from <paramref name="from"/> against the terrain and the floor-0 building parts (the original's mask 0x204): the height of the
    /// nearest of them at or below it.
    /// </summary>
    bool TerrainOrFloor0Below(ZoneGeometry g, Vector3 from, out float y)
    {
        bool floor = HighestBelow(g, g.Floor0Ranges, from, out y);
        float terrain = _map.HeightAt(from.X, from.Z);
        if (terrain > from.Y || floor && y >= terrain) return floor;

        y = terrain;
        return true;
    }

    /// <summary>
    /// The side points of the queued gate doors (<see cref="GateDoorMarkers"/>): the inner marker drops onto floor-0 building parts (group 9), the
    /// outer onto those or the terrain (groups 2 and 9), the nearest surface at or below each.
    /// </summary>
    void AddGateSides(ZoneGeometry g)
    {
        bool Floor0(Vector3 from, out float y) => HighestBelow(g, g.Floor0Ranges, from, out y);
        bool Ground(Vector3 from, out float y) => TerrainOrFloor0Below(g, from, out y);

        foreach (var (building, door, frame, node) in g.GateDoors)
        {
            var (first, second) = GateDoorMarkers.Sides(door, frame, node, Floor0, Ground);
            g.GateSides.Add(new GateSide(building, first, second));
        }

        foreach (var (building, door, frame, node) in g.CodeDoors)
            g.CodePoints.Add(new BuildingCodePoint(building, GateDoorMarkers.Outer(door, frame, node, Floor0, Ground)));
    }

    /// <summary>
    /// The highest triangle of <paramref name="ranges"/> at or below <paramref name="from"/>, any area.
    /// </summary>
    static bool HighestBelow(ZoneGeometry g, List<(int First, int Last)> ranges, Vector3 from, out float y)
    {
        y = float.MinValue;
        bool hit = false;
        foreach (var (first, last) in ranges)
        {
            bool found = RayDown(g, from.X, from.Z, highest: true, float.MinValue, first, last, out float h, anyArea: true, maxY: from.Y);
            if (!found || h <= y) continue;

            y = h;
            hit = true;
        }

        return hit;
    }

    /// <summary>
    /// The two marker points either side of a box door, in the order the callers try them (the side of the negative axis direction first, which
    /// decides ties): the shape's centre moved perpendicular to its width (<c>door navmesh axis</c>) past its faces. False for a shape that is not a
    /// box or is degenerate.
    /// </summary>
    static bool DoorMarkers(GameRecord door, PreparedShape shape, Matrix4x4 node, out Vector3 behind, out Vector3 ahead)
    {
        behind = ahead = default;
        if (shape.Kind != Data.Physics.CollisionShapeKind.Box || shape.Vertices.Length != 8) return false;

        var v = shape.Vertices.Select(p => Vector3.Transform(p, node)).ToArray();
        int axis = Math.Clamp(door.GetInt("door navmesh axis"), 0, 2);
        var along = axis switch { 0 => v[1] - v[0], 1 => v[2] - v[0], _ => v[4] - v[0] };
        var normal = Vector3.Cross(along, Vector3.TransformNormal(Vector3.UnitY, node));
        if (normal.LengthSquared() < 1e-6f) return false;

        var dir = Vector3.Normalize(normal);
        var centre = Vector3.Zero;
        foreach (var p in v)
            centre += p / 8;

        float half = v.Max(p => MathF.Abs(Vector3.Dot(p - centre, dir)));
        behind = centre + dir * -1f * (half + DoorSeedOffset);
        ahead = centre + dir * 1f * (half + DoorSeedOffset);
        return true;
    }

    /// <summary>
    /// Adds the zone's seeds: the door markers, the seeds.def points by the original's ray rule (a point without a height that hits a floor-0/1
    /// building part is moved onto it, one with a height that hits one is dropped), the ground grid when the file has none, and the linked
    /// walls' seeds.
    /// </summary>
    void AddSeeds(ZoneGeometry g)
    {
        AddDoorMarkerSeeds(g);
        AddGateSides(g);
        float water = WorldWater.Height;

        // The original's ray rule (FUN_1403d4dd0): a seed.def point without a height (Y -99) that a ray from above hits on a floor-0/1 building part
        // (groups 9 and 10) is moved onto it, one with a height that hits one is dropped. A roof, an unwalkable roof (27), stairs or furniture does
        // not count.
        bool HitsBuilding(float x, float z, out float y)
        {
            y = float.MinValue;
            bool hit = false;
            foreach (var (first, last) in g.FloorRanges)
            {
                if (RayDown(g, x, z, highest: true, float.MinValue, first, last, out float h, anyArea: true) && h > y)
                {
                    y = h;
                    hit = true;
                }
            }

            return hit;
        }

        var fileSeeds = FileSeeds(g.Zone);
        foreach (var s in fileSeeds)
        {
            bool noHeight = s.Y < NoHeightBelow;
            bool hit = HitsBuilding(s.X, s.Z, out float top);
            if (hit && !noHeight)
            {
                g.Stats.SeedsDropped++;
                continue;
            }

            float y = noHeight ? (hit ? top : Math.Max(_map.HeightAt(s.X, s.Z), water)) : s.Y;
            g.Seeds.Add(new Vector3(s.X, y, s.Z));
        }

        if (fileSeeds.Count == 0) AddGroundGrid(g);

        AddLinkedWallSeeds(g, HitsBuilding);
    }

    /// <summary>
    /// A zone with no seeds.def points gets a 3 x 3 grid of ground seeds.
    /// </summary>
    void AddGroundGrid(ZoneGeometry g)
    {
        for (int j = 0; j < 3; j++)
        {
            for (int i = 0; i < 3; i++)
            {
                float x = g.ZoneMin.X + WorldLayout.ZoneSize * (2 * i + 1) / 6f;
                float z = g.ZoneMin.Y + WorldLayout.ZoneSize * (2 * j + 1) / 6f;
                AddGroundSeed(g, x, z);
            }
        }
    }

    /// <summary>
    /// Adds a seed on the terrain (or the water over it) at (<paramref name="x"/>, <paramref name="z"/>), none where a ray down from
    /// <see cref="GroundRayHeight"/> over it meets a building's floor, furniture, foliage or a map feature first (the original's
    /// <c>FUN_1403d8ac0</c>): a seed inside a player's refinery kept the closed ground in its shell, where workers got stuck (#4464). False for none.
    /// </summary>
    bool AddGroundSeed(ZoneGeometry g, float x, float z)
    {
        float y = Math.Max(_map.HeightAt(x, z), WorldWater.Height);
        foreach (var (first, last) in g.GroundCoverRanges)
        {
            if (RayDown(g, x, z, highest: true, y, first, last, out _, anyArea: true, maxY: y + GroundRayHeight)) return false;
        }

        g.Seeds.Add(new Vector3(x, y, z));
        return true;
    }

    /// <summary>
    /// Linked wall sections (BUILDING with <c>link length</c> above 0), as the original's <c>FUN_1403cbfa0</c> seeds them (docs/game/pathfinding.md,
    /// "Generator"): three seeds on top of a WALKABLE wall the player owns where the ray down hits it (a town's walls get none, so their tops are no
    /// island of their own), and for a wall whose start or end lies outside the zone box three ground seeds clamped into it.
    /// </summary>
    void AddLinkedWallSeeds(ZoneGeometry g, BuildingRay hits)
    {
        foreach (var (b, record, position, _) in NearBuildings(g.Zone, g.ZoneMin, g.ZoneMax, 0))
        {
            float length = record.GetFloat("link length") * record.GetFloat("scale", 1);
            if (length <= 0) continue;

            if (position.X < g.ZoneMin.X - WallReach || position.X > g.ZoneMax.X + WallReach
                || position.Z < g.ZoneMin.Y - WallReach || position.Z > g.ZoneMax.Y + WallReach)
                continue;

            var turn = Quaternion.Normalize(b.Rotation);
            var along = Vector3.Transform(Vector3.UnitZ, turn);
            bool walkable = b.PlayerOwned && (PathMode)record.GetInt("path mode", (int)PathMode.Obstacle) == PathMode.Walkable;
            if (walkable) AddWallTopSeeds(g, position, turn, along, length, hits);

            var end = position + along * length;
            bool leaves = !InsideBox(g, new Vector2(position.X, position.Z)) || !InsideBox(g, new Vector2(end.X, end.Z));
            if (leaves) AddWallGroundSeeds(g, position + along * (length / 2), turn);
        }
    }

    /// <summary>
    /// A walkable wall's top seeds: from <see cref="WallRayHeight"/> over the point <see cref="WallTopSide"/> to the wall's -X side of its origin,
    /// <see cref="WallTopInset"/> along it, as far short of its end and halfway, each where the ray down hits a building inside the zone box. The
    /// original casts along the wall's own down axis; a vertical ray stands in for it (engine choice: walls lean a few degrees at most).
    /// </summary>
    void AddWallTopSeeds(ZoneGeometry g, Vector3 position, Quaternion turn, Vector3 along, float length, BuildingRay hits)
    {
        var start = position + Vector3.Transform(new Vector3(-WallTopSide, WallRayHeight, 0), turn);
        foreach (float t in new[] { WallTopInset, length - WallTopInset, length / 2 })
        {
            var at = start + along * t;
            if (!InsideBox(g, new Vector2(at.X, at.Z)) || !hits(at.X, at.Z, out float top)) continue;

            g.Seeds.Add(new Vector3(at.X, top, at.Z));
            g.Stats.WallSeeds++;
        }
    }

    /// <summary>
    /// The ground seeds of a wall that leaves the zone: the points <see cref="WallGroundOffsets"/> along its own X axis from its
    /// <paramref name="middle"/>, clamped into the zone box (<see cref="AddGroundSeed"/>).
    /// </summary>
    void AddWallGroundSeeds(ZoneGeometry g, Vector3 middle, Quaternion turn)
    {
        var side = Vector3.Transform(Vector3.UnitX, turn);
        foreach (float offset in WallGroundOffsets)
        {
            var at = middle + side * offset;
            var clamped = Vector2.Clamp(new Vector2(at.X, at.Z), g.ZoneMin, g.ZoneMax);
            if (AddGroundSeed(g, clamped.X, clamped.Y)) g.Stats.WallSeeds++;
        }
    }

    /// <summary>
    /// Whether <paramref name="p"/> (X, Z) lies in the zone's box, edges included.
    /// </summary>
    static bool InsideBox(ZoneGeometry g, Vector2 p) => p.X >= g.ZoneMin.X && p.X <= g.ZoneMax.X && p.Y >= g.ZoneMin.Y && p.Y <= g.ZoneMax.Y;

    #endregion
}
