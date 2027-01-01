using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Title;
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
    /// In-game actions, in the same order as the two button strips.
    /// </summary>
    internal static readonly string[] Actions = ["join", "ready", "leave", "queue", "1", "2", "3"];

    /// <summary>
    /// Referee shortcuts available to an administrator.
    /// </summary>
    internal static readonly string[] Controls = ["create", "start", "pause", "resume", "replay", "cancel"];

    /// <summary>
    /// Selected board and paging offset.
    /// </summary>
    int _tab, _offset;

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
    /// The editable command accepts the same setup syntax as /arena and the web console.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        string key = e.Widget;
        if (key == "CloseButton")
        {
            player.FaithfulScreens.Close(Screen);
            player.UpdateMenuPause();
        }
        else if (key.StartsWith("Page", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int tab))
        {
            _tab = tab;
            _offset = 0;
        }
        else if (key == "PreviousPage") _offset = Math.Max(0, _offset - Rows);
        else if (key == "NextPage") _offset += Rows;
        else if (key == "spar") Spar();
        else if (key == "Submit") Send(player.FaithfulScreens.GetText(Screen, "ArenaCommand").Trim());
        else if (key == "create") Send("create 64 0 " + Loc.Tr("Tournament"));
        else if (key is "leave" or "cancel")
            player.Confirm(Loc.Tr("Arena"), key == "leave" ? Loc.Tr("Leave") : Loc.Tr("Cancel"), () => Send(key));
        else if (Controls.Contains(key) || Actions.Contains(key)) Send(key);
    }

    /// <summary>
    /// Draw the current score, rules, paged list and the eligible commands.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        Button(b, "CloseButton", Loc.Tr("Close"));
        b.Text["lbTitle"] = Loc.Tr("Arena · north of the Stephouse bar");
        if (player.Viewer.Projects?.Arena is not { } view)
        {
            b.Text["Status"] = Loc.Tr("Disabled");
            return;
        }

        string[] tabs = [Loc.Tr("Bracket"), Loc.Tr("Players"), Loc.Tr("Results"), Loc.Tr("Rankings"), Loc.Tr("Champions"), Loc.Tr("Queue")];
        for (int i = 0; i < tabs.Length; i++) Button(b, "Page" + i, i == _tab ? "· " + tabs[i] + " ·" : tabs[i]);

        Header(b, view);
        var lines = Lines(view);
        if (_offset >= lines.Length) _offset = 0;
        for (int i = 0; i < Rows && i + _offset < lines.Length; i++)
            b.Text["Line" + i] = MyGuiColours.Literal(lines[_offset + i]);

        Button(b, "PreviousPage", Loc.Tr("Previous"), _offset > 0);
        Button(b, "NextPage", Loc.Tr("Next"), _offset + Rows < lines.Length);
        b.Text["Paging"] = (_offset / Rows + 1) + " / " + Math.Max(1, (lines.Length + Rows - 1) / Rows);
        Commands(b, view);
    }

    /// <summary>
    /// Show registration, UTC schedule and the two players' temporary health.
    /// </summary>
    static void Header(UiBindings b, ArenaView v)
    {
        string phase = v.Phase switch
        {
            "open" => Loc.Tr("Open"),
            "running" => Loc.Tr("In progress"),
            "paused" => Loc.Tr("Paused"),
            _ => Loc.Tr("Closed"),
        };
        string name = v.Name.Length == 0 ? Loc.Tr("Tournament") : MyGuiColours.Literal(v.Name);
        b.Text["Status"] = name + "   ·   " + phase + "   ·   " + v.Roster.Length + "/" + v.Capacity + "   ·   c." + HubWindow.Number(v.Prize);
        string mode = v.Unarmed ? Loc.Tr("Unarmed") : Loc.Tr("Melee");
        string draw = v.Draw switch
        {
            "manual" => Loc.Tr("Manual"),
            "seeded" => Loc.Tr("Seeded"),
            _ => Loc.Tr("Random"),
        };
        b.Text["Rules"] = mode + "  ·  " + v.Seconds + " s  ·  " + draw + "  ·  " + (v.BestOfThree ? "BO3" : "BO1")
            + (v.ClanLimit > 0 ? "   ·   " + Loc.Tr("Clan") + " ≤ " + v.ClanLimit : "")
            + (v.Start > 0 ? "   ·   " + Time(v.Deadline) + " → " + Time(v.Start) + " UTC" : "");
        b.Text["Match"] = v.Left.Length == 0
            ? Loc.Tr("Offer to spar") + "  ·  " + Loc.Tr("Ranked 1v1") + "  ·  NPC I / II / III"
            : MyGuiColours.Literal(v.Left + "    " + v.LeftHp + "   ×   " + v.RightHp + "    " + v.Right + "     " + v.Remaining + " s");
    }

    /// <summary>
    /// Convert a UTC timestamp to a compact month, day and time.
    /// </summary>
    static string Time(long seconds) => seconds == 0 ? "—" : DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("MM-dd HH:mm");

    /// <summary>
    /// Resolve roster numbers for the live bracket and upcoming matches.
    /// </summary>
    string[] Lines(ArenaView view) => _tab switch
    {
        1 => Roster(view),
        2 => [.. view.Results.Reverse()],
        3 => view.Standings,
        4 => view.Champions,
        5 => view.Queue,
        _ when view.Pairs.Length == 0 => view.Phase == "open" ? Roster(view) : [.. view.Results.Reverse()],
        _ => [.. Enumerable.Range(0, view.Pairs.Length / 2).Select(i => Match(view, i * 2))],
    };

    /// <summary>
    /// The displayed numbers also identify fighters in referee commands.
    /// </summary>
    static string[] Roster(ArenaView view) => [.. view.Roster.Select((name, i) => "#" + (i + 1) + "    " + name)];

    /// <summary>
    /// Current pair first, showing ready checks and any final score.
    /// </summary>
    static string Match(ArenaView view, int index)
    {
        string left = Fighter(view, index);
        string right = Fighter(view, index + 1);
        string score = index == 0 && view.LeftWins + view.RightWins > 0 ? "   " + view.LeftWins + " – " + view.RightWins : "";

        return "R" + view.Round + "     " + left + "    ×    " + right + score;
    }

    /// <summary>
    /// Resolve a bracket entry including the empty side of a bye.
    /// </summary>
    static string Fighter(ArenaView view, int index)
    {
        int n = view.Pairs[index];
        if (n < 1 || n > view.Roster.Length) return "—";

        string ready = index < 2 && (view.Ready & 1 << index) != 0 ? " ✓" : "";
        return "#" + n + " " + view.Roster[n - 1] + ready;
    }

    /// <summary>
    /// Keep the administrative command field and all referee controls off ordinary player screens.
    /// </summary>
    void Commands(UiBindings b, ArenaView view)
    {
        bool casual = view.Phase is "closed" or "open";
        bool registration = view.Phase == "open" && view.Roster.Length < view.Capacity;
        if (view.Deadline > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= view.Deadline) registration = false;

        Button(b, "join", Loc.Tr("Join"), registration);
        Button(b, "ready", Loc.Tr("Ready"), view.Phase == "running");
        Button(b, "leave", Loc.Tr("Leave"));
        Button(b, "queue", Loc.Tr("Ranked 1v1"), casual);
        Button(b, "spar", Loc.Tr("Offer to spar"), casual && view.Left.Length == 0);
        HouseButtons(b, casual && view.Left.Length == 0);

        bool admin = player.Session.MayCheat;
        Button(b, "create", Loc.Tr("Create") + " 64", admin && view.Phase == "closed");
        Button(b, "start", Loc.Tr("Start"), admin && view.Phase == "open");
        Button(b, "pause", Loc.Tr("Pause"), admin && view.Phase == "running");
        Button(b, "resume", Loc.Tr("Resume"), admin && view.Phase == "paused");
        Button(b, "replay", Loc.Tr("Replay"), admin && !casual);
        Button(b, "cancel", Loc.Tr("Cancel"), admin && view.Phase != "closed");
        Button(b, "Submit", Loc.Tr("Apply"), admin);
        if (!admin) b.Hidden.Add("ArenaCommand");
        else b.Text["Syntax"] = "create 64 5000 Hub Open   ·   rules 180 0 melee 3   ·   npc 2 4   ·   draw seeded   ·   dq 2 AFK";
    }

    /// <summary>
    /// Show the shared cooldown and replace each collected purse with a check mark.
    /// </summary>
    void HouseButtons(UiBindings b, bool available)
    {
        var projects = player.Viewer.Projects!;
        for (int i = 1; i <= 3; i++)
        {
            string prize = (projects.HouseWins & 1 << i) == 0 ? " · c." + ArenaDirector.HousePrize(i) : " ✓";
            if (projects.HouseWait > 0) prize = " · " + projects.HouseWait + " s";
            Button(b, i.ToString(), "NPC " + i + prize, available);
        }
    }

    /// <summary>
    /// Only visible controls can be activated.
    /// </summary>
    static void Button(UiBindings b, string key, string label, bool show = true)
    {
        b.Text[key] = label;
        if (show) FrontendScreens.Enable(b, key);
        else b.Hidden.Add(key);
    }
}
