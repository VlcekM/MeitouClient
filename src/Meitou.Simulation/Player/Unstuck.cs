using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Localisation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Player;

/// <summary>
/// Asks the server to relocate stuck player characters (the seat's selection when <paramref name="Characters"/> is empty) to the nearest safe
/// walkable spot after a short wind-up (docs/replication.md "Unstuck").
/// </summary>
public sealed record UnstuckCommand(IReadOnlyList<CharacterId> Characters) : SimCommand;

/// <summary>
/// Outcome of an operator-forced unstuck for one character (<see cref="CharacterUnstuck.ForceNow"/>).
/// </summary>
/// <param name="Name">The character's display name.</param>
/// <param name="Moved">Whether the character was relocated.</param>
/// <param name="From">The character's position before relocation.</param>
/// <param name="To">The character's new position when <paramref name="Moved"/> is true.</param>
/// <param name="Error">Why the character was skipped when <paramref name="Moved"/> is false.</param>
public readonly record struct UnstuckResult(string Name, bool Moved, Vector3 From, Vector3 To, string? Error);

/// <summary>
/// Relocates stuck player characters in multiplayer to the nearest safe walkable navmesh spot (docs/replication.md "Unstuck"): players trigger a
/// <see cref="WindUpSeconds"/>-second wind-up (cancelled on combat, damage, death, capture or carry) with a per-character
/// <see cref="CooldownSeconds"/>-second cooldown; operators can force an immediate relocation through <see cref="ForceNow"/>. Never places a
/// character inside another non-allied human faction's outpost or building, or across a closed gate or locked door.
/// </summary>
public sealed class CharacterUnstuck
{
    #region State and constants

    /// <summary>
    /// Game seconds a player's character must hold out before unstuck relocates it.
    /// </summary>
    public const float WindUpSeconds = 10f;

    /// <summary>
    /// Game seconds a character must wait after a completed unstuck before starting another.
    /// </summary>
    public const float CooldownSeconds = 300f;

    /// <summary>
    /// The most finished wind-ups a server relocates in one tick; the others follow in the next ticks, so a large selection does not hold it up.
    /// </summary>
    const int ServerMovesPerTick = 3;

    /// <summary>
    /// Minimum horizontal nudge (world units) when the character already stands on walkable ground, so unstuck moves off a stuck corner.
    /// </summary>
    const float MinNudge = 6f;

    /// <summary>
    /// Margin (world units) kept outside another non-allied player's outpost radius so a character cannot land on its perimeter wall.
    /// </summary>
    const float TownBuffer = 20f;

    /// <summary>
    /// Distance (world units) past a foreign outpost's buffered radius where an exit search starts when a character is trapped inside one.
    /// </summary>
    const float TownExitMargin = 24f;

    /// <summary>
    /// Distance (world units) a closest polygon edge point is pulled inward toward the polygon's centre so the character lands clear of edges.
    /// </summary>
    const float EdgeInset = 3f;

    /// <summary>
    /// Maximum vertical difference (world units) allowed on the same-floor pass before searching other floors.
    /// </summary>
    const float SameFloorSlack = 20f;

    /// <summary>
    /// Search radii (world units) tried on the same floor before expanding to other floors.
    /// </summary>
    static readonly float[] SameFloorRadii = [40f, 120f, 300f];

    /// <summary>
    /// Search radii (world units) tried across any floor when the same-floor pass finds no spot.
    /// </summary>
    static readonly float[] AnyFloorRadii = [80f, 250f, 600f];

    /// <summary>
    /// Search radii (world units) tried around an exit anchor outside a foreign player town.
    /// </summary>
    static readonly float[] ExitRadii = [80f, 250f, 500f];

    /// <summary>
    /// One character currently winding up an unstuck.
    /// </summary>
    /// <param name="StartTick">The tick the wind-up started on.</param>
    /// <param name="EndTick">The tick the relocation runs on.</param>
    /// <param name="StartHitTick">The character's last combat hit tick when the wind-up started.</param>
    readonly record struct Pending(long StartTick, long EndTick, int StartHitTick);

    /// <summary>
    /// Characters currently winding up an unstuck, keyed by character id.
    /// </summary>
    readonly Dictionary<CharacterId, Pending> _pending = [];

    /// <summary>
    /// Positions at return, until the character is active and its local gate labels have caught up with streaming.
    /// </summary>
    readonly Dictionary<CharacterId, Vector3> _returning = [];

    /// <summary>
    /// Tick until which each character is on cooldown after completing an unstuck.
    /// </summary>
    readonly Dictionary<CharacterId, long> _cooldownUntil = [];

    /// <summary>
    /// What the searches of a group of characters share.
    /// </summary>
    readonly SearchCache _cache = new();

    #endregion

    #region Player requests and upkeep

    /// <summary>
    /// Starts unstuck wind-ups for <paramref name="seat"/>'s ordered characters (or its selection when none are named), refusing dead, imprisoned,
    /// carried, fighting or cooling-down characters.
    /// </summary>
    internal void Request(World world, PlayerSeat seat, UnstuckCommand command)
    {
        var table = world.Characters;
        var targets = new List<CharacterId>();
        foreach (var id in world.Ordered(command, command.Characters))
        {
            if (seat.MayOrder(table, id) && !targets.Contains(id)) targets.Add(id);
        }

        if (targets.Count == 0)
        {
            world.Post(seat.Faction, Loc.Tr("Select a character to unstuck."));
            return;
        }

        var combat = world.SystemOf<CombatSystem>();
        long windUpTicks = Math.Max(1, (long)MathF.Ceiling(WindUpSeconds / world.TickSeconds));
        var started = new List<string>();
        foreach (var id in targets)
        {
            if (_pending.ContainsKey(id)) continue;

            if (BlockReason(world, combat, id, checkCooldown: true, out int slot, out var cold) is { } blocked)
            {
                if (blocked.Length > 0) world.Post(seat.Faction, blocked);
                continue;
            }

            PlayerOrders.Stop(world, slot, cold!);
            int hitTick = combat?.StateOf(id).HitTick ?? -1;
            _pending[id] = new Pending(world.Tick, world.Tick + windUpTicks, hitTick);
            started.Add(world.ShownName(cold!, ShownPlace.Notice));
        }

        if (started.Count > 0)
            world.Post(seat.Faction, Loc.Tr("Unstucking {1} in {2}s...", string.Join(", ", started), (int)WindUpSeconds));
    }

    /// <summary>
    /// Checks returning characters and advances active wind-ups, sharing the server's relocation budget.
    /// </summary>
    internal void Step(World world, PopulationData? data)
    {
        if (_pending.Count == 0 && _returning.Count == 0) return;

        var combat = world.SystemOf<CombatSystem>();
        int most = world.Settings.Server is null ? int.MaxValue : ServerMovesPerTick;
        int moves = CheckReturns(world, data, combat, most);
        if (_pending.Count > 0) AdvanceWindUps(world, data, combat, most - moves);

        if (_pending.Count == 0) _cache.Clear();
        if ((world.Tick & 255) == 0) PruneCooldowns(world);
    }

    /// <summary>
    /// Cancels wind-ups on damage or loss of eligibility and completes those whose timer has finished.
    /// </summary>
    void AdvanceWindUps(World world, PopulationData? data, CombatSystem? combat, int remaining)
    {
        CharacterId[] active = [.. _pending.Keys.OrderBy(id => id.Slot)];
        foreach (var id in active)
        {
            var entry = _pending[id];
            bool cancelled = BlockReason(world, combat, id, checkCooldown: false, out int slot, out var cold) is not null
                || (combat is not null && combat.StateOf(id).HitTick > entry.StartHitTick);
            if (cancelled)
            {
                _pending.Remove(id);
                if (cold is not null && world.Players.OfCharacter(cold) is { } cancelFaction)
                    world.Post(cancelFaction, Loc.Tr("Unstuck cancelled for {1}.", world.ShownName(cold, ShownPlace.Notice)));
                continue;
            }

            if (world.Tick < entry.EndTick || remaining == 0) continue;

            remaining--;
            _pending.Remove(id);
            Finish(world, data, slot, id, cold!);
        }
    }

    /// <summary>
    /// Floating progress bar shown over <paramref name="id"/> while winding up an unstuck; null when not winding up.
    /// </summary>
    internal TaskBar? ProgressBar(World world, CharacterId id)
    {
        if (!_pending.TryGetValue(id, out var entry)) return null;

        float frac = Math.Clamp((float)(world.Tick - entry.StartTick) / Math.Max(1, entry.EndTick - entry.StartTick), 0f, 1f);
        return new TaskBar(Loc.Tr("Unstucking"), frac);
    }

    /// <summary>
    /// Immediately relocates <paramref name="ids"/> on behalf of a server operator (RCON / web console), bypassing wind-up, combat and cooldown
    /// checks while still refusing dead, imprisoned or carried characters and keeping foreign player towns off limits.
    /// </summary>
    public IReadOnlyList<UnstuckResult> ForceNow(World world, PopulationData? data, IReadOnlyList<CharacterId> ids) =>
        ForceNow(world, data, ids, release: false);

    /// <summary>
    /// Immediately relocates <paramref name="ids"/> on behalf of a server operator (RCON / web console), bypassing wind-up, combat and cooldown
    /// checks while still refusing dead or carried characters and keeping foreign player towns off limits. With <paramref name="release"/>, also
    /// releases imprisoned characters (including orphaned holds whose cage is gone) once a safe spot is found.
    /// </summary>
    public IReadOnlyList<UnstuckResult> ForceNow(World world, PopulationData? data, IReadOnlyList<CharacterId> ids, bool release)
    {
        var results = new List<UnstuckResult>(ids.Count);
        void Run()
        {
            var table = world.Characters;
            foreach (var id in ids)
            {
                _pending.Remove(id);
                if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true } cold)
                {
                    results.Add(new UnstuckResult(id.ToString(), false, Vector3.Zero, Vector3.Zero, "not found"));
                    continue;
                }

                string name = world.ShownName(cold, ShownPlace.Notice);
                var from = table.Next[slot].Position;
                if (cold.Medical is { Dead: true })
                {
                    results.Add(new UnstuckResult(name, false, from, Vector3.Zero, "dead"));
                    continue;
                }

                if (cold.IsImprisoned && !release)
                {
                    results.Add(new UnstuckResult(name, false, from, Vector3.Zero, "imprisoned"));
                    continue;
                }

                if (!cold.CarriedBy.IsNone)
                {
                    results.Add(new UnstuckResult(name, false, from, Vector3.Zero, "being carried"));
                    continue;
                }

                if (!TryRelocate(world, data, slot, id, cold, out var to))
                {
                    results.Add(new UnstuckResult(name, false, from, Vector3.Zero, "no safe spot found"));
                    continue;
                }

                NotifyServerMove(world, cold, name);
                results.Add(new UnstuckResult(name, true, from, to, null));
            }
        }

        if (world.Characters.Phase == TablePhase.Outside) world.RunOperatorStep(Run);
        else Run();

        if (_pending.Count == 0) _cache.Clear();

        return results;
    }

    /// <summary>
    /// Adds pending returns, wind-ups and active cooldowns to the world's determinism hash (adds nothing when empty).
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_returning.Count > 0) hasher.Add(_returning.Count);
        foreach (var (id, position) in _returning)
        {
            hasher.Add(id);
            hasher.Add(position);
        }

        if (_pending.Count == 0 && _cooldownUntil.Count == 0) return;

        hasher.Add(0x556E7374);
        foreach (var id in _pending.Keys.OrderBy(k => k.Slot))
        {
            var p = _pending[id];
            hasher.Add(id);
            hasher.Add(p.StartTick);
            hasher.Add(p.EndTick);
            hasher.Add(p.StartHitTick);
        }

        hasher.Add(_cooldownUntil.Count);
        foreach (var id in _cooldownUntil.Keys.OrderBy(k => k.Slot))
        {
            hasher.Add(id);
            hasher.Add(_cooldownUntil[id]);
        }
    }

    /// <summary>
    /// Completes a finished player wind-up, applying cooldown only when relocation succeeds.
    /// </summary>
    void Finish(World world, PopulationData? data, int slot, CharacterId id, CharacterCold cold)
    {
        var faction = world.Players.OfCharacter(cold);
        string name = world.ShownName(cold, ShownPlace.Notice);
        if (!TryRelocate(world, data, slot, id, cold, out _))
        {
            if (faction is not null) world.Post(faction, Loc.Tr("Could not find a safe spot to unstuck {1}.", name));
            return;
        }

        long cooldownTicks = Math.Max(1, (long)MathF.Ceiling(CooldownSeconds / world.TickSeconds));
        _cooldownUntil[id] = world.Tick + cooldownTicks;
        if (faction is not null) world.Post(faction, Loc.Tr("{1} has been unstuck.", name));
    }

    /// <summary>
    /// Why <paramref name="id"/> cannot unstuck right now (empty string when the character is gone), or null when eligible.
    /// </summary>
    string? BlockReason(World world, CombatSystem? combat, CharacterId id, bool checkCooldown, out int slot, out CharacterCold? cold)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out slot) || table.Cold(slot) is not { IsPlayer: true } found)
        {
            cold = null;
            return "";
        }

        cold = found;
        string Name() => world.ShownName(found, ShownPlace.Notice);
        if (cold.Medical is { Dead: true }) return Loc.Tr("{1} cannot unstuck while dead.", Name());
        if (cold.IsImprisoned) return Loc.Tr("{1} cannot unstuck while imprisoned.", Name());
        if (!cold.CarriedBy.IsNone) return Loc.Tr("{1} cannot unstuck while being carried.", Name());
        if (Bodies.CharacterFacts.InCombat(world, combat, id, slot, cold))
            return Loc.Tr("{1} cannot unstuck while in combat.", Name());

        if (checkCooldown && _cooldownUntil.TryGetValue(id, out long until) && world.Tick < until)
        {
            int seconds = Math.Max(1, (int)MathF.Ceiling((until - world.Tick) * world.TickSeconds));
            return Loc.Tr("{1} cannot unstuck yet ({2} remaining).", Name(), FormatDuration(seconds));
        }

        return null;
    }

    /// <summary>
    /// Drops expired or dead entries from <see cref="_cooldownUntil"/>.
    /// </summary>
    void PruneCooldowns(World world)
    {
        if (_cooldownUntil.Count == 0) return;

        List<CharacterId>? expired = null;
        foreach (var (id, until) in _cooldownUntil)
        {
            if (world.Tick >= until || !world.Characters.IsAlive(id)) (expired ??= []).Add(id);
        }

        if (expired is null) return;

        foreach (var id in expired) _cooldownUntil.Remove(id);
    }

    /// <summary>
    /// Formats <paramref name="seconds"/> as <c>m:ss</c> (universal across languages).
    /// </summary>
    static string FormatDuration(int seconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");

    #endregion

    #region Returning characters

    /// <summary>
    /// A departed player may return between ticks or while still suspended. Only an active tick can move them.
    /// </summary>
    internal void CheckOnReturn(CharacterId id, Vector3 position) => _returning[id] = position;

    /// <summary>
    /// Checks each return once, waiting through login protection and local navmesh loading. A new departure or fight cancels the check.
    /// </summary>
    int CheckReturns(World world, PopulationData? data, CombatSystem? combat, int most)
    {
        if (_returning.Count == 0) return 0;

        var table = world.Characters;
        var locks = world.SystemOf<LockSystem>();
        var nav = NavmeshWalkability.Of(world.Walkability)?.World;
        int moves = 0;
        foreach (var (id, origin) in _returning)
        {
            if (table.TryResolveKept(id, out int slot) && !table.Next[slot].Alive && table.Cold(slot) is { Departed: false })
                continue;

            if (BlockReason(world, combat, id, checkCooldown: false, out slot, out var cold) is not null
                || cold is not { Departed: false, DiedTick: < 0 })
            {
                _returning.Remove(id);
                continue;
            }

            var at = table.Next[slot].Position;
            if (nav is not null && locks is not null && !LabelsReady(nav, locks.Regions, origin, at)) continue;

            _returning.Remove(id);
            if (!TrappedOnReturn(world, data, locks, cold, origin, at)) continue;

            if (TryRelocate(world, data, slot, id, cold, out _, onReturn: true))
            {
                _pending.Remove(id);
                NotifyServerMove(world, cold, world.ShownName(cold, ShownPlace.Notice));
            }

            if (++moves == most) break;
        }

        return moves;
    }

    /// <summary>
    /// The navmesh streams in before the server's background gate pass. Neither missing nor stale labels establish an open exit.
    /// </summary>
    static bool LabelsReady(NavWorld nav, IGateRegions? regions, Vector3 origin, Vector3 at) =>
        regions is not null && (regions is not NavGateRegions labels || labels.Covers(nav, origin) && labels.Covers(nav, at));

    /// <summary>
    /// Only a blocked exit from the original enclosure warrants moving the character. Town influence alone extends far beyond the walls.
    /// </summary>
    static bool TrappedOnReturn(World world, PopulationData? data, LockSystem? locks, CharacterCold cold, Vector3 origin, Vector3 at)
    {
        int room = world.Sight.PlaceAtPoint(at);
        if (room >= 0 && world.Sight.PlaceAtPoint(origin) == room)
        {
            string building = world.Sight.PlaceKey(room);
            if (LockSystem.FirstDoor(world, building) is { IsGate: false } door && Barred(door)) return true;
        }

        if (locks?.Regions is not { } regions) return false;

        int code = regions.CodeAt(at);
        return code > 0 && regions.CodeAt(origin) == code && locks.ExitBlocked(world, code, Barred);

        bool Barred(Fixture door)
        {
            if (!IsForeignHuman(world, data, cold.Faction, door.Owner)) return false;
            if (world.Fixtures.HasOpenDoor(door.Building)) return false;
            if (world.Players.MayPassDoor(world, door, cold.Faction)) return false;
            if (world.Offline.Frozen(door.Owner)) return door.IsGate;

            return LockSystem.IsShutTo(world, cold, door.Building);
        }
    }

    /// <summary>
    /// Reports an automatic or operator relocation to the character's faction.
    /// </summary>
    static void NotifyServerMove(World world, CharacterCold cold, string name)
    {
        if (world.Players.OfCharacter(cold) is { } faction)
            world.Post(faction, Loc.Tr("{1} has been unstuck by the server.", name));
    }

    #endregion

    #region Relocation and safe-spot search

    /// <summary>
    /// Finds a safe walkable spot for <paramref name="cold"/> and moves it there cleanly, clearing orders, fixtures and ragdolls.
    /// </summary>
    bool TryRelocate(World world, PopulationData? data, int slot, CharacterId id, CharacterCold cold, out Vector3 to, bool onReturn = false)
    {
        var table = world.Characters;
        var from = table.Next[slot].Position;
        if (FindSafeSpot(world, data, cold, from, onReturn) is not { } spot)
        {
            to = from;
            return false;
        }

        _returning.Remove(id);
        ApplyRelocation(world, slot, id, cold, spot);
        to = spot;
        return true;
    }

    /// <summary>
    /// Moves <paramref name="slot"/> to <paramref name="spot"/>, releasing active orders, beds, chairs, turrets and ragdolls.
    /// </summary>
    static void ApplyRelocation(World world, int slot, CharacterId id, CharacterCold cold, Vector3 spot)
    {
        var table = world.Characters;
        PlayerOrders.Stop(world, slot, cold);
        if (cold.InSomething == HeldState.Bed) world.Fixtures.LeaveBed(world, id);
        else if (cold.IsImprisoned && world.Fixtures.ClearHold(world, id)) cold.PickingLock = null;

        cold.Gunning = null;
        cold.DrawAnchor = null;
        cold.Ai?.ClearSeatPose();
        world.SystemOf<RagdollSystem>()?.Drop(id);

        bool down = cold.Medical is { Incapacitated: true } or { PlayingDead: true };
        if (!down) TaskStart.Stand(table, slot);

        table.Next[slot].Position = spot;
        table.Next[slot].Velocity = Vector3.Zero;

        if (!cold.Carrying.IsNone && table.TryResolveNext(cold.Carrying, out int carriedSlot))
        {
            table.Next[carriedSlot].Position = spot;
            table.Next[carriedSlot].Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// Context shared across candidate checks during one safe-spot search.
    /// </summary>
    sealed class SearchContext(World world, PopulationData? data, int faction, Vector3 from, IWalkability walk, NavmeshWalkability? nav,
        IGateRegions? regions, int startCode, string? startBuilding, List<PlayerTown> foreignTowns, HashSet<int> foreignCodes, SearchCache cache)
    {
        /// <summary>
        /// The world being searched.
        /// </summary>
        public World World { get; } = world;

        /// <summary>
        /// Population data for faction relations and town exits (null in data-free worlds).
        /// </summary>
        public PopulationData? Data { get; } = data;

        /// <summary>
        /// The relocating character's faction index.
        /// </summary>
        public int Faction { get; } = faction;

        /// <summary>
        /// The character's starting position.
        /// </summary>
        public Vector3 From { get; } = from;

        /// <summary>
        /// World walkability service.
        /// </summary>
        public IWalkability Walk { get; } = walk;

        /// <summary>
        /// Underlying navmesh walkability when present.
        /// </summary>
        public NavmeshWalkability? Nav { get; } = nav;

        /// <summary>
        /// Gate-code regions when loaded.
        /// </summary>
        public IGateRegions? Regions { get; } = regions;

        /// <summary>
        /// Gate code at the character's start position (-1 when off-mesh or unknown).
        /// </summary>
        public int StartCode { get; } = startCode;

        /// <summary>
        /// Interior building id the character started inside, or null when outdoors.
        /// </summary>
        public string? StartBuilding { get; } = startBuilding;

        /// <summary>
        /// Non-allied human outposts within search range.
        /// </summary>
        public List<PlayerTown> ForeignTowns { get; } = foreignTowns;

        /// <summary>
        /// Enclosed gate codes belonging to <see cref="ForeignTowns"/>.
        /// </summary>
        public HashSet<int> ForeignCodes { get; } = foreignCodes;

        /// <summary>
        /// Reusable scratch list for <see cref="World.BuildingOwnersAt"/>.
        /// </summary>
        public List<int> OwnerScratch { get; } = [];

        /// <summary>
        /// The answers shared with the other searches.
        /// </summary>
        public SearchCache Cache { get; } = cache;

        /// <summary>
        /// A login rescue always needs confirmed outdoor ground, even when the enclosure has no matching town.
        /// </summary>
        public bool OnReturn { get; init; }
    }

    /// <summary>
    /// Answers that hold for every search of a group of characters, which mostly stand together: each costs a walk over the buildings or the ground.
    /// </summary>
    sealed class SearchCache
    {
        /// <summary>
        /// Whether each polygon walked so far leads out (<see cref="NavFrontier.LeadsOut"/>), by <see cref="NavRef.Key"/> in
        /// <see cref="_leadsOutWorld"/>.
        /// </summary>
        readonly Dictionary<long, bool> _leadsOut = [];

        /// <summary>
        /// The navmesh world <see cref="_leadsOut"/> was filled from (a newer world numbers its zones' slots anew).
        /// </summary>
        NavWorld? _leadsOutWorld;

        /// <summary>
        /// The outposts each faction holds a house in (<see cref="TownLookup.HeldOutposts"/>), as on <see cref="_heldTick"/>.
        /// </summary>
        readonly Dictionary<int, HashSet<int>> _held = [];

        /// <summary>
        /// The tick <see cref="_held"/> was filled on.
        /// </summary>
        long _heldTick = -1;

        /// <summary>
        /// Whether the ground <paramref name="polygon"/> lies on in <paramref name="world"/> leads out of the loaded zones
        /// (<see cref="NavFrontier.LeadsOut"/>).
        /// </summary>
        public bool Leads(NavWorld world, NavRef polygon)
        {
            if (!ReferenceEquals(_leadsOutWorld, world))
            {
                _leadsOut.Clear();
                _leadsOutWorld = world;
            }

            return NavFrontier.LeadsOut(world, polygon, _leadsOut);
        }

        /// <summary>
        /// The numbers of the other factions' outposts <paramref name="faction"/> holds a house in on this tick.
        /// </summary>
        public HashSet<int> HeldOutposts(World world, int faction)
        {
            if (_heldTick != world.Tick)
            {
                _held.Clear();
                _heldTick = world.Tick;
            }

            if (_held.TryGetValue(faction, out var held)) return held;

            held = [];
            TownLookup.HeldOutposts(world, faction, held);
            _held[faction] = held;
            return held;
        }

        /// <summary>
        /// Forgets every answer.
        /// </summary>
        public void Clear()
        {
            _leadsOut.Clear();
            _leadsOutWorld = null;
            _held.Clear();
            _heldTick = -1;
        }
    }

    /// <summary>
    /// Finds the nearest safe walkable spot for <paramref name="cold"/> starting at <paramref name="from"/>, avoiding water, closed doors,
    /// locked buildings, foreign player buildings and foreign player towns.
    /// </summary>
    Vector3? FindSafeSpot(World world, PopulationData? data, CharacterCold cold, Vector3 from, bool onReturn)
    {
        var walk = world.Walkability;
        var nav = NavmeshWalkability.Of(walk);
        var regions = world.SystemOf<LockSystem>()?.Regions;
        int startCode = regions is not null ? AssaultGoals.CodeOrNear(regions, from) : -1;
        string? startBuilding = nav?.InteriorNear(from, 8f);

        var foreignTowns = ForeignTownsNear(world, data, cold.Faction, from, _cache);
        var foreignCodes = ForeignTownGateCodes(world, data, regions, foreignTowns);
        var ctx = new SearchContext(world, data, cold.Faction, from, walk, nav, regions, startCode, startBuilding, foreignTowns, foreignCodes,
            _cache) { OnReturn = onReturn };

        var trappedTown = ForeignTownAt(foreignTowns, from) ?? ForeignTownByCode(world, data, regions, foreignTowns, startCode);
        if (trappedTown is not null) return FindOutsideForeignTown(ctx, trappedTown);
        if (onReturn) return FindNearAnchor(ctx, from, minDist: 0f, mustBeOpenWorld: true);

        bool onValidSurface = nav is not null && nav.IsOnSurface(from.X, from.Z, from.Y)
            && (startBuilding is null || !IsForeignPlayerBuilding(world, data, cold.Faction, startBuilding));
        float minDist = onValidSurface ? MinNudge : 0f;

        if (FindNearAnchor(ctx, from, minDist, mustBeOpenWorld: false) is { } found) return found;

        // If already on a valid surface and the nudged search found nothing, try allowing a shorter move before failing.
        return minDist > 0 ? FindNearAnchor(ctx, from, 0f, mustBeOpenWorld: false) : null;
    }

    /// <summary>
    /// Finds the nearest safe open-world spot outside <paramref name="town"/> when a character is trapped inside a foreign player outpost.
    /// </summary>
    static Vector3? FindOutsideForeignTown(SearchContext ctx, PlayerTown town)
    {
        var anchors = BuildExitAnchors(ctx, town);
        foreach (var anchor in anchors)
        {
            if (FindNearAnchor(ctx, anchor, minDist: 0f, mustBeOpenWorld: true) is { } spot) return spot;
        }

        return null;
    }

    /// <summary>
    /// Candidate open-world anchor points just outside <paramref name="town"/>, nearest to <see cref="SearchContext.From"/> first.
    /// </summary>
    static List<Vector3> BuildExitAnchors(SearchContext ctx, PlayerTown town)
    {
        float exitDist = town.Radius + TownBuffer + TownExitMargin;
        var centre = new Vector2(town.Position.X, town.Position.Z);
        var offset = new Vector2(ctx.From.X - centre.X, ctx.From.Z - centre.Y);
        var outward = offset.LengthSquared() > 1e-4f ? Vector2.Normalize(offset) : Vector2.UnitX;

        var candidates = new List<Vector2>(10) { centre + outward * exitDist };
        if (ctx.Data is not null)
        {
            var gateExit = TownExit.Of(ctx.World, ctx.Data.Db, ctx.Regions, town, new Dictionary<string, GameRecord?>(StringComparer.Ordinal));
            if (Vector2.Distance(gateExit, centre) > town.Radius + TownBuffer) candidates.Add(gateExit);
        }

        for (int k = 0; k < 8; k++)
        {
            float angle = k * MathF.PI / 4f;
            var dir = new Vector2(StrictMathF.Cos(angle), StrictMathF.Sin(angle));
            candidates.Add(centre + dir * exitDist);
        }

        var from2 = new Vector2(ctx.From.X, ctx.From.Z);
        var ordered = new List<Vector3>(candidates.Count);
        foreach (var p in candidates.OrderBy(p => Vector2.DistanceSquared(p, from2)))
        {
            float y = ctx.Walk.TerrainHeight(p.X, p.Y);
            ordered.Add(new Vector3(p.X, y, p.Y));
        }

        return ordered;
    }

    /// <summary>
    /// Searches the loaded navmesh (or falls back to 2D walkability rings) around <paramref name="anchor"/> for a valid landing spot.
    /// </summary>
    static Vector3? FindNearAnchor(SearchContext ctx, Vector3 anchor, float minDist, bool mustBeOpenWorld)
    {
        var navWorld = ctx.Nav?.World;
        if (navWorld is not null && navWorld.Contains(WorldLayout.ZoneOf(anchor.X, anchor.Z)))
        {
            var radii = mustBeOpenWorld ? ExitRadii : SameFloorRadii;
            if (SearchNavPasses(ctx, navWorld, anchor, radii, SameFloorSlack, minDist, mustBeOpenWorld, requireConnected: true) is { } same)
                return same;

            var wide = mustBeOpenWorld ? ExitRadii : AnyFloorRadii;
            if (SearchNavPasses(ctx, navWorld, anchor, wide, float.PositiveInfinity, minDist, mustBeOpenWorld, requireConnected: true) is { } any)
                return any;

            if (SearchNavPasses(ctx, navWorld, anchor, wide, float.PositiveInfinity, minDist, mustBeOpenWorld, requireConnected: false) is { } loose)
                return loose;
        }

        // A login must not drop a character on fallback terrain in a zone whose walls have yet to load.
        if (ctx.OnReturn && navWorld is not null) return null;

        return SearchWalkableRings(ctx, anchor, minDist, mustBeOpenWorld);
    }

    /// <summary>
    /// Runs expanding navmesh polygon searches over <paramref name="radii"/>, preferring open-world gate code when starting off-mesh.
    /// </summary>
    static Vector3? SearchNavPasses(SearchContext ctx, NavWorld navWorld, Vector3 anchor, float[] radii, float heightSlack,
        float minDist, bool mustBeOpenWorld, bool requireConnected)
    {
        bool preferOpen = !mustBeOpenWorld && ctx.StartCode < 0;
        foreach (float radius in radii)
        {
            if (TryFindNavSpot(ctx, navWorld, anchor, radius, heightSlack, minDist, mustBeOpenWorld, preferOpen, requireConnected) is { } spot)
                return spot;
        }

        if (!preferOpen) return null;

        foreach (float radius in radii)
        {
            if (TryFindNavSpot(ctx, navWorld, anchor, radius, heightSlack, minDist, mustBeOpenWorld, preferOpenCode: false, requireConnected)
                is { } spot)
                return spot;
        }

        return null;
    }

    /// <summary>
    /// Finds the nearest non-skipped navmesh polygon within <paramref name="radius"/> of <paramref name="anchor"/> and returns its safe landing point.
    /// </summary>
    static Vector3? TryFindNavSpot(SearchContext ctx, NavWorld navWorld, Vector3 anchor, float radius, float heightSlack,
        float minDist, bool mustBeOpenWorld, bool preferOpenCode, bool requireConnected)
    {
        bool Skip(NavRef polyRef)
        {
            var mesh = navWorld.Mesh(polyRef.Zone);
            int poly = polyRef.Polygon;
            byte area = mesh.Areas[poly];
            if (!NavArea.IsWalkable(area) || NavArea.IsWater(area) || area == NavArea.Door) return true;

            string? building = BuildingOf(mesh, poly);
            if (mustBeOpenWorld && building is not null) return true;
            if (building is not null && IsForbiddenBuilding(ctx, building)) return true;

            if (!TryLandingPoint(ctx, mesh, poly, anchor, minDist, out var landing)) return true;
            if (!IsSpotAllowed(ctx, landing, building, mustBeOpenWorld, preferOpenCode)) return true;

            return requireConnected && !ctx.Cache.Leads(navWorld, polyRef);
        }

        if (!navWorld.TryFindPolygon(anchor, radius, out var chosen, out _, Skip, heightSlack)) return null;

        var mesh = navWorld.Mesh(chosen.Zone);
        return TryLandingPoint(ctx, mesh, chosen.Polygon, anchor, minDist, out var spot) ? spot : null;
    }

    /// <summary>
    /// Computes an inset walkable landing point inside <paramref name="poly"/> that satisfies <paramref name="minDist"/> from the start position.
    /// </summary>
    static bool TryLandingPoint(SearchContext ctx, ZoneNavMesh mesh, int poly, Vector3 anchor, float minDist, out Vector3 landing)
    {
        var closest = NavWorld.ClosestPoint(mesh, poly, anchor);
        var centre = mesh.Centre(poly);
        float minDistSq = minDist * minDist;

        var pt = InsetTowardCentre(closest, centre);
        if (minDist > 0 && DistanceXzSq(pt, ctx.From) < minDistSq)
        {
            pt = centre;
            if (DistanceXzSq(pt, ctx.From) < minDistSq)
            {
                landing = default;
                return false;
            }
        }

        if (TryStandSpot(ctx, pt, out landing)) return true;
        if (pt != centre && (minDist <= 0 || DistanceXzSq(centre, ctx.From) >= minDistSq) && TryStandSpot(ctx, centre, out landing)) return true;

        landing = default;
        return false;
    }

    /// <summary>
    /// Pulls <paramref name="point"/> up to <see cref="EdgeInset"/> units toward <paramref name="centre"/> on XZ so characters land clear of edges.
    /// </summary>
    static Vector3 InsetTowardCentre(Vector3 point, Vector3 centre)
    {
        var toCentre = new Vector2(centre.X - point.X, centre.Z - point.Z);
        float len = toCentre.Length();
        if (len <= 1e-4f) return centre;

        float step = MathF.Min(EdgeInset, len);
        var moved = toCentre * (step / len);
        return new Vector3(point.X + moved.X, point.Y, point.Z + moved.Y);
    }

    /// <summary>
    /// Snaps <paramref name="pt"/> onto a reachable walkable surface at its floor height.
    /// </summary>
    static bool TryStandSpot(SearchContext ctx, Vector3 pt, out Vector3 landing)
    {
        if (!ctx.Walk.TryStand(pt.X, pt.Z, pt.Y, out float standY))
        {
            landing = default;
            return false;
        }

        if (ctx.Nav is not null && !ctx.Nav.IsOnSurface(pt.X, pt.Z, standY))
        {
            landing = default;
            return false;
        }

        landing = new Vector3(pt.X, standY, pt.Z);
        return true;
    }

    /// <summary>
    /// Fallback 2D ring search used when a zone's navmesh is not loaded (e.g. unloaded zone or synthetic walkability in tests).
    /// </summary>
    static Vector3? SearchWalkableRings(SearchContext ctx, Vector3 anchor, float minDist, bool mustBeOpenWorld)
    {
        const float step = 8f, maxReach = 400f;
        float minDistSq = minDist * minDist;
        var centre = new Vector2(anchor.X, anchor.Z);
        bool preferOpen = !mustBeOpenWorld && ctx.StartCode < 0;

        for (float r = minDist > 0 ? MathF.Max(step, minDist) : 0f; r <= maxReach; r += step)
        {
            int count = r == 0f ? 1 : Math.Max(8, (int)MathF.Ceiling(MathF.Tau * r / step));
            for (int k = 0; k < count; k++)
            {
                var p = r == 0f
                    ? centre
                    : centre + new Vector2(StrictMathF.Cos(k * MathF.Tau / count), StrictMathF.Sin(k * MathF.Tau / count)) * r;
                if (minDist > 0 && Vector2.DistanceSquared(p, new Vector2(ctx.From.X, ctx.From.Z)) < minDistSq) continue;
                if (WalkableSpots.GroundLevel(ctx.Walk, p) is not { } y) continue;

                var candidate = new Vector3(p.X, y, p.Y);
                if (IsSpotAllowed(ctx, candidate, building: null, mustBeOpenWorld, preferOpen)) return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="landing"/> obeys foreign-town, foreign-building and gate-code rules.
    /// </summary>
    static bool IsSpotAllowed(SearchContext ctx, Vector3 landing, string? building, bool mustBeOpenWorld, bool preferOpenCode)
    {
        if (ForeignTownAt(ctx.ForeignTowns, landing) is not null) return false;
        if (building is null && InForeignPlayerBuilding(ctx, landing)) return false;
        if (ctx.OnReturn)
        {
            if (ctx.World.Sight.PlaceAt(landing) >= 0) return false;
            if (ctx.Nav is { } nav && ctx.Regions is NavGateRegions labels && !labels.Covers(nav.World, landing)) return false;
        }

        if (ctx.Regions is null) return true;

        int candCode = ctx.Regions.CodeAt(landing);
        if (ctx.OnReturn && candCode < 0) return false;
        if (candCode > 0 && ctx.ForeignCodes.Contains(candCode)) return false;
        if (mustBeOpenWorld && candCode > 0) return false;
        if (!mustBeOpenWorld && ctx.StartCode >= 0 && candCode >= 0 && candCode != ctx.StartCode && candCode > 0) return false;
        if (preferOpenCode && candCode > 0) return false;

        return true;
    }

    /// <summary>
    /// The building id of <paramref name="poly"/> in <paramref name="mesh"/>, or null for outdoor ground.
    /// </summary>
    static string? BuildingOf(ZoneNavMesh mesh, int poly) =>
        mesh.BuildingOf is { } of && of[poly] is var b and >= 0 ? mesh.BuildingIds![b] : null;

    #endregion

    #region Foreign player town and building checks

    /// <summary>
    /// Whether <paramref name="owner"/> is another non-allied human faction relative to <paramref name="myFaction"/>.
    /// </summary>
    static bool IsForeignHuman(World world, PopulationData? data, int myFaction, int owner)
    {
        if (owner < 0 || owner == myFaction || !world.Players.IsHuman(owner)) return false;

        return !(data?.Relations is { } rel && rel.Knows(myFaction) && rel.Knows(owner) && rel.IsAlly(myFaction, owner));
    }

    /// <summary>
    /// Whether <paramref name="owner"/> is the character's own faction or an allied faction.
    /// </summary>
    static bool IsOwnOrAllied(PopulationData? data, int myFaction, int owner)
    {
        if (owner < 0) return false;
        if (owner == myFaction) return true;

        return data?.Relations is { } rel && rel.Knows(myFaction) && rel.Knows(owner) && rel.IsAlly(myFaction, owner);
    }

    /// <summary>
    /// Non-twin player outposts owned by a foreign non-allied human faction near <paramref name="from"/>, but those the character's faction holds a
    /// building in (<see cref="SearchCache.HeldOutposts"/>).
    /// </summary>
    static List<PlayerTown> ForeignTownsNear(World world, PopulationData? data, int myFaction, Vector3 from, SearchCache cache)
    {
        var towns = new List<PlayerTown>();
        foreach (var town in world.Buildings.Towns)
        {
            if (town.Twin || !IsForeignHuman(world, data, myFaction, town.Owner)) continue;

            float reach = town.Radius + TownBuffer + 1000f;
            if (DistanceXzSq(from, town.Position) > reach * reach) continue;
            if (cache.HeldOutposts(world, myFaction).Contains(town.Number)) continue;

            towns.Add(town);
        }

        return towns;
    }

    /// <summary>
    /// Enclosed gate codes belonging to <paramref name="foreignTowns"/>.
    /// </summary>
    static HashSet<int> ForeignTownGateCodes(World world, PopulationData? data, IGateRegions? regions, List<PlayerTown> foreignTowns)
    {
        var codes = new HashSet<int>();
        if (regions is null || data is null || foreignTowns.Count == 0) return codes;

        foreach (var town in foreignTowns)
        {
            int code = AssaultGoals.TownCode(world, data, regions, new CampaignTown(-1, town.Number), town.Position);
            if (code > 0) codes.Add(code);
        }

        return codes;
    }

    /// <summary>
    /// The first foreign player outpost whose buffered radius contains <paramref name="at"/>, or null.
    /// </summary>
    static PlayerTown? ForeignTownAt(List<PlayerTown> foreignTowns, Vector3 at)
    {
        foreach (var town in foreignTowns)
        {
            float r = town.Radius + TownBuffer;
            if (DistanceXzSq(at, town.Position) <= r * r) return town;
        }

        return null;
    }

    /// <summary>
    /// The foreign player outpost owning enclosed gate code <paramref name="gateCode"/>, or null.
    /// </summary>
    static PlayerTown? ForeignTownByCode(World world, PopulationData? data, IGateRegions? regions, List<PlayerTown> foreignTowns, int gateCode)
    {
        if (gateCode <= 0 || regions is null || data is null || foreignTowns.Count == 0) return null;

        foreach (var town in foreignTowns)
        {
            if (AssaultGoals.TownCode(world, data, regions, new CampaignTown(-1, town.Number), town.Position) == gateCode) return town;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="building"/> is forbidden as a landing interior: owned by a foreign human faction, or a shut (locked) building the
    /// character did not start inside.
    /// </summary>
    static bool IsForbiddenBuilding(SearchContext ctx, string building)
    {
        if (IsForeignPlayerBuilding(ctx.World, ctx.Data, ctx.Faction, building)) return true;
        if (string.Equals(building, ctx.StartBuilding, StringComparison.Ordinal)) return false;

        int owner = BuildingOwnerOf(ctx.World, building);
        return ctx.World.Fixtures.IsShut(building) && !IsOwnOrAllied(ctx.Data, ctx.Faction, owner);
    }

    /// <summary>
    /// Whether <paramref name="building"/> is owned by another non-allied human faction (either a built site or a bought town house).
    /// </summary>
    static bool IsForeignPlayerBuilding(World world, PopulationData? data, int myFaction, string building)
    {
        int owner = BuildingOwnerOf(world, building);
        return IsForeignHuman(world, data, myFaction, owner);
    }

    /// <summary>
    /// The owning faction of <paramref name="building"/> from placed sites or fixtures (-1 when unowned).
    /// </summary>
    static int BuildingOwnerOf(World world, string building)
    {
        if (world.Buildings.Find(building) is { } site && site.Owner >= 0) return site.Owner;

        return world.Fixtures.OwnerOf(building);
    }

    /// <summary>
    /// Whether <paramref name="at"/> falls inside the enclosed footprint of a complete building owned by a foreign human faction.
    /// </summary>
    static bool InForeignPlayerBuilding(SearchContext ctx, Vector3 at)
    {
        ctx.OwnerScratch.Clear();
        ctx.World.BuildingOwnersAt(at, ctx.OwnerScratch);
        foreach (int owner in ctx.OwnerScratch)
        {
            if (IsForeignHuman(ctx.World, ctx.Data, ctx.Faction, owner)) return true;
        }

        return false;
    }

    /// <summary>
    /// Squared horizontal distance between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    static float DistanceXzSq(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    #endregion
}
