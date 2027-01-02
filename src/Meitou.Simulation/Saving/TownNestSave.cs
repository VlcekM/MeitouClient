using System.Globalization;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The nests a town scatters, in its state (docs/formats/save.md "Town states"). The original stands their camps from this list alone when it loads
/// the town, so a town with none keeps its homes' campfires, seats and poles away for good. Meitou finds them from the housing instead and reads no
/// list.
/// </summary>
static class TownNestSave
{
    /// <summary>
    /// What the entries' ids begin with, before their number.
    /// </summary>
    const string IdPrefix = "nest";

    /// <summary>
    /// The prefix of the home's handle in an entry's state.
    /// </summary>
    const string HomePrefix = "B";

    /// <summary>
    /// One entry: the nest's TOWN, where it lies, and the handle of the home it lies round (null: the town's own scatter at its centre).
    /// </summary>
    readonly record struct Entry(string Nest, Vector3 Position, Hand? Home);

    /// <summary>
    /// Writes the list of every placed town into its state; one that names the same nests and homes already stays as it is.
    /// <paramref name="buildings"/> are the save's building states by key: a home without one has not been housed for the original yet.
    /// </summary>
    public static void Write(SaveBuilder builder, World world, PopulationData data, IReadOnlyDictionary<string, FcsRecord> buildings)
    {
        var sites = new Dictionary<string, TownSite>(StringComparer.Ordinal);
        foreach (var site in data.Sites)
        {
            if (site.InstanceId.Length > 0) sites.TryAdd(site.InstanceId, site);
        }

        foreach (var town in builder.Game.Towns)
        {
            if (town.IsNest || !sites.TryGetValue(town.Instance, out var site)) continue;

            var entries = EntriesOf(world, data, site, buildings);
            var saved = town.Record.Instances.Where(IsEntry).ToList();
            if (Same(builder.Game, saved, entries)) continue;

            Drop(builder.Game, town, saved);
            for (int k = 0; k < entries.Count; k++)
            {
                string id = IdPrefix + k.ToString(CultureInfo.InvariantCulture);
                builder.AddTownNest(town, id, entries[k].Nest, entries[k].Position, HomePrefix, entries[k].Home);
            }
        }
    }

    /// <summary>
    /// The town's nests as the original lists them: its own when it has <c>spawn in town centre</c>, then those of its homes' residents, none where
    /// no camp is laid (<see cref="PopulationSystem.CampFreeHomes"/>: a home of the player's, whose purchase drops it, and a cleared camp).
    /// </summary>
    static List<Entry> EntriesOf(World world, PopulationData data, TownSite site, IReadOnlyDictionary<string, FcsRecord> buildings)
    {
        var entries = new List<Entry>();
        var campFree = world.SystemOf<PopulationSystem>()?.CampFreeHomes(world, site) ?? [];
        if (site.Town.SpawnInTownCentre && !campFree.Contains(TownCamps.Centre)) entries.Add(new Entry(site.Town.Id, site.Position, null));

        foreach (var home in site.Buildings)
        {
            if (campFree.Contains(home.Key)) continue;

            var nests = PopulationSystem.NestsOf(world, data, home);
            if (nests.Count == 0 || !buildings.TryGetValue(home.Key, out var state)) continue;
            if (Hand.Read(state, "handle") is not { IsNull: false } hand) continue;

            foreach (string nest in nests) entries.Add(new Entry(nest, home.Position, hand));
        }

        return entries;
    }

    /// <summary>
    /// Whether an instance of a town state is an entry of the list: <c>nest&lt;k&gt;</c>.
    /// </summary>
    static bool IsEntry(FcsInstance instance) =>
        instance.Id.StartsWith(IdPrefix, StringComparison.Ordinal) && int.TryParse(instance.Id.AsSpan(IdPrefix.Length), out _);

    /// <summary>
    /// Whether the saved entries name the same nests round the same homes as <paramref name="entries"/>, in any order.
    /// </summary>
    static bool Same(SaveGame game, List<FcsInstance> saved, List<Entry> entries)
    {
        if (saved.Count != entries.Count) return false;
        if (saved.Count == 0) return true;

        var have = saved.Select(i => (i.Target, Slot(HomeOf(game, i)))).ToHashSet();
        return entries.TrueForAll(e => have.Contains((e.Nest, Slot(e.Home))));
    }

    /// <summary>
    /// The container and slot of a home's handle; (-1, -1) for none.
    /// </summary>
    static (int C, int I) Slot(Hand? home) => home is { } h ? (h.C, h.I) : (-1, -1);

    /// <summary>
    /// The home a saved entry's state names; null when it has no state.
    /// </summary>
    static Hand? HomeOf(SaveGame game, FcsInstance entry) =>
        entry.States.Count > 0 && game.Quick.Records.Find(r => r.StringId == entry.States[0]) is { } state ? Hand.Read(state, HomePrefix) : null;

    /// <summary>
    /// Takes the saved entries and their states out of the save.
    /// </summary>
    static void Drop(SaveGame game, SaveTown town, List<FcsInstance> saved)
    {
        if (saved.Count == 0) return;

        var states = saved.SelectMany(i => i.States).ToHashSet(StringComparer.Ordinal);
        game.Quick.Records.RemoveAll(r => states.Contains(r.StringId));
        town.Record.Instances.RemoveAll(IsEntry);
    }
}
