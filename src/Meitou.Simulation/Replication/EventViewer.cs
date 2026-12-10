using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What one client is sent of a send's events (docs/replication.md "World events"): the streams it turned on, the zones it has in view and who
/// it is (its faction and its seat, for the events addressed to them).
/// </summary>
public sealed class EventViewer
{
    /// <summary>
    /// The zones around the centre, as far as the client sees them: the 3x3 of the replica's view.
    /// </summary>
    public const int ViewReach = 1;

    /// <summary>
    /// A viewer that sees <paramref name="zones"/> (null: the whole world), with the faction (-1: none) and seat of its client and the streams it
    /// <paramref name="wanted"/>.
    /// </summary>
    public EventViewer(int faction, int seat, EventStreams wanted, IReadOnlySet<ZoneCoordinate>? zones)
    {
        Faction = faction;
        Seat = seat;
        Wanted = wanted;
        Zones = zones;
    }

    /// <summary>
    /// A viewer that sees the 3x3 zones around <paramref name="centre"/>.
    /// </summary>
    public static EventViewer Around(ZoneCoordinate centre, int faction, int seat, EventStreams wanted)
    {
        var zones = new HashSet<ZoneCoordinate>();
        for (int dx = -ViewReach; dx <= ViewReach; dx++)
        {
            for (int dy = -ViewReach; dy <= ViewReach; dy++) zones.Add(new ZoneCoordinate(centre.X + dx, centre.Y + dy));
        }

        return new EventViewer(faction, seat, wanted, zones);
    }

    /// <summary>
    /// The human faction of the client (a position in the world's faction list; -1: none).
    /// </summary>
    public int Faction { get; }

    /// <summary>
    /// The client's seat.
    /// </summary>
    public int Seat { get; }

    /// <summary>
    /// The streams the client turned on.
    /// </summary>
    public EventStreams Wanted { get; }

    /// <summary>
    /// The zones in view; null: every zone.
    /// </summary>
    public IReadOnlySet<ZoneCoordinate>? Zones { get; }

    /// <summary>
    /// Whether the client gets <paramref name="e"/>: its stream is on, it does not derive the event itself (<see cref="EventStreams.Derived"/>), it is addressed to the client (or to everyone) and, when it has a place, the
    /// place is in view.
    /// </summary>
    public bool Admits(WorldEvent e)
    {
        if ((Wanted & e.Stream) == 0) return false;
        if ((Wanted & EventStreams.Derived) != 0 && e.Derivable) return false;
        if (!AddressedToMe(e.Audience)) return false;

        return !e.Positional || Zones is null || Zones.Contains(e.Zone);
    }

    /// <summary>
    /// Whether <paramref name="audience"/> includes this client.
    /// </summary>
    bool AddressedToMe(EventAudience audience) => audience.Kind switch
    {
        EventAudienceKind.Public => true,
        EventAudienceKind.Faction => audience.Target == Faction,
        _ => audience.Target == Seat,
    };
}
