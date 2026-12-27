using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Meitou.Game.Ui;

/// <summary>
/// The code mods' windows on the faithful screens (docs/modding.md "Mod windows"; <see cref="ModContext.AddWindow"/>): registered at their first
/// opening, bound by their mod each time they are drawn, their widgets' events handed to it (<see cref="ScreenRouter"/>).
/// </summary>
sealed class ModWindows(PlayerInterface player)
{
    /// <summary>
    /// Opens a mod's window centred, its combo boxes' choices cleared and its tab controls on their first tab; false when no mod has it.
    /// </summary>
    internal bool Open(string screen)
    {
        if (player.ModObjects?.WindowOf(screen) is not { } window) return false;

        var screens = player.FaithfulScreens;
        if (!screens.IsRegistered(screen)) screens.Register(screen, window.Layout);

        foreach (var combo in window.Layout.Widgets.Where(w => w.Type == "ComboBox")) screens.ClearSelection(screen, combo.Name);
        foreach (var tabs in window.Layout.Widgets.Where(w => w.Type == "TabControl")) screens.SetTab(screen, tabs.Name, 0);
        screens.Open(screen);
        screens.SetOffset(screen, Vector2.Zero);
        return true;
    }

    /// <summary>
    /// Closes a mod's window.
    /// </summary>
    internal void Close(string screen)
    {
        if (player.FaithfulScreens.IsRegistered(screen)) player.FaithfulScreens.Close(screen);
    }

    /// <summary>
    /// Whether a mod's window shows.
    /// </summary>
    internal bool IsOpen(string screen) => player.FaithfulScreens.IsRegistered(screen) && player.FaithfulScreens.IsOpen(screen);

    /// <summary>
    /// Binds a mod's window being drawn; false for a screen no mod has. A binding that throws closes the window, logged.
    /// </summary>
    internal bool Bind(string screen, UiBindings b)
    {
        if (player.ModObjects?.WindowOf(screen) is not { } window) return false;

        try
        {
            b.ShownTabNumbers = true;
            var bind = new UiWindowBind(b, new Vector2(player.Width, player.Height), player.UiScale, v => HudPanels.SpeedText(v, player.SpeedUnit))
            {
                ItemCell = player.InventoryCell / player.UiScale,
                Measure = player.ModWindowSlots.Measure,
                SelectedTab = tabs => player.FaithfulScreens.GetTab(screen, tabs),
                Select = (tabs, index) => player.FaithfulScreens.SetTab(screen, tabs, index),
                Unpick = list => player.FaithfulScreens.ClearSelection(screen, list),
            };
            window.Bind(bind);
            player.ModWindowSlots.Declare(screen, bind.Slots, bind.Lines);
        }
        catch (Exception e)
        {
            player.ModWindowSlots.Declare(screen, [], []);
            Faulted(window, screen, e);
        }

        return true;
    }

    /// <summary>
    /// A widget event of a mod's window, handed to its mod; false for a screen no mod has.
    /// </summary>
    internal bool Action(MyGuiEvent e)
    {
        if (player.ModObjects?.WindowOf(e.Screen) is not { } window) return false;

        try
        {
            window.Action?.Invoke(e);
        }
        catch (Exception ex)
        {
            Faulted(window, e.Screen, ex);
        }

        return true;
    }

    /// <summary>
    /// A mod's window whose code threw: logged with its mod, and closed.
    /// </summary>
    void Faulted(ModObjects.Window window, string screen, Exception e)
    {
        Console.Error.WriteLine($"mod       {window.Owner}: its window '{screen}' threw: {e}");
        Content.CodeModFaults.Tell(window.Owner, e);
        Close(screen);
    }
}
