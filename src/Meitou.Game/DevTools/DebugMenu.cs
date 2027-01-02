using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Game.DevTools.Agents;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Ui;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Progression;
using EngineKey = Meitou.Game.Host.Input.Key;

using Meitou.Game.Host;

namespace Meitou.Game.DevTools;

/// <summary>
/// The debug menu (F10; Ctrl+F10 on Metal, where F10 is the settings panel; docs/game/ui-input.md "Debug menu"): cheats sent to the world as
/// <see cref="DebugCommand"/>s. It opens only with a game loaded to the world (<see cref="DebugMenuAvailable"/>). The menu opens on its
/// categories (<see cref="DebugCategories"/>: Characters, Items and Spawn (windows of their own), Squad / Faction, World / Spawn, Combat, Cheats, then
/// Mods for code mods' rows ([modding](docs/modding.md)), Tools and Overlays, <see cref="DebugTools"/>); Enter or Right opens one as a sub-view,
/// whose rows are walked by Up and Down, typed into, applied by Enter, and left by Esc. A category whose switches are on shows how many in green
/// ("Cheats   1 active"). Values sit in one column: typed fields, and on / off for switches. Teleport and spawn use the camera's target (the
/// middle of the screen); damage and heal the inspected character, else the selected characters. Heal keeps lost limbs; Heal fully gives them back.
/// Characters closes the menu and opens a window of its own (<see cref="DebugCharactersWindow"/>), whose characters are picked in its list, not
/// from the selection; Items opens the Items window (<see cref="DebugItemsWindow"/>), Spawn the Spawn window (<see cref="DebugSpawnWindow"/>).
/// Recruit takes the inspected character (a click on another faction's character shows it in the HUD and keeps the squad's selection), else the
/// first selected: it adds it to the player's faction and active squad when the active squad has room, then
/// opens the character editor on it. The Cheats category holds the one-time actions (Heal, Heal fully, Set hunger, Clear bounties, Give item) and the
/// eight debug switches (Gigachad mode, Auto heal, Move instantly, One-punch man mode, No stumbling, 1s build, Free building, 1s craft; they apply
/// to player characters, the hits they land or take, player-issued moves, their build and craft work, or their sites' materials) and Guard
/// (<see cref="DebugGuard"/>: kills hostiles within 30 m of the lead and heals the player's characters; it switches itself off when a game loads).
/// "Teleport on map" is a switch too: while on, a click on the open map sends the selected characters there. Clear bounties clears the selected
/// characters' (else every player character's), all or one faction's.
/// </summary>
sealed class DebugMenu(GameHost host)
{
    /// <summary>
    /// The cheat rows, by their number (the index into DebugFields and DebugLabels).
    /// </summary>
    internal enum DebugRow
    {
        /// <summary>
        /// Teleports the selected characters to the camera's target.
        /// </summary>
        Teleport,

        /// <summary>
        /// Spawns the typed character record at the camera's target.
        /// </summary>
        SpawnNpc,

        /// <summary>
        /// Gives the typed item (name, quantity and quality) to the first selected character.
        /// </summary>
        GiveItem,

        /// <summary>
        /// Adds or takes the typed amount of money.
        /// </summary>
        Money,

        /// <summary>
        /// Heals the targets, lost limbs kept.
        /// </summary>
        Heal,

        /// <summary>
        /// Heals the targets and gives their limbs back.
        /// </summary>
        HealFully,

        /// <summary>
        /// Cuts the targets for the typed damage, on the picked part or at random.
        /// </summary>
        Damage,

        /// <summary>
        /// Makes every blow land on the picked part, or as usual.
        /// </summary>
        ForceHits,

        /// <summary>
        /// Sets the damage multiplier, 0 to 100.
        /// </summary>
        DamageMultiplier,

        /// <summary>
        /// Finishes every research.
        /// </summary>
        UnlockResearch,

        /// <summary>
        /// Clears the selected characters' (else every player character's) bounties, all or one faction's.
        /// </summary>
        ClearBounties,

        /// <summary>
        /// Switches "Gigachad mode (stats 1000)" for every player character.
        /// </summary>
        StatsTo1000,

        /// <summary>
        /// Switches "Auto heal" for every player character.
        /// </summary>
        AutoHeal,

        /// <summary>
        /// Switches "Move instantly": a right click teleports the selected characters instead of walking them.
        /// </summary>
        InstantMove,

        /// <summary>
        /// Switches "One-punch man mode": every hit landed by a player character kills.
        /// </summary>
        OnePunch,

        /// <summary>
        /// Switches "No stumbling": a hit no longer staggers a player character.
        /// </summary>
        NoStumble,

        /// <summary>
        /// Switches the guard (kills hostiles near the lead and heals the player's characters).
        /// </summary>
        Guard,

        /// <summary>
        /// The explosion level, 1 to 5.
        /// </summary>
        ExplodeLevel,

        /// <summary>
        /// An explosion at the camera's target.
        /// </summary>
        Explode,

        /// <summary>
        /// Switches explode on click.
        /// </summary>
        ExplodeClick,

        /// <summary>
        /// Recruits the first target into the player's faction and active squad, then opens the character editor on it.
        /// </summary>
        Recruit,

        /// <summary>
        /// Sets the targets' hunger to the typed HUD value.
        /// </summary>
        SetHunger,

        /// <summary>
        /// Removes the picked limb (or every limb) on the targets.
        /// </summary>
        RemoveLimb,

        /// <summary>
        /// Resuscitates dead targets back to life and restores their squad and unique state.
        /// </summary>
        Resuscitate,

        /// <summary>
        /// Switches "1s build": a player character's build work finishes a site in a second.
        /// </summary>
        FastBuild,

        /// <summary>
        /// Switches "1s craft": a player character's work at a crafting bench makes an item in a second.
        /// </summary>
        FastCraft,

        /// <summary>
        /// Discovers every town on the map.
        /// </summary>
        DiscoverTowns,

        /// <summary>
        /// Switches "Free building": the faction's sites need no materials.
        /// </summary>
        FreeBuild,

        /// <summary>
        /// Removes eligible corpses and severed limbs on the ground.
        /// </summary>
        ClearCorpses,

        /// <summary>
        /// Switches "Hide player name": hides this admin seat's player name from overhead nametags and co-selector labels, and its clan's name
        /// tags from other players.
        /// </summary>
        HideName,

        /// <summary>
        /// Switches "Control NPCs": allows this admin seat to select and issue orders to non-player characters, including hostile NPCs.
        /// </summary>
        ControlNpcs,

        /// <summary>
        /// Includes dead player characters in the next clear.
        /// </summary>
        IncludePlayerCorpses,

        /// <summary>
        /// Forces the world's weather to the picked WEATHER record, or returns to the region schedule.
        /// </summary>
        Weather,

        /// <summary>
        /// Removes dropped loose items on the ground globally or within a radius around the camera target.
        /// </summary>
        ClearItems,

        /// <summary>
        /// Switches AoE heal on click: left-clicking the ground heals every living character within a radius and shows a local wave.
        /// </summary>
        HealAreaClick,
    }

    /// <summary>
    /// The cheat rows' labels, in the order of <see cref="DebugRow"/>.
    /// </summary>
    internal static readonly string[] DebugLabels =
    [
        "Teleport selected here", "Spawn NPC (hostile)", "Give item (name x5 q80)", "Money (+/- cats)", "Heal", "Heal fully (restore limbs)",
        "Damage (cut)", "Force hits to", "Damage multiplier", "Unlock all research", "Clear bounties", "Gigachad mode (stats 1000)", "Auto heal",
            "Move instantly", "One-punch man mode", "No stumbling", "Guard (kill + heal in radius)", "Explosion level", "Explode at target",
            "Explode on click", "Recruit", "Set hunger (1-300)", "Remove limb", "Resuscitate", "1s build", "1s craft", "Discover all towns",
            "Free building", "Clear corpses & limbs", "Hide player name", "Control NPCs", "    Include player corpses", "Weather",
            "Clear dropped items (radius m)", "Heal area on click",
    ];

    /// <summary>
    /// A category of the menu: its title and its rows (a cheat's number, a mod row's, or <see cref="GameMods.DebugRowCount"/> + a tool's index).
    /// <paramref name="Open"/>: it has no rows; opening it closes the menu and runs this (a window of its own).
    /// </summary>
    readonly record struct DebugCategory(string Title, int[] Rows, Action? Open = null);

    /// <summary>
    /// The menu's categories, in the order shown: the Characters window, the cheats by purpose, then the code mods' rows (skipped when no mod added
    /// one), then the tools. On a server's client only the cheats the server runs, plus server-admin tools (<see cref="DebugTool.ServerAdmin"/>) once
    /// the connection may cheat.
    /// </summary>
    DebugCategory[] DebugCategories()
    {
        var worldRows = new List<int>
        {
            (int)DebugRow.Teleport, (int)DebugRow.SpawnNpc, (int)DebugRow.DiscoverTowns,
            (int)DebugRow.ClearCorpses, (int)DebugRow.IncludePlayerCorpses, (int)DebugRow.ClearItems, (int)DebugRow.Weather,
        };

        var tools = new List<int>();
        var overlays = new List<int>();
        if (!OnServer)
        {
            for (int t = 0; t < DebugTools.Length; t++)
            {
                if (DebugTools[t].LoggedInOnly || DebugTools[t].Offered?.Invoke() == false) continue;

                int row = host.Modding.DebugRowCount + t;
                switch (DebugTools[t].Section)
                {
                    case "Christmas": break;
                    case "World": worldRows.Add(row); break;
                    case "Overlays": overlays.Add(row); break;
                    default: tools.Add(row); break;
                }
            }
        }

        var categories = new List<DebugCategory>
        {
            new("Characters", [], Open: OpenCharactersWindow),
            new("Items", [], Open: OpenItemsWindow),
            new("Spawn", [], Open: OpenSpawnWindow),
            new("Research", [], Open: OpenResearchWindow),
            new("Relations", [], Open: OpenRelationsWindow),
            new("Squad / Faction", [(int)DebugRow.Recruit, (int)DebugRow.Money]),
            new("World / Spawn", [.. worldRows]),
            new("Combat", [(int)DebugRow.Damage, (int)DebugRow.RemoveLimb, (int)DebugRow.ForceHits, (int)DebugRow.DamageMultiplier,
                (int)DebugRow.ExplodeLevel, (int)DebugRow.Explode, (int)DebugRow.ExplodeClick]),
            new("Cheats", [(int)DebugRow.StatsTo1000, (int)DebugRow.OnePunch, (int)DebugRow.AutoHeal, (int)DebugRow.Heal,
                (int)DebugRow.HealFully, (int)DebugRow.HealAreaClick, (int)DebugRow.Resuscitate, (int)DebugRow.SetHunger, (int)DebugRow.Guard,
                (int)DebugRow.InstantMove, (int)DebugRow.NoStumble, (int)DebugRow.FastBuild, (int)DebugRow.FreeBuild, (int)DebugRow.FastCraft,
                (int)DebugRow.HideName, (int)DebugRow.ControlNpcs, (int)DebugRow.GiveItem, (int)DebugRow.ClearBounties]),
        };
        if (host.Session.MayCheat && (host.Session.ChristmasParts & ChristmasState.Sleigh) != 0)
        {
            var rows = Enumerable.Range(0, DebugTools.Length)
                .Where(i => DebugTools[i].Section == "Christmas")
                .Select(i => host.Modding.DebugRowCount + i);
            categories.Add(new(Loc.Tr("Christmas"), [.. rows]));
        }

        if (OnServer) return ServerCategories(categories);

        if (host.Modding.DebugRowCount > DebugLabels.Length)
            categories.Add(new("Mods", [.. Enumerable.Range(DebugLabels.Length, host.Modding.DebugRowCount - DebugLabels.Length)]));
        if (tools.Count > 0) categories.Add(new("Tools", [.. tools]));
        if (overlays.Count > 0) categories.Add(new("Overlays", [.. overlays]));
        return [.. categories];
    }

    /// <summary>
    /// Filters <paramref name="categories"/> for a server replica client (omitting local-world rows) and appends the Tools category with
    /// <see cref="DebugTool.ServerAdmin"/> tools once the admin session may cheat.
    /// </summary>
    DebugCategory[] ServerCategories(List<DebugCategory> categories)
    {
        var server = categories
            .Select(c => c with { Rows = [.. c.Rows.Where(r => !NeedsLocalWorld.Contains(r))] })
            .ToList();
        if (host.Session.MayCheat)
        {
            var adminTools = new List<int>();
            for (int t = 0; t < DebugTools.Length; t++)
            {
                if (OffersServerTool(DebugTools[t])) adminTools.Add(host.Modding.DebugRowCount + t);
            }

            if (adminTools.Count > 0) server.Add(new("Tools", [.. adminTools]));
        }

        return [.. server];
    }

    /// <summary>
    /// Whether a server admin's menu offers <paramref name="tool"/>: a <see cref="DebugTool.ServerAdmin"/> one, a
    /// <see cref="DebugTool.LoggedInOnly"/> one not to the host's connection.
    /// </summary>
    bool OffersServerTool(DebugTool tool) =>
        tool.ServerAdmin && tool.Offered?.Invoke() != false && (!tool.LoggedInOnly || host.Replica is { IsHost: false });

    /// <summary>
    /// Asks the server to take the admin's flag from this connection; once it answers, F10 shows the login again, which says so.
    /// </summary>
    void LogOutAdmin()
    {
        SendAdminAction(logout: true);
    }

    /// <summary>
    /// Changes the chat name colour without affecting privileges.
    /// </summary>
    void ToggleAdminColour() => SendAdminAction(logout: false);

    /// <summary>
    /// Both actions wait for the hub to confirm their new state.
    /// </summary>
    void SendAdminAction(bool logout)
    {
        bool sent = (logout ? host.Replica?.SendAdminLogout() : host.Replica?.ToggleAdminColour()) == true;
        _debugStatus = sent ? "" : Tr("The connection to the server is down.");
    }

    /// <summary>
    /// The open category's rows, in the order shown (and walked by Up / Down); empty at the categories.
    /// </summary>
    List<int> DebugLayout()
    {
        var categories = DebugCategories();
        return _category >= 0 && _category < categories.Length ? [.. categories[_category].Rows] : [];
    }

    /// <summary>
    /// The value column's start: the label, then the key hint, each padded.
    /// </summary>
    const int DebugLabelWidth = 30, DebugKeyWidth = 10;

    /// <summary>
    /// The rows' typed text: the vanilla rows', then one per code mod row (EnsureDebugFields).
    /// </summary>
    internal readonly List<string> DebugFields = ["", "", "", "1000", "", "", "20", "", "1", "", "", ""];

    /// <summary>
    /// Give Item matches for the original text, including any quantity and quality suffix.
    /// </summary>
    string[]? _itemMatches;

    /// <summary>
    /// Current position in the Give Item matches.
    /// </summary>
    int _itemMatch;

    /// <summary>
    /// The record each typed name means, by whether a character is wanted and the text; null when none matches.
    /// </summary>
    readonly Dictionary<(bool Character, string Text), (string Id, string Name)?> _debugMatches = [];

    /// <summary>
    /// The menu is open; opening it shows the categories again (or the title scene switcher on the Meitou main menu). It only opens and shows with
    /// a game loaded to the world or on the live title screen (<see cref="DebugMenuAvailable"/>); a load between scenes closes it
    /// (<see cref="SceneTransitions.StartSceneLoad"/>), so it does not come back after one.
    /// </summary>
    internal bool DebugMenuOpen
    {
        get => _debugMenuOpen && DebugMenuAvailable;
        set
        {
            _debugMenuOpen = value && DebugMenuAvailable;
            if (!_debugMenuOpen)
            {
                _titleScenes.Reset();
                ClearItemMatches();
                return;
            }
            if (OnTitle)
            {
                _titleScenes.Open();
                return;
            }
            _category = -1;
            DebugParts = null;
            if (OnServer && host.Session.MayCheat) host.Replica?.AskHostPlayers();
        }
    }

    /// <summary>
    /// The menu can be shown: a game is loaded to the world, or the Meitou main menu's live title screen is visible (not a loading screen). On a
    /// server's client it shows the admin login (<see cref="DebugAdminLogin"/>) until the server makes the connection an admin's, then the cheats
    /// that run on the server.
    /// </summary>
    internal bool DebugMenuAvailable => !host.Transitions.Covered && (!host.Player.TitleOpen || host.TitleScreen.TitleVisible);

    /// <summary>
    /// Whether the F10 menu is currently showing the main menu's title scene switcher.
    /// </summary>
    bool OnTitle => host.Player.TitleOpen && host.TitleScreen.TitleVisible;

    /// <summary>
    /// Closes an expanded popup inside the menu (such as the title scene dropdown) on an outside click; true when one was closed.
    /// </summary>
    internal bool ClosePopup() => OnTitle && _titleScenes.CloseDropdown();

    /// <summary>
    /// The debug menu key (F10, rebindable to a key or a mouse button): opens the menu when enabled in Advanced settings, or closes it.
    /// </summary>
    internal void ToggleMenu()
    {
        if (!host.Config.DebugMenuEnabled)
        {
            DebugMenuOpen = false;
            return;
        }

        DebugMenuOpen = !DebugMenuOpen;
        DebugParts = null;
    }

    /// <summary>
    /// Whether this game plays on a server (a replica, no world of its own): the cheats go to the server as an admin's commands, and the rows that need
    /// the world in hand (<see cref="NeedsLocalWorld"/>) are not offered.
    /// </summary>
    bool OnServer => host.Replica is not null;

    /// <summary>
    /// The cheat rows that need what only a world in hand has (Force hits: the first target's body parts), left out on a server's client.
    /// </summary>
    static readonly HashSet<int> NeedsLocalWorld = [(int)DebugRow.ForceHits];

    /// <summary>
    /// The admin login shown instead of the menu on a server's client that is not an admin.
    /// </summary>
    readonly DebugAdminLogin _login = new(host);

    /// <summary>
    /// The main menu's F10 title scene switcher.
    /// </summary>
    readonly TitleSceneMenu _titleScenes = new(host);

    /// <summary>
    /// The open flag behind <see cref="DebugMenuOpen"/>.
    /// </summary>
    bool _debugMenuOpen;

    /// <summary>
    /// The open category, or -1 at the categories.
    /// </summary>
    int _category = -1;

    /// <summary>
    /// The highlighted category at the categories.
    /// </summary>
    int _categoryCursor;

    /// <summary>
    /// The highlighted row of the open category.
    /// </summary>
    int _debugRow;

    /// <summary>
    /// One-use opt-in for the current visit to World.
    /// </summary>
    bool _includePlayerCorpses;

    /// <summary>
    /// The status line: the last action's result.
    /// </summary>
    string _debugStatus = "";

    /// <summary>
    /// The highlighted row (the photo and agent tools read it).
    /// </summary>
    internal int RowIndex => _debugRow;

    /// <summary>
    /// The menu is at the categories (no category is open, or the open one is gone).
    /// </summary>
    internal bool DebugAtCategories => _category < 0 || _category >= DebugCategories().Length;

    /// <summary>
    /// The open category's title, or the highlighted one at the categories (the agent tools read it).
    /// </summary>
    internal string DebugCategoryTitle
    {
        get
        {
            if (OnTitle) return _titleScenes.CurrentLabel;
            var categories = DebugCategories();
            if (categories.Length == 0) return "";
            int at = _category >= 0 && _category < categories.Length ? _category : Math.Clamp(_categoryCursor, 0, categories.Length - 1);
            return categories[at].Title;
        }
    }

    /// <summary>
    /// The status line (the photo and agent tools read it).
    /// </summary>
    internal string DebugStatus => OnTitle ? _titleScenes.Status : _login.Shown ? _login.Status : _debugStatus;

    /// <summary>
    /// Whether the menu shows the admin login (a server's client that is not an admin) instead of the cheats.
    /// </summary>
    internal bool AdminLoginShown => _login.Shown;

    /// <summary>
    /// The open row's sub-list (Enter or Right opens it, Esc or Left closes it). Damage and Force hits: "Random" or "Off", then the first target's
    /// parts as (template id, name); Clear bounties: "All factions", then each faction with a bounty as (faction index, name and total); Weather:
    /// "Auto (region schedule)", then the current region's season weathers and every other WEATHER record as (string id, name).
    /// </summary>
    internal (string? Id, string Name)[]? DebugParts;

    /// <summary>
    /// The highlighted line of the open sub-list.
    /// </summary>
    int _debugPart;

    /// <summary>
    /// The frame statistics (F11), an overlay the menu's tool rows switch, also on its own key.
    /// </summary>
    internal bool StatsVisible;

    /// <summary>
    /// Shows or hides the frame statistics; the foliage's triangles are read from its GPU cull while they are shown by a loop that lists them.
    /// </summary>
    internal void ToggleStats()
    {
        StatsVisible = !StatsVisible;
        FoliageGpuCull.CountTriangles = StatsVisible && DrawsCharacterOverlays;
    }

    /// <summary>
    /// The fps counter (Shift+F9), an overlay the menu's tool rows switch, also on its own key; shown from the start in a play bench run
    /// (<c>--play-bench</c>, also the launcher's <c>--benchmark</c>).
    /// </summary>
    internal bool FpsVisible = host.GameOptions.PlayBench is not null;

    /// <summary>
    /// The frame profiler (F12) the Profiler and VRAM pie rows switch; null without one.
    /// </summary>
    internal FrameProfiler? Profiler;

    /// <summary>
    /// Whether the game loop draws the overlays over the characters and counts the foliage's triangles for its statistics: the Vulkan one does, the
    /// Metal one does not yet, so its menu leaves the overlays' rows out (#3473).
    /// </summary>
    internal bool DrawsCharacterOverlays;

    /// <summary>
    /// A tool row: its section, label, key hint ("" for none), its state for the value column ("on", "off", a mode, "" for none) and what Enter does.
    /// </summary>
    internal readonly record struct DebugTool(string Section, string Label, string Key, Func<string> State, Action Switch)
    {
        /// <summary>
        /// A plain on / off row: Left turns it off, Right on (Enter and Space flip it); other rows flip or cycle on every one of the four keys.
        /// </summary>
        public bool IsSwitch { get; init; }

        /// <summary>
        /// A stepped row (the time of day): Left steps back, Right, Enter and Space forward; its state is a value, not on / off.
        /// </summary>
        public Action<int>? Step { get; init; }

        /// <summary>
        /// Whether a server admin may use this tool on a replica client.
        /// </summary>
        public bool ServerAdmin { get; init; }

        /// <summary>
        /// Whether the tool is offered only on a replica client that logged in with the admin password: never in a game of its own world, nor to the
        /// host's connection, which is an admin's without a login.
        /// </summary>
        public bool LoggedInOnly { get; init; }

        /// <summary>
        /// Whether the row is offered now; null: always. A game loop without what the row drives leaves it out.
        /// </summary>
        public Func<bool>? Offered { get; init; }
    }

    /// <summary>
    /// "on" or "off".
    /// </summary>
    static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>
    /// A switch's new state from a typed field ("on", "1", "true" / "off", "0", "false"), or the opposite of <paramref name="current"/> when the
    /// field says neither.
    /// </summary>
    static bool Toggled(string field, bool current) => field.Trim().ToLowerInvariant() switch
    {
        "on" or "1" or "true" => true,
        "off" or "0" or "false" => false,
        _ => !current,
    };

    /// <summary>
    /// Left and Right cycle between the original town and the five completed tiers.
    /// </summary>
    void StepHub(int delta)
    {
        if (!host.Session.MayCheat || host.Player.Viewer.Projects is not { AdminHubTier: true } view) return;

        int next = (view.Tier + delta + 6) % 6;
        host.Session.Enqueue(new DebugHubTier(view.Tier, next) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Closes F10 and opens the admin title picker to grant or revoke any progression badge.
    /// </summary>
    void OpenAdminTitles()
    {
        if (!host.Session.MayCheat || host.Player.Viewer.Projects is not { Titles: true }) return;

        DebugMenuOpen = false;
        host.Replica?.AskHostPlayers();
        Multiplayer.AdminTitleMenu.Open(host.Player, host.Replica);
    }

    /// <summary>
    /// Admin-only seasonal vehicle management. The world independently validates the pilot and calendar.
    /// </summary>
    void SetSleigh(bool spawn)
    {
        if (!host.Session.MayCheat || (host.Session.ChristmasParts & ChristmasState.Sleigh) == 0) return;

        var rider = host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Selected && c.IsPlayer && !c.Animal && !c.Down && c.CarriedBy.IsNone);
        if (spawn && rider is null)
        {
            DebugFail(Loc.Tr("Select a conscious player character first."));
            return;
        }

        if (spawn) host.Player.Follow = rider!.Id;
        host.Session.Enqueue(new DebugChristmas("ride", spawn, rider?.Id) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// The tool rows below the cheats: each opens a tool or switches an overlay; a new tool adds its row here (tools first, then the Overlays
    /// section).
    /// </summary>
    internal DebugTool[] DebugTools => _debugTools ??=
    [
        new("Christmas", Loc.Tr("Spawn sleigh"), "", () => "", () => SetSleigh(true)),
        new("Christmas", Loc.Tr("Despawn sleigh"), "", () => "", () => SetSleigh(false)),
        new("World", "Time of day (Left/Right: -/+ 1 h)", "", DebugTimeText, () => { })
        { Step = DebugStepTime, Offered = () => DebugTimeSlider is not null },
        new("Tools", "Pick & collision inspector...", "", () => "", () => { DebugMenuOpen = false; InspectorMenuOpen = true; }),
        new("Tools", "Level editor...", "Shift+F12", () => "", host.LevelEditorHost.OpenLevelEditor) { ServerAdmin = true },
        new("Tools", "Action log (log_actions.txt)", "", () => host.ActionLogs.Scope.ToString().ToLowerInvariant(), host.ActionLogs.Cycle),
        new("Tools", "Teleport on map...", "", () => OnOff(host.Player.WorldMap.MapPickSticky), ToggleMapTeleport) { IsSwitch = true },
        new("Tools", "Rebuild navmesh zone", "", () => "", RebuildNavZone),
        new("Tools", Loc.Tr("Arena"), "/arena", () => "", () =>
        {
            DebugMenuOpen = false;
            host.Player.ArenaWindow.Open();
        }) { ServerAdmin = true, Offered = () => host.Session.MayCheat && host.Player.Viewer.Projects?.Arena != null },
        new("Tools", "/hub " + Loc.Tr("Tier"), "0-5", () => host.Player.Viewer.Projects?.Tier.ToString() ?? "", () => StepHub(1))
            { ServerAdmin = true, Offered = () => host.Session.MayCheat && host.Player.Viewer.Projects?.AdminHubTier == true, Step = StepHub },
        new("Tools", "/titles...", "", () => "", OpenAdminTitles)
            { ServerAdmin = true, Offered = () => host.Session.MayCheat && host.Player.Viewer.Projects?.Titles == true },
        new("Tools", "Log out of admin", "", () => "", LogOutAdmin) { ServerAdmin = true, LoggedInOnly = true },
        new("Tools", "Blue admin name in chat", "", () => OnOff(host.Replica?.BlueAdminName == true), ToggleAdminColour)
            { ServerAdmin = true, LoggedInOnly = true, IsSwitch = true },
        new("Overlays", "Navmesh view", "Shift+F11", () => host.DebugOverlays.NavViewMode.ToString().ToLowerInvariant(),
            host.DebugOverlays.ToggleNavOverlay),
        new("Overlays", "Frame statistics", "F11", () => OnOff(StatsVisible),
            ToggleStats) { IsSwitch = true },
        new("Overlays", "  Character boxes", "", () => OnOff(host.DebugOverlays.CharacterBoxes),
            () => host.DebugOverlays.CharacterBoxes = !host.DebugOverlays.CharacterBoxes)
        { IsSwitch = true, Offered = () => DrawsCharacterOverlays },
        new("Overlays", "  Walk paths", "", () => OnOff(host.DebugOverlays.WalkPaths),
            () => host.DebugOverlays.WalkPaths = !host.DebugOverlays.WalkPaths)
        { IsSwitch = true, Offered = () => DrawsCharacterOverlays },
        new("Overlays", "Group route checks", "", () => OnOff(host.DebugOverlays.RouteChecks),
            () => host.DebugOverlays.RouteChecks = !host.DebugOverlays.RouteChecks)
        { IsSwitch = true, Offered = () => DrawsCharacterOverlays && host.LocalWorld is not null },
        new("Overlays", "Fps counter", "Shift+F9", () => OnOff(FpsVisible), () => FpsVisible = !FpsVisible) { IsSwitch = true },
        new("Overlays", "VRAM pie", "Ctrl+F12", () => OnOff(Profiler?.ShowVram == true),
            () => { if (Profiler is not null) Profiler.ShowVram = !Profiler.ShowVram; })
        { IsSwitch = true, Offered = () => Profiler?.HasVram == true },
        new("Overlays", "Profiler", "F12", () => (Profiler?.Showing ?? FrameProfiler.Mode.Off).ToString().ToLowerInvariant(),
            () => { if (Profiler is not null) Profiler.Showing = (FrameProfiler.Mode)(((int)Profiler.Showing + 1) % 3); }),
    ];

    /// <summary>
    /// The tool rows, made on first use.
    /// </summary>
    DebugTool[]? _debugTools;

    /// <summary>
    /// The whole hour the time row last stepped to (-1: none), so Left keeps going back while the clock runs on past it.
    /// </summary>
    int _debugLastHour = -1;

    /// <summary>
    /// The settings window's "Time of day" slider (the same setter as its Advanced page), null where the loop has none.
    /// </summary>
    Slider? DebugTimeSlider => host.AgentChannel.SettingsPanel?.Sliders.FirstOrDefault(s => s.Label == "Time of day");

    /// <summary>
    /// The time row's value text.
    /// </summary>
    string DebugTimeText() => DebugTimeSlider is { } s ? s.Display : "n/a";

    /// <summary>
    /// Moves the time of day to the next whole hour (<paramref name="hours"/> 1) or back (-1): to the start of the current hour, or to the hour
    /// before when the time is within 5 game minutes past the hour or still in the hour this row last stepped to (a running clock moves on from it).
    /// </summary>
    void DebugStepTime(int hours)
    {
        if (DebugTimeSlider is not { } s) return;

        float h = s.Get();
        int whole;
        if (hours > 0)
        {
            whole = (int)MathF.Floor(h + 1e-3f) + hours;
        }
        else
        {
            whole = (int)MathF.Floor(h);
            if (h - whole < 5 / 60f || whole == _debugLastHour) whole += hours;
        }

        whole = (whole % 24 + 24) % 24;
        _debugLastHour = whole;
        s.Set(whole);
    }

    /// <summary>
    /// The "Teleport on map" switch, level-triggered: on, every left click on the open Map tab sends the selected characters (else the lead) to the
    /// clicked spot, and the camera there, until it is switched off (the menu row, or the console's <c>tpmap</c>) or another world is shown (a save
    /// or a new game loaded, a server joined or left: <see cref="PlayerInterface.Reset"/>). The state is the interface's
    /// (<see cref="WorldMap.MapPickSticky"/>); the map shows a hint with the last result while it is on. Switching it on is a cheat: a server's client
    /// that is not an admin is refused, as <see cref="DebugApply"/> refuses it (<see cref="DebugFailed"/>); switching it off always works. Returns the
    /// status line.
    /// </summary>
    internal string SetMapTeleport(bool on)
    {
        DebugFailed = false;
        if (on && !host.Session.MayCheat) return NotAdmin();

        if (on) host.Player.WorldMap.ArmMapPick(TeleportToMapPoint);
        else host.Player.WorldMap.DisarmMapPick();
        _mapTeleportNote = "";
        _debugStatus = on ? "map teleport on: close this menu, open the map, click a spot" : "map teleport off";
        return _debugStatus;
    }

    /// <summary>
    /// Flips the "Teleport on map" switch.
    /// </summary>
    void ToggleMapTeleport() => SetMapTeleport(!host.Player.WorldMap.MapPickSticky);

    /// <summary>
    /// The result of the last map click, shown in the map's hint.
    /// </summary>
    string _mapTeleportNote = "";

    /// <summary>
    /// Teleports the selected characters (else the lead) to the map point <paramref name="at"/> and centres the camera there, the result noted for
    /// the map's hint. A connection that may not cheat (<see cref="DebugApply"/>'s rule: an admin who logged out with the switch on) has the switch
    /// switched off instead; then, and when there is nobody to send, nothing is sent and nothing reported.
    /// </summary>
    void TeleportToMapPoint(Vector3 at)
    {
        if (!host.Session.MayCheat)
        {
            host.Player.WorldMap.DisarmMapPick();
            return;
        }

        bool sent = host.Player.AgentOrders.ControlOrderers().Count > 0 ? TeleportSelected(at) : TeleportLead(at);
        if (sent) CentreCameraOn(at.X, at.Z);
    }

    /// <summary>
    /// A map click with characters selected: <see cref="DebugApply"/>'s Teleport row to <paramref name="at"/>, the result noted for the map's hint;
    /// whether it was sent.
    /// </summary>
    bool TeleportSelected(Vector3 at)
    {
        _debugStatus = _mapTeleportNote = DebugApplyNow(DebugRow.Teleport, "", at: at);
        if (!DebugFailed) return true;

        Note("Teleport on map: " + _mapTeleportNote);
        return false;
    }

    /// <summary>
    /// A map click with nothing selected (a click in the world deselects): the lead, the first player character, to <paramref name="at"/>, the
    /// result noted for the map's hint; whether there was one to send.
    /// </summary>
    bool TeleportLead(Vector3 at)
    {
        if (host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.IsPlayer) is not { } lead) return false;

        host.Session.Enqueue(new DebugTeleport([lead.Id], at) { Tick = host.Session.CommandTick });
        _debugStatus = _mapTeleportNote = $"teleported 1 to {at.X:0}, {at.Z:0} (nothing selected: the lead, {lead.Name})";
        Note("Teleport on map: " + _mapTeleportNote);
        return true;
    }

    /// <summary>
    /// Puts <paramref name="text"/> in the message log of the world in hand, or on screen on a server's client.
    /// </summary>
    void Note(string text)
    {
        if (host.LocalWorld is { } world) world.Post(text);
        else host.Player.Notice(text, false);
    }

    /// <summary>
    /// Puts the camera's target on world X Z, keeping its angle and distance (the characters just teleported there; a followed one is followed on).
    /// </summary>
    internal void CentreCameraOn(float x, float z)
    {
        var view = host.Session.Camera.Current;
        host.Session.Camera.Place(new Vector2(x, z), view.Yaw, view.Pitch, view.Distance);
    }

    // ---- Navmesh zone rebuild ----

    /// <summary>
    /// The "Rebuild navmesh zone" row: builds the navmesh zone under the camera's target again from scratch, not from its cache file
    /// (<see cref="Simulation.Navigation.NavSystem.RebuildZoneFresh"/>); the status line says when it is live, how long it took and its polygons.
    /// </summary>
    void RebuildNavZone()
    {
        if (host.Nav is not { } nav)
        {
            _debugStatus = "no navmesh loaded";
            return;
        }

        var target = host.Session.Camera.Current.Target;
        var zone = WorldLayout.ZoneOf(target.X, target.Z);
        _debugStatus = $"navmesh zone {zone.X}.{zone.Y}: rebuilding...";
        nav.RebuildZoneFresh(zone).ContinueWith(ReportNavRebuild, zone, TaskScheduler.Default);
    }

    /// <summary>
    /// Puts a zone rebuild's result on the status line (on the navmesh worker's thread; only the string is set).
    /// </summary>
    void ReportNavRebuild(Task<Simulation.Navigation.NavZoneReady> rebuild, object? state)
    {
        var zone = (ZoneCoordinate)state!;
        _debugStatus = rebuild.Status switch
        {
            TaskStatus.RanToCompletion => $"navmesh zone {zone.X}.{zone.Y} rebuilt ({rebuild.Result.Origin.ToString().ToLowerInvariant()}): "
                + $"{rebuild.Result.Milliseconds:0} ms, {rebuild.Result.Polygons} polygons",
            TaskStatus.Canceled => $"navmesh zone {zone.X}.{zone.Y} is not loaded",
            _ => $"navmesh zone {zone.X}.{zone.Y} failed to build: {rebuild.Exception?.GetBaseException().Message}",
        };
    }

    // ---- Explode on click ----

    /// <summary>
    /// The "Explode on click" switch (F10 Combat row, console <c>explode-click</c>): the epoch of the world it was switched on in and the explode flags
    /// used for each click.
    /// </summary>
    long _explodeClickWorld;

    /// <summary>
    /// The explode flags each click uses.
    /// </summary>
    string _explodeClickArgs = "";

    /// <summary>
    /// The explosion level (1 to 5, F10 "Explosion level" row) used by <c>explode</c>, the F10 row and each click unless a <c>--level</c> says
    /// otherwise; 3 is normal. A click's normal level is larger than a plain explode's (<see cref="ExplodeLevels.Values"/>).
    /// </summary>
    int _explodeLevel = ExplodeLevels.Normal;

    /// <summary>
    /// Explode on click is on in the running world.
    /// </summary>
    internal bool ExplodeClickOn => _explodeClickWorld != 0 && _explodeClickWorld == host.Session.Epoch;

    /// <summary>
    /// <paramref name="field"/> is empty (toggle) or <c>[on|off] [&lt;level 1-5&gt;] [--level &lt;1-5|name&gt;] [--radius &lt;m&gt;] [--force
    /// &lt;n&gt;] [--damage &lt;n&gt;] [--squad]</c>. While on, a left click on the ground blows it up (<see cref="DebugExplodeApply"/>) and the
    /// click is consumed; the switch is the world's, so it is off after another game loads.
    /// </summary>
    string SetExplodeClick(string field)
    {
        const string usage = "usage: explode-click [on|off] [<level 1-5>] [--level <1-5|name>] [--radius <m>] [--force <n>] [--damage <n>] [--squad]";
        bool? on = null;
        var kept = new List<string>();
        var words = field.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            float value;
            string w = words[i].ToLowerInvariant();
            if (w is "on" or "1" or "true") on = true;
            else if (w is "off" or "0" or "false") on = false;
            else if (w == "--squad") kept.Add("--squad");
            else if (ExplodeLevels.TryParse(w, out int level)
                && (w.Length > 1 || i == 0 || words[i - 1].ToLowerInvariant() is not ("--radius" or "--force" or "--damage")))
            {
                kept.Add("--level");
                kept.Add(level.ToString(CultureInfo.InvariantCulture));
            }
            else if (w is "--level" or "--preset" && i + 1 < words.Length && ExplodeLevels.TryParse(words[i + 1], out level))
            {
                kept.Add("--level");
                kept.Add(level.ToString(CultureInfo.InvariantCulture));
                i++;
            }
            else if (w is "--radius" or "--force" or "--damage" && i + 1 < words.Length
                && float.TryParse(words[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && value >= (w == "--radius" ? 0.01f : 0) && value <= (w == "--radius" ? 500 : w == "--force" ? 1000 : 10000))
            { kept.Add(w); kept.Add(words[++i]); }
            else return DebugFail(usage);
        }
        bool turnOn = on ?? (kept.Count > 0 || !ExplodeClickOn);
        if (turnOn)
        {
            _healClickWorld = 0;
            _explodeClickWorld = host.Session.Epoch;
            if (kept.Count > 0 || !ExplodeClickOn) _explodeClickArgs = string.Join(' ', kept);
            host.Player.Picking.WorldClick = ExplodeClickPress;
            return $"explode-click on{(_explodeClickArgs.Length > 0 ? " (" + _explodeClickArgs + ")" : "")}: a left click on the ground explodes it "
                + $"(game unpaused only); explode-click off ends it";
        }
        _explodeClickWorld = 0;
        if (host.Player.Picking.WorldClick == ExplodeClickPress) host.Player.Picking.WorldClick = null;
        return "explode-click off";
    }

    /// <summary>
    /// The "Heal area on click" switch (F10 Cheats row, console <c>heal-click</c>): the epoch of the world it was switched on in.
    /// </summary>
    long _healClickWorld;

    /// <summary>
    /// Radius in metres used by each AoE heal click.
    /// </summary>
    float _healClickRadius = 40;

    /// <summary>
    /// Whether each AoE heal click also restores lost and crushed limbs.
    /// </summary>
    bool _healClickLimbs;

    /// <summary>
    /// Heal area on click is on in the running world.
    /// </summary>
    internal bool HealClickOn => _healClickWorld != 0 && _healClickWorld == host.Session.Epoch;

    /// <summary>
    /// <paramref name="field"/> is empty (toggle) or <c>[on|off] [&lt;radius m&gt;] [--radius &lt;m&gt;] [--limbs]</c>. While on, a left click on
    /// the ground heals every living character in radius and plays a client-local wave effect; the switch is the world's, so it is off after another
    /// game loads.
    /// </summary>
    string SetHealClick(string field)
    {
        const string usage = "usage: heal-click [on|off] [<radius m>] [--radius <m>] [--limbs]";
        bool? on = null;
        float? radius = null;
        bool limbs = false;
        bool sawOption = false;
        var words = field.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i].ToLowerInvariant();
            if (w is "on" or "1" or "true") on = true;
            else if (w is "off" or "0" or "false") on = false;
            else if (w == "--limbs") { limbs = true; sawOption = true; }
            else if (w == "--radius" && i + 1 < words.Length
                && float.TryParse(words[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                && float.IsFinite(parsed) && parsed is >= 0.01f and <= 2000f)
            {
                radius = parsed;
                sawOption = true;
                i++;
            }
            else if (float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float bare)
                && float.IsFinite(bare) && bare is >= 0.01f and <= 2000f)
            {
                radius = bare;
                sawOption = true;
            }
            else return DebugFail(usage);
        }

        bool turnOn = on ?? (sawOption || !HealClickOn);
        if (turnOn)
        {
            _explodeClickWorld = 0;
            _healClickWorld = host.Session.Epoch;
            if (radius is { } r) _healClickRadius = r;
            if (sawOption) _healClickLimbs = limbs;
            host.Player.Picking.WorldClick = HealClickPress;
            return string.Create(CultureInfo.InvariantCulture,
                $"heal-click on (r={_healClickRadius:0.#} m{(_healClickLimbs ? ", limbs" : "")})")
                + ": left click on the ground heals all living characters in range; heal-click off ends it";
        }

        _healClickWorld = 0;
        if (host.Player.Picking.WorldClick == HealClickPress) host.Player.Picking.WorldClick = null;
        return "heal-click off";
    }

    /// <summary>
    /// A left press on the world while AoE heal on click is on: heals all living characters within <see cref="_healClickRadius"/> of the ground
    /// point and starts a client-local wave effect.
    /// </summary>
    bool HealClickPress(Vector3? ground)
    {
        if (!HealClickOn) return false;
        if (DebugMenuOpen || host.DevConsoleHost.ConsoleOpen) return false;
        if (ground is not { } at) return true;

        _debugStatus = DebugHealAreaApply(at, _healClickRadius, _healClickLimbs, "", host.Session.CommandTick);
        return true;
    }

    /// <summary>
    /// Queues <see cref="DebugHealArea"/> at <paramref name="centre"/> and plays the client-local expanding wave for the admin who triggered it.
    /// </summary>
    internal string DebugHealAreaApply(Vector3 centre, float radius, bool limbs, string onName, long tick)
    {
        float clamped = Math.Clamp(radius, 0.01f, 2000f);
        host.Session.Enqueue(new DebugHealArea(new Vector2(centre.X, centre.Z), clamped, limbs, onName) { Tick = tick });
        host.Player.MoveMarker.SpawnHealWave(centre, clamped, host.Session.CurrentSnapshot.Characters);
        string where = onName.Length > 0 ? $" on {onName}" : string.Create(CultureInfo.InvariantCulture, $" at {centre.X:0}, {centre.Z:0}");
        return string.Create(CultureInfo.InvariantCulture, $"heal area{where} (r={clamped:0.#} m{(limbs ? ", limbs" : "")})");
    }

    /// <summary>
    /// The hint while AoE heal on click is on (<paramref name="scale"/> and <paramref name="pass"/> as for <see cref="DrawDebugMenu"/>).
    /// </summary>
    internal void DrawHealClickHint(DebugOverlay o, int width, int height, float scale = 1, DebugOverlay.OverlayPass? pass = null)
    {
        string text = string.Create(CultureInfo.InvariantCulture,
            $"heal-click ON: left click = AoE heal (r={_healClickRadius:0.#} m{(_healClickLimbs ? ", limbs" : "")}). Switch off: heal-click off")
            + (host.Session.Simulation.IsPaused ? "   PAUSED: unpause, the heal runs in the next tick" : "");
        float w = text.Length * o.CharWidth * scale + 20 * scale, x = (width - w) / 2;
        o.Rect(x, 8 * scale, x + w, (8 + 12) * scale + o.LineHeight * scale, DebugOverlay.PanelColour);
        o.TextScaled(text, x + 10 * scale, 12 * scale, new Vector4(0.45f, 1f, 0.65f, 1), scale);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// A left press on the world while the switch is on (called by the player interface after the interface widgets declined it): explodes the ground
    /// point. False lets the click act normally.
    /// </summary>
    bool ExplodeClickPress(Vector3? ground)
    {
        if (!ExplodeClickOn) return false;
        if (DebugMenuOpen || host.DevConsoleHost.ConsoleOpen) return false;   // clicks on the F10 menu and the console are theirs
        if (ground is not { } at) return true;
        _debugStatus = DebugExplodeApply(string.Create(CultureInfo.InvariantCulture, $"{at.X} {at.Z} {_explodeClickArgs}"), host.Session.CommandTick,
            click: true);
        return true;
    }

    /// <summary>
    /// The level each click uses: the one in the switch's flags, else the F10 row's.
    /// </summary>
    int ExplodeClickLevel()
    {
        var words = _explodeClickArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.LastIndexOf(words, "--level");
        return at >= 0 && at + 1 < words.Length && ExplodeLevels.TryParse(words[at + 1], out int level) ? level : _explodeLevel;
    }

    /// <summary>
    /// The hint while the switch is on (<paramref name="scale"/> and <paramref name="pass"/> as for <see cref="DrawDebugMenu"/>).
    /// </summary>
    internal void DrawExplodeClickHint(DebugOverlay o, int width, int height, float scale = 1, DebugOverlay.OverlayPass? pass = null)
    {
        int level = ExplodeClickLevel();
        var v = ExplodeLevels.Values(level, true);
        string text = $"explode-click ON: left click = explode, {ExplodeLevels.Label(level)} (r={v.Radius:0.#}, force {v.Force:0.#}, "
            + $"dmg {v.Damage:0.#}{(_explodeClickArgs.Length > 0 ? ", then " + _explodeClickArgs : "")}). Switch off: explode-click off"
            + (host.Session.Simulation.IsPaused ? "   PAUSED: unpause, the blast runs in the next tick" : "");
        float w = text.Length * o.CharWidth * scale + 20 * scale, x = (width - w) / 2;
        o.Rect(x, 8 * scale, x + w, (8 + 12) * scale + o.LineHeight * scale, DebugOverlay.PanelColour);
        o.TextScaled(text, x + 10 * scale, 12 * scale, new Vector4(1f, 0.9f, 0.4f, 1), scale);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// The hint while the Map tab is open and "Teleport on map" is on: the state, how to switch it off and the last result.
    /// </summary>
    internal void DrawMapPickHint(DebugOverlay o, int width, int height, float scale = 1, DebugOverlay.OverlayPass? pass = null)
    {
        string text = "Teleport on map: ON, every click teleports (F10 > Teleport on map or 'tpmap off' ends it)";
        string note = _mapTeleportNote;
        float lineHeight = o.LineHeight * scale;
        float w = Math.Max(text.Length, note.Length) * o.CharWidth * scale + 20 * scale, x = (width - w) / 2;
        float h = lineHeight * (note.Length > 0 ? 2 : 1) + 8 * scale;
        o.Rect(x, 8 * scale, x + w, 8 * scale + h + 8 * scale, DebugOverlay.PanelColour);
        o.TextScaled(text, x + 10 * scale, 12 * scale, new Vector4(1f, 0.9f, 0.4f, 1), scale);
        if (note.Length > 0) o.TextScaled(note, x + 10 * scale, 12 * scale + lineHeight, new Vector4(0.8f, 0.95f, 0.8f, 1), scale);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// Whether <paramref name="row"/> is a tool row.
    /// </summary>
    internal bool DebugIsTool(int row) => row >= host.Modding.DebugRowCount;

    /// <summary>
    /// Whether <paramref name="row"/> takes typed text: a mod row with a field, or a cheat row other than the switches and actions without one.
    /// </summary>
    bool DebugHasField(int row) => !DebugIsTool(row) && (row >= DebugLabels.Length ? host.Modding.ModDebugRows[row - DebugLabels.Length].HasField
        : (DebugRow)row is not (DebugRow.Teleport or DebugRow.Heal or DebugRow.HealFully or DebugRow.Resuscitate or DebugRow.RemoveLimb
            or DebugRow.ForceHits or DebugRow.UnlockResearch or DebugRow.ClearBounties or DebugRow.StatsTo1000 or DebugRow.AutoHeal
            or DebugRow.InstantMove or DebugRow.OnePunch or DebugRow.NoStumble or DebugRow.Guard or DebugRow.ExplodeLevel or DebugRow.Explode
            or DebugRow.ExplodeClick or DebugRow.HealAreaClick or DebugRow.Recruit or DebugRow.FastBuild or DebugRow.FastCraft or DebugRow.DiscoverTowns
            or DebugRow.FreeBuild or DebugRow.ClearCorpses or DebugRow.IncludePlayerCorpses or DebugRow.HideName or DebugRow.ControlNpcs
            or DebugRow.Weather));

    /// <summary>
    /// The rows that open a sub-list (body parts, bounties' factions, or weathers): Damage, Remove limb and Weather work on a server's client too,
    /// while Force hits and Clear bounties need the local world.
    /// </summary>
    bool DebugPicksPart(int row) => !DebugIsTool(row) && (DebugRow)row switch
    {
        DebugRow.Damage or DebugRow.RemoveLimb or DebugRow.Weather => true,
        DebugRow.ForceHits or DebugRow.ClearBounties => !OnServer,
        _ => false,
    };

    /// <summary>
    /// The row <paramref name="delta"/> rows from the current one, in the order shown (wrapping).
    /// </summary>
    int DebugStep(int delta)
    {
        var layout = DebugLayout();
        if (layout.Count == 0) return _debugRow;
        int at = layout.IndexOf(_debugRow), n = layout.Count;
        return layout[((at < 0 ? 0 : at) + delta % n + n) % n];
    }

    /// <summary>
    /// How many rows a wheel notch moves a list.
    /// </summary>
    const int ScrollLines = 1;

    /// <summary>
    /// The mouse wheel while the menu is open: the open sub-view (or the categories, or the open category) moves its highlight by
    /// <see cref="ScrollLines"/> rows a notch, up for a wheel away from the user, so a long list scrolls with it.
    /// </summary>
    internal void Scroll(float wheel)
    {
        if (OnTitle)
        {
            _titleScenes.Scroll(wheel);
            return;
        }

        int lines = -(int)MathF.Round(wheel) * ScrollLines;
        if (lines == 0 || _login.Shown) return;

        if (DebugParts is { } parts)
        {
            _debugPart = Math.Clamp(_debugPart + lines, 0, parts.Length - 1);
            return;
        }

        if (DebugAtCategories)
        {
            var categories = DebugCategories();
            if (categories.Length > 0) _categoryCursor = Math.Clamp(_categoryCursor + lines, 0, categories.Length - 1);
            return;
        }

        _debugRow = DebugStep(lines);
    }

    /// <summary>
    /// Whether the menu's selection takes typed text, so the menu must take every key: a row with a field (in a category or its part list).
    /// Otherwise it takes only <see cref="DebugMenuTakesKey"/> and the rest are the game's.
    /// </summary>
    internal bool DebugMenuTakesText
    {
        get
        {
            if (OnTitle) return false;
            if (_login.Shown) return true;
            return !DebugAtCategories && DebugHasField(_debugRow);
        }
    }

    /// <summary>
    /// Whether the menu takes <paramref name="key"/> while its selection takes no typed text: the navigation and activation keys only (Escape, Enter
    /// and the arrows); every other key is the game's, as if the menu were closed.
    /// </summary>
    internal static bool DebugMenuTakesKey(EngineKey key) => key is EngineKey.Escape or EngineKey.Enter or EngineKey.Up or EngineKey.Down
        or EngineKey.Left or EngineKey.Right;

    /// <summary>
    /// A key while the menu is open: at the categories Up and Down pick one and Enter or Right opens it; in a category the rows are walked, edited and
    /// applied, the tools switched, and Esc goes back; in a sub-list Up and Down pick and Enter applies.
    /// </summary>
    internal void DebugMenuKey(EngineKey key, bool reverse = false)
    {
        if (OnTitle)
        {
            _titleScenes.Key(key, () => DebugMenuOpen = false);
            return;
        }

        host.Modding.EnsureDebugFields();
        if (_login.Shown)
        {
            _login.Key(key, () => DebugMenuOpen = false);
            return;
        }

        if (key == EngineKey.Tab && !DebugAtCategories && (DebugRow)_debugRow == DebugRow.GiveItem)
        {
            CycleItem(reverse);
            return;
        }

        if (DebugAtCategories) RootKey(key);
        else CategoryKey(key);
    }

    /// <summary>
    /// A key at the categories: Up and Down pick one (wrapping), Enter or Right opens it, Esc closes the menu.
    /// </summary>
    void RootKey(EngineKey key)
    {
        var categories = DebugCategories();
        if (categories.Length == 0) return;
        switch (key)
        {
            case EngineKey.Up:
                _categoryCursor = (_categoryCursor + categories.Length - 1) % categories.Length;
                break;
            case EngineKey.Down:
                _categoryCursor = (_categoryCursor + 1) % categories.Length;
                break;
            case EngineKey.Enter or EngineKey.Right:
                OpenCategory(_categoryCursor);
                break;
            case EngineKey.Escape:
                DebugMenuOpen = false;
                break;
        }
    }

    /// <summary>
    /// Opens category <paramref name="index"/> on its first row.
    /// </summary>
    void OpenCategory(int index)
    {
        var categories = DebugCategories();
        if (categories.Length == 0) return;
        _includePlayerCorpses = false;
        _category = Math.Clamp(index, 0, categories.Length - 1);
        _categoryCursor = _category;
        if (categories[_category].Open is { } open)
        {
            _category = -1;
            open();
            return;
        }

        var rows = categories[_category].Rows;
        _debugRow = rows.Length > 0 ? rows[0] : 0;
        _debugPart = 0;
        DebugParts = null;
    }

    /// <summary>
    /// Esc from a category: back to the categories.
    /// </summary>
    void CloseCategory()
    {
        _category = -1;
        _categoryCursor = Math.Clamp(_categoryCursor, 0, Math.Max(DebugCategories().Length - 1, 0));
        _debugPart = 0;
        DebugParts = null;
    }

    /// <summary>
    /// A key in a category: in a sub-list Up and Down pick and Enter applies; otherwise the rows are walked, edited and applied, the tools switched,
    /// and Esc goes back to the categories.
    /// </summary>
    void CategoryKey(EngineKey key)
    {
        if (DebugParts is { } parts) PartKey(key, parts);
        else RowKey(key);
    }

    /// <summary>
    /// A key while the open part list is shown: Up and Down pick, Enter applies the row to the picked part, Backspace edits the row's field, Esc or
    /// Left closes the list.
    /// </summary>
    void PartKey(EngineKey key, (string? Id, string Name)[] parts)
    {
        string field = DebugIsTool(_debugRow) ? "" : DebugFields[_debugRow];
        switch (key)
        {
            case EngineKey.Escape or EngineKey.Left:
                DebugParts = null;
                break;
            case EngineKey.Up:
                _debugPart = (_debugPart + parts.Length - 1) % parts.Length;
                break;
            case EngineKey.Down:
                _debugPart = (_debugPart + 1) % parts.Length;
                break;
            case EngineKey.Backspace when field.Length > 0:
                DebugFields[_debugRow] = field[..^1];
                if ((DebugRow)_debugRow == DebugRow.GiveItem) ClearItemMatches();
                break;
            case EngineKey.Enter:
                _debugStatus = DebugApplyNow((DebugRow)_debugRow, field.Trim(), parts[_debugPart]);
                if ((DebugRow)_debugRow == DebugRow.RemoveLimb && DebugParts is not null && DebugPartList() is { } refreshed)
                {
                    DebugParts = refreshed;
                    _debugPart = Math.Min(_debugPart, refreshed.Length - 1);
                }

                break;
        }
    }

    /// <summary>
    /// A key on the rows of a category: Up and Down walk them, Enter applies the highlighted one (or opens its part list or sub-view), Backspace edits
    /// its field, the tools switch on Enter, Space, Left or Right, and Esc goes back to the categories.
    /// </summary>
    void RowKey(EngineKey key)
    {
        string field = DebugIsTool(_debugRow) ? "" : DebugFields[_debugRow];
        switch (key)
        {
            case EngineKey.Enter or EngineKey.Left or EngineKey.Right when _debugRow < DebugLabels.Length
                && (DebugRow)_debugRow == DebugRow.ExplodeLevel:
                _explodeLevel = key == EngineKey.Left ? Math.Max(1, _explodeLevel - 1) : key == EngineKey.Right ? Math.Min(5,
                _explodeLevel + 1) : _explodeLevel % 5 + 1;
                var shown = ExplodeLevels.Values(_explodeLevel, false);
                _debugStatus = $"explosion {ExplodeLevels.Label(_explodeLevel)}: r={shown.Radius:0.#}, force {shown.Force:0.#}, "
                    + $"dmg {shown.Damage:0.#} (click: r={ExplodeLevels.Values(_explodeLevel, true).Radius:0.#}, "
                    + $"force {ExplodeLevels.Values(_explodeLevel, true).Force:0.#}, dmg {ExplodeLevels.Values(_explodeLevel, true).Damage:0.#})";
                break;
            case EngineKey.Enter or EngineKey.Right when !DebugIsTool(_debugRow) && _debugRow == (int)DebugRow.Recruit:
                RecruitAndEdit();
                break;
            case EngineKey.Enter or EngineKey.Right when DebugPicksPart(_debugRow):
                DebugParts = (DebugRow)_debugRow switch
                {
                    DebugRow.ClearBounties => DebugBountyList(),
                    DebugRow.Weather => DebugWeatherList(),
                    _ => DebugPartList(),
                };
                if (DebugParts is not null)
                {
                    _debugPart = (DebugRow)_debugRow == DebugRow.Weather
                        ? ActiveWeatherPartIndex(DebugParts)
                        : Math.Min(_debugPart, DebugParts.Length - 1);
                }

                break;
            case EngineKey.Escape:
                CloseCategory();
                break;
            case EngineKey.Up:
                _debugRow = DebugStep(-1);
                break;
            case EngineKey.Down:
                _debugRow = DebugStep(1);
                break;
            case EngineKey.Enter or EngineKey.Space or EngineKey.Left or EngineKey.Right when DebugIsTool(_debugRow):
                var tool = DebugTools[_debugRow - host.Modding.DebugRowCount];
                if (tool.Step is { } step)
                {
                    step(key == EngineKey.Left ? -1 : 1);
                    break;
                }

                // Left means off and Right on, so Left then Right never ends up flipping a switch twice.
                if (tool.IsSwitch && key is EngineKey.Left or EngineKey.Right && (tool.State() == "on") == (key == EngineKey.Right))
                    break;
                tool.Switch();
                break;
            case EngineKey.Backspace when field.Length > 0:
                DebugFields[_debugRow] = field[..^1];
                if ((DebugRow)_debugRow == DebugRow.GiveItem) ClearItemMatches();
                break;
            case EngineKey.Enter:
                _debugStatus = DebugApplyNow((DebugRow)_debugRow, field.Trim());
                break;
        }
    }

    /// <summary>
    /// The Damage, Remove limb and Force hits list: "Random", "All limbs" or "Off", then the first target's body parts (or limbs only for Remove
    /// limb); null (the status says why) without a target. Works on a server's client through the snapshot's <see cref="CharacterSnapshot.HealthParts"/>.
    /// </summary>
    (string? Id, string Name)[]? DebugPartList()
    {
        if (DebugTargets(host) is not [var first, ..])
        {
            _debugStatus = "select or inspect a character first";
            return null;
        }

        var all = TargetParts(first);
        if ((DebugRow)_debugRow == DebugRow.RemoveLimb)
        {
            var limbs = all.Where(p => p.IsLimb).Select(p => ((string?)p.Id, LimbLabel(p.Name, p.Limb)));
            return [(null, "All limbs"), .. limbs];
        }

        var parts = all.Select(p => ((string?)p.Id, p.Name));
        return [(null, (DebugRow)_debugRow == DebugRow.Damage ? "Random (as a blow)" : "Off (as a blow)"), .. parts];
    }

    /// <summary>
    /// The target character's body parts: from the local world when in hand, else from the latest snapshot's <see cref="CharacterSnapshot.HealthParts"/>.
    /// </summary>
    (string Id, string Name, bool IsLimb, LimbState Limb)[] TargetParts(CharacterId target)
    {
        if (host.LocalWorld is { } world)
        {
            var table = world.Characters;
            var body = table.TryResolveNext(target, out int slot) ? table.Cold(slot)?.Medical?.Parts : null;
            if (body is null) return [];

            return [.. body.Select(p => (p.Template.StringId, p.Template.Name.Length > 0 ? p.Template.Name : p.Template.StringId,
                p.Template.LimbSlot >= 0, p.Limb))];
        }

        var snap = host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == target);
        if (snap is null) return [];

        return [.. snap.HealthParts.Select(p => (p.Id, p.Name.Length > 0 ? p.Name : p.Id,
            p.Type is BodyPartType.Arm or BodyPartType.Leg, p.Limb))];
    }

    /// <summary>
    /// A limb's label in the Remove limb sub-list, noting its current state when not original.
    /// </summary>
    static string LimbLabel(string name, LimbState limb) => limb switch
    {
        LimbState.Stump => $"{name} (stump)",
        LimbState.Replaced => $"{name} (prosthetic)",
        LimbState.Crushed => $"{name} (crushed)",
        _ => name,
    };

    /// <summary>
    /// The Clear bounties list: every faction with a bounty on the selected characters (else on any player character), with its total.
    /// </summary>
    (string? Id, string Name)[]? DebugBountyList()
    {
        var table = host.LocalSession.World.Characters;
        var selected = host.LocalSession.World.Player.Selection.ToArray();
        var ledgers = new List<Simulation.Crime.BountyLedger>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (table.Next[s].Alive && table.Cold(s) is { Bounties: { } ledger } c
                && (selected.Length > 0 ? selected.Contains(table.IdOf(s)) : c.IsPlayer))
                ledgers.Add(ledger);
        }
        var factions = ledgers.SelectMany(l => l.Entries).GroupBy(e => e.Faction).OrderBy(g => g.Key)
            .Select(g => ((string?)g.Key.ToString(CultureInfo.InvariantCulture), BountyRow(g))).ToArray();
        if (factions.Length == 0)
        {
            _debugStatus = selected.Length > 0 ? "no bounties on the selected characters" : "no bounties on your characters";
            return null;
        }
        return [(null, "All factions"), .. factions];
    }

    /// <summary>
    /// A Clear bounties row: the faction's name ("(no faction)" for the null key, <see cref="Simulation.Crime.BountyLedger.NoFaction"/>) and
    /// its total.
    /// </summary>
    static string BountyRow(IGrouping<int, Simulation.Crime.BountyEntry> g)
    {
        string name = g.Key == Simulation.Crime.BountyLedger.NoFaction ? "(no faction)" : g.First().FactionName;
        return $"{name}   c.{g.Sum(e => e.Amount).ToString("N0", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// The Weather sub-list: "Auto (region schedule)", then the current region's season weathers, then every other WEATHER record alphabetically.
    /// </summary>
    (string? Id, string Name)[]? DebugWeatherList()
    {
        var items = new List<(string? Id, string Name)> { (null, "Auto (region schedule)") };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (host.ActiveWeather?.World is { } weatherWorld)
        {
            var here = host.Session.Camera.Current.Target;
            var region = weatherWorld.CameraRegion ?? weatherWorld.RegionAt(here.X, here.Z);
            foreach (var entry in region.Season.Season.Weathers)
            {
                if (entry.Weather.StringId.Length > 0 && entry.Weather.Name.Length > 0 && seen.Add(entry.Weather.StringId))
                    items.Add((entry.Weather.StringId, $"{entry.Weather.Name} (region)"));
            }

            foreach (var w in weatherWorld.Data.Weathers
                .Where(w => w.StringId.Length > 0 && w.Name.Length > 0 && !seen.Contains(w.StringId))
                .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(w => w.StringId, StringComparer.Ordinal))
            {
                if (seen.Add(w.StringId)) items.Add((w.StringId, w.Name));
            }

            return [.. items];
        }

        if (OnServer && host.Scene.Database is { } db)
        {
            foreach (var r in db.OfType(FcsRecordType.Weather)
                .Where(r => r.StringId.Length > 0 && r.Name.Length > 0)
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.StringId, StringComparer.Ordinal))
            {
                if (seen.Add(r.StringId)) items.Add((r.StringId, r.Name));
            }

            return [.. items];
        }

        _debugStatus = "no weather loaded";
        return null;
    }

    /// <summary>
    /// The StringId of the currently forced weather (admin override or launch <c>--weather</c>), or null when on the region schedule.
    /// </summary>
    string? ActiveForcedWeatherId() =>
        host.Session.CurrentSnapshot.ForcedWeatherId ?? host.ActiveWeather?.World.ForcedWeather?.StringId;

    /// <summary>
    /// Whether a Weather sub-list entry <paramref name="id"/> (null for Auto) matches the currently active weather override state.
    /// </summary>
    bool IsActiveWeatherPart(string? id)
    {
        string? forcedId = ActiveForcedWeatherId();
        return id is null ? forcedId is null : string.Equals(forcedId, id, StringComparison.Ordinal);
    }

    /// <summary>
    /// The index of the currently active entry in the Weather sub-list <paramref name="parts"/> (0 when none matches).
    /// </summary>
    int ActiveWeatherPartIndex((string? Id, string Name)[] parts)
    {
        int index = Array.FindIndex(parts, p => IsActiveWeatherPart(p.Id));
        return index >= 0 ? index : 0;
    }

    /// <summary>
    /// The display name of WEATHER record <paramref name="id"/>, or null when unknown.
    /// </summary>
    string? WeatherName(string id) =>
        host.ActiveWeather?.World.Data.Weathers.FirstOrDefault(w => w.StringId == id)?.Name
            ?? host.Scene.Database?.Find(id)?.Name;

    /// <summary>
    /// The Weather row's value text: the active weather name (noting when forced); <paramref name="forced"/> is true when a forced weather is active.
    /// </summary>
    string CurrentWeatherText(out bool forced)
    {
        if (host.Session.CurrentSnapshot.ForcedWeatherId is { } id)
        {
            forced = true;
            return $"{WeatherName(id) ?? id} (forced)";
        }

        if (host.ActiveWeather is { } weather)
        {
            if (weather.World.ForcedWeather is { } localForced)
            {
                forced = true;
                return $"{localForced.Name} (forced)";
            }

            forced = false;
            return weather.State.Weather.Name;
        }

        forced = false;
        return "n/a";
    }

    /// <summary>
    /// Types <paramref name="c"/> into the highlighted row's field (a row with one, not a control character).
    /// </summary>
    internal void DebugMenuText(char c)
    {
        host.Modding.EnsureDebugFields();
        if (_login.Shown) _login.Type(c);
        else if (!DebugAtCategories && DebugHasField(_debugRow) && !char.IsControl(c))
        {
            DebugFields[_debugRow] += c;
            if ((DebugRow)_debugRow == DebugRow.GiveItem) ClearItemMatches();
        }
    }

    /// <summary>
    /// Heal, hunger, damage, limb removal, resuscitation and max stats: the inspected character (when inspecting another faction's character or a corpse
    /// while the squad stays selected), else the selected characters.
    /// </summary>
    internal static CharacterId[] DebugTargets(GameHost host)
    {
        var inspected = Inspected(host);
        if (!inspected.IsNone) return [inspected];

        // includes a select issued this tick (--setup / --exec run commands in one frame)
        return host.Player.AgentOrders.ControlOrderers().ToArray();
    }

    /// <summary>
    /// The character the seat inspects: the world's own when this game has one (an inspect of this frame included), else the last snapshot's.
    /// </summary>
    static CharacterId Inspected(GameHost host)
    {
        if (host.LocalWorld is { } world) return world.Player.Inspected;

        return host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Inspected)?.Id ?? CharacterId.None;
    }

    /// <summary>
    /// Set by <see cref="DebugFail"/> while <see cref="DebugApply"/> runs: the last action did not happen (the console prints it as an error).
    /// </summary>
    internal bool DebugFailed;

    /// <summary>
    /// The failure of a cheat asked on a server's client that is not an admin (the console's; the menu shows the login instead), whose commands the
    /// session would not send.
    /// </summary>
    string NotAdmin() => DebugFail("the server has not made this connection an admin's: F10 logs in");

    /// <summary>
    /// Marks the action as failed (<see cref="DebugFailed"/>) and returns <paramref name="message"/>.
    /// </summary>
    string DebugFail(string message)
    {
        DebugFailed = true;
        return message;
    }

    /// <summary>
    /// The guard row: <paramref name="field"/> is empty (toggle, keeping the radius and animals setting), or <c>[on|off] [--radius &lt;m&gt;]
    /// [--animals]</c> as the console passes it. Without <c>--animals</c> the animals setting resets to off.
    /// </summary>
    string DebugGuardApply(string field, long tick)
    {
        var player = host.Player.Viewer;
        bool? on = null;
        float radius = player.GuardRadius;
        bool animals = field.Length == 0 && player.GuardAnimals;
        var words = field.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i].ToLowerInvariant();
            if (w is "on" or "1" or "true") on = true;
            else if (w is "off" or "0" or "false") on = false;
            else if (w == "--animals") animals = true;
            else if (w == "--radius" && i + 1 < words.Length
                && float.TryParse(words[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out radius) && radius > 0 && radius <= 2000) { }
            else return DebugFail("usage: guard [on|off] [--radius <m, 0 to 2000>] [--animals]");
        }
        bool guardOn = on ?? !player.Guard;
        host.Session.Enqueue(new DebugGuard(guardOn, radius, animals) { Tick = tick });
        return guardOn
            ? $"guard on: hostiles within {radius:0.#} m of the lead are killed{(animals ? " (animals too)" : "")}, player characters healed, "
                + $"4 times a second; off when a game loads"
            : "guard off";
    }

    /// <summary>
    /// Largest explode radius in metres (the only cap: the blast scans every living character in the world).
    /// </summary>
    const float ExplodeMaxRadius = 500;

    /// <summary>
    /// The explode row: <paramref name="field"/> is empty (40 m around the shown target, else the selected, else the first, player character) or
    /// <c>[&lt;x&gt; &lt;z&gt;] [--radius &lt;m&gt;] [--force &lt;n&gt;] [--damage &lt;n&gt;] [--squad]</c> as the console passes it.
    /// <see cref="DebugExplode"/> does the rest in the simulation; its summary reaches the message log.
    /// </summary>
    string DebugExplodeApply(string field, long tick, bool click = false)
    {
        const string usage = "usage: explode [<x> <z>|<level 1-5>] [--level <1-5|name>] [--id <c:slot.gen>] [--radius <m>] [--force <n>] "
            + "[--damage <n>] [--squad]";
        int level = _explodeLevel;
        (float radius, float force, float damage) = ExplodeLevels.Values(level, click);
        bool squad = false;
        var numbers = new List<float>();
        CharacterId? byId = null;
        var words = field.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // A single bare integer 1-5 is a level ("explode 4"); two numbers are x z. A flag's value is not a bare number.
        int bare = 0;
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (words[i].ToLowerInvariant() is not "--squad") i++;
            }
            else if (float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) bare++;
        }
        for (int i = 0; i < words.Length; i++)
        {
            float value;
            if (words[i].Equals("--squad", StringComparison.OrdinalIgnoreCase)) squad = true;
            else if (words[i].Equals("--level", StringComparison.OrdinalIgnoreCase)
                || words[i].Equals("--preset", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= words.Length || !ExplodeLevels.TryParse(words[++i], out level))
                    return DebugFail("explode: --level needs 1 to 5 or underkill, light, normal, overkill, ridiculous");
                (radius, force, damage) = ExplodeLevels.Values(level, click);
            }
            else if (bare == 1 && words[i].Length == 1 && ExplodeLevels.TryParse(words[i], out level))
                (radius, force, damage) = ExplodeLevels.Values(level, click);
            else if (words[i].Equals("--id", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= words.Length || !AgentOrders.TryParseCharacter(words[++i], out var parsed))
                    return DebugFail("explode: --id needs a character id (c:<slot>.<gen>)");
                byId = parsed;
            }
            else if (words[i].Equals("--radius", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= words.Length || !float.TryParse(words[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    || !float.IsFinite(value) || value <= 0)
                    return DebugFail("explode: --radius needs a finite number above 0");
                if (value > ExplodeMaxRadius)
                    return DebugFail($"explode: --radius {value:0.#} is above the maximum of {ExplodeMaxRadius:0} m");
                radius = value;
            }
            // NaN fails both bounds checks, infinity fails the upper one
            else if (words[i].Equals("--force", StringComparison.OrdinalIgnoreCase) && i + 1 < words.Length
                && float.TryParse(words[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 1000)
                force = value;
            else if (words[i].Equals("--damage", StringComparison.OrdinalIgnoreCase) && i + 1 < words.Length
                && float.TryParse(words[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 10000)
                damage = value;
            else if (float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                if (!float.IsFinite(value)) return DebugFail("explode: coordinates must be finite numbers");
                numbers.Add(value);
            }
            else return DebugFail(usage);
        }
        if (numbers.Count is not (0 or 2)) return DebugFail(usage);
        if (DebugExplodeCentre(numbers, byId, out var at, out string onName) is { } failed) return failed;
        host.Session.Enqueue(new DebugExplode(at, radius, force, damage, squad, onName, level) { Tick = tick });
        return $"explode{(onName.Length > 0 ? " on " + onName : $" at {at.X:0}, {at.Y:0}")}: {ExplodeLevels.Label(level)}, r={radius:0.#}, "
            + $"force {force:0.#}, dmg {damage:0.#}{(squad ? ", squad" : "")}; result in the log, unpause first";
    }

    /// <summary>
    /// The blast's centre: x z when given without --id, else the --id character, the stranger the info panel shows, the selected or the first
    /// squad member; the failure line when there is none.
    /// </summary>
    string? DebugExplodeCentre(List<float> numbers, CharacterId? byId, out Vector2 at, out string onName)
    {
        at = default;
        onName = "";
        var snap = host.Session.CurrentSnapshot;
        if (numbers.Count == 2 && byId is null) at = new Vector2(numbers[0], numbers[1]);
        else
        {
            // Centre priority: --id; else the character the info panel shows (inspected, not one of the squad); else the selected squad character;
            // else the first.
            CharacterSnapshot? centre;
            if (byId is { } wanted)
            {
                centre = snap.Characters.FirstOrDefault(c => c.Id == wanted);
                if (centre is null) return DebugFail($"explode: no character c:{wanted.Slot}.{wanted.Generation}");
            }
            else centre = snap.Characters.FirstOrDefault(c => c.Inspected && !c.IsPlayer)
                ?? snap.Characters.FirstOrDefault(c => c.IsPlayer && c.Selected) ?? snap.Characters.FirstOrDefault(c => c.IsPlayer);
            if (centre is null) return DebugFail("explode: no character to centre on (pass <x> <z>)");
            at = new Vector2(centre.Position.X, centre.Position.Z);
            onName = centre.Name;
        }
        return null;
    }

    /// <summary>
    /// The one implementation of the cheats, for the menu's rows and the dev console's commands (<see cref="DebugFailed"/> says whether it worked).
    /// <paramref name="at"/> is where teleport and spawn go (the camera's target, the middle of the screen, without it).
    /// </summary>
    internal string DebugApply(DebugRow row, string field, (string? Id, string Name) part = default, Vector3? at = null)
    {
        DebugFailed = false;
        if (!host.Session.MayCheat) return NotAdmin();

        var session = host.Session;
        long tick = session.CommandTick;
        var selected = host.Player.AgentOrders.ControlOrderers().ToArray();
        var targets = DebugTargets(host);
        var here = at ?? host.Session.Camera.Current.Target;
        if ((int)row >= DebugLabels.Length)
            return host.Modding.ModDebugApply((int)row - DebugLabels.Length, field, selected, here, tick);
        switch (row)
        {
            case DebugRow.Teleport:
                if (selected.Length == 0) return DebugFail("select characters first");
                session.Enqueue(new DebugTeleport(selected, here) { Tick = tick });
                return $"teleported {selected.Length} to {here.X:0}, {here.Z:0}";
            case DebugRow.SpawnNpc:
                if (DebugRecord(field, character: true) is not { } npc)
                    return DebugFail($"no character record matches '{field}'");
                session.Enqueue(new DebugSpawn(npc.Id, new Vector2(here.X, here.Z), DebugSpawn.HostileFaction) { Tick = tick, Aggro = true });
                return $"spawned {npc.Name} (hostile) at {here.X:0}, {here.Z:0}";
            case DebugRow.GiveItem:
                var (name, quantity, quality) = DebugItemField(field);
                return DebugGive(name, quantity, quality);
            case DebugRow.Money:
                if (!long.TryParse(field, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long delta))
                    return DebugFail("money: a whole number, e.g. 500 or -500");
                session.Enqueue(new DebugMoney(delta) { Tick = tick });
                return $"money {delta.ToString("+#;-#;0", CultureInfo.InvariantCulture)}";
            case DebugRow.Recruit:
                return DebugRecruitApply(tick);
            case DebugRow.Heal or DebugRow.HealFully:
                return DebugHealApply(tick, targets, row == DebugRow.HealFully);
            case DebugRow.HealAreaClick:
                return SetHealClick(field);
            case DebugRow.Resuscitate:
                return DebugResuscitateApply(tick, targets);
            case DebugRow.SetHunger:
                return DebugHungerApply(tick, targets, field);
            case DebugRow.Damage:
                if (targets.Length == 0) return DebugFail("select or inspect a character first");
                if (!float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out float cut) || !(cut > 0))
                    return DebugFail("damage: a positive number");
                session.Enqueue(new DebugDamage(targets, cut, part.Id) { Tick = tick });
                return $"{cut:0.#} cut damage to {targets.Length}{(part.Id is null ? "" : $" on {part.Name}")}";
            case DebugRow.RemoveLimb:
                if (targets.Length == 0) return DebugFail("select or inspect a character first");
                session.Enqueue(new DebugRemoveLimb(targets, part.Id) { Tick = tick });
                return part.Id is null
                    ? $"removed all limbs on {targets.Length}"
                    : $"removed {(part.Name ?? part.Id).Split(" (")[0]} on {targets.Length}";
            case DebugRow.ForceHits:
                session.Enqueue(new DebugForceHits(part.Id is { } forced ? (forced, part.Name ?? forced) : null) { Tick = tick });
                return part.Id is null ? "blows land as usual" : $"every blow lands on {part.Name} (by name on other bodies)";
            case DebugRow.DamageMultiplier:
                if (!float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out float multiplier)
                    || !(multiplier >= 0) || multiplier > 100)
                    return DebugFail("damage multiplier: a number from 0 to 100 (new game: 0.5 to 4)");
                session.Enqueue(new DebugDamageMultiplier(multiplier) { Tick = tick });
                return $"damage x{multiplier:0.##} (crossbows when next equipped)";
            case DebugRow.ClearBounties:
                int? faction = part.Id is { } f ? int.Parse(f, CultureInfo.InvariantCulture) : null;
                session.Enqueue(new DebugClearBounties(selected, faction) { Tick = tick });
                DebugParts = null;
                string whose = selected.Length > 0 ? $"{selected.Length} selected" : "your characters";
                return faction is null ? $"every bounty cleared on {whose}" : $"{part.Name?.Split("   ")[0]} bounties cleared on {whose}";
            case DebugRow.Guard:
                return DebugGuardApply(field, tick);
            case DebugRow.Explode:
                return DebugExplodeApply(field, tick);
            case DebugRow.ExplodeClick:
                return SetExplodeClick(field);
            case DebugRow.UnlockResearch:
                session.Enqueue(new DebugUnlockResearch { Tick = tick });
                return "every research finished";
            case DebugRow.DiscoverTowns:
                session.Enqueue(new DebugDiscoverTowns { Tick = tick });
                return "every town discovered";
            case DebugRow.IncludePlayerCorpses:
                _includePlayerCorpses = !_includePlayerCorpses;
                return _includePlayerCorpses ? "next clear includes all loaded player corpses" : "player corpses excluded";
            case DebugRow.ClearCorpses:
                session.Enqueue(new DebugClearCorpses { Tick = tick, IncludePlayers = _includePlayerCorpses });
                _includePlayerCorpses = false;
                return "clearing corpses and severed limbs";
            case DebugRow.ClearItems:
                return DebugClearItemsApply(tick, here, field);
            case DebugRow.Weather:
                return DebugWeatherApply(tick, part);
            default:
                return DebugSwitchApply(row, field, tick);
        }
    }

    /// <summary>
    /// The Clear dropped items row: clears dropped ground items globally when <paramref name="field"/> is blank, or within the typed radius in metres
    /// around <paramref name="here"/>.
    /// </summary>
    string DebugClearItemsApply(long tick, Vector3 here, string field)
    {
        string trimmed = field.Trim();
        if (trimmed.Length == 0)
        {
            host.Session.Enqueue(new DebugClearItems { Tick = tick });
            return "clearing dropped items";
        }

        if (!float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float radius) || !float.IsFinite(radius) || radius <= 0)
            return DebugFail("radius: blank for all, or a positive number of metres");

        host.Session.Enqueue(new DebugClearItems(new Vector2(here.X, here.Z), radius) { Tick = tick });
        return $"clearing dropped items within {radius:0.#} m";
    }

    /// <summary>
    /// The Weather row: forces the world's weather to the picked WEATHER record, or returns to each region's schedule when
    /// <paramref name="part"/> has no id.
    /// </summary>
    string DebugWeatherApply(long tick, (string? Id, string Name) part)
    {
        if (host.ActiveWeather is null && !OnServer) return DebugFail("no weather loaded");

        host.Session.Enqueue(new DebugSetWeather(part.Id) { Tick = tick });
        if (part.Id is null) return "weather: auto (region schedule)";

        string name = WeatherName(part.Id) ?? part.Name;
        return $"weather: {name}";
    }

    /// <summary>
    /// Queues a hunger change in HUD units for the selected or inspected characters.
    /// </summary>
    string DebugHungerApply(long tick, CharacterId[] targets, string field)
    {
        if (targets.Length == 0) return DebugFail(Tr("No character selected"));

        if (!int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out int hunger) || hunger is < 1 or > 300)
            return DebugFail(Tr("Enter a hunger value from 1 to 300."));

        host.Session.Enqueue(new DebugSetHunger(targets, hunger) { Tick = tick });

        return Tr("Hunger set to {1}.", hunger);
    }

    /// <summary>
    /// Translates debug text when the baked overlay font can display it, falling back to English otherwise.
    /// </summary>
    internal static string Tr(string english, params object?[] args)
    {
        string translated = Loc.Tr(english);

        return Loc.Format(DebugOverlay.SupportsBakedText(translated) ? translated : english, args);
    }

    /// <summary>
    /// The Heal and Heal fully rows: heals the inspected character, else the selected characters (<paramref name="limbs"/>: their limbs given back
    /// too).
    /// </summary>
    private string DebugHealApply(long tick, CharacterId[] targets, bool limbs)
    {
        if (targets.Length == 0) return DebugFail("select or inspect a character first");

        host.Session.Enqueue(new DebugHeal(targets, limbs) { Tick = tick });
        if (targets.Length == 1) return limbs ? "healed, limbs restored" : "healed";

        return limbs ? $"healed {targets.Length}, limbs restored" : $"healed {targets.Length}";
    }

    /// <summary>
    /// The Resuscitate row: revives the dead characters among the inspected or selected targets.
    /// </summary>
    string DebugResuscitateApply(long tick, CharacterId[] targets)
    {
        if (targets.Length == 0) return DebugFail("select or inspect a character first");

        var dead = targets.Where(id => IsDead(host, id)).ToArray();
        if (dead.Length == 0) return DebugFail("selected character is not dead");

        host.Session.Enqueue(new DebugResuscitate(dead) { Tick = tick });
        return dead.Length == 1 ? "resuscitated" : $"resuscitated {dead.Length}";
    }

    /// <summary>
    /// Whether <paramref name="id"/> is currently dead in the local world or latest snapshot.
    /// </summary>
    static bool IsDead(GameHost host, CharacterId id)
    {
        if (host.LocalWorld is { } world)
            return world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot)?.Medical is { Dead: true };

        return host.Session.CurrentSnapshot.Characters.Any(c => c.Id == id && c.Body is { Dead: true });
    }

    /// <summary>
    /// The Recruit row: queues the recruitment of the selected or inspected character, or says why it can't join. With the world in hand the refusal is
    /// known at once; a server posts it to the seat's faction.
    /// </summary>
    private string DebugRecruitApply(long tick)
    {
        var recruitTarget = InspectedOrFirstSelected(host);
        if (recruitTarget.IsNone) return DebugFail("select or inspect a character first");

        if (host.LocalWorld is not { } world)
        {
            host.Session.Enqueue(new DebugRecruit(recruitTarget) { Tick = tick });
            return "recruit sent: the server posts the answer to your faction";
        }

        if (host.PopData is not { } data) return DebugFail("no game data");
        if (!world.Characters.TryResolveNext(recruitTarget, out int recruitSlot)) return DebugFail("that character is gone");
        if (DialogueSystem.RecruitRefusal(world, data, recruitTarget) is { } refusal) return DebugFail(refusal);

        host.Session.Enqueue(new DebugRecruit(recruitTarget) { Tick = tick });
        return $"{world.Characters.Cold(recruitSlot)!.Name} joins your squad";
    }

    /// <summary>
    /// The faction-wide switch rows (stats 1000, auto heal, instant move, one punch, no stumbling, 1s build, free building, 1s craft):
    /// <paramref name="field"/> sets or toggles the switch the seat's view shows and queues it; any other row returns an empty string.
    /// </summary>
    private string DebugSwitchApply(DebugRow row, string field, long tick)
    {
        var view = host.Player.Viewer;
        switch (row)
        {
            case DebugRow.StatsTo1000:
                bool statsOn = Toggled(field, view.StatsTo1000);
                host.Session.Enqueue(new DebugStats1000(statsOn) { Tick = tick });
                return statsOn ? "stats 1000 on: every player character has all stats at 1000"
                    : "stats 1000 off: each character has its own stats back";
            case DebugRow.AutoHeal:
                bool healOn = Toggled(field, view.AutoHeal);
                host.Session.Enqueue(new DebugAutoHeal(healOn) { Tick = tick });
                return healOn ? "auto heal on: every player character is healed 5 times a second" : "auto heal off";
            case DebugRow.InstantMove:
                bool instantOn = Toggled(field, view.InstantMove);
                host.Session.Enqueue(new DebugInstantMove(instantOn) { Tick = tick });
                return instantOn ? "move instantly on: a right click teleports the selected characters" : "move instantly off";
            case DebugRow.OnePunch:
                bool punchOn = Toggled(field, view.OnePunch);
                host.Session.Enqueue(new DebugOnePunch(punchOn) { Tick = tick });
                return punchOn ? "one-punch man mode on: every hit by one of your characters kills" : "one-punch man mode off";
            case DebugRow.NoStumble:
                bool stumbleOff = Toggled(field, view.NoStumble);
                host.Session.Enqueue(new DebugNoStumble(stumbleOff) { Tick = tick });
                return stumbleOff ? "no stumbling on: hits no longer stagger your characters" : "no stumbling off";
            case DebugRow.FastBuild:
                bool buildOn = Toggled(field, view.FastBuild);
                host.Session.Enqueue(new DebugFastBuild(buildOn) { Tick = tick });
                return buildOn ? "1s build on: a build takes a second of work, materials still needed" : "1s build off";
            case DebugRow.FreeBuild:
                bool freeOn = Toggled(field, view.FreeBuild);
                host.Session.Enqueue(new DebugFreeBuild(freeOn) { Tick = tick });
                return freeOn ? "free building on: your sites need no materials" : "free building off";
            case DebugRow.FastCraft:
                bool craftOn = Toggled(field, view.FastCraft);
                host.Session.Enqueue(new DebugFastCraft(craftOn) { Tick = tick });
                return craftOn ? "1s craft on: a craft takes a second of work, materials still needed" : "1s craft off";
            case DebugRow.HideName:
                bool hideOn = Toggled(field, view.HideName);
                host.Session.Enqueue(new DebugHideName(hideOn) { Tick = tick });
                return hideOn ? "player name and your clan's name tags hidden from other players" : "player name shown";
            case DebugRow.ControlNpcs:
                bool npcOn = Toggled(field, view.ControlNpcs);
                host.Session.Enqueue(new DebugControlNpcs(npcOn) { Tick = tick });
                return npcOn ? "control NPCs on: click or box-select any NPC to command it" : "control NPCs off";
        }
        return "";
    }

    /// <summary>
    /// <see cref="DebugApply"/> and, while the game is paused, the one tick that carries out the command it queued, so the menu's values show the change
    /// at once; a running game's next tick takes it.
    /// </summary>
    string DebugApplyNow(DebugRow row, string field, (string? Id, string Name) part = default, Vector3? at = null)
    {
        int queued = host.LocalWorld?.Commands.Count ?? 0;
        string status = DebugApply(row, field, part, at);
        if (host.LocalWorld?.Commands.Count > queued) ApplyWhilePaused();
        return status;
    }

    /// <summary>
    /// The Recruit row's one target: the inspected character (a click on another faction's character shows it in the HUD and
    /// keeps the squad's selection), else the first selected.
    /// </summary>
    static CharacterId InspectedOrFirstSelected(GameHost host)
    {
        var inspected = Inspected(host);
        if (!inspected.IsNone) return inspected;

        var selected = host.Player.AgentOrders.ControlOrderers();
        return selected.Count > 0 ? selected[0] : CharacterId.None;
    }

    /// <summary>
    /// The Recruit row: the target joins the player's faction and active squad, then the debug menu closes and the character editor opens on it
    /// (name and appearance), as a recruit's would.
    /// </summary>
    void RecruitAndEdit()
    {
        var target = InspectedOrFirstSelected(host);
        if (target.IsNone)
        {
            _debugStatus = "select or inspect a character first";
            return;
        }

        _debugStatus = DebugApplyNow(DebugRow.Recruit, "");
        if (DebugFailed || OnServer) return;   // the server's recruit is known only from its message: no editor
        if (!host.Player.CharacterEditor.OpenEditor(EditKind.Recruit, [target]))
        {
            _debugStatus = "the character editor did not open";
            return;
        }

        DebugMenuOpen = false;
    }

    /// <summary>
    /// The Edit characters row: the menu closes and the window opens (it picks its own character; the game's selection is not used).
    /// </summary>
    void OpenCharactersWindow()
    {
        DebugMenuOpen = false;
        host.Player.CharactersWindow.Open();
    }

    /// <summary>
    /// The Items entry: the menu closes and the window opens.
    /// </summary>
    void OpenItemsWindow()
    {
        DebugMenuOpen = false;
        host.Player.ItemsWindow.Open();
    }

    /// <summary>
    /// The Spawn entry: the menu closes and the window opens.
    /// </summary>
    void OpenSpawnWindow()
    {
        DebugMenuOpen = false;
        host.Player.SpawnWindow.Open();
    }

    /// <summary>
    /// The Research entry: the menu closes and the Research cheat window opens.
    /// </summary>
    void OpenResearchWindow()
    {
        DebugMenuOpen = false;
        host.Player.ResearchWindow.Open();
    }

    /// <summary>
    /// The Relations entry: the menu closes and the Faction relations window opens.
    /// </summary>
    void OpenRelationsWindow()
    {
        DebugMenuOpen = false;
        host.Player.RelationsEditor.Open();
    }

    /// <summary>
    /// The console's gigachad mode, the menu's "Gigachad mode (stats 1000)" and "Auto heal" together: <paramref name="field"/> is on / off, or empty to toggle
    /// (on unless both are already on).
    /// </summary>
    internal string DebugGigachadmodeApply(string field)
    {
        DebugFailed = false;
        if (!host.Session.MayCheat) return NotAdmin();

        var view = host.Player.Viewer;
        bool on = Toggled(field, view.StatsTo1000 && view.AutoHeal);
        host.Session.Enqueue(new DebugGigachadmode(on) { Tick = host.Session.CommandTick });
        return on
            ? "gigachadmode on: every player character has all stats 1000 and is healed 5 times a second"
            : "gigachadmode off: each character has its own stats back";
    }

    /// <summary>
    /// Runs one simulation tick while the game is paused, so the command the menu just queued takes effect at once (the menu's values then show it);
    /// nothing while the game runs, whose next tick takes it.
    /// </summary>
    internal void ApplyWhilePaused()
    {
        if (host.Transitions.Covered) return;

        DebugWindowParts.ApplyWhilePaused(host.Session);
    }

    /// <summary>
    /// Sets every stat of the targets to 100 (the console's <c>maxstats</c>).
    /// </summary>
    internal string DebugMaxAll()
    {
        DebugFailed = false;
        if (!host.Session.MayCheat) return NotAdmin();

        var targets = DebugTargets(host);
        if (targets.Length == 0) return DebugFail("select or inspect a character first");
        host.Session.Enqueue(new DebugMaxSkills(targets) { Tick = host.Session.CommandTick });
        return $"every stat 100 for {targets.Length}";
    }

    /// <summary>
    /// Takes <c>--maker x</c>, <c>--model x</c> and <c>--level n</c> out of <paramref name="args"/>; null when none is given.
    /// </summary>
    internal static DebugWeaponGrade? TakeGrade(ref IReadOnlyList<string> args)
    {
        string? maker = null, model = null;
        int? level = null;
        var rest = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (i + 1 < args.Count && args[i].Equals("--maker", StringComparison.OrdinalIgnoreCase))
            {
                maker = args[++i];
            }
            else if (i + 1 < args.Count && args[i].Equals("--model", StringComparison.OrdinalIgnoreCase))
            {
                model = args[++i];
            }
            else if (i + 1 < args.Count && args[i].Equals("--level", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out int n))
            {
                level = n;
                i++;
            }
            else
            {
                rest.Add(args[i]);
            }
        }

        args = rest;
        return maker is null && model is null && level is null ? null : new DebugWeaponGrade(maker, model, level);
    }

    /// <summary>
    /// Puts items on the first selected character (the menu's Give item row; the console's <c>give</c>): the record by name, the quantity 1 to 1000,
    /// the quality 0 to 100.
    /// </summary>
    internal string DebugGive(string name, int quantity, int quality, bool equip = false, DebugWeaponGrade? exact = null)
    {
        DebugFailed = false;
        if (!host.Session.MayCheat) return NotAdmin();

        var selected = host.Player.AgentOrders.ControlOrderers().ToArray();
        if (selected.Length == 0) return DebugFail("select a character first");
        quantity = DebugGiveItem.ClampQuantity(quantity);
        quality = DebugGiveItem.ClampQuality(quality);
        if (DebugRecord(name, character: false) is not { } item) return DebugFail($"no item record matches '{name}'");
        host.Session.Enqueue(new DebugGiveItem(selected[0], item.Id, quantity,
            quality) { Tick = host.Session.CommandTick, Equip = equip, Exact = exact });
        if (host.Scene.Database is { } db && db.Find(item.Id)?.Type == FcsRecordType.Weapon && DebugGiveItem.Grade(db, quality) is { } grade)
            return $"gave {quantity} x {grade.Name} {item.Name} (level {grade.Level})";
        return $"gave {quantity} x {item.Name}{(DebugHasQuality(item.Id) ? $" (quality {quality})" : "")}";
    }

    /// <summary>
    /// Cycles the original search in either direction until the field changes.
    /// </summary>
    void CycleItem(bool reverse)
    {
        string field = DebugFields[_debugRow];
        if (_itemMatches is not { Length: > 0 } || _itemMatches[_itemMatch] != field)
        {
            string name = DebugItemField(field.TrimEnd()).Name;
            string suffix = field[name.Length..];
            var names = host.DevConsoleHost.ConsoleRecordNames(character: false);
            var matches = DevConsoleHost.ConsoleMatch(names, name.Trim());
            _itemMatches = [.. matches.Select(match => match + suffix)];
            if (_itemMatches.Length == 0) return;

            _itemMatch = reverse ? 0 : -1;
        }

        int count = _itemMatches.Length;
        _itemMatch = (_itemMatch + (reverse ? -1 : 1) + count) % count;
        DebugFields[_debugRow] = _itemMatches[_itemMatch];
    }

    /// <summary>
    /// Clears cached Give Item Tab completion matches so the next Tab searches the current field text.
    /// </summary>
    void ClearItemMatches()
    {
        _itemMatches = null;
        _itemMatch = 0;
    }

    /// <summary>
    /// "Katana x5 q80": the name, the quantity (1 without one, at most 1000) and the quality (0 without one, 0 to 100); the suffixes in either order.
    /// </summary>
    static (string Name, int Quantity, int Quality) DebugItemField(string field)
    {
        int quantity = 1, quality = 0;
        for (Match m; (m = Regex.Match(field, @"^(.*?)\s+([x*q])\s*(\d+)$", RegexOptions.IgnoreCase)).Success; field = m.Groups[1].Value)
        {
            int n = int.TryParse(m.Groups[3].Value, CultureInfo.InvariantCulture, out int v) ? v : 0;
            if (m.Groups[2].Value is "q" or "Q") quality = DebugGiveItem.ClampQuality(n);
            else quantity = DebugGiveItem.ClampQuantity(n);
        }
        return (field, quantity, quality);
    }

    /// <summary>
    /// Whether item record <paramref name="record"/> takes a quality.
    /// </summary>
    bool DebugHasQuality(string record) => host.Scene.Database?.Find(record) is { } r && DebugGiveItem.QualityTypes.Contains(r.Type);

    /// <summary>
    /// The character (or item) record a typed name means: its string id, the name exactly, else the shortest name containing it (ignoring case).
    /// </summary>
    internal (string Id, string Name)? DebugRecord(string text, bool character)
    {
        text = text.Trim();
        if (text.Length == 0 || host.Scene.Database is not { } db) return null;
        if (_debugMatches.TryGetValue((character, text), out var cached)) return cached;
        var hit = DebugRecords.Find(db, text, character);
        (string, string)? found = hit is null ? null : (hit.StringId, hit.Name);
        _debugMatches[(character, text)] = found;
        return found;
    }

    /// <summary>
    /// A line of the menu as drawn: its text, whether it is highlighted, whether it is a switch that is on, the row (or category) it belongs to and,
    /// for a line of the open part list, the part's index (-1 otherwise).
    /// </summary>
    readonly record struct MenuLine(string Text, bool Highlight, bool On, int Row, int Part);

    /// <summary>
    /// The menu's lines as last drawn, with their rectangles; a click hit-tests them.
    /// </summary>
    readonly List<(MenuLine Line, Vector4 Rect)> _drawnLines = [];

    /// <summary>
    /// The category view's "back" button's rectangle as last drawn (a click on it goes back to the categories); null at the categories.
    /// </summary>
    Vector4? _backButton;

    /// <summary>
    /// The panel's rectangle as last drawn (x0, y0, x1, y1); a click outside it is not the menu's.
    /// </summary>
    Vector4? _panelRect;

    /// <summary>
    /// Draws the menu at <paramref name="top"/> (on the left, or at the right with <paramref name="atRight"/>): at the categories their titles with how
    /// many switches inside are on, in a category its rows (scrolled to the highlighted one) with a back button, the selection, camera target and money,
    /// the hint with <paramref name="close"/> and the status. <paramref name="scale"/> is the framebuffer's pixels per point (2 on a Retina display):
    /// the text and every size in the menu grow with it.
    /// </summary>
    internal void DrawDebugMenu(DebugOverlay o, int width, int height, float top, string close = "F10", bool atRight = false, float scale = 1,
        DebugOverlay.OverlayPass? pass = null)
    {
        if (OnTitle)
        {
            _titleScenes.Draw(o, width, height, top, close, atRight, scale, pass);
            return;
        }

        if (_login.Shown)
        {
            _login.Draw(o, width, height, top, close, atRight, scale, pass);
            return;
        }

        var view = host.Player.Viewer;
        var here = host.Session.Camera.Current.Target;
        var lines = new List<MenuLine>();
        var onNames = new List<string>();
        host.Modding.EnsureDebugFields();
        DebugMenuAddLines(view, lines, onNames);
        var categories = DebugCategories();
        bool root = _category < 0 || _category >= categories.Length;
        int selected = host.Player.AgentOrders.ControlOrderers().Count;
        string info = $"{selected} selected   here {here.X:0}, {here.Z:0}   money c.{view.Money.ToString("N0", CultureInfo.InvariantCulture)}";
        string pickKind = (DebugRow)_debugRow switch
        {
            DebugRow.ClearBounties => "a faction",
            DebugRow.RemoveLimb => "a limb",
            DebugRow.Weather => "a weather",
            _ => "a part",
        };
        string hint = root
            ? $"Up/Down or click pick   Enter open   Esc/{close} close"
            : DebugParts is null
                ? "Up/Down or click pick   type to edit   Enter apply   Esc back"
                : $"Up/Down or click pick {pickKind}   "
                    + $"{((DebugRow)_debugRow == DebugRow.Damage ? "type the damage   " : "")}Enter apply   Esc back";
        var dim = new Vector4(0.7f, 0.75f, 0.8f, 1);
        float pad = 10 * scale, y0 = top + 16 * scale, charWidth = o.CharWidth * scale, lineHeight = o.LineHeight * scale;
        int chars = Math.Max(lines.Count > 0 ? lines.Max(l => l.Text.Length) : 0, Math.Max(info.Length, Math.Max(hint.Length, 30)));
        // The title names the open category, or, in one, every switch that is on (cut with "+N more" to the panel's width).
        string title = root ? $"Debug   ({close} closes)" : $"Debug > {categories[_category].Title}   ({close} closes)";
        if (onNames.Count > 0) title = DebugOnSummary(title, onNames, chars);
        chars = Math.Max(chars, title.Length);
        var status = WrapStatus(_debugStatus, chars, 3);
        float w = chars * charWidth + 2 * pad;
        // The list scrolls when the screen is too low for all of it: the window of lines keeps the highlighted one in view.
        int room = (int)((height - y0 - 4 * pad) / lineHeight) - (root ? 6 : 7);
        int first = 0, count = lines.Count;
        if (count > room && room > 4)
        {
            int at = Math.Max(0, lines.FindIndex(l => l.Highlight));
            first = Math.Clamp(at - room / 2, 0, count - room);
            count = room;
        }
        float h = (count + 5 + (root ? 0 : 1) + status.Count) * lineHeight + 2 * pad;
        float x0 = atRight ? Math.Max(8 * scale, width - w - 16 * scale) : 16 * scale;
        o.Rect(x0, y0, x0 + w, y0 + h, DebugOverlay.PanelColour);
        _panelRect = new Vector4(x0, y0, x0 + w, y0 + h);
        float y = y0 + pad;
        o.TextScaled(title, x0 + pad, y, onNames.Count > 0 ? DebugOnText : DebugOverlay.TextColour, scale);
        y += 1.5f * lineHeight;
        _drawnLines.Clear();
        for (int i = first; i < first + count; i++, y += lineHeight)
        {
            var line = lines[i];
            var (text, highlight, on, _, _) = line;
            if (on) o.Rect(x0 + 4 * scale, y, x0 + w - 4 * scale, y + lineHeight, DebugOnTint);
            if (highlight) o.Rect(x0 + 4 * scale, y, x0 + w - 4 * scale, y + lineHeight, new Vector4(0.25f, 0.4f, 0.65f, 0.6f));
            var rect = new Vector4(x0 + 4 * scale, y, x0 + w - 4 * scale, y + lineHeight);
            DrawHover(o, rect, host.Player.Mouse);
            _drawnLines.Add((line, rect));
            // A switch that is on: green text, a green tint behind and a '*' in the marker column (the cursor's '>' wins on the current row).
            if (!root && on && !highlight && text.StartsWith("  ", StringComparison.Ordinal)) text = "* " + text[2..];
            o.TextScaled(text, x0 + pad, y, on ? DebugOnText : DebugOverlay.TextColour, scale);
        }
        y += 0.5f * lineHeight;
        o.TextScaled(info, x0 + pad, y, dim, scale);
        y += lineHeight;
        _backButton = root ? null : DrawBackButton(o, x0 + pad, y, scale, host.Player.Mouse);
        if (!root) y += lineHeight;
        o.TextScaled(hint, x0 + pad, y, dim, scale);
        for (int k = 0; k < status.Count; k++)
            o.TextScaled(status[k], x0 + pad, y + (1 + k) * lineHeight, new Vector4(1f, 0.9f, 0.4f, 1), scale);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies on the menu as last drawn (the open sub-view's panel while one is open): a click there is the menu's, one
    /// anywhere else is the interface's and the world's.
    /// </summary>
    internal bool DebugMenuContains(Vector2 at)
    {
        if (OnTitle) return _titleScenes.Contains(at);
        if (_login.Shown) return _login.Contains(at);
        return _panelRect is { } rect && Inside(rect, at);
    }

    /// <summary>
    /// A left click on the menu: at the categories a category is opened; in one, the back button goes back as Esc does, a row is picked and, unless it
    /// takes typed text, applied as Enter does (a row with a field is only picked), and a line of the open part list is picked and applied. The caller
    /// checks <see cref="DebugMenuContains"/> first, so a click outside the menu never reaches it.
    /// </summary>
    internal void DebugMenuClick(Vector2 at)
    {
        if (OnTitle)
        {
            _titleScenes.Click(at);
            return;
        }

        host.Modding.EnsureDebugFields();
        if (_login.Shown) return;   // the login has nothing to click

        if (_backButton is { } back && Inside(back, at))
        {
            CloseCategory();
            return;
        }

        foreach (var (line, rect) in _drawnLines)
        {
            if (!Inside(rect, at)) continue;
            if (DebugAtCategories)
            {
                _categoryCursor = line.Row;
                OpenCategory(line.Row);
                return;
            }

            if (line.Part >= 0 && DebugParts is { } parts)
            {
                _debugPart = Math.Min(line.Part, parts.Length - 1);
                DebugMenuKey(EngineKey.Enter);
                return;
            }

            bool partsOpen = DebugParts is not null;
            DebugParts = null;
            _debugRow = line.Row;
            if (partsOpen) return;   // a click on a row leaves the open part list
            if (!DebugHasField(_debugRow)) DebugMenuKey(EngineKey.Enter);
            return;
        }
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies in <paramref name="rect"/> (x0, y0, x1, y1).
    /// </summary>
    internal static bool Inside(Vector4 rect, Vector2 at) => at.X >= rect.X && at.X <= rect.Z && at.Y >= rect.Y && at.Y <= rect.W;

    /// <summary>
    /// The menu's lines: at the categories one per category (with how many of its switches are on), in a category one per row (with its value and
    /// whether it is on) and the part list of the row picking one; <paramref name="onNames"/> collects the switches that are on.
    /// </summary>
    void DebugMenuAddLines(Simulation.Player.SeatView view, List<MenuLine> lines, List<string> onNames)
    {
        var categories = DebugCategories();
        if (_category < 0 || _category >= categories.Length)
        {
            for (int c = 0; c < categories.Length; c++)
            {
                bool current = c == _categoryCursor;
                int active = DebugActiveCount(categories[c], view);
                string value = categories[c].Open is not null ? "Enter: open the window" : active > 0 ? $"{active} active" : "";
                lines.Add(new((current ? "> " : "  ") + DebugCategoryColumns(categories[c].Title, value), current, active > 0, c, -1));
            }
            return;
        }

        foreach (int i in DebugLayout())
        {
            bool current = i == _debugRow;
            string mark = current && DebugParts is null ? "> " : "  ";
            if (DebugIsTool(i))
            {
                var tool = DebugTools[i - host.Modding.DebugRowCount];
                string state = tool.State();
                bool toolOn = tool.Step is null && (tool.IsSwitch ? state == "on" : state is not ("" or "off"));
                if (toolOn) onNames.Add(DebugShortName(tool.Label));
                lines.Add(new(mark + DebugColumns(tool.Label, tool.Key, state), current && DebugParts is null, toolOn, i, -1));
                continue;
            }
            string value = DebugRowValue(i, current, view, out bool rowOn);
            if (rowOn)
            {
                onNames.Add(DebugShortName(host.Modding.DebugLabel(i))
                    + ((DebugRow)i == DebugRow.DamageMultiplier && i < DebugLabels.Length
                        ? $" x{host.PopData?.BodyOptions.GlobalDamageMultiplier ?? 1:0.##}"
                        : ""));
            }
            string label = i == (int)DebugRow.SetHunger ? Tr("Set hunger (1-300)") : host.Modding.DebugLabel(i);
            string text = mark + DebugColumns(label, "", value);
            lines.Add(new(text, current && DebugParts is null, rowOn, i, -1));
            if (DebugPicksPart(i) && current && DebugParts is { } parts)
            {
                for (int k = 0; k < parts.Length; k++)
                {
                    bool activePart = (DebugRow)i == DebugRow.Weather && IsActiveWeatherPart(parts[k].Id);
                    lines.Add(new((k == _debugPart ? "    > " : "      ") + parts[k].Name, k == _debugPart, activePart, i, k));
                }
            }
        }
    }

    /// <summary>
    /// How many of a category's rows are switches that are on.
    /// </summary>
    int DebugActiveCount(DebugCategory category, Simulation.Player.SeatView view)
    {
        int count = 0;
        foreach (int row in category.Rows)
        {
            if (DebugRowOn(row, view)) count++;
        }

        return count;
    }

    /// <summary>
    /// Whether row <paramref name="i"/> is a switch that is on (a cheat's live state, or a tool's).
    /// </summary>
    bool DebugRowOn(int i, Simulation.Player.SeatView view)
    {
        if (DebugIsTool(i))
        {
            var tool = DebugTools[i - host.Modding.DebugRowCount];
            string state = tool.State();
            return tool.Step is null && (tool.IsSwitch ? state == "on" : state is not ("" or "off"));
        }

        DebugRowValue(i, false, view, out bool on);
        return on;
    }

    /// <summary>
    /// A row's value column: its typed field (with the record it matches), its live state, or how to pick a part; <paramref name="rowOn"/>:
    /// the row is a switch that is on.
    /// </summary>
    string DebugRowValue(int i, bool current, Simulation.Player.SeatView view, out bool rowOn)
    {
        string value = "";
        rowOn = false;
        if (DebugHasField(i))
        {
            string field = DebugFields[i];
            value = field + (current ? "_" : "");
            if (i < DebugLabels.Length && (DebugRow)i is DebugRow.SpawnNpc or DebugRow.GiveItem && field.Trim().Length > 0)
            {
                value += DebugRecord((DebugRow)i == DebugRow.GiveItem ? DebugItemField(field.Trim()).Name : field,
                    (DebugRow)i == DebugRow.SpawnNpc)
                    is { } r
                    ? $"   -> {r.Name}"
                    : "   -> no match";
            }
        }
        if (i < DebugLabels.Length)
        {
            switch ((DebugRow)i)
            {
                case DebugRow.DamageMultiplier when !OnServer:   // the server's multiplier is not on the client
                    float multiplier = host.PopData?.BodyOptions.GlobalDamageMultiplier ?? 1;
                    value += $"   now x{multiplier:0.##}";
                    rowOn = multiplier != 1;
                    break;
                case DebugRow.ForceHits:
                    value = host.PopData?.BodyOptions.ForcedHitPart?.Name ?? "off";
                    rowOn = host.PopData?.BodyOptions.ForcedHitPart is not null;
                    break;
                case DebugRow.ExplodeLevel:
                    value = $"{_explodeLevel} {ExplodeLevels.Names[_explodeLevel - 1]}";
                    rowOn = _explodeLevel != ExplodeLevels.Normal;
                    break;
                case DebugRow.StatsTo1000:
                    value = OnOff(view.StatsTo1000);
                    rowOn = view.StatsTo1000;
                    break;
                case DebugRow.AutoHeal:
                    value = OnOff(view.AutoHeal);
                    rowOn = view.AutoHeal;
                    break;
                case DebugRow.InstantMove:
                    value = OnOff(view.InstantMove);
                    rowOn = view.InstantMove;
                    break;
                case DebugRow.OnePunch:
                    value = OnOff(view.OnePunch);
                    rowOn = view.OnePunch;
                    break;
                case DebugRow.NoStumble:
                    value = OnOff(view.NoStumble);
                    rowOn = view.NoStumble;
                    break;
                case DebugRow.FastBuild:
                    value = OnOff(view.FastBuild);
                    rowOn = view.FastBuild;
                    break;
                case DebugRow.FreeBuild:
                    value = OnOff(view.FreeBuild);
                    rowOn = view.FreeBuild;
                    break;
                case DebugRow.FastCraft:
                    value = OnOff(view.FastCraft);
                    rowOn = view.FastCraft;
                    break;
                case DebugRow.IncludePlayerCorpses:
                    value = OnOff(_includePlayerCorpses);
                    rowOn = _includePlayerCorpses;
                    break;
                case DebugRow.HideName:
                    value = OnOff(view.HideName);
                    rowOn = view.HideName;
                    break;
                case DebugRow.ControlNpcs:
                    value = OnOff(view.ControlNpcs);
                    rowOn = view.ControlNpcs;
                    break;
                case DebugRow.Recruit:
                    value = OnServer ? "Enter: recruit" : "Enter: recruit and edit";
                    break;
                case DebugRow.ExplodeClick:
                    rowOn = ExplodeClickOn;
                    value = ExplodeClickOn ? $"on{(_explodeClickArgs.Length > 0 ? ", " + _explodeClickArgs : "")}" : "off";
                    break;
                case DebugRow.HealAreaClick:
                    rowOn = HealClickOn;
                    value = HealClickOn
                        ? string.Create(CultureInfo.InvariantCulture, $"on, {_healClickRadius:0.#} m{(_healClickLimbs ? ", limbs" : "")}")
                        : "off";
                    break;
                case DebugRow.Guard:
                    rowOn = view.Guard;
                    value = view.Guard ? $"on, {view.GuardRadius:0.#} m{(view.GuardAnimals ? ", animals" : "")}" : "off";
                    break;
                case DebugRow.Weather:
                    value = CurrentWeatherText(out rowOn);
                    break;
            }
        }
        if (DebugPicksPart(i) && current && DebugParts is null)
        {
            value += (value.Length > 0 ? "   " : "")
                + ((DebugRow)i switch
                {
                    DebugRow.ClearBounties => "Enter/Right: pick the faction",
                    DebugRow.RemoveLimb => "Enter/Right: pick the limb",
                    DebugRow.Weather => "Enter/Right: pick the weather",
                    _ => "Enter/Right: pick the body part",
                });
        }
        return value;
    }

    /// <summary>
    /// Word-wraps <paramref name="text"/> to <paramref name="width"/> characters, at most <paramref name="maxLines"/> lines; the last one ends in
    /// "..." when text was left out.
    /// </summary>
    static List<string> WrapStatus(string text, int width, int maxLines)
    {
        var lines = new List<string>();
        var current = "";
        bool cut = false;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var w = word.Length > width ? word[..Math.Max(1, width)] : word;
            if (current.Length > 0 && current.Length + 1 + w.Length > width)
            {
                lines.Add(current);
                current = "";
                if (lines.Count == maxLines)
                {
                    cut = true;
                    break;
                }
            }
            current = current.Length == 0 ? w : current + " " + w;
        }
        if (!cut && current.Length > 0) lines.Add(current);
        if (cut)
        {
            var last = lines[^1];
            lines[^1] = (last.Length + 3 > width ? last[..Math.Max(0, width - 3)] : last) + "...";
        }
        return lines;
    }

    /// <summary>
    /// A switch that is on: its text colour (green) and the row's background tint.
    /// </summary>
    static readonly Vector4 DebugOnText = new(0.45f, 1f, 0.5f, 1), DebugOnTint = new(0.1f, 0.5f, 0.15f, 0.35f);

    /// <summary>
    /// A small clickable button's background (the sub-views' "back").
    /// </summary>
    internal static readonly Vector4 ButtonColour = new(0.3f, 0.45f, 0.7f, 0.85f);

    /// <summary>
    /// Draws the sub-views' "back" button at <paramref name="x"/>, <paramref name="y"/> (a click on it steps back, as Esc does); returns its rectangle.
    /// </summary>
    internal static Vector4 DrawBackButton(DebugOverlay o, float x, float y, float scale, Vector2 pointer)
    {
        float pad = 6 * scale, width = 4 * o.CharWidth * scale + 2 * pad, height = o.LineHeight * scale;
        var rect = new Vector4(x, y, x + width, y + height);
        o.Rect(x, y, x + width, y + height, Inside(rect, pointer) ? ButtonHoverColour : ButtonColour);
        o.TextScaled("back", x + pad, y, DebugOverlay.TextColour, scale);
        return rect;
    }

    /// <summary>
    /// The back button's background while the pointer is on it.
    /// </summary>
    internal static readonly Vector4 ButtonHoverColour = new(0.42f, 0.6f, 0.9f, 0.95f);

    /// <summary>
    /// The tint behind a clickable line while the pointer is on it, so the menus show what a click would pick.
    /// </summary>
    internal static readonly Vector4 HoverColour = new(1, 1, 1, 0.12f);

    /// <summary>
    /// Tints <paramref name="rect"/> with <see cref="HoverColour"/> when <paramref name="pointer"/> lies on it.
    /// </summary>
    internal static void DrawHover(DebugOverlay o, Vector4 rect, Vector2 pointer)
    {
        if (Inside(rect, pointer)) o.Rect(rect.X, rect.Y, rect.Z, rect.W, HoverColour);
    }

    /// <summary>
    /// A row label without its hint: "Guard (kill + heal in radius)" is "Guard", "Teleport on map..." is "Teleport on map".
    /// </summary>
    static string DebugShortName(string label)
    {
        label = label.Trim();
        int paren = label.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) label = label[..paren];
        return label.TrimEnd('.').Trim();
    }

    /// <summary>
    /// The title with " ON: a, b" appended; when it does not fit <paramref name="maxChars"/>, the names that fit then "+N more".
    /// </summary>
    static string DebugOnSummary(string title, List<string> names, int maxChars)
    {
        string head = title + "  ON: ";
        for (int shown = names.Count; shown >= 0; shown--)
        {
            string text = head + string.Join(", ", names.Take(shown));
            if (shown < names.Count) text += (shown > 0 ? ", " : "") + $"+{names.Count - shown} more";
            if (text.Length <= maxChars || shown == 0) return text;
        }
        return head;
    }

    /// <summary>
    /// One menu line after its 2-character marker: label, key hint and value, each in its own column so every value starts at the same place.
    /// </summary>
    static string DebugColumns(string label, string key, string value) => $"{label,-DebugLabelWidth} {key,-DebugKeyWidth} {value}".TrimEnd();

    /// <summary>
    /// A category line after its 2-character marker: the title, then how many of its switches are on, in a narrower column than the rows'.
    /// </summary>
    static string DebugCategoryColumns(string title, string value) => value.Length > 0 ? $"{title,-18} {value}" : title;

    /// <summary>
    /// The pick & collision inspector's menu (Meitou only, docs/viewer.md "Pick & collision inspector"). The F10 debug menu's Tools row opens it; it
    /// works like the F10 menu: Up/Down pick a row, Enter or Space switch it, Esc or Enter on Close closes, and while it is open it takes every key.
    /// What was switched on stays on after it closes, so the camera can fly about with the hulls drawn. Its rows' labels.
    /// </summary>
    static readonly string[] InspectorLabels =
    [
        "Info panel (under the cursor, what a click selects)",
        "Pick hull (what a click is tested against)",
        "Collision shapes (each shape's own hull)",
        "Collision mesh (the real triangles, selected building)",
        "Navmesh (off / Meitou's / original / both)",
        "Close",
    ];

    /// <summary>
    /// The inspector's menu is open.
    /// </summary>
    internal bool InspectorMenuOpen;

    /// <summary>
    /// The highlighted row.
    /// </summary>
    int _inspectorRow;

    /// <summary>
    /// Whether inspector switch <paramref name="row"/> (0 to 3) is on.
    /// </summary>
    bool InspectorValue(int row) => row switch
    {
        0 => host.Player.Inspector.InspectorPanel,
        1 => host.Player.Inspector.InspectorHull,
        2 => host.Player.Inspector.InspectorShapes,
        3 => host.Player.Inspector.InspectorMesh,
        _ => false,
    };

    /// <summary>
    /// A key while the inspector's menu is open: Esc closes, Up and Down walk the rows, Enter, Space, Left and Right switch the highlighted one.
    /// </summary>
    internal void InspectorMenuKey(EngineKey key)
    {
        switch (key)
        {
            case EngineKey.Escape:
                InspectorMenuOpen = false;
                break;
            case EngineKey.Up:
                _inspectorRow = (_inspectorRow + InspectorLabels.Length - 1) % InspectorLabels.Length;
                break;
            case EngineKey.Down:
                _inspectorRow = (_inspectorRow + 1) % InspectorLabels.Length;
                break;
            case EngineKey.Enter or EngineKey.Space or EngineKey.Left or EngineKey.Right:
                InspectorSwitch(_inspectorRow);
                break;
        }
    }

    /// <summary>
    /// Switches row <paramref name="row"/>: one of the four views, the navmesh view's next step, or Close; the inspector is told.
    /// </summary>
    void InspectorSwitch(int row)
    {
        switch (row)
        {
            case 0:
                host.Player.Inspector.InspectorPanel = !host.Player.Inspector.InspectorPanel;
                break;
            case 1:
                host.Player.Inspector.InspectorHull = !host.Player.Inspector.InspectorHull;
                break;
            case 2:
                host.Player.Inspector.InspectorShapes = !host.Player.Inspector.InspectorShapes;
                break;
            case 3:
                host.Player.Inspector.InspectorMesh = !host.Player.Inspector.InspectorMesh;
                break;
            case 4:
                host.DebugOverlays.ToggleNavOverlay();
                break;
            default:
                InspectorMenuOpen = false;
                break;
        }
        host.Player.Inspector.InspectorChanged();
    }

    /// <summary>
    /// Draws the inspector's menu at <paramref name="top"/>: each row with its state, the highlighted one marked, and the key hint
    /// (<paramref name="scale"/> and <paramref name="pass"/> as for <see cref="DrawDebugMenu"/>).
    /// </summary>
    internal void DrawInspectorMenu(DebugOverlay o, int width, int height, float top, float scale = 1, DebugOverlay.OverlayPass? pass = null)
    {
        var lines = new List<string>();
        for (int i = 0; i < InspectorLabels.Length; i++)
        {
            string state = i < 4 ? (InspectorValue(i) ? "[x] " : "[ ] ")
                : i == 4 ? $"[{host.DebugOverlays.NavViewMode.ToString().ToLowerInvariant()}] "
                : "    ";
            lines.Add((i == _inspectorRow ? "> " : "  ") + state + InspectorLabels[i]);
        }
        const string hint = "Up/Down pick   Enter/Space switch   Esc close (switches stay on)";
        var dim = new Vector4(0.7f, 0.75f, 0.8f, 1);
        float pad = 10 * scale, x0 = 16 * scale, y0 = top + 16 * scale, lineHeight = o.LineHeight * scale;
        int chars = Math.Max(lines.Max(l => l.Length), hint.Length);
        float w = chars * o.CharWidth * scale + 2 * pad, h = (lines.Count + 4) * lineHeight + 2 * pad;
        o.Rect(x0, y0, x0 + w, y0 + h, DebugOverlay.PanelColour);
        float y = y0 + pad;
        o.TextScaled("Pick & collision inspector", x0 + pad, y, DebugOverlay.TextColour, scale);
        y += 1.5f * lineHeight;
        for (int i = 0; i < lines.Count; i++, y += lineHeight)
        {
            if (i == _inspectorRow)
                o.Rect(x0 + 4 * scale, y, x0 + w - 4 * scale, y + lineHeight, new Vector4(0.25f, 0.4f, 0.65f, 0.6f));
            o.TextScaled(lines[i], x0 + pad, y, DebugOverlay.TextColour, scale);
        }
        o.TextScaled(hint, x0 + pad, y + 0.5f * lineHeight, dim, scale);
        o.Flush(width, height, null, pass);
    }
}
