using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// The mod contract's UI-free types live in <c>Meitou.Simulation</c> and the game forwards them (docs/modding.md "Assemblies"), so a mod built
/// when they were in the game binds unchanged.
/// </summary>
public class ModContractForwardTests
{
    /// <summary>
    /// The types moved from the game to <c>Meitou.Simulation</c>.
    /// </summary>
    static readonly Type[] Moved =
    [
        typeof(GraphicsTab), typeof(IModDataPhase), typeof(IModDependents), typeof(IModSaveData), typeof(ModApi), typeof(ModDataContext),
        typeof(ModMaps), typeof(ModNavigation), typeof(ModSetting), typeof(ModSettingKind), typeof(ModSettingsGroup), typeof(ModTerrain),
        typeof(PlacementAsk), typeof(PlacementRule), typeof(SettingAttribute), typeof(SettingsTabAttribute),
    ];

    [Fact]
    public void The_game_forwards_every_moved_type_to_the_simulation()
    {
        var game = typeof(IMod).Assembly;
        var forwarded = game.GetForwardedTypes().ToHashSet();

        Assert.Equal("MeitouClient", game.GetName().Name);
        Assert.All(Moved, t => Assert.Equal("Meitou.Simulation", t.Assembly.GetName().Name));
        Assert.All(Moved, t => Assert.Contains(t, forwarded));
    }
}
