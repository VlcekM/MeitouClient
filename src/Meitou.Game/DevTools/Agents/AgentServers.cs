using Meitou.Game.Multiplayer;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, joining and leaving a server in this game (docs/agent-playtest.md "Server and bots"): the Multiplayer window's
/// Join and the game menu's Main menu, without typing into the window.
/// </summary>
sealed class AgentServers(GameHost host)
{
    /// <summary>
    /// Registers the commands with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("join", "join [<address> [--name <player name>] | --cancel]", "joins a server in this game as the Multiplayer window's Join does (an "
            + "address, an invite link, a +connect text or a Steam lobby); `state` shows the world once seated. --cancel gives the attempt up as the "
            + "window's Cancel does, or stops a reconnect after a lost link. Without an address: whether a join is connecting or reconnecting, the "
            + "server played on (and whether as its host) and the last failure",
            ControlJoin);

        add("leave", "leave", "leaves the server or the game for the title, as the game menu's Main menu does", ControlLeave);
    }

    /// <summary>
    /// The <c>join</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlJoin(IReadOnlyList<string> args, DevConsole con)
    {
        if (args.Count == 0)
        {
            string server = host.Replica is { } replica ? replica.Remote + (replica.IsHost ? " as host" : "") : "none";
            con.Print($"connecting {host.Servers.Connecting}, reconnecting {host.Servers.Reconnecting}, server {server}, last failure {host.Servers.LastFailure ?? "none"}");
            return;
        }

        if (args is ["--cancel"])
        {
            if (host.Servers.Reconnecting) host.Servers.CancelReconnect();
            else host.Servers.Cancel();

            con.Print("cancelled");
            return;
        }

        string name = args is [_, "--name", var given] ? given : host.Player.MultiplayerDialog.PlayerId;
        if (args.Count is not (1 or 3) || !JoinInput.TryParse(args[0], out var request))
        {
            con.Error("usage: join [<address> [--name <player name>] | --cancel]");
            return;
        }

        if (!Simulation.Replication.Protocol.HubProtocol.IsPlayerId(name))
        {
            con.Error("join needs a valid --name or a saved multiplayer name");
            return;
        }

        if (!host.Servers.Start(request, name))
        {
            con.Error("cannot join now: the title is not shown, a join is connecting or a load is running");
            return;
        }

        con.Print($"connecting to {request.Display} as {name}");
    }

    /// <summary>
    /// The <c>leave</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlLeave(IReadOnlyList<string> args, DevConsole con)
    {
        if (host.Player.TitleOpen)
        {
            con.Error("the title is shown already");
            return;
        }

        host.NewGame.MainMenuRequested = true;
        con.Print("leaving");
    }
}
