using System.Globalization;

namespace Meitou.Game.Host;

/// <summary>
/// The world's tick profile (<see cref="Simulation.TickProfile"/>) as log text: the systems' names and the lists of ms a tick, biggest first, that
/// the <c>simprof</c> line (<see cref="SimProfileWindow"/>) and the server's <c>tickprof</c> line (<see cref="ServerHubHost"/>) print.
/// </summary>
static class TickProfileText
{
    /// <summary>
    /// A tick window as one line: the ticks, the ms a tick, then ms a tick by phase, by system, by system in the slow world phase and by part,
    /// every entry of each list biggest first.
    /// </summary>
    internal static string Summary(TickWindow window) =>
        string.Create(CultureInfo.InvariantCulture, $"{window.Ticks} ticks, {window.TickMs:0.00} ms a tick; ")
        + $"phases: {Text(window.Phases)}; systems: {Text(window.Systems)}; "
        + $"slow world: {Text(window.SlowWorld)}; parts: {Text(window.Parts)}";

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
    /// joined by commas (<see cref="TickWindow.Listed"/>).
    /// </summary>
    internal static string Top(IEnumerable<(string Name, double Ms)> items, double ticks, int count) =>
        Text(TickWindow.Listed(items, ticks, count));

    /// <summary>
    /// The entries as "name ms a tick", joined by commas.
    /// </summary>
    static string Text(IEnumerable<TickShare> shares) =>
        string.Join(", ", shares.Select(static share => string.Create(CultureInfo.InvariantCulture, $"{share.Name} {share.Ms:0.00}")));
}
