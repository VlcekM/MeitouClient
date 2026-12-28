using Meitou.Data.Fcs;

namespace Meitou.Data.Save;

/// <summary>
/// Item fields held for the save writer. Only the captured values are read there, never the source record or the contents list.
/// </summary>
public sealed class PendingItemFields
{
    /// <summary>
    /// The detached item records and their captured values in inventory order.
    /// </summary>
    readonly List<(FcsRecord Record, SaveItem Item, bool Fresh)> _items = [];

    /// <summary>
    /// Queues a record once its source keys have been copied, or a fresh one without source keys.
    /// </summary>
    internal void Add(FcsRecord record, SaveItem item, bool fresh) => _items.Add((record, item, fresh));

    /// <summary>
    /// Writes the held fields before ownership is resolved across platoons.
    /// </summary>
    public void Finish()
    {
        foreach (var (record, item, fresh) in _items) SaveInventory.WriteItemFields(record, item, fresh);
        _items.Clear();
    }
}
