using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Ui;
using Meitou.Game.Editor;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Editing;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI Character Editor (<c>"editor"</c>): weathered rust left and right plates that slide in from the screen edges over the live 3D
/// character stage, structured dark-iron data cards on the left (Identity, Race &amp; Gender, Race Stats, Race Description, Clothes/Import/Export,
/// Confirm), vanilla-inspired rugged wasteland sliders on the right (<c>BODY</c>/<c>FACE</c>/<c>HAIR</c>), and an interactive Grid Picker dialog
/// for browsing and selecting Face, Hair, Beard, and mod styles while watching the 3D character update live.
/// </summary>
internal sealed class MeitouCharacterEditor
{
    #region Constants & Fields

    /// <summary>
    /// Logical panel widths, padding, and animation durations.
    /// </summary>
    const float LeftWidth = 344f, RightWidth = 508f, OuterMargin = 12f, Pad = 12f, OpenDuration = 0.20f, GridDuration = 0.14f;

    /// <summary>
    /// Open slide-in animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// The editor is drawn after the HUD popup pass, so it draws its own dropdown above its panels.
    /// </summary>
    readonly KitDropdown _townMenu = new();

    /// <summary>
    /// What kind of Grid Picker dialog is currently open.
    /// </summary>
    enum GridPickerKind
    {
        /// <summary>
        /// No Grid Picker dialog is open.
        /// </summary>
        None,

        /// <summary>
        /// Face, Hair, Beard, or ModChoice control picker.
        /// </summary>
        Control,

        /// <summary>
        /// Race group picker (creation mode).
        /// </summary>
        Race,

        /// <summary>
        /// Subrace picker within the current race group (creation mode).
        /// </summary>
        Subrace,
    }

    /// <summary>
    /// One selectable item in the Grid Picker dialog.
    /// </summary>
    readonly record struct GridPickerItem(int Index, string Name, GameRecord? Race = null, string? Tooltip = null, bool Unavailable = false);

    /// <summary>
    /// Currently open Grid Picker kind.
    /// </summary>
    GridPickerKind _gridPickerKind;

    /// <summary>
    /// Currently open Grid Picker control when <see cref="_gridPickerKind"/> is <see cref="GridPickerKind.Control"/>.
    /// </summary>
    EditorControl? _gridPickerControl;

    /// <summary>
    /// Whether any Grid Picker dialog is currently open.
    /// </summary>
    bool HasGridPicker => _gridPickerKind != GridPickerKind.None;

    /// <summary>
    /// Pop-in animation progress (<c>0..1</c>) of the Grid Picker dialog.
    /// </summary>
    float _gridProgress;

    /// <summary>
    /// Live search query inside the Grid Picker dialog.
    /// </summary>
    string _gridSearch = "";

    /// <summary>
    /// Left-panel area under the race card, where the Race / Subrace Grid Picker opens (set each frame by the left panel).
    /// </summary>
    UiRect _racePickerArea;

    /// <summary>
    /// Whether the open Grid Picker picks a race or subrace, so it opens under the race card instead of in the right panel.
    /// </summary>
    bool RacePickerOpen => _gridPickerKind is GridPickerKind.Race or GridPickerKind.Subrace;

    /// <summary>
    /// Last character shown (resets open grid picker when switching characters).
    /// </summary>
    Simulation.CharacterId _lastChar;

    /// <summary>
    /// Last tab shown (resets slider drag and grid picker when switching tabs).
    /// </summary>
    EditorTab _lastTab;

    /// <summary>
    /// Left screen-X edge of the right-hand editor panel from the last drawn frame (used by <see cref="FeedbackPanel"/> to keep the top-right
    /// <c>FEEDBACK</c> button clear of the <c>HAIR</c> tab).
    /// </summary>
    public float LastRightPanelLeft { get; private set; }

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Character Editor when <c>"editor"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH)
    {
        var panel = player.CharacterEditor;
        var session = panel.Editor;
        panel.Previews.BeginGridPreviewFrame();
        bool isOpen = player.UiVisible && !player.TitleOpen && !player.HideHudForSettings
            && panel.EditorOpen && session is not null;

        if (!isOpen || session is null)
        {
            _openProgress = 0f;
            CloseGridPicker();
            return false;
        }

        if (panel.Draft(session.Current) is { } shown) session.Tab = shown.ShownTab(session.Tab);
        if (session.Current != _lastChar || session.Tab != _lastTab)
        {
            _lastChar = session.Current;
            _lastTab = session.Tab;
            CloseGridPicker();
        }

        _openProgress = canvas.Motion.Advance(_openProgress, OpenDuration);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float maxHScale = viewportH / 540f;
        float s = Math.Clamp(MathF.Min(baseScale, maxHScale), 0.65f, MathF.Max(0.65f, baseScale));
        canvas.Scale = s;
        bool modalAbove = player.FaithfulScreens.IsOpen("message") || player.FaithfulScreens.IsOpen("menu")
            || player.FaithfulScreens.IsOpen("file");
        canvas.Input.BlockedByWindow = modalAbove || _townMenu.IsOpen;

        bool isAnimal = session.Animals.Contains(session.Current);
        var draft = isAnimal ? null : panel.Draft(session.Current);

        float margin = OuterMargin * s;
        float panelH = MathF.Max(420f * s, viewportH - margin * 2f);
        float leftW = MathF.Min(LeftWidth * s, viewportW * 0.30f);
        float rightW = MathF.Min(RightWidth * s, viewportW * 0.38f);

        // Left panel slides in from left edge.
        float leftSlide = -(1f - ease) * 34f * s;
        var leftR = new UiRect(margin + leftSlide, margin, leftW, panelH);
        canvas.Input.RegisterOverlayHitArea(leftR);

        canvas.Renderer.PushOpacity(ease);
        DrawLeftPanel(canvas, player, panel, session, draft, isAnimal, leftR, s, modalAbove);
        canvas.Renderer.PopOpacity();

        // Right panel (Body / Face / Hair) slides in from right edge for non-animal characters.
        var rightR = new UiRect(viewportW - margin - rightW + (1f - ease) * 34f * s, margin, rightW, panelH);
        LastRightPanelLeft = !isAnimal && draft is not null ? viewportW - margin - rightW : 0f;
        bool pickerOpen = HasGridPicker && !RacePickerOpen && draft is not null && !isAnimal;
        if (!isAnimal && draft is not null)
        {
            canvas.Input.RegisterOverlayHitArea(rightR);
            canvas.Renderer.PushOpacity(ease);
            DrawRightPanel(canvas, player, session, draft, rightR, s, pickerOpen);
            canvas.Renderer.PopOpacity();
        }

        // Optional Grid Picker: a race or subrace one under the race card, the others docked in the right panel, so the 3D character stays visible.
        if (HasGridPicker && draft is not null && !isAnimal)
        {
            _gridProgress = canvas.Motion.Advance(_gridProgress, GridDuration);
            var areaR = RacePickerOpen ? _racePickerArea : RightPickerArea(rightR, s);
            DrawGridPickerDialog(canvas, player, panel, session, draft, areaR,
                portraitAtlas, portraitAtlasW, portraitAtlasH, s);
        }

        canvas.Input.BlockedByWindow = modalAbove;
        _townMenu.FlushPopup(canvas, viewportW, viewportH);
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Left Panel

    /// <summary>
    /// Draws the reordered left column with structured dark-iron data wells (Identity, Race &amp; Gender, Race Stats, Race Description,
    /// Clothes/Import/Export, and Confirm).
    /// </summary>
    void DrawLeftPanel(KitCanvas canvas, PlayerInterface player, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        CharacterDraft? draft, bool isAnimal, UiRect winR, float s, bool modalAbove)
    {
        float pad = Pad * s;
        float innerW = winR.Width - pad * 2f;
        float x = winR.X + pad;
        float y = winR.Y + pad;

        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-40f, -20f));

        // Folded worn-parchment top header.
        float headH = 30f * s;
        var headR = new UiRect(x, y, innerW, headH);
        canvas.PaperCard(headR, 4f, dropShadow: false);
        string title = session.Characters.Count > 1
            ? CharacterEditorPanel.EditorCaption("lbChangeCharacter")
            : Loc.Tr("Character").ToUpperInvariant();
        canvas.DrawCenteredText(title, headR, 13.5f * s, canvas.Tokens.Secondary, 0.7f * s);
        y += headH + 8f * s;

        // 1. Dark Iron Card: Name + Squad character switcher.
        float nameCardH = session.Characters.Count > 1 ? 82f * s : 52f * s;
        var nameCardR = new UiRect(x, y, innerW, nameCardH);
        MeitouPanelHelpers.DrawWarmWell(canvas, nameCardR, 4f);
        DrawIdentityCard(canvas, panel, session, draft, isAnimal, nameCardR, s);
        y += nameCardH + 8f * s;

        // Reserve bottom space for Tools + Confirm.
        bool showShapesToggle = panel.CurrentHasHideableShapes;
        float confirmH = 38f * s;
        float toolsH = 28f * s;
        float gap = 6f * s;
        float bottomReserved = confirmH + 8f * s + toolsH + (showShapesToggle && !isAnimal ? toolsH + gap : 0f) + 10f * s + pad;
        float bottomY = winR.Y + winR.Height - bottomReserved;
        if (session.SpawnTowns is { } towns)
        {
            bottomY -= toolsH + gap;
            var town = new UiRect(x, bottomY + 10f * s, innerW, toolsH);
            bool blocked = canvas.Input.BlockedByWindow;
            canvas.Input.BlockedByWindow = modalAbove;
            _townMenu.Draw(canvas, KitMotion.Id(0x7E15u), town, towns.Labels, towns.Selected, towns.Select, fontSize: 12f);
            canvas.Input.BlockedByWindow = blocked;
        }

        if (!isAnimal && draft is not null && panel.EditorData is { } data)
        {
            // 2. Dark Iron Card: Race / Subrace / Gender rows.
            float raceCardH = 104f * s;
            var raceCardR = new UiRect(x, y, innerW, raceCardH);
            MeitouPanelHelpers.DrawWarmWell(canvas, raceCardR, 4f);
            DrawRaceCard(canvas, player, panel, session, draft, data.Db, raceCardR, s);
            y += raceCardH + 8f * s;

            // The race picker covers the stats and description cards.
            var infoR = new UiRect(x, y, innerW, MathF.Max(0f, bottomY - y));
            _racePickerArea = new UiRect(x, y, innerW, MathF.Max(0f, infoR.Height - 8f * s));
            if (!RacePickerOpen) DrawRaceInfoCards(canvas, player, panel, session, draft.Race, infoR, s);
        }

        // Bottom Tools row (Clothes, optional Shapes beside it, Import, Export) + Confirm.
        float toolsY = winR.Y + winR.Height - pad - confirmH - 8f * s - toolsH;
        string clothesCaption = CharacterEditorPanel.EditorCaption("ClothesButton");
        string shapesCaption = CharacterEditorPanel.ShapesCaption();
        string importCaption = CharacterEditorPanel.EditorCaption("ImportButton");
        string exportCaption = CharacterEditorPanel.EditorCaption("ExportButton");
        if (isAnimal)
        {
            if (showShapesToggle)
            {
                float bw = (innerW - gap) * 0.5f;
                if (canvas.ForgedButton(KitMotion.Id(0x7E10u), new UiRect(x, toolsY, bw, toolsH), clothesCaption,
                    selected: session.Clothes, fontSize: 12f))
                    session.Clothes = !session.Clothes;
                if (canvas.ForgedButton(KitMotion.Id(0x7E14u), new UiRect(x + bw + gap, toolsY, bw, toolsH), shapesCaption,
                    selected: session.ShowModShapes, fontSize: 12f))
                    session.ShowModShapes = !session.ShowModShapes;
            }
            else
            {
                var clothesR = new UiRect(x, toolsY, innerW, toolsH);
                if (canvas.ForgedButton(KitMotion.Id(0x7E10u), clothesR, clothesCaption, selected: session.Clothes, fontSize: 12f))
                    session.Clothes = !session.Clothes;
            }
        }
        else if (showShapesToggle)
        {
            float bw = (innerW - gap) * 0.5f;
            float togglesY = toolsY - toolsH - gap;
            if (canvas.ForgedButton(KitMotion.Id(0x7E10u), new UiRect(x, togglesY, bw, toolsH), clothesCaption,
                selected: session.Clothes, fontSize: 12f))
                session.Clothes = !session.Clothes;
            if (canvas.ForgedButton(KitMotion.Id(0x7E14u), new UiRect(x + bw + gap, togglesY, bw, toolsH), shapesCaption,
                selected: session.ShowModShapes, fontSize: 12f))
                session.ShowModShapes = !session.ShowModShapes;
            if (canvas.ForgedButton(KitMotion.Id(0x7E11u), new UiRect(x, toolsY, bw, toolsH), importCaption, fontSize: 12f)
                && panel.EditorData is { } ed)
            {
                panel.Files.ShowExportFolder(ed.InstallRoot);
                player.FaithfulScreens.Open("file");
            }
            if (canvas.ForgedButton(KitMotion.Id(0x7E12u), new UiRect(x + bw + gap, toolsY, bw, toolsH), exportCaption, fontSize: 12f)
                && draft is not null && panel.EditorData is { } ed2)
            {
                panel.Files.ExportLook(draft, ed2.InstallRoot);
            }
        }
        else
        {
            float bw = (innerW - gap * 2f) / 3f;
            if (canvas.ForgedButton(KitMotion.Id(0x7E10u), new UiRect(x, toolsY, bw, toolsH), clothesCaption,
                selected: session.Clothes, fontSize: 12f))
                session.Clothes = !session.Clothes;
            if (canvas.ForgedButton(KitMotion.Id(0x7E11u), new UiRect(x + bw + gap, toolsY, bw, toolsH), importCaption, fontSize: 12f)
                && panel.EditorData is { } ed)
            {
                panel.Files.ShowExportFolder(ed.InstallRoot);
                player.FaithfulScreens.Open("file");
            }
            if (canvas.ForgedButton(KitMotion.Id(0x7E12u), new UiRect(x + (bw + gap) * 2f, toolsY, bw, toolsH), exportCaption, fontSize: 12f)
                && draft is not null && panel.EditorData is { } ed2)
            {
                panel.Files.ExportLook(draft, ed2.InstallRoot);
            }
        }

        var confirmR = new UiRect(x, winR.Y + winR.Height - pad - confirmH, innerW, confirmH);
        if (canvas.PaperButton(KitMotion.Id(0x7E13u), confirmR, CharacterEditorPanel.EditorCaption("ConfirmButton"), fontSize: 14f))
        {
            player.InterfaceSounds.Sound("Create_Character");
            panel.ConfirmEditor();
        }
    }

    /// <summary>
    /// Splits <paramref name="areaR"/> between the Race Stats and Race Description dark wells.
    /// </summary>
    static void DrawRaceInfoCards(KitCanvas canvas, PlayerInterface player, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        GameRecord race, UiRect areaR, float s)
    {
        float availH = areaR.Height;
        float gapH = 8f * s;
        float minStatsH = MathF.Min(96f * s, MathF.Max(0f, availH - gapH) * 0.5f);
        float maxStatsH = MathF.Max(minStatsH, MathF.Min(188f * s, MathF.Max(0f, availH - gapH)));
        float statsH = Math.Clamp(availH * 0.44f, minStatsH, maxStatsH);
        var statsCardR = new UiRect(areaR.X, areaR.Y, areaR.Width, statsH);
        MeitouPanelHelpers.DrawWarmWell(canvas, statsCardR, 4f);
        DrawRaceStatsCard(canvas, player, panel, session, race, statsCardR, s);

        float descH = availH - statsH - gapH;
        if (descH <= 24f * s) return;

        var descCardR = new UiRect(areaR.X, areaR.Y + statsH + gapH, areaR.Width, descH);
        MeitouPanelHelpers.DrawWarmWell(canvas, descCardR, 4f);
        DrawRaceDescriptionCard(canvas, race, descCardR, s);
    }

    /// <summary>
    /// Draws the dark-iron Character Name input and optional multi-character switcher.
    /// </summary>
    static void DrawIdentityCard(KitCanvas canvas, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        CharacterDraft? draft, bool isAnimal, UiRect cardR, float s)
    {
        float p = 8f * s;
        float boxH = 32f * s;
        bool drawable = !isAnimal && draft is not null;
        float boxW = cardR.Width - p * 2f - (drawable ? boxH + 6f * s : 0f);
        var nameR = new UiRect(cardR.X + p, cardR.Y + p, boxW, boxH);
        string currentName = isAnimal ? panel.AnimalName(session, session.Current) : draft?.Name ?? "";
        string updated = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(0x7E01u), KitMotion.Id(0x7E02u),
            nameR, currentName, Loc.Tr("Name"), s, showSearchIcon: false);
        if (updated != currentName)
        {
            if (isAnimal) session.AnimalNames[session.Current] = updated;
            else if (draft is not null) draft.Name = updated;
        }

        if (drawable)
        {
            var button = new UiRect(nameR.X + boxW + 6f * s, nameR.Y, boxH, boxH);
            DrawNameButton(canvas, panel, session, draft!, button, s);
        }

        if (session.Characters.Count > 1) DrawSquadSwitcher(canvas, panel, session, cardR, nameR, s);
    }

    /// <summary>
    /// Steps between squad members below the name field.
    /// </summary>
    static void DrawSquadSwitcher(KitCanvas canvas, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        UiRect cardR, UiRect nameR, float s)
    {
        float p = nameR.X - cardR.X;
        float rowY = nameR.Y + nameR.Height + 6f * s;
        float rowH = 26f * s;
        float btnSz = 26f * s;
        var labelR = new UiRect(cardR.X + p, rowY, 108f * s, rowH);
        float squadPx = 11.5f * s;
        canvas.Renderer.DrawText(Loc.Tr("Squad"), labelR.X, rowY + (rowH - canvas.Renderer.LineHeight(squadPx)) * 0.5f,
            squadPx, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);

        float rightEdge = cardR.X + cardR.Width - p;
        var rightBtn = new UiRect(rightEdge - btnSz, rowY, btnSz, rowH);
        var countR = new UiRect(rightBtn.X - 58f * s, rowY, 54f * s, rowH);
        var leftBtn = new UiRect(countR.X - btnSz - 4f * s, rowY, btnSz, rowH);

        if (canvas.ForgedButton(KitMotion.Id(0x7E03u), leftBtn, "<", fontSize: 12f, uppercase: false))
            panel.ChangeEditorCharacter(session, "CharLeftArrow");
        canvas.DrawCenteredText($"{session.Index + 1} / {session.Characters.Count}", countR, 12.5f * s, canvas.Tokens.PaperLight);
        if (canvas.ForgedButton(KitMotion.Id(0x7E04u), rightBtn, ">", fontSize: 12f, uppercase: false))
            panel.ChangeEditorCharacter(session, "CharRightArrow");
    }

    /// <summary>
    /// A button beside the name input box. When selected, draws a new character name from the built-in name pool (<see cref="EditorNames"/>).
    /// </summary>
    static void DrawNameButton(KitCanvas canvas, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session, CharacterDraft draft,
        UiRect r, float s)
    {
        var (clicked, _, _, drawR, ink) = canvas.ForgedButtonFrame(KitMotion.Id(0x7E05u), r, tooltip: Loc.Tr("New name"));
        DrawRetry(canvas, drawR, ink, s);

        if (!clicked || panel.EditorData is not { } data) return;

        // A name being typed is dropped, so the box shows the drawn one.
        if (canvas.Input.EditingId == KitMotion.Id(0x7E01u)) canvas.Input.CancelEdit();
        panel.Names.Draw(draft, data.InstallRoot, session.Seed++);
    }

    /// <summary>
    /// A retry glyph centred in <paramref name="r"/>: a circular arrow turning clockwise, open at the top right where its head points.
    /// </summary>
    static void DrawRetry(KitCanvas canvas, UiRect r, Vector4 ink, float s)
    {
        var centre = new Vector2(r.X + r.Width * 0.5f, r.Y + r.Height * 0.5f);
        float radius = 6f * s;
        float thickness = 1.6f * s;
        const int segments = 16;
        const float start = 0.6f;
        const float end = 5.6f;

        for (int i = 0; i < segments; i++)
        {
            float a0 = start + (end - start) * i / segments;
            float a1 = start + (end - start) * (i + 1) / segments;
            canvas.Renderer.Line(ArcPoint(centre, radius, a0), ArcPoint(centre, radius, a1), thickness, ink);
        }

        // arrow head
        var radial = new Vector2(MathF.Cos(end), MathF.Sin(end));
        var tangent = new Vector2(-radial.Y, radial.X);
        var tip = ArcPoint(centre, radius, end);
        float half = 3.2f * s;
        canvas.Renderer.Triangle(tip + tangent * 3.6f * s, tip + radial * half, tip - radial * half, ink);
    }

    /// <summary>
    /// The point at angle <paramref name="angle"/> (radians, clockwise on screen) on the circle round <paramref name="centre"/>.
    /// </summary>
    static Vector2 ArcPoint(Vector2 centre, float radius, float angle) => centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;

    /// <summary>
    /// Draws the dark-iron Race, Subrace, and Gender card with optional cycle arrows and Race/Subrace Grid Picker triggers when the session permits.
    /// </summary>
    void DrawRaceCard(KitCanvas canvas, PlayerInterface player, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        CharacterDraft draft, GameDatabase db, UiRect cardR, float s)
    {
        bool canChangeRaceAndSex = session.CanChangeRaceAndSex;
        var groups = panel.EditorRaces(db);
        var (g, _) = CharacterEditorPanel.RaceSlotOf(session, groups, draft.Race);

        string raceName = g >= 0 ? groups[g].Group.ShownName() : draft.Race.ShownName();
        string subraceName = draft.Race.ShownName();
        string genderName = draft.Female ? Loc.Tr("Female") : Loc.Tr("Male");

        float p = 8f * s;
        float rowH = (cardR.Height - p * 2f) / 3f;
        float y = cardR.Y + p;

        bool canPickRace = canChangeRaceAndSex && groups.Count > 1;
        var (raceStep, raceGridToggle) = DrawCyclePickerRow(canvas, 0x7E20u, new UiRect(cardR.X + p, y, cardR.Width - p * 2f, rowH),
            CharacterEditorPanel.EditorCaption("lbRace"), raceName, canPickRace, _gridPickerKind == GridPickerKind.Race, s);
        if (raceStep != 0 && groups.Count > 1)
        {
            CharacterEditorPanel.StepRace(session, groups, draft, raceStep, 0);
        }
        else if (raceGridToggle && canPickRace)
        {
            ToggleGridPicker(GridPickerKind.Race, null, player);
        }

        canvas.Rule(cardR.X + p, y + rowH, cardR.Width - p * 2f, soft: true);
        y += rowH;

        bool canPickSubrace = canChangeRaceAndSex && g >= 0 && groups[g].Races.Count > 1;
        var (subStep, subGridToggle) = DrawCyclePickerRow(canvas, 0x7E28u, new UiRect(cardR.X + p, y, cardR.Width - p * 2f, rowH),
            CharacterEditorPanel.EditorCaption("lbSubRace"), subraceName, canPickSubrace, _gridPickerKind == GridPickerKind.Subrace, s);
        if (subStep != 0 && g >= 0 && groups[g].Races.Count > 1)
        {
            CharacterEditorPanel.StepRace(session, groups, draft, 0, subStep);
        }
        else if (subGridToggle && canPickSubrace)
        {
            ToggleGridPicker(GridPickerKind.Subrace, null, player);
        }

        canvas.Rule(cardR.X + p, y + rowH, cardR.Width - p * 2f, soft: true);
        y += rowH;

        int genderStep = DrawCycleRow(canvas, 0x7E24u, new UiRect(cardR.X + p, y, cardR.Width - p * 2f, rowH),
            CharacterEditorPanel.EditorCaption("lbGender"), genderName, canChangeRaceAndSex && !draft.Race.GetBool("single gender"), s);
        if (genderStep != 0)
            draft.SetFemale(!draft.Female, session.Seed++);
    }

    /// <summary>
    /// Draws one label + value row with optional left/right cycle buttons and a clickable value box / <c>ALL</c> button that toggles a Grid Picker.
    /// </summary>
    static (int Step, bool OpenGrid) DrawCyclePickerRow(KitCanvas canvas, uint idBase, UiRect r, string label, string value, bool editable,
        bool gridActive, float s)
    {
        float labelPx = 11.5f * s;
        float valPx = 12.5f * s;
        canvas.Renderer.DrawText(label, r.X, r.Y + (r.Height - canvas.Renderer.LineHeight(labelPx)) * 0.5f,
            labelPx, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);

        float valAreaX = r.X + 80f * s;
        float valAreaW = MathF.Max(40f, r.Width - 80f * s);

        if (!editable)
        {
            string fit = canvas.Renderer.FitText(value, valAreaW, valPx);
            canvas.DrawRightText(fit, new UiRect(valAreaX, r.Y, valAreaW, r.Height), valPx, canvas.Tokens.PaperLight);
            return (0, false);
        }

        float btnSz = MathF.Min(r.Height - 4f * s, 22f * s);
        float btnY = r.Y + (r.Height - btnSz) * 0.5f;
        float gridW = 38f * s;
        var gridBtn = new UiRect(r.X + r.Width - gridW, btnY, gridW, btnSz);
        var rightBtn = new UiRect(gridBtn.X - btnSz - 3f * s, btnY, btnSz, btnSz);
        var leftBtn = new UiRect(valAreaX, btnY, btnSz, btnSz);
        var midR = new UiRect(leftBtn.X + btnSz + 3f * s, btnY,
            MathF.Max(20f, rightBtn.X - leftBtn.X - btnSz - 6f * s), btnSz);

        int step = 0;
        if (canvas.ForgedButton(KitMotion.Id(idBase), leftBtn, "<", fontSize: 11f, uppercase: false)) step = -1;

        var (nHov, _, nClick, _, _) = canvas.Input.Interact(KitMotion.Id(idBase + 1u), midR, null, focusable: false);
        canvas.Renderer.Rect(midR, nHov || gridActive ? UiTokens.Rgba(36, 30, 24, 0.94f) : UiTokens.Rgba(15, 13, 11, 0.92f),
            3f * s, gridActive ? canvas.Tokens.BrassLight : nHov ? canvas.Tokens.PaperLight with { W = 0.45f } : canvas.Tokens.MetalEdge, 1f);
        string fitted = canvas.Renderer.FitText(value, midR.Width - 6f * s, valPx);
        canvas.DrawCenteredText(fitted, midR, valPx, gridActive || nHov ? canvas.Tokens.PaperLight : canvas.Tokens.Main);

        if (canvas.ForgedButton(KitMotion.Id(idBase + 2u), rightBtn, ">", fontSize: 11f, uppercase: false)) step = 1;
        bool gridClick = canvas.ForgedButton(KitMotion.Id(idBase + 3u), gridBtn, TitleMenu.UpperTr("All"), selected: gridActive, fontSize: 10.5f);
        return (step, gridClick || nClick);
    }

    /// <summary>
    /// Draws one label + value row with optional left/right cycle buttons; returns <c>-1</c>, <c>0</c>, or <c>+1</c>.
    /// </summary>
    static int DrawCycleRow(KitCanvas canvas, uint idBase, UiRect r, string label, string value, bool editable, float s)
    {
        float labelPx = 11.5f * s;
        float valPx = 13f * s;
        canvas.Renderer.DrawText(label, r.X, r.Y + (r.Height - canvas.Renderer.LineHeight(labelPx)) * 0.5f,
            labelPx, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);

        float valAreaX = r.X + 84f * s;
        float valAreaW = MathF.Max(40f, r.Width - 84f * s);

        if (!editable)
        {
            string fit = canvas.Renderer.FitText(value, valAreaW, valPx);
            canvas.DrawRightText(fit, new UiRect(valAreaX, r.Y, valAreaW, r.Height), valPx, canvas.Tokens.PaperLight);
            return 0;
        }

        float btnSz = MathF.Min(r.Height - 4f * s, 22f * s);
        float btnY = r.Y + (r.Height - btnSz) * 0.5f;
        var leftBtn = new UiRect(valAreaX, btnY, btnSz, btnSz);
        var rightBtn = new UiRect(r.X + r.Width - btnSz, btnY, btnSz, btnSz);
        var midR = new UiRect(leftBtn.X + btnSz + 4f * s, r.Y, MathF.Max(20f, rightBtn.X - leftBtn.X - btnSz - 8f * s), r.Height);

        int step = 0;
        if (canvas.ForgedButton(KitMotion.Id(idBase), leftBtn, "<", fontSize: 11f, uppercase: false)) step = -1;
        string fitted = canvas.Renderer.FitText(value, midR.Width, valPx);
        canvas.DrawCenteredText(fitted, midR, valPx, canvas.Tokens.PaperLight);
        if (canvas.ForgedButton(KitMotion.Id(idBase + 1u), rightBtn, ">", fontSize: 11f, uppercase: false)) step = 1;
        return step;
    }

    /// <summary>
    /// Draws the scrollable dark-iron Race Stats card (Hit Points + positive/negative race modifiers).
    /// </summary>
    static void DrawRaceStatsCard(KitCanvas canvas, PlayerInterface player, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        GameRecord race, UiRect cardR, float s)
    {
        float p = 8f * s;
        var headR = new UiRect(cardR.X + p, cardR.Y + 6f * s, cardR.Width - p * 2f, 18f * s);
        MeitouPanelHelpers.DrawSectionHeader(canvas, CharacterEditorPanel.EditorCaption("lbRaceStats"), headR, s);

        var lines = new List<(string Label, string Value, bool? Good)>();
        float? hp = null;
        if (player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == session.Current) is { } shown)
            hp = shown.Appearance?.Race.StringId == race.StringId && shown.HealthParts is [var first, ..]
                ? first.Maximum : panel.RaceStats.RaceHitPoints(race);
        if (hp is { } h) lines.Add((Loc.Tr("Hit Points:"), ((int)(h + 0.01f)).ToString(CultureInfo.InvariantCulture), null));
        foreach (var (lbl, val, good) in panel.RaceStats.RaceStatLines(race))
            lines.Add((lbl, val, good));

        var listR = new UiRect(cardR.X + p, headR.Y + headR.Height + 4f * s, cardR.Width - p * 2f,
            MathF.Max(24f, cardR.Y + cardR.Height - (headR.Y + headR.Height + 4f * s) - p));
        float px = 12.5f * s;
        float rowH = MathF.Max(22f * s, canvas.Renderer.LineHeight(px) + 6f * s);
        float contentH = lines.Count * rowH;
        ulong scrollId = KitMotion.Id(0x7E30u);
        float scroll = canvas.Input.Scroll(scrollId, listR, contentH, barPadY: 2f * s, barHitW: 12f * s);
        float textW = contentH > listR.Height + 1f ? listR.Width - 10f * s : listR.Width;

        canvas.Renderer.PushClip(listR);
        for (int i = 0; i < lines.Count; i++)
        {
            float ry = listR.Y + i * rowH - scroll;
            if (ry + rowH < listR.Y || ry > listR.Y + listR.Height) continue;

            var rowR = new UiRect(listR.X, ry, textW, rowH);
            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, UiTokens.Rgba(255, 248, 236, 0.03f), 2f * s);

            var (label, val, good) = lines[i];
            float ty = ry + (rowH - canvas.Renderer.LineHeight(px)) * 0.5f;
            canvas.Renderer.DrawText(label, rowR.X + 4f * s, ty, px, canvas.Tokens.Main);
            var valCol = good is null ? canvas.Tokens.PaperLight : good.Value ? canvas.Tokens.Good : canvas.Tokens.BadBright;
            canvas.DrawRightText(val, new UiRect(rowR.X, ry, rowR.Width - 4f * s, rowH), px, valCol);
        }

        canvas.Renderer.PopClip();
        if (contentH > listR.Height + 1f)
            canvas.Scrollbar(scrollId, listR, contentH, listR.Height, insetRight: 1f, padY: 2f);
    }

    /// <summary>
    /// Draws the scrollable dark-iron Race Description card.
    /// </summary>
    static void DrawRaceDescriptionCard(KitCanvas canvas, GameRecord race, UiRect cardR, float s)
    {
        float p = 8f * s;
        var headR = new UiRect(cardR.X + p, cardR.Y + 6f * s, cardR.Width - p * 2f, 18f * s);
        MeitouPanelHelpers.DrawSectionHeader(canvas, CharacterEditorPanel.EditorCaption("lbRaceDescription"), headR, s);

        var bodyR = new UiRect(cardR.X + p, headR.Y + headR.Height + 4f * s, cardR.Width - p * 2f,
            MathF.Max(24f, cardR.Y + cardR.Height - (headR.Y + headR.Height + 4f * s) - p));
        string desc = race.GetShownString("description");
        float px = 12.5f * s;
        float lh = canvas.Renderer.LineHeight(px) + 2f * s;
        var wrapped = canvas.Renderer.WrapText(desc, MathF.Max(40f, bodyR.Width - 12f * s), px);
        float contentH = wrapped.Count * lh + 4f * s;
        ulong scrollId = KitMotion.Id(0x7E31u);
        float scroll = canvas.Input.Scroll(scrollId, bodyR, contentH, barPadY: 2f * s, barHitW: 12f * s);

        canvas.Renderer.PushClip(bodyR);
        for (int i = 0; i < wrapped.Count; i++)
        {
            float ly = bodyR.Y + i * lh - scroll;
            if (ly + lh < bodyR.Y || ly > bodyR.Y + bodyR.Height) continue;
            canvas.Renderer.DrawText(wrapped[i], bodyR.X + 2f * s, ly, px, canvas.Tokens.Main);
        }

        canvas.Renderer.PopClip();
        if (contentH > bodyR.Height + 1f)
            canvas.Scrollbar(scrollId, bodyR, contentH, bodyR.Height, insetRight: 1f, padY: 2f);
    }

    #endregion

    #region Right Panel

    /// <summary>
    /// Draws the right column (<c>BODY</c> / <c>FACE</c> / <c>HAIR</c> tabs, scrollable vanilla-style sliders &amp; grid pickers, and
    /// Randomise/Reset controls). When <paramref name="pickerOpen"/> is true, input to the covered controls well and bottom buttons is blocked so
    /// clicks and scroll events cannot pass through the docked Grid Picker.
    /// </summary>
    void DrawRightPanel(KitCanvas canvas, PlayerInterface player, CharacterEditorPanel.EditorSession session, CharacterDraft draft,
        UiRect winR, float s, bool pickerOpen)
    {
        float pad = Pad * s;
        float innerW = winR.Width - pad * 2f;
        float x = winR.X + pad;
        float y = winR.Y + pad;

        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-220f, -20f));

        // Top tab bar: BODY, FACE, HAIR (active tab uses worn parchment; HAIR greyed for a race without hair).
        float tabH = 34f * s;
        float tabGap = 6f * s;
        float tabW = (innerW - tabGap * 2f) / 3f;
        (EditorTab Tab, string Label)[] tabs =
        [
            (EditorTab.Body, CharacterEditorPanel.EditorCaption("BodyTabButton")),
            (EditorTab.Face, CharacterEditorPanel.EditorCaption("FaceTabButton")),
            (EditorTab.Hair, CharacterEditorPanel.EditorCaption("HairTabButton")),
        ];
        for (int i = 0; i < tabs.Length; i++)
        {
            var (tab, label) = tabs[i];
            var tr = new UiRect(x + i * (tabW + tabGap), y, tabW, tabH);
            bool active = session.Tab == tab;
            bool clicked = active
                ? canvas.PaperButton(KitMotion.Id(0x7E40u, i), tr, label, fontSize: 12.5f)
                : canvas.ForgedButton(KitMotion.Id(0x7E40u, i), tr, label, disabled: !draft.HasTab(tab), fontSize: 12.5f);
            if (clicked && !active)
            {
                session.Tab = tab;
                player.InterfaceSounds.Sound("Tab");
            }
        }

        y += tabH + 8f * s;

        bool prevBlocked = canvas.Input.BlockedByWindow;
        if (pickerOpen) canvas.Input.BlockedByWindow = true;

        // Scrollable controls well.
        float botH = 32f * s;
        float wellH = MathF.Max(120f * s, winR.Y + winR.Height - pad - botH - 8f * s - y);
        var wellR = new UiRect(x, y, innerW, wellH);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var controls = draft.Controls(session.Tab);
        float rowH = 34f * s;
        float rowGap = 3f * s;
        float innerPad = 8f * s;
        float contentH = innerPad * 2f + controls.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7E50u, (int)session.Tab);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, barPadY: 4f * s, barHitW: 14f * s);
        float rowW = wellR.Width - innerPad * 2f - (contentH > wellR.Height + 1f ? 10f * s : 0f);

        canvas.Renderer.PushClip(new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f));
        for (int i = 0; i < controls.Count; i++)
        {
            float ry = wellR.Y + innerPad + i * (rowH + rowGap) - scroll;
            if (ry + rowH < wellR.Y || ry > wellR.Y + wellR.Height) continue;

            var rowR = new UiRect(wellR.X + innerPad, ry, rowW, rowH);
            var ctrl = controls[i];
            if (ctrl.ShowsOnly)
                DrawShownRow(canvas, ctrl, rowR, s);
            else if (ctrl.IsToggle)
                DrawToggleRow(canvas, draft, ctrl, i, rowR, s);
            else if (ctrl.IsPicker)
                DrawPickerRow(canvas, player, draft, ctrl, i, rowR, s);
            else
                DrawSliderRow(canvas, draft, ctrl, i, rowR, s);
        }

        canvas.Renderer.PopClip();
        if (contentH > wellR.Height + 1f)
            canvas.Scrollbar(scrollId, wellR, contentH, wellR.Height, insetRight: 3f, padY: 4f);

        // Bottom actions row: RANDOMISE ALL, RANDOMISE, RESET.
        float botY = winR.Y + winR.Height - pad - botH;
        float btnGap = 6f * s;
        float bw = (innerW - btnGap * 2f) / 3f;
        if (canvas.ForgedButton(KitMotion.Id(0x7E48u), new UiRect(x, botY, bw, botH), CharacterEditorPanel.EditorCaption("RandomiseAllButton"), fontSize: 12f))
            draft.Randomise(null, session.Seed++);
        if (canvas.ForgedButton(KitMotion.Id(0x7E49u), new UiRect(x + bw + btnGap, botY, bw, botH), CharacterEditorPanel.EditorCaption("RandomiseButton"), fontSize: 12f))
            draft.Randomise(session.Tab, session.Seed++);
        if (canvas.ForgedButton(KitMotion.Id(0x7E4Au), new UiRect(x + (bw + btnGap) * 2f, botY, bw, botH), CharacterEditorPanel.EditorCaption("ResetButton"), fontSize: 12f))
            draft.Reset();

        canvas.Input.BlockedByWindow = prevBlocked;
    }

    /// <summary>
    /// Draws a Face / Hair / Beard / ModChoice picker row with <c>&lt;</c> <c>&gt;</c> steppers and a <c>GRID</c> button that opens the
    /// interactive Grid Picker dialog; a disabled row (a single head) is greyed and its buttons do nothing.
    /// </summary>
    void DrawPickerRow(KitCanvas canvas, PlayerInterface player, CharacterDraft draft, EditorControl ctrl, int index, UiRect rowR, float s)
    {
        float labelW = 134f * s;
        float px = 12.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr(ctrl.Label), labelW - 6f * s, px);
        canvas.Renderer.DrawText(lbl, rowR.X + 2f * s, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f,
            px, canvas.Tokens.PaperLight);

        float ctrlX = rowR.X + labelW;
        float gridW = 54f * s;
        float arrowSz = 26f * s;
        float btnY = rowR.Y + (rowR.Height - arrowSz) * 0.5f;

        var gridBtnR = new UiRect(rowR.X + rowR.Width - gridW, btnY, gridW, arrowSz);
        var rightBtnR = new UiRect(gridBtnR.X - arrowSz - 5f * s, btnY, arrowSz, arrowSz);
        var leftBtnR = new UiRect(ctrlX, btnY, arrowSz, arrowSz);
        var nameR = new UiRect(leftBtnR.X + arrowSz + 4f * s, btnY,
            MathF.Max(40f, rightBtnR.X - (leftBtnR.X + arrowSz + 4f * s) - 4f * s), arrowSz);
        bool off = !ctrl.Enabled;

        if (canvas.ForgedButton(KitMotion.Id(0x7E60u, index * 4), leftBtnR, "<", disabled: off, fontSize: 12f, uppercase: false))
            draft.Step(ctrl, -1);

        string shownName = ctrl.Kind is EditorControlKind.ModChoice or EditorControlKind.ModPick ? draft.ChoiceName(ctrl)
            : draft.ShownOptionName(ctrl.Kind);
        var pick = draft.ShownPick(ctrl);
        bool greyed = off || pick?.Unavailable is not null;
        string? tooltip = pick is null ? null : CharacterEditorPanel.PickTooltip(pick);
        bool gridActive = _gridPickerKind == GridPickerKind.Control && _gridPickerControl == ctrl;
        var (nHov, _, nClick, _, _) = off ? default : canvas.Input.Interact(KitMotion.Id(0x7E60u, index * 4 + 1), nameR, tooltip, focusable: false);
        canvas.Renderer.Rect(nameR, nHov || gridActive ? UiTokens.Rgba(36, 30, 24, 0.94f) : UiTokens.Rgba(15, 13, 11, 0.92f),
            3f * s, gridActive ? canvas.Tokens.BrassLight : nHov ? canvas.Tokens.PaperLight with { W = 0.45f } : canvas.Tokens.MetalEdge, 1f);
        string fittedVal = canvas.Renderer.FitText(shownName, nameR.Width - 10f * s, 12.5f * s);
        var valueInk = greyed ? canvas.DisabledInk : gridActive || nHov ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.DrawCenteredText(fittedVal, nameR, 12.5f * s, valueInk);

        if (canvas.ForgedButton(KitMotion.Id(0x7E60u, index * 4 + 2), rightBtnR, ">", disabled: off, fontSize: 12f, uppercase: false))
            draft.Step(ctrl, 1);

        bool gridClick = canvas.ForgedButton(KitMotion.Id(0x7E60u, index * 4 + 3), gridBtnR, TitleMenu.UpperTr("All"),
            selected: gridActive, disabled: off, fontSize: 11.5f);
        if (gridClick || nClick)
            ToggleGridPicker(GridPickerKind.Control, ctrl, player);
    }

    /// <summary>
    /// Draws a slider row: the label, then the Meitou slider control (<see cref="KitCanvas.SteppedSlider"/>) notched at the control's middle value.
    /// </summary>
    static void DrawSliderRow(KitCanvas canvas, CharacterDraft draft, EditorControl ctrl, int index, UiRect rowR, float s)
    {
        float labelW = 134f * s;
        float px = 12.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr(ctrl.Label), labelW - 6f * s, px);
        canvas.Renderer.DrawText(lbl, rowR.X + 2f * s, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f,
            px, canvas.Tokens.Main);

        int val = draft.Value(ctrl);
        var controlR = new UiRect(rowR.X + labelW, rowR.Y + 2f * s, rowR.Width - labelW, rowR.Height - 4f * s);
        float next = canvas.SteppedSlider(KitMotion.Id(0x7E80u, index), controlR, val, ctrl.Min, ctrl.Max, 1f, FormatWhole, ctrl.Mid);
        if ((int)next != val) draft.Set(ctrl, (int)next);
    }

    /// <summary>
    /// Draws a mod's switch row: the label, then a tick box (<see cref="KitCanvas.TickBox"/>) that turns it on or off.
    /// </summary>
    static void DrawToggleRow(KitCanvas canvas, CharacterDraft draft, EditorControl ctrl, int index, UiRect rowR, float s)
    {
        float labelW = 134f * s;
        float px = 12.5f * s;
        string lbl = canvas.Renderer.FitText(Loc.Tr(ctrl.Label), labelW - 6f * s, px);
        canvas.Renderer.DrawText(lbl, rowR.X + 2f * s, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f,
            px, canvas.Tokens.Main);

        float box = 22f * s;
        var boxR = new UiRect(rowR.X + labelW, rowR.Y + (rowR.Height - box) * 0.5f, box, box);
        bool on = draft.Value(ctrl) == 1;
        if (canvas.TickBox(KitMotion.Id(0x7E90u, index), boxR, on)) draft.Set(ctrl, on ? 0 : 1);
    }

    /// <summary>
    /// Draws a mod's heading (as the panels' own section headings) or line of text.
    /// </summary>
    static void DrawShownRow(KitCanvas canvas, EditorControl ctrl, UiRect rowR, float s)
    {
        if (ctrl.Kind == EditorControlKind.ModHeader)
        {
            MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr(ctrl.Label), rowR with { X = rowR.X + 2f * s, Width = rowR.Width - 2f * s }, s);
            return;
        }

        float px = 12f * s;
        string text = canvas.Renderer.FitText(Loc.Tr(ctrl.Label), rowR.Width - 4f * s, px);
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(text, rowR.X + 2f * s, ty, px, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// A slider's whole-number value as its value box shows it.
    /// </summary>
    static string FormatWhole(float value) => ((int)value).ToString(CultureInfo.InvariantCulture);

    #endregion

    #region Grid Picker Dialog

    /// <summary>
    /// Opens or closes the Grid Picker dialog for <paramref name="kind"/> and optional <paramref name="ctrl"/>.
    /// </summary>
    void ToggleGridPicker(GridPickerKind kind, EditorControl? ctrl, PlayerInterface player)
    {
        bool same = _gridPickerKind == kind && (kind != GridPickerKind.Control || _gridPickerControl == ctrl);
        if (same)
        {
            CloseGridPicker();
            return;
        }

        _gridPickerKind = kind;
        _gridPickerControl = ctrl;
        _gridProgress = 0f;
        _gridSearch = "";
        player.InterfaceSounds.Sound("General_Click");
    }

    /// <summary>
    /// Closes any open Grid Picker dialog and resets its animation and search state.
    /// </summary>
    void CloseGridPicker()
    {
        _gridPickerKind = GridPickerKind.None;
        _gridPickerControl = null;
        _gridProgress = 0f;
        _gridSearch = "";
    }

    /// <summary>
    /// The right panel's controls area, under its tab row, where the Face / Hair / Beard / ModChoice Grid Picker docks.
    /// </summary>
    static UiRect RightPickerArea(UiRect rightPanelR, float s)
    {
        float pad = Pad * s;
        float topY = rightPanelR.Y + pad + 34f * s + 8f * s;
        float h = MathF.Max(260f * s, rightPanelR.Y + rightPanelR.Height - pad - topY);
        return new UiRect(rightPanelR.X + pad, topY, rightPanelR.Width - pad * 2f, h);
    }

    /// <summary>
    /// Draws the interactive Race / Subrace / Face / Hair / Beard / ModChoice Grid Picker dialog inside <paramref name="areaR"/> with live 3D
    /// portrait preview icons so the player can visually browse every style while watching the 3D character update live.
    /// </summary>
    void DrawGridPickerDialog(KitCanvas canvas, PlayerInterface player, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session,
        CharacterDraft draft, UiRect areaR, SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH, float s)
    {
        // A mod's row is made again when the look changes (a pick kept open with Shift): follow it, so its choices are the current ones.
        if (_gridPickerKind == GridPickerKind.Control && _gridPickerControl is { Row: not null } open)
        {
            if (draft.Current(open) is not { } now)
            {
                CloseGridPicker();
                return;
            }
            _gridPickerControl = now;
        }

        if (!TryBuildGridModel(panel, session, draft, out string title, out var items, out int selectedIdx, out bool supports3dPreview))
        {
            CloseGridPicker();
            return;
        }

        float ease = 1f - MathF.Pow(1f - _gridProgress, 3f);
        float pad = Pad * s;
        float w = areaR.Width;
        float maxH = areaR.Height;

        bool showSearch = items.Count > 9;
        var ownAppearance = supports3dPreview
            ? player.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == session.Current)?.Appearance
            : null;

        var filtered = FilterGridItems(items, _gridSearch);

        // The race picker sits in the narrower left panel: two columns, so names and portraits stay readable.
        int cols = RacePickerOpen ? 2 : 3;
        float cellH = supports3dPreview ? 156f * s : 42f * s;
        float cellGap = 6f * s;
        int rows = Math.Max(1, (filtered.Count + cols - 1) / cols);
        float gridContentH = rows * (cellH + cellGap) + 6f * s;
        float headerH = 30f * s;
        float searchH = showSearch ? 30f * s + 8f * s : 0f;
        float tipH = 18f * s;
        float footerH = 32f * s;
        float chromeH = pad * 2f + headerH + 8f * s + searchH + 6f * s + tipH + 6f * s + footerH;
        // The well shrinks below its usual minimum rather than run the dialog past its area (over the left panel's Tools and Confirm).
        float minWellH = MathF.Min(140f * s, MathF.Max(60f * s, maxH - chromeH));
        float desiredWellH = Math.Clamp(gridContentH + 8f * s, minWellH, MathF.Max(minWellH, maxH - chromeH));
        float totalH = chromeH + desiredWellH;

        float x = areaR.X;
        float y = areaR.Y + (1f - ease) * 16f * s;
        var dlgR = new UiRect(x, y, w, totalH);
        canvas.Input.RegisterOverlayHitArea(dlgR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(dlgR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-140f, -80f));

        float innerW = w - pad * 2f;
        float curX = dlgR.X + pad;
        float curY = dlgR.Y + pad;

        // Folded parchment header + close button.
        var headR = new UiRect(curX, curY, innerW, headerH);
        canvas.PaperCard(headR, 4f, dropShadow: false);
        canvas.Renderer.DrawText(title, headR.X + 10f * s, headR.Y + (headR.Height - canvas.Renderer.LineHeight(13.5f * s)) * 0.5f,
            13.5f * s, canvas.Tokens.Secondary, 0.6f * s, uppercase: true);

        float closeSz = 22f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 4f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7EA0u), closeR, "x", fontSize: 11f, uppercase: false))
        {
            CloseGridPicker();
            canvas.Renderer.PopOpacity();
            return;
        }

        curY += headerH + 8f * s;

        if (showSearch)
        {
            var searchR = new UiRect(curX, curY, innerW, 30f * s);
            _gridSearch = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(0x7EA1u), KitMotion.Id(0x7EA2u),
                searchR, _gridSearch, Loc.Tr("Search"), s);
            curY += 30f * s + 8f * s;
        }

        // Scrollable 3-column grid of style or race cards with live 3D portrait previews.
        var wellR = new UiRect(curX, curY, innerW, desiredWellH);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);
        int scrollTag = _gridPickerKind == GridPickerKind.Control && _gridPickerControl is { } activeCtrl
            ? (int)activeCtrl.Kind + 16
            : (int)_gridPickerKind;
        ulong scrollId = KitMotion.Id(0x7EA3u, scrollTag);
        float scrollStep = MathF.Max(84f * s, cellH * 0.70f);
        float scroll = canvas.Input.Scroll(scrollId, wellR, gridContentH, stepPx: scrollStep, barPadY: 4f * s, barHitW: 14f * s);
        float wellPad = 5f * s;
        float usableW = wellR.Width - wellPad * 2f - (gridContentH > wellR.Height + 1f ? 9f * s : 0f);
        float cellW = (usableW - cellGap * (cols - 1)) / cols;

        bool closeAfterClick = false;
        canvas.Renderer.PushClip(new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f));
        for (int i = 0; i < filtered.Count; i++)
        {
            int col = i % cols;
            int row = i / cols;
            float cx = wellR.X + wellPad + col * (cellW + cellGap);
            float cy = wellR.Y + wellPad + row * (cellH + cellGap) - scroll;
            if (cy + cellH < wellR.Y || cy > wellR.Y + wellR.Height) continue;

            var item = filtered[i];
            var cellR = new UiRect(cx, cy, cellW, cellH);
            bool active = item.Index == selectedIdx;
            if (DrawGridCell(canvas, panel, session, draft, item, cellR, active, supports3dPreview, ownAppearance,
                portraitAtlas, portraitAtlasW, portraitAtlasH, s))
            {
                ApplyGridSelection(panel, session, draft, item);
                player.InterfaceSounds.Sound("General_Click");
                if (!canvas.Input.ShiftHeld) closeAfterClick = true;
            }
        }

        canvas.Renderer.PopClip();
        if (gridContentH > wellR.Height + 1f)
            canvas.Scrollbar(scrollId, wellR, gridContentH, wellR.Height, insetRight: 3f, padY: 4f);

        // Shift-click tip directly above footer.
        float tipY = wellR.Y + wellR.Height + 6f * s;
        var tipR = new UiRect(curX, tipY, innerW, tipH);
        string tip = canvas.Renderer.FitText(Loc.Tr("Hold Shift while clicking to keep open"), tipR.Width, 11f * s);
        canvas.DrawCenteredText(tip, tipR, 11f * s, canvas.Tokens.GreyedBright);

        // Footer: RANDOMISE + CLOSE.
        float footY = tipY + tipH + 6f * s;
        float footBtnW = (innerW - 8f * s) * 0.5f;
        if (canvas.ForgedButton(KitMotion.Id(0x7EA4u), new UiRect(curX, footY, footBtnW, footerH), CharacterEditorPanel.EditorCaption("RandomiseButton"), fontSize: 12f)
            && items.Any(i => !i.Unavailable))
        {
            var pickable = items.Where(i => !i.Unavailable).ToList();
            ApplyGridSelection(panel, session, draft, pickable[Random.Shared.Next(pickable.Count)]);
        }

        if (canvas.PaperButton(KitMotion.Id(0x7EA5u), new UiRect(curX + footBtnW + 8f * s, footY, footBtnW, footerH), TitleMenu.UpperTr("Close"), fontSize: 12.5f)
            || closeAfterClick)
        {
            CloseGridPicker();
        }

        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Draws one card inside the Grid Picker dialog and returns <see langword="true"/> when clicked.
    /// </summary>
    bool DrawGridCell(KitCanvas canvas, CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session, CharacterDraft draft,
        GridPickerItem item, UiRect cellR, bool active, bool supports3dPreview, CharacterAppearance? ownAppearance,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH, float s)
    {
        var (hov, _, click, _, _) = canvas.Input.Interact(KitMotion.Id(0x7EB0u, item.Index), cellR, item.Tooltip, focusable: false);
        if (item.Unavailable) (hov, click) = (false, false);

        if (active)
            canvas.PaperCard(cellR, 4f, brightness: hov ? 1.06f : 1.00f, dropShadow: false);
        else
            canvas.Renderer.Rect(cellR, hov ? UiTokens.Rgba(44, 37, 30, 0.95f) : UiTokens.Rgba(24, 20, 17, 0.92f),
                4f * s, hov ? canvas.Tokens.BrassLight with { W = 0.72f } : canvas.Tokens.PlateRimSoft, 1f);

        if (supports3dPreview)
        {
            float padIn = 3f * s;
            float npx = 11.5f * s;
            float nameH = MathF.Max(20f * s, canvas.Renderer.LineHeight(npx) + 4f * s);
            var portR = new UiRect(cellR.X + padIn, cellR.Y + padIn, cellR.Width - padIn * 2f, MathF.Max(24f, cellR.Height - padIn * 2f - nameH));
            canvas.Renderer.Rect(portR, UiTokens.Rgba(12, 10, 9, 0.94f), 3f * s,
                active ? canvas.Tokens.Secondary with { W = 0.45f } : canvas.Tokens.PlateRimSoft, 1f);

            int cell = RequestGridPreviewCell(panel, session, draft, item, ownAppearance);
            if (cell >= 0 && portraitAtlas is { } atlas && portraitAtlasW > 0 && portraitAtlasH > 0)
            {
                var innerPortR = new UiRect(portR.X + 1f, portR.Y + 1f, portR.Width - 2f, portR.Height - 2f);
                var uv = PortraitCellUvCover(cell, innerPortR.Width, innerPortR.Height, zoom: 1.04f);
                canvas.Renderer.Texture(atlas, innerPortR, uv, Vector4.One, radius: 2f * s, flipV: true);
            }

            // Compact #index chip pinned over top-left of portrait frame.
            var badgeR = new UiRect(portR.X + 2f * s, portR.Y + 2f * s, 26f * s, 15f * s);
            canvas.Renderer.Rect(badgeR, UiTokens.Rgba(12, 10, 9, 0.78f), 2f * s);
            canvas.DrawCenteredText($"#{item.Index + 1}", badgeR, 9.5f * s, active ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight);

            // Style or race name centered below portrait.
            var nameR = new UiRect(cellR.X + 3f * s, portR.Y + portR.Height + 1f * s, cellR.Width - 6f * s, nameH);
            string fitted = canvas.Renderer.FitText(item.Name, nameR.Width, npx);
            canvas.DrawCenteredText(fitted, nameR, npx, active ? canvas.Tokens.Secondary : hov ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        }
        else
        {
            var badgeR = new UiRect(cellR.X + 5f * s, cellR.Y + 4f * s, 26f * s, 14f * s);
            canvas.Renderer.Rect(badgeR, active ? UiTokens.Rgba(26, 20, 15, 0.20f) : UiTokens.Rgba(10, 8, 7, 0.75f), 2f * s);
            canvas.DrawCenteredText($"#{item.Index + 1}", badgeR, 10f * s, active ? canvas.Tokens.Secondary : canvas.Tokens.BrassLight);

            var nameR = new UiRect(cellR.X + 5f * s, cellR.Y + 19f * s, cellR.Width - 10f * s, cellR.Height - 22f * s);
            float npx = 12f * s;
            string fitted = canvas.Renderer.FitText(item.Name, nameR.Width, npx);
            // The chosen cell's light plate keeps its dark ink, faded when the choice cannot be picked.
            var ink = active ? canvas.Tokens.Secondary with { W = item.Unavailable ? 0.6f : 1f }
                : item.Unavailable ? canvas.DisabledInk
                : hov ? canvas.Tokens.PaperLight
                : canvas.Tokens.Main;
            canvas.DrawCenteredText(fitted, nameR, npx, ink);
        }

        return click;
    }

    /// <summary>
    /// Requests the live 3D portrait atlas cell for <paramref name="item"/> in the active Grid Picker.
    /// </summary>
    int RequestGridPreviewCell(CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session, CharacterDraft draft, GridPickerItem item,
        CharacterAppearance? ownAppearance)
    {
        if (_gridPickerKind == GridPickerKind.Control && _gridPickerControl is { } ctrl)
            return panel.Previews.RequestGridPreview(session.Current, draft, ctrl.Kind, item.Index, ownAppearance);
        if (item.Race is { } race)
            return panel.Previews.RequestRaceGridPreview(draft, race, ownAppearance);
        return -1;
    }

    /// <summary>
    /// Applies <paramref name="item"/> from the active Grid Picker to <paramref name="draft"/>.
    /// </summary>
    void ApplyGridSelection(CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session, CharacterDraft draft, GridPickerItem item)
    {
        if (_gridPickerKind == GridPickerKind.Control && _gridPickerControl is { } ctrl)
        {
            draft.Set(ctrl, item.Index);
            return;
        }

        if (item.Race is null || panel.EditorData is not { } data) return;

        // A pick keeps its place as the arrows do: the race grid lists the groups, the subrace grid the kept group's races.
        var groups = panel.EditorRaces(data.Db);
        if (_gridPickerKind == GridPickerKind.Race)
        {
            CharacterEditorPanel.PickRace(session, groups, draft, item.Index, 0);
            return;
        }

        var (g, _) = CharacterEditorPanel.RaceSlotOf(session, groups, draft.Race);
        if (g >= 0) CharacterEditorPanel.PickRace(session, groups, draft, g, item.Index);
    }

    /// <summary>
    /// Builds the title, selectable items, current selection index, and preview capability for the active Grid Picker; returns
    /// <see langword="false"/> if the picker can no longer be shown.
    /// </summary>
    bool TryBuildGridModel(CharacterEditorPanel panel, CharacterEditorPanel.EditorSession session, CharacterDraft draft, out string title,
        out List<GridPickerItem> items, out int selectedIdx, out bool supports3dPreview)
    {
        title = "";
        items = [];
        selectedIdx = -1;
        supports3dPreview = false;

        if (_gridPickerKind == GridPickerKind.Control && _gridPickerControl is { } ctrl)
        {
            title = Loc.Tr(ctrl.Label);
            items = BuildGridItems(draft, ctrl);
            selectedIdx = ctrl.Kind == EditorControlKind.ModPick && draft.ShownPick(ctrl) is null ? -1
                : ctrl.Kind is EditorControlKind.ModChoice or EditorControlKind.ModPick ? draft.Value(ctrl)
                : draft.OptionIndex(ctrl.Kind);
            supports3dPreview = ctrl.Kind is EditorControlKind.Head or EditorControlKind.HairStyle or EditorControlKind.Beard;
            return true;
        }

        if (!session.CanChangeRaceAndSex || panel.EditorData is not { } data) return false;
        var groups = panel.EditorRaces(data.Db);
        var (g, r) = CharacterEditorPanel.RaceSlotOf(session, groups, draft.Race);

        if (_gridPickerKind == GridPickerKind.Race && groups.Count > 1)
        {
            title = CharacterEditorPanel.EditorCaption("lbRace");
            for (int i = 0; i < groups.Count; i++)
                items.Add(new GridPickerItem(i, groups[i].Group.ShownName(), groups[i].Races[0]));
            selectedIdx = g;
            supports3dPreview = true;
            return true;
        }

        if (_gridPickerKind == GridPickerKind.Subrace && g >= 0 && groups[g].Races.Count > 1)
        {
            title = CharacterEditorPanel.EditorCaption("lbSubRace");
            var races = groups[g].Races;
            for (int i = 0; i < races.Count; i++)
                items.Add(new GridPickerItem(i, races[i].ShownName(), races[i]));
            selectedIdx = r;

            supports3dPreview = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Filters <paramref name="items"/> by <paramref name="query"/> (case-insensitive substring match).
    /// </summary>
    static List<GridPickerItem> FilterGridItems(List<GridPickerItem> items, string query)
    {
        string q = query.Trim();
        if (q.Length == 0) return items;

        var filtered = new List<GridPickerItem>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            bool tooltipMatches = items[i].Tooltip?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
            if (items[i].Name.Contains(q, StringComparison.OrdinalIgnoreCase) || tooltipMatches)
                filtered.Add(items[i]);
        }

        return filtered;
    }

    /// <summary>
    /// Computes aspect-ratio-preserving cover UV bounds for square cell <paramref name="cell"/> inside
    /// <see cref="CharacterRenderer.PortraitAtlas"/> mapped onto <paramref name="destW"/> × <paramref name="destH"/> with zero stretching
    /// (remembering <c>flipV: true</c> maps <c>v1</c> to visual top and <c>v0</c> to visual bottom).
    /// </summary>
    static Vector4 PortraitCellUvCover(int cell, float destW, float destH, float zoom)
    {
        float cw = 1f / CharacterRenderer.PortraitColumns;
        float ch = 1f / CharacterRenderer.PortraitRows;
        float aspect = MathF.Max(0.25f, destW / MathF.Max(1f, destH));

        // Keep uvW / uvH == destW / destH so the square 256x256 cell renders with exact 1:1 aspect ratio.
        float uvW = Math.Clamp(1f / zoom, 0.25f, 1f);
        float uvH = uvW / aspect;
        if (uvH > 1f)
        {
            uvH = 1f;
            uvW = Math.Clamp(aspect, 0.25f, 1f);
        }

        float padX = (1f - uvW) * 0.5f;
        // Frame head, tall hairstyles, and chin/beard comfortably inside the tile.
        float topMargin = MathF.Min(0.08f, (1f - uvH) * 0.40f);
        float bottomMargin = 1f - uvH - topMargin;

        float baseU = (cell % CharacterRenderer.PortraitColumns) * cw;
        float baseV = (cell / CharacterRenderer.PortraitColumns) * ch;
        return new Vector4(baseU + cw * padX, baseV + ch * bottomMargin, baseU + cw * (1f - padX), baseV + ch * (1f - topMargin));
    }

    /// <summary>
    /// Collects all selectable option indices and display names for a picker control.
    /// </summary>
    static List<GridPickerItem> BuildGridItems(CharacterDraft draft, EditorControl ctrl)
    {
        var list = new List<GridPickerItem>();
        if (ctrl.Kind == EditorControlKind.ModPick && ctrl.Row is { } picks)
        {
            for (int i = 0; i < picks.Picks.Count; i++)
            {
                var choice = picks.Picks[i];
                string? tooltip = CharacterEditorPanel.PickTooltip(choice);
                list.Add(new GridPickerItem(i, choice.Caption, Tooltip: tooltip, Unavailable: choice.Unavailable is not null));
            }

            return list;
        }

        if (ctrl.Kind == EditorControlKind.ModChoice && ctrl.Row is { } row)
        {
            for (int i = 0; i < row.Choices.Count; i++)
                list.Add(new GridPickerItem(i, row.Choices[i]));
            return list;
        }

        var opts = draft.Options(ctrl.Kind);
        for (int i = 0; i < opts.Count; i++)
            list.Add(new GridPickerItem(i, opts[i]?.ShownName() ?? Loc.Tr("None")));
        return list;
    }

    #endregion
}
