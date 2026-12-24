using System.Numerics;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The filters over which characters open the building they stand in (<see cref="UiRegistration.AddInteriorOpenerFilter"/>): the default kept,
/// refusing and granting, stacking, fault isolation, disposal, and no allocation per character.
/// </summary>
public sealed class InteriorOpenerFiltersTests
{
    sealed class Ext(string id, Func<UiInteriorOpenerContext, bool?> filter) : IUiExtension
    {
        public string Id => id;

        public void Register(UiRegistration registration) => registration.AddInteriorOpenerFilter(filter);
    }

    static UiInteriorOpenerContext Ask(bool own, bool followed = false) =>
        new(new CharacterSnapshot(new CharacterId(0, 0), null, Vector3.Zero, 0, []) { IsPlayer = own }, "house", own, followed, own);

    [Fact]
    public void Without_a_filter_or_an_answer_the_default_stands()
    {
        var host = new UiHost();
        Assert.False(host.HasInteriorOpenerFilters);
        Assert.True(host.OpensInterior(Ask(own: true)));
        Assert.False(host.OpensInterior(Ask(own: false)));

        using var silent = host.Register(new Ext("silent", _ => null));
        Assert.True(host.HasInteriorOpenerFilters);
        Assert.True(host.OpensInterior(Ask(own: true)));
        Assert.False(host.OpensInterior(Ask(own: false)));
    }

    [Fact]
    public void Filters_refuse_and_grant_and_each_sees_the_answer_before_it()
    {
        var host = new UiHost();
        var seen = new List<bool>();
        using var first = host.Register(new Ext("first", c => c.Own ? false : c.Followed ? true : null));
        using var second = host.Register(new Ext("second", c => { seen.Add(c.Opens); return null; }));

        Assert.False(host.OpensInterior(Ask(own: true)));
        Assert.True(host.OpensInterior(Ask(own: false, followed: true)));
        Assert.False(host.OpensInterior(Ask(own: false)));
        Assert.Equal([false, true, false], seen);

        // The last answer wins, and goes with its extension.
        var third = host.Register(new Ext("third", _ => true));
        Assert.True(host.OpensInterior(Ask(own: true)));
        third.Dispose();
        Assert.False(host.OpensInterior(Ask(own: true)));
    }

    [Fact]
    public void A_throwing_filter_is_reported_once_and_dropped_and_the_others_still_answer()
    {
        var host = new UiHost();
        var diagnostics = new List<UiDiagnostic>();
        host.Diagnostic += diagnostics.Add;
        using var bad = host.Register(new Ext("bad", _ => throw new InvalidOperationException("boom")));
        using var good = host.Register(new Ext("good", _ => false));

        Assert.False(host.OpensInterior(Ask(own: true)));
        Assert.False(host.OpensInterior(Ask(own: true)));
        var one = Assert.Single(diagnostics);
        Assert.Equal("interior opener filter (dropped)", one.Operation);
    }

    [Fact]
    public void Asking_allocates_nothing()
    {
        var host = new UiHost();
        using var ext = host.Register(new Ext("perf", c => c.Own ? false : null));
        var ask = Ask(own: true);
        for (int i = 0; i < 2000; i++) _ = host.OpensInterior(in ask);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1600; i++) _ = host.OpensInterior(in ask);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
