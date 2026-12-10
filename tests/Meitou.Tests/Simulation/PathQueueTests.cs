using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A server's path request queue (<see cref="PathQueue"/>, docs/simulation.md "Server scaling", "Path requests"): the owners take turns, and a seat
/// has at most the per-tick limit taken up, the rest waiting in its own queue for the next tick.
/// </summary>
public class PathQueueTests
{
    /// <summary>
    /// A request with the id <paramref name="id"/>.
    /// </summary>
    static PathRequest Request(long id) => new(id, new CharacterId((int)id, 0), Vector3.Zero, Vector3.Zero);

    /// <summary>
    /// Adds the requests <paramref name="ids"/> of <paramref name="owner"/> on the long lane.
    /// </summary>
    static void AddFar(PathQueue queue, int owner, params long[] ids)
    {
        foreach (long id in ids) queue.Add(Request(id), owner, PathQueue.FarLane);
    }

    /// <summary>
    /// The ids a path thread takes while the queue has any ready, in order.
    /// </summary>
    static List<long> TakeAll(PathQueue queue)
    {
        var taken = new List<long>();
        while (queue.TryTake(nearOnly: false, out var request)) taken.Add(request.Id);

        return taken;
    }

    /// <summary>
    /// A tick's start: lets the held requests through, none of them stale.
    /// </summary>
    static void Release(PathQueue queue) => Assert.Equal(0, queue.Release(_ => false));

    /// <summary>
    /// Three seats each ask for six paths under a limit of four: every tick each seat is served its share (four, then the other two), the seats'
    /// turns alternating, and nothing is lost between the ticks.
    /// </summary>
    [Fact]
    public void Each_seat_is_served_its_share_every_tick_with_the_seats_taking_turns()
    {
        var queue = new PathQueue(perOwner: true, limitPerTick: 4);
        for (int seat = 1; seat <= 3; seat++) AddFar(queue, seat, [.. Enumerable.Range(1, 6).Select(k => seat * 100L + k)]);

        var firstTick = TakeAll(queue);
        Release(queue);
        var secondTick = TakeAll(queue);

        Assert.Equal([101, 201, 301, 102, 202, 302, 103, 203, 303, 104, 204, 304], firstTick);
        Assert.Equal([105, 205, 305, 106, 206, 306], secondTick);
    }

    /// <summary>
    /// One seat floods the queue with twenty requests before another asks for three: the other seat is served in turn with it, all three within
    /// the first six takes, and the flood's remainder waits in the flooder's own queue, released a limit's worth a tick.
    /// </summary>
    [Fact]
    public void A_seat_flooding_the_queue_does_not_starve_another()
    {
        var queue = new PathQueue(perOwner: true, limitPerTick: 3);
        AddFar(queue, 1, [.. Enumerable.Range(1, 20).Select(k => (long)k)]);
        AddFar(queue, 2, 101, 102, 103);

        var firstTick = TakeAll(queue);
        Release(queue);
        var secondTick = TakeAll(queue);

        Assert.Equal([1, 101, 2, 102, 3, 103], firstTick);
        Assert.Equal([4, 5, 6], secondTick);
    }

    /// <summary>
    /// A seat that asks for seven paths with a limit of two is served two a tick, in the order it asked, and every one of the seven is eventually
    /// served exactly once.
    /// </summary>
    [Fact]
    public void The_limit_caps_what_a_seat_is_served_in_a_tick_and_the_rest_wait_without_loss()
    {
        var queue = new PathQueue(perOwner: true, limitPerTick: 2);
        AddFar(queue, 1, 1, 2, 3, 4, 5, 6, 7);

        var ticks = new List<List<long>> { TakeAll(queue) };
        for (int tick = 0; tick < 4; tick++)
        {
            Release(queue);
            ticks.Add(TakeAll(queue));
        }

        Assert.Equal([[1, 2], [3, 4], [5, 6], [7], []], ticks);
    }

    /// <summary>
    /// The per-tick count is reset by <see cref="PathQueue.Release"/> (the tick's start) and by nothing else: taking requests up does not free the
    /// limit, a request asked after the tick's start counts against it, and one over it waits behind what is already held.
    /// </summary>
    [Fact]
    public void The_start_of_a_tick_resets_the_count_and_nothing_else_does()
    {
        var queue = new PathQueue(perOwner: true, limitPerTick: 2);
        AddFar(queue, 1, 1, 2, 3);

        Assert.Equal([1, 2], TakeAll(queue));
        AddFar(queue, 1, 4);

        Assert.Empty(TakeAll(queue));

        Release(queue);
        Assert.Equal([3, 4], TakeAll(queue));
        AddFar(queue, 1, 5);

        Assert.Empty(TakeAll(queue));

        Release(queue);
        AddFar(queue, 1, 6);

        Assert.Equal([5, 6], TakeAll(queue));
    }
}
