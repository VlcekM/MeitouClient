using Meitou.Game.Rendering.Frame;
using Meitou.Game.Settings;

namespace Meitou.Tests.Settings;

/// <summary>
/// Regression tests for <see cref="QualityTiers.PresetSlider.MetalHigh"/> on <see cref="WorldFrame.GroundReliefQualitySlider"/>.
/// </summary>
public class QualityTiersMetalHighTests
{
    /// <summary>
    /// <see cref="QualityTiers.TierValue"/> and <see cref="QualityTiers.TableValue"/> return Medium (1) for ground relief at High on Metal while
    /// preserving High (2) on Vulkan High and on Ultra/Extreme under both renderers.
    /// </summary>
    [Fact]
    public void GroundReliefQuality_uses_medium_on_Metal_High_and_preserves_Vulkan_and_Ultra()
    {
        var slider = QualityTiers.PresetSliders.Single(p => p.Label == WorldFrame.GroundReliefQualitySlider);
        bool prevMetal = QualityTiers.MetalTiers;
        try
        {
            QualityTiers.MetalTiers = false;
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.HighPreset));
            Assert.Equal(2f, QualityTiers.TableValue(slider, QualityTiers.HighPreset));
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.UltraPreset));
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.ExtremePreset));

            QualityTiers.MetalTiers = true;
            Assert.Equal(1f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.HighPreset));
            Assert.Equal(1f, QualityTiers.TableValue(slider, QualityTiers.HighPreset));
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.UltraPreset));
            Assert.Equal(2f, QualityTiers.TableValue(slider, QualityTiers.UltraPreset));
            Assert.Equal(2f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.ExtremePreset));
            Assert.Equal(2f, QualityTiers.TableValue(slider, QualityTiers.ExtremePreset));
            Assert.Equal(1f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.MediumPreset));
            Assert.Equal(0f, QualityTiers.TierValue(slider, 2f, 0f, 2f, QualityTiers.LowPreset));
        }
        finally
        {
            QualityTiers.MetalTiers = prevMetal;
        }
    }
}
