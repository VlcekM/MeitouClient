using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Population;

/// <summary>
/// One place in a squad template where a unique character stands: the CHARACTER record and the squad role it is made in.
/// </summary>
internal readonly record struct UniquePost(string Record, SquadRole Role);

/// <summary>
/// The server's boss respawn (<c>--boss-respawn</c>, <see cref="World.BossRespawnHours"/>; Meitou, not in the original, where a dead unique never
/// comes back; docs/simulation.md "Boss respawn"): a unique character dead, imprisoned or unconscious for that many game hours is made again.
/// <list type="bullet">
/// <item>Its clock is its entry's (<see cref="UniqueEntry.AwaySince"/>, saved): it starts at the population look that first finds it away and
/// ends when free and awake. Never timed while alive: a unique that belongs to a human player (<see cref="UniqueEntry.PlayersOwn"/>) and
/// the data's own prisoners (<see cref="UniqueCharacters.IsSeededPrisoner"/>); once dead, both are timed too. Never timed at all: a unique whose
/// replacement is itself (it is copied already).</item>
/// <item>Once due, with a town's own squad of a template that names it in the world (<see cref="HomeInWorld"/>), it is made there as a resident
/// is (<see cref="PopulationSystem.SpawnResident"/>), leading the squad when its post is the leader's; with no one alive in any such squad, it
/// waits for the squad to be made afresh instead of coming back alone. With such a squad out of the world it waits for it to come in, as a
/// loose-item slot waits for its zone (a regenerating empty squad releases its due uniques before rebuilding,
/// <see cref="BeforeRegenerate"/>). With no squad left, a started non-player town whose current resident or bar templates name it gets a fresh
/// squad for it once loaded (<see cref="TownHome"/>); with none left (roaming and campaign squads, unvisited or taken-over towns) its entry is
/// erased, so the next squad made from a template naming it makes it.</item>
/// <item>The old body, dead, held or unconscious, in the world or out of it, is a unique no more (<see cref="CharacterCold.FormerUnique"/>): it stays where
/// it is and the unique table does not follow it.</item>
/// <item>While one of its uniques is away and timed, or dead among it since the last look, a wiped town squad is kept to be made afresh as a
/// <c>regenerates</c> one is (<see cref="Awaits"/>, <see cref="LostUnique"/>), so the unique has a squad to come back to.</item>
/// </list>
/// Runs on the population look, serial.
/// </summary>
internal sealed class BossRespawn(PopulationSystem population, PopulationData data)
{
    #region Clock

    /// <summary>
    /// The uniques away and timed at the last <see cref="Step"/> (empty while the option is off).
    /// </summary>
    readonly HashSet<string> _awaited = new(StringComparer.Ordinal);

    /// <summary>
    /// Returning uniques currently owned by a human player and not dead, so their solo town home squads are kept when their town unloads.
    /// </summary>
    readonly HashSet<string> _heldByPlayer = new(StringComparer.Ordinal);

    /// <summary>
    /// Uniques currently due to return, so a regenerating town platoon can release them right before building (<see cref="BeforeRegenerate"/>).
    /// </summary>
    readonly HashSet<string> _due = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether each unique record met is one the boss respawn times (<see cref="Returns"/>; the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, bool> _returns = new(StringComparer.Ordinal);

    /// <summary>
    /// Dialogue and role classification for each resident post.
    /// </summary>
    readonly Dictionary<(string Record, string Template, SquadRole Role), bool> _desks = [];

    /// <summary>
    /// Dead uniques whose resident role has been resolved.
    /// </summary>
    readonly Dictionary<string, bool> _police = new(StringComparer.Ordinal);

    /// <summary>
    /// A bounty or bail dialogue, or the chief of a law enforcement squad without dialogue.
    /// </summary>
    internal bool PoliceDesk(World world, string record, string template, SquadRole role)
    {
        var key = (record, template, role);
        if (_desks.TryGetValue(key, out bool known)) return known;

        bool leader = role == SquadRole.Leader;
        bool desk = world.SystemOf<Dialogue.DialogueSystem>()?.BountyDesk(record, template, leader) == true
            || leader && Bodies.CharacterAssembly.NpcClassOf(data.Db.Find(record)) == FundamentalType.LawEnforcement;
        _desks[key] = desk;
        return desk;
    }

    /// <summary>
    /// Dead unique officers use the desk interval while retaining the unique registry's single owner and retirement rules.
    /// </summary>
    double Delay(World world, string record, UniqueEntry entry)
    {
        float policeHours = world.Settings.Server?.PoliceRespawnFor(world.Players.Mode) ?? 0;
        if (entry.State != UniqueState.Dead || policeHours <= 0)
            return world.BossRespawnHours;

        if (!_police.TryGetValue(record, out bool police))
        {
            police = TownHome(world, record) is { Resident: true } home && PoliceDesk(world, record, home.TemplateId, home.Role);
            _police[record] = police;
        }

        return police ? policeHours : world.BossRespawnHours;
    }

    /// <summary>
    /// Each unique's clock, in record id order: alive, it ends; away, it starts at this look and, once the option's hours old, the unique comes
    /// back (<see cref="Return"/>). After the look's refresh of the unique states.
    /// </summary>
    internal void Step(World world)
    {
        _awaited.Clear();
        _heldByPlayer.Clear();
        _due.Clear();
        _holdingKnown = false;
        if (world.BossRespawnHours <= 0 && (world.Settings.Server?.PoliceRespawnFor(world.Players.Mode) ?? 0) <= 0) return;

        List<string>? due = null;
        foreach (var (recordId, e) in world.Uniques.All)
        {
            double hours = Delay(world, recordId, e);
            if (hours <= 0 || !Away(world, recordId, e)) continue;

            _awaited.Add(recordId);
            if (world.GameHours - e.AwaySince >= hours)
            {
                (due ??= []).Add(recordId);
                _due.Add(recordId);
            }
        }

        foreach (string recordId in due ?? []) Return(world, recordId);
    }

    /// <summary>
    /// Time death, imprisonment and continuous unconsciousness without changing the state campaigns read. An unloaded unconscious
    /// character keeps its clock until the next live check, after offscreen healing.
    /// </summary>
    bool Away(World world, string recordId, UniqueEntry e)
    {
        if (e.State != UniqueState.Dead)
        {
            var body = LiveBody(world, e);
            if (!e.Away && body is null)
            {
                if (e.AwaySince >= 0) _awaited.Add(recordId);

                return false;
            }

            bool own = body is null
                ? e.PlayersOwn
                : body.IsPlayer || body.Faction >= 0 && data.IsPlayerFaction(world, body.Faction);

            e.PlayersOwn = e.Away && own;
            if (own || world.Uniques.IsSeededPrisoner(recordId) || !e.Away && body?.Medical?.Unconscious != true)
            {
                e.AwaySince = -1;
                if (own && Returns(recordId)) _heldByPlayer.Add(recordId);

                return false;
            }
        }
        else
        {
            e.PlayersOwn = false;
        }

        if (!Returns(recordId)) return false;
        if (e.AwaySince < 0) e.AwaySince = world.GameHours;

        return true;
    }

    /// <summary>
    /// The unique's current body, absent while its squad is stored.
    /// </summary>
    static CharacterCold? LiveBody(World world, UniqueEntry e) =>
        !e.Handle.IsNone && world.Characters.TryResolveNext(e.Handle, out int slot) ? world.Characters.Cold(slot) : null;

    /// <summary>
    /// <see cref="ReturnsRecord"/> of a record id, cached.
    /// </summary>
    bool Returns(string recordId)
    {
        if (_returns.TryGetValue(recordId, out bool known)) return known;

        bool returns = ReturnsRecord(data.Db.Find(recordId));
        _returns[recordId] = returns;
        return returns;
    }

    /// <summary>
    /// Whether a record is a unique the boss respawn brings back: a CHARACTER or ANIMAL_CHARACTER whose <c>unique replacement spawn</c> is not
    /// itself (the base game's Protector Of The Flame, which the squad factory copies already).
    /// </summary>
    static bool ReturnsRecord(GameRecord? record) =>
        record is { Type: FcsRecordType.Character or FcsRecordType.AnimalCharacter } && !NamesItself(record);

    /// <summary>
    /// Whether a unique's first <c>unique replacement spawn</c> is the unique itself.
    /// </summary>
    static bool NamesItself(GameRecord record) =>
        record.GetReferences("unique replacement spawn") is { Count: > 0 } replacements && replacements[0].TargetStringId == record.StringId;

    #endregion

    #region Posts

    /// <summary>
    /// The unique posts of each squad template, as <see cref="PostsOf"/> found them (the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<UniquePost>> _posts = new(StringComparer.Ordinal);

    /// <summary>
    /// The <c>housemates</c> of each squad template, as <see cref="HousematesOf"/> found them (the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, IReadOnlyList<RecordLink>> _housemates = new(StringComparer.Ordinal);

    /// <summary>
    /// The returning uniques each squad template or one of its housemates names, as <see cref="NamedBy"/> found them (the data does not change in
    /// a world).
    /// </summary>
    readonly Dictionary<string, HashSet<string>> _named = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a squad template names a unique that is away and timed, or currently held by a human player: its wiped town squad is kept to be made
    /// afresh (<see cref="PopulationSystem.KeptWiped(Platoon)"/>).
    /// </summary>
    internal bool Awaits(string templateId)
    {
        if (_awaited.Count == 0 && _heldByPlayer.Count == 0) return false;

        foreach (var post in PostsOf(templateId))
            if (_awaited.Contains(post.Record) || _heldByPlayer.Contains(post.Record)) return true;

        return false;
    }

    /// <summary>
    /// Whether a town squad with no one alive holds the body of a unique its template names (option on), dead since the last look and so not
    /// awaited yet (<see cref="Awaits"/>): the next look starts its clock, so the squad is kept to be made afresh as an awaited one is.
    /// </summary>
    internal bool LostUnique(World world, Squad squad)
    {
        if (world.BossRespawnHours <= 0 && (world.Settings.Server?.PoliceRespawnFor(world.Players.Mode) ?? 0) <= 0) return false;

        var posts = PostsOf(squad.TemplateId);
        if (posts.Count == 0) return false;

        var table = world.Characters;
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { FormerUnique: false } cold) continue;
            foreach (var post in posts)
            {
                if (post.Record != cold.RecordId) continue;
                if (world.BossRespawnHours > 0 || PoliceDesk(world, post.Record, squad.TemplateId, post.Role)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a platoon marked to be made afresh is a home of a unique that is awaited (<see cref="HomePlatoon"/>, <see cref="Awaits"/>): once
    /// its last dead have left it, it is kept out of the world for the unique to come back with it rather than dropped.
    /// </summary>
    internal bool AwaitsHome(World world, Platoon p) => p.Regenerate && HomePlatoon(world, p) && Awaits(p.TemplateId);

    /// <summary>
    /// Releases any due unique named by a regenerating home platoon's template right before the platoon is built afresh, so a solo unique squad
    /// rebuilds with its unique in one step. Returns true when at least one due unique was released.
    /// </summary>
    internal bool BeforeRegenerate(World world, Platoon p)
    {
        if (_due.Count == 0 || !HomePlatoon(world, p)) return false;

        bool released = false;
        foreach (var post in PostsOf(p.TemplateId))
        {
            if (!_due.Contains(post.Record)) continue;

            Retire(world, post.Record);
            world.Uniques.Return(post.Record);
            _due.Remove(post.Record);
            released = true;
        }

        return released;
    }

    /// <summary>
    /// The role a squad template makes unique <paramref name="recordId"/> in; null: it does not name it.
    /// </summary>
    internal SquadRole? RoleIn(string templateId, string recordId)
    {
        foreach (var post in PostsOf(templateId))
            if (post.Record == recordId) return post.Role;

        return null;
    }

    /// <summary>
    /// Whether a squad template has a post (<see cref="PostsIn"/>) for a returning unique that is away, timed unconscious or free to be made (no
    /// entry): its town squad saved with no one in it is that unique's home, kept by the boss respawn, so a load makes it a stand-in to be made
    /// afresh (<see cref="Saving.SaveLoader"/>). An awake, free unique elsewhere does not keep it.
    /// </summary>
    internal static bool NamesMissingBoss(GameDatabase db, UniqueCharacters uniques, string templateId)
    {
        foreach (var post in PostsIn(db, templateId))
            if (uniques.Find(post.Record) is not { Away: false, AwaySince: < 0 }) return true;

        return false;
    }

    /// <summary>
    /// <see cref="PostsIn"/> of a squad template, cached.
    /// </summary>
    IReadOnlyList<UniquePost> PostsOf(string templateId)
    {
        if (_posts.TryGetValue(templateId, out var known)) return known;

        var posts = PostsIn(data.Db, templateId);
        _posts[templateId] = posts;
        return posts;
    }

    /// <summary>
    /// Where a squad template's returning uniques stand: its <c>leader</c> as the leader, its <c>choosefrom</c> as the leader when it names none,
    /// else as squad members, its <c>squad</c> and <c>squad2</c>, and its <c>animals</c> (leading when nothing precedes them) and <c>animals2</c>,
    /// each record once, in that order.
    /// </summary>
    static List<UniquePost> PostsIn(GameDatabase db, string templateId)
    {
        var posts = new List<UniquePost>();
        if (db.Find(templateId) is not { } record || !SquadFactory.IsTemplate(record)) return posts;

        var template = SquadTemplate.From(record);
        if (template.Leader is { } leader) AddPost(db, posts, leader.Id, SquadRole.Leader);

        var chosen = template.Leader is null ? SquadRole.Leader : SquadRole.Squad1;
        foreach (var entry in template.ChooseFrom) AddPost(db, posts, entry.Id, chosen);
        foreach (var entry in template.Squad) AddPost(db, posts, entry.Id, SquadRole.Squad1);
        foreach (var entry in template.Squad2) AddPost(db, posts, entry.Id, SquadRole.Squad2);

        bool animalLeads = template.Leader is null && template.ChooseFrom.Count == 0
            && template.Squad.Count == 0 && template.Squad2.Count == 0;
        for (int i = 0; i < template.Animals.Count; i++)
            AddPost(db, posts, template.Animals[i].Id, animalLeads && i == 0 ? SquadRole.Leader : SquadRole.Squad1);
        foreach (var entry in template.Animals2) AddPost(db, posts, entry.Id, SquadRole.Squad2);

        return posts;
    }

    /// <summary>
    /// Adds the post of CHARACTER <paramref name="recordId"/> in <paramref name="role"/> when it is a returning unique not listed yet.
    /// </summary>
    static void AddPost(GameDatabase db, List<UniquePost> posts, string recordId, SquadRole role)
    {
        var record = db.Find(recordId);
        if (!UniqueCharacters.IsUnique(record) || !ReturnsRecord(record)) return;
        if (posts.Exists(p => p.Record == recordId)) return;

        posts.Add(new UniquePost(recordId, role));
    }

    /// <summary>
    /// The <c>housemates</c> of a squad template; empty when the record is no squad template.
    /// </summary>
    internal IReadOnlyList<RecordLink> HousematesOf(string templateId)
    {
        if (_housemates.TryGetValue(templateId, out var known)) return known;

        var mates = data.Db.Find(templateId) is { } record && SquadFactory.IsTemplate(record) ? SquadTemplate.From(record).Housemates : [];
        _housemates[templateId] = mates;
        return mates;
    }

    /// <summary>
    /// The returning uniques a squad template or one of its housemates has a post for (<see cref="PostsOf"/>).
    /// </summary>
    HashSet<string> NamedBy(string templateId)
    {
        if (_named.TryGetValue(templateId, out var known)) return known;

        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var post in PostsOf(templateId)) named.Add(post.Record);
        foreach (var mate in HousematesOf(templateId))
            foreach (var post in PostsOf(mate.Id)) named.Add(post.Record);

        _named[templateId] = named;
        return named;
    }

    #endregion

    #region Return

    /// <summary>
    /// The sites that hold squads (<see cref="PopulationSystem.SitesHoldingSquads"/>) while <see cref="_holdingKnown"/>: filled by the first town
    /// scan of a <see cref="Step"/> (<see cref="HoldingSquads"/>), forgotten at each step and after each return that makes or erases a unique.
    /// </summary>
    readonly HashSet<int> _holding = [];

    /// <summary>
    /// Whether <see cref="_holding"/> is current.
    /// </summary>
    bool _holdingKnown;

    /// <summary>
    /// A due unique comes back: made in its home squad in the world (<see cref="HomeInWorld"/>), or, with no one alive there, it waits for that
    /// squad to be made afresh with it (<see cref="PopulationSystem.AllDead"/>); else it waits while a home squad is out of the world
    /// (<see cref="HomeOutOfWorld"/>); else, if a started non-player town's current resident or bar templates name it (<see cref="TownHome"/>),
    /// made there in a fresh squad once that town is loaded; else, with no home left, its entry is erased for the next squad that names it. Its old
    /// body is retired either way (<see cref="Retire"/>).
    /// <para>A boss left waiting for an unloaded town (the only outcome that reaches the town scan and keeps the boss due) is scanned again at the
    /// next step. The waiting outcomes change no platoon's <c>Pinned</c>, <c>Origin</c>, <c>Unmade</c> or <c>Guest</c> and add or remove none
    /// (<see cref="HomeOutOfWorld"/> sets only <see cref="Platoon.AwaitsLeave"/> and <see cref="Platoon.Position"/>), so the step's <see cref="HoldingSquads"/> set stays current for
    /// the next boss.</para>
    /// </summary>
    void Return(World world, string recordId)
    {
        if (HomeInWorld(world, recordId) is { } home)
        {
            // A home with no one alive is kept to be made afresh (Awaits): the unique comes back with it (BeforeRegenerate), not alone.
            if (!home.Ready)
            {
                if (population.TownLoaded(home.Squad.Town) && PopulationSystem.AllDead(world, home.Squad))
                {
                    population.RemakeWipedHome(world, home.Squad);
                    _holdingKnown = false;
                }

                return;
            }

            MakeAt(world, recordId, home.Squad, home.Role);
            _holdingKnown = false;
            return;
        }

        if (HomeOutOfWorld(world, recordId)) return;

        if (TownHome(world, recordId) is { } town)
        {
            if (population.StatusOf(town.Site.Index) != SiteStatus.Loaded) return;

            MakeInTown(world, town.Site, town.TemplateId, recordId, town.Role, town.Resident);
            _holdingKnown = false;
            return;
        }

        Retire(world, recordId);
        world.Uniques.Return(recordId);
        _due.Remove(recordId);
        _holdingKnown = false;
    }

    /// <summary>
    /// Makes the unique in <paramref name="squad"/>, as the vendor respawn makes a vendor: a save's platoon first takes its squad as its own so
    /// the new member is kept (<see cref="PopulationSystem.AdoptSaved"/>), the old body is retired and, alive and still in the squad, split off
    /// it (<see cref="LeaveSquad"/>), and the entry is erased and claimed again for the new character, which the spawn binds.
    /// </summary>
    void MakeAt(World world, string recordId, Squad squad, SquadRole role)
    {
        population.AdoptSaved(world, squad);
        Retire(world, recordId);
        LeaveSquad(world, recordId, squad);
        world.Uniques.Return(recordId);
        world.Uniques.TryClaim(recordId);
        _due.Remove(recordId);

        var id = population.SpawnResident(world, squad, recordId, role, atHome: true,
            spawnKind: CharacterSpawnKind.BossRespawn, isRespawn: true);
        if (role == SquadRole.Leader) squad.Leader = id;
        ResetLoot(world, squad.Town, squad.HomeBuilding);
    }

    /// <summary>
    /// Makes the unique in a fresh pinned squad of <paramref name="site"/> when its original solo squad was dropped after recruitment or a save.
    /// </summary>
    void MakeInTown(World world, TownSite site, string templateId, string recordId, SquadRole role, bool resident)
    {
        Retire(world, recordId);
        world.Uniques.Return(recordId);
        _due.Remove(recordId);
        population.SpawnTownUnique(world, site, templateId, recordId, role, resident, out var home);
        ResetLoot(world, site.Index, home);
    }

    /// <summary>
    /// Despawns and respawns the placed loot (<see cref="Items.ItemSlots.ResetBuilding"/>) and stock containers
    /// (<see cref="Trading.TradeSystem.ResetBossHome"/>) of a respawned boss's home building, skipping player-owned, ruined, emptied or active
    /// shop buildings and buildings a player is inside or has a container open in.
    /// </summary>
    internal void ResetLoot(World world, int site, TownBuilding? home)
    {
        if (site < 0 || site >= data.Sites.Count || home is null) return;
        if (world.Fixtures.IsEmptied(home.Key) || world.Fixtures.IsDestroyed(home)) return;
        if (world.Fixtures.PropertyOwner(home.Key) is { } owner && data.IsPlayerFaction(world, owner)) return;
        if (world.Squads.All.Any(s => s.Shop?.Building == home.Key)) return;

        var trade = world.SystemOf<Trading.TradeSystem>();
        if (trade?.PlayerAt(world, home.Key) == true) return;

        world.ItemSlots.ResetBuilding(world, data, home);
        trade?.ResetBossHome(world, site, home);
    }

    /// <summary>
    /// A started non-player town whose current resident (including housemates) or bar templates name <paramref name="recordId"/>, preferring a town
    /// already loaded in the world; null when none does.
    /// </summary>
    (TownSite Site, string TemplateId, SquadRole Role, bool Resident)? TownHome(World world, string recordId)
    {
        (TownSite Site, string TemplateId, SquadRole Role, bool Resident)? unloaded = null;
        var holding = HoldingSquads(world);
        foreach (var site in data.Sites)
        {
            if (!population.SiteStarted(site.Index, holding)) continue;
            if (site.Town.Faction is not { } fid || data.FactionIndex(fid) is not (>= 0 and var factionIndex)) continue;
            if (data.IsPlayerFaction(world, factionIndex)) continue;

            var faction = data.FactionRecord(factionIndex);
            if (!MayName(site.Town, faction, recordId) || TownTemplateFor(site.Town, faction, recordId) is not { } found) continue;

            var match = (site, found.TemplateId, found.Role, found.Resident);
            if (population.StatusOf(site.Index) == SiteStatus.Loaded) return match;
            unloaded ??= match;
        }

        return unloaded;
    }

    /// <summary>
    /// The first resident (including housemates) or bar template of <paramref name="town"/> that names <paramref name="recordId"/>; null: none.
    /// </summary>
    (string TemplateId, SquadRole Role, bool Resident)? TownTemplateFor(TownData town, FactionData faction, string recordId)
    {
        foreach (var entry in ResidentHomes.Entries(town, faction))
        {
            if (RoleIn(entry.Id, recordId) is { } role) return (entry.Id, role, true);

            foreach (var mate in HousematesOf(entry.Id))
                if (RoleIn(mate.Id, recordId) is { } mateRole) return (mate.Id, mateRole, true);
        }

        foreach (var entry in PopulationSystem.BarEntries(town, faction))
            if (RoleIn(entry.Id, recordId) is { } role) return (entry.Id, role, false);

        return null;
    }

    /// <summary>
    /// Whether any template of the town's or the faction's <c>residents</c> or <c>bar squads</c> lists, or one of its housemates, names
    /// <paramref name="recordId"/> (<see cref="NamedBy"/>): a superset of <see cref="TownTemplateFor"/>'s answer, which alone applies
    /// <c>residents override</c>, the town type, the first-entry-wins and v0 rules, taken before it so a town naming none builds no lists.
    /// </summary>
    bool MayName(TownData town, FactionData faction, string recordId) =>
        AnyNames(faction.Residents, recordId)
        || AnyNames(town.Residents, recordId)
        || AnyNames(faction.BarSquads, recordId)
        || AnyNames(town.BarSquads, recordId);

    /// <summary>
    /// Whether a template of <paramref name="links"/>, or one of its housemates, names <paramref name="recordId"/> (<see cref="NamedBy"/>).
    /// </summary>
    bool AnyNames(IReadOnlyList<RecordLink> links, string recordId)
    {
        for (int i = 0; i < links.Count; i++)
            if (NamedBy(links[i].Id).Contains(recordId)) return true;

        return false;
    }

    /// <summary>
    /// The sites that hold squads, from one pass over the platoons the first time a step asks (<see cref="_holding"/>).
    /// </summary>
    HashSet<int> HoldingSquads(World world)
    {
        if (_holdingKnown) return _holding;

        PopulationSystem.SitesHoldingSquads(world, _holding);
        _holdingKnown = true;
        return _holding;
    }

    /// <summary>
    /// Prefer a living home squad in a loaded town. A captive can keep a squad active far from its unloaded home. That squad still reserves
    /// the post, as does a wiped squad awaiting regeneration.
    /// </summary>
    (Squad Squad, SquadRole Role, bool Ready)? HomeInWorld(World world, string recordId)
    {
        (Squad Squad, SquadRole Role, bool Ready)? waiting = null;
        foreach (var squad in world.Squads.All)
        {
            if (!IsHome(world, squad) || RoleIn(squad.TemplateId, recordId) is not { } role) continue;
            if (population.TownLoaded(squad.Town) && !PopulationSystem.AllDead(world, squad)) return (squad, role, true);

            waiting ??= (squad, role, false);
        }

        return waiting;
    }

    /// <summary>
    /// Whether a squad in the world is a town's own NPC squad: of a town, not the dead squad, of a faction no player plays, and with no platoon
    /// or a town's own (<see cref="HomePlatoon"/>).
    /// </summary>
    internal bool IsHome(World world, Squad squad)
    {
        if (squad is not { Town: >= 0, Dead: false, Faction: >= 0 } || data.IsPlayerFaction(world, squad.Faction)) return false;

        return world.Platoons.Find(squad.PlatoonId) is not { } p || HomePlatoon(world, p);
    }

    /// <summary>
    /// Whether a platoon out of the world is a home of the unique: a town's own NPC platoon (<see cref="HomePlatoon"/>) of a template that names
    /// it. The unique waits for it to come in. Every matching regenerating stand-in has its wait cleared and its position returned to its home town
    /// so a carried-off or duplicate empty stand-in cannot block the boss's return at the town.
    /// </summary>
    bool HomeOutOfWorld(World world, string recordId)
    {
        bool found = false;
        foreach (var p in world.Platoons.All)
        {
            if (p.State == PlatoonState.Loaded || RoleIn(p.TemplateId, recordId) is null || !HomePlatoon(world, p)) continue;

            if (p.Regenerate)
            {
                p.AwaitsLeave = false;
                if ((uint)p.Origin < (uint)data.Sites.Count)
                {
                    var site = data.Sites[p.Origin];
                    p.Position = new Vector2(site.Position.X, site.Position.Z);
                }
            }

            found = true;
        }

        return found;
    }

    /// <summary>
    /// Whether a platoon is a town's own NPC platoon a unique can come back to: pinned to a town, not declared dead, not a campaign's, a mod's
    /// guest or one split off another (a captive's own shares its squad's template), and of a faction no player plays.
    /// </summary>
    bool HomePlatoon(World world, Platoon p)
    {
        if (p is not { Origin: >= 0, Pinned: true, Dead: false, Guest: false, Campaign: null, Faction: >= 0 }) return false;

        return !data.IsPlayerFaction(world, p.Faction) && !PopulationSystem.SplitOff(p);
    }

    #endregion

    #region Old body

    /// <summary>
    /// Retires every body of the unique there is before the new one is made: in the world, kept out of it in a stored squad (a platoon's or a
    /// kept wild site's, living or dead), or in a save's platoon (<see cref="RetireSaved"/>). Each is a unique no more
    /// (<see cref="CharacterCold.FormerUnique"/>).
    /// </summary>
    void Retire(World world, string recordId)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
            if (table.Cold(slot) is { } cold && cold.RecordId == recordId) cold.FormerUnique = true;

        foreach (var stored in population.StoredSquads(world))
        {
            foreach (var m in stored.Members.Concat(stored.Dead))
                if (m.Cold.RecordId == recordId) m.Cold.FormerUnique = true;
        }

        foreach (var sp in world.Saved?.Platoons ?? [])
            foreach (var m in sp.Members)
                RetireSaved(m, recordId);
    }

    /// <summary>
    /// Retires a save's platoon member out of the world when it is the unique: its state as it left, else its save record
    /// (<see cref="FormerUniqueSave.Mark"/>), which it is made from.
    /// </summary>
    static void RetireSaved(SavedMember m, string recordId)
    {
        if (m.Gone || !m.Live.IsNone) return;

        if (m.Cold is { } left)
        {
            if (left.RecordId == recordId) left.FormerUnique = true;
            return;
        }

        if (m.Source.RecordId == recordId && m.Source.GameState is { } state) FormerUniqueSave.Mark(state);
    }

    /// <summary>
    /// An old body still alive in the squad the unique is made in (caged at home, carried off) leaves it for a squad of its own where it is
    /// (<see cref="PopulationSystem.SplitOffMember"/>); a dead one stays, a corpse of the squad.
    /// </summary>
    void LeaveSquad(World world, string recordId, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members.ToArray())
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold || cold.RecordId != recordId) continue;
            if (cold.DiedTick < 0 && cold.Medical is not { Dead: true }) population.SplitOffMember(world, squad, id);
        }
    }

    #endregion
}
