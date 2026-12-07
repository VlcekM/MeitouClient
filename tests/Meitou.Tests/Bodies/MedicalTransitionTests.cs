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

    /// <summary>
    /// Healing above the KO point does not end a coma: every vital part must reach zero, even after the original timer expires.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_treated_vital_part_keeps_its_coma_above_the_KO_point_until_zero(int partIndex)
    {
        var medical = Healthy();
        var context = Context(toughness: 0) with { Bed = BedKind.Bed, BedFactor = 30 };
        var part = medical.Parts[partIndex];
        medical.ApplyHit(partIndex, new HitDamage(part.MaxHp + 20, 0, 0), context);
        part.Bandage = part.MaxHp - part.Flesh;
        medical.Tick(0.01f, context);
        Assert.True(medical.Coma);

        Run(medical, context, 40);
        Assert.InRange(part.Flesh, -9.99f, -0.01f);
        Assert.True(medical.KoTimer > 0);
        Assert.True(medical.Coma);
        Assert.True(medical.Unconscious);

        var events = new List<MedicalEvent>();
        var pausedHealing = context with { BodyTimeScale = 0 };
        Run(medical, pausedHealing, MathF.Ceiling(medical.KoTimer) + 1, events: events);
        Assert.True(medical.Coma);
        Assert.True(medical.Unconscious);
        Assert.DoesNotContain(events, e => e.Kind == MedicalEventKind.WokeUp);

        part.Flesh = 0;
        medical.Tick(0.1f, pausedHealing, events);
        Assert.False(medical.Coma);
        Assert.False(medical.Unconscious);
        Assert.Contains(events, e => e.Kind == MedicalEventKind.WokeUp);
    }
}