using System.Numerics;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Tests.Ui;

/// <summary>
/// Priority order of the Meitou HUD squad portrait <c>FrontOverlay</c> (<see cref="KitCanvas.PortraitFrontOverlay"/>): being eaten overrides
/// imprisoned, which overrides enslaved (#4066).
/// </summary>
public class PortraitOverlayTests
{
    /// <summary>
    /// Synthetic eaten overlay region.
    /// </summary>
    static readonly MeitouAtlas.AtlasRegion Eaten = new(new Vector4(0.1f, 0.1f, 0.1f, 0.1f), 122, 131);

    /// <summary>
    /// Synthetic prison overlay region.
    /// </summary>
    static readonly MeitouAtlas.AtlasRegion Prison = new(new Vector4(0.3f, 0.1f, 0.1f, 0.1f), 122, 131);

    /// <summary>
    /// Synthetic slave overlay region.
    /// </summary>
    static readonly MeitouAtlas.AtlasRegion Slave = new(new Vector4(0.5f, 0.1f, 0.1f, 0.1f), 122, 131);

    /// <summary>
    /// With no status flags active, no overlay is selected.
    /// </summary>
    [Fact]
    public void NoFlagsReturnsInvalidRegion()
    {
        Assert.False(KitCanvas.PortraitFrontOverlay(Eaten, Prison, Slave, false, false, false).Valid);
    }

    /// <summary>
    /// Each status selects its matching overlay, with precedence <c>Eaten &gt; Prison &gt; Slave</c>.
    /// </summary>
    [Fact]
    public void OverlayFollowsFaithfulPrecedence()
    {
        Assert.Equal(Slave, KitCanvas.PortraitFrontOverlay(Eaten, Prison, Slave, false, false, true));
        Assert.Equal(Prison, KitCanvas.PortraitFrontOverlay(Eaten, Prison, Slave, false, true, false));
        Assert.Equal(Prison, KitCanvas.PortraitFrontOverlay(Eaten, Prison, Slave, false, true, true));
        Assert.Equal(Eaten, KitCanvas.PortraitFrontOverlay(Eaten, Prison, Slave, true, true, true));
    }
}
