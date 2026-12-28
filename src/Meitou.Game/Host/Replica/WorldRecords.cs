using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The records a server's frames name, as a replica finds them: the game data's, and the building states of the level data (a zone's own records, which
/// the world's ruins and town buildings point at). The index contains only local records and is read from any thread.
/// </summary>
sealed class WorldRecords(GameDatabase database, WorldLevelData levels) : IWireRecords
{
    /// <summary>
    /// The first local record per id in zone order. Unknown ids never grow the index.
    /// </summary>
    readonly Dictionary<string, GameRecord> _states = Index(levels);

    /// <summary>
    /// The crops of the game data's FARM_DATA records (a farm crosses the wire as the id of its crop).
    /// </summary>
    readonly DatabaseRecords _database = new(database);

    /// <inheritdoc/>
    public GameRecord? Find(string stringId) => database.Find(stringId) ?? _states.GetValueOrDefault(stringId);

    /// <inheritdoc/>
    public Meitou.Data.Gameplay.Construction.FarmData? FindFarm(string stringId) => _database.FindFarm(stringId);

    /// <summary>
    /// Indexes the zones once, preserving the first match when zone-local ids repeat.
    /// </summary>
    static Dictionary<string, GameRecord> Index(WorldLevelData levels)
    {
        var states = new Dictionary<string, GameRecord>(StringComparer.Ordinal);
        foreach (var zone in levels.Zones.Values)
        {
            foreach (var (id, record) in zone.Records) states.TryAdd(id, record);
        }

        return states;
    }
}
