using System.Numerics;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// The movement marker (docs/game/ui-input.md "Movement marker"): put down where a right click on the ground sends the selection and faded out over
/// one second of game time, and the client-local AoE heal waves triggered by an admin. The world renderer draws both (<see cref="MarkerRenderer"/>);
/// this keeps their place, progress and strength.
/// </summary>
sealed class MoveMarker(PlayerInterface player)
{
    /// <summary>
    /// Real-time duration of one expanding AoE heal wave in seconds.
    /// </summary>
    const float HealWaveDuration = 0.85f;

    /// <summary>
    /// One active client-local AoE heal wave being animated.
    /// </summary>
    struct ActiveHealWave
    {
        /// <summary>
        /// World-space centre of the wave.
        /// </summary>
        public Vector3 Centre;

        /// <summary>
        /// Maximum radius of the wave in metres.
        /// </summary>
        public float Radius;

        /// <summary>
        /// Elapsed real seconds since the wave started.
        /// </summary>
        public float Elapsed;

        /// <summary>
        /// Snapshot of living characters inside the radius when triggered.
        /// </summary>
        public MarkerRenderer.HealWaveTarget[] Targets;
    }

    /// <summary>
    /// The Stopwatch time of the last fade; 0 before the first.
    /// </summary>
    long _markerFrame;

    /// <summary>
    /// Active client-local AoE heal waves, removed once they pass <see cref="HealWaveDuration"/>.
    /// </summary>
    readonly List<ActiveHealWave> _healWaves = [];

    /// <summary>
    /// Shows the marker at <paramref name="at"/> at full strength (each move order given on the ground), red for an <paramref name="attack"/> move.
    /// </summary>
    internal void PlaceMarker(Vector3 at, bool attack = false)
    {
        if (!player.MovementMarker || player.Markers is not { } marker) return;
        marker.At = at;
        marker.Strength = 1;
        marker.Attack = attack;
    }

    /// <summary>
    /// Starts a client-local expanding heal wave at <paramref name="centre"/> out to <paramref name="radius"/> metres, pulsing every living
    /// character in <paramref name="characters"/> within that radius as the front passes them.
    /// </summary>
    internal void SpawnHealWave(Vector3 centre, float radius, IReadOnlyList<CharacterSnapshot> characters)
    {
        float clamped = Math.Clamp(radius, 0.01f, 2000f);
        float radiusSq = clamped * clamped;
        var targets = new List<MarkerRenderer.HealWaveTarget>();
        foreach (var c in characters)
        {
            if (c.Body is { Dead: true }) continue;

            float dx = c.Position.X - centre.X, dz = c.Position.Z - centre.Z;
            float distSq = dx * dx + dz * dz;
            if (distSq > radiusSq) continue;

            targets.Add(new MarkerRenderer.HealWaveTarget(c.Position, MathF.Sqrt(distSq)));
        }

        _healWaves.Add(new ActiveHealWave { Centre = centre, Radius = clamped, Elapsed = 0, Targets = [.. targets] });
    }

    /// <summary>
    /// Lowers the marker's strength by this frame's game time (0.01 a frame at speed 0, as the original's scaled frame time), and advances any active
    /// client-local AoE heal waves in real time.
    /// </summary>
    internal void FadeMarker()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float frame = _markerFrame == 0 ? 0 : (float)System.Diagnostics.Stopwatch.GetElapsedTime(_markerFrame, now).TotalSeconds;
        _markerFrame = now;
        if (player.Markers is null) return;

        // The rotation marker: while the rotate button is held (FUN_1406b0f90); the renderer lays it over the pivot of the camera it draws with,
        // which a followed character moves every frame. Not in the free camera, which turns about its own eye, nor under the title or the editor,
        // whose views are not the rig's.
        bool orbitHeld = player.Session.Bindings.IsHeld(Host.Input.InputAction.Orbit, player.Session.Input);
        player.Markers.Rotation = orbitHeld && player.RotationMarker
            && !player.Session.Camera.IsFree && !player.TitleOpen && !player.CharacterEditor.EditorOpen;
        UpdateHealWaves(frame);
        if (player.Markers is not { Strength: > 0 } marker) return;

        double speed = player.Session.Simulation.Speed;
        marker.Strength = MathF.Max(0, marker.Strength - (speed > 0 ? frame * (float)speed : 0.01f));
    }

    /// <summary>
    /// Advances active AoE heal waves by <paramref name="frame"/> real seconds and publishes them to <see cref="MarkerRenderer.HealWaves"/>.
    /// </summary>
    void UpdateHealWaves(float frame)
    {
        if (player.Markers is not { } markers) return;
        if (_healWaves.Count == 0)
        {
            if (markers.HealWaves.Length > 0) markers.HealWaves = [];
            return;
        }

        var drawn = new List<MarkerRenderer.HealWave>(_healWaves.Count);
        for (int i = _healWaves.Count - 1; i >= 0; i--)
        {
            var wave = _healWaves[i];
            wave.Elapsed += frame;
            if (wave.Elapsed >= HealWaveDuration)
            {
                _healWaves.RemoveAt(i);
                continue;
            }

            _healWaves[i] = wave;
            drawn.Add(new MarkerRenderer.HealWave(wave.Centre, wave.Radius, wave.Elapsed / HealWaveDuration, wave.Targets));
        }

        markers.HealWaves = drawn.Count > 0 ? [.. drawn] : [];
    }
}