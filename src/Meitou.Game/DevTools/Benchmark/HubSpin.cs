using System.Globalization;
using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.DevTools.Benchmark;

/// <summary>
/// A stationary baseline and repeated fast turns at full zoom out over the Wanderer's starting town.
/// </summary>
static class HubSpin
{
    /// <summary>
    /// The scenario's command-line id and the two measured segments.
    /// </summary>
    internal const string Id = "hub-spin", Idle = "idle", Spin = "spin";

    /// <summary>
    /// Seconds per full turn, independent of the frame rate.
    /// </summary>
    const double Period = 1.5;

    /// <summary>
    /// The script's segments and their durations in seconds.
    /// </summary>
    internal static readonly (string Name, double Seconds)[] Timeline = [(BenchmarkSpec.SettleSegment, 15), (Idle, 10), (Spin, 30)];

    /// <summary>
    /// The start and camera path for the benchmark fingerprint.
    /// </summary>
    internal static readonly string Start = string.Create(CultureInfo.InvariantCulture,
        $"new game, default start, seed 0; The Hub centre, boom {KenshiCamera.MaxDistance}, pitch {KenshiCamera.InitialPitchDegrees} degrees, "
        + $"yaw 0 then one positive turn every {Period} s");

    /// <summary>
    /// Fix the pivot and pitch throughout, including the settle. A missing town stops the benchmark.
    /// </summary>
    internal static BenchSegment[]? Segments(GameHost host)
    {
        if (host.HubSite is not { } hub)
        {
            Console.Error.WriteLine("bench     hub-spin requires The Hub");
            return null;
        }

        var centre = new Vector2(hub.Position.X, hub.Position.Z);
        var camera = host.Session.Camera.Strategy;
        float pitch = KenshiCamera.InitialPitchDegrees * MathF.PI / 180;

        void Begin()
        {
            host.Player.Follow = null;
            Turn(0, 0);
            Console.WriteLine($"bench     The Hub at {centre.X:0}, {centre.Y:0}, boom {camera.Distance}, turn every {Period} s");
        }

        void Turn(double t, double dt) => camera.Place(centre, (float)(Math.Tau * t / Period), pitch, KenshiCamera.MaxDistance);

        return
        [
            new(Timeline[0].Name, Timeline[0].Seconds, Begin: Begin),
            new(Idle, Timeline[1].Seconds),
            new(Spin, Timeline[2].Seconds, Turn),
        ];
    }
}
