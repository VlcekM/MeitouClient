using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The machines of worked rocks on the CAMERA record (docs/formats/save.md "Rock machines"): a rock has no building state in the zone files, so
/// its machine is Meitou-only keys: <c>meitou rock&lt;i&gt;</c> (the rock's natural site id), bool <c>meitou rock&lt;i&gt; own</c> (the player's
/// faction has claimed it), int <c>meitou rock&lt;i&gt; town</c> (its player town's number, absent: none), ints
/// <c>meitou rock&lt;i&gt; outpost</c> and <c>outpost serial</c> (that town's handle, its container and serial, which name it when a load numbers the
/// towns anew) and the status, output and inputs as the town
/// machines' parts (<see cref="TownMachineSave"/>). The original ignores them (keys are read by name).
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
    /// The keys naming the outpost a player's rock is worked from by its handle's container and container serial: the town numbers are given anew at
    /// a load, without the numbers of the outposts removed since.
    /// </summary>
    const string OutpostSuffix = " outpost", OutpostSerialSuffix = " outpost serial";

    /// <summary>
    /// Writes the rocks' machines over the camera record's entries (the old ones removed first). A clan's claim is not written: it is kept in the
    /// clans' sidecar (<see cref="WriteClan"/>), where the original would load it unclaimed or as the player's.
    /// </summary>
    public static void Write(FcsRecord camera, World world, ProductionSystem production) => Write(camera, world, production, null);

    /// <summary>
    /// As <see cref="Write(FcsRecord, World, ProductionSystem)"/>, with the handles the outposts were written with, by town number
    /// (<see cref="BuildingSave.Write"/>).
    /// </summary>
    internal static void Write(FcsRecord camera, World world, ProductionSystem production, IReadOnlyDictionary<int, Hand>? outposts)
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
            if (outposts is not null && outposts.TryGetValue(town, out var hand))
            {
                camera.Ints[key + OutpostSuffix] = hand.C;
                camera.Ints[key + OutpostSerialSuffix] = hand.Cs;
            }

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
            (keys, i) => OutpostOf(keys, i, world));

    /// <summary>
    /// The number of the outpost entry <paramref name="i"/> is worked from, 0 none: the one with the saved container and serial, or the saved
    /// number in a save without them.
    /// </summary>
    static int OutpostOf(FcsRecord keys, int i, World world)
    {
        if (!keys.Ints.TryGetValue(Key(i) + OutpostSuffix, out int container)) return keys.Ints.GetValueOrDefault(Key(i) + " town");

        int serial = keys.Ints.GetValueOrDefault(Key(i) + OutpostSerialSuffix);
        foreach (var town in world.Buildings.Towns)
            if (town.SaveHandle is { } saved && saved.C == container && saved.Cs == serial) return town.Number;
        return 0;
    }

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
