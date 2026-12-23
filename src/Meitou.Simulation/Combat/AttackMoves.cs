using System.Numerics;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The attack move (<see cref="MoveOrder.Attack"/>, docs/game/ui-input.md "Attack move"; <b>engine</b>, not in the original): each character the
/// order sends keeps its move entry here; once that move is over with nothing ordered after it, the character attacks the standing character
/// hostile to its player closest to the clicked point, within <see cref="SearchReach"/> of it, as a picked attack. A new order, a stop, being
/// knocked out or carried, or ending the walk away from its point drops it. Not saved.
/// </summary>
public sealed class AttackMoves : ITickSystem, IStateHashed
{
    /// <summary>
    /// How far from the clicked point a target is looked for (world units; engine choice, about the reach of a squad's spread).
    /// </summary>
    public const float SearchReach = 500;

    /// <summary>
    /// How near its move's point a character must be when the move is over to attack (world units; engine choice): a walk cut short (a path
    /// failure, a wipe) attacks nothing.
    /// </summary>
    public const float ArriveReach = 100;

    /// <summary>
    /// The characters on an attack move, in the order they were given it: each one's move entry and the clicked point.
    /// </summary>
    readonly List<(CharacterId Who, OrderEntry Move, Vector3 Anchor)> _pending = [];

    /// <summary>
    /// Step 1, and the paused interface's inputs (<see cref="World.ApplyPausedInterfaceCommands"/>): takes the moves of this tick's attack moves (the movement system queued them before) and drops the characters a stop names.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is MoveOrder { Attack: true } move) Track(world, move);
            else if (command is StopCommand stop) Drop(world.Ordered(stop, stop.Characters));
        }
    }

    /// <summary>
    /// Step 7: each character whose move is over either attacks (<see cref="Arrive"/>) or is dropped.
    /// </summary>
    public void SlowWorld(World world)
    {
        for (int k = _pending.Count - 1; k >= 0; k--)
        {
            var (who, move, anchor) = _pending[k];
            if (Walking(world, who, move) is not { } slot) continue;

            _pending.RemoveAt(k);
            if (slot >= 0) Arrive(world, who, slot, move, anchor);
        }
    }

    /// <summary>
    /// Adds the pending attack moves to the state hash; nothing without any, so worlds without attack moves hash as before.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_pending.Count == 0) return;

        hasher.Add(_pending.Count);
        foreach (var (who, _, anchor) in _pending)
        {
            hasher.Add(who);
            hasher.Add(anchor);
        }
    }

    /// <summary>
    /// Keeps the move entry each character of <paramref name="move"/> was just given (the last move of its queue).
    /// </summary>
    void Track(World world, MoveOrder move)
    {
        var table = world.Characters;
        foreach (var id in world.Ordered(move, move.Characters))
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (cold.OrderQueue.LastOrDefault(e => e.IsMove) is not { } entry) continue;

            _pending.RemoveAll(p => p.Who == id);
            _pending.Add((id, entry, move.Target));
        }
    }

    /// <summary>
    /// Forgets the attack moves of <paramref name="ids"/>.
    /// </summary>
    void Drop(IReadOnlyList<CharacterId> ids) => _pending.RemoveAll(p => ids.Contains(p.Who));

    /// <summary>
    /// Null while the character's move still runs or waits in its queue; else its slot, -1 when it is gone.
    /// </summary>
    static int? Walking(World world, CharacterId who, OrderEntry move)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { } cold) return -1;

        bool queued = cold.OrderQueue.Contains(move);
        bool over = !queued || move.Started && !PlayerOrders.Runs(world, slot, move);
        return over ? slot : null;
    }

    /// <summary>
    /// A character whose move is over: with nothing ordered after it, still conscious and at its point, it attacks the target closest to
    /// <paramref name="anchor"/> from the next tick.
    /// </summary>
    static void Arrive(World world, CharacterId who, int slot, OrderEntry move, Vector3 anchor)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (cold.OrderQueue.Any(e => e != move) || !CharacterFacts.Conscious(cold)) return;
        if (Vector2.Distance(Flat(table.Next[slot].Position), Flat(move.Point)) > ArriveReach) return;
        if (world.Players.OfCharacter(cold) is not { } faction || ClosestHostile(world, faction, anchor) is not { } target) return;

        // A completed walk can leave the queue before this step. Never overwrite a newer group or bring one back after a speed change.
        if (world.KeepGroupSpeedInCombat && cold.RunSpeed == SpeedMode.Group && cold.SpeedGroup < 0 && move.ArrivalGroup >= 0)
            cold.SpeedGroup = move.ArrivalGroup;

        world.Defer(new AttackOrder([who], target)
        {
            Tick = world.Tick + 1,
            Picked = true,
            FromAttackMove = true,
            Cause = "an attack move",
        });
    }

    /// <summary>
    /// The living character hostile to <paramref name="faction"/> (the interface's Hostile, <c>CharacterFacts.HostileToPlayer</c>) and not down
    /// (<see cref="CharacterFacts.TargetDown"/>: carried, out, crawling, playing dead, in a bed or cage) closest to <paramref name="anchor"/> within
    /// <see cref="SearchReach"/>; null for none.
    /// </summary>
    static CharacterId? ClosestHostile(World world, PlayerFaction faction, Vector3 anchor)
    {
        var table = world.Characters;
        var combat = world.SystemOf<CombatSystem>();
        var aggro = world.SystemOf<AggroSystem>();
        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        CharacterId? best = null;
        float bestDistance = SearchReach;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } cold || CharacterFacts.TargetDown(cold)) continue;

            float distance = Vector2.Distance(Flat(table.Next[s].Position), Flat(anchor));
            if (distance > bestDistance) continue;

            bool fightsUs = combat?.FightsFaction(world, s, cold, faction) == true;
            if (!CharacterFacts.HostileToPlayer(world, faction.Index, memory, aggro?.Relations, aggro?.SensesOf(s), s, cold, fightsUs)) continue;

            (best, bestDistance) = (table.IdOf(s), distance);
        }

        return best;
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
}
