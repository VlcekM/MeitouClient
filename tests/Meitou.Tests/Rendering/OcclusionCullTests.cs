using System.Numerics;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The foliage occlusion cull's rule (<c>HizOccluded</c> / <c>HizRegion</c> in <see cref="FoliageShaders.CullCompute"/>, docs/formats/foliage.md
/// "Occlusion culling"), written out here on the CPU against a synthetic scene: whenever it says a sphere is hidden by the previous frame's depth,
/// every ray from an eye that has moved (up to the step the rule was given) to the sphere is stopped by a surface of the scene. The depth is drawn
/// with the sub-pixel jitter of the real one. A conservative rule may say "visible" for a hidden sphere (the tests count how often it says "hidden"
/// so they are not empty).
/// </summary>
public class OcclusionCullTests
{
    /// <summary>
    /// The depth picture's size in pixels.
    /// </summary>
    internal const int W = 320, H = 240;

    /// <summary>
    /// The tangents of half the vertical and of half the horizontal field of view.
    /// </summary>
    internal static readonly float TanY = MathF.Tan(25f * MathF.PI / 180), TanX = TanY * W / H;

    /// <summary>
    /// A sphere of the synthetic scene.
    /// </summary>
    internal sealed record Occluder(Vector3 Centre, float Radius);

    /// <summary>
    /// The camera: position and view axes (view-space x = right, y = up, forward = -back).
    /// </summary>
    internal readonly record struct Camera(Vector3 Eye, Vector3 Right, Vector3 Up, Vector3 Back)
    {
        /// <summary>
        /// The camera at the eye looking along the yaw and pitch.
        /// </summary>
        public static Camera Look(Vector3 eye, float yaw, float pitch)
        {
            var forward = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            var up = Vector3.Cross(right, forward);
            return new Camera(eye, right, up, -forward);
        }
    }

    /// <summary>
    /// The nearest hit of the segment from <paramref name="from"/> towards <paramref name="to"/> (up to <paramref name="to"/>) with the scene: a
    /// sphere or the ground (y = 0).
    /// </summary>
    static float? Hit(IReadOnlyList<Occluder> scene, Vector3 from, Vector3 to)
    {
        var d = to - from;
        float length = d.Length();
        d /= length;
        float best = float.MaxValue;
        foreach (var s in scene)
        {
            var m = from - s.Centre;
            float b = Vector3.Dot(m, d), c = m.LengthSquared() - s.Radius * s.Radius;
            if (c > 0 && b > 0) continue;
            float disc = b * b - c;
            if (disc < 0) continue;
            float t = -b - MathF.Sqrt(disc);
            if (t < 0) t = 0;
            best = MathF.Min(best, t);
        }
        if (d.Y < 0 && from.Y > 0) best = MathF.Min(best, -from.Y / d.Y);
        return best < length ? best : null;
    }

    /// <summary>
    /// The view distance (along the view axis) at pixel (x, y), the ray through its centre moved by (jx, jy) pixels; 1e9 for the sky.
    /// </summary>
    internal static float DepthAt(IReadOnlyList<Occluder> scene, in Camera cam, int x, int y, float jx, float jy)
    {
        float tx = ((x + 0.5f + jx) / W * 2 - 1) * TanX, ty = ((y + 0.5f + jy) / H * 2 - 1) * TanY;
        var dir = Vector3.Normalize(cam.Right * tx + cam.Up * ty - cam.Back);
        var far = cam.Eye + dir * 1e6f;
        float? t = Hit(scene, cam.Eye, far);
        return t is { } hit ? hit * Vector3.Dot(dir, -cam.Back) : 1e9f;
    }

    /// <summary>
    /// The pyramid of <c>HizPyramid</c>: level 0 takes 4 x 4 pixels, each next level 2 x 2 texels (least, most).
    /// </summary>
    internal sealed class Pyramid
    {
        /// <summary>
        /// Each level's size in texels.
        /// </summary>
        public readonly List<(int W, int H)> Sizes = HizPyramid.Levels(W, H);

        /// <summary>
        /// Each level's texels, row by row.
        /// </summary>
        public readonly List<(float Least, float Most)[]> Levels = [];

        /// <summary>
        /// Builds every level from the depth picture.
        /// </summary>
        public Pyramid(float[,] z)
        {
            var b = new (float, float)[Sizes[0].W * Sizes[0].H];
            for (int ty = 0; ty < Sizes[0].H; ty++)
                for (int tx = 0; tx < Sizes[0].W; tx++)
                {
                    float least = float.MaxValue, most = 0;
                    for (int dy = 0; dy < 4; dy++)
                        for (int dx = 0; dx < 4; dx++)
                        {
                            int x = tx * 4 + dx, y = ty * 4 + dy;
                            if (x >= W || y >= H) continue;
                            least = MathF.Min(least, z[y, x]);
                            most = MathF.Max(most, z[y, x]);
                        }
                    b[ty * Sizes[0].W + tx] = (least, most);
                }
            Levels.Add(b);
            for (int l = 1; l < Sizes.Count; l++)
            {
                var (sw, sh) = Sizes[l - 1];
                var (dw, dh) = Sizes[l];
                var next = new (float, float)[dw * dh];
                for (int y = 0; y < dh; y++)
                    for (int x = 0; x < dw; x++)
                    {
                        var r = (Least: float.MaxValue, Most: 0f);
                        for (int dy = 0; dy < 2; dy++)
                            for (int dx = 0; dx < 2; dx++)
                            {
                                var v = Levels[l - 1][Math.Min(y * 2 + dy, sh - 1) * sw + Math.Min(x * 2 + dx, sw - 1)];
                                r = (MathF.Min(r.Least, v.Least), MathF.Max(r.Most, v.Most));
                            }
                        next[y * dw + x] = r;
                    }
                Levels.Add(next);
            }
        }

        /// <summary>
        /// <c>HizRegion</c>.
        /// </summary>
        public bool Region(Vector4 r, out float least, out float most)
        {
            (least, most) = (float.MaxValue, 0);
            if (r.X < 0 || r.Y < 0 || r.Z >= W || r.W >= H) return false;
            int bw = Sizes[0].W, bh = Sizes[0].H;
            int x0 = (int)r.X >> 2, y0 = (int)r.Y >> 2, x1 = Math.Min((int)r.Z >> 2, bw - 1), y1 = Math.Min((int)r.W >> 2, bh - 1);
            int l = 0;
            while (l < Sizes.Count - 1 && ((x1 >> l) - (x0 >> l) > 1 || (y1 >> l) - (y0 >> l) > 1)) l++;
            int w = Sizes[l].W;
            for (int y = y0 >> l; y <= y1 >> l; y++)
                for (int x = x0 >> l; x <= x1 >> l; x++)
                {
                    var t = Levels[l][y * w + x];
                    least = MathF.Min(least, t.Least);
                    most = MathF.Max(most, t.Most);
                }
            return true;
        }

        /// <summary>
        /// <c>HizOccluded</c>, for the sphere in the world, the camera the depth was drawn from and the eye's step <paramref name="delta"/>.
        /// </summary>
        public bool Occluded(in Camera cam, Vector3 centre, float radius, float delta)
        {
            var d = centre - cam.Eye;
            float zc = -Vector3.Dot(cam.Back, d), xc = Vector3.Dot(cam.Right, d), yc = Vector3.Dot(cam.Up, d);
            float zn = zc - radius, zf = zc + radius;
            if (zn < 40f) return false;
            float tx0 = MathF.Min(MathF.Min((xc - radius) / zn, (xc - radius) / zf), MathF.Min((xc + radius) / zn, (xc + radius) / zf));
            float tx1 = MathF.Max(MathF.Max((xc - radius) / zn, (xc - radius) / zf), MathF.Max((xc + radius) / zn, (xc + radius) / zf));
            float ty0 = MathF.Min(MathF.Min((yc - radius) / zn, (yc - radius) / zf), MathF.Min((yc + radius) / zn, (yc + radius) / zf));
            float ty1 = MathF.Max(MathF.Max((yc - radius) / zn, (yc - radius) / zf), MathF.Max((yc + radius) / zn, (yc + radius) / zf));
            var rect = new Vector4((0.5f + 0.5f * tx0 / TanX) * W - 1, (0.5f + 0.5f * ty0 / TanY) * H - 1, (0.5f + 0.5f * tx1 / TanX) * W + 1,
                    (0.5f + 0.5f * ty1 / TanY) * H + 1);
            float f = H * 0.5f / TanY, pad = 0;
            for (int i = 0; i < 3; i++)
            {
                if (!Region(rect + new Vector4(-pad, -pad, pad, pad), out float least, out float most)) return false;
                float need = delta * f / MathF.Max(least, 1f);
                if (need <= pad + 0.5f) return most + 0.01f * zn + 3f < zn;
                pad = need;
            }
            return false;
        }
    }

    /// <summary>
    /// A random unit vector (rejection sampled in the unit ball).
    /// </summary>
    internal static Vector3 RandomUnit(Random r)
    {
        while (true)
        {
            var v = new Vector3((float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1);
            if (v.LengthSquared() is > 0.01f and <= 1f) return Vector3.Normalize(v);
        }
    }

    /// <summary>
    /// Random scenes: spheres in front of the camera and the ground, the depth drawn with a jitter, a sphere behind them. Whenever the rule says
    /// hidden, rays from the drawing eye and from eyes up to the step away to points of the sphere (its centre, its box's near corner side and random
    /// points) hit the scene first.
    /// </summary>
    [Fact]
    public void A_sphere_the_rule_calls_hidden_is_hidden_from_every_eye_within_the_step()
    {
        var random = new Random(7);
        int decided = 0, hiddenCalls = 0, rays = 0;
        for (int trial = 0; trial < 1500; trial++)
        {
            var scene = new List<Occluder>();
            int blockers = random.Next(1, 9);
            for (int i = 0; i < blockers; i++)
                scene.Add(new Occluder(new Vector3(random.Next(-600, 600), random.Next(20, 400), random.Next(150, 1500)), random.Next(40, 500)));
            var eye = new Vector3(0, random.Next(20, 120), 0);
            var cam = Camera.Look(eye, (float)(random.NextDouble() * 0.2 - 0.1), (float)(random.NextDouble() * 0.2 - 0.1));
            float jx = (float)random.NextDouble() - 0.5f, jy = (float)random.NextDouble() - 0.5f;
            var z = new float[H, W];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    z[y, x] = DepthAt(scene, cam, x, y, jx, jy);
            var pyramid = new Pyramid(z);
            float[] steps = [0, 0.5f, 3, 12, 40];
            for (int s = 0; s < 6; s++)
            {
                var centre = eye + (cam.Right * random.Next(-900, 900) + cam.Up * random.Next(0, 500) - cam.Back * random.Next(500, 5000));
                float radius = random.Next(3, 80);
                float delta = steps[random.Next(steps.Length)];
                decided++;
                if (!pyramid.Occluded(cam, centre, radius, delta)) continue;
                hiddenCalls++;
                for (int e = 0; e < 6; e++)
                {
                    var moved = e == 0 ? eye : eye + RandomUnit(random) * delta * (e < 3 ? 1f : (float)random.NextDouble());
                    if (moved.Y <= 1) moved.Y = 1;
                    for (int p = 0; p < 40; p++)
                    {
                        var target = p == 0 ? centre : centre + RandomUnit(random) * radius * (float)Math.Cbrt(random.NextDouble());
                        rays++;

                        Assert.True(Hit(scene, moved, target) is not null,

                            $"trial {trial}: hidden call, delta {delta}, eye moved to {moved}, ray to {target} (sphere {centre} radius {radius}) "
                            + "is not stopped");
                    }
                }
            }
        }

        Assert.True(hiddenCalls > 100, $"{hiddenCalls} of {decided} spheres called hidden: the scenes do not exercise the rule");
        Assert.True(rays > 10000);
    }
}
