using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Tests.Replication;

/// <summary>
/// A cached market list must respect changes to the listings and the viewer's diplomatic access.
/// </summary>
public class MarketListingViewTests
{
    /// <summary>
    /// A shared public list becomes private by settlement. Revoking the treaty must hide the settlement without a shop refresh.
    /// </summary>
    [Fact]
    public void Refilter_after_treaty_and_listing_changes_preserves_past_publications()
    {
        using var scene = new ReplicaScene();
        var data = scene.World.SystemOf<PopulationSystem>()!.Data;
        var owner = scene.First.Faction;
        var viewer = scene.Second.Faction;
        var shop = new MarketOutpostListing(1, "West", owner.Index, "Owner", default, OutpostTradeVisibility.Everyone, []);
        var restricted = shop with { OutpostNumber = 2, OutpostName = "East", Visibility = OutpostTradeVisibility.AlliesOnly };
        var views = new MarketListingViews();
        views.Refresh([shop]);
        var shared = views.For(data, owner);
        Assert.Same(shared, views.For(data, viewer));

        views.Refresh([restricted, shop with { }]);
        var filtered = views.For(data, viewer);
        Assert.Same(shop, Assert.Single(filtered));
        views.Refresh([restricted with { }, shop with { }]);
        Assert.Same(filtered, views.For(data, viewer));

        data.Relations.SetTreaty(owner.Index, viewer.Index, FactionTreaty.Allied);
        var allied = views.For(data, viewer);
        Assert.Same(restricted, allied[0]);
        Assert.Same(shop, allied[1]);

        data.Relations.SetTreaty(owner.Index, viewer.Index, FactionTreaty.Neutral);
        Assert.Same(shop, Assert.Single(views.For(data, viewer)));
        views.Refresh([]);
        Assert.Empty(views.For(data, owner));
        Assert.Same(shop, Assert.Single(shared));
        Assert.Same(restricted, allied[0]);
    }
}
