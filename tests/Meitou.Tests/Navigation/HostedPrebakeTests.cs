using Meitou.Game.Host;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Which servers pre-bake the towns' navmesh from boot (<c>--nav-prebake</c>, docs/simulation.md "Server scaling").
/// </summary>
public class HostedPrebakeTests
{
    /// <summary>
    /// A dedicated server pre-bakes the towns; a server the Host game window started shares its machine with the host's own game and
    /// pre-bakes nothing unless its command line asks for it.
    /// </summary>
    [Fact]
    public void A_menu_hosted_server_pre_bakes_nothing_unless_asked()
    {
        var (dedicated, _) = GameOptions.Split(["--server"]);
        var (hosted, _) = GameOptions.Split(["--server", "--listen", "27015", "--stop-with-host"]);
        var (asked, _) = GameOptions.Split(["--server", "--listen", "27015", "--stop-with-host", "--nav-prebake", "all"]);

        Assert.Equal(NavPrebakeSet.Towns, dedicated.ServerSettings()!.NavPrebake);
        Assert.Equal(NavPrebakeSet.None, hosted.ServerSettings()!.NavPrebake);
        Assert.Equal(NavPrebakeSet.All, asked.ServerSettings()!.NavPrebake);
    }
}
