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
    /// The ticks between two looks for the held outposts (one game second), counted from tick 0 so every faction looks on the same tick and the walk
    /// over the buildings (<see cref="TownLookup.CollectPlotOutposts"/>) serves them all.
    /// </summary>
    const long LookTicks = 30;

    /// <summary>
    /// The numbers of the outposts the faction holds a house in, as last looked for.
    /// </summary>
    readonly HashSet<int> _held = [];

    /// <summary>
    /// Scratch set reused during <see cref="Look"/> to compare before/after without per-look allocations.
    /// </summary>
    readonly HashSet<int> _next = [];

    /// <summary>
    /// The tick of the last look; -1 before the first.
    /// </summary>
    long _lookedAt = -1;

    /// <summary>
    /// Whether the last look found other outposts than the one before.
    /// </summary>
    bool _changed;

    /// <summary>
    /// The level towns and outposts the last list was made from, and that list.
    /// </summary>
    (IReadOnlyList<OutpostSnapshot> Levels, IReadOnlyList<OutpostSnapshot> Outposts, IReadOnlyList<OutpostSnapshot> List)? _published;

    /// <summary>
    /// Whether the last look found an outpost the faction holds a house in.
    /// </summary>
    internal bool HoldsAny => _held.Count > 0;

    /// <summary>
    /// Whether this faction's look is due on <paramref name="world"/>'s current tick.
    /// </summary>
    internal bool NeedsLook(World world) => _lookedAt < 0 || world.Tick / LookTicks != _lookedAt / LookTicks;

    /// <summary>
    /// Whether <paramref name="faction"/> holds a house in another faction's outpost, looked for again once <see cref="LookTicks"/> have passed;
    /// <paramref name="plotTowns"/> supplies the faction's pre-indexed plot outposts when available.
    /// </summary>
    public bool Any(World world, int faction, HashSet<int>? plotTowns)
    {
        Look(world, faction, plotTowns);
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
        IReadOnlyList<OutpostSnapshot> list = _held.Count == 0 ? levels : Combine(levels, outposts);
        if (_published is { } prev && SameOutposts(prev.List, list))
        {
            _published = (levels, outposts, prev.List);
            return prev.List;
        }

        _published = (levels, outposts, list);
        return list;
    }

    /// <summary>
    /// Builds the combined list of <paramref name="levels"/> followed by each outpost in <paramref name="outposts"/> whose number is held.
    /// </summary>
    List<OutpostSnapshot> Combine(IReadOnlyList<OutpostSnapshot> levels, IReadOnlyList<OutpostSnapshot> outposts)
    {
        var list = new List<OutpostSnapshot>(levels.Count + _held.Count);
        for (int i = 0; i < levels.Count; i++) list.Add(levels[i]);
        for (int i = 0; i < outposts.Count; i++)
        {
            if (_held.Contains(outposts[i].Number)) list.Add(outposts[i]);
        }

        return list;
    }

    /// <summary>
    /// Whether two outpost lists contain identical snapshots in order, allowing the previous list reference to survive unrelated outpost updates.
    /// </summary>
    static bool SameOutposts(IReadOnlyList<OutpostSnapshot> a, IReadOnlyList<OutpostSnapshot> b)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            if (!Equals(a[i], b[i])) return false;
        }

        return true;
    }

    /// <summary>
    /// Looks for the held outposts again once <see cref="LookTicks"/> have passed.
    /// </summary>
    void Look(World world, int faction, HashSet<int>? plotTowns)
    {
        if (!NeedsLook(world)) return;

        _lookedAt = world.Tick;
        _next.Clear();
        if (faction >= 0)
        {
            world.Players.InnRentals.TenantTowns(world, faction, _next);
            if (plotTowns is not null)
                foreach (int town in plotTowns) _next.Add(town);
            if (_next.Count > 0)
                _next.RemoveWhere(number => world.Buildings.FindTown(number) is not { } town || town.Owner == faction);
        }

        if (_held.Count == 0 && _next.Count == 0) return;

        if (!_held.SetEquals(_next))
        {
            _held.Clear();
            foreach (int town in _next) _held.Add(town);
            _changed = true;
        }
    }
}
