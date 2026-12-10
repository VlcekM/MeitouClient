using Meitou.Simulation;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// What a client holds of the streams of a send before they are put together into a snapshot: the tables, the global and overlay members, the characters
/// of each zone and of the overlays. It reads the payloads of <see cref="ReplicationSend"/> as they are (no frame), so a test can check the codec on its
/// own.
/// </summary>
sealed class StreamDecoder
{
    /// <summary>
    /// The strings and clips.
    /// </summary>
    public WireTables Tables { get; } = new();

    /// <summary>
    /// The decoded value of each world member, by <see cref="WorldMember.Index"/>.
    /// </summary>
    public object?[] Values { get; } = new object?[WorldMembers.All.Count];

    /// <summary>
    /// The public characters of each zone.
    /// </summary>
    public Dictionary<int, Dictionary<CharacterId, CharacterSnapshot>> Zones { get; } = [];

    /// <summary>
    /// The sneakers the faction overlay reveals.
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> Revealed { get; } = [];

    /// <summary>
    /// The characters the faction overlay singles out.
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> FactionCharacters { get; } = [];

    /// <summary>
    /// The details of the characters the faction overlay carries for its seats' selections and inspections.
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> FactionDetails { get; } = [];

    /// <summary>
    /// The characters the seat overlay singles out.
    /// </summary>
    public Dictionary<CharacterId, CharacterSnapshot> SeatCharacters { get; } = [];

    /// <summary>
    /// The relation row of the faction overlay.
    /// </summary>
    public (bool HostileToAll, bool[] Row)? Hostile { get; private set; }

    /// <summary>
    /// The knock-out member of the seat overlay.
    /// </summary>
    public CharacterId KnockOut { get; private set; } = CharacterId.None;

    /// <summary>
    /// The machines' sites in the server's order.
    /// </summary>
    public IReadOnlyList<object> MachineSites { get; private set; } = [];

    /// <summary>
    /// The machines of the faction overlay.
    /// </summary>
    public IReadOnlyList<object> FactionMachines { get; private set; } = [];

    /// <summary>
    /// The spatial members' elements of each zone.
    /// </summary>
    public Dictionary<int, ZoneItems> Items { get; } = [];

    /// <summary>
    /// The seat's changes to the machines list.
    /// </summary>
    public MachineChanges? MachineChanges { get; private set; }

    /// <summary>
    /// The reader.
    /// </summary>
    readonly WireReader _reader = new();

    /// <summary>
    /// Reads a global payload.
    /// </summary>
    public void Global(ReadOnlyMemory<byte> payload)
    {
        _reader.Reset(payload);
        MachineSites = StreamEncoders.ReadGlobal(_reader, Tables, Values, MachineSites);
    }

    /// <summary>
    /// Reads a faction payload.
    /// </summary>
    public void Faction(ReadOnlyMemory<byte> payload, bool keyframe)
    {
        if (keyframe)
        {
            FactionCharacters.Clear();
            Revealed.Clear();
            FactionDetails.Clear();
        }

        _reader.Reset(payload);
        Hostile = StreamEncoders.ReadFaction(_reader, Values) ?? Hostile;
        CharSetCodec.Apply(_reader, OverlayUnits.Faction, Tables, FactionCharacters);
        CharSetCodec.Apply(_reader, PublicUnits.Table, Tables, Revealed);
        CharSetCodec.Apply(_reader, OverlayUnits.Details, Tables, FactionDetails);
        FactionMachines = StreamEncoders.ReadFactionMachines(_reader, FactionMachines);
    }

    /// <summary>
    /// Reads a seat payload.
    /// </summary>
    public void Seat(ReadOnlyMemory<byte> payload, bool keyframe)
    {
        if (keyframe) SeatCharacters.Clear();

        _reader.Reset(payload);
        var changes = MachineChanges;
        KnockOut = StreamEncoders.ReadSeat(_reader, Values, ref changes) ?? KnockOut;
        MachineChanges = changes;
        CharSetCodec.Apply(_reader, OverlayUnits.Seat, Tables, SeatCharacters);
    }

    /// <summary>
    /// Reads a zone payload.
    /// </summary>
    public void Zone(int zone, ReadOnlyMemory<byte> payload, bool keyframe)
    {
        if (keyframe || !Zones.TryGetValue(zone, out var characters)) Zones[zone] = characters = [];

        _reader.Reset(payload);
        CharSetCodec.Apply(_reader, PublicUnits.Table, Tables, characters);

        if (keyframe || !Items.TryGetValue(zone, out var items)) Items[zone] = items = new ZoneItems();

        items.Read(_reader);
    }
}
