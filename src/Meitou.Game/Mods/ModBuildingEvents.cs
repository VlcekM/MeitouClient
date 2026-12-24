using System.Numerics;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Replication;

namespace Meitou.Modding;

/// <summary>
/// Kind of building lifecycle transition observed by <see cref="ModContext.AddBuildingEventFeed"/>.
/// </summary>
public enum BuildingLifecycleEventKind
{
    /// <summary>
    /// A new building site appeared in the world snapshot.
    /// </summary>
    Placed,

    /// <summary>
    /// An incomplete building finished construction.
    /// </summary>
    Completed,

    /// <summary>
    /// A building transitioned to destroyed/ruined.
    /// </summary>
    Destroyed,

    /// <summary>
    /// A destroyed building is no longer destroyed: a builder's first touch makes it a ruin to rebuild (it completes again later).
    /// </summary>
    Repaired,

    /// <summary>
    /// A building was dismantled or removed from the world snapshot.
    /// </summary>
    Removed,
}

/// <summary>
/// One read-only building lifecycle transition observed on the host thread (<see cref="ModContext.AddBuildingEventFeed"/>): the building's
/// <see cref="BuildingSnapshot.Id"/>, record id, name and position, and what happened to it.
/// </summary>
public readonly record struct BuildingLifecycleEvent(string Id, string Record, string Name, Vector3 Position, BuildingLifecycleEventKind Kind);

/// <summary>
/// Tracks building state transitions across snapshots on the host thread and delivers read-only batches to registered
/// <see cref="ModContext.AddBuildingEventFeed"/> subscribers. Strictly display/host-side: zero simulation or <c>World.StateHash</c> impact.
/// </summary>
internal sealed class ModBuildingEvents
{
    /// <summary>
    /// What the feed last saw of a building.
    /// </summary>
    readonly record struct BuildingState(string Record, string Name, Vector3 Position, bool Complete, bool Destroyed);

    /// <summary>
    /// The subscribers, in load order.
    /// </summary>
    readonly List<ModHookEntry<Action<IReadOnlyList<BuildingLifecycleEvent>>>> _subscribers = [];

    /// <summary>
    /// The buildings of the last snapshot diffed, by id.
    /// </summary>
    readonly Dictionary<string, BuildingState> _known = new(StringComparer.Ordinal);

    /// <summary>
    /// The ids in the snapshot being diffed, kept to avoid allocating.
    /// </summary>
    readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    /// <summary>
    /// Coverage at the previous comparison. Newly visible buildings seed quietly.
    /// </summary>
    IReadOnlySet<int>? _previousView;

    /// <summary>
    /// The transitions of the snapshot being diffed, handed to the subscribers; reused.
    /// </summary>
    readonly List<BuildingLifecycleEvent> _events = [];

    /// <summary>
    /// The ids gone from the snapshot being diffed, kept to avoid allocating.
    /// </summary>
    readonly List<string> _removed = [];

    /// <summary>
    /// Whether the baseline was taken since the last <see cref="Reset"/>.
    /// </summary>
    bool _seeded;

    /// <summary>
    /// Whether any mod subscribed.
    /// </summary>
    public bool Any => _subscribers.Count > 0;

    /// <summary>
    /// Commits one mod's subscribers, after the mods before it.
    /// </summary>
    public void Add(string owner, IReadOnlyList<Action<IReadOnlyList<BuildingLifecycleEvent>>> views)
    {
        foreach (var v in views) _subscribers.Add(new(owner, v));
    }

    /// <summary>
    /// Resets tracked state (e.g. on new game or save load so the new world's initial buildings seed quietly).
    /// </summary>
    public void Reset()
    {
        _known.Clear();
        _seen.Clear();
        _events.Clear();
        _seeded = false;
        _previousView = null;
    }

    /// <summary>
    /// Diffs <paramref name="buildings"/> against the previous snapshot and delivers any transitions to non-faulted subscribers.
    /// The first call after <see cref="Reset"/> seeds the baseline without emitting <see cref="BuildingLifecycleEventKind.Placed"/>.
    /// </summary>
    public void Advance(IReadOnlyList<BuildingSnapshot> buildings) => Advance(buildings, null);

    /// <summary>
    /// Compares the buildings in the current coverage, dropping unloaded sites silently.
    /// </summary>
    internal void Advance(IReadOnlyList<BuildingSnapshot> buildings, IReadOnlySet<int>? view)
    {
        if (_subscribers.Count == 0) return;
        if (!_seeded)
        {
            _previousView = view;
            Seed(buildings);
            return;
        }

        _seen.Clear();
        _events.Clear();
        foreach (var b in buildings) Compare(b);
        CollectRemoved(view);
        _previousView = view;

        if (_events.Count == 0) return;

        Deliver();
    }

    /// <summary>
    /// Takes <paramref name="buildings"/> as the baseline, telling nothing.
    /// </summary>
    void Seed(IReadOnlyList<BuildingSnapshot> buildings)
    {
        foreach (var b in buildings) _known[b.Id] = StateOf(b);
        _seeded = true;
    }

    /// <summary>
    /// Records building <paramref name="b"/> as seen and adds its transition since the last snapshot, if any: placed when new, else destroyed,
    /// repaired or completed (the first that applies).
    /// </summary>
    void Compare(BuildingSnapshot b)
    {
        _seen.Add(b.Id);
        var next = StateOf(b);
        if (!_known.TryGetValue(b.Id, out var prev))
        {
            _known[b.Id] = next;
            if (Covered(_previousView, b.Position)) _events.Add(EventOf(b, BuildingLifecycleEventKind.Placed));

            return;
        }

        _known[b.Id] = next;
        if (prev.Complete == next.Complete && prev.Destroyed == next.Destroyed) return;

        if (!prev.Destroyed && next.Destroyed)
            _events.Add(EventOf(b, BuildingLifecycleEventKind.Destroyed));
        else if (prev.Destroyed && !next.Destroyed)
            _events.Add(EventOf(b, BuildingLifecycleEventKind.Repaired));
        else if (!prev.Complete && next.Complete)
            _events.Add(EventOf(b, BuildingLifecycleEventKind.Completed));
    }

    /// <summary>
    /// Full worlds observe every site. Replicas only report placements and removals inside continuing coverage.
    /// </summary>
    static bool Covered(IReadOnlySet<int>? view, Vector3 position) => view is null || view.Contains(ZoneKeys.BuildingStreamAt(position));

    /// <summary>
    /// Adds a removed event for each known building the snapshot no longer has, and forgets it.
    /// </summary>
    void CollectRemoved(IReadOnlySet<int>? view)
    {
        if (_seen.Count >= _known.Count) return;

        _removed.Clear();
        foreach (var (id, state) in _known)
        {
            if (_seen.Contains(id)) continue;

            _removed.Add(id);
            if (!Covered(view, state.Position)) continue;

            _events.Add(new BuildingLifecycleEvent(id, state.Record, state.Name, state.Position, BuildingLifecycleEventKind.Removed));
        }
        foreach (var id in _removed) _known.Remove(id);
    }

    /// <summary>
    /// Hands the transitions to each non-faulted subscriber in load order.
    /// </summary>
    void Deliver()
    {
        foreach (var s in _subscribers)
        {
            if (s.Faulted) continue;

            try
            {
                s.Hook(_events);
            }
            catch (Exception ex)
            {
                s.Fault(nameof(ModContext.AddBuildingEventFeed), ex);
            }
        }
    }

    /// <summary>
    /// What the feed keeps of building <paramref name="b"/>.
    /// </summary>
    static BuildingState StateOf(BuildingSnapshot b) => new(b.Record, b.Name, b.Position, b.Complete, b.Destroyed);

    /// <summary>
    /// Building <paramref name="b"/>'s event of kind <paramref name="kind"/>.
    /// </summary>
    static BuildingLifecycleEvent EventOf(BuildingSnapshot b, BuildingLifecycleEventKind kind) => new(b.Id, b.Record, b.Name, b.Position, kind);
}
