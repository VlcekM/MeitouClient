using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Silk.NET.SPIRV;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// The numbers the Metal backend's shaders and binds agree on, and a compute kernel's translation to MSL. Nothing here touches the Metal API,
/// so every platform compiles it (the csproj keeps this file and <see cref="MslTranslator"/> where the backend is left out) and the kernel
/// translation is tested off macOS too.
/// </summary>
internal static class MetalShaderLayout
{
    #region Binding layout

    /// <summary>
    /// Metal's stages have one binding table per kind (<c>[[buffer(n)]]</c>, <c>[[texture(n)]]</c>), and its mapping is by
    /// the binding decoration alone — set included, since sets are not namespaced (docs/metal-backend.md). Every resource's
    /// binding flattens to base + set × stride + binding, both in the SPIR-V before the translation and in the runtime
    /// binds (<c>MetalCommandList</c>), so the two agree. The vertex stage's base leaves the indices below it to the
    /// vertex buffers (the pipeline's slots, Vulkan's own numbers: <c>MetalPipelines.VertexDescriptor</c>); its top
    /// index belongs to the push constants (<see cref="MslTranslator.PushConstantBinding"/>).
    /// </summary>
    internal const uint SetStride = 8;
    /// <summary>
    /// The vertex stage's first buffer index for blocks; the indices below it are the vertex buffers'.
    /// </summary>
    internal const uint VertexBlockBase = 16;

    /// <summary>
    /// The set-0 binding base glslang assigns to a legacy fragment stage (<see cref="ShaderCompileOptions.FragmentBindingBase"/>): keeps vertex
    /// (0..31) and fragment (32..) set-0 bindings disjoint in <see cref="LegacyProgram"/>'s flat binding list, while Metal's fragment SPIR-V and
    /// encoder binds shift set-0 bindings back to 0 so they fit within Metal's 16-sampler table.
    /// </summary>
    internal const uint LegacyFragmentBase = 32;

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
    /// mirrors them (<c>MetalBindlessTable</c>). 2D textures get most of the room, as the Vulkan table's shares do.
    /// </summary>
    internal static readonly uint[] TableCapacity = [8192, 512, 128, 128, 128, 128, 64];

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
    internal static string RewriteBindless(string glsl)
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

    #region Compute translation

    /// <summary>
    /// The texture indices of a compute stage, and its buffer indices up to the push constants'.
    /// </summary>
    const int PlainSlots = 31;

    /// <summary>
    /// A compute kernel's SPIR-V and MSL as the backend runs it.
    /// </summary>
    /// <param name="Code">The SPIR-V, the table's bindings flattened.</param>
    /// <param name="Reflection"><paramref name="Code"/>'s reflection.</param>
    /// <param name="Msl">The MSL.</param>
    /// <param name="SamplerSlots">Each binding's sampler index where set 0 is plain bindings (<see cref="MslTranslator.DenseSamplers"/>).</param>
    /// <param name="PlainBindings">Whether set 0 is plain bindings.</param>
    internal readonly record struct ComputeTranslation(byte[] Code, ShaderReflection Reflection, string Msl, int[] SamplerSlots, bool PlainBindings);

    /// <summary>
    /// A compute kernel translated for Metal: its set <paramref name="discreteSet"/> (when given) as plain bindings and the others as argument
    /// buffers. A set 0 with a combined image sampler is plain bindings in any case: this spirv-cross fails on one in an argument buffer
    /// ("nullptr"). <paramref name="bindless"/>: the kernel reads the bindless table.
    /// </summary>
    internal static ComputeTranslation TranslateCompute(GlslProgramCompiler compiler, string glsl, uint? discreteSet, bool bindless)
    {
        var code = compiler.CompileCompute(bindless ? RewriteBindless(glsl) : glsl);

        // The table's ids are the flattened ones the graphics stages use (set x SetStride + binding: MetalTableLayout finds its arrays by them);
        // set 0's bindings stay as they are.
        if (bindless)
        {
            var remapped = SpirvPatch.RemapBindings(code, 0, 0, SetStride);
            code = SpirvPatch.BindlessFetchImages(remapped, Frame.NativeShaders.BindlessSet, TableTotal);
        }

        var r = SpirvReflection.Parse(code);
        if (r.Samplers.Any(s => s.Set == 0)) discreteSet ??= 0;
        if (discreteSet == 0) CheckPlainBindings(r, bindless);

        var msl = MslTranslator.Translate(code, "compute_main", ExecutionModel.GLCompute, argumentBufferSet: Frame.NativeShaders.BindlessSet,
            discreteSet: discreteSet);
        int[] samplerSlots = [];
        if (discreteSet is not null) msl = MslTranslator.DenseSamplers(msl, out samplerSlots);

        return new ComputeTranslation(code, r, msl, samplerSlots, discreteSet == 0);
    }

    /// <summary>
    /// Throws for a set 0 that Metal's fixed tables cannot hold as plain bindings: a texture or buffer binding past the table, a buffer on the
    /// push constants' index or (<paramref name="bindless"/>) the bindless table's, more samplers than the sampler table.
    /// </summary>
    static void CheckPlainBindings(ShaderReflection r, bool bindless)
    {
        var textures = r.Samplers.Where(s => s.Set == 0).Select(s => s.Binding);
        var images = r.StorageImages.Where(i => i.Set == 0).Select(i => i.Binding);

        foreach (int binding in textures.Concat(images))
        {
            if (binding >= PlainSlots)
                throw new InvalidOperationException($"a compute kernel's plain texture binding {binding} is past Metal's {PlainSlots} textures");
        }

        foreach (var block in r.Blocks.Where(b => b.Kind != BlockKind.PushConstant && b.Set == 0))
        {
            bool taken = block.Binding == MslTranslator.PushConstantBinding || bindless && block.Binding == MslTranslator.TableBinding;
            if (block.Binding >= PlainSlots || taken)
                throw new InvalidOperationException($"a compute kernel's plain buffer binding {block.Binding} ({block.Name}) is not free on Metal");
        }

        if (r.Samplers.Count(s => s.Set == 0) > 16)
            throw new InvalidOperationException("a compute kernel has more than Metal's 16 samplers in its plain set");
    }

    #endregion

    #region Compile options

    /// <summary>
    /// SPIR-V opcodes and decorations that require Metal's fast-math to stay off for a stage: <c>OpDecorate</c> (71) with <c>NoContraction</c>
    /// (42, GLSL <c>precise</c>), <c>OpIsNan</c> (156) and <c>OpIsInf</c> (157).
    /// </summary>
    const uint OpDecorate = 71, DecorationNoContraction = 42, OpIsNan = 156, OpIsInf = 157;

    /// <summary>
    /// Whether SPIR-V <paramref name="spirv"/> carries operations that Metal's default fast-math (<c>-ffast-math</c> / <c>-ffinite-math-only</c>)
    /// breaks: <c>OpIsNan</c>/<c>OpIsInf</c> (folded to <c>false</c>) or <c>OpDecorate ... NoContraction</c> (GLSL <c>precise</c>, which
    /// spirv-cross drops and fast-math contracts into FMA).
    /// </summary>
    internal static bool SpirvNeedsStrictMath(byte[] spirv)
    {
        var words = MemoryMarshal.Cast<byte, uint>(spirv);
        for (int i = 5; i < words.Length;)
        {
            uint opcode = words[i] & 0xFFFF, count = words[i] >> 16;
            if (count == 0 || count > (uint)(words.Length - i)) return false;
            if (opcode is OpIsNan or OpIsInf) return true;
            if (opcode == OpDecorate && count >= 3 && words[i + 2] == DecorationNoContraction) return true;
            i += (int)count;
        }

        return false;
    }

    /// <summary>
    /// Whether translated MSL <paramref name="msl"/> calls <c>isnan(</c> or <c>isinf(</c>, which Metal's fast-math folds to <c>false</c>.
    /// </summary>
    internal static bool MslUsesFiniteChecks(string msl) => ContainsCall(msl, "isnan(") || ContainsCall(msl, "isinf(");

    /// <summary>
    /// Whether a Metal stage translated from <paramref name="spirv"/> to <paramref name="msl"/> needs <c>FastMathEnabled = false</c> so NaN/Inf
    /// guards and GLSL <c>precise</c> (<c>NoContraction</c>) arithmetic are preserved, while leaving fast-math on for stages that do not use them.
    /// </summary>
    internal static bool NeedsStrictMath(byte[] spirv, string msl) => SpirvNeedsStrictMath(spirv) || MslUsesFiniteChecks(msl);

    /// <summary>
    /// Whether <paramref name="msl"/> contains a standalone call to <paramref name="call"/> (not preceded by an identifier character).
    /// </summary>
    static bool ContainsCall(string msl, string call)
    {
        int at = 0;

        while ((at = msl.IndexOf(call, at, StringComparison.Ordinal)) >= 0)
        {
            if (at == 0 || !IsIdentChar(msl[at - 1])) return true;
            at += call.Length;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="c"/> can precede a function name as part of a larger MSL identifier.
    /// </summary>
    static bool IsIdentChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    #endregion
}
