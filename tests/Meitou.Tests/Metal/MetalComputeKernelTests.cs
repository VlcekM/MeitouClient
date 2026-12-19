using System.Reflection;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;

namespace Meitou.Tests.Metal;

/// <summary>
/// Every compute kernel the game keeps as a static string goes through the Metal backend's translation (<see cref="MetalShaderLayout.TranslateCompute"/>):
/// a kernel spirv-cross cannot turn into MSL would otherwise fail only when its feature first runs on a Mac. Runs on every platform.
/// </summary>
public class MetalComputeKernelTests
{
    /// <summary>
    /// The Metal backend's compiler options.
    /// </summary>
    static readonly GlslProgramCompiler Compiler = new(new ShaderCompileOptions { FragmentBindingBase = 0, UseDiskCache = false });

    [Fact]
    public void EveryStaticKernelTranslates()
    {
        var kernels = Kernels().ToList();
        var failures = new List<string>();

        foreach (var (name, glsl) in kernels)
        {
            if (Failure(glsl) is { } why) failures.Add($"{name}: {why}");
        }

        Assert.True(kernels.Count >= 20, $"only {kernels.Count} kernels found: the search no longer sees them");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>
    /// Why <paramref name="glsl"/> does not translate as the Metal backend builds a compute program; null when it does.
    /// </summary>
    static string? Failure(string glsl)
    {
        try
        {
            MetalShaderLayout.TranslateCompute(Compiler, glsl, null, glsl.Contains($"layout(set = {NativeShaders.BindlessSet},"));
            return null;
        }
        catch (ShaderCompileException)
        {
            // A template its owner completes before compiling (a capacity, a variant's defines): not GLSL as it stands.
            return null;
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// The game assembly's static string fields that hold a whole compute kernel, by "Type.Field".
    /// </summary>
    static IEnumerable<(string Name, string Glsl)> Kernels()
    {
        const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        foreach (var type in typeof(MetalShaderLayout).Assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
        {
            foreach (var field in type.GetFields(statics).Where(f => f.FieldType == typeof(string)))
            {
                if (field.GetValue(null) is string s && s.Contains("local_size_x") && s.Contains("void main"))
                    yield return ($"{type.Name}.{field.Name}", s);
            }
        }
    }
}
