using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// Reconcile one loaded town per population sweep against its seeded resident rolls.
/// </summary>
internal sealed class TownReplenishment(PopulationSystem population, PopulationData data, ShopVendorRespawn vendors, BossRespawn bosses)
{
    /// <summary>
    /// Next town to consider, wrapping at the end of the site list.
    /// </summary>
    int _next;

    /// <summary>
    /// A planned squad and the live squad taking its place, if any.
    /// </summary>
    sealed class Household(TownBuilding home, SquadTemplate template, IReadOnlyList<SquadPlan> slaves, Squad? squad)
    {
        /// <summary>
        /// Assigned building.
        /// </summary>
        internal TownBuilding Home { get; } = home;

        /// <summary>
        /// Includes the host faction for housemates.
        /// </summary>
        internal SquadTemplate Template { get; } = template;

        /// <summary>
        /// The slave squads a lost squad's new one comes with.
        /// </summary>
        internal IReadOnlyList<SquadPlan> Slaves { get; } = slaves;

        /// <summary>
        /// Shared by all posts, including those filled after recreating a lost squad.
        /// </summary>
        internal Squad? Squad { get; set; } = squad;
    }

    /// <summary>
    /// One absent member of the planned roster.
    /// </summary>
    readonly record struct Vacancy(Household Household, MemberPlan Member);

    /// <summary>
    /// Leave ruined towns and unfinished loads alone.
    /// </summary>
    internal void Step(World world)
    {
        if (world.Settings.Server is not { } rules) return;

        var mode = world.Players.Mode;
        if (rules.PoliceRespawnFor(mode) <= 0 && rules.TownGuardRespawnFor(mode) <= 0 && rules.CivilianRespawnFor(mode) <= 0) return;

        for (int n = 0; n < data.Sites.Count; n++)
        {
            if (_next >= data.Sites.Count) _next = 0;
            var site = data.Sites[_next++];
            if (!population.TownLoaded(site.Index) || population.OverridePending(site.Index)) continue;
            if (population.PoolsOf(site.Index) is not { Started: true, Ded: false } pools) continue;
            if (world.Saved?.UnplacedResidents.Contains(site.Index) == true) continue;

            Reconcile(world, site, rules, pools);
            return;
        }
    }

    /// <summary>
    /// Each role has a separate town clock. Civilians return one at a time.
    /// </summary>
    void Reconcile(World world, TownSite site, ServerScaling rules, SitePools pools)
    {
        var police = new List<Vacancy>();
        var guards = new List<Vacancy>();
        var civilians = new List<Vacancy>();
        foreach (var vacancy in Missing(world, site))
        {
            var member = vacancy.Member;
            if (bosses.PoliceDesk(world, member.RecordId, vacancy.Household.Template.Id, member.Role))
            {
                police.Add(vacancy);
                continue;
            }

            var kind = CharacterAssembly.NpcClassOf(data.Db.Find(member.RecordId));
            if (kind == FundamentalType.Civilian) civilians.Add(vacancy);
            else if (ComesWithGuards(kind)) guards.Add(vacancy);
        }

        var mode = world.Players.Mode;
        pools.PoliceSince = Fill(world, site, police, pools.PoliceSince, rules.PoliceRespawnFor(mode));
        pools.GuardSince = Fill(world, site, guards, pools.GuardSince, rules.TownGuardRespawnFor(mode));
        pools.CivilianSince = Fill(world, site, civilians, pools.CivilianSince, rules.CivilianRespawnFor(mode), gradual: true);
    }

    /// <summary>
    /// Whether a resident of this <c>NPC class</c> comes back with the guards: everybody but civilians, who have a clock of their own, traders (the
    /// vendor respawn's), slaves and bandits. The thieves' guilds, slavers' camps and Shek homes are of the other classes (#4486).
    /// </summary>
    static bool ComesWithGuards(FundamentalType kind) => kind is FundamentalType.LawEnforcement or FundamentalType.Military or FundamentalType.None
        or FundamentalType.Diplomat or FundamentalType.Slaver or FundamentalType.Adventurer;

    /// <summary>
    /// Pair each planned household once, including multiple squads of the same template in one building.
    /// </summary>
    IEnumerable<Vacancy> Missing(World world, TownSite site)
    {
        var admit = data.ResidentAdmit(site.Index, data.PlayerFactionAt(world, site.Index));
        var homes = population.ResidentHomesOf(world, site, population.TownFaction(site), admit);
        var present = new List<Squad>();
        foreach (var squad in world.Squads.All)
        {
            if (squad.Town == site.Index && squad.HomeBuilding is not null && bosses.IsHome(world, squad))
                present.Add(squad);
        }

        var pending = new HashSet<string>();
        foreach (var p in world.Platoons.All)
        {
            if (p.Origin != site.Index || !p.Pinned) continue;
            if (p.Regenerate || p.State != PlatoonState.Loaded && !p.Dead) pending.Add(p.TemplateId);
        }

        foreach (var (home, template, key) in population.ResidentPlans(site, homes, world.Seed))
        {
            if (pending.Contains(template.Id) || world.Fixtures.IsDestroyed(home) || data.KeepsResidentsOut(world, site.Index, home.Key)) continue;
            if (admit?.Invoke(template) == false) continue;
            int faction = data.SpawnFactionOf(template, data.FactionOfSite(site.Index));
            if (faction < 0 || data.IsPlayerFaction(world, faction)) continue;

            // A wiped squad stays in the world until its town unloads, beside the one the vendor respawn made since: the living one comes first.
            var housed = present.FindAll(s => s.TemplateId == template.Id && s.HomeBuilding?.Key == home.Key);
            var squad = housed.Find(s => !PopulationSystem.AllDead(world, s)) ?? housed.FirstOrDefault();
            if (squad is not null) present.Remove(squad);

            var plan = SquadFactory.Plan(data.Db, template, population.Settings.SquadSizeMultiplier, world.Seed, key, population.States);

            // A police chief trades in his talk too, but his station is no shop: the vendor respawn never fills it.
            bool isTrader = template.IsTrader || vendors.KeepsTrader(world, template.Id)
                && !plan.Members.Any(m => bosses.PoliceDesk(world, m.RecordId, template.Id, m.Role));
            if (isTrader && squad is null) continue;

            var household = new Household(home, template, plan.Slaves, squad);
            foreach (var member in Deficit(world, plan, squad))
            {
                if (isTrader && vendors.IsVendorPost(world, template.Id, member.RecordId)) continue;
                yield return new Vacancy(household, member);
            }
        }
    }

    /// <summary>
    /// Count living members, including incapacitated and captive residents. Random alternatives count toward the same population cap. A record the
    /// squad always has (its leader, a post in its lists) is missing when none of it lives, however many others do: the squad may have been rolled
    /// larger than the plan is now, and a chief is not made up for by one more guard.
    /// </summary>
    IEnumerable<MemberPlan> Deficit(World world, SquadPlan plan, Squad? squad)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int room = plan.Members.Count;
        if (squad is not null)
        {
            foreach (var id in squad.Members)
            {
                if (PopulationSystem.NotDead(world, id) is not { } cold) continue;

                counts[cold.RecordId] = counts.GetValueOrDefault(cold.RecordId) + 1;
                room--;
            }
        }

        foreach (var member in plan.Members)
        {
            if (counts.GetValueOrDefault(member.RecordId) > 0)
            {
                counts[member.RecordId]--;
                continue;
            }

            if (room <= 0 && (counts.ContainsKey(member.RecordId) || plan.Template.ChooseFrom.Any(c => c.Id == member.RecordId))) continue;
            if (member.IsAnimal || data.Db.Find(member.RecordId) is not { } record || UniqueCharacters.IsUnique(record)) continue;
            if (SquadFactory.Gated(data.Db, population.States, member.RecordId)) continue;

            // Over the plan only one of the record comes, not each the plan has.
            if (room <= 0) counts[member.RecordId] = 0;
            room--;
            yield return member;
        }
    }

    /// <summary>
    /// Forget resolved shortages. Restart the civilian wait when more residents are still needed.
    /// </summary>
    double Fill(World world, TownSite site, List<Vacancy> gaps, double since, float hours, bool gradual = false)
    {
        if (hours <= 0 || gaps.Count == 0) return -1;
        if (since < 0) return world.GameHours;
        if (world.GameHours - since < hours) return since;

        foreach (var gap in gaps)
        {
            if (!Replace(world, site, gap)) continue;
            if (gradual) return gaps.Count > 1 ? world.GameHours : -1;
        }

        return -1;
    }

    /// <summary>
    /// Start a missing squad with just the eligible member, and its slaves if it keeps any. Later arrivals join the same squad. A police chief taken from the squad alive (in a
    /// cage elsewhere) does not come back to the post he is replaced at, as a shop's vendor does not.
    /// </summary>
    bool Replace(World world, TownSite site, Vacancy gap)
    {
        var (household, member) = gap;
        if (household.Squad is not { } squad)
        {
            household.Squad = population.SpawnTownSquad(world, site, household.Template, household.Home,
                CharacterSpawnKind.PlatoonRegenerate, isRespawn: true, resident: member, slaves: household.Slaves);
            return household.Squad is not null;
        }

        population.AdoptSaved(world, squad);
        if (bosses.PoliceDesk(world, member.RecordId, household.Template.Id, member.Role))
            ShopVendorRespawn.RetireAway(world, squad, [new VendorPost(member.RecordId, member.Role)]);

        population.SpawnResident(world, squad, member.RecordId, member.Role, atHome: true,
            spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true);
        return true;
    }
}
