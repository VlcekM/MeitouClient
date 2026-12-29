using Meitou.Game.Host.Replica;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Admin title picker opened from F10 → Tools → /titles to grant or revoke any progression badge.
/// </summary>
sealed class AdminTitleMenu(PlayerInterface player, ReplicaConnection? connection, IReadOnlyList<AdminTitleMenu.Target> players)
{
    /// <summary>
    /// One selectable player target and its display label.
    /// </summary>
    internal readonly record struct Target(string Id, string Label);

    /// <summary>
    /// Rows collected for the next menu page.
    /// </summary>
    readonly List<(string Caption, Action Give)> _rows = [];

    /// <summary>
    /// Opens the player picker using the admin roster when loaded, falling back to connected seats.
    /// </summary>
    internal static void Open(PlayerInterface player, ReplicaConnection? connection)
    {
        var targets = Targets(player, connection);
        if (targets.Count == 0)
        {
            player.Chat.Log.Notice(Loc.Tr("That player is not connected."));
            return;
        }

        new AdminTitleMenu(player, connection, targets).PickPlayer(0);
    }

    /// <summary>
    /// Collects player identities from the server roster (connected first), or connected seat names before the roster arrives.
    /// </summary>
    static List<Target> Targets(PlayerInterface player, ReplicaConnection? connection)
    {
        var list = new List<Target>();
        if (connection?.HostPlayers is { Count: > 0 } roster)
        {
            foreach (var p in roster.OrderBy(p => !p.Connected))
            {
                if (string.IsNullOrWhiteSpace(p.PlayerId)) continue;

                string label = p.Faction.Length > 0 ? p.Name + "  ·  " + p.Faction : p.Name;
                if (!p.Connected) label += "  ·  " + Loc.Tr("Off");
                list.Add(new(p.PlayerId, label));
            }

            return list;
        }

        foreach (var seat in player.Session.CurrentSnapshot.Players)
        {
            if (seat.Seat == 0 || seat.Away) continue;
            list.Add(new(seat.Name, seat.Name));
        }

        return list;
    }

    /// <summary>
    /// Displays eight players per page.
    /// </summary>
    void PickPlayer(int start)
    {
        foreach (var target in players.Skip(start).Take(8))
            _rows.Add((target.Label, () => PickTitle(target, start)));

        if (start > 0) _rows.Add((Loc.Tr("Previous"), () => PickPlayer(start - 8)));
        if (start + 8 < players.Count) _rows.Add((Loc.Tr("Next"), () => PickPlayer(start + 8)));

        Show("/titles  ·  " + Loc.Tr("Players"));
    }

    /// <summary>
    /// Lists every faction and service title for <paramref name="target"/>.
    /// </summary>
    void PickTitle(Target target, int page)
    {
        foreach (int badge in ChatBadge.All)
        {
            string label = ChatInk.Insignia(badge) + TitlesWindow.Name(badge);
            var row = (label, (Action)(() => PickAction(target, badge, page)));
            if (ChatBadge.IsAward(badge))
                _rows.Add(Ui.ContextMenuWindow.Inked(row, ChatRows.Ink(ChatInk.BadgeInk((byte)badge))));
            else
                _rows.Add(row);
        }

        _rows.Add((Loc.Tr("Previous"), () => PickPlayer(page)));
        Show("/titles  ·  " + target.Label);
    }

    /// <summary>
    /// Offers granting or revoking <paramref name="badge"/> for <paramref name="target"/>.
    /// </summary>
    void PickAction(Target target, int badge, int page)
    {
        string title = TitlesWindow.Name(badge);
        _rows.Add((Loc.Tr("Add") + "  ·  " + title, () => Send(HostRequestKind.GrantTitle, badge, target)));
        _rows.Add((Loc.Tr("Remove") + "  ·  " + title, () => Send(HostRequestKind.RevokeTitle, badge, target)));
        _rows.Add((Loc.Tr("Previous"), () => PickTitle(target, page)));

        Show(target.Label + "  ·  " + title);
    }

    /// <summary>
    /// Sends the grant or revoke request through the authenticated admin connection.
    /// </summary>
    void Send(HostRequestKind kind, int badge, Target target)
    {
        if (connection?.SendHostRequest(kind, ChatBadge.Key(badge) + " " + target.Id) != true)
            player.Chat.Log.Notice(Loc.Tr("Disabled"));
    }

    /// <summary>
    /// Opens the context menu centred above the middle of the screen with an explicit Close row.
    /// </summary>
    void Show(string title)
    {
        _rows.Add((Loc.Tr("Close"), () => { }));
        var at = new System.Numerics.Vector2(Math.Max(0, player.Width / 2 - 206), player.Height / 4);
        player.ContextMenuWindow.OpenMenu = new(title, at, [.. _rows]) { MinimumWidth = 390 };
        _rows.Clear();
    }
}
