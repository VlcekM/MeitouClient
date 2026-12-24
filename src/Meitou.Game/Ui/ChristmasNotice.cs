using Meitou.Data.Ui;
using Meitou.Game.Host;

namespace Meitou.Game.Ui;

/// <summary>
/// Offer a local opt-out once, in the first playable Christmas world.
/// </summary>
sealed class ChristmasNotice(UserConfig config)
{
    #region Preferences

    /// <summary>
    /// Where to revisit any of the choices.
    /// </summary>
    internal static string Message => Loc.Tr("You can turn off Christmas effects in Settings > Extras.");

    /// <summary>
    /// Opt in to both seasonal weather effects.
    /// </summary>
    internal static string Weather => Loc.Tr("Enable snow + overcast");

    /// <summary>
    /// Master opt-out, preserving the individual settings.
    /// </summary>
    internal static string All => Loc.Tr("Disable all");

    /// <summary>
    /// Wait for both the local calendar and the world's seasonal schedule.
    /// </summary>
    internal bool Visible(PlayerInterface player) => !config.ChristmasNoticeDismissed && !player.TitleOpen
        && !player.CharacterEditor.EditorOpen && player.Session.ChristmasParts != 0;

    /// <summary>
    /// Save immediately so the choice survives switching worlds or closing the game.
    /// </summary>
    internal void Accept()
    {
        config.ChristmasNoticeDismissed = true;
        config.Save();
    }

    /// <summary>
    /// Turn on only the two weather effects.
    /// </summary>
    internal void EnableWeather()
    {
        config.DisabledChristmasEffects &= ~UserConfig.ChristmasWeather;
        Accept();
    }

    /// <summary>
    /// Use the same switch as Disable Christmas in Extras.
    /// </summary>
    internal void DisableAll()
    {
        config.DisableChristmas = true;
        Accept();
    }

    #endregion

    #region Faithful HUD

    /// <summary>
    /// The expanded card in the Faithful notification stack.
    /// </summary>
    MyGuiLayout? _layout;

    /// <summary>
    /// Put the explanation above the buttons so the weather option has room in every language.
    /// </summary>
    internal void AddBanner(PlayerInterface player, List<UiControl> controls, ref float nextY)
    {
        if (!Visible(player)) return;

        _layout ??= MyGuiTemplates.Expand(Layout(), player.UiResources);
        var root = _layout.Find("ChristmasNotice")!;
        var bindings = new UiBindings();
        bindings.RelativePositions[root] = root.Position with { Y = nextY };
        bindings.Text["ChristmasMessage"] = Message;
        bindings.Text["ChristmasOK"] = Loc.Tr("OK");
        bindings.Text["ChristmasWeather"] = Weather;
        bindings.Text["ChristmasAll"] = All;

        controls.AddRange(MyGuiPresentation.Arrange(_layout, player.Width, player.Height, bindings, player.UiResources.Layers));
        nextY += root.Position.Height + CarryOfferBanner.FaithfulBannerGap;
    }

    /// <summary>
    /// Route the Faithful buttons to the same preferences as the native HUD.
    /// </summary>
    internal bool TryClick(PlayerInterface player, UiControl control)
    {
        if (control.Name == "ChristmasOK") Accept();
        else if (control.Name == "ChristmasWeather") EnableWeather();
        else if (control.Name == "ChristmasAll") DisableAll();
        else return false;

        player.InterfaceSounds.Sound("General_Click");
        return true;
    }

    /// <summary>
    /// Floating panel using the installed HUD skins.
    /// </summary>
    static MyGuiLayout Layout()
    {
        var empty = new Dictionary<string, string>();
        var ink = new Dictionary<string, string>
        {
            ["TextAlign"] = "HCenter VCenter",
            ["TextColour"] = MyGuiColours.PanelInk,
            ["NeedMouse"] = "false",
        };
        var message = new MyGuiWidget("TextBox", "ChristmasMessage", "Kenshi_TextboxStandardText", "", "",
            new(.02f, .05f, .96f, .4f), true, ink, empty, []);

        MyGuiWidget Button(string name, float x, float width) =>
            new("Button", name, "Kenshi_Button1", "", "", new(x, .49f, width, .41f), true, empty, empty, []);

        var panel = new MyGuiWidget("Widget", "ChristmasNotice", "Kenshi_FloatingPanelSkin", "", "",
            new(.16f, 0, .68f, .115f), true, empty, empty,
            [message, Button("ChristmasOK", .02f, .14f), Button("ChristmasWeather", .17f, .54f), Button("ChristmasAll", .72f, .26f)]);

        return new MyGuiLayout("", [panel]);
    }

    #endregion
}
