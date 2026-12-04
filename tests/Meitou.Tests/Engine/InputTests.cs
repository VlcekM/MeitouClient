using Meitou.Game.Host.Input;

namespace Meitou.Tests.Engine;

public class InputTests
{
    readonly InputState _input = new();
    readonly InputBindings _bindings = new();

    ActionState Tick() => _bindings.Resolve(_input.Consume());

    [Fact]
    public void A_press_is_seen_by_exactly_one_of_several_ticks_in_a_frame()
    {
        _input.SetKey(Key.W, true);
        var t1 = Tick();
        var t2 = Tick();
        var t3 = Tick();
        Assert.True(t1.Pressed(InputAction.MoveForward));
        Assert.False(t2.Pressed(InputAction.MoveForward));
        Assert.False(t3.Pressed(InputAction.MoveForward));
        Assert.True(t1.Held(InputAction.MoveForward) && t2.Held(InputAction.MoveForward) && t3.Held(InputAction.MoveForward));
    }

    /// <summary>
    /// A press the interface took (a code mod's ground press) is set only as the pointer's physical state: the bindings and the camera never see
    /// it held, but <see cref="InputState.IsPointerHeld"/> reads it until the button comes up (what <c>ModFrame.Held</c> reads).
    /// </summary>
    [Fact]
    public void A_press_the_interface_took_reads_as_physically_held_but_not_as_bound()
    {
        _input.SetPointer(MouseButton.Right, true);

        Assert.True(_input.IsPointerHeld(MouseButton.Right));
        Assert.False(_input.IsHeld(Binding.Of(MouseButton.Right)));
        Assert.False(_input.IsPointerHeld(MouseButton.Left));

        _input.SetPointer(MouseButton.Right, false);

        Assert.False(_input.IsPointerHeld(MouseButton.Right));
    }
}
