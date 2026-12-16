using System.Reflection;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// Verifies the public read-only UI, input, build-mode, dialogue, and steering state properties exposed on <see cref="ModFrame"/>.
/// </summary>
public class ModFrameInputStateTests
{
    [Theory]
    [InlineData(nameof(ModFrame.TitleOpen))]
    [InlineData(nameof(ModFrame.BuildModeActive))]
    [InlineData(nameof(ModFrame.ContextMenuOpen))]
    [InlineData(nameof(ModFrame.DialogueOpen))]
    [InlineData(nameof(ModFrame.Steering))]
    [InlineData(nameof(ModFrame.PhotoModeActive))]
    [InlineData(nameof(ModFrame.ModalOpen))]
    [InlineData(nameof(ModFrame.TextInputFocused))]
    public void Input_and_ui_state_properties_are_public_readonly_booleans(string propertyName)
    {
        var prop = typeof(ModFrame).GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(prop);
        Assert.Equal(typeof(bool), prop.PropertyType);
        Assert.True(prop.CanRead);
        Assert.False(prop.CanWrite);
    }
}
