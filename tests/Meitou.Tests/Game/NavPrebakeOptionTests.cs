using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Game;

/// <summary>
/// The server's navmesh pre-bake options of the command line (<c>--nav-prebake</c>, <c>--nav-prebake-radius</c>; docs/launch-options.md) and the
/// <see cref="ServerScaling"/> they make.
/// </summary>
public class NavPrebakeOptionTests
{
    /// <summary>
    /// The server settings the command line <paramref name="args"/> make; null without <c>--server</c>.
    /// </summary>
    static ServerScaling? Settings(params string[] args) => GameOptions.Split(args).Item1.ServerSettings();

    /// <summary>
    /// Without the options a server pre-bakes the towns' own zones.
    /// </summary>
    [Fact]
    public void A_server_without_the_options_prebakes_the_towns()
    {
        var settings = Settings("--server")!;

        Assert.Equal(NavPrebakeSet.Towns, settings.NavPrebake);
        Assert.Equal(0, settings.NavPrebakeTownRadius);
    }

    /// <summary>
    /// Each set's name is read into the setting.
    /// </summary>
    [Theory]
    [InlineData("none", NavPrebakeSet.None)]
    [InlineData("towns", NavPrebakeSet.Towns)]
    [InlineData("all", NavPrebakeSet.All)]
    public void The_prebake_set_is_read_into_the_settings(string value, NavPrebakeSet expected)
    {
        Assert.Equal(expected, Settings("--server", "--nav-prebake", value)!.NavPrebake);
    }

    /// <summary>
    /// The radius is read into the setting; a negative one is taken as 0.
    /// </summary>
    [Theory]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("3", 3)]
    [InlineData("-2", 0)]
    public void The_prebake_radius_is_read_into_the_settings(string value, int expected)
    {
        Assert.Equal(expected, Settings("--server", "--nav-prebake-radius", value)!.NavPrebakeTownRadius);
    }

    /// <summary>
    /// The two options together set both, whatever their order, and leave the rest of the server settings at their defaults.
    /// </summary>
    [Fact]
    public void Both_options_set_both_settings_and_nothing_else()
    {
        var settings = Settings("--nav-prebake-radius", "2", "--server", "--nav-prebake", "all")!;

        Assert.Equal(settings, ServerScaling.Default with { NavPrebake = NavPrebakeSet.All, NavPrebakeTownRadius = 2 });
    }

    /// <summary>
    /// The options are the server's: without <c>--server</c> there are no server settings, whatever they say.
    /// </summary>
    [Fact]
    public void Without_server_there_are_no_server_settings()
    {
        Assert.Null(Settings("--nav-prebake", "all", "--nav-prebake-radius", "1"));
    }

    /// <summary>
    /// A value that is not a set's name is refused, the set names in the message; so is an option with nothing after it.
    /// </summary>
    [Theory]
    [InlineData("--nav-prebake", "everything")]
    [InlineData("--nav-prebake", "")]
    public void An_unknown_prebake_set_is_refused(string option, string value)
    {
        var error = Assert.Throws<ArgumentException>(() => Settings("--server", option, value));

        Assert.Contains("none, towns or all", error.Message);
    }

    /// <summary>
    /// A radius that is not a whole number is refused (as the other number options are).
    /// </summary>
    [Theory]
    [InlineData("two")]
    [InlineData("1.5")]
    [InlineData("")]
    public void A_radius_that_is_not_a_whole_number_is_refused(string value)
    {
        Assert.Throws<FormatException>(() => Settings("--server", "--nav-prebake-radius", value));
    }

    /// <summary>
    /// An option at the end of the command line, with no value, is refused naming the option.
    /// </summary>
    [Theory]
    [InlineData("--nav-prebake")]
    [InlineData("--nav-prebake-radius")]
    public void An_option_with_no_value_is_refused(string option)
    {
        var error = Assert.Throws<ArgumentException>(() => Settings("--server", option));

        Assert.Contains(option, error.Message);
    }
}
