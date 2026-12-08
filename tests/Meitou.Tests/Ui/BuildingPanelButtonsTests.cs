using Meitou.Game;
using Meitou.Game.Building;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The buttons code mods add to a selected building's panel (<see cref="UiRegistration.AddBuildingActions"/>, docs/modding.md "Building panel
/// buttons"): their order by <see cref="UiBuildingAction.Priority"/>, and how the Meitou HUD's inspector lays them out (<see cref="BuildingInspector"/>).
/// </summary>
public class BuildingPanelButtonsTests
{
    sealed class Extension(string id, Action<UiRegistration> register) : IUiExtension
    {
        public string Id => id;
        public void Register(UiRegistration r) => register(r);
    }

    static UiBuildingContext Context() =>
        new(new UiSelectedBuilding("site-1", "rec", "site-1", "Desk", Owned: true), new WorldSnapshot(0, []), () => 0, _ => { });

    static UiBuildingAction Button(string caption, int priority = 0) => new(caption, null, () => { }) { Priority = priority };

    [Fact]
    public void WithoutPrioritiesButtonsKeepRegistrationOrder()
    {
        var host = new UiHost();
        using var first = host.Register(new Extension("a", r => r.AddBuildingActions(_ => [Button("A1"), Button("A2")])));
        using var second = host.Register(new Extension("b", r => r.AddBuildingActions(_ => [Button("B1")])));

        Assert.Equal(["A1", "A2", "B1"], host.BuildingActions(Context()).Select(a => a.Caption));
    }

    [Fact]
    public void HigherPriorityShowsHigherUpAndTiesKeepRegistrationOrder()
    {
        var host = new UiHost();
        using var first = host.Register(new Extension("a", r => r.AddBuildingActions(_ => [Button("A low", -5), Button("A plain"), Button("A top", 10)])));
        using var second = host.Register(new Extension("b", r => r.AddBuildingActions(_ => [Button("B plain"), Button("B top", 10)])));

        Assert.Equal(["A top", "B top", "A plain", "B plain", "A low"], host.BuildingActions(Context()).Select(a => a.Caption));
    }

    [Fact]
    public void PriorityIsKeptThroughTheHostsWrapping()
    {
        var host = new UiHost();
        using var module = host.Register(new Extension("a", r => r.AddBuildingActions(_ => [Button("Top", 3)])));

        Assert.Equal(3, host.BuildingActions(Context()).Single().Priority);
    }

    [Fact]
    public void ModButtonsAreRowsOfTheirOwnAndTheGamesBareButtonsStayInTheGrid()
    {
        var stats = new PlayerInterface.HudLine("Workers", "-");
        var publicSwitch = new PlayerInterface.HudLine("Open to public", "No", Action: "public");
        var dismantle = new PlayerInterface.HudLine("", "Dismantle", Action: "dismantle");
        var modA = new PlayerInterface.HudLine("", "Storage: Keep", Action: BuildingModButtons.LineAction) { Argument = "0" };
        var modB = new PlayerInterface.HudLine("", "Manage Overseer Desk", Action: BuildingModButtons.LineAction) { Argument = "1" };
        List<PlayerInterface.HudLine> rows = [], actions = [];

        BuildingInspector.SortLines([stats, publicSwitch, dismantle, modA, modB], rows, actions);

        Assert.Equal([stats, publicSwitch, modA, modB], rows);
        Assert.Equal([dismantle], actions);
    }

    [Fact]
    public void AModButtonRowIsTallerThanALineSoItsButtonDoesNotOverlapTheNext()
    {
        var mod = new PlayerInterface.HudLine("", "Manage Overseer Desk", Action: BuildingModButtons.LineAction);
        var buttonLine = new PlayerInterface.HudLine("Put priority", "Normal", Action: "put");

        Assert.True(BuildingInspector.RowHeight(mod) > BuildingInspector.RowHeight(buttonLine));
    }
}
