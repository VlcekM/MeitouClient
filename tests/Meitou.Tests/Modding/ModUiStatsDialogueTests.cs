using System.Reflection;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;

namespace Meitou.Tests.Modding;

/// <summary>
/// Unit tests for <see cref="ModStatsExtensions"/> and <see cref="ModFrame.ActiveDialogue"/>.
/// </summary>
public class ModUiStatsDialogueTests
{
    [Fact]
    public void ModFrame_exposes_readonly_ActiveDialogue()
    {
        var prop = typeof(ModFrame).GetProperty(nameof(ModFrame.ActiveDialogue), BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(prop);
        Assert.Equal(typeof(ConversationView), prop!.PropertyType);
        Assert.True(prop.CanRead);
        Assert.False(prop.CanWrite);
    }

    [Fact]
    public void StatsContent_runs_in_registration_order_and_isolates_faults()
    {
        var seen = new List<string>();
        int badCalls = 0;
        var stats = new ModStatsExtensions();
        var controls = new List<UiControl>();
        var id = new CharacterId(5, 1);

        stats.Add("mod.a", [(c, _) => seen.Add($"a:{c == id}")]);
        stats.Add("mod.bad", [(_, _) => { badCalls++; throw new InvalidOperationException("boom"); }]);
        stats.Add("mod.b", [(c, _) => seen.Add($"b:{c == id}")]);

        Assert.True(stats.Any);
        stats.Contribute(id, controls);
        stats.Contribute(id, controls);

        Assert.Equal(1, badCalls);
        Assert.Equal(["a:True", "b:True", "a:True", "b:True"], seen);
    }
}
