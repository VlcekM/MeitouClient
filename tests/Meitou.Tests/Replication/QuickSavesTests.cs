using Meitou.Simulation;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Replication;

/// <summary>
/// The player quicksaves and quickloads a server may turn on with <c>--player-quicksaves</c> (<see cref="ServerScaling.PlayerQuicksaves"/>,
/// docs/replication.md "Chat"): a seated player's save and load of the players' own slot, each at most once a minute for the whole server, and
/// their chat commands run rather than spoken.
/// </summary>
public sealed class QuickSavesTests
{
    /// <summary>
    /// The game's side as a stand-in: records each save and load it is given.
    /// </summary>
    sealed class Actions : IHubHostActions
    {
        /// <summary>
        /// The save slot names passed to <see cref="Save"/>, in order.
        /// </summary>
        public readonly List<string> Saved = [];

        /// <summary>
        /// The save slot names passed to <see cref="Load"/>, in order.
        /// </summary>
        public readonly List<string> Loaded = [];

        /// <summary>
        /// The feedback saves passed to <see cref="FeedbackSave"/>, in order.
        /// </summary>
        public readonly List<(string Token, Action<HostResult> Done)> Queued = [];

        /// <inheritdoc/>
        public HostResult Save(string name)
        {
            Saved.Add(name);
            return HostResult.Ok;
        }

        /// <inheritdoc/>
        public HostResult Load(string name)
        {
            Loaded.Add(name);
            return HostResult.Ok;
        }

        /// <inheritdoc/>
        public IReadOnlyList<HostSave> Saves() => [];

        /// <inheritdoc/>
        public HostResult FeedbackSave(string token, Action<HostResult> done)
        {
            Queued.Add((token, done));
            return HostResult.Ok;
        }
    }

    /// <summary>
    /// A server with the rule runs a seated player's <c>/quicksave</c> and <c>/quickload</c> chat commands as its quicksave and quickload, in the
    /// players' own slot (<see cref="QuickSave.PlayerQuicksaveName"/>, never the host's), each answered <see cref="HostResult.Soon"/> when taken
    /// up and again once carried out (the save's second answer when its write has ended; nothing of either is delivered as chat, not even to
    /// another player); each kind keeps its own minute, spent only by what of it runs, the protocol ask of empty text is refused as
    /// <see cref="HostResult.Failed"/> and spends nothing of it, and a save named by the same player is refused as not the host. Catches the
    /// commands spoken to the others beside running them, the two clocks read as one, the quicksave answered before its write ended, the minute
    /// spent by a placeholder that was never carried out, the players' command taken as the host's own save of the host's slot, and a guest given
    /// the host's named save.
    /// </summary>
    [Fact]
    public void A_players_quick_commands_run_once_a_minute_each_and_never_a_named_one()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default with { PlayerQuicksaves = true });
        using var worldScope = world;
        var actions = new Actions();
        using var annaKey = PlayerKey.Create();
        using var benKey = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings()) { HostActions = actions };

        var (anna, annaAnswers) = ModerationTests.Join(world, hub, listener, "anna", annaKey);
        var (ben, benAnswers) = ModerationTests.Join(world, hub, listener, "ben", benKey);

        HubJoin.SendChat(anna, ChatChannel.Global, "/quicksave");
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(anna, annaAnswers, null);
            HubJoin.Take(ben, benAnswers, null);
            return annaAnswers.HostResults.Any(r => r.Kind == HostRequestKind.Save && r.Result == HostResult.Ok);
        });
        Assert.Empty(benAnswers.Chats);
        Assert.Equal((HostRequestKind.Save, HostResult.Soon), annaAnswers.HostResults[0]);

        // The stand-in's write ends at once, so its answer follows.
        Assert.Equal((HostRequestKind.Save, HostResult.Ok), annaAnswers.HostResults[1]);
        Assert.Equal(QuickSave.PlayerQuicksaveName, Assert.Single(actions.Saved));   // the players' slot, not the host's quicksave

        HubJoin.SendChat(anna, ChatChannel.Global, "/quickload");   // the load's own clock: the save just made does not spend it
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(anna, annaAnswers, null);
            HubJoin.Take(ben, benAnswers, null);
            return annaAnswers.HostResults.Any(r => r.Kind == HostRequestKind.Load && r.Result == HostResult.Ok);
        });
        Assert.Empty(benAnswers.Chats);
        Assert.Equal((HostRequestKind.Load, HostResult.Soon), annaAnswers.HostResults[2]);
        Assert.Equal((HostRequestKind.Load, HostResult.Ok), annaAnswers.HostResults[3]);
        Assert.Equal(QuickSave.PlayerQuicksaveName, Assert.Single(actions.Loaded));   // ... and the same slot it just wrote, never the host's

        // the protocol ask of empty text is the chat command's placeholder, never carried out: Failed with the rule on (the stand-in's minute is
        // unspent, a second command through the chat would run)
        Assert.Equal(HostResult.Failed, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Save, ""));
        Assert.Equal(HostResult.Failed, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Load, ""));
        Assert.Single(actions.Saved);
        Assert.Single(actions.Loaded);

        Assert.Equal(HostResult.NotHost, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Save, "big-save"));
        Assert.Equal(HostResult.NotHost, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Load, "big-save"));
        Assert.Single(actions.Saved);
        Assert.Single(actions.Loaded);
    }

    /// <summary>
    /// A server without the rule refuses the empty save and load at once as off and the named ones as not the host, and its <c>/quicksave</c> and
    /// <c>/quickload</c> lines reach the others as ordinary chat text, said by their sender. Catches the switch read only by the client's menu, and
    /// command words eaten server-side when the server means to refuse them.
    /// </summary>
    [Fact]
    public void A_server_that_turns_quicksaves_off_refuses_at_once_and_leaves_the_commands_as_chat()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        var actions = new Actions();
        using var annaKey = PlayerKey.Create();
        using var benKey = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings()) { HostActions = actions };

        var (anna, annaAnswers) = ModerationTests.Join(world, hub, listener, "anna", annaKey);
        var (ben, benAnswers) = ModerationTests.Join(world, hub, listener, "ben", benKey);

        Assert.Equal(HostResult.Off, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Save, ""));
        Assert.Equal(HostResult.Off, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Load, ""));
        Assert.Equal(HostResult.NotHost, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Save, "x"));
        Assert.Equal(HostResult.NotHost, ModerationTests.Ask(world, hub, anna, annaAnswers, HostRequestKind.Load, "x"));
        Assert.Empty(actions.Saved);
        Assert.Empty(actions.Loaded);

        HubJoin.SendChat(anna, ChatChannel.Global, "/quicksave");
        HubJoin.SendChat(anna, ChatChannel.Global, "/quickload");
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(ben, benAnswers, null);
            return benAnswers.Chats.Count >= 2;
        });
        Assert.Equal(["/quicksave", "/quickload"], benAnswers.Chats.Select(static line => line.Text).ToArray());
        Assert.All(benAnswers.Chats, line => Assert.Equal("anna", line.Sender));
    }
}
