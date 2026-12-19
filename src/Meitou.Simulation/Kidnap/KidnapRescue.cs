using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Meitou fix "Kidnappers are fought" (<see cref="World.KidnapRescueFix"/>, docs/game/carry-loot.md "The kidnap victim flag", #2057): a kidnapper (an NPC
/// whose lists weigh goal 254) carrying one of the player's characters off is a threat to every awake player character that senses it, as a crime's
/// culprit is to its witnessing victim (<see cref="AggroSystem.Witness"/>), so Self preservation fights it while it carries the body. In the game
/// nobody reacts: the lift books no crime and Protect allies skips a downed ally (<b>Verified</b> in the original, Kenshi harness).
/// </summary>
internal static class KidnapRescue
{
    /// <summary>
    /// How many sweeps a witnessed kidnapper stays held without being seen again.
    /// </summary>
    const int HeldSweeps = 2;

    /// <summary>
    /// Whether <paramref name="carrier"/> carries off a living body of <paramref name="faction"/> while the fix is on: what keeps a witnessed kidnapper
    /// on a player character's threats list (<see cref="AggroSystem"/>'s rewitness) and counts it as a threat in the 0.7 band
    /// (<see cref="Combat.CombatSystem.ThreatLevel"/>). Reads cold state only.
    /// </summary>
    internal static bool CarriesOff(World world, CharacterCold carrier, int faction)
    {
        if (!world.KidnapRescueFix || carrier.Faction == faction || carrier.Carrying.IsNone) return false;

        var table = world.Characters;
        return table.IsAlive(carrier.Carrying) && table.Cold(carrier.Carrying.Slot) is { Medical.Dead: false } body && body.Faction == faction;
    }

    /// <summary>
    /// The sweep (serial, the kidnap step), once in <paramref name="every"/> ticks: each kidnapper carrying a player character is witnessed by the
    /// player characters that sense it (<see cref="Alarm"/>).
    /// </summary>
    internal static void Sweep(World world, int every)
    {
        if (!world.KidnapRescueFix || !world.Turn(0, every) || world.SystemOf<AggroSystem>() is not { } aggro) return;

        var table = world.Characters;
        long until = world.Tick + (long)every * HeldSweeps;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (Kidnapper(world, s) is { } carrier) Alarm(world, aggro, s, carrier.Faction, until);
        }
    }

    /// <summary>
    /// The NPC in <paramref name="slot"/> when it is a kidnapper (its lists weigh goal 254) carrying one of the player's characters; else null.
    /// </summary>
    static CharacterCold? Kidnapper(World world, int slot)
    {
        var table = world.Characters;
        if (!table.Next[slot].Alive || table.Cold(slot) is not { IsPlayer: false, Carrying.IsNone: false } carrier) return null;
        if (!table.IsAlive(carrier.Carrying) || table.Cold(carrier.Carrying.Slot) is not { IsPlayer: true } body) return null;

        return CarriesOff(world, carrier, body.Faction) && AiSystem.WeighsGoal(world, slot, TaskType.FinalKidnapperCageJob) ? carrier : null;
    }

    /// <summary>
    /// Every awake, free, non-Passive player character that senses the kidnapper in <paramref name="carrier"/> now witnesses it until
    /// <paramref name="until"/>.
    /// </summary>
    static void Alarm(World world, AggroSystem aggro, int carrier, int carrierFaction, long until)
    {
        var table = world.Characters;
        var id = table.IdOf(carrier);
        foreach (int p in table.Slots(ColdColumn.Player))
        {
            if (!table.Next[p].Alive || table.Cold(p) is not { IsPlayer: true } cold || !Responds(cold, carrierFaction)) continue;
            if (CharacterFacts.Senses(world, p) is not { } senses || !senses.TryGet(id, out var entry) || !entry.Now) continue;

            aggro.Witness(world, p, carrier, until);
        }
    }

    /// <summary>
    /// A player character that may answer a kidnapper of another faction: awake, alive, not carried or held, and not Passive.
    /// </summary>
    static bool Responds(CharacterCold cold, int carrierFaction) =>
        cold is { Medical: { Incapacitated: false, Dead: false }, IsImprisoned: false } && cold.CarriedBy.IsNone && cold.Faction != carrierFaction
            && (cold.Orders & CharacterOrders.Passive) == 0;
}
