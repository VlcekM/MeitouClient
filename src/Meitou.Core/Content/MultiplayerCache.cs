namespace Meitou.Content;

/// <summary>
/// Multiplayer downloads in the configured data directory, shared by the game's and launcher's Settings pages.
/// </summary>
public static class MultiplayerCache
{
    /// <summary>
    /// A separate directory, never the player's mods or Steam's Workshop library.
    /// </summary>
    public const string Folder = "mp-mod-cache";

    /// <summary>
    /// The cache for this data folder.
    /// </summary>
    public static string Root => DataFolder.Folder(Folder);

    /// <summary>
    /// Detach the cache immediately and remove its contents on a worker so large folders cannot block the window.
    /// </summary>
    public static Task ClearAsync()
    {
        if (ModList.SessionMods.Count != 0) throw new IOException("Cache in use.");
        if (!Directory.Exists(Root)) return Task.CompletedTask;

        string retired = DataFolder.Folder($"{Folder}-{Guid.NewGuid():N}");
        Directory.Move(Root, retired);
        return Task.Run(() => Directory.Delete(retired, recursive: true));
    }
}
