using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Reworked native Meitou UI Load, Import &amp; Save Game dialog rendered on <see cref="KitCanvas"/> when <c>"load"</c>, <c>"import"</c>, or
/// <c>"save"</c> is open in <see cref="UiMode.Meitou"/>.
/// Provides a larger multi-column sortable save browser (Name, Faction, Funds, Squad, Location, Date), real playthrough folder management,
/// multi-save selection with typed-number delete confirmation, a right-side screenshot preview card for Meitou saves, a remembered
/// Hide Kenshi saves filter, merged Import Game options (<see cref="MeitouImportModal"/>), and direct saving into playthrough folders.
/// </summary>
internal sealed class MeitouLoadDialog : IDisposable
{
    #region Types & Constants

    /// <summary>
    /// Cached metadata for one save slot, read asynchronously off the UI thread.
    /// </summary>
    sealed record CachedMeta(SaveSlotInfo? Info, string? Error, bool HasScreenshot);

    /// <summary>
    /// Sortable columns of the save table.
    /// </summary>
    enum SortColumn
    {
        /// <summary>
        /// Save slot name.
        /// </summary>
        Name,
        /// <summary>
        /// Player faction name.
        /// </summary>
        Faction,
        /// <summary>
        /// Player Cats / funds.
        /// </summary>
        Funds,
        /// <summary>
        /// Player squad member count.
        /// </summary>
        Squad,
        /// <summary>
        /// In-game day number.
        /// </summary>
        Days,
        /// <summary>
        /// Saved area / location name.
        /// </summary>
        Location,
        /// <summary>
        /// Last modified timestamp.
        /// </summary>
        Date,
    }

    /// <summary>
    /// Direct child playthrough folder displayed in the current directory view.
    /// </summary>
    readonly record struct FolderEntry(string RelativePath, string DisplayName, int SaveCount, int? MaxDay, DateTime? LatestUtc);

    /// <summary>
    /// Logical dialog dimensions (16:9 matching <see cref="SettingsMenu"/>: 1600x900 on 1080p and the same proportion on smaller/larger screens).
    /// </summary>
    const float LogicalWidth = 1440f, LogicalHeight = 810f;

    /// <summary>
    /// Compact layout metrics in logical pixels.
    /// </summary>
    const float HeaderHeight = 42f, Pad = 12f, PreviewWidth = 340f, ColumnGap = 12f, ToolbarHeight = 28f, TableHeaderHeight = 24f;

    /// <summary>
    /// Open/close and folder navigation animation timings and slide distances.
    /// </summary>
    const float OpenDuration = 0.22f, CloseDuration = 0.13f, OpenSlidePx = 28f, FolderDuration = 0.18f, FolderSlidePx = 24f;

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8400u);
    static readonly ulong IdSearch = KitMotion.Id(0x8401u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x8402u);
    static readonly ulong IdHideKenshi = KitMotion.Id(0x8403u);
    static readonly ulong IdNewFolder = KitMotion.Id(0x8404u);
    static readonly ulong IdUpFolder = KitMotion.Id(0x8405u);
    static readonly ulong IdDeleteCurrentFolder = KitMotion.Id(0x8406u);
    static readonly ulong IdClearChecked = KitMotion.Id(0x8407u);
    static readonly ulong IdMoveChecked = KitMotion.Id(0x8408u);
    static readonly ulong IdDeleteChecked = KitMotion.Id(0x8409u);
    static readonly ulong IdSelectAll = KitMotion.Id(0x840Au);
    static readonly ulong IdTableScroll = KitMotion.Id(0x840Bu);
    static readonly ulong IdResetSquads = KitMotion.Id(0x840Cu);
    static readonly ulong IdLoadButton = KitMotion.Id(0x840Du);
    static readonly ulong IdImportButton = KitMotion.Id(0x840Eu);
    static readonly ulong IdSingleMove = KitMotion.Id(0x840Fu);
    static readonly ulong IdSingleDelete = KitMotion.Id(0x8410u);
    static readonly ulong IdCancel = KitMotion.Id(0x8411u);
    static readonly ulong IdRenameCurrentFolder = KitMotion.Id(0x8412u);
    static readonly ulong IdSaveName = KitMotion.Id(0x8413u);
    static readonly ulong IdSaveButton = KitMotion.Id(0x8414u);

    #endregion

    #region Fields

    /// <summary>
    /// Reworked Import Game options modal.
    /// </summary>
    readonly MeitouImportModal _importModal = new();

    /// <summary>
    /// Typed-number delete confirmation, create folder, and move saves sub-modals.
    /// </summary>
    readonly MeitouLoadModals _subModals = new();

    /// <summary>
    /// Asynchronous metadata cache keyed by <c>Folder|ModifiedTicks</c>.
    /// </summary>
    readonly ConcurrentDictionary<string, CachedMeta> _metaCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Currently checked save folder paths (full paths) for bulk delete / move.
    /// </summary>
    readonly HashSet<string> _checkedFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// All scanned playthrough folder paths relative to Meitou's writable save root.
    /// </summary>
    IReadOnlyList<string> _allGroups = [];

    /// <summary>
    /// Currently viewed relative playthrough folder path (empty string for root).
    /// </summary>
    string _currentGroup = "";

    /// <summary>
    /// Folder navigation transition progress (<c>0..1</c>) and slide direction (<c>+1</c> entering a folder, <c>-1</c> going back).
    /// </summary>
    float _folderAnimProgress = 1f;

    /// <summary>
    /// Direction of the active folder slide transition (<c>+1</c> into subfolder, <c>-1</c> back to parent).
    /// </summary>
    int _folderAnimDir = 1;

    /// <summary>
    /// Current live search query.
    /// </summary>
    string _searchQuery = "";

    /// <summary>
    /// Active sort column and direction (default: newest saves first).
    /// </summary>
    SortColumn _sortColumn = SortColumn.Date;

    /// <summary>
    /// True for ascending sort, false for descending.
    /// </summary>
    bool _sortAscending;

    /// <summary>
    /// Whether the Load dialog's Reset squad positions checkbox is ticked.
    /// </summary>
    bool _resetSquads;

    /// <summary>
    /// Cancellation token source for background metadata scanning.
    /// </summary>
    CancellationTokenSource? _metaScanCts;

    /// <summary>
    /// Folder path whose screenshot preview is currently loaded or decoding.
    /// </summary>
    string? _previewFolder;

    /// <summary>
    /// Modified timestamp of <see cref="_previewFolder"/> so overwritten saves reload their screenshot.
    /// </summary>
    DateTime _previewModified;

    /// <summary>
    /// Background PNG decode task for the currently selected save's preview screenshot.
    /// </summary>
    Task<RgbaImage?>? _previewDecodeTask;

    /// <summary>
    /// Uploaded GPU texture for the currently selected save's preview screenshot; null when none.
    /// </summary>
    GpuTexture? _previewTexture;

    /// <summary>
    /// Sampled view of <see cref="_previewTexture"/>.
    /// </summary>
    SampledTexture? _previewSampled;

    /// <summary>
    /// Natural pixel dimensions of <see cref="_previewTexture"/>.
    /// </summary>
    int _previewW, _previewH;

    /// <summary>
    /// Open/close animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Whether the dialog was open on the previous frame (<c>0</c> closed, <c>1</c> load/import, <c>2</c> save).
    /// </summary>
    int _lastOpenMode;

    /// <summary>
    /// True while showing the Save Game view (<c>"save"</c> screen); false for Load / Import.
    /// </summary>
    bool _saveMode;

    /// <summary>
    /// Current save slot name entered in Save mode.
    /// </summary>
    string _saveName = "";

    /// <summary>
    /// Inline validation error for <see cref="_saveName"/> in Save mode; empty when valid.
    /// </summary>
    string _saveError = "";

    /// <summary>
    /// Whether the Save name input box should auto-focus on the next frame.
    /// </summary>
    bool _focusSaveNamePending;

    /// <summary>
    /// Whether any sub-modal (Import options, Delete confirm, New folder, Move saves) is currently open.
    /// </summary>
    public bool HasSubModal => _importModal.IsOpen || _subModals.IsOpen;

    #endregion

    #region Entry Point & Input

    /// <summary>
    /// Handles keyboard input while the Load/Import dialog is open; returns <see langword="true"/> when consumed.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (_subModals.IsOpen) return _subModals.HandleKey(player, input, key);
        if (_importModal.IsOpen) return _importModal.HandleKey(player, key);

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

        if (input.EditingId == IdSaveName)
        {
            if (key == Key.Escape)
            {
                input.CancelEdit();
                return true;
            }

            if (key == Key.Enter)
            {
                TrySave(player, input);
                return true;
            }

            return false;
        }

        if (key == Key.Escape)
        {
            Close(player);
            return true;
        }

        if (key == Key.Delete && player.Frontend.SelectedSlot is { } sel)
        {
            if (_checkedFolders.Count > 0)
                AskDeleteChecked(player);
            else
                AskDeleteSingle(player, sel);
            return true;
        }

        if (key == Key.Enter)
        {
            if (_saveMode)
            {
                TrySave(player, input);
                return true;
            }

            if (player.Frontend.SelectedSlot is { } loadSlot && IsSlotReadable(loadSlot))
            {
                player.Frontend.LoadSaveSlot(loadSlot, _resetSquads);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Draws the Load, Import or Save dialog when <c>"load"</c>, <c>"import"</c>, or <c>"save"</c> is open; returns <see langword="true"/> when
    /// drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        bool saveOpen = player.FaithfulScreens.IsOpen("save");
        bool loadOpen = player.FaithfulScreens.IsOpen("load");
        bool importOpen = player.FaithfulScreens.IsOpen("import");
        bool isOpen = player.UiVisible && (saveOpen || loadOpen || importOpen);
        int openMode = !isOpen ? 0 : saveOpen ? 2 : 1;

        if (openMode != 0 && openMode != _lastOpenMode)
            OnOpened(player, saveMode: saveOpen, openedAsImport: !saveOpen && importOpen);
        if (openMode == 0 && _lastOpenMode != 0)
            OnClosed(canvas.Input);
        _lastOpenMode = openMode;

        float dt = canvas.Motion.DeltaTime;
        _openProgress = Math.Clamp(_openProgress + dt / (isOpen ? OpenDuration : -CloseDuration), 0f, 1f);
        if (_openProgress <= 0.001f) return false;
        if (_folderAnimProgress < 1f) _folderAnimProgress = Math.Clamp(_folderAnimProgress + dt / FolderDuration, 0f, 1f);

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        bool blockedByMessage = player.FaithfulScreens.IsOpen("message");
        bool subModalActive = HasSubModal;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float prevScale = canvas.Scale;

        float s = Math.Max(0.35f, Math.Min(viewportW / (LogicalWidth * 1.2f), viewportH / (LogicalHeight * 1.2f)));
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || blockedByMessage || subModalActive;

        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.62f * ease);

        float winW = MathF.Round(LogicalWidth * s);
        float winH = MathF.Round(LogicalHeight * s);
        float winX = MathF.Round((viewportW - winW) * 0.5f);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(winX, winY, winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);

        PollPreviewTexture(canvas, player.Frontend.SelectedSlot);

        DrawHeader(canvas, player, winR, s);

        float pad = Pad * s;
        float bodyY = winR.Y + HeaderHeight * s + 8f * s;
        float bodyH = winR.Height - HeaderHeight * s - 18f * s;
        float prevW = PreviewWidth * s;
        float gap = ColumnGap * s;

        var leftR = new UiRect(winR.X + pad, bodyY, winR.Width - pad * 2f - prevW - gap, bodyH);
        var rightR = new UiRect(leftR.X + leftR.Width + gap, bodyY, prevW, bodyH);

        var (folders, slots) = BuildVisibleItems(player);
        DrawToolbar(canvas, player, new UiRect(leftR.X, leftR.Y, leftR.Width, ToolbarHeight * s), slots, s);

        float tableY = leftR.Y + ToolbarHeight * s + 6f * s;
        var tableR = new UiRect(leftR.X, tableY, leftR.Width, MathF.Max(80f * s, leftR.Y + leftR.Height - tableY));
        DrawTable(canvas, player, tableR, folders, slots, s);

        // Subtle staggered settle on the right preview card as the window opens.
        float cardSettle = (1f - ease) * 10f * s;
        canvas.Renderer.PushOffset(new Vector2(cardSettle, 0f));
        DrawPreviewCard(canvas, player, rightR, s);
        canvas.Renderer.PopOffset();

        canvas.Renderer.PopOpacity();

        // Draw active sub-modal cleanly on top with interactive input restored.
        if (isOpen && subModalActive)
        {
            canvas.Input.BlockedByWindow = blockedByMessage;
            if (_importModal.IsOpen) _importModal.Draw(canvas, player, viewportW, viewportH);
            else if (_subModals.IsOpen) _subModals.Draw(canvas, player, viewportW, viewportH, s);
        }

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Lifecycle & Background Loading

    /// <summary>
    /// Refreshes slots, playthrough folders, and background metadata scanning when the dialog opens.
    /// </summary>
    void OnOpened(PlayerInterface player, bool saveMode, bool openedAsImport)
    {
        _saveMode = saveMode;
        _searchQuery = "";
        _checkedFolders.Clear();
        _resetSquads = false;
        _saveError = "";
        _folderAnimProgress = 1f;
        _importModal.Close();
        _subModals.Close();
        RefreshCatalog(player);

        if (saveMode)
        {
            var activeSlot = player.Frontend.Slots.FirstOrDefault(s => s.Writable && player.Frontend.IsSlotInUse(s.Folder));
            if (activeSlot is not null && player.Frontend.SaveRoot is { Length: > 0 } root)
                _currentGroup = SaveCatalog.RelativeGroup(root, activeSlot.Folder);

            var (_, visible) = BuildVisibleItems(player);
            var initial = activeSlot is not null && visible.Contains(activeSlot) ? activeSlot : visible.FirstOrDefault();
            player.Frontend.SelectedSlot = initial;
            _saveName = initial?.Name ?? "";
            _focusSaveNamePending = true;
        }
        else if (openedAsImport && player.Frontend.SelectedSlot is { } slot)
        {
            _importModal.Open(player, slot, TryGetMeta(slot)?.Info);
        }
    }

    /// <summary>
    /// Cleans up sub-modals, inline edits, and GPU preview texture when the dialog closes.
    /// </summary>
    void OnClosed(KitInput input)
    {
        if (input.EditingId == IdSearch || input.EditingId == IdSaveName) input.CancelEdit();
        _focusSaveNamePending = false;
        _saveError = "";
        _importModal.Close();
        _subModals.Close(input);
        _metaScanCts?.Cancel();
        ClearPreviewTexture();
    }

    /// <summary>
    /// Rescans save slots and playthrough folders from disk and restarts background metadata reading.
    /// </summary>
    void RefreshCatalog(PlayerInterface player)
    {
        player.Frontend.RefreshSaveSlots();
        _allGroups = player.Frontend.SaveRoot is { Length: > 0 } root ? SaveCatalog.ScanGroups(root) : [];
        if (_currentGroup.Length > 0 && !_allGroups.Contains(_currentGroup, StringComparer.OrdinalIgnoreCase))
            _currentGroup = "";

        var existingFolders = player.Frontend.Slots.Select(s => s.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _checkedFolders.RemoveWhere(f => !existingFolders.Contains(f));

        if (player.Frontend.SelectedSlot is null || !existingFolders.Contains(player.Frontend.SelectedSlot.Folder))
        {
            var (_, visible) = BuildVisibleItems(player);
            player.Frontend.SelectedSlot = visible.FirstOrDefault();
        }

        StartMetadataScan(player.Frontend.Slots);
    }

    /// <summary>
    /// Starts a background task reading <see cref="SaveCatalog.ReadInfo"/> for every slot not already cached.
    /// </summary>
    void StartMetadataScan(IReadOnlyList<SaveSlot> slots)
    {
        _metaScanCts?.Cancel();
        _metaScanCts?.Dispose();
        var cts = _metaScanCts = new CancellationTokenSource();
        var snapshot = slots.ToArray();

        _ = Task.Run(() =>
        {
            foreach (var slot in snapshot)
            {
                if (cts.IsCancellationRequested) return;

                string key = MetaKey(slot);
                if (_metaCache.ContainsKey(key)) continue;

                bool hasShot = slot.Writable && SaveCatalog.ScreenshotPath(slot) is not null;
                try
                {
                    var info = SaveCatalog.ReadInfo(slot);
                    _metaCache[key] = new CachedMeta(info, null, hasShot);
                }
                catch (Exception e) when (e is IOException or FormatException or ArgumentException)
                {
                    _metaCache[key] = new CachedMeta(null, e.Message, hasShot);
                }
            }
        }, cts.Token);
    }

    /// <summary>
    /// Keeps the preview GPU texture synchronized with <paramref name="selected"/>, decoding PNGs asynchronously on a worker thread.
    /// </summary>
    void PollPreviewTexture(KitCanvas canvas, SaveSlot? selected)
    {
        if (selected is null || !selected.Writable)
        {
            if (_previewFolder is not null) ClearPreviewTexture();
            return;
        }

        if (!string.Equals(_previewFolder, selected.Folder, StringComparison.OrdinalIgnoreCase)
            || _previewModified != selected.ModifiedUtc)
        {
            ClearPreviewTexture();
            _previewFolder = selected.Folder;
            _previewModified = selected.ModifiedUtc;

            string? path = SaveCatalog.ScreenshotPath(selected);
            if (path is not null)
            {
                _previewDecodeTask = Task.Run(() =>
                {
                    try
                    {
                        return TextureLoader.LoadImage(File.ReadAllBytes(path));
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
                    {
                        return null;
                    }
                });
            }
        }

        if (_previewDecodeTask is { IsCompleted: true } task)
        {
            _previewDecodeTask = null;
            if (task.IsCompletedSuccessfully && task.Result is { Width: > 0, Height: > 0 } image)
            {
                var (tex, sampled) = canvas.Renderer.CreateRgbaTexture(image, "SavePreview");
                _previewTexture = tex;
                _previewSampled = sampled;
                _previewW = image.Width;
                _previewH = image.Height;
            }
        }
    }

    /// <summary>
    /// Releases the currently uploaded preview screenshot texture.
    /// </summary>
    void ClearPreviewTexture()
    {
        _previewFolder = null;
        _previewModified = default;
        _previewDecodeTask = null;
        _previewTexture?.Dispose();
        _previewTexture = null;
        _previewSampled = null;
        _previewW = _previewH = 0;
    }

    #endregion

    #region Header & Toolbar

    /// <summary>
    /// Draws the dialog header with clickable folder breadcrumbs, search box, remembered Hide Kenshi saves tick, and close button.
    /// </summary>
    void DrawHeader(KitCanvas canvas, PlayerInterface player, UiRect winR, float s)
    {
        var t = canvas.Tokens;
        float headH = HeaderHeight * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.58f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float pad = Pad * s;
        float x = winR.X + pad;
        float titlePx = 18f * s;
        string title = _saveMode ? Loc.Tr("Save game") : Loc.Tr("Load game");
        canvas.Renderer.DrawText(title, x, winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f,
            titlePx, t.PaperLight, 1.0f * s, uppercase: true);
        x += canvas.Renderer.MeasureText(title, titlePx, 1.0f * s, uppercase: true) + 16f * s;

        DrawBreadcrumbs(canvas, player, x, winR.Y, headH, s);

        // Right-side controls: Close button, optional Hide Kenshi saves toggle (Load mode), and Search box.
        float closeSz = 26f * s;
        var closeR = new UiRect(winR.X + winR.Width - pad - closeSz, winR.Y + (headH - closeSz) * 0.5f, closeSz, closeSz);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s)) Close(player);

        float rightAnchor = closeR.X;
        if (!_saveMode)
        {
            float hideW = 166f * s;
            var hideR = new UiRect(closeR.X - 14f * s - hideW, winR.Y + (headH - 26f * s) * 0.5f, hideW, 26f * s);
            var (hideHov, _, hideClick, _, _) = canvas.Input.Interact(IdHideKenshi, hideR,
                Loc.Tr("Hide saves from the original Kenshi save directories (remembered across sessions)."), focusable: true);
            if (hideClick)
            {
                player.Frontend.SetHideKenshiSaves(!player.Frontend.HideKenshiSaves);
                var (_, visible) = BuildVisibleItems(player);
                if (player.Frontend.SelectedSlot is not null && !visible.Contains(player.Frontend.SelectedSlot))
                    player.Frontend.SelectedSlot = visible.FirstOrDefault();
            }

            var hideBox = new UiRect(hideR.X + 4f * s, hideR.Y + (hideR.Height - 17f * s) * 0.5f, 17f * s, 17f * s);
            MeitouDialogWidgets.DrawCheckboxVisual(canvas, hideBox, player.Frontend.HideKenshiSaves, hideHov, s);
            float hidePx = 12f * s;
            canvas.Renderer.DrawText(Loc.Tr("Hide Kenshi saves"), hideBox.X + hideBox.Width + 7f * s,
                hideR.Y + (hideR.Height - canvas.Renderer.LineHeight(hidePx)) * 0.5f, hidePx,
                player.Frontend.HideKenshiSaves || hideHov ? t.PaperLight : t.Main);
            rightAnchor = hideR.X;
        }

        float searchW = 248f * s;
        var searchR = new UiRect(rightAnchor - 14f * s - searchW, winR.Y + (headH - 28f * s) * 0.5f, searchW, 28f * s);
        _searchQuery = MeitouDialogWidgets.DrawSearchBox(canvas, IdSearch, IdSearchClear, searchR, _searchQuery,
            Loc.Tr("Search saves..."), s);
    }

    /// <summary>
    /// Draws clickable folder breadcrumb chips when viewing inside a playthrough subfolder, with a rename pencil behind the active folder name.
    /// </summary>
    void DrawBreadcrumbs(KitCanvas canvas, PlayerInterface player, float startX, float headY, float headH, float s)
    {
        if (_currentGroup.Length == 0) return;

        var t = canvas.Tokens;
        float px = 12f * s;
        float curX = startX;
        float textY = headY + (headH - canvas.Renderer.LineHeight(px)) * 0.5f;

        string rootLbl = Loc.Tr("All saves");
        float rootW = canvas.Renderer.MeasureText(rootLbl, px) + 10f * s;
        var rootR = new UiRect(curX, headY + (headH - 22f * s) * 0.5f, rootW, 22f * s);
        var (rHov, _, rClick, _, _) = canvas.Input.Interact(KitMotion.Id(0x8420u), rootR, null, focusable: false);
        if (rHov) canvas.Renderer.Rect(rootR, t.Main with { W = 0.14f }, 4f * s);
        canvas.DrawCenteredText(rootLbl, rootR, px, rHov ? t.PaperLight : t.BrassLight);
        if (rClick) NavigateFolder("", player, -1);
        curX += rootW + 3f * s;

        string[] parts = _currentGroup.Split('/');
        string accum = "";
        for (int i = 0; i < parts.Length; i++)
        {
            canvas.Renderer.DrawText("/", curX, textY, px, t.GreyedBright);
            curX += canvas.Renderer.MeasureText("/", px) + 3f * s;
            accum = i == 0 ? parts[i] : accum + "/" + parts[i];
            bool last = i == parts.Length - 1;
            float partW = canvas.Renderer.MeasureText(parts[i], px) + 10f * s;
            var partR = new UiRect(curX, headY + (headH - 22f * s) * 0.5f, partW, 22f * s);
            if (!last)
            {
                var (pHov, _, pClick, _, _) = canvas.Input.Interact(KitMotion.Id(0x8421u, i), partR, null, focusable: false);
                if (pHov) canvas.Renderer.Rect(partR, t.Main with { W = 0.14f }, 4f * s);
                canvas.DrawCenteredText(parts[i], partR, px, pHov ? t.PaperLight : t.BrassLight);
                string jumpTo = accum;
                if (pClick) NavigateFolder(jumpTo, player, -1);
            }
            else
            {
                canvas.DrawCenteredText(parts[i], partR, px, t.PaperLight);
                var penR = new UiRect(partR.X + partR.Width + 2f * s, headY + (headH - 22f * s) * 0.5f, 22f * s, 22f * s);
                if (DrawRenamePencilButton(canvas, IdRenameCurrentFolder, penR, s))
                    AskRenameFolder(player, _currentGroup, parts[i]);
                curX += 24f * s;
            }

            curX += partW + 3f * s;
        }
    }

    /// <summary>
    /// Draws the folder and multi-selection toolbar above the save table.
    /// </summary>
    void DrawToolbar(KitCanvas canvas, PlayerInterface player, UiRect r, List<SaveSlot> visibleSlots, float s)
    {
        var t = canvas.Tokens;
        float curX = r.X;
        float gap = 8f * s;

        if (_currentGroup.Length > 0)
        {
            float upW = 82f * s;
            if (canvas.ForgedButton(IdUpFolder, new UiRect(curX, r.Y, upW, r.Height), Loc.Tr("< Back"), fontSize: 11f))
            {
                int slash = _currentGroup.LastIndexOf('/');
                NavigateFolder(slash > 0 ? _currentGroup[..slash] : "", player, -1);
            }

            curX += upW + gap;
        }

        float newW = 118f * s;
        if (canvas.ForgedButton(IdNewFolder, new UiRect(curX, r.Y, newW, r.Height), Loc.Tr("+ New folder"), fontSize: 11f,
            tooltip: Loc.Tr("Create a real playthrough folder inside your Meitou save directory.")))
        {
            _subModals.OpenNewFolder(_currentGroup, created =>
            {
                RefreshCatalog(player);
                NavigateFolder(created, player, +1);
            });
        }

        curX += newW + gap;

        if (_currentGroup.Length > 0)
        {
            float delFolderW = 128f * s;
            if (canvas.ForgedButton(IdDeleteCurrentFolder, new UiRect(curX, r.Y, delFolderW, r.Height),
                Loc.Tr("Delete folder"), danger: true, fontSize: 11.5f))
            {
                AskDeleteFolder(player, _currentGroup);
            }
        }

        // Right-side bulk selection actions when checkboxes are ticked.
        int checkedCount = _checkedFolders.Count;
        if (checkedCount == 0)
        {
            string summary = _searchQuery.Length > 0
                ? Loc.Tr("{1} matching save(s)", visibleSlots.Count)
                : Loc.Tr("{1} save(s)", visibleSlots.Count);
            canvas.DrawRightText(summary, r, 11.5f * s, t.GreyedBright);
            return;
        }

        float rightX = r.X + r.Width;
        float delSelW = 156f * s;
        rightX -= delSelW;
        if (canvas.ForgedButton(IdDeleteChecked, new UiRect(rightX, r.Y, delSelW, r.Height),
            Loc.Tr("Delete ({1})", checkedCount), danger: true, fontSize: 11.5f))
        {
            AskDeleteChecked(player);
        }

        var checkedWritable = CheckedWritableSlots(player);
        if (checkedWritable.Count > 0)
        {
            float moveW = 132f * s;
            rightX -= gap + moveW;
            if (canvas.ForgedButton(IdMoveChecked, new UiRect(rightX, r.Y, moveW, r.Height),
                Loc.Tr("Move to folder"), fontSize: 11.5f))
            {
                _subModals.OpenMoveSaves(checkedWritable, _allGroups, _currentGroup, () =>
                {
                    _checkedFolders.Clear();
                    RefreshCatalog(player);
                });
            }
        }

        float clearW = 64f * s;
        rightX -= gap + clearW;
        if (canvas.ForgedButton(IdClearChecked, new UiRect(rightX, r.Y, clearW, r.Height), Loc.Tr("Clear"), fontSize: 11f))
            _checkedFolders.Clear();

        float countW = 104f * s;
        rightX -= 8f * s + countW;
        canvas.DrawRightText(Loc.Tr("{1} selected", checkedCount), new UiRect(rightX, r.Y, countW, r.Height), 11.5f * s, t.BrassLight);
    }

    #endregion

    #region Save & Folder Table

    /// <summary>
    /// Draws the sortable multi-column table of playthrough folders and saves.
    /// </summary>
    void DrawTable(KitCanvas canvas, PlayerInterface player, UiRect r, List<FolderEntry> folders, List<SaveSlot> slots, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 6f);

        float headH = TableHeaderHeight * s;
        var headR = new UiRect(r.X + 1f, r.Y + 1f, r.Width - 2f, headH);
        canvas.Renderer.Rect(headR, UiTokens.Rgba(18, 14, 11, 0.85f), 4f * s);
        canvas.Rule(r.X + 1f, r.Y + headH, r.Width - 2f);

        // Compute column horizontal slices.
        float innerPad = 8f * s;
        float scrollGutter = 10f * s;
        float x0 = r.X + innerPad;
        float usableW = MathF.Max(200f, r.Width - innerPad * 2f - scrollGutter);

        float colCheckW = 28f * s;
        float colDateW = 126f * s;
        float colLocW = 144f * s;
        float colDaysW = 54f * s;
        float colSquadW = 58f * s;
        float colFundsW = 92f * s;
        float colFactionW = 140f * s;
        float colNameW = MathF.Max(140f * s, usableW - (colCheckW + colFactionW + colFundsW + colSquadW + colDaysW + colLocW + colDateW));

        float xCheck = x0;
        float xName = xCheck + colCheckW;
        float xFaction = xName + colNameW;
        float xFunds = xFaction + colFactionW;
        float xSquad = xFunds + colFundsW;
        float xDays = xSquad + colSquadW;
        float xLoc = xDays + colDaysW;
        float xDate = xLoc + colLocW;

        DrawTableHeader(canvas, player, headR, slots, xCheck, colCheckW, xName, colNameW, xFaction, colFactionW,
            xFunds, colFundsW, xSquad, colSquadW, xDays, colDaysW, xLoc, colLocW, xDate, colDateW, s);

        var bodyR = new UiRect(r.X, r.Y + headH + 1f, r.Width, MathF.Max(20f, r.Height - headH - 2f));
        float folderEase = 1f - MathF.Pow(1f - _folderAnimProgress, 3f);
        float folderSlideX = (1f - folderEase) * FolderSlidePx * _folderAnimDir * s;

        if (folders.Count == 0 && slots.Count == 0)
        {
            canvas.Renderer.PushClip(bodyR);
            canvas.Renderer.PushOffset(new Vector2(folderSlideX, 0f));
            canvas.Renderer.PushOpacity(folderEase);
            string emptyMsg = _searchQuery.Length > 0
                ? Loc.Tr("No saves match your search.")
                : _currentGroup.Length > 0
                    ? Loc.Tr("This folder is empty. Move saves here from the main save list.")
                    : Loc.Tr("No saves found.");
            canvas.DrawCenteredText(emptyMsg, bodyR, 12.5f * s, t.GreyedBright);
            canvas.Renderer.PopOpacity();
            canvas.Renderer.PopOffset();
            canvas.Renderer.PopClip();
            return;
        }

        float rowH = 31f * s;
        float rowGap = 2f * s;
        float padV = 4f * s;
        int totalRows = folders.Count + slots.Count;
        float contentH = padV * 2f + totalRows * (rowH + rowGap) - rowGap;
        float scroll = canvas.Input.Scroll(IdTableScroll, bodyR, contentH, 36f * s, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(bodyR);
        canvas.Renderer.PushOffset(new Vector2(folderSlideX, 0f));
        canvas.Renderer.PushOpacity(folderEase);
        float rowW = r.Width - innerPad * 2f - (contentH > bodyR.Height + 1f ? scrollGutter : 0f);

        for (int i = 0; i < folders.Count; i++)
        {
            float ry = bodyR.Y + padV + i * (rowH + rowGap) - scroll;
            if (ry + rowH < bodyR.Y || ry > bodyR.Y + bodyR.Height) continue;

            DrawFolderRow(canvas, player, folders[i], i, new UiRect(x0, ry, rowW, rowH), xName, xDays, colDaysW, xDate, colDateW, s);
        }

        for (int i = 0; i < slots.Count; i++)
        {
            float ry = bodyR.Y + padV + (folders.Count + i) * (rowH + rowGap) - scroll;
            if (ry + rowH < bodyR.Y || ry > bodyR.Y + bodyR.Height) continue;

            DrawSaveRow(canvas, player, slots[i], i, new UiRect(x0, ry, rowW, rowH),
                xCheck, colCheckW, xName, colNameW, xFaction, colFactionW,
                xFunds, colFundsW, xSquad, colSquadW, xDays, colDaysW, xLoc, colLocW, xDate, colDateW, s);
        }

        canvas.Renderer.PopOpacity();
        canvas.Renderer.PopOffset();
        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdTableScroll, bodyR, contentH);
    }

    /// <summary>
    /// Draws the table's header row with select-all checkbox and clickable sortable column headers.
    /// </summary>
    void DrawTableHeader(KitCanvas canvas, PlayerInterface player, UiRect headR, List<SaveSlot> slots,
        float xCheck, float colCheckW, float xName, float colNameW, float xFaction, float colFactionW,
        float xFunds, float colFundsW, float xSquad, float colSquadW, float xDays, float colDaysW,
        float xLoc, float colLocW, float xDate, float colDateW, float s)
    {
        // Select-all checkbox for visible deletable saves.
        var selectable = slots.Where(sl => !player.Frontend.IsSlotInUse(sl.Folder)).ToList();
        bool allChecked = selectable.Count > 0 && selectable.All(sl => _checkedFolders.Contains(sl.Folder));
        var boxR = new UiRect(xCheck + (colCheckW - 15f * s) * 0.5f, headR.Y + (headR.Height - 15f * s) * 0.5f, 15f * s, 15f * s);
        var (allHov, _, allClick, _, _) = selectable.Count > 0
            ? canvas.Input.Interact(IdSelectAll, new UiRect(xCheck, headR.Y, colCheckW, headR.Height), Loc.Tr("Select all saves"), focusable: false)
            : (false, false, false, false, false);
        MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, allChecked, allHov, s, disabled: selectable.Count == 0);
        if (allClick)
        {
            if (allChecked)
            {
                foreach (var sl in selectable) _checkedFolders.Remove(sl.Folder);
            }
            else
            {
                foreach (var sl in selectable) _checkedFolders.Add(sl.Folder);
            }
        }

        DrawSortHeader(canvas, new UiRect(xName, headR.Y, colNameW, headR.Height), Loc.Tr("Name"), SortColumn.Name, rightAlign: false, s);
        DrawSortHeader(canvas, new UiRect(xFaction, headR.Y, colFactionW, headR.Height), Loc.Tr("Faction"), SortColumn.Faction, rightAlign: false, s);
        DrawSortHeader(canvas, new UiRect(xFunds, headR.Y, colFundsW, headR.Height), Loc.Tr("Funds"), SortColumn.Funds, rightAlign: true, s);
        DrawSortHeader(canvas, new UiRect(xSquad, headR.Y, colSquadW, headR.Height), Loc.Tr("Squad"), SortColumn.Squad, rightAlign: true, s);
        DrawSortHeader(canvas, new UiRect(xDays, headR.Y, colDaysW, headR.Height), Loc.Tr("Days"), SortColumn.Days, rightAlign: true, s);
        DrawSortHeader(canvas, new UiRect(xLoc, headR.Y, colLocW, headR.Height), Loc.Tr("Location"), SortColumn.Location, rightAlign: false, s);
        DrawSortHeader(canvas, new UiRect(xDate, headR.Y, colDateW, headR.Height), Loc.Tr("Date"), SortColumn.Date, rightAlign: true, s);
    }

    /// <summary>
    /// Draws one clickable column header with sort direction indicator.
    /// </summary>
    void DrawSortHeader(KitCanvas canvas, UiRect r, string label, SortColumn col, bool rightAlign, float s)
    {
        var t = canvas.Tokens;
        ulong id = KitMotion.Id(0x8430u, (int)col);
        var (hov, _, click, _, _) = canvas.Input.Interact(id, r, null, focusable: false);
        if (click)
        {
            if (_sortColumn == col) _sortAscending = !_sortAscending;
            else (_sortColumn, _sortAscending) = (col, col != SortColumn.Date);
        }

        bool active = _sortColumn == col;
        string shown = active ? label + (_sortAscending ? " ^" : " v") : label;
        float px = 11f * s;
        var ink = active ? t.BrassLight : (hov ? t.PaperLight : t.GreyedBright);
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        if (rightAlign)
            canvas.DrawRightText(shown, new UiRect(r.X, r.Y, MathF.Max(10f, r.Width - 6f * s), r.Height), px, ink, 0.4f * s, uppercase: true);
        else
            canvas.Renderer.DrawText(shown, r.X + 4f * s, ty, px, ink, 0.4f * s, uppercase: true);
    }

    /// <summary>
    /// Draws one playthrough folder row with brass folder icon, folder name, inline rename pencil button right behind the name, save count,
    /// latest date, and Delete button.
    /// </summary>
    void DrawFolderRow(KitCanvas canvas, PlayerInterface player, FolderEntry folder, int index, UiRect rowR,
        float xName, float xDays, float colDaysW, float xDate, float colDateW, float s)
    {
        var t = canvas.Tokens;
        float delW = 64f * s;
        float delH = 22f * s;
        var delR = new UiRect(rowR.X + rowR.Width - delW - 5f * s, rowR.Y + (rowR.Height - delH) * 0.5f, delW, delH);

        float namePx = 12.5f * s;
        string fittedName = canvas.Renderer.FitText(folder.DisplayName, 236f * s, namePx);
        float nameW = canvas.Renderer.MeasureText(fittedName, namePx);
        float penSz = 20f * s;
        var penR = new UiRect(xName + 4f * s + nameW + 6f * s, rowR.Y + (rowR.Height - penSz) * 0.5f, penSz, penSz);
        bool overPencil = canvas.Input.Hovers(penR);

        var mainR = new UiRect(rowR.X, rowR.Y, MathF.Max(40f, delR.X - rowR.X - 8f * s), rowR.Height);
        ulong rowId = KitMotion.Id(0x8450u, index);
        var (hov, _, click, _, _) = overPencil
            ? (true, false, false, false, false)
            : canvas.Input.Interact(rowId, mainR, null, focusable: true);

        var fill = hov ? UiTokens.Rgba(52, 42, 30, 0.72f) : UiTokens.Rgba(26, 20, 15, 0.62f);
        var rim = hov ? t.BrassLight with { W = 0.55f } : t.Brass with { W = 0.30f };
        canvas.Renderer.Rect(rowR, fill, 4f * s, rim, 1f * s);

        var iconR = new UiRect(rowR.X + 6f * s, rowR.Y + (rowR.Height - 14f * s) * 0.5f, 17f * s, 14f * s);
        MeitouDialogWidgets.DrawFolderGlyph(canvas, iconR, s, hov);

        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(namePx)) * 0.5f;
        canvas.Renderer.DrawText(fittedName, xName + 4f * s, ty, namePx, hov ? t.PaperLight : t.BrassLight);

        if (DrawRenamePencilButton(canvas, KitMotion.Id(0x8460u, index), penR, s))
        {
            AskRenameFolder(player, folder.RelativePath, folder.DisplayName);
            return;
        }

        string countText = folder.SaveCount == 0
            ? Loc.Tr("Empty folder")
            : Loc.Tr("{1} save(s)", folder.SaveCount);
        float countX = MathF.Max(xName + 274f * s, penR.X + penR.Width + 12f * s);
        if (countX + 80f * s < xDays)
            canvas.Renderer.DrawText(countText, countX, ty, 11f * s, t.GreyedBright);

        if (folder.MaxDay is { } maxDay && xDays + colDaysW < delR.X)
            canvas.DrawRightText(maxDay.ToString(CultureInfo.InvariantCulture),
                new UiRect(xDays, rowR.Y, colDaysW - 8f * s, rowR.Height), 11.5f * s, t.GreyedBright);

        if (folder.LatestUtc is { } latest && xDate + colDateW < delR.X)
        {
            string date = latest.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            canvas.DrawRightText(date, new UiRect(xDate, rowR.Y, colDateW - 6f * s, rowR.Height), 11f * s, t.GreyedBright);
        }

        if (canvas.ForgedButton(KitMotion.Id(0x8470u, index), delR, Loc.Tr("Delete"), danger: true, fontSize: 10f))
        {
            AskDeleteFolder(player, folder.RelativePath);
            return;
        }

        if (click) NavigateFolder(folder.RelativePath, player, +1);
    }

    /// <summary>
    /// Draws a compact inline rename pencil button behind a folder name; returns <see langword="true"/> when clicked.
    /// </summary>
    static bool DrawRenamePencilButton(KitCanvas canvas, ulong id, UiRect r, float s)
    {
        var t = canvas.Tokens;
        var (hov, _, clicked, _, _) = canvas.Input.Interact(id, r, Loc.Tr("Rename folder"), focusable: false);
        if (hov)
            canvas.Renderer.Rect(r, t.Brass with { W = 0.28f }, 4f * s, t.BrassLight with { W = 0.55f }, 1f * s);
        MeitouDialogWidgets.DrawPencilGlyph(canvas, r, s, hov ? t.PaperLight : t.GreyedBright);
        return clicked;
    }

    /// <summary>
    /// Draws one save slot row with selection checkbox, origin pill, faction, funds, squad size, days, location, and date columns.
    /// </summary>
    void DrawSaveRow(KitCanvas canvas, PlayerInterface player, SaveSlot slot, int index, UiRect rowR,
        float xCheck, float colCheckW, float xName, float colNameW, float xFaction, float colFactionW,
        float xFunds, float colFundsW, float xSquad, float colSquadW, float xDays, float colDaysW,
        float xLoc, float colLocW, float xDate, float colDateW, float s)
    {
        var t = canvas.Tokens;
        bool selected = player.Frontend.SelectedSlot is { } cur
            && string.Equals(cur.Folder, slot.Folder, StringComparison.OrdinalIgnoreCase);
        bool inUse = player.Frontend.IsSlotInUse(slot.Folder);
        bool isChecked = _checkedFolders.Contains(slot.Folder);

        // Checkbox hit target on far left.
        var checkHitR = new UiRect(xCheck, rowR.Y, colCheckW, rowR.Height);
        var boxR = new UiRect(xCheck + (colCheckW - 15f * s) * 0.5f, rowR.Y + (rowR.Height - 15f * s) * 0.5f, 15f * s, 15f * s);
        ulong checkId = KitMotion.Id(0x8500u, index);
        var (cHov, _, cClick, _, _) = inUse
            ? (false, false, false, false, false)
            : canvas.Input.Interact(checkId, checkHitR, null, focusable: false);
        if (inUse && canvas.Input.Hovers(checkHitR))
            canvas.Input.SetTooltip(checkHitR, Loc.Tr("This save is currently in use and cannot be deleted."));

        // Row body hit target (everything right of checkbox).
        var bodyHitR = new UiRect(xName, rowR.Y, MathF.Max(20f, rowR.X + rowR.Width - xName), rowR.Height);
        ulong rowId = KitMotion.Id(0x8600u, index);
        var (hov, _, click, dbl, _) = canvas.Input.Interact(rowId, bodyHitR, null, focusable: true);

        var fill = selected
            ? UiTokens.Rgba(64, 50, 38, 0.88f)
            : isChecked
                ? UiTokens.Rgba(52, 34, 28, 0.62f)
                : hov
                    ? UiTokens.Rgba(42, 34, 28, 0.60f)
                    : (index & 1) == 0 ? UiTokens.Rgba(18, 14, 12, 0.44f) : UiTokens.Rgba(14, 11, 9, 0.30f);
        var rim = selected ? t.BrassLight with { W = 0.68f } : (isChecked ? t.BadBright with { W = 0.42f } : t.PlateRimSoft);
        canvas.Renderer.Rect(rowR, fill, 4f * s, rim, 1f * s);

        MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, isChecked, cHov, s, disabled: inUse);
        if (cClick)
        {
            if (isChecked) _checkedFolders.Remove(slot.Folder);
            else _checkedFolders.Add(slot.Folder);
        }

        var meta = TryGetMeta(slot);
        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var primaryInk = selected ? t.PaperLight : t.Main;
        var secondaryInk = selected ? t.PaperLight with { W = 0.88f } : t.GreyedBright;

        // Name column + origin tag.
        string tag = slot.Writable ? Loc.Tr("MEITOU") : Loc.Tr("KENSHI");
        float tagPx = 9.5f * s;
        float tagW = canvas.Renderer.MeasureText(tag, tagPx, 0.3f * s, uppercase: true) + 10f * s;
        float nameMaxW = MathF.Max(30f, colNameW - tagW - 14f * s);
        string displayName = slot.Name;
        if (_searchQuery.Length > 0 && player.Frontend.SaveRoot is { Length: > 0 } root)
        {
            string grp = SaveCatalog.RelativeGroup(root, slot.Folder);
            if (grp.Length > 0) displayName = grp + "/" + slot.Name;
        }

        string fittedName = canvas.Renderer.FitText(displayName, nameMaxW, px);
        canvas.Renderer.DrawText(fittedName, xName + 4f * s, ty, px, meta?.Error is not null ? t.BadBright : primaryInk);

        float tagX = xName + colNameW - tagW - 6f * s;
        var tagR = new UiRect(tagX, rowR.Y + (rowR.Height - 16f * s) * 0.5f, tagW, 16f * s);
        canvas.Renderer.Rect(tagR, slot.Writable ? t.Brass with { W = 0.24f } : UiTokens.Rgba(40, 38, 36, 0.55f), 3f * s,
            slot.Writable ? t.BrassLight with { W = 0.42f } : t.PlateRimSoft, 1f * s);
        canvas.DrawCenteredText(tag, tagR, tagPx, slot.Writable ? t.BrassLight : t.GreyedBright, 0.3f * s, uppercase: true);

        // Metadata columns: Faction, Funds, Squad, Days, Location.
        if (meta is null)
        {
            canvas.Renderer.DrawText("...", xFaction + 4f * s, ty, px, t.GreyedBright);
        }
        else if (meta.Error is not null)
        {
            canvas.Renderer.DrawText(canvas.Renderer.FitText(Loc.Tr("Unreadable save"), colFactionW + colFundsW, px),
                xFaction + 4f * s, ty, px, t.BadBright);
        }
        else if (meta.Info is { } info)
        {
            canvas.Renderer.DrawText(canvas.Renderer.FitText(info.Faction, colFactionW - 8f * s, px), xFaction + 4f * s, ty, px, primaryInk);
            canvas.DrawRightText(FundsText(info.Funds), new UiRect(xFunds, rowR.Y, colFundsW - 8f * s, rowR.Height), px, t.BrassLight);
            canvas.DrawRightText(info.Members.ToString(CultureInfo.InvariantCulture),
                new UiRect(xSquad, rowR.Y, colSquadW - 8f * s, rowR.Height), px, primaryInk);
            canvas.DrawRightText(info.Day.ToString(CultureInfo.InvariantCulture),
                new UiRect(xDays, rowR.Y, colDaysW - 8f * s, rowR.Height), px, primaryInk);
            canvas.Renderer.DrawText(canvas.Renderer.FitText(info.Area, colLocW - 8f * s, px), xLoc + 4f * s, ty, px, secondaryInk);
        }

        // Date column.
        string date = slot.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        canvas.DrawRightText(date, new UiRect(xDate, rowR.Y, colDateW - 6f * s, rowR.Height), 11.5f * s, secondaryInk);

        if (click)
        {
            player.Frontend.SelectedSlot = slot;
            if (_saveMode) SetSaveNameFromSlot(canvas.Input, slot.Name);
        }

        if (dbl)
        {
            player.Frontend.SelectedSlot = slot;
            if (_saveMode)
            {
                SetSaveNameFromSlot(canvas.Input, slot.Name);
                TrySave(player, canvas.Input);
            }
            else if (IsSlotReadable(slot))
            {
                player.Frontend.LoadSaveSlot(slot, _resetSquads);
            }
        }
    }

    #endregion

    #region Right-Side Preview & Action Card

    /// <summary>
    /// Draws the right-hand save preview card: 16:9 screenshot preview, save summary details, Reset squad positions checkbox,
    /// Load Game primary button, merged Import Game button, and single-save actions.
    /// </summary>
    void DrawPreviewCard(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Well(r, 6f);

        float pad = 10f * s;
        float innerW = r.Width - pad * 2f;
        float curY = r.Y + pad;
        var slot = player.Frontend.SelectedSlot;
        var meta = slot is not null ? TryGetMeta(slot) : null;

        // 16:9 screenshot preview box.
        float shotH = MathF.Round(innerW * 9f / 16f);
        var shotR = new UiRect(r.X + pad, curY, innerW, shotH);
        DrawScreenshotFrame(canvas, slot, shotR, s);
        curY += shotH + 9f * s;

        if (slot is null)
        {
            canvas.DrawCenteredText(Loc.Tr("Select a save to inspect"), new UiRect(r.X + pad, curY, innerW, 80f * s), 12.5f * s, t.GreyedBright);
            DrawPreviewFooter(canvas, player, null, null, r, pad, s);
            return;
        }

        // Save title + folder/origin line.
        float namePx = 15.5f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(slot.Name, innerW, namePx), r.X + pad, curY, namePx, t.PaperLight);
        curY += canvas.Renderer.LineHeight(namePx) + 3f * s;

        string origin = slot.Writable ? Loc.Tr("Meitou save") : Loc.Tr("Kenshi save");
        string group = slot.Writable && player.Frontend.SaveRoot is { Length: > 0 } root ? SaveCatalog.RelativeGroup(root, slot.Folder) : "";
        string sub = group.Length > 0 ? origin + " | " + group : origin;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sub, innerW, 11f * s), r.X + pad, curY, 11f * s, t.BrassLight);
        curY += canvas.Renderer.LineHeight(11f * s) + 8f * s;

        canvas.Rule(r.X + pad, curY, innerW, soft: true);
        curY += 8f * s;

        // Compact metadata details complementing the table.
        if (meta?.Error is { } error)
        {
            var errLines = canvas.Renderer.WrapText(Loc.Tr("Unable to read save: {1}", error), innerW, 11.5f * s);
            for (int i = 0; i < errLines.Count && i < 4; i++)
                canvas.Renderer.DrawText(errLines[i], r.X + pad, curY + i * 16f * s, 11.5f * s, t.BadBright);
        }
        else if (meta?.Info is { } info)
        {
            curY = DrawSaveDetails(canvas, slot, info, r.X + pad, curY, innerW, s);
            if (player.Frontend.IsSlotInUse(slot.Folder))
            {
                curY += 6f * s;
                var badgeR = new UiRect(r.X + pad, curY, innerW, 24f * s);
                canvas.Renderer.Rect(badgeR, t.Brass with { W = 0.20f }, 4f * s, t.BrassLight with { W = 0.50f }, 1f * s);
                canvas.DrawCenteredText(Loc.Tr("Currently loaded save"), badgeR, 11.5f * s, t.BrassLight);
            }
        }
        else
        {
            canvas.Renderer.DrawText(Loc.Tr("Reading save details..."), r.X + pad, curY, 12f * s, t.GreyedBright);
        }

        DrawPreviewFooter(canvas, player, slot, meta, r, pad, s);
    }

    /// <summary>
    /// Draws the selected save's detail rows from (<paramref name="x"/>, <paramref name="y"/>) across <paramref name="width"/>: game time, the
    /// Meitou version that wrote it (else the file version), when it was saved, squad size, cats, location, mods and play time. Returns the y below
    /// the last row.
    /// </summary>
    static float DrawSaveDetails(KitCanvas canvas, SaveSlot slot, SaveSlotInfo info, float x, float y, float width, float s)
    {
        var t = canvas.Tokens;
        float rowH = 20f * s;

        void Row(string label, string value, Vector4 colour, float fontSize = 12f)
        {
            canvas.KeyValueRow(new UiRect(x, y, width, rowH), label, value, colour, fontSize);
            y += rowH;
        }

        Row(Loc.Tr("Game time"), Loc.Tr("Day {1} | {2}", info.Day, $"{info.Hour:00}:{info.Minute:00}"), t.PaperLight);
        if (info.MeitouVersion.Length > 0) Row(Loc.Tr("Meitou version"), info.MeitouVersion, t.Main);
        else Row(Loc.Tr("File version"), info.Version.Length > 0 ? info.Version : Loc.Tr("Ancient"), t.Main);
        Row(Loc.Tr("Saved"), slot.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), t.GreyedBright, 11.5f);
        Row(Loc.Tr("Squad size"), info.Members.ToString(CultureInfo.InvariantCulture), t.PaperLight);
        Row(Loc.Tr("Cats"), FundsText(info.Funds), t.BrassLight);

        // A long region name gives way to the label.
        string area = info.Area.Length > 0 ? canvas.Renderer.FitText(info.Area, width * 0.6f, 12f * s) : "-";
        Row(Loc.Tr("Location"), area, t.PaperLight);
        Row(Loc.Tr("Mods"), info.ModCount.ToString(CultureInfo.InvariantCulture), t.PaperLight);
        Row(Loc.Tr("Play time"), PlayTimeText(info.PlaySeconds), t.PaperLight);
        return y;
    }

    /// <summary>
    /// A save's money as the table's Funds column shows it ("c.48,310").
    /// </summary>
    static string FundsText(int funds) => "c." + funds.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>
    /// A save's play time as hours and minutes ("186 h 20 m"); "-" when the save has none.
    /// </summary>
    static string PlayTimeText(long? seconds)
    {
        if (seconds is not { } played) return "-";

        return Loc.Tr("{1} h {2} m", played / 3600, played % 3600 / 60);
    }

    /// <summary>
    /// Draws the 16:9 screenshot preview frame on the right card (showing <c>meitou-screenshot.png</c> when available).
    /// </summary>
    void DrawScreenshotFrame(KitCanvas canvas, SaveSlot? slot, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Renderer.Rect(r, UiTokens.Rgba(10, 8, 7, 0.92f), 5f * s, t.PlateRim, 1.2f * s);

        if (slot is null)
        {
            canvas.DrawCenteredText(Loc.Tr("No save selected"), r, 12f * s, t.GreyedBright);
            return;
        }

        if (_previewSampled is { } sampled && _previewW > 0 && _previewH > 0)
        {
            var inner = new UiRect(r.X + 2f * s, r.Y + 2f * s, r.Width - 4f * s, r.Height - 4f * s);
            float scale = MathF.Min(inner.Width / _previewW, inner.Height / _previewH);
            float dw = _previewW * scale;
            float dh = _previewH * scale;
            var dst = new UiRect(inner.X + (inner.Width - dw) * 0.5f, inner.Y + (inner.Height - dh) * 0.5f, dw, dh);
            canvas.Renderer.Texture(sampled, dst, new Vector4(0f, 0f, 1f, 1f), Vector4.One, radius: 3f * s);
            return;
        }

        string caption = !slot.Writable
            ? Loc.Tr("Original Kenshi save")
            : _previewDecodeTask is not null
                ? Loc.Tr("Loading preview...")
                : Loc.Tr("No preview screenshot yet");
        canvas.DrawCenteredText(caption, r, 12f * s, t.GreyedBright);
    }

    /// <summary>
    /// Draws the bottom actions of the preview card: Save controls in Save mode, or Load/Import controls in Load mode.
    /// </summary>
    void DrawPreviewFooter(KitCanvas canvas, PlayerInterface player, SaveSlot? slot, CachedMeta? meta, UiRect cardR, float pad, float s)
    {
        if (_saveMode)
        {
            DrawSaveFooter(canvas, player, slot, cardR, pad, s);
            return;
        }

        var t = canvas.Tokens;
        float innerW = cardR.Width - pad * 2f;
        float x = cardR.X + pad;

        bool readable = slot is not null && (meta is null || meta.Error is null);
        bool inUse = slot is not null && player.Frontend.IsSlotInUse(slot.Folder);

        float cancelH = 27f * s;
        float actionRowH = 27f * s;
        float importH = 30f * s;
        float loadH = 34f * s;
        float tickH = 24f * s;
        float gap = 6f * s;

        float yCancel = cardR.Y + cardR.Height - pad - cancelH;
        float ySingle = yCancel - gap - actionRowH;
        float yImport = ySingle - gap - importH;
        float yLoad = yImport - gap - loadH;
        float yTick = yLoad - gap - tickH;

        canvas.Rule(x, yTick - 10f * s, innerW, soft: true);

        // Reset squad positions tick.
        var tickR = new UiRect(x, yTick, innerW, tickH);
        var (tHov, _, tClick, _, _) = canvas.Input.Interact(IdResetSquads, tickR,
            Loc.Tr("Move all player squads to the saved camera position on load."), focusable: true);
        if (tClick) _resetSquads = !_resetSquads;
        var boxR = new UiRect(x + 2f * s, yTick + (tickH - 17f * s) * 0.5f, 17f * s, 17f * s);
        MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, _resetSquads, tHov, s);
        float tickPx = 12f * s;
        canvas.Renderer.DrawText(Loc.Tr("Reset squad positions"), boxR.X + boxR.Width + 8f * s,
            yTick + (tickH - canvas.Renderer.LineHeight(tickPx)) * 0.5f, tickPx, _resetSquads || tHov ? t.PaperLight : t.Main);

        // Primary paper LOAD GAME button.
        if (canvas.PaperButton(IdLoadButton, new UiRect(x, yLoad, innerW, loadH), Loc.Tr("Load game"),
            disabled: !readable, fontSize: 13.5f))
        {
            if (slot is not null) player.Frontend.LoadSaveSlot(slot, _resetSquads);
        }

        // Merged IMPORT GAME... button.
        if (canvas.ForgedButton(IdImportButton, new UiRect(x, yImport, innerW, importH), Loc.Tr("Import game..."),
            disabled: !readable, fontSize: 12.5f,
            tooltip: Loc.Tr("Start a fresh world carrying over your squads and selected progress from this save.")))
        {
            if (slot is not null) _importModal.Open(player, slot, meta?.Info);
        }

        // Single-save quick actions (Move + Delete).
        float halfW = (innerW - gap) * 0.5f;
        bool canMove = slot is { Writable: true } && !inUse;
        var moveR = new UiRect(x, ySingle, halfW, actionRowH);
        if (canvas.ForgedButton(IdSingleMove, moveR, Loc.Tr("Move..."),
            disabled: !canMove, fontSize: 11f))
        {
            if (slot is not null)
                _subModals.OpenMoveSaves([slot], _allGroups, _currentGroup, () => RefreshCatalog(player));
        }
        else if (!canMove && slot is not null && canvas.Input.Hovers(moveR))
        {
            string reason = inUse
                ? Loc.Tr("This save is currently in use.")
                : Loc.Tr("Only Meitou saves can be moved into folders.");
            canvas.Input.SetTooltip(moveR, reason);
        }

        if (canvas.ForgedButton(IdSingleDelete, new UiRect(x + halfW + gap, ySingle, halfW, actionRowH), Loc.Tr("Delete"),
            danger: true, disabled: slot is null || inUse, fontSize: 11f))
        {
            if (slot is not null) AskDeleteSingle(player, slot);
        }

        // Cancel button.
        if (canvas.ForgedButton(IdCancel, new UiRect(x, yCancel, innerW, cancelH), Loc.Tr("Cancel"), fontSize: 12f))
            Close(player);
    }

    /// <summary>
    /// Draws the Save mode footer on the right preview card: destination folder hint, save name input box, primary Save Game button,
    /// single-save Move/Delete buttons, and Cancel.
    /// </summary>
    void DrawSaveFooter(KitCanvas canvas, PlayerInterface player, SaveSlot? slot, UiRect cardR, float pad, float s)
    {
        var t = canvas.Tokens;
        float innerW = cardR.Width - pad * 2f;
        float x = cardR.X + pad;
        bool inUse = slot is not null && player.Frontend.IsSlotInUse(slot.Folder);

        float cancelH = 27f * s;
        float actionRowH = 27f * s;
        float saveH = 36f * s;
        float errH = _saveError.Length > 0 ? 16f * s : 0f;
        float inputH = 30f * s;
        float destH = 18f * s;
        float gap = 6f * s;

        float yCancel = cardR.Y + cardR.Height - pad - cancelH;
        float ySingle = yCancel - gap - actionRowH;
        float ySave = ySingle - gap - saveH;
        float yErr = ySave - errH;
        float yInput = yErr - (errH > 0f ? 4f * s : gap) - inputH;
        float yDest = yInput - 4f * s - destH;

        canvas.Rule(x, yDest - 8f * s, innerW, soft: true);

        string destLabel = _currentGroup.Length > 0
            ? Loc.Tr("Saving to: {1}", _currentGroup)
            : Loc.Tr("Saving to: Main save folder");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(destLabel, innerW, 11f * s), x, yDest, 11f * s, t.BrassLight);

        var inputR = new UiRect(x, yInput, innerW, inputH);
        if (_focusSaveNamePending && !HasSubModal && !player.FaithfulScreens.IsOpen("message"))
        {
            canvas.Input.BeginEdit(IdSaveName, _saveName, inputR);
            _focusSaveNamePending = false;
        }

        string nextName = MeitouDialogWidgets.DrawTextInput(canvas, IdSaveName, inputR, _saveName, Loc.Tr("Save name..."), s, 12.5f);
        if (nextName != _saveName)
        {
            _saveName = nextName;
            _saveError = "";
        }

        if (_saveError.Length > 0)
            canvas.Renderer.DrawText(canvas.Renderer.FitText(_saveError, innerW, 10.5f * s), x, yErr, 10.5f * s, t.BadBright);

        // Primary paper SAVE GAME button.
        if (canvas.PaperButton(IdSaveButton, new UiRect(x, ySave, innerW, saveH), Loc.Tr("Save game"),
            disabled: string.IsNullOrWhiteSpace(_saveName), fontSize: 13.5f))
        {
            TrySave(player, canvas.Input);
        }

        // Single-save quick actions (Move + Delete).
        float halfW = (innerW - gap) * 0.5f;
        bool canMove = slot is { Writable: true } && !inUse;
        var moveR = new UiRect(x, ySingle, halfW, actionRowH);
        if (canvas.ForgedButton(IdSingleMove, moveR, Loc.Tr("Move..."), disabled: !canMove, fontSize: 11f))
        {
            if (slot is not null)
                _subModals.OpenMoveSaves([slot], _allGroups, _currentGroup, () => RefreshCatalog(player));
        }
        else if (!canMove && slot is not null && canvas.Input.Hovers(moveR))
        {
            string reason = inUse
                ? Loc.Tr("This save is currently in use.")
                : Loc.Tr("Only Meitou saves can be moved into folders.");
            canvas.Input.SetTooltip(moveR, reason);
        }

        if (canvas.ForgedButton(IdSingleDelete, new UiRect(x + halfW + gap, ySingle, halfW, actionRowH), Loc.Tr("Delete"),
            danger: true, disabled: slot is null || inUse, fontSize: 11f))
        {
            if (slot is not null) AskDeleteSingle(player, slot);
        }

        if (canvas.ForgedButton(IdCancel, new UiRect(x, yCancel, innerW, cancelH), Loc.Tr("Cancel"), fontSize: 12f))
            Close(player);
    }

    /// <summary>
    /// Updates <see cref="_saveName"/> when clicking a save row in Save mode, syncing the active inline edit buffer if focused.
    /// </summary>
    void SetSaveNameFromSlot(KitInput input, string name)
    {
        _saveName = name;
        _saveError = "";
        if (input.EditingId == IdSaveName) input.BeginEdit(IdSaveName, name);
    }

    /// <summary>
    /// Validates <see cref="_saveName"/> and saves into <see cref="_currentGroup"/> (asking confirmation when overwriting an existing save).
    /// </summary>
    void TrySave(PlayerInterface player, KitInput input)
    {
        string raw = (input.EditingId == IdSaveName ? input.EditBuffer : _saveName).Trim();
        _saveName = raw;
        if (player.Frontend.SaveToSlot(raw, _currentGroup) is { } err)
        {
            _saveError = err;
            return;
        }

        _saveError = "";
        if (input.EditingId == IdSaveName) input.CancelEdit();
    }

    #endregion

    #region Filtering, Sorting & Actions

    /// <summary>
    /// Computes the visible child playthrough folders and sorted visible saves for the current directory and search query.
    /// </summary>
    (List<FolderEntry> Folders, List<SaveSlot> Slots) BuildVisibleItems(PlayerInterface player)
    {
        string? root = player.Frontend.SaveRoot;
        bool hideKenshi = player.Frontend.HideKenshiSaves;
        string q = _searchQuery.Trim();
        bool searching = q.Length > 0;

        var allAllowed = player.Frontend.Slots.Where(s => s.Writable || !_saveMode && !hideKenshi).ToList();
        var folders = new List<FolderEntry>();
        var slots = new List<SaveSlot>();

        if (!searching && root is { Length: > 0 })
        {
            string prefix = _currentGroup.Length > 0 ? _currentGroup + "/" : "";
            foreach (string grp in _allGroups)
            {
                if (!grp.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string rest = grp[prefix.Length..];
                if (rest.Length == 0 || rest.Contains('/')) continue;

                int count = 0;
                int? maxDay = null;
                DateTime? latest = null;
                foreach (var sl in allAllowed)
                {
                    if (!sl.Writable) continue;
                    string slGrp = SaveCatalog.RelativeGroup(root, sl.Folder);
                    if (string.Equals(slGrp, grp, StringComparison.OrdinalIgnoreCase)
                        || slGrp.StartsWith(grp + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                        if (latest is null || sl.ModifiedUtc > latest) latest = sl.ModifiedUtc;
                        if (TryGetMeta(sl)?.Info is { } info && (maxDay is null || info.Day > maxDay)) maxDay = info.Day;
                    }
                }

                folders.Add(new FolderEntry(grp, rest, count, maxDay, latest));
            }
        }

        foreach (var sl in allAllowed)
        {
            if (!searching)
            {
                string slGrp = sl.Writable && root is { Length: > 0 } ? SaveCatalog.RelativeGroup(root, sl.Folder) : "";
                if (!string.Equals(slGrp, _currentGroup, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else
            {
                var info = TryGetMeta(sl)?.Info;
                bool match = sl.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (info is not null && (info.Faction.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || info.Area.Contains(q, StringComparison.OrdinalIgnoreCase)));
                if (!match) continue;
            }

            slots.Add(sl);
        }

        slots.Sort(CompareSlots);
        return (folders, slots);
    }

    /// <summary>
    /// Compares two saves according to <see cref="_sortColumn"/> and <see cref="_sortAscending"/>.
    /// </summary>
    int CompareSlots(SaveSlot a, SaveSlot b)
    {
        var infoA = TryGetMeta(a)?.Info;
        var infoB = TryGetMeta(b)?.Info;

        int cmp = _sortColumn switch
        {
            SortColumn.Name => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name),
            SortColumn.Faction => StringComparer.OrdinalIgnoreCase.Compare(infoA?.Faction ?? "", infoB?.Faction ?? ""),
            SortColumn.Funds => (infoA?.Funds ?? int.MinValue).CompareTo(infoB?.Funds ?? int.MinValue),
            SortColumn.Squad => (infoA?.Members ?? int.MinValue).CompareTo(infoB?.Members ?? int.MinValue),
            SortColumn.Days => (infoA?.Day ?? int.MinValue).CompareTo(infoB?.Day ?? int.MinValue),
            SortColumn.Location => StringComparer.OrdinalIgnoreCase.Compare(infoA?.Area ?? "", infoB?.Area ?? ""),
            _ => a.ModifiedUtc.CompareTo(b.ModifiedUtc),
        };

        if (cmp == 0) cmp = b.ModifiedUtc.CompareTo(a.ModifiedUtc);
        return _sortAscending ? cmp : -cmp;
    }

    /// <summary>
    /// Opens the typed-number delete confirmation modal for a single save.
    /// </summary>
    void AskDeleteSingle(PlayerInterface player, SaveSlot slot)
    {
        if (player.Frontend.IsSlotInUse(slot.Folder))
        {
            player.Notice(Loc.Tr("This save file is currently in use and cannot be deleted"), true);
            return;
        }

        _subModals.OpenDeleteSaves([slot], () =>
        {
            if (player.Frontend.DeleteSave?.Invoke(slot.Folder) is { } err) player.Notice(err, true);
            _checkedFolders.Remove(slot.Folder);
            RefreshCatalog(player);
        });
    }

    /// <summary>
    /// Opens the typed-number delete confirmation modal for all currently checked saves.
    /// </summary>
    void AskDeleteChecked(PlayerInterface player)
    {
        var doomed = player.Frontend.Slots.Where(s => _checkedFolders.Contains(s.Folder) && !player.Frontend.IsSlotInUse(s.Folder)).ToList();
        if (doomed.Count == 0) return;

        _subModals.OpenDeleteSaves(doomed, () =>
        {
            string? firstError = null;
            foreach (var slot in doomed)
            {
                if (player.Frontend.DeleteSave?.Invoke(slot.Folder) is { } err && firstError is null)
                    firstError = err;
            }

            if (firstError is not null) player.Notice(firstError, true);
            _checkedFolders.Clear();
            RefreshCatalog(player);
        });
    }

    /// <summary>
    /// Navigates to playthrough folder <paramref name="targetGroup"/> with a smooth directional slide-and-fade animation.
    /// </summary>
    void NavigateFolder(string targetGroup, PlayerInterface player, int direction)
    {
        if (string.Equals(_currentGroup, targetGroup, StringComparison.OrdinalIgnoreCase)) return;

        _currentGroup = targetGroup;
        _folderAnimProgress = 0f;
        _folderAnimDir = direction >= 0 ? 1 : -1;
        var (_, visible) = BuildVisibleItems(player);
        if (visible.Count > 0) player.Frontend.SelectedSlot = visible[0];
    }

    /// <summary>
    /// Opens the Rename Folder modal for <paramref name="relativeGroup"/> and updates <see cref="_currentGroup"/> if viewing inside it.
    /// </summary>
    void AskRenameFolder(PlayerInterface player, string relativeGroup, string currentName)
    {
        _subModals.OpenRenameFolder(relativeGroup, currentName, renamedPath =>
        {
            if (string.Equals(_currentGroup, relativeGroup, StringComparison.OrdinalIgnoreCase))
                _currentGroup = renamedPath;
            else if (_currentGroup.StartsWith(relativeGroup + "/", StringComparison.OrdinalIgnoreCase))
                _currentGroup = renamedPath + _currentGroup[relativeGroup.Length..];

            RefreshCatalog(player);
        });
    }

    /// <summary>
    /// Opens the typed-number delete confirmation modal for playthrough folder <paramref name="relativeGroup"/>.
    /// </summary>
    void AskDeleteFolder(PlayerInterface player, string relativeGroup)
    {
        string? root = player.Frontend.SaveRoot;
        int saveCount = 0;
        if (root is { Length: > 0 })
        {
            foreach (var sl in player.Frontend.Slots)
            {
                if (!sl.Writable) continue;
                string grp = SaveCatalog.RelativeGroup(root, sl.Folder);
                if (!string.Equals(grp, relativeGroup, StringComparison.OrdinalIgnoreCase)
                    && !grp.StartsWith(relativeGroup + "/", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (player.Frontend.IsSlotInUse(sl.Folder))
                {
                    player.Notice(Loc.Tr("This folder contains the save currently in use and cannot be deleted."), true);
                    return;
                }

                saveCount++;
            }
        }

        _subModals.OpenDeleteFolder(relativeGroup, saveCount, () =>
        {
            if (player.Frontend.DeleteSaveFolder?.Invoke(relativeGroup) is { } err)
            {
                player.Notice(err, true);
            }
            else if (string.Equals(_currentGroup, relativeGroup, StringComparison.OrdinalIgnoreCase)
                || _currentGroup.StartsWith(relativeGroup + "/", StringComparison.OrdinalIgnoreCase))
            {
                int slash = relativeGroup.LastIndexOf('/');
                _currentGroup = slash > 0 ? relativeGroup[..slash] : "";
            }

            RefreshCatalog(player);
        });
    }

    /// <summary>
    /// Returns all currently checked writable saves that are not in use.
    /// </summary>
    List<SaveSlot> CheckedWritableSlots(PlayerInterface player) =>
        [.. player.Frontend.Slots.Where(s => s.Writable && _checkedFolders.Contains(s.Folder) && !player.Frontend.IsSlotInUse(s.Folder))];

    /// <summary>
    /// Returns cached metadata for <paramref name="slot"/>, or null while still loading.
    /// </summary>
    CachedMeta? TryGetMeta(SaveSlot slot) => _metaCache.TryGetValue(MetaKey(slot), out var m) ? m : null;

    /// <summary>
    /// Whether <paramref name="slot"/> is readable (or still pending read with no known error).
    /// </summary>
    bool IsSlotReadable(SaveSlot slot) => TryGetMeta(slot) is not { Error: not null };

    /// <summary>
    /// Cache key for <paramref name="slot"/> combining full folder path and write timestamp.
    /// </summary>
    static string MetaKey(SaveSlot slot) => slot.Folder + "|" + slot.ModifiedUtc.Ticks.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Closes the Load, Import or Save dialog and updates menu pause state.
    /// </summary>
    void Close(PlayerInterface player)
    {
        _importModal.Close();
        _subModals.Close();
        player.FaithfulScreens.Close("save");
        player.FaithfulScreens.Close("load");
        player.FaithfulScreens.Close("import");
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Releases background scan tokens and any uploaded GPU preview texture.
    /// </summary>
    public void Dispose()
    {
        _metaScanCts?.Cancel();
        _metaScanCts?.Dispose();
        _metaScanCts = null;
        ClearPreviewTexture();
    }

    #endregion
}
