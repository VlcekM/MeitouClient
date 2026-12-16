using Meitou.Game.Rendering.Frame;

namespace Meitou.Modding;

/// <summary>
/// Per-frame mutable context passed to an <see cref="ICameraModifier"/> (display-side only; zero simulation or <c>World.StateHash</c> impact).
/// </summary>
public ref struct CameraModifierContext
{
    /// <summary>
    /// The drawn world camera for this frame. Modifiers may adjust <see cref="WorldCamera.Target"/>, <see cref="WorldCamera.Yaw"/>,
    /// <see cref="WorldCamera.Pitch"/>, <see cref="WorldCamera.Distance"/>, <see cref="WorldCamera.Roll"/>, or
    /// <see cref="WorldCamera.PreciseEye"/> directly.
    /// </summary>
    public WorldCamera Camera { get; }

    /// <summary>
    /// Elapsed real frame time in seconds.
    /// </summary>
    public double DeltaTime { get; }

    /// <summary>
    /// Whether the engine's free camera is active.
    /// </summary>
    public bool IsFreeCamera { get; }

    /// <summary>
    /// Whether a cinema flight or editor is currently holding the camera.
    /// </summary>
    public bool IsCinemaActive { get; }

    /// <summary>
    /// Whether Photo Mode is currently active.
    /// </summary>
    public bool IsPhotoModeActive { get; }

    /// <summary>
    /// Optional vertical field-of-view override in radians for this frame. When set, the engine automatically restores the previous field of view
    /// once no modifier requests an override, preventing leaked lens state.
    /// </summary>
    public float? FieldOfViewOverride { get; set; }

    /// <summary>
    /// The depth of field's focus distance (world units from the eye; null: automatic focus), starting at the camera's own. What the modifiers
    /// leave is written to the camera and stays there until changed: set it back to null to give the focus back.
    /// </summary>
    public float? FocusDistance { get; set; }

    /// <summary>
    /// The depth of field's f-number (null: the look's aperture), starting at the camera's own. What the modifiers leave is written to the camera
    /// and stays there until changed: set it back to null to give the aperture back.
    /// </summary>
    public float? Aperture { get; set; }

    /// <summary>
    /// When true, enables scoped <c>CinematicView</c> post-processing (depth of field and near-foliage suppression) for this frame without
    /// mutating persistent user graphics settings.
    /// </summary>
    public bool CinematicView { get; set; }

    /// <summary>
    /// When set to true by a modifier, subsequent (higher-<see cref="ICameraModifier.Priority"/>) modifiers are skipped for this frame.
    /// </summary>
    public bool Exclusive { get; set; }

    /// <summary>
    /// The frame's context over <paramref name="camera"/>, its lens values starting at the camera's own.
    /// </summary>
    internal CameraModifierContext(WorldCamera camera, double deltaTime, bool isFreeCamera, bool isCinemaActive, bool isPhotoModeActive,
        bool cinematicView)
    {
        Camera = camera;
        DeltaTime = deltaTime;
        IsFreeCamera = isFreeCamera;
        IsCinemaActive = isCinemaActive;
        IsPhotoModeActive = isPhotoModeActive;
        CinematicView = cinematicView;
        FocusDistance = camera.FocusDistance;
        Aperture = camera.Aperture;
    }
}

/// <summary>
/// A display-side hook into the drawn camera, scoped <c>CinematicView</c> depth of field, and Photo Mode lifecycle
/// (<see cref="ModContext.AddCameraModifier"/>). Modifiers run on the host thread in ascending <see cref="Priority"/> order (ties preserve mod
/// load order). Set <see cref="CameraModifierContext.Exclusive"/> to prevent later modifiers from running on that frame.
/// </summary>
public interface ICameraModifier
{
    /// <summary>
    /// Ordering key: lower priorities run first (default 0; ties preserve registration order). Transient exclusive cameras (kill-cams, drone feeds)
    /// can register at a negative priority and set <see cref="CameraModifierContext.Exclusive"/> = true; post-tweaks (shake) at a positive priority.
    /// </summary>
    int Priority => 0;

    /// <summary>
    /// Called once per frame on the host thread after the engine places the base camera and before Photo Mode / rendering.
    /// </summary>
    void ModifyCamera(ref CameraModifierContext context);

    /// <summary>
    /// Called on the host thread when Photo Mode is entered (<paramref name="active"/> = true) or exited/abandoned
    /// (<paramref name="active"/> = false).
    /// </summary>
    void OnPhotoModeChanged(bool active) { }
}

/// <summary>
/// Committed display-side camera modifiers (<see cref="ModContext.AddCameraModifier"/>), ordered by <see cref="ICameraModifier.Priority"/> then
/// registration order. Tracks scoped <see cref="WorldCamera.FieldOfView"/> overrides so leaving a mod camera restores the previous lens cleanly.
/// </summary>
internal sealed class ModCameraModifiers
{
    /// <summary>
    /// The narrowest field of view (radians) an override may set; a smaller one is ignored.
    /// </summary>
    const float MinFieldOfView = 0.05f;

    /// <summary>
    /// The widest field of view (radians) an override may set; a larger one is ignored.
    /// </summary>
    const float MaxFieldOfView = 3.0f;

    /// <summary>
    /// The modifiers in the order they run.
    /// </summary>
    ModHookEntry<ICameraModifier>[] _entries = [];

    /// <summary>
    /// The camera's field of view before a modifier's override took it; null while none holds it.
    /// </summary>
    float? _savedFieldOfView;

    /// <summary>
    /// Whether any camera modifiers are registered (fast-path skip when false).
    /// </summary>
    public bool Any => _entries.Length > 0;

    /// <summary>
    /// Commits one mod's camera modifiers into the ordered array.
    /// </summary>
    public void Add(string owner, IReadOnlyList<ICameraModifier> modifiers) =>
        _entries = ModHookEntry<ICameraModifier>.Ordered(_entries, owner, modifiers, m => m.Priority);

    /// <summary>
    /// Applies all non-faulted camera modifiers for this frame on the host thread (none in photo mode, which owns the lens). Returns the resulting
    /// scoped <c>CinematicView</c> flag.
    /// </summary>
    public bool Apply(WorldCamera camera, double deltaTime, bool isFreeCamera, bool isCinemaActive, bool isPhotoModeActive, bool cinematicView)
    {
        if (_entries.Length == 0) return cinematicView;

        var ctx = new CameraModifierContext(camera, deltaTime, isFreeCamera, isCinemaActive, isPhotoModeActive, cinematicView);
        if (isPhotoModeActive) return ctx.CinematicView;

        RunModifiers(ref ctx);
        ApplyLens(camera, in ctx, isFreeCamera || isCinemaActive);

        return ctx.CinematicView;
    }

    /// <summary>
    /// Notifies all non-faulted camera modifiers when Photo Mode enters or exits.
    /// </summary>
    public void NotifyPhotoMode(bool active)
    {
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                e.Hook.OnPhotoModeChanged(active);
            }
            catch (Exception ex)
            {
                e.Fault(nameof(ICameraModifier.OnPhotoModeChanged), ex);
            }
        }
    }

    /// <summary>
    /// Hands the context to each non-faulted modifier in order, stopping after one that sets <see cref="CameraModifierContext.Exclusive"/>.
    /// </summary>
    void RunModifiers(ref CameraModifierContext ctx)
    {
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                e.Hook.ModifyCamera(ref ctx);
            }
            catch (Exception ex)
            {
                e.Fault(nameof(ICameraModifier.ModifyCamera), ex);
            }
            if (ctx.Exclusive) break;
        }
    }

    /// <summary>
    /// Lays the modifiers' lens on the camera: a field of view override in range (the camera's own kept to restore once no override is asked, unless
    /// <paramref name="cameraHeld"/>: the free camera or the cinema then keep the lens they have), the focus distance and the aperture.
    /// </summary>
    void ApplyLens(WorldCamera camera, in CameraModifierContext ctx, bool cameraHeld)
    {
        if (ctx.FieldOfViewOverride is { } fov && float.IsFinite(fov) && fov > MinFieldOfView && fov < MaxFieldOfView)
        {
            _savedFieldOfView ??= camera.FieldOfView;
            camera.FieldOfView = fov;
        }
        else if (_savedFieldOfView is { } saved)
        {
            if (!cameraHeld) camera.FieldOfView = saved;
            _savedFieldOfView = null;
        }

        camera.FocusDistance = ctx.FocusDistance;
        camera.Aperture = ctx.Aperture;
    }
}
