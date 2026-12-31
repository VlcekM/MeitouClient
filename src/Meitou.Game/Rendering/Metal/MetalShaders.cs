using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using Silk.NET.SPIRV;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// The MSL of one stage's descriptor set as a Metal argument buffer: one struct per set, its members in
/// declaration order (a member's <c>[[id(N)]]</c> names its binding, the position is its entry).
/// </summary>
internal sealed class MetalSetLayout
{
    /// <summary>
    /// The member ids of each set's struct, by set number, in declaration order.
    /// </summary>
    readonly Dictionary<uint, uint[]> _members = [];

    /// <summary>
    /// The set structs (<c>spvDescriptorSetBuffer</c>N) of a stage's MSL and their members' <c>[[id]]</c>s.
    /// </summary>
    public static MetalSetLayout Parse(string msl)
    {
        var layout = new MetalSetLayout();
        foreach (Match set in Regex.Matches(msl, @"struct\s+spvDescriptorSetBuffer(?<set>\d+)\s*\{(?<body>[^}]*)\}"))
        {
            layout._members[uint.Parse(set.Groups["set"].Value)] =
            [
                .. Regex.Matches(set.Groups["body"].Value, @"\[\[id\((?<id>\d+)\)\]\]").Select(m => uint.Parse(m.Groups["id"].Value)),
            ];
        }

        return layout;
    }

    /// <summary>
    /// The empty layout (a graphics program has no compute structs).
    /// </summary>
    public static readonly MetalSetLayout Empty = new();

    /// <summary>
    /// The set's member ids in declaration order (empty when the stage does not read the set).
    /// </summary>
    public uint[] Members(uint set) => _members.TryGetValue(set, out var ids) ? ids : [];

    public override string ToString() => string.Join("; ", _members.OrderBy(m => m.Key).Select(m => $"{m.Key}: [{string.Join(",", m.Value)}]"));
}

/// <summary>
/// The backend's own artifacts of a program (the twin of <c>VulkanProgram</c>): the MSL libraries and
/// functions. The engine's compile result (<see cref="ProgramInfo"/>) lives on the handle.
/// </summary>
internal sealed class MetalProgram : IDisposable
{
    /// <summary>
    /// The graphics stages and the compute stage; null for the stages the program does not have.
    /// </summary>
    readonly MetalStage? _vertex, _fragment, _compute;

    /// <summary>
    /// A graphics program: the two stages (compiling in the background) and their MSL, with the table and set layouts read from the MSL.
    /// </summary>
    public MetalProgram(ProgramInfo info, MetalStage vertex, string vertexMsl, MetalStage fragment, string fragmentMsl, bool argumentBuffers)
        : this(info, vertex, vertexMsl, MetalTableLayout.Parse(vertexMsl), MetalSetLayout.Parse(vertexMsl),
            fragment, fragmentMsl, MetalTableLayout.Parse(fragmentMsl), MetalSetLayout.Parse(fragmentMsl), argumentBuffers)
    {
    }

    /// <summary>
    /// A graphics program whose MSL table and set layouts were already parsed (e.g. during parallel loading pre-warm).
    /// </summary>
    public MetalProgram(ProgramInfo info, MetalStage vertex, string vertexMsl, MetalTableLayout vertexTable, MetalSetLayout vertexSets,
        MetalStage fragment, string fragmentMsl, MetalTableLayout fragmentTable, MetalSetLayout fragmentSets, bool argumentBuffers)
    {
        ArgumentBuffers = argumentBuffers;
        Info = info;
        (_vertex, VertexMsl, VertexTable, VertexSets) = (vertex, vertexMsl, vertexTable, vertexSets);
        (_fragment, FragmentMsl, FragmentTable, FragmentSets) = (fragment, fragmentMsl, fragmentTable, fragmentSets);
    }

    /// <summary>
    /// A compute program: one entry point (compiling in the background), its set structs and the threadgroup size the MSL was compiled with.
    /// </summary>
    public MetalProgram(ProgramInfo info, MetalStage compute, string computeMsl, (uint X, uint Y, uint Z) threads)
    {
        ArgumentBuffers = true;
        Info = info;
        (_compute, ComputeMsl, Threads) = (compute, computeMsl, threads);
        ComputeTable = MetalTableLayout.Parse(computeMsl);
        ComputeSets = MetalSetLayout.Parse(computeMsl);
    }

    /// <summary>
    /// The engine's compile result.
    /// </summary>
    public ProgramInfo Info { get; }
    // A compute program has no graphics stage (the handles stay default); the graphics constructor fills them.
    /// <summary>
    /// The vertex stage's entry point (waits for its compile; throws its error).
    /// </summary>
    public MTLFunction VertexFunction => _vertex?.Function ?? default;
    /// <summary>
    /// The vertex stage's MSL (diagnostics: what SPIR-V became).
    /// </summary>
    public string VertexMsl { get; } = "";
    /// <summary>
    /// The fragment stage's entry point (waits for its compile; throws its error).
    /// </summary>
    public MTLFunction FragmentFunction => _fragment?.Function ?? default;
    /// <summary>
    /// The fragment stage's MSL (diagnostics: what SPIR-V became).
    /// </summary>
    public string FragmentMsl { get; } = "";
    /// <summary>
    /// The stage's argument buffer layout (empty for a stage that does not read the table).
    /// </summary>
    public MetalTableLayout VertexTable { get; } = MetalTableLayout.Empty;
    /// <summary>
    /// The fragment stage's argument buffer layout (empty when it does not read the table).
    /// </summary>
    public MetalTableLayout FragmentTable { get; } = MetalTableLayout.Empty;
    /// <summary>
    /// The stage's descriptor-set member ids, in declaration order (Metal lays a struct's members out by
    /// declaration, not by their <c>[[id]]</c>: the position is what the runtime writes).
    /// </summary>
    public MetalSetLayout VertexSets { get; } = MetalSetLayout.Empty;
    /// <summary>
    /// The fragment stage's descriptor-set member ids, in declaration order.
    /// </summary>
    public MetalSetLayout FragmentSets { get; } = MetalSetLayout.Empty;
    /// <summary>
    /// Whether the program's descriptor sets are Metal argument buffers (every native program with the bindless table).
    /// </summary>
    public bool ArgumentBuffers { get; }
    /// <summary>
    /// The compute stage's entry point (default for a graphics program; waits for its compile and throws its error).
    /// </summary>
    public MTLFunction ComputeFunction => _compute?.Function ?? default;
    /// <summary>
    /// The compute stage's MSL (diagnostics).
    /// </summary>
    public string ComputeMsl { get; } = "";
    /// <summary>
    /// The threadgroup size the MSL declares (the GLSL's <c>local_size_x/y/z</c>), for a dispatch.
    /// </summary>
    public (uint X, uint Y, uint Z) Threads { get; }

    /// <summary>
    /// A discrete-set compute program's sampler index per binding (<see cref="MslTranslator.DenseSamplers"/>; empty for the others).
    /// </summary>
    public int[] SamplerSlots { get; init; } = [];

    /// <summary>
    /// The sampler index of binding <paramref name="binding"/> (-1: the program has no sampler there).
    /// </summary>
    public int SamplerSlot(int binding) => binding < SamplerSlots.Length ? SamplerSlots[binding] : -1;

    /// <summary>
    /// Whether the compute program's set 0 is plain bindings (bound on the encoder, each at its binding's index) and not an argument buffer.
    /// </summary>
    public bool PlainBindings { get; init; }

    /// <summary>
    /// A plain-bindings compute program's combined sampler: <paramref name="sampled"/>'s texture at texture index <paramref name="binding"/> and
    /// its sampler at the program's slot (none where the kernel only fetches).
    /// </summary>
    public void BindSampled(MTLComputeCommandEncoder e, int binding, (MTLTexture Texture, MTLSamplerState Sampler) sampled)
    {
        e.SetTexture(sampled.Texture, (ulong)binding);

        int slot = SamplerSlot(binding);
        if (slot >= 0) e.SetSamplerState(sampled.Sampler, (ulong)slot);
    }

    /// <summary>
    /// The compute stage's argument buffer layout.
    /// </summary>
    public MetalTableLayout ComputeTable { get; } = MetalTableLayout.Empty;
    /// <summary>
    /// The compute stage's descriptor-set member ids, in declaration order.
    /// </summary>
    public MetalSetLayout ComputeSets { get; } = MetalSetLayout.Empty;
    /// <summary>
    /// Whether this is a compute program.
    /// </summary>
    public bool IsCompute => _compute is not null;

    /// <summary>
    /// A shadow caster's fragment stage without its bias's depth write (<see cref="Shadows.ShadowShaders.CasterDepthWrite"/>), for a pass that draws
    /// with no caster bias (<see cref="DrawState.CasterBiasFree"/>); null for every other program. Set once, after the program is made.
    /// </summary>
    public MetalStage? BiasFreeFragment { get; set; }

    /// <summary>
    /// <see cref="BiasFreeFragment"/>'s entry point (waits for its compile; throws its error).
    /// </summary>
    public MTLFunction BiasFreeFragmentFunction => BiasFreeFragment?.Function ?? default;

    /// <summary>
    /// Releases the libraries and functions the program has.
    /// </summary>
    public void Dispose()
    {
        _vertex?.Dispose();
        _fragment?.Dispose();
        _compute?.Dispose();
        BiasFreeFragment?.Dispose();
    }
}

/// <summary>
/// The programs the engine's shaders compile to, on Metal: the engine's own compiler (shaderc) makes the
/// SPIR-V (keeping Vulkan's 32 fragment binding base so legacy vertex and fragment set-0 bindings stay
/// disjoint, then shifting legacy fragment set-0 bindings back to 0 before MSL translation), spirv-cross
/// translates it to MSL in process, and Metal compiles the source.
/// </summary>
public sealed class MetalShaders : IGpuShaders
{
    #region Programs

    /// <summary>
    /// Diagnostic A/B: Metal's fast-math compile option (<c>MEITOU_METAL_FAST_MATH</c>). Unset (null) leaves Metal's default (fast-math on,
    /// except for stages that require strict math via <see cref="MetalShaderLayout.NeedsStrictMath"/>); 1 and 0 force it on or off for every
    /// stage.
    /// </summary>
    static readonly bool? FastMath = Environment.GetEnvironmentVariable("MEITOU_METAL_FAST_MATH") switch
    {
        "1" or "true" => true,
        "0" or "false" => false,
        _ => null,
    };
    /// <summary>
    /// The device the libraries are compiled on.
    /// </summary>
    readonly MTLDevice _device;
    /// <summary>
    /// The programs by handle index.
    /// </summary>
    readonly List<MetalProgram> _programs = [];
    /// <summary>
    /// Guards <see cref="_programs"/> so loading-screen pre-warm and pipeline lookup stay thread-safe.
    /// </summary>
    readonly object _programsGate = new();
    /// <summary>
    /// Pre-translated native vertex/fragment stage artifacts (patched SPIR-V, reflection, MSL and layouts), keyed by rewritten GLSL source.
    /// </summary>
    readonly ConcurrentDictionary<(string Glsl, bool Fragment, bool Bindless), NativeStageArtifact> _nativeArtifacts = new();
    /// <summary>
    /// Pre-translated legacy program artifacts (compiled SPIR-V, remapped SPIR-V, MSL and layouts), keyed by raw GLSL pair.
    /// </summary>
    readonly ConcurrentDictionary<(string VertexGlsl, string FragmentGlsl), LegacyProgramArtifact> _legacyArtifacts = new();
    /// <summary>
    /// Pre-translated compute kernel artifacts, keyed by source and binding mode.
    /// </summary>
    readonly ConcurrentDictionary<(string Glsl, uint? DiscreteSet, bool Bindless), MetalShaderLayout.ComputeTranslation> _computeArtifacts = new();
    /// <summary>
    /// Pre-warmed <see cref="MetalStage"/>s compiling or already compiled in the background; claimed once by the first matching program.
    /// </summary>
    readonly ConcurrentDictionary<string, MetalStage> _prewarmedStages = new(StringComparer.Ordinal);

    /// <summary>
    /// One pre-translated native graphics stage: patched SPIR-V, reflection, MSL, parsed table/set layouts and stage cache key.
    /// </summary>
    sealed record NativeStageArtifact(byte[] Spirv, ShaderReflection Reflection, string Msl, MetalTableLayout Table, MetalSetLayout Sets,
        string Key);

    /// <summary>
    /// One pre-translated legacy graphics program pair: compiled pair, remapped SPIR-V, MSL, parsed table/set layouts and stage cache keys.
    /// </summary>
    sealed record LegacyProgramArtifact(CompiledProgram Compiled, byte[] VertexSpirv, byte[] FragmentSpirv, string VertexMsl, string FragmentMsl,
        MetalTableLayout VertexTable, MetalSetLayout VertexSets, MetalTableLayout FragmentTable, MetalSetLayout FragmentSets, string VertexKey,
        string FragmentKey);

    /// <summary>
    /// The shaded character cut-outs must reject alpha before committing depth (docs/metal-backend.md).
    /// </summary>
    public bool DiscardNeedsLateDepth => true;

    /// <summary>
    /// Shaders compiled on <paramref name="device"/>; enables the SPIR-V disk cache unless <see cref="LoadCaches.Disabled"/> and logs any
    /// fast-math override.
    /// </summary>
    public MetalShaders(MTLDevice device)
    {
        this._device = device;
        if (!LoadCaches.Disabled)
            Compiler = new(Compiler.DefaultOptions with { UseDiskCache = true });
        if (FastMath is { } fast) Console.WriteLine($"metal     shaders fast math {fast.ToString().ToLowerInvariant()} (MEITOU_METAL_FAST_MATH)");
    }

    /// <summary>
    /// The compiler the programs go through: Metal's own options (fragment binding base <see cref="MetalShaderLayout.LegacyFragmentBase"/> so
    /// legacy vertex and fragment set-0 bindings stay disjoint in <see cref="LegacyProgram"/>, shifted back to 0 before MSL translation; no cache
    /// shared with Vulkan's; <c>DepthReversed</c> matching <see cref="Frame.DepthConvention"/>).
    /// </summary>
    public GlslProgramCompiler Compiler { get; } =
        new(new ShaderCompileOptions
        {
            FragmentBindingBase = MetalShaderLayout.LegacyFragmentBase,
            UseDiskCache = false,
            HalfPrecision = true,
            DepthReversed = true,
        });

    /// <summary>
    /// The backend's identity of a program handle (the internals resolve through this).
    /// </summary>
    internal MetalProgram Backend(GpuProgram program)
    {
        lock (_programsGate) return _programs[program.Index];
    }

    /// <inheritdoc/>
    public GpuProgram Legacy(string vertexGlsl, string fragmentGlsl, string name)
    {
        var art = GetOrBuildLegacyArtifact(vertexGlsl, fragmentGlsl);
        var c = art.Compiled;
        byte[] v = art.VertexSpirv, f = art.FragmentSpirv;

        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{name}.vert.spv"), v);
            File.WriteAllBytes(Path.Combine(dir, $"{name}.frag.spv"), f);
            File.WriteAllText(Path.Combine(dir, $"{name}.vert.msl"), art.VertexMsl);
            File.WriteAllText(Path.Combine(dir, $"{name}.frag.msl"), art.FragmentMsl);
        }

        // The program's sets in the engine's words, as ShaderLibrary.Legacy builds them for Vulkan — off Metal's own reflection.
        // The slots carry the engine's numbers (the guests bind by them); MetalCommandList flattens at the binds.
        var slots = new List<GpuSlot>();
        void AddSlots(ShaderReflection r, GpuStage stage)
        {
            foreach (var b in r.Blocks)
                if (b.Kind == BlockKind.Uniform && !b.IsDefault) slots.Add(new GpuSlot((uint)b.Binding, GpuSlotKind.UniformBuffer, stage));
            foreach (var s in r.Samplers) slots.Add(new GpuSlot((uint)s.Binding, GpuSlotKind.CombinedSampler, stage,
                    (uint)Math.Max(1, s.ArrayLength)));
        }
        AddSlots(c.Vertex, GpuStage.Vertex);
        AddSlots(c.Fragment, GpuStage.Fragment);
        var defaultSlots = new List<GpuSlot>();
        if (c.Vertex.DefaultBlock is not null) defaultSlots.Add(new GpuSlot(0, GpuSlotKind.UniformBuffer, GpuStage.Vertex, 1, OffsetAtBind: true));
        if (c.Fragment.DefaultBlock is not null) defaultSlots.Add(new GpuSlot(1, GpuSlotKind.UniformBuffer, GpuStage.Fragment, 1,
                OffsetAtBind: true));

        var vertexStage = Stage(v, art.VertexMsl, "vertex_main", name, art.VertexKey);
        var fragmentStage = Stage(f, art.FragmentMsl, "fragment_main", name, art.FragmentKey);
        MetalStage? biasFreeStage = null;
        if (BiasFreeSource(fragmentGlsl) is { } biasFree)
        {
            var b = Compiler.Compile(vertexGlsl, biasFree);
            byte[] bf = RemapLegacyFragment(b.FragmentSpirv, b.Fragment.DefaultBlock is not null);
            biasFreeStage = BiasFreeStage(bf, art.FragmentMsl, null, name);
        }

        lock (_programsGate)
        {
            var info = new ProgramInfo
            {
                Index = _programs.Count, Name = name, Model = ShaderModel.Legacy, VertexCode = v, FragmentCode = f, Compiled = c,
                VertexReflection = c.Vertex, FragmentReflection = c.Fragment,
                NeutralSets = [GpuSetLayout.Written([.. slots]), GpuSetLayout.Fixed([.. defaultSlots])],
            };
            var program = new MetalProgram(info, vertexStage, art.VertexMsl, art.VertexTable, art.VertexSets,
                fragmentStage, art.FragmentMsl, art.FragmentTable, art.FragmentSets, false)
            {
                BiasFreeFragment = biasFreeStage,
            };
            _programs.Add(program);
            return new GpuProgram(info.Index, info);
        }
    }

    /// <summary>
    /// Moves a legacy fragment stage's default block to set 1 (binding 1) and shifts its set-0 bindings down by
    /// <see cref="MetalShaderLayout.LegacyFragmentBase"/> onto Metal's 0-based fragment tables.
    /// </summary>
    static byte[] RemapLegacyFragment(byte[] spirv, bool hasDefaultBlock) =>
        SpirvPatch.RemapBindings(hasDefaultBlock ? SpirvPatch.MoveDefaultBlock(spirv, 1) : spirv, 0, 0, MetalShaderLayout.SetStride,
            MetalShaderLayout.LegacyFragmentBase);

    /// <summary>
    /// <paramref name="fragmentGlsl"/> without the shadow casters' bias write (<see cref="Shadows.ShadowShaders.CasterDepthWrite"/>), keeping its
    /// block in use so the stage's resources (its argument buffers' members) stay those of the stage with the write; null when it has none.
    /// </summary>
    static string? BiasFreeSource(string fragmentGlsl) =>
        fragmentGlsl.Contains(Shadows.ShadowShaders.CasterDepthWrite, StringComparison.Ordinal)
            ? fragmentGlsl.Replace(Shadows.ShadowShaders.CasterDepthWrite, "if (uShadowBias.w > 1e30) return;", StringComparison.Ordinal)
            : null;

    /// <summary>
    /// The bias-free fragment stage of <paramref name="name"/> from its SPIR-V (<see cref="BiasFreeSource"/>); null (the program keeps its depth
    /// write in every pass) when its resources differ from <paramref name="fragmentMsl"/>'s, which the runtime binds by.
    /// </summary>
    MetalStage? BiasFreeStage(byte[] spirv, string fragmentMsl, uint? tableSet, string name)
    {
        var msl = MslTranslator.Translate(spirv, "fragment_main", ExecutionModel.Fragment, argumentBufferSet: tableSet);
        bool same = MetalSetLayout.Parse(msl).ToString() == MetalSetLayout.Parse(fragmentMsl).ToString()
            && MetalTableLayout.Parse(msl).ToString() == MetalTableLayout.Parse(fragmentMsl).ToString()
            && ResourceIndices(msl) == ResourceIndices(fragmentMsl);
        if (!same)
        {
            Console.WriteLine($"metal     {name}: the caster stage without its bias write binds other resources; it keeps the write");
            return null;
        }
        return Stage(spirv, msl, "fragment_main", name + " bias-free");
    }

    /// <summary>
    /// A stage's MSL entry point's bound resource indices (<c>[[buffer(n)]]</c>, <c>[[texture(n)]]</c>, <c>[[sampler(n)]]</c>), in order.
    /// </summary>
    static string ResourceIndices(string msl) =>
        string.Join(",", Regex.Matches(msl, @"\[\[(buffer|texture|sampler)\(\d+\)\]\]").Select(m => m.Value));

    /// <summary>
    /// A compute program: the engine's compiler makes the SPIR-V, spirv-cross the MSL (with every set an argument buffer, as the
    /// native model's), and the threadgroup size comes from the source's <c>local_size_x/y/z</c> (the dispatch passes it to Metal).
    /// </summary>
    public GpuProgram Compute(string glsl, string name, params GpuSetLayout[] extraSets) => Compute(glsl, name, null, extraSets);

    /// <summary>
    /// A compute program whose set 0 is plain bindings (each buffer, texture and sampler at its binding's index; the acceleration structure's buffer
    /// index too), the bindless table its argument buffer at <see cref="MslTranslator.TableBinding"/>: the ray-traced GI passes, which bind their
    /// resources on the encoder themselves (<c>Metal/Gi</c>).
    /// </summary>
    public GpuProgram ComputeDiscrete(string glsl, string name) => Compute(glsl, name, 0u, [GpuSetLayout.Bindless]);

    /// <summary>
    /// A compute program, its set <paramref name="discreteSet"/> (when given) as plain bindings and the others as argument buffers
    /// (<see cref="MetalShaderLayout.TranslateCompute"/>).
    /// </summary>
    GpuProgram Compute(string glsl, string name, uint? discreteSet, GpuSetLayout[] extraSets)
    {
        bool bindless = extraSets.Any(s => s.IsBindless);
        var t = GetOrBuildComputeArtifact(glsl, discreteSet, bindless);
        uint pc = (uint)(t.Reflection.Blocks.FirstOrDefault(b => b.Kind == BlockKind.PushConstant)?.Size ?? 0);

        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllBytes(Path.Combine(dump, $"{name}.comp.spv"), t.Code);
            File.WriteAllText(Path.Combine(dump, $"{name}.comp.msl"), t.Msl);
        }

        string key = StageKey(t.Code, "compute_main", Frame.NativeShaders.BindlessSet, discreteSet);
        var computeStage = Stage(t.Code, t.Msl, "compute_main", name, key);
        var threads = LocalSize(glsl);

        lock (_programsGate)
        {
            var info = new ProgramInfo
            {
                Index = _programs.Count, Name = name, Model = ShaderModel.Compute, ComputeCode = t.Code, ComputeReflection = t.Reflection,
                PushConstantBytes = pc, NeutralSets = [GpuSetLayout.Written([]), .. extraSets],
            };
            var program = new MetalProgram(info, computeStage, t.Msl, threads)
            {
                SamplerSlots = t.SamplerSlots, PlainBindings = t.PlainBindings,
            };
            _programs.Add(program);
            return new GpuProgram(info.Index, info);
        }
    }

    /// <summary>
    /// A native-model program: strict GLSL 450, the layout given by the caller (<paramref name="setLayouts"/>, not owned) and a
    /// push-constant block of <paramref name="pushConstantBytes"/> bytes, as ShaderLibrary.Native builds it for Vulkan. The
    /// stages' bindings flatten onto Metal's one table per stage before the translation, so the runtime binds at the same
    /// indices (<see cref="Flatten"/>, <see cref="MetalCommandList.BindSets"/>).
    /// </summary>
    public GpuProgram Native(string vertexGlsl, string fragmentGlsl, string name, GpuSetLayout[] setLayouts, uint pushConstantBytes)
    {
        if (pushConstantBytes > 128)
            throw new ArgumentOutOfRangeException(nameof(pushConstantBytes), "push constants are limited to 128 bytes (the guaranteed minimum)");

        var (vs, fs) = InterfaceLocations.Apply(vertexGlsl, fragmentGlsl);

        // The bindless set's runtime arrays are Metal 3 tier-2 argument buffers (docs/metal-backend.md); only a program
        // whose layout includes the table is translated with them, and only its shared text needs the rewrite.
        bool bindless = Array.Exists(setLayouts, l => ReferenceEquals(l, GpuSetLayout.Bindless));
        if (bindless)
        {
            vs = MetalShaderLayout.RewriteBindless(vs);
            fs = MetalShaderLayout.RewriteBindless(fs);
        }

        if (!_nativeArtifacts.ContainsKey((vs, false, bindless)) || !_nativeArtifacts.ContainsKey((fs, true, bindless)))
            Compiler.PrecompileNative([(vs, "vertex"), (fs, "fragment")]);

        var va = GetOrBuildNativeArtifact(vs, fragment: false, bindless);
        var fa = GetOrBuildNativeArtifact(fs, fragment: true, bindless);
        var v = va.Spirv;
        var f = fa.Spirv;
        var rv = va.Reflection;
        var rf = fa.Reflection;
        foreach (var block in rv.Blocks.Concat(rf.Blocks))
        {
            if (block.Kind == BlockKind.PushConstant && block.Size > pushConstantBytes)
            {
                throw new InvalidOperationException(
                    $"{name}: push-constant block '{block.Name}' is {block.Size} bytes, the layout's range {pushConstantBytes}");
            }
        }

        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllBytes(Path.Combine(dump, $"{name}.vert.spv"), v);
            File.WriteAllBytes(Path.Combine(dump, $"{name}.frag.spv"), f);
            File.WriteAllText(Path.Combine(dump, $"{name}.vert.msl"), va.Msl);
            File.WriteAllText(Path.Combine(dump, $"{name}.frag.msl"), fa.Msl);
        }

        uint? tableSet = bindless ? Frame.NativeShaders.BindlessSet : null;
        var vertexStage = Stage(v, va.Msl, "vertex_main", name, va.Key);
        var fragmentStage = Stage(f, fa.Msl, "fragment_main", name, fa.Key);
        MetalStage? biasFreeStage = null;
        if (BiasFreeSource(fs) is { } biasFree)
        {
            var bf = SpirvPatch.RemapBindings(Compiler.CompileNative(biasFree, fragment: true), 0, 0, MetalShaderLayout.SetStride);
            if (bindless) bf = SpirvPatch.BindlessFetchImages(bf, Frame.NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
            biasFreeStage = BiasFreeStage(bf, fa.Msl, tableSet, name);
        }

        lock (_programsGate)
        {
            var info = new ProgramInfo
            {
                Index = _programs.Count, Name = name, Model = ShaderModel.Native, VertexCode = v, FragmentCode = f,
                VertexReflection = rv, FragmentReflection = rf, PushConstantBytes = pushConstantBytes, NeutralSets = setLayouts,
            };
            var program = new MetalProgram(info, vertexStage, va.Msl, va.Table, va.Sets,
                fragmentStage, fa.Msl, fa.Table, fa.Sets, bindless)
            {
                BiasFreeFragment = biasFreeStage,
            };
            _programs.Add(program);
            return new GpuProgram(info.Index, info);
        }
    }

    /// <summary>
    /// Throws: Metal has no tessellation shader stages.
    /// </summary>
    public GpuProgram NativeTessellated(string vertexGlsl, string controlGlsl, string evaluationGlsl, string fragmentGlsl, string name,
        GpuSetLayout[] setLayouts, uint pushConstantBytes) =>
        throw new NotSupportedException($"{name}: Metal has no tessellation shader stages");

    /// <summary>
    /// Releases a program's libraries and functions.
    /// </summary>
    public void Dispose(GpuProgram program) => Backend(program).Dispose();

    /// <inheritdoc/>
    public void PrecompileNative(IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> programs, bool bindless = true)
    {
        if (programs.Count == 0) return;

        var stages = new List<(string Glsl, string Stage)>(programs.Count * 2);
        var unique = new HashSet<(string Glsl, bool Fragment)>();
        var translate = new List<(string Glsl, bool Fragment)>(programs.Count * 2);
        for (int i = 0; i < programs.Count; i++)
        {
            var (vs, fs) = InterfaceLocations.Apply(programs[i].VertexGlsl, programs[i].FragmentGlsl);
            if (bindless)
            {
                vs = MetalShaderLayout.RewriteBindless(vs);
                fs = MetalShaderLayout.RewriteBindless(fs);
            }

            stages.Add((vs, "vertex"));
            stages.Add((fs, "fragment"));
            if (unique.Add((vs, false)) && !_nativeArtifacts.ContainsKey((vs, false, bindless))) translate.Add((vs, false));
            if (unique.Add((fs, true)) && !_nativeArtifacts.ContainsKey((fs, true, bindless))) translate.Add((fs, true));
        }

        Compiler.PrecompileNative(stages);
        if (translate.Count == 0) return;

        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) };
        Parallel.For(0, translate.Count, opts, i =>
        {
            var (glsl, isFrag) = translate[i];
            var art = GetOrBuildNativeArtifact(glsl, isFrag, bindless);
            PrewarmStage(art.Spirv, art.Msl, isFrag ? "fragment_main" : "vertex_main", "prewarm", art.Key);
        });
    }

    /// <inheritdoc/>
    public void PrecompileBatch(
        IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> native,
        IReadOnlyList<(string VertexGlsl, string ControlGlsl, string EvaluationGlsl, string FragmentGlsl)> tessellated,
        IReadOnlyList<string> compute,
        IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> legacy,
        Action<int, int>? progress = null,
        bool bindless = true) =>
        PrecompileMetalBatch(native, compute, [], legacy, progress, bindless);

    /// <summary>
    /// Precompiles native, standard compute, discrete-set GI compute (<see cref="ComputeDiscrete"/>) and legacy shaders in parallel into the
    /// SPIR-V, MSL and <see cref="MetalStage"/> caches. Individual compile or translation failures are logged and skipped so warmup never aborts
    /// startup.
    /// </summary>
    internal void PrecompileMetalBatch(
        IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> native,
        IReadOnlyList<string> compute,
        IReadOnlyList<string> discreteCompute,
        IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> legacy,
        Action<int, int>? progress = null,
        bool bindless = true)
    {
        var spirvStages = new List<(string Glsl, string Stage)>(native.Count * 2 + compute.Count + discreteCompute.Count);
        var uniqueNative = new HashSet<(string Glsl, bool Fragment)>();
        var nativeWork = new List<(string Glsl, bool Fragment)>(native.Count * 2);
        for (int i = 0; i < native.Count; i++)
        {
            var (vs, fs) = InterfaceLocations.Apply(native[i].VertexGlsl, native[i].FragmentGlsl);
            if (bindless)
            {
                vs = MetalShaderLayout.RewriteBindless(vs);
                fs = MetalShaderLayout.RewriteBindless(fs);
            }

            spirvStages.Add((vs, "vertex"));
            spirvStages.Add((fs, "fragment"));
            if (uniqueNative.Add((vs, false)) && !_nativeArtifacts.ContainsKey((vs, false, bindless))) nativeWork.Add((vs, false));
            if (uniqueNative.Add((fs, true)) && !_nativeArtifacts.ContainsKey((fs, true, bindless))) nativeWork.Add((fs, true));
        }

        var computeWork = new List<(string Glsl, uint? DiscreteSet, bool Bindless)>(compute.Count + discreteCompute.Count);
        var uniqueCompute = new HashSet<(string, uint?, bool)>();
        for (int i = 0; i < compute.Count; i++)
        {
            string glsl = compute[i];
            bool isBindless = glsl.Contains($"layout(set = {Frame.NativeShaders.BindlessSet},", StringComparison.Ordinal);
            spirvStages.Add((isBindless ? MetalShaderLayout.RewriteBindless(glsl) : glsl, "compute"));
            if (uniqueCompute.Add((glsl, null, isBindless)) && !_computeArtifacts.ContainsKey((glsl, null, isBindless)))
                computeWork.Add((glsl, null, isBindless));
        }

        for (int i = 0; i < discreteCompute.Count; i++)
        {
            string glsl = discreteCompute[i];
            spirvStages.Add((MetalShaderLayout.RewriteBindless(glsl), "compute"));
            if (uniqueCompute.Add((glsl, 0u, true)) && !_computeArtifacts.ContainsKey((glsl, 0u, true)))
                computeWork.Add((glsl, 0u, true));
        }

        var legacyWork = new List<(string VertexGlsl, string FragmentGlsl)>(legacy.Count);
        var uniqueLegacy = new HashSet<(string, string)>();
        for (int i = 0; i < legacy.Count; i++)
        {
            if (uniqueLegacy.Add(legacy[i]) && !_legacyArtifacts.ContainsKey(legacy[i])) legacyWork.Add(legacy[i]);
        }

        int mslTotal = nativeWork.Count + computeWork.Count + legacyWork.Count;
        int spirvTotal = 0;
        Compiler.PrecompileBatch(spirvStages, legacy, (done, total) =>
        {
            spirvTotal = total;
            progress?.Invoke(done, total + mslTotal);
        }, ignoreErrors: true);

        if (mslTotal == 0) return;

        int mslDone = 0;
        int totalWork = spirvTotal + mslTotal;
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) };
        Parallel.For(0, mslTotal, opts, i =>
        {
            try
            {
                if (i < nativeWork.Count)
                {
                    var (glsl, isFrag) = nativeWork[i];
                    var art = GetOrBuildNativeArtifact(glsl, isFrag, bindless);
                    PrewarmStage(art.Spirv, art.Msl, isFrag ? "fragment_main" : "vertex_main", "prewarm", art.Key);
                }
                else if (i < nativeWork.Count + computeWork.Count)
                {
                    var (glsl, discrete, isBindless) = computeWork[i - nativeWork.Count];
                    var t = GetOrBuildComputeArtifact(glsl, discrete, isBindless);
                    string key = StageKey(t.Code, "compute_main", Frame.NativeShaders.BindlessSet, discrete);
                    PrewarmStage(t.Code, t.Msl, "compute_main", "prewarm", key);
                }
                else
                {
                    var (vs, fs) = legacyWork[i - nativeWork.Count - computeWork.Count];
                    var art = GetOrBuildLegacyArtifact(vs, fs);
                    PrewarmStage(art.VertexSpirv, art.VertexMsl, "vertex_main", "prewarm", art.VertexKey);
                    PrewarmStage(art.FragmentSpirv, art.FragmentMsl, "fragment_main", "prewarm", art.FragmentKey);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"metal     precompile skipped shader: {e.Message}");
            }

            progress?.Invoke(spirvTotal + Interlocked.Increment(ref mslDone), totalWork);
        });
    }

    /// <summary>
    /// Finishes compiling all currently prewarmed <see cref="MetalStage"/> libraries in parallel so Frame 0 never blocks on library compilation.
    /// Any library that failed to compile is logged, evicted from the prewarmed cache and disposed.
    /// </summary>
    internal void DrainPrewarmedStages(Action<int, int>? progress = null)
    {
        var entries = _prewarmedStages.ToArray();
        if (entries.Length == 0) return;

        int done = 0;
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6) };
        Parallel.ForEach(entries, opts, entry =>
        {
            if (entry.Value.Wait() is { } error)
            {
                Console.WriteLine($"metal     precompile skipped library: {error.Message}");
                if (_prewarmedStages.TryRemove(entry.Key, out var failed)) failed.Dispose();
            }

            progress?.Invoke(Interlocked.Increment(ref done), entries.Length);
        });
    }

    /// <summary>
    /// Releases any prewarmed <see cref="MetalStage"/>s that were never claimed by a program (called on clean shutdown).
    /// </summary>
    internal void DisposePrewarmedStages()
    {
        foreach (string key in _prewarmedStages.Keys.ToArray())
            if (_prewarmedStages.TryRemove(key, out var stage)) stage.Dispose();
    }

    /// <summary>
    /// The cached (or newly translated) native stage artifact for <paramref name="glsl"/>.
    /// </summary>
    NativeStageArtifact GetOrBuildNativeArtifact(string glsl, bool fragment, bool bindless) =>
        _nativeArtifacts.GetOrAdd((glsl, fragment, bindless), key =>
        {
            uint blockBase = key.Fragment ? 0u : MetalShaderLayout.VertexBlockBase;
            var spirv = SpirvPatch.RemapBindings(Compiler.CompileNative(key.Glsl, fragment: key.Fragment), blockBase, 0,
                MetalShaderLayout.SetStride);
            if (key.Bindless) spirv = SpirvPatch.BindlessFetchImages(spirv, Frame.NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);

            var reflection = SpirvReflection.Parse(spirv);
            uint? tableSet = key.Bindless ? Frame.NativeShaders.BindlessSet : null;
            string entry = key.Fragment ? "fragment_main" : "vertex_main";
            var model = key.Fragment ? ExecutionModel.Fragment : ExecutionModel.Vertex;
            string msl = MslTranslator.Translate(spirv, entry, model, argumentBufferSet: tableSet);
            string stageKey = StageKey(spirv, entry, tableSet, null);

            return new NativeStageArtifact(spirv, reflection, msl, MetalTableLayout.Parse(msl), MetalSetLayout.Parse(msl), stageKey);
        });

    /// <summary>
    /// The cached (or newly translated) legacy program artifact for <paramref name="vertexGlsl"/> and <paramref name="fragmentGlsl"/>.
    /// </summary>
    LegacyProgramArtifact GetOrBuildLegacyArtifact(string vertexGlsl, string fragmentGlsl) =>
        _legacyArtifacts.GetOrAdd((vertexGlsl, fragmentGlsl), key =>
        {
            var c = Compiler.Compile(key.VertexGlsl, key.FragmentGlsl);

            // The default blocks move to set 1 (vertex binding 0, fragment binding 1), as the Vulkan path's do (SpirvPatch, VkGl's step);
            // then both stages' bindings flatten onto Metal's one table per stage (the vertex stage's blocks above the vertex buffers).
            byte[] v = SpirvPatch.RemapBindings(c.Vertex.DefaultBlock is null ? c.VertexSpirv : SpirvPatch.MoveDefaultBlock(c.VertexSpirv, 0),
                MetalShaderLayout.VertexBlockBase, 0, MetalShaderLayout.SetStride);
            byte[] f = RemapLegacyFragment(c.FragmentSpirv, c.Fragment.DefaultBlock is not null);

            // One library per stage: spirv-cross names both entry points the same, so two stages in one source collide (docs/metal-backend.md).
            string vMsl = MslTranslator.Translate(v, "vertex_main", ExecutionModel.Vertex);
            string fMsl = MslTranslator.Translate(f, "fragment_main", ExecutionModel.Fragment);

            return new LegacyProgramArtifact(c, v, f, vMsl, fMsl,
                MetalTableLayout.Parse(vMsl), MetalSetLayout.Parse(vMsl),
                MetalTableLayout.Parse(fMsl), MetalSetLayout.Parse(fMsl),
                StageKey(v, "vertex_main", null, null), StageKey(f, "fragment_main", null, null));
        });

    /// <summary>
    /// The cached (or newly translated) compute translation for <paramref name="glsl"/>.
    /// </summary>
    MetalShaderLayout.ComputeTranslation GetOrBuildComputeArtifact(string glsl, uint? discreteSet, bool bindless) =>
        _computeArtifacts.GetOrAdd((glsl, discreteSet, bindless),
            key => MetalShaderLayout.TranslateCompute(Compiler, key.Glsl, key.DiscreteSet, key.Bindless));

    /// <summary>
    /// Stable cache key for a translated stage's compiled <see cref="MetalStage"/>.
    /// </summary>
    static string StageKey(byte[] spirv, string entry, uint? argumentBufferSet, uint? discreteSet) =>
        $"{entry}|{argumentBufferSet?.ToString() ?? "-"}|{discreteSet?.ToString() ?? "-"}|{Convert.ToHexString(SHA256.HashData(spirv))}";

    /// <summary>
    /// Enqueues a <see cref="MetalStage"/> for background library compilation during pre-warm unless one is already cached for <paramref name="key"/>.
    /// </summary>
    void PrewarmStage(byte[] spirv, string msl, string entry, string name, string key)
    {
        if (_prewarmedStages.ContainsKey(key)) return;

        var stage = new MetalStage(_device, msl, entry, name, FastMath, MetalShaderLayout.NeedsStrictMath(spirv, msl));
        if (!_prewarmedStages.TryAdd(key, stage)) stage.Dispose();
    }

    /// <summary>
    /// The GLSL's threadgroup size (GLSL makes it mandatory; 1 for an axis the source does not name).
    /// </summary>
    static (uint X, uint Y, uint Z) LocalSize(string glsl)
    {
        static uint Of(string source, string axis)
        {
            var m = Regex.Match(source, axis + @"\s*=\s*(\d+)");
            return m.Success ? uint.Parse(m.Groups[1].Value) : 1;
        }
        return (Of(glsl, "local_size_x"), Of(glsl, "local_size_y"), Of(glsl, "local_size_z"));
    }

    /// <summary>
    /// A stage of the program <paramref name="name"/>: claims an already-prewarmed stage when <paramref name="cacheKey"/> matches, else compiles
    /// its MSL into a library in the background (with the fast-math override, or strict math when <paramref name="spirv"/>/<paramref name="msl"/>
    /// require it).
    /// </summary>
    MetalStage Stage(byte[] spirv, string msl, string entry, string name, string? cacheKey = null)
    {
        if (cacheKey is not null && _prewarmedStages.TryRemove(cacheKey, out var ready)) return ready;

        return new MetalStage(_device, msl, entry, name, FastMath, MetalShaderLayout.NeedsStrictMath(spirv, msl));
    }

    #endregion
}
