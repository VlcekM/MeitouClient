using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Shadows;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The ground in the traced sun's map (docs/render-shadows.md "Sun map"): per texel of each layer, the first hit of the terrain grids, kept from the
/// frames before while the terrain, the layer's basis and its side hold, so a frame traces the ground only on the texels the square moved onto; the
/// solids are traced every frame, as far as that ground. A texel's cell is a world cell (the squares are snapped to their texels), stored at the
/// cell's index modulo the side, so a moved square finds the cells it shares with the last one where they were. The ground's rays start
/// <see cref="Margin"/> above the plane of the frame that began the layer's cache and run that much further at both ends, so they cover the rays of
/// every frame whose plane stays within the margin of it.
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
    /// Debug (<c>MEITOU_SUN_MAP_CACHE=0</c>: the ground traced on every texel every time, for comparing).
    /// </summary>
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("MEITOU_SUN_MAP_CACHE") != "0";

    /// <summary>
    /// The ground's first hits, a layer per square of the map, R32F: the distance from the plane of the frame that began the layer's cache plus
    /// <see cref="Margin"/>.
    /// </summary>
    public GpuTexture Texture { get; }

    /// <summary>
    /// A layer's cache: whether it holds anything, the cell at its square's centre, the plane it began at, the basis and the half side it was traced
    /// with, and the terrain it was traced over (<see cref="GiScene.GroundHash"/>).
    /// </summary>
    readonly (bool Valid, int X, int Y, float Plane, Vector3 Toward, Vector3 Right, float Half, ulong Ground)[] _layers =
        new (bool, int, int, float, Vector3, Vector3, float, ulong)[ShadowPass.SunMapLayers];

    /// <summary>
    /// Makes the cache's texture as the map's.
    /// </summary>
    public TracedSunCache(IGpuContext gpu, TextureDesc map)
    {
        Texture = gpu.CreateTexture(map with { Name = "traced sun map ground" });
    }

    /// <summary>
    /// Frees the texture.
    /// </summary>
    public void Dispose() => Texture.Dispose();

    #endregion

    #region Frame

    /// <summary>
    /// This frame's cache for each layer the map traces, into <paramref name="windows"/> and <paramref name="states"/>: the square's corner cell and
    /// the corner cell of the window the cache holds (x, y, z, w); whether it may be read (x, 1 or 0) and how far above this frame's plane its rays
    /// start (y). A layer whose basis, side or terrain changed, or whose plane moved past the margin, begins again; after this frame every layer
    /// traced holds its square's window.
    /// </summary>
    public void Frame(ShadowPass shadow, ulong groundHash, Span<Vector4> windows, Span<Vector4> states)
    {
        int half = ShadowPass.SunMapTexels / 2;
        for (int l = 0; l < ShadowPass.SunMapLayers; l++)
        {
            if ((shadow.SunMapMask & (1u << l)) == 0) continue;

            var (x, y, plane, right, toward, side) = shadow.SunMapPlacement(l);
            ref var c = ref _layers[l];
            bool reuse = Enabled && c.Valid && c.Ground == groundHash && c.Half == side && c.Toward == toward && c.Right == right
                && MathF.Abs(plane - c.Plane) <= Margin;
            if (!reuse) c = (true, x, y, plane, toward, right, side, groundHash);

            windows[l] = new Vector4(x - half, y - half, c.X - half, c.Y - half);
            states[l] = new Vector4(reuse ? 1 : 0, c.Plane + Margin - plane, 0, 0);
            c.X = x;
            c.Y = y;
        }
    }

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
