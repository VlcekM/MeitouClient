using System.Numerics;
using System.Runtime.InteropServices;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Profiling;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// What the traced sun's rays read and write, all at the render size: the rays' mask (RG16F: visibility, the penumbra's spread; also the penumbra
/// filter's output) and the filter's scratch (<see cref="PenumbraFilter"/>).
/// </summary>
readonly record struct TracedSunTargets(
    GpuTexture Depth, GpuTexture Surface, GpuTexture Term, GpuTexture Mask, GpuTexture Scratch, int Width, int Height);

/// <summary>
/// The traced sun's rays (docs/render-shadows.md "Traced sun"): <see cref="TracedSunShaders.Quarter"/> over the scene's depth and surface target,
/// a ray towards the sun's disc for a quarter of the pixels, against the traced scene (<see cref="GiScene"/>), then
/// <see cref="TracedSunShaders.Fill"/>, one for the pixels those leave open. Render thread only.
/// </summary>
sealed unsafe class TracedSunPass : IDisposable
{
    /// <summary>
    /// The real sun's angular radius (tangent): 0.267 degrees.
    /// </summary>
    public const float RealDiscTangent = 0.00465f;

    /// <summary>
    /// The sun size row (<see cref="Frame.WorldFrame.SunSizeSlider"/>): the disc's radius in real suns, 1 by default. KenshiNative's default
    /// <c>shadows.sun_size</c> 0.03 rad is a diameter, about 3.2 suns; a wider disc softens the penumbrae, most behind far casters.
    /// </summary>
    public static float SunSize { get; set; } = 1;

    /// <summary>
    /// The angular radius the disc is sampled over (tangent): <see cref="RealDiscTangent"/> times <see cref="SunSize"/>.
    /// </summary>
    public static float DiscTangent => RealDiscTangent * SunSize;

    /// <summary>
    /// The longest solid ray (matching KenshiNative's 20,000-unit sun ray so distant landmarks and spires cast shadows at low sun/planet angles).
    /// </summary>
    const float RayLength = 20000;

    /// <summary>
    /// The device the kernel runs on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The programs of the quarter of the pixels and of the others.
    /// </summary>
    readonly GpuProgram _quarter, _fill;

    /// <summary>
    /// The pipelines of <see cref="_quarter"/> and <see cref="_fill"/>.
    /// </summary>
    readonly GpuComputePipeline _quarterPipeline, _fillPipeline;

    /// <summary>
    /// Nearest, clamped: the inputs are read texel by texel.
    /// </summary>
    readonly GpuSampler _sampler;

    /// <summary>
    /// The rays' kernels.
    /// </summary>
    public TracedSunPass(GpuContext ctx)
    {
        this._ctx = ctx;
        (uint, DescriptorType)[] set0 =
        [
            (0, DescriptorType.CombinedImageSampler),
            (1, DescriptorType.CombinedImageSampler),
            (2, DescriptorType.CombinedImageSampler),
            (3, DescriptorType.StorageImage),
            (4, DescriptorType.AccelerationStructureKhr),
            (5, DescriptorType.StorageBuffer),
            (6, DescriptorType.UniformBuffer),
            (7, DescriptorType.StorageBuffer),
        ];
        _quarter = ctx.Shaders.Compute(TracedSunShaders.Quarter, "traced sun quarter", set0, GpuSetLayout.Bindless);
        _fill = ctx.Shaders.Compute(TracedSunShaders.Fill, "traced sun fill", [.. set0, (8, DescriptorType.CombinedImageSampler)], GpuSetLayout.Bindless);
        _quarterPipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_quarter, "traced sun quarter"));
        _fillPipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_fill, "traced sun fill"));
        _sampler = ctx.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge, false, DepthFunction.Lequal, false, 1, false, 0));
    }

    /// <summary>
    /// The kernels' constants, as <see cref="TracedSunShaders"/>' <c>Params</c> reads them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Params
    {
        /// <summary>
        /// NDC, jittered as the frame was, to the position relative to the eye.
        /// </summary>
        public Matrix4x4 Inverse;

        /// <summary>
        /// The eye relative to the traced origin, and the tangent of the sun's radius.
        /// </summary>
        public Vector4 Eye;

        /// <summary>
        /// Towards the sun, and the ray's length.
        /// </summary>
        public Vector4 Sun;

        /// <summary>
        /// Width, height, the frame, a pixel's width per unit of depth.
        /// </summary>
        public Vector4 Size;

        /// <summary>
        /// The grass's ray constants (<see cref="TracedGrass.RayParams"/>).
        /// </summary>
        public Vector4 Grass;

        /// <summary>
        /// The foliage's generated levels (<see cref="GiScene.FoliageLodParams"/>).
        /// </summary>
        public Vector4 Lod;

        /// <summary>
        /// The fine terrain grid's square (<see cref="GiScene.FineTerrainSquare"/>).
        /// </summary>
        public Vector4 Fine;

        /// <summary>
        /// The middle terrain grid's square (<see cref="GiScene.MidTerrainSquare"/>).
        /// </summary>
        public Vector4 Mid;

        /// <summary>
        /// The traced grass height map (<see cref="GiScene.GrassMap"/>): corner xz relative to origin, cell size, side (0: none).
        /// </summary>
        public Vector4 GrassMap;

        /// <summary>
        /// x: scene origin Y, y: map height offset, z: mip levels, w: unused.
        /// </summary>
        public Vector4 GrassLift;
    }

    /// <summary>
    /// Traces a quarter of the pixels into <see cref="TracedSunTargets.Scratch"/>, the rest of the picture from it into
    /// <see cref="TracedSunTargets.Mask"/>, then filters that with <paramref name="penumbra"/> through
    /// <see cref="TracedSunTargets.Scratch"/> and back into <see cref="TracedSunTargets.Mask"/>. <paramref name="inverse"/>: NDC to the position
    /// relative to the eye; <paramref name="pixelSlope"/>: a pixel's width per unit of depth. Nothing depends on the frame: a still view gives the
    /// same picture.
    /// </summary>
    public void Run(GiScene scene, in TracedSunTargets t, PenumbraFilter penumbra, in Matrix4x4 inverse, Vector3 eye, Vector3 toSun, float pixelSlope)
    {
        if (scene.Top is null) return;

        var grassMap = scene.GrassMap;
        var parameters = new Params
        {
            Inverse = inverse,
            Eye = new Vector4(eye - scene.Origin, DiscTangent),
            Sun = new Vector4(Vector3.Normalize(toSun), RayLength),
            Size = new Vector4(t.Width, t.Height, 0, pixelSlope),
            Grass = scene.GrassRayParams,
            Lod = scene.FoliageLodParams,
            Fine = scene.FineTerrainSquare,
            Mid = scene.MidTerrainSquare,
            GrassMap = grassMap is { } gm
                ? new Vector4(gm.Origin.X - scene.Origin.X, gm.Origin.Y - scene.Origin.Z, gm.Cell, gm.Side)
                : default,
            GrassLift = grassMap is { } gl
                ? new Vector4(scene.Origin.Y, gl.Offset, TracedGrass.MapLevels, 0)
                : default,
        };
        var constants = _ctx.Frame.Constants.Write<Params>(new ReadOnlySpan<Params>(&parameters, 1), 256);

        var cmd = (CommandList)_ctx.BeginNative("traced sun");
        cmd.BeginLabel("traced sun");
        var trace = GiDiagnostics.Begin(_ctx, cmd);
        cmd.Barrier(BarrierBatch.Full);
        Bind(cmd, _quarter, scene, t, constants, t.Scratch);
        cmd.BindPipeline(_quarterPipeline);
        cmd.Dispatch((uint)((t.Width + 15) / 16), (uint)((t.Height + 15) / 16));
        cmd.Barrier(BarrierBatch.Full);
        Bind(cmd, _fill, scene, t, constants, t.Mask, t.Scratch);
        cmd.BindPipeline(_fillPipeline);
        cmd.Dispatch((uint)((t.Width + 7) / 8), (uint)((t.Height + 7) / 8));
        cmd.Barrier(BarrierBatch.Full);
        GiDiagnostics.End(_ctx, trace, GiDiag.GpuTracedSunTrace, cmd);

        var filtering = GiDiagnostics.Begin(_ctx, cmd);
        var filter = new PenumbraTargets(t.Depth, t.Surface, t.Mask, t.Scratch, t.Mask, t.Width, t.Height);
        penumbra.Run(cmd, filter, inverse, pixelSlope, rg16f: true);
        GiDiagnostics.End(_ctx, filtering, GiDiag.GpuTracedSunFilter, cmd);
        cmd.EndLabel();
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// The kernels go.
    /// </summary>
    public void Dispose()
    {
        _ctx.Shaders.Dispose(_quarter);
        _ctx.Shaders.Dispose(_fill);
    }

    /// <summary>
    /// The descriptors of <paramref name="program"/> pushed: the depth, the surface, the term, what it writes (<paramref name="output"/>), the top level,
    /// the geometry records, the constants and what the first pass found (<paramref name="quarter"/>, the second's); then the bindless table.
    /// </summary>
    void Bind(CommandList cmd, GpuProgram program, GiScene scene, in TracedSunTargets t, in Transient constants, GpuTexture output,
        GpuTexture? quarter = null)
    {
        var depth = Sampled(t.Depth);
        var surface = Sampled(t.Surface);
        var term = Sampled(t.Term);
        var storage = new DescriptorImageInfo(default, _ctx.Device.ViewAt(output.View().Index), ImageLayout.General);
        var top = scene.Top!.Handle;
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1,
            PAccelerationStructures = &top,
        };
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var grassBuf = scene.GrassMap is { } map
            ? new DescriptorBufferInfo(_ctx.Device.BufferAt(map.Buffer.Index), 0, map.Buffer.Size)
            : records;
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, (ulong)sizeof(Params));

        var writes = stackalloc WriteDescriptorSet[9];
        writes[0] = Image(0, DescriptorType.CombinedImageSampler, &depth);
        writes[1] = Image(1, DescriptorType.CombinedImageSampler, &surface);
        writes[2] = Image(2, DescriptorType.CombinedImageSampler, &term);
        writes[3] = Image(3, DescriptorType.StorageImage, &storage);
        writes[4] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, PNext = &asWrite, DstBinding = 4, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
        };
        writes[5] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &records,
        };
        writes[6] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &uniform,
        };
        writes[7] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &grassBuf,
        };

        int count = 8;
        DescriptorImageInfo found;
        if (quarter is not null)
        {
            found = Sampled(quarter);
            writes[count++] = Image(8, DescriptorType.CombinedImageSampler, &found);
        }

        cmd.PushDescriptors(program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, count), GpuBindPoint.Compute);
        cmd.BindBindlessTable(program, 1, GpuBindPoint.Compute);   // the cut-out maps at the candidates
    }

    /// <summary>
    /// A texture read through the nearest sampler.
    /// </summary>
    DescriptorImageInfo Sampled(GpuTexture texture) =>
        new(_ctx.Device.SamplerAt(_sampler.Index), _ctx.Device.ViewAt(texture.View().Index), ImageLayout.General);

    /// <summary>
    /// An image's descriptor write at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Image(uint binding, DescriptorType type, DescriptorImageInfo* info) => new()
    {
        SType = StructureType.WriteDescriptorSet,
        DstBinding = binding,
        DescriptorCount = 1,
        DescriptorType = type,
        PImageInfo = info,
    };
}
