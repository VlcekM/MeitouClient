using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Navigation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The rocks the snapshot's buildings stand in (<see cref="BuiltOverRocks"/>, docs/optional-fixes.md "Rocks over buildings"), looked for on a worker
/// whenever the buildings change. Server and clients each find their own from the same buildings, by the server's rule.
/// </summary>
sealed class BuiltRockSync
{
    /// <summary>
    /// The navmesh whose level data the last search read, the revision of the buildings it was given and whether the fix was on.
    /// </summary>
    (NavSystem? Nav, long Revision, bool On) _asked = (null, -1, false);

    /// <summary>
    /// The search running; null: none.
    /// </summary>
    Task<IReadOnlyList<FoliageTown>>? _search;

    /// <summary>
    /// The rocks of the last finished search; null before a world's first look, which starts from those its load gave the navmesh.
    /// </summary>
    IReadOnlyList<FoliageTown>? _rocks;

    /// <summary>
    /// The rocks known now, the same list while none came or went; starts a search when <paramref name="snapshot"/>'s buildings changed.
    /// </summary>
    public IReadOnlyList<FoliageTown> Update(NavSystem nav, WorldSnapshot snapshot)
    {
        _rocks ??= [.. nav.Runtime.FoliageTowns.Towns.Where(t => t.BuiltOver)];
        TakeFinished(_rocks);
        if (_search is not null) return _rocks;

        var now = (nav, snapshot.VisibleBuildingsRevision, snapshot.Rules.BuiltRocksFix);
        if (now == _asked) return _rocks;

        _asked = now;
        if (!snapshot.Rules.BuiltRocksFix) return _rocks = [];

        var buildings = snapshot.Buildings;
        _search = BackgroundWork.Run(() => nav.BuiltOver.Of(buildings.Where(StandsOnGround)
            .Select(b => new BuiltSite(b.Record, b.Position, b.Rotation))));
        return _rocks;
    }

    /// <summary>
    /// Another world came: its buildings are searched from nothing, and a search still running for the old one is not taken.
    /// </summary>
    public void Forget()
    {
        _asked = (null, -1, false);
        _search = null;
        _rocks = null;
    }

    /// <summary>
    /// Takes up a finished search; a failed one keeps the rocks <paramref name="known"/> before.
    /// </summary>
    void TakeFinished(IReadOnlyList<FoliageTown> known)
    {
        if (_search is not { IsCompleted: true } search) return;

        _search = null;
        if (!search.IsCompletedSuccessfully)
            Console.WriteLine($"foliage   rocks under buildings: {search.Exception?.GetBaseException().Message}");
        else if (!search.Result.ToHashSet().SetEquals(known)) _rocks = search.Result;
    }

    /// <summary>
    /// Whether a player's site takes up ground: not one inside a building, which does already, a level town's house or one not in the world now.
    /// </summary>
    static bool StandsOnGround(BuildingSnapshot site) =>
        site.LevelPlacement is null && (site.Parent is null || site.Outside) && !site.Hibernated && !site.Stowed;
}
