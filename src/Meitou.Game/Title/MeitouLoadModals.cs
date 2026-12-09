using System.Globalization;
using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Sub-modals owned by <see cref="MeitouLoadDialog"/>: typed-number delete confirmation (for saves and playthrough folders),
/// playthrough folder creation, and moving saves into a playthrough folder.
/// </summary>
internal sealed class MeitouLoadModals
{
    #region Types & Fields

    /// <summary>
    /// Which sub-modal is currently showing inside <see cref="MeitouLoadDialog"/>.
    /// </summary>
    enum Kind
    {
        /// <summary>
        /// No sub-modal is open.
        /// </summary>
        None,
        /// <summary>
        /// Deleting one or more saves or a whole playthrough folder; requires typing the confirmation number.
        /// </summary>
        DeleteConfirm,
        /// <summary>
        /// Creating a new playthrough folder inside Meitou's save directory.
        /// </summary>
        NewFolder,
        /// <summary>
        /// Renaming an existing playthrough folder inside Meitou's save directory.
        /// </summary>
        RenameFolder,
        /// <summary>
        /// Moving selected writable saves into a chosen playthrough folder (or root).
        /// </summary>
        MoveSaves,
    }

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8A00u);
    static readonly ulong IdInput = KitMotion.Id(0x8A01u);
    static readonly ulong IdCancel = KitMotion.Id(0x8A02u);
    static readonly ulong IdConfirm = KitMotion.Id(0x8A03u);
    static readonly ulong IdMoveScroll = KitMotion.Id(0x8A04u);

    /// <summary>
    /// Currently active sub-modal kind.
    /// </summary>
    Kind _kind;

    /// <summary>
    /// Current text value of the modal's input box (typed number or new folder name).
    /// </summary>
    string _inputText = "";

    /// <summary>
    /// Whether the modal's input box should auto-focus on its next frame.
    /// </summary>
    bool _focusPending;

    /// <summary>
    /// Inline validation or operation error message shown inside the active modal.
    /// </summary>
    string _error = "";

    /// <summary>
    /// Delete confirmation state: title, body prompt, exact number to type, preview item names, and confirm callback.
    /// </summary>
    string _deleteTitle = "", _deletePrompt = "", _deleteTargetNumber = "";

    /// <summary>
    /// Preview lines of saves or folder contents about to be deleted.
    /// </summary>
    IReadOnlyList<string> _deletePreview = [];

    /// <summary>
    /// Action executed once the user types the matching confirmation number and confirms.
    /// </summary>
    Action? _onDeleteConfirm;

    /// <summary>
    /// Parent relative folder where <see cref="Kind.NewFolder"/> will create the new directory (empty for root).
    /// </summary>
    string _newFolderParent = "";

    /// <summary>
    /// Callback invoked after creating a folder (receives the new relative group path).
    /// </summary>
    Action<string>? _onFolderCreated;

    /// <summary>
    /// Relative path of the playthrough folder being renamed by <see cref="Kind.RenameFolder"/>.
    /// </summary>
    string _renameGroup = "";

    /// <summary>
    /// Original leaf name of the playthrough folder being renamed.
    /// </summary>
    string _renameOldName = "";

    /// <summary>
    /// Callback invoked after renaming a folder (receives the new relative group path).
    /// </summary>
    Action<string>? _onFolderRenamed;

    /// <summary>
    /// Open animation progress (<c>0..1</c>) for smooth fade-and-slide entrance of sub-modals.
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Saves being moved by <see cref="Kind.MoveSaves"/>.
    /// </summary>
    IReadOnlyList<SaveSlot> _moveSlots = [];

    /// <summary>
    /// Available destination folder paths (empty string represents root).
    /// </summary>
    IReadOnlyList<string> _moveTargets = [];

    /// <summary>
    /// Currently chosen destination folder path in <see cref="Kind.MoveSaves"/>.
    /// </summary>
    string _selectedMoveTarget = "";

    /// <summary>
    /// Callback invoked after saves are moved.
    /// </summary>
    Action? _onMoved;

    /// <summary>
    /// Whether any sub-modal is currently open.
    /// </summary>
    public bool IsOpen => _kind != Kind.None;

    #endregion

    #region Opening & Closing

    /// <summary>
    /// Opens the typed-number confirmation modal to delete <paramref name="slots"/>.
    /// </summary>
    public void OpenDeleteSaves(IReadOnlyList<SaveSlot> slots, Action onConfirm)
    {
        if (slots.Count == 0) return;

        _kind = Kind.DeleteConfirm;
        _openProgress = 0f;
        _inputText = "";
        _error = "";
        _focusPending = true;
        _deleteTitle = slots.Count == 1 ? Loc.Tr("Delete save") : Loc.Tr("Delete saves");
        _deleteTargetNumber = slots.Count.ToString(CultureInfo.InvariantCulture);
        _deletePrompt = slots.Count == 1
            ? Loc.Tr("Are you sure you want to permanently delete this save? This cannot be undone.")
            : Loc.Tr("Are you sure you want to permanently delete {1} saves? This cannot be undone.", slots.Count);
        _deletePreview = BuildPreviewNames(slots.Select(s => s.Name).ToList());
        _onDeleteConfirm = onConfirm;
    }

    /// <summary>
    /// Opens the typed-number confirmation modal to delete playthrough folder <paramref name="relativeGroup"/> and its <paramref name="saveCount"/>
    /// saves inside.
    /// </summary>
    public void OpenDeleteFolder(string relativeGroup, int saveCount, Action onConfirm)
    {
        _kind = Kind.DeleteConfirm;
        _openProgress = 0f;
        _inputText = "";
        _error = "";
        _focusPending = true;
        _deleteTitle = Loc.Tr("Delete folder");
        _deleteTargetNumber = saveCount.ToString(CultureInfo.InvariantCulture);
        string leaf = relativeGroup.Contains('/') ? relativeGroup[(relativeGroup.LastIndexOf('/') + 1)..] : relativeGroup;
        _deletePrompt = saveCount > 0
            ? Loc.Tr("Are you sure you want to permanently delete folder '{1}' and all {2} save(s) inside it? This cannot be undone.",
                leaf, saveCount)
            : Loc.Tr("Are you sure you want to permanently delete empty folder '{1}'?", leaf);
        _deletePreview = [relativeGroup];
        _onDeleteConfirm = onConfirm;
    }

    /// <summary>
    /// Opens the Create Playthrough Folder modal under <paramref name="parentGroup"/> (empty for root).
    /// </summary>
    public void OpenNewFolder(string parentGroup, Action<string> onCreated)
    {
        _kind = Kind.NewFolder;
        _openProgress = 0f;
        _inputText = "";
        _error = "";
        _focusPending = true;
        _newFolderParent = parentGroup;
        _onFolderCreated = onCreated;
    }

    /// <summary>
    /// Opens the Rename Playthrough Folder modal for <paramref name="relativeGroup"/> pre-filled with <paramref name="currentName"/>.
    /// </summary>
    public void OpenRenameFolder(string relativeGroup, string currentName, Action<string> onRenamed)
    {
        _kind = Kind.RenameFolder;
        _openProgress = 0f;
        _inputText = currentName;
        _error = "";
        _focusPending = true;
        _renameGroup = relativeGroup;
        _renameOldName = currentName;
        _onFolderRenamed = onRenamed;
    }

    /// <summary>
    /// Opens the Move Saves to Folder modal for <paramref name="slots"/> with destinations <paramref name="groups"/>.
    /// </summary>
    public void OpenMoveSaves(IReadOnlyList<SaveSlot> slots, IReadOnlyList<string> groups, string currentGroup, Action onMoved)
    {
        if (slots.Count == 0) return;

        _kind = Kind.MoveSaves;
        _openProgress = 0f;
        _error = "";
        _moveSlots = slots;
        _moveTargets = ["", .. groups];
        _selectedMoveTarget = _moveTargets.FirstOrDefault(g => !string.Equals(g, currentGroup, StringComparison.OrdinalIgnoreCase)) ?? "";
        _onMoved = onMoved;
    }

    /// <summary>
    /// Closes any open sub-modal and clears inline focus if it belonged to this modal.
    /// </summary>
    public void Close(KitInput? input = null)
    {
        if (input is not null && input.EditingId == IdInput) input.CancelEdit();
        _kind = Kind.None;
        _inputText = "";
        _error = "";
        _focusPending = false;
        _onDeleteConfirm = null;
        _onFolderCreated = null;
        _onFolderRenamed = null;
        _onMoved = null;
        _openProgress = 0f;
    }

    #endregion

    #region Keyboard Input

    /// <summary>
    /// Handles keyboard input while a sub-modal is open; always returns <see langword="true"/> when open to prevent leaking keys to the parent.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (!IsOpen) return false;

        if (key == Key.Escape)
        {
            Close(input);
            return true;
        }

        if (key == Key.Enter)
        {
            if (_kind == Kind.DeleteConfirm)
            {
                string typed = (input.EditingId == IdInput ? input.EditBuffer : _inputText).Trim();
                if (string.Equals(typed, _deleteTargetNumber, StringComparison.Ordinal))
                {
                    var act = _onDeleteConfirm;
                    Close(input);
                    act?.Invoke();
                }

                return true;
            }

            if (_kind == Kind.NewFolder)
            {
                TryCreateFolder(player, input);
                return true;
            }

            if (_kind == Kind.RenameFolder)
            {
                TryRenameFolder(player, input);
                return true;
            }

            if (_kind == Kind.MoveSaves)
            {
                ExecuteMove(player, input);
                return true;
            }
        }

        return false;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the active sub-modal centered over the viewport.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float scale)
    {
        if (!IsOpen) return;

        float prevScale = canvas.Scale;
        canvas.Scale = scale;
        _openProgress = Math.Clamp(_openProgress + canvas.Motion.DeltaTime / 0.16f, 0f, 1f);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.54f * ease);

        canvas.Renderer.PushOffset(new Vector2(0f, (1f - ease) * 16f * scale));
        canvas.Renderer.PushOpacity(ease);
        if (_kind == Kind.DeleteConfirm) DrawDeleteConfirm(canvas, viewportW, viewportH, scale);
        else if (_kind == Kind.NewFolder) DrawNewFolder(canvas, player, viewportW, viewportH, scale);
        else if (_kind == Kind.RenameFolder) DrawRenameFolder(canvas, player, viewportW, viewportH, scale);
        else if (_kind == Kind.MoveSaves) DrawMoveSaves(canvas, player, viewportW, viewportH, scale);
        canvas.Renderer.PopOpacity();
        canvas.Renderer.PopOffset();

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws the typed-number delete confirmation modal.
    /// </summary>
    void DrawDeleteConfirm(KitCanvas canvas, float viewportW, float viewportH, float s)
    {
        var t = canvas.Tokens;
        float w = 480f * s;
        float h = (_deletePreview.Count > 0 ? 304f : 254f) * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - h) * 0.5f), w, h);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, t.RadiusCard, dropShadow: true);
        canvas.Renderer.Rect(winR, Vector4.Zero, t.RadiusCard * s, t.BadBright with { W = 0.48f }, 1.2f * s);

        float pad = 16f * s;
        float headH = 42f * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(34, 12, 10, 0.55f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 15f * s;
        canvas.Renderer.DrawText(_deleteTitle, winR.X + pad, winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f,
            titlePx, t.BadBright, 0.8f * s, uppercase: true);

        var closeR = new UiRect(winR.X + winR.Width - pad - 24f * s, winR.Y + (headH - 24f * s) * 0.5f, 24f * s, 24f * s);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s))
        {
            Close(canvas.Input);
            return;
        }

        float curY = winR.Y + headH + 12f * s;
        float bodyPx = 12.5f * s;
        var promptLines = canvas.Renderer.WrapText(_deletePrompt, winR.Width - pad * 2f, bodyPx);
        float step = canvas.Renderer.LineHeight(bodyPx) + 2f * s;
        for (int i = 0; i < promptLines.Count; i++)
        {
            canvas.Renderer.DrawText(promptLines[i], winR.X + pad, curY, bodyPx, t.PaperLight);
            curY += step;
        }

        if (_deletePreview.Count > 0)
        {
            curY += 6f * s;
            float boxH = MathF.Min(72f * s, (_deletePreview.Count * 16f + 12f) * s);
            var listR = new UiRect(winR.X + pad, curY, winR.Width - pad * 2f, boxH);
            canvas.Well(listR, 4f);
            float linePx = 11.5f * s;
            for (int i = 0; i < _deletePreview.Count; i++)
            {
                string item = canvas.Renderer.FitText(_deletePreview[i], listR.Width - 16f * s, linePx);
                canvas.Renderer.DrawText(item, listR.X + 8f * s, listR.Y + 6f * s + i * 16f * s, linePx, t.Main);
            }

            curY += boxH + 10f * s;
        }
        else
        {
            curY += 10f * s;
        }

        string confirmHint = Loc.Tr("Type {1} below to confirm:", _deleteTargetNumber);
        canvas.Renderer.DrawText(confirmHint, winR.X + pad, curY, 12f * s, t.BrassLight);
        curY += canvas.Renderer.LineHeight(12f * s) + 6f * s;

        var inputR = new UiRect(winR.X + pad, curY, winR.Width - pad * 2f, 32f * s);
        if (_focusPending)
        {
            canvas.Input.BeginEdit(IdInput, _inputText, inputR);
            _focusPending = false;
        }

        _inputText = MeitouDialogWidgets.DrawTextInput(canvas, IdInput, inputR, _inputText, _deleteTargetNumber, s, 13.5f);
        bool matches = string.Equals(_inputText.Trim(), _deleteTargetNumber, StringComparison.Ordinal);

        float footH = 48f * s;
        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 32f * s;
        float btnY = footY + (footH - btnH) * 0.5f;
        var delR = new UiRect(winR.X + winR.Width - pad - 134f * s, btnY, 134f * s, btnH);
        var cancelR = new UiRect(delR.X - 10f * s - 102f * s, btnY, 102f * s, btnH);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f))
        {
            Close(canvas.Input);
            return;
        }

        if (canvas.ForgedButton(IdConfirm, delR, Loc.Tr("Delete"), danger: true, disabled: !matches, fontSize: 12.5f))
        {
            var act = _onDeleteConfirm;
            Close(canvas.Input);
            act?.Invoke();
        }
    }

    /// <summary>
    /// Draws the Create Playthrough Folder modal.
    /// </summary>
    void DrawNewFolder(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s)
    {
        var t = canvas.Tokens;
        float w = 440f * s;
        float h = 216f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - h) * 0.5f), w, h);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, t.RadiusCard, dropShadow: true);

        float pad = 16f * s;
        float headH = 42f * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.58f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 15f * s;
        canvas.Renderer.DrawText(Loc.Tr("New save folder"), winR.X + pad, winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f,
            titlePx, t.PaperLight, 0.8f * s, uppercase: true);

        var closeR = new UiRect(winR.X + winR.Width - pad - 24f * s, winR.Y + (headH - 24f * s) * 0.5f, 24f * s, 24f * s);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s))
        {
            Close(canvas.Input);
            return;
        }

        float curY = winR.Y + headH + 14f * s;
        string prompt = _newFolderParent.Length > 0
            ? Loc.Tr("Create subfolder inside '{1}':", _newFolderParent)
            : Loc.Tr("Create playthrough folder in save directory:");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(prompt, winR.Width - pad * 2f, 12f * s), winR.X + pad, curY, 12f * s, t.Main);
        curY += canvas.Renderer.LineHeight(12f * s) + 8f * s;

        var inputR = new UiRect(winR.X + pad, curY, winR.Width - pad * 2f, 32f * s);
        if (_focusPending)
        {
            canvas.Input.BeginEdit(IdInput, _inputText, inputR);
            _focusPending = false;
        }

        string next = MeitouDialogWidgets.DrawTextInput(canvas, IdInput, inputR, _inputText, Loc.Tr("Playthrough name..."), s, 13f);
        if (next != _inputText)
        {
            _inputText = next;
            _error = "";
        }

        if (_error.Length > 0)
            canvas.Renderer.DrawText(canvas.Renderer.FitText(_error, winR.Width - pad * 2f, 11f * s),
                winR.X + pad, inputR.Y + inputR.Height + 6f * s, 11f * s, t.BadBright);

        float footH = 48f * s;
        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 32f * s;
        float btnY = footY + (footH - btnH) * 0.5f;
        var createR = new UiRect(winR.X + winR.Width - pad - 132f * s, btnY, 132f * s, btnH);
        var cancelR = new UiRect(createR.X - 10f * s - 102f * s, btnY, 102f * s, btnH);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f))
        {
            Close(canvas.Input);
            return;
        }

        if (canvas.PaperButton(IdConfirm, createR, Loc.Tr("Create"), disabled: string.IsNullOrWhiteSpace(_inputText), fontSize: 12.5f))
            TryCreateFolder(player, canvas.Input);
    }

    /// <summary>
    /// Draws the Rename Playthrough Folder modal.
    /// </summary>
    void DrawRenameFolder(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s)
    {
        var t = canvas.Tokens;
        float w = 440f * s;
        float h = 216f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - h) * 0.5f), w, h);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, t.RadiusCard, dropShadow: true);

        float pad = 16f * s;
        float headH = 42f * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.58f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 15f * s;
        canvas.Renderer.DrawText(Loc.Tr("Rename folder"), winR.X + pad, winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f,
            titlePx, t.PaperLight, 0.8f * s, uppercase: true);

        var closeR = new UiRect(winR.X + winR.Width - pad - 24f * s, winR.Y + (headH - 24f * s) * 0.5f, 24f * s, 24f * s);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s))
        {
            Close(canvas.Input);
            return;
        }

        float curY = winR.Y + headH + 14f * s;
        string prompt = Loc.Tr("Rename playthrough folder '{1}':", _renameOldName);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(prompt, winR.Width - pad * 2f, 12f * s), winR.X + pad, curY, 12f * s, t.Main);
        curY += canvas.Renderer.LineHeight(12f * s) + 8f * s;

        var inputR = new UiRect(winR.X + pad, curY, winR.Width - pad * 2f, 32f * s);
        if (_focusPending)
        {
            canvas.Input.BeginEdit(IdInput, _inputText, inputR);
            _focusPending = false;
        }

        string next = MeitouDialogWidgets.DrawTextInput(canvas, IdInput, inputR, _inputText, Loc.Tr("Playthrough name..."), s, 13f);
        if (next != _inputText)
        {
            _inputText = next;
            _error = "";
        }

        if (_error.Length > 0)
            canvas.Renderer.DrawText(canvas.Renderer.FitText(_error, winR.Width - pad * 2f, 11f * s),
                winR.X + pad, inputR.Y + inputR.Height + 6f * s, 11f * s, t.BadBright);

        float footH = 48f * s;
        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 32f * s;
        float btnY = footY + (footH - btnH) * 0.5f;
        var renameR = new UiRect(winR.X + winR.Width - pad - 132f * s, btnY, 132f * s, btnH);
        var cancelR = new UiRect(renameR.X - 10f * s - 102f * s, btnY, 102f * s, btnH);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f))
        {
            Close(canvas.Input);
            return;
        }

        if (canvas.PaperButton(IdConfirm, renameR, Loc.Tr("Rename"), disabled: string.IsNullOrWhiteSpace(_inputText), fontSize: 12.5f))
            TryRenameFolder(player, canvas.Input);
    }

    /// <summary>
    /// Draws the Move Saves to Folder picker modal.
    /// </summary>
    void DrawMoveSaves(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float s)
    {
        var t = canvas.Tokens;
        float w = 460f * s;
        float h = 360f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - h) * 0.5f), w, h);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, t.RadiusCard, dropShadow: true);

        float pad = 16f * s;
        float headH = 42f * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.58f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 15f * s;
        canvas.Renderer.DrawText(Loc.Tr("Move saves to folder"), winR.X + pad, winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f,
            titlePx, t.PaperLight, 0.8f * s, uppercase: true);

        var closeR = new UiRect(winR.X + winR.Width - pad - 24f * s, winR.Y + (headH - 24f * s) * 0.5f, 24f * s, 24f * s);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s))
        {
            Close(canvas.Input);
            return;
        }

        float curY = winR.Y + headH + 10f * s;
        string sub = _moveSlots.Count == 1
            ? Loc.Tr("Choose a destination folder for '{1}':", _moveSlots[0].Name)
            : Loc.Tr("Choose a destination folder for {1} selected saves:", _moveSlots.Count);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sub, winR.Width - pad * 2f, 12f * s), winR.X + pad, curY, 12f * s, t.Main);
        curY += canvas.Renderer.LineHeight(12f * s) + 8f * s;

        float footH = 48f * s;
        float errH = _error.Length > 0 ? 20f * s : 0f;
        var listR = new UiRect(winR.X + pad, curY, winR.Width - pad * 2f, MathF.Max(60f * s, winR.Y + winR.Height - footH - 10f * s - errH - curY));
        canvas.Well(listR, 5f);

        float rowH = 34f * s;
        float rowGap = 3f * s;
        float padIn = 6f * s;
        float contentH = padIn * 2f + _moveTargets.Count * (rowH + rowGap) - rowGap;
        float scroll = canvas.Input.Scroll(IdMoveScroll, listR, contentH, 36f * s, barPadY: 4f * s, barHitW: 14f * s);
        float innerW = listR.Width - padIn * 2f - (contentH > listR.Height + 1f ? 8f * s : 0f);

        canvas.Renderer.PushClip(listR);
        for (int i = 0; i < _moveTargets.Count; i++)
        {
            string target = _moveTargets[i];
            float ry = listR.Y + padIn + i * (rowH + rowGap) - scroll;
            if (ry + rowH < listR.Y || ry > listR.Y + listR.Height) continue;

            var rowR = new UiRect(listR.X + padIn, ry, innerW, rowH);
            bool selected = string.Equals(target, _selectedMoveTarget, StringComparison.OrdinalIgnoreCase);
            ulong rowId = KitMotion.Id(0x8A40u, i);
            var (hov, _, clicked, dbl, _) = canvas.Input.Interact(rowId, rowR, null, focusable: true);

            var fill = selected ? UiTokens.Rgba(64, 50, 38, 0.85f) : (hov ? UiTokens.Rgba(42, 34, 28, 0.65f) : UiTokens.Rgba(18, 14, 12, 0.45f));
            var rim = selected ? t.BrassLight with { W = 0.65f } : t.PlateRimSoft;
            canvas.Renderer.Rect(rowR, fill, 4f * s, rim, 1f * s);

            var iconR = new UiRect(rowR.X + 9f * s, rowR.Y + (rowR.Height - 15f * s) * 0.5f, 18f * s, 15f * s);
            MeitouDialogWidgets.DrawFolderGlyph(canvas, iconR, s, selected || hov);

            string label = target.Length == 0 ? Loc.Tr("Main save folder (Root)") : target;
            float lblPx = 12.5f * s;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(label, rowR.Width - 42f * s, lblPx),
                iconR.X + iconR.Width + 9f * s, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(lblPx)) * 0.5f,
                lblPx, selected ? t.PaperLight : t.Main);

            if (clicked) _selectedMoveTarget = target;
            if (dbl)
            {
                _selectedMoveTarget = target;
                ExecuteMove(player, canvas.Input);
                canvas.Renderer.PopClip();
                return;
            }
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdMoveScroll, listR, contentH);

        if (_error.Length > 0)
            canvas.Renderer.DrawText(canvas.Renderer.FitText(_error, winR.Width - pad * 2f, 11f * s),
                winR.X + pad, listR.Y + listR.Height + 4f * s, 11f * s, t.BadBright);

        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 32f * s;
        float btnY = footY + (footH - btnH) * 0.5f;
        var moveR = new UiRect(winR.X + winR.Width - pad - 132f * s, btnY, 132f * s, btnH);
        var cancelR = new UiRect(moveR.X - 10f * s - 102f * s, btnY, 102f * s, btnH);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f))
        {
            Close(canvas.Input);
            return;
        }

        if (canvas.PaperButton(IdConfirm, moveR, Loc.Tr("Move"), fontSize: 12.5f))
            ExecuteMove(player, canvas.Input);
    }

    #endregion

    #region Actions & Helpers

    /// <summary>
    /// Validates and creates the requested playthrough folder on disk.
    /// </summary>
    void TryCreateFolder(PlayerInterface player, KitInput input)
    {
        string raw = (input.EditingId == IdInput ? input.EditBuffer : _inputText).Trim();
        try
        {
            SaveCatalog.ValidateName(raw);
        }
        catch (ArgumentException ex)
        {
            _error = ex.Message;
            return;
        }

        string relative = _newFolderParent.Length > 0 ? _newFolderParent + "/" + raw : raw;
        if (player.Frontend.CreateSaveFolder?.Invoke(relative) is { } err)
        {
            _error = err;
            return;
        }

        var cb = _onFolderCreated;
        Close(input);
        cb?.Invoke(relative);
    }

    /// <summary>
    /// Validates and renames the targeted playthrough folder on disk.
    /// </summary>
    void TryRenameFolder(PlayerInterface player, KitInput input)
    {
        string raw = (input.EditingId == IdInput ? input.EditBuffer : _inputText).Trim();
        try
        {
            SaveCatalog.ValidateName(raw);
        }
        catch (ArgumentException ex)
        {
            _error = ex.Message;
            return;
        }

        if (player.Frontend.RenameSaveFolder?.Invoke(_renameGroup, raw) is { } err)
        {
            _error = err;
            return;
        }

        int slash = _renameGroup.LastIndexOf('/');
        string renamedPath = slash > 0 ? _renameGroup[..slash] + "/" + raw : raw;
        var cb = _onFolderRenamed;
        Close(input);
        cb?.Invoke(renamedPath);
    }

    /// <summary>
    /// Moves all selected writable saves into <see cref="_selectedMoveTarget"/>.
    /// </summary>
    void ExecuteMove(PlayerInterface player, KitInput input)
    {
        if (player.Frontend.MoveSaveToFolder is not { } mover)
        {
            Close(input);
            return;
        }

        string? firstError = null;
        foreach (var slot in _moveSlots)
        {
            if (mover(slot.Folder, _selectedMoveTarget) is { } err && firstError is null)
                firstError = err;
        }

        if (firstError is not null) player.Notice(firstError, true);

        var cb = _onMoved;
        Close(input);
        cb?.Invoke();
    }

    /// <summary>
    /// Formats up to 4 item names for the delete confirmation preview box, summarizing any remaining count.
    /// </summary>
    static IReadOnlyList<string> BuildPreviewNames(List<string> names)
    {
        if (names.Count <= 4) return names;

        var list = names.Take(3).ToList();
        list.Add(Loc.Tr("... and {1} more", names.Count - 3));
        return list;
    }

    #endregion
}
