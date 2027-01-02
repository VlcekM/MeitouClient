using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Population;

/// <summary>
/// A population pool of a town or nest (docs/game/factions-squads-towns.md "Off-screen world"): its desired max (save key <c>popd</c> /
/// <c>popd2</c>), its current max (<c>pop</c> / <c>pop2</c>) and the game hour it last grew at (not saved: the original stamps it at load too).
/// </summary>
public sealed class PoolState
{
    /// <summary>
    /// The desired max (<c>popd</c> / <c>popd2</c>).
    /// </summary>
    public int Desired { get; set; }
    /// <summary>
    /// The current max (<c>pop</c> / <c>pop2</c>).
    /// </summary>
    public float Current { get; set; }
    /// <summary>
    /// The game hour it last grew at (not saved).
    /// </summary>
    public double Stamp { get; set; }

    /// <summary>
    /// The original's growth (<c>FUN_1408f4c20</c>): the current max rises 3600 / 33 x 0.5 x 0.004 = 0.21818 per game hour since the last growth, up
    /// to the desired max, whenever it is looked at.
    /// </summary>
    public void Grow(double nowHours)
    {
        double h = nowHours - Stamp;
        Stamp = nowHours;
        if (h < 0 || Current >= Desired) return;

        Current = MathF.Min(Desired, Current + (float)(h * GrowthPerHour));
    }

    /// <summary>
    /// The current max's growth per game hour (<see cref="Grow"/>).
    /// </summary>
    public const double GrowthPerHour = 3600.0 / 33 * 0.5 * 0.004;
}

/// <summary>
/// A town's or nest's two pools (1 residents, 2 roaming) and its flags: made once (<c>started</c>), wiped out (<c>ded</c>) and when (<c>tod</c>,
/// game hours).
/// </summary>
public sealed class SitePools
{
    /// <summary>
    /// Pool 1, the residents.
    /// </summary>
    public PoolState Residents { get; } = new();
    /// <summary>
    /// Pool 2, the roaming squads.
    /// </summary>
    public PoolState Roaming { get; } = new();
    /// <summary>
    /// <c>started</c>: the site was made once.
    /// </summary>
    public bool Started { get; set; }
    /// <summary>
    /// <c>ded</c>: the site was wiped out.
    /// </summary>
    public bool Ded { get; set; }
    /// <summary>
    /// <c>tod</c>: the game hour it was wiped out.
    /// </summary>
    public float DiedAt { get; set; }
    /// <summary>
    /// The game hour (<see cref="World.GameHours"/>) the server's nest respawn first found the nest wiped out (<see cref="NestRespawn"/>; Meitou,
    /// saved as <see cref="WipedSinceKey"/> while set); below 0: not timed.
    /// </summary>
    public double WipedSince { get; set; } = -1;

    /// <summary>
    /// The save key of <see cref="WipedSince"/> in a nest's state (float, Meitou's own; docs/formats/save.md).
    /// </summary>
    public const string WipedSinceKey = "meitou wiped since";

    /// <summary>
    /// The game hour (<see cref="World.GameHours"/>) the server's loot respawn first found one of the site's camp items gone
    /// (<see cref="CampLootRespawn"/>; Meitou, saved as <see cref="LootSinceKey"/> while set); below 0: none is missing, or not looked at yet.
    /// </summary>
    public double LootSince { get; set; } = -1;

    /// <summary>
    /// The save key of <see cref="LootSince"/> in a nest's or town's state (float, Meitou's own; docs/formats/save.md).
    /// </summary>
    public const string LootSinceKey = "meitou loot since";

    /// <summary>
    /// The game hour (<see cref="World.GameHours"/>) the server's unique respawn first found one of the town's unique items gone from its
    /// containers (<see cref="Trading.UniqueRespawn"/>; Meitou, saved as <see cref="UniquesSinceKey"/> while set); below 0: none is missing, or
    /// not looked at yet.
    /// </summary>
    public double UniquesSince { get; set; } = -1;

    /// <summary>
    /// The save key of <see cref="UniquesSince"/> in a town's state (float, Meitou's own; docs/formats/save.md).
    /// </summary>
    public const string UniquesSinceKey = "meitou uniques since";

    /// <summary>
    /// The game hour (<see cref="World.GameHours"/>) the server's bar recruit respawn first found one of the town's generic bar squads depleted
    /// (<see cref="BarRecruitRespawn"/>; Meitou, saved as <see cref="BarRecruitsSinceKey"/> while set); below 0: none is missing, or not looked at yet.
    /// </summary>
    public double BarRecruitsSince { get; set; } = -1;

    /// <summary>
    /// First observed civilian shortage in game hours, negative when fully staffed.
    /// </summary>
    internal double CivilianSince { get; set; } = -1;

    /// <summary>
    /// First observed police shortage in game hours, negative when fully staffed.
    /// </summary>
    internal double PoliceSince { get; set; } = -1;

    /// <summary>
    /// First observed guard shortage in game hours, negative when fully staffed.
    /// </summary>
    internal double GuardSince { get; set; } = -1;

    /// <summary>
    /// First observed missing shop squad, or squad without a stock whose vendor is gone (a slave shop's), in game hours
    /// (<see cref="ShopVendorRespawn"/>); negative while there is none.
    /// </summary>
    internal double MissingShopSince { get; set; } = -1;

    /// <summary>
    /// The save key of <see cref="MissingShopSince"/> in a town's state (float, Meitou's own; docs/formats/save.md).
    /// </summary>
    public const string MissingShopSinceKey = "meitou shop shortage";

    /// <summary>
    /// The save key of <see cref="BarRecruitsSince"/> in a town's state (float, Meitou's own; docs/formats/save.md).
    /// </summary>
    public const string BarRecruitsSinceKey = "meitou bar recruits since";

    /// <summary>
    /// Both pools as the original grows them (<c>FUN_1408f6760</c>): residents, then roaming once the residents are within 1 of full. A roaming pool
    /// not grown keeps its stamp, so the time it waited is credited when it grows again (<b>Verified</b>, <c>FUN_1408f4c20</c>).
    /// </summary>
    public void Grow(double nowHours)
    {
        Residents.Grow(nowHours);
        if (Residents.Current >= Residents.Desired - 1) Roaming.Grow(nowHours);
    }

    /// <summary>
    /// Reads a town state's pool keys (<c>pop</c>, <c>popd</c>, <c>pop2</c>, <c>popd2</c>, <c>started</c>, <c>ded</c>, <c>tod</c>), stamped at
    /// <paramref name="nowHours"/>.
    /// </summary>
    public static SitePools Read(FcsRecord state, double nowHours)
    {
        var p = new SitePools
        {
            Started = state.Bools.GetValueOrDefault("started"),
            Ded = state.Bools.GetValueOrDefault("ded"),
            DiedAt = state.Floats.GetValueOrDefault("tod"),
            WipedSince = state.Floats.TryGetValue(WipedSinceKey, out float since) ? since : -1,
            LootSince = state.Floats.TryGetValue(LootSinceKey, out float loot) ? loot : -1,
            UniquesSince = state.Floats.TryGetValue(UniquesSinceKey, out float uniques) ? uniques : -1,
            BarRecruitsSince = state.Floats.TryGetValue(BarRecruitsSinceKey, out float bars) ? bars : -1,
            CivilianSince = state.Floats.GetValueOrDefault("meitou civilian shortage", -1f),
            PoliceSince = state.Floats.GetValueOrDefault("meitou police shortage", -1f),
            GuardSince = state.Floats.GetValueOrDefault("meitou guard shortage", -1f),
            MissingShopSince = state.Floats.TryGetValue(MissingShopSinceKey, out float shops) ? shops : -1,
        };
        p.Residents.Current = state.Floats.GetValueOrDefault("pop");
        p.Residents.Desired = (int)state.Floats.GetValueOrDefault("popd");
        p.Roaming.Current = state.Floats.GetValueOrDefault("pop2");
        p.Roaming.Desired = (int)state.Floats.GetValueOrDefault("popd2");
        p.Residents.Stamp = p.Roaming.Stamp = nowHours;
        return p;
    }

    /// <summary>
    /// Writes the pool keys into a town state (as floats, the save's type), and <c>ded</c>; <c>started</c> is the caller's.
    /// </summary>
    public void Write(FcsRecord state)
    {
        state.Floats["pop"] = Residents.Current;
        state.Floats["popd"] = Residents.Desired;
        state.Floats["pop2"] = Roaming.Current;
        state.Floats["popd2"] = Roaming.Desired;
        state.Floats["tod"] = DiedAt;
        state.Bools["ded"] = Ded;

        // Each written only while its respawn times it.
        WriteClock(state, WipedSinceKey, WipedSince);
        WriteClock(state, LootSinceKey, LootSince);
        WriteClock(state, UniquesSinceKey, UniquesSince);
        WriteClock(state, BarRecruitsSinceKey, BarRecruitsSince);
        WriteClock(state, "meitou civilian shortage", CivilianSince);
        WriteClock(state, "meitou police shortage", PoliceSince);
        WriteClock(state, "meitou guard shortage", GuardSince);
        WriteClock(state, MissingShopSinceKey, MissingShopSince);
    }

    /// <summary>
    /// Writes a respawn clock under <paramref name="key"/> while it runs (<paramref name="since"/> at least 0), and takes the key out otherwise.
    /// </summary>
    internal static void WriteClock(FcsRecord state, string key, double since)
    {
        if (since >= 0) state.Floats[key] = (float)since;
        else state.Floats.Remove(key);
    }
}

/// <summary>
/// The pools of the towns and nests (docs/simulation.md "Off-screen tier"): grown on the game clock for every town and nest, loaded or not; a town
/// made once makes no residents again; on a town's load its squads that lost at least 60 % are made afresh within its residents' budget.
/// </summary>
public sealed partial class PopulationSystem
{
    #region Pools

    /// <summary>
    /// Each town site's pools, by site (null: not made yet).
    /// </summary>
    SitePools?[] _townPools = [];

    /// <summary>
    /// The game hour of the world clock (ticks since the world began).
    /// </summary>
    static double Hours(World world) => world.ClockTick * (double)BodySystem.HoursPerTick;

    /// <summary>
    /// Every pool grows (the slow phase, every <see cref="PopulationSettings.RoamCheckTicks"/>).
    /// </summary>
    void GrowPools(World world)
    {
        double now = Hours(world);
        foreach (var p in _townPools) p?.Grow(now);
        foreach (var p in _nestPools.Values) p.Grow(now);
    }

    /// <summary>
    /// Alive in the state being made (a squad made this tick counts).
    /// </summary>
    static bool Living(World world, CharacterId m) =>
        world.Characters.TryResolveNext(m, out int slot) && world.Characters.Next[slot].Alive && world.Characters.Cold(slot) is { DiedTick: < 0 };

    /// <summary>
    /// A death takes one out of the pool its platoon is in (the death function <c>FUN_1407a6200</c> -&gt; <c>FUN_140796a50</c>, <b>Verified</b>):
    /// for a character of a faction that is not the player's, the current max of its town's or nest's pool that lists its platoon drops by 1 while
    /// it is above 0. So a nest whose squads are killed has less to make them again from, and is wiped out once nothing fits. The original has no
    /// off-screen deaths; an off-screen fight's are not charged.
    /// </summary>
    public void Died(World world, in CharacterDeath death)
    {
        if (death.OffScreen || _data.IsPlayerFaction(world, death.Faction)) return;
        if (!world.Characters.TryResolveNext(death.Victim, out int slot) || world.Characters.Cold(slot) is not { } cold) return;
        if (world.Squads.Find(cold.SquadId) is not { } squad) return;

        if (DeathPool(world, squad) is { Current: > 0 } pool) pool.Current -= 1;
    }

    /// <summary>
    /// The pool a death in <paramref name="squad"/> is taken from: its nest's roaming pool, else the pool of its home town its platoon is in
    /// (<see cref="InTownPool"/>); null for a squad in no pool.
    /// </summary>
    PoolState? DeathPool(World world, Squad squad)
    {
        var p = world.Platoons.Find(squad.PlatoonId);
        if (p is { Dead: true }) return null;

        int nest = NestSiteOf(squad, p);
        if (nest >= 0) return NestPools(world, _wildSites![nest]).Roaming;

        if (p is null)
        {
            if (squad.Town < 0 || squad.Town >= _townPools.Length || squad.Wild || squad.Town >= _states.Length
                || !_states[squad.Town].Squads.Contains(squad.Id) || _townPools[squad.Town] is not { } townPools)
                return null;

            bool humans = _data.PlayerFactionOf(world) >= 0;
            if (humans && _data.IsPlayerFaction(world, _data.FactionOfSite(squad.Town))) return null;

            return RoamingMilitary(squad.TemplateId) ? townPools.Roaming : townPools.Residents;
        }

        if (p.Origin < 0 || p.Origin >= _townPools.Length || _townPools[p.Origin] is not { } pools) return null;
        if (InTownPool(world, p, p.Origin, residents: true)) return pools.Residents;

        return InTownPool(world, p, p.Origin, residents: false) ? pools.Roaming : null;
    }

    /// <summary>
    /// The wild site of the nest <paramref name="squad"/> belongs to: its save's platoon's nest, else the loaded nest that made it; -1 for none.
    /// </summary>
    int NestSiteOf(Squad squad, Platoon? p)
    {
        if (_wildSites is null) return -1;
        if (p is { Saved: { Wild: WildKind.Nest, WildSite: >= 0 } sp } && sp.WildSite < _wildSites.Count) return sp.WildSite;

        foreach (int i in _wildMembership.Of(squad.Id))
        {
            if (_wildSites[i].Kind == WildKind.Nest && _wildLoaded.Contains(i)) return i;
        }

        return -1;
    }

    #endregion

    #region Towns

    /// <summary>
    /// A town's pools (null: never made, and the save holds none).
    /// </summary>
    public SitePools? PoolsOf(int site)
    {
        if (_townPools.Length != _data.Sites.Count) return null;

        return _townPools[site];
    }

    /// <summary>
    /// The towns' pools from a loaded save's town states, once (towns the save made: <c>started</c> or a pool of their own).
    /// </summary>
    void EnsurePools(World world)
    {
        if (_townPools.Length == _data.Sites.Count) return;

        _townPools = new SitePools?[_data.Sites.Count];
        if (world.Saved is not { } saved) return;

        double now = Hours(world);
        foreach (var site in _data.Sites)
        {
            if (site.InstanceId.Length > 0 && saved.TownStates.TryGetValue(site.InstanceId, out var state)
                && (state.Bools.GetValueOrDefault("started") || state.Bools.GetValueOrDefault("ded")
                    || state.Floats.GetValueOrDefault("popd") > 0 || state.Floats.GetValueOrDefault("popd2") > 0))
                _townPools[site.Index] = SitePools.Read(state, now);
        }
    }

    /// <summary>
    /// A town made: <c>started</c>, and each resident squad's size (one with a home; bar squads are not counted) into the residents' desired and
    /// current max (as the original's resident maker, <c>FUN_14057f820</c>). A town housing only templates that make nobody is made as well, with
    /// both at 0: the original sets <c>started</c> once its resident set holds any platoon, an empty one counting (<c>FUN_1408f7a80</c>,
    /// <b>Verified</b>), so its homes are never stocked a second time.
    /// </summary>
    void MadeTown(World world, int site, IEnumerable<int> sizes)
    {
        var pools = _townPools[site] ??= new SitePools { Residents = { Stamp = Hours(world) }, Roaming = { Stamp = Hours(world) } };
        pools.Started = true;
        foreach (int n in sizes)
        {
            pools.Residents.Desired += n;
            pools.Residents.Current += n;
        }
    }

    /// <summary>
    /// The town wipe-out gates (<c>TownPopulationManager::vfunc_4</c>, <b>Verified</b>): a roaming pool over this many keeps the town, and so do more
    /// living roamers than <see cref="WipeRoamingLiving"/>.
    /// </summary>
    public const float WipeRoamingPool = 3;

    /// <summary>
    /// The living roamers that keep a town from being wiped out (see <see cref="WipeRoamingPool"/>).
    /// </summary>
    public const int WipeRoamingLiving = 25;

    /// <summary>
    /// The share of its size a squad must have lost to be made afresh at its town's or nest's load (<c>FUN_14092a020</c>, a double, <b>Verified</b>).
    /// </summary>
    public const double RegenerationLoss = 0.6;

    /// <summary>
    /// Town wipe-out (<c>TownPopulationManager::vfunc_4</c> <c>FUN_1408f7a80</c>, docs/game/factions-squads-towns.md "Town wipe"): a started town in
    /// a loaded zone that is not yet <c>ded</c>, whose roaming pool is at most 3 and whose roaming platoons have at most 25 living, and none of whose
    /// resident squads (pool 1: its residents and its bar squads, homeless ones too, <b>Verified</b>) is intact (<see cref="ResidentIntact"/>: the
    /// platoon's flag, which a squad with a member held keeps true; a mod's guest counts for neither), is <c>ded</c> for good: it remakes no depleted squads
    /// (<see cref="CheckRegeneration"/>) and its <c>regenerates</c> squads die. Nothing is posted (the town's <c>setDead</c> is empty).
    /// </summary>
    void CheckTownWipes(World world)
    {
        if (_townPools.Length != _data.Sites.Count) return;

        var resident = new bool[_data.Sites.Count];
        var roamers = new int[_data.Sites.Count];
        foreach (var p in world.Platoons.All)
        {
            if (p.Origin < 0 || p.Origin >= resident.Length || p.Wild || p.Guest) continue;

            if (p.Pinned)
            {
                if (RoamsAtHome(world, p)) roamers[p.Origin] += LivingOf(world, p);
                else if (ResidentIntact(world, p)) resident[p.Origin] = true;
            }
            else if (PoolOf(p) == 2)
            {
                roamers[p.Origin] += LivingOf(world, p);
            }
        }

        for (int s = 0; s < _states.Length && s < resident.Length; s++)
        {
            foreach (int id in _states[s].Squads)
            {
                if (world.Squads.Find(id) is not { } squad) continue;

                bool roams = world.Platoons.Find(squad.PlatoonId) is { } own
                    ? RoamsAtHome(world, own)
                    : RoamingMilitary(squad.TemplateId) || MadeAsPrisoners(world, squad);
                if (roams)
                    roamers[s] += squad.PlatoonId < 0 ? squad.Members.Count(m => Living(world, m)) : 0;   // a platoon's own are counted above
                else if ((squad.Ai?.Intact ?? true) && squad.Members.Any(m => Living(world, m))) resident[s] = true;
            }
        }

        for (int s = 0; s < resident.Length; s++)
        {
            // A town coming into the world has neither its squads nor its platoons for a moment: not judged then.
            if (s < _states.Length && (_states[s].Status == SiteStatus.Loading || _states[s].Pending)) continue;

            // A resident platoon the save names but the data cannot make (a removed mod's) keeps the town, as the original's unresolved handle.
            if (world.Saved?.UnplacedResidents.Contains(s) == true) continue;

            // Judged only while the zone at the town's position is loaded and not suppressed by MapKind.Clear (zone byte +0xb1, FUN_1408f6760).
            var zone = Meitou.Data.World.WorldLayout.ZoneOf(_data.Sites[s].Position.X, _data.Sites[s].Position.Z);
            if (!world.Maps.Patches.Clear.IsEmpty && world.Maps.Patches.ClearsBuildings(_data.Sites[s].Zone)) continue;
            if (world.LoadedZones is { } loaded && !loaded.Contains(zone)) continue;

            if (_townPools[s] is not { Started: true, Ded: false } pools || resident[s] || pools.Roaming.Current > WipeRoamingPool
                || roamers[s] > WipeRoamingLiving)
                continue;

            pools.Ded = true;
            pools.DiedAt = (float)Hours(world);
            if (_townLog.Count >= 256) _townLog.RemoveAt(0);
            _townLog.Add($"{_data.Sites[s].Town.Name} wiped out");
        }
    }

    /// <summary>
    /// A template with <c>roaming military</c> is made in squad mode 2 even from a town's resident list (<c>FUN_140583a10</c>, <b>Verified</b>): the
    /// mode only picks the town pool set the platoon is registered in (<c>FUN_1407ec8d0</c>), so it still has its home and stands in the town. Meitou
    /// takes it into account at the town wipe: it is no resident there and counts with the roaming living.
    /// </summary>
    bool RoamingMilitary(string templateId) => _data.Db.Find(templateId)?.GetBool("roaming military") == true;

    /// <summary>
    /// Whether a platoon that stands in its town is in the town's roaming pool all the same: of a <c>roaming military</c> template
    /// (<see cref="RoamingMilitary"/>), a template's <c>prisoners</c> (<see cref="MadeAsPrisoners"/>), or saved with <c>sqt</c> 2.
    /// </summary>
    bool RoamsAtHome(World world, Platoon p) =>
        RoamingMilitary(p.TemplateId) || p.Saved?.Source.Record.Ints.GetValueOrDefault("sqt", 1) >= 2
            || world.Squads.Find(p.SquadId) is { } squad && MadeAsPrisoners(world, squad);

    /// <summary>
    /// Whether a squad was made from a template's <c>prisoners</c>, which the factory registers in the roaming pool (<c>FUN_140583a10</c>,
    /// <b>Verified</b>). Told by the sentence it gives those it cages (<see cref="SpawnSentence"/>), which a save keeps.
    /// </summary>
    static bool MadeAsPrisoners(World world, Squad squad) =>
        squad.Members.Exists(m => world.Characters.TryResolveNext(m, out int slot) && world.Characters.Cold(slot)?.SentenceLength == SpawnSentence);

    /// <summary>
    /// Whether a resident platoon keeps its town from being wiped: <c>Platoon::isIntact</c> (<c>FUN_1407ac7b0</c>, <b>Verified</b>), false once
    /// declared dead, else its flag, which a loaded squad's AI keeps current (<see cref="Ai.Blackboard.Intact"/>, the rule of <c>FUN_1407a5be0</c>)
    /// and an unloaded platoon holds as it was at unload (or in the save). Meitou also needs someone alive in a platoon not in the world: its
    /// off-screen fights can kill members the flag never saw.
    /// </summary>
    bool ResidentIntact(World world, Platoon p)
    {
        if (p.Dead) return false;

        if (p.State == PlatoonState.Loaded && world.Squads.Find(p.SquadId) is { } squad)
            return p.IntactFlag = squad.Ai?.Intact ?? SquadIntact(world, squad);

        return p.IntactFlag && LivingOf(world, p) > 0;
    }

    /// <summary>
    /// SQUAD_TEMPLATE <c>regenerates</c> (<c>Platoon::declareDead</c>, <b>Verified</b>): a squad of it whose last member dies is not declared dead
    /// while its town is not <c>ded</c>; it is made afresh on its next activation.
    /// </summary>
    bool Regenerates(Platoon p) => p.Pinned && TownAlive(p.Origin) && _data.Db.Find(p.TemplateId)?.GetBool("regenerates") == true;

    /// <summary>
    /// Whether a squad of <paramref name="templateId"/> of a living town is made again (its template's <c>regenerates</c>).
    /// </summary>
    internal bool Regenerates(string templateId, int site) => TownAlive(site) && _data.Db.Find(templateId)?.GetBool("regenerates") == true;

    /// <summary>
    /// Whether a town's own platoon with no one alive is kept to be made afresh instead of declared dead: its template <c>regenerates</c>
    /// (<see cref="Regenerates(Platoon)"/>, the original's rule), or (Meitou, the server's boss respawn) names a unique that is away and due to
    /// come back (<see cref="BossRespawn.Awaits"/>), which then has a squad to come back to.
    /// </summary>
    internal bool KeptWiped(Platoon p) => Regenerates(p) || p.Pinned && _bosses.Awaits(p.TemplateId);

    /// <summary>
    /// <see cref="KeptWiped(Platoon)"/> for a squad of <paramref name="templateId"/> of the town at <paramref name="site"/>.
    /// </summary>
    internal bool KeptWiped(string templateId, int site) => Regenerates(templateId, site) || _bosses.Awaits(templateId);

    /// <summary>
    /// <see cref="KeptWiped(Platoon)"/> for the platoon of a town squad <paramref name="squad"/> with no one alive: also kept (Meitou, the server's
    /// respawns) when its unique died since the last look (<see cref="BossRespawn.LostUnique"/>, not awaited yet), or when it is a shop squad
    /// waiting for a new vendor (<see cref="ShopVendorRespawn.Awaits"/>, which starts the wait); that remake waits for the day
    /// (<see cref="ShopVendorRespawn.Holds"/>).
    /// </summary>
    internal bool KeptWiped(World world, Platoon p, Squad squad) =>
        KeptWiped(p) || p.Pinned && (_bosses.LostUnique(world, squad) || TownAlive(p.Origin) && _vendors.Awaits(world, squad));

    /// <summary>
    /// <see cref="KeptWiped(World, Platoon, Squad)"/> for a town squad of no platoon leaving the world with its town at <paramref name="site"/>.
    /// </summary>
    internal bool KeptWiped(World world, Squad squad, int site) =>
        KeptWiped(squad.TemplateId, site) || _bosses.LostUnique(world, squad) || TownAlive(site) && _vendors.Awaits(world, squad);

    /// <summary>
    /// The vendor clause of <see cref="KeptWiped(World, Platoon, Squad)"/> for a save's town platoon that comes in with nobody to make
    /// (<see cref="HoldsAwaited"/>; Meitou, the server's vendor respawn): the option on and the shop it was saved with waiting for a new vendor
    /// (<see cref="Saving.ShopSave.WaitsForVendor"/>, read by <see cref="KeptShop"/>).
    /// </summary>
    bool KeptForVendor(World world, Platoon p) =>
        world.VendorRespawn && p.Pinned && TownAlive(p.Origin) && p.Saved is { } saved && Saving.ShopSave.WaitsForVendor(saved.Source.Record)
        && KeptShop(world, p) is { VendorAway: true };

    /// <summary>
    /// The shop a town platoon out of the world keeps for its squad: the stored one, else a save's, read from its record once and kept on it
    /// (<see cref="OldShop"/>); null: none.
    /// </summary>
    internal Trading.Shop? KeptShop(World world, Platoon p)
    {
        if (p.Stored is not null) return p.Stored.Shop;
        if (p.Saved is not { } saved || (uint)p.Origin >= (uint)_data.Sites.Count) return null;

        return saved.Shop ??= OldShop(world, p, HomeOf(world, p, _data.Sites[p.Origin]));
    }

    /// <summary>
    /// Whether a squad of <paramref name="templateId"/> of a living nest is made again (its template's <c>regenerates</c>; <c>Platoon::declareDead</c>
    /// asks the platoon's town, a nest's being its nest).
    /// </summary>
    internal bool NestRegenerates(string templateId, int wildSite) =>
        NestPoolsOf(wildSite) is not { Ded: true } && _data.Db.Find(templateId)?.GetBool("regenerates") == true;

    /// <summary>
    /// Whether a town site's pools say it is not wiped out.
    /// </summary>
    bool TownAlive(int site) => site >= 0 && site < _townPools.Length && _townPools[site] is not { Ded: true };

    /// <summary>
    /// The original's regeneration check at a town's load (<c>0x14092a020</c>): each of its resident squads, then each of its roaming ones (in
    /// platoon id order), that lost at least <see cref="RegenerationLoss"/> of its size, while the losses so far fit that pool's current max less
    /// the living (both pools' living, then each mark's losses, counted once for both loops), is marked to be made afresh from its template when it
    /// next comes into the world; a resident one whose template <c>regenerates</c> (platoon <c>+0xd9</c>) is marked with any loss, past both tests.
    /// </summary>
    void CheckRegeneration(World world, int site)
    {
        // A wiped-out town remakes nothing (TownBase::activate runs the pass only while it is not ded).
        if (_townPools[site] is not { Ded: false } pools) return;

        var residents = PoolSquads(world, site, residents: true);
        var roamers = PoolSquads(world, site, residents: false);
        int running = PoolLiving(world, site);
        running = MarkRegeneration(residents, running, pools.Residents.Current, Regenerates);
        MarkRegeneration(roamers, running, pools.Roaming.Current, static _ => false);
    }

    /// <summary>
    /// A town's squads out of the world in one of its pools (<see cref="InTownPool"/>) that the regeneration pass looks at
    /// (<see cref="RegenerationCandidate"/>), with their size and count as the pass reads them (<see cref="PoolSize"/>, <see cref="PoolCount"/>).
    /// </summary>
    List<(Platoon P, int Size, int Living)> PoolSquads(World world, int site, bool residents)
    {
        var squads = new List<(Platoon P, int Size, int Living)>();
        foreach (var p in world.Platoons.All)
        {
            if (!InTownPool(world, p, site, residents) || p.State != PlatoonState.Unloaded || !RegenerationCandidate(p)) continue;

            squads.Add((p, PoolSize(p), PoolCount(world, p)));
        }

        return squads;
    }

    /// <summary>
    /// A platoon's size as the pass reads it (<see cref="SquadFactory.PlatoonSize"/>).
    /// </summary>
    int PoolSize(Platoon p) =>
        SquadFactory.PlatoonSize(_data.Db.Find(p.TemplateId) is { } record ? SquadTemplate.From(record) : null, _settings.SquadSizeMultiplier);

    /// <summary>
    /// A platoon's count as the pools read it (<c>FUN_140792f90</c>): its living while in the world, else the count it kept (<c>+0xa0</c>): a
    /// save's platoon not in the world since the load its <c>char count</c> (<c>FUN_1407ed0f0</c>; the saved character list, dead included), a
    /// never-made one its size, one that left the world since its living then.
    /// </summary>
    int PoolCount(World world, Platoon p)
    {
        if (p is { State: PlatoonState.Unloaded, Unmade: false, Stored: null, Saved: { StoredTick: < 0 } saved })
            return saved.Source.Record.Ints.GetValueOrDefault("char count", saved.Members.Count);

        return p is { State: PlatoonState.Unloaded, Unmade: false, Stored: null, Saved: { } left } ? SavedLiving(left) : LivingOf(world, p);
    }

    /// <summary>
    /// The living of every member of a town's two pools, where the pass starts its running count (<c>FUN_1408f6a40</c> over pool 2, then pool 1:
    /// each member that resolves, whatever its state).
    /// </summary>
    int PoolLiving(World world, int site)
    {
        int living = 0;
        foreach (var p in world.Platoons.All)
        {
            if (!InTownPool(world, p, site, residents: true) && !InTownPool(world, p, site, residents: false)) continue;

            living += PoolCount(world, p);
        }

        return living;
    }

    /// <summary>
    /// Whether a platoon is in one of a town's pools (<see cref="PoolOf"/>). Joining one has no faction test (<c>FUN_1407ec8d0</c>, <b>Verified</b>):
    /// a platoon joins its home town's pool when its faction and the town's owner are both the player's or both not (faction <c>+0x250</c>), so a
    /// town's squads of other factions (the Hub's Mercenary guild) are members. A declared-dead one is out (<c>declareDead</c> erases it); a
    /// campaign's is left to its campaign, and a mod's guest (<see cref="Platoon.Guest"/>) is not one of its host's.
    /// </summary>
    bool InTownPool(World world, Platoon p, int site, bool residents)
    {
        if (p.Origin != site || p.Dead || p.Wild || p.Guest || p.Campaign is not null) return false;

        bool humans = _data.PlayerFactionOf(world) >= 0;
        bool playerTown = humans && _data.IsPlayerFaction(world, _data.FactionOfSite(site));
        if ((humans && _data.IsPlayerFaction(world, p.Faction)) != playerTown) return false;

        return PoolOf(p) == (residents ? 1 : 2);
    }

    /// <summary>
    /// A town platoon's pool (platoon <c>+0xa8</c>, saved as <c>sqt</c>): 1 residents and bar squads, 2 roaming. A save's platoon keeps its
    /// <c>sqt</c> (<c>FUN_1407ed0f0</c> sets it through <c>FUN_1409c44b0</c>, which makes 0 into 1 and 3 or more into 2); one the population made is
    /// in pool 1 when it belongs to its town, unless its template is <c>roaming military</c>, which the town's spawn puts in pool 2
    /// (<c>FUN_14057f4c0</c>, <b>Verified</b>; as <c>SaveCapture</c> writes it).
    /// </summary>
    int PoolOf(Platoon p)
    {
        if (p.Saved is not { } saved) return (p.Pinned || p.MovedOut || p.SlaveCreated) && !RoamingMilitary(p.TemplateId) ? 1 : 2;

        int sqt = saved.Source.Record.Ints.GetValueOrDefault("sqt", 2);
        return sqt >= 2 ? 2 : 1;
    }

    /// <summary>
    /// Marks the squads of a regeneration pass (<c>FUN_14092a020</c>) in order: each that lost something and at least
    /// <see cref="RegenerationLoss"/> of its size while the losses so far fit <paramref name="budget"/> less <paramref name="running"/> (the pools'
    /// living), or that <paramref name="forced"/> passes; each marked adds its losses to the running count, which is returned.
    /// </summary>
    static int MarkRegeneration(List<(Platoon P, int Size, int Living)> squads, int running, float budget, Func<Platoon, bool> forced)
    {
        foreach (var (p, size, living) in squads)
        {
            int lost = size - living;
            if (lost <= 0) continue;
            if ((lost < RegenerationLoss * size || lost > budget - running) && !forced(p)) continue;

            p.Regenerate = true;
            running += lost;
        }

        return running;
    }

    /// <summary>
    /// A town's roaming squad marked by <see cref="CheckRegeneration"/> comes into the world built afresh from its template into the same platoon
    /// (<c>FUN_1404ffad0</c> with +0x118 set deletes its characters and rolls the template), keeping its record (<see cref="TakeRemade"/>). Null,
    /// leaving it as it is, when the template plans no one now.
    /// </summary>
    Squad? RenewRoamer(World world, Platoon p)
    {
        var site = _data.Sites[p.Origin];
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        ReleaseUniques(world, p);
        if (RollTemplate(world, p).Built is not { } built) return null;

        var squad = SpawnSquad(world, built, site, radius, platoonId: p.Id, spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true);
        squad.Purse = p.Purse;
        squad.SpawnSize = built.Plan.TotalMembers;
        MoveOutOfPlayerWalls(world, squad);
        TakeRemade(p, squad, built, null, pinned: false);
        MakeSlavesForPlatoon(world, built, squad, p, site, radius);
        Log($"{site.Town.Name}: {squad.Name} made afresh ({squad.Members.Count})");
        return squad;
    }

    /// <summary>
    /// A platoon made afresh takes its new squad (<c>FUN_1404ffad0</c> builds the template into the same platoon object, so a save writes the squad
    /// into its record, name and handle kept, <c>SaveCapture</c>'s made-from-template path): it holds it as its own with the template's size, and a
    /// save's members are gone (their characters deleted).
    /// </summary>
    static void TakeRemade(Platoon p, Squad squad, BuiltSquad built, TownBuilding? home, bool pinned)
    {
        p.Stored = new StoredSquad { Name = squad.Name, HomeBuilding = home, Pinned = pinned };
        p.Size = built.Plan.TotalMembers;
        p.State = PlatoonState.Loaded;
        p.SquadId = squad.Id;
        p.UnloadAtTick = -1;
        foreach (var m in p.Saved?.Members ?? []) m.Gone = true;
    }

    /// <summary>
    /// A save's platoon whose squad in the world is to gain a member (a returning captive or replacement vendor) holds its squad as its own
    /// from now on, as one made afresh does (<see cref="TakeRemade"/>), but with the same characters: each leaves the save's list
    /// (<see cref="Saving.SavedPopulation.Leave"/>), so the platoon's unload stores them all (<see cref="StoredSquad"/>) and a save writes them all
    /// into its record, name and handle kept. A save's platoon keeps only its own characters, so a member made since would be lost. Nothing for any
    /// other squad. Serial.
    /// </summary>
    internal void AdoptSaved(World world, Squad squad)
    {
        if (world.Platoons.Find(squad.PlatoonId) is not { Saved: not null, Stored: null } p) return;

        var table = world.Characters;
        foreach (var id in squad.Members)
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } cold) world.Saved?.Leave(cold);

        // As TakeRemade: a saved member not in the squad (never made) leaves the record too.
        foreach (var m in p.Saved!.Members) m.Gone = true;
        p.Stored = new StoredSquad { Name = squad.Name, HomeBuilding = squad.HomeBuilding, Pinned = p.Pinned };
    }

    /// <summary>
    /// A wiped shop squad that got its new vendor (the server's vendor respawn) is no longer to be made afresh, unless something else keeps it so
    /// (<see cref="KeptWiped(Platoon)"/>): the mark its shop's wait set (<see cref="KeptWiped(World, Platoon, Squad)"/>) is dropped.
    /// </summary>
    internal void VendorBack(World world, Squad squad)
    {
        if (world.Platoons.Find(squad.PlatoonId) is { Regenerate: true } p && !KeptWiped(p)) p.Regenerate = false;
    }

    /// <summary>
    /// The operator's early vendor respawn in town site <paramref name="site"/> (<see cref="ShopVendorRespawn.Hasten"/>): each shop that waited for
    /// a vendor, by squad template, and whether its vendor came now. Operator steps only (<see cref="World.RunOperatorStep"/>).
    /// </summary>
    internal List<(string TemplateId, bool Now, bool Squad)> HastenVendors(World world, int site, bool squads) =>
        _vendors.Hasten(world, site, squads);

    /// <summary>
    /// One new member of the town squad <paramref name="squad"/> (the server's vendor respawn): a character of CHARACTER record
    /// <paramref name="recordId"/> in squad role <paramref name="role"/>, made as a resident of its home is (<see cref="SpawnMember"/>: a look
    /// rolled for its faction and template, body, kit, name) at a node of its home building, else round the squad's spot, leading the squad when it
    /// has no leader. With <paramref name="atHome"/>, fall back to the town instead of the squad's spot. A unique record must be claimed
    /// by the caller. Returns its id. A roaming seller supplies its current position in <paramref name="near"/>.
    /// </summary>
    internal CharacterId SpawnResident(World world, Squad squad, string recordId, SquadRole role, bool atHome = false,
        CharacterSpawnKind spawnKind = CharacterSpawnKind.Town, bool isRespawn = false, Vector3? near = null)
    {
        var site = squad.Town >= 0 && squad.Town < _data.Sites.Count ? _data.Sites[squad.Town] : null;
        using var setup = world.BeginCharacterSetup();
        var built = ResidentMember(world, squad, recordId, role, atHome ? site : null, near);
        bool hasLeader = !squad.Leader.IsNone;
        var id = SpawnMember(world, built, squad, built.Members[0], hasLeader, player: false, idle: false, yaw: 0, site);
        squad.Members.Add(id);
        if (!hasLeader || role == SquadRole.Leader) squad.Leader = id;
        NotifyCharacterSpawned(world, id, squad, spawnKind, isRespawn);
        setup.Complete();

        Log($"{site?.Town.Name}: {squad.Name} gets a new {world.Characters.Cold(id.Slot)?.Name}");
        return id;
    }

    /// <summary>
    /// Whether the town at <paramref name="site"/> has already been populated once (<see cref="SitePools.Started"/>) or holds saved/pinned squads
    /// (<paramref name="holding"/>, as <see cref="SitesHoldingSquads"/> fills it).
    /// </summary>
    internal bool SiteStarted(int site, IReadOnlySet<int> holding) =>
        holding.Contains(site) || PoolsOf(site) is { Started: true };

    /// <summary>
    /// One new pinned town squad in the loaded town at <paramref name="site"/> holding unique <paramref name="recordId"/> in
    /// <paramref name="role"/> (the server's boss respawn, when the unique's solo squad was dropped after recruitment or a save). Placed at a
    /// matching unowned home building when <paramref name="resident"/>, else at a guard node or the town's centre.
    /// </summary>
    internal CharacterId SpawnTownUnique(World world, TownSite site, string templateId, string recordId, SquadRole role, bool resident,
        out TownBuilding? homeBuilding)
    {
        homeBuilding = null;
        if (_data.Db.Find(templateId) is not { } record || !SquadFactory.IsTemplate(record)) return CharacterId.None;

        var template = SquadTemplate.From(record);
        int townFaction = site.Town.Faction is { } fid ? _data.FactionIndex(fid) : -1;
        var townFactionRecord = townFaction >= 0 ? _data.FactionRecord(townFaction) : null;
        var (home, houseFaction) = resident ? TownUniqueHome(world, site, townFactionRecord, templateId) : (null, null);
        string? wantedFaction = houseFaction ?? template.Faction;
        int faction = wantedFaction is not null && _data.FactionIndex(wantedFaction) is >= 0 and var f ? f : townFaction;
        if (faction < 0 || _data.IsPlayerFaction(world, faction)) return CharacterId.None;

        var (plan, members, key) = OneMember(world, template, templateId, recordId, role, faction, site.Index);
        var built = TownUniqueBuilt(world, site, faction, plan, members, home, key);

        using var setup = world.BeginCharacterSetup();
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        var squad = SpawnSquad(world, built, site, radius, pinned: true, spawnKind: CharacterSpawnKind.BossRespawn, isRespawn: true);
        setup.Complete();
        if (squad.Members.Count == 0) return CharacterId.None;

        homeBuilding = squad.HomeBuilding;
        _states[site.Index].Squads.Add(squad.Id);
        if (PoolsOf(site.Index) is { Ded: true } pools) pools.Ded = false;

        var id = squad.Members[0];
        Log($"{site.Town.Name}: {squad.Name} gets a new {world.Characters.Cold(id.Slot)?.Name}");
        return id;
    }

    /// <summary>
    /// One new pinned squad of <paramref name="template"/> in the loaded town at <paramref name="site"/>, homed in <paramref name="home"/> as a
    /// resident squad the town made is (<see cref="HouseResidents"/>: built from the template, at a spot of the building, stamped on it, its slaves
    /// with it, or those its cages still hold): the server's replacement guards and shop squads. With <paramref name="resident"/> it is that member
    /// alone and the planned <paramref name="slaves"/>. Null when the template plans no one.
    /// Serial.
    /// </summary>
    internal Squad? SpawnTownSquad(World world, TownSite site, SquadTemplate template, TownBuilding home,
        CharacterSpawnKind spawnKind = CharacterSpawnKind.Town, bool isRespawn = false, MemberPlan? resident = null, IReadOnlyList<SquadPlan>? slaves = null)
    {
        var townFactionRecord = TownFaction(site);
        int townFaction = townFactionRecord is null ? -1 : _data.FactionIndex(site.Town.Faction!);
        ulong key = Rng.Mix(SeedSalts.VendorRespawn ^ Rng.Key(world.Characters.PeekNextId()));
        var (at, nearY) = SpotIn(home, world.Seed, key);
        var plan = resident is null ? null : new SquadPlan(template, [resident with { Index = 0, Offset = default }], slaves ?? [], []);
        var built = BuildOne(template, townFaction, townFactionRecord, key, world.Seed, at, siteIndex: site.Index,
            customizers: CustomizersOf(world), tick: world.Tick, residentPlan: plan);
        if (built is null) return null;

        built = built with { NearY = nearY, Home = home };
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, built, site, radius, pinned: true, spawnKind: spawnKind, isRespawn: isRespawn);
        if (built.Plan.Slaves.Count > 0 && !TakeOverSlaves(world, home, squad)) MakeSlaves(world, built, squad, site, radius, _states[site.Index]);
        setup.Complete();

        _states[site.Index].Squads.Add(squad.Id);
        world.Fixtures.StampResidents(home, template.Id);
        ResidentsMade(squad, squad.Members.Count, boost: false);
        Log($"{site.Town.Name}: {squad.Name} made again ({squad.Members.Count})");
        return squad;
    }

    /// <summary>
    /// The living slaves a lost squad left in the cages of <paramref name="home"/> go to its new one, <paramref name="squad"/> (engine choice): those
    /// whose masters are all dead or gone, and those the server's <c>freeOrphanedSlaves</c> freed, who still sit there in shackles
    /// (<see cref="Locks.LockSystem.ShackleSlot"/>, locked again). Without it each wipe of a slave shop added new slaves beside them. False when
    /// the cages hold no slave.
    /// </summary>
    static bool TakeOverSlaves(World world, TownBuilding home, Squad squad)
    {
        var table = world.Characters;
        bool any = false;
        foreach (var cage in world.Fixtures.OfBuilding(home.Key))
        {
            if (cage.Kind != Locks.FixtureKind.Cage || !table.TryResolveNext(cage.Occupant, out int slot) || !table.Next[slot].Alive) continue;
            if (table.Cold(slot) is not { IsPlayer: false } c) continue;

            var shackles = Locks.LockSystem.ShackleSlot(c);
            if (c.SlaveState != 1 && (c.SlaveState != 0 || shackles is null)) continue;

            any = true;
            if (c.SlaveState == 1 && world.Squads.Find(c.SlaveMaster) is { } master && !AllDead(world, master)) continue;

            Locks.FixtureRegistry.Enslave(world, c, squad.Faction, squad.Id);
            if (shackles?.Lock is { } l) (l.Broken, l.Locked) = (false, true);
        }

        return any;
    }

    /// <summary>
    /// Whether town <paramref name="siteIndex"/> is currently loaded in the world.
    /// </summary>
    internal bool TownLoaded(int siteIndex) => siteIndex >= 0 && siteIndex < _states.Length && _states[siteIndex].Status == SiteStatus.Loaded;

    /// <summary>
    /// Prepares a due home refill (<see cref="LabLootGuard.PrepareRefill"/>): with <see cref="World.GuardLabLoot"/> on, guarded labs wait until
    /// all players leave the site and restore missing non-unique spider defenders before exposing fresh container stock.
    /// </summary>
    internal bool PrepareLabLootRefill(World world, int siteIndex, TownBuilding home) => _labLootGuard.PrepareRefill(world, siteIndex, home);

    /// <summary>
    /// Squad ids currently registered on loaded town <paramref name="siteIndex"/>.
    /// </summary>
    internal IReadOnlyList<int> TownSquads(int siteIndex) => siteIndex >= 0 && siteIndex < _states.Length ? _states[siteIndex].Squads : [];

    /// <summary>
    /// Stand down the overflow watch and residents whose hall or street is being removed. Include saved platoons still waiting to load.
    /// </summary>
    internal void WithdrawResidents(World world, TownSite site, string watch, int tier)
    {
        var local = _states[site.Index].Squads;
        foreach (var p in world.Platoons.All.ToArray())
        {
            if (p.Origin != site.Index || !p.Pinned || p.Wild) continue;
            var home = p.State == PlatoonState.Loaded ? world.Squads.Find(p.SquadId)?.HomeBuilding : HomeOf(world, p, site);
            if (!Retire(home, p.TemplateId)) continue;

            local.Remove(p.SquadId);
            Despawn(world, p);
        }

        foreach (int id in local.ToArray())
        {
            if (world.Squads.Find(id) is not { } squad || !Retire(squad.HomeBuilding, squad.TemplateId)) continue;

            foreach (var member in squad.Members)
            {
                Trading.ItemsGone.Note(world, member);
                RemoveMember(world, member);
            }

            world.Squads.Remove(id);
            ForgetSquad(id);
            local.Remove(id);
        }

        bool Retire(TownBuilding? home, string template)
        {
            if (home is null) return template == watch;
            if (Progression.HubPedestrians.StreetTier(home) is { } street) return street > tier;

            return Progression.HubDistrict.HallTier(home) > tier;
        }
    }

    /// <summary>
    /// Count a town's residents once, including pinned platoons restored from a save or a previous visit. Those can load after the town itself.
    /// </summary>
    internal int LivingResidents(World world, TownSite site, string template, string? home = null)
    {
        int count = 0;
        var local = TownSquads(site.Index);
        foreach (int id in local)
        {
            if (world.Squads.Find(id) is not { Dead: false } squad || squad.TemplateId != template) continue;
            if (home is not null && squad.HomeBuilding?.Key != home) continue;

            count += squad.Members.Count(m => Living(world, m));
        }

        foreach (var p in world.Platoons.All)
        {
            if (p.Origin != site.Index || p.TemplateId != template || p.Dead || !p.Pinned || p.Wild) continue;
            bool loaded = p.State == PlatoonState.Loaded;
            if (loaded && local.Contains(p.SquadId)) continue;

            var building = loaded ? world.Squads.Find(p.SquadId)?.HomeBuilding : HomeOf(world, p, site);
            if (home is not null && building?.Key != home) continue;

            count += LivingOf(world, p);
        }

        return count;
    }

    /// <summary>
    /// One new pinned bar squad of <paramref name="template"/> in the loaded town at <paramref name="site"/> (the server's bar recruit respawn,
    /// <see cref="BarRecruitRespawn"/>), placed at a guard node or the town's centre as <see cref="AddBarSquads"/> places one. Null when the
    /// template plans no one. Serial.
    /// </summary>
    internal Squad? SpawnBarSquad(World world, TownSite site, SquadTemplate template, ulong key, Vector3? post = null)
    {
        int townFaction = site.Town.Faction is { } fid ? _data.FactionIndex(fid) : -1;
        var townFactionRecord = townFaction >= 0 ? _data.FactionRecord(townFaction) : null;
        if (townFaction < 0 || _data.IsPlayerFaction(world, townFaction)) return null;

        var spot = post ?? GuardSpot(TownGuardNodes.Of(_data.Db, site.Buildings, world.Walkability), world.Seed, key);
        var at = spot is { } node ? new Vector2(node.X, node.Z) : new Vector2(site.Position.X, site.Position.Z);
        var built = BuildOne(template, townFaction, townFactionRecord, key, world.Seed, at, siteIndex: site.Index,
            customizers: CustomizersOf(world), tick: world.Tick);
        if (built is null) return null;

        if (spot is { } n) built = built with { NearY = n.Y + SpotLift };
        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, built, site, site.Town.SizeRadius * site.Town.TownRadiusMult, pinned: true,
            spawnKind: CharacterSpawnKind.BarRecruitRespawn, isRespawn: true);
        setup.Complete();
        if (squad.Members.Count == 0) return null;

        _states[site.Index].Squads.Add(squad.Id);
        return squad;
    }

    /// <summary>
    /// Removes an expired unhired bar recruit from <paramref name="squad"/> (the server's bar recruit despawn, <see cref="BarRecruitRespawn"/>),
    /// and despawns the squad and its platoon if no living non-player members remain so the bar slot opens for replenishment. Serial.
    /// </summary>
    internal void DespawnBarRecruit(World world, int siteIndex, Squad squad, CharacterId id, Platoon? platoon)
    {
        Trading.ItemsGone.Note(world, id);
        squad.Members.Remove(id);
        if (squad.Leader == id) squad.Leader = CharacterId.None;
        RemoveMember(world, id);

        if (HasLivingNonPlayer(world.Characters, squad)) return;

        if (platoon is not null)
        {
            Despawn(world, platoon, release: false);
        }
        else
        {
            foreach (var member in squad.Members) RemoveMember(world, member);
            world.Squads.Remove(squad.Id);
            ForgetSquad(squad.Id);
        }

        if (siteIndex >= 0 && siteIndex < _states.Length) _states[siteIndex].Squads.Remove(squad.Id);
    }

    /// <summary>
    /// Whether <paramref name="squad"/> still has any living non-player member.
    /// </summary>
    static bool HasLivingNonPlayer(CharacterTable table, Squad squad)
    {
        foreach (var member in squad.Members)
        {
            if (table.TryResolveNext(member, out int slot) && table.Next[slot].Alive
                && table.Cold(slot) is { IsPlayer: false, DiedTick: < 0 })
                return true;
        }

        return false;
    }

    /// <summary>
    /// The home building (and host template faction for a housemate) assigned to resident template <paramref name="templateId"/> in
    /// <paramref name="site"/>; null when the town has no matching unowned building.
    /// </summary>
    (TownBuilding? Building, string? HostFaction) TownUniqueHome(World world, TownSite site, FactionData? faction, string templateId)
    {
        if (!site.Buildings.Any(b => b.CanHouse)) return (null, null);

        foreach (var (building, t) in ResidentHomesOf(world, site, faction))
        {
            if (t.Id == templateId) return (building, null);
            if (t.Housemates.Any(m => m.Id == templateId)) return (building, t.Faction);
        }

        return (null, null);
    }

    /// <summary>
    /// The buildings of the town at <paramref name="site"/> with the resident template housed in each as the town is now
    /// (<see cref="ResidentHomes.Assign(GameDatabase, TownData, FactionData, IReadOnlyList{TownBuilding}, string, IReadOnlySet{string})"/>: the
    /// buildings a human faction owns house nobody), for the town's faction record <paramref name="faction"/>.
    /// </summary>
    internal List<(TownBuilding Building, SquadTemplate Template)> ResidentHomesOf(World world, TownSite site, FactionData? faction,
        Predicate<SquadTemplate>? admit = null)
    {
        string? player = _data.PlayerFaction >= 0 ? _data.FactionRecord(_data.PlayerFaction).Id : null;
        var owned = _data.PlayerOwnedIn(world, site.Index);
        return ResidentHomes.Assign(_data.Db, site.Town, faction, site.Buildings, player, owned, admit);
    }

    /// <summary>
    /// The faction record of the town at <paramref name="site"/>; null for a town with no faction the data knows.
    /// </summary>
    internal FactionData? TownFaction(TownSite site) =>
        site.Town.Faction is { } id && _data.FactionIndex(id) is >= 0 and var index ? _data.FactionRecord(index) : null;

    /// <summary>
    /// The server restored <paramref name="count"/> guards or shop residents to the town squad <paramref name="squad"/>. They go into the
    /// town pool its template is in, so guards beyond the template neither use up what the town's other squads are made afresh from (the
    /// regeneration pass counts the living against the current max, <see cref="CheckRegeneration"/>) nor drain it as they die
    /// (<see cref="Died"/>). <paramref name="boost"/>: members beyond the template at the first fill, which raise the desired max with them as
    /// a made resident squad's size does (<see cref="MadeTown"/>); any other gives back at most what the desired max allows.
    /// </summary>
    internal void ResidentsMade(Squad squad, int count, bool boost)
    {
        if (count <= 0 || (uint)squad.Town >= (uint)_townPools.Length || _townPools[squad.Town] is not { } pools) return;

        var pool = RoamingMilitary(squad.TemplateId) ? pools.Roaming : pools.Residents;
        if (boost) pool.Desired += count;
        pool.Current = boost ? pool.Current + count : MathF.Min(pool.Desired, pool.Current + count);
    }

    /// <summary>
    /// The placement of a single-unique town squad (<see cref="SpawnTownUnique"/>): in its home building, else at a guard node, else at the town's
    /// centre.
    /// </summary>
    BuiltSquad TownUniqueBuilt(World world, TownSite site, int faction, SquadPlan plan, List<BuiltMember> members, TownBuilding? home, ulong key)
    {
        if (home is not null)
        {
            var (at, nearY) = SpotIn(home, world.Seed, key);
            return new BuiltSquad(plan, at, faction, members, nearY, home);
        }

        if (GuardSpot(TownGuardNodes.Of(_data.Db, site.Buildings, world.Walkability), world.Seed, key) is { } node)
            return new BuiltSquad(plan, new Vector2(node.X, node.Z), faction, members, node.Y + SpotLift);

        return new BuiltSquad(plan, new Vector2(site.Position.X, site.Position.Z), faction, members);
    }

    /// <summary>
    /// The built squad <see cref="SpawnResident"/> makes its member from: the one member, the new character's slot as its member index (its own spot
    /// and name rolls), its look rolled as a town squad's (<see cref="BuildOne"/>), at a spot of the squad's home building (<see cref="SpotIn"/>),
    /// else in the supplied town for a returning boss, by a travelling seller or at the squad's own spot.
    /// </summary>
    BuiltSquad ResidentMember(World world, Squad squad, string recordId, SquadRole role, TownSite? town, Vector3? near)
    {
        var (plan, members, key) = OneMember(world, TemplateOf(squad), squad.TemplateId, recordId, role, squad.Faction, squad.Town);

        if (town is not null) return TownUniqueBuilt(world, town, squad.Faction, plan, members, squad.HomeBuilding, key);

        if (squad.HomeBuilding is not { } home)
        {
            var centre = near ?? squad.Position;
            return new BuiltSquad(plan, new Vector2(centre.X, centre.Z), squad.Faction, members, Grounded: true);
        }

        var (at, nearY) = SpotIn(home, world.Seed, key);
        return new BuiltSquad(plan, at, squad.Faction, members, nearY, home);
    }

    /// <summary>
    /// The one way to plan a single new town member of <paramref name="recordId"/>: its place in a squad of <paramref name="template"/>, its age and
    /// its look, rolled from the slot it will take (<c>Key</c>, which its spot rolls from too).
    /// </summary>
    (SquadPlan Plan, List<BuiltMember> Members, ulong Key) OneMember(World world, SquadTemplate template, string? templateId, string recordId,
        SquadRole role, int faction, int town)
    {
        var next = world.Characters.PeekNextId();
        ulong key = Rng.Mix(SeedSalts.VendorRespawn ^ Rng.Key(next));
        bool isAnimal = _data.Db.Find(recordId) is { Type: FcsRecordType.AnimalCharacter };
        float age = isAnimal ? AnimalAge(template, recordId, world.Seed, key) : 1;
        var member = new MemberPlan(recordId, role, next.Slot, default, isAnimal, age);
        int lookSeed = (int)(Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.MemberLook) & 0x7FFFFFFF);
        var look = CreateLook(recordId, _data.FactionRecord(faction).Id, faction, lookSeed, templateId, town, isPlayer: false, isAnimal, options: null,
            CustomizersOf(world), world.Tick, out _);

        return (new SquadPlan(template, [member], [], []), [new(member, look)], key);
    }

    /// <summary>
    /// The rolled age for unique animal <paramref name="recordId"/> from <paramref name="template"/>'s <c>animals</c> / <c>animals2</c> list
    /// (defaulting to 100% when the template does not name it).
    /// </summary>
    static float AnimalAge(SquadTemplate template, string recordId, ulong seed, ulong key)
    {
        ulong roll = Rng.Hash(seed, key, RngPurpose.Spawn, 0);
        foreach (var entry in template.Animals)
            if (entry.Id == recordId) return SquadFactory.AnimalAge(template, entry.V2, roll);
        foreach (var entry in template.Animals2)
            if (entry.Id == recordId) return SquadFactory.AnimalAge(template, entry.V2, roll);

        return SquadFactory.AnimalAge(template, 100, roll);
    }

    /// <summary>
    /// The SQUAD_TEMPLATE a squad was made from, for a member made into it later; a stand-in of its id and name when the data has none.
    /// </summary>
    SquadTemplate TemplateOf(Squad squad) =>
        _data.Db.Find(squad.TemplateId) is { Type: FcsRecordType.SquadTemplate } t
            ? SquadTemplate.From(t)
            : new SquadTemplate { Id = squad.TemplateId, Name = squad.Name };

    /// <summary>
    /// Whether the regeneration pass looks at a platoon at all (<c>FUN_14092a020</c>, <b>Verified</b>): not split off another (its <c>separated</c>
    /// hand null, platoon <c>+0xb8</c>) and <c>canref</c> (<c>+0xd8</c>, true unless a save says otherwise).
    /// </summary>
    static bool RegenerationCandidate(Platoon p)
    {
        if (!p.CanRegenerate || SplitOff(p)) return false;

        return p.Saved is not { } sp || sp.Source.Record.Bools.GetValueOrDefault("canref", true);
    }

    /// <summary>
    /// The one way to ask whether a platoon was split off another (its <c>separated</c> hand set, platoon <c>+0xb8</c>): a split made this session,
    /// or a save's platoon whose record holds the hand. Never test <see cref="Platoon.SeparatedFrom"/> alone, which a save's platoon does not set.
    /// </summary>
    internal static bool SplitOff(Platoon p) =>
        p.SeparatedFrom >= 0 || p.SeparatedFromSquad >= 0 || p.Saved is { SplitOff: true };

    /// <summary>
    /// The living members of a save's platoon: not dead in the save nor since, not gone.
    /// </summary>
    static int SavedLiving(Saving.SavedPlatoon saved) =>
        saved.Members.Count(m => !m.Dead && !m.Gone && (m.Position is not null || m.Source.Medical?.Bools.GetValueOrDefault("dead") != true));

    /// <summary>
    /// Whether an unloaded platoon still has living members to preserve on regeneration (<see cref="World.RegenerateMembersOnlyFix"/>).
    /// </summary>
    bool HasLivingToKeep(World world, Platoon p) =>
        p.Stored is not null ? LivingOf(world, p) > 0 : p.Saved is { } sp && SavedLiving(sp) > 0;

    /// <summary>
    /// Counts living members of <paramref name="squad"/> by record id and returns the remaining room toward <paramref name="target"/>.
    /// </summary>
    internal static (Dictionary<string, int> Counts, int Room) CountLiving(World world, Squad? squad, int target)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int room = target;
        if (squad is null) return (counts, room);

        foreach (var id in squad.Members)
        {
            if (NotDead(world, id) is not { } cold) continue;

            counts[cold.RecordId] = counts.GetValueOrDefault(cold.RecordId) + 1;
            room--;
        }

        return (counts, room);
    }

    /// <summary>
    /// Match one planned slot to one living member of the same record. Keep exhausted records in the counts so callers can distinguish
    /// a filled post from one with no survivors.
    /// </summary>
    internal static bool MatchLiving(Dictionary<string, int> counts, string recordId)
    {
        if (counts.GetValueOrDefault(recordId) <= 0) return false;

        counts[recordId]--;
        return true;
    }

    /// <summary>
    /// Spawns only the missing members of a regenerating squad into <paramref name="squad"/>, leaving living survivors untouched (including renamed
    /// or edited characters).
    /// </summary>
    void TopUpRegenerated(World world, Platoon p, Squad squad)
    {
        if (_data.Db.Find(p.TemplateId) is not { } record || !SquadFactory.IsTemplate(record)) return;

        var template = SquadTemplate.From(record);
        var states = StatesOf(p);
        ulong key = Rng.Mix(SeedSalts.RoamingPool ^ (ulong)p.Id << 8 ^ (ulong)world.Tick << 24);
        var plan = SquadFactory.Plan(_data.Db, template, _settings.SquadSizeMultiplier, world.Seed, key, states);
        var missing = MissingForTopUp(world, p, squad, plan, states);
        if (missing.Count == 0) return;

        AdoptSaved(world, squad);
        bool atHome = p.Origin >= 0 && p.Pinned && squad.HomeBuilding is not null;
        int added = 0;
        foreach (var member in missing)
        {
            if (!TryPrepareTopUpMember(world, squad, member)) continue;

            SpawnResident(world, squad, member.RecordId, member.Role, atHome: atHome,
                spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true);
            added++;
        }

        if (added == 0) return;

        p.Size = Math.Max(p.Size, plan.TotalMembers);
        string place = p.Origin >= 0 && p.Origin < _data.Sites.Count ? _data.Sites[p.Origin].Town.Name : squad.Name;
        Log($"{place}: {squad.Name} topped up (+{added})");
    }

    /// <summary>
    /// Lists the template members absent from <paramref name="squad"/>, preserving living survivors and respecting member caps and world states.
    /// </summary>
    List<MemberPlan> MissingForTopUp(World world, Platoon p, Squad squad, SquadPlan plan, IWorldStates states)
    {
        var (counts, room) = CountLiving(world, squad, plan.Members.Count);
        int living = plan.Members.Count - room;
        var missing = new List<MemberPlan>();
        foreach (var member in plan.Members)
        {
            if (p.MemberCap > 0 && living + missing.Count >= p.MemberCap) break;
            if (MatchLiving(counts, member.RecordId)) continue;

            if (room <= 0 && (counts.ContainsKey(member.RecordId) || plan.Template.ChooseFrom.Any(c => c.Id == member.RecordId))) continue;
            if (_data.Db.Find(member.RecordId) is null || SquadFactory.Gated(_data.Db, states, member.RecordId)) continue;

            if (room <= 0) counts[member.RecordId] = 0;
            room--;
            missing.Add(member);
        }

        return missing;
    }

    /// <summary>
    /// Claims an available unique record and retires any absent former vendor before spawning <paramref name="member"/>.
    /// </summary>
    bool TryPrepareTopUpMember(World world, Squad squad, MemberPlan member)
    {
        if (_data.Db.Find(member.RecordId) is not { } record) return false;
        if (UniqueCharacters.IsUnique(record) && !world.Uniques.TryClaim(member.RecordId)) return false;

        if (squad.Shop is not null && _vendors.IsVendorPost(world, squad.TemplateId, member.RecordId))
            ShopVendorRespawn.RetireAway(world, squad, [new VendorPost(member.RecordId, member.Role)]);

        return true;
    }

    /// <summary>
    /// A town's squad marked for regeneration comes into the world made afresh from its template, in the home it had (<see cref="AtHome"/>) or
    /// without one at its place, into the same platoon (<see cref="TakeRemade"/>: its record kept, its old characters gone). Returns its squad
    /// (null when the template plans no one).
    /// </summary>
    Squad? Regenerate(World world, Platoon p)
    {
        var site = _data.Sites[p.Origin];
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        var home = HomeOf(world, p, site);

        // Its unique members are freed first, so the fresh squad makes them again rather than their replacements.
        ReleaseUniques(world, p);
        var (built, key) = RollTemplate(world, p);
        if (built is null) return null;

        _vendors.Remade(world, SettleOldShop(world, p, home));
        var ownerBuilt = AtHome(built, home, world.Seed, key);
        var squad = SpawnSquad(world, ownerBuilt, site, radius, platoonId: p.Id, pinned: true,
            spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true);
        squad.Purse = p.Purse;
        MoveOutOfPlayerWalls(world, squad, p.Position);
        if (home is not null) world.Fixtures.StampResidents(home, p.TemplateId);
        TakeRemade(p, squad, built, home, pinned: true);
        MakeSlavesForPlatoon(world, ownerBuilt, squad, p, site, radius);
        Log($"{site.Town.Name}: {squad.Name} made afresh ({squad.Members.Count})");
        return squad;
    }

    /// <summary>
    /// The building an unloaded town platoon lives in: the one it was stored with (none when it lost it since,
    /// <see cref="AiSystem.Evict(World, string)"/>), else its save's <c>homebuilding</c> in <paramref name="site"/>.
    /// </summary>
    internal static TownBuilding? HomeOf(World world, Platoon p, TownSite site) =>
        p.Stored is { } stored ? stored.HomeBuilding : p.Saved is { } sp ? Saving.SavedCharacters.SavedHome(world, sp, site) : null;

    /// <summary>
    /// The old squad's building shop (kept when it left the world, else a save's): its containers keep its goods for the fresh one, and an older
    /// save's stock read into its window goes to them. Returns it (null: none).
    /// </summary>
    Trading.Shop? SettleOldShop(World world, Platoon p, TownBuilding? home)
    {
        if (OldShop(world, p, home) is not { } oldShop) return null;

        world.Fixtures.RegisterSite(world, _data, p.Origin);   // the containers, if the town has not loaded them yet (once)
        Trading.TradeSystem.Settle(world, oldShop);
        return oldShop;
    }

    /// <summary>
    /// An unloaded town platoon's shop: the one it kept when it left the world, else a save's (read from its record for a squad at
    /// <paramref name="home"/>); null: none.
    /// </summary>
    Trading.Shop? OldShop(World world, Platoon p, TownBuilding? home)
    {
        if (p.Stored is not null || p.Saved is not { } saved) return p.Stored?.Shop;

        var squad = new Squad { Id = -1, TemplateId = p.TemplateId, Faction = p.Faction, Town = p.Origin, HomeBuilding = home };
        return saved.Shop ?? Saving.ShopSave.Read(world, squad, saved.Source.Record, _data);
    }

    /// <summary>
    /// A template whose members are each by chance can plan no one: a few rolls (engine choice). Null when none plans anyone.
    /// </summary>
    (BuiltSquad? Built, ulong Key) RollTemplate(World world, Platoon p)
    {
        var customizers = CustomizersOf(world);
        long tick = world.Tick;
        var states = StatesOf(p);
        for (int t = 0; t < 8; t++)
        {
            ulong key = Rng.Mix(SeedSalts.RoamingPool ^ (ulong)p.Id << 8 ^ (ulong)world.Tick << 24 ^ (ulong)t << 56);
            var built = BuildRoamer(p.TemplateId, p.Faction, key, world.Seed, p.Position, p.MemberCap, p.SpawnOverrides, p.Origin, customizers, tick,
                states);
            if (built is not null) return (built, key);
        }

        return (null, 0);
    }

    /// <summary>
    /// A save's never-made town squad (<see cref="Platoon.Unmade"/>) comes into the world made from its template into the same platoon, as the
    /// original builds the platoon object it has (<c>FUN_1404ffad0</c>, +0x114 set): in its <c>homebuilding</c> (<see cref="AtHome"/>), it keeps the
    /// save's record, which the next save writes back with its characters and <c>never been activated</c> false (<c>FUN_140372ef0</c>). Returns its
    /// squad (null when the template plans no one).
    /// </summary>
    Squad? MakeUnmade(World world, Platoon p)
    {
        if (p.Origin < 0) return MakeUnmadeWild(world, p);
        var site = _data.Sites[p.Origin];
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        var home = p.Saved is { } sp ? Saving.SavedCharacters.SavedHome(world, sp, site) : null;
        var (built, key) = RollTemplate(world, p);
        if (built is null) return null;

        var ownerBuilt = AtHome(built, home, world.Seed, key);
        var squad = SpawnSquad(world, ownerBuilt, site, radius, platoonId: p.Id, pinned: true);
        squad.Purse = p.Purse;
        MoveOutOfPlayerWalls(world, squad, p.Position);
        if (home is not null) world.Fixtures.StampResidents(home, p.TemplateId);
        p.Stored = new StoredSquad { Name = _data.Db.Find(p.TemplateId)?.Name ?? p.TemplateId, HomeBuilding = home };
        p.Size = built.Plan.TotalMembers;
        p.Unmade = false;

        // Activation clears +0x114 on the platoon itself: once made, no later save rebuilds it from the template, whatever becomes of its squad.
        if (p.Saved is { } made) made.Source.Record.Bools["never been activated"] = false;
        p.State = PlatoonState.Loaded;
        p.SquadId = squad.Id;
        p.UnloadAtTick = -1;
        MakeSlavesForPlatoon(world, ownerBuilt, squad, p, site, radius);
        if (_townLog.Count >= 256) _townLog.RemoveAt(0);
        _townLog.Add($"{site.Town.Name}: {p.Stored.Name} made from its template ({squad.Members.Count})");
        return squad;
    }

    /// <summary>
    /// A save's never-made wild platoon (<see cref="Saving.SaveLoader.UnmadeWild"/>) made from its template into the same platoon where it
    /// was saved, round its nest or (homeless) where it stands. Its generated characters are kept for streaming and written into its original
    /// save record, so neither activation nor a later load rolls its template again. Null when the template plans no one.
    /// </summary>
    Squad? MakeUnmadeWild(World world, Platoon p)
    {
        if (p.Saved is not { } sp || RollTemplate(world, p).Built is not { } built) return null;

        var (centre, homeRadius, nest) = WildHome(sp, p.Position);
        var squad = SpawnSquad(world, built, null, 0, platoonId: p.Id, wild: true, spawnKind: CharacterSpawnKind.Wild);
        squad.HomeCentre = centre;
        squad.HomeRadius = homeRadius;
        BindNest(squad, nest, sp.WildSite);
        squad.Purse = p.Purse;

        p.Stored = new StoredSquad { Name = squad.Name, Pinned = false };
        p.Size = built.Plan.TotalMembers;
        p.Unmade = false;
        sp.Source.Record.Bools["never been activated"] = false;
        p.State = PlatoonState.Loaded;
        p.SquadId = squad.Id;
        p.UnloadAtTick = -1;
        MakeSlavesForPlatoon(world, built, squad, p, null, 0,
            wildCentre: centre, wildRadius: homeRadius, nest: nest, wildSite: sp.WildSite);
        return squad;
    }

    /// <summary>
    /// A town's roamer leaves the world for good (<c>FUN_1406bab60</c> -&gt; <c>FUN_140796b30</c>, <b>Verified</b>): one not intact and not
    /// regenerating takes its living members out of its town's roaming pool, only while the pool is above 0 and with no floor. Its faction's
    /// prosperity drops by 10 (floor 0) with it, pool or not (<c>FUN_1406bab60</c>, while platoon +0xa4 is above 0: its template's expected size,
    /// <see cref="PoolSize"/>, at least 1 for any template that makes someone).
    /// </summary>
    void PayRoamerDespawn(World world, Platoon p, Squad squad)
    {
        if (Intact(world, p)) return;

        LowerProsperity(world, p.Faction, DamagedDespawnProsperity);
        if (p.Regenerate || p.Origin < 0 || p.Origin >= _townPools.Length || _townPools[p.Origin] is not { } pools) return;

        var pool = PoolOf(p) == 1 ? pools.Residents : pools.Roaming;
        if (pool.Current > 0) pool.Current -= squad.Members.Count(m => Living(world, m));
    }

    #endregion

    #region Nests

    /// <summary>
    /// Each nest site's pools, by wild site.
    /// </summary>
    readonly Dictionary<int, SitePools> _nestPools = [];

    /// <summary>
    /// The squared distance within which the camera focus stops a nest making squads (<c>FUN_1408f8740</c>:154-170, 1250 = 35.4 units; before any
    /// candidate is drawn).
    /// </summary>
    public const float NestFocusBlockSquared = 1250;

    /// <summary>
    /// The radius round a nest within which a player's character stops it making squads (<c>FUN_1407866d0</c>, 1250).
    /// </summary>
    public const float NestGuardRadius = 1250;

    /// <summary>
    /// The wild sites that are nests (null: not listed yet; listed again when the wild sites change).
    /// </summary>
    int[]? _nests;
    /// <summary>
    /// The wild site count <see cref="_nests"/> was listed for.
    /// </summary>
    int _nestsOf;

    /// <summary>
    /// A nest site's pools (null: not set up yet).
    /// </summary>
    public SitePools? NestPoolsOf(int wildSite) => _nestPools.GetValueOrDefault(wildSite);

    /// <summary>
    /// The pools of the site a camp stands for (<see cref="NestBuildings"/>' key: a wild site, else <see cref="NestBuildings.TownCamp"/>); null:
    /// none set up.
    /// </summary>
    internal SitePools? CampPools(int camp) => camp >= 0 ? NestPoolsOf(camp) : PoolsOf(-1 - camp);

    /// <summary>
    /// The regeneration pass of a nest's load (<c>FUN_14092a020</c>, slot 5 of <c>NestPopulationManager</c> as of the town's manager, run by
    /// <c>TownBase</c>'s activation <c>FUN_14092dbb0</c> for a nest as for a town while it is not <c>ded</c>, <b>Verified</b>): a nest's squads are
    /// all in its roaming pool, whose loop has no <c>regenerates</c> override, so each save's platoon of the nest out of the world (platoon id
    /// order; <see cref="RegenerationCandidate"/>) that lost at least <see cref="RegenerationLoss"/> of its size, while the losses so far fit the
    /// pool's current max less its living, is marked to be made afresh (<see cref="RegenerateWild"/>). Returns the members so marked.
    /// </summary>
    int CheckNestRegeneration(World world, WildSite site, SiteState state)
    {
        var pools = NestPools(world, site);
        if (pools.Ded) return 0;

        var own = new List<(Platoon P, int Size, int Living)>();
        foreach (var p in world.Platoons.All)
        {
            if (p is not { State: PlatoonState.Unloaded, Dead: false, Saved: { Wild: WildKind.Nest } sp } || sp.WildSite != site.Index)
                continue;

            if (RegenerationCandidate(p)) own.Add((p, PoolSize(p), PoolCount(world, p)));
        }

        MarkRegeneration(own, NestLiving(world, site.Index, state), pools.Roaming.Current, static _ => false);
        return own.Where(o => o.P.Regenerate).Sum(o => o.Size - o.Living);
    }

    /// <summary>
    /// A save's wild platoon marked by <see cref="CheckNestRegeneration"/> comes into the world made afresh from its template at its place, round its
    /// nest, into the same platoon (<c>FUN_1404ffad0</c> with +0x118 set deletes the old characters and builds the template;
    /// <see cref="TakeRemade"/>: its record kept). Null, leaving it as it is, when the template plans no one now.
    /// </summary>
    Squad? RegenerateWild(World world, Platoon p)
    {
        if (p.Saved is not { } sp) return null;

        ReleaseUniques(world, p);
        if (RollTemplate(world, p).Built is not { } built) return null;

        var (centre, homeRadius, nest) = WildHome(sp, p.Position);
        var squad = SpawnSquad(world, built, null, 0, platoonId: p.Id, wild: true,
            spawnKind: CharacterSpawnKind.PlatoonRegenerate, isRespawn: true);
        squad.HomeCentre = centre;
        squad.HomeRadius = homeRadius;
        squad.Purse = p.Purse;
        BindNest(squad, nest, sp.WildSite);
        TakeRemade(p, squad, built, null, pinned: false);
        MakeSlavesForPlatoon(world, built, squad, p, null, 0,
            wildCentre: centre, wildRadius: homeRadius, nest: nest, wildSite: sp.WildSite);
        Log($"{nest?.Name ?? sp.Name}: {squad.Name} made afresh ({squad.Members.Count})");
        return squad;
    }

    /// <summary>
    /// The pools of a nest site: the save's nest state's, else (a nest made now) the original's start, 0.7 x <c>nest resident population</c> of it.
    /// </summary>
    SitePools NestPools(World world, WildSite site)
    {
        if (_nestPools.TryGetValue(site.Index, out var pools)) return pools;

        double now = Hours(world);
        var saved = site.SaveInstance is { } instance ? world.Saved?.Nests.FirstOrDefault(n => n.Instance == instance) : null;
        if (saved is not null)
        {
            pools = SitePools.Read(saved.State, now);
        }
        else
        {
            int n = site.Nest?.NestResidentPopulation ?? 0;
            pools = new SitePools { Roaming = { Desired = n, Current = _settings.NestShare * n, Stamp = now }, Residents = { Stamp = now } };
        }

        _nestPools[site.Index] = pools;
        return pools;
    }

    /// <summary>
    /// Living members of a nest's squads in the world and of the save's squads held by it (what its pool counts).
    /// </summary>
    int NestLiving(World world, int wildSite, SiteState state)
    {
        int n = HoldOf(world, wildSite)?.Members ?? 0;
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is { } squad)
            {
                foreach (var m in squad.Members)
                {
                    if (Living(world, m)) n++;
                }
            }
        }

        return n;
    }

    /// <summary>
    /// Whether the camera focus (none: no test) is within sqrt(<see cref="NestFocusBlockSquared"/>) of the nest centre in 3D, the centre taken on
    /// the ground. A server's world tests every camera that counts (<see cref="SeatCameras"/>).
    /// </summary>
    bool FocusBlocksNest(World world, Vector2 centre)
    {
        if (world.Settings.Server is not null) return CameraBlocksNest(world, centre);

        return _focus is { } f
            && Vector3.DistanceSquared(f, new Vector3(centre.X, world.Walkability.GroundHeight(centre.X, centre.Y), centre.Y)) < NestFocusBlockSquared;
    }

    /// <summary>
    /// <see cref="FocusBlocksNest"/> for a server's cameras: whether any that counts is that near the nest centre.
    /// </summary>
    bool CameraBlocksNest(World world, Vector2 centre)
    {
        if (_cameras.Counting.Count == 0) return false;

        var ground = new Vector3(centre.X, world.Walkability.GroundHeight(centre.X, centre.Y), centre.Y);
        foreach (var camera in _cameras.Counting)
        {
            if (Vector3.DistanceSquared(camera, ground) < NestFocusBlockSquared) return true;
        }

        return false;
    }

    /// <summary>
    /// One nest a tick, in turn over every nest (<c>TownList::vfunc_4</c>'s nest cursor, <b>Verified</b>; the original's frame is the tick here):
    /// when loaded and its pool has room it makes one more squad (built on the population thread): not a wiped-out nest, not one with a player
    /// character within <see cref="NestGuardRadius"/> (it is only weighed then, so a nest left with nothing to make is still found wiped out). The
    /// turn is the tick modulo the nest count, so it needs no saved cursor.
    /// </summary>
    void TopUpNest(World world)
    {
        if (_wildSites is null) return;

        if (_nests is null || _nestsOf != _wildSites.Count)
        {
            _nests = [.. Enumerable.Range(0, _wildSites.Count).Where(i => _wildSites[i].Kind == WildKind.Nest)];
            _nestsOf = _wildSites.Count;
        }

        if (_nests.Length == 0) return;

        int i = _nests[(int)(world.Tick % _nests.Length)];
        if (!_wildLoaded.Contains(i)) return;

        var site = _wildSites[i];
        var state = _wildStates[i];

        // Held only by a squad away.
        if (site.Kind != WildKind.Nest || state.Status != SiteStatus.Loaded || state.Pending || !_active.Contains(site.Zone)) return;

        var centre = _wildCentres[i] ?? site.Spots[0];
        var pools = NestPools(world, site);
        if (pools.Ded) return;

        var players = PlayerSpots(world);
        bool guarded = FocusBlocksNest(world, centre) || PlayerNear(players, centre, NestGuardRadius);

        var budget = new NestBudget(
            (int)MathF.Floor(pools.Roaming.Current), NestLiving(world, i, state), TemplateCounts(world, site, state), state.Made, 4, 1, !guarded,
            centre);
        if (budget.Members >= budget.Cap)
        {
            // No squad fits a full pool. Its remaining members may all belong to broken squads.
            CheckWipe(world, site, state);
            return;
        }

        state.Pending = true;
        long loadId = state.LoadId;
        ulong seed = world.Seed;
        var walk = world.Walkability;
        var regions = RegionsOf(world);
        var spots = players;
        var customizers = CustomizersOf(world);
        long tick = world.Tick;
        if (_work is null)
            SpawnWild(world, BuildNest(site, loadId, seed, walk, regions, spots, budget, customizers, tick));
        else
            QueueWild(site, loadId, centre, () => BuildNest(site, loadId, seed, walk, regions, spots, budget, customizers, tick));
    }

    /// <summary>
    /// Squads per entry of a nest's <c>roaming squads</c> it has now: in the world (the dead ones too, while they lie there) and the save's held ones.
    /// </summary>
    int[] TemplateCounts(World world, WildSite site, SiteState state)
    {
        var entries = site.Nest!.RoamingSquads;
        var counts = new int[entries.Count];
        var hold = HoldOf(world, site.Index);
        for (int i = 0; i < entries.Count; i++)
        {
            counts[i] = hold?.Templates.GetValueOrDefault(entries[i].Id) ?? 0;
            foreach (int id in state.Squads)
            {
                if (world.Squads.Find(id) is { } squad && squad.TemplateId == entries[i].Id && squad.Members.Count > 0) counts[i]++;
            }
        }

        return counts;
    }

    /// <summary>
    /// A squad left the world: no site's squad list names it any more, so the nest wipe test (<see cref="CheckWipe"/>) sees no dangling handle.
    /// </summary>
    internal void ForgetSquad(int id)
    {
        // Removing the squad also removes its filing, so consume the sites backwards.
        var sites = _wildMembership.Of(id);
        for (int i = sites.Count - 1; i >= 0; i--) _wildStates[sites[i]].Squads.Remove(id);
    }

    /// <summary>
    /// A nest that could make no squad (no entry fits or weighs anything) and has no squad left standing is wiped out for good (<c>FUN_140927440</c>,
    /// <c>Nest::vfunc_103</c>): <c>ded</c>, the hour as <c>tod</c>, and "{nest} has been wiped out".
    /// </summary>
    void CheckWipe(World world, WildSite site, SiteState state)
    {
        var pools = NestPools(world, site);
        if (pools.Ded) return;

        foreach (int id in state.Squads)
        {
            // A handle that no longer resolves keeps the nest (FUN_1408f8740).
            if (world.Squads.Find(id) is not { } squad || SquadIntact(world, squad)) return;
        }

        if (KeptWildOf(site.Index).Count > 0) return;

        if (world.Saved is not null)
        {
            foreach (var platoon in world.Platoons.All)
            {
                if (platoon.Saved is not { Wild: WildKind.Nest } saved || saved.WildSite != site.Index) continue;
                if (HoldsSomeone(world, platoon, saved) && Intact(world, platoon)) return;
            }
        }

        pools.Ded = true;
        pools.DiedAt = (float)Hours(world);
        var nest = site.Nest!;
        world.PostAll(Loc.Tr("{1} has been wiped out", nest.ShownName()));
        if (_townLog.Count >= 256) _townLog.RemoveAt(0);
        _townLog.Add($"{nest.Name} (wild site {site.Index}) wiped out");
    }

    /// <summary>
    /// A wild site's squads leave the world: one that is not intact (the squad-intact rule, <see cref="SquadIntact"/>, <b>Verified</b>) takes its
    /// living members out of the pool while it is above 0, with no floor (<c>FUN_140796b30</c>, the original's despawn of a damaged squad it does not
    /// keep); one whose template <c>regenerates</c> is charged nothing (the same function only marks it to be remade).
    /// </summary>
    void PayNestDespawn(World world, WildSite site, SiteState state)
    {
        _nestPools.TryGetValue(site.Index, out var pools);
        foreach (int id in state.Squads)
        {
            if (world.Squads.Find(id) is not { } squad) continue;
            if (SquadIntact(world, squad)) continue;

            int living = squad.Members.Count(m => Living(world, m));

            // Every non-persistent platoon taken out of the world while not intact lowers its faction's prosperity (FUN_1406bab60, its +0xa4, the
            // template's expected size, above 0), nest squads and homeless ones too.
            LowerProsperity(world, squad.Faction, DamagedDespawnProsperity);
            if (_data.Db.Find(squad.TemplateId)?.GetBool("regenerates") == true) continue;
            if (site.Kind == WildKind.Nest && pools is not null && pools.Roaming.Current > 0) pools.Roaming.Current -= living;
        }
    }

    #endregion

    #region Map tooltips

    /// <summary>
    /// Fills <paramref name="into"/> with the population and occupation figures shown in world map tooltips (<c>FUN_140922e60</c>,
    /// <c>FUN_1408f9c50</c>) for every placed town that has pools, resident factions or occupiers, every known or pooled wild camp, and every
    /// occupied player outpost.
    /// </summary>
    internal void CollectMapPopulations(World world, List<MapPlacePopulation> into)
    {
        EnsurePools(world);

        var (townOccupiers, outpostOccupiers) = CollectOccupations(world);
        CollectTownPopulations(world, townOccupiers, into);
        CollectCampPopulations(world, into);
        CollectOutpostPopulations(world, outpostOccupiers, into);
    }

    /// <summary>
    /// Gathers hostile occupier squad names (<c>Package_OccupyTown</c>, Town +0x118) per placed town site and per player outpost number, from both
    /// loaded squads and unloaded occupying platoons.
    /// </summary>
    (Dictionary<int, List<string>> Towns, Dictionary<int, List<string>> Outposts) CollectOccupations(World world)
    {
        var towns = new Dictionary<int, List<string>>();
        var outposts = new Dictionary<int, List<string>>();
        HashSet<int>? loadedPlatoons = null;

        foreach (var squad in world.Squads.All)
        {
            if (Ai.AiSystem.OccupationOf(squad) is not { IsNone: false } destination) continue;
            if (squad.PlatoonId >= 0) (loadedPlatoons ??= []).Add(squad.PlatoonId);

            AddOccupier(world, destination, squad.Name, towns, outposts);
        }

        foreach (var p in world.Platoons.All)
        {
            if (p.Dead || p.State != PlatoonState.Unloaded) continue;
            if (loadedPlatoons is not null && loadedPlatoons.Contains(p.Id)) continue;
            if (!Ai.AiSystem.Occupies(_data.Ai, p.Package)) continue;

            var place = Ai.AiSystem.TownAt(_data, world, new Vector3(p.Position.X, 0, p.Position.Y));
            if (place.IsNone && p.Target >= 0) place = CampaignTown.OfSite(p.Target);
            if (place.IsNone) continue;

            string name = p.Stored?.Name ?? p.Saved?.Name ?? _data.Db.Find(p.TemplateId)?.Name ?? p.TemplateId;
            AddOccupier(world, place, name, towns, outposts);
        }

        return (towns, outposts);
    }

    /// <summary>
    /// Files an occupying squad's <paramref name="name"/> under its placed town site (mapping a player twin back to its placed site) or player
    /// outpost number.
    /// </summary>
    void AddOccupier(World world, CampaignTown destination, string name, Dictionary<int, List<string>> towns,
        Dictionary<int, List<string>> outposts)
    {
        if (destination.Site >= 0)
        {
            AddName(towns, destination.Site, name);
            return;
        }

        if (destination.PlayerTown <= 0) return;

        if (world.Buildings.FindTown(destination.PlayerTown) is { Twin: true } twin && TownTwins.SiteOf(_data, twin) is >= 0 and var site)
            AddName(towns, site, name);
        else
            AddName(outposts, destination.PlayerTown, name);
    }

    /// <summary>
    /// Appends <paramref name="name"/> to <paramref name="map"/>[<paramref name="key"/>].
    /// </summary>
    static void AddName(Dictionary<int, List<string>> map, int key, string name)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(name);
    }

    /// <summary>
    /// Tallies pool-1/pool-2 counts, resident factions (<c>Town + 0xe8</c>) and occupiers for every placed town site that has any non-default data.
    /// </summary>
    void CollectTownPopulations(World world, Dictionary<int, List<string>> occupiersBySite, List<MapPlacePopulation> into)
    {
        int count = _data.Sites.Count;
        if (count == 0) return;

        var actualResidents = new int[count];
        var roamingPop = new int[count];
        var roamingSquads = new int[count];
        var factions = new HashSet<int>?[count];
        bool humans = _data.PlayerFactionOf(world) >= 0;

        TallyTownPlatoons(world, actualResidents, roamingPop, roamingSquads, factions);
        TallyLoadedTownSquads(world, humans, actualResidents, roamingPop, roamingSquads, factions);

        // Workers own disjoint town sets. Keep property, stamp and housing changes live, then publish the rows in site order.
        world.ParallelFor(count, World.ParallelFromJobs, i =>
        {
            bool started = i < _townPools.Length && _townPools[i]?.Started == true;
            CollectBuildingFactions(world, _data.Sites[i], started, humans, ref factions[i]);
        });

        for (int s = 0; s < count; s++)
        {
            var pools = s < _townPools.Length ? _townPools[s] : null;
            bool started = pools?.Started == true;
            occupiersBySite.TryGetValue(s, out var occupiers);

            bool hasFactions = factions[s] is { Count: > 0 };
            bool hasOccupiers = occupiers is { Count: > 0 };
            if (pools is null && actualResidents[s] == 0 && roamingPop[s] == 0 && roamingSquads[s] == 0 && !hasFactions && !hasOccupiers)
                continue;

            int[] sortedFactions = hasFactions ? [.. factions[s]!.Order()] : [];
            IReadOnlyList<string> occupierList = hasOccupiers ? occupiers! : [];
            float resCurrent = pools is null ? 0f : MathF.Round(pools.Residents.Current, 2);
            int resDesired = pools?.Residents.Desired ?? 0;
            int roamCurrent = pools is null ? 0 : (int)pools.Roaming.Current;
            int roamDesired = pools?.Roaming.Desired ?? 0;

            into.Add(new(MapPlaceKind.Town, s, started, pools?.Ded == true, resCurrent, resDesired, actualResidents[s], roamCurrent, roamDesired,
                roamingPop[s], roamingSquads[s], sortedFactions, occupierList));
        }
    }

    /// <summary>
    /// Counts living/kept members and roaming squad counts of all non-wild, non-guest town platoons across their home towns' pools.
    /// </summary>
    void TallyTownPlatoons(World world, int[] actualResidents, int[] roamingPop, int[] roamingSquads, HashSet<int>?[] factions)
    {
        int count = actualResidents.Length;
        foreach (var p in world.Platoons.All)
        {
            if (p.Origin < 0 || p.Origin >= count) continue;

            if (InTownPool(world, p, p.Origin, residents: true))
            {
                actualResidents[p.Origin] += PoolCount(world, p);
                if (p.Faction >= 0) (factions[p.Origin] ??= []).Add(p.Faction);
            }
            else if (InTownPool(world, p, p.Origin, residents: false))
            {
                roamingPop[p.Origin] += PoolCount(world, p);
                roamingSquads[p.Origin]++;
            }
        }
    }

    /// <summary>
    /// Counts freshly spawned loaded town squads that have not been assigned a platoon yet (<c>PlatoonId &lt; 0</c>), avoiding double counting with
    /// <see cref="TallyTownPlatoons"/>.
    /// </summary>
    void TallyLoadedTownSquads(World world, bool humans, int[] actualResidents, int[] roamingPop, int[] roamingSquads, HashSet<int>?[] factions)
    {
        int limit = Math.Min(_states.Length, actualResidents.Length);
        for (int s = 0; s < limit; s++)
        {
            var ids = _states[s].Squads;
            if (ids.Count == 0) continue;

            bool playerTown = humans && _data.IsPlayerFaction(world, _data.FactionOfSite(s));
            foreach (int id in ids)
            {
                if (world.Squads.Find(id) is not { PlatoonId: < 0, Wild: false } squad) continue;
                if ((humans && _data.IsPlayerFaction(world, squad.Faction)) != playerTown) continue;

                int living = squad.Members.Count(m => Living(world, m));
                if (RoamingMilitary(squad.TemplateId))
                {
                    roamingPop[s] += living;
                    if (living > 0) roamingSquads[s]++;
                }
                else
                {
                    actualResidents[s] += living;
                    if (squad.Faction >= 0) (factions[s] ??= []).Add(squad.Faction);
                }
            }
        }
    }

    /// <summary>
    /// Adds resident factions recorded on the buildings of <paramref name="site"/>: any player faction owning a house there (<c>FUN_14059bbd0</c>)
    /// and, once the town has started, each building's resident template faction or the town's own (<c>FUN_14092e4b0</c>, <c>FUN_14057f820</c>).
    /// </summary>
    void CollectBuildingFactions(World world, TownSite site, bool started, bool humans, ref HashSet<int>? set)
    {
        if ((!humans && !started) || site.Buildings.Count == 0) return;

        int townFaction = _data.FactionOfSite(site.Index);
        foreach (var b in site.Buildings)
        {
            string key = b.Key;
            if (humans && world.Fixtures.PropertyOwner(key) is >= 0 and var owner && _data.IsPlayerFaction(world, owner))
            {
                (set ??= []).Add(owner);
                continue;
            }

            if (!started) continue;

            string templateId = world.Fixtures.ResidentsTemplate(b, key);
            if (templateId.Length == 0) continue;

            int faction = TemplateFactionOf(templateId, townFaction);
            if (faction >= 0) (set ??= []).Add(faction);
        }
    }

    /// <summary>
    /// The faction index of squad template <paramref name="templateId"/> (its first <c>faction</c> link), else <paramref name="fallback"/>.
    /// </summary>
    int TemplateFactionOf(string templateId, int fallback)
    {
        if (_data.Db.Find(templateId)?.FirstTarget("faction") is not { } target) return fallback;

        int faction = _data.FactionIndex(target);
        return faction >= 0 ? faction : fallback;
    }

    /// <summary>
    /// Emits pool and living/squad counts for every wild nest that has pools or is known by any player faction.
    /// </summary>
    void CollectCampPopulations(World world, List<MapPlacePopulation> into)
    {
        if (_wildSites is null) return;

        int count = _wildSites.Count;
        for (int i = 0; i < count; i++) _wildStates[i].MapCount = default;

        foreach (var faction in world.Players.Factions)
        {
            foreach (var camp in faction.Camps)
            {
                if ((uint)camp.Site < (uint)count) _wildStates[camp.Site].MapCount.Known = true;
            }
        }

        // Map tooltips only need totals. Skip other wild sites and do not build per-template counts for a future spawn.
        if (world.Saved is not null)
        {
            foreach (var p in world.Platoons.All)
            {
                if (p.ModDrafted || p.Saved is not { Wild: not null } saved) continue;

                int index = saved.WildSite;
                if ((uint)index >= (uint)count || _wildSites[index].Kind != WildKind.Nest) continue;

                ref var totals = ref _wildStates[index].MapCount;
                if (!totals.Known && !_nestPools.ContainsKey(index)) continue;

                int alive = HeldMembers(world, p, saved);
                if (alive == 0) continue;

                totals.Members += alive;
                totals.Squads++;
            }
        }

        for (int i = 0; i < count; i++)
        {
            var site = _wildSites[i];
            if (site.Kind != WildKind.Nest) continue;

            var state = _wildStates[i];
            if (!_nestPools.TryGetValue(i, out var pools) && !state.MapCount.Known) continue;
            pools ??= NestPools(world, site);

            int living = state.MapCount.Members;
            int squads = state.MapCount.Squads;
            if (_keptWild.TryGetValue(i, out var kept))
            {
                squads += kept.Count;
                foreach (var k in kept) living += k.Stored.Members.Count;
            }

            foreach (int id in state.Squads)
            {
                if (world.Squads.Find(id) is not { } squad) continue;

                int alive = 0;
                foreach (var member in squad.Members)
                    if (Living(world, member)) alive++;

                living += alive;
                if (alive > 0) squads++;
            }

            into.Add(new(MapPlaceKind.Camp, i, pools.Started, pools.Ded, MathF.Round(pools.Residents.Current, 2), pools.Residents.Desired, 0,
                (int)pools.Roaming.Current, pools.Roaming.Desired, living, squads, [], []));
        }
    }

    /// <summary>
    /// Emits occupation entries for non-twin player outposts that currently have hostile occupiers.
    /// </summary>
    static void CollectOutpostPopulations(World world, Dictionary<int, List<string>> occupiersByOutpost, List<MapPlacePopulation> into)
    {
        if (occupiersByOutpost.Count == 0) return;

        foreach (var town in world.Buildings.Towns)
        {
            if (town.Twin || !occupiersByOutpost.TryGetValue(town.Number, out var occupiers) || occupiers.Count == 0) continue;

            into.Add(new(MapPlaceKind.Outpost, town.Number, Started: false, Dead: false, 0f, 0, 0, 0, 0, 0, 0, [], occupiers));
        }
    }

    #endregion
}
