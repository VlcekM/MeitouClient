using System.Numerics;
using Meitou.Game.Formations;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Tests.Formations;

/// <summary>
/// The markers of the places (docs/game/formations.md "Preview"): a green standing figure on each place, turned toward the front.
/// </summary>
public sealed class FormationMarkersTests
{
    /// <summary>
    /// Where a mesh's own point lands in the world.
    /// </summary>
    static Vector3 At(Matrix4x4 transform, Vector3 local) => Vector3.Transform(local, transform);

    /// <summary>
    /// The figure faces its own -X (a character at a usage node faces the node's yaw - 90°): turned, that front points the way the formation faces.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(0.6, -0.8)]
    public void The_figure_front_points_the_way_the_formation_faces(double x, double z)
    {
        var facing = new Vector2((float)x, (float)z);

        var front = Vector3.Transform(-Vector3.UnitX, FormationMarkers.Turn(facing));

        Assert.Equal(facing.X, front.X, 4);
        Assert.Equal(0, front.Y, 4);
        Assert.Equal(facing.Y, front.Z, 4);
    }

    [Fact]
    public void Each_place_gets_a_figure_standing_on_it_turned_to_the_front()
    {
        var place = new Vector3(100, 20, -50);

        var meshes = FormationMarkers.Meshes([place, place + new Vector3(10, 0, 0)], new Vector2(0, -1), 1);

        Assert.Equal(2, meshes.Count);
        Assert.All(meshes, m => Assert.Equal(FormationMarkers.FigureMesh, m.Mesh));
        Assert.Equal(place, At(meshes[0].Transform, Vector3.Zero));
        var front = At(meshes[0].Transform, -Vector3.UnitX) - place;
        Assert.Equal(0, front.X, 3);
        Assert.Equal(-1, front.Z, 3);
    }

    [Fact]
    public void The_markers_shrink_with_the_fade()
    {
        var full = FormationMarkers.Meshes([Vector3.Zero], Vector2.UnitX, 1);
        var half = FormationMarkers.Meshes([Vector3.Zero], Vector2.UnitX, 0.5f);

        Assert.Equal(At(full[0].Transform, Vector3.UnitY).Y / 2, At(half[0].Transform, Vector3.UnitY).Y, 4);
    }

    [Fact]
    public void After_the_order_the_markers_fade_out_and_go()
    {
        var markers = new FormationMarkers();
        markers.Show([Vector3.Zero, Vector3.UnitX], Vector2.UnitX);

        markers.Advance(5);
        Assert.True(markers.Shown);

        markers.Fade();
        markers.Advance(FormationMarkers.FadeSeconds / 2);
        Assert.True(markers.Shown);
        markers.Advance(FormationMarkers.FadeSeconds);
        Assert.False(markers.Shown);
    }

    [Fact]
    public void A_beasts_figure_is_drawn_as_wide_as_its_body()
    {
        var meshes = FormationMarkers.Meshes([Vector3.Zero, Vector3.Zero], Vector2.UnitX, 1, [1f, FormationMarkers.ScaleOf([12f], 0)]);

        Assert.Equal(3, FormationMarkers.ScaleOf([12f], 0), 4);
        Assert.Equal(At(meshes[0].Transform, Vector3.UnitY).Y * 3, At(meshes[1].Transform, Vector3.UnitY).Y, 4);
    }

    [Fact]
    public void A_place_without_a_radius_gets_a_persons_figure()
    {
        Assert.Equal(1, FormationMarkers.ScaleOf(null, 0));
        Assert.Equal(1, FormationMarkers.ScaleOf([12f], 3));
        Assert.Equal(1, FormationMarkers.ScaleOf([0f], 0));
    }
}
