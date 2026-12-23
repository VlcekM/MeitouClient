namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The objects a depth pass draws: all of them, those that stand still, or the moved meshes alone.
/// </summary>
public enum DepthCasters
{
    /// <summary>
    /// Every object.
    /// </summary>
    All,

    /// <summary>
    /// Everything but the moved meshes.
    /// </summary>
    Still,

    /// <summary>
    /// The moved meshes alone.
    /// </summary>
    Movers,
}
