using Meitou.Game.Ui.Hud;

namespace Meitou.Tests.Ui;

/// <summary>
/// The left inspector's custom height (<see cref="InspectorDock.ResolvedHeight"/>): HUD Edit Mode can make it taller so more rows fit, never
/// shorter than its default, never past the screen, and a tall inspector grows upward from its bottom anchor and survives the layout's normalisation.
/// </summary>
public class InspectorHeightTests
{
    /// <summary>
    /// With no custom height the inspector keeps its default height.
    /// </summary>
    [Fact]
    public void NoCustomHeightIsTheDefault()
    {
        Assert.Equal(InspectorDock.LogicalHeight, InspectorDock.ResolvedHeight(new HudDockPlacement(), 1080f, 1f));
    }

    /// <summary>
    /// A custom height is held between the default height and the maximum.
    /// </summary>
    [Theory]
    [InlineData(100f, InspectorDock.LogicalHeight)]
    [InlineData(400f, 400f)]
    [InlineData(5000f, InspectorDock.MaxLogicalHeight)]
    public void CustomHeightIsHeldToItsRange(float height, float expected)
    {
        Assert.Equal(expected, InspectorDock.ResolvedHeight(new HudDockPlacement { Height = height }, 2160f, 1f));
    }

    /// <summary>
    /// A height saved on a taller screen or at a smaller scale is held to what fits the viewport, but never below the default height.
    /// </summary>
    [Theory]
    [InlineData(900f, 1f, 1f, 836f)]
    [InlineData(1080f, 1f, 1.5f, 1016f / 1.5f)]
    [InlineData(2160f, 1f, 1f, InspectorDock.MaxLogicalHeight)]
    [InlineData(300f, 1f, 1f, InspectorDock.LogicalHeight)]
    public void CustomHeightFitsTheViewport(float viewportH, float baseScale, float dockScale, float expected)
    {
        var placement = new HudDockPlacement { Height = InspectorDock.MaxLogicalHeight, Scale = dockScale };

        Assert.Equal(expected, InspectorDock.ResolvedHeight(placement, viewportH, baseScale), 3);
    }

    /// <summary>
    /// A bottom-anchored inspector made taller keeps its bottom edge and grows upward.
    /// </summary>
    [Fact]
    public void TallerBottomAnchoredInspectorGrowsUpward()
    {
        var placement = new HudDockPlacement { Anchor = HudAnchor.BottomLeft, OffsetX = 16f, OffsetY = -16f, Scale = 1.2f };
        var normal = placement.ResolveRect(1920f, 1080f, InspectorDock.LogicalWidth, InspectorDock.LogicalHeight, 1f);

        placement.Height = 600f;
        var tall = placement.ResolveRect(1920f, 1080f, InspectorDock.LogicalWidth, InspectorDock.ResolvedHeight(placement, 1080f, 1f), 1f);

        Assert.Equal(normal.Y + normal.Height, tall.Y + tall.Height);
        Assert.True(tall.Y < normal.Y);
        Assert.Equal(normal.Width, tall.Width);
    }

    /// <summary>
    /// Normalising a saved layout keeps the tallest inspector height Edit Mode allows.
    /// </summary>
    [Fact]
    public void NormalizeKeepsTheTallestInspector()
    {
        var placement = new HudDockPlacement { Height = InspectorDock.MaxLogicalHeight };
        placement.Normalize();

        Assert.Equal(InspectorDock.MaxLogicalHeight, placement.Height);
    }
}
