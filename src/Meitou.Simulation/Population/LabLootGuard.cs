using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// Dedicated server rule (<c>--guard-lab-loot</c>, <see cref="World.GuardLabLoot"/>; docs/simulation.md "Loot respawn") tying a guarded lab's
/// container refill (<see cref="Trading.HomeRefill"/>) to the return of its spider defenders. When a lab refill is due, waits until all players
/// leave the site, then restores missing non-unique spider defenders from the original resident plan before exposing fresh loot; defers the refill
/// if defenders cannot be restored.
/// </summary>
internal sealed class LabLootGuard(PopulationSystem population, PopulationData data, BossRespawn bosses)
{
    #region Scope

    /// <summary>
    /// Base-game TOWN record IDs of the guarded labs (Ancient Labs, Swamped Lab, Infested Lab; verified in <c>rebirth.mod</c>).
    /// </summary>
    static readonly HashSet<string> GuardedTowns = new(StringComparer.Ordinal)
    {
        "51398-rebirth.mod",   // Ancient Labs
        "51383-rebirth.mod",   // Swamped Lab
        "51400-rebirth.mod",   // Infested Lab
    };

    /// <summary>
    /// Base-game SQUAD_TEMPLATE record IDs of the lab spider defenders (verified in <c>rebirth.mod</c>).
    /// </summary>
    static readonly HashSet<string> GuardedSquads = new(StringComparer.Ordinal)
    {
        "51397-rebirth.mod",   // Ancient Lab n.3 (Security Spider)
        "51399-rebirth.mod",   // Ancient Lab n.4 spiders (Blood Spider)
        "51401-rebirth.mod",   // Ancient Lab n.5 empty spiders (Blood Spider)
    };

    /// <summary>
    /// Base-game RACE record IDs of spider animals (Robot Guard Spider, Small Spider, Spider; verified in <c>rebirth.mod</c>).
    /// </summary>
    static readonly HashSet<string> SpiderRaces = new(StringComparer.Ordinal)
    {
        "48689-rebirth.mod",   // Robot Guard Spider
        "50641-rebirth.mod",   // Small Spider
        "43870-rebirth.mod",   // Spider
    };

    /// <summary>
    /// A planned lab defender household for one building.
    /// </summary>
    readonly record struct DefenderPlan(TownBuilding Home, SquadTemplate Template, ulong Key, SquadTemplate Host);

    /// <summary>
    /// Whether <paramref name="member"/> is a non-unique spider animal record that is currently eligible under world states.
    /// </summary>
    bool IsEligibleSpider(MemberPlan member)
    {
        if (!member.IsAnimal) return false;
        if (data.Db.Find(member.RecordId) is not { Type: FcsRecordType.AnimalCharacter } record) return false;
        if (UniqueCharacters.IsUnique(record) || SquadFactory.Gated(data.Db, population.States, member.RecordId)) return false;

        foreach (var race in record.GetReferences("race"))
            if (SpiderRaces.Contains(race.TargetStringId)) return true;

        return false;
    }

    #endregion

    #region Refill

    /// <summary>
    /// Prepares a due home refill at <paramref name="home"/> of <paramref name="siteIndex"/>. Returns true when container refill may proceed
    /// (site is not a guarded lab, building has no guarded spider plan, or all missing spiders are now present); false to defer the refill while
    /// keeping the <see cref="Trading.HomeRefill"/> clock running across unloads and restarts.
    /// </summary>
    internal bool PrepareRefill(World world, int siteIndex, TownBuilding home)
    {
        if (!world.GuardLabLoot) return true;
        if (siteIndex < 0 || siteIndex >= data.Sites.Count) return true;

        var site = data.Sites[siteIndex];
        if (!GuardedTowns.Contains(site.Town.Id)) return true;

        var plans = PlannedDefenders(world, site, home);
        if (plans.Count == 0) return true;

        if (!SiteReady(world, site, home, out var pools)) return false;
        if (AnyPending(world, site.Index, plans)) return false;

        return RestoreAll(world, site, pools, plans);
    }

    /// <summary>
    /// Collects the active lab spider resident plans targeting <paramref name="home"/>, respecting world-state overrides and admit filters.
    /// </summary>
    List<DefenderPlan> PlannedDefenders(World world, TownSite site, TownBuilding home)
    {
        var plans = new List<DefenderPlan>();
        var admit = data.ResidentAdmit(site.Index, data.PlayerFactionAt(world, site.Index));
        var homes = population.ResidentHomesOf(world, site, population.TownFaction(site), admit);
        foreach (var (planHome, template, key, host) in population.ResidentPlans(site, homes, world.Seed))
        {
            if (planHome.Key != home.Key || !GuardedSquads.Contains(template.Id)) continue;
            if (admit?.Invoke(template) == false || !population.TemplateUsable(template.Id)) continue;

            plans.Add(new DefenderPlan(planHome, template, key, host));
        }

        return plans;
    }

    /// <summary>
    /// Whether the guarded lab site is loaded, started, has no pending overrides or saved resident placements, and has no players present.
    /// </summary>
    bool SiteReady(World world, TownSite site, TownBuilding home, out SitePools pools)
    {
        pools = null!;
        if (!population.TownLoaded(site.Index) || population.OverridePending(site.Index)) return false;
        if (world.Saved?.UnplacedResidents.Contains(site.Index) == true) return false;
        if (population.PoolsOf(site.Index) is not { Started: true } found) return false;
        if (world.Fixtures.IsDestroyed(home) || data.KeepsResidentsOut(world, site.Index, home.Key)) return false;
        if (PlayerAtSite(world, site, home)) return false;

        pools = found;
        return true;
    }

    /// <summary>
    /// Whether any living player-faction character is within the lab site's radius or near the lab building.
    /// </summary>
    static bool PlayerAtSite(World world, TownSite site, TownBuilding home)
    {
        float siteRange = MathF.Max(site.Radius, NpcRedress.NearRange);
        if (PopulationSystem.PlayerNear(world, site.Position, siteRange)) return true;

        return home.Resolved is { } resolved && PopulationSystem.PlayerNear(world, resolved.Position, NpcRedress.NearRange);
    }

    /// <summary>
    /// Whether any planned defender template already has an unloaded or regenerating pinned platoon at <paramref name="siteIndex"/>.
    /// </summary>
    static bool AnyPending(World world, int siteIndex, List<DefenderPlan> plans)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.Origin != siteIndex || !p.Pinned) continue;
            if (!p.Regenerate && (p.State == PlatoonState.Loaded || p.Dead)) continue;

            foreach (var plan in plans)
                if (p.TemplateId == plan.Template.Id) return true;
        }

        return false;
    }

    #endregion

    #region Restore

    /// <summary>
    /// Restores every missing non-unique spider across <paramref name="plans"/>; returns false if any defender cannot be restored.
    /// </summary>
    bool RestoreAll(World world, TownSite site, SitePools pools, List<DefenderPlan> plans)
    {
        var present = LivingHomeSquads(world, site.Index, plans[0].Home.Key);
        foreach (var defender in plans)
        {
            if (!RestoreHousehold(world, site, pools, defender, present)) return false;
        }

        return true;
    }

    /// <summary>
    /// Living home squads currently stationed in <paramref name="homeKey"/> at <paramref name="siteIndex"/>.
    /// </summary>
    List<Squad> LivingHomeSquads(World world, int siteIndex, string homeKey)
    {
        var squads = new List<Squad>();
        foreach (var squad in world.Squads.All)
        {
            if (squad.Town != siteIndex || squad.HomeBuilding?.Key != homeKey || squad.Dead) continue;
            if (bosses.IsHome(world, squad) && !PopulationSystem.AllDead(world, squad)) squads.Add(squad);
        }

        return squads;
    }

    /// <summary>
    /// Ensures one planned lab spider household has its full non-unique spider roster, counting living conscious and unconscious spiders.
    /// </summary>
    bool RestoreHousehold(World world, TownSite site, SitePools pools, DefenderPlan defender, List<Squad> present)
    {
        int faction = data.SpawnFactionOf(defender.Template, data.FactionOfSite(site.Index));
        if (faction < 0 || data.IsPlayerFaction(world, faction)) return false;

        var squad = present.Find(s => s.TemplateId == defender.Template.Id);
        if (squad is not null) present.Remove(squad);

        var plan = SquadFactory.Plan(data.Db, defender.Template, population.Settings.SquadSizeMultiplier, world.Seed, defender.Key,
            population.States);
        var missing = MissingSpiders(world, plan, squad);
        if (missing.Count == 0) return true;
        if (squad is null && population.OtherHousehold(world, site, defender.Home, defender.Host)) return false;

        int start = 0;
        if (squad is null)
        {
            squad = population.SpawnTownSquad(world, site, defender.Template, defender.Home,
                CharacterSpawnKind.PlatoonRegenerate, isRespawn: true, resident: missing[0]);
            if (squad is null) return false;

            start = 1;
        }
        else
        {
            population.AdoptSaved(world, squad);
        }

        for (int i = start; i < missing.Count; i++)
        {
            var id = population.SpawnResident(world, squad, missing[i].RecordId, missing[i].Role, atHome: true,
                spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true);
            if (id.IsNone) return false;
        }

        if (pools.Ded) pools.Ded = false;
        return true;
    }

    /// <summary>
    /// Non-unique spider members from <paramref name="plan"/> that are missing from <paramref name="squad"/> (living unconscious spiders count).
    /// </summary>
    List<MemberPlan> MissingSpiders(World world, SquadPlan plan, Squad? squad)
    {
        var (counts, room) = PopulationSystem.CountLiving(world, squad, plan.Members.Count);
        var missing = new List<MemberPlan>();
        foreach (var member in plan.Members)
        {
            if (PopulationSystem.MatchLiving(counts, member.RecordId)) continue;
            if (room <= 0 || !IsEligibleSpider(member)) continue;

            room--;
            missing.Add(member);
        }

        return missing;
    }

    #endregion
}
