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
    /// <paramref name="json"/> as an object.
    /// </summary>
    static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();
}
