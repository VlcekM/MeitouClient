using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;

namespace Meitou.Game.Settings;

/// <summary>
/// The Controls page's visual overview of the keyboard and mouse, sharing the settings window's canvas and binding editor.
/// </summary>
sealed class KeybindOverview(SettingsMenu menu)
{
    #region State

    /// <summary>
    /// Height and spacing of the keyboard's rows, in the settings window's logical units.
    /// </summary>
    const float KeyHeight = 42, KeyGap = 4;

    /// <summary>
    /// Compact modifier buttons on the row below the mouse buttons.
    /// </summary>
    const float ModifierWidth = 74, ModifierGap = 4;

    /// <summary>
    /// A binding index built only on demand while this tab is visible.
    /// </summary>
    readonly KeybindOverviewModel _model = new(menu.Bindings);

    /// <summary>
    /// The page-local action search and category filter.
    /// </summary>
    internal KeybindOverviewFilter Filter => field ??= new(menu);

    /// <summary>
    /// The filter revision whose matching selection has been shown.
    /// </summary>
    int _filterRevision = -1;

    /// <summary>
    /// The physical key whose actions are shown.
    /// </summary>
    Binding _selected = Key.W;

    /// <summary>
    /// The modifier layer inspected on the keyboard.
    /// </summary>
    KeyModifiers _modifiers;

    /// <summary>
    /// Whether the overview tab, rather than the list of controls, is selected.
    /// </summary>
    internal bool Open { get; private set; } = true;

    /// <summary>
    /// The chosen key's combination in the current modifier layer.
    /// </summary>
    Binding Selected => KeybindOverviewModel.InLayer(_selected, _modifiers);

    /// <summary>
    /// Selects the tab, clearing the old page's scroll and focus.
    /// </summary>
    internal void Show(bool open)
    {
        Open = open;
        Filter.Clear();
        menu.Rebinding = null;
        menu.Notice = "";
        menu.Motion.ContentProgress = 0;
        ResetScroll();
    }

    /// <summary>
    /// A physical keyboard press selects its key and the modifiers the host reports with it.
    /// </summary>
    internal void PressKey(Key key, KeyModifiers modifiers)
    {
        _modifiers = modifiers;
        Select(key);
    }

    /// <summary>
    /// After a rebinding, inspects the actual new key and its modifier layer.
    /// </summary>
    internal void FollowBinding(Binding binding)
    {
        _modifiers = binding.Modifiers;
        Select(binding);
    }

    /// <summary>
    /// Selects a key or button on the displayed keyboard.
    /// </summary>
    void Select(Binding key)
    {
        _selected = key.Plain;
        ResetScroll();
    }

    /// <summary>
    /// Toggles a modifier in the layer without changing the selected physical key.
    /// </summary>
    void ToggleModifier(KeyModifiers modifier)
    {
        _modifiers = modifier == KeyModifiers.None ? KeyModifiers.None : _modifiers ^ modifier;
        ResetScroll();
    }

    /// <summary>
    /// The selected key's details start at their first row; keyboard focus does not stay on an old widget.
    /// </summary>
    void ResetScroll()
    {
        menu.ScrollOffset = menu.ScrollTarget = 0;
        menu.Focus = -1;
    }

    #endregion

    #region Keyboard and mouse

    /// <summary>
    /// Draws the tab strip above either view, returning the top of the selected view.
    /// </summary>
    internal float DrawTabs(float top)
    {
        const float height = 22;
        float width = menu.ContentWidth / 2;
        menu.Canvas.Rect(menu.Canvas.C(0, top + height - 1, menu.ContentWidth, 1), SettingsCanvas.MainInk with { W = 0.14f });
        menu.Canvas.UnderlineTab("Overview", menu.Canvas.C(0, top, width, height), () => Show(true), Open);
        menu.Canvas.UnderlineTab("Key bindings", menu.Canvas.C(width, top, width, height), () => Show(false), !Open);
        return top + height + 6;
    }

    /// <summary>
    /// Draws the keyboard, mouse, and selected physical key's actions.
    /// </summary>
    internal void Draw(float top)
    {
        _model.Refresh();
        var shape = KeyboardOverviewLayout.Resolve(menu.Config.KeyboardLayout);
        FollowFilter(shape);
        DrawLegend(top, shape);

        float keyboardTop = top + 30;
        DrawKeyboard(keyboardTop, shape);
        float mouseTop = keyboardTop + KeyboardOverviewLayout.Rows * KeyHeight + 8;
        DrawMouse(mouseTop);
        float modifiersTop = mouseTop + 39;
        DrawModifiers(0, modifiersTop);
        Filter.Draw(modifiersTop);
        DrawDetails(modifiersTop + 31);
    }

    /// <summary>
    /// On a changed query or category, keeps the selected key if it matches or selects the first matching physical key.
    /// </summary>
    void FollowFilter(KeyboardLayoutMode shape)
    {
        if (_filterRevision == Filter.Revision) return;
        _filterRevision = Filter.Revision;
        if (!Filter.Active || Filter.MatchesKey(Selected, _model.Assignments(Selected))) return;

        var keys = KeyboardOverviewLayout.Keys(shape).Where(k => k.Key.HasValue).Select(k => Binding.Of(k.Key!.Value))
            .Concat(Enum.GetValues<MouseButton>().Select(Binding.Of));
        foreach (var key in keys)
        {
            if (!Filter.MatchesKey(KeybindOverviewModel.InLayer(key, _modifiers), _model.Assignments(key))) continue;

            Select(key);
            return;
        }
    }

    /// <summary>
    /// A legend of the colours used on the keycaps; In use denotes mixed or other-layer assignments.
    /// </summary>
    void DrawLegend(float top, KeyboardLayoutMode shape)
    {
        var kinds = new[] { KeybindUsage.Game, KeybindUsage.Mod, KeybindUsage.InUse, KeybindUsage.Available, KeybindUsage.Locked,
            KeybindUsage.Conflict };
        const float layoutWidth = 136;
        float width = (menu.ContentWidth - layoutWidth - 8) / (kinds.Length + 1);
        for (int i = 0; i < kinds.Length; i++)
        {
            var kind = kinds[i];
            float x = i * width + 8;
            menu.Canvas.Rect(menu.Canvas.C(x, top + 6, 12, 12), UsageInk(kind));
            menu.Canvas.Text(UsageLabel(kind), menu.Canvas.C(x + 18, top, width - 26, 24), 12, translate: false);
        }

        float unavailable = kinds.Length * width + 8;
        menu.Canvas.Surface(menu.Canvas.C(unavailable, top + 6, 12, 12), "button");
        menu.Canvas.Text("Unavailable", menu.Canvas.C(unavailable + 18, top, width - 26, 24), 12, SettingsCanvas.MutedInk);
        DrawLayoutChoice(menu.Canvas.C(menu.ContentWidth - layoutWidth, top, layoutWidth - 8, 24), shape);
    }

    /// <summary>
    /// Chooses the physical outline without changing any registered action or the active language layout.
    /// </summary>
    void DrawLayoutChoice(UiRect at, KeyboardLayoutMode shape)
    {
        var mode = menu.Config.KeyboardLayout;
        if (!Enum.IsDefined(mode)) mode = KeyboardLayoutMode.Auto;

        string name = shape.ToString().ToUpperInvariant();
        if (mode == KeyboardLayoutMode.Auto) name = string.Concat(Loc.Tr("Auto"), " (", name, ")");
        var choice = new SettingsMenu.Choice(() => ["Auto", "ANSI", "ISO", "JIS"], () => (int)mode,
            index => menu.Config.KeyboardLayout = (KeyboardLayoutMode)index);
        menu.Canvas.DropDown(name, at, () => menu.OpenChoice(choice, at));
    }

    /// <summary>
    /// Modifier switches can be combined; None returns to the plain-key layer.
    /// </summary>
    void DrawModifiers(float left, float top)
    {
        KeyModifiers[] modifiers = [KeyModifiers.None, KeyModifiers.Ctrl, KeyModifiers.Shift, KeyModifiers.Alt];
        for (int i = 0; i < modifiers.Length; i++)
        {
            var modifier = modifiers[i];
            string label = modifier == KeyModifiers.None ? Loc.Tr("None") : Binding.DisplayChord(modifier, "").TrimEnd('+');
            bool selected = modifier == KeyModifiers.None ? _modifiers == KeyModifiers.None : (_modifiers & modifier) != 0;
            float x = left + i * (ModifierWidth + ModifierGap);
            menu.Canvas.Button(label, menu.Canvas.C(x, top, ModifierWidth, 25), () => ToggleModifier(modifier), selected);
        }
    }

    /// <summary>
    /// Places the supported keys using the layout's relative positions and the menu's scaled canvas.
    /// </summary>
    void DrawKeyboard(float top, KeyboardLayoutMode shape)
    {
        float unit = (menu.ContentWidth - 16) / KeyboardOverviewLayout.Width;
        foreach (var key in KeyboardOverviewLayout.Keys(shape))
        {
            float x = 8 + key.Column * unit;
            float y = top + key.Row * KeyHeight;
            var bounds = menu.Canvas.C(x, y, key.Width * unit - KeyGap, key.Height * KeyHeight - KeyGap);
            if (key.Key is { } bindable) DrawKey(Binding.Of(bindable), KeyCaption(bindable), bounds);
            else DrawDisabledKey(key.Caption ?? KeyboardLabels.InternationalLabel ?? "ISO", bounds);
        }
    }

    /// <summary>
    /// A physical key the engine cannot bind. It has no usage rim, selection or click target.
    /// </summary>
    void DrawDisabledKey(string caption, UiRect bounds)
    {
        menu.Canvas.Surface(bounds, "button");
        menu.Canvas.Rect(bounds, new(0, 0, 0, 0.25f));
        DrawKeyLabel(caption, bounds, SettingsCanvas.MutedInk);
    }

    /// <summary>
    /// All five mouse buttons supported by the same binding map, as a group beside one another.
    /// </summary>
    void DrawMouse(float top)
    {
        var buttons = Enum.GetValues<MouseButton>();
        const float gap = 4;
        float width = Math.Min(128, (menu.ContentWidth - 16 - gap * (buttons.Length - 1)) / buttons.Length);
        float left = (menu.ContentWidth - buttons.Length * (width + gap) + gap) / 2;
        for (int i = 0; i < buttons.Length; i++)
        {
            var binding = Binding.Of(buttons[i]);
            DrawKey(binding, binding.DisplayName(), menu.Canvas.C(left + i * (width + gap), top, width, 31));
        }
    }

    /// <summary>
    /// A keycap using the shared settings surfaces. The bottom rim identifies its usage, the outline identifies the selection.
    /// </summary>
    void DrawKey(Binding binding, string caption, UiRect bounds)
    {
        var selected = KeybindOverviewModel.InLayer(binding, _modifiers);
        var usage = _model.Usage(selected);
        bool chosen = _selected == binding;
        bool hover = bounds.Contains(menu.Pointer.X, menu.Pointer.Y);
        var ink = UsageInk(usage);

        menu.Canvas.Surface(bounds, "button", chosen, hover);
        menu.Canvas.Rect(bounds with { Y = bounds.Y + bounds.Height - 3 * menu.Scale, Height = 3 * menu.Scale }, ink);
        if (chosen) menu.Canvas.Frame(bounds, SettingsCanvas.LightInk);

        var textBounds = bounds with { Height = bounds.Height - 3 * menu.Scale };
        DrawKeyLabel(caption, textBounds, chosen || hover ? SettingsCanvas.LightInk : SettingsCanvas.MainInk);
        if (!chosen && !Filter.MatchesKey(selected, _model.Assignments(selected))) menu.Canvas.Rect(bounds, new(0, 0, 0, 0.53f));
        menu.Hits.Add(new(bounds, () => Select(binding), Label: binding.DisplayName()));
    }

    /// <summary>
    /// Fits a key's physical caption in its bounds, including narrower keys and international labels.
    /// </summary>
    void DrawKeyLabel(string caption, UiRect bounds, Vector4 ink)
    {
        float width = bounds.Width / menu.Scale - 6;
        float size = Math.Clamp(13 * width / Math.Max(1, menu.Canvas.TextWidth(caption, 13)), 8, 13);
        menu.Canvas.Text(caption, bounds, size, ink, "Center", translate: false);
    }

    /// <summary>
    /// Physical legends stay short on the narrow keys. The details use the full name from Binding instead.
    /// </summary>
    static string KeyCaption(Key key)
    {
        string name = Binding.Of(key).DisplayName();
        if (key is >= Key.Keypad0 and <= Key.KeypadDivide) return name[4..];

        return key switch
        {
            Key.Escape => "Esc",
            Key.PageUp => "PgUp",
            Key.PageDown => "PgDn",
            Key.PrintScreen => "PrtSc",
            _ => name,
        };
    }

    /// <summary>
    /// Existing translated labels for the overview's legend.
    /// </summary>
    static string UsageLabel(KeybindUsage usage) => usage switch
    {
        KeybindUsage.Game => Loc.Tr("Meitou"),
        KeybindUsage.Mod => Loc.Tr("Mods"),
        KeybindUsage.InUse => Loc.Tr("In use"),
        KeybindUsage.Available => Loc.Tr("Available"),
        KeybindUsage.Locked => Loc.Tr("Locked"),
        _ => Loc.Tr("Warnings"),
    };

    /// <summary>
    /// The native brass and danger inks, with distinct muted colours for other types of assignment.
    /// </summary>
    static Vector4 UsageInk(KeybindUsage usage) => usage switch
    {
        KeybindUsage.Game => SettingsCanvas.Brass,
        KeybindUsage.Mod => new(0.38f, 0.63f, 0.81f, 1),
        KeybindUsage.InUse => new(0.72f, 0.62f, 0.80f, 1),
        KeybindUsage.Available => new(0.46f, 0.65f, 0.49f, 1),
        KeybindUsage.Locked => SettingsCanvas.MutedInk,
        _ => SettingsCanvas.DangerInk,
    };

    #endregion

    #region Details

    /// <summary>
    /// Widths of the common assignment and binding buttons, and the optional sharing button.
    /// </summary>
    const float AssignmentButtonWidth = 194, ShareButtonWidth = 92;

    /// <summary>
    /// The left edge of the assignment button and the binding buttons underneath it.
    /// </summary>
    float AssignmentButtonX => menu.ContentWidth - SettingsCanvas.CardPadX - AssignmentButtonWidth;

    /// <summary>
    /// The left edge of the owner and context column.
    /// </summary>
    float OwnerX => menu.ContentWidth * 0.64f;

    /// <summary>
    /// Text widths of the action and owner columns, with the same padding as the settings rows.
    /// </summary>
    float ActionWidth => OwnerX - 2 * SettingsCanvas.CardPadX;

    /// <summary>
    /// The owner column's width before the binding button.
    /// </summary>
    float OwnerWidth => AssignmentButtonX - OwnerX - SettingsCanvas.CardPadX;

    /// <summary>
    /// The displayed values and measured height of one assignment row.
    /// </summary>
    sealed record DetailRow(KeybindAssignment Assignment, string Label, string Hint, string Owner, string Context, float Height);

    /// <summary>
    /// The selected key, its status and all its actions. The selected modifier layer's actions appear first.
    /// </summary>
    void DrawDetails(float top)
    {
        var selected = Selected;
        var usage = _model.Usage(selected);
        var canvas = menu.Canvas;
        float width = menu.ContentWidth;
        float rowsTop = DrawDetailsHeader(selected, usage, top) + SettingsCanvas.FeatureGap;
        menu.Viewport = canvas.C(0, rowsTop, width, menu.ViewportBottom - rowsTop);
        var assignments = Filter.Active
            ? _model.AllAssignments.Where(Filter.MatchesAssignment)
                .OrderByDescending(a => a.Binding == selected)
                .ThenByDescending(a => a.Binding?.Plain == selected.Plain)
            : _model.Assignments(selected).OrderByDescending(a => _model.IsInLayer(a, selected)).ThenBy(a => a.Binding?.Modifiers);
        var rows = assignments.Select(Describe).ToArray();

        float totalHeight = rows.Sum(r => r.Height) + Math.Max(0, rows.Length - 1) * SettingsCanvas.FeatureGap;
        menu.MaxScroll = Math.Max(0, totalHeight * menu.Scale - menu.Viewport.Height);
        menu.Motion.AdvanceScroll();
        if (rows.Length == 0)
        {
            DrawEmpty(rowsTop, usage, Filter.Active);
            return;
        }

        float y = rowsTop - menu.ScrollOffset / menu.Scale;
        foreach (var row in rows)
        {
            if (y + row.Height >= rowsTop && y < menu.ViewportBottom) DrawRow(row, selected, y);
            y += row.Height + SettingsCanvas.FeatureGap;
        }
    }

    /// <summary>
    /// The selected combination and its status, with reassignment or intentional sharing of an occupied key.
    /// </summary>
    float DrawDetailsHeader(Binding selected, KeybindUsage usage, float top)
    {
        var canvas = menu.Canvas;
        const float labelSize = SettingsCanvas.RowLabelSize, pad = SettingsCanvas.CardPadX, buttonHeight = SettingsCanvas.RowControlHeight;
        float width = menu.ContentWidth;
        float height = SettingsCanvas.RowHeight(canvas.TextHeight("Mg", 0, labelSize), canvas.TextHeight("Mg", 0, SettingsCanvas.RowHintSize));
        bool assignable = usage != KeybindUsage.Locked && Takers(selected).Any();
        bool occupied = assignable && _model.Assignments(selected).Any(a => a.Binding == selected);
        float innerRight = width - pad;
        float assignX = AssignmentButtonX;
        float shareX = assignX - 4 - ShareButtonWidth;
        float statusX = OwnerX;
        float statusRight = assignable ? (occupied ? shareX : assignX) - pad : innerRight;
        float statusWidth = Math.Max(0, statusRight - statusX);
        float titleRight = statusX - pad;
        canvas.DrawGroupCard(canvas.C(0, top, width, height));
        if (Filter.Active)
        {
            float keyX = pad + canvas.TextWidth(Loc.Tr("Search results"), labelSize) + 16;
            canvas.Text("Search results", canvas.C(pad, top, keyX - pad - 4, height), labelSize, SettingsCanvas.LightInk);
            canvas.Text(selected.DisplayName(), canvas.C(keyX, top, titleRight - keyX, height), labelSize, SettingsCanvas.LightInk,
                translate: false);
        }
        else canvas.Text(selected.DisplayName(), canvas.C(pad, top, titleRight - pad, height), labelSize, SettingsCanvas.LightInk, translate: false);
        canvas.Text(UsageLabel(usage), canvas.C(statusX, top, statusWidth, height), 13, UsageInk(usage), "Left VCenter", translate: false);
        if (assignable)
        {
            float buttonY = top + (height - buttonHeight) / 2;
            var button = canvas.C(assignX, buttonY, AssignmentButtonWidth, buttonHeight);
            var anchor = canvas.C(innerRight - 340, top, 340, height);
            canvas.Button("Assign a control", button, () => ChooseAction(selected, anchor));
            if (occupied)
                canvas.Button("Share", canvas.C(shareX, buttonY, ShareButtonWidth, buttonHeight), () => ChooseAction(selected, anchor, share: true));
        }

        return top + height;
    }

    /// <summary>
    /// The actions that can take this combination and do not have it yet: one at most for a modifier key on its own
    /// (<see cref="SettingsMenu.LoneModifierAction"/>).
    /// </summary>
    IEnumerable<InputAction> Takers(Binding binding) =>
        menu.Bindings.Actions.Where(SettingsMenu.CanEditBinding)
            .Where(a => !menu.Bindings.Get(a).Contains(binding))
            .Where(a => SettingsMenu.RefusedBinding(a, binding, menu.Bindings.ModAction(a) is not null) is null);

    /// <summary>
    /// The existing settings choice popup lists the actions that can take this combination, including unbound mod actions.
    /// </summary>
    void ChooseAction(Binding binding, UiRect anchor, bool share = false)
    {
        var actions = Takers(binding).ToArray();
        if (actions.Length == 0) return;

        var labels = actions.Select(a => menu.Bindings.ModAction(a) is { } mod
            ? $"{mod.OwnerName}: {mod.ShownLabel}" : Loc.Tr(SettingsMenu.ActionLabel(a))).ToArray();
        menu.OpenChoice(SettingsMenu.Choice.Searchable(labels, i => menu.SetBinding(actions[i], binding, add: true, share: share)), anchor);
    }

    /// <summary>
    /// The details' empty state distinguishes an unbound key from a reserved control.
    /// </summary>
    void DrawEmpty(float top, KeybindUsage usage, bool noMatches)
    {
        string label = noMatches ? Loc.Tr("No matches") : usage == KeybindUsage.Locked ? Loc.Tr("Locked") : Loc.Tr("Unbound");
        menu.Canvas.Text(label, menu.Canvas.C(12, top, menu.ContentWidth - 24, 42), 14, SettingsCanvas.MutedInk, "Center");
    }

    /// <summary>
    /// The name and explanation already used by the Controls list, with the mod owner and relevant key map.
    /// </summary>
    DetailRow Describe(KeybindAssignment assignment)
    {
        var action = assignment.Action;
        string label = assignment.Mod?.ShownLabel ?? Loc.Tr(SettingsMenu.ActionLabel(action));
        string hint = assignment.Mod is null && SettingsMenu.CanEditBinding(action)
            ? Loc.Tr(SettingHints.BindingHint(action)) : "";
        string owner = assignment.Mod?.OwnerName ?? Loc.Tr("Meitou");
        string context = Context(action);
        var canvas = menu.Canvas;
        float actionHeight = SettingsCanvas.RowHeight(canvas.TextHeight(label, ActionWidth, SettingsCanvas.RowLabelSize),
            hint.Length > 0 ? canvas.TextHeight(hint, ActionWidth, SettingsCanvas.RowHintSize) : null);
        float ownerHeight = SettingsCanvas.RowHeight(canvas.TextHeight(owner, OwnerWidth, 13),
            canvas.TextHeight(context, OwnerWidth, SettingsCanvas.RowHintSize));
        return new(assignment, label, hint, owner, context, Math.Max(actionHeight, ownerHeight));
    }

    /// <summary>
    /// Where a built-in action is relevant. A mod action's registered key is in the general key map.
    /// </summary>
    static string Context(InputAction action)
    {
        if (InputBindings.IsBuildMap(action)) return Loc.Tr("Build mode");
        if (action == InputAction.RotateItem) return Loc.Tr("Inventory");
        if (action == InputAction.PanMap) return Loc.Tr("Map");
        if (action is InputAction.OpenChat or InputAction.ToggleChat or InputAction.TogglePlayers or InputAction.PushToTalk
            or InputAction.ToggleVoiceMute)
            return Loc.Tr("Multiplayer");

        return Loc.Tr("General");
    }

    /// <summary>
    /// An assignment's action and hint, owner and context, then its actual binding as the edit button; other layers stay visible but subdued.
    /// </summary>
    void DrawRow(DetailRow row, Binding selected, float y)
    {
        var canvas = menu.Canvas;
        var clip = menu.Viewport;
        float width = menu.ContentWidth;
        bool active = Filter.Active || _model.IsInLayer(row.Assignment, selected);
        var ink = row.Assignment.Conflict ? UsageInk(KeybindUsage.Conflict)
            : active ? UsageInk(row.Assignment.Mod is null ? KeybindUsage.Game : KeybindUsage.Mod) : SettingsCanvas.MainInk;

        canvas.DrawFeatureCard(canvas.C(0, y, width, row.Height), clip);
        DrawRowAction(row, y, ink);
        DrawRowOwner(row, y, ink);
        string binding = row.Assignment.Binding?.DisplayName() ?? Loc.Tr("Unbound");
        float buttonHeight = SettingsCanvas.RowControlHeight;
        canvas.Button(binding, canvas.C(AssignmentButtonX, y + (row.Height - buttonHeight) / 2, AssignmentButtonWidth, buttonHeight),
            () => menu.BeginBinding(row.Assignment.Action, row.Assignment.Binding), clip: clip,
            disabled: !SettingsMenu.CanEditBinding(row.Assignment.Action), translate: false,
            hoverId: $"keybind:{row.Assignment.Action}:{binding}");
    }

    /// <summary>
    /// The action label and (for built-in actions) its existing Controls hint.
    /// </summary>
    void DrawRowAction(DetailRow row, float y, Vector4 ink)
    {
        var canvas = menu.Canvas;
        float x = SettingsCanvas.CardPadX;
        float w = ActionWidth;
        float height = canvas.TextHeight(row.Label, w, SettingsCanvas.RowLabelSize);
        float top = y + SettingsCanvas.RowPadY;
        canvas.Text(row.Label, canvas.C(x, top, w, height + 1), SettingsCanvas.RowLabelSize, ink, "Left Top", menu.Viewport,
            wrap: true, translate: false);
        if (row.Hint.Length > 0)
        {
            float hintHeight = canvas.TextHeight(row.Hint, w, SettingsCanvas.RowHintSize);
            canvas.Text(row.Hint, canvas.C(x, top + height + 1, w, hintHeight + 1), SettingsCanvas.RowHintSize, SettingsCanvas.HintInk,
                "Left Top", menu.Viewport, wrap: true, translate: false);
        }
    }

    /// <summary>
    /// The owning mod or Meitou, with its context beneath it.
    /// </summary>
    void DrawRowOwner(DetailRow row, float y, Vector4 ink)
    {
        var canvas = menu.Canvas;
        float x = OwnerX;
        float w = OwnerWidth;
        float height = canvas.TextHeight(row.Owner, w, 13);
        float top = y + SettingsCanvas.RowPadY;
        canvas.Text(row.Owner, canvas.C(x, top, w, height + 1), 13, ink, "Left Top", menu.Viewport, wrap: true, translate: false);
        float contextHeight = canvas.TextHeight(row.Context, w, SettingsCanvas.RowHintSize);
        canvas.Text(row.Context, canvas.C(x, top + height + 1, w, contextHeight + 1), SettingsCanvas.RowHintSize, SettingsCanvas.HintInk,
            "Left Top", menu.Viewport, wrap: true, translate: false);
    }

    #endregion
}
