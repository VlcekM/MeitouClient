using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The line a server window shows under its buttons (the host menu, the players window): the server's answer to the window's last host request, once
/// each, or the window's own error.
/// </summary>
sealed class HostRequestStatus
{
    /// <summary>
    /// The text shown.
    /// </summary>
    string _text = "";

    /// <summary>
    /// Whether <see cref="_text"/> is an error.
    /// </summary>
    bool _error;

    /// <summary>
    /// The serial of the last host reply shown.
    /// </summary>
    int _shownReply;

    /// <summary>
    /// The kinds of request this line has sent: a reply of another kind answers another window's request (a save is answered seconds later).
    /// </summary>
    readonly HashSet<HostRequestKind> _asked = [];

    /// <summary>
    /// The text shown and whether it is an error.
    /// </summary>
    internal (string Text, bool Error) Shown => (_text, _error);

    /// <summary>
    /// Clears the line, the replies so far of <paramref name="connection"/> taken as shown (a window opening).
    /// </summary>
    internal void Reset(ReplicaConnection? connection)
    {
        (_text, _error) = ("", false);
        _shownReply = connection?.LastHostReply?.Serial ?? 0;
    }

    /// <summary>
    /// Shows <paramref name="text"/> as an error.
    /// </summary>
    internal void Fail(string text) => (_text, _error) = (text, true);

    /// <summary>
    /// Shows the server's answer to the last request of <paramref name="connection"/> once, as <paramref name="describe"/> words it, when it is of a
    /// kind this line sent.
    /// </summary>
    internal void Take(ReplicaConnection? connection, Func<HostReply, string> describe)
    {
        if (connection?.LastHostReply is not { } reply || reply.Serial == _shownReply) return;

        _shownReply = reply.Serial;
        if (!_asked.Contains(reply.Kind)) return;

        (_text, _error) = (describe(reply), reply.Result != HostResult.Ok);
    }

    /// <summary>
    /// Sends a host request over <paramref name="connection"/>; its answer comes back through <see cref="Take"/>. Until then the line shows
    /// <paramref name="waiting"/> when given (a request the server answers only once it has ended).
    /// </summary>
    internal void Request(ReplicaConnection? connection, HostRequestKind kind, string text, string? waiting = null)
    {
        _asked.Add(kind);
        if (connection?.SendHostRequest(kind, text) == true)
        {
            if (waiting is not null) (_text, _error) = (waiting, false);
            return;
        }

        Fail(Loc.Tr("The request could not be sent."));
    }
}
