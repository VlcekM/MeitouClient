using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A busy server can repeat an NPC position before advancing it by several ticks at once. Interpolate that distance over the observed
/// step duration, up to <see cref="MaxSmoothTicks"/>. Only the drawn position changes. Never predict past the last server position.
/// </summary>
sealed class NpcMotion
{
    /// <summary>
    /// Longest logical-tick step smoothed across repeated positions (covers visible, idle-town and middle busy tiers, plus single dropped frames).
    /// </summary>
    const int MaxSmoothTicks = 15;

    /// <summary>
    /// Last authoritative destination, when it changed, and the segment the picture is following.
    /// </summary>
    readonly record struct Track(Vector3 Position, long Changed, Vector3 Delta, long Start, int Duration);

    /// <summary>
    /// Reused maps keyed by generation as well as slot. A character leaving view drops its history on the next frame.
    /// </summary>
    Dictionary<CharacterId, Track> _tracks = new(), _spare = new();

    /// <summary>
    /// Tick range used by the normal renderer's interpolation.
    /// </summary>
    long _from, _to;

    /// <summary>
    /// Discard motion when the server replaces the world, even if the tick numbers happen to match.
    /// </summary>
    public void Clear() => _tracks.Clear();

    /// <summary>
    /// Take one pair of snapshots in display order. Only a backwards jump or pause discards the old motion; forward gaps keep active tracks.
    /// </summary>
    public void Take(WorldSnapshot previous, WorldSnapshot current)
    {
        if (previous.Tick < _to || current.Tick <= previous.Tick || current.Clock.IsPaused) _tracks.Clear();

        (_from, _to) = (previous.Tick, current.Tick);
        _spare.Clear();
        foreach (var c in current.Characters)
        {
            if (c.IsPlayer || c.InCombat || c.Down || c.InBed || c.DrawnPose is not null || c.Ragdoll is not null) continue;
            if (!c.Carrying.IsNone || !c.CarriedBy.IsNone) continue;

            _spare[c.Id] = Next(c);
        }

        (_spare, _tracks) = (_tracks, _spare);
    }

    /// <summary>
    /// Only stretch a movement when positions repeated between updates. Leave ordinary pairs, long stops and teleports alone.
    /// </summary>
    Track Next(CharacterSnapshot c)
    {
        if (!_tracks.TryGetValue(c.Id, out var old)) return new(c.Position, _to, default, _from, 0);
        if (old.Position == c.Position) return old;

        long ticks = _to - old.Changed;
        var delta = c.Position - old.Position;
        if (ticks <= _to - _from || ticks > MaxSmoothTicks || delta.LengthSquared() > 100 * 100)
            return new(c.Position, _to, default, _from, 0);

        return new(c.Position, _to, delta, _from, (int)ticks);
    }

    /// <summary>
    /// Replace the renderer's single-pair blend by the longer blend, including on later pairs whose endpoints are identical.
    /// </summary>
    public Vector3 Offset(CharacterId id, float alpha)
    {
        if (!_tracks.TryGetValue(id, out var track) || track.Duration == 0) return default;

        float elapsed = _from - track.Start + alpha * (_to - _from);
        float ordinary = track.Changed == _to ? alpha : 1;

        return track.Delta * (Math.Clamp(elapsed / track.Duration, 0, 1) - ordinary);
    }
}
