namespace Meitou.Simulation.Production;

/// <summary>
/// Stock held by machines in a settlement, including input sections, storage and finished output.
/// </summary>
internal static class CraftStock
{
    /// <summary>
    /// Adds the items held by this machine. Input levels track fractional consumption within whole items.
    /// </summary>
    internal static void AddMachine(Dictionary<string, int> stock, Machine machine)
    {
        void Add(string record, int count)
        {
            if (count <= 0 || record.Length == 0) return;
            stock[record] = (int)Math.Min((long)stock.GetValueOrDefault(record) + count, int.MaxValue);
        }

        foreach (var slot in machine.Inputs)
        {
            Add(slot.Item, slot.Count);
            foreach (var stray in slot.Strays) Add(stray.Item, stray.Count);
        }

        if (machine.Output is { } output) Add(output.Recipe.Item, output.Count);
        if (machine.Storage is { } storage)
            foreach (var item in storage.Items) Add(item.Record, item.Quantity);
        if (machine.Craft is { } craft)
            foreach (var item in craft.Done) Add(item.Record, item.Quantity);
    }
}
