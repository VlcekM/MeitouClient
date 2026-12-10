using Meitou.Data.World;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What one publish hands to replication (docs/replication.md "Snapshot members"): the public characters and views shared by every viewer, made once;
/// a <see cref="FactionPart"/> for each human faction and a <see cref="SeatPart"/> for each seat asked for, each made on first request and kept for
/// the publish; and the full <see cref="WorldSnapshot"/> any seat would see, built from them. Valid until the next publish (the characters are the
/// publish's reused objects, docs/simulation.md "Snapshots"). <see cref="World.PublishedParts"/> makes it on request for any world; a server's
/// world asks for it every tick.
/// </summary>
public sealed class ReplicationParts
{
    #region Public part

    /// <summary>
    /// The world the parts are of.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// What the publish found of the world that every viewer's fills share.
    /// </summary>
    readonly World.PublishFacts _facts;

    /// <summary>
    /// The public characters by slot (null: none alive there).
    /// </summary>
    readonly CharacterSnapshot?[] _bySlot;

    /// <summary>
    /// The public characters by zone, made on first use (<see cref="ByZone"/>).
    /// </summary>
    Dictionary<ZoneCoordinate, List<CharacterSnapshot>>? _byZone;

    /// <summary>
    /// The machines with no storage shown, made on first use (<see cref="PublicMachines"/>).
    /// </summary>
    IReadOnlyList<MachineSnapshot>? _publicMachines;

    /// <summary>
    /// The sites of <see cref="PublicMachines"/>, in its order, made on first use (<see cref="MachineSites"/>).
    /// </summary>
    IReadOnlyList<string>? _machineSites;

    /// <summary>
    /// The zone key of each machine's site, made on first use (<see cref="MachineZone"/>).
    /// </summary>
    Dictionary<string, int>? _machineZones;

    /// <summary>
    /// The owner faction of each machine of <see cref="PublicMachines"/>, in its order, made on first use.
    /// </summary>
    int[]? _machineOwners;

    /// <summary>
    /// The snapshot of the publish. Read only its <see cref="SnapshotBucket.Public"/> members and its characters' public ones: the others hold the
    /// first player's values (<see cref="World.Player"/>), which <see cref="FactionOf"/> and <see cref="SeatOf"/> give for any viewer.
    /// </summary>
    public WorldSnapshot Snapshot { get; }

    /// <summary>
    /// The parts of the last publish of <paramref name="world"/>.
    /// </summary>
    internal ReplicationParts(World world, WorldSnapshot snapshot, World.PublishFacts facts)
    {
        _world = world;
        Snapshot = snapshot;
        _facts = facts;
        PublishSerial = world.PublishSerial;
        _bySlot = new CharacterSnapshot?[world.Characters.Previous.Length];

        foreach (var c in snapshot.Characters)
        {
            if ((uint)c.Id.Slot < (uint)_bySlot.Length) _bySlot[c.Id.Slot] = c;
        }
    }

    /// <summary>
    /// The tick of the publish.
    /// </summary>
    public long Tick => Snapshot.Tick;

    /// <summary>
    /// The count of publishes the world had made when this one was (<see cref="World.PublishSerial"/>).
    /// </summary>
    public long PublishSerial { get; }

    /// <summary>
    /// The world the parts are of.
    /// </summary>
    internal World World => _world;

    /// <summary>
    /// The relation table of the publish (null: the world has none): which human factions are allied.
    /// </summary>
    internal Meitou.Data.Gameplay.FactionRelations? Relations => _facts.Population?.Relations;

    /// <summary>
    /// The living characters in slot order, one object each, made once for the publish: read only their <see cref="SnapshotBucket.Public"/> members.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> Characters => Snapshot.Characters;

    /// <summary>
    /// The public character in <paramref name="slot"/> (null: none alive there).
    /// </summary>
    public CharacterSnapshot? Character(int slot) => (uint)slot < (uint)_bySlot.Length ? _bySlot[slot] : null;

    /// <summary>
    /// The zone <paramref name="c"/> stands in (<see cref="WorldLayout.ZoneOf"/> of its position).
    /// </summary>
    public static ZoneCoordinate ZoneOf(CharacterSnapshot c) => WorldLayout.ZoneOf(c.Position.X, c.Position.Z);

    /// <summary>
    /// The public characters by the zone they stand in, in slot order within a zone: what a zone's chunk is encoded from. Made on first use, once
    /// for the publish.
    /// </summary>
    public IReadOnlyDictionary<ZoneCoordinate, List<CharacterSnapshot>> ByZone => _byZone ??= GroupByZone();

    /// <summary>
    /// The machines' views with no storage shown: <see cref="WorldSnapshot.Machines"/>'s neutral value, which a seat's
    /// <see cref="SeatPart.ShownMachines"/> replace in their places.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> PublicMachines => _publicMachines ??= _world.NeutralMachines();

    /// <summary>
    /// The sites of <see cref="PublicMachines"/> in its order: what a replica orders the machines it holds by.
    /// </summary>
    public IReadOnlyList<string> MachineSites => _machineSites ??= [.. PublicMachines.Select(static m => m.Site)];

    /// <summary>
    /// The key of the zone the machine at <paramref name="site"/> stands in (0 for a site that is no machine of the publish).
    /// </summary>
    public int MachineZone(string site)
    {
        _machineZones ??= _world.Machines.All.ToDictionary(static m => m.Site, static m => ZoneKeys.KeyAt(m.Position.X, m.Position.Z));

        return _machineZones.GetValueOrDefault(site);
    }

    /// <summary>
    /// The characters grouped by <see cref="ZoneOf"/>.
    /// </summary>
    Dictionary<ZoneCoordinate, List<CharacterSnapshot>> GroupByZone()
    {
        var zones = new Dictionary<ZoneCoordinate, List<CharacterSnapshot>>();

        foreach (var c in Characters)
        {
            var zone = ZoneOf(c);
            if (!zones.TryGetValue(zone, out var list)) zones[zone] = list = [];

            list.Add(c);
        }

        return zones;
    }

    #endregion

    #region Faction parts

    /// <summary>
    /// The faction parts made so far, by <see cref="PlayerFaction.Index"/>.
    /// </summary>
    readonly Dictionary<int, FactionPart> _factions = [];

    /// <summary>
    /// The human characters (<see cref="CharacterSnapshot.IsPlayer"/>) of the publish, in slot order, made on first use.
    /// </summary>
    List<CharacterSnapshot>? _humans;

    /// <summary>
    /// The unconscious and sleeping NPCs of the publish with the owners of the buildings round them, made on first use.
    /// </summary>
    List<(CharacterSnapshot Character, List<int> Owners)>? _downed;

    /// <summary>
    /// The part of <paramref name="faction"/>: made once for the publish, however many seats play it.
    /// </summary>
    public FactionPart FactionOf(PlayerFaction faction)
    {
        if (_factions.TryGetValue(faction.Index, out var part)) return part;

        var views = _world.FactionViewsOf(faction);
        part = new FactionPart(faction, views, SingledOutByFaction(faction), _facts.Population?.Relations, FriendlyMachines(faction));
        return _factions[faction.Index] = part;
    }

    /// <summary>
    /// The characters whose faction members differ from neutral for <paramref name="faction"/>, filled for it.
    /// </summary>
    List<CharacterSnapshot> SingledOutByFaction(PlayerFaction faction)
    {
        var singled = new List<CharacterSnapshot>();

        foreach (var human in Humans())
        {
            if (Trading.TradeSystem.KeepsFactionShop(_world, human.Id.Slot, faction)) singled.Add(_world.ForFaction(human, _facts, faction));
        }

        foreach (var (sleeper, owners) in Downed())
        {
            if (sleeper.Faction != faction.Index && owners.Contains(faction.Index)) singled.Add(_world.ForFaction(sleeper, _facts, faction));
        }

        singled.Sort(static (a, b) => a.Id.Slot.CompareTo(b.Id.Slot));
        return singled;
    }

    /// <summary>
    /// The machines of the buildings of <paramref name="faction"/> and its allies (<see cref="ProductionSystem.IsFriendlyOwner"/>), neutral views, in
    /// the order of <see cref="PublicMachines"/>: what the faction's windows list wherever the machines stand.
    /// </summary>
    List<MachineSnapshot> FriendlyMachines(PlayerFaction faction)
    {
        var friendly = new List<MachineSnapshot>();
        if (_world.SystemOf<ProductionSystem>() is not { } production) return friendly;

        var owners = _machineOwners ??= [.. PublicMachines.Select(m => production.OwnerOfSite(_world, m.Site))];
        var known = new Dictionary<int, bool>();

        for (int i = 0; i < owners.Length; i++)
        {
            if (!known.TryGetValue(owners[i], out bool yes)) known[owners[i]] = yes = production.IsFriendlyOwner(_world, faction, owners[i]);
            if (yes) friendly.Add(PublicMachines[i]);
        }

        return friendly;
    }

    /// <summary>
    /// The human characters of the publish.
    /// </summary>
    List<CharacterSnapshot> Humans() => _humans ??= [.. Characters.Where(static c => c.IsPlayer)];

    /// <summary>
    /// The unconscious and sleeping NPCs, each with the owners of the complete buildings with doors round it (found in one pass over the buildings
    /// for every faction at once).
    /// </summary>
    List<(CharacterSnapshot Character, List<int> Owners)> Downed()
    {
        if (_downed is not null) return _downed;

        var downed = new List<(CharacterSnapshot, List<int>)>();
        foreach (var c in Characters)
        {
            if (!_world.IsDownedNpc(c.Id.Slot)) continue;

            var owners = new List<int>();
            _world.BuildingOwnersAt(c.Position, owners);
            if (owners.Count > 0) downed.Add((c, owners));
        }

        return _downed = downed;
    }

    #endregion

    #region Seat parts

    /// <summary>
    /// The seat parts made so far, by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly Dictionary<int, SeatPart> _seats = [];

    /// <summary>
    /// The part of <paramref name="seat"/>: made on first request, once for the publish. It holds the seat's views and only the characters it
    /// singles out (<see cref="SeatPart.Characters"/>), not every character per seat.
    /// </summary>
    public SeatPart SeatOf(PlayerSeat seat)
    {
        if (_seats.TryGetValue(seat.Id, out var part)) return part;

        var viewer = _world.Players.ViewOf(seat);
        var vf = _world.ViewerFactsOf(viewer, _world.TradeOf(seat));
        var machines = _world.ShownMachines(PublicMachines, viewer.ShownMachines);
        var views = _world.SeatViewsOf(in vf, machines, _facts.Combat);
        var singled = SingledOutBy(in vf).Select(c => _world.ForViewer(c, _facts, in vf)).ToList();
        var koAttacker = vf.KoSlot >= 0 ? _world.Characters.IdOf(vf.KoSlot) : CharacterId.None;

        part = new SeatPart(seat, views, singled, [.. viewer.ShownMachines], koAttacker) { Facts = vf };
        return _seats[seat.Id] = part;
    }

    /// <summary>
    /// The public characters the viewer of <paramref name="vf"/> singles out, in slot order: whoever its seat members can differ for.
    /// </summary>
    List<CharacterSnapshot> SingledOutBy(in World.ViewerFacts vf)
    {
        var viewer = vf.Viewer;
        var ids = new List<CharacterId>(viewer.Selection) { viewer.Inspected, vf.Pointed, viewer.OpenLoot };
        ids.AddRange(viewer.InventoryShown);
        if (vf.Trade is { HoldsCustomer: true } trade) ids.Add(trade.Customer);

        var slots = new SortedDictionary<int, CharacterSnapshot>();
        foreach (var id in ids)
        {
            if (id.IsNone || Character(id.Slot) is not { } c || c.Id != id) continue;

            slots[id.Slot] = c;
        }

        return [.. slots.Values];
    }

    #endregion

    #region Snapshots of a seat

    /// <summary>
    /// The snapshot <paramref name="seat"/> would see as the first player does (<see cref="World.Snapshot"/>), built from the parts with every
    /// character filled for it: the reference a replica's rebuild is compared with. O(characters) a call; not for a tick's use.
    /// </summary>
    public WorldSnapshot FullFor(PlayerSeat seat)
    {
        var faction = FactionOf(seat.Faction);
        var part = SeatOf(seat);
        var facts = part.Facts;
        var characters = new List<CharacterSnapshot>(Characters.Count);

        foreach (var c in Characters) characters.Add(_world.ForViewer(c, _facts, in facts));

        return Snapshot.WithViewer(faction.Views, part.Views) with { Characters = characters };
    }

    /// <summary>
    /// The snapshot <paramref name="seat"/> sees as a replica rebuilds it from the parts it is sent: the public characters, the characters the
    /// faction and the seat single out, the faction's and seat's views, and the derived members worked out from the faction's relation row and
    /// the seat's knock-out member (<see cref="SnapshotDerive"/>). Equal to <see cref="FullFor"/>. O(characters) a call.
    /// </summary>
    public WorldSnapshot ComposeFor(PlayerSeat seat)
    {
        var faction = FactionOf(seat.Faction);
        var part = SeatOf(seat);
        var bySeat = part.Characters.ToDictionary(static c => c.Id.Slot);
        var byFaction = faction.Characters.ToDictionary(static c => c.Id.Slot);
        var characters = new List<CharacterSnapshot>(Characters.Count);

        foreach (var c in Characters)
        {
            var rebuilt = bySeat.GetValueOrDefault(c.Id.Slot) ?? byFaction.GetValueOrDefault(c.Id.Slot) ?? c.CloneNeutral();
            SnapshotDerive.Apply(rebuilt, faction, part);
            characters.Add(rebuilt);
        }

        return Snapshot.WithViewer(faction.Views, part.Views) with { Characters = characters };
    }

    /// <summary>
    /// Every character as <paramref name="seat"/>'s own publish would fill it (the single fill of <see cref="World.Player"/>'s publish, for that
    /// seat's viewer), each a new object: the reference <see cref="FullFor"/> and <see cref="ComposeFor"/> are checked against, since it does not go
    /// through the public copies they are made from. O(characters) a call, and allocating; for checks only.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> ReferenceCharactersFor(PlayerSeat seat)
    {
        var facts = SeatOf(seat).Facts;
        var characters = new List<CharacterSnapshot>(Characters.Count);

        foreach (var c in Characters) characters.Add(_world.FillFrom(c.Id.Slot, _facts, in facts));

        return characters;
    }

    #endregion
}
