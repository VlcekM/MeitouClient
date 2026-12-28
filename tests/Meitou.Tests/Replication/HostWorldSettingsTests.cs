using Meitou.Game.Host;
using Meitou.Game.Multiplayer;
using Meitou.Game.Title;
using Meitou.Simulation.Bodies;

namespace Meitou.Tests.Replication;

/// <summary>
/// Per-world advanced difficulty settings passed to a new game or hosted server (<c>--world-setting</c>, <c>meitou.server.json</c>
/// <c>worldSettings</c> and <see cref="HostLauncher.ServerArguments"/>).
/// </summary>
public class HostWorldSettingsTests
{
    /// <summary>
    /// Defaults emit no arguments; non-default sliders and ticks round-trip dynamically through <see cref="NewGameSettings.ToArguments"/> and
    /// <see cref="NewGameSettings.FromArguments"/>, and <see cref="NewGameSettings.ApplyTo"/> transfers the body multipliers.
    /// </summary>
    [Fact]
    public void World_settings_round_trip_and_apply_to_body_options()
    {
        Assert.Empty(new NewGameSettings().ToArguments());

        var custom = new NewGameSettings()
            .Set(0, 2.5f)
            .Set(1, 3f)
            .Set(2, 1.5f)
            .Set(6, 4f)
            .SetTick(0, false)
            .SetTick(1, true);

        var args = custom.ToArguments();
        Assert.Contains("ht=2.5", args);
        Assert.Contains("cod=3", args);
        Assert.Contains("gdm=1.5", args);
        Assert.Contains("nnm=4", args);
        Assert.Contains("bl=false", args);
        Assert.Contains("ep=true", args);

        var pairs = new List<string>();
        for (int i = 0; i + 1 < args.Count; i += 2)
        {
            Assert.Equal("--world-setting", args[i]);
            pairs.Add(args[i + 1]);
        }

        var parsed = NewGameSettings.FromArguments(pairs);
        Assert.True(custom.Matches(parsed));

        var body = parsed.ApplyTo(BodyOptions.Default);
        Assert.Equal(2.5f, body.HungerTime);
        Assert.Equal(3f, body.ChanceOfDeath);
        Assert.Equal(1.5f, body.GlobalDamageMultiplier);
    }

    /// <summary>
    /// Unknown keys, bad syntax, out-of-range sliders, non-boolean ticks and <c>--world-setting</c> without <c>--new-game</c> are refused.
    /// </summary>
    [Fact]
    public void Invalid_world_settings_are_refused()
    {
        Assert.Throws<ArgumentException>(() => NewGameSettings.FromArguments(["ht"]));
        Assert.Throws<ArgumentException>(() => NewGameSettings.FromArguments(["unknown=2"]));
        Assert.Throws<ArgumentException>(() => NewGameSettings.FromArguments(["ht=99"]));
        Assert.Throws<ArgumentException>(() => NewGameSettings.FromArguments(["bl=maybe"]));

        Assert.Throws<ArgumentException>(() => GameOptions.Split(["--server", "--world-setting", "ht=2"]));

        var (parsed, _) = GameOptions.Split(["--server", "--new-game", "--world-setting", "ht=2", "--world-setting", "bl=false"]);
        Assert.Equal(["ht=2", "bl=false"], parsed.WorldSettings);
    }
}
