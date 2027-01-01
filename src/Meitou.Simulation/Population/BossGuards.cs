using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// The members of one record a boss's guard squad is short of: <paramref name="Count"/> characters of CHARACTER <paramref name="Record"/> in
/// squad role <paramref name="Role"/>, the first <paramref name="Base"/> of them within the template's most (the rest are the boost's).
/// </summary>
internal readonly record struct GuardGap(Squad Squad, string Record, SquadRole Role, int Count, int Base);

/// <summary>
/// The server's boss guards (<c>--boss-guards</c>, <c>--boss-guard-respawn</c>; <see cref="World.BossGuardFactor"/>,
/// <see cref="World.BossGuardRespawnHours"/>; Meitou, not in the original, where a squad is made once at its template's size; docs/simulation.md
/// "Boss guards"): the guards of a living boss at home are brought to their template's most members times the factor, and made again up to it
/// once they have been under it for the respawn hours.
/// <list type="bullet">
/// <item>A boss at home: a unique that is alive (<see cref="UniqueEntry.Away"/> false), no player's, in a town's own NPC squad
/// (<see cref="BossRespawn.IsHome"/>) of a template that names it, with a home building, in its loaded town.</item>
/// <item>Its guard squads: that squad and the squads of its template's <c>housemates</c> in the same building; for a lone boss
/// (<see cref="Lone"/>: its template plans nobody else and has no housemates, and does not trade; the base game's Cat-Lon) every other
/// resident squad of its town and faction that does not trade. A guard squad with no one alive counts as gone, and one gone is made again
/// from its template in its building (<see cref="PopulationSystem.SpawnTownSquad"/>).</item>
/// <item>A guard squad's size: for each entry of its template's <c>squad</c>, <c>squad2</c>, <c>animals</c> and <c>animals2</c> that is no
/// unique, the entry's most (<see cref="SquadFactory.Most"/>) times the factor, rounded; the leader and the <c>choosefrom</c> picks stay as
/// made.</item>
/// <item>The clock is the boss's entry's (<see cref="UniqueEntry.GuardsBoosted"/>, <see cref="UniqueEntry.GuardsShortSince"/>, saved): the first
/// fill needs no wait; after it the look that first finds the guards short starts the wait, which ends when they are at size again or the boss
/// is away.</item>
/// </list>
/// Runs on the population look, serial, after the boss respawn; at most <see cref="PerLook"/> guards a look (a squad made again whole).
/// </summary>
internal sealed class BossGuards(PopulationSystem population, PopulationData data, BossRespawn bosses, ShopVendorRespawn vendors)
{
    #region Clock

    /// <summary>
    /// The most guards made at one population look (engine choice: 8 a second at the look's 15 ticks, so a hundred come in over 12 s rather than
    /// in one tick).
    /// </summary>
    internal const int PerLook = 4;

    /// <summary>
    /// Each boss at home, in record id order: its guards are measured, and filled when due (<see cref="Due"/>) while the look's budget lasts;
    /// at size, or short of nothing that can be made, the boss's clock is at rest. The pursuit limit also applies without a boost.
    /// </summary>
    internal void Step(World world)
    {
        float factor = world.BossGuardFactor;
        if (factor <= 1 && !world.ResidentLeash.BossesEnabled) return;

        int budget = PerLook;
        foreach (var (recordId, e) in world.Uniques.All)
        {
            if (e.Away)
            {
                if (factor > 1) e.GuardsShortSince = -1;
                continue;
            }

            if (HomeSquad(world, recordId, e) is not { } home) continue;

            bool boost = factor > 1 && population.StatusOf(home.Town) == SiteStatus.Loaded;
            Measure(world, home, boost ? factor : 1);
            if (!boost) continue;

            if (_gaps.Count == 0 && _gone.Count == 0)
            {
                (e.GuardsBoosted, e.GuardsShortSince) = (true, -1);
                continue;
            }

            if (!Due(world, e) || budget <= 0) continue;

            int made = Fill(world, home, budget, first: !e.GuardsBoosted);
            budget -= made;

            // Short of nothing that can be made (a gone squad whose template plans no one): the guards stand at size.
            if (made == 0) (e.GuardsBoosted, e.GuardsShortSince) = (true, -1);
        }
    }

    /// <summary>
    /// Whether a boss's short guards are filled now: never boosted yet, or short for the respawn hours (the wait starts here, at the look that
    /// first finds them short; 0 hours: never again).
    /// </summary>
    static bool Due(World world, UniqueEntry e)
    {
        if (!e.GuardsBoosted) return true;
        if (e.GuardsShortSince < 0) e.GuardsShortSince = world.GameHours;

        double hours = world.BossGuardRespawnHours;
        return hours > 0 && world.GameHours - e.GuardsShortSince >= hours;
    }

    /// <summary>
    /// The squad a boss is at home in: its body in the world is no player's and no retired one, in a town's own NPC squad
    /// (<see cref="BossRespawn.IsHome"/>) with a home building whose template names it; null otherwise (out of the world, away
    /// from its squad, recruited).
    /// </summary>
    Squad? HomeSquad(World world, string recordId, UniqueEntry e)
    {
        if (e.Handle.IsNone || !world.Characters.TryResolveNext(e.Handle, out int slot)) return null;
        if (world.Characters.Cold(slot) is not { IsPlayer: false, FormerUnique: false } body) return null;
        if (world.Squads.Find(body.SquadId) is not { HomeBuilding: not null } squad || !bosses.IsHome(world, squad)) return null;

        return bosses.RoleIn(squad.TemplateId, recordId) is null ? null : squad;
    }

    #endregion

    #region Measure

    /// <summary>
    /// What the guard squads in the world are short of, as the last <see cref="Measure"/> found it.
    /// </summary>
    readonly List<GuardGap> _gaps = [];

    /// <summary>
    /// The guard squads that are gone, as the last <see cref="Measure"/> found them: the template each is made again from and its home.
    /// </summary>
    readonly List<(SquadTemplate Template, TownBuilding Home)> _gone = [];

    /// <summary>
    /// The living members of the squad being measured, by CHARACTER record, less those an entry before took as its own.
    /// </summary>
    readonly Dictionary<string, int> _living = new(StringComparer.Ordinal);

    /// <summary>
    /// The squad templates met, by id (null: no squad template; the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, SquadTemplate?> _templates = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether each squad template met is a lone boss's (<see cref="Lone"/>; the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, bool> _lone = new(StringComparer.Ordinal);

    /// <summary>
    /// Measures the guards of the boss squad <paramref name="home"/> into <see cref="_gaps"/> and <see cref="_gone"/>: the squad itself, then each
    /// of its template's housemates, or for a lone boss (<see cref="Lone"/>) its town's other resident squads.
    /// </summary>
    void Measure(World world, Squad home, float factor)
    {
        _gaps.Clear();
        _gone.Clear();
        Register(world, home, home, factor);

        string? hostFaction = TemplateOf(home.TemplateId)?.Faction;
        foreach (var mate in bosses.HousematesOf(home.TemplateId))
            MeasureHousemates(world, home, mate, hostFaction, factor);

        // A trader living alone (the base game's Goat Man, the Suspicious Settler) is no boss among guards.
        if (Lone(home.TemplateId) && !Trader(world, home.TemplateId)) MeasureTown(world, home, factor);
    }

    /// <summary>
    /// Whether the squad template <paramref name="templateId"/> is a lone boss's: it has no housemates and plans nobody but uniques (no
    /// <c>choosefrom</c> picks, no leader or member entry of a record that is not unique), as the base game's <c>cat lon</c>, whose 120
    /// Stormthralls are another resident squad of the town.
    /// </summary>
    bool Lone(string templateId)
    {
        if (_lone.TryGetValue(templateId, out bool known)) return known;

        bool lone = TemplateOf(templateId) is { Housemates.Count: 0, NumRandomChars: <= 0, NumRandomCharsMax: <= 0 } template
            && (template.Leader is not { } leader || IsUnique(leader.Id))
            && OnlyUniques(template.Squad)
            && OnlyUniques(template.Squad2)
            && OnlyUniques(template.Animals)
            && OnlyUniques(template.Animals2);
        _lone[templateId] = lone;
        return lone;
    }

    /// <summary>
    /// Whether every entry of a member list that makes someone names a unique.
    /// </summary>
    bool OnlyUniques(IReadOnlyList<RecordLink> entries)
    {
        foreach (var entry in entries)
            if (SquadFactory.Most(entry.V0, entry.V1, 1, true) > 0 && !IsUnique(entry.Id)) return false;

        return true;
    }

    /// <summary>
    /// Whether <paramref name="recordId"/> is a unique CHARACTER or ANIMAL_CHARACTER.
    /// </summary>
    bool IsUnique(string recordId) => UniqueCharacters.IsUnique(data.Db.Find(recordId));

    /// <summary>
    /// A lone boss's town: each other resident squad of the boss's faction with someone alive that does not trade
    /// (<see cref="IsTownGuard"/>) is measured; each building the town houses such a template in
    /// (<see cref="PopulationSystem.ResidentHomesOf"/>) that stands and holds no living squad of it is short of its squad, to be made again,
    /// unless a platoon of the template is still on its way into the town (<see cref="Pending"/>), the town houses no such template now
    /// (<see cref="PopulationData.ResidentAdmit"/>) or its world states do not hold (<see cref="PopulationSystem.TemplateUsable"/>). A unique
    /// of another faction than its town's squads (the base game's gorillos in Mourn and the Crumbling Labs) has no guards among them.
    /// </summary>
    void MeasureTown(World world, Squad home, float factor)
    {
        foreach (var squad in world.Squads.All)
            if (IsTownGuard(world, squad, home)) Register(world, squad, home, factor);

        if (factor <= 1) return;

        var site = data.Sites[home.Town];
        var admit = data.ResidentAdmit(site.Index, data.PlayerFactionAt(world, site.Index));
        foreach (var (building, template) in population.ResidentHomesOf(world, site, population.TownFaction(site)))
        {
            if (building.Key == home.HomeBuilding!.Key || world.Fixtures.IsDestroyed(building)) continue;
            if (admit?.Invoke(template) == false || !population.TemplateUsable(template.Id)) continue;
            if (FactionOf(template, site) != home.Faction || Trader(world, template.Id)) continue;
            if (Housed(world, home, building, template.Id) || Pending(world, home.Town, template.Id)) continue;
            if (population.OtherHousehold(world, site, building, template)) continue;

            _gone.Add((template, building));
        }
    }

    /// <summary>
    /// Whether squads of <paramref name="templateId"/> trade: the SQUAD_TEMPLATE says <c>is trader</c>, or it plans a vendor
    /// (<see cref="ShopVendorRespawn.KeepsTrader"/>).
    /// </summary>
    bool Trader(World world, string templateId) =>
        data.Db.Find(templateId)?.GetBool("is trader") == true || vendors.KeepsTrader(world, templateId);

    /// <summary>
    /// The faction a resident squad of <paramref name="template"/> is made in at <paramref name="site"/>: the template's, else the town's
    /// (-1: neither is known).
    /// </summary>
    int FactionOf(SquadTemplate template, TownSite site) =>
        template.Faction is { } own && data.FactionIndex(own) is >= 0 and var index ? index
        : site.Town.Faction is { } town ? data.FactionIndex(town)
        : -1;

    /// <summary>
    /// Whether <paramref name="squad"/> is a guard squad of the lone boss squad <paramref name="home"/>: another town squad of its town and
    /// faction with a home building and someone alive, of a template that does not trade (<see cref="Trader"/>).
    /// </summary>
    bool IsTownGuard(World world, Squad squad, Squad home) =>
        squad != home && squad.Town == home.Town && squad.Faction == home.Faction && squad.HomeBuilding is not null
        && bosses.IsHome(world, squad) && !PopulationSystem.AllDead(world, squad) && !Trader(world, squad.TemplateId);

    /// <summary>
    /// Whether a living town squad of <paramref name="templateId"/> other than the boss squad <paramref name="home"/> has
    /// <paramref name="building"/> as its home.
    /// </summary>
    bool Housed(World world, Squad home, TownBuilding building, string templateId)
    {
        foreach (var squad in world.Squads.All)
        {
            if (squad == home || squad.Town != home.Town || squad.TemplateId != templateId || squad.HomeBuilding?.Key != building.Key) continue;
            if (bosses.IsHome(world, squad) && !PopulationSystem.AllDead(world, squad)) return true;
        }

        return false;
    }

    /// <summary>
    /// The squads of housemate entry <paramref name="mate"/> in the boss's building: each with someone alive is measured; fewer of them than the
    /// entry's <c>v0</c> and the rest are gone, to be made again in the host template's faction (as the town housed them), unless a platoon of
    /// the template is still on its way into the town (<see cref="Pending"/>) or its world states do not hold.
    /// </summary>
    void MeasureHousemates(World world, Squad home, RecordLink mate, string? hostFaction, float factor)
    {
        int alive = 0;
        foreach (var squad in world.Squads.All)
        {
            if (!IsHousemate(world, squad, home, mate.Id)) continue;

            alive++;
            Register(world, squad, home, factor);
        }

        if (factor <= 1 || alive >= mate.V0 || TemplateOf(mate.Id) is not { } template || Pending(world, home.Town, mate.Id)) return;
        if (!population.TemplateUsable(mate.Id)) return;

        for (int k = alive; k < mate.V0; k++) _gone.Add((template with { Faction = hostFaction }, home.HomeBuilding!));
    }

    /// <summary>
    /// Whether <paramref name="squad"/> is a living housemate squad of the boss squad <paramref name="home"/>: another town squad of template
    /// <paramref name="templateId"/> in the same building, with someone alive.
    /// </summary>
    bool IsHousemate(World world, Squad squad, Squad home, string templateId) =>
        squad != home && squad.Town == home.Town && squad.TemplateId == templateId && squad.HomeBuilding?.Key == home.HomeBuilding!.Key
        && bosses.IsHome(world, squad) && !PopulationSystem.AllDead(world, squad);

    /// <summary>
    /// Whether a platoon of <paramref name="templateId"/> of the town at <paramref name="site"/> is out of the world or coming in: its squad may
    /// be the housemate looked for, so none is made meanwhile.
    /// </summary>
    static bool Pending(World world, int site, string templateId)
    {
        foreach (var p in world.Platoons.All)
            if (p.Origin == site && p.TemplateId == templateId && p is { Dead: false, State: not PlatoonState.Loaded }) return true;

        return false;
    }

    /// <summary>
    /// Assigns the boss's pursuit boundary and, when boosting guards, measures shortages by template entry.
    /// </summary>
    void Register(World world, Squad squad, Squad home, float factor)
    {
        world.ResidentLeash.RegisterBoss(squad, home);
        if (factor <= 1) return;

        if (TemplateOf(squad.TemplateId) is not { } template) return;

        CountLiving(world, squad);
        AddGaps(squad, template, template.Squad, SquadRole.Squad1, factor);
        AddGaps(squad, template, template.Squad2, SquadRole.Squad2, factor);
        AddGaps(squad, template, template.Animals, SquadRole.Squad1, factor);
        AddGaps(squad, template, template.Animals2, SquadRole.Squad2, factor);
    }

    /// <summary>
    /// The gaps of one member list: each entry that is no unique wants its most (<see cref="SquadFactory.Most"/>, under the squad size
    /// multiplier) times the factor, rounded, takes that many of the squad's living of its record, and is short of the rest.
    /// </summary>
    void AddGaps(Squad squad, SquadTemplate template, IReadOnlyList<RecordLink> entries, SquadRole role, float factor)
    {
        foreach (var entry in entries)
        {
            if (data.Db.Find(entry.Id) is not { } record || UniqueCharacters.IsUnique(record)) continue;

            int most = SquadFactory.Most(entry.V0, entry.V1, population.Settings.SquadSizeMultiplier, template.DontMultiply);
            int wanted = (int)MathF.Round(most * factor);
            int living = _living.GetValueOrDefault(entry.Id);
            int have = Math.Min(wanted, living);
            _living[entry.Id] = living - have;
            if (have < wanted) _gaps.Add(new GuardGap(squad, entry.Id, role, wanted - have, Math.Max(0, most - have)));
        }
    }

    /// <summary>
    /// Counts the members of <paramref name="squad"/> that are not dead into <see cref="_living"/>, by record.
    /// </summary>
    void CountLiving(World world, Squad squad)
    {
        _living.Clear();
        foreach (var m in squad.Members)
        {
            if (PopulationSystem.NotDead(world, m) is not { } cold) continue;

            _living[cold.RecordId] = _living.GetValueOrDefault(cold.RecordId) + 1;
        }
    }

    /// <summary>
    /// The squad template of <paramref name="templateId"/>; null when the record is none.
    /// </summary>
    SquadTemplate? TemplateOf(string templateId)
    {
        if (_templates.TryGetValue(templateId, out var known)) return known;

        var template = data.Db.Find(templateId) is { } record && SquadFactory.IsTemplate(record) ? SquadTemplate.From(record) : null;
        _templates[templateId] = template;
        return template;
    }

    #endregion

    #region Fill

    /// <summary>
    /// Makes up to <paramref name="budget"/> of the measured guards: the members the squads in the world are short of
    /// (<see cref="FillGap"/>), then the squads that are gone, each whole and back in its town's pool
    /// (<see cref="PopulationSystem.ResidentsMade"/>). <paramref name="first"/>: the boss's first fill. Returns how many were made.
    /// </summary>
    int Fill(World world, Squad home, int budget, bool first)
    {
        int made = 0;
        foreach (var gap in _gaps)
        {
            if (made >= budget) return made;

            made += FillGap(world, gap, budget - made, first);
        }

        var site = data.Sites[home.Town];
        foreach (var (template, building) in _gone)
        {
            if (made >= budget) return made;
            if (population.SpawnTownSquad(world, site, template, building, CharacterSpawnKind.BossGuard, isRespawn: !first) is not { } squad)
                continue;

            made += squad.Members.Count;
        }

        return made;
    }

    /// <summary>
    /// Makes up to <paramref name="budget"/> of the members <paramref name="gap"/> names, each as a resident of its squad's home is
    /// (<see cref="PopulationSystem.SpawnResident"/>; a save's platoon first takes its squad as its own,
    /// <see cref="PopulationSystem.AdoptSaved"/>, so the new members are saved). Those within the template's most go back into the town's pool;
    /// those beyond it enlarge the pool at the boss's first fill (<see cref="PopulationSystem.ResidentsMade"/>). Returns how many were made.
    /// </summary>
    int FillGap(World world, GuardGap gap, int budget, bool first)
    {
        int count = Math.Min(gap.Count, budget);
        population.AdoptSaved(world, gap.Squad);
        for (int k = 0; k < count; k++)
            population.SpawnResident(world, gap.Squad, gap.Record, gap.Role, spawnKind: CharacterSpawnKind.BossGuard, isRespawn: !first);

        int restored = Math.Min(count, gap.Base);
        population.ResidentsMade(gap.Squad, restored, boost: false);
        population.ResidentsMade(gap.Squad, count - restored, boost: first);
        return count;
    }

    #endregion
}
