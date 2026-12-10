namespace Meitou.Simulation.Replication;

/// <summary>
/// Names a code mod's loose sound file so it can travel: a server sends the id, a replica that has the same mod installed finds its own copy
/// (docs/replication.md "World events"). A path never crosses the wire.
/// </summary>
public interface IModSoundAssets
{
    /// <summary>
    /// The id of the file at the full path <paramref name="path"/> (the mod's id and its path under the mod's folder); null when no mod has it.
    /// </summary>
    string? IdOf(string path);

    /// <summary>
    /// The full path of the file <paramref name="id"/> names in this installation; null when the mod is not installed or the id leaves its folder.
    /// </summary>
    string? PathOf(string id);
}
