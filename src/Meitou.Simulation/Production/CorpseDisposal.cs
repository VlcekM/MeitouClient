using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Production;

/// <summary>
/// A corpse disposal an NPC may take a body to (BUILDING_FUNCTIONALITY <c>function</c> 11): a player's machine, a placed town building, or a piece of
/// a town building's interior. <paramref name="Building"/> is the building it is or stands in (the home and public tests), <paramref name="Site"/> its
/// town's site (-1: a player's or a nest's).
/// </summary>
public sealed record CorpseMachine(string Id, string RecordId, Vector3 Position, int Owner, string Building, bool Inside, int Site)
{
    /// <summary>
    /// The wild site of the nest that stood it up (-1: none).
    /// </summary>
    public int Wild { get; init; } = -1;
}

/// <summary>
/// Corpse disposal (docs/game/ai-tasks.md "Perma-jobs", 137 / 138) for the NPCs' duty and the player's job alike: the disposal finder
/// <c>FUN_1408d0770</c>(1, 0xb), the corpse finder of 138 <c>FUN_1408cfb00</c>, and the feed of <c>Task_FeedCorpseIntoMachine</c> (136).
/// </summary>
public static class CorpseDisposal
{
    #region Machines

    /// <summary>
    /// The disposal weight's distance scale squared (<c>DAT_14172e248</c>, <b>Verified</b>: 4608^2).
    /// </summary>
    const float WeightScaleSquared = 21233664f;

    /// <summary>
    /// The weight factor of a machine of the carrier's own faction, and of one in its squad's home building (<b>Verified</b>, <c>FUN_1408d0770</c>).
    /// </summary>
    const float OwnWeight = 100;

    /// <summary>
    /// Every corpse disposal there is now: the complete player machines of function 11, and the placed buildings of function 11 and interior
    /// disposals (<see cref="TownBuilding.Disposals"/>) of the registered towns' standing buildings (none without population data), and those the
    /// standing nests and town camps laid (<see cref="NestBuildings"/>: a cannibal nest's Cooking Pit).
    /// </summary>
    public static IEnumerable<CorpseMachine> Machines(World world, PopulationData? data)
    {
        foreach (var m in world.Machines.All)
        {
            if (m.Data.Function != TownBuildings.CorpseDisposalFunction || world.Buildings.Find(m.Site) is not { Complete: true } site) continue;

            yield return new CorpseMachine(site.Id, site.Record, site.Position, site.Owner, site.Parent ?? site.Id, site.Parent is not null, -1);
        }

        if (data is null) yield break;

        foreach (var town in data.Sites)
        {
            if (!world.Fixtures.IsRegistered(town.Index)) continue;

            int faction = data.FactionOfSite(town.Index);
            foreach (var b in town.Buildings)
                foreach (var machine in OfBuilding(world, data, b, town.Index, faction))
                    yield return machine;
        }

        foreach (var machine in OfCamps(world)) yield return machine;
    }

    /// <summary>
    /// The disposals among the buildings the standing camps laid, each its camp's faction's.
    /// </summary>
    static IEnumerable<CorpseMachine> OfCamps(World world)
    {
        if (world.SystemOf<ProductionSystem>() is not { } production) yield break;

        foreach (var b in world.NestBuildings.Published())
        {
            if (production.Data(b.Record)?.Function != TownBuildings.CorpseDisposalFunction) continue;

            yield return new CorpseMachine(b.Id, b.Record, b.Position, b.Owner, b.Parent ?? b.Id, b.Parent is not null, b.CampTown.Site)
            {
                Wild = b.CampTown.Wild,
            };
        }
    }

    /// <summary>
    /// A standing town building's disposals: itself when it is one, and its interior's; owned by its state's faction, else its town's.
    /// </summary>
    static IEnumerable<CorpseMachine> OfBuilding(World world, PopulationData data, TownBuilding b, int site, int townFaction)
    {
        if (b.Function != TownBuildings.CorpseDisposalFunction && b.Disposals.Count == 0 || world.Fixtures.IsDestroyed(b)) yield break;

        int owner = b.OwnerFactionId is { } id && data.FactionIndex(id) is >= 0 and var known ? known : townFaction;
        if (b.Function == TownBuildings.CorpseDisposalFunction)
        {
            bool nested = b.LevelState?.GetBool("is inside building") ?? false;
            yield return new CorpseMachine(b.Key, b.BuildingId, b.Position, owner, b.Key, nested, site);
        }

        foreach (var d in b.Disposals) yield return new CorpseMachine(d.Id, d.RecordId, d.Position, owner, b.Key, true, site);
    }

    /// <summary>
    /// The disposal of <paramref name="machines"/> (<see cref="Machines"/>) the carrier in <paramref name="slot"/> at <paramref name="at"/> takes a
    /// body to (<c>FUN_1408d0770</c>(1, 0xb), <b>Verified</b>): among the machines the building gatherer offers
    /// (<see cref="FixtureRegistry.TownCandidates"/>: its town's within 1.1 x the radius, else its faction's nearest town's, plus its squad's home
    /// town's) that <paramref name="skip"/> leaves (claimed, path failed), those of its faction or that pass <c>canIUseThisBuilding</c>, the greatest
    /// weight: clamp(1 - d^2 / 4608^2, 1e-5, 1) of the 3D distance, x100 for its faction's, x100 in its squad's home, x1e-5 for a law enforcer when
    /// the machine stands inside a building that is not public. The first listed wins a tie. Null for none. Without population data every machine
    /// is in reach.
    /// </summary>
    public static CorpseMachine? Find(World world, PopulationData? data, IReadOnlyList<CorpseMachine> machines, int slot, Vector3 at,
        Func<CorpseMachine, bool> skip) => Pick(world, data, machines, slot, at, skip, null);

    /// <summary>
    /// Uses the look period's ordered subset when available. Eligibility and weights still depend on this carrier and its current claims.
    /// </summary>
    internal static CorpseMachine? Pick(World world, PopulationData? data, IReadOnlyList<CorpseMachine> machines, int slot, Vector3 at,
        Func<CorpseMachine, bool> skip, CorpseMachineCache? cache)
    {
        if (machines.Count == 0) return null;

        var carrier = world.Characters.Cold(slot)!;
        var area = data is null ? default : world.Fixtures.GatherArea(world, data, carrier, at);
        if (cache is not null) machines = cache.InReach(area);


        var home = FixtureRegistry.HomeOf(world, carrier);
        bool? police = null;
        CorpseMachine? best = null;
        float bestWeight = 0;
        foreach (var m in machines)
        {
            if (cache is null && !area.Contains(m.Position)) continue;
            if (skip(m) || !Usable(world, carrier, m)) continue;

            float w = Weight(world, carrier, at, m, home, ref police);
            if (w > bestWeight) (best, bestWeight) = (m, w);
        }

        return best;
    }

    /// <summary>
    /// Whether the carrier may use the machine: its faction's, else <c>canIUseThisBuilding</c> (<see cref="FixtureRegistry.CanUse(World,
    /// CharacterCold, int, FixtureRegistry.UsedBuilding?)"/>).
    /// </summary>
    static bool Usable(World world, CharacterCold carrier, CorpseMachine m)
    {
        if (m.Owner >= 0 && m.Owner == carrier.Faction) return true;

        var town = m.Site >= 0 ? CampaignTown.OfSite(m.Site) : m.Wild >= 0 ? CampaignTown.OfNest(m.Wild) : CampaignTown.None;
        return world.Fixtures.CanUseGathered(world, carrier, m.Owner, new FixtureRegistry.UsedBuilding(town, m.Site, m.Building, m.Inside, false));
    }

    /// <summary>
    /// A usable machine's weight for the carrier (<see cref="Find"/>).
    /// </summary>
    static float Weight(World world, CharacterCold carrier, Vector3 at, CorpseMachine m, string? home, ref bool? police)
    {
        float w = Math.Clamp(1 - Vector3.DistanceSquared(at, m.Position) / WeightScaleSquared, 1e-5f, 1);
        if (m.Owner >= 0 && m.Owner == carrier.Faction) w *= OwnWeight;
        if (home is not null && m.Building == home) w *= OwnWeight;
        if (!m.Inside || world.Fixtures.IsPublic(m.Building)) return w;

        police ??= world.SystemOf<CrimeSystem>()?.IsPoliceLike(world, carrier) == true;
        return police.Value ? w * FixtureRegistry.NotPublicPolice : w;
    }

    #endregion

    #region Corpses

    /// <summary>
    /// The corpse goal 138 lifts (<c>FUN_1408cfb00</c>, <b>Verified</b>): a dead, non-robot body in a cage of the carrier's faction that
    /// <paramref name="cageInReach"/> offers (the gatherer's cage mask 0x100), else (<c>FUN_1408ce170</c>) the nearest dead body within
    /// <paramref name="sight"/> (the sensed list's stand-in), robots included. Neither one carried nor one <paramref name="taken"/> leaves out (a squad
    /// mate's goal, a path that failed). None: <see cref="CharacterId.None"/>. A pass of looks shares one <paramref name="view"/>
    /// (<see cref="CorpseCandidates.Gather"/>); without one the bodies are gathered for this look.
    /// </summary>
    public static CharacterId FindCorpse(World world, int slot, Func<Fixture, bool> cageInReach, float sight, Func<CharacterId, bool> taken,
        CorpseCandidates? view = null)
    {
        view ??= CorpseCandidates.Gather(world);
        var caged = CagedCorpse(world, slot, cageInReach, taken, view);
        return caged.IsNone ? NearestCorpse(world, slot, sight, taken, view) : caged;
    }

    /// <summary>
    /// The signature before the shared view, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public static CharacterId FindCorpse(World world, int slot, Func<Fixture, bool> cageInReach, float sight, Func<CharacterId, bool> taken) =>
        FindCorpse(world, slot, cageInReach, sight, taken, null);

    /// <summary>
    /// The nearest dead, non-robot occupant of a cage of the carrier's faction in reach (<see cref="FindCorpse"/>'s first stage).
    /// </summary>
    static CharacterId CagedCorpse(World world, int slot, Func<Fixture, bool> cageInReach, Func<CharacterId, bool> taken, CorpseCandidates view)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var at = table.Next[slot].Position;
        var best = CharacterId.None;
        float bestD = float.MaxValue;
        foreach (var f in view.Cages)
        {
            if (f.Owner != cold.Faction || !table.TryResolveNext(f.Occupant, out int s)) continue;
            if (table.Cold(s) is not { Medical.Dead: true, Race.IsRobot: false } body || taken(f.Occupant) || !cageInReach(f)) continue;
            if (!CarrySystem.CanBeLifted(world, body, cold)) continue;

            float d = Vector3.DistanceSquared(at, f.Position);
            if (d < bestD) (best, bestD) = (f.Occupant, d);
        }

        return best;
    }

    /// <summary>
    /// The nearest dead body within <paramref name="sight"/> on the ground plane (the sensed list's gather) that is not carried, caged or taken
    /// (<see cref="FindCorpse"/>'s second stage); nearest by 3D distance (<c>FUN_1408ce170</c>, <b>Verified</b>), so a body on a terrace above
    /// is farther than one at the carrier's feet.
    /// </summary>
    static CharacterId NearestCorpse(World world, int slot, float sight, Func<CharacterId, bool> taken, CorpseCandidates view)
    {
        var table = world.Characters;
        var at = table.Next[slot].Position;
        var best = CharacterId.None;
        float bestD = float.MaxValue;
        foreach (int s in view.Bodies)
        {
            if (s == slot) continue;

            var there = table.Next[s].Position;
            if (Vector2.DistanceSquared(new(at.X, at.Z), new(there.X, there.Z)) > sight * sight) continue;

            var id = table.IdOf(s);
            float d = Vector3.DistanceSquared(at, there);
            if (d <= bestD && !taken(id)) (best, bestD) = (id, d);
        }

        return best;
    }

    #endregion

    #region Feeding

    /// <summary>
    /// <c>Task_FeedCorpseIntoMachine</c> (136, slot 3 <c>FUN_1403567a0</c>, <b>Verified</b>): the carrier lets go of the body and it is removed from
    /// the world ("incinerated or cooked"), its items with it, with the sound and the machine's functionality <c>string</c> floating up from 5 units
    /// over it (<paramref name="label"/>; none when empty). False when the carrier held nothing.
    /// </summary>
    public static bool Feed(World world, CarrySystem carry, int carrier, Vector3 machine, string label)
    {
        var table = world.Characters;
        var body = table.Cold(carrier)!.Carrying;
        if (!carry.LetGo(world, carrier) || !table.IsAlive(body)) return false;

        if (label.Length > 0) world.Floaters?.Enqueue(Floater.Label(machine + new Vector3(0, 5, 0), label));
        if (table.TryResolveNext(body, out int b)) world.EmitSound(SoundKind.FedToMachine, b, table.Next[b].Position, armour: world.BodyArmourMaterial(b));

        world.Uniques.Left(body);
        Trading.ItemsGone.Note(world, body);
        table.Remove(body);
        return true;
    }

    #endregion
}

/// <summary>
/// The corpse disposals (<see cref="CorpseDisposal.Machines"/>) gathered at most once per <paramref name="everyTicks"/> ticks: the finders ask for
/// them on every look, and gathering walks every registered town's buildings. Derived state, not saved or hashed.
/// </summary>
public sealed class CorpseMachineCache(int everyTicks)
{
    /// <summary>
    /// The disposals as of <see cref="_tick"/>.
    /// </summary>
    readonly List<CorpseMachine> _machines = [];

    /// <summary>
    /// Machines in each town and home area queried this period. Parallel looks can populate different areas together.
    /// </summary>
    readonly ConcurrentDictionary<FixtureRegistry.TownArea, CorpseMachine[]> _byArea = new();

    /// <summary>
    /// The tick <see cref="_machines"/> was gathered (-1: never).
    /// </summary>
    long _tick = -1;

    /// <summary>
    /// The disposals there are, gathered again when <paramref name="everyTicks"/> ticks have passed.
    /// </summary>
    public IReadOnlyList<CorpseMachine> Get(World world, PopulationData? data)
    {
        if (Fresh(world)) return _machines;

        if (!_byArea.IsEmpty) _byArea.Clear();
        _machines.Clear();
        _machines.AddRange(CorpseDisposal.Machines(world, data));
        _tick = world.Tick;
        return _machines;
    }

    /// <summary>
    /// Machines inside either disc, preserving the original order for tied weights.
    /// </summary>
    internal IReadOnlyList<CorpseMachine> InReach(FixtureRegistry.TownArea area)
    {
        if (area.Town is null) return _machines;

        return _byArea.GetOrAdd(area, static (a, machines) => [.. machines.Where(m => a.Contains(m.Position))], _machines);
    }

    /// <summary>
    /// Finds a disposal among the machines gathered for this period.
    /// </summary>
    internal CorpseMachine? Find(World world, PopulationData? data, int slot, Vector3 at, Func<CorpseMachine, bool> skip) =>
        CorpseDisposal.Pick(world, data, Get(world, data), slot, at, skip, this);

    /// <summary>
    /// Whether <see cref="Get"/> would hand the disposals it holds without gathering them again (a pure read).
    /// </summary>
    internal bool Fresh(World world) => _tick >= 0 && world.Tick - _tick < everyTicks && world.Tick >= _tick;
}

/// <summary>
/// The dead bodies a pass of corpse finders chooses among, gathered once (the pass changes no body): the slots of the dead that may be lifted, in
/// slot order, and the cages whose occupant is dead and no robot, in registry order. A finder reads these in place of a scan of every slot and
/// every cage per look. Not kept past the pass (a body changes between ticks); the fixtures' cage list is the one it was gathered from.
/// </summary>
public sealed class CorpseCandidates
{
    /// <summary>
    /// The slots of the dead that may be lifted (<see cref="CarrySystem.CanBeLifted(CharacterCold)"/>), in slot order.
    /// </summary>
    public IReadOnlyList<int> Bodies => _bodies;

    /// <summary>
    /// The cages holding a dead, non-robot body, in registry order.
    /// </summary>
    public IReadOnlyList<Fixture> Cages => _cages;

    /// <summary>
    /// The backing list of <see cref="Bodies"/>.
    /// </summary>
    readonly List<int> _bodies = [];

    /// <summary>
    /// The backing list of <see cref="Cages"/>.
    /// </summary>
    readonly List<Fixture> _cages = [];

    /// <summary>
    /// Gathers the dead bodies and the cages that hold one, as the table and the fixtures stand now.
    /// </summary>
    public static CorpseCandidates Gather(World world)
    {
        var table = world.Characters;
        var view = new CorpseCandidates();
        foreach (int s in table.AnyBitSlots(ColdColumn.Posture, (byte)PostureBits.Dead))
            if (IsBody(table, s)) view._bodies.Add(s);

        view.GatherCages(table, world);
        return view;
    }

    /// <summary>
    /// The same corpse test for a combined census of dead and unconscious characters.
    /// </summary>
    internal static bool IsBody(CharacterTable table, int slot) =>
        table.Next[slot].Alive && table.Cold(slot) is { Medical.Dead: true } body && CarrySystem.CanBeLifted(body);

    /// <summary>
    /// Refill from the town duty census, preserving slot and cage order.
    /// </summary>
    internal void Refresh(World world, IReadOnlyList<int> census)
    {
        _bodies.Clear();
        _cages.Clear();
        foreach (int slot in census)
            if (IsBody(world.Characters, slot)) _bodies.Add(slot);

        GatherCages(world.Characters, world);
    }

    /// <summary>
    /// Append the cages holding dead non-robots.
    /// </summary>
    void GatherCages(CharacterTable table, World world)
    {
        foreach (var f in world.Fixtures.Cages)
        {
            if (!table.TryResolveNext(f.Occupant, out int s) || table.Cold(s) is not { Medical.Dead: true, Race.IsRobot: false }) continue;

            _cages.Add(f);
        }
    }
}
