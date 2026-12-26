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
    /// The server's value of each server-wide setting this game has, as the server last sent or took it and the mod's property holds it.
    /// </summary>
    readonly Dictionary<ModSetting, string> _server = [];

    /// <summary>
    /// The value each one had when last looked at, so a change is told once.
    /// </summary>
    readonly Dictionary<ModSetting, string> _seen = [];

    /// <summary>
    /// Takes the server's values <paramref name="values"/> (null: none) for the settings of <paramref name="groups"/>. A setting whose change
    /// <paramref name="mayChange"/> made and the server has not taken yet keeps it; one no longer sent gets the player's own value back. On a
    /// server this game started, <paramref name="own"/> is the host's config: a value an admin changed there is kept in it for the next game.
    /// </summary>
    internal void Receive(IEnumerable<ModSettingsGroup> groups, JsonObject? values, bool mayChange, UserConfig? own = null)
    {
        var sent = values is null ? [] : ServerModSettings.Named(groups, values).ToDictionary(change => change.Setting, change => change.Text);
        foreach (var gone in _server.Keys.Where(setting => !sent.ContainsKey(setting)).ToList()) Release(gone);

        foreach (var (setting, text) in sent)
        {
            bool known = _server.TryGetValue(setting, out string? before);
            if (mayChange && known && setting.Text != before)
            {
                _server[setting] = text;
                continue;
            }

            if (!setting.Rule(text)) continue;

            _server[setting] = _seen[setting] = setting.Text;
            if (known && setting.Text != before && own is not null) KeepOwn(setting, own);
        }
    }

    /// <summary>
    /// Sets the changes <paramref name="changes"/> (<see cref="Changes"/>' form) a lost link's server had not taken, on the values it sent once
    /// joined again; the next <see cref="Step"/> tells them.
    /// </summary>
    internal void Carry(JsonObject changes)
    {
        foreach (var (setting, text) in ServerModSettings.Named(_server.Keys.Select(s => s.Group).Distinct(), changes))
            if (_server.ContainsKey(setting)) setting.Take(text);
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
            if (!mayChange && text != server) setting.Rule(server);
            else if (_seen.GetValueOrDefault(setting) != text)
            {
                edited = true;
                if (hostsServer) KeepOwn(setting, config);
            }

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
    /// The server refused the changes: every setting shows its value again; on a server this game started (<paramref name="hostsServer"/>) the
    /// host's own value is it again too, kept in <paramref name="config"/>.
    /// </summary>
    internal void PutBack(bool hostsServer, UserConfig config)
    {
        foreach (var (setting, server) in _server)
        {
            if (setting.Text == server) continue;

            setting.Rule(server);
            _seen[setting] = setting.Text;
            if (hostsServer) KeepOwn(setting, config);
        }
    }

    /// <summary>
    /// The game left the server: every setting gets the player's own value back.
    /// </summary>
    internal void End()
    {
        foreach (var setting in _server.Keys.ToList()) Release(setting);
    }

    /// <summary>
    /// Makes the value now the host's own as well, kept in <paramref name="config"/> for the next game.
    /// </summary>
    static void KeepOwn(ModSetting setting, UserConfig config)
    {
        setting.Adopt();
        config.KeepModSetting(setting);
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
