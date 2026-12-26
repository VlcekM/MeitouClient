using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// A press over a mod window the native Meitou HUD draws over its docks goes to the window, not to the HUD under it
/// (<see cref="PlayerInterface.HudComposerTakesPointer"/>, <see cref="PlayerInterface.TopIsModOverlay"/>), and the game's windows drawn over a
/// mod window take Esc before it (<see cref="PlayerInterface.WindowsOverModOverlays"/>).
/// </summary>
public class ModOverlayInputTests
{
    sealed class Extension(string id, Action<UiRegistration> register) : IUiExtension
    {
        public string Id => id;
        public void Register(UiRegistration r) => register(r);
    }

    /// <summary>
    /// A HUD-layer mod window with a button, arranged as the native HUD's base arranges the overlay.
    /// </summary>
    static IReadOnlyList<UiControl> ModWindow()
    {
        var host = new UiHost();
        host.Register(new Extension("sample", r =>
        {
            string style = r.RegisterStyle("window", new() { Background = Vector4.One });
            string action = r.RegisterAction("cell", _ => { });
            string control = r.RegisterControl("window", _ => new UiNode(r.Key("window"))
            {
                Placement = new(200, 200, Left: 100, Top: 100),
                Style = style,
                Children = { new UiNode(r.Key("cell"), UiNodeKind.Button) { Placement = new(80, 30, Left: 10, Top: 10), Action = action } },
            });
            r.Contribute(UiSlots.Overlay, c => c.CreateControl(control));
        }));

        return host.Arrange(UiMode.Meitou, 800, 600, new(), new Dictionary<string, UiRect> { [UiSlots.Overlay] = new(0, 0, 800, 600) });
    }

    static UiControl Screen(UiRect bounds) =>
        new("screen", "Widget", bounds, "", "", "", true, new Dictionary<string, string>(), Vector4.One);

    [Fact]
    public void APressOverAModWindowIsTheWindowsNotTheHudsUnderIt()
    {
        var controls = ModWindow();

        Assert.Equal(UiOverlayLayer.Hud, UiHost.LayerOf(controls[0]));
        Assert.True(PlayerInterface.TopIsModOverlay(controls, controls.Count, new(130, 120)));   // the button
        Assert.True(PlayerInterface.TopIsModOverlay(controls, controls.Count, new(250, 250)));   // the window's background
        Assert.False(PlayerInterface.TopIsModOverlay(controls, controls.Count, new(50, 50)));    // beside it: the HUD's
    }

    [Fact]
    public void AControlDrawnAfterTheModWindowTakesThePressItCovers()
    {
        var window = ModWindow();
        List<UiControl> controls = [.. window, Screen(new(200, 200, 300, 300))];

        Assert.False(PlayerInterface.TopIsModOverlay(controls, window.Count, new(250, 250)));
        Assert.True(PlayerInterface.TopIsModOverlay(controls, window.Count, new(130, 120)));
    }

    [Fact]
    public void HitIndexIsTheTopmostControlThatTakesThePointer()
    {
        var under = Screen(new(0, 0, 100, 100));
        var over = Screen(new(50, 50, 100, 100));
        var empty = new UiControl("empty", "Widget", new(0, 0, 200, 200), "", "", "", true, new Dictionary<string, string>(), Vector4.Zero);
        List<UiControl> controls = [under, over, empty];

        Assert.Equal(1, MyGuiPresentation.HitIndex(controls, 75, 75));
        Assert.Equal(0, MyGuiPresentation.HitIndex(controls, 25, 25));
        Assert.Equal(-1, MyGuiPresentation.HitIndex(controls, 180, 180));
        Assert.Same(over, MyGuiPresentation.HitTest(controls, 75, 75));
    }

    [Fact]
    public void TheGamesWindowsAreOnTopOfModOverlaysUnlessAFaithfulPopupCoversThem()
    {
        var hud = ModWindow();
        var popup = hud.Select(c => c with { Properties = new Dictionary<string, string>(c.Properties) { [UiHost.LayerProperty] = "Popup" } }).ToList();

        Assert.True(PlayerInterface.WindowsOverModOverlays(nativeHud: true, popup));    // the Meitou HUD draws its windows over every layer
        Assert.True(PlayerInterface.WindowsOverModOverlays(nativeHud: false, hud));     // a HUD-layer window lies under the Faithful screens
        Assert.False(PlayerInterface.WindowsOverModOverlays(nativeHud: false, popup));  // a Faithful popup overlay lies over them
    }
}
