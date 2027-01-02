using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// A town building a town override has ruined, or stood up again, against what the level data has, or one laid out afresh (its placement names its
/// layouts, <see cref="FixtureRegistry.LayoutsFromSave"/>), or one its town's new faction swapped (<see cref="TownSwaps"/>);
/// <see cref="FixtureRegistry.Ruins"/>.
/// </summary>
public sealed record RuinedBuilding(TownBuilding Building, bool Destroyed)
{
    /// <summary>
    /// Whether it is another BUILDING than the level data has there, or stands where that has none.
    /// </summary>
    public bool Swapped { get; init; }

    /// <summary>
    /// Whether nothing stands there now (the town's faction does not have it made); <see cref="Building"/> is the last one that did.
    /// </summary>
    public bool Gone { get; init; }

    /// <summary>
    /// The placement that takes the level one's place for the renderer and the navmesh: one of no BUILDING when it is gone. Null for a building
    /// without a placement.
    /// </summary>
    public BuildingPlacement? Shown()
    {
        if (Building.Resolved is not { } resolved) return null;
        if (!Gone) return resolved.Placement with { DestroyedOverride = Destroyed };

        return resolved.Placement with { BuildingId = "", InteriorLayout = null, ExteriorLayout = null, DestroyedOverride = false };
    }
}

/// <summary>
/// The registry's town ruins: the buildings a town override ruined or restored, and the ones code mods damaged, ruined or stood up.
/// </summary>
public sealed partial class FixtureRegistry
{
    /// <summary>
    /// The town buildings whose ruin state a town override changed from the level data's, by key (docs/game/buildings-production.md "Ruined
    /// by residents").
    /// </summary>
    readonly Dictionary<string, RuinedBuilding> _ruins = new(StringComparer.Ordinal);

    /// <summary>
    /// The town buildings whose ruin state differs from the level data's or that were laid out afresh (the host draws, paths and lights them so);
    /// <see cref="RuinsRevision"/> counts changes.
    /// </summary>
    public IReadOnlyCollection<RuinedBuilding> Ruins => _ruins.Values;
    /// <summary>
    /// Counts changes of <see cref="Ruins"/>.
    /// </summary>
    public long RuinsRevision { get; private set; }
    /// <summary>
    /// The cache of the published ruins and the revision it was made at.
    /// </summary>
    (long Revision, RuinedBuilding[] List) _publishedRuins = (0, []);
    /// <summary>
    /// The condition code mods' damage left on town buildings (<see cref="DamageBuilding"/>).
    /// </summary>
    readonly BuildingConditions _conditions = new();
    /// <summary>
    /// Building-state key (bool, Meitou's own) marking a non-human building preserved by <see cref="ApplyKeptBuildings"/> so reload's
    /// <see cref="ApplyTownRuins(World, PopulationData, int)"/> does not overwrite its kept standing or ruined state.
    /// </summary>
    internal const string KeptBuildingKey = "meitou kept building";
    /// <summary>
    /// Non-human building keys currently preserved by <see cref="ApplyKeptBuildings"/> (cleared on a later replacement or update that omits them).
    /// </summary>
    readonly HashSet<string> _keptBuildings = new(StringComparer.Ordinal);
    /// <summary>
    /// Building keys whose saved <see cref="KeptBuildingKey"/> was cleared in this session and must be stripped on the next save.
    /// </summary>
    readonly HashSet<string> _clearedKeptBuildings = new(StringComparer.Ordinal);

    /// <summary>
    /// <see cref="Ruins"/> as an array made again only when they changed (the snapshot's).
    /// </summary>
    public IReadOnlyList<RuinedBuilding> PublishedRuins()
    {
        if (_publishedRuins.Revision != RuinsRevision) _publishedRuins = (RuinsRevision, [.. _ruins.Values]);
        return _publishedRuins.List;
    }

    /// <summary>
    /// Whether a town building is a ruin now: as its rebuild site has it, else as a town override left it, else as its save or the level data has it.
    /// </summary>
    public bool IsDestroyed(TownBuilding b) => RuinNow(b.Key) ?? SavedDestroyed(b);

    /// <summary>
    /// Whether town building <paramref name="building"/> is a ruin as its rebuild site has it, else as <see cref="Ruins"/> does; null when neither
    /// has it.
    /// </summary>
    bool? RuinNow(string building) =>
        PropertySite(building)?.Destroyed ?? (_ruins.TryGetValue(building, out var r) ? r.Destroyed : null);

    /// <summary>
    /// A town building's condition, 0 to 1 of whole, as code mods' damage left it (<see cref="DamageBuilding"/>): 1 when none is kept (a building
    /// no mod damaged, one stood up again, or one ruined otherwise), 0 for a ruin a code mod made.
    /// </summary>
    public float Condition(string building) => _conditions.Of(building);

    /// <summary>
    /// Gradually repairs damaged (non-ruined) NPC-owned town buildings whose <see cref="BuildingConditions"/> value lies between 0 and 1.
    /// </summary>
    internal void RepairDamagedConditions(World world, float delta, Func<System.Numerics.Vector3, bool> outOfCombat)
    {
        if (delta <= 0) return;

        var current = _conditions.Published();
        if (current.Count == 0) return;

        List<(string Building, float Next)>? updates = null;
        foreach (var (building, condition) in current)
        {
            if (condition <= 0 || condition >= 1) continue;
            if (RegisteredBuilding(world, building) is not var (data, site, b)) continue;
            if (HumanOwned(data, site, b, world) || IsDestroyed(b) || !outOfCombat(b.Position)) continue;

            (updates ??= []).Add((building, condition + delta));
        }

        if (updates is null) return;

        foreach (var (building, next) in updates) _conditions.Set(building, next);
    }

    /// <summary>
    /// The kept conditions (<see cref="Condition"/>, each below 1) by building key, as a copy made again only when they changed (the snapshot's).
    /// </summary>
    public IReadOnlyDictionary<string, float> PublishedConditions() => _conditions.Published();

    /// <summary>
    /// Whether a code mod may damage, ruin or stand up town building <paramref name="building"/> (its key; docs/modding.md "Damaging town buildings";
    /// engine API, not in the original): a building of a registered town that is no human faction's and has a ruin (<see
    /// cref="ResidentRuins.CanBeDestroyed"/>: a <c>destroyed mesh</c>, or a wall gate). Serial phases only.
    /// </summary>
    public bool CanRuin(World world, string building) => Ruinable(world, building) is not null;

    /// <summary>
    /// Sets town building <paramref name="building"/> a ruin, or stands it up again whole, as a town override's housing does (<see cref="SetRuin"/>;
    /// engine API, not in the original): a ruin loses its fixtures and item slots with what they hold, its condition is 0, and the squads living in
    /// it move out with their shop as from a building the player took over (<see cref="MoveResidentsOut"/>); one stood up is laid out standing
    /// from its layout names and registered again with its fixtures and item slots, its condition 1, and a house an earlier owner left half rebuilt
    /// is stood up whole too (its rebuild site goes, <see cref="DropRebuildSite"/>). Saved as an override's ruins are, a
    /// ruin stood up with Meitou's mark (<see cref="BuildingConditions.StoodKey"/>); a load keeps either under a town override
    /// (<see cref="ApplyTownRuins(World, PopulationData, int)"/>). False, changing nothing, in the parallel phase, for a building
    /// <see cref="CanRuin"/> refuses and one already in that state.
    /// </summary>
    public bool SetRuined(World world, string building, bool destroyed)
    {
        if (world.Characters.Phase == TablePhase.Parallel || Ruinable(world, building) is not var (data, site, b)) return false;
        if (destroyed ? IsDestroyed(b) : !RuinOrUnfinished(b)) return false;

        if (destroyed)
        {
            _conditions.Set(building, 0);
            SetRuin(world, data, site, b, true);
            MoveResidentsOut(world, building);
            return true;
        }

        SetRuin(world, data, site, b, false);
        _conditions.Set(building, 1);
        _conditions.MarkStood(building, true);   // else a load ruins it again: a level ruin, or a ruined residents' home
        RegisterStood(world, data, site, building);
        return true;
    }

    /// <summary>
    /// A server operator makes town house <paramref name="building"/> a ruin again (RCON <c>ruin</c>, docs/dedicated-server.md "RCON"): a house no
    /// human faction holds, its rebuild site (one a clan rebuilt it with before a reclaim) gone, ruined as <see cref="SetRuined"/> does. Null when
    /// done, else why not. Serial phases only.
    /// </summary>
    internal string? OperatorRuin(World world, string building)
    {
        if (OwnedByHuman(world, building) || world.Players.Locked(building)) return "a human faction holds it (reclaim it first)";
        if (Ruinable(world, building) is null) return "no town building that has a ruin";

        return SetRuined(world, building, true) ? null : "it is a ruin already";
    }

    /// <summary>
    /// Lowers town building <paramref name="building"/>'s condition by <paramref name="amount"/> (of whole, clamped at 0) on behalf of faction
    /// <paramref name="attacker"/> (-1: none named), and the observers hear of it (<see cref="ITownBuildingObserver.BuildingDamaged"/>); at 0 it
    /// becomes a ruin right after (<see cref="SetRuined"/>). Engine API, not in the original. False, changing nothing, in the parallel phase, for
    /// an amount that is not positive and finite, a building <see cref="CanRuin"/> refuses and a ruin.
    /// </summary>
    public bool DamageBuilding(World world, string building, float amount, int attacker = -1)
    {
        if (!float.IsFinite(amount) || amount <= 0 || world.Characters.Phase == TablePhase.Parallel) return false;
        if (Ruinable(world, building) is not var (_, _, b) || IsDestroyed(b)) return false;

        float was = _conditions.Of(building);
        float condition = Math.Max(was - amount, 0);
        _conditions.Set(building, condition);
        world.TownBuildingObservers.Damaged(world, new TownBuildingDamage(world.Tick, building, condition, was - condition, attacker));

        // An observer may have stood it up or damaged it again in the call: only one still at 0 is ruined.
        if (_conditions.Of(building) <= 0) SetRuined(world, building, true);
        return true;
    }

    /// <summary>
    /// The population data, town site and building of <paramref name="building"/> when <see cref="CanRuin"/> allows it; null otherwise.
    /// </summary>
    (PopulationData Data, int Site, TownBuilding Building)? Ruinable(World world, string building)
    {
        if (RegisteredBuilding(world, building) is not var (data, site, b)) return null;
        if (HumanOwned(data, site, b, world) || data.Db.Find(b.BuildingId) is not { } record) return null;

        return ResidentRuins.CanBeDestroyed(data.Db, record) ? (data, site, b) : null;
    }

    /// <summary>
    /// A building of a registered town a code mod stood up again gets what a standing one has, as a town override's reset building does
    /// (<see cref="RegisterAgain"/>): its fixtures and item slots, as its level and save have them.
    /// </summary>
    void RegisterStood(World world, PopulationData data, int site, string building)
    {
        if (!_sites.Contains(site) || data.Sites[site].Buildings.FirstOrDefault(b => b.Key == building) is not { } stood) return;

        Unregister(world, building);
        RegisterBuilding(world, data, site, stood, data.FactionOfSite(site));
        world.ItemSlots.PlaceBuilding(world, data, site, stood);
        Bind(world);
        DropDerivedLists();
    }

    /// <summary>
    /// The ruins of a replaced town's residents (the original reads the town's zone back from the level file and houses the replacement's residents,
    /// whose ruined templates ruin their homes and whose others stand theirs up, <c>FUN_14057f1f0</c>), for its buildings that are no human faction's:
    /// in its own zone a home is a ruin as its template says, any other building as its level file has it; in other zones (which keep their state)
    /// a home of a ruined template becomes a ruin, and one saved standing stands. A loaded save applies them again from its replacements; what
    /// changed a building after the replacement holds (<see cref="ChangedSince"/>).
    /// </summary>
    public void ApplyTownRuins(World world, PopulationData data, int site)
    {
        var town = data.Sites[site];
        bool Own(TownBuilding b) =>
            b.Zone == town.Zone && !HumanOwned(data, site, b, world) && !_conditions.SetByMod(b.Key) && !_keptBuildings.Contains(b.Key);

        HashSet<string> own = [.. town.Buildings.Where(Own).Select(b => b.Key)];
        RelayTown(world, data, site,
                own.Where(key => Saved?.GetValueOrDefault(key)?.Strings.ContainsKey(ResidentRuins.InteriorKey) != true).ToHashSet());
        ApplyTownRuins(world, data, site, own);
    }

    /// <summary>
    /// Applies a town's resident ruins: the homes its override ruins are destroyed, the ones it no longer ruins restored. In other zones a home
    /// stands when its template stands it right after its override housed the residents (<paramref name="housed"/>), or when the save has it
    /// standing (a level ruin the override stood up, which the level data would ruin again). A load leaves alone what changed since the override.
    /// </summary>
    void ApplyTownRuins(World world, PopulationData data, int site, HashSet<string> reset, bool housed = false)
    {
        var town = data.Sites[site];
        var homes = HomesIn(world, data, site, town.Buildings);
        foreach (var b in town.Buildings.ToList())
        {
            if (HumanOwned(data, site, b, world) || !housed && (ChangedSince(b) || _keptBuildings.Contains(b.Key))) continue;

            bool home = homes.TryGetValue(b.Key, out var template);
            bool ruined = home && ResidentRuins.Ruins(data.Db, template!, b);
            if (reset.Contains(b.Key)) SetRuin(world, data, site, b, home ? ruined : b.LevelDestroyed);
            else if (ruined || home && (housed || SavedIntact(b))) SetRuin(world, data, site, b, ruined);
        }
    }

    /// <summary>
    /// Whether the loaded save has building <paramref name="b"/> as something changed it after its town was replaced, as the replacement ends both:
    /// a ruin a code mod made or a level ruin it stood up (<see cref="SetRuined"/>), or the rebuild site an earlier human owner left.
    /// </summary>
    bool ChangedSince(TownBuilding b) => _conditions.SetByMod(b.Key) || HasRebuildSite(Saved?.GetValueOrDefault(b.Key));

    /// <summary>
    /// Whether the loaded save has a town building standing (<c>destroyed</c> false).
    /// </summary>
    bool SavedIntact(TownBuilding b) => Saved?.GetValueOrDefault(b.Key) is { } saved && !saved.Bools.GetValueOrDefault("destroyed", true);

    /// <summary>
    /// A loaded save's ruins of standing level buildings that are no human faction's (an override's homes outside its zone, kept by later overrides
    /// too): their saved <c>destroyed</c>; and its standing homes that housing would ruin now (<see cref="SavedStanding"/>); the condition code
    /// mods' damage left on them (<see cref="Condition"/>) and the ruins a code mod stood up, which stand. One with a rebuild site is
    /// listed as the site was saved, until the town makes the site again (<see cref="RegisterTownConstruction"/>). Before
    /// <see cref="ApplyTownRuins(World, PopulationData, int)"/> sets the replaced towns' own zones.
    /// </summary>
    public void RuinsFromSave(World world, PopulationData data)
    {
        if (Saved is null) return;
        foreach (var site in data.Sites)
        {
            foreach (var b in site.Buildings)
            {
                if (Saved.GetValueOrDefault(b.Key) is not { } saved) continue;

                _conditions.Read(b.Key, saved);   // a human faction's too: its stood-up mark holds once it is back with its city
                if (HumanOwned(data, site.Index, b, world))
                {
                    StandTakenOver(data, site.Index, b, saved);
                    continue;
                }

                if (HasRebuildSite(saved))
                {
                    ListRuin(b, SavedDestroyed(b));
                    continue;
                }

                if (saved.Bools.GetValueOrDefault(KeptBuildingKey))
                {
                    _keptBuildings.Add(b.Key);
                    SetRuin(world, data, site.Index, b, saved.Bools.GetValueOrDefault("destroyed"));
                    continue;
                }

                bool ruin = !b.Destroyed && saved.Bools.GetValueOrDefault("destroyed");
                bool levelRuin = ruin && SavedLevelRuin(b, saved);
                if (levelRuin) _savedLevelRuins.Add(b.Key);

                if (ruin && !levelRuin)
                    SetRuin(world, data, site.Index, b, true);
                else if (SavedStanding(data.Db, b, saved) || b.Destroyed && _conditions.Stood(b.Key))
                    SetRuin(world, data, site.Index, b, false);
            }
        }
    }

    /// <summary>
    /// A level ruin that was stood up and then taken over (<see cref="TakeOverBuilding"/>) is laid out standing, so it has the objects its saved
    /// contents belong in. Not through <see cref="SetRuin"/>, which would end the rebuild site of one still half built.
    /// </summary>
    void StandTakenOver(PopulationData data, int site, TownBuilding b, Data.Fcs.FcsRecord saved)
    {
        if (b.Destroyed && SavedTakenOver(b.Key) && !saved.Bools.GetValueOrDefault("destroyed", true)) ListRuin(data.Stand(site, b), false);
    }

    /// <summary>
    /// The standing buildings whose record in the loaded save still has the level file's <c>destroyed</c> (<see cref="SavedLevelRuin"/>): the next
    /// save has them standing (<see cref="WriteRuins"/>), so no later load, here or in the original, reads a ruin.
    /// </summary>
    readonly HashSet<string> _savedLevelRuins = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a home that housing ruins now stands in the save: the save has it intact as the home of another template, one that ruins no
    /// building (the housing differs from the one the save was made under, e.g. a mod added residents to the town: The Hub's bar, issue #673).
    /// The save's residents live there, so its state holds.
    /// </summary>
    internal static bool SavedStanding(Data.GameDatabase db, TownBuilding b, Data.Fcs.FcsRecord saved) =>
        b.RuinedByResidents && !saved.Bools.GetValueOrDefault("destroyed", true)
        && saved.Strings.GetValueOrDefault(ResidentRuins.ResidentsTemplateKey) is { Length: > 0 } template && template != b.ResidentsTemplate
        && db.Find(template) is { } record && !record.GetBool("building ruined");

    /// <summary>
    /// A registered building that became a ruin loses what a ruin has none of (<see cref="FixturesOf"/>): its doors and own lock, its interior's
    /// objects with their contents and its seats, and its item slots with the items lying in them (setting a house destroyed destroys its
    /// interior's objects and item groups with their items, docs/game/buildings-production.md "A ruin's objects take their items with them").
    /// Whoever lies or is held in one is let out first, as when a bought house is emptied.
    /// </summary>
    void Ruin(World world, TownBuilding b)
    {
        RemoveSeats(world, b.Key);
        world.ItemSlots.EmptyBuilding(world, b);
        if (!_byBuilding.TryGetValue(b.Key, out var list)) return;

        var kept = new List<Fixture>();
        AddDummies(-1, b, -1, kept, layoutObjects: false);
        var keep = kept.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var f in list.Where(f => !keep.Contains(f.Id)).ToArray())
        {
            LetOut(world, f);
            world.Furniture.Forget(f.Id);
            list.Remove(f);
            _all.Remove(f);
            _byId.Remove(f.Id);
        }

        DropDerivedLists();
        _doors?.SetDoorsBlocked(b.Key, false);
    }

    /// <summary>
    /// Writes each ruined or stood-up building's <c>destroyed</c> into its saved record (those outside a reset zone have no other writer of it), and
    /// the layout names of each one laid out afresh; a building listed only for its layouts keeps its saved <c>destroyed</c>, but a home an override
    /// furnished anew takes the state the override left (a saved ruin it stood up stands as the level has it), and a saved ruin a code mod stood
    /// up stands (<see cref="SetRuined"/>). First the saved level ruins that stand (<see cref="_savedLevelRuins"/>).
    /// </summary>
    void WriteRuins(IReadOnlyDictionary<string, Data.Fcs.FcsRecord> states)
    {
        foreach (string key in _savedLevelRuins)
            if (states.TryGetValue(key, out var stood)) stood.Bools["destroyed"] = false;

        foreach (var (key, ruin) in _ruins)
        {
            if (ruin.Gone || !states.TryGetValue(key, out var state)) continue;
            if (ruin.Destroyed != ruin.Building.Destroyed || ruin.Destroyed != SavedDestroyed(ruin.Building) || _rebuilt.Contains(key)
                || _keptBuildings.Contains(key))
            {
                state.Bools["destroyed"] = ruin.Destroyed;
            }
            WriteLayouts(ruin.Building, state);
        }

        foreach (string key in _keptBuildings)
            if (states.TryGetValue(key, out var kept)) kept.Bools[KeptBuildingKey] = true;
        foreach (string key in _clearedKeptBuildings)
            if (states.TryGetValue(key, out var cleared)) cleared.Bools.Remove(KeptBuildingKey);
    }

    /// <summary>
    /// Sets a town building's ruin state. One laid out as a ruin that stands now is laid out standing from the layout names it has (housing
    /// furnishes it from them: docs/game/factions-squads-towns.md "Town residents"); in a registered town its fixtures and item slots come when the
    /// town registers it again (<see cref="TownReplaced"/>, <see cref="SetRuined"/>). A registered one that became a ruin loses them
    /// (<see cref="Ruin"/>). The rebuild site an earlier owner left goes, also when the building already was in that state. One that stands again is
    /// whole (<see cref="Condition"/>), and the observers hear of every change (<see cref="ITownBuildingObserver"/>).
    /// </summary>
    void SetRuin(World world, PopulationData data, int site, TownBuilding b, bool destroyed)
    {
        bool was = IsDestroyed(b);
        DropRebuildSite(world, data, b);
        if (!destroyed) b = data.Stand(site, b);
        ListRuin(b, destroyed);
        if (was == destroyed) return;

        if (destroyed) _conditions.MarkStood(b.Key, false);
        else _conditions.Set(b.Key, 1);

        if (_sites.Contains(site)) RuinRegistered(world, data, b, destroyed);
        world.TownBuildingObservers.RuinChanged(world, b.Key, destroyed);
    }

    /// <summary>
    /// A registered building's change of ruin state: a ruin loses its fixtures (<see cref="Ruin"/>) and leaves the sight, one stood up comes back
    /// into it.
    /// </summary>
    void RuinRegistered(World world, PopulationData data, TownBuilding b, bool destroyed)
    {
        if (destroyed) Ruin(world, b);
        if (data.Sight is not { } sight) return;
        if (destroyed) world.Sight.Remove(b.Key);
        else world.Sight.Restore(sight, b);
    }

    /// <summary>
    /// Keeps a town building in <see cref="Ruins"/> while its ruin state differs from the level data's or the save's (a saved ruin an override
    /// stood up), it was laid out afresh or it, or its furniture's owner, is another than the level data's.
    /// </summary>
    void ListRuin(TownBuilding b, bool destroyed)
    {
        bool listed = destroyed != b.Destroyed || Relaid(b) || destroyed != SavedDestroyed(b) || _swapped.Contains(b.Key)
            || b.Resolved?.Placement.FurnitureOwner is not null;
        bool changed = !listed ? _ruins.Remove(b.Key) : !_ruins.TryGetValue(b.Key, out var old) || old.Destroyed != destroyed
                || !ReferenceEquals(old.Building, b);
        if (listed) _ruins[b.Key] = Listing(b, destroyed);
        if (changed) RuinsRevision++;
    }

    /// <summary>
    /// A building of <see cref="Ruins"/> the level editor laid out afresh or moved: the list has the new one, standing or ruined as before.
    /// </summary>
    internal void RelistRuin(TownBuilding b)
    {
        if (!_ruins.TryGetValue(b.Key, out var listed)) return;

        _ruins[b.Key] = Listing(b, listed.Destroyed);
        RuinsRevision++;
    }

    /// <summary>
    /// A building leaves the ruins list: its rebuild site, or its owner, shows and keeps its state from then on.
    /// </summary>
    void Unlist(string building)
    {
        if (_ruins.Remove(building)) RuinsRevision++;
    }

    /// <summary>
    /// The buildings that are another BUILDING than the level data has there, by key (<see cref="RuinedBuilding.Swapped"/>).
    /// </summary>
    readonly HashSet<string> _swapped = new(StringComparer.Ordinal);

    /// <summary>
    /// A building's entry of <see cref="Ruins"/>.
    /// </summary>
    RuinedBuilding Listing(TownBuilding b, bool destroyed) => new(b, destroyed) { Swapped = _swapped.Contains(b.Key) };

    /// <summary>
    /// A replaced town's buildings go through its new faction's building swaps, once per version (<see cref="TownSwaps.Replaced"/>;
    /// docs/game/factions-squads-towns.md "Town overrides"): those of its own zone when <paramref name="reset"/>, and those of its zones never
    /// loaded so far. The keys of the buildings that changed.
    /// </summary>
    HashSet<string> SwapBuildings(World world, PopulationData data, int site, bool reset)
    {
        var town = data.Sites[site];
        if (data.Swaps is not { } swaps || reset && town.SwapsTaken) return [];

        // A town replaced as it loads finds zones visited already that were asked for with its own: the block round the player is loaded at once,
        // where the original loads one zone after the other (engine choice: they count as loaded after the town's own).
        bool Before(ZoneCoordinate zone) => _sites.Contains(site)
            || world.SystemOf<PopulationSystem>()?.Visits.Before(zone, town.Zone) != false;
        bool Unseen(ZoneCoordinate zone) => !world.SavedZones.Contains(zone) && (!world.VisitedZones.Contains(zone) || !Before(zone));

        bool Fresh(ZoneCoordinate zone) => reset && zone == town.Zone || Unseen(zone);

        town.SwapsTaken |= reset;
        var was = data.StockOf(site);
        var now = swaps.Replaced(town.ForSwaps, was, Fresh, Unseen, b => HumanOwned(data, site, b, world),
            buildings => HomesIn(world, data, site, buildings));
        return TakeStock(world, data, site, was, now, _ => true);
    }

    /// <summary>
    /// A town that changed version and kept its people and its zone (<see cref="PopulationSystem.ApplyTownVersion(World, int, string, bool)"/>):
    /// buildings in zones never loaded so far are swapped (<paramref name="swap"/>: not in a town that is in the world), and non-human buildings,
    /// fixtures and item slots take the new version's owner without resetting locks, interiors or contents. Human-owned buildings are untouched.
    /// </summary>
    internal void TownKept(World world, PopulationData data, int site, bool swap = true)
    {
        bool swapped = swap && SwapBuildings(world, data, site, reset: false).Count > 0;
        bool transferred = TransferTownOwners(world, data, site);
        if (!swapped && !transferred) return;

        OwnersRevision++;
        Bind(world);
        DropDerivedLists();
    }

    /// <summary>
    /// Applies the current town version's building swaps, layouts, resident ruins and non-human ownership to <paramref name="site"/> even across
    /// previously loaded zones (<see cref="PopulationSystem.ApplyTownBuildings"/>), skipping every human-owned building and every building named in
    /// <paramref name="keepBuildings"/> for swaps, layout changes and ruins. Non-human buildings named in <paramref name="keepBuildings"/> keep their
    /// structure and contents while taking the new version's owner.
    /// </summary>
    internal void ApplyKeptBuildings(World world, PopulationData data, int site, IReadOnlySet<string>? keepBuildings = null)
    {
        var town = data.Sites[site];
        var protectedKeys = town.Buildings
            .Where(b => HumanOwned(data, site, b, world) || keepBuildings?.Contains(b.Key) == true)
            .Select(b => b.Key)
            .ToHashSet(StringComparer.Ordinal);

        SwapKeptTownBuildings(world, data, site, town, protectedKeys);
        SyncKeptBuildingMarks(world, data, site, town, keepBuildings);
        ApplyEligibleTownBuildings(world, data, site, town, protectedKeys);

        TransferTownOwners(world, data, site);
        OwnersRevision++;
        Bind(world);
        DropDerivedLists();
    }

    /// <summary>
    /// Clears kept-building marks for every building of <paramref name="town"/> when a full replacement resets the town.
    /// </summary>
    void ClearKeptBuildings(TownSite town)
    {
        if (_keptBuildings.Count == 0) return;

        foreach (var b in town.Buildings)
        {
            if (_keptBuildings.Remove(b.Key)) _clearedKeptBuildings.Add(b.Key);
        }
    }

    /// <summary>
    /// Runs the new version's building swaps for <see cref="ApplyKeptBuildings"/> across all zones while skipping <paramref name="protectedKeys"/>.
    /// </summary>
    void SwapKeptTownBuildings(World world, PopulationData data, int site, TownSite town, HashSet<string> protectedKeys)
    {
        if (data.Swaps is not { } swaps || town.SwapsTaken) return;

        bool Unseen(ZoneCoordinate zone) => !world.SavedZones.Contains(zone) && !world.VisitedZones.Contains(zone);
        town.SwapsTaken = true;
        var was = data.StockOf(site);
        var now = swaps.Replaced(town.ForSwaps, was, _ => true, Unseen, b => protectedKeys.Contains(b.Key),
            buildings => HomesIn(world, data, site, buildings, protectedKeys));
        TakeStock(world, data, site, was, now, key => !protectedKeys.Contains(key));
    }

    /// <summary>
    /// Updates <see cref="_keptBuildings"/> for <paramref name="town"/> so kept non-human buildings survive reload without setting mod-damage flags
    /// or locking out buildings omitted on a later update.
    /// </summary>
    void SyncKeptBuildingMarks(World world, PopulationData data, int site, TownSite town, IReadOnlySet<string>? keepBuildings)
    {
        foreach (var b in town.Buildings)
        {
            bool keep = keepBuildings?.Contains(b.Key) == true && !HumanOwned(data, site, b, world);
            if (keep)
            {
                _keptBuildings.Add(b.Key);
                _clearedKeptBuildings.Remove(b.Key);
                ListRuin(b, IsDestroyed(b));
            }
            else if (_keptBuildings.Remove(b.Key))
            {
                _clearedKeptBuildings.Add(b.Key);
            }
        }
    }

    /// <summary>
    /// Relays layouts, updates ruins and rebuilds registered fixtures for eligible non-protected buildings of <paramref name="town"/>.
    /// </summary>
    void ApplyEligibleTownBuildings(World world, PopulationData data, int site, TownSite town, HashSet<string> protectedKeys)
    {
        var eligible = town.Buildings
            .Where(b => !protectedKeys.Contains(b.Key) && !_conditions.SetByMod(b.Key))
            .Select(b => b.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (eligible.Count == 0) return;

        var before = new Dictionary<string, (bool Destroyed, string Interior, string Exterior)>(eligible.Count, StringComparer.Ordinal);
        foreach (var b in town.Buildings)
        {
            if (!eligible.Contains(b.Key)) continue;

            _residentStamps.Remove(b.Key);
            before[b.Key] = (IsDestroyed(b), b.LayoutName(exterior: false), b.LayoutName(exterior: true));
        }

        RelayTown(world, data, site, eligible, protectedKeys);
        var homes = HomesIn(world, data, site, town.Buildings, protectedKeys);
        int townFaction = data.FactionOfSite(site);
        bool registered = _sites.Contains(site);
        foreach (var b in town.Buildings.ToList())
        {
            if (!eligible.Contains(b.Key)) continue;

            bool home = homes.TryGetValue(b.Key, out var template);
            bool ruined = home && ResidentRuins.Ruins(data.Db, template!, b);
            bool targetDestroyed = home ? ruined : b.LevelDestroyed;
            SetRuin(world, data, site, b, targetDestroyed);
            if (targetDestroyed) continue;

            var prev = before[b.Key];
            var current = town.Buildings.FirstOrDefault(x => x.Key == b.Key) ?? b;
            bool relaid = current.LayoutName(exterior: false) != prev.Interior || current.LayoutName(exterior: true) != prev.Exterior;
            if (!prev.Destroyed && !relaid && !home) continue;

            MarkRebuilt(current.Key);
            if (!registered) continue;

            if (prev.Destroyed)
            {
                Unregister(world, current.Key);
                RegisterBuilding(world, data, site, current, townFaction);
                world.ItemSlots.PlaceBuilding(world, data, site, current);
            }
            else Rebuild(world, data, site, current, townFaction);
        }
    }

    /// <summary>
    /// The buildings of a loaded save's replaced towns, and of those that were replaced (<see cref="TownSwaps.Loaded"/>), before their layouts and
    /// ruins. A building the save has another one's state for starts as the level has it.
    /// </summary>
    internal void SwapsFromSave(World world, PopulationData data, SaveGame save, IReadOnlyDictionary<string, Data.Fcs.FcsRecord> towns)
    {
        if (data.Swaps is not { } swaps) return;

        foreach (var site in data.Sites)
        {
            if (site.InstanceId.Length == 0 || site.UnknownReplacement is not null || !towns.TryGetValue(site.InstanceId, out var state)) continue;

            var unswapped = UnswappedIn(save, state);
            if (site.Replacement is null && unswapped != UnswappedZones.None) continue;

            site.SwapsTaken = true;
            var was = data.StockOf(site.Index);
            var now = swaps.Loaded(site.ForSwaps, was, save.Zones, unswapped, b => HumanOwned(data, site.Index, b, world),
                buildings => HomesIn(world, data, site.Index, buildings));
            var outdated = now.Standing.Where(b => TownSwaps.Outdated(b, save.Zones)).Select(b => b.Key).ToHashSet(StringComparer.Ordinal);
            var changed = TakeStock(world, data, site.Index, was, now, outdated.Contains);
            changed.IntersectWith(outdated);
            ResetState(data, site.Index, changed);
        }
    }

    /// <summary>
    /// The town state's key (bool, Meitou's own) that says the zone files name the buildings of the version in place (<see cref="UnswappedIn"/>).
    /// </summary>
    internal const string SwapsKey = "meitou building swaps";

    /// <summary>
    /// The zones of the town of <paramref name="state"/> whose files in <paramref name="save"/> may still name its first faction's buildings.
    /// </summary>
    internal static UnswappedZones UnswappedIn(SaveGame save, Data.Fcs.FcsRecord state)
    {
        if (state.Bools.GetValueOrDefault(SwapsKey)) return UnswappedZones.None;

        return save.Camera.Record.Strings.ContainsKey(SaveLoader.SeedKey) ? UnswappedZones.All : UnswappedZones.Own;
    }

    /// <summary>
    /// Add furnished municipal buildings through the same overlay that registers town swaps and publishes them to clients and navigation.
    /// </summary>
    internal void ExtendTown(World world, PopulationData data, int site, List<TownBuilding> buildings, Predicate<TownBuilding> retire)
    {
        var was = data.StockOf(site);
        var now = was with { Standing = [.. was.Standing.Where(b => !retire(b)), .. buildings] };
        TakeStock(world, data, site, was, now, static _ => false);
        if (IsRegistered(site)) Bind(world);
    }

    /// <summary>
    /// Town <paramref name="site"/>'s buildings after a swap: the changed ones listed for the host (<see cref="Ruins"/>) and, in a registered town,
    /// registered anew; <paramref name="drop"/> says whether a saved state goes with the old building. Their keys.
    /// </summary>
    HashSet<string> TakeStock(World world, PopulationData data, int site, TownStock was, TownStock now, Predicate<string> drop)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (ReferenceEquals(was, now)) return changed;

        // A town registered in part begins again with its new list.
        if (_partialSites.Remove(site, out int registered))
            foreach (var b in was.Standing.Take(registered)) RemoveBuilding(world, b.Key);

        data.SwapBuildings(site, now);
        var old = was.Standing.ToDictionary(b => b.Key, StringComparer.Ordinal);
        var made = new List<(TownBuilding? Old, TownBuilding Now)>();
        foreach (var b in now.Standing)
        {
            old.Remove(b.Key, out var before);
            if (!ReferenceEquals(before, b)) made.Add((before, b));
        }

        changed.UnionWith(old.Keys);
        changed.UnionWith(made.Select(m => m.Now.Key));
        if (Saved is { } saved && changed.Any(key => drop(key) && saved.ContainsKey(key)))
            Saved = saved.Where(s => !changed.Contains(s.Key) || !drop(s.Key)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);

        foreach (var gone in old.Values) TakeAway(world, data, site, gone);
        foreach (var (before, b) in made) PutUp(world, data, site, before, b);

        // What the old building held is no state of the new one's objects, its machines' neither.
        foreach (var (before, b) in made)
            if (before is not null && drop(b.Key)) MarkRebuilt(b.Key);

        RuinsRevision++;
        return changed;
    }

    /// <summary>
    /// A building its town's new faction does not have made: listed as gone, unless the level data has none there either.
    /// </summary>
    void TakeAway(World world, PopulationData data, int site, TownBuilding b)
    {
        ClearOld(world, site, b);
        _swapped.Remove(b.Key);
        if (data.Sites[site].BootedAt(b.Key) is null) _ruins.Remove(b.Key);
        else _ruins[b.Key] = new RuinedBuilding(b, false) { Gone = true };
    }

    /// <summary>
    /// Building <paramref name="b"/> in the place of <paramref name="old"/> (null: none stood there): listed while it is not the level data's.
    /// </summary>
    void PutUp(World world, PopulationData data, int site, TownBuilding? old, TownBuilding b)
    {
        if (old is not null) ClearOld(world, site, old);
        if (data.Sites[site].BootedAt(b.Key)?.BuildingId == b.BuildingId) _swapped.Remove(b.Key);
        else _swapped.Add(b.Key);

        _ruins.Remove(b.Key);
        ListRuin(b, SavedDestroyed(b));
        if (!_sites.Contains(site)) return;

        RegisterWithSight(world, data, site, b, data.FactionOfSite(site));
        world.ItemSlots.PlaceBuilding(world, data, site, b);
    }

    /// <summary>
    /// What a registered town kept of a building that is swapped goes, the items in its slots too.
    /// </summary>
    void ClearOld(World world, int site, TownBuilding b)
    {
        _residentStamps.Remove(b.Key);
        _conditions.Forget(b.Key);
        if (!_sites.Contains(site)) return;

        RemoveBuilding(world, b.Key);
        world.ItemSlots.EmptyBuilding(world, b);
    }

    /// <summary>
    /// The keys of a town's buildings that are the player's (<see cref="IsPlayers"/>): its residents are never housed in them
    /// (docs/game/factions-squads-towns.md "Town residents"). In a player town a code mod lets guests into (<see cref="GuestResidents"/>) every
    /// building is the player's through the town's faction, so only those the player was given count (<see cref="Granted"/>).
    /// </summary>
    public HashSet<string> PlayerOwnedIn(PopulationData data, int site, int player)
    {
        bool guests = GuestsAt(data, site, player);
        bool Players(TownBuilding b) => guests ? Granted(data, site, b, player) : IsPlayers(data, site, b, player);

        return [.. data.Sites[site].Buildings.Where(Players).Select(b => b.Key)];
    }

    /// <summary>
    /// Collects all human-owned buildings in one pass. Guest towns need the grant rule for each faction admitted there.
    /// </summary>
    internal HashSet<string> HumanHomes(World world, PopulationData data, int site)
    {
        var guests = data.Guests.ExcludedAt(site) is null ? null : data.PlayerFactionsOf(world);
        var owned = new HashSet<string>();

        foreach (var building in data.Sites[site].Buildings)
        {
            bool taken = guests is null
                ? HumanOwned(data, site, building, world)
                : PlayerOwns(data, site, building, guests);

            if (taken) owned.Add(building.Key);
        }

        return owned;
    }

    /// <summary>
    /// Whether building <paramref name="b"/> of town <paramref name="site"/> is in <see cref="PlayerOwnedIn(PopulationData, int, int)"/> of any of
    /// <paramref name="players"/>: the same test for one building, for a caller that needs the answer for a few.
    /// </summary>
    public bool PlayerOwns(PopulationData data, int site, TownBuilding b, int[] players)
    {
        foreach (int player in players)
        {
            if (GuestsAt(data, site, player) ? Granted(data, site, b, player) : IsPlayers(data, site, b, player)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the player's ownership keeps a resident of another faction out of building <paramref name="key"/> of town <paramref name="site"/>
    /// (-1: none), for the AI's homes and the town's artifacts as for its housing (<see cref="PlayerOwnedIn"/>): in a player town a code mod lets
    /// guests into, only a building the player was given (<see cref="Granted"/>); elsewhere one the player owns (<see cref="OwnsBuilding"/>).
    /// </summary>
    public bool KeepsResidentsOut(PopulationData data, int site, string key, int player)
    {
        if (site < 0 || site >= data.Sites.Count || !GuestsAt(data, site, player)) return OwnsBuilding(key, player);

        return data.Sites[site].Buildings.FirstOrDefault(b => b.Key == key) is { } building
            ? Granted(data, site, building, player)
            : OwnsBuilding(key, player);
    }

    /// <summary>
    /// <see cref="KeepsResidentsOut"/> for any faction a human plays: but in a town a code mod lets guests into, one look at the building's owner,
    /// whatever the number of factions.
    /// </summary>
    internal bool HumansKeepResidentsOut(World world, PopulationData data, int site, string key)
    {
        if (data.Guests.ExcludedAt(site) is null) return OwnedByHuman(world, key);

        foreach (var played in world.Players.Factions)
            if (KeepsResidentsOut(data, site, key, played.Index)) return true;

        return false;
    }

    /// <summary>
    /// Whether <paramref name="site"/> is a player town a code mod lets guests into (<see cref="GuestResidents"/>).
    /// </summary>
    static bool GuestsAt(PopulationData data, int site, int player) =>
        data.Guests.ExcludedAt(site) is not null && data.ResidentAdmit(site, player) is not null;

    /// <summary>
    /// Whether the player was given a town building: bought or taken over, else (its town not registered) saved as theirs, and in a town theirs by a
    /// code mod's claim not only with the town.
    /// </summary>
    bool Granted(PopulationData data, int site, TownBuilding b, int player) =>
        _properties.TryGetValue(b.Key, out var p) ? p.Taken
        : !_sites.Contains(site) && SavedHousingOwner(data, b) == player
            && (data.Sites[site].Claim?.Faction is null || _given.Contains(b.Key) || SavedTakenOver(b.Key));

    /// <summary>
    /// Housing reads the saved faction even when it matches the level owner, which <see cref="SavedOwner"/> filters out.
    /// </summary>
    int? SavedHousingOwner(PopulationData data, TownBuilding b) =>
        Saved?.GetValueOrDefault(b.Key)?.Strings.GetValueOrDefault(OwnerKey) is { Length: > 0 } id ? data.FactionIndex(id) : null;

    /// <summary>
    /// Whether a town building is the player's: bought or owned, else (its town not registered) saved as theirs.
    /// </summary>
    bool IsPlayers(PopulationData data, int site, TownBuilding b, int player) =>
        _properties.TryGetValue(b.Key, out var p) ? p.Purchased || p.Owner == player
        : _sites.Contains(site) ? FixtureOwnedBy(b.Key, player)
        : SavedHousingOwner(data, b) == player;

    /// <summary>
    /// The same ownership test for all human factions together, looking up each owner once in the roster; before a game starts, for the game data's
    /// <see cref="PopulationData.PlayerFaction"/>.
    /// </summary>
    bool HumanOwned(PopulationData data, int site, TownBuilding b, World world)
    {
        if (!world.Player.Exists) return IsPlayers(data, site, b, data.PlayerFaction);
        if (_properties.TryGetValue(b.Key, out var p)) return p.Purchased || world.Players.Of(p.Owner) is not null;
        if (_sites.Contains(site)) return OwnedByHuman(world, b.Key);

        return SavedHousingOwner(data, b) is { } owner && world.Players.Of(owner) is not null;
    }
}
