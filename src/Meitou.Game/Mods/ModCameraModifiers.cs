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
    /// Optional depth-of-field focus distance (world units from the eye) for this frame.
    /// </summary>
    public float? FocusDistance { get; set; }

    /// <summary>
    /// Optional depth-of-field f-number override for this frame.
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
    /// Called on the host thread when Photo Mode is entered (<paramref name="active"/> = true) or exited/abandoned (<paramref name="active"/> = false).
    /// </summary>
    void OnPhotoModeChanged(bool active) { }
}

/// <summary>
/// Committed display-side camera modifiers (<see cref="ModContext.AddCameraModifier"/>), ordered by <see cref="ICameraModifier.Priority"/> then
/// registration order. Tracks scoped <see cref="WorldCamera.FieldOfView"/> overrides so leaving a mod camera restores the previous lens cleanly.
/// </summary>
internal sealed class ModCameraModifiers
{
    sealed class Entry(string owner, ICameraModifier modifier)
    {
        public string Owner { get; } = owner;
        public ICameraModifier Modifier { get; } = modifier;
        public bool Faulted;
    }

    Entry[] _entries = [];
    float? _savedFieldOfView;

    /// <summary>
    /// Whether any camera modifiers are registered (fast-path skip when false).
    /// </summary>
    public bool Any => _entries.Length > 0;

    /// <summary>
    /// Commits one mod's camera modifiers into the ordered array.
    /// </summary>
    public void Add(string owner, IReadOnlyList<ICameraModifier> modifiers)
    {
        if (modifiers.Count == 0) return;

        var added = modifiers.Select(m => new Entry(owner, m));
        _entries = [.. _entries.Concat(added).OrderBy(e => e.Modifier.Priority)];
    }

    /// <summary>
    /// Applies all non-faulted camera modifiers for this frame on the host thread. Returns the resulting scoped <c>CinematicView</c> flag.
    /// </summary>
    public bool Apply(WorldCamera camera, double deltaTime, bool isFreeCamera, bool isCinemaActive, bool isPhotoModeActive, bool cinematicView)
    {
        var entries = _entries;
        if (entries.Length == 0) return cinematicView;

        var ctx = new CameraModifierContext(camera, deltaTime, isFreeCamera, isCinemaActive, isPhotoModeActive, cinematicView);

        if (!isPhotoModeActive)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                if (e.Faulted) continue;
                try
                {
                    e.Modifier.ModifyCamera(ref ctx);
                }
                catch (Exception ex)
                {
                    Fault(e, "ModifyCamera", ex);
                }
                if (ctx.Exclusive) break;
            }

            if (ctx.FieldOfViewOverride is { } fov && float.IsFinite(fov) && fov > 0.05f && fov < 3.0f)
            {
                _savedFieldOfView ??= camera.FieldOfView;
                camera.FieldOfView = fov;
            }
            else if (_savedFieldOfView is { } saved)
            {
                if (!isFreeCamera && !isCinemaActive) camera.FieldOfView = saved;
                _savedFieldOfView = null;
            }

            camera.FocusDistance = ctx.FocusDistance;
            camera.Aperture = ctx.Aperture;
        }

        return ctx.CinematicView;
    }

    /// <summary>
    /// Notifies all non-faulted camera modifiers when Photo Mode enters or exits.
    /// </summary>
    public void NotifyPhotoMode(bool active)
    {
        var entries = _entries;
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Faulted) continue;
            try
            {
                e.Modifier.OnPhotoModeChanged(active);
            }
            catch (Exception ex)
            {
                Fault(e, "OnPhotoModeChanged", ex);
            }
        }
    }

    static void Fault(Entry entry, string stage, Exception ex)
    {
        entry.Faulted = true;
        Console.Error.WriteLine($"mods      {entry.Owner}: camera modifier {stage} faulted and was disabled: {ex.Message}");
    }
}
