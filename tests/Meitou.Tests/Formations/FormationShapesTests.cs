using System.Numerics;
using Meitou.Game.Formations;
using Meitou.Simulation;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Tests.Formations;

/// <summary>
/// The shapes a squad takes on a drag (docs/game/formations.md "Shapes"): box, circle, wedge and column places and facings, bodies never overlapping,
/// the Squads tab's cycle and the saved choices.
/// </summary>
public sealed class FormationShapesTests
{
    /// <summary>
    /// The drag the tests use: 60 along +X, the squad behind it at -Z (so the front faces +Z).
    /// </summary>
    static readonly Vector2 From = new(0, 0), To = new(60, 0), Rear = new(30, -100);

    /// <summary>
    /// <paramref name="n"/> people standing in a row behind the drag.
    /// </summary>
    static Vector2[] Standing(int n) => [.. Enumerable.Range(0, n).Select(i => new Vector2(i * 10, -100))];

    /// <summary>
    /// <paramref name="n"/> people's radii.
    /// </summary>
    static float[] People(int n) => [.. Enumerable.Repeat(FormationLayout.HumanRadius, n)];

    /// <summary>
    /// The open list of a squad box's controls, null when closed.
    /// </summary>
    static Meitou.Game.Ui.UiNode? List(Meitou.Game.Ui.UiNode box) => box.Children.SingleOrDefault(c => c.Id == "squad-shape-list");

    /// <summary>
    /// The leader-ahead tick box of a squad box's controls.
    /// </summary>
    static Meitou.Game.Ui.UiNode Tick(Meitou.Game.Ui.UiNode box) => box.Children.Single(c => c.Id == "squad-lead-tick");

    /// <summary>
    /// Asserts no two bodies of <paramref name="layout"/> overlap.
    /// </summary>
    static void NoOverlap(ShapedLayout layout)
    {
        for (int i = 0; i < layout.Places.Length; i++)
            for (int j = i + 1; j < layout.Places.Length; j++)
                Assert.True(Vector2.Distance(layout.Places[i], layout.Places[j]) >= layout.Radii[i] + layout.Radii[j] - 1e-3f,
                    $"places {i} and {j} overlap");
    }

    [Fact]
    public void A_line_is_the_plain_ranked_layout()
    {
        var line = FormationShapes.Arrange(FormationShape.Line, From, To, Standing(4), People(4), Rear);
        var plain = FormationLayout.Arrange(From, To, Standing(4), People(4), Rear);

        Assert.Equal(plain.Places, line.Places);
        Assert.All(line.Facings, f => Assert.Equal(new Vector2(0, 1), f));
    }

    [Fact]
    public void A_box_of_nine_stands_three_by_three_as_deep_as_it_is_wide()
    {
        var box = FormationShapes.Arrange(FormationShape.Box, From, To, Standing(9), People(9), Rear);

        var xs = box.Places.Select(p => MathF.Round(p.X, 2)).Distinct().ToArray();
        var zs = box.Places.Select(p => MathF.Round(p.Y, 2)).Distinct().OrderByDescending(z => z).ToArray();
        Assert.Equal(3, xs.Length);
        Assert.Equal(3, zs.Length);
        Assert.Equal(xs.Max() - xs.Min(), zs[0] - zs[^1], 3);
        Assert.Equal(0, zs[0], 3);                                  // the front edge on the drag
        Assert.All(box.Facings, f => Assert.Equal(new Vector2(0, 1), f));
        NoOverlap(box);
    }

    [Fact]
    public void A_circle_rings_the_drags_middle_with_the_drag_as_its_diameter_and_faces_out()
    {
        var circle = FormationShapes.Arrange(FormationShape.Circle, From, To, Standing(8), People(8), Rear);
        var centre = new Vector2(30, 0);

        Assert.All(circle.Places, p => Assert.Equal(30, Vector2.Distance(p, centre), 2));
        for (int i = 0; i < 8; i++) Assert.Equal(1, Vector2.Dot(Vector2.Normalize(circle.Places[i] - centre), circle.Facings[i]), 4);
        NoOverlap(circle);
    }

    [Fact]
    public void A_long_drag_keeps_the_ring_no_wider_than_a_lines_widest_gaps()
    {
        var circle = FormationShapes.Arrange(FormationShape.Circle, From, new(1000, 0), Standing(4), People(4), Rear);

        var centre = new Vector2(500, 0);
        Assert.All(circle.Places, p => Assert.Equal(FormationLayout.MaxSpacing / MathF.Sqrt(2), Vector2.Distance(p, centre), 2));
    }

    [Fact]
    public void A_short_drag_widens_the_circle_until_the_bodies_fit()
    {
        var circle = FormationShapes.Arrange(FormationShape.Circle, From, new(2, 0), Standing(10), People(10), Rear);

        NoOverlap(circle);
        Assert.True(circle.Places.Max(p => Vector2.Distance(p, new(1, 0))) > 10);
    }

    [Fact]
    public void A_big_creature_takes_its_room_on_the_ring()
    {
        float[] radii = [4, 4, 14, 4];
        var circle = FormationShapes.Arrange(FormationShape.Circle, From, new(4, 0), Standing(4), radii, Rear);

        NoOverlap(circle);
    }

    [Fact]
    public void A_wedge_puts_the_frontmost_at_the_drags_middle_and_the_arms_back_to_its_ends()
    {
        var standing = Standing(5);
        standing[2] = new(20, -60);                                  // nearest the front: the point
        var wedge = FormationShapes.Arrange(FormationShape.Wedge, From, To, standing, People(5), Rear);

        Assert.Equal(new Vector2(30, 0), wedge.Places[2]);
        Assert.All(wedge.Places.Where((_, i) => i != 2), p => Assert.True(p.Y < 0, "the arms run back"));
        Assert.Equal(2, wedge.Places.Count(p => p.X < 30));
        Assert.Equal(2, wedge.Places.Count(p => p.X > 30));
        Assert.Equal(0, wedge.Places.Min(p => p.X), 2);              // the mouth at the drag's ends
        Assert.Equal(60, wedge.Places.Max(p => p.X), 2);
        Assert.All(wedge.Facings, f => Assert.Equal(new Vector2(0, 1), f));
        NoOverlap(wedge);
    }

    [Fact]
    public void Each_character_joins_the_wedge_arm_on_its_own_side()
    {
        var wedge = FormationShapes.Arrange(FormationShape.Wedge, From, To, Standing(3), People(3), Rear);

        Assert.True(wedge.Places[0].X < wedge.Places[2].X);
    }

    [Theory]
    [InlineData(6, 2)]
    [InlineData(9, 3)]
    public void A_column_runs_back_two_or_three_wide_whatever_the_drags_length(int count, int files)
    {
        var column = FormationShapes.Arrange(FormationShape.Column, From, new(500, 0), Standing(count), People(count), Rear);

        Assert.Equal(files, column.Places.Select(p => MathF.Round(p.X, 2)).Distinct().Count());
        Assert.Equal(count / files, column.Places.Select(p => MathF.Round(p.Y, 2)).Distinct().Count());
        Assert.All(column.Places, p => Assert.InRange(p.X, 200, 300));
        NoOverlap(column);
    }

    [Fact]
    public void A_longer_drag_loosens_a_column_files_and_ranks_alike_up_to_a_lines_widest()
    {
        static float Pitch(IEnumerable<float> values)
        {
            var sorted = values.Select(v => MathF.Round(v, 2)).Distinct().Order().ToArray();
            return sorted[1] - sorted[0];
        }

        var tight = FormationShapes.Arrange(FormationShape.Column, From, new(4, 0), Standing(6), People(6), Rear);
        var loose = FormationShapes.Arrange(FormationShape.Column, From, new(30, 0), Standing(6), People(6), Rear);
        var widest = FormationShapes.Arrange(FormationShape.Column, From, new(500, 0), Standing(6), People(6), Rear);

        Assert.Equal(8 + FormationShapes.ColumnGap, Pitch(tight.Places.Select(p => p.X)), 2);
        Assert.Equal(30, Pitch(loose.Places.Select(p => p.X)), 2);
        Assert.Equal(30, Pitch(loose.Places.Select(p => p.Y)), 2);
        Assert.Equal(FormationLayout.MaxSpacing, Pitch(widest.Places.Select(p => p.X)), 2);
    }

    [Fact]
    public void A_drag_lays_out_the_shape_it_was_pressed_with_and_each_place_faces_its_own_way()
    {
        var drag = new FormationDrag();
        CharacterId[] four = [new(1, 0), new(2, 0), new(3, 0), new(4, 0)];
        drag.Press(new(0, 0), false, four, FormationShape.Circle);

        var step = drag.Update(false, new(40, 0), p => new Vector3(p.X, 0, p.Y), id => new Vector3(id.Slot * 10, 0, 100));

        Assert.Equal(FormationStepKind.Formation, step.Kind);
        Assert.NotNull(step.Facings);
        for (int i = 0; i < 4; i++)
        {
            var place = new Vector2(step.Places[i].Place.X, step.Places[i].Place.Z);
            Assert.Equal(20, Vector2.Distance(place, new(20, 0)), 2);
            Assert.Equal(1, Vector2.Dot(Vector2.Normalize(place - new Vector2(20, 0)), step.FacingAt(i)), 4);
        }
    }

    [Fact]
    public void The_markers_turn_each_figure_its_own_way()
    {
        var meshes = FormationMarkers.Meshes([Vector3.Zero, Vector3.Zero], [Vector2.UnitX, -Vector2.UnitX], 1);

        Assert.Equal(FormationMarkers.Turn(Vector2.UnitX), meshes[0].Transform);
        Assert.Equal(FormationMarkers.Turn(-Vector2.UnitX), meshes[1].Transform);
    }

    [Fact]
    public void Two_squads_stand_side_by_side_on_the_drag_each_in_its_own_shape_fronts_in_one_row()
    {
        var lineSquad = (FormationShape.Line, Standing(3), People(3));
        var boxSquad = (FormationShape.Box, Standing(4).Select(p => p + new Vector2(200, 0)).ToArray(), People(4));

        var laid = FormationShapes.ArrangeSquads([lineSquad, boxSquad], new(0, 0), new(200, 0), Rear);

        var line = laid.Places[..3];
        var box = laid.Places[3..];
        Assert.All(line, p => Assert.Equal(0, p.Y, 3));                          // the line's front on the drag
        Assert.Equal(2, box.Count(p => MathF.Abs(p.Y) < 1e-3f));                 // the box's front rank on it too
        Assert.True(line.Max(p => p.X) + FormationShapes.SquadGap <= box.Min(p => p.X) + 1e-3f, "the squads keep apart, the line on the left");
        Assert.All(laid.Facings, f => Assert.Equal(new Vector2(0, 1), f));
        NoOverlap(laid);
    }

    [Fact]
    public void Squads_keep_their_order_along_the_drag()
    {
        var right = (FormationShape.Line, Standing(2).Select(p => p + new Vector2(300, 0)).ToArray(), People(2));
        var left = (FormationShape.Line, Standing(2), People(2));

        var laid = FormationShapes.ArrangeSquads([right, left], new(0, 0), new(100, 0), Rear);

        Assert.True(laid.Places[0].X > laid.Places[3].X);
    }

    [Fact]
    public void A_circle_beside_another_squad_stands_behind_the_line_touching_it()
    {
        var circle = (FormationShape.Circle, Standing(6), People(6));
        var line = (FormationShape.Line, Standing(2).Select(p => p + new Vector2(300, 0)).ToArray(), People(2));

        var laid = FormationShapes.ArrangeSquads([circle, line], new(0, 0), new(100, 0), Rear);

        Assert.Equal(0, laid.Places[..6].Select((p, i) => p.Y + laid.Radii[i]).Max(), 2);
        NoOverlap(laid);
    }

    [Fact]
    public void A_drag_too_short_for_the_squads_lays_them_at_their_closest_about_its_middle()
    {
        var a = (FormationShape.Column, Standing(4), People(4));
        var b = (FormationShape.Column, Standing(4).Select(p => p + new Vector2(100, 0)).ToArray(), People(4));

        var laid = FormationShapes.ArrangeSquads([a, b], new(0, 0), new(4, 0), Rear);

        Assert.Equal(2, (laid.Places.Min(p => p.X) + laid.Places.Max(p => p.X)) / 2, 2);
        NoOverlap(laid);
    }

    [Fact]
    public void A_press_with_two_squads_orders_every_character_of_both()
    {
        var drag = new FormationDrag();
        CharacterId[] first = [new(1, 0), new(2, 0)], second = [new(3, 0), new(4, 0), new(5, 0)];
        drag.PressSquads(new(0, 0), false, [(first, FormationShape.Line), (second, FormationShape.Wedge)]);

        var step = drag.Update(false, new(120, 0), p => new Vector3(p.X, 0, p.Y), id => new Vector3(id.Slot * 20, 0, 100));

        Assert.Equal([.. first, .. second], step.Places.Select(p => p.Who));
    }

}
