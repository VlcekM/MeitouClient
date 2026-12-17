namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The <c>closedinteriors</c> switch (Meitou, on): the people and the ground items under the roof of a building shown from outside are neither posed
/// nor drawn, which saves their cost in a town; the game draws them, seen through a doorway or a window (docs/render-objects.md "Closed interiors").
/// </summary>
public static class ClosedBuildings
{
    /// <summary>
    /// Whether the switch is on.
    /// </summary>
    public static bool HideInside { get; set; } = true;
}
