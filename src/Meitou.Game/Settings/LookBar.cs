using Meitou.Data.Ui;

namespace Meitou.Game.Settings;

/// <summary>
/// The Look and Quality rows above the Graphics tabs; Save as opens the <see cref="PresetNamingDialog"/>.
/// </summary>
sealed class LookBar(SettingsMenu menu)
{
    /// <summary>
    /// Where the look drop-down is drawn.
    /// </summary>
    UiRect LookDropDown => menu.Canvas.R(474, 99, 150, 28);

    /// <summary>
    /// Where the look list opens: under the drop-down, wider than it, so a preset's name keeps room beside its source and side.
    /// </summary>
    UiRect LookList => menu.Canvas.R(474, 99, 260, 28);

    /// <summary>
    /// Where the row's notes start, where Save as starts, the width of a preset's own Save or Delete and of Revert, and the gap between them.
    /// </summary>
    const float NoteLeft = 632, ShareLeft = 864, OwnWidth = 64, RevertWidth = 64, Gap = 6;

    /// <summary>
    /// For the screenshot scenes: the look drop-down opened.
    /// </summary>
    internal void ShowcaseOpenLooks() => menu.OpenChoice(menu.LookPresets.LookChoice, LookList);

    /// <summary>
    /// For the screenshot scenes: the naming dialog opened.
    /// </summary>
    internal void ShowcaseNaming() => menu.PresetNaming.Begin();

    /// <summary>
    /// The Look and Quality rows above the Graphics tabs.
    /// </summary>
    internal void DrawLookBar()
    {
        var keep = menu.Viewport;
        var card = menu.Canvas.R(212, 96, 888, 72);
        menu.Viewport = card;
        menu.Canvas.Rect(card, new(15 / 255f, 12 / 255f, 10 / 255f, 0.65f));
        float line = MathF.Max(1, MathF.Round(menu.Scale));
        var rim = SettingsCanvas.MainInk with { W = 0.15f };
        menu.Canvas.Rect(card with { Height = line }, rim);
        menu.Canvas.Rect(card with { Y = card.Y + card.Height - line, Height = line }, rim);
        menu.Canvas.Rect(card with { Width = line }, rim);
        menu.Canvas.Rect(card with { X = card.X + card.Width - line, Width = line }, rim);

        menu.Tiers.SyncTier();
        DrawLookRow();
        DrawQualityRow();
        menu.Viewport = keep;
    }

    /// <summary>
    /// The Look row: Faithful | Meitou, then the active look's drop-down (every look, either side's), its changes, and its save, delete, share and
    /// paste buttons.
    /// </summary>
    void DrawLookRow()
    {
        bool faithful = menu.LookPresets.FaithfulLook;
        menu.Canvas.Text("Look", menu.Canvas.R(224, 98, 58, 30), 14, SettingsCanvas.LightInk);
        menu.Canvas.Segmented(menu.Canvas.R(286, 101, 172, 24), faithful ? 0 : 1, i => menu.LookPresets.SetFaithful(i == 0));
        DrawNamedLook();
    }

    /// <summary>
    /// The active look's drop-down and beside it its unsaved changes with Revert, or where the look comes from. Revert sits left of the
    /// player's own preset's Save, each with its own place: a changed preset of the player's shows both.
    /// </summary>
    void DrawNamedLook()
    {
        // Save as, Share and Paste keep the row's right end; a preset of the player's has Save or Delete before them.
        var look = menu.LookPresets.ActiveLook;
        menu.Canvas.DropDown(look.Name, LookDropDown, () => menu.OpenChoice(menu.LookPresets.LookChoice, LookList));
        int changes = menu.LookPresets.LookChanges().Count;
        bool mine = look.Source == "mine";
        if (changes > 0)
        {
            DrawChanges(look, changes, mine);
        }
        else
        {
            string source = look.Source == "built in" ? Loc.Tr("Built in") : mine ? Loc.Tr("Mine") + " " + look.Made : look.Source;
            menu.Canvas.Text(source, menu.Canvas.R(NoteLeft, 98, ShareLeft - OwnWidth - Gap - Gap - NoteLeft, 30), 12, SettingsCanvas.MutedInk,
                translate: false);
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
        menu.Canvas.Text(count, menu.Canvas.R(NoteLeft, 98, revertLeft - Gap - NoteLeft, 30), 12, SettingsCanvas.Brass);
        menu.Canvas.Button("Revert", menu.Canvas.R(revertLeft, 100, RevertWidth, 26), () =>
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
    /// A preset of the player's: Save while it has changes, else Delete (asked first; the look goes back to its side's built-in one).
    /// </summary>
    void DrawOwnButton(LookPresets.LookPreset look, int changes)
    {
        if (changes > 0)
        {
            menu.Canvas.Button("Save", menu.Canvas.R(ShareLeft - 64, 100, 58, 26), () =>
            {
                if (menu.LookPresets.SaveLook(look.Name) is not null) menu.Notice = $"{look.Name} saved.";
            });
            return;
        }

        string builtIn = LookPresets.BuiltIn(look.Faithful).Name;
        menu.Canvas.Button("Delete", menu.Canvas.R(ShareLeft - 70, 100, 64, 26), () =>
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
        menu.Canvas.Button("Save as", menu.Canvas.R(ShareLeft, 100, 72, 26), menu.PresetNaming.Begin);
        menu.Canvas.Button("Share", menu.Canvas.R(ShareLeft + 78, 100, 70, 26), () =>
        {
            menu.Player.ClipboardWrite?.Invoke(menu.LookPresets.ShareCode());
            menu.Notice = $"{look.Name}'s code is on the clipboard: paste it on Discord, or in Paste.";
        });
        menu.Canvas.Button("Paste", menu.Canvas.R(ShareLeft + 154, 100, 74, 26), menu.LookPresets.PasteLook);
    }

    /// <summary>
    /// The Quality tier pill buttons (<c>Low</c>.. <c>Extreme</c>) and, beside them, what Low holds off or the active tier label.
    /// </summary>
    void DrawQualityRow()
    {
        menu.Canvas.Text("Quality", menu.Canvas.R(224, 134, 58, 30), 14, SettingsCanvas.LightInk);
        int current = menu.Tiers.CurrentPreset();
        float x = 286;
        const float gap = 5, pillW = 76, pillH = 26;
        for (int i = 0; i < 5; i++)
        {
            int tier = i;
            menu.Canvas.Button(QualityTiers.PresetNames[i], menu.Canvas.R(x + i * (pillW + gap), 136, pillW, pillH),
                () => menu.LookPresets.QualityChoice.Choose(tier), selected: current == i);
        }

        string cut = menu.LookPresets.LowCutList();
        if (cut.Length > 0)
        {
            menu.Canvas.Text(Loc.Tr("Low holds off: {1}.", cut), menu.Canvas.R(696, 134, 404, 30), 11.5f,
                SettingsCanvas.Brass, "Right VCenter", translate: false);
        }
        else if (current >= 5)
        {
            menu.Canvas.Text(QualityTiers.PresetNames[5], menu.Canvas.R(696, 134, 404, 30), 11.5f,
                SettingsCanvas.MutedInk, "Right VCenter");
        }
    }
}
