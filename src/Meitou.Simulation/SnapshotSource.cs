namespace Meitou.Simulation;

/// <summary>
/// A registered system that publishes a view of its own with each snapshot (docs/modding.md "Snapshot extras"; Meitou's): its
/// <see cref="Publish"/> runs serially whenever the world publishes (each tick, and between ticks while paused), and the view lands in
/// <see cref="WorldSnapshot.Extras"/>, so the host draws it from the same tick as the characters. The view must be immutable once returned (the
/// host reads it on its own thread). A mod's source that throws is stopped and left out.
/// </summary>
public interface ISnapshotSource : ITickSystem
{
    /// <summary>
    /// The view for this snapshot (null: none this time).
    /// </summary>
    object? Publish(World world);
}
