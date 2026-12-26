using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Editing;

namespace Meitou.Game.Editor;

/// <summary>
/// The character editor (<c>CharacterEditWindow</c>, layout <c>Kenshi_CharacterEditor</c>; docs/characters.md "Character editor"): the start's
/// characters after a new game, or one character at a plastic surgeon. The window edits <see cref="CharacterDraft"/>s, shows them on the characters
/// in the world (<see cref="EditorPreview"/>), and on CONFIRM sends each one as an <see cref="EditCharacter"/> command; nothing in the world changes
/// before that.
/// </summary>
sealed class CharacterEditorPanel(PlayerInterface player)
{
    #region Editor session

    /// <summary>
    /// One opening of the editor: what it edits (a new game's characters or a surgeon's patient), the characters with their drafts, and the camera.
    /// </summary>
    internal sealed class EditorSession(EditKind kind, IReadOnlyList<CharacterId> characters, IReadOnlySet<CharacterId> animals,
        CharacterId surgeon, bool paid = false)
    {
        /// <summary>
        /// A surgeon's dialogue took the money already (<see cref="EditCharacter.Paid"/>).
        /// </summary>
        public bool Paid { get; } = paid;

        /// <summary>
        /// The starting town selected for the whole squad.
        /// </summary>
        public SpawnTownPicker? SpawnTowns { get; init; }

        /// <summary>
        /// The debug menu's Edit characters window opened it: the edits apply to any character (<see cref="EditCharacter.AnyCharacter"/>).
        /// </summary>
        public bool AnyCharacter { get; init; }
        /// <summary>
        /// Whether this session may change the shown character's race and gender: at creation, or in the debug menu's Edit characters window.
        /// </summary>
        public bool CanChangeRaceAndSex => Kind == EditKind.Creation || AnyCharacter;
        /// <summary>
        /// Whether the editor makes the start's characters or a plastic surgeon edits one.
        /// </summary>
        public EditKind Kind { get; } = kind;
        /// <summary>
        /// The characters listed, in the order the arrows step through.
        /// </summary>
        public IReadOnlyList<CharacterId> Characters { get; } = characters;
        /// <summary>
        /// The plastic surgeon (none at creation).
        /// </summary>
        public CharacterId Surgeon { get; } = surgeon;
        /// <summary>
        /// The index of the character shown in <see cref="Characters"/>.
        /// </summary>
        public int Index;
        /// <summary>
        /// The tab shown (body, face, hair).
        /// </summary>
        public EditorTab Tab = EditorTab.Body;
        /// <summary>
        /// Whether the characters are shown with their clothes on.
        /// </summary>
        public bool Clothes = true;
        /// <summary>
        /// Whether simulation bulge layers marked <see cref="ModLookBulges.HideableInEditor"/> are shown in the editor preview.
        /// </summary>
        public bool ShowModShapes = true;
        /// <summary>
        /// The drafts made so far, by character.
        /// </summary>
        public Dictionary<CharacterId, CharacterDraft> Drafts { get; } = [];
        /// <summary>
        /// Each drafted character's name when its draft was made, to tell a renamed one.
        /// </summary>
        public Dictionary<CharacterId, string> StartNames { get; } = [];
        /// <summary>
        /// The animals among <see cref="Characters"/>: listed and shown, but only their name can be changed (<c>FUN_1405efd60</c>); no draft is made
        /// of them.
        /// </summary>
        public IReadOnlySet<CharacterId> Animals { get; } = animals;
        /// <summary>
        /// The animals' names as typed in NameText.
        /// </summary>
        public Dictionary<CharacterId, string> AnimalNames { get; } = [];
        /// <summary>
        /// The characters shown so far: CONFIRM asks first when some never were.
        /// </summary>
        public HashSet<CharacterId> Shown { get; } = [];
        /// <summary>
        /// The next seed of a random roll (randomise, a race change); counts up from the tick count at opening.
        /// </summary>
        public int Seed = Environment.TickCount;
        /// <summary>
        /// Where the RACE and SUBRACE arrows stand in the offered races (the group, the race in it), as the original keeps it (<c>FUN_1405efd60</c>
        /// sets it on showing a character, the arrows <c>FUN_1405efb40</c> and its three twins step it): a race listed by several groups keeps
        /// the group it was reached in. Null until set; read through <see cref="RaceSlotOf"/>.
        /// </summary>
        public (int Group, int Race)? RaceSlot;
        /// <summary>
        /// The character shown.
        /// </summary>
        public CharacterId Current => Characters[Index];
        /// <summary>
        /// The camera's orbit round the shown character.
        /// </summary>
        public EditorOrbit Orbit { get; } = new();
        /// <summary>
        /// The character the camera's orbit was last set for.
        /// </summary>
        public CharacterId OrbitCharacter;
        /// <summary>
        /// The mouse button dragging the orbit and where the pointer was last; null while none drags.
        /// </summary>
        public (Host.Input.MouseButton Button, Vector2 Last)? Drag;
    }

    /// <summary>
    /// The editor's session; null while it is closed.
    /// </summary>
    internal EditorSession? Editor;
    /// <summary>
    /// The game data and the install root the editor reads races and editor limits from (the host sets them).
    /// </summary>
    public (GameDatabase Db, string InstallRoot)? EditorData { get; set; }

    /// <summary>
    /// The looks the editor shows on the characters in the world while it has drafts of them.
    /// </summary>
    internal EditorPreviews Previews => field ??= new(this);

    /// <summary>
    /// IMPORT and EXPORT, and the import dialog.
    /// </summary>
    internal EditorBodyFiles Files => field ??= new(player, this);

    /// <summary>
    /// The RACE STATS panel.
    /// </summary>
    internal EditorRaceStats RaceStats => field ??= new(player, this);

    /// <summary>
    /// The name box's retry button: takes a new name from the name pool.
    /// </summary>
    internal EditorNames Names => field ??= new();

    #endregion

    #region Editor control

    /// <summary>
    /// Starter already presented, so frames still in flight after confirmation cannot reopen the editor.
    /// </summary>
    CharacterId _presentedStarter = CharacterId.None;

    /// <summary>
    /// Wait for the first view containing the starter and its appearance. No local loading or world pause is needed.
    /// </summary>
    internal void PollStarter()
    {
        var starter = player.Viewer.Starter;
        if (!_presentedStarter.IsNone && starter != _presentedStarter)
        {
            if (Editor is { Kind: EditKind.Creation } session && session.Characters.Contains(_presentedStarter)) CloseEditor();
            _presentedStarter = CharacterId.None;
        }

        if (starter.IsNone || starter == _presentedStarter || EditorOpen || player.TitleOpen || player.ModalOpen) return;

        var characters = player.Viewer.CreationMembers.Count > 0
            ? ReadyMembers(player.Viewer.CreationMembers)
            : player.Viewer.InCreation ? CreationSquad() : [starter];
        if (characters.Count == 0) return;

        if (OpenEditor(EditKind.Creation, characters)) _presentedStarter = starter;
    }

    /// <summary>
    /// Returns <paramref name="members"/> once all of them have arrived in the current snapshot with their appearances; empty while waiting.
    /// </summary>
    IReadOnlyList<CharacterId> ReadyMembers(IReadOnlyList<CharacterId> members)
    {
        var snapshot = player.Session.CurrentSnapshot;
        return members.All(id => snapshot.Characters.Any(c => c.Id == id && c.Appearance is not null)) ? members : [];
    }

    /// <summary>
    /// Every member of the starting squads once all of them have arrived in the current snapshot with their appearances; empty while waiting.
    /// </summary>
    IReadOnlyList<CharacterId> CreationSquad()
    {
        var members = player.Session.CurrentSnapshot.PlayerSquads.SelectMany(s => s.Members).ToList();
        return members.Count == 0 ? [] : ReadyMembers(members);
    }

    /// <summary>
    /// Whether the editor's window is open with a session.
    /// </summary>
    public bool EditorOpen => Editor is not null && player.FaithfulScreens.IsOpen("editor");
    /// <summary>
    /// The character the editor shows and its tab, for the host's camera; null while the editor is closed.
    /// </summary>
    public (CharacterId Character, EditorTab Tab)? EditorFocus => EditorOpen ? (Editor!.Current, Editor.Tab) : null;
    /// <summary>
    /// Every character the open editor edits, the shown one included; empty while it is closed.
    /// </summary>
    public IReadOnlyList<CharacterId> EditorCharacters => EditorOpen ? Editor!.Characters : [];
    /// <summary>
    /// Whether the open editor lists <paramref name="id"/> as an animal (its page offers the name only).
    /// </summary>
    public bool IsEditorAnimal(CharacterId id) => EditorOpen && Editor!.Animals.Contains(id);
    /// <summary>
    /// The host draws the editor's scene in the world (the Meitou bar, <see cref="EditorBar"/>): the backdrop is left out.
    /// </summary>
    public bool EditorInWorld { get; set; }

    /// <summary>
    /// Opens the editor for <paramref name="characters"/> (the start's squad at creation; one character at a surgeon). Animals are listed too, as the
    /// original's window takes every character it is given (<c>FUN_1405f4dd0</c>): the Guy with a Dog start's dog is its second character. Characters
    /// without a look are left out; nothing opens when none is left. With <paramref name="anyCharacter"/> (the debug menu's Edit characters window)
    /// the edits apply to characters of any faction.
    /// </summary>
    public bool OpenEditor(EditKind kind, IReadOnlyList<CharacterId> characters, CharacterId surgeon = default, bool paid = false,
        bool anyCharacter = false)
    {
        if (EditorData is null) return false;
        var listed = new List<CharacterId>();
        var animals = new HashSet<CharacterId>();
        foreach (var id in characters)
        {
            if (player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id)?.Appearance is not { } look) continue;
            if (look.Animal is not null) animals.Add(id);
            else if (RecordOf(look) is null) continue;
            listed.Add(id);
        }
        if (listed.Count == 0) return false;

        // Opened in play (the original's mode 1), the editor grows back the listed humans' shaven hair (FUN_1405f4dd0).
        if (kind != EditKind.Creation) player.Say(new InPlayEditorOpened(listed) { Tick = player.Session.CommandTick });
        Editor = new EditorSession(kind, listed, animals, surgeon, paid)
        {
            AnyCharacter = anyCharacter,
            SpawnTowns = kind == EditKind.Creation && player.Viewer.SpawnTowns is { Count: > 1 } towns ? new SpawnTownPicker(towns) : null,
        };
        player.FaithfulScreens.ClearSelection("editor", "SpawnTown");
        Previews.Clear();
        player.FaithfulScreens.Open("editor");
        ShowEditorCharacter();
        player.UpdateMenuPause();
        return true;
    }

    /// <summary>
    /// The CHARACTER (or animal) record of a look: its loadout's appearance record, else its body's.
    /// </summary>
    static Data.Fcs.FcsRecord? RecordOf(CharacterAppearance look) => look.Loadout?.Appearance.Record ?? look.Body?.Record;

    /// <summary>
    /// The session's draft of a character, made from its look on first use; null for an animal or a character without a look.
    /// </summary>
    internal CharacterDraft? Draft(CharacterId id)
    {
        if (Editor is null || EditorData is not { } data || Editor.Animals.Contains(id)) return null;
        if (Editor.Drafts.TryGetValue(id, out var draft)) return draft;
        if (player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is not { Appearance: { } look } snapshot
                || RecordOf(look) is not { } record)
            return null;
        // A save's race from a mod no longer loaded: the race the character is drawn with (#1344), not the data's first race.
        draft = new CharacterDraft(data.Db, data.InstallRoot, record, snapshot.Name, look.Race) { Creation = Editor.Kind == EditKind.Creation };
        Editor.Drafts[id] = draft;
        Editor.StartNames[id] = snapshot.Name;
        return draft;
    }

    /// <summary>
    /// Shows the current character: its name in NameText, selected in the world; at creation a race the editor does not offer becomes the first
    /// offered one.
    /// </summary>
    void ShowEditorCharacter()
    {
        if (Editor is null) return;
        Editor.Shown.Add(Editor.Current);
        if (Editor.Animals.Contains(Editor.Current))
        {
            player.FaithfulScreens.SetText("editor", "NameText", AnimalName(Editor, Editor.Current));
            player.Select([Editor.Current], false);
            return;
        }
        if (Draft(Editor.Current) is not { } draft) return;

        // Showing a character places the race arrows afresh from its race (FUN_1405efd60).
        Editor.RaceSlot = null;

        // At creation a character of a race the editor doesn't offer (a start's `force race`) takes the first offered race (FUN_1405efd60).
        if (Editor.Kind == EditKind.Creation && EditorData is { } data && EditorRaces(data.Db) is [{ } first, ..] groups
                && IndexOf(groups, draft.Race) < 0)
            draft.SetRace(first.Races[0], Editor.Seed++);
        player.FaithfulScreens.SetText("editor", "NameText", draft.Name);
        player.Select([Editor.Current], false);
    }

    /// <summary>
    /// Closes the editor (and its file dialog) and drops the session and its previews.
    /// </summary>
    internal void CloseEditor()
    {
        player.FaithfulScreens.Close("file");
        player.FaithfulScreens.Close("editor");
        Editor = null;
        Previews.Clear();
        player.UpdateMenuPause();
    }

    #endregion

    #region Editor scene

    /// <summary>
    /// The ImageBox texture name of the renderer's stage picture (<see cref="Meitou.Game.Rendering.Characters.CharacterRenderer.StageTexture"/>).
    /// </summary>
    public const string StageTexture = "meitou:stage";
    /// <summary>
    /// Finds a game asset's path by file name (the host sets it); null for one not found.
    /// </summary>
    internal Func<string, string?>? FindAsset;
    /// <summary>
    /// The path of <c>SandyGround.dds</c>, the scene's ground, found once; empty when it is missing.
    /// </summary>
    string? _groundFile;

    /// <summary>
    /// The editor's scene behind its panels (the original's compositor <c>Kenshi_Character_Editor</c>): <c>SandyGround.dds</c> over the whole window,
    /// stretched as the original's full-screen quad is, and the character's picture on it. First in the screen's controls, so the panels draw over
    /// both.
    /// </summary>
    internal List<UiControl> EditorBackdrop()
    {
        var backdrop = new List<UiControl>();
        if (player.UiTextures is not { } textures || EditorInWorld) return backdrop;
        _groundFile ??= FindAsset?.Invoke("SandyGround.dds") ?? "";
        var all = new UiRect(0, 0, player.Width, player.Height);
        // A sand colour first, so the window is covered before the ground texture is decoded.
        backdrop.Add(new("editor-base", "Widget", all, "", "", "", true, new Dictionary<string, string>(),
            new Vector4(0.42f, 0.40f, 0.34f, 1), Pickable: false));
        if (_groundFile.Length > 0 && textures.IconReady(_groundFile))
            backdrop.Add(new("editor-ground", "ImageBox", all, "", "", "", true,
                new Dictionary<string, string> { ["ImageTexture"] = Rendering.Ui.UiPainter.IconTexture(_groundFile) },
                Vector4.Zero, Pickable: false));
        if (textures.HasTexture(StageTexture))
            backdrop.Add(new("editor-stage", "ImageBox", all, "", "", "", true,
                new Dictionary<string, string> { ["ImageTexture"] = StageTexture, ["ImageFlipV"] = "true" }, Vector4.Zero, Pickable: false));
        return backdrop;
    }

    /// <summary>
    /// The idle stance the editor shows a character in: its draft's <c>idle stance</c> (the original's preview plays the chosen stance; the world's
    /// idles are the simulation's), or null while the editor is closed or has no draft of it. An animal keeps the simulation's idle: the stance is a
    /// human clip its skeleton lacks, and it stood frozen in its binding pose (#337).
    /// </summary>
    public string? EditorIdle(CharacterId id) =>
        EditorOpen && !Editor!.Animals.Contains(id) && Editor.Drafts.TryGetValue(id, out var draft)
            && draft.Record.Strings.GetValueOrDefault("idle stance") is { Length: > 0 } stance ? stance : null;

    public bool TurnEditor(float yaw, float? elevation = null, float? distance = null)
    {
        if (EditorView() is null) return false;

        Editor!.Orbit.SetYaw(yaw);
        if (elevation is { } height) Editor.Orbit.SetElevation(height);
        if (distance is { } far) Editor.Orbit.SetDistance(far);
        return true;
    }

    /// <summary>
    /// The editor's camera for the host: the character, the orbit and whether it is on the head. The orbit starts over when the tab changes between
    /// the body and the head (FACE and HAIR share one view) or the character changes, as the original's camera resets then.
    /// </summary>
    public (CharacterId Character, float Yaw, float Elevation, float Distance, bool Head)? EditorView()
    {
        if (!EditorOpen || Editor is not { } s) return null;
        bool head = s.Tab != EditorTab.Body && !s.Animals.Contains(s.Current);   // an animal is always shown whole (FUN_1405efd60)
        if (s.Orbit.Head != head || s.OrbitCharacter != s.Current)
        {
            s.Orbit.Reset(head);
            s.OrbitCharacter = s.Current;
            s.Drag = null;
        }
        return (s.Current, s.Orbit.Yaw, s.Orbit.Elevation, s.Orbit.Distance, head);
    }

    #endregion

    #region Pointer and actions

    /// <summary>
    /// Whether <paramref name="p"/> is on the editor's scene rather than on one of its panels or a window above it (the editor's screen is modal:
    /// what no widget of it covers counts as the scene).
    /// </summary>
    bool OverEditorScene(Vector2 p) => player.FaithfulScreens.OpenScreens[^1] == "editor"
        && (player.NativeMeitouHud
            ? !player.HudComposer!.ContainsOverlay(p)
            : player.FaithfulScreens.HitTest(p) is { Control.Name: "modal" });

    /// <summary>
    /// A mouse button pressed away from the editor's panels starts turning the camera; false when the press belongs to a panel.
    /// </summary>
    internal bool EditorPointerDown(Host.Input.MouseButton button, Vector2 p)
    {
        if (!EditorOpen || !player.UiVisible || Editor is not { } s || !OverEditorScene(p)) return false;
        s.Drag = (button, p);
        return true;
    }

    /// <summary>
    /// Moves the camera's orbit while a button drags it; false when none does.
    /// </summary>
    internal bool EditorPointerMove(Vector2 p)
    {
        if (Editor?.Drag is not { } drag) return false;
        Editor.Orbit.Drag(p.X - drag.Last.X, p.Y - drag.Last.Y);
        Editor.Drag = (drag.Button, p);
        return true;
    }

    /// <summary>
    /// A button went up: the drag it held ends.
    /// </summary>
    internal void EditorPointerUp(Host.Input.MouseButton button)
    {
        if (Editor?.Drag is { } drag && drag.Button == button) Editor.Drag = null;
    }

    /// <summary>
    /// The wheel over a list row (face, hair, beard) steps its choice, as its arrows do (Meitou); away from the panels it zooms the camera.
    /// </summary>
    internal bool EditorWheel(Vector2 p, float steps)
    {
        if (!EditorOpen || Editor is not { } s) return false;
        if (PickerWheel(s, p, steps)) return true;
        if (!OverEditorScene(p)) return false;

        s.Orbit.Zoom(steps);
        return true;
    }

    /// <summary>
    /// Steps the list row under <paramref name="p"/> one choice: back for the wheel up, on for the wheel down (as a bar moves); false off a list
    /// row or on a disabled one.
    /// </summary>
    bool PickerWheel(EditorSession s, Vector2 p, float steps)
    {
        if (steps == 0 || Draft(s.Current) is not { } draft || EditorRowAt(p) is not { } row) return false;
        if (draft.Controls(s.Tab).ElementAtOrDefault(row) is not { IsPicker: true, Enabled: true } control) return false;

        draft.Step(control, steps > 0 ? -1 : 1);
        return true;
    }

    /// <summary>
    /// The control of the row under <paramref name="p"/> (its widget or one of its template's parts, inside the rows' clip); null when the editor is
    /// not the top screen or no row is there.
    /// </summary>
    int? EditorRowAt(Vector2 p)
    {
        if (player.FaithfulScreens.OpenScreens[^1] != "editor" || player.FaithfulScreens.HitTest(p) is not { Screen: "editor" }) return null;
        if (player.FaithfulScreens.LastFrame.FirstOrDefault(f => f.Id == "editor") is not { } frame) return null;

        foreach (var (owner, control) in _editorRows)
        {
            if (frame.Controls.Any(c => InEditorRow(c, owner, p))) return control;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="c"/> is row <paramref name="owner"/>'s widget or a part of it, and shows at <paramref name="p"/>.
    /// </summary>
    static bool InEditorRow(UiControl c, string owner, Vector2 p) =>
        (c.Name == owner || c.Properties.GetValueOrDefault("TemplateOwner") == owner)
        && c.Bounds.Contains(p.X, p.Y)
        && (c.Clip is not { } clip || clip.Contains(p.X, p.Y));

    /// <summary>
    /// A widget's event in the editor's window: the tab and draft buttons, the arrows, CONFIRM, IMPORT and EXPORT; an animal's own handling for one.
    /// </summary>
    internal void EditorAction(MyGuiEvent e)
    {
        if (e.Widget == "SpawnTown")
        {
            if (e.Action == "select") Editor?.SpawnTowns?.Select((int)e.Value);
            return;
        }

        if (Editor is { } open && open.Animals.Contains(open.Current))
        {
            AnimalEditorAction(open, e);
            return;
        }
        if (Editor is not { } s || Draft(s.Current) is not { } draft || EditorData is not { } data) return;
        bool canChangeRaceAndSex = s.CanChangeRaceAndSex;
        switch (e.Widget)
        {
            case "BodyTabButton":
                s.Tab = EditorTab.Body;
                return;
            case "FaceTabButton":
                s.Tab = EditorTab.Face;
                return;
            case "HairTabButton":
                s.Tab = EditorTab.Hair;
                return;
            case "NameText" when e.Action == "text":
                draft.Name = e.Text;
                return;
            case "RandomiseButton":
                draft.Randomise(s.Tab, s.Seed++);
                return;
            case "RandomiseAllButton":
                draft.Randomise(null, s.Seed++);
                return;
            case "ResetButton":
                draft.Reset();
                return;
            case "ClothesButton":
                s.Clothes = !s.Clothes;
                return;
            case "ShapesButton":
                s.ShowModShapes = !s.ShowModShapes;
                return;
            case "CharLeftArrow" or "CharRightArrow":
                ChangeEditorCharacter(s, e.Widget);
                return;
            case "RaceLeftButton" or "RaceRightButton" or "SubRaceLeftButton" or "SubRaceRightButton" when canChangeRaceAndSex:
                {
                    int step = e.Widget.Contains("Left", StringComparison.Ordinal) ? -1 : 1;
                    bool race = e.Widget.StartsWith("Race", StringComparison.Ordinal);
                    StepRace(s, EditorRaces(data.Db), draft, race ? step : 0, race ? 0 : step);
                    return;
                }
            case "GenderLeftButton" or "GenderRightButton" when canChangeRaceAndSex:
                draft.SetFemale(!draft.Female, s.Seed++);
                return;
            case "ConfirmButton":
                ConfirmEditor();
                return;
            case "ExportButton":
                Files.ExportLook(draft, data.InstallRoot);
                return;
            case "ImportButton":
                Files.ShowExportFolder(data.InstallRoot);
                player.FaithfulScreens.Open("file");
                return;
        }
        // A row's bar moved (its arrows, track or thumb), a picker's arrow was pressed or a mod's switch was clicked; the row's widget names the
        // control (a switch's tick, the row's name with ".Tick").
        string widget = e.Widget.EndsWith(".Tick", StringComparison.Ordinal) ? e.Widget[..^".Tick".Length] : e.Widget;
        if (_editorRows.FirstOrDefault(r => r.Owner == widget) is { Owner: not null } row
                && draft.Controls(s.Tab).ElementAtOrDefault(row.Control) is { } control)
        {
            if (control.IsToggle) draft.Set(control, 1 - draft.Value(control));
            else if (e.Action == "scroll" && !control.IsPicker) draft.Set(control, control.Min + (int)MathF.Round(e.Value));
            else if (e.Action == "step" && control.IsPicker) draft.Step(control, (int)e.Value);
        }
    }


    /// <summary>
    /// Steps to the previous or next listed character, wrapping round.
    /// </summary>
    internal void ChangeEditorCharacter(EditorSession s, string arrow)
    {
        s.Index = (s.Index + (arrow == "CharLeftArrow" ? s.Characters.Count - 1 : 1)) % s.Characters.Count;
        ShowEditorCharacter();
    }

    /// <summary>
    /// An animal's page: its name, the character arrows, CLOTHES and CONFIRM; nothing else is shown for it (<see cref="BindAnimalEditor"/>).
    /// </summary>
    void AnimalEditorAction(EditorSession s, MyGuiEvent e)
    {
        switch (e.Widget)
        {
            case "NameText" when e.Action == "text":
                s.AnimalNames[s.Current] = e.Text;
                return;
            case "ClothesButton":
                s.Clothes = !s.Clothes;
                return;
            case "ShapesButton":
                s.ShowModShapes = !s.ShowModShapes;
                return;
            case "CharLeftArrow" or "CharRightArrow":
                ChangeEditorCharacter(s, e.Widget);
                return;
            case "ConfirmButton":
                ConfirmEditor();
                return;
        }
    }

    /// <summary>
    /// An animal's name in the editor: as typed, else its name in the world, which is kept as its start name (an unchanged name is not sent).
    /// </summary>
    internal string AnimalName(EditorSession s, CharacterId id)
    {
        if (s.AnimalNames.TryGetValue(id, out var typed)) return typed;
        string name = player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id)?.Name ?? "";
        s.StartNames.TryAdd(id, name);
        return name;
    }

    /// <summary>
    /// The race group holding <paramref name="race"/>; -1 when none does.
    /// </summary>
    internal static int IndexOf(IReadOnlyList<EditorRaceGroup> groups, GameRecord race)
    {
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Races.Any(r => r.StringId == race.StringId)) return i;
        return -1;
    }

    /// <summary>
    /// Where the race arrows stand for <paramref name="race"/> in <paramref name="groups"/>: the session's kept place
    /// (<see cref="EditorSession.RaceSlot"/>) while it still names that race, else the first group listing it and its place there; (-1, -1)
    /// when no group lists it. The one way to read the arrows' place (the arrows, the RACE caption, the SUBRACE arrows, the looks prepared
    /// ahead); never find the group with <see cref="IndexOf"/> for it.
    /// </summary>
    internal static (int Group, int Race) RaceSlotOf(EditorSession s, IReadOnlyList<EditorRaceGroup> groups, GameRecord race)
    {
        if (s.RaceSlot is (int g, int r) && g < groups.Count && r < groups[g].Races.Count && groups[g].Races[r].StringId == race.StringId)
            return (g, r);

        int found = IndexOf(groups, race);
        if (found < 0) return (-1, -1);

        var races = groups[found].Races;
        for (int i = 0; i < races.Count; i++)
            if (races[i].StringId == race.StringId) return (found, i);
        return (found, 0);
    }

    /// <summary>
    /// A RACE arrow (<paramref name="groupStep"/> -1 or 1: the next group, wrapping, and its first race) or a SUBRACE arrow
    /// (<paramref name="raceStep"/>: the next race of the kept group, wrapping), from the kept place, not the race found again
    /// (<c>FUN_1405efb40</c>, <c>FUN_1405efbc0</c>, <c>FUN_1405efc40</c>, <c>FUN_1405efcd0</c>): a race several groups list would otherwise send
    /// each step back to the first of them. The one way an editor's arrows change the race.
    /// </summary>
    internal static void StepRace(EditorSession s, IReadOnlyList<EditorRaceGroup> groups, CharacterDraft draft, int groupStep, int raceStep)
    {
        if (groups.Count == 0) return;

        var (g, r) = RaceSlotOf(s, groups, draft.Race);
        (g, r) = (Math.Max(0, g), Math.Max(0, r));
        if (groupStep != 0) (g, r) = ((g + groupStep + groups.Count) % groups.Count, 0);
        else r = (r + raceStep + groups[g].Races.Count) % groups[g].Races.Count;
        PickRace(s, groups, draft, g, r);
    }

    /// <summary>
    /// Shows race <paramref name="race"/> of group <paramref name="group"/> of <paramref name="groups"/> and keeps that place
    /// (<see cref="EditorSession.RaceSlot"/>), even when it is the race already shown. The one way an editor sets the race by its place.
    /// </summary>
    internal static void PickRace(EditorSession s, IReadOnlyList<EditorRaceGroup> groups, CharacterDraft draft, int group, int race)
    {
        s.RaceSlot = (group, race);
        draft.SetRace(groups[group].Races[race], s.Seed++);
    }

    /// <summary>
    /// The RACE caption: the name of the group the arrows stand in (<paramref name="group"/> of the offered <paramref name="groups"/>,
    /// <c>FUN_1405ee0c0</c>); with none offered (a surgeon), the first playable group listing the race; else the race's own name.
    /// </summary>
    static string RaceCaption(IReadOnlyList<EditorRaceGroup> groups, int group, GameDatabase db, GameRecord race)
    {
        if (group >= 0) return groups[group].Group.ShownName();

        var everyRace = PlayableRaces.Of(db);
        int shown = IndexOf(everyRace, race);
        return shown >= 0 ? everyRace[shown].Group.ShownName() : race.ShownName();
    }

    /// <summary>
    /// The races this session offers: at creation the playable ones, limited to the start's <c>force race</c>; in the debug menu's Edit characters
    /// window every playable race; a surgeon or recruit offers none (race stays).
    /// </summary>
    internal IReadOnlyList<EditorRaceGroup> EditorRaces(GameDatabase db) =>
        Editor switch
        {
            { Kind: EditKind.Creation } => PlayableRaces.Of(db, [.. player.Viewer.CreationRaces]),
            { AnyCharacter: true } => PlayableRaces.Of(db),
            _ => [],
        };

    /// <summary>
    /// CONFIRM. Like the original (<c>FUN_1405e9f40</c>), a squad with characters never shown asks first ("There are other characters whose
    /// appearance haven't been changed..."). Every changed character is sent to the world (a surgeon's patient always: the surgery is paid on
    /// confirming); at creation the creation then ends.
    /// </summary>
    internal void ConfirmEditor(bool asked = false)
    {
        if (Editor is not { } s) return;
        if (!asked && s.Shown.Count < s.Characters.Count)
        {
            player.Confirm("CONFIRM",
                "There are other characters whose appearance haven't been changed. Are you sure you want to continue?", () => ConfirmEditor(true));
            return;
        }

        SendEdits(s, player.Session.CommandTick);
        CloseEditor();

        // CONFIRM unpauses and sets the speed to Normal for every kind of editor (FUN_1405e9f40).
        if (player.Session.PausesForWindows) player.Session.RequestSpeed(1);
    }

    /// <summary>
    /// A single-character clan starter always sends one edit, even when keeping the default look. Local and cooperative squad starts send only
    /// changed edits followed by <see cref="FinishCreation"/>.
    /// </summary>
    void SendEdits(EditorSession s, long tick)
    {
        bool squadCreation = player.Viewer.SeatId == 0 || player.Viewer.InCreation || player.Viewer.CreationMembers.Count > 0;
        bool singleStarter = s.Kind == EditKind.Creation && !squadCreation;
        foreach (var (id, draft) in s.Drafts)
        {
            bool changed = draft.Version > 0 || draft.Name != s.StartNames[id];
            if (!changed && !singleStarter && s.Kind != EditKind.Surgery) continue;

            var look = changed || !singleStarter ? CharacterDraft.Copy(draft.Record) : null;
            player.Say(EditOf(s, id, look, draft.Name, tick));
        }

        // An animal's page changes its name only (FUN_1405e9410 renames whichever character is shown).
        foreach (var (id, name) in s.AnimalNames)
        {
            if (singleStarter || name != s.StartNames.GetValueOrDefault(id)) player.Say(EditOf(s, id, null, name, tick));
        }

        if (s.Kind != EditKind.Creation || singleStarter) return;

        int town = s.SpawnTowns?.ServerIndex ?? 0;
        player.Say(new FinishCreation { Tick = tick, SpawnTown = town });
        if (town > 0) player.Follow = player.Viewer.Starter;
    }

    /// <summary>
    /// The session's edit of character <paramref name="id"/>: its new look (null: the name only) and name.
    /// </summary>
    static EditCharacter EditOf(EditorSession s, CharacterId id, Data.Fcs.FcsRecord? look, string name, long tick) =>
        new(id, look, name, s.Kind) { Tick = tick, Surgeon = s.Surgeon, Paid = s.Paid, AnyCharacter = s.AnyCharacter };

    /// <summary>
    /// For the screenshot showcase: the open editor's character gets a new random look and name, and CONFIRM is pressed (the creation path end to
    /// end).
    /// </summary>
    internal void ShowcaseEdit()
    {
        if (Editor is not { } s || Draft(s.Current) is not { } draft) return;
        draft.Randomise(null, 7);
        draft.Name = "Edited " + draft.Name;
        ConfirmEditor(asked: true);
    }
    #endregion

    #region Bindings

    /// <summary>
    /// What an animal's page hides (<c>FUN_1405efd60</c>, <c>FUN_1405ee0c0</c>).
    /// </summary>
    static readonly string[] AnimalHidden =
    [
        "BodyTabButton", "FaceTabButton", "HairTabButton", "TabsPanelContent", "RandomiseButton", "RandomiseAllButton", "ResetButton",
        "ImportButton", "ExportButton",
        "RaceLeftButton", "RaceRightButton", "SubRaceLeftButton", "SubRaceRightButton", "GenderLeftButton", "GenderRightButton",
    ];

    /// <summary>
    /// The widgets whose captions the original sets from the catalog (<c>FUN_1405f1a40</c>), upper-cased, and their messages.
    /// </summary>
    static readonly (string Widget, string Key)[] EditorCaptions =
    [
        ("RandomiseButton", "Randomise"), ("ResetButton", "Reset"), ("RandomiseAllButton", "Randomise All"),
        ("BodyTabButton", "Body"), ("FaceTabButton", "Face"),
        ("HairTabButton", "Hair"), ("ImportButton", "Import"), ("ExportButton", "Export"), ("ClothesButton", "Clothes"),
        ("ConfirmButton", "Confirm"), ("lbRace", "Race"),
        ("lbSubRace", "Subrace"), ("lbGender", "Gender"), ("lbChangeCharacter", "Change Character"), ("lbRaceDescription", "Race Description"),
        ("lbRaceStats", "Race Stats"),
    ];

    /// <summary>
    /// Returns the localised upper-case caption for editor widget <paramref name="widget"/> from <see cref="EditorCaptions"/>.
    /// </summary>
    internal static string EditorCaption(string widget)
    {
        for (int i = 0; i < EditorCaptions.Length; i++)
            if (EditorCaptions[i].Widget == widget) return Loc.Tr(EditorCaptions[i].Key).ToUpperInvariant();
        return widget;
    }

    /// <summary>
    /// Returns the localised upper-case caption for the preview shapes toggle button.
    /// </summary>
    internal static string ShapesCaption() => Loc.Tr("Shapes").ToUpperInvariant();

    /// <summary>
    /// Whether the currently shown character has at least one drawn simulation bulge layer marked <see cref="ModLookBulges.HideableInEditor"/>.
    /// </summary>
    internal bool CurrentHasHideableShapes
    {
        get
        {
            if (Editor is not { } s) return false;
            var chars = player.Session.CurrentSnapshot.Characters;
            var current = s.Current;
            for (int i = 0; i < chars.Count; i++)
                if (chars[i].Id == current) return chars[i].DrawnLook()?.HasHideableBulges == true;
            return false;
        }
    }

    /// <summary>
    /// Adds the hidden-by-default <c>ShapesButton</c> toggle beside <c>ClothesButton</c> inside <c>NamePanel</c> of the original MyGUI editor
    /// layout, so both interfaces offer the same preview-only hide switch whenever a mod marks a shown layer hideable.
    /// </summary>
    internal static MyGuiLayout WithShapesButton(MyGuiLayout layout)
    {
        static MyGuiWidget Add(MyGuiWidget w)
        {
            if (w.Name == "NamePanel" && w.Children.FirstOrDefault(c => c.Name == "ClothesButton") is { } clothes
                && !w.Children.Any(c => c.Name == "ShapesButton"))
            {
                var shapes = new MyGuiWidget("Button", "ShapesButton", "Kenshi_TickButton1", "", "",
                    new(0.51f, clothes.Position.Y, 0.44f, clothes.Position.Height), true,
                    new Dictionary<string, string> { ["Caption"] = "SHAPES", ["StateSelected"] = "true", ["TextAlign"] = "Center" },
                    new Dictionary<string, string>(), []);
                return w with { Children = [.. w.Children, shapes] };
            }
            return w with { Children = [.. w.Children.Select(Add)] };
        }

        var spawn = new MyGuiWidget("ComboBox", "SpawnTown", "Kenshi_ComboBox", "", "", new(.37f, .02f, .26f, .04f), true,
            new Dictionary<string, string> { ["ReadOnly"] = "true", ["MaxListLength"] = "320" }, new Dictionary<string, string>(), []);
        return layout with { Roots = [.. layout.Roots.Select(Add), spawn] };
    }

    /// <summary>
    /// Binds <c>ClothesButton</c> and the optional <c>ShapesButton</c> beside it: when the shown character has no hideable simulation shape layers,
    /// <c>ShapesButton</c> stays hidden and <c>ClothesButton</c> keeps its original centred layout slot.
    /// </summary>
    void BindPreviewToggles(UiBindings b, EditorSession s)
    {
        string clothes = s.Clothes ? "true" : "false";
        b.Properties["ClothesButton"] = new Dictionary<string, string> { ["Checked"] = clothes, ["StateSelected"] = clothes };

        if (!CurrentHasHideableShapes)
        {
            b.Hidden.Add("ShapesButton");
            return;
        }

        b.Disabled.Remove("ShapesButton");
        b.Actions["ShapesButton"] = "ShapesButton";
        b.Text["ShapesButton"] = ShapesCaption();
        string shapes = s.ShowModShapes ? "true" : "false";
        b.Properties["ShapesButton"] = new Dictionary<string, string> { ["Checked"] = shapes, ["StateSelected"] = shapes };
        if (player.FaithfulScreens.Layout("editor").Find("ClothesButton") is { } clothesWidget)
            b.RelativePositions[clothesWidget] = new(0.05f, clothesWidget.Position.Y, 0.44f, clothesWidget.Position.Height);
    }

    /// <summary>
    /// Fills the editor window's bindings for the current character and tab (an animal's own for one).
    /// </summary>
    internal void BindEditor(UiBindings b)
    {
        if (Editor?.SpawnTowns is { } towns)
        {
            b.Disabled.Remove("SpawnTown");
            b.Lists["SpawnTown"] = towns.Items;
            b.SelectedItems["SpawnTown"] = towns.Selected;
        }
        else b.Hidden.Add("SpawnTown");

        if (Editor is { } open && open.Animals.Contains(open.Current))
        {
            BindAnimalEditor(b, open);
            return;
        }
        if (Editor is not { } s || Draft(s.Current) is not { } draft || EditorData is not { } data) return;
        s.Tab = draft.ShownTab(s.Tab);
        bool canChangeRaceAndSex = s.CanChangeRaceAndSex;
        string[] buttons =
        [
            "BodyTabButton", "FaceTabButton", "HairTabButton", "RandomiseButton", "RandomiseAllButton", "ResetButton", "ClothesButton", "ConfirmButton",
        ];
        foreach (string name in buttons)
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }

        if (!draft.HasTab(EditorTab.Hair)) b.Disabled.Add("HairTabButton");

        // Race, subrace and gender arrows: at creation or in the debug menu's Edit characters window, and only where there is a choice
        // (FUN_1405ee0c0); hidden otherwise.
        var groups = EditorRaces(data.Db);
        var (g, _) = RaceSlotOf(s, groups, draft.Race);
        void Arrows(bool live, params string[] names)
        {
            foreach (string name in names)
                if (live)
                {
                    b.Disabled.Remove(name);
                    b.Actions[name] = name;
                }
                else b.Hidden.Add(name);
        }
        Arrows(canChangeRaceAndSex && groups.Count > 1, "RaceLeftButton", "RaceRightButton");
        Arrows(canChangeRaceAndSex && g >= 0 && groups[g].Races.Count > 1, "SubRaceLeftButton", "SubRaceRightButton");
        Arrows(canChangeRaceAndSex && !draft.Race.GetBool("single gender"), "GenderLeftButton", "GenderRightButton");
        // CHANGE CHARACTER stays with one character, its arrows and "1/1" disabled (FUN_1405f1a40; the original's screen shows them).
        if (s.Characters.Count > 1)
            foreach (string name in new[] { "CharLeftArrow", "CharRightArrow" })
            {
                b.Disabled.Remove(name);
                b.Actions[name] = name;
            }
        else b.Disabled.Add("CharIndexText");
        foreach (string name in new[] { "ImportButton", "ExportButton" })
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }
        // The captions the code sets (FUN_1405f1a40): the catalog's message, upper case; the layout's own captions (RESET ALL, SUBRACE...) never
        // show.
        foreach (var (name, key) in EditorCaptions) b.Text[name] = Loc.Tr(key).ToUpperInvariant();
        string tabButton = s.Tab switch { EditorTab.Face => "FaceTabButton", EditorTab.Hair => "HairTabButton", _ => "BodyTabButton" };
        b.Properties[tabButton] = new Dictionary<string, string> { ["Checked"] = "true" };
        BindPreviewToggles(b, s);
        b.Text["RaceText"] = RaceCaption(groups, g, data.Db, draft.Race);
        b.Text["SubRaceText"] = draft.Race.ShownName();
        // "-" without a choice of gender (FUN_1405ee0c0: the race's gender list has fewer than two entries).
        b.Text["GenderText"] = draft.Race.GetBool("single gender") ? "-" : draft.Female ? "Female" : "Male";
        b.Text["CharIndexText"] = $"{s.Index + 1}/{s.Characters.Count}";
        b.Text["DescriptionPanelText"] = draft.Race.GetShownString("description");
        b.Properties["DescriptionPanelText"] = new Dictionary<string, string> { ["Static"] = "true", ["WordWrap"] = "true",
            ["TextAlign"] = "Left Top", ["TextColour"] = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_WordWrap") };
        b.Properties["NameText"] = new Dictionary<string, string> { ["DefaultAction"] = "false" };
        b.Properties["ConfirmButton"] = new Dictionary<string, string> { ["DefaultAction"] = "true" };
        BindEditorRows(b, draft, s.Tab);
    }

    /// <summary>
    /// An animal's page (<c>FUN_1405efd60</c>, <c>FUN_1405ee0c0</c>): its name, its race's name as race and subrace, gender "-", the race's
    /// description and stats, CLOTHES, CONFIRM and the character arrows. The tabs and their rows, RANDOMISE, RESET, RANDOMISE ALL, IMPORT, EXPORT and
    /// every race and gender arrow are hidden.
    /// </summary>
    void BindAnimalEditor(UiBindings b, EditorSession s)
    {
        if (player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == s.Current)?.Appearance is not { } look) return;
        foreach (string name in new[] { "ClothesButton", "ConfirmButton" })
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }
        foreach (string name in AnimalHidden) b.Hidden.Add(name);
        if (s.Characters.Count > 1)
        {
            foreach (string name in new[] { "CharLeftArrow", "CharRightArrow" })
            {
                b.Disabled.Remove(name);
                b.Actions[name] = name;
            }
        }
        else b.Disabled.Add("CharIndexText");
        foreach (var (name, key) in EditorCaptions) b.Text[name] = Loc.Tr(key).ToUpperInvariant();

        BindPreviewToggles(b, s);
        b.Text["RaceText"] = look.Race.ShownName();
        b.Text["SubRaceText"] = look.Race.ShownName();
        b.Text["GenderText"] = "-";
        b.Text["CharIndexText"] = $"{s.Index + 1}/{s.Characters.Count}";
        b.Text["DescriptionPanelText"] = look.Race.GetShownString("description");
        string ink = MyGuiColours.TemplateInk(player.UiResources, "Kenshi_WordWrap");
        b.Properties["DescriptionPanelText"] = new Dictionary<string, string> { ["Static"] = "true", ["WordWrap"] = "true",
            ["TextAlign"] = "Left Top", ["TextColour"] = ink };
        b.Properties["NameText"] = new Dictionary<string, string> { ["DefaultAction"] = "false" };
        b.Properties["ConfirmButton"] = new Dictionary<string, string> { ["DefaultAction"] = "true" };
    }

    #endregion

    #region Editor rows

    /// <summary>
    /// The editor's layout as read; the shown tab's rows are added to a copy of it (<see cref="EnsureEditorRows"/>).
    /// </summary>
    internal MyGuiLayout? EditorLayout;
    /// <summary>
    /// The kinds of the rows the editor's layout has now, so it is composed again only when they change (another tab, race or gender).
    /// </summary>
    internal string EditorRowsShape = "";
    /// <summary>
    /// The shown tab's rows: the widget whose events and texts are the row's (the template's owner) and the control it edits.
    /// </summary>
    readonly List<(string Owner, int Control)> _editorRows = [];
    /// <summary>
    /// The row widgets in the scroll view, top to bottom, with their template's height (layout pixels).
    /// </summary>
    readonly List<(string Name, float Height)> _editorRowWidgets = [];
    /// <summary>
    /// The mod switch rows' tick and name box widgets, named once when the rows are made (they are placed every frame).
    /// </summary>
    readonly List<(string Tick, string NameBox)> _switchRows = [];
    /// <summary>
    /// The scroll view widget the tab's rows are made in.
    /// </summary>
    const string EditorRowsView = "EditorRows";

    /// <summary>
    /// The heights of a mod's heading and line of text in the rows (a list row is 55).
    /// </summary>
    const float ModHeaderHeight = 40, ModTextHeight = 32;
    /// <summary>
    /// Each pick choice's tooltip, joined once ("" for none): both screens ask for it every frame. Keyed by the choice itself, so a mod's rows made
    /// again (a new draft version) drop theirs with them.
    /// </summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LookChoice, string> PickTooltips = [];

    /// <summary>
    /// The rows of a tab, as the original makes them (<c>FUN_1405f1a40</c>, <c>FUN_1405ebd50</c>; docs/characters.md "Character editor"): a
    /// <c>Kenshi_ScrollViewEmptyLight</c> scroll view in <c>TabsPanelContent</c> (vertical bar only), and in it one widget per control, stacked at
    /// its template's height: a picker is a <c>Kenshi_ListSlider</c>, a slider a <c>Kenshi_Slider</c> (name box, a <c>Kenshi_ScrollBar</c> with its
    /// arrows, value box), the three hair colour sliders one <c>Kenshi_MultiSlider</c>.
    /// </summary>
    void EnsureEditorRows(CharacterDraft draft, EditorTab tab)
    {
        if (EditorLayout is null) return;
        var controls = draft.Controls(tab);
        string shape = tab + ":" + string.Join(",", controls.Select(c => c.Kind));
        if (shape == EditorRowsShape) return;
        EditorRowsShape = shape;
        _editorRows.Clear();
        _editorRowWidgets.Clear();
        _switchRows.Clear();
        var rows = new List<MyGuiWidget>();
        var parts = new List<(string Row, string? Part, int Control)>();
        for (int i = 0; i < controls.Count; i++)
        {
            string name = "EditorRow" + i.ToString(CultureInfo.InvariantCulture);
            if (ModRowWidget(controls[i], name) is { } own)
            {
                rows.Add(own);
                _editorRowWidgets.Add((name, own.Position.Height));
                if (controls[i].IsToggle) _switchRows.Add((name + ".Tick", name + ".NameBox"));
                parts.Add((name, null, i));
                continue;
            }

            string template = controls[i].StartsMultiSlider ? "Kenshi_MultiSlider" : controls[i].IsPicker
                ? "Kenshi_ListSlider" : "Kenshi_Slider";
            float height = player.UiResources.Templates.TryGetValue(template, out var resource)
                ? MyGuiReader.ReadResourceLayout(resource).Roots[0].Position.Height : 55;
            rows.Add(new("Widget", name, template, "", "Left Top", new(0, 0, 455, height), false, new Dictionary<string, string>(),
                new Dictionary<string, string>(), []));
            _editorRowWidgets.Add((name, height));
            if (template == "Kenshi_MultiSlider")
            {
                for (int k = 0; k < 3 && i + k < controls.Count; k++)
                    parts.Add((name, "Slider" + (k + 1).ToString(CultureInfo.InvariantCulture), i + k));
                i += 2;
            }
            else parts.Add((name, null, i));
        }
        var view = new MyGuiWidget("ScrollView", EditorRowsView, "Kenshi_ScrollViewEmptyLight", "", "Stretch", new(0, 0, 1, 1), true,
            new Dictionary<string, string> { ["VisibleHScroll"] = "false", ["VisibleVScroll"] = "true", ["CanvasAlign"] = "Left Top" },
                new Dictionary<string, string>(), rows);
        static MyGuiWidget Fill(MyGuiWidget w, MyGuiWidget view) =>
            w.Name == "TabsPanelContent" ? w with { Children = [view] } : w with { Children = [.. w.Children.Select(c => Fill(c, view))] };
        player.FaithfulScreens.Replace("editor", EditorLayout with { Roots = [.. EditorLayout.Roots.Select(r => Fill(r, view))] });
        player.FaithfulScreens.SetScroll("editor", EditorRowsView, 0);
        // A hair colour slider's own template widget (Slider1..3 of the multi-slider) owns its bar and texts.
        var widgets = player.FaithfulScreens.Layout("editor").Widgets.ToList();
        foreach (var (row, part, control) in parts)
        {
            string rowOwner = part is null ? row : TemplatePart(widgets, row, part)?.Name ?? row;
            _editorRows.Add((rowOwner, control));
        }
    }

    /// <summary>
    /// The widget of a mod's row the original has no row template for, built from the original's skins; null for the others. A heading is a
    /// <c>Kenshi_TextboxPaintedText</c> line as the window's own captions (RACE, SUBRACE); a line of text a <c>Kenshi_TextboxStandardText</c> line; a
    /// switch a <c>Kenshi_ListSlider</c>'s name box beside the window's own <c>Kenshi_TickButton1</c> (the CLOTHES switch), placed where a list's
    /// value shows. Their parts are named after the row (<c>.ElementText</c>, <c>.Tick</c>), as a template's are.
    /// </summary>
    static MyGuiWidget? ModRowWidget(EditorControl c, string name)
    {
        var none = new Dictionary<string, string>();
        static Dictionary<string, string> Centred() => new() { ["TextAlign"] = "Center" };
        switch (c.Kind)
        {
            case EditorControlKind.ModHeader:
                return new("TextBox", name, "Kenshi_TextboxPaintedText", "", "Left Top", new(0, 0, 455, ModHeaderHeight), false, Centred(), none, []);
            case EditorControlKind.ModText:
                return new("TextBox", name, "Kenshi_TextboxStandardText", "", "Left Top", new(0, 0, 455, ModTextHeight), false,
                    new Dictionary<string, string> { ["TextAlign"] = "Left VCenter" }, none, []);
            case EditorControlKind.ModToggle:
                MyGuiWidget caption = new("TextBox", name + ".ElementText", "Kenshi_TextboxStandardText", "", "Stretch", new(0, 0, 1, 1), true,
                    Centred(), none, []);
                MyGuiWidget nameBox = new("Widget", name + ".NameBox", "Kenshi_GenericTextBoxFlatSkin", "", "Left VStretch",
                    new(0, 5 / 55f, 144 / 455f, 45 / 55f), true, new Dictionary<string, string> { ["NeedMouse"] = "false" }, none, [caption]);
                MyGuiWidget tick = new("Button", name + ".Tick", "Kenshi_TickButton1", "", "Left VStretch",
                    new(255 / 455f, 14 / 55f, 29 / 455f, 26 / 55f), true, none, none, []);
                return new("Widget", name, "PanelEmpty", "", "Left Top", new(0, 0, 455, 55), false, none, none, [nameBox, tick]);
            default:
                return null;
        }
    }

    /// <summary>
    /// The rows' texts and bars: the name box the control's message (the face and hair lists "Face", "Hair", "Beard"; the hair colour sliders
    /// "Colour", "Saturation", "Brightness" under "Hair colour"), a slider's bar its range and value and the value box the number, a list its choice
    /// and "n/count". The canvas is as wide as the view (less the bar when the rows overflow it), the rows as tall as their templates.
    /// </summary>
    void BindEditorRows(UiBindings b, CharacterDraft draft, EditorTab tab)
    {
        EnsureEditorRows(draft, tab);
        float scale = player.UiScale;
        b.TemplateScale = scale;
        var layout = player.FaithfulScreens.Layout("editor");
        var controls = draft.Controls(tab);
        foreach (var (owner, index) in _editorRows)
        {
            if (controls.ElementAtOrDefault(index) is not { } c) continue;
            if (BindModRow(b, layout, draft, owner, c)) continue;
            if (c.IsPicker)
            {
                var options = draft.Options(c.Kind);
                b.Text[owner + ".ElementText"] = c.Kind switch { EditorControlKind.Head => "Face", EditorControlKind.Beard => "Beard", _ => "Hair" };
                b.Text[owner + ".ElementValueText"] = draft.ShownOptionName(c.Kind);
                b.Text[owner + ".NumberText"] = $"{draft.OptionIndex(c.Kind) + 1}/{options.Count}";
                if (!c.Enabled) b.Disabled.Add(owner);   // the whole ListScrollBar disabled, arrows included (FUN_1405ebd50)
                continue;
            }
            int value = draft.Value(c);
            b.Text[owner + ".ElementText"] = c.Kind switch
            {
                EditorControlKind.HairHue or EditorControlKind.ModHue => "Colour",
                EditorControlKind.HairSaturation or EditorControlKind.ModSaturation => "Saturation",
                EditorControlKind.HairBrightness or EditorControlKind.ModBrightness => "Brightness",
                _ => c.Label,
            };
            b.Text[owner + ".NumberText"] = value.ToString(CultureInfo.InvariantCulture);
            if (TemplatePart(layout.Widgets, owner, "Slider") is { Type: "ScrollBar" } bar)
            {
                b.Properties[bar.Name] = new Dictionary<string, string> { ["Range"] = (c.Max - c.Min + 1).ToString(CultureInfo.InvariantCulture) };
                player.FaithfulScreens.SetScroll("editor", bar.Name, value - c.Min);
            }
            if (c.StartsMultiSlider
                && _editorRowWidgets.FirstOrDefault(r => owner.StartsWith(r.Name + "@", StringComparison.Ordinal)).Name is { } multi)
                b.Text[multi + ".Name"] = c.Kind == EditorControlKind.HairHue ? "Hair colour" : c.Label;
        }
        // Rows stacked at their templates' heights on a canvas as wide as the view: its client, less the vertical bar when the rows are taller than
        // it.
        var content = RealBounds(layout, "TabsPanelContent");
        float total = _editorRowWidgets.Sum(r => r.Height) * scale;
        var scrollBar = TemplatePart(layout.Widgets, EditorRowsView, "VScroll");
        float barWidth = (scrollBar?.Position.Width ?? 32) * scale;
        float width = total > content.Height ? content.Width - barWidth : content.Width;
        if (total <= 0) return;
        b.Canvas[EditorRowsView] = (width, total);
        float y = 0;
        foreach (var (name, height) in _editorRowWidgets)
        {
            if (layout.Find(name) is { } row) b.RelativePositions[row] = new(0, y / total, 1, height * scale / total);
            y += height * scale;
        }
        foreach (var (tick, nameBox) in _switchRows) PlaceSwitch(b, layout, tick, nameBox, width, scale);
    }

    /// <summary>
    /// A mod's switch row at the row's width: its name box as a list's (144 wide at the left), its tick centred where a list's value shows (from 175
    /// to 90 short of the right edge), both at the templates' scale.
    /// </summary>
    static void PlaceSwitch(UiBindings b, MyGuiLayout layout, string tick, string nameBox, float width, float scale)
    {
        if (layout.Find(nameBox) is { } box) b.RelativePositions[box] = new(0, 5 / 55f, 144 * scale / width, 45 / 55f);
        float centre = (175 * scale + width - 90 * scale) / 2;
        if (layout.Find(tick) is { } t) b.RelativePositions[t] = new((centre - 14.5f * scale) / width, 14 / 55f, 29 * scale / width, 26 / 55f);
    }

    /// <summary>
    /// The texts of a mod's list, pick, switch, heading or line of text (false for every other control): a list or pick its caption, its choice and
    /// "n/count", a pick's choice greyed while it cannot be picked and its description and reason as the row's tooltip; a switch its caption and
    /// its tick; a heading its caption in capitals as the window's own; a line of text its text.
    /// </summary>
    static bool BindModRow(UiBindings b, MyGuiLayout layout, CharacterDraft draft, string owner, EditorControl c)
    {
        switch (c.Kind)
        {
            case EditorControlKind.ModChoice or EditorControlKind.ModPick:
                b.Text[owner + ".ElementText"] = c.Label;
                b.Text[owner + ".ElementValueText"] = draft.ChoiceName(c);
                // A pick whose id is no longer listed (a data pack removed) shows the id with no place in the list.
                var pick = draft.ShownPick(c);
                bool unlisted = c.Kind == EditorControlKind.ModPick && pick is null;
                string place = unlisted ? "-" : (draft.Value(c) + 1).ToString(CultureInfo.InvariantCulture);
                b.Text[owner + ".NumberText"] = place + "/" + (c.Max + 1).ToString(CultureInfo.InvariantCulture);
                if (pick is not null) BindPick(b, layout, owner, pick);
                return true;
            case EditorControlKind.ModToggle:
                string on = draft.Value(c) == 1 ? "true" : "false";
                b.Text[owner + ".ElementText"] = c.Label;
                b.Properties[owner + ".Tick"] = new Dictionary<string, string> { ["Checked"] = on, ["StateSelected"] = on };
                b.Disabled.Remove(owner + ".Tick");   // the screens start every button disabled
                b.Actions[owner + ".Tick"] = owner + ".Tick";
                return true;
            case EditorControlKind.ModHeader:
                b.Text[owner] = c.Label.ToUpperInvariant();
                return true;
            case EditorControlKind.ModText:
                b.Text[owner] = c.Label;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// A pick's shown choice: its caption greyed while it cannot be picked, and its description and the reason as the row's tooltip.
    /// </summary>
    static void BindPick(UiBindings b, MyGuiLayout layout, string owner, LookChoice pick)
    {
        if (pick.Unavailable is not null && TemplatePart(layout.Widgets, owner, "ElementValueText") is { } value)
            b.Properties[value.Name] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.GreyColour };

        if (PickTooltip(pick) is { } tip)
            b.Properties[owner] = UiTooltips.TextProperties(tip);
    }

    /// <summary>
    /// A pick choice's tooltip: its description, then why it cannot be picked; null with neither.
    /// </summary>
    internal static string? PickTooltip(LookChoice pick)
    {
        string tip = PickTooltips.GetValue(pick, static p => JoinedTooltip(p));
        return tip.Length > 0 ? tip : null;
    }

    /// <summary>
    /// A pick choice's description and reason joined on separate lines; "" with neither.
    /// </summary>
    static string JoinedTooltip(LookChoice pick) =>
        string.Join("\n", new[] { pick.Description, pick.Unavailable }.Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>
    /// The one way to find a row template's part (its <c>TemplateOwner</c> and <c>TemplatePart</c>) among the editor's widgets: a part's properties
    /// bind by its own name, where its text binds as <c>owner.part</c>. Null when the owner has no such part.
    /// </summary>
    static MyGuiWidget? TemplatePart(IEnumerable<MyGuiWidget> widgets, string owner, string part) =>
        widgets.FirstOrDefault(w => w.IsTemplatePart(owner, part));

    /// <summary>
    /// A widget's bounds on the screen from its layout's relative positions (the editor's panels are all <c>position_real</c>).
    /// </summary>
    internal UiRect RealBounds(MyGuiLayout layout, string name)
    {
        UiRect? Walk(MyGuiWidget w, UiRect parent)
        {
            var bounds = w.RealPosition ? w.Position.RelativeTo(parent, true) : w.Position.RelativeTo(parent, false);
            if (w.Name == name) return bounds;
            foreach (var child in w.Children) if (Walk(child, bounds) is { } found) return found;
            return null;
        }
        foreach (var root in layout.Roots) if (Walk(root, new(0, 0, player.Width, player.Height)) is { } found) return found;
        return default;
    }

    /// <summary>
    /// The editor's own controls after the layout's: the shown character's race stats.
    /// </summary>
    internal void AddEditorContent(List<UiControl> controls)
    {
        if (Editor is not { } s) return;
        // An animal's page shows its race's stats too (FUN_1405ee0c0 fills them for any character).
        var race = s.Animals.Contains(s.Current)
            ? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == s.Current)?.Appearance?.Race : Draft(s.Current)?.Race;
        if (race is not null && controls.FirstOrDefault(c => c.Name == "StatsPanelText") is { } stats) RaceStats.AddRaceStats(controls, race, stats);
    }

    #endregion
}
