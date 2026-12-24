using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// An item of a machine's window as a sale takes it straight out of there (<see cref="Trading.SellItem.Site"/>): <see cref="Item"/> lies in
/// <see cref="From"/> as <see cref="Token"/>. A storage or bench grid is the machine's own; an output or an input, which the machine keeps as a list
/// or a count, is a grid of its one item, written back with <see cref="Settle"/>.
/// </summary>
sealed class MachineGoods
{
    /// <summary>
    /// Takes the sold units off the machine's output or input; null for its grid, which the sale takes from itself.
    /// </summary>
    readonly Action<int>? _take;

    /// <summary>
    /// The item's units before the sale.
    /// </summary>
    readonly int _units;

    /// <summary>
    /// The inventory the item lies in.
    /// </summary>
    public Inventory From { get; }

    /// <summary>
    /// The item's place in <see cref="From"/>.
    /// </summary>
    public InventoryItemToken Token { get; }

    /// <summary>
    /// The item.
    /// </summary>
    public ItemInstance Item { get; }

    /// <summary>
    /// The item at <paramref name="index"/> of the grid <paramref name="from"/>.
    /// </summary>
    MachineGoods(Inventory from, int index, Action<int>? take)
    {
        var item = from.Items[index];
        (From, Item, _units, _take) = (from, item, item.Quantity, take);
        Token = new(index, item.Record, item.Section, item.X, item.Y, item.Quantity, item.Quality);
    }

    /// <summary>
    /// The item <paramref name="token"/> names in the window of <paramref name="m"/>, found as a lift finds it (<see cref="LiftItem"/>): in the grid
    /// by its cell, whatever its section; in the output or an input by its record alone, as the units there change while the bench works. Null when it
    /// is no longer there.
    /// </summary>
    internal static MachineGoods? Find(Machine m, InventoryItemToken token, ItemFactory items)
    {
        if (token.Section == "main")
        {
            return m.Storage is { } storage && !m.Closed && HeldItems.Find(storage.Items, token, section: false) is { } stored
                ? new(storage, storage.Items.IndexOf(stored), null) : null;
        }

        if (token.Section == "out" && m.Craft is { } craft)
        {
            if (craft.Done.ElementAtOrDefault(token.Index) is not { } made || made.Record != token.Record) return null;

            int all = made.Quantity;
            return Laid(made, sold =>
            {
                if (sold == all) craft.Done.Remove(made);
            });
        }

        if (HeldItems.StrayInput(m, token) is { } left)
        {
            return Counted(items, token.Record, left.Strays.Find(s => s.Item == token.Record)!.Count,
                sold => left.TakeStray(token.Record, sold));
        }

        if (token.Section == "out")
        {
            return m.Output is { } output && output.Recipe.Item == token.Record
                ? Counted(items, token.Record, output.Count, sold => output.Count -= sold) : null;
        }

        int k = HeldItems.InputIndex(token.Section);
        return k >= 0 && k < m.Inputs.Length && m.Inputs[k] is var input && input.Item == token.Record
            ? Counted(items, token.Record, input.Count, sold => input.Count -= sold) : null;
    }

    /// <summary>
    /// <paramref name="count"/> units the machine keeps as a count, as an item; null for none.
    /// </summary>
    static MachineGoods? Counted(ItemFactory items, string record, int count, Action<int> take) =>
        count > 0 && items.Create(record, count) is { } unit ? Laid(unit, take) : null;

    /// <summary>
    /// The item in a grid of its own.
    /// </summary>
    static MachineGoods Laid(ItemInstance item, Action<int> take)
    {
        var tray = new Inventory(Math.Max(1, item.Width), Math.Max(1, item.Height));
        (item.Section, item.X, item.Y) = ("main", 0, 0);
        tray.Items.Add(item);
        return new(tray, 0, take);
    }

    /// <summary>
    /// Takes what the sale took out of <see cref="From"/> off the machine's output or input.
    /// </summary>
    internal void Settle() => _take?.Invoke(_units - (From.Items.Contains(Item) ? Item.Quantity : 0));
}
