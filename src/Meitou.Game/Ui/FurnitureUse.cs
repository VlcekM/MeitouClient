using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Construction;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui;

/// <summary>
/// What a click does with the furniture and fixtures of a building: beds, cages, containers, doors, training dummies, seats and mining rocks.
/// </summary>
sealed class FurnitureUse(PlayerInterface player)
{
    #region Beds

    // Beds (docs/game/ui-input.md "Building hover and click", docs/game/locks.md "Beds"): with characters selected the pointer over a bed is
    // <c>use</c>; a quick right click gives the original's order 258 "Sleep" (UseBedOrder: every selected character walks there, the first to arrive
    // lies in it until another order). Held, the menu offers the original's one bed verb: "Put in Bed" (PutInBedOrder) while a selected character
    // carries someone, else "Sleep", followed by a player bed's site verbs. A quick click while a selected character carries someone lays the body in
    // instead (<b>engine choice</b>: the original's quick click gives 258 regardless, whose plan needs the sleeper not to carry, and how it meets
    // that is <b>Unknown</b>).
    /// <summary>
    /// How near the pointer the projected middle of a bed without a footprint must be, in pixels (an engine choice).
    /// </summary>
    const float BedPickPixels = 30;

    /// <summary>
    /// A right press on a bed waiting for its release or the hold time: the bed, where it was and when (Stopwatch).
    /// </summary>
    (BedSpot Bed, Vector2 At, long Since)? _bedPending;

    /// <summary>
    /// The bed under <paramref name="pixel"/> (<see cref="PickBedAt"/>).
    /// </summary>
    internal BedSpot? PickBed(Vector2 pixel) => PickBedAt(pixel)?.Bed;

    /// <summary>
    /// The bed under the pixel with the ray distance, when not hidden behind a wall nor above the viewed floor of the building the player is in
    /// (<see cref="AboveViewedFloor"/>): the nearest the ray meets on its record's collision (hull prism, then triangles), as a building is picked;
    /// else the bed without a footprint whose middle (half a unit above its spot) projects nearest the pixel within <see cref="BedPickPixels"/>.
    /// Until its collision is read (on workers) the magnet stands in.
    /// </summary>
    internal (BedSpot Bed, float T)? PickBedAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray) return null;

        (BedSpot, float)? hit = null, near = null;
        float bestT = float.MaxValue, bestPixels = BedPickPixels;

        foreach (var b in player.Session.CurrentSnapshot.Beds)
        {
            if (player.Build.Services?.Placement.Footprint(b.Record) is { } footprint)
            {
                var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, b.Yaw);
                var placed = footprint.Place(b.Position, yaw);
                if (player.Picking.BuildingRayT(ray, placed, footprint.YMin, footprint.YMax, b.Record, b.Position, b.Position.Y, yaw) is { } t
                    && t < bestT && !Unseen(b.Id, b.Position) && !player.Obscured(ray, t))
                {
                    (hit, bestT) = ((b, t), t);
                }

                continue;
            }

            var middle = b.Position + new Vector3(0, 0.5f, 0);
            if (player.Project(middle) is not { } at) continue;

            float d = Vector2.Distance(at, pixel), distance = Vector3.Distance(ray.Origin, middle);
            if (d < bestPixels && !Unseen(b.Id, b.Position) && !player.Hidden(ray, distance))
                (near, bestPixels) = ((b, distance), d);
        }

        return hit ?? near;
    }

    /// <summary>
    /// A right press on a bed with characters selected: released before the hold time it gives the quick order, held longer it opens the menu (true:
    /// taken).
    /// </summary>
    internal bool BedPress(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickBed(p) is not { } bed) return false;

        _bedPending = (bed, p, System.Diagnostics.Stopwatch.GetTimestamp());
        return true;
    }

    /// <summary>
    /// The selected characters carrying someone, and the carriers of selected ones (<see cref="PlayerInterface.OrderTakers()"/>).
    /// </summary>
    CharacterId[] Carriers() => [.. player.OrderTakers().Where(c => !c.Carrying.IsNone).Select(c => c.Id)];

    /// <summary>
    /// The selected characters carrying someone a cage takes: no animal. The original's cage rows give Put in (108) only when the carried
    /// character's animal test (vfunc <c>0x248</c>) is null, and no row at all for a carried animal (<c>FUN_1407a6bc0</c>, <b>Verified</b>; #1048).
    /// </summary>
    CharacterId[] CageCarriers() => [.. player.OrderTakers().Where(c => !c.Carrying.IsNone && !CarriesAnimal(c)).Select(c => c.Id)];

    /// <summary>
    /// Whether the one <paramref name="carrier"/> carries is an animal.
    /// </summary>
    bool CarriesAnimal(CharacterSnapshot carrier) =>
        player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == carrier.Carrying) is { Animal: true };

    /// <summary>
    /// The selection sleeps in <paramref name="bed"/>.
    /// </summary>
    void SleepIn(BedSpot bed, bool clicked = false) =>
        player.Say(new UseBedOrder([], bed.Id) { Tick = player.Session.CommandTick, Clicked = clicked });

    /// <summary>
    /// <paramref name="carriers"/> lay the ones they carry in <paramref name="bed"/>.
    /// </summary>
    void PutIn(BedSpot bed, CharacterId[] carriers, bool clicked = false) =>
        player.Say(new PutInBedOrder(carriers, bed.Id) { Tick = player.Session.CommandTick, Clicked = clicked });

    /// <summary>
    /// The right button let go: a press on a bed released before the menu opened.
    /// </summary>
    internal void BedRelease()
    {
        if (_bedPending is not { } pending) return;

        _bedPending = null;
        if (Carriers() is { Length: > 0 } carriers) PutIn(pending.Bed, carriers, clicked: true);
        else SleepIn(pending.Bed, clicked: true);
    }

    /// <summary>
    /// Once a frame: a bed press held long enough opens its menu (the original's <c>FUN_1407a6bc0</c>: 99 when the last selected character carries
    /// someone, else the bed's order 258). When <paramref name="now"/> is true, opens any pending bed menu immediately.
    /// </summary>
    internal void UpdateBed(bool now = false)
    {
        if (_bedPending is not { } pending
            || !now && System.Diagnostics.Stopwatch.GetElapsedTime(pending.Since).TotalSeconds < ContextMenuWindow.ContextHoldSeconds)
        {
            return;
        }

        _bedPending = null;
        if (player.SelectedIds().Count == 0) return;

        var bed = pending.Bed;
        var carriers = Carriers();
        var verbs = new List<(string Caption, Action Give)>
        {
            player.OrderTakers().LastOrDefault() is { } lead && !lead.Carrying.IsNone
                ? ("Put in Bed", () => PutIn(bed, carriers))
                : ("Sleep", () => SleepIn(bed)),
        };

        // A bed the player built: its site's verbs too (dismantle...), which its quick click no longer reaches, and the code mods' job offers.
        if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => bed.Id == s.Id + "@bed0") is { } site)
        {
            verbs.AddRange(player.Build.SiteVerbs(site));
            verbs.AddRange(player.Build.OfferedJobs(site));
        }

        player.ContextMenuWindow.OpenMenu = new(player.Build.Services?.ShownName(bed.Record) ?? bed.Record, pending.At, verbs);
    }

    #endregion

    #region Cages

    // Cages under the pointer (docs/game/ui-input.md "Context menu verbs", the cage rows; the cages are published as WorldSnapshot.Cages): a quick
    // right click on an empty cage puts the carried one in (108), else picks a locked one's lock or gets the character in (107) (with Shift held or
    // where the cage's menu has no row; else that menu opens on the press). Engine choice: the "Cage" title.
    /// <summary>
    /// The cage under the pixel with the ray distance, when not hidden behind a wall: the nearest the ray meets on its record's collision, as a
    /// container is picked (<see cref="PickContainerAt"/>); one without collision, or above the shown floor of the building the player is in, cannot
    /// be picked.
    /// </summary>
    internal (CageSpot Cage, float T)? PickCageAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray || player.Build.Services?.Placement is not { } placement) return null;

        var cages = player.Session.CurrentSnapshot.Cages;
        (CageSpot, float)? hit = null;
        float bestT = float.MaxValue;

        foreach (var c in cages)
        {
            if (placement.Footprint(c.Record) is not { } footprint) continue;

            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, c.Yaw);
            var placed = footprint.Place(c.Position, yaw);
            if (player.Picking.BuildingRayT(ray, placed, footprint.YMin, footprint.YMax, c.Record, c.Position, c.Position.Y, yaw) is { } t
                && t < bestT && !Unseen(c.Id, c.Position) && !player.Obscured(ray, t))
            {
                (hit, bestT) = ((c, t), t);
            }
        }

        return hit;
    }

    /// <summary>
    /// The pointer over a cage (<c>FUN_1407fc6e0</c>'s cage branch, <b>Verified</b>): <c>use</c> while the selected character nearest it carries
    /// someone (not when the hover reached its occupant first), else the cage's own (UseableStuff slot 130 <c>FUN_1405476c0</c>, <b>Verified</b>):
    /// <c>use</c> for the player's cage, else <c>lockpick</c> while locked and <c>door_escape</c> when not.
    /// </summary>
    internal string CagePointer(CageSpot cage, bool occupantFirst)
    {
        var lead = player.Selected().MinBy(c => Vector3.DistanceSquared(c.Position, cage.Position));
        if (!occupantFirst && lead is { Carrying.IsNone: false }) return "use";
        if (cage.Owner == player.Viewer.Faction) return "use";

        return cage.Locked ? "lockpick" : "door_escape";
    }

    /// <summary>
    /// The verbs of a cage (the original's cage rows, <c>FUN_1407a6bc0</c>, <b>Verified</b>). Another faction's: locked, Pick Lock (76), Use Tools
    /// (285), Use Strength (286); unlocked, Put in (108) when a selected character carries someone, else Get in (107), or Set Free (110) when
    /// occupied. The player's own: Unlock (78) or Lock (77) by its lock, then Put in when empty and a selected character carries someone, Set Free
    /// when occupied (the release unlocks it). A carried animal gets no Put in, and its carrier no Get in (<see cref="CageCarriers"/>); on the
    /// player's own empty cage its carrier's Lock or Unlock puts it in (<see cref="Simulation.Locks.DoorLockOrder"/>), on another faction's open one
    /// the click itself (<see cref="CageClick"/>).
    /// </summary>
    /// <param name="clicked">The verbs give the orders of a quick right click (<see cref="Simulation.Player.OrderCommand.Clicked"/>).</param>
    internal List<(string Caption, Action Give)> CageVerbs(CageSpot cage, bool clicked = false)
    {
        var verbs = new List<(string, Action)>();
        var selection = player.SelectedIds();
        if (selection.Count == 0) return verbs;

        bool occupied = !cage.Occupant.IsNone;
        if (cage.Owner == player.Viewer.Faction) OwnCageVerbs(verbs, cage, occupied, clicked);
        else OtherCageVerbs(verbs, cage, occupied, selection, clicked);

        // Cages without occupant selection have no prisoner menu, so show the multiplayer pick-up options here.
        if (occupied && !cage.OccupantSelection
            && player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == cage.Occupant) is { } prisoner)
        {
            var menu = player.ContextMenuWindow;
            if (prisoner.Prison is { Locked: false } && menu.OfferPickUpVerb(prisoner) is { } offer) verbs.Add(offer);
            if (menu.CanAdminPickUp(prisoner)) verbs.Add(menu.AdminPickUpVerb(prisoner));
        }

        return verbs;
    }

    /// <summary>
    /// The player's own cage: Unlock or Lock (a walk and 3.3 s of work, <see cref="DoorLockOrder"/>), then Put in when empty and carrying, Set Free
    /// when occupied.
    /// </summary>
    void OwnCageVerbs(List<(string, Action)> verbs, CageSpot cage, bool occupied, bool clicked)
    {
        bool locking = !cage.Locked;
        verbs.Add((locking ? "Lock" : "Unlock",
            () => player.Say(new DoorLockOrder([], cage.Id, locking) { Tick = player.Session.CommandTick, Clicked = clicked })));

        if (occupied)
        {
            SetFreeVerb(verbs, cage);
            return;
        }

        var carriers = CageCarriers();
        if (carriers.Length > 0) verbs.Add(("Put in", () => PutIn(cage, carriers, clicked)));
    }

    /// <summary>
    /// Another faction's cage: locked, Pick Lock, Use Tools and Use Strength; unlocked, Put in or Get in when empty, Set Free when occupied.
    /// </summary>
    void OtherCageVerbs(List<(string, Action)> verbs, CageSpot cage, bool occupied, IReadOnlyList<CharacterId> selection, bool clicked)
    {
        if (cage.Locked)
        {
            verbs.Add((player.ContextMenuWindow.PickLockCaption(cage.Position, cage.Level, !occupied),
                () => player.Say(new PickLockOrder(selection, cage.Occupant)
                {
                    Cage = occupied ? null : cage.Id,
                    Tick = player.Session.CommandTick,
                    Clicked = clicked,
                })));
            verbs.Add(("Use Tools", () => player.Say(new ForceLockOrder([], cage.Id, LockForce.Tools) { Tick = player.Session.CommandTick })));
            verbs.Add(("Use Strength", () => player.Say(new ForceLockOrder([], cage.Id, LockForce.Strength) { Tick = player.Session.CommandTick })));
            return;
        }

        if (occupied)
        {
            SetFreeVerb(verbs, cage);
            return;
        }

        var carriers = CageCarriers();
        if (carriers.Length > 0)
            verbs.Add(("Put in", () => PutIn(cage, carriers, clicked)));
        else if (Carriers().Length == 0)
        {
            verbs.Add(("Get in", () => player.Say(new GetInCageOrder([], cage.Id) { Tick = player.Session.CommandTick, Clicked = clicked })));
        }
    }

    /// <summary>
    /// Set Free (110), not for a prisoner who is dead, out or carried (TARGET_IS_CONSCIOUS, the simulation refuses it with nothing said).
    /// </summary>
    void SetFreeVerb(List<(string, Action)> verbs, CageSpot cage)
    {
        var prisoner = player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == cage.Occupant);
        if (prisoner is null || prisoner.Conscious)
            verbs.Add(("Set Free", () => player.Say(new SetFreeOrder([], cage.Occupant) { Tick = player.Session.CommandTick })));
    }

    /// <summary>
    /// A right press on a cage (true, with a selection): its menu opens at once, whoever owns it and whether it is occupied, unless Shift is held
    /// (<c>FUN_140800250</c>, <b>Verified</b>); with Shift, released quickly, its quick order (<see cref="QuickCageOrder"/>), held, its menu. A cage
    /// whose menu has no row (another faction's open one, for a character carrying an animal) opens none and takes the quick order, and the click
    /// is the cage's even when that is none: it never walks to the ground behind it (<c>FUN_1407fc6e0</c>, <b>Verified</b>; #3408). An occupied cage
    /// with occupant selection is pointed at as its occupant instead (<see cref="WorldPicking.PickWhereAt"/>).
    /// </summary>
    internal bool CageClick(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickCageAt(p)?.Cage is not { } cage) return false;

        if (!player.InventoryWindows.PressShift && CageMenu(cage, p) is { } now)
        {
            player.ContextMenuWindow.OpenMenu = now;
            return true;
        }

        var quick = QuickCageOrder(cage);
        if (!player.ContextMenuWindow.ContextPressOn(p, at => CageMenu(cage, at), quick)) quick?.Invoke();
        return true;
    }

    /// <summary>
    /// The quick order of an empty cage, whoever owns it: Put in (108) while a selected character carries someone, an animal too and into a locked
    /// cage too (<c>FUN_1407fc6e0</c> tests neither, and <c>FUN_1407f9e20</c> turns a carrier's order on a cage into 108, <b>Verified</b>), else the
    /// first of the cage's verbs that is not the own cage's Lock or Unlock. Null for an occupied cage.
    /// </summary>
    Action? QuickCageOrder(CageSpot cage)
    {
        if (!cage.Occupant.IsNone) return null;
        if (Carriers() is { Length: > 0 } carriers) return () => PutIn(cage, carriers, clicked: true);

        return CageVerbs(cage, clicked: true).FirstOrDefault(v => v.Caption is not ("Lock" or "Unlock")).Give;
    }

    /// <summary>
    /// <paramref name="carriers"/> put the ones they carry in <paramref name="cage"/>.
    /// </summary>
    void PutIn(CageSpot cage, CharacterId[] carriers, bool clicked) =>
        player.Say(new Simulation.Crime.PutInCageOrder(carriers) { Cage = cage.Id, Tick = player.Session.CommandTick, Clicked = clicked });

    /// <summary>
    /// The cage's menu: its verbs, and for one the player built its site's (Repair 95, Dismantle 96, sorted in by order number as the original's
    /// building rows, so the own cage reads Unlock, Dismantle, Put in; #1089) and the code mods' job offers; any other cage gets the code mods'
    /// furniture rows (<see cref="UiMenuTargetKind.Furniture"/>) after its own.
    /// </summary>
    internal ContextMenuWindow.ContextMenu? CageMenu(CageSpot cage, Vector2 at)
    {
        var verbs = CageVerbs(cage);
        if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == cage.Id) is not { } site)
        {
            var target = new UiMenuTarget(UiMenuTargetKind.Furniture, Loc.Tr("Cage"), cage.Position) { Id = cage.Id, Record = cage.Record };
            verbs.AddRange(player.ModTargetVerbs(target));
            return player.ContextMenuWindow.Menu(Loc.Tr("Cage"), at, verbs);
        }

        verbs.AddRange(player.Build.SiteVerbs(site));
        return player.ContextMenuWindow.Menu(Loc.Tr("Cage"), at, verbs, player.Build.OfferedJobs(site));
    }

    #endregion

    #region Containers

    // Containers of a building's interior (docs/game/locks.md "Containers"): a right click on one sends the nearest selected character to open it
    // (pointer <c>search</c>); its inventory then shows in the storage window the research bench uses (<c>ProductionWindows</c>), beside the
    // character's.
    /// <summary>
    /// Whether a place is above the floor shown in a building the player is in, where nothing is drawn (the host sets it; null: never).
    /// </summary>
    public Func<Vector3, bool>? AboveViewedFloor { get; set; }

    /// <summary>
    /// <see cref="AboveViewedFloor"/> for an object whose floor is known when given (the host sets it; null: never).
    /// </summary>
    public Func<Vector3, int?, bool>? FloorAboveViewed { get; set; }

    /// <summary>
    /// Whether a layout object of a building (placement key, floor number, outside flag) is not drawn: above the floor the building shows in the
    /// interior view, or inside while it shows its outside (the host sets it; null: never).
    /// </summary>
    public Func<string, int, bool, bool>? FloorHidden { get; set; }

    /// <summary>
    /// Whether a player building (by id) is carried by or stands on a carrier cut away from view this frame, as the object renderer leaves it out
    /// (the host sets it; null: never; docs/modding.md "Interior view and camera").
    /// </summary>
    public Func<string, bool>? CarrierSiteHidden { get; set; }

    /// <summary>
    /// Whether a player's building is above the viewed floor of a building in the interior view, so not drawn nor picked: one placed in or on another
    /// by the floor it stores (a ceiling lamp's is its room's, under the slab it hangs from), any other by where it stands; one on a carrier also
    /// while that carrier is cut away from view (<see cref="CarrierSiteHidden"/>).
    /// </summary>
    internal bool SiteAboveViewedFloor(Simulation.Construction.BuildingSnapshot site) =>
        CarrierSiteHidden?.Invoke(site.Id) == true
        || FloorAboveViewed?.Invoke(site.Position, site.Parent is not null ? site.Floor : null) == true;

    /// <summary>
    /// Whether a fixture of building <paramref name="building"/> at <paramref name="at"/> is not drawn, so not picked: above the viewed floor
    /// (<see cref="AboveViewedFloor"/>), or of a player building on a carrier cut away from view (<see cref="CarrierSiteHidden"/>: a player
    /// building's bed, container or cage has its id).
    /// </summary>
    bool Unseen(string building, Vector3 at) => CarrierSiteHidden?.Invoke(building) == true || AboveViewedFloor?.Invoke(at) == true;

    /// <summary>
    /// The container under <paramref name="pixel"/> (<see cref="PickContainerAt"/>).
    /// </summary>
    internal ContainerSpot? PickContainer(Vector2 pixel) => PickContainerAt(pixel)?.Container;

    /// <summary>
    /// The container under the pixel with the ray distance, when not hidden behind a wall: the nearest the ray meets on its record's collision (hull
    /// prism, then triangles), as a building is picked (docs/game/ui-input.md "Building picking and selection"); one without collision, or above the
    /// shown floor of the building the player is in, cannot be picked. The collision is read on workers; until then it is not picked.
    /// </summary>
    internal (ContainerSpot Container, float T)? PickContainerAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray || player.Build.Services?.Placement is not { } placement) return null;

        var containers = player.Session.CurrentSnapshot.Containers;
        (ContainerSpot, float)? hit = null;
        float bestT = float.MaxValue;

        foreach (var c in containers)
        {
            if (placement.Footprint(c.Record) is not { } footprint) continue;

            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, c.Yaw);
            var placed = footprint.Place(c.Position, yaw);
            if (player.Picking.BuildingRayT(ray, placed, footprint.YMin, footprint.YMax, c.Record, c.Position, c.Position.Y, yaw) is { } t
                && t < bestT && !Unseen(c.Id, c.Position) && !player.Obscured(ray, t))
            {
                (hit, bestT) = ((c, t), t);
            }
        }

        return hit;
    }

    /// <summary>
    /// A right press on a container (true, with a selection): released quickly, the open order, where Alt picks another faction's locked one (the sim
    /// gives the hint without it), or at a town's unlocked research bench the bench's own order (87, slot <c>0x418</c> <c>FUN_1402adde0</c>); held,
    /// its context menu (<see cref="ContextMenuWindow.ContainerVerbs"/>).
    /// </summary>
    internal bool ContainerClick(Vector2 p, bool alt)
    {
        if (player.SelectedIds().Count == 0 || PickContainer(p) is not { } container) return false;

        string name = player.Build.Services?.ShownName(container.Record) ?? container.Record;
        ContextMenuWindow.ContextMenu? ContainerMenu(Vector2 at) =>
            player.ContextMenuWindow.Menu(name, at, player.ContextMenuWindow.ContainerVerbs(container));

        void Quick()
        {
            if (!container.Locked && player.TownMachines.IsBench(container)) player.TownMachines.UseBench(container, clicked: true);
            else player.ContextMenuWindow.OpenContainer(container.Id, alt);
        }

        if (!player.ContextMenuWindow.ContextPressOn(p, ContainerMenu, Quick)) Quick();

        return true;
    }

    /// <summary>
    /// The pointer over a container (docs/game/ui-input.md "Building hover and click", StorageBuilding slot 130 <c>FUN_1405476c0</c>, shared by
    /// UseableStuff): <c>use</c> for the player's own, any other (an unowned one too) <c>lockpick</c> while locked and <c>scavenge</c> when not.
    /// </summary>
    internal string ContainerPointer(ContainerSpot container) =>
        container.Owner == player.Viewer.Faction ? "use" : container.Locked ? "lockpick" : "scavenge";

    #endregion

    #region Doors

    // Doors under the pointer (docs/game/ui-input.md "Building hover and click"): a quick right click sends the nearest selected character to open a
    // closed door or close an open one; another faction's locked door takes Alt to pick its lock (with Shift held, else its menu opens on the press).
    // Pointers: <c>door</c>, <c>lock</c> over the player's own locked door, <c>lockpick</c> over another faction's.
    /// <summary>
    /// How much of the way to the leaf a building's own collision may take before the door counts as hidden (the leaf sits in its building's wall).
    /// </summary>
    const float DoorPickSlack = 10;

    /// <summary>
    /// The door's collision triangles by its BUILDING record and index, in that building's frame with the leaf closed (the host sets it; null: no
    /// door is picked).
    /// </summary>
    public Func<string, int, IReadOnlyList<(Vector3[] Vertices, int[] Indices)>>? DoorShape { get; set; }

    /// <summary>
    /// The door whose leaf's collision the ray meets nearest, where the leaf has slid to, if any and not hidden behind another wall; locked or not
    /// (the original's pick hits a door's collision, group 5, docs/game/ui-input.md "Building picking and selection"). One without collision cannot
    /// be picked. A broken door counts when the viewer's faction may repair it (its own, or a permanent ally's or coalition mate's in multiplayer).
    /// </summary>
    internal (DoorPick Door, bool Locked)? PickDoor(Vector2 pixel) => PickDoorAt(pixel)?.Pick;

    /// <summary>
    /// <see cref="PickDoor"/> with the ray distance to the hit.
    /// </summary>
    internal ((DoorPick Door, bool Locked) Pick, float T)? PickDoorAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray || DoorShape is not { } shapeOf) return null;

        var snapshot = player.Session.CurrentSnapshot;
        ((DoorPick, bool), float)? best = null;
        float bestT = float.MaxValue;

        foreach (var door in snapshot.DoorPicks)
        {
            // A door missing from the published table is closed and unlocked. The leaf is where it has slid to (linear in the open amount: exact at
            // closed and open).
            var state = snapshot.Doors.GetValueOrDefault((door.Building, door.Door));
            if (state.Broken && !DiplomacySection.CanRepair(snapshot, door.Owner)) continue;

            var mesh = shapeOf(door.HostRecord, door.Door);
            if (mesh.Count == 0) continue;

            var at = door.Origin + door.Slide * state.Open;
            var turn = door.Rotation ?? Quaternion.CreateFromAxisAngle(Vector3.UnitY, door.Yaw);

            if (player.GroundItemPicks.RayNears(ray, mesh, at, turn) && WorldPicking.RayMesh(ray, mesh, at, turn) is { } t && t < bestT
                && !player.Obscured(ray, t - DoorPickSlack))
            {
                (best, bestT) = (((door, state.Locked), t), t);
            }
        }

        return best;
    }

    /// <summary>
    /// Whether the door is broken (its progress ran out, <see cref="Meitou.Simulation.Locks.Fixture.DoorBroken"/>): the player's own takes the repair
    /// order (95).
    /// </summary>
    internal bool DoorBroken(DoorPick door) => player.Session.CurrentSnapshot.Doors.GetValueOrDefault((door.Building, door.Door)).Broken;

    /// <summary>
    /// Whether the door is damaged: below its whole progress and not broken (<see cref="Meitou.Simulation.Locks.DoorView.Damaged"/>, a bash blow
    /// short of breaking it); the player's own takes Repair (95) before its other verbs.
    /// </summary>
    internal bool DoorDamaged(DoorPick door) => player.Session.CurrentSnapshot.Doors.GetValueOrDefault((door.Building, door.Door)).Damaged;

    /// <summary>
    /// A broken or damaged door's Repair (95): the selection repairs it; with Shift it also takes the Engineer job (125, the job of 95), as a site's
    /// Repair.
    /// </summary>
    internal void RepairDoor(DoorPick door)
    {
        long tick = player.Session.CommandTick;
        player.Say(new Simulation.Construction.BuildOrder([], door.Id) { Tick = tick });
        if (!player.SlowModifier) return;

        var job = new Simulation.Production.AddJob(player.SelectedIds(), Data.Gameplay.Ai.TaskType.Repair, door.Id) { Tick = tick };
        player.Say(job);
    }

    /// <summary>
    /// The pointer over a door: <c>spanner</c> for a broken one (<c>FUN_1407fc6e0</c>), <c>lock</c> for the player's own locked one, <c>lockpick</c>
    /// for another faction's, else <c>door</c>, also for a locked one that lets the viewer through (<see cref="DoorLetsIn"/>, engine).
    /// </summary>
    internal string DoorPointer((DoorPick Door, bool Locked) pick) =>
        DoorBroken(pick.Door) ? "spanner" : !pick.Locked || DoorLetsIn(pick.Door) ? "door" : pick.Door.Owner == player.Viewer.Faction ? "lock" : "lockpick";

    /// <summary>
    /// Whether <paramref name="door"/> is another faction's locked door whose owner lets the viewer's faction in: the entry tier Ally or Coalition
    /// (<see cref="Meitou.Simulation.Locks.DoorView.Entry"/>; the simulation's rule is <c>PlayerRoster.MayPassDoor</c>).
    /// </summary>
    internal bool DoorLetsIn(DoorPick door)
    {
        var snapshot = player.Session.CurrentSnapshot;
        return door.Owner != player.Viewer.Faction
            && snapshot.Doors.GetValueOrDefault((door.Building, door.Door)).Entry is (AccessTier.Ally or AccessTier.Coalition) and { } tier
            && DiplomacySection.AllowsAccess(snapshot, tier, door.Owner);
    }

    /// <summary>
    /// A right press on a door (true, with a selection): another faction's locked door opens its context menu
    /// (<see cref="ContextMenuWindow.DoorVerbs"/>) at once unless Shift is held (<c>FUN_140800250</c>, <b>Verified</b>) or it lets the viewer in
    /// (<see cref="DoorLetsIn"/>, engine); any other door, released
    /// quickly, gives the door order, where Alt picks another faction's locked lock, held, the menu (titled "Door": the door's own name is not
    /// published, engine choice).
    /// </summary>
    internal bool DoorClick(Vector2 p, bool alt)
    {
        if (player.SelectedIds().Count == 0 || PickDoor(p) is not { } pick) return false;

        if (!player.InventoryWindows.PressShift && pick.Locked && !DoorBroken(pick.Door) && pick.Door.Owner != player.Viewer.Faction
            && !DoorLetsIn(pick.Door) && player.ContextMenuWindow.Menu(Loc.Tr("Door"), p, player.ContextMenuWindow.DoorVerbs(pick)) is { } now)
        {
            player.ContextMenuWindow.OpenMenu = now;
            return true;
        }

        // The door's quick order is appended to the queue, Shift or not (FUN_1407fc6e0 gives it through FUN_1407f9e20 with the keep flag set,
        // Verified by disassembly); the broken door's Repair clears it.
        void Quick()
        {
            if (DoorBroken(pick.Door)) RepairDoor(pick.Door);
            else player.Say(new DoorOrder([], pick.Door.Id, alt) { Tick = player.Session.CommandTick, Clicked = true, Queued = true });
        }

        ContextMenuWindow.ContextMenu? DoorMenu(Vector2 at) =>
            player.ContextMenuWindow.Menu(Loc.Tr("Door"), at, player.ContextMenuWindow.DoorVerbs(pick));

        if (!player.ContextMenuWindow.ContextPressOn(p, DoorMenu, Quick))
            Quick();

        return true;
    }

    #endregion

    #region Training dummies

    // A town's training dummies (docs/game/ui-input.md "Context menu verbs": UseableStuff function 7 gives 97 USE_TRAINING_DUMMY whoever owns it):
    // with characters selected the pointer over one is <c>use</c>; a quick right click has them train there (OperateOrder), with Shift it becomes the
    // Training job; held, the menu offers "Training". A player's own dummy is a build site and goes through the site verbs instead.
    /// <summary>
    /// A right press on a dummy waiting for its release or the hold time: the dummy, where it was and when (Stopwatch).
    /// </summary>
    (TrainingSpot Dummy, Vector2 At, long Since)? _dummyPending;

    /// <summary>
    /// The dummy under the pixel with the ray distance, picked as a bed is (<see cref="PickBedAt"/>): on its record's collision, else its middle
    /// projected within <see cref="BedPickPixels"/>.
    /// </summary>
    internal (TrainingSpot Dummy, float T)? PickDummyAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray) return null;

        (TrainingSpot, float)? hit = null, near = null;
        float bestT = float.MaxValue, bestPixels = BedPickPixels;

        foreach (var d in player.Session.CurrentSnapshot.Dummies)
        {
            if (player.Build.Services?.Placement.Footprint(d.Record) is { } footprint)
            {
                var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, d.Yaw);
                var placed = footprint.Place(d.Position, yaw);
                if (player.Picking.BuildingRayT(ray, placed, footprint.YMin, footprint.YMax, d.Record, d.Position, d.Position.Y, yaw) is { } t
                    && t < bestT && AboveViewedFloor?.Invoke(d.Position) != true && !player.Obscured(ray, t))
                {
                    (hit, bestT) = ((d, t), t);
                }

                continue;
            }

            var middle = d.Position + new Vector3(0, 1, 0);
            if (player.Project(middle) is not { } at) continue;

            float gap = Vector2.Distance(at, pixel), distance = Vector3.Distance(ray.Origin, middle);
            if (gap < bestPixels && AboveViewedFloor?.Invoke(d.Position) != true && !player.Hidden(ray, distance))
                (near, bestPixels) = ((d, distance), gap);
        }

        return hit ?? near;
    }

    /// <summary>
    /// A right press on a dummy with characters selected: released before the hold time it trains, held longer it opens the menu (true: taken).
    /// </summary>
    internal bool DummyPress(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickDummyAt(p) is not { } dummy) return false;

        _dummyPending = (dummy.Dummy, p, System.Diagnostics.Stopwatch.GetTimestamp());
        return true;
    }

    /// <summary>
    /// The selection trains on <paramref name="dummy"/> (with Shift as the training job).
    /// </summary>
    void Train(TrainingSpot dummy, bool clicked = false) => player.Say(player.SlowModifier
        ? new AddJob(player.SelectedIds(), TaskType.UseTrainingDummy, dummy.Id) { Tick = player.Session.CommandTick }
        : new OperateOrder(player.SelectedIds(), dummy.Id) { Tick = player.Session.CommandTick, Clicked = clicked });

    /// <summary>
    /// The right button let go: a press on a dummy released before the menu opened.
    /// </summary>
    internal void DummyRelease()
    {
        if (_dummyPending is not { } pending) return;

        _dummyPending = null;
        if (player.SelectedIds().Count > 0) Train(pending.Dummy, clicked: true);
    }

    /// <summary>
    /// Once a frame: a dummy press held long enough opens its menu. When <paramref name="now"/> is true, opens any pending dummy menu immediately.
    /// </summary>
    internal void UpdateDummy(bool now = false)
    {
        if (_dummyPending is not { } pending
            || !now && System.Diagnostics.Stopwatch.GetElapsedTime(pending.Since).TotalSeconds < ContextMenuWindow.ContextHoldSeconds)
        {
            return;
        }

        _dummyPending = null;
        if (player.SelectedIds().Count == 0) return;

        player.ContextMenuWindow.OpenMenu = new(player.Build.Services?.ShownName(pending.Dummy.Record) ?? pending.Dummy.Record, pending.At,
            [("Training", () => Train(pending.Dummy))]);
    }

    #endregion

    #region Town turrets

    // A town's turrets (docs/game/ui-input.md "Context menu verbs": a TurretBuilding gives 146 USE_TURRET whoever owns it): with characters selected
    // the pointer over one is <c>use</c>; a quick right click mans it (UseTurretOrder), with Shift it becomes the Turret guard job; held, the menu
    // offers "Man Turret". A player's own turret is a build site and goes through the site verbs instead.
    /// <summary>
    /// The nearest town turret under the pixel, before the ground: its placement key, BUILDING record and ray distance, picked on its collision as a
    /// level building is (<see cref="BuildingSelection.PickBuildingAt"/>).
    /// </summary>
    internal (string Key, string Record, float T)? PickTownTurretAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray || player.Build.Services is not { } host) return null;

        float bestT = player.Picking.PickReach(ray.Origin, ray.Direction).Reach;
        (string, string, float)? best = null;
        foreach (var candidate in host.Placement.StaticAlong(ray.Origin, ray.Direction, bestT))
        {
            var b = candidate.Placement;
            if (candidate.Plot || player.LevelEditorPanel.Services?.IsCleared(b.Key) == true) continue;

            float y = b.WorldY ?? player.Ground(b.Position.X, b.Position.Z) + b.Position.Y;
            var hull = candidate.Footprint.Place(b.Position, b.Rotation);
            var hit = player.Picking.BuildingRayT(ray, hull, candidate.Footprint.YMin, candidate.Footprint.YMax, b.BuildingId, b.Position, y,
                b.Rotation);
            if (hit is not { } t || t >= bestT || player.Obscured(ray, t) || host.WorldInfo(b) is not { Turret: true, Destroyed: false }) continue;

            (best, bestT) = ((b.Key, b.BuildingId, t), t);
        }

        return best;
    }

    /// <summary>
    /// A right press on a town turret with characters selected: released before the hold time it mans it, held longer it opens the menu (true:
    /// taken).
    /// </summary>
    internal bool TownTurretPress(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickTownTurretAt(p) is not { } turret) return false;

        string site = ProductionSystem.TownWorkPrefix + turret.Key;
        string title = player.Build.Services?.ShownName(turret.Record) ?? turret.Record;
        ContextMenuWindow.ContextMenu? TurretMenu(Vector2 at) => player.ContextMenuWindow.Menu(title, at, [("Man Turret", () => ManTurret(site))]);

        if (!player.ContextMenuWindow.ContextPressOn(p, TurretMenu, () => ManTurret(site, clicked: true))) ManTurret(site, clicked: true);
        return true;
    }

    /// <summary>
    /// The selection mans the town turret <paramref name="site"/> (with Shift as the Turret guard job).
    /// </summary>
    void ManTurret(string site, bool clicked = false) => player.Say(player.SlowModifier
        ? new AddJob(player.SelectedIds(), TaskType.UseTurret, site) { Tick = player.Session.CommandTick }
        : new UseTurretOrder(player.SelectedIds(), site) { Tick = player.Session.CommandTick, Clicked = clicked });

    #endregion

    #region Seats

    /// <summary>
    /// How near the pointer the projected middle of a seat without a footprint must be, in pixels (an engine choice).
    /// </summary>
    const float SeatPickPixels = 30;

    /// <summary>
    /// A right press on a seat waiting for its release or the hold time: the seat, where it was and when (Stopwatch).
    /// </summary>
    (SeatSpot Seat, Vector2 At, long Since)? _seatPending;

    /// <summary>
    /// The seat under <paramref name="pixel"/> (<see cref="PickSeatAt"/>).
    /// </summary>
    internal SeatSpot? PickSeat(Vector2 pixel) => PickSeatAt(pixel)?.Seat;

    /// <summary>
    /// The seat under the pixel with the ray distance, when not hidden behind a wall nor above the viewed floor of the building the player is in
    /// (<see cref="AboveViewedFloor"/>): the nearest the ray meets on its record's collision (hull prism, then triangles), as a building is picked;
    /// else the seat without a footprint whose middle (half a unit above its spot) projects nearest the pixel within <see cref="SeatPickPixels"/>.
    /// Until its collision is read (on workers) the magnet stands in.
    /// </summary>
    internal (SeatSpot Seat, float T)? PickSeatAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray) return null;

        (SeatSpot, float)? hit = null, near = null;
        float bestT = float.MaxValue, bestPixels = SeatPickPixels;

        foreach (var b in player.Session.CurrentSnapshot.Seats)
        {
            if (player.Build.Services?.Placement.Footprint(b.Record) is { } footprint)
            {
                var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, b.PlacementYaw);
                var placed = footprint.Place(b.Position, yaw);
                if (player.Picking.BuildingRayT(ray, placed, footprint.YMin, footprint.YMax, b.Record, b.Position, b.Position.Y, yaw) is { } t
                    && t < bestT && AboveViewedFloor?.Invoke(b.Position) != true && !player.Obscured(ray, t))
                {
                    (hit, bestT) = ((b, t), t);
                }

                continue;
            }

            // An invisible sitting node has no player-selectable shape; only visible seats get the pending-collision magnet.
            if (player.Build.Services?.Parts(b.Record).Count == 0) continue;

            var middle = b.Position + new Vector3(0, 0.5f, 0);
            if (player.Project(middle) is not { } at) continue;

            float d = Vector2.Distance(at, pixel), distance = Vector3.Distance(ray.Origin, middle);
            if (d < bestPixels && AboveViewedFloor?.Invoke(b.Position) != true && !player.Hidden(ray, distance))
                (near, bestPixels) = ((b, distance), d);
        }

        return hit ?? near;
    }

    /// <summary>
    /// A right press on a seat with characters selected: released before the hold time it gives the quick order, held longer it opens the menu (true:
    /// taken).
    /// </summary>
    internal bool SeatPress(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickSeat(p) is not { } seat) return false;

        _seatPending = (seat, p, System.Diagnostics.Stopwatch.GetTimestamp());
        return true;
    }

    /// <summary>
    /// The selection uses <paramref name="seat"/> (with Shift as the operating job).
    /// </summary>
    void SitOn(SeatSpot seat, bool clicked = false) => player.Say(player.SlowModifier
        ? (SimCommand)new AddJob(player.SelectedIds(), TaskType.OperateMachinery, seat.Id) { Tick = player.Session.CommandTick }
        : new OperateOrder(player.SelectedIds(), seat.Id) { Tick = player.Session.CommandTick, Clicked = clicked });

    /// <summary>
    /// The right button let go: a press on a seat released before the menu opened gives the quick order.
    /// </summary>
    internal void SeatRelease()
    {
        if (_seatPending is not { } pending) return;

        _seatPending = null;
        SitOn(pending.Seat, clicked: true);
    }

    /// <summary>
    /// Once a frame: a press on a seat held past the hold time opens its menu (Use). When <paramref name="now"/> is true, opens any pending seat
    /// menu immediately.
    /// </summary>
    internal void UpdateSeat(bool now = false)
    {
        if (_seatPending is not { } pending
            || !now && System.Diagnostics.Stopwatch.GetElapsedTime(pending.Since).TotalSeconds < ContextMenuWindow.ContextHoldSeconds)
        {
            return;
        }

        _seatPending = null;
        if (player.SelectedIds().Count == 0) return;

        var seat = pending.Seat;
        string name = player.Build.Services?.ShownName(seat.Record) ?? seat.Record;
        player.ContextMenuWindow.OpenMenu = new(name, pending.At, [("Use", () => SitOn(seat))]);
    }

    #endregion

    #region Rocks

    // Mining rocks by hand (docs/simulation.md "Production", natural sites): a right click on a resource rock with characters selected has them
    // operate it, with Shift it becomes a job (Operating machine). A left click selects it; its machine window holds the mined ore, taken out by
    // hand; the held menu's Loot opens that window beside the character's inventory (#1715). Rocks are the foliage system's (Rocks); a rock is hit by its mesh's triangles, as drawn (engine choice: the original picks the rock
    // building's collision; without the mesh, a sphere of its radius).
    /// <summary>
    /// A right press on a rock waiting for its release or the hold time: the rock, where it was and when (Stopwatch).
    /// </summary>
    (ResourceNode Rock, Vector2 At, long Since)? _rockPending;

    /// <summary>
    /// How far (X/Z) from the ground under the cursor a rock is looked for: a rock in front of the cursor's ground point is still hit.
    /// </summary>
    const float RockSearch = 200;

    /// <summary>
    /// The world's resource rocks (null: none, e.g. headless or before the world is loaded).
    /// </summary>
    public Func<IResourceNodes?>? Rocks { get; set; }

    /// <summary>
    /// The nearest rock the pixel's ray meets before the ground.
    /// </summary>
    internal ResourceNode? PickRock(Vector2 pixel) => PickRockAt(pixel)?.Rock;

    /// <summary>
    /// The nearest rock the pixel's ray meets before the ground, with the ray distance.
    /// </summary>
    internal (ResourceNode Rock, float T)? PickRockAt(Vector2 pixel)
    {
        if (Rocks?.Invoke() is not { } rocks || player.Ray(pixel) is not { } ray
            || player.Picking.GroundHit(ray.Origin, ray.Direction) is not { } ground)
        {
            return null;
        }

        float bestT = Vector3.Distance(ray.Origin, ground) + 1;
        ResourceNode? best = null;

        foreach (var rock in rocks.Near(0, ground.X, ground.Z, RockSearch))
        {
            // Only a rock characters can operate is picked (ResourceNode.Operable: every known rock is a mine).
            if (rock.Record.Length == 0 || !rock.Operable) continue;
            if (rock.RayHit(ray.Origin, ray.Direction) is { } t && t < bestT) (bestT, best) = (t, rock);
        }

        return best is { } found ? (found, bestT) : null;
    }

    /// <summary>
    /// The site id for <paramref name="rock"/>: the existing zone-saved building's id when one already stands at the same spot (an original Kenshi
    /// save's foliage building), else the natural rock id.
    /// </summary>
    string RockSiteId(ResourceNode rock)
    {
        foreach (var site in player.Session.CurrentSnapshot.Buildings)
        {
            if (site.Complete && !site.Destroyed
                && ProductionSystem.MatchesRock(rock.Record, rock.Position, site.Record, site.Position))
                return site.Id;
        }
        return ProductionSystem.NaturalId(rock.Record, rock.Position);
    }

    /// <summary>
    /// A rock as a selected building: its site is the canonical rock site, so the machine window shows its output once it has been mined.
    /// </summary>
    internal BuildingSelection.SelectedBuilding RockBuilding(ResourceNode rock)
    {
        string site = RockSiteId(rock);
        return new(player.Build.Services?.ShownName(rock.Record) ?? rock.Record, null, null, null, site,
            site, rock.Position, null, Record: rock.Record);
    }

    /// <summary>
    /// <paramref name="selection"/> mines <paramref name="rock"/>: an operate order, or with <paramref name="asJob"/> the operating job.
    /// </summary>
    void MineRock(IReadOnlyList<CharacterId> selection, ResourceNode rock, bool asJob, bool clicked = false)
    {
        string site = RockSiteId(rock);
        if (asJob)
            player.Say(new AddJob(selection, TaskType.OperateMachinery, site) { Tick = player.Session.CommandTick });
        else player.Say(new OperateOrder(selection, site) { Tick = player.Session.CommandTick, Clicked = clicked });
    }

    /// <summary>
    /// A right press on a rock with characters selected: released before the menu opens it mines (with Shift as a job), held longer it opens the menu
    /// (Mine, Add to jobs, Loot once mined) as a site's does (true: taken).
    /// </summary>
    internal bool RockPress(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickRock(p) is not { } rock) return false;

        _rockPending = (rock, p, System.Diagnostics.Stopwatch.GetTimestamp());
        return true;
    }

    /// <summary>
    /// The right button let go: a press on a rock released before the menu opened mines it.
    /// </summary>
    internal void RockRelease()
    {
        if (_rockPending is not { } pending) return;

        _rockPending = null;
        if (player.SelectedIds() is { Count: > 0 } selection) MineRock(selection, pending.Rock, player.SlowModifier, clicked: true);
    }

    /// <summary>
    /// Once a frame: a rock press held long enough opens its menu. When <paramref name="now"/> is true, opens any pending rock menu immediately.
    /// </summary>
    internal void UpdateRock(bool now = false)
    {
        if (_rockPending is not { } pending
            || !now && System.Diagnostics.Stopwatch.GetElapsedTime(pending.Since).TotalSeconds < ContextMenuWindow.ContextHoldSeconds)
        {
            return;
        }

        _rockPending = null;
        if (player.SelectedIds() is not { Count: > 0 } selection) return;

        string name = player.Build.Services?.ShownName(pending.Rock.Record) ?? pending.Rock.Record;
        player.ContextMenuWindow.OpenMenu = new(name, pending.At, RockVerbs(selection, pending.Rock));
    }

    /// <summary>
    /// A rock's menu: Mine and Add to jobs, then Loot (26) once its machine exists. The original adds 26 to every building with an inventory
    /// (<c>FUN_1407a6bc0</c>) and labels it Loot on a building no player faction owns (<c>FUN_14079b2d0</c>, <b>Verified</b>); a rock is owned by none.
    /// </summary>
    List<(string Caption, Action Give)> RockVerbs(IReadOnlyList<CharacterId> selection, ResourceNode rock)
    {
        var verbs = new List<(string, Action)>
        {
            ("Mine", () => MineRock(selection, rock, false)),
            ("Add to jobs", () => MineRock(selection, rock, true)),
        };
        string site = RockSiteId(rock);
        if (player.Production.Machine(site) is not null) verbs.Add(("Loot", () => LootRock(site, rock)));
        return verbs;
    }

    /// <summary>
    /// A character walks to the rock's walk point on its side (a large rock's position lies inside its pile, where no path leads,
    /// <c>ProductionSystem.MachineGoal</c>), and the rock's machine window then opens beside the character's inventory, the rock selected as its
    /// building.
    /// </summary>
    void LootRock(string site, ResourceNode rock) => player.Build.OpenMachineWindow(site, RockBuilding(rock));

    #endregion
}