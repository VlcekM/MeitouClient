using Meitou.Data.World;
using Meitou.Game.Host.Cameras;
using Meitou.Simulation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// Per-mod holds on the hidden surface and strategy camera limits (<see cref="Modding.ModFrame.HideSurfaceOutside"/>,
/// <see cref="Modding.ModFrame.CameraBounds"/>, docs/modding.md "Interior view and camera"): each mod owns its own hold so two mods do not cancel
/// each other, a faulted mod loses its holds, and loading another world clears them all.
/// </summary>
sealed partial class InteriorView
{
    /// <summary>
    /// Per-mod surface-hiding holds, in order of last set: the last mod whose named building is in the interior view wins.
    /// </summary>
    readonly List<(string Mod, string Building)> _surfaceHolds = [];

    /// <summary>
    /// Per-mod strategy camera limits, in order of last set: the last mod holding limits wins.
    /// </summary>
    readonly List<(string Mod, CameraBounds Bounds)> _cameraHolds = [];

    /// <summary>
    /// The world the current holds belong to: a swap to another world clears them.
    /// </summary>
    World? _holdsWorld;

    /// <summary>
    /// The building in the view whose surroundings are hidden this frame, or null.
    /// </summary>
    internal InteriorVolume? SurfaceHiddenAround { get; private set; }

    /// <summary>
    /// The placement id held by <paramref name="mod"/>, or null when that mod holds none.
    /// </summary>
    internal string? SurfaceHideOf(string mod)
    {
        SyncHoldsWorld();
        for (int i = _surfaceHolds.Count - 1; i >= 0; i--)
            if (_surfaceHolds[i].Mod == mod) return _surfaceHolds[i].Building;
        return null;
    }

    /// <summary>
    /// The strategy camera limits held by <paramref name="mod"/>, or null when that mod holds none.
    /// </summary>
    internal CameraBounds? CameraBoundsOf(string mod)
    {
        SyncHoldsWorld();
        for (int i = _cameraHolds.Count - 1; i >= 0; i--)
            if (_cameraHolds[i].Mod == mod) return _cameraHolds[i].Bounds;
        return null;
    }

    /// <summary>
    /// The carriers <paramref name="mod"/> holds cut away from view (<see cref="Carriers"/>; empty when none).
    /// </summary>
    internal IReadOnlyCollection<Meitou.Simulation.Carriers.CarrierId> HiddenCarriersOf(string mod)
    {
        SyncHoldsWorld();
        return Carriers.Of(mod);
    }

    /// <summary>
    /// Sets <paramref name="mod"/>'s carriers cut away from view in place of its last (null or empty releases them).
    /// </summary>
    internal void SetHiddenCarriers(string mod, IReadOnlyCollection<Meitou.Simulation.Carriers.CarrierId>? carriers)
    {
        SyncHoldsWorld();
        Carriers.Set(mod, carriers);
    }

    /// <summary>
    /// Sets or releases <paramref name="mod"/>'s surface-hiding hold (null or empty releases only that mod's hold).
    /// </summary>
    internal void SetSurfaceHide(string mod, string? building)
    {
        SyncHoldsWorld();
        RemoveMod(_surfaceHolds, mod);
        if (!string.IsNullOrEmpty(building)) _surfaceHolds.Add((mod, building));
    }

    /// <summary>
    /// Sets or releases <paramref name="mod"/>'s strategy camera limits (null or invalid limits release only that mod's hold).
    /// </summary>
    internal void SetCameraBounds(string mod, CameraBounds? bounds)
    {
        SyncHoldsWorld();
        RemoveMod(_cameraHolds, mod);
        if (bounds is { Valid: true } valid) _cameraHolds.Add((mod, valid));
        if (host.Session is { } session) session.Camera.Bounds = _cameraHolds.Count > 0 ? _cameraHolds[^1].Bounds : null;
    }

    /// <summary>
    /// Releases every view and camera hold owned by <paramref name="mod"/>, its hidden carriers too (for example when its frame or key callback
    /// faults).
    /// </summary>
    internal void ReleaseMod(string mod)
    {
        SyncHoldsWorld();
        RemoveMod(_surfaceHolds, mod);
        RemoveMod(_cameraHolds, mod);
        Carriers.Release(mod);
        if (host.Session is { } session) session.Camera.Bounds = _cameraHolds.Count > 0 ? _cameraHolds[^1].Bounds : null;
    }

    /// <summary>
    /// Suspends the hidden-surface render and pick state while drawing the title screen, character editor or a frame without loaded objects.
    /// </summary>
    internal void ClearSurfaceHide()
    {
        SurfaceHiddenAround = null;
        host.Render.SurfaceHiddenOutside = null;
        host.Render.SurfaceHiddenBuilding = null;
        if (host.Player is { } player) player.Picking.GroundHidden = false;
        if (host.ActiveObjects is { } objects) objects.HiddenSurfaceBuilding = null;
    }

    /// <summary>
    /// Clears all mod holds when the host switches to a different world (save load or new game).
    /// </summary>
    void SyncHoldsWorld()
    {
        var world = host.Session?.World;
        if (ReferenceEquals(_holdsWorld, world)) return;

        _holdsWorld = world;
        _surfaceHolds.Clear();
        _cameraHolds.Clear();
        Carriers.Clear();
        ClearSurfaceHide();
        if (host.Session is { } session) session.Camera.Bounds = null;
    }

    /// <summary>
    /// Sets <see cref="SurfaceHiddenAround"/> from the last mod whose held building is currently open in the interior view (viewed, furnished or
    /// held open) and hands it to the renderer and picking.
    /// </summary>
    void ShowHiddenSurface(Rendering.Objects.WorldObjectRenderer objects)
    {
        SyncHoldsWorld();
        SurfaceHiddenAround = null;
        for (int i = _surfaceHolds.Count - 1; i >= 0 && SurfaceHiddenAround is null; i--)
        {
            string id = _surfaceHolds[i].Building;
            if (!InteriorFloors.ContainsKey(id)) continue;
            SurfaceHiddenAround = FindOpenRoom(id);
        }

        var kept = SurfaceHiddenAround;
        host.Render.SurfaceHiddenOutside = kept?.SurfaceCull;
        host.Render.SurfaceHiddenBuilding = kept?.PlacementId;
        objects.HiddenSurfaceBuilding = kept?.PlacementId;
        if (host.Player is { } player) player.Picking.GroundHidden = kept is not null;
        if (host.Session is { } session) session.Camera.Bounds = _cameraHolds.Count > 0 ? _cameraHolds[^1].Bounds : null;
    }

    /// <summary>
    /// The open interior volume with placement id <paramref name="id"/> across viewed, furnished and held-open buildings, or null.
    /// </summary>
    InteriorVolume? FindOpenRoom(string id)
    {
        foreach (var room in _viewed) if (room.PlacementId == id) return room;
        foreach (var room in _furnished) if (room.PlacementId == id) return room;
        foreach (var room in _held) if (room.PlacementId == id) return room;
        return null;
    }

    /// <summary>
    /// Removes every entry owned by <paramref name="mod"/> without allocating a predicate delegate.
    /// </summary>
    static void RemoveMod<T>(List<(string Mod, T Value)> list, string mod)
    {
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i].Mod == mod) list.RemoveAt(i);
    }

    /// <summary>
    /// The building whose hull holds <paramref name="at"/> among the loaded ones, or null.
    /// </summary>
    internal InteriorVolume? InteriorAt(System.Numerics.Vector3 at) => host.ActiveObjects?.InteriorAt(at, InsideMargin);
}
