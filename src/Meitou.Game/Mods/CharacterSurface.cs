using Meitou.Game.Rendering.Characters;

namespace Meitou.Modding;

/// <summary>
/// A mod's hook in the characters' colour program (docs/modding.md "Character surface hooks"), declared by <c>characterSurface</c> in its
/// <c>meitou.json</c> and handed out by <see cref="ModContext.CharacterSurface"/>: which parts the hook's <c>hookSurface</c> runs on.
/// </summary>
public sealed class CharacterSurface
{
    /// <summary>
    /// The installed hook this handle marks parts for.
    /// </summary>
    readonly CharacterSurfaceHooks.Hook _hook;

    /// <summary>
    /// A handle on an installed hook.
    /// </summary>
    internal CharacterSurface(CharacterSurfaceHooks.Hook hook) => _hook = hook;

    /// <summary>
    /// Runs the hook on every part <paramref name="applies"/> accepts, asked when a part's material is made (a look built or rebuilt); with
    /// <paramref name="overlay"/> those parts are overlays: drawn after the scene's opaque passes, blended over what lies under them by the
    /// hook's <c>alpha</c>, and casting no shadow and writing no depth. Marks of several calls and mods are asked in registration order, the
    /// first that accepts a part wins. Quick, no world state, the same answer for the same part: it may run on a worker thread. A throw skips
    /// that mark for that part and is logged.
    /// </summary>
    public void Mark(Func<CharacterSurfaceAsk, bool> applies, bool overlay = false)
    {
        ArgumentNullException.ThrowIfNull(applies);
        CharacterSurfaceHooks.Mark(_hook, applies, overlay);
    }

    /// <summary>
    /// Gives the hook four numbers for the parts <paramref name="character"/> wears in <paramref name="slot"/>: its GLSL reads them as
    /// <c>meitouCharacterValue</c> on the parts this mod marked. Kept until set again; zero (the value of everything not set) drops it. They
    /// change no material and build no look, so setting them every frame is fine. Call it from the game's thread; nothing is saved.
    /// </summary>
    public void SetValue(Meitou.Simulation.CharacterId character, Meitou.Data.Characters.AttachSlot slot, System.Numerics.Vector4 value) =>
        CharacterSurfaceHooks.SetValue(_hook, character, slot, value);
}
