using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What one publish holds that depends on a human faction only (<see cref="SnapshotBucket.Faction"/>, docs/replication.md "Snapshot members"):
/// the faction's world views, the characters whose faction members differ from their neutral values, and the relation row the replica derives
/// <see cref="CharacterSnapshot.HostileToPlayer"/> from. Made once per faction a publish, whatever the number of its seats.
/// </summary>
public sealed class FactionPart
{
    /// <summary>
    /// The shared wearers and the faction's exceptions, both captured with the publish.
    /// </summary>
    readonly FactionCharacters _selection;

    /// <summary>
    /// The merged list when this faction needs its own.
    /// </summary>
    IReadOnlyList<CharacterSnapshot>? _characters;

    /// <summary>
    /// The faction.
    /// </summary>
    public PlayerFaction Faction { get; }

    /// <summary>
    /// A snapshot that carries the faction's world members (<see cref="WorldSnapshot.Towns"/>, <see cref="WorldSnapshot.Research"/> and the other
    /// <see cref="SnapshotBucket.Faction"/> ones); its other members hold neutral values and are not the faction's to send.
    /// </summary>
    public WorldSnapshot Views => OverlayMembers<World.CachedFactionViews>.Snapshot(in Fields, Fields.Tick, ref _views);

    /// <summary>
    /// Full public representation, made on first request. The encoder reads the compact fields directly.
    /// </summary>
    WorldSnapshot? _views;

    /// <summary>
    /// Only this bucket's fields, frozen on the publishing thread.
    /// </summary>
    internal readonly World.CachedFactionViews Fields;

    /// <summary>
    /// The characters whose <see cref="SnapshotBucket.Faction"/> members differ from their neutral values: a human character of the faction's shop
    /// (<see cref="CharacterSnapshot.IsTrader"/>), a sleeper or unconscious NPC in the faction's building
    /// (<see cref="CharacterSnapshot.InPlayerBuilding"/>) and an NPC fighting one of the faction's characters
    /// (<see cref="CharacterSnapshot.FightsPlayer"/>). Each is a copy of its public snapshot with the faction members filled; read only those
    /// members from it.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> Characters => _selection.Resolve(ref _characters);

    /// <summary>
    /// The machines of the buildings of the faction and its allies, wherever they stand (neutral views, in the order of
    /// <see cref="ReplicationParts.PublicMachines"/>): a replica holds them besides the machines of the zones it holds.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> Machines { get; }

    /// <summary>
    /// Whether every faction is hostile to this one: the world has no relation table or the faction has no place in it.
    /// </summary>
    public bool HostileToAll { get; }

    /// <summary>
    /// Per faction list place, whether the faction's relation to it is hostile (<see cref="FactionRelations.IsHostile"/>): the row the replica
    /// derives <see cref="CharacterSnapshot.HostileToPlayer"/> from (<see cref="HostileTo"/>). A place beyond the row is a faction the table does
    /// not know, hostile.
    /// </summary>
    public IReadOnlyList<bool> HostileRow { get; }

    /// <summary>
    /// The faction part of <paramref name="faction"/>, <paramref name="hostileToAll"/> and <paramref name="hostileRow"/> from the world's relations
    /// (<see cref="World.HostileRowOf"/>; an empty row when every faction is hostile).
    /// </summary>
    internal FactionPart(PlayerFaction faction, in World.CachedFactionViews views, FactionCharacters characters, bool hostileToAll,
        IReadOnlyList<bool> hostileRow, IReadOnlyList<MachineSnapshot> machines)
    {
        Machines = machines;
        Faction = faction;
        Fields = views;
        _selection = characters;
        HostileToAll = hostileToAll;
        HostileRow = hostileRow;
    }

    /// <summary>
    /// Whether a character of faction place <paramref name="faction"/> is hostile to this faction's players, apart from fighting them
    /// (<see cref="CharacterFacts.HostileToPlayer"/> by the row).
    /// </summary>
    public bool HostileTo(int faction) => SnapshotDerive.IsHostile(HostileToAll, HostileRow, faction);
}
