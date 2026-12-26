using System.Text.Json.Nodes;
using Meitou.Game.Host;
using Meitou.Modding;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The mods' server-wide settings while this game plays on a server (docs/modding.md "Server-wide settings"): each holds the server's value, the
/// player's own kept aside (<see cref="ModSetting.Rule"/>) until the game leaves. The host's or an admin's changes are told to
/// <see cref="ServerWorldSettings"/>, which sends them; anyone else's are put back at once.
/// </summary>
sealed class RuledModSettings
{
    /// <summary>
    /// The server's value of each server-wide setting this game has, as the server last sent or took it.
    /// </summary>
    readonly Dictionary<ModSetting, string> _server = [];

    /// <summary>
    /// The value each one had when last looked at, so a change is told once.
    /// </summary>
    readonly Dictionary<ModSetting, string> _seen = [];

    /// <summary>
    /// Takes the server's values <paramref name="values"/> (null: none) for the settings of <paramref name="groups"/>. A setting whose change
    /// <paramref name="mayChange"/> made and the server has not taken yet keeps it; one no longer sent gets the player's own value back.
    /// </summary>
    internal void Receive(IEnumerable<ModSettingsGroup> groups, JsonObject? values, bool mayChange)
    {
        var sent = values is null ? [] : ServerModSettings.Named(groups, values).ToDictionary(change => change.Setting, change => change.Text);
        foreach (var gone in _server.Keys.Where(setting => !sent.ContainsKey(setting)).ToList()) Release(gone);

        foreach (var (setting, text) in sent)
        {
            bool pending = mayChange && _server.TryGetValue(setting, out string? before) && setting.Text != before;
            if (!pending) setting.Rule(text);
            _server[setting] = text;
        }
    }

    /// <summary>
    /// Once a frame: a value that is not the server's is put back unless <paramref name="mayChange"/>; true when the host or an admin changed one
    /// since the last frame (it is sent once the menu is quiet). On a server this game started (<paramref name="hostsServer"/>) the change is the
    /// host's own value as well, kept in <paramref name="config"/> for the next game.
    /// </summary>
    internal bool Step(bool mayChange, bool hostsServer, UserConfig config)
    {
        bool edited = false;
        foreach (var (setting, server) in _server)
        {
            string text = setting.Text;
            if (text != server && !mayChange) setting.Rule(server);
            else if (_seen.GetValueOrDefault(setting) != text && text != server) edited |= Edited(setting, hostsServer, config);

            _seen[setting] = setting.Text;
        }

        return edited;
    }

    /// <summary>
    /// The host's or an admin's values that are not the server's, by mod id and key; null when there are none.
    /// </summary>
    internal JsonObject? Changes()
    {
        JsonObject? changes = null;
        foreach (var (setting, server) in _server)
            if (setting.Text != server) ServerModSettings.Put(changes ??= [], setting, setting.Text);

        return changes;
    }

    /// <summary>
    /// The server took <paramref name="changes"/> (<see cref="Changes"/>' form): they are its values now.
    /// </summary>
    internal void Taken(JsonObject changes)
    {
        foreach (var (setting, text) in ServerModSettings.Named(_server.Keys.Select(s => s.Group).Distinct(), changes))
            if (_server.ContainsKey(setting)) _server[setting] = text;
    }

    /// <summary>
    /// The server refused the changes: every setting shows its value again.
    /// </summary>
    internal void PutBack()
    {
        foreach (var (setting, server) in _server) setting.Rule(server);
    }

    /// <summary>
    /// The game left the server: every setting gets the player's own value back.
    /// </summary>
    internal void End()
    {
        foreach (var setting in _server.Keys.ToList()) Release(setting);
    }

    /// <summary>
    /// A change of the host's or an admin's to send; on a server this game started, the host's own value too.
    /// </summary>
    static bool Edited(ModSetting setting, bool hostsServer, UserConfig config)
    {
        if (!hostsServer) return true;

        setting.Adopt();
        config.KeepModSetting(setting);
        return true;
    }

    /// <summary>
    /// <paramref name="setting"/> is no longer the server's: the player's own value back.
    /// </summary>
    void Release(ModSetting setting)
    {
        setting.Unrule();
        _server.Remove(setting);
        _seen.Remove(setting);
    }
}
