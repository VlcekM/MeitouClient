using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// The rays traced from the screen's pixels on Metal, with the probe update's constants and hit inputs as Vulkan's <see cref="GiProbes"/> binds them:
/// the characters' gathered light (docs/render-gi.md "Characters", "Metal"; <see cref="CharacterLightShaders"/>: the due surfels gathered, spread
/// over the traced corners, each character pixel's light read at the traced triangle under it) and the reflections' rays (docs/render-gi.md
/// "Reflections"; <see cref="GiShaders.Reflect"/>). Render thread only.
/// </summary>
sealed unsafe class MetalScreenRays(MetalContext ctx, MetalProbeGi probes) : IDisposable
{
    #region State

    /// <summary>
    /// The surfels' gather, the spread, the pixels' lookup and the reflections' kernels and their pipelines (made on first use).
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) _gather, _expand, _pixels, _reflect;

    /// <summary>
    /// The characters' pixels' light at the render size.
    /// </summary>
    GpuTexture? _light;

    /// <summary>
    /// The nearest clamped sampler every input is read with.
    /// </summary>
    readonly GpuSampler _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));

    /// <summary>
    /// The kernels' camera block (binding 15; <see cref="GiProbes"/>' reflection camera's layout).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Camera
    {
        /// <summary>
        /// The eye and the camera's axes; the tangents and the depth's planes; the size (the reflections' divisor in z).
        /// </summary>
        public Vector4 Eye, Right, Up, Back, View, Sizes;
    }

    /// <summary>
    /// The camera of the surfaces. <paramref name="Up"/> is negated for Metal's top-down rows (the kernels rebuild rays from a pixel's row).
    /// </summary>
    public readonly record struct View(Vector3 Eye, Vector3 Right, Vector3 Up, Vector3 Back, Vector2 Tan, Vector2 Planes, int Width, int Height);

    #endregion

    #region Run

    /// <summary>
    /// The characters' light over <paramref name="depth"/> and <paramref name="surface"/> (rgb, alpha 1 on a character's pixel whose traced
    /// triangle holds light), or null without a probe update this frame. <paramref name="screenContact"/>: GTAO draws the contact between a
    /// character's pieces (<see cref="CharacterLightShaders.ContactStart"/>).
    /// </summary>
    public GpuTexture? GatherCharacters(GpuTexture depth, GpuTexture surface, in View v, bool screenContact)
    {
        if (probes.Scene.Top is null || !probes.UpdatedThisFrame) return null;

        Make();
        EnsureTarget(v.Width, v.Height);
        var constants = Upload(probes.LastConstants);
        var cmd = (MetalCommandList)ctx.BeginNative("gi character light");
        if (probes.Scene.People is { LightCounts.Slots: > 0 } people)
        {
            var resident = people.LightResident();
            Gather(cmd, people, constants, resident, screenContact);
            Expand(cmd, people, resident);
        }

        Pixels(cmd, depth, surface, constants, v);
        ctx.EndNative(cmd);
        return _light;
    }

    /// <summary>
    /// The due surfels' gather: the scene, the probes' constants and hit inputs, this frame's palettes and morphs and the jobs.
    /// </summary>
    void Gather(MetalCommandList cmd, MetalTracedCharacters people, (MTLBuffer Buffer, ulong Offset) constants, nint[] resident, bool screenContact)
    {
        var e = Scene(cmd, _gather, constants);
        var (bones, morphs) = people.Palettes;
        var (bonesBuffer, bonesOffset) = ctx.Buffer(bones);
        var (morphsBuffer, morphsOffset) = ctx.Buffer(morphs);
        e.SetBuffer(bonesBuffer, bonesOffset, 19);
        e.SetBuffer(morphsBuffer, morphsOffset, 20);
        var jobs = UploadSpan(people.GatherJobs);
        e.SetBuffer(jobs.Buffer, jobs.Offset, 21);

        float fill = CharacterLightShaders.FillFor(probes.InteriorEnabled, probes.InteriorGain);
        var push = new CharacterLightShaders.GatherPush
        {
            Jobs = (uint)people.GatherJobs.Length, Total = (uint)people.LightCounts.Slots, Fill = fill, Contact = screenContact ? 1u : 0u,
        };
        e.SetBytes((nint)(&push), (ulong)sizeof(CharacterLightShaders.GatherPush), MslTranslator.PushConstantBinding);
        cmd.UseResources(resident, resident.Length, MTLResourceUsage.Read | MTLResourceUsage.Write);
        var (x, y) = CharacterLightShaders.GatherGroups(people.LightCounts.Slots);
        cmd.Dispatch(x, y);
        cmd.EndCompute();
    }

    /// <summary>
    /// The gathered light spread over the parts' traced corners.
    /// </summary>
    void Expand(MetalCommandList cmd, MetalTracedCharacters people, nint[] resident)
    {
        cmd.BindPipeline(_expand.Pipeline);
        var e = cmd.ComputeEncoder();
        var jobs = UploadSpan(people.ExpandJobs);
        e.SetBuffer(jobs.Buffer, jobs.Offset, 0);
        int total = people.LightCounts.Corners;
        var push = new CharacterLightShaders.ExpandPush { Jobs = (uint)people.ExpandJobs.Length, Total = (uint)total };
        e.SetBytes((nint)(&push), (ulong)sizeof(CharacterLightShaders.ExpandPush), MslTranslator.PushConstantBinding);
        cmd.UseResources(resident, resident.Length, MTLResourceUsage.Read | MTLResourceUsage.Write);
        cmd.Dispatch((uint)((total + 63) / 64));
        cmd.EndCompute();
    }

    /// <summary>
    /// Each character pixel's light into <see cref="_light"/>, with the reflections' bindings.
    /// </summary>
    void Pixels(MetalCommandList cmd, GpuTexture depth, GpuTexture surface, (MTLBuffer Buffer, ulong Offset) constants, in View v)
    {
        var camera = Upload(new Camera
        {
            Eye = new Vector4(v.Eye, 0),
            Right = new Vector4(v.Right, 0),
            Up = new Vector4(v.Up, 0),
            Back = new Vector4(v.Back, 0),
            View = new Vector4(v.Tan, v.Planes.X, v.Planes.Y),
            Sizes = new Vector4(v.Width, v.Height, 0, 0),
        });
        Trace(cmd, _pixels, _light!, depth, surface, camera, constants);
        cmd.Dispatch((uint)((v.Width + 7) / 8), (uint)((v.Height + 7) / 8));
        cmd.EndCompute();
    }

    /// <summary>
    /// The reflections' rays over the marched hits in <paramref name="hit"/> (a texel a block of <paramref name="divisor"/> pixels): a hit replaces
    /// the march's, a miss proves the sky open past it. False without a probe update this frame (the march's hits stand).
    /// </summary>
    public bool Reflect(GpuTexture hit, GpuTexture depth, GpuTexture surface, in View v, int divisor)
    {
        if (probes.Scene.Top is null || !probes.UpdatedThisFrame) return false;

        _reflect = _reflect.Program is null ? Kernel((MetalShaders)ctx.Shaders, GiShaders.Reflect, "metal gi reflect") : _reflect;
        var camera = Upload(new Camera
        {
            Eye = new Vector4(v.Eye, 0),
            Right = new Vector4(v.Right, 0),
            Up = new Vector4(v.Up, 0),
            Back = new Vector4(v.Back, 0),
            View = new Vector4(v.Tan, v.Planes.X, v.Planes.Y),
            Sizes = new Vector4(v.Width, v.Height, divisor, 0),
        });
        var constants = Upload(probes.LastConstants);

        var cmd = (MetalCommandList)ctx.BeginNative("gi reflect");
        Trace(cmd, _reflect, hit, depth, surface, camera, constants);
        cmd.Dispatch((uint)((hit.Desc.Width + 7) / 8), (uint)((hit.Desc.Height + 7) / 8));
        cmd.EndCompute();
        ctx.EndNative(cmd);
        return true;
    }

    /// <summary>
    /// What the screen's ray kernels bind: the scene's, <paramref name="target"/>, the surfaces and depth, the camera.
    /// </summary>
    MTLComputeCommandEncoder Trace(MetalCommandList cmd, (MetalProgram Program, GpuComputePipeline Pipeline) kernel, GpuTexture target,
        GpuTexture depth, GpuTexture surface, (MTLBuffer Buffer, ulong Offset) camera, (MTLBuffer Buffer, ulong Offset) constants)
    {
        var e = Scene(cmd, kernel, constants);
        e.SetTexture(ctx.TextureAt(target), 2);
        Bind(e, kernel.Program, 13, surface);
        Bind(e, kernel.Program, 14, depth);
        e.SetBuffer(camera.Buffer, camera.Offset, 15);
        return e;
    }

    /// <summary>
    /// What every ray kernel binds: the scene, its records, the probes' constants and hit inputs, the bindless table and the scene's resources.
    /// </summary>
    MTLComputeCommandEncoder Scene(MetalCommandList cmd, (MetalProgram Program, GpuComputePipeline Pipeline) kernel,
        (MTLBuffer Buffer, ulong Offset) constants)
    {
        var scene = probes.Scene;
        var program = kernel.Program;
        cmd.BindPipeline(kernel.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetAccelerationStructure(scene.Top!.Value, 0);
        e.SetBuffer(scene.Records, 0, 1);
        e.SetBuffer(constants.Buffer, constants.Offset, 3);
        probes.BindHitInputs(e, program);
        cmd.BindBindlessTable(new GpuProgram(program.Info.Index, program.Info), Frame.NativeShaders.BindlessSet, GpuBindPoint.Compute);
        cmd.UseResources(scene.Resident, scene.Resident.Length);
        return e;
    }

    #endregion

    #region Setup

    /// <summary>
    /// The characters' light's three kernels (first use).
    /// </summary>
    void Make()
    {
        if (_gather.Program is not null) return;

        var shaders = (MetalShaders)ctx.Shaders;
        _gather = Kernel(shaders, CharacterLightShaders.Gather, "metal gi character surfels");
        _expand = Kernel(shaders, CharacterLightShaders.Expand, "metal gi character light spread");
        _pixels = Kernel(shaders, CharacterLightShaders.Pixels, "metal gi character light pixels");
    }

    /// <summary>
    /// A kernel and its pipeline.
    /// </summary>
    (MetalProgram, GpuComputePipeline) Kernel(MetalShaders shaders, string glsl, string name)
    {
        var program = shaders.ComputeDiscrete(glsl, name);
        return (shaders.Backend(program), ctx.Pipelines.Get(new ComputePipelineDesc(program, name)));
    }

    /// <summary>
    /// The light's target at <paramref name="width"/> x <paramref name="height"/>.
    /// </summary>
    void EnsureTarget(int width, int height)
    {
        if (_light is { } made && made.Desc.Width == width && made.Desc.Height == height) return;

        Release();
        _light = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, width, height, Use: TextureUse.Storage | TextureUse.Sampled,
            Name: "metal character light"));
    }

    /// <summary>
    /// A sampled texture at texture index <paramref name="binding"/> and its sampler at the program's slot.
    /// </summary>
    void Bind(MTLComputeCommandEncoder e, MetalProgram program, int binding, GpuTexture texture)
    {
        var (handle, sampler) = ctx.Sampled(new SampledTexture(_nearest, texture.View()));
        e.SetTexture(handle, (ulong)binding);
        int slot = program.SamplerSlot(binding);
        if (slot >= 0) e.SetSamplerState(sampler, (ulong)slot);
    }

    /// <summary>
    /// <paramref name="value"/> in the frame's constants ring: its buffer and offset.
    /// </summary>
    (MTLBuffer Buffer, ulong Offset) Upload<T>(in T value) where T : unmanaged
    {
        var slice = ctx.Frame.AllocateConstants((ulong)sizeof(T), 256);
        *(T*)slice.Pointer = value;
        return (ctx.BufferAt(slice.Handle), slice.Offset);
    }

    /// <summary>
    /// <paramref name="values"/> in the frame's constants ring: their buffer and offset.
    /// </summary>
    (MTLBuffer Buffer, ulong Offset) UploadSpan<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        var slice = ctx.Frame.AllocateConstants((ulong)(Math.Max(values.Length, 1) * sizeof(T)), 256);
        values.CopyTo(new Span<T>((void*)slice.Pointer, values.Length));
        return (ctx.BufferAt(slice.Handle), slice.Offset);
    }

    /// <summary>
    /// Releases the target (after the frames in flight).
    /// </summary>
    void Release()
    {
        if (_light is { } texture) ctx.DeferDelete(() => ctx.ReleaseTexture(texture));
        _light = null;
    }

    /// <summary>
    /// Releases the target.
    /// </summary>
    public void Dispose() => Release();

    #endregion
}
