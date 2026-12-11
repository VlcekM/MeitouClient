using Meitou.Join;

namespace Meitou.Tests.Join;

/// <summary>
/// Join links and <c>+connect</c> (docs/replication.md "## Steam"): <c>meitou://join/...</c> links, the values of <c>+connect</c> and the command line
/// parse to the right target, and anything malformed is refused.
/// </summary>
public sealed class JoinLinkTests
{
    /// <summary>
    /// A lobby's Steam id: the public universe, the chat account type and an account.
    /// </summary>
    const ulong Lobby = 0x0186_0000_0000_1234;

    /// <summary>
    /// A user's Steam id (type 1, an individual), which is not a lobby.
    /// </summary>
    const string User = "76561197960265729";

    [Fact]
    public void LinksParseToTheirTarget()
    {
        Assert.True(JoinParser.TryParseLink($"meitou://join/lobby/{Lobby}", out var lobby));
        Assert.True(lobby.IsLobby);
        Assert.Equal(Lobby, lobby.LobbyId);

        Assert.True(JoinParser.TryParseLink("MEITOU://join/ip/play.example.org:27015/", out var address));
        Assert.False(address.IsLobby);
        Assert.Equal(("play.example.org", 27015), (address.Host, address.Port));

        Assert.True(JoinParser.TryParseLink("meitou://join/ip/[::1]:8080", out var v6));
        Assert.Equal(("::1", 8080), (v6.Host, v6.Port));
    }

    [Fact]
    public void ConnectValuesParseToTheirTarget()
    {
        Assert.True(JoinParser.TryParseConnectValue($"lobby:{Lobby}", out var lobby));
        Assert.Equal(Lobby, lobby.LobbyId);

        Assert.True(JoinParser.TryParseConnectValue("ip:192.168.1.20:27015", out var address));
        Assert.Equal(("192.168.1.20", 27015), (address.Host, address.Port));

        Assert.True(JoinParser.TryParsePresence($"+connect lobby:{Lobby}", out var presence));
        Assert.Equal(Lobby, presence.LobbyId);
    }

    [Fact]
    public void TheTextFormsRoundTrip()
    {
        var lobby = JoinTarget.ForLobby(Lobby)!.Value;
        var address = JoinTarget.ForAddress("::1", 9000)!.Value;
        foreach (var target in new[] { lobby, address })
        {
            Assert.True(JoinParser.TryParseConnectValue(target.ConnectValue, out var fromValue));
            Assert.Equal(target, fromValue);
            Assert.True(JoinParser.TryParseLink(target.Link, out var fromLink));
            Assert.Equal(target, fromLink);
            Assert.True(JoinParser.TryParsePresence(target.PresenceValue, out var fromPresence));
            Assert.Equal(target, fromPresence);
        }

        Assert.Equal("ip:[::1]:9000", address.ConnectValue);
    }

    [Fact]
    public void TheCommandLineGivesTheJoinAndTheRest()
    {
        var plus = JoinParser.FromCommandLine(["--low-end", "+connect", $"lobby:{Lobby}", "--no-gpu"], out string[] rest, out string? problem);
        Assert.Null(problem);
        Assert.Equal(Lobby, plus!.Value.LobbyId);
        Assert.Equal(["--low-end", "--no-gpu"], rest);

        var steam = JoinParser.FromCommandLine(["+connect_lobby", Lobby.ToString()], out _, out problem);
        Assert.Equal(Lobby, steam!.Value.LobbyId);

        var link = JoinParser.FromCommandLine([$"meitou://join/lobby/{Lobby}"], out rest, out problem);
        Assert.Equal(Lobby, link!.Value.LobbyId);
        Assert.Empty(rest);

        Assert.Null(JoinParser.FromCommandLine(["--low-end"], out rest, out problem));
        Assert.Null(problem);
        Assert.Equal(["--low-end"], rest);
    }

    [Theory]
    [InlineData("lobby:")]
    [InlineData("lobby:0")]
    [InlineData("lobby:abc")]
    [InlineData("lobby:-5")]
    [InlineData("lobby:+5")]
    [InlineData("lobby:99999999999999999999999")]
    [InlineData("lobby:" + User)]
    [InlineData("ip:")]
    [InlineData("ip:host")]
    [InlineData("ip:host:")]
    [InlineData("ip:host:0")]
    [InlineData("ip:host:65536")]
    [InlineData("ip:host:12ab")]
    [InlineData("ip:host name:80")]
    [InlineData("ip:host/path:80")]
    [InlineData("ip:user@host:80")]
    [InlineData("ip:-host:80")]
    [InlineData("ip::80")]
    [InlineData("ip:::1:80")]
    [InlineData("ip:[::1:80")]
    [InlineData("ip:[1.2.3.4]:80")]
    [InlineData("tcp:host:80")]
    [InlineData("host:80")]
    [InlineData("")]
    public void MalformedConnectValuesAreRefused(string value)
    {
        Assert.False(JoinParser.TryParseConnectValue(value, out var target));
        Assert.Equal(default, target);
    }

    [Theory]
    [InlineData("meitou://join/")]
    [InlineData("meitou://join")]
    [InlineData("meitou://join/lobby/")]
    [InlineData("meitou://join/lobby/" + User)]
    [InlineData("meitou://join/lobby/1x")]
    [InlineData("meitou://join/ip/host")]
    [InlineData("meitou://join/ip/host:99999")]
    [InlineData("meitou://join/ip/host:80//")]
    [InlineData("meitou://join/other/host:80")]
    [InlineData("meitou://host/ip/host:80")]
    [InlineData("meitou:join/ip/host:80")]
    [InlineData("http://join/ip/host:80")]
    [InlineData("meitou://join/ip/host:80?x=1")]
    [InlineData("meitou://join/ip/host:80#top")]
    [InlineData("meitou://join/ip/ho%20st:80")]
    public void MalformedLinksAreRefused(string link)
    {
        Assert.False(JoinParser.TryParseLink(link, out _));
    }

    [Fact]
    public void MalformedOrDoubledJoinsOnTheCommandLineAreRefused()
    {
        foreach (string[] args in new[]
        {
            new[] { "+connect" },
            new[] { "+connect", "nonsense" },
            new[] { "+connect_lobby", "ip:host:80" },
            new[] { "meitou://join/lobby/zzz" },
            new[] { "+connect", "ip:host:80", "+connect", "ip:other:81" },
            new[] { "+connect", "ip:host:80", "meitou://join/ip/other:81" },
        })
        {
            Assert.Null(JoinParser.FromCommandLine(args, out _, out string? problem));
            Assert.NotNull(problem);
        }

        Assert.Null(JoinTarget.ForLobby(0));
        Assert.Null(JoinTarget.ForAddress("host", 0));
        Assert.Null(JoinTarget.ForAddress("", 80));
        Assert.Null(JoinTarget.ForAddress(new string('a', 300), 80));
    }
}
