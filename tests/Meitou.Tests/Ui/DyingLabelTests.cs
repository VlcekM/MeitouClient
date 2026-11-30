using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The health word's blood-loss "Dying" (docs/game/ui-screens.md "Health word choice") and Meitou's <see cref="PlayerInterface.FixDyingLabel"/>.
/// The body is a feedback save's Grass Pirates Cannoneer: knocked out with blood at -15 and a treated right-arm stump (base HP 5) still under
/// heavy stun, so the arm counts as destroyed; no longer bleeding, the blood came back and the character woke on its KO timer.
/// </summary>
public class DyingLabelTests
{
    static readonly HealthPartView[] Parts =
    [
        new("Head", "Head", 100, 0, 0, 0, 100, false) { Vital = true },
        new("Chest", "Chest", 27, 5, 73, 0, 100, false) { Vital = true },
        new("Right Arm", "Right Arm", -84, 102, 89, 0, 5, false),
    ];

    static readonly BodyStatus Body = new(-15, -0.37f, 1.7f, true, false, KoTimer: 4272);

    static HudView Hud(float bleeding) => new(-15, 100, bleeding, 1, []) { KoPoint = -39.5f };

    /// <summary>
    /// As the game shows it: blood at or below 0 with a destroyed limb is "Dying", bleeding or not.
    /// </summary>
    [Fact]
    public void FaithfulShowsDyingOnceTheBleedingStops()
    {
        Assert.Equal("Dying", HudPanels.HealthWord(Body, Hud(0), Parts).Text);
        Assert.Equal("Dying", HudPanels.HealthWord(Body, Hud(0.2f), Parts).Text);
    }

    /// <summary>
    /// With the fix, a character that no longer bleeds shows its KO time, and one still bleeding stays "Dying".
    /// </summary>
    [Fact]
    public void FixShowsTheKnockoutOnceTheBleedingStops()
    {
        Assert.Equal("Unconscious (4272)", HudPanels.HealthWord(Body, Hud(0), Parts, fixDying: true).Text);
        Assert.Equal("Dying", HudPanels.HealthWord(Body, Hud(0.2f), Parts, fixDying: true).Text);
    }

    /// <summary>
    /// With the fix and the KO timer run out, the word is the game's next match: "Blood loss KO" while the blood is still at or below 0.
    /// </summary>
    [Fact]
    public void FixFallsToBloodLossKoWithoutATimer()
    {
        var body = Body with { KoTimer = 0 };

        Assert.Equal("Blood loss KO", HudPanels.HealthWord(body, Hud(0), Parts, fixDying: true).Text);
    }

    /// <summary>
    /// A vital part below the KO point stays "Dying" with the fix: untreated, it degenerates.
    /// </summary>
    [Fact]
    public void FixKeepsDyingForAVitalPartBelowTheKoPoint()
    {
        HealthPartView[] parts = [new("Chest", "Chest", -60, 0, 0, 0, 100, false) { Vital = true }];

        Assert.Equal("Dying", HudPanels.HealthWord(Body with { Blood = 50 }, Hud(0), parts, fixDying: true).Text);
    }
}
