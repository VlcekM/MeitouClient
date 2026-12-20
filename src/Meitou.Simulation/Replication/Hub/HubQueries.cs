using Meitou.Simulation.Population;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Answers a client's queries (docs/replication.md "Replica session"): what the interface asks of the live world that no snapshot member carries.
/// Runs on the tick thread, between ticks, so it reads the world as the host's own interface does.
/// </summary>
sealed class HubQueries(HubReplies replies, HubHost host)
{
    /// <summary>
    /// Builds each answer.
    /// </summary>
    readonly WireWriter _writer = new(1024);

    /// <summary>
    /// Answers query <paramref name="id"/> of <paramref name="kind"/> from <paramref name="client"/>; a kind this server does not know is not answered.
    /// </summary>
    public void Answer(World world, HubClient client, IReadOnlyList<HubClient> clients, uint id, QueryKind kind)
    {
        if (client.Seat is not { } seat) return;

        _writer.Reset();
        HubProtocol.WriteReplyHeader(_writer, id, kind);
        switch (kind)
        {
            case QueryKind.FactionInfo:
                WriteFactionInfo(world, seat);
                break;
            default:
                if (!host.Answer(world, client, clients, kind, _writer)) return;
                break;
        }

        replies.Send(client, _writer.Written);
    }

    /// <summary>
    /// The Faction tab's contracts and events for the seat's faction, and the Thieves Guild membership.
    /// </summary>
    void WriteFactionInfo(World world, Player.PlayerSeat seat)
    {
        var population = world.SystemOf<PopulationSystem>();
        Func<int, string?> name = faction => FactionName(world, population?.Data, faction);
        var contracts = world.ActiveContracts(name, seat.Faction);
        var events = population?.UpcomingEvents(world, name, seat.Faction.Index) ?? [];
        bool thievesGuild = population?.Data.ThievesGuildMember(seat.Faction.Index) ?? false;
        QueryAnswers.WriteFactionInfo(_writer, contracts, events, thievesGuild);
    }

    /// <summary>
    /// A faction's name: a human faction's as its players renamed it, else the data's.
    /// </summary>
    static string? FactionName(World world, PopulationData? data, int faction)
    {
        foreach (var human in world.Players.Factions)
        {
            if (human.Index == faction && human.FactionName is { } renamed) return renamed;
        }

        return data is { } d && d.Relations.Knows(faction) ? d.FactionRecord(faction).Name : null;
    }
}
