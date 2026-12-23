using Meitou.Simulation.Production;

namespace Meitou.Simulation;

/// <summary>
/// The world's last prospecting, for the host.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// The last prospecting (see <see cref="Prospected"/>).
    /// </summary>
    volatile ProspectReport? _prospected;

    /// <summary>
    /// The last finished prospecting of each seat that ordered one (see <see cref="ProspectedOf"/>).
    /// </summary>
    volatile IReadOnlyDictionary<int, ProspectReport> _prospectedBySeat = new Dictionary<int, ProspectReport>();

    /// <summary>
    /// The last finished prospecting (null: none yet). Written by the production system's serial step, read by the host's window;
    /// never part of the state hash.
    /// </summary>
    public ProspectReport? Prospected { get => _prospected; internal set => _prospected = value; }

    /// <summary>
    /// The last finished prospecting ordered by <paramref name="seat"/> (null: that seat has none).
    /// </summary>
    internal ProspectReport? ProspectedOf(int seat) =>
        _prospectedBySeat.TryGetValue(seat, out var report) ? report : null;

    /// <summary>
    /// Records a finished prospecting as the world's last and as <paramref name="seat"/>'s last, so each seat's snapshot carries only its own.
    /// </summary>
    internal void RecordProspect(int seat, ProspectReport report)
    {
        Prospected = report;
        var next = new Dictionary<int, ProspectReport>(_prospectedBySeat) { [seat] = report };
        _prospectedBySeat = next;
    }
}
