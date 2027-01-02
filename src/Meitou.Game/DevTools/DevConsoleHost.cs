using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Game.DevTools.Agents;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;
using SilkKey = Silk.NET.Input.Key;

namespace Meitou.Game.DevTools;

/// <summary>
/// The dev console (Meitou only; docs/game/ui-input.md "Dev console"): Insert or Ctrl+` opens a panel over the top of the screen with an input line;
/// while open it takes every key, as the debug menu does. Commands that change the world enqueue <see cref="DebugCommand"/>s like the menu's cheats,
/// so they apply between ticks; the text side is <see cref="DevTools.DevConsole"/>.
/// </summary>
sealed class DevConsoleHost(GameHost host)
{
    /// <summary>
    /// The console's text side: input, scrollback and commands.
    /// </summary>
    internal readonly DevConsole DevConsole = new();

    /// <summary>
    /// The <c>version --say</c> bubble waiting for its moment: the speaker picked when the command was typed, the text, and the
    /// <see cref="Stopwatch"/> timestamp it is due at.
    /// </summary>
    (long DueTimestamp, CharacterId Speaker, string Text)? _pendingVersionSay;

    /// <summary>
    /// Once per frame (also while the console is open): enqueues the pending <c>version --say</c> bubble when it is due; dropped when no game is
    /// loaded, silently skipped when the speaker is gone or dead.
    /// </summary>
    internal void PumpPendingSay()
    {
        if (_pendingVersionSay is not { } pending) return;
        if (host.Transitions.Covered || host.Player.TitleOpen)
        {
            _pendingVersionSay = null;
            return;
        }

        if (Stopwatch.GetTimestamp() < pending.DueTimestamp) return;
        _pendingVersionSay = null;
        if (host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == pending.Speaker) is not { } speaker || speaker.Body is { Dead: true })
            return;
        host.Session.Enqueue(new DebugSay(pending.Speaker, pending.Text) { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// The console that ran <c>explode</c> and waits for its result line (see <see cref="WorldNews.Pump"/>).
    /// </summary>
    internal DevConsole? ExplodeAsker;

    /// <summary>
    /// The record names the completion offers, by whether characters (else items) are meant; listed once.
    /// </summary>
    readonly Dictionary<bool, List<string>> _consoleNames = [];

    /// <summary>
    /// The console's commands are registered.
    /// </summary>
    internal bool ConsoleRegistered;

    /// <summary>
    /// The pointer in framebuffer pixels as of the last frame, for the commands that mean the point under the cursor.
    /// </summary>
    internal Vector2 ConsolePointer;

    /// <summary>
    /// --headless: the pointer the control channel's <c>mouse</c> command gave, in screen pixels (null until it does); a window's pointer is read
    /// from the window instead.
    /// </summary>
    internal Vector2? HeadlessMouse;

    /// <summary>
    /// The control channel's <c>click</c>: steps the interactive loop plays one per frame ('m' move, 'i' idle, 'd' press, 'u' release; right button;
    /// pixel).
    /// </summary>
    internal readonly Queue<(char Kind, bool Right, Vector2 At)> PointerSteps = new();

    /// <summary>
    /// The control channel's <c>quit</c>: the interactive loop ends at its next pass (saves the settings, disposes as on any exit).
    /// </summary>
    internal bool ControlQuit;

    /// <summary>
    /// The console is open.
    /// </summary>
    internal bool ConsoleOpen => DevConsole.Open;

    /// <summary>
    /// Whether <paramref name="binding"/> with <paramref name="held"/> matches the developer console shortcut
    /// (<see cref="InputAction.ToggleConsole"/>, default Insert or Ctrl+`).
    /// </summary>
    internal bool IsConsoleToggle(Host.Input.Binding binding, Host.Input.KeyModifiers held) =>
        host.Session.Bindings.Matches(Host.Input.InputAction.ToggleConsole, binding, held);

    /// <summary>
    /// Opens or closes the console (registering its commands on first use); opening it closes the debug menu.
    /// </summary>
    internal void ToggleConsole()
    {
        if (!ConsoleRegistered) RegisterConsoleCommands();
        DevConsole.Open = !DevConsole.Open;
        if (DevConsole.Open) host.DebugMenu.DebugMenuOpen = false;
    }

    /// <summary>
    /// A key pressed while the console is open (the toggle key is handled by the caller). <paramref name="editModifier"/>: the host's own
    /// editing modifier is held (macOS: Command), which counts as Ctrl here.
    /// </summary>
    internal void ConsoleKey(Silk.NET.Input.IKeyboard keyboard, SilkKey key, bool editModifier = false)
    {
        bool ctrl = editModifier || keyboard.IsKeyPressed(SilkKey.ControlLeft) || keyboard.IsKeyPressed(SilkKey.ControlRight);
        switch (key)
        {
            case SilkKey.Escape:
                DevConsole.Open = false;
                break;
            case SilkKey.Enter or SilkKey.KeypadEnter:
                DevConsole.Submit();
                break;
            case SilkKey.Backspace:
                DevConsole.Backspace();
                break;
            case SilkKey.Delete:
                DevConsole.Delete();
                break;
            case SilkKey.Left:
                DevConsole.MoveCaret(DevConsole.Caret - 1);
                break;
            case SilkKey.Right:
                DevConsole.MoveCaret(DevConsole.Caret + 1);
                break;
            case SilkKey.Home:
                DevConsole.MoveCaret(0);
                break;
            case SilkKey.End:
                DevConsole.MoveCaret(DevConsole.Input.Length);
                break;
            case SilkKey.Up:
                DevConsole.HistoryStep(-1);
                break;
            case SilkKey.Down:
                DevConsole.HistoryStep(1);
                break;
            case SilkKey.Tab:
                DevConsole.Complete();
                break;
            case SilkKey.PageUp:
                DevConsole.Scroll += 8;
                break;
            case SilkKey.PageDown:
                DevConsole.Scroll = Math.Max(0, DevConsole.Scroll - 8);
                break;
            case SilkKey.V when ctrl && keyboard.ClipboardText is { } pasted: DevConsole.Paste(pasted);
            break;
        }
    }

    /// <summary>
    /// Draws the console over the top of the screen: the scrollback, the input line with its caret. <paramref name="scale"/> is the
    /// framebuffer's pixels per point (2 on a Retina display), <paramref name="pass"/> the overlay pass that collects the draw (null: drawn at once).
    /// </summary>
    internal void DrawConsole(DebugOverlay o, int width, int height, float scale = 1, DebugOverlay.OverlayPass? pass = null)
    {
        float pad = 10 * scale, lineH = o.LineHeight * scale;
        int rows = Math.Max(4, (int)(height * 0.42f / lineH));
        float panelH = (rows + 1) * lineH + 3 * pad;
        o.Rect(0, 0, width, panelH, new Vector4(0.03f, 0.04f, 0.06f, 0.88f));
        o.Rect(0, panelH, width, panelH + 2 * scale, new Vector4(0.25f, 0.4f, 0.65f, 1));

        var visual = ConsoleVisualLines(o, width - 2 * pad, scale);
        int maxScroll = Math.Max(0, visual.Count - rows);
        DevConsole.Scroll = Math.Min(DevConsole.Scroll, maxScroll);
        int last = visual.Count - DevConsole.Scroll;
        float y = pad;
        for (int i = Math.Max(0, last - rows); i < last; i++, y += lineH)
        {
            var colour = visual[i].Kind switch
            {
                DevConsole.Kind.Input => new Vector4(0.55f, 0.8f, 1f, 1),
                DevConsole.Kind.Error => new Vector4(1f, 0.45f, 0.4f, 1),
                _ => DebugOverlay.TextColour,
            };
            o.TextScaled(visual[i].Text, pad, y, colour, scale);
        }
        if (DevConsole.Scroll > 0)
        {
            o.TextScaled($"[{DevConsole.Scroll} more below: PageDown]", width - pad - o.CharWidth * scale * 28, pad,
                new Vector4(0.7f, 0.75f, 0.8f, 1), scale);
        }

        DrawConsoleInput(o, width, pad + pad + rows * lineH, scale);
        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// The scrollback's visual lines, newest last: each entry wrapped to <paramref name="width"/> pixels, the continuation indented.
    /// </summary>
    List<(string Text, DevConsole.Kind Kind)> ConsoleVisualLines(DebugOverlay o, float width, float scale)
    {
        var visual = new List<(string Text, DevConsole.Kind Kind)>();
        foreach (var line in DevConsole.Lines)
        {
            string prefix = line.Kind == DevConsole.Kind.Input ? "> " : "";
            var wrapped = o.WrapText(prefix + line.Text, width, scale);
            for (int i = 0; i < wrapped.Count; i++) visual.Add((i == 0 ? wrapped[i] : "  " + wrapped[i], line.Kind));
        }
        return visual;
    }

    /// <summary>
    /// The input line at <paramref name="inputY"/>: the typed text and the blinking caret.
    /// </summary>
    void DrawConsoleInput(DebugOverlay o, int width, float inputY, float scale)
    {
        float pad = 10 * scale, lineH = o.LineHeight * scale;
        o.Rect(pad / 2, inputY - 2 * scale, width - pad / 2, inputY + lineH + 2 * scale, new Vector4(0.12f, 0.16f, 0.24f, 0.9f));
        string prompt = "> ";
        o.TextScaled(prompt + DevConsole.Input, pad, inputY, DebugOverlay.TextColour, scale);
        if (Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 2) % 2 == 0)
        {
            float caretX = pad + (prompt.Length + DevConsole.Caret) * o.CharWidth * scale;
            o.Rect(caretX, inputY, caretX + 2 * scale, inputY + lineH, DebugOverlay.TextColour);
        }
    }

    // ---- commands

    /// <summary>
    /// The world point under the cursor (terrain, a floor or a wall top, as a move order picks it), else null.
    /// </summary>
    Vector3? ConsoleCursorPoint() => host.Player.Ray(ConsolePointer) is { } ray ? host.Player.Picking.MoveHit(ray.Origin, ray.Direction) : null;

    /// <summary>
    /// Names of the character or item records, sorted, for Tab completion.
    /// </summary>
    internal List<string> ConsoleRecordNames(bool character)
    {
        if (_consoleNames.TryGetValue(character, out var cached)) return cached;
        bool Fits(FcsRecordType t) => character ? t is FcsRecordType.Character or FcsRecordType.AnimalCharacter : DebugGiveItem.ItemTypes.Contains(t);
        var names = host.Scene.Database is { } db
            ? db.Records.Values.Where(r => Fits(r.Type)
            && r.Name.Length > 0).Select(r => r.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
        return _consoleNames[character] = names;
    }

    /// <summary>
    /// The names starting with <paramref name="typed"/>; when none does, those containing it (all for empty text).
    /// </summary>
    internal static IEnumerable<string> ConsoleMatch(IEnumerable<string> names, string typed)
    {
        var all = names as IReadOnlyCollection<string> ?? [.. names];
        var starts = all.Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        return starts.Count > 0 || typed.Length == 0 ? starts.Count > 0 ? starts : all : all.Where(n => n.Contains(typed,
            StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The town a typed number or name means (<see cref="TownReport.Find"/>: a placed town or a player outpost); null when none or no world is
    /// loaded. Its position is the town's centre.
    /// </summary>
    TownEntry? ConsoleTown(string typed, out List<string> others)
    {
        others = [];
        if (host.Transitions.Covered || host.Player.TitleOpen || host.LocalWorld is not { } world) return null;

        return TownReport.Find(world, host.PopData, typed, out others);
    }

    /// <summary>
    /// Edit distance between two command names (for the "close names" hint of help).
    /// </summary>
    static int HelpDistance(string a, string b) => DevConsole.EditDistance(a, b);

    /// <summary>
    /// Argument completion for the commands the control-side registration helpers add (they take no completer): character ids from the live world,
    /// carried items, flag values. Any word starting with a dash completes the command's own flags (DevConsole.Complete).
    /// </summary>
    void RegisterConsoleCompletions()
    {
        var c = DevConsole;
        IEnumerable<string> Starting(IEnumerable<string> names, string typed) =>
            names.Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase));
        IEnumerable<string> Characters(string typed) => Starting(host.Player.AgentOrders.ControlCharacterKeys(), typed);
        c.FlagValues = (flag, typed) => flag.ToLowerInvariant() switch
        {
            "--id" => Characters(typed),
            "--aggro" => ConsoleMatch(ConsoleRecordNames(character: false), typed),
            _ => [],
        };
        foreach (var name in new[] { "follow", "loot", "firstaid", "carry" })
            c.SetComplete(name, (i, typed) => i == 0 ? Characters(typed) : []);
        c.SetComplete("select", (_, typed) => Characters(typed));
        c.SetComplete("version", (i, typed) => i == 0 ? Starting(["--say"], typed) : []);
        var ageWords = AnimalData.NamedAges.Select(age => AnimalData.AgeWord(age).ToLowerInvariant()).ToArray();
        c.SetComplete("animalage", (i, typed) => i == 0 ? Starting(ageWords, typed) : []);
        c.SetComplete("order", (i, typed) => i == 0 ? Starting(["move", "attack"],
            typed) : i == 1 && c.CompletionArgs is ["attack"] ? Characters(typed) : []);
        c.SetComplete("spawn-at", (i, typed) => i == 2 ? ConsoleMatch(ConsoleRecordNames(character: true), typed) : []);
        c.SetComplete("equip", (i, typed) => i == 0 ? ConsoleMatch(host.Player.AgentOrders.ControlCarriedItemNames(), typed) : []);
        c.SetComplete("pickup", (i, typed) => i == 0 ? Starting(host.Player.AgentOrders.ControlGroundItemKeys(), typed) : []);
        c.SetComplete("door", (i, typed) => i == 0 ? Starting(["nearest"], typed) : []);
        foreach (var name in new[] { "gigachadmode", "guard", "tpmap", "hidename", "controlnpcs" })
            c.SetComplete(name, (i, typed) => i == 0 ? Starting(["on", "off"], typed) : []);
        IEnumerable<string> Levels(string typed) => Starting(["1", "2", "3", "4", "5", "underkill", "light", "normal",
            "overkill", "ridiculous"], typed);
        c.SetComplete("explode-click", (i, typed) => i == 0 ? [.. Starting(["on", "off"], typed), .. Levels(typed)]
            : c.CompletionArgs is [.., "--level" or "--preset"] ? Levels(typed)
            : i == 1 && c.CompletionArgs is ["on"] ? Levels(typed)
            : []);
        c.SetComplete("explode", (i, typed) => i == 0 || c.CompletionArgs is [.., "--level" or "--preset"] ? Levels(typed) : []);
    }

    /// <summary>
    /// Queues a simulation command stamped with the current tick.
    /// </summary>
    void Send(Func<long, SimCommand> command) => host.Session.Enqueue(command(host.Session.CommandTick));

    /// <summary>
    /// The argument count is within min..max; else prints the command's usage and returns false.
    /// </summary>
    bool Need(IReadOnlyList<string> args, int min, int max, ConsoleCommand self)
    {
        if (args.Count >= min && args.Count <= max) return true;
        DevConsole.Error($"usage: {self.Usage}");
        return false;
    }

    /// <summary>
    /// The registered command of that name.
    /// </summary>
    ConsoleCommand Self(string name) => DevConsole.Find(name)!;

    /// <summary>
    /// Prints the F10 menu action's result line, as an error when the action failed.
    /// </summary>
    void Report(DevConsole con, string text, string? suffix = null)
    {
        if (host.DebugMenu.DebugFailed) con.Error(text);
        else con.Print(text + suffix);
    }

    /// <summary>
    /// Registers every dev console command once (the console's own, the debug ones, the control channel's), then prints the greeting.
    /// </summary>
    internal void RegisterConsoleCommands()
    {
        ConsoleRegistered = true;
        RegisterConsoleGeneralCommands();
        RegisterConsoleDebugCommands();
        host.AgentChannel.RegisterControlCommands();
        RegisterModConsoleCommands();
        RegisterConsoleCompletions();

        DevConsole.Print("Dev console (Meitou only). help lists the commands, Tab completes, Up/Down is the history, Esc closes.");
    }

    /// <summary>
    /// The code mods' console commands (docs/modding.md "Console commands"), after the game's: a name the game has is left out with a log line.
    /// </summary>
    void RegisterModConsoleCommands()
    {
        foreach (var command in host.Modding.ModConsoleCommands)
        {
            if (DevConsole.Has(command.Name))
            {
                Console.Error.WriteLine($"mod       {command.Owner}: console command '{command.Name}' is the game's: left out");
                continue;
            }

            Add(command.Name, command.Usage, $"{command.Help} [{command.Owner}]", (words, con) => host.Modding.ModConsoleRun(command, words, con));
        }
    }

    /// <summary>
    /// Registers one dev console command (with its argument completion).
    /// </summary>
    void Add(string name, string usage, string help, Action<IReadOnlyList<string>, DevConsole> run,
        Func<int, string, IEnumerable<string>>? complete = null) =>
        DevConsole.Register(new ConsoleCommand(name, usage, help, run) { Complete = complete });

    /// <summary>
    /// The console's own commands: help, clear, version.
    /// </summary>
    void RegisterConsoleGeneralCommands()
    {
        Add("help", "help [command]", "list the commands with their usage, show one command's usage and description, or (no exact name) "
            + "search names, usage and descriptions for the word",
            ConsoleHelp, ConsoleCommandNames);

        Add("clear", "clear", "empty the scrollback", (_, con) => con.Clear());

        Add("version", "version [--say]", "print the Meitou build tag and commit; --say also makes the selected character say it in game after 1 "
            + "second", ConsoleVersion);
    }

    /// <summary>
    /// The cheat and debug commands (money, heal, gigachadmode, tp, kill, research, ...).
    /// </summary>
    void RegisterConsoleDebugCommands()
    {
        // Every command that the F10 menu also has runs the menu's own DebugApply / DebugGive (DebugMenu), so there is one implementation; only kill
        // is the console's.
        Add("money", "money [<delta>]", "add (or with a minus take away) cats; never below 0; without a number, print the purse (on a server: an admin's, for "
            + "their faction)", ConsoleMoney);

        Add("heal", "heal [--limbs] | heal --radius <m> [<x> <z>] [--limbs]",
            "heal the inspected character (else the selected characters), or with --radius every living character (players, NPCs and animals) "
            + "within <m> metres (max 2000) of X Z or of the inspected/selected squad member, with a local wave effect; --limbs restores lost limbs",
            ConsoleHeal);
        Add("heal-click", "heal-click [on|off] [<radius m>] [--radius <m>=40] [--limbs]",
            "the F10 switch Heal area on click: while on, a left click on the ground heals every living character within the radius and shows a "
            + "local expanding wave; no on/off argument toggles (flags alone turn it on); stays on until switched off or another game loads",
            ConsoleHealClick);

        Add("resuscitate", "resuscitate", "bring the inspected or selected dead character back to life", ConsoleResuscitate);

        Add("relation", "relation <faction> <other|all> [value]", "the F10 Faction relations: print two factions' relation both ways, or set it "
            + "both ways (-100 to 100, with the game's threshold messages); a faction by name or record id, player for the player's; all (with a "
            + "value) sets it with every other faction", ConsoleRelation);

        Add("gigachadmode", "gigachadmode [on|off]", "the menu's Set stats to 1000 and Auto heal together, "
            + "for every player character (also later recruits): all stats 1000 (10 x the game's maximum), healed 5 times a second (parts, limbs, blood, bleeding, hunger); off restores each "
            + "character's own stats; no argument toggles; reports the state", ConsoleGigachadmode);

        Add("tpmap", "tpmap [on|off]", "the F10 switch Teleport on map: while on, every left click on the open map tab teleports the selected "
            + "characters (else the lead) there and puts the camera on the spot; no argument toggles; reports the state", ConsoleTpmap);

        Add("guard", "guard [on|off] [--radius <m>] [--animals]", "auto-heal style safety: 4 times a second kills the hostile characters within the "
            + "radius (default 30 m) of the selected (else first) squad member, as kill --radius does (never the squad or its faction; "
            + "animals only with --animals or while one attacks a player character), and heals the player's characters as Auto heal does; "
            + "stays on until turned off, switches itself off when a game loads; no argument toggles. Not for combat, "
            + "survival or loot-source tests", ConsoleGuard);

        Add("explode", "explode [<x> <z> | <level 1-5>] [--level <1-5|name>] [--id <c:slot.gen>] [--radius <m>=40] [--force <n>=100] [--damage "
            + "<n>=40] [--squad]", "debug blast (default centre: the character the info panel shows if it is not your squad, else the selected, "
            + "else first, squad member; --id centres on a given character): every living character within the radius, "
            + "except your squad unless --squad, takes cut damage falling off linearly with distance (full at the centre, 35% at the radius edge), "
            + "is knocked out for 30 s if it survives, and is thrown away from the centre (force = speed in world units/s at the centre, "
            + "falling off the same way). The result line (hit by distance band / knocked out / killed, or nobody in range) "
            + "goes to the message log and a blood ring marks the centre (Blood setting on). Runs in the simulation, "
            + "so not while the game is paused", ConsoleExplode);

        Add("explode-click", "explode-click [on|off] [<level 1-5>] [--level <1-5|name>] [--radius <m>=80] [--force <n>=160] [--damage <n>=100] "
            + "[--squad]", "the F10 switch Explode on click: while on, a left click on the ground in the world (not on the interface, the F10 menu, "
            + "the console or the map) explodes the point under the cursor like explode does (flags set the blast used for each click), "
            + "and the click selects and orders nothing; no on/off argument toggles (flags alone turn it on); stays on until switched off or another "
            + "game loads. Runs in the simulation, so not while the game is paused", ConsoleExplodeClick);

        Add("maxstats", "maxstats", "every stat to 100 for the selected characters (else the inspected one)", ConsoleMaxstats);
        Add("animalage", "animalage [<age>|pup|teen|adult|elder] [--id <c:slot.gen>]",
            "show or set animal age: a fraction from 0 to 1.5 (1 = adult; not 0-150); pup=0.2, teen=0.5, adult=1, elder=1.2. "
            + "Targets --id, else the inspected creature, else the selected characters; skips non-animals. "
            + "Sets age-scaled stats, body factors and visible size without healing; growth continues normally. Works while paused", ConsoleAnimalage);

        Add("give", "give \"<item record>\" [qty] [quality] [--equip]", "put items on the first selected character; quality 0-100 (armour, weapons, "
            + "crossbows, limbs); one unit is worn when its slot is free; --equip also wears it when the slot is taken (the worn item goes to the "
            + "inventory, else the ground)", ConsoleGive, (i, typed) => i == 0 ? ConsoleMatch(ConsoleRecordNames(character: false), typed) : []);

        Add("spawn", "spawn \"<character record>\"", "spawn a hostile character at the cursor",
            ConsoleSpawn, (i, typed) => i == 0 ? ConsoleMatch(ConsoleRecordNames(character: true), typed) : []);

        Add("tpcursor", "tpcursor", "teleport the selected characters to the point under the cursor", ConsoleTpcursor);

        Add("tp", "tp <x> <z> | tp <town name or number>", "teleport the selected characters to world X Z, or to a town (a placed town or a "
            + "player outpost: name or its start, ignoring case, or its number from towns; the town's centre)", ConsoleTp, ConsoleTownNames);

        Add("kill", "kill [--id <c:slot.gen>] | kill --radius <m> [<x> <z>] [--animals]", "kill the selected characters, or the one given by --id; "
            + "--radius kills every living character within <m> metres (max 2000) of X Z, or of the selected (else first) squad member, "
            + "in one command; never the player's squad or faction, animals only with --animals", ConsoleKill);

        Add("world-events", "world-events [on|off|reset|stats]", "takes the session's world events (sounds, blood, sparks, floaters, hits) itself and prints how many it "
            + "took since it was turned on; turn it on only where nothing else plays them (--no-gpu); stats (a replica): the event bytes and counts by origin", (args, con) => host.AgentEvents.Run(args, con));

        Add("weather-sim", "weather-sim <none|dust|acid|off>", "what the simulation reads as the weather everywhere (affect type only; the sky keeps "
            + "its own weather); off = the schedule's", ConsoleWeatherSim);

        Add("flies", "flies", "every dead character: id, position, flies, the weather there; and the fly effects shown", ConsoleFlies);

        Add("editor", "editor [yawDegrees [elevationDegrees]]", "opens the character editor (the recruit form: appearance only) on the player squad's "
            + "leader, as a recruit's would open, or with it open turns its camera (0: in front, 180: behind); for pictures of the editor's stage",
            ConsoleEditor);

        Add("draw-state", "draw-state [--missing]", "every character: id, name, position, state, whether it is in the draw list (hidden indoors, in "
            + "reach) and what the character renderer did with it last update (culled, not built, off screen, palette NaNs, parts shown); --missing: "
            + "only those not drawn", ConsoleDrawState);

        Add("research", "research [list | queue <tech>]", "finish every research; research list shows the research state, "
            + "research queue <tech> queues one the way the research window does", ConsoleResearch);

        Add("clearcorpses", "clearcorpses [radius]", "remove dead non-player corpses (not carried or held) and severed limbs on the ground; "
            + "with a radius in metres, only around the camera target", ConsoleClearCorpses);

        Add("clearitems", "clearitems [radius]", "remove dropped items on the ground (keeps building item-slot and camp/nest items); "
            + "with a radius in metres, only around the camera target", ConsoleClearItems);

        Add("hidename", "hidename [on|off]", "hide or show your admin player name on overhead nametags and co-selector labels, "
            + "and your clan's name tags to other players",
            (args, con) =>
            {
                if (Need(args, 0, 1, Self("hidename")))
                    Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.HideName, args.Count > 0 ? args[0] : ""));
            });

        Add("controlnpcs", "controlnpcs [on|off]", "toggle selecting and issuing orders to non-player characters (including hostile NPCs)",
            (args, con) =>
            {
                if (Need(args, 0, 1, Self("controlnpcs")))
                    Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.ControlNpcs, args.Count > 0 ? args[0] : ""));
            });
    }

    /// <summary>
    /// The <c>clearcorpses</c> command: removes dead non-player corpses and severed limbs globally or within a radius around the camera target.
    /// </summary>
    void ConsoleClearCorpses(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 1, Self("clearcorpses"))) return;
        if (!host.Session.MayCheat)
        {
            con.Error("Admin access required.");
            return;
        }

        if (args.Count == 0)
        {
            Send(tick => new DebugClearCorpses { Tick = tick });
            con.Print("clearing corpses and severed limbs");
            return;
        }

        if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float radius) || !float.IsFinite(radius) || radius <= 0)
        {
            con.Error("usage: clearcorpses [radius]");
            return;
        }

        var target = host.Camera.Target;
        Send(tick => new DebugClearCorpses(new Vector2(target.X, target.Z), radius) { Tick = tick });
        con.Print($"clearing corpses and severed limbs within {radius:0.#} m");
    }

    /// <summary>
    /// The <c>clearitems</c> command: removes dropped items on the ground globally or within a radius around the camera target.
    /// </summary>
    void ConsoleClearItems(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 1, Self("clearitems"))) return;
        if (!host.Session.MayCheat)
        {
            con.Error("Admin access required.");
            return;
        }

        if (args.Count == 0)
        {
            Send(tick => new DebugClearItems { Tick = tick });
            con.Print("clearing dropped items");
            return;
        }

        if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float radius) || !float.IsFinite(radius) || radius <= 0)
        {
            con.Error("usage: clearitems [radius]");
            return;
        }

        var target = host.Camera.Target;
        Send(tick => new DebugClearItems(new Vector2(target.X, target.Z), radius) { Tick = tick });
        con.Print($"clearing dropped items within {radius:0.#} m");
    }

    /// <summary>
    /// Completion for <c>help</c>: the command names starting with the typed text.
    /// </summary>
    IEnumerable<string> ConsoleCommandNames(int i, string typed) =>
        i == 0 ? DevConsole.Commands.Select(x => x.Name).Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) : [];

    /// <summary>
    /// Completion for <c>tp</c>: the names of the placed towns (no nest markers or null towns) and the player's outposts matching the typed text.
    /// </summary>
    IEnumerable<string> ConsoleTownNames(int i, string typed)
    {
        if (host.PopData is not { } d) return [];

        var names = d.Sites
            .Where(s => s.Town.Type is not (TownType.NestMarker or TownType.Null))
            .Select(s => s.Town.Name);
        if (!host.Transitions.Covered && !host.Player.TitleOpen && host.LocalWorld is { } world)
            names = names.Concat(world.Buildings.Towns.Select(t => t.Name));

        var unique = names
            .Where(n => n.Length > 0)
            .Distinct()
            .Order(StringComparer.OrdinalIgnoreCase);
        return ConsoleMatch(unique, typed);
    }

    /// <summary>
    /// The <c>help</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleHelp(IReadOnlyList<string> args, DevConsole con)
    {
        bool channel = con.Tap is not null;   // the control channel gets the short list and the structured reply
        if (args.Count > 1)
        {
            con.Error("usage: help [command]");
            return;
        }

        if (args.Count == 0)
        {
            if (!channel)
            {
                foreach (var cmd in con.Commands) con.Print($"{cmd.Usage}  -  {cmd.Help}");
                return;
            }

            var all = con.Commands.ToList();
            host.AgentChannel.ControlData = System.Text.Json.JsonSerializer.Serialize(new { commands = all.Select(x => new { name = x.Name,
                usage = x.Usage }) });
            foreach (var cmd in all) con.Print(cmd.Usage);
            con.Print("help <command> shows the description");
            return;
        }
        string name = args[0].ToLowerInvariant();
        if (con.Find(name) is { } one)
        {
            if (channel)
            {
                host.AgentChannel.ControlData = System.Text.Json.JsonSerializer.Serialize(new { name = one.Name, usage = one.Usage,
                    help = one.Help, flags = one.Flags });
            }
            con.Print($"{one.Usage}\n{one.Help}" + (one.Flags.Count > 0 ? "\nflags: " + string.Join(" ", one.Flags) : ""));
            return;
        }
        // No exact name: search the names, usage and description text for the word (case-insensitive).
        var found = con.Commands.Where(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
            || x.Usage.Contains(name, StringComparison.OrdinalIgnoreCase) || x.Help.Contains(name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        if (found.Count > 0)
        {
            if (channel)
            {
                host.AgentChannel.ControlData = System.Text.Json.JsonSerializer.Serialize(new { commands = found.Select(x => new { name = x.Name,
                    usage = x.Usage }) });
            }
            foreach (var cmd in found) con.Print($"{cmd.Usage}  -  {cmd.Help}");
            return;
        }
        var names = con.Commands.Select(x => x.Name).ToList();
        var close = names.Where(n => HelpDistance(n, name) <= 2).ToList();
        con.Error($"nothing matches '{args[0]}'" + (close.Count > 0 ? "; close names: " + string.Join(", ",
            close.Take(8)) : "; help lists all commands"));
    }

    /// <summary>
    /// The <c>version</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleVersion(IReadOnlyList<string> args, DevConsole con)
    {
        bool say = false;
        if (args.Count > 1 || (args.Count == 1 && !(say = args[0].Equals("--say", StringComparison.OrdinalIgnoreCase))))
        {
            con.Error("usage: version [--say]");
            return;
        }

        string text = $"Meitou {BuildVersion.Tag} ({BuildVersion.Commit})";
        if (say)
        {
            if (host.Transitions.Covered || host.Player.TitleOpen)
            {
                con.Error("version: load a game first (no world is loaded yet)");
                return;
            }

            var lead = host.Session.CurrentSnapshot.Characters.FirstOrDefault(ch => ch.IsPlayer && ch.Selected && ch.Body is not { Dead: true })
                ?? host.Session.CurrentSnapshot.Characters.FirstOrDefault(ch => ch.IsPlayer && ch.Body is not { Dead: true });
            if (lead is null)
            {
                con.Error("version: no living squad member to speak");
                return;
            }

            _pendingVersionSay = (Stopwatch.GetTimestamp() + Stopwatch.Frequency, lead.Id, text);
        }
        con.Print(text);
    }

    /// <summary>
    /// The <c>money</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleMoney(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 1, Self("money"))) return;
        if (args.Count == 0)
        {
            con.Print($"money {host.Player.Viewer.Money}");
            return;
        }

        // On a server's client the admin's DebugMoney goes to the server, which pays the faction of the seat it came from.
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Money, args[0]));
    }

    /// <summary>
    /// The <c>relation</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>): reads the relations the F10
    /// sub-view shows and sets them with its command (<see cref="DebugSetRelation"/>).
    /// </summary>
    void ConsoleRelation(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 2, 3, Self("relation"))) return;
        if (host.Player.Viewer.Faction < 0)
        {
            con.Error("relation: no game loaded");
            return;
        }

        bool all = args[1].Equals("all", StringComparison.OrdinalIgnoreCase);
        if (host.PopData?.Relations is { } relations)
        {
            if (RelationFaction(relations, args[0], con) is not { } a) return;
            int? b = all ? null : RelationFaction(relations, args[1], con);
            if (!all && b is null) return;

            if (args.Count == 2) PrintRelation(relations, a, b, con);
            else SetRelation(relations.Record(a).Name, b is { } o ? relations.Record(o).Name : null, a, b, args[2], con);
            return;
        }

        var dir = host.Session.CurrentSnapshot.FactionDirectory;
        if (dir.Count == 0)
        {
            con.Error("relation: no game loaded");
            return;
        }
        if (args.Count == 2)
        {
            con.Error("relation: reading arbitrary pairs requires a local world; pass a value (-100 to 100) to set");
            return;
        }
        if (RelationDirectoryFaction(dir, args[0], con) is not { } ra) return;
        int? rb = all ? null : RelationDirectoryFaction(dir, args[1], con);
        if (!all && rb is null) return;
        SetRelation(host.InterfaceServices.FactionNameOf(ra) ?? dir[ra].Name,
            rb is { } ro ? host.InterfaceServices.FactionNameOf(ro) ?? dir[ro].Name : null, ra, rb, args[2], con);
    }

    /// <summary>
    /// The relation of <paramref name="a"/> and <paramref name="b"/> both ways; with every faction (<paramref name="b"/> null) there is nothing
    /// to print.
    /// </summary>
    static void PrintRelation(FactionRelations relations, int a, int? b, DevConsole con)
    {
        if (b is not { } other)
        {
            con.Error("relation: all needs a value to set");
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        con.Print($"{relations.Record(a).Name} -> {relations.Record(other).Name}: {relations.Get(a, other).ToString("0.#", inv)}, "
            + $"back: {relations.Get(other, a).ToString("0.#", inv)}");
    }

    /// <summary>
    /// Queues the relation of <paramref name="a"/> and <paramref name="b"/> (every faction when null) set to <paramref name="text"/> both ways,
    /// applied at once while paused as the F10 sub-view does.
    /// </summary>
    void SetRelation(string nameA, string? nameB, int a, int? b, string text, DevConsole con)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || value < -100 || value > 100)
        {
            con.Error("relation: the value is a number from -100 to 100");
            return;
        }

        Send(tick => new DebugSetRelation(a, b, value) { Tick = tick });
        host.DebugMenu.ApplyWhilePaused();
        con.Print($"{nameA} and {nameB ?? "every faction"}: {value.ToString("0.#", CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// The faction a <c>relation</c> argument names (<c>player</c>, a record id or a name, any case; a clan's too); else prints the error and
    /// returns null.
    /// </summary>
    int? RelationFaction(FactionRelations relations, string name, DevConsole con)
    {
        if (name.Equals("player", StringComparison.OrdinalIgnoreCase)) return host.Player.Viewer.Faction;
        if (relations.Find(name) is >= 0 and var found) return found;

        con.Error($"relation: no faction '{name}'");
        return null;
    }

    /// <summary>
    /// Resolves a <c>relation</c> faction argument on a replica client from <see cref="WorldSnapshot.FactionDirectory"/> and renamed human factions.
    /// </summary>
    int? RelationDirectoryFaction(IReadOnlyList<Simulation.Factions.FactionEntry> dir, string name, DevConsole con)
    {
        if (name.Equals("player", StringComparison.OrdinalIgnoreCase))
        {
            int viewer = host.Player.Viewer.Faction;
            if ((uint)viewer < (uint)dir.Count) return viewer;
            con.Error("relation: player faction is not in the faction directory yet");
            return null;
        }
        for (int i = 0; i < dir.Count; i++)
        {
            if (dir[i].Id.Equals(name, StringComparison.OrdinalIgnoreCase)
                || dir[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                || (host.InterfaceServices.FactionNameOf(i)?.Equals(name, StringComparison.OrdinalIgnoreCase) ?? false))
                return i;
        }

        con.Error($"relation: no faction '{name}'");
        return null;
    }

    /// <summary>
    /// The <c>heal</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleHeal(IReadOnlyList<string> args, DevConsole con)
    {
        if (args.Any(a => a.Equals("--radius", StringComparison.OrdinalIgnoreCase)))
        {
            ConsoleHealArea(args, con);
            return;
        }

        bool limbs = false;
        foreach (string a in args)
        {
            if (a.Equals("--limbs", StringComparison.OrdinalIgnoreCase)) limbs = true;
            else
            {
                con.Error("usage: heal [--limbs] | heal --radius <m> [<x> <z>] [--limbs]");
                return;
            }
        }

        Report(con, host.DebugMenu.DebugApply(limbs ? DebugMenu.DebugRow.HealFully : DebugMenu.DebugRow.Heal, ""));
    }

    /// <summary>
    /// The <c>heal --radius</c> form: heals every living character within the radius around the given X Z or the inspected/selected character,
    /// playing the client-local wave effect for the admin.
    /// </summary>
    void ConsoleHealArea(IReadOnlyList<string> args, DevConsole con)
    {
        const string usage = "usage: heal --radius <m> [<x> <z>] [--limbs]";
        float radius = 0;
        bool limbs = false;
        var coords = new List<float>();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--limbs", StringComparison.OrdinalIgnoreCase)) limbs = true;
            else if (args[i].Equals("--radius", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || !float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out radius)
                    || !float.IsFinite(radius) || radius is <= 0 or > 2000)
                {
                    con.Error(usage);
                    return;
                }
            }
            else if (float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float coord) && float.IsFinite(coord))
            {
                coords.Add(coord);
            }
            else
            {
                con.Error(usage);
                return;
            }
        }

        if (radius <= 0 || coords.Count is not (0 or 2))
        {
            con.Error(usage);
            return;
        }

        if (!host.Session.MayCheat)
        {
            con.Error("heal: admin permission required");
            return;
        }

        Vector3 centre;
        string onName = "";
        if (coords.Count == 2)
        {
            float y = host.Session.Camera.Current.Target.Y;
            centre = new Vector3(coords[0], y, coords[1]);
        }
        else
        {
            var snap = host.Session.CurrentSnapshot;
            var target = snap.Characters.FirstOrDefault(c => c.Inspected && !c.IsPlayer)
                ?? snap.Characters.FirstOrDefault(c => c.IsPlayer && c.Selected)
                ?? snap.Characters.FirstOrDefault(c => c.IsPlayer);
            if (target is null)
            {
                con.Error("heal: no character to centre on (pass <x> <z>)");
                return;
            }

            centre = target.Position;
            onName = target.Name;
        }

        Report(con, host.DebugMenu.DebugHealAreaApply(centre, radius, limbs, onName, host.Session.CommandTick));
    }

    /// <summary>
    /// The <c>heal-click</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleHealClick(IReadOnlyList<string> args, DevConsole con)
    {
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.HealAreaClick, string.Join(' ', args)));
    }

    /// <summary>
    /// The <c>resuscitate</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleResuscitate(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 0, Self("resuscitate"))) return;
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Resuscitate, ""));
    }

    /// <summary>
    /// The <c>gigachadmode</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleGigachadmode(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 1, Self("gigachadmode"))) return;
        Report(con, host.DebugMenu.DebugGigachadmodeApply(args.Count > 0 ? args[0] : ""));
    }

    /// <summary>
    /// The <c>tpmap</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleTpmap(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 1, Self("tpmap"))) return;
        bool on = !host.Player.WorldMap.MapPickSticky;
        if (args.Count > 0)
        {
            switch (args[0].ToLowerInvariant())
            {
                case "on" or "1" or "true":
                    on = true;
                    break;
                case "off" or "0" or "false":
                    on = false;
                    break;
                default:
                    con.Error("tpmap: on or off");
                    return;
            }
        }
        string status = host.DebugMenu.SetMapTeleport(on);
        if (host.DebugMenu.DebugFailed)
        {
            con.Error(status);
            return;
        }

        con.Print(on ? "map teleport on: open the map and click a spot" : "map teleport off");
    }

    /// <summary>
    /// The <c>guard</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleGuard(IReadOnlyList<string> args, DevConsole con)
    {
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Guard, string.Join(' ', args)));
    }

    /// <summary>
    /// The <c>explode</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleExplode(IReadOnlyList<string> args, DevConsole con)
    {
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Explode, string.Join(' ', args)));
        if (!host.DebugMenu.DebugFailed) ExplodeAsker = con;   // the result line (made in the next tick) is printed here too
    }

    /// <summary>
    /// The <c>explode-click</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleExplodeClick(IReadOnlyList<string> args, DevConsole con)
    {
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.ExplodeClick, string.Join(' ', args)));
    }

    /// <summary>
    /// The <c>maxstats</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleMaxstats(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 0, Self("maxstats"))) return;
        Report(con, host.DebugMenu.DebugMaxAll());
    }

    /// <summary>
    /// The <c>animalage</c> command: targets the creature in the info panel before falling back to the selection, including wild animals.
    /// </summary>
    void ConsoleAnimalage(IReadOnlyList<string> args, DevConsole con)
    {
        if (!AnimalAgeArgs(args, con, out var byId, out float? age)) return;
        var snap = host.Session.CurrentSnapshot;
        CharacterId[] targets;
        if (byId is { } id)
        {
            if (!snap.Characters.Any(c => c.Id == id))
            {
                con.Error($"animalage: no character c:{id.Slot}.{id.Generation}");
                return;
            }

            targets = [id];
        }
        else targets = snap.Characters.FirstOrDefault(c => c.Inspected) is { } inspected
            ? [inspected.Id] : [.. snap.Characters.Where(c => c.Selected).Select(c => c.Id)];
        if (targets.Length == 0)
        {
            con.Error($"animalage: click a creature, select characters, or pass --id; usage: {Self("animalage").Usage}");
            return;
        }

        Send(t => new DebugAnimalAge(targets, age) { Tick = t });
        if (host.Session.ApplyPausedCommandsNow()) host.News.Pump();
        else con.Print("animalage: queued for the next simulation tick");
    }

    /// <summary>
    /// Parses one optional age fraction or word and one optional explicit character id, in either order.
    /// </summary>
    static bool AnimalAgeArgs(IReadOnlyList<string> args, DevConsole con, out CharacterId? byId, out float? age)
    {
        byId = null;
        age = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--id", StringComparison.OrdinalIgnoreCase))
            {
                if (byId is not null || i + 1 >= args.Count || !AgentOrders.TryParseCharacter(args[++i], out var id))
                {
                    con.Error("animalage: --id needs one character id (c:<slot>.<gen>)");
                    return false;
                }

                byId = id;
                continue;
            }
            if (age is not null || !AnimalAgeValue(args[i], out float value))
            {
                con.Error("animalage: use one age fraction from 0 to 1.5 (adult = 1), or pup, teen, adult, elder");
                return false;
            }

            age = value;
        }
        return true;
    }

    /// <summary>
    /// Parses a dev age preset or invariant fraction, rejecting non-finite and out-of-range numbers.
    /// </summary>
    static bool AnimalAgeValue(string text, out float age)
    {
        age = AnimalData.NamedAges.FirstOrDefault(named => AnimalData.AgeWord(named).Equals(text, StringComparison.OrdinalIgnoreCase), float.NaN);
        if (float.IsNaN(age) && !float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out age)) return false;
        return float.IsFinite(age) && age >= 0 && age <= 1.5f;
    }

    /// <summary>
    /// The <c>give</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleGive(IReadOnlyList<string> args, DevConsole con)
    {
        bool equipFlag = args.Any(a => a.Equals("--equip", StringComparison.OrdinalIgnoreCase));
        if (equipFlag) args = [.. args.Where(a => !a.Equals("--equip", StringComparison.OrdinalIgnoreCase))];
        var exact = DebugMenu.TakeGrade(ref args);
        if (!Need(args, 1, 3, Self("give"))) return;
        int quantity = 1, quality = 0;
        if (args.Count > 1 && !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out quantity))
        {
            con.Error($"give: quantity '{args[1]}' is not a whole number");
            return;
        }

        if (args.Count > 2 && !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out quality))
        {
            con.Error($"give: quality '{args[2]}' is not a whole number");
            return;
        }

        Report(con, host.DebugMenu.DebugGive(args[0], quantity, quality, equipFlag, exact));
        // A paused game takes no tick: apply the give now so the reply (and a build right after) already sees the item.
        if (!host.DebugMenu.DebugFailed) host.Session.ApplyPausedCommandsNow();
    }

    /// <summary>
    /// The <c>spawn</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleSpawn(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 1, 1, Self("spawn"))) return;
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.SpawnNpc, args[0], at: ConsoleCursorPoint()));
    }

    /// <summary>
    /// The <c>tpcursor</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleTpcursor(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 0, Self("tpcursor"))) return;
        if (ConsoleCursorPoint() is not { } at)
        {
            con.Error("no point under the cursor");
            return;
        }

        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Teleport, "", at: at));
    }

    /// <summary>
    /// The <c>tp</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleTp(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 1, 8, Self("tp"))) return;
        if (args.Count == 2 && float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
            && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
        {
            Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Teleport, "", at: new Vector3(x, 0, z)));
            if (!host.DebugMenu.DebugFailed) host.DebugMenu.CentreCameraOn(x, z);
            return;
        }
        string typed = string.Join(' ', args);
        if (ConsoleTown(typed, out var others) is not { } town)
        {
            con.Error($"no town matches '{typed}'");
            return;
        }

        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.Teleport, "", at: town.Position),
            $" ({town.Name}){(others.Count > 0 ? $"; also matches {string.Join(", ", others)}" : "")}");
        if (!host.DebugMenu.DebugFailed) host.DebugMenu.CentreCameraOn(town.Position.X, town.Position.Z);
    }

    /// <summary>
    /// The <c>kill</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleKill(IReadOnlyList<string> args, DevConsole con)
    {
        if (args.Any(a => a.Equals("--radius", StringComparison.OrdinalIgnoreCase)))
        {
            host.AgentPlay.ControlKillArea(args, con);
            return;
        }

        if (!host.AgentPlay.ControlTargets(args, con, "kill", out var selected, out var rest)) return;
        if (rest.Count > 0)
        {
            con.Error("usage: kill [--id <c:slot.gen>] | kill --radius <m> [<x> <z>] [--animals]");
            return;
        }

        Send(t => new DebugKill(selected) { Tick = t });
        con.Print($"killed {selected.Length}");
    }

    /// <summary>
    /// The <c>weather-sim</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleWeatherSim(IReadOnlyList<string> args, DevConsole con)
    {
        if (args.Count != 1)
        {
            con.Error("usage: weather-sim <none|dust|acid|off>");
            return;
        }

        if (ForceSimWeather(args[0]) is { } error) con.Error(error);
        else con.Print($"simulation weather: {args[0]}");
    }

    /// <summary>
    /// Sets what the simulation reads as the weather everywhere (<c>none</c>, <c>dust</c>, <c>acid</c>; <c>off</c>: the schedule's again), for the
    /// console's <c>weather-sim</c> and RCON's; null when done, else why not.
    /// </summary>
    internal string? ForceSimWeather(string word)
    {
        Meitou.Data.World.WeatherAffecting? kind = word.ToLowerInvariant() switch
        {
            "none" => Meitou.Data.World.WeatherAffecting.None,
            "dust" => Meitou.Data.World.WeatherAffecting.DustStorm,
            "acid" => Meitou.Data.World.WeatherAffecting.Acid,
            _ => null,
        };
        if (kind is null && !word.Equals("off", StringComparison.OrdinalIgnoreCase)) return "usage: weather-sim <none|dust|acid|off>";
        if (host.WeatherFeed.WeatherSource is not { } hostWeather) return "no world weather yet";

        hostWeather.Forced = kind is { } k
            ? new Meitou.Simulation.WeatherHere(k, k == Meitou.Data.World.WeatherAffecting.None ? 0 : 1, 0, 0)
            : null;
        return null;
    }

    /// <summary>
    /// The <c>flies</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleFlies(IReadOnlyList<string> args, DevConsole con)
    {
        var world = host.LocalWorld;
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            if (c.Body is not { Dead: true }) continue;

            var w = world?.Weather?.At(c.Position.X, c.Position.Z);
            var died = world?.Characters.Cold(c.Id.Slot)?.DiedTick ?? -2;
            con.Print($"{c.Id} at {c.Position.X:0},{c.Position.Z:0} died={died} now={host.Session.CommandTick} flies={c.HasFlies} "
                + $"shown={host.CorpseFlies.IsShown(c.Id)} weather={(w is { } h ? $"{h.Affect}/{h.Strength:0.##}" : "none")}");
        }

        con.Print($"building effects {host.Gpu?.Particles?.BuildingEffectCount}");
        if (host.Gpu?.Particles is { } pr)
        {
            foreach (var line in pr.Describe(host.Session.Focus, 100000).Where(l => l.Contains("Fly"))) con.Print(line.Trim());
        }
    }

    /// <summary>
    /// The <c>editor</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleEditor(IReadOnlyList<string> args, DevConsole con)
    {
        if (!Need(args, 0, 2, Self("editor"))) return;

        if (host.PlayerSquad is null)
        {
            con.Error("editor: no player squad");
            return;
        }

        if (args.Count >= 1)
        {
            ConsoleEditorTurn(args, con);
            return;
        }

        if (!host.Player.CharacterEditor.OpenEditor(Meitou.Simulation.Editing.EditKind.Recruit, [host.PlayerSquad.Leader]))
        {
            con.Error("editor: the editor did not open");
            return;
        }

        con.Print("editor open on " + host.PlayerSquad.Leader);
    }

    /// <summary>
    /// <c>editor yawDegrees [elevationDegrees]</c>: turns the open character editor's camera.
    /// </summary>
    void ConsoleEditorTurn(IReadOnlyList<string> args, DevConsole con)
    {
        if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float yaw))
        {
            con.Error("editor: yaw in degrees");
            return;
        }

        float? height = args.Count == 2 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float h)
            ? h * MathF.PI / 180
            : null;
        if (!host.Player.CharacterEditor.TurnEditor(yaw * MathF.PI / 180, height))
        {
            con.Error("editor: not open");
            return;
        }

        con.Print("editor turned to " + yaw);
    }

    /// <summary>
    /// The <c>draw-state</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleDrawState(IReadOnlyList<string> args, DevConsole con)
    {
        bool missing = args.Contains("--missing");
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            string what = host.Gpu?.Characters is { } r ? r.DrawReport(host.Characters.DrawKey(c.Id)) : "no renderer";
            if (missing && what.StartsWith("live ") && !what.Contains("FAILED") && what.Contains("inFrustum=True") && what.Contains("partsShown=")
                && !what.Contains("partsShown=0/") && what.Contains("badBones=0/"))
            {
                continue;
            }

            string kind = c.Body is { Dead: true }
                ? "dead"
                : c.Ragdoll is not null
                    ? "ragdoll"
                    : "alive";
            var look = c.Appearance;
            string appearance = look is null ? "NULL" : (look.Headless ? "headless " : "") + (host.Gpu?.Characters?.AssetState(look) ?? "?");
            con.Print($"{c.Id} {c.Name} {kind} at {c.Position.X:0.0},{c.Position.Y:0.0},{c.Position.Z:0.0} carriedBy={c.CarriedBy} "
                + $"appearance={appearance} race={look?.Race?.Name}[{look?.Race?.StringId}]/{(look?.Female == true ? "F" : "M")} "
                + $"mesh='{look?.BodyMesh}' record={look?.Character?.Name}[{look?.Character?.StringId}] "
                + $"notes=[{string.Join("; ", look?.Notes ?? [])}] loadoutRace={look?.Loadout?.Race?.Name} "
                + $"hiddenIndoors={host.Interiors.HiddenIndoors.Contains(c.Id)} "
                + $"reach={(host.Gpu?.Characters?.InReach(c.Position, host.Camera.Eye, c.DrawDistanceScale) == true)} | {what}");
        }
    }

    /// <summary>
    /// The <c>research</c> command (usage and help at its registration in <see cref="RegisterConsoleCommands"/>).
    /// </summary>
    void ConsoleResearch(IReadOnlyList<string> args, DevConsole con)
    {
        if (args.Count > 0)
        {
            host.AgentPlay.ControlResearch(args, con);
            return;
        }

        if (!Need(args, 0, 0, Self("research"))) return;
        Report(con, host.DebugMenu.DebugApply(DebugMenu.DebugRow.UnlockResearch, ""));
    }
}
