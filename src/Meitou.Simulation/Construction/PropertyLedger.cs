using Meitou.Data.Save;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Recent settlements by faction, independent of current holdings. Replace arrays on write so published snapshots remain immutable.
/// </summary>
internal sealed class PropertyLedger
{
    /// <summary>
    /// Number of recent settlements retained for each faction.
    /// </summary>
    const int Capacity = 64;

    /// <summary>
    /// Latest transaction first, indexed by runtime faction.
    /// </summary>
    readonly Dictionary<int, PropertyTransaction[]> _rows = [];

    /// <summary>
    /// Only the viewer's transactions are published.
    /// </summary>
    internal IReadOnlyList<PropertyTransaction> For(int faction) => _rows.GetValueOrDefault(faction) ?? [];

    /// <summary>
    /// Record one completed transfer from both perspectives.
    /// </summary>
    internal void Transfer(World world, int from, int to, string name, long amount, PropertyTransactionKind kind)
    {
        if (world.Settings.Server is null || amount <= 0 || from == to) return;

        Record(world, from, kind, name, -amount);
        Record(world, to, kind, name, amount);
    }

    /// <summary>
    /// Prepend a payment without retaining a reference to the site, lease or town.
    /// </summary>
    internal void Record(World world, int faction, PropertyTransactionKind kind, string name, long amount)
    {
        if (world.Settings.Server is null || amount == 0) return;

        var previous = _rows.GetValueOrDefault(faction) ?? [];
        int count = Math.Min(previous.Length, Capacity - 1);
        var next = new PropertyTransaction[count + 1];
        next[0] = new PropertyTransaction(world.GameHours, kind, name, amount);
        Array.Copy(previous, 0, next, 1, count);
        _rows[faction] = next;
    }

    /// <summary>
    /// Convert session indices to persistent faction ids for save capture.
    /// </summary>
    internal Dictionary<string, PropertyTransaction[]> Snapshot(PopulationData data)
    {
        Dictionary<string, PropertyTransaction[]> saved = [];
        foreach (var (index, rows) in _rows) saved[HouseReclaims.IdOf(data, index)] = rows;

        return saved;
    }

    /// <summary>
    /// Restore receipts without replaying money transfers or notifications.
    /// </summary>
    internal void Restore(PopulationData data, SavedPropertyUpkeep? saved)
    {
        _rows.Clear();
        if (saved is null) return;

        foreach (var (id, rows) in saved.Ledger)
        {
            int index = data.FactionIndex(id);
            if (index < 0 || rows is null) continue;

            _rows[index] = [.. rows.Where(Valid).Take(Capacity)];
        }
    }

    /// <summary>
    /// Reject unusable times, categories and deductions from malformed save entries.
    /// </summary>
    static bool Valid(PropertyTransaction? row) =>
        row is { Name: not null, Withheld: >= 0 } && Enum.IsDefined(row.Kind) && double.IsFinite(row.Hours)
        && row.Amount != 0 && row.Withheld <= Math.Max(0, row.Amount);
}
