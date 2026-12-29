using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Population;

/// <summary>
/// Server pursuit limits. Each squad defends its shop or its boss's home. Only the serial pursuit schedule starts a return walk.
/// </summary>
internal sealed class ResidentLeash
{
    /// <summary>
    /// Shop limits vary by role. Boss squads keep a single radius and no indoor exception.
    /// </summary>
    readonly record struct Post(TownBuilding Home, float Radius, IReadOnlyList<VendorPost>? Vendors = null)
    {
        /// <summary>
        /// The home building's horizontal origin.
        /// </summary>
        internal Vector2 Centre => new(Home.Position.X, Home.Position.Z);

        /// <summary>
        /// A shopkeeper gets a third of the guard radius and other staff two thirds.
        /// </summary>
        internal float Limit(CharacterCold cold)
        {
            if (Vendors is null) return Radius;
            if (ShopVendorRespawn.IsVendor(cold, Vendors)) return Radius / 3;

            return GuardsShop(cold) ? Radius : Radius * 2 / 3;
        }

        /// <summary>
        /// Guard classes and the guard duties of the member's assigned role, even while standing in for a downed leader.
        /// </summary>
        static bool GuardsShop(CharacterCold cold)
        {
            if (cold.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Military) return true;
            if (cold.Ai?.Squad is not { Ai: { } board } squad) return false;

            var goals = board.Roles[(int)AiSystem.RoleOf(squad, cold.Id, cold)];
            for (int i = 0; i < goals.Count; i++)
            {
                if (goals[i].Task.Type is TaskType.AttackTroubleMakers or TaskType.StandAtGuardNodeHomebuilding
                    or TaskType.StandAtGuardNodeHomebuildingIndoorsOnly)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Every interior floor belongs to the shop, even in a building wider than the limit.
        /// </summary>
        internal bool Inside(World world, int slot) => Vendors is not null && world.Sight.BuildingOf(slot) == Home.Key;

        /// <summary>
        /// Ground distance only, so changing floors cannot end a fight.
        /// </summary>
        internal float DistanceSquared(Vector3 at) => Vector2.DistanceSquared(Centre, new Vector2(at.X, at.Z));

        /// <summary>
        /// Both participants must remain in the resident's territory.
        /// </summary>
        internal bool Outside(World world, ReadOnlySpan<CharacterHot> positions, CharacterCold cold, int target)
        {
            float radius = Limit(cold);
            int self = cold.Id.Slot;
            return DistanceSquared(positions[self].Position) > radius * radius && !Inside(world, self)
                || DistanceSquared(positions[target].Position) > radius * radius && !Inside(world, target);
        }
    }

    /// <summary>
    /// Home by resident squad, including housemates in the same building and a lone boss's town guards.
    /// </summary>
    readonly Dictionary<int, Post> _posts = [];

    /// <summary>
    /// Characters running home, keyed by generation as well as slot. Refreshed at each pursuit schedule.
    /// </summary>
    HashSet<CharacterId> _returning = [];

    /// <summary>
    /// Scratch set for retaining only live returns, without keeping despawned or recruited guards.
    /// </summary>
    HashSet<CharacterId> _next = [];

    /// <summary>
    /// Boss radius in decimetres, zero in single player or when disabled.
    /// </summary>
    float _bossRadius;

    /// <summary>
    /// Whether the population needs to identify guard squads even without a guard boost.
    /// </summary>
    internal bool BossesEnabled => _bossRadius > 0;

    /// <summary>
    /// Begins a population look. A town can unload while a pursuing squad remains active.
    /// </summary>
    internal void Refresh(World world)
    {
        _posts.Clear();
        _bossRadius = (world.Settings.Server?.BossLeashFor(world.Players.Mode) ?? 0) * 10;
    }

    /// <summary>
    /// A squad's own boss takes precedence over its duty as another boss's guard.
    /// </summary>
    internal void RegisterBoss(Squad squad, Squad home)
    {
        if (!BossesEnabled || home.HomeBuilding is not { } building) return;

        var post = new Post(building, _bossRadius);
        if (squad == home) _posts[squad.Id] = post;
        else _posts.TryAdd(squad.Id, post);
    }

    /// <summary>
    /// Register shops after bosses so their own building and limits take precedence over a shared guard assignment.
    /// </summary>
    internal void RegisterShop(Squad squad, float radius, IReadOnlyList<VendorPost> vendors)
    {
        if (squad.HomeBuilding is { } home) _posts[squad.Id] = new Post(home, radius, vendors);
    }

    /// <summary>
    /// A return takes precedence over routine goals until the guard is back near home.
    /// </summary>
    internal bool Returning(CharacterCold cold) => _returning.Count != 0 && !cold.IsPlayer && _returning.Contains(cold.Id);

    /// <summary>
    /// Shared by new fights and the parallel target chooser.
    /// </summary>
    internal bool Refuses(World world, ReadOnlySpan<CharacterHot> positions, CharacterCold cold, int target, bool shopsOnly = false) =>
        _posts.Count != 0 && !cold.IsPlayer && _posts.TryGetValue(cold.SquadId, out var post) && (!shopsOnly || post.Vendors is not null)
        && (Returning(cold) || post.Outside(world, positions, cold, target));

    /// <summary>
    /// A shop medic may always treat itself.
    /// </summary>
    internal bool RefusesPatient(World world, CharacterCold cold, int patient) =>
        patient != cold.Id.Slot && Refuses(world, world.Characters.Next, cold, patient, shopsOnly: true);

    /// <summary>
    /// Stop a walk to a patient who left the shop territory. Only the serial treatment step requests the return.
    /// </summary>
    internal bool RecallMedic(World world, CharacterCold cold, int patient)
    {
        if (!RefusesPatient(world, cold, patient)) return false;

        _returning.Add(cold.Id);
        return true;
    }

    /// <summary>
    /// An idle defender attacked from beyond the boundary heads home even when the target chooser rules out the attacker.
    /// </summary>
    internal void UnderAttack(World world, CharacterCold cold, int attacker)
    {
        if (!cold.InCombat && Refuses(world, world.Characters.Next, cold, attacker)) _returning.Add(cold.Id);
    }

    /// <summary>
    /// Before pursuit paths are issued, call off chases that crossed the boundary and maintain interrupted walks.
    /// </summary>
    internal void Recall(World world, CombatSystem combat)
    {
        _next.Clear();
        foreach (var (id, post) in _posts)
        {
            if (world.Squads.Find(id) is not { } squad) continue;

            foreach (var member in squad.Members)
            {
                if (!world.Characters.TryResolveNext(member, out int slot)) continue;

                var cold = world.Characters.Cold(slot)!;
                if (cold.SquadId != id || cold.IsPlayer || cold.IsImprisoned || DecisionSystem.Down(cold)) continue;
                if (!Returning(cold) && !BeyondLimit(world, combat, cold, post)) continue;

                ReturnHome(world, combat, cold, post);
            }
        }

        (_returning, _next) = (_next, _returning);
    }

    /// <summary>
    /// A running fight keeps its target between choices, including on a path chase.
    /// </summary>
    static bool BeyondLimit(World world, CombatSystem combat, CharacterCold cold, Post post)
    {
        if (!cold.InCombat) return false;

        var table = world.Characters;
        var fight = combat.StateOf(cold.Id);
        var target = new CharacterId(fight.TargetSlot, fight.TargetGeneration);
        return table.TryResolveNext(target, out int slot) && post.Outside(world, table.Next, cold, slot);
    }

    /// <summary>
    /// Run to the building until within ten metres, or half the configured radius for small territories. Keep the existing path across ticks.
    /// </summary>
    void ReturnHome(World world, CombatSystem combat, CharacterCold cold, Post post)
    {
        int slot = cold.Id.Slot;
        ref var n = ref world.Characters.Next[slot];
        if (cold.InCombat) combat.Disengage(world, cold.Id);

        float near = Math.Min(100, post.Limit(cold) / 2);
        if (post.Inside(world, slot) || post.DistanceSquared(n.Position) <= near * near)
        {
            DecisionSystem.Replan(cold);
            return;
        }

        _next.Add(cold.Id);
        if (n.Task == (byte)CharacterTask.GoTo && n.Goal == post.Centre && cold.Running is { Row: TaskType.RunAwayHometown })
            return;

        TaskStart.Walk(world, slot, post.Centre, SpeedMode.Run, TaskType.RunAwayHometown, TaskSource.Npc);
    }
}
