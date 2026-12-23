using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Simulation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Draws NPCs at an even walking speed (docs/replication.md "Responsiveness"). A busy server steps an NPC only every few ticks, and those steps do
/// not line up with the sends, so the positions a replica gets stand still and leap by turns. The drawn position follows them at the NPC's mean
/// speed over its last steps, a little behind, and never past the last server position. The animations take their speed from the same movement
/// (<see cref="VelocityOf"/>), so the feet match the ground. Only the drawn position changes.
/// </summary>
sealed class NpcMotion
{
    #region Settings

    /// <summary>
    /// The longest pause between two steps, in ticks, that is still one walk (the middle tier's 15 ticks and a held frame or two). An NPC that
    /// stood longer starts a new walk.
    /// </summary>
    const int LongestStep = 20;

    /// <summary>
    /// The ticks the first step of a walk is taken to cover at least, as its real start is not known: the period of an NPC walking near players.
    /// </summary>
    const int FirstStep = 3;

    /// <summary>
    /// The speed the first step of a walk is taken to be made at, at most, in units per game second: a run. A long first step then covers the ticks a
    /// run needs, as an NPC stepped rarely would otherwise dash over it and stand until the next.
    /// </summary>
    const float FirstSpeed = 120;

    /// <summary>
    /// The longest distance of one step that is walked; a longer one is a teleport and shown at once.
    /// </summary>
    const float LongestWalk = 150;

    /// <summary>
    /// The share of the earlier steps' distance and time kept at each new one, for the mean speed.
    /// </summary>
    const float Memory = 0.85f;

    /// <summary>
    /// The share of the error in the distance behind the server that one frame corrects.
    /// </summary>
    const float Correction = 0.1f;

    /// <summary>
    /// The ticks in which half the distance to the server's position is caught up by an NPC that is shown where it is from now on (a fight).
    /// </summary>
    const float ReleaseHalfLife = 2;

    #endregion

    #region Frames

    /// <summary>
    /// One NPC's walk.
    /// </summary>
    struct Track
    {
        /// <summary>
        /// The server's position in the frame before and in this one.
        /// </summary>
        public Vector3 Before, Position;

        /// <summary>
        /// The drawn position at the frame's start and end.
        /// </summary>
        public Vector3 From, To;

        /// <summary>
        /// The tick the server's position last changed at.
        /// </summary>
        public long Changed;

        /// <summary>
        /// The distance and the ticks of the last steps, older ones counting less (<see cref="Memory"/>).
        /// </summary>
        public float Distance, Ticks;

        /// <summary>
        /// The longest recent time between two steps, in ticks.
        /// </summary>
        public float Gap;

        /// <summary>
        /// Whether the NPC is shown where the server has it, but for what is left to catch up (a fight, a teleport).
        /// </summary>
        public bool Released;

        /// <summary>
        /// The frame it was last in.
        /// </summary>
        public int Seen;
    }

    /// <summary>
    /// The walks by character, generation included.
    /// </summary>
    readonly Dictionary<CharacterId, Track> _tracks = [];

    /// <summary>
    /// The ticks the shown frame starts and ends at (-1: none yet).
    /// </summary>
    long _from = -1, _to = -1;

    /// <summary>
    /// The length of the shown frame's ticks in game seconds.
    /// </summary>
    float _tickSeconds;

    /// <summary>
    /// The frame's number: a track with another one after a frame is dropped.
    /// </summary>
    int _frame;

    /// <summary>
    /// Forgets every walk: the frames that follow are another world's, even if the tick numbers happen to match.
    /// </summary>
    public void Clear()
    {
        _tracks.Clear();
        (_from, _to) = (-1, -1);
    }

    /// <summary>
    /// Takes the next frame shown. A pause or a jump backwards discards the walks; a gap forwards keeps them.
    /// </summary>
    public void Take(WorldSnapshot current)
    {
        if (current.Tick < _to || current.Clock.IsPaused) _tracks.Clear();

        (_from, _to, _tickSeconds) = (_to, current.Tick, current.Clock.TickSeconds);
        _frame++;
        foreach (var c in current.Characters)
        {
            if (!IsWalker(c)) continue;

            ref var track = ref CollectionsMarshal.GetValueRefOrAddDefault(_tracks, c.Id, out bool known);
            if (known) Advance(ref track, c);
            else track = StandAt(c.Position);

            track.Seen = _frame;
        }

        foreach (var (id, track) in _tracks)
            if (track.Seen != _frame) _tracks.Remove(id);
    }

    /// <summary>
    /// Whether a character's walk may be evened out: an NPC on its feet, with nobody on its shoulder.
    /// </summary>
    static bool IsWalker(CharacterSnapshot c) =>
        !c.IsPlayer && !c.Down && !c.InBed && c.DrawnPose is null && c.Ragdoll is null && c.Carrying.IsNone && c.CarriedBy.IsNone;

    /// <summary>
    /// A track of an NPC standing at <paramref name="position"/>, long enough for its next step to start a walk.
    /// </summary>
    Track StandAt(Vector3 position) => new()
    {
        Before = position, Position = position, From = position, To = position, Changed = _to - LongestStep - 1,
    };

    #endregion

    #region Following

    /// <summary>
    /// Moves a track on to the frame's position of <paramref name="c"/>.
    /// </summary>
    void Advance(ref Track track, CharacterSnapshot c)
    {
        var step = c.Position - track.Position;
        if (step.LengthSquared() > LongestWalk * LongestWalk)
        {
            var before = track.Position;
            track = StandAt(c.Position) with { Before = before, From = before, Released = true };
            return;
        }

        (track.Before, track.Position, track.From) = (track.Position, c.Position, track.To);
        track.Released = c.InCombat;
        int ticks = (int)Math.Min(_to - _from, LongestStep);
        if (step != Vector3.Zero) Measure(ref track, step.Length(), ticks);

        var behind = track.Position - track.To;
        float distance = behind.Length();
        float walked = track.Released
            ? distance * (1 - MathF.Pow(0.5f, ticks / ReleaseHalfLife))
            : ticks == 0 ? 0 : Math.Clamp(Walked(track, distance, ticks), 0, distance);

        track.To = distance - walked < 0.01f ? track.Position : track.To + behind * (walked / distance);
    }

    /// <summary>
    /// Counts a step of <paramref name="distance"/> that arrived in a frame of <paramref name="ticks"/> ticks into the mean speed.
    /// </summary>
    void Measure(ref Track track, float distance, int ticks)
    {
        float gap = _to - track.Changed;
        track.Changed = _to;
        if (gap > LongestStep)
        {
            gap = Math.Clamp(distance / (FirstSpeed * _tickSeconds), Math.Max(ticks, FirstStep), LongestStep);
            (track.Distance, track.Ticks, track.Gap) = (0, 0, 0);
        }

        track.Distance = track.Distance * Memory + distance;
        track.Ticks = track.Ticks * Memory + gap;
        track.Gap = Math.Max(gap, track.Gap * Memory + gap * (1 - Memory));
    }

    /// <summary>
    /// How far an NPC <paramref name="behind"/> the server's position walks in <paramref name="ticks"/> ticks: at its mean speed, corrected towards the
    /// distance that just lasts until its next step is due.
    /// </summary>
    float Walked(in Track track, float behind, int ticks)
    {
        if (track.Ticks <= 0) return behind;

        float speed = track.Distance / track.Ticks;
        float wanted = speed * (Math.Max(track.Gap, ticks) - (_to - track.Changed));

        return speed * ticks + Correction * (behind - wanted);
    }

    #endregion

    #region Reading

    /// <summary>
    /// What the drawn position of <paramref name="id"/> adds to the renderer's blend of the frame's two server positions at <paramref name="alpha"/>.
    /// </summary>
    public Vector3 Offset(CharacterId id, float alpha) =>
        _tracks.TryGetValue(id, out var track)
            ? Vector3.Lerp(track.From, track.To, alpha) - Vector3.Lerp(track.Before, track.Position, alpha)
            : default;

    /// <summary>
    /// The drawn movement of <paramref name="id"/> over the frame in units per game second, ticks being <paramref name="tickSeconds"/> long; null for a
    /// character shown where the server has it, or over an interval that is not known.
    /// </summary>
    public Vector3? VelocityOf(CharacterId id, float tickSeconds)
    {
        if (_from < 0 || _to <= _from || !_tracks.TryGetValue(id, out var track) || track.Released) return null;

        return (track.To - track.From) / ((_to - _from) * tickSeconds);
    }

    #endregion
}
