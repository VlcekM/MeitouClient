using Meitou.Simulation.Carrying;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The rules by which the world's notice sources become events, one place for the host that drains them itself and a server's collector.
/// </summary>
public static class WorldEventSources
{
    /// <summary>
    /// Takes the stealth knock-outs rolled since the last call that a player's character made, each with the faction it belongs to (-1: no human
    /// faction); the attacks of anyone else are dropped, as the host never showed them.
    /// </summary>
    public static IReadOnlyList<(KnockoutNotice Notice, int Faction)> TakeKnockouts(World world)
    {
        if (world.Systems.OfType<CarrySystem>().FirstOrDefault() is not { Knockouts.Count: > 0 } carry) return [];

        var table = world.Characters;
        var notices = new List<(KnockoutNotice, int)>();
        foreach (var k in carry.TakeKnockouts())
        {
            if (!table.IsAlive(k.Attacker) || table.Cold(k.Attacker.Slot) is not { IsPlayer: true } attacker) continue;

            var notice = new KnockoutNotice(k.Attacker, attacker.RecordId, attacker.Name, attacker.LastingId.Value, k.Chance, k.Success, k.NoXp);
            notices.Add((notice, world.Players.OfCharacter(attacker)?.Index ?? -1));
        }

        return notices;
    }
}
