using System.Numerics;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Title;
using EngineKey = Meitou.Game.Host.Input.Key;

namespace Meitou.Game.DevTools;

/// <summary>
/// The main menu's F10 scene switcher: a dropdown of every title scene (<see cref="AllScenes"/>) with previous/next stepping,
/// mouse-wheel scrolling and a button to copy the active camera code.
/// </summary>
sealed class TitleSceneMenu(GameHost host)
{
    #region State

    /// <summary>
    /// One entry of the title scene picker: its display label, biome region name and camera code.
    /// </summary>
    readonly record struct SceneEntry(string Label, string Region, string Code);

    /// <summary>
    /// Every title scene in picker order: Okran's Pride (the default) first, then <see cref="TitleSpots.Spots"/> sorted by region name, with
    /// multi-spot regions numbered (<c>#1</c>, <c>#2</c>).
    /// </summary>
    static readonly SceneEntry[] AllScenes = BuildAllScenes();

    /// <summary>
    /// Rows scrolled per wheel notch in the open dropdown.
    /// </summary>
    const int ScrollLines = 3;

    /// <summary>
    /// Maximum visible rows in the dropdown list before scrolling.
    /// </summary>
    const int MaxDropdownRows = 18;

    /// <summary>
    /// Background fill for the dropdown box and popup list.
    /// </summary>
    static readonly Vector4 FieldFill = new(0.12f, 0.14f, 0.18f, 0.96f);

    /// <summary>
    /// Subtle border colour around the dropdown box and popup list.
    /// </summary>
    static readonly Vector4 BorderColour = new(0.45f, 0.55f, 0.72f, 0.75f);

    /// <summary>
    /// Background highlight for the active scene row in the dropdown.
    /// </summary>
    static readonly Vector4 ActiveRowFill = new(0.14f, 0.36f, 0.2f, 0.55f);

    /// <summary>
    /// Text colour for the active scene row in the dropdown.
    /// </summary>
    static readonly Vector4 ActiveRowText = new(0.55f, 1f, 0.6f, 1);

    /// <summary>
    /// Background highlight for the keyboard-focused row in the dropdown.
    /// </summary>
    static readonly Vector4 CursorRowFill = new(0.25f, 0.4f, 0.65f, 0.65f);

    /// <summary>
    /// Muted text colour for hints and coordinates.
    /// </summary>
    static readonly Vector4 DimText = new(0.7f, 0.75f, 0.8f, 1);

    /// <summary>
    /// Status feedback text colour.
    /// </summary>
    static readonly Vector4 StatusText = new(1f, 0.9f, 0.4f, 1);

    /// <summary>
    /// Scrollbar track colour.
    /// </summary>
    static readonly Vector4 TrackColour = new(0.18f, 0.2f, 0.26f, 0.9f);

    /// <summary>
    /// Scrollbar thumb colour.
    /// </summary>
    static readonly Vector4 ThumbColour = new(0.48f, 0.58f, 0.76f, 0.9f);

    /// <summary>
    /// Whether the scene dropdown list is expanded.
    /// </summary>
    bool _dropdownOpen;

    /// <summary>
    /// Index of the first visible row in the expanded dropdown list.
    /// </summary>
    int _scroll;

    /// <summary>
    /// Keyboard-highlighted scene index inside the expanded dropdown list.
    /// </summary>
    int _cursor;

    /// <summary>
    /// Visible row count of the dropdown list as last drawn.
    /// </summary>
    int _visibleRows = MaxDropdownRows;

    /// <summary>
    /// Short status text shown under the hint (e.g. after copying the camera code).
    /// </summary>
    string _status = "";

    /// <summary>
    /// Outer panel rectangle as last drawn (x0, y0, x1, y1).
    /// </summary>
    Vector4? _panelRect;

    /// <summary>
    /// Dropdown box rectangle as last drawn.
    /// </summary>
    Vector4? _dropdownRect;

    /// <summary>
    /// Previous-scene button rectangle as last drawn.
    /// </summary>
    Vector4? _prevRect;

    /// <summary>
    /// Next-scene button rectangle as last drawn.
    /// </summary>
    Vector4? _nextRect;

    /// <summary>
    /// Copy-code button rectangle as last drawn.
    /// </summary>
    Vector4? _copyRect;

    /// <summary>
    /// Expanded dropdown popup rectangle as last drawn (null when collapsed).
    /// </summary>
    Vector4? _listRect;

    /// <summary>
    /// Scrollbar track rectangle as last drawn (null when all rows fit).
    /// </summary>
    Vector4? _trackRect;

    /// <summary>
    /// Clickable scene rows in the expanded dropdown list as last drawn.
    /// </summary>
    readonly List<(int Index, Vector4 Rect)> _listRows = [];

    /// <summary>
    /// The status line reported to the agent channel.
    /// </summary>
    internal string Status => _status;

    /// <summary>
    /// The active scene's label (for the agent channel).
    /// </summary>
    internal string CurrentLabel => AllScenes[CurrentIndex()].Label;

    /// <summary>
    /// Builds <see cref="AllScenes"/> from <see cref="TitleComposition.OkransPride"/> and <see cref="TitleSpots.Spots"/>.
    /// </summary>
    static SceneEntry[] BuildAllScenes()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var spot in TitleSpots.Spots)
            counts[spot.Region] = counts.GetValueOrDefault(spot.Region) + 1;

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<SceneEntry>(TitleSpots.Spots.Length + 1)
        {
            new("Okran's Pride (Default)", "Okran's Pride", TitleComposition.OkransPride),
        };
        foreach (var spot in TitleSpots.Spots.OrderBy(s => s.Region, StringComparer.OrdinalIgnoreCase))
        {
            string label = counts[spot.Region] > 1
                ? $"{spot.Region} #{seen[spot.Region] = seen.GetValueOrDefault(spot.Region) + 1}"
                : spot.Region;
            entries.Add(new(label, spot.Region, spot.Code));
        }

        return [.. entries];
    }

    #endregion

    #region Input

    /// <summary>
    /// Prepares the menu when opened: collapses the dropdown, clears stale status and syncs the cursor to the active scene.
    /// </summary>
    internal void Open()
    {
        _dropdownOpen = false;
        _status = "";
        _cursor = CurrentIndex();
        KeepCursorVisible();
    }

    /// <summary>
    /// Collapses the dropdown and clears cached hit rectangles when the menu closes.
    /// </summary>
    internal void Reset()
    {
        _dropdownOpen = false;
        _panelRect = null;
        _dropdownRect = null;
        _prevRect = null;
        _nextRect = null;
        _copyRect = null;
        _listRect = null;
        _trackRect = null;
        _listRows.Clear();
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies inside the panel or its expanded dropdown list.
    /// </summary>
    internal bool Contains(Vector2 at) =>
        _panelRect is { } panel && DebugMenu.Inside(panel, at)
        || _dropdownOpen && _listRect is { } list && DebugMenu.Inside(list, at);

    /// <summary>
    /// Closes the expanded dropdown if it is open; returns true when it was open and closed.
    /// </summary>
    internal bool CloseDropdown()
    {
        if (!_dropdownOpen) return false;
        _dropdownOpen = false;
        return true;
    }

    /// <summary>
    /// Handles mouse-wheel scrolling over the menu: scrolls the expanded dropdown list, or steps scenes when collapsed.
    /// </summary>
    internal void Scroll(float wheel)
    {
        int notches = -(int)MathF.Round(wheel);
        if (notches == 0) return;

        if (_dropdownOpen)
        {
            int maxScroll = Math.Max(0, AllScenes.Length - _visibleRows);
            _scroll = Math.Clamp(_scroll + notches * ScrollLines, 0, maxScroll);
            return;
        }

        Step(notches > 0 ? 1 : -1);
    }

    /// <summary>
    /// Handles a left click inside the panel or expanded dropdown list.
    /// </summary>
    internal void Click(Vector2 at)
    {
        if (_dropdownOpen && _listRect is { } list && DebugMenu.Inside(list, at))
        {
            if (_trackRect is { } track && DebugMenu.Inside(track, at))
            {
                ScrollToTrack(at.Y, track);
                return;
            }

            foreach (var (index, rect) in _listRows)
            {
                if (!DebugMenu.Inside(rect, at)) continue;
                Select(index);
                _dropdownOpen = false;
                return;
            }
            return;
        }

        if (_prevRect is { } prev && DebugMenu.Inside(prev, at))
        {
            Step(-1);
            return;
        }

        if (_nextRect is { } next && DebugMenu.Inside(next, at))
        {
            Step(1);
            return;
        }

        if (_dropdownRect is { } dropdown && DebugMenu.Inside(dropdown, at))
        {
            ToggleDropdown();
            return;
        }

        if (_copyRect is { } copy && DebugMenu.Inside(copy, at))
        {
            CopyCode();
            return;
        }

        _dropdownOpen = false;
    }

    /// <summary>
    /// Handles navigation keys: Left/Right step scenes, Enter/Down open the dropdown, Up/Down walk the open dropdown, Enter selects and Escape
    /// closes the dropdown or the menu.
    /// </summary>
    internal void Key(EngineKey key, Action closeMenu)
    {
        if (_dropdownOpen)
        {
            int count = AllScenes.Length;
            switch (key)
            {
                case EngineKey.Up:
                    _cursor = (_cursor + count - 1) % count;
                    KeepCursorVisible();
                    break;
                case EngineKey.Down:
                    _cursor = (_cursor + 1) % count;
                    KeepCursorVisible();
                    break;
                case EngineKey.Enter:
                    Select(_cursor);
                    _dropdownOpen = false;
                    break;
                case EngineKey.Left:
                    Step(-1);
                    break;
                case EngineKey.Right:
                    Step(1);
                    break;
                case EngineKey.Escape:
                    _dropdownOpen = false;
                    break;
            }
            return;
        }

        switch (key)
        {
            case EngineKey.Left:
                Step(-1);
                break;
            case EngineKey.Right:
                Step(1);
                break;
            case EngineKey.Enter or EngineKey.Down:
                ToggleDropdown();
                break;
            case EngineKey.Escape:
                closeMenu();
                break;
        }
    }

    /// <summary>
    /// Index of <see cref="TitleComposition.Spot"/> in <see cref="AllScenes"/>, or 0 when not listed.
    /// </summary>
    static int CurrentIndex()
    {
        for (int i = 0; i < AllScenes.Length; i++)
            if (string.Equals(AllScenes[i].Code, TitleComposition.Spot, StringComparison.OrdinalIgnoreCase)) return i;
        return 0;
    }

    /// <summary>
    /// Expands or collapses the dropdown list, syncing the highlight and scroll position to the active scene when opening.
    /// </summary>
    void ToggleDropdown()
    {
        _dropdownOpen = !_dropdownOpen;
        if (!_dropdownOpen) return;

        _cursor = CurrentIndex();
        KeepCursorVisible();
    }

    /// <summary>
    /// Switches the title screen to scene <paramref name="index"/>.
    /// </summary>
    void Select(int index)
    {
        int clamped = Math.Clamp(index, 0, AllScenes.Length - 1);
        _cursor = clamped;
        KeepCursorVisible();
        var scene = AllScenes[clamped];
        host.TitleScreen.SwitchSpot(scene.Code);
        _status = $"Scene {clamped + 1}/{AllScenes.Length}: {scene.Label}";
    }

    /// <summary>
    /// Steps to the previous or next scene, wrapping around the ends of <see cref="AllScenes"/>.
    /// </summary>
    void Step(int delta)
    {
        int count = AllScenes.Length;
        int next = (CurrentIndex() + delta + count) % count;
        Select(next);
    }

    /// <summary>
    /// Copies the active scene's camera code to the clipboard.
    /// </summary>
    void CopyCode()
    {
        string code = TitleComposition.Spot;
        if (host.Player.ClipboardWrite is { } write)
        {
            write(code);
            _status = $"Copied code: {code}";
        }
        else
        {
            _status = code;
        }
    }

    /// <summary>
    /// Adjusts <see cref="_scroll"/> so <see cref="_cursor"/> stays within the visible dropdown window.
    /// </summary>
    void KeepCursorVisible()
    {
        int maxScroll = Math.Max(0, AllScenes.Length - _visibleRows);
        if (_cursor < _scroll) _scroll = _cursor;
        else if (_cursor >= _scroll + _visibleRows) _scroll = _cursor - _visibleRows + 1;
        _scroll = Math.Clamp(_scroll, 0, maxScroll);
    }

    /// <summary>
    /// Jumps <see cref="_scroll"/> to match a click at vertical coordinate <paramref name="y"/> inside <paramref name="track"/>.
    /// </summary>
    void ScrollToTrack(float y, Vector4 track)
    {
        int maxScroll = Math.Max(0, AllScenes.Length - _visibleRows);
        if (maxScroll == 0) return;

        float frac = Math.Clamp((y - track.Y) / MathF.Max(1, track.W - track.Y), 0, 1);
        _scroll = Math.Clamp((int)MathF.Round(frac * maxScroll), 0, maxScroll);
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the title scene switcher panel and, when expanded, its scrollable dropdown list below the dropdown box.
    /// </summary>
    internal void Draw(DebugOverlay o, int width, int height, float top, string close, bool atRight, float scale,
        DebugOverlay.OverlayPass? pass)
    {
        int current = CurrentIndex();
        var scene = AllScenes[current];
        var pointer = host.Player.Mouse;

        float pad = 10 * scale, charWidth = o.CharWidth * scale, lineHeight = o.LineHeight * scale;
        int maxLabelChars = AllScenes.Max(s => s.Label.Length);
        string title = $"Title Scene   ({close} closes)";
        string hint = $"Click dropdown or </> to switch   Esc/{close} close";
        string poseLine = PoseSummary(scene.Code);
        int dropdownChars = maxLabelChars + 12;   // "00/41  " + label + "  v"
        int barChars = dropdownChars + 10;        // "<" + gap + dropdown + gap + ">"
        int infoChars = poseLine.Length + 13;     // pose + gap + "Copy code"
        int chars = Math.Max(Math.Max(title.Length, hint.Length), Math.Max(barChars, infoChars));
        if (_status.Length > 0) chars = Math.Max(chars, Math.Min(_status.Length, 72));

        float w = chars * charWidth + 2 * pad;
        float rowH = lineHeight * 1.35f;
        float statusExtra = _status.Length > 0 ? lineHeight * 1.15f : 0;
        float h = 2 * pad + 1.45f * lineHeight + rowH + 0.5f * lineHeight + lineHeight * 1.25f + 0.35f * lineHeight + lineHeight + statusExtra;
        float x0 = atRight ? Math.Max(8 * scale, width - w - 16 * scale) : 16 * scale;
        float y0 = top + 16 * scale;

        _panelRect = new Vector4(x0, y0, x0 + w, y0 + h);
        o.Rect(x0, y0, x0 + w, y0 + h, DebugOverlay.PanelColour);

        float y = y0 + pad;
        o.TextScaled(title, x0 + pad, y, DebugOverlay.TextColour, scale);
        y += 1.45f * lineHeight;

        DrawDropdownBar(o, x0 + pad, y, w - 2 * pad, rowH, current, scene, scale, pointer);
        y += rowH + 0.5f * lineHeight;

        DrawInfoRow(o, x0 + pad, y, w - 2 * pad, lineHeight, poseLine, scale, pointer);
        y += lineHeight * 1.25f + 0.35f * lineHeight;

        o.TextScaled(hint, x0 + pad, y, DimText, scale);
        if (_status.Length > 0)
        {
            string shown = _status.Length > chars ? _status[..Math.Max(1, chars - 3)] + "..." : _status;
            o.TextScaled(shown, x0 + pad, y + lineHeight * 1.15f, StatusText, scale);
        }

        if (_dropdownOpen) DrawDropdownList(o, width, height, current, scale, pointer);
        else ClearDropdownGeometry();

        o.Flush(width, height, null, pass);
    }

    /// <summary>
    /// Draws the <c>&lt;</c>, dropdown box and <c>&gt;</c> controls across <paramref name="width"/>.
    /// </summary>
    void DrawDropdownBar(DebugOverlay o, float x, float y, float width, float height, int current, SceneEntry scene, float scale,
        Vector2 pointer)
    {
        float gap = 6 * scale;
        float stepW = MathF.Round(o.CharWidth * scale * 3.2f);
        float dropW = MathF.Max(80 * scale, width - 2 * stepW - 2 * gap);

        _prevRect = DrawButton(o, x, y, stepW, height, "<", scale, pointer);

        float dx = x + stepW + gap;
        var dropRect = new Vector4(dx, y, dx + dropW, y + height);
        _dropdownRect = dropRect;
        o.Rect(dropRect.X, dropRect.Y, dropRect.Z, dropRect.W, FieldFill);
        DebugMenu.DrawHover(o, dropRect, pointer);
        DrawBorder(o, dropRect, _dropdownOpen ? DebugMenu.ButtonHoverColour : BorderColour, MathF.Max(1, MathF.Round(scale)));

        float textY = y + (height - o.LineHeight * scale) * 0.5f;
        string label = $"{current + 1:00}/{AllScenes.Length:00}  {scene.Label}";
        o.TextScaled(label, dx + 8 * scale, textY, DebugOverlay.TextColour, scale);

        string arrow = _dropdownOpen ? "^" : "v";
        float arrowX = dropRect.Z - (arrow.Length * o.CharWidth + 8) * scale;
        o.TextScaled(arrow, arrowX, textY, DimText, scale);

        _nextRect = DrawButton(o, dropRect.Z + gap, y, stepW, height, ">", scale, pointer);
    }

    /// <summary>
    /// Draws the decoded pose summary and the <c>Copy code</c> button on one row.
    /// </summary>
    void DrawInfoRow(DebugOverlay o, float x, float y, float width, float lineHeight, string poseLine, float scale, Vector2 pointer)
    {
        float btnH = lineHeight * 1.15f;
        float btnW = ("Copy code".Length * o.CharWidth + 14) * scale;
        float textY = y + (btnH - lineHeight) * 0.5f;

        o.TextScaled(poseLine, x, textY, DimText, scale);
        _copyRect = DrawButton(o, x + width - btnW, y, btnW, btnH, "Copy code", scale, pointer);
    }

    /// <summary>
    /// Draws the expanded scrollable dropdown list directly under <see cref="_dropdownRect"/>.
    /// </summary>
    void DrawDropdownList(DebugOverlay o, int width, int height, int current, float scale, Vector2 pointer)
    {
        _listRows.Clear();
        _trackRect = null;
        if (_dropdownRect is not { } anchor) return;

        var scenes = AllScenes;
        float pad = 4 * scale;
        float rowH = o.LineHeight * scale * 1.18f;
        float y0 = anchor.W + 3 * scale;
        int fitRows = Math.Max(4, (int)((height - y0 - 16 * scale - 2 * pad) / rowH));
        _visibleRows = Math.Clamp(fitRows, 4, Math.Min(MaxDropdownRows, scenes.Length));
        int maxScroll = Math.Max(0, scenes.Length - _visibleRows);
        _scroll = Math.Clamp(_scroll, 0, maxScroll);

        bool hasScroll = scenes.Length > _visibleRows;
        float scrollW = hasScroll ? 12 * scale : 0;
        float listW = MathF.Max(anchor.Z - anchor.X, (scenes.Max(s => s.Label.Length) + 6) * o.CharWidth * scale + 2 * pad + scrollW + 8 * scale);
        float x0 = Math.Clamp(anchor.X, 8 * scale, Math.Max(8 * scale, width - listW - 8 * scale));
        float listH = _visibleRows * rowH + 2 * pad;
        var listRect = new Vector4(x0, y0, x0 + listW, y0 + listH);
        _listRect = listRect;

        o.Rect(listRect.X, listRect.Y, listRect.Z, listRect.W, FieldFill);
        DrawBorder(o, listRect, BorderColour, MathF.Max(1, MathF.Round(scale)));

        float rowRight = listRect.Z - pad - scrollW;
        for (int row = 0; row < _visibleRows; row++)
        {
            int idx = _scroll + row;
            if (idx >= scenes.Length) break;

            float ry = y0 + pad + row * rowH;
            var rect = new Vector4(x0 + pad, ry, rowRight, ry + rowH);
            bool active = idx == current;
            bool focused = idx == _cursor;

            if (active) o.Rect(rect.X, rect.Y, rect.Z, rect.W, ActiveRowFill);
            if (focused) o.Rect(rect.X, rect.Y, rect.Z, rect.W, CursorRowFill);
            DebugMenu.DrawHover(o, rect, pointer);
            _listRows.Add((idx, rect));

            string text = $"{idx + 1:00}. {scenes[idx].Label}";
            float ty = ry + (rowH - o.LineHeight * scale) * 0.5f;
            o.TextScaled(text, rect.X + 6 * scale, ty, active ? ActiveRowText : DebugOverlay.TextColour, scale);
        }

        if (hasScroll)
        {
            var track = new Vector4(rowRight + 3 * scale, y0 + pad, listRect.Z - pad, listRect.W - pad);
            _trackRect = track;
            DrawScrollbar(o, track, scenes.Length, _visibleRows, _scroll, scale);
        }
    }

    /// <summary>
    /// Draws a proportional scrollbar inside <paramref name="track"/>.
    /// </summary>
    static void DrawScrollbar(DebugOverlay o, Vector4 track, int total, int visible, int scroll, float scale)
    {
        o.Rect(track.X, track.Y, track.Z, track.W, TrackColour);
        float trackH = track.W - track.Y;
        float thumbH = MathF.Max(16 * scale, trackH * visible / total);
        float maxTravel = MathF.Max(0, trackH - thumbH);
        float frac = total > visible ? scroll / (float)(total - visible) : 0;
        float ty = track.Y + maxTravel * frac;
        o.Rect(track.X + scale, ty, track.Z - scale, ty + thumbH, ThumbColour);
    }

    /// <summary>
    /// Draws a small clickable button centred on <paramref name="label"/> and returns its rectangle.
    /// </summary>
    static Vector4 DrawButton(DebugOverlay o, float x, float y, float width, float height, string label, float scale, Vector2 pointer)
    {
        var rect = new Vector4(x, y, x + width, y + height);
        o.Rect(rect.X, rect.Y, rect.Z, rect.W, DebugMenu.Inside(rect, pointer) ? DebugMenu.ButtonHoverColour : DebugMenu.ButtonColour);
        float textW = label.Length * o.CharWidth * scale;
        float textX = x + (width - textW) * 0.5f;
        float textY = y + (height - o.LineHeight * scale) * 0.5f;
        o.TextScaled(label, textX, textY, DebugOverlay.TextColour, scale);
        return rect;
    }

    /// <summary>
    /// Draws a 1-unit border around <paramref name="rect"/>.
    /// </summary>
    static void DrawBorder(DebugOverlay o, Vector4 rect, Vector4 colour, float line)
    {
        o.Rect(rect.X, rect.Y, rect.Z, rect.Y + line, colour);
        o.Rect(rect.X, rect.W - line, rect.Z, rect.W, colour);
        o.Rect(rect.X, rect.Y, rect.X + line, rect.W, colour);
        o.Rect(rect.Z - line, rect.Y, rect.Z, rect.W, colour);
    }

    /// <summary>
    /// Clears cached popup rectangles while the dropdown is collapsed.
    /// </summary>
    void ClearDropdownGeometry()
    {
        _listRect = null;
        _trackRect = null;
        _listRows.Clear();
    }

    /// <summary>
    /// Decodes <paramref name="code"/> into a compact coordinate line for the panel.
    /// </summary>
    static string PoseSummary(string code) =>
        WorldCameraCode.Decode(code) is { } p
            ? $"target {p.Target.X:0}, {p.Target.Y:0}, {p.Target.Z:0}   yaw {p.Yaw * 180 / MathF.PI:0.#}  pitch {p.Pitch * 180 / MathF.PI:0.#}  dist {p.Distance:0}"
            : code;

    #endregion
}
