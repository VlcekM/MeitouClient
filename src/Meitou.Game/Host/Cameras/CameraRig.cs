using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host.Input;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.Cameras;

/// <summary>
/// Owns the strategy camera and the free camera, switches between them on <see cref="InputAction.ToggleFreeCamera"/>, updates the
/// active one each tick and keeps the previous and current tick's <see cref="CameraState"/> for drawing between ticks
/// (<see cref="At"/>). Switching modes is a cut (no blend across it). Engine choice: switching to the free camera starts it at the
/// strategy eye looking the same way; switching back puts the strategy pivot on the ground where the free camera's view centre
/// line meets it (within <see cref="LookRange"/>), the boom at that distance (clamped to the zoom limits), yaw as it is and the
/// pitch as it is (clamped to the pitch limits); with no ground in view (looking up or too far) the pivot is the ground under the
/// eye and the boom is the one the strategy camera had before.
/// </summary>
public sealed class CameraRig
{
    /// <summary>
    /// How far the view is followed to find the ground when leaving free flight (engine choice).
    /// </summary>
    public const float LookRange = 20000;

    /// <summary>
    /// The previous and current tick's camera, interpolated for drawing between ticks (<see cref="At"/>).
    /// </summary>
    readonly Interpolated<CameraState> _states;
    /// <summary>
    /// The ground (or sea) height under a point, for the eye and the free camera.
    /// </summary>
    readonly Func<float, float, float> _ground;

    /// <summary>
    /// The height the strategy camera's pivot keeps above: when viewing a basement or sunken interior floor (<see cref="BasementFloors"/>), that floor
    /// even below the terrain; otherwise the ground or the sea, whichever is higher, raised by <see cref="Floors"/> (the game's pivot ray also hits
    /// buildings' floors; docs/formats/camera.md "Height").
    /// </summary>
    public float GroundAt(float x, float z) =>
        BasementFloors?.Invoke(x, z) is { } basement ? basement
        : Floors?.Invoke(x, z) is { } floor ? MathF.Max(_ground(x, z), floor) : _ground(x, z);

    /// <summary>
    /// <see cref="GroundAt(float, float)"/> raised by the map feature surfaces at or under <paramref name="top"/> (<see cref="Features"/>; the game's
    /// group-14 ray, docs/formats/camera.md "Height"). When viewing a basement or sunken interior floor (<see cref="BasementFloors"/>), buried map
    /// features inside the cut room do not push the pivot above the floor.
    /// </summary>
    public float GroundAt(float x, float z, float top) =>
        BasementFloors?.Invoke(x, z) is { } basement ? basement
        : Features?.Invoke(x, z, top) is { } feature ? MathF.Max(GroundAt(x, z), feature) : GroundAt(x, z);

    /// <summary>
    /// The height the strategy camera's eye at (<paramref name="x"/>, <paramref name="eyeY"/>, <paramref name="z"/>) keeps above: a viewed basement
    /// or sunken interior floor (<see cref="BasementFloors"/>), else never below the terrain or sea, plus building floors and map features under it.
    /// </summary>
    public float EyeGroundAt(float x, float z, float eyeY) =>
        BasementFloors?.Invoke(x, z) is { } basement ? basement
        : MathF.Max(_ground(x, z), GroundAt(x, z, eyeY + KenshiCamera.FeatureRayLift));

    /// <summary>
    /// The highest building floor at a point that the strategy camera's pivot rides on, or null (set by the host; the free camera keeps to the
    /// ground).
    /// </summary>
    public Func<float, float, float?>? Floors { get; set; }

    /// <summary>
    /// When a viewed or furnished building at a point shows a basement floor (below 0) or a floor below the terrain, that floor's height so the
    /// strategy and free cameras can descend into it, or null.
    /// </summary>
    public Func<float, float, float?>? BasementFloors { get; set; }

    /// <summary>
    /// The strategy camera's limits (<see cref="CameraBounds"/>; a code mod's, <c>ModFrame.CameraBounds</c>), or null for none.
    /// </summary>
    internal CameraBounds? Bounds { get; set; }

    /// <summary>
    /// The highest map feature surface at (x, z) at or under a height (x, z, top), or null (set by the host; the free camera keeps to the ground).
    /// </summary>
    public Func<float, float, float, float?>? Features { get; set; }

    /// <summary>
    /// A rig on <paramref name="ground"/> (the ground or the sea, whichever is higher, at a point), starting in the strategy camera;
    /// <paramref name="settings"/> are shared by both cameras.
    /// </summary>
    public CameraRig(Func<float, float, float> ground, CameraSettings? settings = null) : this(ground, settings, freeGround: null) { }

    /// <summary>
    /// <see cref="CameraRig(Func{float, float, float}, CameraSettings?)"/> with a separate floor callback <paramref name="freeGround"/> for the
    /// free camera (null uses <paramref name="ground"/>), allowing free/photo cameras to descend below the water plane down to the seabed.
    /// </summary>
    public CameraRig(Func<float, float, float> ground, CameraSettings? settings, Func<float, float, float>? freeGround)
    {
        this._ground = ground;
        Settings = settings ?? new CameraSettings();
        Strategy = new StrategyCamera((x, z, top) => GroundAt(x, z, top), Settings)
        {
            InBasement = (x, z) => BasementFloors?.Invoke(x, z) is not null,
            Bounds = () => Bounds,
        };
        var freeFloor = freeGround ?? _ground;
        Free = new FreeCamera((x, z) => BasementFloors?.Invoke(x, z) ?? freeFloor(x, z), Settings);
        _states = new Interpolated<CameraState>(Strategy.State, CameraState.Lerp);
    }

    /// <summary>
    /// The settings both cameras read.
    /// </summary>
    public CameraSettings Settings { get; }
    /// <summary>
    /// The strategy camera, the one at the start.
    /// </summary>
    public StrategyCamera Strategy { get; }
    /// <summary>
    /// The free camera (<see cref="InputAction.ToggleFreeCamera"/>).
    /// </summary>
    public FreeCamera Free { get; }
    /// <summary>
    /// Whether the free camera is the active one.
    /// </summary>
    public bool IsFree { get; private set; }

    /// <summary>
    /// The camera as of the previous tick.
    /// </summary>
    public CameraState Previous => _states.Previous;
    /// <summary>
    /// The camera as of the latest tick.
    /// </summary>
    public CameraState Current => _states.Current;

    /// <summary>
    /// The camera drawn between the previous (0) and the current (1) tick.
    /// </summary>
    public CameraState At(float alpha) => _states.At(alpha);

    /// <summary>
    /// Moves the strategy camera (leaving free flight if on) and cuts to it: no blend from the old position. <paramref name="height"/> is where the
    /// pivot's map feature ray is first cast from above (<see cref="StrategyCamera.Place"/>): a character's height when placing on one.
    /// </summary>
    public void Place(Vector2 pivotXz, float yaw, float pitch, float distance, float? height = null)
    {
        IsFree = false;
        Strategy.Place(pivotXz, yaw, pitch, distance, height);
        _states.Snap(Strategy.State);
    }

    /// <summary>
    /// The signature before <c>height</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Place(Vector2 pivotXz, float yaw, float pitch, float distance) => Place(pivotXz, yaw, pitch, distance, null);

    /// <summary>
    /// Cuts to the free camera at <paramref name="from"/>'s eye looking the same way (a host's camera handed back, e.g. after the
    /// cinematic camera flew it: only the free camera can stand at any eye); with <paramref name="strategy"/> it then leaves free flight
    /// as <c>;</c> does (the pivot where the view meets the ground).
    /// </summary>
    public void TakeOver(CameraState from, bool strategy)
    {
        Free.Enter(from);
        IsFree = true;
        if (strategy) Toggle();
        _states.Snap(IsFree ? Free.State : Strategy.State);
    }

    /// <summary>
    /// What <see cref="Save"/> keeps of the rig: the strategy camera's placement, and the free camera's state when it was flying.
    /// </summary>
    public readonly record struct Saved(Vector2 PivotXz, float PivotY, float Yaw, float Pitch, float Distance, bool WasFree, CameraState Free);

    /// <summary>
    /// The rig as it is now, for <see cref="Restore"/>.
    /// </summary>
    public Saved Save() => new(Strategy.PivotXz, Strategy.Pivot.Y, Strategy.Yaw, Strategy.Pitch, Strategy.Distance, IsFree, Free.State);

    /// <summary>
    /// Cuts back to the rig <paramref name="saved"/>: the strategy camera where it stood (whatever the free camera did since), or the free camera
    /// where it flew.
    /// </summary>
    public void Restore(Saved saved)
    {
        if (!saved.WasFree)
        {
            Place(saved.PivotXz, saved.Yaw, saved.Pitch, saved.Distance, saved.PivotY);
            return;
        }

        Strategy.Place(saved.PivotXz, saved.Yaw, saved.Pitch, saved.Distance, saved.PivotY);
        TakeOver(saved.Free, false);
    }

    /// <summary>
    /// Moves the strategy pivot without a cut: the view keeps its own yaw, pitch and boom, and the next tick blends from where it was (a camera that
    /// follows).
    /// </summary>
    public void MovePivot(Vector2 pivotXz) => Strategy.Place(pivotXz, Strategy.Yaw, Strategy.Pitch, Strategy.Distance, Strategy.Pivot.Y);

    /// <summary>
    /// Moves the strategy pivot (including its floor height <paramref name="pivotY"/>) without a cut.
    /// </summary>
    public void MovePivot(Vector2 pivotXz, float pivotY) => Strategy.Place(pivotXz, Strategy.Yaw, Strategy.Pitch, Strategy.Distance, pivotY);

    /// <summary>
    /// Keeps the active camera near the player's characters (set up and switched by the host).
    /// </summary>
    public CameraLeash Leash { get; } = new();

    /// <summary>
    /// Whether <paramref name="point"/> is within the camera's reachable range (the camera leash and any active <see cref="Bounds"/>).
    /// </summary>
    public bool InRange(Vector3 point) =>
        Leash.InRange(point)
        && (Bounds is not { Valid: true } b || Vector2.DistanceSquared(new(point.X, point.Z), b.Centre) <= b.Radius * b.Radius);

    /// <summary>
    /// One simulation tick of <paramref name="dt"/> seconds; the leash pulls the camera back before the tick's state is kept.
    /// </summary>
    public void Update(float dt, ActionState actions)
    {
        bool cut = false;
        if (actions.Pressed(InputAction.ToggleFreeCamera))
        {
            Toggle();
            cut = true;
        }
        if (IsFree)
            Free.Update(dt, actions);
        else
            Strategy.Update(dt, actions);

        Leash.Apply(this, dt);
        var next = IsFree ? Free.State : Strategy.State;
        if (cut) _states.Snap(next); else _states.Push(next);
    }

    /// <summary>
    /// Switches the active camera (the cut and placement rules of <see cref="CameraRig"/>).
    /// </summary>
    internal void Toggle()
    {
        if (!IsFree)
        {
            Free.Enter(Strategy.State);
            Free.ReportedDistance = Strategy.Distance;
            IsFree = true;
            return;
        }
        var hit = Free.LookPointOnGround(LookRange);
        var eye = Free.Position;
        Vector3 pivot = hit ?? new Vector3(eye.X, _ground(eye.X, eye.Z), eye.Z);
        float boom = hit is { } h ? Vector3.Distance(eye, h) : Strategy.Distance;
        Strategy.Place(new Vector2(pivot.X, pivot.Z), Free.Yaw, Free.Pitch, boom, pivot.Y);
        IsFree = false;
    }
}