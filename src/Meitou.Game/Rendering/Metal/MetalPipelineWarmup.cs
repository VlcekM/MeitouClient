using System.Diagnostics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// Pre-warms active Metal shaders (GLSL → SPIR-V with disk cache, parallel SPIR-V → MSL, background <c>MTLLibrary</c> compilation) under the
/// loading screen so Frame 0 does not freeze the main thread or trigger multiplayer <c>netlag</c>.
/// </summary>
static class MetalPipelineWarmup
{
    /// <summary>
    /// Precompiles all active shaders for <paramref name="world"/> and <paramref name="render"/> and finishes compiling their Metal libraries in
    /// parallel, reporting <c>(done, total)</c> progress to the loading screen. Any failure is logged so warmup never aborts startup.
    /// </summary>
    internal static void Run(MetalContext ctx, WorldGpu world, WorldRenderOptions render, Action<int, int>? progress = null)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            // Phase 1 (0..80%): parallel shaderc (with SPIR-V disk cache) + parallel spirv-cross MSL + MetalStage enqueue.
            WorldShaderPrecompile.PrecompileActive(ctx, world, render, (done, total) =>
            {
                if (total > 0) progress?.Invoke((int)(done * 80L / total), 100);
            });

            // Phase 2 (80..100%): wait for every prewarmed MTLLibrary to finish compiling across worker threads.
            ctx.Shaders.DrainPrewarmedStages((done, total) =>
            {
                if (total > 0) progress?.Invoke(80 + (int)(done * 20L / total), 100);
            });
        }
        catch (Exception e)
        {
            Console.WriteLine($"metal     precompile skipped: {e.Message}");
        }

        progress?.Invoke(100, 100);
        Console.WriteLine($"metal     precompiled active shaders in {watch.ElapsedMilliseconds} ms");
    }
}
