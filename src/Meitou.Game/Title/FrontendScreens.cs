using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace Meitou.Game.Title;

/// <summary>
/// The front-end windows (docs/game/ui-screens.md): title, new game, load, save, import, credits and the message box.
/// </summary>
sealed class FrontendScreens(PlayerInterface player)
{
    /// <summary>
    /// The new-game starts of the game data (<see cref="NewGameStart.LoadAll"/>).
    /// </summary>
    IReadOnlyList<NewGameStart> _starts = [];

    /// <summary>
    /// The loaded new-game starts exposed for <see cref="MeitouNewGameDialog"/>.
    /// </summary>
    internal IReadOnlyList<NewGameStart> Starts => _starts;

    /// <summary>
    /// The index of the chosen start in <see cref="_starts"/>.
    /// </summary>
    int _startIndex;

    /// <summary>
    /// Scroll view id for Faithful UI's new-game start description panel (<see cref="AddStartLines"/>).
    /// </summary>
    const string StartDescriptionView = "new-game-desc";

    /// <summary>
    /// Scrollbar part prefix for Faithful UI's new-game start description panel (<see cref="AddStartLines"/>).
    /// </summary>
    const string StartDescriptionBar = "new-game-desc-scroll";

    /// <summary>
    /// Start index whose description scroll state is currently tracked in <see cref="ScrollBars"/> (-1 when none).
    /// </summary>
    int _scrolledStartIndex = -1;

    /// <summary>
    /// The currently selected start index in <see cref="Starts"/>.
    /// </summary>
    internal int StartIndex { get => _startIndex; set => _startIndex = value; }

    /// <summary>
    /// The custom start the Meitou new-game dialog last began (<see cref="CustomStart.Id"/>), which the new game's request names; null for none.
    /// </summary>
    internal NewGameStart? PendingCustomStart;

    /// <summary>
    /// Asks for this frame's custom start character preview (<see cref="Meitou.Game.Host.CustomStartPreviewHost.Request"/>: record, kit, seed, yaw, width,
    /// height; the host sets it).
    /// </summary>
    internal Action<string, StartKit, int, float, int, int>? RequestStartPreview;

    /// <summary>
    /// Whether this player can start a new clan without replacing the world.
    /// </summary>
    internal bool CanRestart => player.Viewer is { SeatId: > 0, Mode: Simulation.Player.PlayerMode.FreeClans };

    /// <summary>
    /// Lists the save folders (<see cref="ConfigureFrontend"/>).
    /// </summary>
    Func<IReadOnlyList<SaveSlot>> _saveSlots = () => [];

    /// <summary>
    /// The saves as last listed.
    /// </summary>
    internal IReadOnlyList<SaveSlot> Slots = [];

    /// <summary>
    /// The folder of the save Continue loads (the last one written, <see cref="ConfigureFrontend"/>); null for none.
    /// </summary>
    Func<string?> _continueFolder = () => null;

    /// <summary>
    /// The listed save Continue loads; null when its <c>quick.save</c> is missing, which hides the button (<c>FUN_14047af50</c>,
    /// docs/formats/save.md).
    /// </summary>
    internal SaveSlot? ContinueSlot;

    /// <summary>
    /// The save selected in the save, load or import window; null for none.
    /// </summary>
    internal SaveSlot? SelectedSlot;

    /// <summary>
    /// The selected save's info text (or why it could not be read), and the credits text as the title reads it.
    /// </summary>
    string _slotDetails = "", _credits = "";

    /// <summary>
    /// The credits are showing.
    /// </summary>
    internal bool ShowCredits;

    /// <summary>
    /// When the credits were opened (Stopwatch): they scroll by the wall clock.
    /// </summary>
    long _creditsStart;

    /// <summary>
    /// The selected save's info was read.
    /// </summary>
    bool _slotReadable;

    /// <summary>
    /// Whether the current session allows local saves and loads.
    /// </summary>
    internal Func<bool> CanUseLocalSaves { get; set; } = static () => true;

    /// <summary>
    /// The Faithful load window's Load button is live only with a readable save selected (Fixes settings); off, it is always live, as in the game.
    /// </summary>
    public bool FixLoadButton { get; set; } = true;

    /// <summary>
    /// The selected save's info; null when none is selected or it could not be read.
    /// </summary>
    SaveSlotInfo? _slotInfo;

    /// <summary>
    /// The load and import windows' ticks (ImportGameMenu flags 0x1, 0x4, 0x8, 0x10, 0x20): reset squad positions, buildings, research, dead NPCs,
    /// relations.
    /// </summary>
    readonly bool[] _slotTicks = new bool[5];

    /// <summary>
    /// The load and import windows' tick widgets, in the order of <see cref="_slotTicks"/>.
    /// </summary>
    static readonly string[] TickBoxes = ["ResetTickBox", "BuildingsTickBox", "ResearchTickBox", "NPCTickBox", "RelationsTickBox"];

    /// <summary>
    /// Meitou's load window tick that leaves the base game's saves out of the list (<see cref="WithSaveFilter"/>).
    /// </summary>
    const string HideKenshiTick = "HideKenshiTickBox";

    /// <summary>
    /// The saves the window lists: the save window only Meitou's, the load window without Kenshi's when its tick is set.
    /// </summary>
    SaveSlot[] VisibleSlots(string id) =>
        [.. Slots.Where(s => s.Writable || id != "save" && !(id == "load" && HideKenshiSaves && player.UiMode == UiMode.Meitou))];

    /// <summary>
    /// The import window's ticks as the flag bits of <c>importGame</c> (ticks in the order of <see cref="TickBoxes"/>: 0x1, 0x4, 0x8, 0x10, 0x20).
    /// </summary>
    public Simulation.Saving.ImportOptions ImportFlags =>
        (_slotTicks[0] ? Simulation.Saving.ImportOptions.ResetPositions : 0) | (_slotTicks[1] ? Simulation.Saving.ImportOptions.Buildings : 0)
        | (_slotTicks[2] ? Simulation.Saving.ImportOptions.Research : 0) | (_slotTicks[3] ? Simulation.Saving.ImportOptions.DeadNpcs : 0)
        | (_slotTicks[4] ? Simulation.Saving.ImportOptions.Relations : 0);

    /// <summary>
    /// Whether a load action resets the squads' positions: the load window's Load with its tick set (<c>FUN_14047d540</c> passes the tick to the
    /// request); Continue (<c>FUN_140914c40</c>) never does.
    /// </summary>
    public bool LoadResetsSquads(MyGuiEvent e) => e.Screen == "load" && _slotTicks[0];

    /// <summary>
    /// The open message box: ButtonA confirms (captioned <c>Yes</c>), an optional middle choice (ButtonB), and the last button cancels (Esc presses
    /// it).
    /// </summary>
    internal sealed record Confirmation(string Title, string Text, Action Confirm, string Yes = "YES", (string Caption, Action Act)? Middle = null,
        string Cancel = "CANCEL")
    {
        /// <summary>
        /// Only ButtonA, captioned Ok (the original's message box with button mask 1, <c>FUN_140742130</c>).
        /// </summary>
        public bool OkOnly { get; init; }

        /// <summary>
        /// A warning drawn bigger: the Meitou UI's box wider with larger text, the Faithful box twice the layout's size (<see cref="MessageBoxFit"/>).
        /// </summary>
        public bool Large { get; init; }

        /// <summary>
        /// The split stack dialog's slider in place of the text (<see cref="StackSplitDialog"/>).
        /// </summary>
        public bool SplitAmount { get; init; }

        /// <summary>
        /// Live progress of an optional, cancellable mod transfer.
        /// </summary>
        public Func<Host.Replica.ModProgress>? Download { get; set; }

        /// <summary>
        /// A text-entry prompt in place of the text (<see cref="MessageTextInput"/>).
        /// </summary>
        public MessageTextInput? TextInput { get; init; }

        /// <summary>
        /// A scrollable list of clickable links in place of plain text (<see cref="MessageLinkList"/>).
        /// </summary>
        public MessageLinkList? Links { get; init; }

        /// <summary>
        /// Optional <see cref="System.Diagnostics.Stopwatch"/> timestamp before which <c>ButtonA</c> cannot be confirmed (0: enabled at once).
        /// </summary>
        public long ConfirmUnlockAt { get; init; }

        /// <summary>
        /// Whole seconds remaining before <c>ButtonA</c> can be confirmed (0 when unlocked).
        /// </summary>
        public int RemainingConfirmSeconds()
        {
            if (ConfirmUnlockAt <= 0) return 0;

            long remaining = ConfirmUnlockAt - System.Diagnostics.Stopwatch.GetTimestamp();
            return remaining <= 0 ? 0 : (int)Math.Ceiling(remaining / (double)System.Diagnostics.Stopwatch.Frequency);
        }

        /// <summary>
        /// Caption for <c>ButtonA</c>, showing the remaining countdown seconds while locked.
        /// </summary>
        public string ConfirmCaption()
        {
            int seconds = RemainingConfirmSeconds();
            return seconds > 0 ? $"{Yes} ({seconds})" : Yes;
        }
    }

    /// <summary>
    /// The open message box; null for none.
    /// </summary>
    internal Confirmation? PendingConfirmation;

    /// <summary>
    /// The message box widened to its buttons' captions.
    /// </summary>
    readonly MessageBoxFit _messageFit = new(player);

    /// <summary>
    /// The confirmation whose scroll state is currently tracked in <see cref="ScrollBars"/>; reset when a different box opens.
    /// </summary>
    Confirmation? _scrolledConfirmation;

    /// <summary>
    /// Whether the boxes for data files that failed to load were shown (once per run, as the game shows them after loading its data).
    /// </summary>
    bool _loadErrorsShown;

    /// <summary>
    /// The game data (<see cref="ConfigureFrontend"/>; null without it).
    /// </summary>
    internal GameDatabase? GameData;

    /// <summary>
    /// Takes the game data (and its new-game starts, the default one chosen), the save lister, the credits text as the title shows it and the
    /// Continue save's folder (none without it).
    /// </summary>
    public void ConfigureFrontend(GameDatabase? database, Func<IReadOnlyList<SaveSlot>> enumerate, string creditsText,
        Func<string?>? continueFolder = null)
    {
        GameData = database;
        _starts = database is null ? [] : NewGameStart.LoadAll(database);
        _startIndex = NewGameStart.Find(_starts, NewGameStart.DefaultName) is { } def ? Math.Max(0, _starts.ToList().IndexOf(def)) : 0;
        _saveSlots = enumerate;
        _continueFolder = continueFolder ?? (() => null);

        // As the title reads data/credits.txt (FUN_14013d680, docs/game/ui-screens.md "Credits"): empty lines dropped, a "-" line a blank one, each
        // line ended.
        _credits = string.Concat(creditsText.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .Select(l => (l == "-" ? "" : l) + "\n"));
    }

    /// <summary>
    /// Opens the title screen with the saves listed again.
    /// </summary>
    public void ShowTitle()
    {
        player.FaithfulScreens.Open("title");
        RefreshSlots();
        player.UpdateMenuPause();
        ShowLoadErrors();
        ShowStartNotice();
    }

    /// <summary>
    /// The text the game was started with to show on the title (<c>--title-notice</c>, a connection that failed), shown once in a message box.
    /// </summary>
    internal string? StartNotice { get; set; }

    /// <summary>
    /// Whether the startup warning for <c>MEITOU_DIAG_FAULT=1</c> is still waiting to show once no other message box is open.
    /// </summary>
    internal bool DiagFaultWarningPending { get; set; }

    /// <summary>
    /// Once a frame: shows the <c>MEITOU_DIAG_FAULT=1</c> startup warning once the interface is visible and no other message box is open.
    /// </summary>
    internal void Poll()
    {
        if (!DiagFaultWarningPending || !player.UiVisible || PendingConfirmation is not null) return;

        DiagFaultWarningPending = false;
        string title = Loc.Mark("MEITOU_DIAG_FAULT is enabled");
        string text = Loc.Mark("MEITOU_DIAG_FAULT is set to 1.\n\n"
            + "This option is meant for debugging only and will cause a huge performance decrease in play. "
            + "Remove MEITOU_DIAG_FAULT from your environment before normal play.");
        player.MessageBox(title, text, large: true);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Shows <see cref="StartNotice"/> once.
    /// </summary>
    void ShowStartNotice()
    {
        if (StartNotice is not { } notice) return;

        StartNotice = null;
        player.MessageBox("MULTIPLAYER", notice);
    }

    /// <summary>
    /// The first time the title opens: the error boxes of the data files that failed to load (<see cref="DataLoadErrors.Show"/>).
    /// </summary>
    void ShowLoadErrors()
    {
        if (_loadErrorsShown || GameData is null) return;

        _loadErrorsShown = true;
        DataLoadErrors.Show(player, GameData);
    }

    /// <summary>
    /// After leaving a game: title controls over the original image or the live world, according to UI mode.
    /// </summary>
    public void ShowMainMenu() => ShowTitle();

    /// <summary>
    /// Closes every front-end window and the character editor and drops the open message box.
    /// </summary>
    public void CloseFrontend()
    {
        foreach (string id in new[] { "title", "menu", "new-game", "save", "load", "import", "message", "editor", "file" })
            player.FaithfulScreens.Close(id);

        player.CharacterEditor.Editor = null;
        player.CharacterEditor.Previews.Clear();
        PendingConfirmation = null;
        _scrolledConfirmation = null;
        _scrolledStartIndex = -1;
        player.ScrollBars.ForgetView("message");
        player.ScrollBars.ForgetView(StartDescriptionView);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// The cancel button of the open message box: ButtonC when it has a middle choice, else ButtonB.
    /// </summary>
    internal string CancelButton => PendingConfirmation?.Middle is null ? "ButtonB" : "ButtonC";

    /// <summary>
    /// Lists the saves again, selects the first and reads its info; an unreadable save root leaves the list empty with the error as the info.
    /// </summary>
    void RefreshSlots()
    {
        try
        {
            Slots = _saveSlots();
            SelectedSlot = Slots.FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Slots = [];
            SelectedSlot = null;
            _slotReadable = false;
            _slotInfo = null;
            _slotDetails = e.Message;
            ContinueSlot = FindContinueSlot();
            return;
        }

        ReadSlotDetails();
        ContinueSlot = FindContinueSlot();
    }

    /// <summary>
    /// The listed save in the Continue folder (a listed save has its <c>quick.save</c>); null for none.
    /// </summary>
    SaveSlot? FindContinueSlot()
    {
        if (_continueFolder() is not { Length: > 0 } folder) return null;

        string full = Path.GetFullPath(folder);
        return Slots.FirstOrDefault(s => string.Equals(s.Folder, full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The selected save is older than 0.90.0 (<see cref="Meitou.Simulation.Saving.SaveImport.AllowedFor"/>): the import window's row selection
    /// (<c>FUN_14047cee0</c>) unticks and disables Reset squad positions, Buildings, Research and Dead NPCs, leaving Relations.
    /// </summary>
    bool OldImportSave =>
        _slotInfo is { } info && Simulation.Saving.SaveImport.AllowedFor(Simulation.Saving.ImportOptions.ResetPositions, info.Version) == 0;

    /// <summary>
    /// Reads the selected save's info into the info text (the original info panel's five labels), or why it could not be read.
    /// </summary>
    void ReadSlotDetails()
    {
        _slotReadable = false;
        _slotInfo = null;

        if (SelectedSlot is not { } slot)
        {
            _slotDetails = "No saves found.";
            return;
        }

        try
        {
            var info = SaveCatalog.ReadInfo(slot, Multiplayer.PlayerKeyFile.KnownIdentity);
            _slotReadable = true;
            _slotInfo = info;

            // The five labels of the original info panel (FUN_14047e390 / FUN_14047e780, docs/game/ui-screens.md section 3), in their order.
            _slotDetails = $"File version: {info.Version}\nFaction name: {info.Faction}\n"
                + $"Funds: c.{info.Funds.ToString("N0", CultureInfo.InvariantCulture)}\nMembers size: {info.Members}\nLocation: {info.Area}";
        }
        catch (Exception e) when (SaveCatalog.IsReadError(e))
        {
            _slotDetails = "Unable to read save:\n" + e.Message;
        }
    }

    /// <summary>
    /// The advanced options of the import window take the selected save's difficulty (<c>FUN_140912f80</c>, when the window is opened or a row
    /// selected while it is open); the import runs with what the sliders hold.
    /// </summary>
    void ReadSlotDifficulty()
    {
        if (SelectedSlot is not { } slot) return;

        try
        {
            player.AdvancedOptions.NewGameOptions = NewGameSettings.Read(new SaveGame(SaveFile.Read(File.ReadAllBytes(Path.Combine(slot.Folder,
                SaveFolder.QuickSaveName)))).Camera);
        }
        catch (Exception e) when (SaveCatalog.IsReadError(e))
        {
            /* an unreadable save keeps the sliders as they are */
        }
    }

    /// <summary>
    /// Whether a save folder is the one the game in play came from or was last saved to (the host's).
    /// </summary>
    public Func<string, bool>? SaveInUse { get; set; }

    /// <summary>
    /// Deletes a save folder (the host's); returns an error to show, or null.
    /// </summary>
    public Func<string, string?>? DeleteSave { get; set; }

    /// <summary>
    /// Writable Meitou save root directory used for playthrough folder management (the host's).
    /// </summary>
    public string? SaveRoot { get; set; }

    /// <summary>
    /// Creates a playthrough folder under <see cref="SaveRoot"/> (the host's); returns an error to show, or null.
    /// </summary>
    public Func<string, string?>? CreateSaveFolder { get; set; }

    /// <summary>
    /// Deletes a playthrough folder under <see cref="SaveRoot"/> (the host's); returns an error to show, or null.
    /// </summary>
    public Func<string, string?>? DeleteSaveFolder { get; set; }

    /// <summary>
    /// Renames a playthrough folder under <see cref="SaveRoot"/> (the host's: relative path, new leaf name); returns an error to show, or null.
    /// </summary>
    public Func<string, string, string?>? RenameSaveFolder { get; set; }

    /// <summary>
    /// Moves a writable save into a playthrough folder under <see cref="SaveRoot"/> (the host's); returns an error to show, or null.
    /// </summary>
    public Func<string, string, string?>? MoveSaveToFolder { get; set; }

    /// <summary>
    /// The load window's tick that leaves the base game's saves out is set (restored by the host from <c>meitou.user.json</c>).
    /// </summary>
    public bool HideKenshiSaves { get; set; }

    /// <summary>
    /// Keeps the Hide Kenshi saves tick when the player changes it (the host's: writes it to meitou.user.json).
    /// </summary>
    public Action<bool>? HideKenshiSavesChanged { get; set; }

    /// <summary>
    /// Updates <see cref="HideKenshiSaves"/> and persists it through <see cref="HideKenshiSavesChanged"/>.
    /// </summary>
    internal void SetHideKenshiSaves(bool hide)
    {
        HideKenshiSaves = hide;
        HideKenshiSavesChanged?.Invoke(hide);
    }

    /// <summary>
    /// Whether <paramref name="folder"/> is the save currently in play.
    /// </summary>
    internal bool IsSlotInUse(string folder) => SaveInUse?.Invoke(folder) == true;

    /// <summary>
    /// Re-enumerates save slots and updates <see cref="ContinueSlot"/>.
    /// </summary>
    internal void RefreshSaveSlots() => RefreshSlots();

    /// <summary>
    /// Whether <paramref name="info"/> comes from a save older than 0.90.0 that only supports importing faction relations.
    /// </summary>
    internal bool IsOldImportSave(SaveSlotInfo? info) =>
        info is not null && Simulation.Saving.SaveImport.AllowedFor(Simulation.Saving.ImportOptions.ResetPositions, info.Version) == 0;

    /// <summary>
    /// Loads the difficulty sliders of <paramref name="slot"/> into <see cref="PlayerInterface.AdvancedOptions"/> for an import.
    /// </summary>
    internal void ReadSlotDifficultyFor(SaveSlot slot)
    {
        SelectedSlot = slot;
        ReadSlotDifficulty();
    }

    /// <summary>
    /// Starts a new game with <paramref name="start"/>, asking for confirmation when a world is already in play.
    /// </summary>
    internal void BeginNewGame(NewGameStart start)
    {
        void Start() => player.RaiseScreenAction(new("new-game", "BeginButton", "new-game", start.Id));

        if (player.Viewer.Exists)
            player.Confirm("NEW GAME", "Start a new game? Unsaved progress will be lost.", Start);
        else
            Start();
    }

    /// <summary>
    /// Asks before restarting in a new clan from the server's start (the one its game was begun with), confirming against the faction shown now so
    /// a later seat change cannot kill the new faction.
    /// </summary>
    void ConfirmRestart()
    {
        bool spared = RestartSparesFaction(player.Session.CurrentSnapshot, player.Viewer.Faction);
        string text = spared
            ? "Leave this faction and start a new solo faction with a fresh character? "
                + "Nobody in your current faction will be harmed, even if other members are offline."
            : "Start a new faction? All characters in your current faction will die and leave corpses, and your faction will be dissolved.";
        AskRestart(text, spared);
    }

    /// <summary>
    /// Requests multiplayer character unstuck for the seat's currently selected character(s) and closes the Esc menu if open.
    /// </summary>
    internal void RequestUnstuck()
    {
        if (!player.HostMenu.Offered) return;

        player.Say(new Simulation.Player.UnstuckCommand([]) { Tick = player.Session.CommandTick });
        player.FaithfulScreens.Close("menu");
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Offers a player whose faction has nobody left (<see cref="Simulation.Player.SeatView.NobodyLeft"/>) a new clan, as the Restart button does.
    /// </summary>
    internal void OfferRestart()
    {
        bool spared = RestartSparesFaction(player.Session.CurrentSnapshot, player.Viewer.Faction);
        AskRestart("Nobody is left in your faction. Start a new one?", spared);
    }

    /// <summary>
    /// Whether the viewer's current faction stays intact on a restart: it is shared with another player (online or offline) or is the main faction,
    /// matching the server's <c>SessionCommands.Alone</c>.
    /// </summary>
    static bool RestartSparesFaction(Simulation.WorldSnapshot snapshot, int faction) =>
        !Ui.ClanSection.IsSolo(snapshot) || snapshot.HumanFactions.Any(hf => hf.Index == faction && !hf.Clan);

    /// <summary>
    /// The Restart message box with the question <paramref name="text"/>; confirming opens a second confirmation with a 5-second countdown before
    /// sending the command for the faction shown now.
    /// </summary>
    void AskRestart(string text, bool spared)
    {
        if (!CanRestart) return;

        int faction = player.Viewer.Faction;
        string second = spared
            ? "Are you really sure you want to leave this faction and start a new one? "
                + "Your current faction will not be harmed, and this cannot be undone."
            : "Are you really sure you want to restart your faction? This cannot be undone.";
        player.Confirm("Restart", text, AskReallySure, "Restart");

        void AskReallySure()
        {
            long unlockAt = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(5.0 * System.Diagnostics.Stopwatch.Frequency);
            player.Confirm("Are you really sure?", second, Restart, "Restart", confirmUnlockAt: unlockAt);
        }

        void Restart()
        {
            player.Say(new Simulation.RestartClanCommand(faction, "") { Tick = player.Session.CommandTick });
            player.FaithfulScreens.Close("menu");
            player.UpdateMenuPause();
        }
    }

    /// <summary>
    /// Loads <paramref name="slot"/> with <paramref name="resetSquads"/>, asking for confirmation when a world is already in play.
    /// </summary>
    internal void LoadSaveSlot(SaveSlot slot, bool resetSquads)
    {
        SelectedSlot = slot;
        _slotTicks[0] = resetSquads;
        LoadSlot(slot);
    }

    /// <summary>
    /// Imports <paramref name="slot"/> using the five flag states in <paramref name="ticks"/>, asking for confirmation when in play.
    /// </summary>
    internal void ImportSaveSlot(SaveSlot slot, bool[] ticks)
    {
        SelectedSlot = slot;
        ReadSlotDetails();
        Array.Copy(ticks, _slotTicks, Math.Min(ticks.Length, _slotTicks.Length));
        ImportSlot(slot);
    }

    /// <summary>
    /// The load window's Delete / Backspace (<b>Verified</b>, <c>LoadSaveWindow::keyPressed</c>): the save in use cannot be deleted; any other asks
    /// first.
    /// </summary>
    internal void AskDeleteSave(SaveSlot slot)
    {
        if (SaveInUse?.Invoke(slot.Folder) == true)
        {
            player.Confirm("Delete Save", "This save file is currently in use and cannot be deleted", () => { }, "OK");
            return;
        }

        player.Confirm("Delete Save", "Are you sure you want to delete this save game?", () =>
        {
            if (DeleteSave?.Invoke(slot.Folder) is { } error) player.Notice(error, true);

            RefreshSlots();
            SelectedSlot = null;
            _slotInfo = null;
        });
    }

    /// <summary>
    /// Opens the save, load or import window <paramref name="id"/> with the saves listed again: the first selected (save; Meitou's load), else none,
    /// and the ticks reset (the first four off for a save too old to import them).
    /// </summary>
    internal void OpenSlots(string id)
    {
        if (id is "save" or "load" && !CanUseLocalSaves()) return;

        RefreshSlots();

        if (id == "save" || id == "load" && player.UiMode == UiMode.Meitou)
        {
            SelectedSlot = VisibleSlots(id).FirstOrDefault();
            ReadSlotDetails();
        }
        // The original's windows open with nothing selected and the info box empty (LoadSaveWindow, FUN_140480100), the ticks as their layout has
        // them.
        else if (player.UiMode == UiMode.Faithful)
        {
            SelectedSlot = null;
            _slotInfo = null;
        }

        Array.Copy(new[] { false, true, true, true, true }, _slotTicks, _slotTicks.Length);
        if (id == "import" && OldImportSave) Array.Fill(_slotTicks, false, 0, 4);

        player.FaithfulScreens.Open(id);
        if (id == "save")
            player.FaithfulScreens.SetText(id, "SaveEditBox", SelectedSlot?.Name ?? "");   // the selected save's name, ready to overwrite
    }

    /// <summary>
    /// A click in a front-end window (title or Esc menu, message box, new game, save, load or import); false for any other screen.
    /// </summary>
    internal bool HandleFrontendAction(MyGuiEvent e)
    {
        if (e.Screen is "title" or "menu")
        {
            TitleAction(e);
            return true;
        }

        if (e.Screen == "message")
        {
            MessageAction(e);
            return true;
        }

        if (e.Screen == "new-game")
        {
            NewGameAction(e);
            return true;
        }

        if (e.Screen is "save" or "load" or "import")
        {
            SlotAction(e);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A button of the title or the Esc menu.
    /// </summary>
    void TitleAction(MyGuiEvent e)
    {
        // The title's buttons first close its other windows and the credits (FUN_140914a90); Load and Import close their own window when it is
        // open, New game leaves its window as it is, Credits starts them again (docs/game/ui-screens.md "Title screen").
        bool title = e.Screen == "title";
        string window = e.Widget switch
        {
            "LoadGameButton" => "load",
            "ImportGameButton" => "import",
            "NewGameButton" => "new-game",
            _ => "",
        };
        bool wasOpen = player.FaithfulScreens.IsOpen(window);
        if (title && !(e.Widget == "NewGameButton" && wasOpen)) CloseTitleWindows();

        switch (e.Widget)
        {
            case "ResumeButton": player.FaithfulScreens.Close("menu"); break;
            case Multiplayer.MultiplayerLayouts.RestartButton when !title: ConfirmRestart(); break;
            case Multiplayer.MultiplayerLayouts.UnstuckButton when !title: RequestUnstuck(); break;
            case "NewGameButton" when title || CanUseLocalSaves():
                if (!wasOpen)
                {
                    player.AdvancedOptions.AdvancedOpen = false;
                    player.FaithfulScreens.Open("new-game");
                }

                break;
            case "SaveGameButton": OpenSlots("save"); break;
            case "LoadGameButton": if (!(title && wasOpen)) OpenSlots("load"); break;
            case "ImportGameButton":
                if (!wasOpen)
                {
                    player.AdvancedOptions.AdvancedOpen = false;
                    OpenSlots("import");
                }

                break;
            case "OptionsButton": player.RaiseScreenAction(e); break;
            case Multiplayer.MultiplayerLayouts.TitleButton: player.MultiplayerDialog.Open(); break;
            case "ReplaysButton":
                player.FaithfulScreens.Close("menu");
                player.OpenReplays?.Invoke();
                break;
            case Multiplayer.TicketWindow.Button:
                player.FaithfulScreens.Close("menu");
                player.Help.Open();
                break;
            case Multiplayer.MultiplayerLayouts.MenuButton:
                player.FaithfulScreens.Close("menu");
                player.HostMenu.OpenForRole();
                break;
            case "CreditsButton":
                ShowCredits = true;
                _creditsStart = System.Diagnostics.Stopwatch.GetTimestamp();
                break;
            case "ContinueButton":
                if (ContinueSlot is { } last)
                    AskToHost(last, () => player.RaiseScreenAction(new("title", "ContinueButton", "load", last.Folder)));
                break;
            case "ExitButton":
                player.Confirm("EXIT", "Are you sure you want to exit?", () => player.RaiseScreenAction(new("menu", "ExitGameButton", "exit")));
                break;
            // In play the Esc menu's Exit offers the main menu as well (engine choice: the original asks only "Are you sure you want to exit?").
            case "ExitGameButton":
                player.Confirm("EXIT", player.HostsServer
                        ? "Return to the main menu or quit the game? The server saves the game and stops, and the other players are disconnected."
                        : player.CharactersStayOnLeave
                        ? "Your characters are in combat, near enemies or held captive and will stay in the world if you leave now. "
                            + "Return to the main menu or quit anyway?"
                        : player.Viewer.Exists && player.Viewer.SeatId == 0
                        ? "Return to the main menu or quit the game? Unsaved progress will be lost."
                        : "Return to the main menu or quit the game?",
                    () => player.RaiseScreenAction(new("menu", "MainMenuButton", "main-menu")), "MAIN MENU",
                    ("QUIT", () => player.RaiseScreenAction(new("menu", "ExitGameButton", "exit"))));
                break;
        }
    }

    /// <summary>
    /// A button of the message box: ButtonA confirms, ButtonB takes the middle choice when there is one; any of its three buttons closes it, other
    /// widgets (the text's scrollbar) do not. The split stack dialog's slider and arrows only change its amount; the rename dialog's text box only
    /// its text.
    /// </summary>
    void MessageAction(MyGuiEvent e)
    {
        if (PendingConfirmation is { SplitAmount: true } && player.StackSplitDialog.AmountAction(e)) return;
        if (PendingConfirmation is { TextInput: { } input } && input.Action(e)) return;
        if (PendingConfirmation is { Links: { } links } && links.Action(player, e)) return;
        if (e.Widget is not ("ButtonA" or "ButtonB" or "ButtonC")) return;
        if (e.Widget == "ButtonA" && PendingConfirmation is { } pending && pending.RemainingConfirmSeconds() > 0) return;

        var confirm = PendingConfirmation;
        PendingConfirmation = null;
        _scrolledConfirmation = null;
        player.ScrollBars.ForgetView("message");
        player.FaithfulScreens.Close("message");

        // A box that paused the world (a text prompt) lets it run again; a box its choice opens pauses it anew.
        player.UpdateMenuPause();
        if (e.Widget == "ButtonA") confirm?.Confirm();
        else if (e.Widget == "ButtonB" && confirm?.Middle is { } middle) middle.Act();
    }

    /// <summary>
    /// A click in the new game window: its advanced options, the start arrows, Advanced, Begin (asking first in play) and Cancel.
    /// </summary>
    void NewGameAction(MyGuiEvent e)
    {
        if (player.AdvancedOptions.AdvancedAction(e)) return;

        if (e.Widget == "CancelButton")
        {
            _scrolledStartIndex = -1;
            player.ScrollBars.ForgetView(StartDescriptionView);
            player.FaithfulScreens.Close(e.Screen);
        }
        else if (e.Widget == "LeftButton" && _starts.Count > 0)
            _startIndex = (_startIndex + _starts.Count - 1) % _starts.Count;
        else if (e.Widget == "RightButton" && _starts.Count > 0) _startIndex = (_startIndex + 1) % _starts.Count;
        else if (e.Widget == "AdvancedButton")
        {
            player.AdvancedOptions.AdvancedOpen = !player.AdvancedOptions.AdvancedOpen;
            player.AdvancedOptions.AdvancedHelp = -1;
        }
        else if (e.Widget == "BeginButton" && _starts.Count > 0)
        {
            BeginNewGame(_starts[_startIndex]);
        }
    }

    /// <summary>
    /// A click in the save, load or import window: the import's advanced options, Cancel, the ticks, the list and the window's own button.
    /// </summary>
    void SlotAction(MyGuiEvent e)
    {
        if (e.Screen == "import" && player.AdvancedOptions.AdvancedAction(e)) return;

        if (e.Widget == "CancelButton")
        {
            player.FaithfulScreens.Close(e.Screen);
            player.AdvancedOptions.AdvancedOpen = false;
        }
        else if (Array.IndexOf(TickBoxes, e.Widget) is var tick and >= 0)
        {
            if (!(e.Screen == "import" && tick < 4 && OldImportSave)) _slotTicks[tick] = !_slotTicks[tick];
        }
        else if (e.Widget == HideKenshiTick) ToggleHideKenshiSaves(e.Screen);
        else if (e.Widget == "AdvancedButton")
        {
            player.AdvancedOptions.AdvancedOpen = !player.AdvancedOptions.AdvancedOpen;
            player.AdvancedOptions.AdvancedHelp = -1;
            if (player.AdvancedOptions.AdvancedOpen && e.Screen == "import") ReadSlotDifficulty();
        }
        else if (e.Widget == "ImportButton" && SelectedSlot is { } importSlot) ImportSlot(importSlot);
        else if (e.Widget == "GamesList" && e.Action == "select") SelectSlot(e);
        else if (e.Widget == "LoadButton" && SelectedSlot is { } loadSlot) LoadSlot(loadSlot);
        else if (e.Widget == "SaveButton") SaveToSlot();
    }

    /// <summary>
    /// The load window's Kenshi saves tick; a selected save it hides is deselected.
    /// </summary>
    void ToggleHideKenshiSaves(string screen)
    {
        HideKenshiSaves = !HideKenshiSaves;
        HideKenshiSavesChanged?.Invoke(HideKenshiSaves);

        if (SelectedSlot is not null && !VisibleSlots(screen).Contains(SelectedSlot))
        {
            SelectedSlot = null;
            ReadSlotDetails();
        }
    }

    /// <summary>
    /// The import window's Import: an unreadable save is refused, in play it asks first.
    /// </summary>
    void ImportSlot(SaveSlot importSlot)
    {
        void Import() => AskToHost(importSlot, () => player.RaiseScreenAction(new("import", "ImportButton", "import", importSlot.Folder)),
            Loc.Mark("IMPORT GAME"), Loc.Mark("Import"));

        if (!_slotReadable)
            player.Notice("This save file is invalid", true);   // the original's message box for a save whose row reads ERROR
        else if (player.Viewer.Exists)
            player.Confirm("IMPORT GAME", "Import this save into a new game? Unsaved progress will be lost.", Import);
        else
            Import();
    }

    /// <summary>
    /// A row picked in the save list: its details, the import's difficulty and ticks, the save window's name box.
    /// </summary>
    void SelectSlot(MyGuiEvent e)
    {
        SelectedSlot = Slots.FirstOrDefault(s => s.Folder == e.Text);
        ReadSlotDetails();
        if (e.Screen == "import" && player.AdvancedOptions.AdvancedOpen) ReadSlotDifficulty();
        if (e.Screen == "import" && OldImportSave) Array.Fill(_slotTicks, false, 0, 4);
        if (e.Screen == "save" && SelectedSlot is { } slot)
            player.FaithfulScreens.SetText("save", "SaveEditBox", slot.Name);
    }

    /// <summary>
    /// Runs <paramref name="load"/>, which plays <paramref name="slot"/> without a server; first asks when that would play another faction than the
    /// player's own (<see cref="SaveSlotInfo.OwnClan"/>), as its squads and money then look lost: a clans game goes on when it is hosted. A clans
    /// game already played that way does not ask again. <paramref name="title"/> and <paramref name="yes"/> are the box's title and button.
    /// </summary>
    void AskToHost(SaveSlot slot, Action load, string title = "LOAD GAME", string yes = "Load")
    {
        if (player.Viewer is { Exists: true, Mode: Simulation.Player.PlayerMode.FreeClans })
        {
            load();
            return;
        }

        bool ownClan = false;
        try
        {
            ownClan = SaveCatalog.ReadInfo(slot, Multiplayer.PlayerKeyFile.KnownIdentity).OwnClan;
        }
        catch (Exception e) when (SaveCatalog.IsReadError(e))
        {
            /* the load says what is wrong with it */
        }

        if (!ownClan)
        {
            load();
            return;
        }

        player.Confirm(title, "This is a multiplayer Clans game. Loading it here plays its first faction, not your own, "
            + "which stays in the save. To go on with your faction, host it from the main menu.", load, yes,
            player.Viewer.Exists ? null : ("Host", () => player.MultiplayerDialog.OpenHost(slot.Folder)));
    }

    /// <summary>
    /// The quickload key: the quicksave slot, which a hosted game's quicksave shares, loaded by <paramref name="load"/>.
    /// </summary>
    internal void QuickLoad(Action load) =>
        AskToHost(new(Simulation.Saving.QuickSave.Name, Simulation.Saving.QuickSave.Folder(), default, Writable: true), load);

    /// <summary>
    /// The load window's Load, asking first in play.
    /// </summary>
    void LoadSlot(SaveSlot loadSlot)
    {
        void Load() => AskToHost(loadSlot, () => player.RaiseScreenAction(new("load", "LoadButton", "load", loadSlot.Folder)));

        if (player.Viewer.Exists)
            player.Confirm("LOAD GAME", "Load this save? Unsaved progress will be lost.", Load);
        else
            Load();
    }

    /// <summary>
    /// The save window's Save: an invalid name is refused, an existing Meitou save of that name is overwritten after asking.
    /// </summary>
    void SaveToSlot()
    {
        if (SaveToSlot(player.FaithfulScreens.GetText("save", "SaveEditBox"), "") is { } err)
            player.Notice(err, true);
    }

    /// <summary>
    /// Validates <paramref name="name"/> and <paramref name="relativeGroup"/> and saves into that playthrough folder (empty for root), asking
    /// confirmation when a writable save of that name already exists in the target folder. Returns a validation error message, or null when accepted.
    /// </summary>
    internal string? SaveToSlot(string name, string relativeGroup)
    {
        string relative;
        try
        {
            SaveCatalog.ValidateName(name);
            relative = string.IsNullOrEmpty(relativeGroup) ? name : relativeGroup + "/" + name;
            SaveCatalog.SlotFolder(SaveRoot is { Length: > 0 } saveRoot ? saveRoot : ".", relative);
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }

        void Save()
        {
            player.RaiseScreenAction(new("save", "SaveButton", "save", relative));
            player.FaithfulScreens.Close("save");
            player.UpdateMenuPause();
        }

        bool exists = Slots.Any(s => s.Writable
            && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(SaveRoot is { Length: > 0 } root ? SaveCatalog.RelativeGroup(root, s.Folder) : "",
                relativeGroup, StringComparison.OrdinalIgnoreCase));

        if (exists)
            player.Confirm("OVERWRITE SAVE", Loc.Tr("Overwrite save '{1}'?", name), Save);
        else
            Save();

        return null;
    }

    /// <summary>
    /// The title's other windows and the credits closed (the original's FUN_140914a90, run by every title button).
    /// </summary>
    void CloseTitleWindows()
    {
        foreach (string id in new[] { "new-game", "load", "import" }) player.FaithfulScreens.Close(id);

        _scrolledStartIndex = -1;
        player.ScrollBars.ForgetView(StartDescriptionView);
        player.MultiplayerDialog.Dismiss();
        player.AdvancedOptions.AdvancedOpen = false;
        ShowCredits = false;
    }

    /// <summary>
    /// A caption the original sets from the catalog in upper case (boost::locale's to_upper of the translation).
    /// </summary>
    internal static string UpperCaption(string id) => Loc.Tr(id).ToUpperInvariant();

    /// <summary>
    /// The save list's date: the save folder's last write, in the user's short date and time with seconds (boost::locale <c>{1,datetime}</c>,
    /// Faithful).
    /// </summary>
    string SlotDate(SaveSlot s) => player.UiMode == UiMode.Faithful ? s.ModifiedUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture)
        : s.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Binds a front-end window (title or Esc menu, new game, save, load or import, message box); false for any other screen.
    /// </summary>
    internal bool BindFrontend(string id, UiBindings b)
    {
        if (id is "title" or "menu") BindTitle(id, b);
        else if (id == "new-game") BindNewGame(b);
        else if (id is "save" or "load" or "import") BindSlotWindow(id, b);
        else if (id == "message") BindMessage(b);
        else return false;

        return true;
    }

    /// <summary>
    /// Makes the named buttons live: enabled, each its own action.
    /// </summary>
    internal static void Enable(UiBindings b, params string[] names)
    {
        foreach (string name in names)
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }
    }

    /// <summary>
    /// A wrapped text box in the generic text box's ink.
    /// </summary>
    void Paragraph(UiBindings b, string name, string text)
    {
        b.Text[name] = text;
        b.Properties[name] = new Dictionary<string, string>
        {
            ["WordWrap"] = "true",
            ["TextAlign"] = "Left Top",
            ["TextColour"] = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_GenericTextBox"),
            ["TextPadding"] = name == "InfoPanel" ? "8 8 8 8" : "12 10 12 10",
        };
    }

    /// <summary>
    /// Only controls offered by this connection take space in the game menu.
    /// </summary>
    void BindServerButtons(UiBindings b)
    {
        if (player.HostMenu.Offered)
        {
            Enable(b, Multiplayer.MultiplayerLayouts.UnstuckButton);
            b.Text[Multiplayer.MultiplayerLayouts.UnstuckButton] = UpperCaption("Unstuck");
        }
        else b.Hidden.Add(Multiplayer.MultiplayerLayouts.UnstuckButton);

        if (CanRestart)
        {
            Enable(b, Multiplayer.MultiplayerLayouts.RestartButton);
            b.Text[Multiplayer.MultiplayerLayouts.RestartButton] = UpperCaption("Restart");
        }
        else b.Hidden.Add(Multiplayer.MultiplayerLayouts.RestartButton);

        if (player.Tickets.Offered)
        {
            Enable(b, Multiplayer.TicketWindow.Button);
            b.Text[Multiplayer.TicketWindow.Button] = player.Help.Caption.ToUpperInvariant();
        }
        else b.Hidden.Add(Multiplayer.TicketWindow.Button);

        BindHostMenuButton(b);
    }

    /// <summary>
    /// The title's buttons (with Continue only while its save exists) and its credits, or the Esc menu's.
    /// </summary>
    void BindTitle(string id, UiBindings b)
    {
        Enable(b, "NewGameButton", "OptionsButton");
        bool local = CanUseLocalSaves();
        if (local) Enable(b, "LoadGameButton");
        else b.Disabled.Add("LoadGameButton");

        if (_starts.Count == 0) b.Disabled.Add("NewGameButton");

        if (id == "menu")
        {
            Enable(b, "ExitGameButton", "ResumeButton", "ReplaysButton");
            if (local && player.Viewer.Exists) Enable(b, "SaveGameButton");
            else b.Disabled.Add("SaveGameButton");

            // A multiplayer game's world is the server's: no new game from it.
            if (!local) b.Hidden.Add("NewGameButton");

            foreach (var (widget, caption) in TitleMenu.MenuCaptions) b.Text[widget] = UpperCaption(caption);

            BindServerButtons(b);
            Multiplayer.MultiplayerLayouts.PlaceMenuButtons(player.FaithfulScreens.Layout("menu"), b, player.InterfaceScale);
            return;
        }

        Enable(b, "ExitButton", "CreditsButton", "ReplaysButton", Multiplayer.MultiplayerLayouts.TitleButton);
        bool mergedImport = player.MeitouMainMenu && player.NativeMeitouHud;
        if (mergedImport)
        {
            // Import game is merged into the reworked Meitou Load Game dialog.
            b.Hidden.Add("ImportGameButton");
        }
        else
        {
            Enable(b, "ImportGameButton");
            foreach (var (widget, caption) in TitleMenu.TitleCaptions) b.Text[widget] = UpperCaption(caption);
        }

        if (player.MeitouMainMenu)
        {
            foreach (var (widget, at) in player.TitleMenu.MenuLayout(card: ContinueSlot is not null, includeImport: !mergedImport))
                b.Positions[widget] = at;
        }

        // Continue is shown only while the last save written still exists (docs/game/ui-screens.md section 3), not greyed out.
        if (ContinueSlot is not null) Enable(b, "ContinueButton");
        else b.Hidden.Add("ContinueButton");

        b.Properties["CreditsPanel"] = new Dictionary<string, string> { ["Visible"] = ShowCredits ? "true" : "false" };
        if (ShowCredits) BindCredits(b);

        b.Text["VersionText"] = player.UiMode == UiMode.Meitou ? "Meitou" : "Meitou - Faithful UI";
    }

    /// <summary>
    /// The game menu's Host menu button: shown and live only for the host of a multiplayer server, and as Players for an admin.
    /// </summary>
    void BindHostMenuButton(UiBindings b)
    {
        string button = Multiplayer.MultiplayerLayouts.MenuButton;
        b.Text[button] = UpperCaption(player.HostMenu.MenuCaption);
        if (player.HostMenu.Offered) Enable(b, button);
        else b.Hidden.Add(button);
    }

    /// <summary>
    /// From 0.85 of the panel's height, 25 pixels up a second of wall-clock time (FUN_140914230, FUN_140913880); the text goes on out of view.
    /// </summary>
    void BindCredits(UiBindings b)
    {
        var layout = player.FaithfulScreens.Layout("title");
        var panel = player.CharacterEditor.RealBounds(layout, "CreditsPanel");
        var view = player.CharacterEditor.RealBounds(layout, "CreditsPanelContent");
        double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(_creditsStart).TotalSeconds;
        float scroll = MathF.Round((float)(panel.Height * 0.85 - seconds * 25), MidpointRounding.AwayFromZero);
        b.Positions["CreditsPanelContent"] = view with
        {
            Y = view.Y + scroll,
            Height = Math.Max(view.Height, _credits.Count(c => c == '\n') * 40 * player.UiScale + 100),
        };
        b.Text["CreditsPanelContent"] = _credits;
    }

    /// <summary>
    /// The new game window: its advanced options, captions and the chosen start's name.
    /// </summary>
    void BindNewGame(UiBindings b)
    {
        player.AdvancedOptions.BindNewGamePanels(b);
        Enable(b, "CancelButton");
        Enable(b, "AdvancedButton");
        b.Text["lbChooseBeginning"] = UpperCaption("Choose your beginning");
        b.Text["AdvancedButton"] = UpperCaption("Advanced options");
        b.Text["BeginButton"] = UpperCaption("Begin");
        b.Text["CancelButton"] = UpperCaption("Cancel");
        b.Text["DescriptionPanel"] = "";

        if (_starts.Count > 0)
        {
            Enable(b, "LeftButton", "RightButton", "BeginButton");
            var start = _starts[_startIndex];
            b.Text["TitleTextBox"] = ShownText.Record(start.Id, start.Name);
        }
    }

    /// <summary>
    /// The save, load or import window: its placement, captions, ticks, the save list and its button.
    /// </summary>
    void BindSlotWindow(string id, UiBindings b)
    {
        Enable(b, "CancelButton");

        // The original scales its templates' pixel sizes with the screen (Observed: the list's 21-pixel HeightLine is 28 pixels apart at 1440
        // lines).
        b.TemplateScale = player.UiScale;
        PlaceSlotWindow(id, b);
        BindSlotCaptions(id, b);
        BindSlotTicks(id, b);
        bool faithful = BindSlotList(id, b);

        // The original's Load button is always live (a click without a selection does nothing); the fix waits for a readable save.
        if (id == "save")
            Enable(b, "SaveButton");
        else if (id == "load" && (faithful && !FixLoadButton || SelectedSlot is not null && _slotReadable))
            Enable(b, "LoadButton");

        b.Properties[id == "save" ? "SaveButton" : "LoadButton"] = new Dictionary<string, string> { ["DefaultAction"] = "true" };
    }

    /// <summary>
    /// The slot window's title, button and tick captions; the import window's Advanced and Import buttons.
    /// </summary>
    void BindSlotCaptions(string id, UiBindings b)
    {
        b.Text["lbTitle"] = UpperCaption(id switch { "save" => "Save game", "import" => "Import game", _ => "Load game" });
        b.Text["CancelButton"] = UpperCaption("Cancel");
        string button = id == "save" ? "SaveButton" : id == "import" ? "ImportButton" : "LoadButton";
        b.Text[button] = UpperCaption(id switch { "save" => "Save", "import" => "Import", _ => "Load" });
        if (id != "save") b.Text["lbResetSquadPosition"] = Loc.Tr("Reset squad positions");

        if (id == "import")
        {
            b.Text["AdvancedButton"] = UpperCaption("Advanced options");
            var ticks = new[]
            {
                ("lbImportBuildings", "Import Buildings"),
                ("lbImportResearch", "Import Research"),
                ("lbImportNPC", "Import Dead NPCs"),
                ("lbImportRelations", "Import Relations"),
            };
            foreach (var (label, caption) in ticks)
                b.Text[label] = Loc.Tr(caption);

            Enable(b, "AdvancedButton");
            if (SelectedSlot is not null) Enable(b, "ImportButton");
            else b.Disabled.Add("ImportButton");
        }
    }

    /// <summary>
    /// The ticks each window has: load the reset one, import all five, save none; Meitou's load window adds the Kenshi saves tick.
    /// </summary>
    void BindSlotTicks(string id, UiBindings b)
    {
        for (int t = 0; t < (id == "import" ? TickBoxes.Length : id == "load" ? 1 : 0); t++)
        {
            if (id == "import" && t < 4 && OldImportSave) b.Disabled.Add(TickBoxes[t]);
            else Enable(b, TickBoxes[t]);

            b.Properties[TickBoxes[t]] = new Dictionary<string, string>
            {
                ["StateSelected"] = _slotTicks[t] ? "true" : "false",
                ["Checked"] = _slotTicks[t] ? "true" : "false",
            };
        }

        if (id == "load" && player.UiMode == UiMode.Meitou)
        {
            Enable(b, HideKenshiTick);
            b.Properties[HideKenshiTick] = new Dictionary<string, string>
            {
                ["StateSelected"] = HideKenshiSaves ? "true" : "false",
                ["Checked"] = HideKenshiSaves ? "true" : "false",
            };
        }
        else if (id == "load")
        {
            b.Hidden.Add(HideKenshiTick);
            b.Hidden.Add("lbHideKenshiSaves");
        }
    }

    /// <summary>
    /// The save list and the info box; returns whether the window is Faithful's.
    /// </summary>
    bool BindSlotList(string id, UiBindings b)
    {
        var visibleSlots = VisibleSlots(id);

        // The original's save list (LoadSaveWindow, decompile of FUN_140480100, Observed): two columns, the first filling the width, the second
        // fixed at 180; the captions are localised strings (the pot has "Name" and "Date", Unknown which the window uses). Initially sorted by
        // the second, newest first. Meitou adds the save's origin to the name. addColumn takes screen pixels, not the template's (the date is cut
        // off at 1440 lines in the base game).
        // Meitou: the columns are 170 and 180 pixels at 1080 lines and grow with the UI scale, so the date fits on a 4K screen (#495); Faithful
        // keeps the original's screen pixels.
        bool faithful = player.UiMode == UiMode.Faithful;
        float columnScale = faithful ? 1 : player.UiScale;
        b.Columns["GamesList"] = [new("Name", 170 * columnScale, MyGuiResizingPolicy.Fill), new("Date", 180 * columnScale)];
        b.Sorts["GamesList"] = (1, false);

        // Faithful: the folder name as the original shows it; Meitou adds where the save comes from.
        b.Lists["GamesList"] = visibleSlots.Select(s => new UiListItem(s.Folder, $"{s.Name}   {SlotDate(s)}",
            [faithful ? s.Name : $"{s.Name}   [{(s.Writable ? "Meitou" : "Kenshi")}]", SlotDate(s)],
            // The original's comparator (FUN_14047cdb0): names without regard to case, dates by their time.
            [s.Name.ToLowerInvariant(), s.ModifiedUtc.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)])).ToArray();
        b.SelectedItems["GamesList"] = Array.FindIndex(visibleSlots, s => s == SelectedSlot);
        if (faithful) b.Text["InfoPanel"] = "";
        else Paragraph(b, "InfoPanel", _slotDetails);

        return faithful;
    }

    /// <summary>
    /// The message box: its title, text and buttons (Ok only, with a middle choice, or Yes and Cancel).
    /// </summary>
    void BindMessage(UiBindings b)
    {
        bool confirmLocked = PendingConfirmation is { } pending && pending.RemainingConfirmSeconds() > 0;
        b.Text["Root"] = PendingConfirmation?.Title ?? "";
        b.Text["MessageText"] = PendingConfirmation?.Download?.Invoke().Text ?? PendingConfirmation?.Text ?? "";
        b.Text["ButtonA"] = PendingConfirmation?.ConfirmCaption() ?? "YES";

        if (PendingConfirmation is { OkOnly: true })
        {
            Enable(b, "ButtonA");
            b.Hidden.Add("ButtonB");
            b.Hidden.Add("ButtonC");
        }
        else if (PendingConfirmation?.Middle is { } middle)
        {
            Enable(b, "ButtonA", "ButtonB", "ButtonC");
            b.Text["ButtonB"] = middle.Caption;
            b.Text["ButtonC"] = PendingConfirmation?.Cancel ?? "CANCEL";
        }
        else
        {
            Enable(b, "ButtonA", "ButtonB");
            b.Hidden.Add("ButtonC");
            b.Text["ButtonB"] = PendingConfirmation?.Cancel ?? "CANCEL";
        }

        if (confirmLocked) b.Disabled.Add("ButtonA");

        b.Properties["MessageText"] = new Dictionary<string, string> { ["Static"] = "true", ["WordWrap"] = "true" };
        b.Properties["ButtonA"] = new Dictionary<string, string> { ["DefaultAction"] = "true" };
        _messageFit.Bind(b, PendingConfirmation);
    }

    // The Faithful frontend windows' placement and their line panels (docs/game/ui-screens.md "Title screen", "Load and save windows", "Start
    // window").
    /// <summary>
    /// The load and save windows at the layout's size, centred on the screen in play and with their left edge at the screen's centre on the title
    /// (the end of FUN_140480100); the import window at 0.5 and 0.05 of the screen with its advanced options under it (FUN_140481130).
    /// </summary>
    void PlaceSlotWindow(string id, UiBindings b)
    {
        if (id == "import")
        {
            player.AdvancedOptions.BindAdvancedPanels(id, b);
            if (!player.AdvancedOptions.AdvancedOpen) b.Hidden.Add("advanced-Root");

            return;
        }

        var root = player.FaithfulScreens.Layout(id).Roots[0];
        var size = root.Position.RelativeTo(new(0, 0, player.Width, player.Height), root.RealPosition);
        float w = Math.Min(size.Width * player.InterfaceScale, player.Width), h = Math.Min(size.Height * player.InterfaceScale, player.Height);
        float x = player.TitleOpen && !player.MeitouMainMenu ? Math.Min(player.Width / 2f, player.Width - w) : (player.Width - w) / 2;
        b.Positions[root.Name] = new(x, (player.Height - h) / 2, w, h);

        // Meitou: the save list ends above the buttons' row, where the Kenshi saves tick goes (WithSaveFilter).
        if (id == "load" && player.UiMode == UiMode.Meitou)
            b.Positions["GamesList"] = new(x + 0.0102941f * w, (player.Height - h) / 2 + 0.135385f * h, 0.644118f * w, 0.69f * h);
    }

    /// <summary>
    /// The load window with a Meitou row under its list: a tick that hides the base game's saves, styled as the reset tick (hidden in Faithful).
    /// </summary>
    internal static MyGuiLayout WithSaveFilter(MyGuiLayout load)
    {
        var root = load.Roots[0];

        static MyGuiWidget Row(string type, string name, string skin, UiRect at, Dictionary<string, string> properties) =>
            new(type, name, skin, "", "Left Bottom", at, true, properties, new Dictionary<string, string>(), []);

        MyGuiWidget[] row =
        [
            Row("TextBox", "lbHideKenshiSaves", "Kenshi_GenericTextBoxFlat", new(0.0102941f, 0.836923f, 0.58f, 0.123077f),
                new() { ["Caption"] = "Hide Kenshi saves", ["TextAlign"] = "Left VCenter" }),
            Row("Button", HideKenshiTick, "Kenshi_TickBoxSkin", new(0.6029412f, 0.844615f, 0.0514706f, 0.107692f), []),
        ];
        return load with { Roots = [root with { Children = [.. root.Children, .. row] }, .. load.Roots.Skip(1)] };
    }

    /// <summary>
    /// Scrolls Faithful UI's new-game start description panel under the pointer (<see cref="AddStartLines"/>); false elsewhere or while it fits.
    /// </summary>
    internal bool StartWheel(Vector2 p, float steps) =>
        player.FaithfulScreens.IsOpen("new-game") && player.ScrollBars.ViewWheel(StartDescriptionView, p, steps, 48f * player.UiScale);

    /// <summary>
    /// The lines of a DatapanelGUI over the arranged widget <paramref name="panel"/>, in its rows (<see cref="DatapanelRows"/>;
    /// <paramref name="rows"/> a screen, 55 by default, the start window sets 40), the label from 3 % of the width and 96 % wide, a value
    /// right-aligned in 93 % from the same place. The last label of a <paramref name="lastWraps"/> panel is a wrapped paragraph down to the
    /// panel's bottom (the start's description), scrolling with a vertical bar when <paramref name="scrollView"/> and <paramref name="scrollBar"/>
    /// are given and the wrapped text overflows the panel.
    /// </summary>
    internal void AddDatapanel(List<UiControl> controls, string panel, IReadOnlyList<(string Label, string Value)> lines, bool lastWraps,
        float rows = DatapanelRows.DefaultPerScreen, string? scrollView = null, string? scrollBar = null)
    {
        if (controls.FirstOrDefault(c => c.Name == panel) is not { } host) return;

        var area = host.Bounds;
        var grid = DatapanelRows.For(area.Height, rows, player.Height);
        float pitch = grid.Pitch;
        var clip = area.Intersect(host.Clip ?? area);
        string ink = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_TextboxStandardText");

        float scroll = 0f;
        float lastHeight = 0f;
        if (scrollView is not null && scrollBar is not null && lastWraps && lines.Count > 0)
        {
            scroll = MeasureDatapanelScroll(controls, scrollView, scrollBar, ref area, grid, lines[^1].Label, lines.Count - 1, ink, clip,
                out lastHeight);
        }

        float width = area.Width;
        var textClip = clip.Intersect(area);

        for (int i = 0; i < lines.Count; i++)
        {
            var (label, value) = lines[i];
            float top = area.Y + grid.Top(i) - scroll;
            bool wrap = lastWraps && i == lines.Count - 1;
            float boxHeight = wrap ? MathF.Max(lastHeight, area.Height - grid.Top(i)) : pitch;
            var labelBounds = new UiRect(area.X + 0.03f * width, top, (wrap ? 0.96f : value.Length > 0 ? 0.93f : 0.96f) * width, boxHeight);
            controls.Add(new($"{panel}-label-{i}", "TextBox", labelBounds, label, "", "Kenshi_TextboxStandardText", true,
                new Dictionary<string, string>
                {
                    ["TextAlign"] = "Left Top",
                    ["TextColour"] = ink,
                    ["WordWrap"] = wrap ? "true" : "false",
                },
                Vector4.Zero, Pickable: false, Clip: textClip));
            if (value.Length == 0) continue;

            controls.Add(new($"{panel}-value-{i}", "TextBox", new(area.X + 0.03f * width, top, 0.93f * width, pitch), value, "",
                "Kenshi_TextboxStandardText", true,
                new Dictionary<string, string>
                {
                    ["TextAlign"] = "Right Top",
                    ["TextColour"] = ink,
                },
                Vector4.Zero, Pickable: false, Clip: textClip));
        }
    }

    /// <summary>
    /// Measures whether a wrapped final line of a DatapanelGUI overflows <paramref name="area"/> and, when it does, attaches its vertical scrollbar
    /// via <see cref="ScrollBars.DatapanelView"/> (narrowing <paramref name="area"/>) and returns the scroll offset and wrapped height.
    /// </summary>
    float MeasureDatapanelScroll(List<UiControl> controls, string scrollView, string scrollBar, ref UiRect area, DatapanelRows grid,
        string text, int lineIndex, string ink, UiRect clip, out float textHeight)
    {
        textHeight = 0f;
        if (!player.CanMeasureUiText)
        {
            player.ScrollBars.ForgetView(scrollView);
            return 0f;
        }

        float top = grid.Top(lineIndex);
        float fullHeight = MeasureDatapanelText(text, 0.96f * area.Width, ink);
        if (top + fullHeight <= area.Height + 0.5f)
        {
            player.ScrollBars.ForgetView(scrollView);
            return 0f;
        }

        float narrowWidth = MathF.Max(0f, area.Width - player.ScrollBars.DatapanelBarWidth);
        textHeight = MeasureDatapanelText(text, 0.96f * narrowWidth, ink);
        float canvas = top + textHeight + 0.03f * area.Height;
        return player.ScrollBars.DatapanelView(scrollView, scrollBar, controls, ref area, canvas, grid.Pitch, clip);
    }

    /// <summary>
    /// Measures the wrapped pixel height of <paramref name="text"/> in a <c>Kenshi_TextboxStandardText</c> box <paramref name="width"/> wide.
    /// </summary>
    float MeasureDatapanelText(string text, float width, string ink)
    {
        if (text.Length == 0 || width <= 0f) return 0f;

        var probe = new UiControl("probe", "TextBox", new(0f, 0f, width, 100f), text, "", "Kenshi_TextboxStandardText", true,
            new Dictionary<string, string>
            {
                ["TextAlign"] = "Left Top",
                ["TextColour"] = ink,
                ["WordWrap"] = "true",
            },
            Vector4.Zero, Pickable: false);
        return player.UiTextHeight(probe, player.StandardPixels);
    }

    /// <summary>
    /// The message box with its buttons centred as a group and its text in the palette's light Main colour, in both modes (Meitou's choice for
    /// readability: the base game leaves them where the layout puts them, left of centre, and the text in dark ink on the dark window).
    /// </summary>
    internal void StyleMessageBox(List<UiControl> controls)
    {
        if (controls.FirstOrDefault(c => c.Name == "Root") is not { } root) return;

        _messageFit.Measure(controls, PendingConfirmation);

        if (PendingConfirmation is { SplitAmount: true }) player.StackSplitDialog.AddAmountRow(controls);
        if (PendingConfirmation is { TextInput: { } input }) input.AddRow(player, controls);
        if (PendingConfirmation is { Links: { } links }) links.AddRows(player, controls);

        string[] buttons = [.. new[] { "ButtonA", "ButtonB", "ButtonC" }.Where(n => controls.Any(c => c.Name == n))];

        if (buttons.Length > 0)
        {
            var bounds = buttons.Select(n => controls.Last(c => c.Name == n).Bounds).ToArray();
            float left = bounds.Min(r => r.X), right = bounds.Max(r => r.X + r.Width);
            float dx = root.Bounds.X + (root.Bounds.Width - (right - left)) / 2 - left;

            for (int i = 0; i < controls.Count; i++)
            {
                if (buttons.Any(n => controls[i].Name == n || controls[i].Name.StartsWith(n + "@", StringComparison.Ordinal)))
                    controls[i] = controls[i] with { Bounds = controls[i].Bounds with { X = controls[i].Bounds.X + dx } };
            }
        }

        for (int i = 0; i < controls.Count; i++)
        {
            if (controls[i].Name == "MessageText" || controls[i].Properties.GetValueOrDefault("CaptionOwner") == "MessageText")
            {
                var properties = new Dictionary<string, string>(controls[i].Properties) { ["TextColour"] = PlayerInterface.MainColour };
                controls[i] = controls[i] with { Properties = properties };
            }
        }

        ScrollMessageText(controls);
        if (PendingConfirmation?.Download?.Invoke() is { } progress && controls.FirstOrDefault(c => c.Name == "MessageText") is { } text)
        {
            float height = 10 * player.UiScale;
            var bounds = text.Bounds;
            var bar = new UiRect(bounds.X, bounds.Y + bounds.Height - height, bounds.Width, height);
            ProgressLine.Add(controls, player.UiResources, player.Width, player.Height, bar, progress.Fraction, "mod-download-", text.Clip);
        }
    }

    /// <summary>
    /// Adds a vertical scrollbar to Faithful UI's <c>MessageText</c> when its wrapped body overflows its box (a long multiplayer mod mismatch list,
    /// #2684); a new confirmation starts at the top.
    /// </summary>
    void ScrollMessageText(List<UiControl> controls)
    {
        if (!ReferenceEquals(_scrolledConfirmation, PendingConfirmation))
        {
            _scrolledConfirmation = PendingConfirmation;
            player.ScrollBars.ForgetView("message");
        }

        if (PendingConfirmation is null or { SplitAmount: true } or { TextInput: not null } or { Links: not null } || !player.CanMeasureUiText)
        {
            if (PendingConfirmation?.Links is null) player.ScrollBars.ForgetView("message");
            return;
        }

        int textIdx = controls.FindIndex(c => c.Properties.GetValueOrDefault("CaptionOwner") == "MessageText");
        if (textIdx < 0) textIdx = controls.FindIndex(c => c.Name == "MessageText");
        if (textIdx < 0) return;

        var text = controls[textIdx];
        float bar = 17f * player.UiScale;
        float maximum = MessageOverflow(text, bar, out float content);
        if (maximum <= 0f)
        {
            player.ScrollBars.ForgetView("message");
            return;
        }

        var view = text.Bounds;
        float scroll = Math.Clamp(player.ScrollBars.InventoryScroll.GetValueOrDefault("message"), 0f, maximum);
        player.ScrollBars.ViewSteps["message"] = MathF.Max(24f * player.UiScale, player.StandardPixels * 2f);
        player.ScrollBars.InventoryScroll["message"] = scroll;
        player.ScrollBars.InventoryViews["message"] = (view, maximum);

        ScrollMessageControls(controls, text, bar, scroll);
        var track = new UiRect(view.X + view.Width - bar, view.Y, bar, view.Height);
        player.ScrollBars.AddScrollBar("message", controls, track, view.Height, content, scroll, maximum, text.Clip);
    }

    /// <summary>
    /// How far the message text <paramref name="text"/>, wrapped beside a bar <paramref name="bar"/> wide, overflows its box (0: it fits, or the box
    /// is too small for a bar); its wrapped height in <paramref name="content"/>.
    /// </summary>
    float MessageOverflow(UiControl text, float bar, out float content)
    {
        var view = text.Bounds;
        content = 0f;
        if (view.Width <= bar + 10f || view.Height <= 10f) return 0f;

        var measured = text with { Bounds = view with { Width = view.Width - bar } };
        content = player.UiTextHeight(measured, player.StandardPixels);
        return content > view.Height + 0.5f ? content - view.Height : 0f;
    }

    /// <summary>
    /// Narrows the message text's controls (<see cref="IsMessageText"/>) beside the bar, clips them to the box of <paramref name="text"/> and
    /// shows them scrolled by <paramref name="scroll"/>, top-aligned.
    /// </summary>
    static void ScrollMessageControls(List<UiControl> controls, UiControl text, float bar, float scroll)
    {
        var view = text.Bounds;
        float narrowed = view.Width - bar;
        var clip = text.Clip is { } existing ? view.Intersect(existing) : view;
        string shown = scroll.ToString(CultureInfo.InvariantCulture);
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (!IsMessageText(c)) continue;

            var props = new Dictionary<string, string>(c.Properties)
            {
                ["TextAlign"] = "Left Top",
                ["TextScroll"] = shown,
            };
            controls[i] = c with
            {
                Bounds = c.Bounds with { Width = MathF.Min(c.Bounds.Width, narrowed) },
                Clip = clip,
                Properties = props,
            };
        }
    }

    /// <summary>
    /// Whether <paramref name="c"/> is the message box's text or a caption part drawn for it (<c>CaptionOwner</c> <c>MessageText</c>).
    /// </summary>
    static bool IsMessageText(UiControl c) => c.Name == "MessageText" || c.Properties.GetValueOrDefault("CaptionOwner") == "MessageText";

    /// <summary>
    /// The start's lines (FUN_140916620): difficulty, cash, play style as the record has them (not translated), then its description; scrolls with
    /// a vertical bar when the wrapped description overflows <c>DescriptionPanel</c>.
    /// </summary>
    internal void AddStartLines(List<UiControl> controls)
    {
        if (_starts.Count == 0)
        {
            _scrolledStartIndex = -1;
            player.ScrollBars.ForgetView(StartDescriptionView);
            return;
        }

        if (_scrolledStartIndex != _startIndex)
        {
            _scrolledStartIndex = _startIndex;
            player.ScrollBars.ForgetView(StartDescriptionView);
        }

        var start = _starts[_startIndex];
        AddDatapanel(controls, "DescriptionPanel",
        [
            (Loc.Tr("Difficulty:"), ShownText.Record(start.Id, start.Difficulty, "difficulty")),
            (Loc.Tr("Cash:"), "c." + start.Money.ToString(CultureInfo.InvariantCulture)),
            (Loc.Tr("Play Style:"), ShownText.Record(start.Id, start.Style, "style")),
            (ShownText.Record(start.Id, start.Description, "description"), ""),
        ], lastWraps: true, rows: 40, scrollView: StartDescriptionView, scrollBar: StartDescriptionBar);
    }

    /// <summary>
    /// The selected save's lines in the info box (FUN_14047e780): its date, the CAMERA's version ("Ancient" when it has none), faction name, money,
    /// members, area and day; empty while nothing is selected.
    /// </summary>
    internal void AddSlotInfo(List<UiControl> controls)
    {
        if (SelectedSlot is not { } slot || _slotInfo is not { } info) return;

        AddDatapanel(controls, "InfoPanel",
        [
            (Loc.Tr("Date"), SlotDate(slot)), (Loc.Tr("File version"), info.Version.Length > 0 ? info.Version : Loc.Tr("Ancient")),
            (Loc.Tr("Faction name"), info.Faction), (Loc.Tr("Funds"), "c." + info.Funds.ToString(CultureInfo.InvariantCulture)),
            (Loc.Tr("Members size"), info.Members.ToString(CultureInfo.InvariantCulture)), (Loc.Tr("Location"), info.Area),
            (Loc.Tr("Day"), info.Day.ToString(CultureInfo.InvariantCulture)),
        ], lastWraps: false);
    }
}
