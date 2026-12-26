using System.Diagnostics;
using System.Text.Json.Nodes;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The world settings of the server this game plays on (docs/replication.md "World settings"), the mods' server-wide settings among them: what the
/// settings menu shows of them, and for the host or an admin the changes made there, sent to the server while it runs. A server this game started
/// reads the same settings file, so its host's changes also go into this game's own config, which keeps them for the next game.
/// </summary>
sealed class ServerWorldSettings(GameHost host)
{
    /// <summary>
    /// How long the menu is left quiet before its changes are sent (a dragged slider is one change), and how long until a busy server is asked again.
    /// </summary>
    static readonly TimeSpan Quiet = TimeSpan.FromSeconds(0.3), BusyWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The connection the settings are of; null off a server.
    /// </summary>
    ReplicaConnection? _connection;

    /// <summary>
    /// The server's last message, told from the next by reference.
    /// </summary>
    string? _received;

    /// <summary>
    /// The server's settings, without the changes it has not taken yet.
    /// </summary>
    UserConfig? _server;

    /// <summary>
    /// Whether the menu changed <see cref="View"/> since the last frame.
    /// </summary>
    bool _edited;

    /// <summary>
    /// When the changes are sent (<see cref="Stopwatch"/> timestamp); 0: nothing to send.
    /// </summary>
    long _sendAt;

    /// <summary>
    /// The changes sent and not yet answered (the answer comes with the link's end at the latest).
    /// </summary>
    (JsonObject Changes, Task<HostResult?> Answer)? _request;

    /// <summary>
    /// The changes a lost link's server had not taken, put on the settings it sends once joined again.
    /// </summary>
    JsonObject? _carried;

    /// <summary>
    /// The mods' part of <see cref="_carried"/> (<see cref="RuledModSettings.Changes"/>).
    /// </summary>
    JsonObject? _carriedMods;

    /// <summary>
    /// The mods' server-wide settings, which hold the server's values while this game plays on it.
    /// </summary>
    readonly RuledModSettings _mods = new();

    /// <summary>
    /// The server's world settings as the settings menu shows them, the host's changes included; null off a server and until it sent them.
    /// </summary>
    internal UserConfig? View { get; private set; }

    /// <summary>
    /// Whether this player may change <see cref="View"/> and the mods' server-wide settings: the server's host or an admin.
    /// </summary>
    internal bool MayChange => View is not null && _connection?.IsAdmin == true;

    /// <summary>
    /// Whether Restore defaults resets the server's settings too: for its host only (an admin's preferences are not the server's).
    /// </summary>
    internal bool RestoresDefaults => MayChange && _connection?.IsHost == true;

    /// <summary>
    /// The menu changed <see cref="View"/>.
    /// </summary>
    internal void Edited() => _edited = true;

    /// <summary>
    /// Once a frame: takes what the server sent and answered, and sends the host's changes once the menu was quiet for a moment.
    /// </summary>
    internal void Step()
    {
        if (!ReferenceEquals(host.Replica, _connection)) Begin(host.Replica);
        if (_connection is not { } connection) return;

        if (_edited) KeepEdits();
        TakeAnswer();
        if (connection.Link.WorldSettings is { } sent && !ReferenceEquals(sent, _received)) Receive(sent);
        if (View is not null && _mods.Step(MayChange, host.Servers.HostsServer, host.Config)) _sendAt = After(Quiet);
        if (_sendAt != 0 && _request is null && Stopwatch.GetTimestamp() >= _sendAt) Send(connection);
    }

    /// <summary>
    /// Another connection, or none: nothing is known of its server's settings. One in place of another is the same server joined again
    /// (<see cref="ServerSessions"/>), so the changes the lost link still held are kept for it.
    /// </summary>
    void Begin(ReplicaConnection? connection)
    {
        bool rejoined = connection is not null && MayChange;
        _carriedMods = rejoined ? _mods.Changes() : null;
        _mods.End();
        _carried = rejoined ? UserConfig.WorldSettingChanges(_server!, View!) : null;
        (_connection, _received, _server, View) = (connection, null, null, null);
        (_edited, _sendAt, _request) = (false, 0, null);
    }

    /// <summary>
    /// Takes the server's settings <paramref name="sent"/>, the changes it has not taken yet kept on top: the ones sent and not answered, then what
    /// the menu holds beyond them (a setting put back while its change was under way is such a change too).
    /// </summary>
    void Receive(string sent)
    {
        _received = sent;
        if (UserConfig.FromWorldSettings(sent) is not { } server || UserConfig.FromWorldSettings(sent) is not { } view) return;

        if (_server is not null && View is not null)
        {
            if (_request is { } request)
            {
                view.TakeWorldSettings(request.Changes);
                _server.TakeWorldSettings(request.Changes);
            }
            view.TakeWorldSettings(UserConfig.WorldSettingChanges(_server, View));

            // What an admin changed on a server this game started: the host's own settings keep it as they do the host's changes.
            if (host.Servers.HostsServer) SettingsLink.TakeWorldSettings(host, UserConfig.WorldSettingChanges(View, view));
        }
        else if (_carried is not null && view.TakeWorldSettings(_carried)) _sendAt = After(Quiet);

        (_server, View, _carried) = (server, view, null);
        ReceiveMods(UserConfig.ParseWorldSettings(sent)?[ServerModSettings.Key] as JsonObject);
    }

    /// <summary>
    /// Takes the server's values of the mods' server-wide settings <paramref name="values"/> (null: none), the changes it has not taken yet kept.
    /// </summary>
    void ReceiveMods(JsonObject? values)
    {
        if (_request?.Changes[ServerModSettings.Key] is JsonObject asked) _mods.Taken(asked);
        _mods.Receive(host.Modding.SettingsGroups(), values, MayChange, host.Servers.HostsServer ? host.Config : null);
        if (_carriedMods is not null) _mods.Carry(_carriedMods);
        _carriedMods = null;
    }

    /// <summary>
    /// The menu's changes are sent after a moment; on a server this game started they go into its own config at once.
    /// </summary>
    void KeepEdits()
    {
        _edited = false;
        _sendAt = After(Quiet);
        if (host.Servers.HostsServer && View is not null) SettingsLink.TakeWorldSettings(host, UserConfig.WorldSettingChanges(host.Config, View));
    }

    /// <summary>
    /// Sends the server what the host changed.
    /// </summary>
    void Send(ReplicaConnection connection)
    {
        _sendAt = 0;
        if (_server is null || View is null) return;

        var changes = UserConfig.WorldSettingChanges(_server, View);
        if (_mods.Changes() is { } mods) changes[ServerModSettings.Key] = mods;
        if (changes.Count > 0) _request = (changes, connection.AskHost(HostRequestKind.WorldSettings, changes.ToJsonString(), TimeSpan.MaxValue));
    }

    /// <summary>
    /// Takes the answer to the changes sent: taken, asked again later while the server is busy, or refused and put back.
    /// </summary>
    void TakeAnswer()
    {
        if (_request is not { Answer.IsCompleted: true } request) return;

        _request = null;
        var result = request.Answer.IsCompletedSuccessfully ? request.Answer.Result : null;
        if (result == HostResult.Ok) Taken(request.Changes);
        else if (result is null or HostResult.Busy) _sendAt = Math.Max(_sendAt, After(BusyWait));
        else PutBack();
    }

    /// <summary>
    /// The server took <paramref name="changes"/>: they are its settings now.
    /// </summary>
    void Taken(JsonObject changes)
    {
        _server?.TakeWorldSettings(changes);
        if (changes[ServerModSettings.Key] is JsonObject mods) _mods.Taken(mods);
    }

    /// <summary>
    /// Shows the server's settings again after it refused the host's changes.
    /// </summary>
    void PutBack()
    {
        _mods.PutBack(host.Servers.HostsServer, host.Config);
        if (_server is null || View is null) return;

        var back = UserConfig.WorldSettingChanges(View, _server);
        View.TakeWorldSettings(back);
        if (host.Servers.HostsServer) SettingsLink.TakeWorldSettings(host, back);
        _sendAt = 0;
    }

    /// <summary>
    /// The timestamp <paramref name="wait"/> from now.
    /// </summary>
    static long After(TimeSpan wait) => Stopwatch.GetTimestamp() + (long)(wait.TotalSeconds * Stopwatch.Frequency);
}
