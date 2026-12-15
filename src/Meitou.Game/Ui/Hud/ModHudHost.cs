using System.Numerics;
using Meitou.Content;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Meitou.Simulation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Runtime host for all C# and KenshiLua native Meitou UI extensions: custom HUD docks, inspector drawers/sections,
/// utility pills, command extensions, portrait overlays, squad tab badges, standalone floating Meitou panels, and themes.
/// Every callback is isolated via <see cref="CodeModFaults"/> so a throwing mod disables only its own seam.
/// </summary>
internal sealed class ModHudHost
{
    #region Registration Records

    /// <summary>
    /// A mod-registered floating HUD dock.
    /// </summary>
    internal sealed class ModDock(string modId, string fullId, MeitouDockOptions options, Action<MeitouHudContext, IMeitouCanvas> draw)
    {
        /// <summary>Owning mod ID.</summary>
        public string ModId { get; } = modId;

        /// <summary>Namespaced dock ID (<c>&lt;modId&gt;:&lt;id&gt;</c>).</summary>
        public string FullId { get; } = fullId;

        /// <summary>Dock options.</summary>
        public MeitouDockOptions Options { get; } = options;

        /// <summary>Draw callback.</summary>
        public Action<MeitouHudContext, IMeitouCanvas> Draw { get; } = draw;

        /// <summary>True once this seam threw and was disabled.</summary>
        public bool Faulted { get; set; }

        /// <summary>Last resolved screen bounds for HUD Edit Mode.</summary>
        public UiRect LastBounds { get; set; }

        /// <summary>Modular customization options shown near this dock in HUD Edit Mode.</summary>
        public List<MeitouDockOption> EditOptions { get; } = [];
    }

    /// <summary>
    /// A standalone draggable floating Meitou mod panel.
    /// </summary>
    internal sealed class ModPanel(string modId, string id, MeitouPanelOptions options, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw)
    {
        /// <summary>Owning mod ID.</summary>
        public string ModId { get; } = modId;

        /// <summary>Panel ID (matches <c>ModInterface.OpenWindow(id)</c>).</summary>
        public string Id { get; } = id;

        /// <summary>Panel options.</summary>
        public MeitouPanelOptions Options { get; } = options;

        /// <summary>Draw callback.</summary>
        public Action<MeitouHudContext, IMeitouCanvas, UiRect> Draw { get; } = draw;

        /// <summary>Whether the panel is currently open.</summary>
        public bool Open { get; set; }

        /// <summary>User drag offset from screen center.</summary>
        public Vector2 DragOffset { get; set; }

        /// <summary>True while dragging this panel's header.</summary>
        public bool Dragging { get; set; }

        /// <summary>Pointer position at drag start.</summary>
        public Vector2 DragStartMouse { get; set; }

        /// <summary>Panel offset at drag start.</summary>
        public Vector2 DragStartOffset { get; set; }

        /// <summary>True once this panel threw and was disabled.</summary>
        public bool Faulted { get; set; }
    }

    sealed class SeamEntry<T>(string modId, int order, T callback)
    {
        public string ModId { get; } = modId;
        public int Order { get; } = order;
        public T Callback { get; } = callback;
        public bool Faulted { get; set; }
    }

    sealed class ButtonEntry(string modId, string id, string label, Func<MeitouHudContext, bool> isOn, Action<MeitouHudContext> onClick, string? tooltip)
    {
        public string ModId { get; } = modId;
        public string Id { get; } = id;
        public string Label { get; } = label;
        public Func<MeitouHudContext, bool> IsOn { get; } = isOn;
        public Action<MeitouHudContext> OnClick { get; } = onClick;
        public string? Tooltip { get; } = tooltip;
        public bool Faulted { get; set; }
    }

    sealed class OverviewTabButtonEntry(string modId, MeitouOverviewTab tab, string id, string label,
        Func<MeitouHudContext, bool>? isActive, Action<MeitouHudContext> onClick, string? tooltip,
        int order, int sequence, Func<MeitouHudContext, bool>? isVisible)
    {
        public string ModId { get; } = modId;
        public MeitouOverviewTab Tab { get; } = tab;
        public string Label { get; } = string.IsNullOrEmpty(label) ? id : label;
        public Func<MeitouHudContext, bool>? IsActive { get; } = isActive;
        public Action<MeitouHudContext> OnClick { get; } = onClick;
        public string? Tooltip { get; } = tooltip;
        public int Order { get; } = order;
        public int Sequence { get; } = sequence;
        public Func<MeitouHudContext, bool>? IsVisible { get; } = isVisible;
        public ulong WidgetId { get; } = KitMotion.Id(0x7600u, $"{modId}:{id}:{(int)tab}:{sequence}");
        public bool Faulted { get; set; }
    }

    #endregion

    #region Fields

    readonly List<ModDock> _docks = [];
    readonly Dictionary<string, List<(string ModId, MeitouDockOption Option)>> _extraDockOptions = new(StringComparer.OrdinalIgnoreCase);
    readonly List<ModPanel> _panels = [];
    readonly Dictionary<string, ModPanel> _panelsById = new(StringComparer.OrdinalIgnoreCase);
    readonly List<SeamEntry<(MeitouInspectorTarget Target, Action<MeitouHudContext, IMeitouCanvas, UiRect> Draw)>> _inspectorSections = [];
    readonly List<SeamEntry<Action<MeitouHudContext, IMeitouCanvas, UiRect>>> _utilityPills = [];
    readonly List<ButtonEntry> _navButtons = [];
    readonly List<ButtonEntry> _stanceToggles = [];
    readonly List<ButtonEntry> _fieldActions = [];
    readonly List<OverviewTabButtonEntry> _overviewTabButtons = [];
    readonly List<SeamEntry<Action<MeitouHudContext, CharacterSnapshot, IMeitouCanvas, UiRect>>> _portraitOverlays = [];
    readonly List<SeamEntry<Action<MeitouHudContext, SquadView, IMeitouCanvas, UiRect>>> _squadTabBadges = [];

    /// <summary>
    /// Theme catalog receiving mod-registered themes.
    /// </summary>
    public UiThemeCatalog Themes { get; }

    /// <summary>
    /// All registered mod HUD docks.
    /// </summary>
    public IReadOnlyList<ModDock> Docks => _docks;

    /// <summary>
    /// Whether any open floating mod panel requests simulation pause.
    /// </summary>
    public bool HoldsPause => _panels.Any(p => p.Open && p.Options.HoldPause && !p.Faulted);

    /// <summary>
    /// Creates a <see cref="ModHudHost"/> linked to <paramref name="themes"/>.
    /// </summary>
    public ModHudHost(UiThemeCatalog themes) => Themes = themes;

    #endregion

    #region Registration

    /// <summary>Registers a custom HUD dock.</summary>
    public void RegisterDock(string modId, string id, MeitouDockOptions options, Action<MeitouHudContext, IMeitouCanvas> draw)
    {
        var dock = new ModDock(modId, $"{modId}:{id}", options, draw);
        if (options.EditOptions is { Count: > 0 } initial)
        {
            for (int i = 0; i < initial.Count; i++) dock.EditOptions.Add(WrapFaultIsolatedOption(modId, dock.FullId, initial[i]));
        }

        if (_extraDockOptions.TryGetValue(dock.FullId, out var pending))
        {
            for (int i = 0; i < pending.Count; i++) dock.EditOptions.Add(pending[i].Option);
        }

        _docks.Add(dock);
    }

    /// <summary>
    /// Attaches a modular HUD Edit Mode option to a mod-registered or built-in dock.
    /// </summary>
    public void RegisterDockOption(string modId, string dockId, MeitouDockOption option)
    {
        string targetId = IsBuiltInDock(dockId) || dockId.Contains(':') ? dockId : $"{modId}:{dockId}";
        var wrapped = WrapFaultIsolatedOption(modId, targetId, option);

        for (int i = 0; i < _docks.Count; i++)
        {
            if (_docks[i].FullId.Equals(targetId, StringComparison.OrdinalIgnoreCase))
            {
                _docks[i].EditOptions.Add(wrapped);
                return;
            }
        }

        if (!_extraDockOptions.TryGetValue(targetId, out var list))
        {
            list = [];
            _extraDockOptions[targetId] = list;
        }

        list.Add((modId, wrapped));
    }

    /// <summary>
    /// Appends any mod-registered edit options targeting <paramref name="dockId"/> into <paramref name="target"/>.
    /// </summary>
    public void AppendExtraDockOptions(string dockId, List<MeitouDockOption> target)
    {
        if (!_extraDockOptions.TryGetValue(dockId, out var list)) return;
        for (int i = 0; i < list.Count; i++) target.Add(list[i].Option);
    }

    /// <summary>
    /// Returns whether <paramref name="dockId"/> names one of the built-in Meitou HUD docks.
    /// </summary>
    static bool IsBuiltInDock(string dockId) =>
        dockId.Equals(HudLayoutConfig.LeftInspectorId, StringComparison.OrdinalIgnoreCase)
        || dockId.Equals(HudLayoutConfig.SquadId, StringComparison.OrdinalIgnoreCase)
        || dockId.Equals(HudLayoutConfig.RightCommandId, StringComparison.OrdinalIgnoreCase)
        || dockId.Equals(HudLayoutConfig.OutpostId, StringComparison.OrdinalIgnoreCase)
        || dockId.Equals(HudLayoutConfig.BannersId, StringComparison.OrdinalIgnoreCase)
        || dockId.Equals(HudLayoutConfig.PausedBannerId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Wraps a mod-supplied <see cref="MeitouDockOption"/> so throwing callbacks disable only that option.
    /// </summary>
    static MeitouDockOption WrapFaultIsolatedOption(string modId, string _, MeitouDockOption option)
    {
        bool faulted = false;
        return new MeitouDockOption(
            $"{modId}:{option.Id}",
            option.Tooltip,
            () =>
            {
                if (faulted) return option.Id;
                try { return option.GetDisplay(); }
                catch (Exception e) { faulted = true; CodeModFaults.Tell(modId, e); return option.Id; }
            },
            () =>
            {
                if (faulted) return;
                try { option.OnClick(); }
                catch (Exception e) { faulted = true; CodeModFaults.Tell(modId, e); }
            },
            option.IsActive is null ? null : () =>
            {
                if (faulted) return false;
                try { return option.IsActive(); }
                catch (Exception e) { faulted = true; CodeModFaults.Tell(modId, e); return false; }
            },
            () =>
            {
                if (faulted) return false;
                if (option.IsVisible is null) return true;
                try { return option.IsVisible(); }
                catch (Exception e) { faulted = true; CodeModFaults.Tell(modId, e); return false; }
            });
    }

    /// <summary>Registers an inspector drawer (rendered as an inline section in Character mode).</summary>
    public void RegisterInspectorDrawer(string modId, string id, string buttonCaption, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw) =>
        _inspectorSections.Add(new(modId, 100, (MeitouInspectorTarget.Character, draw)));

    /// <summary>Registers an inspector section.</summary>
    public void RegisterInspectorSection(string modId, MeitouInspectorTarget target, int order, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw)
    {
        _inspectorSections.Add(new(modId, order, (target, draw)));
        _inspectorSections.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    /// <summary>Registers a utility pill.</summary>
    public void RegisterUtilityPill(string modId, string id, int order, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw)
    {
        _utilityPills.Add(new(modId, order, draw));
        _utilityPills.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    /// <summary>Registers a navigation button.</summary>
    public void RegisterNavButton(string modId, string id, string label, Func<MeitouHudContext, bool> isActive, Action<MeitouHudContext> onClick, string? tooltip) =>
        _navButtons.Add(new(modId, id, label, isActive, onClick, tooltip));

    /// <summary>Registers a stance toggle.</summary>
    public void RegisterStanceToggle(string modId, string id, string label, Func<MeitouHudContext, bool> isOn, Action<MeitouHudContext> onToggle, string? tooltip) =>
        _stanceToggles.Add(new(modId, id, label, isOn, onToggle, tooltip));

    /// <summary>Registers a field action button.</summary>
    public void RegisterFieldAction(string modId, string id, string label, Func<MeitouHudContext, bool> isActive, Action<MeitouHudContext> onClick, string? tooltip) =>
        _fieldActions.Add(new(modId, id, label, isActive, onClick, tooltip));

    /// <summary>
    /// Registers a toolbar button for an Overview window tab.
    /// </summary>
    public void RegisterOverviewTabButton(string modId, MeitouOverviewTab tab, string id, string label,
        Func<MeitouHudContext, bool>? isActive, Action<MeitouHudContext> onClick,
        string? tooltip, int order, Func<MeitouHudContext, bool>? isVisible)
    {
        int seq = _overviewTabButtons.Count;
        _overviewTabButtons.Add(new(modId, tab, id, label, isActive, onClick, tooltip, order, seq, isVisible));
        _overviewTabButtons.Sort(CompareOverviewTabButtons);
    }

    /// <summary>
    /// Orders Overview tab buttons by their requested order, keeping registration order on ties.
    /// </summary>
    static int CompareOverviewTabButtons(OverviewTabButtonEntry a, OverviewTabButtonEntry b)
    {
        int c = a.Order.CompareTo(b.Order);
        return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
    }

    /// <summary>Registers a squad portrait overlay.</summary>
    public void RegisterPortraitOverlay(string modId, Action<MeitouHudContext, CharacterSnapshot, IMeitouCanvas, UiRect> draw) =>
        _portraitOverlays.Add(new(modId, 0, draw));

    /// <summary>Registers a squad tab badge.</summary>
    public void RegisterSquadTabBadge(string modId, Action<MeitouHudContext, SquadView, IMeitouCanvas, UiRect> draw) =>
        _squadTabBadges.Add(new(modId, 0, draw));

    /// <summary>Registers a standalone floating Meitou panel.</summary>
    public void RegisterPanel(string modId, string id, MeitouPanelOptions options, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw)
    {
        var panel = new ModPanel(modId, id, options, draw);
        _panels.Add(panel);
        _panelsById[id] = panel;
    }

    /// <summary>Registers a theme into <see cref="Themes"/>.</summary>
    public void RegisterTheme(UiThemeEntry theme) => Themes.Register(theme);

    #endregion

    #region Panel State API

    /// <summary>Opens a registered mod panel by ID; returns true if found.</summary>
    public bool OpenPanel(string id)
    {
        if (!_panelsById.TryGetValue(id, out var panel) || panel.Faulted) return false;
        panel.Open = true;
        return true;
    }

    /// <summary>Closes a registered mod panel by ID; returns true if found.</summary>
    public bool ClosePanel(string id)
    {
        if (!_panelsById.TryGetValue(id, out var panel)) return false;
        panel.Open = false;
        return true;
    }

    /// <summary>Returns whether a registered mod panel is currently open.</summary>
    public bool IsPanelOpen(string id) => _panelsById.TryGetValue(id, out var panel) && panel.Open && !panel.Faulted;

    /// <summary>Closes the topmost Esc-closable mod panel; returns true if one was closed.</summary>
    public bool CloseTopPanelOnEscape()
    {
        for (int i = _panels.Count - 1; i >= 0; i--)
        {
            var p = _panels[i];
            if (p.Open && p.Options.Closable)
            {
                p.Open = false;
                return true;
            }
        }

        return false;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws all registered mod HUD docks using their persisted <see cref="HudLayoutConfig"/> placements.
    /// </summary>
    public void DrawDocks(KitCanvas canvas, ModKitCanvasAdapter adapter, MeitouHudContext ctx, HudLayoutConfig layout,
        float viewportW, float viewportH, float baseScale)
    {
        for (int i = 0; i < _docks.Count; i++)
        {
            var dock = _docks[i];
            if (dock.Faulted) continue;

            var fallback = new HudDockPlacement
            {
                Anchor = dock.Options.Anchor,
                OffsetX = dock.Options.OffsetX,
                OffsetY = dock.Options.OffsetY,
            };
            var placement = layout.GetOrCreate(dock.FullId, fallback);
            if (!placement.Visible)
            {
                dock.LastBounds = default;
                continue;
            }

            float prevScale = canvas.Scale;
            canvas.Scale = baseScale * placement.Scale;
            float dockW = dock.Options.Resizable && placement.Width is { } cw ? cw : dock.Options.Width;
            float dockH = dock.Options.Resizable && placement.Height is { } ch ? ch : dock.Options.Height;
            var rect = placement.ResolveRect(viewportW, viewportH, dockW, dockH, baseScale);
            dock.LastBounds = rect;
            canvas.Input.RegisterHitArea(rect);

            adapter.Scope = (uint)StringComparer.Ordinal.GetHashCode(dock.FullId);
            try
            {
                canvas.Plate(rect);
                canvas.Renderer.PushClip(rect);
                dock.Draw(ctx, adapter);
                canvas.Renderer.PopClip();
            }
            catch (Exception e)
            {
                canvas.Renderer.PopClip();
                dock.Faulted = true;
                CodeModFaults.Tell(dock.ModId, e);
            }

            canvas.Scale = prevScale;
        }
    }

    /// <summary>Whether any mod inspector section is registered.</summary>
    public bool HasInspectorSections => _inspectorSections.Count > 0;

    /// <summary>Whether any mod utility pill is registered.</summary>
    public bool HasUtilityPills => _utilityPills.Count > 0;

    /// <summary>Whether any mod portrait overlay is registered.</summary>
    public bool HasPortraitOverlays => _portraitOverlays.Count > 0;

    /// <summary>Whether any mod squad tab badge is registered.</summary>
    public bool HasSquadTabBadges => _squadTabBadges.Count > 0;

    /// <summary>
    /// Whether any mod Overview tab toolbar button is registered.
    /// </summary>
    public bool HasOverviewTabButtons => _overviewTabButtons.Count > 0;

    /// <summary>
    /// Draws any visible, non-faulted mod toolbar buttons registered for <paramref name="activeTab"/> across <paramref name="barR"/>,
    /// wrapping onto up to 3 rows when multiple mods fill a row. Returns the total height used when at least one button was drawn, else <c>0</c>.
    /// </summary>
    public float DrawOverviewTabButtons(KitCanvas canvas, MeitouHudContext ctx, int activeTab, UiRect barR)
    {
        if (_overviewTabButtons.Count == 0) return 0f;

        const int maxRows = 3;
        float s = canvas.Scale;
        float gap = 6f * s;
        float rowH = barR.Height;
        float x = barR.X;
        float y = barR.Y;
        float right = barR.X + barR.Width;
        int row = 0;
        int usedRows = 0;

        for (int i = 0; i < _overviewTabButtons.Count; i++)
        {
            var entry = _overviewTabButtons[i];
            if (entry.Faulted || (int)entry.Tab != activeTab) continue;
            if (!TryEvalOverviewButton(entry, ctx, out bool selected)) continue;

            float measured = canvas.Renderer.MeasureText(entry.Label, 12f * s, 0.6f * s, uppercase: true) + 22f * s;
            float idealW = Math.Clamp(measured, 72f * s, 220f * s);

            if (x > barR.X && x + idealW > right)
            {
                if (row + 1 >= maxRows) break;
                row++;
                x = barR.X;
                y = barR.Y + row * (rowH + gap);
            }

            float avail = right - x;
            if (avail < 48f * s) break;

            float btnW = MathF.Min(avail, idealW);
            var btnR = new UiRect(x, y, btnW, rowH);
            string displayLabel = measured > btnW
                ? canvas.Renderer.FitText(entry.Label, MathF.Max(0f, btnW - 12f * s), 12f * s, 0.6f * s, uppercase: true)
                : entry.Label;

            usedRows = row + 1;
            if (canvas.ForgedButton(entry.WidgetId, btnR, displayLabel, selected: selected, fontSize: 12f, tooltip: entry.Tooltip))
                InvokeOverviewButton(entry, ctx);

            x += btnW + gap;
        }

        return usedRows > 0 ? usedRows * rowH + (usedRows - 1) * gap : 0f;
    }

    /// <summary>
    /// Evaluates a toolbar button's visibility and active callbacks with fault isolation; returns false when hidden or faulted.
    /// </summary>
    static bool TryEvalOverviewButton(OverviewTabButtonEntry entry, MeitouHudContext ctx, out bool selected)
    {
        selected = false;
        if (entry.IsVisible is { } visible)
        {
            bool show;
            try
            {
                show = visible(ctx);
            }
            catch (Exception e)
            {
                entry.Faulted = true;
                CodeModFaults.Tell(entry.ModId, e);
                return false;
            }
            if (!show) return false;
        }

        if (entry.IsActive is { } active)
        {
            try
            {
                selected = active(ctx);
            }
            catch (Exception e)
            {
                entry.Faulted = true;
                CodeModFaults.Tell(entry.ModId, e);
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Runs a toolbar button's click callback with fault isolation.
    /// </summary>
    static void InvokeOverviewButton(OverviewTabButtonEntry entry, MeitouHudContext ctx)
    {
        try
        {
            entry.OnClick(ctx);
        }
        catch (Exception e)
        {
            entry.Faulted = true;
            CodeModFaults.Tell(entry.ModId, e);
        }
    }

    /// <summary>Draws mod inspector sections for Character or Building mode.</summary>
    public void DrawInspectorSections(ModKitCanvasAdapter adapter, MeitouHudContext ctx, UiRect rect, bool building)
    {
        var target = building ? MeitouInspectorTarget.Building : MeitouInspectorTarget.Character;
        for (int i = 0; i < _inspectorSections.Count; i++)
        {
            var entry = _inspectorSections[i];
            if (entry.Faulted || entry.Callback.Target != target) continue;
            adapter.Scope = (uint)(0x7100 + i);
            try { entry.Callback.Draw(ctx, adapter, rect); }
            catch (Exception e) { entry.Faulted = true; CodeModFaults.Tell(entry.ModId, e); }
        }
    }

    /// <summary>Draws mod utility pills above the Command Dock utility strip.</summary>
    public void DrawUtilityPills(ModKitCanvasAdapter adapter, MeitouHudContext ctx, UiRect stripRect)
    {
        if (_utilityPills.Count == 0) return;
        float x = stripRect.X;
        float pillW = 92f * adapter.Scale;

        // The strip lies above the Command Dock's hit area: its widgets register their own, or presses on them go to the world.
        adapter.RegistersHitAreas = true;
        for (int i = 0; i < _utilityPills.Count; i++)
        {
            var entry = _utilityPills[i];
            if (entry.Faulted) continue;
            var r = new UiRect(x, stripRect.Y, pillW, stripRect.Height);
            adapter.Scope = (uint)(0x7200 + i);
            try
            {
                entry.Callback(ctx, adapter, r);
            }
            catch (Exception e)
            {
                entry.Faulted = true;
                CodeModFaults.Tell(entry.ModId, e);
            }

            x += pillW + 6f * adapter.Scale;
        }

        adapter.RegistersHitAreas = false;
    }

    /// <summary>Draws mod portrait overlays.</summary>
    public void DrawPortraitOverlays(ModKitCanvasAdapter adapter, MeitouHudContext ctx, CharacterSnapshot member, UiRect frameRect)
    {
        for (int i = 0; i < _portraitOverlays.Count; i++)
        {
            var entry = _portraitOverlays[i];
            if (entry.Faulted) continue;
            adapter.Scope = (uint)(0x7300 + i);
            try { entry.Callback(ctx, member, adapter, frameRect); }
            catch (Exception e) { entry.Faulted = true; CodeModFaults.Tell(entry.ModId, e); }
        }
    }

    /// <summary>Draws mod squad tab badges.</summary>
    public void DrawSquadTabBadges(ModKitCanvasAdapter adapter, MeitouHudContext ctx, SquadView squad, UiRect tabRect)
    {
        for (int i = 0; i < _squadTabBadges.Count; i++)
        {
            var entry = _squadTabBadges[i];
            if (entry.Faulted) continue;
            adapter.Scope = (uint)(0x7400 + i);
            try { entry.Callback(ctx, squad, adapter, tabRect); }
            catch (Exception e) { entry.Faulted = true; CodeModFaults.Tell(entry.ModId, e); }
        }
    }

    /// <summary>Draws all open standalone floating Meitou mod panels (above MyGUI floating windows).</summary>
    public bool DrawOpenPanels(KitCanvas canvas, ModKitCanvasAdapter adapter, MeitouHudContext ctx, float viewportW, float viewportH, float baseScale)
    {
        bool anyDrawn = false;
        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;

        for (int i = 0; i < _panels.Count; i++)
        {
            var panel = _panels[i];
            if (!panel.Open || panel.Faulted) continue;
            anyDrawn = true;

            float w = panel.Options.Width * baseScale;
            float h = panel.Options.Height * baseScale;
            float x = MathF.Round((viewportW - w) * 0.5f + panel.DragOffset.X * baseScale);
            float y = MathF.Round((viewportH - h) * 0.5f + panel.DragOffset.Y * baseScale);
            var winR = new UiRect(x, y, w, h);
            canvas.Input.RegisterOverlayHitArea(winR);

            float headH = 34f * baseScale;
            var headR = new UiRect(x, y, w, headH);
            var bodyR = new UiRect(x, y + headH + 4f * baseScale, w, h - headH - 4f * baseScale);

            canvas.PaperCard(headR);
            canvas.Renderer.DrawText(panel.Options.Title, headR.X + 12f * baseScale,
                headR.Y + (headH - canvas.Renderer.LineHeight(15f * baseScale)) * 0.5f, 15f * baseScale, canvas.Tokens.Secondary);

            if (panel.Options.Closable)
            {
                float closeSz = 22f * baseScale;
                var closeR = new UiRect(headR.X + headR.Width - closeSz - 6f * baseScale, headR.Y + (headH - closeSz) * 0.5f, closeSz, closeSz);
                if (canvas.ForgedButton(KitMotion.Id(0x7500u, i), closeR, "x", fontSize: 11f, uppercase: false))
                {
                    panel.Open = false;
                    continue;
                }
            }

            if (panel.Options.Draggable)
            {
                var dragArea = new UiRect(headR.X, headR.Y, headR.Width - 32f * baseScale, headR.Height);
                var (_, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7550u, i), dragArea, silent: true);
                if (pressed && !panel.Dragging)
                {
                    panel.Dragging = true;
                    panel.DragStartMouse = canvas.Input.Pointer;
                    panel.DragStartOffset = panel.DragOffset;
                }

                if (panel.Dragging)
                {
                    if (canvas.Input.LeftDown)
                        panel.DragOffset = panel.DragStartOffset + (canvas.Input.Pointer - panel.DragStartMouse) / MathF.Max(baseScale, 0.1f);
                    else
                        panel.Dragging = false;
                }
            }

            canvas.Plate(bodyR);
            adapter.Scope = (uint)StringComparer.Ordinal.GetHashCode(panel.Id);
            try
            {
                canvas.Renderer.PushClip(bodyR);
                panel.Draw(ctx, adapter, bodyR);
                canvas.Renderer.PopClip();
            }
            catch (Exception e)
            {
                canvas.Renderer.PopClip();
                panel.Faulted = true;
                panel.Open = false;
                CodeModFaults.Tell(panel.ModId, e);
            }
        }

        canvas.Scale = prevScale;
        return anyDrawn;
    }

    #endregion
}
