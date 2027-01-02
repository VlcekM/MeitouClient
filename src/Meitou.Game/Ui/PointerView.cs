using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation;
using Meitou.Simulation.Locks;

namespace Meitou.Game.Ui;

/// <summary>
/// The mouse pointer and the hover outline: what the right button would do under the cursor, drawn last in the frame.
/// </summary>
sealed class PointerView(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Whether the mouse was over a MyGUI control in the last arranged UI (ArrangeUi), so the pointer needs no arrange of its own.
    /// </summary>
    internal bool PointerOverMyGui;

    /// <summary>
    /// Whether that control is one a click acts on (an enabled button, or a control with an action: as UiClickables takes them), for the enhanced
    /// Hardware mouse's hand.
    /// </summary>
    internal bool PointerOverButton;

    /// <summary>
    /// Whether the camera is actively rotating under a locked mouse orbit: pauses hover repicking and cursor icon changes until rotation ends.
    /// </summary>
    internal bool Orbiting;

    /// <summary>
    /// The pointer, the character it is over and the building (when no character), chosen again when the mouse or a modifier changed, every
    /// <see cref="CameraRepickSeconds"/> of real time while the camera moves, and every <see cref="RepickSeconds"/> while only the world moves (a
    /// pick walks every character, item and building near the ray: up to 1.7 ms on a large base).
    /// </summary>
    (long Tick, Vector2 Mouse, bool Ctrl, bool Alt, string Name, CharacterId? Target,
        (BuildingSelection.SelectedBuilding Building, float T)? Building) _pointer = (-1, default, false, false, "arrow", null, null);

    /// <summary>
    /// The ground item whose name shows under <see cref="_pointer"/>: picked by itself or kept by its label; null for anything else.
    /// </summary>
    int? _pointedItem;

    /// <summary>
    /// The view the pointer was last picked under.
    /// </summary>
    Matrix4x4 _pointerView;

    /// <summary>
    /// When (<see cref="Stopwatch.GetTimestamp"/>) the pointer was last picked.
    /// </summary>
    long _pointerStamp;

    /// <summary>
    /// The snapshot the pointer was last picked against, and the pointed character's talk and friendly facts then.
    /// </summary>
    WorldSnapshot? _pointerSnapshot;

    /// <summary>
    /// The pointed character's <see cref="CharacterSnapshot.CanTalk"/> when last picked.
    /// </summary>
    bool _pointerCanTalk;

    /// <summary>
    /// The pointed character's <see cref="CharacterSnapshot.RegardsLeadFriendly"/> when last picked.
    /// </summary>
    bool _pointerRegardsFriendly;

    /// <summary>
    /// The real seconds a pointer pick holds while only the world moves (3 ticks at 1x): game ticks would run out every frame at 5x.
    /// </summary>
    const double RepickSeconds = 0.1;

    /// <summary>
    /// The real seconds a pointer pick holds while the camera moves under a still mouse (engine choice): a camera following a walking squad moves
    /// every frame, and picking each of them cost 1.3 ms a frame at 5x on a large base.
    /// </summary>
    const double CameraRepickSeconds = 0.05;

    /// <summary>
    /// How far from the eye a hovered character or building is still outlined (engine choice; the pointer and the click reach farther).
    /// </summary>
    public const float OutlineReach = 2000;

    /// <summary>
    /// The hover outline of a character or building no order applies to.
    /// </summary>
    internal static readonly Vector4 WhiteOutline = new(0.95f, 0.93f, 0.85f, 0.85f);

    /// <summary>
    /// The hover outline of another faction's multi-member squad leader when an attack or knockout pointer applies (orange/amber, #2944).
    /// </summary>
    internal static readonly Vector4 LeaderOutline = new(1f, 0.58f, 0.08f, 1);

    /// <summary>
    /// Where the enhanced Hardware mouse puts the middle of the action pointer's left edge, from the mouse at 1080: just clear of the Windows arrow
    /// (engine choice).
    /// </summary>
    static readonly Vector2 BesideOffset = new(14, 14);

    /// <summary>
    /// The original's 32 pixels (x its UI scale) between the mouse and the chance label's bottom edge.
    /// </summary>
    const float PointerChanceRise = 32;

    #endregion

    #region Pointer and hover

    /// <summary>
    /// Whether the mouse is over any interface control (MyGUI or the native Meitou HUD and its floating panels).
    /// </summary>
    internal bool PointerOverUi => PointerOverMyGui || player.NativeMeitouHud && player.HudComposer!.Contains(player.Mouse);

    /// <summary>
    /// The mouse pointer (kenshi_pointers.xml) for what the right button would do under the cursor (docs/game/ui-input.md, pointers): the quick
    /// order's pointer (<see cref="PlayerInterface.QuickOrder"/>: talk, attk, med, lift, search), with Ctrl lift and with Alt search over a downed
    /// character; over the interface, while dragging or with no selection, the arrow.
    /// </summary>
    public string PointerName
    {
        get
        {
            var point = Point();
            if (point.Tick < 0 || point.Name != "arrow" || point.Target is not null || !_groundPointer
                || player.FaithfulScreens.Preferences?.AttackCursor != true || !player.AttackMoveHeld || player.OrderTakers().Count == 0)
                return point.Name;
            return player.Ray(player.Mouse) is { } ray && player.Picking.MoveHit(ray.Origin, ray.Direction) is not null ? "attk" : point.Name;
        }
    }

    /// <summary>Whether the cached pick is unobstructed ground with a selection.</summary>
    bool _groundPointer;

    /// <summary>
    /// The character under the cursor (within <see cref="OutlineReach"/> of the eye) for the hover outline and its colour: the one a right click
    /// would act on, in the colour of that order (attack red, or orange/amber for another faction's multi-member squad leader; treat green, talk gold,
    /// carry or loot blue), else any character under the cursor in white; null over the interface or nobody.
    /// </summary>
    public (CharacterId Id, Vector4 Colour)? HoverTarget =>
        Point() is { Target: { } id } p && CharacterWithinOutlineReach(id) is { } c ? (id, CharacterOutline(c, p.Name)) : null;

    /// <summary>
    /// The ground item under the cursor, or whose label is, which shows its name label (docs/game/ui-input.md "Ground item labels"); null over the
    /// interface or anything nearer.
    /// </summary>
    internal int? PointedItem => Point().Tick >= 0 ? _pointedItem : null;

    /// <summary>
    /// Character <paramref name="id"/> when it is within <see cref="OutlineReach"/> of the eye; null otherwise.
    /// </summary>
    CharacterSnapshot? CharacterWithinOutlineReach(CharacterId id)
    {
        if (player.Session.CharacterOf(id) is not { } c) return null;

        return Vector3.DistanceSquared(player.Eye, player.Where(c)) <= OutlineReach * OutlineReach ? c : null;
    }

    /// <summary>
    /// The building under the cursor within <see cref="OutlineReach"/> along the ray (no character or ground item there, as a left click picks it)
    /// for the building outline: its placement key, floor and the colour of what a right click on it would do, as <see cref="HoverTarget"/>'s; null
    /// over the interface or none, or one hovering does not outline (<see cref="BuildingSelection.HoverOutlines"/>: a town's wall, gate or plain
    /// building).
    /// </summary>
    public (string Key, float Floor, Vector4 Colour)? HoverBuilding
    {
        get
        {
            if (Point() is not { Building: { } b } p || b.T > OutlineReach) return null;

            var colour = PointerColour(p.Name);
            var selection = player.BuildingSelection;
            return selection.HoverOutlines(b.Building, colour) ? (b.Building.Instance, selection.OutlineFloor(b.Building), colour) : null;
        }
    }

    /// <summary>
    /// The outline colour for character <paramref name="c"/> under <paramref name="pointer"/>: orange/amber for a hostile multi-member squad
    /// leader under an attack or knockout pointer, else <see cref="PointerColour"/>.
    /// </summary>
    Vector4 CharacterOutline(CharacterSnapshot c, string pointer) =>
        (pointer == "attk" || pointer == "knockout" && Hostile(c)) && !player.IsViewers(c) && c.IsSquadLeader
            ? LeaderOutline
            : PointerColour(pointer);

    /// <summary>
    /// The outline colour for the order a pointer shows: attack red, treat green, talk gold, carry or loot blue, else white.
    /// </summary>
    static Vector4 PointerColour(string pointer) => pointer switch
    {
        "attk" or "knockout" => new Vector4(1f, 0.3f, 0.22f, 1),
        "med" => new Vector4(0.4f, 1f, 0.5f, 1),
        "talk" or "s_talk" => new Vector4(1f, 0.82f, 0.4f, 1),
        "lift" or "search" or "scavenge" => new Vector4(0.45f, 0.75f, 1f, 1),
        _ => WhiteOutline,
    };

    /// <summary>
    /// The pointer, its character and building: the map's hand while it pans, the green arrow while placing a map pin, the arrow over the interface
    /// and the windows, the build pointer, else the last pick while it holds, or a new one (a standing hostile shows attk with nobody selected).
    /// </summary>
    (long Tick, Vector2 Mouse, bool Ctrl, bool Alt, string Name, CharacterId? Target,
        (BuildingSelection.SelectedBuilding Building, float T)? Building) Point()
    {
        if (player.WorldMap.MapDrag is not null) return (-1, player.Mouse, player.CtrlHeld, player.AltHeld, "hand", null, null);   // the map's pan
        if (player.WorldMap.PlacingPinCursor && !player.ContextMenuWindow.ContextMenuOpen && !player.ModalOpen
            && !player.SettingsOpen && !player.TitleOpen)
            return (-1, player.Mouse, player.CtrlHeld, player.AltHeld, "green", null, null);
        if (player.UiVisible && PointerOverUi || player.UiCapturesPointer || player.ContextMenuWindow.ContextMenuOpen || player.ModalOpen
            || player.Dragging || player.SettingsOpen || player.TitleOpen)
            return (-1, player.Mouse, player.CtrlHeld, player.AltHeld, "arrow", null, null);
        if (Orbiting) return (-1, player.Mouse, player.CtrlHeld, player.AltHeld, _pointer.Name, null, null);
        if (player.Build.BuildPointer() is { } building) return (-1, player.Mouse, player.CtrlHeld, player.AltHeld, building, null, null);

        var snapshot = player.Session.CurrentSnapshot;
        if (PointerStillValid(snapshot)) return _pointer;

        player.Picking.BeginShared();
        try
        {
            return _pointer = Repick(snapshot);
        }
        finally
        {
            player.Picking.EndShared();
        }
    }

    /// <summary>
    /// A new pick of the pointer, its character and building, under one shared pick (<see cref="WorldPicking.BeginShared"/>).
    /// </summary>
    (long Tick, Vector2 Mouse, bool Ctrl, bool Alt, string Name, CharacterId? Target,
        (BuildingSelection.SelectedBuilding Building, float T)? Building) Repick(WorldSnapshot snapshot)
    {
        _pointedItem = null;
        _groundPointer = false;
        (string Name, CharacterId? Target) chosen = ChoosePointer();
        // The nearer of an item and a character ends the original's walk (FUN_140800250): a character behind the item gets no hover.
        if (chosen.Target is null && player.Picking.PickWhereAt(player.Mouse, _ => true) is { } body
            && !(_pointedItem is not null && player.GroundItemPicks.PickGroundItemAt(player.Mouse)?.T <= body.T))
        {
            (chosen.Target, _pointedItem) = (body.Id, null);
        }

        if (player.GroundItemPicks.KeptNameAt(player.Mouse, covered: chosen.Target is not null) is { } kept) _pointedItem = kept;

        player.Session.Pointed = chosen.Target ?? CharacterId.None;
        var pointed = chosen.Target is { } id ? player.Session.CharacterOf(id, snapshot) : null;
        _pointerSnapshot = snapshot;
        _pointerCanTalk = pointed?.CanTalk ?? false;
        _pointerRegardsFriendly = pointed?.RegardsLeadFriendly ?? false;
        _pointerView = player.ViewProjection;
        _pointerStamp = Stopwatch.GetTimestamp();
        // An item takes the hover from the building it lies on or in, as it takes the click (FUN_140800250).
        var hovered = chosen.Target is null && _pointedItem is null ? player.BuildingSelection.PickBuildingAt(player.Mouse) : null;
        return (snapshot.Tick, player.Mouse, player.CtrlHeld, player.AltHeld, chosen.Name, chosen.Target, hovered);
    }

    /// <summary>
    /// Whether the last pointer pick still holds, the mouse and modifiers unchanged: within <see cref="CameraRepickSeconds"/> when the view moved,
    /// else of the same tick (paused) or a later one within <see cref="RepickSeconds"/>, unless the pointed character's talk or friendly facts changed.
    /// </summary>
    bool PointerStillValid(WorldSnapshot snapshot)
    {
        long tick = snapshot.Tick;
        if (_pointer.Tick < 0 || tick < _pointer.Tick) return false;
        if (_pointer.Mouse != player.Mouse || _pointer.Ctrl != player.CtrlHeld || _pointer.Alt != player.AltHeld) return false;

        if (_pointer.Target is { } id && !ReferenceEquals(snapshot, _pointerSnapshot))
        {
            var pointed = player.Session.CharacterOf(id, snapshot);
            if ((pointed?.CanTalk ?? false) != _pointerCanTalk || (pointed?.RegardsLeadFriendly ?? false) != _pointerRegardsFriendly)
                return false;
        }

        double age = Stopwatch.GetElapsedTime(_pointerStamp).TotalSeconds;
        if (_pointerView != player.ViewProjection) return age < CameraRepickSeconds;

        return tick == _pointer.Tick || age < RepickSeconds;
    }

    /// <summary>
    /// The pointer with characters selected (<see cref="PickWithSelection"/>), else the quick order's or a player shop counter's under the mouse,
    /// else the arrow.
    /// </summary>
    (string Name, CharacterId? Target) ChoosePointer()
    {
        if (player.SelectedIds().Count > 0) return PickWithSelection();

        // nothing selected: the pointer only, as the original sets it before it looks for orders to give
        if (player.QuickOrder(player.Mouse) is { } over0) return (over0.Pointer, over0.Target);
        var kind = player.Picking.PickAt(player.Mouse).Kind;
        if (kind == WorldPicking.Picked.GroundItem) _pointedItem = player.GroundItemPicks.PickGroundItem(player.Mouse);
        if (kind == WorldPicking.Picked.Site && player.Build.SitePointer(player.Mouse) is { } siteMode) return (siteMode, null);

        return ("arrow", null);
    }

    /// <summary>
    /// The pointer for what a right click would act on with characters selected: lift over a downed one with Ctrl, else the nearest target's
    /// (character, item, container, door, furniture, rock, site).
    /// </summary>
    (string Name, CharacterId? Target) PickWithSelection()
    {
        if (player.CtrlHeld && player.Picking.PickDowned(player.Mouse) is { } lift) return ("lift", lift);

        // The nearest target, as the right click takes it (PickAt).
        switch (player.Picking.PickAt(player.Mouse).Kind)
        {
            case WorldPicking.Picked.None:
                _groundPointer = true;
                break;
            case WorldPicking.Picked.Character when player.QuickOrder(player.Mouse) is { } order:
                return (order.Pointer, order.Target);
            case WorldPicking.Picked.Character when OwnOccupiedCage() is { } held:
                return (player.Furniture.CagePointer(held, occupantFirst: true), null);
            case WorldPicking.Picked.GroundItem:
                _pointedItem = player.GroundItemPicks.PickGroundItem(player.Mouse);
                return (_pointedItem is { } item && player.GroundItemPicks.StealsGroundItem(item) ? "steal" : "pick_item", null);
            case WorldPicking.Picked.Container when player.Furniture.PickContainer(player.Mouse) is { } container:
                return (player.Furniture.ContainerPointer(container), null);
            case WorldPicking.Picked.Door when player.Furniture.PickDoor(player.Mouse) is { } door:
                return (player.Furniture.DoorPointer(door), null);
            case WorldPicking.Picked.Cage when player.Furniture.PickCageAt(player.Mouse)?.Cage is { } cage:
                return (player.Furniture.CagePointer(cage, occupantFirst: false), null);
            // a bed's slot 130 pointer (UseableStuff, no inventory); a town turret's (TurretBuilding, as Storage); a mod object's (Meitou's)
            case WorldPicking.Picked.Bed or WorldPicking.Picked.Dummy or WorldPicking.Picked.Seat
                or WorldPicking.Picked.TownTurret or WorldPicking.Picked.ModObject:
                return ("use", null);
            // a rock a right click would operate: the machine classes' `mine` for function 1 or 27, else `use`
            case WorldPicking.Picked.Rock:
                return (player.Furniture.PickRock(player.Mouse) is { Function: not (MachineData.MineFunction or MachineData.NaturalMineFunction) }
                    ? "use"
                    : "mine", null);
            case WorldPicking.Picked.Site when player.Build.SitePointer(player.Mouse) is { } siteMode:
                return (siteMode, null);
            case WorldPicking.Picked.TownMachine when player.TownMachines.Pointer(player.Mouse) is { } machineMode:
                return (machineMode, null);
        }

        return ("arrow", null);
    }

    /// <summary>
    /// The cage under the mouse whose occupant the pointer reached first (occupant selection) when that occupant is the player's: its own hover sets
    /// no pointer, so the original's goes on to the cage's (<c>FUN_1407fc6e0</c>, <b>Verified</b>: only another faction's occupant ends it there);
    /// null otherwise.
    /// </summary>
    CageSpot? OwnOccupiedCage()
    {
        var cage = player.Furniture.PickCageAt(player.Mouse)?.Cage;
        if (cage is not { OccupantSelection: true, Occupant: { IsNone: false } occupant }) return null;

        var held = player.Session.CharacterOf(occupant);
        return held is { IsPlayer: true } ? cage : null;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is hostile to the player.
    /// </summary>
    internal bool Hostile(CharacterSnapshot c) => c.HostileToPlayer;

    #endregion

    #region Highlight

    /// <summary>
    /// The characters the held Highlight key (Alt) outlines (docs/game/ui-input.md "Hover outline"): every character, the squad's, people and
    /// animals (except non-player skimmers asleep in the sand), within <paramref name="radius"/> of <paramref name="centre"/>, plus the hovered one
    /// up to <see cref="OutlineReach"/>, each coloured by its non-sneak standing/interaction so neutrals do not turn hostile red while sneaking.
    /// </summary>
    public List<(CharacterId Id, Vector4 Colour)> HighlightTargets(Vector3 centre, float radius)
    {
        var characters = player.Session.CurrentSnapshot.Characters;
        var selection = player.SelectedIds();
        var hoverId = HoverTarget?.Id;
        var list = new List<(CharacterId Id, Vector4 Colour)>();
        if (hoverId is { } id && CharacterWithinOutlineReach(id) is { } hovered && !IsHidingSkimmer(hovered))
            list.Add((id, HighlightOutline(hovered, selection)));

        float reach = radius * radius;
        foreach (var c in characters)
        {
            if (c.Id == hoverId || IsHidingSkimmer(c)) continue;
            if (Vector3.DistanceSquared(c.Position, centre) <= reach)
                list.Add((c.Id, HighlightOutline(c, selection)));
        }

        return list;
    }

    /// <summary>
    /// Highlight outline colour for <paramref name="c"/>, ignoring sneaking so neutral characters keep their talk/neutral/loot colours.
    /// </summary>
    Vector4 HighlightOutline(CharacterSnapshot c, IReadOnlyList<CharacterId> selection) =>
        CharacterOutline(c, player.QuickOrderFor(c, selection, sneak: false)?.Pointer ?? "arrow");

    /// <summary>
    /// Whether <paramref name="c"/> is a non-player skimmer asleep in the sand (its <c>sleep</c> clip buries it to ambush passers-by,
    /// docs/game/animals.md): excluded from the held Highlight key's outlines so holding Alt does not reveal it.
    /// </summary>
    static bool IsHidingSkimmer(CharacterSnapshot c) =>
        c is { Animal: true, IsPlayer: false, Asleep: true, Down: false, InBed: false, Imprisoned: false, CarriedBy.IsNone: true }
        && c.Appearance is { } look
        && IsSkimmer(look);

    /// <summary>
    /// Whether an animal's look is a skimmer (by its race name, body mesh, or ragdoll file, so mods that reuse or clone the skimmer race match too).
    /// </summary>
    static bool IsSkimmer(CharacterAppearance look) =>
        look.Race.Name.Contains("skimmer", StringComparison.OrdinalIgnoreCase)
        || look.BodyMesh.Contains("skimmer", StringComparison.OrdinalIgnoreCase)
        || look.Race.GetPath("male ragdoll").Contains("skimmer", StringComparison.OrdinalIgnoreCase);

    #endregion

    #region Chance label

    /// <summary>
    /// The chance label over the <c>knockout</c> and <c>lockpick</c> pointers (docs/game/ui-input.md "Pointer chance label", <c>FUN_1406ea070</c>):
    /// the chance f, clamped to 0..1, as int(f x 100) "%", coloured (1 - f, f, 0), its middle on the mouse's x and its bottom 32 pixels at 1080 above
    /// it. Shown whatever draws the pointer (the Hardware mouse too). Under <c>knockout</c> over a boss the server keeps from assassination
    /// (<see cref="CharacterSnapshot.BossImmune"/>; Meitou) a second row says why the chance is 0.
    /// </summary>
    internal void AddPointerChance(List<UiControl> controls)
    {
        var pointer = Point();
        if (!player.CanMeasureUiText || PointerChance(pointer) is not { } chance) return;

        float f = Math.Clamp(chance, 0, 1);
        var lines = new List<TooltipLine> { new("", ((int)(f * 100)).ToString(CultureInfo.InvariantCulture) + "%") };
        if (pointer.Name == "knockout" && PointedCharacter(pointer.Target) is { BossImmune: true })
            lines.Add(new(Loc.Tr("Bosses cannot be assassinated on this server."), Paragraph: true));

        string colour = string.Create(CultureInfo.InvariantCulture, $"{1 - f:0.###} {f:0.###} 0");
        float minimum = player.TitleOpen ? 0 : player.StandardPixels;
        var width = UiTooltips.Arrange(lines, TooltipKind.Floating, player.Width, player.Height, player.Mouse, null,
            (text, wrap) => player.MeasureUiText(TooltipRuntime.TooltipFont, text, wrap, minimum) is { } s
                ? new(s.Width, s.Height)
                : default, player.InterfaceScale).Panel.Width;

        var bottomRight = new Vector2(player.Mouse.X + width / 2, player.Mouse.Y - PointerChanceRise * player.UiScale);
        player.TooltipRuntime.PlaceTooltip(controls, lines, TooltipKind.Floating, null, "pointer-chance", bottomRight, [colour]);
    }

    /// <summary>
    /// The pointed chance (0..1) the label shows: the stealth KO chance / 100 of the pointed character under <c>knockout</c> (published only while a
    /// selected character sneaks), the pick chance under <c>lockpick</c> (<see cref="PointedLockChance"/>); null for any other pointer.
    /// </summary>
    float? PointerChance(
        (long Tick, Vector2 Mouse, bool Ctrl, bool Alt, string Name, CharacterId? Target,
            (BuildingSelection.SelectedBuilding Building, float T)? Building) p) =>
        p.Name switch
        {
            "knockout" => PointedCharacter(p.Target)?.StealthKoChance * 0.01f,
            "lockpick" => PointedLockChance(p.Target),
            _ => null,
        };

    /// <summary>
    /// The character the pointer is over (<paramref name="target"/>) in the current snapshot; null: none.
    /// </summary>
    CharacterSnapshot? PointedCharacter(CharacterId? target) =>
        target is { } id ? player.Session.CharacterOf(id) : null;

    /// <summary>
    /// The pick chance of the lock under the <c>lockpick</c> pointer, for the selected character nearest it: another faction's caged
    /// <paramref name="target"/>'s cage (the player's own caged one shows the cage's pointer, set without a label), else the container, else the
    /// door under the mouse. The original leaves out the minimum the menu applies to a building's lock; the fix
    /// (<see cref="PlayerInterface.FixLockpickLabel"/>) applies it, so the label shows the menu's number.
    /// </summary>
    float? PointedLockChance(CharacterId? target)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var caged = PointedCharacter(target);
        if (caged is { IsPlayer: false, Prison: { LockLevel: >= 0 } prison })
            return BuildingLockChance(caged.Position, prison.LockLevel);

        if (player.Furniture.PickContainer(player.Mouse) is { } container)
            return BuildingLockChance(container.Position, container.Level);

        if (player.Furniture.PickDoor(player.Mouse) is { Door: var door })
            return BuildingLockChance(door.Position, snapshot.Doors.GetValueOrDefault((door.Building, door.Door)).Level);

        return null;
    }

    /// <summary>
    /// The pointer's pick chance of a building's lock of <paramref name="level"/> at <paramref name="at"/>: the menu's (0 below the minimum) with
    /// the fix on, else the bare chance as the original.
    /// </summary>
    float? BuildingLockChance(Vector3 at, int level) => player.FixLockpickLabel
        ? player.ContextMenuWindow.ShownLockChance(at, level, building: true)
        : player.ContextMenuWindow.LockChance(at, level);

    #endregion

    #region Refill label

    /// <summary>
    /// How far left of the mouse the refill label ends, in pixels at 1080: clear of the chance label, which is centred over the mouse.
    /// </summary>
    const float PointerRefillGap = 40;

    /// <summary>
    /// The label beside the pointer over a container the server's loot respawn fills again (<see cref="ContainerSpot.RefillDue"/>; Meitou,
    /// docs/simulation.md "Loot respawn"): the time left, and that what lies in it is cleared then.
    /// </summary>
    internal void AddPointerRefill(List<UiControl> controls)
    {
        if (!player.CanMeasureUiText || PointedRefillHours() is not { } hours) return;

        var lines = new List<TooltipLine>
        {
            new(Loc.Tr("Refills in:"), Loc.Tr("{1} (in-game)", FactionWindow.TotalTime(hours))),
            new(Loc.Tr("Items left inside are removed."), Paragraph: true),
        };
        var corner = new Vector2(player.Mouse.X - PointerRefillGap * player.UiScale, player.Mouse.Y);
        player.TooltipRuntime.PlaceTooltip(controls, lines, TooltipKind.Floating, null, "pointer-refill", corner);
    }

    /// <summary>
    /// The game hours until the container under a container pointer is filled again (never below 0: a due refill waits while a player is at the
    /// building); null over anything else, or when no refill is coming.
    /// </summary>
    double? PointedRefillHours()
    {
        if (Point().Name is not ("scavenge" or "lockpick" or "use")) return null;
        if (player.Furniture.PickContainer(player.Mouse) is not { RefillDue: > 0 } container) return null;

        return Math.Max(0, container.RefillDue - player.Session.CurrentSnapshot.Clock.GameHours);
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the pointer <paramref name="name"/> at <paramref name="at"/> (framebuffer pixels) over everything drawn so far; nothing without the UI
    /// painter.
    /// </summary>
    public void DrawPointer(string name, Vector2 at, int width, int height, DebugOverlay.OverlayPass? pass = null)
        => player.UiTextures?.DrawPointer(name, at, width, height, pass);

    /// <summary>
    /// Draws the pointer <paramref name="name"/> to the right of the Windows cursor at <paramref name="at"/> (the enhanced Hardware mouse): its left
    /// edge <see cref="BesideOffset"/> right of the mouse, its middle 14 px below it (both at 1080); nothing for <c>arrow</c>, the walk or no order.
    /// </summary>
    public void DrawPointerBeside(string name, Vector2 at, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        if (name != "arrow") player.UiTextures?.DrawPointerBeside(name, at + BesideOffset * player.UiScale, width, height, pass);
    }

    /// <summary>
    /// Whether the enhanced Hardware mouse shows the hand for the pointer <paramref name="name"/>: an order a right click would give (not the walk,
    /// the map's pan or ground the characters cannot reach), or an enabled button under the mouse.
    /// </summary>
    public bool PointsAtClickable(string name) =>
        name is not ("arrow" or "hand" or "invalidmove")
        || player.UiVisible && (PointerOverButton || player.NativeMeitouHud && player.HudComposer!.PointerOverButton);

    /// <summary>
    /// The pointer <paramref name="name"/> as a picture with its hot spot, for the window system to draw
    /// (<see cref="Meitou.Game.Rendering.Ui.UiPainter.PointerImage"/>).
    /// </summary>
    public (Data.Textures.RgbaImage Image, int HotX, int HotY)? PointerImage(string name) => player.UiTextures?.PointerImage(name);

    #endregion
}