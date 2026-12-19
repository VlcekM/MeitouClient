using System.Diagnostics;
using Meitou.Game.Host.Replica;
using Meitou.Game.Ui;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's mentions and pings (docs/replication.md "Chat"): every <c>@</c> and held seat's name in a line is a mention, marked for every player; one
/// of this player's seat name in another's line rings a sound and flashes the chat panel once per frame it arrives in. The Interface settings' Chat pings switch (<see cref="Enabled"/>) mutes them, except an admin's (the server's own
/// line too), which always ring.
/// </summary>
sealed class ChatPings
{
    #region Ringing

    /// <summary>
    /// The seconds the flash lasts, and the seconds of each of its pulses.
    /// </summary>
    const double FlashSeconds = 1.5, PulseSeconds = 0.5;

    /// <summary>
    /// The clock (<see cref="Stopwatch.GetTimestamp"/>) of the last ring; 0 before any.
    /// </summary>
    long _rangAt;

    /// <summary>
    /// Whether a ping that is not an admin's rings (the Interface settings' Chat pings switch).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Rings once when one of the newest <paramref name="arrived"/> of <paramref name="lines"/> names this player and may ring: plays the sound
    /// through <paramref name="sounds"/> and starts the flash. Each such line the <paramref name="view"/> hides marks its channel's tab unread.
    /// </summary>
    public void Check(IReadOnlyList<ChatEntry> lines, int arrived, ChatChannel? view, InterfaceSounds sounds)
    {
        bool rang = false;
        for (int i = Math.Max(0, lines.Count - arrived); i < lines.Count; i++)
        {
            if (!Rings(lines[i])) continue;

            rang = true;
            MarkUnread(lines[i], view);
        }

        if (!rang) return;

        sounds.Sound("Notifications", "Notifications", "Thing_Complete");
        _rangAt = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// How strongly the chat panel flashes now: three pulses fading over <see cref="FlashSeconds"/>, 0 outside them.
    /// </summary>
    public float Flash()
    {
        if (_rangAt == 0) return 0f;

        double age = Stopwatch.GetElapsedTime(_rangAt).TotalSeconds;
        if (age >= FlashSeconds) return 0f;

        double pulse = Math.Sin(Math.PI * age / PulseSeconds);
        return (float)(pulse * pulse * (1 - age / FlashSeconds));
    }

    /// <summary>
    /// Whether <paramref name="entry"/> rings: it names this player and pings are on, or its sender is an admin.
    /// </summary>
    bool Rings(ChatEntry entry) => entry.NamesMe && (Enabled || entry.IsAdmin);

    #endregion

    #region Unread

    /// <summary>
    /// Which channels (by <see cref="ChatChannel"/> number) hold a ping the chat window's view has not shown yet.
    /// </summary>
    readonly bool[] _unread = new bool[4];

    /// <summary>
    /// Whether the tab of <paramref name="tab"/> marks an unread ping; never All (null), which shows every line.
    /// </summary>
    public bool Unread(ChatChannel? tab) => tab is { } channel && (uint)channel < (uint)_unread.Length && _unread[(int)channel];

    /// <summary>
    /// The chat window now shows <paramref name="view"/> (null: All): the pings in it are read.
    /// </summary>
    public void Read(ChatChannel? view)
    {
        if (view is { } channel)
        {
            if ((uint)channel < (uint)_unread.Length) _unread[(int)channel] = false;
        }
        else
        {
            Array.Clear(_unread);
        }
    }

    /// <summary>
    /// Marks the channel of <paramref name="entry"/> unread when <paramref name="view"/> hides it (a channel number the server made up has no tab).
    /// </summary>
    void MarkUnread(ChatEntry entry, ChatChannel? view)
    {
        if (entry.Channel is not { } channel || (int)channel >= _unread.Length) return;
        if (ChatLog.MatchesChannel(entry, view)) return;

        _unread[(int)channel] = true;
    }

    #endregion

    #region Mentions

    /// <summary>
    /// The name this game's seat has on <paramref name="connection"/>'s server, as of its latest snapshot; null before it is seated.
    /// </summary>
    public static string? OwnName(ReplicaConnection? connection)
    {
        if (connection?.Latest is not { } frame || connection.Welcome is not { } welcome) return null;

        return SeatPresence.HeldName(frame.Current.Players, welcome.Seat);
    }

    /// <summary>
    /// The seats held on <paramref name="connection"/>'s server as of its latest snapshot, but the server's own (seat 0); none before a snapshot.
    /// </summary>
    public static IEnumerable<SeatListing> HeldSeats(ReplicaConnection? connection)
    {
        if (connection?.Latest is not { } frame) return [];

        return frame.Current.Players.Where(static s => s.Seat != 0 && !s.Away);
    }

    /// <summary>
    /// Every <c>@</c> in <paramref name="text"/> followed by one of <paramref name="names"/> (any case, the longest that fits) and then no letter or
    /// digit, in order; a mention of <paramref name="ownName"/> is the player's own (<see cref="ChatMention.Own"/>) unless <paramref name="ownLine"/>.
    /// </summary>
    public static IReadOnlyList<ChatMention> FindAll(string text, IReadOnlyCollection<string> names, string? ownName, bool ownLine)
    {
        var found = new List<ChatMention>();
        for (int at = text.IndexOf('@'); at >= 0; at = text.IndexOf('@', at + 1))
        {
            if (LongestNamed(text, at, names) is not { } name) continue;

            bool own = !ownLine && string.Equals(name, ownName, StringComparison.OrdinalIgnoreCase);
            found.Add(new ChatMention(at, name.Length + 1, own));
            at += name.Length;
        }

        return found;
    }

    /// <summary>
    /// Where <paramref name="text"/> first names <paramref name="name"/>: an <c>@</c> followed by the name (any case) and then no letter or digit; an
    /// empty span when it does not (or there is no name).
    /// </summary>
    public static (int Start, int Length) Find(string text, string? name)
    {
        if (string.IsNullOrEmpty(name)) return default;

        for (int at = text.IndexOf('@'); at >= 0; at = text.IndexOf('@', at + 1))
        {
            if (NamedAt(text, at, name)) return (at, name.Length + 1);
        }

        return default;
    }

    /// <summary>
    /// The longest of <paramref name="names"/> that the <c>@</c> at <paramref name="at"/> in <paramref name="text"/> names; null when none.
    /// </summary>
    static string? LongestNamed(string text, int at, IReadOnlyCollection<string> names)
    {
        string? best = null;
        foreach (string name in names)
        {
            if (name.Length > (best?.Length ?? 0) && NamedAt(text, at, name)) best = name;
        }

        return best;
    }

    /// <summary>
    /// Whether the <c>@</c> at <paramref name="at"/> in <paramref name="text"/> is followed by <paramref name="name"/> (any case) and then no letter
    /// or digit.
    /// </summary>
    static bool NamedAt(string text, int at, string name)
    {
        int end = at + 1 + name.Length;
        if (name.Length == 0 || end > text.Length) return false;
        if (!text.AsSpan(at + 1, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) return false;

        return end == text.Length || !char.IsLetterOrDigit(text[end]);
    }

    #endregion
}
