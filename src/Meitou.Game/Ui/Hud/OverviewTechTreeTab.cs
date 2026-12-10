using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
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
    /// Cached DAG layout for the currently filtered category.
    /// </summary>
    sealed class TreeLayout
    {
        public IReadOnlyList<ResearchTreeNode> SourceTree = [];
        public string? Category;
        public readonly List<LayoutNode> Nodes = [];
        public readonly Dictionary<string, int> ById = new(StringComparer.Ordinal);
        public readonly List<(int From, int To)> Edges = [];
        public readonly List<(int Column, float X, int MinLevel, int MaxLevel)> Columns = [];
        public float GraphWidth;
        public float GraphHeight;
    }

    /// <summary>
    /// Node card dimensions and spacing in graph units.
    /// </summary>
    const float NodeW = 224f, NodeH = 68f, ColGap = 48f, RowGap = 14f, GraphPadX = 28f, GraphPadY = 44f;

    /// <summary>
    /// Minimum and maximum tree canvas zoom levels.
    /// </summary>
    const float MinZoom = 0.45f, MaxZoom = 1.35f;

    #endregion

    #region Fields

    /// <summary>
    /// Cached graph layout for the active category and snapshot tree.
    /// </summary>
    readonly TreeLayout _layout = new();

    /// <summary>
    /// Active category filter (null = All categories).
    /// </summary>
    string? _category;

    /// <summary>
    /// Whether the default initial category has been picked once.
    /// </summary>
    bool _categoryInitialized;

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
    /// Active canvas pan drag last pointer position (null when not dragging).
    /// </summary>
    Vector2? _panLast;

    /// <summary>
    /// Active queue reorder drag index (-1 when not dragging).
    /// </summary>
    int _dragQueueIndex = -1;

    /// <summary>
    /// Ancestor and descendant node sets for the currently highlighted node (reused across frames).
    /// </summary>
    readonly HashSet<int> _upstream = [];
    readonly HashSet<int> _downstream = [];

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the node-based Research Tech Tree tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var research = player.Session.CurrentSnapshot.Research;
        var tree = research.Tree;
        var categories = CollectCategories(tree);

        if (!_categoryInitialized && categories.Count > 0)
        {
            _categoryInitialized = true;
            _category = categories.Contains("core", StringComparer.OrdinalIgnoreCase)
                ? categories.First(c => c.Equals("core", StringComparison.OrdinalIgnoreCase))
                : categories[0];
            _needsFit = true;
        }
        else if (_category is not null && !categories.Contains(_category, StringComparer.Ordinal))
        {
            _category = categories.FirstOrDefault();
            _needsFit = true;
        }

        EnsureLayout(tree, _category);

        float topH = 30f * s;
        float topGap = 8f * s;
        var topR = new UiRect(r.X, r.Y, r.Width, topH);
        var bodyR = new UiRect(r.X, topR.Y + topH + topGap, r.Width, MathF.Max(120f, r.Height - topH - topGap));

        DrawTopControls(canvas, categories, topR, s);

        float sideGap = 10f * s;
        float sideW = Math.Clamp(bodyR.Width * 0.29f, 280f * s, 340f * s);
        var canvasR = new UiRect(bodyR.X, bodyR.Y, bodyR.Width - sideW - sideGap, bodyR.Height);
        var sideR = new UiRect(canvasR.X + canvasR.Width + sideGap, bodyR.Y, sideW, bodyR.Height);

        if (_needsFit)
        {
            FitGraph(canvasR, s);
            _needsFit = false;
        }

        if (_centerOnId is { } focusId)
        {
            CenterOnNode(focusId, canvasR, s);
            _centerOnId = null;
        }

        _hoveredId = null;
        DrawTreeCanvas(canvas, player, research, canvasR, s);
        DrawSidebar(canvas, player, research, sideR, s);
    }

    #endregion

    #region Top Category & Zoom Strip

    /// <summary>
    /// Draws the scrollable category filter pills (<c>All</c> + each research category) and right-aligned <c>Fit</c> / <c>-</c> / <c>+</c> zoom
    /// controls.
    /// </summary>
    void DrawTopControls(KitCanvas canvas, List<string> categories, UiRect r, float s)
    {
        float gap = 5f * s;
        float zoomBtnW = 28f * s;
        float fitW = 46f * s;
        float rightControlsW = fitW + zoomBtnW * 2f + gap * 2f;

        var zoomInR = new UiRect(r.X + r.Width - zoomBtnW, r.Y, zoomBtnW, r.Height);
        var zoomOutR = new UiRect(zoomInR.X - gap - zoomBtnW, r.Y, zoomBtnW, r.Height);
        var fitR = new UiRect(zoomOutR.X - gap - fitW, r.Y, fitW, r.Height);

        if (canvas.ForgedButton(KitMotion.Id(0x7800u, 0), fitR, Loc.Tr("Fit"), fontSize: 11f)) _needsFit = true;
        if (canvas.ForgedButton(KitMotion.Id(0x7800u, 1), zoomOutR, "-", fontSize: 13f, uppercase: false))
            _zoom = Math.Clamp(_zoom - 0.14f, MinZoom, MaxZoom);
        if (canvas.ForgedButton(KitMotion.Id(0x7800u, 2), zoomInR, "+", fontSize: 13f, uppercase: false))
            _zoom = Math.Clamp(_zoom + 0.14f, MinZoom, MaxZoom);

        var railR = new UiRect(r.X, r.Y, MathF.Max(60f, r.Width - rightControlsW - 10f * s), r.Height);
        canvas.Renderer.PushClip(railR);

        float x = railR.X;
        float padX = 10f * s;
        float chipPx = 11f * s;

        // "All" pill first
        string allLbl = Loc.Tr("All");
        float allW = MathF.Max(42f * s, canvas.Renderer.MeasureText(allLbl, chipPx, 0.5f * s, uppercase: true) + padX * 2f);
        if (DrawCategoryPill(canvas, KitMotion.Id(0x7810u, 0), new UiRect(x, railR.Y, allW, railR.Height), allLbl, _category is null, s))
        {
            _category = null;
            _needsFit = true;
        }

        x += allW + gap;
        for (int i = 0; i < categories.Count; i++)
        {
            string cat = categories[i];
            float w = MathF.Max(54f * s, canvas.Renderer.MeasureText(cat, chipPx, 0.5f * s, uppercase: true) + padX * 2f);
            if (x > railR.X + railR.Width) break;

            bool selected = string.Equals(_category, cat, StringComparison.Ordinal);
            if (DrawCategoryPill(canvas, KitMotion.Id(0x7810u, i + 1), new UiRect(x, railR.Y, w, railR.Height), cat, selected, s))
            {
                _category = cat;
                _needsFit = true;
            }

            x += w + gap;
        }

        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Draws a single category filter chip (parchment when active, forged button when inactive).
    /// </summary>
    static bool DrawCategoryPill(KitCanvas canvas, ulong id, UiRect pillR, string label, bool selected, float s)
    {
        if (selected)
        {
            canvas.PaperCard(pillR, 4f, brightness: 1.02f, dropShadow: false);
            canvas.DrawCenteredText(label, pillR, 11f * s, canvas.Tokens.Secondary, 0.5f * s, uppercase: true);
            return canvas.Input.Interact(id, pillR, focusable: true, silent: true).Clicked;
        }

        return canvas.ForgedButton(id, pillR, label, selected: false, fontSize: 11f);
    }

    #endregion

    #region Node-Based Tech Tree Canvas

    /// <summary>
    /// Draws the pan/zoomable drafting-board canvas with tier columns, orthogonal dependency edges, and tactile parchment/iron research nodes.
    /// </summary>
    void DrawTreeCanvas(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, UiRect r, float s)
    {
        canvas.Well(r, 5f);
        float inset = 3f * s;
        var viewR = new UiRect(r.X + inset, r.Y + inset, MathF.Max(20f, r.Width - inset * 2f), MathF.Max(20f, r.Height - inset * 2f));

        // Warm weathered drafting-board tint so the canvas reads as an aged workshop chart rather than pure black.
        canvas.Renderer.Rect(viewR, UiTokens.Rgba(34, 28, 22, 0.94f), 3f * s);

        if (_layout.Nodes.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No research available"), viewR, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        HandleCanvasPanZoom(canvas, viewR, s);

        // Build queue index lookup for fast #1/#2 badge drawing.
        var queueRank = new Dictionary<string, int>(research.Queue.Count, StringComparer.Ordinal);
        for (int i = 0; i < research.Queue.Count; i++) queueRank[research.Queue[i].Id] = i + 1;

        float effScale = _zoom * s;
        var ptr = canvas.Input.Pointer;
        bool ptrInView = !canvas.Input.BlockedByWindow && viewR.Contains(ptr.X, ptr.Y);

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
    /// Draws subtle alternating vertical tier bands and pinned parchment <c>TIER N</c> header plaques across the drafting canvas.
    /// </summary>
    void DrawTierColumns(KitCanvas canvas, UiRect viewR, float effScale, float s)
    {
        float colStride = (NodeW + ColGap) * effScale;
        float headerH = 22f * s;

        for (int i = 0; i < _layout.Columns.Count; i++)
        {
            var col = _layout.Columns[i];
            float colX = viewR.X + (col.X - ColGap * 0.45f + _pan.X) * effScale;
            float colW = (NodeW + ColGap * 0.90f) * effScale;

            if ((i & 1) == 1)
                canvas.Renderer.Rect(new UiRect(colX, viewR.Y, colW, viewR.Height), UiTokens.Rgba(196, 174, 140, 0.032f));

            if (i > 0)
                canvas.Renderer.Rect(new UiRect(colX, viewR.Y, 1f, viewR.Height), UiTokens.Rgba(175, 166, 139, 0.10f));

            // Forged iron tier plaque along top edge of column
            float plaqueW = MathF.Min(MathF.Max(78f * s, NodeW * effScale * 0.72f), colW - 8f * s);
            float plaqueX = colX + (colW - plaqueW) * 0.5f;
            var plaqueR = new UiRect(plaqueX, viewR.Y + 6f * s, plaqueW, headerH);
            if (plaqueR.X + plaqueR.Width >= viewR.X && plaqueR.X <= viewR.X + viewR.Width)
            {
                canvas.Renderer.Rect(plaqueR, UiTokens.Rgba(34, 28, 24, 0.94f), 3f * s, canvas.Tokens.BrassLight with { W = 0.36f }, 1f);
                string tierText = Loc.Tr("Tier {1,num}", i + 1);
                canvas.DrawCenteredText(tierText, plaqueR, 10.5f * s, canvas.Tokens.BrassLight, 0.6f * s, uppercase: true);
            }
        }

        _ = colStride;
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

        if (clicked)
        {
            _selectedId = node.Id;
            player.Production.ResearchFocus = node.Id;
        }

        if (dbl && node.State == ResearchTreeNodeState.Available)
        {
            player.Production.ResearchFocus = node.Id;
            player.Say(new QueueResearch(node.Id) { Tick = player.Session.World.Tick });
        }

        float alpha = onLineage ? 1f : 0.42f;
        if (alpha < 0.99f) canvas.Renderer.PushOpacity(alpha);

        bool isAvailable = node.State == ResearchTreeNodeState.Available;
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
                ResearchTreeNodeState.Blocked => (UiTokens.Rgba(48, 30, 26, 0.94f), canvas.Tokens.BadBright with { W = selected || hovered ? 0.95f : 0.68f }),
                _ => (UiTokens.Rgba(34, 29, 25, 0.92f), selected || hovered ? UiTokens.Hex(0xe8d5a8, 0.85f) : canvas.Tokens.PlateRim with { W = 0.36f }),
            };
            canvas.Renderer.Rect(r, fill, rad, rim, selected ? 2.2f : 1.2f, topHighlight: hovered ? 0.14f : 0.06f);
        }

        float padX = 7f * effScale;
        float padY = 5f * effScale;
        float titlePx = MathF.Max(9.5f, 11.5f * effScale);
        float metaPx = MathF.Max(8.5f, 9.8f * effScale);

        // Optional left-side unlock thumbnail (building, item, weapon, armour, or quality-graded blade)
        float textLeft = r.X + padX;
        if (PickNodeIconUnlock(node) is { } iconUnlock)
        {
            float iconBoxSz = MathF.Max(22f, r.Height - padY * 2f - (node.Progress > 0.005f ? 3f * effScale : 0f));
            var iconBoxR = new UiRect(r.X + padX, r.Y + padY, iconBoxSz, iconBoxSz);
            var wellBg = isAvailable ? UiTokens.Rgba(26, 22, 18, 0.88f) : UiTokens.Rgba(16, 13, 11, 0.90f);
            var wellRim = iconUnlock.Grade is int grade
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
            : node.State == ResearchTreeNodeState.Locked
                ? canvas.Tokens.Main with { W = 0.82f }
                : canvas.Tokens.PaperLight;

        float rightReserve = isAvailable ? 22f * effScale : 0f;
        string name = canvas.Renderer.FitText(node.Name, MathF.Max(14f, textAvailW - rightReserve), titlePx);
        canvas.Renderer.DrawText(name, textLeft, r.Y + padY, titlePx, titleCol);

        // Quick-queue "+" button directly on Available parchment nodes
        if (isAvailable)
        {
            float qSz = 18f * effScale;
            var qR = new UiRect(r.X + r.Width - qSz - 5f * effScale, r.Y + 5f * effScale, qSz, qSz);
            if (canvas.ForgedButton(KitMotion.Id(0x78A0u, layoutIdx), qR, "+", fontSize: MathF.Max(9f, 11f * _zoom), uppercase: false,
                tooltip: Loc.Tr("Queue research")))
            {
                _selectedId = node.Id;
                player.Production.ResearchFocus = node.Id;
                player.Say(new QueueResearch(node.Id) { Tick = player.Session.World.Tick });
            }
        }

        // Middle row: unlocked building/item summary, or weapon quality grade name in Kenshi's exact grade colour
        DrawNodeUnlockLine(canvas, node, textLeft, textAvailW, r.Y + padY + canvas.Renderer.LineHeight(titlePx) + 2f * effScale, isAvailable, effScale);

        // Bottom row: Level + Repeat + Status / Time
        float metaY = r.Y + r.Height - padY - canvas.Renderer.LineHeight(metaPx) - (node.Progress > 0.005f ? 3f * effScale : 0f);
        string leftMeta = node.MaxRepeats > 1
            ? string.Format(CultureInfo.InvariantCulture, "L{0} ({1}/{2})", node.Level, node.TimesDone, node.MaxRepeats)
            : string.Format(CultureInfo.InvariantCulture, "L{0}", node.Level);
        var metaCol = isAvailable ? canvas.Tokens.Secondary with { W = 0.72f } : canvas.Tokens.Main with { W = 0.65f };
        canvas.Renderer.DrawText(leftMeta, textLeft, metaY, metaPx, metaCol);

        string rightMeta = node.State switch
        {
            ResearchTreeNodeState.Completed => Loc.Tr("Done"),
            ResearchTreeNodeState.Queued => string.Format(CultureInfo.InvariantCulture, "#{0} {1}", queueRank,
                ProductionWindows.ResearchTime(node.Hours, node.Progress, research.Rate, false)),
            ResearchTreeNodeState.Available => ProductionWindows.ResearchTime(node.Hours, node.Progress, research.Rate, false),
            ResearchTreeNodeState.Blocked when node.BenchTooLow => Loc.Tr("Bench L{1,num}", node.Level),
            ResearchTreeNodeState.Blocked when !node.Affordable => Loc.Tr("Cost"),
            _ when node.BlueprintOnly => Loc.Tr("Blueprint"),
            _ => Loc.Tr("Locked"),
        };
        var rightCol = node.State switch
        {
            ResearchTreeNodeState.Completed => canvas.Tokens.Good,
            ResearchTreeNodeState.Queued => UiTokens.Hex(0xe8d5a8),
            ResearchTreeNodeState.Available => canvas.Tokens.Secondary,
            ResearchTreeNodeState.Blocked => UiTokens.Hex(0xe07a68),
            _ => canvas.Tokens.Main with { W = 0.64f },
        };
        float rmW = canvas.Renderer.MeasureText(rightMeta, metaPx);
        canvas.Renderer.DrawText(rightMeta, r.X + r.Width - padX - rmW, metaY, metaPx, rightCol);

        // Progress bar hairline along bottom of Queued or partially researched nodes
        if (node.Progress > 0.005f && node.State != ResearchTreeNodeState.Completed)
        {
            float bh = MathF.Max(2f, 3f * effScale);
            var trackR = new UiRect(r.X + 4f * effScale, r.Y + r.Height - bh - 2f * effScale, r.Width - 8f * effScale, bh);
            canvas.Renderer.Rect(trackR, UiTokens.Rgba(8, 6, 5, 0.85f), bh * 0.5f);
            canvas.Renderer.Rect(trackR with { Width = trackR.Width * Math.Clamp(node.Progress, 0f, 1f) }, canvas.Tokens.Good, bh * 0.5f);
        }

        if (alpha < 0.99f) canvas.Renderer.PopOpacity();
    }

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
    /// Draws the middle unlock preview line on a tree node: weapon quality grades in Kenshi's exact grade colour (<c>ItemGrade0..4</c>), or a
    /// concise summary of unlocked buildings/items (e.g. <c>Storm House</c>, <c>Armour Storage +4</c>).
    /// </summary>
    static void DrawNodeUnlockLine(KitCanvas canvas, ResearchTreeNode node, float x, float maxW, float y, bool onPaper, float effScale)
    {
        var unlocks = node.UnlockPreviews;
        if (unlocks.Count == 0) return;

        float px = MathF.Max(8.8f, 10.2f * effScale);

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
            var col = GradeColour(primary.Grade!.Value, onPaper);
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
        var textCol = onPaper ? canvas.Tokens.GoodOnPaper : UiTokens.Hex(0xb8c49a, 0.92f);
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
        DrawNodeKey(canvas, ref x, legR, ty, px, canvas.Tokens.Good, Loc.Tr("Completed"), s);
        DrawNodeKey(canvas, ref x, legR, ty, px, UiTokens.Hex(0xe8d5a8), Loc.Tr("Queued"), s);
        DrawNodeKey(canvas, ref x, legR, ty, px, canvas.Tokens.BadBright, Loc.Tr("Blocked"), s);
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
    void DrawSidebar(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, UiRect r, float s)
    {
        float queueH = MathF.Round(r.Height * 0.36f);
        float gap = 10f * s;
        var queueR = new UiRect(r.X, r.Y, r.Width, queueH);
        var dossierR = new UiRect(r.X, r.Y + queueH + gap, r.Width, MathF.Max(120f, r.Height - queueH - gap));

        DrawQueuePanel(canvas, player, research, queueR, s);
        DrawDossierCard(canvas, player, research, dossierR, s);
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

        if (count == 0)
        {
            string msg = research.BenchLevel <= 0
                ? Loc.Tr("You currently have no research facilities. Build a research bench and assign someone to work there.")
                : Loc.Tr("No research queued. Double-click an available parchment node or use Queue Research.");
            canvas.Renderer.DrawWrappedText(msg, innerR.X + 6f * s, innerR.Y + 8f * s, innerR.Width - 12f * s, 11.5f * s,
                research.BenchLevel <= 0 ? canvas.Tokens.BadBright : canvas.Tokens.GreyedBright, 1.5f * s);
            _dragQueueIndex = -1;
            return;
        }

        float rowH = 26f * s, rowGap = 4f * s;
        float contentH = count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x78C0u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        int dropTarget = -1;
        for (int i = 0; i < count; i++)
        {
            var (qid, qname, progress, hours) = research.Queue[i];
            var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
            {
                bool active = i == 0;
                var bg = active ? UiTokens.Rgba(42, 35, 28, 0.88f) : UiTokens.Rgba(24, 20, 18, 0.74f);
                var border = _dragQueueIndex == i ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft;
                canvas.Renderer.Rect(rowR, bg, 3f * s, border, 1f);

                if (progress > 0.005f)
                {
                    var barR = new UiRect(rowR.X + 2f, rowR.Y + rowR.Height - 3.5f * s, (rowR.Width - 4f) * Math.Clamp(progress, 0f, 1f), 2.5f * s);
                    canvas.Renderer.Rect(barR, canvas.Tokens.Good, 1f * s);
                }

                var hitR = new UiRect(rowR.X, rowR.Y, rowR.Width - 42f * s, rowR.Height).Intersect(innerR);
                var (_, pressed, clicked, _, _) = hitR.Width > 0f && hitR.Height > 0f
                    ? canvas.Input.Interact(KitMotion.Id(0x78D0u, i), hitR, silent: true)
                    : (false, false, false, false, false);
                if (pressed && _dragQueueIndex < 0) _dragQueueIndex = i;
                if (clicked) JumpToNode(research.Tree, qid);
                if (_dragQueueIndex >= 0 && rowR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)) dropTarget = i;

                float px = 11.5f * s;
                float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
                string timeText = ProductionWindows.ResearchTime(hours, progress, research.Rate, false);
                float timeW = canvas.Renderer.MeasureText(timeText, 10.5f * s);
                float rightBtns = 44f * s;
                float nameMaxW = MathF.Max(20f, rowR.Width - rightBtns - timeW - 14f * s);
                string fitted = canvas.Renderer.FitText(qname, nameMaxW, px);
                canvas.Renderer.DrawText(fitted, rowR.X + 7f * s, ty, px, active ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
                canvas.Renderer.DrawText(timeText, rowR.X + rowR.Width - rightBtns - timeW - 4f * s, ty, 10.5f * s, canvas.Tokens.GreyedBright);

                float miniW = 17f * s, miniH = 18f * s;
                float my = rowR.Y + (rowR.Height - miniH) * 0.5f;
                if (i > 0)
                {
                    var upR = new UiRect(rowR.X + rowR.Width - miniW * 2f - 5f * s, my, miniW, miniH);
                    if (canvas.ForgedButton(KitMotion.Id(0x78E0u, i), upR, "^", fontSize: 10f, uppercase: false))
                        player.Say(new MoveResearch(qid, research.Queue[i - 1].Id) { Tick = player.Session.World.Tick });
                }

                var delR = new UiRect(rowR.X + rowR.Width - miniW - 3f * s, my, miniW, miniH);
                if (canvas.ForgedButton(KitMotion.Id(0x78F0u, i), delR, "x", danger: true, fontSize: 10f, uppercase: false))
                    player.Say(new CancelResearch(qid) { Tick = player.Session.World.Tick });
            }

            y += rowH + rowGap;
        }

        if (_dragQueueIndex >= 0 && !canvas.Input.LeftDown)
        {
            if (dropTarget >= 0 && dropTarget != _dragQueueIndex && _dragQueueIndex < count && dropTarget < count)
                player.Say(new MoveResearch(research.Queue[_dragQueueIndex].Id, research.Queue[dropTarget].Id) { Tick = player.Session.World.Tick });
            _dragQueueIndex = -1;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws the bottom-right worn-parchment Research Dossier for the hovered or selected tech node, with costs, clickable prerequisites, unlocks,
    /// description, and a Queue / Cancel action button.
    /// </summary>
    void DrawDossierCard(KitCanvas canvas, PlayerInterface player, ResearchSnapshot research, UiRect r, float s)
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

        if (shown is null && _layout.Nodes.Count > 0)
            shown = research.Tree[_layout.Nodes[0].NodeIndex];

        if (shown is not { } node)
        {
            canvas.DrawCenteredText(Loc.Tr("Select a node to inspect its blueprint"), r, 12f * s, canvas.Tokens.Secondary with { W = 0.65f });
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

        float estH = titleH + lineH * (3 + node.Cost.Count + Math.Max(1, node.Requirements.Count) + node.Unlocks.Count + 2)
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
                        JumpToNode(research.Tree, node.PrerequisiteIds[i]);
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
                var valCol = u.Grade is int grade ? GradeColour(grade, onPaper: true) : canvas.Tokens.GoodOnPaper;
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
                player.Say(new CancelResearch(node.Id) { Tick = player.Session.World.Tick });
        }
        else if (node.State == ResearchTreeNodeState.Available)
        {
            if (canvas.ForgedButton(KitMotion.Id(0x7950u), actionR, Loc.Tr("Queue research"), fontSize: 11.5f))
            {
                player.Production.ResearchFocus = node.Id;
                player.Say(new QueueResearch(node.Id) { Tick = player.Session.World.Tick });
            }
        }
        else
        {
            string statusBtn = node.State == ResearchTreeNodeState.Completed ? Loc.Tr("Completed")
                : node.BenchTooLow ? Loc.Tr("Needs research bench level {1,num}", node.Level)
                : node.BlueprintOnly ? Loc.Tr("Requires blueprint")
                : Loc.Tr("Locked");
            canvas.ForgedButton(KitMotion.Id(0x7950u), actionR, statusBtn, disabled: true, fontSize: 11f);
        }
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

    #region DAG Layout, Pan/Zoom & Lineage

    /// <summary>
    /// Collects distinct non-empty research categories sorted alphabetically, placing <c>Core</c> first when present.
    /// </summary>
    static List<string> CollectCategories(IReadOnlyList<ResearchTreeNode> tree)
    {
        var cats = tree.Select(n => n.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c.Equals("core", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return cats;
    }

    /// <summary>
    /// Recomputes the topological column/row DAG layout when the research snapshot tree or active category changes.
    /// </summary>
    void EnsureLayout(IReadOnlyList<ResearchTreeNode> tree, string? category)
    {
        if (ReferenceEquals(_layout.SourceTree, tree) && string.Equals(_layout.Category, category, StringComparison.Ordinal))
            return;

        _layout.SourceTree = tree;
        _layout.Category = category;
        _layout.Nodes.Clear();
        _layout.ById.Clear();
        _layout.Edges.Clear();
        _layout.Columns.Clear();

        var filtered = new List<int>(tree.Count);
        for (int i = 0; i < tree.Count; i++)
        {
            if (category is null || string.Equals(tree[i].Category, category, StringComparison.Ordinal))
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

        // 1. Assign initial columns from Tech Level, then push dependents strictly right of prerequisites.
        var cols = new int[filtered.Count];
        for (int i = 0; i < filtered.Count; i++) cols[i] = Math.Max(0, tree[filtered[i]].Level - 1);

        var prereqs = new List<int>[filtered.Count];
        for (int i = 0; i < filtered.Count; i++)
        {
            prereqs[i] = [];
            var node = tree[filtered[i]];
            for (int p = 0; p < node.PrerequisiteIds.Count; p++)
            {
                if (idToLocal.TryGetValue(node.PrerequisiteIds[p], out int pid) && pid != i)
                    prereqs[i].Add(pid);
            }
        }

        for (int pass = 0; pass < 12; pass++)
        {
            bool moved = false;
            for (int i = 0; i < filtered.Count; i++)
            {
                for (int p = 0; p < prereqs[i].Count; p++)
                {
                    int want = cols[prereqs[i][p]] + 1;
                    if (want > cols[i])
                    {
                        cols[i] = want;
                        moved = true;
                    }
                }
            }

            if (!moved) break;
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
        for (int i = 0; i < filtered.Count; i++) buckets[cols[i]].Add(i);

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

        var rowOf = new float[filtered.Count];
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
        float maxW = 0f, maxH = 0f;
        var localToLayout = new int[filtered.Count];
        for (int c = 0; c < colCount; c++)
        {
            float cx = GraphPadX + c * (NodeW + ColGap);
            int minLvl = int.MaxValue, maxLvl = 0;
            for (int rIdx = 0; rIdx < buckets[c].Count; rIdx++)
            {
                int local = buckets[c][rIdx];
                int nodeIdx = filtered[local];
                var node = tree[nodeIdx];
                if (node.Level < minLvl) minLvl = node.Level;
                if (node.Level > maxLvl) maxLvl = node.Level;

                float cy = GraphPadY + rIdx * (NodeH + RowGap);
                var rect = new UiRect(cx, cy, NodeW, NodeH);
                int layoutIdx = _layout.Nodes.Count;
                localToLayout[local] = layoutIdx;
                _layout.ById[node.Id] = layoutIdx;
                _layout.Nodes.Add(new(nodeIdx, c, rIdx, rect));

                maxW = MathF.Max(maxW, rect.X + rect.Width + GraphPadX);
                maxH = MathF.Max(maxH, rect.Y + rect.Height + GraphPadY);
            }

            _layout.Columns.Add((c, cx, minLvl == int.MaxValue ? 1 : minLvl, Math.Max(1, maxLvl)));
        }

        for (int i = 0; i < filtered.Count; i++)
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
    void HandleCanvasPanZoom(KitCanvas canvas, UiRect viewR, float s)
    {
        var input = canvas.Input;
        var ptr = input.Pointer;
        bool inside = !input.BlockedByWindow && viewR.Contains(ptr.X, ptr.Y);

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

        if (inside && (input.LeftJustPressed || input.MiddleJustPressed))
            _panLast = ptr;

        if (_panLast is { } prev)
        {
            if (input.LeftDown || input.MiddleDown)
            {
                var delta = ptr - prev;
                _pan += delta / MathF.Max(0.1f, _zoom * s);
                _panLast = ptr;
            }
            else
            {
                _panLast = null;
            }
        }
    }

    /// <summary>
    /// Fits the current category's tech tree cleanly into <paramref name="canvasR"/>.
    /// </summary>
    void FitGraph(UiRect canvasR, float s)
    {
        if (_layout.GraphWidth <= 1f || _layout.GraphHeight <= 1f) return;

        float zx = canvasR.Width / (_layout.GraphWidth * s);
        float zy = (canvasR.Height - 26f * s) / (_layout.GraphHeight * s);
        _zoom = Math.Clamp(MathF.Min(zx, zy), 0.58f, 1.00f);

        float eff = _zoom * s;
        float freeX = canvasR.Width / eff - _layout.GraphWidth;
        float freeY = (canvasR.Height - 26f * s) / eff - _layout.GraphHeight;
        _pan = new Vector2(MathF.Max(0f, freeX * 0.5f), MathF.Max(0f, freeY * 0.25f));
    }

    /// <summary>
    /// Selects <paramref name="nodeId"/>, switches to its category if outside the active filter, and schedules centering the viewport on it.
    /// </summary>
    void JumpToNode(IReadOnlyList<ResearchTreeNode> tree, string nodeId)
    {
        _selectedId = nodeId;
        if (_category is not null)
        {
            for (int i = 0; i < tree.Count; i++)
            {
                if (tree[i].Id == nodeId && !string.Equals(tree[i].Category, _category, StringComparison.Ordinal))
                {
                    _category = string.IsNullOrWhiteSpace(tree[i].Category) ? null : tree[i].Category;
                    break;
                }
            }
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
