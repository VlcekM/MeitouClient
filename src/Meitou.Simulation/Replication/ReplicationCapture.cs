using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What a server send reads of the world, taken at once on the thread that ticks it (docs/replication.md "Capture and encode"): the publish's
/// <see cref="ReplicationParts"/> with every lazy part made (the public machines and their zones), the part of each faction and seat in play, the
/// stealth masks and the faction membership of each prepared seat. After <see cref="Take"/> the capture touches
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
    readonly Lazy<StealthMasks> _masks;

    /// <summary>
    /// Visibility indexes built by the encoder from the captured sides and spotters.
    /// </summary>
    public StealthMasks Masks => _masks.Value;

    /// <summary>
    /// The part of each faction in play, by faction index.
    /// </summary>
    public (int Index, FactionPart Part)[] Factions { get; }

    /// <summary>
    /// The part of each seat in play, by seat id.
    /// </summary>
    public (int Id, SeatPart Part)[] Seats { get; }

    /// <summary>
    /// Seat membership by faction frozen on the world thread for the encoder.
    /// </summary>
    readonly Lazy<ILookup<int, SeatPart>> _detailSeats;

    /// <summary>
    /// The world, weakly: a send of another world is not a previous one.
    /// </summary>
    public WeakReference<World> WorldRef => new(_world);

    /// <summary>
    /// Whether this publish stops the clock, including loading holds.
    /// </summary>
    internal bool Paused { get; private init; }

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
    ReplicationCapture(World world, ReplicationParts parts, IReadOnlyList<StealthMasks.Sneaker> sneakers,
        (int Index, FactionPart Part)[] factions, (int Id, SeatPart Part)[] seats)
    {
        _world = world;
        Parts = parts;
        _masks = new(() => sneakers.Count == 0 ? StealthMasks.None : new StealthMasks(sneakers));
        Factions = factions;
        Seats = seats;

        var details = parts.DetailSeats();
        _detailSeats = new(() => details.ToLookup(static p => p.FactionIndex));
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
        var factions = seats.Select(static s => s.Faction).DistinctBy(static f => f.Index).ToArray();
        parts.CountFactions(factions);

        world.BeginWorkerBurst();
        try
        {
            parts.PrepareSeats(seats);
            parts.PrepareFactions(factions);
        }
        finally
        {
            world.EndWorkerBurst();
        }

        var factionParts = new (int, FactionPart)[factions.Length];
        for (int i = 0; i < factions.Length; i++) factionParts[i] = (factions[i].Index, parts.FactionOf(factions[i]));

        var seatParts = new (int, SeatPart)[seats.Count];
        for (int i = 0; i < seats.Count; i++) seatParts[i] = (seats[i].Id, parts.SeatOf(seats[i]));

        return new ReplicationCapture(world, parts, StealthMasks.Find(parts), factionParts, seatParts)
        {
            Paused = world.Snapshot.Clock.IsPaused,
        };
    }

    /// <summary>
    /// Whether the snapshot ring still holds the captured publish's characters: no later publish has begun refilling them. Read after the last read
    /// of them; a send made while it is false is abandoned.
    /// </summary>
    public bool IsIntact => _world.PublishSerial - PublishSerial <= RingSlack;

    /// <summary>
    /// The seats a send is made for: <paramref name="wanted"/> (null: every seat but the host's).
    /// </summary>
    static List<PlayerSeat> SeatsOf(World world, IReadOnlyCollection<int>? wanted)
    {
        var all = world.Players.Seats;
        var seats = new List<PlayerSeat>(wanted?.Count ?? all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            var seat = all[i];
            if (wanted is null ? seat.Id != 0 : wanted.Contains(seat.Id)) seats.Add(seat);
        }

        return seats;
    }

    /// <summary>
    /// The selected and inspected characters of a captured faction. Runs beside the next tick.
    /// </summary>
    internal IReadOnlyList<CharacterSnapshot> DetailsOf(int faction) => ReplicationParts.CollectDetails(_detailSeats.Value[faction]);

    /// <summary>
    /// The keys of the zones round the characters of <paramref name="faction"/> (the 3 x 3 block of each zone one of its squads' members stands in).
    /// </summary>
    internal int[] ZonesAround(FactionPart faction)
    {
        var centres = new HashSet<int>();

        foreach (var squad in faction.Views.PlayerSquads)
        {
            foreach (var member in squad.Members)
            {
                if (Parts.Character(member.Slot) is { } c) centres.Add(ZoneKeys.KeyAt(c.Position.X, c.Position.Z));
            }
        }

        return [.. centres.SelectMany(ZoneKeys.Around).Distinct()];
    }
}
