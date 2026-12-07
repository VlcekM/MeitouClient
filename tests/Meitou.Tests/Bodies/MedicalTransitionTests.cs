using Meitou.Simulation.Bodies;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Bodies;

/// <summary>
/// Recovery-coma transitions while a combat knockout is still counting down.
/// </summary>
public class MedicalTransitionTests
{
    /// <summary>
    /// Full healing clears the old coma so a later shallow knockout does not inherit its requirement to recover to zero.
    /// </summary>
    [Fact]
    public void Full_healing_clears_a_coma_before_the_next_hit()
    {
        var medical = Healthy();
        var context = Context(toughness: 50) with { BodyTimeScale = 0 };
        medical.ApplyHit(HeadIx, new HitDamage(160, 0, 0), context);
        medical.Tick(0.1f, context);
        Assert.True(medical.Coma);

        medical.Heal(context);
        Assert.False(medical.Coma);
        Assert.False(medical.Unconscious);

        medical.ApplyHit(HeadIx, new HitDamage(120, 0, 0), context);
        medical.Tick(0.1f, context);
        Run(medical, context, MathF.Ceiling(medical.KoTimer) + 1);
        Assert.Equal(-20, medical.Parts[HeadIx].Flesh);
        Assert.False(medical.Coma);
        Assert.False(medical.Unconscious);
    }

    /// <summary>
    /// Off-screen recovery consumes the knockout's time even when a vital wound still holds the character in a coma.
    /// </summary>
    [Fact]
    public void Off_screen_recovery_counts_down_the_timer_while_a_coma_keeps_the_character_down()
    {
        var medical = Healthy();
        var context = Context(toughness: 0);
        medical.ApplyHit(HeadIx, new HitDamage(120, 0, 0), context);
        medical.Tick(0.1f, context);
        Assert.True(medical.Coma);
        float timer = medical.KoTimer;

        medical.Recover(1, context);
        Assert.True(medical.Coma);
        Assert.True(medical.Unconscious);
        Assert.InRange(medical.Parts[HeadIx].Flesh, -20, -0.01f);
        Assert.Equal(MathF.Max(0, timer - 1 / MedicalState.GameHoursPerSecond), medical.KoTimer, 3);

        medical.Recover(4, context);
        Assert.True(medical.Coma);
        Assert.True(medical.Unconscious);
        Assert.Equal(0, medical.KoTimer);
    }
}
