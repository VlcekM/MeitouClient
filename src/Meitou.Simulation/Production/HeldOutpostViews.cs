using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// One faction's town panel list (<see cref="ProductionSystem.OwnedTownsView(World, Factions.PlayerFaction)"/>): its level towns with an owned house,
/// then the other factions' outposts it holds a house in, owned or rented (<see cref="TownLookup.HeldOutposts"/>; Meitou only, the original has no
/// other player's outposts). The held outposts are looked for again once a game second, not every tick; the last published list is handed out again
/// while its parts are the same.
/// </summary>
sealed class HeldOutpostViews
{
    /// <summary>
    /// The ticks between two looks for the held outposts (one game second).
    /// </summary>
    const long LookTicks = 30;

    /// <summary>
    /// The numbers of the outposts the faction holds a house in, as last looked for.
    /// </summary>
    readonly HashSet<int> _held = [];

    /// <summary>
    /// The tick of the last look; long.MinValue / 2 before the first (far back, and the time since it does not overflow).
    /// </summary>
    long _lookedAt = long.MinValue / 2;

    /// <summary>
    /// Whether the last look found other outposts than the one before.
    /// </summary>
    bool _changed;

    /// <summary>
    /// The level towns and outposts the last list was made from, and that list.
    /// </summary>
    (IReadOnlyList<OutpostSnapshot> Levels, IReadOnlyList<OutpostSnapshot> Outposts, IReadOnlyList<OutpostSnapshot> List)? _published;

    /// <summary>
    /// Whether <paramref name="faction"/> holds a house in another faction's outpost, looked for again once <see cref="LookTicks"/> have passed.
    /// </summary>
    public bool Any(World world, int faction)
    {
        Look(world, faction);
        return _held.Count > 0;
    }

    /// <summary>
    /// <paramref name="levels"/>, then the outposts of <paramref name="outposts"/> the last look found (<see cref="Any"/>); the last list while
    /// neither part nor the look changed.
    /// </summary>
    public IReadOnlyList<OutpostSnapshot> Of(IReadOnlyList<OutpostSnapshot> levels, IReadOnlyList<OutpostSnapshot> outposts)
    {
        if (_published is { } last && !_changed && ReferenceEquals(last.Levels, levels) && ReferenceEquals(last.Outposts, outposts)) return last.List;

        _changed = false;
        IReadOnlyList<OutpostSnapshot> list = _held.Count == 0 ? levels : [.. levels, .. outposts.Where(o => _held.Contains(o.Number))];
        _published = (levels, outposts, list);
        return list;
    }

    /// <summary>
    /// Looks for the held outposts again once <see cref="LookTicks"/> have passed.
    /// </summary>
    void Look(World world, int faction)
    {
        if (world.Tick - _lookedAt < LookTicks) return;

        _lookedAt = world.Tick;
        var before = _held.ToHashSet();
        _held.Clear();
        TownLookup.HeldOutposts(world, faction, _held);
        if (!_held.SetEquals(before)) _changed = true;
    }
}
