using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// The one unified registry for code mods' shared furniture (<see cref="FurnitureUse"/> and <see cref="IFurniturePolicy"/>, docs/modding.md
/// "Furniture use"): owns the registered building rules, composable policies, shared <see cref="UseNode"/> cache, node reservations across machines,
/// training dummies, seats and beds, clip clocks, crew counts, and immutable <see cref="SharedSeatReach"/> (thread-safe for parallel AI claims).
/// Unregistered furniture pays one boolean check (<see cref="HasRegistered"/>) and zero allocations.
/// </summary>
public sealed class FurnitureRegistry : IHookHolder
{
    /// <summary>
    /// The maximum node count whose scratch arrays stay on the stack.
    /// </summary>
    const int StackNodes = 256;

    /// <summary>
    /// Squared distance within which a user stands/sits/lies on a node (they are placed directly on it, so only floating-point rounding counts).
    /// </summary>
    internal const float OnNodeSq = 0.01f;

    /// <summary>
    /// Composable furniture policies (<see cref="IFurniturePolicy"/>) registered through <c>ModContext.AddSystem</c> (may be asked from parallel AI
    /// bed searches; a throwing policy keeps the prior answer and is disabled from the next tick for that world).
    /// </summary>
    readonly ParallelHooks<IFurniturePolicy> _policies = new(0x4655524E, "furniture policy");

    /// <summary>
    /// Registered static building uses by BUILDING record id; null when no mod registered furniture.
    /// </summary>
    IReadOnlyDictionary<string, FurnitureUse>? _uses;

    /// <summary>
    /// Shared <see cref="UseNode"/> cache by BUILDING record id, filled lazily from <see cref="_db"/>.
    /// </summary>
    readonly ConcurrentDictionary<string, UseNode[]> _nodes = new(StringComparer.Ordinal);

    /// <summary>
    /// Active node holders per site or bed fixture id (<see cref="CharacterId.None"/>: free). Derived, not saved or hashed.
    /// </summary>
    readonly Dictionary<string, CharacterId[]> _holders = new(StringComparer.Ordinal);

    /// <summary>
    /// Per-tick cached arrived crew counts for registered machines and training dummies.
    /// </summary>
    readonly Dictionary<string, (long Tick, int Count)> _crews = new(StringComparer.Ordinal);

    /// <summary>
    /// Shared clip clocks for registered machines, training dummies, and seats (start tick, last used tick).
    /// </summary>
    readonly Dictionary<string, (long Start, long Last)> _clipClocks = new(StringComparer.Ordinal);

    /// <summary>
    /// Game database provided by <see cref="Configure"/>, for <see cref="NodesOf"/>.
    /// </summary>
    GameDatabase? _db;

    /// <summary>
    /// Precomputed <see cref="MachineData.MaxOperators"/> per registered seat BUILDING record that has at least one use node. Populated once in
    /// <see cref="Configure"/>; read-only afterward so parallel AI checks never allocate or lock.
    /// </summary>
    readonly Dictionary<string, int> _seatMaxUsers = new(StringComparer.Ordinal);

    /// <summary>
    /// Precomputed X/Z distance of the farthest use node on any registered seat plus 1; 0 when no seat is registered. Immutable once configured,
    /// so parallel <c>AiSystem.Think</c> reads it without synchronization.
    /// </summary>
    float _sharedSeatReach;

    /// <summary>
    /// Whether any building record is registered for shared furniture.
    /// </summary>
    public bool HasRegistered => _uses is { Count: > 0 };

    /// <summary>
    /// Whether any seat record is registered for shared furniture with at least one use node.
    /// </summary>
    internal bool HasSharedSeats => _seatMaxUsers.Count > 0;

    /// <summary>
    /// Whether BUILDING record <paramref name="record"/> is a registered shared seat with at least one use node.
    /// </summary>
    internal bool IsSharedSeat(string? record) => _seatMaxUsers.Count > 0 && record is not null && _seatMaxUsers.ContainsKey(record);

    /// <summary>
    /// Maximum concurrent users allowed on registered shared seat record <paramref name="record"/> (its <see cref="MachineData.MaxOperators"/>).
    /// </summary>
    internal int SeatMaxUsers(string record) => _seatMaxUsers.GetValueOrDefault(record, 1);

    /// <summary>
    /// The one way to compute a shared seat use node's world position and sitter facing (shared by <see cref="ProductionSystem"/> and
    /// <see cref="Ai.TownPlaceClaims"/> / <see cref="Ai.AiSystem"/> so ordered and autonomous sitters align identically, including on tilted benches).
    /// </summary>
    internal static (Vector3 Position, float Yaw) SeatNodePose(Vector3 origin, Quaternion rotation, float placementYaw, float effectiveYaw,
        in UseNode node, FurnitureNode rule)
    {
        var worldPos = origin + Vector3.Transform(node.At, rotation);
        float baseYaw = rule.FaceNode ? placementYaw : effectiveYaw;
        float yaw = MathF.IEEERemainder(baseYaw + node.Yaw, MathF.Tau);
        return (worldPos, yaw);
    }

    /// <summary>
    /// The one way to clear an autonomous sitter's shared clip start (<see cref="CharacterCold.OperateClipStart"/>) without disturbing an active
    /// explicit <see cref="CharacterTask.Operate"/> or bed sleep clock; no-op when already null.
    /// </summary>
    internal static void ClearSeatClipStart(in CharacterHot n, CharacterCold cold)
    {
        if (cold.OperateClipStart is not null && n.Task != (byte)CharacterTask.Operate && cold.InSomething != HeldState.Bed)
            cold.OperateClipStart = null;
    }

    /// <summary>
    /// Whether any <see cref="IFurniturePolicy"/> is registered.
    /// </summary>
    internal bool HasPolicies => _policies.Active;

    /// <summary>
    /// How far from its origin any registered shared seat can seat someone (farthest node X/Z offset + 1; 0 with no registered seats).
    /// Safe to read from parallel phases.
    /// </summary>
    internal float SharedSeatReach => _sharedSeatReach;

    /// <summary>
    /// Registers <paramref name="system"/> when it implements <see cref="IFurniturePolicy"/>.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _policies.Register(system, systemIndex);

    /// <summary>
    /// Adds faulted furniture policies to the world's state hash.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _policies.HashFaults(ref hash);

    /// <summary>
    /// Binds the registered furniture uses and database for this world and precomputes <see cref="SharedSeatReach"/>. Called once during world setup
    /// (and in tests that wire furniture directly).
    /// </summary>
    public void Configure(GameDatabase db, IReadOnlyDictionary<string, FurnitureUse>? furniture)
    {
        _db = db;
        _uses = furniture is { Count: > 0 } ? furniture : null;
        _nodes.Clear();
        _holders.Clear();
        _crews.Clear();
        _clipClocks.Clear();
        _seatMaxUsers.Clear();
        _sharedSeatReach = PrecomputeSeats(db, _uses, _seatMaxUsers);
    }

    /// <summary>
    /// The registered <see cref="FurnitureUse"/> for BUILDING record <paramref name="record"/>; null when unregistered.
    /// </summary>
    public FurnitureUse? UseOf(string record) => _uses is { Count: > 0 } all ? all.GetValueOrDefault(record) : null;

    /// <summary>
    /// The scaled <see cref="UseNode"/>s of BUILDING record <paramref name="record"/> (empty array when none or unknown), shared across machines,
    /// training dummies, and seats.
    /// </summary>
    internal UseNode[] NodesOf(string record) => _db is { } db ? NodesOf(db, record) : [];

    /// <summary>
    /// <see cref="NodesOf(string)"/> using an explicit <paramref name="db"/> so callers work even before <see cref="Configure"/> runs.
    /// </summary>
    internal UseNode[] NodesOf(GameDatabase db, string record) =>
        _nodes.TryGetValue(record, out var cached)
            ? cached
            : _nodes.GetOrAdd(record, static (id, d) => d.Find(id) is { } b ? FixtureRegistry.UseNodes(d, b) ?? [] : [], db);

    #region Policy evaluation

    /// <summary>
    /// Whether character <paramref name="character"/> of <paramref name="faction"/> may use <paramref name="node"/> of furniture
    /// <paramref name="site"/> (<paramref name="record"/>, owned by <paramref name="owner"/>): static <see cref="FurnitureNode.Private"/> followed
    /// by every registered <see cref="IFurniturePolicy.AllowsNode"/> (any refusal wins).
    /// </summary>
    internal bool AllowsNode(World world, CharacterId character, int faction, string site, string record, FurnitureKind kind, int owner,
        FurnitureUse use, int node)
    {
        bool allowed = !use.Node(node).Private || faction == owner;
        if (!allowed || !_policies.Active) return allowed;

        for (int i = 0; i < _policies.Count; i++)
        {
            if (!_policies.Asked(i, world.Tick)) continue;

            var ask = new FurnitureNodeAsk(world.Tick, character, site, record, kind, owner, node, allowed);
            try
            {
                allowed &= _policies[i].AllowsNode(world, ask);
            }
            catch (Exception e)
            {
                _policies.Threw(i, world.Tick, e);
            }
            if (!allowed) return false;
        }

        return allowed;
    }

    /// <summary>
    /// Effective priority level for <paramref name="node"/> (lower fills first): static <see cref="FurnitureNode.Priority"/>, then policies in order.
    /// </summary>
    internal int PriorityOf(World world, CharacterId character, string site, string record, FurnitureKind kind, int owner,
        FurnitureUse use, int node)
    {
        int priority = use.Node(node).Priority;
        if (!_policies.Active) return priority;

        for (int i = 0; i < _policies.Count; i++)
        {
            if (!_policies.Asked(i, world.Tick)) continue;

            var ask = new FurnitureNodeAsk(world.Tick, character, site, record, kind, owner, node, Allowed: true);
            try
            {
                priority = _policies[i].PriorityOf(world, ask, priority);
            }
            catch (Exception e)
            {
                _policies.Threw(i, world.Tick, e);
            }
        }

        return priority;
    }

    /// <summary>
    /// Effective animation clip name for <paramref name="node"/>: static <see cref="FurnitureNode.Clip"/> (falling back to
    /// <paramref name="fallback"/>), then policies in order.
    /// </summary>
    internal string? ClipOf(World world, CharacterId character, string site, string record, FurnitureKind kind, int owner,
        FurnitureUse use, int node, string? fallback)
    {
        string? clip = node >= 0 && use.Node(node).Clip is { Length: > 0 } own ? own : fallback;
        if (node < 0 || !_policies.Active) return clip;

        for (int i = 0; i < _policies.Count; i++)
        {
            if (!_policies.Asked(i, world.Tick)) continue;

            var ask = new FurnitureNodeAsk(world.Tick, character, site, record, kind, owner, node, Allowed: true);
            try
            {
                if (_policies[i].ClipOf(world, ask, clip) is { Length: > 0 } chosen) clip = chosen;
            }
            catch (Exception e)
            {
                _policies.Threw(i, world.Tick, e);
            }
        }

        return clip;
    }

    /// <summary>
    /// Whether the arrived crew of <paramref name="arrived"/> operators at <paramref name="site"/> is ready to work: <c>arrived >= minUsers</c>
    /// combined with every <see cref="IFurniturePolicy.CrewReady"/> (any refusal holds the crew waiting).
    /// </summary>
    internal bool CrewReady(World world, string site, string record, FurnitureKind kind, int owner, int arrived, int minUsers)
    {
        bool ready = arrived >= minUsers;
        if (!ready || !_policies.Active) return ready;

        for (int i = 0; i < _policies.Count; i++)
        {
            if (!_policies.Asked(i, world.Tick)) continue;

            var ask = new FurnitureCrewAsk(world.Tick, site, record, kind, owner, arrived, minUsers, ready);
            try
            {
                ready &= _policies[i].CrewReady(world, ask);
            }
            catch (Exception e)
            {
                _policies.Threw(i, world.Tick, e);
            }
            if (!ready) return false;
        }

        return ready;
    }

    /// <summary>
    /// Goal line shown while a crew waits at <paramref name="site"/>: <see cref="ProductionSystem.WaitingForCoworkers"/> unless a policy overrides it.
    /// </summary>
    internal string WaitGoal(World world, string site, string record, FurnitureKind kind, int owner, int arrived, int minUsers)
    {
        string current = ProductionSystem.WaitingForCoworkers;
        if (!_policies.Active) return current;

        for (int i = 0; i < _policies.Count; i++)
        {
            if (!_policies.Asked(i, world.Tick)) continue;

            var ask = new FurnitureCrewAsk(world.Tick, site, record, kind, owner, arrived, minUsers, Ready: false);
            try
            {
                if (_policies[i].WaitGoal(world, ask, current) is { Length: > 0 } text) current = text;
            }
            catch (Exception e)
            {
                _policies.Threw(i, world.Tick, e);
            }
        }

        return current;
    }

    #endregion

    #region Unified spot holding

    /// <summary>
    /// Ensures an explicit <see cref="CharacterTask.Operate"/> sitter on registered shared seat <paramref name="siteId"/> holds a node before
    /// autonomous AI seat claims run in the same tick (eliminates the one-tick ordering gap between command application and
    /// <see cref="ProductionSystem"/>). No-op when no shared seats are registered or the sitter already holds a node.
    /// </summary>
    internal void ReserveOperatorSeat(World world, int slot, string siteId)
    {
        if (!HasSharedSeats) return;
        var id = world.Characters.IdOf(slot);
        if (HeldNodeOf(siteId, id) >= 0) return;

        string record;
        int owner;
        Vector3 origin;
        Quaternion rotation;
        if (world.Fixtures.FindSeat(siteId) is { } seat)
        {
            (record, owner, origin, rotation) = (seat.Record, seat.Owner, seat.Position, SimRotation.AroundAxis(Vector3.UnitY, seat.PlacementYaw));
        }
        else if (world.Buildings.Find(siteId) is { Complete: true, Destroyed: false } built)
        {
            (record, owner, origin, rotation) = (built.Record, built.Owner, built.Position, built.Rotation);
        }
        else
        {
            return;
        }

        if (!IsSharedSeat(record) || UseOf(record) is not { } use) return;
        var nodes = NodesOf(record);
        if (nodes.Length == 0) return;

        HoldNode(world, slot, siteId, record, FurnitureKind.Seat, owner, origin, rotation, nodes, use,
            SeatMaxUsers(record), flatOnNode: false, claim: true, machine: world.Machines.Find(siteId), excludeYieldingAi: true);
    }

    /// <summary>
    /// Releases any node held by <paramref name="id"/> at <paramref name="key"/> (machine, training dummy, seat, or bed) and invalidates any
    /// cached per-tick crew count for <paramref name="key"/>. Serial phases only.
    /// </summary>
    internal void Release(string key, CharacterId id)
    {
        if (id.IsNone) return;
        _crews.Remove(key);
        if (!_holders.TryGetValue(key, out var holders)) return;

        int own = holders.AsSpan().IndexOf(id);
        if (own >= 0) holders[own] = CharacterId.None;
    }

    /// <summary>
    /// Drops all cached reservation, crew, and clip-clock state for a destroyed or removed site or bed fixture.
    /// </summary>
    internal void Forget(string key)
    {
        _holders.Remove(key);
        _crews.Remove(key);
        _clipClocks.Remove(key);
    }

    /// <summary>
    /// The node currently held by <paramref name="id"/> at <paramref name="key"/> (-1 when none). Does not claim or prune.
    /// </summary>
    internal int HeldNodeOf(string key, CharacterId id) =>
        !id.IsNone && _holders.TryGetValue(key, out var holders) ? holders.AsSpan().IndexOf(id) : -1;

    /// <summary>
    /// Unified node reservation and lookup for machines, training dummies, seats, and beds. Serial phases only.
    /// Prunes departed holders, seeds physically-placed users once after load (preventing slot-order stealing), preserves an already-held allowed
    /// node in O(nodes) with zero allocations (and keeps an already-sleeping bed occupant pinned on its node so dynamic policy changes never cause
    /// overlapping sleepers), prefers a free allowed node the user already stands on, and otherwise picks by lowest priority then nearest distance.
    /// Returns -1 when no allowed free node exists (or <paramref name="maxUsers"/> is already reached by others).
    /// </summary>
    internal int HoldNode(
        World world,
        int slot,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        int maxUsers,
        bool flatOnNode,
        bool claim,
        Machine? machine = null,
        Fixture? bed = null,
        bool excludeYieldingAi = false)
    {
        if (nodes.Length == 0) return -1;

        var table = world.Characters;
        var me = table.IdOf(slot);
        int faction = table.Cold(slot)?.Faction ?? -1;
        var from = table.Next[slot].Position;

        var holders = EnsureHolders(world, key, record, kind, owner, origin, rotation, nodes, use, flatOnNode, machine, bed);

        int own = PruneHolders(world, me, faction, key, record, kind, owner, origin, rotation, nodes, use, flatOnNode, machine, holders,
            out int otherHolders, out int nonYieldingOthers);
        if (own >= 0) return own;

        bool canEvictYielding = kind == FurnitureKind.Seat && excludeYieldingAi && nonYieldingOthers < maxUsers;
        if (otherHolders >= maxUsers && !canEvictYielding) return -1;

        if (otherHolders < maxUsers)
        {
            int free = FreeNodeStoodOn(world, me, faction, key, record, kind, owner, origin, rotation, nodes, use, flatOnNode, holders, from);
            if (free < 0) free = BestFreeNode(world, me, faction, key, record, kind, owner, origin, rotation, nodes, use, holders, from, bed);
            if (free >= 0)
            {
                if (claim) holders[free] = me;
                return free;
            }
        }

        // All free spots full or disallowed: an explicit sitter on a shared seat may displace one yielding autonomous player-outpost sitter.
        if (!canEvictYielding) return -1;

        return ClaimByEviction(world, me, faction, key, record, kind, owner, origin, rotation, nodes, use, holders, from, claim, machine);
    }

    /// <summary>
    /// <see cref="HoldNode"/>'s first step: clears the nodes of holders that left, and the caller's own when it no longer uses it or may no longer
    /// have it (a bed occupant keeps its node whatever the policy says), and counts the other holders and those among them that are not yielding
    /// autonomous sitters. The node the caller keeps, else -1.
    /// </summary>
    int PruneHolders(
        World world,
        CharacterId me,
        int faction,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        bool flatOnNode,
        Machine? machine,
        CharacterId[] holders,
        out int otherHolders,
        out int nonYieldingOthers)
    {
        var table = world.Characters;
        int own = -1;
        otherHolders = 0;
        nonYieldingOthers = 0;
        for (int i = 0; i < holders.Length; i++)
        {
            var h = holders[i];
            if (h.IsNone) continue;

            if (!IsActiveUser(table, h, key, machine, kind, origin, rotation, nodes[i].At, flatOnNode, out int hSlot))
            {
                holders[i] = CharacterId.None;
                continue;
            }

            if (h == me)
            {
                if (kind == FurnitureKind.Bed || AllowsNode(world, me, faction, key, record, kind, owner, use, i)) own = i;
                else holders[i] = CharacterId.None;

                continue;
            }

            otherHolders++;
            if (!(kind == FurnitureKind.Seat && IsYieldingAiSeatHolder(table, hSlot, key, machine))) nonYieldingOthers++;
        }

        return own;
    }

    /// <summary>
    /// <see cref="HoldNode"/>'s first choice under capacity: a free allowed node the character already physically stands, sits or lies on.
    /// -1: none.
    /// </summary>
    int FreeNodeStoodOn(
        World world,
        CharacterId me,
        int faction,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        bool flatOnNode,
        CharacterId[] holders,
        Vector3 from)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            if (!holders[i].IsNone) continue;
            if (!AllowsNode(world, me, faction, key, record, kind, owner, use, i)) continue;
            if (IsOnNode(origin, rotation, nodes[i].At, from, flatOnNode)) return i;
        }

        return -1;
    }

    /// <summary>
    /// <see cref="HoldNode"/>'s second choice under capacity: the free allowed node of the lowest priority, then the nearest to
    /// <paramref name="from"/>; a bed's bad nodes are taken only when no other is left. -1: none.
    /// </summary>
    int BestFreeNode(
        World world,
        CharacterId me,
        int faction,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        CharacterId[] holders,
        Vector3 from,
        Fixture? bed)
    {
        bool skipBad = bed is { BadNodes.Count: > 0 };
        int passes = skipBad ? 2 : 1;
        int best = -1;
        for (int pass = 0; pass < passes && best < 0; pass++)
        {
            int bestLevel = int.MaxValue;
            float bestDist = float.MaxValue;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (!holders[i].IsNone || !AllowsNode(world, me, faction, key, record, kind, owner, use, i)
                    || (skipBad && pass == 0 && FixtureRegistry.IsBadNode(bed!, i, world.GameHours)))
                {
                    continue;
                }

                var nodeAt = origin + Vector3.Transform(nodes[i].At, rotation);
                float d = Vector3.DistanceSquared(nodeAt, from);
                int level = PriorityOf(world, me, key, record, kind, owner, use, i);
                if (level < bestLevel || (level == bestLevel && d < bestDist))
                    (best, bestLevel, bestDist) = (i, level, d);
            }
        }

        return best;
    }

    /// <summary>
    /// <see cref="HoldNode"/>'s last step on a full shared seat: picks the best allowed node among the free ones and those of yielding autonomous
    /// sitters (<see cref="IsYieldingAiSeatHolder"/>); when the chosen node is free (the seat is full because a yielding sitter holds another node),
    /// the first yielding sitter found is put off instead, to stay within the seat's users. -1: no such node.
    /// </summary>
    int ClaimByEviction(
        World world,
        CharacterId me,
        int faction,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        CharacterId[] holders,
        Vector3 from,
        bool claim,
        Machine? machine)
    {
        var table = world.Characters;
        int chosenNode = -1;
        int chosenEvictSlot = -1;
        int chosenLevel = int.MaxValue;
        float chosenDist = float.MaxValue;
        int fallbackYieldNode = -1;
        int fallbackYieldSlot = -1;
        for (int i = 0; i < nodes.Length; i++)
        {
            var h = holders[i];
            int yieldSlot = -1;
            if (!h.IsNone)
            {
                if (!table.TryResolveNext(h, out int hSlot) || !IsYieldingAiSeatHolder(table, hSlot, key, machine)) continue;
                yieldSlot = hSlot;
                if (fallbackYieldNode < 0) (fallbackYieldNode, fallbackYieldSlot) = (i, hSlot);
            }

            if (!AllowsNode(world, me, faction, key, record, kind, owner, use, i)) continue;

            var nodeAt = origin + Vector3.Transform(nodes[i].At, rotation);
            float d = Vector3.DistanceSquared(nodeAt, from);
            int level = PriorityOf(world, me, key, record, kind, owner, use, i);
            if (level < chosenLevel || (level == chosenLevel && d < chosenDist))
                (chosenNode, chosenEvictSlot, chosenLevel, chosenDist) = (i, yieldSlot, level, d);
        }

        if (chosenNode < 0) return -1;
        int evictSlot = chosenEvictSlot >= 0 ? chosenEvictSlot : fallbackYieldSlot;
        int evictNode = chosenEvictSlot >= 0 ? chosenNode : fallbackYieldNode;
        if (evictSlot < 0) return -1;

        if (claim)
        {
            Ai.TownPlaceClaims.EvictFromSeat(world, evictSlot, key);
            if (evictNode != chosenNode) holders[evictNode] = CharacterId.None;
            holders[chosenNode] = me;
        }

        return chosenNode;
    }

    /// <summary>
    /// Strictly read-only check of whether character <paramref name="slot"/> has an existing or available allowed node on this registered furniture.
    /// Never mutates <see cref="_holders"/> or any holder array, and allocates zero bytes, so it is safe to call from both serial gates and parallel
    /// AI bed searches (<see cref="FixtureRegistry.FindBed"/>, <see cref="Ai.HomeBedClaims"/>).
    /// </summary>
    internal bool HasNodeFor(
        World world,
        int slot,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        int maxUsers,
        bool flatOnNode,
        Machine? machine = null,
        Fixture? bed = null,
        bool excludeYieldingAi = false)
    {
        if (nodes.Length == 0 || maxUsers <= 0) return false;

        var table = world.Characters;
        var me = table.IdOf(slot);
        int faction = table.Cold(slot)?.Faction ?? -1;

        if (_holders.TryGetValue(key, out var holders) && holders.Length == nodes.Length)
        {
            int otherHolders = 0;
            bool anyFreeAllowed = false;
            for (int i = 0; i < holders.Length; i++)
            {
                var h = holders[i];
                if (!h.IsNone && h == me)
                {
                    if (IsActiveUser(table, h, key, machine, kind, origin, rotation, nodes[i].At, flatOnNode, out _)
                        && (kind == FurnitureKind.Bed || AllowsNode(world, me, faction, key, record, kind, owner, use, i)))
                    {
                        return true;
                    }
                    if (!anyFreeAllowed && AllowsNode(world, me, faction, key, record, kind, owner, use, i)) anyFreeAllowed = true;
                    continue;
                }

                if (!h.IsNone && IsActiveUser(table, h, key, machine, kind, origin, rotation, nodes[i].At, flatOnNode, out int hSlot)
                    && !(excludeYieldingAi && kind == FurnitureKind.Seat && IsYieldingAiSeatHolder(table, hSlot, key, machine)))
                {
                    otherHolders++;
                }
                else if (!anyFreeAllowed && AllowsNode(world, me, faction, key, record, kind, owner, use, i))
                {
                    anyFreeAllowed = true;
                }
            }

            return otherHolders < maxUsers && anyFreeAllowed;
        }

        // No holder array seeded yet: check capacity for beds and find any allowed node not physically held by an existing bed occupant.
        if (kind == FurnitureKind.Bed && bed is not null)
        {
            if (FixtureRegistry.Holds(table, bed, me)) return true;
            if (FixtureRegistry.HeldCount(table, bed) >= maxUsers) return false;

            var occupants = bed.Occupants;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (!AllowsNode(world, me, faction, key, record, kind, owner, use, i)) continue;
                bool taken = false;
                for (int k = 0; k < occupants.Count; k++)
                {
                    if (IsActiveUser(table, occupants[k], key, null, FurnitureKind.Bed, origin, rotation, nodes[i].At, flatOnNode, out int s)
                        && IsOnNode(origin, rotation, nodes[i].At, table.Next[s].Position, flatOnNode))
                    {
                        taken = true;
                        break;
                    }
                }
                if (!taken) return true;
            }

            return false;
        }

        // No holder array seeded yet: check capacity for unseeded shared seats (post-load resting townspeople and active operators).
        if (kind == FurnitureKind.Seat)
        {
            return UnseededSeatHasNode(world, slot, faction, key, record, owner, origin, rotation, nodes, use, maxUsers, flatOnNode, machine,
                excludeYieldingAi);
        }

        for (int i = 0; i < nodes.Length; i++)
            if (AllowsNode(world, me, faction, key, record, kind, owner, use, i)) return true;

        return false;
    }

    /// <summary>
    /// <see cref="HasNodeFor"/> on a shared seat no one holds a node of yet (after a load): counts the characters operating it and those resting on
    /// one of its nodes (yielding autonomous sitters left out with <paramref name="excludeYieldingAi"/>), then looks for an allowed node none of them
    /// sits on. Read-only, so safe from parallel searches.
    /// </summary>
    bool UnseededSeatHasNode(
        World world,
        int slot,
        int faction,
        string key,
        string record,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        int maxUsers,
        bool flatOnNode,
        Machine? machine,
        bool excludeYieldingAi)
    {
        var table = world.Characters;
        var me = table.IdOf(slot);

        const int stackLimit = 64;
        Span<bool> takenNodes = nodes.Length <= stackLimit ? stackalloc bool[nodes.Length] : new bool[nodes.Length];
        int otherCount = 0;
        for (int s = 0; s < table.HighWater; s++)
        {
            ref readonly var n = ref table.Next[s];
            if (!n.Alive || s == slot) continue;
            var c = table.Cold(s);
            if (c is null) continue;

            bool operates = OperatesHere(in n, c, key, machine);
            bool rests = !operates && n.Task == (byte)CharacterTask.Rest && IsRestingCandidate(c)
                && !(excludeYieldingAi && Ai.SquadAutonomy.YieldsSeat(c.Ai!));
            if (!operates && !rests) continue;

            bool matchedNode = false;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (!takenNodes[i] && IsOnNode(origin, rotation, nodes[i].At, n.Position, flatOnNode))
                {
                    takenNodes[i] = true;
                    matchedNode = true;
                    break;
                }
            }

            if (operates || matchedNode) otherCount++;
        }

        if (otherCount >= maxUsers) return false;
        for (int i = 0; i < nodes.Length; i++)
            if (!takenNodes[i] && AllowsNode(world, me, faction, key, record, FurnitureKind.Seat, owner, use, i)) return true;

        return false;
    }

    /// <summary>
    /// Returns the holder array for <paramref name="key"/>, creating and seeding it from physically placed active users once (for post-load
    /// consistency so a lower-slot walker never steals a standing user's node).
    /// </summary>
    CharacterId[] EnsureHolders(
        World world,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        bool flatOnNode,
        Machine? machine,
        Fixture? bed)
    {
        if (_holders.TryGetValue(key, out var existing) && existing.Length == nodes.Length) return existing;

        var holders = new CharacterId[nodes.Length];
        holders.AsSpan().Fill(CharacterId.None);
        _holders[key] = holders;

        var table = world.Characters;
        if (kind == FurnitureKind.Bed && bed is not null)
        {
            var occupants = bed.Occupants;
            for (int k = 0; k < occupants.Count; k++)
            {
                var id = occupants[k];
                if (!IsActiveUser(table, id, key, null, FurnitureKind.Bed, origin, rotation, Vector3.Zero, flatOnNode, out int s)) continue;
                TrySeedOnNode(world, holders, id, table.Cold(s)?.Faction ?? -1, table.Next[s].Position, key, record, kind, owner, origin, rotation,
                    nodes, use, flatOnNode);
            }

            return holders;
        }

        // One-time post-load scan for machines, training dummies, and seats: lock anyone already standing/sitting on a node before walkers pick.
        for (int s = 0; s < table.HighWater; s++)
        {
            ref readonly var n = ref table.Next[s];
            if (!n.Alive) continue;
            var id = table.IdOf(s);
            bool active = IsActiveUser(table, id, key, machine, kind, origin, rotation, Vector3.Zero, flatOnNode, out _)
                || (kind == FurnitureKind.Seat && n.Task == (byte)CharacterTask.Rest && IsRestingCandidate(table.Cold(s)));
            if (!active) continue;
            TrySeedOnNode(world, holders, id, table.Cold(s)?.Faction ?? -1, n.Position, key, record, kind, owner, origin, rotation,
                nodes, use, flatOnNode);
        }

        return holders;
    }

    void TrySeedOnNode(
        World world,
        CharacterId[] holders,
        CharacterId id,
        int faction,
        Vector3 pos,
        string key,
        string record,
        FurnitureKind kind,
        int owner,
        Vector3 origin,
        Quaternion rotation,
        UseNode[] nodes,
        FurnitureUse use,
        bool flatOnNode)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            if (!holders[i].IsNone) continue;
            if (!IsOnNode(origin, rotation, nodes[i].At, pos, flatOnNode)) continue;
            if (!AllowsNode(world, id, faction, key, record, kind, owner, use, i)) continue;

            holders[i] = id;
            return;
        }
    }

    internal static bool IsOnNode(Vector3 origin, Quaternion rotation, Vector3 localNode, Vector3 pos, bool flat)
    {
        var at = origin + Vector3.Transform(localNode, rotation);
        var d = at - pos;
        float sq = flat ? d.X * d.X + d.Z * d.Z : d.LengthSquared();
        return sq < OnNodeSq;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> can autonomously hold or occupy a seat: has an AI mind whose seat is reachable, is not imprisoned, carried,
    /// incapacitated, or inside a bed or cage.
    /// </summary>
    internal static bool IsRestingCandidate(CharacterCold? cold) =>
        cold is { Ai: { SeatUnreachable: false }, IsImprisoned: false, InSomething: HeldState.None, Medical.Incapacitated: not true }
        && cold.CarriedBy.IsNone;

    /// <summary>
    /// Whether the holder at <paramref name="slot"/> of seat <paramref name="key"/> is an autonomous sitter whose squad yields seats
    /// (<see cref="Ai.SquadAutonomy.YieldsSeat"/>), so an explicit sitter may put it off; one running an explicit operate task there is not.
    /// </summary>
    static bool IsYieldingAiSeatHolder(CharacterTable table, int slot, string key, Machine? machine)
    {
        if ((uint)slot >= (uint)table.HighWater || !table.Next[slot].Alive) return false;
        var cold = table.Cold(slot);
        if (cold?.Ai is not { } mind || !Ai.SquadAutonomy.YieldsSeat(mind)) return false;

        return !OperatesHere(in table.Next[slot], cold, key, machine);
    }

    /// <summary>
    /// Whether the character runs an operate task at <paramref name="key"/> (on <paramref name="machine"/> when it is one, else by its operate site):
    /// the one test of an explicit user for the holder checks.
    /// </summary>
    static bool OperatesHere(in CharacterHot n, CharacterCold cold, string key, Machine? machine) =>
        n.Task == (byte)CharacterTask.Operate && (machine is not null ? ProductionSystem.OperatesAt(cold, key, machine) : cold.OperateSite == key);

    static bool IsActiveUser(CharacterTable table, CharacterId id, string key, Machine? machine, FurnitureKind kind, Vector3 origin,
        Quaternion rotation, Vector3 localNode, bool flatOnNode, out int slot)
    {
        slot = -1;
        if (id.IsNone || !table.TryResolveNext(id, out slot) || !table.Next[slot].Alive) return false;

        var cold = table.Cold(slot);
        if (cold is null) return false;

        if (kind == FurnitureKind.Bed)
            return cold.InSomething == HeldState.Bed && cold.InWhat == key;

        if (table.Next[slot].Task == (byte)CharacterTask.Operate) return OperatesHere(in table.Next[slot], cold, key, machine);

        if (kind == FurnitureKind.Seat && IsRestingCandidate(cold))
        {
            var mind = cold.Ai!;
            if (mind.SeatHold?.Key == key || mind.SitHold?.Key == key) return true;

            // Post-load grace: a character already resting physically on this node keeps it until its squad claims.
            if (table.Next[slot].Task == (byte)CharacterTask.Rest && IsOnNode(origin, rotation, localNode, table.Next[slot].Position, flatOnNode))
                return true;
        }

        return false;
    }

    #endregion

    #region Shared clip clocks and crew counts

    /// <summary>
    /// Shared clip clock start tick for a registered machine, training dummy, or seat: preserved while used on the previous tick or by an already
    /// seated autonomous AI user on the same seat, else started now. Returns null for unregistered furniture.
    /// </summary>
    internal long? ClipClock(World world, string key, string record)
    {
        if (UseOf(record) is null) return null;

        long tick = world.Tick;
        if (_clipClocks.TryGetValue(key, out var clock) && clock.Last >= tick - 1)
        {
            _clipClocks[key] = (clock.Start, tick);
            return clock.Start;
        }

        long start = ActiveSeatClock(world, key, exclude: CharacterId.None) ?? tick;
        _clipClocks[key] = (start, tick);
        return start;
    }

    /// <summary>
    /// Refreshes <see cref="_clipClocks"/> serially in <see cref="Ai.AiSystem.RevalidateSeats"/> for every active shared seat before parallel
    /// <see cref="Ai.AiSystem.Think"/> runs, scanning holders in deterministic node index order so parallel sitters read a settled clock with zero
    /// contention or thread-order dependence.
    /// </summary>
    internal void RefreshSeatClocks(World world)
    {
        if (!HasSharedSeats || _holders.Count == 0) return;

        long tick = world.Tick;
        foreach (var (key, _) in _holders)
        {
            if (ActiveSeatClock(world, key, exclude: CharacterId.None) is { } start)
                _clipClocks[key] = (start, tick);
        }
    }

    /// <summary>
    /// Read-only lookup of the tick-settled shared clip clock for <paramref name="key"/> (safe from parallel <see cref="Ai.AiSystem.Think"/>;
    /// returns null when no sitter was seated at the start of <paramref name="tick"/>).
    /// </summary>
    internal long? ReadSeatClock(string key, long tick) =>
        _clipClocks.TryGetValue(key, out var clock) && clock.Last == tick ? clock.Start : null;

    /// <summary>
    /// Active shared clip clock start tick of any other character currently seated on <paramref name="key"/> (either operating or resting with a
    /// sit clip); null when no other user is seated there yet.
    /// </summary>
    long? ActiveSeatClock(World world, string key, CharacterId exclude)
    {
        if (!_holders.TryGetValue(key, out var holders)) return null;

        var table = world.Characters;
        for (int i = 0; i < holders.Length; i++)
        {
            var other = holders[i];
            if (other.IsNone || other == exclude || !table.TryResolveNext(other, out int s) || !table.Next[s].Alive) continue;
            if (table.Cold(s) is not { OperateClipStart: { } start } cold) continue;

            var task = (CharacterTask)table.Next[s].Task;
            if ((task == CharacterTask.Operate && cold.Operating && cold.OperateSite == key)
                || (task == CharacterTask.Rest && cold.Ai is { SitClip: not null } mind
                    && (mind.SeatHold?.Key == key || mind.SitHold?.Key == key)))
            {
                return start;
            }
        }

        return null;
    }

    /// <summary>
    /// Shared clip clock start tick for a sleeper in a registered bed: matches another sleeper already in that bed, else now. Null for unregistered beds.
    /// </summary>
    internal long? SleepClock(World world, Fixture bed, CharacterId sleeper)
    {
        if (UseOf(bed.RecordId) is null) return null;

        var table = world.Characters;
        var occupants = bed.Occupants;
        for (int k = 0; k < occupants.Count; k++)
        {
            var other = occupants[k];
            if (other == sleeper || !table.TryResolveNext(other, out int s)) continue;
            if (table.Cold(s) is { InSomething: HeldState.Bed, OperateClipStart: { } start } c && c.InWhat == bed.Id) return start;
        }

        return world.Tick;
    }

    /// <summary>
    /// Cached per-tick crew count at <paramref name="siteId"/>; returns true if already counted this tick.
    /// </summary>
    internal bool TryGetCrew(string siteId, long tick, out int count)
    {
        if (_crews.TryGetValue(siteId, out var entry) && entry.Tick == tick)
        {
            count = entry.Count;
            return true;
        }

        count = 0;
        return false;
    }

    /// <summary>
    /// Stores the per-tick crew count for <paramref name="siteId"/>.
    /// </summary>
    internal void SetCrew(string siteId, long tick, int count) => _crews[siteId] = (tick, count);

    #endregion

    #region Seat reach precomputation

    static float PrecomputeSeats(GameDatabase db, IReadOnlyDictionary<string, FurnitureUse>? uses, Dictionary<string, int> maxUsers)
    {
        if (uses is not { Count: > 0 }) return 0;

        float farthest = -1;
        foreach (var record in uses.Keys)
        {
            if (db.Find(record) is not { Type: FcsRecordType.Building } building) continue;
            if (MachineData.From(db, building) is not { IsSeat: true } data) continue;
            if (FixtureRegistry.UseNodes(db, building) is not { Length: > 0 } nodes) continue;

            maxUsers[record] = data.MaxOperators;
            for (int i = 0; i < nodes.Length; i++)
                farthest = MathF.Max(farthest, nodes[i].At.Length());
        }

        return farthest < 0 ? 0 : farthest + 1;
    }

    #endregion
}
