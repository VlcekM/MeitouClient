using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Meitou.Content;
using Meitou.Data.Save;
using Meitou.Game.Multiplayer;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Host;

/// <summary>
/// The one step that hides a feedback report's uploaded copies (docs/feedback.md "Feedback"): the user name (<see cref="UserName"/>), then every
/// save name the player chose, as <c>&lt;save-1a2b3c4d&gt;</c>. A save name is found where a path runs under a save root (<see
/// cref="SaveModList.Roots"/>: Meitou's, the install's, the original's per-user ones), in the save folders the run used outside them, after
/// <c>--load</c> as typed, and in the lines of earlier versions that named a save without its folder; a playthrough folder is hidden like a slot.
/// The local files are never changed: only the text handed to <see cref="Hide"/>.
/// </summary>
sealed partial class SaveNames
{
    #region Hiding

    /// <summary>
    /// Whether a name is a hosted save's as the game names it (<see cref="HostedServerStop.HostedNameTest"/>).
    /// </summary>
    readonly Func<string, bool> _hostedName;

    /// <summary>
    /// This report's own key for the hash: lines about one save match within the report, and a common name can't be looked up from its hash.
    /// </summary>
    readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// The save names of <paramref name="install"/>'s save roots as they are on disk now, <paramref name="folders"/> (the save folders the run
    /// used, null entries skipped) and <paramref name="loadArgument"/> (<c>--load</c>'s folder as typed, null without one). Reads the disk and the
    /// language: call it on the frame thread; <see cref="Hide"/> runs on any thread.
    /// </summary>
    public SaveNames(GameInstall install, IEnumerable<string?> folders, string? loadArgument)
    {
        string[] roots = [.. SaveModList.Roots(install).Select(r => FullPath(r.Folder)).OfType<string>()];
        _hostedName = HostedServerStop.HostedNameTest();
        _roots = RootForms(roots);
        _known = KnownPaths(roots);
        _named = [.. OutsideFolders(roots, folders), .. LoadArgument(loadArgument)];
    }

    /// <summary>
    /// <paramref name="text"/> with the user name hidden (<see cref="UserName.Hide"/>) and each save name the player chose written as its hash;
    /// the names the game chose stay (<see cref="GameNamed"/>).
    /// </summary>
    public string Hide(string text)
    {
        text = UserName.Hide(text);
        foreach (var (shown, hidden) in _named) text = text.Replace(shown, hidden, StringComparison.OrdinalIgnoreCase);
        foreach (string root in _roots) text = HideUnder(text, root);
        foreach (var form in BareForms) text = form.Replace(text, HideBare);
        return text;
    }

    /// <summary>
    /// <paramref name="name"/> as the report shows it: itself when the game chose it (<see cref="GameNamed"/>), else its hash.
    /// </summary>
    string HiddenName(string name) => GameNamed(name) ? name : Hash(name);

    /// <summary>
    /// Whether the game chose <paramref name="name"/>, not the player: the quicksave, an autosave (<see cref="QuickSave.IsGameNamed"/>) or a
    /// hosted game's save (<see cref="HostedServerStop.HostedNameTest"/>). These stay readable for debugging.
    /// </summary>
    bool GameNamed(string name) => QuickSave.IsGameNamed(name) || _hostedName(name);

    /// <summary>
    /// <paramref name="name"/>'s hash: <c>&lt;save-</c>, the first 4 bytes of its HMAC-SHA-256 under this report's key in lower-case hex (the
    /// name upper-cased first, as save folders ignore case), <c>&gt;</c>.
    /// </summary>
    string Hash(string name)
    {
        byte[] hash = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(name.ToUpperInvariant()));
        return string.Concat("<save-", Convert.ToHexStringLower(hash.AsSpan(0, 4)), ">");
    }

    /// <summary>
    /// <paramref name="path"/> made full without a trailing separator; null when it is not a usable path.
    /// </summary>
    static string? FullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    #endregion

    #region Paths under the save roots

    /// <summary>
    /// The characters that end a save path not found on disk: those no save name holds (<see cref="SaveCatalog.ValidateName"/>) but the
    /// separators, and line ends. Such a path is hidden part by part up to there, failing closed.
    /// </summary>
    static readonly SearchValues<char> UnknownEnds = SearchValues.Create(":*?\"<>|\r\n\t");

    /// <summary>
    /// The save roots as the hidden text shows them (<see cref="UserName.Hide"/>), each with a trailing separator, in both slash directions,
    /// longest first.
    /// </summary>
    readonly string[] _roots;

    /// <summary>
    /// The slots and playthrough folders on disk, as paths under their root with <c>/</c> between the parts (a slot marked), longest first: a
    /// name with spaces is matched whole.
    /// </summary>
    readonly (string Path, bool Slot)[] _known;

    /// <summary>
    /// <paramref name="text"/> with the save path after each <paramref name="root"/> hidden.
    /// </summary>
    string HideUnder(string text, string root)
    {
        int at = text.IndexOf(root, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return text;

        var hidden = new StringBuilder(text.Length);
        int from = 0;
        while (at >= 0)
        {
            int start = at + root.Length;
            hidden.Append(text, from, start - from);
            from = start + AppendPathAt(text, start, hidden);
            at = text.IndexOf(root, from, StringComparison.OrdinalIgnoreCase);
        }

        hidden.Append(text, from, text.Length - from);
        return hidden.ToString();
    }

    /// <summary>
    /// Appends the hidden form of the save path starting at <paramref name="start"/> to <paramref name="hidden"/>; the characters it covers. A
    /// slot on disk ends it (what follows is the save's own files); after a playthrough folder on disk the path goes on; a path not on disk is
    /// hidden up to the first of <see cref="UnknownEnds"/>.
    /// </summary>
    int AppendPathAt(string text, int start, StringBuilder hidden)
    {
        var (length, slot) = KnownAt(text, start) ?? (UnknownAt(text, start), true);
        AppendParts(text.AsSpan(start, length), hidden);
        int end = start + length;
        if (slot || end >= text.Length || text[end] is not ('\\' or '/')) return length;

        hidden.Append(text[end]);
        return length + 1 + AppendPathAt(text, end + 1, hidden);
    }

    /// <summary>
    /// Appends <paramref name="path"/> with each part hidden (<see cref="HiddenName"/>) and its separators kept.
    /// </summary>
    void AppendParts(ReadOnlySpan<char> path, StringBuilder hidden)
    {
        while (!path.IsEmpty)
        {
            int sep = path.IndexOfAny('\\', '/');
            var part = sep < 0 ? path : path[..sep];
            if (!part.IsEmpty) hidden.Append(HiddenName(part.ToString()));
            if (sep < 0) return;

            hidden.Append(path[sep]);
            path = path[(sep + 1)..];
        }
    }

    /// <summary>
    /// The longest slot or playthrough path on disk written at <paramref name="start"/> and ending there as a name ends (<see cref="EndsName"/>),
    /// with its length; null for none.
    /// </summary>
    (int Length, bool Slot)? KnownAt(string text, int start)
    {
        foreach (var (known, slot) in _known)
        {
            if (MatchesAt(text, start, known) && EndsName(text, start + known.Length)) return (known.Length, slot);
        }

        return null;
    }

    /// <summary>
    /// The length of a save path not on disk at <paramref name="start"/>: up to the first of <see cref="UnknownEnds"/>, less the spaces and
    /// punctuation that close a sentence or a quote.
    /// </summary>
    static int UnknownAt(string text, int start)
    {
        int end = text.AsSpan(start).IndexOfAny(UnknownEnds);
        end = end < 0 ? text.Length : start + end;
        while (end > start && text[end - 1] is ' ' or '.' or ',' or ';' or ')' or '\'') end--;
        return end - start;
    }

    /// <summary>
    /// Whether <paramref name="known"/> (parts split by <c>/</c>) is written at <paramref name="start"/>, any case, either slash.
    /// </summary>
    static bool MatchesAt(string text, int start, string known)
    {
        if (text.Length - start < known.Length) return false;

        for (int i = 0; i < known.Length; i++)
        {
            char c = text[start + i];
            bool same = known[i] == '/' ? c is '/' or '\\' : char.ToUpperInvariant(c) == char.ToUpperInvariant(known[i]);
            if (!same) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a save name may end before <paramref name="at"/>: the text ends, a separator or a character no name holds follows, a closing
    /// quote, bracket or comma, a full stop ending the sentence, or a space before what the game's lines print after a folder (<c> (</c>,
    /// <c> --</c>). Any other space may go on the name (a longer one no longer on disk), so the path is then hidden as one not on disk.
    /// </summary>
    static bool EndsName(string text, int at)
    {
        if (at >= text.Length) return true;

        char c = text[at];
        if (c is '\\' or '/' or ':' or '"' or '\'' or ')' or ',' or ';' or '\r' or '\n' or '\t') return true;
        if (c == '.') return at + 1 >= text.Length || char.IsWhiteSpace(text[at + 1]);
        if (c != ' ') return false;

        var rest = text.AsSpan(at + 1);
        return rest is ['(', ..] or ['-', '-', ..];
    }

    /// <summary>
    /// Each of <paramref name="roots"/> as the hidden text shows it with a trailing separator, in both slash directions, longest first.
    /// </summary>
    static string[] RootForms(string[] roots) =>
        [.. roots
            .Select(r => UserName.Hide(r))
            .SelectMany(r => new[] { r + '\\', r.Replace('\\', '/') + '/' })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(r => r.Length)];

    /// <summary>
    /// The slots under <paramref name="roots"/> (<see cref="SaveCatalog.Scan"/>, the first root Meitou's own) and the playthrough folders in the
    /// first, as paths under their root with <c>/</c> between the parts, longest first.
    /// </summary>
    static (string Path, bool Slot)[] KnownPaths(string[] roots)
    {
        if (roots.Length == 0) return [];

        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string group in SaveCatalog.ScanGroups(roots[0])) known[group] = false;
        foreach (var slot in SaveCatalog.Scan(roots[0], roots[1..]))
        {
            foreach (string root in roots)
            {
                if (SaveCatalog.IsUnder(root, slot.Folder)) known[Path.GetRelativePath(root, slot.Folder).Replace('\\', '/')] = true;
            }
        }

        return [.. known.Select(k => (k.Key, k.Value)).OrderByDescending(k => k.Key.Length)];
    }

    #endregion

    #region Named folders and lines

    /// <summary>
    /// The lines of earlier versions that named a save without its folder (Continue's pick, the main menu scene's save), the name in the group
    /// <c>name</c> after the group <c>pre</c>. This version prints the folder there.
    /// </summary>
    static readonly Regex[] BareForms = [ContinueLine(), SceneLine(), SceneFailedLine()];

    /// <summary>
    /// The save folders the run used outside every root and <c>--load</c>'s folder as typed, as the hidden text shows them (both slash
    /// directions), each with its hidden form (the last part hashed), longest first within each kind.
    /// </summary>
    readonly (string Shown, string Hidden)[] _named;

    /// <summary>
    /// A line of <see cref="BareForms"/> with its save name hidden.
    /// </summary>
    string HideBare(Match m) => m.Groups["pre"].Value + HiddenName(m.Groups["name"].Value);

    /// <summary>
    /// <paramref name="folders"/> that lie under none of <paramref name="roots"/>, as the hidden text shows them, each with its last part hidden.
    /// </summary>
    IEnumerable<(string Shown, string Hidden)> OutsideFolders(string[] roots, IEnumerable<string?> folders)
    {
        var outside = new List<(string Shown, string Hidden)>();
        foreach (string? given in folders)
        {
            if (given is null || FullPath(given) is not { } folder || roots.Any(r => SaveCatalog.IsUnder(r, folder))) continue;

            outside.AddRange(WithLastPartHidden(folder, ""));
        }

        return outside.DistinctBy(f => f.Shown, StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.Shown.Length);
    }

    /// <summary>
    /// <c>--load</c> and its folder as typed (the log's header and <c>--load</c>'s errors print it so), with the folder's last part hidden; none
    /// for no argument.
    /// </summary>
    IEnumerable<(string Shown, string Hidden)> LoadArgument(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument)) return [];

        return WithLastPartHidden(Path.TrimEndingDirectorySeparator(argument), "--load ");
    }

    /// <summary>
    /// <paramref name="prefix"/> and <paramref name="folder"/> as the hidden text shows them, and the same with the folder's last part hidden, in
    /// both slash directions; none for a root.
    /// </summary>
    (string Shown, string Hidden)[] WithLastPartHidden(string folder, string prefix)
    {
        string name = Path.GetFileName(folder);
        if (name.Length == 0) return [];

        string shown = prefix + UserName.Hide(folder);
        string hidden = prefix + UserName.Hide(folder[..^name.Length] + HiddenName(name));
        return [(shown, hidden), (shown.Replace('\\', '/'), hidden.Replace('\\', '/'))];
    }

    /// <summary>
    /// Continue's pick as earlier versions logged it: <c>continue  name (Meitou, time)</c>.
    /// </summary>
    [GeneratedRegex(@"^(?<pre>continue  )(?<name>[^\\/\r\n]+?)(?= \((?:Meitou|Kenshi|Kenshi user), )", RegexOptions.Multiline)]
    private static partial Regex ContinueLine();

    /// <summary>
    /// The main menu scene's save as earlier versions logged it: <c>(where the squad was in name)</c> ending the line.
    /// </summary>
    [GeneratedRegex(@"(?<pre>\(where the squad was in )(?<name>[^\\/\r\n]+)(?=\)\r?$)", RegexOptions.Multiline)]
    private static partial Regex SceneLine();

    /// <summary>
    /// The main menu scene's unreadable save as earlier versions logged it: <c>title     main menu scene: name did not read (</c>.
    /// </summary>
    [GeneratedRegex(@"^(?<pre>title     main menu scene: )(?<name>[^\\/\r\n]+?)(?= did not read \()", RegexOptions.Multiline)]
    private static partial Regex SceneFailedLine();

    #endregion
}
