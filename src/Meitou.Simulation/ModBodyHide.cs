using Meitou.Data.Characters;

namespace Meitou.Simulation;

/// <summary>
/// A code mod's own layer of hidden body regions (docs/modding.md "Hidden body regions"), only from <c>ModContext.AddBodyHide</c>: the mod's
/// systems set which regions of each character are not drawn (an animation, a status, a one-sided prosthetic), and the drawn character hides every
/// mod's layer together (OR, in load order), so two mods' hides never undo each other's. A layer can also show regions (<see cref="Show"/>: an
/// open visor, rolled-up sleeves) whatever the worn items, the look or any layer hide: a show from any mod beats a hide from any source. Display
/// only: hits, coverage and armour are unchanged, and a change reaches the next frame without rebuilding the look.
/// </summary>
public sealed class ModBodyHide
{
    #region Registration

    /// <summary>
    /// Every layer the registry has taken, by <see cref="Order"/>.
    /// </summary>
    static readonly List<ModBodyHide> TakenLayers = [];

    /// <summary>
    /// The owning mod of each taken layer, by <see cref="Order"/>: a copy made again whenever a layer is taken, so <see cref="ModAt"/> reads it
    /// without a lock on the publish path.
    /// </summary>
    static volatile string[] s_mods = [];

    /// <summary>
    /// <see cref="Order"/>, written only after <see cref="s_mods"/> names the layer's owner, so a reader that sees the place finds the owner.
    /// </summary>
    int _order = -1;

    /// <summary>
    /// Makes a layer for the mod <paramref name="mod"/>, used once the registry has taken it (<see cref="Take"/>).
    /// </summary>
    internal ModBodyHide(string mod) => Mod = mod;

    /// <summary>
    /// The id of the mod that owns the layer.
    /// </summary>
    public string Mod { get; }

    /// <summary>
    /// The layer's place among all mods' layers (load order); -1 until the registry takes it, when it sets and reads nothing.
    /// </summary>
    public int Order => Volatile.Read(ref _order);

    /// <summary>
    /// Gives the layer the next place, once; the registry calls it as it commits each mod's registrations in load order.
    /// </summary>
    internal void Take()
    {
        lock (TakenLayers)
        {
            if (_order >= 0) return;

            TakenLayers.Add(this);
            s_mods = [.. TakenLayers.Select(l => l.Mod)];
            Volatile.Write(ref _order, TakenLayers.Count - 1);
        }
    }

    /// <summary>
    /// The mod owning the layer at <paramref name="order"/>; empty for an unknown place. Takes no lock (<see cref="s_mods"/>).
    /// </summary>
    internal static string ModAt(int order)
    {
        var mods = s_mods;
        return (uint)order < (uint)mods.Length ? mods[order] : "";
    }

    #endregion

    #region Per character

    /// <summary>
    /// Hides <paramref name="regions"/> of <paramref name="cold"/> for this layer, in place of what it hid before (<see cref="BodyRegions.None"/>
    /// takes the layer off). Serial phases only; neither hashed nor saved, so the mod sets it again after a load (<c>IWorldReady</c>).
    /// </summary>
    public void Set(CharacterCold cold, BodyRegions regions)
    {
        ArgumentNullException.ThrowIfNull(cold);
        if (Order >= 0) cold.SetHiddenRegions(Order, regions & BodyRegions.All);
    }

    /// <summary>
    /// Shows <paramref name="regions"/> of <paramref name="cold"/> for this layer whatever hides them (the worn items' <c>hide body</c>, the look
    /// extras, any layer's <see cref="Set"/>), in place of what it showed before (<see cref="BodyRegions.None"/> shows nothing more). Only the
    /// body's vertices come back: a worn item stays drawn, and hair or a beard the look left out under a head-hiding item stays out. Serial phases
    /// only; neither hashed nor saved.
    /// </summary>
    public void Show(CharacterCold cold, BodyRegions regions)
    {
        ArgumentNullException.ThrowIfNull(cold);
        if (Order >= 0) cold.SetShownRegions(Order, regions & BodyRegions.All);
    }

    /// <summary>
    /// Takes this layer off <paramref name="cold"/>: it hides and shows nothing.
    /// </summary>
    public void Clear(CharacterCold cold)
    {
        Set(cold, BodyRegions.None);
        Show(cold, BodyRegions.None);
    }

    /// <summary>
    /// What this layer hides on <paramref name="cold"/>, without the other mods'; none for a layer not taken.
    /// </summary>
    public BodyRegions Of(CharacterCold cold)
    {
        ArgumentNullException.ThrowIfNull(cold);
        return Order < 0 ? BodyRegions.None : cold.HiddenRegionsOf(Order);
    }

    /// <summary>
    /// What this layer shows on <paramref name="cold"/> (<see cref="Show"/>), without the other mods'; none for a layer not taken.
    /// </summary>
    public BodyRegions ShownOf(CharacterCold cold)
    {
        ArgumentNullException.ThrowIfNull(cold);
        return Order < 0 ? BodyRegions.None : cold.ShownRegionsOf(Order);
    }

    #endregion
}
