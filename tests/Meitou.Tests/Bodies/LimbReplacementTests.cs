using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Tests.Bodies;

public class LimbReplacementTests
{
    public enum LimbSlots
    {
        LeftArm = 50,
        RightArm = 51,
        LeftLeg = 52,
        RightLeg = 53
    }

    [Theory]
    [InlineData(LimbSlots.LeftArm)]
    [InlineData(LimbSlots.RightArm)]
    [InlineData(LimbSlots.LeftLeg)]
    [InlineData(LimbSlots.RightLeg)]
    public void Prosthetic_skill_multipliers_only_apply_to_their_original_slots(LimbSlots slot)
    {
        var limb = new LimbReplacement
        {
            StringId = "test-limb",
            Slot = (int)slot,
            StrengthLow = 1.2f,
            StrengthHigh = 1.2f,
            DexterityLow = 1.3f,
            DexterityHigh = 1.3f,
            ThieveryLow = 0.8f,
            ThieveryHigh = 0.8f,
            RangedLow = 1.4f,
            RangedHigh = 1.4f,
            AthleticsLow = 1.5f,
            AthleticsHigh = 1.5f,
            StealthLow = 0.7f,
            StealthHigh = 0.7f,
            SwimmingLow = 0.6f,
            SwimmingHigh = 0.6f,
        };

        foreach (float t in new[] { 0.05f, 0.4f, 0.95f })
        {
            bool leg = limb.IsLeg;
            Assert.Equal(leg ? 1.5f : 1f, limb.Multiplier(StatsEnumerated.Athletics, t));
            Assert.Equal(leg ? 0.7f : 1f, limb.Multiplier(StatsEnumerated.Stealth, t));

            Assert.Equal(leg ? 1f : 1.2f, limb.Multiplier(StatsEnumerated.Strength, t));
            Assert.Equal(leg ? 1f : 1.3f, limb.Multiplier(StatsEnumerated.Dexterity, t));
            Assert.Equal(leg ? 1f : 0.8f, limb.Multiplier(StatsEnumerated.Thieving, t));
            Assert.Equal(leg ? 1f : 0.8f, limb.Multiplier(StatsEnumerated.Lockpicking, t));
            Assert.Equal(leg ? 1f : 1.4f, limb.Multiplier(StatsEnumerated.Crossbows, t));

            Assert.Equal(0.6f, limb.Multiplier(StatsEnumerated.Swimming, t));
        }
    }

    [Slow]
    [Fact]
    public void Base_game_economy_arms_do_not_have_athletics_bonuses()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");
        var arms = InstallData.BaseGame!.OfType(FcsRecordType.LimbReplacement)
            .Where(r => r.Name.Contains("Economy Arm", StringComparison.OrdinalIgnoreCase))
            .Select(LimbReplacement.From)
            .ToArray();
        Assert.Equal(2, arms.Length);
        Assert.All(arms, arm => Assert.Equal(1f, arm.Multiplier(StatsEnumerated.Athletics, 0.95f)));
    }
}
