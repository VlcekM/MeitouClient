using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Tutorials;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Modding;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI floating Overview window (<c>1160 × 854</c> logical units, widening to <c>1640</c> on the Research tab so multi-tier tech trees
/// fit without clipping; wider than the original 866px layout for readable Map, Faction, node-based Research Tech Tree, Crafting, Squads, Dialogue, AI,
/// Market, and Plots views; multiplayer Clan management sits inside the Faction tab). Features a draggable worn-parchment header, forged tab buttons
/// synced to <c>FaithfulScreens</c>'s <c>TabsMain</c>, and smooth fade-and-glide open/close transitions on both Vulkan and Metal.
/// </summary>
internal sealed class MeitouOverviewWindow
{
    #region Constants & Fields

    /// <summary>
    /// Logical window width (wider than the original 45%-width layout for spacious map, node tech tree, squads, and ledgers).
    /// </summary>
    const float LogicalWidth = 1160f;

    /// <summary>
    /// Expanded logical width used by the Research tab so multi-tier tech trees fit cleanly without clipping or truncation.
    /// </summary>
    const float ResearchLogicalWidth = 1640f;

    /// <summary>
    /// Logical parchment header height.
    /// </summary>
    const float HeadHeight = 38f;

    /// <summary>
    /// Logical gap between parchment header and rust body plate.
    /// </summary>
    const float HeadGap = 6f;

    /// <summary>
    /// Height used to position the header so the extra space extends downwards.
    /// </summary>
    const float AnchorHeight = HeadHeight + HeadGap + 660f;

    /// <summary>
    /// Total logical window height.
    /// </summary>
    const float LogicalHeight = AnchorHeight + 150f;

    /// <summary>
    /// Opening and closing animation durations (seconds) and vertical glide distance in logical pixels.
    /// </summary>
    const float OpenDuration = 0.16f, CloseDuration = 0.10f, OpenSlidePx = 14f;

    /// <summary>
    /// Tab indices and localization keys matching <c>Kenshi_OverviewWindow.layout</c>'s <c>TabsMain</c> (Clan is folded into the Faction tab).
    /// </summary>
    static readonly (int Index, string Label)[] Tabs =
    [
        (0, "Map"),
        (FactionWindow.FactionTab, "Faction"),
        (TutorialPanel.ResearchTab, "Research"),
        (ProductionWindows.CraftTab, "Crafting"),
        (SquadPanel.SquadsTab, "Squads"),
        (5, "Dialogue"),
        (SquadAiTab.AiTab, "AI"),
        (MarketTab.Index, "Market"),
        (PlotsTab.Index, "Plots"),
    ];

    /// <summary>
    /// Tab renderers owned by the overview window.
    /// </summary>
    readonly OverviewMapTab _mapTab = new();
    readonly OverviewFactionTab _factionTab = new();
    readonly OverviewTechTreeTab _techTab = new();
    readonly OverviewCraftTab _craftTab = new();
    readonly OverviewSquadsTab _squadsTab = new();
    readonly OverviewDialogueTab _dialogueTab = new();
    readonly OverviewAiTab _aiTab = new();
    readonly OverviewMarketTab _marketTab = new();
    readonly OverviewPlotsTab _plotsTab = new();

    /// <summary>
    /// User drag offset in logical units from the default centered position.
    /// </summary>
    Vector2 _dragOffset;

    /// <summary>
    /// True while dragging the parchment header.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// Pointer position and drag offset when the current header drag began.
    /// </summary>
    Vector2 _dragStartMouse, _dragStartOffset;

    /// <summary>
    /// Current open/close animation progress (<c>0</c> closed .. <c>1</c> open).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Overview window when <c>"overview"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH,
        ModHudHost? modHost = null, MeitouHudContext? modContext = null)
    {
        if (HudComposer.HardHidden(player))
        {
            _craftTab.Deactivate(canvas, player);
            _dragging = false;
            _openProgress = 0f;
            _marketTab.CloseDialog();
            _techTab.CancelEdit(canvas.Input);
            return false;
        }

        bool isOpen = player.FaithfulScreens.IsOpen("overview");
        if (!isOpen)
        {
            _dragging = false;
            _marketTab.CloseDialog();
            _techTab.CancelEdit(canvas.Input);
            _craftTab.Deactivate(canvas, player);
        }

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = ResolveScale(viewportW, viewportH, baseScale);
        canvas.Scale = s;
        if (!isOpen) canvas.Input.BlockedByWindow = true;

        ClanTab.KeepSelection(player);
        MarketTab.KeepSelection(player);
        int activeTab = Math.Clamp(player.FaithfulScreens.GetTab("overview", "TabsMain"), 0, PlotsTab.Index);
        if (activeTab == ClanTab.Index)
        {
            activeTab = FactionWindow.FactionTab;
            player.FaithfulScreens.SetTab("overview", "TabsMain", FactionWindow.FactionTab);
            if (ClanTab.Available(player.Session.CurrentSnapshot)) _factionTab.OpenClan();
        }
        if (activeTab != MarketTab.Index) _marketTab.CloseDialog();
        if (activeTab != TutorialPanel.ResearchTab) _techTab.CancelEdit(canvas.Input);

        bool marketModal = isOpen && activeTab == MarketTab.Index && _marketTab.HasOpenDialog;
        if (marketModal) canvas.Input.BlockedByWindow = true;

        float slideY = (1f - ease) * OpenSlidePx * s;
        MeitouPanelHelpers.AdvanceHeaderDrag(canvas, s, ref _dragging, ref _dragOffset, _dragStartMouse, _dragStartOffset);
        var (winR, headR, bodyR) = ResolveBounds(viewportW, viewportH, s, slideY, canvas.Input.Pointer, activeTab);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);

        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-120f, -80f));

        if (DrawHeader(canvas, player, activeTab, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        float padX = 12f * s, padY = 10f * s;
        float tabBarH = 30f * s;
        var tabBarR = new UiRect(bodyR.X + padX, bodyR.Y + 6f * s, bodyR.Width - padX * 2f, tabBarH);
        activeTab = DrawTabStrip(canvas, player, activeTab, tabBarR, s);

        float ruleY = tabBarR.Y + tabBarR.Height + 6f * s;
        canvas.Rule(bodyR.X + padX, ruleY, bodyR.Width - padX * 2f, soft: false);

        float contentY = ruleY + 8f * s;
        if (modHost is { HasOverviewTabButtons: true } && modContext is not null)
        {
            var modBarR = new UiRect(bodyR.X + padX, contentY, bodyR.Width - padX * 2f, 28f * s);
            float usedH = modHost.DrawOverviewTabButtons(canvas, modContext, activeTab, modBarR);
            if (usedH > 0f) contentY += usedH + 6f * s;
        }

        var contentR = new UiRect(bodyR.X + padX, contentY, bodyR.Width - padX * 2f, bodyR.Y + bodyR.Height - padY - contentY);
        if (activeTab != ProductionWindows.CraftTab) _craftTab.Deactivate(canvas, player);
        DrawActiveTab(canvas, player, activeTab, contentR, s, portraitAtlas, portraitAtlasW, portraitAtlasH);

        if (marketModal)
        {
            canvas.Input.BlockedByWindow = prevBlocked;
            _marketTab.DrawDialog(canvas, player, winR, s);
        }

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Layout & Chrome

    /// <summary>
    /// Clamps the effective window scale so the wider overview window always fits comfortably inside smaller viewports (such as 1280x720).
    /// </summary>
    static float ResolveScale(float viewportW, float viewportH, float baseScale)
    {
        float maxWScale = (viewportW - 24f) / LogicalWidth;
        float maxHScale = (viewportH - 24f) / LogicalHeight;
        return Math.Clamp(MathF.Min(baseScale, MathF.Min(maxWScale, maxHScale)), 0.55f, baseScale);
    }

    /// <summary>
    /// Computes the clamped screen-space unified window rectangle, folded parchment header band, and inner body region.
    /// </summary>
    (UiRect Win, UiRect Head, UiRect Body) ResolveBounds(float viewportW, float viewportH, float s, float slideY, Vector2 pointer, int activeTab)
    {
        float logicalW = activeTab == TutorialPanel.ResearchTab
            ? MathF.Min(ResearchLogicalWidth, MathF.Max(LogicalWidth, (viewportW - 24f) / s))
            : LogicalWidth;
        float w = logicalW * s;
        float h = LogicalHeight * s;
        float headH = HeadHeight * s;
        float insetX = 10f * s;
        float insetTop = 8f * s;
        float margin = 8f * s;

        float defaultX = (viewportW - w) * 0.5f;
        float defaultY = MathF.Max(margin, (viewportH - (AnchorHeight + 220f) * s) * 0.45f);
        float maxX = MathF.Max(margin, viewportW - w - margin);
        float maxY = MathF.Max(margin, viewportH - headH - margin);

        var (x, baseY) = MeitouPanelHelpers.ClampDraggedPosition(
            defaultX, defaultY, margin, maxX, margin, maxY, s,
            pointer, _dragging, ref _dragOffset, ref _dragStartMouse, ref _dragStartOffset);
        float y = MathF.Round(baseY + slideY);

        var winR = new UiRect(x, y, w, h);
        var headR = new UiRect(x + insetX, y + insetTop, w - insetX * 2f, headH);
        float bodyY = headR.Y + headR.Height;
        return (winR, headR, new(x, bodyY, w, y + h - bodyY));
    }

    /// <summary>
    /// Draws the folded-in draggable worn-parchment header band with tab-specific title and forged close button.
    /// Returns <see langword="true"/> if closed.
    /// </summary>
    bool DrawHeader(KitCanvas canvas, PlayerInterface player, int activeTab, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 7f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7100u), closeR, "x", fontSize: 12f, uppercase: false))
        {
            player.FaithfulScreens.Close("overview");
            _dragging = false;
            return true;
        }

        var dragArea = new UiRect(headR.X, headR.Y, closeR.X - headR.X - 6f * s, headR.Height);
        MeitouPanelHelpers.BeginHeaderDrag(canvas, KitMotion.Id(0x7101u), dragArea, ref _dragging, _dragOffset, ref _dragStartMouse,
            ref _dragStartOffset);

        float padX = 14f * s;
        string title = HeaderTitle(player, activeTab);
        float availW = closeR.X - headR.X - padX - 10f * s;
        float titlePx = 16.5f * s;
        string fitted = canvas.Renderer.FitText(title, availW, titlePx, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(fitted, headR.X + padX,
            headR.Y + (headR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f, titlePx, canvas.Tokens.Secondary, 0.7f * s);

        return false;
    }

    /// <summary>
    /// Resolves the parchment header title for <paramref name="activeTab"/> (matching Kenshi's research bench level and rate caption on tab 2).
    /// </summary>
    static string HeaderTitle(PlayerInterface player, int activeTab)
    {
        if (activeTab == TutorialPanel.ResearchTab)
        {
            var r = player.Session.CurrentSnapshot.Research;
            return Loc.Tr("RESEARCH - LEVEL {1,num} (CURRENT RATE: {2,num=fix,p=2}x)", r.BenchLevel, r.Rate);
        }

        for (int i = 0; i < Tabs.Length; i++)
            if (Tabs[i].Index == activeTab) return Loc.Tr(Tabs[i].Label);

        return Loc.Tr("Map");
    }

    /// <summary>
    /// Draws the forged navigation tabs shown (<see cref="ShownTabs"/>) across <paramref name="barR"/> and returns the active tab index.
    /// </summary>
    static int DrawTabStrip(KitCanvas canvas, PlayerInterface player, int activeTab, UiRect barR, float s)
    {
        var tabs = ShownTabs(player);
        float gap = 5f * s;
        float btnW = (barR.Width - gap * (tabs.Count - 1)) / tabs.Count;
        int next = activeTab;

        for (int i = 0; i < tabs.Count; i++)
        {
            var (index, label) = tabs[i];
            var tabR = new UiRect(barR.X + i * (btnW + gap), barR.Y, btnW, barR.Height);
            bool selected = index == activeTab;

            if (selected)
            {
                // Selected tab uses a crisp parchment plate so active navigation pops naturally without looking overly modern.
                canvas.PaperCard(tabR, canvas.Tokens.RadiusButton, brightness: 1.02f, dropShadow: false);
                canvas.DrawCenteredText(Loc.Tr(label), tabR, 12f * s, canvas.Tokens.Secondary, 0.7f * s, uppercase: true);
                canvas.Input.Interact(KitMotion.Id(0x7110u, i), tabR, focusable: true, silent: true);
            }
            else if (canvas.ForgedButton(KitMotion.Id(0x7110u, i), tabR, Loc.Tr(label), selected: false, fontSize: 12f))
            {
                next = index;
                player.FaithfulScreens.SetTab("overview", "TabsMain", index);
            }
        }

        return next;
    }

    /// <summary>
    /// The tabs the strip shows: all of <see cref="Tabs"/>, omitting Market while it is unavailable.
    /// </summary>
    static List<(int Index, string Label)> ShownTabs(PlayerInterface player)
    {
        var snapshot = player.Session.CurrentSnapshot;
        bool market = MarketTab.Available(snapshot);
        return [.. Tabs.Where(t => market || t.Index != MarketTab.Index)];
    }

    /// <summary>
    /// Dispatches rendering to the currently selected overview tab.
    /// </summary>
    void DrawActiveTab(KitCanvas canvas, PlayerInterface player, int activeTab, UiRect contentR, float s,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH)
    {
        switch (activeTab)
        {
            case 0:
                _mapTab.Draw(canvas, player, contentR, s);
                break;
            case FactionWindow.FactionTab:
                _factionTab.Draw(canvas, player, contentR, s);
                break;
            case TutorialPanel.ResearchTab:
                _techTab.Draw(canvas, player, contentR, s);
                break;
            case ProductionWindows.CraftTab:
                _craftTab.Draw(canvas, player, contentR, s);
                break;
            case SquadPanel.SquadsTab:
                _squadsTab.Draw(canvas, player, contentR, s, portraitAtlas, portraitAtlasW, portraitAtlasH);
                break;
            case 5:
                _dialogueTab.Draw(canvas, player, contentR, s);
                break;
            case SquadAiTab.AiTab:
                _aiTab.Draw(canvas, player, contentR, s);
                break;
            case MarketTab.Index:
                _marketTab.Draw(canvas, player, contentR, s);
                break;
            case PlotsTab.Index:
                _plotsTab.Draw(canvas, player, contentR, s);
                break;
        }
    }

    #endregion
}
