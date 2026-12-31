using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for <see cref="MetalStartFinish"/> start-loading task waiting and <c>MetalGameLoop.TrimManagedHeap</c>'s compaction
/// predicate (prevents Frame-2 stop-the-world LOH compaction during loading-screen fade-out and ensures faulted background reads do not abort
/// startup).
/// </summary>
public class MetalStartFinishTests
{
    /// <summary>
    /// <see cref="MetalStartFinish.ShouldCompactHeap"/> stays false while the loading screen is exiting over the live world, and returns true only
    /// when a full-screen menu, modal settings dialog or active scene load covers the pause.
    /// </summary>
    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, false, false, false, true)]
    [InlineData(true, false, false, true, true)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, false, true, false, true)]
    public void ShouldCompactHeap_ignores_loading_screen_exit_and_compacts_only_when_covered(bool titleVisible, bool settingsModal,
        bool activeSceneLoad, bool loadingExiting, bool expected)
    {
        Assert.Equal(expected, MetalStartFinish.ShouldCompactHeap(titleVisible, settingsModal, activeSceneLoad, loadingExiting));
    }

    /// <summary>
    /// <see cref="MetalStartFinish.AwaitWithoutThrow"/> waits for an in-flight faulted task without rethrowing, leaving the fault on the task for
    /// callers such as <see cref="WorldFrame.TakeBuildingEffects"/> and <c>WorldLamps</c> to report.
    /// </summary>
    [Fact]
    public void AwaitWithoutThrow_does_not_rethrow_faulted_background_task()
    {
        var tcs = new TaskCompletionSource<List<PlacedEffect>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pumps = 0;

        bool Pump()
        {
            pumps++;
            if (pumps == 1) tcs.SetException(new InvalidOperationException("simulated read failure"));
            return true;
        }

        MetalStartFinish.AwaitWithoutThrow(Pump, tcs.Task);

        Assert.True(tcs.Task.IsFaulted);
        Assert.True(pumps >= 1);

        var gpu = new WorldGpu { Terrain = null!, Sky = null!, BuildingEffects = tcs.Task };
        WorldFrame.TakeBuildingEffects(gpu);

        Assert.Null(gpu.BuildingEffects);
    }

    /// <summary>
    /// <see cref="MetalStartFinish.AwaitWithoutThrow"/> returns immediately for an already-completed task without pumping frames, and throws
    /// <see cref="LoadingHost.LoadingCancelledException"/> if pumping reports a closed window while waiting.
    /// </summary>
    [Fact]
    public void AwaitWithoutThrow_skips_pump_when_completed_and_cancels_when_window_closes()
    {
        int completedPumps = 0;
        MetalStartFinish.AwaitWithoutThrow(() =>
        {
            completedPumps++;
            return true;
        }, Task.CompletedTask);
        Assert.Equal(0, completedPumps);

        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Throws<LoadingHost.LoadingCancelledException>(() => MetalStartFinish.AwaitWithoutThrow(() => false, pending.Task));
    }
}
