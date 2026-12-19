using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// One entry of a tick window's list: a phase, a system or a part by name, and its ms a tick.
/// </summary>
readonly record struct TickShare(string Name, double Ms);

/// <summary>
/// The world's tick profile (<see cref="TickProfile"/>) over one window, the ticks between two clears, as ms a tick: the whole tick, then by
/// phase, by system, by system in the slow world phase and by part, each list biggest first. What the server's <c>tickprof</c> line prints
/// (<see cref="TickProfileText.Summary"/>) and its dashboard shows (<see cref="Administration.ServerLive"/>).
/// </summary>
sealed record TickWindow(int Ticks, double TickMs, TickShare[] Phases, TickShare[] Systems, TickShare[] SlowWorld, TickShare[] Parts)
{
    /// <summary>
    /// The least ms a tick an entry needs to be listed.
    /// </summary>
    const double ListedMs = 0.01;

    /// <summary>
    /// The window of the world's profile since its last clear; null when no tick was measured.
    /// </summary>
    internal static TickWindow? Of(World world)
    {
        var profile = world.Profile;
        if (profile.Ticks == 0) return null;

        int ticks = profile.Ticks;
        int systems = Math.Min(profile.SystemMs.Length, world.Systems.Count);
        var phases = Enumerable.Range(0, TickProfile.PhaseNames.Length)
            .Select(p => (TickProfile.PhaseNames[p], profile.PhaseMs[p]));
        var bySystem = Enumerable.Range(0, systems)
            .Select(k => (TickProfileText.SystemName(world.Systems[k]), profile.SystemMs[k]));
        var slowWorld = Enumerable.Range(0, systems)
            .Select(k => (TickProfileText.SystemName(world.Systems[k]), profile.Ms(TickProfile.SlowWorld, k)));

        return new TickWindow(ticks, profile.PhaseMs.Sum() / ticks, Listed(phases, ticks, int.MaxValue), Listed(bySystem, ticks, int.MaxValue),
            Listed(slowWorld, ticks, int.MaxValue), Listed(profile.Parts, ticks, int.MaxValue));
    }

    /// <summary>
    /// The <paramref name="count"/> biggest of <paramref name="items"/> (ms summed over <paramref name="ticks"/> ticks) as ms a tick, biggest
    /// first; those under <see cref="ListedMs"/> a tick are left out.
    /// </summary>
    internal static TickShare[] Listed(IEnumerable<(string Name, double Ms)> items, double ticks, int count) =>
    [
        .. items
            .Where(p => p.Ms / ticks >= ListedMs)
            .OrderByDescending(p => p.Ms)
            .Take(count)
            .Select(p => new TickShare(p.Name, p.Ms / ticks)),
    ];
}
