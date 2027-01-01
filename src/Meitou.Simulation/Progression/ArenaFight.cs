using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Progression;

/// <summary>
/// A pair in the official ring. Only the two matching slots may spend one another's temporary health.
/// </summary>
sealed class ArenaFight(ArenaEntry left, ArenaEntry right, bool tournament, long end)
{
    /// <summary>
    /// Fighters and their current handles.
    /// </summary>
    internal readonly ArenaEntry[] Fighters = [left, right];

    /// <summary>
    /// Match result counts toward the locked bracket.
    /// </summary>
    internal readonly bool Tournament = tournament;

    /// <summary>
    /// Simulation tick limit.
    /// </summary>
    internal readonly long End = end;

    /// <summary>
    /// Remaining temporary health.
    /// </summary>
    internal readonly float[] Health = [100, 100];

    /// <summary>
    /// First tick outside the rail for each fighter.
    /// </summary>
    internal readonly long[] Outside = [0, 0];

    /// <summary>
    /// Another combatant interrupted a bout.
    /// </summary>
    internal bool Interrupted;

    /// <summary>
    /// The official opponent, or none for an observer.
    /// </summary>
    internal int? Opponent(int slot)
    {
        if (Fighters[0].Id.Slot == slot) return Fighters[1].Id.Slot;
        if (Fighters[1].Id.Slot == slot) return Fighters[0].Id.Slot;
        return null;
    }

    /// <summary>
    /// Damage after armour and toughness, before body changes. A knockout ends scoring immediately.
    /// </summary>
    internal void Hit(int target, HitDamage damage)
    {
        if (Health[0] <= 0 || Health[1] <= 0) return;

        int side = Fighters[0].Id.Slot == target ? 0 : 1;
        float points = damage.Cut + damage.Pierce + damage.Blunt + damage.ExtraStun;
        if (float.IsFinite(points) && points > 0) Health[side] = Math.Max(0, Health[side] - points);
    }
}
