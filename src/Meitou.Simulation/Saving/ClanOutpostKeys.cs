using Meitou.Data.Fcs;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Meitou's string keys naming a clan's outpost beside a town handle (docs/formats/save.md "Clans"): the original's files hold no clan outpost, so
/// its handle is written null and its instance id (<see cref="Construction.PlayerTown.SaveInstance"/>) under <c>meitou outpost </c> followed by the
/// handle's key, which the load reads where the handle names no town.
/// </summary>
static class ClanOutpostKeys
{
    /// <summary>
    /// What precedes the handle's key in an outpost key.
    /// </summary>
    const string Prefix = "meitou outpost ";

    /// <summary>
    /// The outpost key beside the handle key <paramref name="hand"/>.
    /// </summary>
    internal static string KeyOf(string hand) => Prefix + hand;

    /// <summary>
    /// The instance id of a clan's outpost, given now when it has none yet (the clans' sidecar, written after the platoons and war states, keeps it);
    /// null for any other town.
    /// </summary>
    internal static string? InstanceOf(World world, PopulationData data, CampaignTown t)
    {
        if (t.Site >= 0 || t.Nest > 0 || world.Buildings.FindTown(t.PlayerTown) is not { } town || !data.Relations.IsClan(town.Owner)) return null;

        return town.SaveInstance ??= ClanBuildingSave.FreshInstance(world, data.Relations.Record(town.Owner).Id);
    }

    /// <summary>
    /// Writes <paramref name="instance"/> beside the handle key <paramref name="hand"/>; removes the key for null.
    /// </summary>
    internal static void Write(FcsRecord record, string hand, string? instance)
    {
        if (instance is not null) record.Strings[KeyOf(hand)] = instance;
        else record.Strings.Remove(KeyOf(hand));
    }

    /// <summary>
    /// The instance id written beside the handle key <paramref name="hand"/>; null without one.
    /// </summary>
    internal static string? Read(FcsRecord record, string hand) => record.Strings.GetValueOrDefault(KeyOf(hand)) is { Length: > 0 } id ? id : null;

    /// <summary>
    /// <paramref name="named"/> (the town a saved handle names), else the outpost of the world whose instance id is <paramref name="instance"/>; none
    /// when neither names a town.
    /// </summary>
    internal static CampaignTown TownOf(World world, CampaignTown named, string? instance)
    {
        if (!named.IsNone || instance is null) return named;

        foreach (var t in world.Buildings.Towns)
            if (t.SaveInstance == instance) return CampaignTown.OfPlayer(t.Number);
        return named;
    }
}
