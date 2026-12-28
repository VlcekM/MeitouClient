using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What the Multiplayer window asks of the game to join a server without starting again (<see cref="ServerSessions"/>): one attempt at a time.
/// </summary>
interface IServerJoin
{
    /// <summary>
    /// Whether an attempt is connecting.
    /// </summary>
    bool Connecting { get; }

    /// <summary>
    /// The connecting client's current login queue status, or null when not queued.
    /// </summary>
    QueueStatus? QueueStatus { get; }

    /// <summary>
    /// Live join queue state (server-side login queue or client-side wait-for-slot retry), or null when not waiting in a queue.
    /// </summary>
    JoinQueueState? QueueState { get; }

    /// <summary>
    /// Starts connecting to the server <paramref name="request"/> names as <paramref name="playerId"/> with optional
    /// <paramref name="serverPassword"/>; false when the game cannot start an attempt now.
    /// </summary>
    bool Start(JoinRequest request, string playerId, string? serverPassword = null);

    /// <summary>
    /// Starts connecting to the server this game started and hosts (<paramref name="server"/>, which listens), with its <paramref name="hostToken"/>;
    /// the server is this game's from now on and ends with the hosted game, or at once when the attempt fails or is given up. False (the server ended)
    /// when the game cannot start an attempt now.
    /// </summary>
    bool StartHosted(JoinRequest request, string playerId, Process server, string hostToken);

    /// <summary>
    /// Whether the game plays on, or connects to, a server it started for its host: leaving saves that server's game and ends it.
    /// </summary>
    bool HostsServer { get; }

    /// <summary>
    /// Whether any of the player's characters would stay in the server's world if the player left now (<see cref="LeaveCheck"/>). Worked out at each
    /// call: for the dialogs that ask before leaving, not for a frame.
    /// </summary>
    bool CharactersStayOnLeave { get; }

    /// <summary>
    /// Gives up the attempt that is connecting; a connection it still makes is closed.
    /// </summary>
    void Cancel();

    /// <summary>
    /// Why the last attempt failed, once; null when it did not or was already taken.
    /// </summary>
    string? TakeFailure();

    /// <summary>
    /// Pending join password prompt when the server refused a join for a missing or wrong password, once; null otherwise.
    /// </summary>
    (JoinRequest Request, string PlayerId, bool Wrong)? TakePasswordPrompt();
}

/// <summary>
/// Live state of a player waiting to enter a full or busy server.
/// </summary>
/// <param name="ServerDisplay">Display name or address of the server being joined.</param>
/// <param name="ServerQueue">Server-reported queue position and reason, or null while auto-retrying after a full-server refusal.</param>
/// <param name="ElapsedSeconds">Whole seconds spent waiting in the queue.</param>
/// <param name="RetryInSeconds">Seconds until the next retry attempt when <paramref name="ServerQueue"/> is null; 0 while actively probing.</param>
/// <param name="LoginQueueFull">Whether that refusal was about the login queue, not the server's player limit.</param>
readonly record struct JoinQueueState(string ServerDisplay, QueueStatus? ServerQueue, int ElapsedSeconds, int RetryInSeconds, bool LoginQueueFull)
{
    /// <summary>
    /// What is full while auto-retrying after a refusal, localised.
    /// </summary>
    public string Refusal => LoginQueueFull ? Loc.Tr("Login queue is full") : Loc.Tr("Server is full");
}
