#if MEITOU_METAL
// Metal exists on macOS only; the file is compiled only there (the csproj's MEITOU_METAL constant).
#pragma warning disable CA1416
using System.Diagnostics;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Objects;
using Silk.NET.Windowing;

namespace Meitou.Game.Host;

/// <summary>
/// Finishes interactive start loading on Metal under the loading screen before the first game frame: drains the background world lamps and
/// building effects, settles the start view's objects, foliage and characters, compacts loading garbage once (<see cref="WorldFrame.FinishLoading"/>)
/// and switches to <see cref="System.Runtime.GCLatencyMode.SustainedLowLatency"/>.
/// </summary>
static class MetalStartFinish
{
    /// <summary>
    /// Runs the start-loading completion steps while the loading screen still covers the window (skipped for stills, which have no loading frames
    /// and settle on their first frame). Returns false when the user closes the window while waiting.
    /// </summary>
    internal static bool Run(GameHost host, MetalContext ctx, IWindow window, WorldGpu? worldGpu, WorldObjectRenderer? objects,
        FoliageRenderer? foliage, CharacterRenderer? characters, bool still, Action openSettleFrame, Action closeSettleFrame,
        Action markTrimmed)
    {
        if (still) return true;

        try
        {
            DrainBackgroundWorldData(host.Loader, worldGpu);
            SettleViewAssets(host, ctx, window, objects, foliage, characters, openSettleFrame, closeSettleFrame);
            FinishManagedHeap(host.Loader, ctx, markTrimmed);
            return true;
        }
        catch (LoadingHost.LoadingCancelledException)
        {
            Console.WriteLine("loading   cancelled: the window was closed");
            host.Loader.EndLoadingScreen();
            ctx.Finish();
            return false;
        }
    }

    /// <summary>
    /// Waits for the background building-effects and world-lamps reads while pumping loading frames, and hands the building effects to the
    /// particle renderer early so their texture decodes overlap with the remaining start settle.
    /// </summary>
    static void DrainBackgroundWorldData(LoadingHost loader, WorldGpu? worldGpu)
    {
        if (worldGpu is null) return;

        if (worldGpu.BuildingEffects is { } effects)
        {
            AwaitWithoutThrow(loader, effects);
            WorldFrame.TakeBuildingEffects(worldGpu);
        }

        if (worldGpu.Lamps?.LoadingTask is { } lamps) AwaitWithoutThrow(loader, lamps);
    }

    /// <summary>
    /// Finishes settling the start view's objects, foliage and characters inside loading frames so the first game frame does not block on
    /// synchronous asset builds and texture uploads.
    /// </summary>
    static void SettleViewAssets(GameHost host, MetalContext ctx, IWindow window, WorldObjectRenderer? objects, FoliageRenderer? foliage,
        CharacterRenderer? characters, Action openSettleFrame, Action closeSettleFrame)
    {
        if (!host.Loader.DrawsLoadingFrames) return;
        if (objects is null && foliage is null && characters is null) return;

        openSettleFrame();
        try
        {
            var eye = host.Camera.Eye;
            objects?.Settle(eye);
            foliage?.Settle(eye);
            SettleCharacters(host, ctx, window, characters, eye);
        }
        finally
        {
            closeSettleFrame();
        }
    }

    /// <summary>
    /// Sets the character renderer's view and settles its appearances and textures at <paramref name="eye"/> under the open loading frame.
    /// </summary>
    static void SettleCharacters(GameHost host, MetalContext ctx, IWindow window, CharacterRenderer? characters,
        System.Numerics.Vector3 eye)
    {
        if (characters is null) return;

        var watch = Stopwatch.StartNew();
        int width = ctx.SceneWidth > 0 ? ctx.SceneWidth : Math.Max(window.FramebufferSize.X, 1);
        int height = ctx.SceneHeight > 0 ? ctx.SceneHeight : Math.Max(window.FramebufferSize.Y, 1);
        characters.SetView(width, height, host.Camera.FieldOfView);

        // Clear SettleFirst before calling Settle: once SetView marks the view known, Update checks SettleFirst and would recurse into SettleNow.
        characters.SettleFirst = false;
        characters.Settle(eye);
        Console.WriteLine($"metal     characters settled at the start's view: {characters.Describe()} ({watch.ElapsedMilliseconds} ms)");
    }

    /// <summary>
    /// Drains start-load GPU uploads, compacts the managed heap (LOH included) once under the opaque loading screen, enables
    /// <see cref="System.Runtime.GCLatencyMode.SustainedLowLatency"/> and resets the runtime idle-trim cooldown.
    /// </summary>
    static void FinishManagedHeap(LoadingHost loader, MetalContext ctx, Action markTrimmed)
    {
        if (!loader.LoadingFrame()) throw new LoadingHost.LoadingCancelledException();

        WorldFrame.FinishLoading(ctx);
        markTrimmed();

        if (!loader.LoadingFrame()) throw new LoadingHost.LoadingCancelledException();
    }

    /// <summary>
    /// Waits for <paramref name="task"/> while drawing loading frames, without rethrowing task faults (callers inspect task status and log
    /// their own warnings).
    /// </summary>
    static void AwaitWithoutThrow(LoadingHost loader, Task task)
    {
        while (!task.IsCompleted)
        {
            if (!loader.LoadingFrame()) throw new LoadingHost.LoadingCancelledException();

            try
            {
                task.Wait(TimeSpan.FromMilliseconds(15));
            }
            catch (AggregateException)
            {
                break;
            }
        }
    }
}
#endif
