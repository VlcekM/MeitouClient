using Meitou.Game.Title;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// Meitou's rename dialog for a building the player owns (docs/game/ui-screens.md "Selected building"): the panel's Rename opens the message box
/// with a text box holding the building's name; Rename sends <see cref="RenameSite"/> with the text typed (empty or Reset name to original gives
/// back the building's own name), Cancel or Esc changes nothing.
/// </summary>
sealed class RenameBuildingDialog(PlayerInterface player)
{
    /// <summary>
    /// Opens the dialog for <paramref name="site"/> (a site id or a level building's placement key) with <paramref name="current"/> in the box,
    /// optionally offering a Reset name to original button (<paramref name="canReset"/>).
    /// </summary>
    internal void Ask(string site, string current, bool canReset = true)
    {
        string caption = Loc.Tr("Rename").ToUpperInvariant();
        (string Caption, Action Act)? reset = canReset
            ? (Loc.Tr("Reset name to original").ToUpperInvariant(), () => Rename(site, null))
            : null;
        player.PromptText(caption, Loc.Tr("Leave it empty for the building's own name."), Loc.Tr("Rename"), current, RenameSite.MaxLength,
            name => Rename(site, name), caption, TitleMenu.UpperTr("CANCEL"), reset);
    }

    /// <summary>
    /// Rename: the building takes the name typed (null resets it to its original name), with the click sound.
    /// </summary>
    void Rename(string site, string? name)
    {
        player.InterfaceSounds.Sound("General_Click");
        player.Say(new RenameSite(site, name) { Tick = player.Session.CommandTick });
    }
}
