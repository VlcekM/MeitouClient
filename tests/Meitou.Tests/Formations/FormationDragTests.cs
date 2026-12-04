using System.Numerics;
using Meitou.Game.Formations;
using Meitou.Simulation;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Tests.Formations;

/// <summary>
/// Following a right press (docs/game/formations.md "Dragging"): a click stays the game's move, a drag previews and then orders the formation, and a
/// single character is left to the game.
/// </summary>
public sealed class FormationDragTests
{
    /// <summary>
    /// Two characters standing behind the line the tests drag.
    /// </summary>
    static readonly CharacterId[] Pair = [new(1, 0), new(2, 0)];

    /// <summary>
    /// The ground under a pixel: one world unit per pixel, at height 5.
    /// </summary>
    static Vector3? Ground(Vector2 p) => new Vector3(p.X, 5, p.Y);

    /// <summary>
    /// Where the pair stands: below the dragged line.
    /// </summary>
    static Vector3? Standing(CharacterId id) => new Vector3(id.Slot * 10, 5, 100);

    [Fact]
    public void A_single_character_is_left_to_the_game()
    {
        Assert.False(new FormationDrag().Press(new(0, 0), false, [new(1, 0)]));
    }

    [Fact]
    public void A_click_released_in_place_is_the_plain_move_to_the_press()
    {
        var drag = new FormationDrag();
        drag.Press(new(10, 20), queued: true, Pair);

        var step = drag.Update(held: false, new(12, 21), Ground, Standing);

        Assert.Equal(FormationStepKind.Move, step.Kind);
        Assert.Equal(new Vector3(10, 5, 20), step.Target);
        Assert.True(step.Queued);
        Assert.False(drag.Active);
    }

    [Fact]
    public void A_cancelled_drag_gives_nothing_on_the_release()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);
        drag.Update(true, new(40, 0), Ground, Standing);

        drag.Cancel();

        Assert.False(drag.Active);
        Assert.Equal(FormationStepKind.None, drag.Update(false, new(40, 0), Ground, Standing).Kind);   // no order, no spacing
    }

    [Fact]
    public void Holding_still_shows_nothing_until_the_pointer_moves_past_the_threshold()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);

        Assert.Equal(FormationStepKind.None, drag.Update(true, new(FormationDrag.DragPixels - 1, 0), Ground, Standing).Kind);
        Assert.Equal(FormationStepKind.Preview, drag.Update(true, new(40, 0), Ground, Standing).Kind);
    }

    [Fact]
    public void A_drag_previews_the_places_then_orders_them_on_the_release()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);

        var preview = drag.Update(true, new(40, 0), Ground, Standing);
        var order = drag.Update(false, new(40, 0), Ground, Standing);

        Assert.Equal(FormationStepKind.Formation, order.Kind);
        Assert.Equal(preview.Places, order.Places);
        Assert.Equal(new Vector3(20, 5, 0), order.Target);
        Assert.Contains((Pair[0], new Vector3(0, 5, 0)), order.Places);
        Assert.Contains((Pair[1], new Vector3(40, 5, 0)), order.Places);
    }

    [Fact]
    public void Releasing_off_the_ground_keeps_the_last_line_seen()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);
        drag.Update(true, new(40, 0), Ground, Standing);

        var order = drag.Update(false, new(900, 0), p => p.X > 100 ? null : Ground(p), Standing);

        Assert.Equal(FormationStepKind.Formation, order.Kind);
        Assert.Equal(new Vector3(20, 5, 0), order.Target);
    }

    [Fact]
    public void A_press_off_the_ground_does_nothing()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);

        Assert.Equal(FormationStepKind.None, drag.Update(false, new(0, 0), _ => null, Standing).Kind);
        Assert.False(drag.Active);
    }

    /// <summary>
    /// The screen pixel of a world point, the inverse of <see cref="Ground"/>: the screen's y grows toward +Z, so +Z is toward the camera and
    /// -Z away from it.
    /// </summary>
    static Vector2? Screen(Vector3 p) => new Vector2(p.X, p.Z);

    /// <summary>
    /// Where the pair stands when it is beyond the line, away from the camera.
    /// </summary>
    static Vector3? Beyond(CharacterId id) => new Vector3(id.Slot * 10, 5, -100);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dragged_left_to_right_the_formation_faces_away_from_the_camera_wherever_the_squad_is(bool squadBeyond)
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);

        var preview = drag.Update(true, new(40, 0), Ground, squadBeyond ? Beyond : Standing, Screen);

        Assert.Equal(new Vector2(0, -1), preview.Facing);
        Assert.All(preview.Places, p => Assert.True(p.Place.Z >= 0));   // any rank behind the front stands toward the camera
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dragged_right_to_left_the_formation_faces_the_camera_wherever_the_squad_is(bool squadBeyond)
    {
        var drag = new FormationDrag();
        drag.Press(new(40, 0), false, Pair);

        var preview = drag.Update(true, new(0, 0), Ground, squadBeyond ? Beyond : Standing, Screen);

        Assert.Equal(new Vector2(0, 1), preview.Facing);
    }

    /// <summary>
    /// A drag straight up the screen (away from the camera) faces left, as a left-to-right drag turned a quarter.
    /// </summary>
    [Fact]
    public void Dragged_up_the_screen_the_formation_faces_left()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 40), false, Pair);

        var preview = drag.Update(true, new(0, 0), Ground, Standing, Screen);

        Assert.Equal(new Vector2(-1, 0), preview.Facing);
    }

    [Fact]
    public void Without_a_projection_the_formation_faces_away_from_the_side_the_squad_comes_from()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);

        var preview = drag.Update(true, new(40, 0), Ground, Standing);

        Assert.Equal(new Vector2(0, -1), preview.Facing);
    }

    [Fact]
    public void A_beast_in_the_selection_gets_room_for_its_body_and_its_radius_in_the_step()
    {
        var drag = new FormationDrag();
        drag.Press(new(0, 0), false, Pair);

        var step = drag.Update(false, new(14, 0), Ground, Standing, radiusOf: id => id == Pair[1] ? 12 : 4);

        Assert.Equal(FormationStepKind.Formation, step.Kind);
        var places = step.Places.Select(p => p.Place).ToArray();
        Assert.True(Vector3.Distance(places[0], places[1]) >= 16 - 1e-3f);
        Assert.Equal(12, step.RadiusAt(step.Places.ToList().FindIndex(p => p.Who == Pair[1])));
        Assert.Equal(4, step.RadiusAt(step.Places.ToList().FindIndex(p => p.Who == Pair[0])));
    }
}
