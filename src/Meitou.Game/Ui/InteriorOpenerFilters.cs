using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// What an interior opener filter is told about one character standing in a building (<see cref="UiRegistration.AddInteriorOpenerFilter"/>): its
/// snapshot, the building's placement id (as in <c>ModFrame.ShownFloors</c>), whether it is one of the viewer's own characters (the ones that open
/// interiors without a filter), whether the camera follows it, and whether it opens the building after earlier filters (so extensions stack).
/// </summary>
public readonly record struct UiInteriorOpenerContext(
    CharacterSnapshot Character,
    string Building,
    bool Own,
    bool Followed,
    bool Opens);

/// <summary>
/// The extensions' filters over which characters open the building they stand in (docs/modding.md "Interior opener filter"): each filter is asked
/// for each character in a building per frame, in registration order, with zero per-call heap allocations. A throwing filter is reported once and
/// dropped.
/// </summary>
sealed class InteriorOpenerFilters
{
    /// <summary>
    /// Diagnostic label for interior opener filters.
    /// </summary>
    static readonly UiHookDiagnostic Diagnostic = new("interior opener filter");

    /// <summary>
    /// The registered filters, with their owners, in registration order.
    /// </summary>
    readonly List<(string Owner, Func<UiInteriorOpenerContext, bool?> Filter)> _sources = [];

    /// <summary>
    /// Cached snapshot array of <see cref="_sources"/> so per-frame evaluation allocates nothing.
    /// </summary>
    (string Owner, Func<UiInteriorOpenerContext, bool?> Filter)[] _snapshot = [];

    /// <summary>
    /// Whether any extension filters interior openers.
    /// </summary>
    public bool Any => _snapshot.Length > 0;

    /// <summary>
    /// Adds <paramref name="owner"/>'s filter.
    /// </summary>
    public void Add(string owner, Func<UiInteriorOpenerContext, bool?> filter)
    {
        _sources.Add((owner, filter));
        _snapshot = [.. _sources];
    }

    /// <summary>
    /// Removes <paramref name="owner"/>'s filters.
    /// </summary>
    public void Remove(string owner)
    {
        if (_sources.RemoveAll(s => s.Owner == owner) > 0) _snapshot = [.. _sources];
    }

    /// <summary>
    /// Asks each filter about <paramref name="initial"/> in registration order (each seeing the earlier answer) and returns whether the character
    /// opens the building it stands in; <see cref="UiInteriorOpenerContext.Opens"/> of <paramref name="initial"/> when none answers.
    /// </summary>
    public bool Opens(in UiInteriorOpenerContext initial, Action<UiDiagnostic>? report)
    {
        // Its own walk over the cached snapshot, as NameTagOverrides.For: this runs per character per frame, where UiHookSources.Walk's copy of the
        // list on each call would allocate.
        var snapshot = _snapshot;
        var current = initial;
        for (int i = 0; i < snapshot.Length; i++)
        {
            var entry = snapshot[i];
            try
            {
                if (entry.Filter(current) is { } opens) current = current with { Opens = opens };
            }
            catch (Exception e)
            {
                if (_sources.Remove(entry)) _snapshot = [.. _sources];
                report?.Invoke(new UiDiagnostic(entry.Owner, Diagnostic.Operation + " (dropped)", e));
            }
        }

        return current.Opens;
    }
}
