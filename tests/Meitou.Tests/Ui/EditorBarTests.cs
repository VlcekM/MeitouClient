using System.Numerics;
using Meitou.Game.Editor;
using Meitou.Game.Rendering.Objects;

namespace Meitou.Tests.Ui;

/// <summary>
/// The character editor's bar, populated from the Storm House layout.
/// </summary>
public class EditorBarTests
{
    /// <summary>
    /// A standing spot leaves room for seated legs, including at the seats reserved for the other edited characters.
    /// </summary>
    [Fact, Slow]
    public void Standing_patrons_leave_the_seats_and_each_other_clear()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");

        var db = InstallData.BaseGame!;
        var levels = InstallData.LevelsWithInteriors!;
        using var world = new WorldObjects
        {
            Install = InstallData.Install!, Database = db, Levels = levels, Layouts = new(db, levels.Interiors),
            Towns = new(db, levels), Features = new(), DistantTowns = [],
        };
        var bar = Assert.IsType<EditorBar>(EditorBar.Above(world, Vector3.Zero, (_, _) => 0));
        var seats = bar.Seats.Select(s => s.Position).ToList();
        var standing = new List<Vector3>();
        foreach (var person in bar.Crowd)
        {
            if (bar.SeatClips.Contains(person.Clip)) seats.Add(person.Position);
            else standing.Add(person.Position);
        }

        Assert.Equal(EditorBar.MaxSeated + 3, seats.Count);
        Assert.Equal(5, standing.Count);
        for (int i = 0; i < standing.Count; i++)
        {
            foreach (var other in seats.Concat(standing.Take(i)))
            {
                var gap = new Vector2(standing[i].X - other.X, standing[i].Z - other.Z);
                Assert.True(gap.Length() >= 12, $"Standing spot {standing[i]} is only {gap.Length():F2} units from {other}.");
            }
        }
    }
}
