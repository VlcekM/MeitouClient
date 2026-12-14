using Meitou.Simulation.Construction;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, renting (docs/agent-playtest.md "Seats", docs/simulation.md "Renting"): <c>house-rent-out</c>,
/// <c>house-rent</c> and <c>house-lease-end</c> send <see cref="ListHouseForRentCommand"/>, <see cref="RentListedHouseCommand"/> and
/// <see cref="EndLeaseCommand"/>. As the clan commands (<see cref="AgentClans"/>): in a world the first argument is the seat that gives the
/// command; on a replica the commands are the connection's own seat's and go through the server's gate.
/// </summary>
sealed class AgentLeases(GameHost host, AgentSeats seats, AgentClans clans)
{
    #region Commands

    /// <summary>
    /// Registers the renting commands with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("house-rent-out", "house-rent-out [<seat>] <building key> <rent a day, 0 unlists>", "the seat lists its house for rent on the house "
            + "market", ControlRentOut);
        add("house-rent", "house-rent [<seat>] <building key>", "the seat rents a house listed for rent at its listed rent (pays the first day)",
            ControlRent);
        add("house-lease-end", "house-lease-end [<seat>] <building key>", "the tenant hands a rented house back now; the landlord gives notice",
            ControlEnd);
    }

    /// <summary>
    /// The <c>house-rent-out</c> command.
    /// </summary>
    void ControlRentOut(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryArgs(args, con, "house-rent-out", 2, out int seat, out var rest)) return;
        if (!long.TryParse(rest[1], out long rent))
        {
            con.Error("the rent is a whole number of cats");
            return;
        }

        string building = rest[0];
        var command = new ListHouseForRentCommand(building, rent) { Tick = seats.Tick, Seat = Math.Max(seat, 0) };
        clans.Send(con, command, () => Listed(building) == (rent > 0) ? (rent > 0 ? "listed for rent" : "unlisted") : null,
            "not listed (see the faction's messages)");
    }

    /// <summary>
    /// The <c>house-rent</c> command.
    /// </summary>
    void ControlRent(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryArgs(args, con, "house-rent", 1, out int seat, out var rest)) return;

        string building = rest[0];
        if (Listing(building) is not { Rent: true } listing)
        {
            con.Error($"{building} is not listed for rent");
            return;
        }

        var command = new RentListedHouseCommand(building, listing.Price) { Tick = seats.Tick, Seat = Math.Max(seat, 0) };
        clans.Send(con, command, () => Listed(building) ? null : "rented", "not rented (see the faction's messages)");
    }

    /// <summary>
    /// The <c>house-lease-end</c> command.
    /// </summary>
    void ControlEnd(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryArgs(args, con, "house-lease-end", 1, out int seat, out var rest)) return;

        string building = rest[0];
        var command = new EndLeaseCommand(building) { Tick = seats.Tick, Seat = Math.Max(seat, 0) };
        clans.Send(con, command, () => Leased(building) ? Ending(building) : "lease ended", "lease unchanged (see the faction's messages)");
    }

    #endregion

    #region Arguments and state

    /// <summary>
    /// The seat and the <paramref name="count"/> arguments after it; false (with the usage printed) when they are not given.
    /// </summary>
    bool TryArgs(IReadOnlyList<string> args, DevConsole con, string name, int count, out int seat, out List<string> rest)
    {
        (seat, rest) = (-1, []);
        if (!host.AgentWorld.Loaded(con) || !clans.TrySeat(args, con, out seat, out int next)) return false;

        rest = [.. args.Skip(next)];
        if (rest.Count == count) return true;

        con.Error($"usage: {name} [<seat>] <building key>" + (count > 1 ? " <rent>" : ""));
        return false;
    }

    /// <summary>
    /// The market listing of <paramref name="building"/> in the current snapshot, or null.
    /// </summary>
    HouseMarketListing? Listing(string building) =>
        host.Session.CurrentSnapshot.HouseListings.FirstOrDefault(l => l.Building == building);

    /// <summary>
    /// Whether <paramref name="building"/> is listed for rent.
    /// </summary>
    bool Listed(string building) => Listing(building) is { Rent: true };

    /// <summary>
    /// Whether <paramref name="building"/> is rented out: the world's leases, or on a replica the snapshot's when the panel shows that house.
    /// </summary>
    bool Leased(string building) => clans.InWorld
        ? host.LocalSession.World.Players.Leases.IsLeased(building)
        : host.Session.CurrentSnapshot.InspectedLease is { } shown && shown.Building == building;

    /// <summary>
    /// The reply to a landlord's notice: the lease ending, once the notice is given; null before.
    /// </summary>
    string? Ending(string building)
    {
        if (!clans.InWorld)
            return host.Session.CurrentSnapshot.InspectedLease is { EndsIn: >= 0 } shown && shown.Building == building ? "notice given" : null;

        var world = host.LocalSession.World;
        int landlord = world.Players.Leases.LandlordOf(building);
        return world.Players.Leases.ViewOf(world, building, landlord) is { EndsIn: >= 0 } ? "notice given" : null;
    }

    #endregion
}
