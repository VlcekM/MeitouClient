using Meitou.Data.Characters;

namespace Meitou.Simulation;

/// <summary>
/// A code mod's own layer of look bulges (docs/modding.md "Look bulges"), from <c>ModContext.AddLookBulges</c>: the mod's systems set each
/// character's list on it, and the drawn look combines every mod's layer in load order, so two mods never undo each other's.
/// </summary>
public sealed class ModLookBulges
{
    /// <summary>
    /// The places handed out so far: each layer the registry takes gets the next, in load order.
    /// </summary>
    static int s_taken = -1;

    /// <summary>
    /// Makes a layer for the mod <paramref name="mod"/>, used once the registry has taken it (<see cref="Take"/>).
    /// </summary>
    public ModLookBulges(string mod) => Mod = mod;

    /// <summary>
    /// The id of the mod that owns the layer.
    /// </summary>
    public string Mod { get; }

    /// <summary>
    /// The layer's place among all mods' layers (load order); -1 until the registry takes it, when setting does nothing.
    /// </summary>
    public int Order { get; private set; } = -1;

    /// <summary>
    /// Gives the layer the next place, once; the registry calls it as it commits each mod's registrations in load order.
    /// </summary>
    internal void Take()
    {
        if (Order < 0) Order = Interlocked.Increment(ref s_taken);
    }

    /// <summary>
    /// Replaces this layer's bulges on <paramref name="cold"/> with a copy of <paramref name="bulges"/> (null or empty takes them off). Serial
    /// phases only; display only, neither hashed nor saved, so the mod sets them again after a load. A bulge without a bone throws.
    /// </summary>
    public void Set(CharacterCold cold, IReadOnlyList<LookBulge>? bulges)
    {
        ArgumentNullException.ThrowIfNull(cold);
        if (bulges is not null)
        {
            foreach (var bulge in bulges)
                if (bulge.Bone is null) throw new ArgumentException("A look bulge needs a bone.", nameof(bulges));
        }

        if (Order >= 0) cold.SetBulges(Order, bulges);
    }

    /// <summary>
    /// Takes this layer's bulges off <paramref name="cold"/>.
    /// </summary>
    public void Clear(CharacterCold cold) => Set(cold, null);

    /// <summary>
    /// This layer's bulges on <paramref name="cold"/>, without the other mods'; empty for none.
    /// </summary>
    public IReadOnlyList<LookBulge> Of(CharacterCold cold) => cold.BulgesOf(Order);
}
