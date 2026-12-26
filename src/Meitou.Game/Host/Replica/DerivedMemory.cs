using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What the replica remembers of a clip of a character between two frames: the library definition and how far through its clip it was.
/// </summary>
readonly record struct LayerMark(int Definition, float Progress);

/// <summary>
/// What a replica remembers of one character from the frame before, to see what changed (<see cref="ReplicaDerivedEvents"/>).
/// </summary>
sealed class SeenCharacter
{
    /// <summary>
    /// Where it stood.
    /// </summary>
    public Vector3 Position;

    /// <summary>
    /// How far it moved over the step to this frame, per tick (X/Z; zero when it stood still), what the blood on the ground follows.
    /// </summary>
    public Vector2 Velocity;

    /// <summary>
    /// Its body's blood amounts as published (<see cref="CharacterSnapshot.BloodAmounts"/>): the damage its parts show.
    /// </summary>
    public ulong BloodAmounts;

    /// <summary>
    /// The tick of the frame in which one of its parts last showed more damage.
    /// </summary>
    public long RoseTick = long.MinValue;

    /// <summary>
    /// The tick of the frame in which a hit reaction clip last started on it, and whether it was the big one.
    /// </summary>
    public long StumbleTick = long.MinValue;

    /// <summary>
    /// How many bolts were stuck in it, and the tick of the frame in which one last was (a bolt's hit staggers like a blow, but its sound is the
    /// server's).
    /// </summary>
    public int StuckBolts;

    /// <summary>
    /// The tick of the frame in which a bolt last stuck in it (see <see cref="StuckBolts"/>).
    /// </summary>
    public long BoltTick = long.MinValue;

    /// <summary>
    /// Whether the hit reaction that started at <see cref="StumbleTick"/> was the big one.
    /// </summary>
    public bool StumbleBig;

    /// <summary>
    /// Whether it was out cold or dead (<see cref="Dead"/>: dead).
    /// </summary>
    public bool Down, Dead;

    /// <summary>
    /// Whether it was threatened (an animal's alert state, <see cref="CharacterSnapshot.Threatened"/>).
    /// </summary>
    public bool Threatened;

    /// <summary>
    /// The tick of the last frame it was in a fight in (<see cref="CharacterSnapshot.InCombat"/>).
    /// </summary>
    public long FoughtTick = long.MinValue;

    /// <summary>
    /// How many bolts were loaded in its crossbow (<see cref="CharacterSnapshot.CrossbowShots"/>).
    /// </summary>
    public int CrossbowShots;

    /// <summary>
    /// Whether a hit reaction clip was playing: the clip's root motion moves the character while the simulation's velocity, which the blood follows,
    /// is zero.
    /// </summary>
    public bool Staggering;

    /// <summary>
    /// Its fight clips (attacks, blocks, hit reactions) as they were.
    /// </summary>
    public readonly List<LayerMark> Layers = [];

    /// <summary>
    /// Where it last left blood (<c>CharacterCold.BloodMark</c>).
    /// </summary>
    public Vector3 BloodAt;

    /// <summary>
    /// The build-up towards the next drop of blood while carried.
    /// </summary>
    public float BloodDrip;

    /// <summary>
    /// The frame it was last in, to forget the ones that left.
    /// </summary>
    public long Frame;

    /// <summary>
    /// The progress the clip of <paramref name="definition"/> had; -1 when it was not playing.
    /// </summary>
    public float ProgressOf(int definition)
    {
        foreach (var mark in Layers)
            if (mark.Definition == definition) return mark.Progress;

        return -1;
    }

    /// <summary>
    /// Whether any of the 8 parts' bytes of <paramref name="now"/> is above the one in <see cref="BloodAmounts"/>.
    /// </summary>
    public bool ShowsMoreDamage(ulong now)
    {
        for (int shift = 0; shift < 64; shift += 8)
        {
            if ((byte)(now >> shift) > (byte)(BloodAmounts >> shift)) return true;
        }

        return false;
    }
}

/// <summary>
/// What a replica needs to know of a race to make a character's effects: whether it is a robot and the colour of its blood. Made once per look.
/// </summary>
sealed class DerivedRaces(GameDatabase db)
{
    /// <summary>
    /// The facts of one race.
    /// </summary>
    /// <param name="Robot">Whether the race is a robot (<c>HtH_Impacts_Robot</c>, always a ringing parry).</param>
    /// <param name="BloodColour">The race's <c>blood colour</c> (0xRRGGBB).</param>
    /// <param name="Bleeds">Whether the race bleeds at all (<c>bleed rate</c> above 0).</param>
    public sealed record Traits(bool Robot, uint BloodColour, bool Bleeds);

    /// <summary>
    /// The traits of each look's race.
    /// </summary>
    readonly ConditionalWeakTable<CharacterAppearance, Traits> _traits = [];

    /// <summary>
    /// The traits of the race <paramref name="look"/> is of.
    /// </summary>
    public Traits Of(CharacterAppearance look)
    {
        if (_traits.TryGetValue(look, out var known)) return known;

        var race = RaceData.From(look.Race, db);
        var made = new Traits(race.IsRobot, race.BloodColour, race.BleedRate > 0);
        _traits.Add(look, made);
        return made;
    }
}

/// <summary>
/// The step from the frame before to this one: the tick of this frame, how many ticks the step covers and how many seconds.
/// </summary>
readonly record struct FrameStep(long Tick, int Ticks, float Seconds);
