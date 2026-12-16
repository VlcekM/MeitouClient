using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// Unit tests for <see cref="ICameraModifier"/> and <see cref="ModCameraModifiers"/> priority ordering, exclusivity, scoped FOV restore,
/// Photo Mode notifications, and fault isolation.
/// </summary>
public class ModCameraModifierTests
{
    sealed class RefModifier(int priority, RefModifier.ActionRef? modify = null, Action<bool>? onPhoto = null) : ICameraModifier
    {
        public delegate void ActionRef(ref CameraModifierContext context);
        public int Priority => priority;
        public void ModifyCamera(ref CameraModifierContext context) => modify?.Invoke(ref context);
        public void OnPhotoModeChanged(bool active) => onPhoto?.Invoke(active);
    }

    [Fact]
    public void Modifiers_run_in_priority_order_and_exclusive_stops_later_modifiers()
    {
        var order = new List<string>();
        var mods = new ModCameraModifiers();

        mods.Add("mod.base", [
            new RefModifier(0, (ref CameraModifierContext ctx) =>
            {
                order.Add("base");
                ctx.Camera.Yaw = 1.0f;
            }),
        ]);
        mods.Add("mod.killcam", [
            new RefModifier(-10, (ref CameraModifierContext ctx) =>
            {
                order.Add("killcam");
                ctx.Camera.Yaw = 2.5f;
                ctx.Exclusive = true;
            }),
        ]);

        var camera = new WorldCamera();
        mods.Apply(camera, 0.016, false, false, false, false);

        Assert.Equal(["killcam"], order);
        Assert.Equal(2.5f, camera.Yaw);
    }

    [Fact]
    public void Scoped_FieldOfView_and_CinematicView_restore_cleanly_when_released()
    {
        bool active = true;
        var mods = new ModCameraModifiers();
        mods.Add("mod.director", [
            new RefModifier(0, (ref CameraModifierContext ctx) =>
            {
                if (!active) return;
                ctx.FieldOfViewOverride = 0.45f;
                ctx.FocusDistance = 120f;
                ctx.Aperture = 2.8f;
                ctx.CinematicView = true;
            }),
        ]);

        var camera = new WorldCamera();
        float defaultFov = camera.FieldOfView;

        bool cinemaOn = mods.Apply(camera, 0.016, false, false, false, false);
        Assert.True(cinemaOn);
        Assert.Equal(0.45f, camera.FieldOfView);
        Assert.Equal(120f, camera.FocusDistance);
        Assert.Equal(2.8f, camera.Aperture);

        // Next frame: modifier releases its override; base camera resets FocusDistance/Aperture as CameraSync does.
        active = false;
        (camera.FocusDistance, camera.Aperture) = (null, null);
        bool cinemaOff = mods.Apply(camera, 0.016, false, false, false, false);
        Assert.False(cinemaOff);
        Assert.Equal(defaultFov, camera.FieldOfView);
        Assert.Null(camera.FocusDistance);
        Assert.Null(camera.Aperture);
    }

    [Fact]
    public void PhotoMode_pauses_camera_modifiers_and_delivers_lifecycle_notifications()
    {
        var events = new List<bool>();
        int modifyCalls = 0;
        var mods = new ModCameraModifiers();

        mods.Add("mod.cam", [
            new RefModifier(0, modify: (ref CameraModifierContext _) => modifyCalls++, onPhoto: a => events.Add(a)),
        ]);

        var camera = new WorldCamera();
        mods.NotifyPhotoMode(true);
        mods.Apply(camera, 0.016, false, false, isPhotoModeActive: true, false);
        mods.NotifyPhotoMode(false);
        mods.Apply(camera, 0.016, false, false, isPhotoModeActive: false, false);

        Assert.Equal([true, false], events);
        Assert.Equal(1, modifyCalls);
    }

    [Fact]
    public void Faulting_modifier_is_disabled_and_does_not_block_other_modifiers()
    {
        int badCalls = 0;
        int goodCalls = 0;
        var mods = new ModCameraModifiers();

        mods.Add("mod.bad", [
            new RefModifier(0, (ref CameraModifierContext _) =>
            {
                badCalls++;
                throw new InvalidOperationException("boom");
            }),
        ]);
        mods.Add("mod.good", [
            new RefModifier(1, (ref CameraModifierContext ctx) =>
            {
                goodCalls++;
                ctx.Camera.Target = new Vector3(1, 2, 3);
            }),
        ]);

        var camera = new WorldCamera();
        mods.Apply(camera, 0.016, false, false, false, false);
        mods.Apply(camera, 0.016, false, false, false, false);

        Assert.Equal(1, badCalls);
        Assert.Equal(2, goodCalls);
        Assert.Equal(new Vector3(1, 2, 3), camera.Target);
    }
}
