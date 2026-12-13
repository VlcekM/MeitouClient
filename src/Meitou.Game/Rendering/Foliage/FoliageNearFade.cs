using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// The near fade (Meitou, the "Near tree fade" row; docs/render-foliage.md "Near fade"): in the gameplay camera, large vegetation between the eye and
/// the camera's pivot (at most <see cref="Distance"/> from the eye) is dithered out round the middle of the view, so what the camera looks at stays
/// visible while trees behind it stay whole. In photo mode (when turned on there), trees within <see cref="Distance"/> of the eye fade. The main
/// view's cull marks the instances (<see cref="Mark"/>; laid out with the fading ones, so a trunk gets the program with the <c>discard</c>), and the
/// mesh fragment stages fade a marked instance's fragments by their distance from the eye and their angle off the view's axis
/// (<see cref="FoliageShaders"/>). The original draws every tree whole.
/// </summary>
public sealed class FoliageNearFade
{
    /// <summary>
    /// The packed fade a marked instance carries in row 0 w: drawn whole, as 2 (the mesh shaders test it between 1.1 and 1.4).
    /// </summary>
    public const float Mark = 1.25f;

    /// <summary>
    /// The chunk flag of a vegetation group (<see cref="FoliageSizes.IsVegetation"/>), whose instances the cull may mark.
    /// </summary>
    public const uint ChunkFlag = 32;

    /// <summary>
    /// The smallest placed bounding radius marked: the large size class's (<see cref="FoliageSizes.LargeFrom"/>; trees, not bushes).
    /// </summary>
    public const float MinRadius = FoliageSizes.LargeFrom;

    /// <summary>
    /// The shortest fade distance from the eye (world units; 10 m).
    /// </summary>
    public const float MinDistance = 100;

    /// <summary>
    /// The longest fade distance from the eye (world units; 500 m).
    /// </summary>
    public const float MaxDistance = 5000;

    /// <summary>
    /// The default fade distance from the eye (world units; 150 m).
    /// </summary>
    public const float DefaultDistance = 1500;

    /// <summary>
    /// The share of the reach over which the fade comes in towards the eye: whole beyond the reach, fully faded nearer than 80 % of it.
    /// </summary>
    public const float DepthBand = 0.2f;

    /// <summary>
    /// The opacity a marked tree keeps at the most faded (the share of its fragments the pattern keeps).
    /// </summary>
    public const float MinOpacity = 0.2f;

    /// <summary>
    /// The angles off the view's axis (radians): fully faded inside the inner one, whole outside the outer one.
    /// </summary>
    public const float InnerAngle = 0.14f, OuterAngle = 0.3f;

    /// <summary>
    /// The frame's <c>uFoliageNear</c>: xyz the view's forward axis, w the reach (0: no fade).
    /// </summary>
    Vector4 _uniform;

    /// <summary>
    /// The fade distance from the eye (world units), clamped to <see cref="MinDistance"/> .. <see cref="MaxDistance"/>.
    /// </summary>
    float _distance = DefaultDistance;

    /// <summary>
    /// Publishes <c>uFoliageNear</c> as a frame global.
    /// </summary>
    public FoliageNearFade(IGpuContext gpu) => gpu.Globals.PublishUniform("uFoliageNear", () => _uniform);

    /// <summary>
    /// The switch (Meitou, on by default; off: as the original).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The fade distance from the eye (world units; 10 units = 1 m), clamped to <see cref="MinDistance"/> .. <see cref="MaxDistance"/>.
    /// </summary>
    public float Distance
    {
        get => _distance;
        set => _distance = Math.Clamp(value, MinDistance, MaxDistance);
    }

    /// <summary>
    /// Whether the camera is the gameplay one (the strategy camera, not the free camera or a cinema shot); set by the game each frame, false in the
    /// viewer.
    /// </summary>
    public bool Gameplay { get; set; }

    /// <summary>
    /// Whether photo mode has turned the fade on for its view (off by default in photo mode); set by <c>PhotoMode.Apply</c> and cleared on leaving.
    /// </summary>
    public bool PhotoActive { get; set; }

    /// <summary>
    /// The reach of this frame's main view (units from the eye; 0: no fade), set by <see cref="BeginView"/>.
    /// </summary>
    public float Reach { get; private set; }

    /// <summary>
    /// Before the main view's foliage: the reach and the view's axis from <paramref name="camera"/>. In the gameplay camera the reach never passes
    /// the camera's pivot (<see cref="WorldCamera.Distance"/>), so only trees between the eye and what the camera looks at fade; in photo mode (no
    /// pivot) it uses <see cref="Distance"/> directly.
    /// </summary>
    public void BeginView(WorldCamera camera)
    {
        Reach = PhotoActive ? _distance
            : Enabled && Gameplay ? MathF.Min(_distance, camera.Distance)
            : 0;
        _uniform = new Vector4(camera.Forward, Reach);
    }

    /// <summary>
    /// After the main view's foliage: no fade for the other views (the reflection, the shadow cascades).
    /// </summary>
    public void EndView()
    {
        Reach = 0;
        _uniform = default;
    }

    /// <summary>
    /// The cull's <c>ViewData.near</c> for a view with <paramref name="eyeY"/>: the eye's height, the reach and <see cref="MinRadius"/> (zero
    /// without a fade).
    /// </summary>
    public Vector4 CullVector(float eyeY) => Reach > 0 ? new Vector4(eyeY, Reach, MinRadius, 0) : default;
}
