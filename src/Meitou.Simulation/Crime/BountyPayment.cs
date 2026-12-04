namespace Meitou.Simulation.Crime;

/// <summary>
/// A native bounty payment to the player. <see cref="PayingFaction"/> is the cage owner's faction or the desk speaker's
/// faction. <see cref="Amount"/> is the cats actually credited to the player, after any reduction for a dead target.
/// </summary>
public readonly record struct BountyPayment(long Tick, CharacterId Claimant, CharacterId Target, int PayingFaction, int Amount);

/// <summary>
/// A system told once after the game pays a bounty at a desk or cage. Observers are called serially in system order.
/// They may read the world and update their own hashed state. Gameplay changes go through commands.
/// An observer that throws is disabled for this world and its fault enters the state hash.
/// </summary>
public interface IBountyPaymentObserver : ITickSystem
{
    /// <summary>
    /// The payment was credited and the bounty entry was marked claimed.
    /// </summary>
    void BountyPaid(World world, in BountyPayment payment);
}
