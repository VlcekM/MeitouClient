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
    readonly List<(FcsRecord Record, SaveItem Item)> _items = [];

    /// <summary>
    /// A record already awaiting fields cannot be taken again, even if a second inventory links the same id.
    /// </summary>
    readonly HashSet<FcsRecord> _queued = [];

    /// <summary>
    /// Allows the writer to refill item records in an exclusively owned deep copy. The source inventories must be outside that copy.
    /// </summary>
    public bool ReuseDetachedRecords { get; init; }

    /// <summary>
    /// Scratch for each inventory in this batch, private to the capturing worker.
    /// </summary>
    internal SaveInventory.InventoryRecords Records { get; } = new();

    /// <summary>
    /// Whether this batch can refill a removed inventory record without changing another item's snapshot.
    /// </summary>
    internal bool CanReuse(FcsRecord record) =>
        ReuseDetachedRecords && record.RecordType == FcsRecordType.InventoryItemState && !_queued.Contains(record);

    /// <summary>
    /// Queues a record once its source keys have been copied, or a fresh one without source keys.
    /// </summary>
    internal void Add(FcsRecord record, SaveItem item)
    {
        if (ReuseDetachedRecords) _queued.Add(record);
        _items.Add((record, item));
    }

    /// <summary>
    /// Writes the held fields before ownership is resolved across platoons.
    /// </summary>
    public void Finish()
    {
        foreach (var (record, item) in _items) SaveInventory.WriteItemFields(record, item);
        _items.Clear();
        _queued.Clear();
    }
}
