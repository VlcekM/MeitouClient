using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui;

/// <summary>
/// What a right click does with a town's machine that characters operate or that runs alone (docs/game/ui-input.md "Context menu verbs", the Building
/// row): a building of the town (a farm, a mine, a refinery) or a piece of a house's furniture (a cooking stove, a hemp processor, a generator),
/// which the original makes a building of its own (docs/game/buildings-production.md "NPC town machines"), also one worked by hand that makes
/// nothing (<see cref="MachineData.IsProductlessInTown"/>). With characters selected the pointer over one is the class's (<c>mine</c> for function
/// 1 or 27, else <c>use</c>); a quick right click operates it (87, <see cref="OperateOrder"/> on its <c>townwork:</c> site, with Shift the
/// Operating machine job); held, the menu offers Use and, if it has an inventory, Loot (26): the selection walks to it and its window opens beside
/// the character's inventory, where what is taken from it is marked stolen from the town's faction (a Theft only with an owner character, a
/// resident of the building it stands in: none for a well, a farm or a rain collector outdoors). An automatic one (max operators 0, an automatic
/// well) has no Use: Loot takes its place, for the quick click too (the original's Auto-Haul 152 there is not made for a town machine). A corpse
/// disposal takes order 136. A bench with a storage grid is picked as a container (<see cref="IsBench"/>).
/// </summary>
sealed class TownMachineUse(PlayerInterface player)
{
    /// <summary>
    /// A town's machine under the pixel: its building's key or layout object's id, its record's data (null without the towns' data), whether it is a
    /// corpse disposal, what the selection panel shows of it once its window opens, and the ray distance.
    /// </summary>
    internal sealed record Hit(string Key, MachineData? Data, bool CorpseDisposal, BuildingSelection.SelectedBuilding Shown, float T)
    {
        /// <summary>
        /// The site id of its machine (<see cref="ProductionSystem.TownWorkId"/>).
        /// </summary>
        public string Site => ProductionSystem.TownWorkPrefix + Key;

        /// <summary>
        /// Whether it runs with no operator (raw max operators 0).
        /// </summary>
        public bool Automatic => Data is { IsAutomatic: true };
    }

    #region Picking

    /// <summary>
    /// The nearest town machine under the pixel, before the ground: a building of the town (<see cref="AloneAt"/>) or a piece of a house's furniture,
    /// met as a click that selects it does (<see cref="BuildingSelection.PieceRayT"/>).
    /// </summary>
    internal Hit? PickAt(Vector2 pixel)
    {
        if (player.Ray(pixel) is not { } ray || player.Build.Services is not { } host) return null;

        var (limit, terrain) = player.Picking.PickReach(ray.Origin, ray.Direction);
        float bestT = limit;
        (BuildingPlacement Building, WorldBuildingInfo Info, Vector2[] Hull, float Y)? alone = null;
        (TownPiece Piece, BuildingPlacement House)? inside = null;
        Simulation.Construction.BuildingSnapshot? campHit = null;
        foreach (var candidate in host.Placement.StaticAlong(ray.Origin, ray.Direction, limit))
        {
            var b = candidate.Placement;
            if (player.LevelEditorPanel.Services?.IsCleared(b.Key) == true) continue;

            if (AloneAt(host, ray, candidate, terrain, bestT) is { } hit)
                (alone, inside, campHit, bestT) = ((b, hit.Info, hit.Hull, hit.Y), null, null, hit.T);

            foreach (var piece in host.MachinePieces(b))
            {
                if (player.BuildingSelection.PieceRayT(ray, b.Key, piece, bestT, terrain) is { } t)
                    (alone, inside, campHit, bestT) = (null, (piece, b), null, t);
            }
        }

        foreach (var camp in player.Session.CurrentSnapshot.NestBuildings)
        {
            var data = player.BuildingSelection.Useable.DataOf(camp.Record);
            if (data is not { OperableInTown: true } and not { Function: TownBuildings.CorpseDisposalFunction }) continue;

            if (player.BuildingSelection.CampRayT(ray, camp, bestT) is { } t)
                (alone, inside, campHit, bestT) = (null, null, camp, t);
        }

        if (campHit is { } campFound) return CampHit(host, campFound, bestT);
        if (inside is { } found) return PieceHit(host, found.Piece, found.House, bestT);

        return alone is { } a ? AloneHit(a.Building, a.Info, a.Hull, a.Y, bestT) : null;
    }

    /// <summary>
    /// Where the ray meets <paramref name="candidate"/> before <paramref name="before"/> when it is a standing machine or corpse disposal of a town:
    /// what the panel shows of it, its placed hull, base height and ray distance; else null. A farm (no collision) is picked by its plot, any other
    /// on its collision, as a level building is (<see cref="BuildingSelection.PickBuildingAt"/>).
    /// </summary>
    (WorldBuildingInfo Info, Vector2[] Hull, float Y, float T)? AloneAt(BuildServices host, (Vector3 Origin, Vector3 Direction) ray,
        PlacedBuilding candidate, float? terrain, float before)
    {
        var b = candidate.Placement;
        float y = b.WorldY ?? player.Ground(b.Position.X, b.Position.Z) + b.Position.Y;
        var hull = candidate.Footprint.Place(b.Position, b.Rotation);
        float? hit = candidate.Plot
            ? WorldPicking.PlotT(ray, hull, terrain)
            : player.Picking.BuildingRayT(ray, hull, candidate.Footprint.YMin, candidate.Footprint.YMax, b.BuildingId, b.Position, y, b.Rotation);
        if (hit is not { } t || t >= before || player.Hidden(ray, t)) return null;

        return host.WorldInfo(b) is { Destroyed: false } info && (info.Machine || info.CorpseDisposal) ? (info, hull, y, t) : null;
    }

    /// <summary>
    /// The hit on the town building <paramref name="b"/>.
    /// </summary>
    Hit AloneHit(BuildingPlacement b, WorldBuildingInfo info, Vector2[] hull, float y, float t)
    {
        var shown = new BuildingSelection.SelectedBuilding(info.Name, info.Type, info.Owner, info.Town, ProductionSystem.TownWorkPrefix + b.Key,
            b.Key, new Vector3(b.Position.X, y, b.Position.Z), hull, info.PublicDay, info.PublicNight, b.BuildingId, info.Destroyed);
        return new Hit(b.Key, player.BuildingSelection.Useable.DataOf(b.BuildingId), info.CorpseDisposal, shown, t);
    }

    /// <summary>
    /// The hit on the piece <paramref name="piece"/> of <paramref name="house"/>'s furniture.
    /// </summary>
    Hit PieceHit(BuildServices host, TownPiece piece, BuildingPlacement house, float t)
    {
        var data = player.BuildingSelection.Useable.DataOf(piece.RecordId);
        var shown = BuildingSelection.PieceBuilding(host, piece, house, ProductionSystem.TownWorkPrefix + piece.Id);
        return new Hit(piece.Id, data, data is { Function: TownBuildings.CorpseDisposalFunction }, shown, t);
    }

    /// <summary>
    /// The hit on the standing camp building <paramref name="camp"/> (e.g. a nest's or town's public campfire).
    /// </summary>
    Hit CampHit(BuildServices host, Simulation.Construction.BuildingSnapshot camp, float t)
    {
        var data = player.BuildingSelection.Useable.DataOf(camp.Record);
        var shown = player.BuildingSelection.CampBuilding(host, camp, ProductionSystem.TownWorkPrefix + camp.Id);
        return new Hit(camp.Id, data, data is { Function: TownBuildings.CorpseDisposalFunction }, shown, t);
    }

    #endregion

    #region Pointer and orders

    /// <summary>
    /// A right press on a town machine with characters selected: released before the hold time it operates it, held longer it opens the menu (true:
    /// taken).
    /// </summary>
    internal bool Press(Vector2 p)
    {
        if (player.SelectedIds().Count == 0 || PickAt(p) is not { } hit) return false;

        if (hit.CorpseDisposal)
        {
            void DisposeHere() => player.Production.DisposeCorpse(player.SelectedIds(), hit.Key);
            ContextMenuWindow.ContextMenu? DisposalMenu(Vector2 at) =>
                player.ContextMenuWindow.Menu(hit.Shown.Name, at, [("Corpse Disposal", DisposeHere)]);

            Action disposeQuick = () => player.Production.DisposeCorpse(player.SelectedIds(), hit.Key, clicked: true);
            if (!player.ContextMenuWindow.ContextPressOn(p, DisposalMenu, disposeQuick)) disposeQuick();
            return true;
        }

        ContextMenuWindow.ContextMenu? Menu(Vector2 at) => player.ContextMenuWindow.Menu(hit.Shown.Name, at, Verbs(hit));

        Action quick = hit.Automatic ? () => Loot(hit) : () => Use(hit.Site, clicked: true);
        if (!player.ContextMenuWindow.ContextPressOn(p, Menu, quick)) quick();
        return true;
    }

    /// <summary>
    /// The pointer over the town machine under the pixel: <c>mine</c> over a machine of function 1 or 27 (a farm, a mine), else <c>use</c>; null over
    /// none.
    /// </summary>
    internal string? Pointer(Vector2 p)
    {
        if (PickAt(p) is not { } hit) return null;
        if (hit.CorpseDisposal) return "use";

        return hit.Data?.Function is MachineData.MineFunction or MachineData.NaturalMineFunction ? "mine" : "use";
    }

    /// <summary>
    /// The menu's verbs: Use (87), then Loot (26) when it has an inventory; an automatic machine's Loot alone.
    /// </summary>
    List<(string Caption, Action Give)> Verbs(Hit hit)
    {
        var verbs = new List<(string, Action)>();
        if (!hit.Automatic) verbs.Add(("Use", () => Use(hit.Site)));
        if (hit.Data is { OpensInventory: true }) verbs.Add(("Loot", () => Loot(hit)));
        return verbs;
    }

    /// <summary>
    /// The selection operates the machine (with Shift as the Operating machine job); <paramref name="clicked"/>: a quick right click gave it.
    /// </summary>
    void Use(string site, bool clicked = false) => player.Say(player.SlowModifier
        ? new AddJob(player.SelectedIds(), TaskType.OperateMachinery, site) { Tick = player.Session.CommandTick }
        : new OperateOrder(player.SelectedIds(), site) { Tick = player.Session.CommandTick, Clicked = clicked });

    /// <summary>
    /// The selection walks to the machine, whose window then opens beside the character's inventory, the town building or piece selected as its
    /// machine.
    /// </summary>
    void Loot(Hit hit) => player.Build.OpenMachineWindow(hit.Site, hit.Shown);

    /// <summary>
    /// Whether <paramref name="container"/> is a town's bench characters operate (a research bench, a container by its storage grid).
    /// </summary>
    internal bool IsBench(ContainerSpot container) => player.Build.Services?.IsTownBench(container) == true;

    /// <summary>
    /// The selection operates the bench <paramref name="container"/> is (<see cref="IsBench"/>), as any other town machine.
    /// </summary>
    internal void UseBench(ContainerSpot container, bool clicked = false) => Use(ProductionSystem.TownWorkPrefix + container.Id, clicked);

    #endregion
}
