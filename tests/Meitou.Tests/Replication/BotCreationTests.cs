using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Bots;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Replication;

/// <summary>
/// A benchmark bot must finish the same creation flow as a player before it can move a clan.
/// </summary>
public sealed class BotCreationTests
{
    /// <summary>
    /// The second bot chooses the second town, receives the relocated squad and sends a real order after leaving creation.
    /// </summary>
    [Fact]
    public void Bot_confirms_the_offered_town_before_ordering()
    {
        var far = SyntheticTown.Rec("31-t", FcsRecordType.Town, "Faraway");
        var (world, _, data, _) = ServerTown.Started(ServerScaling.Default with { SpawnTowns = "Faraway" }, extra: [far]);
        using var worldScope = world;
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings { Mode = PlayerMode.FreeClans });
        using var bot = new BotClient(listener.Connect(), "bot-0001", new DatabaseRecords(data.Db), 1);

        ModerationTests.Pump(world, hub, () =>
        {
            bot.Step(10);
            return bot.Link.State == LinkState.Seated;
        });

        // A tight tick loop can overwrite the character ring before the async encode completes. Hold each publish until the bot has read it.
        void AwaitFrame()
        {
            bool received = SpinWait.SpinUntil(() =>
            {
                hub.Frame(world);
                bot.Step(10);
                return bot.Link.Assembler?.Tick == world.Tick || bot.Link.LastFailure is not null;
            }, TestWaits.Deadline);

            Assert.Null(bot.Link.LastFailure);
            Assert.True(received, $"The bot never received the frame for tick {world.Tick}");
        }

        AwaitFrame();
        var seat = world.Players.Seats[^1];
        Assert.True(OfflineProtection.Held(world, seat));
        Assert.Equal(0, bot.Orders);
        Assert.Equal<string>(["Testville", "Faraway"], bot.Link.Assembler!.Current!.Viewer.SpawnTowns);

        // Accept the confirmation and progress to the next send at 15 Hz.
        hub.Frame(world);
        world.RunTicks(2);
        AwaitFrame();
        Assert.True(bot.Orders > 0);
        Assert.False(OfflineProtection.Held(world, seat));
        Assert.Null(seat.SpawnTowns);
        Assert.Empty(bot.Link.Assembler!.Current!.Viewer.SpawnTowns);
        Assert.True(Vector3.Distance(ServerTown.SquadPosition(world, seat), SyntheticTown.Far) < 100);
    }

    /// <summary>
    /// The list is fixed for one creation. Publishing must notice both adding and clearing it independently of changes to the starter.
    /// </summary>
    [Fact]
    public void Seat_cache_tracks_the_creation_offer()
    {
        var (world, _, data, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        var seat = ServerTown.JoinClan(world);
        SeatView Publish(SeatView? kept) => SeatView.OfOrKeep(seat, ServerTown.ClanId, world.Players, world.Tick, 0, kept);

        var initial = Publish(null);
        seat.SpawnTowns = new SpawnTowns([data.Sites[0]]);
        var offered = Publish(initial);
        Assert.Equal("Testville", Assert.Single(offered.SpawnTowns));
        Assert.Same(offered, Publish(offered));

        seat.CreationMembers = null;
        Assert.Empty(Publish(offered).SpawnTowns);
        Assert.Equal("Testville", Assert.Single(offered.SpawnTowns));
    }
}
