using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Shared tournament desk and live spectator board for both HUDs.
/// </summary>
sealed class ArenaWindow(PlayerInterface player)
{
    /// <summary>
    /// Registered modal.
    /// </summary>
    internal const string Screen = "arena";

    /// <summary>
    /// Rows per page.
    /// </summary>
    internal const int Rows = 7;

    /// <summary>
    /// Actions that require a fighter selection.
    /// </summary>
    static readonly string[] Actions = ["join", "ready", "leave", "queue", "1", "2", "3"];

    /// <summary>
    /// Referee shortcuts available to an administrator.
    /// </summary>
    static readonly string[] Controls = ["create", "start", "pause", "resume", "replay", "cancel"];

    /// <summary>
    /// Selected board and paging offset.
    /// </summary>
    int _tab, _offset;

    /// <summary>
    /// Native HUD and Faithful share the same modal lifetime.
    /// </summary>
    internal bool IsOpen => player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// A snapshot can disappear when the Hub is downgraded.
    /// </summary>
    internal ArenaBoard? Read()
    {
        if (player.Viewer.Projects?.Arena is not { } view) return null;

        var board = new ArenaBoard(view, _tab, _offset);
        _offset = board.Start;
        return board;
    }

    /// <summary>
    /// Close through the registered host so gameplay input resumes.
    /// </summary>
    internal void Close()
    {
        player.FaithfulScreens.Close(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Open from the Hub, chat or the debug menu.
    /// </summary>
    internal void Open()
    {
        if (player.Viewer.Projects?.Arena is null) return;

        if (player.HubWindow.IsOpen) player.HubWindow.Close();
        _offset = _tab = 0;
        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Route an action through the normal permission-checked connection.
    /// </summary>
    internal void Send(string action)
    {
        if (action.Length == 0) Open();
        else if (action == "spar") Spar();
        else if (Actions.Contains(action))
        {
            var actor = player.Selected().FirstOrDefault(c => c.IsPlayer && c.Body is not { Dead: true });
            var id = actor?.Id ?? CharacterId.None;
            player.Say(new ArenaOrder(action, id) { Tick = player.Session.CommandTick });
        }
        else if (player.Session.MayCheat)
            player.Session.Enqueue(new ArenaAdmin(action) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Offer the nearest eligible character in the circle a normal spar. The recipient still sees the invitation and combat comparison.
    /// </summary>
    void Spar()
    {
        var snapshot = player.Session.CurrentSnapshot;
        var hub = snapshot.Sites.FirstOrDefault(s => s.Id == HubWorks.Hub);
        if (hub.Id == null || player.Selected().FirstOrDefault() is not { } actor) return;

        var centre = HubArena.Centre(hub.Position);
        if (!HubWorks.InRange(actor.Position, centre, HubArena.Ring))
        {
            player.Chat.Log.Notice(Loc.Tr("Move your fighter inside the arena."));
            return;
        }

        var candidates = snapshot.Characters
            .Where(c => c.IsPlayer && HubWorks.InRange(c.Position, centre, HubArena.Ring))
            .OrderBy(c => Vector3.DistanceSquared(actor.Position, c.Position));
        foreach (var target in candidates)
        {
            if (player.ContextMenuWindow.SparVerb(target) is not { } offer) continue;

            player.Confirm(Loc.Tr("Arena"), Loc.Tr(offer.Caption) + " · " + MyGuiColours.Literal(target.Name), offer.Give);
            return;
        }

        player.Chat.Log.Notice(Loc.Tr("No sparring partner in the ring."));
    }

    /// <summary>
    /// The Faithful edit box also emits a text event for each character.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Action == "Submit") Submit(player.FaithfulScreens.GetText(Screen, "ArenaCommand"));
        else if (e.Action != "text") Activate(e.Action);
    }

    /// <summary>
    /// Both command fields accept the same command length as the server console.
    /// </summary>
    internal void Submit(string text)
    {
        string action = text.Trim();
        if (action.Length is > 0 and <= 128 && player.Session.MayCheat) Send(action);
    }

    /// <summary>
    /// Navigation, quick actions and confirmation prompts shared by both HUDs.
    /// </summary>
    internal void Activate(string key)
    {
        if (key == "CloseButton") Close();
        else if (key.StartsWith("Page", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int tab))
        {
            _tab = tab;
            _offset = 0;
        }
        else if (key == "PreviousPage") _offset = Math.Max(0, _offset - Rows);
        else if (key == "NextPage") _offset += Rows;
        else if (key == "spar") Spar();
        else if (key == "create") Send("create 64 0 " + Loc.Tr("Tournament"));
        else if (key is "leave" or "cancel")
            player.Confirm(Loc.Tr("Arena"), key == "leave" ? Loc.Tr("Leave") : Loc.Tr("Cancel"), () => Send(key));
        else if (Controls.Contains(key) || Actions.Contains(key)) Send(key);
    }

    /// <summary>
    /// Supply the original widget tree with the current page.
    /// </summary>
    internal void Bind(UiBindings b) => FaithfulArena.Bind(b, Read(), player.Viewer.Projects, player.Session.MayCheat);
}
