using System.Numerics;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// Town squads kept as their characters (docs/simulation.md "Population"): when a town unloads, each squad it made becomes a pinned
/// <see cref="Platoon"/> holding a <see cref="StoredSquad"/>, and when the town loads again the platoon is made of those same characters (name, look,
/// body, kit, bounties, place), never rolled anew.
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// Takes the squad's characters out of the world into <paramref name="stored"/> (serial phase): each living member's cold state, cleared of what
    /// referred to the world, with its place; the dead are kept too, apart (<see cref="StoredSquad.Dead"/>), and their bodies leave the world with
    /// the others. A carry a member is in is let go, its link kept for when both are back (<see cref="Carrying.CarrySystem.DropForUnload"/>).
    /// Returns where the leader (else the first member) stood.
    /// </summary>
    static Vector2 Store(World world, Squad squad, StoredSquad stored)
    {
        var table = world.Characters;
        var carry = world.SystemOf<Carrying.CarrySystem>();
        var at = new Vector2(squad.Position.X, squad.Position.Z);
        bool placed = false;
        stored.Members.Clear();
        stored.Dead.Clear();
        foreach (var id in squad.Members)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;

            var hot = table.Previous[slot];
            bool dead = cold.DiedTick >= 0 || cold.Medical is { Dead: true };

            // Its carry is let go and the link kept (FUN_1404ff410 writes it, then FUN_1404feed0's destroy unlinks).
            if (hot.Alive) carry?.DropForUnload(world, slot);
            if (!dead && hot.Alive)
            {
                Detach(world, slot, cold);
                bool leads = id == squad.Leader;
                stored.Members.Add(new StoredMember(cold, hot.Position, hot.Yaw, leads));
                if (leads || !placed) at = new Vector2(hot.Position.X, hot.Position.Z);
                placed |= leads;
            }
            else if (hot.Alive)
            {
                // FUN_1404ff410 writes the whole list, the dead with it; FUN_1404feed0 then destroys every member.
                Detach(world, slot, cold);
                stored.Dead.Add(new StoredMember(cold, hot.Position, hot.Yaw, false));
            }

            world.Uniques.Left(id);
            RemoveMember(world, id);
        }

        WithheldResidents.Store(squad, stored);
        stored.SquadId = squad.Id;
        stored.Anchor = at;
        stored.StoredTick = world.Tick;
        stored.StoredHours = world.GameHours;
        return at;
    }

    /// <summary>
    /// A squad's member leaves the world with its squad, the dead too: the unload destroys every member of the active platoon with no dead test
    /// (<c>FUN_1404feed0</c>, docs/game/character-stats.md "Corpses"). A squad that stays keeps its corpses to the 12 hour rule
    /// (<see cref="BodySystem"/>).
    /// </summary>
    static void RemoveMember(World world, CharacterId id) => world.Characters.Remove(id);

    /// <summary>
    /// Clears what a character's cold state holds only while it is in the world: paths, AI, carrying, treatment, combat and stealth state, a pending
    /// crime (reported as lapsed, <see cref="Crime.CrimeSystem.DropPending"/>), and runtime job targets (or the whole job list when
    /// <paramref name="clearJobs"/> is set).
    /// </summary>
    internal static void Detach(World world, int slot, CharacterCold c, bool clearJobs = true)
    {
        c.Path = [];
        c.PathExact = int.MaxValue;
        c.PathRequest = 0;
        c.PathApplied = 0;
        c.OrderQueue.Clear();
        c.GoalHeight = float.NaN;
        c.Animation = null;
        c.DrawnWeapon = default;
        c.ModeOverride = null;
        c.SpeedOverride = 0;
        Bodies.TopSpeedDelay.Forget(c);
        c.PaceCap = null;
        c.Ordered = false;
        c.InCombat = false;
        c.Fleeing = false;
        c.Watchers = null;
        c.StealthExposure = default;
        c.StealthExposureTick = long.MinValue;
        c.TreatTarget = CharacterId.None;
        c.TreatSplint = false;
        c.TreatKit = null;
        if (clearJobs) c.Jobs.Clear();
        else
        {
            for (int j = 0; j < c.Jobs.Count; j++)
                if (!c.Jobs[j].Character.IsNone) c.Jobs[j] = c.Jobs[j] with { Character = CharacterId.None };
        }
        c.Running = null;
        c.Carrying = CharacterId.None;
        c.CarriedBy = CharacterId.None;
        c.CarryTarget = CharacterId.None;
        c.LiftTime = -1;
        c.KnockoutExtra = 0;
        c.KnockoutMissed = false;
        Crime.CrimeSystem.DropPending(world, slot, c);
        c.Ai = null;
        c.PickingLock = null;
        c.BuildSite = null;
        c.BuildBar = 0;
        c.FetchSite = null;
        c.FetchItem = null;
        c.FetchRecord = null;
        c.SquadId = -1;
    }

    /// <summary>
    /// The stored characters into the world as the squad of <paramref name="p"/> (serial phase), each where it stood, the leader wandering round the
    /// town and the rest following it (a roaming one waits for its orders), moved along with a stand-in that travelled; the stored list is emptied
    /// (the characters are the world's again). Null when no one is left. One with no town (a prisoner split off a save's wild platoon keeps its
    /// <see cref="Platoon.Origin"/> -1) is homed round where it stands, as a homeless wild one is.
    /// </summary>
    Squad? SpawnStored(World world, Platoon p, StoredSquad stored)
    {
        if (stored.Members.Count == 0) return null;

        if (p.Origin < 0 || p.Origin >= _data.Sites.Count)
            return SpawnStoredWithoutTown(world, p, stored);

        var site = _data.Sites[p.Origin];
        float radius = site.Town.SizeRadius * site.Town.TownRadiusMult;
        bool resume = ResidentSchedule && stored.Pinned && world.GameHours - stored.StoredHours >= ScheduleAfterHours;
        var squad = SpawnKept(
            world, stored, p.TemplateId, p.Faction, p.Origin, p.Id, p.Position, new Vector2(site.Position.X, site.Position.Z),
            Math.Max(radius * 0.8f, 40), p.Size);
        if (squad is not null) (squad.Resume, squad.MovedOut) = (resume, p.MovedOut);
        return squad;
    }

    /// <summary>
    /// Restores a stored platoon with no placed town, preserving a saved wild one's nest home and its full AI rather than a roaming routine.
    /// </summary>
    Squad? SpawnStoredWithoutTown(World world, Platoon platoon, StoredSquad stored)
    {
        var (centre, radius, nest) = platoon.Saved is { Wild: not null } saved
            ? WildHome(saved, platoon.Position)
            : (platoon.Position, _settings.HomelessHomeRadius, null);
        var squad = SpawnKept(world, stored, platoon.TemplateId, platoon.Faction, -1, platoon.Id, platoon.Position, centre, radius, platoon.Size,
            wild: platoon.Wild);
        BindNest(squad, nest, platoon.Saved?.WildSite ?? -1);
        return squad;
    }

    /// <summary>
    /// A stored dead member back in the world as a corpse of <paramref name="squad"/> where it lay (moved along with the squad's stand-in, as the
    /// living are), still counted on the squad's list.
    /// </summary>
    void SpawnCorpse(World world, Squad squad, StoredMember m, Vector2 delta, bool moved, Vector2 position)
    {
        var at = moved ? WalkableSpots.Moved(world.Walkability, m.Position, delta, position) : m.Position;
        m.Cold.SquadId = squad.Id;
        var hot = new CharacterHot
        {
            Position = at,
            Yaw = m.Yaw,
            Health = 100,
            Task = (byte)CharacterTask.Idle,
            Mode = SpeedMode.Walk,
            MaxSpeed = CharacterAssembly.StandInMaxSpeed,
            WalkSpeed = m.Cold.Race?.WalkSpeed ?? 15,
        };
        squad.Members.Add(world.Characters.Spawn(hot, m.Cold, world.Tick));
    }

    /// <summary>
    /// Stored characters into the world as a squad of <paramref name="town"/> (-1: a wild one) homed at the given circle, moved along when
    /// <paramref name="position"/> is not where they were stored.
    /// </summary>
    Squad? SpawnKept(World world, StoredSquad stored, string templateId, int faction, int town, int platoonId, Vector2 position, Vector2 homeCentre,
        float homeRadius, int size, bool wild = false)
    {
        if (stored.Members.Count == 0) return null;

        var table = world.Characters;
        var squad = new Squad
        {
            Id = world.Squads.NextId(),
            TemplateId = templateId,
            Name = stored.Name,
            Faction = faction,
            Town = town,
            PlatoonId = platoonId,
            Pinned = stored.Pinned && town >= 0,
            Wild = wild,
            Restored = true,
            Position = new Vector3(position.X, world.Walkability.GroundHeight(position.X, position.Y), position.Y),
            HomeCentre = homeCentre,
            HomeRadius = homeRadius,
            HomeBuilding = stored.HomeBuilding,
            Shop = stored.Shop,
            SavedAi = stored.Ai,
            LeftPackage = stored.Package,
            HomeFilled = stored.HomeFilled,
        };

        // A stand-in that travelled since takes its members along, each on walkable ground (else at the stand-in).
        var delta = position - stored.Anchor;
        bool moved = delta.LengthSquared() > 1;
        bool hasLeader = stored.Members.Any(m => m.Leader && m.WithheldBy is null);

        // Without one the first member that is not an animal leads (SquadRegistry.Successor).
        var present = stored.Members.Where(m => m.WithheldBy is null).ToList();
        var successor = hasLeader ? null : present.FirstOrDefault(m => !SquadRegistry.IsAnimal(m.Cold)) ?? present.FirstOrDefault();
        Vector3 Moved(StoredMember m) => moved ? WalkableSpots.Moved(world.Walkability, m.Position, delta, position) : m.Position;
        foreach (var m in stored.Members)
        {
            if (m.WithheldBy is { } mod) squad.Withheld.Add(new WithheldMember(mod, m with { Position = Moved(m) }, null));
            else SpawnKeptMember(world, squad, stored, m, successor, delta, moved, position);
        }

        squad.SpawnSize = Math.Max(size, squad.Members.Count);
        foreach (var m in stored.Dead) SpawnCorpse(world, squad, m, delta, moved, position);

        stored.Members.Clear();
        stored.Dead.Clear();
        if (squad.Leader.IsNone) squad.Leader = SquadRegistry.Successor(squad.Members, table);
        world.Squads.Add(squad);
        Memory?.Restore(squad.Id, stored.Memory);
        stored.Memory = null;
        RepointSlaves(world, stored.SquadId, squad.Id);

        // A resident in its bed takes it again.
        world.Fixtures.Bind(world);
        return squad;
    }

    /// <summary>
    /// The slaves that obeyed squad <paramref name="from"/>, in the world or stored with another platoon, saved platoon or wild site, obey
    /// <paramref name="to"/>, the squad the same characters came back as (<see cref="StoredSquad.SquadId"/>).
    /// </summary>
    void RepointSlaves(World world, int from, int to)
    {
        if (from < 0) return;

        var table = world.Characters;
        var slaves = table.SlavesOf(from);
        for (int k = slaves.Count - 1; k >= 0; k--)
            if (table.Cold(slaves[k]) is { } c && c.SlaveMaster == from) c.SlaveMaster = to;

        foreach (var stored in StoredSquads(world)) RepointStored(stored, from, to);

        foreach (var sp in world.Saved?.Platoons ?? [])
            foreach (var m in sp.Members)
                if (m.Cold is { } left && left.SlaveMaster == from) left.SlaveMaster = to;
    }

    /// <summary>
    /// Every squad kept out of the world as its characters: each platoon's stored squad, then the kept wild sites'. The one walk of them, for a
    /// mark that must reach a character wherever it is kept.
    /// </summary>
    internal IEnumerable<StoredSquad> StoredSquads(World world)
    {
        foreach (var stored in PlatoonsStored(world)) yield return stored;

        foreach (var site in _keptWild.Values)
            foreach (var k in site) yield return k.Stored;
    }

    /// <summary>
    /// <see cref="StoredSquads"/> of <paramref name="world"/>, whether or not it has the population (without it, only platoons store squads).
    /// </summary>
    internal static IEnumerable<StoredSquad> EveryStored(World world) =>
        world.SystemOf<PopulationSystem>()?.StoredSquads(world) ?? PlatoonsStored(world);

    /// <summary>
    /// Each platoon's stored squad (<see cref="StoredSquads"/> without the kept wild sites').
    /// </summary>
    static IEnumerable<StoredSquad> PlatoonsStored(World world)
    {
        foreach (var p in world.Platoons.All)
            if (p.Stored is { } stored) yield return stored;
    }

    /// <summary>
    /// <see cref="RepointSlaves"/> for the members of one stored squad.
    /// </summary>
    static void RepointStored(StoredSquad stored, int from, int to)
    {
        foreach (var m in stored.Members)
            if (m.Cold.SlaveMaster == from) m.Cold.SlaveMaster = to;
    }

    /// <summary>
    /// One stored member back in the world as a member of <paramref name="squad"/>: the leader (or the successor) wanders when its squad is pinned,
    /// the rest follow it.
    /// </summary>
    void SpawnKeptMember(World world, Squad squad, StoredSquad stored, StoredMember m, StoredMember? successor, Vector2 delta, bool moved,
        Vector2 position)
    {
        var walk = world.Walkability;
        var cold = m.Cold;
        bool leads = m.Leader || ReferenceEquals(m, successor);
        cold.SquadId = squad.Id;
        var at = moved ? WalkableSpots.Moved(walk, m.Position, delta, position) : m.Position;

        var hot = new CharacterHot
        {
            Position = at,
            Yaw = m.Yaw,
            Health = 100,
            Task = (byte)(leads ? (stored.Pinned ? CharacterTask.Wander : CharacterTask.Idle) : CharacterTask.Follow),
            Mode = SpeedMode.Walk,
            MaxSpeed = cold.Race is { } race && cold.Stats is { } stats && cold.Medical is { } medical
                ? Speed.Run(race, stats, medical, 1)
                : CharacterAssembly.StandInMaxSpeed,
            WalkSpeed = cold.Race?.WalkSpeed ?? 15,
            TaskTime = 0.5f + Rng.Float(Rng.Hash(world.Seed, (ulong)squad.Id << 8 | (uint)squad.Members.Count, RngPurpose.Think)) * 3,
        };
        var id = world.Characters.Spawn(hot, cold, world.Tick);
        if (!cold.FormerUnique && UniqueCharacters.IsUnique(_data.Db.Find(cold.RecordId))) world.Uniques.Bind(cold.RecordId, id);

        squad.Members.Add(id);
        if (leads && squad.Leader.IsNone) squad.Leader = id;
    }
}
