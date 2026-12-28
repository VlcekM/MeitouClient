using Meitou.Game.Rendering.Gi;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Bounds check for GI foliage placement (<see cref="GiScene.FoliageRoom"/>): clamps remaining instance capacity to zero when near objects fill or
/// exceed the top-level structure ahead of the dynamic reserve (#4073).
/// </summary>
public class GiFoliageRoomTests
{
    /// <summary>
    /// Returns the full foliage block when enough room remains ahead of the dynamic reserve.
    /// </summary>
    [Fact]
    public void FullBlockFitsWhenRoomIsAvailable()
    {
        Assert.Equal(5000, GiScene.FoliageRoom(5000, 10_000, 40_960, 8320));
    }

    /// <summary>
    /// Truncates the foliage block to the exact room left ahead of the dynamic reserve.
    /// </summary>
    [Fact]
    public void PartialBlockTruncatesToRemainingRoom()
    {
        Assert.Equal(2640, GiScene.FoliageRoom(5000, 30_000, 40_960, 8320));
    }

    /// <summary>
    /// Clamps to zero instead of returning a negative count when near objects reach or exceed the dynamic reserve boundary.
    /// </summary>
    [Theory]
    [InlineData(5000, 32_640, 40_960, 8320)]
    [InlineData(5000, 35_000, 40_960, 8320)]
    [InlineData(5000, 40_960, 40_960, 8320)]
    public void FullOrOverBudgetClampsToZero(int blockCount, int instanceCount, int maxInstances, int reserved)
    {
        Assert.Equal(0, GiScene.FoliageRoom(blockCount, instanceCount, maxInstances, reserved));
    }
}
