using Meitou.Simulation;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// The server's moderation (docs/replication.md "Moderation"): who may kick, ban and mute, and what keeps a ban.
/// </summary>
public sealed class ModerationTests : IDisposable
{
    /// <summary>
    /// How many hub frames an answer may take before the test fails.
    /// </summary>
    const int MaxFrames = 200;

    /// <summary>
    /// The folder of the test's moderation file, deleted after.
    /// </summary>
    readonly string _folder = Path.Combine(Path.GetTempPath(), "meitou-moderation-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// The test's moderation file.
    /// </summary>
    string File => Path.Combine(_folder, "moderation.json");

    /// <summary>
    /// Deletes the test's folder.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>
    /// A ban written by one store is read by another on the same file (a restart) until it ends, and is gone once lifted; a file that cannot be read
    /// refuses changes and is left as it was. Catches bans kept only in memory, an expiry that never ends a ban, and a broken file written over.
    /// </summary>
    [Fact]
    public void A_ban_outlives_the_store_until_it_ends_or_is_lifted()
    {
        var now = DateTime.UtcNow;
        var ban = new BanRecord("key_00112233445566778899aabbccddeeff", "anna", "griefing", "server", "the server", now, now.AddHours(1));
        Assert.True(new ModerationFile(File).Ban(ban));

        var restarted = new ModerationFile(File);
        Assert.Equal("griefing", restarted.BanOf(ban.PlayerId, now)?.Reason);
        Assert.Null(restarted.BanOf(ban.PlayerId, now.AddHours(2)));
        Assert.True(restarted.Unban(ban.PlayerId));
        Assert.Null(new ModerationFile(File).BanOf(ban.PlayerId, now));

        System.IO.File.WriteAllText(File, "{ not json");
        var broken = new ModerationFile(File);
        Assert.False(broken.Readable);
        Assert.False(broken.Ban(ban));
        Assert.Equal("{ not json", System.IO.File.ReadAllText(File));
    }

    /// <summary>
    /// An admin bans a player and changes the world settings but may not save or switch the mode; a plain player may do neither; nobody bans the host or themselves. The banned
    /// player is refused under another name and by a restarted server, with the reason, until the ban is lifted. Catches moderation gated on the
    /// client alone, admins given the host's powers, and a ban that a rename or a restart drops.
    /// </summary>
    [Fact]
    public void An_admin_bans_without_the_hosts_powers_and_a_player_cannot_moderate()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        var settings = new HubSettings { HostToken = "token", AdminPassword = "password", ModerationFile = File };
        using var hostKey = PlayerKey.Create();
        using var adminKey = PlayerKey.Create();
        using var playerKey = PlayerKey.Create();

        using (var listener = new LoopbackListener())
        using (var hub = new ReplicationHub(listener, settings))
        {
            var (host, _) = JoinAsHost(world, hub, listener, hostKey, settings.HostToken);
            var (admin, adminAnswers) = Join(world, hub, listener, "admin", adminKey);
            var (player, playerAnswers) = Join(world, hub, listener, "anna", playerKey);
            LogIn(world, hub, admin, adminAnswers, settings.AdminPassword);

            Assert.Equal(HostResult.NotAdmin, Ask(world, hub, player, playerAnswers, HostRequestKind.Ban, BanText(adminKey.Identity)));
            // The quick pair's rule-off answer, as an empty Load gets (docs/replication.md "Host and join").
            Assert.Equal(HostResult.Off, Ask(world, hub, admin, adminAnswers, HostRequestKind.Save, ""));
            Assert.Equal(HostResult.NotHost, Ask(world, hub, admin, adminAnswers, HostRequestKind.SetMode, "clans"));
            // The world settings (the mods' server-wide ones among them) are an admin's to change; no host actions here, so the admin's is Busy.
            Assert.Equal(HostResult.NotAdmin, Ask(world, hub, player, playerAnswers, HostRequestKind.WorldSettings, "{}"));
            Assert.Equal(HostResult.Busy, Ask(world, hub, admin, adminAnswers, HostRequestKind.WorldSettings, "{}"));
            Assert.Equal(HostResult.Protected, Ask(world, hub, admin, adminAnswers, HostRequestKind.Ban, BanText(hostKey.Identity)));
            Assert.Equal(HostResult.Protected, Ask(world, hub, admin, adminAnswers, HostRequestKind.Ban, BanText(adminKey.Identity)));
            Assert.Equal(HostResult.Ok, Ask(world, hub, admin, adminAnswers, HostRequestKind.Ban, BanText(playerKey.Identity)));
            Pump(world, hub, () => !player.IsOpen);
            Assert.False(player.IsOpen);

            var (renamed, renamedAnswers) = Refused(world, hub, listener, "carol", playerKey);
            Assert.StartsWith("banned by admin", renamedAnswers.Rejected);
            Assert.Contains("griefing", renamedAnswers.Rejected);
            renamed.Dispose();
            player.Dispose();
            admin.Dispose();
            host.Dispose();
        }

        using var restartedListener = new LoopbackListener();
        using var restarted = new ReplicationHub(restartedListener, settings);
        var (again, againAnswers) = Refused(world, restarted, restartedListener, "anna", playerKey);
        Assert.StartsWith("banned by admin", againAnswers.Rejected);
        again.Dispose();

        Assert.Equal(HostResult.Ok, restarted.Moderate(HostRequestKind.Unban, playerKey.Identity));
        var (back, backAnswers) = Join(world, restarted, restartedListener, "anna", playerKey);
        Assert.NotNull(backAnswers.Seat);
        back.Dispose();
    }

    /// <summary>
    /// A ban request's text: the identity for an hour, for griefing.
    /// </summary>
    static string BanText(string identity) => identity + "\n60\ngriefing";

    /// <summary>
    /// Connects as <paramref name="name"/> holding <paramref name="key"/> and runs the world and the hub until the welcome came.
    /// </summary>
    internal static (LoopbackConnection Connection, HubJoin.Answers Answers) Join(SimWorld world, ReplicationHub hub, LoopbackListener listener,
        string name, PlayerKey key)
    {
        var connection = listener.Connect();
        var answers = new HubJoin.Answers();
        HubJoin.SendHello(connection, name, key);
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, key);
            return answers.Seat is not null;
        });
        return (connection, answers);
    }

    /// <summary>
    /// Connects as <paramref name="name"/> holding <paramref name="key"/> and runs the hub until the refusal came.
    /// </summary>
    static (LoopbackConnection Connection, HubJoin.Answers Answers) Refused(SimWorld world, ReplicationHub hub, LoopbackListener listener, string name,
        PlayerKey key)
    {
        var connection = listener.Connect();
        var answers = new HubJoin.Answers();
        HubJoin.SendHello(connection, name, key);
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, key);
            return answers.Rejected is not null;
        });
        return (connection, answers);
    }

    /// <summary>
    /// Joins as the host: the host proof of the challenge before the key's proof, as <see cref="ReplicaLink"/> sends them.
    /// </summary>
    static (LoopbackConnection Connection, HubJoin.Answers Answers) JoinAsHost(SimWorld world, ReplicationHub hub, LoopbackListener listener,
        PlayerKey key, string token)
    {
        var connection = listener.Connect();
        var answers = new HubJoin.Answers();
        HubJoin.SendHello(connection, "host", key);
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, null);
            return answers.Challenges.Count > 0;
        });

        HubJoin.SendHostProof(connection, key, token, answers.Challenges[0]);
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, null);
            return answers.Seat is not null;
        });
        return (connection, answers);
    }

    /// <summary>
    /// Logs the connection in as an admin with <paramref name="password"/> and runs the hub until it was granted.
    /// </summary>
    static void LogIn(SimWorld world, ReplicationHub hub, LoopbackConnection connection, HubJoin.Answers answers, string password)
    {
        HubJoin.SendAnswer(connection, ClientMessage.AdminAuth, JoinProof.AdminAnswer(password, answers.Challenges[0]));
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, null);
            return answers.AdminGrant is not null;
        });
        Assert.Equal(AdminAnswer.Granted, answers.AdminGrant);
    }

    /// <summary>
    /// Sends a host request and runs the hub until it was answered; the result.
    /// </summary>
    internal static HostResult Ask(SimWorld world, ReplicationHub hub, LoopbackConnection connection, HubJoin.Answers answers, HostRequestKind kind,
        string text)
    {
        int before = answers.HostResults.Count;
        HubJoin.SendHostRequest(connection, kind, text);
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, null);
            return answers.HostResults.Count > before;
        });
        return answers.HostResults[before].Result;
    }

    /// <summary>
    /// Ticks the world and runs a hub frame until <paramref name="done"/>, at most <see cref="MaxFrames"/> times.
    /// </summary>
    internal static void Pump(SimWorld world, ReplicationHub hub, Func<bool> done)
    {
        for (int i = 0; i < MaxFrames; i++)
        {
            world.RunTicks(1);
            hub.Frame(world);
            if (done()) return;
        }

        Assert.Fail($"the hub did not answer in {MaxFrames} frames");
    }
}
