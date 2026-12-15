using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// What the host of the server hosts for the hub's host requests (docs/replication.md "Host and join"): the saves live in the game's process, not the
/// simulation's, so the game gives the hub these. Called on the tick thread; a save or a load is queued for the loop's next frame.
/// </summary>
public interface IHubHostActions
{
    /// <summary>
    /// Queues a save of the world named <paramref name="name"/> (empty: the quicksave).
    /// </summary>
    HostResult Save(string name);

    /// <summary>
    /// Queues a load of the save named <paramref name="name"/> (empty: the quicksave).
    /// </summary>
    HostResult Load(string name);

    /// <summary>
    /// The saves the server can load, the newest first.
    /// </summary>
    IReadOnlyList<HostSave> Saves();

    /// <summary>
    /// Queues a save of the world for a player's feedback report and its upload to the report whose upload token is <paramref name="token"/>
    /// (<see cref="HostRequestKind.FeedbackSave"/>). <see cref="HostResult.Ok"/>: queued, and <paramref name="done"/> is called once, from any
    /// thread, with how it ended; anything else: refused now, and <paramref name="done"/> is never called.
    /// </summary>
    HostResult FeedbackSave(string token, Action<HostResult> done) => HostResult.Off;
}
