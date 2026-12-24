namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The characters' depth prepass switch (docs/character-renderer.md "Depth prepass"): when the visibility buffer is off, the main view draws the
/// characters' depth first and shades only what lies at it, avoiding multi-layer fragment overdraw from <c>discard</c> disabling Early-Z on Vulkan
/// and late-depth writes on Metal. <c>MEITOU_CHARACTER_PREPASS=0</c> draws without it, for comparing.
/// </summary>
public static class CharacterPrepass
{
    /// <summary>
    /// The prepass is drawn where it applies (true, the default).
    /// </summary>
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("MEITOU_CHARACTER_PREPASS") != "0";
}
