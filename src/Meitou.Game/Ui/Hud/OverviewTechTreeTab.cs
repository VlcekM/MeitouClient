using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 2 (RESEARCH): full interactive node-based tech tree with dynamic category filters, Tier I..VI drafting-board columns,
/// orthogonal stepped dependency lines with hover lineage highlighting, pan &amp; zoom, live draggable Research Queue, and a worn-parchment
/// Research Dossier card.
/// </summary>
internal sealed class OverviewTechTreeTab
{
    #region Types & Constants

    /// <summary>
    /// Positioned tech tree node in unscaled graph coordinates.
    /// </summary>
    readonly record struct LayoutNode(int NodeIndex, int Column, int Row, UiRect GraphRect);

    /// <summary>
    /// Cached DAG layout for the currently filtered category and search query.
    /// </summary>
    sealed class TreeLayout
    {
        public IReadOnlyList<ResearchTreeNode> SourceTree = [];
        public string? Category;
        public string Search = "";
        public bool ShowThumbnails;
        public bool HideCompleted;
        public readonly List<LayoutNode> Nodes = [];
        public readonly Dictionary<string, int> ById = new(StringComparer.Ordinal);
        public readonly List<(int From, int To)> Edges = [];
        public readonly List<(int Column, float X, int MinLevel, int MaxLevel)> Columns = [];
        public float GraphWidth;
        public float GraphHeight;
    }

    /// <summary>
    /// Sentinel category key for modded research records with an empty or whitespace category.
    /// </summary>
    const string UncategorizedKey = "\0uncategorized";

    /// <summary>
    /// Widget IDs for the top-bar live search box and its clear button.
    /// </summary>
    static readonly ulong IdSearchBox = KitMotion.Id(0x7804u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x7805u);

    /// <summary>
    /// High-contrast green ink for completed research statuses, unlock summaries, and held costs on dark cards.
    /// </summary>
    static readonly Vector4 CompletedInk = UiTokens.Hex(0xd4f2a2);

    /// <summary>
    /// High-contrast coral-red ink for blocked research statuses and missing costs on dark cards.
    /// </summary>
    static readonly Vector4 BlockedInk = UiTokens.Hex(0xffa08c);

    /// <summary>
    /// Node card dimensions and spacing in graph units (with thumbnails vs compact text-only).
    /// </summary>
    const float FullNodeW = 224f, FullNodeH = 74f, CompactNodeW = 204f, CompactNodeH = 56f;
    const float ColGap = 38f, RowGap = 12f, GraphPadX = 20f, GraphPadY = 44f;

    /// <summary>
    /// Minimum and maximum tree canvas zoom levels.
    /// </summary>
    const float MinZoom = 0.45f, MaxZoom = 1.35f;

    /// <summary>
    /// Active node card width and height in graph units for the current thumbnail mode.
    /// </summary>
    float ActiveNodeW => _showThumbnails ? FullNodeW : CompactNodeW;
    float ActiveNodeH => _showThumbnails ? FullNodeH : CompactNodeH;

    #endregion

    #region Fields

    /// <summary>
    /// Cached graph layout for the active category and snapshot tree.
    /// </summary>
    readonly TreeLayout _layout = new();

    /// <summary>
    /// Active category filter (null = All categories, <see cref="UncategorizedKey"/> = blank-category mod research).
    /// </summary>
    string? _category;

    /// <summary>
    /// Whether the default initial category has been picked once.
    /// </summary>
    bool _categoryInitialized;

    /// <summary>
    /// True when showing the classic list layout instead of the node-based tech tree canvas.
    /// </summary>
    bool _listView;

    /// <summary>
    /// True when showing unlock thumbnail icons on tree nodes and list rows; false for the cleaner compact text-only cards.
    /// </summary>
    bool _showThumbnails;

    /// <summary>
    /// True when showing the <c>Lx</c> tech-level badge on tree node cards (default off).
    /// </summary>
    bool _showTechLevels;

    /// <summary>
    /// True when completed research is filtered out of the Tree and List views (default off).
    /// </summary>
    bool _hideCompleted;

    /// <summary>
    /// Horizontal scroll offset (px) for the top category pill rail in tree view.
    /// </summary>
    float _catScroll;

    /// <summary>
    /// Focused (selected/clicked) research node ID shown in the dossier when not hovering another node.
    /// </summary>
    string? _selectedId;

    /// <summary>
    /// Hovered research node ID during the current frame.
    /// </summary>
    string? _hoveredId;

    /// <summary>
    /// Graph pan offset in graph units and zoom factor.
    /// </summary>
    Vector2 _pan = new(16f, 16f);
    float _zoom = 0.92f;

    /// <summary>
    /// True when the canvas should auto-fit the current layout on the next draw.
    /// </summary>
    bool _needsFit = true;

    /// <summary>
    /// Pending node ID to pan-center onto after switching categories or clicking a prerequisite/queue link.
    /// </summary>
    string? _centerOnId;

    /// <summary>
    /// Active canvas pan drag last pointer position (null when not dragging), initial press position, and whether the drag exceeded the click
    /// threshold (so panning from a node never triggers a click or queues research).
    /// </summary>
    Vector2? _panLast;
    Vector2 _panStart;
    bool _panDragged;

    /// <summary>
    /// Where the left button went down on the canvas away from every node, while it has not moved past the drag threshold (null otherwise): a
    /// release there clears the selection (<see cref="DeselectOnEmptyClick"/>).
    /// </summary>
    Vector2? _emptyPressAt;

    /// <summary>
    /// The research queue's drag-to-reorder, its rows keyed by research. A player has one research queue, so its owner never changes.
    /// </summary>
    readonly QueueRowDrag<int, string> _queueDrag = new(StringComparer.Ordinal);

    /// <summary>
    /// The research queue's ids, the drag's row keys (refilled each frame).
    /// </summary>
    readonly List<string> _queueIds = [];

    /// <summary>
    /// Live search query filtering research names, categories, and unlocked buildings/items across all categories.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Normalized search key from the previous frame, used to detect query changes and trigger auto-fit.
    /// </summary>
    string _lastSearch = "";

    /// <summary>
    /// Category active before the current search began, restored when the search is cleared unless the player picked a category while searching.
    /// </summary>
    string? _categoryBeforeSearch;

    /// <summary>
    /// True when the player explicitly selected a category pill or list category while a search query was active.
    /// </summary>
    bool _categoryPickedDuringSearch;

    /// <summary>
    /// Ancestor and descendant node sets for the currently highlighted node (reused across frames).
    /// </summary>
    readonly HashSet<int> _upstream = [];
    readonly HashSet<int> _downstream = [];

    #endregion

    #region Entry Point

    /// <summary>
    /// Ends inline editing of the tech tree search box when the Overview window closes or switches to another tab.
    /// </summary>
    public void CancelEdit(KitInput input)
    {
        if (input.EditingId == IdSearchBox) input.CancelEdit();
    }

    /// <summary>
    /// Draws the node-based Research Tech Tree tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var research = player.Session.CurrentSnapshot.Research;
        var tree = research.Tree;
        var categories = CollectCategories(tree);

        float topH = 30f * s;
        float topGap = 8f * s;
        var topR = new UiRect(r.X, r.Y, r.Width, topH);
        var bodyR = new UiRect(r.X, topR.Y + topH + topGap, r.Width, MathF.Max(120f, r.Height - topH - topGap));

        // Draw search box first so query edits update filtering, category pills, layout, and dossier on the same frame.
        float searchW = Math.Clamp(topR.Width * 0.20f, 175f * s, 224f * s);
        var searchR = new UiRect(topR.X, topR.Y, searchW, topR.Height);
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, IdSearchBox, IdSearchClear, searchR, _search, Loc.Tr("Search research..."), s);

        var (terms, visibleCategories, matchCount) = ReconcileSearchAndCategory(tree, categories);
        bool searching = terms.Length > 0;

        DrawTopControls(canvas, visibleCategories, searchR, searching, matchCount, topR, s);

        if (!_listView) EnsureLayout(tree, _category, _lastSearch, terms);

        float sideGap = 10f * s;
        float sideW = Math.Clamp(bodyR.Width * 0.29f, 280f * s, 340f * s);
        var canvasR = new UiRect(bodyR.X, bodyR.Y, bodyR.Width - sideW - sideGap, bodyR.Height);
        var sideR = new UiRect(canvasR.X + canvasR.Width + sideGap, bodyR.Y, sideW, bodyR.Height);

        if (!_listView && _needsFit)
        {
            FitGraph(canvasR, s);
            _needsFit = false;
        }

        if (!_listView && _centerOnId is { } focusId)
        {
            CenterOnNode(focusId, canvasR, s);
            _centerOnId = null;
        }

        _hoveredId = null;
        if (_listView) DrawListView(canvas, player, research, visibleCategories, terms, canvasR, s);
        else DrawTreeCanvas(canvas, player, research, searching, canvasR, s);

        DrawSidebar(canvas, player, research, terms, sideR, s);
    }

    /// <summary>
    /// Updates search-to-category transitions (searching across all categories by default, restoring the prior category on clear), filters the
    /// visible category list to categories with matches while searching, and counts visible matches.
    /// </summary>
    (string[] Terms, List<string> VisibleCategories, int MatchCount) ReconcileSearchAndCategory(
        IReadOnlyList<ResearchTreeNode> tree, List<string> categories)
    {
        if (!_categoryInitialized && categories.Count > 0)
        {
            _categoryInitialized = true;
            _category = categories.Contains("core", StringComparer.OrdinalIgnoreCase)
                ? categories.First(c => c.Equals("core", StringComparison.OrdinalIgnoreCase))
                : categories[0];
            _needsFit = true;
        }

        var terms = ParseSearchTerms(_search);
        string normalized = terms.Length == 0 ? "" : string.Join(' ', terms).ToLowerInvariant();
        bool wasSearching = _lastSearch.Length > 0;
        bool searching = terms.Length > 0;

        if (searching && !wasSearching)
        {
            _categoryBeforeSearch = _category;
            _categoryPickedDuringSearch = false;
            _category = null;
        }
        else if (!searching && wasSearching)
        {
            if (!_categoryPickedDuringSearch) _category = _categoryBeforeSearch;
            _categoryPickedDuringSearch = false;
        }

        if (!string.Equals(normalized, _lastSearch, StringComparison.Ordinal))
        {
            _lastSearch = normalized;
            _needsFit = true;
            _catScroll = 0f;
        }

        var visibleCategories = searching ? CollectMatchingCategories(tree, categories, terms) : categories;

        if (searching)
        {
            if (_category is not null && !visibleCategories.Contains(_category, StringComparer.Ordinal))
            {
                _category = null;
                _needsFit = true;
            }
        }
        else if (_category is not null && !categories.Contains(_category, StringComparer.Ordinal))
        {
            _category = categories.FirstOrDefault();
            _needsFit = true;
        }

        int matchCount = searching ? CountMatchingNodes(tree, _category, terms) : 0;
        return (terms, visibleCategories, matchCount);
    }

    #endregion

    #region Top Category & View Controls

    /// <summary>
    /// Draws the right-aligned view mode toggles (Tree / List, Thumbnails, Hide completed, Tech levels, and <c>Fit</c> / <c>-</c> / <c>+</c> zoom
    /// controls in tree view), the live search match counter, and the scrollable category filter pills (<c>All</c> + each matching category).
    /// </summary>
    void DrawTopControls(KitCanvas canvas, List<string> categories, UiRect searchR, bool searching, int matchCount, UiRect r, float s)
    {
        float gap = 5f * s;
        float iconBtnW = r.Height;
        float rightX = r.X + r.Width;

        // Rightmost pair: Tree view / List view icon buttons (matching Build Mode's view toggle).
        var listBtnR = new UiRect(rightX - iconBtnW, r.Y, iconBtnW, r.Height);
        var treeBtnR = new UiRect(listBtnR.X - gap - iconBtnW, r.Y, iconBtnW, r.Height);
        if (DrawViewModeButton(canvas, KitMotion.Id(0x7800u, 3), treeBtnR, mode: 0, selected: !_listView, Loc.Tr("Tree view"), s))
        {
            _listView = false;
            _needsFit = true;
        }

        if (DrawViewModeButton(canvas, KitMotion.Id(0x7800u, 4), listBtnR, mode: 1, selected: _listView, Loc.Tr("List view"), s))
            _listView = true;

        // Thumbnails toggle button (available in both Tree and List layouts).
        var thumbBtnR = new UiRect(treeBtnR.X - gap - iconBtnW, r.Y, iconBtnW, r.Height);
        if (DrawViewModeButton(canvas, KitMotion.Id(0x7800u, 5), thumbBtnR, mode: 2, selected: _showThumbnails, Loc.Tr("Thumbnails"), s))
        {
            _showThumbnails = !_showThumbnails;
            _needsFit = true;
        }

        // Hide completed toggle button (available in both Tree and List layouts).
        var hideBtnR = new UiRect(thumbBtnR.X - gap - iconBtnW, r.Y, iconBtnW, r.Height);
        if (DrawViewModeButton(canvas, KitMotion.Id(0x7800u, 7), hideBtnR, mode: 4, selected: _hideCompleted, Loc.Tr("Hide completed"), s))
        {
            _hideCompleted = !_hideCompleted;
            _needsFit = true;
        }

        float leftEnd = hideBtnR.X - 10f * s;
        if (!_listView)
        {
            var lvlBtnR = new UiRect(hideBtnR.X - gap - iconBtnW, r.Y, iconBtnW, r.Height);
            if (DrawViewModeButton(canvas, KitMotion.Id(0x7800u, 6), lvlBtnR, mode: 3, selected: _showTechLevels, Loc.Tr("Tech levels"), s))
                _showTechLevels = !_showTechLevels;

            float zoomBtnW = 28f * s;
            float fitW = 46f * s;
            var zoomInR = new UiRect(lvlBtnR.X - gap * 2f - zoomBtnW, r.Y, zoomBtnW, r.Height);
            var zoomOutR = new UiRect(zoomInR.X - gap - zoomBtnW, r.Y, zoomBtnW, r.Height);
            var fitR = new UiRect(zoomOutR.X - gap - fitW, r.Y, fitW, r.Height);

            if (canvas.ForgedButton(KitMotion.Id(0x7800u, 0), fitR, Loc.Tr("Fit"), fontSize: 11f)) _needsFit = true;
            if (canvas.ForgedButton(KitMotion.Id(0x7800u, 1), zoomOutR, "-", fontSize: 13f, uppercase: false))
                _zoom = Math.Clamp(_zoom - 0.14f, MinZoom, MaxZoom);
            if (canvas.ForgedButton(KitMotion.Id(0x7800u, 2), zoomInR, "+", fontSize: 13f, uppercase: false))
                _zoom = Math.Clamp(_zoom + 0.14f, MinZoom, MaxZoom);

            leftEnd = fitR.X - 10f * s;
        }

        float railStart = searchR.X + searchR.Width + 8f * s;
        if (searching)
        {
            float countW = MathF.Min(78f * s, MathF.Max(0f, leftEnd - railStart));
            if (countW > 24f * s)
            {
                MeitouPanelHelpers.DrawMatchCount(canvas, new UiRect(railStart, r.Y, countW, r.Height), matchCount, s);
                railStart += countW + 8f * s;
            }
        }

        var railR = new UiRect(railStart, r.Y, MathF.Max(0f, leftEnd - railStart), r.Height);
        if (railR.Width < 24f * s) return;

        if (_listView)
        {
            string activeLabel = _category is null ? Loc.Tr("All") : CategoryDisplayName(_category);
            float ty = railR.Y + (railR.Height - canvas.Renderer.LineHeight(12f * s)) * 0.5f;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(activeLabel, railR.Width - 4f * s, 12f * s, 0.5f * s, uppercase: true),
                railR.X + 4f * s, ty, 12f * s, canvas.Tokens.BrassLight, 0.5f * s, uppercase: true);
            return;
        }

        if (searching && categories.Count == 0) return;

        DrawCategoryPillRail(canvas, categories, searching, railR, gap, s);
    }

    /// <summary>
    /// Draws the horizontally scrollable category filter pill strip with <c>&lt;</c>/<c>&gt;</c> nudge buttons when mod packs overflow the bar.
    /// </summary>
    void DrawCategoryPillRail(KitCanvas canvas, List<string> categories, bool searching, UiRect railR, float gap, float s)
    {
        float padX = 10f * s;
        float chipPx = 11f * s;
        string allLbl = Loc.Tr("All");
        float allW = MathF.Max(42f * s, canvas.Renderer.MeasureText(allLbl, chipPx, 0.5f * s, uppercase: true) + padX * 2f);

        var pillWidths = new float[categories.Count];
        float totalW = allW;
        for (int i = 0; i < categories.Count; i++)
        {
            string label = CategoryDisplayName(categories[i]);
            pillWidths[i] = MathF.Max(54f * s, canvas.Renderer.MeasureText(label, chipPx, 0.5f * s, uppercase: true) + padX * 2f);
            totalW += gap + pillWidths[i];
        }

        bool overflow = totalW > railR.Width + 1f;
        var clipR = railR;
        if (overflow)
        {
            float navW = 20f * s;
            var leftBtnR = new UiRect(railR.X, railR.Y, navW, railR.Height);
            var rightBtnR = new UiRect(railR.X + railR.Width - navW, railR.Y, navW, railR.Height);
            clipR = new UiRect(leftBtnR.X + navW + 3f * s, railR.Y, MathF.Max(20f, railR.Width - (navW + 3f * s) * 2f), railR.Height);

            float maxScroll = MathF.Max(0f, totalW - clipR.Width);
            float wheel = canvas.Input.ConsumeWheel(railR);
            if (MathF.Abs(wheel) > 0.001f) _catScroll -= wheel * 90f * s;

            if (canvas.ForgedButton(KitMotion.Id(0x7808u, 0), leftBtnR, "<", disabled: _catScroll <= 0.5f, fontSize: 11f, uppercase: false))
                _catScroll -= MathF.Max(120f * s, clipR.Width * 0.45f);
            if (canvas.ForgedButton(KitMotion.Id(0x7808u, 1), rightBtnR, ">", disabled: _catScroll >= maxScroll - 0.5f, fontSize: 11f, uppercase: false))
                _catScroll += MathF.Max(120f * s, clipR.Width * 0.45f);

            _catScroll = Math.Clamp(_catScroll, 0f, maxScroll);
        }
        else
        {
            _catScroll = 0f;
        }

        canvas.Renderer.PushClip(clipR);
        float x = clipR.X - _catScroll;

        var allR = new UiRect(x, clipR.Y, allW, clipR.Height);
        if (allR.X + allR.Width >= clipR.X && allR.X <= clipR.X + clipR.Width
            && DrawCategoryPill(canvas, KitMotion.Id(0x7810u, 0), allR, clipR, allLbl, _category is null, s))
        {
            _category = null;
            _needsFit = true;
            if (searching) _categoryPickedDuringSearch = false;
        }

        x += allW + gap;
        for (int i = 0; i < categories.Count; i++)
        {
            string cat = categories[i];
            float w = pillWidths[i];
            var pillR = new UiRect(x, clipR.Y, w, clipR.Height);
            if (pillR.X + pillR.Width >= clipR.X && pillR.X <= clipR.X + clipR.Width)
            {
                bool selected = string.Equals(_category, cat, StringComparison.Ordinal);
                if (DrawCategoryPill(canvas, KitMotion.Id(0x7810u, i + 1), pillR, clipR, CategoryDisplayName(cat), selected, s))
                {
                    _category = cat;
                    _needsFit = true;
                    if (searching) _categoryPickedDuringSearch = true;
                }
            }

            x += w + gap;
        }

        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Draws a single category filter chip (parchment when active, forged button when inactive), clipped to <paramref name="clipR"/>.
    /// </summary>
    static bool DrawCategoryPill(KitCanvas canvas, ulong id, UiRect pillR, UiRect clipR, string label, bool selected, float s)
    {
        var hitR = pillR.Intersect(clipR);
        if (selected)
        {
            canvas.PaperCard(pillR, 4f, brightness: 1.02f, dropShadow: false);
            canvas.DrawCenteredText(label, pillR, 11f * s, canvas.Tokens.Secondary, 0.5f * s, uppercase: true);
            return hitR.Width > 0f && canvas.Input.Interact(id, hitR, focusable: true, silent: true).Clicked;
        }

        return canvas.ForgedButton(id, pillR, label, selected: false, fontSize: 11f);
    }

    /// <summary>
    /// Draws a compact forged icon toggle button: <c>mode 0</c> = tree graph, <c>mode 1</c> = classic list, <c>mode 2</c> = thumbnails,
    /// <c>mode 3</c> = tech-level (<c>L#</c>) badge, <c>mode 4</c> = hide completed.
    /// </summary>
    static bool DrawViewModeButton(KitCanvas canvas, ulong id, UiRect r, int mode, bool selected, string tooltip, float s)
    {
        var t = canvas.Tokens;
        var (clicked, hovered, _, drawR, textCol) = canvas.ForgedButtonFrame(id, r, selected: selected, danger: false, disabled: false,
            tooltip: tooltip);
        var col = selected ? t.BrassLight : hovered ? t.PaperLight : textCol;

        float cx = drawR.X + drawR.Width * 0.5f;
        float cy = drawR.Y + drawR.Height * 0.5f;
        if (mode == 0)
        {
            // Node-tree icon: left root box branching to two right child boxes.
            float bw = 4.6f * s, bh = 3.6f * s;
            float leftX = cx - 6.6f * s;
            float rightX = cx + 2.0f * s;
            float midX = cx - 0.2f * s;
            float topY = cy - 4.0f * s;
            float botY = cy + 4.0f * s;
            canvas.Renderer.Rect(new UiRect(leftX, cy - bh * 0.5f, bw, bh), col, 0.8f * s);
            canvas.Renderer.Rect(new UiRect(rightX, topY - bh * 0.5f, bw, bh), col, 0.8f * s);
            canvas.Renderer.Rect(new UiRect(rightX, botY - bh * 0.5f, bw, bh), col, 0.8f * s);
            canvas.Renderer.Line(new Vector2(leftX + bw, cy), new Vector2(midX, cy), 1.3f * s, col);
            canvas.Renderer.Line(new Vector2(midX, topY), new Vector2(midX, botY), 1.3f * s, col);
            canvas.Renderer.Line(new Vector2(midX, topY), new Vector2(rightX, topY), 1.3f * s, col);
            canvas.Renderer.Line(new Vector2(midX, botY), new Vector2(rightX, botY), 1.3f * s, col);
        }
        else if (mode == 1)
        {
            // Classic list icon: three dot + bar rows (matching MeitouBuildWindow).
            float left = cx - 6f * s;
            float dot = 2.4f * s;
            float barX = left + dot + 2.2f * s;
            float barW = 7.6f * s;
            float barH = 2.0f * s;
            for (int row = -1; row <= 1; row++)
            {
                float y = cy + row * 4.2f * s;
                canvas.Renderer.Rect(new UiRect(left, y - dot * 0.5f, dot, dot), col, 0.7f * s);
                canvas.Renderer.Rect(new UiRect(barX, y - barH * 0.5f, barW, barH), col, 0.7f * s);
            }
        }
        else if (mode == 2)
        {
            // Thumbnail picture-frame icon: framed rectangle with small sun dot and mountain peak.
            float fw = 12.4f * s, fh = 10.0f * s;
            var frameR = new UiRect(cx - fw * 0.5f, cy - fh * 0.5f, fw, fh);
            canvas.Renderer.Rect(frameR, Vector4.Zero, 1.2f * s, col, 1.3f * s);
            canvas.Renderer.Rect(new UiRect(frameR.X + 2.3f * s, frameR.Y + 2.1f * s, 2.2f * s, 2.2f * s), col, 1.1f * s);
            float baseY = frameR.Y + frameR.Height - 1.6f * s;
            canvas.Renderer.Triangle(
                new Vector2(frameR.X + 2.0f * s, baseY),
                new Vector2(frameR.X + 6.4f * s, frameR.Y + 4.4f * s),
                new Vector2(frameR.X + 10.6f * s, baseY),
                col);
        }
        else if (mode == 3)
        {
            // Tech-level badge glyph ("L#").
            canvas.DrawCenteredText("L#", drawR, 10.5f * s, col, 0.2f * s);
        }
        else
        {
            // Completed filter icon: a checkmark crossed by a diagonal slash.
            float cxL = cx - 4.2f * s;
            float checkLowY = cy + 1.0f * s;
            float checkHighY = cy - 4.0f * s;
            canvas.Renderer.Line(new Vector2(cxL, checkLowY), new Vector2(cx - 1.2f * s, cy + 3.8f * s), 1.7f * s, col);
            canvas.Renderer.Line(new Vector2(cx - 1.2f * s, cy + 3.8f * s), new Vector2(cx + 5.0f * s, checkHighY), 1.7f * s, col);
            canvas.Renderer.Line(new Vector2(cx - 6.2f * s, cy - 4.6f * s), new Vector2(cx + 6.2f * s, cy + 5.2f * s), 1.3f * s, col);
        }

        return clicked;
    }

    /// <summary>
    /// Returns the display label for a category key, mapping <see cref="UncategorizedKey"/> to <c>Others</c>.
    /// </summary>
    static string CategoryDisplayName(string category) =>
        string.Equals(category, UncategorizedKey, StringComparison.Ordinal) ? Loc.Tr("Others") : category;

    #endregion

    #region Node-Based Tech Tree Canvas

    /// <summary>
    /// Draws the pan/zoomable drafting-board canvas with tier columns, orthogonal dependency edges, and tactile parchment/iron research nodes.
    /// </summary>
    void DrawTreeCanvas(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, bool searching, UiRect r, float s)
    {
        canvas.Well(r, 5f);
        float inset = 3f * s;
        var viewR = new UiRect(r.X + inset, r.Y + inset, MathF.Max(20f, r.Width - inset * 2f), MathF.Max(20f, r.Height - inset * 2f));

        // Warm weathered drafting-board tint so the canvas reads as an aged workshop chart rather than pure black.
        canvas.Renderer.Rect(viewR, UiTokens.Rgba(34, 28, 22, 0.94f), 3f * s);

        if (_layout.Nodes.Count == 0)
        {
            string empty = EmptyResearchText(searching);
            canvas.DrawCenteredText(empty, viewR, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        HandleCanvasPanZoom(canvas, player, viewR, s);

        // Build queue index lookup for fast #1/#2 badge drawing.
        var queueRank = new Dictionary<string, int>(research.Queue.Count, StringComparer.Ordinal);
        for (int i = 0; i < research.Queue.Count; i++) queueRank[research.Queue[i].Id] = i + 1;

        float effScale = _zoom * s;
        var ptr = canvas.Input.Pointer;
        bool ptrInView = canvas.Input.Hovers(viewR);

        // Pre-pass: detect hovered node before drawing edges so edges highlight the hovered node's full lineage on the same frame!
        int hoveredLayoutIdx = -1;
        if (ptrInView)
        {
            for (int i = 0; i < _layout.Nodes.Count; i++)
            {
                var screenR = GraphToScreen(_layout.Nodes[i].GraphRect, viewR, effScale);
                if (screenR.Contains(ptr.X, ptr.Y))
                {
                    hoveredLayoutIdx = i;
                    _hoveredId = research.Tree[_layout.Nodes[i].NodeIndex].Id;
                    break;
                }
            }
        }

        DeselectOnEmptyClick(canvas.Input, ptr, ptrInView && hoveredLayoutIdx < 0);

        int highlightIdx = hoveredLayoutIdx >= 0
            ? hoveredLayoutIdx
            : (_selectedId is not null && _layout.ById.TryGetValue(_selectedId, out int selIdx) ? selIdx : -1);
        ComputeLineage(highlightIdx);

        canvas.Renderer.PushClip(viewR);

        DrawTierColumns(canvas, viewR, effScale, s);
        DrawEdges(canvas, research.Tree, viewR, effScale, highlightIdx, s);

        for (int i = 0; i < _layout.Nodes.Count; i++)
        {
            var ln = _layout.Nodes[i];
            var screenR = GraphToScreen(ln.GraphRect, viewR, effScale);
            if (screenR.X + screenR.Width < viewR.X - 4f || screenR.X > viewR.X + viewR.Width + 4f
                || screenR.Y + screenR.Height < viewR.Y - 4f || screenR.Y > viewR.Y + viewR.Height + 4f)
            {
                continue;
            }

            var node = research.Tree[ln.NodeIndex];
            bool isHovered = i == hoveredLayoutIdx;
            bool isSelected = string.Equals(_selectedId, node.Id, StringComparison.Ordinal);
            bool onLineage = highlightIdx < 0 || i == highlightIdx || _upstream.Contains(i) || _downstream.Contains(i);
            int rank = queueRank.GetValueOrDefault(node.Id, 0);

            DrawTreeNode(canvas, player, research, node, i, screenR, viewR, isHovered, isSelected, onLineage, rank, effScale, s);
        }

        DrawCanvasLegendOverlay(canvas, viewR, s);
        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// A click on the canvas away from every node (pressed and released there, never moving <see cref="PlayerInterface.DragThreshold"/> from the
    /// press, so not a pan, and with no widget holding the press) clears the selection, and the tree goes back to its idle look with no lineage
    /// highlighted (#2818). The dossier keeps showing the research focus. A press whose release the canvas did not see is dropped.
    /// </summary>
    void DeselectOnEmptyClick(KitInput input, Vector2 ptr, bool onEmpty)
    {
        if (input.LeftJustPressed) _emptyPressAt = onEmpty ? ptr : null;
        if (_emptyPressAt is not { } at) return;

        if ((!input.LeftDown && !input.LeftJustReleased) || Vector2.Distance(at, ptr) >= PlayerInterface.DragThreshold)
        {
            _emptyPressAt = null;
            return;
        }

        if (!input.LeftJustReleased) return;

        _emptyPressAt = null;
        if (onEmpty && input.ActiveId == 0) _selectedId = null;
    }

    /// <summary>
    /// Draws subtle alternating vertical tier bands and pinned forged <c>TIER N</c> header plaques across the drafting canvas.
    /// </summary>
    void DrawTierColumns(KitCanvas canvas, UiRect viewR, float effScale, float s)
    {
        float nodeW = ActiveNodeW;
        float headerH = 22f * s;

        for (int i = 0; i < _layout.Columns.Count; i++)
        {
            var col = _layout.Columns[i];
            float colX = viewR.X + (col.X - ColGap * 0.45f + _pan.X) * effScale;
            float colW = (nodeW + ColGap * 0.90f) * effScale;

            if ((i & 1) == 1)
                canvas.Renderer.Rect(new UiRect(colX, viewR.Y, colW, viewR.Height), UiTokens.Rgba(196, 174, 140, 0.032f));

            if (i > 0)
                canvas.Renderer.Rect(new UiRect(colX, viewR.Y, 1f, viewR.Height), UiTokens.Rgba(175, 166, 139, 0.10f));

            // Forged iron tier plaque along top edge of column showing the column's actual tech level range.
            float plaqueW = MathF.Min(MathF.Max(78f * s, nodeW * effScale * 0.72f), colW - 8f * s);
            float plaqueX = colX + (colW - plaqueW) * 0.5f;
            var plaqueR = new UiRect(plaqueX, viewR.Y + 6f * s, plaqueW, headerH);
            if (plaqueR.X + plaqueR.Width >= viewR.X && plaqueR.X <= viewR.X + viewR.Width)
            {
                canvas.Renderer.Rect(plaqueR, UiTokens.Rgba(34, 28, 24, 0.94f), 3f * s, canvas.Tokens.BrassLight with { W = 0.36f }, 1f);
                string tierText = col.MinLevel == col.MaxLevel
                    ? Loc.Tr("Tier {1,num}", col.MinLevel)
                    : Loc.Tr("Tier {1,num}-{2,num}", col.MinLevel, col.MaxLevel);
                canvas.DrawCenteredText(tierText, plaqueR, 10.5f * s, canvas.Tokens.BrassLight, 0.6f * s, uppercase: true);
            }
        }
    }

    /// <summary>
    /// Draws stepped orthogonal dependency connectors and small directional arrowheads between prerequisite and dependent nodes.
    /// </summary>
    void DrawEdges(KitCanvas canvas, IReadOnlyList<ResearchTreeNode> tree, UiRect viewR, float effScale, int highlightIdx, float s)
    {
        for (int i = 0; i < _layout.Edges.Count; i++)
        {
            var (fromIdx, toIdx) = _layout.Edges[i];
            var fromRect = GraphToScreen(_layout.Nodes[fromIdx].GraphRect, viewR, effScale);
            var toRect = GraphToScreen(_layout.Nodes[toIdx].GraphRect, viewR, effScale);

            var start = new Vector2(fromRect.X + fromRect.Width, fromRect.Y + fromRect.Height * 0.5f);
            var end = new Vector2(toRect.X, toRect.Y + toRect.Height * 0.5f);

            // Skip edges completely outside the visible canvas.
            if (MathF.Max(start.X, end.X) < viewR.X - 20f || MathF.Min(start.X, end.X) > viewR.X + viewR.Width + 20f
                || MathF.Max(start.Y, end.Y) < viewR.Y - 20f || MathF.Min(start.Y, end.Y) > viewR.Y + viewR.Height + 20f)
            {
                continue;
            }

            var fromNode = tree[_layout.Nodes[fromIdx].NodeIndex];
            var toNode = tree[_layout.Nodes[toIdx].NodeIndex];

            bool onHighlight = highlightIdx >= 0
                && ((fromIdx == highlightIdx && _downstream.Contains(toIdx))
                    || (toIdx == highlightIdx && _upstream.Contains(fromIdx))
                    || (_upstream.Contains(fromIdx) && _upstream.Contains(toIdx))
                    || (_downstream.Contains(fromIdx) && _downstream.Contains(toIdx)));

            Vector4 col;
            float thick;
            if (onHighlight)
            {
                col = fromNode.State == ResearchTreeNodeState.Completed ? canvas.Tokens.Good : UiTokens.Hex(0xe8d5a8, 0.96f);
                thick = 2.4f * s;
            }
            else if (highlightIdx >= 0)
            {
                col = canvas.Tokens.GreyedBright with { W = 0.16f };
                thick = 1.2f * s;
            }
            else if (fromNode.State == ResearchTreeNodeState.Completed && toNode.State == ResearchTreeNodeState.Completed)
            {
                col = canvas.Tokens.Good with { W = 0.72f };
                thick = 1.8f * s;
            }
            else if (fromNode.State == ResearchTreeNodeState.Completed || fromNode.State == ResearchTreeNodeState.Queued)
            {
                col = canvas.Tokens.BrassLight with { W = 0.62f };
                thick = 1.6f * s;
            }
            else
            {
                col = canvas.Tokens.GreyedBright with { W = 0.30f };
                thick = 1.3f * s;
            }

            // Slight lane staggering keeps parallel vertical segments visually distinct.
            float lane = ((toIdx % 3) - 1) * 5f * effScale;
            float midX = start.X + MathF.Max(14f * effScale, (end.X - start.X) * 0.5f) + lane;
            midX = Math.Clamp(midX, start.X + 8f * effScale, MathF.Max(start.X + 8f * effScale, end.X - 10f * effScale));

            var elbow1 = new Vector2(midX, start.Y);
            var elbow2 = new Vector2(midX, end.Y);

            canvas.Renderer.Line(start, elbow1, thick, col);
            canvas.Renderer.Line(elbow1, elbow2, thick, col);
            canvas.Renderer.Line(elbow2, new Vector2(end.X - 5f * effScale, end.Y), thick, col);

            // Crisp arrowhead pointing into the child node's left port.
            float aw = 6f * MathF.Max(0.75f, effScale);
            float ah = 3.8f * MathF.Max(0.75f, effScale);
            canvas.Renderer.Triangle(end, new Vector2(end.X - aw, end.Y - ah), new Vector2(end.X - aw, end.Y + ah), col);
        }
    }

    /// <summary>
    /// Draws a single tech tree node card (parchment when Available, olive-bronze when Completed, forged + progress bar when Queued, weathered iron
    /// when Blocked/Locked).
    /// </summary>
    void DrawTreeNode(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, ResearchTreeNode node, int layoutIdx,
        UiRect r, UiRect clipR, bool hovered, bool selected, bool onLineage, int queueRank, float effScale, float s)
    {
        var hitR = r.Intersect(clipR);
        ulong id = KitMotion.Id(0x7850u, layoutIdx);
        var (_, _, clicked, dbl, _) = hitR.Width > 0f && hitR.Height > 0f
            ? canvas.Input.Interact(id, hitR, focusable: true)
            : (false, false, false, false, false);

        if (clicked && !_panDragged)
        {
            _selectedId = node.Id;
            player.Production.ResearchFocus = node.Id;
        }

        if (dbl && !_panDragged && node.State == ResearchTreeNodeState.Available)
        {
            _selectedId = node.Id;
            player.Production.ResearchFocus = node.Id;
            player.Say(new QueueResearch(node.Id) { Tick = player.Session.CommandTick });
        }

        float alpha = onLineage ? 1f : 0.42f;
        if (alpha < 0.99f) canvas.Renderer.PushOpacity(alpha);

        bool isAvailable = node.State == ResearchTreeNodeState.Available;
        bool isLocked = node.State == ResearchTreeNodeState.Locked;
        float rad = 4f * effScale;

        if (isAvailable)
        {
            canvas.PaperCard(r, 4f, brightness: hovered || selected ? 1.09f : 1.00f, dropShadow: true);
            if (selected || hovered)
                canvas.Renderer.Rect(r, Vector4.Zero, rad, UiTokens.Hex(0xe8d5a8, selected ? 0.98f : 0.70f), selected ? 2.2f : 1.3f);
        }
        else
        {
            var (fill, rim) = node.State switch
            {
                ResearchTreeNodeState.Completed => (UiTokens.Rgba(44, 54, 34, 0.94f), canvas.Tokens.Good with { W = selected || hovered ? 0.95f : 0.65f }),
                ResearchTreeNodeState.Queued => (UiTokens.Rgba(52, 43, 32, 0.96f), UiTokens.Hex(0xe8d5a8, selected || hovered ? 0.98f : 0.80f)),
                ResearchTreeNodeState.Blocked => (UiTokens.Rgba(44, 28, 25, 0.92f), canvas.Tokens.BadBright with { W = selected || hovered ? 0.92f : 0.56f }),
                _ => (UiTokens.Rgba(24, 21, 19, 0.84f), selected || hovered ? UiTokens.Hex(0xe8d5a8, 0.72f) : canvas.Tokens.PlateRim with { W = 0.22f }),
            };
            float topHi = isLocked ? (hovered ? 0.06f : 0.0f) : (hovered ? 0.14f : 0.06f);
            canvas.Renderer.Rect(r, fill, rad, rim, selected ? 2.2f : 1.2f, topHighlight: topHi);
        }

        // Gray out locked node contents so unlocked/queued/completed research stands out cleanly.
        float lockedAlpha = isLocked ? (hovered || selected ? 0.74f : 0.46f) : 1f;
        if (lockedAlpha < 0.99f) canvas.Renderer.PushOpacity(lockedAlpha);

        float padX = 7f * effScale;
        float padY = (_showThumbnails ? 5f : 4.5f) * effScale;
        float titlePx = MathF.Max(9.5f, 12f * effScale);
        float metaPx = MathF.Max(8.5f, 10.2f * effScale);

        // Optional left-side unlock thumbnail (only shown when Thumbnails toggle is enabled)
        float textLeft = r.X + padX;
        if (_showThumbnails && PickNodeIconUnlock(node) is { } iconUnlock)
        {
            float iconBoxSz = MathF.Max(22f, r.Height - padY * 2f - (node.Progress > 0.005f ? 3f * effScale : 0f));
            var iconBoxR = new UiRect(r.X + padX, r.Y + padY, iconBoxSz, iconBoxSz);
            var wellBg = isAvailable ? UiTokens.Rgba(26, 22, 18, 0.88f) : UiTokens.Rgba(16, 13, 11, 0.90f);
            var wellRim = isLocked
                ? canvas.Tokens.PlateRimSoft
                : iconUnlock.Grade is int grade
                    ? GradeColour(grade, onPaper: false) with { W = 0.72f }
                    : isAvailable ? canvas.Tokens.Secondary with { W = 0.36f } : canvas.Tokens.PlateRimSoft;
            canvas.Renderer.Rect(iconBoxR, wellBg, 3f * effScale, wellRim, 1f);

            float imgPad = 2f * effScale;
            var imgR = new UiRect(iconBoxR.X + imgPad, iconBoxR.Y + imgPad, MathF.Max(8f, iconBoxR.Width - imgPad * 2f),
                MathF.Max(8f, iconBoxR.Height - imgPad * 2f));
            MeitouPanelHelpers.TryDrawUnlockIcon(canvas, player, iconUnlock, imgR, radius: 2f * effScale);

            textLeft = iconBoxR.X + iconBoxR.Width + 7f * effScale;
        }

        float textAvailW = MathF.Max(14f, r.X + r.Width - padX - textLeft);

        // Top row: Research Name
        var titleCol = isAvailable
            ? canvas.Tokens.Secondary
            : isLocked
                ? canvas.Tokens.GreyedBright
                : canvas.Tokens.PaperLight;

        float rightReserve = isAvailable ? 22f * effScale : 0f;
        string name = canvas.Renderer.FitText(node.Name, MathF.Max(14f, textAvailW - rightReserve), titlePx);
        canvas.Renderer.DrawText(name, textLeft, r.Y + padY, titlePx, titleCol);

        // Quick-queue "+" button directly on Available parchment nodes
        if (isAvailable)
        {
            float qSz = 18f * effScale;
            var qR = new UiRect(r.X + r.Width - qSz - 5f * effScale, r.Y + 4.5f * effScale, qSz, qSz);
            if (canvas.ForgedButton(KitMotion.Id(0x78A0u, layoutIdx), qR, "+", fontSize: MathF.Max(9f, 11f * _zoom), uppercase: false,
                tooltip: Loc.Tr("Queue research")))
            {
                _selectedId = node.Id;
                player.Production.ResearchFocus = node.Id;
                player.Say(new QueueResearch(node.Id) { Tick = player.Session.CommandTick });
            }
        }

        // Middle rows: unlock summary (full thumbnail mode) and the visible cost line so prices never need hovering.
        float contentY = r.Y + padY + canvas.Renderer.LineHeight(titlePx) + 2f * effScale;
        if (_showThumbnails)
        {
            DrawNodeUnlockLine(canvas, node, textLeft, textAvailW, contentY, isAvailable, isLocked, effScale);
            if (node.UnlockPreviews.Count > 0) contentY += canvas.Renderer.LineHeight(UnlockSummaryPx(effScale)) + 1f * effScale;
        }
        DrawNodeCostLine(canvas, node, textLeft, MathF.Max(10f, textAvailW - rightReserve), contentY, isAvailable, effScale);

        // Bottom row: optional tech level + repeat count + Status / Time (locked nodes stay grayed out without stamping "Locked")
        float metaY = r.Y + r.Height - padY - canvas.Renderer.LineHeight(metaPx) - (node.Progress > 0.005f ? 3f * effScale : 0f);
        string leftMeta = _showTechLevels
            ? node.MaxRepeats > 1
                ? string.Format(CultureInfo.InvariantCulture, "L{0} ({1}/{2})", node.Level, node.TimesDone, node.MaxRepeats)
                : string.Format(CultureInfo.InvariantCulture, "L{0}", node.Level)
            : node.MaxRepeats > 1
                ? string.Format(CultureInfo.InvariantCulture, "({0}/{1})", node.TimesDone, node.MaxRepeats)
                : "";
        if (leftMeta.Length > 0)
        {
            var metaCol = isAvailable
                ? canvas.Tokens.Secondary with { W = 0.72f }
                : isLocked
                    ? canvas.Tokens.GreyedBright with { W = 0.85f }
                    : canvas.Tokens.Main with { W = 0.65f };
            canvas.Renderer.DrawText(leftMeta, textLeft, metaY, metaPx, metaCol);
        }

        string rightMeta = FormatNodeStatus(node, queueRank, research.Rate);
        if (rightMeta.Length > 0)
        {
            var rightCol = NodeStatusColour(canvas, node);
            float rmW = canvas.Renderer.MeasureText(rightMeta, metaPx);
            canvas.Renderer.DrawText(rightMeta, r.X + r.Width - padX - rmW, metaY, metaPx, rightCol);
        }

        // Progress bar hairline along bottom of Queued or partially researched nodes
        if (node.Progress > 0.005f && node.State != ResearchTreeNodeState.Completed)
        {
            float bh = MathF.Max(2f, 3f * effScale);
            var trackR = new UiRect(r.X + 4f * effScale, r.Y + r.Height - bh - 2f * effScale, r.Width - 8f * effScale, bh);
            canvas.Renderer.Rect(trackR, UiTokens.Rgba(8, 6, 5, 0.85f), bh * 0.5f);
            canvas.Renderer.Rect(trackR with { Width = trackR.Width * Math.Clamp(node.Progress, 0f, 1f) }, canvas.Tokens.Good, bh * 0.5f);
        }

        if (lockedAlpha < 0.99f) canvas.Renderer.PopOpacity();
        if (alpha < 0.99f) canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Formats the compact status/time tag for a research node; plain locked nodes return empty because their grayed-out style conveys lock state.
    /// </summary>
    static string FormatNodeStatus(ResearchTreeNode node, int queueRank, float rate) => node.State switch
    {
        ResearchTreeNodeState.Completed => Loc.Tr("Done"),
        ResearchTreeNodeState.Queued => string.Format(CultureInfo.InvariantCulture, "#{0} {1}", queueRank,
            ProductionWindows.ResearchTime(node.Hours, node.Progress, rate, false)),
        ResearchTreeNodeState.Available => ProductionWindows.ResearchTime(node.Hours, node.Progress, rate, false),
        ResearchTreeNodeState.Blocked when node.BenchTooLow => Loc.Tr("Bench L{1,num}", node.Level),
        ResearchTreeNodeState.Blocked when !node.Affordable => Loc.Tr("Cost"),
        _ when node.BlueprintOnly => Loc.Tr("Blueprint"),
        _ => "",
    };

    /// <summary>
    /// Returns the text colour for a node's compact status/time tag.
    /// </summary>
    static Vector4 NodeStatusColour(KitCanvas canvas, ResearchTreeNode node) => node.State switch
    {
        ResearchTreeNodeState.Completed => CompletedInk,
        ResearchTreeNodeState.Queued => UiTokens.Hex(0xe8d5a8),
        ResearchTreeNodeState.Available => canvas.Tokens.Secondary,
        ResearchTreeNodeState.Blocked => BlockedInk,
        _ => canvas.Tokens.GreyedBright,
    };

    /// <summary>
    /// Picks the primary unlock entry to show as the node's thumbnail icon (preferring an unlocked building or item; falling back to a weapon
    /// quality grade blade icon when a node unlocks only weapon grades).
    /// </summary>
    static ResearchUnlockPreview? PickNodeIconUnlock(ResearchTreeNode node)
    {
        var unlocks = node.UnlockPreviews;
        if (unlocks.Count == 0) return null;

        for (int i = 0; i < unlocks.Count; i++)
        {
            if (unlocks[i].Grade is null && !string.IsNullOrEmpty(unlocks[i].RecordId))
                return unlocks[i];
        }

        for (int i = 0; i < unlocks.Count; i++)
        {
            if (!string.IsNullOrEmpty(unlocks[i].RecordId))
                return unlocks[i];
        }

        return null;
    }

    /// <summary>
    /// Font size of an unlock preview line at <paramref name="scale"/>.
    /// </summary>
    static float UnlockSummaryPx(float scale) => MathF.Max(8.8f, 10.2f * scale);

    /// <summary>
    /// Font size of a cost summary line at <paramref name="scale"/>.
    /// </summary>
    static float CostSummaryPx(float scale) => MathF.Max(8.5f, 10f * scale);

    /// <summary>
    /// Draws the cost line on a tree card or list row so the player sees what a research takes (or that it is free or paid) without hovering:
    /// each <c>Item xN</c> in green when the benches hold it and red when missing, or <c>Free</c> / <c>Paid</c>.
    /// </summary>
    static void DrawNodeCostLine(KitCanvas canvas, ResearchTreeNode node, float x, float maxW, float y, bool onPaper, float scale)
    {
        if (node.State == ResearchTreeNodeState.Completed || maxW <= 4f) return;

        float px = CostSummaryPx(scale);
        var good = onPaper ? canvas.Tokens.GoodOnPaper : CompletedInk;
        var bad = onPaper ? canvas.Tokens.Bad : BlockedInk;
        var sepCol = onPaper ? canvas.Tokens.Secondary : canvas.Tokens.GreyedBright;

        if (node.Paid)
        {
            canvas.Renderer.DrawText(canvas.Renderer.FitText(Loc.Tr("Paid"), maxW, px), x, y, px, good);
            return;
        }

        if (node.Cost.Count == 0)
        {
            canvas.Renderer.DrawText(canvas.Renderer.FitText(Loc.Tr("Free"), maxW, px), x, y, px, good);
            return;
        }

        DrawCostItems(canvas, node.Cost, x, maxW, y, px, good, bad, sepCol);
    }

    /// <summary>
    /// Draws as many of <paramref name="cost"/>'s <c>Name xN</c> entries as fit in <paramref name="maxW"/>, green when held and red when missing,
    /// collapsing the overflow into a <c>+N</c> marker coloured red when any omitted item is missing.
    /// </summary>
    static void DrawCostItems(KitCanvas canvas, IReadOnlyList<(string Name, int Count, bool Held)> cost, float x, float maxW, float y,
        float px, Vector4 good, Vector4 bad, Vector4 sepCol)
    {
        float endX = x + maxW;
        float curX = x;
        float sepW = canvas.Renderer.MeasureText(", ", px);
        for (int i = 0; i < cost.Count; i++)
        {
            var (name, count, held) = cost[i];
            float sepDrawW = i > 0 ? sepW : 0f;
            float avail = endX - curX - sepDrawW;
            if (avail <= 1f) break;

            string label = string.Format(CultureInfo.InvariantCulture, "{0} x{1}", name, count);
            float labelW = canvas.Renderer.MeasureText(label, px);
            if (labelW <= avail)
            {
                if (i > 0) canvas.Renderer.DrawText(", ", curX, y, px, sepCol);
                canvas.Renderer.DrawText(label, curX + sepDrawW, y, px, held ? good : bad);
                curX += sepDrawW + labelW;
                continue;
            }

            int remaining = cost.Count - i;
            if (i > 0 && remaining > 1)
            {
                string more = string.Format(CultureInfo.InvariantCulture, "+{0}", remaining);
                if (canvas.Renderer.MeasureText(more, px) <= avail)
                {
                    bool allHeld = true;
                    for (int j = i; j < cost.Count; j++) allHeld &= cost[j].Held;
                    canvas.Renderer.DrawText(", ", curX, y, px, sepCol);
                    canvas.Renderer.DrawText(more, curX + sepDrawW, y, px, allHeld ? good : bad);
                    return;
                }
            }

            if (i == 0 && remaining > 1)
            {
                string tail = string.Format(CultureInfo.InvariantCulture, ", +{0}", remaining - 1);
                float tailW = canvas.Renderer.MeasureText(tail, px);
                if (avail - tailW > 18f)
                {
                    string head = canvas.Renderer.FitText(label, avail - tailW, px);
                    if (head.Length > 0)
                    {
                        bool tailHeld = true;
                        for (int j = 1; j < cost.Count; j++) tailHeld &= cost[j].Held;
                        canvas.Renderer.DrawText(head, curX, y, px, held ? good : bad);
                        float headW = canvas.Renderer.MeasureText(head, px);
                        canvas.Renderer.DrawText(", ", curX + headW, y, px, sepCol);
                        canvas.Renderer.DrawText(string.Format(CultureInfo.InvariantCulture, "+{0}", remaining - 1),
                            curX + headW + sepW, y, px, tailHeld ? good : bad);
                        return;
                    }
                }
            }

            string fitted = canvas.Renderer.FitText(label, avail, px);
            if (fitted.Length > 0)
            {
                if (i > 0) canvas.Renderer.DrawText(", ", curX, y, px, sepCol);
                canvas.Renderer.DrawText(fitted, curX + sepDrawW, y, px, held ? good : bad);
            }

            return;
        }
    }

    /// <summary>
    /// Draws the middle unlock preview line on a tree node: weapon quality grades in Kenshi's exact grade colour (<c>ItemGrade0..4</c>), or a
    /// concise summary of unlocked buildings/items (e.g. <c>Storm House</c>, <c>Armour Storage +4</c>).
    /// </summary>
    static void DrawNodeUnlockLine(KitCanvas canvas, ResearchTreeNode node, float x, float maxW, float y, bool onPaper, bool isLocked, float effScale)
    {
        var unlocks = node.UnlockPreviews;
        if (unlocks.Count == 0) return;

        float px = UnlockSummaryPx(effScale);

        // Prioritize weapon quality grade unlocks so weapon smithing tiers display their grade name in Kenshi's grade colour.
        int gradeIdx = -1;
        for (int i = 0; i < unlocks.Count; i++)
        {
            if (unlocks[i].Grade is not null)
            {
                gradeIdx = i;
                break;
            }
        }

        if (gradeIdx >= 0)
        {
            var primary = unlocks[gradeIdx];
            var col = isLocked ? canvas.Tokens.GreyedBright with { W = 0.85f } : GradeColour(primary.Grade!.Value, onPaper);
            float dot = MathF.Max(4.5f, 5.5f * effScale);
            float lh = canvas.Renderer.LineHeight(px);
            canvas.Renderer.Rect(new UiRect(x, y + (lh - dot) * 0.5f, dot, dot), col, dot * 0.5f);
            float tx = x + dot + 4.5f * effScale;
            string label = FormatUnlockSummary(unlocks, onlyGrades: true);
            string fitted = canvas.Renderer.FitText(label, MathF.Max(10f, maxW - (tx - x)), px);
            canvas.Renderer.DrawText(fitted, tx, y, px, col);
            return;
        }

        string summary = FormatUnlockSummary(unlocks, onlyGrades: false);
        var textCol = isLocked
            ? canvas.Tokens.GreyedBright with { W = 0.82f }
            : onPaper
                ? canvas.Tokens.GoodOnPaper
                : CompletedInk;
        string fittedSummary = canvas.Renderer.FitText(summary, maxW, px);
        canvas.Renderer.DrawText(fittedSummary, x, y, px, textCol);
    }

    /// <summary>
    /// Formats unlocked record names concisely for a single node card line (first item, plus <c>+N</c> when more items are unlocked).
    /// </summary>
    static string FormatUnlockSummary(IReadOnlyList<ResearchUnlockPreview> unlocks, bool onlyGrades)
    {
        var names = new List<string>(unlocks.Count);
        for (int i = 0; i < unlocks.Count; i++)
        {
            if (onlyGrades && unlocks[i].Grade is null) continue;
            if (!names.Contains(unlocks[i].Name, StringComparer.Ordinal)) names.Add(unlocks[i].Name);
        }

        if (names.Count == 0) return "";
        if (names.Count == 1) return names[0];
        if (names.Count == 2 && names[0].Length + names[1].Length <= 22)
            return string.Concat(names[0], ", ", names[1]);

        return string.Format(CultureInfo.InvariantCulture, "{0} +{1}", names[0], names.Count - 1);
    }

    /// <summary>
    /// Maps a Kenshi weapon/armour grade tier (<c>0..5</c>) to its exact <c>kenshi_colours.xml</c> grade colour (<c>ItemGrade0..4</c>),
    /// darkened slightly when drawn on light parchment for crisp legibility.
    /// </summary>
    static Vector4 GradeColour(int grade, bool onPaper) => onPaper
        ? grade switch
        {
            0 => UiTokens.Hex(0x4d4d4d),
            1 => UiTokens.Hex(0x4a4036),
            2 => UiTokens.Hex(0x185c73),
            3 => UiTokens.Hex(0x1f6e30),
            4 => UiTokens.Hex(0x8a6d00),
            _ => UiTokens.Hex(0x1d1814),
        }
        : grade switch
        {
            0 => UiTokens.Hex(0x8c8c8c),
            1 => UiTokens.Hex(0xd9ccbf),
            2 => UiTokens.Hex(0x4099b3),
            3 => UiTokens.Hex(0x66fc80),
            4 => UiTokens.Hex(0xfceb0d),
            _ => Vector4.One,
        };

    /// <summary>
    /// Draws a compact bottom-left status legend strip inside the drafting canvas.
    /// </summary>
    static void DrawCanvasLegendOverlay(KitCanvas canvas, UiRect viewR, float s)
    {
        float h = 22f * s;
        float w = MathF.Min(viewR.Width - 16f * s, 420f * s);
        var legR = new UiRect(viewR.X + 8f * s, viewR.Y + viewR.Height - h - 6f * s, w, h);
        canvas.Renderer.Rect(legR, UiTokens.Rgba(16, 13, 11, 0.86f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        float x = legR.X + 8f * s;
        float px = 10f * s;
        float ty = legR.Y + (legR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        DrawNodeKey(canvas, ref x, legR, ty, px, canvas.Tokens.PaperLight, Loc.Tr("Available"), s);
        DrawNodeKey(canvas, ref x, legR, ty, px, CompletedInk, Loc.Tr("Completed"), s);
        DrawNodeKey(canvas, ref x, legR, ty, px, UiTokens.Hex(0xe8d5a8), Loc.Tr("Queued"), s);
        DrawNodeKey(canvas, ref x, legR, ty, px, BlockedInk, Loc.Tr("Blocked"), s);
        DrawNodeKey(canvas, ref x, legR, ty, px, canvas.Tokens.GreyedBright, Loc.Tr("Locked"), s);
    }

    /// <summary>
    /// Draws one key swatch in the bottom tree legend.
    /// </summary>
    static void DrawNodeKey(KitCanvas canvas, ref float x, UiRect r, float ty, float px, Vector4 colour, string label, float s)
    {
        float sq = 7f * s;
        canvas.Renderer.Rect(new UiRect(x, r.Y + (r.Height - sq) * 0.5f, sq, sq), colour, 1.5f * s);
        x += sq + 4f * s;
        x += canvas.Renderer.DrawText(label, x, ty, px, canvas.Tokens.Main) + 10f * s;
    }

    #endregion

    #region Right Sidebar (Queue & Parchment Dossier)

    /// <summary>
    /// Draws the right sidebar: live draggable Research Queue on top, worn-parchment Research Dossier card below.
    /// </summary>
    void DrawSidebar(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, string[] searchTerms, UiRect r, float s)
    {
        float queueH = MathF.Round(r.Height * 0.36f);
        float gap = 10f * s;
        var queueR = new UiRect(r.X, r.Y, r.Width, queueH);
        var dossierR = new UiRect(r.X, r.Y + queueH + gap, r.Width, MathF.Max(120f, r.Height - queueH - gap));

        DrawQueuePanel(canvas, player, research, queueR, s);
        DrawDossierCard(canvas, player, research, searchTerms, dossierR, s);
    }

    /// <summary>
    /// Draws the top-right draggable Research Queue well (with live progress bars, raise-priority, cancel, and no-bench warning).
    /// </summary>
    void DrawQueuePanel(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, UiRect r, float s)
    {
        float headH = 18f * s;
        string heading = research.Queue.Count > 0
            ? Loc.Tr("Queue ({1,num})", research.Queue.Count)
            : Loc.Tr("Queue");
        MeitouPanelHelpers.DrawSectionHeader(canvas, heading, new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 4f * s, r.Width, MathF.Max(40f, r.Height - headH - 4f * s));
        canvas.Well(wellR, 4f);

        float pad = 6f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 8f * s, wellR.Height - pad * 2f);
        int count = research.Queue.Count;
        float rowH = 26f * s, rowGap = 4f * s;
        float contentH = count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x78C0u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);
        float top = innerR.Y - scroll;
        bool dragged = _queueDrag.Lifted >= 0;
        BeginQueueDrag(canvas, player, QueueIds(research), top, rowH + rowGap);

        if (count == 0)
        {
            DrawEmptyQueue(canvas, research, innerR, s);
            return;
        }

        canvas.Renderer.PushClip(innerR);
        DrawQueueRows(canvas, player, research, innerR, top, rowH, rowGap, s, dragged);
        canvas.Renderer.PopClip();

        DrawLiftedQueueRow(canvas, player, research, innerR, top, rowH, s, dragged);
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// The drag's row keys for <paramref name="research"/>'s queue: its ids.
    /// </summary>
    List<string> QueueIds(ResearchSnapshot research)
    {
        _queueIds.Clear();
        for (int i = 0; i < research.Queue.Count; i++) _queueIds.Add(research.Queue[i].Id);

        return _queueIds;
    }

    /// <summary>
    /// Starts the queue's drag frame (<see cref="QueueRowDrag{TOwner, TRow}.Begin"/>) and sends the move of a row let go somewhere new: the
    /// research onto the one in its landing slot.
    /// </summary>
    void BeginQueueDrag(KitCanvas canvas, PlayerInterface player, List<string> ids, float top, float pitch)
    {
        if (_queueDrag.Begin(canvas, 0, ids, top, pitch) is not { } move) return;

        player.Say(new MoveResearch(ids[move.From], ids[move.To]) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The empty queue's note: no research bench, or how to queue research.
    /// </summary>
    static void DrawEmptyQueue(KitCanvas canvas, ResearchSnapshot research, UiRect innerR, float s)
    {
        string msg = research.BenchLevel <= 0
            ? Loc.Tr("You currently have no research facilities. Build a research bench and assign someone to work there.")
            : Loc.Tr("No research queued. Double-click an available parchment node or use Queue Research.");
        canvas.Renderer.DrawWrappedText(msg, innerR.X + 6f * s, innerR.Y + 8f * s, innerR.Width - 12f * s, 11.5f * s,
            research.BenchLevel <= 0 ? canvas.Tokens.BadBright : canvas.Tokens.GreyedBright, 1.5f * s);
    }

    /// <summary>
    /// Draws the queue's rows from <paramref name="top"/>, each gliding to its slot, the lifted one left for <see cref="DrawLiftedQueueRow"/> and
    /// its landing slot marked. A row let go after a drag (<paramref name="dragged"/>) does not take the release as a click.
    /// </summary>
    void DrawQueueRows(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, UiRect innerR, float top, float rowH, float rowGap,
        float s, bool dragged)
    {
        float pitch = rowH + rowGap;
        _queueDrag.DrawTargetSlot(canvas, innerR, top, pitch, rowH, s);

        for (int i = 0; i < _queueIds.Count; i++)
        {
            if (i == _queueDrag.Lifted) continue;

            var rowR = new UiRect(innerR.X, _queueDrag.RowY(canvas.Motion, i, _queueIds[i], top, pitch), innerR.Width, rowH);
            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                DrawQueueRow(canvas, player, research, i, rowR, s, lifted: false, dragged);
        }

        _queueDrag.End(_queueIds);
    }

    /// <summary>
    /// Draws the lifted queue row under the pointer, over the well's clip.
    /// </summary>
    void DrawLiftedQueueRow(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, UiRect innerR, float top, float rowH, float s,
        bool dragged)
    {
        int i = _queueDrag.Lifted;
        if (i < 0 || i >= _queueIds.Count) return;

        var rowR = _queueDrag.LiftedBox(canvas, _queueIds[i], innerR, top, rowH, s);
        DrawQueueRow(canvas, player, research, i, rowR, s, lifted: true, dragged);
    }

    /// <summary>
    /// Draws queue row <paramref name="i"/> in <paramref name="rowR"/>: name, time left and progress, its drag handle (a click jumps to its node,
    /// unless it ends a drag: <paramref name="dragged"/>), and its raise-priority and cancel buttons. A <paramref name="lifted"/> row is lighter
    /// with a brass rim.
    /// </summary>
    void DrawQueueRow(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, int i, UiRect rowR, float s, bool lifted, bool dragged)
    {
        var (qid, qname, progress, hours) = research.Queue[i];
        bool active = i == 0;
        var bg = lifted ? MeitouPanelHelpers.LiftedRowFill
            : active ? UiTokens.Rgba(42, 35, 28, 0.88f)
            : UiTokens.Rgba(24, 20, 18, 0.74f);
        var border = lifted ? MeitouPanelHelpers.LiftedRowRim(canvas.Tokens) : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(rowR, bg, 3f * s, border, 1f);

        if (progress > 0.005f)
        {
            var barR = new UiRect(rowR.X + 2f, rowR.Y + rowR.Height - 3.5f * s, (rowR.Width - 4f) * Math.Clamp(progress, 0f, 1f), 2.5f * s);
            canvas.Renderer.Rect(barR, canvas.Tokens.Good, 1f * s);
        }

        var hitR = new UiRect(rowR.X, rowR.Y, rowR.Width - 42f * s, rowR.Height);
        var (_, pressed, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x78D0u, i), hitR, silent: true);
        _queueDrag.Hold(i, pressed, canvas.Input.Pointer.Y, rowR.Y);
        if (clicked && !dragged) JumpToNode(canvas, research.Tree, qid);

        float px = 11.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string timeText = ProductionWindows.ResearchTime(hours, progress, research.Rate, false);
        float timeW = canvas.Renderer.MeasureText(timeText, 10.5f * s);
        float rightBtns = 44f * s;
        float nameMaxW = MathF.Max(20f, rowR.Width - rightBtns - timeW - 14f * s);
        string fitted = canvas.Renderer.FitText(qname, nameMaxW, px);
        canvas.Renderer.DrawText(fitted, rowR.X + 7f * s, ty, px, active ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        canvas.Renderer.DrawText(timeText, rowR.X + rowR.Width - rightBtns - timeW - 4f * s, ty, 10.5f * s, canvas.Tokens.GreyedBright);

        DrawQueueRowButtons(canvas, player, research, i, rowR, s);
    }

    /// <summary>
    /// Draws queue row <paramref name="i"/>'s raise-priority (not on the first row) and cancel buttons.
    /// </summary>
    static void DrawQueueRowButtons(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, int i, UiRect rowR, float s)
    {
        string qid = research.Queue[i].Id;
        float miniW = 17f * s, miniH = 18f * s;
        float my = rowR.Y + (rowR.Height - miniH) * 0.5f;
        if (i > 0)
        {
            var upR = new UiRect(rowR.X + rowR.Width - miniW * 2f - 5f * s, my, miniW, miniH);
            if (canvas.ForgedButton(KitMotion.Id(0x78E0u, i), upR, "^", fontSize: 10f, uppercase: false))
                player.Say(new MoveResearch(qid, research.Queue[i - 1].Id) { Tick = player.Session.CommandTick });
        }

        var delR = new UiRect(rowR.X + rowR.Width - miniW - 3f * s, my, miniW, miniH);
        if (canvas.ForgedButton(KitMotion.Id(0x78F0u, i), delR, "x", danger: true, fontSize: 10f, uppercase: false))
            player.Say(new CancelResearch(qid) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws the bottom-right worn-parchment Research Dossier for the hovered or selected tech node, with costs, clickable prerequisites, unlocks,
    /// description, and a Queue / Cancel action button.
    /// </summary>
    void DrawDossierCard(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, string[] searchTerms, UiRect r, float s)
    {
        canvas.PaperCard(r, 5f, dropShadow: false);

        string? activeId = _hoveredId ?? _selectedId ?? player.Production.ResearchFocus;
        ResearchTreeNode? shown = null;
        if (activeId is not null)
        {
            for (int i = 0; i < research.Tree.Count; i++)
            {
                if (research.Tree[i].Id == activeId)
                {
                    shown = research.Tree[i];
                    break;
                }
            }
        }

        // While searching without hovering another node, preview the first matching node if the prior selection is filtered out. A completed
        // selection also gives way when it is hidden by the completed filter.
        if (_hoveredId is null && shown is { } current
            && ((searchTerms.Length > 0 && (!MatchesCategory(current, _category) || !MatchesSearch(current, searchTerms)))
                || IsCompletedHidden(current)))
        {
            shown = null;
        }

        if (shown is null && !_listView && _layout.Nodes.Count > 0)
            shown = research.Tree[_layout.Nodes[0].NodeIndex];

        if (shown is null)
        {
            for (int i = 0; i < research.Tree.Count; i++)
            {
                if (MatchesVisible(research.Tree[i], _category, searchTerms))
                {
                    shown = research.Tree[i];
                    break;
                }
            }
        }

        if (shown is not { } node)
        {
            string empty = searchTerms.Length > 0 ? Loc.Tr("No matching research")
                : _hideCompleted ? Loc.Tr("No unfinished research")
                : Loc.Tr("Select a node to inspect its blueprint");
            canvas.DrawCenteredText(empty, r, 12f * s, canvas.Tokens.Secondary with { W = 0.65f });
            return;
        }

        float padX = 12f * s, padY = 10f * s;
        float btnH = 30f * s;
        var actionR = new UiRect(r.X + padX, r.Y + r.Height - padY - btnH, r.Width - padX * 2f, btnH);
        var contentR = new UiRect(r.X + padX, r.Y + padY, r.Width - padX * 2f - 8f * s, MathF.Max(40f, actionR.Y - r.Y - padY - 8f * s));

        // Build scrollable dossier lines
        float px = 11.5f * s;
        float lineH = canvas.Renderer.LineHeight(px) + 2f * s;
        float titlePx = 14.5f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx) + 3f * s;
        var descLines = node.Description.Length > 0 ? canvas.Renderer.WrapText(node.Description, contentR.Width, px) : [];

        float estH = titleH + lineH * (4 + node.Cost.Count + Math.Max(1, node.Requirements.Count) + node.Unlocks.Count + 2)
            + descLines.Count * lineH + 24f * s;
        ulong scrollId = KitMotion.Id(0x7900u);
        float scroll = canvas.Input.Scroll(scrollId, new UiRect(r.X, contentR.Y, r.Width, contentR.Height), estH, viewHeight: contentR.Height,
            barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(contentR);
        float y = contentR.Y - scroll;

        // Title + Level
        string lvlText = Loc.Tr("lvl {1,num}", node.Level);
        float lvlW = canvas.Renderer.MeasureText(lvlText, 11.5f * s);
        string fittedName = canvas.Renderer.FitText(node.Name, MathF.Max(20f, contentR.Width - lvlW - 8f * s), titlePx);
        canvas.Renderer.DrawText(fittedName, contentR.X, y, titlePx, canvas.Tokens.Title);
        canvas.Renderer.DrawText(lvlText, contentR.X + contentR.Width - lvlW, y + 2f * s, 11.5f * s, canvas.Tokens.Title);
        y += titleH;

        // Category + ETA
        string catName = CategoryDisplayName(string.IsNullOrWhiteSpace(node.Category) ? UncategorizedKey : node.Category);
        DrawDossierRow(canvas, contentR.X, y, contentR.Width, px, Loc.Tr("Category:"), catName, canvas.Tokens.Secondary, canvas.Tokens.Title);
        y += lineH;

        string eta = ProductionWindows.ResearchTime(node.Hours, node.Progress, research.Rate, true);
        DrawDossierRow(canvas, contentR.X, y, contentR.Width, px, Loc.Tr("ETA:"), eta, canvas.Tokens.Secondary, canvas.Tokens.Title);
        y += lineH;

        if (node.BenchTooLow && node.State != ResearchTreeNodeState.Completed)
        {
            canvas.Renderer.DrawText(Loc.Tr("Needs research bench level {1,num}", node.Level), contentR.X, y, px, canvas.Tokens.Bad);
            y += lineH;
        }

        // Costs
        if (node.State == ResearchTreeNodeState.Completed)
        {
            DrawDossierRow(canvas, contentR.X, y, contentR.Width, px, Loc.Tr("Status:"), Loc.Tr("Completed"),
                canvas.Tokens.Secondary, canvas.Tokens.GoodOnPaper);
            y += lineH;
        }
        else if (node.Paid)
        {
            DrawDossierRow(canvas, contentR.X, y, contentR.Width, px, Loc.Tr("Cost:"), "[" + Loc.Tr("Paid") + "]",
                canvas.Tokens.Secondary, canvas.Tokens.GoodOnPaper);
            y += lineH;
        }
        else if (node.Cost.Count == 0)
        {
            DrawDossierRow(canvas, contentR.X, y, contentR.Width, px, Loc.Tr("Cost:"), Loc.Tr("Free"),
                canvas.Tokens.Secondary, canvas.Tokens.GoodOnPaper);
            y += lineH;
        }
        else
        {
            for (int i = 0; i < node.Cost.Count; i++)
            {
                var (item, count, held) = node.Cost[i];
                string val = string.Format(CultureInfo.InvariantCulture, "{0} x{1}", item, count);
                DrawDossierRow(canvas, contentR.X, y, contentR.Width, px, i == 0 ? Loc.Tr("Cost:") : "", val,
                    canvas.Tokens.Secondary, held ? canvas.Tokens.GoodOnPaper : canvas.Tokens.Bad);
                y += lineH;
            }
        }

        // Requirements (clickable to jump to prerequisite node!)
        y += 3f * s;
        MeitouPanelHelpers.DrawPaperSectionHeader(canvas, Loc.Tr("Requirements:"), new UiRect(contentR.X, y, contentR.Width, 16f * s), s);
        y += 18f * s;
        if (node.Requirements.Count == 0)
        {
            canvas.Renderer.DrawText("-", contentR.X, y, px, canvas.Tokens.Secondary with { W = 0.60f });
            y += lineH;
        }
        else
        {
            for (int i = 0; i < node.Requirements.Count; i++)
            {
                var (reqName, fin, qd) = node.Requirements[i];
                var reqCol = fin ? canvas.Tokens.GoodOnPaper : qd ? canvas.Tokens.Title : canvas.Tokens.Bad;
                var reqR = new UiRect(contentR.X, y, contentR.Width, lineH);
                string prefix = fin ? "[+] " : qd ? "[~] " : "[ ] ";
                string fitted = canvas.Renderer.FitText(prefix + reqName, contentR.Width, px);
                canvas.Renderer.DrawText(fitted, contentR.X, y, px, reqCol);

                if (i < node.PrerequisiteIds.Count)
                {
                    var hitR = reqR.Intersect(contentR);
                    if (hitR.Width > 0f && hitR.Height > 0f
                        && canvas.Input.Interact(KitMotion.Id(0x7920u, i), hitR, tooltip: Loc.Tr("Jump to prerequisite")).Clicked)
                    {
                        JumpToNode(canvas, research.Tree, node.PrerequisiteIds[i]);
                    }
                }

                y += lineH;
            }
        }

        // Unlocks
        if (node.UnlockPreviews.Count > 0)
        {
            y += 3f * s;
            MeitouPanelHelpers.DrawPaperSectionHeader(canvas, Loc.Tr("Unlocks"), new UiRect(contentR.X, y, contentR.Width, 16f * s), s);
            y += 18f * s;
            float miniIconSz = 16f * s;
            for (int i = 0; i < node.UnlockPreviews.Count; i++)
            {
                var u = node.UnlockPreviews[i];
                string cap = Loc.Tr(ProductionWindows.UnlockCaptions.GetValueOrDefault(u.Field, u.Field));
                var valCol = u.Grade is int grade ? GradeColour(grade, onPaper: !canvas.Tokens.DarkPaper) : canvas.Tokens.GoodOnPaper;
                var iconBoxR = new UiRect(contentR.X, y + (lineH - miniIconSz) * 0.5f, miniIconSz, miniIconSz);
                bool hasIcon = !string.IsNullOrEmpty(u.RecordId);
                if (hasIcon)
                {
                    canvas.Renderer.Rect(iconBoxR, UiTokens.Rgba(24, 20, 17, 0.85f), 2f * s, canvas.Tokens.Secondary with { W = 0.35f }, 0.8f);
                    MeitouPanelHelpers.TryDrawUnlockIcon(canvas, player, u,
                        new UiRect(iconBoxR.X + 1f, iconBoxR.Y + 1f, miniIconSz - 2f, miniIconSz - 2f), radius: 1.5f * s);
                }

                float rowX = hasIcon ? contentR.X + miniIconSz + 5f * s : contentR.X;
                float rowW = hasIcon ? MathF.Max(20f, contentR.Width - miniIconSz - 5f * s) : contentR.Width;
                DrawDossierRow(canvas, rowX, y, rowW, px, cap, u.Name, canvas.Tokens.Secondary, valCol);
                y += lineH;
            }
        }

        // Description
        if (descLines.Count > 0)
        {
            y += 4f * s;
            MeitouPanelHelpers.DrawPaperSectionHeader(canvas, Loc.Tr("Description"), new UiRect(contentR.X, y, contentR.Width, 16f * s), s);
            y += 18f * s;
            for (int i = 0; i < descLines.Count; i++)
            {
                if (y + lineH >= contentR.Y && y <= contentR.Y + contentR.Height && descLines[i].Length > 0)
                    canvas.Renderer.DrawText(descLines[i], contentR.X, y, px, canvas.Tokens.Secondary);
                y += lineH;
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, new UiRect(r.X, contentR.Y, r.Width, contentR.Height), estH, contentR.Height, insetRight: 4f, padY: 4f);

        // Action button along bottom of dossier card
        if (node.State == ResearchTreeNodeState.Queued)
        {
            if (canvas.ForgedButton(KitMotion.Id(0x7950u), actionR, Loc.Tr("Cancel research"), danger: true, fontSize: 11.5f))
                player.Say(new CancelResearch(node.Id) { Tick = player.Session.CommandTick });
        }
        else if (node.State == ResearchTreeNodeState.Available)
        {
            if (canvas.ForgedButton(KitMotion.Id(0x7950u), actionR, Loc.Tr("Queue research"), fontSize: 11.5f))
            {
                player.Production.ResearchFocus = node.Id;
                player.Say(new QueueResearch(node.Id) { Tick = player.Session.CommandTick });
            }
        }
        else
        {
            string statusBtn = node.State == ResearchTreeNodeState.Completed ? Loc.Tr("Completed")
                : node.BenchTooLow ? Loc.Tr("Needs research bench level {1,num}", node.Level)
                : node.BlueprintOnly ? Loc.Tr("Requires blueprint")
                : node.State == ResearchTreeNodeState.Blocked && !node.Affordable && !node.RequirementsUnmet ? MissingCost(canvas, node, actionR.Width, 11f)
                : Loc.Tr("Locked");
            canvas.ForgedButton(KitMotion.Id(0x7950u), actionR, statusBtn, disabled: true, fontSize: 11f);
        }
    }

    /// <summary>
    /// Names the items of <paramref name="node"/>'s cost the research benches in reach do not hold enough of, as many as fit the button.
    /// </summary>
    static string MissingCost(KitCanvas canvas, ResearchTreeNode node, float buttonWidth, float fontSize)
    {
        var missing = node.Cost.Where(c => !c.Held).Select(c => string.Format(CultureInfo.InvariantCulture, "{0} x{1}", c.Name, c.Count));
        float s = canvas.Scale;
        string text = Loc.Tr("Missing: {1}", string.Join(", ", missing));
        return canvas.Renderer.FitText(text, buttonWidth - 16f * s, fontSize * s, 0.6f * s, uppercase: true);
    }

    /// <summary>
    /// Draws a key-value row in dark ink inside the parchment Research Dossier.
    /// </summary>
    static void DrawDossierRow(KitCanvas canvas, float x, float y, float w, float px, string label, string value, Vector4 lblCol, Vector4 valCol)
    {
        float valW = canvas.Renderer.MeasureText(value, px);
        if (label.Length > 0)
        {
            string fitLbl = canvas.Renderer.FitText(label, MathF.Max(12f, w - MathF.Min(valW, w * 0.65f) - 6f), px);
            canvas.Renderer.DrawText(fitLbl, x, y, px, lblCol);
        }

        string fitVal = canvas.Renderer.FitText(value, w * 0.68f, px);
        float drawW = canvas.Renderer.MeasureText(fitVal, px);
        canvas.Renderer.DrawText(fitVal, x + w - drawW, y, px, valCol);
    }

    #endregion

    #region Classic List View

    /// <summary>
    /// Draws the classic Kenshi-style two-column research layout: a scrollable Categories list on the left and a tier-grouped research list on the
    /// right, sharing the Queue and Research Dossier sidebar.
    /// </summary>
    void DrawListView(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, List<string> categories, string[] searchTerms, UiRect r,
        float s)
    {
        float gap = 8f * s;
        float catW = Math.Clamp(r.Width * 0.25f, 150f * s, 210f * s);
        var catR = new UiRect(r.X, r.Y, catW, r.Height);
        var listR = new UiRect(catR.X + catW + gap, r.Y, MathF.Max(120f, r.Width - catW - gap), r.Height);

        DrawListCategories(canvas, categories, searchTerms.Length > 0, catR, s);
        DrawListItems(canvas, player, research, searchTerms, listR, s);
    }

    /// <summary>
    /// Draws the left scrollable category rail for Classic List View.
    /// </summary>
    void DrawListCategories(KitCanvas canvas, List<string> categories, bool searching, UiRect r, float s)
    {
        canvas.Well(r, 5f);
        float pad = 6f * s;
        var innerR = new UiRect(r.X + pad, r.Y + pad, r.Width - pad * 2f - 8f * s, r.Height - pad * 2f);

        if (searching && categories.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No matches"), innerR, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        int count = categories.Count + 1;
        float rowH = 26f * s;
        float rowGap = 3f * s;
        float contentH = count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7980u);
        float scroll = canvas.Input.Scroll(scrollId, r, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        float px = 11.5f * s;

        for (int i = 0; i < count; i++)
        {
            string? key = i == 0 ? null : categories[i - 1];
            string label = key is null ? Loc.Tr("All") : CategoryDisplayName(key);
            var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);

            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
            {
                bool selected = string.Equals(_category, key, StringComparison.Ordinal);
                var hitR = rowR.Intersect(innerR);
                var (hovered, _, clicked, _, _) = hitR.Width > 0f && hitR.Height > 0f
                    ? canvas.Input.Interact(KitMotion.Id(0x7990u, i), hitR, focusable: true)
                    : (false, false, false, false, false);

                if (clicked)
                {
                    _category = key;
                    if (searching) _categoryPickedDuringSearch = key is not null;
                }

                if (selected)
                {
                    canvas.Renderer.Rect(rowR, UiTokens.Rgba(56, 46, 34, 0.92f), 3f * s, canvas.Tokens.BrassLight with { W = 0.72f }, 1.1f);
                }
                else if (hovered)
                {
                    canvas.Renderer.Rect(rowR, UiTokens.Rgba(40, 34, 28, 0.75f), 3f * s, canvas.Tokens.PlateRimSoft, 0.9f);
                }

                float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
                string fitted = canvas.Renderer.FitText(label, rowR.Width - 14f * s, px);
                var col = selected ? canvas.Tokens.PaperLight : hovered ? canvas.Tokens.Main : canvas.Tokens.Main with { W = 0.82f };
                canvas.Renderer.DrawText(fitted, rowR.X + 7f * s, ty, px, col);
            }

            y += rowH + rowGap;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, r, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws the scrollable, tier-grouped list of researches in the active category for Classic List View.
    /// </summary>
    void DrawListItems(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, string[] searchTerms, UiRect r, float s)
    {
        canvas.Well(r, 5f);
        float pad = 8f * s;
        var innerR = new UiRect(r.X + pad, r.Y + pad, r.Width - pad * 2f - 10f * s, r.Height - pad * 2f);

        var items = new List<ResearchTreeNode>(research.Tree.Count);
        for (int i = 0; i < research.Tree.Count; i++)
        {
            if (MatchesVisible(research.Tree[i], _category, searchTerms))
                items.Add(research.Tree[i]);
        }

        if (items.Count == 0)
        {
            canvas.DrawCenteredText(EmptyResearchText(searchTerms.Length > 0), innerR, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        items.Sort((a, b) =>
        {
            int lvl = Math.Max(1, a.Level).CompareTo(Math.Max(1, b.Level));
            if (lvl != 0) return lvl;
            int up = b.IsLevelUpgrade.CompareTo(a.IsLevelUpgrade);
            return up != 0 ? up : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        var queueRank = new Dictionary<string, int>(research.Queue.Count, StringComparer.Ordinal);
        for (int i = 0; i < research.Queue.Count; i++) queueRank[research.Queue[i].Id] = i + 1;

        // Count distinct tier headers for accurate scroll height.
        int tierHeaders = 0;
        int prevTier = -1;
        for (int i = 0; i < items.Count; i++)
        {
            int tier = Math.Max(1, items[i].Level);
            if (tier != prevTier)
            {
                tierHeaders++;
                prevTier = tier;
            }
        }

        float headerH = 22f * s;
        float rowH = (_showThumbnails ? 52f : 38f) * s;
        float rowGap = 4f * s;
        float contentH = tierHeaders * (headerH + rowGap) + items.Count * (rowH + rowGap) + 4f * s;
        ulong scrollId = KitMotion.Id(0x79A0u);
        float scroll = canvas.Input.Scroll(scrollId, r, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        int currentTier = -1;
        for (int i = 0; i < items.Count; i++)
        {
            var node = items[i];
            int tier = Math.Max(1, node.Level);
            if (tier != currentTier)
            {
                currentTier = tier;
                var hdrR = new UiRect(innerR.X, y, innerR.Width, headerH);
                if (hdrR.Y + hdrR.Height >= innerR.Y && hdrR.Y <= innerR.Y + innerR.Height)
                    MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Tier {1,num}", tier), hdrR, s);
                y += headerH + rowGap;
            }

            var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
            {
                int rank = queueRank.GetValueOrDefault(node.Id, 0);
                DrawListResearchRow(canvas, player, research, node, i, rowR, innerR, rank, s);
            }

            y += rowH + rowGap;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, r, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws a single research row inside the Classic List View.
    /// </summary>
    void DrawListResearchRow(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, ResearchTreeNode node, int idx,
        UiRect r, UiRect clipR, int queueRank, float s)
    {
        bool isAvailable = node.State == ResearchTreeNodeState.Available;
        bool isLocked = node.State == ResearchTreeNodeState.Locked;
        bool selected = string.Equals(_selectedId, node.Id, StringComparison.Ordinal);

        float qSz = 20f * s;
        float hitW = isAvailable ? MathF.Max(20f, r.Width - qSz - 10f * s) : r.Width;
        var hitR = new UiRect(r.X, r.Y, hitW, r.Height).Intersect(clipR);
        var (hovered, _, clicked, dbl, _) = hitR.Width > 0f && hitR.Height > 0f
            ? canvas.Input.Interact(KitMotion.Id(0x79B0u, idx), hitR, focusable: true)
            : (false, false, false, false, false);

        if (hovered) _hoveredId = node.Id;
        if (clicked)
        {
            _selectedId = node.Id;
            player.Production.ResearchFocus = node.Id;
        }

        if (dbl && isAvailable)
        {
            _selectedId = node.Id;
            player.Production.ResearchFocus = node.Id;
            player.Say(new QueueResearch(node.Id) { Tick = player.Session.CommandTick });
        }

        var (fill, rim) = node.State switch
        {
            ResearchTreeNodeState.Available => (UiTokens.Rgba(52, 44, 34, 0.90f),
                selected || hovered ? UiTokens.Hex(0xe8d5a8, 0.95f) : canvas.Tokens.BrassLight with { W = 0.45f }),
            ResearchTreeNodeState.Completed => (UiTokens.Rgba(38, 48, 30, 0.88f),
                canvas.Tokens.Good with { W = selected || hovered ? 0.90f : 0.50f }),
            ResearchTreeNodeState.Queued => (UiTokens.Rgba(50, 41, 30, 0.92f),
                UiTokens.Hex(0xe8d5a8, selected || hovered ? 0.95f : 0.72f)),
            ResearchTreeNodeState.Blocked => (UiTokens.Rgba(44, 28, 25, 0.88f),
                canvas.Tokens.BadBright with { W = selected || hovered ? 0.90f : 0.48f }),
            _ => (UiTokens.Rgba(24, 21, 19, 0.80f),
                selected || hovered ? UiTokens.Hex(0xe8d5a8, 0.68f) : canvas.Tokens.PlateRim with { W = 0.20f }),
        };
        canvas.Renderer.Rect(r, fill, 3f * s, rim, selected ? 1.8f : 1f, topHighlight: isLocked ? 0f : (hovered ? 0.10f : 0.04f));

        float lockedAlpha = isLocked ? (hovered || selected ? 0.74f : 0.46f) : 1f;
        if (lockedAlpha < 0.99f) canvas.Renderer.PushOpacity(lockedAlpha);

        float padX = 8f * s;
        float textLeft = r.X + padX;

        if (_showThumbnails && PickNodeIconUnlock(node) is { } iconUnlock)
        {
            float boxSz = MathF.Min(r.Height - 8f * s, 34f * s);
            var boxR = new UiRect(r.X + padX, r.Y + (r.Height - boxSz) * 0.5f, boxSz, boxSz);
            canvas.Renderer.Rect(boxR, UiTokens.Rgba(16, 13, 11, 0.90f), 2.5f * s, canvas.Tokens.PlateRimSoft, 0.9f);
            MeitouPanelHelpers.TryDrawUnlockIcon(canvas, player, iconUnlock,
                new UiRect(boxR.X + 1.5f * s, boxR.Y + 1.5f * s, boxSz - 3f * s, boxSz - 3f * s), radius: 1.5f * s);
            textLeft = boxR.X + boxSz + 7f * s;
        }

        float rightEdge = r.X + r.Width - padX;
        if (isAvailable)
        {
            var qR = new UiRect(r.X + r.Width - qSz - 5f * s, r.Y + (r.Height - qSz) * 0.5f, qSz, qSz);
            if (canvas.ForgedButton(KitMotion.Id(0x79C0u, idx), qR, "+", fontSize: 11f, uppercase: false, tooltip: Loc.Tr("Queue research")))
            {
                _selectedId = node.Id;
                player.Production.ResearchFocus = node.Id;
                player.Say(new QueueResearch(node.Id) { Tick = player.Session.CommandTick });
            }

            rightEdge = qR.X - 8f * s;
        }

        float px = 11.5f * s;
        float statusPx = 10.5f * s;
        string status = FormatNodeStatus(node, queueRank, research.Rate);
        float statusW = status.Length > 0 ? canvas.Renderer.MeasureText(status, statusPx) : 0f;
        if (status.Length > 0)
        {
            var stCol = isAvailable ? canvas.Tokens.BrassLight : NodeStatusColour(canvas, node);
            float sy = r.Y + (r.Height - canvas.Renderer.LineHeight(statusPx)) * 0.5f;
            canvas.Renderer.DrawText(status, rightEdge - statusW, sy, statusPx, stCol);
            rightEdge -= statusW + 10f * s;
        }

        float nameMaxW = MathF.Max(20f, rightEdge - textLeft);
        string title = node.MaxRepeats > 1
            ? string.Format(CultureInfo.InvariantCulture, "{0} ({1}/{2})", node.Name, node.TimesDone, node.MaxRepeats)
            : node.Name;
        var titleCol = isLocked ? canvas.Tokens.GreyedBright : isAvailable ? canvas.Tokens.PaperLight : canvas.Tokens.Main;

        bool showUnlock = _showThumbnails && node.UnlockPreviews.Count > 0;
        bool hasCost = node.State != ResearchTreeNodeState.Completed;
        float titleH = canvas.Renderer.LineHeight(px);
        float unlockH = showUnlock ? canvas.Renderer.LineHeight(UnlockSummaryPx(s)) : 0f;
        float costH = hasCost ? canvas.Renderer.LineHeight(CostSummaryPx(s)) : 0f;
        float progressNudge = node.Progress > 0.005f && hasCost ? 1.5f * s : 0f;
        float lineY = r.Y + MathF.Max(2f * s, (r.Height - titleH - unlockH - costH) * 0.5f - progressNudge);

        canvas.Renderer.DrawText(canvas.Renderer.FitText(title, nameMaxW, px), textLeft, lineY, px, titleCol);
        lineY += titleH;
        if (showUnlock)
        {
            DrawNodeUnlockLine(canvas, node, textLeft, nameMaxW, lineY, onPaper: false, isLocked, s);
            lineY += unlockH;
        }
        if (hasCost) DrawNodeCostLine(canvas, node, textLeft, nameMaxW, lineY, onPaper: false, s);

        if (node.Progress > 0.005f && node.State != ResearchTreeNodeState.Completed)
        {
            float bh = 2.5f * s;
            var trackR = new UiRect(r.X + 3f * s, r.Y + r.Height - bh - 1.5f * s, r.Width - 6f * s, bh);
            canvas.Renderer.Rect(trackR, UiTokens.Rgba(8, 6, 5, 0.85f), bh * 0.5f);
            canvas.Renderer.Rect(trackR with { Width = trackR.Width * Math.Clamp(node.Progress, 0f, 1f) }, canvas.Tokens.Good, bh * 0.5f);
        }

        if (lockedAlpha < 0.99f) canvas.Renderer.PopOpacity();
    }

    #endregion

    #region DAG Layout, Pan/Zoom & Lineage

    /// <summary>
    /// Collects distinct research categories sorted alphabetically, placing <c>Core</c> first and appending <see cref="UncategorizedKey"/> if any
    /// modded research has an empty category; completed research is left out while <see cref="_hideCompleted"/> is on.
    /// </summary>
    List<string> CollectCategories(IReadOnlyList<ResearchTreeNode> tree)
    {
        bool hasUncategorized = false;
        var cats = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tree.Count; i++)
        {
            if (IsCompletedHidden(tree[i])) continue;
            if (string.IsNullOrWhiteSpace(tree[i].Category)) hasUncategorized = true;
            else cats.Add(tree[i].Category);
        }

        var ordered = cats
            .OrderBy(c => c.Equals("core", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (hasUncategorized) ordered.Add(UncategorizedKey);
        return ordered;
    }

    /// <summary>
    /// Returns whether <paramref name="node"/> is completed research hidden by the Hide completed toggle.
    /// </summary>
    bool IsCompletedHidden(ResearchTreeNode node) =>
        _hideCompleted && node.State == ResearchTreeNodeState.Completed;

    /// <summary>
    /// Returns whether <paramref name="node"/> passes the active category, search, and Hide completed filters.
    /// </summary>
    bool MatchesVisible(ResearchTreeNode node, string? category, string[] terms) =>
        !IsCompletedHidden(node) && MatchesCategory(node, category) && MatchesSearch(node, terms);

    /// <summary>
    /// Returns the empty-view message for the active search and completed filter.
    /// </summary>
    string EmptyResearchText(bool searching) => searching ? Loc.Tr("No matching research")
        : _hideCompleted ? Loc.Tr("No unfinished research")
        : Loc.Tr("No research available");

    /// <summary>
    /// Returns whether <paramref name="node"/> belongs to the active <paramref name="category"/> filter.
    /// </summary>
    static bool MatchesCategory(ResearchTreeNode node, string? category)
    {
        if (category is null) return true;
        if (string.Equals(category, UncategorizedKey, StringComparison.Ordinal)) return string.IsNullOrWhiteSpace(node.Category);
        return string.Equals(node.Category, category, StringComparison.Ordinal);
    }

    /// <summary>
    /// Splits a search query into trimmed, non-empty whitespace-delimited terms.
    /// </summary>
    static string[] ParseSearchTerms(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Returns whether <paramref name="node"/> matches every term in <paramref name="terms"/> across its name, category, and unlocked items or
    /// buildings.
    /// </summary>
    static bool MatchesSearch(ResearchTreeNode node, string[] terms)
    {
        if (terms.Length == 0) return true;

        string categoryLabel = CategoryDisplayName(string.IsNullOrWhiteSpace(node.Category) ? UncategorizedKey : node.Category);
        for (int t = 0; t < terms.Length; t++)
        {
            string term = terms[t];
            if (node.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || categoryLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
                || MatchesAnyUnlock(node.UnlockPreviews, term))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns whether any unlocked building, item, or weapon grade in <paramref name="unlocks"/> contains <paramref name="term"/>.
    /// </summary>
    static bool MatchesAnyUnlock(IReadOnlyList<ResearchUnlockPreview> unlocks, string term)
    {
        for (int i = 0; i < unlocks.Count; i++)
        {
            if (unlocks[i].Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Collects the subset of <paramref name="categories"/> containing at least one visible node matching <paramref name="terms"/>, preserving their
    /// order.
    /// </summary>
    List<string> CollectMatchingCategories(IReadOnlyList<ResearchTreeNode> tree, List<string> categories, string[] terms)
    {
        var matched = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tree.Count; i++)
        {
            if (!MatchesVisible(tree[i], null, terms)) continue;

            string key = string.IsNullOrWhiteSpace(tree[i].Category) ? UncategorizedKey : tree[i].Category;
            matched.Add(key);
        }

        var ordered = new List<string>(matched.Count);
        for (int i = 0; i < categories.Count; i++)
        {
            if (matched.Contains(categories[i])) ordered.Add(categories[i]);
        }

        return ordered;
    }

    /// <summary>
    /// Counts visible nodes in <paramref name="tree"/> matching both <paramref name="category"/> and <paramref name="terms"/>.
    /// </summary>
    int CountMatchingNodes(IReadOnlyList<ResearchTreeNode> tree, string? category, string[] terms)
    {
        int count = 0;
        for (int i = 0; i < tree.Count; i++)
        {
            if (MatchesVisible(tree[i], category, terms)) count++;
        }

        return count;
    }

    /// <summary>
    /// Recomputes the topological column/row DAG layout when the research snapshot tree, active category, search query, thumbnail mode, or
    /// completed filter changes.
    /// </summary>
    void EnsureLayout(IReadOnlyList<ResearchTreeNode> tree, string? category, string searchKey, string[] searchTerms)
    {
        if (ReferenceEquals(_layout.SourceTree, tree)
            && string.Equals(_layout.Category, category, StringComparison.Ordinal)
            && string.Equals(_layout.Search, searchKey, StringComparison.Ordinal)
            && _layout.ShowThumbnails == _showThumbnails
            && _layout.HideCompleted == _hideCompleted)
        {
            return;
        }

        _layout.SourceTree = tree;
        _layout.Category = category;
        _layout.Search = searchKey;
        _layout.ShowThumbnails = _showThumbnails;
        _layout.HideCompleted = _hideCompleted;
        _layout.Nodes.Clear();
        _layout.ById.Clear();
        _layout.Edges.Clear();
        _layout.Columns.Clear();

        var filtered = new List<int>(tree.Count);
        for (int i = 0; i < tree.Count; i++)
        {
            if (MatchesVisible(tree[i], category, searchTerms))
                filtered.Add(i);
        }

        if (filtered.Count == 0)
        {
            _layout.GraphWidth = 0f;
            _layout.GraphHeight = 0f;
            return;
        }

        var idToLocal = new Dictionary<string, int>(filtered.Count, StringComparer.Ordinal);
        for (int i = 0; i < filtered.Count; i++) idToLocal[tree[filtered[i]].Id] = i;

        // 1. Build in-view prerequisite & dependent adjacency lists, then assign columns via cycle-safe topological layering.
        int n = filtered.Count;
        var cols = new int[n];
        var prereqs = new List<int>[n];
        var dependents = new List<int>[n];
        var inDegree = new int[n];

        for (int i = 0; i < n; i++)
        {
            cols[i] = Math.Max(0, tree[filtered[i]].Level - 1);
            prereqs[i] = [];
            dependents[i] = [];
        }

        for (int i = 0; i < n; i++)
        {
            var node = tree[filtered[i]];
            for (int p = 0; p < node.PrerequisiteIds.Count; p++)
            {
                if (idToLocal.TryGetValue(node.PrerequisiteIds[p], out int pid) && pid != i && !prereqs[i].Contains(pid))
                {
                    prereqs[i].Add(pid);
                    dependents[pid].Add(i);
                    inDegree[i]++;
                }
            }
        }

        var visited = new bool[n];
        var ready = new Queue<int>();
        for (int i = 0; i < n; i++)
            if (inDegree[i] == 0) ready.Enqueue(i);

        int processed = 0;
        while (processed < n)
        {
            if (ready.Count == 0)
            {
                // Cycle in a mod's research prerequisites: break it cleanly at the lowest-level unvisited node.
                int best = -1;
                for (int i = 0; i < n; i++)
                {
                    if (!visited[i] && (best < 0 || cols[i] < cols[best]))
                        best = i;
                }

                if (best < 0) break;
                ready.Enqueue(best);
            }

            int u = ready.Dequeue();
            if (visited[u]) continue;
            visited[u] = true;
            processed++;

            for (int d = 0; d < dependents[u].Count; d++)
            {
                int v = dependents[u][d];
                if (visited[v]) continue;
                if (cols[u] + 1 > cols[v]) cols[v] = cols[u] + 1;
                inDegree[v]--;
                if (inDegree[v] <= 0) ready.Enqueue(v);
            }
        }

        // Compress unused column gaps so single-category views stay compact and clean.
        var usedCols = cols.Distinct().OrderBy(c => c).ToList();
        var colRemap = new Dictionary<int, int>(usedCols.Count);
        for (int i = 0; i < usedCols.Count; i++) colRemap[usedCols[i]] = i;
        for (int i = 0; i < cols.Length; i++) cols[i] = colRemap[cols[i]];

        // 2. Group nodes by column and run barycenter ordering to minimize crossing edges.
        int colCount = usedCols.Count;
        var buckets = new List<int>[colCount];
        for (int c = 0; c < colCount; c++) buckets[c] = [];
        for (int i = 0; i < n; i++) buckets[cols[i]].Add(i);

        // Sort initial column: level upgrades first, then category, then name.
        for (int c = 0; c < colCount; c++)
        {
            buckets[c].Sort((a, b) =>
            {
                var na = tree[filtered[a]];
                var nb = tree[filtered[b]];
                int up = nb.IsLevelUpgrade.CompareTo(na.IsLevelUpgrade);
                if (up != 0) return up;
                int catCmp = string.Compare(na.Category, nb.Category, StringComparison.OrdinalIgnoreCase);
                return catCmp != 0 ? catCmp : string.Compare(na.Name, nb.Name, StringComparison.OrdinalIgnoreCase);
            });
        }

        var rowOf = new float[n];
        for (int sweep = 0; sweep < 2; sweep++)
        {
            for (int c = 0; c < colCount; c++)
                for (int rIdx = 0; rIdx < buckets[c].Count; rIdx++) rowOf[buckets[c][rIdx]] = rIdx;

            for (int c = 1; c < colCount; c++)
            {
                buckets[c].Sort((a, b) =>
                {
                    float ba = Barycenter(prereqs[a], rowOf);
                    float bb = Barycenter(prereqs[b], rowOf);
                    int cmp = ba.CompareTo(bb);
                    return cmp != 0 ? cmp : string.Compare(tree[filtered[a]].Name, tree[filtered[b]].Name, StringComparison.OrdinalIgnoreCase);
                });
            }
        }

        // 3. Emit final LayoutNodes, column metadata, and edges.
        float nodeW = ActiveNodeW;
        float nodeH = ActiveNodeH;
        float maxW = 0f, maxH = 0f;
        var localToLayout = new int[n];
        for (int c = 0; c < colCount; c++)
        {
            float cx = GraphPadX + c * (nodeW + ColGap);
            int minLvl = int.MaxValue, maxLvl = 0;
            for (int rIdx = 0; rIdx < buckets[c].Count; rIdx++)
            {
                int local = buckets[c][rIdx];
                int nodeIdx = filtered[local];
                var node = tree[nodeIdx];
                int lvl = Math.Max(1, node.Level);
                if (lvl < minLvl) minLvl = lvl;
                if (lvl > maxLvl) maxLvl = lvl;

                float cy = GraphPadY + rIdx * (nodeH + RowGap);
                var rect = new UiRect(cx, cy, nodeW, nodeH);
                int layoutIdx = _layout.Nodes.Count;
                localToLayout[local] = layoutIdx;
                _layout.ById[node.Id] = layoutIdx;
                _layout.Nodes.Add(new(nodeIdx, c, rIdx, rect));

                maxW = MathF.Max(maxW, rect.X + rect.Width + GraphPadX);
                maxH = MathF.Max(maxH, rect.Y + rect.Height + GraphPadY);
            }

            _layout.Columns.Add((c, cx, minLvl == int.MaxValue ? 1 : minLvl, Math.Max(1, maxLvl)));
        }

        for (int i = 0; i < n; i++)
        {
            int toLayout = localToLayout[i];
            for (int p = 0; p < prereqs[i].Count; p++)
                _layout.Edges.Add((localToLayout[prereqs[i][p]], toLayout));
        }

        _layout.GraphWidth = maxW;
        _layout.GraphHeight = maxH;
    }

    /// <summary>
    /// Computes the average row index of a node's in-view prerequisites (or a large fallback so unlinked nodes settle neatly below chains).
    /// </summary>
    static float Barycenter(List<int> prereqs, float[] rowOf)
    {
        if (prereqs.Count == 0) return 10000f;
        float sum = 0f;
        for (int i = 0; i < prereqs.Count; i++) sum += rowOf[prereqs[i]];
        return sum / prereqs.Count;
    }

    /// <summary>
    /// Handles smooth drag panning (left or middle button) and cursor-centered wheel zooming inside <paramref name="viewR"/>.
    /// </summary>
    void HandleCanvasPanZoom(KitCanvas canvas, PlayerInterface player, UiRect viewR, float s)
    {
        var input = canvas.Input;
        var ptr = input.Pointer;
        bool inside = input.Hovers(viewR);

        float wheel = input.ConsumeWheel(viewR);
        if (MathF.Abs(wheel) > 0.001f)
        {
            float oldEff = _zoom * s;
            float nextZoom = Math.Clamp(_zoom * (1f + wheel * 0.11f), MinZoom, MaxZoom);
            float newEff = nextZoom * s;
            var graphAtCursor = new Vector2((ptr.X - viewR.X) / oldEff - _pan.X, (ptr.Y - viewR.Y) / oldEff - _pan.Y);
            _zoom = nextZoom;
            _pan = new Vector2((ptr.X - viewR.X) / newEff - graphAtCursor.X, (ptr.Y - viewR.Y) / newEff - graphAtCursor.Y);
        }

        // The pan button from bindings (default Middle; may be any mouse button).
        MouseButton? panButton = PanMapButton(player);
        bool panJustPressed = panButton is { } pb && inside && input.ButtonJustPressed(pb);
        bool panDown = panButton is { } pd && input.ButtonDown(pd);

        if (inside && (input.LeftJustPressed || input.MiddleJustPressed || panJustPressed))
        {
            _panLast = ptr;
            _panStart = ptr;
            _panDragged = false;
        }

        if (_panLast is { } prev)
        {
            if (input.LeftDown || input.MiddleDown || panDown)
            {
                var delta = ptr - prev;
                _pan += delta / MathF.Max(0.1f, _zoom * s);
                _panLast = ptr;
                if (Vector2.Distance(ptr, _panStart) >= PlayerInterface.DragThreshold) _panDragged = true;
            }
            else
            {
                _panLast = null;
            }
        }

        ClampPan(viewR, s);
    }

    /// <summary>
    /// The mouse button bound to <see cref="InputAction.PanMap"/>, if any: the button that pans the tech tree canvas.
    /// </summary>
    static MouseButton? PanMapButton(PlayerInterface player)
    {
        foreach (var binding in player.Session.Bindings.Get(InputAction.PanMap))
            if (binding.IsMouse) return binding.Button;

        return null;
    }

    /// <summary>
    /// Clamps <see cref="_pan"/> so the tech tree cannot be dragged or zoomed far away from the viewport center.
    /// </summary>
    void ClampPan(UiRect viewR, float s)
    {
        if (_layout.GraphWidth <= 1f || _layout.GraphHeight <= 1f) return;

        float eff = MathF.Max(0.1f, _zoom * s);
        float viewW = viewR.Width / eff;
        float viewH = viewR.Height / eff;
        float marginX = MathF.Min(viewW * 0.25f, 180f);
        float marginY = MathF.Min(viewH * 0.25f, 160f);

        float minX, maxX;
        if (_layout.GraphWidth <= viewW)
        {
            minX = 0f;
            maxX = viewW - _layout.GraphWidth;
        }
        else
        {
            minX = viewW - _layout.GraphWidth - marginX;
            maxX = marginX;
        }

        float minY, maxY;
        if (_layout.GraphHeight <= viewH)
        {
            minY = 0f;
            maxY = viewH - _layout.GraphHeight;
        }
        else
        {
            minY = viewH - _layout.GraphHeight - marginY;
            maxY = marginY;
        }

        _pan = new Vector2(Math.Clamp(_pan.X, minX, maxX), Math.Clamp(_pan.Y, minY, maxY));
    }

    /// <summary>
    /// Fits the current category's tech tree cleanly into <paramref name="canvasR"/>.
    /// </summary>
    void FitGraph(UiRect canvasR, float s)
    {
        if (_layout.GraphWidth <= 1f || _layout.GraphHeight <= 1f) return;

        float viewW = MathF.Max(20f, canvasR.Width - 6f * s);
        float viewH = MathF.Max(20f, canvasR.Height - 32f * s);
        float zx = viewW / (_layout.GraphWidth * s);
        float zy = viewH / (_layout.GraphHeight * s);
        _zoom = Math.Clamp(MathF.Min(zx, zy), MinZoom, 1.00f);

        float eff = _zoom * s;
        float freeX = viewW / eff - _layout.GraphWidth;
        float freeY = viewH / eff - _layout.GraphHeight;
        _pan = new Vector2(MathF.Max(0f, freeX * 0.5f), MathF.Max(0f, freeY * 0.25f));
    }

    /// <summary>
    /// Selects <paramref name="nodeId"/>, clears an active search if it hides the target, switches to its category if outside the active filter, and
    /// schedules centering the viewport on it.
    /// </summary>
    void JumpToNode(KitCanvas canvas, IReadOnlyList<ResearchTreeNode> tree, string nodeId)
    {
        _selectedId = nodeId;
        var terms = ParseSearchTerms(_search);
        for (int i = 0; i < tree.Count; i++)
        {
            if (tree[i].Id != nodeId) continue;

            if (terms.Length > 0 && !MatchesSearch(tree[i], terms))
            {
                _search = "";
                _lastSearch = "";
                _categoryPickedDuringSearch = false;
                CancelEdit(canvas.Input);
            }

            if (_category is not null && !MatchesCategory(tree[i], _category))
                _category = string.IsNullOrWhiteSpace(tree[i].Category) ? UncategorizedKey : tree[i].Category;

            if (IsCompletedHidden(tree[i]))
            {
                _hideCompleted = false;
                _needsFit = true;
            }

            break;
        }

        _centerOnId = nodeId;
    }

    /// <summary>
    /// Pans the canvas so <paramref name="nodeId"/> sits in the center of <paramref name="canvasR"/>.
    /// </summary>
    void CenterOnNode(string nodeId, UiRect canvasR, float s)
    {
        if (!_layout.ById.TryGetValue(nodeId, out int idx)) return;
        var rect = _layout.Nodes[idx].GraphRect;
        float eff = _zoom * s;
        _pan = new Vector2(canvasR.Width * 0.5f / eff - (rect.X + rect.Width * 0.5f),
            canvasR.Height * 0.5f / eff - (rect.Y + rect.Height * 0.5f));
        ClampPan(canvasR, s);
    }

    /// <summary>
    /// Computes the upstream ancestor and downstream descendant layout indices of <paramref name="focusIdx"/> for lineage edge/node highlighting.
    /// </summary>
    void ComputeLineage(int focusIdx)
    {
        _upstream.Clear();
        _downstream.Clear();
        if (focusIdx < 0) return;

        _upstream.Add(focusIdx);
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < _layout.Edges.Count; i++)
            {
                var (from, to) = _layout.Edges[i];
                if (_upstream.Contains(to) && _upstream.Add(from)) changed = true;
            }
        }

        _downstream.Add(focusIdx);
        changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < _layout.Edges.Count; i++)
            {
                var (from, to) = _layout.Edges[i];
                if (_downstream.Contains(from) && _downstream.Add(to)) changed = true;
            }
        }
    }

    /// <summary>
    /// Transforms a rectangle in graph coordinates to framebuffer screen pixels inside <paramref name="viewR"/>.
    /// </summary>
    UiRect GraphToScreen(UiRect g, UiRect viewR, float effScale) =>
        new(viewR.X + (g.X + _pan.X) * effScale, viewR.Y + (g.Y + _pan.Y) * effScale, g.Width * effScale, g.Height * effScale);

    #endregion
}
