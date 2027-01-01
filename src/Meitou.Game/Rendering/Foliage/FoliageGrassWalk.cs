using System.Numerics;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Inputs shared by a zone's pages. Only horizontal eye motion and the lift above the usual camera height affect their distances.
/// </summary>
readonly record struct GrassWalkView(Vector2 Eye, float Lift, float Range, float Near, float ThinBeyond, float Density, float Reach);

/// <summary>
/// One zone's contribution to grass streaming. Idle zones can keep their page decisions while jobs and uploads elsewhere advance.
/// </summary>
sealed class FoliageGrassWalk
{
    /// <summary>
    /// View and settings used to decide the pages.
    /// </summary>
    public GrassWalkView View;

    /// <summary>
    /// The zone's page version before the walk. Freeing a page during the walk also invalidates it.
    /// </summary>
    int _pageVersion;

    /// <summary>
    /// Version of the kept points at the walk.
    /// </summary>
    int _keptVersion;

    /// <summary>
    /// Some page's priority, thinning or retention can depend on a kept point.
    /// </summary>
    public bool NeedsKept;

    /// <summary>
    /// A page still has work to do, so this zone must run again.
    /// </summary>
    public bool Unsettled = true;

    /// <summary>
    /// Pages wanted in key order for stable ties.
    /// </summary>
    public readonly List<(float Distance, int Key)> Wanted = [];

    /// <summary>
    /// The smallest priority distance in <see cref="Wanted"/>.
    /// </summary>
    public float FirstWanted;

    /// <summary>
    /// Near pages still loading or wanted.
    /// </summary>
    public int Near;

    /// <summary>
    /// Distances from the eye of the nearest missing and farthest held pages.
    /// </summary>
    public float NearestMissing, FarthestHeld;

    /// <summary>
    /// The kept page farthest from its point.
    /// </summary>
    public int VictimKey;

    /// <summary>
    /// Distance from <see cref="VictimKey"/> to its closest kept point.
    /// </summary>
    public float VictimDistance;

    /// <summary>
    /// Starts a fresh walk unless the previous one still stands. A full store ranks every occupied page for eviction in walk order.
    /// </summary>
    public bool Begin(FoliageZoneState state, in GrassWalkView view, int keptVersion, bool full)
    {
        if (!Unsettled && state.GrassRunning == 0 && _pageVersion == state.GrassVersion && View == view
            && (!NeedsKept || _keptVersion == keptVersion) && (!full || FarthestHeld < 0))
            return false;

        View = view;
        _pageVersion = state.GrassVersion;
        _keptVersion = keptVersion;
        NeedsKept = Unsettled = false;
        Wanted.Clear();
        Near = 0;
        NearestMissing = FirstWanted = float.PositiveInfinity;
        FarthestHeld = VictimDistance = float.NegativeInfinity;
        return true;
    }

    /// <summary>
    /// Records a missing or replacement page for the nearest-first picks.
    /// </summary>
    public void Want(float distance, int key)
    {
        FirstWanted = Math.Min(FirstWanted, distance);
        Wanted.Add((distance, key));
    }
}
