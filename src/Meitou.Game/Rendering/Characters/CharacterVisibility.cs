using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The characters' visibility buffer in the main view (docs/character-renderer.md "Visibility buffer"): the colour pass split in two so each pixel a
/// character shows is shaded once. The id pass draws the characters as the colour pass does (its vertex program, its cut-outs, the scene's depth),
/// writing per pixel the instance row, the triangle, the shading rate and facing into a single RG32UI target; the resolve
/// (<see cref="CharacterVisibilityShaders"/>) then runs the colour pass's vertex program for the triangle's corners, computes analytical
/// perspective-correct barycentrics and screen-space derivatives, and runs the colour pass's shading once per pixel into the scene's colour targets.
/// Render thread only.
/// </summary>
sealed unsafe class CharacterVisibility : IDisposable
{
    #region Programs and targets

    /// <summary>
    /// The device: device addresses of the meshes, the programs and pipelines.
    /// </summary>
    readonly GpuContext _gpu;

    /// <summary>
    /// The resolve's frame set: the colour pass's four storage buffers, then the instance rows and the rows' meshes
    /// (<see cref="CharacterVisibilityShaders.RowsBinding"/>).
    /// </summary>
    readonly NativeFrame _frame;

    /// <summary>
    /// The colour pass's frame set, which the id programs are made with.
    /// </summary>
    readonly NativeFrame _colourFrame;

    /// <summary>
    /// The id pass's programs, without and with a shading rate attachment (made when first drawn).
    /// </summary>
    ReflectedProgram? _ids, _ratedIds;

    /// <summary>
    /// The resolve's programs by lighting mode (<see cref="LightingMode"/>), compiled on first use.
    /// </summary>
    readonly Dictionary<LightingMode, GpuProgram> _resolves = [];

    /// <summary>
    /// The resolve's pipelines by lighting mode and the scene's attachment formats.
    /// </summary>
    readonly Dictionary<(LightingMode, AttachmentFormats), GpuPipeline> _pipelines = [];

    /// <summary>
    /// The id pass's own rendering, over the id targets and the scene's depth.
    /// </summary>
    readonly SceneHost _host;

    /// <summary>
    /// The id target (RG32UI: the row + 1, and the primitive, rate and facing) at the render size.
    /// </summary>
    GpuTexture? _idTarget;

    /// <summary>
    /// The id target's bindless index.
    /// </summary>
    uint _idIndex;

    /// <summary>
    /// Whether the device has what the visibility buffer needs: Vulkan with the meshes read by address, <c>gl_PrimitiveID</c> in a fragment program,
    /// and no late-depth workaround for discards.
    /// </summary>
    public static bool Supported(IGpuContext gpu) =>
        gpu is GpuContext { HasRayQuery: true, Device.HasGeometryShader: true }
        && !gpu.Shaders.DiscardNeedsLateDepth;

    /// <summary>
    /// Whether the device is lost drawing through the visibility buffer, so only <c>MEITOU_CHARACTER_VISIBILITY=1</c> turns it on there: Intel's
    /// (**Observed**, VlcekM/MeitouClient#1973: an Arc B580 lost in the id pass or the resolve once a crowd turned the buffer on, never with it off).
    /// </summary>
    public static bool LosesDevice(IGpuContext gpu) => gpu is GpuContext { Device.IsIntel: true };

    /// <summary>
    /// Shared GPU texture mip feedback buffer bound at set 2 during resolve (null when disabled).
    /// </summary>
    readonly TextureFeedback? _feedback;

    /// <summary>
    /// Compiles the resolve (the id programs follow when first drawn).
    /// </summary>
    public CharacterVisibility(GpuContext gpu, NativeFrame colourFrame, TextureFeedback? feedback = null)
    {
        _gpu = gpu;
        _colourFrame = colourFrame;
        _feedback = feedback is { Enabled: true } ? feedback : null;
        _frame = new NativeFrame(gpu, extraStorage: 7);
        LightingMode lighting = LeanLighting.ModeFor(usesWetWorld: false);
        _resolves[lighting] = MakeResolve(lighting);
        _host = new SceneHost(gpu);
    }

    /// <summary>
    /// Compiles the resolve program for <paramref name="lighting"/>.
    /// </summary>
    GpuProgram MakeResolve(LightingMode lighting)
    {
        string fragment = Gi.GiResolveShaders.WithAlbedo(CharacterVisibilityShaders.ResolveFragment(lighting), inShader: true);
        if (_feedback is not null) fragment = TextureFeedback.EnableShader(fragment, earlyDepth: false);
        string name = "characters resolve" + LeanLighting.Suffix(lighting);
        return _feedback is not null
            ? _frame.Program(CharacterVisibilityShaders.ResolveVertex(), fragment, name, _feedback.SetLayout)
            : _frame.Program(CharacterVisibilityShaders.ResolveVertex(), fragment, name);
    }

    /// <summary>
    /// The id pass's program for a rendering with (<paramref name="rated"/>) or without a shading rate attachment.
    /// </summary>
    public ReflectedProgram Ids(bool rated)
    {
        ref var p = ref rated ? ref _ratedIds : ref _ids;
        return p ??= new ReflectedProgram(_gpu, _colourFrame, CharacterShaders.IdVertex(), CharacterVisibilityShaders.IdFragment(rated),
            rated ? "characters ids rated" : "characters ids", CharacterShaders.InstanceLocation);
    }

    /// <summary>
    /// Opens the id pass over this frame's id targets and <paramref name="post"/>'s depth, with the scene's shading rate (its coarse fragments cut
    /// and discard as the colour pass's would), the targets cleared.
    /// </summary>
    public void Open(IWorldPostChain post, int stage)
    {
        var scene = post.SceneTargets;
        if (_idTarget is null || _idTarget.Desc.Width != scene.Width || _idTarget.Desc.Height != scene.Height) MakeTargets(scene.Width, scene.Height);

        var targets = post.WithShadingRate(PassTargets.Of(_idTarget, post.SceneDepth));
        _host.Open(stage, targets, new ClearColour(0, 0, 0, 0));
    }

    /// <summary>
    /// Ends the id pass (its draws run).
    /// </summary>
    public void Close() => _host.Close();

    /// <summary>
    /// The id target at <paramref name="width"/> x <paramref name="height"/>, the old one released after the frames in flight.
    /// </summary>
    void MakeTargets(int width, int height)
    {
        FreeTargets();
        using var batch = _gpu.Uploads.Begin();
        var use = TextureUse.Sampled | TextureUse.ColourTarget;
        _idTarget = batch.Create(new TextureDesc(InternalFormat.Rg32Ui, width, height, Use: use, Name: "characters visibility ids")
        {
            // The post chain's motion pass reads it last (DrawMotion).
            Transient = new TransientLifetime(TransientPhase.Characters, TransientPhase.PostUpscale),
        });
        _idIndex = _gpu.Bindless.Register(BindlessKind.UintTexture2D, Sampled(_idTarget));
    }

    /// <summary>
    /// A target read texel by texel.
    /// </summary>
    SampledTexture Sampled(GpuTexture t) =>
        new(_gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false, 1, false, 0)), t.View());

    /// <summary>
    /// Releases the id target and its bindless entry.
    /// </summary>
    void FreeTargets()
    {
        if (_idTarget is null) return;

        _gpu.Bindless.Free(BindlessKind.UintTexture2D, _idIndex);
        _idTarget.Dispose();
        _idTarget = null;
    }

    /// <summary>
    /// The programs and targets go.
    /// </summary>
    public void Dispose()
    {
        FreeTargets();
        _ids?.Dispose();
        _ratedIds?.Dispose();
        foreach (var resolve in _resolves.Values) _gpu.Shaders.Dispose(resolve);
        if (_motion is { } motion) _gpu.Shaders.Dispose(motion);
        _frame.Dispose();
    }

    #endregion

    #region Resolve

    /// <summary>
    /// The push block of the programs that read the ids: the colour pass's, then the target's bindless index.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct ResolvePush
    {
        /// <summary>
        /// The colour pass's push block.
        /// </summary>
        public CharacterPush Colour;

        /// <summary>
        /// The id target's bindless index.
        /// </summary>
        public uint Ids;
    }

    /// <summary>
    /// The id pass's view, as the colour pass would have drawn with it.
    /// </summary>
    ViewConstants _view;

    /// <summary>
    /// The resolve's storage buffers: the colour pass's five, the instance rows and the rows' meshes.
    /// </summary>
    readonly GpuBufferBinding[] _storage = new GpuBufferBinding[7];

    /// <summary>
    /// The resolve's push block.
    /// </summary>
    ResolvePush _push;

    /// <summary>
    /// An id pass was drawn this frame and waits for <see cref="Resolve"/>.
    /// </summary>
    bool _pending;

    /// <summary>
    /// What the id pass just recorded, for <see cref="Resolve"/>: its <paramref name="view"/> and push block, the colour pass's four storage buffers
    /// (<paramref name="colour"/>), the view's instance rows and its batches, whose meshes each row is given.
    /// </summary>
    public void Keep(in ViewConstants view, in CharacterPush push, ReadOnlySpan<GpuBufferBinding> colour, Transient rows,
        List<CharacterRenderer.Batch> batches)
    {
        int count = 0;
        foreach (var b in batches) count = Math.Max(count, b.Offset + b.Count);

        colour.CopyTo(_storage);
        _storage[5] = new GpuBufferBinding(rows.Handle, rows.Offset, (ulong)Math.Max(count, 1) * CharInstance.Size);
        _storage[6] = Meshes(batches, count);
        _view = view;
        _push = new ResolvePush { Colour = push, Ids = _idIndex };
        _pending = count > 0;
        _keptFrame = _gpu.Frame.Number;
    }

    /// <summary>
    /// Each row's mesh in this frame's constants: the part's vertices and the level's first index, by device address.
    /// </summary>
    GpuBufferBinding Meshes(List<CharacterRenderer.Batch> batches, int count)
    {
        // 256-byte aligned: bound as a storage buffer (minStorageBufferOffsetAlignment is at most 256 in Vulkan).
        var table = _gpu.Frame.AllocateConstants((ulong)Math.Max(count, 1) * 16, 256);
        var meshes = (ulong*)table.Pointer;
        var device = _gpu.Device;
        foreach (var b in batches)
        {
            ulong vertices = device.Address(b.Part.Vertices.Handle);
            ulong indices = device.Address(b.Part.Indices.Handle) + (ulong)b.Part.Offset[b.Level] * 4;
            for (int r = b.Offset; r < b.Offset + b.Count; r++)
            {
                meshes[2 * r] = vertices;
                meshes[2 * r + 1] = indices;
            }
        }

        return table.Binding;
    }

    /// <summary>
    /// Shades the pixels the id pass kept: one triangle over <paramref name="scene"/>'s colour targets (no depth), outside any pass. Nothing when no
    /// id pass waits.
    /// </summary>
    public void Resolve(PassTargets scene)
    {
        if (!_pending) return;

        _pending = false;
        LightingMode lighting = LeanLighting.ModeFor(usesWetWorld: false);
        if (!_resolves.TryGetValue(lighting, out var resolve)) _resolves[lighting] = resolve = MakeResolve(lighting);

        var targets = scene with { Depth = default, Formats = scene.Formats with { Depth = InternalFormat.None } };
        var state = DrawState.SceneDepth(targets.Formats, DrawState.Rgba) with { DepthTest = false, DepthWrite = false, Cull = CullMode.None };
        if (!_pipelines.TryGetValue((lighting, targets.Formats), out var pipeline))
        {
            var desc = state.Pipeline(resolve, new VertexLayout(), PrimitiveType.Triangles, targets.Formats, resolve.Name);
            _pipelines[(lighting, targets.Formats)] = pipeline = _gpu.Pipelines.Get(desc);
        }

        var binding = _frame.Prepare(in _view, _storage);
        var cmd = _gpu.BeginNative("characters resolve");
        cmd.Order();   // the id pass wrote the targets
        cmd.BeginRendering(targets.Rendering);
        if (_feedback is not null) cmd.BindSets(resolve, 2, [_feedback.Set], []);
        Cover(cmd, targets, state, resolve, pipeline, in binding, in _push);
        cmd.EndRendering();
        cmd.Order();
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// One triangle over the whole of <paramref name="targets"/> with a program that reads the ids.
    /// </summary>
    static void Cover(IGpuCommandList cmd, PassTargets targets, DrawState state, GpuProgram program, GpuPipeline pipeline, in FrameBinding frame,
        in ResolvePush push)
    {
        state.Record(cmd, targets);
        cmd.BindPipeline(pipeline);
        NativeFrame.Record(cmd, program, in frame);
        cmd.PushConstants(program, GpuStage.Vertex | GpuStage.Fragment, in push);
        cmd.SetViewport(new PixelViewport(0, 0, targets.Width, targets.Height));
        cmd.SetScissor(new PixelRect(0, 0, (uint)targets.Width, (uint)targets.Height));
        cmd.Draw(3, 1);
    }

    #endregion

    #region Motion

    /// <summary>
    /// The motion's program (<see cref="CharacterVisibilityShaders.MotionFragment"/>), made when first drawn.
    /// </summary>
    GpuProgram? _motion;

    /// <summary>
    /// The frame whose ids the target holds (-1: none yet).
    /// </summary>
    long _keptFrame = -1;

    /// <summary>
    /// The motion's jobs, each returned after recording.
    /// </summary>
    readonly JobPool<MotionJob> _motionJobs = new();

    /// <summary>
    /// Whether the ids are this frame's main view from <paramref name="eye"/>, so its motion can be read from them.
    /// </summary>
    public bool Holds(Vector3 eye) => _keptFrame == _gpu.Frame.Number && _view.Eye == eye;

    /// <summary>
    /// The motion of the characters the ids show, into the open pass over the motion target, in place of drawing them again: <paramref name="view"/>
    /// is the motion view for positions relative to its eye, <paramref name="depth"/> the scene depth's bindless index. The rows carry last frame's
    /// matrices (<c>CharacterRenderer.WithPrevious</c>).
    /// </summary>
    public void DrawMotion(in ViewConstants view, uint depth)
    {
        var program = _motion ??= _frame.Program(CharacterVisibilityShaders.ResolveVertex(), CharacterVisibilityShaders.MotionFragment(),
            "characters motion ids");
        var targets = _gpu.CurrentTargets();
        var state = _gpu.CurrentState() with { Cull = CullMode.None };
        var desc = state.Pipeline(program, new VertexLayout(), PrimitiveType.Triangles, targets.Formats, program.Name);

        var job = _motionJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Pipeline) = (this, targets, state, program, _gpu.Pipelines.Get(desc));
        job.Frame = _frame.Prepare(in view, _storage);
        job.Push = _push with { Colour = _push.Colour with { DepthIndex = depth } };
        _gpu.Record("characters motion", job);
    }

    /// <summary>
    /// The motion's one draw, as prepared by <see cref="DrawMotion"/>.
    /// </summary>
    sealed class MotionJob : RecordJob
    {
        /// <summary>
        /// The visibility buffer whose pool the job returns to.
        /// </summary>
        public CharacterVisibility Owner = null!;

        /// <summary>
        /// The motion target.
        /// </summary>
        public PassTargets Targets = null!;

        /// <summary>
        /// The motion pass's state (red and green written, no depth).
        /// </summary>
        public DrawState State = null!;

        /// <summary>
        /// The motion's program.
        /// </summary>
        public GpuProgram Program;

        /// <summary>
        /// The program's pipeline for the pass.
        /// </summary>
        public GpuPipeline Pipeline;

        /// <summary>
        /// The frame's sets: the motion view and the id pass's storage buffers.
        /// </summary>
        public FrameBinding Frame;

        /// <summary>
        /// The id pass's push block with the scene depth's index.
        /// </summary>
        public ResolvePush Push;

        /// <inheritdoc/>
        public override void Record(IGpuCommandList cmd) => Cover(cmd, Targets, State, Program, Pipeline, in Frame, in Push);

        /// <inheritdoc/>
        public override void Release() => Owner._motionJobs.Return(this);
    }

    #endregion
}
