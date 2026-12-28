using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The squad's town as the original's AI asks it (<c>FUN_140269cd0</c>, <b>Verified</b>; docs/game/ai-tasks.md "Town goals", 53 / 130): the town the
/// travel rows walk to, the town states 32 <c>hasDestinationTown</c>, 36 and 94 <c>atDestinationTown</c> test and the town 36 Patrolling town strolls
/// round. Pure reads of the board, the platoon and the population (any thread).
/// </summary>
internal static class SquadTown
{
    /// <summary>
    /// <c>FUN_140269cd0</c>: the override package's mission town, set or not (a contract or a campaign's phase package, the running package while
    /// it runs, <see cref="RunningTown"/>); else the campaign's target when it is a town or nest; else, with a running package, that package's
    /// mission town, set or not; only with no running package and <paramref name="homeFallback"/> the squad's home town (<see cref="Home"/>); else
    /// none. States 36 and 94 and the travel task ask with the fallback, state 32 without.
    /// </summary>
    public static CampaignTown Of(World world, Squad squad, Blackboard board, bool homeFallback)
    {
        if (board.Contract is not null) return RunningTown(world, squad, board);
        if (CampaignTarget(world, squad) is { IsNone: false } target) return target;
        if (board.Current is not null) return RunningTown(world, squad, board);

        return homeFallback ? Home(world, squad, board) : CampaignTown.None;
    }

    /// <summary>
    /// The running package's mission town (the blackboard's current package <c>+0x48</c>, its hand <c>+0x8</c>), the hand the carried-body cage
    /// desire tests (<c>FUN_1405a0f10</c>, <b>Verified</b>): none without a running package or with its hand unset.
    /// </summary>
    public static CampaignTown MissionTown(World world, Squad squad, Blackboard board) =>
        board.Contract is null && board.Current is null ? CampaignTown.None : RunningTown(world, squad, board);

    /// <summary>
    /// States 36 and 94 <c>atDestinationTown</c> (<c>FUN_140507610</c>, <b>Verified</b>): the squad's town with the home fallback is the character's
    /// status town (<see cref="CharacterCold.StatusTown"/>, worked out from where it stands for one that holds none, as the status pass does on
    /// entering a town); no town: false (the evaluator then asks AI slot 11, the reach test of the row's own target, and the rows that need these
    /// states, 39, 192, 36, 53 and 130, carry none); no status town: false.
    /// </summary>
    public static bool Reached(World world, PopulationData data, int slot, Squad squad, Blackboard board)
    {
        var town = Of(world, squad, board, homeFallback: true);
        if (town.IsNone || world.Characters.Cold(slot) is not { } cold) return false;

        var status = AiSystem.HeldStatusTown(data, world, cold, world.Characters.Previous[slot].Position);
        return status == town;
    }

    /// <summary>
    /// The blackboard's target town (<c>+0xf0</c>, <see cref="Blackboard.Destination"/> while a base defence runs, a contract's or a campaign's; a
    /// contract's start sets or clears it, <c>FUN_14028a170</c>), which the finders of 131, 232 and 243 search before the character's own town: none
    /// for the other classes, whose destination is their mission town, and for an outpost that no longer stands. The one way to read it; never test
    /// <see cref="Blackboard.Destination"/> inline for it.
    /// </summary>
    public static CampaignTown Target(World world, Blackboard? board) =>
        board is { CurrentClass: PackageClass.Contract or PackageClass.CampaignDefend } && Stands(world, board.Destination)
            ? board.Destination
            : CampaignTown.None;

    /// <summary>
    /// Whether <paramref name="town"/> names a placed town or a player outpost that still stands.
    /// </summary>
    public static bool Stands(World world, CampaignTown town) =>
        town.Site >= 0 || town.PlayerTown > 0 && world.Buildings.FindTown(town.PlayerTown) is not null;

    /// <summary>
    /// The target of the campaign the squad's platoon marches in (the war manager's answer, a town or a nest); none outside one.
    /// </summary>
    static CampaignTown CampaignTarget(World world, Squad squad)
    {
        if (squad.PlatoonId < 0 || squad.Pinned || squad.Wild) return CampaignTown.None;

        return world.Platoons.Find(squad.PlatoonId)?.Campaign?.Target ?? CampaignTown.None;
    }

    /// <summary>
    /// The running package's mission town (its hand <c>+0x8</c>) as its class's start (vtable <c>+0x30</c>, <b>Verified</b> per class) leaves it:
    /// the trader's drawn town and the refugee's (<see cref="Blackboard.Destination"/>); the passing assault's and the occupation's the town their
    /// leader stands in, else the home town the base start they run first set (<c>FUN_1402900c0</c>, <c>FUN_140288fe0</c>); the shipping's
    /// and the cannibal retreat's town (<see cref="Blackboard.MissionTown"/>, the retreat's else the home town); none for the patrols, whose start
    /// (<c>FUN_140287060</c>) only stamps its hour; the bar classes' bar town (<see cref="BarTown"/>); the war packages' campaign target (<c>FUN_14028fc80</c>, the campaign's vfunc 0xa0; with no campaign the home town); the contracts'
    /// as <see cref="ContractHand"/>; for every other class the base start (<c>FUN_1402856c0</c>) makes it the home town.
    /// </summary>
    static CampaignTown RunningTown(World world, Squad squad, Blackboard board) => board.CurrentClass switch
    {
        PackageClass.WanderingTrader or PackageClass.Refugee => board.Destination,
        PackageClass.PassingAssault or PackageClass.OccupyTown => board.Destination.IsNone ? Home(world, squad, board) : board.Destination,
        PackageClass.SlaverShipping => board.MissionTown >= 0 ? CampaignTown.OfSite(board.MissionTown) : CampaignTown.None,
        PackageClass.CannibalRetreat => board.Destination.IsNone ? Home(world, squad, board) : board.Destination,
        PackageClass.Patrol or PackageClass.PatrolRunning => CampaignTown.None,
        PackageClass.WarBase or PackageClass.WarAssault or PackageClass.WarAssaultCannibal => WarTown(world, squad, board),
        PackageClass.Contract or PackageClass.CampaignDefend => ContractHand(world, squad, board),
        PackageClass.Bar or PackageClass.BarOutdoors or PackageClass.CannibalsAtHome => BarTown(world, squad, board),
        _ => Home(world, squad, board),
    };

    /// <summary>
    /// The town a bar package uses, its mission town and the town of its table (<c>FUN_1402916b0</c>, <b>Verified</b>: leader's status town via
    /// platoon vfunc <c>0x70</c> and character status <c>+0x88</c>, else home town, else the nearest town not hostile to it, written into the
    /// package at its start): the squad's home town (<see cref="Home"/>, a nest included), so a nest's Bandit Raiders that stopped in a foreign bar
    /// town patrol back to their nest (#2213); else the placed town its start found (<see cref="StartBarTown"/>, #3583), which a nest, an outpost or
    /// another town on the way does not replace; else the outpost or nest the squad stands in (<see cref="Blackboard.InTown"/>), so a homeless
    /// caravan stopped there patrols there instead of standing idle (#3156). Table lookup reads <see cref="CampaignTown.Site"/> and skips outposts
    /// and nests.
    /// </summary>
    internal static CampaignTown BarTown(World world, Squad squad, Blackboard board)
    {
        var home = Home(world, squad, board);
        if (!home.IsNone) return home;

        return board.MissionTown >= 0 ? CampaignTown.OfSite(board.MissionTown) : board.InTown;
    }

    /// <summary>
    /// The mission town a homeless squad's bar package keeps from its start (<c>FUN_1402932d0</c> writes the town of <c>FUN_1402916b0</c>,
    /// <b>Verified</b>): the placed town it stands in, else the nearest TOWN (type 2) of a faction not hostile to the squad's, else the nearest
    /// type 0. -1: none of them, a squad in an outpost or a nest (which no site names), or one with a home (<see cref="BarTown"/> reads that
    /// itself). For a squad that comes back the town its platoon held (<see cref="Blackboard.HeldMission"/>) goes over that, as the original's load
    /// puts the saved hand over the start's (<c>FUN_140272c20</c>, <c>FUN_140269790</c>, <b>Verified</b>). A save from before Meitou wrote it names
    /// none: the squad then does not stay in a nest it may only have been passing (engine choice).
    /// </summary>
    internal static int StartBarTown(World world, PopulationData data, Squad squad, Blackboard board, Vector3 at)
    {
        if (!Home(world, squad, board).IsNone) return -1;
        if (board.HeldMission is { Site: >= 0 } held) return held.Site;

        bool passing = board.HeldMission is { IsNone: true } && board.InTown.Nest > 0;
        if (!board.InTown.IsNone && !passing) return board.InTown.Site;

        var here = new Vector2(at.X, at.Z);
        int town = SlaveShipping.NearestTown(data, here, squad.Faction, TownType.Town);
        return town >= 0 ? town : SlaveShipping.NearestTown(data, here, squad.Faction, TownType.Nest);
    }

    /// <summary>
    /// A war package's mission town: with a campaign its target (none when that is not a town or nest), else the home town.
    /// </summary>
    static CampaignTown WarTown(World world, Squad squad, Blackboard board)
    {
        if (squad.PlatoonId >= 0 && world.Platoons.Find(squad.PlatoonId)?.Campaign is { } campaign) return campaign.Target;

        return Home(world, squad, board);
    }

    /// <summary>
    /// A contract's mission town: the one its start or its save set (<see cref="Blackboard.ContractTown"/>; <c>Contract_HiredAlly</c> 12,
    /// <c>Contract_DefendPlayerBase</c> 15 and <c>Campaign_DefendPlayerBase</c> 31 the player's town nearest the squad, none without one); else for
    /// the classes on the base start (<c>Contract_UntilExSlave</c> 13, <c>Contract_UntilOutOfDanger</c> 14, <c>Contract_Timed</c> 33 and the plain
    /// package an override builds as it, vtable <c>+0x30</c> <c>FUN_1402856c0</c>, <b>Verified</b>) the home town.
    /// </summary>
    static CampaignTown ContractHand(World world, Squad squad, Blackboard board)
    {
        if (!board.ContractTown.IsNone) return board.ContractTown;

        return board.Current?.Signal is 12 or 15 or 31 ? CampaignTown.None : Home(world, squad, board);
    }

    /// <summary>
    /// The platoon's Ownerships home town (<c>+0x30</c>): the squad's site or outpost (<see cref="Blackboard.HomeTown"/>), else the nest a nest squad
    /// was made for (its save's <c>hometown</c> is the nest, <b>Observed</b>); none without either. A squad the AI does not run has no board (null):
    /// its own <see cref="Squad.Town"/>, which a board starts with. Crimes, trespass, relations and the sale of stolen goods ask
    /// <see cref="OwnedHome"/>, which knows a roaming squad's home too.
    /// </summary>
    public static CampaignTown Home(World world, Squad squad, Blackboard? board)
    {
        if (board?.HomeTown is { IsNone: false } home) return home;
        if (board is null && squad.Town >= 0) return CampaignTown.OfSite(squad.Town);

        int nest = world.SystemOf<PopulationSystem>()?.NestSiteOf(squad.Id) ?? -1;
        return nest >= 0 ? CampaignTown.OfNest(nest) : CampaignTown.None;
    }

    /// <summary>
    /// The one way for the rules about a character's own town to read its squad's home town (Ownerships <c>+0x30</c>); never compare
    /// <see cref="Squad.Town"/> with a site: <see cref="Home"/>, else the town a squad that roams out from one was given as home
    /// (<c>FUN_1408f8060</c> to <c>FUN_1407ec8d0</c>, <b>Verified</b>; <see cref="PopulationSystem.KeptHomeTown"/>). None without one; null when its
    /// home is a nest the population does not name, which is no town a rule can compare. Pure: safe in parallel phases.
    /// </summary>
    public static CampaignTown? OwnedHome(World world, Squad squad)
    {
        var home = Home(world, squad, squad.Ai);
        return home.IsNone && world.SystemOf<PopulationSystem>() is { } population ? population.KeptHomeTown(squad.Id) : home;
    }
}
