using Meitou.Data.World;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The surface hiding a code mod asks for (<see cref="Modding.ModFrame.HideSurfaceOutside"/>, docs/modding.md "Frame"): while the building it
/// names is in the interior view, the renderer and the picking leave out the surface around it.
/// </summary>
sealed partial class InteriorView
{
    /// <summary>The building (placement id) a mod hides the surface around, or null (set by <see cref="Modding.ModFrame"/>).</summary>
    internal string? HideSurfaceOutside { get; set; }

    /// <summary>The building in the view whose surroundings are hidden this frame, or null.</summary>
    internal InteriorVolume? SurfaceHiddenAround { get; private set; }

    /// <summary>Sets <see cref="SurfaceHiddenAround"/> and hands it to the renderer and the picking.</summary>
    void ShowHiddenSurface()
    {
        SurfaceHiddenAround = null;
        if (HideSurfaceOutside is { } id && InteriorFloors.ContainsKey(id))
        {
            foreach (var room in _viewed)
                if (room.PlacementId == id) SurfaceHiddenAround = room;
        }

        var kept = SurfaceHiddenAround;
        host.Render.SurfaceHiddenOutside = kept is null ? null : kept.ContainsGround;
        if (host.Player is { } player) player.Picking.GroundHidden = kept is not null;
    }

    /// <summary>The building whose hull holds <paramref name="at"/> among the loaded ones, or null.</summary>
    internal InteriorVolume? InteriorAt(System.Numerics.Vector3 at) => host.ActiveObjects?.InteriorAt(at, InsideMargin);
}
