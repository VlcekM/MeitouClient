using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Game.Formations;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;
using Meitou.Simulation.Saving;

namespace Meitou.Tests.Formations;

/// <summary>
/// The engine's side of the formation drag (docs/game/formations.md): the one move order an ended drag gives, the spacing each squad keeps, the
/// Squads tab's captions and the squad's formation on its platoon record.
/// </summary>
public sealed class FormationEngineTests
{
    /// <summary>
    /// Four characters of two squads placed along a line 12 apart, facing +Z.
    /// </summary>
    static readonly FormationStep Step = new(FormationStepKind.Formation, new Vector3(18, 0, 0),
        [(new CharacterId(1, 0), new Vector3(0, 0, 0)), (new CharacterId(2, 0), new Vector3(12, 0, 0)),
            (new CharacterId(3, 0), new Vector3(24, 0, 0)), (new CharacterId(4, 0), new Vector3(36, 0, 0))],
        Queued: true, Facing: new Vector2(0, 1));

    [Fact]
    public void An_ended_drag_is_one_move_order_with_each_characters_point_and_facing()
    {
        var order = FormationInput.Order(Step, tick: 9);

        Assert.Equal(9, order.Tick);
        Assert.True(order.Queued);
        Assert.Equal(Step.Places.Select(p => p.Who), order.Characters);
        Assert.Equal(new Vector3(24, 0, 0), order.Points![new CharacterId(3, 0)]);
        Assert.All(order.Facings!.Values, yaw => Assert.Equal(0, yaw, 4));   // +Z is yaw 0
    }

    [Fact]
    public void Each_squad_keeps_the_gap_between_its_own_bodies()
    {
        var gaps = FormationInput.Spacing(Step, id => id.Slot <= 2 ? 5 : id.Slot == 3 ? 6 : -1);

        Assert.Equal(12 - 2 * FormationLayout.HumanRadius, gaps[5], 3);
        Assert.False(gaps.ContainsKey(6));   // one character placed: no gap
        Assert.Single(gaps);
    }

    [Fact]
    public void The_squad_box_button_names_the_shape_in_capitals()
    {
        Assert.Equal("FORMATION: WEDGE", SquadShapeControls.Caption(FormationShape.Wedge));
        Assert.Equal("LINE", SquadShapeControls.Name(FormationShape.Line));
    }

    [Fact]
    public void A_squads_formation_is_kept_on_its_platoon_and_a_plain_one_writes_no_keys()
    {
        var record = new FcsRecord();
        FormationSave.Write(record, new Squad { Id = 1, TemplateId = "", Shape = FormationShape.Circle, LeaderAhead = true, FormationGap = 7.5f });
        var loaded = new Squad { Id = 1, TemplateId = "" };
        FormationSave.Read(record, loaded);

        Assert.Equal(FormationShape.Circle, loaded.Shape);
        Assert.True(loaded.LeaderAhead);
        Assert.Equal(7.5f, loaded.FormationGap);

        FormationSave.Write(record, new Squad { Id = 1, TemplateId = "" });
        Assert.False(record.Ints.ContainsKey(FormationSave.ShapeKey) || record.Bools.ContainsKey(FormationSave.AheadKey)
            || record.Floats.ContainsKey(FormationSave.GapKey));
        FormationSave.Read(record, loaded);
        Assert.Equal((FormationShape.Line, false, -1f), (loaded.Shape, loaded.LeaderAhead, loaded.FormationGap));
    }

    [Fact]
    public void A_saved_shape_not_known_loads_as_a_line_and_a_gap_past_the_widest_is_capped()
    {
        var record = new FcsRecord();
        record.Ints[FormationSave.ShapeKey] = 99;
        record.Floats[FormationSave.GapKey] = 1000;
        var loaded = new Squad { Id = 1, TemplateId = "" };
        FormationSave.Read(record, loaded);

        Assert.Equal(FormationShape.Line, loaded.Shape);
        Assert.Equal(SquadSpacing.MaxGap, loaded.FormationGap);
    }
}
