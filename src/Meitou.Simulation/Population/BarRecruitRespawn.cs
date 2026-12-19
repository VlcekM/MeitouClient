using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// The server's bar recruit replenishment (<c>--bar-recruit-respawn</c>, <see cref="World.BarRecruitRespawnHours"/>; Meitou, not in the original,
/// where bar squads spawn once per town and never refill; docs/simulation.md "Bar recruit respawn"): a living non-player town whose non-unique bar
/// squads have been depleted for that many game hours spawns fresh squads up to its original bar counts.
/// <list type="bullet">
/// <item>Its clock is the town's (<see cref="SitePools.BarRecruitsSince"/>, saved): it starts at the roam check that first finds a loaded town
/// short of generic bar squads and clears once all counts are full or replenished.</item>
/// <item>Templates naming any unique character (<c>unique</c> flag on a leader or squad member) are skipped so unique recruits remain governed by
/// <see cref="BossRespawn"/>.</item>
/// </list>
/// Runs on the population's roam check, serial.
/// </summary>
internal sealed class BarRecruitRespawn(PopulationSystem population, PopulationData data)
{
    /// <summary>
    /// Cached check of whether a squad template names any unique character (immutable game data).
    /// </summary>
    readonly Dictionary<string, bool> _hasUnique = new(StringComparer.Ordinal);

    /// <summary>
    /// Checks every loaded living non-player town in site order: clears its clock while generic bar squads are full, starts the clock when depleted,
    /// and replenishes missing generic bar squads once <see cref="World.BarRecruitRespawnHours"/> have elapsed.
    /// </summary>
    internal void Step(World world)
    {
        double hours = world.BarRecruitRespawnHours;
        if (hours <= 0) return;

        for (int i = 0; i < data.Sites.Count; i++)
        {
            if (!population.TownLoaded(i) || population.PoolsOf(i) is not { Started: true, Ded: false } pools) continue;

            var site = data.Sites[i];
            int townFaction = site.Town.Faction is { } fid ? data.FactionIndex(fid) : -1;
            if (townFaction < 0 || data.IsPlayerFaction(world, townFaction)) continue;

            var townFactionRecord = data.FactionRecord(townFaction);
            var barEntries = PopulationSystem.BarEntries(site.Town, townFactionRecord);
            if (barEntries.Count == 0) continue;

            var missing = MissingGeneric(world, site, barEntries);
            if (missing is null)
            {
                pools.BarRecruitsSince = -1;
                continue;
            }

            if (pools.BarRecruitsSince < 0)
            {
                pools.BarRecruitsSince = world.GameHours;
                continue;
            }

            if (world.GameHours - pools.BarRecruitsSince < hours) continue;

            Replenish(world, site, missing);
            pools.BarRecruitsSince = -1;
        }
    }

    /// <summary>
    /// Missing generic bar squad counts for <paramref name="site"/> (template record and how many to spawn), or null when every generic bar entry
    /// is at or above its rolled count.
    /// </summary>
    List<(GameRecord Record, int Needed)>? MissingGeneric(World world, TownSite site, List<RecordLink> barEntries)
    {
        Dictionary<string, int>? liveCounts = null;
        List<(GameRecord Record, int Needed)>? missing = null;

        for (int e = 0; e < barEntries.Count; e++)
        {
            if (data.Db.Find(barEntries[e].Id) is not { } record || !SquadFactory.IsTemplate(record) || HasUnique(record)) continue;

            int target = PopulationSystem.BarCount(barEntries[e].V0, barEntries[e].V1, world.Seed,
                Rng.Mix(SeedSalts.BarSquad ^ (ulong)site.Index << 40 ^ (ulong)e << 20 ^ 0xFFFFF));
            if (target <= 0) continue;

            liveCounts ??= CountLiveTownSquads(world, site.Index);
            int current = liveCounts.GetValueOrDefault(record.StringId);
            if (current >= target) continue;

            (missing ??= []).Add((record, target - current));
        }

        return missing;
    }

    /// <summary>
    /// Counts living non-player squads in town <paramref name="siteIndex"/> by template id (loaded squads plus unloaded non-dead pinned platoons).
    /// </summary>
    Dictionary<string, int> CountLiveTownSquads(World world, int siteIndex)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var countedSquads = new HashSet<int>();
        var table = world.Characters;

        foreach (int squadId in population.TownSquads(siteIndex))
        {
            if (world.Squads.Find(squadId) is not { Dead: false, HomeBuilding: null } squad || squad.TemplateId.Length == 0) continue;
            if (!HasLivingNpc(table, squad)) continue;

            countedSquads.Add(squad.Id);
            counts[squad.TemplateId] = counts.GetValueOrDefault(squad.TemplateId) + 1;
        }

        foreach (var p in world.Platoons.All)
        {
            if (p.Dead || !p.Pinned || p.Wild || p.Origin != siteIndex || p.TemplateId.Length == 0) continue;
            if (p.Stored is { HomeBuilding: not null }) continue;
            if (p.State == PlatoonState.Loaded && countedSquads.Contains(p.SquadId)) continue;
            if (p.State == PlatoonState.Loaded && (world.Squads.Find(p.SquadId) is not { } sq || !HasLivingNpc(table, sq))) continue;

            counts[p.TemplateId] = counts.GetValueOrDefault(p.TemplateId) + 1;
        }

        return counts;
    }

    /// <summary>
    /// Whether <paramref name="squad"/> has at least one living non-player member.
    /// </summary>
    static bool HasLivingNpc(CharacterTable table, Squad squad)
    {
        foreach (var id in squad.Members)
        {
            if (table.TryResolveNext(id, out int slot) && table.Next[slot].Alive && table.Cold(slot) is { IsPlayer: false, DiedTick: < 0 })
                return true;
        }

        return false;
    }

    /// <summary>
    /// Spawns each missing generic bar squad in <paramref name="site"/> with fresh per-tick RNG keys.
    /// </summary>
    void Replenish(World world, TownSite site, List<(GameRecord Record, int Needed)> missing)
    {
        int spawned = 0;
        foreach (var (record, needed) in missing)
        {
            var template = SquadTemplate.From(record);
            for (int k = 0; k < needed; k++)
            {
                ulong key = Rng.Mix(SeedSalts.BarSquad ^ (ulong)world.Tick ^ (ulong)site.Index << 20 ^ (uint)spawned);
                if (population.SpawnBarSquad(world, site, template, key) is not null) spawned++;
            }
        }

        if (spawned > 0) population.Log($"{site.Town.Name}: replenished {spawned} bar squad(s)");
    }

    /// <summary>
    /// Whether squad template <paramref name="record"/> names any unique character or animal in its leader or squad lists.
    /// </summary>
    bool HasUnique(GameRecord record)
    {
        if (_hasUnique.TryGetValue(record.StringId, out bool cached)) return cached;

        bool unique = AnyUnique(record.GetReferences("leader")) || AnyUnique(record.GetReferences("squad"));
        _hasUnique[record.StringId] = unique;
        return unique;
    }

    /// <summary>
    /// Whether any reference in <paramref name="refs"/> points to a unique character or animal record.
    /// </summary>
    bool AnyUnique(IReadOnlyList<GameReference>? refs)
    {
        if (refs is null) return false;

        foreach (var r in refs)
        {
            if (data.Db.Find(r.TargetStringId) is { } target && target.GetBool("unique")) return true;
        }

        return false;
    }
}
