using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// The server's bar recruit replenishment (<c>--bar-recruit-respawn</c>, <see cref="World.BarRecruitRespawnHours"/>; Meitou, not in the original,
/// where bar squads spawn once per town and never refill; docs/simulation.md "Bar recruit respawn"): a living non-player town whose non-unique bar
/// squads have been depleted for that many game hours spawns fresh squads up to its original bar counts.
/// <list type="bullet">
/// <item>Its clock is the town's (<see cref="SitePools.BarRecruitsSince"/>, saved): it starts at the roam check that first finds a loaded town
/// short of generic bar squads and clears once all counts are full or replenished.</item>
/// <item>A squad whose template picks its recruit from a <c>choosefrom list</c> (a recruit and the bar patrons with it, as the Empire's) is short
/// once that pick is gone: the patrons left behind cannot be hired, so the squad gets a new recruit instead of counting as full.</item>
/// <item>Animal-only templates (such as Lost Town's Megacrab or farm animals) and templates naming any unique character or animal (<c>unique</c>
/// flag across leader, squad, squad2, animals or animals2) are skipped so unique recruits remain governed by <see cref="BossRespawn"/>.</item>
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
    /// Cached <see cref="IsMercenary"/> by squad template (immutable game data).
    /// </summary>
    readonly Dictionary<string, bool> _mercenary = new(StringComparer.Ordinal);
    /// <summary>
    /// The bar squad templates read so far, by record id (immutable game data).
    /// </summary>
    readonly Dictionary<string, SquadTemplate> _templates = new(StringComparer.Ordinal);
    /// <summary>
    /// Cached check of whether a character record in a bar squad template has a recruitment dialogue action (immutable game data).
    /// </summary>
    readonly Dictionary<(string RecordId, string TemplateId, bool Leader), bool> _canRecruit = new();
    /// <summary>
    /// The living pinned platoons of each town, by site, as this step found them: one walk for all the towns. A town's replenishing changes only its
    /// own, after they were read.
    /// </summary>
    ILookup<int, Platoon>? _townPlatoons;

    /// <summary>
    /// Checks every loaded living non-player town in site order: despawns expired unhired generic bar recruits when
    /// <see cref="World.BarRecruitDespawnHours"/> is set, clears the town's replenishment clock while generic bar squads are full, starts the clock
    /// when depleted, and replenishes missing generic bar squads once <see cref="World.BarRecruitRespawnHours"/> have elapsed.
    /// </summary>
    internal void Step(World world)
    {
        double respawnHours = world.BarRecruitRespawnHours;
        double despawnHours = world.BarRecruitDespawnHours;
        if (respawnHours <= 0 && despawnHours <= 0) return;

        _townPlatoons = world.Platoons.All.Where(IsTownPlatoon).ToLookup(p => p.Origin);
        for (int i = 0; i < data.Sites.Count; i++)
        {
            if (!population.TownLoaded(i) || population.PoolsOf(i) is not { Started: true, Ded: false } pools) continue;

            var site = data.Sites[i];
            int townFaction = site.Town.Faction is { } fid ? data.FactionIndex(fid) : -1;
            if (townFaction < 0 || data.IsPlayerFaction(world, townFaction)) continue;

            var townFactionRecord = data.FactionRecord(townFaction);
            var barEntries = PopulationSystem.BarEntries(site.Town, townFactionRecord);
            if (barEntries.Count == 0) continue;

            if (despawnHours > 0) DespawnExpired(world, site, barEntries, despawnHours);
            if (respawnHours <= 0) continue;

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

            if (world.GameHours - pools.BarRecruitsSince < respawnHours) continue;

            Replenish(world, site, missing);
            pools.BarRecruitsSince = -1;
        }
    }

    /// <summary>
    /// Stamps unhired generic bar recruits in <paramref name="site"/> on first sight and despawns any that remain unhired and idle after
    /// <paramref name="despawnHours"/> game hours so their slot opens for replenishment. One with a player's character near waits, so nobody
    /// vanishes before a player's eyes or out of a talk.
    /// </summary>
    void DespawnExpired(World world, TownSite site, List<RecordLink> barEntries, double despawnHours)
    {
        Dictionary<string, SquadTemplate>? generic = null;
        foreach (var entry in barEntries)
        {
            if (data.Db.Find(entry.Id) is not { } record || !IsGenericBarTemplate(record) || IsMercenary(record)) continue;

            (generic ??= new(StringComparer.Ordinal))[record.StringId] = TemplateOf(record);
        }

        if (generic is null) return;

        int despawned = 0;
        var table = world.Characters;
        foreach (var squad in LivingSquads(world, site.Index))
        {
            if (!generic.TryGetValue(squad.TemplateId, out var template)) continue;

            for (int m = squad.Members.Count - 1; m >= 0; m--)
            {
                var id = squad.Members[m];
                if (!table.TryResolveNext(id, out int slot) || !table.Next[slot].Alive) continue;
                if (table.Cold(slot) is not { IsPlayer: false, DiedTick: < 0 } cold) continue;
                if (!IsGenericRecruit(cold, squad, template, cold.Role == (int)SquadRole.Leader)) continue;

                if (cold.BarRecruitSince < 0)
                {
                    cold.BarRecruitSince = world.GameHours;
                    continue;
                }

                if (world.GameHours - cold.BarRecruitSince < despawnHours) continue;
                if (!NpcRedress.Ready(cold) || !cold.Carrying.IsNone) continue;
                if (PopulationSystem.PlayerNear(world, table.Next[slot].Position, NpcRedress.NearRange)) continue;

                population.DespawnBarRecruit(world, site.Index, squad, id, PlatoonOf(site.Index, squad.Id));
                despawned++;
                if (world.Squads.Find(squad.Id) is null) break;
            }
        }

        if (despawned > 0) population.Log($"{site.Town.Name}: despawned {despawned} expired bar recruit(s)");
    }

    /// <summary>
    /// Whether <paramref name="cold"/> is a non-unique hireable recruit of generic bar <paramref name="template"/>.
    /// </summary>
    bool IsGenericRecruit(CharacterCold cold, Squad squad, SquadTemplate template, bool isLeader)
    {
        if (data.Db.Find(cold.RecordId) is not { } record || UniqueCharacters.IsUnique(record)) return false;
        if (PicksFromChooseFrom(template) && !template.ChooseFrom.Any(e => e.Id == cold.RecordId)) return false;

        return CanRecruit(cold.RecordId, squad.TemplateId, isLeader);
    }

    /// <summary>
    /// Whether squad template <paramref name="record"/> is a mercenary band: its leader's talk hires the whole squad for a time
    /// (<see cref="Data.Gameplay.Dialogue.DialogueSet.OffersContract"/>).
    /// </summary>
    bool IsMercenary(GameRecord record)
    {
        if (_mercenary.TryGetValue(record.StringId, out bool cached)) return cached;

        return _mercenary[record.StringId] = TemplateOf(record).Leader is { } leader
            && data.Dialogue.SetFor(leader.Id, record.StringId, true, false, false).OffersContract();
    }

    /// <summary>
    /// Whether a character of <paramref name="recordId"/> in <paramref name="templateId"/> has a join-squad dialogue action.
    /// </summary>
    bool CanRecruit(string recordId, string templateId, bool isLeader)
    {
        var key = (recordId, templateId, isLeader);
        if (_canRecruit.TryGetValue(key, out bool cached)) return cached;

        var set = data.Dialogue.SetFor(recordId, templateId, isLeader, false, false);
        bool recruitable = set.HasEffect(DialogueActions.JoinSquadWithEdit) || set.HasEffect(DialogueActions.JoinSquadFast);
        _canRecruit[key] = recruitable;
        return recruitable;
    }

    /// <summary>
    /// The loaded town platoon for <paramref name="squadId"/> in <paramref name="siteIndex"/>, or null when none.
    /// </summary>
    Platoon? PlatoonOf(int siteIndex, int squadId)
    {
        foreach (var p in _townPlatoons![siteIndex])
        {
            if (p.State == PlatoonState.Loaded && p.SquadId == squadId) return p;
        }

        return null;
    }

    /// <summary>
    /// What a generic bar entry lacks: <paramref name="Needed"/> squads of template <paramref name="Record"/>, and a new recruit in each of the
    /// squads <paramref name="Hired"/>.
    /// </summary>
    readonly record struct Shortage(GameRecord Record, int Needed, List<Squad> Hired);

    /// <summary>
    /// What the generic bar entries of <paramref name="site"/> lack, or null when each is at or above its rolled count with its recruits there.
    /// </summary>
    List<Shortage>? MissingGeneric(World world, TownSite site, List<RecordLink> barEntries)
    {
        List<Squad>? living = null;
        Dictionary<string, int>? liveCounts = null;
        List<Shortage>? missing = null;

        for (int e = 0; e < barEntries.Count; e++)
        {
            if (data.Db.Find(barEntries[e].Id) is not { } record || !IsGenericBarTemplate(record)) continue;

            int target = PopulationSystem.BarCount(barEntries[e].V0, barEntries[e].V1, world.Seed,
                Rng.Mix(SeedSalts.BarSquad ^ (ulong)site.Index << 40 ^ (ulong)e << 20 ^ 0xFFFFF));
            if (target <= 0) continue;

            living ??= LivingSquads(world, site.Index);
            liveCounts ??= CountLiveTownSquads(living, site.Index);
            int needed = Math.Max(0, target - liveCounts.GetValueOrDefault(record.StringId));
            var hired = HiredOut(world, living, record);
            if (needed == 0 && hired.Count == 0) continue;

            (missing ??= []).Add(new Shortage(record, needed, hired));
        }

        return missing;
    }

    /// <summary>
    /// The squads of template <paramref name="record"/> among a town's <paramref name="living"/> ones whose recruit is gone: the template picks one
    /// from its <c>choosefrom list</c> and no living member is of a record on it. Empty for a template that always picks nobody.
    /// </summary>
    List<Squad> HiredOut(World world, List<Squad> living, GameRecord record)
    {
        var hired = new List<Squad>();
        var template = TemplateOf(record);
        if (!PicksFromChooseFrom(template)) return hired;

        foreach (var squad in living)
        {
            if (squad.TemplateId != record.StringId || HasLivingNpc(world.Characters, squad, template.ChooseFrom)) continue;

            hired.Add(squad);
        }

        return hired;
    }

    /// <summary>
    /// Counts living non-player squads in town <paramref name="siteIndex"/> by template id: its <paramref name="living"/> squads in the world and its
    /// platoons out of it.
    /// </summary>
    Dictionary<string, int> CountLiveTownSquads(List<Squad> living, int siteIndex)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var squad in living) Count(squad.TemplateId);

        foreach (var p in _townPlatoons![siteIndex])
        {
            if (p.State == PlatoonState.Loaded || p.TemplateId.Length == 0) continue;
            if (p.Stored is { HomeBuilding: not null }) continue;

            Count(p.TemplateId);
        }

        return counts;

        void Count(string templateId) => counts[templateId] = counts.GetValueOrDefault(templateId) + 1;
    }

    /// <summary>
    /// The squads without a home in the world of town <paramref name="siteIndex"/> that have a living non-player member: those the town made
    /// (<see cref="PopulationSystem.TownSquads"/>) and those its platoons brought back, from a save or an unload, which that list does not name.
    /// </summary>
    List<Squad> LivingSquads(World world, int siteIndex)
    {
        var squads = new List<Squad>();
        var seen = new HashSet<int>();

        foreach (int squadId in population.TownSquads(siteIndex)) Add(squadId);

        foreach (var p in _townPlatoons![siteIndex])
        {
            if (p.State == PlatoonState.Loaded) Add(p.SquadId);
        }

        return squads;

        void Add(int squadId)
        {
            if (!seen.Add(squadId) || world.Squads.Find(squadId) is not { Dead: false, HomeBuilding: null, TemplateId.Length: > 0 } squad) return;
            if (HasLivingNpc(world.Characters, squad)) squads.Add(squad);
        }
    }

    /// <summary>
    /// Whether platoon <paramref name="p"/> is a living pinned one of its <see cref="Platoon.Origin"/> town.
    /// </summary>
    static bool IsTownPlatoon(Platoon p) => p is { Dead: false, Pinned: true, Wild: false };

    /// <summary>
    /// The squad template of <paramref name="record"/>, read once.
    /// </summary>
    SquadTemplate TemplateOf(GameRecord record)
    {
        if (!_templates.TryGetValue(record.StringId, out var template)) _templates[record.StringId] = template = SquadTemplate.From(record);

        return template;
    }

    /// <summary>
    /// Whether <paramref name="squad"/> has at least one living non-player member, of a record in <paramref name="among"/> when given.
    /// </summary>
    static bool HasLivingNpc(CharacterTable table, Squad squad, IReadOnlyList<RecordLink>? among = null)
    {
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || !table.Next[slot].Alive) continue;
            if (table.Cold(slot) is not { IsPlayer: false, DiedTick: < 0 } cold) continue;
            if (among is null || among.Any(entry => entry.Id == cold.RecordId)) return true;
        }

        return false;
    }

    /// <summary>
    /// Spawns each missing generic bar squad in <paramref name="site"/> with fresh per-tick RNG keys, and a new recruit in each squad that lost its
    /// own.
    /// </summary>
    void Replenish(World world, TownSite site, List<Shortage> missing)
    {
        int spawned = 0;
        int attempt = 0;
        foreach (var (record, needed, hired) in missing)
        {
            var template = TemplateOf(record);
            foreach (var squad in hired) AddRecruit(world, squad, template);

            for (int k = 0; k < needed; k++)
            {
                ulong key = Rng.Mix(SeedSalts.BarSquad ^ (ulong)world.Tick ^ (ulong)site.Index << 20 ^ (uint)attempt++);
                if (population.SpawnBarSquad(world, site, template, key) is not null) spawned++;
            }
        }

        if (spawned > 0) population.Log($"{site.Town.Name}: replenished {spawned} bar squad(s)");
    }

    /// <summary>
    /// A new recruit for <paramref name="squad"/>, picked as the template's own is (<see cref="SquadFactory.WeightedPick"/>) but never a unique
    /// (<see cref="BossRespawn"/> brings those back), leading it when the template names no leader, as the first one did.
    /// </summary>
    void AddRecruit(World world, Squad squad, SquadTemplate template)
    {
        ulong key = Rng.Mix(SeedSalts.BarSquad ^ (ulong)world.Tick << 20 ^ (uint)squad.Id);
        ulong counter = 0;
        ulong Next() => Rng.Hash(world.Seed, key, RngPurpose.Spawn, counter++);
        bool Barred(string id) =>
            data.Db.Find(id) is not { } record || UniqueCharacters.IsUnique(record) || SquadFactory.Gated(data.Db, population.States, id);

        if (SquadFactory.WeightedPick(template.ChooseFrom, Barred, Next) is not { } pick) return;

        var role = template.Leader is null ? SquadRole.Leader : SquadRole.Squad1;
        population.AdoptSaved(world, squad);
        var recruit = population.SpawnResident(world, squad, pick, role,
            spawnKind: CharacterSpawnKind.BarRecruitRespawn, isRespawn: true);
        if (role == SquadRole.Leader) squad.Leader = recruit;
    }

    /// <summary>
    /// Whether <paramref name="record"/> is a generic non-unique bar squad template with character entries eligible for bar recruit management.
    /// </summary>
    bool IsGenericBarTemplate(GameRecord record) => SquadFactory.IsTemplate(record) && !HasUnique(record) && HasCharacters(record);

    /// <summary>
    /// Whether squad template <paramref name="record"/> spawns any non-animal characters (leader, squad, squad2, or choosefrom list). Animal-only
    /// bar squads (such as Lost Town's Megacrab or farm animals) are not bar recruits and must never replenish here.
    /// </summary>
    bool HasCharacters(GameRecord record)
    {
        var template = TemplateOf(record);
        return template.Leader is not null || template.Squad.Count > 0 || template.Squad2.Count > 0 || PicksFromChooseFrom(template);
    }

    /// <summary>
    /// Whether <paramref name="template"/> picks any character from its <c>choosefrom list</c> (a positive minimum or maximum random char count).
    /// </summary>
    static bool PicksFromChooseFrom(SquadTemplate template) =>
        template.ChooseFrom.Count > 0 && (template.NumRandomChars > 0 || template.NumRandomCharsMax > 0);

    /// <summary>
    /// Whether squad template <paramref name="record"/> names any unique character or animal in its leader, squad, squad2, animals or animals2
    /// lists.
    /// </summary>
    bool HasUnique(GameRecord record)
    {
        if (_hasUnique.TryGetValue(record.StringId, out bool cached)) return cached;

        bool unique = AnyUnique(record.GetReferences("leader"))
            || AnyUnique(record.GetReferences("squad"))
            || AnyUnique(record.GetReferences("squad2"))
            || AnyUnique(record.GetReferences("animals"))
            || AnyUnique(record.GetReferences("animals2"));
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
