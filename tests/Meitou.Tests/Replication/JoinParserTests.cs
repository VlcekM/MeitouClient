using Meitou.Join;

namespace Meitou.Tests.Replication;

/// <summary>
/// <see cref="JoinParser.TryParseDirectConnect"/>: parses direct-connect server addresses typed or pasted into the launcher's Servers tab.
/// </summary>
public class JoinParserTests
{
    [Theory]
    [InlineData("1.2.3.4:27015", "1.2.3.4", 27015)]
    [InlineData("  10.0.0.5:28000  ", "10.0.0.5", 28000)]
    [InlineData("example.com:27015", "example.com", 27015)]
    [InlineData("play.my-server.net:7777", "play.my-server.net", 7777)]
    [InlineData("localhost:27015", "localhost", 27015)]
    public void TryParseDirectConnect_parses_host_and_port(string input, string expectedHost, int expectedPort)
    {
        Assert.True(JoinParser.TryParseDirectConnect(input, out var target));
        Assert.False(target.IsLobby);
        Assert.Equal(expectedHost, target.Host);
        Assert.Equal(expectedPort, target.Port);
    }

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("example.com", "example.com")]
    [InlineData("localhost", "localhost")]
    [InlineData("udp://1.2.3.4", "1.2.3.4")]
    [InlineData("UDP://example.com", "example.com")]
    public void TryParseDirectConnect_defaults_port_when_omitted(string input, string expectedHost)
    {
        Assert.True(JoinParser.TryParseDirectConnect(input, out var target));
        Assert.False(target.IsLobby);
        Assert.Equal(expectedHost, target.Host);
        Assert.Equal(JoinParser.DefaultServerPort, target.Port);
    }

    [Fact]
    public void TryParseDirectConnect_respects_custom_default_port()
    {
        Assert.True(JoinParser.TryParseDirectConnect("example.com", out var target, defaultPort: 28015));
        Assert.Equal("example.com", target.Host);
        Assert.Equal(28015, target.Port);
    }

    [Theory]
    [InlineData("udp://1.2.3.4:27015", "1.2.3.4", 27015)]
    [InlineData("UDP://example.com:28000", "example.com", 28000)]
    [InlineData("udp://[::1]:27015", "::1", 27015)]
    [InlineData("udp://[::1]", "::1", JoinParser.DefaultServerPort)]
    public void TryParseDirectConnect_accepts_udp_scheme(string input, string expectedHost, int expectedPort)
    {
        Assert.True(JoinParser.TryParseDirectConnect(input, out var target));
        Assert.False(target.IsLobby);
        Assert.Equal(expectedHost, target.Host);
        Assert.Equal(expectedPort, target.Port);
    }

    [Theory]
    [InlineData("[::1]:27015", "::1", 27015)]
    [InlineData("[2001:db8::1]:28000", "2001:db8::1", 28000)]
    [InlineData("[::1]", "::1", JoinParser.DefaultServerPort)]
    [InlineData("::1", "::1", JoinParser.DefaultServerPort)]
    [InlineData("2001:db8::1", "2001:db8::1", JoinParser.DefaultServerPort)]
    public void TryParseDirectConnect_parses_ipv6_addresses(string input, string expectedHost, int expectedPort)
    {
        Assert.True(JoinParser.TryParseDirectConnect(input, out var target));
        Assert.False(target.IsLobby);
        Assert.Equal(expectedHost, target.Host);
        Assert.Equal(expectedPort, target.Port);
        Assert.Equal($"[{expectedHost}]:{expectedPort}", target.HostAndPort);
    }

    [Theory]
    [InlineData("meitou://join/ip/1.2.3.4:27015", "1.2.3.4", 27015)]
    [InlineData("+connect ip:1.2.3.4:27015", "1.2.3.4", 27015)]
    [InlineData("ip:example.com:28000", "example.com", 28000)]
    public void TryParseDirectConnect_accepts_invite_and_connect_formats(string input, string expectedHost, int expectedPort)
    {
        Assert.True(JoinParser.TryParseDirectConnect(input, out var target));
        Assert.False(target.IsLobby);
        Assert.Equal(expectedHost, target.Host);
        Assert.Equal(expectedPort, target.Port);
    }

    [Fact]
    public void TryParseDirectConnect_accepts_lobby_invite_link()
    {
        ulong lobbyId = (1UL << 56) | (8UL << 52) | 42UL;
        Assert.True(JoinParser.TryParseDirectConnect($"meitou://join/lobby/{lobbyId}", out var target));
        Assert.True(target.IsLobby);
        Assert.Equal(lobbyId, target.LobbyId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(":27015")]
    [InlineData("1.2.3.4:")]
    [InlineData("1.2.3.4:0")]
    [InlineData("1.2.3.4:65536")]
    [InlineData("1.2.3.4:abc")]
    [InlineData("1.2.3.4:-1")]
    [InlineData("udp://")]
    [InlineData("tcp://1.2.3.4:27015")]
    [InlineData("http://example.com:27015")]
    [InlineData("[::1]:")]
    [InlineData("[::1]:0")]
    [InlineData("[not-ipv6]:27015")]
    [InlineData("[1.2.3.4]:27015")]
    [InlineData("not:an:ipv6")]
    [InlineData("-bad.host:27015")]
    [InlineData(".bad.host:27015")]
    [InlineData("bad host:27015")]
    [InlineData("example.com/path")]
    [InlineData("1.2.3.4:27015/path")]
    public void TryParseDirectConnect_rejects_invalid_inputs(string? input)
    {
        Assert.False(JoinParser.TryParseDirectConnect(input, out _));
    }

    [Fact]
    public void TryParseDirectConnect_rejects_overlong_input()
    {
        Assert.False(JoinParser.TryParseDirectConnect(new string('a', 301), out _));
    }
}
