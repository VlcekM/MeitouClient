using System.Globalization;
using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Host.Replays;

/// <summary>
/// Modal Replay Gallery opened from the Title Menu, Pause Menu, or Replay Mode bar: displays saved <c>.mrep</c> clips as a scrollable 16:9 thumbnail
/// card grid with live search, sorting, a right-hand metadata inspector with large preview, rename/delete management, and quick live-session actions
/// (Rewind live, Record / Stop, Save clip, Open folder).
/// </summary>
sealed class ReplaysDialog(GameHost host) : IDisposable
{
    #region State

    /// <summary>
    /// Clickable region inside the gallery.
    /// </summary>
    readonly record struct Hit(UiRect Area, Action Press, Action? DoublePress = null);

    /// <summary>
    /// Thumbnail image draw queued for the image pass after UI chrome finishes.
    /// </summary>
    readonly record struct ThumbDraw(SampledTexture Sampled, UiRect Rect);

    /// <summary>
    /// Cached thumbnail texture state for one replay file.
    /// </summary>
    sealed class ThumbEntry : IDisposable
    {
        /// <summary>
        /// Last observed PNG modification timestamp.
        /// </summary>
        public DateTime ModifiedUtc;

        /// <summary>
        /// In-flight background PNG decode task (null when idle).
        /// </summary>
        public Task<RgbaImage?>? DecodeTask;

        /// <summary>
        /// Uploaded GPU texture (null until ready).
        /// </summary>
        public GpuTexture? Texture;

        /// <summary>
        /// Sampled view of <see cref="Texture"/>.
        /// </summary>
        public SampledTexture? Sampled;

        /// <summary>
        /// Natural image dimensions in pixels.
        /// </summary>
        public int Width, Height;

        /// <summary>
        /// Frame counter when this entry was last drawn (for LRU eviction).
        /// </summary>
        public long LastUsed;

        /// <summary>
        /// Releases the uploaded GPU texture.
        /// </summary>
        public void Dispose()
        {
            DecodeTask = null;
            Texture?.Dispose();
            Texture = null;
            Sampled = null;
            Width = Height = 0;
        }
    }

    /// <summary>
    /// Sort order for gallery cards.
    /// </summary>
    enum SortMode
    {
        /// <summary>
        /// Most recently recorded first.
        /// </summary>
        Newest,

        /// <summary>
        /// Longest clip duration first.
        /// </summary>
        Longest,

        /// <summary>
        /// Alphabetical by display name.
        /// </summary>
        Name,
    }

    /// <summary>
    /// Gallery layout constants in 900p logical units.
    /// </summary>
    const float DialogWidth = 1080f, DialogHeight = 640f, Pad = 16f, InspectorWidth = 310f, ColumnGap = 16f;

    /// <summary>
    /// Thumbnail grid layout constants.
    /// </summary>
    const int GridColumns = 3, GridVisibleRows = 2, MaxCachedThumbs = 32;

    /// <summary>
    /// Subtle neutral border rim colour for gallery cards, preview frames, and panels.
    /// </summary>
    static readonly Vector4 RimInk = new(0.32f, 0.27f, 0.22f, 0.72f);

    /// <summary>
    /// Maximum rename or search input length.
    /// </summary>
    const int MaxNameLength = 48;

    /// <summary>
    /// All saved replays discovered on disk.
    /// </summary>
    List<ReplayEntry> _allEntries = [];

    /// <summary>
    /// Filtered and sorted replays currently shown in the grid.
    /// </summary>
    List<ReplayEntry> _visible = [];

    /// <summary>
    /// Currently selected index inside <see cref="_visible"/> (-1: none).
    /// </summary>
    int _selected = -1;

    /// <summary>
    /// Top visible grid row index for scrolling.
    /// </summary>
    int _scrollRow;

    /// <summary>
    /// Current gallery sort order.
    /// </summary>
    SortMode _sort = SortMode.Newest;

    /// <summary>
    /// Current search filter query.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Whether the search box currently has keyboard focus.
    /// </summary>
    bool _searching;

    /// <summary>
    /// Two-click delete confirmation deadline and index.
    /// </summary>
    (int Index, long Until) _confirmDelete = (-1, 0);

    /// <summary>
    /// Two-click watch confirmation deadline and index when opening a standalone replay from a live single-player or multiplayer game.
    /// </summary>
    (int Index, long Until) _confirmWatch = (-1, 0);

    /// <summary>
    /// Double-click tracking for opening a card quickly.
    /// </summary>
    (int Index, long At) _lastClick = (-1, 0);

    /// <summary>
    /// Active inline rename buffer (null when not renaming).
    /// </summary>
    string? _renaming;

    /// <summary>
    /// Whether the rename text is still freshly selected (first key replaces it).
    /// </summary>
    bool _renameFresh;

    /// <summary>
    /// Hit regions from the last drawn frame.
    /// </summary>
    readonly List<Hit> _hits = [];

    /// <summary>
    /// Controls submitted to the painter this frame.
    /// </summary>
    readonly List<UiControl> _controls = [];

    /// <summary>
    /// Thumbnail draws queued for the overlay image pass this frame.
    /// </summary>
    readonly List<ThumbDraw> _thumbDraws = [];

    /// <summary>
    /// Cached GPU thumbnails keyed by <c>.mrep</c> path.
    /// </summary>
    readonly Dictionary<string, ThumbEntry> _thumbs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shared settings surfaces.
    /// </summary>
    readonly SettingsMenuArt _art = new();

    /// <summary>
    /// Last observed <see cref="ReplayHost.ThumbnailVersion"/> so newly captured thumbnails reload cleanly.
    /// </summary>
    int _seenThumbVersion;

    /// <summary>
    /// Monotonic draw frame counter for thumbnail cache LRU eviction.
    /// </summary>
    long _drawFrame;

    /// <summary>
    /// Last pointer position.
    /// </summary>
    Vector2 _pointer;

    /// <summary>
    /// Pressed button bounds awaiting release.
    /// </summary>
    UiRect? _pressed;

    /// <summary>
    /// Left button held state.
    /// </summary>
    bool _down;

    /// <summary>
    /// Current UI scale.
    /// </summary>
    float _scale = 1f;

    /// <summary>
    /// Whether Meitou UI art mode is active.
    /// </summary>
    bool _meitou;

    /// <summary>
    /// Ink used for text on paper primary buttons in Meitou UI.
    /// </summary>
    Vector4 _onPaperInk;

    /// <summary>
    /// Whether the Replay Gallery dialog is currently open.
    /// </summary>
    public bool IsOpen { get; private set; }

    /// <summary>
    /// Whether a rename or search text field currently owns keyboard text input.
    /// </summary>
    public bool IsTyping => IsOpen && (_renaming is not null || _searching);

    #endregion

    #region Open, close and data

    /// <summary>
    /// Opens the gallery and refreshes the replay list from disk.
    /// </summary>
    public void Open()
    {
        _renaming = null;
        _searching = false;
        _confirmDelete = (-1, 0);
        _confirmWatch = (-1, 0);
        _seenThumbVersion = host.Replays.ThumbnailVersion;
        Refresh();
        IsOpen = true;
    }

    /// <summary>
    /// Closes the gallery and releases cached GPU thumbnail textures.
    /// </summary>
    public void Close()
    {
        IsOpen = false;
        _renaming = null;
        _searching = false;
        _confirmDelete = (-1, 0);
        _confirmWatch = (-1, 0);
        ClearThumbs();
    }

    /// <summary>
    /// Releases all cached GPU thumbnail textures.
    /// </summary>
    public void Dispose() => ClearThumbs();

    /// <summary>
    /// Reloads the list of <c>.mrep</c> clips from <see cref="ReplayHost.Folder"/> and reapplies filtering and sorting.
    /// </summary>
    public void Refresh()
    {
        string? keepPath = SelectedEntry?.Path;
        _allEntries = ReplayHost.ListReplays();
        RebuildVisible(keepPath);
    }

    /// <summary>
    /// Recomputes <see cref="_visible"/> from <see cref="_allEntries"/>, <see cref="_search"/>, and <see cref="_sort"/>.
    /// </summary>
    void RebuildVisible(string? keepPath)
    {
        string q = _search.Trim();
        _visible = q.Length == 0
            ? [.. _allEntries]
            : [.. _allEntries.Where(e => e.Metadata.Name.Contains(q, StringComparison.OrdinalIgnoreCase))];

        switch (_sort)
        {
            case SortMode.Newest:
                _visible.Sort(static (a, b) => b.Metadata.CreatedUtc.CompareTo(a.Metadata.CreatedUtc));
                break;
            case SortMode.Longest:
                _visible.Sort(static (a, b) => b.Metadata.DurationSeconds.CompareTo(a.Metadata.DurationSeconds));
                break;
            case SortMode.Name:
                _visible.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Metadata.Name, b.Metadata.Name));
                break;
        }

        _selected = keepPath is not null ? _visible.FindIndex(e => e.Path == keepPath) : (_visible.Count > 0 ? 0 : -1);
        if (_selected < 0 && _visible.Count > 0) _selected = 0;
        ClampScroll();
    }

    /// <summary>
    /// Currently selected replay entry (or null when none).
    /// </summary>
    ReplayEntry? SelectedEntry => _selected >= 0 && _selected < _visible.Count ? _visible[_selected] : null;

    /// <summary>
    /// Total number of grid rows needed for <see cref="_visible"/>.
    /// </summary>
    int TotalRows => (_visible.Count + GridColumns - 1) / GridColumns;

    /// <summary>
    /// Keeps <see cref="_scrollRow"/> within valid row bounds.
    /// </summary>
    void ClampScroll() => _scrollRow = Math.Clamp(_scrollRow, 0, Math.Max(0, TotalRows - GridVisibleRows));

    /// <summary>
    /// Ensures the row containing <see cref="_selected"/> is visible in the grid viewport.
    /// </summary>
    void EnsureSelectedVisible()
    {
        if (_selected < 0) return;

        int row = _selected / GridColumns;
        if (row < _scrollRow) _scrollRow = row;
        else if (row >= _scrollRow + GridVisibleRows) _scrollRow = row - GridVisibleRows + 1;
        ClampScroll();
    }

    #endregion

    #region Input

    /// <summary>
    /// Handles a mouse press; returns true while the gallery is open (modal).
    /// </summary>
    public bool MouseDown(Vector2 p, bool back = false)
    {
        if (!IsOpen) return false;

        _pointer = p;
        _pressed = null;
        _down = !back;
        if (back)
        {
            if (_renaming is not null) _renaming = null;
            else if (_searching) _searching = false;
            else Close();
            return true;
        }

        foreach (var hit in _hits)
        {
            if (!hit.Area.Contains(p.X, p.Y)) continue;

            _pressed = hit.Area;
            return true;
        }

        // Clicking outside an active text box commits/unfocuses it.
        _searching = false;
        return true;
    }

    /// <summary>
    /// Handles pointer movement while open.
    /// </summary>
    public bool MouseMove(Vector2 p)
    {
        if (!IsOpen) return false;

        _pointer = p;
        return true;
    }

    /// <summary>
    /// Handles mouse release while open.
    /// </summary>
    public bool MouseUp(Vector2 p, MouseButton? button)
    {
        if (!IsOpen) return false;

        _pointer = p;
        var pressed = _pressed;
        (_down, _pressed) = (false, null);
        if (pressed is not { } area || button != MouseButton.Left) return true;

        foreach (var hit in _hits)
        {
            if (hit.Area != area || !hit.Area.Contains(p.X, p.Y)) continue;

            hit.Press();
            return true;
        }

        return true;
    }

    /// <summary>
    /// Handles mouse wheel scrolling over the card grid.
    /// </summary>
    public bool Wheel(Vector2 p, float notches)
    {
        if (!IsOpen) return false;

        _pointer = p;
        int maxScroll = Math.Max(0, TotalRows - GridVisibleRows);
        _scrollRow = Math.Clamp(_scrollRow + (notches > 0 ? -1 : 1), 0, maxScroll);
        return true;
    }

    /// <summary>
    /// Handles typed characters for inline renaming or search filtering.
    /// </summary>
    public bool TextInput(char ch)
    {
        if (!IsOpen || char.IsControl(ch)) return false;

        if (_renaming is not null)
        {
            if (_renameFresh)
            {
                _renaming = "";
                _renameFresh = false;
            }

            if (_renaming.Length < MaxNameLength) _renaming += ch;
            return true;
        }

        if (_searching)
        {
            if (_search.Length < MaxNameLength)
            {
                _search += ch;
                RebuildVisible(SelectedEntry?.Path);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Handles modal navigation keys (Esc, Enter, Arrows, Backspace, Delete, F2).
    /// </summary>
    public bool KeyDown(Key key, bool escape)
    {
        if (!IsOpen) return false;

        if (_renaming is not null)
        {
            HandleRenameKey(key, escape);
            return true;
        }

        if (_searching)
        {
            HandleSearchKey(key, escape);
            return true;
        }

        if (escape)
        {
            Close();
            return true;
        }

        switch (key)
        {
            case Key.Left when _selected > 0:
                SelectIndex(_selected - 1);
                break;
            case Key.Right when _selected >= 0 && _selected + 1 < _visible.Count:
                SelectIndex(_selected + 1);
                break;
            case Key.Up when _selected >= GridColumns:
                SelectIndex(_selected - GridColumns);
                break;
            case Key.Down when _selected >= 0 && _selected + GridColumns < _visible.Count:
                SelectIndex(_selected + GridColumns);
                break;
            case Key.Enter:
                WatchSelected();
                break;
            case Key.F2:
                BeginRename();
                break;
            case Key.Delete:
                DeleteSelected();
                break;
        }

        return true;
    }

    /// <summary>
    /// Handles keys while inline renaming is active.
    /// </summary>
    void HandleRenameKey(Key key, bool escape)
    {
        if (escape)
        {
            _renaming = null;
        }
        else if (key == Key.Enter)
        {
            CommitRename();
        }
        else if (key == Key.Backspace && _renaming!.Length > 0)
        {
            _renaming = _renameFresh ? "" : _renaming[..^1];
            _renameFresh = false;
        }
    }

    /// <summary>
    /// Handles keys while search input is active.
    /// </summary>
    void HandleSearchKey(Key key, bool escape)
    {
        if (escape)
        {
            if (_search.Length > 0)
            {
                _search = "";
                RebuildVisible(SelectedEntry?.Path);
            }

            _searching = false;
        }
        else if (key == Key.Enter)
        {
            _searching = false;
        }
        else if (key == Key.Backspace && _search.Length > 0)
        {
            _search = _search[..^1];
            RebuildVisible(SelectedEntry?.Path);
        }
    }

    #endregion

    #region Actions

    /// <summary>
    /// Selects <paramref name="index"/> in <see cref="_visible"/> (double-clicking watches immediately).
    /// </summary>
    void ClickCard(int index)
    {
        _searching = false;
        _renaming = null;
        long now = Environment.TickCount64;
        if (_lastClick.Index == index && now - _lastClick.At < 400)
        {
            _lastClick = (-1, 0);
            _selected = index;
            WatchSelected();
            return;
        }

        _lastClick = (index, now);
        SelectIndex(index);
    }

    /// <summary>
    /// Moves selection to <paramref name="index"/> and keeps its row scrolled into view.
    /// </summary>
    void SelectIndex(int index)
    {
        _selected = Math.Clamp(index, 0, Math.Max(0, _visible.Count - 1));
        _confirmDelete = (-1, 0);
        _confirmWatch = (-1, 0);
        EnsureSelectedVisible();
    }

    /// <summary>
    /// Whether opening a standalone <c>.mrep</c> replay right now would leave an active live single-player or multiplayer game.
    /// </summary>
    bool WatchLeavesLiveGame => !host.TitleScreen.TitleVisible && !host.Replays.InReplay;

    /// <summary>
    /// Whether <paramref name="entry"/> is the replay file currently open in standalone Replay Mode.
    /// </summary>
    bool IsCurrentlyOpen(ReplayEntry entry) => host.Replays.ActiveSession?.FilePath is { } open
        && string.Equals(open, entry.Path, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Closes the gallery and opens the currently selected replay file in standalone Replay Mode (requiring a second click when leaving a live
    /// single-player or multiplayer session so unsaved progress or server connections are never dropped accidentally).
    /// </summary>
    void WatchSelected()
    {
        if (SelectedEntry is not { } entry) return;

        if (WatchLeavesLiveGame)
        {
            long now = Environment.TickCount64;
            if (_confirmWatch.Index != _selected || now > _confirmWatch.Until)
            {
                _confirmWatch = (_selected, now + 4000);
                return;
            }
        }

        _confirmWatch = (-1, 0);
        Close();
        host.Replays.OpenFile(entry.Path);
    }

    /// <summary>
    /// Begins inline rename of the selected replay (refused if that file is currently open in standalone Replay Mode).
    /// </summary>
    void BeginRename()
    {
        if (SelectedEntry is not { } entry) return;
        if (IsCurrentlyOpen(entry))
        {
            host.Replays.Say(Loc.Tr("Close this replay before modifying it."));
            return;
        }

        _searching = false;
        _renaming = entry.Metadata.Name;
        _renameFresh = true;
    }

    /// <summary>
    /// Persists the active inline rename to disk.
    /// </summary>
    void CommitRename()
    {
        if (_renaming is not { } name || SelectedEntry is not { } entry)
        {
            _renaming = null;
            return;
        }

        _renaming = null;
        if (host.Replays.RenameReplay(entry.Path, name)) Refresh();
    }

    /// <summary>
    /// Two-click deletion for the selected replay file and its thumbnail (refused if that file is currently open).
    /// </summary>
    void DeleteSelected()
    {
        if (SelectedEntry is not { } entry) return;
        if (IsCurrentlyOpen(entry))
        {
            host.Replays.Say(Loc.Tr("Close this replay before modifying it."));
            return;
        }

        long now = Environment.TickCount64;
        if (_confirmDelete.Index == _selected && now <= _confirmDelete.Until)
        {
            _confirmDelete = (-1, 0);
            if (_thumbs.Remove(entry.Path, out var thumb)) thumb.Dispose();
            if (host.Replays.DeleteReplay(entry.Path)) Refresh();
            return;
        }

        _confirmDelete = (_selected, now + 3500);
    }

    /// <summary>
    /// Closes the gallery and enters live-rewind Replay Mode from the rolling RAM buffer.
    /// </summary>
    void EnterLiveRewind()
    {
        Close();
        if (!host.Replays.EnterLiveRewind()) host.Replays.Say(Loc.Tr("Instant replay buffer is empty."));
    }

    /// <summary>
    /// Sets the gallery sort order and refreshes visible ordering.
    /// </summary>
    void SetSort(SortMode mode)
    {
        if (_sort == mode) return;

        _sort = mode;
        RebuildVisible(SelectedEntry?.Path);
    }

    #endregion

    #region Thumbnail cache

    /// <summary>
    /// Returns the cached GPU thumbnail for <paramref name="mrepPath"/> if decoded and uploaded; kicks off background decoding or GPU upload when
    /// needed.
    /// </summary>
    SampledTexture? GetThumbnail(IGpuContext gpu, string mrepPath)
    {
        string pngPath = ReplayHost.ThumbnailPathOf(mrepPath);
        if (!File.Exists(pngPath)) return null;

        DateTime modified;
        try
        {
            modified = File.GetLastWriteTimeUtc(pngPath);
        }
        catch (IOException)
        {
            return null;
        }

        if (!_thumbs.TryGetValue(mrepPath, out var entry))
        {
            entry = new ThumbEntry();
            _thumbs[mrepPath] = entry;
        }

        entry.LastUsed = _drawFrame;

        if (entry.ModifiedUtc != modified)
        {
            entry.Dispose();
            entry.ModifiedUtc = modified;
            entry.DecodeTask = Task.Run(() => DecodeThumb(pngPath));
        }

        if (entry.DecodeTask is { IsCompleted: true } task)
        {
            entry.DecodeTask = null;
            if (task.IsCompletedSuccessfully && task.Result is { Width: > 0, Height: > 0 } image)
                UploadThumb(gpu, entry, image);
        }

        return entry.Sampled;
    }

    /// <summary>
    /// Decodes a thumbnail PNG from disk on a worker thread.
    /// </summary>
    static RgbaImage? DecodeThumb(string pngPath)
    {
        try
        {
            return TextureLoader.LoadImage(File.ReadAllBytes(pngPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Uploads <paramref name="image"/> onto <paramref name="gpu"/> and stores the sampled handle on <paramref name="entry"/>.
    /// </summary>
    void UploadThumb(IGpuContext gpu, ThumbEntry entry, RgbaImage image)
    {
        EvictOldThumbs();
        using var upload = gpu.Uploads.Begin();
        var tex = upload.Create(new TextureDesc(InternalFormat.Rgba8, image.Width, image.Height, 1,
            Use: TextureUse.Sampled | TextureUse.TransferDst, Name: "ReplayThumb"));
        upload.Write(tex, 0, 0, new PixelRect(0, 0, (uint)image.Width, (uint)image.Height), image.Pixels);

        var sampled = new SampledTexture(
            gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)),
            tex.View());

        entry.Texture = tex;
        entry.Sampled = sampled;
        entry.Width = image.Width;
        entry.Height = image.Height;
    }

    /// <summary>
    /// Evicts the oldest thumbnail textures if the cache exceeds <see cref="MaxCachedThumbs"/>.
    /// </summary>
    void EvictOldThumbs()
    {
        if (_thumbs.Count < MaxCachedThumbs) return;

        string? oldestKey = null;
        long oldestUse = long.MaxValue;
        foreach (var (key, entry) in _thumbs)
        {
            if (entry.Texture is not null && entry.LastUsed < oldestUse)
            {
                oldestUse = entry.LastUsed;
                oldestKey = key;
            }
        }

        if (oldestKey is not null && _thumbs.Remove(oldestKey, out var evicted)) evicted.Dispose();
    }

    /// <summary>
    /// Disposes and clears all cached thumbnail textures.
    /// </summary>
    void ClearThumbs()
    {
        foreach (var entry in _thumbs.Values) entry.Dispose();
        _thumbs.Clear();
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the modal Replay Gallery chrome and its 16:9 thumbnail images.
    /// </summary>
    public void Draw(DebugOverlay o, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        if (!IsOpen || host.Player.UiTextures is not { } textures) return;

        int thumbVersion = host.Replays.ThumbnailVersion;
        if (thumbVersion != _seenThumbVersion)
        {
            _seenThumbVersion = thumbVersion;
            Refresh();
        }

        _drawFrame++;
        _hits.Clear();
        _controls.Clear();
        _thumbDraws.Clear();
        _meitou = host.Player.UiMode == UiMode.Meitou;
        _onPaperInk = PaperInk.On(host.Player);
        _art.Ensure(textures, _meitou, host.Player.UiAtlas);
        _scale = Math.Max(0.6f, Math.Min(height / 900f, width / 1280f));

        // Dim backdrop.
        Fill(new(0, 0, width, height), new(0, 0, 0, 0.60f));

        float w = Math.Min(DialogWidth, width / _scale - 48);
        float h = Math.Min(DialogHeight, height / _scale - 48);
        float left = (width / _scale - w) / 2;
        float top = (height / _scale - h) / 2;
        Surface(R(left, top, w, h), "window");

        float x = left + Pad;
        float inner = w - 2 * Pad;
        DrawHeader(x, top + 14, inner);
        DrawToolbar(x, top + 54, inner);

        float bodyTop = top + 96;
        float bodyHeight = h - 112;
        float inspectorW = Math.Min(InspectorWidth, inner * 0.34f);
        float gridW = inner - inspectorW - ColumnGap;
        DrawGrid(o.Gpu, x, bodyTop, gridW, bodyHeight);
        DrawInspector(o.Gpu, x + gridW + ColumnGap, bodyTop, inspectorW, bodyHeight);

        FlushChrome(o, width, height, pass);
        FlushThumbnails(o, width, height, pass);
    }

    /// <summary>
    /// Draws the gallery title, summary count, and live-session / folder / close buttons.
    /// </summary>
    void DrawHeader(float x, float y, float width)
    {
        Text("Replays", R(x, y, 140, 28), 18, SettingsCanvas.LightInk);

        long totalBytes = 0;
        for (int i = 0; i < _allEntries.Count; i++) totalBytes += _allEntries[i].SizeBytes;
        string summary = _allEntries.Count > 0
            ? $"{Loc.Tr("{1} clips", _allEntries.Count)}  ·  {FormatSize(totalBytes)}"
            : Loc.Tr("No replays saved yet.");
        Text(summary, R(x + 110, y + 3, 280, 24), 12, SettingsCanvas.MainInk, translate: false);

        float rx = x + width;
        rx -= 76;
        Button("Close", R(rx, y, 76, 28), Close);
        rx -= 8 + 108;
        Button("Open folder", R(rx, y, 108, 28), host.Replays.OpenFolder);

        bool inLiveWorld = !host.TitleScreen.TitleVisible && !host.Transitions.Covered && !host.Replays.InReplay;
        if (inLiveWorld)
        {
            if (host.Replays.BufferedFrameCount >= 2)
            {
                rx -= 8 + 108;
                Button("Rewind live", R(rx, y, 108, 28), EnterLiveRewind, primary: true);
                rx -= 8 + 90;
                Button("Save clip", R(rx, y, 90, 28), () =>
                {
                    if (host.Replays.SaveInstantReplay() is not null) Refresh();
                });
            }

            rx -= 8 + 94;
            bool rec = host.Replays.IsRecording;
            Button(rec ? "Stop" : "Record", R(rx, y, 94, 28), () =>
            {
                host.Replays.ToggleRecording();
                Refresh();
            }, selected: rec);
        }
    }

    /// <summary>
    /// Draws the search input and sort order buttons.
    /// </summary>
    void DrawToolbar(float x, float y, float width)
    {
        float searchW = Math.Min(320, width * 0.42f);
        var box = R(x, y, searchW, 28);
        bool hovered = box.Contains(_pointer.X, _pointer.Y);
        Fill(box, new(0.06f, 0.05f, 0.05f, 0.92f));
        DrawRim(box, _searching ? SettingsCanvas.Brass : hovered ? SettingsCanvas.MainInk with { W = 0.55f } : RimInk);

        string shown = _search.Length > 0
            ? (_searching ? _search + "|" : _search)
            : (_searching ? "|" : Loc.Tr("Search replays..."));
        var ink = _search.Length > 0 || _searching ? SettingsCanvas.LightInk : SettingsCanvas.MutedInk;
        Text(shown, new(box.X + 8 * _scale, box.Y, box.Width - 32 * _scale, box.Height), 13, ink, translate: false);
        _hits.Add(new Hit(box, () =>
        {
            _renaming = null;
            _searching = true;
        }));

        if (_search.Length > 0)
        {
            var clearR = R(x + searchW - 24, y + 3, 22, 22);
            Button("x", clearR, () =>
            {
                _search = "";
                RebuildVisible(SelectedEntry?.Path);
            }, translate: false);
        }

        // Sort buttons on the right of the toolbar.
        float rx = x + width;
        rx -= 76;
        Button("Name", R(rx, y, 76, 28), () => SetSort(SortMode.Name), selected: _sort == SortMode.Name);
        rx -= 6 + 86;
        Button("Longest", R(rx, y, 86, 28), () => SetSort(SortMode.Longest), selected: _sort == SortMode.Longest);
        rx -= 6 + 82;
        Button("Newest", R(rx, y, 82, 28), () => SetSort(SortMode.Newest), selected: _sort == SortMode.Newest);
    }

    /// <summary>
    /// Draws the scrollable 3-column thumbnail card grid.
    /// </summary>
    void DrawGrid(IGpuContext gpu, float x, float y, float width, float height)
    {
        var panel = R(x, y, width, height);
        Fill(panel, new(0.05f, 0.04f, 0.04f, 0.65f));
        DrawRim(panel, RimInk);

        if (_visible.Count == 0)
        {
            string msg = _allEntries.Count == 0
                ? Loc.Tr("No replays saved yet. Start recording or save an instant-replay clip from a live game.")
                : Loc.Tr("No matching replays.");
            Text(msg, R(x + 24, y + height * 0.4f, width - 48, 48), 14, SettingsCanvas.MainInk, "Center", translate: false);
            return;
        }

        const float cardGap = 10f, innerPad = 10f, scrollBarW = 8f;
        bool hasScroll = TotalRows > GridVisibleRows;
        float contentW = width - 2 * innerPad - (hasScroll ? scrollBarW + 6f : 0f);
        float contentH = height - 2 * innerPad;
        float cardW = (contentW - cardGap * (GridColumns - 1)) / GridColumns;
        float cardH = (contentH - cardGap * (GridVisibleRows - 1)) / GridVisibleRows;

        for (int row = 0; row < GridVisibleRows; row++)
        {
            int gridRow = _scrollRow + row;
            for (int col = 0; col < GridColumns; col++)
            {
                int idx = gridRow * GridColumns + col;
                if (idx >= _visible.Count) break;

                float cx = x + innerPad + col * (cardW + cardGap);
                float cy = y + innerPad + row * (cardH + cardGap);
                DrawCard(gpu, idx, _visible[idx], cx, cy, cardW, cardH);
            }
        }

        if (hasScroll) DrawScrollBar(x + width - innerPad - scrollBarW, y + innerPad, scrollBarW, contentH);
    }

    /// <summary>
    /// Draws one replay card with its 16:9 thumbnail frame and metadata footer.
    /// </summary>
    void DrawCard(IGpuContext gpu, int index, ReplayEntry entry, float x, float y, float w, float h)
    {
        var card = R(x, y, w, h);
        bool selected = index == _selected;
        bool hovered = card.Contains(_pointer.X, _pointer.Y);

        var fill = selected ? new Vector4(0.24f, 0.19f, 0.13f, 0.94f)
            : hovered ? new Vector4(0.16f, 0.13f, 0.10f, 0.85f)
            : new Vector4(0.09f, 0.08f, 0.07f, 0.88f);
        var rim = selected ? SettingsCanvas.Brass
            : hovered ? SettingsCanvas.MainInk with { W = 0.55f }
            : RimInk;
        Fill(card, fill);
        DrawRim(card, rim);

        // 16:9 thumbnail area at the top of the card.
        const float pad = 6f;
        float thumbW = w - 2 * pad;
        float thumbH = Math.Min(thumbW * 9f / 16f, h - 68f);
        var thumbRect = R(x + pad, y + pad, thumbW, thumbH);
        Fill(thumbRect, new(0.04f, 0.03f, 0.03f, 0.96f));
        DrawRim(thumbRect, RimInk);

        if (GetThumbnail(gpu, entry.Path) is { } sampled)
        {
            var innerThumb = new UiRect(thumbRect.X + _scale, thumbRect.Y + _scale,
                MathF.Max(1, thumbRect.Width - 2 * _scale), MathF.Max(1, thumbRect.Height - 2 * _scale));
            _thumbDraws.Add(new ThumbDraw(sampled, innerThumb));
        }
        else
        {
            Text("No preview", thumbRect, 11, SettingsCanvas.MutedInk, "Center");
        }

        // Card metadata footer beneath the thumbnail.
        var m = entry.Metadata;
        float infoY = y + pad + thumbH + 6f;
        Text(Truncate(m.Name, 24), R(x + pad + 2, infoY, thumbW - 4, 20), 13,
            selected || hovered ? SettingsCanvas.LightInk : SettingsCanvas.MainInk, translate: false);

        string dur = ReplayHost.FormatTime(m.DurationSeconds, tenths: true);
        string date = m.CreatedUtc.ToLocalTime().ToString("MMM dd HH:mm", CultureInfo.InvariantCulture);
        string line2 = m.Multiplayer ? $"{dur}  ·  MP  ·  {date}" : $"{dur}  ·  {date}";
        Text(line2, R(x + pad + 2, infoY + 20, thumbW - 4, 18), 11, SettingsCanvas.Brass, translate: false);

        string line3 = $"{Loc.Tr("{1} chars", m.CharacterCount)}  ·  {FormatSize(entry.SizeBytes)}";
        Text(line3, R(x + pad + 2, infoY + 38, thumbW - 4, 18), 11, SettingsCanvas.MutedInk, translate: false);

        int captured = index;
        _hits.Add(new Hit(card, () => ClickCard(captured)));
    }

    /// <summary>
    /// Draws a compact vertical scrollbar beside the card grid.
    /// </summary>
    void DrawScrollBar(float x, float y, float w, float h)
    {
        var track = R(x, y, w, h);
        Fill(track, new(0.08f, 0.07f, 0.06f, 0.8f));

        int total = TotalRows;
        int maxScroll = Math.Max(1, total - GridVisibleRows);
        float thumbH = MathF.Max(24 * _scale, track.Height * GridVisibleRows / total);
        float travel = MathF.Max(0, track.Height - thumbH);
        float ty = track.Y + travel * _scrollRow / maxScroll;
        Fill(new(track.X + _scale, ty, MathF.Max(2, track.Width - 2 * _scale), thumbH), SettingsCanvas.Brass with { W = 0.7f });
    }

    /// <summary>
    /// Draws the right-hand inspector panel with large 16:9 preview, full metadata table, inline rename, and management actions.
    /// </summary>
    void DrawInspector(IGpuContext gpu, float x, float y, float width, float height)
    {
        var panel = R(x, y, width, height);
        Fill(panel, new(0.07f, 0.06f, 0.05f, 0.78f));
        DrawRim(panel, RimInk);

        if (SelectedEntry is not { } entry)
        {
            Text("No replays saved yet.", R(x + 16, y + height * 0.45f, width - 32, 28), 13, SettingsCanvas.MutedInk, "Center");
            return;
        }

        const float pad = 12f;
        float ix = x + pad;
        float iw = width - 2 * pad;
        float curY = y + pad;

        // Large 16:9 preview thumbnail.
        float previewH = iw * 9f / 16f;
        var previewR = R(ix, curY, iw, previewH);
        Fill(previewR, new(0.04f, 0.03f, 0.03f, 0.96f));
        DrawRim(previewR, RimInk);

        if (GetThumbnail(gpu, entry.Path) is { } sampled)
        {
            var innerPreview = new UiRect(previewR.X + _scale, previewR.Y + _scale,
                MathF.Max(1, previewR.Width - 2 * _scale), MathF.Max(1, previewR.Height - 2 * _scale));
            _thumbDraws.Add(new ThumbDraw(sampled, innerPreview));
        }
        else
        {
            Text("No preview", previewR, 12, SettingsCanvas.MutedInk, "Center");
        }

        curY += previewH + 12f;

        // Clip title or inline rename box.
        if (_renaming is not null)
        {
            var box = R(ix, curY, iw, 28);
            Fill(box, new(0.04f, 0.03f, 0.03f, 0.95f));
            DrawRim(box, SettingsCanvas.Brass);
            Text(_renaming + "|", new(box.X + 8 * _scale, box.Y, box.Width - 16 * _scale, box.Height), 13,
                SettingsCanvas.LightInk, translate: false);
            curY += 34f;

            float half = (iw - 8) / 2;
            Button("OK", R(ix, curY, half, 26), CommitRename, primary: true);
            Button("Cancel", R(ix + half + 8, curY, half, 26), () => _renaming = null);
            curY += 34f;
        }
        else
        {
            Text(Truncate(entry.Metadata.Name, 30), R(ix, curY, iw, 24), 16, SettingsCanvas.LightInk, translate: false);
            curY += 30f;
        }

        // Metadata key/value rows.
        var m = entry.Metadata;
        string recorded = m.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        string duration = $"{ReplayHost.FormatTime(m.DurationSeconds, tenths: true)} ({m.FrameCount}f)";
        string inGame = Loc.Tr("Day {1}  {2}", m.StartGameDay, FormatHour(m.StartHourOfDay));
        string mode = m.Multiplayer ? Loc.Tr("Multiplayer") : Loc.Tr("Single-player");

        MetaRow("Recorded", recorded, ix, ref curY, iw);
        MetaRow("Duration", duration, ix, ref curY, iw);
        MetaRow("In-game", inGame, ix, ref curY, iw);
        MetaRow("Characters", m.CharacterCount.ToString(CultureInfo.InvariantCulture), ix, ref curY, iw);
        MetaRow("Mode", mode, ix, ref curY, iw);
        MetaRow("File size", FormatSize(entry.SizeBytes), ix, ref curY, iw);

        // Bottom-anchored actions: Watch (primary) + Rename & Delete row.
        float actionBottom = y + height - pad;
        float row2Y = actionBottom - 28f;
        float halfBtn = (iw - 8) / 2;
        Button("Rename", R(ix, row2Y, halfBtn, 28), BeginRename);

        bool confirm = _confirmDelete.Index == _selected && Environment.TickCount64 <= _confirmDelete.Until;
        Button(confirm ? "Confirm delete?" : "Delete", R(ix + halfBtn + 8, row2Y, halfBtn, 28), DeleteSelected, selected: confirm);

        float watchY = row2Y - 38f;
        bool confirmWatch = WatchLeavesLiveGame && _confirmWatch.Index == _selected && Environment.TickCount64 <= _confirmWatch.Until;
        bool inMp = host.Replica is not null || host.ServerHub is not null;
        if (confirmWatch)
        {
            string warn = inMp ? "You will leave the multiplayer server." : "Unsaved progress will be lost.";
            Text(warn, R(ix, watchY - 22f, iw, 18f), 11, SettingsCanvas.Brass, "Center");
        }

        string watchLabel = confirmWatch
            ? (inMp ? "Disconnect & watch?" : "Leave game & watch?")
            : "Watch";
        Button(watchLabel, R(ix, watchY, iw, 32), WatchSelected, primary: !confirmWatch, selected: confirmWatch);
    }

    /// <summary>
    /// Draws one label/value metadata row inside the inspector panel.
    /// </summary>
    void MetaRow(string label, string value, float x, ref float y, float width)
    {
        Text(label, R(x, y, width * 0.42f, 20), 12, SettingsCanvas.MutedInk);
        Text(value, R(x + width * 0.42f, y, width * 0.58f, 20), 12, SettingsCanvas.MainInk, "Right VCenter", translate: false);
        y += 22f;
    }

    /// <summary>
    /// Flushes UI chrome controls through either the native Meitou composer or the legacy settings painter.
    /// </summary>
    void FlushChrome(DebugOverlay o, int width, int height, DebugOverlay.OverlayPass? pass)
    {
        if (_controls.Count == 0) return;

        if (host.Player.NativeMeitouHud)
        {
            pass?.Flush();
            host.Player.HudComposer!.DrawControlSlice(host.Player, o.Target, width, height, _controls, _pointer, null, 0f,
                beginFrame: true, resetEditBoxes: true);
        }
        else
        {
            host.Player.SettingsPainter?.Draw(_controls, width, height, _pointer, null, pass: pass);
        }
    }

    /// <summary>
    /// Draws all queued 16:9 thumbnail images over their card and inspector frames.
    /// </summary>
    void FlushThumbnails(DebugOverlay o, int width, int height, DebugOverlay.OverlayPass? pass)
    {
        if (_thumbDraws.Count == 0) return;

        for (int i = 0; i < _thumbDraws.Count; i++)
        {
            var draw = _thumbDraws[i];
            var r = draw.Rect;
            o.Image(draw.Sampled, new Vector4(r.X, r.Y, r.X + r.Width, r.Y + r.Height), new Vector4(0f, 0f, 1f, 1f), Vector4.One);
            o.Flush(width, height, null, pass);
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Formats a byte count cleanly as KB or MB.
    /// </summary>
    static string FormatSize(long bytes) => bytes >= 1024 * 1024
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB")
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, bytes / 1024)} KB");

    /// <summary>
    /// Formats an in-game hour of day as <c>HH:MM</c>.
    /// </summary>
    static string FormatHour(double hourOfDay)
    {
        double wrapped = ((hourOfDay % 24) + 24) % 24;
        int h = Math.Min(23, (int)wrapped);
        int m = Math.Min(59, (int)((wrapped - h) * 60));
        return string.Create(CultureInfo.InvariantCulture, $"{h:00}:{m:00}");
    }

    /// <summary>
    /// Truncates <paramref name="text"/> to <paramref name="max"/> characters with an ellipsis.
    /// </summary>
    static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    /// <summary>
    /// Draws a 1px border rim around <paramref name="r"/>.
    /// </summary>
    void DrawRim(UiRect r, Vector4 colour)
    {
        float line = MathF.Max(1, MathF.Round(_scale));
        Fill(r with { Height = line }, colour);
        Fill(r with { Y = r.Y + r.Height - line, Height = line }, colour);
        Fill(r with { Width = line }, colour);
        Fill(r with { X = r.X + r.Width - line, Width = line }, colour);
    }

    /// <summary>
    /// Scales logical units into rounded pixel coordinates.
    /// </summary>
    UiRect R(float x, float y, float w, float h) =>
        new(MathF.Round(x * _scale), MathF.Round(y * _scale), MathF.Round(w * _scale), MathF.Round(h * _scale));

    /// <summary>
    /// Emits a clickable button control and records its hit area.
    /// </summary>
    void Button(string label, UiRect at, Action action, bool primary = false, bool selected = false, bool translate = true)
    {
        bool hovered = at.Contains(_pointer.X, _pointer.Y);
        bool pressed = hovered && _down;
        var drawn = at with { Y = at.Y + (pressed ? _scale : 0) };
        Surface(drawn, primary ? "primary" : "button", selected || pressed, hovered && !selected);

        var ink = primary && _meitou ? _onPaperInk
            : hovered || selected ? SettingsCanvas.LightInk
            : SettingsCanvas.MainInk;
        Text(label, new(drawn.X + 6 * _scale, drawn.Y, drawn.Width - 12 * _scale, drawn.Height), primary ? 14 : 13, ink, "Center", translate);
        _hits.Add(new Hit(at, action));
    }

    /// <summary>
    /// Emits a themed surface matching the active UI mode.
    /// </summary>
    void Surface(UiRect at, string kind, bool selected = false, bool hover = false)
    {
        bool window = kind == "window";
        if (_meitou)
        {
            string texture = kind switch
            {
                "window" => "window",
                "primary" => hover ? "paper-hover" : "paper",
                _ => selected ? "button-selected" : hover ? "button-hover" : "button",
            };
            float margin = window ? 16 * _scale : 0;
            var properties = new Dictionary<string, string>
            {
                ["ImageTexture"] = SettingsMenuArt.SurfacePrefix + texture,
                ["ImageBorder"] = window ? SettingsMenuArt.WindowBorder.ToString(CultureInfo.InvariantCulture) : "12",
                ["ImageBorderScale"] = (window ? _scale / SettingsMenuArt.WindowDensity : _scale).ToString(CultureInfo.InvariantCulture),
            };
            var area = new UiRect(at.X - margin, at.Y - margin, at.Width + margin * 2, at.Height + margin * 2);
            _controls.Add(new("replays-surface", "ImageBox", area, "", "", "", true, properties, Vector4.Zero, Pickable: false));
        }
        else
        {
            string skin = window ? "Kenshi_GenericWindowSkin"
                : kind == "primary" ? "Kenshi_GenericTextBoxSkin"
                : "Kenshi_Button1Skin";
            string state = selected ? "pushed" : hover ? "highlighted" : "normal";
            _controls.Add(new("replays-surface", "Panel", at, "", "", skin, true, new Dictionary<string, string> { ["State"] = state },
                window ? new(0.12f, 0.11f, 0.09f, 1) : Vector4.Zero, Pickable: false));
        }
    }

    /// <summary>
    /// Emits a flat colored rectangle.
    /// </summary>
    void Fill(UiRect at, Vector4 colour) => ControlShapes.Fill(_controls, at, colour);

    /// <summary>
    /// Emits a text label.
    /// </summary>
    void Text(string caption, UiRect at, float size, Vector4 colour, string align = "Left VCenter", bool translate = true)
    {
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = align,
            ["FontName"] = "Kenshi_StandardFont",
            ["FontPixels"] = ((int)MathF.Round(size * _scale)).ToString(CultureInfo.InvariantCulture),
        };
        _controls.Add(new("replays-text", "TextBox", at, translate ? Loc.Tr(caption) : caption, "", "", true, properties, Vector4.Zero, colour,
            Pickable: false, TextScale: size * _scale / 16));
    }

    #endregion
}
