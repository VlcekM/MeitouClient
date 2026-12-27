using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// The wet world's puddle hollow (<c>TerrainShaders</c> <c>wetHollow</c>, <see cref="WetPuddles.Hollow"/>) baked round the eye into an R16 table
/// (docs/formats/weather.md "Wet world"): the terrain's tessellation and fragment stages read one texel where they read thirteen heights. The hollow
/// depends on the heights alone, so a compute pass writes the table in place, in the frame's pre-frame commands, while the puddles show: again once
/// the eye has moved <see cref="Recentre"/> from its centre or the heights changed. Before the first, and outside it, the shaders compute the hollow
/// as before. Render thread only.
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
    /// Invocations per side of a workgroup.
    /// </summary>
    const int Group = 16;

    /// <summary>
    /// The rectangle the shaders take for no table: every point falls outside it.
    /// </summary>
    public static readonly Vector4 None = new(-2e9f, -2e9f, -1e9f, -1e9f);

    /// <summary>
    /// The heights the kernel reads: the terrain's two height textures and their <see cref="TerrainShaders.HeightFunctions"/> values (the cells
    /// coarse in xy, fine in zw), and what tells one set of heights from another (the fine window and the heights version).
    /// </summary>
    public readonly record struct Heights(TerrainTexture Coarse, TerrainTexture Fine, Vector4 CoarseRect, Vector4 FineRect, Vector4 Cells,
        float FineBand, HeightWindow Window, int Version);

    /// <summary>
    /// The kernel's push constants (std430, 64 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Push
    {
        /// <summary>
        /// <c>uCoarseRect</c> and <c>uFineRect</c>.
        /// </summary>
        public Vector4 CoarseRect, FineRect;

        /// <summary>
        /// <c>uCoarseCells</c> (xy) and <c>uFineCells</c> (zw).
        /// </summary>
        public Vector4 Cells;

        /// <summary>
        /// The table's world x0, z0, <see cref="Texel"/> and <c>uFineBand</c>.
        /// </summary>
        public Vector4 Origin;
    }

    /// <summary>
    /// The kernel and its pipeline, made with the first table.
    /// </summary>
    (GpuProgram Program, GpuComputePipeline Pipeline)? _kernel;

    /// <summary>
    /// The table, made with the first one and written in place after.
    /// </summary>
    TerrainTexture? _texture;

    /// <summary>
    /// The drawn table's centre.
    /// </summary>
    Vector2 _centre;

    /// <summary>
    /// The fine window the drawn table was made from.
    /// </summary>
    HeightWindow? _window;

    /// <summary>
    /// The heights version the drawn table was made from.
    /// </summary>
    int _version;

    /// <summary>
    /// The drawn table; null before the first.
    /// </summary>
    public TerrainTexture? Texture => Rect == None ? null : _texture;

    /// <summary>
    /// The drawn table's world x0, z0, x1, z1 (texel edges); <see cref="None"/> before the first.
    /// </summary>
    public Vector4 Rect { get; private set; } = None;

    /// <summary>
    /// Once a frame on the render thread, a frame open and no pass recording: while <paramref name="wanted"/> (puddles can show), records the
    /// table round <paramref name="eye"/> when the drawn one is missing, far from it or made from other heights.
    /// </summary>
    public void Update(Vector3 eye, bool wanted, in Heights heights)
    {
        if (!wanted || Current(eye, heights)) return;

        var centre = new Vector2(eye.X, eye.Z);
        float half = Size * Texel / 2;
        float x0 = MathF.Floor((centre.X - half) / Texel) * Texel, z0 = MathF.Floor((centre.Y - half) / Texel) * Texel;
        Record(heights, x0, z0);

        Rect = new Vector4(x0, z0, x0 + Size * Texel, z0 + Size * Texel);
        (_centre, _window, _version) = (centre, heights.Window, heights.Version);
    }

    /// <summary>
    /// Frees the table and the kernel.
    /// </summary>
    public void Dispose()
    {
        _texture?.Dispose();
        if (_kernel is { } k) gpu.Shaders.Dispose(k.Program);
    }

    /// <summary>
    /// The drawn table still serves: made from these heights, its centre within <see cref="Recentre"/> of the eye.
    /// </summary>
    bool Current(Vector3 eye, in Heights heights) =>
        Rect != None && heights.Version == _version && ReferenceEquals(heights.Window, _window)
        && Vector2.Distance(_centre, new Vector2(eye.X, eye.Z)) < Recentre;

    /// <summary>
    /// Records the kernel over the table with its corner at (<paramref name="x0"/>, <paramref name="z0"/>) into the frame's pre-frame commands.
    /// The last frames' draws read the table: the pass waits for them.
    /// </summary>
    void Record(in Heights heights, float x0, float z0)
    {
        var (program, pipeline) = Kernel();
        var table = Table();
        var push = new Push
        {
            CoarseRect = heights.CoarseRect,
            FineRect = heights.FineRect,
            Cells = heights.Cells,
            Origin = new Vector4(x0, z0, Texel, heights.FineBand),
        };
        Span<GpuBinding> bindings =
        [
            GpuBinding.Sampled(0, heights.Coarse.Sampled()),
            GpuBinding.Sampled(1, heights.Fine.Sampled()),
            GpuBinding.StorageImage(2, new SampledTexture(default, table.Texture.View())),
        ];

        var cmd = gpu.Frame.PreFrame;
        cmd.BeginLabel("puddle hollow");
        cmd.Order();
        cmd.BindPipeline(pipeline);
        cmd.BindProgramResources(program, 0, bindings);
        cmd.PushConstants(program, GpuStage.Compute, in push);
        cmd.Dispatch(Size / Group, Size / Group);
        cmd.Order();
        cmd.EndLabel();
    }

    /// <summary>
    /// Compiles the puddle hollow compute kernel and pipeline ahead of the first wet frame.
    /// </summary>
    internal void Warm() => Kernel();

    /// <summary>
    /// The kernel and its pipeline, made the first time.
    /// </summary>
    (GpuProgram Program, GpuComputePipeline Pipeline) Kernel()
    {
        if (_kernel is { } k) return k;

        var program = gpu.Shaders.Compute(Source, "puddle hollow");
        var made = (program, gpu.Pipelines.Get(new ComputePipelineDesc(program, "puddle hollow")));
        _kernel = made;
        return made;
    }

    /// <summary>
    /// The table's texture, made the first time.
    /// </summary>
    TerrainTexture Table()
    {
        if (_texture is not null) return _texture;

        var desc = new TextureDesc(InternalFormat.R16, Size, Size, Use: TextureUse.Sampled | TextureUse.Storage, Name: "puddle hollow");
        return _texture = new TerrainTexture(gpu, gpu.CreateTexture(desc), TextureMinFilter.Linear, TextureMagFilter.Linear,
            TextureWrapMode.ClampToEdge);
    }

    /// <summary>
    /// The kernel: <c>wetHollow</c> at each texel's centre, + 0.5 (the hollow runs -0.5 to 0.5) into the R16 table. The height functions read
    /// their uniforms from the push block; <c>texture</c> takes the top level (a compute stage has no derivatives).
    /// </summary>
    static readonly string Source = $$"""
        #version 450
        layout(local_size_x = {{Group}}, local_size_y = {{Group}}) in;
        layout(set = 0, binding = 0) uniform sampler2D uHeightCoarse;
        layout(set = 0, binding = 1) uniform sampler2D uHeightFine;
        layout(set = 0, binding = 2, r16) uniform writeonly image2D uTable;
        layout(push_constant) uniform Push { vec4 coarseRect; vec4 fineRect; vec4 cells; vec4 origin; } pc;
        #define uCoarseRect pc.coarseRect
        #define uFineRect pc.fineRect
        #define uCoarseCells pc.cells.xy
        #define uFineCells pc.cells.zw
        #define uFineBand pc.origin.w
        #define uHasFine true
        #define FINE_NO_RADIAL
        #define texture(s, uv) textureLod(s, uv, 0.0)

        """ + TerrainShaders.HeightCode + """

        void main()
        {
            ivec2 t = ivec2(gl_GlobalInvocationID.xy);
            vec2 p = pc.origin.xy + (vec2(t) + 0.5) * pc.origin.z;
            imageStore(uTable, t, vec4(clamp(wetHollow(p) + 0.5, 0.0, 1.0), 0.0, 0.0, 1.0));
        }
        """;
}
