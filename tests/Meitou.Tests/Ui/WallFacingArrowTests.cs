using System.Numerics;
using Meitou.Game.Building;

namespace Meitou.Tests.Ui;

/// <summary>
/// The blue arrow on a wall, gate or tower ghost (docs/game/buildings-production.md "Walls"): 30 over the ghost, halfway along the piece, pointing out
/// of the ghost's +X side, the side towards the enemy. Build mode drew no arrow, so nothing told which way a wall faced.
/// </summary>
public class WallFacingArrowTests
{
    /// <summary>
    /// The tolerance of the comparisons.
    /// </summary>
    const float Eps = 1e-4f;

    /// <summary>
    /// Where <c>arrow.mesh</c> points in its own frame: its −X (the stealth arrows' convention, <c>MarkerRenderer.PointAlong</c>).
    /// </summary>
    static readonly Vector3 MeshTip = -Vector3.UnitX;

    /// <summary>
    /// An unturned piece: the arrow stands 30 up and halfway along its +Z, and points along +X.
    /// </summary>
    [Fact]
    public void UnturnedPieceArrowStandsMidwayAndPointsAlongPlusX()
    {
        var position = new Vector3(100, 5, -40);

        var arrow = WallFacingArrows.Place(position, Quaternion.Identity, 170.5f);

        AssertClose(position + new Vector3(0, 30, 85.25f), arrow.At);
        AssertClose(Vector3.UnitX, Vector3.Transform(MeshTip, arrow.Turn));
    }

    /// <summary>
    /// A piece turned a quarter about Y: the offset and the arrow turn with it, so the arrow still points out of the piece's own +X side.
    /// </summary>
    [Fact]
    public void TurnedPieceArrowTurnsWithIt()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);

        var arrow = WallFacingArrows.Place(Vector3.Zero, turn, 100);

        AssertClose(new Vector3(50, 30, 0), arrow.At);
        AssertClose(Vector3.Transform(Vector3.UnitX, turn), Vector3.Transform(MeshTip, arrow.Turn));
        AssertClose(new Vector3(0, 0, -1), Vector3.Transform(MeshTip, arrow.Turn));
    }

    /// <summary>
    /// The arrow keeps upright: its own up stays the world's up for a piece turned about Y.
    /// </summary>
    [Fact]
    public void ArrowStaysUpright()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.1f);

        var arrow = WallFacingArrows.Place(Vector3.Zero, turn, 60);

        AssertClose(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, arrow.Turn));
    }

    /// <summary>
    /// A rotation that is not of unit length places the arrow as its normalised turn does.
    /// </summary>
    [Fact]
    public void UnnormalisedRotationIsNormalised()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);
        var scaled = new Quaternion(turn.X * 3, turn.Y * 3, turn.Z * 3, turn.W * 3);

        var expected = WallFacingArrows.Place(Vector3.One, turn, 80);
        var arrow = WallFacingArrows.Place(Vector3.One, scaled, 80);

        AssertClose(expected.At, arrow.At);
        AssertClose(Vector3.Transform(MeshTip, expected.Turn), Vector3.Transform(MeshTip, arrow.Turn));
    }

    /// <summary>
    /// Asserts two vectors agree within <see cref="Eps"/>.
    /// </summary>
    static void AssertClose(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < Eps, $"expected {expected}, got {actual}");
}
