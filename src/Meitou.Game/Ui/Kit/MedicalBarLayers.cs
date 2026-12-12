namespace Meitou.Game.Ui.Kit;

/// <summary>
/// One layer of a medical bar drawn by <see cref="KitCanvas.MedicalBar"/>.
/// </summary>
internal enum MedicalBarLayer
{
    /// <summary>
    /// The cut / hurt fill (<c>Kenshi_LifeBarHurtSkin</c>).
    /// </summary>
    Hurt,

    /// <summary>
    /// The brief flash over the life just lost.
    /// </summary>
    Trail,

    /// <summary>
    /// The stunned fill.
    /// </summary>
    Stunned,

    /// <summary>
    /// The bandaged fill (the Hunger row's middle layer).
    /// </summary>
    Healed,

    /// <summary>
    /// The splint fill.
    /// </summary>
    Splint,

    /// <summary>
    /// The life fill, or the robotic fill of a robotic part.
    /// </summary>
    Life,

    /// <summary>
    /// The right-anchored wear / stun cap.
    /// </summary>
    WearCap,

    /// <summary>
    /// The X pattern of a stump or a crushed limb (<c>Kenshi_LifeBarCrushedSkin</c>, mostly transparent) over the whole bar.
    /// </summary>
    Crushed,
}

/// <summary>
/// A layer of a medical bar and the fraction of the bar it covers.
/// </summary>
internal readonly record struct MedicalBarFill(MedicalBarLayer Layer, float Frac);

/// <summary>
/// The order and widths of a medical bar's layers, shared by the paper and Colour looks.
/// </summary>
internal static class MedicalBarLayers
{
    /// <summary>
    /// The most layers a bar draws.
    /// </summary>
    public const int Max = 8;

    /// <summary>
    /// The smallest fraction a fill is drawn at.
    /// </summary>
    const float MinFrac = 0.002f;

    /// <summary>
    /// Writes <paramref name="spec"/>'s layers bottom up into <paramref name="into"/> (at least <see cref="Max"/> long) and returns their count.
    /// The original's row (<c>Kenshi_MainPanel.layout</c>) stacks <c>Crushed</c> over the green at full width, so a stump or a crushed limb
    /// shows its X pattern across the whole bar, on top of every fill (docs/game/ui-screens.md).
    /// </summary>
    public static int Plan(in MedicalBarSpec spec, float life, Span<MedicalBarFill> into)
    {
        int n = 0;
        if (spec.HurtFrac > MinFrac) into[n++] = new(MedicalBarLayer.Hurt, spec.HurtFrac);
        into[n++] = new(MedicalBarLayer.Trail, life);

        if (spec.StunFrac > MinFrac) into[n++] = new(MedicalBarLayer.Stunned, spec.StunFrac);
        if (spec.HealedFrac > MinFrac) into[n++] = new(MedicalBarLayer.Healed, spec.HealedFrac);
        if (spec.SplintFrac > MinFrac) into[n++] = new(MedicalBarLayer.Splint, spec.SplintFrac);
        if (life > MinFrac) into[n++] = new(MedicalBarLayer.Life, life);

        if (spec.WearCapFrac > MinFrac) into[n++] = new(MedicalBarLayer.WearCap, spec.WearCapFrac);
        if (spec.IsCrushed) into[n++] = new(MedicalBarLayer.Crushed, 1f);

        return n;
    }
}
