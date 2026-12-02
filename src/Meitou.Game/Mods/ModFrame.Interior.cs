using System.Numerics;
using Meitou.Game.Host.Cameras;

namespace Meitou.Modding;

/// <summary>
/// The interior view and the strategy camera's limits for a code mod (docs/modding.md "Frame"): read the viewed floor and the buildings in the
/// view, step the floor, hide the surface around a building and keep the camera within bounds (an underground place's view).
/// </summary>
public sealed partial class ModFrame
{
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
    /// The buildings in the interior view by placement id, with the floor each shows (<c>int.MaxValue</c>: every floor, one held open).
    /// </summary>
    public IReadOnlyDictionary<string, int> ShownFloors => _host.Interiors.InteriorFloors;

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
    /// A building (placement id) to hide the surface around, or null. While it is in the interior view the main view draws no terrain, foliage,
    /// sky, water or water reflection, nor the objects whose centre stands outside its footprint, and clears to black; ground picks pass through
    /// the hidden terrain to its floors. Kept until set again (null shows the surface).
    /// </summary>
    public string? HideSurfaceOutside
    {
        get => _host.Interiors.HideSurfaceOutside;
        set => _host.Interiors.HideSurfaceOutside = value;
    }

    /// <summary>
    /// Limits on the strategy camera, or null for none: its pivot kept within the radius, its pitch and boom within theirs, while zoom and pan
    /// work as usual inside them. Kept until set again.
    /// </summary>
    public ModCameraBounds? CameraBounds
    {
        get => _host.Session.Camera.Bounds is { } b
            ? new ModCameraBounds(b.Centre, b.Radius, b.MinPitch * 180 / MathF.PI, b.MaxDistance) : null;
        set => _host.Session.Camera.Bounds = value is { } b
            ? new CameraBounds(b.Centre, b.Radius, b.MinPitchDegrees * MathF.PI / 180, b.MaxDistance) : null;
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
