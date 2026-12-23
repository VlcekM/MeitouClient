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

    /// <summary>
    /// <see cref="HostLauncher.ServerArguments"/> passes <see cref="HostGameRequest.WorldSettingArguments"/> for a new game and omits them when
    /// hosting an existing save.
    /// </summary>
    [Fact]
    public void Host_launcher_passes_world_settings_only_for_new_games()
    {
        var worldArgs = new NewGameSettings().Set(0, 2f).Set(6, 3f).ToArguments();

        var newGame = new HostGameRequest(null, "123-gamedata.base", 27015, "coop", HostTransports.Udp, "Host")
        {
            WorldSettingArguments = worldArgs,
        };
        var newArgs = HostLauncher.ServerArguments(newGame);
        Assert.Contains("--new-game", newArgs);
        Assert.Contains("ht=2", newArgs);
        Assert.Contains("nnm=3", newArgs);

        var loadedSave = new HostGameRequest("mysave", null, 27015, "coop", HostTransports.Udp, "Host")
        {
            WorldSettingArguments = worldArgs,
        };
        var loadArgs = HostLauncher.ServerArguments(loadedSave);
        Assert.Contains("--load", loadArgs);
        Assert.DoesNotContain("--world-setting", loadArgs);
    }

    /// <summary>
    /// <c>meitou.server.json</c> <c>worldSettings</c> expands into <c>--world-setting</c> arguments for <c>--new-game</c>, lets command-line keys
    /// win over file keys, and is safely ignored on <c>--load</c> or <c>--continue</c> restarts while still validating the JSON value types.
    /// </summary>
    [Fact]
    public void Server_config_reads_world_settings_and_lets_command_line_win()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "meitou-world-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string file = Path.Combine(tempDir, ServerConfigFile.FileName);
            File.WriteAllText(file, """{ "worldSettings": { "ht": 2, "nnm": 3, "bl": false } }""");

            string[] merged = ServerConfigFile.PrependFromFile(file, ["--server", "--new-game", "--world-setting", "ht=4"], out _);
            var (options, _) = GameOptions.Split(merged);
            var settings = NewGameSettings.FromArguments(options.WorldSettings);
            Assert.Equal(4f, settings[0]);
            Assert.Equal(3f, settings[6]);
            Assert.False(settings.BanditsLoot);

            string[] resumed = ServerConfigFile.PrependFromFile(file, ["--server", "--continue"], out _);
            var (resumedOptions, _) = GameOptions.Split(resumed);
            Assert.Empty(resumedOptions.WorldSettings);

            File.WriteAllText(file, """{ "worldSettings": { "ht": "bad" } }""");
            Assert.Throws<ArgumentException>(() => ServerConfigFile.PrependFromFile(file, ["--server", "--continue"], out _));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
