using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Settings;

/// <summary>
/// The sliders only the Potato and Low quality tiers set: the player's at every other tier, and no part of what tells the tier
/// (<see cref="QualityTiers.CurrentPreset"/>). Leaving the low tiers gives back what they were before.
/// </summary>
sealed class LowTierSliders(SettingsMenu menu)
{
    /// <summary>
    /// One slider's value at Potato and at Low; null where that tier leaves it alone.
    /// </summary>
    internal sealed record Row(string Label, float? Potato, float? Low)
    {
        /// <summary>
        /// The value at <paramref name="tier"/>; null where that tier leaves the slider alone.
        /// </summary>
        internal float? At(int tier) => tier switch
        {
            QualityTiers.PotatoPreset => Potato,
            QualityTiers.LowPreset => Low,
            _ => null,
        };
    }

    /// <summary>
    /// Potato's character draw distance (the game's NPC View Range, 3250 by default): fewer characters drawn and stepped every tick
    /// (docs/simulation.md "Far cadence"). Not shorter: the camera's boom is 2000 at the longest, and past the range the player's own squad would
    /// not be drawn. <c>--low-end</c> leaves the range alone, since servers and test runs use it.
    /// </summary>
    internal const float PotatoCharacterDistance = 2500;

    /// <summary>
    /// The sliders: the particles a quarter and half of the render size; no anti-aliasing at <c>--low-end</c>'s render scale, and the game's FXAA
    /// at full size; Potato's character draw distance.
    /// </summary>
    internal static readonly Row[] All =
    [
        new(WorldFrame.ParticleSliders[0], 1, 2),
        new(WorldFrame.UpscalerSliders[0], 0, 1),
        new(WorldFrame.UpscalerSliders[1], WorldOptions.LowEndRenderScale, 1),
        new(WorldFrame.CharacterDistanceSlider, PotatoCharacterDistance, null),
    ];

    /// <summary>
    /// The render scale of <paramref name="tier"/>; null where the tier leaves it to the player.
    /// </summary>
    internal static float? RenderScaleOf(int tier) => All.First(r => r.Label == WorldFrame.UpscalerSliders[1]).At(tier);

    /// <summary>
    /// The low tier whose values are set now; -1 none.
    /// </summary>
    int _tier = -1;

    /// <summary>
    /// What the sliders were before a low tier set them, by label; one missing (the game started at that tier) goes back to its start default.
    /// </summary>
    readonly Dictionary<string, float> _before = [];

    /// <summary>
    /// The game started with its saved settings at low tier <paramref name="tier"/>.
    /// </summary>
    internal void StartAt(int tier) => _tier = tier;

    /// <summary>
    /// Sets the sliders tier <paramref name="tier"/> has values for (keeping what they were when <paramref name="remember"/>) and gives back the
    /// others; those <paramref name="keepSlider"/> names are left alone.
    /// </summary>
    internal void Apply(int tier, bool remember, Func<string, bool>? keepSlider)
    {
        for (int i = 0; i < menu.Values.Sliders.Count; i++)
        {
            var slider = menu.Values.Sliders[i];
            if (All.FirstOrDefault(r => r.Label == slider.Label) is not { } row || keepSlider?.Invoke(slider.Label) == true) continue;

            if (row.At(tier) is { } value)
            {
                if (remember && row.At(_tier) is null) _before[row.Label] = slider.Get();
                slider.Set(value);
            }
            else
            {
                GiveBack(row, slider, menu.Defaults[i]);
            }
        }

        _tier = QualityTiers.HoldsLookOff(tier) ? tier : -1;
    }

    /// <summary>
    /// Puts <paramref name="slider"/> back to what it was before the low tier, else to <paramref name="start"/>; one the player has moved since is
    /// kept. Without this a player who tried Potato was left at Medium with its render scale and no anti-aliasing.
    /// </summary>
    void GiveBack(Row row, Slider slider, float start)
    {
        if (row.At(_tier) is { } held && MathF.Abs(slider.FractionOf(slider.Get()) - slider.FractionOf(held)) <= 0.005f)
            slider.Set(_before.TryGetValue(row.Label, out float before) ? before : start);

        _before.Remove(row.Label);
    }
}
