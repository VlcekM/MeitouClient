using System.Numerics;
using Meitou.Simulation;
using Surface = Meitou.Game.Rendering.Overlays.ChristmasModels.Surface;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Gold threads follow the runners through turns, then break into spinning embers. Both streams share one fixed history of the tow path.
/// </summary>
sealed class SleighTrail(Surface[] spark)
{
    /// <summary>
    /// The sample budget caps both the draw count and the length of the trail at high speed.
    /// </summary>
    const int Capacity = 20;

    /// <summary>
    /// Time in game seconds for the last sparks to die after braking.
    /// </summary>
    const float Lifetime = .8f;

    /// <summary>
    /// Runner tips in world space at emission. HalfSpan keeps the bank and heading of the sleigh at that instant.
    /// </summary>
    readonly record struct Sample(Vector3 Centre, Vector3 HalfSpan, double Time);

    /// <summary>
    /// Three unlit colours sharing the baked star's vertex range.
    /// </summary>
    readonly Surface[] _gold = spark, _hot = Tint(spark, new Vector4(1, .97f, .81f, 4)), _amber = Tint(spark, new Vector4(1, .53f, .12f, 4));

    /// <summary>
    /// Emissions in a ring. Only the newest few sample pairs are connected by streaks.
    /// </summary>
    readonly Sample[] _path = new Sample[Capacity];

    /// <summary>
    /// Rider whose trail is currently visible.
    /// </summary>
    CharacterId? _pilot;

    /// <summary>
    /// Last runner placement, including the fractional interval since the last emission.
    /// </summary>
    Sample _last;

    /// <summary>
    /// Total emissions plus progress to the next pair, independent of render frame rate.
    /// </summary>
    double _phase;

    /// <summary>
    /// Drop any unspent particles on landing or when the effect is disabled.
    /// </summary>
    internal void Clear()
    {
        _pilot = null;
        _phase = 0;
    }

    /// <summary>
    /// Sample the rear tips of the skids. A change of rider, seek or teleport must never paint a line across the map.
    /// </summary>
    internal void Draw(ChristmasScene scene, CharacterId pilot, Vector3 origin, Matrix4x4 turn, double time, bool moving)
    {
        var centre = origin + Vector3.TransformNormal(new Vector3(0, .4f, -22), turn);
        var current = new Sample(centre, Vector3.TransformNormal(new Vector3(5.5f * ChristmasScene.BenchScale, 0, 0), turn), time);
        double dt = time - _last.Time;
        float distance = Vector3.Distance(_last.Centre, current.Centre);
        if (_pilot != pilot || dt < 0 || dt > Lifetime || distance > 20 + dt * 1600)
        {
            Clear();
            _pilot = pilot;
        }
        else if (moving && dt > 0) Emit(current, distance, dt);

        _last = current;
        DrawSide(scene, -1, moving);
        DrawSide(scene, 1, moving);
    }

    /// <summary>
    /// Increase spacing with speed. Interpolate every crossed interval so a slow frame or accelerated clock leaves no gaps.
    /// </summary>
    void Emit(Sample current, float distance, double dt)
    {
        double spacing = Math.Clamp(1.6 + .021 * distance / dt, 1.6, 9);
        double end = _phase + distance / spacing;
        int first = Math.Max((int)_phase + 1, (int)end - Capacity + 1);
        for (int i = first; i <= (int)end; i++)
        {
            double t = (i - _phase) / (end - _phase);
            var centre = Vector3.Lerp(_last.Centre, current.Centre, (float)t);
            var span = Vector3.Lerp(_last.HalfSpan, current.HalfSpan, (float)t);
            _path[i % Capacity] = new Sample(centre, span, _last.Time + dt * t);
        }

        _phase = end;
    }

    /// <summary>
    /// The thread stays attached to the runner while moving. Older embers keep their own origin even as the pilot changes course.
    /// </summary>
    void DrawSide(ChristmasScene scene, int side, bool moving)
    {
        var previous = _last.Centre + _last.HalfSpan * side;
        for (int i = (int)_phase; i > 0 && i > (int)_phase - Capacity; i--)
        {
            var p = _path[i % Capacity];
            float elapsed = (float)(_last.Time - p.Time);
            if (elapsed >= Lifetime) break;

            var pos = p.Centre + p.HalfSpan * side;
            float behind = (float)(_phase - i);
            float age = Math.Max(behind / Capacity, elapsed / Lifetime);
            if (age < .4f && (moving || i < (int)_phase)) Streak(scene, previous, pos, 1 - age / .4f);

            Ember(scene, pos, p.HalfSpan, side, i, age, elapsed);
            previous = pos;
        }
    }

    /// <summary>
    /// Stretch the star's central shaft (1.5 units along X) between successive samples, narrowing towards the tail.
    /// </summary>
    void Streak(ChristmasScene scene, Vector3 from, Vector3 to, float strength)
    {
        var delta = to - from;
        float length = delta.Length();
        if (length < .01f || length > 12) return;

        var axis = delta / length;
        var up = Math.Abs(axis.Y) > .95f ? Vector3.UnitX : Vector3.UnitY;
        var turn = Matrix4x4.CreateWorld(Vector3.Zero, Vector3.Cross(axis, up), up);
        var width = .94f * strength;
        var shape = Matrix4x4.CreateScale(length / 1.5f, width, width) * turn;
        scene.Draws.Add((strength > .5f ? _hot : _gold, (from + to) * .5f, shape));
    }

    /// <summary>
    /// Scatter motes away from each runner and let them tumble and fall. The emission index fixes the colour and drift across frames.
    /// </summary>
    void Ember(ChristmasScene scene, Vector3 pos, Vector3 span, int side, int index, float age, float elapsed)
    {
        float phase = (index % 997) * 2.4f + side * 1.9f;
        var (sin, cos) = MathF.SinCos(phase);
        var drift = span * (side * .42f + .94f * sin) + Vector3.UnitY * (6 * cos - 2 * age);
        float twinkle = .94f + .63f * MathF.Sin(phase * 3 + elapsed * 22);
        var spin = Matrix4x4.CreateScale((1 - age) * twinkle) * Matrix4x4.CreateRotationZ(phase + elapsed * side * 5);
        var colour = ((index + side) % 4) switch
        {
            0 => _hot,
            2 => _amber,
            _ => _gold,
        };

        scene.Draws.Add((colour, pos + drift * age, spin));
    }

    /// <summary>
    /// Prepare a colour variant once, outside the draw loop.
    /// </summary>
    static Surface[] Tint(Surface[] source, Vector4 paint) => [.. source.Select(s => s with { Paint = paint })];
}
