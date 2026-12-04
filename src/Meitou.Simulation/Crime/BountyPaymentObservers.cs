namespace Meitou.Simulation.Crime;

/// <summary>
/// The world's systems that hear of native bounty payments.
/// </summary>
sealed class BountyPaymentObservers
{
    /// <summary>
    /// The observing systems in registration order, with their system indexes for hashing.
    /// </summary>
    List<(IBountyPaymentObserver Observer, int SystemIndex, bool Enabled)>? _observers;

    /// <summary>
    /// The observers still told, and the ones disabled after a failure.
    /// </summary>
    int _active, _faulted;

    /// <summary>
    /// Registers the system when it observes bounty payments.
    /// </summary>
    internal void Register(ITickSystem system, int systemIndex)
    {
        if (system is not IBountyPaymentObserver observer) return;

        (_observers ??= []).Add((observer, systemIndex, true));
        _active++;
    }

    /// <summary>
    /// Reports a positive payment after the money and bounty entry have been updated.
    /// </summary>
    internal void Report(World world, CharacterId claimant, CharacterId target, int payingFaction, int amount)
    {
        if (_active == 0 || amount <= 0) return;

        var payment = new BountyPayment(world.Tick, claimant, target, payingFaction, amount);
        var observers = _observers!;
        for (int i = 0; i < observers.Count; i++)
        {
            var entry = observers[i];
            if (!entry.Enabled) continue;

            try
            {
                entry.Observer.BountyPaid(world, payment);
            }
            catch (Exception error)
            {
                observers[i] = (entry.Observer, entry.SystemIndex, false);
                _active--;
                _faulted++;
                LogFault(entry.Observer, error);
            }
        }
    }

    /// <summary>
    /// Working observers add nothing to the state hash. A failure changes which systems still receive payments.
    /// </summary>
    internal void HashFaults(ref StateHasher hash)
    {
        if (_faulted == 0) return;

        hash.Add(0x42504159);
        hash.Add(_faulted);
        foreach (var entry in _observers!)
        {
            if (!entry.Enabled) hash.Add(entry.SystemIndex);
        }
    }

    /// <summary>
    /// Reports the fault under the registered mod and system name when available.
    /// </summary>
    static void LogFault(IBountyPaymentObserver observer, Exception error)
    {
        string fault = $"{error.GetType().Name}: {error.Message}";
        SimulationExtensions.TellOutdated(observer, error);
        if (SimulationExtensions.FactoryOf(observer) is { } factory)
            Console.Error.WriteLine($"mod       {factory.Owner}: bounty payment observer '{factory.Name}' disabled for this world: {fault}");
        else
            Console.Error.WriteLine($"bounty payment observer '{observer.GetType().FullName}' disabled for this world: {fault}");
    }
}
