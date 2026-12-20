using System.Numerics;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The candidates of the turrets' target choice over one serial turret step (<see cref="CombatSystem"/>'s, CombatSystem.Turrets.cs). The grid is
/// built once at the start of the Schedule phase and only read in the step, so gunners whose queries cover the same cells
/// (<see cref="SpatialGrid.Range"/>) find the same characters: they share one sorted list, made once in the step. Outside a step it holds nothing.
/// </summary>
sealed class TurretCandidatePass
{
    /// <summary>
    /// The grid of the running step; null outside one.
    /// </summary>
    SpatialGrid? _grid;

    /// <summary>
    /// The sorted candidates found in the running step, by the cells their query covered; a list is not changed once made.
    /// </summary>
    readonly Dictionary<SpatialGrid.CellRange, List<int>> _found = [];

    /// <summary>
    /// The lists of earlier steps, for reuse.
    /// </summary>
    readonly Stack<List<int>> _spare = new();

    /// <summary>
    /// Starts a step reading <paramref name="grid"/>.
    /// </summary>
    public void Begin(SpatialGrid grid) => _grid = grid;

    /// <summary>
    /// Ends the step: its lists go back for reuse.
    /// </summary>
    public void End()
    {
        _grid = null;
        foreach (var list in _found.Values) _spare.Push(list);
        _found.Clear();
    }

    /// <summary>
    /// The step's shared list of the characters in the cells a query of <paramref name="radius"/> round <paramref name="at"/> visits, in slot
    /// order (<see cref="Collect"/>); null outside a step or for another grid.
    /// </summary>
    public List<int>? Of(SpatialGrid grid, Vector3 at, float radius)
    {
        if (!ReferenceEquals(grid, _grid)) return null;

        var cells = grid.Range(at.X, at.Z, radius);
        if (_found.TryGetValue(cells, out var found)) return found;

        found = _spare.Count > 0 ? _spare.Pop() : [];
        Collect(grid, at, radius, found);
        _found[cells] = found;

        return found;
    }

    /// <summary>
    /// Fills <paramref name="found"/> with the characters in the cells a query of <paramref name="radius"/> round <paramref name="at"/> visits
    /// (<see cref="SpatialGrid.Query"/>), in slot order.
    /// </summary>
    public static void Collect(SpatialGrid grid, Vector3 at, float radius, List<int> found)
    {
        found.Clear();
        grid.Query(at.X, at.Z, radius, ref found, static (int other, ref List<int> list) => list.Add(other));
        found.Sort();
    }
}
