using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Shared Meitou UI World / Advanced Difficulty Settings panel used by <see cref="MeitouNewGameDialog"/> and <see cref="MeitouImportModal"/>.
/// Renders the profile bar (picker dropdown, inline save, delete), the 7 difficulty sliders, both checkboxes with inline summaries, and the
/// recessed help explanation box.
/// </summary>
internal sealed class MeitouDifficultyPanel
{
    #region Fields & State

    /// <summary>
    /// Base widget ID prefix distinguishing instances across dialogs.
    /// </summary>
    readonly ulong _idPrefix;

    /// <summary>
    /// Last hovered or selected option index (<c>0..6</c> sliders, <c>7..8</c> ticks, <c>-1</c> none).
    /// </summary>
    int _hoveredOption = -1;

    /// <summary>
    /// Option index whose help text was last drawn (resets help scroll when switching options).
    /// </summary>
    int _lastHelpOption = -2;

    /// <summary>
    /// Whether the saved-profiles dropdown menu is currently open.
    /// </summary>
    bool _dropdownOpen;

    /// <summary>
    /// Whether the profile bar is currently in inline save-profile naming mode.
    /// </summary>
    bool _naming;

    /// <summary>
    /// Current text buffer while naming a profile to save.
    /// </summary>
    string _nameBuffer = "";

    /// <summary>
    /// Auto-focuses the profile name input on the next frame after entering naming mode.
    /// </summary>
    bool _focusNamePending;

    /// <summary>
    /// Creates a difficulty panel using <paramref name="idPrefix"/> for its <see cref="KitInput"/> widget IDs.
    /// </summary>
    public MeitouDifficultyPanel(ulong idPrefix) => _idPrefix = idPrefix;

    /// <summary>
    /// Widget ID for the inline profile name text input.
    /// </summary>
    ulong IdNameInput => _idPrefix ^ 0x201UL;

    /// <summary>
    /// Resets transient hover, dropdown and naming state when the hosting dialog opens or closes.
    /// </summary>
    public void Reset(KitInput? input = null)
    {
        if (input is not null && input.EditingId == IdNameInput)
            input.CancelEdit();

        _hoveredOption = -1;
        _lastHelpOption = -2;
        _dropdownOpen = false;
        _naming = false;
        _nameBuffer = "";
        _focusNamePending = false;
    }

    /// <summary>
    /// Whether this panel currently owns active text editing in <paramref name="input"/>.
    /// </summary>
    public bool OwnsEdit(KitInput input) => _naming && input.EditingId == IdNameInput;

    /// <summary>
    /// Handles Escape and Enter while naming a profile or browsing the profile dropdown. Returns <see langword="true"/> when consumed.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (_naming)
        {
            if (key == Key.Escape)
            {
                CancelNaming(input);
                return true;
            }

            if (key == Key.Enter)
            {
                CommitSaveProfile(player, input);
                return true;
            }

            return false;
        }

        if (_dropdownOpen && key == Key.Escape)
        {
            _dropdownOpen = false;
            return true;
        }

        return false;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the complete Advanced / World Difficulty Settings panel inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, bool twoColumnSliders, float s)
    {
        var t = canvas.Tokens;
        var adv = player.AdvancedOptions;
        var settings = adv.NewGameOptions;

        // Section header + Reset defaults button.
        float headH = 22f * s;
        float headingPx = 11.5f * s;
        canvas.Renderer.DrawText(Loc.Tr("Advanced settings"), r.X, r.Y + (headH - canvas.Renderer.LineHeight(headingPx)) * 0.5f,
            headingPx, t.BrassLight, 0.8f * s, uppercase: true);

        bool custom = HasCustomDifficulty(settings);
        float resetW = 110f * s;
        var resetR = new UiRect(r.X + r.Width - resetW, r.Y, resetW, headH);
        if (canvas.ForgedButton(_idPrefix ^ 0x100UL, resetR, Loc.Tr("Reset defaults"), disabled: !custom, fontSize: 10.5f, uppercase: true))
        {
            adv.NewGameOptions = new NewGameSettings();
            _dropdownOpen = false;
        }

        float curY = r.Y + headH + 5f * s;
        canvas.Rule(r.X, curY, r.Width, soft: true);
        curY += 6f * s;

        // Profile bar (picker dropdown, inline save, delete).
        float barH = 26f * s;
        var barR = new UiRect(r.X, curY, r.Width, barH);
        var pickerR = DrawProfileBar(canvas, player, barR, s);
        curY += barH + 6f * s;

        // Block pointer interaction on controls below while the profile dropdown is open.
        bool prevBlocked = canvas.Input.BlockedByWindow;
        if (_dropdownOpen) canvas.Input.BlockedByWindow = true;

        curY = DrawSlidersGrid(canvas, adv, r.X, curY, r.Width, twoColumnSliders, s);
        curY = DrawTickCards(canvas, adv, r.X, curY, r.Width, s);

        float helpH = MathF.Max(58f * s, r.Y + r.Height - curY);
        DrawHelpBox(canvas, player, new UiRect(r.X, curY, r.Width, helpH), s);

        canvas.Input.BlockedByWindow = prevBlocked;

        if (_dropdownOpen)
            DrawProfileDropdown(canvas, adv, pickerR, r.Y + r.Height, s);
    }

    /// <summary>
    /// Draws the profile bar (either the profile picker + Save/Delete buttons, or the inline profile name input + Save/Cancel buttons).
    /// Returns the picker button rect used to anchor the dropdown.
    /// </summary>
    UiRect DrawProfileBar(KitCanvas canvas, PlayerInterface player, UiRect barR, float s)
    {
        var t = canvas.Tokens;
        var adv = player.AdvancedOptions;

        float lblPx = 11f * s;
        string lblText = Loc.Tr("Profile");
        float lblW = MathF.Min(barR.Width * 0.22f, canvas.Renderer.MeasureText(lblText.ToUpperInvariant(), lblPx, 0.5f * s) + 10f * s);
        canvas.Renderer.DrawText(lblText, barR.X + 2f * s, barR.Y + (barR.Height - canvas.Renderer.LineHeight(lblPx)) * 0.5f,
            lblPx, t.GreyedBright, 0.5f * s, uppercase: true);

        float contentX = barR.X + lblW;
        float contentW = MathF.Max(80f * s, barR.Width - lblW);
        float gap = 6f * s;

        if (_naming)
        {
            DrawNamingBar(canvas, player, new UiRect(contentX, barR.Y, contentW, barR.Height), gap, s);
            return new UiRect(contentX, barR.Y, contentW, barR.Height);
        }

        int matched = adv.Profiles.FindMatching(adv.NewGameOptions);
        bool custom = HasCustomDifficulty(adv.NewGameOptions);
        string activeLabel = matched >= 0
            ? adv.Profiles.Profiles[matched].Name
            : custom
                ? Loc.Tr("Custom")
                : Loc.Tr("Default");

        float delW = 68f * s;
        float saveW = 104f * s;
        float pickerW = MathF.Max(90f * s, contentW - saveW - delW - gap * 2f);
        var pickerR = new UiRect(contentX, barR.Y, pickerW, barR.Height);
        var saveR = new UiRect(pickerR.X + pickerW + gap, barR.Y, saveW, barR.Height);
        var delR = new UiRect(saveR.X + saveW + gap, barR.Y, delW, barR.Height);

        DrawProfilePickerButton(canvas, pickerR, activeLabel, matched >= 0, s);

        if (canvas.ForgedButton(_idPrefix ^ 0x202UL, saveR, Loc.Tr("Save profile"), fontSize: 10.5f))
        {
            _naming = true;
            _dropdownOpen = false;
            _nameBuffer = matched >= 0 ? adv.Profiles.Profiles[matched].Name : "";
            _focusNamePending = true;
        }

        if (canvas.ForgedButton(_idPrefix ^ 0x203UL, delR, Loc.Tr("Delete"), danger: true, disabled: matched < 0,
                fontSize: 10.5f, tooltip: Loc.Tr("Delete profile")))
        {
            adv.Profiles.DeleteProfile(matched);
            _dropdownOpen = false;
        }

        return pickerR;
    }

    /// <summary>
    /// Draws the inline profile naming text input with Save and Cancel buttons.
    /// </summary>
    void DrawNamingBar(KitCanvas canvas, PlayerInterface player, UiRect r, float gap, float s)
    {
        float saveW = 72f * s;
        float cancelW = 76f * s;
        float inputW = MathF.Max(80f * s, r.Width - saveW - cancelW - gap * 2f);

        var inputR = new UiRect(r.X, r.Y, inputW, r.Height);
        var saveR = new UiRect(inputR.X + inputW + gap, r.Y, saveW, r.Height);
        var cancelR = new UiRect(saveR.X + saveW + gap, r.Y, cancelW, r.Height);

        if (_focusNamePending)
        {
            canvas.Input.BeginEdit(IdNameInput, _nameBuffer, inputR);
            _focusNamePending = false;
        }

        _nameBuffer = MeitouDialogWidgets.DrawTextInput(canvas, IdNameInput, inputR, _nameBuffer, Loc.Tr("Profile name..."), s, fontSize: 11.5f);

        if (canvas.PaperButton(_idPrefix ^ 0x204UL, saveR, Loc.Tr("Save"), disabled: string.IsNullOrWhiteSpace(_nameBuffer), fontSize: 11f))
            CommitSaveProfile(player, canvas.Input);

        if (canvas.ForgedButton(_idPrefix ^ 0x205UL, cancelR, Loc.Tr("Cancel"), fontSize: 10.5f))
            CancelNaming(canvas.Input);
    }

    /// <summary>
    /// Draws the clickable profile selector button with its active label and dropdown chevron.
    /// </summary>
    void DrawProfilePickerButton(KitCanvas canvas, UiRect pickerR, string label, bool isSavedProfile, float s)
    {
        var t = canvas.Tokens;
        var (hov, _, clicked, _, _) = canvas.Input.Interact(_idPrefix ^ 0x200UL, pickerR, null, focusable: true);
        if (clicked) _dropdownOpen = !_dropdownOpen;

        var fill = _dropdownOpen
            ? UiTokens.Rgba(52, 41, 32, 0.90f)
            : hov
                ? UiTokens.Rgba(40, 32, 26, 0.80f)
                : UiTokens.Rgba(18, 14, 11, 0.78f);
        var rim = _dropdownOpen
            ? t.BrassLight with { W = 0.75f }
            : hov
                ? t.Main with { W = 0.35f }
                : t.PlateRimSoft;
        canvas.Renderer.Rect(pickerR, fill, 4f * s, rim, 1f * s);

        float textPx = 11.5f * s;
        float chevronSpace = 20f * s;
        float textW = MathF.Max(20f, pickerR.Width - 10f * s - chevronSpace);
        var ink = isSavedProfile ? t.BrassLight : t.PaperLight;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(label, textW, textPx), pickerR.X + 8f * s,
            pickerR.Y + (pickerR.Height - canvas.Renderer.LineHeight(textPx)) * 0.5f, textPx, ink);

        DrawChevron(canvas, pickerR.X + pickerR.Width - 12f * s, pickerR.Y + pickerR.Height * 0.5f, 3.6f * s, _dropdownOpen,
            _dropdownOpen || hov ? t.PaperLight : t.GreyedBright);
    }

    /// <summary>
    /// Draws the dropdown list of profiles (Default + all saved profiles, each with an inline delete button) anchored below <paramref name="pickerR"/>.
    /// </summary>
    void DrawProfileDropdown(KitCanvas canvas, AdvancedOptions adv, UiRect pickerR, float maxBottom, float s)
    {
        var t = canvas.Tokens;
        var list = adv.Profiles.Profiles;
        int totalRows = 1 + list.Count;
        int matched = adv.Profiles.FindMatching(adv.NewGameOptions);
        bool isDefault = !HasCustomDifficulty(adv.NewGameOptions);

        float rowH = 26f * s;
        float rowGap = 2f * s;
        float pad = 4f * s;
        float contentH = pad * 2f + totalRows * (rowH + rowGap) - rowGap;
        float maxH = MathF.Min(pad * 2f + 6f * (rowH + rowGap) - rowGap, MathF.Max(rowH + pad * 2f, maxBottom - (pickerR.Y + pickerR.Height + 4f * s)));
        float menuH = MathF.Min(contentH, maxH);
        float menuW = MathF.Max(pickerR.Width, 210f * s);
        var menuR = new UiRect(pickerR.X, pickerR.Y + pickerR.Height + 3f * s, menuW, menuH);

        canvas.Input.RegisterOverlayHitArea(menuR);
        canvas.Plate(menuR, 5f, dropShadow: true);
        canvas.Renderer.Rect(menuR, UiTokens.Rgba(16, 12, 10, 0.94f), 5f * s, t.BrassLight with { W = 0.50f }, 1f * s);

        ulong scrollId = _idPrefix ^ 0x206UL;
        float scroll = canvas.Input.Scroll(scrollId, menuR, contentH, rowH, barPadY: 3f * s, barHitW: 12f * s);
        float innerW = menuR.Width - pad * 2f - (contentH > menuR.Height + 1f ? 8f * s : 0f);
        float textPx = 11.5f * s;
        int deleteIdx = -1;

        canvas.Renderer.PushClip(menuR);
        for (int i = 0; i < totalRows; i++)
        {
            float ry = menuR.Y + pad + i * (rowH + rowGap) - scroll;
            if (ry + rowH < menuR.Y || ry > menuR.Y + menuR.Height) continue;

            var rowR = new UiRect(menuR.X + pad, ry, innerW, rowH);
            bool selected = i == 0 ? isDefault && matched < 0 : matched == i - 1;
            string name = i == 0 ? Loc.Tr("Default") : list[i - 1].Name;

            float delBtnSz = 18f * s;
            var delBtnR = new UiRect(rowR.X + rowR.Width - delBtnSz - 4f * s, rowR.Y + (rowR.Height - delBtnSz) * 0.5f, delBtnSz, delBtnSz);
            bool delClicked = false;
            bool delHovered = false;
            if (i > 0)
            {
                (delHovered, _, delClicked, _, _) = canvas.Input.Interact(_idPrefix ^ (0x3400UL + (ulong)i), delBtnR, Loc.Tr("Delete profile"),
                    focusable: false);
                if (delClicked) deleteIdx = i - 1;
            }

            var (rowHov, _, rowClicked, _, _) = canvas.Input.Interact(_idPrefix ^ (0x3000UL + (ulong)i), rowR, null, focusable: false);
            bool showHover = rowHov && !delHovered;
            var fill = selected
                ? UiTokens.Rgba(64, 50, 38, 0.88f)
                : showHover
                    ? UiTokens.Rgba(44, 35, 28, 0.68f)
                    : UiTokens.Rgba(22, 17, 14, 0.45f);
            var rim = selected ? t.BrassLight with { W = 0.65f } : (showHover ? t.Main with { W = 0.22f } : Vector4.Zero);
            canvas.Renderer.Rect(rowR, fill, 3.5f * s, rim, rim.W > 0f ? 1f * s : 0f);

            float textMaxW = rowR.Width - 14f * s - (i > 0 ? delBtnSz + 6f * s : 0f);
            canvas.Renderer.DrawText(canvas.Renderer.FitText(name, MathF.Max(20f, textMaxW), textPx), rowR.X + 8f * s,
                rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(textPx)) * 0.5f, textPx, selected ? t.PaperLight : t.Main);

            if (i > 0)
            {
                if (delHovered)
                    canvas.Renderer.Rect(delBtnR, t.BadBright with { W = 0.25f }, 3f * s, t.BadBright with { W = 0.70f }, 1f * s);
                MeitouDialogWidgets.DrawCrossGlyph(canvas.Renderer, delBtnR, 3.4f * s, 1.3f * s, delHovered ? t.PaperLight : t.GreyedBright);
            }

            if (rowClicked && !delClicked)
            {
                adv.NewGameOptions = i == 0 ? new NewGameSettings() : WorldSettingsProfiles.ToSettings(list[i - 1]);
                _dropdownOpen = false;
            }
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, scrollId, menuR, contentH);

        if (deleteIdx >= 0)
            adv.Profiles.DeleteProfile(deleteIdx);

        if (canvas.Input.LeftJustPressed
            && !menuR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)
            && !pickerR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
        {
            _dropdownOpen = false;
        }
    }

    /// <summary>
    /// Draws the 7 difficulty sliders in either two columns (New Game) or one column (Import), returning the Y coordinate below them.
    /// </summary>
    float DrawSlidersGrid(KitCanvas canvas, AdvancedOptions adv, float x, float curY, float width, bool twoColumnSliders, float s)
    {
        int sliderCount = NewGameSettings.Options.Length;
        float rowH = 27f * s;
        float rowGap = 3f * s;
        float colGap = 12f * s;
        int leftRows = twoColumnSliders ? (sliderCount + 1) / 2 : sliderCount;
        float colW = twoColumnSliders ? (width - colGap) * 0.5f : width;

        for (int i = 0; i < sliderCount; i++)
        {
            var opt = NewGameSettings.Options[i];
            int col = twoColumnSliders && i >= leftRows ? 1 : 0;
            int row = twoColumnSliders && i >= leftRows ? i - leftRows : i;
            var rowR = new UiRect(x + col * (colW + colGap), curY + row * (rowH + rowGap), colW, rowH);

            if (!canvas.Input.BlockedByWindow && canvas.Input.Hovers(rowR)) _hoveredOption = i;

            DrawSliderRow(canvas, adv, i, opt, rowR, _idPrefix ^ ((ulong)(i + 1) * 0x1000UL), _hoveredOption == i, s);
        }

        return curY + leftRows * (rowH + rowGap) + 4f * s;
    }

    /// <summary>
    /// Draws a single difficulty slider row with label and stepped 0.05x slider notched at 1x.
    /// </summary>
    static void DrawSliderRow(KitCanvas canvas, AdvancedOptions adv, int index, NewGameSettings.Option opt, UiRect r, ulong id, bool focused, float s)
    {
        var t = canvas.Tokens;
        if (focused) canvas.Renderer.Rect(r, UiTokens.Rgba(40, 32, 26, 0.36f), 4f * s);

        float labelW = MathF.Min(r.Width * 0.44f, 172f * s);
        float lblPx = 12f * s;
        string fitted = canvas.Renderer.FitText(Loc.Tr(opt.Label), labelW - 6f * s, lblPx);
        canvas.Renderer.DrawText(fitted, r.X + 4f * s, r.Y + (r.Height - canvas.Renderer.LineHeight(lblPx)) * 0.5f,
            lblPx, focused ? t.PaperLight : t.Main);

        float val = adv.NewGameOptions[index];
        bool modified = MathF.Abs(val - 1f) > 0.001f;
        var controlR = new UiRect(r.X + labelW, r.Y, r.Width - labelW - 2f * s, r.Height);
        float next = canvas.SteppedSlider(id, controlR, val, opt.Min, opt.Max, 0.05f, FormatMultiplier, mid: 1f,
            valueInk: modified ? t.BrassLight : t.PaperLight, valueWidth: 46f);
        if (MathF.Abs(next - val) > 0.001f)
            adv.NewGameOptions = adv.NewGameOptions.Set(index, next);
    }

    /// <summary>
    /// Draws the two difficulty checkboxes side by side with inline summaries, returning the Y coordinate below them.
    /// </summary>
    float DrawTickCards(KitCanvas canvas, AdvancedOptions adv, float x, float curY, float width, float s)
    {
        var t = canvas.Tokens;
        int sliderCount = NewGameSettings.Options.Length;
        float colGap = 12f * s;
        float tickH = 38f * s;
        float tickColW = (width - colGap) * 0.5f;

        for (int i = 0; i < NewGameSettings.Ticks.Length; i++)
        {
            var tick = NewGameSettings.Ticks[i];
            var tickR = new UiRect(x + i * (tickColW + colGap), curY, tickColW, tickH);
            int optIdx = sliderCount + i;
            bool isHovered = !canvas.Input.BlockedByWindow && canvas.Input.Hovers(tickR);
            if (isHovered) _hoveredOption = optIdx;

            bool isChecked = adv.NewGameOptions.Ticked(i);
            var cardFill = isHovered || _hoveredOption == optIdx
                ? UiTokens.Rgba(44, 35, 29, 0.72f)
                : UiTokens.Rgba(16, 12, 10, 0.52f);
            var cardRim = _hoveredOption == optIdx ? t.BrassLight with { W = 0.45f } : t.PlateRimSoft;
            canvas.Renderer.Rect(tickR, cardFill, 4f * s, cardRim, 1f * s);

            float boxSz = 17f * s;
            var boxR = new UiRect(tickR.X + 8f * s, tickR.Y + (tickR.Height - boxSz) * 0.5f, boxSz, boxSz);
            ulong rowId = _idPrefix ^ ((ulong)(i + 1) * 0x7000UL);
            var (_, _, clicked, _, _) = canvas.Input.Interact(rowId, tickR, null, focusable: true);
            MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, isChecked, isHovered, s);
            if (clicked)
            {
                adv.NewGameOptions = adv.NewGameOptions.SetTick(i, !isChecked);
                _hoveredOption = optIdx;
            }

            float textX = boxR.X + boxSz + 8f * s;
            float textW = MathF.Max(20f, tickR.X + tickR.Width - textX - 8f * s);
            float titlePx = 11.5f * s;
            float subPx = 10f * s;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(Loc.Tr(tick.Label), textW, titlePx), textX, tickR.Y + 4f * s, titlePx,
                isChecked ? t.PaperLight : t.Main);
            canvas.Renderer.DrawText(canvas.Renderer.FitText(TickShortSummary(i), textW, subPx), textX, tickR.Y + 20f * s, subPx, t.GreyedBright);
        }

        return curY + tickH + 6f * s;
    }

    /// <summary>
    /// Draws a scrollable recessed help explanation box with a warm brass left accent rule.
    /// </summary>
    void DrawHelpBox(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 5f);
        canvas.Renderer.Rect(new UiRect(r.X + 1f * s, r.Y + 4f * s, 2.5f * s, MathF.Max(4f, r.Height - 8f * s)),
            t.BrassLight with { W = 0.72f }, 1.2f * s);

        var (title, body) = DifficultyHelp(player, _hoveredOption);
        float padX = 11f * s, padY = 7f * s;
        float titlePx = 11.5f * s;
        float bodyPx = 11.5f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        canvas.Renderer.DrawText(title, r.X + padX, r.Y + padY, titlePx, t.BrassLight, 0.4f * s, uppercase: true);

        var bodyR = new UiRect(r.X + padX, r.Y + padY + titleH + 3f * s, MathF.Max(20f, r.Width - padX - 10f * s),
            MathF.Max(16f, r.Height - padY * 2f - titleH - 3f * s));
        var lines = canvas.Renderer.WrapText(body, bodyR.Width - 8f * s, bodyPx);
        float lineStep = canvas.Renderer.LineHeight(bodyPx) + 1.5f * s;
        float contentH = lines.Count * lineStep;
        ulong scrollId = _idPrefix ^ 0x9999UL;
        if (_lastHelpOption != _hoveredOption)
        {
            _lastHelpOption = _hoveredOption;
            canvas.Input.SetScroll(scrollId, 0f);
        }

        float scroll = canvas.Input.Scroll(scrollId, bodyR, contentH, 22f * s, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(bodyR);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = bodyR.Y + i * lineStep - scroll;
            if (ly + lineStep < bodyR.Y || ly > bodyR.Y + bodyR.Height) continue;
            canvas.Renderer.DrawText(lines[i], bodyR.X, ly, bodyPx, t.Main);
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, scrollId, bodyR, contentH);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Returns whether <paramref name="settings"/> differs from the vanilla defaults.
    /// </summary>
    public static bool HasCustomDifficulty(NewGameSettings settings)
    {
        for (int i = 0; i < NewGameSettings.Options.Length; i++)
            if (MathF.Abs(settings[i] - 1f) > 0.001f) return true;

        for (int i = 0; i < NewGameSettings.Ticks.Length; i++)
            if (settings.Ticked(i) != NewGameSettings.Ticks[i].Default) return true;

        return false;
    }

    /// <summary>
    /// Detailed explanation shown for slider or tick index <paramref name="index"/>
    /// (<c>0..6</c> sliders, <c>7</c> Bandits loot the player, <c>8</c> Easy prospecting).
    /// </summary>
    public static (string Title, string Body) DifficultyHelp(PlayerInterface player, int index)
    {
        int sliders = NewGameSettings.Options.Length;
        if (index >= 0 && index < sliders)
        {
            var opt = NewGameSettings.Options[index];
            string catalog = player.AdvancedOptions.AdvancedHelpCatalog.TextAt(opt.HelpLine);
            string body = !string.IsNullOrWhiteSpace(catalog) ? catalog : SliderFallbackHelp(index);
            return (Loc.Tr(opt.Label), body);
        }

        if (index == sliders)
        {
            return (Loc.Tr("Bandits loot the player"),
                Loc.Tr("When enabled, hostile and bandit NPCs can loot your downed living characters: they steal food from inventory and backpacks and, if unarmed, take one weapon from hip or back. They never steal Cats (money) or strip armour from living player characters. When disabled, NPCs leave downed living player characters untouched. Dead characters and police confiscation of stolen goods are unaffected."));
        }

        if (index == sliders + 1)
        {
            return (Loc.Tr("Easy prospecting"),
                Loc.Tr("Legacy option from original Kenshi kept for save compatibility. It has no gameplay effect in either original Kenshi (1.0.68) or Meitou."));
        }

        return (Loc.Tr("World & difficulty settings"),
            Loc.Tr("Hover any setting above to see a detailed explanation of what it changes in the world."));
    }

    /// <summary>
    /// Concise 1-line summary badge shown inline under each difficulty checkbox.
    /// </summary>
    static string TickShortSummary(int tickIndex) => tickIndex switch
    {
        0 => Loc.Tr("Steals food and weapons; never Cats or living armour"),
        1 => Loc.Tr("Legacy option with no gameplay effect"),
        _ => "",
    };

    /// <summary>
    /// Fallback explanations for the 7 difficulty sliders when the game's gettext template lacks a line.
    /// </summary>
    static string SliderFallbackHelp(int index) => index switch
    {
        0 => Loc.Tr("Multiplies how long characters take to get hungry. Higher values mean slower hunger drain."),
        1 => Loc.Tr("Multiplies bleeding rate and wound degeneration. Does not change starvation speed."),
        2 => Loc.Tr("Multiplies all combat damage dealt across the world and scales combat XP accordingly."),
        3 => Loc.Tr("Multiplies the speed of crafting and production machines."),
        4 => Loc.Tr("Multiplies the speed at which research technologies complete."),
        5 => Loc.Tr("Multiplies the construction speed of buildings and furniture."),
        6 => Loc.Tr("Multiplies the number of wildlife and bandit nests spawned in each region."),
        _ => "",
    };

    /// <summary>
    /// A difficulty multiplier as its value box shows it (<c>1.25x</c>).
    /// </summary>
    static string FormatMultiplier(float value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "x";

    /// <summary>
    /// Draws a small filled triangle chevron pointing down (or up when <paramref name="open"/>).
    /// </summary>
    static void DrawChevron(KitCanvas canvas, float cx, float cy, float halfW, bool open, Vector4 colour)
    {
        float halfH = halfW * 0.65f;
        if (open)
            canvas.Renderer.Triangle(new Vector2(cx - halfW, cy + halfH), new Vector2(cx + halfW, cy + halfH), new Vector2(cx, cy - halfH), colour);
        else
            canvas.Renderer.Triangle(new Vector2(cx - halfW, cy - halfH), new Vector2(cx + halfW, cy - halfH), new Vector2(cx, cy + halfH), colour);
    }

    /// <summary>
    /// Saves <see cref="_nameBuffer"/> as a profile and exits naming mode.
    /// </summary>
    void CommitSaveProfile(PlayerInterface player, KitInput input)
    {
        string trimmed = _nameBuffer.Trim();
        if (trimmed.Length == 0) return;

        player.AdvancedOptions.Profiles.SaveProfile(trimmed, player.AdvancedOptions.NewGameOptions);
        CancelNaming(input);
    }

    /// <summary>
    /// Exits inline profile naming mode and cancels active text editing.
    /// </summary>
    void CancelNaming(KitInput input)
    {
        _naming = false;
        _nameBuffer = "";
        _focusNamePending = false;
        if (input.EditingId == IdNameInput)
            input.CancelEdit();
    }

    #endregion
}
