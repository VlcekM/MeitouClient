using Meitou.Content;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Where the game host keeps its quicksaves (docs/formats/save.md "Autosave and quicksave"). The original saves a quicksave to
/// <c>%LOCALAPPDATA%\kenshi\save\quicksave</c>; Meitou's own is <c>%LOCALAPPDATA%\Meitou\save\quicksave</c> (an engine choice, next to the other Meitou
/// caches), so a Meitou quicksave never replaces the user's save of the original game and the original never meets a save with Meitou's differences.
/// The host's slot name is the original's; the players' (<see cref="PlayerQuicksaveName"/>) is Meitou's own.
/// </summary>
public static class QuickSave
{
    /// <summary>
    /// The slot name the quicksave and quickload events use in the original.
    /// </summary>
    public const string Name = "quicksave";

    /// <summary>
    /// The slot the chat commands <c>/quicksave</c> and <c>/quickload</c> write and read on a server that turns them on
    /// (<see cref="ServerScaling.PlayerQuicksaves"/>, docs/replication.md "Chat"), beside <see cref="Folder"/>: the players' checkpoint and the
    /// host's never overwrite each other.
    /// </summary>
    public const string PlayerQuicksaveName = "player-quicksave";

    /// <summary>
    /// The root of Meitou's saves, the data folder's <c>save</c> (<see cref="DataFolder"/>; a test passes its own).
    /// </summary>
    public static string DefaultRoot => DataFolder.Folder("save");

    /// <summary>
    /// The folder of the quicksave under <paramref name="root"/> (default <see cref="DefaultRoot"/>).
    /// </summary>
    public static string Folder(string? root = null) => Path.Combine(root ?? DefaultRoot, Name);

    /// <summary>
    /// The folder of the players' quicksave slot (<see cref="PlayerQuicksaveName"/>) under <paramref name="root"/> (default
    /// <see cref="DefaultRoot"/>).
    /// </summary>
    public static string PlayerFolder(string? root = null) => Path.Combine(root ?? DefaultRoot, PlayerQuicksaveName);

    /// <summary>
    /// The original's autosave slots, written in turn (<c>autosave0</c> to <c>autosave2</c>).
    /// </summary>
    public const int AutosaveSlots = 3;

    /// <summary>
    /// An autosave slot's name before its number.
    /// </summary>
    const string AutosavePrefix = "autosave";

    /// <summary>
    /// The folder of autosave slot <paramref name="index"/> under <paramref name="root"/> (default <see cref="DefaultRoot"/>).
    /// </summary>
    public static string AutosaveFolder(int index, string? root = null) => Path.Combine(root ?? DefaultRoot, AutosavePrefix + index);

    /// <summary>
    /// Whether <paramref name="name"/> is a slot name the game chooses itself, not the player: <see cref="Name"/>,
    /// <see cref="PlayerQuicksaveName"/> or <c>autosave</c> and a number (<see cref="AutosaveFolder"/>), any case.
    /// </summary>
    public static bool IsGameNamed(string name)
    {
        if (name.Equals(Name, StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals(PlayerQuicksaveName, StringComparison.OrdinalIgnoreCase)) return true;

        return name.Length > AutosavePrefix.Length
            && name.StartsWith(AutosavePrefix, StringComparison.OrdinalIgnoreCase)
            && !name.AsSpan(AutosavePrefix.Length).ContainsAnyExceptInRange('0', '9');
    }
}
