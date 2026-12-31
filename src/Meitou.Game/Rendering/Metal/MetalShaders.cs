using System.Text.RegularExpressions;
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
    {
        ArgumentBuffers = argumentBuffers;
        Info = info;
        (_vertex, VertexMsl) = (vertex, vertexMsl);
        (_fragment, FragmentMsl) = (fragment, fragmentMsl);
        (VertexTable, FragmentTable) = (MetalTableLayout.Parse(vertexMsl), MetalTableLayout.Parse(fragmentMsl));
        (VertexSets, FragmentSets) = (MetalSetLayout.Parse(vertexMsl), MetalSetLayout.Parse(fragmentMsl));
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
    /// The shaded character cut-outs must reject alpha before committing depth (docs/metal-backend.md).
    /// </summary>
    public bool DiscardNeedsLateDepth => true;

    /// <summary>
    /// Shaders compiled on <paramref name="device"/>; logs the fast-math override when one is set.
    /// </summary>
    public MetalShaders(MTLDevice device)
    {
        this._device = device;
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
    internal MetalProgram Backend(GpuProgram program) => _programs[program.Index];

    /// <inheritdoc/>
    public GpuProgram Legacy(string vertexGlsl, string fragmentGlsl, string name)
    {
        var c = Compiler.Compile(vertexGlsl, fragmentGlsl);

        // The default blocks move to set 1 (vertex binding 0, fragment binding 1), as the Vulkan path's do (SpirvPatch, VkGl's step);
        // then both stages' bindings flatten onto Metal's one table per stage (the vertex stage's blocks above the vertex buffers).
        byte[] v = SpirvPatch.RemapBindings(c.Vertex.DefaultBlock is null ? c.VertexSpirv : SpirvPatch.MoveDefaultBlock(c.VertexSpirv, 0),
            MetalShaderLayout.VertexBlockBase, 0, MetalShaderLayout.SetStride);
        byte[] f = RemapLegacyFragment(c.FragmentSpirv, c.Fragment.DefaultBlock is not null);

        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{name}.vert.spv"), v);
            File.WriteAllBytes(Path.Combine(dir, $"{name}.frag.spv"), f);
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
        var info = new ProgramInfo
        {
            Index = _programs.Count, Name = name, Model = ShaderModel.Legacy, VertexCode = v, FragmentCode = f, Compiled = c,
            VertexReflection = c.Vertex, FragmentReflection = c.Fragment,
            NeutralSets = [GpuSetLayout.Written([.. slots]), GpuSetLayout.Fixed([.. defaultSlots])],
        };

        // One library per stage: spirv-cross names both entry points the same, so two stages in one source collide (docs/metal-backend.md).
        var vertexMsl = MslTranslator.Translate(v, "vertex_main", ExecutionModel.Vertex);
        var fragmentMsl = MslTranslator.Translate(f, "fragment_main", ExecutionModel.Fragment);
        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllText(Path.Combine(dump, $"{name}.vert.msl"), vertexMsl);
            File.WriteAllText(Path.Combine(dump, $"{name}.frag.msl"), fragmentMsl);
        }
        var program = new MetalProgram(info, Stage(v, vertexMsl, "vertex_main", name), vertexMsl, Stage(f, fragmentMsl, "fragment_main", name),
            fragmentMsl, false);
        if (BiasFreeSource(fragmentGlsl) is { } biasFree)
        {
            var b = Compiler.Compile(vertexGlsl, biasFree);
            byte[] bf = RemapLegacyFragment(b.FragmentSpirv, b.Fragment.DefaultBlock is not null);
            program.BiasFreeFragment = BiasFreeStage(bf, fragmentMsl, null, name);
        }
        _programs.Add(program);
        return new GpuProgram(info.Index, info);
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
        var t = MetalShaderLayout.TranslateCompute(Compiler, glsl, discreteSet, extraSets.Any(s => s.IsBindless));
        uint pc = (uint)(t.Reflection.Blocks.FirstOrDefault(b => b.Kind == BlockKind.PushConstant)?.Size ?? 0);
        var info = new ProgramInfo
        {
            Index = _programs.Count, Name = name, Model = ShaderModel.Compute, ComputeCode = t.Code, ComputeReflection = t.Reflection,
            PushConstantBytes = pc, NeutralSets = [GpuSetLayout.Written([]), .. extraSets],
        };

        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllBytes(Path.Combine(dump, $"{name}.comp.spv"), t.Code);
            File.WriteAllText(Path.Combine(dump, $"{name}.comp.msl"), t.Msl);
        }

        var program = new MetalProgram(info, Stage(t.Code, t.Msl, "compute_main", name), t.Msl, LocalSize(glsl))
        {
            SamplerSlots = t.SamplerSlots, PlainBindings = t.PlainBindings,
        };
        _programs.Add(program);
        return new GpuProgram(info.Index, info);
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

        Compiler.PrecompileNative([(vs, "vertex"), (fs, "fragment")]);
        var v = SpirvPatch.RemapBindings(Compiler.CompileNative(vs, fragment: false), MetalShaderLayout.VertexBlockBase, 0, MetalShaderLayout.SetStride);
        if (bindless) v = SpirvPatch.BindlessFetchImages(v, Frame.NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
        var f = SpirvPatch.RemapBindings(Compiler.CompileNative(fs, fragment: true), 0, 0, MetalShaderLayout.SetStride);
        if (bindless) f = SpirvPatch.BindlessFetchImages(f, Frame.NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{name}.vert.spv"), v);
            File.WriteAllBytes(Path.Combine(dir, $"{name}.frag.spv"), f);
        }
        var rv = SpirvReflection.Parse(v);
        var rf = SpirvReflection.Parse(f);
        foreach (var block in rv.Blocks.Concat(rf.Blocks))
        {
            if (block.Kind == BlockKind.PushConstant && block.Size > pushConstantBytes)
            {
                throw new InvalidOperationException(
                    $"{name}: push-constant block '{block.Name}' is {block.Size} bytes, the layout's range {pushConstantBytes}");
            }
        }

        var info = new ProgramInfo
        {
            Index = _programs.Count, Name = name, Model = ShaderModel.Native, VertexCode = v, FragmentCode = f,
            VertexReflection = rv, FragmentReflection = rf, PushConstantBytes = pushConstantBytes, NeutralSets = setLayouts,
        };
        uint? tableSet = bindless ? Frame.NativeShaders.BindlessSet : null;
        var vertexMsl = MslTranslator.Translate(v, "vertex_main", ExecutionModel.Vertex, argumentBufferSet: tableSet);
        var fragmentMsl = MslTranslator.Translate(f, "fragment_main", ExecutionModel.Fragment, argumentBufferSet: tableSet);
        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllText(Path.Combine(dump, $"{name}.vert.msl"), vertexMsl);
            File.WriteAllText(Path.Combine(dump, $"{name}.frag.msl"), fragmentMsl);
        }
        var program = new MetalProgram(info, Stage(v, vertexMsl, "vertex_main", name), vertexMsl, Stage(f, fragmentMsl, "fragment_main", name),
            fragmentMsl, bindless);
        if (BiasFreeSource(fs) is { } biasFree)
        {
            var bf = SpirvPatch.RemapBindings(Compiler.CompileNative(biasFree, fragment: true), 0, 0, MetalShaderLayout.SetStride);
            if (bindless) bf = SpirvPatch.BindlessFetchImages(bf, Frame.NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
            program.BiasFreeFragment = BiasFreeStage(bf, fragmentMsl, tableSet, name);
        }
        _programs.Add(program);
        return new GpuProgram(info.Index, info);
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
        }

        Compiler.PrecompileNative(stages);
    }

    /// <inheritdoc/>
    public void PrecompileBatch(
        IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> native,
        IReadOnlyList<(string VertexGlsl, string ControlGlsl, string EvaluationGlsl, string FragmentGlsl)> tessellated,
        IReadOnlyList<string> compute,
        IReadOnlyList<(string VertexGlsl, string FragmentGlsl)> legacy,
        Action<int, int>? progress = null,
        bool bindless = true)
    {
        var stages = new List<(string Glsl, string Stage)>(native.Count * 2 + compute.Count);
        for (int i = 0; i < native.Count; i++)
        {
            var (vs, fs) = InterfaceLocations.Apply(native[i].VertexGlsl, native[i].FragmentGlsl);
            if (bindless)
            {
                vs = MetalShaderLayout.RewriteBindless(vs);
                fs = MetalShaderLayout.RewriteBindless(fs);
            }

            stages.Add((vs, "vertex"));
            stages.Add((fs, "fragment"));
        }

        for (int i = 0; i < compute.Count; i++) stages.Add((compute[i], "compute"));

        Compiler.PrecompileBatch(stages, legacy, progress);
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
    /// A stage of the program <paramref name="name"/>: its MSL compiles into a library in the background (with the fast-math override, or strict
    /// math when <paramref name="spirv"/>/<paramref name="msl"/> require it); the stage's entry point throws Metal's error when it did not
    /// compile, or when the MSL has no <paramref name="entry"/>.
    /// </summary>
    MetalStage Stage(byte[] spirv, string msl, string entry, string name) =>
        new(_device, msl, entry, name, FastMath, MetalShaderLayout.NeedsStrictMath(spirv, msl));

    #endregion
}
