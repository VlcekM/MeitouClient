using Meitou.Simulation.Player;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The camera's cut to <see cref="Speaker"/>, a character starting an ANNOUNCEMENT (<see cref="AnnouncementCuts"/>). The host acts on each cut
/// once, by reference locally and by <see cref="Id"/> within one replica session: a loaded or new world starts its cuts again.
/// </summary>
public sealed record CameraCut(CharacterId Speaker)
{
    /// <summary>
    /// Monotonic id of this cut within the world, so a replica keyframe decoding a fresh object for the same cut does not jump the camera again.
    /// </summary>
    public int Id { get; init; }
}

/// <summary>
/// The camera cut of an ANNOUNCEMENT's start (event 2, <c>FUN_140683f90</c>, <b>Verified</b>): when a line of it was picked, the camera jumps to
/// the announcing character (<c>PlayerInterface::focusCamera</c>) unless that character was the last to announce for that faction and the game day
/// has not changed since (docs/game/dialogue.md "Ambient conversations", announcement camera cut).
/// </summary>
sealed class AnnouncementCuts
{
    /// <summary>
    /// Per-faction announcement cut state.
    /// </summary>
    sealed class FactionCut
    {
        /// <summary>
        /// The last character to start an announcement for this faction; none before the first.
        /// </summary>
        public CharacterId Last = CharacterId.None;

        /// <summary>
        /// The game day of the last announcement's start; -1 before the first.
        /// </summary>
        public long Day = -1;

        /// <summary>
        /// The last cut asked of this faction's viewers; null: none yet.
        /// </summary>
        public CameraCut? Published;
    }

    /// <summary>
    /// Per-faction cuts indexed by <see cref="PlayerFaction.Ordinal"/>.
    /// </summary>
    readonly List<FactionCut> _byFaction = [];

    /// <summary>
    /// Sequence counter for <see cref="CameraCut.Id"/>.
    /// </summary>
    int _nextId;

    /// <summary>
    /// The last cut asked of faction <paramref name="factionOrdinal"/>; null: none yet.
    /// </summary>
    public CameraCut? PublishedFor(int factionOrdinal) =>
        (uint)factionOrdinal < (uint)_byFaction.Count ? _byFaction[factionOrdinal].Published : null;

    /// <summary>
    /// <paramref name="speaker"/> starts an announcement targeting <paramref name="side"/> (null for an announcement not aimed at a human faction):
    /// records a cut for it; on a server for every human faction the announcement is for
    /// (<see cref="Population.PopulationSystem.IsAnnouncedTo"/>; all of them when it is aimed at none) with a present seat's camera in range. None for
    /// a faction whose last announcer was <paramref name="speaker"/> on the same game day.
    /// </summary>
    public void Started(World world, CharacterId speaker, PlayerFaction? side)
    {
        long day = (long)Math.Floor(world.GameHours / 24);
        if (world.Settings.Server is null)
        {
            Record(side?.Ordinal ?? 0, speaker, day);
            return;
        }

        if (!world.Characters.TryResolveNext(speaker, out int slot)) return;

        var pos = world.Characters.Next[slot].Position;
        var population = world.SystemOf<Population.PopulationSystem>();
        float range2 = Population.PopulationSystem.AnnounceRange * Population.PopulationSystem.AnnounceRange;
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || !seat.Faction.Exists) continue;
            if (side is not null && !Population.PopulationSystem.IsAnnouncedTo(world, side.Index, seat.Faction.Index)) continue;
            if ((population?.FocusOf(seat.Id) ?? seat.ViewPosition) is not { } cam) continue;

            float dx = pos.X - cam.X;
            float dz = pos.Z - cam.Z;
            if (dx * dx + dz * dz <= range2) Record(seat.Faction.Ordinal, speaker, day);
        }
    }

    /// <summary>
    /// Records <paramref name="speaker"/> on <paramref name="day"/> for faction <paramref name="factionOrdinal"/>.
    /// </summary>
    void Record(int factionOrdinal, CharacterId speaker, long day)
    {
        while (_byFaction.Count <= factionOrdinal) _byFaction.Add(new FactionCut());

        var entry = _byFaction[factionOrdinal];
        if (speaker != entry.Last || day != entry.Day) entry.Published = new CameraCut(speaker) { Id = ++_nextId };

        entry.Last = speaker;
        entry.Day = day;
    }
}
