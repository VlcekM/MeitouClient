using System.Numerics;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Building;

/// <summary>
/// The blue arrow on every ghost of a <c>links together</c> building (walls, gates, towers), pointing out of its +X side, the side towards the
/// enemy (docs/game/buildings-production.md "Walls"; <b>Verified</b>, <c>PreviewBuilding_Wall</c> constructor <c>0x140429850</c> and its update
/// <c>0x140427f30</c>, called from slot 9 <c>0x140428920</c>; the ghost factory <c>0x1404e1660</c> makes that class for every <c>links together</c>
/// building).
/// </summary>
static class WallFacingArrows
{
    /// <summary>
    /// The arrow's height over the ghost's origin (<b>Verified</b>, <c>0x140427f30</c>: <c>DAT_141693f4c</c> = 30); the renderer scales it
    /// (<see cref="MarkerRenderer.GhostArrow"/>).
    /// </summary>
    internal const float Height = 30;

    /// <summary>
    /// Half a turn about Y, the turn the arrow is given inside the ghost's (<b>Verified</b>, <c>0x140427f30</c>: the quaternion (w 0, x 0, y 1, z 0)
    /// times the ghost's orientation): <c>arrow.mesh</c> points along its −X, so the arrow points along the ghost's +X.
    /// </summary>
    static readonly Quaternion HalfTurn = new(0, 1, 0, 0);

    /// <summary>
    /// The arrow of a ghost at <paramref name="position"/> turned by <paramref name="rotation"/>, whose piece runs <paramref name="linkLength"/>
    /// (<c>link length</c> x <c>scale</c>) along its +Z: at (0, <see cref="Height"/>, half the length) in the ghost's frame, half a turn inside it.
    /// </summary>
    internal static MarkerRenderer.GhostArrow Place(Vector3 position, Quaternion rotation, float linkLength)
    {
        var turn = Quaternion.Normalize(rotation);
        var at = position + Vector3.Transform(new Vector3(0, Height, linkLength * 0.5f), turn);
        return new MarkerRenderer.GhostArrow(at, turn * HalfTurn);
    }
}
