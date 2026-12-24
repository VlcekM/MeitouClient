using System.Globalization;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host;

namespace Meitou.Game.DevTools.Benchmark;

/// <summary>
/// A continuous camera flight from The Hub to Bad Teeth at maximum boom, facing Bad Teeth, at full simulation speed with Shift-pan speed.
/// </summary>
static class HubToBadTeeth
{
    /// <summary>
    /// The scenario's command-line id and its measured segment.
    /// </summary>
    internal const string Id = "hub-to-bad-teeth", Travel = "travel";

    /// <summary>
    /// Pan speed at maximum boom with Shift held down (units per second).
    /// </summary>
    static readonly float PanSpeed =
        KenshiCamera.PanSpeed(KenshiCamera.DefaultMoveSpeed, KenshiCamera.MaxDistance) * UserConfig.DefaultShiftPanMultiplier;

    /// <summary>
    /// The script's segments and their durations in seconds (<see cref="double.NaN"/>: computed from town positions).
    /// </summary>
    internal static readonly (string Name, double Seconds)[] Timeline = [(BenchmarkSpec.SettleSegment, 15), (Travel, double.NaN)];

    /// <summary>
    /// The start and camera path for the benchmark fingerprint.
    /// </summary>
    internal static readonly string Start = string.Create(CultureInfo.InvariantCulture,
        $"new game, default start, seed 0; The Hub to Bad Teeth, boom {KenshiCamera.MaxDistance}, pitch {KenshiCamera.InitialPitchDegrees} degrees, "
        + $"yaw towards Bad Teeth, full speed, Shift pan {PanSpeed:0.##} units/s");

    /// <summary>
    /// Places the camera over The Hub facing Bad Teeth, sets simulation speed to max, and pans smoothly to Bad Teeth. Returns null if either town
    /// is missing.
    /// </summary>
    internal static BenchSegment[]? Segments(GameHost host)
    {
        if (host.HubSite is not { } hub)
        {
            Console.Error.WriteLine("bench     hub-to-bad-teeth requires The Hub");
            return null;
        }

        var badTeeth = host.PopData?.Sites.FirstOrDefault(s => s.Town.Name.Equals("Bad Teeth", StringComparison.OrdinalIgnoreCase));
        if (badTeeth is null)
        {
            Console.Error.WriteLine("bench     hub-to-bad-teeth requires Bad Teeth");
            return null;
        }

        var start = new Vector2(hub.Position.X, hub.Position.Z);
        var dest = new Vector2(badTeeth.Position.X, badTeeth.Position.Z);
        var delta = dest - start;
        float distance = delta.Length();
        var direction = distance > 0f ? delta / distance : Vector2.UnitX;
        float yaw = MathF.Atan2(-direction.X, -direction.Y);
        float pitch = KenshiCamera.InitialPitchDegrees * MathF.PI / 180f;
        double duration = distance / PanSpeed;

        var camera = host.Session.Camera.Strategy;
        double fullSpeed = host.Session.Simulation.Speeds[^1];

        void BeginSettle()
        {
            host.Player.Follow = null;
            host.Session.Simulation.SetSpeed(fullSpeed);
            camera.Place(start, yaw, pitch, KenshiCamera.MaxDistance);
            Console.WriteLine($"bench     The Hub ({start.X:0}, {start.Y:0}) -> Bad Teeth ({dest.X:0}, {dest.Y:0}), "
                + $"dist {distance:0}, speed {PanSpeed:0.##} u/s ({duration:0.1} s), sim x{fullSpeed:0}");
        }

        void BeginTravel()
        {
            host.Session.Simulation.SetSpeed(fullSpeed);
            camera.Place(start, yaw, pitch, KenshiCamera.MaxDistance);
        }

        void TravelFrame(double t, double dt)
        {
            double clamped = Math.Min(t, duration);
            camera.Place(start + direction * (float)(clamped * PanSpeed), yaw, pitch, KenshiCamera.MaxDistance);
        }

        return
        [
            new(Timeline[0].Name, Timeline[0].Seconds, Begin: BeginSettle),
            new(Travel, duration, TravelFrame, Begin: BeginTravel),
        ];
    }
}
