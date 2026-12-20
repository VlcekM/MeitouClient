using System.Numerics;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Ui.Hud;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// Floor stepping bounds in <see cref="CommandDock"/>: basement levels below 0 and upper levels above 3 must stay reachable when the open building's
/// floor range widens past 0..3, while stepping stops at the active bounds.
/// </summary>
public class FloorStepperTests
{
    /// <summary>
    /// Standard vanilla bounds (0..3) allow stepping within 0..3 and block stepping past either end.
    /// </summary>
    [Fact]
    public void CanStepFloorHonoursDefaultBounds()
    {
        Assert.False(CommandDock.CanStepFloor(0, 0, 3, -1));
        Assert.True(CommandDock.CanStepFloor(0, 0, 3, 1));
        Assert.True(CommandDock.CanStepFloor(1, 0, 3, -1));
        Assert.True(CommandDock.CanStepFloor(3, 0, 3, -1));
        Assert.False(CommandDock.CanStepFloor(3, 0, 3, 1));
        Assert.False(CommandDock.CanStepFloor(1, 0, 3, 0));
    }

    /// <summary>
    /// Widened bounds (-2..5) allow stepping downward below floor 0 and upward above floor 3 until each bound is reached.
    /// </summary>
    [Fact]
    public void CanStepFloorAllowsBasementsAndUpperLevelsWithinBounds()
    {
        Assert.True(CommandDock.CanStepFloor(0, -2, 5, -1));
        Assert.True(CommandDock.CanStepFloor(-1, -2, 5, -1));
        Assert.False(CommandDock.CanStepFloor(-2, -2, 5, -1));
        Assert.True(CommandDock.CanStepFloor(-2, -2, 5, 1));

        Assert.True(CommandDock.CanStepFloor(3, -2, 5, 1));
        Assert.True(CommandDock.CanStepFloor(4, -2, 5, 1));
        Assert.False(CommandDock.CanStepFloor(5, -2, 5, 1));
        Assert.True(CommandDock.CanStepFloor(5, -2, 5, -1));
    }

    /// <summary>
    /// <see cref="CommandDock.StepFloor"/> drives <see cref="PlayerInterface.Floor"/> through negative basement floors and floors above 3, and
    /// ignores clicks at the active minimum or maximum floor.
    /// </summary>
    [Fact]
    public void StepFloorStepsAcrossNegativeAndHighFloorBounds()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position);
        var sounds = new List<string>();
        ui.InterfaceSounds.UiSound = e => sounds.Add(e.Event);
        int floor = 0;
        var bounds = (Min: -2, Max: 5);
        int calls = 0;
        ui.Floor = (
            () => floor,
            delta =>
            {
                calls++;
                floor = Math.Clamp(floor + delta, bounds.Min, bounds.Max);
            },
            () => bounds);

        // Stepping down from 0 reaches -1 and -2, then stops at -2 without extra calls or sounds.
        Assert.True(CommandDock.StepFloor(ui, floor, bounds.Min, bounds.Max, -1));
        Assert.Equal(-1, floor);
        Assert.True(CommandDock.StepFloor(ui, floor, bounds.Min, bounds.Max, -1));
        Assert.Equal(-2, floor);
        Assert.False(CommandDock.StepFloor(ui, floor, bounds.Min, bounds.Max, -1));
        Assert.Equal(-2, floor);
        Assert.Equal(2, calls);
        Assert.Equal(["Change_Level", "Change_Level"], sounds);

        // Stepping up from 3 reaches 4 and 5, then stops at 5 without extra calls or sounds.
        floor = 3;
        Assert.True(CommandDock.StepFloor(ui, floor, bounds.Min, bounds.Max, 1));
        Assert.Equal(4, floor);
        Assert.True(CommandDock.StepFloor(ui, floor, bounds.Min, bounds.Max, 1));
        Assert.Equal(5, floor);
        Assert.False(CommandDock.StepFloor(ui, floor, bounds.Min, bounds.Max, 1));
        Assert.Equal(5, floor);
        Assert.Equal(4, calls);
        Assert.Equal(4, sounds.Count);
        Assert.All(sounds, s => Assert.Equal("Change_Level", s));
    }

    /// <summary>
    /// Without a wired floor delegate, <see cref="CommandDock.StepFloor"/> is a clean no-op and plays no sound.
    /// </summary>
    [Fact]
    public void StepFloorReturnsFalseWhenUnwired()
    {
        using var session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position);
        var sounds = new List<string>();
        ui.InterfaceSounds.UiSound = e => sounds.Add(e.Event);

        Assert.False(CommandDock.StepFloor(ui, 0, -2, 5, -1));
        Assert.False(CommandDock.StepFloor(ui, 0, -2, 5, 1));
        Assert.Empty(sounds);
    }
}
