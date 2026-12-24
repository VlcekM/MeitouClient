using Meitou.Data.Fcs;
using Meitou.Data.Save;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Store only explicit wardrobe choices on each player character, independent of the calendar and sleigh.
/// </summary>
static class ChristmasOutfitSave
{
    /// <summary>
    /// Parts the player changed, including explicit opt-outs.
    /// </summary>
    const string Specified = "meitou christmas specified";

    /// <summary>
    /// Which of those parts are on.
    /// </summary>
    const string Enabled = "meitou christmas enabled";

    /// <summary>
    /// Rebind both local and clan platoons to their newly allocated character ids.
    /// </summary>
    internal static void Restore(World world, Dictionary<SaveCharacter, CharacterId> bySource)
    {
        List<ChristmasOutfit> outfits = [];
        foreach (var (source, id) in bySource)
        {
            if (source.GameState is not { } state) continue;

            int specified = state.Ints.GetValueOrDefault(Specified) & ChristmasState.Wardrobe;
            if (specified == 0) continue;

            outfits.Add(new(id, specified, state.Ints.GetValueOrDefault(Enabled) & specified));
        }

        world.Christmas = world.Christmas with { Outfits = outfits.ToArray() };
    }

    /// <summary>
    /// Leave dormant records alone. Clear obsolete choices when rewriting a live character.
    /// </summary>
    internal static void Write(FcsRecord state, ChristmasState christmas, CharacterId id)
    {
        if (id.IsNone) return;

        foreach (var choice in christmas.Outfits)
        {
            if (choice.Character != id) continue;

            state.Ints[Specified] = choice.Specified;
            state.Ints[Enabled] = choice.Enabled;
            return;
        }

        state.Ints.Remove(Specified);
        state.Ints.Remove(Enabled);
    }
}
