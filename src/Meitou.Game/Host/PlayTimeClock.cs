namespace Meitou.Game.Host;

/// <summary>
/// The real time played in the world in play, written as CAMERA <c>meitou play time</c> (docs/formats/save.md "CAMERA"): wall-clock seconds while a
/// world is up, paused or not, counted on from what the loaded save held. The title and main menu and the loading screens don't count.
/// </summary>
sealed class PlayTimeClock(GameHost host)
{
    /// <summary>
    /// The seconds played in the world of <see cref="_worldEpoch"/>.
    /// </summary>
    double _seconds;
    /// <summary>
    /// The <see cref="GameSaves.WorldEpoch"/> <see cref="_seconds"/> counts for; -1 before the first world.
    /// </summary>
    int _worldEpoch = -1;

    /// <summary>
    /// The whole seconds played in the current world.
    /// </summary>
    internal long Seconds
    {
        get
        {
            FollowWorld();
            return (long)_seconds;
        }
    }

    /// <summary>
    /// Once per frame: adds the frame's real seconds <paramref name="realDt"/> while the world is up (no loading screen, no title, a player
    /// faction in it).
    /// </summary>
    internal void Advance(double realDt)
    {
        FollowWorld();
        if (host.Transitions.Covered || host.Player.TitleOpen || !host.Session.World.Player.Exists) return;

        _seconds += realDt;
    }

    /// <summary>
    /// Starts over when the world changed: from the loaded save's play time, 0 for a new world or a save without one.
    /// </summary>
    void FollowWorld()
    {
        if (_worldEpoch == host.Saves.WorldEpoch) return;

        _worldEpoch = host.Saves.WorldEpoch;
        _seconds = host.Saves.LoadedSave?.Source.Camera.PlaySeconds ?? 0;
    }
}
