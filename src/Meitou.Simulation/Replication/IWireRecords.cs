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
}
