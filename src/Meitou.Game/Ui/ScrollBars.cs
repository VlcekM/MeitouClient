using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// The scrollbars of scrolled windows and HUD lists (<c>Kenshi_ScrollBarV</c>): offsets, tracks, thumbs, wheel and drag.
/// </summary>
sealed class ScrollBars(PlayerInterface player)
{
    /// <summary>
    /// The scroll offsets of the scrolled windows and HUD lists, pixels, by id.
    /// </summary>
    internal readonly Dictionary<string, float> InventoryScroll = new(StringComparer.Ordinal);

    /// <summary>
    /// Each scrolled view's rectangle and its greatest scroll, by id.
    /// </summary>
    internal readonly Dictionary<string, (UiRect View, float Maximum)> InventoryViews = new(StringComparer.Ordinal);

    /// <summary>
    /// A view's own step for its arrows and the wheel, pixels (a list of rows: one row), by id; three inventory cells for any other.
    /// </summary>
    internal readonly Dictionary<string, float> ViewSteps = new(StringComparer.Ordinal);

    /// <summary>
    /// Per scrolled window, where its scrollbar's thumb runs and how tall it is (for dragging it).
    /// </summary>
    internal readonly Dictionary<string, (UiRect Track, float Thumb)> InventoryTracks = new(StringComparer.Ordinal);

    /// <summary>
    /// A scrollbar thumb being dragged: its window and where on the thumb it was taken.
    /// </summary>
    internal (string Screen, float Grab)? ScrollDrag;

    /// <summary>
    /// The view each scrollbar with a prefix of its own scrolls, by the prefix (its parts' names and actions start with it): a window can hold more
    /// than one scrolled list, and each list's bar has its own.
    /// </summary>
    readonly Dictionary<string, string> _prefixViews = new(StringComparer.Ordinal);

    /// <summary>
    /// The prefix of the inventory windows' bars, one per screen: their view is the screen's.
    /// </summary>
    const string ScreenPrefix = "inventory-scroll";

    /// <summary>
    /// The width of a DatapanelGUI's vertical bar: 20 pixels at 1080 lines (<see cref="DatapanelView"/>).
    /// </summary>
    internal float DatapanelBarWidth => 20 * player.UiScale;

    /// <summary>
    /// A vertical scrollbar as the original's <c>Kenshi_ScrollBarV</c> template draws it in <paramref name="bar"/>: arrows at both ends, the track
    /// between them and a thumb <c>MinTrackSize</c> (10) or more tall, sized to the visible share of the canvas. The arrows scroll by steps, a click
    /// on the track beside the thumb by a page, the thumb drags.
    /// </summary>
    internal void AddScrollBar(string id, List<UiControl> controls, UiRect bar, float visible, float canvas, float scroll, float maximum,
        UiRect? clip, string prefix = ScreenPrefix)
    {
        float scale = player.UiScale;
        if (prefix != ScreenPrefix) _prefixViews[prefix] = id;

        void Part(string name, UiRect bounds, string skin, string action = "", bool pickable = false)
        {
            bool clickable = action.Length > 0 || pickable;
            controls.Add(new(name, clickable ? "Button" : "Widget", bounds, "", action, skin, true,
                new Dictionary<string, string>(), Vector4.Zero, Pickable: clickable, Clip: clip));
        }

        Part(prefix, bar, "Kenshi_TextBoxEmptySkin");
        Part(prefix + "-up", new(bar.X, bar.Y + 2 * scale, bar.Width, 12 * scale), "Kenshi_SmallArrowUpSkin", prefix + ":1");
        Part(prefix + "-down", new(bar.X, bar.Y + bar.Height - 14 * scale, bar.Width, 12 * scale), "Kenshi_SmallArrowDownSkin", prefix + ":-1");

        var track = new UiRect(bar.X, bar.Y + 14 * scale, bar.Width, Math.Max(0, bar.Height - 28 * scale));
        float thumb = Math.Clamp(track.Height * visible / Math.Max(1, canvas), Math.Min(10 * scale, track.Height), track.Height);
        float top = track.Y + (track.Height - thumb) * scroll / maximum;
        Part(prefix + "-page-up", new(track.X, track.Y, track.Width, top - track.Y), "", prefix + "-page:1");
        Part(prefix + "-page-down", new(track.X, top + thumb, track.Width, track.Y + track.Height - top - thumb), "", prefix + "-page:-1");
        Part(prefix + "-thumb", new(track.X, top, track.Width, thumb), "Kenshi_SmallBarSkin", pickable: true);
        InventoryTracks[id] = (track, thumb);
    }

    /// <summary>
    /// The scroll view of a DatapanelGUI made with its scroll flag (<c>FUN_14073ffe0</c>'s fourth argument; <c>FUN_1406fb740</c> makes its
    /// <c>Kenshi_ScrollViewEmpty</c>, its <c>VScroll</c> 20 pixels wide at 1080 lines at the right): the bar shows once the lines,
    /// <paramref name="canvas"/> pixels high together, pass the bottom of <paramref name="area"/> (<c>FUN_1406fd4e0</c>, <b>Verified</b>,
    /// decompile). Keeps view <paramref name="id"/> (for the wheel, and the arrows' <paramref name="step"/>), adds its bar,
    /// its parts named and acting by <paramref name="prefix"/>, and narrows <paramref name="area"/> by it; returns the offset the lines are scrolled
    /// by, 0 and no bar while they fit.
    /// </summary>
    internal float DatapanelView(string id, string prefix, List<UiControl> controls, ref UiRect area, float canvas, float step, UiRect? clip)
    {
        float maximum = canvas - area.Height;
        if (maximum < 0.01f)
        {
            ForgetView(id);
            return 0;
        }

        ViewSteps[id] = step;
        InventoryViews[id] = (area, maximum);
        float scroll = InventoryScroll[id] = Math.Clamp(InventoryScroll.GetValueOrDefault(id), 0, maximum);

        var bar = new UiRect(area.X + area.Width - DatapanelBarWidth, area.Y, DatapanelBarWidth, area.Height);
        AddScrollBar(id, controls, bar, area.Height, canvas, scroll, maximum, clip, prefix);

        area = area with { Width = MathF.Max(0, area.Width - DatapanelBarWidth) };
        return scroll;
    }

    /// <summary>
    /// Where the lines of a description DatapanelGUI made with its scroll flag, <paramref name="content"/> pixels high together, are laid out: the
    /// panel less its bar's width whether the bar shows or not (the flag's canvas, <c>FUN_1406fb740</c>), moved up by the panel's scroll; adds the
    /// bar once the lines pass the panel's bottom (<see cref="DatapanelView"/>, the arrows 16 pixels a step). The one way to scroll such a panel;
    /// never repeat its steps.
    /// </summary>
    internal UiRect DatapanelCanvas(List<UiControl> controls, string view, UiControl panel, float content)
    {
        var area = panel.Bounds;
        float scroll = DatapanelView(view, view, controls, ref area, content, 16 * player.UiScale, area.Intersect(panel.Clip ?? area));
        return panel.Bounds with { Y = panel.Bounds.Y - scroll, Width = Math.Max(0, panel.Bounds.Width - DatapanelBarWidth) };
    }

    /// <summary>
    /// Forgets view <paramref name="id"/>: its offset, area, track and step (its lines fit, or it shows none).
    /// </summary>
    internal void ForgetView(string id)
    {
        InventoryScroll.Remove(id);
        InventoryViews.Remove(id);
        InventoryTracks.Remove(id);
        ViewSteps.Remove(id);
    }

    /// <summary>
    /// The wheel over view <paramref name="id"/> while its bar shows: <paramref name="step"/> pixels a step (up shows earlier lines); false
    /// elsewhere, and always while its lines fit.
    /// </summary>
    internal bool ViewWheel(string id, Vector2 p, float steps, float step)
    {
        if (steps == 0 || !InventoryViews.TryGetValue(id, out var view) || !view.View.Contains(p.X, p.Y)) return false;

        InventoryScroll[id] = Math.Clamp(InventoryScroll.GetValueOrDefault(id) - steps * step, 0, view.Maximum);
        return true;
    }

    /// <summary>
    /// Takes the thumb of a window's scrollbar under the pointer (true: taken).
    /// </summary>
    internal bool ScrollThumbDown(string screen, UiControl picked, Vector2 p)
    {
        if (!picked.Name.EndsWith("-thumb", StringComparison.Ordinal)) return false;

        // A list's own bar scrolls its list, not the window's view.
        string id = _prefixViews.GetValueOrDefault(picked.Name[..^"-thumb".Length], screen);
        if (!InventoryTracks.ContainsKey(id)) return false;

        ScrollDrag = (id, p.Y - picked.Bounds.Y);
        return true;
    }

    /// <summary>
    /// An arrow (<c>prefix:direction</c>, a step) or track click (<c>prefix-page:direction</c>, a page) of a list's own bar (<see cref="AddScrollBar"/>
    /// with a prefix of its own) scrolls that list; false for any other action.
    /// </summary>
    internal bool ListScrollAction(string action)
    {
        if (ListOfAction(action, out bool page, out float direction) is not { } id) return false;

        if (page) ScrollInventoryPage(id, direction);
        else ScrollInventory(id, direction);
        return true;
    }

    /// <summary>
    /// Whether an action is a scrollbar part's (no click sound).
    /// </summary>
    internal bool IsScrollAction(string action) =>
        action.StartsWith(ScreenPrefix, StringComparison.Ordinal) || ListOfAction(action, out _, out _) is not null;

    /// <summary>
    /// The view a list's own bar part scrolls by its action, whether the part is the track (a page) and the direction; null for another action.
    /// </summary>
    string? ListOfAction(string action, out bool page, out float direction)
    {
        page = false;
        int colon = action.LastIndexOf(':');
        if (colon < 0 || !float.TryParse(action.AsSpan(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out direction))
        {
            direction = 0;
            return null;
        }

        string head = action[..colon];
        page = head.EndsWith("-page", StringComparison.Ordinal);
        return _prefixViews.GetValueOrDefault(page ? head[..^"-page".Length] : head);
    }

    /// <summary>
    /// Moves the dragged thumb's canvas so the thumb follows the pointer.
    /// </summary>
    internal bool ScrollThumbMove(Vector2 p)
    {
        if (ScrollDrag is not { } drag) return false;
        if (!InventoryTracks.TryGetValue(drag.Screen, out var t) || !InventoryViews.TryGetValue(drag.Screen, out var view)
            || t.Track.Height <= t.Thumb)
            return true;

        float share = Math.Clamp((p.Y - drag.Grab - t.Track.Y) / (t.Track.Height - t.Thumb), 0, 1);
        InventoryScroll[drag.Screen] = share * view.Maximum;
        return true;
    }

    /// <summary>
    /// The wheel over a scrolled window's view scrolls it; false elsewhere.
    /// </summary>
    internal bool InventoryWheel(Vector2 p, float steps)
    {
        if (player.FaithfulScreens.HitTest(p) is not { } hit || !InventoryViews.TryGetValue(hit.Screen, out var view)
            || !view.View.Contains(p.X, p.Y))
            return false;

        ScrollInventory(hit.Screen, steps);
        return true;
    }

    /// <summary>
    /// Scrolls view <paramref name="id"/> by its step (<see cref="ViewSteps"/>, else three cells) a wheel step, within its range.
    /// </summary>
    internal void ScrollInventory(string id, float steps)
    {
        if (InventoryViews.TryGetValue(id, out var view))
        {
            float step = ViewSteps.TryGetValue(id, out float own) ? own : player.InventoryCellHeight * 3;
            InventoryScroll[id] = Math.Clamp(InventoryScroll.GetValueOrDefault(id) - steps * step, 0, view.Maximum);
        }
    }

    /// <summary>
    /// A click on the scrollbar track beside the thumb: a page (the visible height) up (1) or down (-1).
    /// </summary>
    internal void ScrollInventoryPage(string id, float direction)
    {
        if (InventoryViews.TryGetValue(id, out var view))
            InventoryScroll[id] = Math.Clamp(InventoryScroll.GetValueOrDefault(id) - direction * view.View.Height, 0, view.Maximum);
    }

    /// <summary>
    /// The list a HUD scrollbar part scrolls, by the part's name (AddScrollBar's prefix), or null.
    /// </summary>
    internal static string? HudScrollKey(string name)
    {
        if (name.StartsWith("hud-jobs", StringComparison.Ordinal)) return "JobsPanel";
        if (name.StartsWith("hud-squad", StringComparison.Ordinal)) return "SquadPanel";
        if (name.StartsWith(StatsTextScroll.Prefix, StringComparison.Ordinal)) return StatsTextScroll.Panel;

        return null;
    }

    /// <summary>
    /// A HUD scrollbar's arrow (<c>prefix:direction</c>, the list's step in <see cref="ViewSteps"/>, else a job row) or track
    /// (<c>prefix-page:direction</c>, a page).
    /// </summary>
    internal void HudScrollAction(string key, string action)
    {
        int colon = action.LastIndexOf(':');
        if (colon < 0 || !float.TryParse(action.AsSpan(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float direction))
            return;
        if (!InventoryViews.TryGetValue(key, out var view)) return;

        float step = ViewSteps.TryGetValue(key, out float own) ? own : 24 * player.UiScale;
        float delta = action[..colon].EndsWith("-page", StringComparison.Ordinal) ? view.View.Height : step;
        InventoryScroll[key] = Math.Clamp(InventoryScroll.GetValueOrDefault(key) - direction * delta, 0, view.Maximum);
        if (key == "SquadPanel") player.PortraitBar.SquadBarScroll = InventoryScroll[key];
    }
}