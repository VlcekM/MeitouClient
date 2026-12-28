using System.Runtime.InteropServices;

namespace Meitou.Simulation.Production;

/// <summary>
/// Stock held by machines in a settlement, including input sections, storage and finished output.
/// </summary>
sealed class CraftStock(IReadOnlyDictionary<string, int> previous)
{
    /// <summary>
    /// Totals before capping, so removing units from a stack above the bill limit restores the correct quantity.
    /// </summary>
    readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);

    /// <summary>
    /// Positive stacks in machine order. Slots, item quantities and the lists themselves can change between checks without a version bump.
    /// </summary>
    readonly List<(string Record, int Count)> _stacks = [];

    /// <summary>
    /// The next positive stack of this pass.
    /// </summary>
    int _seen;

    /// <summary>
    /// A stack appeared, disappeared or changed record. Rebuild in first-occurrence order for the next published dictionary.
    /// </summary>
    bool _rebuild;

    /// <summary>
    /// A changed quantity can affect the published totals even when every record is still in place.
    /// </summary>
    bool _changed;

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
        _seen = 0;
        _rebuild = false;
        _changed = false;

        foreach (var machine in Machines) AddMachine(machine);

        if (_seen < _stacks.Count)
        {
            _stacks.RemoveRange(_seen, _stacks.Count - _seen);
            _rebuild = true;
        }

        if (_rebuild) Rebuild();
        if (SameCounts()) return;

        var totals = new Dictionary<string, int>(_counts.Count, StringComparer.Ordinal);
        foreach (var (item, count) in _counts) totals.Add(item, Capped(count));

        Totals = totals;
    }

    /// <summary>
    /// Rebuilds just this settlement from the quantities already read, including the first check after loading.
    /// </summary>
    void Rebuild()
    {
        _counts.Clear();
        foreach (var (item, count) in _stacks) CollectionsMarshal.GetValueRefOrAddDefault(_counts, item, out _) += count;
    }

    /// <summary>
    /// Whether every positive quantity matches the previous count.
    /// </summary>
    bool SameCounts()
    {
        if (_counts.Count != Totals.Count) return false;
        if (!_rebuild && !_changed) return true;

        foreach (var (item, count) in _counts)
        {
            if (Totals.GetValueOrDefault(item) != Capped(count)) return false;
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
    /// Only changed stack quantities require a dictionary lookup when the sequence of records is stable.
    /// </summary>
    void Add(string record, int count)
    {
        if (count <= 0 || record.Length == 0) return;

        int index = _seen++;
        if (index == _stacks.Count)
        {
            _stacks.Add((record, count));
            _rebuild = true;
            return;
        }

        var old = _stacks[index];
        bool same = old.Record == record;
        if (same && old.Count == count) return;

        _stacks[index] = (record, count);
        if (!same) _rebuild = true;
        if (_rebuild) return;

        CollectionsMarshal.GetValueRefOrNullRef(_counts, record) += count - old.Count;
        _changed = true;
    }

    /// <summary>
    /// The largest bill target is the most a bench needs to see.
    /// </summary>
    static int Capped(long count) => (int)Math.Min(count, int.MaxValue);
}
