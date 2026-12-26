using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Replication;

/// <summary>
/// The hub's count of players' chat (<see cref="HubStats.ChatLines"/>, <see cref="HubStats.ChatCharacters"/>), which the dashboard's Server load
/// shows so an operator can see how much chat a translation service would be sent: delivered lines only, each code point one character.
/// </summary>
public sealed class ChatCountTests
{
    [Fact]
    public void Code_points_count_an_emoji_as_one_character_and_spaces_too()
    {
        Assert.Equal(0, HubStats.CodePoints(""));
        Assert.Equal(5, HubStats.CodePoints("hello"));
        Assert.Equal(7, HubStats.CodePoints("héllo 👋"));
        Assert.Equal(2, HubStats.CodePoints("你好"));
    }

    [Fact]
    public void Delivered_lines_are_counted_once_and_refused_lines_not_at_all()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var aliceKey = PlayerKey.Create();
        using var bobKey = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings { ChatRefill = TimeSpan.FromHours(1) });
        var (alice, aliceAns) = ModerationTests.Join(world, hub, listener, "Alice", aliceKey);
        var (bob, bobAns) = ModerationTests.Join(world, hub, listener, "Bob", bobKey);

        // Two lines to everyone: counted once each, not once per reader.
        HubJoin.SendChat(alice, ChatChannel.Global, "hello");
        HubJoin.SendChat(alice, ChatChannel.Global, "héllo 👋");
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(bob, bobAns, null);
            return bobAns.Chats.Count >= 2;
        });
        Assert.Equal(2, hub.Stats.ChatLines);
        Assert.Equal(12, hub.Stats.ChatCharacters);

        // The rate gives 5 at once: of five more lines three go out and two are refused, which count for nothing.
        for (int i = 0; i < 5; i++) HubJoin.SendChat(alice, ChatChannel.Global, "abc");
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(alice, aliceAns, null);
            return aliceAns.ChatRefusals.Count >= 2;
        });
        Assert.All(aliceAns.ChatRefusals, refusal => Assert.Equal(ChatRefusal.TooFast, refusal));
        Assert.Equal(5, hub.Stats.ChatLines);
        Assert.Equal(21, hub.Stats.ChatCharacters);
    }
}
