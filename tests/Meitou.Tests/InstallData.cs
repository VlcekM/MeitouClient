using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Tests;

/// <summary>
/// The Kenshi install and the game data the install tests share, each loaded once on first use (loading a database takes seconds). Two load
/// orders: the base game alone, and the install's own (the base game plus the enabled mods, which is what the game runs). Nothing here may be
/// mutated by a test.
/// </summary>
static class InstallData
{
    static readonly Lazy<GameInstall?> InstallCache = new(GameInstall.Locate, LazyThreadSafetyMode.ExecutionAndPublication);
    static readonly Lazy<GameDatabase?> BaseGameCache = new(
        () => Install is { } i ? GameDatabase.Load(LoadOrder.BaseGame(i)) : null,
        LazyThreadSafetyMode.ExecutionAndPublication);
    static readonly Lazy<GameDatabase?> FullLoadOrderCache = new(LoadFullOrder, LazyThreadSafetyMode.ExecutionAndPublication);
    static readonly Lazy<WorldLevelData?> LevelsCache = new(
        () => Install is { } i ? WorldLevelData.LoadBaseGame(i) : null,
        LazyThreadSafetyMode.ExecutionAndPublication);
    static readonly Lazy<WorldLevelData?> LevelsWithInteriorsCache = new(
        () => Install is { } i ? WorldLevelData.LoadBaseGame(i, includeInteriors: true) : null,
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// The install, or null when none is found (tests then skip).
    /// </summary>
    public static GameInstall? Install => InstallCache.Value;

    /// <summary>
    /// The base game's records only.
    /// </summary>
    public static GameDatabase? BaseGame => BaseGameCache.Value;

    /// <summary>
    /// The records of the install's whole load order.
    /// </summary>
    public static GameDatabase? FullLoadOrder => FullLoadOrderCache.Value;

    /// <summary>
    /// The world's zone files (placements, towns, roads).
    /// </summary>
    public static WorldLevelData? Levels => LevelsCache.Value;

    /// <summary>
    /// The zone files with the buildings' interiors too (a navmesh with interiors needs them).
    /// </summary>
    public static WorldLevelData? LevelsWithInteriors => LevelsWithInteriorsCache.Value;

    /// <summary>
    /// The install's whole load order, or the shared base-game database when that order is the base game alone (no mod, issue or translation).
    /// </summary>
    static GameDatabase? LoadFullOrder()
    {
        if (Install is not { } install) return null;

        var full = LoadOrder.FromInstall(install);
        if (IsBaseGameOnly(full, LoadOrder.BaseGame(install))) return BaseGameCache.Value;

        return GameDatabase.Load(full);
    }

    /// <summary>
    /// Whether <paramref name="full"/> loads the same files as <paramref name="baseOrder"/>, with no issue and no translation file.
    /// </summary>
    static bool IsBaseGameOnly(LoadOrder full, LoadOrder baseOrder)
    {
        if (full.Issues.Count > 0) return false;
        if (full.Language.CoreTranslationFile is not null || full.Language.ModTranslationFile is not null) return false;
        if (full.Entries.Count != baseOrder.Entries.Count) return false;

        return full.Entries
            .Zip(baseOrder.Entries)
            .All(p => string.Equals(p.First.Path, p.Second.Path, StringComparison.OrdinalIgnoreCase));
    }
}
