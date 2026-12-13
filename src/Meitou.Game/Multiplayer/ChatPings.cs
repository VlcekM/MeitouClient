using System.Diagnostics;
using Meitou.Game.Host.Replica;
using Meitou.Game.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's pings (docs/replication.md "Chat"): a player's line holding <c>@</c> and this player's seat name rings a sound and flashes the chat panel
/// once per frame it arrives in. The Interface settings' Chat pings switch (<see cref="Enabled"/>) mutes them, except an admin's (the server's own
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
    /// through <paramref name="sounds"/> and starts the flash.
    /// </summary>
    public void Check(IReadOnlyList<ChatEntry> lines, int arrived, InterfaceSounds sounds)
    {
        int from = Math.Max(0, lines.Count - arrived);
        for (int i = from; i < lines.Count; i++)
        {
            if (!Rings(lines[i])) continue;

            sounds.Sound("Notifications", "Notifications", "Thing_Complete");
            _rangAt = Stopwatch.GetTimestamp();
            return;
        }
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
    bool Rings(ChatEntry entry) => entry.Mention.Length > 0 && (Enabled || entry.IsAdmin);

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
    /// Where <paramref name="text"/> names <paramref name="name"/>: the first <c>@</c> followed by the name (any case) and then no letter or digit; an empty
    /// span when it does not (or there is no name).
    /// </summary>
    public static (int Start, int Length) Find(string text, string? name)
    {
        if (string.IsNullOrEmpty(name)) return default;

        int length = name.Length + 1;
        for (int at = text.IndexOf('@'); at >= 0 && at + length <= text.Length; at = text.IndexOf('@', at + 1))
        {
            bool named = text.AsSpan(at + 1, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase);
            if (named && (at + length == text.Length || !char.IsLetterOrDigit(text[at + length]))) return (at, length);
        }

        return default;
    }

    #endregion
}
