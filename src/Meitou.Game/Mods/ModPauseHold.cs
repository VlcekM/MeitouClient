using Meitou.Simulation.Session;

namespace Meitou.Modding;

/// <summary>
/// The pause holds every mod's <see cref="ModInterface.HoldPause"/> shares on the game clock: the speeds the first hold found, put back when the last
/// is released while the game is still paused. Host thread only.
/// </summary>
sealed class ModPauseHolds
{
    /// <summary>
    /// The clock held, the speeds it had at the first hold, and the holds not yet released.
    /// </summary>
    SimulationClock? _clock;
    SimulationClock.SpeedState _saved;
    int _count;

    /// <summary>
    /// A new hold on <paramref name="clock"/>: the first keeps the speeds; each pauses the game (the pause key's pause) when it runs.
    /// </summary>
    internal void Hold(SimulationClock clock)
    {
        if (_count == 0 || !ReferenceEquals(clock, _clock))
        {
            (_clock, _saved, _count) = (clock, clock.SaveSpeeds(), 0);
        }

        _count++;
        if (clock.Speed != 0) clock.Pause();
    }

    /// <summary>
    /// Releases one hold; the last ends them (<see cref="Drop"/>).
    /// </summary>
    internal void Release()
    {
        if (--_count == 0) Drop();
    }

    /// <summary>
    /// Ends every hold: puts the kept speeds back when the game is still paused (the player did not choose a speed meanwhile).
    /// </summary>
    internal void Drop()
    {
        if (_clock is { Speed: 0 } clock) clock.RestoreSpeeds(_saved);
        (_clock, _count) = (null, 0);
    }
}

/// <summary>
/// One mod's hold on the game's pause (<see cref="ModInterface.HoldPause"/>): released by <see cref="Release"/> or <see cref="Dispose"/>, once.
/// </summary>
public sealed class ModPauseHold : IDisposable
{
    readonly ModInterface _owner;
    readonly long _world;

    internal ModPauseHold(ModInterface owner, long world)
    {
        _owner = owner;
        _world = world;
    }

    /// <summary>
    /// Whether the hold is still held: not released, its world still the one shown.
    /// </summary>
    public bool Held => !Released && _owner.Holds(_world);

    /// <summary>
    /// Whether <see cref="Release"/> has run.
    /// </summary>
    bool Released { get; set; }

    /// <summary>
    /// Releases the hold (on the host's thread; a second call does nothing); false when it was not held or the call is refused.
    /// </summary>
    public bool Release()
    {
        if (Released || !_owner.Release(_world)) return false;

        Released = true;
        return true;
    }

    /// <inheritdoc/>
    public void Dispose() => Release();
}
