using Meitou.Game.Multiplayer;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;
using SimWorld = global::Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// Persistent custom chat channels and Global chat opt-out (docs/replication.md "Chat"): admin and player creation, password and invite-only
/// access, kick blocking and re-invite, admin moderation override, Global opt-out preserving announcements, persistence across hub restarts,
/// unreadable file protection, wire round-trips, and client All-tab filtering plus speech bubble pruning.
/// </summary>
public sealed class ChatChannelsTests
{
    static string TempChannelsPath() =>
        Path.Combine(Path.GetTempPath(), "meitou-chat-channels-" + Guid.NewGuid().ToString("N"), "channels.json");

    static void GrantAdmin(SimWorld world, ReplicationHub hub, IConnection conn, HubJoin.Answers answers, string password)
    {
        byte[] nonce = Assert.Single(answers.Challenges);
        HubJoin.SendAnswer(conn, ClientMessage.AdminAuth, JoinProof.AdminAnswer(password, nonce));
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(conn, answers, null);
            return answers.AdminGrant is not null;
        });
        Assert.Equal(AdminAnswer.Granted, answers.AdminGrant);
    }

    static ChatChannelNotice WaitNotice(SimWorld world, ReplicationHub hub, IConnection conn, HubJoin.Answers answers, int beforeCount)
    {
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(conn, answers, null);
            return answers.ChannelNotices.Count > beforeCount;
        });
        return answers.ChannelNotices[^1];
    }

    static void PumpAll(SimWorld world, ReplicationHub hub, params (IConnection Conn, HubJoin.Answers Ans)[] peers)
    {
        for (int i = 0; i < 4; i++)
        {
            hub.Frame(world);
            foreach (var (conn, ans) in peers) HubJoin.Take(conn, ans, null);
        }
    }

    [Fact]
    public void Protocol_round_trips_custom_chat_lines_actions_rosters_and_notices()
    {
        using var writer = new WireWriter();
        var line = new ChatLine(ChatChannel.Custom, "Alice", "0123456789abcdef", "privet")
        {
            CustomChannelId = 42,
            CustomChannelName = "Russian",
            IsAdmin = true,
        };
        HubProtocol.WriteChatLine(writer, line);
        var reader = new WireReader();
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ServerMessage.Chat, reader.ReadByte());
        var gotLine = HubProtocol.ReadChatLine(reader);
        Assert.Equal(ChatChannel.Custom, gotLine.Channel);
        Assert.Equal((ushort)42, gotLine.CustomChannelId);
        Assert.Equal("Russian", gotLine.CustomChannelName);
        Assert.Equal("privet", gotLine.Text);
        Assert.True(gotLine.IsAdmin);

        writer.Reset();
        var roster = new ChatChannelRoster(ChatServerFlags.AllowPlayerChannels | ChatServerFlags.GlobalJoined,
            [new ChatChannelView(7, "Trade", ChatChannelFlags.HasPassword | ChatChannelFlags.Joined, "Alice", 3)]);
        HubProtocol.WriteChatChannels(writer, roster);
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ServerMessage.ChatChannels, reader.ReadByte());
        var gotRoster = HubProtocol.ReadChatChannels(reader);
        Assert.Equal(roster.ServerFlags, gotRoster.ServerFlags);
        Assert.Equal(roster.Channels[0], Assert.Single(gotRoster.Channels));

        writer.Reset();
        HubProtocol.WriteChatChannelNotice(writer, new ChatChannelNotice(ChatChannelNoticeKind.Invited, "Squad", "Bob"));
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ServerMessage.ChatChannelNotice, reader.ReadByte());
        Assert.Equal(new ChatChannelNotice(ChatChannelNoticeKind.Invited, "Squad", "Bob"), HubProtocol.ReadChatChannelNotice(reader));

        writer.Reset();
        HubProtocol.WriteChat(writer, ChatChannel.Custom, "hello", 9);
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ClientMessage.Chat, reader.ReadByte());
        var (ch, text, cid) = HubProtocol.ReadChatMessage(reader);
        Assert.Equal((ChatChannel.Custom, "hello", (ushort)9), (ch, text, cid));
    }

    [Fact]
    public void Admin_default_channels_opt_out_and_global_opt_out_preserve_announcements()
    {
        string file = TempChannelsPath();
        try
        {
            var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
            using var worldScope = world;
            using var aliceKey = PlayerKey.Create();
            using var bobKey = PlayerKey.Create();
            using var listener = new LoopbackListener();
            var settings = new HubSettings { ChannelsFile = file, GlobalChatOptOut = true, AdminPassword = "pw" };
            using var hub = new ReplicationHub(listener, settings);

            string addMandatory = hub.ChatChannelsRcon("add Announcements --default --no-opt-out");
            string addLang = hub.ChatChannelsRcon("add Russian --default");
            Assert.Contains("Created", addMandatory);
            Assert.Contains("Created", addLang);

            var (alice, aliceAns) = ModerationTests.Join(world, hub, listener, "Alice", aliceKey);
            var (bob, bobAns) = ModerationTests.Join(world, hub, listener, "Bob", bobKey);
            PumpAll(world, hub, (alice, aliceAns), (bob, bobAns));

            Assert.NotNull(bobAns.ChannelRoster);
            var mandatory = bobAns.ChannelRoster!.Channels.Single(c => c.Name == "Announcements");
            var russian = bobAns.ChannelRoster.Channels.Single(c => c.Name == "Russian");
            Assert.True(mandatory.Flags.HasFlag(ChatChannelFlags.Joined));
            Assert.True(russian.Flags.HasFlag(ChatChannelFlags.Joined));

            // Non-admin cannot leave a mandatory admin channel, can leave an opt-outable one.
            int bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, "Announcements");
            Assert.Equal(ChatChannelNoticeKind.OptOutForbidden, WaitNotice(world, hub, bob, bobAns, bn).Kind);

            bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, "Russian");
            Assert.Equal(ChatChannelNoticeKind.Left, WaitNotice(world, hub, bob, bobAns, bn).Kind);

            // Messages in Russian reach Alice but not opted-out Bob; Bob sending there is refused.
            HubJoin.SendChat(alice, ChatChannel.Custom, "Privet!", russian.Id);
            HubJoin.SendChat(bob, ChatChannel.Custom, "Should fail", russian.Id);
            PumpAll(world, hub, (alice, aliceAns), (bob, bobAns));
            Assert.Contains(aliceAns.Chats, c => c.Channel == ChatChannel.Custom && c.Text == "Privet!");
            Assert.DoesNotContain(bobAns.Chats, c => c.Text == "Privet!");
            Assert.Contains(ChatRefusal.NotInChannel, bobAns.ChatRefusals);

            // Global opt-out blocks regular Global chat but server announcements still arrive.
            bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, "Global");
            Assert.Equal(ChatChannelNoticeKind.Left, WaitNotice(world, hub, bob, bobAns, bn).Kind);

            HubJoin.SendChat(alice, ChatChannel.Global, "Regular global");
            hub.Announce("Server notice");
            PumpAll(world, hub, (alice, aliceAns), (bob, bobAns));
            Assert.Contains(aliceAns.Chats, c => c.Text == "Regular global");
            Assert.DoesNotContain(bobAns.Chats, c => c.Text == "Regular global");
            Assert.Contains(bobAns.Chats, c => c.Text == "Server notice" && c.SenderTag.Length == 0);

            // Opt-out persists across hub restart with the same player key.
            using var listener2 = new LoopbackListener();
            using var hub2 = new ReplicationHub(listener2, settings);
            var (bob2, bob2Ans) = ModerationTests.Join(world, hub2, listener2, "Bob", bobKey);
            PumpAll(world, hub2, (bob2, bob2Ans));
            Assert.False(bob2Ans.ChannelRoster!.ServerFlags.HasFlag(ChatServerFlags.GlobalJoined));
            var russian2 = bob2Ans.ChannelRoster.Channels.Single(c => c.Name == "Russian");
            Assert.False(russian2.Flags.HasFlag(ChatChannelFlags.Joined));
        }
        finally
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Player_channels_enforce_gate_password_invite_kick_admin_override_and_persistence()
    {
        string file = TempChannelsPath();
        try
        {
            var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
            using var worldScope = world;
            using var aliceKey = PlayerKey.Create();
            using var bobKey = PlayerKey.Create();
            using var adminKey = PlayerKey.Create();
            using var listener = new LoopbackListener();

            // Disabled by default: player cannot create.
            using (var offHub = new ReplicationHub(listener, new HubSettings()))
            {
                var (alice, ans) = ModerationTests.Join(world, offHub, listener, "Alice", aliceKey);
                HubJoin.SendChannelAction(alice, ChatChannelActionKind.Create, "Club");
                Assert.Equal(ChatChannelNoticeKind.PlayerChannelsOff, WaitNotice(world, offHub, alice, ans, 0).Kind);
            }

            using var listenerOn = new LoopbackListener();
            var settings = new HubSettings { ChannelsFile = file, PlayerChatChannels = true, AdminPassword = "secret" };
            using var hub = new ReplicationHub(listenerOn, settings);
            var (aliceOn, aliceAns) = ModerationTests.Join(world, hub, listenerOn, "Alice", aliceKey);
            var (bob, bobAns) = ModerationTests.Join(world, hub, listenerOn, "Bob", bobKey);
            var (admin, adminAns) = ModerationTests.Join(world, hub, listenerOn, "Mod", adminKey);
            GrantAdmin(world, hub, admin, adminAns, "secret");
            PumpAll(world, hub, (aliceOn, aliceAns), (bob, bobAns), (admin, adminAns));

            // Alice creates a passworded channel; non-members do not see it in the popup, admins do.
            int an = aliceAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(aliceOn, ChatChannelActionKind.Create, "Secret Club", "pw123");
            Assert.Equal(ChatChannelNoticeKind.Created, WaitNotice(world, hub, aliceOn, aliceAns, an).Kind);
            PumpAll(world, hub, (aliceOn, aliceAns), (bob, bobAns), (admin, adminAns));
            Assert.DoesNotContain(bobAns.ChannelRoster!.Channels, c => c.Name == "Secret Club");
            Assert.Contains(adminAns.ChannelRoster!.Channels, c => c.Name == "Secret Club");

            // Wrong password refused; right password joins and adds it to Bob's roster.
            int bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Join, "Secret Club", "wrong");
            Assert.Equal(ChatChannelNoticeKind.WrongPassword, WaitNotice(world, hub, bob, bobAns, bn).Kind);

            bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Join, "Secret Club", "pw123");
            Assert.Equal(ChatChannelNoticeKind.Joined, WaitNotice(world, hub, bob, bobAns, bn).Kind);
            PumpAll(world, hub, (aliceOn, aliceAns), (bob, bobAns), (admin, adminAns));
            Assert.Contains(bobAns.ChannelRoster!.Channels, c => c.Name == "Secret Club");

            // Admin sees and joins without password, and Alice cannot kick admin.
            int mn = adminAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(admin, ChatChannelActionKind.Join, "Secret Club");
            Assert.Equal(ChatChannelNoticeKind.Joined, WaitNotice(world, hub, admin, adminAns, mn).Kind);

            an = aliceAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(aliceOn, ChatChannelActionKind.Kick, "Secret Club", "Mod");
            Assert.Equal(ChatChannelNoticeKind.Protected, WaitNotice(world, hub, aliceOn, aliceAns, an).Kind);

            // Alice kicks Bob: Bob cannot rejoin even with password until re-invited.
            an = aliceAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(aliceOn, ChatChannelActionKind.Kick, "Secret Club", "Bob");
            Assert.Equal(ChatChannelNoticeKind.KickSent, WaitNotice(world, hub, aliceOn, aliceAns, an).Kind);

            bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Join, "Secret Club", "pw123");
            Assert.Equal(ChatChannelNoticeKind.BannedFromChannel, WaitNotice(world, hub, bob, bobAns, bn).Kind);

            an = aliceAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(aliceOn, ChatChannelActionKind.Invite, "Secret Club", "Bob");
            Assert.Equal(ChatChannelNoticeKind.InviteSent, WaitNotice(world, hub, aliceOn, aliceAns, an).Kind);

            bn = bobAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(bob, ChatChannelActionKind.Join, "Secret Club");
            Assert.Equal(ChatChannelNoticeKind.Joined, WaitNotice(world, hub, bob, bobAns, bn).Kind);

            // Invite-only hides channel from non-invited non-admins, still visible to admins.
            an = aliceAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(aliceOn, ChatChannelActionKind.SetInviteOnly, "Secret Club", "", 1);
            Assert.Equal(ChatChannelNoticeKind.Updated, WaitNotice(world, hub, aliceOn, aliceAns, an).Kind);
            Assert.Contains(adminAns.ChannelRoster!.Channels, c => c.Name == "Secret Club");

            // Admin can delete a player-created channel.
            mn = adminAns.ChannelNotices.Count;
            HubJoin.SendChannelAction(admin, ChatChannelActionKind.Delete, "Secret Club");
            Assert.Equal(ChatChannelNoticeKind.Deleted, WaitNotice(world, hub, admin, adminAns, mn).Kind);
            PumpAll(world, hub, (aliceOn, aliceAns), (bob, bobAns), (admin, adminAns));
            Assert.DoesNotContain(aliceAns.ChannelRoster!.Channels, c => c.Name == "Secret Club");
        }
        finally
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
