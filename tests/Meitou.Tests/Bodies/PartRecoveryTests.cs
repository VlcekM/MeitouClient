using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Bodies;

/// <summary>
/// The limits on healing and repair in the original part update (character-stats.md "Part tick").
/// </summary>
public class PartRecoveryTests
{
    /// <summary>
    /// A full-power Skeleton Repair Bed supplies 0.2 HP of treatment per quarter medical second.
    /// </summary>
    static readonly MedicalContext RepairBed = Context() with { Bed = BedKind.RepairBed, BedFactor = 8, RepairRate = 8, Resting = true };

    /// <summary>
    /// A fitted arm with the same maximum as the other arm before wear.
    /// </summary>
    static MedicalState WithProsthetic(float wear = 0)
    {
        var body = Healthy();
        var arm = new LimbReplacement { StringId = "arm", Slot = LimbReplacement.FirstSlot, HpLow = 100, HpHigh = 100 };
        Assert.True(body.FitReplacement(arm, null, wear: wear));

        return body;
    }

    /// <summary>
    /// Repair beyond the remaining wear enters the treated pool. At full HP it stays capped at one step, available on the next hit.
    /// </summary>
    [Fact]
    public void Repair_keeps_the_last_step_of_treatment_when_wear_runs_out()
    {
        var body = WithProsthetic(wear: 0.1f);
        var arm = body.Parts[LArm];

        body.Tick(0.25f, RepairBed);
        Assert.Equal(0, arm.Wear);
        Assert.Equal(99.9f, arm.Flesh);
        Assert.Equal(0.2f, arm.Bandage, 4);

        Run(body, RepairBed, 1, 0.25f);
        Assert.Equal(100, arm.Flesh);
        Assert.Equal(0.2f, arm.Bandage, 4);

        body.ApplyHit(LArm, new HitDamage(20, 0, 0), RepairBed);
        body.Tick(0.25f, RepairBed);
        Assert.Equal(80.2f, arm.Flesh, 4);
    }

    /// <summary>
    /// A blunt hit reduces the maximum without taking flesh. The repair cap leaves a negative balance until wear catches up.
    /// </summary>
    [Fact]
    public void Repair_accounts_for_flesh_above_the_worn_maximum()
    {
        var body = WithProsthetic();
        var arm = body.Parts[LArm];
        body.ApplyHit(LArm, new HitDamage(0, 20, 0), RepairBed);

        body.Tick(0.25f, RepairBed);

        Assert.Equal(0.6f, arm.Wear, 4);
        Assert.Equal(100, arm.Flesh);
        Assert.Equal(-0.6f, arm.Bandage, 4);
        Assert.Equal(arm.MaxHp, arm.Flesh + arm.Bandage, 4);
    }

    /// <summary>
    /// Only treated healing finishes a gap under 0.01 HP, against the current maximum even when the limb is worn.
    /// </summary>
    [Fact]
    public void Treated_healing_finishes_the_last_fraction_without_healing_untreated_parts()
    {
        var body = WithProsthetic(wear: 5);
        var arm = body.Parts[LArm];
        arm.Flesh -= 0.035f;
        arm.Bandage = 0.03f;
        var other = body.Parts[RArm];
        other.Flesh -= 0.005f;
        var leg = body.Parts[RLeg];
        leg.Flesh -= 0.015f;
        leg.Bandage = 0.001f;

        body.Tick(0.1f, Context());

        Assert.Equal(95, arm.Flesh);
        Assert.Equal(0, arm.Bandage);
        Assert.Equal(99.995f, other.Flesh);
        Assert.Equal(99.986f, leg.Flesh, 4);
    }
}
