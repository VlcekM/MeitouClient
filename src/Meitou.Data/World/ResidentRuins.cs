using Meitou.Data.Gameplay;

namespace Meitou.Data.World;

/// <summary>
/// What housing the residents does to the town buildings, laid out once in the level data before anything reads it, from the same seed-free
/// assignment the population houses its towns with (<see cref="ResidentHomes.Assign"/>):
/// <list type="bullet">
/// <item>the ruins (docs/game/buildings-production.md "Ruined by residents"): the original's squad setup <c>FUN_14057f1f0</c> destroys a home whose
/// template has <c>building ruined</c> when the building can be (<c>FUN_14055b520</c>), and stands any other home up, a ruin of the level file
/// too;</item>
/// <item>the layouts (docs/game/factions-squads-towns.md "Town residents"): the original gives a home its template's <c>layout interior</c> and
/// <c>layout exterior</c> (<c>FUN_140552140</c>), replacing or clearing what the level state names;</item>
/// <item>the templates: a home carries its residents' template, any other building of a town none: the original's state reader drops the level
/// state's <c>residents template</c> (<c>FUN_140552b70</c>), so only housing gives a building one.</item>
/// <item>the names: the same reader takes a level state's <c>name</c> only for a building of the player's faction, so any other level building,
/// in a town or not, keeps its record's name (in the player's language) until housing names it;</item>
/// <item>the level files' own ruins: the same reader takes a level state's <c>destroyed</c> only for a building of the player's faction, so any
/// other stands until housing ruins it (<see cref="ReadAsNotThePlayers"/>).</item>
/// </list>
/// </summary>
public static class ResidentRuins
{
    /// <summary>
    /// The level state's keys of the interior and exterior layout names.
    /// </summary>
    public const string InteriorKey = "interior layout name", ExteriorKey = "exterior layout name";
    /// <summary>
    /// The level state's keys of the building's name and its squad template.
    /// </summary>
    public const string NameKey = "name", SquadTemplateKey = "squad template";
    /// <summary>
    /// The level state's key of the template of the building's residents (the original saves it twice, also as <see cref="SquadTemplateKey"/>).
    /// </summary>
    public const string ResidentsTemplateKey = "residents template";

    /// <summary>
    /// Sets the level-data state's <c>destroyed</c> of each home as its residents leave it (ruined, or stood up) and names each home's layouts as
    /// its residents' template does; returns how many it ruined. A second call on the same levels does nothing.
    /// </summary>
    public static int Apply(GameDatabase db, WorldLevelData levels, BuildingLayouts layouts)
    {
        lock (levels)
        {
            if (levels.ResidentRuinsApplied) return 0;
            levels.ResidentRuinsApplied = true;
            string? player = db.Find(FactionData.PlayerId) is not null ? FactionData.PlayerId : null;
            ReadAsNotThePlayers(db, levels, player);
            var buildings = TownBuildings.Build(db, levels, layouts, (_, _) => 0f, contents: false);
            int ruined = 0;
            foreach (var placement in levels.Towns())
            {
                if (!buildings.TryGetValue(placement.InstanceId, out var list)
                    || db.Find(placement.TownId) is not { Type: Fcs.FcsRecordType.Town } record)
                    continue;
                var town = TownData.From(record);
                var faction = town.Faction is { } id && db.Find(id) is { Type: Fcs.FcsRecordType.Faction } f ? FactionData.From(f) : null;
                var homes = new HashSet<TownBuilding>(ReferenceEqualityComparer.Instance);
                foreach (var (b, t) in ResidentHomes.Assign(db, town, faction, list, player))
                {
                    if (Ruins(db, t, b))
                    {
                        if (Ruin(levels, b)) ruined++;
                    }

                    LayOut(levels, b, t);
                    OwnFurniture(db, levels, b, t);
                    homes.Add(b);
                }

                foreach (var b in list)
                {
                    if (!homes.Contains(b)) Vacate(db, b, player);
                }
            }
            return ruined;
        }
    }

    /// <summary>
    /// Names each level building the player's faction does not own by its record (in the player's language) and stands it up, whatever its level
    /// state's <c>name</c> and <c>destroyed</c> say: the original's state reader <c>FUN_140552b70</c> takes a level state's <c>name</c> and
    /// <c>destroyed</c> only for a building of the player's faction (docs/game/ui-screens.md, name bar; docs/game/buildings-production.md "Ruined by
    /// residents"). A state without a name is left without one.
    /// </summary>
    static void ReadAsNotThePlayers(GameDatabase db, WorldLevelData levels, string? player)
    {
        foreach (var b in levels.Buildings())
        {
            if (b.StateId is not { } id || !levels.Zones.TryGetValue(b.StateZone ?? b.Zone, out var zone)) continue;
            if (zone.Find(id) is not { } state || player is not null && state.GetString("owner faction ID") == player) continue;

            if (state.GetString(NameKey).Length > 0 && db.Find(b.BuildingId) is { } record) state.StringTable[NameKey] = record.Name;
            if (!state.GetBool("destroyed")) continue;

            state.BoolTable["destroyed"] = false;
            levels.ResidentRestored.Add(b.Key);
        }
    }

    /// <summary>
    /// Whether housing <paramref name="t"/> in <paramref name="b"/> leaves it a ruin (<c>FUN_14057f1f0</c>, Verified): the template has
    /// <c>building ruined</c> and the building can be destroyed. Any other home is set standing.
    /// </summary>
    public static bool Ruins(GameDatabase db, SquadTemplate t, TownBuilding b) =>
        t.BuildingRuined && db.Find(b.BuildingId) is { } record && CanBeDestroyed(db, record);

    /// <summary>
    /// Destroys <paramref name="b"/>'s level state when it is standing; whether it did.
    /// </summary>
    static bool Ruin(WorldLevelData levels, TownBuilding b)
    {
        if (b.Destroyed || b.LevelState is not { } state) return false;

        state.BoolTable["destroyed"] = true;
        levels.ResidentRestored.Remove(b.Key);
        levels.ResidentRuined.Add(b.Key);
        return true;
    }

    /// <summary>
    /// Housing hands a home to the faction its residents' template names (<c>FUN_140552140</c>) before its interior is made, so its furniture takes
    /// that faction's building swaps instead of the town's (docs/game/factions-squads-towns.md "Building swaps").
    /// </summary>
    static void OwnFurniture(GameDatabase db, WorldLevelData levels, TownBuilding b, SquadTemplate t)
    {
        if (levels.FurnitureOwners is { } owners && FurnitureOwner(db, t) is { } id) owners[b.Key] = id;
    }

    /// <summary>
    /// The faction whose building swaps the furniture of a home of <paramref name="t"/> takes; null when the template names none, so the town's do.
    /// </summary>
    internal static string? FurnitureOwner(GameDatabase db, SquadTemplate t) =>
        t.Faction is { } id && db.Find(id) is { Type: Fcs.FcsRecordType.Faction } ? id : null;

    /// <summary>
    /// A town building nobody is housed in carries no template, whatever its level state names. A housing candidate whose level state names a
    /// template also loses that state's layouts and name and takes its building's own (<see cref="Unfurnish"/>).
    /// </summary>
    static void Vacate(GameDatabase db, TownBuilding b, string? playerFactionId)
    {
        if (b.LevelState is not { } state) return;

        bool templated = state.GetString(SquadTemplateKey).Length > 0;
        if (state.GetString(ResidentsTemplateKey).Length > 0) state.StringTable[ResidentsTemplateKey] = "";
        if (templated) state.StringTable[SquadTemplateKey] = "";

        if (templated && b.CanHouse && (playerFactionId is null || b.OwnerFactionId != playerFactionId)) Unfurnish(db, b, state);
    }

    /// <summary>
    /// Empties a vacated candidate's layout names and gives it its building's name (Observed, unmodded saves METARU and redev: World's End's
    /// L-House <c>26.13:748-</c>, Mud Town's Swamp Dome <c>22.40:2-</c> and Trader's Edge's Bughouse <c>42.22:3119-</c>, whose level states name a
    /// bar or noble house and its template, are saved with the building's name and no layouts; the Y-House <c>50.32:7-</c> of Black Scratch,
    /// level-named Ranger Shop, stands empty and named Y-House in the original, issue #922).
    /// </summary>
    static void Unfurnish(GameDatabase db, TownBuilding b, GameRecord state)
    {
        state.StringTable[InteriorKey] = "";
        state.StringTable[ExteriorKey] = "";
        if (db.Find(b.BuildingId) is { } record) state.StringTable[NameKey] = record.Name;
    }

    /// <summary>
    /// Names the template's <c>layout interior</c> and <c>layout exterior</c> on its home whatever the level state said, an empty one clearing it,
    /// ruins too (the original's <c>FUN_140552140</c>; a name the building has no layout for places nothing, as in the original). Nothing reads a
    /// ruin's layouts. The home is named as housing names it (<see cref="DisplayName"/>) and its state names the template, as the original's saved
    /// state does.
    /// </summary>
    static void LayOut(WorldLevelData levels, TownBuilding b, SquadTemplate t)
    {
        if (b.LevelState is not { } state) return;
        var level = (state.GetString(InteriorKey), state.GetString(ExteriorKey));
        if (level != (t.LayoutInterior, t.LayoutExterior)) levels.LevelLayoutNames.TryAdd(b.Key, level);
        foreach (var (key, layout) in Names(t)) state.StringTable[key] = layout;

        // The level's own naming has no template: the original never reads the level state's.
        var levelNaming = BuildingNaming.Of(state) with { SquadTemplate = "" };
        var naming = Naming(t, levelNaming);
        levels.LevelNames.TryAdd(b.Key, levelNaming);
        state.StringTable[NameKey] = naming.Name;
        state.StringTable[SquadTemplateKey] = naming.SquadTemplate;
        state.StringTable[ResidentsTemplateKey] = t.Id;
    }

    /// <summary>
    /// The name and squad template housing <paramref name="t"/> gives a home named <paramref name="own"/> before (<see cref="DisplayName"/>).
    /// </summary>
    public static BuildingNaming Naming(SquadTemplate t, BuildingNaming own) => new(DisplayName(t) ?? own.Name, t.Id);

    /// <summary>
    /// The name housing <paramref name="t"/> gives its home (docs/game/factions-squads-towns.md "Town residents", Layouts): its <c>building name</c>,
    /// else its non-empty <c>layout interior</c>; null keeps the building's own.
    /// </summary>
    public static string? DisplayName(SquadTemplate t) =>
        t.BuildingName.Length > 0 ? t.BuildingName : t.LayoutInterior.Length > 0 ? t.LayoutInterior : null;

    /// <summary>
    /// The level-state keys housing <paramref name="t"/> names, with the layout names it gives them (<see cref="LayOut"/>).
    /// </summary>
    public static IEnumerable<(string Key, string Layout)> Names(SquadTemplate t) =>
        [(InteriorKey, t.LayoutInterior), (ExteriorKey, t.LayoutExterior)];

    /// <summary>
    /// The templates housing <paramref name="town"/>'s residents afresh in <paramref name="buildings"/> puts in its homes (a town override, which
    /// names them as <see cref="LayOut"/> does), by building key; buildings it houses nobody in are not listed. <paramref name="playerOwned"/>:
    /// the buildings the player owns now, which house nobody (<see cref="ResidentHomes.Assign"/>).
    /// </summary>
    public static Dictionary<string, SquadTemplate> HomeTemplates(GameDatabase db, TownData town, FactionData? faction,
        IReadOnlyList<TownBuilding> buildings, string? playerFactionId, IReadOnlySet<string>? playerOwned = null) =>
        HomeTemplates(db, town, faction, buildings, playerFactionId, playerOwned, admit: null);

    /// <summary>
    /// <see cref="HomeTemplates(GameDatabase, TownData, FactionData, IReadOnlyList{TownBuilding}, string, IReadOnlySet{string})"/> housing only
    /// the templates <paramref name="admit"/> takes (null: all; <see cref="ResidentHomes.Assign(GameDatabase, TownData, FactionData,
    /// IReadOnlyList{TownBuilding}, string, IReadOnlySet{string}, Predicate{SquadTemplate})"/>).
    /// </summary>
    public static Dictionary<string, SquadTemplate> HomeTemplates(GameDatabase db, TownData town, FactionData? faction,
        IReadOnlyList<TownBuilding> buildings, string? playerFactionId, IReadOnlySet<string>? playerOwned, Predicate<SquadTemplate>? admit)
    {
        var result = new Dictionary<string, SquadTemplate>(StringComparer.Ordinal);
        foreach (var (b, t) in ResidentHomes.Assign(db, town, faction, buildings, playerFactionId, playerOwned, admit)) result[b.Key] = t;
        return result;
    }

    /// <summary>
    /// Whether a building can be ruined (<c>FUN_14055b520</c>, Verified decompile): it or a part reached through <c>parts</c> (followed to any depth)
    /// has a <c>destroyed mesh</c>. The original also says yes when the building's class (+0x358, +0x198) is 7, GatewayBuilding, the building the
    /// factory makes for an `is wall gate` record (**Verified**, class table in docs/game/pathfinding.md): a gate can be ruined.
    /// </summary>
    public static bool CanBeDestroyed(GameDatabase db, GameRecord building)
    {
        if (building.GetBool("is wall gate")) return true;
        var queue = new Queue<GameRecord>([building]);
        var seen = new HashSet<string>(StringComparer.Ordinal) { building.StringId };
        while (queue.TryDequeue(out var r))
        {
            if (r.GetPath("destroyed mesh").Length > 0) return true;
            foreach (var part in r.GetReferences("parts"))
                if (seen.Add(part.TargetStringId) && db.Find(part.TargetStringId) is { } p) queue.Enqueue(p);
        }
        return false;
    }
}

/// <summary>
/// A building's display <c>name</c> and its residents' <c>squad template</c> (docs/game/factions-squads-towns.md "Town residents", Layouts).
/// </summary>
public readonly record struct BuildingNaming(string Name, string SquadTemplate)
{
    /// <summary>
    /// What <paramref name="state"/>, a GAMESTATE_BUILDING, names.
    /// </summary>
    public static BuildingNaming Of(GameRecord? state) =>
        new(state?.GetString(ResidentRuins.NameKey) ?? "", state?.GetString(ResidentRuins.SquadTemplateKey) ?? "");
}