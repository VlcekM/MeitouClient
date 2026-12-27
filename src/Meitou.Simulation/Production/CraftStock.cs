namespace Meitou.Simulation.Production;

/// <summary>
/// Stock held by machines in a settlement, including input sections, storage and finished output.
/// </summary>
sealed class CraftStock(IReadOnlyDictionary<string, int> previous)
{
    /// <summary>
    /// Reused for counting. Published snapshots never reference this dictionary.
    /// </summary>
    readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <summary>
    /// The machines in this settlement that can contribute stock, in registry order.
    /// </summary>
    internal List<Machine> Machines { get; } = [];

    /// <summary>
    /// The last published totals, shared by the settlement's benches until a quantity changes.
    /// </summary>
    internal IReadOnlyDictionary<string, int> Totals { get; private set; } = previous;

    /// <summary>
    /// The slots and inventories counted by <see cref="AddMachine"/> are fixed at machine creation.
    /// </summary>
    internal static bool CanHoldStock(Machine machine) =>
        machine.Inputs.Length != 0 || machine.Output is not null || machine.Storage is not null || machine.Craft is not null;

    /// <summary>
    /// Reads the current quantities and publishes a new dictionary only when they differ.
    /// </summary>
    internal void Recount()
    {
        _counts.Clear();
        foreach (var machine in Machines) AddMachine(machine);

        if (_counts.Count == Totals.Count && SameCounts()) return;

        Totals = new Dictionary<string, int>(_counts, StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether every positive quantity matches the previous count.
    /// </summary>
    bool SameCounts()
    {
        foreach (var (item, count) in _counts)
        {
            if (Totals.GetValueOrDefault(item) != count) return false;
        }

        return true;
    }

    /// <summary>
    /// Adds the items held by this machine. Input levels track fractional consumption within whole items.
    /// </summary>
    void AddMachine(Machine machine)
    {
        foreach (var slot in machine.Inputs)
        {
            Add(slot.Item, slot.Count);
            foreach (var stray in slot.Strays) Add(stray.Item, stray.Count);
        }

        if (machine.Output is { } output) Add(output.Recipe.Item, output.Count);

        if (machine.Storage is { } storage)
        {
            foreach (var item in storage.Items) Add(item.Record, item.Quantity);
        }

        if (machine.Craft is { } craft)
        {
            foreach (var item in craft.Done) Add(item.Record, item.Quantity);
        }
    }

    /// <summary>
    /// Counts only occupied slots and caps a settlement's total at the largest bill target.
    /// </summary>
    void Add(string record, int count)
    {
        if (count <= 0 || record.Length == 0) return;

        _counts[record] = (int)Math.Min((long)_counts.GetValueOrDefault(record) + count, int.MaxValue);
    }
}
