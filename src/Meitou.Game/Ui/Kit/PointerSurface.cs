namespace Meitou.Game.Ui.Kit;

/// <summary>
/// The kind of surface painted last under the pointer in the Meitou UI (<see cref="KitInput.TopSurface"/>): only that surface's tooltip shows, as
/// everything painted before it there lies covered.
/// </summary>
internal enum PointerSurface
{
    /// <summary>
    /// Nothing registered or painted under the pointer (the world, or the faithful controls painted before the native HUD).
    /// </summary>
    None,

    /// <summary>
    /// A native HUD dock (<see cref="KitInput.RegisterHitArea"/>).
    /// </summary>
    Dock,

    /// <summary>
    /// A native floating window or dialog (<see cref="KitInput.RegisterOverlayHitArea"/>).
    /// </summary>
    Window,

    /// <summary>
    /// A faithful control (a MyGUI screen's, a mod overlay's, the context menu's), painted by the control painter or natively skinned.
    /// </summary>
    Faithful,
}
