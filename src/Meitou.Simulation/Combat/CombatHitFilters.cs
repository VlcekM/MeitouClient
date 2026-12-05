namespace Meitou.Simulation.Combat;

/// <summary>
/// The world's systems that filter hits before they land (<see cref="ICombatHitFilter"/>).
/// </summary>
sealed class CombatHitFilters : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ICombatHitFilter> _hooks = new(0x48495446, "hit filter");

    /// <summary>
    /// Whether any filter is asked; a hit site can skip building the payload without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled filters to the world's state hash: a failed filter no longer changes hits. Working filters add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Asks the filters about a hit about to land at the world's tick, in system order, until one cancels it; <paramref name="packet"/> comes back
    /// as they left it. False when the hit is cancelled. Nothing, not even the payload, without a filter. Serial phases only.
    /// </summary>
    internal bool Pass(World world, CombatHitSource source, CharacterId attacker, CharacterId victim, int sequence, int blow, bool intended,
        ref DamagePacket packet)
    {
        if (!_hooks.Active) return true;

        var hit = new PendingHit
        {
            Tick = world.Tick, Source = source, Attacker = attacker, Victim = victim, Sequence = sequence, Blow = blow, Intended = intended,
            Packet = packet,
        };
        for (int i = 0; i < _hooks.Count && !hit.Cancelled; i++)
        {
            if (_hooks.Enabled(i)) hit = Ask(world, i, hit);
        }

        packet = hit.Packet;
        return !hit.Cancelled;
    }

    /// <summary>
    /// One filter's answer: the hit as it came with the filter's packet and cancel (a filter changes nothing else, even by replacing the whole
    /// struct); as it came when the filter throws or changes a packet value to one that is not finite, or a damage, stun or bleed value to one below
    /// 0 (armour penetration may be negative, as some weapons' is), which disables it.
    /// </summary>
    PendingHit Ask(World world, int i, PendingHit before)
    {
        var hit = before;
        string? fault;
        try
        {
            _hooks[i].HitLanding(world, ref hit);
            fault = Valid(hit.Packet, before.Packet) ? null : $"packet {hit.Packet} has a changed value not finite or below 0";
        }
        catch (Exception e)
        {
            _hooks.Threw(i, e);
            return before;
        }

        if (fault is null) return before with { Packet = hit.Packet, Cancelled = hit.Cancelled };

        _hooks.Disable(i, fault);
        return before;
    }

    /// <summary>
    /// Whether every value the filter changed is finite and, but for armour penetration, not negative; an unchanged value is the engine's own.
    /// </summary>
    static bool Valid(in DamagePacket p, in DamagePacket was) =>
        Fine(p.Cut, was.Cut) && Fine(p.Blunt, was.Blunt) && Fine(p.Pierce, was.Pierce) && Fine(p.Stun, was.Stun)
        && Fine(p.BleedMultiplier, was.BleedMultiplier) && (p.ArmourPenetration.Equals(was.ArmourPenetration) || float.IsFinite(p.ArmourPenetration));

    /// <summary>
    /// An unchanged value, or a finite one that is not negative.
    /// </summary>
    static bool Fine(float v, float was) => v.Equals(was) || float.IsFinite(v) && v >= 0;
}
