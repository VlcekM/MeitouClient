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
/// SPIR-V (the fragment stage's bindings at 0 — Metal's stages have their own binding tables, so the
/// Vulkan scheme's 32 offset is not needed), spirv-cross translates it to MSL in process, and Metal
/// compiles the source.
/// </summary>
public sealed class MetalShaders : IGpuShaders
{
    #region Binding layout

    /// <summary>
    /// Metal's stages have one binding table per kind (<c>[[buffer(n)]]</c>, <c>[[texture(n)]]</c>), and its mapping is by
    /// the binding decoration alone — set included, since sets are not namespaced (docs/metal-backend.md). Every resource's
    /// binding flattens to base + set × stride + binding, both in the SPIR-V before the translation and in the runtime
    /// binds (<see cref="MetalCommandList"/>), so the two agree. The vertex stage's base leaves the indices below it to the
    /// vertex buffers (the pipeline's slots, Vulkan's own numbers: <see cref="MetalPipelines.VertexDescriptor"/>); its top
    /// index belongs to the push constants (<see cref="MslTranslator.PushConstantBinding"/>).
    /// </summary>
    internal const uint SetStride = 8;
    /// <summary>
    /// The vertex stage's first buffer index for blocks; the indices below it are the vertex buffers'.
    /// </summary>
    internal const uint VertexBlockBase = 16;

    /// <summary>
    /// A slot's index in its stage's MSL table. The bases are per kind (Metal has one table per kind and only the
    /// buffer tables carry the vertex buffers): a vertex module's buffers shift by <see cref="VertexBlockBase"/>, its images
    /// and samplers — and the fragment stage's everything — flatten from 0.
    /// </summary>
    internal static uint Flatten(GpuSlotKind kind, GpuStage stages, uint set, uint binding) =>
        (stages.HasFlag(GpuStage.Vertex) && kind is GpuSlotKind.UniformBuffer or GpuSlotKind.StorageBuffer ? VertexBlockBase : 0)
        + set * SetStride + binding;

    #endregion

    #region Bindless table (docs/metal-backend.md, "the bindless table")

    /// <summary>
    /// The Metal table's capacities per kind (<see cref="BindlessKind"/> order). The rewrite sizes the argument
    /// buffer's arrays with them so the ids stay in order and within the argument buffer's limits; the runtime's table
    /// mirrors them (<see cref="MetalBindlessTable"/>). 2D textures get most of the room, as the Vulkan table's shares do.
    /// </summary>
    internal static readonly uint[] TableCapacity = [2048, 512, 128, 128, 128, 128, 64];

    /// <summary>
    /// The argument buffer's members' offsets, in entries (8 bytes each), by kind: the arrays follow one another in
    /// binding order (every texture array, then every sampler array). Metal lays the members out sequentially from 0 — the
    /// <c>[[id]]</c> decorations the MSL carries do not move them (verified with the pipeline reflection).
    /// </summary>
    static readonly uint[] TablePrefix = Prefix();

    /// <summary>
    /// All the texture arrays' total: where the sampler arrays begin.
    /// </summary>
    internal static readonly uint TableTotal = Total();

    /// <summary>
    /// The argument buffer entry of kind <paramref name="kind"/>'s first texture (an entry is 8 bytes).
    /// </summary>
    internal static uint TableTextureId(int kind) => TablePrefix[kind];

    /// <summary>
    /// The argument buffer's id of kind <paramref name="kind"/>'s first sampler (the sampler arrays come after all the textures).
    /// </summary>
    internal static uint TableSamplerId(int kind) => TableTotal + TableTextureId(kind);

    /// <summary>
    /// The MSL's <c>[[id]]</c> of a kind's first texture array and first sampler array (the set's base plus the binding).
    /// </summary>
    internal static uint TableTextureBinding(int kind) => (uint)(SetStride * Frame.NativeShaders.BindlessSet) + TablePrefix[kind];
    /// <summary>
    /// The MSL's <c>[[id]]</c> of a kind's first sampler array: its texture array's plus <see cref="TableTotal"/>.
    /// </summary>
    internal static uint TableSamplerBinding(int kind) => TableTextureBinding(kind) + TableTotal;

    /// <summary>
    /// Which array a member at an argument buffer id is: its kind and whether it is the sampler array (null: not the table's).
    /// </summary>
    internal static (int Kind, bool Sampler)? TableKindOf(uint id)
    {
        for (int k = 0; k < TableCapacity.Length; k++)
        {
            if (id == TableTextureBinding(k)) return (k, false);
            if (id == TableSamplerBinding(k)) return (k, true);
        }
        return null;
    }

    /// <summary>
    /// Whether a kind's entries have a sampler array in the MSL (every kind but the integer ones: their fetches never read one).
    /// </summary>
    internal static bool HasSamplers(int kind) => kind != (int)BindlessKind.UintTexture2D && kind != (int)BindlessKind.IntTexture2D;

    /// <summary>
    /// The Metal form of a native program's bindless set: every array the shared text declares unsized (<see cref="BindlessTable.Declarations"/>)
    /// gets the table's capacity. spirv-cross has no place for runtime-sized combined arrays in an argument buffer, and GLSL has no
    /// separate integer or depth texture type (so the float kinds could only be split at their uses, where GLSL's "a sampler constructor
    /// stands at the point of use" rule breaks the functions that take one as a parameter). Instead the SPIR-V patch
    /// (<see cref="SpirvPatch.BindlessFetchImages"/>) splits every combined array into a plain image array and a parallel sampler array
    /// (the integer kinds have no sampler: their fetches never read one): the MSL gets separate arrays and per-entry samplers, and the
    /// use sites — loads, compares, the functions that pass a sampler on — take the two members they need.
    /// </summary>
    static string RewriteBindless(string glsl)
    {
        uint[] cap = TableCapacity, prefix = TablePrefix;
        for (int k = 0; k < cap.Length; k++)
        {
            string decl = $"layout(set = {Frame.NativeShaders.BindlessSet}, binding = {k}) uniform " +
                $"{BindlessTable.GlslTypes[k]} {BindlessTable.GlslArrays[k]}[];";

            // A stage that does not include the table's text (the host's test programs) has nothing to rewrite.
            if (!glsl.Contains(decl)) continue;
            string sized = $"layout(set = {Frame.NativeShaders.BindlessSet}, binding = {prefix[k]}) uniform " +
                $"{BindlessTable.GlslTypes[k]} {BindlessTable.GlslArrays[k]}[{cap[k]}];";
            glsl = glsl.Replace(decl, sized);
        }
        return glsl;
    }

    /// <summary>
    /// Each kind's first entry in the argument buffer: the running sum of <see cref="TableCapacity"/>.
    /// </summary>
    static uint[] Prefix()
    {
        var prefix = new uint[TableCapacity.Length];
        uint sum = 0;
        for (int k = 0; k < prefix.Length; k++)
        {
            prefix[k] = sum;
            sum += TableCapacity[k];
        }

        return prefix;
    }

    /// <summary>
    /// The sum of <see cref="TableCapacity"/>.
    /// </summary>
    static uint Total()
    {
        uint total = 0;
        foreach (uint c in TableCapacity) total += c;
        return total;
    }

    #endregion

    #region Programs

    /// <summary>
    /// Diagnostic A/B: Metal's fast-math compile option (<c>MEITOU_METAL_FAST_MATH</c>). Unset (null) leaves Metal's default (which is fast math on);
    /// 1 and 0 force it on or off. The default must not be changed until the terrain and scene pictures have been compared.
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
    /// The compiler the programs go through: Metal's own options (per-stage bindings at 0, no cache shared with Vulkan's; no
    /// <c>DepthReversed</c>: Metal's scene depth is conventional).
    /// </summary>
    public GlslProgramCompiler Compiler { get; } = new(new ShaderCompileOptions { FragmentBindingBase = 0, UseDiskCache = false });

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
            VertexBlockBase, 0, SetStride);
        byte[] f = SpirvPatch.RemapBindings(c.Fragment.DefaultBlock is null ? c.FragmentSpirv : SpirvPatch.MoveDefaultBlock(c.FragmentSpirv, 1), 0, 0,
            SetStride);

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
        var program = new MetalProgram(info, Stage(vertexMsl, "vertex_main", name), vertexMsl, Stage(fragmentMsl, "fragment_main", name),
            fragmentMsl, false);
        if (BiasFreeSource(fragmentGlsl) is { } biasFree)
        {
            var b = Compiler.Compile(vertexGlsl, biasFree);
            var spirv = b.Fragment.DefaultBlock is null ? b.FragmentSpirv : SpirvPatch.MoveDefaultBlock(b.FragmentSpirv, 1);
            byte[] bf = SpirvPatch.RemapBindings(spirv, 0, 0, SetStride);
            program.BiasFreeFragment = BiasFreeStage(bf, fragmentMsl, null, name);
        }
        _programs.Add(program);
        return new GpuProgram(info.Index, info);
    }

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
        return Stage(msl, "fragment_main", name + " bias-free");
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
    /// A compute program, its set <paramref name="discreteSet"/> (when given) as plain bindings and the others as argument buffers.
    /// </summary>
    GpuProgram Compute(string glsl, string name, uint? discreteSet, GpuSetLayout[] extraSets)
    {
        bool bindless = extraSets.Any(s => s.IsBindless);
        var code = Compiler.CompileCompute(bindless ? RewriteBindless(glsl) : glsl);

        // The table's ids are the flattened ones the graphics stages use (set x SetStride + binding: MetalTableLayout finds its arrays by them);
        // set 0's bindings stay as they are.
        if (bindless)
        {
            var remapped = SpirvPatch.RemapBindings(code, 0, 0, SetStride);
            code = SpirvPatch.BindlessFetchImages(remapped, Frame.NativeShaders.BindlessSet, TableTotal);
        }

        var r = SpirvReflection.Parse(code);
        uint pc = (uint)(r.Blocks.FirstOrDefault(b => b.Kind == BlockKind.PushConstant)?.Size ?? 0);
        var info = new ProgramInfo
        {
            Index = _programs.Count, Name = name, Model = ShaderModel.Compute, ComputeCode = code, ComputeReflection = r,
            PushConstantBytes = pc, NeutralSets = [GpuSetLayout.Written([]), .. extraSets],
        };
        var threads = LocalSize(glsl);
        var msl = MslTranslator.Translate(code, "compute_main", ExecutionModel.GLCompute, argumentBufferSet: Frame.NativeShaders.BindlessSet,
            discreteSet: discreteSet);
        int[] samplerSlots = [];
        if (discreteSet is not null) msl = MslTranslator.DenseSamplers(msl, out samplerSlots);
        if (Environment.GetEnvironmentVariable("MEITOU_METAL_DUMP") is { } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllBytes(Path.Combine(dump, $"{name}.comp.spv"), code);
            File.WriteAllText(Path.Combine(dump, $"{name}.comp.msl"), msl);
        }
        _programs.Add(new MetalProgram(info, Stage(msl, "compute_main", name), msl, threads) { SamplerSlots = samplerSlots });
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
            vs = RewriteBindless(vs);
            fs = RewriteBindless(fs);
        }

        Compiler.PrecompileNative([(vs, "vertex"), (fs, "fragment")]);
        var v = SpirvPatch.RemapBindings(Compiler.CompileNative(vs, fragment: false), VertexBlockBase, 0, SetStride);
        if (bindless) v = SpirvPatch.BindlessFetchImages(v, Frame.NativeShaders.BindlessSet, TableTotal);
        var f = SpirvPatch.RemapBindings(Compiler.CompileNative(fs, fragment: true), 0, 0, SetStride);
        if (bindless) f = SpirvPatch.BindlessFetchImages(f, Frame.NativeShaders.BindlessSet, TableTotal);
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
        var program = new MetalProgram(info, Stage(vertexMsl, "vertex_main", name), vertexMsl, Stage(fragmentMsl, "fragment_main", name),
            fragmentMsl, bindless);
        if (BiasFreeSource(fs) is { } biasFree)
        {
            var bf = SpirvPatch.RemapBindings(Compiler.CompileNative(biasFree, fragment: true), 0, 0, SetStride);
            if (bindless) bf = SpirvPatch.BindlessFetchImages(bf, Frame.NativeShaders.BindlessSet, TableTotal);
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
                vs = RewriteBindless(vs);
                fs = RewriteBindless(fs);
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
                vs = RewriteBindless(vs);
                fs = RewriteBindless(fs);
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
    /// A stage of the program <paramref name="name"/>: its MSL compiles into a library in the background (with the fast-math override); the
    /// stage's entry point throws Metal's error when it did not compile, or when the MSL has no <paramref name="entry"/>.
    /// </summary>
    MetalStage Stage(string msl, string entry, string name) => new(_device, msl, entry, name, FastMath);

    #endregion
}
