using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// A material entry of a site: the ITEM record, the amount needed and the amount handed over so far (whole units).
/// </summary>
public sealed class MaterialSlot(string item, float required)
{
    /// <summary>
    /// The ITEM record of the material.
    /// </summary>
    public string Item { get; } = item;
    /// <summary>
    /// The amount needed, in whole units.
    /// </summary>
    public float Required { get; set; } = required;
    /// <summary>
    /// The amount handed over so far, in whole units.
    /// </summary>
    public float Delivered { get; set; }
}

/// <summary>
/// A player-built building, owned town-house repair or construction site (docs/simulation.md "Buildings"; the state is the original's Building+0x160
/// block, docs/game/buildings-production.md "Construction state"). Serial phases only. <see cref="Progress"/> and <see cref="Target"/> are in
/// material units.
/// </summary>
public sealed class BuildSite
{
    /// <summary>
    /// Fast membership check for the owning registry. A second registry sharing this instance looks up the id instead.
    /// </summary>
    internal BuildingRegistry? Registry { get; set; }

    /// <summary>
    /// The site's instance id (<c>&lt;n&gt;-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c> for a player-built one).
    /// </summary>
    public required string Id { get; init; }
    /// <summary>
    /// Existing town placement, replaced in place during repairs; never a new save instance.
    /// </summary>
    public BuildingPlacement? LevelPlacement { get; init; }
    /// <summary>
    /// The level-data town of <see cref="LevelPlacement"/> (null: none), shown as the town it belongs to.
    /// </summary>
    public Meitou.Data.Gameplay.TownData? LevelTown { get; init; }
    /// <summary>
    /// The BUILDING record; an upgrade or downgrade swaps it in place (<see cref="ConstructionSystem"/> "Upgrades").
    /// </summary>
    public required string Record { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// The BUILDING's name (messages only; not hashed).
    /// </summary>
    public string Name { get; set => SetField(ref field, value); } = "";
    /// <summary>
    /// Where it stands (it moves only with the carrier it is carried by, <see cref="Carried"/>).
    /// </summary>
    public Vector3 Position
    {
        get => _position;
        init => _position = value;
    }
    /// <summary>
    /// Its rotation.
    /// </summary>
    public Quaternion Rotation
    {
        get => _rotation;
        init => _rotation = value;
    }
    /// <summary>
    /// <see cref="Position"/>'s value.
    /// </summary>
    Vector3 _position;
    /// <summary>
    /// <see cref="Rotation"/>'s value.
    /// </summary>
    Quaternion _rotation = Quaternion.Identity;
    /// <summary>
    /// Meitou: the carrier that carries it and where it stands there (docs/modding.md "Carriers"); null: none. Set by the carrier's mod.
    /// </summary>
    public Carriers.CarriedSite? Carried { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// Meitou: carried in a carrier's closed space (<see cref="Carried"/>): out of the static world (the renderer, the navmesh, the fixtures),
    /// drawn with its carrier; only a storage's inventory and a turret are used meanwhile. Set by the carrier's mod.
    /// </summary>
    public bool Stowed { get; set => SetField(ref field, value, layout: null); }
    /// <summary>
    /// Meitou: parked off-map by a streaming or floating-origin mod (<see cref="BuildingRegistry.SetHibernated"/>). Retains its exact
    /// <see cref="Id"/>, <see cref="Town"/>, <see cref="Parent"/> and machine storage across saves while staying out of rendering, navigation,
    /// fixtures and gameplay loops.
    /// </summary>
    public bool Hibernated { get; internal set => SetField(ref field, value, layout: null); }

    /// <summary>
    /// Moves it with the carrier that carries it (<see cref="BuildingRegistry.Move"/>).
    /// </summary>
    internal void MoveTo(Vector3 position, Quaternion rotation)
    {
        (_position, _rotation) = (position, rotation);
        FieldChanged?.Invoke(this, null);
    }

    /// <summary>
    /// Relocates a player-placed building or furniture piece in build mode (<see cref="MoveBuilding"/>).
    /// </summary>
    internal void Relocate(Vector3 position, Quaternion rotation, int floor, string? parent, bool outside)
    {
        MoveTo(position, rotation);
        _floor = floor;
        Parent = parent;
        Outside = outside;
    }

    /// <summary>
    /// <see cref="Floor"/>'s value.
    /// </summary>
    int _floor;

    /// <summary>
    /// Its floor.
    /// </summary>
    public int Floor
    {
        get => _floor;
        init => _floor = value;
    }
    /// <summary>
    /// The instance id of the building this one stands in (null outdoors).
    /// </summary>
    public string? Parent { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// Whether this parented building sits outside its parent (such as an exterior wall light snapped to a building's light node): stays visible
    /// while the parent's interior is closed and writes <c>flags</c> bit 0 (<c>is outside</c>).
    /// </summary>
    public bool Outside { get; set => SetField(ref field, value, layout: null); }
    /// <summary>
    /// The id of the building a loaded turret is mounted on (the save's <c>mounted</c> handle, TurretBuilding <c>+0x478</c>; a placed building's
    /// id or a town building's key), null with none. One placed in Meitou names what it stands on as <see cref="Parent"/>.
    /// </summary>
    public string? MountedOn { get; init; }

    /// <summary>
    /// The building this one is in or on (Building slot 59 <c>FUN_140547530</c>: the building it stands in, else for a turret the one it is
    /// mounted on); null with neither.
    /// </summary>
    public string? Container => Parent ?? MountedOn;
    /// <summary>
    /// The id of the wall this short piece, connector or wedge is attached to (the original's WallBuilding+0x368): work, deliveries and orders go to
    /// that wall and its progress sets this one's (<see cref="ConstructionSystem.AttachWalls"/>). Rebuilt when placed, loaded or moved; not saved,
    /// not hashed.
    /// </summary>
    public string? WallParent
    {
        get => _wallParent;
        set
        {
            SetField(ref _wallParent, value);
            Interlocked.Increment(ref s_wallLinks);
        }
    }

    /// <summary>
    /// <see cref="WallParent"/>'s value.
    /// </summary>
    string? _wallParent;

    /// <summary>
    /// <see cref="WallLinks"/>'s value.
    /// </summary>
    static long s_wallLinks;

    /// <summary>
    /// Bumped whenever any site's <see cref="WallParent"/> is set: what the registry's index of the pieces compares.
    /// </summary>
    internal static long WallLinks => Interlocked.Read(ref s_wallLinks);

    /// <summary>
    /// The <see cref="PlayerTown.Number"/> of the player town it belongs to (the save's <c>town</c> handle); 0 for none.
    /// </summary>
    public int Town { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// The save's <c>town</c> handle when it named a live town that is not a player outpost (a level town, or <c>NO_TOWN</c>, the canonical town of
    /// a building outside every town; <b>Verified</b>, the original's save of a player generator outside every radius,
    /// shared by the faction-less buildings of the whole world): the original keeps such a building in that town, so it belongs to no player outpost
    /// and is never given the nearest one (<see cref="TownLookup.KeyOf"/>). Null: none. New townless placements use
    /// <see cref="Data.Save.Hand.NoTown"/>; founding an outpost may explicitly adopt them and clear this handle. Otherwise written back as read.
    /// </summary>
    public Data.Save.Hand? ForeignTown { get; set; }
    /// <summary>
    /// <see cref="ForeignTown"/> is <c>NO_TOWN</c> (the handle faction-less buildings carry): no power frame, so a machine there is never registered
    /// (<b>Verified</b>, <c>FUN_14092d850</c>: NO_TOWN is no frame).
    /// </summary>
    public bool InNoTown { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// Whether this site was placed as an admin town expansion building (owned by a static town's faction or bought from it, never part of a player
    /// outpost).
    /// </summary>
    public bool TownBuilt { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// The index in <see cref="Population.PopulationData.Sites"/> of the static town this <see cref="TownBuilt"/> site expands (-1: none).
    /// </summary>
    public int TownSiteIndex { get; set => SetLayout(ref field, value); } = -1;
    /// <summary>
    /// The owning faction, a position in the world's faction list.
    /// </summary>
    public int Owner
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            AccessChanged?.Invoke();
            FieldChanged?.Invoke(this, true);
        }
    }

    /// <summary>
    /// Invalidates access lists when a site changes hands or its use tier changes, including direct writes by mods.
    /// </summary>
    internal event Action? AccessChanged;

    /// <summary>
    /// Direct edits, including writes by mods. True marks changes to seat targets or grid membership, false other published fields.
    /// Null records changes for structural readers only, leaving publication to the existing explicit change notification.
    /// </summary>
    internal event Action<BuildSite, bool?>? FieldChanged;

    /// <summary>
    /// Invalidates derived layouts only when the field changes.
    /// </summary>
    void SetLayout<T>(ref T current, T value) => SetField(ref current, value, layout: true);

    /// <summary>
    /// Schedules this site for publication without invalidating unrelated layouts on a name or privacy edit.
    /// </summary>
    void SetField<T>(ref T current, T value, bool? layout = false)
    {
        bool changed = !EqualityComparer<T>.Default.Equals(current, value);
        current = value;

        if (changed) FieldChanged?.Invoke(this, layout);
    }

    /// <summary>
    /// The doors last found of the building with the fixtures' <see cref="Locks.FixtureRegistry.IdsRevision"/> they were found at
    /// (<see cref="Locks.FixtureRegistry.DoorsOf"/>'s memory: every engineer looks at every building of its faction).
    /// </summary>
    internal KnownDoors? Doors { get; set; }

    /// <summary>
    /// The doors of a building at one <see cref="Locks.FixtureRegistry.IdsRevision"/>.
    /// </summary>
    internal sealed record KnownDoors(long Revision, Locks.Fixture[] Fixtures);

    /// <summary>
    /// The level building last found for its bare instance id (<see cref="TownLookup.HostKeyOf"/>'s memory: every worker at a machine in a house
    /// asks each tick).
    /// </summary>
    internal KnownHost? Host { get; set; }

    /// <summary>
    /// The building <paramref name="Key"/> found for <paramref name="Container"/> with the piece at <paramref name="At"/>, at one
    /// <see cref="Population.PopulationData.BuildingsRevision"/> and <see cref="Locks.FixtureRegistry.IdsRevision"/>.
    /// </summary>
    internal sealed record KnownHost(string Container, Vector3 At, int Buildings, long Ids, string Key);

    /// <summary>
    /// The material entries.
    /// </summary>
    public required MaterialSlot[] Materials { get; set; }
    /// <summary>
    /// The build progress, in material units (see <see cref="Target"/>).
    /// </summary>
    public float Progress { get; set; }
    /// <summary>
    /// The progress at which it is complete, in material units.
    /// </summary>
    public float Target { get; set; }
    /// <summary>
    /// Progress per game second of one unit of build work: <c>build speed mult</c> / (1200/11).
    /// </summary>
    public float Rate { get; set; }
    /// <summary>
    /// Whether it is complete.
    /// </summary>
    public bool Complete { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// Whether building it is paused.
    /// </summary>
    public bool Paused { get; set; }
    /// <summary>
    /// The name the player gave a building of its own (<see cref="RenameSite"/>; save key <c>meitou custom name</c>), shown in place of its
    /// record's name wherever the interface names it; null for none. Engine setting, not in the original.
    /// </summary>
    public string? CustomName { get; set => SetField(ref field, value); }
    /// <summary>
    /// On a shop counter: the sign its building shows (<see cref="Trading.SetShopSign"/>, a BUILDING with <c>is sign</c>; save key
    /// <c>meitou shop sign</c>); null for none. Engine setting, not in the original.
    /// </summary>
    public string? ShopSign { get; set; }

    /// <summary>
    /// On a shop counter: serialized last-activity Unix timestamps for buy orders (save key <c>meitou shop order times</c>); null when none.
    /// </summary>
    internal string? ShopOrderTimes { get; set; }

    /// <summary>
    /// Server real-time deadline for dissolved clan ruins, in Unix seconds. Zero when none.
    /// </summary>
    public long ExpiryUnixSeconds { get; internal set; }

    /// <summary>
    /// Server in-game deadline for standalone camp items, one-off furniture and unstarted build plans, in <see cref="World.GameHours"/>. Zero when
    /// none.
    /// </summary>
    public double ExpiryGameHours { get; internal set; }
    /// <summary>
    /// Open to the public (the original's Building+0xc8, saved as <c>is public day</c>; the stats panel's toggle). Kept in sync with
    /// <see cref="EntryAccess"/>.
    /// </summary>
    public bool Public
    {
        get => EntryAccess == Data.Gameplay.AccessTier.Public;
        set => EntryAccess = value ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private;
    }

    /// <summary>
    /// Four-tier entry privacy of this building (<see cref="Data.Gameplay.AccessTier"/>; save key <c>meitou entry access</c>).
    /// </summary>
    public Data.Gameplay.AccessTier EntryAccess { get; set => SetField(ref field, value); } = Data.Gameplay.AccessTier.Public;

    /// <summary>
    /// Marked for public use by its owner (<see cref="SetSitePublicUse"/>; save key <c>meitou public use</c>): kept in sync with
    /// <see cref="UseAccess"/>.
    /// </summary>
    public bool PublicUse
    {
        get => UseAccess == Data.Gameplay.AccessTier.Public;
        set => UseAccess = value ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private;
    }

    /// <summary>
    /// Four-tier usage privacy of this storage, crafting station, or bed (<see cref="Data.Gameplay.AccessTier"/>; save key <c>meitou use access</c>):
    /// private by default, or <see cref="Data.Gameplay.AccessTier.Ally"/> by default for player-built beds.
    /// </summary>
    public Data.Gameplay.AccessTier UseAccess
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            AccessChanged?.Invoke();
            FieldChanged?.Invoke(this, false);
        }
    } = Data.Gameplay.AccessTier.Private;

    /// <summary>
    /// Four-tier trade privacy of this shop counter (<see cref="Data.Gameplay.AccessTier"/>; save key <c>meitou trade access</c>): public by
    /// default so enabled counters trade with everyone unless narrowed to Private, Ally, or Coalition.
    /// </summary>
    public Data.Gameplay.AccessTier TradeAccess { get; set => SetField(ref field, value); } = Data.Gameplay.AccessTier.Public;
    /// <summary>
    /// Being built up to a new record by an upgrade or downgrade: its doors stay meanwhile (the original keeps the door objects). Engine state, not
    /// saved; hashed while set.
    /// </summary>
    public bool Upgrading { get; set => SetField(ref field, value, layout: null); }
    /// <summary>
    /// The save's <c>destroyed</c> flag; the first tick on a player-built site, or explicit Repair on a town house, turns it back into a half-built
    /// site (<see cref="ConstructionSystem"/>).
    /// </summary>
    public bool Destroyed { get; set => SetLayout(ref field, value); }
    /// <summary>
    /// The destroyed flag has been acted on (the building is a ruin being rebuilt).
    /// </summary>
    public bool Ruined { get; set; }
    /// <summary>
    /// Builders that have applied work to this site this tick (the 0.75 falloff counter, reset each tick); not saved.
    /// </summary>
    public int BuilderCounter
    {
        get;
        set
        {
            bool started = field == 0 && value != 0;
            field = value;
            if (started) Worked?.Invoke(this);
        }
    }

    /// <summary>
    /// Notifies every registry sharing this site that its transient work fields need clearing next pass.
    /// </summary>
    internal event Action<BuildSite>? Worked;

    /// <summary>
    /// A builder has taken it apart this tick (derived; the snapshot's flag).
    /// </summary>
    public bool Dismantling
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            if (value) Worked?.Invoke(this);
        }
    }
    /// <summary>
    /// The site as last published (<see cref="SiteSnapshots"/>); null before. Derived: not saved, not hashed.
    /// </summary>
    internal SiteSnapshots.Kept? Published { get; set; }
    /// <summary>
    /// The zone the site stands in (its position's). The one whose file lists it can be another
    /// (<see cref="TownLookup.FileZoneOf"/>).
    /// </summary>
    public ZoneCoordinate Zone => WorldLayout.ZoneOf(Position.X, Position.Z);

    /// <summary>
    /// The zone whose file listed the site in the loaded save, and the zone it stood in then; null for a site not read from a save. The original
    /// lists a building in the zone it was built from, which is the next one's for a piece across a zone border (docs/formats/save.md "Zone files").
    /// Not game state: not hashed.
    /// </summary>
    internal (ZoneCoordinate File, ZoneCoordinate Stood)? Listed { get; private set; }

    /// <summary>
    /// Notes the zone whose file lists the site in the save it is read from.
    /// </summary>
    internal void ListedIn(ZoneCoordinate zone) => Listed = (zone, Zone);

    /// <summary>
    /// The zone whose file holds the site in the save the world was loaded from, wherever it has been moved since.
    /// </summary>
    internal ZoneCoordinate LoadedZone => Listed?.File ?? Zone;

    /// <summary>
    /// The site's <see cref="BuildingKey"/> in the save the world was loaded from (<see cref="LoadedZone"/>): what its state is under in
    /// <c>FixtureRegistry.Saved</c>.
    /// </summary>
    internal string LoadedKey => BuildingKey.Of(LoadedZone, Id);

    /// <summary>
    /// The zone whose file lists a site that is in no building: the one that listed it in the loaded save while it still stands in the same zone (its
    /// handle names that file's container, and so does everything that refers to it), else the zone it stands in. A save asks
    /// <see cref="TownLookup.FileZoneOf"/>, which puts a site in a building with that building.
    /// </summary>
    internal ZoneCoordinate OwnFileZone => Listed is { } listed && listed.Stood == Zone ? listed.File : Zone;

    /// <summary>
    /// The materials are all delivered and built: <c>sum(min(delivered, required))</c>, what progress may reach (<b>Verified</b>,
    /// <c>FUN_14054a3f0</c>).
    /// </summary>
    public float Deliverable
    {
        get
        {
            float sum = 0;
            foreach (var m in Materials) sum += MathF.Min(m.Delivered, m.Required);
            return sum;
        }
    }

    /// <summary>
    /// A site that is not complete and has built all it was given: the builder waits for more materials (<c>sum(min(delivered, required)) &lt;=
    /// progress</c>).
    /// </summary>
    public bool Stalled => !Complete && Deliverable <= Progress;
    /// <summary>
    /// Unfinished, or complete with progress below the target (damaged: Building slot 101 <c>FUN_1400f6b70</c>, <b>Verified</b>); building work
    /// (orders 2 and 95) applies.
    /// </summary>
    public bool NeedsWork => Destroyed || !Complete || Progress < Target;

    /// <summary>
    /// Adds the site's state to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Rng.StableHash(Id));
        if (LevelPlacement is not null) h.Add(0x4c657665);
        h.Add(Rng.StableHash(Record));
        h.Add(Position);
        h.Add(Rotation.X);
        h.Add(Rotation.Y);
        h.Add(Rotation.Z);
        h.Add(Rotation.W);
        h.Add(Floor);
        h.Add(Parent is null ? 0UL : Rng.StableHash(Parent));
        if (Outside) h.Add(0x4f757473);
        if (Carried is { } mount)
        {
            h.Add(mount.Carrier.Owner);
            h.Add(mount.Carrier.Number);
            h.Add(mount.Local);
            if (Stowed) h.Add(0x53746f77);
        }
        if (Hibernated) h.Add(0x48696272);
        if (MountedOn is not null) { h.Add(0x4d6f756e); h.Add(Rng.StableHash(MountedOn)); }
        h.Add(Owner);
        h.Add(Progress);
        h.Add(Target);
        h.Add(Rate);
        h.Add(Complete);
        h.Add(Paused);
        if (Destroyed || Ruined) { h.Add(0x44657374); h.Add(Destroyed); h.Add(Ruined); }
        if (Town != 0) { h.Add(0x546F776E); h.Add(Town); }
        if (ForeignTown is not null) { h.Add(0x466F7265); h.Add(InNoTown); }
        if (TownBuilt)
        {
            h.Add(0x54776E42);
            h.Add(TownSiteIndex);
        }
        if (!Public) h.Add(0x50726976);
        if (EntryAccess is Data.Gameplay.AccessTier.Ally or Data.Gameplay.AccessTier.Coalition) { h.Add(0x45416363); h.Add((int)EntryAccess); }
        if (PublicUse) h.Add(0x50557365);
        if (UseAccess is Data.Gameplay.AccessTier.Ally or Data.Gameplay.AccessTier.Coalition) { h.Add(0x55416363); h.Add((int)UseAccess); }
        if (TradeAccess != Data.Gameplay.AccessTier.Public) { h.Add(0x54416363); h.Add((int)TradeAccess); }
        if (Upgrading) h.Add(0x55706772);
        if (CustomName is not null) { h.Add(0x4e616d65); h.Add(Rng.StableHash(CustomName)); }
        h.Add(Materials.Length);
        foreach (var m in Materials)
        {
            h.Add(Rng.StableHash(m.Item));
            h.Add(m.Required);
            h.Add(m.Delivered);
        }
    }
}

/// <summary>
/// A town the player's buildings made: the original's TOWN <c>player_town_template</c> ("Your Outpost"), owned by the player faction
/// (docs/game/buildings-production.md "Placement", docs/simulation.md "Buildings"). Serial phases only.
/// </summary>
public sealed class PlayerTown
{
    /// <summary>
    /// The TOWN record every outpost is made from (<b>Verified</b>, <c>FUN_140934e10</c>).
    /// </summary>
    public const string Template = "player_town_template";
    /// <summary>
    /// The name a new outpost gets (<b>Verified</b>).
    /// </summary>
    public const string DefaultName = "Your Outpost";

    /// <summary>
    /// 1, 2, ... in creation (or load) order: what <see cref="BuildSite.Town"/> holds.
    /// </summary>
    public required int Number { get; init; }
    /// <summary>
    /// The outpost's name.
    /// </summary>
    public string Name { get; set => SetField(ref field, value); } = DefaultName;
    /// <summary>
    /// The centre: where it was made, then the mean of its buildings (<see cref="ConstructionSystem.ReassessTown"/>).
    /// </summary>
    public Vector3 Position { get; set => SetField(ref field, value); }
    /// <summary>
    /// The reassessed radius (the original's Town +0x51c); 0 until reassessed.
    /// </summary>
    public float Override { get; set => SetField(ref field, value); }
    /// <summary>
    /// Its last refit's snap onto the navmesh, kept to skip the same one; not saved, not hashed.
    /// </summary>
    internal TownSnapMemo LastSnap { get; } = new();
    /// <summary>
    /// Its radius (<c>Town::getRadius</c> of a player town, <b>Verified</b>, <c>FUN_140926eb0</c>): <see cref="Override"/>, or 2500 while that is at
    /// most 1. Engine choice: a twin not refitted yet keeps its placed town's (<see cref="PlacedRadius"/>) instead of the 2500.
    /// </summary>
    public float Radius =>
        Override > 1 ? Override
        : PlacedRadius > 0 ? PlacedRadius
        : 2500;
    /// <summary>
    /// The radius the placed town it stands for has by its TOWN record (<c>Population.TownTwins</c>), its own until the first refit; 0 for an
    /// outpost the player built. Fitted again after each load, not saved.
    /// </summary>
    public float PlacedRadius { get; set => SetField(ref field, value); }
    /// <summary>
    /// Whether it is a placed town's twin (<c>Population.TownTwins</c>), fitted to it (<see cref="PlacedRadius"/>), not an outpost the player built.
    /// </summary>
    public bool Twin => PlacedRadius > 0;
    /// <summary>
    /// The owning faction, a position in the world's faction list; changed only by a property transfer (<see cref="GiveTo"/>).
    /// </summary>
    public int Owner
    {
        get => _owner;
        init => _owner = value;
    }
    /// <summary>
    /// <see cref="Owner"/>'s value.
    /// </summary>
    int _owner;
    /// <summary>
    /// The town panel's Open to public tick (the original's Town +0x380, saved as the town state's <c>public</c>; <b>Verified</b>,
    /// <c>Town::vfunc_85</c> and the panel's <c>FUN_140721e50</c>): a wandering trader in a public outpost stays as in a placed town instead of
    /// leaving at once. False when made (<c>FUN_140934e10</c>).
    /// </summary>
    public bool Public { get; set => SetField(ref field, value); }

    /// <summary>
    /// Controls whether everyone or only allied factions can see this outpost's location and shop orders in the multiplayer Market tab; defaults
    /// to <see cref="OutpostTradeVisibility.Everyone"/>.
    /// </summary>
    public OutpostTradeVisibility TradeVisibility { get; set => SetField(ref field, value); } = OutpostTradeVisibility.Everyone;

    /// <summary>
    /// Controls whether allied factions may build inside this outpost in multiplayer (placed structures belong to this outpost's owner); defaults
    /// to <see cref="OutpostBuildAccess.Off"/>.
    /// </summary>
    public OutpostBuildAccess AllyBuildAccess { get; set => SetField(ref field, value); } = OutpostBuildAccess.Off;

    /// <summary>
    /// The save's instance id of its town-list entry (null until a save has named it); bookkeeping for <c>Saving.BuildingSave</c>, not hashed.
    /// </summary>
    public string? SaveInstance { get; set; }
    /// <summary>
    /// The TOWN record its town-list entry names when that is not <see cref="Template"/> (a player-owned level town keeps its placement's record);
    /// null: <see cref="Template"/>. Bookkeeping for <c>Saving.BuildingSave</c>, not hashed.
    /// </summary>
    public string? SaveTemplate { get; set; }
    /// <summary>
    /// The save's town handle <c>hand*</c> (null until a save has named it); not hashed.
    /// </summary>
    public Data.Save.Hand? SaveHandle { get; set; }

    /// <summary>
    /// The code mods' tags on the town, by mod manifest id: a mod sets its own entry to find the town again after a load, when <see cref="Number"/>
    /// is given anew in load order; one mod's tag never replaces another's. Saved on its town state (<see cref="Saving.ModTagSave"/>), hashed
    /// while any.
    /// </summary>
    public SortedDictionary<string, string> ModTags { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Changes to a registered town's ownership, geometry or public metadata, including direct writes by mods.
    /// </summary>
    internal event Action? Changed;

    /// <summary>
    /// Invalidates the published town only when the new value differs.
    /// </summary>
    void SetField<T>(ref T current, T value)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return;

        current = value;
        Changed?.Invoke();
    }

    /// <summary>
    /// Gives the outpost to <paramref name="owner"/> (<see cref="PropertyTransfers"/>): its number stays, and its save instance and handle are
    /// dropped, since the player's are in <c>quick.save</c> and a clan's in the clans' sidecar, so the new owner's writer names it afresh and the
    /// old side's entry is pruned at the next save.
    /// </summary>
    internal void GiveTo(int owner)
    {
        SetField(ref _owner, owner);
        AllyBuildAccess = OutpostBuildAccess.Off;
        SaveInstance = null;
        SaveHandle = null;
    }

    /// <summary>
    /// Adds the town's state to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Number);
        h.Add(Rng.StableHash(Name));
        h.Add(Position);
        h.Add(Owner);
        if (Override != 0) h.Add(Override);
        if (PlacedRadius != 0) h.Add(PlacedRadius);
        if (Public) h.Add(1);
        if (TradeVisibility != OutpostTradeVisibility.Everyone) h.Add((int)TradeVisibility);
        if (AllyBuildAccess != OutpostBuildAccess.Off)
        {
            h.Add(0x416C4264);
            h.Add((int)AllyBuildAccess);
        }
        foreach (var (mod, tag) in ModTags)
        {
            h.Add(Rng.StableHash(mod));
            h.Add(Rng.StableHash(tag));
        }
    }
}

/// <summary>
/// Who can see a player outpost's location and shop counter orders in multiplayer trading.
/// </summary>
public enum OutpostTradeVisibility : byte
{
    /// <summary>
    /// Visible to every player in the multiplayer Market tab and settlement approach notices (default).
    /// </summary>
    Everyone = 0,

    /// <summary>
    /// Visible only to the owning faction and permanent allied player factions.
    /// </summary>
    AlliesOnly = 1,

    /// <summary>
    /// Visible to the owning faction, permanent allies, and temporary coalition mates.
    /// </summary>
    Coalition = 2,

    /// <summary>
    /// Visible only to the owning faction (hidden from all other factions in the Market tab).
    /// </summary>
    Private = 3,
}

/// <summary>
/// Who besides the owning faction may build inside a player outpost in multiplayer (structures placed by allies belong to the outpost owner).
/// </summary>
public enum OutpostBuildAccess : byte
{
    /// <summary>
    /// Only the owning faction may build in the outpost (default).
    /// </summary>
    Off = 0,

    /// <summary>
    /// Permanent treaty allies may also build inside the outpost and its owner's buildings.
    /// </summary>
    Ally = 1,

    /// <summary>
    /// Permanent treaty allies and temporary coalition mates may also build inside the outpost and its owner's buildings.
    /// </summary>
    Coalition = 2,
}

/// <summary>
/// The player-built sites of the world in creation order (docs/simulation.md "Buildings"). Ids are the original's
/// <c>&lt;n&gt;-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c>, n from a counter per zone that starts above every such id in the loaded save
/// (<see cref="Reserve"/>), skipping the ids sites and the level's buildings hold (<see cref="NewId"/>). Every change that the host or a save must see bumps <see cref="Version"/>; adding, completing, destroying and removing a
/// site also bump <see cref="Revision"/>. Hashed by <see cref="World.StateHash"/> only while it holds a site.
/// </summary>
public sealed partial class BuildingRegistry
{
    /// <summary>
    /// The sites in creation order.
    /// </summary>
    readonly List<BuildSite> _sites = [];

    /// <summary>
    /// Changes to registered sites that need not trigger a host rebuild.
    /// </summary>
    long _layoutEdits;

    /// <summary>
    /// Registered sites' ownership and use changes that may leave <see cref="Revision"/> alone.
    /// </summary>
    long _accessChanges;

    /// <summary>
    /// Changes of the last miner's faction on natural rocks outside the registry.
    /// </summary>
    long _rockClaims;

    /// <summary>
    /// Ordered engineer candidates, rebuilt after transfers and removals. Registration may append sites during a search.
    /// </summary>
    volatile Dictionary<int, List<BuildSite>>? _byOwner;
    /// <summary>
    /// The attached pieces of each wall that has some, with the <see cref="Revision"/> and <see cref="BuildSite.WallLinks"/> they were gathered at
    /// (<see cref="PiecesOf"/>). The lists are never changed once made.
    /// </summary>
    ((long Revision, long Links) Stamp, Dictionary<string, List<BuildSite>> Pieces)? _wallPieces;
    /// <summary>
    /// The player towns in creation order.
    /// </summary>
    readonly List<PlayerTown> _towns = [];

    /// <summary>
    /// The centres of the player towns for status and building lookups, in town creation order.
    /// </summary>
    TownSiteIndex? _townIndex;

    /// <summary>
    /// The player towns by number.
    /// </summary>
    readonly Dictionary<int, PlayerTown> _townsByNumber = [];
    /// <summary>
    /// The sites by id.
    /// </summary>
    readonly Dictionary<string, (BuildSite Site, long Order)> _byId = new(StringComparer.Ordinal);

    /// <summary>
    /// Structural readers consume independent ranges of the same stream of edits.
    /// </summary>
    internal SiteJournal Journal { get; } = new();

    /// <summary>
    /// Sites that took work and destroyed attachments waiting for their wall. Collected in creation order like the builder pass.
    /// </summary>
    readonly OrderedSites _worked = new();

    /// <summary>
    /// A single set of handlers shared by all the sites in this registry.
    /// </summary>
    Action<BuildSite>? _noteWork;

    /// <summary>
    /// Shared change handler for site layout and appearance.
    /// </summary>
    Action<BuildSite, bool?>? _siteChanged;

    /// <summary>
    /// Shared handler for changes to ownership and use permissions.
    /// </summary>
    Action? _forgetOwners;

    /// <summary>
    /// The next id number of each zone (see <see cref="Reserve"/>).
    /// </summary>
    readonly Dictionary<ZoneCoordinate, int> _counters = [];
    /// <summary>
    /// The sites as published for the host (<see cref="Published"/>).
    /// </summary>
    readonly SiteSnapshots _snapshots = new();

    /// <summary>
    /// The number of sites.
    /// </summary>
    public int Count => _sites.Count;
    /// <summary>
    /// The sites in creation order.
    /// </summary>
    public IReadOnlyList<BuildSite> All => _sites;

    /// <summary>
    /// Every building owned by a faction in registry order, including finished buildings with doors needing work.
    /// </summary>
    internal IReadOnlyList<BuildSite> OwnedBy(int owner)
    {
        var index = _byOwner;
        if (index is null)
        {
            var groups = new Dictionary<int, List<BuildSite>>();
            foreach (var site in _sites) IndexOwner(groups, site);

            _byOwner = groups;
            index = groups;
        }

        return index.TryGetValue(owner, out var owned) ? owned : [];
    }

    /// <summary>
    /// Append to a building owner's ordered list.
    /// </summary>
    static void IndexOwner(Dictionary<int, List<BuildSite>> groups, BuildSite site)
    {
        if (!groups.TryGetValue(site.Owner, out var owned)) groups[site.Owner] = owned = [];

        owned.Add(site);
    }

    /// <summary>
    /// The pieces attached to wall <paramref name="wall"/> (<see cref="BuildSite.WallParent"/>), in registry order. Serial phases only.
    /// </summary>
    internal IReadOnlyList<BuildSite> PiecesOf(string wall)
    {
        var stamp = (Revision, BuildSite.WallLinks);
        if (_wallPieces is not { } index || index.Stamp != stamp) _wallPieces = index = (stamp, GroupPieces());

        return index.Pieces.TryGetValue(wall, out var pieces) ? pieces : [];
    }

    /// <summary>
    /// Every attached piece by its wall.
    /// </summary>
    Dictionary<string, List<BuildSite>> GroupPieces()
    {
        var pieces = new Dictionary<string, List<BuildSite>>(StringComparer.Ordinal);
        foreach (var site in _sites)
        {
            if (site.WallParent is not { } wall) continue;
            if (!pieces.TryGetValue(wall, out var held)) pieces[wall] = held = [];

            held.Add(site);
        }

        return pieces;
    }

    /// <summary>
    /// A transfer can place an old site anywhere in its new owner's list.
    /// </summary>
    void ForgetOwners()
    {
        _byOwner = null;
        _accessChanges++;
    }

    /// <summary>
    /// Changes of registered buildings and their permissions, for searches that check rock ownership live.
    /// </summary>
    internal long RegisteredAccessRevision => Revision + _accessChanges;

    /// <summary>
    /// The revision of the sites and their machine permissions, including worked rocks outside the registry.
    /// </summary>
    internal long AccessRevision => RegisteredAccessRevision + _rockClaims;

    /// <summary>
    /// A rock acquired a new owner.
    /// </summary>
    internal void RockClaimed() => _rockClaims++;

    /// <summary>
    /// Structural changes, carrier moves and edits affecting furniture placement or power grid membership.
    /// </summary>
    internal long LayoutRevision => Revision + Moves + _layoutEdits;

    /// <summary>
    /// In-place edits reported by registered sites, including names and access tiers that do not change the layout.
    /// </summary>
    internal long SiteEdits { get; private set; }

    /// <summary>
    /// A registered site's fields changed in place. Some layout fields, including TownSiteIndex, affect a property without ever appearing in
    /// a building snapshot.
    /// </summary>
    void SiteChanged(BuildSite site, bool? layout)
    {
        Journal.Note(site.Id);
        if (site is { Destroyed: true, WallParent: not null }) NoteWork(site);
        if (layout is null) return;

        SiteEdits++;
        if (layout.Value)
        {
            _layoutEdits++;
            _snapshots.TouchOwnerProperty(site.Owner);
        }

        Touch(site);
    }

    /// <summary>
    /// Register a transient counter, a dismantle or a damaged wall piece once for the next reset.
    /// </summary>
    internal void NoteWork(BuildSite site) => _worked.Ids.Add(site.Id);

    /// <summary>
    /// Drain the current set before the reset. A piece still waiting for its parent can register itself again.
    /// </summary>
    internal List<BuildSite> TakeWork()
    {
        _worked.Sites.Clear();
        _worked.Collect(this);
        _worked.Ids.Clear();
        return _worked.Sites;
    }

    /// <summary>
    /// The site with id <paramref name="id"/>; null when there is none.
    /// </summary>
    public BuildSite? Find(string id) => Find(id, out _);

    /// <summary>
    /// Resolves the live site and its creation order together when rebuilding a changed subset.
    /// </summary>
    internal BuildSite? Find(string id, out long order)
    {
        var entry = _byId.GetValueOrDefault(id);
        order = entry.Order;
        return entry.Site;
    }

    /// <summary>
    /// An id removed and added back may belong to a different object.
    /// </summary>
    internal bool IsCurrent(BuildSite site) => site.Registry == this || Find(site.Id) == site;

    /// <summary>
    /// Stable creation order of a live site. Every registration advances the revision, even on id reuse.
    /// </summary>
    internal long OrderOf(BuildSite site) =>
        _byId.TryGetValue(site.Id, out var entry) && entry.Site == site ? entry.Order : long.MinValue;

    /// <summary>
    /// The order of two sites in <see cref="All"/>.
    /// </summary>
    internal int CompareOrder(BuildSite left, BuildSite right) => OrderOf(left).CompareTo(OrderOf(right));

    /// <summary>
    /// The save instance ids loaded as player towns; a save removes only these when their town is gone (bookkeeping, not hashed).
    /// </summary>
    internal HashSet<string> ImportedTownInstances { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The player towns (outposts), in creation order.
    /// </summary>
    public IReadOnlyList<PlayerTown> Towns => _towns;
    /// <summary>
    /// The player town numbered <paramref name="number"/>; null when there is none.
    /// </summary>
    public PlayerTown? FindTown(int number) => number > 0 ? _townsByNumber.GetValueOrDefault(number) : null;

    /// <summary>
    /// Nearest player town in X/Z, preferring the first of a tie. Owner-specific contract searches consider only that employer's towns.
    /// </summary>
    internal (PlayerTown? Town, float D2) NearestTown(Vector2 at, int? owner = null)
    {
        if (_towns.Count == 0) return (null, float.MaxValue);
        if (owner is null)
        {
            var (i, d2) = TownSiteIndex.Nearest(ref _townIndex, TownsRevision, _towns, Centre, at);
            return (i < 0 ? null : _towns[i], d2);
        }

        PlayerTown? best = null;
        float distance = float.MaxValue;
        foreach (var town in _towns)
        {
            if (town.Owner != owner) continue;

            float d = Vector2.DistanceSquared(at, Centre(town));
            if (d < distance) (best, distance) = (town, d);
        }

        return (best, distance);
    }

    /// <summary>
    /// A player town's centre on the ground plane.
    /// </summary>
    static Vector2 Centre(PlayerTown town) => new(town.Position.X, town.Position.Z);

    /// <summary>
    /// The highest town number ever given in this world; numbers of removed towns are never reused (the AI's campaign state holds them).
    /// </summary>
    int _lastTownNumber;

    /// <summary>
    /// The highest town handle container ever given to an outpost: saved, so a removed outpost's container is never reused.
    /// </summary>
    internal int TownContainerFloor { get; set; }

    /// <summary>
    /// Makes a player town with the next number.
    /// </summary>
    public PlayerTown AddTown(Vector3 position, int owner, string name = PlayerTown.DefaultName)
    {
        int number = Math.Max(_lastTownNumber, _towns.Count == 0 ? 0 : _towns.Max(t => t.Number)) + 1;
        _lastTownNumber = number;
        var town = new PlayerTown { Number = number, Name = name, Position = position, Owner = owner };
        town.Changed += TouchTown;
        _towns.Add(town);
        _townsByNumber[number] = town;
        TownsRevision++;
        Changed();
        return town;
    }

    /// <summary>
    /// Removes a town during save-load normalisation or an overlap merge.
    /// </summary>
    internal bool RemoveTown(PlayerTown town)
    {
        if (!_towns.Remove(town)) return false;

        town.Changed -= TouchTown;
        _townsByNumber.Remove(town.Number);
        TownsRevision++;
        Changed();
        return true;
    }

    /// <summary>
    /// Moves every site assigned to <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    internal void MoveTownBuildings(PlayerTown from, PlayerTown to)
    {
        foreach (var site in _sites)
            if (site.Town == from.Number) site.Town = to.Number;

        TownsRevision++;
        Version++;
    }

    /// <summary>
    /// Bumped when a site is added, completed (or turned back into a site), destroyed or removed: the host diffs the snapshot's buildings by id when
    /// it changes.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// Bumped by every change to a site (progress included); the published snapshots are rebuilt only then.
    /// </summary>
    public long Version { get; private set; }

    /// <summary>
    /// Number of currently hibernated sites, keeping <see cref="IsTownHibernated"/> and <see cref="HasHibernated"/> O(1) when none are hibernated.
    /// </summary>
    int _hibernatedCount;

    /// <summary>
    /// Whether any site in this registry is currently hibernated off-map.
    /// </summary>
    public bool HasHibernated => _hibernatedCount > 0;

    /// <summary>
    /// Sites that are not complete (the auto-job looks only while there are some).
    /// </summary>
    public bool AnyIncomplete
    {
        get
        {
            foreach (var s in _sites) if (!s.Complete && !s.Hibernated) return true;
            return false;
        }
    }

    /// <summary>
    /// Some site is unfinished or a complete building is damaged (progress below its target, docs/game/buildings-production.md "Repair").
    /// </summary>
    public bool AnyNeedsWork
    {
        get
        {
            foreach (var s in _sites) if (!s.Hibernated && s.NeedsWork) return true;
            return false;
        }
    }

    /// <summary>
    /// Matches an id of the pattern <c>&lt;n&gt;-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c>.
    /// </summary>
    [GeneratedRegex(@"^(\d+)-zone(\d+)\.(\d+)-INGAME$")]
    private static partial Regex IdPattern();

    /// <summary>
    /// The zone and number of an id of the pattern <c>&lt;n&gt;-zone&lt;X&gt;.&lt;Y&gt;-INGAME</c>; false for any other id.
    /// </summary>
    public static bool TryParseId(string id, out ZoneCoordinate zone, out int n)
    {
        zone = default;
        n = 0;
        var m = IdPattern().Match(id);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out n)) return false;
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int y))
            return false;

        zone = new ZoneCoordinate(x, y);
        return true;
    }

    /// <summary>
    /// Keeps new ids of the id's zone above its number (an id of another pattern is ignored).
    /// </summary>
    public void Reserve(string id)
    {
        if (TryParseId(id, out var zone, out int n)) _counters[zone] = Math.Max(_counters.GetValueOrDefault(zone), n);
    }

    /// <summary>
    /// The id the next site in <paramref name="zone"/> gets: the next number whose id no site holds and <paramref name="level"/> does not list as a
    /// standing building of the zone (the original takes the next number while the zone's building list holds the id with a target,
    /// docs/formats/zones.md "Containers and IDs").
    /// </summary>
    public string NewId(ZoneCoordinate zone, LevelBuildingIds? level = null)
    {
        while (true)
        {
            int n = _counters.GetValueOrDefault(zone) + 1;
            _counters[zone] = n;
            string id = IdOf(n, zone);
            if (!_byId.ContainsKey(id) && level?.Holds(zone, id) != true) return id;
        }
    }

    /// <summary>
    /// The id of number <paramref name="n"/> in <paramref name="zone"/>.
    /// </summary>
    public static string IdOf(int n, ZoneCoordinate zone) =>
        string.Create(CultureInfo.InvariantCulture, $"{n}-zone{zone.X}.{zone.Y}-INGAME");

    /// <summary>
    /// Adds a site and reserves its id; an id already used throws.
    /// </summary>
    public void Add(BuildSite site)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (!_byId.TryAdd(site.Id, (site, Revision))) throw new InvalidOperationException($"site {site.Id} exists");
        site.Registry ??= this;
        _sites.Add(site);
        if (site.Hibernated) _hibernatedCount++;
        site.AccessChanged += _forgetOwners ??= ForgetOwners;
        site.FieldChanged += _siteChanged ??= SiteChanged;
        site.Worked += _noteWork ??= NoteWork;
        if (site.BuilderCounter != 0 || site.Dismantling || site is { Destroyed: true, WallParent: not null })
            NoteWork(site);

        if (_byOwner is { } groups) IndexOwner(groups, site);

        Reserve(site.Id);
        ChangedSite(site);
    }

    /// <summary>
    /// Removes a site; false when it is not there.
    /// </summary>
    public bool Remove(BuildSite site)
    {
        if (!_byId.Remove(site.Id, out var entry)) return false;

        site = entry.Site;
        if (site.Registry == this) site.Registry = null;
        _sites.Remove(site);
        if (site.Hibernated) _hibernatedCount--;
        site.AccessChanged -= _forgetOwners;
        site.FieldChanged -= _siteChanged;
        site.Worked -= _noteWork;
        _worked.Ids.Remove(site.Id);
        ForgetOwners();

        ChangedSite(site);
        return true;
    }

    /// <summary>
    /// Notes a change to a site's fields (progress, delivery, pause); the next snapshot is rebuilt.
    /// </summary>
    public void Touch() => Version++;

    /// <summary>
    /// The sites <see cref="Touch(BuildSite)"/> noted since the last publish.
    /// </summary>
    readonly HashSet<BuildSite> _touched = [];

    /// <summary>
    /// How often <see cref="Touch(BuildSite)"/> moved <see cref="Version"/> since the last publish.
    /// </summary>
    long _siteTouches;

    /// <summary>
    /// The sites changed one by one since the last publish.
    /// </summary>
    internal IReadOnlyCollection<BuildSite> Touched => _touched;

    /// <summary>
    /// Notes a change to the progress, materials or deadlines of <paramref name="site"/> alone, as the builders make at every tick: a server's
    /// next publish looks at it, not at every site.
    /// </summary>
    internal void Touch(BuildSite site)
    {
        _touched.Add(site);
        _siteTouches++;
        Version++;
    }

    /// <summary>
    /// Whether nothing but <see cref="Touch(BuildSite)"/> moved <see cref="Version"/> since it was <paramref name="version"/> at the last publish.
    /// </summary>
    internal bool OnlyTouchedSince(long version) => Version - version == _siteTouches;

    /// <summary>
    /// Starts the notes of <see cref="Touch(BuildSite)"/> again: the publish has seen them.
    /// </summary>
    internal void ForgetTouched()
    {
        _touched.Clear();
        _siteTouches = 0;
    }

    /// <summary>
    /// The count of moves of carried sites (<see cref="Move"/>): what caches a site's place by <see cref="Revision"/> also reads.
    /// </summary>
    public int Moves { get; private set; }

    /// <summary>
    /// Moves a site a carrier carries (docs/modding.md "Carriers"); the next snapshot has it there. Serial phases.
    /// </summary>
    public void Move(BuildSite site, Vector3 position, Quaternion rotation)
    {
        site.MoveTo(position, rotation);
        Moves++;
        Version++;
    }

    /// <summary>
    /// Parks <paramref name="site"/> off-map or wakes it without removing its id, town, parent or machine storage.
    /// To move the site together with its machine and fixtures, use
    /// <see cref="SetHibernated(World?, BuildSite, bool, Vector3?)"/>.
    /// </summary>
    public void SetHibernated(BuildSite site, bool hibernated) =>
        SetHibernated(world: null, site, hibernated, position: null);

    /// <summary>
    /// Parks <paramref name="site"/> off-map or wakes it, updating its machine and fixture positions in <paramref name="world"/> when
    /// <paramref name="position"/> is supplied. Serial phases only.
    /// </summary>
    public void SetHibernated(World? world, BuildSite site, bool hibernated, Vector3? position = null)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (position is { } pos)
        {
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z))
                throw new ArgumentException("Position must be finite.", nameof(position));
            site.MoveTo(pos, site.Rotation);
            world?.Machines.Find(site.Id)?.MoveTo(pos);
            world?.Fixtures.RelocateBuilding(site);
            Moves++;
        }

        if (site.Hibernated == hibernated)
        {
            if (position is not null) ChangedSite(site);
            return;
        }

        site.Hibernated = hibernated;
        _hibernatedCount += hibernated ? 1 : -1;
        ChangedSite(site);
    }

    /// <summary>
    /// Whether <paramref name="townNumber"/> has at least one non-destroyed member site and every such site is currently hibernated.
    /// Returns false immediately when no sites are hibernated.
    /// </summary>
    public bool IsTownHibernated(int townNumber)
    {
        if (townNumber <= 0 || _hibernatedCount == 0) return false;

        bool any = false;
        foreach (var s in _sites)
        {
            if (s.Destroyed) continue;
            if (s.Town != townNumber && TownRoot(s).Town != townNumber) continue;
            if (!s.Hibernated) return false;
            any = true;
        }

        return any;
    }

    /// <summary>
    /// Notes a change the host must act on (completed, turned back into a site, destroyed).
    /// </summary>
    public void Changed()
    {
        Journal.Invalidate();
        BumpRevision();
    }

    /// <summary>
    /// A known structural change to one site. An id also covers removal or replacement of that site.
    /// </summary>
    internal void ChangedSite(BuildSite site)
    {
        Journal.Note(site.Id);
        BumpRevision();
    }

    /// <summary>
    /// Structural edits affect both the host and the published snapshot.
    /// </summary>
    void BumpRevision()
    {
        Revision++;
        Version++;
    }

    /// <summary>
    /// Moves whenever a player town is added, removed or edited (name, public flag, trade/build access).
    /// </summary>
    internal long TownsRevision { get; private set; }

    /// <summary>
    /// Marks player town metadata changed so property ledgers refresh.
    /// </summary>
    internal void TouchTown()
    {
        TownsRevision++;
        Version++;
    }

    /// <summary>
    /// The <see cref="Version"/> at which <see cref="Published"/> last ran.
    /// </summary>
    internal long PublishedVersion => _snapshots.PublishedVersion;

    /// <summary>
    /// Per-owner building property revision maintained by <see cref="SiteSnapshots"/>.
    /// </summary>
    internal long OwnerPropertyRevision(int owner) => _snapshots.OwnerPropertyRevision(owner);

    /// <summary>
    /// The snapshots of every site, made again only when <see cref="Version"/> moved since the last call, and then only for the sites that show
    /// something else (<see cref="SiteSnapshots"/>).
    /// </summary>
    internal IReadOnlyList<BuildingSnapshot> Published(World world) => _snapshots.Of(world, this);

    /// <summary>
    /// Frozen per-zone building revisions for incremental spatial replication (<see cref="SiteSnapshots.PublishedZoneRevisions"/>).
    /// </summary>
    internal IReadOnlyDictionary<int, long> PublishedZoneRevisions() => _snapshots.PublishedZoneRevisions();

    /// <summary>
    /// Frozen building indices grouped by building stream zone key (<see cref="SiteSnapshots.PublishedZonePlaces"/>).
    /// </summary>
    internal IReadOnlyDictionary<int, List<int>> PublishedZonePlaces() => _snapshots.PublishedZonePlaces();

    /// <summary>
    /// The name of the town a site whose <see cref="TownRoot"/> is <paramref name="root"/> shows: its level town's, else its player town's; null for
    /// none.
    /// </summary>
    internal string? TownNameOf(BuildSite root) => root.LevelTown?.Name ?? FindTown(root.Town)?.Name;

    /// <summary>
    /// The site whose town <paramref name="site"/> belongs to: the root of its <see cref="BuildSite.Container"/> (<see cref="BuildSite.Parent"/>
    /// or <see cref="BuildSite.MountedOn"/>) chain among the sites, else itself (<c>FUN_1400f6c20</c>, <b>Verified</b>: the town of the root
    /// object), so interior furniture and mounted turrets loaded without a town of their own (a battery bank or lamp in a shack, a turret on a wall)
    /// read the host building's.
    /// </summary>
    internal BuildSite TownRoot(BuildSite site, HashSet<string>? dependencies = null)
    {
        for (int guard = 0; guard < 64 && site.Container is { } up; guard++)
        {
            dependencies?.Add(up);
            if (Find(up) is not { } parent) break;
            site = parent;
        }

        return site;
    }

    /// <summary>
    /// Adds the id counters, towns and sites to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x426C6473);
        var zones = _counters.Keys.ToList();
        zones.Sort(static (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        h.Add(zones.Count);
        foreach (var z in zones)
        {
            h.Add(z.X);
            h.Add(z.Y);
            h.Add(_counters[z]);
        }

        h.Add(_sites.Count);
        foreach (var s in _sites) s.Hash(ref h);
        if (_towns.Count > 0)
        {
            h.Add(_towns.Count);
            foreach (var t in _towns) t.Hash(ref h);
        }
    }
}
