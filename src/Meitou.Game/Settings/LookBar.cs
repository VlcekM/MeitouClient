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
    /// Where the look drop-down is drawn.
    /// </summary>
    UiRect LookDropDown => menu.Canvas.C(266, 102, 164, 26);

    /// <summary>
    /// Where the look list opens: under the drop-down, wider than it, so a preset's name keeps room beside its source and side.
    /// </summary>
    UiRect LookList => menu.Canvas.C(266, 102, 260, 26);

    /// <summary>
    /// Where the quality drop-down is drawn.
    /// </summary>
    UiRect QualityDropDown => menu.Canvas.C(926, 102, 164, 26);

    /// <summary>
    /// Where Save as starts on the expanded preset actions row.
    /// </summary>
    const float ShareLeft = 864, OwnWidth = 64, RevertWidth = 64, Gap = 6;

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
        float barH = showSubRow ? 70 : 38;

        var keep = menu.Viewport;
        var card = menu.Canvas.C(212, 96, 888, barH);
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
        return 96 + barH;
    }

    /// <summary>
    /// Single calm row: <c>Look</c> dropdown + <c>Presets</c> toggle on the left, <c>Quality</c> dropdown on the right.
    /// </summary>
    void DrawMainRow()
    {
        var look = menu.LookPresets.ActiveLook;
        menu.Canvas.Text("Look", menu.Canvas.C(224, 100, 40, 30), 13.5f, SettingsCanvas.LightInk);
        menu.Canvas.DropDown(look.Name, LookDropDown, () => menu.OpenChoice(menu.LookPresets.LookChoice, LookList));
        menu.Canvas.Button("Presets", menu.Canvas.C(436, 102, 74, 26), () => _manageOpen = !_manageOpen, selected: _manageOpen);

        menu.Canvas.Text("Quality", menu.Canvas.C(862, 100, 58, 30), 13.5f, SettingsCanvas.LightInk, "Right VCenter");
        int current = menu.Tiers.CurrentPreset();
        string tierLabel = QualityTiers.PresetNames[Math.Clamp(current, 0, QualityTiers.PresetNames.Length - 1)];
        menu.Canvas.DropDown(tierLabel, QualityDropDown, () => menu.OpenChoice(menu.LookPresets.QualityChoice, QualityDropDown));
    }

    /// <summary>
    /// Optional second row revealed when <c>Presets</c> is toggled open, unsaved look changes exist, or Low holds features off.
    /// </summary>
    void DrawSubRow(int changes, string cut)
    {
        menu.Canvas.Rect(menu.Canvas.C(220, 134, 872, 1), SettingsCanvas.MainInk with { W = 0.08f });
        var look = menu.LookPresets.ActiveLook;
        bool mine = look.Source == "mine";

        if (changes > 0)
        {
            DrawChanges(look, changes, mine);
        }
        else if (cut.Length > 0)
        {
            menu.Canvas.Text(Loc.Tr("Low holds off: {1}.", cut), menu.Canvas.C(224, 137, 560, 26), 11.5f,
                SettingsCanvas.Brass, translate: false);
        }
        else
        {
            string source = look.Source == "built in" ? Loc.Tr("Built in") : mine ? Loc.Tr("Mine") + " " + look.Made : look.Source;
            menu.Canvas.Text(source, menu.Canvas.C(224, 137, 460, 26), 11.5f, SettingsCanvas.MutedInk, translate: false);
        }

        if (mine) DrawOwnButton(look, changes);
        DrawShareButtons(look);
    }

    /// <summary>
    /// The look's changes, counted from the game (plain Faithful) or as unsaved, and Revert, back to the look.
    /// </summary>
    void DrawChanges(LookPresets.LookPreset look, int changes, bool mine)
    {
        bool plain = menu.LookPresets.PlainFaithful;
        string count = plain
            ? changes == 1 ? "1 change from the game" : $"{changes} changes from the game"
            : changes == 1 ? "1 unsaved change" : $"{changes} unsaved changes";
        float revertLeft = (mine ? ShareLeft - OwnWidth : ShareLeft) - Gap - RevertWidth;
        menu.Canvas.Text(count, menu.Canvas.C(224, 137, revertLeft - Gap - 224, 26), 11.5f, SettingsCanvas.Brass);
        menu.Canvas.Button("Revert", menu.Canvas.C(revertLeft, 137, RevertWidth, 24), () =>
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
    void DrawOwnButton(LookPresets.LookPreset look, int changes)
    {
        if (changes > 0)
        {
            menu.Canvas.Button("Save", menu.Canvas.C(ShareLeft - 64, 137, 58, 24), () =>
            {
                if (menu.LookPresets.SaveLook(look.Name) is not null) menu.Notice = $"{look.Name} saved.";
            });
            return;
        }

        string builtIn = LookPresets.BuiltIn(look.Faithful).Name;
        menu.Canvas.Button("Delete", menu.Canvas.C(ShareLeft - 70, 137, 64, 24), () =>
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
    void DrawShareButtons(LookPresets.LookPreset look)
    {
        menu.Canvas.Button("Save as", menu.Canvas.C(ShareLeft, 137, 72, 24), menu.PresetNaming.Begin);
        menu.Canvas.Button("Share", menu.Canvas.C(ShareLeft + 78, 137, 70, 24), () =>
        {
            menu.Player.ClipboardWrite?.Invoke(menu.LookPresets.ShareCode());
            menu.Notice = $"{look.Name}'s code is on the clipboard: paste it on Discord, or in Paste.";
        });
        menu.Canvas.Button("Paste", menu.Canvas.C(ShareLeft + 154, 137, 74, 24), menu.LookPresets.PasteLook);
    }
}
