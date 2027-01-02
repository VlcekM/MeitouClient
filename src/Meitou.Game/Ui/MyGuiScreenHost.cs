using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// A widget event of a screen: the widget, the action (its own, or select, accept, text), the text and the value; <paramref name="Press"/> marks a
/// legacy slider's event raised by the mouse button going down on it, not by a drag.
/// </summary>
public sealed record MyGuiEvent(string Screen, string Widget, string Action, string Text = "", float Value = 0, bool Press = false);

/// <summary>
/// A screen's controls as one arrange laid them out.
/// </summary>
public sealed record MyGuiScreenFrame(string Id, IReadOnlyList<UiControl> Controls);

/// <summary>
/// Window lifetime, z-order, capture, focus and template events for the original MyGUI layouts.
/// </summary>
public sealed partial class MyGuiScreenHost(MyGuiResources resources)
{
    #region State

    /// <summary>
    /// The registered screens by id.
    /// </summary>
    readonly Dictionary<string, Screen> _screens = new(StringComparer.Ordinal);

    /// <summary>
    /// The open screens, bottom first (panels at the bottom).
    /// </summary>
    readonly List<string> _open = [];

    /// <summary>
    /// Each follower's leader (<see cref="Follow"/>).
    /// </summary>
    readonly Dictionary<string, string> _leaders = new(StringComparer.Ordinal);

    /// <summary>
    /// The screens as the last <see cref="Arrange"/> laid them out.
    /// </summary>
    IReadOnlyList<MyGuiScreenFrame> _frame = [];

    /// <summary>
    /// The edit box with the keyboard focus; null for none.
    /// </summary>
    (string Screen, string Widget)? _focus;

    /// <summary>
    /// The focused edit box's text, caret and selection.
    /// </summary>
    UiTextBuffer? _edit;

    /// <summary>
    /// The focused box's text and caret as last arranged.
    /// </summary>
    (string Screen, string Widget, string Text, int Caret)? _caretShown;

    /// <summary>
    /// The focused box scrolls to its caret: from a change of its text or caret until the player scrolls the box.
    /// </summary>
    bool _followCaret;

    /// <summary>
    /// The window being dragged, where the drag began and the window's offset then.
    /// </summary>
    (string Screen, Vector2 At, Vector2 Offset)? _drag;

    /// <summary>
    /// A press in the focused edit box is selecting by drag.
    /// </summary>
    bool _selecting;

    /// <summary>
    /// The bounds of the edit box being drag-selected, for resolving a pointer move before the next focused draw.
    /// </summary>
    UiRect? _selectingBounds;

    /// <summary>
    /// The last list line clicked and when, for the double click that accepts it; the window a double click has (the system's default, 500 ms).
    /// </summary>
    (string Screen, string List, int Line, long At)? _lastListClick;

    /// <summary>
    /// The double-click time, seconds.
    /// </summary>
    const double DoubleClickSeconds = 0.5;

    /// <summary>
    /// The last press in an edit box and when, for the double click that selects a word.
    /// </summary>
    (string Screen, string Widget, long At)? _lastEditPress;

    /// <summary>
    /// An edit box's double-click time, seconds (MyGUI <c>INPUT_TIME_DOUBLE_CLICK</c>, from one click to the next on the same widget).
    /// </summary>
    const double EditDoubleClickSeconds = 0.25;

    /// <summary>
    /// A button pressed, a list line selected or accepted, or an edit box's text changed.
    /// </summary>
    public event Action<MyGuiEvent>? Activated;

    /// <summary>
    /// Modal screens whose empty surroundings let a click through to the screens under them (the title's windows: another title button replaces
    /// them).
    /// </summary>
    public Func<string, bool>? PassThrough { get; set; }

    /// <summary>
    /// The text index under the pointer in the edit box the renderer last drew there (null: none); a press places the caret, a drag selects
    /// (Meitou: MyGUI does both).
    /// </summary>
    public Func<Vector2, int?>? CaretAt { get; set; }

    /// <summary>
    /// Like <see cref="CaretAt"/>, with the pressed box's bounds (for border clicks) and a flag to track the focused box outside its bounds while
    /// dragging.
    /// </summary>
    internal Func<Vector2, UiRect?, bool, int?>? CaretAtBox { get; set; }

    /// <summary>
    /// Optional predicate of open screen IDs rendered natively outside MyGUI so <see cref="Arrange"/> omits them from layout and hit-testing.
    /// </summary>
    internal Func<string, bool>? SkipScreen { get; set; }

    #endregion

    #region Screens

    /// <summary>
    /// A registered screen: its layout, kind and the state it keeps while closed (offset, pin, texts, tabs, list selections and scrolls).
    /// </summary>
    sealed partial class Screen(MyGuiLayout layout, bool modal, bool centreRoot, bool panel = false)
    {
        /// <summary>
        /// The screen's layout, its templates expanded.
        /// </summary>
        public MyGuiLayout Layout { get; set; } = layout;

        /// <summary>
        /// A modal screen: it takes every click outside it (unless it passes through).
        /// </summary>
        public bool Modal { get; } = modal;

        /// <summary>
        /// A HUD panel: drawn under every window, never raised or closed by Escape.
        /// </summary>
        public bool Panel { get; } = panel;

        /// <summary>
        /// The root is centred on the screen.
        /// </summary>
        public bool CentreRoot { get; } = centreRoot;

        /// <summary>
        /// How far the window was moved from its layout position.
        /// </summary>
        public Vector2 Offset;

        /// <summary>
        /// The pin button is down.
        /// </summary>
        public bool Pinned;

        /// <summary>
        /// The edit boxes' and captions' texts by widget.
        /// </summary>
        public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The tab controls' selected tabs by widget.
        /// </summary>
        public Dictionary<string, int> Tabs { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The lists' selected lines by widget.
        /// </summary>
        public Dictionary<string, int> Selected { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The scroll offsets by widget.
        /// </summary>
        public Dictionary<string, float> Scroll { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// A screen is open.
    /// </summary>
    public bool HasWindows => _open.Count > 0;

    /// <summary>
    /// The open screens' ids, the front one last.
    /// </summary>
    public IReadOnlyList<string> OpenIds => _open;

    /// <summary>
    /// A modal screen is open.
    /// </summary>
    public bool HasModal => _open.Any(id => _screens[id].Modal);

    /// <summary>
    /// Whether screen <paramref name="id"/> is modal.
    /// </summary>
    public bool IsModal(string id) => _screens[id].Modal;

    /// <summary>
    /// A window drag or a widget captures the pointer.
    /// </summary>
    public bool CapturesPointer => _drag is not null || CapturesWidget;

    /// <summary>
    /// An edit box has the keyboard focus.
    /// </summary>
    public bool HasKeyboardFocus => _focus is not null;

    /// <summary>
    /// The registered screens' ids.
    /// </summary>
    public IReadOnlyList<string> Registered => _screens.Keys.ToArray();

    /// <summary>
    /// The open screens' ids, bottom first.
    /// </summary>
    public IReadOnlyList<string> OpenScreens => _open.ToArray();

    /// <summary>
    /// Whether the open screens are <paramref name="ids"/>, bottom first (as <see cref="OpenScreens"/> would list them, without copying them).
    /// </summary>
    public bool OpenScreensAre(ReadOnlySpan<string> ids) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_open).SequenceEqual(ids);

    /// <summary>
    /// Registers screen <paramref name="id"/> with <paramref name="layout"/> (its templates expanded).
    /// </summary>
    public void Register(string id, MyGuiLayout layout, bool modal = false, bool centreRoot = false) =>
        _screens.Add(id, new(MyGuiTemplates.Expand(layout, resources), modal, centreRoot));

    /// <summary>
    /// Registers a HUD panel taken out of the HUD layout so that its edit boxes take typing (the town panel): drawn under every window, never raised,
    /// never closed by Escape.
    /// </summary>
    public void RegisterPanel(string id, MyGuiLayout layout) =>
        _screens.Add(id, new(MyGuiTemplates.Expand(layout, resources), false, false, panel: true));

    /// <summary>
    /// Swaps a screen's layout for one composed at run time (rows the code makes from templates, as the original's <c>createWidgetT</c>); the
    /// screen's state stays.
    /// </summary>
    public void Replace(string id, MyGuiLayout layout) => _screens[id].Layout = MyGuiTemplates.Expand(layout, resources);

    /// <summary>
    /// Screen <paramref name="id"/>'s layout.
    /// </summary>
    public MyGuiLayout Layout(string id) => _screens[id].Layout;

    /// <summary>
    /// Whether screen <paramref name="id"/> is open.
    /// </summary>
    public bool IsOpen(string id) => _open.Contains(id);

    /// <summary>
    /// Whether the open window's pin button is down (closing the window lets it go).
    /// </summary>
    public bool IsPinned(string id) => _open.Contains(id) && _screens[id].Pinned;

    /// <summary>
    /// Puts the pin button of screen <paramref name="id"/> down or up.
    /// </summary>
    public void SetPinned(string id, bool pinned) => _screens[id].Pinned = pinned;

    /// <summary>
    /// Whether screen <paramref name="id"/> is registered.
    /// </summary>
    public bool IsRegistered(string id) => _screens.ContainsKey(id);

    #endregion

    #region Window lifetime

    /// <summary>
    /// Opens screen <paramref name="id"/> on top (a panel at the bottom), dropping the keyboard focus.
    /// </summary>
    public void Open(string id)
    {
        if (!_screens.TryGetValue(id, out var s)) throw new KeyNotFoundException(id);

        if (s.Panel)
        {
            if (!_open.Contains(id)) _open.Insert(0, id);
            return;
        }

        _open.Remove(id);
        _open.Add(id);
        _focus = null;
        _edit = null;
        _keyButton = null;
    }

    /// <summary>
    /// Marries <paramref name="id"/> to <paramref name="leader"/> (the original's bag window beside the inventory): a drag on either moves both,
    /// closing the leader closes it and Escape on it closes the leader.
    /// </summary>
    public void Follow(string id, string leader) => _leaders[id] = leader;

    /// <summary>
    /// Closes screen <paramref name="id"/> and its followers: its pin, focus, drag and widget state let go.
    /// </summary>
    public void Close(string id)
    {
        foreach (var (follower, leader) in _leaders.ToArray())
        {
            if (leader == id && _open.Contains(follower)) Close(follower);
        }

        _open.Remove(id);
        _screens[id].Pinned = false;
        if (_focus?.Screen == id)
        {
            _focus = null;
            _edit = null;
        }

        if (_keyButton?.Screen == id) _keyButton = null;
        if (_drag?.Screen == id) (_drag, _moved) = (null, false);
        _screens[id].RestorePosition = true;
        ForgetWidgets(id);
        _frame = _frame.Where(f => f.Id != id).ToArray();
    }

    /// <summary>
    /// Closes every open screen.
    /// </summary>
    public void CloseAll()
    {
        foreach (string id in _open.ToArray()) Close(id);
    }

    /// <summary>
    /// Drops the selection of list <paramref name="list"/>.
    /// </summary>
    public void ClearSelection(string id, string list) => _screens[id].Selected.Remove(list);

    /// <summary>
    /// Selects tab <paramref name="index"/> (at least 0) of tab control <paramref name="widget"/>.
    /// </summary>
    public void SetTab(string id, string widget, int index) => _screens[id].Tabs[widget] = Math.Max(0, index);

    /// <summary>
    /// Where open screen <paramref name="id"/> was last placed, in pixels; null while it is closed or before it was first placed.
    /// </summary>
    public UiRect? PlacedBounds(string id)
    {
        if (!IsOpen(id) || !_screens.TryGetValue(id, out var s) || s.PlacedSize == Vector2.Zero) return null;

        return new UiRect(s.Placed.X, s.Placed.Y, s.PlacedSize.X, s.PlacedSize.Y);
    }

    /// <summary>
    /// Where a screen has been moved from its layout position (a dragged window keeps its offset; the host may place a window beside another).
    /// </summary>
    public Vector2 GetOffset(string id) => _screens[id].Offset;

    /// <summary>
    /// Moves screen <paramref name="id"/> by <paramref name="offset"/> from its layout position.
    /// </summary>
    public void SetOffset(string id, Vector2 offset)
    {
        _screens[id].Offset = offset;
        _screens[id].Dragged = false;
        _screens[id].RestorePosition = true;
    }

    /// <summary>
    /// Sets a widget's text (the focused edit box's too).
    /// </summary>
    public void SetText(string id, string widget, string text)
    {
        _screens[id].Text[widget] = text;
        if (_focus == (id, widget)) _edit?.Set(text);
    }

    /// <summary>
    /// A widget's text; empty for none.
    /// </summary>
    public string GetText(string id, string widget) => _screens[id].Text.GetValueOrDefault(widget) ?? "";

    /// <summary>
    /// The selected tab of tab control <paramref name="widget"/>.
    /// </summary>
    public int GetTab(string id, string widget) => _screens[id].Tabs.GetValueOrDefault(widget);

    /// <summary>
    /// Ends typing in the focused edit box (a press the screen's decoration took).
    /// </summary>
    public void Blur()
    {
        _focus = null;
        _edit = null;
        _keyButton = null;
    }

    /// <summary>
    /// The edit box being typed in (also one a screen's decoration added): its screen, name, caret and selection; null: none.
    /// </summary>
    public (string Screen, string Widget, int Caret, int SelectionStart, int SelectionLength)? Focus =>
        _focus is { } f && _edit is not null ? (f.Screen, f.Widget, _edit.Caret, _edit.SelectionStart, _edit.SelectionLength) : null;

    #endregion

    #region Arrange

    /// <summary>
    /// Lays out the open screens (modal ones last) with their kept state, the caret, the pin and the keyboard focus; <paramref name="decorate"/> adds
    /// a screen's own controls.
    /// </summary>
    public IReadOnlyList<MyGuiScreenFrame> Arrange(int width, int height, Func<string, UiBindings> bind,
        Action<string, List<UiControl>>? decorate = null)
    {
        var result = new List<MyGuiScreenFrame>();
        RepeatTick();
        (string, string, string, int)? caret = _focus is { } at && _edit is not null ? (at.Screen, at.Widget, _edit.Text, _edit.Caret) : null;
        if (caret != _caretShown) (_caretShown, _followCaret) = (caret, caret is not null);
        foreach (string id in _open.OrderBy(i => _screens[i].Modal ? 1 : 0).ToArray())
        {
            if (SkipScreen?.Invoke(id) == true) continue;
            var s = _screens[id];
            var b = bind(id);
            foreach (var t in s.Tabs) b.SelectedTabs[t.Key] = t.Value;
            foreach (var t in s.Text) b.Text[t.Key] = t.Value;
            foreach (var t in s.Selected) b.SelectedItems[t.Key] = t.Value;
            foreach (var t in s.Scroll) b.ScrollOffsets[t.Key] = t.Value;
            PushWidgetState(id, s, b);
            ApplyCaret(id, s, b);
            PlaceRoots(id, s, b, width, height);
            var controls = MyGuiPresentation.Arrange(s.Layout, width, height, b, resources.Layers).ToList();
            KeepCaretScroll(id, s, controls);
            PinChecked(s, controls);
            decorate?.Invoke(id, controls);
            BringPopupsForward(controls);
            ArrangeKeyboard(id, controls);
            result.Add(new(id, controls));
        }

        _frame = result;
        return _frame;
    }

    /// <summary>
    /// Moves an open combo box's popup list over the controls the screen added after arranging (the Items window's item cells), so the list is drawn
    /// and picked above them.
    /// </summary>
    static void BringPopupsForward(List<UiControl> controls)
    {
        if (!controls.Any(c => c.Properties.ContainsKey(MyGuiPresentation.PopupProperty))) return;

        var popups = controls.Where(c => c.Properties.ContainsKey(MyGuiPresentation.PopupProperty)).ToList();
        controls.RemoveAll(c => c.Properties.ContainsKey(MyGuiPresentation.PopupProperty));
        controls.AddRange(popups);
    }

    /// <summary>
    /// The focused box's caret and selection, on the widgets that carry its name (or whose caption owner it is).
    /// </summary>
    void ApplyCaret(string id, Screen s, UiBindings b)
    {
        if (_focus is not { } f || f.Screen != id || _edit is null) return;

        foreach (var widget in s.Layout.Widgets.Where(w => w.Name == f.Widget || w.Properties.GetValueOrDefault("CaptionOwner") == f.Widget))
        {
            var current = b.Properties.GetValueOrDefault(widget.Name) ?? new Dictionary<string, string>();
            var properties = new Dictionary<string, string>(current, StringComparer.Ordinal)
            {
                ["Focused"] = "true",
                [MyGuiPresentation.FollowCaretProperty] = _followCaret ? "true" : "false",
                ["CaretIndex"] = _edit.Caret.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["SelectionStart"] = _edit.SelectionStart.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["SelectionLength"] = _edit.SelectionLength.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            if (widget.Properties.GetValueOrDefault("SkipCaption") != "true") b.Properties[widget.Name] = properties;
        }
    }

    /// <summary>
    /// Keeps where a box that follows its caret was scrolled to, so it stays there once the player scrolls it.
    /// </summary>
    void KeepCaretScroll(string id, Screen s, List<UiControl> controls)
    {
        if (!_followCaret || _focus is not { } f || f.Screen != id) return;

        var bar = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("BarKey") == f.Widget && c.Properties.ContainsKey("BarPos"));
        if (bar is not null) s.Scroll[f.Widget] = Num(bar, "BarPos");
    }

    /// <summary>
    /// The player scrolled <paramref name="key"/>: a focused box of that name stops following its caret.
    /// </summary>
    void StopFollowingCaret(string key)
    {
        if (_focus?.Widget == key) _followCaret = false;
    }

    /// <summary>
    /// A pinned window's pin button stays down (the skin's checked state, else pushed).
    /// </summary>
    static void PinChecked(Screen s, List<UiControl> controls)
    {
        if (!s.Pinned) return;

        for (int i = 0; i < controls.Count; i++)
        {
            if (!controls[i].Action.StartsWith("mygui:pin", StringComparison.Ordinal)) continue;

            var properties = new Dictionary<string, string>(controls[i].Properties) { ["Checked"] = "true", ["StateSelected"] = "true" };
            controls[i] = controls[i] with { Properties = properties };
        }
    }

    /// <summary>
    /// The screen and control under <paramref name="p"/>, from the top; a modal screen that does not pass clicks through takes the click on its
    /// surroundings.
    /// </summary>
    (string Id, UiControl Control)? Pick(Vector2 p)
    {
        foreach (var screen in _frame.Reverse())
        {
            if (MyGuiPresentation.HitTest(screen.Controls, p.X, p.Y) is { } hit) return (screen.Id, hit);

            if (_screens[screen.Id].Modal && PassThrough?.Invoke(screen.Id) != true)
                return (screen.Id, new UiControl("modal", "Widget", default, "", "", "", false, new Dictionary<string, string>(), default));
        }

        return null;
    }

    /// <summary>
    /// Whether a screen takes the point <paramref name="p"/>.
    /// </summary>
    public bool Contains(Vector2 p) => Pick(p) is not null;

    /// <summary>
    /// The screens as the last <see cref="Arrange"/> laid them out (what <see cref="HitTest"/> picks from).
    /// </summary>
    public IReadOnlyList<MyGuiScreenFrame> LastFrame => _frame;

    /// <summary>
    /// The screen and control under <paramref name="p"/> (<see cref="Pick"/>).
    /// </summary>
    public (string Screen, UiControl Control)? HitTest(Vector2 p) => Pick(p);

    #endregion

    #region Pointer and keys

    /// <summary>
    /// The button or window chrome (close, pin, a tab) a left press went down on, which acts when the release is over it (MyGUI's click,
    /// docs/formats/mygui.md "Clicks"); null: none.
    /// </summary>
    (string Screen, string Widget, string Action)? _pressedButton;

    /// <summary>
    /// Presses the screen at <paramref name="p"/>. False outside every screen.
    /// </summary>
    public bool PointerDown(Vector2 p) => PointerDown(p, null);

    /// <summary>
    /// A press at <paramref name="p"/>: raises the window and presses its widget, chrome, edit box (placing the caret) or button, else starts a drag;
    /// false outside every screen. A button and the window's close, pin and tabs act on the release over them (<see cref="PointerUp(Vector2)"/>).
    /// <paramref name="beginButtonDrag"/> can take a button press and handle its release.
    /// </summary>
    internal bool PointerDown(Vector2 p, Func<string, UiControl, Vector2, bool>? beginButtonDrag)
    {
        _keyButton = null;
        _pressedButton = null;
        if (Pick(p) is not { } picked)
        {
            _focus = null;
            _edit = null;
            PressOutside(null);
            return false;
        }

        var (id, c) = picked;
        var s = _screens[id];
        if (!s.Panel) Raise(id);
        if (!c.Enabled) return true;
        if (PressWidget(id, c, p)) return true;

        if (c.Action.StartsWith("mygui:", StringComparison.Ordinal))
        {
            PressChrome(id, s, c);
            return true;
        }

        if (PressOverlayEdit(c, p)) return true;   // a code mod's text box placed in the screen (UiHost screen controls)
        if (c.Type == "EditBox" && c.Properties.GetValueOrDefault("Static") != "true")
        {
            PressEdit(id, c, p);
            return true;
        }

        _focus = null;
        _edit = null;
        if (c.Type == "Button")
        {
            if (beginButtonDrag?.Invoke(id, c, p) != true) _pressedButton = (id, c.Name, c.Action);
            return true;
        }

        BeginWindowDrag(id, s, p);
        return true;
    }

    /// <summary>
    /// Raises a pressed window to the top, below the pass-through windows over it: a click through the title's new-game window onto the title
    /// must not bury the window under the title's modal surroundings (#924).
    /// </summary>
    void Raise(string id)
    {
        int at = _open.IndexOf(id);
        if (at < 0) return;

        var passing = _open.Skip(at + 1)
            .Where(i => PassThrough?.Invoke(i) == true)
            .ToList();
        _open.RemoveAt(at);
        _open.Add(id);
        foreach (string over in passing)
        {
            _open.Remove(over);
            _open.Add(over);
        }
    }

    /// <summary>
    /// A press in an editable box: focuses it and places the caret for a drag selection, or on a second press soon after selects the word there.
    /// </summary>
    void PressEdit(string id, UiControl c, Vector2 p)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        bool twice = _lastEditPress is { } last && last.Screen == id && last.Widget == c.Name
            && System.Diagnostics.Stopwatch.GetElapsedTime(last.At, now).TotalSeconds < EditDoubleClickSeconds;
        _lastEditPress = twice ? null : (id, c.Name, now);
        if (_focus != (id, c.Name) || _edit is null) FocusEdit(id, c);
        if (ResolveCaret(p, c.Bounds, preferFocused: false) is not { } at) return;

        if (twice)
        {
            _edit!.SelectWord(at);
            return;
        }

        _edit!.Place(at);
        _selecting = true;
        _selectingBounds = c.Bounds;
    }

    /// <summary>
    /// Resolves the caret index at <paramref name="p"/> through <see cref="CaretAtBox"/> when set, else <see cref="CaretAt"/>.
    /// </summary>
    int? ResolveCaret(Vector2 p, UiRect? within, bool preferFocused) =>
        CaretAtBox is { } box ? box(p, within, preferFocused) : CaretAt?.Invoke(p);

    /// <summary>
    /// A press on the window's own chrome: a list line (<c>mygui:list:</c>) is picked at once (MyGUI's ListBox selects on the press); close, pin
    /// and a tab wait for the release over them.
    /// </summary>
    void PressChrome(string id, Screen s, UiControl c)
    {
        var parts = c.Action.Split(':');
        if (parts[1] != "list")
        {
            _pressedButton = (id, c.Name, c.Action);
            return;
        }

        if (parts.Length != 4) return;

        int selected = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
        ListLinePressed(id, s, c, parts[2], selected);
    }

    /// <summary>
    /// A click on the window's own chrome: close, pin, a tab, a list's column header or a combo box's list item.
    /// </summary>
    void ClickChrome(string id, Screen s, UiControl c)
    {
        var parts = c.Action.Split(':');
        int index = parts.Length == 4 && int.TryParse(parts[3], System.Globalization.CultureInfo.InvariantCulture, out int at) ? at : -1;
        if (parts[1] == "close") Close(id);
        else if (parts[1] == "pin") s.Pinned = !s.Pinned;
        else if (parts[1] == "tab" && index >= 0) s.Tabs[parts[2]] = index;
        else if (parts[1] == "sort" && index >= 0) ClickSortHeader(id, parts[2], index);
        else if (parts[1] == "combo" && parts.Length == 4) ClickComboItem(id, parts[2], parts[3]);
    }

    /// <summary>
    /// A list line picked: it is selected, and a second click on the same line soon after accepts it.
    /// </summary>
    void ListLinePressed(string id, Screen s, UiControl c, string list, int selected)
    {
        s.Selected[list] = selected;
        Activated?.Invoke(new(id, list, "select", c.Argument, selected));

        // A second click on the same line soon after accepts it (MyGUI ListBox: eventListSelectAccept on a double click).
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (IsDoubleClick(id, list, selected, now))
        {
            _lastListClick = null;
            Activated?.Invoke(new(id, list, "accept", c.Argument, selected));
            return;
        }

        _lastListClick = (id, list, selected, now);
    }

    /// <summary>
    /// Whether a list click is the second on the same line of the same list within the double-click time.
    /// </summary>
    bool IsDoubleClick(string id, string list, int selected, long now) =>
        _lastListClick is { } last && last.Screen == id && last.List == list && last.Line == selected
        && System.Diagnostics.Stopwatch.GetElapsedTime(last.At, now).TotalSeconds < DoubleClickSeconds;

    /// <summary>
    /// A press on a window's title strip (<see cref="InDragStrip"/>) starts dragging it, or its leader when it is married to one
    /// (<see cref="Follow"/>).
    /// </summary>
    void BeginWindowDrag(string id, Screen s, Vector2 p)
    {
        var controls = _frame.First(f => f.Id == id).Controls;
        var root = controls.FirstOrDefault(n => n.Type == "Window");
        if (root is null || root.Properties.GetValueOrDefault("Movable") == "false" || !InDragStrip(controls, root, p)) return;

        if (_leaders.TryGetValue(id, out var leader) && _open.Contains(leader))
            _drag = (leader, p, _screens[leader].Offset);
        else
            _drag = (id, p, s.Offset);
    }

    /// <summary>
    /// Whether <paramref name="p"/> is on the strip that moves <paramref name="root"/>: its template's <c>Caption</c> part as laid out, at the
    /// template scale (MyGUI's Window moves only from parts with a move scale, the caption's; Kenshi's window templates have no other); a window
    /// without one, its top 38 px (<c>Kenshi_WindowCX</c>'s header).
    /// </summary>
    static bool InDragStrip(IReadOnlyList<UiControl> controls, UiControl root, Vector2 p)
    {
        var caption = controls.FirstOrDefault(c => c.Properties.GetValueOrDefault("TemplateOwner") == root.Name
            && c.Properties.GetValueOrDefault("TemplatePart") == "Caption");
        if (caption is null) return p.Y < root.Bounds.Y + 38;

        return caption.Bounds.Contains(p.X, p.Y);
    }

    /// <summary>
    /// A pointer move: the drag selection in the focused edit box, a captured widget, or the window drag; false when nothing took it.
    /// </summary>
    public bool PointerMove(Vector2 p)
    {
        if (_selecting && _edit is not null && ResolveCaret(p, _selectingBounds, preferFocused: true) is { } at)
        {
            _edit.Place(at, extend: true);
            return true;
        }

        if (MoveWidget(p)) return true;
        if (_drag is not { } d) return false;

        DragWindow(d, p);
        return true;
    }

    /// <summary>
    /// The pointer is released without a position: the drag, the selecting and the captured widget end, and a pressed button does not act.
    /// </summary>
    public void PointerUp()
    {
        if (_drag is { } drag && _moved)
        {
            SavePosition(drag.Screen);
            foreach (var (id, leader) in _leaders)
                if (leader == drag.Screen && _open.Contains(id)) SavePosition(id);
            if (Preferences is { RememberWindows: true, PersistWindows: true } config
                && InventoryWindows.ItemScreens.Contains(drag.Screen)) config.Save();
        }
        _moved = false;
        _drag = null;
        _selecting = false;
        _selectingBounds = null;
        _pressedButton = null;
        ReleaseWidget();
    }

    /// <summary>
    /// The left button is released at <paramref name="p"/>: as <see cref="PointerUp()"/>, and the pressed button or chrome acts when the release is
    /// over it (MyGUI's click; moved off before the release, nothing happens).
    /// </summary>
    public void PointerUp(Vector2 p)
    {
        var pressed = _pressedButton;
        PointerUp();
        if (pressed is not { } b || Pick(p) is not { } hit || !hit.Control.Enabled) return;
        if (hit.Id != b.Screen || hit.Control.Name != b.Widget || hit.Control.Action != b.Action) return;

        Click(hit.Id, hit.Control);
    }

    /// <summary>
    /// A click on a button or the window's chrome: the chrome acts, a button raises <see cref="Activated"/>.
    /// </summary>
    void Click(string id, UiControl c)
    {
        if (c.Action.StartsWith("mygui:", StringComparison.Ordinal))
            ClickChrome(id, _screens[id], c);
        else
            Activated?.Invoke(new(id, c.Name, c.Action));
    }

    /// <summary>
    /// The wheel over <paramref name="p"/>: scrolls the widget under it; false outside every screen.
    /// </summary>
    public bool Wheel(Vector2 p, float steps)
    {
        if (Pick(p) is not { } picked) return false;

        WheelWidget(picked.Id, p, steps);
        return true;
    }

    /// <summary>
    /// Escape: closes the open combo list, else the top window (or its leader); false when nothing is open.
    /// </summary>
    public bool Escape()
    {
        if (_open.Count == 0) return false;
        if (CloseCombo()) return true;

        var top = _frame.LastOrDefault(f => !_screens[f.Id].Panel)?.Id ?? _open.LastOrDefault(i => !_screens[i].Panel);
        if (top is not { } id) return false;

        Close(_leaders.TryGetValue(id, out var leader) && _open.Contains(leader) ? leader : id);
        return true;
    }

    /// <summary>
    /// Types <paramref name="value"/> into the focused edit box; false without one or for a control character.
    /// </summary>
    public bool TextInput(char value)
    {
        if (_focus is null || _edit is null || char.IsControl(value)) return false;

        _edit.Insert(value.ToString());
        PublishEdit();
        return true;
    }

    /// <summary>
    /// Stores the focused edit box's text and raises its text event (nothing when it is read-only).
    /// </summary>
    void PublishEdit()
    {
        if (_focus is not { } f || _edit is null || _edit.ReadOnly) return;

        _screens[f.Screen].Text[f.Widget] = _edit.Text;
        Activated?.Invoke(new(f.Screen, f.Widget, "text", _edit.Text));
    }

    /// <summary>
    /// An editing key in the focused edit box (copy, cut and paste through the clipboard); false without one.
    /// </summary>
    public bool EditKey(UiEditKey key, bool extend = false)
    {
        if (_focus is null || _edit is null) return false;
        if (key >= UiEditKey.Copy) return Clipboard(key);

        _edit.Key(key, extend);
        PublishEdit();
        return true;
    }

    /// <summary>
    /// Backspace in the focused edit box.
    /// </summary>
    public bool Backspace() => EditKey(UiEditKey.Backspace);

    /// <summary>
    /// Tab (Shift+Tab): the next edit box or button of the top window (<see cref="CycleFocus"/>).
    /// </summary>
    public bool FocusNext(bool backwards = false) => CycleFocus(backwards);

    /// <summary>
    /// Enter: activates the focused widget, else the top window's default button; false when nothing took it.
    /// </summary>
    public bool Submit()
    {
        if (ActivateFocused()) return true;
        if (_frame.LastOrDefault() is not { } top) return false;

        var button = top.Controls.FirstOrDefault(c => c.Type == "Button" && c.Enabled && c.Properties.GetValueOrDefault("DefaultAction") == "true");
        if (button is null) return false;

        Activated?.Invoke(new(top.Id, button.Name, button.Action));
        return true;
    }

    #endregion
}