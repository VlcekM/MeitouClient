using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Gpu.Shaders;

/// <summary>
/// A SPIR-V module's relaxed-precision arithmetic (the <c>RelaxedPrecision</c> decorations glslang gives what the GLSL computes at
/// <c>mediump</c>) made 16-bit: SPIRV-Tools' optimizer, in the shaderc library the engine ships, as <c>spirv-opt</c> would run it. spirv-cross
/// writes an MSL <c>half</c> only for a 16-bit type, never for the decoration, so the compiler runs this on shaderc's module with
/// <see cref="ShaderCompileOptions.HalfPrecision"/> (docs/metal-backend.md "Half precision").
/// </summary>
public static unsafe class RelaxedToHalf
{
    /// <summary>
    /// The passes in order: the function-scope variables to SSA values first (the conversion changes values, not variables: a variable stays 32-bit
    /// and its every use is converted), then the relaxed operations to 16 bits with a conversion where they meet a 32-bit value.
    /// </summary>
    static readonly string[] Passes = ["--eliminate-local-single-store", "--eliminate-local-multi-store", "--convert-relaxed-to-half"];

    /// <summary>
    /// <c>RelaxedPrecision</c>'s decoration number and <c>OpDecorate</c>'s opcode.
    /// </summary>
    const uint DecorationRelaxedPrecision = 0, OpDecorate = 71;

    /// <summary>
    /// The optimizer's entry points (<c>spirv-tools/libspirv.h</c>).
    /// </summary>
    static readonly Lazy<Api> Native = new(LoadApi);

    /// <summary>
    /// Whether this system's shaderc library exports the optimizer: macOS's does, Windows' does not.
    /// </summary>
    internal static bool Available => NativeLibrary.TryGetExport(GlslProgramCompiler.ShadercLibrary, "spvOptimizerCreate", out _);

    /// <summary>
    /// The last message the optimizer gave on this thread.
    /// </summary>
    [ThreadStatic]
    static string? s_message;

    /// <summary>
    /// The module with its relaxed arithmetic in 16 bits; the module itself when nothing in it is relaxed.
    /// </summary>
    public static byte[] Apply(byte[] spirv)
    {
        ArgumentNullException.ThrowIfNull(spirv);
        if (!HasRelaxed(spirv)) return spirv;

        var api = Native.Value;
        nint optimizer = api.Create(api.Env);
        nint options = api.OptionsCreate();
        try
        {
            api.SetConsumer(optimizer, &Consume);
            api.OptionsSetRunValidator(options, 0);
            foreach (string pass in Passes) Register(api, optimizer, pass);

            return Run(api, optimizer, options, spirv);
        }
        finally
        {
            api.OptionsDestroy(options);
            api.Destroy(optimizer);
        }
    }

    /// <summary>
    /// Whether the module decorates anything <c>RelaxedPrecision</c>.
    /// </summary>
    public static bool HasRelaxed(byte[] spirv)
    {
        var w = MemoryMarshal.Cast<byte, uint>(spirv.AsSpan());
        for (int i = 5; i < w.Length;)
        {
            int count = (int)(w[i] >> 16);
            if (count == 0) return false;
            if ((w[i] & 0xFFFF) == OpDecorate && count == 3 && w[i + 2] == DecorationRelaxedPrecision) return true;
            i += count;
        }

        return false;
    }

    /// <summary>
    /// Adds the pass named by its <c>spirv-opt</c> flag.
    /// </summary>
    static void Register(Api api, nint optimizer, string pass)
    {
        nint flag = Marshal.StringToCoTaskMemUTF8(pass);
        try
        {
            if (api.RegisterPassFromFlag(optimizer, flag) == 0) throw new InvalidOperationException($"spirv-opt has no pass {pass}");
        }
        finally
        {
            Marshal.FreeCoTaskMem(flag);
        }
    }

    /// <summary>
    /// Runs the registered passes over the module.
    /// </summary>
    static byte[] Run(Api api, nint optimizer, nint options, byte[] spirv)
    {
        s_message = null;
        Binary* result = null;
        int status;
        fixed (byte* words = spirv) status = api.Run(optimizer, (uint*)words, (nuint)(spirv.Length / 4), &result, options);
        if (status != 0 || result is null)
            throw new InvalidOperationException($"spirv-opt could not make the relaxed arithmetic 16-bit ({status}): {s_message ?? "no message"}");

        try
        {
            var bytes = new byte[(int)result->WordCount * 4];
            Marshal.Copy((nint)result->Code, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            api.BinaryDestroy(result);
        }
    }

    /// <summary>
    /// The optimizer's message callback: keeps the message for the error.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Consume(int level, byte* source, void* position, byte* message) =>
        s_message = Marshal.PtrToStringUTF8((nint)message);

    /// <summary>
    /// The entry points from the shaderc library (<see cref="GlslProgramCompiler.ShadercLibrary"/>), and the target environment parsed by it.
    /// </summary>
    static Api LoadApi()
    {
        nint lib = GlslProgramCompiler.ShadercLibrary;
        nint Get(string name) => NativeLibrary.GetExport(lib, name);

        var api = new Api
        {
            Create = (delegate* unmanaged[Cdecl]<int, nint>)Get("spvOptimizerCreate"),
            Destroy = (delegate* unmanaged[Cdecl]<nint, void>)Get("spvOptimizerDestroy"),
            SetConsumer = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<int, byte*, void*, byte*, void>, void>)
                Get("spvOptimizerSetMessageConsumer"),
            RegisterPassFromFlag = (delegate* unmanaged[Cdecl]<nint, nint, byte>)Get("spvOptimizerRegisterPassFromFlag"),
            Run = (delegate* unmanaged[Cdecl]<nint, uint*, nuint, Binary**, nint, int>)Get("spvOptimizerRun"),
            OptionsCreate = (delegate* unmanaged[Cdecl]<nint>)Get("spvOptimizerOptionsCreate"),
            OptionsDestroy = (delegate* unmanaged[Cdecl]<nint, void>)Get("spvOptimizerOptionsDestroy"),
            OptionsSetRunValidator = (delegate* unmanaged[Cdecl]<nint, byte, void>)Get("spvOptimizerOptionsSetRunValidator"),
            BinaryDestroy = (delegate* unmanaged[Cdecl]<Binary*, void>)Get("spvBinaryDestroy"),
        };

        var parse = (delegate* unmanaged[Cdecl]<byte*, int*, byte>)Get("spvParseTargetEnv");
        int env;
        fixed (byte* name = "vulkan1.3\0"u8) if (parse(name, &env) == 0) throw new InvalidOperationException("spirv-opt does not know vulkan1.3");
        api.Env = env;
        return api;
    }

    /// <summary>
    /// <c>spv_binary_t</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Binary
    {
        /// <summary>
        /// The words.
        /// </summary>
        public uint* Code;

        /// <summary>
        /// Their number.
        /// </summary>
        public nuint WordCount;
    }

    /// <summary>
    /// The optimizer's C entry points and the target environment.
    /// </summary>
    sealed class Api
    {
        /// <summary>
        /// <c>spvOptimizerCreate</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<int, nint> Create;

        /// <summary>
        /// <c>spvOptimizerDestroy</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint, void> Destroy;

        /// <summary>
        /// <c>spvOptimizerSetMessageConsumer</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<int, byte*, void*, byte*, void>, void> SetConsumer;

        /// <summary>
        /// <c>spvOptimizerRegisterPassFromFlag</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint, nint, byte> RegisterPassFromFlag;

        /// <summary>
        /// <c>spvOptimizerRun</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint, uint*, nuint, Binary**, nint, int> Run;

        /// <summary>
        /// <c>spvOptimizerOptionsCreate</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint> OptionsCreate;

        /// <summary>
        /// <c>spvOptimizerOptionsDestroy</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint, void> OptionsDestroy;

        /// <summary>
        /// <c>spvOptimizerOptionsSetRunValidator</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<nint, byte, void> OptionsSetRunValidator;

        /// <summary>
        /// <c>spvBinaryDestroy</c>.
        /// </summary>
        public delegate* unmanaged[Cdecl]<Binary*, void> BinaryDestroy;

        /// <summary>
        /// The <c>spv_target_env</c> of Vulkan 1.3.
        /// </summary>
        public int Env;
    }
}
