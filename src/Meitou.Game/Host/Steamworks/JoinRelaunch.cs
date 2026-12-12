using System.Diagnostics;
using Meitou.Join;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// Starts another Meitou on a join: a running game cannot change into a replica, so a friend's Join Game (or an accepted invite) while the game runs starts
/// a second one with <c>+connect</c>. The running game goes on; its player closes it.
/// </summary>
static class JoinRelaunch
{
    /// <summary>
    /// Starts this executable with <c>+connect &lt;target&gt;</c> (the environment and working directory are inherited, so the data folder and the install
    /// are the same; a server's host token and admin password are not: they belong to this run's server, not the friend's); false when it cannot be
    /// started.
    /// </summary>
    public static bool Start(JoinTarget target)
    {
        if (Environment.ProcessPath is not { } executable) return false;

        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.Environment.Remove(ServerHubHost.HostTokenVariable);
        start.Environment.Remove(ServerHubHost.AdminPasswordVariable);
        start.ArgumentList.Add(JoinParser.ConnectSwitch);
        start.ArgumentList.Add(target.ConnectValue);
        try
        {
            using var started = Process.Start(start);
            return started is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"steam     could not start Meitou for the join: {e.Message}");
            return false;
        }
    }
}
