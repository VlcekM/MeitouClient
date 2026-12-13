using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Population;

/// <summary>
/// One place in a squad template where a unique character stands: the CHARACTER record and the squad role it is made in.
/// </summary>
internal readonly record struct UniquePost(string Record, SquadRole Role);

/// <summary>
/// The server's boss respawn (<c>--boss-respawn</c>, <see cref="World.BossRespawnHours"/>; Meitou, not in the original, where a dead unique never
/// comes back; docs/simulation.md "Boss respawn"): a unique character that has not been alive (dead or imprisoned, <see cref="UniqueEntry.Away"/>,
/// the campaigns' test of a special leader) for that many game hours is made again.
/// <list type="bullet">
/// <item>Its clock is its entry's (<see cref="UniqueEntry.AwaySince"/>, saved): it starts at the population look that first finds it away and
/// ends when it is alive again. Never timed: a unique that was a human player's character then, the data's own prisoners
/// (<see cref="UniqueCharacters.IsSeededPrisoner"/>), an animal, and a unique whose replacement is itself (it is copied already).</item>
/// <item>Once due, with a town's own squad of a template that names it in the world (<see cref="HomeInWorld"/>), it is made there as a resident
/// is (<see cref="PopulationSystem.SpawnResident"/>), leading the squad when its post is the leader's. With such a squad out of the world it
/// waits for it to come in, as a loose-item slot waits for its zone. With none left (roaming and campaign squads, a town taken over) its
/// entry is erased, so the next squad made from a template naming it makes it.</item>
/// <item>The old body, dead or held, in the world or out of it, is a unique no more (<see cref="CharacterCold.FormerUnique"/>): it stays where
/// it is and the unique table does not follow it.</item>
/// <item>While one of its uniques is away and timed, a wiped town squad is kept to be made afresh as a <c>regenerates</c> one is
/// (<see cref="Awaits"/>), so the unique has a squad to come back to.</item>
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
    /// Whether each unique record met is one the boss respawn times (<see cref="Returns"/>; the data does not change in a world).
    /// </summary>
    readonly Dictionary<string, bool> _returns = new(StringComparer.Ordinal);

    /// <summary>
    /// Each unique's clock, in record id order: alive, it ends; away, it starts at this look and, once the option's hours old, the unique comes
    /// back (<see cref="Return"/>). After the look's refresh of the unique states.
    /// </summary>
    internal void Step(World world)
    {
        _awaited.Clear();
        double hours = world.BossRespawnHours;
        if (hours <= 0) return;

        List<string>? due = null;
        foreach (var (recordId, e) in world.Uniques.All)
        {
            if (!Away(world, recordId, e)) continue;

            _awaited.Add(recordId);
            if (world.GameHours - e.AwaySince >= hours) (due ??= []).Add(recordId);
        }

        foreach (string recordId in due ?? []) Return(world, recordId);
    }

    /// <summary>
    /// Whether a unique is away and timed, keeping its clock: an alive one's ends, an away one's starts when it has none
    /// (<see cref="Stamp"/>).
    /// </summary>
    bool Away(World world, string recordId, UniqueEntry e)
    {
        if (!e.Away)
        {
            e.AwaySince = -1;
            e.PlayersOwn = false;
            return false;
        }

        if (e.AwaySince < 0) Stamp(world, e);

        return !e.PlayersOwn && !world.Uniques.IsSeededPrisoner(recordId) && Returns(recordId);
    }

    /// <summary>
    /// Starts an away unique's clock at this hour, noting whether its body in the world is a human player's character (one out of the world is
    /// an NPC's: a player's squads are not kept there by the population).
    /// </summary>
    void Stamp(World world, UniqueEntry e)
    {
        var table = world.Characters;
        var body = !e.Handle.IsNone && table.TryResolveNext(e.Handle, out int slot) ? table.Cold(slot) : null;

        e.AwaySince = world.GameHours;
        e.PlayersOwn = body is not null && (body.IsPlayer || body.Faction >= 0 && data.IsPlayerFaction(world, body.Faction));
    }

    /// <summary>
    /// Whether a record is a unique the boss respawn brings back: a CHARACTER (not an animal) whose <c>unique replacement spawn</c> is not
    /// itself (the base game's Protector Of The Flame, which the squad factory copies already).
    /// </summary>
    bool Returns(string recordId)
    {
        if (_returns.TryGetValue(recordId, out bool known)) return known;

        bool returns = data.Db.Find(recordId) is { Type: FcsRecordType.Character } record && !NamesItself(record);
        _returns[recordId] = returns;
        return returns;
    }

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
    /// Whether a squad template names a unique that is away and timed: its wiped town squad is kept to be made afresh
    /// (<see cref="PopulationSystem.KeptWiped(Platoon)"/>).
    /// </summary>
    internal bool Awaits(string templateId)
    {
        if (_awaited.Count == 0) return false;

        foreach (var post in PostsOf(templateId))
            if (_awaited.Contains(post.Record)) return true;

        return false;
    }

    /// <summary>
    /// The role a squad template makes unique <paramref name="recordId"/> in; null: it does not name it.
    /// </summary>
    SquadRole? RoleIn(string templateId, string recordId)
    {
        foreach (var post in PostsOf(templateId))
            if (post.Record == recordId) return post.Role;

        return null;
    }

    /// <summary>
    /// Where a squad template's returning uniques stand: its <c>leader</c> as the leader, its <c>choosefrom</c> as the leader when it names none,
    /// else as squad members, its <c>squad</c> and <c>squad2</c>, each record once, in that order. The same walk of the template as
    /// <see cref="ShopVendorRespawn"/>'s vendor posts, which keeps the traders instead.
    /// </summary>
    IReadOnlyList<UniquePost> PostsOf(string templateId)
    {
        if (_posts.TryGetValue(templateId, out var known)) return known;

        var posts = new List<UniquePost>();
        if (data.Db.Find(templateId) is { } record && SquadFactory.IsTemplate(record))
        {
            var template = SquadTemplate.From(record);
            if (template.Leader is { } leader) AddPost(posts, leader.Id, SquadRole.Leader);

            var chosen = template.Leader is null ? SquadRole.Leader : SquadRole.Squad1;
            foreach (var entry in template.ChooseFrom) AddPost(posts, entry.Id, chosen);
            foreach (var entry in template.Squad) AddPost(posts, entry.Id, SquadRole.Squad1);
            foreach (var entry in template.Squad2) AddPost(posts, entry.Id, SquadRole.Squad2);
        }

        _posts[templateId] = posts;
        return posts;
    }

    /// <summary>
    /// Adds the post of CHARACTER <paramref name="recordId"/> in <paramref name="role"/> when it is a returning unique not listed yet.
    /// </summary>
    void AddPost(List<UniquePost> posts, string recordId, SquadRole role)
    {
        if (!UniqueCharacters.IsUnique(data.Db.Find(recordId)) || !Returns(recordId)) return;
        if (posts.Exists(p => p.Record == recordId)) return;

        posts.Add(new UniquePost(recordId, role));
    }

    #endregion

    #region Return

    /// <summary>
    /// A due unique comes back: made in its home squad in the world (<see cref="HomeInWorld"/>); else it waits while a home squad is out of the
    /// world (<see cref="HomeOutOfWorld"/>); else, with no home left, its entry is erased for the next squad that names it. Its old body is
    /// retired either way (<see cref="Retire"/>).
    /// </summary>
    void Return(World world, string recordId)
    {
        if (HomeInWorld(world, recordId) is { } home)
        {
            MakeAt(world, recordId, home.Squad, home.Role);
            return;
        }

        if (HomeOutOfWorld(world, recordId)) return;

        Retire(world, recordId);
        world.Uniques.Return(recordId);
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

        var id = population.SpawnResident(world, squad, recordId, role);
        if (role == SquadRole.Leader) squad.Leader = id;
    }

    /// <summary>
    /// The first squad in the world that is a home of the unique: a town's own NPC squad (<see cref="IsHome"/>) of a template that names it, with
    /// the role it has there; null: none.
    /// </summary>
    (Squad Squad, SquadRole Role)? HomeInWorld(World world, string recordId)
    {
        foreach (var squad in world.Squads.All)
        {
            if (!IsHome(world, squad) || RoleIn(squad.TemplateId, recordId) is not { } role) continue;

            return (squad, role);
        }

        return null;
    }

    /// <summary>
    /// Whether a squad in the world is a town's own NPC squad: of a town, not the dead squad, of a faction no player plays, and with no platoon
    /// or a town's own (<see cref="HomePlatoon"/>).
    /// </summary>
    bool IsHome(World world, Squad squad)
    {
        if (squad is not { Town: >= 0, Dead: false, Faction: >= 0 } || data.IsPlayerFaction(world, squad.Faction)) return false;

        return world.Platoons.Find(squad.PlatoonId) is not { } p || HomePlatoon(world, p);
    }

    /// <summary>
    /// Whether a platoon out of the world is a home of the unique: a town's own NPC platoon (<see cref="HomePlatoon"/>) of a template that names
    /// it. The unique waits for it to come in.
    /// </summary>
    bool HomeOutOfWorld(World world, string recordId)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.State != PlatoonState.Loaded && HomePlatoon(world, p) && RoleIn(p.TemplateId, recordId) is not null) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a platoon is a town's own NPC platoon a unique can come back to: pinned to a town, not declared dead, not a campaign's, a mod's
    /// guest or one split off another (a captive's own shares its squad's template), and of a faction no player plays.
    /// </summary>
    bool HomePlatoon(World world, Platoon p)
    {
        if (p is not { Origin: >= 0, Pinned: true, Dead: false, Guest: false, Campaign: null, Faction: >= 0 }) return false;

        return !PopulationSystem.SplitOff(p) && !data.IsPlayerFaction(world, p.Faction);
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
