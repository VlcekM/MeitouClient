using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The original's <c>Character+0x2f8</c> (save key <c>in something</c>, docs/game/carry-loot.md): 0 normal, 1 in a bed, 2 imprisoned.
/// </summary>
public enum HeldState : byte
{
    /// <summary>
    /// Normal (0).
    /// </summary>
    None = 0,
    /// <summary>
    /// In a bed (1).
    /// </summary>
    Bed = 1,
    /// <summary>
    /// Imprisoned (2).
    /// </summary>
    Imprisoned = 2
}

/// <summary>
/// A placement of a save's zone building list: its BUILDING record and world position (<see cref="Saving.HeldSave.BuildingSpots"/>).
/// </summary>
public readonly record struct SavedSpot(string Record, Vector3 Position);

/// <summary>
/// What a <see cref="Fixture"/> is.
/// </summary>
public enum FixtureKind : byte
{
    /// <summary>
    /// One door of a placed building (an entry of its <c>doors</c> list).
    /// </summary>
    Door,
    /// <summary>
    /// A BUILDING with <c>has lock</c> (safes, chests, lockers).
    /// </summary>
    Container,
    /// <summary>
    /// BUILDING_FUNCTIONALITY function 8: cages, the prisoner pole and the peeler (<see cref="Fixture.Restrains"/>).
    /// </summary>
    Cage,
    /// <summary>
    /// A bed of an interior layout, or one the player built; no lock.
    /// </summary>
    Bed,
    /// <summary>
    /// A training dummy of a town building (BF_TRAINING furniture, or the building itself): the production system works it as a machine
    /// (<c>ProductionSystem.TownDummy</c>).
    /// </summary>
    Training,
}

/// <summary>
/// A bed as the host picks it (<see cref="WorldSnapshot.Beds"/>): its fixture id, BUILDING record, where it is and its owner faction (-1: none).
/// </summary>
public sealed record BedSpot(string Id, string Record, Vector3 Position, int Owner = -1, float Yaw = 0)
{
    /// <summary>
    /// Its town (<see cref="Fixture.Site"/>, -1: none) and its camp's wild site (<see cref="Fixture.Wild"/>), for the owner its name bar shows.
    /// </summary>
    public FixtureTown Town { get; init; } = FixtureTown.None;
}

/// <summary>
/// The town a piece of furniture belongs to, for the owner its name bar shows (Building slot 113 reads the building's town): a town site, the
/// wild site of the camp that stood it up, or none (-1 both).
/// </summary>
public readonly record struct FixtureTown(int Site, int Wild)
{
    /// <summary>
    /// No town.
    /// </summary>
    public static readonly FixtureTown None = new(-1, -1);

    /// <summary>
    /// A fixture's.
    /// </summary>
    public static FixtureTown Of(Fixture f) => new(f.Site, f.Wild);
}

/// <summary>
/// A town training dummy as the host picks it (<see cref="WorldSnapshot.Dummies"/>): its fixture id (the site its Training order names), BUILDING
/// record, where it stands and its owner.
/// </summary>
public sealed record TrainingSpot(string Id, string Record, Vector3 Position, int Owner, float Yaw);

/// <summary>
/// A cage's clips (ANIMATION names; null: none listed): standing in it, unconscious, dazed.
/// </summary>
public readonly record struct CageClips(string? Idle, string? Ko, string? Dazed, string? Lockpick = null);

/// <summary>
/// What a bed's BUILDING says (docs/game/locks.md "Beds"): its functionality's <c>function</c> (6 BF_BED, 25 BF_SKELETON_BED), the clip it is lain in
/// (the functionality's <c>animation</c>: <c>sleepinbed</c>, <c>sleeponfloor</c>), the sum of its construction materials (the bed search weighs a bed
/// that needs more than 1 three times) and its use nodes (null with none: it is then lain in at its position marker, facing its own way).
/// </summary>
public readonly record struct BedData(int Function, string? Clip, float Materials, UseNode[]? Nodes = null)
{
    /// <summary>
    /// How many may lie in it at once: the raw <c>max operators</c> (the BUILDING's unless below 0, then the functionality's; 1 in every base bed).
    /// Below 1 counts as 1 (<see cref="Fixture.Capacity"/>).
    /// </summary>
    public int Operators { get; init; } = 1;

    /// <summary>
    /// For a bed with no <see cref="Nodes"/>: the nodes <see cref="BedNodeDonors"/> lends it (a bed sharing its mattress part and clip that has
    /// some), placed by this bed's own <c>scale</c>; null for a bed with nodes or with no donor.
    /// </summary>
    public UseNode[]? LentNodes { get; init; }

    /// <summary>
    /// The nodes a sleeper lies at: the bed's own, else with <paramref name="borrow"/> the lent ones (null: none, the position marker then).
    /// </summary>
    public UseNode[]? NodesFor(bool borrow) => Nodes ?? (borrow ? LentNodes : null);

    /// <summary>
    /// A bedroll: lain in on the floor (<c>sleeponfloor</c>: Camp Bed, Fish Bed), not in a raised bed (<c>sleepinbed</c>: Bed, Old Bed).
    /// </summary>
    public bool OnFloor => Clip == Data.Gameplay.AnimationLibrary.AnimalLyingRecord;
}

/// <summary>
/// A <c>node type</c> 4 (NODE_USE) instance of a BUILDING, in the building's own space, and the way it faces (the node's yaw - 90°; a node looks
/// along its local -X). A bed's is where a sleeper is put (<c>sleepinbed</c> holds <c>Bip01</c> about 12 units to the character's side, on the
/// mattress); a cage's, where its occupant stands once out (docs/game/locks.md "Beds", "Cages and beds").
/// </summary>
public readonly record struct UseNode(Vector3 At, float Yaw);

/// <summary>
/// A container with an inventory as the host picks it: its fixture id, BUILDING record, position, owner faction (-1: none), whether its lock is
/// locked, its lock's level and its yaw.
/// </summary>
public sealed record ContainerSpot(string Id, string Record, Vector3 Position, int Owner = -1, bool Locked = false, int Level = 0, float Yaw = 0)
{
    /// <summary>
    /// Its town (<see cref="FixtureTown"/>).
    /// </summary>
    public FixtureTown Town { get; init; } = FixtureTown.None;

    /// <summary>
    /// The game hour its building's stock is filled again and what lies in it is cleared (the server's loot respawn,
    /// <see cref="Fixture.RefillDue"/>); 0: no refill is coming.
    /// </summary>
    public float RefillDue { get; init; }
}

/// <summary>
/// A cage for picking: its fixture id, CAGE-function BUILDING record, place, owner faction (-1 none), whether its lock holds, who is in it (None:
/// free), its lock's level, its yaw and whether pointing at it points at its occupant (<see cref="Fixture.OccupantSelection"/>).
/// </summary>
public sealed record CageSpot(string Id, string Record, Vector3 Position, int Owner, bool Locked, CharacterId Occupant, int Level = 0, float Yaw = 0,
        bool OccupantSelection = false)
{
    /// <summary>
    /// Its town (<see cref="FixtureTown"/>).
    /// </summary>
    public FixtureTown Town { get; init; } = FixtureTown.None;
    /// <summary>
    /// Whether a torture rack is actively stripping armour or stretching its occupant (<see cref="Fixture.RackBusy"/>), driving its
    /// ROTATION_OUTPUT parts.
    /// </summary>
    public bool RackBusy { get; init; }
}

/// <summary>
/// A door for the host's picking: its fixture id, its key in <see cref="WorldSnapshot.Doors"/>, its owner faction, where its closed leaf is (else its
/// building's origin) and how far it slides fully open (<see cref="DoorSpot.Slide"/>).
/// </summary>
public sealed record DoorPick(string Id, string Building, int Door, int Owner, Vector3 Position, Vector3 Slide = default)
{
    /// <summary>
    /// The BUILDING record whose door it is, where that building stands and its yaw: the frame of its collision (<c>NavDoorGeometry.Shape</c>).
    /// </summary>
    public string HostRecord { get; init; } = "";
    /// <summary>
    /// Where the host building stands (see <see cref="HostRecord"/>).
    /// </summary>
    public Vector3 Origin { get; init; }
    /// <summary>
    /// The host building's yaw (see <see cref="HostRecord"/>).
    /// </summary>
    public float Yaw { get; init; }
    /// <summary>
    /// The host building's whole placement turn, tilt included, where known (<see cref="Fixture.Rotation"/>; null: <see cref="Yaw"/> about +Y).
    /// </summary>
    public Quaternion? Rotation { get; init; }
}

/// <summary>
/// The door's motion state as saved in <c>state&lt;i&gt;</c> (docs/game/locks.md "Doors"; not the DoorState enum): 0 closed, 1 open, 2 opening, 3
/// closing.
/// </summary>
public enum DoorMotion : byte
{
    /// <summary>
    /// Closed (0).
    /// </summary>
    Closed = 0,
    /// <summary>
    /// Open (1).
    /// </summary>
    Open = 1,
    /// <summary>
    /// Opening (2).
    /// </summary>
    Opening = 2,
    /// <summary>
    /// Closing (3).
    /// </summary>
    Closing = 3
}

/// <summary>
/// What becomes of a door opened for somebody who only passes it, a visitor leaving a frozen base, an inn tenant or an ally the owner lets in, once
/// they are through (<see cref="CloseBehindDoors"/>). Engine choice, not in the original.
/// </summary>
public enum ShutBehind : byte
{
    /// <summary>
    /// Nothing: the door stays as it is left.
    /// </summary>
    None = 0,
    /// <summary>
    /// It shuts again.
    /// </summary>
    Shut = 1,
    /// <summary>
    /// It shuts and locks again: it was locked before.
    /// </summary>
    Lock = 2
}

/// <summary>
/// The lock object of docs/game/locks.md "Lock object": one structure for doors, lockable buildings, cages and shackles. The pick timer lives on the
/// lock, as in the original; <see cref="Rolls"/> counts the rolls made on it, the counter of its stateless random stream.
/// </summary>
public sealed class LockState
{
    /// <summary>
    /// The first pick roll comes after this many seconds; a failed one draws the next wait uniform in [<see cref="RetryMin"/>,
    /// <see cref="RetryMax"/>].
    /// </summary>
    public const float FirstRoll = 5, RetryMin = 5, RetryMax = 20;

    /// <summary>
    /// 0..100.
    /// </summary>
    public int Level { get; set; }
    /// <summary>
    /// Resistance to cutting and breaking.
    /// </summary>
    public float Hardness { get; set; }
    /// <summary>
    /// Whether the lock is locked.
    /// </summary>
    public bool Locked { get; set; }
    /// <summary>
    /// Whether the lock is broken.
    /// </summary>
    public bool Broken { get; set; }
    /// <summary>
    /// Seconds of picking since the last roll, and the time of the next roll.
    /// </summary>
    public float PickTime { get; set; }
    /// <summary>
    /// The pick time at which the next roll comes (see <see cref="PickTime"/>).
    /// </summary>
    public float NextRoll { get; set; } = FirstRoll;
    /// <summary>
    /// The pick rolls made on the lock, the counter of its random stream.
    /// </summary>
    public int Rolls { get; set; }
    /// <summary>
    /// The owner's broken flag (the lock's owner +8, its slot 97, <c>FUN_140297d60</c>): a player cage or safe being dismantled
    /// (<see cref="Production.Machine.Broken"/>). Derived from the machine, so not saved or hashed. A door's own broken flag is checked by its
    /// callers (<see cref="Fixture.DoorBroken"/>).
    /// </summary>
    public bool OwnerBroken { get; set; }

    /// <summary>
    /// The lock or its owner is broken (<c>FUN_140297d60</c>): the one test of a broken lock; a broken lock is open whatever its flag.
    /// </summary>
    public bool IsBroken => Broken || OwnerBroken;

    /// <summary>
    /// Locked flag set, neither it nor its owner broken and level at least 1: a broken or level-0 lock is open whatever its flag.
    /// </summary>
    public bool EffectivelyLocked => Locked && !IsBroken && Level >= 1;

    /// <summary>
    /// A lock with the same level, hardness, locked and broken flags, for a copied item (<see cref="Items.ItemInstance.Copy"/>); picking starts
    /// over on it.
    /// </summary>
    internal LockState Copy() => new() { Level = Level, Hardness = Hardness, Locked = Locked, Broken = Broken, OwnerBroken = OwnerBroken };

    /// <summary>
    /// Takes the level, hardness, locked and broken flags of <paramref name="left"/>, the lock this one stands in for; picking starts over.
    /// </summary>
    internal void Take(LockState left) => (Level, Hardness, Locked, Broken) = (left.Level, left.Hardness, left.Locked, left.Broken);

    /// <summary>
    /// Adds the lock's state to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Level);
        h.Add(Hardness);
        h.Add(Locked);
        h.Add(Broken);
        h.Add(PickTime);
        h.Add(NextRoll);
        h.Add(Rolls);
    }
}

/// <summary>
/// The floor a fixture's object stands on as the building numbering its floors gives it: an interior layout object's layout floor in its house
/// (<paramref name="Building"/> the house's key), a player's piece placed in or on a building its site's floor there (<paramref name="Building"/>
/// the site's parent).
/// </summary>
public readonly record struct FixtureFloor(string Building, int Floor);

/// <summary>
/// A door, lockable container, cage or bed of a placed building, in the world's <see cref="FixtureRegistry"/>. <see cref="Id"/>: the building's
/// instance id for its own lock (a placed cage or safe), <c>&lt;instance&gt;#&lt;i&gt;</c> for its door i, the
/// <see cref="Meitou.Data.World.TownFixture.Id"/> for an interior cage or container, and <c>&lt;instance&gt;@bed&lt;k&gt;</c> for its k-th bed
/// (engine names).
/// </summary>
public sealed class Fixture
{
    /// <summary>
    /// A bed's use nodes a failed walk marked bad (node index, game hour of the mark; <see cref="FixtureRegistry.MarkBadNode"/>), each skipped for
    /// <see cref="FixtureRegistry.BadNodeHours"/>. Runtime only: not saved or hashed.
    /// </summary>
    internal List<(int Node, double Stamp)>? BadNodes;
    /// <summary>
    /// The backing set of <see cref="Occupants"/>, in entry order. Copy-on-write: parallel thinks read a bed's occupants while another partition's
    /// think gets a sleeper out of it (#1568), so a change publishes a new array and a reader keeps the one it took.
    /// </summary>
    CharacterId[] _occupants = [];

    /// <summary>
    /// Invalidates the power system's list of occupied skeleton beds on the first arrival and last departure.
    /// </summary>
    internal Action? BedUseChanged { get; set; }

    /// <summary>
    /// Serialises the changes to <see cref="_occupants"/> (two sleepers of one shared bed may leave it from different partitions).
    /// </summary>
    readonly Lock _occupantsGate = new();
    /// <summary>
    /// The fixture's id (see the class remarks).
    /// </summary>
    public required string Id { get; init; }
    /// <summary>
    /// The instance id of the placed building it belongs to (the house of a door, the building of an interior item): what <see cref="IDoorGate"/> and
    /// the save name.
    /// </summary>
    public required string Building { get; init; }
    /// <summary>
    /// The floor its object stands on when the object stores one (<see cref="FixtureFloor"/>), the one the interior view hides it by; null when its
    /// floor is that of the surface under it (a camp's piece, a player's piece outside any building, a building's own lock or bed). A character in
    /// a bed or cage is on it (docs/formats/collision.md "Floor number"). Derived from the level data or the site, so not saved or hashed.
    /// </summary>
    public FixtureFloor? Floor { get; internal set; }
    /// <summary>
    /// What kind of fixture it is.
    /// </summary>
    public required FixtureKind Kind { get; init; }
    /// <summary>
    /// The BUILDING record (the door's own record for a door).
    /// </summary>
    public string RecordId { get; init; } = "";
    /// <summary>
    /// The town site it was registered with, and the owner faction (a position in the data's factions; -1 none).
    /// </summary>
    public int Site { get; init; } = -1;

    /// <summary>
    /// The registration order of this fixture's building, stable when earlier buildings leave the registry.
    /// </summary>
    internal long BuildingOrder { get; set; }

    /// <summary>
    /// The owner faction (a position in the data's factions; -1 none; see <see cref="Site"/>).
    /// </summary>
    public int Owner { get; set; } = -1;
    /// <summary>
    /// A nest building's (<see cref="NestBuildings"/>); the cage finders reach it as any other, through the nest as a town.
    /// </summary>
    public bool Nest { get; set; }
    /// <summary>
    /// The wild site whose camp stood it up (<see cref="NestBuildings"/>; -1: none): with <see cref="Site"/>, its town, which the original gives a
    /// camp piece as the nest that made it (the building factory's town argument, <c>FUN_140930120</c> -> <c>FUN_14057cc70</c>).
    /// </summary>
    public int Wild { get; set; } = -1;
    /// <summary>
    /// A camp's piece that stands on its residents' building (<see cref="NestPiece.OnHome"/>), so inside another building.
    /// </summary>
    internal bool OnHome { get; set; }
    /// <summary>
    /// Backing fields for <see cref="Position"/>, <see cref="Yaw"/> and <see cref="Rotation"/> so a moved player building updates its fixtures in
    /// place (<see cref="MoveTo"/>).
    /// </summary>
    Vector3 _position;
    float _yaw;
    Quaternion? _rotation;

    /// <summary>
    /// Where an occupant is held, and which way it faces (the item's origin: the cage's attach node is not read, an engine choice).
    /// </summary>
    public Vector3 Position { get => _position; init => _position = value; }
    /// <summary>
    /// The way an occupant faces (see <see cref="Position"/>).
    /// </summary>
    public float Yaw { get => _yaw; init => _yaw = value; }
    /// <summary>
    /// The building's position marker (<see cref="Meitou.Data.World.WorldObjectLayout.PositionMarker"/>) where it differs from
    /// <see cref="Position"/>: what <c>getPositionMarker</c> gives when the building has no use node.
    /// </summary>
    public Vector3? Marker { get => _marker; init => _marker = value; }
    /// <summary>
    /// <see cref="Marker"/>'s value: it moves with the building (<see cref="MoveTo"/>).
    /// </summary>
    Vector3? _marker;
    /// <summary>
    /// How the fixture's own points (its use nodes, its marker) are turned into the world: by its whole rotation where it is known (a bed in a
    /// tilted building has its nodes tilted with it, as the original's node instances are children of the building), else by its yaw about +Y.
    /// </summary>
    internal Matrix4x4 Turn => _rotation is { } whole ? Matrix4x4.CreateFromQuaternion(whole) : SimRotation.AroundY(_yaw);
    /// <summary>
    /// Null for beds, and for a container with no <c>has lock</c>.
    /// </summary>
    public LockState? Lock { get; init; }
    /// <summary>
    /// A container's own inventory (<c>has inventory</c>; docs/game/locks.md "Containers"): null for the rest. Starts empty, or with what a loaded
    /// save holds for it.
    /// </summary>
    public Items.Inventory? Contents { get; init; }
    /// <summary>
    /// A town container: the game hour (<see cref="World.GameHours"/>) its building's stock is filled again by the server's loot respawn
    /// (<see cref="Trading.HomeRefill"/>), published with its spot; 0: no refill is coming. Derived from the building's clock, so not saved or hashed.
    /// </summary>
    public float RefillDue { get; internal set; }
    /// <summary>
    /// The items a town container held as saved once the original's entry of it was read (<c>Saving/FurnitureInventorySave</c>; null: none
    /// read); a save that finds them unchanged leaves that entry's inventory as it was. Not hashed: it only mirrors the save.
    /// </summary>
    public IReadOnlyList<Meitou.Data.Save.SaveItem>? LoadedContents { get; set; }

    /// <summary>
    /// Doors: last tick this door was added to the candidate list in <see cref="LockSystem"/>'s walker or leaf pass (derived, not hashed).
    /// </summary>
    internal long WalkCandidateStamp;

    /// <summary>
    /// Doors: last tick this door was added to the candidate list in <see cref="LockSystem"/>'s leaf pass (derived, not hashed).
    /// </summary>
    internal long LeafCandidateStamp;

    /// <summary>
    /// Doors: the index in the building's <c>doors</c> list (the save's suffix), the motion state, the open amount 0..1, the door's own broken flag,
    /// <c>gatecode</c> and <c>wants lock</c>.
    /// </summary>
    public int DoorIndex { get; init; } = -1;
    /// <summary>
    /// Doors: the motion state (see <see cref="DoorIndex"/>).
    /// </summary>
    public DoorMotion Motion { get; set; }
    /// <summary>
    /// Doors: the open amount, 0..1.
    /// </summary>
    public float OpenAmount { get; set; }
    /// <summary>
    /// Doors: the door's own broken flag.
    /// </summary>
    public bool DoorBroken { get; set; }
    /// <summary>
    /// A door that no longer needs opening for entry. A broken door counts even when its leaf is shut.
    /// </summary>
    internal bool OpenForEntry => DoorBroken || Motion is DoorMotion.Open or DoorMotion.Opening;
    /// <summary>
    /// Doors: the door's gate code (DoorStuff <c>+0x378</c>, saved as <c>gatecode</c>; docs/game/pathfinding.md "Gate codes"): 0 for a new door, -1
    /// once restored from a building state (the loader sets it and does not read the key, <c>FUN_1402a06a0</c>), a gate's first code once a gate-code
    /// pass applied. Derived like a path: not hashed.
    /// </summary>
    public int GateCode { get; set; }
    /// <summary>
    /// Doors: <c>wants lock</c>.
    /// </summary>
    public bool WantsLock { get; set; }
    /// <summary>
    /// Doors: whether the door shuts, and locks, behind whoever it was opened for, until it is shut. Kept apart from <see cref="WantsLock"/>, the
    /// owner's own setting. Saved as <c>meitou shut behind&lt;i&gt;</c>.
    /// </summary>
    public ShutBehind ShutBehind { get; set; }
    /// <summary>
    /// Doors: the door's own construction progress (Building +0x164, as a fraction of <see cref="DoorTarget"/>, 1 when whole; docs/game/locks.md
    /// "Bash door"): blows take it down, at 0 or below the door breaks (the breaking blow's excess stays). Saved as <c>construction progress&lt;i&gt;</c>
    /// in material units; hashed only while under 1.
    /// </summary>
    public float DoorProgress { get; set; } = 1;
    /// <summary>
    /// Doors: the door record's target in material units (<see cref="Meitou.Data.Gameplay.Construction.BuildingBuildData.Target"/>), the whole
    /// <see cref="DoorProgress"/>; 1 when the record has none.
    /// </summary>
    public float DoorTarget { get; init; } = 1;
    /// <summary>
    /// Doors: how the leaf moves (its record's <c>door move speed</c> etc.), and the parent BUILDING record (the door's position is looked up by it
    /// and <see cref="DoorIndex"/>; a player building's bed has it too, so an upgrade is noticed).
    /// </summary>
    public DoorLeaf Leaf { get; init; }
    /// <summary>
    /// Doors and player beds: the parent BUILDING record (see <see cref="Leaf"/>).
    /// </summary>
    public string HostRecordId { get; init; } = "";
    /// <summary>
    /// Doors: its building is a gate (<see cref="Meitou.Data.World.TownBuildings.IsGate"/>), a boundary of the gate codes; derived from the data, not
    /// hashed or saved.
    /// </summary>
    public bool IsGate { get; init; }
    /// <summary>
    /// Doors: its building is in its town's gate set and a GatewayBuilding (<see cref="LockSystem.InGateSet"/>), the gates Town slot 96 reads;
    /// derived from the data, not hashed or saved.
    /// </summary>
    public bool InGateSet { get; init; }
    /// <summary>
    /// Doors: its building lets animals in (<c>FUN_140547500</c>: its interior's byte <c>+0xe0</c>, the BUILDING's <c>allow animals</c>, copied by
    /// the interior's setup <c>FUN_140551660</c>; no interior, no <c>interior</c> references: false); derived from the data, not hashed or saved.
    /// </summary>
    public bool AdmitsAnimals { get; init; }
    /// <summary>
    /// Doors: its building is <c>cavernous</c> (Building <c>+0xc2</c>), which any animal whose race may enter buildings may enter
    /// (<c>FUN_1405c81d0</c>); derived from the data, not hashed or saved.
    /// </summary>
    public bool Cavernous { get; init; }
    /// <summary>
    /// Doors and beds: the building's (an interior bed: its own placed) whole placement turn, tilt included, where it is known (null: a turn of
    /// <see cref="Yaw"/> about +Y); it places the leaf (<see cref="FixtureRegistry.DoorSpotOf"/>) and leans the sleeper
    /// (<see cref="FixtureRegistry.LeanOf"/>). Derived from the data, not hashed or saved.
    /// </summary>
    public Quaternion? Rotation { get => _rotation; init => _rotation = value; }

    /// <summary>
    /// Updates the fixture's world transform when its owning building or furniture piece is moved (<see cref="Construction.MoveBuilding"/>).
    /// </summary>
    internal void MoveTo(Vector3 position, float yaw, Quaternion? rotation)
    {
        // The marker is a point of the building: it moves and turns with it (left where it was, a moved bed's sleeper lay at the old place).
        var local = _marker is { } marker && Matrix4x4.Invert(Turn, out var back) ? Vector3.Transform(marker - _position, back) : (Vector3?)null;

        _position = position;
        _yaw = yaw;
        _rotation = rotation;
        if (local is { } point) _marker = position + Vector3.Transform(point, Turn);

        Spot = null;
        SpotAsked = false;
        BadNodes = null;
    }
    /// <summary>
    /// Doors: where the leaf is in the world, once the door gate has told it (<see cref="FixtureRegistry.DoorSpotOf"/>); derived from the data, not
    /// hashed or saved.
    /// </summary>
    internal DoorSpot? Spot { get; set; }
    /// <summary>
    /// <see cref="SpotAsked"/>'s value: volatile, as the workers read it while one of them fills the spot (<see cref="FixtureRegistry.DoorSpotOf"/>).
    /// </summary>
    volatile bool _spotAsked;
    /// <summary>
    /// Doors: whether the door gate was asked for <see cref="Spot"/> already. Raised after the spot is written, so whoever reads it raised reads
    /// the whole spot.
    /// </summary>
    internal bool SpotAsked
    {
        get => _spotAsked;
        set => _spotAsked = value;
    }

    /// <summary>
    /// Cages: the functionality's <c>restrains movement</c> (pole, peeler). Cages and beds: <c>use range</c>, and who is in it.
    /// </summary>
    public bool Restrains { get; init; }
    /// <summary>
    /// Cages: the functionality's <c>occupant selection</c>: pointing at the cage points at its occupant (docs/game/ui-input.md "Context menu
    /// verbs"); derived from the data.
    /// </summary>
    public bool OccupantSelection { get; init; }
    /// <summary>
    /// Cages: the functionality's <c>animation</c>, <c>animation KO</c> and <c>animation dazed</c> clips, entry 0 of each
    /// (<c>UseableStuff::UseableStuff</c>, <b>Verified</b>); derived from the data.
    /// </summary>
    public CageClips Clips { get; init; }
    /// <summary>
    /// Cages: the BUILDING's use nodes (null: none), the nearest of which an occupant leaves it by (<see cref="FixtureRegistry.ExitSpot"/>);
    /// derived from the data.
    /// </summary>
    public UseNode[]? UseNodes { get; init; }
    /// <summary>
    /// Cages and beds: the <c>use range</c> (see <see cref="Restrains"/>).
    /// </summary>
    public float UseRange { get; init; }
    /// <summary>
    /// Its BUILDING_FUNCTIONALITY <c>function</c> (BuildingFunction; -1 without one): a container of 9 BF_SHOP asks for Alt before it is stolen
    /// from (<see cref="Items.ContainerAccess"/>). Derived from the data, not hashed or saved.
    /// </summary>
    public int Function { get; init; } = -1;

    /// <summary>
    /// Cages and beds: who is in it, the first of <see cref="Occupants"/> (none: free). Setting it replaces the whole set.
    /// </summary>
    public CharacterId Occupant
    {
        get
        {
            var occupants = Volatile.Read(ref _occupants);
            return occupants.Length > 0 ? occupants[0] : CharacterId.None;
        }
        set
        {
            lock (_occupantsGate) SetOccupants(value.IsNone ? [] : [value]);
        }
    }

    /// <summary>
    /// Cages and beds: everyone in it, in the order they entered (the original's occupant set, UseableStuff slot 159 <c>FUN_1400f8030</c>); a bed
    /// holds up to <see cref="Capacity"/>. An entry may be stale (gone, or no longer held here): <see cref="FixtureRegistry.Holds"/> tells.
    /// </summary>
    public IReadOnlyList<CharacterId> Occupants => Volatile.Read(ref _occupants);

    /// <summary>
    /// Publishes an edit under the occupants lock. Only a change between empty and in use affects the set of powered beds to count.
    /// </summary>
    void SetOccupants(CharacterId[] next)
    {
        bool wasEmpty = _occupants.Length == 0;
        Volatile.Write(ref _occupants, next);
        if (wasEmpty != (next.Length == 0)) BedUseChanged?.Invoke();
    }

    /// <summary>
    /// How many it holds at once: a bed's <c>max operators</c> (<see cref="BedData.Operators"/>, at least 1), 1 for anything else.
    /// </summary>
    public int Capacity => Kind == FixtureKind.Bed ? Math.Max(1, Bed.Operators) : 1;

    /// <summary>
    /// Adds <paramref name="id"/> after the others (none, or one in already: nothing).
    /// </summary>
    internal void AddOccupant(CharacterId id)
    {
        if (id.IsNone) return;

        lock (_occupantsGate)
        {
            if (Array.IndexOf(_occupants, id) >= 0) return;

            SetOccupants([.. _occupants, id]);
        }
    }

    /// <summary>
    /// Takes <paramref name="id"/> out; the others keep their order.
    /// </summary>
    internal void RemoveOccupant(CharacterId id)
    {
        lock (_occupantsGate)
        {
            if (Array.IndexOf(_occupants, id) < 0) return;

            SetOccupants(Array.FindAll(_occupants, o => o != id));
        }
    }

    /// <summary>
    /// Drops the entries <paramref name="stale"/> names (gone, or no longer held here).
    /// </summary>
    internal void PruneOccupants(Predicate<CharacterId> stale)
    {
        lock (_occupantsGate) SetOccupants(Array.FindAll(_occupants, o => !stale(o)));
    }
    /// <summary>
    /// Cages: a torture rack (<see cref="Meitou.Data.World.TownBuildings.IsRack"/>); derived from the data.
    /// </summary>
    public bool Rack { get; init; }
    /// <summary>
    /// Racks: the site id of its machine when a town's building or layout object is one
    /// (<see cref="Production.ProductionSystem.TownWorkPrefix"/>). Made on first use. Not saved, not hashed.
    /// </summary>
    internal string TownWorkSite => _townWorkSite ??= Production.ProductionSystem.TownWorkPrefix + Id;
    /// <summary>
    /// The value of <see cref="TownWorkSite"/> once made.
    /// </summary>
    string? _townWorkSite;
    /// <summary>
    /// Racks: the armour timer (<c>+0x490</c>, game seconds) and whether the last frame stretched its user (<c>+0x3a9</c> clear). Not saved; hashed
    /// only on a rack.
    /// </summary>
    public float RackTimer { get; set; }
    /// <summary>
    /// Racks: whether the last frame stretched its user (see <see cref="RackTimer"/>).
    /// </summary>
    public bool RackBusy { get; set; }
    /// <summary>
    /// Beds: its record's <see cref="BedData"/>; derived from the data, not hashed or saved.
    /// </summary>
    public BedData Bed { get; init; }
    /// <summary>
    /// Beds: inside a building (an interior's bed; the bed search weighs it twice), not one standing on its own.
    /// </summary>
    public bool Indoors { get; init; }

    /// <summary>
    /// Its state came from a loaded save, or is a gate's level-data state (the squad's <c>initial door state</c> then does not apply).
    /// </summary>
    public bool Restored { get; set; }

    /// <summary>
    /// Adds the fixture's state to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Rng.StableHash(Id));
        h.Add((int)Kind);
        h.Add(Owner);
        if (Lock is { } l) l.Hash(ref h);
        else h.Add(-1);
        if (Kind == FixtureKind.Door)
        {
            h.Add((int)Motion);
            h.Add(OpenAmount);
            h.Add(DoorBroken);
            h.Add(WantsLock);
            if (ShutBehind != ShutBehind.None) h.Add((int)ShutBehind);
            if (DoorProgress != 1) h.Add(DoorProgress);
        }

        h.Add(Occupant);
        var occupants = Volatile.Read(ref _occupants);
        for (int i = 1; i < occupants.Length; i++) h.Add(occupants[i]);

        if (Rack)
        {
            h.Add(RackTimer);
            h.Add(RackBusy);
            if (!WantsLock) h.Add(false);
        }

        Contents?.Hash(ref h);
    }
}

/// <summary>
/// A door as the snapshot shows it (<see cref="WorldSnapshot.Doors"/>): its open amount 0..1, motion, whether it is effectively locked and whether it
/// wants to lock; for the sounds, whether it is broken, where it is (the leaf's centre once known, else its building's origin), its own BUILDING
/// record (<c>door type</c>), its lock's level (the Pick Lock chance) and whether it is damaged (below its whole progress and not broken: the
/// owner's menu offers Repair, <see cref="Fixture.DoorProgress"/>).
/// </summary>
public readonly record struct DoorView(float Open, DoorMotion Motion, bool Locked, bool WantsLock, bool Broken = false, Vector3 Position = default,
        string Record = "", int Level = 0, bool Damaged = false)
{
    /// <summary>
    /// For a locked door of a played faction, whom the owner lets into its building (<see cref="Player.PlayerRoster.EntryTierOf"/>): the menu of
    /// one it names has Open beside Pick Lock. Null for any other door.
    /// </summary>
    public Data.Gameplay.AccessTier? Entry { get; init; }

    /// <summary>
    /// The signature before <c>Damaged</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public DoorView(float open, DoorMotion motion, bool locked, bool wantsLock, bool broken, Vector3 position, string record, int level)
        : this(open, motion, locked, wantsLock, broken, position, record, level, false)
    {
    }

    /// <summary>
    /// The signature before <c>Damaged</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(out float open, out DoorMotion motion, out bool locked, out bool wantsLock, out bool broken, out Vector3 position,
        out string record, out int level)
    {
        open = Open;
        motion = Motion;
        locked = Locked;
        wantsLock = WantsLock;
        broken = Broken;
        position = Position;
        record = Record;
        level = Level;
    }
}

/// <summary>
/// The doors of the building the HUD shows (<see cref="InspectBuildingCommand"/>), in the building's door order: what the panel's door lines say;
/// whether a fixture of it is the player's (<paramref name="Owned"/>: a town building the player owns gets the panel's buttons) and its Open to
/// public flag as the player set it (null: never set).
/// </summary>
public sealed record BuildingDetail(string Instance, IReadOnlyList<DoorDetail> Doors, bool Owned = false, bool? Public = null)
{
    /// <summary>
    /// The building's sale price for the player (null: not for sale).
    /// </summary>
    public long? SalePrice { get; init; }
    /// <summary>
    /// The <c>public day</c> the house setup of its residents' template wrote over the building's flag (<see cref="FixtureRegistry.PublicDayOf"/>;
    /// null: no setup ran, the level state's flag stands).
    /// </summary>
    public bool? ResidentsPublic { get; init; }
    /// <summary>
    /// The selected bed's own panel data (null: no bed selected).
    /// </summary>
    public BedDetail? Bed { get; init; }

    /// <summary>
    /// Whether the selected container's inventory holds no items (the panel's <c>[EMPTY]</c>).
    /// </summary>
    public bool Empty { get; init; }

    /// <summary>
    /// The selected container's or cage's own lock (the panel's <c>Lock state:</c> and <c>Lock complexity:</c>); null for one without a lock.
    /// </summary>
    public LockDetail? Lock { get; init; }

    /// <summary>
    /// The custom name the owner gave this town building (<see cref="Construction.RenameSite"/>; null: none, default name shown).
    /// </summary>
    public string? CustomName { get; init; }

    /// <summary>
    /// Four-tier entry privacy set on an owned town building (<see cref="Data.Gameplay.AccessTier"/>); null when unset.
    /// </summary>
    public Data.Gameplay.AccessTier? EntryAccess { get; init; }
}

/// <summary>
/// A selected fixture's lock for the panel: whether it is effectively locked and its level (0..100).
/// </summary>
public readonly record struct LockDetail(bool Locked, int Level)
{
    /// <summary>
    /// Whether the owner can toggle this lock on its building panel (a torture rack such as a Peeler Machine).
    /// </summary>
    public bool CanToggle { get; init; }

    /// <summary>
    /// Whether a toggleable lock (<see cref="CanToggle"/>) locks when someone enters it.
    /// </summary>
    public bool WantsLock { get; init; }
}

/// <summary>
/// The selected bed's own panel data; cost uses the same faction rules as sleeping (-1 private, 0 free).
/// </summary>
public sealed record BedDetail(string Name, string? Town, int Cost, float HealingBonus)
{
    /// <summary>
    /// How many characters lie in it: a repair bed's <c>Workers:</c> and so its <c>Efficiency:</c>.
    /// </summary>
    public int Users { get; init; }
}

/// <summary>
/// One door for the panel: open (open or opening: where it is heading), effectively locked, whether it wants its lock, its lock's level (0..100),
/// whether the door is broken, its BUILDING record and its construction progress as a fraction of the record's target, below 0 after the breaking
/// blow (its Door Condition row).
/// </summary>
public readonly record struct DoorDetail(bool Open, bool Locked, int Level, bool Broken, string Record = "", bool WantsLock = false,
    float Progress = 1)
{
    /// <summary>
    /// The signature before <c>Progress</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public DoorDetail(bool open, bool locked, int level, bool broken, string record, bool wantsLock)
        : this(open, locked, level, broken, record, wantsLock, 1)
    {
    }

    /// <summary>
    /// The signature before <c>Progress</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(out bool open, out bool locked, out int level, out bool broken, out string record, out bool wantsLock)
    {
        open = Open;
        locked = Locked;
        level = Level;
        broken = Broken;
        record = Record;
        wantsLock = WantsLock;
    }
}

/// <summary>
/// Where the simulation tells navigation that a building's doors are shut for paths (the game host forwards it to the navmesh's door table). Serial
/// phases only.
/// </summary>
public interface IDoorGate
{
    /// <summary>
    /// <paramref name="blocked"/>: every door of the building instance is effectively locked (and none broken), so paths may not cross them.
    /// </summary>
    void SetDoorsBlocked(string buildingInstance, bool blocked);
    /// <summary>
    /// Opens every door again (the world was replaced).
    /// </summary>
    void ResetDoors();
    /// <summary>
    /// Where door <paramref name="doorIndex"/> of a BUILDING record is, in the building's frame (scaled, not rotated or moved; from the door's
    /// collision, as the navmesh paints it); null when not known. Pure data: the same answer every time.
    /// </summary>
    DoorSpot? DoorSpotOf(string buildingRecordId, int doorIndex) => null;
}

/// <summary>
/// A door leaf's closed box: its centre, the horizontal unit normal of its thinnest side (the way through), half its width along the wall and half
/// its height (0: not known). <see cref="Slide"/> is how far the leaf moves when fully open (<c>DoorLeaf.LocalOffset</c> at 1), in the same frame.
/// </summary>
public readonly record struct DoorSpot(Vector3 Centre, Vector3 Normal, float HalfWidth, float HalfHeight = 0)
{
    /// <summary>
    /// How far the leaf moves when fully open, in the same frame (see the record's remarks).
    /// </summary>
    public Vector3 Slide { get; init; }

    /// <summary>
    /// The horizontal unit way from the door's inner marker (<c>+0x3c8</c>) to its outer one (<c>+0x3bc</c>), in the same frame: the side the
    /// original's door code calls out (docs/game/pathfinding.md "Gate codes"); zero when not known. <see cref="Normal"/> is this way or its reverse.
    /// </summary>
    public Vector3 Outward { get; init; }

    /// <summary>
    /// The height of the leaf's foot, where a walker through it stands (its centre when the height is not known).
    /// </summary>
    public float Foot => Centre.Y - HalfHeight;
}