using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The key of a tile's inputs: a hash of everything <see cref="NavTileBuilder.BuildTile"/> reads, so two builds of a tile with the same key give the
/// same mesh (<see cref="NavTileReuse"/>). It covers the triangles of the tile with their areas, the carvers, painters, solids and mesh solids that
/// touch it, the zone's ground (the tile builder reads it under the tile) and the build settings. A change to what <c>BuildTile</c> reads changes this
/// too, or a stale tile is reused.
/// </summary>
internal static class NavTileKey
{
    /// <summary>
    /// The key of the zone-wide inputs every tile reads: the ground and the build settings.
    /// </summary>
    public static ulong Common(HeightWindow? ground, NavBuildSettings settings)
    {
        var h = new Hasher();
        h.Add(NavMeshCache.SettingsHash(settings));
        h.Add(ground is null ? 0 : 1);
        if (ground is null) return h.Value;

        h.Add(ground.Column0);
        h.Add(ground.Row0);
        h.Add(ground.Step);
        h.Add(ground.Columns);
        h.Add(ground.Rows);
        foreach (ushort sample in ground.Raw) h.Add(sample);

        return h.Value;
    }

    /// <summary>
    /// The key of one tile with its <see cref="Common"/> key; never 0.
    /// </summary>
    public static ulong Of(ZoneGeometry g, float[] verts, int[] indices, int[] areas, List<int> triangles, List<int> carvers, List<int> painters,
        List<int> solids, List<int> meshSolids, ulong common)
    {
        var h = new Hasher();
        h.Add(common);
        AddTriangles(ref h, verts, indices, areas, triangles);
        h.Add(-1);
        foreach (int c in carvers) AddVolume(ref h, g.Carvers[c]);

        h.Add(-2);
        foreach (int c in painters) AddVolume(ref h, g.Painters[c]);

        h.Add(-3);
        foreach (int c in solids) AddSolid(ref h, g.Solids[c]);

        h.Add(-4);
        foreach (int c in meshSolids) AddMeshSolid(ref h, g.MeshSolids[c]);

        return h.Value == 0 ? 1 : h.Value;
    }

    /// <summary>
    /// Adds each triangle's corners and area.
    /// </summary>
    static void AddTriangles(ref Hasher h, float[] verts, int[] indices, int[] areas, List<int> triangles)
    {
        foreach (int t in triangles)
        {
            for (int k = 0; k < 3; k++)
            {
                int v = indices[t * 3 + k] * 3;
                h.Add(verts[v]);
                h.Add(verts[v + 1]);
                h.Add(verts[v + 2]);
            }

            h.Add(areas[t]);
        }
    }

    /// <summary>
    /// Adds a carver's or painter's outline, its heights and its cut.
    /// </summary>
    static void AddVolume(ref Hasher h, NavVolume volume)
    {
        h.Add(volume.Polygon.Length);
        foreach (var point in volume.Polygon) h.Add(point);

        h.Add(volume.YMin);
        h.Add(volume.YMax);
        if (volume.Cut is not { } cut)
        {
            h.Add(0);
            return;
        }

        h.Add(1);
        h.Add(cut.Undersides.Length);
        foreach (var plane in cut.Undersides) h.Add(plane);

        h.Add(cut.Bottom);
        h.Add(cut.Top);
        h.Add(cut.Drop);
    }

    /// <summary>
    /// Adds a solid's planes and box.
    /// </summary>
    static void AddSolid(ref Hasher h, NavSolid solid)
    {
        h.Add(solid.Planes.Length);
        foreach (var plane in solid.Planes) h.Add(plane);

        h.Add(solid.Min);
        h.Add(solid.Max);
    }

    /// <summary>
    /// Adds a mesh solid's triangles and box.
    /// </summary>
    static void AddMeshSolid(ref Hasher h, NavMeshSolid solid)
    {
        h.Add(solid.Triangles.Length);
        foreach (var corner in solid.Triangles) h.Add(corner);

        h.Add(solid.Min);
        h.Add(solid.Max);
        h.Add(solid.WalkableSlope);
    }

    /// <summary>
    /// A 64-bit hash over 32-bit words (a splitmix64 step per word).
    /// </summary>
    struct Hasher
    {
        /// <summary>
        /// The hash of the words added so far.
        /// </summary>
        public ulong Value;

        /// <summary>
        /// Adds a word.
        /// </summary>
        public void Add(uint word)
        {
            ulong z = (Value += word + 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            Value = z ^ (z >> 31);
        }

        /// <summary>
        /// Adds a 64-bit value as two words.
        /// </summary>
        public void Add(ulong value)
        {
            Add((uint)value);
            Add((uint)(value >> 32));
        }

        /// <summary>
        /// Adds an integer.
        /// </summary>
        public void Add(int value) => Add((uint)value);

        /// <summary>
        /// Adds a float's bits.
        /// </summary>
        public void Add(float value) => Add((uint)BitConverter.SingleToInt32Bits(value));

        /// <summary>
        /// Adds a 2D point.
        /// </summary>
        public void Add(Vector2 v)
        {
            Add(v.X);
            Add(v.Y);
        }

        /// <summary>
        /// Adds a 3D point.
        /// </summary>
        public void Add(Vector3 v)
        {
            Add(v.X);
            Add(v.Y);
            Add(v.Z);
        }

        /// <summary>
        /// Adds a plane.
        /// </summary>
        public void Add(Vector4 v)
        {
            Add(v.X);
            Add(v.Y);
            Add(v.Z);
            Add(v.W);
        }
    }
}
