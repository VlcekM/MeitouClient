using System.Numerics;
using Meitou.Game.Rendering.Gi;
using Meitou.Data.World;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The part of the screen a mover's shadow from a lamp is traced over (<see cref="LampShadowPass.Cover"/>).
/// </summary>
public class LampShadowCoverTests
{
    static readonly Vector2 Size = new(1920, 1080);

    [Fact]
    public void EveryShadowedPointOnScreenFallsInTheBox()
    {
        var random = new Random(20261216);
        int inside = 0, checkedPoints = 0;
        for (int scene = 0; scene < 20_000; scene++)
        {
            var (view, toClip) = Camera(new Vector3(0, 40 + 500 * random.NextSingle(), 0), MathF.Tau * random.NextSingle(), -1.5f * random.NextSingle());
            var lamp = Lamp(InFront(view, random), 30 + 400 * random.NextSingle());
            float radius = 5 + 40 * random.NextSingle();
            // From the lamp at the sphere's centre (a lantern its bearer carries) to the sphere at the end of the lamp's reach.
            float apart = (scene % 2 == 0 ? radius * 1.2f : lamp.Radius + radius) * random.NextSingle();
            var centre = lamp.Position + Direction(random) * apart;
            if (apart < radius) inside++;

            Vector4 box = new(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            Assert.True(LampShadowPass.Cover(lamp, centre, radius, view, toClip, ref box));

            for (int i = 0; i < 16; i++)
            {
                var blocker = centre + Direction(random) * (radius * MathF.Cbrt(random.NextSingle()));
                float from = Vector3.Distance(blocker, lamp.Position);
                if (from < 1e-2f || from > lamp.Radius) continue;

                var lit = (blocker - lamp.Position) / from;
                var receiver = lamp.Position + lit * float.Lerp(from, lamp.Radius, random.NextSingle());
                if (Pixel(receiver, view, toClip) is not { } pixel) continue;

                checkedPoints++;
                Assert.True(
                    pixel.X >= box.X && pixel.Y >= box.Y && pixel.X <= box.Z && pixel.Y <= box.W,
                    $"scene {scene}: {pixel} outside {box}, lamp {apart:0.0} from a sphere of {radius:0.0}");
            }
        }

        Assert.True(inside > 5_000 && checkedPoints > 50_000, $"{inside} lamps inside, {checkedPoints} points");
    }

    [Fact]
    public void AStreetLampsShadowOfSomeoneFarFromTheEyeKeepsASmallBox()
    {
        var (view, toClip) = Camera(new Vector3(0, 400, 0), 0, -0.8f);
        var lamp = Lamp(new Vector3(0, 60, -400), 200);

        Vector4 box = new(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        Assert.True(LampShadowPass.Cover(lamp, new Vector3(100, 10, -400), 12, view, toClip, ref box));

        Assert.InRange((box.Z - box.X) * (box.W - box.Y) / (Size.X * Size.Y), 0, 0.1f);
    }

    /// <summary>
    /// A camera at <paramref name="eye"/>, and the matrix from a position relative to it to clip space, w the depth along its axis.
    /// </summary>
    static (LampShadowView View, Matrix4x4 ToClip) Camera(Vector3 eye, float yaw, float pitch)
    {
        var turn = Matrix4x4.CreateFromYawPitchRoll(yaw, pitch, 0);
        Vector3 right = Vector3.TransformNormal(Vector3.UnitX, turn), up = Vector3.TransformNormal(Vector3.UnitY, turn);
        var back = Vector3.TransformNormal(Vector3.UnitZ, turn);
        float tan = MathF.Tan(MathF.PI / 8);
        var tans = new Vector2(tan * Size.X / Size.Y, tan);
        var projection = Matrix4x4.CreatePerspective(2 * tans.X, 2 * tans.Y, 1, 10_000);
        return (new LampShadowView(right, up, back, eye, new Vector2(1, 10_000), tans, Size, 0, 0), Matrix4x4.Transpose(turn) * projection);
    }

    /// <summary>
    /// A point lamp at <paramref name="at"/> reaching <paramref name="reach"/>.
    /// </summary>
    static WorldLight Lamp(Vector3 at, float reach) =>
        new(at, Vector3.One, 1, reach, WorldLightType.Point, -Vector3.UnitY, 0, 0, 1, default, default, false, 0, "", "", "");

    /// <summary>
    /// A point before the camera, near or far, up to a little past the screen's edges.
    /// </summary>
    static Vector3 InFront(in LampShadowView view, Random random)
    {
        float depth = 20 + 1500 * random.NextSingle() * random.NextSingle();
        float x = (random.NextSingle() * 2.4f - 1.2f) * view.Tan.X, y = (random.NextSingle() * 2.4f - 1.2f) * view.Tan.Y;
        return view.Eye + (view.Right * x + view.Up * y - view.Back) * depth;
    }

    /// <summary>
    /// A direction, all as likely.
    /// </summary>
    static Vector3 Direction(Random random)
    {
        float y = random.NextSingle() * 2 - 1, turn = random.NextSingle() * MathF.Tau, flat = MathF.Sqrt(1 - y * y);
        return new Vector3(MathF.Cos(turn) * flat, y, MathF.Sin(turn) * flat);
    }

    /// <summary>
    /// The pixel <paramref name="at"/> shows at; null: behind the near plane or off the screen.
    /// </summary>
    static Vector2? Pixel(Vector3 at, in LampShadowView view, in Matrix4x4 toClip)
    {
        var clip = Vector4.Transform(new Vector4(at - view.Eye, 1), toClip);
        if (clip.W < 1 || MathF.Abs(clip.X) > clip.W || MathF.Abs(clip.Y) > clip.W) return null;

        return (new Vector2(clip.X, clip.Y) / clip.W + Vector2.One) * 0.5f * Size;
    }
}
