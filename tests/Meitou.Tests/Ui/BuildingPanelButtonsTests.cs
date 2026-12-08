using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The buttons code mods add to a selected building's panel (<see cref="UiRegistration.AddBuildingActions"/>, docs/modding.md "Building panel
/// buttons"): their order by <see cref="UiBuildingAction.Priority"/>.
/// </summary>
public class BuildingPanelButtonsTests
{
    /// <summary>
    /// Minimal UI extension registering a delegate for building panel button tests.
    /// </summary>
    sealed class Extension(string id, Action<UiRegistration> register) : IUiExtension
    {
        /// <summary>
        /// Extension identifier.
        /// </summary>
        public string Id => id;

        /// <summary>
        /// Registers test hooks on <paramref name="r"/>.
        /// </summary>
        public void Register(UiRegistration r) => register(r);
    }

    /// <summary>
    /// Builds a minimal selected-building context for <see cref="UiHost.BuildingActions"/>.
    /// </summary>
    static UiBuildingContext Context() =>
        new(new UiSelectedBuilding("site-1", "rec", "site-1", "Desk", Owned: true), new WorldSnapshot(0, []), () => 0, _ => { });

    /// <summary>
    /// Builds a test <see cref="UiBuildingAction"/> with the given caption and optional priority.
    /// </summary>
    static UiBuildingAction Button(string caption, int priority = 0) => new(caption, null, () => { }) { Priority = priority };

    /// <summary>
    /// Buttons with default priority preserve registration and load order.
    /// </summary>
    [Fact]
    public void WithoutPrioritiesButtonsKeepRegistrationOrder()
    {
        var host = new UiHost();
        using var first = host.Register(new Extension("a", r => r.AddBuildingActions(_ => [Button("A1"), Button("A2")])));
        using var second = host.Register(new Extension("b", r => r.AddBuildingActions(_ => [Button("B1")])));

        Assert.Equal(["A1", "A2", "B1"], host.BuildingActions(Context()).Select(a => a.Caption));
    }

    /// <summary>
    /// Higher priorities sort first while equal priorities keep registration order.
    /// </summary>
    [Fact]
    public void HigherPriorityShowsHigherUpAndTiesKeepRegistrationOrder()
    {
        var host = new UiHost();
        using var first = host.Register(new Extension("a", r =>
            r.AddBuildingActions(_ => [Button("A low", -5), Button("A plain"), Button("A top", 10)])));
        using var second = host.Register(new Extension("b", r => r.AddBuildingActions(_ => [Button("B plain"), Button("B top", 10)])));

        Assert.Equal(["A top", "B top", "A plain", "B plain", "A low"], host.BuildingActions(Context()).Select(a => a.Caption));
    }

    /// <summary>
    /// The host's wrapping keeps each action's priority intact.
    /// </summary>
    [Fact]
    public void PriorityIsKeptThroughTheHostsWrapping()
    {
        var host = new UiHost();
        using var module = host.Register(new Extension("a", r => r.AddBuildingActions(_ => [Button("Top", 3)])));

        Assert.Equal(3, host.BuildingActions(Context()).Single().Priority);
    }
}
