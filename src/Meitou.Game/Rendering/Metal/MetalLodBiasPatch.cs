using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// Rewrites post-<see cref="Gpu.BindlessImageSplit"/> fragment SPIR-V for Metal so bindless 2D and 2D-array colour/normal samples
/// apply the upscaler's negative LOD bias (Metal <c>MTLSamplerDescriptor</c> has no <c>mipLodBias</c>, docs/metal-backend.md "The bindless table").
/// Declares a 2-float uniform block <c>(bias, gradScale = exp2(bias))</c> at a discrete descriptor set and binding:
/// <list type="bullet">
/// <item><c>OpImageSampleImplicitLod</c> (GLSL <c>texture</c>): adds <c>Bias</c> (accumulating onto any existing bias such as hair).</item>
/// <item><c>OpImageSampleExplicitLod</c> with <c>Grad</c> (GLSL <c>textureGrad</c>): scales <c>dx</c>/<c>dy</c> by <c>gradScale</c>.</item>
/// <item><c>textureLod</c>, <c>texelFetch</c>, shadows (<c>Depth == 1</c>), cubes (<c>Dim != 2D</c>) and integer textures stay untouched.</item>
/// </list>
/// Runs only during Metal MSL translation, so Vulkan SPIR-V and shader caches never see it and never double-bias.
/// </summary>
internal sealed class MetalLodBiasPatch
{
    #region SPIR-V opcodes and masks

    /// <summary>
    /// SPIR-V opcodes read or emitted by the patch.
    /// </summary>
    const uint OpEntryPoint = 15, OpTypeInt = 21, OpTypeFloat = 22, OpTypeVector = 23, OpTypeImage = 25, OpTypeSampledImage = 27,
        OpTypeStruct = 30, OpTypePointer = 32, OpConstant = 43, OpFunction = 54, OpVariable = 59, OpLoad = 61, OpAccessChain = 65,
        OpDecorate = 71, OpMemberDecorate = 72, OpSampledImage = 86, OpImageSampleImplicitLod = 87, OpImageSampleExplicitLod = 88,
        OpFConvert = 115, OpFAdd = 129, OpVectorTimesScalar = 142;

    /// <summary>
    /// SPIR-V decorations, storage class and image operand bits.
    /// </summary>
    const uint DecorationBlock = 2, DecorationBinding = 33, DecorationDescriptorSet = 34, DecorationOffset = 35,
        StorageUniform = 2, Dim2D = 1, ImageOperandBias = 0x01, ImageOperandLod = 0x02, ImageOperandGrad = 0x04;

    /// <summary>
    /// SPIR-V 1.4 version word: from 1.4 onward <c>OpEntryPoint</c> must list every referenced global variable (including <c>Uniform</c>).
    /// </summary>
    const uint Spirv14 = 0x00010400;

    #endregion

    #region State

    /// <summary>
    /// Input module copy.
    /// </summary>
    readonly byte[] _copy;

    /// <summary>
    /// Discrete descriptor set and binding for the injected <c>(bias, gradScale)</c> uniform block.
    /// </summary>
    readonly uint _lodSet, _lodBinding;

    /// <summary>
    /// Type ids declared in the module (used to identify value-producing instructions).
    /// </summary>
    readonly HashSet<uint> _knownTypes = [];

    /// <summary>
    /// Float scalar type ids (32-bit and 16-bit).
    /// </summary>
    readonly HashSet<uint> _floatScalars = [];

    /// <summary>
    /// Vector type id -> component scalar type id.
    /// </summary>
    readonly Dictionary<uint, uint> _vecElement = [];

    /// <summary>
    /// Eligible <c>OpTypeImage</c> ids: float, 2D (or 2D array), non-depth, non-MSAA, sampled.
    /// </summary>
    readonly HashSet<uint> _eligibleImages = [];

    /// <summary>
    /// Eligible <c>OpTypeSampledImage</c> ids wrapping an eligible image.
    /// </summary>
    readonly HashSet<uint> _eligibleSampledTypes = [];

    /// <summary>
    /// <c>OpSampledImage</c> result ids whose type is in <see cref="_eligibleSampledTypes"/>.
    /// </summary>
    readonly HashSet<uint> _eligibleSampledIds = [];

    /// <summary>
    /// Value id -> SPIR-V result type id (for inspecting existing <c>Bias</c> and <c>Grad</c> operand types).
    /// </summary>
    readonly Dictionary<uint, uint> _resultTypes = [];

    /// <summary>
    /// Existing or newly allocated scalar, vector and constant ids.
    /// </summary>
    uint _float32Type, _float16Type, _uint32Type, _vec2Float32Type, _constZeroUint, _constOneUint;

    /// <summary>
    /// Whether any eligible implicit or explicit-gradient sample was found.
    /// </summary>
    bool _hasImplicit, _hasGrad;

    /// <summary>
    /// Whether missing scalar or constant declarations must be emitted.
    /// </summary>
    bool _needFloat32, _needUint32, _needConstZero, _needConstOne;

    /// <summary>
    /// Next fresh SPIR-V id above the module's bound, and the injected uniform block's ids.
    /// </summary>
    uint _next, _lodStruct, _lodPtr, _floatUniformPtr, _lodVar;

    /// <summary>
    /// Whether decorations and type/variable declarations have been emitted during rebuild.
    /// </summary>
    bool _decorated, _declared;

    /// <summary>
    /// Rebuilt SPIR-V word stream.
    /// </summary>
    List<uint> _list = null!;

    #endregion

    #region Entry point

    /// <summary>
    /// Creates a patcher for <paramref name="spirv"/> targeting discrete <paramref name="lodSet"/> and <paramref name="lodBinding"/>.
    /// </summary>
    MetalLodBiasPatch(byte[] spirv, uint lodSet, uint lodBinding)
    {
        _copy = (byte[])spirv.Clone();
        _lodSet = lodSet;
        _lodBinding = lodBinding;
    }

    /// <summary>
    /// Applies bindless LOD bias patching to fragment SPIR-V <paramref name="spirv"/>. Returns the original buffer and
    /// <c>Patched = false</c> when the module has no eligible 2D/2D-array bindless samples.
    /// </summary>
    public static (byte[] Spirv, bool Patched) Apply(byte[] spirv, uint lodSet, uint lodBinding)
    {
        var patch = new MetalLodBiasPatch(spirv, lodSet, lodBinding);
        return patch.Run();
    }

    /// <summary>
    /// Scans, plans ids, and rebuilds the module when at least one eligible bindless sample exists.
    /// </summary>
    (byte[] Spirv, bool Patched) Run()
    {
        var w = MemoryMarshal.Cast<byte, uint>(_copy.AsSpan());
        if (w.Length < 5) return (_copy, false);

        Scan(w);
        if (!_hasImplicit && !_hasGrad) return (_copy, false);

        Plan(w[3]);
        return (Rebuild(w), true);
    }

    #endregion

    #region Scan and plan

    /// <summary>
    /// Pass 1: collects scalar/vector/image types, <c>OpSampledImage</c> pairs and eligible sample instructions.
    /// </summary>
    void Scan(Span<uint> w)
    {
        for (int i = 5; i < w.Length;)
        {
            uint op = w[i] & 0xFFFF, count = w[i] >> 16;
            if (count == 0 || i + count > w.Length) break;

            var a = w.Slice(i + 1, (int)count - 1);
            if (op is >= 19 and <= 39 && a.Length >= 1) _knownTypes.Add(a[0]);
            if (op == OpTypeInt && count == 4 && a[1] == 32 && a[2] == 0) _uint32Type = a[0];
            else if (op == OpTypeFloat && count == 3)
            {
                _floatScalars.Add(a[0]);
                if (a[1] == 32) _float32Type = a[0];
                else if (a[1] == 16) _float16Type = a[0];
            }
            else if (op == OpTypeVector && count == 4)
            {
                _vecElement[a[0]] = a[1];
                if (a[1] == _float32Type && a[2] == 2) _vec2Float32Type = a[0];
            }
            else if (op == OpTypeImage && count >= 8)
            {
                if (_floatScalars.Contains(a[1]) && a[2] == Dim2D && a[3] == 0 && a[5] == 0 && a[6] == 1)
                    _eligibleImages.Add(a[0]);
            }
            else if (op == OpTypeSampledImage && count == 3 && _eligibleImages.Contains(a[1]))
                _eligibleSampledTypes.Add(a[0]);
            else if (op == OpConstant && count == 4 && _uint32Type != 0 && a[0] == _uint32Type)
            {
                if (a[2] == 0) _constZeroUint = a[1];
                else if (a[2] == 1) _constOneUint = a[1];
            }
            else if (op == OpSampledImage && count == 5 && _eligibleSampledTypes.Contains(a[0]))
                _eligibleSampledIds.Add(a[1]);
            else if (op == OpImageSampleImplicitLod && count >= 5 && _eligibleSampledIds.Contains(a[2]))
                _hasImplicit = true;
            else if (op == OpImageSampleExplicitLod && count >= 8 && _eligibleSampledIds.Contains(a[2]) && (a[4] & ImageOperandGrad) != 0)
                _hasGrad = true;

            if (a.Length >= 2 && _knownTypes.Contains(a[0])) _resultTypes[a[1]] = a[0];
            i += (int)count;
        }
    }

    /// <summary>
    /// Allocates fresh ids for the injected uniform block and any missing scalar/constant declarations.
    /// </summary>
    void Plan(uint bound)
    {
        _next = bound;
        if (_float32Type == 0) (_float32Type, _needFloat32) = (_next++, true);
        if (_uint32Type == 0) (_uint32Type, _needUint32) = (_next++, true);
        if (_constZeroUint == 0) (_constZeroUint, _needConstZero) = (_next++, true);
        if (_constOneUint == 0) (_constOneUint, _needConstOne) = (_next++, true);
        _lodStruct = _next++;
        _lodPtr = _next++;
        _floatUniformPtr = _next++;
        _lodVar = _next++;
    }

    #endregion

    #region Rebuild

    /// <summary>
    /// Pass 2: copies the module, injects the discrete uniform block, and rewrites eligible sample instructions.
    /// </summary>
    byte[] Rebuild(Span<uint> w)
    {
        bool spirv14 = w[1] >= Spirv14;
        _list = new List<uint>(w.Length + 128) { w[0], w[1], w[2], w[3], w[4] };
        for (int i = 5; i < w.Length;)
        {
            uint op = w[i] & 0xFFFF, count = w[i] >> 16;
            if (count == 0 || i + count > w.Length) break;

            var a = w.Slice(i + 1, (int)count - 1);
            if (!_decorated && op is >= 19 and <= 59) EmitDecorations();
            if (!_declared && op == OpFunction) EmitDeclarations();

            if (op == OpEntryPoint && spirv14)
            {
                var entry = w.Slice(i, (int)count).ToArray().ToList();
                entry.Add(_lodVar);
                entry[0] = OpEntryPoint | ((uint)entry.Count << 16);
                _list.AddRange(entry);
            }
            else if (op == OpImageSampleImplicitLod && count >= 5 && _eligibleSampledIds.Contains(a[2]))
                EmitImplicitBias(w.Slice(i, (int)count), a);
            else if (op == OpImageSampleExplicitLod && count >= 8 && _eligibleSampledIds.Contains(a[2]) && (a[4] & ImageOperandGrad) != 0)
                EmitExplicitGradScale(w.Slice(i, (int)count), a);
            else
                _list.AddRange(w.Slice(i, (int)count).ToArray());

            i += (int)count;
        }

        uint[] outWords = [.. _list];
        outWords[3] = _next;
        return MemoryMarshal.AsBytes(outWords.AsSpan()).ToArray();
    }

    /// <summary>
    /// Emits <c>Block</c>, member <c>Offset</c>, <c>DescriptorSet</c>, and <c>Binding</c> decorations in the annotations section.
    /// </summary>
    void EmitDecorations()
    {
        _decorated = true;
        _list.AddRange([OpDecorate | (3u << 16), _lodStruct, DecorationBlock]);
        _list.AddRange([OpMemberDecorate | (5u << 16), _lodStruct, 0u, DecorationOffset, 0u]);
        _list.AddRange([OpMemberDecorate | (5u << 16), _lodStruct, 1u, DecorationOffset, 4u]);
        _list.AddRange([OpDecorate | (4u << 16), _lodVar, DecorationDescriptorSet, _lodSet]);
        _list.AddRange([OpDecorate | (4u << 16), _lodVar, DecorationBinding, _lodBinding]);
    }

    /// <summary>
    /// Emits any missing scalar/constant declarations and the discrete <c>Uniform</c> block variable right before the first function.
    /// </summary>
    void EmitDeclarations()
    {
        _declared = true;
        if (_needFloat32) _list.AddRange([OpTypeFloat | (3u << 16), _float32Type, 32u]);
        if (_needUint32) _list.AddRange([OpTypeInt | (4u << 16), _uint32Type, 32u, 0u]);
        if (_needConstZero) _list.AddRange([OpConstant | (4u << 16), _uint32Type, _constZeroUint, 0u]);
        if (_needConstOne) _list.AddRange([OpConstant | (4u << 16), _uint32Type, _constOneUint, 1u]);
        _list.AddRange([OpTypeStruct | (4u << 16), _lodStruct, _float32Type, _float32Type]);
        _list.AddRange([OpTypePointer | (4u << 16), _lodPtr, StorageUniform, _lodStruct]);
        _list.AddRange([OpTypePointer | (4u << 16), _floatUniformPtr, StorageUniform, _float32Type]);
        _list.AddRange([OpVariable | (4u << 16), _lodPtr, _lodVar, StorageUniform]);
    }

    /// <summary>
    /// Loads a 32-bit float member (<paramref name="memberConst"/> = 0 for <c>bias</c>, 1 for <c>gradScale</c>) from <see cref="_lodVar"/>.
    /// </summary>
    uint EmitLoadMember(uint memberConst)
    {
        uint ptr = _next++, val = _next++;
        _list.AddRange([OpAccessChain | (5u << 16), _floatUniformPtr, ptr, _lodVar, memberConst]);
        _list.AddRange([OpLoad | (4u << 16), _float32Type, val, ptr]);
        return val;
    }

    /// <summary>
    /// Rewrites an eligible <c>OpImageSampleImplicitLod</c> to apply (or add onto an existing) <c>ImageOperands.Bias</c>.
    /// </summary>
    void EmitImplicitBias(Span<uint> instr, Span<uint> a)
    {
        uint bias = EmitLoadMember(_constZeroUint);
        if (instr.Length == 5)
        {
            _list.AddRange([OpImageSampleImplicitLod | (7u << 16), a[0], a[1], a[2], a[3], ImageOperandBias, bias]);
            return;
        }

        uint mask = a[4];
        if ((mask & ImageOperandBias) == 0)
        {
            uint newCount = (uint)instr.Length + 1;
            _list.AddRange([OpImageSampleImplicitLod | (newCount << 16), a[0], a[1], a[2], a[3], mask | ImageOperandBias, bias]);
            for (int k = 5; k < a.Length; k++) _list.Add(a[k]);
            return;
        }

        // Accumulate onto any pre-existing bias operand (e.g. CharacterShaders.hairTex passes m.hairColour.w).
        uint existing = a[5];
        if (_float16Type != 0 && _resultTypes.TryGetValue(existing, out uint existingType) && existingType == _float16Type)
        {
            uint widened = _next++;
            _list.AddRange([OpFConvert | (4u << 16), _float32Type, widened, existing]);
            existing = widened;
        }

        uint sum = _next++;
        _list.AddRange([OpFAdd | (5u << 16), _float32Type, sum, existing, bias]);
        var words = instr.ToArray();
        words[6] = sum;
        _list.AddRange(words);
    }

    /// <summary>
    /// Rewrites an eligible <c>OpImageSampleExplicitLod</c> carrying <c>ImageOperands.Grad</c> by scaling <c>dx</c> and <c>dy</c> by
    /// <c>gradScale = exp2(bias)</c>.
    /// </summary>
    void EmitExplicitGradScale(Span<uint> instr, Span<uint> a)
    {
        uint mask = a[4];
        int idx = 5;
        if ((mask & ImageOperandBias) != 0) idx++;
        if ((mask & ImageOperandLod) != 0) idx++;
        if (idx + 1 >= a.Length)
        {
            _list.AddRange(instr.ToArray());
            return;
        }

        uint dx = a[idx], dy = a[idx + 1];
        uint vecType = _resultTypes.TryGetValue(dx, out uint resolved) ? resolved : _vec2Float32Type;
        if (vecType == 0)
        {
            _list.AddRange(instr.ToArray());
            return;
        }

        uint scale = EmitLoadMember(_constOneUint);
        if (_float16Type != 0 && _vecElement.TryGetValue(vecType, out uint elemType) && elemType == _float16Type)
        {
            uint narrowed = _next++;
            _list.AddRange([OpFConvert | (4u << 16), _float16Type, narrowed, scale]);
            scale = narrowed;
        }

        uint dxScaled = _next++, dyScaled = _next++;
        _list.AddRange([OpVectorTimesScalar | (5u << 16), vecType, dxScaled, dx, scale]);
        _list.AddRange([OpVectorTimesScalar | (5u << 16), vecType, dyScaled, dy, scale]);

        var words = instr.ToArray();
        words[idx + 1] = dxScaled;
        words[idx + 2] = dyScaled;
        _list.AddRange(words);
    }

    #endregion
}
