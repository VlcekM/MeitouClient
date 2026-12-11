using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Reworked native Meitou UI New Game dialog rendered on <see cref="KitCanvas"/> when <c>"new-game"</c> is open in <see cref="UiMode.Meitou"/>.
/// Features a larger floating rust plate, a searchable scrollable list of all starts on the left (the custom start generator first), the selected
/// start's details on the top right, and always-enabled world/difficulty advanced settings with detailed explanations on the bottom right; the custom
/// start shows its generator (<see cref="MeitouCustomStartPanel"/>) and the settings on two tabs instead.
/// </summary>
internal sealed class MeitouNewGameDialog
{
    #region Constants & Fields

    /// <summary>
    /// Logical window dimensions (scaled with the same 16:9 unit density as <see cref="MeitouLoadDialog"/>).
    /// </summary>
    const float LogicalWidth = 1080f, LogicalHeight = 660f;

    /// <summary>
    /// Compact layout proportions in logical pixels matching <see cref="MeitouLoadDialog"/>.
    /// </summary>
    const float HeaderHeight = 42f, FooterHeight = 44f, Pad = 12f, LeftWidth = 296f, ColumnGap = 12f;

    /// <summary>
    /// Open/close animation timings (seconds) and vertical glide distance (matching <see cref="MeitouLoadDialog"/>).
    /// </summary>
    const float OpenDuration = 0.22f, CloseDuration = 0.13f, OpenSlidePx = 28f;

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8100u);
    static readonly ulong IdSearch = KitMotion.Id(0x8101u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x8102u);
    static readonly ulong IdStartScroll = KitMotion.Id(0x8103u);
    static readonly ulong IdDescScroll = KitMotion.Id(0x8104u);
    static readonly ulong IdCancel = KitMotion.Id(0x8105u);
    static readonly ulong IdBegin = KitMotion.Id(0x8106u);
    static readonly ulong IdCustomTabs = KitMotion.Id(0x8107u);
    const ulong IdDifficultyPrefix = 0x820000UL;
    const uint StartRowScope = 0x8300u;

    /// <summary>
    /// The entry of <see cref="_filtered"/> that stands for the custom start.
    /// </summary>
    const int CustomRow = -1;

    /// <summary>
    /// The custom start generator.
    /// </summary>
    readonly MeitouCustomStartPanel _customPanel = new();

    /// <summary>
    /// Reusable list of filtered start indices matching <see cref="_searchQuery"/>; <see cref="CustomRow"/> for the custom start.
    /// </summary>
    readonly List<int> _filtered = [];

    /// <summary>
    /// Current live search query filtering the starts list.
    /// </summary>
    string _searchQuery = "";

    /// <summary>
    /// Last hovered or selected option index inside the advanced settings panel (<c>-1</c> for none).
    /// </summary>
    int _hoveredOption = -1;

    /// <summary>
    /// Open/close animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Whether the dialog was open on the previous frame (resets search on fresh open).
    /// </summary>
    bool _wasOpen;

    /// <summary>
    /// The custom start is chosen rather than <see cref="FrontendScreens.StartIndex"/>'s.
    /// </summary>
    bool _customChosen;

    /// <summary>
    /// The custom start's tab: 0 its generator, 1 the world settings.
    /// </summary>
    int _customTab;

    #endregion

    #region Entry Point & Input

    /// <summary>
    /// Handles keyboard shortcuts while the New Game dialog is active (returns <see langword="true"/> when consumed).
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (input.EditingId == IdSearch || _customChosen && _customPanel.OwnsEdit(input))
        {
            if (key == Key.Escape)
            {
                input.CancelEdit();
                return true;
            }

            if (key == Key.Enter)
            {
                input.CommitEdit();
                return true;
            }

            return false;
        }

        if (key == Key.Escape)
        {
            Close(player);
            return true;
        }

        if (key is Key.Up or Key.Down && _filtered.Count > 0)
        {
            int pos = _filtered.IndexOf(_customChosen ? CustomRow : player.Frontend.StartIndex);
            int next = pos < 0 ? 0 : (pos + (key == Key.Down ? 1 : -1) + _filtered.Count) % _filtered.Count;
            Choose(player, _filtered[next]);
            return true;
        }

        if (key == Key.Enter && player.Frontend.Starts.Count > 0)
        {
            BeginSelected(player);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Draws the New Game dialog when <c>"new-game"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        bool isOpen = player.UiVisible && player.FaithfulScreens.IsOpen("new-game");
        if (isOpen && !_wasOpen)
        {
            _searchQuery = "";
            _hoveredOption = -1;
        }

        if (!isOpen && _wasOpen && canvas.Input.EditingId == IdSearch)
            canvas.Input.CancelEdit();

        _wasOpen = isOpen;

        float dt = canvas.Motion.DeltaTime;
        _openProgress = Math.Clamp(_openProgress + dt / (isOpen ? OpenDuration : -CloseDuration), 0f, 1f);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        bool blockedByMessage = player.FaithfulScreens.IsOpen("message");
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float prevScale = canvas.Scale;

        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || blockedByMessage;

        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.58f * ease);

        float winW = MathF.Round(LogicalWidth * s);
        float winH = MathF.Round(LogicalHeight * s);
        float winX = MathF.Round((viewportW - winW) * 0.5f);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(winX, winY, winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);

        DrawHeader(canvas, player, winR, s);

        float pad = Pad * s;
        float bodyY = winR.Y + HeaderHeight * s + 8f * s;
        float bodyH = winR.Height - HeaderHeight * s - FooterHeight * s - 16f * s;
        float leftW = LeftWidth * s;
        float colGap = ColumnGap * s;

        var leftR = new UiRect(winR.X + pad, bodyY, leftW, bodyH);
        var rightR = new UiRect(leftR.X + leftW + colGap, bodyY, winR.Width - pad * 2f - leftW - colGap, bodyH);

        DrawStartsColumn(canvas, player, leftR, s);
        DrawDetailAndAdvanced(canvas, player, rightR, s);
        DrawFooter(canvas, player, winR, s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Drawing Sections

    /// <summary>
    /// Draws the dark forged header bar with title and close button.
    /// </summary>
    void DrawHeader(KitCanvas canvas, PlayerInterface player, UiRect winR, float s)
    {
        var t = canvas.Tokens;
        float headH = HeaderHeight * s;
        var headR = new UiRect(winR.X, winR.Y, winR.Width, headH);
        canvas.Renderer.Rect(headR, UiTokens.Rgba(12, 9, 8, 0.55f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 18f * s;
        string title = Loc.Tr("Choose your beginning");
        canvas.Renderer.DrawText(title, winR.X + Pad * s, winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f,
            titlePx, t.PaperLight, 1.0f * s, uppercase: true);

        float closeSz = 26f * s;
        var closeR = new UiRect(winR.X + winR.Width - Pad * s - closeSz, winR.Y + (headH - closeSz) * 0.5f, closeSz, closeSz);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s)) Close(player);
    }

    /// <summary>
    /// Draws the left column: live search input, match count, and scrollable list of game starts.
    /// </summary>
    void DrawStartsColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        var starts = player.Frontend.Starts;

        float searchH = 28f * s;
        var searchR = new UiRect(r.X, r.Y, r.Width, searchH);
        _searchQuery = MeitouDialogWidgets.DrawSearchBox(canvas, IdSearch, IdSearchClear, searchR, _searchQuery,
            Loc.Tr("Search starts..."), s);

        FilterStarts(starts);

        float countY = searchR.Y + searchH + 5f * s;
        float countPx = 10.5f * s;
        // The custom start is a generator, not one of the data's starts: the counts leave it out.
        int matching = _filtered.Count(i => i != CustomRow);
        string countText = _searchQuery.Length > 0
            ? Loc.Tr("{1} of {2} starts", matching, starts.Count)
            : Loc.Tr("{1} starts", starts.Count);
        canvas.Renderer.DrawText(countText, r.X + 2f * s, countY, countPx, t.GreyedBright, 0.4f * s, uppercase: true);

        float listY = countY + canvas.Renderer.LineHeight(countPx) + 5f * s;
        var listR = new UiRect(r.X, listY, r.Width, MathF.Max(40f, r.Y + r.Height - listY));
        canvas.Well(listR, 6f);

        if (_filtered.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No matching starts"), listR, 12f * s, t.GreyedBright);
            return;
        }

        var (clicked, doubleClicked) = MeitouDialogWidgets.DrawRowList(canvas, IdStartScroll, StartRowScope, listR, _filtered.Count, 42f * s,
            i => IsChosen(player, _filtered[i]), (i, rowR, selected) => DrawStartRow(canvas, starts, _filtered[i], rowR, selected, s), s);

        if (clicked >= 0) Choose(player, _filtered[clicked]);
        if (doubleClicked < 0) return;

        Choose(player, _filtered[doubleClicked]);
        BeginSelected(player);
    }

    /// <summary>
    /// One row of the starts list: the start's name over its difficulty, cash and style (the custom start's name over its summary).
    /// </summary>
    static void DrawStartRow(KitCanvas canvas, IReadOnlyList<NewGameStart> starts, int startIdx, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        string name, meta;
        if (startIdx == CustomRow)
        {
            name = Loc.Tr("Custom start");
            meta = Loc.Tr("Your own squad, cash, town and gear");
        }
        else
        {
            var start = starts[startIdx];
            name = ShownText.Record(start.Id, start.Name);
            meta = StartSummary(start);
        }

        float textX = rowR.X + 9f * s;
        float textW = rowR.Width - 16f * s;
        float namePx = 12f * s;
        float metaPx = 10.5f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(name, textW, namePx), textX, rowR.Y + 5f * s, namePx, selected ? t.PaperLight : t.Main);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(meta, textW, metaPx), textX, rowR.Y + 23f * s, metaPx,
            selected ? t.BrassLight : t.GreyedBright);
    }

    /// <summary>
    /// A start's difficulty, cash and style joined with <c> | </c>, the blank ones left out.
    /// </summary>
    static string StartSummary(NewGameStart start)
    {
        string diff = ShownText.Record(start.Id, start.Difficulty, "difficulty");
        string style = ShownText.Record(start.Id, start.Style, "style");
        string cash = "c." + start.Money.ToString("N0", CultureInfo.InvariantCulture);
        return string.Join(" | ", new[] { diff, cash, style }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    /// <summary>
    /// Draws the right column: selected start title, metadata chips, scrollable description, and always-enabled advanced settings.
    /// </summary>
    void DrawDetailAndAdvanced(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        if (_customChosen)
        {
            DrawCustomStart(canvas, player, r, s);
            return;
        }

        var starts = player.Frontend.Starts;
        NewGameStart? start = starts.Count > 0
            ? starts[Math.Clamp(player.Frontend.StartIndex, 0, starts.Count - 1)]
            : null;

        float detailH = 188f * s;
        var detailR = new UiRect(r.X, r.Y, r.Width, detailH);
        DrawStartDetail(canvas, start, detailR, s);

        float sepY = detailR.Y + detailH + 8f * s;
        canvas.Rule(r.X, sepY, r.Width);

        float advY = sepY + 9f * s;
        var advR = new UiRect(r.X, advY, r.Width, MathF.Max(120f * s, r.Y + r.Height - advY));
        MeitouDialogWidgets.DrawDifficultyPanel(canvas, player, advR, IdDifficultyPrefix, ref _hoveredOption, twoColumnSliders: true, s);
    }

    /// <summary>
    /// Draws the custom start's two tabs, its generator and the world settings, and the chosen tab.
    /// </summary>
    void DrawCustomStart(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        float tabsH = 28f * s;
        string[] tabs = [Loc.Tr("Start setup"), Loc.Tr("World settings")];
        _customTab = canvas.SegmentedSwitch(IdCustomTabs, new UiRect(r.X, r.Y, r.Width, tabsH), tabs, _customTab);

        float bodyY = r.Y + tabsH + 10f * s;
        var bodyR = new UiRect(r.X, bodyY, r.Width, MathF.Max(120f * s, r.Y + r.Height - bodyY));
        if (_customTab == 0) _customPanel.Draw(canvas, player, bodyR, s);
        else MeitouDialogWidgets.DrawDifficultyPanel(canvas, player, bodyR, IdDifficultyPrefix, ref _hoveredOption, twoColumnSliders: true, s);
    }

    /// <summary>
    /// Draws the chosen start's title, Difficulty/Cash/Play Style badges, and scrollable description well.
    /// </summary>
    static void DrawStartDetail(KitCanvas canvas, NewGameStart? start, UiRect r, float s)
    {
        var t = canvas.Tokens;
        if (start is null)
        {
            canvas.Well(r, 6f);
            canvas.DrawCenteredText(Loc.Tr("No game starts available"), r, 12f * s, t.GreyedBright);
            return;
        }

        string name = ShownText.Record(start.Id, start.Name);
        float titlePx = 16.5f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(name, r.Width, titlePx), r.X, r.Y, titlePx, t.PaperLight);

        float chipY = r.Y + canvas.Renderer.LineHeight(titlePx) + 6f * s;
        float chipH = 24f * s;
        float chipGap = 6f * s;
        float chipW = (r.Width - chipGap * 2f) / 3f;

        string diff = ShownText.Record(start.Id, start.Difficulty, "difficulty");
        string cash = "c." + start.Money.ToString("N0", CultureInfo.InvariantCulture);
        string style = ShownText.Record(start.Id, start.Style, "style");

        DrawMetaChip(canvas, new UiRect(r.X, chipY, chipW, chipH), Loc.Tr("Difficulty"), diff, DifficultyColour(start.Difficulty, t), s);
        DrawMetaChip(canvas, new UiRect(r.X + chipW + chipGap, chipY, chipW, chipH), Loc.Tr("Cash"), cash, t.BrassLight, s);
        DrawMetaChip(canvas, new UiRect(r.X + (chipW + chipGap) * 2f, chipY, chipW, chipH), Loc.Tr("Play Style"), style, t.PaperLight, s);

        float descY = chipY + chipH + 8f * s;
        var descR = new UiRect(r.X, descY, r.Width, MathF.Max(48f * s, r.Y + r.Height - descY));
        canvas.Well(descR, 6f);

        string desc = ShownText.Record(start.Id, start.Description, "description");
        float padX = 10f * s, padY = 8f * s;
        var innerR = new UiRect(descR.X + padX, descR.Y + padY, MathF.Max(20f, descR.Width - padX * 2f - 6f * s),
            MathF.Max(16f, descR.Height - padY * 2f));
        float bodyPx = 12f * s;
        var lines = canvas.Renderer.WrapText(desc, innerR.Width, bodyPx);
        float step = canvas.Renderer.LineHeight(bodyPx) + 2f * s;
        float contentH = lines.Count * step;
        float scroll = canvas.Input.Scroll(IdDescScroll, descR, contentH, 28f * s, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = innerR.Y + i * step - scroll;
            if (ly + step < innerR.Y || ly > innerR.Y + innerR.Height) continue;
            canvas.Renderer.DrawText(lines[i], innerR.X, ly, bodyPx, t.Main);
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdDescScroll, descR, contentH);
    }

    /// <summary>
    /// Draws a single compact key-value metadata pill for the selected start.
    /// </summary>
    static void DrawMetaChip(KitCanvas canvas, UiRect r, string label, string value, Vector4 valueColour, float s)
    {
        var t = canvas.Tokens;
        canvas.Renderer.Rect(r, UiTokens.Rgba(16, 12, 10, 0.70f), 4f * s, t.PlateRimSoft, 1f * s);
        var inner = new UiRect(r.X + 8f * s, r.Y, MathF.Max(10f, r.Width - 16f * s), r.Height);
        canvas.KeyValueRow(inner, label, value, valueColour, 11.5f);
    }

    /// <summary>
    /// Draws the footer bar with modified-settings indicator, Cancel button, and primary worn-paper Begin button.
    /// </summary>
    void DrawFooter(KitCanvas canvas, PlayerInterface player, UiRect winR, float s)
    {
        var t = canvas.Tokens;
        float footH = FooterHeight * s;
        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        if (MeitouDialogWidgets.HasCustomDifficulty(player.AdvancedOptions.NewGameOptions))
        {
            float notePx = 11.5f * s;
            canvas.Renderer.DrawText(Loc.Tr("Custom difficulty settings active"), winR.X + Pad * s,
                footY + (footH - canvas.Renderer.LineHeight(notePx)) * 0.5f, notePx, t.BrassLight);
        }

        float btnH = 30f * s;
        float btnY = footY + (footH - btnH) * 0.5f;
        float beginW = 148f * s;
        float cancelW = 104f * s;
        float gap = 8f * s;

        var beginR = new UiRect(winR.X + winR.Width - Pad * s - beginW, btnY, beginW, btnH);
        var cancelR = new UiRect(beginR.X - gap - cancelW, btnY, cancelW, btnH);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f))
            Close(player);

        if (canvas.PaperButton(IdBegin, beginR, Loc.Tr("Begin"), disabled: player.Frontend.Starts.Count == 0, fontSize: 13f))
            BeginSelected(player);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Populates <see cref="_filtered"/> with indices of starts matching <see cref="_searchQuery"/>.
    /// </summary>
    void FilterStarts(IReadOnlyList<NewGameStart> starts)
    {
        _filtered.Clear();
        string q = _searchQuery.Trim();
        if (q.Length == 0 || Loc.Tr("Custom start").Contains(q, StringComparison.OrdinalIgnoreCase)) _filtered.Add(CustomRow);

        for (int i = 0; i < starts.Count; i++)
        {
            if (q.Length == 0)
            {
                _filtered.Add(i);
                continue;
            }

            var st = starts[i];
            if (ShownText.Record(st.Id, st.Name).Contains(q, StringComparison.OrdinalIgnoreCase)
                || ShownText.Record(st.Id, st.Difficulty, "difficulty").Contains(q, StringComparison.OrdinalIgnoreCase)
                || ShownText.Record(st.Id, st.Style, "style").Contains(q, StringComparison.OrdinalIgnoreCase)
                || ShownText.Record(st.Id, st.Description, "description").Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _filtered.Add(i);
            }
        }
    }

    /// <summary>
    /// Returns a semantic tint colour for common start difficulty strings (matches the unlocalised record field).
    /// </summary>
    static Vector4 DifficultyColour(string rawDifficulty, UiTokens t)
    {
        string lower = rawDifficulty.ToLowerInvariant();
        if (lower.Contains("hard", StringComparison.Ordinal)
            || lower.Contains("impossible", StringComparison.Ordinal)
            || lower.Contains("very", StringComparison.Ordinal))
            return t.BadBright;

        if (lower.Contains("easy", StringComparison.Ordinal))
            return t.Good;

        return t.PaperLight;
    }

    /// <summary>
    /// Whether the entry <paramref name="startIdx"/> of <see cref="_filtered"/> is the chosen start.
    /// </summary>
    bool IsChosen(PlayerInterface player, int startIdx) =>
        startIdx == CustomRow ? _customChosen : !_customChosen && startIdx == player.Frontend.StartIndex;

    /// <summary>
    /// Chooses the entry <paramref name="startIdx"/> of <see cref="_filtered"/>.
    /// </summary>
    void Choose(PlayerInterface player, int startIdx)
    {
        _customChosen = startIdx == CustomRow;
        if (!_customChosen) player.Frontend.StartIndex = startIdx;
    }

    /// <summary>
    /// Starts the currently selected game start, or the custom start built from the generator (asking confirmation when a game is already in play).
    /// </summary>
    void BeginSelected(PlayerInterface player)
    {
        var starts = player.Frontend.Starts;
        if (starts.Count == 0) return;

        if (_customChosen)
        {
            if (_customPanel.Build(player) is not { } custom) return;

            player.Frontend.PendingCustomStart = custom;
            player.Frontend.BeginNewGame(custom);
            return;
        }

        var start = starts[Math.Clamp(player.Frontend.StartIndex, 0, starts.Count - 1)];
        player.Frontend.BeginNewGame(start);
    }

    /// <summary>
    /// Closes the New Game dialog and updates menu pause state.
    /// </summary>
    static void Close(PlayerInterface player)
    {
        player.FaithfulScreens.Close("new-game");
        player.UpdateMenuPause();
    }

    #endregion
}
