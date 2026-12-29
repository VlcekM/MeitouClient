using System.Diagnostics;
using Meitou.Game.Rendering.Gpu;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// The pipelines by description, on Metal (docs/resource-layer.md): the description is the identity, and the
/// backend's object is an <c>MTLRenderPipelineState</c> made on first use. What is dynamic state on Vulkan
/// (viewport, scissor, cull, winding, depth test/write/compare, depth bias, fill mode) is the encoder's on
/// Metal; what is fixed state is the pipeline's: blend, colour mask, alpha to coverage, depth clamp, samples.
/// Compute pipelines are <c>MTLComputePipelineState</c>s, cached by the same description.
/// </summary>
public sealed class MetalPipelines : IGpuPipelines
{
    /// <summary>
    /// The device the pipeline states are made on.
    /// </summary>
    readonly MTLDevice _device;
    /// <summary>
    /// The programs the pipelines' functions come from.
    /// </summary>
    readonly MetalShaders _shaders;
    /// <summary>
    /// The made render pipeline states, by description.
    /// </summary>
    readonly Dictionary<GraphicsPipelineDesc, MTLRenderPipelineState> _graphics = [];
    /// <summary>
    /// The made compute pipeline states, by description.
    /// </summary>
    readonly Dictionary<ComputePipelineDesc, MTLComputePipelineState> _computes = [];
    /// <summary>
    /// The render pipeline states with a shadow caster's bias-free fragment stage (<see cref="MetalProgram.BiasFreeFragment"/>), by description;
    /// made on first use in a bias-free pass.
    /// </summary>
    readonly Dictionary<GraphicsPipelineDesc, MTLRenderPipelineState> _biasFree = [];
    /// <summary>
    /// Guards <see cref="_graphics"/>, <see cref="_computes"/> and <see cref="_biasFree"/>; released while Metal compiles a pipeline state so
    /// <see cref="Prepare"/> can build states in parallel.
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// Backing counter for <see cref="LatePipelines"/>.
    /// </summary>
    int _latePipelines;

    /// <summary>
    /// The render pipeline states built lazily on first draw rather than pre-warmed by <see cref="Prepare"/> (the play benchmark's
    /// <c>late_pipelines</c> is a frame's increase).
    /// </summary>
    public int LatePipelines => Volatile.Read(ref _latePipelines);

    /// <summary>
    /// <c>MEITOU_METAL_TRACE</c>: every pipeline state built and every library compiled (<see cref="MetalStage"/>) is logged with the time Metal took,
    /// so a hitch in a frame names its shader.
    /// </summary>
    internal static readonly bool Trace = Environment.GetEnvironmentVariable("MEITOU_METAL_TRACE") is "1" or "true";

    /// <summary>
    /// An empty cache on <paramref name="device"/> over <paramref name="shaders"/>.
    /// </summary>
    public MetalPipelines(MTLDevice device, MetalShaders shaders)
    {
        this._device = device;
        this._shaders = shaders;
    }

    /// <summary>
    /// The backend's object of a pipeline handle.
    /// </summary>
    internal MTLRenderPipelineState Backend(in GpuPipeline pipeline)
    {
        lock (_gate) return _graphics[pipeline.Desc];
    }

    /// <summary>
    /// The backend's object of a pipeline handle in a pass whose casters draw with no bias (<paramref name="casterBiasFree"/>,
    /// <see cref="DrawState.CasterBiasFree"/>): a caster program's state without the bias's depth write, so Apple's early depth test and
    /// hidden-surface removal stay on; any other program's (and every program's elsewhere) as made.
    /// </summary>
    internal MTLRenderPipelineState Backend(in GpuPipeline pipeline, bool casterBiasFree)
    {
        if (!casterBiasFree)
        {
            lock (_gate) return _graphics[pipeline.Desc];
        }

        MTLRenderPipelineState fallback;
        lock (_gate)
        {
            if (_biasFree.TryGetValue(pipeline.Desc, out var made)) return made;
            fallback = _graphics[pipeline.Desc];
        }

        var program = _shaders.Backend(pipeline.Desc.Program);
        var state = program.BiasFreeFragment is null ? fallback : Make(pipeline.Desc, program.BiasFreeFragmentFunction);
        lock (_gate)
        {
            if (_biasFree.TryGetValue(pipeline.Desc, out var existing))
            {
                if (program.BiasFreeFragment is not null) state.Dispose();
                return existing;
            }
            return _biasFree[pipeline.Desc] = state;
        }
    }

    /// <summary>
    /// The backend's object of a compute pipeline handle.
    /// </summary>
    internal MTLComputePipelineState Backend(in GpuComputePipeline pipeline)
    {
        lock (_gate) return _computes[pipeline.Desc];
    }

    /// <summary>
    /// The render pipeline for <paramref name="desc"/>, its state made on first use (blend, colour mask, attachments, vertex inputs); throws when
    /// Metal rejects it.
    /// </summary>
    public GpuPipeline Get(in GraphicsPipelineDesc desc)
    {
        lock (_gate)
            if (_graphics.ContainsKey(desc)) return new GpuPipeline(desc);

        var state = Make(desc, _shaders.Backend(desc.Program).FragmentFunction);
        lock (_gate)
        {
            if (!_graphics.TryAdd(desc, state)) state.Dispose();
        }
        return new GpuPipeline(desc);
    }

    /// <summary>
    /// Pre-compiles any uncached graphics and compute pipeline states in parallel on worker threads ahead of Frame 0, without incrementing
    /// <see cref="LatePipelines"/>.
    /// </summary>
    internal void Prepare(IReadOnlyList<GraphicsPipelineDesc> graphics, IReadOnlyList<ComputePipelineDesc> computes,
        Action<int, int>? progress = null)
    {
        var coldGraphics = new List<GraphicsPipelineDesc>(graphics.Count);
        var coldComputes = new List<ComputePipelineDesc>(computes.Count);
        var seenGraphics = new HashSet<GraphicsPipelineDesc>();
        var seenComputes = new HashSet<ComputePipelineDesc>();

        lock (_gate)
        {
            for (int i = 0; i < graphics.Count; i++)
                if (seenGraphics.Add(graphics[i]) && !_graphics.ContainsKey(graphics[i])) coldGraphics.Add(graphics[i]);
            for (int i = 0; i < computes.Count; i++)
                if (seenComputes.Add(computes[i]) && !_computes.ContainsKey(computes[i])) coldComputes.Add(computes[i]);
        }

        int total = coldGraphics.Count + coldComputes.Count;
        if (total == 0) return;

        int done = 0;
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6) };
        Parallel.For(0, total, opts, i =>
        {
            using var pool = new NSAutoreleasePool();
            if (i < coldGraphics.Count)
            {
                var desc = coldGraphics[i];
                var state = Make(desc, _shaders.Backend(desc.Program).FragmentFunction, countAsLate: false);
                lock (_gate)
                    if (!_graphics.TryAdd(desc, state)) state.Dispose();
            }
            else
            {
                var desc = coldComputes[i - coldGraphics.Count];
                var state = MakeCompute(desc);
                lock (_gate)
                    if (!_computes.TryAdd(desc, state)) state.Dispose();
            }

            progress?.Invoke(Interlocked.Increment(ref done), total);
        });
    }

    /// <summary>
    /// A render pipeline state for <paramref name="desc"/> with <paramref name="fragment"/> as its fragment stage; throws when Metal rejects it.
    /// </summary>
    MTLRenderPipelineState Make(in GraphicsPipelineDesc desc, MTLFunction fragment, bool countAsLate = true)
    {
        var program = _shaders.Backend(desc.Program);
        var d = new MTLRenderPipelineDescriptor(new ObjectiveCClass(ObjectiveC.objc_getClass("MTLRenderPipelineDescriptor")).AllocInit());
        d.VertexFunction = program.VertexFunction;
        d.FragmentFunction = fragment;
        d.Label = (NSString)$"{desc.Program.Name} | {desc.Name}";   // the pipeline's name in a GPU trace
        d.RasterSampleCount = (ulong)Math.Max(1, desc.Targets.Samples);
        d.IsAlphaToCoverageEnabled = desc.AlphaToCoverage;

        // A depth-only pass (the shadow casters) has no colour attachment at slot 0.
        if (desc.Targets.Colour != InternalFormat.None)
        {
            var attachment = d.ColorAttachments.Object(0);
            attachment.PixelFormat = MetalConventions.Pixel(desc.Targets.Colour);
            attachment.IsBlendingEnabled = desc.Blend.Enable;
            attachment.SourceRGBBlendFactor = MetalConventions.BlendFactor(desc.Blend.Src);
            attachment.SourceAlphaBlendFactor = MetalConventions.BlendFactor(desc.Blend.AlphaSrc ?? desc.Blend.Src);
            attachment.DestinationRGBBlendFactor = MetalConventions.BlendFactor(desc.Blend.Dst);
            attachment.DestinationAlphaBlendFactor = MetalConventions.BlendFactor(desc.Blend.AlphaDst ?? desc.Blend.Dst);
            attachment.RgbBlendOperation = MetalConventions.BlendOp(desc.Blend.ColourOp);
            attachment.AlphaBlendOperation = MetalConventions.BlendOp(desc.Blend.AlphaOp);
            attachment.WriteMask = WithChannel(desc.ColourMask.HasFlag(ColorMask.R), attachment.WriteMask, MTLColorWriteMask.Red);
            attachment.WriteMask = WithChannel(desc.ColourMask.HasFlag(ColorMask.G), attachment.WriteMask, MTLColorWriteMask.Green);
            attachment.WriteMask = WithChannel(desc.ColourMask.HasFlag(ColorMask.B), attachment.WriteMask, MTLColorWriteMask.Blue);
            attachment.WriteMask = WithChannel(desc.ColourMask.HasFlag(ColorMask.A), attachment.WriteMask, MTLColorWriteMask.Alpha);
            d.ColorAttachments.SetObject(attachment, 0);
        }
        if (desc.Targets.Extra != InternalFormat.None)
        {
            var extra = d.ColorAttachments.Object(1);
            extra.PixelFormat = MetalConventions.Pixel(desc.Targets.Extra);
            extra.WriteMask = MTLColorWriteMask.All;
            d.ColorAttachments.SetObject(extra, 1);
        }

        if (desc.Targets.Extra2 != InternalFormat.None)
        {
            var extra2 = d.ColorAttachments.Object(2);
            extra2.PixelFormat = MetalConventions.Pixel(desc.Targets.Extra2);
            extra2.WriteMask = MTLColorWriteMask.All;
            d.ColorAttachments.SetObject(extra2, 2);
        }

        // As Vulkan's (Pipelines.Create): only a program that writes the lamps' light apart may touch what is there.
        bool writesLamps = program.Info.FragmentReflection?.Outputs.Any(o => o.Location == 3) == true;
        if (desc.Targets.Extra3 != InternalFormat.None)
        {
            var extra3 = d.ColorAttachments.Object(3);
            extra3.PixelFormat = MetalConventions.Pixel(desc.Targets.Extra3);
            extra3.WriteMask = writesLamps ? MTLColorWriteMask.All : MTLColorWriteMask.None;
            d.ColorAttachments.SetObject(extra3, 3);
        }

        if (desc.Targets.Depth != InternalFormat.None) d.DepthAttachmentPixelFormat = MetalConventions.Pixel(desc.Targets.Depth);
        if (desc.Vertex.Inputs.Length > 0) d.VertexDescriptor = VertexDescriptor(desc.Vertex);
        NSError error = default;
        long started = Stopwatch.GetTimestamp();
        var state = _device.NewRenderPipelineState(d, ref error);
        if (error.NativePtr != IntPtr.Zero)
            throw new InvalidOperationException($"{desc.Program.Name}: the pipeline '{desc.Name}' failed: {error.LocalizedDescription}");
        int built = countAsLate ? Interlocked.Increment(ref _latePipelines) : 0;
        if (Trace)
        {
            string tag = countAsLate ? $"#{built}" : "(prewarm)";
            Console.WriteLine($"metal     pipeline {tag} {desc.Program.Name} '{desc.Name}' built in " +
                $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
        }
        return state;
    }

    /// <summary>
    /// <paramref name="mask"/> with <paramref name="channel"/> written when <paramref name="on"/>, masked off otherwise.
    /// </summary>
    static MTLColorWriteMask WithChannel(bool on, MTLColorWriteMask mask, MTLColorWriteMask channel) => on ? mask | channel : mask & ~channel;

    /// <summary>
    /// The compute pipeline for <paramref name="desc"/>, its state made on first use; throws when the program is not a compute program or Metal
    /// rejects it.
    /// </summary>
    public GpuComputePipeline Get(in ComputePipelineDesc desc)
    {
        lock (_gate)
            if (_computes.ContainsKey(desc)) return new GpuComputePipeline(desc);

        var state = MakeCompute(desc);
        lock (_gate)
        {
            if (!_computes.TryAdd(desc, state)) state.Dispose();
        }
        return new GpuComputePipeline(desc);
    }

    /// <summary>
    /// Builds one compute pipeline state for <paramref name="desc"/>.
    /// </summary>
    MTLComputePipelineState MakeCompute(in ComputePipelineDesc desc)
    {
        var program = _shaders.Backend(desc.Program);
        if (!program.IsCompute) throw new InvalidOperationException($"{desc.Program.Name}: not a compute program");
        NSError error = default;
        var state = _device.NewComputePipelineState(program.ComputeFunction, ref error);
        if (error.NativePtr != IntPtr.Zero)
            throw new InvalidOperationException($"{desc.Program.Name}: the compute pipeline '{desc.Name}' failed: {error.LocalizedDescription}");
        return state;
    }

    /// <summary>
    /// Drops a program's cached pipelines (the program is going away).
    /// </summary>
    public void Forget(GpuProgram program)
    {
        lock (_gate)
        {
            foreach (var (desc, _) in _graphics.ToArray())
                if (desc.Program.Index == program.Index) _graphics.Remove(desc);
            foreach (var (desc, _) in _biasFree.ToArray())
                if (desc.Program.Index == program.Index) _biasFree.Remove(desc);
            foreach (var (desc, _) in _computes.ToArray())
                if (desc.Program.Index == program.Index) _computes.Remove(desc);
        }
    }

    /// <summary>
    /// The pipeline's depth clip mode is the encoder's on Metal (dynamic per draw, like the depth test): set when the pipeline binds.
    /// </summary>
    internal void BindDepthClipMode(MTLRenderCommandEncoder encoder, bool depthClamp) =>
        encoder.SetDepthClipMode(depthClamp ? MTLDepthClipMode.Clamp : MTLDepthClipMode.Clip);

    /// <summary>
    /// The vertex inputs of a pipeline: each location its own binding (binding = location, as VkGl), stride and step per binding.
    /// </summary>
    static MTLVertexDescriptor VertexDescriptor(VertexLayout vertex)
    {
        var descriptor = new MTLVertexDescriptor();
        foreach (var input in vertex.Inputs)
        {
            var attribute = descriptor.Attributes.Object(input.Location);
            attribute.Format = MetalConventions.VertexFormat(input.Format);
            attribute.Offset = 0;
            attribute.BufferIndex = input.Location;
            descriptor.Attributes.SetObject(attribute, input.Location);
            var layout = descriptor.Layouts.Object(input.Location);
            layout.Stride = input.Stride;
            layout.StepFunction = input.PerInstance ? MTLVertexStepFunction.PerInstance : MTLVertexStepFunction.PerVertex;
            descriptor.Layouts.SetObject(layout, input.Location);
        }
        return descriptor;
    }
}
