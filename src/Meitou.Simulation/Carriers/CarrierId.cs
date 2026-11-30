namespace Meitou.Simulation.Carriers;

/// <summary>
/// A carrier's id (docs/modding.md "Carriers"; Meitou's): the mod that owns it and the mod's own number for it, so two mods' carriers never
/// share one. A mod makes its ids with <see cref="Of"/> (the game's <c>ModContext.Carrier</c>); the default value is no carrier.
/// </summary>
/// <param name="Owner">The owning mod (<see cref="OwnerOf"/> of its manifest id); 0: none.</param>
/// <param name="Number">The mod's own number for the carrier.</param>
public readonly record struct CarrierId(uint Owner, int Number)
{
    /// <summary>
    /// No carrier.
    /// </summary>
    public static CarrierId None => default;

    /// <summary>
    /// Whether this is no carrier.
    /// </summary>
    public bool IsNone => Owner == 0;

    /// <summary>
    /// The owner value of the mod with manifest id <paramref name="mod"/>: a stable hash of it, never 0.
    /// </summary>
    public static uint OwnerOf(string mod)
    {
        ulong hash = Rng.StableHash(mod);
        return (uint)(hash ^ hash >> 32) | 1;
    }

    /// <summary>
    /// The id of carrier <paramref name="number"/> of the mod with manifest id <paramref name="mod"/>.
    /// </summary>
    public static CarrierId Of(string mod, int number) => new(OwnerOf(mod), number);
}
