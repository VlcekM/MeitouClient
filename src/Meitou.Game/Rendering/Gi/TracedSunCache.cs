using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Shadows;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The still scene in the traced sun's map (docs/render-shadows.md "Sun map"): per texel of each layer, the first hit of the terrain grids and of
/// what stands still (<see cref="TracedSunShaders.VolumeStill"/>), kept from the frames before while the terrain, the layer's basis and its side
/// hold, so a frame traces it only on the texels the square moved onto and on those whose rays cross a still solid that came, went or changed
/// (<see cref="TracedSunChanges"/>, marked per tile of <see cref="TileTexels"/> texels); what moves is traced every frame, as far as that hit, on
/// the tiles its spheres' rays may cross (the same marking, of this frame's square). A texel's cell is a world cell (the squares are snapped to
/// their texels), stored at the cell's index modulo the side, so a moved square finds the cells it shares with the last one where they were. The
/// cached rays start <see cref="Margin"/> above the plane of the frame that began the layer's cache and run that much further at both ends, so
/// they cover the rays of every frame whose plane stays within the margin of it.
/// </summary>
sealed class TracedSunCache : IDisposable
{
    #region State

    /// <summary>
    /// How far the map's plane may move along the sun's direction from where a layer's cache began before the layer is traced whole again, world
    /// units.
    /// </summary>
    public const float Margin = 2000;

    /// <summary>
    /// Debug (<c>MEITOU_SUN_MAP_CACHE=0</c>: the still scene traced on every texel every time, for comparing).
    /// </summary>
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("MEITOU_SUN_MAP_CACHE") != "0";

    /// <summary>
    /// The texels across a tile of the changed solids' marks, as a shift.
    /// </summary>
    public const int TileShift = 4;

    /// <summary>
    /// The texels across a tile of the changed solids' marks.
    /// </summary>
    const int TileTexels = 1 << TileShift;

    /// <summary>
    /// The tiles across a layer.
    /// </summary>
    const int Tiles = ShadowPass.SunMapTexels / TileTexels;

    /// <summary>
    /// The 32-bit words of a layer's marks, a bit per tile.
    /// </summary>
    public const int MarkWords = Tiles * Tiles / 32;

    /// <summary>
    /// The still scene's hits, a layer per square of the map, RG32F: per texel the first hit (r) of a ray that left from g, nothing between the two,
    /// both along the cached ray (from <see cref="Margin"/> above the plane of the frame that began the layer's cache). A frame whose start lies
    /// between them reads the hit; a low sun's hit above a frame's plane is so traced once, not every frame.
    /// </summary>
    public GpuTexture Texture { get; }

    /// <summary>
    /// Each layer's cache.
    /// </summary>
    readonly Layer[] _layers = [.. Enumerable.Range(0, ShadowPass.SunMapLayers).Select(_ => new Layer())];

    /// <summary>
    /// A layer's cache: whether it holds anything, the cell at its square's centre when it was last traced, the plane, basis, half side, traced
    /// scene's origin and terrain (<see cref="GiScene.GroundHash"/>) it began with, the cell its rays are placed from and that cell's ray start
    /// relative to the origin, and the tiles (by the cells' index modulo the side) whose rays crossed a changed still solid since it was last
    /// traced, a bit each.
    /// </summary>
    sealed class Layer
    {
        /// <summary>
        /// Whether the cache holds anything.
        /// </summary>
        public bool Valid;

        /// <summary>
        /// The cell at the square's centre when it was last traced, and the cell the rays are placed from.
        /// </summary>
        public int X, Y, AnchorX, AnchorY;

        /// <summary>
        /// The plane and the half side the cache began with.
        /// </summary>
        public float Plane, Half;

        /// <summary>
        /// The basis and the traced scene's origin the cache began with, and where the anchor cell's ray starts relative to that origin.
        /// </summary>
        public Vector3 Toward, Right, Up, Origin, Anchor;

        /// <summary>
        /// The terrain the cache began over.
        /// </summary>
        public ulong Ground;

        /// <summary>
        /// The tiles to trace again, a bit each.
        /// </summary>
        public readonly uint[] Marks = new uint[MarkWords];
    }

    /// <summary>
    /// Makes the cache's texture as the map's.
    /// </summary>
    public TracedSunCache(IGpuContext gpu, TextureDesc map)
    {
        Texture = gpu.CreateTexture(map with { Format = InternalFormat.Rg32F, Name = "traced sun map still" });
    }

    /// <summary>
    /// Frees the texture.
    /// </summary>
    public void Dispose() => Texture.Dispose();

    #endregion

    #region Frame

    /// <summary>
    /// This frame's cache for each layer the map traces, into <paramref name="windows"/>, <paramref name="states"/>, <paramref name="anchors"/> and
    /// <paramref name="marks"/>: the square's corner cell and the corner cell of the window the cache holds (x, y, z, w); whether it may be read
    /// (x, 1 or 0), how far above this frame's plane its rays start (y) and the cell they are placed from (z, w); where that cell's ray starts
    /// relative to <paramref name="origin"/> (xyz) and the texel's side (w); the tiles to trace again (<see cref="MarkWords"/> per layer); the
    /// tiles whose rays may cross what moves (<paramref name="movers"/>, world spheres) into <paramref name="moving"/>, the only ones that trace it.
    /// <paramref name="changes"/> are marked on every layer first and taken. A layer whose basis, side, origin or terrain changed, or whose plane
    /// moved past the margin, begins again; after this frame every layer traced holds its square's window.
    /// </summary>
    public void Frame(ShadowPass shadow, Vector3 origin, ulong groundHash, TracedSunChanges changes, Span<Vector4> windows, Span<Vector4> states,
        Span<Vector4> anchors, Span<uint> marks, ReadOnlySpan<Vector4> movers, Span<uint> moving)
    {
        Mark(changes);
        int half = ShadowPass.SunMapTexels / 2;
        for (int l = 0; l < ShadowPass.SunMapLayers; l++)
        {
            if ((shadow.SunMapMask & (1u << l)) == 0) continue;

            var at = shadow.SunMapPlacement(l);
            var c = _layers[l];
            bool reuse = Enabled && c.Valid && c.Ground == groundHash && c.Origin == origin && c.Half == at.Half && c.Toward == at.Toward
                && c.Right == at.Right && MathF.Abs(at.Plane - c.Plane) <= Margin;
            if (!reuse) Begin(c, at, origin, groundHash);
            if (reuse) c.Marks.CopyTo(marks.Slice(l * MarkWords, MarkWords));
            Array.Clear(c.Marks);

            windows[l] = new Vector4(at.X - half, at.Y - half, c.X - half, c.Y - half);
            states[l] = new Vector4(reuse ? 1 : 0, c.Plane + Margin - at.Plane, c.AnchorX, c.AnchorY);
            anchors[l] = new Vector4(c.Anchor, 2 * c.Half / ShadowPass.SunMapTexels);
            (c.X, c.Y) = (at.X, at.Y);
            foreach (var sphere in movers) MarkTiles(moving.Slice(l * MarkWords, MarkWords), (at.X, at.Y, at.Right, at.Up, at.Half), sphere);
        }
    }

    /// <summary>
    /// Begins layer <paramref name="c"/>'s cache where it is traced now. Its rays are placed from the square's centre cell, whose ray start (on the
    /// plane <see cref="Margin"/> above this one) is worked out once, in double precision: a texel's ray is then the same whichever frame traces
    /// it, as the cells it shares with a frame that traces them all.
    /// </summary>
    static void Begin(Layer c, (int X, int Y, float Plane, Vector3 Right, Vector3 Up, Vector3 Toward, float Half) at, Vector3 origin, ulong ground)
    {
        (c.Valid, c.X, c.Y, c.AnchorX, c.AnchorY) = (true, at.X, at.Y, at.X, at.Y);
        (c.Plane, c.Half, c.Toward, c.Right, c.Up, c.Origin, c.Ground) = (at.Plane, at.Half, at.Toward, at.Right, at.Up, origin, ground);

        double texel = 2.0 * at.Half / ShadowPass.SunMapTexels, along = (double)at.Plane + Margin;
        double Axis(float r, float u, float t, float o) => r * (at.X * texel) + u * (at.Y * texel) + t * along - o;
        c.Anchor = new Vector3((float)Axis(at.Right.X, at.Up.X, at.Toward.X, origin.X), (float)Axis(at.Right.Y, at.Up.Y, at.Toward.Y, origin.Y),
            (float)Axis(at.Right.Z, at.Up.Z, at.Toward.Z, origin.Z));
    }

    /// <summary>
    /// The changed still solids into every layer's marks (a layer begins again when they were too many), then taken.
    /// </summary>
    void Mark(TracedSunChanges changes)
    {
        for (int l = 0; l < ShadowPass.SunMapLayers; l++)
        {
            if (!_layers[l].Valid) continue;
            if (changes.Overflow) _layers[l].Valid = false;
            else foreach (var sphere in changes.Pending) MarkSphere(l, sphere);
        }

        changes.Taken();
    }

    /// <summary>
    /// Marks the tiles of layer <paramref name="l"/>'s cache whose rays may cross <paramref name="sphere"/> (<see cref="MarkTiles"/>, over the window
    /// the cache holds).
    /// </summary>
    void MarkSphere(int l, Vector4 sphere)
    {
        var c = _layers[l];
        MarkTiles(c.Marks, (c.X, c.Y, c.Right, c.Up, c.Half), sphere);
    }

    /// <summary>
    /// Marks in <paramref name="marks"/> the tiles of a square (<paramref name="square"/>: its centre cell, its axes and half side) whose rays may
    /// cross <paramref name="sphere"/> (world centre, radius): the cells whose ray, along the sun, passes within the radius of its centre, a texel
    /// wider all round; none outside the square.
    /// </summary>
    static void MarkTiles(Span<uint> marks, (int X, int Y, Vector3 Right, Vector3 Up, float Half) square, Vector4 sphere)
    {
        float texel = 2 * square.Half / ShadowPass.SunMapTexels;
        var centre = new Vector3(sphere.X, sphere.Y, sphere.Z);
        float reach = sphere.W / texel + 1;

        // A cell's ray runs through (cell + 0.5) texels along right and up (the square is snapped to the texels: TracedSunVolume).
        var (x0, x1) = Cells(Vector3.Dot(centre, square.Right) / texel, reach);
        var (y0, y1) = Cells(Vector3.Dot(centre, square.Up) / texel, reach);
        int cornerX = square.X - ShadowPass.SunMapTexels / 2, cornerY = square.Y - ShadowPass.SunMapTexels / 2;
        x0 = Math.Max(x0, cornerX);
        y0 = Math.Max(y0, cornerY);
        x1 = Math.Min(x1, cornerX + ShadowPass.SunMapTexels - 1);
        y1 = Math.Min(y1, cornerY + ShadowPass.SunMapTexels - 1);
        if (x0 > x1 || y0 > y1) return;

        for (int ty = y0 >> TileShift; ty <= y1 >> TileShift; ty++)
            for (int tx = x0 >> TileShift; tx <= x1 >> TileShift; tx++)
            {
                int tile = (ty & (Tiles - 1)) * Tiles + (tx & (Tiles - 1));
                marks[tile >> 5] |= 1u << (tile & 31);
            }
    }

    /// <summary>
    /// The cells whose ray runs within <paramref name="reach"/> texels of <paramref name="at"/> (texels along an axis).
    /// </summary>
    static (int First, int Last) Cells(float at, float reach) => ((int)MathF.Ceiling(at - reach - 0.5f), (int)MathF.Floor(at + reach - 0.5f));

    #endregion

    #region Terrain hash

    /// <summary>
    /// Starts a hash (FNV-1a over 64-bit words).
    /// </summary>
    public const ulong Seed = 14695981039346656037;

    /// <summary>
    /// Mixes <paramref name="bytes"/> into <paramref name="hash"/>, a 64-bit word at a time (the bytes past the last whole word as one more).
    /// </summary>
    public static ulong Mix(ulong hash, ReadOnlySpan<byte> bytes)
    {
        foreach (ulong word in MemoryMarshal.Cast<byte, ulong>(bytes)) hash = (hash ^ word) * 1099511628211;

        var tail = bytes[(bytes.Length & ~7)..];
        if (tail.IsEmpty) return hash;

        Span<byte> last = stackalloc byte[8];
        last.Clear();
        tail.CopyTo(last);
        return (hash ^ BitConverter.ToUInt64(last)) * 1099511628211;
    }

    /// <summary>
    /// Mixes the geometry of <paramref name="records"/> into <paramref name="hash"/>.
    /// </summary>
    public static ulong MixRecords(ulong hash, ReadOnlySpan<GeometryRecord> records)
    {
        foreach (ref readonly var r in records)
        {
            hash = (hash ^ r.Vertices) * 1099511628211;
            hash = (hash ^ r.Indices) * 1099511628211;
        }

        return hash;
    }

    #endregion

}
