using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Publishing;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The host's side of player construction (docs/simulation.md "Buildings", "Host seam: snapshot diff"): the snapshot's <see
/// cref="WorldSnapshot.Buildings"/> are diffed by id whenever <see cref="WorldSnapshot.VisibleBuildingsRevision"/> changes. A new site goes into the
/// renderer's runtime placements and, when it qualifies, the navmesh overlay; a removed one leaves both; a completed one enters the navmesh and
/// lights its lamps. The scaffold of a site that is not finished is read from <c>Progress / Target</c> every frame. The loaded nests' buildings (<see
/// cref="WorldSnapshot.NestBuildings"/>) go through the same diff as complete sites.
/// </summary>
sealed class BuildingSync(GameHost host)
{
    #region Site overlays

    /// <summary>
    /// The epoch of the world the shown sites belong to: a new one (a loaded save, a new game) drops them all first (<see cref="ForgetBuildings"/>).
    /// </summary>
    long _buildingsWorld;
    /// <summary>
    /// A world whose navmesh runtime overlay was already seeded before its swap (<see cref="AdoptPreparedNav"/>), so <see cref="ForgetBuildings"/>
    /// keeps <c>Nav.Runtime</c> intact instead of tearing down and rebuilding it.
    /// </summary>
    World? _navPreparedFor;
    /// <summary>
    /// The revision of the player buildings last shown.
    /// </summary>
    long _buildingsRevision = -1;

    /// <summary>
    /// Last immutable server list actually applied to the overlays. A send may skip any number of intermediate publishes.
    /// </summary>
    BlockList<BuildingSnapshot>? _appliedSites;

    /// <summary>
    /// Positions changed since the previous server diff, in registry order.
    /// </summary>
    readonly List<int> _changedSites = [];

    /// <summary>
    /// Nest buildings take precedence over a site of the same id.
    /// </summary>
    readonly HashSet<string> _nestIds = new(StringComparer.Ordinal);

    /// <summary>
    /// Overlays that also depend on a level record or a prepared navigation placement outside the snapshot.
    /// </summary>
    readonly List<BuildingSnapshot> _external = [];

    /// <summary>
    /// Scratch for a full overlay comparison, reused across changes to camps and removals.
    /// </summary>
    readonly Dictionary<string, BuildingSnapshot> _currentSites = new(StringComparer.Ordinal);

    /// <summary>
    /// Buildings leaving and entering navigation in this batch.
    /// </summary>
    readonly List<string> _navRemoves = [];

    /// <summary>
    /// Placements entering navigation, in snapshot order.
    /// </summary>
    readonly List<BuildingPlacement> _navAdds = [];

    /// <summary>
    /// The world epoch and revision of <see cref="WorldSnapshot.MapFeatureEdits"/> last synchronized into <see cref="MapFeatureFile.Shared"/>.
    /// </summary>
    long _mapFeaturesWorld, _mapFeaturesRevision = -1;

    /// <summary>
    /// The world epoch and revision of <see cref="WorldSnapshot.FogVolumeEdits"/> last synchronized into <see cref="Editor.LevelEditorFog"/>.
    /// </summary>
    long _fogWorld, _fogRevision = -1;

    /// <summary>
    /// The camp buildings last shown. Each client sees its own zones, which can change without a new server revision.
    /// </summary>
    IReadOnlyList<BuildingSnapshot>? _nestBuildings;

    /// <summary>
    /// The debris list for the visible zones, independent of the buildings list.
    /// </summary>
    IReadOnlyList<NestMesh>? _nestMeshes;

    /// <summary>
    /// What the overlays were last told, by instance id: the sites and nest buildings shown, as of their last snapshot.
    /// </summary>
    internal readonly Dictionary<string, BuildingSnapshot> ShownBuildings = new(StringComparer.Ordinal);
    /// <summary>
    /// The ids of the nest debris meshes put into the runtime item placements (<see cref="NestMeshId"/>).
    /// </summary>
    readonly HashSet<string> _shownNestMeshes = new(StringComparer.Ordinal);
    /// <summary>
    /// The sites in the navmesh overlay, with lamps lit, and with their effects running, by instance id.
    /// </summary>
    readonly HashSet<string> _navBuildings = new(StringComparer.Ordinal), _litBuildings = new(StringComparer.Ordinal),
        _effectBuildings = new(StringComparer.Ordinal);
    /// <summary>
    /// Each unfinished site's construction look (<see cref="ConstructionLook"/>) handed to the object renderer, by id; filled again every frame.
    /// </summary>
    readonly Dictionary<string, float> _constructionLook = new(StringComparer.Ordinal);
    /// <summary>
    /// The build fields of every BUILDING by id, read on first use (<see cref="BuildData"/>).
    /// </summary>
    Dictionary<string, BuildingBuildData>? _buildData;

    /// <summary>
    /// The build fields of every BUILDING, by id (read once from the game database).
    /// </summary>
    internal Dictionary<string, BuildingBuildData> BuildData() =>
        _buildData ??= host.Scene.Database is { } db ? BuildingBuildData.LoadAll(db)
            .GroupBy(b => b.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal) : [];

    /// <summary>
    /// Marks <paramref name="world"/> as having its navmesh runtime state already seeded before its swap so the first <see cref="UpdateBuildings"/>
    /// reconciles without clearing <c>Nav.Runtime</c>.
    /// </summary>
    internal void AdoptPreparedNav(World world) => _navPreparedFor = world;

    /// <summary>
    /// Once a frame, before the world is drawn. When <paramref name="visual"/> is false (an unwatched dedicated server), only the navmesh-syncing
    /// steps run; renderer-only overlays, shop signs, doors, rotors, turrets, ground items, corpse flies and farm crops are skipped.
    /// </summary>
    internal void UpdateBuildings(bool visual = true)
    {
        // Wait while a scene load is in flight: between SwapInSave and SettleNewWorld the new world's snapshot is still empty, and during navmesh
        // staging the runtime overlay already belongs to the incoming world.
        if (host.Transitions.ActiveSceneLoad is not null || host.GameOptions.GraphicsStudio is not null) return;

        if (_buildingsWorld != host.Session.Epoch)
        {
            // A new world (a loaded save, a new game): the old world's sites go, the new one's first snapshot carries all of its own.
            bool keepNav = ReferenceEquals(_navPreparedFor, (host.Session as WorldSession)?.World);
            _navPreparedFor = null;
            ForgetBuildings(keepNav);
            _buildingsWorld = host.Session.Epoch;
            // The old world's level edits leave the level data, the loaded save's own (if any) are put back.
            host.LevelEditorHost.LevelEditsFollowWorld();
            host.LevelEditorHost.ReplayPending();
        }
        var snapshot = host.Session.CurrentSnapshot;
        host.TownChanges.UpdateRuins(snapshot);
        host.TownChanges.UpdateEmptiedHouses(snapshot);
        UpdateFoliageTowns(snapshot);
        UpdateMapFeatures(snapshot);
        UpdateFogVolumes(snapshot);
        if (snapshot.VisibleBuildingsRevision != _buildingsRevision || !ReferenceEquals(snapshot.NestBuildings, _nestBuildings))
        {
            DiffBuildings(snapshot, visual);
            _buildingsRevision = snapshot.VisibleBuildingsRevision;
            _nestBuildings = snapshot.NestBuildings;
        }

        if (!visual) return;

        host.ShopSigns.Update(snapshot);
        if (!ReferenceEquals(snapshot.NestMeshes, _nestMeshes))
        {
            DiffNestMeshes(snapshot);
            _nestMeshes = snapshot.NestMeshes;
        }

        host.CorpseFlies.UpdateCorpseFlies();
        UpdateLampPower(snapshot);
        host.GroundItemSync.UpdateGroundItems(snapshot);
        UpdateDoors();
        UpdateTurretPoses(snapshot);
        UpdateRotors(snapshot);
        host.FarmCrops.UpdateFarms(snapshot);
        if (host.ObjectSpace is not { } objects) return;
        _constructionLook.Clear();
        foreach (var site in snapshot.Buildings)
            if (!site.Complete && !site.Destroyed && !site.Hibernated) _constructionLook[site.Id] = ConstructionLook(site);
        objects.Construction = _constructionLook.Count == 0 ? null : _constructionLook;
    }

    /// <summary>
    /// Synchronizes <see cref="MapFeatureFile.Shared"/> with <see cref="WorldSnapshot.MapFeatureEdits"/> whenever the world epoch or map feature
    /// revision changes, notifying the object renderer and navmesh only for zones whose feature lists actually changed.
    /// </summary>
    void UpdateMapFeatures(WorldSnapshot snapshot)
    {
        if (_mapFeaturesWorld == host.Session.Epoch && snapshot.MapFeatureEditsRevision == _mapFeaturesRevision) return;

        _mapFeaturesWorld = host.Session.Epoch;
        _mapFeaturesRevision = snapshot.MapFeatureEditsRevision;
        foreach (var zone in MapFeatureFile.Shared(host.Install).SyncEdits(snapshot.MapFeatureEdits))
        {
            host.ObjectSpace?.FeaturesChanged(zone);
            host.Nav?.FeaturesChanged(zone);
        }
    }

    /// <summary>
    /// Synchronizes <see cref="Editor.LevelEditorFog"/> with <see cref="WorldSnapshot.FogVolumeEdits"/> whenever the world epoch or fog revision
    /// changes.
    /// </summary>
    void UpdateFogVolumes(WorldSnapshot snapshot)
    {
        if (_fogWorld == host.Session.Epoch && snapshot.FogVolumeEditsRevision == _fogRevision) return;

        _fogWorld = host.Session.Epoch;
        _fogRevision = snapshot.FogVolumeEditsRevision;
        host.LevelEditorHost.Fog.SyncFromSnapshot(snapshot.FogVolumeEditsActive ? snapshot.FogVolumeEdits : null);
    }

    /// <summary>
    /// A lit building's lamps burn at its machine's slot 109 (<see cref="LampPower"/>): dark while switched off or without supply
    /// (docs/formats/lights.md "When a light is on").
    /// </summary>
    void UpdateLampPower(WorldSnapshot snapshot)
    {
        if (host.ActiveLamps is not { } lamps || _litBuildings.Count == 0) return;

        foreach (var m in snapshot.Machines)
            if (m.Power is { Kind: Simulation.Production.PowerKind.Consumer } && _litBuildings.Contains(m.Site))
                lamps.SetRuntimePower(m.Site, LampPower(m), FirePower(m));
    }

    /// <summary>
    /// A machine's slot 109 (<c>FUN_140296e00</c>) as the lamps' power scale: 0 while inactive (slot 164), else its power share x health. The share
    /// is the machine's own (<c>EfficiencyView.Power</c>), which stays 0 for a switched-off lamp whose draw the frame no longer lists.
    /// </summary>
    internal static float LampPower(Simulation.Production.MachineSnapshot m) =>
        m.Efficiency is { Active: true } ? FirePower(m) : 0;

    /// <summary>
    /// As <see cref="LampPower"/> whatever the hour (slot 164 is a torch post's "not daytime"), for a fire kept lit by day
    /// (<see cref="Rendering.Objects.DayFires"/>).
    /// </summary>
    static float FirePower(Simulation.Production.MachineSnapshot m) => m.Efficiency is { } e ? e.Power * e.Health : 0;

    /// <summary>
    /// The outposts the foliage placer was last given.
    /// </summary>
    IReadOnlyList<Simulation.Production.OutpostSnapshot>? _foliageOutposts;
    /// <summary>
    /// The navmesh, database (and its version, which the outposts' range is read from) <see cref="_foliageOutposts"/> were given
    /// with: a change of any gives the towns again.
    /// </summary>
    (Simulation.Navigation.NavSystem? Nav, Meitou.Data.GameDatabase? Db, int DbVersion) _foliageKey;

    /// <summary>
    /// Gives the navmesh the player's outposts as towns that keep <c>avoid towns</c> foliage away, then the foliage renderer the navmesh's list, so
    /// the renderer is never handed a list the same frame replaces. Before the sites are diffed, so a building added in the same snapshot is built
    /// with them.
    /// </summary>
    void UpdateFoliageTowns(WorldSnapshot snapshot)
    {
        if (host.Nav is null || host.Scene.Database is not { } db) return;

        UpdateNavFoliageTowns(host.Nav, db, snapshot);
        host.ActiveFoliage?.SetPlayerTowns(host.Nav.Runtime.FoliageTowns);
    }

    /// <summary>
    /// Every outpost is player-owned for foliage, as in SaveNavSeed. The simulation's resource nodes and every clan's view must agree
    /// on the mineable rocks. A change to power or ownership alone leaves the layout in place.
    /// </summary>
    void UpdateNavFoliageTowns(Simulation.Navigation.NavSystem nav, Meitou.Data.GameDatabase db, WorldSnapshot snapshot)
    {
        var key = (nav, db, db.Version);
        bool sameKey = key == _foliageKey;
        if (sameKey && ReferenceEquals(snapshot.Outposts, _foliageOutposts)) return;

        bool sameTowns = sameKey && _foliageOutposts is { } before && SameFoliageTowns(before, snapshot.Outposts);
        (_foliageOutposts, _foliageKey) = (snapshot.Outposts, key);
        if (sameTowns) return;

        float range = FoliageWorld.OutpostRange(db);
        nav.SetPlayerTowns([.. snapshot.Outposts.Select(o => new FoliageTown(new Vector2(o.Position.X, o.Position.Z), range, Owned: true))]);
    }

    /// <summary>
    /// Whether the outpost centres on the ground match in order.
    /// </summary>
    static bool SameFoliageTowns(IReadOnlyList<Simulation.Production.OutpostSnapshot> before,
        IReadOnlyList<Simulation.Production.OutpostSnapshot> now)
    {
        if (before.Count != now.Count) return false;

        for (int k = 0; k < now.Count; k++)
        {
            var (a, b) = (before[k], now[k]);
            if (a.Position.X != b.Position.X || a.Position.Z != b.Position.Z) return false;
        }

        return true;
    }

    /// <summary>
    /// The look's <c>f</c> (docs/game/buildings-production.md "Construction look"): (min(progress / target, 1) - threshold) / (1 - threshold),
    /// threshold = clamp(build threshold / 100, 0, 0.95). Below 0 the whole building is scaffold, so it is held at 0.
    /// </summary>
    internal float ConstructionLook(BuildingSnapshot site)
    {
        float threshold = BuildData().TryGetValue(site.Record, out var data) ? Math.Clamp(data.BuildThreshold / 100, 0, 0.95f) : 0;
        float done = site.Target > 0 ? Math.Min(site.Progress / site.Target, 1) : 1;
        return Math.Clamp((done - threshold) / (1 - threshold), 0, 1);
    }

    /// <summary>
    /// Diffs the snapshot's sites and the loaded nests' buildings against <see cref="ShownBuildings"/>: the gone ones leave the overlays, a moved or
    /// changed one goes out and in again, a new one goes in; lamps and effects follow each one's completion. Navmesh changes are applied in one
    /// batch so unchanged pre-seeded buildings trigger no rebuild.
    /// </summary>
    void DiffBuildings(WorldSnapshot snapshot, bool visual)
    {
        var sites = visual ? null : snapshot.Buildings as BlockList<BuildingSnapshot>;
        _navRemoves.Clear();
        _navAdds.Clear();
        if (sites is not null && ReferenceEquals(snapshot.NestBuildings, _nestBuildings) && SelectChanges(sites))
        {
            foreach (int index in _changedSites) ShowSite(sites[index]);
        }
        else DiffAll(snapshot);

        host.Nav?.UpdateRuntimeBuildings(_navRemoves, _navAdds);
        _appliedSites = sites;
    }

    /// <summary>
    /// The common server case only edits or appends sites. Removals, a hidden overlay or a nest collision need the full removal pass first.
    /// </summary>
    bool SelectChanges(BlockList<BuildingSnapshot> sites)
    {
        if (_appliedSites is not { } before || sites.Count < before.Count) return false;

        foreach (var site in _external)
        {
            if (site.Hibernated || site.Stowed)
            {
                if (host.Nav?.Runtime.Contains(site.Id) == true) return false;
            }
            else if (!_nestIds.Contains(site.Id) && LevelRuin(site) == ShownBuildings.ContainsKey(site.Id)) return false;
        }

        BlockList<BuildingSnapshot>.CollectChanges(before, sites, _changedSites);
        foreach (int index in _changedSites)
        {
            var site = sites[index];
            if (index < before.Count && (before[index].Id != site.Id || External(before[index]))) return false;
            if (External(site) || _nestIds.Contains(site.Id)) return false;
        }

        return true;
    }

    /// <summary>
    /// Hidden sites can retain a prepared nav placement, and some ruined buildings are already drawn by the level.
    /// </summary>
    static bool External(BuildingSnapshot site) =>
        site.Hibernated || site.Stowed || site is { Destroyed: true, LevelPlacement: not null };

    /// <summary>
    /// A ruin already drawn by the level needs no overlay.
    /// </summary>
    bool LevelRuin(BuildingSnapshot site) =>
        site.LevelPlacement is { } level && site.Destroyed && host.TownChanges.LevelDestroyed(level);

    /// <summary>
    /// Resolve precedence and removals before applying the snapshot's placements.
    /// </summary>
    void DiffAll(WorldSnapshot snapshot)
    {
        _currentSites.Clear();
        _nestIds.Clear();
        _external.Clear();
        foreach (var site in snapshot.Buildings)
        {
            if (External(site)) _external.Add(site);

            // One hibernated off-map or stowed in a carrier's closed space stays out of the world overlays.
            if (site.Hibernated || site.Stowed)
            {
                if (host.Nav is not null && host.Nav.Runtime.Contains(site.Id))
                {
                    _navBuildings.Remove(site.Id);
                    _navRemoves.Add(site.Id);
                }

                continue;
            }

            if (!LevelRuin(site)) _currentSites[site.Id] = site;
        }

        foreach (var site in snapshot.NestBuildings)
        {
            _nestIds.Add(site.Id);
            _currentSites[site.Id] = site;
        }

        foreach (string id in ShownBuildings.Keys)
            if (!_currentSites.ContainsKey(id)) Hide(id, _navRemoves);

        foreach (var site in _currentSites.Values) ShowSite(site);
        _currentSites.Clear();
    }

    /// <summary>
    /// Move or replace a placement only when its overlay changed. A newly completed site can now enter navigation.
    /// </summary>
    void ShowSite(BuildingSnapshot site)
    {
        if (ShownBuildings.TryGetValue(site.Id, out var shown) && shown.Record == site.Record && shown.Position == site.Position
            && shown.Rotation == site.Rotation && shown.Destroyed == site.Destroyed
            && shown.Parent == site.Parent && shown.Outside == site.Outside)
        {
            if (site.Complete && !shown.Complete) AddToNavmesh(site, Placement(site), _navAdds);
        }
        else
        {
            if (shown is not null && _navBuildings.Remove(site.Id)) _navRemoves.Add(site.Id);
            if (shown is not null && _litBuildings.Remove(site.Id)) host.ActiveLamps?.RemoveRuntime(site.Id);
            if (shown is not null && _effectBuildings.Remove(site.Id)) host.ActiveEffects?.RemoveBuildingEffects(site.Id);

            var placement = Placement(site);
            host.ObjectSpace?.AddRuntime(placement);
            AddToNavmesh(site, placement, _navAdds);
        }

        UpdateLamps(site);
        UpdateEffects(site);
        ShownBuildings[site.Id] = site;
    }

    /// <summary>
    /// Takes a building that is gone out of the renderer, the navmesh (into <paramref name="navRemoves"/>), the lamps and the effects, unless it is a
    /// town house the ruins or the bought houses draw now (their overlays are updated first, under the same key).
    /// </summary>
    void Hide(string id, List<string> navRemoves)
    {
        ShownBuildings.Remove(id);
        bool walked = _navBuildings.Remove(id), lit = _litBuildings.Remove(id), effects = _effectBuildings.Remove(id);
        if (host.TownChanges.ShownRuins.ContainsKey(id) || host.TownChanges.IsEmptied(id)) return;

        host.ObjectSpace?.RemoveRuntime(id);
        if (walked) navRemoves.Add(id);
        if (lit) host.ActiveLamps?.RemoveRuntime(id);
        if (effects) host.ActiveEffects?.RemoveBuildingEffects(id);
    }

    /// <summary>
    /// The standing camps' debris meshes (<see cref="WorldSnapshot.NestMeshes"/>) as runtime item placements, by place: the ones gone are taken out,
    /// the new ones put in.
    /// </summary>
    void DiffNestMeshes(WorldSnapshot snapshot)
    {
        var current = new Dictionary<string, NestMesh>(StringComparer.Ordinal);
        foreach (var m in snapshot.NestMeshes) current.TryAdd(NestMeshId(m), m);
        foreach (string id in _shownNestMeshes.Where(id => !current.ContainsKey(id)).ToArray())
        {
            host.ObjectSpace?.RemoveRuntime(id);
            _shownNestMeshes.Remove(id);
        }
        foreach (var (id, m) in current)
        {
            if (!_shownNestMeshes.Add(id)) continue;
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, m.Yaw);
            host.ObjectSpace?.AddRuntime(new BuildingPlacement(WorldLayout.ZoneOf(m.Position.X, m.Position.Z), id, m.Record, m.Position, rotation,
                null, m.Position.Y)
            {
                Key = id, ItemMesh = m.Mesh, ItemScale = m.Scale,
            });
        }
    }

    /// <summary>
    /// A nest debris mesh's runtime placement id: its mesh, position and yaw.
    /// </summary>
    static string NestMeshId(NestMesh m) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"nestmesh:{m.Mesh}@{m.Position.X:F1},{m.Position.Y:F1},{m.Position.Z:F1}@{m.Yaw:F2}");

    /// <summary>
    /// A building's lamps are lit while it is complete (docs/game/buildings-production.md "Construction tick": completing switches its lights on).
    /// Placed the way the world's are (<see cref="WorldLights.FromPlaced"/>), without interior layouts: a player building has none.
    /// </summary>
    void UpdateLamps(BuildingSnapshot site)
    {
        if (host.ActiveLamps is not { } lamps) return;
        if (!site.Complete)
        {
            if (site.LevelPlacement is not null)
            {
                _litBuildings.Remove(site.Id);
                lamps.SetRuntime(site.Id, []);
            }
            else if (_litBuildings.Remove(site.Id)) lamps.RemoveRuntime(site.Id);
            return;
        }
        if (!_litBuildings.Add(site.Id) || host.Scene.Database is not { } db || db.Find(site.Record) is not { } record) return;
        if (site.LevelPlacement is not null && host.Scene.Objects is { } objects)
        {
            lamps.SetRuntime(site.Id,
                WorldLights.ForBuilding(db, objects.Levels, new(Placement(site), record, site.Position, site.Destroyed), objects.Layouts));
            return;
        }
        var placed = new List<PlacedLight>();
        WorldObjectLayout.Building(db, record, site.Id, site.Position, site.Rotation, new BuildingState { Identity = site.Id }, placed);

        // Engine choice: a camp piece's parent only puts it in its home's interior for drawing; its lamp keeps the rule it had without one and
        // shows while the piece does.
        // An indoor fixture's light is bounded by its parent's mask (docs/render-lights.md).
        string? room = site.Outside || site.CampTown != FixtureTown.None ? null : site.Parent;
        bool indoors = WorldLights.IsIndoors(record, room is not null);
        var placement = Placement(site);
        var standing = StandingView.Of(placement, LevelState(placement), site.Position);
        lamps.SetRuntime(site.Id, placed.Select(p => RoomLight(p, indoors, room) with { Standing = standing }));
    }

    /// <summary>
    /// A player building's light (<see cref="WorldLights.FromPlaced"/>), bounded by the mask of <paramref name="room"/> when it stands in one.
    /// </summary>
    static WorldLight RoomLight(PlacedLight p, bool indoors, string? room) =>
        WorldLights.FromPlaced(p, interior: false, indoors: indoors) with { ContainerId = room };

    /// <summary>
    /// A building's effects (a campfire's fire; docs/formats/lights.md "Effects on buildings") run while it is complete, as its lamps, and show
    /// while the floor view shows its meshes (where it stands as <see cref="Placement"/> gives it).
    /// </summary>
    void UpdateEffects(BuildingSnapshot site)
    {
        if (host.ActiveEffects is not { } particles) return;
        if (!site.Complete)
        {
            if (_effectBuildings.Remove(site.Id)) particles.RemoveBuildingEffects(site.Id);
            return;
        }
        if (!_effectBuildings.Add(site.Id) || host.Scene.Database is not { } db || db.Find(site.Record) is not { } record) return;
        var placed = new List<PlacedEffect>();
        var placement = Placement(site);
        WorldObjectLayout.Building(db, record, site.Id, site.Position, site.Rotation, new BuildingState { Identity = site.Id }, null, placed);
        BuildingEffects.Stand(placed, StandingView.Of(placement, LevelState(placement), site.Position));
        particles.SetBuildingEffects(site.Id, placed);
    }

    /// <summary>
    /// The render and navigation overlay type of a site (<c>StateId</c> null, <c>WorldY</c> the absolute height, the zone of its position). Its key
    /// is its own id: a player building's id is unique in the world (the simulation's registry reserves every saved id), and the overlays remove it
    /// by that id. <c>PlayerOwned</c>: the site's owner is the player's faction (a nest's pieces are their camp's). A camp piece on its home is
    /// contained in it as a player's site in a building is, but has no outside test of its own (the original sets its flag only for a destroyed
    /// home) and no stored floor: the floor view takes the floor under it.
    /// </summary>
    BuildingPlacement Placement(BuildingSnapshot site)
    {
        bool mine = site.Owner == host.Session.CurrentSnapshot.Viewer.Faction;
        if (site.LevelPlacement is { } level)
            return level with { Key = site.Id, WorldY = site.Position.Y, DestroyedOverride = site.Destroyed, PlayerOwned = mine };

        bool contained = site.Parent is not null && !site.Outside;
        bool camp = site.CampTown != FixtureTown.None;
        return new(WorldLayout.ZoneOf(site.Position.X, site.Position.Z), site.Id, site.Record, site.Position, site.Rotation, null, site.Position.Y)
        {
            Key = site.Id,
            DestroyedOverride = site.Destroyed ? (bool?)true : null,
            Contained = contained,
            OutsideWhenUncovered = contained && !camp,
            ContainerId = site.Parent,
            OwnFloor = site.Parent is not null && !camp ? site.Floor : null,
            PlayerOwned = mine,
        };
    }

    /// <summary>
    /// Navmesh membership (engine reading of the Observed rebuild on placing): <c>path mode</c> not 0 and the building complete or without a <c>build
    /// threshold</c>.
    /// </summary>
    void AddToNavmesh(BuildingSnapshot site, BuildingPlacement placement, List<BuildingPlacement> navAdds)
    {
        if (host.Nav is null || _navBuildings.Contains(site.Id) || !BuildData().TryGetValue(site.Record, out var data)) return;
        if (data.PathMode == 0 || site.LevelPlacement is null && !site.Complete && data.BuildThreshold != 0) return;
        _navBuildings.Add(site.Id);
        navAdds.Add(placement);
    }

    /// <summary>
    /// Drops the overlays of the old world: the runtime placements, lamps, effects, navmesh buildings (unless <paramref name="keepNav"/> says the
    /// navmesh was already prepared for the new world), ruins, emptied houses, farms and ground items, and resets the diff.
    /// </summary>
    internal void ForgetBuildings(bool keepNav = false)
    {
        host.ObjectSpace?.ClearRuntime();
        host.ActiveLamps?.ClearRuntime();
        foreach (string id in _effectBuildings) host.ActiveEffects?.RemoveBuildingEffects(id);
        host.TownChanges.RestoreLevelEffects(_effectBuildings.Where(id => ShownBuildings.GetValueOrDefault(id)?.LevelPlacement is not null));
        _effectBuildings.Clear();
        _litBuildings.Clear();
        _levelOwners = null;
        host.GroundItemSync.ForgetGroundItems();
        host.TownChanges.ForgetRuins(keepNav);
        host.TownChanges.ForgetEmptiedHouses(keepNav);
        host.ShopSigns.Forget();
        host.FarmCrops.ForgetFarms();
        if (!keepNav && _navBuildings.Count > 0) host.Nav?.UpdateRuntimeBuildings(_navBuildings, []);
        _navBuildings.Clear();
        host.Modding.Mods?.Navigation.Forget();
        ShownBuildings.Clear();
        _constructionLook.Clear();
        _buildingsRevision = -1;
        _appliedSites = null;
        _nestIds.Clear();
        _external.Clear();
        _navAdds.Clear();
        _navRemoves.Clear();
        _nestBuildings = null;
        _nestMeshes = null;
        _shownNestMeshes.Clear();
        if (host.ObjectSpace is { } objects) objects.Construction = null;
    }

    #endregion

    #region Build services

    /// <summary>
    /// A level building's instance id, owning faction id (its state's owner, else its town's faction) and whether its town building is destroyed, by
    /// placement key; made on first use.
    /// </summary>
    Dictionary<string, (string Instance, string? Owner, bool Destroyed)>? _levelOwners;
    /// <summary>
    /// The <see cref="Meitou.Simulation.Population.PopulationData.BuildingsRevision"/> <see cref="_levelOwners"/> was made for.
    /// </summary>
    int _levelOwnersRevision = -1;
    /// <summary>
    /// The <see cref="WorldSnapshot.LevelBuildings"/> list a replica's <see cref="_levelOwners"/> was made from. A replica's list is put together
    /// from the zones it holds, so it grows as zones stream in while the host's revision stays: the list, not the revision, says it changed.
    /// </summary>
    IReadOnlyList<LevelBuildingState>? _replicaOwnersList;
    /// <summary>
    /// The snapshot's level building states by key (<see cref="SavedLevelDestroyed"/>), with the list they were made from.
    /// </summary>
    (IReadOnlyList<LevelBuildingState>? List, Dictionary<string, LevelBuildingState> ByKey) _levelStates = (null, []);

    /// <summary>
    /// The towns <see cref="PlacementTowns"/> last gave, with the population data, viewer faction, diplomacy lists and the snapshot's outpost and
    /// town lists they were made from.
    /// </summary>
    (PopulationData? Data, int Player, IReadOnlyList<Simulation.Production.OutpostSnapshot>? Outposts, IReadOnlyList<SiteView>? Sites,
        IReadOnlyList<Simulation.Factions.TreatyView>? Treaties, IReadOnlyList<Simulation.Factions.CoalitionView>? Coalitions,
        bool Clans, bool ReserveHub, IReadOnlyList<PlacementTown> Towns) _placementTowns = (null, -1, null, null, null, null, false, false, []);

    /// <summary>
    /// The footprints the player's picks and placement checks read (<see cref="MakeBuildServices"/>); null before they are made.
    /// </summary>
    internal Simulation.Navigation.BuildingFootprints? Footprints { get; private set; }

    /// <summary>
    /// What the player's build mode needs (docs/simulation.md "Buildings", BuildMode): the catalog of BUILDINGs, their texts and parts, the placement
    /// services (terrain, collision footprints) and the ghost drawing. Null without a game database.
    /// </summary>
    internal Building.BuildServices? MakeBuildServices()
    {
        if (host.Scene.Database is not { } db) return null;
        var footprints = new Simulation.Navigation.BuildingFootprints(host.Install, db,
            host.Sandbox.IsSandbox || host.Duel.IsDuel || host.Battle.IsBattle ? null : host.Scene.Objects?.Levels);
        footprints.Swap(host.TownChanges.SwappedPlacements());
        Footprints = footprints;

        // The walls and posts standing in the water stop the shore waves and the wakes (docs/render-water.md "Shore waves").
        if (host.Gpu?.Water is { } water)
            water.Walls = (centre, radius) => footprints.PlaneCut(centre, radius, Data.World.WorldWater.Height);

        var ghostParts = new GhostPartCache(db);
        var markers = new Dictionary<string, IReadOnlyList<PlacedMesh>>(StringComparer.Ordinal);
        var icons = new BuildingIcons(Path.Combine(host.Install.DataDirectory, "icons", "buildings"));
        var machines = new TownMachinePieces(host, db);
        return new Building.BuildServices
        {
            Menu = new Building.BuildMenu([.. BuildData().Values]),
            ItemName = id => db.Find(id)?.Name ?? id,
            Description = id => BuildDescription(db, id),
            Parts = ghostParts.AtOrigin,
            PartsAtPosition = ghostParts.AtPosition,
            PreviewPartsAtPosition = ghostParts.PreviewAtPosition,
            UseNodeMarkers = id => markers.TryGetValue(id, out var cached) ? cached
                : markers[id] = db.Find(id) is { } record ? UseNodeMarkerLayout.Markers(db, record) : [],
            IconFile = icons.Find,
            Placement = MakePlacementServices(db, footprints),
            WorldInfo = MakeWorldInfo(db),
            MachinePieces = machines.PiecesOf,
            IsTownBench = machines.IsBench,
            Towns = PlacementTowns,
            PlayerFactionId = PlayerFactionId,
            DrawGhosts = draws => host.ActiveObjects?.SetGhosts(draws),
        };
    }

    /// <summary>
    /// The build menu's description of BUILDING <paramref name="id"/>: with the mods line unless Interface > Show mod information is off.
    /// </summary>
    string BuildDescription(Data.GameDatabase db, string id) =>
        host.Player.ShowModInformation
            ? Building.BuildingDescriptions.WithMods(db, id)
            : Building.BuildingDescriptions.Of(db.Find(id));

    /// <summary>
    /// The ids of the real factions (not <c>not real</c>) in the snapshot's faction directory, with the list they were made from.
    /// </summary>
    (IReadOnlyList<Simulation.Factions.FactionEntry>? List, HashSet<string> Real) _replicaReal = (null, []);

    /// <summary>
    /// The local world's population data while this session runs a world of its own; null on a replica, whose server snapshot holds the live
    /// towns, factions and level building states (joining a server from the title screen leaves the title world's <see cref="GameHost.PopData"/> set).
    /// </summary>
    PopulationData? LivePopData => host.Session is WorldSession ? host.PopData : null;

    /// <summary>
    /// Whether <paramref name="owner"/> is the id of a faction that is real (not <c>not real</c>); false for none.
    /// </summary>
    bool IsRealFaction(string? owner)
    {
        if (owner is null) return false;

        return LivePopData is { } pop
            ? pop.Factions.FirstOrDefault(f => f.Id == owner) is { NotReal: false }
            : ReplicaRealFactions().Contains(owner);
    }

    /// <summary>
    /// A replica's (no population data) set of real faction ids, made from the snapshot's faction directory, again when that is a new list.
    /// </summary>
    HashSet<string> ReplicaRealFactions()
    {
        var directory = host.Session.CurrentSnapshot.FactionDirectory;
        if (ReferenceEquals(directory, _replicaReal.List)) return _replicaReal.Real;

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in directory) if (!f.NotReal) set.Add(f.Id);
        _replicaReal = (directory, set);
        return set;
    }

    /// <summary>
    /// The string id of the player's faction; "" without one. A replica (no population data) takes its seat's faction from the snapshot's faction
    /// directory.
    /// </summary>
    string PlayerFactionId()
    {
        if (LivePopData is { } d) return d.PlayerFaction is >= 0 and var mine && mine < d.Factions.Count ? d.Factions[mine].Id : "";

        var snapshot = host.Session.CurrentSnapshot;
        int own = snapshot.Viewer.Faction;
        return (uint)own < (uint)snapshot.FactionDirectory.Count ? snapshot.FactionDirectory[own].Id : "";
    }

    /// <summary>
    /// The towns a ghost is tested against (<see cref="PlacementRules.TownBlock"/>): the latest snapshot's outposts, one of the player's faction
    /// counting as the player's, then the level's towns (a replica's from the snapshot's town list, as the server tests the plans against them on
    /// Confirm); remade when any of them changes.
    /// </summary>
    IReadOnlyList<PlacementTown> PlacementTowns()
    {
        var data = host.PopData;
        var snapshot = host.Session.CurrentSnapshot;
        int player = snapshot.Viewer.Faction;
        var outposts = snapshot.Outposts;
        var sites = snapshot.Sites;
        var treaties = snapshot.Treaties;
        var coalitions = snapshot.Coalitions;
        bool clans = snapshot.Viewer.Mode == Simulation.Player.PlayerMode.FreeClans;
        bool reserveHub = snapshot.Viewer.Projects is { Hub: true };
        bool same = ReferenceEquals(data, _placementTowns.Data)
            && reserveHub == _placementTowns.ReserveHub
            && player == _placementTowns.Player
            && clans == _placementTowns.Clans
            && ReferenceEquals(outposts, _placementTowns.Outposts)
            && ReferenceEquals(sites, _placementTowns.Sites)
            && ReferenceEquals(treaties, _placementTowns.Treaties)
            && ReferenceEquals(coalitions, _placementTowns.Coalitions);
        if (same) return _placementTowns.Towns;

        var towns = new List<PlacementTown>();
        foreach (var outpost in outposts)
        {
            bool mine = outpost.Owner == player;
            bool allyAllowed = !mine && Ui.DiplomacySection.CanBuildInOutpost(snapshot, outpost);
            towns.Add(PlacementTown.Outpost(new Vector2(outpost.Position.X, outpost.Position.Z), outpost.Radius, mine) with
            {
                AllyAllowed = allyAllowed,
                ClanOutpost = clans && !outpost.Twin,
            });
        }
        if (LivePopData is { } live)
            towns.AddRange(live.Sites.Select(static s => new PlacementTown(s.Town, new Vector2(s.Position.X, s.Position.Z))));
        else
            towns.AddRange(ReplicaTowns(sites).Select(t => new PlacementTown(t.Town, new Vector2(t.Site.Position.X, t.Site.Position.Z))));

        if (reserveHub) Simulation.Progression.HubDistrict.ReserveGround(towns);

        _placementTowns = (data, player, outposts, sites, treaties, coalitions, clans, reserveHub, towns);
        return towns;
    }

    /// <summary>
    /// The one way to read a replica's level towns (its population data, when it has any, is its own boot's): each of the snapshot's towns with its place in that list and its TOWN record
    /// read from the game data; a town whose record is not there is left out.
    /// </summary>
    internal IEnumerable<(int Index, SiteView Site, Data.Gameplay.TownData Town)> ReplicaTowns(IReadOnlyList<SiteView> sites)
    {
        if (host.Scene.Database is not { } db) yield break;

        for (int i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            if (site.Resolve(db) is { } town) yield return (i, site, town);
        }
    }

    /// <summary>
    /// The snapshot's towns <see cref="GameHost.PopData"/> last took its versions from on a replica (<see cref="ShownTowns"/>).
    /// </summary>
    (PopulationData? Data, IReadOnlyList<SiteView>? Sites) _versionsTaken;

    /// <summary>
    /// The placed towns as the shown world has them (the map's). A replica's population data is the boot's, whose towns are never replaced, so it
    /// first takes the place and the version of every town the server's snapshot names, whenever that list changed (#4358: a town that changed
    /// hands kept its old name, owner and color on a client's map; #4562: one the level editor deleted or moved stayed there).
    /// </summary>
    internal IReadOnlyList<TownSite> ShownTowns()
    {
        if (host.PopData is not { } data) return [];

        var sites = host.Session.CurrentSnapshot.Sites;
        if (LivePopData is not null || _versionsTaken == (data, sites)) return data.Sites;

        var boot = sites.Count > 0 ? host.LevelEditorHost.Towns.Boot : [];
        for (int i = 0; i < sites.Count; i++)
        {
            data.FollowSite(i, sites[i], boot);
            if (i >= data.Sites.Count || data.Sites[i].Record.Removed) continue;

            data.FollowVersion(i, sites[i]);
        }

        _versionsTaken = (data, sites);
        return data.Sites;
    }

    /// <summary>
    /// The build mode's placement services: the ground, the collision footprints round and along a ghost, the floors it can stand on and the
    /// mine and farm readout.
    /// </summary>
    Building.PlacementServices MakePlacementServices(Data.GameDatabase db, Simulation.Navigation.BuildingFootprints footprints)
    {
        var pickable = new Dictionary<string, bool>(StringComparer.Ordinal);
        // Resource and node buildings are not selectable objects (TownBuildings leaves them out too).
        bool Pickable(string record) => pickable.TryGetValue(record, out bool known) ? known
            : pickable[record] = db.Find(record) is { } r && !r.GetBool("is node") && !r.GetBool("is foliage");
        // The world's resources for the mine and farm readout, remade when a new game or a load replaces the population data. The check and the popup
        // ask for the same ghost each frame: the last answer is kept.
        var machines = new Dictionary<string, MachineData?>(StringComparer.Ordinal);
        (PopulationData Data, ResourceField Field)? field = null;
        (string Record, Vector3 At, PlacementReadout? Readout)? lastReadout = null;
        PlacementReadout? Readout(string record, Vector3 at)
        {
            if (host.PopData is not { } d) return null;
            if (field?.Data != d) (field, lastReadout) = ((d, new ResourceField(d.Db, d.Biomes, d.ResourceNodes)), null);
            if (lastReadout is { } last && last.Record == record && last.At == at) return last.Readout;
            if (!machines.TryGetValue(record, out var machine))
                machines[record] = machine = db.Find(record) is { Type: Data.Fcs.FcsRecordType.Building } r ? MachineData.From(db, r) : null;
            var readout = PlacementRules.Readout(machine, field.Value.Field, at);
            lastReadout = (record, at, readout);
            return readout;
        }
        var nodeTypes = new Dictionary<string, int?>(StringComparer.Ordinal);
        int? NodeTypeOf(string record)
        {
            if (nodeTypes.TryGetValue(record, out int? known)) return known;

            var r = db.Find(record);
            return nodeTypes[record] = r is { Type: Data.Fcs.FcsRecordType.Building } && r.GetBool("is node") ? r.GetInt("node type") : null;
        }
        var snapNodes = new Dictionary<string, IReadOnlyList<PlacedSnapNode>>(StringComparer.Ordinal);
        IReadOnlyList<PlacedSnapNode> SnapNodesOf(string record) => snapNodes.TryGetValue(record, out var known) ? known
            : snapNodes[record] = db.Find(record) is { Type: Data.Fcs.FcsRecordType.Building } r ? WorldObjectLayout.SnapNodes(db, r) : [];
        (PopulationData Data, HashSet<string> Real)? realFactions = null;
        HashSet<string>? RealFactions()
        {
            if (LivePopData is not { } d) return ReplicaRealFactions();
            if (realFactions is { } cached && ReferenceEquals(cached.Data, d)) return cached.Real;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in d.Factions) if (!f.NotReal) set.Add(f.Id);
            realFactions = (d, set);
            return set;
        }
        var snapHostsScratch = new List<(string Key, string Record, Vector3 Position, Quaternion Rotation, Building.SnapHost Host)>();
        IReadOnlyList<(string Key, string Record, Vector3 Position, Quaternion Rotation, Building.SnapHost Host)> SnapHostsAround(
            Vector2 centre, float radius, Func<string, bool> needsNode)
        {
            snapHostsScratch.Clear();
            var owners = LevelOwners();
            string player = PlayerFactionId();
            var ownedTown = host.Session.CurrentSnapshot.OwnedTownBuildings;
            var real = RealFactions();
            bool RecordMatches(string record)
            {
                var nodes = SnapNodesOf(record);
                for (int i = 0; i < nodes.Count; i++)
                    if (needsNode(nodes[i].Record)) return true;
                return false;
            }
            foreach (var b in footprints.PlacedAround(centre, radius, RecordMatches, (x, z) => host.ActiveGround((float)x, (float)z)))
            {
                if (owners?.TryGetValue(b.Key, out var level) == true)
                {
                    bool owned = ownedTown.Contains(b.Key) || player.Length > 0 && level.Owner == player;
                    bool destroyed = RuinShown(b.Key) ?? SavedLevelDestroyed(b.Key, level.Destroyed);
                    bool ownerNotReal = level.Owner is not { } owner || real is null || !real.Contains(owner);
                    snapHostsScratch.Add((b.Key, b.Record, b.Position, b.Rotation,
                        new Building.SnapHost(b.Key, level.Instance, true, owned, destroyed, ownerNotReal)));
                }
                else
                {
                    snapHostsScratch.Add((b.Key, b.Record, b.Position, b.Rotation,
                        new Building.SnapHost(b.Key, b.Key, true, false, false, true)));
                }
            }
            return snapHostsScratch;
        }
        var plantBoxes = new Building.FarmPlantBoxes(db, host.ActiveGround);
        return new Building.PlacementServices
        {
            PlantBox = plantBoxes.Of,
            HasPlantBox = plantBoxes.Has,
            Ground = host.ActiveGround,
            Footprint = footprints.Of,
            CollisionMesh = footprints.Mesh,
            CollisionMeshDoors = footprints.MeshDoors,
            LevelDestroyed = LevelDestroyed,
            CollisionFile = footprints.File,
            Plot = footprints.Plot,
            PartBounds = footprints.PartBounds,
            LinkedAround = (centre, radius) => footprints.LinkedAround(centre, radius, (x, z) => host.ActiveGround((float)x, (float)z)),
            PlacedAround = (centre, radius, record) =>
                footprints.PlacedAround(centre, radius, record, (x, z) => host.ActiveGround((float)x, (float)z)),
            NodeTypeOf = NodeTypeOf,
            SnapNodesOf = SnapNodesOf,
            SnapHostsAround = SnapHostsAround,
            StaticAround = footprints.StaticAround,
            StaticPlacementsAround = (centre, radius) => footprints.PlacementsAround(centre, radius).Where(b => Pickable(b.BuildingId)),
            StaticPlacementsIn = zone => footprints.PlacementsIn(zone).Where(b => Pickable(b.BuildingId)),
            StaticAlong = (origin, direction, length) => footprints.Along(origin, direction, length).Where(b => Pickable(b.Placement.BuildingId)),
            FloorAlong = GhostFloorAlong,
            ParentFloor = ParentFloorFor,
            Readout = Readout,
            Foreign = OtherPlayersBuilding,
            Waive = host.Modding.Mods is { HasPlacementRules: true } waivers ? (q, failure) => waivers.WaivePlacement(Ask(q), failure) : null,
            Refuse = host.Modding.Mods is { HasPlacementRules: true } refusers ? q => refusers.RefusePlacement(Ask(q)) : null,
            RoadBlocked = at => host.Session.CurrentSnapshot.Rules.NoRoadBuilding
                && host.PopData?.Roads?.TooCloseToRoad(at, PlacementRules.RoadBlockMargin) == true,
        };
    }

    /// <summary>
    /// What the mods' placement rules are asked about a ghost (docs/modding.md "Placement rules").
    /// </summary>
    static Modding.PlacementAsk Ask(Building.PlacementQuery q) =>
        new(q.Building, q.Position, q.Yaw, q.On?.Building ?? q.SnappedOn?.Id, q.Floor, q.WallPiece)
        {
            Carrier = q.Carrier,
            Rotation = q.Rotation,
            Hull = Building.PlacementCheck.Hull(q),
            Boxes = Building.PlacementCheck.FootprintBoxes(q),
        };

    /// <summary>
    /// The movement pick's floors up to the viewed one: the build window's floor arrows choose the floor the ghost stands on. The ghost's floor
    /// is that of the part the ray met (the original's comes from the collision group its cursor ray met, <c>FUN_1404d5130</c>), not the floor a
    /// character standing there takes (<see cref="InteriorVolume.FloorAt"/> looks 10 units up, past hidden floors and stairs tops; #2610).
    /// </summary>
    (Vector3 Position, Building.GhostFloor Floor)? GhostFloorAlong(Vector3 origin, Vector3 direction, float length)
    {
        if (host.ObjectSpace?.FloorHit(origin, direction, host.Interiors.ViewedFloorValue, length) is not { } hit) return null;

        var floor = PlacementFloor(hit.Room, hit.Floor) with
        {
            Ceiling = hit.Room.CeilingAbove(hit.Position),
            Covered = !hit.Room.KnowsCover || hit.Room.Covered(hit.Position),
            Normal = hit.Room.FloorNormal(hit.Position, host.Interiors.ViewedFloorValue, FloorSurfaces.RayStart),
        };

        return (hit.Position, floor);
    }

    /// <summary>
    /// The floor and structural collision of the building <paramref name="parent"/> (site id or level instance id) nearest to
    /// <paramref name="position"/>, or null when no interior volume is loaded for it.
    /// </summary>
    Building.GhostFloor? ParentFloorFor(string parent, Vector3 position, int floor)
    {
        var room = host.ObjectSpace?.InteriorFor(parent, ruins: true) ?? host.ObjectSpace?.ContainerFor(parent, position);
        return room is null ? null : PlacementFloor(room, floor);
    }

    /// <summary>
    /// The same collision and floor queries for previews under the cursor and in the queue.
    /// </summary>
    Building.GhostFloor PlacementFloor(InteriorVolume room, int floor) =>
        GhostFloorOf(room, floor) with
        {
            Grid = Building.BuildGrid.FromNode(room.Node),
            Structure = room.StructureCuts,
            Roof = room.RoofCuts,
            FloorY = room.KnowsCover ? (x, z) => room.HighestFloorUpTo(x, z, floor) : null,
            SupportY = room.KnowsCover ? at => FloorSupport(room, at) : null,
        };

    /// <summary>
    /// The supporting floor height under <paramref name="at"/> in <paramref name="room"/>, falling back to terrain for interior-terrain buildings.
    /// </summary>
    float? FloorSupport(InteriorVolume room, Vector3 at) =>
        room.SurfaceUnder(at)?.Y ?? (room.InteriorTerrain ? host.ActiveGround(at.X, at.Z) : null);

    /// <summary>
    /// Whether a level building is drawn as a ruin: as the world has changed it (<see cref="RuinShown"/>), else the placement's own flag or its
    /// level state's (as the object renderer reads them).
    /// </summary>
    internal bool LevelDestroyed(BuildingPlacement placement) =>
        RuinShown(placement.Key) ?? placement.DestroyedOverride ?? LevelState(placement)?.GetBool("destroyed") ?? false;

    /// <summary>
    /// Whether the town house <paramref name="key"/> is a ruin as the world has changed it: by its player site (a ruin the player repaired stands),
    /// else by <see cref="TownChanges.ShownRuins"/>; null when neither shows it, so it is as its save or the level data has it.
    /// </summary>
    bool? RuinShown(string key) =>
        ShownBuildings.TryGetValue(key, out var site) && site.LevelPlacement is not null ? site.Destroyed
            : host.TownChanges.ShownRuins.TryGetValue(key, out var ruin) ? ruin.Destroyed : null;

    /// <summary>
    /// A level building's state record (<see cref="BuildingPlacement.StateIn"/>), null while no world is loaded.
    /// </summary>
    Data.GameRecord? LevelState(BuildingPlacement placement) => host.Scene.Objects?.Levels is { } levels ? placement.StateIn(levels) : null;

    /// <summary>
    /// What the selection shows of a level building: its name and type, its town and owner, whether it is public and destroyed.
    /// </summary>
    Func<BuildingPlacement, Building.WorldBuildingInfo> MakeWorldInfo(Data.GameDatabase db)
    {
        // Per level building of a town: the town, its owner faction and where it sits in the town's buildings (a relaid one takes the same place).
        PopulationData? townOfData = null;
        Dictionary<(ZoneCoordinate, string), (string Town, int Owner, int Site, int Index)>? townOf = null;
        // The towns' building lists change when the level editor places or clears a building (PopulationData.BuildingsRevision).
        int townOfRevision = -1;
        var machines = new Dictionary<string, bool>(StringComparer.Ordinal);
        var funcCache = new Dictionary<string, Data.GameRecord?>(StringComparer.Ordinal);
        var corpseDisposals = new Dictionary<string, bool>(StringComparer.Ordinal);
        return placement =>
        {
            var (zone, instance) = (placement.Zone, placement.InstanceId);
            if (host.PopData is { } d && (townOf is null || !ReferenceEquals(townOfData, d) || townOfRevision != d.BuildingsRevision))
            {
                townOfData = d;
                townOfRevision = d.BuildingsRevision;
                townOf = TownBuildings(d);
            }
            var levels = host.Scene.Objects?.Levels;
            var state = levels is not null && placement.StateId is { } stateId && levels.Zones.TryGetValue(placement.StateZone ?? zone, out var zoneDb)
                ? zoneDb.Find(stateId) : null;
            var live = LivePopData;
            var localInfo = townOf is not null && townOf.TryGetValue((zone, instance), out var found) ? found
                : default((string Town, int Owner, int Site, int Index)?);
            var published = live is null && LevelStates().TryGetValue(placement.Key, out var level) ? level : null;
            var info = live is not null ? localInfo : ReplicaTownOf(placement.Key) ?? localInfo;
            var building = localInfo is { } at && host.PopData is { } pop && at.Site < pop.Sites.Count
                && at.Index < pop.Sites[at.Site].Buildings.Count
                ? pop.Sites[at.Site].Buildings[at.Index] : null;
            var fixtures = (host.Session as WorldSession)?.World.Fixtures;
            var saved = fixtures?.Saved?.GetValueOrDefault(placement.Key);
            var customName = fixtures?.CustomNameOf(placement.Key);
            var own = host.TownChanges.Drawn(placement.Key, building?.Key == placement.Key ? building : null);
            var (name, type) = WorldBuildingName(db, placement, state, saved, own, published, customName);
            var (town, owner) = info is { } t
                ? (ShownTown(t.Town, t.Site), OwnerName(LiveOwnerOf(live, fixtures, placement.Key, own, t.Site, t.Owner), new FixtureTown(t.Site, -1)))
                : (null, null);
            bool destroyed = RuinShown(placement.Key) ?? placement.DestroyedOverride ?? state?.GetBool("destroyed") ?? false;
            var pieces = destroyed || host.TownChanges.IsEmptied(placement.Key) ? null
                : host.TownChanges.Drawn(placement.Key, own)?.Pieces;
            bool machine = own is not null && TownMachine(db, machines, own.BuildingId);
            bool corpseDisposal = info is not null && TownCorpseDisposal(db, funcCache, corpseDisposals, placement.BuildingId);
            return new(name, type, town, owner, state?.GetBool("is public day") ?? false, state?.GetBool("is public night") ?? false,
                destroyed, own?.Turret is not null, pieces, machine) { CorpseDisposal = corpseDisposal };
        };
    }

    /// <summary>
    /// The live owner faction of level building <paramref name="key"/>: on a local world, <see cref="FixtureRegistry.OwnerNow"/> (so purchased,
    /// rented, gifted and taken-over houses show their current faction); on a replica, the server-published <paramref name="fallback"/>.
    /// </summary>
    static int LiveOwnerOf(PopulationData? live, FixtureRegistry? fixtures, string key, TownBuilding? building, int site, int fallback)
    {
        if (live is null || fixtures is null) return fallback;
        if (building is not null) return fixtures.OwnerNow(live, building, live.FactionOfSite(site));

        return fixtures.OwnerOf(key) is >= 0 and var owner ? owner : fallback;
    }

    /// <summary>
    /// A replica's (no population data) town and owner of the level building <paramref name="key"/>, from the snapshot's states and town list; null
    /// when the building is no town's.
    /// </summary>
    (string Town, int Owner, int Site, int Index)? ReplicaTownOf(string key)
    {
        var snapshot = host.Session.CurrentSnapshot;
        if (!LevelStates().TryGetValue(key, out var state) || (uint)state.Site >= (uint)snapshot.Sites.Count) return null;

        return (snapshot.Sites[state.Site].Name, state.Owner, state.Site, -1);
    }

    /// <summary>
    /// Whether a town building of record <paramref name="record"/> is a machine a right click works at: one characters operate (a farm, a mine, a
    /// refinery, a crafting bench), one that runs alone (an automatic well, a generator) or one worked by hand that makes nothing
    /// (<see cref="MachineData.IsProductlessInTown"/>), cached in <paramref name="known"/>. A bench with a storage grid (a research bench) is picked as
    /// the container it is (<see cref="TownMachinePieces.IsBench"/>).
    /// </summary>
    internal static bool TownMachine(Data.GameDatabase db, Dictionary<string, bool> known, string record)
    {
        if (known.TryGetValue(record, out bool machine)) return machine;

        machine = db.Find(record) is { } r && MachineData.From(db, r) is { OperableInTown: true } data
            && (!data.HasInventory || data.IsProducer || data.Farm is not null || data.IsProductless);
        known[record] = machine;
        return machine;
    }

    /// <summary>
    /// Whether a town building of record <paramref name="record"/> is a corpse disposal (function 11), cached in <paramref name="known"/>.
    /// </summary>
    internal static bool TownCorpseDisposal(Data.GameDatabase db, Dictionary<string, Data.GameRecord?> funcCache, Dictionary<string, bool> known,
        string record)
    {
        if (known.TryGetValue(record, out bool disposal)) return disposal;

        disposal = db.Find(record) is { } r
            && Data.World.TownBuildings.FunctionOf(db, r, funcCache)?.GetInt("function", -1) == Data.World.TownBuildings.CorpseDisposalFunction;
        known[record] = disposal;
        return disposal;
    }

    /// <summary>
    /// Each town building of <paramref name="d"/> by zone and instance: its town, its owner faction (<see cref="PopulationData.LevelOwnerOf"/>: the
    /// player's when the level data names it, else its residents', else the town's, as the original re-owns a town's buildings) and its site and
    /// index in the site's buildings.
    /// </summary>
    static Dictionary<(ZoneCoordinate, string), (string Town, int Owner, int Site, int Index)> TownBuildings(PopulationData d)
    {
        Dictionary<(ZoneCoordinate, string), (string Town, int Owner, int Site, int Index)> townOf = [];
        foreach (var site in d.Sites)
        {
            int townFaction = d.FactionOfSite(site.Index);
            for (int i = 0; i < site.Buildings.Count; i++)
            {
                var b = site.Buildings[i];
                townOf[(b.Zone, b.InstanceId)] = (site.Town.Name, d.LevelOwnerOf(b, townFaction), site.Index, i);
            }
        }
        return townOf;
    }

    /// <summary>
    /// Town name <paramref name="name"/> of site <paramref name="site"/> as the mods' text sources show it (its TOWN record's name); display only.
    /// </summary>
    string ShownTown(string name, int site)
    {
        if (!ShownText.Any || site < 0) return name;
        if (LivePopData is { } d) return site < d.Sites.Count ? ShownText.Record(d.Sites[site].Town.Id, name) : name;

        var sites = host.Session.CurrentSnapshot.Sites;
        return site < sites.Count ? ShownText.Record(sites[site].Id, name) : name;
    }

    /// <summary>
    /// The owner a building's name bar shows (Building slot 113, <c>FUN_1402fdea0</c>, <b>Verified</b> decompile): the player's faction always (as
    /// renamed); another faction only while the building's <paramref name="town"/> (a town site, or the nest whose camp stood it up) is explored
    /// (town slot 0x340, the same for a nest) and not <c>is secret</c> (+0x111, read by the TownBase constructor <c>FUN_140931090</c>); else none,
    /// as for a building of no town. Another human faction's (a clan's, <b>Engine</b>) shows like the player's. The name as the mods' text sources
    /// show it: display only.
    /// </summary>
    internal string? OwnerName(int owner, FixtureTown town)
    {
        if (LivePopData is not { } d) return ReplicaOwnerName(owner, town);
        if (!d.Relations.Knows(owner)) return null;
        if (host.InterfaceServices.HumanFactionOf(owner) is not null)
            return host.InterfaceServices.FactionNameOf(owner) is { } own ? d.ShownFactionName(owner, own) : null;

        var snapshot = host.Session.CurrentSnapshot;
        bool shown = town switch
        {
            { Site: >= 0 and var site } => site < d.Sites.Count && site < snapshot.Towns.Count
                && (snapshot.Towns[site] & Simulation.Player.TownKnowledge.Explored) != 0 && !d.Sites[site].Town.IsSecret,
            { Wild: >= 0 and var wild } => snapshot.Camps.FirstOrDefault(c => c.Site == wild) is { } camp
                && (camp.Known & Simulation.Player.TownKnowledge.Explored) != 0 && d.Db.Find(camp.TownId)?.GetBool("is secret") != true,
            _ => false,
        };
        return shown ? d.ShownFactionName(owner) : null;
    }

    /// <summary>
    /// The name or squad template a server published for a level building (what its town override or its save gave it); null for none or another key.
    /// A replica has neither the override nor the save.
    /// </summary>
    static string? PublishedText(LevelBuildingState? published, string key) =>
        (key == ResidentRuins.NameKey ? published?.Name : key == ResidentRuins.SquadTemplateKey ? published?.SquadTemplate : null) is { Length: > 0 } text
            ? text : null;

    /// <summary>
    /// <see cref="OwnerName"/> of a replica (no population data): the same rules over the snapshot's faction directory, town list and the player's
    /// knowledge of the towns and camps.
    /// </summary>
    string? ReplicaOwnerName(int owner, FixtureTown town)
    {
        var snapshot = host.Session.CurrentSnapshot;
        var directory = snapshot.FactionDirectory;
        if ((uint)owner >= (uint)directory.Count) return null;
        if (host.InterfaceServices.HumanFactionOf(owner) is not null) return host.InterfaceServices.FactionNameOf(owner);

        bool shown = town switch
        {
            { Site: >= 0 and var site } => site < snapshot.Sites.Count && site < snapshot.Towns.Count
                && (snapshot.Towns[site] & Simulation.Player.TownKnowledge.Explored) != 0 && !snapshot.Sites[site].Secret,
            { Wild: >= 0 and var wild } => snapshot.Camps.FirstOrDefault(c => c.Site == wild) is { } camp
                && (camp.Known & Simulation.Player.TownKnowledge.Explored) != 0 && host.Scene.Database?.Find(camp.TownId)?.GetBool("is secret") != true,
            _ => false,
        };
        return shown ? directory[owner].Name : null;
    }

    /// <summary>
    /// A world building's name and its <c>Type:</c> (the record's name when that differs), as the game names it in both UI modes: an owner's
    /// custom name (<paramref name="customName"/>) first, else the naming a town override's housing gave <paramref name="building"/>, else
    /// <paramref name="saved"/>, a loaded save's state, else <paramref name="state"/>, the level state the boot's housing named (ResidentRuins).
    /// Record and level names are returned as the mods' text sources show them; an owner's custom name is shown verbatim.
    /// </summary>
    static (string Name, string? Type) WorldBuildingName(Data.GameDatabase db, BuildingPlacement placement,
        Data.GameRecord? state, Data.Fcs.FcsRecord? saved, TownBuilding? building, LevelBuildingState? published = null, string? customName = null)
    {
        var record = db.Find(placement.BuildingId);
        string recordName = record?.Name ?? placement.BuildingId;
        if (customName is { Length: > 0 })
        {
            string buildingType = ShownText.Any ? ShownText.Record(placement.BuildingId, recordName) : recordName;
            return (customName, customName != buildingType ? buildingType : null);
        }

        string StateText(string key) => building?.Naming is { } naming && key is ResidentRuins.NameKey or ResidentRuins.SquadTemplateKey
            ? key == ResidentRuins.NameKey ? naming.Name : naming.SquadTemplate
            : saved is not null && saved.Strings.TryGetValue(key, out var text) ? text : PublishedText(published, key) ?? state?.GetString(key) ?? "";

        // The squad template that runs it names a special building ("The Dancing Skeleton"). A name that is its record's untranslated one (a save
        // written in English, or one holding the level file's names) names it by its record, in the player's language
        // (docs/game/ui-screens.md, name bar).
        var squad = StateText(ResidentRuins.SquadTemplateKey) is { Length: > 0 } squadId ? db.Find(squadId) : null;
        string name = squad?.GetString("building name") is { Length: > 0 } squadName ? squadName
            : StateText(ResidentRuins.NameKey) is { Length: > 0 } own && own != record?.BaseName ? own
            : recordName;
        string? type = name != recordName ? recordName : null;
        if (!ShownText.Any) return (name, type);

        // The squad's "building name" is its record's text; a level state's own name, a name of its own (its building's record name asked as
        // that record's).
        string shownType = ShownText.Record(placement.BuildingId, recordName);
        string shownName = squad?.GetString("building name") is { Length: > 0 } ? ShownText.Record(squad.StringId, name, "building name")
            : name == recordName ? shownType
            : ShownText.Name("place", placement.BuildingId, recordName, name);
        return (shownName, type is null ? null : shownType);
    }

    /// <summary>
    /// The floor a ghost stands on in <paramref name="room"/>: a player site's, else a level building's with what <c>PlacementRules.MayBuildIn</c>
    /// reads (whether the player's faction owns it, whether it is a ruin, whether its owner is <c>not real</c>). A repaired town house is shown as a
    /// site but stays a level building, so what is built in it names the level instance as its parent (as in any owned town building). A level
    /// building of no town has no owner: the original's "nofac", which is not real.
    /// </summary>
    Building.GhostFloor GhostFloorOf(InteriorVolume room, int floor)
    {
        if (ShownBuildings.TryGetValue(room.PlacementId, out var shown) && shown.LevelPlacement is null)
            return new(room.PlacementId, room.Footprint, floor) { Destroyed = shown.Destroyed };
        if (LevelOwners()?.TryGetValue(room.PlacementId, out var level) != true)
            return new(room.PlacementId, room.Footprint, floor, room.PlacementId) { OwnerNotReal = true };

        string player = PlayerFactionId();
        bool owned = host.Session.CurrentSnapshot.OwnedTownBuildings.Contains(room.PlacementId) || player.Length > 0 && level.Owner == player;
        return new(room.PlacementId, room.Footprint, floor, level.Instance, owned)
        {
            Destroyed = RuinShown(room.PlacementId) ?? SavedLevelDestroyed(room.PlacementId, level.Destroyed),
            OwnerNotReal = !IsRealFaction(level.Owner),
        };
    }

    /// <summary>
    /// Whether another player's faction owns <paramref name="id"/>, the building a ghost stands in (<see cref="Building.PlacementServices.Foreign"/>):
    /// a town house it holds (a level building's key, <see cref="WorldSnapshot.PlayedTownBuildings"/>), or a site of another human faction's.
    /// </summary>
    bool OtherPlayersBuilding(string id)
    {
        var snapshot = host.Session.CurrentSnapshot;
        if (snapshot.OwnedTownBuildings.Contains(id)) return false;
        if (snapshot.PlayedTownBuildings.Contains(id)) return true;
        if (!ShownBuildings.TryGetValue(id, out var shown) || shown.LevelPlacement is not null) return false;

        int owner = shown.Owner;
        if (owner == snapshot.Viewer.Faction || !snapshot.HumanFactions.Any(h => h.Index == owner)) return false;

        return !Ui.DiplomacySection.CanBuildInSite(snapshot, shown);
    }

    /// <summary>
    /// The level buildings' instances, owners and town buildings (<see cref="_levelOwners"/>), made again when the population's buildings revision
    /// changes; null without population data.
    /// </summary>
    Dictionary<string, (string Instance, string? Owner, bool Destroyed)>? LevelOwners()
    {
        if (LivePopData is not { } d) return ReplicaLevelOwners();
        if (_levelOwners is not null && _levelOwnersRevision == d.BuildingsRevision) return _levelOwners;

        _levelOwnersRevision = d.BuildingsRevision;
        _levelOwners = new(StringComparer.Ordinal);
        foreach (var site in d.Sites)
        {
            string? townOwner = d.FactionOfSite(site.Index) is >= 0 and var f && f < d.Factions.Count
                ? d.Factions[f].Id : null;
            foreach (var b in site.Buildings) _levelOwners[b.Key] = (b.InstanceId, b.OwnerFactionId ?? townOwner, b.Destroyed);
        }
        return _levelOwners;
    }

    /// <summary>
    /// <see cref="LevelOwners"/> of a replica (no population data): from the snapshot's level building states and faction directory, made again when
    /// the snapshot holds another <see cref="WorldSnapshot.LevelBuildings"/> list.
    /// </summary>
    Dictionary<string, (string Instance, string? Owner, bool Destroyed)>? ReplicaLevelOwners()
    {
        var snapshot = host.Session.CurrentSnapshot;
        if (_levelOwners is not null && ReferenceEquals(_replicaOwnersList, snapshot.LevelBuildings)) return _levelOwners;

        _replicaOwnersList = snapshot.LevelBuildings;
        var directory = snapshot.FactionDirectory;
        _levelOwners = new(StringComparer.Ordinal);
        foreach (var state in snapshot.LevelBuildings)
        {
            string? owner = (uint)state.Owner < (uint)directory.Count ? directory[state.Owner].Id : null;
            _levelOwners[state.Key] = (state.Key[(state.Key.IndexOf(':') + 1)..], owner, state.Destroyed);
        }

        return _levelOwners;
    }

    /// <summary>
    /// Whether the loaded save says the level building <paramref name="key"/> is destroyed, as the snapshot's level building state has it (the
    /// world's <c>Fixtures.SavedDestroyed</c>); <paramref name="destroyed"/>, the building's own flag, while the snapshot has no state of it (no save).
    /// </summary>
    bool SavedLevelDestroyed(string key, bool destroyed) =>
        LevelStates().TryGetValue(key, out var state) ? state.Destroyed : destroyed;

    /// <summary>
    /// The snapshot's level building states by key (the last of a repeated key, as <see cref="LevelOwners"/> keeps), made again when the snapshot
    /// publishes another list.
    /// </summary>
    Dictionary<string, LevelBuildingState> LevelStates()
    {
        var list = host.Session.CurrentSnapshot.LevelBuildings;
        if (ReferenceEquals(list, _levelStates.List)) return _levelStates.ByKey;

        var byKey = new Dictionary<string, LevelBuildingState>(list.Count, StringComparer.Ordinal);
        foreach (var state in list) byKey[state.Key] = state;

        _levelStates = (list, byKey);
        return byKey;
    }

    #endregion

    #region Doors

    /// <summary>
    /// The doors' open amounts from the snapshot to the object renderer (docs/simulation.md "Cages, beds and locks"), interpolated between
    /// <c>PreviousSnapshot.Doors</c> and <c>CurrentSnapshot.Doors</c> by <c>SimulationAlpha</c> while any door is moving so doors animate at
    /// render frame rate instead of the 30 Hz simulation tick rate.
    /// </summary>
    IReadOnlyDictionary<(string Building, int Door), DoorView>? _shownDoors;
    IReadOnlyDictionary<(string Building, int Door), DoorView>? _shownPrevDoors;
    bool _doorsMoving;
    readonly Dictionary<(string Placement, int Door), float> _doorOpenA = [];
    readonly Dictionary<(string Placement, int Door), float> _doorOpenB = [];
    bool _doorOpenFlip;

    /// <summary>
    /// Once a frame, with the buildings.
    /// </summary>
    void UpdateDoors()
    {
        if (host.ActiveObjects is not { } objects) return;
        var doors = host.Session.CurrentSnapshot.Doors;
        var prev = host.Session.PreviousSnapshot.Doors;
        if (ReferenceEquals(doors, _shownDoors) && ReferenceEquals(prev, _shownPrevDoors) && !_doorsMoving) return;

        _shownDoors = doors;
        _shownPrevDoors = prev;
        var open = (_doorOpenFlip = !_doorOpenFlip) ? _doorOpenA : _doorOpenB;
        open.Clear();

        if (ReferenceEquals(doors, prev))
        {
            _doorsMoving = false;
            foreach (var (key, view) in doors)
                if (view.Open > 0) open[key] = view.Open;
        }
        else
        {
            float alpha = Math.Clamp(host.Session.SimulationAlpha, 0f, 1f);
            bool moving = false;
            foreach (var (key, view) in doors)
            {
                float before = prev.TryGetValue(key, out var prevView) ? prevView.Open : 0f;
                float shown;
                if (before != view.Open)
                {
                    moving = true;
                    shown = before + (view.Open - before) * alpha;
                }
                else
                {
                    shown = view.Open;
                }
                if (shown > 0f) open[key] = shown;
            }
            foreach (var (key, prevView) in prev)
            {
                if (prevView.Open <= 0f || doors.ContainsKey(key)) continue;
                moving = true;
                float shown = prevView.Open * (1f - alpha);
                if (shown > 0f) open[key] = shown;
            }
            _doorsMoving = moving;
        }
        objects.Doors.Open = open.Count == 0 ? null : open;
    }

    #endregion

    #region Rotors

    // The parts that turn by themselves (RotatingParts.Advance, docs/game/buildings-production.md "Rotating parts"): each frame the
    // object renderer is told the scheduled wind and what each building's ROTATION_OUTPUT parts turn by, then moves them by the frame's game time
    // (real time x speed, 0 while paused). Display only.
    /// <summary>
    /// Each machine's ROTATION_OUTPUT share, by the building or layout object it is (<see cref="PlaceOf"/>); filled again every frame.
    /// </summary>
    readonly Dictionary<string, float> _rotorOutputs = new(StringComparer.Ordinal);
    /// <summary>
    /// The level buildings' ROTATION_OUTPUT share read from their data, by record id; kept once read.
    /// </summary>
    readonly Dictionary<string, float> _levelRotorOutputs = new(StringComparer.Ordinal);
    /// <summary>
    /// The town machines' buildings and layout objects by site id (<see cref="PlaceOf"/>), kept once made.
    /// </summary>
    readonly Dictionary<string, string> _townMachinePlaces = new(StringComparer.Ordinal);
    /// <summary>
    /// The ids of the sites not complete this frame, whose parts do not turn.
    /// </summary>
    readonly HashSet<string> _unbuiltSites = new(StringComparer.Ordinal);
    /// <summary>
    /// Real time since the last frame's rotor advance (capped at 0.25 s).
    /// </summary>
    readonly Stopwatch _rotorClock = new();

    /// <summary>
    /// Once a frame, with the buildings.
    /// </summary>
    void UpdateRotors(WorldSnapshot snapshot)
    {
        if (host.Gpu?.Objects is not { } objects) return;
        _rotorOutputs.Clear();
        foreach (var m in snapshot.Machines)
            if (!m.IsContainer) _rotorOutputs[PlaceOf(m.Site)] = m.Rotation;
        foreach (var cage in snapshot.Cages)
            if (cage.RackBusy && !_rotorOutputs.ContainsKey(cage.Id)) _rotorOutputs[cage.Id] = LevelRackOutputOf(cage.Record);
        _unbuiltSites.Clear();
        foreach (var site in snapshot.Buildings)
            if (!site.Complete) _unbuiltSites.Add(site.Id);
        objects.Rotors.Output ??= RotorOutputOf;
        objects.Rotors.Unbuilt ??= placed => _unbuiltSites.Contains(placed.PlacementId);
        objects.Rotors.Wind ??= (x, z) => host.ActiveWeather?.World is { } weather ? weather.WindAt(x, z) : (0, Vector2.Zero);
        float real = _rotorClock.IsRunning ? (float)Math.Min(_rotorClock.Elapsed.TotalSeconds, 0.25) : 0;
        _rotorClock.Restart();
        var sim = host.Session.Simulation;
        objects.Rotors.Advance(sim.IsPaused ? 0 : real * (float)sim.Speed);
    }

    /// <summary>
    /// The key a machine's building or layout object is drawn and sounds under: a town machine's is what follows its site id's
    /// <see cref="ProductionSystem.TownWorkPrefix"/>, any other's is its site id. Main thread.
    /// </summary>
    internal string PlaceOf(string site)
    {
        if (!ProductionSystem.IsTownWork(site)) return site;
        if (!_townMachinePlaces.TryGetValue(site, out string? place))
            _townMachinePlaces[site] = place = site[ProductionSystem.TownWorkPrefix.Length..];
        return place;
    }

    /// <summary>
    /// A building's ROTATION_OUTPUT share: a machine's of the simulation, the player's or a town's
    /// (<see cref="Meitou.Simulation.Production.MachineSnapshot.Rotation"/>); a level building it does not run by its data, as its sound emitter is
    /// (engine choice): a generator its output x 0.01, a battery and a machine that needs neither operators nor power its <c>output rate</c>, any
    /// other machine 0, a building without a function 1 (the plain building's).
    /// </summary>
    float RotorOutputOf(PlacedMesh placed)
    {
        if (placed.PieceId is { } piece && _rotorOutputs.TryGetValue(piece, out float share)) return share;
        if (_rotorOutputs.TryGetValue(placed.PlacementId, out share)) return share;
        string id = placed.Owner.StringId;
        if (_levelRotorOutputs.TryGetValue(id, out share)) return share;
        var data = host.Scene.Database is { } db ? MachineData.From(db, placed.Owner) : null;
        share = data is null ? 1
            : data.Function == global::Meitou.Data.World.TownBuildings.CageFunction ? 0
            : data.IsGenerator ? data.PowerOutput * 0.01f
            : data.IsBattery || (data.PowerOperators == 0 && data.PowerOutput == 0) ? data.OutputRate
            : 0;
        _levelRotorOutputs[id] = share;
        return share;
    }

    /// <summary>
    /// A busy level-placed torture rack's ROTATION_OUTPUT share: its <c>output rate</c> (default 1), matching player-built racks.
    /// </summary>
    float LevelRackOutputOf(string recordId) =>
        host.Scene.Database is { } db && db.Find(recordId) is { } rec && MachineData.From(db, rec) is { } data ? data.OutputRate : 1;

    #endregion

    #region Turrets

    // The turrets' turning parts from the snapshot to the object renderer (JointPoses.Turrets, docs/simulation.md "Combat", turrets): a
    // manned, simulated turret (MannedTurret.Angles) is drawn with its parts turned by the angles of the last two snapshots, interpolated by the
    // simulation's alpha. Display only. A turret keeps its last turn when its gunner leaves (the building keeps the turn, as the simulation's turret
    // does); a world change drops them all.
    /// <summary>
    /// The turrets' poses handed to the object renderer, by turret key.
    /// </summary>
    readonly Dictionary<string, TurretPose> _turretPoses = new(StringComparer.Ordinal);
    /// <summary>
    /// The previous snapshot's manned-turret angles, by turret key; filled again every frame.
    /// </summary>
    readonly Dictionary<string, float[]> _previousTurretAngles = new(StringComparer.Ordinal);
    /// <summary>
    /// The turrets whose records are missing (not retried).
    /// </summary>
    readonly HashSet<string> _turretPoseMissing = new(StringComparer.Ordinal);
    /// <summary>
    /// The epoch of the world the turret poses belong to: a new one drops them.
    /// </summary>
    long _turretPosesWorld;

    /// <summary>
    /// Once a frame, with the buildings.
    /// </summary>
    internal void UpdateTurretPoses(WorldSnapshot snapshot)
    {
        if (host.Gpu?.Objects is not { } objects || host.Scene.Database is not { } db) return;
        if (_turretPosesWorld != host.Session.Epoch)
        {
            _turretPosesWorld = host.Session.Epoch;
            _turretPoses.Clear();
            _turretPoseMissing.Clear();
            objects.Joints.Turrets = null;
        }
        _previousTurretAngles.Clear();
        foreach (var c in host.Session.PreviousSnapshot.Characters)
            if (c.Turret is { Simulated: true, Angles: { } before }) _previousTurretAngles[c.Turret.Key] = before;
        float alpha = host.Session.SimulationAlpha;
        bool added = false;
        foreach (var c in snapshot.Characters)
        {
            if (c.Turret is not { Simulated: true, Angles: { } angles } post || _turretPoseMissing.Contains(post.Key)) continue;
            if (!_turretPoses.TryGetValue(post.Key, out var pose))
            {
                if (db.Find(post.BuildingId) is not { } building || TurretGun.From(db, building) is not { } gun)
                {
                    _turretPoseMissing.Add(post.Key);
                    continue;
                }
                _turretPoses[post.Key] = pose = new TurretPose([.. gun.Parts.Select(p => p.Id)]);
                added = true;
            }
            _previousTurretAngles.TryGetValue(post.Key, out var old);
            bool changed = false;
            for (int k = 0; k < pose.Angles.Length && k < angles.Length; k++)
            {
                float shown = old is not null && k < old.Length ? old[k] + (angles[k] - old[k]) * alpha : angles[k];
                if (shown == pose.Angles[k]) continue;
                pose.Angles[k] = shown;
                changed = true;
            }
            if (changed) pose.Version++;
        }
        if (added) objects.Joints.Turrets = new Dictionary<string, TurretPose>(_turretPoses, StringComparer.Ordinal);
    }

    #endregion

    /// <summary>
    /// Caches a building's placement-ghost parts laid out at the origin: buildings without random part groups share one list forever, while those
    /// with random part groups (<see cref="WorldObjectLayout.HasRandomParts"/>) roll with the ghost's world X/Z seed and deduplicate by chosen
    /// variant so <see cref="WorldObjectRenderer.SetGhosts"/> keeps stable list references.
    /// </summary>
    sealed class GhostPartCache(Data.GameDatabase db)
    {
        /// <summary>
        /// Cached parts laid out at the origin with seed (0, 0), by BUILDING record id.
        /// </summary>
        readonly Dictionary<string, IReadOnlyList<PlacedMesh>> _origin = new(StringComparer.Ordinal);

        /// <summary>
        /// Whether a BUILDING record has position-dependent random part choices, by record id.
        /// </summary>
        readonly Dictionary<string, bool> _random = new(StringComparer.Ordinal);

        /// <summary>
        /// Per-building variant caches for buildings whose part choice varies with world position.
        /// </summary>
        readonly Dictionary<string, VariantCache> _variants = new(StringComparer.Ordinal);

        /// <summary>
        /// One building's deduplicated part variants and most recently queried seed.
        /// </summary>
        sealed class VariantCache
        {
            /// <summary>
            /// Chosen part lists keyed by their ordered part string ids.
            /// </summary>
            public readonly Dictionary<string, IReadOnlyList<PlacedMesh>> BySignature = new(StringComparer.Ordinal);

            /// <summary>
            /// Last <see cref="BuildingRandom.Seed"/> queried.
            /// </summary>
            public uint LastSeed;

            /// <summary>
            /// Result returned for <see cref="LastSeed"/> (null before the first lookup).
            /// </summary>
            public IReadOnlyList<PlacedMesh>? LastParts;
        }

        /// <summary>
        /// Parts of <paramref name="id"/> laid out at the origin without a placement position.
        /// </summary>
        public IReadOnlyList<PlacedMesh> AtOrigin(string id)
        {
            if (_origin.TryGetValue(id, out var cached)) return cached;

            return _origin[id] = db.Find(id) is { } record
                ? WorldObjectLayout.Building(db, record, "ghost:" + id, Vector3.Zero, Quaternion.Identity, new BuildingState())
                : [];
        }

        /// <summary>
        /// Parts of <paramref name="id"/> laid out at the origin, seeded from <paramref name="position"/>'s X and Z when the building has random
        /// part choices.
        /// </summary>
        public IReadOnlyList<PlacedMesh> AtPosition(string id, Vector3 position)
        {
            if (db.Find(id) is not { } record) return [];
            if (!IsRandom(id, record)) return AtOrigin(id);

            uint seed = BuildingRandom.Seed(position.X, position.Z);
            if (!_variants.TryGetValue(id, out var cache)) _variants[id] = cache = new VariantCache();
            if (cache.LastParts is not null && cache.LastSeed == seed) return cache.LastParts;

            var laid = WorldObjectLayout.Building(db, record, "ghost:" + id, Vector3.Zero, Quaternion.Identity,
                new BuildingState { SeedPosition = position });
            string signature = string.Join('|', laid.Select(p => p.Source.StringId));
            if (!cache.BySignature.TryGetValue(signature, out var shared)) cache.BySignature[signature] = shared = laid;

            cache.LastSeed = seed;
            cache.LastParts = shared;
            return shared;
        }

        /// <summary>
        /// Cached preview part lists (including interiors when intact, or ruined meshes when destroyed), keyed by <c>(id, destroyed, seed)</c>; the
        /// seed is 0 for a building without random part choices.
        /// </summary>
        readonly Dictionary<(string Id, bool Destroyed, uint Seed), IReadOnlyList<PlacedMesh>> _previews = [];

        /// <summary>
        /// The preview lists by what was chosen (<c>id</c>, <c>destroyed</c> and the parts' string ids), shared by the seeds that choose the same.
        /// </summary>
        readonly Dictionary<(string Id, bool Destroyed, string Parts), IReadOnlyList<PlacedMesh>> _previewVariants = [];

        /// <summary>
        /// Whether a BUILDING record has random choices among its parts or its interior's, by record id.
        /// </summary>
        readonly Dictionary<string, bool> _randomPreview = new(StringComparer.Ordinal);

        /// <summary>
        /// Preview parts of <paramref name="id"/> at the origin with interior meshes (when intact) or ruined meshes (when <paramref name="destroyed"/>
        /// is true), its random parts the ones a building at <paramref name="position"/> gets.
        /// </summary>
        public IReadOnlyList<PlacedMesh> PreviewAtPosition(string id, Vector3 position, bool destroyed)
        {
            if (db.Find(id) is not { } record) return [];
            if (!_randomPreview.TryGetValue(id, out bool random))
                _randomPreview[id] = random = IsRandom(id, record) || WorldObjectLayout.HasRandomInterior(db, record);

            var key = (id, destroyed, random ? BuildingRandom.Seed(position.X, position.Z) : 0);
            if (_previews.TryGetValue(key, out var cached)) return cached;

            var laid = WorldObjectLayout.Building(db, record, "ghost:" + id, Vector3.Zero, Quaternion.Identity,
                new BuildingState(destroyed) { WithInterior = !destroyed, SeedPosition = random ? position : null });
            laid.RemoveAll(m => m.RenderHidden);
            var variant = (id, destroyed, string.Join('|', laid.Select(p => p.Source.StringId)));
            if (!_previewVariants.TryGetValue(variant, out var shared)) _previewVariants[variant] = shared = laid;
            return _previews[key] = shared;
        }

        /// <summary>
        /// Cached <see cref="WorldObjectLayout.HasRandomParts"/> check for <paramref name="record"/>.
        /// </summary>
        bool IsRandom(string id, Data.GameRecord record)
        {
            if (_random.TryGetValue(id, out bool has)) return has;
            return _random[id] = WorldObjectLayout.HasRandomParts(db, record);
        }
    }
}
