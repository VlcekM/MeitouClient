using Meitou.Simulation.Bodies;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Ai;

/// <summary>
/// Meitou fix "Followers fight back" (<see cref="World.FollowerDefenceFix"/>, docs/game/ai-tasks.md "Precedence", #2062): a player character's running
/// follow order (31, 45, 289) ends when the follower itself has a threat within 40 (its own <c>+0x2b0</c>, <see cref="CharacterFacts.UnderMeleeAttack"/>),
/// as it ends when the followed character has one, so the chooser plans again and Self preservation fights. In the game only the followed character's
/// threat ends it: a follower attacked alone keeps following and takes the hits (<b>Verified</b> in the original, Kenshi harness).
/// </summary>
internal static class FollowerSelfDefence
{
    /// <summary>
    /// Whether the running <paramref name="front"/> of the character in <paramref name="slot"/> ends now by the fix: a player character's follow order
    /// while the fix is on and the follower is under melee attack. Serial phases; reads the last tick's threats.
    /// </summary>
    internal static bool Ends(World world, int slot, OrderEntry front)
    {
        if (!world.FollowerDefenceFix || !PermaJobs.Follows(front.Row)) return false;
        if (world.Characters.Cold(slot) is not { IsPlayer: true }) return false;

        return CharacterFacts.UnderMeleeAttack(world, slot);
    }
}
