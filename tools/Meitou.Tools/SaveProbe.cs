using System.Globalization;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

/// <summary>
/// <c>meitou-tools probe</c>: loads a save headless (a feedback report's, say), settles it and prints what one question about it needs: who is near,
/// what a character does over time, slaves and their owners, cages, dialogue, storage contents, a building re-save's duplicates or the navmesh
/// heights at a point. It runs the install's load order unless <c>--load-order</c> gives the reporter's (<see cref="ProbeLoadOrder"/>).
/// </summary>
static class SaveProbe
{
    /// <summary>
    /// The ticks run before a mode by default: characters exist only once their zones activate.
    /// </summary>
    const int SettleTicks = 300;

    /// <summary>
    /// The command line: <c>&lt;save folder&gt; &lt;mode&gt; [mode arguments] [--ticks n] [--nav] [--stream] [--speed s] [--at x,z] [--seed n] [--load-order file] [--mod-dir folder]...</c>. Returns 0, 1 for a save without a player character, or 2 for a bad command line.
    /// </summary>
    public static int Run(GameInstall install, string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var rest = new List<string>(args);
        bool stream = rest.Remove("--stream");
        bool nav = rest.Remove("--nav") || stream;
        int ticks = ProbeLoadOrder.TakeOption(rest, "--ticks") is { } t ? int.Parse(t) : SettleTicks;
        Vector2? at = ProbeLoadOrder.TakeOption(rest, "--at") is { } spot ? Spot(spot) : null;
        ulong seed = ProbeLoadOrder.TakeOption(rest, "--seed") is { } s ? ulong.Parse(s) : 1;
        float speed = ProbeLoadOrder.TakeOption(rest, "--speed") is { } v ? float.Parse(v) : 1;
        var order = ProbeLoadOrder.Take(install, rest);
        if (rest.Count < 2) return Usage();

        // The health probe watches from the world's first tick, so it is made before the load.
        if (rest[1] == "health")
        {
            string? filter = rest.Count > 2 && rest[2] != "-" ? rest[2] : null;
            HealthProbe.Pending = new HealthProbe { Filter = filter, Gains = rest.Contains("gains") };
        }

        if (ProbeWorld.Load(install, order, rest[0], nav, at, seed, stream) is not { } loaded) return 1;
        using var probe = loaded;
        probe.World.PhysicsSpeed = speed;
        probe.Tick(ticks);
        if (rest[1] == "wars")
        {
            WarProbe.Run(probe, install, order, ticks, rest[2..]);
            return 0;
        }

        if (rest[1] == "carry" && rest.Count >= 4)
        {
            Vector2? moveTo = rest.Count >= 6 ? new(float.Parse(rest[4]), float.Parse(rest[5])) : null;
            CarryProbe.Run(probe, install, order, ticks, rest[2], rest[3], moveTo);
            return 0;
        }

        if (rest[1] == "health")
        {
            int rounds = rest.Count > 3 ? int.Parse(rest[3]) : 20;
            int interval = rest.Count > 4 ? int.Parse(rest[4]) : 100;
            HealthProbe.Pending!.Run(probe, rounds, interval);
            return 0;
        }

        if (rest[1] == "pick" && rest.Count >= 5 && probe.Nav is not null)
        {
            PickProbe.Run(probe, install, Point(rest, 2), rest.Count > 5 ? float.Parse(rest[5]) : 300);
            return 0;
        }

        return Mode(probe, rest[1], rest[2..]) ? 0 : Usage();
    }

    /// <summary>
    /// An <c>x,z</c> spot.
    /// </summary>
    static Vector2 Spot(string text)
    {
        var parts = text.Split(',');
        return new Vector2(float.Parse(parts[0]), float.Parse(parts[1]));
    }

    /// <summary>
    /// Runs one mode; false for an unknown mode or missing arguments.
    /// </summary>
    static bool Mode(ProbeWorld probe, string mode, List<string> a)
    {
        switch (mode, a.Count)
        {
            case ("near", >= 1): Near(probe, float.Parse(a[0])); return true;
            case ("cost", _):
                TickCostProbe.Run(probe, a.Count > 0 ? int.Parse(a[0]) : 10, a.Count > 1 ? int.Parse(a[1]) : 300, a.Count > 2 ? double.Parse(a[2]) : 20);
                return true;
            case ("crowd", >= 1): Crowd(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 ? int.Parse(a[2]) : 40); return true;
            case ("fight", >= 1): Fight(probe, int.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 ? int.Parse(a[2]) : 40); return true;
            case ("crime", >= 1): Crime(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 ? int.Parse(a[2]) : 10); return true;
            case ("meet", >= 2):
                Meet(probe, a[0], a[1], a.Count > 2 ? float.Parse(a[2]) : 300, a.Count > 3 ? int.Parse(a[3]) : 20, a.Count > 4 ? int.Parse(a[4]) : 10,
                    a.Skip(5).Contains("forget"), a.Skip(5).Contains("dress"));
                return true;
            case ("bait", >= 1): Bait(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 10); return true;
            case ("squads", >= 1): Squads(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 10); return true;
            case ("gates", >= 1): GateProbe.Run(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 3, a.Count > 2 ? int.Parse(a[2]) : 300); return true;
            case ("watch", >= 1): Watch(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 10); return true;
            case ("medic", >= 1): MedicProbe.Run(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 30, a.Count > 2 ? int.Parse(a[2]) : 20); return true;
            case ("treat", >= 1):
                TreatProbe.Run(probe, a[0], a.Count > 1 && a[1] != "-" ? a[1] : null, a.Count > 2 ? int.Parse(a[2]) : 30, a.Count > 3 ? int.Parse(a[3]) : 20);
                return true;
            case ("turrets", >= 4):
                TurretProbe.Run(probe, a[0], int.Parse(a[1]), new Vector2(float.Parse(a[2]), float.Parse(a[3])),
                    a.Count > 4 ? int.Parse(a[4]) : 10, a.Count > 5 ? int.Parse(a[5]) : 40);
                return true;
            case ("stage", >= 4):
                StageProbe.Run(probe, new Vector2(float.Parse(a[0]), float.Parse(a[1])), a[2], a[3], a.Count > 4 ? int.Parse(a[4]) : 30,
                    a.Count > 5 ? int.Parse(a[5]) : 1000);
                return true;
            case ("anim", >= 1): AnimationProbe.Run(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 30, a.Count > 2 ? a[2] : null); return true;
            case ("assault", >= 1): Assault(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 ? int.Parse(a[2]) : 40); return true;
            case ("pace", >= 3): Pace(probe, a[0], float.Parse(a[1]), float.Parse(a[2]), a.Count > 3 ? int.Parse(a[3]) : 10); return true;
            case ("move", >= 3): Move(probe, a[0], float.Parse(a[1]), float.Parse(a[2]), a.Count > 3 ? int.Parse(a[3]) : 10); return true;
            case ("premises", _): Premises(probe, a.Count > 0 ? int.Parse(a[0]) : 10, a.Count > 1 ? int.Parse(a[1]) : 40); return true;
            case ("doors", >= 1):
                if (a.Count > 5) Move(probe, a[3], float.Parse(a[4]), float.Parse(a[5]), 0);
                Doors(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 ? int.Parse(a[2]) : 40);
                return true;
            case ("slaves", >= 1):
                Slaves(probe, float.Parse(a[0]));
                if (a.Count > 1) SlaveWork(probe, float.Parse(a[0]), int.Parse(a[1]), a.Count > 2 ? int.Parse(a[2]) : 200);
                return true;
            case ("captors", _): Captors(probe, a.Count > 0 ? int.Parse(a[0]) : 15, a.Count > 1 && a[1] == "walk"); return true;
            case ("obey", >= 2):
                Vector2? point = a.Count > 4 ? new(float.Parse(a[3]), float.Parse(a[4])) : null;
                ObeyProbe.Run(probe, a[0], a[1], point, a.Count > 2 ? int.Parse(a[2]) : 15);
                return true;
            case ("defeat", >= 1):
                DefeatProbe.Run(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 0, a.Count > 2 ? int.Parse(a[2]) : 30);
                return true;
            case ("ko", >= 1): Knockout(probe, int.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 15); return true;
            case ("cages", >= 1): Cages(probe, a[0], a.Count > 1 ? a[1] : null); return true;
            case ("home", _): Home(probe); return true;
            case ("owners", _): OwnerProbe.Run(probe); return true;
            case ("interiors", _): InteriorProbe.Run(probe, a.Count > 0 ? a[0] : null); return true;
            case ("sleeper", >= 1): Sleeper(probe, a[0]); return true;
            case ("force", >= 2):
                Force(probe, a[0], a[1] == "tools" ? LockForce.Tools : LockForce.Strength, a.Count > 2 ? a[2] : null,
                    a.Count > 3 ? int.Parse(a[3]) : 6);
                return true;
            case ("release", >= 1): Release(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 40); return true;
            case ("free", >= 1): Free(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 && a[2] == "unlocked"); return true;
            case ("kit", >= 1): Kit(probe, a[0]); return true;
            case ("uniques", _): Uniques(probe, a.Count > 0 ? a[0] : null); return true;
            case ("recruit", >= 1): Recruit(probe, a[0]); return true;
            case ("hire", >= 3):
                HireProbe.Run(probe, a[0], a[1] == "walk", float.Parse(a[2]), a.Count > 3 ? int.Parse(a[3]) : 10, a.Count > 4 ? int.Parse(a[4]) : 300,
                    a.Count > 5 ? a[5] : null);
                return true;
            case ("cage", _): PutInCage(probe, a.Count > 0 ? a[0] : null); return true;
            case ("kill", >= 1):
                KillProbe.Run(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 10, a.Count > 2 ? int.Parse(a[2]) : 40, a.Skip(3).Contains("unarm"));
                return true;
            case ("escape", >= 1):
                Vector3? walk = a.Count > 4 ? new(float.Parse(a[3]), 0, float.Parse(a[4])) : null;
                Escape(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : 20, a.Count > 2 ? int.Parse(a[2]) : 20, walk);
                return true;
            case ("talk", >= 1): Talk(probe, a[0], a.Count > 1 ? int.Parse(a[1]) : null); return true;
            case ("converse", >= 1): Converse(probe, a[0], a.Skip(1).Select(int.Parse).ToList()); return true;
            case ("storage", >= 2): Storage(probe, a[0], float.Parse(a[1])); return true;
            case ("containers", >= 1): Containers(probe, float.Parse(a[0]), a.Count > 1 ? int.Parse(a[1]) : 0); return true;
            case ("shopgrid", >= 1): ShopGrid(probe, a[0]); return true;
            case ("resave", _): Resave(probe, a.Count > 0 ? a[0] : null); return true;
            case ("sites", >= 1): Sites(probe, float.Parse(a[0])); return true;
            case ("machines", >= 1): Machines(probe, float.Parse(a[0])); return true;
            case ("platoons", >= 1): Platoons(probe, float.Parse(a[0])); return true;
            case ("mine", >= 4): MineRock(probe, a[0], Point(a, 1), a.Count > 4 ? int.Parse(a[4]) : 10); return true;
            case ("research", _): Research(probe); return true;
            case ("nests", >= 1): NestsNear(probe, float.Parse(a[0])); return true;
            case ("nests", _): Nests(probe); return true;
            case ("heights", >= 2) when probe.Nav is not null: HeightsAt(probe, a); return true;
            case ("path", >= 3) when probe.Nav is not null: PathTo(probe, a); return true;
            case ("walk", >= 1) when probe.Nav is not null: Walk(probe, a); return true;
            case ("cycle", >= 1):
                CycleProbe.Run(probe, a[0], a.Count > 1 ? double.Parse(a[1]) : 0, a.Count > 2 ? float.Parse(a[2]) : 0,
                    a.Count > 3 ? int.Parse(a[3]) : 2000);
                return true;
            case ("ray", >= 6) when probe.Nav is not null: Ray(probe, Point(a, 0), Point(a, 3)); return true;
            case ("sees", >= 1) when probe.Nav is not null: SeesLeader(probe, float.Parse(a[0])); return true;
            case ("light", _): LeaderLight(probe); return true;
            case ("sightlines", >= 4) when probe.Nav is not null:
                Sightlines(probe, Point(a, 0), float.Parse(a[3]), a.Count > 4 ? float.Parse(a[4]) : 4, a.Count > 5 ? float.Parse(a[5]) : 0);
                return true;
            case ("places", >= 1) when probe.Nav is not null: Places(probe, float.Parse(a[0]), a.Count > 1 ? float.Parse(a[1]) : 4); return true;
            case ("layout", >= 1) when probe.Nav is not null:
                Layout(probe, a[0], a.Count > 1 && a[1] == "buy", a.Count > 2 ? a[2] : null);
                return true;
            default: return false;
        }
    }

    /// <summary>
    /// Every character within <paramref name="radius"/> of the player's squad leader.
    /// </summary>
    static void Near(ProbeWorld probe, float radius)
    {
        foreach (int i in probe.Near(probe.LeaderPosition, radius)) Console.WriteLine(probe.Who(i));
    }

    /// <summary>
    /// The player's home building after the settle (<see cref="Meitou.Simulation.Player.PlayerState.Home"/>), then every town house and placed
    /// building of the player's faction in the order the search takes them, with whether it can be the home.
    /// </summary>
    static void Home(ProbeWorld probe)
    {
        var world = probe.World;
        int faction = world.Player.Faction;
        Console.WriteLine($"home {world.Player.Home ?? "none"}");
        foreach (string key in world.Fixtures.OwnedProperties(faction).Order(StringComparer.Ordinal)) Console.WriteLine($"  house {key}");

        var construction = world.SystemOf<Meitou.Simulation.Construction.ConstructionSystem>();
        foreach (var site in world.Buildings.All)
        {
            if (site.Owner != faction) continue;

            bool accepts = construction?.Data(site.Record) is { } data && Meitou.Simulation.Player.PlayerHome.Accepts(data);
            bool turret = Meitou.Simulation.Combat.PlacedTurrets.PostOf(probe.Db, site) is not null;
            Console.WriteLine($"  site {site.Id} {site.Record} {site.Name} town={site.Town} accepts={accepts} parent={site.Parent ?? "-"} mount={site.MountedOn ?? "-"} turret={turret}");
        }
    }

    /// <summary>
    /// Every character within <paramref name="radius"/> of the player's squad leader every <paramref name="interval"/> ticks,
    /// <paramref name="rounds"/> times: whether it is down, its water state, its goal, what it carries and whom it fights.
    /// </summary>
    static void Crowd(ProbeWorld probe, float radius, int rounds, int interval)
    {
        for (int round = 0; round < rounds; round++)
        {
            Console.WriteLine($"tick {probe.World.Tick}");
            foreach (int i in probe.Near(probe.LeaderPosition, radius))
            {
                var c = probe.Characters.Cold(i)!;
                Console.WriteLine($"  {probe.Who(i)}{Down(c)} in={c.InSomething} water={c.WaterState} carrying={c.Carrying} lifting={c.CarryTarget} "
                    + $"behaviour={c.Ai?.Behaviour} goal={c.Ai?.Goal?.Task.Type} fight={c.Ai?.FightGoal} target={Target(probe, i)}");
            }

            probe.PrintMessages();
            probe.Tick(interval);
        }
    }

    /// <summary>
    /// The reach of the <c>premises</c> mode's list of homes round the leader: a town.
    /// </summary>
    const float HomesRadius = 2500;

    /// <summary>
    /// The homes round the leader (<see cref="Homes"/>), then the building the player's squad leader stands in (needs <c>--nav</c> for the building
    /// sight) every <paramref name="interval"/> ticks, <paramref name="rounds"/> times: the hour, the squads living there with their public flags,
    /// the house lock and doors, everyone inside with goal and pending crime, and the lines said meanwhile.
    /// </summary>
    static void Premises(ProbeWorld probe, int rounds, int interval)
    {
        var world = probe.World;
        var locks = world.Systems.OfType<LockSystem>().FirstOrDefault();
        Homes(probe, HomesRadius);
        for (int round = 0; round < rounds; round++)
        {
            int leader = world.Squads.Find(world.Player.Squad)!.Leader.Slot;
            string? key = world.Sight.BuildingOf(leader);
            Console.WriteLine($"tick {world.Tick} hour={world.Hour} leader in building={key ?? "none"}");
            if (key is not null) PremisesState(probe, locks, key);

            foreach (var line in world.TakeSaid()) Console.WriteLine($"  SAID {line.Owner}: {line.Text}");
            probe.PrintMessages();
            probe.Tick(interval);
        }
    }

    /// <summary>
    /// The doors within <paramref name="radius"/> of the leader every <paramref name="interval"/> ticks, <paramref name="rounds"/> times: each
    /// one's motion, open amount and lock, and the squads whose home it is with their leader's goal (#816: gates and shop doors left shut). With
    /// <c>name x z</c> after the counts, that character is first ordered to walk there.
    /// </summary>
    static void Doors(ProbeWorld probe, float radius, int rounds, int interval)
    {
        var world = probe.World;
        for (int round = 0; round < rounds; round++)
        {
            Console.WriteLine($"tick {world.Tick} hour={world.Hour:F2}");
            foreach (var door in world.Fixtures.All)
            {
                if (door.Kind != FixtureKind.Door || Vector3.Distance(door.Position, probe.LeaderPosition) > radius) continue;
                Console.WriteLine($"  {DoorLine(probe, door)}");
            }

            probe.Tick(interval);
        }
    }

    /// <summary>
    /// One door of <see cref="Doors"/>: its state, its building's house flag and the squads living in its building.
    /// </summary>
    static string DoorLine(ProbeWorld probe, Fixture door)
    {
        var world = probe.World;
        var squads = world.Squads.All
            .Where(q => (q.Ai?.OwnHome ?? q.HomeBuilding)?.Key == door.Building)
            .Select(q => $"{q.Id}:'{q.Name}' goal={LeaderGoal(probe, q.Leader.Slot)}");
        return $"{door.Id} {door.HostRecordId} at=<{door.Position.X:F0}, {door.Position.Z:F0}> gate={door.IsGate} owner={probe.Faction(door.Owner)} {door.Motion} open={door.OpenAmount:F2} "
            + $"locked={door.Lock?.Locked} wants={door.WantsLock} broken={door.DoorBroken} progress={door.DoorProgress:F3} restored={door.Restored} "
            + $"level={LevelDoor(world, door)} homelok={world.SystemOf<LockSystem>()?.IsHouseLocked(world, door.Building)} "
            + $"homes=[{string.Join(", ", squads)}]";
    }

    /// <summary>
    /// The level data's state of a door (its building's GAMESTATE_BUILDING <c>state</c> and <c>locked</c> keys), for a home building only.
    /// </summary>
    static string LevelDoor(World world, Fixture door)
    {
        var home = world.Squads.All.Select(q => q.Ai?.OwnHome ?? q.HomeBuilding).FirstOrDefault(h => h?.Key == door.Building);
        if (home?.LevelState is not { } level) return "-";

        string i = door.DoorIndex.ToString(CultureInfo.InvariantCulture);
        return $"{level.GetInt("state" + i, -1)}/{level.GetBool("locked" + i)}";
    }

    /// <summary>
    /// The goal of the squad leader in <paramref name="slot"/> (none: -1).
    /// </summary>
    static string LeaderGoal(ProbeWorld probe, int slot) => slot < 0 ? "none" : $"{probe.Characters.Cold(slot)?.Ai?.Goal?.Task.Type}";

    /// <summary>
    /// The homes of the squads within <paramref name="radius"/> of the leader: the level state's public flags (what the building panel shows), the
    /// residents' template flag and the registry's (what the AI reads), and which shoo goals each role holds at this hour.
    /// </summary>
    static void Homes(ProbeWorld probe, float radius)
    {
        var world = probe.World;
        var population = world.Systems.OfType<PopulationSystem>().First();
        foreach (var q in world.Squads.All)
        {
            if ((q.Ai?.OwnHome ?? q.HomeBuilding) is not { } home || Vector3.Distance(home.Position, probe.LeaderPosition) > radius) continue;

            var shoo = Enum.GetValues<Meitou.Data.Gameplay.Ai.AiRole>()
                .Select(r => (Role: r, Always: population.GoalDuty(world, q, r, Meitou.Data.Gameplay.Ai.TaskType.ShooStrangersOutOfMyBuilding),
                    Private: population.GoalDuty(world, q, r, Meitou.Data.Gameplay.Ai.TaskType.ShooStrangersOutOfMyBuildingIfPrivate)))
                .Where(x => x.Always || x.Private)
                .Select(x => $"{x.Role}:{(x.Always ? "158" : "")}{(x.Private ? "+283" : "")}");
            Console.WriteLine($"home {home.Key} squad {q.Id} '{q.Name}' fac={probe.Faction(q.Faction)} template={q.TemplateId} "
                + $"panel day/night={home.LevelState?.GetBool("is public day")}/{home.LevelState?.GetBool("is public night")} "
                + $"homePublic={q.Ai?.HomePublic} registry={world.Fixtures.IsPublic(home.Key)} package={q.Ai?.Current?.Name} "
                + $"shoo=[{string.Join(" ", shoo)}]");
        }
    }

    /// <summary>
    /// One round of <see cref="Premises"/> for building <paramref name="key"/>: its flags and doors, its resident squads, and who is inside.
    /// </summary>
    static void PremisesState(ProbeWorld probe, LockSystem? locks, string key)
    {
        var world = probe.World;
        var doors = world.Fixtures.OfBuilding(key).Where(f => f.Kind == FixtureKind.Door).Select(f => $"{f.Lock?.Locked}/{f.Motion}");
        Console.WriteLine($"  public: player flag={world.Fixtures.PublicOf(key)} state={world.Fixtures.IsPublic(key)} "
            + $"houseLocked={locks?.IsHouseLocked(world, key)} doors=[{string.Join(", ", doors)}]");
        foreach (var q in world.Squads.All.Where(q => (q.Ai?.OwnHome ?? q.HomeBuilding)?.Key == key))
        {
            Console.WriteLine($"  resident squad {q.Id} '{q.Name}' fac={probe.Faction(q.Faction)} template={q.TemplateId} public={world.Fixtures.IsPublic(key)} "
                + $"package={q.Ai?.Current?.Name}");
        }

        for (int i = 0; i < probe.Characters.HighWater; i++)
        {
            if (!probe.Characters.Next[i].Alive || probe.Characters.Cold(i) is not { } c || world.Sight.BuildingOf(i) != key) continue;
            Console.WriteLine($"  inside {probe.Who(i)} goal={c.Ai?.Goal?.Task.Type} pending={c.Pending?.Code} target={Target(probe, i)}");
        }
    }

    /// <summary>
    /// The fight round the character in <paramref name="slot"/> every <paramref name="interval"/> ticks, <paramref name="rounds"/> times: its own
    /// combat state and body, then everyone who targets it with the gap to it and the blows thrown and landed.
    /// </summary>
    static void Fight(ProbeWorld probe, int slot, int rounds, int interval)
    {
        var t = probe.Characters;
        var combat = probe.World.Systems.OfType<CombatSystem>().First();
        for (int round = 0; round < rounds; round++)
        {
            var at = t.Next[slot].Position;
            var parts = t.Cold(slot)?.Medical?.PartSpan.ToArray().Select(p => $"{p.Flesh:F0}/{p.MaxHp:F0}") ?? [];
            Console.WriteLine($"tick {probe.World.Tick} {probe.Who(slot)}{Down(t.Cold(slot)!)} {FightLine(combat.StateOf(t.IdOf(slot)))} "
                + $"parts=[{string.Join(" ", parts)}]");
            foreach (int i in probe.Near(at, 400))
            {
                var s = combat.StateOf(t.IdOf(i));
                if (i == slot || s.TargetSlot != slot) continue;

                var p = t.Next[i].Position;
                Console.WriteLine($"  {i} '{t.Cold(i)!.Name}' {(CharacterTask)t.Next[i].Task} gap={Vector2.Distance(new(p.X, p.Z), new(at.X, at.Z)):F1} "
                    + $"dy={p.Y - at.Y:F1} {FightLine(s)}");
            }

            PrintTurretsAt(probe, combat, slot);
            probe.Tick(interval);
        }
    }

    /// <summary>
    /// The character's goal and fight threat, then each manned turret aiming at it: its gunner, gap, harpoons fired and whom its last shot alerted
    /// (#1689: a campaign squad that stood under turret fire).
    /// </summary>
    static void PrintTurretsAt(ProbeWorld probe, CombatSystem combat, int slot)
    {
        var t = probe.Characters;
        var at = t.Next[slot].Position;
        var senses = probe.World.SystemOf<Meitou.Simulation.Aggro.AggroSystem>()?.SensesOf(slot);
        float threat = combat.FightThreat(probe.World, slot, senses);
        Console.WriteLine($"  goal={t.Cold(slot)?.Ai?.Goal?.Task.Type} threat={threat:F2}");
        foreach (var turret in combat.TurretStates)
        {
            if (!turret.Manned || turret.Target != slot) continue;

            float gap = Vector2.Distance(new(turret.Position.X, turret.Position.Z), new(at.X, at.Z));
            string gunner = probe.Who(turret.Gunner);
            Console.WriteLine($"  turret {turret.Key} gunner={gunner} gap={gap:F0} shots={turret.Shots} alerted={turret.PushedOn.Slot}");
        }
    }

    /// <summary>
    /// Heals the characters named like <paramref name="name"/> (<see cref="DebugHeal"/>, limbs too) and puts them <paramref name="gap"/> from the
    /// first character named like <paramref name="near"/> (#807: a healed player character meeting the noble hunters), that one's squad first
    /// dropping its TEMP_ENEMY tag on them with <paramref name="forget"/>; then every <paramref name="interval"/> ticks, <paramref name="rounds"/>
    /// times, the lines said and how each member of that squad senses the first of them, whom it fights and what the squad remembers of it. With
    /// <paramref name="dress"/> they first wear the uniform pieces of their main inventory, and each round shows the first one's disguise.
    /// </summary>
    static void Meet(ProbeWorld probe, string name, string near, float gap, int rounds, int interval, bool forget, bool dress)
    {
        var world = probe.World;
        var t = probe.Characters;
        var movers = probe.Named(name).Select(t.IdOf).ToList();
        if (movers.Count == 0 || probe.Named(near) is not [int host, ..])
        {
            Console.WriteLine("no such characters");
            return;
        }

        // Out of everyone's senses first, so no looker holds them quiet from the first look (SightSystem): then healed and brought over.
        world.Commands.Enqueue(new DebugTeleport(movers, t.Next[host].Position + new Vector3(0, 0, AwaySpot)) { Tick = world.Tick });
        probe.Tick(AwayTicks);
        var to = t.Next[host].Position + new Vector3(gap, 0, 0);
        world.Commands.Enqueue(new DebugHeal(movers, Limbs: true) { Tick = world.Tick });
        world.Commands.Enqueue(new DebugTeleport(movers, to) { Tick = world.Tick });
        world.ViewPosition = to;   // the camera on the meeting: the NPCs there are in view and get their update turns
        if (forget && world.Systems.OfType<DialogueSystem>().FirstOrDefault() is { } talk)
            foreach (var id in movers) talk.Memory.ClearShort(t.Cold(host)!.SquadId, id, MemoryTag.TempEnemy);
        if (dress) foreach (var id in movers) WearUniforms(t.Cold(id.Slot)!);
        Console.WriteLine($"{movers.Count} healed and sent {gap:F0} from {probe.Who(host)}{(forget ? ", TEMP_ENEMY dropped" : "")}");
        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(interval);
            foreach (var line in world.TakeSaid()) Console.WriteLine($"  SAID {line.Owner}: {line.Text}");
            foreach (string line in world.DialogueLines.Take()) Console.WriteLine($"  LOG {line}");
            var first = t.Cold(movers[0].Slot)!;
            string disguise = dress ? $" disguise={first.DisguiseLevel:F2}/{probe.Faction(first.DisguiseFaction)} blown={first.RecentlyWanted:F0}" : "";
            Console.WriteLine($"tick {world.Tick} {probe.Who(movers[0].Slot)}{Down(first)} target={Target(probe, movers[0].Slot)}{disguise}");
            MetBy(probe, world.Squads.Find(t.Cold(host)!.SquadId), movers[0]);
            probe.PrintMessages();
        }
    }

    /// <summary>
    /// The character wears every uniform piece of its main inventory that a free slot takes.
    /// </summary>
    static void WearUniforms(CharacterCold c)
    {
        if (c.Inventory is not { } inv) return;

        foreach (var item in inv.Items.Where(i => i.Section == "main" && i.Uniform.Length > 0).ToList())
            Console.WriteLine($"  wear {item.Record}: {InventoryCommands.TryEquip(inv, item, c)} -> {item.Section}");
    }

    /// <summary>
    /// How far off <see cref="Meet"/> first sends its characters, and for how many ticks.
    /// </summary>
    const float AwaySpot = 3000;
    /// <summary>
    /// The ticks <see cref="Meet"/>'s characters stay away (several sight rounds of every looker).
    /// </summary>
    const int AwayTicks = 200;

    /// <summary>
    /// How each member of <paramref name="squad"/> senses <paramref name="who"/> (seen, heard or stale, and its tags), whom it fights and what
    /// its squad remembers of it.
    /// </summary>
    static void MetBy(ProbeWorld probe, Squad? squad, CharacterId who)
    {
        var t = probe.Characters;
        var memory = probe.World.Systems.OfType<DialogueSystem>().FirstOrDefault()?.Memory;
        foreach (var m in squad?.Members ?? [])
        {
            if (!t.TryResolveNext(m, out int i)) continue;

            var sensed = Meitou.Simulation.Bodies.CharacterFacts.Senses(probe.World, i)?.Entries
                .FirstOrDefault(e => e.Target == who.Slot && e.Generation == who.Generation);
            string sense = sensed is { } e ? $"{(e.Seen ? "seen" : e.Heard ? "heard" : "stale")}/{e.Tags}" : "-";
            Console.WriteLine($"  {probe.Who(i)} senses={sense} target={Target(probe, i)} tags=[{Tags(probe, memory, t.Cold(i)!.SquadId, who)}]");
        }
    }

    /// <summary>
    /// The characters named like <paramref name="name"/> as the law sees them every <paramref name="interval"/> ticks, <paramref name="rounds"/>
    /// times: the lines said, the pending crime, bounties and wanted flags, then everyone who targets one with its goal and its squad's memory tags
    /// of it.
    /// </summary>
    static void Crime(ProbeWorld probe, string name, int rounds, int interval)
    {
        var t = probe.Characters;
        var combat = probe.World.Systems.OfType<CombatSystem>().First();
        var memory = probe.World.Systems.OfType<DialogueSystem>().FirstOrDefault()?.Memory;
        SavedMemory(probe, name);

        for (int round = 0; round < rounds; round++)
        {
            foreach (var line in probe.World.TakeSaid()) Console.WriteLine($"  SAID {line.Owner}: {line.Text}");
            foreach (int slot in probe.Named(name))
            {
                string law = CrimeLine(probe, memory, slot);
                Console.WriteLine($"tick {probe.World.Tick} {probe.Who(slot)}{Down(t.Cold(slot)!)} {law} target={Target(probe, slot)}");
                foreach (int i in probe.Near(t.Next[slot].Position, 400))
                {
                    if (i == slot || combat.StateOf(t.IdOf(i)).TargetSlot != slot || t.Cold(i) is not { } c) continue;

                    Console.WriteLine($"  {probe.Who(i)} goal={c.Ai?.Goal?.Task.Type} fight={c.Ai?.FightGoal} source={c.Running?.Source} "
                        + $"row={c.Running?.Row} tags=[{Tags(probe, memory, c.SquadId, t.IdOf(slot))}]");
                }
            }

            probe.PrintMessages();
            probe.Tick(interval);
        }
    }

    /// <summary>
    /// The saved squad memory of the platoons holding a character named like <paramref name="name"/>: per remembered character the game hour of
    /// the last note, the long and short tag bits and its platoon. The loader drops the entries whose character is not in the world yet.
    /// </summary>
    static void SavedMemory(ProbeWorld probe, string name)
    {
        var everyone = probe.Save.Platoons.SelectMany(p => p.Characters).ToList();
        Console.WriteLine($"saved squad memory at hour {probe.World.GameHours:F2}");
        foreach (var platoon in probe.Save.Platoons.Where(p => p.Characters.Any(c => c.GameState?.Name.Contains(name) == true)))
        {
            for (int n = 0; platoon.Record.Ints.ContainsKey(MemorySave.LongKey + n); n++)
            {
                var hand = Meitou.Data.Save.Hand.Read(platoon.Record, MemorySave.HandleKey + n);
                var who = everyone.FirstOrDefault(c => c.Handle.C == hand.C && c.Handle.I == hand.I);
                Console.WriteLine($"  {platoon.Name} hour={platoon.Record.Floats.GetValueOrDefault(MemorySave.TimeKey + n):F2} "
                    + $"long={platoon.Record.Ints[MemorySave.LongKey + n]:x} short={platoon.Record.Ints.GetValueOrDefault(MemorySave.ShortKey + n):x} "
                    + $"on '{who?.GameState?.Name}' of {who?.Platoon.Name}");
            }
        }
    }

    /// <summary>
    /// A character's pending crime, bounties with the booking faction's relation to its faction, the flags the police read and how many characters
    /// its own squad holds TEMP_ENEMY on, its disguise with the faction it is seen as, its standing orders and the squad mates whose finder would take it.
    /// </summary>
    static string CrimeLine(ProbeWorld probe, SquadMemory? memory, int slot)
    {
        var c = probe.Characters.Cold(slot)!;
        int enemies = memory?.Snapshot(c.SquadId)?.Entries.Count(e => (e.Short >> MemoryTag.TempEnemy & 1) != 0) ?? 0;
        string pending = c.Pending is { } p
            ? $"{p.Code} vs {probe.Faction(p.VictimFaction)} victim={p.Victim.Slot} timer={p.Timer:F1} booked={p.Booked} witnessed={p.Witnessed}"
            : "-";
        var relations = probe.Data.Relations;
        var bounties = c.Bounties?.Entries.Select(e => $"{probe.Faction(e.Faction)}:{e.Amount}{(e.Claimed ? "/claimed" : "")}"
            + (relations.Contains(e.Faction) && relations.Contains(c.Faction) ? $" relation={relations.Get(e.Faction, c.Faction):F0}" : "")) ?? [];
        return $"pending=[{pending}] bounties=[{string.Join(", ", bounties)}] recentlyWanted={c.RecentlyWanted:F0} freed={c.Freed} "
            + $"escaped={c.Escaped} ordered={c.Ordered} row={c.Running?.Row} imprisoned={c.IsImprisoned} squadEnemies={enemies} "
            + $"door=[{DoorWork(probe, slot, c)}] disguise={c.DisguiseLevel:F2}/{probe.Faction(c.DisguiseFaction)} "
            + $"seenAs={SeenAs(probe, c)} orders={c.Orders} body={c.Medical is not null} takenBy=[{string.Join(", ", MatesTaking(probe, slot, c))}]"
            + Jail(probe, c);
    }

    /// <summary>
    /// A prisoner's sentence (start and length in game hours, the hours left, whether it is served) and its cage's owner with whether that
    /// faction regards the prisoner's as an enemy, which a jailer's release refuses (#1064); empty for a character in no cage.
    /// </summary>
    static string Jail(ProbeWorld probe, CharacterCold c)
    {
        if (!c.IsImprisoned || c.InWhat is not { } where || probe.World.Fixtures.Find(where) is not { } cage) return "";

        double now = probe.World.GameHours;
        bool enemy = Meitou.Simulation.Bodies.CharacterFacts.RegardsEnemy(probe.Data.Relations, cage.Owner, c.Faction);
        bool served = Meitou.Simulation.Locks.FixtureRegistry.SentenceServed(c, now);
        double left = c.SentenceStart + c.SentenceLength - now;

        return $" jail=[{probe.Faction(cage.Owner)} sentence={c.SentenceStart:F1}+{c.SentenceLength:F1} left={left:F1} served={served} "
            + $"enemy={enemy} kidnapped={c.Kidnapped} slave={c.SlaveState}]";
    }

    /// <summary>
    /// The faction the character is seen as (a working disguise's) with its own faction's relation to it and whether that is attacked on sight.
    /// </summary>
    static string SeenAs(ProbeWorld probe, CharacterCold c)
    {
        var relations = probe.Data.Relations;
        int seen = Meitou.Simulation.Crime.ArrestSystem.SeenFaction(c);
        if (seen == c.Faction || !relations.Contains(seen) || !relations.Contains(c.Faction)) return probe.Faction(seen);

        bool onSight = Meitou.Simulation.Aggro.AggroSystem.AttacksOnSight(relations, c.Faction, seen);
        return $"{probe.Faction(seen)}(relation={relations.Get(c.Faction, seen):F0} onSight={onSight})";
    }

    /// <summary>
    /// The character's squad mates whose attack-on-sight finder would take it as a target had they sensed it (#1057: none, whatever it wears).
    /// </summary>
    static IEnumerable<string> MatesTaking(ProbeWorld probe, int slot, CharacterCold c)
    {
        var table = probe.Characters;
        var aggro = probe.World.Systems.OfType<Meitou.Simulation.Aggro.AggroSystem>().FirstOrDefault();
        if (aggro is null || probe.World.Squads.Find(c.SquadId) is not { } squad) yield break;

        foreach (var m in squad.Members)
        {
            if (m.Slot == slot || table.Cold(m.Slot) is not { } mate) continue;
            if (aggro.Takes(probe.World, m.Slot, mate, slot, c)) yield return mate.Name;
        }
    }

    /// <summary>
    /// The door, gate or wall the character bashes with the door's progress left and lock (#1689: a raider at a locked gate stands still while it
    /// swings), or "-".
    /// </summary>
    static string Bash(ProbeWorld probe, CharacterCold c)
    {
        if (c.Bashing is not { } id) return "-";
        if (c.BashWall || probe.World.Fixtures.Find(id) is not { } door) return id;

        return $"{id}@{door.DoorProgress:F2}{(door.Lock is { EffectivelyLocked: true } ? "/locked" : "")}";
    }

    /// <summary>
    /// The door, gate or lock the character works (a bash, or its way through a locked door): the fixture with its owner and place, whether it is
    /// a way through, an errand or an order, the building the character stands in and its goal; "-" when it works none.
    /// </summary>
    static string DoorWork(ProbeWorld probe, int slot, CharacterCold c)
    {
        if (c.Bashing is not { } id) return "-";

        var f = probe.World.Fixtures.Find(id);
        string fixture = f is null ? id : $"{id} {f.Kind} gate={f.IsGate} owner={probe.Faction(f.Owner)} building={f.Building} at={f.Position:F0}";
        return $"{fixture} way={c.DoorWay is not null} errand={c.BashErrand} ordered={c.BashOrdered} time={c.BashTime:F1} "
            + $"in={probe.World.Sight.BuildingOf(slot) ?? "-"} goal={c.Ai?.Goal?.Task.Type}";
    }

    /// <summary>
    /// The short-term memory tags squad <paramref name="squad"/> holds on <paramref name="who"/>.
    /// </summary>
    static string Tags(ProbeWorld probe, SquadMemory? memory, int squad, CharacterId who)
    {
        if (memory is null || squad < 0) return "";

        (int Tag, string Name)[] tags =
        [
            (MemoryTag.Aggressor, "AGGRESSOR"),
            (MemoryTag.TempAlly, "TEMP_ALLY"),
            (MemoryTag.TempEnemy, "TEMP_ENEMY"),
            (MemoryTag.Criminal, "CRIMINAL"),
        ];
        return string.Join(" ", tags.Where(x => memory.HasShort(probe.World, squad, who, x.Tag)).Select(x => x.Name));
    }

    /// <summary>
    /// The fields of a combat state that say why blows do or do not land.
    /// </summary>
    static string FightLine(CombatSlot s) =>
        $"engaged={s.Engaged} circle={s.CircleState} tech={s.AttackTech} reach={s.Reach:F1} thrown={s.Thrown} landed={s.Landed} parried={s.Parried} "
        + $"evaded={s.Evaded} taken={s.Taken} blocks={s.Blocks} dodges={s.Dodges} ranged={s.Ranged}";

    /// <summary>
    /// The characters named like <paramref name="name"/>, with their squad once and then their task, AI and fight target every 40 ticks,
    /// <paramref name="rounds"/> times.
    /// </summary>
    static void Watch(ProbeWorld probe, string name, int rounds)
    {
        var slots = probe.Named(name);
        foreach (int i in slots)
        {
            var c = probe.Characters.Cold(i)!;
            var squad = probe.World.Squads.Find(c.SquadId);
            Console.WriteLine($"squad {squad?.Id} '{squad?.Name}' template={squad?.TemplateId} members={squad?.Members.Count} town={squad?.Town} "
                + $"imprisoned={c.IsImprisoned} slave={c.SlaveState}");
            foreach (var p in c.Medical?.PartSpan.ToArray() ?? [])
                Console.WriteLine($"  part flesh={p.Flesh:F2} stun={p.Stun:F2} rig={p.Rig:F2} max={p.MaxHp:F2} wear={p.Wear:F2} fraction={p.Fraction:F3}");
        }

        // A player character's decision trace: which source won and why each one before it could not run.
        probe.World.Decisions.Tracing = true;
        for (int round = 0; round < rounds; round++)
        {
            foreach (int i in slots)
            {
                var c = probe.Characters.Cold(i)!;
                Console.WriteLine($"tick {probe.World.Tick} {probe.Who(i)} in={c.InSomething} carrying={c.Carrying} behaviour={c.Ai?.Behaviour} "
                    + $"package={c.Ai?.Squad.Ai?.Current?.Name} goal={c.Ai?.Goal?.Task} fight={c.Ai?.FightGoal} "
                    + $"orders=[{string.Join(", ", c.OrderQueue.Select(o => o.Row))}] saved={c.SavedOrders?.Count} target={Target(probe, i)} "
                    + $"hunger={c.Medical?.Hunger:F2} fed={c.Medical?.Fed:F2} mode={probe.Characters.Next[i].Mode} own mode={c.RunSpeed} "
                    + $"speed={probe.Characters.Next[i].Velocity.Length():F1} running={Running(c)} follows={Followed(probe, i)} "
                    + $"bash={Bash(probe, c)} body={(Down(c) is "" ? "up" : Down(c)[1..])} race={c.Race?.StringId ?? "none"}");
                if (c.Decision is { } d) Console.WriteLine($"  decision {d.Tick} {d.Winner}: {string.Join("; ", d.Lines)}");
            }

            probe.PrintMessages();
            probe.Tick(40);
        }
    }

    /// <summary>
    /// The player's squad attacks (Attack Unprovoked) the nearest character named like <paramref name="victim"/> that is up; then every
    /// <paramref name="interval"/> ticks the characters within 400 of the leader that are up and not the player's: indoors or out, task, goal, fight
    /// target and how their senses hold the leader (#665: who joins a fight at the gate from inside a shop).
    /// </summary>
    static void Assault(ProbeWorld probe, string victim, int rounds, int interval)
    {
        var t = probe.Characters;
        var mine = probe.World.Squads.Find(probe.World.Player.Squad)!;
        var up = probe.Named(victim)
            .Where(i => t.Cold(i) is { Medical.Incapacitated: false })
            .OrderBy(i => Vector3.Distance(t.Next[i].Position, probe.LeaderPosition))
            .ToList();
        if (up.Count == 0)
        {
            Console.WriteLine($"nobody named like '{victim}' is up");
            return;
        }

        Console.WriteLine($"attacking {probe.Who(up[0])}");
        probe.World.Commands.Enqueue(new AttackOrder([.. mine.Members], t.IdOf(up[0])) { Picked = true, Unprovoked = true, Tick = probe.World.Tick });

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(interval);
            Console.WriteLine($"tick {probe.World.Tick}");
            for (int i = 0; i < t.HighWater; i++)
            {
                if (!t.Next[i].Alive || t.Cold(i) is not { Medical.Incapacitated: false } c || c.SquadId == mine.Id
                        || Vector3.Distance(t.Next[i].Position, probe.LeaderPosition) > 400)
                    continue;

                Console.WriteLine($"  {i} '{c.Name}' {probe.Faction(c.Faction)} sq={c.SquadId} {(probe.World.Sight.PlaceOf(i) >= 0 ? "indoors" : "outdoors")} "
                    + $"task={(CharacterTask)t.Next[i].Task} goal={c.Ai?.Goal?.Task.Type} target={Target(probe, i)} senses={SensesOfLeader(probe, i)}");
            }

            probe.PrintMessages();
        }
    }

    /// <summary>
    /// How character <paramref name="i"/>'s senses hold the player's leader: seen or heard at the last look and its tags, "-" for no entry.
    /// </summary>
    static string SensesOfLeader(ProbeWorld probe, int i)
    {
        var t = probe.Characters;
        var leader = probe.World.Squads.Find(probe.World.Player.Squad)!.Leader;
        if (Meitou.Simulation.Bodies.CharacterFacts.Senses(probe.World, i) is not { } senses) return "-";

        foreach (var e in senses.Entries)
            if (e.Target == leader.Slot && e.Generation == leader.Generation) return $"{(e.Seen ? "seen" : e.Heard ? "heard" : "stale")}/{e.Tags}";

        return "-";
    }

    /// <summary>
    /// The other squads whose leader stands within <paramref name="radius"/> of the player's leader, every 40 ticks <paramref name="rounds"/> times:
    /// the leader's task, AI behaviour, goal and package, whether its mind is the engine's, and how far its members stand from it.
    /// </summary>
    static void Squads(ProbeWorld probe, float radius, int rounds, Action<ProbeWorld, float>? eachRound = null)
    {
        var t = probe.Characters;
        for (int round = 0; round < rounds; round++)
        {
            eachRound?.Invoke(probe, radius);
            Console.WriteLine($"tick {probe.World.Tick}");
            foreach (var squad in probe.World.Squads.All)
            {
                if (squad.Id == probe.World.Player.Squad || !t.TryResolveNext(squad.Leader, out int lead)) continue;
                var at = t.Next[lead].Position;
                if (Vector3.Distance(at, probe.LeaderPosition) > radius) continue;
                Console.WriteLine($"  {SquadLine(probe, squad, lead)}");
            }

            foreach (var m in probe.World.Squads.Find(probe.World.Player.Squad)?.Members ?? [])
                if (t.TryResolveNext(m, out int s)) Console.WriteLine($"  player {probe.Who(s)} down={t.Cold(s)!.Medical?.Incapacitated}");

            probe.PrintMessages();
            probe.Tick(40);
        }
    }

    /// <summary>
    /// Sends the player's squad after the nearest other squad's leader within <paramref name="radius"/> each round, to start a fight, and lists the
    /// squads as <see cref="Squads"/> does.
    /// </summary>
    static void Bait(ProbeWorld probe, float radius, int rounds) => Squads(probe, radius, rounds, Chase);

    /// <summary>
    /// Orders the player's squad to the nearest other squad leader within <paramref name="radius"/>.
    /// </summary>
    static void Chase(ProbeWorld probe, float radius)
    {
        var t = probe.Characters;
        var mine = probe.World.Squads.Find(probe.World.Player.Squad)!;
        var leaders = probe.World.Squads.All
            .Where(s => s.Id != mine.Id && t.TryResolveNext(s.Leader, out _))
            .Select(s => t.Next[s.Leader.Slot].Position)
            .Where(p => Vector3.Distance(p, probe.LeaderPosition) < radius)
            .OrderBy(p => Vector3.Distance(p, probe.LeaderPosition))
            .ToList();
        if (leaders.Count > 0) probe.World.Commands.Enqueue(new MoveOrder([.. mine.Members], leaders[0]) { Tick = probe.World.Tick });
    }

    /// <summary>
    /// One squad of <see cref="Squads"/>: the leader's state and each member's task and distance from it.
    /// </summary>
    static string SquadLine(ProbeWorld probe, Squad squad, int lead)
    {
        var t = probe.Characters;
        var c = t.Cold(lead)!;
        var at = t.Next[lead].Position;
        var members = squad.Members
            .Where(m => t.TryResolveNext(m, out _))
            .Select(m => $"{(CharacterTask)t.Next[m.Slot].Task}{Down(t.Cold(m.Slot)!)}:{t.Cold(m.Slot)!.Ai?.Goal?.Task.Type}"
                + $"@{Vector3.Distance(t.Next[m.Slot].Position, at):F0}");
        return $"sq {squad.Id} '{squad.Name}' {probe.Faction(squad.Faction)} platoon={squad.PlatoonId} leader={(CharacterTask)t.Next[lead].Task} "
            + $"behaviour={c.Ai?.Behaviour} goal={c.Ai?.Goal?.Task.Type} fight={c.Ai?.FightGoal} "
            + $"target={Target(probe, lead)} package={squad.Ai?.Current?.Name} intact={squad.Ai?.Intact} town={TownLabel(squad.Ai?.InTown)} "
            + $"home={squad.HomeCentre:F0}/{squad.HomeRadius:F0} building={HomeName(probe, squad.Ai?.OwnHome ?? squad.HomeBuilding)} "
            + $"ai-home={HomeName(probe, squad.Ai?.Home)} table={squad.Ai?.BarTable} pinned={squad.Pinned} pos={at:F0} "
            + $"[{string.Join(" ", members)}]";
    }

    /// <summary>
    /// A squad's building as name and key, with the furniture its residents' nest stood round it ("+n"), "-" for none.
    /// </summary>
    static string HomeName(ProbeWorld probe, TownBuilding? home) =>
        home is null ? "-" : $"'{home.Name}'({home.Key})+{probe.World.NestBuildings.FurnitureOf(home.Key).Count}";

    /// <summary>
    /// "/dead" or "/ko" for a character down, else empty.
    /// </summary>
    static string Down(CharacterCold c) =>
        c.Medical is { Dead: true } ? "/dead"
        : c.Medical is { PlayingDead: true } ? "/playdead"
        : c.Medical is { Unconscious: true } ? "/ko"
        : c.Medical is { Crawling: true } ? "/crawl"
        : c.Medical is { StayingLow: true } ? "/low"
        : "";

    /// <summary>
    /// The name and faction of the character <paramref name="i"/> fights, or "-".
    /// </summary>
    static string Target(ProbeWorld probe, int i)
    {
        var combat = probe.World.Systems.OfType<CombatSystem>().First();
        var state = combat.StateOf(probe.Characters.IdOf(i));
        if (!state.Fighting || probe.Characters.Cold(state.TargetSlot) is not { } c) return "-";

        return $"{state.TargetSlot} '{c.Name}' {probe.Faction(c.Faction)}";
    }

    /// <summary>
    /// The task, row, source and list job the character's plan runs, or "-".
    /// </summary>
    static string Running(CharacterCold c) =>
        c.Running is { } run ? $"{run.Task}/{(int)run.Row}/{run.Source}{(run.Job >= 0 ? $"[{run.Job}]" : "")}" : "-";

    /// <summary>
    /// The name of the character <paramref name="i"/> follows by order or job and how far it is, or "-".
    /// </summary>
    static string Followed(ProbeWorld probe, int i)
    {
        var t = probe.Characters;
        if (!t.TryResolveNext(t.Cold(i)!.FollowOrder, out int f)) return "-";

        return $"'{t.Cold(f)?.Name}' gap {Vector3.Distance(t.Next[i].Position, t.Next[f].Position):F0}";
    }

    /// <summary>
    /// Orders the characters named like <paramref name="name"/> to walk to (<paramref name="x"/>, <paramref name="z"/>) at the terrain height, then
    /// watches them as <see cref="Watch"/> does.
    /// </summary>
    static void Move(ProbeWorld probe, string name, float x, float z, int rounds)
    {
        var t = probe.Characters;
        var ids = probe.Named(name).Select(t.IdOf).ToList();
        var target = new Vector3(x, probe.World.Walkability.TerrainHeight(x, z), z);
        probe.World.Commands.Enqueue(new MoveOrder(ids, target) { Tick = probe.World.Tick });
        Watch(probe, name, rounds);
    }

    /// <summary>
    /// Orders the character named like <paramref name="name"/> alone to walk to (<paramref name="x"/>, <paramref name="z"/>), then every 40 ticks,
    /// <paramref name="rounds"/> times, each of its squad mates' speed: order mode, walk mode, speed group, task, path, sneak, top speed, the
    /// information panel's run speed and current speed (#729, #841).
    /// </summary>
    static void Pace(ProbeWorld probe, string name, float x, float z, int rounds)
    {
        var t = probe.Characters;
        int walker = probe.Named(name)[0];
        var target = new Vector3(x, probe.World.Walkability.TerrainHeight(x, z), z);
        probe.World.Commands.Enqueue(new MoveOrder([t.IdOf(walker)], target) { Tick = probe.World.Tick });

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(40);
            foreach (var member in probe.World.Squads.Find(t.Cold(walker)!.SquadId)!.Members) PrintPace(probe, member.Slot);
        }
    }

    /// <summary>
    /// One character's line of <see cref="Pace"/>.
    /// </summary>
    static void PrintPace(ProbeWorld probe, int slot)
    {
        var t = probe.Characters;
        ref readonly var n = ref t.Next[slot];
        var c = t.Cold(slot)!;
        bool path = ((MoveFlags)n.Flags & MoveFlags.HasPath) != 0;
        float speed = new Vector2(n.Velocity.X, n.Velocity.Z).Length();
        bool sneak = (c.Orders & Meitou.Simulation.Player.CharacterOrders.Sneak) != 0;
        Console.WriteLine($"tick {probe.World.Tick} {c.Name,-10} order={c.RunSpeed} mode={n.Mode} group={c.SpeedGroup} task={(CharacterTask)n.Task} "
            + $"path={path} sneak={sneak} top={n.MaxSpeed:F1} panel={c.Extended.RunSpeed:F1} speed={speed:F1}");
    }

    /// <summary>
    /// The leader sneaks and is ordered to knock out the character in <paramref name="slot"/>; every 20 ticks, <paramref name="rounds"/> times, the
    /// chance shown, whether the target's spot meter on the leader is full and whether it sees the leader (what the chance reads), the leader's task
    /// and the swings rolled.
    /// </summary>
    static void Knockout(ProbeWorld probe, int slot, int rounds)
    {
        var t = probe.Characters;
        var leader = probe.World.Squads.Find(probe.World.Player.Squad)!.Leader;
        var aggro = probe.World.SystemOf<Meitou.Simulation.Aggro.AggroSystem>();
        var carry = probe.World.SystemOf<Meitou.Simulation.Carrying.CarrySystem>()!;
        t.Cold(leader.Slot)!.Orders |= Meitou.Simulation.Player.CharacterOrders.Sneak;
        Console.WriteLine($"target {probe.Who(slot)} knockable={Meitou.Simulation.Carrying.CarrySystem.CanBeKnockedOut(t.Cold(slot)!)}");
        probe.World.Commands.Enqueue(new Meitou.Simulation.Carrying.StealthKoOrder([leader], t.IdOf(slot)) { Tick = probe.World.Tick });

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(20);
            bool spotted = aggro?.Spotted(slot, leader) == true;
            bool sees = Meitou.Simulation.Carrying.CarrySystem.TargetSees(aggro, slot, leader);
            float chance = Meitou.Simulation.Carrying.CarrySystem.StealthKoChance(t.Cold(leader.Slot)!, t.Cold(slot)!, sees);
            float gap = Vector3.Distance(t.Next[leader.Slot].Position, t.Next[slot].Position);
            var task = (CharacterTask)t.Next[leader.Slot].Task;
            var targetTask = (CharacterTask)t.Next[slot].Task;
            Console.WriteLine($"tick {probe.World.Tick} leader task={task} gap={gap:F0} spotted={spotted} sees={sees} unseen={aggro?.Unseen(t, leader)} "
                + $"chance={chance:F0} target task={targetTask} senses={SensesOfLeader(probe, slot)}");
            foreach (var k in carry.TakeKnockouts()) Console.WriteLine($"  swing chance={k.Chance:F0} hit={k.Success}");
            probe.PrintMessages();
        }
    }

    /// <summary>
    /// Every 20 ticks <paramref name="rounds"/> times: the captive jobs on the player's leader (a slave watcher walking over to process it, #759)
    /// with each worker's phase, gap and how it senses the leader; <paramref name="walk"/> clears the leader's sneak first (the control run).
    /// </summary>
    static void Captors(ProbeWorld probe, int rounds, bool walk)
    {
        var t = probe.Characters;
        var leader = probe.World.Squads.Find(probe.World.Player.Squad)!.Leader;
        var captives = probe.World.SystemOf<Meitou.Simulation.Kidnap.CaptiveSystem>()!;
        if (walk) t.Cold(leader.Slot)!.Orders &= ~Meitou.Simulation.Player.CharacterOrders.Sneak;

        for (int round = 0; round < rounds; round++)
        {
            bool sneaking = (t.Cold(leader.Slot)!.Orders & Meitou.Simulation.Player.CharacterOrders.Sneak) != 0;
            Console.WriteLine($"tick {probe.World.Tick} leader {probe.Who(leader.Slot)} sneak={sneaking} jobs={captives.Jobs.Count}");
            foreach (var j in captives.Jobs)
                if (j.Captive == leader && t.TryResolveNext(j.Worker, out int w)) Console.WriteLine(CaptorLine(probe, j, w, leader.Slot));

            probe.PrintMessages();
            probe.Tick(20);
        }
    }

    /// <summary>
    /// One captive job on the leader: its kind and phase, the worker, their gap, the worker's sense entry of the leader and entry count, and
    /// whether it perceives the leader.
    /// </summary>
    static string CaptorLine(ProbeWorld probe, Meitou.Simulation.Kidnap.CaptiveJob j, int w, int leader)
    {
        var t = probe.Characters;
        float gap = Vector3.Distance(t.Next[w].Position, t.Next[leader].Position);
        int? entries = Meitou.Simulation.Bodies.CharacterFacts.Senses(probe.World, w)?.Entries.Count;
        bool perceives = Meitou.Simulation.Bodies.CharacterFacts.Perceives(probe.World, w, leader);

        return $"  {j.Kind} {j.Phase} by {probe.Who(w)} gap={gap:F0} senses={SensesOfLeader(probe, w)}/{entries} perceives={perceives}";
    }

    /// <summary>
    /// Every character within <paramref name="radius"/> of the leader with its slave state, owner faction, master squad and its squad's town,
    /// platoon and home.
    /// </summary>
    static void Slaves(ProbeWorld probe, float radius)
    {
        foreach (int i in probe.Near(probe.LeaderPosition, radius))
        {
            var c = probe.Characters.Cold(i)!;
            var squad = probe.World.Squads.Find(c.SquadId);
            Console.WriteLine($"{probe.Who(i)} slave={c.SlaveState} owner={probe.Faction(c.SlaveOwner)} master={c.SlaveMaster} in={c.InSomething} "
                + $"town={squad?.Town} platoon={squad?.PlatoonId} home={squad?.HomeBuilding?.Position} template={squad?.TemplateId}");
        }
    }

    /// <summary>
    /// The slaves within <paramref name="radius"/> of the leader every <paramref name="interval"/> ticks: task, goal, plan step, the workplace
    /// each works at (an AI slave's, or an obedient player slave's) with the gap to its marker from where the slave stands and its work range,
    /// speed, clip and carried items; then how many work, how many walk on their path, and how many of those within twice the range (#1059).
    /// </summary>
    static void SlaveWork(ProbeWorld probe, float radius, int rounds, int interval)
    {
        var slaves = probe.Near(probe.LeaderPosition, radius).Where(i => probe.Characters.Cold(i) is { SlaveState: not 0 }).ToList();
        var ai = probe.World.SystemOf<Meitou.Simulation.Ai.AiSystem>();

        for (int round = 0; round < rounds; round++)
        {
            int walking = 0, near = 0, working = 0;
            foreach (int i in slaves)
            {
                if (probe.Characters.Cold(i) is not { } c) continue;

                var n = probe.Characters.Next[i];
                var place = c.Ai?.WorkBuilding;
                float range = place is null || ai is null ? 0 : ai.WorkRangeOf(place);
                float gap = place is null || ai is null ? -1 : Flat(ai.WorkMarker(probe.World, place, n.Position), n.Position);
                bool walks = n.Task == (byte)CharacterTask.GoTo;
                if (walks) walking++;
                if (walks && gap >= 0 && gap <= 2 * range) near++;
                if (!walks && c.ActionClip is not null) working++;

                Console.WriteLine($"tick {probe.World.Tick} {i} '{c.Name}' task={(CharacterTask)n.Task} goal={c.Ai?.Goal?.Task.Type} step={c.Ai?.Step} "
                    + $"workplace={place?.Position} gap={gap:F0} range={range:F0} speed={n.Velocity.Length():F1} clip={c.ActionClip} in={c.InSomething} "
                    + $"items={c.Inventory?.Items.Sum(it => it.Quantity)} at={n.Position}");
            }

            Console.WriteLine($"tick {probe.World.Tick} working {working}, walking {walking} ({near} within twice the range) of {slaves.Count}");
            probe.Tick(interval);
        }
    }

    /// <summary>
    /// The flat distance between two points.
    /// </summary>
    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// Recruits the first character named like <paramref name="name"/> into the player's squad, then unloads the save's platoon it was made from
    /// and lists that platoon's members: one not gone would be made again when the platoon comes back (#701).
    /// </summary>
    static void Recruit(ProbeWorld probe, string name)
    {
        var world = probe.World;
        if (probe.Named(name) is not [int slot, ..]) { Console.WriteLine($"nobody named {name}"); return; }
        var cold = probe.Characters.Cold(slot)!;
        var saved = cold.Save is { } link ? world.Saved?.Platoons.FirstOrDefault(sp => sp.Name == link.PlatoonName) : null;
        Console.WriteLine($"recruiting {probe.Who(slot)} from {saved?.Name ?? "no saved platoon"}");
        world.Systems.OfType<DialogueSystem>().First().JoinPlayer(world, slot, cold);
        if (saved is null) return;

        SavedCharacters.Store(world, saved, saved.Anchor);
        foreach (var m in saved.Members)
            Console.WriteLine($"  member {m.Slot} {probe.Db.Find(m.Source.RecordId)?.Name ?? m.Source.RecordId} gone={m.Gone} dead={m.Dead}");
    }

    /// <summary>
    /// The unique-character table (entries whose record name contains <paramref name="name"/>, all when null): claimed, state, player flag and
    /// handle, then every character in the world made from that record with its squad, platoon and template, so a duplicated unique shows twice.
    /// </summary>
    static void Uniques(ProbeWorld probe, string? name)
    {
        var holders = UniqueHolders(probe);
        foreach (var (id, e) in probe.World.Uniques.All)
        {
            string recordName = probe.Db.Find(id)?.Name ?? id;
            if (name is not null && !recordName.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
            Console.WriteLine($"{recordName} ({id}) claimed={e.Claimed} state={e.State} player={e.Player} handle={e.Handle} saved={e.SavedHandle}");
            foreach (int i in holders.GetValueOrDefault(id) ?? []) Console.WriteLine("  " + UniqueHolder(probe, i));
        }
    }

    /// <summary>
    /// The slots of the characters in the world by CHARACTER record id.
    /// </summary>
    static Dictionary<string, List<int>> UniqueHolders(ProbeWorld probe)
    {
        var holders = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < probe.Characters.HighWater; i++)
        {
            if (!probe.Characters.Next[i].Alive || probe.Characters.Cold(i) is not { } c) continue;
            if (!holders.TryGetValue(c.RecordId, out var list)) holders[c.RecordId] = list = [];
            list.Add(i);
        }

        return holders;
    }

    /// <summary>
    /// One line for a character holding a unique record: who, its squad's platoon and template, and the character id.
    /// </summary>
    static string UniqueHolder(ProbeWorld probe, int i)
    {
        var c = probe.Characters.Cold(i)!;
        var squad = probe.World.Squads.Find(c.SquadId);
        return $"{probe.Who(i)} id={probe.Characters.IdOf(i)} platoon={squad?.PlatoonId} template={squad?.TemplateId} town={squad?.Town}";
    }

    /// <summary>
    /// The characters named like <paramref name="name"/> with their slave state, owner, shaven head and every item they carry (section, locked).
    /// </summary>
    static void Kit(ProbeWorld probe, string name)
    {
        foreach (int i in probe.Named(name))
        {
            var c = probe.Characters.Cold(i)!;
            Console.WriteLine($"{probe.Who(i)} slave={c.SlaveState} owner={probe.Faction(c.SlaveOwner)} master={c.SlaveMaster} shaved={c.Shaved} "
                + $"in={c.InSomething} bandage=[{string.Join(" ", c.Medical?.PartSpan.ToArray().Select(p => $"{p.Bandage:F0}/{p.Flesh:F0}") ?? [])}]");
            foreach (var item in c.Inventory?.All() ?? [])
                Console.WriteLine($"  {item.Record} {item.Type} section={item.Section} locked={item.LockedOn} lock={item.Lock is not null} uniform={item.Uniform}");
        }
    }

    /// <summary>
    /// The fixtures within 300 units (on the ground plane) of the first character named like <paramref name="name"/>, with their owners and
    /// occupants; a container also with its lock, grid and items. With <paramref name="carrier"/>, also the cage the first character named like
    /// it would take a captive lifted there to.
    /// </summary>
    static void Cages(ProbeWorld probe, string name, string? carrier)
    {
        int who = probe.Named(name)[0];
        var c = probe.Characters.Cold(who)!;
        var at = probe.Characters.Next[who].Position;
        Console.WriteLine($"{probe.Who(who)} inWhat={c.InWhat} inSomething={c.InSomething}");

        foreach (var f in probe.World.Fixtures.All.Where(f => Vector2.Distance(new(f.Position.X, f.Position.Z), new(at.X, at.Z)) < 300))
        {
            Console.WriteLine($"fixture {f.Kind} {f.Id} record={f.RecordId} at {f.Position:F1} owner={FactionName(probe, f.Owner)} "
                + $"occupant={Occupant(probe, f)} designation={probe.World.Fixtures.RecordOf(f.Building)?.Designation}");
            if (f.Kind == FixtureKind.Container) Container(probe, f);
            if (f.Kind == FixtureKind.Door) Door(probe, f);
        }

        if (carrier is not null) CarrierCage(probe, carrier, at);
    }

    /// <summary>
    /// The cage the first character named like <paramref name="carrier"/> would take a captive lifted at <paramref name="at"/> to: the cage
    /// finder over its town's candidates (docs/game/economy.md 11.7), with the cage's owner and how far it is.
    /// </summary>
    static void CarrierCage(ProbeWorld probe, string carrier, Vector3 at)
    {
        int g = probe.Named(carrier)[0];
        var gc = probe.Characters.Cold(g)!;
        var fixtures = probe.World.Fixtures;
        var candidate = fixtures.CageCandidates(probe.World, probe.Data, gc, at);
        var cage = fixtures.FindCage(probe.World, gc, at, FixtureRegistry.HomeOf(probe.World, gc), f => !candidate(f));
        string choice = cage is null
            ? "none"
            : $"{cage.Id} at {cage.Position:F1} owner={FactionName(probe, cage.Owner)} distance={Vector3.Distance(cage.Position, at):F0}";
        Console.WriteLine($"{probe.Who(g)} lifting at {at:F1} cages in: {choice}");
    }

    /// <summary>
    /// A faction's name; "-" for none.
    /// </summary>
    static string FactionName(ProbeWorld probe, int faction) =>
        faction >= 0 && faction < probe.Data.Factions.Count ? probe.Data.Factions[faction].Name : "-";

    /// <summary>
    /// A door fixture's motion, lock and the flags that decide them; a gate's also with the gate codes it joins and its gate state.
    /// </summary>
    static void Door(ProbeWorld probe, Fixture f)
    {
        Console.WriteLine($"  door motion={f.Motion} open={f.OpenAmount:F2} progress={f.DoorProgress:F3} broken={f.DoorBroken} gate={f.IsGate} wantsLock={f.WantsLock} "
            + $"restored={f.Restored} lock={f.Lock?.Level} locked={f.Lock?.Locked} effective={f.Lock?.EffectivelyLocked}");
        if (probe.World.SystemOf<LockSystem>()?.Regions is not { } regions) return;

        var links = regions.Gates.Where(g => g.Building == f.Building).Select(g => string.Join("|", g.Codes));
        Console.WriteLine($"  gate codes=[{string.Join(" ", links)}] state={LockSystem.GateState(probe.World.Fixtures, f.Building)}");
    }

    /// <summary>
    /// The bed each character named like <paramref name="name"/> lies in: its record, yaw and use node yaws, the lie spot, the bed's tilt and lean
    /// and the sleeper's own place and yaw as loaded, in degrees (#718: a sleeper lying across a one-node bed; #1420: a tilted house's beds).
    /// </summary>
    static void Sleeper(ProbeWorld probe, string name)
    {
        foreach (int who in probe.Named(name)) Sleeper(probe, who);
    }

    /// <summary>
    /// One sleeper's bed: as <see cref="Sleeper(ProbeWorld, string)"/>.
    /// </summary>
    static void Sleeper(ProbeWorld probe, int who)
    {
        var c = probe.Characters.Cold(who)!;
        var me = probe.Characters.Next[who];
        Console.WriteLine($"{probe.Who(who)} inWhat={c.InWhat} at {me.Position:F1} yaw={Degrees(me.Yaw):F1}");

        // a player-built bed registers on the first tick, which may also see its sleeper's jobs get it up
        string? what = c.InWhat;
        if (what is not null && probe.World.Fixtures.Find(what) is null) probe.Tick(1);
        if (what is null || probe.World.Fixtures.Find(what) is not { Kind: FixtureKind.Bed } bed) return;

        bool borrow = probe.World.BedNodeFix;
        var nodes = string.Join(", ", bed.Bed.NodesFor(borrow)?.Select(n => $"{n.At:F1} yaw {Degrees(n.Yaw):F1}") ?? []);
        var (spot, yaw) = FixtureRegistry.LieSpot(bed, me.Position, probe.World.GameHours, borrow);
        Console.WriteLine($"bed {bed.Id} '{probe.Db.Find(bed.RecordId)?.Name}' at {bed.Position:F1} marker={bed.Marker:F1} yaw={Degrees(bed.Yaw):F1} "
            + $"clip={bed.Bed.Clip} nodes=[{nodes}] lent={bed.Bed.Nodes is null && bed.Bed.LentNodes is not null}");
        float up = bed.Rotation is { } whole ? Vector3.Transform(Vector3.UnitY, whole).Y : 1;
        Console.WriteLine($"lie spot {spot:F1} yaw={Degrees(yaw):F1} tilt={Degrees(MathF.Acos(Math.Clamp(up, -1, 1))):F1} "
            + $"lean={FixtureRegistry.LeanOf(bed)?.ToString() ?? "none"}");
    }

    /// <summary>
    /// Radians as degrees.
    /// </summary>
    static float Degrees(float radians) => radians * 180 / MathF.PI;

    /// <summary>
    /// A container fixture's record name, owner with its faction's lock level and spread, lock, storage fields and what it holds.
    /// </summary>
    static void Container(ProbeWorld probe, Fixture f)
    {
        var r = probe.Db.Find(f.RecordId);
        var owner = f.Owner >= 0 && f.Owner < probe.Data.Factions.Count ? probe.Data.Factions[f.Owner] : null;
        Console.WriteLine($"  '{r?.Name}' owner={probe.Faction(f.Owner)} ({owner?.DoorsLockLevel} +- {owner?.LockLevelRandom}) lock={f.Lock?.Level} "
            + $"locked={f.Lock?.Locked} units={f.Contents?.Items.Sum(i => i.Quantity)} "
            + $"grid={f.Contents?.Width}x{f.Contents?.Height} typeLimit={r?.GetInt("itemtype limit", 4)} "
            + $"limited={r?.GetReferences("limit inventory").Count}");
        foreach (var it in f.Contents?.Items ?? [])
            Console.WriteLine($"    {it.Quantity} x {it.Name} ({it.Record}) at {it.X},{it.Y} size {it.Width}x{it.Height}");
    }

    /// <summary>
    /// Orders the first character named like <paramref name="name"/> to cut or break the lock of <paramref name="fixture"/> (by id; none: its own
    /// cage's, for a prisoner) and follows it for <paramref name="rounds"/> rounds of 20 ticks.
    /// </summary>
    static void Force(ProbeWorld probe, string name, LockForce force, string? fixture = null, int rounds = 6)
    {
        int who = probe.Named(name)[0];
        var c = probe.Characters.Cold(who)!;
        var cage = probe.World.Fixtures.Find(fixture ?? c.InWhat!)!;
        Console.WriteLine($"{cage.Kind} {cage.Id} owner={cage.Owner} lock={cage.Lock?.Level} locked={cage.Lock?.EffectivelyLocked} "
            + $"tool={Lockpicking.BestTool(c)?.Name}");
        probe.World.Commands.Enqueue(new ForceLockOrder([probe.Characters.IdOf(who)], cage.Id, force) { Tick = probe.World.Tick });

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(20);
            Console.WriteLine($"tick {probe.World.Tick} {probe.Who(who)} forcing={c.ForcingLock} locked={cage.Lock?.EffectivelyLocked} "
                + $"hardness={cage.Lock?.Hardness:F2} in={c.InSomething}");
            probe.PrintMessages();
        }
    }

    /// <summary>
    /// Gives the player's squad Set Free (110) on the first caged character named like <paramref name="name"/> and follows it: the cage's owner and
    /// lock, the prisoner's hold and whether the order's conscious test passes, and the player characters walking to free it.
    /// <paramref name="unlocked"/> opens the cage's lock first.
    /// </summary>
    static void Free(ProbeWorld probe, string name, int rounds, bool unlocked)
    {
        var t = probe.Characters;
        int who = probe.Named(name).First(i => t.Cold(i) is { IsImprisoned: true });
        var c = t.Cold(who)!;
        var cage = probe.World.Fixtures.Find(c.InWhat!)!;
        var squad = Enumerable.Range(0, t.HighWater).Where(i => t.Next[i].Alive && t.Cold(i) is { IsPlayer: true }).Select(t.IdOf).ToArray();
        if (unlocked && cage.Lock is { } cageLock) cageLock.Locked = false;
        probe.World.Commands.Enqueue(new SetFreeOrder(squad, t.IdOf(who)) { Tick = probe.World.Tick });

        for (int round = 0; round <= rounds; round++)
        {
            Console.WriteLine($"tick {probe.World.Tick} {probe.Who(who)} in={c.InSomething} "
                + $"conscious={Meitou.Simulation.Bodies.CharacterFacts.Conscious(c)} animal={SquadRegistry.IsAnimal(c)} "
                + $"cage {cage.Id} owner={FactionName(probe, cage.Owner)} locked={cage.Lock?.EffectivelyLocked}");
            foreach (int p in Enumerable.Range(0, t.HighWater).Where(i => t.Next[i].Alive && t.Cold(i) is { IsPlayer: true }))
                Console.WriteLine($"  {probe.Who(p)} row={t.Cold(p)!.Running?.Row} freeing={!t.Cold(p)!.Freeing.IsNone}");

            probe.PrintMessages();
            probe.Tick(5);
        }
    }

    /// <summary>
    /// The caged character <paramref name="name"/> (a name, or <c>#slot</c>) is let out at once as the player's leader's Set Free lets it out
    /// (<see cref="LockSystem.FreeBy"/>), then every 5 ticks, <paramref name="rounds"/> times, its task, hold, slave state, obedience, freed mark,
    /// role, master, its squad's package and mission target, and its goal (#1575).
    /// </summary>
    static void Release(ProbeWorld probe, string name, int rounds)
    {
        var t = probe.Characters;
        int who = name.StartsWith('#') ? int.Parse(name[1..]) : probe.Named(name).First(i => t.Cold(i) is { IsImprisoned: true });
        var c = t.Cold(who)!;
        int leader = probe.World.Squads.Find(probe.World.Player.Squad)!.Leader.Slot;
        bool freed = LockSystem.FreeBy(probe.World, t.IdOf(leader), probe.World.Player.Faction, t.IdOf(who), probe.World.SystemOf<CrimeSystem>());
        Console.WriteLine($"freed={freed} hours={probe.World.GameHours:F2}");

        for (int round = 0; round <= rounds; round++)
        {
            Console.WriteLine($"tick {probe.World.Tick} {probe.Who(who)} in={c.InSomething} inWhat={c.InWhat} slave={c.SlaveState} "
                + $"lost={c.ObedienceLost} freed={c.Freed} squad={c.SquadId} role={c.Role} master={c.SlaveMaster} "
                + $"package={c.Ai?.Squad.Ai?.Current?.Name} mission={c.Ai?.Squad.Ai?.MissionTarget} goal={c.Ai?.Goal?.Task.Type} row={c.Running?.Row}");
            probe.PrintMessages();
            probe.Tick(5);
        }
    }

    /// <summary>
    /// A fixture's occupant's name and position, or "-".
    /// </summary>
    static string Occupant(ProbeWorld probe, Fixture f) =>
        probe.Characters.TryResolveNext(f.Occupant, out int o) ? $"{probe.Characters.Cold(o)!.Name} {probe.Characters.Next[o].Position:F1}" : "-";

    /// <summary>
    /// Orders the first player character carrying someone to put them in a cage (<paramref name="cage"/> by id, else the order's choice) and
    /// follows it for 600 ticks.
    /// </summary>
    static void PutInCage(ProbeWorld probe, string? cage)
    {
        var t = probe.Characters;
        int carrier = Enumerable.Range(0, t.HighWater).First(i => t.Next[i].Alive && t.Cold(i) is { IsPlayer: true, Carrying.IsNone: false });
        probe.World.Commands.Enqueue(new PutInCageOrder([t.IdOf(carrier)]) { Tick = probe.World.Tick, Cage = cage });

        for (int round = 0; round < 30; round++)
        {
            Console.WriteLine($"tick {probe.World.Tick} {probe.Who(carrier)} carrying={t.Cold(carrier)!.Carrying}");
            probe.PrintMessages();
            probe.Tick(20);
        }
    }

    /// <summary>
    /// The player's squad leader is put in the cage <paramref name="cage"/>, sneaks and gets out, then walks to <paramref name="walk"/> (X, Z on
    /// its floor) when given (#776: police at an unseen escapee); then every <paramref name="interval"/> ticks, <paramref name="rounds"/> times,
    /// its crime line and each NPC within 600 that sees it, has spotted it or fights it (<see cref="EscapeWatcher"/>).
    /// </summary>
    static void Escape(ProbeWorld probe, string cage, int rounds, int interval, Vector3? walk)
    {
        var t = probe.Characters;
        int leader = probe.World.Squads.Find(probe.World.Player.Squad)!.Leader.Slot;
        var id = t.IdOf(leader);
        var fixture = probe.World.Fixtures.Find(cage)!;
        bool caged = probe.World.Fixtures.Imprison(probe.World, id, fixture);
        Console.WriteLine($"imprison={caged} {fixture.Id} owner={probe.Faction(fixture.Owner)} at {fixture.Position:F1}");
        probe.Tick(100);

        if (fixture.Lock is { } lockState) lockState.Locked = false;
        t.Cold(leader)!.Orders |= Meitou.Simulation.Player.CharacterOrders.Sneak;
        probe.World.Commands.Enqueue(new GetOutOrder([id]) { Tick = probe.World.Tick });
        if (walk is { } to)
        {
            probe.Tick(20);
            var onFloor = new Vector3(to.X, t.Next[leader].Position.Y, to.Z);
            probe.World.Commands.Enqueue(new MoveOrder([id], onFloor) { Tick = probe.World.Tick });
        }

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(interval);
            EscapeRound(probe, leader);
        }
    }

    /// <summary>
    /// One round of <see cref="Escape"/>: the escapee's line, then its watchers'.
    /// </summary>
    static void EscapeRound(ProbeWorld probe, int leader)
    {
        var t = probe.Characters;
        var sight = probe.World.Sight;
        var memory = probe.World.Systems.OfType<DialogueSystem>().FirstOrDefault()?.Memory;
        var at = t.Next[leader].Position;
        var c = t.Cold(leader)!;
        Console.WriteLine($"tick {probe.World.Tick} {probe.Who(leader)} {Held(c)} escaped={c.Escaped} place={sight.PlaceOf(leader)} "
            + $"floor={sight.FloorOf(leader, at)} {CrimeLine(probe, memory, leader)}");

        foreach (int i in probe.Near(at, 600))
        {
            if (i != leader && EscapeWatcher(probe, i, leader) is { } line) Console.WriteLine("  " + line);
        }
        probe.PrintMessages();
    }

    /// <summary>
    /// An NPC in slot <paramref name="i"/> as it watches the escapee: its place, floor, plain sight factor, spot meter and goal, and when it fights
    /// the escapee what may hold it in place and its fight state; null when it neither sees, has spotted nor fights it.
    /// </summary>
    static string? EscapeWatcher(ProbeWorld probe, int i, int leader)
    {
        var t = probe.Characters;
        if (t.Cold(i) is not { IsPlayer: false } w) return null;
        var sight = probe.World.Sight;
        var aggro = probe.World.Systems.OfType<Meitou.Simulation.Aggro.AggroSystem>().First();
        var state = probe.World.Systems.OfType<CombatSystem>().First().StateOf(t.IdOf(i));
        float plain = sight.Sees(i, leader, t.Next[i].Position, t.Next[leader].Position, 600);
        bool spotted = aggro.Spotted(i, t.IdOf(leader));
        bool fights = state.Fighting && state.TargetSlot == leader;
        if (plain <= 0 && !spotted && !fights) return null;

        string fight = fights ? $" {Held(w)} {FightLine(state)}" : "";
        return $"{probe.Who(i)} place={sight.PlaceOf(i)} floor={sight.FloorOf(i, t.Next[i].Position)} sees={plain:F2} spotted={spotted} "
            + $"goal={w.Ai?.Goal?.Task.Type} row={w.Running?.Row}{fight}";
    }

    /// <summary>
    /// What may hold a character in place: its held state, behaviour, seat clip and path (length and end).
    /// </summary>
    static string Held(CharacterCold c)
    {
        string end = c.Path.Length > 0 ? c.Path[^1].ToString("F0") : "-";
        return $"held={c.InSomething} behaviour={c.Ai?.Behaviour} sit={c.Ai?.SitClip} path={c.Path.Length}->{end}";
    }

    /// <summary>
    /// Whether the characters named like <paramref name="name"/> can be talked to (by anyone, and by the nearest player character) and the roots
    /// of their talk event; with an event <paramref name="ev"/> (the talk event too), its roots with every line's conditions and effects.
    /// </summary>
    static void Talk(ProbeWorld probe, string name, int? ev)
    {
        var t = probe.Characters;
        var dialogue = probe.World.Systems.OfType<DialogueSystem>().First();
        foreach (int i in probe.Named(name))
        {
            int talker = Enumerable.Range(0, t.HighWater)
                .Where(j => t.Next[j].Alive && t.Cold(j) is { IsPlayer: true })
                .MinBy(j => Vector3.Distance(t.Next[j].Position, t.Next[i].Position));
            Console.WriteLine($"{probe.Who(i)} record={t.Cold(i)!.RecordId} canTalk={dialogue.CanTalk(probe.World, i)} "
                + $"withTalker={dialogue.CanTalk(probe.World, i, t.IdOf(talker))} talker={t.Cold(talker)!.Name}");
            Console.WriteLine("  talk roots: " + string.Join(", ", dialogue.SetOf(probe.World, i).For(1).Select(r => r.ToString())));
            if (ev is not { } shown) continue;

            var seen = new HashSet<DialogueNode>();
            foreach (var root in dialogue.SetOf(probe.World, i).For(shown)) PrintLines(root, 1, seen);
        }
    }

    /// <summary>
    /// The player character nearest a character named like <paramref name="name"/> is ordered to talk to it; up to 60 s for the conversation
    /// to open, then each line said with its choices, clicking <paramref name="choices"/> in turn (#737: a caged prisoner's talk).
    /// </summary>
    internal static void Converse(ProbeWorld probe, string name, List<int> choices)
    {
        var t = probe.Characters;
        var players = Enumerable.Range(0, t.HighWater).Where(j => t.Next[j].Alive && t.Cold(j) is { IsPlayer: true }).ToList();
        var (talker, npc) = probe.Named(name)
            .SelectMany(n => players.Select(p => (p, n)))
            .MinBy(pair => Vector3.Distance(t.Next[pair.p].Position, t.Next[pair.n].Position));
        Console.WriteLine($"{probe.Who(talker)} talks to {probe.Who(npc)}");
        probe.World.Commands.Enqueue(new TalkOrder(t.IdOf(talker), t.IdOf(npc)) { Tick = probe.World.Tick });

        var dialogue = probe.World.Systems.OfType<DialogueSystem>().First();
        for (int waited = 0; dialogue.PublishConversation() is null && waited < 60 * 40; waited += 20) probe.Tick(20);
        PrintTalk(probe.World);
        foreach (int choice in choices.Prepend(-1))
        {
            if (choice >= 0)
            {
                probe.World.Commands.Enqueue(new DialogueChoice(choice) { Tick = probe.World.Tick });
                probe.Tick(1);
            }
            if (dialogue.PublishConversation() is not { } view) break;

            Console.WriteLine($"tick {probe.World.Tick} {view.SpeakerName}: {view.Text}");
            Console.WriteLine("  choices: " + string.Join(" | ", view.Choices.Select((text, i) => $"{i} {text}")));
        }

        Console.WriteLine($"open={dialogue.PublishConversation() is not null} gap={Vector3.Distance(t.Next[talker].Position, t.Next[npc].Position):F0} "
            + $"{probe.Who(npc)} player={t.Cold(npc)!.IsPlayer}");
        PrintRequest(probe, dialogue.PublishRequest());
        probe.PrintMessages();
    }

    /// <summary>
    /// The talk lines and bubbles said since the last call, and the dialogue log's talk, say and bubble entries (a Talk that ends at once shows no
    /// window, only its bubble).
    /// </summary>
    internal static void PrintTalk(World world)
    {
        foreach (var line in world.TakeSaid()) Console.WriteLine($"  SAID {line.Owner}: {line.Text}");
        foreach (string line in world.DialogueLines.Take()) Console.WriteLine($"  LOG {line}");
    }

    /// <summary>
    /// The host request a conversation left (the editor it opens) with the look of the character it edits: the records the editor drafts from.
    /// </summary>
    static void PrintRequest(ProbeWorld probe, DialogueRequest? request)
    {
        if (request is null) return;

        var t = probe.Characters;
        var look = t.TryResolveNext(request.Player, out int slot) ? t.Cold(slot)?.Appearance : null;
        Console.WriteLine($"request #{request.Id} {request.Kind} player={request.Player} npc={request.Npc} look={look is not null} "
            + $"loadoutRecord={look?.Loadout?.Appearance.Record?.StringId ?? "-"} bodyRecord={look?.Body?.Record?.StringId ?? "-"} "
            + $"character={look?.Character?.StringId ?? "-"}");
    }

    /// <summary>
    /// A dialogue node and the lines under it: id, conditions (condition, compare, who, value), effects (action:value) and the first text.
    /// </summary>
    static void PrintLines(DialogueNode node, int depth, HashSet<DialogueNode> seen)
    {
        if (!seen.Add(node)) return;

        string conditions = string.Join(" ", node.Conditions.Select(c => $"C{c.Condition}/{c.CompareBy}/{c.Who}/{c.Value}"));
        string effects = string.Join(" ", node.Effects.Select(e => $"DA{e.Action}:{e.Value}"));
        string text = node.Texts.Count > 0 ? node.Texts[0] : "";
        Console.WriteLine($"{new string(' ', depth * 2)}{node.StringId} [{conditions}] [{effects}] {text}");
        foreach (var child in node.Children) PrintLines(child, depth + 1, seen);
    }

    /// <summary>
    /// The storages within <paramref name="radius"/> of the first character named like <paramref name="name"/>: their type limit, grid and items,
    /// each with whether the storage accepts it.
    /// </summary>
    static void Storage(ProbeWorld probe, string name, float radius)
    {
        var at = probe.Characters.Next[probe.Named(name)[0]].Position;
        foreach (var site in probe.World.Buildings.All.Where(b => Vector3.Distance(b.Position, at) < radius))
        {
            if (probe.World.Machines.Find(site.Id) is not { Storage: { } grid } m) continue;

            Console.WriteLine($"storage {site.Id} record={site.Record} '{probe.Db.Find(site.Record)?.Name}' typeLimit={m.Data.ItemTypeLimit} "
                + $"limit=[{string.Join(",", m.Data.StorageLimit)}] grid={grid.Width}x{grid.Height} items={grid.Items.Count}");
            foreach (var it in grid.Items)
            {
                Console.WriteLine($"  {it.Name} record={it.Record} type={it.Type} at {it.X},{it.Y} size {it.Width}x{it.Height} quantity={it.Quantity} "
                    + $"accepts={m.Data.Accepts(it.Record, it.Type)}");
            }
        }
    }

    /// <summary>
    /// The containers within <paramref name="radius"/> of the leader (<see cref="ContainerLines"/>), again after <paramref name="more"/> more ticks
    /// when above 0 (the host's published lock state read before them, as each frame does); then each home's squad with its template's vendor lists
    /// and, for a building shop, its trader window as it would open now.
    /// </summary>
    static void Containers(ProbeWorld probe, float radius, int more)
    {
        var world = probe.World;
        ContainerLines(probe, radius);

        if (more > 0)
        {
            probe.Tick(more);
            Console.WriteLine($"-- after {more} more ticks");
            ContainerLines(probe, radius);
        }

        foreach (var q in world.Squads.All.Where(q => q.HomeBuilding is { } h && Vector3.Distance(h.Position, probe.LeaderPosition) < radius))
        {
            string shop = q.Shop is { } s ? $"{s.Stock.Items.Count} items, fills={s.Fills} restock={s.NextRestockTick}" : "none";
            Console.WriteLine($"home {q.HomeBuilding!.Key} squad {q.Id} '{q.Name}' template={q.TemplateId} members={q.Members.Count} "
                + $"shop={shop} tick={world.Tick}");
            VendorLists(probe, q.TemplateId);
            if (q.Shop is { Building: not null } open) ShopWindow(probe, open);
        }
    }

    /// <summary>
    /// The containers within <paramref name="radius"/> of the leader: building, record, lock (its own state and as published to the host), own
    /// items, and the building shop whose stock container each is, with the size its trader window starts at and its restock.
    /// </summary>
    static void ContainerLines(ProbeWorld probe, float radius)
    {
        var world = probe.World;

        foreach (var f in world.Fixtures.All.Where(f => f.Contents is not null && Vector3.Distance(f.Position, probe.LeaderPosition) < radius))
        {
            var spot = world.Fixtures.ContainerSpots.FirstOrDefault(c => c.Id == f.Id);
            Console.WriteLine($"container {f.Id} building={f.Building} '{probe.Db.Find(f.RecordId)?.Name}' at {f.Position:F0} "
                + $"locked={f.Lock?.Locked} level={f.Lock?.Level} broken={f.Lock?.Broken} effective={f.Lock?.EffectivelyLocked} "
                + $"published={spot?.Locked} owner={f.Owner} own={f.Contents!.Items.Count}");
            foreach (var it in f.Contents.Items)
                Console.WriteLine($"    {it.Name} x{it.Quantity} ({it.Type}){(it.Unique ? " unique" : "")}");

            foreach (var q in world.Squads.All)
            {
                if (q.Shop is not { } shop || shop.Building != f.Building || !shop.Holds(f.Id)) continue;

                var (columns, rows) = shop.ViewSize;
                Console.WriteLine($"  stock container of squad {q.Id} '{q.Name}' template={q.TemplateId} window={columns}x{rows} "
                    + $"fills={shop.Fills} restock={shop.NextRestockTick} tick={world.Tick} interior shown={q.HomeInteriorShown}");
            }
        }
    }

    /// <summary>
    /// The building shop's trader window as it would open now: each item's cell, top row first.
    /// </summary>
    static void ShopWindow(ProbeWorld probe, Meitou.Simulation.Trading.Shop shop)
    {
        var boxes = new List<Meitou.Simulation.Trading.StockBox>();

        foreach (var id in shop.Containers)
        {
            if (probe.World.Fixtures.Find(id) is not { Contents: not null } f || probe.Db.Find(f.RecordId) is not { } r)
                continue;

            boxes.Add(new Meitou.Simulation.Trading.StockBox(f, Meitou.Data.Gameplay.Construction.MachineData.From(probe.Db, r)));
        }

        shop.View.Build(probe.World, shop, boxes);
        Console.WriteLine($"  window {shop.Stock.Width}x{shop.Stock.Height}:");
        foreach (var it in shop.Stock.Items.OrderBy(i => i.Y).ThenBy(i => i.X))
            Console.WriteLine($"    row {it.Y} col {it.X} {it.Name} x{it.Quantity} ({it.Width}x{it.Height})");
    }

    /// <summary>
    /// A squad template's stock fields and vendor lists: each list's weight, entry count and money roll.
    /// </summary>
    static void VendorLists(ProbeWorld probe, string templateId)
    {
        if (probe.Db.Find(templateId) is not { } record || Meitou.Data.Gameplay.SquadTemplate.From(record) is not { } template) return;

        Console.WriteLine($"  fill={template.VendorsFillTotalAmount} refresh={template.VendorsRefreshTime}h trader={template.IsTrader}");

        foreach (var link in template.Vendors)
        {
            var list = probe.Db.Find(link.Id) is { } r ? Meitou.Data.Gameplay.Economy.VendorList.From(probe.Db, r) : null;
            Console.WriteLine($"  vendors {link.Id} '{list?.Name}' v0={link.V0} entries={list?.Entries.Count} money={list?.MoneyItemProb}");
            foreach (var e in list?.Entries ?? [])
                Console.WriteLine($"    {e.Id} '{probe.Db.Find(e.Id)?.Name}' {e.Type} weight={e.Weight}");
        }
    }

    /// <summary>
    /// The trader window of the building shop of the squad named <paramref name="squad"/> (a part of its name) as a trade opening builds it: its
    /// size, each item with its cell, footprint and quantity, and the grid as text (a letter per item, '.' a free cell).
    /// </summary>
    static void ShopGrid(ProbeWorld probe, string squad)
    {
        var world = probe.World;
        var q = world.Squads.All.FirstOrDefault(s => s.Shop?.Building is not null && s.Name.Contains(squad, StringComparison.OrdinalIgnoreCase));
        if (q?.Shop is not { } shop)
        {
            Console.WriteLine($"no building shop squad named '{squad}'");
            return;
        }

        var boxes = shop.Containers
            .Select(id => world.Fixtures.Find(id))
            .Where(f => f?.Contents is not null)
            .Select(f => new Meitou.Simulation.Trading.StockBox(f!, null))
            .ToList();
        shop.View.Build(world, shop, boxes);

        var grid = shop.Stock;
        Console.WriteLine($"squad {q.Id} '{q.Name}' window starts {shop.ViewSize.Columns}x{shop.ViewSize.Rows}, built {grid.Width}x{grid.Height}, "
            + $"{grid.Items.Count} items from {boxes.Count} containers");
        for (int k = 0; k < grid.Items.Count; k++)
        {
            var it = grid.Items[k];
            Console.WriteLine($"  {Letter(k)} {it.Name} record={it.Record} type={it.Type} at {it.X},{it.Y} size {it.Width}x{it.Height} "
                + $"quantity={it.Quantity} limit={grid.LimitOf(it)}");
        }

        PrintGrid(grid);
        shop.View.Drop(shop);
    }

    /// <summary>
    /// The grid's main section as text, a row per line: each item's cells its letter (<see cref="Letter"/>), a free cell '.'.
    /// </summary>
    static void PrintGrid(Meitou.Simulation.Items.Inventory grid)
    {
        var rows = new char[grid.Height][];
        for (int y = 0; y < grid.Height; y++) rows[y] = new string('.', grid.Width).ToCharArray();

        for (int k = 0; k < grid.Items.Count; k++)
        {
            var it = grid.Items[k];
            for (int y = it.Y; y < Math.Min(grid.Height, it.Y + it.Height); y++)
                for (int x = it.X; x < Math.Min(grid.Width, it.X + it.Width); x++) rows[y][x] = Letter(k);
        }

        int last = Array.FindLastIndex(rows, r => r.Any(c => c != '.'));
        for (int y = 0; y <= Math.Min(grid.Height - 1, last + 2); y++) Console.WriteLine($"  {y,3} {new string(rows[y])}");
    }

    /// <summary>
    /// The letter an item's cells show in <see cref="PrintGrid"/>.
    /// </summary>
    static char Letter(int k) =>
        k < 26 ? (char)('a' + k)
        : k < 52 ? (char)('A' + k - 26)
        : '#';

    /// <summary>
    /// The player's buildings within <paramref name="radius"/> of the leader: id, record, position, floor, the building they stand in and whether
    /// they are complete.
    /// </summary>
    static void Sites(ProbeWorld probe, float radius)
    {
        foreach (var site in probe.World.Buildings.All.Where(b => Vector3.Distance(b.Position, probe.LeaderPosition) < radius))
        {
            Console.WriteLine($"site {site.Id} '{site.Name}' at {site.Position:F1} floor={site.Floor} parent={site.Parent} complete={site.Complete} "
                + $"level={site.LevelPlacement is not null} town={site.Town}");
            var m = probe.World.Machines.Find(site.Id);
            if (m is not null) Console.WriteLine($"  {MachineLine(m)}");
            if (m?.Craft is not null) CraftRows(probe, site.Id);
        }
    }

    /// <summary>
    /// A crafting bench's ITEMS rows as the Craft tab lists them (listed, best level first), with how many options the bench publishes.
    /// </summary>
    static void CraftRows(ProbeWorld probe, string site)
    {
        if (probe.World.SystemOf<Meitou.Simulation.Production.ProductionSystem>() is not { } production) return;

        var options = production.CraftOptions(probe.World, site);
        var rows = options
            .Where(o => o.Listed)
            .OrderBy(o => o.Kind)
            .ThenByDescending(o => o.Level)
            .ThenBy(o => o.Name, StringComparer.Ordinal)
            .Select(o => o.Unlocked ? o.Name : o.Name + " (locked)");
        Console.WriteLine($"  items {options.Count(o => o.Listed)} of {options.Count}: {string.Join(", ", rows)}");
    }

    /// <summary>
    /// The save's platoons within <paramref name="radius"/> of the leader (X/Z), nearest first: name, faction, template, whether its file is there,
    /// character count, base and home town, and the distance (#852: whether the session had made the wild squads round the player).
    /// </summary>
    static void Platoons(ProbeWorld probe, float radius)
    {
        var at = new Vector2(probe.LeaderPosition.X, probe.LeaderPosition.Z);
        var near = probe.Save.Platoons
            .Select(p => (Platoon: p, Distance: Vector2.Distance(new(p.Position.X, p.Position.Z), at)))
            .Where(p => p.Distance < radius)
            .OrderBy(p => p.Distance);
        foreach (var (p, distance) in near)
        {
            string basetown = p.Record.Strings.GetValueOrDefault("basetown", "");
            Console.WriteLine($"platoon '{p.Name}' {p.FactionName} template='{p.SquadTemplate}' file={p.IsLoaded} chars={p.CharCount} "
                + $"basetown='{basetown}' hometown={Meitou.Data.Save.Hand.Read(p.Record, "hometown")} at {p.Position:F0} distance={distance:F0}");
        }
    }

    /// <summary>
    /// The player's squad leader ordered to mine the rock of BUILDING <paramref name="record"/> at <paramref name="at"/> (the probe has no rock
    /// source, so no rock need stand there), then every 200 ticks its task and the rock's machine (#852: a rock whose mine needs no resource).
    /// </summary>
    static void MineRock(ProbeWorld probe, string record, Vector3 at, int rounds)
    {
        var t = probe.Characters;
        var squad = probe.World.Squads.Find(probe.World.Player.Squad)!;
        string site = Meitou.Simulation.Production.ProductionSystem.NaturalId(record, at);
        probe.World.Commands.Enqueue(new Meitou.Simulation.Production.OperateOrder([squad.Members[0]], site) { Tick = probe.World.Tick });

        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(200);
            string who = t.TryResolveNext(squad.Members[0], out int slot) ? probe.Who(slot) : "-";
            string machine = probe.World.Machines.Find(site) is { } m ? $"{MachineLine(m)} yield={m.Yield:F2}" : "no machine";
            Console.WriteLine($"tick {probe.World.Tick} {who} | {machine}");
        }
    }

    /// <summary>
    /// A machine's status, output, inputs and, for a crafting bench, its queue, repeat flag and finished items.
    /// </summary>
    static string MachineLine(Meitou.Simulation.Production.Machine m)
    {
        var inputs = string.Join(" ", m.Inputs.Select(i => $"{i.Item}:{i.Count}/{i.Level:F2}"));
        var output = m.Output is { } o ? $"{o.Recipe.Item}:{o.Count} ({o.Progress:F2})" : "none";
        var craft = m.Craft is { } c
            ? $" queue=[{string.Join(", ", c.Queue.Select(j => $"{j.Option.Item}:{j.Progress:F2}"))}] repeat={c.Repeat} "
                + $"done=[{string.Join(", ", c.Done.Select(d => $"{d.Name}x{d.Quantity}"))}]"
            : "";
        return $"machine '{m.Data.Id}' st={m.Status} out={output} in=[{inputs}]{craft} operators={m.LastOperators}";
    }

    /// <summary>
    /// The machines of town buildings (<see cref="Meitou.Simulation.Production.ProductionSystem.IsTownWork"/>) within <paramref name="radius"/> of the leader: status, output,
    /// inputs, a farm's growth, death and harvested plants, and last tick's operators.
    /// </summary>
    static void Machines(ProbeWorld probe, float radius)
    {
        foreach (var m in probe.World.Machines.All.Where(m => Meitou.Simulation.Production.ProductionSystem.IsTownWork(m.Site)))
        {
            if (Vector3.Distance(m.Position, probe.LeaderPosition) > radius) continue;

            var inputs = string.Join(" ", m.Inputs.Select(i => $"{i.Item}:{i.Count}/{i.Level:F2}"));
            var output = m.Output is { } o ? $"{o.Recipe.Item}:{o.Count} ({o.Progress:F2})" : "none";
            var farm = m.Farm is { } f ? $" growth={f.Growth:F2} death={f.Death:F2} harvested={f.Harvested}/{f.Plants.Length} farm={f.Status}" : "";
            Console.WriteLine($"{m.Site} '{m.Data.Id}' at {m.Position:F0} st={m.Status} out={output} in=[{inputs}]{farm} operators={m.LastOperators}");
        }
    }

    /// <summary>
    /// The research state and each research bench with the factors of its rate: health, power, the research production mult and operators.
    /// </summary>
    static void Research(ProbeWorld probe)
    {
        var world = probe.World;
        var research = world.Research;
        var queue = string.Join(", ", research.Queue.Select(q => $"{q.Id} {q.Seconds:F0}s"));
        Console.WriteLine($"tech level {research.TechLevel}, bench level {research.BenchLevel}, rate {research.Rate:F3}, queue: {queue}");
        foreach (var m in world.Machines.All.Where(m => m.Data.IsResearch))
        {
            var owner = world.Buildings.Find(m.Site)?.Owner ?? -1;
            var upgrade = research.Upgrade(world, m.Data.Id, owner);
            Console.WriteLine($"bench {m.Site} '{m.Data.Id}' at {m.Position:F0} owner={owner} rate={m.Data.Rate} health={m.Health:F2} power={m.Power:F2} "
                + $"powerOn={m.PowerOn} active={m.Active} mult={upgrade.ProductionMult} operators={m.LastOperators}");
            if (world.Buildings.Find(m.Site) is { } site) Grid(world, site.Town);
        }

        ResearchOffer(world);
    }

    /// <summary>
    /// The research on offer as the research tab lists it: category, name, hours, then what its description names as requirements and unlocks.
    /// </summary>
    static void ResearchOffer(World world)
    {
        if (world.SystemOf<Meitou.Simulation.Production.ProductionSystem>() is not { } production) return;

        foreach (var r in production.ResearchView(world).Available.OrderBy(r => r.Category).ThenBy(r => r.Name))
        {
            var requires = string.Join(", ", r.Requirements.Select(q => q.Finished ? q.Name : q.Name + " (unfinished)"));
            var unlocks = string.Join(", ", r.Unlocks.Select(u => u.Name));
            Console.WriteLine($"offer [{r.Category}] {r.Name} {r.Hours:F1}h level {r.Level}; requires: {requires}; unlocks: {unlocks}");
        }
    }

    /// <summary>
    /// The powered machines of one town: generators, batteries and consumers with their demand, grant, charge and power share.
    /// </summary>
    static void Grid(World world, int town)
    {
        foreach (var m in world.Machines.All.Where(m => m.Data.IsGenerator || m.Data.IsBattery || m.Data.IsConsumer))
        {
            if (world.Buildings.Find(m.Site) is not { } site || site.Town != town) continue;

            string kind = m.Data.IsGenerator ? "generator" : m.Data.IsBattery ? "battery" : "consumer";
            var inputs = string.Join(" ", m.Inputs.Select(i => $"{i.Item}:{i.Count}/{i.Level:F2}"));
            Console.WriteLine($"  {kind} {m.Site} '{m.Data.Id}' complete={site.Complete} on={m.PowerOn} demand={m.Demand:F1} granted={m.Granted:F1} "
                + $"charge={m.Charge:F1} store={m.Store:F1} power={m.Power:F2} operators={m.LastOperators} inputs={inputs}");
        }
    }

    /// <summary>
    /// Every nest of the wild layout with the terrain height at each candidate spot; flags a first spot or all spots the original's spot finder
    /// refuses: under its floor (95) or on a black pixel of the areas map (docs/game/factions-squads-towns.md "Spot finder"); and how many
    /// rolled ones (not a save's, not at a marker) stand in a zone a town stands in, where the original makes a nest only by its fallback (#1041).
    /// </summary>
    static void Nests(ProbeWorld probe)
    {
        var population = probe.World.Systems.OfType<PopulationSystem>().First();
        var walk = probe.World.Walkability;
        var biomes = probe.Data.Biomes!;
        var townZones = PopulationSystem.TownZones(probe.Data);
        int nests = 0, firstWet = 0, allWet = 0, inTownZone = 0;
        bool AtMarkers(WildSite site) => site.Group >= 0 && biomes.Groups[site.Group].NestsAtFixedMarkersOnly;

        foreach (var site in population.WildSites.Where(s => s.Kind == WildKind.Nest && s.Spots.Count > 0))
        {
            var heights = site.Spots.Select(s => walk.TerrainHeight(s.X, s.Y)).ToArray();
            var refused = site.Spots.Select((s, i) => heights[i] < 95 || !biomes.IsPainted(s.X, s.Y)).ToArray();
            bool first = refused[0], all = refused.All(r => r);
            nests++;
            if (townZones.Contains(site.Zone) && site.SaveInstance is null && !AtMarkers(site)) inTownZone++;
            if (first) firstWet++;
            if (all) allWet++;
            if (!first) continue;

            string flag = all ? "ALL REFUSED" : "first refused";
            string spots = string.Join(" ", heights.Select(h => h.ToString("F0")));
            Console.WriteLine($"{flag} nest {site.Index} '{site.Nest?.Name}' at {site.Spots[0]:F0} spots [{spots}]");
        }

        Console.WriteLine($"{nests} nests, first spot refused: {firstWet}, every spot refused: {allWet}, rolled in a town's zone: {inTownZone}");
    }

    /// <summary>
    /// <c>nests radius</c>: the nests within the radius of the leader: wild site, TOWN, faction, first spot, the centre it stands at as a
    /// town (none before it first loads), its distance, its zone with whether a town stands in that zone (where the original makes no nest), the
    /// gate code at its place (above 0: inside town walls; with <c>--nav</c>) and whether the save holds it.
    /// </summary>
    static void NestsNear(ProbeWorld probe, float radius)
    {
        var population = probe.World.Systems.OfType<PopulationSystem>().First();
        var at = new Vector2(probe.LeaderPosition.X, probe.LeaderPosition.Z);
        var placed = population.PlacedNests.ToDictionary(n => n.Site, n => n.Centre);
        var townZones = PopulationSystem.TownZones(probe.Data);
        var regions = probe.World.SystemOf<LockSystem>()?.Regions;
        var walk = probe.World.Walkability;
        foreach (var site in population.WildSites.Where(s => s.Kind == WildKind.Nest && s.Spots.Count > 0))
        {
            var spot = placed.TryGetValue(site.Index, out var centre) ? centre : site.Spots[0];
            float d = Vector2.Distance(spot, at);
            if (d > radius) continue;

            string stands = placed.ContainsKey(site.Index) ? $"{centre:F0}" : "-";
            var zone = Meitou.Data.World.WorldLayout.ZoneOf(spot.X, spot.Y);
            string gate = regions is null ? "-" : $"{regions.CodeAt(new Vector3(spot.X, walk.TerrainHeight(spot.X, spot.Y), spot.Y))}";
            Console.WriteLine($"nest {site.Index} '{site.Nest?.Name}' {probe.Faction(site.Faction)} spot {site.Spots[0]:F0} stands {stands} "
                + $"distance {d:F0} zone {zone.X},{zone.Y}{(townZones.Contains(zone) ? " town zone" : "")} gate {gate}"
                + $"{(site.SaveInstance is null ? "" : " saved")}{NestPoolText(population, site)}");
        }
    }

    /// <summary>
    /// A nest's roaming pool for a probe line: its current max of its desired one, and whether it is wiped out; empty before the nest has pools.
    /// </summary>
    static string NestPoolText(PopulationSystem population, WildSite site)
    {
        if (population.NestPoolsOf(site.Index) is not { } pools) return "";

        return $" pool {pools.Roaming.Current:F2} of {pools.Roaming.Desired}{(pools.Ded ? " wiped out" : "")}";
    }

    /// <summary>
    /// A town a squad or character is in, for a probe line: a placed town's site, a player town's number, a nest's wild site; "-" for none.
    /// </summary>
    internal static string TownLabel(CampaignTown? town) => town switch
    {
        { Nest: > 0 } t => $"nest:{t.Nest - 1}",
        { Site: >= 0 } t => $"site:{t.Site}",
        { PlayerTown: > 0 } t => $"outpost:{t.PlayerTown}",
        _ => "-",
    };

    /// <summary>
    /// Writes the world's buildings back into the save (in memory) and lists the instance ids that more than one zone's building list holds; with a
    /// <paramref name="folder"/>, writes the world there as the game saves.
    /// </summary>
    static void Resave(ProbeWorld probe, string? folder)
    {
        if (folder is not null)
        {
            WriteSave(probe, folder);
            return;
        }

        BuildingSave.Write(probe.Save, probe.World, probe.Save.PlayerFaction!.Id);
        var listed = probe.Save.Zones.Values
            .Where(z => z.BuildingList is not null)
            .SelectMany(z => z.BuildingList!.Instances.Select(i => (Zone: z.Coordinate, i.Id)));
        foreach (var g in listed.GroupBy(p => p.Id).Where(g => g.Count() > 1))
            Console.WriteLine($"duplicate {g.Key} in {string.Join(", ", g.Select(p => p.Zone))}");
    }

    /// <summary>
    /// <c>heights x z [x z...]</c>: <see cref="Heights"/> at each point, after the point when there are several.
    /// </summary>
    static void HeightsAt(ProbeWorld probe, List<string> a)
    {
        for (int k = 0; k + 1 < a.Count; k += 2)
        {
            if (a.Count > 2) Console.Write($"{a[k]} {a[k + 1]}: ");
            Heights(probe, float.Parse(a[k]), float.Parse(a[k + 1]));
        }
    }

    /// <summary>
    /// The terrain height and every navmesh floor height at a world point.
    /// </summary>
    static void Heights(ProbeWorld probe, float x, float z)
    {
        var heights = new List<float>();
        probe.Nav!.Walkability.World.HeightsAt(x, z, heights);
        Console.WriteLine($"terrain {probe.Nav.Walkability.TerrainHeight(x, z):F1} navmesh [{string.Join(" ", heights.Select(h => h.ToString("F1")))}]");
    }

    /// <summary>
    /// <c>path [x y z] x y z</c>: the path a human walker gets, as the game asks it, from the leader (or the first point when six numbers are given)
    /// to a point: whether one was found, where its provisional part starts, its points and how far its end is from the goal; one that stops short of
    /// it, with the polygon chain a search without clearance takes there and the widest walker each step lets by; and the gate route between the
    /// two points (<see cref="GateRoute"/>). Needs <c>--nav</c>.
    /// </summary>
    static void PathTo(ProbeWorld probe, List<string> a)
    {
        bool fromPoint = a.Count >= 6;
        var from = fromPoint ? Point(a, 0) : probe.LeaderPosition;
        var to = Point(a, fromPoint ? 3 : 0);
        var path = probe.Nav!.Walkability.FindPath(from, to);
        string exact = path.IsProvisional ? path.Exact.ToString() : "all";
        Console.WriteLine($"path {from:F1} -> {to:F1}: found={path.Found} exact={exact} points={path.Points.Count}");
        foreach (var p in path.Points) Console.WriteLine($"  {p:F1}");
        if (path.Points.Count > 0) Console.WriteLine($"  end {Vector3.Distance(path.Points[^1], to):F1} from the goal");

        GateRoute(probe, from, to);

        bool arrived = path.Points.Count > 0 && Vector3.Distance(path.Points[^1], to) <= 2;
        if (!arrived) NavmeshTool.DescribeNoPath(probe.Nav.Walkability.World, from, to, verbose: true);
    }

    /// <summary>
    /// The gate codes of the two points (above 0: inside town walls), the gate route's state between them (1 open, 2 or more shut) and whether
    /// state 90 DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS holds (<see cref="LockSystem.NotBlocked"/>).
    /// </summary>
    static void GateRoute(ProbeWorld probe, Vector3 from, Vector3 to)
    {
        if (probe.World.SystemOf<LockSystem>() is not { Regions: { } regions } locks) return;

        int a = regions.CodeAt(from), b = regions.CodeAt(to);
        int state = locks.RouteState(probe.World, a, b, new Vector2(from.X, from.Z), out var first);
        Console.WriteLine($"gates {a} -> {b}: route state {state} via {first?.Building ?? "-"}, not blocked {locks.NotBlocked(probe.World, from, to)}");
    }

    /// <summary>
    /// <c>walk name [x y z] [rounds]</c>: the walk of the character named like the first argument. With a point it is first ordered to walk there,
    /// at that height (a click's); then every 40 ticks, <c>rounds</c> times (10 by default), its position, task, goal, goal height, how the walk ended
    /// and its path's last point; last, the navmesh heights under the goal. Without a point it plays out the walk the save holds. Needs <c>--nav</c>.
    /// </summary>
    static void Walk(ProbeWorld probe, List<string> a)
    {
        var t = probe.Characters;
        int slot = probe.Named(a[0])[0];
        bool ordered = a.Count >= 4;
        if (ordered) probe.World.Commands.Enqueue(new MoveOrder([t.IdOf(slot)], Point(a, 1)) { Tick = probe.World.Tick });

        int rounds = a.Count == (ordered ? 5 : 2) ? int.Parse(a[^1]) : 10;
        for (int round = 0; round < rounds; round++)
        {
            probe.Tick(round == 0 ? 1 : 40);
            PrintWalk(probe, slot);
        }

        var goal = t.Next[slot].Goal;
        Heights(probe, goal.X, goal.Y);
    }

    /// <summary>
    /// One line of <see cref="Walk"/>.
    /// </summary>
    static void PrintWalk(ProbeWorld probe, int slot)
    {
        ref readonly var n = ref probe.Characters.Next[slot];
        var c = probe.Characters.Cold(slot)!;
        string end = c.Path.Length > 0 ? $"{c.Path[^1]:F1}" : "none";
        Console.WriteLine($"tick {probe.World.Tick} at {n.Position:F1} task={(CharacterTask)n.Task} goal={n.Goal:F1} goalY={c.GoalHeight:F1} "
            + $"walk={c.WalkEnd} path end {end}");
    }

    /// <summary>
    /// The point given as three numbers from <paramref name="first"/> on.
    /// </summary>
    static Vector3 Point(List<string> a, int first) => new(float.Parse(a[first]), float.Parse(a[first + 1]), float.Parse(a[first + 2]));

    /// <summary>
    /// The solid parts (<see cref="SolidHits"/>: terrain and the buildings' collision) on the segment between two points, as the spot meter's sight
    /// ray and bolts test them: where it first hits, terrain or building. Needs <c>--nav</c>, which gathers the buildings' collision.
    /// </summary>
    static void Ray(ProbeWorld probe, Vector3 from, Vector3 to)
    {
        var combat = probe.World.SystemOf<CombatSystem>();
        var seg = to - from;
        float hit = SolidHits.Hit(probe.World.Walkability, combat?.Buildings, from, seg, RangedTuning.TerrainStep, out bool building);
        string what = hit < 0 ? "clear" : $"{(building ? "building" : "terrain")} at {from + seg * hit:F1}, {hit * seg.Length():F1} from the start";
        Console.WriteLine($"{from:F1} -> {to:F1} ({seg.Length():F1}): {what}; buildings {(combat?.Buildings is null ? "not loaded" : "loaded")}");
    }

    /// <summary>
    /// How each NPC within <paramref name="radius"/> of the player's squad leader sees it after a tick: its place, the sight range between them, the
    /// plain sight test (<see cref="SightMap.Sees"/>), the sight ray and the test with the ray (<see cref="SightRay.Sees"/>). Needs <c>--nav</c>.
    /// </summary>
    static void SeesLeader(ProbeWorld probe, float radius)
    {
        probe.Tick(1);
        var table = probe.Characters;
        var combat = probe.World.SystemOf<CombatSystem>();
        var sight = probe.World.Sight;
        int leader = probe.Near(probe.LeaderPosition, 0.5f).First(i => table.Cold(i)!.IsPlayer);
        var at = table.Next[leader].Position;
        Console.WriteLine($"leader {at:F1} place {Place(sight, sight.LocationOf(leader))}");
        foreach (int i in probe.Near(at, radius))
        {
            if (table.Cold(i) is not { IsPlayer: false } c) continue;

            var eye = table.Next[i].Position;
            float outdoor = Meitou.Simulation.Aggro.AggroSystem.RangeOf(c, Meitou.Simulation.Aggro.AggroSystem.OutdoorSight);
            float plain = sight.Sees(i, leader, eye, at, outdoor);
            bool clear = SightRay.Clear(probe.World.Walkability, combat?.Buildings, eye, at);
            float rayed = SightRay.Sees(probe.World, i, leader, eye, at, outdoor);
            Console.WriteLine($"  {probe.Who(i)} at {eye:F1} place {Place(sight, sight.LocationOf(i))} range {sight.Range(i, leader, outdoor):F0} "
                + $"sees {plain:F2} ray {(clear ? "clear" : "blocked")} with ray {rayed:F2}");
        }
    }

    /// <summary>
    /// Every walkable point within <paramref name="radius"/> (every <paramref name="step"/>) from which a looker's spot-meter ray reaches a sneaker
    /// standing at <paramref name="centre"/> (<see cref="SightRay.Clear"/>), or one within <paramref name="spread"/> of it (every 16), with the place each
    /// point gets and whether it is the target's. Needs <c>--nav</c>.
    /// </summary>
    static void Sightlines(ProbeWorld probe, Vector3 centre, float radius, float step, float spread)
    {
        if (spread <= 0)
        {
            Sightlines(probe, centre, radius, step);
            return;
        }

        var heights = new List<float>();
        for (float x = centre.X - spread; x <= centre.X + spread; x += 16)
        {
            for (float z = centre.Z - spread; z <= centre.Z + spread; z += 16)
            {
                heights.Clear();
                probe.Nav!.Walkability.World.HeightsAt(x, z, heights);
                foreach (float h in heights) Sightlines(probe, new Vector3(x, h, z), radius, step);
            }
        }
    }

    /// <summary>
    /// <see cref="Sightlines(ProbeWorld, Vector3, float, float, float)"/> for one target.
    /// </summary>
    static void Sightlines(ProbeWorld probe, Vector3 target, float radius, float step)
    {
        var world = probe.Nav!.Walkability.World;
        var combat = probe.World.SystemOf<CombatSystem>();
        var sight = probe.World.Sight;
        int targetPlace = sight.PlaceAtPoint(target);
        var heights = new List<float>();
        Console.WriteLine($"target {target:F1} place {Place(sight, targetPlace)}");
        for (float x = target.X - radius; x <= target.X + radius; x += step)
        {
            for (float z = target.Z - radius; z <= target.Z + radius; z += step)
            {
                heights.Clear();
                world.HeightsAt(x, z, heights);
                foreach (float h in heights) Sightline(probe, combat, new Vector3(x, h, z), target, targetPlace);
            }
        }
    }

    /// <summary>
    /// Prints one looker point of <see cref="Sightlines(ProbeWorld, Vector3, float, float)"/> when its ray to the target is clear.
    /// </summary>
    static void Sightline(ProbeWorld probe, CombatSystem? combat, Vector3 eye, Vector3 target, int targetPlace)
    {
        if (!SightRay.Clear(probe.World.Walkability, combat?.Buildings, eye, target)) return;

        float d = Vector3.Distance(eye, target);
        int place = probe.World.Sight.PlaceAtPoint(eye);
        string nav = probe.World.Walkability.LineOfSight(eye, target) ? "" : " (navmesh line blocked)";
        Console.WriteLine($"  clear from {eye:F1} d={d:F0} place {Place(probe.World.Sight, place)}{(place == targetPlace ? " same" : "")}{nav}");
    }

    /// <summary>
    /// A place's building key, or "outdoors / on top".
    /// </summary>
    /// <summary>
    /// The leader's light level after a tick, with its place, floor and the daylight factor, and each lamp of its cell with the room it lights and
    /// its share (docs/game/perception.md "Sight").
    /// </summary>
    static void LeaderLight(ProbeWorld probe)
    {
        probe.Tick(1);
        var table = probe.Characters;
        var sight = probe.World.Sight;
        int leader = probe.Near(probe.LeaderPosition, 0.5f).First(i => table.Cold(i)!.IsPlayer);
        var at = table.Previous[leader].Position;
        Console.WriteLine($"leader {at:F1} place {Place(sight, sight.LocationOf(leader))} inside {sight.Inside(leader)} "
            + $"floor {sight.FloorOf(leader, at)} daylight {sight.Daylight:F3} light {sight.PeekLight(leader):F3}");
        foreach (var (l, room, floor, gain) in sight.LampsAt(leader, at))
        {
            Console.WriteLine($"  {l.LightId} of {l.BuildingId} at {l.Position:F1} d {Vector3.Distance(l.Position, at):F0} r {l.Radius:F0} "
                + $"power {l.Intensity:F2} {l.Type} rule {l.Rule} interior {l.Interior} floor {floor} room {Place(sight, room)} gain {gain:F3}");
        }
    }

    static string Place(SightMap sight, int place) => place >= 0 ? sight.PlaceKey(place) : "outdoors/on top";

    /// <summary>
    /// The place test (<see cref="SightMap.PlaceAtPoint"/>, what <c>SteersAt</c> compares) over the walkable surface round the leader, every
    /// <paramref name="step"/> within <paramref name="radius"/>: the points each building's place takes, the outdoor-mesh points it counts as
    /// indoors and the indoor-mesh points it counts as outdoors, with a sample of each. Needs <c>--nav</c>.
    /// </summary>
    static void Places(ProbeWorld probe, float radius, float step)
    {
        var world = probe.Nav!.Walkability.World;
        var centre = probe.LeaderPosition;
        var heights = new List<float>();
        var odd = new Dictionary<string, (int Count, Vector3 Sample)>();
        int outdoor = 0, indoor = 0;
        for (float x = centre.X - radius; x <= centre.X + radius; x += step)
        {
            for (float z = centre.Z - radius; z <= centre.Z + radius; z += step)
            {
                heights.Clear();
                world.HeightsAt(x, z, heights);
                foreach (float h in heights) NotePlace(probe, world, new Vector3(x, h, z), odd, ref outdoor, ref indoor);
            }
        }

        Console.WriteLine($"{outdoor} outdoor-mesh and {indoor} indoor-mesh points within {radius} of {centre:F0}");
        foreach (var (what, (count, sample)) in odd.OrderByDescending(e => e.Value.Count))
            Console.WriteLine($"  {count,6} {what}  e.g. {sample:F0}");
    }

    /// <summary>
    /// Counts one surface point for <see cref="Places"/>: the building whose place it gets, and a mismatch between the place and whether it lies on an
    /// interior polygon.
    /// </summary>
    static void NotePlace(ProbeWorld probe, NavWorld world, Vector3 at, Dictionary<string, (int Count, Vector3 Sample)> odd, ref int outdoor,
        ref int indoor)
    {
        if (!world.TryFindPolygon(at, 0.5f, out var face, out _)) return;

        bool interior = face.Polygon >= world.Mesh(face.Zone).InteriorStart;
        int place = probe.World.Sight.PlaceAtPoint(at);
        if (interior) indoor++;
        else outdoor++;

        string? key = place >= 0 ? probe.World.Sight.PlaceKey(place) : null;
        if (key is not null) Tally(odd, $"place {key}", at);
        if (interior == key is not null) return;

        Tally(odd, key is not null ? $"outdoor mesh, place {key}" : "indoor mesh, outdoors by the place test", at);
    }

    /// <summary>
    /// Adds one to <paramref name="what"/>'s count, keeping its first point as the sample.
    /// </summary>
    static void Tally(Dictionary<string, (int Count, Vector3 Sample)> odd, string what, Vector3 at) =>
        odd[what] = odd.TryGetValue(what, out var seen) ? (seen.Count + 1, seen.Sample) : (1, at);

    /// <summary>
    /// A town building's layout names now (a town override or the save may have relaid it), each object of its interior layout as placed (record,
    /// floor, path mode, world position) and the camp pieces and debris meshes round it (its residents' nest). With <paramref name="buy"/> the player
    /// then buys it and the camp round it is listed again (#857); with <paramref name="saveTo"/> its rebuild is then finished and the world saved
    /// there, for a second probe to load. Needs <c>--nav</c>, which hands the population its layouts.
    /// </summary>
    static void Layout(ProbeWorld probe, string key, bool buy, string? saveTo)
    {
        var b = probe.Data.Sites.SelectMany(s => s.Buildings).FirstOrDefault(t => t.Key == key);
        LayoutOf(probe, key);
        if (b is null) return;

        CampRound(probe, b);
        RebuiltHeights(probe, b);
        if (!buy) return;

        if (probe.World.Fixtures.SalePrice(key, probe.World.Player.Faction) is not { } price)
        {
            Console.WriteLine($"{key} is not for sale to the player");
            return;
        }

        probe.World.Player.Money += price;
        probe.World.Commands.Enqueue(new BuyBuilding(key, price) { Tick = probe.World.Tick });
        probe.Tick(2);
        Console.WriteLine($"bought for {price}: owner {probe.Faction(probe.World.Fixtures.OwnerOf(key))}");
        CampRound(probe, b);
        if (saveTo is not null) SaveRepaired(probe, key, saveTo);
    }

    /// <summary>
    /// Writes the world as a save into <paramref name="folder"/>, as the game saves (with the level data).
    /// </summary>
    static void WriteSave(ProbeWorld probe, string folder)
    {
        var options = new SaveCaptureOptions { Placements = [.. probe.Levels.Towns()], Levels = probe.Levels };
        var game = SaveCapture.Capture(probe.World, probe.Data, new SaveClock(1, 12, 0), probe.Loaded, options);
        game.Write(folder);
        Console.WriteLine($"saved to {folder}");
    }

    /// <summary>
    /// Finishes the rebuild of the bought house <paramref name="key"/> at once and writes the world as a save into <paramref name="folder"/>.
    /// </summary>
    static void SaveRepaired(ProbeWorld probe, string key, string folder)
    {
        if (probe.World.Buildings.Find(key) is { } site)
        {
            site.Destroyed = false;
            site.Complete = true;
            site.Progress = site.Target;
        }

        probe.Tick(2);
        WriteSave(probe, folder);
        Console.WriteLine($"{key} rebuilt");
    }

    /// <summary>
    /// The camp pieces whose home is <paramref name="b"/> (their ids name it), with the ground and terrain heights under each and its tilt in
    /// degrees, and the debris meshes within 100 of it.
    /// </summary>
    static void CampRound(ProbeWorld probe, TownBuilding b)
    {
        var pieces = probe.World.NestBuildings.Published()
            .Where(p => p.Id.Contains($":{b.Key}:", StringComparison.Ordinal))
            .ToList();
        var camp = probe.World.NestBuildings.Of(NestBuildings.TownCamp(SiteOf(probe, b))).ToDictionary(p => p.Id);
        Console.WriteLine($"  camp pieces of {b.Key}: {pieces.Count}");
        foreach (var p in pieces)
        {
            float ground = probe.World.Walkability.GroundHeight(p.Position.X, p.Position.Z);
            string on = camp.TryGetValue(p.Id, out var piece) && piece.OnHome ? "on the house" : "on the ground";
            float tilt = piece is null ? 0 : MathF.Acos(Math.Clamp(Vector3.Transform(Vector3.UnitY, piece.Rotation).Y, -1, 1)) * 180 / MathF.PI;
            float terrain = probe.World.Walkability.TerrainHeight(p.Position.X, p.Position.Z);
            string floor = probe.World.Sight.HasRoom(b.Key) ? $"{probe.World.Sight.FloorAt(b.Key, p.Position)}" : "(no room)";
            Console.WriteLine($"    {p.Id} '{probe.Data.Db.Find(p.Record)?.Name}' at {p.Position:F0} ground {ground:F0} terrain {terrain:F0}, {on}, "
                + $"tilt {tilt:F1}, floor {floor}, parent {p.Parent ?? "none"}{(p.Outside ? " (outside)" : "")}");
        }

        var at = new Vector2(b.Position.X, b.Position.Z);
        int meshes = probe.World.NestBuildings.Meshes().Count(m => Vector2.Distance(new Vector2(m.Position.X, m.Position.Z), at) < 100);
        float radius = probe.Data.Sight?.BoundsRadius(b, probe.World.Fixtures.IsDestroyed(b)) ?? 0;
        Console.WriteLine($"  debris meshes within 100: {meshes}; all camps: {probe.World.NestBuildings.Published().Count} pieces, "
            + $"{probe.World.NestBuildings.Meshes().Count} meshes; bounds radius {radius:F0}");
    }

    /// <summary>
    /// The index of the town site <paramref name="b"/> belongs to.
    /// </summary>
    static int SiteOf(ProbeWorld probe, TownBuilding b) => probe.Data.Sites.First(s => s.Buildings.Contains(b)).Index;

    /// <summary>
    /// A rebuilt house the save holds as the player's finished site goes into the navmesh as the host puts it there (its level placement standing,
    /// <c>BuildingSync.AddToNavmesh</c>); then the heights at its position: the terrain, every navmesh floor, and the top one, which a camp laid round
    /// it takes its height from (<c>NestFurniture.Buildings</c>).
    /// </summary>
    static void RebuiltHeights(ProbeWorld probe, TownBuilding b)
    {
        var site = probe.World.Buildings.Find(b.Key);
        if (probe.Nav is not { } nav) return;
        if (site is not { Complete: true, Destroyed: false, LevelPlacement: { } level }) return;

        var zones = NavRuntimeBuildings.ZonesReached(b.Position).Where(zone => nav.Walkability.World.Find(zone) is not null).ToHashSet();
        using var built = new CountdownEvent(zones.Count);
        void Ready(NavZoneReady r)
        {
            lock (zones)
            {
                if (zones.Remove(r.Zone)) built.Signal();
            }
        }

        nav.ZoneReady += Ready;
        nav.AddRuntimeBuilding(level with { Key = b.Key, WorldY = b.Position.Y, DestroyedOverride = false, PlayerOwned = true });
        bool done = built.Wait(TimeSpan.FromMinutes(5));
        nav.ZoneReady -= Ready;

        var (x, z) = (b.Position.X, b.Position.Z);
        var heights = new List<float>();
        nav.Walkability.World.HeightsAt(x, z, heights);
        string floors = string.Join(" ", heights.Select(h => h.ToString("F0")));
        Console.WriteLine($"  rebuilt in the navmesh{(done ? "" : " (not all zones rebuilt)")}: terrain {nav.Walkability.TerrainHeight(x, z):F0}, "
            + $"floors [{floors}], top {nav.Walkability.GroundHeight(x, z):F0}");
    }

    /// <summary>
    /// <see cref="Layout"/>'s listing of the building's layout names, ruin state and interior layout as it is now.
    /// </summary>
    static void LayoutOf(ProbeWorld probe, string key)
    {
        var b = probe.Data.Sites.SelectMany(s => s.Buildings).FirstOrDefault(t => t.Key == key);
        if (b?.Resolved is not { } resolved || probe.Data.Layouts is not { } layouts)
        {
            Console.WriteLine($"no laid-out town building {key}");
            return;
        }

        string name = b.LayoutName(exterior: false);
        Console.WriteLine($"{key} {b.Name}: interior '{name}', exterior '{b.LayoutName(exterior: true)}'");
        Console.WriteLine($"  {RuinState(probe, b)}");
        if (layouts.Find(resolved.Record, name, exterior: false) is not { } layout) return;

        foreach (var item in layouts.Items(layout, resolved.Placement))
        {
            var (at, _) = BuildingLayouts.Place(resolved.Position, resolved.Placement.Rotation, item);
            Console.WriteLine($"  {item.InstanceId} '{item.Building.Name}' floor={item.Floor} path={item.Building.GetInt("path mode", 2)} at {at:F0}");
        }
    }

    /// <summary>
    /// Whether a town building is a ruin now, with what decides it: the level file's and housing's state, and the save's <c>destroyed</c> and
    /// <c>residents template</c>.
    /// </summary>
    static string RuinState(ProbeWorld probe, TownBuilding b)
    {
        var saved = probe.World.Fixtures.Saved?.GetValueOrDefault(b.Key);
        string savedDestroyed = saved is not null && saved.Bools.TryGetValue("destroyed", out bool d) ? d.ToString() : "none";
        string savedTemplate = saved?.Strings.GetValueOrDefault(ResidentRuins.ResidentsTemplateKey) ?? "none";

        return $"destroyed={probe.World.Fixtures.IsDestroyed(b)} level={b.LevelDestroyed} restoredByResidents={b.RestoredByResidents} "
            + $"residents='{b.ResidentsTemplate}' saved destroyed={savedDestroyed} residents='{savedTemplate}'";
    }

    /// <summary>
    /// The modes, on standard error; returns 2.
    /// </summary>
    static int Usage()
    {
        Console.Error.WriteLine("""
            meitou-tools probe <save folder> <mode> [args] [--ticks n (default 300)] [--nav] [--stream] [--speed s (default 1)] [--at x,z] [--seed n (default 1)] [--load-order <file>] [--mod-dir <folder>]...
              near <radius>            characters near the player's squad leader
              cost [rounds] [interval] [slow ms]  what a tick costs every interval (300) ticks: characters, mean and slowest tick, ms by phase,
                                       system and part; each tick over slow ms (20) with the paths it asked for
              crowd <radius> [rounds] [interval]  characters near the leader every interval (40) ticks: down, water state, goal, load, fight target
              fight <slot> [rounds] [interval]  a character's combat state and body, and everyone targeting it: gap, blows thrown and landed;
                                         its goal, fight threat and the turrets aiming at it
              crime <name> [rounds] [interval]  a character's saved squad memory, then its pending crime, bounties and who targets it with which tags
              meet <name> <near> [gap] [rounds] [interval] [forget] [dress]  heals <name>, puts it gap from <near> (forget: its squad drops TEMP_ENEMY; dress: wears its uniforms),
                                       then the lines said and how that squad senses, fights and remembers it
              nests [radius]           the wild layout's nests whose first candidate spot the original would refuse; with a radius, the
                                       nests within it of the leader and where each stands as a town
              bait <radius> [rounds]   send the player's squad after the nearest other squad each round, listing squads as squads does
              squads <radius> [rounds]  the other squads near the leader: leader state, goal, members' spread every 40 ticks
              gates <radius> [rounds] [interval]  the gate squads near the leader every interval (300) ticks: the gate's side, posts,
                                       each member's place, facing, goal and held post (#1775)
              watch <name> [rounds]    a character's task, AI, fight target, hunger, walk mode, speed, running plan, follow, race and decision trace every 40 ticks (default 10 rounds)
              medic <name> [rounds] [interval]  a medic's treatment and decision every interval (20) ticks; each downed character in sight: need, senses, sight test, ray (#843)
              health [name|-] [rounds] [interval] [gains]  every health loss of the player's characters (or those named) with its cause (hit, body,
                                       first aid, environment...), and every interval (100) ticks the sums, hunger, blood and max HP moves; no weather
              treat <medic> [patient|-] [rounds] [interval]  order a treatment (- or none: itself); task, posture and each leg every interval (20) ticks (#898)
              turrets <character> <count> <x> <z> [rounds] [interval]  spawn hostiles there; the turret squads near: goals, claims, enemies, gunners; the player's characters that sense an enemy or hold a turret
              stage <x> <z> <faction:template> <faction:template> [rounds] [interval]  two squads spawned there; each: size, KO, slaves, carried, centre
              anim <radius> [ticks] [name]  the animation layers of the seated characters near the leader (or those named) each tick, then each clip's rate
              assault <name> [rounds] [interval]  the player's squad attacks a named character; who is near, indoors or out, and how each senses the leader
              move <name> <x> <z> [rounds]  order a character to walk to a point, then watch it
              premises [rounds] [interval]  the building the leader stands in (needs --nav): public flags, house lock, doors, residents, who is inside, lines said
              defeat <guard> [bounty] [rounds]  a lone player character knocked out, then event 15 fired at it from each awake leader named so until one speaks: its lines and orders
              ko <slot> [rounds]       the sneaking leader's stealth KO order on a slot: the chance, the target's spot meter and the task every 20 ticks
              slaves <radius> [rounds] [interval]  slave state, owner faction, master squad and squad town near the leader; with rounds, each
                                         slave's task, goal, workplace and gap to its marker every interval (200) ticks, and how many work
              captors [rounds] [walk]  captive jobs on the leader: worker, phase, gap, its senses of the leader; walk clears sneak (#759)
              obey <name> <stand|sneak|walk> [rounds] [x z]  an enslaved player character stands, sneaks or walks to x z: state, owner, order, who sees it (#813)
              cages <name> [carrier]   fixtures within 300 of a character, with owners, occupants and building designation; a container's lock, grid
                                       and items; with a carrier, the cage that character would take a captive lifted there to
              home                     the player's home building, then its faction's town houses and placed buildings: whether each can be it, what it stands in or is mounted on, whether it is a turret
              owners                   town buildings whose saved owner is not the housing rule's (the residents' faction, else the town's), and the counts
              sleeper <name>           the bed a character lies in: record, yaw, use node yaws, lie spot and the sleeper's own yaw
              force <name> <tools|strength> [fixture id] [rounds]  a character cuts or breaks a fixture's lock (a prisoner its own cage's); rounds (6) of 20 ticks
              free <name> [rounds] [unlocked]  the squad's Set Free (110) on a caged character, its lock opened first or not: its hold and who frees it
              cage [cage id]           the carrying player character puts its load in a cage; 600 ticks of it
              carry <name> <folder> [x z]  the leader picks up a character named so (knocked out beside it), its squad moves to x z, the
                                       world is saved into the folder and loaded: the carry links before and after (#1748)
              kill <cage id> [rounds] [interval] [unarm]  the leader is caged and every kill timer held due: the cage owner's people on 135 Kill
                                       random prisoner (step, weapon, fists) and the Kill jobs on the leader; unarm takes their weapons first
              escape <cage id> [rounds] [interval] [x z]  the leader is caged, sneaks out and walks to x z: who sees, has spotted or fights it (#776)
              wars [start <campaign> | arrive | resave <folder> | follow <rounds> <interval> | converse <name> [choice...]]...
                                       campaigns and Upcoming Events after each step: start one against the nearest player town, its
                                       raiders at it, a save and load through the folder (#861), the campaigns and lines said over time,
                                       or a talk with a character clicking the choices (#1735)
              uniques [name]           the unique-character table (claimed, state, handle) and every character made from each record
              recruit <name>           a character joins the player, its save platoon unloads: the members it would make again
              hire <name|-|#platoon> <jump|walk> <dx> [rounds] [interval] [save folder]
                                       a squad near the leader hired as bodyguards, the player sent dx along X: the hired platoon each round
              places <radius> [step]   the place test over the walkable surface round the leader (needs --nav): outdoor-mesh points it puts indoors, and the reverse
              path [x y z] <x y z>     the path a walker gets from the leader (or a point) to a point (needs --nav): points, end, provisional part; short of it, the polygon chain
              walk <name> [x y z] [rounds]  a character walks (to a point, at its height): position, goal, goal height, walk end (needs --nav)
              cycle <squad> [hours] [away] [ticks]  a loaded squad out of the world at once, hours on (the player's squad away along X meanwhile),
                           back in: its stand-in against its anchor, its members each tick round the return (#2024)
              pick <eye x y z> [radius]  the mouse ray from a camera eye to each player site near it (needs --nav): the site's and the terrain's
                                       distance, and its house's mask cut, box exit, shown floors' first hit and the site's floor (#1049); then each
                                       character near it with the building masks before its middle and whether it is in the open (#1750)
              ray <x y z> <x y z>      the sight ray between two points (needs --nav): where it first hits the terrain or a building
              sightlines <x y z> <radius> [step] [spread]  walkable points whose spot-meter ray reaches the spot (or each spot within spread), with places
              sees <radius>            NPCs near the leader: place, sight range, the plain sight test and with the sight ray (needs --nav)
              light                    the leader's light level, place, floor and daylight, and each lamp of its cell with its share
              talk <name> [event]      whether a character can be talked to, and its roots for the talk event; with an event, their lines' effects
              converse <name> [choice...]  the nearest player character talks to a character: each line said and its choices, clicking the given ones
              storage <name> <radius>  storages near a character: type limit, grid, items and whether each is accepted
              containers <radius> [ticks]  containers near the leader: their items, lock (own and published), building shop stock in each and its
                                       restock, again after ticks more; homes with vendor lists and trader window
              shopgrid <squad>         a building shop's trader window as a trade builds it: items, cells, the grid as text
              sites <radius>           the player's buildings near the leader with floor and parent, each machine's state and craft queue, a bench's items
              machines <radius>        town buildings' machines near the leader: status, output, inputs, farm growth and operators
              mine <building> <x> <y> <z> [rounds]  the leader ordered to mine that rock: its task and the rock's machine and yield
              platoons <radius>        the save's platoons near the leader: faction, template, file, characters, base and home town
              research                 the research state, each bench's rate factors and the research on offer
              resave [folder]          re-write the buildings into the save and list ids held by two zones; with a folder, write the save there
              heights <x> <z>...       terrain and navmesh heights at each point (needs --nav)
              layout <building key> [buy [save folder]]  a town building (zone:instance id): layout names now, ruin state, its interior layout's
                                       objects and the camp round it; buy: the player buys it and the camp is listed again; a save folder: its
                                       rebuild finished, the world is saved there (needs --nav)
            --stream: build only the player's box first and stream the other zones in as the game does, ticks at game speed (implies --nav)
            --speed: the game speed (1, 2, 5): the world runs as the game's at that speed, and --stream ticks that many times faster
            """);
        return 2;
    }
}
