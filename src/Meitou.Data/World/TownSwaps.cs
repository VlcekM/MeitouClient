using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;

namespace Meitou.Data.World;

/// <summary>
/// A placed town's buildings as a swap leaves them: those that stand, in the level files' order, and by key those its faction does not have made
/// (each as it was last, or as the level files have it).
/// </summary>
public sealed record TownStock(IReadOnlyList<TownBuilding> Standing, IReadOnlyDictionary<string, TownBuilding> Gone);

/// <summary>
/// The town a swap is for: its placement's instance id, position and zone, the TOWN in its place now, whose faction's swaps count and whose
/// radius says which buildings are the town's, and the faction of its own TOWN, whose swaps the boot applied.
/// </summary>
public readonly record struct SwappedTown(string InstanceId, Vector3 Position, ZoneCoordinate Zone, TownData Town, string? FirstFaction);

/// <summary>
/// The templates a town's residents are housed by in <paramref name="buildings"/>, by building key (<see cref="ResidentRuins"/>).
/// </summary>
public delegate IReadOnlyDictionary<string, SquadTemplate> HousedTemplates(IReadOnlyList<TownBuilding> buildings);

/// <summary>
/// In which zones of a replaced town a save's files may still name the first faction's buildings (<see cref="TownSwaps.Loaded"/>).
/// </summary>
public enum UnswappedZones
{
    /// <summary>
    /// None: the save says its files name the replacement's.
    /// </summary>
    None,
    /// <summary>
    /// The town's own: the original's save, whose next load of that zone swaps them.
    /// </summary>
    Own,
    /// <summary>
    /// All of the town's: an older Meitou save, which kept the first faction's buildings whenever a zone was loaded.
    /// </summary>
    All,
}

/// <summary>
/// The building swaps of a replaced town (docs/game/factions-squads-towns.md "Town overrides"): the original makes the town's own zone afresh, and
/// its building factory asks the town's new faction for each building (<c>FUN_14057cc70</c>), as <see cref="BuildingSwapPass"/> asks the first one
/// for the whole world. Nothing here changes the level data or a town: each answer is a new <see cref="TownStock"/>, so the running world, a loaded
/// save and the navmesh prepared for one get the same buildings.
/// </summary>
public sealed class TownSwaps(GameDatabase db, WorldLevelData levels, BuildingLayouts? layouts, Func<double, double, float> terrainHeight)
{
    /// <summary>
    /// The factions' swaps.
    /// </summary>
    readonly BuildingSwaps _swaps = BuildingSwaps.From(db);
    /// <summary>
    /// Guards the builder and the boot's skipped buildings: a save's navmesh is prepared beside the running world.
    /// </summary>
    readonly Lock _gate = new();
    /// <summary>
    /// The builder and the skipped buildings by town, with the <see cref="WorldLevelData.EditRevision"/> they were made at; null before the first
    /// swap.
    /// </summary>
    BuilderCache? _made;

    /// <summary>
    /// See <see cref="_made"/>.
    /// </summary>
    sealed record BuilderCache(int Revision, TownBuildingBuilder Builder, Dictionary<string, Dictionary<string, TownBuilding>> Skipped);

    /// <summary>
    /// Ground beneath a town extension, from the same terrain source as the level buildings.
    /// </summary>
    public float GroundAt(float x, float z) => terrainHeight(x, z);

    /// <summary>
    /// Resolve a new placement with the town's layout and fixture readers. Do not assign it to a different town.
    /// </summary>
    public TownBuilding? Addition(string town, BuildingPlacement placement) => Addition(town, placement, 0);

    /// <summary>
    /// Include the town's new reach when resolving street fixtures outside its original boundary.
    /// </summary>
    public TownBuilding? Addition(string town, BuildingPlacement placement, float radius)
    {
        lock (_gate)
        {
            var made = Made().Builder.Build(placement, town, radius);
            return made?.Town == town ? made.Value.Building : null;
        }
    }

    /// <summary>
    /// Makes ready what the first swap needs, for a worker of the boot: made by that swap, it would hold up its tick.
    /// </summary>
    public void Warm()
    {
        if (!_swaps.Any) return;

        lock (_gate) Made();
    }

    /// <summary>
    /// The stock of a town whose buildings are <paramref name="booted"/>, as the boot laid them out: the ones its first faction does not have made
    /// (<see cref="WorldLevelData.SwappedFrom"/>) are gone.
    /// </summary>
    public TownStock Booted(string town, IReadOnlyList<TownBuilding> booted)
    {
        if (!_swaps.Any) return new(booted, NoBuildings);

        lock (_gate) return new(booted, Made().Skipped.GetValueOrDefault(town) ?? NoBuildings);
    }

    /// <summary>
    /// The stock of <paramref name="town"/> after a replacement in play: its new faction's swaps applied to each building of a zone
    /// <paramref name="fresh"/> says is made afresh. One made before is swapped from what it is now, as the original keeps the saved target; one of
    /// a zone <paramref name="unseen"/> says was never loaded, or one not made so far, from what the level files place. <paramref name="kept"/>
    /// leaves a building out (a human faction's). When the town's own zone is made afresh, its residents are too: the buildings are furnished for
    /// the faction that has them then, <paramref name="homes"/> saying whom each home houses. <paramref name="was"/> itself when nothing changes.
    /// </summary>
    public TownStock Replaced(SwappedTown town, TownStock was, Predicate<ZoneCoordinate> fresh, Predicate<ZoneCoordinate> unseen,
        Predicate<TownBuilding> kept, HousedTemplates homes)
    {
        var now = Choose(town, was, kept, (b, target) =>
        {
            if (!fresh(b.Zone)) return target;

            return Swapped(town, b.Key, target.Length == 0 || unseen(b.Zone) ? LevelTarget(b) : target);
        });

        return Furnish(town, was, now, kept, housed: fresh(town.Zone), homes);
    }

    /// <summary>
    /// The stock of <paramref name="town"/> in a loaded save (<paramref name="was"/>: <see cref="Booted"/>). A zone without a file in
    /// <paramref name="zones"/> was never loaded: its buildings are swapped from what the level files place. In a zone with one the file's targets
    /// count, but in the zones <paramref name="unswapped"/> says a building still as the first faction has it (any pick of its set) is swapped now,
    /// unless the new faction's own swaps can answer with it. A target the data lacks (a removed mod's) says nothing, so that building is swapped
    /// from the level files' too. A building <paramref name="kept"/> names (a human faction's) is the one its file names and is not swapped; an
    /// imported game's file has those buildings alone. The furniture is <paramref name="homes"/>' as in <see cref="Replaced"/>.
    /// </summary>
    public TownStock Loaded(SwappedTown town, TownStock was, IReadOnlyDictionary<ZoneCoordinate, SaveZone> zones,
        UnswappedZones unswapped, Predicate<TownBuilding> kept, HousedTemplates homes)
    {
        var files = new Dictionary<ZoneCoordinate, (IReadOnlyDictionary<string, string> Targets, bool Fresh)>();
        var now = Choose(town, was, _ => false, (b, booted) =>
        {
            if (!files.TryGetValue(b.Zone, out var file)) files[b.Zone] = file = FileOf(zones.GetValueOrDefault(b.Zone));

            string? saved = file.Targets.GetValueOrDefault(b.InstanceId);
            bool lost = saved is { Length: > 0 } && db.Find(saved) is null;
            if (lost) saved = null;

            if (kept(b)) return saved ?? booted;
            if (file.Fresh || lost) return Swapped(town, b.Key, LevelTarget(b));

            bool open = unswapped == UnswappedZones.All || unswapped == UnswappedZones.Own && b.Zone == town.Zone;
            if (!open && (saved is not null || b.Zone != town.Zone)) return saved ?? booted;

            // Also one of the own zone its file does not name: a piece inside a building, which a save adds to no file (SaveZoneBuilder.Complete).
            string from = saved is { Length: > 0 } ? saved : booted.Length > 0 ? booted : LevelTarget(b);
            bool first = from == booted || saved is not { Length: > 0 } || _swaps.CanAnswer(town.FirstFaction ?? "", LevelTarget(b), from);
            return !first || _swaps.CanAnswer(town.Town.Faction ?? "", from) ? from : Swapped(town, b.Key, from);
        });

        return Furnish(town, was, now, kept, housed: true, homes);
    }

    /// <summary>
    /// Whether the save of <paramref name="zones"/> has a state for <paramref name="b"/>'s place that belongs to another BUILDING than it is.
    /// </summary>
    public static bool Outdated(TownBuilding b, IReadOnlyDictionary<ZoneCoordinate, SaveZone> zones) =>
        zones.GetValueOrDefault(b.Zone)?.BuildingList?.Instances.Find(i => i.Id == b.InstanceId) is { } entry && entry.Target != b.BuildingId;

    /// <summary>
    /// Whether the swaps decide what stands in the place of <paramref name="b"/>: not for the player's by the level files, one placed at run time,
    /// and one outside the town's radius, whose swaps were never the town's (<see cref="BuildingSwapPass"/>).
    /// </summary>
    public static bool Decides(SwappedTown town, TownBuilding b) =>
        b.RuntimeKey is null && b.OwnerFactionId != FactionData.PlayerId && Holds(town, b.Position);

    /// <summary>
    /// This for the next world, whose buildings are laid out with <paramref name="next"/>.
    /// </summary>
    public TownSwaps WithLayouts(BuildingLayouts? next) => new(db, levels, next, terrainHeight);

    /// <summary>
    /// The building targets of a saved zone file by instance id, and whether the game makes the zone afresh all the same: one the save has no file
    /// of, or an imported game's, whose file has the human factions' buildings alone (docs/formats/save.md "Zone files").
    /// </summary>
    static (IReadOnlyDictionary<string, string> Targets, bool Fresh) FileOf(SaveZone? zone)
    {
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var i in zone?.BuildingList?.Instances ?? []) targets[i.Id] = i.Target;

        return (targets, zone is null || zone.BuildingList?.Bools.ContainsKey("imported") == true);
    }

    /// <summary>
    /// The answer of the town's faction for building <paramref name="from"/> at <paramref name="key"/>, the draw of a weighted pick fixed by the
    /// placement as at boot; <paramref name="from"/> when no set of it holds the building, "" when it is not made.
    /// </summary>
    string Swapped(SwappedTown town, string key, string from) =>
        _swaps.Replacement(town.Town.Faction ?? "", from, BuildingSwapPass.Roll(key)) ?? from;

    /// <summary>
    /// The BUILDING the level files place there, before any swap; "" for a building that is no level placement.
    /// </summary>
    string LevelTarget(TownBuilding b) => levels.SwappedFrom.GetValueOrDefault(b.Key) ?? levels.TargetOf(b.Zone, b.InstanceId);

    /// <summary>
    /// The stock with every building of the town <paramref name="target"/> gives another BUILDING than it has now ("" for one not made) made as
    /// that one. Those <paramref name="kept"/> names stay as they are, as do those the swaps do not decide (<see cref="Decides"/>).
    /// </summary>
    TownStock Choose(SwappedTown town, TownStock was, Predicate<TownBuilding> kept, Func<TownBuilding, string, string> target)
    {
        if (!_swaps.Any) return was;

        bool Leave(TownBuilding b) => !Decides(town, b) || kept(b);

        var changes = new Dictionary<string, TownBuilding?>(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var b in was.Standing)
            {
                if (Leave(b)) continue;

                string id = target(b, b.BuildingId);
                if (id != b.BuildingId) changes[b.Key] = Make(b, id, town.Town.Faction);
            }

            foreach (var b in was.Gone.Values)
                if (!Leave(b) && target(b, "") is { Length: > 0 } id && Make(b, id, town.Town.Faction) is { } made) changes[b.Key] = made;
        }

        return changes.Count == 0 ? was : With(was, changes);
    }

    /// <summary>
    /// <paramref name="now"/> with the furniture of its owners (docs/game/factions-squads-towns.md "Building swaps"): a home's is swapped by its
    /// residents' faction, as housing hands it over before its interior is made, any other building's by the town's. That is every building made
    /// since <paramref name="was"/> and, when the residents are <paramref name="housed"/> afresh, those of the town's own zone and its homes
    /// everywhere. A building <paramref name="kept"/> names stays as it is.
    /// </summary>
    TownStock Furnish(SwappedTown town, TownStock was, TownStock now, Predicate<TownBuilding> kept, bool housed, HousedTemplates homes)
    {
        if (!_swaps.Any || layouts is null || !housed && ReferenceEquals(was, now)) return now;

        var before = new HashSet<TownBuilding>(was.Standing, ReferenceEqualityComparer.Instance);
        var templates = homes(now.Standing);
        var furnished = new Dictionary<string, TownBuilding?>(StringComparer.Ordinal);
        foreach (var b in now.Standing)
        {
            var template = templates.GetValueOrDefault(b.Key);
            bool afresh = !before.Contains(b) || housed && (template is not null || b.Zone == town.Zone);
            if (!afresh || !Decides(town, b) || kept(b)) continue;

            string? owner = template is null ? null : ResidentRuins.FurnitureOwner(db, template);
            if (Refurnished(b, owner ?? town.Town.Faction) is { } changed) furnished[b.Key] = changed;
        }

        return furnished.Count == 0 ? now : With(now, furnished);
    }

    /// <summary>
    /// Whether <paramref name="at"/> is within the town's radius on the ground plane.
    /// </summary>
    static bool Holds(SwappedTown town, Vector3 at) =>
        Vector2.DistanceSquared(new(at.X, at.Z), new(town.Position.X, town.Position.Z)) <= town.Town.Radius * town.Town.Radius;

    /// <summary>
    /// <paramref name="was"/> with <paramref name="changes"/> (null: gone now). A building that comes takes its place in the level files' order, so
    /// the town's residents are housed alike in play and after a load.
    /// </summary>
    TownStock With(TownStock was, Dictionary<string, TownBuilding?> changes)
    {
        var gone = new Dictionary<string, TownBuilding>(was.Gone, StringComparer.Ordinal);
        var standing = new List<TownBuilding>();
        foreach (var b in was.Standing)
        {
            if (!changes.TryGetValue(b.Key, out var now)) standing.Add(b);
            else if (now is not null) standing.Add(now);
            else gone[b.Key] = b;
        }

        var come = was.Gone.Keys.Where(changes.ContainsKey).ToList();
        if (come.Count == 0) return new(standing, gone);

        foreach (string key in come)
        {
            standing.Add(changes[key]!);
            gone.Remove(key);
        }

        var order = OrderOf(standing.Select(b => b.Zone).ToHashSet());
        return new([.. standing.OrderBy(b => order.GetValueOrDefault(b.Key, int.MaxValue))], gone);
    }

    /// <summary>
    /// The places of the buildings of <paramref name="zones"/> in the level files' order (<see cref="WorldLevelData.Buildings"/>), by key.
    /// </summary>
    Dictionary<string, int> OrderOf(HashSet<ZoneCoordinate> zones)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (zone, data) in levels.Zones)
        {
            if (!zones.Contains(zone) || data.Find(WorldLevelData.BuildingListId) is not { } list) continue;

            foreach (string id in list.Instances.Keys) order.TryAdd(BuildingKey.Of(zone, id), order.Count);
        }

        return order;
    }

    /// <summary>
    /// Building <paramref name="b"/>'s placement as BUILDING <paramref name="id"/>, laid out as the boot lays one out; null when nothing is made
    /// ("", a record the data lacks). Its furniture takes the swaps of <paramref name="owner"/>. Under <see cref="_gate"/>.
    /// </summary>
    TownBuilding? Make(TownBuilding b, string id, string? owner)
    {
        if (id.Length == 0 || b.Resolved is not { } resolved) return null;

        var placement = resolved.Placement with
        {
            BuildingId = id,
            InteriorLayout = null,
            ExteriorLayout = null,
            FurnitureOwner = owner,
        };

        if (Made().Builder.Build(placement)?.Building is not { } made) return null;

        // Named by its record, as housing names a building that is not the player's (ResidentRuins.ReadAsNotThePlayers).
        return made.LevelNaming.Name.Length == 0 ? made : made with { LevelNaming = made.LevelNaming with { Name = made.Name } };
    }

    /// <summary>
    /// Building <paramref name="b"/> with the furniture <paramref name="owner"/>'s swaps give it; null when no layout it can have differs from the
    /// ones its owner so far has.
    /// </summary>
    TownBuilding? Refurnished(TownBuilding b, string? owner)
    {
        if (layouts is null || owner is null || b.Resolved is not { } resolved) return null;

        string? was = resolved.Placement.FurnitureOwner ?? levels.FurnitureOwners?.GetValueOrDefault(b.Key);
        if (was == owner || !FurnishDiffers(resolved.Record, b.Key, was ?? "", owner)) return null;

        return TownBuildings.LayAgain(db, layouts, b with
        {
            Resolved = resolved with { Placement = resolved.Placement with { FurnitureOwner = owner } },
        });
    }

    /// <summary>
    /// Whether two factions' swaps answer otherwise for a piece of any layout BUILDING <paramref name="record"/> can have (its residents choose it).
    /// </summary>
    bool FurnishDiffers(GameRecord record, string key, string one, string other)
    {
        foreach (bool exterior in (ReadOnlySpan<bool>)[false, true])
        {
            foreach (string name in layouts!.Names(record, exterior))
            {
                if (layouts.Find(record, name, exterior) is not { } layout) continue;

                foreach (var item in layouts.Items(layout))
                {
                    float roll = BuildingSwapPass.Roll($"{key}/{item.InstanceId}");
                    string piece = item.Building.StringId;
                    if (_swaps.Replacement(one, piece, roll) != _swaps.Replacement(other, piece, roll)) return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="_made"/>, made again when the level editor changed the levels. Under <see cref="_gate"/>.
    /// </summary>
    BuilderCache Made()
    {
        if (_made is { } made && made.Revision == levels.EditRevision) return made;

        var builder = new TownBuildingBuilder(db, levels, layouts, terrainHeight);
        var skipped = new Dictionary<string, Dictionary<string, TownBuilding>>(StringComparer.Ordinal);
        foreach (var placement in levels.SkippedBuildings())
        {
            // Not the player's, so it stands whatever its level file says (ResidentRuins.Apply, which never met it).
            if (builder.Build(placement with { DestroyedOverride = false }) is not var (town, building)) continue;

            if (!skipped.TryGetValue(town, out var list)) skipped[town] = list = new(StringComparer.Ordinal);
            list[building.Key] = building;
        }

        return _made = new(levels.EditRevision, builder, skipped);
    }

    /// <summary>
    /// No building.
    /// </summary>
    static readonly IReadOnlyDictionary<string, TownBuilding> NoBuildings = new Dictionary<string, TownBuilding>();
}
