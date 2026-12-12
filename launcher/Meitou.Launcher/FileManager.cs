using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Meitou.Launcher;

/// <summary>
/// Shows folders in the system file manager.
/// </summary>
static class FileManager
{
    /// <summary>
    /// Opens <paramref name="folder"/> in the file manager. The plain path, not a <c>file://</c> URI: Windows resolves a URI's
    /// percent-encoded UTF-8 by the ANSI code page, so a folder with a non-ASCII name (a Czech user name in the data folder) is not found
    /// and nothing opens.
    /// </summary>
    public static Task<bool> OpenFolderAsync(TopLevel top, string folder) =>
        top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
}
