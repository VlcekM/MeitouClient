using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Population;

/// <summary>
/// Server pursuit limits. The population assigns each guard to its boss's building. Only the serial pursuit schedule starts a return walk.
/// </summary>
internal sealed class BossLeash
{
    /// <summary>
    /// A squad's common pursuit centre and squared radius in world units.
    /// </summary>
    readonly record struct Post(Vector2 Centre, float RadiusSquared)
    {
        /// <summary>
        /// Ground distance only, so changing floors cannot end a fight.
        /// </summary>
        internal float DistanceSquared(Vector3 at) => Vector2.DistanceSquared(Centre, new Vector2(at.X, at.Z));

        /// <summary>
        /// Whether either end of a proposed or continuing chase lies outside the territory.
        /// </summary>
        internal bool Outside(Vector3 from, Vector3 target) => DistanceSquared(from) > RadiusSquared || DistanceSquared(target) > RadiusSquared;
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
    /// Squared radius in decimetres, zero in single player or when disabled.
    /// </summary>
    float _radiusSquared;

    /// <summary>
    /// Whether the population needs to identify guard squads even without a guard boost.
    /// </summary>
    internal bool Enabled => _radiusSquared > 0;

    /// <summary>
    /// Begins a population look. A town can unload while a pursuing squad remains active.
    /// </summary>
    internal void Refresh(World world)
    {
        _posts.Clear();
        float radius = (world.Settings.Server?.BossLeashFor(world.Players.Mode) ?? 0) * 10;
        _radiusSquared = radius * radius;
    }

    /// <summary>
    /// A squad's own boss takes precedence over its duty as another boss's guard.
    /// </summary>
    internal void Register(Squad squad, Squad home)
    {
        if (!Enabled || home.HomeBuilding is not { } building) return;

        var at = building.Position;
        var post = new Post(new Vector2(at.X, at.Z), _radiusSquared);
        if (squad == home) _posts[squad.Id] = post;
        else _posts.TryAdd(squad.Id, post);
    }

    /// <summary>
    /// A return takes precedence over routine goals until the guard is back near home.
    /// </summary>
    internal bool Returning(CharacterCold cold) => _returning.Count != 0 && !cold.IsPlayer && _returning.Contains(cold.Id);

    /// <summary>
    /// Shared by new fights and the parallel target chooser.
    /// </summary>
    internal bool Refuses(CharacterCold cold, Vector3 from, Vector3 target) =>
        Enabled && !cold.IsPlayer && _posts.TryGetValue(cold.SquadId, out var post) && (Returning(cold) || post.Outside(from, target));

    /// <summary>
    /// An idle defender attacked from beyond the boundary heads home even when the target chooser rules out the attacker.
    /// </summary>
    internal void UnderAttack(CharacterCold cold, Vector3 from, Vector3 attacker)
    {
        if (!cold.InCombat && Refuses(cold, from, attacker)) _returning.Add(cold.Id);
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
                if (!Returning(cold) && !BeyondLimit(world.Characters, combat, cold, post)) continue;

                ReturnHome(world, combat, cold, post);
            }
        }

        (_returning, _next) = (_next, _returning);
    }

    /// <summary>
    /// A running fight keeps its target between choices, including on a path chase.
    /// </summary>
    static bool BeyondLimit(CharacterTable table, CombatSystem combat, CharacterCold cold, Post post)
    {
        if (!cold.InCombat) return false;

        var fight = combat.StateOf(cold.Id);
        var target = new CharacterId(fight.TargetSlot, fight.TargetGeneration);
        return table.TryResolveNext(target, out int slot) && post.Outside(table.Next[cold.Id.Slot].Position, table.Next[slot].Position);
    }

    /// <summary>
    /// Run to the building until within ten metres, or half the configured radius for small territories. Keep the existing path across ticks.
    /// </summary>
    void ReturnHome(World world, CombatSystem combat, CharacterCold cold, Post post)
    {
        int slot = cold.Id.Slot;
        ref var n = ref world.Characters.Next[slot];
        if (cold.InCombat) combat.Disengage(world, cold.Id);

        if (post.DistanceSquared(n.Position) <= Math.Min(100 * 100, post.RadiusSquared / 4))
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
