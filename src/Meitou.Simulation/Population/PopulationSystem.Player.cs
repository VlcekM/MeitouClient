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
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// The population's player squads: the squad a new game starts with.
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// The squad a new game starts with when its start-off makes nobody: the SQUAD_TEMPLATE "startoff- Wanderer squad", whose id is a constant of
    /// the executable.
    /// </summary>
    public const string WandererSquadId = "45550-gamedata.base";

    /// <summary>
    /// Where a new game of <paramref name="start"/> with <paramref name="seed"/> stands its squad (docs/game/ui-screens.md "New game"):
    /// <see cref="NewGameStart.ForceStartPos"/>'s place, else a placement drawn among the start's towns, else among the fallback towns, else (-43500,
    /// -6625); <c>Town</c> is the drawn placement. <c>Missing</c>: the start lists towns and none of them is placed. The host loads the world round
    /// it before <see cref="StartPlayer"/>, which draws the same.
    /// </summary>
    public static (Vector2 Centre, TownSite? Town, bool Missing) StartPlace(PopulationData data, ulong seed, NewGameStart start)
    {
        if (start.ForceStartPos) return (start.StartPosition, null, false);

        var candidates = data.Sites.Where(site => start.Towns.Any(t => t.Id == site.Town.Id)).ToList();
        bool missing = candidates.Count == 0 && start.Towns.Count > 0;
        if (candidates.Count == 0 && data.PlayerFaction >= 0)
        {
            // The fallback reads the relations the start makes, from a table of its own: only StartPlayer changes the world's.
            var relations = FactionRelations.Build(data.Factions);
            relations.PlayerFaction = data.PlayerFaction;
            ApplyStartRelations(relations, start);
            candidates = [.. data.Sites.Where(site => site.Town.Type is TownType.Town or TownType.Village && site.Index < data.SiteFactions.Count
                && data.FactionOfSite(site.Index) is var f and >= 0 && !data.FactionRecord(f).NotReal
                && data.FactionRecord(f).FundamentalType != FundamentalType.Bandit
                && relations.Get(f, data.PlayerFaction) > FactionRelations.HostileThreshold)];
        }

        if (candidates.Count == 0) return (new Vector2(-43500, -6625), null, missing);

        ulong key = Rng.Mix(SeedSalts.PlayerStart ^ Rng.StableHash(start.Id));
        var town = candidates[(int)(Rng.Hash(seed, key, RngPurpose.Spawn, SeedSalts.PlayerStartTown) % (ulong)candidates.Count)];
        return (new Vector2(town.Position.X, town.Position.Z), town, missing);
    }

    /// <summary>
    /// A new game's relations: back to the FACTION records' values, as the original builds every faction anew for a new game; then each entry of the
    /// start-off's <c>faction relations</c> sets that faction's relation with the player to its v0.
    /// </summary>
    static void ApplyStartRelations(FactionRelations relations, NewGameStart start)
    {
        relations.Reset();
        SetStartRelations(relations, start, relations.PlayerFaction);
    }

    /// <summary>
    /// Sets each faction <paramref name="start"/>'s <c>faction relations</c> list names to its v0 towards <paramref name="faction"/>.
    /// </summary>
    static void SetStartRelations(FactionRelations relations, NewGameStart start, int faction)
    {
        foreach (var link in start.FactionRelations)
        {
            int other = relations.IndexOf(link.Id);
            if (other >= 0) relations.Add(other, faction, link.V0 - relations.Get(other, faction));
        }
    }

    /// <summary>
    /// Starts the player (a new game, before the first tick) as docs/game/ui-screens.md "New game" describes: their faction, their money and their
    /// squads, made from the start-off's <c>squad</c> list (the first SQUAD_TEMPLATE, planned by the squad factory, makes the first squad and each
    /// further one a squad of its own, a CHARACTER makes v0 members of the first squad; <see cref="SpawnStartSquads"/>) in the player's faction,
    /// standing idle, the first squad's first member selected, at <see cref="NewGameStart.ForceStartPos"/>'s place or a town drawn from the start's
    /// list (<see cref="StartPlace"/>). The start research is applied (<see cref="Meitou.Data.Gameplay.Construction.ResearchGate.StartResearch"/>)
    /// and the start-off's <c>faction relations</c>, whose factions are known with <see cref="PopulationData.KnownAtNewGame"/>'s; <c>force race</c>
    /// is kept as the races the character creation offers (<see cref="PlayerState.CreationRaces"/>). The characters' items are what the generator
    /// rolls for their look; their inventory is built like everybody's (<see cref="CharacterAssembly"/>). Returns the first squad.
    /// </summary>
    public Squad StartPlayer(World world, NewGameStart start)
    {
        if (_data.PlayerFaction < 0) throw new InvalidOperationException($"the game data has no player faction (FACTION {FactionData.PlayerId})");

        ulong key = Rng.Mix(SeedSalts.PlayerStart ^ Rng.StableHash(start.Id));
        world.Players.StartId = start.Id;
        ApplyStartRelations(_data.Relations, start);
        _data.ClearReplacements();
        var (centre, town, missing) = StartPlace(_data, world.Seed, start);
        if (missing) world.Post(Loc.Tr("Cannot find any towns from the game start town list."));

        var at = StandingPlace(world, centre, key);
        DiscoverBiomeTowns(world, centre, world.Players.Seats[0].Faction);
        using var setup = world.BeginCharacterSetup();
        var squads = SpawnStartSquads(world, start, key, at, town, _data.PlayerFaction);
        NameStartSquads(world, squads, town, _data.PlayerFaction);

        SetStartPlayer(world, start, squads);
        setup.Complete();
        return squads[0];
    }

    /// <summary>
    /// Starts the clan <paramref name="clan"/>, played by <paramref name="seat"/>, from <paramref name="start"/> as <see cref="StartPlayer"/> starts
    /// the player (docs/simulation.md "Players", <b>Engine</b>): its squads at the start's place, its money, known factions and the start's
    /// relations towards it, the start's research, its first squad active on the seat and that squad's first member selected. What is the world's
    /// (the relation table's reset, the replacements) is left as the game has it, and the clan skips the character editor. Returns the first squad.
    /// </summary>
    public Squad StartClan(World world, NewGameStart start, PlayerFaction clan, PlayerSeat seat)
    {
        string clanId = _data.FactionRecord(clan.Index).Id;
        ulong key = Rng.Mix(SeedSalts.PlayerStart ^ Rng.StableHash(start.Id) ^ Rng.StableHash(clanId));   // two clans of one start look apart
        SetStartRelations(_data.Relations, start, clan.Index);
        var (centre, town, _) = StartPlace(_data, world.Seed, start);

        var at = StandingPlace(world, centre, key);
        DiscoverBiomeTowns(world, centre, clan);
        using var setup = world.BeginCharacterSetup();
        var squads = SpawnStartSquads(world, start, key, at, town, clan.Index, later: true);
        NameStartSquads(world, squads, town, clan.Index);
        Clans.NameAfterLeaders(world, squads);

        SetStartFaction(world, start, clan);
        clan.Research.Set(_data.Db, Meitou.Data.Gameplay.Construction.ResearchGate.StartResearch(_data.Db, start));
        SelectStartSquad(seat, squads[0]);
        setup.Complete();
        return squads[0];
    }

    /// <summary>
    /// Spawns a joining cooperative player's own squad(s) in the shared <paramref name="faction"/> mimicking <paramref name="start"/>: placed at the
    /// start's location with a distinct look seed per player, numbered after existing squads and named after their leaders, without resetting the
    /// shared faction's money, research or relations. Returns all spawned squads.
    /// </summary>
    public List<Squad> StartCoopJoiner(World world, NewGameStart start, PlayerFaction faction, PlayerSeat seat)
    {
        string joinerKey = seat.PlayerId ?? seat.Name ?? seat.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ulong key = Rng.Mix(SeedSalts.PlayerStart ^ Rng.StableHash(start.Id) ^ Rng.StableHash(joinerKey));
        var (centre, town, _) = StartPlace(_data, world.Seed, start);

        var at = StandingPlace(world, centre, key);
        DiscoverBiomeTowns(world, centre, faction);
        int baseIndex = SquadManagement.PlayerSquads(world, faction).Select(s => s.Index).DefaultIfEmpty(-1).Max() + 1;
        using var setup = world.BeginCharacterSetup();
        var squads = SpawnStartSquads(world, start, key, at, town, faction.Index, later: true);
        NameStartSquads(world, squads, town, faction.Index, baseIndex);
        Clans.NameAfterLeaders(world, squads);
        SelectStartSquad(seat, squads[0]);
        setup.Complete();
        return squads;
    }

    /// <summary>
    /// Sets the start slaves of <paramref name="squads"/> and names and numbers them from <paramref name="baseIndex"/>: a player squad reads like
    /// its platoon, the faction's name and its number ("Nameless_0", docs/game/ui-screens.md "Squad tabs").
    /// </summary>
    void NameStartSquads(World world, List<Squad> squads, TownSite? town, int faction, int baseIndex = 0)
    {
        string name = _data.FactionRecord(faction).Name is { Length: > 0 } f ? f : "Nameless";
        for (int i = 0; i < squads.Count; i++)
        {
            SetStartSlaves(world, squads[i], town);
            squads[i].Name = $"{name}_{baseIndex + i}";
            squads[i].Index = baseIndex + i;
        }
    }

    /// <summary>
    /// The place a new game's squad stands at: the place itself when walkable, else a walkable spot near it (the original stands the squad at the
    /// place itself).
    /// </summary>
    static Vector2 StandingPlace(World world, Vector2 centre, ulong key) =>
        Movement.CharacterPlacement.WalkableNear(world, centre, key) ?? centre;   // the original stands the squad at the place itself

    /// <summary>
    /// The towns of the biome group the start place is in are known to <paramref name="faction"/>.
    /// </summary>
    internal void DiscoverBiomeTowns(World world, Vector2 centre, PlayerFaction faction)
    {
        if (_data.BiomeGroupAt(centre) is not { } group) return;

        foreach (var site in _data.Sites)
        {
            if (site.Town.Type == TownType.Town && _data.BiomeGroupAt(new Vector2(site.Position.X, site.Position.Z)) == group)
                faction.Know(site.Index, TownKnowledge.Discovered);
        }
    }

    /// <summary>
    /// One start squad being planned: its template (null for the CHARACTER entries' own squad), its members in creation order, each with its number
    /// over the whole start (which keys its look), and which members its template made (they go through the unique gate, the CHARACTER entries do
    /// not, FUN_140583a10).
    /// </summary>
    sealed record StartGroup(SquadTemplate? Template)
    {
        /// <summary>
        /// The members in creation order, with their numbers over the whole start.
        /// </summary>
        public List<(MemberPlan Plan, int Serial)> Members { get; } = [];

        /// <summary>
        /// The squad indexes of the members the template made.
        /// </summary>
        public HashSet<int> FromTemplate { get; } = [];
    }

    /// <summary>
    /// Makes the start's squads (docs/game/ui-screens.md "New game"): the first SQUAD_TEMPLATE's squad, which every CHARACTER entry's characters join
    /// after its members (a squad of their own when the start lists no template), then a squad for each further template in list order. Each member
    /// has its rolled look, in <paramref name="faction"/>. <paramref name="later"/>: the start of a player who joined the world, who gets every member
    /// even of a unique character another player's start made (<see cref="GateUniques"/>).
    /// </summary>
    List<Squad> SpawnStartSquads(World world, NewGameStart start, ulong key, Vector2 at, TownSite? town, int faction, bool later = false)
    {
        var groups = PlanStartGroups(world, start, key);
        float radius = town is null ? 100 : town.Town.SizeRadius * town.Town.TownRadiusMult;
        var squads = new List<Squad>();
        foreach (var group in groups)
            squads.Add(SpawnStartGroup(world, start, key, at, radius, group, faction, later));

        return squads;
    }

    /// <summary>
    /// Plans the start's squads from its <c>squad</c> list (the Wanderer squad when it makes nobody); a template that plans nobody makes no squad,
    /// and at least one squad is always planned.
    /// </summary>
    List<StartGroup> PlanStartGroups(World world, NewGameStart start, ulong key)
    {
        var groups = new List<StartGroup>();
        StartGroup? first = null;
        int made = 0;   // members planned so far over the whole start: keys each template's plan and each CHARACTER's scatter

        void AddTemplate(GameRecord record)
        {
            var group = new StartGroup(SquadTemplate.From(record));
            var plan = SquadFactory.Plan(_data.Db, group.Template!, _settings.SquadSizeMultiplier, world.Seed, Rng.Mix(key ^ (uint)made), States);
            foreach (var m in plan.Members)
            {
                group.FromTemplate.Add(group.Members.Count);
                group.Members.Add((m, made++));
            }

            if (group.Members.Count == 0) return;
            groups.Add(group);
            first ??= group;
        }

        // A CHARACTER entry's characters stand up to 50 from the place on x and z, as the original's do.
        Vector2 Scatter(int i) => new(
            Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.PlayerScatter + 2 * (ulong)i)) * 100 - 50,
            Rng.Float(Rng.Hash(world.Seed, key, RngPurpose.Spawn, SeedSalts.PlayerScatter + 2 * (ulong)i + 1)) * 100 - 50);

        // The templates first, in list order, then every CHARACTER entry into the first squad, whatever the list order.
        var records = start.Squad.Select(link => (Link: link, Record: _data.Db.Find(link.Id))).Where(e => e.Record is not null).ToList();
        foreach (var (_, record) in records)
            if (SquadFactory.IsTemplate(record!)) AddTemplate(record!);

        foreach (var (link, record) in records)
        {
            if (SquadFactory.IsTemplate(record!)) continue;

            if (first is null)
            {
                first = new StartGroup(null);
                groups.Add(first);
            }

            for (int n = 0; n < Math.Max(1, link.V0); n++)
            {
                first.Members.Add((new MemberPlan(link.Id, SquadRole.Squad1, first.Members.Count, Scatter(made), false, 1), made));
                made++;
            }
        }

        if (made == 0 && _data.Db.Find(WandererSquadId) is { } wanderer && SquadFactory.IsTemplate(wanderer))
            AddTemplate(wanderer);
        if (groups.Count == 0) groups.Add(new StartGroup(null));
        return groups;
    }

    /// <summary>
    /// Makes one planned start squad at <paramref name="at"/> in <paramref name="faction"/>: its members numbered in creation order, the first
    /// leading when none is (each template keeps its own layout), each with its rolled look and the server's <see cref="StartStats"/>.
    /// <paramref name="later"/>: see <see cref="SpawnStartSquads"/>.
    /// </summary>
    Squad SpawnStartGroup(World world, NewGameStart start, ulong key, Vector2 at, float radius, StartGroup group, int faction, bool later)
    {
        var plans = new List<MemberPlan>();
        bool hasLeader = group.Members.Any(m => m.Plan.Role == SquadRole.Leader);
        for (int i = 0; i < group.Members.Count; i++)
        {
            var plan = group.Members[i].Plan;
            float age = start.KitFor(group.Members[i].Serial)?.AnimalAge ?? plan.Age;
            plans.Add(plan with { Index = i, Role = !hasLeader && i == 0 ? SquadRole.Leader : plan.Role, Age = age });
        }

        var factionId = _data.FactionRecord(faction).Id;
        var members = new List<BuiltMember>();
        for (int i = 0; i < plans.Count; i++)
        {
            int serial = group.Members[i].Serial;
            ulong salt = SeedSalts.PlayerLook + (ulong)serial;
            int seed = (int)(Rng.Hash(world.Seed, key, RngPurpose.Spawn, salt) & 0x7FFFFFFF);
            members.Add(new BuiltMember(plans[i], StartLook(plans[i].RecordId, factionId, seed, start.KitFor(serial))));
        }

        var squadPlan = new SquadPlan(group.Template ?? new SquadTemplate { Id = start.Id, Name = start.Name }, plans, [], []);
        var built = new BuiltSquad(squadPlan, at, faction, members);
        var squad = SpawnSquad(world, built, null, radius, player: true, gated: group.FromTemplate, spawnKind: CharacterSpawnKind.Player,
            copies: later);

        int count = Math.Min(squad.Members.Count, group.Members.Count);
        for (int i = 0; i < count; i++)
        {
            var id = squad.Members[i];
            if (world.Characters.Cold(id.Slot) is not { } cold) continue;

            world.Settings.Server?.StartStats?.Apply(cold, world.Seed, Rng.Key(id));
            if (start.KitFor(group.Members[i].Serial) is { } kit) FinishKit(world, id, cold, kit);   // a custom start's own levels win
        }

        return squad;
    }

    /// <summary>
    /// What a custom start's <paramref name="kit"/> sets on a start character once it exists: its starting stats, its missing limbs
    /// (<see cref="StartKitDressing.CutLimbs"/>), an animal's bag (an animal's bag comes with its inventory, not with a look to dress,
    /// <see cref="StartKitDressing.DressAnimal"/>), then its supplies (into that bag).
    /// </summary>
    void FinishKit(World world, CharacterId id, CharacterCold cold, StartKit kit)
    {
        if (kit.HasStats) StartKitDressing.ApplyStats(cold, kit);
        if (StartKitDressing.CutLimbs(cold, kit)) _assembly.RefreshEquipment(cold);

        var bag = StartKitDressing.DressAnimal(_data.Items, cold, kit);
        StartKitSupplies.Give(world, _data.Items, id, cold, kit);
        if (bag is null) return;

        ItemCreatedObservers.Report(world, ItemCreatedKind.SpawnEquipment, bag, id);
        _assembly.RefreshEquipment(cold);
    }

    /// <summary>
    /// A start character's rolled look (an animal gets its species' shared look, GeneratedAppearances), dressed in a custom start's
    /// <paramref name="kit"/> when it has one (<see cref="StartKitDressing"/>); null without an appearance source.
    /// </summary>
    CharacterAppearance? StartLook(string recordId, string factionId, int seed, StartKit? kit)
    {
        if (_data.Appearances is not { } source) return null;

        return StartKitDressing.Look(source, _data.Db, recordId, factionId, seed, kit);
    }

    /// <summary>
    /// A start slave (CHARACTER <c>slave</c>, set for every new character in SpawnSquad) belongs to the start town's faction (engine choice: the
    /// original's owner is Unknown); an escaped one is stamped now (lie low, FixtureRegistry.LayLow); an ex-slave start is left free.
    /// </summary>
    void SetStartSlaves(World world, Squad squad, TownSite? town)
    {
        int owner = town is not null ? _data.FactionOfSite(town.Index) : -1;
        if (owner < 0) return;

        foreach (var id in squad.Members)
        {
            if (world.Characters.Cold(id.Slot) is { SlaveState: not 0 } c)
            {
                c.SlaveOwner = owner;
                if (c.SlaveState == 2) c.SlaveSince = world.GameHours;
            }
        }
    }

    /// <summary>
    /// Sets the player's faction, money, research, known factions and creation state for a new game with its start squads.
    /// </summary>
    void SetStartPlayer(World world, NewGameStart start, List<Squad> squads)
    {
        world.Player.Faction = _data.PlayerFaction;
        var faction = world.Players.Seats[0].Faction;
        SetStartFaction(world, start, faction);
        world.Research.Set(_data.Db, Meitou.Data.Gameplay.Construction.ResearchGate.StartResearch(_data.Db, start));
        world.Player.CreationRaces = [.. start.ForceRace.Select(r => r.Id)];
        faction.InitialCreationMembers = [.. squads.SelectMany(s => s.Members)];
        world.Player.InCreation = true;   // the character editor may remake them until it is confirmed (docs/characters.md "Character editor")
        SelectStartSquad(world.Players.Seats[0], squads[0]);
    }

    /// <summary>
    /// Sets the known factions (a new game's and the start's relation list's) and the money <paramref name="start"/> gives
    /// <paramref name="faction"/>.
    /// </summary>
    void SetStartFaction(World world, NewGameStart start, PlayerFaction faction)
    {
        var known = _data.KnownAtNewGame();
        known.UnionWith(start.FactionRelations.Select(link => _data.FactionIndex(link.Id)).Where(f => f >= 0));
        faction.KnownFactions = known;
        faction.Money = start.Money;
        if (start.Money > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Inflow, Trading.EconomySource.StartingCats,
                start.Money, -1, faction.Index));
    }

    /// <summary>
    /// Makes <paramref name="squad"/> the seat's active squad, its first member the one selected.
    /// </summary>
    static void SelectStartSquad(PlayerSeat seat, Squad squad)
    {
        seat.Squad = squad.Id;
        seat.Selection.Clear();
        if (squad.Members.Count > 0) seat.Selection.Add(squad.Members[0]);
    }
}
