using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// A visual run of identical recipes; indices still address the individual simulation jobs.
/// </summary>
internal readonly record struct CraftQueueGroup(int Start, int Count)
{
    /// <summary>
    /// The last job in the run, cancelled first to preserve work at its front.
    /// </summary>
    public int Last => Start + Count - 1;
}

/// <summary>
/// Consecutive crafting orders shown as counted rows, with revision-checked group dragging and single-copy cancellation.
/// </summary>
internal sealed class OverviewCraftQueue
{
    #region State

    /// <summary>
    /// The pressed group, station, revision, recipe sequence and pointer; a completion invalidates the entire gesture.
    /// </summary>
    (CraftQueueGroup Group, string Site, long Revision, string[] Recipes, Vector2 Pointer)? _press;

    /// <summary>
    /// Whether the pointer has crossed the ordinary inventory drag threshold since the press.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// The underlying job whose description the pointer requests this frame.
    /// </summary>
    public int HoveredIndex { get; private set; } = -1;

    /// <summary>
    /// Ends a gesture when its window or station is no longer current.
    /// </summary>
    public void CancelDrag()
    {
        _press = null;
        _dragging = false;
        HoveredIndex = -1;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Partitions the queue by complete recipe key, retaining separated runs and weapon models as distinct rows.
    /// </summary>
    internal static List<CraftQueueGroup> Groups(CraftView? craft)
    {
        var groups = new List<CraftQueueGroup>();
        if (craft is null) return groups;

        for (int i = 0; i < craft.Queue.Count;)
        {
            int start = i++;
            while (i < craft.Queue.Count && craft.Queue[i].Key == craft.Queue[start].Key) i++;
            groups.Add(new(start, i - start));
        }

        return groups;
    }

    /// <summary>
    /// Draws the queue and repeat switch; the scrollbar measures grouped rows rather than underlying jobs.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, UiRect r, float s)
    {
        HoveredIndex = -1;
        if (canvas.Input.RightJustPressed || _press is { } press && (press.Site != site || press.Revision != craft?.QueueRevision))
            CancelDrag();

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Queue"), new(r.X, r.Y, r.Width, 18f * s), s);
        var well = new UiRect(r.X, r.Y + 23f * s, r.Width, MathF.Max(40f, r.Height - 55f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        var inner = new UiRect(well.X + 6f * s, well.Y + 6f * s, well.Width - 20f * s, well.Height - 12f * s);
        var groups = Groups(craft);
        float pitch = 34f * s;
        float contentHeight = groups.Count * pitch;
        ulong scrollId = KitMotion.Id(0x7450u);
        float scroll = canvas.Input.Scroll(scrollId, well, contentHeight, viewHeight: inner.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(inner);
        if (groups.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("Queue empty"), inner, 12f * s, canvas.Tokens.GreyedBright);
            CancelDrag();
        }
        else if (site is not null && craft is not null)
        {
            DrawRows(canvas, player, site, craft, groups, inner, scroll, pitch, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, well, contentHeight, inner.Height, insetRight: 3f, padY: 5f);
        DrawRepeat(canvas, player, site, craft?.Repeat == true, new(r.X, well.Y + well.Height + 6f * s, r.Width, 26f * s), s);
    }

    /// <summary>
    /// Lays out rows and resolves a drag onto the first or last job of the target run, according to movement direction.
    /// </summary>
    void DrawRows(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, List<CraftQueueGroup> groups,
        UiRect inner, float scroll, float pitch, float s)
    {
        CraftQueueGroup? target = null;
        for (int row = 0; row < groups.Count; row++)
        {
            var group = groups[row];
            var at = new UiRect(inner.X, inner.Y + row * pitch - scroll, inner.Width, pitch - 4f * s);
            if (at.Y + at.Height < inner.Y || at.Y > inner.Y + inner.Height) continue;

            DrawRow(canvas, player, site, craft, group, row > 0 ? groups[row - 1].Start : -1, at, inner, s);
            if (at.Intersect(inner).Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)) target = group;
        }

        if (_press is not { } press) return;
        if (Vector2.Distance(press.Pointer, canvas.Input.Pointer) >= PlayerInterface.DragThreshold) _dragging = true;
        if (canvas.Input.LeftDown) return;

        if (_dragging && target is { } drop && drop.Start != press.Group.Start)
        {
            int to = drop.Start < press.Group.Start ? drop.Start : drop.Last;
            Move(player, site, press.Group, to, press.Recipes, press.Revision);
        }

        _press = null;
        _dragging = false;
    }

    /// <summary>
    /// Draws one counted row: the first job's progress, a full-group move-up button, and cancellation of its last copy.
    /// </summary>
    void DrawRow(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, CraftQueueGroup group,
        int previousStart, UiRect at, UiRect clip, float s)
    {
        bool active = group.Start == 0;
        bool held = _press?.Group.Start == group.Start;
        var bg = active ? UiTokens.Rgba(40, 34, 28, 0.85f) : UiTokens.Rgba(24, 20, 18, 0.72f);
        var border = held ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(at, bg, 3f * s, border, 1f);
        var (_, name, progress, _) = craft.Queue[group.Start];
        if (progress > 0.005f)
            canvas.ProgressBar(KitMotion.Id(0x74C0u, group.Start), new(at.X + 3f * s, at.Y + at.Height - 5f * s,
                at.Width - 6f * s, 3f * s), progress);

        DrawLabel(canvas, at, name, group.Count, active, s);
        var body = new UiRect(at.X, at.Y, MathF.Max(0f, at.Width - 46f * s), at.Height).Intersect(clip);
        var (hovered, pressed, _, _, _) = body.Width > 0 && body.Height > 0
            ? canvas.Input.Interact(KitMotion.Id(0x7460u, group.Start), body, silent: true)
            : (false, false, false, false, false);
        if (hovered) HoveredIndex = group.Start;
        if (pressed && canvas.Input.LeftJustPressed && _press is null)
        {
            _press = (group, site, craft.QueueRevision, craft.Queue.Select(q => q.Key).ToArray(), canvas.Input.Pointer);
            _dragging = false;
            player.Production.CraftFocus = craft.Queue[group.Start].Key;
        }

        // Partly clipped rows can be inspected and dragged, but their action buttons must be fully inside the viewport.
        if (at.Y < clip.Y || at.Y + at.Height > clip.Y + clip.Height) return;

        var up = new UiRect(at.X + at.Width - 43f * s, at.Y + 5f * s, 18f * s, 19f * s);
        if (previousStart >= 0 && canvas.ForgedButton(KitMotion.Id(0x7470u, group.Start), up, "^", fontSize: 10f,
            uppercase: false, tooltip: Loc.Tr("Move up 1 position")))
        {
            CancelDrag();
            Move(player, site, group, previousStart, craft.Queue.Select(q => q.Key).ToArray(), craft.QueueRevision);
        }

        var cancel = new UiRect(at.X + at.Width - 22f * s, at.Y + 5f * s, 18f * s, 19f * s);
        if (canvas.ForgedButton(KitMotion.Id(0x7480u, group.Start), cancel, "x", danger: true, fontSize: 10f,
            uppercase: false, tooltip: Loc.Tr("Remove")))
        {
            CancelDrag();
            player.Say(new CancelCraft(site, group.Last) { Tick = player.Session.CommandTick, ExpectedRevision = craft.QueueRevision });
        }
    }

    /// <summary>
    /// Keeps the quantity visible in its own lane even when a long recipe name must be shortened.
    /// </summary>
    static void DrawLabel(KitCanvas canvas, UiRect at, string name, int count, bool active, float s)
    {
        float px = 12f * s;
        string quantity = count > 1 ? count.ToString(CultureInfo.InvariantCulture) : "";
        float quantityWidth = quantity.Length > 0 ? canvas.Renderer.MeasureText(quantity, px) + 20f * s : 0f;
        float end = at.X + at.Width - 49f * s;
        float y = at.Y + (at.Height - canvas.Renderer.LineHeight(px)) * 0.5f - 1f * s;
        string fitted = canvas.Renderer.FitText(name, MathF.Max(0, end - at.X - 7f * s - quantityWidth), px);
        canvas.Renderer.DrawText(fitted, at.X + 7f * s, y, px, active ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        if (count <= 1) return;

        // Draw the multiplication mark geometrically so quantity badges do not depend on the font's symbol coverage.
        float x = end - quantityWidth + 7f * s;
        float cy = y + canvas.Renderer.LineHeight(px) * 0.5f;
        float arm = 2.5f * s;
        canvas.Renderer.Line(new(x - arm, cy - arm), new(x + arm, cy + arm), 1.2f * s, canvas.Tokens.BrassLight);
        canvas.Renderer.Line(new(x - arm, cy + arm), new(x + arm, cy - arm), 1.2f * s, canvas.Tokens.BrassLight);
        canvas.Renderer.DrawText(quantity, x + 6f * s, y, px, canvas.Tokens.BrassLight);
    }

    /// <summary>
    /// Moves existing jobs as a block without combining their work, recipes or critical rolls.
    /// </summary>
    static void Move(PlayerInterface player, string site, CraftQueueGroup group, int to, string[] recipes, long revision) =>
        player.Say(new MoveCraft(site, group.Start, to, recipes)
        {
            Tick = player.Session.CommandTick,
            Count = group.Count,
            ExpectedRevision = revision,
        });

    /// <summary>
    /// The repeat switch keeps the simulation's existing per-order repeat behavior.
    /// </summary>
    static void DrawRepeat(KitCanvas canvas, PlayerInterface player, string? site, bool repeat, UiRect at, float s)
    {
        bool clicked = canvas.Input.Interact(KitMotion.Id(0x7490u), at, focusable: true).Clicked;
        var tick = new UiRect(at.X + 4f * s, at.Y + 4f * s, 18f * s, 18f * s);
        bool ticked = canvas.TickBox(KitMotion.Id(0x7491u), tick, repeat);
        if ((clicked || ticked) && site is not null)
            player.Say(new RepeatCrafts(site, !repeat) { Tick = player.Session.CommandTick });

        float px = 12.5f * s;
        canvas.Renderer.DrawText(Loc.Tr("Repeat Queue"), tick.X + tick.Width + 8f * s,
            at.Y + (at.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px, site is null ? canvas.Tokens.Greyed : canvas.Tokens.Main);
    }

    #endregion
}
