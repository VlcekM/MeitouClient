using Meitou.Data.Ui;

namespace Meitou.Game.Settings;

/// <summary>
/// Compact visual-style, per-mode Preset and Quality strip above the Graphics tabs, with an optional expandable preset-management row
/// (<c>Revert</c>, <c>Save</c>/<c>Delete</c>, <c>Save as</c>, <c>Share</c>, <c>Paste</c>) when opened or when changes are pending.
/// </summary>
sealed class LookBar(SettingsMenu menu)
{
    #region Layout state

    /// <summary>
    /// Whether the secondary preset-management actions row (<c>Save as</c>, <c>Share</c>, <c>Paste</c>) is expanded.
    /// </summary>
    bool _manageOpen;

    /// <summary>
    /// Top logical Y of the Look bar (directly below the page title strip).
    /// </summary>
    static float BarTop => SettingsMenu.PageContentTop;

    /// <summary>
    /// Whether the Graphics panel is in its narrow docked layout and splits the main controls across two compact rows.
    /// </summary>
    bool Compact => menu.ContentWidth < 680;

    /// <summary>
    /// Gap between adjacent action buttons on the sub-row.
    /// </summary>
    const float Gap = 5;

    /// <summary>
    /// Logical width of the Quality drop-down button.
    /// </summary>
    float QualityDropWidth => Compact ? 124 : 152;

    /// <summary>
    /// Logical width of the Preset drop-down button.
    /// </summary>
    float PresetDropWidth => Compact ? 168 : 156;

    /// <summary>
    /// Measured logical button width for <paramref name="label"/> with comfortable horizontal padding so it never truncates with ellipsis.
    /// </summary>
    float ButtonWidth(string label, float minWidth) =>
        Math.Max(minWidth, MathF.Ceiling(menu.Canvas.TextWidth(Loc.Tr(label), 13)) + 22);

    /// <summary>
    /// Logical width of the Faithful segment button inside the mode toggle.
    /// </summary>
    float FaithfulSegWidth => Math.Max(66, MathF.Ceiling(menu.Canvas.TextWidth(Loc.Tr("Faithful"), 13)) + 16);

    /// <summary>
    /// Logical width of the Meitou segment button inside the mode toggle.
    /// </summary>
    float MeitouSegWidth => Math.Max(64, MathF.Ceiling(menu.Canvas.TextWidth(Loc.Tr("Meitou"), 13)) + 16);

    /// <summary>
    /// Total logical width of the <c>[ Faithful | Meitou ]</c> segmented mode toggle track.
    /// </summary>
    float ModeTrackWidth => FaithfulSegWidth + MeitouSegWidth + 6;

    /// <summary>
    /// Measured logical width of the Preset label beside its drop-down.
    /// </summary>
    float PresetLabelWidth => Math.Max(42, MathF.Ceiling(menu.Canvas.TextWidth(Loc.Tr("Preset"), 13.5f)) + 6);

    /// <summary>
    /// Logical X of the Preset drop-down relative to the content column.
    /// </summary>
    float PresetDropLeft => Compact
        ? SettingsCanvas.CardPadX + PresetLabelWidth + 4
        : SettingsCanvas.CardPadX + ModeTrackWidth + 14 + PresetLabelWidth + 4;

    /// <summary>
    /// Logical Y of the Preset drop-down.
    /// </summary>
    float PresetDropTop => Compact ? BarTop + 31 : BarTop + 5;

    /// <summary>
    /// Where the per-mode Preset drop-down is drawn.
    /// </summary>
    UiRect PresetDropDown => menu.Canvas.C(PresetDropLeft, PresetDropTop, PresetDropWidth, 22);

    /// <summary>
    /// Where the per-mode Preset list opens: under the drop-down, wider than it, so custom and mod preset names have room.
    /// </summary>
    UiRect PresetList => menu.Canvas.C(PresetDropLeft, PresetDropTop, Math.Max(240, PresetDropWidth), 22);

    /// <summary>
    /// Where the Quality drop-down is drawn, right-aligned to the card's inner right edge.
    /// </summary>
    UiRect QualityDropDown => menu.Canvas.C(menu.ContentWidth - SettingsCanvas.CardPadX - QualityDropWidth, BarTop + 5, QualityDropWidth, 22);

    /// <summary>
    /// Logical X of the Save as button relative to the content column.
    /// </summary>
    float ShareLeft => menu.ContentWidth - SettingsCanvas.CardPadX
        - (ButtonWidth("Save as", 70) + ButtonWidth("Share", 58) + ButtonWidth("Paste", 58) + Gap * 2);

    #endregion

    #region Entry points

    /// <summary>
    /// For the screenshot scenes: the active mode's preset drop-down opened.
    /// </summary>
    internal void ShowcaseOpenLooks() => menu.OpenChoice(menu.LookPresets.LookChoice, PresetList);

    /// <summary>
    /// For the screenshot scenes: the naming dialog opened.
    /// </summary>
    internal void ShowcaseNaming() => menu.PresetNaming.Begin();

    /// <summary>
    /// Draws the visual-style, Preset and Quality strip (expanding when Manage is toggled open or changes/Low notes show)
    /// and returns the logical Y coordinate directly below it.
    /// </summary>
    internal float DrawLookBar()
    {
        menu.Tiers.SyncTier();
        int changes = menu.LookPresets.LookChanges().Count;
        string cut = menu.LookPresets.LowCutList();
        bool showSubRow = _manageOpen || changes > 0 || cut.Length > 0;
        float mainH = Compact ? 58 : 32;
        float barH = showSubRow ? mainH + 28 : mainH;

        var keep = menu.Viewport;
        var card = menu.Canvas.C(0, BarTop, menu.ContentWidth, barH);
        menu.Viewport = card;
        menu.Canvas.Rect(card, new(15 / 255f, 12 / 255f, 10 / 255f, 0.58f));
        menu.Canvas.Frame(card, SettingsCanvas.MainInk with { W = 0.12f });

        DrawMainControls();
        if (showSubRow) DrawSubRow(changes, cut, BarTop + mainH);

        menu.Viewport = keep;
        return BarTop + barH;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws <c>[ Faithful | Meitou ]</c>, per-mode <c>Preset</c> dropdown, <c>Manage</c> toggle and <c>Quality</c> dropdown across one row
    /// when centered or two compact rows when docked.
    /// </summary>
    void DrawMainControls()
    {
        float pad = SettingsCanvas.CardPadX;
        float right = menu.ContentWidth - pad;

        DrawModeToggle(pad, BarTop + 4);
        DrawQuality(right, BarTop + 5);

        float presetY = PresetDropTop;
        float labelX = Compact ? pad : pad + ModeTrackWidth + 14;
        var look = menu.LookPresets.ActiveLook;
        menu.Canvas.Text("Preset", menu.Canvas.C(labelX, presetY - 1, PresetLabelWidth, 24), 13.5f, SettingsCanvas.LightInk);
        menu.Canvas.DropDown(LookPresets.ChoiceName(look), PresetDropDown, () => menu.OpenChoice(menu.LookPresets.LookChoice, PresetList));

        float manageW = ButtonWidth("Manage", 68);
        float manageX = PresetDropLeft + PresetDropWidth + 6;
        menu.Canvas.Button("Manage", menu.Canvas.C(manageX, presetY, manageW, 22), () => _manageOpen = !_manageOpen, selected: _manageOpen);
    }

    /// <summary>
    /// Draws the segmented <c>[ Faithful | Meitou ]</c> visual style toggle inside a recessed track.
    /// </summary>
    void DrawModeToggle(float x, float y)
    {
        bool faithful = menu.LookPresets.FaithfulLook;
        var track = menu.Canvas.C(x, y, ModeTrackWidth, 24);
        menu.Canvas.Rect(track, new(0.05f, 0.04f, 0.03f, 0.90f));
        menu.Canvas.Frame(track, SettingsCanvas.MainInk with { W = 0.18f });

        float fw = FaithfulSegWidth;
        float mw = MeitouSegWidth;
        menu.Canvas.Button("Faithful", menu.Canvas.C(x + 2, y + 2, fw, 20), () => menu.LookPresets.SwitchMode(true), selected: faithful);
        menu.Canvas.Button("Meitou", menu.Canvas.C(x + 4 + fw, y + 2, mw, 20), () => menu.LookPresets.SwitchMode(false), selected: !faithful);
    }

    /// <summary>
    /// Draws the right-aligned <c>Quality</c> label and tier drop-down.
    /// </summary>
    void DrawQuality(float right, float y)
    {
        float labelW = Math.Max(52, MathF.Ceiling(menu.Canvas.TextWidth(Loc.Tr("Quality"), 13.5f)) + 6);
        menu.Canvas.Text("Quality", menu.Canvas.C(right - QualityDropWidth - labelW - 6, y - 1, labelW, 24), 13.5f, SettingsCanvas.LightInk,
            "Right VCenter");
        int current = menu.Tiers.CurrentPreset();
        string tierLabel = QualityTiers.PresetNames[Math.Clamp(current, 0, QualityTiers.PresetNames.Length - 1)];
        menu.Canvas.DropDown(tierLabel, QualityDropDown, () => menu.OpenChoice(menu.LookPresets.QualityChoice, QualityDropDown));
    }

    /// <summary>
    /// Optional sub-row revealed when <c>Manage</c> is toggled open, look settings are modified, or the tier holds features off.
    /// </summary>
    void DrawSubRow(int changes, string cut, float dividerY)
    {
        float pad = SettingsCanvas.CardPadX;
        float subY = dividerY + 3;
        menu.Canvas.Rect(menu.Canvas.C(pad, dividerY - 1, menu.ContentWidth - pad * 2, 1), SettingsCanvas.MainInk with { W = 0.08f });
        var look = menu.LookPresets.ActiveLook;
        bool mine = look.Source == "mine";

        if (changes > 0)
        {
            DrawChanges(look, changes, mine, subY);
        }
        else if (cut.Length > 0)
        {
            menu.Canvas.Text(Loc.Tr("{1} holds off Meitou's: {2}.", Loc.Tr(QualityTiers.PresetNames[menu.Tiers.Tier]), cut),
                menu.Canvas.C(pad, subY, Math.Max(80, ShareLeft - pad - Gap), 20), 12.5f, SettingsCanvas.Brass, translate: false);
        }
        else
        {
            string source = look.Source == "built in" ? Loc.Tr("Built in") : mine ? Loc.Tr("Mine") + " " + look.Made : look.Source;
            menu.Canvas.Text(source, menu.Canvas.C(pad, subY, Math.Max(80, ShareLeft - pad - Gap), 20), 12.5f, SettingsCanvas.MutedInk,
                translate: false);
        }

        if (mine) DrawOwnButton(look, changes, subY);
        DrawShareButtons(look, subY);
    }

    /// <summary>
    /// The active preset's modified count and Revert button back to the active preset.
    /// </summary>
    void DrawChanges(LookPresets.LookPreset look, int changes, bool mine, float subY)
    {
        float pad = SettingsCanvas.CardPadX;
        bool plain = menu.LookPresets.PlainFaithful;
        string count = Loc.Tr("{1} modified", changes);
        float ownW = ButtonWidth("Save", 58);
        float revertW = ButtonWidth("Revert", 62);
        float revertLeft = (mine ? ShareLeft - ownW - Gap : ShareLeft) - Gap - revertW;
        menu.Canvas.Text(count, menu.Canvas.C(pad, subY, Math.Max(60, revertLeft - Gap - pad), 20), 12.5f, SettingsCanvas.Brass,
            translate: false);
        menu.Canvas.Button("Revert", menu.Canvas.C(revertLeft, subY, revertW, 20), () =>
        {
            if (plain)
            {
                menu.LookPresets.SetFaithful(true);
                return;
            }

            menu.LookPresets.ApplyLook(look);
            menu.Notice = $"Back to {look.Name}.";
        });
    }

    /// <summary>
    /// A preset of the player's: Save while it has changes, else Delete.
    /// </summary>
    void DrawOwnButton(LookPresets.LookPreset look, int changes, float subY)
    {
        if (changes > 0)
        {
            float saveW = ButtonWidth("Save", 58);
            menu.Canvas.Button("Save", menu.Canvas.C(ShareLeft - saveW - Gap, subY, saveW, 20), () =>
            {
                if (menu.LookPresets.SaveLook(look.Name) is not null) menu.Notice = $"{look.Name} saved.";
            });
            return;
        }

        string builtIn = LookPresets.BuiltIn(look.Faithful).Name;
        float delW = ButtonWidth("Delete", 62);
        menu.Canvas.Button("Delete", menu.Canvas.C(ShareLeft - delW - Gap, subY, delW, 20), () =>
        {
            menu.PendingAction = () =>
            {
                menu.LookPresets.DeleteLook(look);
                return look.Faithful
                    ? Loc.Tr("{1} deleted; the look is Faithful.", look.Name)
                    : Loc.Tr("{1} deleted; the look is Meitou.", look.Name);
            };
            menu.ConfirmTitle = "Delete preset?";
            menu.Confirmation = Loc.Tr("Delete {1}? Its file goes; the look goes back to {2}.", look.Name, Loc.Tr(builtIn));
            menu.Focus = -1;
        });
    }

    /// <summary>
    /// Save as, Share (the code of the look as it is now on the clipboard) and Paste.
    /// </summary>
    void DrawShareButtons(LookPresets.LookPreset look, float subY)
    {
        float saveAsW = ButtonWidth("Save as", 70);
        float shareW = ButtonWidth("Share", 58);
        float pasteW = ButtonWidth("Paste", 58);
        float x = ShareLeft;
        menu.Canvas.Button("Save as", menu.Canvas.C(x, subY, saveAsW, 20), menu.PresetNaming.Begin);
        x += saveAsW + Gap;
        menu.Canvas.Button("Share", menu.Canvas.C(x, subY, shareW, 20), () =>
        {
            menu.Player.ClipboardWrite?.Invoke(menu.LookPresets.ShareCode());
            menu.Notice = $"{look.Name}'s code is on the clipboard: paste it on Discord, or in Paste.";
        });
        x += shareW + Gap;
        menu.Canvas.Button("Paste", menu.Canvas.C(x, subY, pasteW, 20), menu.LookPresets.PasteLook);
    }

    #endregion
}
