using System.Globalization;
using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// The world's tick profile (<see cref="TickProfile"/>) as log text: the systems' names and the lists of ms a tick, biggest first, that the
/// <c>simprof</c> line (<see cref="SimProfileWindow"/>) and the server's <c>tickprof</c> line (<see cref="ServerHubHost"/>) print.
/// </summary>
static class TickProfileText
{
    /// <summary>
    /// The least ms a tick an entry needs to be listed.
    /// </summary>
    const double ListedMs = 0.01;

    /// <summary>
    /// The tick profile's sums since its last clear as one line: the ticks, the ms a tick, then ms a tick by phase, by system, by system in the
    /// slow world phase and by part, every entry of each list biggest first; null when no tick was measured.
    /// </summary>
    internal static string? Summary(World world)
    {
        var profile = world.Profile;
        if (profile.Ticks == 0) return null;

        int ticks = profile.Ticks;
        int systems = Math.Min(profile.SystemMs.Length, world.Systems.Count);
        var phases = Enumerable.Range(0, TickProfile.PhaseNames.Length)
            .Select(p => (TickProfile.PhaseNames[p], profile.PhaseMs[p]));
        var bySystem = Enumerable.Range(0, systems)
            .Select(k => (SystemName(world.Systems[k]), profile.SystemMs[k]));
        var slowWorld = Enumerable.Range(0, systems)
            .Select(k => (SystemName(world.Systems[k]), profile.Ms(TickProfile.SlowWorld, k)));
        double tickMs = profile.PhaseMs.Sum() / ticks;

        return string.Create(CultureInfo.InvariantCulture, $"{ticks} ticks, {tickMs:0.00} ms a tick; ")
            + $"phases: {Top(phases, ticks, int.MaxValue)}; systems: {Top(bySystem, ticks, int.MaxValue)}; "
            + $"slow world: {Top(slowWorld, ticks, int.MaxValue)}; parts: {Top(profile.Parts, ticks, int.MaxValue)}";
    }

    /// <summary>
    /// A system's name in the profile's lists: its type's, without a "System" suffix.
    /// </summary>
    internal static string SystemName(object system)
    {
        string name = system.GetType().Name;
        return name.EndsWith("System", StringComparison.Ordinal) && name.Length > 6 ? name[..^6] : name;
    }

    /// <summary>
    /// The <paramref name="count"/> biggest of <paramref name="items"/> (ms summed over <paramref name="ticks"/> ticks) as "name ms a tick",
    /// joined by commas; those under <see cref="ListedMs"/> a tick are left out.
    /// </summary>
    internal static string Top(IEnumerable<(string Name, double Ms)> items, double ticks, int count)
    {
        var listed = items
            .Where(p => p.Ms / ticks >= ListedMs)
            .OrderByDescending(p => p.Ms)
            .Take(count)
            .Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Name} {p.Ms / ticks:0.00}"));
        return string.Join(", ", listed);
    }
}
