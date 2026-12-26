using System.Numerics;
using Meitou.Game.Host.Cameras;

namespace Meitou.Modding;

/// <summary>
/// The interior view and the strategy camera's limits for a code mod (docs/modding.md "Interior view and camera"): read the viewed floor and the
/// buildings in the view, step the floor, hide the surface around a building, cut carriers away from view and keep the camera within bounds (an
/// underground place's view).
/// </summary>
public sealed partial class ModFrame
{
    /// <summary>
    /// The id of the mod whose callback is running on this frame (set by the host around each frame or key callback).
    /// </summary>
    internal string? CurrentMod { get; set; }

    /// <summary>
    /// Releases every view, camera and interface hold owned by <paramref name="mod"/>, and the objects it outlined this frame.
    /// </summary>
    internal void ReleaseAll(string mod)
    {
        _host.Interiors.ReleaseMod(mod);
        _host.Modding.Mods?.HiddenHolds.ReleaseMod(mod);
        _host.Modding.Mods?.Outlines.Drop(mod);
    }

    /// <summary>
    /// The viewed floor (PageUp / PageDown's; negative for a basement). Setting it is clamped to the floors of the buildings in the view, as the
    /// keys are.
    /// </summary>
    public int ViewedFloor
    {
        get => _host.Interiors.ViewedFloorValue;
        set => _host.Interiors.ViewedFloor = value;
    }

    /// <summary>
    /// A read-only view of the buildings in the interior view by placement id, with the floor each shows (<c>int.MaxValue</c>: every floor, one
    /// held open).
    /// </summary>
    public IReadOnlyDictionary<string, int> ShownFloors => _host.Interiors.ReadOnlyInteriorFloors;

    /// <summary>
    /// The building whose indoor hull holds <paramref name="point"/> and the floor there, or null outdoors.
    /// </summary>
    public ModInterior? InteriorAt(Vector3 point)
    {
        if (_host.Interiors.InteriorAt(point) is not { } room) return null;

        var centre = Vector2.Zero;
        foreach (var p in room.Footprint) centre += p;
        centre /= Math.Max(room.Footprint.Length, 1);

        float radius = 0;
        foreach (var p in room.Footprint) radius = MathF.Max(radius, Vector2.Distance(p, centre));

        return new ModInterior(room.PlacementId, room.FloorAt(point), room.BottomFloor, room.TopFloor, room.Cavernous, centre, radius);
    }

    /// <summary>
    /// This mod's surface-hiding hold (a building's placement id, or null). Each mod holds its own value: reading returns this mod's hold, setting
    /// null releases only this mod's hold without clearing another mod's, and a faulted mod or world load clears it. Ignored outside a frame or key
    /// callback. While the last held building that is open in the interior view is active, the main view draws no terrain, foliage, sky, water,
    /// reflection or weather particles, skips objects outside its footprint or above its roof, clears to black, and lets ground picks pass through
    /// the terrain to its floors.
    /// </summary>
    public string? HideSurfaceOutside
    {
        get => CurrentMod is { } mod ? _host.Interiors.SurfaceHideOf(mod) : null;
        set
        {
            if (CurrentMod is { } mod) _host.Interiors.SetSurfaceHide(mod, value);
        }
    }

    /// <summary>
    /// This mod's limits on the strategy camera, or null for none: its pivot kept within the radius, its pitch and boom within theirs, while zoom
    /// and pan work as usual inside them (the free camera is not bounded). Each mod holds its own limits: reading returns this mod's hold, setting
    /// null releases only this mod's hold without clearing another mod's, and a faulted mod or world load clears it. Ignored outside a frame or key
    /// callback.
    /// </summary>
    public ModCameraBounds? CameraBounds
    {
        get => CurrentMod is { } mod && _host.Interiors.CameraBoundsOf(mod) is { } b
            ? new ModCameraBounds(b.Centre, b.Radius, b.MinPitch * 180 / MathF.PI, b.MaxDistance) : null;
        set
        {
            if (CurrentMod is not { } mod) return;
            _host.Interiors.SetCameraBounds(mod, value is { } b
                ? new CameraBounds(b.Centre, b.Radius, b.MinPitchDegrees * MathF.PI / 180, b.MaxDistance) : null);
        }
    }

    /// <summary>
    /// The carriers this mod has cut away from view (empty for none; docs/modding.md "Interior view and camera"): what stands on their floors
    /// (<see cref="Meitou.Simulation.Carriers.CarrierFloor"/>, from 2 under a floor's height to 18 over it) is treated as what stands above a
    /// building's shown floor. Its characters, ground items and carried buildings are not drawn or picked, and move clicks and build ghosts pass
    /// through its floors to what lies below. Each mod holds its own set, in place of its last; the hidden carriers are every mod's together. A
    /// faulted mod or world load clears it. Ignored outside a frame or key callback. Display only: the simulation never reads it.
    /// </summary>
    public IReadOnlyCollection<Meitou.Simulation.Carriers.CarrierId> HiddenCarriers
    {
        get => CurrentMod is { } mod ? _host.Interiors.HiddenCarriersOf(mod) : Array.Empty<Meitou.Simulation.Carriers.CarrierId>();
        set
        {
            if (CurrentMod is { } mod) _host.Interiors.SetHiddenCarriers(mod, value);
        }
    }
}

/// <summary>
/// A building's indoor place (<see cref="ModFrame.InteriorAt"/>): its placement id, the floor at the point, its lowest and highest floors, its
/// <c>cavernous</c> flag, and its footprint's centre (X, Z) and radius.
/// </summary>
public sealed record ModInterior(string Building, int Floor, int BottomFloor, int TopFloor, bool Cavernous, Vector2 Centre, float Radius);

/// <summary>
/// Strategy camera limits (<see cref="ModFrame.CameraBounds"/>): the pivot within <paramref name="Radius"/> of <paramref name="Centre"/> (X, Z),
/// the pitch at least <paramref name="MinPitchDegrees"/> above the horizon, the boom at most <paramref name="MaxDistance"/>.
/// </summary>
public sealed record ModCameraBounds(Vector2 Centre, float Radius, float MinPitchDegrees, float MaxDistance);
