using System.Text.Json.Nodes;
using Meitou.Content;
using Meitou.Game.Host;
using Meitou.Game.Multiplayer;
using Meitou.Modding;

namespace Meitou.Tests.Modding;

/// <summary>
/// A mod's server-wide settings (docs/modding.md "Server-wide settings"): how they are marked, sent in the world settings and taken by the server,
/// and how a client holds the server's values while keeping the player's own.
/// </summary>
public sealed class ServerWideSettingsTests
{
    /// <summary>
    /// A recruiting mod's settings: two decided by the server, one the player's own.
    /// </summary>
    sealed class RecruitSettings
    {
        [Setting("Recruit named characters", Server = true)]
        public bool Uniques { get; set; } = true;

        [Setting("Difficulty", Min = 0.5, Max = 3, Step = 0.5)]
        public double Difficulty { get; set; } = 1;

        [Setting("Window corner", Options = ["left", "right"])]
        public string Corner { get; set; } = "left";
    }

    /// <summary>
    /// A server-wide button.
    /// </summary>
    sealed class ServerButton
    {
        [Setting("Reset", Server = true)]
        public Action Press { get; } = () => { };
    }

    /// <summary>
    /// A server-wide secret.
    /// </summary>
    sealed class ServerSecret
    {
        [Setting("Key", Secret = true, Server = true)]
        public string Key { get; set; } = "";
    }

    /// <summary>
    /// The recruiting mod's settings, with <c>Difficulty</c> made server-wide as a mod built for older games does.
    /// </summary>
    static ModSettingsGroup Group(RecruitSettings? settings = null)
    {
        var group = Context().AddSettings(settings ?? new RecruitSettings());
        group.MakeServerWide("Difficulty");
        return group;
    }

    /// <summary>
    /// A mod context for the mod <c>recruits</c>.
    /// </summary>
    static ModContext Context() =>
        new(new LoadedMod(new ModInfo("Recruits", "mods/Recruits/Recruits.mod", ModSource.Local),
                new CodeModManifest("recruits", ModApi.Version, ["Recruits.dll"], "Recruits.Mod")),
            new ModRegistry(), null!, null!, () => null, null);

    /// <summary>
    /// The attribute and the method both mark a setting; a button, a secret or an unknown key cannot be server-wide.
    /// </summary>
    [Fact]
    public void Settings_are_marked_by_the_attribute_or_the_method()
    {
        var group = Group();

        Assert.Equal([true, true, false], group.Settings.Select(s => s.ServerWide));
        Assert.Contains("button", Assert.Throws<ArgumentException>(() => Context().AddSettings(new ServerButton())).Message);
        Assert.Contains("secret", Assert.Throws<ArgumentException>(() => Context().AddSettings(new ServerSecret())).Message);
        Assert.Throws<ArgumentException>(() => group.MakeServerWide("Missing"));
    }

    /// <summary>
    /// The world settings hold only the server-wide settings, by mod id and key, as invariant text; none when no mod has one.
    /// </summary>
    [Fact]
    public void Only_server_wide_settings_are_sent()
    {
        var values = ServerModSettings.Values([Group()])!;

        Assert.Equal("""{"recruits":{"Uniques":"true","Difficulty":"1"}}""", values.ToJsonString());
        Assert.Null(ServerModSettings.Values([Context().AddSettings(new ServerSecretFree())]));
    }

    /// <summary>
    /// A mod with no server-wide setting.
    /// </summary>
    sealed class ServerSecretFree
    {
        [Setting("Shown")]
        public bool Shown { get; set; }
    }

    /// <summary>
    /// The server takes a change only when every value names a server-wide setting it has and is a value of it; then all of them, as the page sets
    /// them (raising Changed).
    /// </summary>
    [Fact]
    public void The_server_takes_all_changes_or_none()
    {
        var settings = new RecruitSettings();
        var group = Group(settings);
        int changed = 0;
        group.Changed += _ => changed++;

        Assert.Null(ServerModSettings.Checked([group], Json("""{"recruits":{"Uniques":"false","Corner":"right"}}""")));
        Assert.Null(ServerModSettings.Checked([group], Json("""{"recruits":{"Uniques":"maybe"}}""")));
        Assert.Null(ServerModSettings.Checked([group], Json("""{"other":{"Uniques":"false"}}""")));

        ServerModSettings.Take(ServerModSettings.Checked([group], Json("""{"recruits":{"Uniques":"false","Difficulty":"2.4"}}"""))!);
        Assert.Equal((false, 2.5, 2), (settings.Uniques, settings.Difficulty, changed));
    }

    /// <summary>
    /// A ruled setting holds the server's value while the config keeps the player's own, which comes back when the game leaves the server.
    /// </summary>
    [Fact]
    public void A_ruled_setting_keeps_the_players_own_value_aside()
    {
        var settings = new RecruitSettings();
        var difficulty = Group(settings).Settings[1];
        var config = new UserConfig();
        difficulty.Set(2.0);

        Assert.True(difficulty.Rule("3"));
        config.KeepModSetting(difficulty);

        Assert.Equal(3, settings.Difficulty);
        Assert.Equal("2", config.ModSettings["recruits"]["Difficulty"]);
        Assert.False(difficulty.Rule("nine"));

        difficulty.Unrule();
        Assert.Equal((2.0, false), (settings.Difficulty, difficulty.Ruled));
    }

    /// <summary>
    /// On a client a player who is neither host nor admin cannot change a ruled setting: it goes back to the server's at once. The host's change
    /// is told once and sent, kept while the server has not taken it, and the server's at last once taken.
    /// </summary>
    [Fact]
    public void Only_the_host_or_an_admin_changes_a_ruled_setting()
    {
        var settings = new RecruitSettings();
        var group = Group(settings);
        var ruled = new RuledModSettings();
        var config = new UserConfig();
        ruled.Receive([group], Json("""{"recruits":{"Uniques":"false","Difficulty":"1.5"}}"""), mayChange: false);
        Assert.Equal((false, 1.5), (settings.Uniques, settings.Difficulty));

        settings.Uniques = true;
        Assert.False(ruled.Step(mayChange: false, hostsServer: false, config));
        Assert.False(settings.Uniques);

        settings.Uniques = true;
        Assert.True(ruled.Step(mayChange: true, hostsServer: false, config));
        Assert.False(ruled.Step(mayChange: true, hostsServer: false, config));
        Assert.Equal("""{"recruits":{"Uniques":"true"}}""", ruled.Changes()!.ToJsonString());

        ruled.Receive([group], Json("""{"recruits":{"Uniques":"false","Difficulty":"1.5"}}"""), mayChange: true);
        Assert.True(settings.Uniques);

        ruled.Taken(ruled.Changes()!);
        Assert.Null(ruled.Changes());
    }

    /// <summary>
    /// A refused change shows the server's value again; leaving the server gives the player's own values back.
    /// </summary>
    [Fact]
    public void A_refusal_or_leaving_puts_values_back()
    {
        var settings = new RecruitSettings();
        var group = Group(settings);
        var ruled = new RuledModSettings();
        ruled.Receive([group], Json("""{"recruits":{"Uniques":"false","Difficulty":"1"}}"""), mayChange: true);

        settings.Difficulty = 3;
        ruled.PutBack();
        Assert.Equal(1, settings.Difficulty);

        ruled.End();
        Assert.True(settings.Uniques);
        Assert.All(group.Settings, setting => Assert.False(setting.Ruled));
    }

    /// <summary>
    /// The engine's world settings read the same message, the mods' part left to them.
    /// </summary>
    [Fact]
    public void The_world_settings_read_past_the_mods_part()
    {
        var config = new UserConfig().WorldSettings();
        config[ServerModSettings.Key] = Json("""{"recruits":{"Uniques":"false"}}""");

        Assert.NotNull(UserConfig.FromWorldSettings(config.ToJsonString()));
    }

    /// <summary>
    /// <paramref name="json"/> as an object.
    /// </summary>
    static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();
}
