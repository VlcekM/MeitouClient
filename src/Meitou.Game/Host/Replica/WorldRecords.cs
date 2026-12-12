using System.Collections.Concurrent;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The records a server's frames name, as a replica finds them: the game data's, and the building states of the level data (a zone's own records, which
/// the world's ruins and town buildings point at). Found states are kept; any thread.
/// </summary>
sealed class WorldRecords(GameDatabase database, WorldLevelData levels) : IWireRecords
{
    /// <summary>
    /// The level states found so far (null: none by that id).
    /// </summary>
    readonly ConcurrentDictionary<string, GameRecord?> _states = new(StringComparer.Ordinal);

    /// <summary>
    /// The crops of the game data's FARM_DATA records (a farm crosses the wire as the id of its crop).
    /// </summary>
    readonly DatabaseRecords _database = new(database);

    /// <inheritdoc/>
    public GameRecord? Find(string stringId) => database.Find(stringId) ?? _states.GetOrAdd(stringId, FindState);

    /// <inheritdoc/>
    public Meitou.Data.Gameplay.Construction.FarmData? FindFarm(string stringId) => _database.FindFarm(stringId);

    /// <summary>
    /// The state with the string id <paramref name="stringId"/> in some zone's records, or null.
    /// </summary>
    GameRecord? FindState(string stringId)
    {
        foreach (var zone in levels.Zones.Values)
        {
            if (zone.Find(stringId) is { } found) return found;
        }

        return null;
    }
}
