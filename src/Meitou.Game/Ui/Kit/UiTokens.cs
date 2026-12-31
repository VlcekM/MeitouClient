using System.Numerics;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Design tokens for the native Meitou UI kit, encoding <c>docs/meitou-ui/tokens.json</c> and the v12 HUD palette, radii, and type scale.
/// Supports runtime overrides from user settings (rust grain, plate opacity) and theme packs (<see cref="UiThemeCatalog"/>).
/// </summary>
public sealed class UiTokens
{
    /// <summary>
    /// Base plate charcoal fill (<c>#191412</c>).
    /// </summary>
    public Vector4 Plate { get; set; } = Hex(0x191412, 1f);

    /// <summary>
    /// Top of the rust plate vertical tint gradient (<c>rgba(20, 17, 16, 0.16)</c>).
    /// </summary>
    public Vector4 PlateTintTop { get; set; } = Rgba(20, 17, 16, 0.16f);

    /// <summary>
    /// Bottom of the rust plate vertical tint gradient (<c>rgba(10, 9, 8, 0.32)</c>).
    /// </summary>
    public Vector4 PlateTintBottom { get; set; } = Rgba(10, 9, 8, 0.32f);

    /// <summary>
    /// Warm 1px plate border rim (<c>rgba(196, 174, 140, 0.25)</c>).
    /// </summary>
    public Vector4 PlateRim { get; set; } = Rgba(196, 174, 140, 0.25f);

    /// <summary>
    /// Subtle internal divider rim (<c>rgba(175, 166, 139, 0.10)</c>).
    /// </summary>
    public Vector4 PlateRimSoft { get; set; } = Rgba(175, 166, 139, 0.10f);

    /// <summary>
    /// Dark metal bar/well border (<c>#1a1514</c>).
    /// </summary>
    public Vector4 MetalEdge { get; set; } = Hex(0x1a1514, 1f);

    /// <summary>
    /// Recessed well fill (<c>rgba(11, 9, 8, 0.80)</c>).
    /// </summary>
    public Vector4 WellFill { get; set; } = Rgba(11, 9, 8, 0.80f);

    /// <summary>
    /// Recessed well border (<c>rgba(175, 166, 139, 0.13)</c>).
    /// </summary>
    public Vector4 WellBorder { get; set; } = Rgba(175, 166, 139, 0.13f);

    /// <summary>
    /// Worn paper base fill (<c>#7a6d61</c>).
    /// </summary>
    public Vector4 Paper { get; set; } = Hex(0x7a6d61, 1f);

    /// <summary>
    /// Highlighted paper / bright bone text (<c>#d9ceb8</c>).
    /// </summary>
    public Vector4 PaperLight { get; set; } = Hex(0xd9ceb8, 1f);

    /// <summary>
    /// Dark paper border ink (<c>rgba(20, 8, 6, 0.90)</c>).
    /// </summary>
    public Vector4 PaperEdge { get; set; } = Rgba(20, 8, 6, 0.90f);

    /// <summary>
    /// Primary text on dark plates (<c>#afa68b</c>).
    /// </summary>
    public Vector4 Main { get; set; } = Hex(0xafa68b, 1f);

    /// <summary>
    /// Primary ink on worn paper (<c>#140806</c>).
    /// </summary>
    public Vector4 Secondary { get; set; } = Hex(0x140806, 1f);

    /// <summary>
    /// Subtitle / heading ink on paper (<c>#492620</c>).
    /// </summary>
    public Vector4 Title { get; set; } = Hex(0x492620, 1f);

    /// <summary>
    /// Danger ink on paper (<c>#59231a</c>).
    /// </summary>
    public Vector4 Bad { get; set; } = Hex(0x59231a, 1f);

    /// <summary>
    /// Bright danger / hurt colour on dark plates (<c>#c8523d</c>).
    /// </summary>
    public Vector4 BadBright { get; set; } = Hex(0xc8523d, 1f);

    /// <summary>
    /// Healthy / positive status ink on paper (<c>#21371a</c>).
    /// </summary>
    public Vector4 GoodOnPaper { get; set; } = Hex(0x21371a, 1f);

    /// <summary>
    /// Positive / buffed value on dark plates (<c>#a8b774</c>).
    /// </summary>
    public Vector4 Good { get; set; } = Hex(0xa8b774, 1f);

    /// <summary>
    /// Muted disabled ink (<c>#444444</c>).
    /// </summary>
    public Vector4 Greyed { get; set; } = Hex(0x444444, 1f);

    /// <summary>
    /// Muted secondary label on dark plates (<c>#9e9585</c>).
    /// </summary>
    public Vector4 GreyedBright { get; set; } = Hex(0x9e9585, 1f);

    /// <summary>
    /// Muted brass accent (<c>#6e6559</c>).
    /// </summary>
    public Vector4 Brass { get; set; } = Hex(0x6e6559, 1f);

    /// <summary>
    /// Light bone-brass accent (<c>#cfc4ae</c>).
    /// </summary>
    public Vector4 BrassLight { get; set; } = Hex(0xcfc4ae, 1f);

    /// <summary>
    /// Keyboard focus ring (<c>rgba(217, 206, 184, 0.55)</c>).
    /// </summary>
    public Vector4 FocusRing { get; set; } = Rgba(217, 206, 184, 0.55f);

    /// <summary>
    /// Legacy selection colour retained for theme compatibility.
    /// </summary>
    public Vector4 SelectedFill { get; set; } = Hex(0x494542, 0.96f);

    /// <summary>
    /// Legacy selection colour retained for theme compatibility.
    /// </summary>
    public Vector4 SelectedRim { get; set; } = Hex(0x918b85, 1f);

    /// <summary>
    /// Legacy selection colour retained for theme compatibility.
    /// </summary>
    public Vector4 SelectedInk { get; set; } = Hex(0xf3f1ee, 1f);

    /// <summary>
    /// Drop shadow colour (<c>rgba(0, 0, 0, 0.65)</c>).
    /// </summary>
    public Vector4 Shadow { get; set; } = Rgba(0, 0, 0, 0.65f);

    /// <summary>
    /// Vignette base colour (<c>#080605</c>).
    /// </summary>
    public Vector4 Vignette { get; set; } = Hex(0x080605, 1f);

    /// <summary>
    /// Rust grain blend opacity (<c>0.00..0.90</c>, default <c>0.65</c>).
    /// </summary>
    public float RustOpacity { get; set; } = 0.65f;

    /// <summary>
    /// Overall plate alpha (<c>0.50..1.00</c>, default <c>1.00</c>).
    /// </summary>
    public float PlateOpacity { get; set; } = 1.00f;

    /// <summary>
    /// Corner radius for progress / medical bars (<c>2px</c>).
    /// </summary>
    public float RadiusBar { get; set; } = 2f;

    /// <summary>
    /// Corner radius for portrait frames (<c>4px</c>).
    /// </summary>
    public float RadiusPortrait { get; set; } = 4f;

    /// <summary>
    /// Corner radius for recessed wells (<c>5px</c>).
    /// </summary>
    public float RadiusInner { get; set; } = 5f;

    /// <summary>
    /// Corner radius for forged buttons and tabs (<c>4px</c>).
    /// </summary>
    public float RadiusButton { get; set; } = 4f;

    /// <summary>
    /// Corner radius for HUD plates and paper cards (<c>6px</c>).
    /// </summary>
    public float RadiusCard { get; set; } = 6f;

    /// <summary>
    /// Corner radius for floating windows (<c>8px</c>).
    /// </summary>
    public float RadiusWindow { get; set; } = 8f;

    /// <summary>
    /// Fallback solid medical bar colours when atlas textures are unavailable.
    /// </summary>
    public Vector4 BarLife { get; set; } = Hex(0x7e7a4f, 1f);

    /// <summary>
    /// Fallback bandaged / healed bar colour.
    /// </summary>
    public Vector4 BarHealed { get; set; } = Hex(0xbaa87f, 1f);

    /// <summary>
    /// Fallback stunned / wear cap bar colour.
    /// </summary>
    public Vector4 BarStunned { get; set; } = Hex(0x5b514e, 1f);

    /// <summary>
    /// Fallback cut / hurt bar colour.
    /// </summary>
    public Vector4 BarHurt { get; set; } = Hex(0x733625, 1f);

    /// <summary>
    /// Fallback robotic limb bar colour.
    /// </summary>
    public Vector4 BarRobot { get; set; } = Hex(0x726d68, 1f);

    /// <summary>
    /// The Colour bars' flat fill of flesh parts and Blood (<c>#6f9a45</c>, the inspector's <c>Bar colours: Colour</c> option).
    /// </summary>
    public Vector4 BarColourLife { get; set; } = Hex(0x6f9a45, 1f);

    /// <summary>
    /// The Colour bars' flat fill of robotic limbs and a robot's Oil (<c>#4a78a8</c>).
    /// </summary>
    public Vector4 BarColourRobot { get; set; } = Hex(0x4a78a8, 1f);

    /// <summary>
    /// The Colour bars' Hunger below the hunger penalty line (<c>#c8902e</c>): the row's middle layer, drawn under the green.
    /// </summary>
    public Vector4 BarColourHunger { get; set; } = Hex(0xc8902e, 1f);

    /// <summary>
    /// Whether the worn paper is dark (a UI mod repainted it), so the ink picked for it, <see cref="Secondary"/>, is the lighter of the two.
    /// </summary>
    public bool DarkPaper { get; private set; }

    /// <summary>
    /// Takes <paramref name="ink"/> as the ink on the worn paper, whose luminance is <paramref name="paper"/>. On dark paper the title, bad and good inks become the ones of the dark plates,
    /// which the paper's own would not be read on.
    /// </summary>
    internal void SetPaperInk(Vector4 ink, float paper)
    {
        Secondary = ink;
        DarkPaper = PaperInk.Luminance(ink) > paper;
        if (DarkPaper) (Title, Bad, GoodOnPaper) = (BrassLight, BadBright, Good);
    }

    /// <summary>
    /// Creates a deep copy of this token set.
    /// </summary>
    public UiTokens Clone() => (UiTokens)MemberwiseClone();

    /// <summary>
    /// Converts a 24-bit RGB hex literal and alpha into a linear-component <see cref="Vector4"/>.
    /// </summary>
    public static Vector4 Hex(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    /// <summary>
    /// Converts 0..255 RGB bytes and 0..1 alpha into a <see cref="Vector4"/>.
    /// </summary>
    public static Vector4 Rgba(int r, int g, int b, float a) => new(r / 255f, g / 255f, b / 255f, a);

    /// <summary>
    /// Parses a CSS hex colour (<c>#rrggbb</c> or <c>#rrggbbaa</c>); returns <paramref name="fallback"/> on failure.
    /// </summary>
    public static Vector4 ParseHex(string? text, Vector4 fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var s = text.AsSpan().Trim();
        if (s.Length > 0 && s[0] == '#') s = s[1..];
        if (s.Length == 6 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
            return Hex(rgb, 1f);
        if (s.Length == 8 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint rgba))
            return new(((rgba >> 24) & 0xFF) / 255f, ((rgba >> 16) & 0xFF) / 255f, ((rgba >> 8) & 0xFF) / 255f, (rgba & 0xFF) / 255f);
        return fallback;
    }
}
