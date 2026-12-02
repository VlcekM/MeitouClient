using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host.Cameras;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The underground view (docs/render-objects.md "Underground view"), an engine choice: a <c>cavernous</c> building's basement floors (below 0) are
/// a place of their own. A player character stepping onto one views that floor, and while it is viewed the surface is not drawn or picked and the
/// strategy camera keeps to the building.
/// </summary>
sealed partial class InteriorView
{
    /// <summary>The flattest the camera may lie underground (radians above the horizon).</summary>
    static readonly float UndergroundMinPitch = 50 * MathF.PI / 180;

    /// <summary>The camera's longest boom underground: this many times the footprint's radius, never under <see cref="UndergroundMinBoom"/>.</summary>
    const float UndergroundBoomPerRadius = 1.6f;

    const float UndergroundMinBoom = 150;

    /// <summary>The cavernous basement floor a player character stood on last frame (0 when none did).</summary>
    int _playerUnderground;

    /// <summary>The cavernous building whose basement floor is viewed this frame, or null.</summary>
    internal InteriorVolume? Underground { get; private set; }

    /// <summary>
    /// A player character stepping onto a cavernous building's basement floor views that floor; the last one leaving views floor 0. Only the
    /// change moves the view, so PageUp / PageDown keep working in between (the game follows floors only for the followed character).
    /// </summary>
    void FollowIntoUnderground()
    {
        int now = LowestPlayerUnderground();
        if (now == _playerUnderground) return;

        ViewedFloor = now;
        _playerUnderground = now;
    }

    /// <summary>The lowest cavernous basement floor a player character stands on, or 0.</summary>
    int LowestPlayerUnderground()
    {
        int lowest = 0;
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            if (!c.IsPlayer) continue;

            var at = host.DrawnPosition(c);
            foreach (var room in _viewed)
                if (IsCave(room) && room.ContainsGround(at.X, at.Z)) lowest = Math.Min(lowest, room.FloorAt(at));
        }

        return lowest;
    }

    /// <summary>Sets <see cref="Underground"/> and hands it to the renderer and the picking.</summary>
    void ShowUnderground()
    {
        Underground = null;
        foreach (var room in _viewed)
        {
            if (IsCave(room) && InteriorFloors.TryGetValue(room.PlacementId, out int shown) && shown < 0)
            {
                Underground = room;
                break;
            }
        }

        var cave = Underground;
        host.Render.Underground = cave is null ? null : cave.ContainsGround;
        if (host.Player is { } player) player.Picking.GroundHidden = cave is not null;
    }

    static bool IsCave(InteriorVolume room) => room.Cavernous && room.BottomFloor < 0;

    /// <summary>The strategy camera's limits while <see cref="Underground"/> is viewed: over the footprint, steep and close.</summary>
    CameraBounds? UndergroundCameraBounds()
    {
        if (Underground is not { Footprint.Length: > 0 } room) return null;

        var centre = Vector2.Zero;
        foreach (var p in room.Footprint) centre += p;
        centre /= room.Footprint.Length;

        float radius = 0;
        foreach (var p in room.Footprint) radius = MathF.Max(radius, Vector2.Distance(p, centre));

        float boom = MathF.Max(UndergroundMinBoom, radius * UndergroundBoomPerRadius);
        return new CameraBounds(centre, radius, UndergroundMinPitch, boom);
    }
}
