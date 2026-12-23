namespace Meitou.Data.Parity;

/// <summary>
/// What kind of difference between a server's manifest and the client's.
/// </summary>
public enum ModDifferenceKind
{
    /// <summary>
    /// Another build of the game.
    /// </summary>
    Engine,

    /// <summary>
    /// A setting the replica's data depends on is set another way.
    /// </summary>
    Config,

    /// <summary>
    /// The server's code mods changed the game data in ways the client's do not.
    /// </summary>
    CodeEdits,

    /// <summary>
    /// The server loads a file the client does not.
    /// </summary>
    Missing,

    /// <summary>
    /// The client loads a mod the server does not.
    /// </summary>
    Extra,

    /// <summary>
    /// Both load it, with other bytes (the mod is out of date on one side).
    /// </summary>
    Changed,

    /// <summary>
    /// Both load the same mods in another order.
    /// </summary>
    Order,
}

/// <summary>
/// One difference between the server's manifest and the client's (<see cref="ModParityDiff.Compare"/>).
/// </summary>
/// <param name="Kind">What differs.</param>
/// <param name="Subject">The mod's name (core file's name), the setting's key, differing code-mod ids for <see cref="ModDifferenceKind.CodeEdits"/>, or empty.</param>
/// <param name="Server">The server's value for an engine or setting difference, else empty.</param>
/// <param name="Local">The client's value for an engine or setting difference, else empty.</param>
/// <param name="Parts">For <see cref="ModDifferenceKind.Changed"/>: which parts differ (<see cref="ModParityEntry.PartsDifferingFrom"/>); for <see cref="ModDifferenceKind.CodeEdits"/>: the differing code-mod ids.</param>
/// <param name="WorkshopId">The Workshop item of the mod: the server's for a missing or changed one, the client's for an extra one; 0 for none.</param>
/// <param name="IsCode">Whether the mod (either side's copy) is a code mod: it runs C# code.</param>
/// <param name="IsCore">Whether the file is a core file of the game's <c>data</c> folder.</param>
public sealed record ModParityDifference(
    ModDifferenceKind Kind, string Subject, string Server, string Local, IReadOnlyList<string> Parts, ulong WorkshopId, bool IsCode, bool IsCore);
