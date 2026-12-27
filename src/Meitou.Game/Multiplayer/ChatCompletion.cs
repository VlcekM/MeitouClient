using System.Text;
using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Tab completion of <c>@</c> names in the chat's draft (docs/replication.md "Chat"): with the caret at the end of a word starting with <c>@</c>, Tab
/// puts the first held seat's name (not this game's own, alphabetical, any case) that starts with what follows the <c>@</c> and a space; Tab again
/// (Shift+Tab back) puts the next one in its place; Down and Up do the same. Any other key ends the cycle. While the caret ends such a word, or a cycle runs
/// among more than one name, the chat shows the names as a drop-down (<see cref="Suggest"/>).
/// </summary>
sealed class ChatCompletion
{
    /// <summary>
    /// The most names the drop-down shows at once.
    /// </summary>
    const int Shown = 6;

    /// <summary>
    /// The names the cycle goes through; empty while no cycle runs.
    /// </summary>
    List<string> _names = [];

    /// <summary>
    /// The index in <see cref="_names"/> of the name put last.
    /// </summary>
    int _index;

    /// <summary>
    /// Where the name put last starts in the draft (just after its <c>@</c> or whisper command) and where it ends with its space (the caret then).
    /// </summary>
    int _start, _end;

    /// <summary>
    /// The display prefix of the active cycle (<c>"@"</c> for mentions, empty for whisper recipients).
    /// </summary>
    string _prefix = "@";

    /// <summary>
    /// Ends the cycle: the next Tab completes the word at the caret afresh.
    /// </summary>
    public void Reset() => _names = [];

    /// <summary>
    /// Tab (<paramref name="backwards"/>: Shift+Tab) in <paramref name="draft"/> with the caret at <paramref name="caret"/>: the next name of the cycle, or
    /// the first of a new one for the <c>@</c> word or <c>/w</c> recipient ending at the caret, among <paramref name="connection"/>'s held seats. False
    /// when the caret ends no such word (Tab is the channel's); true, the draft unchanged, when no name matches.
    /// </summary>
    public bool Complete(StringBuilder draft, ref int caret, bool backwards, ReplicaConnection? connection)
    {
        if (_names.Count > 0 && caret == _end)
        {
            _index = (_index + (backwards ? _names.Count - 1 : 1)) % _names.Count;
            caret = Put(draft, _names[_index]);
            return true;
        }

        if (CompletionStart(draft, caret) is not { } target) return false;

        var names = Matches(draft.ToString(target.Start, caret - target.Start), connection);
        if (names.Count == 0) return true;

        (_names, _index, _start, _end, _prefix) = (names, backwards ? names.Count - 1 : 0, target.Start, caret, target.Prefix);
        caret = Put(draft, _names[_index]);
        return true;
    }

    /// <summary>
    /// The drop-down's names now: the running cycle's (more than one) with the name put last selected, else those the <c>@</c> word or <c>/w</c>
    /// recipient ending at <paramref name="caret"/> would complete to with the first (the next Tab's) selected; none otherwise. At most
    /// <see cref="Shown"/>, scrolled to the selected one.
    /// </summary>
    public ChatSuggestions Suggest(StringBuilder draft, int caret, ReplicaConnection? connection)
    {
        if (_names.Count > 0 && caret == _end) return _names.Count > 1 ? Window(_names, _index, _prefix) : ChatSuggestions.None;
        if (CompletionStart(draft, caret) is not { } target) return ChatSuggestions.None;

        return Window(Matches(draft.ToString(target.Start, caret - target.Start), connection), 0, target.Prefix);
    }

    /// <summary>
    /// At most <see cref="Shown"/> of <paramref name="names"/>, the first of them as early as still shows <paramref name="selected"/>.
    /// </summary>
    static ChatSuggestions Window(List<string> names, int selected, string prefix)
    {
        if (names.Count == 0) return ChatSuggestions.None;

        int first = Math.Clamp(selected - Shown + 1, 0, Math.Max(0, names.Count - Shown));
        return new(names.GetRange(first, Math.Min(Shown, names.Count - first)), selected - first, prefix);
    }

    /// <summary>
    /// Puts <paramref name="name"/> and a space in place of the last name put (or the typed word), when the draft holds it within
    /// <see cref="HubProtocol.MaxChatChars"/>; the caret after it. Quotes multi-word whisper recipients.
    /// </summary>
    int Put(StringBuilder draft, string name)
    {
        string put = _prefix.Length == 0 && name.Contains(' ') ? $"\"{name}\" " : name + " ";
        if (draft.Length - (_end - _start) + put.Length > HubProtocol.MaxChatChars) return _end;

        draft.Remove(_start, _end - _start).Insert(_start, put);
        _end = _start + put.Length;
        return _end;
    }

    /// <summary>
    /// Where a completable <c>@</c> mention or <c>/w</c> recipient starts before <paramref name="caret"/>, with its display prefix; null otherwise.
    /// </summary>
    static (int Start, string Prefix)? CompletionStart(StringBuilder draft, int caret)
    {
        if (WordStart(draft, caret) is { } mentionStart) return (mentionStart, "@");
        if (WhisperStart(draft, caret) is { } whisperStart) return (whisperStart, "");

        return null;
    }

    /// <summary>
    /// Where the word ending at <paramref name="caret"/> starts after its <c>@</c>, when it is one: the <c>@</c> opens the draft or follows a space, and
    /// no space lies between it and the caret. Null otherwise.
    /// </summary>
    static int? WordStart(StringBuilder draft, int caret)
    {
        for (int i = caret - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(draft[i])) return null;
            if (draft[i] == '@') return i == 0 || char.IsWhiteSpace(draft[i - 1]) ? i + 1 : null;
        }

        return null;
    }

    /// <summary>
    /// Where the recipient argument of a leading <c>/w</c>, <c>/whisper</c>, or <c>/tell</c> starts when <paramref name="caret"/> is still inside that
    /// first argument; null otherwise.
    /// </summary>
    static int? WhisperStart(StringBuilder draft, int caret)
    {
        int i = 0;
        while (i < caret && char.IsWhiteSpace(draft[i])) i++;
        if (i >= caret || draft[i] != '/') return null;

        int cmdStart = i;
        while (i < caret && !char.IsWhiteSpace(draft[i])) i++;
        if (i >= caret) return null;

        string cmd = draft.ToString(cmdStart, i - cmdStart);
        if (!cmd.Equals("/w", StringComparison.OrdinalIgnoreCase)
            && !cmd.Equals("/whisper", StringComparison.OrdinalIgnoreCase)
            && !cmd.Equals("/tell", StringComparison.OrdinalIgnoreCase))
            return null;

        while (i < caret && char.IsWhiteSpace(draft[i])) i++;
        int argStart = i;
        for (int j = argStart; j < caret; j++)
        {
            if (char.IsWhiteSpace(draft[j]) || draft[j] == '"') return null;
        }

        return argStart;
    }

    /// <summary>
    /// The held seats' names (<see cref="Names"/>) that start with <paramref name="typed"/>, any case.
    /// </summary>
    static List<string> Matches(string typed, ReplicaConnection? connection) =>
        [.. Names(connection).Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// The names of the seats held on <paramref name="connection"/>'s server as of its latest snapshot, but the server's and this game's own, each once,
    /// alphabetical (any case).
    /// </summary>
    static IEnumerable<string> Names(ReplicaConnection? connection)
    {
        int own = connection?.Welcome?.Seat ?? -1;
        return ChatPings.HeldSeats(connection)
            .Where(s => s.Seat != own)
            .Select(static s => s.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The chat's name completion drop-down (<see cref="ChatCompletion.Suggest"/>): the names shown, the top one first, which of them Tab puts next or
/// put last, and the display prefix (<c>"@"</c> for mentions, empty for whisper recipients).
/// </summary>
/// <param name="Names">The names shown; empty when the drop-down is closed.</param>
/// <param name="Selected">The index in <paramref name="Names"/> of the selected name.</param>
/// <param name="Prefix">The display prefix shown before each name.</param>
readonly record struct ChatSuggestions(IReadOnlyList<string> Names, int Selected, string Prefix = "@")
{
    /// <summary>
    /// The closed drop-down.
    /// </summary>
    public static ChatSuggestions None { get; } = new([], -1);
}
