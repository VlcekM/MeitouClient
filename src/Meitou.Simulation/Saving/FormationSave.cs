using Meitou.Data.Fcs;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement.Formations;

namespace Meitou.Simulation.Saving;

/// <summary>
/// A player squad's formation on its PLATOON record (docs/formats/save.md "Player platoons"; Meitou only, docs/game/formations.md):
/// <c>meitou formation</c> (int: <see cref="Squad.Shape"/>, absent for a line), <c>meitou formation ahead</c> (bool: <see cref="Squad.LeaderAhead"/>)
/// and <c>meitou formation gap</c> (float: <see cref="Squad.FormationGap"/>, absent for none). A squad with none of them has no keys.
/// </summary>
public static class FormationSave
{
    /// <summary>
    /// The PLATOON keys: the shape, the leader ahead and the drag's gap.
    /// </summary>
    public const string ShapeKey = "meitou formation", AheadKey = "meitou formation ahead", GapKey = "meitou formation gap";

    /// <summary>
    /// Writes the squad's formation over the platoon's; a part at its default loses its key.
    /// </summary>
    public static void Write(FcsRecord platoon, Squad squad)
    {
        if (squad.Shape != FormationShape.Line) platoon.Ints[ShapeKey] = (int)squad.Shape;
        else platoon.Ints.Remove(ShapeKey);

        if (squad.LeaderAhead) platoon.Bools[AheadKey] = true;
        else platoon.Bools.Remove(AheadKey);

        if (squad.FormationGap >= 0) platoon.Floats[GapKey] = squad.FormationGap;
        else platoon.Floats.Remove(GapKey);
    }

    /// <summary>
    /// Gives a loaded player squad the formation its platoon record holds (an unknown shape is a line, a gap not finite or below 0 none).
    /// </summary>
    public static void Read(FcsRecord platoon, Squad squad)
    {
        var shape = (FormationShape)platoon.Ints.GetValueOrDefault(ShapeKey);
        squad.Shape = Enum.IsDefined(shape) ? shape : FormationShape.Line;
        squad.LeaderAhead = platoon.Bools.GetValueOrDefault(AheadKey);
        float gap = platoon.Floats.TryGetValue(GapKey, out float saved) ? saved : -1;
        squad.FormationGap = float.IsFinite(gap) && gap >= 0 ? Math.Min(gap, SquadSpacing.MaxGap) : -1;
    }
}
