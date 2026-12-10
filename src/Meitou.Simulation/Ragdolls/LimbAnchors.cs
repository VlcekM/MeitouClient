using System.Numerics;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// What a dedicated server's limb cull measures from instead of a camera (<see cref="WorldSettings.Server"/>; docs/simulation.md "Server scaling"):
/// the positions of the characters of the human factions, kept as a grid of <see cref="RagdollSystem.LimbReach"/> x 1.1 cells made once a tick, on
/// the first limb that asks. <see cref="Within"/> may be asked from the parallel look.
/// </summary>
sealed class LimbAnchors
{
    /// <summary>
    /// The edge of a grid cell: the farthest reach a limb is asked about (<see cref="RagdollSystem.LimbReach"/> with its 10 % hysteresis).
    /// </summary>
    const float CellSize = RagdollSystem.LimbReach * 1.1f;

    /// <summary>
    /// One tick's anchors by grid cell.
    /// </summary>
    sealed record Grid(long Tick, Dictionary<(int X, int Z), List<Vector3>> Cells);

    /// <summary>
    /// Held while the grid of a tick is made, so two looks that both find it stale make it once.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The latest grid.
    /// </summary>
    volatile Grid? _grid;

    /// <summary>
    /// Whether a human faction's character stands within <paramref name="reach"/> (at most <see cref="CellSize"/>) of <paramref name="at"/>.
    /// </summary>
    public bool Within(World world, Vector3 at, float reach)
    {
        var cells = GridOf(world).Cells;
        var (cx, cz) = CellOf(at);
        float reach2 = reach * reach;

        for (int x = cx - 1; x <= cx + 1; x++)
        {
            for (int z = cz - 1; z <= cz + 1; z++)
            {
                if (cells.TryGetValue((x, z), out var anchors) && anchors.Exists(a => Vector3.DistanceSquared(a, at) <= reach2)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The grid of this tick, made if the latest is of an earlier one.
    /// </summary>
    Grid GridOf(World world)
    {
        if (_grid is { } made && made.Tick == world.Tick) return made;

        lock (_gate)
        {
            if (_grid is { } again && again.Tick == world.Tick) return again;

            return _grid = Make(world);
        }
    }

    /// <summary>
    /// The living characters of a human side (<see cref="PlayerRoster.IsHumanSide"/>) by cell, at their current positions.
    /// </summary>
    static Grid Make(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        var cells = new Dictionary<(int, int), List<Vector3>>();

        for (int i = 0; i < table.HighWater; i++)
        {
            if (!next[i].Alive || table.Cold(i) is not { } cold || !world.Players.IsHumanSide(cold)) continue;

            var cell = CellOf(next[i].Position);
            if (!cells.TryGetValue(cell, out var anchors)) cells[cell] = anchors = [];

            anchors.Add(next[i].Position);
        }

        return new Grid(world.Tick, cells);
    }

    /// <summary>
    /// The grid cell of a position.
    /// </summary>
    static (int X, int Z) CellOf(Vector3 at) => ((int)MathF.Floor(at.X / CellSize), (int)MathF.Floor(at.Z / CellSize));
}
