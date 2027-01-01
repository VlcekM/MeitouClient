using System.Globalization;
using System.Runtime.InteropServices;
using Meitou.Simulation.Items;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Production;

/// <summary>
/// Stock held by machines in a settlement, including input sections, storage and finished output, and what its people carry of it.
/// </summary>
sealed class CraftStock(IReadOnlyDictionary<string, int> previous, IReadOnlyDictionary<string, int>? previousGraded = null)
{
    /// <summary>
    /// Totals before capping, so removing units from a stack above the bill limit restores the correct quantity.
    /// </summary>
    readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);

    /// <summary>
    /// Graded totals for weapons, armour, crossbows and limbs, keyed by <see cref="GradeKey"/>.
    /// </summary>
    readonly Dictionary<string, long> _gradedCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Positive stacks in machine order. Slots, item quantities and the lists themselves can change between checks without a version bump.
    /// </summary>
    readonly List<(string Record, int Count)> _stacks = [];

    /// <summary>
    /// Positive graded stacks in machine order. Keep the published key while its record and grade match.
    /// </summary>
    readonly List<(string Record, int Grade, string Key, int Count)> _gradedStacks = [];

    /// <summary>
    /// The next positive stack of this pass.
    /// </summary>
    int _seen;

    /// <summary>
    /// The next positive graded stack of this pass.
    /// </summary>
    int _seenGraded;

    /// <summary>
    /// A stack appeared, disappeared or changed record. Rebuild in first-occurrence order for the next published dictionary.
    /// </summary>
    bool _rebuild;

    /// <summary>
    /// A changed quantity can affect the published totals even when every record is still in place.
    /// </summary>
    bool _changed;

    /// <summary>
    /// A graded stack appeared, disappeared or changed key.
    /// </summary>
    bool _rebuildGraded;

    /// <summary>
    /// A graded stack quantity changed.
    /// </summary>
    bool _changedGraded;

    /// <summary>
    /// The machines in this settlement that can contribute stock, in registry order.
    /// </summary>
    internal List<Machine> Machines { get; } = [];

    /// <summary>
    /// What the settlement's stock bills make, by record, listed anew for each count.
    /// </summary>
    internal HashSet<string> Stocked { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The stacks of it the settlement's people carry, listed anew for each count (<see cref="CraftBillStocks"/>).
    /// </summary>
    internal List<ItemInstance> Carried { get; } = [];

    /// <summary>
    /// The last published totals, shared by the settlement's benches until a quantity changes.
    /// </summary>
    internal IReadOnlyDictionary<string, int> Totals { get; private set; } = previous;

    /// <summary>
    /// The last published graded totals, keyed by <see cref="GradeKey"/>, shared by the settlement's benches until a graded quantity changes.
    /// </summary>
    internal IReadOnlyDictionary<string, int> GradedTotals { get; private set; } = previousGraded ?? new Dictionary<string, int>();

    /// <summary>
    /// Key combining an item record id with its <see cref="ShopQuality"/> grade (<c>0..5</c>).
    /// </summary>
    internal static string GradeKey(string record, int grade) => record + "|" + grade.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The slots and inventories counted by <see cref="AddMachine"/> are fixed at machine creation.
    /// </summary>
    internal static bool CanHoldStock(Machine machine) =>
        machine.Inputs.Length != 0 || machine.Output is not null || machine.Storage is not null || machine.Craft is not null;

    /// <summary>
    /// Reads the current quantities and publishes new dictionaries only when they differ.
    /// </summary>
    internal void Recount()
    {
        _seen = 0;
        _seenGraded = 0;
        _rebuild = false;
        _changed = false;
        _rebuildGraded = false;
        _changedGraded = false;

        foreach (var machine in Machines) AddMachine(machine);
        foreach (var item in Carried) AddItem(item);

        if (_seen < _stacks.Count)
        {
            _stacks.RemoveRange(_seen, _stacks.Count - _seen);
            _rebuild = true;
        }

        if (_seenGraded < _gradedStacks.Count)
        {
            _gradedStacks.RemoveRange(_seenGraded, _gradedStacks.Count - _seenGraded);
            _rebuildGraded = true;
        }

        if (_rebuild) Rebuild();
        if (!SameCounts(_counts, Totals, _rebuild, _changed))
        {
            var totals = new Dictionary<string, int>(_counts.Count, StringComparer.Ordinal);
            foreach (var (item, count) in _counts) totals.Add(item, Capped(count));

            Totals = totals;
        }

        if (_rebuildGraded) RebuildGraded();
        if (!SameCounts(_gradedCounts, GradedTotals, _rebuildGraded, _changedGraded))
        {
            var graded = new Dictionary<string, int>(_gradedCounts.Count, StringComparer.Ordinal);
            foreach (var (key, count) in _gradedCounts) graded.Add(key, Capped(count));

            GradedTotals = graded;
        }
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
    /// Rebuilds the graded counts from <see cref="_gradedStacks"/>.
    /// </summary>
    void RebuildGraded()
    {
        _gradedCounts.Clear();
        foreach (var stack in _gradedStacks) CollectionsMarshal.GetValueRefOrAddDefault(_gradedCounts, stack.Key, out _) += stack.Count;
    }

    /// <summary>
    /// Whether every positive quantity matches the previous published dictionary.
    /// </summary>
    static bool SameCounts(Dictionary<string, long> counts, IReadOnlyDictionary<string, int> published, bool rebuild, bool changed)
    {
        if (counts.Count != published.Count) return false;
        if (!rebuild && !changed) return true;

        foreach (var (item, count) in counts)
        {
            if (published.GetValueOrDefault(item) != Capped(count)) return false;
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
            foreach (var item in storage.Items) AddItem(item);
        }

        if (machine.Craft is { } craft)
        {
            foreach (var item in craft.Done) AddItem(item);
        }
    }

    /// <summary>
    /// Counts an inventory or finished item toward both total record stock and, for graded gear, its broad quality grade.
    /// </summary>
    void AddItem(ItemInstance item)
    {
        Add(item.Record, item.Quantity);
        if (item.Quantity <= 0 || item.Record.Length == 0 || !ShopQuality.HasQuality(item.Type)) return;

        int grade = ShopQuality.GradeOf(item.Type, item.GearLevel);
        if (grade >= 0) AddGraded(item.Record, grade, item.Quantity);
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
    /// Tracks graded gear stacks with the same stability optimization as <see cref="Add"/>.
    /// </summary>
    void AddGraded(string record, int grade, int count)
    {
        int index = _seenGraded++;
        if (index == _gradedStacks.Count)
        {
            _gradedStacks.Add((record, grade, GradeKey(record, grade), count));
            _rebuildGraded = true;
            return;
        }

        var old = _gradedStacks[index];
        if (old.Record != record || old.Grade != grade)
        {
            _gradedStacks[index] = (record, grade, GradeKey(record, grade), count);
            _rebuildGraded = true;
            return;
        }

        if (old.Count == count) return;

        _gradedStacks[index] = (record, grade, old.Key, count);
        if (_rebuildGraded) return;

        CollectionsMarshal.GetValueRefOrNullRef(_gradedCounts, old.Key) += count - old.Count;
        _changedGraded = true;
    }

    /// <summary>
    /// The largest bill target is the most a bench needs to see.
    /// </summary>
    static int Capped(long count) => (int)Math.Min(count, int.MaxValue);
}
