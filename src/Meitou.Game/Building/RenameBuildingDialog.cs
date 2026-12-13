using Meitou.Game.Title;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// Meitou's rename dialog for a building the player built (docs/game/ui-screens.md "Selected building"): the panel's Rename opens the message box
/// with a text box holding the building's name; Rename sends <see cref="RenameSite"/> with the text typed (empty gives back the record's name),
/// Cancel or Esc changes nothing.
/// </summary>
sealed class RenameBuildingDialog(PlayerInterface player)
{
    /// <summary>
    /// Opens the dialog for site <paramref name="site"/> with <paramref name="current"/> in the box.
    /// </summary>
    internal void Ask(string site, string current)
    {
        string caption = Loc.Tr("Rename").ToUpperInvariant();
        player.PromptText(caption, Loc.Tr("Leave it empty for the building's own name."), Loc.Tr("Rename"), current, RenameSite.MaxLength,
            name => Rename(site, name), caption, TitleMenu.UpperTr("CANCEL"));
    }

    /// <summary>
    /// Rename: the site takes the name typed, with the click sound.
    /// </summary>
    void Rename(string site, string name)
    {
        player.InterfaceSounds.Sound("General_Click");
        player.Say(new RenameSite(site, name) { Tick = player.Session.CommandTick });
    }
}
