using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// The world's systems asked about off-screen fights (<see cref="IOffscreenFightRule"/>).
/// </summary>
sealed class OffscreenFightRules : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IOffscreenFightRule> _hooks = new(0x4F464654, "off-screen fight rule");

    /// <summary>
    /// Whether any rule is asked; the fights skip asking without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a rule.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled rules to the world's state hash: a failed rule is no longer asked. Working rules add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// The rules' joint answer about <paramref name="first"/> meeting <paramref name="second"/>: <see cref="OffscreenFightVerdict.Skip"/> when any
    /// rule skips or either platoon left the world while they were asked; else the winner the rules name when they agree; else
    /// <see cref="OffscreenFightVerdict.Fight"/>. Every enabled rule is asked, so the answer does not depend on their order. Serial phases only.
    /// </summary>
    internal OffscreenFightVerdict Judge(World world, Platoon first, Platoon second)
    {
        bool skip = false;
        var named = OffscreenFightVerdict.Fight;
        bool disagree = false;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;
            if (Ask(world, i, first, second) is not { } verdict) continue;

            if (verdict == OffscreenFightVerdict.Skip) skip = true;
            else if (verdict != OffscreenFightVerdict.Fight && named != verdict)
            {
                disagree |= named != OffscreenFightVerdict.Fight;
                named = verdict;
            }
        }

        bool gone = world.Platoons.Find(first.Id) != first || world.Platoons.Find(second.Id) != second;
        if (skip || gone) return OffscreenFightVerdict.Skip;

        return disagree ? OffscreenFightVerdict.Fight : named;
    }

    /// <summary>
    /// Rule <paramref name="index"/>'s answer; null, the rule disabled, when it throws, answers outside the verdicts, or adds or removes a platoon.
    /// </summary>
    OffscreenFightVerdict? Ask(World world, int index, Platoon first, Platoon second)
    {
        string? fault = null;
        OffscreenFightVerdict verdict;
        int platoons = world.Platoons.Count;
        try
        {
            verdict = _hooks[index].Judge(world, first, second);
            if (verdict > OffscreenFightVerdict.SecondWins) fault = $"it answered {(int)verdict}, which is no verdict";
            else if (!Kept(world, platoons, first, second)) fault = "it added or removed a platoon";
        }
        catch (Exception e)
        {
            _hooks.Threw(index, e);
            return null;
        }

        if (fault is null) return verdict;

        _hooks.Disable(index, fault);
        return null;
    }

    /// <summary>
    /// Whether the world still has <paramref name="count"/> platoons, <paramref name="first"/> and <paramref name="second"/> among them.
    /// </summary>
    static bool Kept(World world, int count, Platoon first, Platoon second) =>
        world.Platoons.Count == count && world.Platoons.Find(first.Id) == first && world.Platoons.Find(second.Id) == second;
}
