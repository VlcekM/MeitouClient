using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Population;

/// <summary>
/// The population's building of a town's squads and characters (pure given the seed; safe on another thread).
/// </summary>
public sealed partial class PopulationSystem
{
    #region Building (pure given the seed; safe on another thread)

    /// <summary>
    /// One character of a built squad: its plan and its rolled look (null: none). <paramref name="Copy"/>: another of a unique character that was made
    /// already, for a later player's start (<see cref="GateUniques"/>).
    /// </summary>
    internal sealed record BuiltMember(MemberPlan Plan, CharacterAppearance? Appearance, bool Copy = false);

    /// <summary>
    /// A built squad: its plan, where it stands, its faction and its members.
    /// </summary>
    /// <param name="NearY">The height of the spot inside a building it stands on (the floor under it is used); null: on the ground.</param>
    /// <param name="Home">The building its town gave it as its home; null: none.</param>
    /// <param name="Grounded">Made on the surface at terrain level of each member's spot, not the highest one (wild squads, #731).</param>
    internal sealed record BuiltSquad(SquadPlan Plan, Vector2 Position, int Faction, List<BuiltMember> Members, float? NearY = null,
        TownBuilding? Home = null, bool Grounded = false);

    /// <summary>
    /// A built town: its site, the load it was built for, its squads and its homes.
    /// </summary>
    /// <param name="Homes">The town's buildings with the template housed in each (those whose template makes no squad too), for the artifacts.</param>
    sealed record BuiltTown(int Site, long LoadId, List<BuiltSquad> Squads, List<(TownBuilding Building, SquadTemplate Template)> Homes);

    /// <summary>
    /// The original's per-cent constant, the double nearest the float 0.01 (<c>0x141748288</c>), so exact products like 100 x 0.5 x 4 fall just under
    /// their integer as there.
    /// </summary>
    const double BarShare = 0.009999999776482582;

    /// <summary>
    /// The height above a node a squad is made at before it drops to the floor under it (the original adds 10 to the node's Y).
    /// </summary>
    const float SpotLift = 10;

    /// <summary>
    /// The town's residents and bar squads. <paramref name="held"/>: a loaded save holds squads of the town (its pinned saved platoons), which are
    /// then its whole population and nothing is made (docs/formats/save.md "NPC platoons"). <paramref name="playerOwned"/>: the keys of the town's
    /// buildings the player owns, which house nobody. <paramref name="admit"/>: the resident templates the town houses (null: all;
    /// <see cref="PopulationData.ResidentAdmit"/>); its bar squads are made either way, as the original's (<c>FUN_1409fcd20</c> is called from the
    /// zone load with no player-flag test, Verified decompile of <c>FUN_1409fdbd0</c>).
    /// </summary>
    BuiltTown BuildTown(TownSite site, long loadId, ulong seed, IWalkability walk, bool held = false, IReadOnlySet<string>? playerOwned = null,
        Predicate<SquadTemplate>? admit = null, SpawnCustomizers? customizers = null, long tick = 0)
    {
        if (held) return new BuiltTown(site.Index, loadId, [], []);

        var town = site.Town;
        int factionIndex = town.Faction is { } fid ? _data.FactionIndex(fid) : -1;
        var faction = factionIndex >= 0 ? _data.FactionRecord(factionIndex) : null;
        var squads = new List<BuiltSquad>();
        var homes = new List<(TownBuilding, SquadTemplate)>();
        var entries = ResidentHomes.Entries(town, faction);
        if (site.Buildings.Any(b => b.CanHouse))
        {
            HouseResidents(site, faction, factionIndex, seed, walk, squads, homes, playerOwned, admit, customizers, tick);
        }
        else if (!_data.HasTownBuildings)
        {
            // No building data (headless worlds): every entry's squads at spots round the centre (engine choice). With it, a town without a house
            // makes no resident squad, as the original (FUN_1409370d0, FUN_14092e870).
            for (int e = 0; e < entries.Count; e++)
            {
                if (_data.Db.Find(entries[e].Id) is not { } record || !SquadFactory.IsTemplate(record)) continue;

                var template = SquadTemplate.From(record);
                if (admit?.Invoke(template) == false) continue;

                for (int k = 0; k < entries[e].V0; k++)
                {
                    ulong key = Rng.Mix((ulong)site.Index << 40 ^ (ulong)e << 20 ^ (uint)k);
                    var at = Place(site, seed, key, walk);
                    var one = BuildOne(template, factionIndex, faction, key, seed, at, siteIndex: site.Index, customizers: customizers, tick: tick);
                    if (one is not null) squads.Add(one);
                }
            }
        }

        AddBarSquads(site, town, faction, factionIndex, seed, walk, squads, customizers, tick);
        return new BuiltTown(site.Index, loadId, squads, homes);
    }

    /// <summary>
    /// The bar squads of a town (Observed, <c>FUN_1409fcd20</c>): per entry floor(v0 x v1 / 200) when v0 &gt; 2, plus one more for each roll of
    /// 0..100 that is at most v1, stopping at the first that is not, at most v0 in all. The original puts each at a random node of the town's node
    /// map (the town's own position when none comes back), as Meitou.
    /// </summary>
    void AddBarSquads(TownSite site, TownData town, FactionData? faction, int factionIndex, ulong seed, IWalkability walk, List<BuiltSquad> squads,
        SpawnCustomizers? customizers = null, long tick = 0)
    {
        var barEntries = BarEntries(town, faction);
        List<Vector3>? guardNodes = null;
        for (int e = 0; e < barEntries.Count; e++)
        {
            if (_data.Db.Find(barEntries[e].Id) is not { } record || !SquadFactory.IsTemplate(record)) continue;

            var template = SquadTemplate.From(record);
            int n = BarCount(barEntries[e].V0, barEntries[e].V1, seed,
                Rng.Mix(SeedSalts.BarSquad ^ (ulong)site.Index << 40 ^ (ulong)e << 20 ^ 0xFFFFF));
            for (int k = 0; k < n; k++)
            {
                ulong key = Rng.Mix(SeedSalts.BarSquad ^ (ulong)site.Index << 40 ^ (ulong)e << 20 ^ (uint)k);

                // A node of the town's node map, the guard nodes outside its doors, whether or not a bar has nodes (FUN_1409fcd20 via FUN_14038b000,
                // FUN_14038b650); none: the town's own position with no random offset, the height the ground there (FUN_1409fcd20:197-205, Town slot
                // 8 FUN_1409272c0).
                if (GuardSpot(guardNodes ??= TownGuardNodes.Of(_data.Db, site.Buildings, walk), seed, key) is { } node)
                {
                    if (BuildOne(template, factionIndex, faction, key, seed, new Vector2(node.X, node.Z),
                        siteIndex: site.Index, customizers: customizers, tick: tick) is { } outside)
                        squads.Add(outside with { NearY = node.Y + SpotLift });
                }
                else if (BuildOne(template, factionIndex, faction, key, seed, new Vector2(site.Position.X, site.Position.Z),
                    siteIndex: site.Index, customizers: customizers, tick: tick) is { } one)
                {
                    squads.Add(one);
                }
            }
        }
    }

    /// <summary>
    /// The number of squads a bar squad entry (v0 slots, v1 per cent) makes (see <see cref="BuildTown"/>).
    /// </summary>
    internal static int BarCount(int v0, int v1, ulong seed, ulong key)
    {
        int n = v0 > 2 ? (int)(v1 * 0.5 * BarShare * v0) : 0;
        for (int roll = 0; n < v0; roll++)
        {
            if (Rng.Int(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.BarChance + (ulong)roll), 101) > v1) break;
            n++;
        }

        return n;
    }

    /// <summary>
    /// A random node of the town's node map (null when it has none): uniform, as <c>FUN_14038b000</c>.
    /// </summary>
    static Vector3? GuardSpot(List<Vector3> nodes, ulong seed, ulong key) =>
        nodes.Count == 0 ? null : nodes[Rng.Int(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.HomeSpot), nodes.Count)];

    /// <summary>
    /// The bar squad entries of a town (Observed): without <c>residents override</c> the faction's <c>bar squads</c> (for towns of type Town only),
    /// then the town's; with it the town's only. v0 = 0 entries are dropped. A town with no faction has none (its entry count is filled by the same
    /// builder, <c>FUN_140936e60</c>).
    /// </summary>
    public static List<RecordLink> BarEntries(TownData town, FactionData? faction)
    {
        var list = new List<RecordLink>();
        if (faction is null) return list;

        if (!town.ResidentsOverride && town.Type == TownType.Town) list.AddRange(faction.BarSquads);
        list.AddRange(town.BarSquads);
        list.RemoveAll(e => e.V0 <= 0);
        return list;
    }

    /// <summary>
    /// The one way the population rolls a fresh character's look: applies any registered <see cref="ISpawnCustomizer"/> hooks on top of
    /// caller-supplied <paramref name="options"/>, then asks <see cref="PopulationData.Appearances"/>. Never call
    /// <see cref="PopulationData.Appearances"/> directly for fresh population spawns. Zero allocation and free when neither customizers nor look
    /// overrides are active.
    /// </summary>
    CharacterAppearance? CreateLook(string recordId, string? factionId, int factionIndex, int seed, string? templateId, int siteIndex,
        bool isPlayer, bool isAnimal, SpawnOptions? options, SpawnCustomizers? customizers, long tick, out SpawnOptions? resolved)
    {
        resolved = customizers is { Active: true }
            ? customizers.Customize(new SpawnContext(recordId, templateId, factionId, factionIndex, siteIndex, isPlayer, isAnimal, seed),
                options, tick)
            : options;
        if (_data.Appearances is not { } source) return null;

        return resolved is { HasLookOverrides: true }
            ? source.Create(recordId, factionId, seed, templateId, resolved)
            : source.Create(recordId, factionId, seed, templateId);
    }

    /// <summary>
    /// The world's spawn customizers when any is registered (<see cref="ISpawnCustomizer"/>), else null, so a spawn skips asking with one check.
    /// </summary>
    static SpawnCustomizers? CustomizersOf(World world) => world.SpawnCustomizers.Active ? world.SpawnCustomizers : null;

    /// <summary>
    /// One planned member with its rolled look (<see cref="CreateLook"/>, from <paramref name="initial"/>): an animal takes the age the
    /// customizers answered when it differs from the one they started from (<paramref name="initial"/>'s, else the plan's). An animal gets its
    /// species' shared look (<see cref="GeneratedAppearances"/>).
    /// </summary>
    BuiltMember BuildMember(MemberPlan plan, string? lookFaction, int faction, int lookSeed, string? templateId, int siteIndex,
        SpawnOptions? initial, SpawnCustomizers? customizers, long tick)
    {
        var look = CreateLook(plan.RecordId, lookFaction, faction, lookSeed, templateId, siteIndex, isPlayer: false, plan.IsAnimal, initial,
            customizers, tick, out var resolved);
        if (plan.IsAnimal && resolved is not null && resolved.Age != (initial?.Age ?? plan.Age)) plan = plan with { Age = resolved.Age };

        return new BuiltMember(plan, look);
    }

    /// <summary>
    /// One squad: its plan from the factory (cut to <paramref name="cap"/> members when above 0, a code mod's spawn) and a rolled look for every
    /// human member. <paramref name="states"/>: the world states it is gated by (null: <see cref="States"/>). Pure given its arguments (any thread).
    /// </summary>
    BuiltSquad? BuildOne(SquadTemplate template, int townFactionIndex, FactionData? townFaction, ulong key, ulong seed, Vector2 position,
        int cap = 0, SpawnOptions? spawnOverrides = null, int siteIndex = -1, SpawnCustomizers? customizers = null, long tick = 0,
        SquadPlan? residentPlan = null, IWorldStates? states = null)
    {
        var plan = residentPlan ?? SquadFactory.Plan(_data.Db, template, _settings.SquadSizeMultiplier, seed, key, states ?? States).Capped(cap);
        if (plan.TotalMembers == 0) return null;

        // The squad's own faction (its template's) wins over the town's (section 4); its members' races are drawn from it, not from the town's
        // (createRandomSquad hands every member the squad's faction, docs/characters.md; #1050).
        int squadFaction = template.Faction is { } tf && _data.FactionIndex(tf) is var ti and >= 0 ? ti : townFactionIndex;
        string? lookFaction = squadFaction == townFactionIndex ? townFaction?.Id : _data.FactionRecord(squadFaction).Id;
        var members = new List<BuiltMember>();
        int n = 0;
        foreach (var m in plan.Members)
        {
            bool ageAsked = customizers is { Active: true } && m.IsAnimal && (spawnOverrides is null || spawnOverrides.Age != m.Age);
            var initial = ageAsked ? (spawnOverrides ?? SpawnOptions.Default) with { Age = m.Age } : spawnOverrides;
            int lookSeed = (int)(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.MemberLook + (ulong)n) & 0x7FFFFFFF);
            members.Add(BuildMember(m, lookFaction, squadFaction, lookSeed, template.Id, siteIndex, initial, customizers, tick));
            n++;
        }

        return new BuiltSquad(plan, position, squadFaction, members);
    }

    /// <summary>
    /// A random walkable spot within the town's placement radius (<see cref="PopulationSettings.PlacementRadiusShare"/> of its radius), tried 12
    /// times; the town's position when none is walkable.
    /// </summary>
    internal Vector2 Place(TownSite site, ulong seed, ulong key, IWalkability walk)
    {
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult * _settings.PlacementRadiusShare;
        var centre = new Vector2(site.Position.X, site.Position.Z);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            ulong roll = Rng.Hash(seed, key, RngPurpose.Spawn, (ulong)attempt);
            var p = Rng.PointInDisc(roll, centre, radius);
            if (walk.IsWalkable(p.X, p.Y)) return p;
        }

        return centre;
    }

    #endregion
}
