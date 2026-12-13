using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The server's greeting (<c>--motd</c>, docs/replication.md "Server rules") in a message box the player closes with Ok, once the joined world shows
/// and no other box is open. It shows once per join from the title: a lost link joined again shows it only when its text changed.
/// </summary>
sealed class MotdPrompt(PlayerInterface player)
{
    /// <summary>
    /// The greeting shown since the game joined from the title: the server's address as given and the text.
    /// </summary>
    (string Remote, string Text)? _shown;

    /// <summary>
    /// Once a frame: shows the connection's greeting when it is new and the game can show it.
    /// </summary>
    public void Poll()
    {
        if (player.HostMenu.Connection is not { } connection)
        {
            _shown = null;
            return;
        }

        if (connection.Motd is not { Length: > 0 } text) return;
        if ((connection.Remote, text) == _shown || !CanShow(connection)) return;

        _shown = (connection.Remote, text);
        player.PlainMessageBox(Localisation.Loc.Tr("Message of the day").ToUpperInvariant(), text);
    }

    /// <summary>
    /// Whether the box can open now: seated in a world that shows, with the interface up and no other box open.
    /// </summary>
    bool CanShow(ReplicaConnection connection) =>
        connection is { State: LinkState.Seated, Latest: not null }
        && player.UiVisible
        && !player.TitleOpen
        && player.Frontend.PendingConfirmation is null;
}
