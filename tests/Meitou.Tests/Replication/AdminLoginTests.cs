using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Tests.Replication;

/// <summary>
/// The admin login (docs/replication.md "Host and join"): the server's password makes a connection an admin's, a wrong one does not, and five wrong
/// ones lock the address out, for its new connections too.
/// </summary>
public class AdminLoginTests
{
    /// <summary>
    /// The right password makes the connection an admin's and says so; a wrong one leaves it as it was and says that.
    /// </summary>
    [Fact]
    public void The_right_password_makes_an_admin_and_a_wrong_one_does_not()
    {
        using var replies = new HubReplies();
        var admins = new HubAdmins(new HubSettings { AdminPassword = "hunter2" }, replies);
        var (wrong, wrongPeer) = Connect();
        var (right, rightPeer) = Connect();

        Login(admins, wrong, "hunter3");
        Login(admins, right, "hunter2");

        Assert.False(wrong.IsAdmin);
        Assert.Equal(AdminAnswer.Wrong, Answer(wrongPeer));
        Assert.True(right.IsAdmin);
        Assert.Equal(AdminAnswer.Granted, Answer(rightPeer));
    }

    /// <summary>
    /// A server without a password logs nobody in, not even with an empty one.
    /// </summary>
    [Fact]
    public void A_server_without_a_password_logs_nobody_in()
    {
        using var replies = new HubReplies();
        var admins = new HubAdmins(new HubSettings(), replies);
        var (client, peer) = Connect();

        Login(admins, client, "");

        Assert.False(client.IsAdmin);
        Assert.Equal(AdminAnswer.NoPassword, Answer(peer));
    }

    /// <summary>
    /// Five wrong passwords from one address lock it out: a new connection from it is refused even with the right password.
    /// </summary>
    [Fact]
    public void Five_wrong_passwords_lock_the_address_out_for_its_new_connections()
    {
        using var replies = new HubReplies();
        var admins = new HubAdmins(new HubSettings { AdminPassword = "hunter2" }, replies);
        var (guesser, guesserPeer) = Connect();

        for (int i = 0; i < 5; i++)
        {
            Login(admins, guesser, "guess " + i);
            Assert.Equal(AdminAnswer.Wrong, Answer(guesserPeer));
        }

        var (again, againPeer) = Connect();
        Login(admins, again, "hunter2");

        Assert.False(again.IsAdmin);
        Assert.Equal(AdminAnswer.LockedOut, Answer(againPeer));
    }

    /// <summary>
    /// The address wrong passwords count against: an IP address without its port; any other remote end whole.
    /// </summary>
    [Theory]
    [InlineData("1.2.3.4:5000", "1.2.3.4")]
    [InlineData("[::1]:27015", "::1")]
    [InlineData("steam:76561198000000000", "steam:76561198000000000")]
    [InlineData("loopback client", "loopback client")]
    public void An_address_is_an_IP_address_without_its_port(string remote, string address) => Assert.Equal(address, HubAdmins.AddressOf(remote));

    /// <summary>
    /// A hub's client over a loopback link (every one from the same remote end), given its challenge, and the link's other end.
    /// </summary>
    static (HubClient Client, LoopbackConnection Peer) Connect()
    {
        var (server, client) = LoopbackConnection.CreatePair();
        return (new HubClient(server) { Nonce = JoinProof.NewNonce() }, client);
    }

    /// <summary>
    /// <paramref name="client"/> logs in with <paramref name="password"/>, proven for its challenge as a client proves it.
    /// </summary>
    static void Login(HubAdmins admins, HubClient client, string password) =>
        admins.Authenticate(client, client.Nonce!, JoinProof.AdminAnswer(password, client.Nonce), []);

    /// <summary>
    /// The admin answer that reached <paramref name="peer"/>.
    /// </summary>
    static AdminAnswer Answer(LoopbackConnection peer)
    {
        Assert.True(peer.TryReceive(out var message));
        using (message)
        {
            Assert.Equal((byte)ServerMessage.AdminGrant, message.Span[0]);
            return (AdminAnswer)message.Span[1];
        }
    }
}
