using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The package classes with rules of their own beyond the patrol, bar and retreat (docs/game/ai.md "Package classes", decoded from their vtables;
/// docs/simulation.md "AI", Package classes): the wandering trader (16), the passing-by assault on a player town (29) and the occupation of it that
/// follows (30), the refugee (22), and the campaign's war classes (19, 20, 32) and defence (31). All run in the serial step.
/// </summary>
public sealed partial class AiSystem
{
    #region State

    /// <summary>
    /// The game hour each faction's last passing-by assault ended (the original's global map <c>DAT_14212dde0</c>, by faction, not saved): a squad of
    /// the faction may start one only while another of its squads assaults, or once its own wait has passed since then.
    /// </summary>
    readonly SortedDictionary<int, double> _assaultEnds = [];

    /// <summary>
    /// Dialogue events: a leader coming into a town, each occupier as the occupation starts (the editor's <c>EventTriggerEnum</c>).
    /// </summary>
    const int EnterTown = 49, TakenOverPlayerTown = 73;

    /// <summary>
    /// The faction assault clocks once there is one (worlds without a passing-by assault hash as before), the characters the engine goals hold while
    /// any, the code mods' faulted goals once one faulted, and the mods' held work slots while any.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var (faction, end) in _assaultEnds)
        {
            hasher.Add(faction);
            hasher.Add(end);
        }

        _duties?.Hash(ref hasher);
        _modWork?.Hash(ref hasher);
    }

    #endregion

    #region Towns

    /// <summary>
    /// Radius factors of the status town (<c>FUN_1405a51e0</c>, <b>Verified</b>): a town of the player's faction, keeping the town the character is
    /// in, entering one.
    /// </summary>
    internal const float PlayerTownReach = 1.25f, StayReach = 1.5f, EnterReach = 1;

    /// <summary>
    /// A nest's radius as a town (<c>Nest</c> vfunc <c>0x2a0</c>, <c>FUN_140926e90</c>, <b>Verified</b>: <c>DAT_141733c14</c>, whatever the TOWN
    /// record's own radius fields say; a nest marker's is 0).
    /// </summary>
    internal const float NestTownRadius = 625;

    /// <summary>
    /// Where the squad is: its leader's place, else its first living member's; null when nobody lives.
    /// </summary>
    static Vector3? LeaderPosition(World world, Squad squad)
    {
        var table = world.Characters;
        if (table.IsAlive(squad.Leader)) return table.Previous[squad.Leader.Slot].Position;
        foreach (var m in squad.Members)
            if (table.IsAlive(m)) return table.Previous[m.Slot].Position;
        return null;
    }

    /// <summary>
    /// Where the squad stands for the town it is in: <see cref="LeaderPosition"/>, else, for a squad made this tick (its members are in the next
    /// state only), its leader's or first member's place there, so its board has the town and arrival hour before its first package choice.
    /// </summary>
    static Vector3? TownPosition(World world, Squad squad)
    {
        if (LeaderPosition(world, squad) is { } at) return at;

        var table = world.Characters;
        if (table.TryResolveNext(squad.Leader, out int lead)) return table.Next[lead].Position;

        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int s)) return table.Next[s].Position;

        return null;
    }

    /// <summary>
    /// The town a point is in (the original's <c>FUN_1402688d0</c>: the nearest town of any kind but a nest marker, when the point is within its
    /// radius, <c>FUN_140926d50</c>): placed towns by <see cref="TownData.Radius"/>, the player's by <see cref="Construction.PlayerTown.Radius"/>.
    /// </summary>
    internal CampaignTown CurrentTown(World world, Vector3 p) => TownAt(data, world, p);

    /// <summary>
    /// <see cref="CurrentTown"/> for any system that has the population data.
    /// </summary>
    internal static CampaignTown TownAt(PopulationData data, World world, Vector3 p)
    {
        var at = Flat(p);
        return NearestTown(data, world, at) is { } best && Vector2.DistanceSquared(at, best.Centre) <= best.Radius * best.Radius
            ? best.Town
            : CampaignTown.None;
    }

    /// <summary>
    /// The town whose centre is nearest <paramref name="at"/>, however far: a placed one but a nest or its marker, or a player's; null when the world
    /// has none.
    /// </summary>
    static PlacedTown? NearestTown(PopulationData data, World world, Vector2 at)
    {
        var placed = NearestSite(data, at, -1);
        if (NearestPlayerTown(world, at) is not { } built) return placed;

        return placed is { } site && Vector2.DistanceSquared(at, site.Centre) <= Vector2.DistanceSquared(at, built.Centre) ? site : built;
    }

    /// <summary>
    /// A character's status town as its next status update would write it: <see cref="StatusTownAt"/> from where it stands now and the town it
    /// holds (<see cref="CharacterCold.StatusTown"/>, a spotting pass old). The one way to read it with town data in hand (callers without town
    /// data in hand use <see cref="Crime.CrimeSystem.StandingTown(World, int)"/>); never pass <c>Next[slot].Position</c> and <c>cold.StatusTown</c>
    /// to <see cref="StatusTownAt"/> directly.
    /// </summary>
    internal static CampaignTown StatusTownNow(PopulationData data, World world, int slot, CharacterCold cold) =>
        StatusTownAt(data, world, world.Characters.Next[slot].Position, cold.StatusTown);

    /// <summary>
    /// The status town a character holds (<see cref="CharacterCold.StatusTown"/>, written on the spotting pass, none in no town) or, while none was
    /// written yet (made or loaded since the last pass, <see cref="CharacterCold.StatusTownWritten"/>), the one at <paramref name="at"/> (<see cref="StatusTownAt"/> with no current town). The one way to read the held
    /// town with that fallback; never test <c>StatusTown.IsNone</c> and call <see cref="StatusTownAt"/> inline.
    /// </summary>
    internal static CampaignTown HeldStatusTown(PopulationData data, World world, CharacterCold cold, Vector3 at) =>
        cold.StatusTownWritten ? cold.StatusTown : StatusTownAt(data, world, at, CampaignTown.None);

    /// <summary>
    /// The status town of the character in <paramref name="slot"/> (<see cref="HeldStatusTown(PopulationData, World, CharacterCold, Vector3)"/> from
    /// where it stands): the original's current town of a character (<c>getCurrentTownLocation</c>, Character vfunc 0x78), which its town goals read;
    /// not the town whose radius its position is in (<see cref="TownAt(PopulationData, World, Vector3)"/>).
    /// </summary>
    internal static CampaignTown HeldStatusTown(PopulationData data, World world, int slot) =>
        HeldStatusTown(data, world, world.Characters.Cold(slot)!, world.Characters.Next[slot].Position);

    /// <summary>
    /// The character's status town (the original's status <c>+0x88</c>, written by <c>FUN_1405a51e0</c> before each status update,
    /// docs/game/carry-loot.md "The status town"), from its position and its <paramref name="current"/> one: the nearest placed town of the player's
    /// faction within 1.25 x its radius; else the current town within 1.5 x its radius (or within 300 of its nearest gate's waypoint,
    /// <see cref="TownExit.NearGate"/>), or, with none, the nearest placed town within its radius (or its gate's reach); else the nearest player
    /// town within the same reach (player towns stand in the original's first town list with the placed ones); else the nearest nest of the list's
    /// second list (<c>FUN_140927ad0</c>, <see cref="PopulationSystem.PlacedNests"/>) within the same reach of its radius
    /// (<see cref="NestTownRadius"/>); else the town of the building it stands in (<see cref="BuildingTownAt"/>), so a character in an outpost's house
    /// past the outpost's radius is in the outpost. A nest held as the current town is kept like any other.
    /// </summary>
    internal static CampaignTown StatusTownAt(PopulationData data, World world, Vector3 p, CampaignTown current)
    {
        var at = Flat(p);
        int player = data.PlayerFactionOf(world);
        if (NearestSite(data, at, player, world) is { } own && Reaches(at, own, PlayerTownReach)) return own.Town;

        float reach = current.IsNone ? EnterReach : StayReach;
        var regions = world.SystemOf<AiSystem>()?.GateRegions;
        var held = current.IsNone ? NearestSite(data, at, -1) : TownPlace(data, world, current);
        if (held is { } town && (Reaches(at, town, reach) || TownExit.NearGate(world, data, regions, town.Town, p))) return town.Town;
        if (NearestPlayerTown(world, at) is { } built && (Reaches(at, built, reach) || TownExit.NearGate(world, data, regions, built.Town, p)))
            return built.Town;

        return NearestNest(world, at) is { } nest && Reaches(at, nest, reach) ? nest.Town : BuildingTownAt(data, world, p);
    }

    /// <summary>
    /// The town of the building whose room holds <paramref name="p"/> (<c>FUN_1400f6c20</c>, <b>Verified</b>): a player building's own
    /// (<see cref="Construction.TownLookup.TownOf"/>), a level building's (<see cref="Locks.FixtureRegistry.LevelTownOf"/>), else the nearest town,
    /// however far; none outdoors and for a building of no town.
    /// </summary>
    static CampaignTown BuildingTownAt(PopulationData data, World world, Vector3 p)
    {
        int room = world.Sight.PlaceAt(p);
        if (room < 0) return CampaignTown.None;

        string building = world.Sight.PlaceKey(room);
        if (world.Buildings.Find(building) is { } site)
        {
            if (site.InNoTown) return CampaignTown.None;
            if (Construction.TownLookup.TownOf(world, site) is { IsNone: false } own) return own;
        }

        if (world.Fixtures.LevelTownOf(building) is { IsNone: false } placed) return placed;

        return NearestTown(data, world, Flat(p))?.Town ?? CampaignTown.None;
    }

    /// <summary>
    /// A campaign town with the centre and radius it is placed at.
    /// </summary>
    readonly record struct PlacedTown(CampaignTown Town, Vector2 Centre, float Radius);

    /// <summary>
    /// Whether <paramref name="at"/> is within <paramref name="factor"/> times the town's radius of its centre.
    /// </summary>
    static bool Reaches(Vector2 at, PlacedTown town, float factor)
    {
        float r = town.Radius * factor;
        return Vector2.DistanceSquared(at, town.Centre) < r * r;
    }

    /// <summary>
    /// The nearest placed town but a nest marker (of <paramref name="faction"/> when it is 0 or more; with a <paramref name="world"/>, of any faction
    /// a human plays as well, <see cref="PopulationData.IsPlayerFaction"/>).
    /// </summary>
    static PlacedTown? NearestSite(PopulationData data, Vector2 at, int faction, World? world = null)
    {
        if (faction < 0)
        {
            int pos = data.TownIndex.Nearest(at).Position;
            if (pos < 0) return null;

            var site = data.Sites[pos];
            return new PlacedTown(CampaignTown.OfSite(site.Index), Flat(site.Position), site.Town.Radius);
        }

        // A human side's search looks only at the towns it owns (the same towns in the same order as the full scan below).
        if (world is not null) return NearestOf(data, at, data.PlacedSitesOwnedBy(world, faction));

        PlacedTown? best = null;
        float bestD = float.MaxValue;
        var sites = data.Sites;
        for (int i = 0; i < sites.Count; i++)   // indexed: the shoppers' think asks this in the parallel step
        {
            var site = sites[i];
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;
            if (!OwnedBy(data, world, data.FactionOfSite(site.Index), faction)) continue;

            Nearer(site, at, ref best, ref bestD);
        }

        return best;
    }

    /// <summary>
    /// The nearest town but a nest marker among the <see cref="PopulationData.Sites"/> at <paramref name="positions"/> (ascending; the first of
    /// two equally near wins).
    /// </summary>
    static PlacedTown? NearestOf(PopulationData data, Vector2 at, int[] positions)
    {
        PlacedTown? best = null;
        float bestD = float.MaxValue;
        foreach (int i in positions)
        {
            var site = data.Sites[i];
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;

            Nearer(site, at, ref best, ref bestD);
        }

        return best;
    }

    /// <summary>
    /// Takes <paramref name="site"/> as the nearest to <paramref name="at"/> when it is strictly nearer than <paramref name="best"/>.
    /// </summary>
    static void Nearer(TownSite site, Vector2 at, ref PlacedTown? best, ref float bestD)
    {
        float d = Vector2.DistanceSquared(at, Flat(site.Position));
        if (d < bestD) (best, bestD) = (new PlacedTown(CampaignTown.OfSite(site.Index), Flat(site.Position), site.Town.Radius), d);
    }

    /// <summary>
    /// Whether a town's <paramref name="owner"/> is <paramref name="faction"/>, or (with a <paramref name="world"/>) a faction a human plays.
    /// </summary>
    static bool OwnedBy(PopulationData data, World? world, int owner, int faction) => data.OwnedBy(world, owner, faction);

    /// <summary>
    /// The nest standing nearest <paramref name="at"/> (<see cref="PopulationSystem.PlacedNests"/>); null when none stands, or without a
    /// population.
    /// </summary>
    static PlacedTown? NearestNest(World world, Vector2 at)
    {
        if (world.SystemOf<PopulationSystem>() is not { } population) return null;

        PlacedTown? best = null;
        float bestD = float.MaxValue;
        var nests = population.PlacedNests;
        for (int i = 0; i < nests.Length; i++)
        {
            float d = Vector2.DistanceSquared(at, nests[i].Centre);
            if (d < bestD) (best, bestD) = (new PlacedTown(CampaignTown.OfNest(nests[i].Site), nests[i].Centre, NestTownRadius), d);
        }

        return best;
    }

    /// <summary>
    /// The player town whose centre is nearest <paramref name="at"/> (optionally restricted to towns owned by <paramref name="owner"/>); null when
    /// none matches.
    /// </summary>
    static PlacedTown? NearestPlayerTown(World world, Vector2 at, int? owner = null)
    {
        PlacedTown? best = null;
        float bestD = float.MaxValue;
        var towns = world.Buildings.Towns;
        for (int i = 0; i < towns.Count; i++)
        {
            var town = towns[i];
            if (owner is { } faction && town.Owner != faction) continue;
            float d = Vector2.DistanceSquared(at, Flat(town.Position));
            if (d < bestD) (best, bestD) = (new PlacedTown(CampaignTown.OfPlayer(town.Number), Flat(town.Position), town.Radius), d);
        }

        return best;
    }

    /// <summary>
    /// The centre (X/Z) of campaign town <paramref name="t"/>, and its radius; null when it is not (or no longer) there.
    /// </summary>
    internal static (Vector2 Centre, float Radius)? TownCircle(PopulationData data, World world, CampaignTown t) =>
        TownPlace(data, world, t) is { } place ? (place.Centre, place.Radius) : null;

    /// <summary>
    /// Where campaign town <paramref name="t"/> stands: a town site's position and radius, a nest's decided centre and
    /// <see cref="NestTownRadius"/>, or a player town's; null when it is not (or no longer) there.
    /// </summary>
    static PlacedTown? TownPlace(PopulationData data, World world, CampaignTown t)
    {
        if (t.Nest > 0)
        {
            return world.SystemOf<PopulationSystem>()?.WildCentreOf(t.Nest - 1) is { } centre ? new PlacedTown(t, centre, NestTownRadius) : null;
        }

        if (t.Site >= 0)
        {
            if (t.Site >= data.Sites.Count) return null;

            var site = data.Sites[t.Site];
            return new PlacedTown(t, Flat(site.Position), site.Town.Radius);
        }

        return world.Buildings.FindTown(t.PlayerTown) is { } built ? new PlacedTown(t, Flat(built.Position), built.Radius) : null;
    }

    /// <summary>
    /// The centre of the running package's mission town (X/Z); null without one or when that player town is gone.
    /// </summary>
    Vector2? DestinationCentre(World world, Blackboard board)
    {
        // A refugee on its way to a squad walks to that squad's leader.
        if (board.RefugeeTarget >= 0 && world.Squads.Find(board.RefugeeTarget) is { } other && LeaderPosition(world, other) is { } there)
            return Flat(there);

        var t = board.Destination;
        if (t.Site >= 0) return Flat(data.Sites[t.Site].Position);
        return t.PlayerTown > 0 && world.Buildings.FindTown(t.PlayerTown) is { } town ? Flat(town.Position) : null;
    }

    /// <summary>
    /// The radius of the running package's mission town: its site's size radius times the town's multiplier, else the player town's radius; 0
    /// without one.
    /// </summary>
    float DestinationRadius(World world, Blackboard board) =>
        board.Destination.Site >= 0
            ? data.Sites[board.Destination.Site].Town.SizeRadius * data.Sites[board.Destination.Site].Town.TownRadiusMult
            : world.Buildings.FindTown(board.Destination.PlayerTown)?.Radius ?? 0;

    /// <summary>
    /// The squad's package target, a town, a character or a platoon (<c>FUN_140796120</c> over the platoon's <c>FUN_140269b60</c>, <b>Verified</b>):
    /// the running package's (vtable +0x8). A campaign platoon's war package (19, 20, 32; slot 1 <c>FUN_14028fb10</c>) aims at the mission target
    /// its start copied (<see cref="WarStart"/>): the lead platoon (<see cref="Blackboard.WarLead"/>), else the campaign's target as it was then
    /// (<see cref="Blackboard.ContractTown"/>). A broken refugee aims at its squad to join once it has one (its leader), else its mission town
    /// (<c>FUN_140288dc0</c>); any other package at its mission target (<c>FUN_1402859e0</c>: package +0x30), which a contract aimed at a town
    /// holds as its mission town (<see cref="Blackboard.AimMissionAtTown"/>). All none: no target. Platoon -1: not a platoon.
    /// </summary>
    internal (CampaignTown Town, CharacterId Character, int Platoon) PackageTarget(World world, Squad squad, Blackboard board)
    {
        if (MissionFormation.Runs(board, PlatoonOf(world, squad)))
            return board.WarLead >= 0 ? (CampaignTown.None, CharacterId.None, board.WarLead) : (board.ContractTown, CharacterId.None, -1);

        if (board.CurrentClass == PackageClass.Refugee)
        {
            return board.RefugeeBroken && world.Squads.Find(board.RefugeeTarget) is { } join
                ? (CampaignTown.None, join.Leader, -1)
                : (board.Destination, CharacterId.None, -1);
        }

        return board.MissionTarget.IsNone ? (board.ContractTown, CharacterId.None, -1) : (CampaignTown.None, board.MissionTarget, -1);
    }

    /// <summary>
    /// The town the squad is in, before the package choice (the original's Blackboard +0x138 and its arrival hour +0x140, <c>FUN_1402688d0</c>,
    /// <b>Verified</b>): its effective leader's status town when that leader is up and has one (so a nest counts, and a town is kept out to
    /// 1.5 x its radius), else the town whose radius holds the squad; coming into one, the leader fires ENTER_TOWN (49).
    /// </summary>
    void UpdateInTown(World world, Squad squad, Blackboard board)
    {
        if (InTownStep(world, squad, board.InTown, board.InTownSince) is not { } now) return;

        (board.InTown, board.InTownSince) = now;
        if (now.Town.Site >= 0 && !_townPlaces.Has(now.Town.Site)) FindPlacesOf(world, now.Town.Site);
    }

    /// <summary>
    /// The same step for a squad without a board (<see cref="Squad.StayTown"/>; a player's: the original's player platoon runs its blackboard's
    /// update too, <b>Observed</b> in saves).
    /// </summary>
    void UpdateStay(World world, Squad squad)
    {
        if (InTownStep(world, squad, squad.StayTown, squad.StaySince) is { } now) (squad.StayTown, squad.StaySince) = now;
    }

    /// <summary>
    /// The town step of <c>FUN_1402688d0</c> from the squad's <paramref name="town"/> and arrival hour <paramref name="since"/>: the town it is in
    /// now, with the hour stamped and ENTER_TOWN said on coming in from none; null when the squad has no one to stand anywhere.
    /// </summary>
    (CampaignTown Town, double Since)? InTownStep(World world, Squad squad, CampaignTown town, double since)
    {
        if (TownPosition(world, squad) is not { } at) return null;

        var now = LeaderStatusTown(world, squad) is { IsNone: false } status ? status : CurrentTown(world, at);
        if (!town.IsNone || now.IsNone) return (now, since);

        if (world.Characters.IsAlive(squad.Leader))
            world.Defer(new Dialogue.DialogueEvent(squad.Leader, CharacterId.None, EnterTown) { Tick = world.Tick + 1 });

        return (now, world.GameHours);
    }

    /// <summary>
    /// The status town of the squad's effective leader (<c>FUN_14079aea0</c>, <see cref="PopulationSystem.EffectiveLeader"/>) as its next status
    /// update writes it (<see cref="StatusTownAt"/>: the kept one is a spotting pass old, and none for a squad just made, whose patrol test
    /// would then read a town the board has no arrival hour for); none when it is down (vfunc <c>0x30</c>) or gone.
    /// </summary>
    CampaignTown LeaderStatusTown(World world, Squad squad)
    {
        var table = world.Characters;
        var lead = world.SystemOf<PopulationSystem>()?.EffectiveLeader(world, squad) ?? squad.Leader;
        if (!table.TryResolveNext(lead, out int s) || table.Cold(s) is not { } leader || CharacterFacts.Down(leader)) return CampaignTown.None;

        return StatusTownNow(data, world, s, leader);
    }

    #endregion

    #region Package steps

    /// <summary>
    /// The AI signals of <c>Contract_HiredAlly</c> (hired bodyguards) and <c>Contract_DefendPlayerBase</c> (the timed base defence).
    /// </summary>
    internal const int HiredAllySignal = 12, DefendBaseSignal = 15;

    /// <summary>
    /// The AI signals of <c>Contract_UntilExSlave</c> and <c>Contract_UntilOutOfDanger</c> (freed slaves that follow their rescuer).
    /// </summary>
    internal const int UntilExSlaveSignal = 13, UntilOutOfDangerSignal = 14;

    /// <summary>
    /// The AI signal of <c>Campaign_DefendPlayerBase</c>, the campaign's base defence (its start and mission are the timed defence's).
    /// </summary>
    internal const int CampaignDefendSignal = 31;

    /// <summary>
    /// The running package's update (the original's vtable +0x48, after the choice): the trader's arrival; under an assault or occupation the squad
    /// treats the town's faction as enemies (<see cref="Squad.War"/>; the original tags each one it sees with squad memory 4) and roams the town
    /// (engine choice: its wander centre). A <paramref name="campaign"/> squad's war targets are its campaign's (the population's loaded step).
    /// </summary>
    void StepPackage(World world, Squad squad, Blackboard board, bool campaign)
    {
        switch (board.CurrentClass)
        {
            case PackageClass.WanderingTrader:
                StepTrader(world, squad, board);
                break;
            case PackageClass.Refugee:
                StepRefugee(world, squad, board);
                break;
            case PackageClass.Contract:
                TagMissionTarget(world, squad, board);
                break;
            case PackageClass.PassingAssault:
            case PackageClass.OccupyTown:
                var war = board.AssaultEnemy >= 0 ? new WarTargets(board.AssaultEnemy, false, CampaignTown.None) : WarTargets.None;
                if (squad.War != war) squad.War = war;
                if (DestinationCentre(world, board) is { } centre)
                {
                    squad.HomeCentre = centre;
                    squad.HomeRadius = MathF.Max(DestinationRadius(world, board) * 0.5f, 40);
                }

                break;
            default:
                // Nobody else sets the war targets of a squad that is not a campaign's.
                if (!campaign && squad.War.IsSet) squad.War = WarTargets.None;
                break;
        }
    }

    /// <summary>
    /// The update of Contract_HiredAlly (12), Contract_UntilOutOfDanger (14) and Contract_DefendPlayerBase (15) (<c>FUN_1402910e0</c>,
    /// <c>FUN_140290f90</c>, <c>FUN_140291410</c>, <b>Verified</b>): the package's mission target, when it is a character, is tagged TEMP ALLY (3)
    /// in the squad's memory each update; the defend package's is its town, so it tags nobody, and without a town it runs its start again
    /// (<see cref="ContractStart"/>). The sensing hook (<see cref="AggroSystem"/> <c>SenseHooks</c>) tags the employer's faction as it is
    /// seen, separately.
    /// </summary>
    void TagMissionTarget(World world, Squad squad, Blackboard board)
    {
        if (board.Contract is not { Signal: HiredAllySignal or UntilOutOfDangerSignal or DefendBaseSignal } contract) return;

        if (contract.Signal == DefendBaseSignal && board.ContractTown.IsNone)
        {
            ContractStart(world, squad, board, contract);
            return;
        }

        if (Memory is null || board.MissionTarget.IsNone) return;
        Memory.Flag(world, squad.Id, board.MissionTarget, Dialogue.MemoryTag.TempAlly);
    }

    /// <summary>
    /// <c>Contract_UntilExSlave</c>'s finished test (<c>FUN_140288b20</c>, <b>Verified</b>): no member is a slave or an escaped one (slave states 1
    /// and 2) or in combat mode. It reads no hours.
    /// </summary>
    static bool SlavesAreFree(World world, Squad squad)
    {
        var table = world.Characters;
        var combat = world.SystemOf<Combat.CombatSystem>();
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (cold.SlaveState is 1 or 2 || combat?.IsInCombatMode(table, id, cold, melee: true, ranged: true) == true) return false;
        }

        return true;
    }

    /// <summary>
    /// <c>Contract_UntilOutOfDanger</c>'s finished test (<c>FUN_140289870</c>, <b>Verified</b>): not before the contract's hours have passed.
    /// Then, in a town of the player's faction, at once. In a town of any other faction only when that is an ally of the squad's. Last, no
    /// member may be in combat mode, sense an enemy or a threat to its allies, or, in a town, be a slave (slave state above 0) of the town's
    /// faction, or a kept slave (1) of nobody.
    /// </summary>
    bool OutOfDanger(World world, Squad squad, Blackboard board)
    {
        if (world.GameHours <= board.ContractEnd) return false;

        bool inTown = !board.InTown.IsNone;
        int owner = inTown ? board.InTown.Owner(world, data) : -1;
        if (inTown)
        {
            if (world.Players.IsPlayed(owner)) return true;

            var relations = data.Relations;
            if (!relations.Knows(owner) || !relations.Knows(squad.Faction) || !relations.IsAlly(owner, squad.Faction)) return false;
        }

        var table = world.Characters;
        var combat = world.SystemOf<Combat.CombatSystem>();
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (combat?.IsInCombatMode(table, id, cold, melee: true, ranged: true) == true) return false;
            if (CharacterFacts.Senses(world, slot) is { } senses && (senses.Enemies > 0 || senses.ThreatToAllies > 0)) return false;
            if (inTown && cold.SlaveState > 0 && (cold.SlaveOwner == owner || cold is { SlaveState: 1, SlaveOwner: < 0 })) return false;
        }

        return true;
    }

    /// <summary>
    /// The start of <c>Contract_HiredAlly</c> (<c>FUN_140289490</c>) and <c>Contract_DefendPlayerBase</c> (<c>FUN_14028a170</c>), <b>Verified</b>:
    /// the contract's mission town is the town of the player's faction nearest the squad's leader (X/Z, <c>FUN_140927f10</c>), none while the player
    /// has none (<see cref="Blackboard.ContractTown"/>). The bodyguard's clears the blackboard's target town and keeps its employer as the mission
    /// target; the base defender's makes the town both its target town (its goals travel there, 130, and patrol it, 36) and its mission
    /// (<see cref="Blackboard.AimMissionAtTown"/>).
    /// </summary>
    void ContractStart(World world, Squad squad, Blackboard board, AiPackage package)
    {
        var at = LeaderPosition(world, squad) ?? squad.Position;
        board.ContractTown = NearestPlayerTown(world, Flat(at), EmployerFaction(world, board))?.Town ?? CampaignTown.None;
        if (package.Signal != DefendBaseSignal) return;

        board.Destination = board.ContractTown;
        board.AimMissionAtTown();
    }

    /// <summary>
    /// The faction of <paramref name="board"/>'s <see cref="Blackboard.MissionEmployer"/> when set; -1 when an employer was recorded but no longer
    /// resolves (so callers do not fall back to another faction's town), or null when no employer was recorded.
    /// </summary>
    static int? EmployerFaction(World world, Blackboard board) =>
        board.MissionEmployer.IsNone
            ? null
            : world.Characters.TryResolveNext(board.MissionEmployer, out int slot) && world.Characters.Cold(slot) is { } employer
                ? employer.Faction
                : -1;

    #endregion

    #region Patrol

    /// <summary>
    /// The game hours a squad stays in a town before its patrol package may start there (<c>DAT_1416ad81c</c>).
    /// </summary>
    const float PatrolTownHours = 8;

    /// <summary>
    /// The game hours after which a running patrol package is finished (<c>DAT_1416adc00</c>).
    /// </summary>
    const double PatrolHours = 12;

    /// <summary>
    /// <c>GoOutOnPatrol</c> slot 12 (<c>FUN_140288890</c>, <b>Verified</b>; signals 6 and 23, and 4 after its cage test,
    /// <see cref="CannibalPatrolHeld"/>): never the running package once it is finished; a squad with members that is intact
    /// (<c>FUN_1407ac7b0</c>), none of them carrying someone (<c>+0x348</c>), with an effective leader (<c>FUN_14079aea0</c>,
    /// <see cref="PopulationSystem.EffectiveLeader"/>); then while that leader is in no town (its status town, <c>+0x88</c>), or once the squad has
    /// been more than 8 game hours in the town it is in (the blackboard's arrival hour, <c>+0x140</c>). It asks for no home town, so a homeless
    /// squad's patrol starts where it stands.
    /// </summary>
    bool PatrolCanStart(World world, Squad squad, Blackboard board, AiPackage package)
    {
        if (board.Current == package && PatrolFinished(world, board)) return false;
        if (squad.Members.Count == 0 || !board.Intact || AnyCarrying(world, squad)) return false;
        if (CannibalPatrolHeld(world, squad, package)) return false;

        var table = world.Characters;
        var lead = world.SystemOf<PopulationSystem>()?.EffectiveLeader(world, squad) ?? squad.Leader;
        if (!table.TryResolveNext(lead, out int s) || table.Cold(s) is not { } leader) return false;

        var town = StatusTownNow(data, world, s, leader);
        return town.IsNone || world.GameHours - board.InTownSince > PatrolTownHours;
    }

    /// <summary>
    /// <c>GoOutOnPatrol</c> slot 13 (<c>FUN_1402870a0</c>, <b>Verified</b>; all three patrol classes): the squad is not intact, or more than 12
    /// game hours have passed since the package started (its activation <c>FUN_140287060</c> stamps the hour, <see cref="Blackboard.PatrolStart"/>).
    /// </summary>
    static bool PatrolFinished(World world, Blackboard board) => !board.Intact || world.GameHours - board.PatrolStart > PatrolHours;

    #endregion

    #region Wandering trader

    /// <summary>
    /// Whether a trader may start (vtable +0x60): always while on its way or just arrived; once done in a town, when it is ready to leave
    /// (<see cref="ReadyToLeave"/>); in a player town that is not public at once. Engine choice: a town's own squad never starts it (Meitou unloads a
    /// town's squads with their town, so one away from home would vanish when it unloads).
    /// </summary>
    bool TraderCanStart(World world, Squad squad, Blackboard board) =>
        !squad.TownOwn && (InPrivatePlayerTown(world, board) || board.TraderState != 2 || ReadyToLeave(world, board));

    /// <summary>
    /// Ready to go on (<c>FUN_1402868c0</c>): in a town of the player's faction that is not public (<see cref="InPrivatePlayerTown"/>) at once; else
    /// after its stay (<see cref="Blackboard.TraderWait"/> hours since it came into the town) and only between 06:00 and 20:59.
    /// </summary>
    internal bool ReadyToLeave(World world, Blackboard board) =>
        InPrivatePlayerTown(world, board) || board.TraderWait <= world.GameHours - board.InTownSince && world.Hour is > 5 and < 21;

    /// <summary>
    /// Whether the board's town is of the player's faction and not public: the original's test reads the town's faction (Faction +0x250) and its
    /// <c>isPublic</c> (<c>FUN_1402868c0</c>, <b>Verified</b>), so a placed town given to the player counts as an outpost does
    /// (<see cref="Population.TownTwins.IsPublic"/>).
    /// </summary>
    bool InPrivatePlayerTown(World world, Blackboard board) =>
        InPlayerFactionTown(world, board) && Population.TownTwins.IsPublic(world, data, board.InTown) != true;

    /// <summary>
    /// The trader's start (vtable +0x30): a stay of uniform [5, 8) hours, state 0 and the next town (<see cref="PopulationData.TraderTown"/> from
    /// where its leader is, not the town it is in); none found leaves it without one, so its next update tries again.
    /// </summary>
    void TraderStart(World world, Squad squad, Blackboard board)
    {
        ulong key = (ulong)squad.Id << 32 ^ (ulong)world.Tick;
        board.TraderWait = 5 + 3 * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Think, SeedSalts.AiTraderWait));
        board.TraderState = 0;
        board.VisitArrivalPending = false;
        var at = LeaderPosition(world, squad) ?? squad.Position;
        ulong townSeed = Rng.Hash(world.Seed, key, RngPurpose.Think, SeedSalts.AiTraderTown);
        board.Destination = data.TraderTown(squad.Faction, Flat(at), board.InTown, world.Buildings.Towns, townSeed);
    }

    /// <summary>
    /// The trader's update (vtable +0x48, <c>FUN_140288c30</c>, <b>Verified</b>): without a town it starts over; in any town other than the one it
    /// last left (<see cref="Blackboard.TraderLeft"/>), not only the one it set out for, the state goes 0 → 1 → 2 (2 is finished, so the next slot,
    /// its bar package, takes over), and when it is ready to leave there it drops the town (<c>FUN_140288bd0</c>: that town becomes the last left)
    /// to draw a new one next time. A <see cref="VisitTown"/> stops only at its town, and its stay starts its clock at the first step there
    /// (<see cref="Blackboard.VisitArrivalPending"/>). The original also leaves 0.2 h after a flag of its leader is set (Character +0x648 → +0x70,
    /// meaning <b>Unknown</b>): not built.
    /// </summary>
    void StepTrader(World world, Squad squad, Blackboard board)
    {
        if (board.Destination.IsNone)
        {
            TraderStart(world, squad, board);
            return;
        }

        if (!TraderArrived(world, board)) return;

        board.TraderState = board.TraderState == 0 ? 1 : 2;
        if (!ReadyToLeave(world, board)) return;

        board.TraderLeft = board.InTown;
        board.Destination = CampaignTown.None;
    }

    /// <summary>
    /// Whether this step counts as being in a town to stop at: any town but the one last left; a <see cref="VisitTown"/> only its own town, where
    /// the first step starts the stay's clock.
    /// </summary>
    static bool TraderArrived(World world, Blackboard board)
    {
        if (board.InTown.IsNone) return false;
        if (!board.VisitArrivalPending) return board.InTown != board.TraderLeft;
        if (board.InTown != board.Destination) return false;

        board.InTownSince = world.GameHours;
        board.VisitArrivalPending = false;
        return true;
    }

    #endregion

    #region Passing-by assault

    /// <summary>
    /// A passing-by assault looks for the town faction's people within this of the town (<b>Verified</b>, 2500 in <c>FUN_140290450</c>).
    /// </summary>
    internal const float AssaultReach = 2500;

    /// <summary>
    /// The assault is not over before this many game hours (<b>Verified</b>, 0.25 in its finished test).
    /// </summary>
    const double AssaultMinHours = 0.25;

    /// <summary>
    /// Whether a character is alive and not down.
    /// </summary>
    static bool Up(World world, CharacterId id) =>
        world.Characters.IsAlive(id) && world.Characters.TryResolveNext(id, out int s)
            && world.Characters.Cold(s)!.Medical is not { Incapacitated: true };

    /// <summary>
    /// Whether at least two of the squad's members, up or not, are inside town walls (<see cref="InsideWalls"/>).
    /// </summary>
    static bool TwoInsideWalls(World world, Squad squad)
    {
        int n = 0;
        foreach (var m in squad.Members)
            if (world.Characters.IsAlive(m) && world.Characters.TryResolveNext(m, out int s) && InsideWalls(world, world.Characters.Next[s].Position)
                && ++n == 2)
                return true;
        return false;
    }

    /// <summary>
    /// <c>amInsideTownWalls</c> at a point (<see cref="Kidnap.TownDutySystem.AmInsideTownWalls"/>).
    /// </summary>
    static bool InsideWalls(World world, Vector3 at) => world.SystemOf<Kidnap.TownDutySystem>()?.AmInsideTownWalls(world, at) == true;

    /// <summary>
    /// Whether someone of <paramref name="faction"/> (the player's characters for the player's faction) is up within <paramref name="range"/> of
    /// a point.
    /// </summary>
    bool FactionNear(World world, int faction, Vector2 at, float range)
    {
        var table = world.Characters;
        for (int i = 0; i < table.Previous.Length; i++)
        {
            if (!table.Previous[i].Alive || table.Cold(i) is not { } c || c.Medical is { Incapacitated: true } || !OfFaction(world, c, faction))
                continue;

            if (Vector2.DistanceSquared(Flat(table.Previous[i].Position), at) <= range * range) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a character belongs to <paramref name="faction"/>: its own faction, or a player character of no human faction (a stray)
    /// when the faction is the player's.
    /// </summary>
    bool OfFaction(World world, CharacterCold c, int faction) =>
        c.Faction == faction
        || c.IsPlayer && world.Players.Of(c.Faction) is null && faction == data.PlayerFactionOf(world);

    /// <summary>
    /// Whether a passing-by assault may start (vtable +0x60, <c>FUN_140290450</c>): attacks not set to Never; not spent; its leader in a town of the
    /// player's faction (Faction +0x250, an outpost or a placed town, <see cref="PlayerFactionPlace"/>) whose faction it is not allied with (same
    /// or relation ≥ 50, <c>FUN_1406b2630</c>); the squad intact; its faction's wait passed (<c>FUN_140290020</c>: free while another squad of the
    /// faction assaults; a faction that never ended one is free and its clock starts now, there too even
    /// when the tests after it fail); the town has gates (<see cref="TownExit.HasGates"/>, slot 94 <c>FUN_140952050</c>), so an outpost without any
    /// is never assaulted by a passing squad; and someone of the town's faction within 2500 of the town. The squad's wait is rolled as its package is made (<c>FUN_14028dc60</c>), here at the first test, so
    /// every squad waits after its faction's last assault, one that never assaulted too.
    /// </summary>
    bool AssaultCanStart(World world, Squad squad, Blackboard board)
    {
        if (board.AssaultCooldown < 0) board.AssaultCooldown = AssaultWait(world, squad, UnsetAssaultWait);

        if (Settings.TownAttacks >= 5 || board.AssaultDone || !world.Characters.IsAlive(squad.Leader) || !board.Intact) return false;
        if (PlayerFactionPlace(world, board.InTown) is not { } town) return false;

        int owner = board.InTown.Owner(world, data);
        if (data.Relations.IsAlly(squad.Faction, owner)) return false;
        if (!Assaulting(world, squad.Faction, squad))
        {
            if (_assaultEnds.TryGetValue(squad.Faction, out double end))
            {
                if (world.GameHours - end <= board.AssaultCooldown) return false;
            }
            else _assaultEnds[squad.Faction] = world.GameHours;
        }

        return TownExit.HasGates(world, data, board.InTown) && FactionNear(world, owner, town.Centre, AssaultReach);
    }

    /// <summary>
    /// Whether another squad of the faction runs a passing-by assault now.
    /// </summary>
    static bool Assaulting(World world, int faction, Squad except)
    {
        foreach (var other in world.Squads.All)
            if (other != except && other.Faction == faction && other.Ai?.CurrentClass == PackageClass.PassingAssault) return true;
        return false;
    }

    /// <summary>
    /// The wait of a package made while attacks are set to Never, in hours (<c>FUN_14028dc60</c>, <b>Verified</b>).
    /// </summary>
    const float UnsetAssaultWait = 6;

    /// <summary>
    /// A squad's wait after its faction's last assault by <see cref="AiSettings.TownAttacks"/> (<c>FUN_140286a70</c>, game hours, uniform:
    /// Bombardment 0, High [6, 48), Normal [32, 96), Fewer [72, 144), Rare [130, 188)); Never keeps <paramref name="kept"/>.
    /// </summary>
    float AssaultWait(World world, Squad squad, float kept)
    {
        if (Settings.TownAttacks >= 5) return kept;

        var (min, max) = Settings.TownAttacks switch { 1 => (6f, 48f), 2 => (32f, 96f), 3 => (72f, 144f), 4 => (130f, 188f), _ => (0f, 0f) };
        ulong key = (ulong)squad.Id << 32 ^ (ulong)world.Tick;
        return min + (max - min) * Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Think, SeedSalts.AiAssaultWait));
    }

    /// <summary>
    /// The assault's start (vtable +0x30): the squad's wait rolled anew (<see cref="AssaultWait"/>); the town its leader is in is its mission
    /// town, the town's faction its enemy, the start hour noted.
    /// </summary>
    void AssaultStarted(World world, Squad squad, Blackboard board)
    {
        board.AssaultCooldown = AssaultWait(world, squad, board.AssaultCooldown < 0 ? UnsetAssaultWait : board.AssaultCooldown);
        board.Destination = board.InTown;
        board.AssaultStart = world.GameHours;
        board.AssaultEnemy = board.InTown.Owner(world, data);
        board.AssaultTargets.Clear();
        SeedAssaultTargets(world, board);
        if (DestinationCentre(world, board) is { } centre) PostsInto(world, squad, centre, null);
    }

    /// <summary>
    /// A passing-by assault a save held as running (its <c>currentPackage</c>): it starts again in the town of the player's faction the squad is in,
    /// as the original's load starts the saved package (<c>FUN_1402721a0</c>), and the saved keys go over what the start set
    /// (<see cref="Saving.PackageSave"/>); out of such a town only its spent mark is kept.
    /// </summary>
    void ResumeAssault(World world, Squad squad)
    {
        var saved = squad.SavedPackage;
        squad.SavedPackage = null;
        if (saved is null || squad.Ai is not { } board || squad.LeftPackage is not { } left || data.Ai.Package(left) is not { } package
            || PackageClasses.Of(package.Signal) != PackageClass.PassingAssault)
            return;

        board.AssaultDone = saved.Done;
        if (board.Contract is not null) return;

        var there = CurrentTown(world, squad.Position);
        if (PlayerFactionPlace(world, there) is null || !board.Resume(package)) return;

        board.InTown = there;
        AssaultStarted(world, squad, board);
        saved.ApplyAssault(board, data);
    }

    /// <summary>
    /// Engine choice: the members' posts move into the town they assault or hold (a ring round its centre by member), so their idle and their node
    /// and bed goals, which have no building there, stay in it (the original's ransacking goal, <c>Task_PatrolTownViolent</c>, has a target finder
    /// Meitou lacks); with <paramref name="say"/> each says it.
    /// </summary>
    static void PostsInto(World world, Squad squad, Vector2 centre, int? say)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || table.Cold(s)?.Ai is not { } mind) continue;
            mind.Post = PostRound(centre, mind.MemberIndex);

            // A stroll picked round the old post is dropped, so the next one is round the new.
            if (table.Next[s].Task == (byte)CharacterTask.Wander) Become(world, s, CharacterTask.Idle);
            if (say is { } e) world.Defer(new Dialogue.DialogueEvent(m, CharacterId.None, e) { Tick = world.Tick + 1 });
        }
    }

    /// <summary>
    /// The assault gives way (vtable +0x38): the last of its faction's running ones to end starts the faction's wait.
    /// </summary>
    void AssaultEnded(World world, Squad squad)
    {
        if (!Assaulting(world, squad.Faction, squad)) _assaultEnds[squad.Faction] = world.GameHours;
    }

    /// <summary>
    /// Someone of the assault's target set (<see cref="Blackboard.AssaultTargets"/>: the attacked faction's people within 2500 at the start and those
    /// its members sense since; none leaves it) still stands in the mission town. The end and hand-over tests (<c>FUN_14028eca0</c>,
    /// <c>FUN_14028ea90</c>, <b>Verified</b>) count a target only when its current town is the mission town, it is inside the town's walls (vfunc 0x118
    /// not 0, <see cref="InsideWalls"/>) and it is not unconscious or dead, not caged and at posture 0 (staying low, crawling and playing dead do
    /// not count).
    /// </summary>
    bool DefenderStanding(World world, Blackboard board)
    {
        if (board.AssaultEnemy < 0) return false;
        var table = world.Characters;
        if (!board.AssaultSeeded) SeedAssaultTargets(world, board);
        foreach (var id in board.AssaultTargets)
        {
            if (!table.TryResolveNext(id, out int i) || !table.Previous[i].Alive || table.Cold(i) is not { } c) continue;
            var at = table.Previous[i].Position;
            if (Stands(c, CurrentTown(world, at) == board.Destination) && InsideWalls(world, at)) return true;
        }

        return false;
    }

    /// <summary>
    /// A target set member that counts as standing (<c>FUN_14028eca0</c>): in the mission town, not caged, at posture 0 (not out, staying low,
    /// crawling or playing dead).
    /// </summary>
    internal static bool Stands(CharacterCold c, bool inMissionTown) => inMissionTown && !c.IsImprisoned && CharacterFacts.PostureZero(c);

    /// <summary>
    /// The start rule's part of the target set: every person of the attacked faction within <see cref="AssaultReach"/> of the mission
    /// town (<c>FUN_1402900c0</c>).
    /// </summary>
    void SeedAssaultTargets(World world, Blackboard board)
    {
        board.AssaultSeeded = true;
        var at = DestinationCentre(world, board);
        if (at is not { } centre) return;
        var table = world.Characters;
        for (int i = 0; i < table.Previous.Length; i++)
        {
            if (!table.Previous[i].Alive || table.Cold(i) is not { } c || !OfFaction(world, c, board.AssaultEnemy)) continue;
            if (Vector2.DistanceSquared(Flat(table.Previous[i].Position), centre) > AssaultReach * AssaultReach) continue;
            board.AssaultTargets.Add(table.IdOf(i));
        }
    }

    /// <summary>
    /// Whether the assault is over (vtable +0x68, <c>FUN_14028eca0</c>): the squad no longer intact ends it for good; not before 0.25 h; while a
    /// defender stands it goes on; then it is over (for good) once at least 2 of the squad are inside the walls. A finished assault never starts
    /// again (+0xb4). Engine choice: one on a town that has no gates any more, where nobody can be inside them, is over too (a save made while Meitou
    /// still let one start there, #4648).
    /// </summary>
    bool AssaultFinished(World world, Squad squad, Blackboard board, AiPackage package)
    {
        bool done;
        if (!board.Intact || !TownExit.HasGates(world, data, board.Destination)) done = true;
        else if (world.GameHours - board.AssaultStart < AssaultMinHours || DefenderStanding(world, board)) return false;
        else done = TwoInsideWalls(world, squad);
        if (done && board.Current == package) board.AssaultDone = true;
        return done;
    }

    /// <summary>
    /// Whether the assault hands over to its <c>Leads to</c>, the occupation (vtable +0x90, <c>FUN_14028ea90</c>): intact, no defender standing and
    /// at least 2 inside the walls.
    /// </summary>
    bool AssaultMayLead(World world, Squad squad, Blackboard board) =>
        board.Intact && !DefenderStanding(world, board) && TwoInsideWalls(world, squad);

    #endregion

    #region Occupation

    /// <summary>
    /// The occupation ends after this long with no able member in the town (<b>Observed</b>: 4 of the timer the finished test adds to, read as
    /// game seconds).
    /// </summary>
    const float OccupyGiveUp = 4;

    /// <summary>
    /// A member's post on the ring of <see cref="PostsInto"/>: by member index, 20 + 6 per index from the centre.
    /// </summary>
    static Vector2 PostRound(Vector2 centre, int index)
    {
        float angle = index * 2.39996f, r = 20 + 6 * index;
        return centre + new Vector2(StrictMathF.Sin(angle), StrictMathF.Cos(angle)) * r;
    }

    /// <summary>
    /// The post of a member whose mind is made while the squad occupies a town (a loaded or kept occupier resumes before its members have minds): on
    /// the town's ring, so its goals without a building there are not all acted out where it stood when it was saved.
    /// </summary>
    Vector2? OccupierPost(World world, Blackboard board, int index) =>
        board.CurrentClass == PackageClass.OccupyTown && DestinationCentre(world, board) is { } centre ? PostRound(centre, index) : null;

    /// <summary>
    /// The occupation's start (vtable +0x30, <c>FUN_140288fe0</c>): the town its leader is in is its mission town and that town's faction its enemy;
    /// every member says TAKEN_OVER_PLAYER_TOWN (73). The original also makes the platoon persistent while it lasts (the population keeps an occupier
    /// out of the world, <see cref="Occupies"/>) and lists it among the town's hostile occupiers (Town +0x118, its count +0x128, which the campaigns
    /// read: <see cref="Occupied"/>). The posts move into the town (<see cref="PostsInto"/>).
    /// </summary>
    void OccupyStarted(World world, Squad squad, Blackboard board) => Occupy(world, squad, board, TakenOverPlayerTown);

    /// <summary>
    /// An occupier come back into the world (<see cref="Blackboard.Resume"/>): the occupation's state again from the town it is in, without the
    /// members' line.
    /// </summary>
    void OccupyResumed(World world, Squad squad, Blackboard board) => Occupy(world, squad, board, null);

    /// <summary>
    /// Occupies the town the squad stands in, of any faction (<see cref="OccupiablePlace"/>, as the original's start takes the leader's town): the
    /// town becomes its destination, the town's owner its enemy, and its members take posts round the town's position (<paramref name="say"/>: the
    /// line they say, if any).
    /// </summary>
    void Occupy(World world, Squad squad, Blackboard board, int? say)
    {
        board.OccupyAway = 0;
        if (OccupiablePlace(world, board.InTown) is not { } town) return;

        board.Destination = board.InTown;
        board.AssaultEnemy = board.InTown.Owner(world, data);
        PostsInto(world, squad, town.Centre, say);
    }

    /// <summary>
    /// Where the town stands when it is of the player's faction (an outpost, or a placed town whose faction is the player's: the original's assault
    /// test reads the town's faction, Faction +0x250, not its kind); null otherwise or without a population.
    /// </summary>
    PlacedTown? PlayerFactionPlace(World world, CampaignTown t) =>
        world.SystemOf<PopulationSystem>()?.OfPlayerFaction(world, t) == true ? TownPlace(data, world, t) : null;

    /// <summary>
    /// Whether the board's town is of the player's faction (<see cref="PlayerFactionPlace"/>).
    /// </summary>
    bool InPlayerFactionTown(World world, Blackboard board) => PlayerFactionPlace(world, board.InTown) is not null;

    /// <summary>
    /// Where a town an occupation can hold stands: a placed town or an outpost, of any faction (the original's occupation takes the town its leader
    /// is in, docs/game/ai.md); null for a nest, no town or an outpost that is gone.
    /// </summary>
    PlacedTown? OccupiablePlace(World world, CampaignTown t) => t.Nest > 0 ? null : TownPlace(data, world, t);

    /// <summary>
    /// The positions of the buildings of the town the squad's occupation holds (none without one), where its town goals walk
    /// (<see cref="OccupiedSpot"/>): an outpost's complete buildings, a placed town's buildings that stand.
    /// </summary>
    IEnumerable<Vector3> OccupiedBuildings(World world, Blackboard board)
    {
        var t = board.Destination;
        if (board.CurrentClass != PackageClass.OccupyTown || OccupiablePlace(world, t) is null) return [];
        if (t.Site >= 0)
        {
            return data.Sites[t.Site].Buildings
                .Where(b => !world.Fixtures.IsDestroyed(b))
                .Select(static b => b.Position);
        }

        return world.Buildings.All
            .Where(b => b.Complete && Construction.TownLookup.MemberKey(world.Buildings, b) == t.PlayerTown)
            .Select(static b => b.Position);
    }

    /// <summary>
    /// Where 37 Wandering town of an occupier walks: a random building of the town it holds (<see cref="OccupiedBuildings"/>; <b>engine choice</b>:
    /// Meitou reads no nodes in a town it occupies); null without one. 36 Patrolling town patrols round that town's centre (<see cref="PatrolArea"/>).
    /// </summary>
    Vector3? OccupiedSpot(World world, Blackboard board, CharacterId self)
    {
        var spots = OccupiedBuildings(world, board).ToList();
        if (spots.Count == 0) return null;

        int pick = Rng.Int(Rng.Hash(world.Seed, Rng.Key(self), RngPurpose.Think, SeedSalts.AiTarget ^ (ulong)world.Tick << 8 ^ 0x4F), spots.Count);
        return spots[pick];
    }

    /// <summary>
    /// The bed an occupier with no home sleeps in (153 Go home go to bed): the original's NPC bed search falls back to the nearest beds of allies,
    /// and its allies test passes the occupied town's buildings (<c>canIUseThisBuilding</c>, docs/game/locks.md "Beds", <b>Verified</b> by
    /// decompile). Meitou takes the <see cref="AiMind.MemberIndex"/>-th (round robin) complete BF_BED of the occupied town that is reachable for it
    /// and has room or holds one of its squad, so the members spread over the beds and keep theirs as the others lie down (<b>engine choice</b>);
    /// null without one.
    /// </summary>
    Locks.Fixture? OccupiedBed(World world, Blackboard board, AiMind mind, int slot)
    {
        var town = board.Destination;
        if (board.CurrentClass != PackageClass.OccupyTown || OccupiablePlace(world, town) is null || world.Characters.Cold(slot) is not { } self)
            return null;

        var table = world.Characters;
        bool Takes(Locks.Fixture f) =>
            f.Kind == Locks.FixtureKind.Bed && f.Bed.Function == Meitou.Data.World.TownBuildings.BedFunction
            && InOccupiedTown(world, f, town)
            && world.Fixtures.Reachable(world, f, self.Faction)
            && (Locks.FixtureRegistry.IsFree(table, f) || HeldByMate(table, f, mind.Squad.Id));
        int count = 0;
        foreach (var f in world.Fixtures.All) if (Takes(f)) count++;
        if (count == 0) return null;
        int want = mind.MemberIndex % count;
        foreach (var f in world.Fixtures.All)
            if (Takes(f) && want-- == 0) return f;
        return null;
    }

    /// <summary>
    /// Whether a fixture stands in the occupied town: of a placed town's level buildings, or of a complete building of an outpost.
    /// </summary>
    static bool InOccupiedTown(World world, Locks.Fixture f, CampaignTown town)
    {
        if (town.Site >= 0) return f.Site == town.Site;

        return world.Buildings.Find(f.Building) is { Complete: true } site
            && Construction.TownLookup.MemberKey(world.Buildings, site) == town.PlayerTown;
    }

    /// <summary>
    /// Whether one of the bed's occupants is of squad <paramref name="squad"/>.
    /// </summary>
    static bool HeldByMate(CharacterTable table, Locks.Fixture bed, int squad)
    {
        foreach (var o in bed.Occupants)
            if (table.TryResolveNext(o, out int s) && table.Cold(s)?.SquadId == squad) return true;

        return false;
    }

    /// <summary>
    /// Whether a package is an occupation (<c>Package_OccupyTown</c>, 30), whose platoon the original keeps while it lasts (persistent); false for
    /// null or an unknown id.
    /// </summary>
    public static bool Occupies(AiDatabase ai, string? package) =>
        package is not null && ai.Package(package) is { } p && PackageClasses.Of(p.Signal) == PackageClass.OccupyTown;

    /// <summary>
    /// Whether the occupation is over (vtable +0x68, <c>FUN_140289290</c>, <b>Verified</b>): the town has no gates (<see cref="TownExit.HasGates"/>,
    /// slot 94), so a squad does not go on holding an outpost that has none; or no member is alive and up in it (<c>FUN_140289180</c>) for more than
    /// 4 game seconds in a row (counted on the package cadence). A town that is gone ends it at once here (engine choice).
    /// </summary>
    bool OccupyFinished(World world, Squad squad, Blackboard board)
    {
        if (OccupiablePlace(world, board.Destination) is null || !TownExit.HasGates(world, data, board.Destination)) return true;
        var table = world.Characters;
        foreach (var m in squad.Members)
        {
            if (Up(world, m) && CurrentTown(world, table.Previous[m.Slot].Position) == board.Destination)
            {
                board.OccupyAway = 0;
                return false;
            }
        }

        board.OccupyAway += world.Every(Settings.PackageEveryTicks) * world.TickSeconds;
        return board.OccupyAway > OccupyGiveUp;
    }

    /// <summary>
    /// The occupation gives way (vtable +0x38, <c>FUN_140296150</c>): "{1} squad has been removed from {2}" (its faction, the town) while the
    /// town stands, posted to the town's owner (every player when it is an NPC town).
    /// </summary>
    void OccupyEnded(World world, Squad squad, Blackboard board)
    {
        if (OccupiedTown(world, board.Destination) is not { } town) return;

        string faction = squad.Faction >= 0 && squad.Faction < data.Factions.Count ? World.ShownName(data.FactionRecord(squad.Faction)) : "";
        string message = Loc.Tr("{1} squad has been removed from {2}", faction, town.Name);
        if (board.Destination.PlayerTown > 0)
        {
            if (world.Players.Of(town.Owner) is { } played) world.Post(played, message);
            else if (!world.Player.Exists && world.Players.Factions.Count == 1) world.Post(message);
            return;
        }

        world.PostAbout(town.Owner, message);
    }

    /// <summary>
    /// The shown name and owning faction of the occupied town while it stands: a placed town's, an outpost's; null for none or an outpost that is
    /// gone.
    /// </summary>
    (string Name, int Owner)? OccupiedTown(World world, CampaignTown town)
    {
        if (town.Site >= 0)
            return town.Site < data.Sites.Count ? (data.Sites[town.Site].Town.ShownName(), data.FactionOfSite(town.Site)) : null;

        return town.PlayerTown > 0 && world.Buildings.FindTown(town.PlayerTown) is { } outpost
            ? (world.ShownName(outpost), outpost.Owner)
            : null;
    }

    /// <summary>
    /// Whether a town has hostile occupiers (the original's Town +0x128, the count of its occupier set): a squad whose running occupation holds it.
    /// </summary>
    public static bool Occupied(World world, CampaignTown town)
    {
        foreach (var squad in world.Squads.All)
        {
            if (OccupationOf(squad) == town) return true;
        }

        return false;
    }

    /// <summary>
    /// The destination of the squad's running occupation, or null when it has none.
    /// </summary>
    internal static CampaignTown? OccupationOf(Squad squad) =>
        squad.Ai is { CurrentClass: PackageClass.OccupyTown } board ? board.Destination : null;

    #endregion

    #region Refugee

    /// <summary>
    /// A refugee joins the squad it makes for within this (squared 1e6, <b>Verified</b> in its update <c>FUN_14028d190</c>); a squad it joins has
    /// more than 2 members (<c>FUN_1407ec0c0</c>).
    /// </summary>
    const float RefugeeJoinRange = 1000;

    /// <summary>
    /// The platoon grid of the original's squad search (<c>FUN_1408f56b0</c>): square cells of 4608, the world offset by 147465, 64 by 64.
    /// </summary>
    const float PlatoonCell = 4608, PlatoonCellOffset = 147465;

    /// <summary>
    /// Squads to fold into another once the serial look is done (the registry cannot change while it is walked): (the refugees, the squad they join).
    /// </summary>
    readonly List<(Squad From, Squad Into)> _merges = [];

    /// <summary>
    /// The members not dead (a body stays on its squad's roll until it decays; the original's count, squad +0x58 and platoon +0xa4, is read as the
    /// living ones, <b>Unknown</b>).
    /// </summary>
    static int Living(World world, Squad squad)
    {
        int n = 0;
        foreach (var m in squad.Members)
            if (world.Characters.TryResolveNext(m, out int s) && world.Characters.Cold(s)!.Medical is not { Dead: true }) n++;
        return n;
    }

    /// <summary>
    /// Whether a refugee package may start (vtable +0x60, <c>FUN_140288ed0</c>): its leader is a slave or an escaped slave (the status object's first
    /// int, <c>FUN_1405c8aa0</c>: <see cref="CharacterCold.SlaveState"/> above 0) and the squad has fewer than 3 members. The original also starts it
    /// when its home town's vfunc 0x288 holds (<c>TownBase +0xe0 → +8</c>, read as "destroyed"); Meitou's towns are never destroyed, so that half is
    /// not built.
    /// </summary>
    static bool RefugeeCanStart(World world, Squad squad) =>
        world.Characters.TryResolveNext(squad.Leader, out int leader) && world.Characters.Cold(leader)!.SlaveState > 0 && Living(world, squad) < 3;

    /// <summary>
    /// The refugee's start (vtable +0x30, <c>FUN_140287760</c>, <b>Verified</b>): "broken" when the squad is not intact, no target squad yet, and
    /// as the mission town the nest of its faction nearest the leader, its home town left out (<c>FUN_140927ad0</c>, the second town list only,
    /// <see cref="TownTravel.NearestNest"/>), none without one. The original also makes the platoon not persistent and, with a destroyed home,
    /// re-homes it to that nest.
    /// </summary>
    static void RefugeeStarted(World world, Squad squad, Blackboard board)
    {
        board.RefugeeBroken = !board.Intact;
        board.RefugeeTarget = -1;
        if (LeaderPosition(world, squad) is not { } at) return;

        board.Destination = TownTravel.NearestNest(world, Flat(at), squad.Faction, SquadTown.Home(world, squad, board));
    }

    /// <summary>
    /// Whether the refugee is done (vtable +0x68, <c>FUN_140288f80</c>): its leader stands in the mission town.
    /// </summary>
    bool RefugeeFinished(World world, Squad squad, Blackboard board) =>
        world.Characters.IsAlive(squad.Leader) && !board.InTown.IsNone && board.InTown == board.Destination;

    /// <summary>
    /// The refugee's update (vtable +0x48, <c>FUN_14028d190</c>): a broken one looks for the squad to join, the nearest of its faction in its grid
    /// cell that is intact and has more than 2 members (<c>FUN_14028c920</c>; Meitou: among the squads the AI runs, as it cannot hand members to a
    /// roaming one); the travel goals walk it there; within 1000 of it every member joins that squad and the refugee squad is removed. A target that
    /// is itself a refugee of the same package forgets its own target.
    /// </summary>
    void StepRefugee(World world, Squad squad, Blackboard board)
    {
        if (!board.RefugeeBroken || LeaderPosition(world, squad) is not { } at) return;
        if (board.RefugeeTarget < 0)
        {
            board.RefugeeTarget = RefugeeTargetFor(world, squad, at)?.Id ?? -1;
            return;
        }

        if (world.Squads.Find(board.RefugeeTarget) is not { } target || LeaderPosition(world, target) is not { } there)
        {
            board.RefugeeTarget = -1;
            return;
        }

        if (Vector3.DistanceSquared(at, there) >= RefugeeJoinRange * RefugeeJoinRange) return;
        if (target.Ai is { Current: { } running } theirs && board.Current is { } mine && running.Id == mine.Id) theirs.RefugeeTarget = -1;
        _merges.Add((squad, target));
    }

    /// <summary>
    /// The nearest intact squad of the same faction with more than 2 living members in the same platoon cell as <paramref name="at"/>; null when
    /// there is none.
    /// </summary>
    Squad? RefugeeTargetFor(World world, Squad squad, Vector3 at)
    {
        Squad? best = null;
        float bestD = float.MaxValue;
        foreach (var other in world.Squads.All)
        {
            if (other == squad || other.Faction != squad.Faction || other.Ai is not { Intact: true } || Living(world, other) <= 2) continue;
            if (LeaderPosition(world, other) is not { } there) continue;
            if (PlatoonCellOf(there.X) != PlatoonCellOf(at.X) || PlatoonCellOf(there.Z) != PlatoonCellOf(at.Z)) continue;
            float d = Vector3.DistanceSquared(at, there);
            if (d < bestD) (best, bestD) = (other, d);
        }

        return best;
    }

    /// <summary>
    /// The platoon cell (0..63) of one world coordinate (<see cref="PlatoonCell"/> wide, from <see cref="PlatoonCellOffset"/>).
    /// </summary>
    static int PlatoonCellOf(float v) => Math.Clamp((int)((v + PlatoonCellOffset) / PlatoonCell), 0, 63);

    /// <summary>
    /// Folds the squads <see cref="StepRefugee"/> queued into theirs (after the look; a squad that was itself folded away meanwhile waits for
    /// the next).
    /// </summary>
    void ApplyMerges(World world)
    {
        foreach (var (from, into) in _merges)
            if (world.Squads.Find(from.Id) == from && world.Squads.Find(into.Id) == into) SquadManagement.Merge(world, from, into);
        _merges.Clear();
    }

    #endregion

    #region War packages

    /// <summary>
    /// The war classes' finished test (<c>Package_WarBase</c>, <c>Package_WarAssault</c> and its cannibal kind share <c>FUN_14028fdb0</c>,
    /// <b>Verified</b>): the squad's platoon is in no campaign. Their start (the campaign's target as mission town, the leader platoon as a
    /// follower's mission target, the unloaded job 5 or 6; <c>FUN_14028fc80</c>) is left to the campaign, whose march moves the squad and whose
    /// stand-in takes those jobs (engine stand-in until goal 215 is acted out).
    /// </summary>
    internal bool OutOfCampaign(World world, Squad squad) =>
        squad.PlatoonId < 0 || world.Platoons.Find(squad.PlatoonId)?.Campaign is null;

    /// <summary>
    /// <c>Campaign_DefendPlayerBase</c>'s finished test (<c>FUN_14028a760</c>, <b>Verified</b>): its employer turned on it (asked by the
    /// board itself, for every contract that ends so, <see cref="Blackboard.EmployerTurned"/>), or its contract hours (+0x218) have passed and no
    /// hostile campaign runs (<c>FUN_1407f2e80</c>, the same call as the defence's phase-1 victory;
    /// <see cref="PopulationSystem.HostileAgainstPlayer"/>).
    /// </summary>
    internal bool CampaignDefendFinished(World world, Blackboard board)
    {
        if (world.GameHours <= board.ContractEnd) return false;

        int owner = board.ContractTown.Owner(world, data);
        return world.SystemOf<PopulationSystem>()?.HostileAgainstPlayer(world, owner) != true;
    }

    /// <summary>
    /// The start <c>Campaign_DefendPlayerBase</c> shares with <c>Contract_DefendPlayerBase</c> (<c>FUN_14028a170</c>, <b>Verified</b>): the player
    /// town nearest the leader is its mission town, its target town (+0xf0, <see cref="Blackboard.Destination"/>: its 130 travels there and its 36
    /// patrols it) and its mission (<see cref="Blackboard.AimMissionAtTown"/>), so its sensing hook exempts the town's owner
    /// (<c>AggroSystem.EmployerOf</c>).
    /// </summary>
    internal void CampaignDefendStart(World world, Squad squad, Blackboard board)
    {
        var at = LeaderPosition(world, squad) ?? squad.Position;
        int? owner = EmployerFaction(world, board);

        if (world.Players.Mode == Player.PlayerMode.FreeClans && PlatoonOf(world, squad)?.Campaign is { } campaign)
            owner = campaign.Enemy;

        board.ContractTown = NearestPlayerTown(world, Flat(at), owner)?.Town ?? CampaignTown.None;
        board.Destination = board.ContractTown;
        board.AimMissionAtTown();
    }

    /// <summary>
    /// The war classes' update on the package cadence, whoever moves the squad: a war assault (20, 32) marks every member "ordered"
    /// (<see cref="CharacterCold.Ordered"/>; <c>FUN_14028a4e0</c>, <b>Verified</b>: each update, no other condition), so a blow at one books no
    /// Assault, and the first step after it stops running (ended, replaced or swapped) clears the marks of the squad's members
    /// (<see cref="Blackboard.MarksOrdered"/>; engine stand-in for the original's clear at each task end, <c>FUN_1405c91c0</c>, which lets the mark
    /// lapse soon after the package stops renewing it); the campaign's defence without a mission town runs its start again (its update
    /// <c>FUN_140291410</c>, <b>Verified</b>). The war classes' 215 point is found again (<see cref="AimWar"/>), and a war assault's squad roams its
    /// mission town (<see cref="RoamTarget"/>).
    /// </summary>
    void StepWar(World world, Squad squad, Blackboard board)
    {
        switch (board.CurrentClass)
        {
            case PackageClass.WarBase:
                AimWar(world, squad, board);
                break;
            case PackageClass.WarAssault:
            case PackageClass.WarAssaultCannibal:
                AimWar(world, squad, board);
                RoamTarget(world, squad, board);
                SetOrdered(world, squad, true);
                board.MarksOrdered = true;
                return;
            case PackageClass.CampaignDefend when board.ContractTown.IsNone:
                CampaignDefendStart(world, squad, board);
                break;
        }

        if (!board.MarksOrdered) return;
        SetOrdered(world, squad, false);
        board.MarksOrdered = false;
    }

    /// <summary>
    /// Sets or clears the "ordered" status of every member of <paramref name="squad"/>.
    /// </summary>
    static void SetOrdered(World world, Squad squad, bool on)
    {
        var table = world.Characters;
        foreach (var m in squad.Members)
            if (table.TryResolveNext(m, out int s)) table.Cold(s)!.Ordered = on;
    }

    #endregion

    #region Campaign war packages

    /// <summary>
    /// The functionality cache of the serial step's town points (<see cref="WarTownPoint"/>; derived from the data, not hashed).
    /// </summary>
    readonly Dictionary<string, Meitou.Data.GameRecord?> _warGates = new(StringComparer.Ordinal);

    /// <summary>
    /// Set by a think that acts 129 out (<see cref="AiMind.AnnounceAsk"/>).
    /// </summary>
    /// <summary>
    /// Per-partition mailbox for slots asking to make a campaign announcement during parallel think.
    /// </summary>
    readonly SlotMailbox _announceMailbox = new();

    /// <summary>
    /// Set by a think that asked for an announcement (<see cref="AiMind.AnnounceAsk"/>).
    /// </summary>
    int _announcing;

    /// <summary>
    /// The war classes' start (<c>FUN_14028fc80</c>, shared by 19, 20 and 32, <b>Verified</b>), on the blackboard: with a campaign, the mission town
    /// is the campaign's target (<see cref="Blackboard.ContractTown"/>; slot 20 <c>FUN_1409d4370</c>), and the mission target the campaign's target
    /// for its lead platoon or while it has no lead, else the lead platoon (<see cref="Blackboard.WarLead"/>; slot 17 <c>FUN_1409d5020</c>), each
    /// a copy nothing refreshes while the package runs; without one, the mission town is the platoon's home town. The off-screen job (5 / 6) is
    /// the unloaded platoon's (<see cref="PlatoonJobs.WarJob"/>). The start writes no blackboard target town (+0xf0).
    /// </summary>
    void WarStart(World world, Squad squad, Blackboard board)
    {
        if (PlatoonOf(world, squad) is not { Campaign: { } campaign } platoon)
        {
            board.ContractTown = squad.Town >= 0 ? CampaignTown.OfSite(squad.Town) : CampaignTown.None;
            return;
        }

        board.ContractTown = campaign.Target;
        CopyWarLead(world, squad, board, campaign, platoon);
    }

    /// <summary>
    /// A loaded campaign platoon joined its campaign after its squad's package started (the war states load at the population's first campaign
    /// step, <see cref="PopulationSystem.EnsureWars"/>): the copies the original's start makes of the lead, the pace and the point are made now
    /// (its load runs the start with the campaign known, docs/formats/save.md "NPC goals across a load"); the mission town stays the one the
    /// load put back.
    /// </summary>
    internal void WarLinked(World world, Squad squad)
    {
        if (squad.Ai is not { Current: { } running } board) return;

        var kind = board.Contract is not null ? PackageClasses.OfOverride(running.Signal) : PackageClasses.Of(running.Signal);
        if (kind is not (PackageClass.WarBase or PackageClass.WarAssault or PackageClass.WarAssaultCannibal)) return;
        if (PlatoonOf(world, squad) is not { Campaign: { } campaign } platoon) return;

        CopyWarLead(world, squad, board, campaign, platoon);
    }

    /// <summary>
    /// The war start's copies (<see cref="WarStart"/>): the lead platoon, the campaign's loaded travel pace and the point aimed at.
    /// </summary>
    void CopyWarLead(World world, Squad squad, Blackboard board, CampaignInstance campaign, Platoon platoon)
    {
        if (campaign.Leader >= 0 && campaign.Leader != platoon.Id) board.WarLead = campaign.Leader;
        board.WarSpeed = world.SystemOf<PopulationSystem>()?.CampaignOf(campaign.CampaignId)?.TravelSpeedLoaded ?? MoveSpeed.Run;
        AimWar(world, squad, board);
    }

    /// <summary>
    /// The point 215 walks to while it aims at a town (<see cref="Blackboard.WarPoint"/>): the copied target's own point while it stands, else
    /// (the hand no longer resolves) the campaign's current target's (<c>FUN_1409b65d0</c> on the campaign's target hand, the lead's fallback).
    /// With <see cref="World.RaidGateFix"/>, keeps the gate already picked while it remains outside walls and near the target, otherwise chooses
    /// the qualifying perimeter gate on the squad's approach side.
    /// </summary>
    void AimWar(World world, Squad squad, Blackboard board)
    {
        var current = PlatoonOf(world, squad)?.Campaign?.Target ?? CampaignTown.None;
        var from = Flat(LeaderPosition(world, squad) ?? squad.Position);
        board.WarPoint = WarTownPoint(world, board.ContractTown, board.WarPoint, from)
            ?? WarTownPoint(world, current, board.WarPoint, from);
    }

    /// <summary>
    /// A town's own point (Town vfunc 0x38, <see cref="TownExit"/>: outward through its qualifying outer gate or linking building with an
    /// interior); a nest's centre; null for a town that is not there.
    /// </summary>
    Vector2? WarTownPoint(World world, CampaignTown town, Vector2? previous, Vector2 from)
    {
        if (town.IsNone || TownPlace(data, world, town) is not { } place) return null;
        if (town.Nest > 0) return place.Centre;
        if (!world.RaidGateFix) return TownExit.Of(world, data, _locks?.Regions, town, _warGates);

        float sticky = place.Radius + 1000;
        var near = previous is { } prev && Vector2.DistanceSquared(prev, place.Centre) <= sticky * sticky
            && !TownExit.InsideWalls(world, _locks?.Regions, prev)
            ? prev
            : from;
        return TownExit.Of(world, data, _locks?.Regions, town, _warGates, near);
    }

    /// <summary>
    /// A war assault's squad has its mission town as its <see cref="Squad.HomeCentre"/> (engine choice, as the passing-by assault's), which only its
    /// patrol point and the go-home fallback read; its members go into the town by their own goals (216's finder,
    /// <see cref="Kidnap.TownWatchFinders.RansackTarget"/>).
    /// </summary>
    void RoamTarget(World world, Squad squad, Blackboard board)
    {
        if (TownPlace(data, world, board.ContractTown) is not { } place) return;

        squad.HomeCentre = place.Centre;
        squad.HomeRadius = MathF.Max(place.Radius * 0.5f, 40);
    }

    /// <summary>
    /// 215 Mission formation under a war package (<see cref="MissionFormation"/>): the walk to the package target at the campaign's pace; it stands
    /// with nowhere to go, at the target, and while the campaign leader waits for its column. The campaign leader's goal ends by the planner (131 at
    /// the target); another member's runs while the package does.
    /// </summary>
    void ActFormation(World world, int slot, AiMind mind, Blackboard board, Platoon platoon)
    {
        var cold = world.Characters.Cold(slot)!;
        cold.PaceCap = null;
        if (MissionFormation.Destination(world, platoon, board) is not { } to)
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        float distance = Vector2.Distance(Flat(world.Characters.Next[slot].Position), to);
        var (mode, cap, stands) = MissionFormation.Pace(world, slot, platoon, board, distance);
        if (stands)
        {
            Become(world, slot, CharacterTask.Idle);
            return;
        }

        cold.PaceCap = cap;
        if (GoToSpot(world, slot, mind, to, GiveUp.Target, mode)) Become(world, slot, CharacterTask.Idle);
    }

    /// <summary>
    /// 129 Approaching fast (<c>Task_MakeAnnouncement</c>'s update <c>FUN_140355770</c>, <b>Verified</b>): it stands. Once its line was said it waits
    /// while it still talks, and stays done once the message counts as delivered (its finished test, list A 76, ends the step); a talk over with the
    /// message not delivered clears the said flag and it announces again. Otherwise the serial step says the arrival line on the run's first update
    /// and the campaign's announcement (<see cref="SendAnnouncements"/>). Writes its own slot only.
    /// </summary>
    void ActAnnounce(World world, int slot, AiMind mind)
    {
        Become(world, slot, CharacterTask.Idle);
        if (mind.Announced)
        {
            if (_dialogue?.SaysNothing(world.Characters.IdOf(slot)) == false || MessageDelivered(world, slot)) return;

            mind.Announced = false;
        }

        mind.AnnounceAsk = true;
        PostSlot(_announceMailbox, slot);
        Interlocked.Exchange(ref _announcing, 1);
    }

    /// <summary>
    /// The announcements the thinks asked for (serial, slot order): each asker's arrival line on its run's first update, then its campaign's
    /// <c>dialog announcement</c> when its rules let it (<see cref="PopulationSystem.Announce"/>), which marks the run's line said. An asker whose
    /// campaign's announcement is over (<see cref="PopulationSystem.AnnouncementOver"/>) says neither.
    /// </summary>
    void SendAnnouncements(World world)
    {
        if (!_announceMailbox.Drain(_requestSlots)) return;

        var table = world.Characters;
        var population = world.SystemOf<PopulationSystem>();
        for (int k = 0; k < _requestSlots.Count; k++)
        {
            int s = _requestSlots[k];
            if ((uint)s >= (uint)table.HighWater || table.Cold(s) is not { Ai: { AnnounceAsk: true } mind }) continue;

            mind.AnnounceAsk = false;

            // The original's leader did not announce again once delivered, before the war manager ended the wait and the next package took over
            // (Observed, #1735; why is not worked out), where Meitou's think takes 129 up anew within ticks.
            if (population?.AnnouncementOver(world, table.IdOf(s)) == true) continue;

            bool arrival = !mind.ArrivalSaid;
            mind.ArrivalSaid = true;
            if (population?.Announce(world, table.IdOf(s), arrival) == true) mind.Announced = true;
        }
    }

    #endregion
}
