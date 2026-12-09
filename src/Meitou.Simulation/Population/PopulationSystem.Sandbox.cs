using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;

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

        // An animal (ANIMAL_CHARACTER) has its species' shared look (nothing rolled); it is an adult (age 1).
        bool animal = _data.Db.Find(recordId) is { Type: Meitou.Data.Fcs.FcsRecordType.AnimalCharacter };
        CharacterAppearance? look = SandboxLook(world.Seed, recordId, player, variant, chosen, race);
        var member = new MemberPlan(recordId, SquadRole.Leader, 0, default, animal, 1);
        var template = new SquadTemplate { Id = "sandbox " + recordId, Name = _data.Db.Find(recordId)?.Name ?? recordId };
        var plan = new SquadPlan(template, [member], [], []);
        var built = new BuiltSquad(plan, at, chosen, [new BuiltMember(member, look)]);
        bool playerSquad = player && variant == 0 && faction is null;
        using var setup = world.BeginCharacterSetup();
        var squad = SpawnSquad(world, built, null, 100, playerSquad, idle: true, yaw: yaw);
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
    /// player's active squad, or a new blank squad when none exists or it is full, as a player character so it has a portrait and can be selected and
    /// ordered; <see cref="DebugSpawn.HostileFaction">hostile</see>: the first faction hostile to the player's, whatever the record lists; else a
    /// faction id or name), else in the faction its record lists (the first hostile one for a record that lists none).
    /// </summary>
    void SpawnDebug(World world, DebugSpawn spawn)
    {
        int variant = ++_debugSpawns;
        int faction = DebugSpawnFaction(world, spawn);
        if (faction >= 0 && faction == _data.PlayerFaction)
        {
            SpawnPlayerDebug(world, spawn, variant);
            return;
        }

        SpawnSandbox(world, spawn.Record, spawn.At, player: false, variant: variant, faction: faction >= 0 ? faction : null, race: spawn.Race,
            aggro: spawn.Aggro);
    }

    /// <summary>
    /// The faction index a <see cref="DebugSpawn"/> spawns into, or -1 for <see cref="SandboxFaction"/>'s first hostile faction.
    /// </summary>
    int DebugSpawnFaction(World world, DebugSpawn spawn)
    {
        if (spawn.Faction is { Length: > 0 } name)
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

        return _data.Db.Find(spawn.Record)
            ?.GetReferences("faction")
            .Select(f => _data.FactionIndex(f.TargetStringId))
            .FirstOrDefault(i => i >= 0) ?? -1;
    }

    /// <summary>
    /// A <see cref="DebugSpawn"/> in the player's faction: joins the active led squad (or a new blank squad when none exists or it is full) as a
    /// player character with its own rolled look.
    /// </summary>
    void SpawnPlayerDebug(World world, DebugSpawn spawn, int variant)
    {
        if (_data.PlayerFaction < 0) throw new InvalidOperationException("the game data has no player faction (Nameless)");

        if (!world.Player.Exists)
        {
            world.Player.Faction = _data.PlayerFaction;
            world.Player.KnownFactions = _data.KnownAtNewGame();
            world.Player.Selection.Clear();
        }

        var squad = PlayerSpawnSquad(world, spawn.At);
        bool animal = _data.Db.Find(spawn.Record) is { Type: FcsRecordType.AnimalCharacter };
        var look = SandboxLook(world.Seed, spawn.Record, player: true, variant, world.Player.Faction, spawn.Race);
        var role = squad.Leader.IsNone ? SquadRole.Leader : SquadRole.Squad1;
        var next = world.Characters.PeekNextId();
        var member = new MemberPlan(spawn.Record, role, next.Slot, default, animal, 1);
        var template = _data.Db.Find(squad.TemplateId) is { Type: FcsRecordType.SquadTemplate } t
            ? SquadTemplate.From(t)
            : new SquadTemplate { Id = squad.TemplateId, Name = squad.Name };
        var plan = new SquadPlan(template, [member], [], []);
        var built = new BuiltSquad(plan, spawn.At, world.Player.Faction, [new BuiltMember(member, look)]);
        using var setup = world.BeginCharacterSetup();
        var id = SpawnMember(world, built, squad, built.Members[0], !squad.Leader.IsNone, player: true, idle: true, yaw: 0, site: null);
        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;
        setup.Complete();
    }

    /// <summary>
    /// The led player squad a <see cref="DebugSpawn"/> joins: the active one (else the first led one), or a new blank squad when none exists or it
    /// already holds <c>max squad size</c> members.
    /// </summary>
    Squad PlayerSpawnSquad(World world, Vector2 at)
    {
        var current = world.Squads.Find(world.Player.Squad);
        var active = current is { Independent: false, Dead: false, PlatoonId: < 0 } && current.Faction == world.Player.Faction
            ? current
            : SquadManagement.LedSquads(world).FirstOrDefault();
        if (active is not null && active.Members.Count < _data.Bodies.MaxSquadSize)
        {
            if (active != current) world.Player.Squad = active.Id;
            return active;
        }

        string faction = _data.PlayerFaction < _data.Factions.Count && _data.FactionRecord(_data.PlayerFaction).Name is { Length: > 0 } name
            ? name
            : "Nameless";
        var spot = new Vector3(at.X, world.Walkability.GroundHeight(at.X, at.Y), at.Y);
        var created = SquadManagement.NewSquad(world, _data.Db, spot, faction);
        if (active is null) world.Player.Squad = created.Id;
        return created;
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
        World world, string recordId, Vector2 at, IReadOnlyList<Vector2> offsets, float yaw, int firstVariant, int? faction)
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
            yaw: yaw);
        setup.Complete();
        return squad.Members;
    }
}
