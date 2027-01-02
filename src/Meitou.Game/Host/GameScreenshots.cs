using System.Globalization;
using Meitou.Data.Textures;

namespace Meitou.Game.Host;

/// <summary>
/// Where a screenshot goes (docs/game/ui-input.md "Screenshots"): a timestamped PNG in the OS pictures folder's <c>Meitou</c> subfolder
/// (<see cref="PicturesFolder"/>) where the OS provides one, falling back to the original's <c>_screens/screenshot_&lt;n&gt;.png</c> in the install
/// folder with <c>screens.cfg</c>'s <c>count</c> raised. Always PNG (a deliberate departure: the original also writes <c>screens.cfg</c>'s
/// <c>format</c> key as bmp or jpg).
/// </summary>
static class GameScreenshots
{
    /// <summary>
    /// The <c>key=value</c> file in the install folder that holds the screenshot <c>count</c> and <c>multiplier</c>.
    /// </summary>
    public const string ConfigFile = "screens.cfg";

    /// <summary>
    /// The fallback folder in the install when the OS provides no pictures folder.
    /// </summary>
    public const string Folder = "_screens";

    /// <summary>
    /// The OS pictures folder's <c>Meitou</c> subfolder (<c>Pictures/Meitou</c>, or <c>XDG_PICTURES_DIR/Meitou</c> on Linux); null where the OS
    /// gives neither a pictures folder nor a user profile.
    /// </summary>
    public static string? PicturesFolder()
    {
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (pictures.Length == 0)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length == 0) return null;

            pictures = Path.Combine(home, "Pictures");
        }

        return Path.Combine(pictures, "Meitou");
    }

    /// <summary>
    /// A timestamped PNG path in <paramref name="folder"/> (<c>Meitou yyyy-MM-dd HH-mm-ss.png</c>); a second picture within the same second takes
    /// <c> (2)</c>, <c> (3)</c>... rather than replacing the first.
    /// </summary>
    public static string TimestampedPath(string folder)
    {
        string stamp = $"Meitou {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
        string path = Path.Combine(folder, stamp + ".png");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stamp} ({n}).png");
        return path;
    }

    /// <summary>
    /// Creates the parent folder of <paramref name="path"/> and writes RGBA8 <paramref name="pixels"/> as a PNG.
    /// </summary>
    public static void WritePng(string path, int width, int height, byte[] pixels)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        PngWriter.Write(path, width, height, pixels);
    }

    /// <summary>
    /// Writes a screenshot using <paramref name="write"/> into <see cref="PicturesFolder"/>, falling back to <paramref name="root"/>'s
    /// <c>_screens</c> folder when the OS pictures folder is missing or blocked (such as Windows Controlled folder access). Returns the saved path,
    /// or null after logging when both locations fail (#4086).
    /// </summary>
    public static string? Save(string root, Action<string> write) => Save(root, write, PicturesFolder);

    /// <summary>
    /// <see cref="Save(string, Action{string})"/> with an injectable <paramref name="picturesFolder"/> lookup.
    /// </summary>
    internal static string? Save(string root, Action<string> write, Func<string?> picturesFolder)
    {
        if (picturesFolder() is { } folder)
        {
            string primary = TimestampedPath(folder);
            if (TryWrite(primary, write, out var error)) return primary;

            Console.WriteLine($"shot      failed to write {primary} ({error!.Message}); trying install folder");
        }

        string fallback = NextInInstall(root);
        if (TryWrite(fallback, write, out var fallbackError)) return fallback;

        Console.WriteLine($"shot      failed to write {fallback} ({fallbackError!.Message})");
        return null;
    }

    /// <summary>
    /// Runs <paramref name="write"/> for <paramref name="path"/>, capturing filesystem I/O and permission errors.
    /// </summary>
    static bool TryWrite(string path, Action<string> write, out Exception? error)
    {
        try
        {
            write(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex;
            return false;
        }
    }

    /// <summary>
    /// The fallback path in <paramref name="root"/>'s <c>_screens</c> folder; the count in <c>screens.cfg</c> is raised (as the original does).
    /// </summary>
    static string NextInInstall(string root)
    {
        string config = Path.Combine(root, ConfigFile);
        var lines = ReadConfigLines(config);
        int number = (short)AtoI(Get(lines, "count")) + 1;
        Set(lines, "count", number.ToString(CultureInfo.InvariantCulture));
        try
        {
            File.WriteAllLines(config, lines);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return Path.Combine(root, Folder, $"screenshot_{number.ToString(CultureInfo.InvariantCulture)}.png");
    }

    /// <summary>
    /// The <c>multiplier</c> key of <paramref name="root"/>'s <c>screens.cfg</c> (<c>atoi</c>, 1 when absent or below 2): the shot is n times the
    /// window in each direction.
    /// </summary>
    public static int Multiplier(string root) =>
        Math.Max(1, AtoI(Get(ReadConfigLines(Path.Combine(root, ConfigFile)), "multiplier")));

    /// <summary>
    /// The guard band of a tiled shot's tiles: an eighth of the shorter side, at least 16 pixels.
    /// </summary>
    internal static int TileGuard(int width, int height) => Math.Max(16, Math.Min(width, height) / 8);

    /// <summary>
    /// Copies the middle <paramref name="width"/> x <paramref name="height"/> of a drawn tile (<paramref name="guard"/> pixels of guard round it)
    /// into <paramref name="picture"/> at (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    internal static void BlitTile(byte[] tile, int tileWidth, int guard, byte[] picture, int pictureWidth, int x, int y, int width, int height)
    {
        for (int r = 0; r < height; r++)
            tile.AsSpan(((r + guard) * tileWidth + guard) * 4, width * 4).CopyTo(picture.AsSpan(((y + r) * pictureWidth + x) * 4));
    }

    /// <summary>
    /// Reads <paramref name="config"/>'s lines, returning an empty list when the file is missing or cannot be read.
    /// </summary>
    static List<string> ReadConfigLines(string config)
    {
        if (!File.Exists(config)) return [];

        try
        {
            return File.ReadAllLines(config).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// C's <c>atoi</c>: an optional sign and the leading digits, else 0.
    /// </summary>
    public static int AtoI(string? text)
    {
        if (text is null) return 0;
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        bool negative = i < text.Length && text[i] == '-';
        if (i < text.Length && text[i] is '-' or '+') i++;
        long value = 0;
        for (; i < text.Length && text[i] is >= '0' and <= '9' && value < int.MaxValue; i++) value = value * 10 + (text[i] - '0');
        return (int)(negative ? -value : value);
    }

    /// <summary>
    /// The value of <paramref name="key"/> in the <c>key=value</c> lines; null when it is not there.
    /// </summary>
    static string? Get(List<string> lines, string key)
    {
        foreach (var line in lines)
            if (line.Split('=', 2) is [var k, var v] && k.Trim() == key) return v.Trim();
        return null;
    }

    /// <summary>
    /// Sets <paramref name="key"/> to <paramref name="value"/> in the <c>key=value</c> lines, adding the line when it is not there.
    /// </summary>
    static void Set(List<string> lines, string key, string value)
    {
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Split('=', 2) is [var k, _] && k.Trim() == key)
            {
                lines[i] = $"{key}={value}";
                return;
            }
        lines.Add($"{key}={value}");
    }
}