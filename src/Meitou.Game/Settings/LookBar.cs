using Meitou.Data.Ui;

namespace Meitou.Game.Settings;

/// <summary>
/// Compact single-row Look &amp; Quality preset strip above the Graphics tabs, with an optional expandable Preset Actions row
/// (<c>Revert</c>, <c>Save</c>/<c>Delete</c>, <c>Save as</c>, <c>Share</c>, <c>Paste</c>) when opened or when changes are pending.
/// </summary>
sealed class LookBar(SettingsMenu menu)
{
    /// <summary>
    /// Whether the secondary preset-management actions row (<c>Save as</c>, <c>Share</c>, <c>Paste</c>) is expanded.
    /// </summary>
    bool _manageOpen;

    /// <summary>
    /// Top logical Y of the Look bar (directly below the page title strip).
    /// </summary>
    static float BarTop => SettingsMenu.PageContentTop;

    /// <summary>
    /// Logical width of the Look drop-down button.
    /// </summary>
    const float LookDropWidth = 156;

    /// <summary>
    /// Logical width of the Quality drop-down button.
    /// </summary>
    const float QualityDropWidth = 152;

    /// <summary>
    /// Where the look drop-down is drawn.
    /// </summary>
    UiRect LookDropDown => menu.Canvas.C(SettingsCanvas.CardPadX + 42, BarTop + 5, LookDropWidth, 22);

    /// <summary>
    /// Where the look list opens: under the drop-down, wider than it, so a preset's name keeps room beside its source and side.
    /// </summary>
    UiRect LookList => menu.Canvas.C(SettingsCanvas.CardPadX + 42, BarTop + 5, 240, 22);

    /// <summary>
    /// Where the quality drop-down is drawn, right-aligned to the card's inner right edge.
    /// </summary>
    UiRect QualityDropDown => menu.Canvas.C(menu.ContentWidth - SettingsCanvas.CardPadX - QualityDropWidth, BarTop + 5, QualityDropWidth, 22);

    /// <summary>
    /// Minimum widths and gap for the expanded preset actions row, laid out right-to-left from the card's inner right edge.
    /// </summary>
    const float Gap = 5;

    /// <summary>
    /// Measured logical button width for <paramref name="label"/> with comfortable horizontal padding so it never truncates with ellipsis.
    /// </summary>
    float ButtonWidth(string label, float minWidth) =>
        Math.Max(minWidth, MathF.Ceiling(menu.Canvas.TextWidth(Loc.Tr(label), 13)) + 24);

    /// <summary>
    /// Logical X of the Save as button relative to the content column.
    /// </summary>
    float ShareLeft => menu.ContentWidth - SettingsCanvas.CardPadX
        - (ButtonWidth("Save as", 72) + ButtonWidth("Share", 62) + ButtonWidth("Paste", 62) + Gap * 2);

    /// <summary>
    /// For the screenshot scenes: the look drop-down opened.
    /// </summary>
    internal void ShowcaseOpenLooks() => menu.OpenChoice(menu.LookPresets.LookChoice, LookList);

    /// <summary>
    /// For the screenshot scenes: the naming dialog opened.
    /// </summary>
    internal void ShowcaseNaming() => menu.PresetNaming.Begin();

    /// <summary>
    /// Draws the compact Look &amp; Quality strip (1 row normally, 2 rows when Preset actions are expanded or changes/Low notes show)
    /// and returns the logical Y coordinate directly below it.
    /// </summary>
    internal float DrawLookBar()
    {
        menu.Tiers.SyncTier();
        int changes = menu.LookPresets.LookChanges().Count;
        string cut = menu.LookPresets.LowCutList();
        bool showSubRow = _manageOpen || changes > 0 || cut.Length > 0;
        float barH = showSubRow ? 60 : 32;

        var keep = menu.Viewport;
        var card = menu.Canvas.C(0, BarTop, menu.ContentWidth, barH);
        menu.Viewport = card;
        menu.Canvas.Rect(card, new(15 / 255f, 12 / 255f, 10 / 255f, 0.58f));
        float line = MathF.Max(1, MathF.Round(menu.Scale));
        var rim = SettingsCanvas.MainInk with { W = 0.12f };
        menu.Canvas.Rect(card with { Height = line }, rim);
        menu.Canvas.Rect(card with { Y = card.Y + card.Height - line, Height = line }, rim);
        menu.Canvas.Rect(card with { Width = line }, rim);
        menu.Canvas.Rect(card with { X = card.X + card.Width - line, Width = line }, rim);

        DrawMainRow();
        if (showSubRow) DrawSubRow(changes, cut);

        menu.Viewport = keep;
        return BarTop + barH;
    }

    /// <summary>
    /// Single calm row: <c>Look</c> dropdown + <c>Presets</c> toggle on the left, <c>Quality</c> dropdown on the right.
    /// </summary>
    void DrawMainRow()
    {
        float pad = SettingsCanvas.CardPadX;
        float right = menu.ContentWidth - pad;
        var look = menu.LookPresets.ActiveLook;
        menu.Canvas.Text("Look", menu.Canvas.C(pad, BarTop + 4, 40, 24), 13.5f, SettingsCanvas.LightInk);
        menu.Canvas.DropDown(look.Name, LookDropDown, () => menu.OpenChoice(menu.LookPresets.LookChoice, LookList));
        float presetsW = ButtonWidth("Presets", 74);
        menu.Canvas.Button("Presets", menu.Canvas.C(pad + 42 + LookDropWidth + 6, BarTop + 5, presetsW, 22), () => _manageOpen = !_manageOpen,
            selected: _manageOpen);

        menu.Canvas.Text("Quality", menu.Canvas.C(right - QualityDropWidth - 62, BarTop + 4, 56, 24), 13.5f, SettingsCanvas.LightInk,
            "Right VCenter");
        int current = menu.Tiers.CurrentPreset();
        string tierLabel = QualityTiers.PresetNames[Math.Clamp(current, 0, QualityTiers.PresetNames.Length - 1)];
        menu.Canvas.DropDown(tierLabel, QualityDropDown, () => menu.OpenChoice(menu.LookPresets.QualityChoice, QualityDropDown));
    }

    /// <summary>
    /// Optional second row revealed when <c>Presets</c> is toggled open, unsaved look changes exist, or Low holds features off.
    /// </summary>
    void DrawSubRow(int changes, string cut)
    {
        float pad = SettingsCanvas.CardPadX;
        float subY = BarTop + 34;
        menu.Canvas.Rect(menu.Canvas.C(pad, BarTop + 31, menu.ContentWidth - pad * 2, 1), SettingsCanvas.MainInk with { W = 0.08f });
        var look = menu.LookPresets.ActiveLook;
        bool mine = look.Source == "mine";

        if (changes > 0)
        {
            DrawChanges(look, changes, mine, subY);
        }
        else if (cut.Length > 0)
        {
            menu.Canvas.Text(Loc.Tr("Low holds off: {1}.", cut), menu.Canvas.C(pad, subY, Math.Max(80, ShareLeft - pad - Gap), 20), 12.5f,
                SettingsCanvas.Brass, translate: false);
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
    /// The look's changes, counted from the game (plain Faithful) or as unsaved, and Revert, back to the look.
    /// </summary>
    void DrawChanges(LookPresets.LookPreset look, int changes, bool mine, float subY)
    {
        float pad = SettingsCanvas.CardPadX;
        bool plain = menu.LookPresets.PlainFaithful;
        string count = plain
            ? changes == 1 ? "1 change from the game" : $"{changes} changes from the game"
            : changes == 1 ? "1 unsaved change" : $"{changes} unsaved changes";
        float ownW = ButtonWidth(changes > 0 ? "Save" : "Delete", 64);
        float revertW = ButtonWidth("Revert", 66);
        float revertLeft = (mine ? ShareLeft - ownW - Gap : ShareLeft) - Gap - revertW;
        menu.Canvas.Text(count, menu.Canvas.C(pad, subY, Math.Max(60, revertLeft - Gap - pad), 20), 12.5f, SettingsCanvas.Brass);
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
            float saveW = ButtonWidth("Save", 64);
            menu.Canvas.Button("Save", menu.Canvas.C(ShareLeft - saveW - Gap, subY, saveW, 20), () =>
            {
                if (menu.LookPresets.SaveLook(look.Name) is not null) menu.Notice = $"{look.Name} saved.";
            });
            return;
        }

        string builtIn = LookPresets.BuiltIn(look.Faithful).Name;
        float delW = ButtonWidth("Delete", 64);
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
        float saveAsW = ButtonWidth("Save as", 72);
        float shareW = ButtonWidth("Share", 62);
        float pasteW = ButtonWidth("Paste", 62);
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
}
