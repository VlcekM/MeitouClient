using Meitou.Game.Building;

namespace Meitou.Tests.Ui;

/// <summary>
/// A wind generator's <c>Power Output</c> tooltip (docs/game/buildings-production.md "Wind generators"): it names what lowers the output, so a
/// generator at full condition in light wind no longer reads as damaged.
/// </summary>
public class WindOutputTipTests
{
    /// <summary>
    /// A generator's rated output in these cases.
    /// </summary>
    const float Rated = 55;

    /// <summary>
    /// At full condition, light wind is blamed, not damage.
    /// </summary>
    [Fact]
    public void LightWindAtFullConditionBlamesTheWind() =>
        Assert.Equal("Power output is reduced by light wind.", BuildingSelection.WindOutputTip(true, 24, Rated, 0.44f, 1));

    /// <summary>
    /// Damaged in full wind, damage is blamed, as in the original.
    /// </summary>
    [Fact]
    public void DamageInFullWindBlamesTheDamage() =>
        Assert.Equal("Power output is running at reduced efficiency due to damage.", BuildingSelection.WindOutputTip(true, 30, Rated, 1, 0.6f));

    /// <summary>
    /// Damaged in light wind, both are named.
    /// </summary>
    [Fact]
    public void DamageInLightWindNamesBoth() =>
        Assert.Equal("Power output is reduced by damage and light wind.", BuildingSelection.WindOutputTip(true, 12, Rated, 0.44f, 0.5f));

    /// <summary>
    /// The original's other lines stay: switched off, no wind, and at maximum (within 1 of the rated output).
    /// </summary>
    [Fact]
    public void OffNoWindAndMaximumKeepTheOriginalLines()
    {
        Assert.Equal("Power is switched off.", BuildingSelection.WindOutputTip(false, 0, Rated, 0.44f, 1));
        Assert.Equal("Currently not enough wind to generate any power", BuildingSelection.WindOutputTip(true, 0, Rated, 0, 1));
        Assert.Equal("Power output is at maximum.", BuildingSelection.WindOutputTip(true, Rated - 0.5f, Rated, 1, 1));
    }
}
