namespace Meitou.Simulation.Player;

/// <summary>
/// A mod's right-click order to some characters (docs/modding.md "Commands"; Meitou's): the player's order rules treat it as one of the game's
/// (<see cref="OrderGiver.Ordered"/>, <see cref="OrderGiver.With"/>; a character getting up skips it, as it skips a move).
/// </summary>
public interface ICharacterOrder
{
    /// <summary>
    /// The characters it goes to (empty: the selection).
    /// </summary>
    IReadOnlyList<CharacterId> Characters { get; }

    /// <summary>
    /// The order with only <paramref name="keep"/> as its characters.
    /// </summary>
    SimCommand WithCharacters(IReadOnlyList<CharacterId> keep);
}
