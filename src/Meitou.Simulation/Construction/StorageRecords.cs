using Meitou.Data;
using Meitou.Data.Gameplay.Construction;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Storage rules for inn chests and shop containers, read once per record id while <see cref="GameDatabase.Version"/> stands. The building and
/// its linked functionality change only when the version does. Each system owns its cache and reads it on one thread at a time.
/// </summary>
internal sealed class StorageRecords
{
    /// <summary>
    /// The database and its version <see cref="_storage"/> was read from (null: none yet).
    /// </summary>
    (GameDatabase? Db, int Version) _readFrom;

    /// <summary>
    /// The rules by record id, including null for a record without functionality or inventory.
    /// </summary>
    readonly Dictionary<string, MachineData?> _storage = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="record"/> of <paramref name="db"/> makes a storage chest or container: what <see cref="MachineData.From"/> says of it.
    /// </summary>
    public bool IsStorage(GameDatabase db, GameRecord record) => Data(db, record) is { IsStorage: true };

    /// <summary>
    /// The machine and storage rules of <paramref name="record"/> in <paramref name="db"/>.
    /// </summary>
    public MachineData? Data(GameDatabase db, GameRecord record)
    {
        if (!ReferenceEquals(_readFrom.Db, db) || _readFrom.Version != db.Version)
        {
            _storage.Clear();
            _readFrom = (db, db.Version);
        }

        if (_storage.TryGetValue(record.StringId, out var data)) return data;

        return _storage[record.StringId] = MachineData.From(db, record);
    }
}
