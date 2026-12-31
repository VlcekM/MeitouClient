using Meitou.Game.Rendering.Frame;
using Meitou.Game.Settings;

namespace Meitou.Tests.Settings;

/// <summary>
/// Regression tests for <see cref="WorldFrame.GroundReliefQualitySlider"/> across <see cref="QualityTiers"/> presets on both Vulkan and Metal.
/// </summary>
public class QualityTiersGroundReliefTests
{
    /// <summary>
    /// <see cref="QualityTiers.TierValue"/> and <see cref="QualityTiers.TableValue"/> return Medium (1) for ground relief at High and High (2) at
    /// Ultra and Extreme on both Vulkan and Metal.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroundReliefQuality_uses_medium_at_High_and_high_at_Ultra_and_Extreme(bool metalTiers)
    {
        var slider = QualityTiers.PresetSliders.Single(p => p.Label == WorldFrame.GroundReliefQualitySlider);
        bool prevMetal = QualityTiers.MetalTiers;
        try
        {
            QualityTiers.MetalTiers = metalTiers;
            Assert.Equal(0f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.LowPreset));
            Assert.Equal(1f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.MediumPreset));
            Assert.Equal(1f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.HighPreset));
            Assert.Equal(1f, QualityTiers.TableValue(slider, QualityTiers.HighPreset));
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.UltraPreset));
            Assert.Equal(2f, QualityTiers.TableValue(slider, QualityTiers.UltraPreset));
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.ExtremePreset));
            Assert.Equal(2f, QualityTiers.TableValue(slider, QualityTiers.ExtremePreset));
        }
        finally
        {
            QualityTiers.MetalTiers = prevMetal;
        }
    }
}
