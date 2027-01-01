using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The machines of worked rocks on the CAMERA record (docs/formats/save.md "Rock machines"): a rock has no building state in the zone files, so
/// its machine is Meitou-only keys: <c>meitou rock&lt;i&gt;</c> (the rock's natural site id), bool <c>meitou rock&lt;i&gt; own</c> (the player's
/// faction has claimed it), int <c>meitou rock&lt;i&gt; town</c> (its player town's number, absent: none) and the status, output and inputs as the
/// town machines' parts (<see cref="TownMachineSave"/>). The original ignores them (keys are read by name).
/// </summary>
public static class RockMachineSave
{
    /// <summary>
    /// The prefix of every rock machine key.
    /// </summary>
    const string Prefix = "meitou rock";

    /// <summary>
    /// The key of entry <paramref name="i"/>.
    /// </summary>
    static string Key(int i) => Prefix + i.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The key naming the outpost (its instance id) a clan's rock is worked from: a clan's town number is not kept across a load.
    /// </summary>
    const string ClanTownSuffix = " clan town";

    /// <summary>
    /// Writes the rocks' machines over the camera record's entries (the old ones removed first). A clan's claim is not written: it is kept in the
    /// clans' sidecar (<see cref="WriteClan"/>), where the original would load it unclaimed or as the player's.
    /// </summary>
    public static void Write(FcsRecord camera, World world, ProductionSystem production)
    {
        TownMachineSave.Clear(camera, Prefix);

        int n = 0;
        foreach (var m in world.Machines.All)
        {
            if (!ProductionSystem.IsNatural(m.Site)) continue;

            var (owner, town) = production.RockClaim(m.Site);
            if (world.Players.IsOtherHuman(owner)) continue;

            string key = Key(n++);
            camera.Strings[key] = m.Site;
            if (owner >= 0 && owner == world.Player.Faction) camera.Bools[key + " own"] = true;
            if (town != 0) camera.Ints[key + " town"] = town;
            TownMachineSave.WriteState(camera, key, m);
        }
    }

    /// <summary>
    /// Writes the rocks clan <paramref name="clan"/> has claimed, as <see cref="Write"/> writes the player's, into <paramref name="keys"/>; the
    /// outpost a rock is worked from is named by its instance id.
    /// </summary>
    public static void WriteClan(FcsRecord keys, World world, ProductionSystem production, int clan)
    {
        int n = 0;
        foreach (var m in world.Machines.All)
        {
            if (!ProductionSystem.IsNatural(m.Site)) continue;

            var (owner, town) = production.RockClaim(m.Site);
            if (owner != clan) continue;

            WriteClanEntry(keys, world, m, town, n++);
        }
    }

    /// <summary>
    /// Groups all claimed natural-rock machines by owning faction in a single pass so multi-clan save capture avoids rescanning
    /// <see cref="World.Machines"/> per clan.
    /// </summary>
    internal static Dictionary<int, List<(Machine Machine, int Town)>> ClanRocksByOwner(World world, ProductionSystem production)
    {
        var byOwner = new Dictionary<int, List<(Machine Machine, int Town)>>();
        foreach (var m in world.Machines.All)
        {
            if (!ProductionSystem.IsNatural(m.Site)) continue;

            var (owner, town) = production.RockClaim(m.Site);
            if (owner < 0) continue;

            if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = [];
            list.Add((m, town));
        }

        return byOwner;
    }

    /// <summary>
    /// Writes pre-grouped rock machines of one clan into <paramref name="keys"/>.
    /// </summary>
    internal static void WriteClan(FcsRecord keys, World world, IReadOnlyList<(Machine Machine, int Town)> rocks)
    {
        for (int i = 0; i < rocks.Count; i++) WriteClanEntry(keys, world, rocks[i].Machine, rocks[i].Town, i);
    }

    /// <summary>
    /// Writes a single clan rock entry at index <paramref name="index"/>.
    /// </summary>
    static void WriteClanEntry(FcsRecord keys, World world, Machine m, int town, int index)
    {
        string key = Key(index);
        keys.Strings[key] = m.Site;
        if (world.Buildings.FindTown(town)?.SaveInstance is { } instance) keys.Strings[key + ClanTownSuffix] = instance;
        TownMachineSave.WriteState(keys, key, m);
    }

    /// <summary>
    /// Makes the rocks' machines the save holds (an id naming no rock of the data is dropped); a claimed rock is the player's faction's.
    /// </summary>
    public static void Read(FcsRecord camera, World world, ProductionSystem production) =>
        ReadEntries(camera, world, production, world.Player.Faction, (keys, i) => keys.Bools.GetValueOrDefault(Key(i) + " own"),
            (keys, i) => keys.Ints.GetValueOrDefault(Key(i) + " town"));

    /// <summary>
    /// Makes the rocks clan <paramref name="clan"/> had claimed (<see cref="WriteClan"/>), worked from the outposts <paramref name="townOf"/> maps
    /// their instance ids to.
    /// </summary>
    public static void ReadClan(FcsRecord keys, World world, ProductionSystem production, int clan, IReadOnlyDictionary<string, int> townOf) =>
        ReadEntries(keys, world, production, clan, (_, _) => true,
            (entries, i) => entries.Strings.TryGetValue(Key(i) + ClanTownSuffix, out var instance) ? townOf.GetValueOrDefault(instance) : 0);

    /// <summary>
    /// The entries of <paramref name="keys"/>: each rock's machine, claimed by <paramref name="owner"/> when <paramref name="claimed"/> says so,
    /// worked from the outpost <paramref name="townOf"/> gives.
    /// </summary>
    static void ReadEntries(FcsRecord keys, World world, ProductionSystem production, int owner, Func<FcsRecord, int, bool> claimed,
        Func<FcsRecord, int, int> townOf)
    {
        if (!keys.Strings.ContainsKey(Key(0))) return;

        for (int i = 0; keys.Strings.TryGetValue(Key(i), out var id); i++)
        {
            int claim = claimed(keys, i) ? owner : -1;
            if (production.RestoreRock(world, id, claim, townOf(keys, i)) is not { } m) continue;

            TownMachineSave.ReadState(keys, Key(i), m);
        }

        world.Machines.Touch();
    }
}
