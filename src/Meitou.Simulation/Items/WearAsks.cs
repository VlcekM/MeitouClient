using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Items;

/// <summary>
/// The <see cref="WearAsk"/> of a character in the world (docs/modding.md "Wear rules").
/// </summary>
public static class WearAsks
{
    /// <summary>
    /// The ask for <paramref name="wearer"/> (null: no wearer, so no limit) wearing the item record <paramref name="item"/> in
    /// <paramref name="section"/> ("" none).
    /// </summary>
    public static WearAsk Of(CharacterCold? wearer, string item, string section)
    {
        if (wearer is null) return WearAsk.Of(item, "", section: section);

        return new WearAsk
        {
            Item = item,
            Race = wearer.Race?.StringId ?? "",
            Animal = SquadRegistry.IsAnimal(wearer),
            Section = section,
            CharacterRecord = wearer.RecordId,
            Character = wearer.LastingId.Value,
            Faction = wearer.Faction,
            Player = wearer.IsPlayer,
        };
    }
}
