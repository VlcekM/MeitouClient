using System.Reflection;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;

namespace Meitou.Tests.Metal;

/// <summary>
/// Every compute kernel the game keeps as a static string or builds via a GI/lighting factory goes through the Metal backend's translation
/// (<see cref="MetalShaderLayout.TranslateCompute"/>): a kernel spirv-cross cannot turn into MSL would otherwise fail only when its feature first
/// runs on a Mac. Runs on every platform.
/// </summary>
public class MetalComputeKernelTests
{
    /// <summary>
    /// The Metal backend's compiler options.
    /// </summary>
    static readonly GlslProgramCompiler Compiler = new(new ShaderCompileOptions
    {
        FragmentBindingBase = 0,
        UseDiskCache = false,
        DepthReversed = true,
    });

    [Fact]
    public void EveryStaticKernelTranslates()
    {
        var kernels = Kernels().ToList();
        var failures = new List<string>();

        foreach (var (name, glsl, discreteSet) in kernels)
        {
            if (Failure(glsl, discreteSet) is { } why) failures.Add($"{name}: {why}");
        }

        Assert.True(kernels.Count >= 20, $"only {kernels.Count} kernels found: the search no longer sees them");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void EveryMethodBuiltKernelTranslates()
    {
        var failures = new List<string>();

        foreach (var (name, glsl, discreteSet) in MethodBuiltKernels())
        {
            if (Failure(glsl, discreteSet) is { } why) failures.Add($"{name}: {why}");
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>
    /// Why <paramref name="glsl"/> does not translate as the Metal backend builds a compute program; null when it does.
    /// </summary>
    static string? Failure(string glsl, uint? discreteSet)
    {
        try
        {
            bool bindless = glsl.Contains($"layout(set = {NativeShaders.BindlessSet},", StringComparison.Ordinal);
            MetalShaderLayout.TranslateCompute(Compiler, glsl, discreteSet, bindless);
            return null;
        }
        catch (Exception e) when (e is ShaderCompileException or InvalidOperationException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// The game assembly's static string fields that hold a whole compute kernel, by "Type.Field", with GI cache capacity substituted so those
    /// kernels compile instead of skipping.
    /// </summary>
    static IEnumerable<(string Name, string Glsl, uint? DiscreteSet)> Kernels()
    {
        const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        foreach (var type in typeof(MetalShaderLayout).Assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
        {
            foreach (var field in type.GetFields(statics).Where(f => f.FieldType == typeof(string)))
            {
                if (field.GetValue(null) is not string s || !s.Contains("local_size_x") || !s.Contains("void main")) continue;

                string glsl = s.Contains("MEITOU_CACHE_CAPACITY", StringComparison.Ordinal)
                    ? GiCacheShaders.ForCapacity(s, GiCache.Capacity)
                    : s;
                uint? discrete = glsl.Contains("accelerationStructureEXT", StringComparison.Ordinal) ? 0u : null;
                yield return ($"{type.Name}.{field.Name}", glsl, discrete);
            }
        }
    }

    /// <summary>
    /// Compute kernels constructed by methods rather than static string fields, using the same discrete set 0 that Metal's GI passes use.
    /// </summary>
    static IEnumerable<(string Name, string Glsl, uint? DiscreteSet)> MethodBuiltKernels()
    {
        yield return ("GiCacheShaders.Trace(false,false,false,false)",
            GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate: false, clouds: false, subgroup32: false, sunMap: false), GiCache.Capacity), 0u);
        yield return ("GiCacheShaders.Trace(true,true,false,true)",
            GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate: true, clouds: true, subgroup32: false, sunMap: true), GiCache.Capacity), 0u);
        yield return ("GiCacheShaders.Trace(true,true,true,true)",
            GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate: true, clouds: true, subgroup32: true, sunMap: true), GiCache.Capacity), 0u);
        yield return ("GiShaders.ProbeTrace(64,false,false)", GiShaders.ProbeTrace(64, relocate: false, clouds: false), 0u);
        yield return ("GiShaders.ProbeTrace(64,true,true)", GiShaders.ProbeTrace(64, relocate: true, clouds: true), 0u);
        yield return ("GiShaders.ProbeBlend(64)", GiShaders.ProbeBlend(64), 0u);
        yield return ("GiShaders.ProbeRelocate(64)", GiShaders.ProbeRelocate(64), 0u);
        yield return ("LampShadowShaders.Trace(MaxLamps)", LampShadowShaders.Trace(LampShadowShaders.MaxLamps), 0u);
        yield return ("CharacterLightShaders.GatherFor(false)", CharacterLightShaders.GatherFor(subgroup32: false), 0u);
        yield return ("CharacterLightShaders.GatherFor(true)", CharacterLightShaders.GatherFor(subgroup32: true), 0u);
    }
}
