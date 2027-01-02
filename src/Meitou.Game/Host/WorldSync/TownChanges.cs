using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The town buildings the world changed under the renderer: the houses the player bought, and the ruins a town override made or undid.
/// </summary>
sealed class TownChanges(GameHost host)
{
    #region Emptied houses

    // The town houses the player bought (WorldSnapshot.EmptiedHouses, docs/simulation.md "Town house purchases"): the purchase destroyed their
    // furniture, so each replaces its level placement in the renderer's runtime placements, the navmesh overlay and the lamps, by its key, as
    // standing and with BuildingPlacement.WithoutInterior set. A bought ruin is a construction site instead, whose own placement says it.
    /// <summary>
    /// The last visible <see cref="WorldSnapshot.EmptiedHouses"/> list. A replica entering or leaving a zone can change it without a world revision.
    /// </summary>
    IReadOnlyList<TownBuilding>? _emptiedList;
    /// <summary>
    /// The bought houses shown, by key.
    /// </summary>
    readonly Dictionary<string, TownBuilding> _shownEmptied = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the town house <paramref name="key"/> was bought, so its furniture is gone.
    /// </summary>
    internal bool IsEmptied(string key) => _shownEmptied.ContainsKey(key);

    /// <summary>
    /// Once a frame, with the ruins.
    /// </summary>
    internal void UpdateEmptiedHouses(WorldSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot.EmptiedHouses, _emptiedList)) return;
        _emptiedList = snapshot.EmptiedHouses;

        var current = new Dictionary<string, TownBuilding>(StringComparer.Ordinal);
        foreach (var b in snapshot.EmptiedHouses) current[b.Key] = b;
        foreach (string key in _shownEmptied.Keys.Where(k => !current.ContainsKey(k)).ToArray()) HideEmptied(key);
        foreach (var b in current.Values)
            if (!_shownEmptied.ContainsKey(b.Key)) ShowEmptied(b);
    }

    /// <summary>
    /// Shows a bought house: its placement standing and without interior to the renderer, the navmesh (when its <c>path mode</c> is not 0),
    /// the lamps and the effects.
    /// </summary>
    void ShowEmptied(TownBuilding building)
    {
        if (building.Resolved is not { } resolved) return;
        var placement = resolved.Placement with { DestroyedOverride = false, WithoutInterior = true };
        host.ObjectSpace?.AddRuntime(placement);
        if (host.Nav is not null && host.BuildingSync.BuildData().TryGetValue(resolved.Record.StringId, out var data) && data.PathMode != 0)
            host.Nav.AddRuntimeBuilding(placement);
        if (host.ActiveLamps is { } lamps && host.Scene.Database is { } db && host.Scene.Objects is { } objects)
            lamps.SetRuntime(building.Key,
                WorldLights.ForBuilding(db, objects.Levels, resolved with { Placement = placement, Destroyed = false }, objects.Layouts));
        EmptiedEffects(building, emptied: true);
        _shownEmptied[building.Key] = building;
    }

    /// <summary>
    /// Takes a bought house out of the renderer, the navmesh and the lamps and gives back the level's effects, unless a player site or a ruin now
    /// draws it.
    /// </summary>
    void HideEmptied(string key)
    {
        if (!_shownEmptied.Remove(key, out var building)) return;
        if (host.BuildingSync.ShownBuildings.ContainsKey(key) || ShownRuins.ContainsKey(key)) return;   // another overlay draws it now

        if (host.LevelEditorHost.LevelEdits.IsCleared(key)) ReplaceEffects(building, null);
        else EmptiedEffects(building, emptied: false);

        host.ObjectSpace?.RemoveRuntime(key);
        host.Nav?.RemoveRuntimeBuilding(key);
        host.ActiveLamps?.RemoveRuntime(key);
    }

    /// <summary>
    /// A bought house's particle effects: those of its own and its exterior layout while <paramref name="emptied"/> (its furniture is gone), else
    /// the level's.
    /// </summary>
    void EmptiedEffects(TownBuilding building, bool emptied)
    {
        if (building.Resolved is not { } resolved) return;
        var placement = resolved.Placement with { DestroyedOverride = false, WithoutInterior = true };
        ReplaceEffects(building, emptied ? placement : building.Destroyed ? null : resolved.Placement);
    }

    /// <summary>
    /// A new world: the old one's bought houses leave the navmesh overlay (unless <paramref name="keepNav"/> says the navmesh was already prepared
    /// for the new world); the renderer and lamps forget their runtime placements with the sites'.
    /// </summary>
    internal void ForgetEmptiedHouses(bool keepNav = false)
    {
        if (!keepNav && _shownEmptied.Count > 0) host.Nav?.UpdateRuntimeBuildings(_shownEmptied.Keys, []);
        _shownEmptied.Clear();
        _emptiedList = null;
    }

    #endregion

    #region Ruins

    // The town buildings a town override ruined, stood up again, swapped or took away, or that were laid out afresh (WorldSnapshot.Ruins,
    // docs/game/buildings-production.md "Ruined by residents", docs/game/factions-squads-towns.md "Town residents"): each replaces its level
    // placement in the renderer's runtime placements, the navmesh overlay and the lamps, by its key, with BuildingPlacement.DestroyedOverride set and
    // its layout names; a ruin's particle effects go, a standing one's come.
    /// <summary>
    /// The last visible <see cref="WorldSnapshot.Ruins"/> list. A replica entering or leaving a zone can change it without a world revision.
    /// </summary>
    IReadOnlyList<RuinedBuilding>? _ruinsList;
    /// <summary>
    /// The ruined or stood-up town buildings shown, by key.
    /// </summary>
    internal readonly Dictionary<string, RuinedBuilding> ShownRuins = new(StringComparer.Ordinal);

    /// <summary>
    /// The town building <paramref name="key"/> as it is drawn: the world's own of <see cref="ShownRuins"/>, whose layouts can be others than the
    /// host's population data has (a replica's data stays as its boot laid it out), else <paramref name="building"/>, that data's.
    /// </summary>
    internal TownBuilding? Drawn(string key, TownBuilding? building) =>
        ShownRuins.TryGetValue(key, out var ruin) ? ruin.Building : building;

    /// <summary>
    /// Once a frame, before the player's sites are diffed (a ruin the player buys becomes one of them). The navmesh takes the frame's ruins in one
    /// update, each loaded zone they reach rebuilt once.
    /// </summary>
    internal void UpdateRuins(WorldSnapshot snapshot)
    {
        RedoPendingEffects();
        if (ReferenceEquals(snapshot.Ruins, _ruinsList)) return;
        _ruinsList = snapshot.Ruins;

        var current = new Dictionary<string, RuinedBuilding>(StringComparer.Ordinal);
        foreach (var r in snapshot.Ruins) current[r.Building.Key] = r;
        var navRemoves = new List<string>();
        var navAdds = new List<BuildingPlacement>();
        _levelAgain.Clear();
        var swapped = SwappedPlacements();
        foreach (string key in ShownRuins.Keys.Where(k => !current.ContainsKey(k)).ToArray()) HideRuin(key, navRemoves);
        foreach (var r in current.Values)
        {
            bool same = ShownRuins.TryGetValue(r.Building.Key, out var shown) && ReferenceEquals(shown.Building, r.Building)
                && (shown.Destroyed, shown.Swapped, shown.Gone) == (r.Destroyed, r.Swapped, r.Gone);
            if (!same) ShowRuin(r, navRemoves, navAdds);
        }

        host.Nav?.UpdateRuntimeBuildings(navRemoves, navAdds);
        SetLevelEffects(_levelAgain);
        var swappedNow = SwappedPlacements();
        if (!swapped.SequenceEqual(swappedNow)) host.BuildingSync.Footprints?.Swap(swappedNow);   // it indexes the whole world again
    }

    /// <summary>
    /// The buildings of this frame that were another BUILDING than the level's, or none, and are the level's again: their effects are laid out from
    /// it, in one pass (<see cref="SetLevelEffects"/>).
    /// </summary>
    readonly HashSet<string> _levelAgain = new(StringComparer.Ordinal);

    /// <summary>
    /// The placements of the shown buildings that are another BUILDING than the level's, or none, for what reads the level data (picking, the
    /// placement checks).
    /// </summary>
    internal List<BuildingPlacement> SwappedPlacements() =>
        [.. ShownRuins.Values.Where(r => r.Swapped || r.Gone).Select(r => r.Shown()).OfType<BuildingPlacement>()];

    /// <summary>
    /// Shows a ruined, stood-up or swapped town building: its placement (<see cref="RuinedBuilding.Shown"/>) to the renderer, the navmesh (when its
    /// <c>path mode</c> is not 0, it takes another building's place or it is furnished otherwise, into <paramref name="navAdds"/>) and the lamps,
    /// and its effects.
    /// </summary>
    void ShowRuin(RuinedBuilding ruin, List<string> navRemoves, List<BuildingPlacement> navAdds)
    {
        if (ruin.Building.Resolved is not { } resolved || ruin.Shown() is not { } placement) return;
        string key = ruin.Building.Key;
        if (ShownRuins.ContainsKey(key)) HideRuin(key, navRemoves);
        host.ObjectSpace?.AddRuntime(placement);
        bool walked = host.BuildingSync.BuildData().TryGetValue(resolved.Record.StringId, out var data) && data.PathMode != 0;
        bool changed = ruin.Swapped || ruin.Gone || placement.FurnitureOwner is not null;
        if (host.Nav is not null && (walked || changed)) navAdds.Add(placement);
        if (host.ActiveLamps is { } lamps && host.Scene.Database is { } db && host.Scene.Objects is { } objects)
        {
            var shown = resolved with { Placement = placement, Destroyed = ruin.Destroyed };
            var lights = ruin.Gone ? [] : WorldLights.ForBuilding(db, objects.Levels, shown, objects.Layouts);
            if (HubDistrict.IsPublic(ruin.Building)) LightHub(lights);

            lamps.SetRuntime(key, lights);
        }

        RuinEffects(ruin.Building, ruin.Destroyed || ruin.Gone);
        _levelAgain.Remove(key);
        ShownRuins[key] = ruin;
    }

    /// <summary>
    /// The Clans restoration fits its street lamps with amber glass. Leave the game's torches and furnished interiors alone.
    /// </summary>
    static void LightHub(List<WorldLight> lights)
    {
        for (int i = 0; i < lights.Count; i++)
        {
            var lamp = lights[i];
            if (lamp.Interior || lamp.OpenFire) continue;

            lights[i] = lamp with { Colour = LampWarmth.Amber(lamp.Colour, lamp.BuildingId is HubStreets.Spotlight or HubStreets.Searchlight) };
        }
    }

    /// <summary>
    /// Takes a ruin out of the renderer, the navmesh (into <paramref name="navRemoves"/>) and the lamps and gives back the level's effects, unless a
    /// player site or a bought house now draws it.
    /// </summary>
    void HideRuin(string key, List<string> navRemoves)
    {
        if (!ShownRuins.Remove(key, out var ruin)) return;
        if (host.BuildingSync.ShownBuildings.ContainsKey(key) || _shownEmptied.ContainsKey(key))
            return;   // the player's site or bought house now: its placement is its own
        RuinEffects(ruin.Building, ruin.Building.Destroyed);   // as the level data has it
        if (ruin.Swapped || ruin.Gone) _levelAgain.Add(key);
        host.ObjectSpace?.RemoveRuntime(key);
        navRemoves.Add(key);
        host.ActiveLamps?.RemoveRuntime(key);
    }

    /// <summary>
    /// The building's particle effects: none for a ruin, else those it has standing.
    /// </summary>
    void RuinEffects(TownBuilding building, bool destroyed)
    {
        if (building.Resolved is not { } resolved) return;
        ReplaceEffects(building, destroyed ? null : resolved.Placement with { DestroyedOverride = false });
    }

    /// <summary>
    /// A new world: the old one's ruins leave the navmesh overlay (unless <paramref name="keepNav"/> says the navmesh was already prepared for the
    /// new world); the renderer and lamps forget their runtime placements with the sites'.
    /// </summary>
    internal void ForgetRuins(bool keepNav = false)
    {
        if (!keepNav && ShownRuins.Count > 0) host.Nav?.UpdateRuntimeBuildings(ShownRuins.Keys, []);
        ShownRuins.Clear();
        _ruinsList = null;
        host.BuildingSync.Footprints?.Swap([]);
    }

    /// <summary>
    /// Whether the level data has the placement as a ruin (its state's <c>destroyed</c>).
    /// </summary>
    internal bool LevelDestroyed(BuildingPlacement placement) =>
        host.Scene.Objects?.Levels is { } levels
            && placement.StateId is { } id
            && levels.Zones.TryGetValue(placement.StateZone ?? placement.Zone, out var zone)
            && zone.Find(id)?.GetBool("destroyed") == true;

    #endregion

    #region Effects

    /// <summary>
    /// Set while the world's building effects are still being read: they would put a ruin's or a bought house's back, so theirs are set again once
    /// they are in.
    /// </summary>
    bool _effectsPending;
    /// <summary>
    /// The placements whose effects are no longer the level's (<see cref="ReplaceEffects"/>), by key, whatever shows them now: a ruin the player
    /// bought is a site by then. <see cref="RestoreLevelEffects"/> gives them back.
    /// </summary>
    readonly HashSet<string> _replacedEffects = new(StringComparer.Ordinal);

    /// <summary>
    /// Replaces a town building's particle effects (its own and its layouts', under its key and <c>key/item</c>, as the world's are laid out,
    /// <see cref="BuildingEffects.ForBuilding"/>) with those of <paramref name="shown"/>, standing; none when null. Everything under its key goes,
    /// whichever layout laid it: the world's read laid the level state's layout, where a loaded save's residents can name another
    /// (<see cref="BuildingPlacement.InteriorLayout"/>), so the level layout's fires stayed in a bought, emptied house (#2175).
    /// </summary>
    void ReplaceEffects(TownBuilding building, BuildingPlacement? shown)
    {
        if (host.ActiveEffects is not { } particles || building.Resolved is not { } resolved || host.Scene.Database is not { } db
                || host.Scene.Objects is not { } objects)
            return;

        if (host.LevelEffectsPending) _effectsPending = true;
        _replacedEffects.Add(resolved.Placement.Key);
        particles.RemovePlacementEffects(resolved.Placement.Key);
        if (building.Key != resolved.Placement.Key) particles.RemovePlacementEffects(building.Key);
        if (shown is null) return;

        SetEffects(particles,
            BuildingEffects.ForBuilding(db, objects.Levels, resolved with { Placement = shown, Destroyed = false }, objects.Layouts));
    }

    /// <summary>
    /// A new world: the buildings the old one changed (<see cref="ReplaceEffects"/>) and <paramref name="sites"/>, its level buildings drawn as
    /// sites, get the level's own effects back, as the world's read laid them. The new world's ruins and bought houses then replace their own.
    /// Nothing while that read is still to come: it sets every building's.
    /// </summary>
    internal void RestoreLevelEffects(IEnumerable<string> sites)
    {
        var changed = new HashSet<string>(_replacedEffects, StringComparer.Ordinal);
        changed.UnionWith(sites);
        _replacedEffects.Clear();
        SetLevelEffects(changed);
    }

    /// <summary>
    /// The level's own effects for the buildings <paramref name="changed"/>; nothing while the world's are still being read.
    /// </summary>
    void SetLevelEffects(HashSet<string> changed)
    {
        if (changed.Count == 0 || host.LevelEffectsPending || host.ActiveEffects is not { } particles
                || host.Scene.Database is not { } db || host.Scene.Objects is not { } objects)
            return;

        foreach (string key in changed) particles.RemovePlacementEffects(key);
        foreach (var b in objects.Levels.Buildings())
        {
            if (!changed.Contains(b.Key)) continue;
            if (BuildingPlacements.Resolve(b, db, objects.Levels, (x, z) => host.ActiveGround((float)x, (float)z)) is not { } resolved) continue;

            SetEffects(particles, BuildingEffects.ForBuilding(db, objects.Levels, resolved, objects.Layouts));
        }
    }

    /// <summary>
    /// Sets <paramref name="effects"/> under their placements.
    /// </summary>
    static void SetEffects(Rendering.Particles.IEffectGroups particles, List<PlacedEffect> effects)
    {
        foreach (var group in effects.GroupBy(e => e.PlacementId)) particles.SetBuildingEffects(group.Key, [.. group]);
    }

    /// <summary>
    /// Once the world's building effects are in: the ruins' and the bought houses' effects set again over them.
    /// </summary>
    void RedoPendingEffects()
    {
        if (!_effectsPending || host.LevelEffectsPending) return;

        _effectsPending = false;
        foreach (var r in ShownRuins.Values) RuinEffects(r.Building, r.Destroyed || r.Gone);
        foreach (var b in _shownEmptied.Values) EmptiedEffects(b, emptied: true);
    }

    #endregion
}