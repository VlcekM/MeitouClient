namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The camera's cut to <see cref="Speaker"/>, a character starting an ANNOUNCEMENT (<see cref="AnnouncementCuts"/>). The host acts on each object
/// once, by reference: a loaded or new world starts its cuts again.
/// </summary>
public sealed record CameraCut(CharacterId Speaker);

/// <summary>
/// The camera cut of an ANNOUNCEMENT's start (event 2, <c>FUN_140683f90</c>, <b>Verified</b>): when a line of it was picked, the camera jumps to
/// the announcing character (<c>PlayerInterface::focusCamera</c>) unless that character was the last to announce and the game day has not changed
/// since (docs/game/dialogue.md "Ambient conversations", announcement camera cut).
/// </summary>
sealed class AnnouncementCuts
{
    /// <summary>
    /// The last character to start an announcement; none before the first.
    /// </summary>
    CharacterId _last = CharacterId.None;

    /// <summary>
    /// The game day of the last announcement's start; -1 before the first.
    /// </summary>
    long _day = -1;

    /// <summary>
    /// The last cut asked of the host; null: none yet.
    /// </summary>
    public CameraCut? Published { get; private set; }

    /// <summary>
    /// <paramref name="speaker"/> starts an announcement: a cut to it unless it was the last announcer on the same game day; either way it
    /// becomes the last.
    /// </summary>
    public void Started(World world, CharacterId speaker)
    {
        long day = (long)Math.Floor(world.GameHours / 24);
        if (speaker != _last || day != _day) Published = new CameraCut(speaker);

        _last = speaker;
        _day = day;
    }
}
