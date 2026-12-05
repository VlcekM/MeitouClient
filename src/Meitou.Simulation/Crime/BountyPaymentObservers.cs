namespace Meitou.Simulation.Crime;

/// <summary>
/// The world's systems that hear of native bounty payments.
/// </summary>
sealed class BountyPaymentObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IBountyPaymentObserver> _hooks = new(0x42504159, "bounty payment observer");

    /// <summary>
    /// Registers the system when it observes bounty payments.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Reports a positive payment after the money and bounty entry have been updated.
    /// </summary>
    internal void Report(World world, CharacterId claimant, CharacterId target, int payingFaction, int amount)
    {
        if (!_hooks.Active || amount <= 0) return;

        var payment = new BountyPayment(world.Tick, claimant, target, payingFaction, amount);
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].BountyPaid(world, payment);
            }
            catch (Exception error)
            {
                _hooks.Threw(i, error);
            }
        }
    }

    /// <summary>
    /// Working observers add nothing to the state hash. A failure changes which systems still receive payments.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);
}
