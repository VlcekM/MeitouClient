using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The terrain of a gather: the zone's heightmap window and its triangles, the water surface in place of the ground under it.
/// </summary>
internal sealed partial class ZoneGeometryGatherer
{
    #region Terrain

    /// <summary>
    /// Positions over the current height window. Triangles take their vertices by value.
    /// </summary>
    Vector3[] _terrainPoints = [];

    /// <summary>
    /// The least y of the normal of a walkable terrain triangle.
    /// </summary>
    static readonly float TerrainWalkableNormalY = StrictMathF.Cos(TerrainSlopeDegrees * MathF.PI / 180);

    /// <summary>
    /// The zone's heightmap samples at full resolution, one sample past each edge.
    /// </summary>
    public HeightWindow ZoneHeights(ZoneCoordinate zone)
    {
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        var (c0, r0) = WorldLayout.ToSample(ox, oz);
        return _map.ReadWindow((int)Math.Floor(c0) - 1, (int)Math.Floor(r0) - 1, WorldLayout.SamplesPerZone + 3, WorldLayout.SamplesPerZone + 3);
    }

    /// <summary>
    /// Adds the terrain over the zone and its margin on every second heightmap sample, each quad cut along the same diagonal as the original's, and
    /// the flat water over it: a triangle the water level crosses is cut along it, its dry part walkable by the slope of the real ground, as the
    /// original's generator lays a flat sheet of water over the terrain's own heights (docs/game/pathfinding.md, "Terrain").
    /// <see cref="NavTerrainTriangles"/> reads heights off the same triangles (it builds no geometry, so the cut and the water rule are written
    /// there too).
    /// </summary>
    void AddTerrain(ZoneGeometry g)
    {
        // Every second sample (36 units), on even samples, as the original's generator (docs/game/pathfinding.md, terrain grid).
        int step = NavTerrainTriangles.SampleStep;
        int c0 = NavTerrainTriangles.FloorTo((int)Math.Floor(WorldLayout.ToSample(g.ZoneMin.X - g.Margin, g.ZoneMin.Y - g.Margin).Column), step);
        int r0 = NavTerrainTriangles.FloorTo((int)Math.Floor(WorldLayout.ToSample(g.ZoneMin.X - g.Margin, g.ZoneMin.Y - g.Margin).Row), step);
        int c1 = (int)Math.Ceiling(WorldLayout.ToSample(g.ZoneMax.X + g.Margin, g.ZoneMax.Y + g.Margin).Column);
        int r1 = (int)Math.Ceiling(WorldLayout.ToSample(g.ZoneMax.X + g.Margin, g.ZoneMax.Y + g.Margin).Row);
        int cols = (c1 - c0 + step - 1) / step + 1;
        int rows = (r1 - r0 + step - 1) / step + 1;
        var win = _map.ReadWindow(c0, r0, cols, rows, step);

        int count = cols * rows;
        if (_terrainPoints.Length < count) _terrainPoints = new Vector3[count];

        var ground = _terrainPoints;
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
                ground[j * cols + i] = win.Position(i, j);

        for (int j = 0; j < rows - 1; j++)
        {
            for (int i = 0; i < cols - 1; i++)
            {
                var a = ground[j * cols + i];
                var b = ground[j * cols + i + 1];
                var c = ground[(j + 1) * cols + i];
                var d = ground[(j + 1) * cols + i + 1];

                // Cut from the cell's (i, j) corner to (i + 1, j + 1): the original's outlines follow this diagonal
                // (docs/game/pathfinding.md, "Terrain").
                AddTerrainTriangle(g, a, c, d);
                AddTerrainTriangle(g, a, d, b);
            }
        }
    }

    /// <summary>
    /// Adds one triangle of the ground (<paramref name="p"/>, <paramref name="q"/>, <paramref name="r"/>, at their real heights): ground where it is
    /// dry, the water's surface where it lies under it, both parts where the water level crosses it.
    /// </summary>
    static void AddTerrainTriangle(ZoneGeometry g, Vector3 p, Vector3 q, Vector3 r)
    {
        const float water = WorldWater.Height;
        if (p.Y <= water && q.Y <= water && r.Y <= water)
        {
            // Banded by its shallowest corner (engine choice: a triangle across a band edge costs the cheaper band).
            float depth = water - MathF.Max(p.Y, MathF.Max(q.Y, r.Y));
            AddWater(g, p, q, r, NavArea.OfWetState(Speed.WetStateOfDepth(depth)));
            return;
        }

        var normal = Vector3.Normalize(Vector3.Cross(q - p, r - p));
        byte area = normal.Y >= TerrainWalkableNormalY ? NavArea.Ground : NavArea.Null;
        if (p.Y >= water && q.Y >= water && r.Y >= water)
        {
            AddDry(g, p, q, r, area);
            return;
        }

        // Turned so that p is the corner alone on its side of the water level, the order kept.
        if (p.Y >= water == r.Y >= water)
            (p, q, r) = (q, r, p);
        else if (p.Y >= water == q.Y >= water)
            (p, q, r) = (r, p, q);

        var pq = AtWaterLevel(p, q);
        var pr = AtWaterLevel(p, r);
        if (p.Y >= water)
        {
            AddDry(g, p, pq, pr, area);
            AddWater(g, pq, q, r, NavArea.Water);
            AddWater(g, pq, r, pr, NavArea.Water);
        }
        else
        {
            AddWater(g, p, pq, pr, NavArea.Water);
            AddDry(g, pq, q, r, area);
            AddDry(g, pq, r, pr, area);
        }
    }

    /// <summary>
    /// The point at the water level on the edge between a corner above it and one below; the same from either end, so two triangles meet there.
    /// </summary>
    static Vector3 AtWaterLevel(Vector3 a, Vector3 b)
    {
        if (a.Y > b.Y) (a, b) = (b, a);

        var at = Vector3.Lerp(a, b, (WorldWater.Height - a.Y) / (b.Y - a.Y));
        return at with { Y = WorldWater.Height };
    }

    /// <summary>
    /// Adds a triangle of dry terrain.
    /// </summary>
    static void AddDry(ZoneGeometry g, Vector3 a, Vector3 b, Vector3 c, byte area)
    {
        g.AddTriangle(g.AddVertex(a), g.AddVertex(b), g.AddVertex(c), area);
        g.Stats.TerrainTriangles++;
    }

    /// <summary>
    /// Adds a triangle of the water's surface over the ground's corners.
    /// </summary>
    static void AddWater(ZoneGeometry g, Vector3 a, Vector3 b, Vector3 c, byte area)
    {
        const float water = WorldWater.Height;
        g.AddTriangle(g.AddVertex(a with { Y = water }), g.AddVertex(b with { Y = water }), g.AddVertex(c with { Y = water }), area);
        g.Stats.WaterTriangles++;
    }

    #endregion
}
