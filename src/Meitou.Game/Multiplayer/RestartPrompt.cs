namespace Meitou.Game.Multiplayer;

/// <summary>
/// The offer of a new clan on a clans server (docs/simulation.md "Players", Restart): a player whose faction has nobody left
/// (<see cref="Simulation.Player.SeatView.NobodyLeft"/>: joined on a clan that was wiped out, or lost its last character) is asked once whether to
/// start a new one, as the Restart button asks. Declined, the HUD's Restart button stays (<see cref="Ui.Hud.HudBanners"/>).
/// </summary>
sealed class RestartPrompt(PlayerInterface player)
{
    /// <summary>
    /// The faction the offer was made for (-1: none), so it is made once; forgotten when somebody is in the faction again or the seat plays another.
    /// </summary>
    int _offered = -1;

    /// <summary>
    /// Once a frame: asks when nobody is left in the viewer's faction and the game can show the box.
    /// </summary>
    public void Poll()
    {
        var viewer = player.Viewer;
        if (!player.Frontend.CanRestart || !viewer.NobodyLeft)
        {
            _offered = -1;
            return;
        }

        if (_offered == viewer.Faction || !CanShow()) return;

        _offered = viewer.Faction;
        player.Frontend.OfferRestart();
    }

    /// <summary>
    /// Whether the box can open now: the world shows, with the interface up, and no other box or window that takes the screen is open.
    /// </summary>
    bool CanShow() =>
        player.UiVisible
        && !player.TitleOpen
        && !player.ModalOpen
        && !player.CharacterEditor.EditorOpen
        && !player.Session.ZonesLoading
        && player.Frontend.PendingConfirmation is null;
}
