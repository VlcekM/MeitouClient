using Meitou.Data;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Whether a BUILDING record makes a storage chest or container (<see cref="MachineData.IsStorage"/>), read once per record id for a database as long
/// as its <see cref="GameDatabase.Version"/> stands: a record and the functionality record it links to change only when the version does. One
/// thread at a time (the inn rentals' commands, steps and views, all serial).
/// </summary>
internal sealed class StorageRecords
{
    /// <summary>
    /// The database and its version <see cref="_storage"/> was read from (null: none yet).
    /// </summary>
    (GameDatabase? Db, int Version) _readFrom;

    /// <summary>
    /// Whether each record read so far makes a storage, by record id.
    /// </summary>
    readonly Dictionary<string, bool> _storage = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="record"/> of <paramref name="db"/> makes a storage chest or container: what <see cref="MachineData.From"/> says of it.
    /// </summary>
    public bool IsStorage(GameDatabase db, GameRecord record)
    {
        if (!ReferenceEquals(_readFrom.Db, db) || _readFrom.Version != db.Version)
        {
            _storage.Clear();
            _readFrom = (db, db.Version);
        }

        if (_storage.TryGetValue(record.StringId, out bool storage)) return storage;

        return _storage[record.StringId] = MachineData.From(db, record) is { IsStorage: true };
    }
}
