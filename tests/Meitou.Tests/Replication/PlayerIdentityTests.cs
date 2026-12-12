using Meitou.Simulation;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// Who a player is on a server (docs/replication.md "Identity"): the key that signs the hub's challenge, not the name the hello gives.
/// </summary>
public class PlayerIdentityTests
{
    /// <summary>
    /// How many hub frames a join may take before the test fails (a loopback join takes a few).
    /// </summary>
    const int MaxFrames = 200;

    /// <summary>
    /// Two players named alike get two seats and neither closes the other's connection; the first, back under another name with its key, gets its
    /// seat again under the new name. Catches a seat found by name, and a name that lets one player take another's seat.
    /// </summary>
    [Fact]
    public void A_seat_belongs_to_the_key_whatever_the_name()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener);
        using var alice = PlayerKey.Create();
        using var other = PlayerKey.Create();

        var (first, firstAnswers) = Join(world, hub, listener, "alice", alice);
        var (twin, twinAnswers) = Join(world, hub, listener, "alice", other);
        Assert.NotEqual(firstAnswers.Seat, twinAnswers.Seat);
        Assert.True(first.IsOpen);

        var (renamed, renamedAnswers) = Join(world, hub, listener, "carol", alice);
        Assert.Equal(firstAnswers.Seat, renamedAnswers.Seat);
        Assert.False(first.IsOpen);
        Assert.True(twin.IsOpen);
        var seat = world.Players.Seat(renamedAnswers.Seat!.Value)!;
        Assert.Equal("carol", seat.PlayerName);
        Assert.Equal(alice.Identity, seat.PlayerId);
        renamed.Dispose();
        twin.Dispose();
        first.Dispose();
    }

    /// <summary>
    /// A signature of another connection's challenge (a recorded proof sent again), or of the right challenge by another key than the hello's, is
    /// refused. Catches a hub that takes any valid signature, or one not of the key it names.
    /// </summary>
    [Fact]
    public void A_proof_of_another_challenge_or_by_another_key_is_refused()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener);
        using var key = PlayerKey.Create();
        using var thief = PlayerKey.Create();

        var (recorded, recordedAnswers) = Challenged(world, hub, listener, key);
        var (replay, replayAnswers) = Challenged(world, hub, listener, key);
        HubJoin.SendProof(replay, key.Sign(recordedAnswers.Challenges[0]));
        var (forged, forgedAnswers) = Challenged(world, hub, listener, key);
        HubJoin.SendProof(forged, thief.Sign(forgedAnswers.Challenges[0]));

        Pump(world, hub, () =>
        {
            HubJoin.Take(replay, replayAnswers, null);
            HubJoin.Take(forged, forgedAnswers, null);
            return replayAnswers.Rejected is not null && forgedAnswers.Rejected is not null;
        });
        Assert.Equal("the player key's proof is wrong", replayAnswers.Rejected);
        Assert.Equal("the player key's proof is wrong", forgedAnswers.Rejected);
        Assert.Null(replayAnswers.Seat);
        Assert.Null(forgedAnswers.Seat);
        recorded.Dispose();
        replay.Dispose();
        forged.Dispose();
    }

    /// <summary>
    /// With a limit of one player and alice seated, a new player is refused as the server being full, alice back on a new connection while her old
    /// one is still open gets her seat again, and the host is seated past the limit. Catches a limit that counts a reconnect against itself, or
    /// refuses the host.
    /// </summary>
    [Fact]
    public void The_player_limit_refuses_newcomers_only()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        using var listener = new LoopbackListener();
        using var hub = new ReplicationHub(listener, new HubSettings { MaxPlayers = 1, HostToken = "token" });
        using var alice = PlayerKey.Create();
        using var bob = PlayerKey.Create();
        using var hostKey = PlayerKey.Create();

        var (first, firstAnswers) = Join(world, hub, listener, "alice", alice);
        var (refused, refusedAnswers) = Challenged(world, hub, listener, bob);
        HubJoin.SendProof(refused, bob.Sign(refusedAnswers.Challenges[0]));
        Pump(world, hub, () =>
        {
            HubJoin.Take(refused, refusedAnswers, null);
            return refusedAnswers.Rejected is not null;
        });
        Assert.Equal("the server is full", refusedAnswers.Rejected);

        var (back, backAnswers) = Join(world, hub, listener, "alice", alice);
        Assert.Equal(firstAnswers.Seat, backAnswers.Seat);

        var (host, hostAnswers) = Challenged(world, hub, listener, hostKey);
        HubJoin.SendHostProof(host, hostKey, "token", hostAnswers.Challenges[0]);
        Pump(world, hub, () =>
        {
            HubJoin.Take(host, hostAnswers, null);
            return hostAnswers.Seat is not null || hostAnswers.Rejected is not null;
        });
        Assert.Null(hostAnswers.Rejected);
        host.Dispose();
        back.Dispose();
        refused.Dispose();
        first.Dispose();
    }

    /// <summary>
    /// Connects as <paramref name="name"/> holding <paramref name="key"/> and runs the world and the hub until the welcome came.
    /// </summary>
    static (LoopbackConnection Connection, HubJoin.Answers Answers) Join(SimWorld world, ReplicationHub hub, LoopbackListener listener, string name,
        PlayerKey key)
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
    /// Connects saying hello with <paramref name="key"/> and runs the hub until its challenge came, left unanswered.
    /// </summary>
    static (LoopbackConnection Connection, HubJoin.Answers Answers) Challenged(SimWorld world, ReplicationHub hub, LoopbackListener listener,
        PlayerKey key)
    {
        var connection = listener.Connect();
        var answers = new HubJoin.Answers();
        HubJoin.SendHello(connection, "player", key);
        Pump(world, hub, () =>
        {
            HubJoin.Take(connection, answers, null);
            return answers.Challenges.Count > 0;
        });
        return (connection, answers);
    }

    /// <summary>
    /// Ticks the world and runs a hub frame until <paramref name="done"/>, at most <see cref="MaxFrames"/> times.
    /// </summary>
    static void Pump(SimWorld world, ReplicationHub hub, Func<bool> done)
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
