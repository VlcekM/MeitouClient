using System.Diagnostics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// Pre-warms active Metal shaders (GLSL → SPIR-V with disk cache, parallel SPIR-V → MSL, background <c>MTLLibrary</c> compilation) and created
/// compute pipelines under the loading screen so Frame 0 does not freeze the main thread or trigger multiplayer <c>netlag</c>.
/// </summary>
static class MetalPipelineWarmup
{
    /// <summary>
    /// Precompiles all active shaders for <paramref name="world"/> and <paramref name="render"/>, finishes compiling their Metal libraries in
    /// parallel, and pre-warms already-created compute pipelines, reporting <c>(done, total)</c> progress to the loading screen.
    /// </summary>
    internal static void Run(MetalContext ctx, WorldGpu world, WorldRenderOptions render, Action<int, int>? progress = null)
    {
        var watch = Stopwatch.StartNew();

        // Phase 1 (0..80%): parallel shaderc (with SPIR-V disk cache) + parallel spirv-cross MSL + MetalStage enqueue.
        WorldShaderPrecompile.PrecompileActive(ctx, world, render, (done, total) =>
        {
            if (total > 0) progress?.Invoke((int)(done * 80L / total), 100);
        });

        // Phase 2 (80..95%): wait for every prewarmed MTLLibrary to finish compiling across worker threads.
        ctx.Shaders.DrainPrewarmedStages((done, total) =>
        {
            if (total > 0) progress?.Invoke(80 + (int)(done * 15L / total), 100);
        });

        // Phase 3 (95..100%): pre-compile already-created compute pipeline states in parallel.
        var computePrograms = ctx.Shaders.CreatedComputePrograms();
        if (computePrograms.Length > 0)
        {
            var computes = new ComputePipelineDesc[computePrograms.Length];
            for (int i = 0; i < computePrograms.Length; i++)
                computes[i] = new ComputePipelineDesc(computePrograms[i], computePrograms[i].Name);

            ctx.Pipelines.Prepare([], computes, (done, total) =>
            {
                if (total > 0) progress?.Invoke(95 + (int)(done * 5L / total), 100);
            });
        }

        progress?.Invoke(100, 100);
        Console.WriteLine($"metal     precompiled active shaders and pipelines in {watch.ElapsedMilliseconds} ms");
    }
}
