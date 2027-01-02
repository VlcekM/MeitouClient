using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// A town a campaign aims at or comes from: a placed town (<see cref="Site"/>, a position in the population's sites) or a player town
/// (<see cref="PlayerTown"/>, its number); as the town a character or squad is in also a wild nest (<see cref="Nest"/>).
/// </summary>
public readonly record struct CampaignTown(int Site, int PlayerTown)
{
    /// <summary>
    /// The wild nest this is (the original's <c>Nest</c>, kept in the town list's second list): its wild site's index + 1; 0: not a nest. Only
    /// the status town and the squad's current town are ever one (<see cref="Ai.AiSystem.StatusTownAt"/>).
    /// </summary>
    public int Nest { get; init; }

    /// <summary>
    /// No town.
    /// </summary>
    public static readonly CampaignTown None = new(-1, 0);
    /// <summary>
    /// Whether this is no town.
    /// </summary>
    public bool IsNone => Site < 0 && PlayerTown <= 0 && Nest <= 0;
    /// <summary>
    /// The placed town at site <paramref name="site"/>.
    /// </summary>
    public static CampaignTown OfSite(int site) => new(site, 0);
    /// <summary>
    /// The player town numbered <paramref name="number"/>.
    /// </summary>
    public static CampaignTown OfPlayer(int number) => new(-1, number);
    /// <summary>
    /// The wild nest of wild site <paramref name="wildSite"/>.
    /// </summary>
    public static CampaignTown OfNest(int wildSite) => new(-1, 0) { Nest = wildSite + 1 };

    /// <summary>
    /// The faction owning this town: a placed town's from the population's site factions, a player town's (an outpost) from the player's
    /// buildings, a nest's from its wild site; -1 for no town, a site outside the population's or a player town that is gone.
    /// </summary>
    public int Owner(World world, PopulationData data)
    {
        if (Nest > 0) return world.SystemOf<PopulationSystem>()?.NestFaction(Nest - 1) ?? -1;
        if (Site < 0) return world.Buildings.FindTown(PlayerTown)?.Owner ?? -1;

        return data.FactionOfSite(Site);
    }
}

/// <summary>
/// A running campaign (the original's <c>CampaignInstance</c>, docs/game/factions-squads-towns.md "Campaigns"). Changed in serial phases only.
/// </summary>
public sealed class CampaignInstance
{
    /// <summary>
    /// The faction whose war manager runs it (a position in the factions).
    /// </summary>
    public required int Faction { get; init; }
    /// <summary>
    /// <c>id c</c>: unique within its faction.
    /// </summary>
    public required int Id { get; init; }
    /// <summary>
    /// <c>dat c</c>: the FACTION_CAMPAIGN.
    /// </summary>
    public required string CampaignId { get; init; }
    /// <summary>
    /// <c>target c</c>: the town it aims at.
    /// </summary>
    public CampaignTown Target { get; set; }
    /// <summary>
    /// <c>enemy c</c>: the target's faction (-1: none).
    /// </summary>
    public int Enemy { get; set; } = -1;
    /// <summary>
    /// <c>home c</c>: the town it comes from.
    /// </summary>
    public CampaignTown Home { get; set; }
    /// <summary>
    /// 0 travel, 1 at the target, 2 ended.
    /// </summary>
    public int Phase { get; set; }
    /// <summary>
    /// The game hour the phase began (saved by Meitou only; the original starts the phase again at load, as Meitou does with
    /// <see cref="PopulationSettings.KeepCampaignClocks"/> off).
    /// </summary>
    public double PhaseStart { get; set; }
    /// <summary>
    /// <c>rd c</c>: the leader has been in the target town.
    /// </summary>
    public bool Reached { get; set; }
    /// <summary>
    /// <c>trig c</c>: a follow-up of this manager is queued.
    /// </summary>
    public bool Trig { get; set; }
    /// <summary>
    /// The leader platoon (-1: none).
    /// </summary>
    public int Leader { get; set; } = -1;
    /// <summary>
    /// Its platoons, in the order they joined.
    /// </summary>
    public List<int> Platoons { get; } = [];
    /// <summary>
    /// The characters it needs (int(<c>num forces</c> × <c>raidSizeMult</c>)) and those it gathered.
    /// </summary>
    public int Required { get; set; }
    /// <summary>
    /// The characters it gathered (see <see cref="Required"/>).
    /// </summary>
    public int Men { get; set; }
    /// <summary>
    /// The game hour its first loaded fight began in the first 4 hours of an assault's phase 1 (<c>FUN_1409c70f0</c>, <b>Verified</b>); -1: none yet,
    /// and at every phase change.
    /// </summary>
    public double FightStart { get; set; } = -1;
    /// <summary>
    /// Its leader platoon fought the player's characters (engine test, <c>PopulationCampaigns.cs</c>).
    /// </summary>
    public bool FoughtPlayer { get; set; }
    /// <summary>
    /// The leader's recorded trail, oldest first (the original's <c>GatherAndMove</c>): its followers' places. Not saved: laid again after a load.
    /// </summary>
    public List<Vector2> Trail { get; } = [];
    /// <summary>
    /// Its leader said the <c>dialog announcement</c> (the character, and the game hour; -1: not yet) and has reached the target. Not saved.
    /// </summary>
    public CharacterId Announcer { get; set; } = CharacterId.None;
    /// <summary>
    /// The game hour its leader said the announcement (-1: not yet; see <see cref="Announcer"/>).
    /// </summary>
    public double AnnouncedAt { get; set; } = -1;
    /// <summary>
    /// The game hour its leader reached the target (-1: not yet). Saved by Meitou only.
    /// </summary>
    public double ArrivedAt { get; set; } = -1;
    /// <summary>
    /// The redirect timer (the original's +0xf0, started the first time the target is found gone or inactive; -1: not started). Not saved or hashed.
    /// </summary>
    public double RedirectStart { get; set; } = -1;
    /// <summary>
    /// Per platoon of a cannibal assault (Package_WarAssault_Cannibal, each platoon's own package instance): the game hour one of its members was
    /// first seen carrying someone; absent: nobody carries. Saved as <c>meitou carry start p&lt;i&gt;</c>
    /// (the original keeps the stamp in the package and saves none).
    /// </summary>
    public Dictionary<int, double> CarryStarts { get; } = [];
}

/// <summary>
/// A queued campaign (<c>req*</c> of the save): due at a game hour against a target.
/// </summary>
public sealed class CampaignRequest
{
    /// <summary>
    /// Stable within the attacker's queue, even after earlier requests leave or a save reloads.
    /// </summary>
    internal int RequestId { get; init; }

    /// <summary>
    /// The FACTION_CAMPAIGN it starts.
    /// </summary>
    public required string CampaignId { get; init; }
    /// <summary>
    /// The target's faction (-1: none).
    /// </summary>
    public int Enemy { get; set; } = -1;
    /// <summary>
    /// The game hour it is due at.
    /// </summary>
    public double Due { get; set; }
    /// <summary>
    /// The town it aims at.
    /// </summary>
    public CampaignTown Target { get; set; }
    /// <summary>
    /// The town it comes from (none: the faction's town nearest the target).
    /// </summary>
    public CampaignTown Home { get; set; }
    /// <summary>
    /// The one counter (+0x58, <b>Verified</b> <c>FUN_1409cb310</c>; not saved) of the delays for a gone target and the starts tried:
    /// the request goes above 10 on a delay, above 100 on a start.
    /// </summary>
    public int Tries { get; set; }
}

/// <summary>
/// A campaign a faction knows (<c>poss*</c>): its last start, the <c>repeat limit</c> clock (0: never started).
/// </summary>
public sealed class KnownCampaign(string id)
{
    /// <summary>
    /// The FACTION_CAMPAIGN's id.
    /// </summary>
    public string Id { get; } = id;
    /// <summary>
    /// The original clock for the first human faction and shared play (0 means never started).
    /// </summary>
    public double LastStart { get; set; }
    /// <summary>
    /// Additional clocks in faction order for hashing and saving. Only clans this campaign has visited need one.
    /// </summary>
    internal SortedDictionary<int, double> ClanStarts { get; } = [];

    /// <summary>
    /// The last start against this particular target, independent of other clans' repeat limits.
    /// </summary>
    internal double LastStartFor(int scope) => scope < 0 ? LastStart : ClanStarts.GetValueOrDefault(scope);

    /// <summary>
    /// Start the repeat limit only for this target.
    /// </summary>
    internal void Started(int scope, double hour)
    {
        if (scope < 0) LastStart = hour;
        else ClanStarts[scope] = hour;
    }

    /// <summary>
    /// Add the clocks stored outside the original campaign record in deterministic order.
    /// </summary>
    internal void HashClanStarts(ref StateHasher h)
    {
        if (ClanStarts.Count == 0) return;

        h.Add(Rng.StableHash(Id));
        h.Add(ClanStarts.Count);
        foreach (var (clan, hour) in ClanStarts)
        {
            h.Add(clan);
            h.Add(hour);
        }
    }
}

/// <summary>
/// A faction's war manager (the original's <c>FactionWarMgr</c>): its next roll, next campaign id, running and queued campaigns
/// and the campaigns it knows.
/// </summary>
public sealed class WarManager
{
    /// <summary>
    /// The faction it runs for (a position in the factions).
    /// </summary>
    public required int Faction { get; init; }
    /// <summary>
    /// <c>updatetime</c>: the game hour of the next roll.
    /// </summary>
    public double UpdateTime { get; set; }
    /// <summary>
    /// <c>fwc id</c>.
    /// </summary>
    public int NextId { get; set; }
    /// <summary>
    /// The running campaigns.
    /// </summary>
    public List<CampaignInstance> Actives { get; } = [];
    /// <summary>
    /// The queued campaigns.
    /// </summary>
    public List<CampaignRequest> Requests { get; } = [];
    /// <summary>
    /// The campaigns the faction knows.
    /// </summary>
    public List<KnownCampaign> Known { get; } = [];
    /// <summary>
    /// Requests queued since the world began (keys their delay rolls; not saved).
    /// </summary>
    internal int Queued { get; set; }

    /// <summary>
    /// Next operator-visible request number. Separate from the random delay sequence and active campaign ids.
    /// </summary>
    internal int NextRequestId { get; set; }

    /// <summary>
    /// The original schedule (-1) belongs to the first player. Each additional clan has its own schedule with this faction.
    /// </summary>
    internal static int Scope(World world, int target) =>
        world.Players.Mode == PlayerMode.FreeClans && world.Players.IsOtherHuman(target) ? target : -1;

    /// <summary>
    /// Running and queued visits block the next territorial roll only for the same target.
    /// </summary>
    internal bool Busy(World world, int scope)
    {
        foreach (var active in Actives)
            if (Scope(world, active.Enemy) == scope) return true;

        foreach (var request in Requests)
            if (Scope(world, request.Enemy) == scope) return true;

        return false;
    }

    /// <summary>
    /// Duplicate requests and follow-up marks belong to the same target's schedule as its repeat limits.
    /// </summary>
    internal bool CanQueue(World world, string id, CampaignTown target, int enemy, bool checkActive, bool mark)
    {
        int scope = Scope(world, enemy);
        foreach (var request in Requests)
            if (request.CampaignId == id && request.Target == target && Scope(world, request.Enemy) == scope)
                return false;

        if (checkActive)
        {
            foreach (var active in Actives)
                if (active.CampaignId == id && active.Target == target && Scope(world, active.Enemy) == scope)
                    return false;
        }

        if (!mark) return true;

        // Walk in list order up to the first marked campaign. Earlier ones keep their mark.
        foreach (var active in Actives)
        {
            if (Scope(world, active.Enemy) != scope) continue;
            if (active.Trig) return false;

            active.Trig = true;
        }

        return true;
    }

    /// <summary>
    /// The known campaign <paramref name="id"/>, added when it is not known yet.
    /// </summary>
    public KnownCampaign Know(string id)
    {
        foreach (var k in Known)
            if (k.Id == id) return k;

        var added = new KnownCampaign(id);
        Known.Add(added);
        return added;
    }
}

/// <summary>
/// Faction campaigns (docs/game/factions-squads-towns.md "Campaigns", docs/simulation.md "Off-screen tier"): one war manager per faction,
/// one runs per tick at a wrapping cursor (<see cref="StepWarManager"/>; every rule reads the game clock): the running campaigns, then the
/// due requests, then the roll when the clock passes <c>updatetime</c>. Campaign squads are platoons kept while their campaign runs; off
/// screen they are moved here (the leader to the target, the others to the leader); loaded, their members act out the phase package's goals
/// (<c>AiSystem.InstallPhasePackage</c>, <see cref="Ai.MissionFormation"/>). Rolls are
/// keyed by the world seed, the faction and the roll's hour, so a run repeats at any thread count.
/// </summary>
public sealed partial class PopulationSystem : IStateHashed
{
    #region Managers

    /// <summary>
    /// Each faction's war manager, by faction; null until <see cref="EnsureWars"/> makes them.
    /// </summary>
    WarManager[]? _wars;
    /// <summary>
    /// The campaign data, read on first use.
    /// </summary>
    CampaignDatabase? _campaignDb;
    /// <summary>
    /// Functionality cache for serial <see cref="TownExit"/> lookups (derived from data, not hashed).
    /// </summary>
    readonly Dictionary<string, Meitou.Data.GameRecord?> _campaignGates = new(StringComparer.Ordinal);

    /// <summary>
    /// Hours between rolls (<b>Verified</b>: +6 in the loader and the update).
    /// </summary>
    public const double RollEveryHours = 6;
    /// <summary>
    /// Reach around a player outpost's outer gate that counts as arrived in phase 0 (matches <see cref="AiSystem"/>'s 250 gate reach).
    /// </summary>
    const float GateArrivalReach = 250;
    /// <summary>
    /// Spawn radius of a campaign squad round its town's centre or its leader (engine stand-in: the original's 700, <c>FUN_1409c4150</c>,
    /// <b>Verified</b>, is the distance outward through the drafting town's first gate, and a squad drafted once there is a leader is made at the
    /// leader platoon's position; docs/game/factions-squads-towns.md "Campaigns").
    /// </summary>
    public const float CampaignSpawnRadius = 700;
    /// <summary>
    /// Distance at which an unloaded follower stops behind its leader (engine choice).
    /// </summary>
    public const float CampaignFollowDistance = 100;
    /// <summary>
    /// Inside this distance of its trail point a follower goes at <see cref="CampaignPaceFactor"/> x the leader's speed (<b>Verified</b>, 70 and 0.9,
    /// <c>FUN_140349e70</c>).
    /// </summary>
    public const float CampaignPaceDistance = 70, CampaignPaceFactor = 0.9f;

    /// <summary>
    /// The war managers, one per faction in faction order (empty before the first look).
    /// </summary>
    public IReadOnlyList<WarManager> Wars => _wars ?? [];

    /// <summary>
    /// A FACTION_CAMPAIGN with its ancestors applied by the live inheritance switch (null: not one).
    /// </summary>
    public CampaignData? CampaignOf(string id) => (_campaignDb ??= new CampaignDatabase(_data.Db)).Find(id, !CampaignAncestorsOnce);

    /// <summary>
    /// The managers, made once: each faction's <c>campaigns</c> list known, the first roll 6 h on; then a loaded save's war states over them, and
    /// the squads of the campaign platoons it links whose package already started take the start's copies (<see cref="Ai.AiSystem.WarLinked"/>).
    /// </summary>
    internal void EnsureWars(World world)
    {
        if (_wars is not null) return;

        _wars = new WarManager[_data.Factions.Count];
        for (int f = 0; f < _wars.Length; f++)
        {
            var m = _wars[f] = new WarManager { Faction = f, UpdateTime = world.GameHours + RollEveryHours };
            foreach (var link in _data.FactionRecord(f).Campaigns)
                if (CampaignOf(link.Id) is not null) m.Know(link.Id);
        }

        if (world.Saved is not { Wars.Count: > 0 } saved) return;

        Saving.WarSave.Read(world, this, saved);
        if (world.SystemOf<Ai.AiSystem>() is not { } ai) return;

        foreach (var p in world.Platoons.All)
            if (p.Campaign is not null && world.Squads.Find(p.SquadId) is { Ai: not null } squad) ai.WarLinked(world, squad);
    }

    /// <summary>
    /// The war manager of <paramref name="faction"/>; null before the managers are made or for no faction.
    /// </summary>
    internal WarManager? WarOf(int faction) => _wars is not null && faction >= 0 && faction < _wars.Length ? _wars[faction] : null;

    #endregion

    #region Prosperity

    /// <summary>
    /// Per second of game time, a faction's prosperity grows while below its cap (<b>Verified</b>, <c>FUN_1402dd680</c>: 0.1).
    /// </summary>
    const double ProsperityPerSecond = 0.1;
    /// <summary>
    /// What a unique's death and a damaged platoon's destroy take off its faction's prosperity (<b>Verified</b>, <c>FUN_1407a6200</c>,
    /// <c>FUN_1406bab60</c>: 100 and 10).
    /// </summary>
    const double UniqueDeathProsperity = 100, DamagedDespawnProsperity = 10;
    /// <summary>
    /// Each faction's prosperity (the FactionUniqueSquadManager's +8, saved as the faction's <c>prosperity</c>), by faction;
    /// null before the first need.
    /// </summary>
    double[]? _prosperity;
    /// <summary>
    /// The tick the prosperity last grew to.
    /// </summary>
    long _prosperityTick;

    /// <summary>
    /// The factions' prosperity, made on first use: the loaded save's value for a faction it names, else the faction's <c>max prosperity</c>
    /// (<b>Verified</b>, <c>FUN_1402ddc90</c> / <c>FUN_1402e0ab0</c> start the value at the cap).
    /// </summary>
    double[] EnsureProsperity(World world)
    {
        if (_prosperity is not null) return _prosperity;

        _prosperityTick = world.Tick;
        var values = new double[_data.Factions.Count];
        for (int f = 0; f < values.Length; f++)
            values[f] = world.Saved?.Prosperity.TryGetValue(_data.FactionRecord(f).Id, out float saved) == true ? saved : _data.FactionRecord(f).MaxProsperity;

        return _prosperity = values;
    }

    /// <summary>
    /// A faction's prosperity (0 for no faction).
    /// </summary>
    internal double ProsperityOf(World world, int faction) =>
        faction >= 0 && faction < _data.Factions.Count ? EnsureProsperity(world)[faction] : 0;

    /// <summary>
    /// Lowers a faction's prosperity, floored at 0 (<c>FUN_1407a6200</c>, <c>FUN_1406bab60</c>); the one place the drops are made.
    /// </summary>
    void LowerProsperity(World world, int faction, double by)
    {
        if (faction < 0 || faction >= _data.Factions.Count) return;

        var values = EnsureProsperity(world);
        values[faction] = Math.Max(0, values[faction] - by);
    }

    /// <summary>
    /// At each look: the uniques that died since the last (<see cref="UniqueCharacters.Died"/>) cost their faction 100, then every faction
    /// below its cap gains 0.1 per second of game time since the last look (<c>FUN_1402dd680</c>; no clamp to the cap in the add). The original's
    /// period is the faction's accumulated frame time, which nothing else reads (<b>Unknown</b>).
    /// </summary>
    void StepProsperity(World world)
    {
        var values = EnsureProsperity(world);
        foreach (int faction in world.Uniques.TakeFallen()) LowerProsperity(world, faction, UniqueDeathProsperity);

        double seconds = (world.Tick - _prosperityTick) * (double)world.TickSeconds;
        _prosperityTick = world.Tick;
        for (int f = 0; f < values.Length; f++)
            if (values[f] < _data.FactionRecord(f).MaxProsperity) values[f] += seconds * ProsperityPerSecond;
    }

    #endregion

    #region Campaign steps

    /// <summary>
    /// The faction whose war manager runs next (the original's global cursor <c>DAT_14212e314</c>); not saved, hashed.
    /// </summary>
    int _warCursor;

    /// <summary>
    /// The campaign step: the factions' prosperity grows, the managers are made if needed and the campaigns move on by the check's game seconds.
    /// </summary>
    void StepCampaigns(World world)
    {
        StepProsperity(world);
        EnsureWars(world);
        MoveCampaigns(world, _settings.CheckEveryTicks * world.TickSeconds);
    }

    /// <summary>
    /// One war manager per tick, at a cursor that wraps over the factions (<c>FUN_1402e74f0</c>, <b>Verified</b>: every call adds its time to
    /// all factions, then runs the faction clock and the war manager <c>FUN_1409cb310</c> of the faction at the cursor only, and advances the
    /// cursor): the running campaigns, then the due requests, then the roll when the clock passes <c>updatetime</c>.
    /// </summary>
    void StepWarManager(World world)
    {
        EnsureWars(world);
        if (_wars!.Length == 0) return;

        if (_warCursor >= _wars.Length) _warCursor = 0;
        var m = _wars[_warCursor];
        _warCursor = (_warCursor + 1) % _wars.Length;

        double now = world.GameHours;
        for (int i = 0; i < m.Actives.Count; i++)
            if (UpdateCampaign(world, m, m.Actives[i], now)) m.Actives.RemoveAt(i--);
        UpdateRequests(world, m, now);
        if (now > m.UpdateTime || m.UpdateTime == 0)
        {
            double at = m.UpdateTime;
            m.UpdateTime = now + RollEveryHours;
            Roll(world, m, at, now);
        }
    }

    #endregion

    #region Towns

    /// <summary>
    /// The centre of a campaign town (XZ): a site's centre or a player town's position; the origin when the player town is gone.
    /// </summary>
    Vector2 CentreOf(World world, CampaignTown t)
    {
        if (t.Site >= 0) return SiteCentre(t.Site);

        var town = world.Buildings.FindTown(t.PlayerTown);
        return town is null ? default : new Vector2(town.Position.X, town.Position.Z);
    }

    /// <summary>
    /// A town's radius (<c>Town::getRadius</c>, <b>Verified</b> <c>FUN_140926eb0</c>): a placed town's <see cref="TownSite.Radius"/>
    /// (<c>town radius mult</c> × its type base); a player town's own (<see cref="Construction.PlayerTown.Radius"/>, 2500 when it is gone).
    /// </summary>
    float RadiusOf(World world, CampaignTown t)
    {
        if (t.Site >= 0) return _data.Sites[t.Site].Radius;

        return world.Buildings.FindTown(t.PlayerTown)?.Radius ?? 2500;
    }

    /// <summary>
    /// A campaign town's name: the site's town name, the player town's, else the player faction's name.
    /// </summary>
    internal string NameOf(World world, CampaignTown t)
    {
        if (t.Site >= 0) return _data.Sites[t.Site].Town.Name;

        string? name = world.Buildings.FindTown(t.PlayerTown)?.Name;
        if (name is not null) return name;

        return _data.PlayerFactionOf(world) is >= 0 and var pf ? _data.FactionRecord(pf).Name : "";
    }

    /// <summary>
    /// <see cref="NameOf"/> as the mods' text sources show it, for the player's messages.
    /// </summary>
    string ShownNameOf(World world, CampaignTown t)
    {
        if (!ShownText.Any) return NameOf(world, t);
        if (t.Site >= 0) return _data.Sites[t.Site].Town.ShownName();
        if (world.Buildings.FindTown(t.PlayerTown) is { } town) return world.ShownName(town);

        return _data.PlayerFactionOf(world) is >= 0 and var pf ? World.ShownName(_data.FactionRecord(pf)) : "";
    }

    /// <summary>
    /// Campaign <paramref name="c"/>'s <c>display name</c> as the mods' text sources show it, for the player's messages.
    /// </summary>
    static string Shown(CampaignData c) => ShownText.Record(c.Id, c.DisplayName, "display name");

    /// <summary>
    /// Whether a campaign town is still there: a site in range, or a player town that stands.
    /// </summary>
    bool Exists(World world, CampaignTown t) => t.Site >= 0 ? t.Site < _data.Sites.Count : world.Buildings.FindTown(t.PlayerTown) is not null;

    /// <summary>
    /// Whether a campaign's town no longer is (its base was taken down). A nest's marker (<see cref="CampaignTown.Nest"/>) is not looked up.
    /// </summary>
    bool Gone(World world, CampaignTown t) => t.Nest <= 0 && !Exists(world, t);

    /// <summary>
    /// Whether the town is of the player's faction: an outpost of it, or a placed town whose faction it is (the original's "player town" tests read
    /// the town's faction, Faction +0x250, not its kind).
    /// </summary>
    internal bool OfPlayerFaction(World world, CampaignTown t) => PlayerFactionAt(world, t) >= 0;

    /// <summary>
    /// The player faction whose town it is, as <see cref="OfPlayerFaction"/> tells; -1 for any other town.
    /// </summary>
    int PlayerFactionAt(World world, CampaignTown t)
    {
        if (_data.PlayerFactionOf(world) < 0 || t.Nest > 0) return -1;

        int owner = t.Site >= 0 ? _data.FactionOfSite(t.Site) : world.Buildings.FindTown(t.PlayerTown)?.Owner ?? -1;
        return owner >= 0 && _data.IsPlayerFaction(world, owner) ? owner : -1;
    }

    /// <summary>
    /// The level of a town of the player's faction (Town +0x388): an outpost's worked out live (<see cref="TownLevel"/>), a placed town's as last
    /// recalculated or saved (<see cref="TownLevels.Of"/>).
    /// </summary>
    internal int LevelOf(World world, CampaignTown t) => t.Site >= 0 ? _levels.Of(world, t.Site) : TownLevel(world, t.PlayerTown);

    /// <summary>
    /// The town of <paramref name="faction"/> (the player's) whose centre is nearest <paramref name="at"/> (X/Z, at any distance), among its
    /// placed towns (nest markers and nulls left out) and outposts (not those standing for a placed town, <see cref="TownTwins"/>), and the placed
    /// towns <paramref name="alsoSite"/> takes; none when there is none.
    /// </summary>
    CampaignTown NearestPlayerFactionTown(World world, int faction, Vector2 at, Func<TownSite, bool> alsoSite)
    {
        var best = CampaignTown.None;
        float bestD = float.MaxValue;
        foreach (var site in _data.Sites)
        {
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;
            if (_data.FactionOfSite(site.Index) != faction && !alsoSite(site)) continue;

            float d = Vector2.DistanceSquared(at, SiteCentre(site.Index));
            if (d < bestD) (best, bestD) = (CampaignTown.OfSite(site.Index), d);
        }

        foreach (var pt in world.Buildings.Towns)
        {
            if (pt.Owner != faction || TownTwins.SiteOf(_data, pt) >= 0) continue;

            float d = Vector2.DistanceSquared(at, new Vector2(pt.Position.X, pt.Position.Z));
            if (d < bestD) (best, bestD) = (CampaignTown.OfPlayer(pt.Number), d);
        }

        return best;
    }

    /// <summary>
    /// Build mode closed (<c>FUN_1404d1870</c>, <b>Verified</b>): the town nearest the closing seat's camera focus (X/Z, at any distance:
    /// <c>FUN_140927e40</c> with 1e8) of that seat's faction, or flagged by a purchase (Town +0x3d0; Meitou: holding a building the faction owns), has
    /// its level recalculated (<c>FUN_14048c200</c>). An outpost's level is worked out live, so only a placed town's is kept (<see cref="TownLevels"/>).
    /// </summary>
    void RecalculateLevelAtFocus(World world, int seatId)
    {
        Vector3? focus;
        int player;
        if (world.Settings.Server is null || seatId == 0)
        {
            focus = _focus;
            player = _data.PlayerFactionOf(world);
        }
        else if (world.Players.Seat(seatId) is { Faction.Exists: true } seat)
        {
            focus = FocusOf(seatId) ?? seat.ViewPosition;
            player = seat.Faction.Index;
        }
        else
        {
            return;
        }

        if (focus is not { } at || player < 0) return;

        var owned = world.Fixtures.OwnedProperties(player);
        bool Bought(TownSite site) => owned.Count > 0 && site.Buildings.Any(b => owned.Contains(b.Key));
        var town = NearestPlayerFactionTown(world, player, new Vector2(at.X, at.Z), Bought);
        if (town.Site >= 0) _levels.Recalculate(world, town.Site, player);
    }

    /// <summary>
    /// Writes the placed towns' recalculated levels into their states (<see cref="TownLevels.Write"/>).
    /// </summary>
    internal void WriteTownLevels(Meitou.Data.Save.SaveGame game) => _levels.Write(game);

    /// <summary>
    /// The town a position is in (within its radius, XZ): placed towns in site order, then the player's;
    /// <see cref="CampaignTown.None"/> outside every town.
    /// </summary>
    CampaignTown TownAt(World world, Vector2 at)
    {
        foreach (var site in _data.Sites)
        {
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;

            float r = site.Radius;
            if (r > 0 && Vector2.DistanceSquared(at, SiteCentre(site.Index)) <= r * r)
                return CampaignTown.OfSite(site.Index);
        }

        foreach (var town in world.Buildings.Towns)
        {
            float r = RadiusOf(world, CampaignTown.OfPlayer(town.Number));
            if (Vector2.DistanceSquared(at, new Vector2(town.Position.X, town.Position.Z)) <= r * r)
                return CampaignTown.OfPlayer(town.Number);
        }

        return CampaignTown.None;
    }

    /// <summary>
    /// The faction's own town nearest a point (XZ; every placed town of the faction), none when it has no town.
    /// </summary>
    CampaignTown NearestOwnTown(int faction, Vector2 at)
    {
        int best = -1;
        float bestD = float.MaxValue;
        foreach (var site in _data.Sites)
        {
            if (_data.FactionOfSite(site.Index) != faction) continue;

            float d = Vector2.DistanceSquared(at, SiteCentre(site.Index));
            if (d < bestD) (best, bestD) = (site.Index, d);
        }

        return best < 0 ? CampaignTown.None : CampaignTown.OfSite(best);
    }

    /// <summary>
    /// The BIOME_GROUP id at a point (null without a biome map).
    /// </summary>
    string? BiomeAt(Vector2 at) => _data.BiomeGroupAt(at);

    #endregion

    #region The roll

    /// <summary>
    /// The tick <see cref="_presentTowns"/> was gathered on (-1: never).
    /// </summary>
    long _presentTick = -1;
    /// <summary>
    /// The towns with a member of their own clan present, gathered once a tick for <see cref="TownActive"/>.
    /// </summary>
    readonly HashSet<CampaignTown> _presentTowns = [];

    /// <summary>
    /// The roll (<c>FUN_1409cb310</c>): each <c>territorial triggers</c> campaign the faction knows with a target passes with its chance;
    /// one passer is drawn by chance and started. <paramref name="at"/> is the roll's hour (the stored <c>updatetime</c>), which keys the rolls.
    /// </summary>
    void Roll(World world, WarManager m, double at, double now)
    {
        if (m.Known.Count == 0) return;

        var humans = _data.PlayerFactionsOf(world);
        for (int k = 0; k < humans.Length; k++)
        {
            int player = humans[k];
            if (player < 0 || m.Busy(world, WarManager.Scope(world, player))) continue;

            RollAgainst(world, m, at, now, player, k);
        }
    }

    /// <summary>
    /// <see cref="Roll"/> of the campaigns that target faction <paramref name="player"/>, the <paramref name="k"/>th a human plays: the first's
    /// rolls are keyed as a single player's always were, the others' by their faction as well.
    /// </summary>
    void RollAgainst(World world, WarManager m, double at, double now, int player, int k)
    {
        int living = -1;
        ulong time = BitConverter.DoubleToUInt64Bits(at) ^ (k == 0 ? 0UL : Rng.Mix((ulong)player));
        var passers = new List<(CampaignData C, CampaignTown Target, CampaignTown Home, float Chance)>();
        for (int i = 0; i < m.Known.Count; i++)
        {
            var known = m.Known[i];
            if (CampaignOf(known.Id) is not { TerritorialTriggers: true } c) continue;
            if (!FindTarget(world, m.Faction, c, player, out var target, out var home)) continue;

            if (living < 0) living = PlayerLiving(world, player);
            float chance = Chance(world, m, c, known, target, now, living);
            if (chance <= 0) continue;

            ulong roll = Rng.Hash(world.Seed, (ulong)m.Faction << 32 | (uint)i, RngPurpose.Campaign, time ^ SeedSalts.CampaignPass);
            if (chance > Rng.Float(roll)) passers.Add((c, target, home, chance));
        }

        if (passers.Count == 0) return;

        float total = passers.Sum(p => p.Chance);
        float pick = Rng.Float(Rng.Hash(world.Seed, (ulong)m.Faction << 32, RngPurpose.Campaign, time ^ SeedSalts.CampaignDraw)) * total;
        var chosen = passers[^1];
        foreach (var p in passers)
        {
            if ((pick -= p.Chance) < 0)
            {
                chosen = p;
                break;
            }
        }

        StartTerritorial(world, m, chosen.C, chosen.Target, chosen.Home, player, now);
    }

    /// <summary>
    /// Territorial rolls already chose the attacker. Keep it even for a campaign with a request override.
    /// </summary>
    void StartTerritorial(World world, WarManager m, CampaignData campaign, CampaignTown target, CampaignTown home, int player, double now)
    {
        if (!LocalRaid(world, campaign, target) && !RaidOperations.Full(world, this, campaign, player))
        {
            Start(world, m, campaign, target, home, now);
            return;
        }

        if (world.Offline.RaidBlocked(player)) return;

        EnqueueCampaign(world, m, campaign, target, home, player, now, now);
    }

    /// <summary>
    /// The living characters of human faction <paramref name="faction"/> (the population gate counts them).
    /// </summary>
    static int PlayerLiving(World world, int faction)
    {
        int n = 0;
        var prev = world.Characters.Previous;
        for (int i = 0; i < prev.Length; i++)
            if (prev[i].Alive && world.Characters.Cold(i) is { IsPlayer: true, DiedTick: < 0 } cold && world.Players.OfCharacter(cold)?.Index == faction) n++;

        return n;
    }

    /// <summary>
    /// A roll's chance (<c>CampaignData::vfunc_1</c>), 0 on any failure: the player's living characters ≥ <c>target population min</c> and, against
    /// a town of the player's faction, its level (<see cref="LevelOf"/>, Town +0x388) ≥ <c>target tech level &gt;=</c>;
    /// the <c>repeat limit</c> passed; world states and leader; then the distance falloff from the faction's nearest town.
    /// </summary>
    float Chance(World world, WarManager m, CampaignData c, KnownCampaign known, CampaignTown target, double now, int living)
    {
        if (living < c.TargetPopulationMin) return 0;
        if (OfPlayerFaction(world, target) && LevelOf(world, target) < c.TargetTechLevel) return 0;

        double last = known.LastStartFor(WarManager.Scope(world, target.Owner(world, _data)));
        if (last > 0 && now <= last + c.RepeatLimitHours) return 0;

        if (!WorldStatesPass(world, c, target)) return 0;

        var at = CentreOf(world, target);
        var nearest = NearestOwnTown(m.Faction, at);
        if (nearest.IsNone) return 0;

        return c.RollChance(Vector2.Distance(at, CentreOf(world, nearest)), _settings.RaidFrequencyMult);
    }

    /// <summary>
    /// The world-state gate (<c>vfunc_2</c>): every <c>world state</c> has its value, and there is no <c>special leader</c> or one of them is alive
    /// (an untracked one counts as alive). The target clan supplies relations and unique outcomes. Leader availability is always global.
    /// </summary>
    bool WorldStatesPass(World world, CampaignData c, CampaignTown target)
    {
        int player = PlayerFactionAt(world, target);

        foreach (var (state, value) in c.WorldStates)
            if (!IWorldStates.Passes(States, _data.Db, state, value ? 1 : 0, player)) return false;

        if (c.SpecialLeaders.Count == 0) return true;

        foreach (var leader in c.SpecialLeaders)
            if (world.Uniques.IsAlive(leader)) return true;

        return false;
    }

    /// <summary>
    /// A target and home (<c>CampaignData::vfunc_0</c>): the towns of <paramref name="enemy"/> (the player's for rolls) in the faction's
    /// <c>biomes</c>, else all of them, less those not active (<see cref="TownActive"/>, Town slot 70), those with hostile occupiers when the
    /// campaign is not hostile (Town +0x128, <see cref="Ai.AiSystem.Occupied"/>), and those in its <c>no-go zones</c> unless the campaign ignores
    /// them; then the first source town in site order with one of its 5 nearest candidates within <c>range far</c> is the home, that candidate the
    /// target.
    /// </summary>
    internal bool FindTarget(World world, int faction, CampaignData c, int enemy, out CampaignTown target, out CampaignTown home)
    {
        target = home = CampaignTown.None;
        var candidates = ActiveCandidates(world, faction, c, EnemyTowns(world, enemy));
        if (candidates.Count == 0) return false;

        bool strict = _data.FactionRecord(faction).BooksBounties;
        foreach (var site in _data.Sites)
        {
            if (_data.FactionOfSite(site.Index) != faction) continue;
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;
            if (strict && site.Town.Type is TownType.Village or TownType.PointOfInterest or TownType.Prison or TownType.SlaveCamp) continue;

            var from = SiteCentre(site.Index);
            foreach (var t in candidates.OrderBy(t => Vector2.DistanceSquared(from, CentreOf(world, t))).Take(5))
            {
                if (c.RangeFar > 0 && Vector2.Distance(from, CentreOf(world, t)) > c.RangeFar) continue;

                target = t;
                home = CampaignTown.OfSite(site.Index);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The towns of <paramref name="enemy"/>: the faction's placed towns (nest markers and nulls left out), and for the player's faction its
    /// outposts too, but those standing for a placed town (<see cref="TownTwins"/>, the same town) (<c>CampaignData::vfunc_0</c> and its fallback
    /// <c>FUN_140928d60</c> take every town of the faction, <b>Verified</b>).
    /// </summary>
    internal List<CampaignTown> EnemyTowns(World world, int enemy)
    {
        var all = new List<CampaignTown>();
        foreach (var site in _data.Sites)
        {
            if (_data.FactionOfSite(site.Index) != enemy) continue;
            if (site.Town.Type is TownType.NestMarker or TownType.Null) continue;

            all.Add(CampaignTown.OfSite(site.Index));
        }

        if (!_data.IsPlayerFaction(world, enemy)) return all;

        foreach (var town in world.Buildings.Towns)
            if (town.Owner == enemy && TownTwins.SiteOf(_data, town) < 0) all.Add(CampaignTown.OfPlayer(town.Number));

        return all;
    }

    /// <summary>
    /// The candidates among <paramref name="all"/>: those in the faction's biomes (all of them when none is), less the inactive ones, the occupied
    /// ones when the campaign is not hostile, and the no-go zones unless the campaign ignores them.
    /// </summary>
    List<CampaignTown> ActiveCandidates(World world, int faction, CampaignData c, List<CampaignTown> all)
    {
        if (all.Count == 0) return all;

        var fd = _data.FactionRecord(faction);
        var candidates = all.Where(t => BiomeAt(CentreOf(world, t)) is { } b && fd.Biomes.Any(x => x.Id == b)).ToList();
        if (candidates.Count == 0) candidates = all;

        candidates.RemoveAll(t => !TownActive(world, t)
            || (c.IsHostile ? world.Offline.RaidBlocked(t.Owner(world, _data)) : AiSystem.Occupied(world, t)));
        if (!c.IgnoresNogoZones && fd.NoGoZones.Count > 0)
            candidates.RemoveAll(t => BiomeAt(CentreOf(world, t)) is { } b && fd.NoGoZones.Any(x => x.Id == b));

        return candidates;
    }

    /// <summary>
    /// Whether a town is active (Town vtable slot 70, <c>FUN_140929eb0</c>, <b>Verified</b>): a zone of it is loaded, and for a town of the player's
    /// faction a member of the faction's platoons has it as its current town (<c>Character</c> slot 15, the AI's rule
    /// <see cref="Ai.AiSystem.TownAt"/>: the nearest town whose radius holds it, so a nearer town takes precedence). So raids and redirects aim only
    /// at a player town the player is at. The loaded-zone test of a player town is not made: the member standing in it keeps its own zone loaded
    /// (the town's zone list is not modelled).
    /// </summary>
    bool TownActive(World world, CampaignTown t)
    {
        if (t.Site >= 0)
        {
            if (!_active.Contains(_data.Sites[t.Site].Zone)) return false;
            if (_data.PlayerFactionOf(world) < 0 || !_data.IsPlayerFaction(world, _data.FactionOfSite(t.Site)))
                return true;
        }

        if (_presentTick != world.Tick)
        {
            // The towns the player's characters are in, worked out once a tick (serial).
            _presentTick = world.Tick;
            _presentTowns.Clear();
            var prev = world.Characters.Previous;
            for (int i = 0; i < prev.Length; i++)
            {
                if (!prev[i].Alive || world.Characters.Cold(i) is not { IsPlayer: true } member) continue;

                var here = AiSystem.TownAt(_data, world, prev[i].Position);
                if (here.IsNone) continue;
                if (!CountsForTarget(world, member, here.Owner(world, _data))) continue;

                _presentTowns.Add(here);
            }
        }

        return _presentTowns.Contains(t);
    }

    /// <summary>
    /// A player outpost's level (Town +0x388, the save's <c>plevel</c>; <see cref="TownLevels.Level"/>, recomputed by the original when towns merge
    /// and at the close of build mode; Meitou works it out live) over its buildings of the player's faction, finished, damaged or not (the original's
    /// query tests only the faction). An outpost standing for a placed town (<see cref="TownTwins"/>) has the placed town's level.
    /// </summary>
    internal int TownLevel(World world, int number)
    {
        var town = world.Buildings.FindTown(number);
        if (town is not null && TownTwins.SiteOf(_data, town) is >= 0 and var site) return _levels.Of(world, site);

        return LevelCountsOf(world, number).Level;
    }

    /// <summary>
    /// The figures a player town's level is worked out from (<see cref="TownLevels.Count"/>), for the town panel's tier tooltip: an outpost's over its
    /// buildings of the player's faction (<see cref="TownLevel"/>'s), a placed town's twin's over what the next recalculation at the close of build
    /// mode takes (<see cref="TownLevels.CountOf"/>), so they can be ahead of its kept level. An outpost's building is one whose town, else the town of
    /// the building it stands in, is the outpost (<see cref="Construction.TownLookup.MemberKey"/>; the original's query takes the town of the
    /// building's root object, <c>FUN_1400f6c20</c>), so furniture saved without a town of its own counts in its house's outpost (#3043).
    /// </summary>
    internal TownLevelCounts LevelCountsOf(World world, int number)
    {
        var town = world.Buildings.FindTown(number);
        int owner = town is not null && _data.IsPlayerFaction(world, town.Owner) ? town.Owner : _data.PlayerFactionOf(world);
        if (town is not null && TownTwins.SiteOf(_data, town) is >= 0 and var site) return _levels.CountOf(world, site, owner);

        return _levels.Count(RecordsIn(world, number, owner));
    }

    /// <summary>
    /// The records of <paramref name="owner"/>'s buildings in outpost <paramref name="number"/>.
    /// </summary>
    static IEnumerable<string> RecordsIn(World world, int number, int owner)
    {
        foreach (var site in world.Buildings.OwnedBy(owner))
        {
            if (Construction.TownLookup.MemberKey(world.Buildings, site) == number) yield return site.Record;
        }
    }

    /// <summary>
    /// Bumped whenever a placed town's level is recalculated (<see cref="TownLevels.Version"/>).
    /// </summary>
    internal int TownLevelVersion => _levels.Version;

    /// <summary>
    /// The placed town <paramref name="town"/> stands for (<see cref="TownTwins.SiteOf"/>); -1 for an outpost the player built.
    /// </summary>
    internal int TwinSite(Construction.PlayerTown town) => TownTwins.SiteOf(_data, town);

    #endregion

    #region Start and squads

    /// <summary>
    /// The free homeless squads <see cref="FindHomeless"/> found, by squad id, with their homes (reused).
    /// </summary>
    readonly List<(int Squad, int Home)> _draftBuffer = [];

    /// <summary>
    /// The platoons the start being gathered made for homeless squads, not yet linked or registered (<see cref="EnlistDrafted"/>). Cleared by each
    /// <see cref="Gather"/> and by a cancelled start.
    /// </summary>
    readonly List<Platoon> _drafting = [];

    /// <summary>
    /// What <see cref="Start"/> did with a campaign.
    /// </summary>
    enum StartResult
    {
        /// <summary>
        /// The campaign started.
        /// </summary>
        Started,
        /// <summary>
        /// It gathered too few men and was cancelled.
        /// </summary>
        Weak,
        /// <summary>
        /// It has no home town, or its target is gone.
        /// </summary>
        NoHome
    }

    /// <summary>
    /// Starts a campaign (<c>FUN_1409c9830</c>): a home (the given one, else the faction's town nearest the target), the next id, its squads
    /// gathered; too few men cancels it, else the messages, the last start and the <c>trigger player ally</c> requests.
    /// </summary>
    StartResult Start(World world, WarManager m, CampaignData c, CampaignTown target, CampaignTown home, double now)
    {
        if (RaidBlocked(world, c, target)) return StartResult.NoHome;
        if (home.IsNone || !Exists(world, home)) home = NearestOwnTown(m.Faction, CentreOf(world, target));
        if (home.IsNone || !Exists(world, target)) return StartResult.NoHome;

        var inst = new CampaignInstance
        {
            Faction = m.Faction,
            Id = m.NextId++,
            CampaignId = c.Id,
            Target = target,
            Home = home,
            Enemy = target.Owner(world, _data),
            PhaseStart = now,
            Required = c.ForceThreshold(_settings.RaidSizeMult),
        };
        Gather(world, m, c, inst);
        if (inst.Men <= inst.Required)
        {
            if (inst.Enemy >= 0 && _data.IsPlayerFaction(world, inst.Enemy))
                PostCampaign(world, inst, Loc.Tr("Assault to {1} canceled due to faction weakness", Shown(c)));
            _drafting.Clear();
            Disband(world, inst);
            Log($"{_data.FactionRecord(m.Faction).Name}: {c.Name} against {NameOf(world, target)} canceled ({inst.Men} of {inst.Required} men)");
            return StartResult.Weak;
        }

        EnlistDrafted(world);
        if (LocalRaid(world, c, target)) DeployRaid(world, inst);

        m.Actives.Add(inst);
        AnnounceStart(world, m, c, inst, now);
        return StartResult.Started;
    }

    /// <summary>
    /// Warn the target, record the start and request allied help.
    /// </summary>
    void AnnounceStart(World world, WarManager m, CampaignData c, CampaignInstance inst, double now)
    {
        var target = inst.Target;
        if (inst.Enemy >= 0 && _data.IsPlayerFaction(world, inst.Enemy))
        {
            string targetName = ShownNameOf(world, target);
            PostCampaign(world, inst, c.IsHostile
                ? Loc.Tr("Warning: {1} moving towards {2}", Shown(c), targetName)
                : Loc.Tr("{1} on the way to {2}", Shown(c), targetName));
        }

        m.Know(c.Id).Started(WarManager.Scope(world, inst.Enemy), now);
        string factionName = _data.FactionRecord(m.Faction).Name;
        string homeName = NameOf(world, inst.Home);
        Log($"{factionName}: {c.Name} against {NameOf(world, target)} from {homeName}, {inst.Platoons.Count} squad(s), {inst.Men} men");
        int player = _data.IsPlayerFaction(world, inst.Enemy) ? inst.Enemy : _data.PlayerFactionOf(world);   // the faction the campaign went for
        foreach (var allyId in c.TriggerPlayerAlly)
        {
            if (CampaignOf(allyId) is not { FactionOverride: { } fo } ally || _data.FactionIndex(fo) is not (>= 0 and var af) || player < 0) continue;
            if (_data.Relations.IsAlly(af, player)) Queue(world, m, ally, target, CampaignTown.None, inst.Enemy, 0, 0, now, callerFlag: false);
        }
    }

    /// <summary>
    /// Adds a line to the town log, keeping the last 256.
    /// </summary>
    internal void Log(string line)
    {
        if (_townLog.Count >= 256) _townLog.RemoveAt(0);
        _townLog.Add(line);
    }

    /// <summary>
    /// Clans can request extra whole squads without raising the minimum to launch. Count holdings when the countdown ends so dismantling an
    /// outpost before the raid reduces the force. The target's own tier is an alternative to counting holdings.
    /// </summary>
    int GatheringGoal(World world, CampaignData campaign, CampaignInstance raid)
    {
        if (RaidStrength.Rule(world) is not { } rule || rule == RaidScaling.Off) return raid.Required;
        if (!OutpostRaid(world, campaign, raid.Target)) return raid.Required;

        int outposts = rule == RaidScaling.Outposts ? CountOutposts(world, raid.Enemy) : 0;
        int tier = rule == RaidScaling.Tier ? LevelOf(world, raid.Target) : 0;
        float multiplier = RaidStrength.Multiplier(rule, outposts, tier);

        return campaign.ForceThreshold(_settings.RaidSizeMult * multiplier);
    }

    /// <summary>
    /// Count the outposts the faction sees in Plots, stopping when more would no longer change raid strength.
    /// </summary>
    static int CountOutposts(World world, int faction)
    {
        int count = 0;
        foreach (var town in world.Buildings.Towns)
        {
            if (!Construction.TownLookup.IsOwnedOutpost(world, town, faction)) continue;
            if (++count == RaidStrength.OutpostLimit) break;
        }

        return count;
    }

    /// <summary>
    /// The squads (<c>uses_leader</c>), until the men exceed the need: the <c>special leader</c>'s platoon (<see cref="GatherLeader"/>); the faction's
    /// free home-less squads (<see cref="DraftHomeless"/>); then for each of the 4 own towns nearest the target its free roaming platoons and the
    /// homeless squads homed there, then new squads from <c>squads to use</c> by weight within 700 of the town (of the leader once there is one), up
    /// to 100 per town.
    /// </summary>
    void Gather(World world, WarManager m, CampaignData c, CampaignInstance inst)
    {
        _drafting.Clear();
        int goal = GatheringGoal(world, c, inst);
        var targetAt = CentreOf(world, inst.Target);
        GatherLeader(world, m, c, inst, targetAt);
        if (inst.Men > goal) return;

        var towns = _data.Sites.Where(s => _data.FactionOfSite(s.Index) == m.Faction)
            .OrderBy(s => Vector2.DistanceSquared(targetAt, SiteCentre(s.Index)))
            .ThenBy(s => s.Index)
            .Take(4)
            .ToList();
        FindHomeless(world, m.Faction, c);
        DraftHomeless(world, inst, goal, -1, CampaignHome(inst, towns));
        if (inst.Men > goal) return;

        GatherFromTowns(world, m, c, inst, goal, towns);
    }

    /// <summary>
    /// Draft the nearest towns' patrols and homeless squads, then fill any shortfall from the campaign's weighted templates.
    /// </summary>
    void GatherFromTowns(World world, WarManager m, CampaignData c, CampaignInstance inst, int goal, List<TownSite> towns)
    {
        var weights = new List<(string Id, float Weight)>();
        foreach (var e in c.SquadsToUse)
            if (e.V0 > 0 && SquadFactory.IsTemplate(_data.Db.Find(e.Id))) weights.Add((e.Id, e.V0));

        float total = weights.Sum(w => w.Weight);
        foreach (var town in towns)
        {
            foreach (var p in world.Platoons.All.ToList())
            {
                if (p.Origin != town.Index || !Free(world, p, m.Faction, c)) continue;

                if (total > 0 && KeptMaimed(world, p))
                {
                    Despawn(world, p);   // a new squad takes its place below
                    continue;
                }

                Join(world, inst, p, leads: false);
                if (inst.Men > goal) return;
            }

            DraftHomeless(world, inst, goal, town.Index, town.Index);
            if (inst.Men > goal) return;

            if (total <= 0) continue;

            for (int n = 0; n < 100 && inst.Men <= goal; n++)
                DraftNewSquad(world, m, c, inst, town.Index, weights, total);

            if (inst.Men > goal) return;
        }
    }

    /// <summary>
    /// Whether a platoon out of the world that only a Meitou keep switch holds (<see cref="KeepRoamers"/>, <see cref="KeepWild"/>) has a living member
    /// without a limb. The original destroyed the platoon as it left, so its campaigns meet such a squad only while it is loaded and make new ones
    /// else; kept, the survivors of one raid would lead the next as they were left, since a limb does not grow back far away.
    /// </summary>
    bool KeptMaimed(World world, Platoon p)
    {
        if (p.State != PlatoonState.Unloaded || p.ModSpawned || OriginalKeeps(p)) return false;

        bool maimed = p.Stored is { } stored ? stored.Members.Any(m => m.Cold.Medical is { Dead: false } body && LostLimb(body.LimbBits))
            : p.Saved is { } saved && saved.Members.Any(m => !m.Gone && !m.IsDead && LostLimb(m.LimbBits));
        return maimed && !DespawnVetoed(world, p);
    }

    /// <summary>
    /// Whether a packed limb value (<see cref="SaveLimbs"/>) has a limb cut off or crushed with no prosthetic fitted.
    /// </summary>
    static bool LostLimb(int bits)
    {
        for (int slot = 0; slot < SaveLimbs.Slots; slot++)
            if ((LimbState)SaveLimbs.StateOf(bits, slot) is LimbState.Stump or LimbState.Crushed) return true;

        return false;
    }

    /// <summary>
    /// The <c>special leader</c>'s platoon, joined whatever it is doing; or the first template naming one leader, made near the faction's town
    /// nearest the target. With <see cref="World.CaptiveLeaderFix"/> (Meitou) a leader who is a prisoner is passed over; without, he leads from his
    /// cage and the new squads are made round it, as in the original, which reads no state here (<c>FUN_1409c5040</c>, <b>Observed</b>). One in a
    /// squad a code mod drafted (<see cref="Platoon.ModDrafted"/>) is passed over too.
    /// </summary>
    void GatherLeader(World world, WarManager m, CampaignData c, CampaignInstance inst, Vector2 targetAt)
    {
        foreach (var leader in c.SpecialLeaders)
        {
            if (world.CaptiveLeaderFix && world.Uniques.Find(leader) is { State: UniqueState.Imprisoned }) continue;

            if (FindUniquePlatoon(world, leader) is { } p)
            {
                if (p.ModDrafted) continue;   // the mod's, not the faction's

                // Concurrent campaigns against different clans must not take each other's leader.
                if (p.Campaign is { } other && WarManager.Scope(world, other.Enemy) != WarManager.Scope(world, inst.Enemy))
                    continue;

                // No eligibility test (FUN_1409c4720 only returns when it is already in this campaign): the old campaign drops it at its next update.
                if (p.Campaign != inst) Join(world, inst, p, leads: true);
                return;
            }

            if (world.Uniques.IsClaimed(leader) || LeaderTemplate(leader) is not { } template) continue;

            var town = NearestOwnTown(m.Faction, targetAt);
            if (town.IsNone || NewSquad(world, inst, template, town.Site, CentreOf(world, town)) is not { } spawned) continue;

            Join(world, inst, spawned, leads: true);
            return;
        }
    }

    /// <summary>
    /// The town a drafted home-less squad is homed at (engine stand-in, <see cref="DraftedPlatoon"/>): the campaign's home, else the faction's town
    /// nearest the target; -1 with neither.
    /// </summary>
    static int CampaignHome(CampaignInstance inst, List<TownSite> towns)
    {
        if (inst.Home.Site >= 0) return inst.Home.Site;

        return towns.Count > 0 ? towns[0].Index : -1;
    }

    /// <summary>
    /// Lists the faction's free homeless squads of the loaded area sectors (<see cref="FreeHomeless"/>) in <see cref="_draftBuffer"/>, in squad id
    /// order, each with its home (<see cref="HomeSite"/>): a town's site, -1 for none, -2 for a nest.
    /// </summary>
    void FindHomeless(World world, int faction, CampaignData c)
    {
        _draftBuffer.Clear();
        if (_wildSites is not { } sites) return;

        for (int i = 0; i < sites.Count; i++)
        {
            if (sites[i].Kind != WildKind.Sector || _wildStates[i].Status != SiteStatus.Loaded) continue;

            foreach (int id in _wildStates[i].Squads)
            {
                if (world.Squads.Find(id) is not { } squad || !FreeHomeless(world, squad, faction, c)) continue;

                _draftBuffer.Add((id, HomeSite(world, squad, sites[i].Zone)));
            }
        }

        _draftBuffer.Sort();
    }

    /// <summary>
    /// Drafts the listed homeless squads whose home is <paramref name="home"/> (<see cref="FindHomeless"/>; docs/game/factions-squads-towns.md
    /// "Campaigns", Start): -1, the home-less ones, before any town's (step 2); a town's site, with that town's platoons (step 3). Each is given a
    /// platoon homed at <paramref name="origin"/> (<see cref="DraftedPlatoon"/>) and joined, until the men exceed the need. The platoons wait in
    /// <see cref="_drafting"/> and the squads stay in their sectors until the start goes (<see cref="EnlistDrafted"/>), so a start too weak to go
    /// leaves them as they were. A homeless squad out of the world is not drafted: the original despawns its unloaded homeless platoons on the
    /// orphan timer.
    /// </summary>
    void DraftHomeless(World world, CampaignInstance inst, int goal, int home, int origin)
    {
        if (origin < 0) return;

        foreach (var (id, squadHome) in _draftBuffer)
        {
            if (inst.Men > goal) break;
            if (squadHome != home) continue;

            var p = DraftedPlatoon(world, world.Squads.Find(id)!, origin);
            _drafting.Add(p);
            Join(world, inst, p, leads: false);
        }
    }

    /// <summary>
    /// A homeless squad a campaign may take: of the faction, no platoon of its own (a save's wild platoon is not drafted, engine choice), not a slave
    /// squad, intact (<see cref="SquadIntact"/>) with someone alive, of a <c>squads to use</c> template when the list is set. No idle test (the
    /// original has none).
    /// </summary>
    bool FreeHomeless(World world, Squad squad, int faction, CampaignData c) =>
        squad.Faction == faction && squad.PlatoonId < 0 && !squad.Wild && !squad.SlaveCreated
        && UsesTemplate(c, squad.TemplateId)
        && squad.Members.Any(m => Living(world, m)) && SquadIntact(world, squad);

    /// <summary>
    /// A loaded platoon for a drafted homeless squad (<see cref="SquadPlatoon"/>), not yet linked or registered: homed at <paramref name="home"/>,
    /// its home town, or for a home-less one the campaign's (engine stand-in: ours needs a home should it leave the world, and is written with it,
    /// <see cref="Saving.SaveCapture"/>), or none (-1) for a code mod's (<see cref="DraftSquad"/>); its package the one it runs.
    /// </summary>
    Platoon DraftedPlatoon(World world, Squad squad, int home)
    {
        var template = SquadTemplate.From(_data.Db.Find(squad.TemplateId)!);
        var (package, job) = PlatoonJobs.For(_data.Ai, template, _data.FactionId(squad.Faction));
        var at = PlatoonPosition(world, squad, new Vector2(squad.Position.X, squad.Position.Z));
        var p = SquadPlatoon(world, squad, home, at, squad.Ai?.Current?.Id ?? package?.Id, null, loaded: true);
        p.Job = job;
        p.Target = home;
        return p;
    }

    /// <summary>
    /// A started campaign's drafted homeless squads (<see cref="DraftHomeless"/>) leave their sectors (they no longer count there, patrol, or go when
    /// the sector unloads) and are linked to their platoons, which are registered.
    /// </summary>
    void EnlistDrafted(World world)
    {
        foreach (var p in _drafting)
        {
            if (world.Squads.Find(p.SquadId) is { } squad) Enlist(world, squad, p);
        }

        _drafting.Clear();
    }

    /// <summary>
    /// A homeless squad leaves its sector and is linked to the platoon drafted for it (<see cref="DraftedPlatoon"/>), which is registered.
    /// </summary>
    void Enlist(World world, Squad squad, Platoon p)
    {
        ForgetSquad(squad.Id);
        _outsideSince.Remove(squad.Id);
        _homelessPatrols.Remove(squad.Id);
        squad.PatrolPoint = null;
        squad.PlatoonId = p.Id;
        world.Platoons.Add(p);
    }

    /// <summary>
    /// A code mod drafts the homeless squad <paramref name="member"/> is in (engine API, not in the original): it leaves its sector for a platoon
    /// with no home, as a save's homeless squad has, its characters untouched; from then on it is kept off screen as a mod's spawn is
    /// (<see cref="Platoon.ModSpawned"/>) and never put back in a sector. A save's homeless squad has its platoon already, which becomes the mod's.
    /// Returns the platoon's id, again for a squad drafted before. Else -1, with nothing changed: a character not in the world, a squad that is not
    /// a loaded sector's homeless one (a town's, a nest's, a roaming or campaign's platoon, members split off another squad) or is still being made,
    /// one a mod may not take (<see cref="Draftable"/>), the parallel phase, and while the off-screen fights are settled. Serial phases only.
    /// </summary>
    public int DraftSquad(World world, CharacterId member)
    {
        if (_fighting || world.Characters.Phase == TablePhase.Parallel) return -1;
        if (!world.Characters.TryResolveNext(member, out int slot) || world.Characters.Cold(slot) is not { } cold) return -1;
        if (world.Squads.Find(cold.SquadId) is not { } squad) return -1;

        var own = world.Platoons.Find(squad.PlatoonId);
        if (own is { ModDrafted: true }) return own.Id;
        if (!Draftable(world, squad, own)) return -1;

        if (own is not null)
        {
            if (own is not { State: PlatoonState.Loaded, Saved.Wild: WildKind.Sector, Campaign: null, Origin: < 0, Pinned: false, Dead: false }
                || SplitOff(own))
                return -1;

            own.ModSpawned = true;
            return own.Id;
        }

        if (squad.PlatoonId >= 0 || !InSector(squad)) return -1;

        own = DraftedPlatoon(world, squad, home: -1);
        own.ModSpawned = true;
        Enlist(world, squad, own);
        return own.Id;
    }

    /// <summary>
    /// Whether a code mod may draft the squad, whatever holds it: of a faction (one of none is never saved) that is not a player's, with someone
    /// alive who is no captive, occupying no town, and neither a slave squad nor one with slaves, who would be left behind.
    /// </summary>
    bool Draftable(World world, Squad squad, Platoon? own)
    {
        if (squad.SlaveCreated || own is { SlaveCreated: true }) return false;   // a load marks the platoon only
        if ((uint)squad.Faction >= (uint)_data.Factions.Count || _data.IsPlayerFaction(world, squad.Faction) || Occupying(squad))
            return false;
        if (!squad.Members.Any(m => Living(world, m) && world.Characters.Cold(m.Slot) is { } c && !IsCaptive(world, c)))
            return false;

        return !squad.Members.Any(m => Living(world, m) && world.Characters.Cold(m.Slot) is { SlaveState: 1 }) && !HasSlaves(world, squad, own);
    }

    /// <summary>
    /// Whether anyone living obeys the squad, of platoon <paramref name="own"/>, as a slave: in the world, kept out of it, or in a save's platoon.
    /// One not made since the load, or still waiting for the owner its save names, goes by that owner's platoon
    /// (<see cref="Crime.ArrestSystem.SavedOwnerPlatoon"/>).
    /// </summary>
    bool HasSlaves(World world, Squad squad, Platoon? own)
    {
        foreach (var other in world.Squads.All)
        {
            if (other.Id != squad.Id && other.Members.Any(m => Living(world, m) && Obeys(world.Characters.Cold(m.Slot))))
                return true;
        }

        foreach (var stored in StoredSquads(world))
            if (stored.Members.Any(m => Obeys(m.Cold))) return true;

        foreach (var p in world.Platoons.All)
        {
            if (p is { State: not PlatoonState.Loaded, Stored: null, Saved: { } sp } && sp.Members.Any(ObeysInSave))
                return true;
        }

        return false;

        bool ObeysInSave(Saving.SavedMember m)
        {
            if (m.IsDead || m.Gone) return false;
            if (m.Cold is { } made) return Obeys(made);
            return own is not null && m.Source.GameState?.Ints.GetValueOrDefault(Saving.SlaveSave.StateKey) == 1
                && Saving.SlaveSave.OwnerPlatoon(world, m) == own;
        }

        bool Obeys(CharacterCold? c) => c is { SlaveState: 1 } && (c.SlaveMaster == squad.Id
            || c.SlaveMaster < 0 && own is not null && Crime.ArrestSystem.SavedOwnerPlatoon(world, c) == own);
    }

    /// <summary>
    /// Whether a loaded sector holds the squad (not a nest).
    /// </summary>
    bool InSector(Squad squad)
    {
        foreach (int i in _wildLoaded)
            if (_wildSites![i].Kind == WildKind.Sector && _wildStates[i].Squads.Contains(squad.Id)) return true;
        return false;
    }

    /// <summary>
    /// A released platoon that is a drafted homeless squad (a loaded squad of no town, <see cref="DraftedPlatoon"/>) goes back to the loaded area
    /// sector it stands in as a homeless squad, its platoon removed, as the original's stays homeless; true then. Out of the world, or with no
    /// loaded sector under it, it stays a roaming platoon of its campaign's home (engine stand-in; Faithful despawns it as any roamer it does not
    /// keep).
    /// </summary>
    bool ReturnHomeless(World world, Platoon p)
    {
        if (p.Saved is not null || p.State != PlatoonState.Loaded || world.Squads.Find(p.SquadId) is not { Town: < 0 } squad) return false;

        int sector = SectorAt(WorldLayout.ZoneOf(p.Position.X, p.Position.Y));
        if (sector < 0 || _wildStates[sector].Status != SiteStatus.Loaded) return false;

        squad.PlatoonId = -1;
        _wildStates[sector].Squads.Add(squad.Id);
        world.Platoons.Remove(p.Id, PlatoonGone.Other);
        return true;
    }

    /// <summary>
    /// One new squad of a town's draft: a template drawn by weight from <paramref name="weights"/> (the draw keyed by the platoon id it would take),
    /// spawned round the leader once there is one, else round the town, then joined as a follower.
    /// </summary>
    void DraftNewSquad(World world, WarManager m, CampaignData c, CampaignInstance inst, int town, List<(string Id, float Weight)> weights,
        float total)
    {
        int next = world.Platoons.NextId();
        float pick = Rng.Float(Rng.Hash(world.Seed, (ulong)m.Faction << 32 | (uint)next, RngPurpose.Campaign, SeedSalts.CampaignTemplate)) * total;
        string chosen = weights[^1].Id;
        foreach (var (id, w) in weights)
        {
            if ((pick -= w) < 0)
            {
                chosen = id;
                break;
            }
        }

        var around = LeaderPlatoon(world, inst) is { } lead ? lead.Position : SiteCentre(town);
        var squadTemplate = SquadTemplate.From(_data.Db.Find(chosen)!);
        if (NewSquad(world, inst, squadTemplate, town, around, next) is not { } p) return;

        // Only new reinforcements, never the special leader or an existing squad drafted from the world.
        p.RaidReinforcement = world.Settings.Server is not null && RaidOperations.IsRaid(world, this, c, inst.Enemy);
        Join(world, inst, p, leads: false);
    }

    /// <summary>
    /// The campaign's leader platoon while its start is gathered: registered, or a drafted homeless squad's not yet registered (<see cref="_drafting"/>);
    /// null without one.
    /// </summary>
    Platoon? LeaderPlatoon(World world, CampaignInstance inst)
    {
        if (inst.Leader < 0) return null;
        if (world.Platoons.Find(inst.Leader) is { } registered) return registered;

        foreach (var p in _drafting)
            if (p.Id == inst.Leader) return p;
        return null;
    }

    /// <summary>
    /// A platoon a campaign may take (<c>FUN_1409c5040</c>, <b>Verified</b>): not in one, of the faction, a roaming one (not a town's own nor wild),
    /// not split off (its <c>separated</c> hand empty), intact (<see cref="Intact"/>: not declared dead), of a <c>squads to use</c> template when the
    /// list is set. No idle test (the original has none).
    /// </summary>
    bool Free(World world, Platoon p, int faction, CampaignData? c) =>
        p.Campaign is null && !p.Pinned && !p.MovedOut && !p.Wild && p.Origin >= 0 && p.Faction == faction
        && !SplitOff(p)
        && p.State != PlatoonState.Activating && !p.Regenerate
        && UsesTemplate(c, p.TemplateId)
        && Intact(world, p);

    /// <summary>
    /// Whether a campaign takes squads of <paramref name="template"/>: any when its <c>squads to use</c> list is empty (or there is no campaign),
    /// else only the listed ones. The one template test for drafting a squad or a platoon.
    /// </summary>
    static bool UsesTemplate(CampaignData? c, string template)
    {
        if (c is null || c.SquadsToUse.Count == 0) return true;

        foreach (var e in c.SquadsToUse)
            if (e.Id == template) return true;

        return false;
    }

    /// <summary>
    /// The platoon holding a unique character: in the world (its handle), else stored or saved in a platoon; null when none holds it.
    /// </summary>
    Platoon? FindUniquePlatoon(World world, string recordId)
    {
        if (world.Uniques.Find(recordId) is { Handle.IsNone: false } entry
            && world.Characters.TryResolveNext(entry.Handle, out int slot)
            && world.Characters.Cold(slot) is { } cold
            && world.Squads.Find(cold.SquadId) is { PlatoonId: >= 0 } squad)
            return world.Platoons.Find(squad.PlatoonId);

        foreach (var p in world.Platoons.All)
        {
            if (p.Stored is { } stored && stored.Members.Any(m => m.Cold.RecordId == recordId && m.Cold.Medical is not { Dead: true }))
                return p;

            if (p.Saved is { } saved && saved.Members.Any(m => !m.Dead && !m.Gone && m.Source.RecordId == recordId))
                return p;
        }

        return null;
    }

    /// <summary>
    /// The squad template whose <c>leader</c> is the character (the first in the data's order; null: none).
    /// </summary>
    SquadTemplate? LeaderTemplate(string recordId)
    {
        foreach (var r in _data.Db.OfType(FcsRecordType.SquadTemplate).Concat(_data.Db.OfType(FcsRecordType.UniqueSquadTemplate)))
        {
            if (r.GetReferences("leader") is { Count: > 0 } l && l[0].TargetStringId == recordId)
                return SquadTemplate.From(r);
        }

        return null;
    }

    /// <summary>
    /// A new campaign squad: an unloaded platoon of the template at a walkable point within 700 of <paramref name="around"/>, homed at the town
    /// (null when it plans no one).
    /// </summary>
    Platoon? NewSquad(World world, CampaignInstance inst, SquadTemplate template, int town, Vector2 around, int id = -1)
    {
        if (id < 0) id = world.Platoons.NextId();
        ulong key = Rng.Mix(SeedSalts.CampaignSquad ^ (ulong)id << 8 ^ (ulong)inst.Faction << 40);
        int against = _data.IsPlayerFaction(world, inst.Enemy) ? inst.Enemy : -1;
        var plan = SquadFactory.Plan(_data.Db, template, _settings.SquadSizeMultiplier, world.Seed, key, IWorldStates.SeenBy(States, against));
        if (plan.TotalMembers == 0) return null;

        var regions = world.SystemOf<Locks.LockSystem>()?.Regions;
        var at = around;
        for (int k = 0; k < 8; k++)
        {
            ulong placeKey = Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignPlace + (ulong)k);
            var spot = Rng.PointInDisc(placeKey, around, CampaignSpawnRadius);
            if (world.Walkability.IsWalkable(spot.X, spot.Y) && !TownExit.InsideWalls(world, regions, spot)
                && !InsideAnyPlayerOutpost(world, spot))
            {
                at = spot;
                break;
            }
        }

        var (package, job) = PlatoonJobs.For(_data.Ai, template, _data.FactionId(inst.Faction));
        var p = new Platoon
        {
            Id = id,
            Origin = town,
            TemplateId = template.Id,
            Faction = inst.Faction,
            Key = key,
            Size = plan.TotalMembers,
            Position = at,
            Package = package?.Id,
            Job = job,
            Target = town,
            PlannedAgainst = against,
        };
        world.Platoons.Add(p);
        return p;
    }

    /// <summary>
    /// Adds a platoon to a campaign: it drops its own wait and point, its living members count to the campaign's men, and it leads when asked to or
    /// when the campaign has no leader.
    /// </summary>
    void Join(World world, CampaignInstance inst, Platoon p, bool leads)
    {
        p.Campaign = inst;
        p.WaitLeft = 0;
        p.Point = null;
        inst.Platoons.Add(p.Id);
        inst.Men += LivingOf(world, p);
        if (leads || inst.Leader < 0) inst.Leader = p.Id;
    }

    /// <summary>
    /// A platoon's living members: in the world, stored, saved, or (never made) its size.
    /// </summary>
    internal int LivingOf(World world, Platoon p)
    {
        if (p.State == PlatoonState.Loaded && world.Squads.Find(p.SquadId) is { } squad) return squad.Members.Count(m => Living(world, m));
        if (p.Stored is { Members.Count: > 0 } stored) return stored.Members.Count(m => m.Cold.Medical is not { Dead: true });

        // A save's never-made platoon: its `char count`, as the original's pool counts a platoon that is not active (FUN_1408f6a40).
        if (p.Unmade) return p.Size;
        if (p.Saved is { } saved) return saved.Members.Count(m => !m.Dead && !m.Gone);
        return p.Size;
    }

    /// <summary>
    /// A cancelled start ends as any campaign does (<c>FactionWarMgr::endCampaign</c> <c>FUN_1409d2660</c>, <b>Verified</b>): every platoon it
    /// gathered is free again, the new squads it made included (they are not destroyed).
    /// </summary>
    void Disband(World world, CampaignInstance inst)
    {
        foreach (int id in inst.Platoons)
            if (world.Platoons.Find(id) is { } p) Release(world, p);
    }

    /// <summary>
    /// A platoon leaves its campaign: a drafted homeless squad back in its sector (<see cref="ReturnHomeless"/>), else a roaming squad again, on its
    /// way home (Faithful: the normal despawn rules apply from now).
    /// </summary>
    void Release(World world, Platoon p)
    {
        p.Campaign = null;
        p.CampaignGoal = null;
        if (p.RaidReinforcement) p.RaidReleaseHour = world.GameHours;

        if (world.Squads.Find(p.SquadId) is { } assaulting)
        {
            assaulting.War = WarTargets.None;
            foreach (var m in assaulting.Members)
                if (world.Characters.TryResolveNext(m, out int ms)) world.Characters.Cold(ms)!.PaceCap = null;
        }

        if (ReturnHomeless(world, p)) return;

        p.Target = p.Origin;
        p.GoingHome = true;
        p.WaitLeft = 0;

        // No campaign holds it, so its job is its package's again (FUN_1407ee790).
        if (p.Package is { } package) p.Job = PlatoonJobs.JobOf(_data.Ai.Package(package)?.Unloaded ?? 0);
    }

    #endregion

    #region Requests

    /// <summary>
    /// Queues a campaign (<c>FUN_1409c9410</c>): handed to its <c>faction override</c> (home cleared); home missing → the receiving faction's town
    /// nearest the target, none → dropped; dropped when the same campaign and target is queued, or (without <paramref name="callerFlag"/>, which a
    /// moved request loses) running; queued by the faction itself, its campaigns are walked in order: dropped at the first with <c>trig</c>, each
    /// before it having got <c>trig</c> set, else all have it. Due after uniform[<paramref name="minHours"/>, <paramref name="maxHours"/>) hours.
    /// Returns whether it was queued.
    /// </summary>
    bool Queue(World world, WarManager from, CampaignData c, CampaignTown target, CampaignTown home, int enemy, float minHours, float maxHours,
        double now, bool callerFlag)
    {
        var to = from;
        if (c.FactionOverride is { } fo && _data.FactionIndex(fo) is >= 0 and var fi && fi != from.Faction && WarOf(fi) is { } other)
        {
            to = other;
            home = CampaignTown.None;
            callerFlag = false;   // a moved request is always tested against the target faction's running campaigns
        }

        if (home.IsNone || !Exists(world, home)) home = NearestOwnTown(to.Faction, CentreOf(world, target));
        if (home.IsNone) return false;
        if (!to.CanQueue(world, c.Id, target, enemy, checkActive: !callerFlag, mark: to == from)) return false;

        ulong idKey = Rng.StableHash(c.Id) ^ SeedSalts.CampaignDelay;
        ulong roll = Rng.Hash(world.Seed, (ulong)to.Faction << 32 | (uint)to.Queued++, RngPurpose.Campaign, idKey);
        double due = now + minHours + Rng.Float(roll) * Math.Max(0, maxHours - minHours);
        EnqueueCampaign(world, to, c, target, home, enemy, now, due);
        return true;
    }

    /// <summary>
    /// An explicit operator request uses the named attacker without consuming dialogue triggers or bypassing the normal start checks.
    /// </summary>
    internal CampaignRequest? QueueRaid(World world, WarManager war, CampaignData campaign, CampaignTown target, float hours)
    {
        if (!OutpostRaid(world, campaign, target) || !WorldStatesPass(world, campaign, target)) return null;

        int enemy = target.Owner(world, _data);
        if (world.Offline.RaidBlocked(enemy) || !war.CanQueue(world, campaign.Id, target, enemy, checkActive: true, mark: false)) return null;

        var home = NearestOwnTown(war.Faction, CentreOf(world, target));
        if (home.IsNone) return null;

        EnqueueCampaign(world, war, campaign, target, home, enemy, world.GameHours, world.GameHours + hours);
        return war.Requests[^1];
    }

    /// <summary>
    /// Keep a scripted countdown. Give an immediate local raid the time it would otherwise spend marching.
    /// </summary>
    void EnqueueCampaign(World world, WarManager to, CampaignData c, CampaignTown target, CampaignTown home, int enemy, double now, double due)
    {
        if (due <= now && LocalRaid(world, c, target)) due = now + RaidTravelHours(world, c, home, target);

        to.Requests.Add(new CampaignRequest
        {
            RequestId = to.NextRequestId++,
            CampaignId = c.Id,
            Enemy = enemy,
            Due = due,
            Target = target,
            Home = home,
        });
        to.Know(c.Id);
    }

    /// <summary>
    /// Dialogue's DA 37 ASSAULT_PHASE / DA 38 RETREAT_PHASE (<c>FUN_140680560</c>, <b>Verified</b>): the campaign the speaker's squad marches in goes
    /// to phase 1 (2 when it has no <c>pt2</c> leader package) or 2, its phase clock restarting. DA 39 (phase 3, which no phase handles; the data
    /// never uses it) is not built. Returns whether a campaign changed.
    /// </summary>
    public bool SetCampaignPhase(World world, CharacterId speaker, bool assault)
    {
        if (!world.Characters.TryResolveNext(speaker, out int s) || world.Characters.Cold(s) is not { SquadId: >= 0 } sc) return false;

        var loaded = world.Platoons.All.FirstOrDefault(p => p.SquadId == sc.SquadId && p.State == PlatoonState.Loaded && p.Campaign is not null);
        if (loaded?.Campaign is not { Phase: not 2 } inst || CampaignOf(inst.CampaignId) is not { } c) return false;

        int phase = assault && c.HasPt2 ? 1 : 2;
        if (inst.Phase == phase) return false;

        if (phase == 2) EndRaid(world, c, inst, world.GameHours, assault ? RaidOutcome.NoAssault : RaidOutcome.Retreated);
        else StartPhase(world, inst, phase);
        return true;
    }

    /// <summary>
    /// A marcher attacked by its target town's people (<c>FUN_140999c30</c>, from <c>AI::underMeleeAttack</c> and the shot handler with the
    /// victim's fight off, <b>Verified</b>): the campaign the victim's platoon marches in, still in phase 0 and aimed at a town, starts its assault
    /// as DA 37 does (phase 1, 2 without a <c>pt2</c> leader package) when the attacker's status town is that town and the attacker is of its
    /// faction. Serial phases only.
    /// </summary>
    public void MarcherAttacked(World world, int victim, int attacker)
    {
        var table = world.Characters;
        if (table.Cold(victim) is not { SquadId: >= 0 } vc || world.Squads.Find(vc.SquadId) is not { PlatoonId: >= 0 } squad) return;
        if (world.Platoons.Find(squad.PlatoonId)?.Campaign is not { Phase: 0, Target.IsNone: false } inst) return;
        if (table.Cold(attacker) is not { } ac || inst.Target.Owner(world, _data) != ac.Faction) return;

        var status = AiSystem.HeldStatusTown(_data, world, ac, table.Next[attacker].Position);
        if (status != inst.Target || CampaignOf(inst.CampaignId) is not { } c) return;

        if (c.HasPt2) StartPhase(world, inst, 1);
        else EndRaid(world, c, inst, world.GameHours, RaidOutcome.NoAssault);
    }

    /// <summary>
    /// The campaign goes to <paramref name="phase"/>, its phase clock restarting (the record's <c>+0x18</c> and <c>+0x20</c> stamped now).
    /// </summary>
    static void StartPhase(World world, CampaignInstance inst, int phase)
    {
        inst.Phase = phase;
        inst.PhaseStart = world.GameHours;
        inst.FightStart = -1;
    }

    /// <summary>
    /// A DIALOGUE_LINE's <c>trigger campaign</c> list (<c>FUN_140680560</c>, docs/game/dialogue.md "Effects"), said by <paramref name="speaker"/>
    /// to <paramref name="target"/>: nothing when the speaker's squad is in a campaign; the target town is the player-faction town nearest the
    /// speaker when the target is of the player's faction (none: nothing, so a homeless player gets no dialogue campaign), else the town of the
    /// target's platoon (none: nothing), and the speaker's own current town when the line has no resolvable target (<c>FUN_140680560</c>,
    /// <b>Verified</b>). One weighted draw queues an entry for the speaker's faction, due after uniform[V0, V1) hours.
    /// Returns whether one was queued.
    /// </summary>
    public bool TriggerFromDialogue(World world, CharacterId speaker, CharacterId target, IReadOnlyList<CampaignLink> list)
    {
        var table = world.Characters;
        if (list.Count == 0 || !table.TryResolveNext(speaker, out int s) || table.Cold(s) is not { } sc) return false;

        bool inCampaign = sc.SquadId >= 0
            && world.Platoons.All.Any(p => p.SquadId == sc.SquadId && p.State == PlatoonState.Loaded && p.Campaign is not null);
        if (inCampaign) return false;

        EnsureWars(world);
        if (WarOf(sc.Faction) is not { } m) return false;

        var at = new Vector2(table.Next[s].Position.X, table.Next[s].Position.Z);
        var tc = table.TryResolveNext(target, out int t) ? table.Cold(t) : null;

        // Without a (resolvable) target the town is the speaker's current one; a resolved target replaces it, also with none
        // (a platoon without an origin).
        var town = tc is null ? TownAt(world, at) : CampaignTown.None;
        if (tc is not null && (tc.IsPlayer || world.Players.IsPlayed(tc.Faction)))
            town = NearestPlayerFactionTown(world, world.Players.OfCharacter(tc)?.Index ?? world.Player.Faction, at, static _ => false);
        else if (tc is { SquadId: >= 0 }
            && world.Platoons.All.FirstOrDefault(p => p.SquadId == tc.SquadId && p.State == PlatoonState.Loaded) is { Origin: >= 0 } tp)
        {
            town = CampaignTown.OfSite(tp.Origin);
        }

        if (town.IsNone || !Exists(world, town)) return false;

        ulong key = (ulong)speaker.Slot << 32 | (uint)world.Tick;
        float r = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignDialogue)) * 100;
        foreach (var e in list)
        {
            if ((r -= e.V2) >= 0) continue;
            if (CampaignOf(e.Id) is not { } c) return false;

            ulong delayRoll = Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignDialogue + 1);
            float delay = e.V0 + Rng.Float(delayRoll) * Math.Max(0, e.V1 - e.V0);
            return Queue(world, m, c, town, CampaignTown.None, town.Owner(world, _data), delay, delay, world.GameHours, callerFlag: true);
        }

        return false;
    }

    /// <summary>
    /// A code mod's campaign request (engine API, not in the original): queues <paramref name="campaignId"/> for <paramref name="faction"/> against
    /// <paramref name="target"/>, due after <paramref name="delayHours"/>, as a dialogue trigger does, so the request pass applies the game's own
    /// gates (chance, cooldown, range, population) when it falls due. False when the faction has no war manager, the campaign or the town is
    /// unknown, or the delay is not finite. Serial phases only.
    /// </summary>
    public bool RequestCampaign(World world, int faction, string campaignId, CampaignTown target, float delayHours = 0)
    {
        if (!float.IsFinite(delayHours)) return false;

        EnsureWars(world);
        if (WarOf(faction) is not { } m || CampaignOf(campaignId) is not { } c) return false;
        if (target.IsNone || !Exists(world, target)) return false;

        float delay = Math.Max(0, delayHours);
        return Queue(world, m, c, target, CampaignTown.None, target.Owner(world, _data), delay, delay, world.GameHours, callerFlag: true);
    }

    /// <summary>
    /// The due requests (<c>FUN_1409cb310</c>'s request pass): a gone target (missing, or a player town occupied for a non-hostile campaign or not
    /// active) is redirected, the start waiting for the next run, else delayed 5-10 h; a failed world-state or leader gate drops it; else a start,
    /// tried each run (no chance, cooldown, range or population gate). Delays and starts share one counter
    /// (<see cref="CampaignRequest.Tries"/>): dropped when a delay takes it above 10, or a failed start above 100. A removal ends the run
    /// (**Verified**: the original breaks out of its loop after each delete). In Clans that ends only this target's pass.
    /// </summary>
    void UpdateRequests(World world, WarManager m, double now)
    {
        HashSet<int>? finished = null;
        for (int i = 0; i < m.Requests.Count; i++)
        {
            var r = m.Requests[i];
            if (r.Due > now) continue;

            int scope = WarManager.Scope(world, r.Enemy);
            if (finished?.Contains(scope) == true) continue;

            if (CampaignOf(r.CampaignId) is not { } c)
            {
                m.Requests.RemoveAt(i--);
                continue;
            }

            // A start only appends requests (the ally help), so i still points at r.
            if (!FinishRequest(world, m, c, r, i, now)) continue;

            m.Requests.RemoveAt(i--);
            if (world.Players.Mode != PlayerMode.FreeClans) break;

            (finished ??= []).Add(scope);
        }
    }

    /// <summary>
    /// Whether a due request started or should be dropped. A redirect or a weak gathering retries on another pass.
    /// </summary>
    bool FinishRequest(World world, WarManager m, CampaignData c, CampaignRequest r, int index, double now)
    {
        // FUN_1409cb310 tests the town's faction. In Clans a transferred outpost cannot take the old owner's requests with it. An offline clan's town
        // waits like one the player has left, even while a character that could not log off still stands in it (#4246).
        if (!Exists(world, r.Target) || ChangedOwner(world, r.Target, r.Enemy) || RaidBlocked(world, c, r.Target)
            || OfPlayerFaction(world, r.Target) && (!c.IsHostile && AiSystem.Occupied(world, r.Target) || !TownActive(world, r.Target)))
        {
            if (FindTarget(world, m.Faction, c, r.Enemy, out var retarget, out _))
            {
                r.Target = retarget;
                return false;
            }

            ulong dueKey = BitConverter.DoubleToUInt64Bits(r.Due) ^ SeedSalts.CampaignRetry;
            ulong roll = Rng.Hash(world.Seed, (ulong)m.Faction << 32 | (uint)index, RngPurpose.Campaign, dueKey);
            r.Due += 5 + Rng.Float(roll) * 5;
            return ++r.Tries > 10;
        }

        if (!WorldStatesPass(world, c, r.Target)) return true;

        // Waiting for capacity is not a failed gathering and never spends a retry.
        if (RaidOperations.Full(world, this, c, r.Enemy)) return false;

        var result = Start(world, m, c, r.Target, r.Home, now);
        return result != StartResult.Weak || ++r.Tries > 100;
    }

    /// <summary>
    /// A different owner invalidates the target of an outstanding clan request or visit.
    /// </summary>
    bool ChangedOwner(World world, CampaignTown target, int enemy) =>
        world.Players.Mode == PlayerMode.FreeClans && world.Players.Of(enemy) is not null && target.Owner(world, _data) != enemy;

    /// <summary>
    /// Whether <paramref name="c"/> is a raid on a town whose faction is protected while offline (<see cref="OfflineProtection.RaidBlocked"/>).
    /// </summary>
    bool RaidBlocked(World world, CampaignData c, CampaignTown target) => c.IsHostile && world.Offline.RaidBlocked(target.Owner(world, _data));

    #endregion

    #region Local raid spawns

    /// <summary>
    /// Only hostile campaigns against player-built outposts use the server's raid rules.
    /// </summary>
    bool OutpostRaid(World world, CampaignData campaign, CampaignTown target) =>
        campaign.IsHostile && target.PlayerTown > 0 && OfPlayerFaction(world, target)
        && world.Buildings.FindTown(target.PlayerTown) is { Twin: false };

    /// <summary>
    /// Whether this raid skips the march.
    /// </summary>
    bool LocalRaid(World world, CampaignData campaign, CampaignTown target) =>
        world.Settings.Server?.LocalRaidSpawnsFor(world.Players.Mode) == true && OutpostRaid(world, campaign, target);

    /// <summary>
    /// The countdown for a raid without a scripted delay, in game hours.
    /// </summary>
    double RaidTravelHours(World world, CampaignData campaign, CampaignTown home, CampaignTown target)
    {
        float distance = Vector2.Distance(CentreOf(world, home), CentreOf(world, target));
        float speed = CampaignSpeed(campaign.TravelSpeedUnloaded, true, distance);

        return distance / (speed * World.SecondsPerGameHour);
    }

    /// <summary>
    /// Bring the gathered force to the edge of the outpost only once the start has succeeded. Keep its home for the retreat.
    /// </summary>
    void DeployRaid(World world, CampaignInstance raid)
    {
        var centre = CentreOf(world, raid.Target);
        var regions = world.SystemOf<Locks.LockSystem>()?.Regions;
        var approach = CentreOf(world, raid.Home) - centre;
        var walls = OutpostWalls(world);
        var rally = RaidRally(world, regions, raid.Target, centre, approach, walls);

        foreach (int id in raid.Platoons)
        {
            if (world.Platoons.Find(id) is not { Captive: false } p) continue;

            p.Position = SafeRaidDiscSpot(world, regions, raid.Target, p.Key, rally, CampaignSpawnRadius / 2, walls);
            p.DropRoute();
            if (p.State == PlatoonState.Loaded && world.Squads.Find(p.SquadId) is { } squad)
                PlaceRaiders(world, regions, squad, p.Position);
        }
    }

    /// <summary>
    /// Prefer the side facing home, then search symmetrically around the perimeter for walkable ground outside walled regions and outside the
    /// outpost's walls (<see cref="WallReach"/>). A spot where the force would stand in another town is taken only when the whole perimeter has
    /// nothing else.
    /// </summary>
    Vector2 RaidRally(World world, Locks.IGateRegions? regions, CampaignTown target, Vector2 centre, Vector2 approach,
        List<(int Town, Vector2 Start, Vector2 End)> walls)
    {
        var walk = world.Walkability;
        float radius = RadiusOf(world, target);
        var direction = approach == Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(approach);
        Vector2? inTown = null;
        for (int step = 0; step < 16; step++)
        {
            int signed = step == 0 ? 0 : (step & 1) == 1 ? (step + 1) / 2 : -(step / 2);
            float angle = signed * MathF.PI / 8;
            var side = direction * StrictMathF.Cos(angle) + new Vector2(-direction.Y, direction.X) * StrictMathF.Sin(angle);
            var point = Outside(side);
            if (!WalkableSpots.Nearest(walk, point, out var spot) || WalkableSpots.GroundLevel(walk, spot) is null) continue;
            if (TownExit.InsideWalls(world, regions, spot)) continue;
            if (!RaidReachesTown(world, target, spot, walls)) return spot;

            inTown ??= spot;
        }

        return inTown ?? OutsideSpot(world, regions, Outside(direction), centre);

        Vector2 Outside(Vector2 side) =>
            centre + side * (MathF.Max(radius, WallReach(walls, target.PlayerTown, centre, side)) + CampaignSpawnRadius);
    }

    /// <summary>
    /// Draws a spot within <paramref name="spread"/> of <paramref name="rally"/> on walkable ground outside walled regions and outside other towns;
    /// falls back to <paramref name="rally"/>.
    /// </summary>
    Vector2 SafeRaidDiscSpot(World world, Locks.IGateRegions? regions, CampaignTown target, ulong key, Vector2 rally, float spread,
        List<(int Town, Vector2 Start, Vector2 End)> walls)
    {
        for (int k = 0; k < 8; k++)
        {
            var point = Rng.PointInDisc(Rng.Mix(key ^ (ulong)k), rally, spread);
            if (WalkableSpots.GroundLevel(world.Walkability, point) is null) continue;
            if (TownExit.InsideWalls(world, regions, point) || RaidReachesTown(world, target, point, walls)) continue;

            return point;
        }

        return rally;
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies within any active player outpost's radius.
    /// </summary>
    static bool InsideAnyPlayerOutpost(World world, Vector2 point)
    {
        foreach (var pt in world.Buildings.Towns)
        {
            if (pt.Twin || pt.Radius <= 0 || !Construction.TownLookup.IsActiveOutpost(world, pt)) continue;

            var centre = new Vector2(pt.Position.X, pt.Position.Z);
            if (Vector2.DistanceSquared(point, centre) < pt.Radius * pt.Radius) return true;
        }

        return false;
    }

    /// <summary>
    /// The finished walls of the player outposts, each by its outpost's number and its two ends (XZ).
    /// </summary>
    static List<(int Town, Vector2 Start, Vector2 End)> OutpostWalls(World world)
    {
        var walls = new List<(int Town, Vector2 Start, Vector2 End)>();
        if (world.SystemOf<Construction.ConstructionSystem>() is not { } construction) return walls;

        foreach (var site in world.Buildings.All)
        {
            if (!site.Complete || construction.Data(site.Record) is not { LinksTogether: true } wall) continue;
            if (Construction.TownLookup.KeyOf(world, site) is not (> 0 and var town)) continue;

            var (start, end) = Construction.ConstructionSystem.LinkEnds(wall, site);
            walls.Add((town, new Vector2(start.X, start.Z), new Vector2(end.X, end.Z)));
        }

        return walls;
    }

    /// <summary>
    /// How far from <paramref name="centre"/> the walls of outpost <paramref name="town"/> reach toward <paramref name="side"/> (a unit vector),
    /// over the width a raid's squads spread to (<see cref="DeployRaid"/>); 0 with none there. An outpost's radius leaves its walls out
    /// (<see cref="Construction.TownRefit"/>), so a wide ring stands outside it.
    /// </summary>
    static float WallReach(List<(int Town, Vector2 Start, Vector2 End)> walls, int town, Vector2 centre, Vector2 side)
    {
        const float halfWidth = CampaignSpawnRadius / 2;
        var across = new Vector2(-side.Y, side.X);
        float reach = 0;
        foreach (var wall in walls)
        {
            if (wall.Town != town) continue;

            Vector2 start = wall.Start - centre, end = wall.End - centre;
            float a = Vector2.Dot(start, across), b = Vector2.Dot(end, across);
            if (MathF.Min(a, b) > halfWidth || MathF.Max(a, b) < -halfWidth) continue;

            reach = MathF.Max(reach, MathF.Max(Vector2.Dot(start, side), Vector2.Dot(end, side)));
        }

        return reach;
    }

    /// <summary>
    /// Whether a raid gathered at <paramref name="rally"/> would stand partly in a town other than its target: a placed one or any outpost, with
    /// the <paramref name="walls"/> round it. Its squads spread over half of <see cref="CampaignSpawnRadius"/> (<see cref="DeployRaid"/>).
    /// </summary>
    bool RaidReachesTown(World world, CampaignTown target, Vector2 rally, List<(int Town, Vector2 Start, Vector2 End)> walls)
    {
        foreach (var site in _data.Sites)
        {
            if (site.Town.Type is TownType.NestMarker or TownType.Null || site.Radius <= 0) continue;
            if (Reaches(SiteCentre(site.Index), site.Radius)) return true;
        }

        foreach (var town in world.Buildings.Towns)
        {
            if (town.Number == target.PlayerTown || !Construction.TownLookup.IsActiveOutpost(world, town)) continue;

            var at = new Vector2(town.Position.X, town.Position.Z);
            if (Reaches(at, town.Radius)) return true;
            if (at != rally && Reaches(at, WallReach(walls, town.Number, at, Vector2.Normalize(rally - at)))) return true;
        }

        return false;

        bool Reaches(Vector2 at, float radius)
        {
            float reach = radius + CampaignSpawnRadius / 2;
            return Vector2.DistanceSquared(at, rally) < reach * reach;
        }
    }

    /// <summary>
    /// Loaded patrols already have characters. Leave captives and carriers in place and clear the arriving members' old paths.
    /// </summary>
    static void PlaceRaiders(World world, Locks.IGateRegions? regions, Squad squad, Vector2 at)
    {
        var table = world.Characters;
        foreach (var member in squad.Members)
        {
            if (!Up(world, member) || table.Cold(member.Slot) is not { } cold) continue;
            if (cold.IsImprisoned || !cold.CarriedBy.IsNone || !cold.Carrying.IsNone) continue;

            var point = Rng.PointInDisc(Rng.Mix((ulong)member.Slot), at, 100);
            var target = WalkableSpots.GroundLevel(world.Walkability, point) is not null && !TownExit.InsideWalls(world, regions, point)
                ? point
                : at;
            var position = WalkableSpots.Moved(world.Walkability, Vector3.Zero, target, at);
            table.Place(member.Slot, position, table.Next[member.Slot].Yaw);
        }
    }

    #endregion

    #region Running campaigns

    /// <summary>
    /// The redirect timer's period in game hours (<b>Verified</b>, 0.2 in <c>FUN_1409d62f0</c>).
    /// </summary>
    const double RedirectHours = 0.2;

    /// <summary>
    /// The redirect (<c>FUN_1409d62f0</c>, docs/game/factions-squads-towns.md "Campaigns"): a running campaign whose target town is gone, or is a
    /// town of the player's faction that is not active (<see cref="TownActive"/>, Town slot 70: the player has left it), looks for another every 0.2
    /// game hours (the timer starts when it is first found so, and restarts after each look, the original's +0xf0); a different target found
    /// replaces it with "{1} has redirected to {2}". The home stays. None found keeps the old target. True when the target is gone and there is no
    /// other to go to.
    /// </summary>
    bool Redirect(World world, CampaignData c, CampaignInstance inst, double now)
    {
        bool lost = inst.Target.IsNone || !Exists(world, inst.Target) || OfPlayerFaction(world, inst.Target) && !TownActive(world, inst.Target);
        if (!lost) return false;
        if (inst.Enemy < 0) return Gone(world, inst.Target);   // engine choice: with no target faction there is nothing to look in

        if (inst.RedirectStart < 0) inst.RedirectStart = now;
        if (now - inst.RedirectStart < RedirectHours) return false;

        if (FindTarget(world, inst.Faction, c, inst.Enemy, out var target, out _) && target != inst.Target)
        {
            inst.Target = target;
            PostCampaign(world, inst, Loc.Tr("{1} has redirected to {2}", Shown(c), ShownNameOf(world, target)));
        }

        inst.RedirectStart = now;
        return Gone(world, inst.Target);
    }

    /// <summary>
    /// One campaign's update (<c>CampaignInstance::vfunc_10</c>); true when it is to be removed. Phase 0: the leader within 0.8 × the town's radius
    /// arrives ("{1} has arrived at {2}"), then phase 1, or 2 without victory or defeat when there is no <c>pt2</c>. Phase 1: the leader back in its
    /// home town wins; else by <c>key</c> (assault 4 h or 0.2 h after its first loaded fight; defend 12 h with no hostile campaign against the
    /// player; trader visit 1 h); then fewer than 20 % intact platoons lose. Any phase but 2: the leader platoon loaded with everyone down loses.
    /// Phase 2: removed after 3 h.
    /// </summary>
    bool UpdateCampaign(World world, WarManager m, CampaignInstance inst, double now)
    {
        if (CampaignOf(inst.CampaignId) is not { } c)
        {
            foreach (int id in inst.Platoons)
                if (world.Platoons.Find(id) is { } gone) Release(world, gone);

            return true;
        }

        inst.Platoons.RemoveAll(id => world.Platoons.Find(id) is not { } p || p.Campaign != inst);
        if (inst.Leader < 0 || !inst.Platoons.Contains(inst.Leader)) inst.Leader = inst.Platoons.Count > 0 ? inst.Platoons[0] : -1;

        double hours = now - inst.PhaseStart;
        if (inst.Phase == 2) return RemoveEnded(world, inst, hours);

        if (Exists(world, inst.Target) && ChangedOwner(world, inst.Target, inst.Enemy))
        {
            EndRaid(world, c, inst, now, RaidOutcome.Retreated);
            return false;
        }

        if (RaidBlocked(world, c, inst.Target))
        {
            CallBack(world, m, c, inst, now);
            return false;
        }

        // Engine choice: a campaign on its way to a town that is gone ends once the redirect found no other. The original counts such a target as
        // reached and starts the assault at no town (FUN_1409c70f0, Verified).
        if (Redirect(world, c, inst, now) && inst.Phase == 0)
        {
            EndRaid(world, c, inst, now, RaidOutcome.NoAssault);
            return false;
        }

        var leader = inst.Leader >= 0 ? world.Platoons.Find(inst.Leader) : null;

        // Engine choice: a campaign with no platoon left is defeated (the original keeps it waiting for a leader that cannot come).
        if (leader is null)
        {
            Defeat(world, m, c, inst, now);
            return false;
        }

        var leaderTown = TownAt(world, leader.Position);
        if (!inst.Reached && leaderTown == inst.Target) inst.Reached = true;
        TrackFights(world, inst);
        if (leader.State == PlatoonState.Loaded && AllDown(world, leader))
        {
            Defeat(world, m, c, inst, now);
            return false;
        }

        if (inst.Phase == 0) return UpdateArrival(world, m, c, inst, leader, now);
        if (inst.Phase == 1) return UpdateAssault(world, m, c, inst, leaderTown, hours, now);
        return false;
    }

    /// <summary>
    /// A campaign that has ended (phase 2) is removed once 3 hours have passed, its platoons released; true when it is removed.
    /// </summary>
    bool RemoveEnded(World world, CampaignInstance inst, double hours)
    {
        if (hours <= 3) return false;

        foreach (int id in inst.Platoons)
            if (world.Platoons.Find(id) is { } p) Release(world, p);

        inst.Platoons.Clear();
        return true;
    }

    /// <summary>
    /// Phase 0 of <see cref="UpdateCampaign"/>: a loaded campaign at its target is defeated when the town has hostile occupiers, else the leader's
    /// arrival is noted, its announcement waited for, and the campaign moves on to phase 1 (or 2 without a <c>pt2</c>).
    /// </summary>
    bool UpdateArrival(World world, WarManager m, CampaignData c, CampaignInstance inst, Platoon leader, double now)
    {
        // A loaded campaign that is neither hostile nor a defence is defeated at once within 1.8 × the radius of a town with hostile occupiers
        // (Town +0x128).
        if (leader.State == PlatoonState.Loaded && !c.IsHostile && c.Key != CampaignKey.DefendTown
            && OccupiedNear(world, inst.Target, leader.Position))
        {
            Defeat(world, m, c, inst, now);
            return false;
        }

        if (!Arrived(world, inst, leader)) return false;

        if (inst.ArrivedAt < 0) inst.ArrivedAt = now;

        // With an announcement the campaign waits, with no time limit, until its leader's announcement was delivered and it says nothing (the
        // leader's 129 says the arrival line); without one the arrival line is said here (FUN_1409c70f0, Verified).
        if (c.DialogAnnouncement is not null)
        {
            if (!LeaderDelivered(world, leader) && !NobodyToHear(world, inst)) return false;
        }
        else PostCampaign(world, inst, Loc.Tr("{1} has arrived at {2}", Shown(c), ShownNameOf(world, inst.Target)));

        if (!c.HasPt2) EndRaid(world, c, inst, now, RaidOutcome.NoAssault);
        else
        {
            inst.Phase = 1;
            inst.PhaseStart = now;
            inst.FightStart = -1;
        }
        return false;
    }

    /// <summary>
    /// The phase-0 wait of a campaign with an announcement (<c>FUN_1409c70f0</c>, <b>Verified</b>): the lead platoon's effective leader
    /// (<c>FUN_14079aea0</c>) has delivered its announcement and says nothing (<c>FUN_140673830(dialogue, 2)</c>,
    /// <see cref="Dialogue.DialogueSystem.MessageDelivered"/>). An unloaded platoon has no leader character, so it waits (<b>Observed</b>: the
    /// leader hand resolves through the loaded objects only). A world without dialogue waits for nothing (engine choice).
    /// </summary>
    bool LeaderDelivered(World world, Platoon leader)
    {
        if (world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return true;
        if (leader.State != PlatoonState.Loaded || world.Squads.Find(leader.SquadId) is not { } squad) return false;

        var lead = EffectiveLeader(world, squad);
        return world.Characters.TryResolveNext(lead, out _) && talk.MessageDelivered(world, lead);
    }

    /// <summary>
    /// Whether nobody can hear the campaign's announcement (Meitou, a server's world): its enemy is a played faction with no player connected, so no
    /// camera of it is there for the announcement (<see cref="CameraNearAnnouncement"/>). The campaign then goes on without it (#2522).
    /// </summary>
    static bool NobodyToHear(World world, CampaignInstance inst) =>
        world.Settings.Server is not null && world.Players.Of(inst.Enemy) is { } clan && world.Players.PresentSeatsOf(clan) == 0;

    /// <summary>
    /// The phase-0 arrival (<c>FUN_1409c70f0</c>): the lead platoon strictly inside 0.8 × the target's radius (<c>FUN_140926d50</c>), or with
    /// <see cref="World.RaidGateFix"/> within <see cref="GateArrivalReach"/> of a gated player outpost's outer gate so outposts whose gate lies
    /// past 0.8 × radius still arrive; a nest marker, whose radius is 0, is never inside, nor is a target that is gone (<see cref="Redirect"/>).
    /// </summary>
    bool Arrived(World world, CampaignInstance inst, Platoon leader)
    {
        if (Gone(world, inst.Target)) return false;

        float arrival = 0.8f * RadiusOf(world, inst.Target);
        if (Vector2.DistanceSquared(leader.Position, CentreOf(world, inst.Target)) < arrival * arrival) return true;
        if (!world.RaidGateFix || inst.Target.PlayerTown <= 0 || !TownExit.HasGates(world, _data, inst.Target)) return false;

        var regions = world.SystemOf<Locks.LockSystem>()?.Regions;
        var gate = TownExit.Of(world, _data, regions, inst.Target, _campaignGates, leader.Position);
        return Vector2.DistanceSquared(leader.Position, gate) < GateArrivalReach * GateArrivalReach;
    }

    /// <summary>
    /// Phase 1 of <see cref="UpdateCampaign"/>: the leader back in the home town wins, a cannibal retreat ends the phase, else the campaign's key
    /// decides the win, and too few intact platoons lose it.
    /// </summary>
    bool UpdateAssault(World world, WarManager m, CampaignData c, CampaignInstance inst, CampaignTown leaderTown, double hours, double now)
    {
        if (leaderTown == inst.Home)
        {
            Victory(world, m, c, inst, now, RaidOutcome.ReturnedHome);
            return false;
        }

        // The cannibals' own rule (package class 32, Observed): the retreat starts when three of them carry someone or 15 game minutes after the
        // first did.
        if (c.LeaderPackages[1] is { } pt2 && _data.Ai.Package(pt2) is { Signal: 32 } && CannibalsLoaded(world, inst, now))
        {
            EndRaid(world, c, inst, now, RaidOutcome.Retreated);
            return false;
        }

        RaidOutcome? victory = null;
        switch (c.Key)
        {
            case CampaignKey.AssaultTown:
                if (hours > 4) victory = RaidOutcome.AssaultTimedOut;
                else if (PlayersHold(world, inst.Target)) return false;
                else if (inst.FightStart < 0)
                {
                    if (AnyFighting(world, inst)) inst.FightStart = now;   // armed only past the players' hold test, FUN_1409c70f0
                }
                else if (now - inst.FightStart > 0.2 && (!AnyFighting(world, inst) || !PlayersStanding(world, inst.Target))
                    && DoorsOpen(world, inst.Target) && !WallsLockedUp(world, inst.Target)) victory = RaidOutcome.WonWithOpenDefences;
                break;
            case CampaignKey.DefendTown:
                if (hours > 12 && !HostileAgainstPlayer(world, inst.Enemy)) victory = RaidOutcome.Won;
                break;
            case CampaignKey.TraderVisit:
                if (hours > 1) victory = RaidOutcome.Won;   // trading holds it in the original (an open trade window); not modelled, engine choice
                break;
        }

        if (victory is { } outcome)
        {
            Victory(world, m, c, inst, now, outcome);
            return false;
        }

        int intact = inst.Platoons.Count(id => world.Platoons.Find(id) is { } p && Intact(world, p));
        if (inst.Platoons.Count == 0 || intact < 0.2f * inst.Platoons.Count) Defeat(world, m, c, inst, now);
        return false;
    }

    /// <summary>
    /// Whether a point is within 1.8 × the radius of the campaign's own target when it has hostile occupiers (<c>FUN_1409c70f0</c> phase 0,
    /// <b>Verified</b>: no other town is looked at; <see cref="Ai.AiSystem.Occupied"/>).
    /// </summary>
    bool OccupiedNear(World world, CampaignTown target, Vector2 at)
    {
        float r = 1.8f * RadiusOf(world, target);
        return Vector2.DistanceSquared(at, CentreOf(world, target)) <= r * r && AiSystem.Occupied(world, target);
    }

    /// <summary>
    /// Whether a loaded platoon of a cannibal assault carries enough to retreat (<c>FUN_14028fdf0</c>, <b>Verified</b>; it first runs the war
    /// assault's update, the "ordered" marks, which the AI's package step gives, <c>AiSystem.StepWar</c>): each platoon counts its own carriers
    /// and keeps its own stamp of the first one, cleared while nobody (or no loaded squad) carries; any platoon with three carriers, or more than
    /// <see cref="CannibalCarryHours"/> since its first, ends the campaign's assault.
    /// </summary>
    bool CannibalsLoaded(World world, CampaignInstance inst, double now)
    {
        bool retreat = false;
        var table = world.Characters;
        foreach (int id in inst.Platoons)
        {
            int carriers = 0;
            if (world.Platoons.Find(id) is { State: PlatoonState.Loaded } p && world.Squads.Find(p.SquadId) is { } squad)
            {
                foreach (var member in squad.Members)
                    if (table.TryResolveNext(member, out int slot) && !table.Cold(slot)!.Carrying.IsNone) carriers++;
            }

            if (carriers == 0)
            {
                inst.CarryStarts.Remove(id);
                continue;
            }

            if (!inst.CarryStarts.TryGetValue(id, out double start)) inst.CarryStarts[id] = start = now;
            if (carriers >= 3 || now - start > CannibalCarryHours) retreat = true;
        }

        if (inst.CarryStarts.Count > 0)
        {
            foreach (int id in inst.CarryStarts.Keys.Where(k => !inst.Platoons.Contains(k)).ToList())
                inst.CarryStarts.Remove(id);
        }

        return retreat;
    }

    /// <summary>
    /// Game hours after a platoon's first cannibal carrier that end the assault (more than 15 game minutes: the timer in hours x 60 above 15,
    /// <b>Verified</b>).
    /// </summary>
    public const double CannibalCarryHours = 0.25;

    /// <summary>
    /// Whether <paramref name="role"/>'s goals in the package the squad runs now (a campaign squad's phase package while its blackboard runs it) hold
    /// <paramref name="type"/> in the hour's window.
    /// </summary>
    public bool GoalDuty(World world, Squad squad, Meitou.Data.Gameplay.Ai.AiRole role, Meitou.Data.Gameplay.Ai.TaskType type)
    {
        if (GoalsOf(world, squad, role) is not { } goals) return false;

        int hour = world.Hour;
        for (int k = 0; k < goals.Count; k++)
            if (goals[k].Task.Type == type && goals[k].InWindow(hour)) return true;

        return false;
    }

    /// <summary>
    /// <paramref name="role"/>'s goals in the package the squad's blackboard runs now, in list order, as its members' minds read them (a campaign
    /// squad's phase package is its blackboard's override, <c>AiSystem.InstallPhasePackage</c>); null for a squad without a blackboard.
    /// </summary>
    public IReadOnlyList<Meitou.Data.Gameplay.Ai.AiGoal>? GoalsOf(World world, Squad squad, Meitou.Data.Gameplay.Ai.AiRole role) =>
        squad.Ai is { Roles: { } roles } ? roles[(int)role] : null;

    /// <summary>
    /// A campaign enters its final phase and reports its outcome if it is a raid on a player town.
    /// </summary>
    internal static void EndRaid(World world, CampaignData campaign, CampaignInstance instance, double now, RaidOutcome outcome)
    {
        instance.Phase = 2;
        instance.PhaseStart = now;
        instance.FightStart = -1;

        if (campaign.IsHostile) world.RaidObservers.Ended(world, instance, outcome);
    }

    /// <summary>
    /// A campaign won: it ends (phase 2), a hostile one posts its end, and the victory triggers follow up.
    /// </summary>
    void Victory(World world, WarManager m, CampaignData c, CampaignInstance inst, double now, RaidOutcome outcome)
    {
        EndRaid(world, c, inst, now, outcome);
        if (c.IsHostile) PostCampaign(world, inst, Loc.Tr("{1} against {2} has ended", Shown(c), ShownNameOf(world, inst.Target)));

        Log($"{_data.FactionRecord(m.Faction).Name}: {c.Name} against {NameOf(world, inst.Target)} won");
        FollowUp(world, m, c.VictoryTriggers, inst, now, 1);
    }

    /// <summary>
    /// A campaign lost: it ends (phase 2) with the message its kind and fight call for, and the loss triggers follow up when it reached its target or
    /// fought the player.
    /// </summary>
    void Defeat(World world, WarManager m, CampaignData c, CampaignInstance inst, double now)
    {
        EndRaid(world, c, inst, now, RaidOutcome.Defeated);
        string target = NameOf(world, inst.Target), shown = ShownNameOf(world, inst.Target);
        string message = !c.IsHostile ? Loc.Tr("{1} was defeated on their way to {2}", Shown(c), shown)
            : inst.FoughtPlayer ? Loc.Tr("{1} against {2} has been defeated", Shown(c), shown)
            : Loc.Tr("{1} to {2} has failed", Shown(c), shown);
        PostCampaign(world, inst, message);
        Log($"{_data.FactionRecord(m.Faction).Name}: {c.Name} against {target} lost");
        if (c.IsHostile && inst.Reached || inst.FoughtPlayer) FollowUp(world, m, c.LossTriggers, inst, now, 2);
        else if (c.IsHostile)
        {
            float delay = RetryHours(world, m, inst);
            Queue(world, m, c, inst.Target, CampaignTown.None, inst.Enemy, delay, delay, now, callerFlag: true);
        }
    }

    /// <summary>
    /// The game hours until a raid that did not get to its target is tried again: uniform[40, 96).
    /// </summary>
    static float RetryHours(World world, WarManager m, CampaignInstance inst)
    {
        ulong roll = Rng.Hash(world.Seed, (ulong)m.Faction << 32 | (uint)inst.Id, RngPurpose.Campaign, SeedSalts.CampaignRetry);
        return 40 + Rng.Float(roll) * 56;
    }

    /// <summary>
    /// A raid turns back because its target's faction went offline (<see cref="RaidBlocked"/>, Meitou, a server's world). One the faction rolls by
    /// itself comes again with a later roll. Any other, such as a round of the crab tournament, was neither won nor lost and so has nothing left to
    /// start it or the rounds after it: it is queued again like a raid that failed on its way (#4246), whatever follow-ups its faction has queued.
    /// </summary>
    void CallBack(World world, WarManager m, CampaignData c, CampaignInstance inst, double now)
    {
        EndRaid(world, c, inst, now, RaidOutcome.Retreated);
        if (c.TerritorialTriggers || !m.CanQueue(world, c.Id, inst.Target, inst.Enemy, checkActive: false, mark: false)) return;

        EnqueueCampaign(world, m, c, inst.Target, CampaignTown.None, inst.Enemy, now, now + RetryHours(world, m, inst));
    }

    /// <summary>
    /// One follow-up draw (<c>FUN_1409d27a0</c>): r = uniform[0, 100); below the sum of the V2 percents the entry whose share holds r is queued, due
    /// after uniform[V0, V1) hours.
    /// </summary>
    void FollowUp(World world, WarManager m, IReadOnlyList<CampaignLink> list, CampaignInstance inst, double now, ulong which)
    {
        if (list.Count == 0) return;

        ulong key = (ulong)m.Faction << 32 | (uint)inst.Id;
        float r = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignFollowUp + which)) * 100;
        foreach (var e in list)
        {
            if ((r -= e.V2) >= 0) continue;
            if (CampaignOf(e.Id) is not { } next) return;

            ulong delayRoll = Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignDelay + which);
            float delay = e.V0 + Rng.Float(delayRoll) * Math.Max(0, e.V1 - e.V0);
            Queue(world, m, next, inst.Target, CampaignTown.None, inst.Enemy, delay, delay, now, callerFlag: true);
            return;
        }
    }

    /// <summary>
    /// Posts a campaign notice for <paramref name="inst"/>: for a player outpost, only to its current owner's human faction (never broadcast to
    /// other players even if the outpost is gone or <see cref="CampaignInstance.Enemy"/> is stale); otherwise to the target town's or
    /// <see cref="CampaignInstance.Enemy"/>'s human faction, falling back to <see cref="World.PostAbout(int, string)"/> for NPC targets.
    /// </summary>
    void PostCampaign(World world, CampaignInstance inst, string message)
    {
        if (inst.Target.PlayerTown > 0)
        {
            if (world.Buildings.FindTown(inst.Target.PlayerTown) is { } outpost)
            {
                if (PlayedOwner(world, outpost.Owner) is { } owner) world.Post(owner, message);
                return;
            }

            if (PlayedOwner(world, inst.Enemy) is { } fallback) world.Post(fallback, message);
            return;
        }

        if (inst.Target.Site >= 0 && PlayedOwner(world, _data.FactionOfSite(inst.Target.Site)) is { } siteOwner)
        {
            world.Post(siteOwner, message);
            return;
        }

        if (PlayedOwner(world, inst.Enemy) is { } enemyFaction)
        {
            world.Post(enemyFaction, message);
            return;
        }

        world.PostAbout(inst.Enemy, message);
    }

    /// <summary>
    /// The human faction for <paramref name="faction"/>, or the sole player faction in a single-player world whose player index has not been set
    /// yet; null for an NPC or unplayed faction.
    /// </summary>
    PlayerFaction? PlayedOwner(World world, int faction)
    {
        if (faction < 0) return null;
        if (world.Players.Of(faction) is { } played) return played;

        return !world.Player.Exists && world.Players.Factions.Count == 1 && faction == _data.PlayerFaction
            ? world.Players.Factions[0]
            : null;
    }

    #endregion

    #region Players and fights

    /// <summary>
    /// Loaded fights (the original's are loaded only; the assault's fight timer is armed in <c>Update</c>'s phase 1): a leader-platoon member
    /// fighting within 300 of a player character marks a fight with the player (engine test for the <b>Unknown</b> one).
    /// </summary>
    void TrackFights(World world, CampaignInstance inst)
    {
        var table = world.Characters;
        foreach (int id in inst.Platoons)
        {
            if (world.Platoons.Find(id) is not { State: PlatoonState.Loaded } p || world.Squads.Find(p.SquadId) is not { } squad)
                continue;

            foreach (var member in squad.Members)
            {
                if (!table.TryResolveNext(member, out int slot) || table.Cold(slot) is not { InCombat: true }) continue;

                if (id == inst.Leader && !inst.FoughtPlayer && PlayerNear(world, table.Previous[slot].Position, 300, inst.Enemy))
                    inst.FoughtPlayer = true;
            }
        }
    }

    /// <summary>
    /// Count only the targeted clan's members for a campaign. Other proximity checks use -1 for any player.
    /// </summary>
    static bool CountsForTarget(World world, CharacterCold member, int target) =>
        target < 0 || world.Players.Mode != PlayerMode.FreeClans || member.Faction == target;

    /// <summary>
    /// Whether a living player character is within <paramref name="range"/> of <paramref name="at"/>.
    /// </summary>
    internal static bool PlayerNear(World world, Vector3 at, float range, int target = -1)
    {
        var prev = world.Characters.Previous;
        for (int i = 0; i < prev.Length; i++)
        {
            if (prev[i].Alive && world.Characters.Cold(i) is { IsPlayer: true } member && CountsForTarget(world, member, target)
                && Vector3.DistanceSquared(prev[i].Position, at) <= range * range)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a loaded platoon of the campaign has a member in combat.
    /// </summary>
    bool AnyFighting(World world, CampaignInstance inst)
    {
        foreach (int id in inst.Platoons)
        {
            if (world.Platoons.Find(id) is { State: PlatoonState.Loaded } p && world.Squads.Find(p.SquadId) is { } squad
                && squad.Members.Any(m => world.Characters.TryResolveNext(m, out int s) && world.Characters.Cold(s) is { InCombat: true }))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Up: alive and conscious.
    /// </summary>
    static bool Up(World world, CharacterId m) =>
        Living(world, m) && world.Characters.Cold(m.Slot) is not { Medical.Unconscious: true };

    /// <summary>
    /// A loaded platoon with every member down (dead or out).
    /// </summary>
    static bool AllDown(World world, Platoon p) => world.Squads.Find(p.SquadId) is not { } squad || !squad.Members.Any(m => Up(world, m));

    /// <summary>
    /// The platoon's intact flag (<b>Verified</b>, <c>FUN_1407ac7b0</c>): while loaded the squad-intact rule (<c>FUN_1407a5be0</c>,
    /// docs/game/perception.md: a member held keeps it intact; under 4 members the leader is up; else at least 20 % up, 40 % with the leader down),
    /// stored; unloaded, the value it had at unload.
    /// </summary>
    bool Intact(World world, Platoon p)
    {
        if (p.Dead) return false;   // declared dead (+0x1f0): never intact
        if (p.State == PlatoonState.Loaded && world.Squads.Find(p.SquadId) is { } squad) p.IntactFlag = SquadIntact(world, squad);
        return p.IntactFlag;
    }

    /// <summary>
    /// The squad-intact rule (<see cref="Ai.SquadIntact"/>, <c>FUN_14079acf0</c>): a campaign platoon is not a persistent one with a home.
    /// </summary>
    bool SquadIntact(World world, Squad squad)
    {
        var table = world.Characters;
        if (Ai.SquadIntact.Held(table, squad, _data.Relations)) return true;

        int up = 0;
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || !table.Next[s].Alive) continue;
            if (table.Cold(s) is { } c && Ai.SquadIntact.Able(world, c, false)) up++;
        }

        return Ai.SquadIntact.Decide(up, squad.Ai?.Size ?? squad.Members.Count, !squad.Leader.IsNone, Ai.SquadIntact.Down(table, squad.Leader),
            persistentHome: false, squad.Ai is { AnimalsOnly: true });
    }

    /// <summary>
    /// The defending player's living characters in a town (XZ, its radius).
    /// </summary>
    List<CharacterCold> PlayersAt(World world, CampaignTown t)
    {
        var at = CentreOf(world, t);
        float r = RadiusOf(world, t);
        int player = PlayerFactionAt(world, t);
        var found = new List<CharacterCold>();
        var prev = world.Characters.Previous;
        for (int i = 0; i < prev.Length; i++)
        {
            if (!prev[i].Alive || world.Characters.Cold(i) is not { IsPlayer: true } cold) continue;

            if (CountsForTarget(world, cold, player) && Vector2.DistanceSquared(new Vector2(prev[i].Position.X, prev[i].Position.Z), at) <= r * r)
                found.Add(cold);
        }

        return found;
    }

    /// <summary>
    /// The player's characters in a town: (in all, up).
    /// </summary>
    (int All, int Up) PlayersIn(World world, CampaignTown t)
    {
        int all = 0, up = 0;
        foreach (var cold in PlayersAt(world, t))
        {
            all++;
            if (cold.DiedTick < 0 && cold.Medical is not { Unconscious: true } and not { Dead: true }) up++;
        }

        return (all, up);
    }

    /// <summary>
    /// More than 2 player characters in the town that are not sneaking out of a fight (the original's A, <c>FUN_1405c9750</c>), and more than half of
    /// A is B: the characters of the town in posture 0 (not staying low, crawling, playing dead or knocked out; vfunc <c>0x368</c>) or in a bed
    /// (<c>+0x2f8</c> 1), stealthed ones included (<b>Verified</b>, <c>FUN_1409c70f0</c>): an assault keeps going.
    /// </summary>
    bool PlayersHold(World world, CampaignTown t)
    {
        int seen = 0, standing = 0;
        foreach (var cold in PlayersAt(world, t))
        {
            if ((cold.Orders & CharacterOrders.Sneak) == 0 || cold.InCombat) seen++;
            if (cold.InSomething == Locks.HeldState.Bed || cold.DiedTick < 0 && CharacterFacts.PostureZero(cold))
                standing++;
        }

        return seen > 2 && standing * 2 > seen;
    }

    /// <summary>
    /// Whether a player character stands up in the town.
    /// </summary>
    bool PlayersStanding(World world, CampaignTown t) => PlayersIn(world, t).Up > 0;

    /// <summary>
    /// The first door fixture of each of a town's buildings (a placed town's by site, a player town's by its buildings): slot 92 reads only the
    /// building's first door (<c>Building</c> slot 124).
    /// </summary>
    static IEnumerable<Locks.Fixture> TownDoors(World world, CampaignTown t) =>
        world.Fixtures.All.Where(f => f.Kind == Locks.FixtureKind.Door && f.DoorIndex == 0
            && (t.Site >= 0 ? f.Site == t.Site : t.PlayerTown > 0 && world.Buildings.Find(f.Building) is { } b && b.Town == t.PlayerTown));

    /// <summary>
    /// Town slot 92 (<c>FUN_1408cc930</c>): no house door of the town is closed (a broken one counts as open); true without any.
    /// </summary>
    static bool DoorsOpen(World world, CampaignTown t) =>
        TownDoors(world, t).All(f => f.IsGate || f.DoorBroken || f.Motion != Locks.DoorMotion.Closed);

    /// <summary>
    /// Town slot 96 (<see cref="Locks.LockSystem.GatesLockedUp"/>, the rule DC 58 reads) over the town's buildings.
    /// </summary>
    bool WallsLockedUp(World world, CampaignTown t) => Locks.LockSystem.GatesLockedUp(world, TownBuildingIds(world, t));

    /// <summary>
    /// The instance ids of a town's buildings: a placed town's by site, a player town's by its buildings.
    /// </summary>
    IEnumerable<string> TownBuildingIds(World world, CampaignTown t)
    {
        if (t.Site >= 0) return _data.Sites[t.Site].Buildings.Select(b => b.Key);
        if (t.PlayerTown <= 0) return [];

        return world.Buildings.All.Where(b => b.Town == t.PlayerTown).Select(b => b.Id);
    }

    /// <summary>
    /// Some faction runs a hostile campaign against the player (a defence ends only when none does; <c>FUN_1407f2e80</c> asks every faction's war
    /// manager).
    /// </summary>
    internal bool HostileAgainstPlayer(World world, int player)
    {
        if (_wars is null) return false;   // no war manager made yet (the AI can ask before the population's first check)

        foreach (var m in _wars)
        {
            foreach (var a in m.Actives)
            {
                if (a.Phase == 2 || !_data.IsPlayerFaction(world, a.Enemy)) continue;
                if (world.Players.Mode == PlayerMode.FreeClans && a.Enemy != player) continue;
                if (CampaignOf(a.CampaignId) is { IsHostile: true }) return true;
            }
        }

        return false;
    }

    #endregion

    #region Moving

    /// <summary>
    /// Sets every campaign platoon's goal (the leader's: the target, or home once ended; the others': the leader) and moves the unloaded ones in
    /// straight lines at the <c>travel speed unloaded</c> speeds (leader TRAVEL_TARGET, others TRAVEL_TARGET_FAST: WALK 25, JOG 55, RUN 90; GROUPED
    /// and NO_SPEED_CHANGE leader 25, others 60 or 90 beyond 25000; all capped at 70). Serial: followers read their leader's place.
    /// </summary>
    void MoveCampaigns(World world, float dt)
    {
        foreach (var m in _wars!)
        {
            foreach (var inst in m.Actives)
            {
                if (CampaignOf(inst.CampaignId) is not { } c || world.Platoons.Find(inst.Leader) is not { } leader) continue;

                var regions = world.SystemOf<Locks.LockSystem>()?.Regions;
                var goalTown = inst.Phase == 2 ? inst.Home : inst.Target;
                var target = Gone(world, goalTown)
                    ? leader.Position
                    : inst.Phase != 2 && goalTown.PlayerTown > 0 && TownExit.HasGates(world, _data, goalTown)
                        ? TownExit.Of(world, _data, regions, goalTown, _campaignGates, leader.Position)
                        : CentreOf(world, goalTown);
                int count = inst.Platoons.Count, slots = count > TrailSlots ? count + 1 : TrailSlots, follower = 0;
                LayTrail(world, inst, leader.Position, slots, count);
                foreach (int id in inst.Platoons)
                {
                    if (world.Platoons.Find(id) is not { } p) continue;

                    bool leads = p == leader;

                    // A leader whose target is gone stays where it is (engine choice). Follower i keeps i × slots × 150 / N back along the leader's
                    // trail (engine choice for the Unknown: the trail point, not the leader platoon).
                    var goal = leads ? target : TrailPoint(inst, ++follower * slots * TrailStep / count);
                    p.CampaignGoal = goal;

                    // The unloaded step stops a stand-in before its campaign's job (FUN_1407ee790): one at the player's town waits there to be
                    // made instead of walking through its closed gate (#1642).
                    if (p.State != PlatoonState.Unloaded || StandsStill(world, p)) continue;

                    var to = goal - p.Position;
                    float d = to.Length() - (leads ? 0 : CampaignFollowDistance);
                    if (d <= 0) continue;

                    float speed = CampaignSpeed(c.TravelSpeedUnloaded, leads, d);

                    // The leader takes the roads by the original's rule; followers go straight for it (engine choice: their goal moves every look).
                    if (leads) Travel(p, goal, speed * dt);
                    else p.Position += to / to.Length() * MathF.Min(speed * dt, d);
                }
            }
        }
    }

    /// <summary>
    /// Whom a loaded campaign platoon fights besides its faction's enemies (docs/game/factions-squads-towns.md "Campaigns", enemies): in phase 1,
    /// everyone in the target town or in none (<c>AggroSystem.WarEnemy</c>) when its <c>pt2</c> package is a Package_WarAssault (signal 20 or 32),
    /// else the target faction when the campaign is hostile; nobody in the other phases.
    /// </summary>
    WarTargets AssaultTargets(World world, CampaignInstance inst, bool leads)
    {
        if (inst.Phase != 1 || CampaignOf(inst.CampaignId) is not { } c) return WarTargets.None;

        if (c.PackageOf(1, leads) is { } id && _data.Ai.Package(id) is { Signal: 20 or 32 })
            return new WarTargets(-1, true, inst.Target);

        return c.IsHostile && inst.Enemy >= 0 ? new WarTargets(inst.Enemy, false, CampaignTown.None) : WarTargets.None;
    }

    #endregion

    #region Announcements

    /// <summary>
    /// The dialogue's announcement query (<see cref="Dialogue.DialogueSystem.Announce"/>), set by the host; null: none.
    /// </summary>
    public Func<World, CharacterId, string, bool>? Announcer { get; set; }

    /// <summary>
    /// The squads' memories (the dialogue system's): a squad that leaves the world hands its memory to its platoon
    /// (<see cref="StoredSquad.Memory"/>), and gets it back when it returns; null: none kept.
    /// </summary>
    public Dialogue.SquadMemory? Memory { get; set; }

    /// <summary>
    /// The announcement needs the leader within this of the camera and a target-faction member within this of the leader (<b>Verified</b>, task 129).
    /// </summary>
    /// <summary>
    /// Horizontal camera distance within which a campaign announcement is heard and cuts the camera.
    /// </summary>
    internal const float AnnounceRange = 2500;

    /// <summary>
    /// 129 Approaching fast's update (<c>Task_MakeAnnouncement</c>, <c>FUN_140355770</c>, <b>Verified</b>), acted out by the speaker's own goal
    /// (<see cref="Ai.AiBehaviour.Announce"/>) for a character of a campaign's platoon: on <paramref name="arrival"/> (the run's first update, its
    /// +0x7a) "{1} has arrived at {2}" for a town target; then, with the speaker within 2500 of the camera and a target-faction member within 2500 of
    /// it (<c>FUN_140354990</c>), the campaign's <c>dialog announcement</c> as event 2. Serial. Whether the line started.
    /// </summary>
    internal bool Announce(World world, CharacterId speaker, bool arrival)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(speaker, out int s) || table.Cold(s)?.Ai?.Squad is not { PlatoonId: >= 0 } squad) return false;
        if (world.Platoons.Find(squad.PlatoonId) is not { Campaign: { } inst } || CampaignOf(inst.CampaignId) is not { } c) return false;

        if (arrival && Exists(world, inst.Target))
            PostCampaign(world, inst, Loc.Tr("{1} has arrived at {2}", Shown(c), ShownNameOf(world, inst.Target)));

        return TryAnnounce(world, inst, c, speaker, table.Next[s].Position);
    }

    /// <summary>
    /// Whether the announcement of the campaign of <paramref name="speaker"/>'s platoon is over: the campaign has left phase 0 for a phase with a
    /// package of its own (the platoons' next package update drops the pt1 package), or ends its phase-0 wait at its war manager's next turn (it
    /// waits on its announcement, its lead platoon has arrived and that platoon's leader has delivered the announcement and says nothing,
    /// <see cref="LeaderDelivered"/>). A 129 taken up anew then does not announce again (<see cref="Ai.AiSystem"/>'s announcements;
    /// docs/game/factions-squads-towns.md "Campaigns", announcement). Serial.
    /// </summary>
    internal bool AnnouncementOver(World world, CharacterId speaker)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(speaker, out int s) || table.Cold(s)?.Ai?.Squad is not { PlatoonId: >= 0 } squad) return false;
        if (world.Platoons.Find(squad.PlatoonId) is not { Campaign: { } inst }) return false;
        if (CampaignOf(inst.CampaignId) is not { DialogAnnouncement: not null } c) return false;
        if (inst.Phase != 0) return c.PackageOf(inst.Phase, leader: true) != c.PackageOf(0, leader: true);
        if (inst.Leader < 0 || world.Platoons.Find(inst.Leader) is not { } leader) return false;

        return Arrived(world, inst, leader) && LeaderDelivered(world, leader);
    }

    /// <summary>
    /// The announcement itself (<c>FUN_140685750</c> with the campaign's root): not by a speaker that is down, nor without the dialogue or a
    /// target faction. Whether it started.
    /// </summary>
    bool TryAnnounce(World world, CampaignInstance inst, CampaignData c, CharacterId speaker, Vector3 at)
    {
        if (Announcer is null || inst.Enemy < 0 || c.DialogAnnouncement is not { } announcement) return false;
        if (!world.Characters.TryResolveNext(speaker, out int ls) || !world.Characters.Next[ls].Alive
            || world.Characters.Cold(ls)?.Medical?.Incapacitated == true)
            return false;

        if (!AnnouncementHeard(world, inst, new Vector2(at.X, at.Z)) || !Announcer(world, speaker, announcement)) return false;

        inst.Announcer = speaker;
        inst.AnnouncedAt = world.GameHours;
        return true;
    }

    /// <summary>
    /// The announcement's conditions (task 129, <c>FUN_140354990</c>): the leader within 2500 of the camera and a member of the target faction
    /// within 2500 of the leader. On a multiplayer server any present seat of a clan the announcement is for (<see cref="IsAnnouncedTo"/>) satisfies
    /// the camera check, and any of these clans' characters the other.
    /// </summary>
    bool AnnouncementHeard(World world, CampaignInstance inst, Vector2 at)
    {
        if (inst.Enemy < 0 || !CameraNearAnnouncement(world, inst.Enemy, at)) return false;

        var table = world.Characters;
        for (int i = 0; i < table.Previous.Length; i++)
        {
            if (!table.Previous[i].Alive || table.Cold(i) is not { } c) continue;

            var memberAt = new Vector2(table.Previous[i].Position.X, table.Previous[i].Position.Z);
            if (Vector2.DistanceSquared(memberAt, at) <= AnnounceRange * AnnounceRange && IsAnnouncedTo(world, inst.Enemy, c.Faction)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a campaign's announcement to <paramref name="enemy"/> is for <paramref name="faction"/> too: the faction itself and, on a server, the
    /// clans on its side (<see cref="Player.PlayerRoster.SideOf"/>; engine choice: the original has one player). The announcement waited for the
    /// base's owner alone, so with him elsewhere the raid stood at the gate before the allies who had come to defend the base (#3965).
    /// </summary>
    internal static bool IsAnnouncedTo(World world, int enemy, int faction)
    {
        if (faction == enemy) return true;
        if (world.Settings.Server is null) return false;

        foreach (var clan in world.Players.SideOf(enemy))
        {
            if (clan.Index == faction) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a relevant camera is within <see cref="AnnounceRange"/> of <paramref name="at"/>: single-player checks <see cref="_focus"/>; a
    /// multiplayer server checks every present seat the announcement is for (<see cref="IsAnnouncedTo"/>; every present seat when
    /// <paramref name="enemy"/> is not a played faction).
    /// </summary>
    bool CameraNearAnnouncement(World world, int enemy, Vector2 at)
    {
        const float range2 = AnnounceRange * AnnounceRange;
        if (world.Settings.Server is null)
            return _focus is { } camera && Vector2.DistanceSquared(at, new Vector2(camera.X, camera.Z)) <= range2;

        bool played = world.Players.IsPlayed(enemy);
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || played && !IsAnnouncedTo(world, enemy, seat.Faction.Index)) continue;
            if (FocusOf(seat.Id) is { } cam && Vector2.DistanceSquared(at, new Vector2(cam.X, cam.Z)) <= range2)
                return true;
        }

        return false;
    }

    #endregion

    #region Trail

    /// <summary>
    /// The trail's step and its first slot count (<b>Verified</b>, <c>FUN_1409d6070</c>).
    /// </summary>
    const float TrailStep = 150;
    /// <summary>
    /// The trail's first slot count (see <see cref="TrailStep"/>).
    /// </summary>
    const int TrailSlots = 5;

    /// <summary>
    /// The leader's trail, each war-manager run (<b>Verified</b>): an empty one is seeded with <paramref name="slots"/> + 1 points within ±100 of the
    /// leader; the leader's place is added once it is over 150 from the newest; one oldest point is dropped while there are more points than
    /// platoons.
    /// </summary>
    void LayTrail(World world, CampaignInstance inst, Vector2 leader, int slots, int platoons)
    {
        var trail = inst.Trail;
        if (trail.Count == 0)
        {
            ulong key = (ulong)inst.Faction << 32 | (uint)inst.Id;
            for (int k = 0; k <= slots; k++)
            {
                float x = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignTrail + (ulong)(2 * k))) * 200 - 100;
                float z = Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Campaign, SeedSalts.CampaignTrail + (ulong)(2 * k + 1))) * 200 - 100;
                trail.Add(leader + new Vector2(x, z));
            }
        }
        else if (Vector2.Distance(trail[^1], leader) > TrailStep) trail.Add(leader);

        if (trail.Count > Math.Max(platoons, 1)) trail.RemoveAt(0);
    }

    /// <summary>
    /// A follower platoon's point on the lead's trail (campaign slot 21 <c>FUN_1409d5990</c>, <b>Verified</b>): slots x 150 / platoons x its index
    /// in the campaign's list (0 when it is not in it) back from the newest point; null while the trail is empty. A pure read (any phase).
    /// </summary>
    internal static Vector2? TrailAim(CampaignInstance inst, int platoon)
    {
        if (inst.Trail.Count == 0 || inst.Platoons.Count == 0) return null;

        int count = inst.Platoons.Count, slots = count > TrailSlots ? count + 1 : TrailSlots;
        int index = Math.Max(inst.Platoons.IndexOf(platoon), 0);
        return TrailPoint(inst, slots * TrailStep / count * index);
    }

    /// <summary>
    /// The point <paramref name="back"/> units back along the trail from its newest point (its oldest when the trail is shorter).
    /// </summary>
    static Vector2 TrailPoint(CampaignInstance inst, float back)
    {
        var trail = inst.Trail;
        for (int k = trail.Count - 1; k > 0; k--)
        {
            float d = Vector2.Distance(trail[k], trail[k - 1]);
            if (back <= d) return Vector2.Lerp(trail[k], trail[k - 1], d > 0 ? back / d : 0);

            back -= d;
        }

        return trail[0];
    }

    #endregion

    #region Column

    /// <summary>
    /// The off-screen speed of a campaign platoon, in units per second: by its <c>move speed</c>, else the leader 25 and the others 60, or 90 more
    /// than 25000 away.
    /// </summary>
    static float CampaignSpeed(MoveSpeed speed, bool leader, float distance) => MathF.Min(StandInSpeedCap, speed switch
    {
        MoveSpeed.Walk => 25,
        MoveSpeed.Jog => 55,
        MoveSpeed.Run => 90,
        _ => leader ? 25 : distance > 25000 ? 90 : 60,
    });

    /// <summary>
    /// A loaded campaign platoon (serial, from the roaming look): whom it fights besides its faction's enemies (<see cref="AssaultTargets"/>) and
    /// its intact flag, which 215's column reads (<see cref="Ai.MissionFormation"/>). Its members move by their own goals.
    /// </summary>
    void StepCampaignLoaded(World world, Platoon p, Squad squad)
    {
        squad.War = AssaultTargets(world, p.Campaign!, p.Campaign!.Leader == p.Id);
        Intact(world, p);
    }

    #endregion

    #region State hash

    /// <summary>
    /// The war managers once any faction has started or queued a campaign, the kept wild squads while there are any, the towns' artifacts while any
    /// are left, the towns' versions once one is replaced (<see cref="HashOverrides"/>), the placed towns' recalculated levels and the prosperity
    /// of the factions below their cap (so worlds without them hash as before).
    /// </summary>
    public void Hash(ref StateHasher h)
    {
        HashWars(ref h);
        HashArtifacts(ref h);
        HashOverrides(ref h);
        _levels.Hash(ref h);
        if (_prosperity is not null)
        {
            for (int f = 0; f < _prosperity.Length; f++)
            {
                if (_prosperity[f] < _data.FactionRecord(f).MaxProsperity)
                {
                    h.Add(f);
                    h.Add(_prosperity[f]);
                }
            }
        }

        foreach (var (site, kept) in _keptWild)
        {
            h.Add(site);
            foreach (var k in kept)
            {
                h.Add(Rng.StableHash(k.TemplateId));
                h.Add(k.Stored.Members.Count);
                if (k.Purse.ShoppingDay.HasValue || k.Purse.AnimalDay.HasValue) k.Purse.Hash(ref h);
                k.Stay?.Hash(ref h);
                foreach (var m in k.Stored.Members)
                {
                    h.Add(m.Position.X);
                    h.Add(m.Position.Z);
                }

                if (k.Stored.Dead.Count == 0) continue;

                // Only for squads with dead, so worlds without them hash as before (as a stored platoon's).
                h.Add(0x44656164);
                h.Add(k.Stored.Dead.Count);
            }
        }
    }

    /// <summary>
    /// Adds the war managers' state to the world's state hash, once any manager started or queued a campaign.
    /// </summary>
    void HashWars(ref StateHasher h)
    {
        if (_wars is null || !_wars.Any(m => m.NextId > 0 || m.NextRequestId > 0 || m.Requests.Count > 0)) return;

        h.Add(_warCursor);
        foreach (var m in _wars)
        {
            h.Add(m.NextId);
            if (m.NextRequestId > 0) h.Add(m.NextRequestId);
            h.Add(m.UpdateTime);
            foreach (var known in m.Known) known.HashClanStarts(ref h);

            h.Add(m.Actives.Count);
            foreach (var a in m.Actives)
            {
                h.Add(a.Id);
                h.Add(a.Phase);
                h.Add(a.Reached);
                h.Add(a.Trig);
                h.Add(a.Leader);
                h.Add(a.Men);
                h.Add(a.Announcer);
                h.Add(a.AnnouncedAt);
                h.Add(a.ArrivedAt);
                h.Add(a.Trail.Count);
                foreach (var t in a.Trail)
                    h.Add(t);

                h.Add(a.Platoons.Count);
                foreach (int id in a.Platoons)
                    h.Add(id);

                // only while a cannibal platoon's members carry, so other worlds hash as before
                if (a.CarryStarts.Count > 0)
                {
                    foreach (int id in a.Platoons)
                    {
                        if (!a.CarryStarts.TryGetValue(id, out double carry)) continue;

                        h.Add(id);
                        h.Add(carry);
                    }
                }
            }

            h.Add(m.Requests.Count);
            foreach (var r in m.Requests)
            {
                h.Add(r.RequestId);
                h.Add(Rng.StableHash(r.CampaignId));
                h.Add(r.Due);
                h.Add(r.Tries);
            }
        }
    }

    #endregion
}