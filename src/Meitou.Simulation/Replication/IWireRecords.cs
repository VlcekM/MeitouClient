using Meitou.Data;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The game data a reader finds records in: a <see cref="GameRecord"/> crosses the wire as its string id, and the machine that reads it has the same
/// game data (the same game install and mods) and looks it up.
/// </summary>
public interface IWireRecords
{
    /// <summary>
    /// The record with the string id <paramref name="stringId"/>; null when the game data has none.
    /// </summary>
    GameRecord? Find(string stringId);

    /// <summary>
    /// The crop data (<see cref="Meitou.Data.Gameplay.Construction.FarmData"/>) of the FARM_DATA record <paramref name="stringId"/>, made as the machines
    /// make it from the game data (a farm crosses the wire as the id of its crop); null when the game data has none.
    /// </summary>
    Meitou.Data.Gameplay.Construction.FarmData? FindFarm(string stringId) => null;
}

/// <summary>
/// An <see cref="IWireRecords"/> over a <see cref="GameDatabase"/>.
/// </summary>
public sealed class DatabaseRecords(GameDatabase database) : IWireRecords
{
    /// <summary>
    /// The record with the string id <paramref name="stringId"/> in the database.
    /// </summary>
    public GameRecord? Find(string stringId) => database.Find(stringId);

    /// <summary>
    /// The crops made so far, by FARM_DATA id.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Meitou.Data.Gameplay.Construction.FarmData?> _farms = new(StringComparer.Ordinal);

    /// <summary>
    /// The crop data of the FARM_DATA record <paramref name="stringId"/> (made once).
    /// </summary>
    public Meitou.Data.Gameplay.Construction.FarmData? FindFarm(string stringId) => _farms.GetOrAdd(stringId, MakeFarm);

    /// <summary>
    /// Makes the crop data of a FARM_DATA record; null for an id that names none.
    /// </summary>
    Meitou.Data.Gameplay.Construction.FarmData? MakeFarm(string stringId) =>
        database.Find(stringId) is { Type: Meitou.Data.Fcs.FcsRecordType.FarmData } record
            ? Meitou.Data.Gameplay.Construction.FarmData.From(database, record) : null;
}
