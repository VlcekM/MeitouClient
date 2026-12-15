using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Replication;

/// <summary>
/// A player's feedback save (docs/feedback.md "Multiplayer"): any seated player may ask, the answer waits for the upload, and the server can refuse.
/// </summary>
public sealed class FeedbackSaveTests
{
    /// <summary>
    /// The game's side as a stand-in: records each queued save and finishes it when the test says.
    /// </summary>
    sealed class Actions : IHubHostActions
    {
        public readonly List<(string Token, Action<HostResult> Done)> Queued = [];

        public HostResult Save(string name) => HostResult.Ok;

        public HostResult Load(string name) => HostResult.Ok;

        public IReadOnlyList<HostSave> Saves() => [];

        public HostResult FeedbackSave(string token, Action<HostResult> done)
        {
            Queued.Add((token, done));
            return HostResult.Ok;
        }
    }

    /// <summary>
    /// A plain player (not the host, not an admin) asks: the save is queued with the report's token and answered only once the game says it was
    /// uploaded; a second ask within the interval is refused as busy, and a token that is no upload token as bad text. Catches the request kept
    /// to the host, an answer sent when the save is only queued, and no limit on how often a player makes the server save.
    /// </summary>
    [Fact]
    public void A_player_gets_the_answer_when_the_save_is_uploaded_and_not_twice_a_minute()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        var actions = new Actions();
        using var key = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings()) { HostActions = actions };

        var (player, answers) = ModerationTests.Join(world, hub, listener, "anna", key);
        HubJoin.SendHostRequest(player, HostRequestKind.FeedbackSave, "0123456789abcdef0123456789abcdef");
        for (int i = 0; i < 10; i++)
        {
            world.RunTicks(1);
            hub.Frame(world);
            HubJoin.Take(player, answers, null);
        }
        Assert.Equal("0123456789abcdef0123456789abcdef", Assert.Single(actions.Queued).Token);
        Assert.Empty(answers.HostResults);

        actions.Queued[0].Done(HostResult.Ok);
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(player, answers, null);
            return answers.HostResults.Count > 0;
        });
        Assert.Equal((HostRequestKind.FeedbackSave, HostResult.Ok), answers.HostResults[0]);

        Assert.Equal(HostResult.Busy,
            ModerationTests.Ask(world, hub, player, answers, HostRequestKind.FeedbackSave, "fedcba9876543210fedcba9876543210"));
        Assert.Equal(HostResult.BadText, ModerationTests.Ask(world, hub, player, answers, HostRequestKind.FeedbackSave, "../save"));
        Assert.Single(actions.Queued);
    }

    /// <summary>
    /// A server started with <c>--no-feedback-saves</c> refuses at once and never saves, and its world rules say so for the form. Catches the
    /// switch read only by the client, and a client left to find out only after its report is made.
    /// </summary>
    [Fact]
    public void A_server_that_turns_them_off_refuses_at_once()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default with { NoFeedbackSaves = true });
        using var worldScope = world;
        var actions = new Actions();
        using var key = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings()) { HostActions = actions };

        Assert.True(Meitou.Simulation.Session.WorldRules.Of(world, null).NoFeedbackSaves);
        var (player, answers) = ModerationTests.Join(world, hub, listener, "anna", key);
        Assert.Equal(HostResult.Off,
            ModerationTests.Ask(world, hub, player, answers, HostRequestKind.FeedbackSave, "0123456789abcdef0123456789abcdef"));
        Assert.Empty(actions.Queued);
    }

    /// <summary>
    /// A feedback save names no player: each player id becomes <c>player-1</c>, <c>player-2</c> (the bindings' order first), the same id the same
    /// name in the bindings, the roles and a squad's control list, a seat's member key kept. Catches a server's player identities (a Steam
    /// player's SteamID64) published with a report, and one place left out.
    /// </summary>
    [Fact]
    public void A_feedback_save_hides_the_players_identities()
    {
        const string anna = "steam_76561190000000001", ben = "key_00ff00ff00ff00ff00ff00ff00ff00ff";
        var clans = new SaveClans();
        clans.Bindings.Add(new(anna, "clan_1"));
        clans.Bindings.Add(new(ben, "204-gamedata.base"));
        clans.Roles.Add(new("clan_1", anna, [ben, "#0"]));
        var platoon = new FcsRecord();
        platoon.Strings["meitou controllers"] = ben + "\n#2";

        SaveIdentities.Hide(clans, [new SavePlatoon(platoon, null)]);

        Assert.Equal(new SaveBinding[] { new("player-1", "clan_1"), new("player-2", "204-gamedata.base") }, clans.Bindings);
        var roles = Assert.Single(clans.Roles);
        Assert.Equal("player-1", roles.Owner);
        Assert.Equal(new[] { "player-2", "#0" }, roles.Leaders);
        Assert.Equal("player-2\n#2", platoon.Strings["meitou controllers"]);
    }
}
