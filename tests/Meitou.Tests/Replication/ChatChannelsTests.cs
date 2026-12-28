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

    [Fact]
    public void Corrupt_channels_file_is_not_overwritten()
    {
        string file = TempChannelsPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            const string broken = "{ not valid json";
            File.WriteAllText(file, broken);

            var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
            using var worldScope = world;
            using var listener = new LoopbackListener();
            using var hub = new ReplicationHub(listener, new HubSettings { ChannelsFile = file });

            string reply = hub.ChatChannelsRcon("add Market --default");
            Assert.Contains("Failed", reply);
            Assert.Equal(broken, File.ReadAllText(file));
        }
        finally
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void All_view_filters_out_opted_out_topics_while_keeping_announcements()
    {
        var global = new ChatEntry(ChatChannel.Global, "Alice", "aaaa", "hi", 1);
        var server = new ChatEntry(ChatChannel.Global, "Server", "", "reboot soon", 2) { IsServer = true, IsAdmin = true };
        var custom = new ChatEntry(ChatChannel.Custom, "Bob", "bbbb", "selling sword", 3) { CustomChannelId = 5, CustomChannelName = "Trade" };

        Assert.False(ChatLog.MatchesTopic(global, null, t => t != ChatTopic.Global));
        Assert.True(ChatLog.MatchesTopic(server, null, t => t != ChatTopic.Global));
        Assert.False(ChatLog.MatchesTopic(custom, null, t => t != ChatTopic.Custom(5)));
        Assert.True(ChatLog.MatchesTopic(custom, null, t => t == ChatTopic.Custom(5)));

        // Notice format strings must use 1-based Loc.Format placeholders (no literal {0}/{1}/{2}).
        Assert.Equal("Joined channel [Trade].", ChatBox.FormatChannelNotice(new ChatChannelNotice(ChatChannelNoticeKind.Joined, "Trade", "")));
        Assert.Equal("Left channel [Russian].", ChatBox.FormatChannelNotice(new ChatChannelNotice(ChatChannelNoticeKind.Left, "Russian", "")));
        Assert.Equal("You were kicked from channel [Trade] by Alice.",
            ChatBox.FormatChannelNotice(new ChatChannelNotice(ChatChannelNoticeKind.Kicked, "Trade", "Alice")));
        Assert.Equal("Alice invited you to channel [Secret]. Type /join \"Secret\" to join.",
            ChatBox.FormatChannelNotice(new ChatChannelNotice(ChatChannelNoticeKind.Invited, "Secret", "Alice")));
        Assert.Equal("[Trade] (joined, 3 online)",
            Meitou.Localisation.Loc.Tr("[{1}] ({2}, {3} online)", "Trade", "joined", 3));
    }

    [Fact]
    public void Wire_rejects_overflowing_counts_and_channel_ids_and_reports_password_too_long()
    {
        using var writer = new WireWriter();
        writer.WriteByte(0); // ServerFlags
        writer.WriteVarUInt(1UL << 32); // wraps to 0 if cast blindly to int
        var reader = new WireReader();
        reader.Reset(writer.Written.ToArray());
        Assert.Throws<WireException>(() => HubProtocol.ReadChatChannels(reader));

        writer.Reset();
        writer.WriteByte((byte)ChatChannel.Custom);
        writer.WriteString("hi");
        writer.WriteVarUInt(65537UL); // wraps to 1 if cast blindly to ushort
        reader.Reset(writer.Written.ToArray());
        Assert.Throws<WireException>(() => HubProtocol.ReadChatMessage(reader));

        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var aliceKey = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings { PlayerChatChannels = true });
        var (alice, aliceAns) = ModerationTests.Join(world, hub, listener, "Alice", aliceKey);
        HubJoin.SendChannelAction(alice, ChatChannelActionKind.Create, "LongPw", new string('x', HubProtocol.MaxChannelPasswordChars + 1));
        Assert.Equal(ChatChannelNoticeKind.PasswordTooLong, WaitNotice(world, hub, alice, aliceAns, 0).Kind);
    }

    [Fact]
    public void Opt_out_sync_burst_and_owner_visibility_after_leaving_private_channel_work()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var aliceKey = PlayerKey.Create();
        using var bobKey = PlayerKey.Create();
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings { PlayerChatChannels = true, GlobalChatOptOut = true });
        for (int i = 1; i <= 7; i++) hub.ChatChannelsRcon($"add Default{i} --default");

        var (alice, aliceAns) = ModerationTests.Join(world, hub, listener, "Alice", aliceKey);
        var (bob, bobAns) = ModerationTests.Join(world, hub, listener, "Bob", bobKey);
        PumpAll(world, hub, (alice, aliceAns), (bob, bobAns));

        // 8 opt-outs in one burst (more than ChatBurst = 5) all succeed on the dedicated action bucket.
        HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, "Global");
        for (int i = 1; i <= 7; i++) HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, $"Default{i}");
        ModerationTests.Pump(world, hub, () =>
        {
            HubJoin.Take(bob, bobAns, null);
            return bobAns.ChannelNotices.Count >= 8;
        });
        Assert.All(bobAns.ChannelNotices, n => Assert.Equal(ChatChannelNoticeKind.Left, n.Kind));

        // Owner keeps visibility of their own passworded channel after leaving it.
        int an = aliceAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(alice, ChatChannelActionKind.Create, "MyVault", "pw");
        Assert.Equal(ChatChannelNoticeKind.Created, WaitNotice(world, hub, alice, aliceAns, an).Kind);
        an = aliceAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(alice, ChatChannelActionKind.Leave, "MyVault");
        Assert.Equal(ChatChannelNoticeKind.Left, WaitNotice(world, hub, alice, aliceAns, an).Kind);
        PumpAll(world, hub, (alice, aliceAns), (bob, bobAns));
        Assert.Contains(aliceAns.ChannelRoster!.Channels, c => c.Name == "MyVault" && c.Flags.HasFlag(ChatChannelFlags.CanManage));
        Assert.DoesNotContain(bobAns.ChannelRoster!.Channels, c => c.Name == "MyVault");
    }

    [Fact]
    public void Edge_cases_mandatory_admin_leave_optout_flip_default_kick_reinvite_self_kick_and_unicode_work()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var aliceKey = PlayerKey.Create();
        using var bobKey = PlayerKey.Create();
        using var adminKey = PlayerKey.Create();
        using var listener = new LoopbackListener();
        var settings = new HubSettings { PlayerChatChannels = true, GlobalChatOptOut = true, AdminPassword = "pw" };
        using var hub = new ReplicationHub(listener, settings);

        Assert.Contains("Created", hub.ChatChannelsRcon("add Mandatory --default --no-opt-out"));
        Assert.Contains("Created", hub.ChatChannelsRcon("add Русский --default"));

        var (alice, aliceAns) = ModerationTests.Join(world, hub, listener, "Alice", aliceKey);
        var (bob, bobAns) = ModerationTests.Join(world, hub, listener, "Bob", bobKey);
        var (admin, adminAns) = ModerationTests.Join(world, hub, listener, "Mod", adminKey);
        GrantAdmin(world, hub, admin, adminAns, "pw");
        PumpAll(world, hub, (alice, aliceAns), (bob, bobAns), (admin, adminAns));

        // 1. Admin can actually leave a mandatory (--no-opt-out) channel and stop receiving its messages.
        int mn = adminAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Leave, "Mandatory");
        Assert.Equal(ChatChannelNoticeKind.Left, WaitNotice(world, hub, admin, adminAns, mn).Kind);
        PumpAll(world, hub, (alice, aliceAns), (admin, adminAns));
        Assert.False(adminAns.ChannelRoster!.Channels.Single(c => c.Name == "Mandatory").Flags.HasFlag(ChatChannelFlags.Joined));

        var mandId = aliceAns.ChannelRoster!.Channels.Single(c => c.Name == "Mandatory").Id;
        HubJoin.SendChat(alice, ChatChannel.Custom, "Mand ping", mandId);
        PumpAll(world, hub, (alice, aliceAns), (bob, bobAns), (admin, adminAns));
        Assert.Contains(bobAns.Chats, c => c.Text == "Mand ping");
        Assert.DoesNotContain(adminAns.Chats, c => c.Text == "Mand ping");

        // 2. Unicode channel name works; Bob opts out of default channel, then admin flips --opt-out off pulling Bob back in.
        int bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, "Русский");
        Assert.Equal(ChatChannelNoticeKind.Left, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        PumpAll(world, hub, (bob, bobAns));
        Assert.False(bobAns.ChannelRoster!.Channels.Single(c => c.Name == "Русский").Flags.HasFlag(ChatChannelFlags.Joined));

        Assert.Contains("Updated", hub.ChatChannelsRcon("set Русский --opt-out off"));
        PumpAll(world, hub, (bob, bobAns));
        Assert.True(bobAns.ChannelRoster!.Channels.Single(c => c.Name == "Русский").Flags.HasFlag(ChatChannelFlags.Joined));

        // 3. Kicking Bob from a --default channel and later re-inviting keeps Bob out until Bob explicitly joins.
        mn = adminAns.ChannelNotices.Count;
        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Kick, "Русский", "Bob");
        Assert.Equal(ChatChannelNoticeKind.KickSent, WaitNotice(world, hub, admin, adminAns, mn).Kind);
        Assert.Equal(ChatChannelNoticeKind.Kicked, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        PumpAll(world, hub, (bob, bobAns), (admin, adminAns));
        Assert.DoesNotContain(bobAns.ChannelRoster!.Channels, c => c.Name == "Русский");

        mn = adminAns.ChannelNotices.Count;
        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Invite, "Русский", "Bob");
        Assert.Equal(ChatChannelNoticeKind.InviteSent, WaitNotice(world, hub, admin, adminAns, mn).Kind);
        Assert.Equal(ChatChannelNoticeKind.Invited, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        PumpAll(world, hub, (bob, bobAns));
        var ruView = bobAns.ChannelRoster!.Channels.Single(c => c.Name == "Русский");
        Assert.True(ruView.Flags.HasFlag(ChatChannelFlags.Invited));
        Assert.False(ruView.Flags.HasFlag(ChatChannelFlags.Joined));

        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(bob, ChatChannelActionKind.Join, "Русский");
        Assert.Equal(ChatChannelNoticeKind.Joined, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        PumpAll(world, hub, (bob, bobAns));
        Assert.True(bobAns.ChannelRoster!.Channels.Single(c => c.Name == "Русский").Flags.HasFlag(ChatChannelFlags.Joined));

        // 4. Inviting someone who is already a member reports AlreadyMember with target name (no duplicate invite spam).
        mn = adminAns.ChannelNotices.Count;
        int bobBefore = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Invite, "Русский", "Bob");
        var already = WaitNotice(world, hub, admin, adminAns, mn);
        Assert.Equal(ChatChannelNoticeKind.AlreadyMember, already.Kind);
        Assert.Equal("Bob", already.Detail);
        Assert.Equal("Bob is already in channel [Русский].", ChatBox.FormatChannelNotice(already));
        PumpAll(world, hub, (bob, bobAns));
        Assert.Equal(bobBefore, bobAns.ChannelNotices.Count);

        // 5. Self-kick is refused as Protected, and admin joining a nonexistent channel gets NotFound even when player channels are off.
        int an = aliceAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(alice, ChatChannelActionKind.Create, "Squad Alpha");
        Assert.Equal(ChatChannelNoticeKind.Created, WaitNotice(world, hub, alice, aliceAns, an).Kind);
        an = aliceAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(alice, ChatChannelActionKind.Kick, "Squad Alpha", "Alice");
        Assert.Equal(ChatChannelNoticeKind.Protected, WaitNotice(world, hub, alice, aliceAns, an).Kind);

        Assert.Contains("off", hub.ChatChannelsRcon("allow-players off"));
        mn = adminAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Join, "DoesNotExist");
        Assert.Equal(ChatChannelNoticeKind.NotFound, WaitNotice(world, hub, admin, adminAns, mn).Kind);

        // 6. Quoted argument splitting handles spaces and escaped quotes cleanly.
        var split = HubProtocol.SplitArgs("\"Squad Alpha\" \"my \\\"secret\\\" pw\"");
        Assert.Equal(["Squad Alpha", "my \"secret\" pw"], split);

        // 7. Backslashes are rejected in channel names so quoted /join prompts never break.
        Assert.False(HubChatChannels.TryNormalizeName("Clan\\", out _));
        Assert.True(HubChatChannels.TryNormalizeName("Clan Alpha", out _));

        // 8. Kick -> --opt-out off -> Invite keeps Bob invited (not auto-joined), and admin --opt-out off locks player channels for non-managers.
        mn = adminAns.ChannelNotices.Count;
        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Kick, "Русский", "Bob");
        Assert.Equal(ChatChannelNoticeKind.KickSent, WaitNotice(world, hub, admin, adminAns, mn).Kind);
        Assert.Equal(ChatChannelNoticeKind.Kicked, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        Assert.Contains("Updated", hub.ChatChannelsRcon("set Русский --opt-out on"));
        Assert.Contains("Updated", hub.ChatChannelsRcon("set Русский --opt-out off"));
        mn = adminAns.ChannelNotices.Count;
        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Invite, "Русский", "Bob");
        Assert.Equal(ChatChannelNoticeKind.InviteSent, WaitNotice(world, hub, admin, adminAns, mn).Kind);
        Assert.Equal(ChatChannelNoticeKind.Invited, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        PumpAll(world, hub, (bob, bobAns));
        var ruPending = bobAns.ChannelRoster!.Channels.Single(c => c.Name == "Русский");
        Assert.True(ruPending.Flags.HasFlag(ChatChannelFlags.Invited));
        Assert.False(ruPending.Flags.HasFlag(ChatChannelFlags.Joined));

        // 9. Admin kicking a player-channel owner revokes owner management until re-invited; --opt-out off on player channel blocks regular members.
        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(bob, ChatChannelActionKind.Join, "Squad Alpha");
        Assert.Equal(ChatChannelNoticeKind.Joined, WaitNotice(world, hub, bob, bobAns, bn).Kind);
        Assert.Contains("Updated", hub.ChatChannelsRcon("set \"Squad Alpha\" --opt-out off"));
        bn = bobAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(bob, ChatChannelActionKind.Leave, "Squad Alpha");
        Assert.Equal(ChatChannelNoticeKind.OptOutForbidden, WaitNotice(world, hub, bob, bobAns, bn).Kind);

        mn = adminAns.ChannelNotices.Count;
        an = aliceAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(admin, ChatChannelActionKind.Kick, "Squad Alpha", "Alice");
        Assert.Equal(ChatChannelNoticeKind.KickSent, WaitNotice(world, hub, admin, adminAns, mn).Kind);
        Assert.Equal(ChatChannelNoticeKind.Kicked, WaitNotice(world, hub, alice, aliceAns, an).Kind);
        an = aliceAns.ChannelNotices.Count;
        HubJoin.SendChannelAction(alice, ChatChannelActionKind.Invite, "Squad Alpha", "Alice");
        Assert.Equal(ChatChannelNoticeKind.NotAllowed, WaitNotice(world, hub, alice, aliceAns, an).Kind);

        // 10. RCON log redaction hides channel passwords while keeping --password off readable.
        Assert.Equal("channels add Vault --password ***", RconCommands.RedactForLog("channels", "channels add Vault --password supersecret"));
        Assert.Equal("channels set Vault --password off", RconCommands.RedactForLog("channels", "channels set Vault --password off"));
    }
}
