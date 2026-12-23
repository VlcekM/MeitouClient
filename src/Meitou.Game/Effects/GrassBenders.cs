using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Game.Rendering.Foliage;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Session;

namespace Meitou.Game.Effects;

/// <summary>
/// Feeds nearby characters and animals into <see cref="FoliageGrassBend"/> each frame (docs/render-foliage.md "Interactive grass"). Display only:
/// reads the shown snapshot and skips bodies inside buildings or high above terrain.
/// </summary>
sealed class GrassBenders(GameHost host)
{
    #region State and constants

    /// <summary>
    /// Height above terrain (world units = 1.4 m) past which a character is on an upper floor, roof or bridge and does not bend ground grass.
    /// </summary>
    const float MaxAboveGround = 14f;

    /// <summary>
    /// Movement threshold per frame (world units) above which a body counts as moving for temporal motion vectors.
    /// </summary>
    const float MoveThreshold = 0.02f;

    /// <summary>
    /// Running speed (world units/s) at which the directional velocity wake reaches its maximum weight.
    /// </summary>
    const float FullWakeSpeed = 45f;

    /// <summary>
    /// Maximum weight of velocity-direction bias blended with radial outward bending.
    /// </summary>
    const float MaxWakeWeight = 0.45f;

    /// <summary>
    /// Last tracked XZ position and frame counter for one character, used to estimate velocity wake.
    /// </summary>
    struct Tracked
    {
        /// <summary>
        /// World XZ position on <see cref="Frame"/>.
        /// </summary>
        public Vector2 Position;

        /// <summary>
        /// Frame counter when <see cref="Position"/> was recorded.
        /// </summary>
        public int Frame;
    }

    /// <summary>
    /// World session epoch the bend field was last updated for; a change clears old bends and tracked positions.
    /// </summary>
    long _epoch;

    /// <summary>
    /// Monotonic update frame counter.
    /// </summary>
    int _frame;

    /// <summary>
    /// Previous update timestamp (<see cref="Stopwatch.GetTimestamp"/>); 0 before the first update.
    /// </summary>
    long _lastTimestamp;

    /// <summary>
    /// Real seconds elapsed since the previous update, clamped to 0.5 ms .. 0.1 s.
    /// </summary>
    float _dt;

    /// <summary>
    /// Last seen XZ position per character id.
    /// </summary>
    readonly Dictionary<CharacterId, Tracked> _tracked = [];

    /// <summary>
    /// Cached horizontal half-extent (<c>max(hull size X, hull size Z) * 0.5</c>) per race record.
    /// </summary>
    readonly Dictionary<GameRecord, float> _raceHalfExtent = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Picks the characters nearest the camera's target, as many as the field takes.
    /// </summary>
    readonly NearestSlots _nearest = new();

    #endregion

    #region Per-frame gather

    /// <summary>
    /// Once a frame, before the scene draws: queues all grounded characters and animals within the bend window around the camera target.
    /// </summary>
    internal void UpdateGrassBenders()
    {
        if (!GrassBend.Enabled || host.Gpu?.Foliage?.GrassBend is not { } bend)
        {
            if (_tracked.Count > 0) _tracked.Clear();
            return;
        }

        if (_epoch != host.Session.Epoch)
        {
            _epoch = host.Session.Epoch;
            bend.Clear();
            _tracked.Clear();
        }

        AdvanceClock();
        var focus = host.Camera.Target;
        bend.Begin(focus);
        host.Characters.IndexPrevious();
        GatherNearCharacters(bend, focus);

        if (_frame % 256 == 0) PruneTracked();
    }

    /// <summary>
    /// Advances <see cref="_frame"/> and measures <see cref="_dt"/>.
    /// </summary>
    void AdvanceClock()
    {
        _frame++;
        long now = Stopwatch.GetTimestamp();
        _dt = _lastTimestamp == 0 ? 0f : Math.Clamp((now - _lastTimestamp) / (float)Stopwatch.Frequency, 0.0005f, 0.1f);
        _lastTimestamp = now;
    }

    /// <summary>
    /// Scans the current snapshot for grounded characters and animals within the bend field's reach around <paramref name="focus"/>.
    /// </summary>
    void GatherNearCharacters(FoliageGrassBend bend, Vector3 focus)
    {
        float alpha = host.Session.SimulationAlpha;
        float cull = FoliageGrassBend.Reach + 45f;
        var characters = host.Session.CurrentSnapshot.Characters;
        _nearest.Begin(FoliageGrassBend.MaxBenders);
        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            var away = new Vector2(c.Position.X - focus.X, c.Position.Z - focus.Z);
            if (MathF.Abs(away.X) > cull || MathF.Abs(away.Y) > cull || _nearest.Beyond(away.LengthSquared())) continue;
            if (c.Appearance is null || !c.CarriedBy.IsNone || c.InBed || c.Imprisoned) continue;

            _nearest.Add(i, away.LengthSquared());
        }

        foreach (int i in _nearest.Nearest())
        {
            var c = characters[i];
            var shown = host.Characters.PreviousById.TryGetValue(c.Id, out var before)
                ? Interp.Lerp(before.Position, c.Position, alpha)
                : c.Position;

            float groundY = host.Gpu.Terrain.HeightAt(shown.X, shown.Z);
            if (shown.Y - groundY > MaxAboveGround || host.Session.InsideCutRoom(shown)) continue;

            QueueCharacter(bend, c, shown);
        }
    }

    /// <summary>
    /// Computes bend radius, strength, velocity wake and facing fallback for <paramref name="c"/> and adds it to <paramref name="bend"/>.
    /// </summary>
    void QueueCharacter(FoliageGrassBend bend, CharacterSnapshot c, Vector3 shown)
    {
        var pos = new Vector2(shown.X, shown.Z);
        ref var t = ref CollectionsMarshal.GetValueRefOrAddDefault(_tracked, c.Id, out bool known);
        var step = known && t.Frame == _frame - 1 ? pos - t.Position : Vector2.Zero;
        (t.Position, t.Frame) = (pos, _frame);

        float dist = step.Length();
        bool moving = dist > MoveThreshold;
        float speed = _dt > 0f ? dist / _dt : 0f;

        float yaw = float.IsNaN(c.DrawYaw) ? c.Yaw : c.DrawYaw;
        var facing = dist > 1e-3f ? step / dist : new Vector2(MathF.Sin(yaw), MathF.Cos(yaw));
        var wake = dist > 1e-3f ? facing * (MathF.Min(speed / FullWakeSpeed, 1f) * MaxWakeWeight) : Vector2.Zero;

        float halfExtent = HalfExtentOf(c.Appearance!.Race) * MathF.Max(c.Scale, 0.25f);
        bool prone = c.Down || c.StayingLow || c.Ragdoll is not null || c.Body is { Crawling: true };
        float radius = Math.Clamp(halfExtent * 1.4f + (prone ? 7.5f : 5.0f), 6f, 45f);
        float strength = prone ? 1.0f : 0.92f;

        bend.Add(new GrassBender(pos, wake, facing, radius, strength), moving);
    }

    /// <summary>
    /// Cached horizontal half-extent of <paramref name="race"/> from its <c>hull size X</c> and <c>hull size Z</c> fields (default 2.5 units).
    /// </summary>
    float HalfExtentOf(GameRecord race)
    {
        if (_raceHalfExtent.TryGetValue(race, out float cached)) return cached;

        float hx = FieldFloat(race, "hull size X", 5f);
        float hz = FieldFloat(race, "hull size Z", 5f);
        float half = MathF.Max(hx, hz) * 0.5f;
        _raceHalfExtent[race] = half;
        return half;
    }

    /// <summary>
    /// Reads a float or int field from <paramref name="record"/>, returning <paramref name="fallback"/> when absent.
    /// </summary>
    static float FieldFloat(GameRecord record, string key, float fallback) =>
        record.Floats.TryGetValue(key, out float v) ? v : record.Ints.TryGetValue(key, out int n) ? n : fallback;

    /// <summary>
    /// Removes characters not seen on this frame from <see cref="_tracked"/>.
    /// </summary>
    void PruneTracked()
    {
        foreach (var (id, tracked) in _tracked)
            if (tracked.Frame != _frame) _tracked.Remove(id);
    }

    #endregion
}
