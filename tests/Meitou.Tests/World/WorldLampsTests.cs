using System.Numerics;
using Meitou.Game.Rendering.Objects;
using Xunit;

namespace Meitou.Tests.World;

/// <summary>
/// Tests for <see cref="WorldLamps.SimplifyEnclosingHull"/>, ensuring curved trigger footprints with more than
/// <see cref="WorldLamps.MaxRoomEdges"/> edges are simplified to an enclosing convex polygon instead of dropping indoor lamps.
/// </summary>
public class WorldLampsTests
{
    static Vector2[] Circle(int edges, float rx, float rz)
    {
        var pts = new Vector2[edges];
        for (int i = 0; i < edges; i++)
        {
            float a = i * (MathF.Tau / edges);
            pts[i] = new Vector2(MathF.Cos(a) * rx, MathF.Sin(a) * rz);
        }
        return pts;
    }

    static float PolygonArea(Vector2[] poly)
    {
        float sum = 0;
        for (int i = 0; i < poly.Length; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Length];
            sum += a.X * b.Y - a.Y * b.X;
        }
        return 0.5f * MathF.Abs(sum);
    }

    [Fact]
    public void Footprint_within_limit_is_returned_unchanged()
    {
        var hull = Circle(WorldLamps.MaxRoomEdges, 100f, 100f);
        var result = WorldLamps.SimplifyEnclosingHull(hull, WorldLamps.MaxRoomEdges);
        Assert.Same(hull, result);
    }

    [Theory]
    [InlineData(40, 120f, 120f)]
    [InlineData(64, 200f, 90f)]
    [InlineData(64, 0.5f, 0.5f)]
    [InlineData(96, 150f, 150f)]
    public void Curved_hull_over_limit_simplifies_to_enclosing_convex_polygon(int edges, float rx, float rz)
    {
        var original = Circle(edges, rx, rz);
        var simplified = WorldLamps.SimplifyEnclosingHull(original, WorldLamps.MaxRoomEdges);

        Assert.InRange(simplified.Length, 3, WorldLamps.MaxRoomEdges);

        // Strictly convex and counter-clockwise.
        for (int i = 0; i < simplified.Length; i++)
        {
            var a = simplified[i];
            var b = simplified[(i + 1) % simplified.Length];
            var c = simplified[(i + 2) % simplified.Length];
            var e0 = b - a;
            var e1 = c - b;
            Assert.True(e0.X * e1.Y - e0.Y * e1.X > 0, $"Non-convex corner at {i}");
        }

        // Every original vertex lies inside (or on) every edge half-plane of the simplified hull.
        for (int e = 0; e < simplified.Length; e++)
        {
            var a = simplified[e];
            var edge = simplified[(e + 1) % simplified.Length] - a;
            var inward = Vector2.Normalize(new Vector2(-edge.Y, edge.X));
            foreach (var p in original)
            {
                float signed = Vector2.Dot(inward, p - a);
                Assert.True(signed >= -1e-3f, $"Original vertex {p} fell outside simplified edge {e} by {signed}");
            }
        }

        // Enclosing area stays tight (within 2% of the original polygon).
        float origArea = PolygonArea(original);
        float simpArea = PolygonArea(simplified);
        Assert.True(simpArea >= origArea - 1e-2f);
        Assert.True(simpArea <= origArea * 1.02f, $"Simplified area {simpArea} inflated too much over {origArea}");
    }
}
