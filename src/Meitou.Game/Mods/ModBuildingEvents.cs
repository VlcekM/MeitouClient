using System.Numerics;
using Meitou.Simulation.Construction;

namespace Meitou.Modding;

/// <summary>
/// Kind of building lifecycle transition observed by <see cref="ModContext.AddBuildingEventFeed"/>.
/// </summary>
public enum BuildingLifecycleEventKind
{
    /// <summary>A new building site appeared in the world snapshot.</summary>
    Placed,
    /// <summary>An incomplete building finished construction.</summary>
    Completed,
    /// <summary>A building transitioned to destroyed/ruined.</summary>
    Destroyed,
    /// <summary>A destroyed building was repaired back to intact.</summary>
    Repaired,
    /// <summary>A building was dismantled or removed from the world snapshot.</summary>
    Removed,
}

/// <summary>
/// One read-only building lifecycle transition observed on the host thread (<see cref="ModContext.AddBuildingEventFeed"/>).
/// </summary>
public readonly record struct BuildingLifecycleEvent(string Id, string Record, string Name, Vector3 Position, BuildingLifecycleEventKind Kind);

/// <summary>
/// Tracks building state transitions across snapshots on the host thread and delivers read-only batches to registered
/// <see cref="ModContext.AddBuildingEventFeed"/> subscribers. Strictly display/host-side: zero simulation or <c>World.StateHash</c> impact.
/// </summary>
internal sealed class ModBuildingEvents
{
    readonly record struct BuildingState(string Record, string Name, Vector3 Position, bool Complete, bool Destroyed);

    sealed class Subscriber(string owner, Action<IReadOnlyList<BuildingLifecycleEvent>> view)
    {
        public string Owner { get; } = owner;
        public Action<IReadOnlyList<BuildingLifecycleEvent>> View { get; } = view;
        public bool Faulted;
    }

    readonly List<Subscriber> _subscribers = [];
    readonly Dictionary<string, BuildingState> _known = new(StringComparer.Ordinal);
    readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    readonly List<BuildingLifecycleEvent> _events = [];
    bool _seeded;

    public bool Any => _subscribers.Count > 0;

    public void Add(string owner, IReadOnlyList<Action<IReadOnlyList<BuildingLifecycleEvent>>> views)
    {
        foreach (var v in views) _subscribers.Add(new Subscriber(owner, v));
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
    }

    /// <summary>
    /// Diffs <paramref name="buildings"/> against the previous snapshot and delivers any transitions to non-faulted subscribers.
    /// The first call after <see cref="Reset"/> seeds the baseline without emitting <see cref="BuildingLifecycleEventKind.Placed"/>.
    /// </summary>
    public void Advance(IReadOnlyList<BuildingSnapshot> buildings)
    {
        if (_subscribers.Count == 0) return;

        if (!_seeded)
        {
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                _known[b.Id] = new BuildingState(b.Record, b.Name, b.Position, b.Complete, b.Destroyed);
            }
            _seeded = true;
            return;
        }

        _seen.Clear();
        _events.Clear();

        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            _seen.Add(b.Id);
            var next = new BuildingState(b.Record, b.Name, b.Position, b.Complete, b.Destroyed);
            if (!_known.TryGetValue(b.Id, out var prev))
            {
                _known[b.Id] = next;
                _events.Add(new BuildingLifecycleEvent(b.Id, b.Record, b.Name, b.Position, BuildingLifecycleEventKind.Placed));
                continue;
            }

            if (prev.Complete != next.Complete || prev.Destroyed != next.Destroyed)
            {
                _known[b.Id] = next;
                if (!prev.Destroyed && next.Destroyed)
                    _events.Add(new BuildingLifecycleEvent(b.Id, b.Record, b.Name, b.Position, BuildingLifecycleEventKind.Destroyed));
                else if (prev.Destroyed && !next.Destroyed)
                    _events.Add(new BuildingLifecycleEvent(b.Id, b.Record, b.Name, b.Position, BuildingLifecycleEventKind.Repaired));
                else if (!prev.Complete && next.Complete)
                    _events.Add(new BuildingLifecycleEvent(b.Id, b.Record, b.Name, b.Position, BuildingLifecycleEventKind.Completed));
            }
        }

        if (_seen.Count < _known.Count)
        {
            List<string>? removed = null;
            foreach (var kv in _known)
            {
                if (_seen.Contains(kv.Key)) continue;
                removed ??= [];
                removed.Add(kv.Key);
                _events.Add(new BuildingLifecycleEvent(kv.Key, kv.Value.Record, kv.Value.Name, kv.Value.Position,
                    BuildingLifecycleEventKind.Removed));
            }
            if (removed is not null)
            {
                for (int i = 0; i < removed.Count; i++) _known.Remove(removed[i]);
            }
        }

        if (_events.Count == 0) return;

        for (int i = 0; i < _subscribers.Count; i++)
        {
            var s = _subscribers[i];
            if (s.Faulted) continue;
            try
            {
                s.View(_events);
            }
            catch (Exception ex)
            {
                s.Faulted = true;
                Console.Error.WriteLine($"mods      {s.Owner}: building event feed faulted and was disabled: {ex.Message}");
            }
        }
    }
}
