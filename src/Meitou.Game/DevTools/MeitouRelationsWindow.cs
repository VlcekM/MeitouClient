using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.DevTools;

/// <summary>
/// Native Meitou UI floating Faction Relations editor (<see cref="DebugRelationsEditor"/>) rendered directly on <see cref="KitCanvas"/> in
/// <see cref="UiMode.Meitou"/>. Both the left subject factions list and the right target relations list are strictly virtualized so only the rows
/// inside the scroll viewport are measured, hit-tested, and drawn each frame, scaling smoothly to hundreds of factions with zero per-frame layout
/// allocations. Works on both Vulkan and Metal (Metal untested).
/// </summary>
internal sealed class MeitouRelationsWindow
{
    #region Constants & State

    /// <summary>
    /// Logical window dimensions.
    /// </summary>
    const float LogicalWidth = 1140f, HeadHeight = 38f, HeadGap = 6f, BodyHeight = 604f;

    /// <summary>
    /// Total logical window height.
    /// </summary>
    const float LogicalHeight = HeadHeight + HeadGap + BodyHeight;

    /// <summary>
    /// Column and footer proportions in logical pixels.
    /// </summary>
    const float LeftWidth = 300f, ColGap = 14f, Pad = 12f, SearchHeight = 28f, FooterHeight = 64f;

    /// <summary>
    /// Row heights and gaps in logical pixels for the subject list and target relations list.
    /// </summary>
    const float SubjectRowH = 28f, SubjectRowGap = 2f, TargetRowH = 34f, TargetRowGap = 3f;

    /// <summary>
    /// Open and close animation durations (seconds) and vertical glide distance (logical px).
    /// </summary>
    const float OpenDuration = 0.16f, CloseDuration = 0.10f, OpenSlidePx = 12f;

    /// <summary>
    /// Stable widget IDs for chrome, search bars, scroll containers, and bottom bulk controls.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x9100u),
        IdDrag = KitMotion.Id(0x9101u),
        IdSubjectSearch = KitMotion.Id(0x9102u),
        IdSubjectSearchClear = KitMotion.Id(0x9103u),
        IdSubjectScroll = KitMotion.Id(0x9104u),
        IdTargetSearch = KitMotion.Id(0x9105u),
        IdTargetSearchClear = KitMotion.Id(0x9106u),
        IdTargetScroll = KitMotion.Id(0x9107u),
        IdAllLess = KitMotion.Id(0x9108u),
        IdAllTrack = KitMotion.Id(0x9109u),
        IdAllMore = KitMotion.Id(0x910Au),
        IdAllValue = KitMotion.Id(0x910Bu),
        IdApplyAll = KitMotion.Id(0x910Cu);

    /// <summary>
    /// Scopes for per-faction row widget IDs (keyed by faction index so hover/drag state stays pinned to the faction across filtering).
    /// </summary>
    const uint SubjectRowScope = 0x9110u,
        RowLessScope = 0x9120u,
        RowTrackScope = 0x9130u,
        RowMoreScope = 0x9140u,
        RowValueScope = 0x9150u;

    /// <summary>
    /// User drag offset in logical units and active header drag state.
    /// </summary>
    Vector2 _dragOffset, _dragStartMouse, _dragStartOffset;

    /// <summary>
    /// Whether the header is currently being dragged.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// Open/close animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Whether the window was open on the previous frame (detects fresh open/close transitions).
    /// </summary>
    bool _wasOpen;

    /// <summary>
    /// Live search box text for the subject and target lists.
    /// </summary>
    string _subjectSearch = "", _targetSearch = "";

    /// <summary>
    /// Target faction index whose slider is currently being dragged (<c>-1</c> when none), and its live preview value.
    /// </summary>
    int _slidingTarget = -1;

    /// <summary>
    /// Live preview relation value while <see cref="_slidingTarget"/> is dragged.
    /// </summary>
    float _slidingValue;

    /// <summary>
    /// Target faction index whose numeric box is currently being edited (<c>-1</c> when none), so commits apply even if scrolled out of view.
    /// </summary>
    int _editingTarget = -1;

    /// <summary>
    /// Whether the bottom "All factions" slider is currently being dragged.
    /// </summary>
    bool _slidingAll;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Faction Relations window while <see cref="DebugRelationsEditor.Shown"/> is true; returns <see langword="true"/>
    /// when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        if (HudComposer.HardHidden(player))
        {
            _dragging = false;
            _openProgress = 0f;
            ResetInteraction(canvas.Input);
            _wasOpen = false;
            return false;
        }

        var editor = player.RelationsEditor;
        bool isOpen = editor.Shown && editor.HasFactions;
        SyncOpenTransition(canvas.Input, editor, isOpen);

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float fit = MathF.Min((viewportW - 24f) / LogicalWidth, (viewportH - 24f) / LogicalHeight);
        float s = HudComposer.WindowScale(baseScale, fit, 0.55f);
        canvas.Scale = s;
        if (!isOpen) canvas.Input.BlockedByWindow = true;

        if (isOpen)
        {
            HandleCommittedEdits(canvas, editor);
            HandleReleasedSliders(canvas, editor);
        }

        float slideY = (1f - ease) * OpenSlidePx * s;
        MeitouPanelHelpers.AdvanceHeaderDrag(canvas, s, ref _dragging, ref _dragOffset, _dragStartMouse, _dragStartOffset);
        var (winR, headR, bodyR) = ResolveBounds(viewportW, viewportH, s, slideY, canvas.Input.Pointer);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(36f, -28f));

        if (DrawHeader(canvas, editor, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        DrawBody(canvas, editor, bodyR, s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// Resets scroll and search state when the window opens, and cancels owned drags/edits when it closes.
    /// </summary>
    void SyncOpenTransition(KitInput input, DebugRelationsEditor editor, bool isOpen)
    {
        if (isOpen && !_wasOpen)
        {
            _subjectSearch = editor.SubjectSearchText;
            _targetSearch = editor.TargetSearchText;
            _slidingTarget = -1;
            _editingTarget = -1;
            _slidingAll = false;
            input.SetScroll(IdSubjectScroll, 0f);
            input.SetScroll(IdTargetScroll, 0f);
        }
        else if (!isOpen && _wasOpen)
        {
            _dragging = false;
            ResetInteraction(input);
        }

        _wasOpen = isOpen;
    }

    /// <summary>
    /// Clears transient slider/edit tracking and cancels any active <see cref="KitInput"/> edit owned by this window.
    /// </summary>
    void ResetInteraction(KitInput input)
    {
        if (OwnsEdit(input)) input.CancelEdit();
        _slidingTarget = -1;
        _editingTarget = -1;
        _slidingAll = false;
    }

    /// <summary>
    /// Whether <paramref name="input"/> is currently editing one of this window's text boxes.
    /// </summary>
    bool OwnsEdit(KitInput input) =>
        input.EditingId == IdSubjectSearch
        || input.EditingId == IdTargetSearch
        || input.EditingId == IdAllValue
        || (_editingTarget >= 0 && input.EditingId == KitMotion.Id(RowValueScope, _editingTarget));

    #endregion

    #region Pending Commits

    /// <summary>
    /// Applies committed numeric box edits (Enter or click outside), including rows scrolled out of view before commit.
    /// </summary>
    void HandleCommittedEdits(KitCanvas canvas, DebugRelationsEditor editor)
    {
        var input = canvas.Input;
        ulong committed = input.CommittedEditId;

        if (_editingTarget >= 0 && committed == KitMotion.Id(RowValueScope, _editingTarget))
        {
            int target = _editingTarget;
            _editingTarget = -1;
            string raw = DebugRelationsEditor.SanitizeNumber(input.CommittedEditText);
            if (raw.Length > 0)
            {
                if (DebugRelationsEditor.TryParseRelation(raw, out float val)) editor.SendRelation(target, val);
                else editor.SetStatus("Type a relation from -100 to 100.");
            }
        }
        else if (committed == IdAllValue)
        {
            string raw = DebugRelationsEditor.SanitizeNumber(input.CommittedEditText);
            if (raw.Length > 0)
            {
                if (DebugRelationsEditor.TryParseRelation(raw, out float val)) editor.AllValue = val;
                else editor.SetStatus("Type a relation from -100 to 100.");
            }
        }

        if (_editingTarget >= 0 && input.EditingId != KitMotion.Id(RowValueScope, _editingTarget))
            _editingTarget = -1;
    }

    /// <summary>
    /// Commits a dragged target row slider as soon as the left mouse button is released anywhere.
    /// </summary>
    void HandleReleasedSliders(KitCanvas canvas, DebugRelationsEditor editor)
    {
        if (canvas.Input.LeftDown) return;

        if (_slidingTarget >= 0)
        {
            int target = _slidingTarget;
            float val = _slidingValue;
            _slidingTarget = -1;
            if (editor.HasValidSubject) editor.SendRelation(target, val);
        }

        _slidingAll = false;
    }

    #endregion

    #region Layout & Chrome

    /// <summary>
    /// Computes clamped unified window, folded parchment header, and inner body rectangles centered above the bottom HUD by default.
    /// </summary>
    (UiRect Win, UiRect Head, UiRect Body) ResolveBounds(float viewportW, float viewportH, float s, float slideY, Vector2 pointer)
    {
        float w = LogicalWidth * s, h = LogicalHeight * s;
        float headH = HeadHeight * s, insetX = 10f * s, insetTop = 8f * s, margin = 8f * s;
        float defaultX = (viewportW - w) * 0.5f;
        float defaultY = MathF.Max(margin, (viewportH - h - 160f * s) * 0.45f);
        float maxX = MathF.Max(margin, viewportW - w - margin);
        float maxY = MathF.Max(margin, viewportH - headH - margin);
        var (x, baseY) = MeitouPanelHelpers.ClampDraggedPosition(
            defaultX, defaultY, margin, maxX, margin, maxY, s,
            pointer, _dragging, ref _dragOffset, ref _dragStartMouse, ref _dragStartOffset);
        float y = MathF.Round(baseY + slideY);
        var winR = new UiRect(x, y, w, h);
        var headR = new UiRect(x + insetX, y + insetTop, w - insetX * 2f, headH);
        float bodyY = headR.Y + headR.Height;
        return (winR, headR, new(x, bodyY, w, y + h - bodyY));
    }

    /// <summary>
    /// Draws the folded-in draggable worn-parchment header band with the selected faction caption and forged close button.
    /// </summary>
    bool DrawHeader(KitCanvas canvas, DebugRelationsEditor editor, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 7f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s))
        {
            editor.Close();
            _dragging = false;
            return true;
        }

        var dragArea = new UiRect(headR.X, headR.Y, MathF.Max(20f, closeR.X - headR.X - 6f * s), headR.Height);
        MeitouPanelHelpers.BeginHeaderDrag(canvas, IdDrag, dragArea, ref _dragging, _dragOffset, ref _dragStartMouse, ref _dragStartOffset);

        string caption = DebugRelationsLayout.CaptionFor(editor.CaptionSubject());
        float px = 15.5f * s;
        float maxTitleW = MathF.Max(40f, closeR.X - headR.X - 24f * s);
        string fitted = canvas.Renderer.FitText(caption, maxTitleW, px, 0.5f * s, uppercase: true);
        canvas.Renderer.DrawText(fitted, headR.X + 14f * s, headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            canvas.Tokens.Secondary, 0.5f * s, uppercase: true);
        return false;
    }

    /// <summary>
    /// Draws the two-column body (subject factions on the left, target relation sliders on the right) above the bulk footer bar.
    /// </summary>
    void DrawBody(KitCanvas canvas, DebugRelationsEditor editor, UiRect bodyR, float s)
    {
        float pad = Pad * s, colGap = ColGap * s, footH = FooterHeight * s;
        float innerW = bodyR.Width - pad * 2f;
        float colH = MathF.Max(80f, bodyR.Height - pad * 2f - footH - 10f * s);
        float leftW = MathF.Min(LeftWidth * s, innerW * 0.34f);

        var leftR = new UiRect(bodyR.X + pad, bodyR.Y + pad, leftW, colH);
        var rightR = new UiRect(leftR.X + leftW + colGap, bodyR.Y + pad, innerW - leftW - colGap, colH);
        var footR = new UiRect(bodyR.X + pad, bodyR.Y + bodyR.Height - pad - footH, innerW, footH);

        DrawSubjectsColumn(canvas, editor, leftR, s);
        DrawTargetsColumn(canvas, editor, rightR, s);
        DrawFooter(canvas, editor, footR, s);
    }

    #endregion

    #region Subject Factions Column

    /// <summary>
    /// Draws the left FACTION column: section heading, instant search box, and strictly virtualized selectable faction list.
    /// </summary>
    void DrawSubjectsColumn(KitCanvas canvas, DebugRelationsEditor editor, UiRect r, float s)
    {
        float headH = 18f * s, searchH = SearchHeight * s, gap = 6f * s;
        var subjects = editor.SubjectFactions;
        string countPart = subjects.Length == editor.TotalSubjects
            ? subjects.Length.ToString(CultureInfo.InvariantCulture)
            : $"{subjects.Length.ToString(CultureInfo.InvariantCulture)} / {editor.TotalSubjects.ToString(CultureInfo.InvariantCulture)}";
        string heading = editor.SelectedSubjectCount > 1
            ? $"FACTION ({countPart}) - {editor.SelectedSubjectCount.ToString(CultureInfo.InvariantCulture)} SELECTED"
            : $"FACTION ({countPart})";

        MeitouPanelHelpers.DrawSectionHeader(canvas, heading, new UiRect(r.X, r.Y, r.Width, headH), s);

        var searchR = new UiRect(r.X, r.Y + headH + gap, r.Width, searchH);
        string nextSearch = MeitouDialogWidgets.DrawSearchBox(canvas, IdSubjectSearch, IdSubjectSearchClear, searchR, _subjectSearch,
            "Search factions...", s);
        if (nextSearch != _subjectSearch)
        {
            _subjectSearch = nextSearch;
            editor.SetSubjectSearchImmediate(nextSearch);
            canvas.Input.SetScroll(IdSubjectScroll, 0f);
            subjects = editor.SubjectFactions;
        }

        float listTop = searchR.Y + searchH + gap;
        var listR = new UiRect(r.X, listTop, r.Width, MathF.Max(40f, r.Y + r.Height - listTop));
        MeitouPanelHelpers.DrawWarmWell(canvas, listR, 4f);

        if (subjects.Length == 0)
        {
            canvas.DrawCenteredText("Nothing found", listR, 12.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float padIn = 5f * s;
        float rowH = SubjectRowH * s;
        float rowGap = SubjectRowGap * s;
        float stride = rowH + rowGap;
        float contentH = padIn * 2f + subjects.Length * stride - rowGap;
        float scroll = canvas.Input.Scroll(IdSubjectScroll, listR, contentH, stride * 2f, barPadY: 4f * s, barHitW: 14f * s);
        float innerW = listR.Width - padIn * 2f - (contentH > listR.Height + 1f ? 10f * s : 0f);

        int first = Math.Max(0, (int)MathF.Floor((scroll - padIn) / stride));
        int last = Math.Min(subjects.Length, (int)MathF.Ceiling((scroll - padIn + listR.Height) / stride) + 1);

        canvas.Renderer.PushClip(listR);
        for (int i = first; i < last; i++)
        {
            int faction = subjects[i];
            float ry = listR.Y + padIn + i * stride - scroll;
            DrawSubjectRow(canvas, editor, faction, new UiRect(listR.X + padIn, ry, innerW, rowH), s);
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdSubjectScroll, listR, contentH);
    }

    /// <summary>
    /// Draws one visible subject faction row (fill + rim selection without a left accent bar, plus a compact YOURS tag on the player's faction).
    /// </summary>
    void DrawSubjectRow(KitCanvas canvas, DebugRelationsEditor editor, int faction, UiRect rowR, float s)
    {
        var t = canvas.Tokens;
        bool selected = editor.IsSubjectSelected(faction);
        bool isOwn = faction == editor.OwnFactionIndex;
        string name = editor.NameOf(faction);

        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(SubjectRowScope, faction), rowR, null, focusable: true);

        var fill = selected
            ? UiTokens.Rgba(64, 50, 38, 0.88f)
            : hovered
                ? UiTokens.Rgba(44, 35, 28, 0.65f)
                : UiTokens.Rgba(20, 16, 13, 0.42f);
        var rim = selected
            ? t.BrassLight with { W = 0.68f }
            : hovered
                ? t.Main with { W = 0.24f }
                : t.PlateRimSoft;
        canvas.Renderer.Rect(rowR, fill, 4f * s, rim, 1f * s);

        float textPx = 12f * s;
        float textY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(textPx)) * 0.5f;
        float padX = 9f * s;
        float reservedRight = 0f;

        if (isOwn)
        {
            float tagPx = 9.5f * s;
            const string tag = "YOURS";
            float tagW = canvas.Renderer.MeasureText(tag, tagPx, 0.5f * s) + 10f * s;
            float tagH = 16f * s;
            var tagR = new UiRect(rowR.X + rowR.Width - padX - tagW, rowR.Y + (rowR.Height - tagH) * 0.5f, tagW, tagH);
            canvas.Renderer.Rect(tagR, t.Brass with { W = 0.24f }, 3f * s, t.BrassLight with { W = 0.48f }, 1f * s);
            canvas.DrawCenteredText(tag, tagR, tagPx, t.BrassLight, 0.5f * s);
            reservedRight = tagW + 6f * s;
        }

        float nameW = MathF.Max(20f, rowR.Width - padX * 2f - reservedRight);
        string fitted = canvas.Renderer.FitText(name, nameW, textPx);
        canvas.Renderer.DrawText(fitted, rowR.X + padX, textY, textPx, selected || hovered ? t.PaperLight : t.Main);

        if (hovered && fitted != name) canvas.Input.SetTooltip(rowR, name);

        if (clicked)
        {
            bool shift = canvas.Input.ShiftHeld;
            bool ctrl = canvas.Input.CtrlHeld;
            _slidingTarget = -1;
            _editingTarget = -1;
            editor.ClickSubject(faction, shift, ctrl);
            if (!shift && !ctrl) canvas.Input.SetScroll(IdTargetScroll, 0f);
        }
    }

    #endregion

    #region Target Relations Column

    /// <summary>
    /// Draws the right RELATIONS column: section heading, instant target search box, and strictly virtualized relation slider rows.
    /// </summary>
    void DrawTargetsColumn(KitCanvas canvas, DebugRelationsEditor editor, UiRect r, float s)
    {
        float headH = 18f * s, searchH = SearchHeight * s, gap = 6f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, editor.TargetsHeading(), new UiRect(r.X, r.Y, r.Width, headH), s);

        var searchR = new UiRect(r.X, r.Y + headH + gap, r.Width, searchH);
        string nextSearch = MeitouDialogWidgets.DrawSearchBox(canvas, IdTargetSearch, IdTargetSearchClear, searchR, _targetSearch,
            "Search targets...", s);
        if (nextSearch != _targetSearch)
        {
            _targetSearch = nextSearch;
            editor.SetTargetSearchImmediate(nextSearch);
            canvas.Input.SetScroll(IdTargetScroll, 0f);
        }

        float listTop = searchR.Y + searchH + gap;
        var listR = new UiRect(r.X, listTop, r.Width, MathF.Max(40f, r.Y + r.Height - listTop));
        MeitouPanelHelpers.DrawWarmWell(canvas, listR, 4f);

        var targets = editor.TargetFactions;
        if (targets.Length == 0)
        {
            string empty = !editor.HasFactions ? "No world loaded" : "Nothing found";
            canvas.DrawCenteredText(empty, listR, 12.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float padIn = 6f * s;
        float rowH = TargetRowH * s;
        float rowGap = TargetRowGap * s;
        float stride = rowH + rowGap;
        float contentH = padIn * 2f + targets.Length * stride - rowGap;
        float scroll = canvas.Input.Scroll(IdTargetScroll, listR, contentH, stride * 2f, barPadY: 4f * s, barHitW: 14f * s);
        float innerW = listR.Width - padIn * 2f - (contentH > listR.Height + 1f ? 10f * s : 0f);

        int first = Math.Max(0, (int)MathF.Floor((scroll - padIn) / stride));
        int last = Math.Min(targets.Length, (int)MathF.Ceiling((scroll - padIn + listR.Height) / stride) + 1);

        canvas.Renderer.PushClip(listR);
        for (int i = first; i < last; i++)
        {
            int other = targets[i];
            float ry = listR.Y + padIn + i * stride - scroll;
            DrawTargetRow(canvas, editor, other, new UiRect(listR.X + padIn, ry, innerW, rowH), s);
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdTargetScroll, listR, contentH);
    }

    /// <summary>
    /// Draws one visible target faction row: name, stepped Meitou slider with 0-notch, inline numeric box, and standing label.
    /// </summary>
    void DrawTargetRow(KitCanvas canvas, DebugRelationsEditor editor, int other, UiRect rowR, float s)
    {
        var t = canvas.Tokens;
        var rel = editor.LiveRelation(other);
        bool sliding = _slidingTarget == other;
        float shown = sliding ? _slidingValue : rel.Towards;
        bool mixed = !sliding && rel.Mixed;
        bool rowHovered = canvas.Input.Hovers(rowR);

        var bg = rowHovered ? UiTokens.Rgba(38, 31, 25, 0.68f) : UiTokens.Rgba(16, 13, 11, 0.45f);
        var rim = rowHovered ? t.Main with { W = 0.16f } : t.PlateRimSoft with { W = 0.50f };
        canvas.Renderer.Rect(rowR, bg, 4f * s, rim, 1f * s);

        float padX = 10f * s;
        float gap = 8f * s;
        float infoW = 122f * s;
        float valW = 56f * s;
        float nameW = MathF.Max(110f * s, (rowR.Width - padX * 2f - infoW - valW - gap * 3f) * 0.45f);
        float sliderX = rowR.X + padX + nameW + gap;
        float sliderW = MathF.Max(110f * s, rowR.X + rowR.Width - padX - infoW - gap - valW - gap - sliderX);
        float valX = sliderX + sliderW + gap;
        float infoX = valX + valW + gap;

        string name = editor.NameOf(other);
        float namePx = 12f * s;
        var nameR = new UiRect(rowR.X + padX, rowR.Y, nameW, rowR.Height);
        string fittedName = canvas.Renderer.FitText(name, nameW, namePx);
        float nameY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(namePx)) * 0.5f;
        canvas.Renderer.DrawText(fittedName, nameR.X, nameY, namePx, rowHovered ? t.PaperLight : t.Main);
        if (fittedName != name && canvas.Input.Hovers(nameR)) canvas.Input.SetTooltip(nameR, name);

        DrawRowSlider(canvas, editor, other, new UiRect(sliderX, rowR.Y, sliderW, rowR.Height), ref shown, ref sliding, s);

        var valInk = sliding
            ? StandingInk(t, shown)
            : !rel.Known || mixed
                ? t.GreyedBright
                : StandingInk(t, shown);
        string displayVal = sliding
            ? DebugRelationsEditor.Format(shown)
            : !rel.Known
                ? "-"
                : mixed
                    ? "~"
                    : DebugRelationsEditor.Format(shown);
        string initialEdit = sliding || (rel.Known && !mixed) ? DebugRelationsEditor.Format(shown) : "";
        float boxH = 22f * s;
        var valR = new UiRect(valX, rowR.Y + (rowR.Height - boxH) * 0.5f, valW, boxH);
        ulong valId = KitMotion.Id(RowValueScope, other);
        if (DrawNumericBox(canvas, valId, valR, displayVal, initialEdit, valInk, s))
            _editingTarget = other;

        string standing = sliding
            ? DebugRelationsEditor.StandingLabel(shown, shown)
            : !rel.Known
                ? "Not synced"
                : mixed
                    ? $"Mixed ({DebugRelationsEditor.Format(rel.Min)}..{DebugRelationsEditor.Format(rel.Max)})"
                    : DebugRelationsEditor.StandingLabel(shown, rel.Back);
        var standingCol = sliding
            ? StandingBadgeInk(t, shown)
            : !rel.Known
                ? t.GreyedBright
                : mixed
                    ? t.BrassLight
                    : StandingBadgeInk(t, shown);
        float infoPx = 11.5f * s;
        string fittedInfo = canvas.Renderer.FitText(standing, infoW, infoPx);
        float infoY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(infoPx)) * 0.5f;
        canvas.Renderer.DrawText(fittedInfo, infoX, infoY, infoPx, standingCol);
    }

    /// <summary>
    /// Draws a target row's stepped Meitou slider (<c>&lt;</c>, carved groove with 0-notch, raised knob, <c>&gt;</c>); steppers send at once while
    /// drags preview live until pointer release.
    /// </summary>
    void DrawRowSlider(KitCanvas canvas, DebugRelationsEditor editor, int other, UiRect r, ref float shown, ref bool sliding, float s)
    {
        float btnSz = MathF.Min(r.Height - 4f * s, SliderLook.StepperSize * s);
        float gap = SliderLook.Gap * s;
        float btnY = r.Y + (r.Height - btnSz) * 0.5f;
        var lessR = new UiRect(r.X, btnY, btnSz, btnSz);
        var moreR = new UiRect(r.X + r.Width - btnSz, btnY, btnSz, btnSz);
        var trackR = new UiRect(lessR.X + btnSz + gap, r.Y, MathF.Max(20f, moreR.X - gap - (lessR.X + btnSz + gap)), r.Height);

        float step = canvas.Input.ShiftHeld ? 10f : 1f;
        if (canvas.ForgedButton(KitMotion.Id(RowLessScope, other), lessR, "<",
            disabled: shown <= DebugRelationsLayout.RelationMin, fontSize: 10.5f, uppercase: false))
        {
            float next = Math.Clamp(MathF.Round(shown) - step, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
            editor.SendRelation(other, next);
            shown = next;
        }

        if (canvas.ForgedButton(KitMotion.Id(RowMoreScope, other), moreR, ">",
            disabled: shown >= DebugRelationsLayout.RelationMax, fontSize: 10.5f, uppercase: false))
        {
            float next = Math.Clamp(MathF.Round(shown) + step, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
            editor.SendRelation(other, next);
            shown = next;
        }

        var (hovered, pressed, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(RowTrackScope, other), trackR, null, focusable: true, silent: true);
        if (pressed && trackR.Width > 0f)
        {
            float val = PointerToRelation(canvas.Input.Pointer.X, trackR);
            _slidingTarget = other;
            _slidingValue = val;
            shown = val;
            sliding = true;
        }
        else if (clicked && !sliding && trackR.Width > 0f)
        {
            float val = PointerToRelation(canvas.Input.Pointer.X, trackR);
            editor.SendRelation(other, val);
            shown = val;
        }

        float fraction = SliderLook.Fraction(shown, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
        canvas.SliderGroove(trackR, fraction, notch: 0.5f);
        canvas.SliderKnob(trackR, fraction, hovered || pressed || sliding);
    }

    #endregion

    #region Footer ("All factions" Bar)

    /// <summary>
    /// Draws the bottom bulk bar ("All factions" slider, value box, APPLY ALL button, status message, and help hint).
    /// </summary>
    void DrawFooter(KitCanvas canvas, DebugRelationsEditor editor, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Rule(r.X, r.Y, r.Width, soft: true);

        float topY = r.Y + 8f * s;
        float rowH = 28f * s;
        float x = r.X;

        float labelPx = 12f * s;
        const string allLabel = "All factions";
        float labelW = canvas.Renderer.MeasureText(allLabel, labelPx) + 10f * s;
        canvas.Renderer.DrawText(allLabel, x, topY + (rowH - canvas.Renderer.LineHeight(labelPx)) * 0.5f, labelPx, t.Main);
        x += labelW;

        float sliderW = 240f * s;
        DrawAllSlider(canvas, editor, new UiRect(x, topY, sliderW, rowH), s);
        x += sliderW + 8f * s;

        float valW = 58f * s;
        float boxH = 24f * s;
        var valR = new UiRect(x, topY + (rowH - boxH) * 0.5f, valW, boxH);
        string formatted = DebugRelationsEditor.Format(editor.AllValue);
        DrawNumericBox(canvas, IdAllValue, valR, formatted, formatted, StandingInk(t, editor.AllValue), s);
        if (canvas.Input.EditingId == IdAllValue)
        {
            string liveClean = DebugRelationsEditor.SanitizeNumber(canvas.Input.EditBuffer);
            if (DebugRelationsEditor.TryParseRelation(liveClean, out float liveVal)) editor.AllValue = liveVal;
        }
        x += valW + 8f * s;

        float btnW = 104f * s;
        var applyR = new UiRect(x, topY, btnW, rowH);
        if (canvas.ForgedButton(IdApplyAll, applyR, "APPLY ALL", disabled: !editor.HasValidSubject, fontSize: 11.5f))
            ApplyAllFromFooter(canvas, editor);
        x += btnW + 12f * s;

        if (editor.Status.Length > 0)
        {
            float statusW = MathF.Max(20f, r.X + r.Width - x);
            float statusPx = 11.5f * s;
            string fittedStatus = canvas.Renderer.FitText(editor.Status, statusW, statusPx);
            canvas.Renderer.DrawText(fittedStatus, x, topY + (rowH - canvas.Renderer.LineHeight(statusPx)) * 0.5f, statusPx, t.BrassLight);
        }

        float helpY = topY + rowH + 6f * s;
        float helpPx = 11f * s;
        const string help = "Shift-click or Ctrl-click to select multiple factions, Ctrl+A to select all. Drag a slider or type -100 to 100 and press Enter.";
        string fittedHelp = canvas.Renderer.FitText(help, r.Width, helpPx);
        canvas.Renderer.DrawText(fittedHelp, r.X, helpY, helpPx, t.GreyedBright);
    }

    /// <summary>
    /// Commits any in-progress text in the "All factions" box and applies the bulk relation change.
    /// </summary>
    static void ApplyAllFromFooter(KitCanvas canvas, DebugRelationsEditor editor)
    {
        if (canvas.Input.EditingId == IdAllValue)
        {
            string raw = DebugRelationsEditor.SanitizeNumber(canvas.Input.EditBuffer);
            canvas.Input.CancelEdit();
            if (raw.Length > 0)
            {
                if (!DebugRelationsEditor.TryParseRelation(raw, out float parsed))
                {
                    editor.SetStatus("Type a relation from -100 to 100.");
                    return;
                }

                editor.AllValue = parsed;
            }
        }

        editor.ApplyAll();
    }

    /// <summary>
    /// Draws the bottom "All factions" stepped slider; dragging or stepping updates <see cref="DebugRelationsEditor.AllValue"/> live.
    /// </summary>
    void DrawAllSlider(KitCanvas canvas, DebugRelationsEditor editor, UiRect r, float s)
    {
        float btnSz = MathF.Min(r.Height - 2f * s, SliderLook.StepperSize * s);
        float gap = SliderLook.Gap * s;
        float btnY = r.Y + (r.Height - btnSz) * 0.5f;
        var lessR = new UiRect(r.X, btnY, btnSz, btnSz);
        var moreR = new UiRect(r.X + r.Width - btnSz, btnY, btnSz, btnSz);
        var trackR = new UiRect(lessR.X + btnSz + gap, r.Y, MathF.Max(20f, moreR.X - gap - (lessR.X + btnSz + gap)), r.Height);

        float val = editor.AllValue;
        float step = canvas.Input.ShiftHeld ? 10f : 1f;
        if (canvas.ForgedButton(IdAllLess, lessR, "<", disabled: val <= DebugRelationsLayout.RelationMin, fontSize: 10.5f, uppercase: false))
            editor.AllValue = MathF.Round(val) - step;
        if (canvas.ForgedButton(IdAllMore, moreR, ">", disabled: val >= DebugRelationsLayout.RelationMax, fontSize: 10.5f, uppercase: false))
            editor.AllValue = MathF.Round(val) + step;

        var (hovered, pressed, clicked, _, _) = canvas.Input.Interact(IdAllTrack, trackR, null, focusable: true, silent: true);
        if ((pressed || clicked) && trackR.Width > 0f)
        {
            editor.AllValue = PointerToRelation(canvas.Input.Pointer.X, trackR);
            _slidingAll = pressed;
        }

        float fraction = SliderLook.Fraction(editor.AllValue, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
        canvas.SliderGroove(trackR, fraction, notch: 0.5f);
        canvas.SliderKnob(trackR, fraction, hovered || pressed || _slidingAll);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Draws a recessed numeric input box styled to match <see cref="SliderLook"/>: centered value in <paramref name="ink"/> at rest, and full
    /// inline editing (selection, caret, clipboard, Enter/blur commit, Esc cancel) when clicked. Returns <see langword="true"/> on the frame editing
    /// begins.
    /// </summary>
    static bool DrawNumericBox(KitCanvas canvas, ulong id, UiRect r, string displayText, string initialEdit, Vector4 ink, float s)
    {
        var t = canvas.Tokens;
        var input = canvas.Input;
        bool editing = input.EditingId == id;
        float px = 12f * s;
        float lh = canvas.Renderer.LineHeight(px);
        float textY = r.Y + (r.Height - lh) * 0.5f;
        bool started = false;

        var (hovered, _, _, dbl, _) = input.Interact(id, r, null, focusable: true, silent: true);

        if (!editing && input.LeftJustPressed && !input.BlockedByWindow && input.PointerIn(r))
        {
            input.BeginEdit(id, initialEdit, r);
            if (initialEdit.Length > 0)
            {
                input.PlaceEditCaret(0, extend: false);
                input.PlaceEditCaret(initialEdit.Length, extend: true);
            }

            editing = true;
            started = true;
        }

        var rim = editing
            ? t.BrassLight with { W = 0.80f }
            : hovered
                ? t.Main with { W = 0.36f }
                : t.PlateRimSoft;
        canvas.Renderer.Rect(r, SliderLook.ValueFill, 3f * s, rim, editing ? 1.3f * s : 1f);

        canvas.Renderer.PushClip(r);
        if (editing)
        {
            input.SetEditRect(r);
            string buf = input.EditBuffer;
            float bufW = canvas.Renderer.MeasureText(buf, px);
            float textX = bufW <= r.Width - 8f * s ? r.X + (r.Width - bufW) * 0.5f : r.X + 4f * s;

            if (!started)
            {
                if (dbl)
                    input.SelectEditWord(canvas.Renderer.HitCharIndex(buf, px, input.Pointer.X - textX));
                else if (input.LeftJustPressed && input.PointerIn(r))
                    input.PlaceEditCaret(canvas.Renderer.HitCharIndex(buf, px, input.Pointer.X - textX), input.ShiftHeld, startDrag: true);
                else if (input.EditDragging && input.LeftDown)
                    input.PlaceEditCaret(canvas.Renderer.HitCharIndex(buf, px, input.Pointer.X - textX), extend: true);
            }

            if (input.EditSelectionLength > 0)
            {
                float s0 = canvas.Renderer.MeasureText(buf[..input.EditSelectionStart], px);
                float s1 = canvas.Renderer.MeasureText(buf[..(input.EditSelectionStart + input.EditSelectionLength)], px);
                canvas.Renderer.Rect(new UiRect(textX + s0, textY, MathF.Max(1f, s1 - s0), lh), t.Brass with { W = 0.55f }, 2f * s);
            }

            if (buf.Length > 0) canvas.Renderer.DrawText(buf, textX, textY, px, t.PaperLight);

            if (((int)(canvas.Motion.Time * 2f) & 1) == 0)
            {
                float caretX = textX + canvas.Renderer.MeasureText(buf[..input.EditCaret], px);
                canvas.Renderer.Rect(new UiRect(caretX, textY, 1.5f * s, lh), t.PaperLight);
            }
        }
        else
        {
            canvas.DrawCenteredText(displayText, r, px, hovered ? t.PaperLight : ink);
        }

        canvas.Renderer.PopClip();
        return started;
    }

    /// <summary>
    /// Maps a horizontal pointer coordinate inside <paramref name="trackR"/> to a rounded relation value in -100..100.
    /// </summary>
    static float PointerToRelation(float pointerX, UiRect trackR)
    {
        float frac = Math.Clamp((pointerX - trackR.X) / trackR.Width, 0f, 1f);
        return MathF.Round(DebugRelationsLayout.RelationMin + frac * (DebugRelationsLayout.RelationMax - DebugRelationsLayout.RelationMin));
    }

    /// <summary>
    /// Value box ink for <paramref name="relation"/>: allied green, hostile red, or main bone.
    /// </summary>
    static Vector4 StandingInk(UiTokens t, float relation)
    {
        if (relation >= FactionRelations.AllyThreshold) return t.Good;
        if (relation <= FactionRelations.HostileThreshold) return t.BadBright;
        return t.Main;
    }

    /// <summary>
    /// Standing label ink for <paramref name="relation"/>: allied green, hostile red, or muted grey for neutral.
    /// </summary>
    static Vector4 StandingBadgeInk(UiTokens t, float relation)
    {
        if (relation >= FactionRelations.AllyThreshold) return t.Good;
        if (relation <= FactionRelations.HostileThreshold) return t.BadBright;
        return t.GreyedBright;
    }

    #endregion
}
