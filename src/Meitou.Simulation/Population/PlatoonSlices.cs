using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// Server platoons partitioned by id once per registry snapshot. A step can add or remove a platoon, invalidating the next slice without
/// affecting the order or membership of the one already being stepped.
/// </summary>
internal sealed class PlatoonSlices
{
    /// <summary>
    /// The cached snapshot of <see cref="PlatoonRegistry.All"/>. All registry additions, replacements and removals invalidate it.
    /// </summary>
    IEnumerable<Platoon>? _snapshot;

    /// <summary>
    /// Each slice in registry order.
    /// </summary>
    readonly List<Platoon>[] _slices = new List<Platoon>[TickPhases.ServerSquadSlices];

    /// <summary>
    /// The members to step this tick. Rebuild only when the registry supplied a new snapshot.
    /// </summary>
    internal IReadOnlyList<Platoon> Of(PlatoonRegistry registry, int slice)
    {
        var snapshot = registry.All;
        if (!ReferenceEquals(snapshot, _snapshot)) Rebuild(snapshot);

        return _slices[slice];
    }

    /// <summary>
    /// Keeps the server's original remainder test, including for a negative id supplied by a mod.
    /// </summary>
    void Rebuild(IEnumerable<Platoon> snapshot)
    {
        for (int i = 0; i < _slices.Length; i++) (_slices[i] ??= []).Clear();

        foreach (var platoon in snapshot)
        {
            int slice = platoon.Id % _slices.Length;
            if (slice >= 0) _slices[slice].Add(platoon);
        }

        _snapshot = snapshot;
    }
}