using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What one publish holds that depends on one seat (<see cref="SnapshotBucket.Seat"/>, docs/replication.md "Snapshot members"): the seat's windows,
/// sessions, held item and selection's panels, and only the characters its selection, inspection, pointer and open windows single out.
/// </summary>
public sealed class SeatPart
{
    /// <summary>
    /// The seat.
    /// </summary>
    public PlayerSeat Seat { get; }

    /// <summary>
    /// The faction at publication. The encoder can run after the live seat has changed factions.
    /// </summary>
    internal int FactionIndex { get; }

    /// <summary>
    /// A snapshot that carries the seat's world members (<see cref="WorldSnapshot.OpenLoot"/>, <see cref="WorldSnapshot.Held"/>,
    /// <see cref="WorldSnapshot.Machines"/> and the other <see cref="SnapshotBucket.Seat"/> ones); its other members hold neutral values and are not
    /// the seat's to send. Its <see cref="WorldSnapshot.Machines"/> is the whole list as the seat sees it: <see cref="ShownMachines"/> in place of
    /// the neutral entries, the open container's machine last.
    /// </summary>
    public WorldSnapshot Views => OverlayMembers<SeatFields>.Snapshot(in Fields, Fields.Tick, ref _views);

    /// <summary>
    /// Full public representation, made on first request. The encoder reads the compact fields directly.
    /// </summary>
    WorldSnapshot? _views;

    /// <summary>
    /// Only this bucket's fields, frozen on the publishing thread.
    /// </summary>
    internal readonly SeatFields Fields;

    /// <summary>
    /// The characters the seat singles out: its selection, the inspected and pointed ones, the open loot's body, the windows pinned to a character
    /// and the trade's held customer. Each is a copy of its public snapshot with the faction and seat members filled as the seat sees them; read
    /// only the <see cref="SnapshotBucket.Seat"/> members from it. Every other character has the neutral seat members.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> Characters => Sources;

    /// <summary>
    /// Public sources in slot order, replaced by this seat's copies before the part is published.
    /// </summary>
    internal readonly CharacterSnapshot[] Sources;

    /// <summary>
    /// The sites of the machines whose storage the seat's windows show; their <see cref="WorldSnapshot.Machines"/> entries differ from the
    /// neutral ones.
    /// </summary>
    public IReadOnlyList<string> ShownMachines { get; }

    /// <summary>
    /// The selection's first member that could knock someone out from behind, or <see cref="CharacterId.None"/>: the replica derives
    /// <see cref="CharacterSnapshot.CanStealthKo"/> against it (<see cref="SnapshotDerive.CanStealthKo"/>).
    /// </summary>
    public CharacterId KoAttacker { get; }

    /// <summary>
    /// What the publish read of the seat for this part, kept for the full snapshots made from it.
    /// </summary>
    internal readonly World.ViewerFacts Facts;

    /// <summary>
    /// The seat's part of <paramref name="seat"/>.
    /// </summary>
    internal SeatPart(PlayerSeat seat, in SeatFields views, CharacterSnapshot[] characters, IReadOnlyList<string> shownMachines,
        CharacterId koAttacker, in World.ViewerFacts facts)
    {
        Seat = seat;
        FactionIndex = seat.Faction.Index;
        Fields = views;
        Sources = characters;
        Facts = facts;
        ShownMachines = shownMachines;
        KoAttacker = koAttacker;
    }
}
