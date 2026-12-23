using System.Numerics;
using Meitou.Game;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// Placement, gizmo and overlay share horizontal coordinates in world units.
/// </summary>
public class BuildGridTests
{
    /// <summary>
    /// A tilted, scaled building still has horizontal unit axes and a grid through its translated origin.
    /// </summary>
    [Fact]
    public void LocalGridUsesOnlyOriginAndYaw()
    {
        var origin = new Vector3(13, 20, -7);
        var yaw = Matrix4x4.CreateRotationY(0.7f);
        var node = Matrix4x4.CreateScale(3, 2, 5) * Matrix4x4.CreateRotationZ(0.2f) * yaw * Matrix4x4.CreateTranslation(origin);
        var grid = BuildGrid.FromNode(node);
        var point = origin + Vector3.TransformNormal(new Vector3(3, 4, -8), yaw);
        var expected = origin + Vector3.TransformNormal(new Vector3(5, 4, -10), yaw);

        Assert.True(Vector3.Distance(expected, grid.Snap(point, 5)) < 1e-4f);
        Assert.True(Vector3.Distance(expected, grid.Point(5, 24, -10)) < 1e-4f);
    }

    /// <summary>
    /// An off-grid item moves along just the grabbed axis, including the unchanged vertical handle.
    /// </summary>
    [Fact]
    public void AxisDragPreservesOtherCoordinates()
    {
        var grid = BuildGrid.FromNode(Matrix4x4.CreateRotationY(1.1f));
        var point = grid.Point(1.3f, 2.3f, -3.3f);

        Assert.True(Vector3.Distance(grid.Point(1.5f, 2.3f, -3.3f), grid.Snap(point, 0.5f, GizmoAxis.X)) < 1e-4f);
        Assert.True(Vector3.Distance(grid.Point(1.3f, 2.3f, -3.5f), grid.Snap(point, 0.5f, GizmoAxis.Z)) < 1e-4f);
        Assert.Equal(point with { Y = 2.5f }, grid.Snap(point, 0.5f, GizmoAxis.Y));
    }

    /// <summary>
    /// Only Local uses a floor, and a missing or unusable building leaves world snapping intact.
    /// </summary>
    [Fact]
    public void GridStartsOffAndLocalFallsBackToWorld()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position);
        var gizmo = ui.Build.Gizmo;
        var floor = new GhostFloor("house", [], 0) { Grid = BuildGrid.FromNode(Matrix4x4.CreateRotationY(1)) };

        Assert.False(gizmo.IsGridSnap);
        gizmo.Grid = GridMode.Global;
        Assert.True(gizmo.IsGridSnap);
        Assert.Equal(BuildGrid.World, gizmo.GridFor(floor));

        gizmo.Grid = GridMode.Local;
        Assert.Equal(floor.Grid, gizmo.GridFor(floor));
        Assert.Equal(BuildGrid.World, gizmo.GridFor(null));
        Assert.Equal(BuildGrid.World, gizmo.TargetGrid(ui.Build, "missing", Vector3.Zero, 0));
        Assert.Equal(BuildGrid.World, BuildGrid.FromNode(default));
        Assert.Equal(new Vector3(5, 2, -10), gizmo.GridFor(null).Snap(new Vector3(3, 2, -8), 5));
    }

    /// <summary>
    /// A queued item with its own rotation uses the saved parent once and keeps that grid as the preview moves.
    /// </summary>
    [Fact]
    public void DragKeepsStartingParentGrid()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 800, Height = 600 };
        var build = ui.Build;
        var floor = new GhostFloor("house", [], 2) { Grid = BuildGrid.FromNode(Matrix4x4.CreateRotationY(0.6f)) };
        var position = new Vector3(7, 8, 9);
        int calls = 0;
        build.Services = new()
        {
            Menu = new([]),
            ItemName = id => id,
            Description = id => id,
            Parts = _ => [],
            Towns = () => [],
            PlayerFactionId = () => "player",
            DrawGhosts = _ => { },
            Placement = new()
            {
                Ground = (_, _) => 0,
                Footprint = _ => null,
                StaticAround = (_, _) => [],
                ParentFloor = (parent, at, level) =>
                {
                    calls++;
                    return parent == floor.Parent && at == position && level == floor.Floor ? floor : null;
                },
            },
        };

        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.5f);
        build.BuildQueue.Add(new(new() { Id = "chair", Name = "Chair" }, position, turn, floor.Floor, null, floor.Parent));
        var gizmo = build.Gizmo;
        gizmo.SetGizmoMode(build, true);
        gizmo.Grid = GridMode.Local;

        Assert.True(gizmo.BeginAxisDrag(build, GizmoAxis.X, new Vector2(400, 300)));
        Assert.Equal(floor.Grid, gizmo.TargetGrid(build, null, Vector3.Zero, 0));
        Assert.Equal(1, calls);
    }
}
