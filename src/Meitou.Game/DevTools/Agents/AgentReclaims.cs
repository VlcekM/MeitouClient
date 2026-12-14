using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, eminent domain (docs/agent-playtest.md "Seats", docs/simulation.md "Eminent domain"): <c>house-reclaim</c> and
/// <c>house-reclaim-cancel</c> send <see cref="HouseReclaimCommand"/> and <see cref="HouseReclaimCancelCommand"/>. As the clan commands
/// (<see cref="AgentClans"/>): in a world the first argument is the seat that gives the command; on a replica the commands are the connection's own
/// seat's, go through the server's gate, and need the house shown on the panel (its compensation and state come from the snapshot).
/// </summary>
sealed class AgentReclaims(GameHost host, AgentSeats seats, AgentClans clans)
{
    #region Commands

    /// <summary>
    /// Registers the eminent domain commands with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("house-reclaim", "house-reclaim [<seat>] <building key> [--admin]", "the seat reclaims a house its faction's town has sold (an admin's "
            + "--admin, for a town no human faction owns) at the compensation it would pay now; replies once the notice runs", ControlReclaim);
        add("house-reclaim-cancel", "house-reclaim-cancel [<seat>] <building key> [--admin]", "the seat calls off a reclaim under notice",
            ControlCancel);
    }

    /// <summary>
    /// The <c>house-reclaim</c> command.
    /// </summary>
    void ControlReclaim(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryArgs(args, con, "house-reclaim", out int seat, out string building, out bool admin)) return;
        if (ViewOf(seat, building) is not { HoursLeft: < 0 } view)
        {
            con.Error($"{building} cannot be reclaimed by the seat's faction now (not shown on the panel, or a reclaim is already under notice)");
            return;
        }

        var command = new HouseReclaimCommand(building, view.Cost) { Tick = seats.Tick, Seat = Math.Max(seat, 0), Admin = admin };
        clans.Send(con, command, () => ViewOf(seat, building) is { HoursLeft: < 0 } ? null : "reclaim under notice (or done)",
            "not reclaimed (see the faction's messages)");
    }

    /// <summary>
    /// The <c>house-reclaim-cancel</c> command.
    /// </summary>
    void ControlCancel(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryArgs(args, con, "house-reclaim-cancel", out int seat, out string building, out bool admin)) return;

        var command = new HouseReclaimCancelCommand(building) { Tick = seats.Tick, Seat = Math.Max(seat, 0), Admin = admin };
        clans.Send(con, command, () => ViewOf(seat, building) is { HoursLeft: >= 0 } ? null : "reclaim called off",
            "still under notice (see the faction's messages)");
    }

    #endregion

    #region Arguments and state

    /// <summary>
    /// The seat, the building key and the <c>--admin</c> flag; false (with the usage printed) when they are not given.
    /// </summary>
    bool TryArgs(IReadOnlyList<string> args, DevConsole con, string name, out int seat, out string building, out bool admin)
    {
        (seat, building, admin) = (-1, "", false);
        if (!host.AgentWorld.Loaded(con) || !clans.TrySeat(args, con, out seat, out int next)) return false;

        var rest = args.Skip(next).ToList();
        admin = rest.Remove("--admin");
        if (rest.Count == 1)
        {
            building = rest[0];
            return true;
        }

        con.Error($"usage: {name} [<seat>] <building key> [--admin]");
        return false;
    }

    /// <summary>
    /// The reclaim view of <paramref name="building"/> as the seat's faction sees it: the world's, or on a replica the snapshot's when the panel shows
    /// that house.
    /// </summary>
    HouseReclaimView? ViewOf(int seat, string building)
    {
        if (!clans.InWorld)
            return host.Session.CurrentSnapshot.InspectedReclaim is { } shown && shown.Building == building ? shown : null;

        var world = host.LocalSession.World;
        return world.Players.Reclaims.ViewOf(world, world.SystemOf<PopulationSystem>()?.Data, building, clans.FactionOf(seat));
    }

    #endregion
}
