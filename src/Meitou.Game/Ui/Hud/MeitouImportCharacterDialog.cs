using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Editor;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI Import Character dialog (<c>"file"</c>): unified rust plate with folded parchment title header, current folder bar with up
/// button, live search filter, scrollable dark-iron file and folder list, and Import / Cancel actions.
/// </summary>
internal sealed class MeitouImportCharacterDialog
{
    #region Constants & Fields

    /// <summary>
    /// Logical dimensions and pop-in animation duration of the import dialog.
    /// </summary>
    const float DefaultWidth = 520f, DefaultHeight = 520f, Pad = 12f, HeaderHeight = 36f, BarHeight = 30f, RowHeight = 28f, FooterHeight = 34f,
        OpenDuration = 0.14f;

    /// <summary>
    /// Kit widget IDs for the dialog's controls.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x7F00u), IdUp = KitMotion.Id(0x7F01u), IdSearch = KitMotion.Id(0x7F02u),
        IdSearchClear = KitMotion.Id(0x7F03u), IdScroll = KitMotion.Id(0x7F04u), IdCancel = KitMotion.Id(0x7F05u),
        IdImport = KitMotion.Id(0x7F06u);

    /// <summary>
    /// Pop-in animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Live search query filtering entries in the current folder.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Last folder shown (clears search filter when navigating to a new folder).
    /// </summary>
    string _lastFolder = "";

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Import Character dialog when <c>"file"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        bool isOpen = player.UiVisible && player.FaithfulScreens.IsOpen("file") && player.CharacterEditor.EditorData is not null;
        if (!isOpen)
        {
            _openProgress = 0f;
            _search = "";
            _lastFolder = "";
            return false;
        }

        var files = player.CharacterEditor.Files;
        string installRoot = player.CharacterEditor.EditorData!.Value.InstallRoot;
        if (!string.Equals(_lastFolder, files.ImportFolder, StringComparison.Ordinal))
        {
            _lastFolder = files.ImportFolder;
            _search = "";
        }

        _openProgress = Math.Clamp(_openProgress + canvas.Motion.DeltaTime / OpenDuration, 0f, 1f);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = Math.Clamp(MathF.Min(baseScale, (viewportW - 32f) / DefaultWidth), 0.72f, 1.35f);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = player.FaithfulScreens.IsOpen("message");

        canvas.Renderer.Rect(new UiRect(0f, 0f, viewportW, viewportH), UiTokens.Rgba(8, 6, 5, 0.52f * ease));

        float w = MathF.Min(viewportW - 32f, DefaultWidth * s);
        float h = MathF.Min(viewportH - 48f, DefaultHeight * s);
        float slideY = (1f - ease) * 18f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - h) * 0.48f + slideY), w, h);
        canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        DrawDialogContents(canvas, player, files, installRoot, winR, s);
        canvas.Renderer.PopOpacity();

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Keyboard Navigation

    /// <summary>
    /// Handles keyboard shortcuts while the Import Character dialog is open; returns <see langword="true"/> when consumed.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (player.CharacterEditor.EditorData is not { } data) return false;

        var files = player.CharacterEditor.Files;
        if (input.EditingId == IdSearch)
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
            files.CloseDialog();
            return true;
        }

        if (key == Key.Backspace && files.CanGoUp)
        {
            files.GoUp(data.InstallRoot);
            return true;
        }

        if (key == Key.Enter && files.ImportChoice is { } choice)
        {
            files.ActivateChoice(choice, data.InstallRoot);
            return true;
        }

        if (key is Key.Up or Key.Down)
        {
            MoveSelection(files, key == Key.Down ? 1 : -1);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Steps the selected entry up or down within the currently filtered list.
    /// </summary>
    void MoveSelection(EditorBodyFiles files, int delta)
    {
        var visible = FilterEntries(files.ImportEntries, _search);
        if (visible.Count == 0) return;

        int current = -1;
        for (int i = 0; i < visible.Count; i++)
        {
            if (visible[i].Id == files.ImportChoice)
            {
                current = i;
                break;
            }
        }

        int next = current < 0 ? (delta > 0 ? 0 : visible.Count - 1) : Math.Clamp(current + delta, 0, visible.Count - 1);
        files.ImportChoice = visible[next].Id;
    }

    #endregion

    #region Drawing Helpers

    /// <summary>
    /// Draws the rust plate, folded parchment header, folder bar, search box, file list well, and footer buttons.
    /// </summary>
    void DrawDialogContents(KitCanvas canvas, PlayerInterface player, EditorBodyFiles files, string installRoot, UiRect winR, float s)
    {
        float pad = Pad * s;
        float innerW = winR.Width - pad * 2f;
        float x = winR.X + pad;
        float y = winR.Y + pad;

        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-95f, -45f));

        // Folded parchment header with close button.
        float headH = HeaderHeight * s;
        var headR = new UiRect(x, y, innerW, headH);
        if (DrawHeader(canvas, headR, s))
        {
            files.CloseDialog();
            return;
        }

        y += headH + 10f * s;

        // Current folder path bar + Up button.
        float barH = BarHeight * s;
        DrawFolderBar(canvas, files, installRoot, new UiRect(x, y, innerW, barH), s);
        y += barH + 8f * s;

        // Search filter box.
        var searchR = new UiRect(x, y, innerW, barH);
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, IdSearch, IdSearchClear, searchR, _search, Loc.Tr("Search"), s);
        y += barH + 8f * s;

        // Scrollable file & folder list.
        float footH = FooterHeight * s;
        float listH = MathF.Max(100f * s, winR.Y + winR.Height - pad - footH - 12f * s - y);
        var listR = new UiRect(x, y, innerW, listH);
        DrawEntryList(canvas, player, files, installRoot, listR, s);

        // Footer: Cancel + Import.
        var footR = new UiRect(x, winR.Y + winR.Height - pad - footH, innerW, footH);
        DrawFooter(canvas, files, installRoot, footR, s);
    }

    /// <summary>
    /// Draws the folded parchment title strip and top-right close button; returns <see langword="true"/> if closed.
    /// </summary>
    static bool DrawHeader(KitCanvas canvas, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float titlePx = 14f * s;
        string title = canvas.Renderer.FitText(Loc.Tr("Import character"), MathF.Max(40f, headR.Width - 44f * s), titlePx, 0.6f * s,
            uppercase: true);
        float ty = headR.Y + (headR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        canvas.Renderer.DrawText(title, headR.X + 10f * s, ty, titlePx, canvas.Tokens.Secondary, 0.6f * s);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 6f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        return canvas.ForgedButton(IdClose, closeR, "x", fontSize: 11.5f, uppercase: false);
    }

    /// <summary>
    /// Draws the current folder path inside a dark-iron well with a forged Up button on the right.
    /// </summary>
    static void DrawFolderBar(KitCanvas canvas, EditorBodyFiles files, string installRoot, UiRect barR, float s)
    {
        float gap = 6f * s;
        float upW = barR.Height;
        var pathR = new UiRect(barR.X, barR.Y, MathF.Max(60f, barR.Width - upW - gap), barR.Height);
        var upR = new UiRect(pathR.X + pathR.Width + gap, barR.Y, upW, barR.Height);

        MeitouPanelHelpers.DrawWarmWell(canvas, pathR, 4f);
        float px = 12f * s;
        string fitted = canvas.Renderer.FitText(files.ImportFolder, MathF.Max(20f, pathR.Width - 16f * s), px);
        float ty = pathR.Y + (pathR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(fitted, pathR.X + 8f * s, ty, px, canvas.Tokens.Main);

        if (canvas.ForgedButton(IdUp, upR, "^", disabled: !files.CanGoUp, fontSize: 13f, uppercase: false))
            files.GoUp(installRoot);
    }

    /// <summary>
    /// Draws the scrollable dark-iron well listing folders and body files, handling single-click selection and double-click activation.
    /// </summary>
    void DrawEntryList(KitCanvas canvas, PlayerInterface player, EditorBodyFiles files, string installRoot, UiRect wellR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var visible = FilterEntries(files.ImportEntries, _search);
        float innerPad = 4f * s;
        float rowH = RowHeight * s;
        float contentH = innerPad * 2f + visible.Count * rowH;
        float scroll = canvas.Input.Scroll(IdScroll, wellR, contentH, stepPx: 56f * s, barPadY: 4f * s, barHitW: 14f * s);
        float textAreaW = wellR.Width - innerPad * 2f - (contentH > wellR.Height + 1f ? 10f * s : 0f);

        var clipR = new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f);
        canvas.Renderer.PushClip(clipR);

        if (visible.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("Empty"), wellR, 12f * s, canvas.Tokens.Greyed);
        }
        else
        {
            for (int i = 0; i < visible.Count; i++)
            {
                float ry = wellR.Y + innerPad + i * rowH - scroll;
                if (ry + rowH < wellR.Y || ry > wellR.Y + wellR.Height) continue;

                var item = visible[i];
                var rowR = new UiRect(wellR.X + innerPad, ry, textAreaW, rowH - 1f * s);
                DrawEntryRow(canvas, player, files, installRoot, item, i, rowR, s);
            }
        }

        canvas.Renderer.PopClip();

        if (contentH > wellR.Height + 1f)
            canvas.Scrollbar(IdScroll, wellR, contentH, wellR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws one selectable folder or body-file row inside the entry list.
    /// </summary>
    static void DrawEntryRow(KitCanvas canvas, PlayerInterface player, EditorBodyFiles files, string installRoot, UiListItem item, int index,
        UiRect rowR, float s)
    {
        bool isFolder = EditorBodyFiles.IsFolderEntry(item.Id);
        bool selected = files.ImportChoice == item.Id;
        var (hov, _, click, dblClick, _) = canvas.Input.Interact(KitMotion.Id(0x7F10u, index), rowR, focusable: true, silent: true);

        if (selected)
        {
            canvas.Renderer.Rect(rowR, UiTokens.Rgba(78, 62, 42, 0.72f), 3f * s, canvas.Tokens.BrassLight with { W = 0.80f }, 1f);
        }
        else if (hov)
        {
            canvas.Renderer.Rect(rowR, UiTokens.Rgba(44, 37, 30, 0.80f), 3f * s, canvas.Tokens.BrassLight with { W = 0.40f }, 1f);
        }
        else if ((index & 1) == 1)
        {
            canvas.Renderer.Rect(rowR, UiTokens.Rgba(255, 248, 236, 0.025f), 2f * s);
        }

        float px = 12.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float rightPad = isFolder ? 42f * s : 8f * s;
        string fitted = canvas.Renderer.FitText(item.Caption, MathF.Max(24f, rowR.Width - 12f * s - rightPad), px);
        var textCol = isFolder
            ? (selected || hov ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight)
            : (selected || hov ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        canvas.Renderer.DrawText(fitted, rowR.X + 8f * s, ty, px, textCol);

        if (isFolder)
        {
            var tagR = new UiRect(rowR.X + rowR.Width - 38f * s, rowR.Y, 32f * s, rowR.Height);
            canvas.DrawRightText("DIR", tagR, 9.5f * s, selected ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright);
        }

        if (dblClick)
        {
            files.ImportChoice = item.Id;
            player.InterfaceSounds.Sound("General_Click");
            files.ActivateChoice(item.Id, installRoot);
        }
        else if (click)
        {
            files.ImportChoice = item.Id;
            player.InterfaceSounds.Sound("General_Click");
        }
    }

    /// <summary>
    /// Draws the right-aligned Import and Cancel footer buttons.
    /// </summary>
    static void DrawFooter(KitCanvas canvas, EditorBodyFiles files, string installRoot, UiRect footR, float s)
    {
        float gap = 8f * s;
        float btnW = MathF.Min(126f * s, (footR.Width - gap) * 0.5f);
        var cancelR = new UiRect(footR.X + footR.Width - btnW, footR.Y, btnW, footR.Height);
        var importR = new UiRect(cancelR.X - gap - btnW, footR.Y, btnW, footR.Height);

        bool canImport = files.ImportChoice is not null;
        string importLabel = canImport && EditorBodyFiles.IsFolderEntry(files.ImportChoice!)
            ? Loc.Tr("Open")
            : Loc.Tr("Import");
        if (canvas.PaperButton(IdImport, importR, importLabel, disabled: !canImport, fontSize: 13f) && files.ImportChoice is { } choice)
            files.ActivateChoice(choice, installRoot);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), danger: true, fontSize: 13f))
            files.CloseDialog();
    }

    /// <summary>
    /// Filters <paramref name="entries"/> by <paramref name="query"/> (case-insensitive substring match on caption).
    /// </summary>
    static List<UiListItem> FilterEntries(IReadOnlyList<UiListItem> entries, string query)
    {
        var result = new List<UiListItem>(entries.Count);
        string q = query.Trim();
        for (int i = 0; i < entries.Count; i++)
        {
            if (q.Length == 0 || entries[i].Caption.Contains(q, StringComparison.OrdinalIgnoreCase))
                result.Add(entries[i]);
        }

        return result;
    }

    #endregion
}
