using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Building;

/// <summary>
/// Clicking a building (docs/game/ui-input.md "Building picking and selection", docs/game/ui-screens.md "Selected building"): a left click on the
/// player's sites and on the level data's buildings selects one, which fills the HUD's name, state, stats and medical-header panels in place of the
/// character's and leaves the character selection alone. Picking uses the buildings' collision footprints (a vertical prism over the convex hull of
/// the record's shapes), not the original's per-part collision rays; characters under the cursor win over a building.
/// </summary>
sealed class BuildingSelection(PlayerInterface player)
{
    #region Selection

    /// <summary>
    /// A building selected by a click: what it is, where it stands (hull in the world, for the outline) and what the panels say of it.
    /// </summary>
    internal sealed record SelectedBuilding(string Name, string? Type, string? Owner, string? Town, string? SiteId, string Instance,
        Vector3 Position, Vector2[]? Hull, bool PublicDay = false, bool PublicNight = false, string? Record = null, bool Destroyed = false)
    {
        /// <summary>
        /// The level placement this selection came from (null for sites, furniture, rocks and camp buildings), so live renames and resets
        /// re-read the building's name and type without reselecting.
        /// </summary>
        public Data.World.BuildingPlacement? Placement { get; init; }
    }

    /// <summary>
    /// The building selected by a click; null when none is.
    /// </summary>
    internal SelectedBuilding? Selected;

    /// <summary>
    /// A BUILDING record's function key (<see cref="Simulation.Construction.ConstructionSystem.FunctionKey(string)"/>); null without game data or
    /// for a record that is no BUILDING (the host sets it).
    /// </summary>
    public Func<string, int?>? FunctionKeyOf { get; set; }

    /// <summary>
    /// The UseableStuff and StorageBuilding lines of a building with no machine of the player's.
    /// </summary>
    internal UseableLines Useable { get; } = new(player);

    /// <summary>
    /// The code mods' buttons on the panel.
    /// </summary>
    internal BuildingModButtons ModButtons { get; } = new(player);

    /// <summary>
    /// The gift line of a building of a property the viewer's faction may give another (docs/simulation.md "Property transfer").
    /// </summary>
    PropertyGifts Gifts { get; } = new(player);

    /// <summary>
    /// The eminent domain lines and the held outpost gate's button (docs/simulation.md "Eminent domain").
    /// </summary>
    HouseReclaimLines Reclaims { get; } = new(player);

    /// <summary>
    /// The lease lines of a rented house (docs/simulation.md "Renting").
    /// </summary>
    HouseLeaseLines Leases { get; } = new(player);

    /// <summary>
    /// The inn rental lines of a player-built bed or storage chest (docs/simulation.md "Inn rentals").
    /// </summary>
    InnRentalLines InnRentals { get; } = new(player);

    /// <summary>
    /// A left click on the ground ends the building's selection (Advanced settings "Click away deselects"); false: it stays, as in the game.
    /// </summary>
    public bool DeselectBuildings { get; set; } = true;

    /// <summary>
    /// The selected building's instance (a level building's placement key, a site's id), null when none: the building the interior editor shows.
    /// </summary>
    public string? SelectedBuildingKey => Selected?.Instance;

    /// <summary>
    /// Makes <paramref name="building"/> the selected one (null: none) and tells the simulation, which then publishes its doors.
    /// </summary>
    internal void SetBuilding(SelectedBuilding? building)
    {
        if (ReferenceEquals(Selected, building)) return;

        Selected = building;

        // clicking a building asks for its window again, also when the player closed it before (the mark only held until another was selected)
        player.Production.ClosedMachine = null;

        // Selecting calls the building's select sound (FUN_1405504a0: Buildings_Click = its `select sound`, none for 0); a click on the same
        // building picks it anew and sounds again.
        if (building?.Record is { } record) player.InterfaceSounds.Sound("Building_Click", building: record);

        player.Say(new InspectBuildingCommand(building?.Instance) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The selected building while it still exists (a site that was cancelled or dismantled drops the selection; a rock's or a town building's
    /// machine has no site).
    /// </summary>
    internal SelectedBuilding? BuildingFocus()
    {
        // A selected mod object (Ui.ModObjectPicks) that is gone drops the selection.
        if (Selected is { } modObject && Ui.ModObjectPicks.IsModObject(modObject) && player.ModPicks.Panel(modObject) is null) SetBuilding(null);

        if (Selected is { SiteId: { } id } && !Simulation.Production.ProductionSystem.IsNatural(id)
            && !Simulation.Production.ProductionSystem.IsTownWork(id)
            && !player.Session.CurrentSnapshot.Buildings.Any(s => s.Id == id))
            SetBuilding(null);

        return Selected;
    }

    /// <summary>
    /// The buildings to outline (docs/game/ui-input.md "Hover outline"): the selected one in white, then, with <paramref name="hover"/>, the one
    /// under the cursor (<see cref="PointerView.HoverBuilding"/>) unless it is the selected one, then the town's player shops while their banner is
    /// hovered (<see cref="TownShopsNotice.Outlines"/>); each with its placement key and its floor (the height it stands at, where the outline
    /// stops).
    /// </summary>
    public List<(string Key, float Floor, Vector4 Colour)> OutlinedBuildings(bool hover)
    {
        var list = new List<(string Key, float Floor, Vector4 Colour)>(2);
        if (Selected is { } b) list.Add((b.Instance, OutlineFloor(b), PointerView.WhiteOutline));
        if (hover && player.PointerPanel.HoverBuilding is { } h && h.Key != Selected?.Instance) list.Add(h);
        list.AddRange(player.TownShops.Outlines());
        return list;
    }

    /// <summary>
    /// The height <paramref name="building"/>'s outline stops at: where it is placed, or the lowest drawn ground under its footprint (the hull's
    /// corners and its centre) where that is higher, so a building sunk into the ground is outlined only above it (Black Desert City's Robotics
    /// Shop and Large Storage stand about 140 and 157 units under it, #2965). One with no hull (furniture, a camp's building) keeps its placed height:
    /// the interior view clears the ground over what it shows.
    /// </summary>
    internal float OutlineFloor(SelectedBuilding building)
    {
        var at = building.Position;
        if (building.Hull is not { Length: > 0 } hull) return at.Y;

        float ground = player.Ground(at.X, at.Z);
        foreach (var corner in hull) ground = MathF.Min(ground, player.Ground(corner.X, corner.Y));
        return MathF.Max(at.Y, ground);
    }

    /// <summary>
    /// Whether hovering <paramref name="building"/>, with the outline colour of its pointer <paramref name="colour"/>, outlines it: not when it is
    /// a town's wall, gate or plain building without an interior or function (the Flats Lagoon platform) and a right click on it gives no order.
    /// </summary>
    internal bool HoverOutlines(SelectedBuilding building, Vector4 colour)
    {
        if (building.SiteId is not null || colour != PointerView.WhiteOutline) return true;
        if (building.Record is not { } record || FunctionKeyOf?.Invoke(record) is not { } key) return true;

        return key is not (TownRefit.Fluff or TownRefit.Wall or TownRefit.Gate);
    }

    /// <summary>
    /// A building site as a selected building (what a left click on it selects), named as its owner's: in multiplayer another clan's too.
    /// </summary>
    internal SelectedBuilding SiteBuilding(Simulation.Construction.BuildingSnapshot site)
    {
        var name = player.Build.ShownSiteName(site);
        var owner = player.ShownFactionName(site.Owner);
        var footprint = player.Build.Services?.Placement.Footprint(site.Record) ?? player.Build.Services?.Placement.Plot(site.Record);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlacementCheck.YawOf(site.Rotation));
        var hull = footprint is { } f ? f.Place(site.Position, rotation) : null;
        return new(name, null, owner, null, site.Id, site.Id, site.Position, hull, Record: site.Record);
    }

    /// <summary>
    /// A level-data building placement as a selected building, with its live world info and ground-adjusted position.
    /// </summary>
    SelectedBuilding LevelBuilding(BuildServices host, Data.World.BuildingPlacement b, Vector2[]? hull = null, float? worldY = null)
    {
        float y = worldY ?? b.WorldY ?? player.Ground(b.Position.X, b.Position.Z) + b.Position.Y;
        hull ??= (host.Placement.Footprint(b.BuildingId) ?? host.Placement.Plot(b.BuildingId))?.Place(b.Position, b.Rotation);
        var info = host.WorldInfo(b);
        var position = new Vector3(b.Position.X, y, b.Position.Z);
        return new(info.Name, info.Type, info.Owner, info.Town, null, b.Key, position, hull,
            info.PublicDay, info.PublicNight, b.BuildingId, info.Destroyed) { Placement = b };
    }

    /// <summary>
    /// Selects the player site or level-data house <paramref name="instance"/> standing near <paramref name="position"/>, returning its world
    /// position when found.
    /// </summary>
    internal Vector3? SelectHouse(string instance, Vector3 position)
    {
        if (HouseAt(instance, position) is not { } selected) return null;

        SetBuilding(selected);
        return selected.Position;
    }

    /// <summary>
    /// The player site or level-data house <paramref name="instance"/> standing near <paramref name="position"/>; null when neither is there.
    /// </summary>
    SelectedBuilding? HouseAt(string instance, Vector3 position)
    {
        if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == instance) is { } site) return SiteBuilding(site);

        return player.Build.Services is { } host
            && host.Placement.StaticPlacementsAround(new Vector2(position.X, position.Z), HouseReach)
                .FirstOrDefault(p => p.Key == instance) is { } placement
            ? LevelBuilding(host, placement)
            : null;
    }

    #endregion

    #region Picking

    /// <summary>
    /// How far from a piece of furniture its house's placement point is looked for (world units): twice the 200 that BuildingFootprints.StaticAround
    /// takes as a building's own extent beyond its placement point.
    /// </summary>
    const float HouseReach = 400;

    /// <summary>
    /// The nearest building under the pixel, a site of the player's or a level-data one, when the ray meets it before the ground. A door's leaf
    /// met before any of them ends the look, as in the original (docs/game/ui-input.md "Building picking and selection"); Meitou takes its house.
    /// </summary>
    internal SelectedBuilding? PickBuilding(Vector2 pixel) => PickBuildingAt(pixel)?.Building;

    /// <summary>
    /// <see cref="PickBuilding"/> with the distance along the ray.
    /// </summary>
    internal (SelectedBuilding Building, float T)? PickBuildingAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray) return null;

        var door = player.Furniture.PickDoorAt(pixel);
        float leaf = door?.T ?? float.MaxValue;
        if (PickFurnitureAt(pixel) is { } furniture && furniture.T <= leaf) return furniture;

        var (limit, terrain) = player.Picking.PickReach(ray.Origin, ray.Direction);
        float bestT = limit;
        SelectedBuilding? best = null;
        var site = player.Build.PickSiteAt(pixel);
        if (site is { } nearest && nearest.T < bestT)
        {
            bestT = nearest.T;
            best = SiteBuilding(nearest.Site);
        }
        Simulation.Navigation.PlacedBuilding? level = null;
        if (player.Build.Services is { } host)
        {
            foreach (var candidate in host.Placement.StaticAlong(ray.Origin, ray.Direction, limit))
            {
                var b = candidate.Placement;
                // the level editor cleared it
                if (player.LevelEditorPanel.Services?.IsCleared(b.Key) == true) continue;

                float y = b.WorldY ?? player.Ground(b.Position.X, b.Position.Z) + b.Position.Y;
                var hull = candidate.Footprint.Place(b.Position, b.Rotation);
                float? hit = candidate.Plot
                    ? WorldPicking.PlotT(ray, hull, terrain)
                    : player.Picking.BuildingRayT(ray, hull, candidate.Footprint.YMin, candidate.Footprint.YMax,
                        b.BuildingId, b.Position, y, b.Rotation, host.Placement.LevelDestroyed(b));
                if (hit is not { } t || t >= bestT) continue;

                bestT = t;
                level = candidate;
                best = LevelBuilding(host, b, hull, y);
            }
        }

        if (level is { } shown && site is { } inner && inner.T > bestT && SiteShownInside(ray, shown, inner))
        {
            bestT = inner.T;
            best = SiteBuilding(inner.Site);
        }

        if (PickCampBuildingAt(pixel) is { } camp && camp.T < bestT)
            (best, bestT) = camp;

        if (player.Furniture.PickRockAt(pixel) is { } rock && rock.T < bestT)
            (best, bestT) = (player.Furniture.RockBuilding(rock.Rock), rock.T);

        if (leaf < bestT && door is { } shut && HouseAt(shut.Pick.Door.Building, shut.Pick.Door.Origin) is { } house)
            (best, bestT) = (house, leaf);

        return best is { } found ? (found, bestT) : null;
    }

    /// <summary>
    /// The visible furniture nearest under the pixel (a bed, container, cage or seat, else a piece of a house's layout), which takes the click over
    /// the house around it, as the original picks furniture as a building by its own collision (docs/game/ui-input.md "Building picking and
    /// selection"); a plain building is no right-click candidate (PickAt). A nearer object site or rock still wins. One that belongs to a site of
    /// the player's selects that site; any other names the town of the house it stands in.
    /// </summary>
    (SelectedBuilding Building, float T)? PickFurnitureAt(Vector2 pixel)
    {
        var fixture = NearestFurnitureAt(pixel);
        if (PickPieceAt(pixel) is { } piece && !(fixture is { } nearer && nearer.T <= piece.T))
            return Blocked(pixel, piece.Building.Instance, piece.T) ? null : piece;

        if (fixture is not { } hit || Blocked(pixel, hit.Id, hit.T)) return null;

        if (player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => IsSiteOf(s, hit.Id)) is { } site)
            return (SiteBuilding(site), hit.T);

        var name = player.Build.Services?.ShownName(hit.Record) ?? hit.Record;
        var owner = OwnerOf(hit.Owner, hit.Town);
        var town = TownOf(hit.House, hit.Position);
        return (new SelectedBuilding(name, null, owner, town, null, hit.Id, hit.Position, null, Record: hit.Record), hit.T);
    }

    /// <summary>
    /// Whether a nearer object site of another, or a nearer rock, takes the click from the furniture <paramref name="id"/> met at
    /// <paramref name="t"/>.
    /// </summary>
    bool Blocked(Vector2 pixel, string id, float t) =>
        player.Build.PickSiteAt(pixel) is { } front && !IsSiteOf(front.Site, id) && player.Build.SiteIsObject(front.Site) && front.T < t
        || player.Furniture.PickRockAt(pixel) is { } stone && stone.T < t;

    /// <summary>
    /// The town piece nearest under the pixel before the ground (a table, shelf, lamp, torch or dummy of a house the ray passes,
    /// Data.World.TownBuilding.Pieces) as the selected building: named by its record, with its house's owner and town. Left out of a level
    /// building the level editor cleared.
    /// </summary>
    (SelectedBuilding Building, float T)? PickPieceAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray || player.Build.Services is not { } host) return null;

        var (limit, terrain) = player.Picking.PickReach(ray.Origin, ray.Direction);
        (Data.World.TownPiece Piece, Data.World.BuildingPlacement House, float T)? best = null;
        foreach (var candidate in host.Placement.StaticAlong(ray.Origin, ray.Direction, limit))
        {
            var house = candidate.Placement;
            if (player.LevelEditorPanel.Services?.IsCleared(house.Key) == true) continue;

            foreach (var piece in host.WorldInfo(house).Pieces ?? [])
            {
                if (PieceRayT(ray, house.Key, piece, best?.T ?? limit, terrain) is { } t)
                    best = (piece, house, t);
            }
        }

        if (best is not { } hit) return null;

        return (PieceBuilding(host, hit.Piece, hit.House), hit.T);
    }

    /// <summary>
    /// The town piece <paramref name="piece"/> of <paramref name="house"/> as the selected building: named by its record, with its house's owner and
    /// town; <paramref name="site"/> its machine's site when an order on it selects it (null: a click).
    /// </summary>
    internal static SelectedBuilding PieceBuilding(BuildServices host, Data.World.TownPiece piece, Data.World.BuildingPlacement house,
        string? site = null)
    {
        var info = host.WorldInfo(house);
        return new SelectedBuilding(host.ShownName(piece.RecordId), null, info.Owner, info.Town, site, piece.Id, piece.Position, null,
            Record: piece.RecordId);
    }

    /// <summary>
    /// The camp building nearest under the pixel before the ground (a camp fire or tent of a nest, WorldSnapshot.NestBuildings) as the selected
    /// building, with the camp's owner: by its collision, else the hull of its parts' bounds as a site without collision is picked (a camp fire
    /// has none, yet the original selects it, docs/game/ui-screens.md "Selected building"). A camp bed is left to the beds.
    /// </summary>
    (SelectedBuilding Building, float T)? PickCampBuildingAt(Vector2 pixel)
    {
        var camps = player.Session.CurrentSnapshot.NestBuildings;
        if (camps.Count == 0 || player.Ray(pixel) is not { } ray || player.Build.Services is not { } host) return null;

        float ground = player.Picking.GroundHit(ray.Origin, ray.Direction) is { } at ? Vector3.Distance(ray.Origin, at) : float.MaxValue;
        (Simulation.Construction.BuildingSnapshot Camp, float T)? best = null;
        foreach (var camp in camps)
            if (CampRayT(ray, camp, ground) is { } t && (best is not { } b || t < b.T)) best = (camp, t);

        if (best is not { } hit) return null;

        return (CampBuilding(host, hit.Camp), hit.T);
    }

    /// <summary>
    /// The camp building <paramref name="camp"/> as the selected building: named by its snapshot or record, with its camp's owner;
    /// <paramref name="site"/> its machine's site when an order on it selects it (null: a click).
    /// </summary>
    internal SelectedBuilding CampBuilding(BuildServices host, Simulation.Construction.BuildingSnapshot camp, string? site = null)
    {
        var name = camp.Name.Length > 0 ? camp.Name : host.ShownName(camp.Record);
        return new SelectedBuilding(name, null, OwnerOf(camp.Owner, camp.CampTown), null, site, camp.Id, camp.Position, null,
            Record: camp.Record);
    }

    /// <summary>
    /// The camp piece selected when it is laid round a home in the viewer's own town (one a code mod gave it, docs/modding.md "Town claims"), so
    /// that Dismantle clears that camp; null for anything else.
    /// </summary>
    Simulation.Construction.BuildingSnapshot? OwnCamp(SelectedBuilding focus)
    {
        if (focus.Placement is not null || player.Viewer.Faction < 0) return null;

        foreach (var piece in player.Session.CurrentSnapshot.NestBuildings)
            if (piece.CampTown.Site >= 0 && piece.Owner == player.Viewer.Faction
                && (IsSiteOf(piece, focus.Instance) || IsSeatOf(piece, focus.Instance)))
                return piece;

        return null;
    }

    /// <summary>
    /// Whether <paramref name="fixture"/> is the seat that camp piece <paramref name="piece"/> is.
    /// </summary>
    static bool IsSeatOf(Simulation.Construction.BuildingSnapshot piece, string fixture) =>
        fixture.StartsWith(piece.Id, StringComparison.Ordinal) && fixture == Simulation.Locks.FixtureRegistry.CampSeatId(piece.Id);

    /// <summary>
    /// A piece of the camp laid round the selected house in the viewer's own town (<see cref="OwnCamp"/>), so that the house's panel has Clear camp:
    /// a ruin's walls stand in the way of a click on the camp in it. Null for a house without one.
    /// </summary>
    Simulation.Construction.BuildingSnapshot? CampRound(SelectedBuilding focus)
    {
        if (focus.Placement is not null || player.Viewer.Faction < 0) return null;

        string? round = null;
        int town = -1;
        foreach (var piece in player.Session.CurrentSnapshot.NestBuildings)
        {
            if (piece.CampTown.Site < 0 || piece.Owner != player.Viewer.Faction) continue;

            if (piece.CampTown.Site != town)
                round = Simulation.Population.PopulationSystem.HomeCampPrefix(town = piece.CampTown.Site, focus.Instance);

            // A house moved in the level editor has another key than the ids of its camp name; the pieces standing on it name it as their parent.
            if (piece.Parent == focus.Instance || piece.Id.StartsWith(round!, StringComparison.Ordinal)) return piece;
        }

        return null;
    }

    /// <summary>
    /// Dismantle pressed on a camp piece of the viewer's town, or Clear camp on the house it is laid round: asked first, since the whole camp round
    /// that home goes, a selected piece of it with the selection.
    /// </summary>
    void DismantleCamp(string title, string piece) =>
        player.Confirm(title, "This removes the whole camp here: fire, seats, beds and trash.\nDo you want to continue?",
            () =>
            {
                player.Say(new Simulation.Construction.ConfirmDismantle(piece) { Tick = player.Session.CommandTick });
                if (Selected is { } selected && OwnCamp(selected) is not null) SetBuilding(null);
            });

    /// <summary>
    /// The owner the name bar shows for <paramref name="faction"/> in <paramref name="town"/> (<see cref="PlayerInterface.OwnerName"/>).
    /// </summary>
    string? OwnerOf(int faction, Simulation.Locks.FixtureTown town) =>
        player.OwnerName is { } shown ? shown(faction, town) : player.ShownFactionName(faction);

    /// <summary>
    /// Where the ray meets the camp building <paramref name="camp"/> before <paramref name="ground"/>; null when it misses, it is a bed, or a
    /// building seen from outside stands before it.
    /// </summary>
    internal float? CampRayT((Vector3 Origin, Vector3 Direction) ray, Simulation.Construction.BuildingSnapshot camp, float ground)
    {
        if (player.Build.Services is not { } host) return null;

        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlacementCheck.YawOf(camp.Rotation));
        float? t = host.Placement.Footprint(camp.Record) is { } footprint
            ? player.Picking.BuildingRayT(ray, footprint.Place(camp.Position, yaw), footprint.YMin, footprint.YMax, camp.Record, camp.Position,
                camp.Position.Y, yaw)
            : host.Placement.Plot(camp.Record) is { } plot
                ? WorldPicking.BareT(ray, plot, camp.Position, yaw, ground < float.MaxValue ? ground : null, built: false)
                : null;
        if (t is not { } hit || hit >= ground || player.Obscured(ray, hit)) return null;

        return player.Session.CurrentSnapshot.Beds.Any(b => b.Id == camp.Id + "@bed0") ? null : hit;
    }

    /// <summary>
    /// Where the ray meets <paramref name="piece"/>'s own collision (or, for a piece with none such as a campfire, its visual plot) before
    /// <paramref name="before"/> (the ground, or a nearer piece), as a building is picked; null when it misses, the piece has neither collision nor
    /// plot (or it is still being read), it is not drawn (<see cref="FurnitureUse.FloorHidden"/> of its <paramref name="house"/>) or a wall stands
    /// before it.
    /// </summary>
    internal float? PieceRayT((Vector3 Origin, Vector3 Direction) ray, string house, Data.World.TownPiece piece, float before,
        float? terrain = null)
    {
        if (player.Furniture.FloorHidden?.Invoke(house, piece.Floor, piece.Outside) == true) return null;
        if (player.Build.Services is not { } host) return null;

        float? rayT;
        if (host.Placement.Footprint(piece.RecordId) is { } footprint)
        {
            var placed = footprint.Place(piece.Position, piece.Rotation);
            rayT = player.Picking.BuildingRayT(ray, placed, footprint.YMin, footprint.YMax, piece.RecordId, piece.Position, piece.Position.Y,
                piece.Rotation);
        }
        else if (host.Placement.Plot(piece.RecordId) is { } plot)
        {
            rayT = WorldPicking.BareT(ray, plot, piece.Position, piece.Rotation, terrain, built: !piece.Outside);
        }
        else
        {
            return null;
        }

        return rayT is { } t && t < before && !player.Obscured(ray, t) ? t : null;
    }

    /// <summary>
    /// The nearest of the bed, container, cage and seat under the pixel: its fixture id, BUILDING record, place, owner faction, the house it stands
    /// in, its town and ray distance. A container, cage or seat that is a level building of its own (a town's standalone cage, safe, bench or
    /// throne) is left to the level buildings' pick, which gives its Type, Town and outline. A bed names no house: its panel takes the town from the
    /// bed itself.
    /// </summary>
    (string Id, string Record, Vector3 Position, int Owner, string? House, Simulation.Locks.FixtureTown Town, float T)? NearestFurnitureAt(
        Vector2 pixel)
    {
        (string Id, string Record, Vector3 Position, int Owner, string? House, Simulation.Locks.FixtureTown Town, float T)? best = null;
        void Offer(string id, string record, Vector3 position, int owner, string? house, Simulation.Locks.FixtureTown town, float t)
        {
            if (best is not { } b || t < b.T) best = (id, record, position, owner, house, town, t);
        }

        if (player.Furniture.PickBedAt(pixel) is ({ } bed, var bedT))
            Offer(bed.Id, bed.Record, bed.Position, bed.Owner, null, bed.Town, bedT);
        if (player.Furniture.PickContainerAt(pixel) is ({ } box, var boxT) && !IsLevelBuilding(box.Id, box.Position))
            Offer(box.Id, box.Record, box.Position, box.Owner, HouseOf(box.Id), box.Town, boxT);
        if (player.Furniture.PickCageAt(pixel) is ({ } cage, var cageT) && !IsLevelBuilding(cage.Id, cage.Position))
            Offer(cage.Id, cage.Record, cage.Position, cage.Owner, HouseOf(cage.Id), cage.Town, cageT);
        if (player.Furniture.PickSeatAt(pixel) is ({ } seat, var seatT) && !StandsAlone(seat))
            Offer(seat.Id, seat.Record, seat.Position, seat.Owner, seat.Building, new(seat.Site, -1), seatT);
        return best;
    }

    /// <summary>
    /// The level building a selected instance belongs to: the house of an interior fixture or piece (<c>&lt;house key&gt;/&lt;index&gt;</c>), seat
    /// (<c>@seat</c>) or bed (<c>@bed</c>); any other instance itself.
    /// </summary>
    internal static string HouseKeyOf(string instance) => instance.IndexOfAny(['/', '@']) is > 0 and var end ? instance[..end] : instance;

    /// <summary>
    /// The house key of an interior or exterior layout fixture (<c>&lt;house key&gt;/&lt;index&gt;</c> or
    /// <c>&lt;house key&gt;/exterior/&lt;index&gt;</c>); null for any other.
    /// </summary>
    static string? HouseOf(string fixture) => fixture.IndexOf('/') is > 0 and var end ? fixture[..end] : null;

    /// <summary>
    /// The town of the level building <paramref name="house"/> that furniture at <paramref name="at"/> stands in, which the furniture's panel shows
    /// (docs/game/ui-screens.md "Selected building"). Null when it stands in none or the house is in no town.
    /// </summary>
    string? TownOf(string? house, Vector3 at)
    {
        if (house is null || player.Build.Services is not { } host) return null;

        var placement = host.Placement.StaticPlacementsAround(new Vector2(at.X, at.Z), HouseReach).FirstOrDefault(p => p.Key == house);
        return placement is null ? null : host.WorldInfo(placement).Town;
    }

    /// <summary>
    /// Whether the fixture <paramref name="id"/> at <paramref name="at"/> is a level building's own lock: the placement standing there has its id
    /// as key (an interior's fixture is <c>&lt;house key&gt;/&lt;index&gt;</c>).
    /// </summary>
    bool IsLevelBuilding(string id, Vector3 at) =>
        player.Build.Services?.Placement.StaticPlacementsAround(new Vector2(at.X, at.Z), 1).Any(p => p.Key == id) == true;

    /// <summary>
    /// Whether <paramref name="seat"/> is a level building of its own (a bench or throne standing alone in a town, registered as
    /// <c>&lt;its key&gt;@seat0</c>): its building's placement stands where the seat does, with the seat's own record.
    /// </summary>
    bool StandsAlone(Simulation.Locks.SeatSpot seat) =>
        player.Build.Services?.Placement.StaticPlacementsAround(new Vector2(seat.Position.X, seat.Position.Z), 1)
            .Any(p => p.Key == seat.Building && p.BuildingId == seat.Record) == true;

    /// <summary>
    /// Whether the fixture <paramref name="fixture"/> belongs to the player's <paramref name="site"/>: its bed (<c>&lt;site&gt;@bed0</c>) or its own
    /// lock (a cage or safe, the site's id).
    /// </summary>
    static bool IsSiteOf(Simulation.Construction.BuildingSnapshot site, string fixture) =>
        fixture.StartsWith(site.Id, StringComparison.Ordinal) && fixture.AsSpan(site.Id.Length) is "" or "@bed0";

    /// <summary>
    /// Whether a site met behind a level building's hit stands inside that building and the view shows it there (furniture in a bought house): the
    /// level building is tested against its whole collision, roof included, while the original passes a building's hidden roof and upper floors in
    /// the interior view (docs/game/ui-input.md "Building picking and selection").
    /// </summary>
    bool SiteShownInside((Vector3 Origin, Vector3 Direction) ray, Simulation.Navigation.PlacedBuilding level,
        (Simulation.Construction.BuildingSnapshot Site, float T) site) =>
        !level.Plot && !player.Hidden(ray, site.T) && !player.Furniture.SiteAboveViewedFloor(site.Site)
        && level.Footprint.Gap(level.Placement.Position, level.Placement.Rotation, new Vector2(site.Site.Position.X, site.Site.Position.Z)) == 0;

    #endregion

    #region Panel lines

    /// <summary>
    /// The colour of the [PAUSED] caption (the exe's static <c>#777777</c>).
    /// </summary>
    const string PausedColour = "777777";

    /// <summary>
    /// Each BUILDING record's build data by record id (<see cref="BuildingData"/>, asked once per record).
    /// </summary>
    readonly Dictionary<string, Data.Gameplay.Construction.BuildingBuildData?> _buildingData = new(StringComparer.Ordinal);

    /// <summary>
    /// The BUILDING record's construction target, the sum of its materials' required amounts (docs/game/buildings-production.md); null when unknown.
    /// The host sets it.
    /// </summary>
    public Func<string, float?>? BuildTarget { get; set; }

    /// <summary>
    /// The building panels' lines (docs/game/ui-screens.md "Selected building"): the name bar (name, owner), the state lines (Type, Town and, for the
    /// player's own site, the Dismantle and PAUSE CONSTRUCTION buttons), the stats lines (the first door's Open/Close and Security, buttons on the
    /// player's own building; Open to public for another faction's) and the status word of the medical header. A house speaks through its first door
    /// as the original selects it as that door: the door's lines come first.
    /// </summary>
    internal (PlayerInterface.HudLine Name, PlayerInterface.HudLine[] State, PlayerInterface.HudLine[] Stats, string Status, bool Bad,
        PlayerInterface.HudLine[] Extended) BuildingLines(SelectedBuilding focus)
    {
        if (player.ModPicks.Panel(focus) is { } panel) return Ui.ModObjectPicks.Lines(panel);

        var state = new List<PlayerInterface.HudLine>();
        var stats = new List<PlayerInterface.HudLine>();
        var extended = new List<PlayerInterface.HudLine>();
        bool isSite = focus.SiteId is not null;
        bool rock = focus.SiteId is { } siteId && Simulation.Production.ProductionSystem.IsNatural(siteId);

        // A town machine's site (townwork:, its Loot window's) is its town's, and another clan's site its clan's, not the player's.
        bool playerSite = isSite && player.Production.IsPlayerSite(focus.SiteId!);

        var site = player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == focus.Instance);
        // A town building the player owns (bought, or the player's in the save) gets the buttons of a building of the player's
        // (the original's slot 79: the owner is the player's faction).
        var detail = player.Session.CurrentSnapshot.InspectedBuilding is { } d && d.Instance == focus.Instance ? d : null;
        bool mine = playerSite || detail is { Owned: true };
        var worldInfo = site is null && detail?.Bed is null ? LiveWorldInfo(focus, detail) : (focus.Name, focus.Type, focus.Owner);
        var inspected = AddStateLines(focus, site, detail, playerSite, worldInfo.Type, state, stats);

        // Slot 114 asks slot 97 (broken, +0x3b6) before completion: a machine being dismantled reads Broken, not Under construction.
        var unfinished = site is { Complete: false } && isSite ? player.Production.Machine(focus.SiteId) : null;
        var (status, bad) = SiteStatus(site, unfinished);
        var (work, workBad) = (status, bad);
        AddWorkLines(focus, detail, mine, stats, extended, ref work, ref workBad);

        // An unfinished generator or battery draws its lines all the same (GeneratorBuilding slot 40, FUN_1402ffeb0, tests no completion) under
        // the site's word, unless its class has a word of its own.
        bool powerSite = unfinished is { Power.Kind: Simulation.Production.PowerKind.Generator or Simulation.Production.PowerKind.Battery };
        (status, bad) = powerSite ? ProductionWindows.GeneratorWord(unfinished!) ?? (status, bad) : (work, workBad);

        AddPublicLines(focus, site, detail, mine, playerSite, stats);
        AddAccessLine(site, playerSite, stats);
        AddShopStockLine(focus, site, playerSite, stats);
        Gifts.AddLines(focus.Instance, stats);
        Reclaims.AddLines(focus.Instance, stats);
        Leases.AddLines(focus.Instance, stats);
        InnRentals.AddLines(focus.Instance, stats);
        var snapshot = player.Session.CurrentSnapshot;

        // Opens the counter's management/trade menu (in singleplayer for townsfolk sales and custom prices, and in multiplayer for player trading).
        if (site is not null && player.Build.IsPlayerShopCounter(site))
            stats.Add(new("", Loc.Tr("Trade"), Action: "meitou:building-shop", ButtonWidth: 0.5f));
        if (playerSite && ShopSignPicker.SpotOf(player, focus.Instance) is not null)
            stats.Add(new("", Loc.Tr("Shop sign"), Tooltip: SignTip, Action: "meitou:building-sign", ButtonWidth: 0.5f));
        if (playerSite && site is { Complete: true } && (player.UiMode == Data.Ui.UiMode.Meitou || snapshot.Rules.StorageLevelsApply))
            AddPriorityLines(focus, stats);
        var header = HeaderLine(site, detail, rock, mine, inspected, worldInfo.Name, worldInfo.Owner);
        return (header, [.. state], [.. stats], status, bad, [.. extended]);
    }

    /// <summary>
    /// The building's state lines (Type, Town, a turret's heights, a bed's cost, the upgrades, rename and construction buttons of the player's
    /// building) and a bed's healing line; returns the inspected richness of the building, if any.
    /// </summary>
    Simulation.Production.RichnessView? AddStateLines(SelectedBuilding focus, Simulation.Construction.BuildingSnapshot? site,
        Simulation.Locks.BuildingDetail? detail, bool playerSite, string? buildingType, List<PlayerInterface.HudLine> state,
        List<PlayerInterface.HudLine> stats)
    {
        if (buildingType is { Length: > 0 } type) state.Add(new("Type:", type));

        if (SiteExpiry.InspectorLine(player, site) is { } expiryLine) stats.Add(expiryLine);

        var inspected = player.Session.CurrentSnapshot.InspectedRichness is { } ir && ir.Instance == focus.Instance
            ? ir : (Simulation.Production.RichnessView?)null;

        if ((focus.Town ?? SiteTown(site) ?? detail?.Bed?.Town ?? inspected?.TownName) is { Length: > 0 } town) state.Add(new("Town:", town));
        if (PanelMachine(focus)?.Craft is { } craft) state.Add(ProductionWindows.CraftingLine(craft));
        Useable.AddEmptyLine(focus, site?.Record ?? focus.Record, detail, state);
        Useable.AddStateLine(site?.Record ?? focus.Record, state);
        if (InspectedTurret(focus) is { } turret) AddHeightLines(turret, state);

        if (detail?.Bed is { } bed)
        {
            // UseableStuff slot 40 (FUN_140304e90) section 3: any bed or skeleton bed of a faction not the player's, a free one included.
            if (!detail.Owned)
                state.Add(new("Cost to use:", bed.Cost < 0 ? Loc.Tr("Private") : $"({Loc.Tr("Pay c.{1,num}", bed.Cost)})"));

            // A skeleton bed's section 6 is the machine lines, not the Healing bonus (section 6 shows it for BF_BED alone).
            if (!Useable.IsSkeletonBed(site?.Record ?? focus.Record))
                stats.Add(new("Healing bonus:", Loc.Tr("x{1,num}", bed.HealingBonus), PlayerInterface.MainColour));
        }

        AddLockLines(detail?.Lock, playerSite || detail?.Owned == true, state);
        if (playerSite && site is { LevelPlacement: null, TownBuilt: false }) AddUpgradeLines(site, state);

        // The construction buttons (Building slot 117, FUN_1402fea10): Dismantle in BadBright, and while unfinished PAUSE CONSTRUCTION,
        // captioned [PAUSED] in #777777 while paused. Another clan's site or an admin town-built house has none. Owned town houses, rebuild sites
        // and bought town-built houses still get Meitou's Rename button.
        if (playerSite && site is { LevelPlacement: null, TownBuilt: false })
            AddConstructionButtons(site, state);
        else if (site is null && OwnCamp(focus) is not null) state.Add(DismantleButton());
        else if (playerSite && site is not null || focus.SiteId is null && detail is { Owned: true, Bed: null, Lock: null })
            state.Add(RenameButton());

        if (CampRound(focus) is not null)
            state.Add(new("", Loc.Tr("Clear camp"), ValueColour: PlayerInterface.BadBrightColour, Action: "meitou:building-clear-camp"));
        return inspected;
    }

    /// <summary>
    /// The town <paramref name="site"/> stands in, as shown (null when it names none). The site's town is the game's text in its snapshot (rebuilt
    /// every tick while anything is built), so it is shown here; the other town names are shown text already.
    /// </summary>
    string? SiteTown(Simulation.Construction.BuildingSnapshot? site)
    {
        if (site?.TownName is not { } named) return null;
        if (site.TownRecord is { } townRecord) return ShownText.Record(townRecord, named);

        return player.ShownName("outpost", Simulation.Construction.PlayerTown.Template, named);
    }

    /// <summary>
    /// The medical header's status word of a site: Broken (destroyed, or an unfinished machine that is broken), the construction state while
    /// unfinished, else Normal.
    /// </summary>
    static (string Status, bool Bad) SiteStatus(Simulation.Construction.BuildingSnapshot? site, Simulation.Production.MachineSnapshot? unfinished)
    {
        string status = "Normal";
        bool bad = false;
        if (site is { Destroyed: true } || unfinished is { Broken: true })
        {
            status = "Broken";
            bad = true;
        }
        else if (site is { Complete: false })
        {
            status = site.Dismantling ? "Being dismantled" : site.Paused ? "Paused" : "Under construction";
            bad = true;
        }
        return (status, bad);
    }

    /// <summary>
    /// The stats lines of what the building does: its first door, a rock's richness, a machine's lines (<see cref="PanelMachine"/>, or an unmined
    /// rock's), which may change the status word.
    /// </summary>
    void AddWorkLines(SelectedBuilding focus, Simulation.Locks.BuildingDetail? detail, bool mine, List<PlayerInterface.HudLine> stats,
        List<PlayerInterface.HudLine> extended, ref string status, ref bool bad)
    {
        if (FirstDoor(focus) is { } door)
        {
            // DoorStuff slot 40 (FUN_140304120): the value in the exe's green #a8b774, BadBright for a broken door, a closed locked one and
            // Locked; on the player's own door full-row buttons (width 1.0: the key is not shown, as the owner's screenshots show).
            if (door.Broken)
            {
                status = "Broken";
                bad = true;
            }

            AddDoorLines(door, mine, stats);
        }

        var rich = player.Session.CurrentSnapshot.InspectedRichness is { } r && r.Instance == focus.Instance
            ? r : (Simulation.Production.RichnessView?)null;
        var panelMachine = PanelMachine(focus);
        if (rich is { } richness && panelMachine?.Farm is null) ProductionWindows.AddRichnessLine(richness, stats);

        bool bedLines = detail?.Bed is not null && !Useable.IsSkeletonBed(focus.Record ?? panelMachine?.Record);
        if (!bedLines && panelMachine is { } machine)
        {
            // The buttons act on the selection's site (SiteAction): a town machine selected without one shows its lines alone.
            bool buttons = focus.SiteId is { } site && player.Production.ButtonsAct(site, detail);
            player.Production.AddMachineLines(machine, stats, extended, ref status, ref bad, rich, InspectedTurret(focus), buttons);
        }
        else if (rich is { Efficiency: { } e } unmined)
        {
            // A rock nobody has mined yet has no machine; the original shows its lines all the same.
            (status, bad) = ProductionWindows.ProductionStatus(0, e);
            stats.Add(ProductionWindows.WorkersLine(e.Operators, e.MaxOperators));
            ProductionWindows.AddEfficiencyLines(e, unmined.Resource, stats);
        }
        else
        {
            // Furniture with no machine of the player's (a town's) shows the UseableStuff lines all the same.
            Useable.AddStatsLines(focus, detail, stats);
        }
    }

    /// <summary>
    /// The Open to public line (a toggle on the player's town building with an interior, a caption on another faction's public one or house) and the
    /// For sale button.
    /// </summary>
    void AddPublicLines(SelectedBuilding focus, Simulation.Construction.BuildingSnapshot? site, Simulation.Locks.BuildingDetail? detail, bool mine,
        bool playerSite, List<PlayerInterface.HudLine> stats)
    {
        // Not on a player-built site under construction; an owned town house has it while being repaired too.
        bool idleSeat = playerSite && site is { Complete: true } && Useable.IsIdleSeat(site.Record);
        if (mine && (idleSeat || site is not { LevelPlacement: null, TownBuilt: false, Complete: false }
            && (playerSite ? site?.TownName : focus.Town) is { Length: > 0 }
            && (site?.Record ?? focus.Record) is { } record && DataOf(record) is { HasInterior: true }))
        {
            // The player's building with an interior in a town (the original's +0x1f0): a Kenshi_Button2 toggle of width 0.3, Public in Good,
            // Private in BadBright (slots 82 / 83). Four-tier dropdown only in Clans mode.
            var entryAccess = EntryAccessOf(focus, site, detail);
            if (ClansAccess())
            {
                stats.Add(new("Open to public:", AccessTierLabel(entryAccess), PlayerInterface.MainColour,
                    AccessTierColour(entryAccess), EntryAccessTip, Action: "meitou:building-public", ButtonWidth: 0.36f)
                {
                    DropdownOptions = AccessTierOptions(),
                    DropdownSelected = (int)entryAccess,
                });
            }
            else
            {
                bool isPublic = entryAccess == Data.Gameplay.AccessTier.Public;
                stats.Add(new("Open to public:", isPublic ? Loc.Tr("Public") : Loc.Tr("Private"), PlayerInterface.MainColour,
                    isPublic ? PlayerInterface.GoodColour : PlayerInterface.BadBrightColour, Action: "meitou:building-public", ButtonWidth: 0.3f));
            }
        }
        else if (!mine && !IsTurret(focus) && (PublicDayOf(focus, detail) || HasInterior(focus)))
        {
            // Another faction's building reads slot 82 at any hour (FUN_140301840; `public night` is never read): a private home says Private.
            // Meitou keeps the line off a private building without an interior (a bed, a rock, a wall).
            var entryAccess = site is not null
                ? site.EntryAccess
                : detail?.EntryAccess ?? (PublicDayOf(focus, detail) ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private);
            stats.Add(new("Open to public:", AccessTierLabel(entryAccess), PlayerInterface.MainColour,
                AccessTierColour(entryAccess)));
        }

        if (detail?.SalePrice is { } price)
        {
            stats.Add(new("For sale:", Loc.Tr("c.{1,num}", price), PlayerInterface.GoodColour, PlayerInterface.GoodColour,
                Action: "meitou:building-buy", ButtonWidth: 0.4f));
        }
    }

    /// <summary>
    /// The Access line of a complete storage, crafting station, shop counter, or bed (four tiers: Private, Ally, Coalition, Public; dropdown in
    /// Meitou UI, cycling button in Faithful UI).
    /// </summary>
    void AddAccessLine(Simulation.Construction.BuildingSnapshot? site, bool playerSite, List<PlayerInterface.HudLine> stats)
    {
        if (!ClansAccess()) return;

        var machine = site is { Complete: true } ? player.Production.Machine(site.Id) : null;
        bool isBed = site is { Complete: true } && Useable.IsBed(site.Record);
        if (site is null || !isBed && !IsWorkplace(machine)) return;

        bool isCounter = !isBed && machine!.Function == Data.World.TownBuildings.ShopFunction;
        var tier = isCounter ? site.TradeAccess : site.UseAccess;
        if (!playerSite && tier == Data.Gameplay.AccessTier.Private) return;

        string value = AccessTierLabel(tier);
        string colour = AccessTierColour(tier);
        string tip = isCounter ? CounterAccessTip : isBed ? BedAccessTip : AccessTip;
        string action = isCounter ? "meitou:building-trade-access" : "meitou:building-public-use";
        stats.Add(playerSite
            ? new(Loc.Tr("Access:"), value, PlayerInterface.MainColour, colour, tip, action, ButtonWidth: 0.36f)
            {
                DropdownOptions = AccessTierOptions(),
                DropdownSelected = (int)tier,
            }
            : new(Loc.Tr("Access:"), value, PlayerInterface.MainColour, colour, tip));
    }

    /// <summary>
    /// Localized labels for the four <see cref="Data.Gameplay.AccessTier"/> levels in dropdown order.
    /// </summary>
    internal static string[] AccessTierOptions() =>
        [Loc.Tr("Private"), Loc.Tr("Ally"), Loc.Tr("Coalition"), Loc.Tr("Public")];

    /// <summary>
    /// Localized label for a single <see cref="Data.Gameplay.AccessTier"/> value.
    /// </summary>
    internal static string AccessTierLabel(Data.Gameplay.AccessTier tier) => tier switch
    {
        Data.Gameplay.AccessTier.Ally => Loc.Tr("Ally"),
        Data.Gameplay.AccessTier.Coalition => Loc.Tr("Coalition"),
        Data.Gameplay.AccessTier.Public => Loc.Tr("Public"),
        _ => Loc.Tr("Private"),
    };

    /// <summary>
    /// Display colour string for a single <see cref="Data.Gameplay.AccessTier"/> value.
    /// </summary>
    internal static string AccessTierColour(Data.Gameplay.AccessTier tier) => tier switch
    {
        Data.Gameplay.AccessTier.Public => PlayerInterface.GoodColour,
        Data.Gameplay.AccessTier.Coalition => "0.831 0.651 0.353",
        Data.Gameplay.AccessTier.Ally => "0.812 0.769 0.682",
        _ => PlayerInterface.BadBrightColour,
    };

    /// <summary>
    /// Resolves the effective <see cref="Data.Gameplay.AccessTier"/> for entry privacy on <paramref name="focus"/>.
    /// </summary>
    Data.Gameplay.AccessTier EntryAccessOf(SelectedBuilding focus, Simulation.Construction.BuildingSnapshot? site,
        Simulation.Locks.BuildingDetail? detail)
    {
        if (site is not null) return site.EntryAccess;
        if (detail?.EntryAccess is { } tier) return tier;

        return PublicOf(focus, site, detail) ? Data.Gameplay.AccessTier.Public : Data.Gameplay.AccessTier.Private;
    }

    /// <summary>
    /// Whether a machine is a production building, storage, or shop counter that gets an Access dropdown (excludes turrets).
    /// </summary>
    static bool IsWorkplace(Simulation.Production.MachineSnapshot? machine) =>
        machine is not null && machine.Function != Data.World.ObjectRanges.TurretFunction && (machine.Operable || BuildMode.HasInventory(machine));

    /// <summary>
    /// Entry privacy tooltip for buildings.
    /// </summary>
    static string EntryAccessTip => Loc.Tr("Private: only your faction. Ally: permanent allies. Coalition: allies and coalition mates. Public: everyone.");

    /// <summary>
    /// The Access line's tooltip for storages and crafting stations.
    /// </summary>
    static string AccessTip => Loc.Tr("Who may work here, haul to and from it, and use its inventory and crafting queue. Private: only your faction. Ally: permanent allies. Coalition: allies and coalition mates. Public: everyone.");

    /// <summary>
    /// The Access line's tooltip for player-built beds.
    /// </summary>
    static string BedAccessTip => Loc.Tr("Who may use this bed. Private: only your faction. Ally: permanent allies. Coalition: allies and coalition mates. Public: everyone.");

    /// <summary>
    /// The Access line's tooltip for shop counters.
    /// </summary>
    static string CounterAccessTip => Loc.Tr("Who may trade at this shop counter and see its listings in the Market tab. Private: only your faction. Ally: permanent allies. Coalition: allies and coalition mates. Public: everyone.");

    /// <summary>
    /// The Shop stock toggle of a complete storage of the player's (<see cref="Simulation.Production.Machine.ShopStock"/>, Meitou's, both UI
    /// styles): makes the storage's inventory available to the player's owned shop.
    /// </summary>
    void AddShopStockLine(SelectedBuilding focus, Simulation.Construction.BuildingSnapshot? site, bool playerSite, List<PlayerInterface.HudLine> stats)
    {
        if (!playerSite || site is not { Complete: true }) return;
        if (player.Production.Machine(focus.SiteId) is not { IsStorage: true, HasStorage: true } storage) return;

        string value = storage.ShopStock ? Loc.Tr("On") : Loc.Tr("Off");
        string colour = storage.ShopStock ? PlayerInterface.GoodColour : PlayerInterface.MainColour;
        stats.Add(new(Loc.Tr("Shop stock:"), value, PlayerInterface.MainColour, colour, ShopStockTip, "meitou:building-shop-stock",
            ButtonWidth: 0.3f));
    }

    /// <summary>
    /// The Shop stock toggle's tooltip.
    /// </summary>
    static string ShopStockTip => Loc.Tr("On: items in this storage are available for sale through your shop counter in the same building or outpost. Off: not sold by your shop.");

    /// <summary>
    /// A complete storage of the player's: its Put priority and Take priority buttons (<see cref="Simulation.Items.StoragePriority"/>), a click
    /// raising the level, Shift+click lowering it (each wraps). Meitou's setting, not in the original: the Meitou UI only, and under the
    /// Faithful UI on a server, where the levels count for every player (<see cref="GameHost.StorageLevelsCount"/>).
    /// </summary>
    void AddPriorityLines(SelectedBuilding focus, List<PlayerInterface.HudLine> stats)
    {
        if (player.Production.Machine(focus.SiteId) is not { IsStorage: true, HasStorage: true } storage) return;

        stats.Add(PriorityLine(Loc.Tr("Put priority:"), storage.PutPriority, PutTip, "meitou:building-put-priority"));
        stats.Add(PriorityLine(Loc.Tr("Take priority:"), storage.TakePriority, TakeTip, "meitou:building-take-priority"));
    }

    /// <summary>
    /// The Put priority button's tooltip.
    /// </summary>
    static string PutTip => Loc.Tr("Haulers and workers put things into the storage of the highest put priority first, the nearest among equals. Forbidden: never. Click to raise, right-click or Shift+click to lower.");

    /// <summary>
    /// The Take priority button's tooltip.
    /// </summary>
    static string TakeTip => Loc.Tr("Workers and builders take things from the storage of the highest take priority first, the nearest among equals. Forbidden: never. Click to raise, right-click or Shift+click to lower.");

    /// <summary>
    /// One priority button line: the level's name, coloured bad for Forbidden, good above Normal.
    /// </summary>
    static PlayerInterface.HudLine PriorityLine(string label, Simulation.Items.StoragePriority level, string tip, string action)
    {
        var colour = level switch
        {
            Simulation.Items.StoragePriority.Forbidden => PlayerInterface.BadBrightColour,
            > Simulation.Items.StoragePriority.Normal => PlayerInterface.GoodColour,
            _ => PlayerInterface.MainColour,
        };
        return new(label, PriorityName(level), PlayerInterface.MainColour, colour, tip, action, ButtonWidth: 0.4f);
    }

    /// <summary>
    /// A storage priority's name on its button.
    /// </summary>
    static string PriorityName(Simulation.Items.StoragePriority level) => level switch
    {
        Simulation.Items.StoragePriority.Forbidden => Loc.Tr("Forbidden"),
        Simulation.Items.StoragePriority.Low => Loc.Tr("Low"),
        Simulation.Items.StoragePriority.Deferred => Loc.Tr("Deferred"),
        Simulation.Items.StoragePriority.Preferred => Loc.Tr("Preferred"),
        Simulation.Items.StoragePriority.Important => Loc.Tr("Important"),
        Simulation.Items.StoragePriority.High => Loc.Tr("High"),
        Simulation.Items.StoragePriority.Critical => Loc.Tr("Critical"),
        _ => Loc.Tr("Normal"),
    };

    /// <summary>
    /// The level after <paramref name="level"/>: one up, or one down when <paramref name="down"/>, wrapping round the ends.
    /// </summary>
    static Simulation.Items.StoragePriority NextPriority(Simulation.Items.StoragePriority level, bool down)
    {
        const int first = (int)Simulation.Items.StoragePriority.Forbidden;
        const int count = Simulation.Items.StoragePriority.Critical - Simulation.Items.StoragePriority.Forbidden + 1;
        int step = down ? count - 1 : 1;
        return (Simulation.Items.StoragePriority)(((int)level - first + step) % count + first);
    }

    /// <summary>
    /// The name bar: the building's (or bed's) name and its owner, the player's faction for the player's own building; a town machine's, its level
    /// building's (<see cref="WorldBuildingInfo.Owner"/>).
    /// </summary>
    PlayerInterface.HudLine HeaderLine(Simulation.Construction.BuildingSnapshot? site, Simulation.Locks.BuildingDetail? detail,
        bool rock, bool mine, Simulation.Production.RichnessView? inspected, string worldName, string? worldOwner)
    {
        // A rock (slot 113): the player's faction once a player character has worked it, else its owner nofac's name ("No Faction"; its town
        // NO_TOWN is explored, not secret).
        string? owner = worldOwner;
        if (rock)
        {
            owner = inspected is { Owner: >= 0 and var by } ? player.ShownFactionName(by)
                : player.RecordName?.Invoke(Simulation.Factions.SquadManagement.DismissFallbackFaction);
        }
        else if (site is not null)
        {
            owner = player.ShownFactionName(site.Owner);
        }

        // A site's or level building's name and owner are read each frame, so a rename, transfer or reset shows at once.
        var name = detail?.Bed?.Name ?? (site is not null ? player.Build.ShownSiteName(site) : worldName);
        var value = mine ? player.ShownFactionName(player.Viewer.Faction) ?? "" : owner ?? "";
        return new PlayerInterface.HudLine(name, value, PlayerInterface.TitleColour, PlayerInterface.TitleColour);
    }

    /// <summary>
    /// The current display name, type and owner of a selected level building, re-read from <see cref="PlacementServices.WorldInfo"/> so renames,
    /// ownership changes and resets show on the panel at once without reselecting.
    /// </summary>
    (string Name, string? Type, string? Owner) LiveWorldInfo(SelectedBuilding focus, Simulation.Locks.BuildingDetail? detail)
    {
        if (focus.Placement is { } placement && player.Build.Services is { } host)
        {
            var info = host.WorldInfo(placement);
            if (detail?.CustomName is { Length: > 0 } custom)
                return (custom, info.Type ?? (custom != info.Name ? info.Name : null), info.Owner);

            return (info.Name, info.Type, info.Owner);
        }

        if (detail?.CustomName is { Length: > 0 } customName)
            return (customName, focus.Type ?? (customName != focus.Name ? focus.Name : null), focus.Owner);

        return (focus.Name, focus.Type, focus.Owner);
    }

    /// <summary>
    /// The Rename button's action (the inspector draws the save menu's rename pencil on it).
    /// </summary>
    internal const string RenameAction = "meitou:building-rename";

    /// <summary>
    /// The Rename button's tooltip.
    /// </summary>
    static string RenameTip => Loc.Tr("Give the building a name of your own, shown on its panel, its inventory and the jobs that use it.");

    /// <summary>
    /// The Shop sign button's tooltip.
    /// </summary>
    static string SignTip => Loc.Tr("Choose the sign that hangs outside this shop's building.");

    /// <summary>
    /// The panel's Rename button line.
    /// </summary>
    static PlayerInterface.HudLine RenameButton() =>
        new("", Loc.Tr("Rename"), ValueColour: PlayerInterface.MainColour, Tooltip: RenameTip, Action: RenameAction);

    /// <summary>
    /// The Dismantle button (Building slot 117).
    /// </summary>
    static PlayerInterface.HudLine DismantleButton() =>
        new("", Loc.Tr("Dismantle"), ValueColour: PlayerInterface.BadBrightColour, Action: "meitou:building-dismantle");

    /// <summary>
    /// The construction buttons of a site of the player's faction without a level placement: Dismantle, Rename (Meitou), and while unfinished PAUSE
    /// CONSTRUCTION (or its [PAUSED] caption).
    /// </summary>
    static void AddConstructionButtons(Simulation.Construction.BuildingSnapshot site, List<PlayerInterface.HudLine> state)
    {
        state.Add(DismantleButton());
        state.Add(RenameButton());
        if (site.Complete) return;

        state.Add(site.Paused
            ? new("", Loc.Tr("[PAUSED]"), ValueColour: PausedColour, Action: "meitou:building-pause")
            : new("", Loc.Tr("PAUSE CONSTRUCTION"), ValueColour: PlayerInterface.MainColour, Action: "meitou:building-pause"));
    }

    /// <summary>
    /// A selected container's or cage's lock rows (UseableStuff / StorageBuilding slot 40 <c>FUN_140304e90</c> section 3, after <c>Cost to use:</c>):
    /// <c>Lock state:</c> Locked or Unlocked (a clickable toggle on the player's own torture rack, Meitou) and <c>Lock complexity:</c>
    /// <c>Level {1,num}</c>; none for furniture without a lock (#1502).
    /// </summary>
    static void AddLockLines(Simulation.Locks.LockDetail? lockDetail, bool mine, List<PlayerInterface.HudLine> state)
    {
        if (lockDetail is not { } fixtureLock) return;

        if (mine && fixtureLock.CanToggle)
        {
            bool locked = fixtureLock.Locked || fixtureLock.WantsLock;
            var colour = locked ? PlayerInterface.BadBrightColour : PlayerInterface.GoodColour;
            state.Add(new("", Loc.Tr(locked ? "Locked" : "Unlocked"), PlayerInterface.MainColour, colour, Action: "meitou:building-locks"));
        }
        else
        {
            state.Add(new("Lock state:", Loc.Tr(fixtureLock.Locked ? "Locked" : "Unlocked")));
        }

        state.Add(new("Lock complexity:", Loc.Tr("Level {1,num}", fixtureLock.Level)));
    }

    /// <summary>
    /// The first door's Open/Close and Security rows: buttons on the player's own door, plain values on another faction's.
    /// </summary>
    static void AddDoorLines(Simulation.Locks.DoorDetail door, bool mine, List<PlayerInterface.HudLine> stats)
    {
        var doorState = door.Broken ? "The door is broken" : door.Open ? "The door is open" : "The door is closed";
        var doorColour = door.Broken || !door.Open && door.Locked ? PlayerInterface.BadBrightColour : PlayerInterface.GoodColour;
        var doorTip = door.Broken ? "It will no longer close and needs to be repaired." : null;
        stats.Add(new(mine ? "" : "Open/Close:", doorState, PlayerInterface.MainColour, doorColour, doorTip, mine ? "meitou:building-doors" : null));

        // Meitou: an open door that wants its lock (the lock button's setting; it locks when it closes) reads Locked, else the button changed
        // nothing visible.
        bool locked = door.Locked || door.WantsLock && door.Open;
        var security = $"{Loc.Tr(locked ? "Locked" : "Unlocked")} ({Loc.Tr("lvl {1,num}", door.Level)})";
        var securityColour = locked ? PlayerInterface.BadBrightColour : PlayerInterface.GoodColour;
        var securityTip = door.Locked ? "The door is locked and will keep out intruders."
            : locked ? "The door will lock when it closes." : "The door is unlocked.";
        stats.Add(new(mine ? "" : "Security:", security, PlayerInterface.MainColour, securityColour, securityTip,
            mine ? "meitou:building-locks" : null));
    }

    /// <summary>
    /// The upgrade chain of a BUILDING record and its build data (the panel's [UPGRADE] / [DOWNGRADE] and their tooltips); the host sets them. This
    /// one is the record's upgrade given the unlocked buildings, a wall piece's by its wall master's research
    /// (<see cref="Simulation.Construction.BuildingUpgrades.UnlockedUpgradeOf"/>; record, whether it is a WallBuilding, the unlocked set).
    /// </summary>
    public Func<string, bool, IReadOnlySet<string>, string?>? UnlockedUpgradeOf { get; set; }
    /// <summary>
    /// The BUILDING record that upgrades to this one; null when none does (the host sets it).
    /// </summary>
    public Func<string, string?>? DowngradeOf { get; set; }
    /// <summary>
    /// A BUILDING record's build data; null for one without (the host sets it).
    /// </summary>
    public Func<string, Data.Gameplay.Construction.BuildingBuildData?>? BuildingData { get; set; }

    /// <summary>
    /// A record's build data, asked of <see cref="BuildingData"/> once and kept.
    /// </summary>
    Data.Gameplay.Construction.BuildingBuildData? DataOf(string record) =>
        _buildingData.TryGetValue(record, out var data) ? data : _buildingData[record] = BuildingData?.Invoke(record);

    /// <summary>
    /// The upgrade lines of a site of the player's (Building slot 116, docs/game/ui-screens.md "Selected building"): <c>[UPGRADE]</c> in Good when
    /// its record upgrades to a BUILDING research has unlocked, <c>[DOWNGRADE]</c> in Main while it is unfinished and some BUILDING upgrades to it.
    /// Each button's tooltip names the record it becomes; the upgrade's also lists the materials still owed (the new record's, less what is delivered
    /// of each item) and the power output's change. A wall has its own line (<see cref="AddWallUpgradeLine"/>).
    /// </summary>
    void AddUpgradeLines(Simulation.Construction.BuildingSnapshot site, List<PlayerInterface.HudLine> state)
    {
        if (DataOf(site.Record) is { LinksTogether: true, IsWallGate: false })
        {
            AddWallUpgradeLine(site, state);
            return;
        }

        var snapshot = player.Session.CurrentSnapshot;
        if (UnlockedUpgradeOf?.Invoke(site.Record, false, snapshot.UnlockedBuildings) is { } up && DataOf(up) is { } higher)
        {
            var tip = new StringBuilder($"{Loc.Tr("Upgrades To:")} {ShownText.Record(higher.Id, higher.Name)}");
            AppendOwed(tip, higher, site.Materials);
            if (PowerOutput?.Invoke(up) - PowerOutput?.Invoke(site.Record) is { } power and not 0)
                tip.Append(CultureInfo.InvariantCulture, $"\n{Loc.Tr("Power")} {power}");

            state.Add(new("", UpgradeCaption(), ValueColour: PlayerInterface.GoodColour, Tooltip: tip.ToString(), Action: "meitou:building-upgrade"));
        }

        if (!site.Complete && DowngradeOf?.Invoke(site.Record) is { } down && DataOf(down) is { } lower)
        {
            var downgradeCaption = $"[{Loc.Tr("Downgrade").ToUpper(CultureInfo.CurrentCulture)}]";
            state.Add(new("", downgradeCaption, ValueColour: PlayerInterface.MainColour,
                Tooltip: $"{Loc.Tr("Downgrade To:")} {ShownText.Record(lower.Id, lower.Name)}", Action: "meitou:building-downgrade"));
        }
    }

    /// <summary>
    /// A wall's upgrade line (<b>Verified</b>, WallBuilding slot 116 <c>FUN_1402ff760</c>): with an upgrade target, <c>Upgradeable to:</c> and the
    /// Good <c>[UPGRADE]</c> button, whose tooltip names the target and the materials still owed against the construction state, which an attached
    /// piece shares with its wall; no power row and no downgrade. The click upgrades the piece's wall, the wall's pieces with it (the simulation's
    /// <c>UpgradeSite</c>).
    /// </summary>
    void AddWallUpgradeLine(Simulation.Construction.BuildingSnapshot site, List<PlayerInterface.HudLine> state)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (UnlockedUpgradeOf?.Invoke(site.Record, true, snapshot.UnlockedBuildings) is not { } up || DataOf(up) is not { } higher) return;

        var wall = site.WallParent is { } parent ? snapshot.Buildings.FirstOrDefault(s => s.Id == parent) ?? site : site;
        var tip = new StringBuilder($"{Loc.Tr("Upgrades To:")} {ShownText.Record(higher.Id, higher.Name)}");
        AppendOwed(tip, higher, wall.Materials);
        state.Add(new("Upgradeable to:", UpgradeCaption(), ValueColour: PlayerInterface.GoodColour, Tooltip: tip.ToString(),
            Action: "meitou:building-upgrade"));
    }

    /// <summary>
    /// The upgrade button's caption: "[" + the uppercased translation of "Upgrade" + "]".
    /// </summary>
    static string UpgradeCaption() => $"[{Loc.Tr("Upgrade").ToUpper(CultureInfo.CurrentCulture)}]";

    /// <summary>
    /// Appends a row per material of <paramref name="higher"/> still owed (its required less what <paramref name="materials"/> delivered of the item,
    /// > 0): six spaces, the item's name, <c>+</c> the amount.
    /// </summary>
    void AppendOwed(StringBuilder tip, Data.Gameplay.Construction.BuildingBuildData higher, IEnumerable<Simulation.Construction.MaterialView> materials)
    {
        var had = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var m in materials) had[m.Item] = had.GetValueOrDefault(m.Item) + m.Delivered;
        foreach (var cost in higher.Materials)
        {
            float delivered = Math.Min(had.GetValueOrDefault(cost.Item), cost.Required);
            had[cost.Item] = had.GetValueOrDefault(cost.Item) - delivered;
            if (cost.Required - delivered <= 0) continue;

            var itemName = player.Build.Services?.ShownName(cost.Item) ?? cost.Item;
            var owed = (cost.Required - delivered).ToString("0.##", CultureInfo.InvariantCulture);
            tip.Append(CultureInfo.InvariantCulture, $"\n      {itemName} +{owed}");
        }
    }

    /// <summary>
    /// A BUILDING record's <c>power output</c> (the upgrade tooltip's Power change); the host sets it.
    /// </summary>
    public Func<string, int?>? PowerOutput { get; set; }

    /// <summary>
    /// A turret's section 3 rows (<c>FUN_14030c2a0</c>, <b>Observed</b> by disassembly): <c>Height:</c> int((building y - last aim y) x 0.1) m, "The
    /// turrets height above the last target we aimed at."; <c>Height bonus:</c> "+" int((h - 1) x 100)% with the bonus text naming the height in the
    /// Title tag (the penalty text only for a negative h, which h never is). The original leaves out Height for some buildings (slots 0x268 / 0x270 /
    /// 0x228, not decoded) and reads the ground under the building before any aim.
    /// </summary>
    static void AddHeightLines(Simulation.Combat.TurretPanelView turret, List<PlayerInterface.HudLine> state)
    {
        string metres = Loc.Tr("{1,num} m", turret.HeightMetres ?? 0);
        if (turret.HeightMetres is not null)
            state.Add(new("Height:", metres, Tooltip: Loc.Tr("The turrets height above the last target we aimed at.")));
        string tip = turret.Height >= 0
            ? Loc.Tr("The additional bonus to range, speed and power that resulted from having a height difference of {1} above the last target.",
                TooltipRuntime.TitleTag + metres + ProductionWindows.InkTag)
            : Loc.Tr("The additional penalty to range, speed and power that resulted from having a height difference of {1} below the last target.",
                TooltipRuntime.TitleTag + metres + ProductionWindows.InkTag);
        string bonus = "+" + Loc.Tr("{1,num}%", (int)((turret.Height - 1) * 100));
        var bonusColour = turret.Height >= 0 ? PlayerInterface.GoodColour : PlayerInterface.BadColour;
        state.Add(new("Height bonus:", bonus, ValueColour: bonusColour, Tooltip: tip));
    }

    /// <summary>
    /// The gun's <c>Loaded</c> bar (<c>GunClass</c> slot 14 <c>FUN_14030ce20</c> section 4, <b>Observed</b>): "{loaded}/{shots}", the green layer
    /// filled (loaded + 1 - gun +0xe0) / shots, so it drains from (loaded + 1) / shots while a reload runs, the yellow layer under it 1 - gun +0xe0
    /// (the layers <b>Verified</b>, the call at <c>14030cf4d</c>); its rows Base Reload Speed (the reload times, 2 decimals), User Skill and, with
    /// a gunner, User Reload Speed from the gunner's Crossbows level (stat 0x23, as the base class reads it).
    /// </summary>
    static PlayerInterface.MedicalRow LoadedRow(Simulation.Combat.TurretPanelView g)
    {
        static string F2(float v) => v.ToString("F2", CultureInfo.InvariantCulture);
        float fill = g.Shots > 0 ? Math.Clamp((g.Loaded + g.ReloadLeft) / g.Shots, 0, 1) : 0;
        var tip = new List<string> { Loc.Tr("Base Reload Speed:") + " " + Loc.Tr("{1}-{2} seconds", F2(g.ReloadMin), F2(g.ReloadMax)),
            Loc.Tr("User Skill:") + " " + ((int)(g.Crossbows ?? 0)).ToString(CultureInfo.InvariantCulture) };
        if (g.Crossbows is { } level)
        {
            float time = Simulation.Combat.RangedFormulas.ReloadTime(level * 0.01f, g.ReloadMin, g.ReloadMax);
            tip.Add(Loc.Tr("User Reload Speed:") + " " + Loc.Tr((int)time == 1 ? "{1} second" : "{1} seconds", F2(time)));
        }
        return new(Loc.Tr("Loaded"), fill, Math.Clamp(g.ReloadLeft, 0, 1), 0, $"{g.Loaded}/{g.Shots}", "", false, string.Join("\n", tip));
    }

    /// <summary>
    /// The turret's section 4 power bar (slot 153, a consumer's row: the green layer), with its granted power and the reason a consumer draws
    /// none.
    /// </summary>
    static PlayerInterface.MedicalRow TurretPowerRow(Simulation.Production.PowerView draw)
    {
        string value = ((int)draw.Granted).ToString(CultureInfo.InvariantCulture);
        string detail = value;
        if (draw.Granted <= 0)
            detail = Loc.Tr(PowerlessReason(draw));

        float fill = draw.Demand > 0 ? Math.Clamp(draw.Granted / draw.Demand, 0, 1) : 0;
        return new(Loc.Tr("Power"), fill, 0, 0, value, detail, false);
    }

    /// <summary>
    /// Why a turret draws no power: it wants some (No Power!), it is on but wants none (Inactive), or it is switched off, which zeroes its demand.
    /// </summary>
    static string PowerlessReason(Simulation.Production.PowerView draw)
    {
        if (draw.Demand > 0) return "No Power!";

        return draw.PowerOn ? "Inactive" : "Switched Off";
    }

    #endregion

    #region Rows and actions

    /// <summary>
    /// The gun of the selected turret once the simulation has published that building's inspection.
    /// </summary>
    Simulation.Combat.TurretPanelView? InspectedTurret(SelectedBuilding focus) =>
        player.Session.CurrentSnapshot.InspectedTurret is { } gun && gun.Instance == focus.Instance ? gun : null;

    /// <summary>
    /// The selected building's first door as the simulation publishes it, or null.
    /// </summary>
    internal Simulation.Locks.DoorDetail? FirstDoor(SelectedBuilding focus) =>
        player.Session.CurrentSnapshot.InspectedBuilding is { } detail && detail.Instance == focus.Instance && detail.Doors.Count > 0
            ? detail.Doors[0]
            : null;

    /// <summary>
    /// The machine the selected building's panels show: its site's (the player's, a mined rock's, a town machine's selected by its Loot order),
    /// else a town's farm or producer that a left click selected (its <c>townwork:</c> machine): the original's farm and production sections
    /// (slot 40) test no owner. Null for none. Its window opens on selection only when the player's faction owns it, else by the Loot order.
    /// </summary>
    internal Simulation.Production.MachineSnapshot? PanelMachine(SelectedBuilding focus) =>
        player.Production.Machine(focus.SiteId) ?? TownMachine(focus);

    /// <summary>
    /// The machine of a town building or layout object selected without a site: its own when it is a farm, has an output (a well, a mine, a
    /// refinery) or is a <c>ProductionBuilding</c> that makes nothing (function 1 or 4), else for a turret, generator, battery bank, research bench
    /// or crafting bench the one the simulation publishes for the selection (its own or a view of one, <c>WorldSnapshot.InspectedTownMachine</c>);
    /// null for any other, whose lines stay the UseableStuff ones (<see cref="UseableLines.AddStatsLines"/>).
    /// </summary>
    Simulation.Production.MachineSnapshot? TownMachine(SelectedBuilding focus)
    {
        if (focus.SiteId is not null) return null;

        string id = Simulation.Production.ProductionSystem.TownWorkPrefix + focus.Instance;
        var machine = player.Production.Machine(id);
        if (machine is { Farm: not null } or { Output: not null } or { Function: Data.Gameplay.Construction.MachineData.MineFunction
                or Data.Gameplay.Construction.MachineData.RefineryFunction })
            return machine;

        return player.Session.CurrentSnapshot.InspectedTownMachine is { } inspected && inspected.Site == id ? inspected : null;
    }

    /// <summary>
    /// The medical panel's rows of a selected building (its section 4, docs/game/ui-screens.md "Selected building"): the first door's <c>Door
    /// Condition</c> (<see cref="DoorConditionRow"/>), then <c>Building Condition</c> (<c>Condition</c> without doors), the construction progress as
    /// the number and its fraction of the target as the bar, then while unfinished a row per material, delivered over required. A finished town
    /// building's progress is its target times the condition code mods' damage left (<c>FixtureRegistry.Condition</c>; Meitou models no other town
    /// building damage, where the original's damaged state lowers it). A complete farm adds its crop bars
    /// after Condition, then a complete building the mods' bars (<see cref="BuildingModButtons.Rows"/>); a fuel generator's or battery's power rows
    /// come last (<see cref="AddPowerRows"/>).
    /// </summary>
    internal List<PlayerInterface.MedicalRow> BuildingRows(SelectedBuilding focus)
    {
        if (player.ModPicks.Panel(focus) is { } panel) return Ui.ModObjectPicks.Rows(panel);

        var rows = new List<PlayerInterface.MedicalRow>();
        // A rock has no site in the registry: its Condition is its record's target, complete (an Iron Resource's build materials 2).
        var door = FirstDoor(focus);
        if (door is { Record.Length: > 0 } d && BuildTarget?.Invoke(d.Record) is { } doorTarget) rows.Add(DoorConditionRow(d, doorTarget));

        var site = player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == focus.Instance);
        float? target = site?.Target ?? (focus.Record is { } record ? BuildTarget?.Invoke(record) : null);
        if (target is not { } total) return rows;
        float progress = (site?.Destroyed ?? focus.Destroyed) ? 0 : site?.Progress ?? total * TownCondition(focus);
        bool complete = site?.Complete ?? true;
        float fraction = total > 0 ? Math.Min(progress / total, 1) : 1;
        string tip = !complete ? Loc.Tr("The building is under construction and at {1,num}% completion.", (int)(fraction * 100))
            : fraction >= 1 ? Loc.Tr("The building is in good condition.") : Loc.Tr("The building is damaged.");
        var progressValue = ((int)progress).ToString(CultureInfo.InvariantCulture);
        rows.Add(Bar(Loc.Tr(door is null ? "Condition" : "Building Condition"), fraction, progressValue, tip));

        if (complete && PanelMachine(focus)?.Farm is { } farm) FarmPanel.AddRows(farm, rows);
        if (complete) rows.AddRange(ModButtons.Rows(focus));

        // A wind generator's rows (WindGeneratorBuilding::getGUIPower section 4): Wind, its share as a whole percent and the green bar; Power
        // Output, the output as an int over the rated, in the yellow layer.
        if (site is { Complete: true } && player.Production.Machine(site.Id) is { Wind: { Rated: > 0 } wind, Power: { } power })
        {
            string windTip = Loc.Tr("The current amount of wind.");

            if (wind.Range is { } range) windTip += "\n" + WindUnits.Range(range.Min, range.Max, player.SpeedUnit);

            var windShare = ((int)(wind.Share * 100)).ToString(CultureInfo.InvariantCulture) + "%";
            rows.Add(new(Loc.Tr("Wind"), wind.Share, 0, 0, windShare, "", false, windTip));

            float output = power.Demand;
            string outputTip = WindOutputTip(wind.PowerOn, output, wind.Rated, wind.Share, fraction);
            var outputValue = ((int)output).ToString(CultureInfo.InvariantCulture);
            rows.Add(new(Loc.Tr("Power Output"), 0, output / wind.Rated, 0, outputValue, "", false, outputTip));
        }

        if (complete && InspectedTurret(focus) is { } gun)
        {
            rows.Add(LoadedRow(gun));
            if (PanelMachine(focus)?.Power is { Kind: Simulation.Production.PowerKind.Consumer } draw) rows.Add(TurretPowerRow(draw));
        }

        if (site is { Complete: false })
        {
            foreach (var m in site.Materials)
            {
                float share = m.Required > 0 ? Math.Min(m.Delivered / m.Required, 1) : 1;
                string need = m.Delivered >= m.Required ? Loc.Tr("All necessary materials are ready.")
                    : Loc.Tr("{1} more 'Building Materials' will be needed to complete this construction.",
                        (m.Required - m.Delivered).ToString("0.##", CultureInfo.InvariantCulture));
                var itemName = player.Build.Services?.ShownName(m.Item) ?? m.Item;
                rows.Add(Bar(itemName, share, $"{(int)m.Delivered}/{(int)m.Required}", need));
            }
        }

        // A fuel generator's or battery's rows come after Condition and the materials, with no completion test (slot 40 FUN_1402ffeb0: 115, 153).
        if (PanelMachine(focus) is { Wind: null, Power: { Kind: not Simulation.Production.PowerKind.Consumer } pw })
            AddPowerRows(pw, rows);

        return rows;

        // The rows a DataPanel adds with a fraction (FUN_140729f90): its first float is the green layer (Kenshi_LifeBarSkin, the olive of a
        // character's health), the only one the Condition and material rows pass.
        static PlayerInterface.MedicalRow Bar(string name, float fraction, string value, string tooltip) =>
            new(name, fraction, 0, 0, value, "", false, Loc.Tr(tooltip));
    }

    /// <summary>
    /// A wind generator's <c>Power Output</c> tooltip, translated: switched off, at maximum, or why the output falls short. The original
    /// (<c>WindGeneratorBuilding::getGUIPower</c>) blames damage whenever there is any wind, so a generator at full condition in light wind
    /// read as damaged; Meitou names what lowers it, from the building's <paramref name="condition"/> and the wind's
    /// <paramref name="share"/>: damage, light wind, or both.
    /// </summary>
    internal static string WindOutputTip(bool powerOn, float output, float rated, float share, float condition)
    {
        if (!powerOn) return Loc.Tr("Power is switched off.");
        if (output > rated - 1) return Loc.Tr("Power output is at maximum.");
        if (share <= 0) return Loc.Tr("Currently not enough wind to generate any power");

        bool damaged = condition < 1;
        bool lightWind = share < 1;

        if (damaged && lightWind) return Loc.Tr("Power output is reduced by damage and light wind.");
        if (lightWind) return Loc.Tr("Power output is reduced by light wind.");

        return Loc.Tr("Power output is running at reduced efficiency due to damage.");
    }

    /// <summary>
    /// The condition code mods' damage left on a selected town building (<see cref="Simulation.WorldSnapshot.TownBuildingConditions"/>), 1 when
    /// none is kept.
    /// </summary>
    float TownCondition(SelectedBuilding focus) =>
        player.Session.CurrentSnapshot.TownBuildingConditions.GetValueOrDefault(focus.Instance, 1);

    /// <summary>
    /// The first door's <c>Door Condition</c> row (DoorStuff <c>FUN_140304120</c> section 4, <b>Verified</b>): its progress in material units as
    /// the number and over its target as the green bar (at most 1); at 0 or more "The door is in good condition.", below (the breaking blow's excess)
    /// the number in Title and "The door is damaged.".
    /// </summary>
    static PlayerInterface.MedicalRow DoorConditionRow(Simulation.Locks.DoorDetail door, float target)
    {
        float progress = door.Progress * target;
        var value = ((int)progress).ToString(CultureInfo.InvariantCulture);
        float fraction = Math.Clamp(door.Progress, 0, 1);
        return progress >= 0
            ? new(Loc.Tr("Door Condition"), fraction, 0, 0, value, "", false, Loc.Tr("The door is in good condition."))
            : new(Loc.Tr("Door Condition"), fraction, 0, 0, TooltipRuntime.TitleTag + value, "", false, Loc.Tr("The door is damaged."));
    }

    /// <summary>
    /// A fuel generator's or battery's section 4 rows (<c>UseableStuff::getGUIPower</c> <c>FUN_140307bf0</c>, <b>Verified</b>), all in the
    /// yellow layer: a battery's <c>Power In</c>, <c>Power Out</c> and <c>Power Stored</c>, a generator's <c>Power Output</c> and
    /// <c>Fuel Consumption</c>.
    /// </summary>
    static void AddPowerRows(Simulation.Production.PowerView pw, List<PlayerInterface.MedicalRow> rows)
    {
        if (pw.Kind == Simulation.Production.PowerKind.Battery)
        {
            AddBatteryRows(pw, rows);
            return;
        }

        if (pw.Rated <= 0) return;

        rows.Add(PowerOutputRow(pw));
        rows.Add(FuelConsumptionRow(pw.Usage));
    }

    /// <summary>
    /// A battery's rows: what it takes this tick (charging, negative while it drains) and what it gives, each over its rated output, then its
    /// charge over its capacity now (<c>FUN_140297650</c>).
    /// </summary>
    static void AddBatteryRows(Simulation.Production.PowerView pw, List<PlayerInterface.MedicalRow> rows)
    {
        float drain = Math.Max(0, -pw.Granted);
        rows.Add(YellowBar("Power In", pw.Granted, pw.Rated, "If the battery is charging this is the amount of power it is consuming."));
        rows.Add(YellowBar("Power Out", drain, pw.Rated, "The power output when the battery is in use and being drained."));
        rows.Add(YellowBar("Power Stored", pw.Charge, pw.Store, "The amount of power currently stored in the battery for use in emergencies."));
    }

    /// <summary>
    /// A fuel generator's <c>Power Output</c>: its output now over its rated output, and why it falls short (switched off, damage, no fuel).
    /// </summary>
    static PlayerInterface.MedicalRow PowerOutputRow(Simulation.Production.PowerView pw)
    {
        string tip = !pw.PowerOn ? "Power is switched off."
            : pw.Output > pw.Rated - 1 ? "Power output is running at maximum."
            : pw.Fueled ? "Power output is running at reduced efficiency due to damage."
            : "Currently out of fuel, so power output is zero";
        return YellowBar("Power Output", pw.Output, pw.Rated, tip);
    }

    /// <summary>
    /// A fuel generator's <c>Fuel Consumption</c> (slot 167, its load): the rate x 100 as a bare number and the rate as the bar.
    /// </summary>
    static PlayerInterface.MedicalRow FuelConsumptionRow(float rate)
    {
        int percent = (int)(rate * 100);
        string value = percent.ToString(CultureInfo.InvariantCulture);
        string tip = Loc.Tr("Fuel is being burned at {1,num}% speed. It will be used up more slowly when less power is being used", percent);
        return new(Loc.Tr("Fuel Consumption"), 0, rate, 0, value, "", false, tip);
    }

    /// <summary>
    /// A power row: the amount as an int and over <paramref name="full"/> as the yellow layer (none when that is 0), with its translated tooltip.
    /// </summary>
    static PlayerInterface.MedicalRow YellowBar(string name, float amount, float full, string tooltip)
    {
        string value = ((int)amount).ToString(CultureInfo.InvariantCulture);
        float fraction = full > 0 ? amount / full : 0;
        return new(Loc.Tr(name), 0, fraction, 0, value, "", false, Loc.Tr(tooltip));
    }

    /// <summary>
    /// Whether a building of the player's is open to the public: a site's flag; a town building's as the player set it, else as its state reads
    /// (<c>is public day</c>, Building+0xc8).
    /// </summary>
    static bool PublicOf(SelectedBuilding focus, Simulation.Construction.BuildingSnapshot? site, Simulation.Locks.BuildingDetail? detail) =>
        site?.Public ?? detail?.Public ?? focus.PublicDay;

    /// <summary>
    /// Whether someone else's building is open to the public by day: as its residents' template set it (the original writes the template's
    /// <c>public day</c> over the building's flag when the squad is housed, which is what the residents' AI reads), else as its level state reads.
    /// </summary>
    static bool PublicDayOf(SelectedBuilding focus, Simulation.Locks.BuildingDetail? detail) => detail?.ResidentsPublic ?? focus.PublicDay;

    /// <summary>
    /// Whether the selected building's record has an interior (a house, not a piece of furniture, a rock or a wall).
    /// </summary>
    bool HasInterior(SelectedBuilding focus) => focus.Record is { } record && DataOf(record) is { HasInterior: true };

    /// <summary>
    /// Whether the selected building's record carries a gun turret, known from the record before the simulation publishes the gun.
    /// </summary>
    bool IsTurret(SelectedBuilding focus) => focus.Record is { } record && DataOf(record) is { HasGunTurret: true };

    /// <summary>
    /// The panel's own buttons on a selected building of the player's: Dismantle (after the original's "Are you sure?"), pause, upgrade, downgrade,
    /// the doors, their locks and Open to public.
    /// </summary>
    internal void BuildingAction(string action, string argument = "")
    {
        if (BuildingFocus() is not { } focus) return;
        if (action == "building-shop")
        {
            player.FactionWindow.Clans.Shop(focus.Instance);
            return;
        }

        if (action == "building-sign")
        {
            player.InterfaceSounds.Sound("General_Click");
            player.ShopSignPicker.Open(focus.Instance);
            return;
        }

        if (Gifts.Press(action, focus.Instance)) return;
        if (Reclaims.Press(action, focus.Instance)) return;
        if (Leases.Press(action, focus.Instance)) return;
        if (InnRentals.Press(action, argument, focus.Instance)) return;

        var detail = player.Session.CurrentSnapshot.InspectedBuilding is { } d && d.Instance == focus.Instance ? d : null;
        if (action == "building-buy" && detail?.SalePrice is { } price)
        {
            string instance = focus.Instance;
            player.InterfaceSounds.Sound("General_Click");
            player.Confirm(focus.Name, Loc.Tr("Do you want to buy this building for c.{1,num}?", price),
                () => player.Say(new Simulation.Locks.BuyBuilding(instance, price) { Tick = player.Session.CommandTick }), yes: "Yes", cancel: "No");
            return;
        }

        if (action == "building-dismantle" && OwnCamp(focus) is { } camp)
        {
            DismantleCamp("Dismantle", camp.Id);
            return;
        }

        if (action == "building-clear-camp")
        {
            if (CampRound(focus) is { } round) DismantleCamp("Clear camp", round.Id);
            return;
        }

        if (focus.SiteId is null && detail is { Owned: true })
        {
            // A town building the player owns: its doors and the entry privacy control.
            TownBuildingAction(focus, detail, action, argument);
            return;
        }

        if (focus.SiteId is not { } id || Simulation.Production.ProductionSystem.IsNatural(id)) return;

        SiteAction(id, action, argument);
    }

    /// <summary>
    /// The doors, their locks, entry privacy and rename action of a town building the player owns.
    /// </summary>
    void TownBuildingAction(SelectedBuilding focus, Simulation.Locks.BuildingDetail detail, string action, string argument)
    {
        if (action == "building-doors")
        {
            player.Say(new Simulation.Locks.ToggleDoorsOrder(focus.Instance) { Tick = player.Session.CommandTick });
        }
        else if (action == "building-locks")
        {
            player.Say(new Simulation.Locks.ToggleDoorLocksOrder(focus.Instance) { Tick = player.Session.CommandTick });
        }
        else if (action == "building-public")
        {
            player.InterfaceSounds.Sound("General_Click");
            var current = EntryAccessOf(focus, null, detail);
            var next = NextEntryTier(argument, current);
            player.Say(new Simulation.Construction.SetSiteAccessTier(focus.Instance, Simulation.Construction.AccessTarget.Entry, next)
            {
                Tick = player.Session.CommandTick,
            });
        }
        else if (action == "building-rename" && detail is { Bed: null, Lock: null })
        {
            player.InterfaceSounds.Sound("General_Click");
            player.RenameBuildingDialog.Ask(focus.Instance, LiveWorldInfo(focus, detail).Name);
        }
    }

    /// <summary>
    /// The buttons of a site of the player's: upgrade, downgrade, privacy tiers, rename, dismantle, the machines, pause and doors.
    /// </summary>
    void SiteAction(string id, string action, string argument)
    {
        var site = player.Session.CurrentSnapshot.Buildings.FirstOrDefault(s => s.Id == id);

        // Rename, dismantle and pause are the owning faction's alone.
        bool own = site is not null && site.Owner == player.Viewer.Faction;
        if (action == "building-upgrade") player.Say(new Simulation.Construction.UpgradeSite(id) { Tick = player.Session.CommandTick });
        else if (action == "building-downgrade") player.Say(new Simulation.Construction.DowngradeSite(id) { Tick = player.Session.CommandTick });
        else if (action == "building-public" && site is not null)
        {
            player.InterfaceSounds.Sound("General_Click");
            var next = NextEntryTier(argument, site.EntryAccess);
            player.Say(new Simulation.Construction.SetSiteAccessTier(id, Simulation.Construction.AccessTarget.Entry, next)
            {
                Tick = player.Session.CommandTick,
            });
        }
        else if (action == "building-public-use" && own && site is not null)
        {
            player.InterfaceSounds.Sound("General_Click");
            var next = ParseOrCycleTier(argument, site.UseAccess);
            player.Say(new Simulation.Construction.SetSiteAccessTier(id, Simulation.Construction.AccessTarget.Use, next)
            {
                Tick = player.Session.CommandTick,
            });
        }
        else if (action == "building-trade-access" && own && site is not null)
        {
            player.InterfaceSounds.Sound("General_Click");
            var next = ParseOrCycleTier(argument, site.TradeAccess);
            player.Say(new Simulation.Construction.SetSiteAccessTier(id, Simulation.Construction.AccessTarget.Trade, next)
            {
                Tick = player.Session.CommandTick,
            });
        }
        else if (action == "building-shop-stock" && own && site is { Complete: true }
            && player.Production.Machine(id) is { IsStorage: true, HasStorage: true } shopStorage)
        {
            player.InterfaceSounds.Sound("General_Click");
            player.Say(new Simulation.Production.SetStorageShopStock(id, !shopStorage.ShopStock) { Tick = player.Session.CommandTick });
        }

        if (action == "building-rename" && own && site is not null)
        {
            player.InterfaceSounds.Sound("General_Click");
            var detail = player.Session.CurrentSnapshot.InspectedBuilding is { } d && d.Instance == id ? d : null;
            player.RenameBuildingDialog.Ask(id, site.CustomName ?? detail?.CustomName ?? player.Build.ShownSiteName(site));
        }
        else if (action == "building-dismantle" && own && site is { LevelPlacement: null, TownBuilt: false })
        {
            // Slot 84 (FUN_14054db30): with furniture in it the furniture warning, else "Are you sure?"; Yes dismantles it at once
            // (Building::confirmDismantle).
            bool furnished = player.Session.CurrentSnapshot.Buildings.Any(b => b.Parent == id);
            var warning = furnished ? "Dismantling this building will destroy all furniture.\nDo you want to continue?" : "Are you sure?";
            player.Confirm("Dismantle", warning,
                () => player.Say(new Simulation.Construction.ConfirmDismantle(id) { Tick = player.Session.CommandTick }));
        }
        else if (action is "machine-power" or "machine-battery" && player.Production.Machine(id) is { Power: { } pw } machine)
        {
            // A click flips the toggle, sets the Generator switch and posts UI_Generator (vfunc 161, FUN_140297a60).
            bool on = action == "machine-power" ? !(machine.Wind?.PowerOn ?? pw.PowerOn) : !pw.GetsBattery;
            player.InterfaceSounds.Sound("UI_Generator", "Generator", on ? "On" : "Off");
            player.Say(action == "machine-power"
                ? new Simulation.Production.SetMachinePower(id, PowerOn: on) { Tick = player.Session.CommandTick }
                : new Simulation.Production.SetMachinePower(id, GetsBattery: on) { Tick = player.Session.CommandTick });
        }
        else if (action == "machine-incinerate") player.Production.Incinerate(id);
        else if (action is "building-put-priority" or "building-take-priority" && player.Production.Machine(id) is { IsStorage: true } storage)
            SetPriority(id, storage, action == "building-put-priority", player.SlowModifier);
        else if (action == "building-pause" && own && site is { Complete: false })
            player.Say(new Simulation.Construction.PauseSite(id, !site.Paused) { Tick = player.Session.CommandTick });
        else if (action == "building-doors") player.Say(new Simulation.Locks.ToggleDoorsOrder(id) { Tick = player.Session.CommandTick });
        else if (action == "building-locks") player.Say(new Simulation.Locks.ToggleDoorLocksOrder(id) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// A right press on the HUD control <paramref name="action"/> names: a storage's Put or Take priority button goes one level down (a left
    /// click raises it). False for any other control.
    /// </summary>
    internal bool PriorityRightClick(string action)
    {
        if (action.StartsWith("meitou:", StringComparison.Ordinal)) action = action["meitou:".Length..];
        if (action is not ("building-put-priority" or "building-take-priority")) return false;
        if (BuildingFocus()?.SiteId is not { } id || player.Production.Machine(id) is not { IsStorage: true } storage) return false;

        SetPriority(id, storage, action == "building-put-priority", down: true);
        return true;
    }

    /// <summary>
    /// Whether four-tier Clans access controls apply (connected Clans server).
    /// </summary>
    bool ClansAccess() => Ui.PlotsTab.ClansMode(player, player.Session.CurrentSnapshot);

    /// <summary>
    /// Next entry access tier for a building's Open to public control: four-tier dropdown/cycle in Clans mode, two-state Public/Private toggle in
    /// single player and Co-op.
    /// </summary>
    Data.Gameplay.AccessTier NextEntryTier(string argument, Data.Gameplay.AccessTier current)
    {
        if (ClansAccess())
            return ParseOrCycleTier(argument, current);

        return current == Data.Gameplay.AccessTier.Public ? Data.Gameplay.AccessTier.Private : Data.Gameplay.AccessTier.Public;
    }

    /// <summary>
    /// Parses an explicit <see cref="Data.Gameplay.AccessTier"/> index from a Meitou dropdown selection, or cycles to the next tier for a Faithful
    /// UI button press.
    /// </summary>
    static Data.Gameplay.AccessTier ParseOrCycleTier(string argument, Data.Gameplay.AccessTier current)
    {
        if (argument.Length > 0 && int.TryParse(argument, CultureInfo.InvariantCulture, out int idx)
            && Enum.IsDefined((Data.Gameplay.AccessTier)idx))
            return (Data.Gameplay.AccessTier)idx;

        return (Data.Gameplay.AccessTier)(((int)current + 1) % 4);
    }

    /// <summary>
    /// A press of a storage's Put or Take priority button: the next level up, or down (<paramref name="down"/>), with the click sound.
    /// </summary>
    void SetPriority(string id, Simulation.Production.MachineSnapshot storage, bool put, bool down)
    {
        var use = put ? Simulation.Items.StorageUse.Put : Simulation.Items.StorageUse.Take;
        var level = NextPriority(put ? storage.PutPriority : storage.TakePriority, down);
        player.InterfaceSounds.Sound("General_Click");
        player.Say(new Simulation.Production.SetStoragePriority(id, use, level) { Tick = player.Session.CommandTick });
    }

    #endregion
}
