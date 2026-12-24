using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// The population's debug spawns (the F10 menu).
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// Characters the F10 debug menu has spawned (<see cref="DebugSpawn"/>): each one's look variant.
    /// </summary>
    int _debugSpawns;

    /// <summary>
    /// The look <see cref="SpawnSandbox"/> gives a character (the same arguments, <paramref name="faction"/> the one it ends up with): the duel picks
    /// variants that wear a helmet.
    /// </summary>
    public CharacterAppearance? SandboxLook(ulong seed, string recordId, bool player, int variant, int faction, string? race = null)
    {
        ulong key = Rng.Mix(SeedSalts.PlayerStart ^ Rng.StableHash(recordId) ^ (player ? 1UL : 2UL) ^ ((ulong)variant << 8));
        return _data.Appearances?.Create(recordId, _data.FactionRecord(faction).Id,
            (int)(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.PlayerLook) & 0x7FFFFFFF), null, race);
    }

    /// <summary>
    /// The animation sandbox's spawn (the game host's <c>--sandbox</c>): one character made from <paramref name="recordId"/> at a place, alone in a
    /// squad of its own, standing idle. <paramref name="player"/> makes it one of the player's (the first call also sets the player faction and the
    /// factions it knows, as <see cref="StartPlayer"/> does); otherwise it belongs to the first faction that is hostile to the player's. A
    /// <paramref name="variant"/> above 0 is a bystander with a look of its own: of the faction <paramref name="player"/> picks, in a squad of its
    /// own that is not the player's. <paramref name="faction"/> (a position in the factions) overrides both choices: the game's <c>--duel</c> makes
    /// two NPCs of one faction. <paramref name="race"/> (a RACE id) forces the look's race (the control channel's <c>spawn-at --race</c>).
    /// <paramref name="aggro"/> marks the squad as a debug spawn that must aggro (<see cref="Squad.DebugAggro"/>).
    /// Before the first tick or in the serial Inputs phase; only the sandbox, the game's <c>--crowd</c> test, its <c>--duel</c> and the F10 debug
    /// menu call it.
    /// </summary>
    public CharacterId SpawnSandbox(World world, string recordId, Vector2 at, bool player, float yaw = 0, int variant = 0, int? faction = null,
        string? race = null, bool aggro = false)
    {
        int chosen = SandboxFaction(player, faction);

        // An animal (ANIMAL_CHARACTER) rolls its race per seed and shares one look per record, race and bag; it is an adult (age 1).
        bool animal = _data.Db.Find(recordId) is { Type: Meitou.Data.Fcs.FcsRecordType.AnimalCharacter };
        CharacterAppearance? look = SandboxLook(world.Seed, recordId, player, variant, chosen, race);
        var member = new MemberPlan(recordId, SquadRole.Leader, 0, default, animal, 1);
        var template = new SquadTemplate { Id = "sandbox " + recordId, Name = _data.Db.Find(recordId)?.Name ?? recordId };
        var plan = new SquadPlan(template, [member], [], []);
        var built = new BuiltSquad(plan, at, chosen, [new BuiltMember(member, look)]);
        bool playerSquad = player && variant == 0 && faction is null;
        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, built, null, 100, playerSquad, idle: true, yaw: yaw,
            spawnKind: playerSquad ? CharacterSpawnKind.Player : CharacterSpawnKind.Debug);
        squad.DebugAggro = aggro;
        var id = squad.Leader;
        if (playerSquad)
        {
            world.Player.Faction = _data.PlayerFaction;
            world.Player.KnownFactions = _data.KnownAtNewGame();
            world.Player.Squad = squad.Id;
            world.Player.Selection.Clear();
        }

        setup.Complete();
        return id;
    }

    /// <summary>
    /// A <see cref="DebugSpawn"/>: in <see cref="DebugSpawn.Faction"/> when it names one ("player", the player faction's id or name: into the
    /// player's active squad, else a led squad with room, else a new blank squad, as a player character so it has a portrait and can be selected and
    /// ordered; <see cref="DebugSpawn.HostileFaction">hostile</see>: the first faction hostile to the player's, whatever the record lists; else a
    /// faction id or name), else in the faction its record lists (the first hostile one for a record that lists none).
    /// </summary>
    void SpawnDebug(World world, DebugSpawn spawn)
    {
        int variant = ++_debugSpawns;
        int faction = DebugSpawnFaction(world, spawn.Faction, spawn.Record);
        if (faction >= 0 && faction == _data.PlayerFaction)
        {
            SpawnPlayerDebug(world, spawn.Record, spawn.At, spawn.Race, variant, SpawnSeat(world, spawn, spawn.Faction));
            return;
        }

        SpawnSandbox(world, spawn.Record, spawn.At, player: false, variant: variant, faction: faction >= 0 ? faction : null, race: spawn.Race,
            aggro: spawn.Aggro);
    }

    /// <summary>
    /// The faction index a debug spawn of <paramref name="record"/> goes into (<paramref name="faction"/> as <see cref="DebugSpawn.Faction"/> reads,
    /// else the record's own), or -1 for <see cref="SandboxFaction"/>'s first hostile faction.
    /// </summary>
    int DebugSpawnFaction(World world, string? faction, string record)
    {
        if (faction is { Length: > 0 } name)
        {
            if (name.Equals("player", StringComparison.OrdinalIgnoreCase)) return _data.PlayerFaction;
            if (name.Equals(DebugSpawn.HostileFaction, StringComparison.OrdinalIgnoreCase)) return -1;

            if (world.Player.Exists && world.Player.FactionName is { Length: > 0 } playerName
                && name.Equals(playerName, StringComparison.OrdinalIgnoreCase))
            {
                return world.Player.Faction;
            }

            int named = FactionNamed(name);
            if (named >= 0) return named;
        }

        // A record that lists no known faction gets -1, not the int default 0 (the first faction).
        return _data.Db.Find(record)
            ?.GetReferences("faction")
            .Select(f => _data.FactionIndex(f.TargetStringId))
            .Where(i => i >= 0)
            .Select(i => (int?)i)
            .FirstOrDefault() ?? -1;
    }

    /// <summary>
    /// A debug spawn of <paramref name="record"/> in the player's faction at <paramref name="at"/> (of the RACE <paramref name="race"/> when given):
    /// joins the active led squad (else a led squad with room, else a new blank squad) as a player character with its own rolled look.
    /// </summary>
    void SpawnPlayerDebug(World world, string record, Vector2 at, string? race, int variant, PlayerSeat seat)
    {
        bool host = seat == world.Player.Seat;
        if (host) EnsurePlayerExists(world);

        // A clan has no faction record of the game data: its look is rolled as the player faction's.
        var look = SandboxLook(world.Seed, record, player: true, variant, host ? world.Player.Faction : _data.PlayerFaction, race);
        AddPlayerDebugMember(world, record, at, look, seat);
    }

    /// <summary>
    /// The seat whose faction a debug spawn in the player's faction joins: the giving seat's when the spawn names <c>player</c> (a server admin's
    /// own clan, a joined player's for RCON), else the first seat's (a faction named by id or name, or the record's own).
    /// </summary>
    static PlayerSeat SpawnSeat(World world, SimCommand spawn, string? faction)
    {
        bool own = string.Equals(faction, "player", StringComparison.OrdinalIgnoreCase);
        return own && world.Players.SeatOf(spawn) is { Faction.Exists: true } seat ? seat : world.Player.Seat;
    }

    /// <summary>
    /// Ensures the player faction is initialised before adding a debug member to a player squad.
    /// </summary>
    void EnsurePlayerExists(World world)
    {
        if (_data.PlayerFaction < 0) throw new InvalidOperationException("the game data has no player faction (Nameless)");
        if (world.Player.Exists) return;

        world.Player.Faction = _data.PlayerFaction;
        world.Player.KnownFactions = _data.KnownAtNewGame();
        world.Player.Selection.Clear();
    }

    /// <summary>
    /// Adds one debug-spawned <paramref name="record"/> with <paramref name="look"/> at <paramref name="at"/> to <paramref name="seat"/>'s active
    /// led squad (else a led squad of its faction with room, else a new blank squad), in the seat's faction.
    /// </summary>
    void AddPlayerDebugMember(World world, string record, Vector2 at, CharacterAppearance? look, PlayerSeat seat)
    {
        var squad = PlayerSpawnSquad(world, at, seat);
        bool animal = _data.Db.Find(record) is { Type: FcsRecordType.AnimalCharacter };
        var role = squad.Leader.IsNone ? SquadRole.Leader : SquadRole.Squad1;
        var next = world.Characters.PeekNextId();
        var member = new MemberPlan(record, role, next.Slot, default, animal, 1);
        var template = _data.Db.Find(squad.TemplateId) is { Type: FcsRecordType.SquadTemplate } t
            ? SquadTemplate.From(t)
            : new SquadTemplate { Id = squad.TemplateId, Name = squad.Name };
        var plan = new SquadPlan(template, [member], [], []);
        var built = new BuiltSquad(plan, at, seat.Faction.Index, [new BuiltMember(member, look)]);
        using var setup = world.BeginCharacterSetup();
        var id = SpawnMember(world, built, squad, built.Members[0], !squad.Leader.IsNone, player: true, idle: true, yaw: 0, site: null);
        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;
        NotifyCharacterSpawned(world, id, squad, CharacterSpawnKind.Debug, isRespawn: false);
        setup.Complete();
    }

    /// <summary>
    /// The led player squad a debug spawn joins: the active one while it has room (fewer than <c>max squad size</c> members), else the first led one
    /// with room, else a new blank squad. The active squad is only changed when it is not a led player squad.
    /// </summary>
    Squad PlayerSpawnSquad(World world, Vector2 at, PlayerSeat seat)
    {
        var current = world.Squads.Find(seat.Squad);
        bool led = current is { Independent: false, Dead: false, PlatoonId: < 0 } && current.Faction == seat.Faction.Index;
        int maxSize = SquadManagement.SquadSizeCap(world, _data.Bodies.MaxSquadSize);
        var room = led && current!.Members.Count < maxSize
            ? current
            : SquadManagement.LedSquads(world, seat.Faction).FirstOrDefault(s => s.Members.Count < maxSize);
        var squad = room ?? NewPlayerSpawnSquad(world, at, seat);
        if (!led) seat.Squad = squad.Id;

        return squad;
    }

    /// <summary>
    /// A new blank squad of <paramref name="seat"/>'s faction at <paramref name="at"/>, named for it (the first seat's: for the player faction).
    /// </summary>
    Squad NewPlayerSpawnSquad(World world, Vector2 at, PlayerSeat seat)
    {
        string faction = seat != world.Player.Seat ? SquadManagement.FactionName(seat.Faction, _data)
            : _data.PlayerFaction < _data.Factions.Count && _data.FactionRecord(_data.PlayerFaction).Name is { Length: > 0 } name ? name
            : "Nameless";
        var spot = new Vector3(at.X, world.Walkability.GroundHeight(at.X, at.Y), at.Y);
        return SquadManagement.NewSquad(world, seat.Faction, _data.Db, spot, faction);
    }

    /// <summary>
    /// The position of the faction with this record id or name (any case), or -1.
    /// </summary>
    public int FactionNamed(string name)
    {
        int byId = _data.FactionIndex(name);
        if (byId >= 0) return byId;

        for (int i = 0; i < _data.Factions.Count; i++)
        {
            if (_data.FactionRecord(i).Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                || _data.FactionRecord(i).BaseName.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// <see cref="SpawnSandbox"/>'s faction: <paramref name="faction"/>, else the player's, else (an NPC) the first faction hostile to the player's.
    /// </summary>
    int SandboxFaction(bool player, int? faction)
    {
        if (_data.PlayerFaction < 0) throw new InvalidOperationException("the game data has no player faction (Nameless)");

        int chosen = faction ?? _data.PlayerFaction;
        if (!player && faction is null)
        {
            for (int f = 0; f < _data.Factions.Count; f++)
            {
                if (f != _data.PlayerFaction && _data.Relations.Get(f, _data.PlayerFaction) <= FactionRelations.HostileThreshold)
                {
                    chosen = f;
                    break;
                }
            }

            if (chosen == _data.PlayerFaction) chosen = _data.Factions.Select((f, i) => (f, i)).FirstOrDefault(p => p.i != _data.PlayerFaction).i;
        }

        return chosen;
    }

    /// <summary>
    /// The game's <c>--battle</c> side: one NPC squad of characters made from <paramref name="recordId"/>, one at <paramref name="at"/> plus each of
    /// <paramref name="offsets"/> (the first leads), standing idle facing <paramref name="yaw"/>; member i has the look <see cref="SpawnSandbox"/>
    /// gives <paramref name="firstVariant"/> + i, the faction as it picks one for an NPC. Before the first tick. Returns the members in order.
    /// </summary>
    public IReadOnlyList<CharacterId> SpawnSandboxSquad(
        World world, string recordId, Vector2 at, IReadOnlyList<Vector2> offsets, float yaw, int firstVariant, int? faction) =>
        SandboxSquad(world, recordId, at, offsets, yaw, firstVariant, faction).Members;

    /// <summary>
    /// <see cref="SpawnSandboxSquad"/>'s squad.
    /// </summary>
    Squad SandboxSquad(World world, string recordId, Vector2 at, IReadOnlyList<Vector2> offsets, float yaw, int firstVariant, int? faction)
    {
        int chosen = SandboxFaction(false, faction);
        bool animal = _data.Db.Find(recordId) is { Type: Meitou.Data.Fcs.FcsRecordType.AnimalCharacter };
        var members = new MemberPlan[offsets.Count];
        var built = new BuiltMember[offsets.Count];
        for (int i = 0; i < offsets.Count; i++)
        {
            members[i] = new MemberPlan(recordId, i == 0 ? SquadRole.Leader : SquadRole.Squad1, i, offsets[i], animal, 1);
            built[i] = new BuiltMember(members[i], SandboxLook(world.Seed, recordId, false, firstVariant + i, chosen));
        }

        var template = new SquadTemplate { Id = "sandbox " + recordId, Name = _data.Db.Find(recordId)?.Name ?? recordId };
        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, new BuiltSquad(new SquadPlan(template, members, [], []), at, chosen, [.. built]), null, 100, idle: true,
            yaw: yaw, spawnKind: CharacterSpawnKind.Debug);
        setup.Complete();
        return squad;
    }

    /// <summary>
    /// The room between the squads of one <see cref="DebugSpawnSquad"/> of a squad template, in metres (engine choice).
    /// </summary>
    const float DebugSquadSpacing = 30;

    /// <summary>
    /// A <see cref="DebugSpawnSquad"/>: <see cref="DebugSpawnSquad.Count"/> (cut to 1 to <see cref="DebugSpawnSquad.MaxCount"/>) squads of a squad
    /// template, or one squad of that many characters; nothing for a record of another type.
    /// </summary>
    void SpawnDebugSquad(World world, DebugSpawnSquad spawn)
    {
        var record = _data.Db.Find(spawn.Record);
        int count = Math.Clamp(spawn.Count, 1, DebugSpawnSquad.MaxCount);
        int faction = DebugSpawnFaction(world, spawn.Faction, spawn.Record);
        if (SquadFactory.IsTemplate(record)) SpawnDebugTemplates(world, spawn, SquadTemplate.From(record!), faction, count);
        else if (record is { Type: FcsRecordType.Character or FcsRecordType.AnimalCharacter }) SpawnDebugGroup(world, spawn, faction, count);
    }

    /// <summary>
    /// <paramref name="count"/> squads of <paramref name="template"/> in <paramref name="faction"/> (-1: <see cref="SandboxFaction"/>'s first hostile
    /// one), each planned as the population plans it (a template gated by a world state that does not hold plans nobody) on a grid round the spot;
    /// in the player's faction their members join the player's squads one by one.
    /// </summary>
    void SpawnDebugTemplates(World world, DebugSpawnSquad spawn, SquadTemplate template, int faction, int count)
    {
        var seat = SpawnSeat(world, spawn, spawn.Faction);
        for (int k = 0; k < count; k++)
        {
            var at = spawn.At + SquadFactory.Offset(k, DebugSquadSpacing);
            ulong key = Rng.Mix(SeedSalts.DebugSquad ^ (ulong)++_debugSpawns);
            if (faction >= 0 && faction == _data.PlayerFaction) SpawnDebugTemplateForPlayer(world, template, key, at, seat);
            else SpawnDebugTemplate(world, template, faction >= 0 ? faction : SandboxFaction(false, null), key, at, spawn.Aggro);
        }
    }

    /// <summary>
    /// One NPC squad of <paramref name="template"/> at <paramref name="at"/> in <paramref name="faction"/>, which wins over the template's own, run by
    /// its template's AI.
    /// </summary>
    void SpawnDebugTemplate(World world, SquadTemplate template, int faction, ulong key, Vector2 at, bool aggro)
    {
        var customizers = CustomizersOf(world);
        var built = BuildOne(template, faction, _data.FactionRecord(faction), key, world.Seed, at, customizers: customizers, tick: world.Tick);
        if (built is null) return;

        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, built with { Faction = faction }, null, 100, spawnKind: CharacterSpawnKind.Debug);
        squad.DebugAggro = aggro;
        setup.Complete();
    }

    /// <summary>
    /// The members <paramref name="template"/> plans, built with the template's own faction and race overrides (<see cref="BuildOne"/>), each made a
    /// player character at its planned spot (<see cref="AddPlayerDebugMember"/>).
    /// </summary>
    void SpawnDebugTemplateForPlayer(World world, SquadTemplate template, ulong key, Vector2 at, PlayerSeat seat)
    {
        if (seat == world.Player.Seat) EnsurePlayerExists(world);
        var faction = _data.FactionRecord(_data.PlayerFaction);
        var built = BuildOne(template, _data.PlayerFaction, faction, key, world.Seed, at, customizers: CustomizersOf(world), tick: world.Tick);
        if (built is null) return;

        foreach (var member in built.Members)
            AddPlayerDebugMember(world, member.Plan.RecordId, at + member.Plan.Offset, member.Appearance, seat);
    }

    /// <summary>
    /// One squad of <paramref name="count"/> characters of the spawn's record in <paramref name="faction"/> (-1: the first hostile one), each with a
    /// look of its own, roaming as a wild patrol (<see cref="Squad.DebugPatrol"/>); in the player's faction each joins the player's squads.
    /// </summary>
    void SpawnDebugGroup(World world, DebugSpawnSquad spawn, int faction, int count)
    {
        var offsets = Enumerable.Range(0, count)
            .Select(i => SquadFactory.Offset(i))
            .ToArray();
        if (faction >= 0 && faction == _data.PlayerFaction)
        {
            var seat = SpawnSeat(world, spawn, spawn.Faction);
            foreach (var offset in offsets) SpawnPlayerDebug(world, spawn.Record, spawn.At + offset, null, ++_debugSpawns, seat);
            return;
        }

        var squad = SandboxSquad(world, spawn.Record, spawn.At, offsets, 0, _debugSpawns + 1, faction >= 0 ? faction : null);
        _debugSpawns += count;
        squad.DebugAggro = spawn.Aggro;
        squad.DebugPatrol = true;
    }

    #region Reset Population

    /// <summary>
    /// A <see cref="DebugResetPopulation"/> came in with this tick's commands: characters can only be removed in the slow phase.
    /// </summary>
    bool _resetAsked;

    /// <summary>
    /// The level editor's Reset Population as the original does it (docs/game/level-editor.md "Reset Population"): every squad of every faction is
    /// gone, those out of the world and the player's among them. The towns keep their pools and <c>started</c> flags, so a town made once stays
    /// empty; the wild sites are laid out afresh, so the wild fills again.
    /// </summary>
    void ResetPopulation(World world)
    {
        foreach (var platoon in world.Platoons.All.ToList()) RemovePlatoonForGood(world, platoon);
        foreach (var squad in world.Squads.All.ToList()) RemoveSquadForGood(world, squad);
        RemoveEverybody(world);

        ForgetSavedPlatoons(world);
        ForgetTownSquads();
        ForgetWildSquads();
        foreach (var seat in world.Players.Seats)
        {
            seat.Selection.Clear();
            seat.Squad = -1;
        }
    }

    /// <summary>
    /// A platoon gone with its characters, wherever they are kept; its uniques are free again.
    /// </summary>
    void RemovePlatoonForGood(World world, Platoon platoon)
    {
        ReleaseUniques(world, platoon);
        world.Platoons.Remove(platoon.Id, PlatoonGone.Despawned);
    }

    /// <summary>
    /// A squad in the world gone with its members.
    /// </summary>
    void RemoveSquadForGood(World world, Squad squad)
    {
        ReleaseUniques(world, squad);
        foreach (var member in squad.Members.ToList()) RemoveMember(world, member);
        world.Squads.Remove(squad.Id);
        ForgetSquad(squad.Id);
    }

    /// <summary>
    /// The characters no squad listed (bodies split off, ones without a squad).
    /// </summary>
    static void RemoveEverybody(World world)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.Next.Length; slot++)
        {
            if (table.Next[slot].Alive && table.Cold(slot) is { } cold) RemoveMember(world, cold.Id);
        }
    }

    /// <summary>
    /// The loaded save's platoons are written no more.
    /// </summary>
    static void ForgetSavedPlatoons(World world)
    {
        foreach (var saved in world.Saved?.Platoons ?? [])
        {
            saved.PlatoonId = -1;
            saved.Despawned = true;
            foreach (var member in saved.Members) member.Gone = true;
        }
    }

    /// <summary>
    /// The towns' squads forgotten: a loaded town stays loaded with nobody in it, one being built is built again.
    /// </summary>
    void ForgetTownSquads()
    {
        foreach (var state in _states)
        {
            if (state.Status == SiteStatus.Loading) Reset(state);
            else state.Squads.Clear();
        }
    }

    /// <summary>
    /// The wild sites back to unloaded, with nobody kept for them: the active ones make their squads again at the next look.
    /// </summary>
    void ForgetWildSquads()
    {
        foreach (int site in _wildLoaded) Reset(_wildStates[site]);
        _wildLoaded.Clear();
        _keptWild.Clear();
        _nestSquads.Clear();
        _nestSites.Clear();
    }

    #endregion

    #region Town Placement

    /// <summary>
    /// The level editor placed town <paramref name="site"/> or stood it elsewhere (<see cref="TownEdits.PutTown"/>). One that comes into a loaded zone
    /// stands there with nobody made for it until that zone loads again, as in the original, where only the zone populate makes residents.
    /// </summary>
    internal void TownPut(World world, int site)
    {
        while (_states.Length < _data.Sites.Count) _states = [.. _states, new SiteState()];
        if (_townPools.Length > 0) Array.Resize(ref _townPools, _data.Sites.Count);
        while (_townArtifacts?.Length < _data.Sites.Count) _townArtifacts = [.. _townArtifacts, []];
        TownsMoved(site);

        var state = _states[site];
        if (state.Status != SiteStatus.Unloaded || !_active.Contains(_data.Sites[site].Zone)) return;

        state.Status = SiteStatus.Loaded;
        world.Fixtures.RegisterSite(world, _data, site);
        world.ItemSlots.RegisterSite(world, _data, site);
    }

    /// <summary>
    /// The towns' places changed, <paramref name="site"/>'s among them: what is kept of them follows.
    /// </summary>
    internal void TownsMoved(int site)
    {
        _centres.Clear();
        _centres.UnionWith(_data.Sites.Select(s => s.Zone));
        _overrides.Changed(site);
    }

    #endregion
}
