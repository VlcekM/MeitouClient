using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The town a squad's blackboard has it in and the game hour it came in (<see cref="Blackboard.InTown"/>, <see cref="Blackboard.InTownSince"/>; the
/// original's Blackboard <c>+0x138</c> and <c>+0x140</c>), on its PLATOON record as the handle <c>currenttown</c> (the null handle for none; a
/// nest's type-85 handle in one) and the float <c>towntime</c>: written by <c>FUN_14026c2d0</c> and read by <c>FUN_140272c20</c> (<b>Verified</b>,
/// docs/formats/save.md "Platoon blackboard"). A clan's outpost, which has no handle, is written as the null handle with its instance id beside it
/// (<see cref="ClanOutpostKeys"/>). Beside them the running bar package's <c>mission town</c> (<c>FUN_140269640</c> / <c>FUN_140269790</c>,
/// <b>Verified</b>), so a homeless caravan saved on its way goes on to its town (<see cref="Blackboard.HeldMission"/>).
/// </summary>
public sealed record CurrentTownSave(Hand Town, double Since)
{
    /// <summary>
    /// The keys: the town's handle prefix and the arrival hour.
    /// </summary>
    const string TownKey = "currenttown", SinceKey = "towntime";

    /// <summary>
    /// The instance id of the clan outpost the squad is in, written beside the null handle (<see cref="ClanOutpostKeys"/>); null for none.
    /// </summary>
    internal string? Outpost { get; init; }

    /// <summary>
    /// The running package's <c>mission town</c> as the save names it (the null handle for none); null while a contract runs, whose own it is
    /// (<see cref="AiSave"/>).
    /// </summary>
    internal Hand? Mission { get; init; }

    /// <summary>
    /// The package that ran (<c>currentPackage</c>), whose <see cref="Mission"/> it is; null for none.
    /// </summary>
    internal string? Package { get; init; }

    /// <summary>
    /// What the record holds; null when it holds neither key.
    /// </summary>
    public static CurrentTownSave? Read(FcsRecord platoon)
    {
        if (!platoon.Ints.ContainsKey(TownKey + "I") && !platoon.Floats.ContainsKey(SinceKey)) return null;

        return new CurrentTownSave(Hand.Read(platoon, TownKey), platoon.Floats.GetValueOrDefault(SinceKey))
        {
            Outpost = ClanOutpostKeys.Read(platoon, TownKey),
            Mission = platoon.Strings.GetValueOrDefault(AiSave.ContractKey) is { Length: > 0 } ? null : Hand.Read(platoon, AiSave.MissionTownKey),
            Package = platoon.Strings.GetValueOrDefault("currentPackage") is { Length: > 0 } package ? package : null,
        };
    }

    /// <summary>
    /// Writes the arrival hour <paramref name="since"/> and the town the squad is in, by <paramref name="townHand"/> (a town's save handle). A nest's
    /// handle is written once the nests are (<see cref="WriteNest"/>); a town with no save handle keeps the handle the record holds; no town over a
    /// null handle keeps it as it was read (its other parts are stale values).
    /// </summary>
    public static void Write(FcsRecord platoon, CampaignTown town, double since, Func<CampaignTown, Hand> townHand) =>
        Write(platoon, town, since, townHand, null);

    /// <summary>
    /// Writes as the overload above; with <paramref name="townOutpost"/> (a clan outpost's instance id, null for any other town) a clan's outpost is
    /// written as the null handle with its instance id beside it, which is removed for any other town.
    /// </summary>
    internal static void Write(FcsRecord platoon, CampaignTown town, double since, Func<CampaignTown, Hand> townHand,
        Func<CampaignTown, string?>? townOutpost)
    {
        platoon.Floats[SinceKey] = (float)since;
        string? outpost = town.IsNone ? null : townOutpost?.Invoke(town);
        if (townOutpost is not null) ClanOutpostKeys.Write(platoon, TownKey, outpost);
        if (town.Nest > 0) return;

        var hand = town.IsNone ? Hand.Null : townHand(town);
        bool keep = hand.IsNull && outpost is null && (!town.IsNone || Hand.Read(platoon, TownKey).IsNull);
        if (!keep) hand.Write(platoon, TownKey);
    }

    /// <summary>
    /// Writes the handle of the nest a squad is in (<see cref="Write"/>): the nest's state's <c>hand</c>, the null handle for a nest the save does
    /// not hold.
    /// </summary>
    public static void WriteNest(FcsRecord platoon, Hand nest) => nest.Write(platoon, TownKey);

    /// <summary>
    /// Puts the saved town and hour on a squad's new blackboard, as the original's load (<see cref="Applied"/>).
    /// </summary>
    public void Apply(Blackboard board, Func<Hand, CampaignTown> townOf) => (board.InTown, board.InTownSince) = Applied(board.InTown, townOf);

    /// <summary>
    /// Puts the saved town and hour on a squad's new blackboard, a clan outpost of <paramref name="world"/> too (as <c>Applied</c> with a world).
    /// </summary>
    internal void Apply(Blackboard board, Func<Hand, CampaignTown> townOf, World world) =>
        (board.InTown, board.InTownSince) = Applied(board.InTown, townOf, world);

    /// <summary>
    /// The town and hour a squad has after the load: no town for the null handle (the next in-town step then stamps the hour and says ENTER_TOWN, as
    /// <c>FUN_1402688d0</c> does), the town or nest <paramref name="townOf"/> finds (<c>FUN_1409f9100</c> resolves a town's and a nest's handle), else
    /// (a town the world does not hold) <paramref name="started"/>, the one the squad was started in.
    /// </summary>
    public (CampaignTown Town, double Since) Applied(CampaignTown started, Func<Hand, CampaignTown> townOf) => Applied(started, townOf, null);

    /// <summary>
    /// As the overload above; with <paramref name="world"/>, a null handle with <see cref="Outpost"/> beside it is that clan outpost of the world
    /// (<paramref name="started"/> when the world no longer holds it).
    /// </summary>
    internal (CampaignTown Town, double Since) Applied(CampaignTown started, Func<Hand, CampaignTown> townOf, World? world)
    {
        string? outpost = world is null ? null : Outpost;
        if (Town.IsNull && outpost is null) return (CampaignTown.None, Since);

        var town = Town.IsNull ? ClanOutpostKeys.TownOf(world!, CampaignTown.None, outpost) : townOf(Town);
        return (town.IsNone ? started : town, Since);
    }

    /// <summary>
    /// Hashes the saved town and hour while the AI has not applied them yet; the outpost only when set, so worlds without one hash as before.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x54776E53);   // "TwnS"
        h.Add(Town.Type);
        h.Add(Town.C);
        h.Add(Town.Cs);
        h.Add(Since);
        if (Outpost is not null) h.Add(Rng.StableHash(Outpost));
        if (Mission is { IsNull: false } mission)
        {
            h.Add(mission.C);
            h.Add(mission.Cs);
        }
    }

    /// <summary>
    /// The town or nest a saved <c>currenttown</c> names (<c>FUN_1409f9100</c>: a type-13 or type-85 handle resolves through the handle table):
    /// a placed or player town (<see cref="WarSave.Town"/>), else the nest site the population holds the handle for; none when it names neither.
    /// </summary>
    internal static CampaignTown TownOf(World world, SavedPopulation saved, Hand h)
    {
        if (h.Type != (int)FcsRecordType.Nest) return WarSave.Town(world, saved, h);

        int site = world.SystemOf<PopulationSystem>()?.NestSiteOf(h) ?? -1;
        return site >= 0 ? CampaignTown.OfNest(site) : CampaignTown.None;
    }
}
