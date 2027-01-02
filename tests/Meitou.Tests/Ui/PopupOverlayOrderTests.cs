using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Meitou.Tests.Ui;

/// <summary>
/// A <see cref="UiOverlayLayer.Popup"/> mod overlay lies over the game's windows to the pointer as it is painted (PlayerInterface.AddPopupOverlays),
/// in both interface styles; with the native Meitou HUD it stays under a modal dialog.
/// </summary>
public class PopupOverlayOrderTests
{
    /// <summary>
    /// A window's control at (100, 100), hit by a press there.
    /// </summary>
    static UiControl Control(string name, string? layer = null)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (layer is not null) properties[UiHost.LayerProperty] = layer;
        return new UiControl(name, "Button", new UiRect(50, 50, 200, 200), "", "act", "", true, properties, Vector4.Zero);
    }

    /// <summary>
    /// With no modal dialog the popups go after every screen, the game's skinned windows included, in both styles.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PopupsGoOverEveryScreen(bool nativeHud) => Assert.Equal(7, PlayerInterface.PopupIndex(nativeHud, modalStart: -1, count: 7));

    /// <summary>
    /// With the native HUD a modal dialog (the game menu, a message) stays over the popups; the Faithful style keeps them over it.
    /// </summary>
    [Fact]
    public void AModalDialogStaysOverPopupsOnlyWithTheNativeHud()
    {
        Assert.Equal(4, PlayerInterface.PopupIndex(nativeHud: true, modalStart: 4, count: 7));
        Assert.Equal(7, PlayerInterface.PopupIndex(nativeHud: false, modalStart: 4, count: 7));
    }

    /// <summary>
    /// A press where a popup covers a storage window goes to the popup: the hit test takes the last control, and the popups are placed after it.
    /// </summary>
    [Fact]
    public void APressOverAPopupCoveringAWindowGoesToThePopup()
    {
        var controls = new List<UiControl> { Control("hud"), Control("storage-slot") };
        var popup = Control("hauling-cell", nameof(UiOverlayLayer.Popup));
        controls.Insert(PlayerInterface.PopupIndex(nativeHud: true, modalStart: -1, controls.Count), popup);

        var hit = MyGuiPresentation.HitTest(controls, 100, 100);

        Assert.Same(popup, hit);
        Assert.Equal(UiOverlayLayer.Popup, UiHost.LayerOf(hit!));
    }

    /// <summary>
    /// Esc goes to the game's windows before mods' keys only while no popup is arranged, whichever style draws them.
    /// </summary>
    [Fact]
    public void EscReachesModsFirstWhileAPopupIsArranged()
    {
        Assert.True(PlayerInterface.WindowsOverModOverlays([Control("storage-slot"), Control("hud-window", nameof(UiOverlayLayer.Hud))]));
        Assert.False(PlayerInterface.WindowsOverModOverlays([Control("storage-slot"), Control("hauling-cell", nameof(UiOverlayLayer.Popup))]));
    }
}
