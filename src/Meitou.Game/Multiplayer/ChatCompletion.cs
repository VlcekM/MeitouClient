using System.Text;
using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Tab completion of <c>@</c> names in the chat's draft (docs/replication.md "Chat"): with the caret at the end of a word starting with <c>@</c>, Tab
/// puts the first held seat's name (not this game's own, alphabetical, any case) that starts with what follows the <c>@</c> and a space; Tab again
/// (Shift+Tab back) puts the next one in its place. Any other key ends the cycle.
/// </summary>
sealed class ChatCompletion
{
    /// <summary>
    /// The names the cycle goes through; empty while no cycle runs.
    /// </summary>
    List<string> _names = [];

    /// <summary>
    /// The index in <see cref="_names"/> of the name put last.
    /// </summary>
    int _index;

    /// <summary>
    /// Where the name put last starts in the draft (just after its <c>@</c>) and where it ends with its space (the caret then).
    /// </summary>
    int _start, _end;

    /// <summary>
    /// Ends the cycle: the next Tab completes the word at the caret afresh.
    /// </summary>
    public void Reset() => _names = [];

    /// <summary>
    /// Tab (<paramref name="backwards"/>: Shift+Tab) in <paramref name="draft"/> with the caret at <paramref name="caret"/>: the next name of the cycle, or
    /// the first of a new one for the <c>@</c> word ending at the caret, among <paramref name="connection"/>'s held seats. False when the caret ends no
    /// such word (Tab is the channel's); true, the draft unchanged, when no name matches.
    /// </summary>
    public bool Complete(StringBuilder draft, ref int caret, bool backwards, ReplicaConnection? connection)
    {
        if (_names.Count > 0 && caret == _end)
        {
            _index = (_index + (backwards ? _names.Count - 1 : 1)) % _names.Count;
            caret = Put(draft, _names[_index]);
            return true;
        }

        if (WordStart(draft, caret) is not { } start) return false;

        string typed = draft.ToString(start, caret - start);
        var names = Names(connection).Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        if (names.Count == 0) return true;

        (_names, _index, _start, _end) = (names, backwards ? names.Count - 1 : 0, start, caret);
        caret = Put(draft, _names[_index]);
        return true;
    }

    /// <summary>
    /// Puts <paramref name="name"/> and a space in place of the last name put (or the typed word), when the draft holds it within
    /// <see cref="HubProtocol.MaxChatChars"/>; the caret after it.
    /// </summary>
    int Put(StringBuilder draft, string name)
    {
        string put = name + " ";
        if (draft.Length - (_end - _start) + put.Length > HubProtocol.MaxChatChars) return _end;

        draft.Remove(_start, _end - _start).Insert(_start, put);
        _end = _start + put.Length;
        return _end;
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
    /// The names of the seats held on <paramref name="connection"/>'s server as of its latest snapshot, but the server's and this game's own, each once,
    /// alphabetical (any case).
    /// </summary>
    static IEnumerable<string> Names(ReplicaConnection? connection)
    {
        if (connection?.Latest is not { } frame) return [];

        int own = connection.Welcome?.Seat ?? -1;
        return frame.Current.Players
            .Where(s => s.Seat != 0 && s.Seat != own && !s.Away)
            .Select(s => s.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
    }
}
