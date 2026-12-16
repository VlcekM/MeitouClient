using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What a server send reads of the world, taken at once on the thread that ticks it (docs/replication.md "Capture and encode"): the publish's
/// <see cref="ReplicationParts"/> with every lazy part made (the public machines and their zones), the part of each faction and seat in play, the
/// stealth masks, the sneakers each faction may see and the zones round each faction's characters. After <see cref="Take"/> the capture touches
/// the world no more, so
/// <see cref="ReplicationSend.Encode(ReplicationCapture, ReplicationSend?, bool, Action{int, Action{int}})"/> may run beside the world's next ticks,
/// as long as the snapshot ring still holds the publish's characters (<see cref="IsIntact"/>).
/// </summary>
internal sealed class ReplicationCapture
{
    /// <summary>
    /// How many publishes after the captured one a read may still end: the ring refills the captured characters while it makes the publish
    /// <see cref="World.SnapshotSets"/> after (docs/simulation.md "Snapshots"), when <see cref="World.PublishSerial"/> still counts the one before
    /// that.
    /// </summary>
    const int RingSlack = World.SnapshotSets - 2;

    /// <summary>
    /// The world the capture is of.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// The parts of the publish, with the shared ones made.
    /// </summary>
    public ReplicationParts Parts { get; }

    /// <summary>
    /// The sneaking characters and who may see them.
    /// </summary>
    public StealthMasks Masks { get; }

    /// <summary>
    /// The part of each faction in play, by faction index.
    /// </summary>
    public IReadOnlyDictionary<int, FactionPart> Factions { get; }

    /// <summary>
    /// The part of each seat in play, by seat id.
    /// </summary>
    public IReadOnlyDictionary<int, SeatPart> Seats { get; }

    /// <summary>
    /// The characters the seats of each faction in play select or inspect, by faction index (<see cref="ReplicationParts.DetailsOf"/>).
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<CharacterSnapshot>> Details { get; }

    /// <summary>
    /// The sneakers each faction in play may see as public records, by faction index (<see cref="StealthMasks.SeenBy"/>).
    /// </summary>
    public IReadOnlyDictionary<int, List<CharacterSnapshot>> Revealed { get; }

    /// <summary>
    /// The keys of the zones round each faction's characters, by faction index (<see cref="ReplicationSend.OwnZones"/>).
    /// </summary>
    public Dictionary<int, int[]> OwnZones { get; }

    /// <summary>
    /// The world, weakly: a send of another world is not a previous one.
    /// </summary>
    public WeakReference<World> WorldRef => new(_world);

    /// <summary>
    /// The tick of the publish.
    /// </summary>
    public long Tick => Parts.Tick;

    /// <summary>
    /// The publish's counter (<see cref="World.PublishSerial"/>).
    /// </summary>
    public long PublishSerial => Parts.PublishSerial;

    /// <summary>
    /// The capture of <paramref name="world"/>'s last publish.
    /// </summary>
    ReplicationCapture(World world, ReplicationParts parts, StealthMasks masks, Dictionary<int, FactionPart> factions,
        Dictionary<int, SeatPart> seats)
    {
        _world = world;
        Parts = parts;
        Masks = masks;
        Factions = factions;
        Seats = seats;
        Revealed = factions.Keys.ToDictionary(static f => f, f => RevealedTo(masks, f));
        Details = factions.Values.ToDictionary(static f => f.Faction.Index, f => parts.DetailsOf(f.Faction));
        OwnZones = factions.Values.ToDictionary(static f => f.Faction.Index, f => ZonesAround(parts, f));
    }

    /// <summary>
    /// Takes the capture of <paramref name="world"/>'s last publish (<see cref="World.PublishedParts"/>) for the seats <paramref name="wanted"/>
    /// (null: every seat but the host's), on the thread that ticks the world.
    /// </summary>
    public static ReplicationCapture Take(World world, IReadOnlyCollection<int>? wanted)
    {
        var parts = world.PublishedParts;
        var seats = SeatsOf(world, wanted);

        parts.Freeze();
        parts.CountFactions(seats.Select(static s => s.Faction));
        parts.PrepareSeats(seats);

        var factions = seats.Select(static s => s.Faction).DistinctBy(static f => f.Index).ToArray();
        parts.PrepareFactions(factions);

        var factionParts = factions.ToDictionary(static f => f.Index, parts.FactionOf);
        var seatParts = seats.DistinctBy(static s => s.Id).ToDictionary(static s => s.Id, parts.SeatOf);

        return new ReplicationCapture(world, parts, StealthMasks.Find(parts), factionParts, seatParts);
    }

    /// <summary>
    /// Whether the snapshot ring still holds the captured publish's characters: no later publish has begun refilling them. Read after the last read
    /// of them; a send made while it is false is abandoned.
    /// </summary>
    public bool IsIntact => _world.PublishSerial - PublishSerial <= RingSlack;

    /// <summary>
    /// The seats a send is made for: <paramref name="wanted"/> (null: every seat but the host's).
    /// </summary>
    static List<PlayerSeat> SeatsOf(World world, IReadOnlyCollection<int>? wanted) =>
        world.Players.Seats.Where(s => wanted is null ? s.Id != 0 : wanted.Contains(s.Id)).ToList();

    /// <summary>
    /// The sneakers a faction may see: its side's whole, the ones only spotted without what is the sneaker's side's to know.
    /// </summary>
    static List<CharacterSnapshot> RevealedTo(StealthMasks masks, int faction)
    {
        var list = new List<CharacterSnapshot>();

        foreach (var (character, ownSide) in masks.SeenBy(faction)) list.Add(ownSide ? character : StealthMasks.Stripped(character));

        return list;
    }

    /// <summary>
    /// The keys of the zones round the characters of <paramref name="faction"/> (the 3 x 3 block of each zone one of its squads' members stands in).
    /// </summary>
    static int[] ZonesAround(ReplicationParts parts, FactionPart faction)
    {
        var centres = new HashSet<int>();

        foreach (var squad in faction.Views.PlayerSquads)
        {
            foreach (var member in squad.Members)
            {
                if (parts.Character(member.Slot) is { } c) centres.Add(ZoneKeys.KeyAt(c.Position.X, c.Position.Z));
            }
        }

        return [.. centres.SelectMany(ZoneKeys.Around).Distinct()];
    }
}
