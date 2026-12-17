using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// The wet world's puddle hollow (<c>TerrainShaders</c> <c>wetHollow</c>, <see cref="WetPuddles.Hollow"/>) baked round the eye into an R16 table
/// (docs/formats/weather.md "Wet world"): the terrain's tessellation and fragment stages read one texel where they read thirteen heights. The hollow
/// depends on the heights alone, so the table is made on a worker while the puddles show, again once the eye has moved <see cref="Recentre"/> from
/// its centre or the heights changed; until it is in, and outside it, the shaders compute the hollow as before.
/// </summary>
internal sealed class PuddleHollow(IGpuContext gpu) : IDisposable
{
    /// <summary>
    /// Texels per side of the table.
    /// </summary>
    public const int Size = 2048;

    /// <summary>
    /// World units per texel: a quarter of the height grid's spacing.
    /// </summary>
    public const float Texel = WorldLayout.SampleSpacing / 4f;

    /// <summary>
    /// How far the eye may move from the table's centre before it is made again. With half the table's side (4608) it keeps 3400 units round the
    /// eye covered, past the 3000 where the puddles end.
    /// </summary>
    const float Recentre = 1200;

    /// <summary>
    /// The rectangle the shaders take for no table: every point falls outside it.
    /// </summary>
    public static readonly Vector4 None = new(-2e9f, -2e9f, -1e9f, -1e9f);

    /// <summary>
    /// One table made on a worker: its texels (hollow + 0.5, row-major, rows along +Z), rectangle, centre and the heights it was made from.
    /// </summary>
    readonly record struct Baked(ushort[] Data, Vector4 Rect, Vector2 Centre, HeightWindow Fine, int Version);

    /// <summary>
    /// The table drawn now; null before the first.
    /// </summary>
    TerrainTexture? _texture;

    /// <summary>
    /// The drawn table's centre.
    /// </summary>
    Vector2 _centre;

    /// <summary>
    /// The fine window the drawn table was made from.
    /// </summary>
    HeightWindow? _fine;

    /// <summary>
    /// The heights version the drawn table was made from.
    /// </summary>
    int _version;

    /// <summary>
    /// The table being made, if any.
    /// </summary>
    Task<Baked>? _job;

    /// <summary>
    /// The drawn table; null before the first.
    /// </summary>
    public TerrainTexture? Texture => _texture;

    /// <summary>
    /// The drawn table's world x0, z0, x1, z1 (texel edges); <see cref="None"/> before the first.
    /// </summary>
    public Vector4 Rect { get; private set; } = None;

    /// <summary>
    /// Once a frame on the render thread: takes a finished table (the one it replaces goes to <paramref name="retire"/>) and, while
    /// <paramref name="wanted"/> (puddles can show), starts a new one when the drawn one is missing, far from <paramref name="eye"/> or made from
    /// other heights.
    /// </summary>
    public void Update(Vector3 eye, bool wanted, HeightSnapshot heights, Action<TerrainTexture> retire)
    {
        if (_job is { IsCompleted: true } job) Take(job, retire);
        if (!wanted || _job is not null || Current(eye, heights)) return;

        var centre = new Vector2(eye.X, eye.Z);
        _job = BackgroundWork.Run(() => Bake(heights, centre));
    }

    /// <summary>
    /// Frees the drawn table.
    /// </summary>
    public void Dispose() => _texture?.Dispose();

    /// <summary>
    /// The drawn table still serves: made from these heights, its centre within <see cref="Recentre"/> of the eye.
    /// </summary>
    bool Current(Vector3 eye, HeightSnapshot heights) =>
        _texture is not null && heights.Version == _version && ReferenceEquals(heights.Fine, _fine)
        && Vector2.Distance(_centre, new Vector2(eye.X, eye.Z)) < Recentre;

    /// <summary>
    /// Uploads a finished table and draws it from now on (a failed one is dropped: the next update starts another).
    /// </summary>
    void Take(Task<Baked> job, Action<TerrainTexture> retire)
    {
        _job = null;
        if (!job.IsCompletedSuccessfully) return;

        var baked = job.Result;
        using (var batch = gpu.Uploads.Begin())
        {
            var t = batch.Create(new TextureDesc(InternalFormat.R16, Size, Size, Name: "puddle hollow"));
            batch.Write(t, 0, 0, new PixelRect(0, 0, Size, Size), MemoryMarshal.AsBytes(baked.Data.AsSpan()));
            if (_texture is not null) retire(_texture);
            _texture = new TerrainTexture(gpu, t, TextureMinFilter.Linear, TextureMagFilter.Linear, TextureWrapMode.ClampToEdge);
        }

        Rect = baked.Rect;
        (_centre, _fine, _version) = (baked.Centre, baked.Fine, baked.Version);
    }

    /// <summary>
    /// The table centred on <paramref name="centre"/> (its corner on the texel grid), each texel the hollow at its centre, on half the cores.
    /// </summary>
    static Baked Bake(HeightSnapshot heights, Vector2 centre)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        float half = Size * Texel / 2;
        float x0 = MathF.Floor((centre.X - half) / Texel) * Texel, z0 = MathF.Floor((centre.Y - half) / Texel) * Texel;
        var data = new ushort[Size * Size];
        Func<float, float, float> height = heights.HeightAt;
        // Off the background scheduler (its threads run the streaming): the default pool, half the cores.
        var options = new ParallelOptions { TaskScheduler = TaskScheduler.Default, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, Size, options, row => BakeRow(data, row, x0, z0, height));

        var rect = new Vector4(x0, z0, x0 + Size * Texel, z0 + Size * Texel);
        BackgroundWork.Log($"terrain   puddle hollow table at {centre.X:F0}, {centre.Y:F0} in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");
        return new Baked(data, rect, centre, heights.Fine, heights.Version);
    }

    /// <summary>
    /// One row of the table: hollow + 0.5 (the hollow runs -0.5 to 0.5) as 16-bit unorm.
    /// </summary>
    static void BakeRow(ushort[] data, int row, float x0, float z0, Func<float, float, float> height)
    {
        float z = z0 + (row + 0.5f) * Texel;
        for (int i = 0; i < Size; i++)
        {
            float hollow = WetPuddles.Hollow(height, x0 + (i + 0.5f) * Texel, z);
            data[row * Size + i] = (ushort)MathF.Round(Math.Clamp(hollow + 0.5f, 0, 1) * 65535);
        }
    }
}
