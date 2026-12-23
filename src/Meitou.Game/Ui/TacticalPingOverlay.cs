using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui;

/// <summary>
/// In-game tactical ping interaction, screen-space visual effects (pulsing rings, vertical beacons, off-screen chevrons), radial Alt+click-drag
/// menu, and notification SFX in both Meitou UI and Faithful UI modes (Vulkan and Metal).
/// </summary>
internal sealed class TacticalPingOverlay(PlayerInterface player)
{
    #region Constants & Fields

    /// <summary>
    /// Minimum drag distance (logical pixels) before the radial menu opens and selects a ping direction.
    /// </summary>
    const float DragDeadzone = 22f;

    /// <summary>
    /// Radial distance (logical pixels) from the anchor center to each directional ping option card.
    /// </summary>
    const float MenuRadius = 74f;

    /// <summary>
    /// Four directional ping slots ordered clockwise from top: Up = Rally, Right = Target, Down = Defend, Left = Need medic.
    /// </summary>
    static readonly (PingKind Kind, Vector2 Dir)[] RadialSlots =
    [
        (PingKind.Rally, new Vector2(0f, -1f)),
        (PingKind.Target, new Vector2(1f, 0f)),
        (PingKind.Defend, new Vector2(0f, 1f)),
        (PingKind.Medic, new Vector2(-1f, 0f)),
    ];

    /// <summary>
    /// Ping IDs whose arrival sound effect has already played.
    /// </summary>
    readonly HashSet<int> _announcedPings = [];

    /// <summary>
    /// Active drag state while the user holds Alt + Left mouse button.
    /// </summary>
    DragState? _drag;

    /// <summary>
    /// Mutable state of an in-progress Alt + click-drag ping gesture.
    /// </summary>
    sealed class DragState
    {
        /// <summary>
        /// Screen pixel position where Alt + Left-click went down.
        /// </summary>
        public Vector2 AnchorScreen { get; init; }

        /// <summary>
        /// World position targeted by the ping.
        /// </summary>
        public Vector3 AnchorWorld { get; init; }

        /// <summary>
        /// Current screen pointer position.
        /// </summary>
        public Vector2 CurrentScreen { get; set; }

        /// <summary>
        /// Whether the pointer moved far enough to show the radial menu.
        /// </summary>
        public bool MenuShown { get; set; }
    }

    /// <summary>
    /// True while an Alt + click-drag ping gesture is in progress.
    /// </summary>
    public bool Dragging => _drag is not null;

    /// <summary>
    /// Whether tactical pings are available in the current session (multiplayer only; hidden in singleplayer).
    /// </summary>
    public bool Available => player.WorldMap.IsMultiplayer(player.Session.CurrentSnapshot);

    #endregion

    #region Input

    /// <summary>
    /// Starts an Alt + click-drag ping gesture anchored at <paramref name="screenPos"/> / <paramref name="worldPos"/>.
    /// </summary>
    public void BeginDrag(Vector2 screenPos, Vector3 worldPos)
    {
        if (!Available) return;

        _drag = new DragState
        {
            AnchorScreen = screenPos,
            AnchorWorld = worldPos,
            CurrentScreen = screenPos,
        };
    }

    /// <summary>
    /// Updates the current pointer position during an Alt + click-drag ping gesture.
    /// </summary>
    public void Move(Vector2 screenPos)
    {
        if (_drag is null) return;

        _drag.CurrentScreen = screenPos;
        if (!_drag.MenuShown && Vector2.Distance(_drag.AnchorScreen, screenPos) >= 8f * MathF.Max(1f, player.UiScale))
            _drag.MenuShown = true;
    }

    /// <summary>
    /// Completes the Alt + click-drag gesture, sending <see cref="TacticalPingCommand"/> if released over a ping direction.
    /// </summary>
    public void Release(Vector2 screenPos)
    {
        if (_drag is not { } drag) return;

        _drag = null;
        if (!Available || SelectedKind(drag.AnchorScreen, screenPos, MathF.Max(1f, player.UiScale)) is not { } kind) return;

        player.Say(new TacticalPingCommand(kind, drag.AnchorWorld.X, drag.AnchorWorld.Y, drag.AnchorWorld.Z)
        {
            Tick = player.Session.CommandTick,
        });
    }

    /// <summary>
    /// Cancels any active ping drag without sending a ping.
    /// </summary>
    public void Cancel() => _drag = null;

    /// <summary>
    /// Returns the <see cref="PingKind"/> pointed to from <paramref name="anchor"/> to <paramref name="pointer"/>, or null inside the center
    /// cancel deadzone.
    /// </summary>
    static PingKind? SelectedKind(Vector2 anchor, Vector2 pointer, float scale)
    {
        var delta = pointer - anchor;
        if (delta.Length() < DragDeadzone * scale) return null;

        if (MathF.Abs(delta.X) > MathF.Abs(delta.Y))
            return delta.X > 0f ? PingKind.Target : PingKind.Medic;

        return delta.Y < 0f ? PingKind.Rally : PingKind.Defend;
    }

    #endregion

    #region Audio

    /// <summary>
    /// Plays a distinct Wwise notification sound effect once for every newly arrived active ping.
    /// </summary>
    public void UpdateAudio(WorldSnapshot snap)
    {
        var pings = snap.ActivePings;
        if (pings.Count == 0)
        {
            _announcedPings.Clear();
            return;
        }

        // Prune expired IDs so the set stays tiny.
        if (_announcedPings.Count > 32)
        {
            var live = new HashSet<int>();
            for (int i = 0; i < pings.Count; i++) live.Add(pings[i].Id);
            _announcedPings.IntersectWith(live);
        }

        for (int i = 0; i < pings.Count; i++)
        {
            var p = pings[i];
            if (p.ExpiresTick <= snap.Tick) continue;
            if (!_announcedPings.Add(p.Id)) continue;

            PlayPingSound(p.Kind);
        }
    }

    /// <summary>
    /// Posts the verified Wwise notification sound corresponding to <paramref name="kind"/>.
    /// </summary>
    void PlayPingSound(PingKind kind)
    {
        string value = kind switch
        {
            PingKind.Target => "Under_Attack",
            PingKind.Defend => "Building_Complete",
            PingKind.Medic => "Bounty_Fulfilled",
            _ => "Thing_Complete",
        };
        player.InterfaceSounds.Sound("Notifications", "Notifications", value);
    }

    #endregion

    #region Meitou UI Rendering

    /// <summary>
    /// Draws the in-world ping effects (beacons and off-screen edge pills) in Meitou UI style, under the interface's docks and windows.
    /// Returns true if anything was rendered this frame.
    /// </summary>
    public bool DrawMeitouWorld(KitCanvas canvas, float viewportW, float viewportH, float s)
    {
        if (player.TitleOpen || player.WorldMap.MapTabShown) return false;

        var snap = player.Session.CurrentSnapshot;
        bool drew = false;
        double nowSec = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var pings = snap.ActivePings;
        for (int i = 0; i < pings.Count; i++)
        {
            if (pings[i].ExpiresTick <= snap.Tick) continue;

            DrawMeitouWorldPing(canvas, snap, pings[i], nowSec, viewportW, viewportH, s);
            drew = true;
        }

        return drew;
    }

    /// <summary>
    /// Draws the Alt + click-drag radial ping menu in Meitou UI style, over the interface. Returns true if it was rendered this frame.
    /// </summary>
    public bool DrawMeitouMenu(KitCanvas canvas, float s)
    {
        if (!Available)
        {
            _drag = null;
            return false;
        }
        if (_drag is not { MenuShown: true } drag) return false;

        DrawMeitouRadialMenu(canvas, drag, s);
        return true;
    }

    /// <summary>
    /// Draws one in-world pulsing ring beacon + badge pill (or off-screen edge chevron) in Meitou UI style.
    /// </summary>
    void DrawMeitouWorldPing(KitCanvas canvas, WorldSnapshot snap, TacticalPingView ping, double nowSec, float viewportW, float viewportH, float s)
    {
        float fade = PingFade(snap.Tick, ping);
        var accent = WorldMap.PingColour(ping.Kind);
        var projected = player.Project(new Vector3(ping.X, ping.Y, ping.Z));
        float margin = 44f * s;

        bool onScreen = projected is { } pt
            && pt.X >= margin && pt.X <= viewportW - margin
            && pt.Y >= margin && pt.Y <= viewportH - margin;

        if (!onScreen)
        {
            DrawMeitouEdgeIndicator(canvas, ping, accent, fade, projected, viewportW, viewportH, margin, s);
            return;
        }

        var pos = projected!.Value;

        // Two staggered expanding ground pulse rings
        for (int r = 0; r < 2; r++)
        {
            float phase = (float)((nowSec * 1.15 + r * 0.5) % 1.0);
            float rad = (10f + phase * 38f) * s;
            float alpha = (1f - phase) * 0.85f * fade;
            var ringR = new UiRect(pos.X - rad, pos.Y - rad * 0.55f, rad * 2f, rad * 1.1f);
            canvas.Renderer.Rect(ringR, Vector4.Zero, rad * 0.55f, accent with { W = alpha }, 2.2f * s);
        }

        // Ground center dot + vertical beacon column
        float dot = 8f * s;
        canvas.Renderer.Rect(new UiRect(pos.X - dot * 0.5f, pos.Y - dot * 0.5f, dot, dot), accent with { W = fade }, dot * 0.5f);
        float beamH = 54f * s;
        canvas.Renderer.Line(pos, new Vector2(pos.X, pos.Y - beamH), 2.5f * s, accent with { W = 0.85f * fade });

        // Floating Meitou pill above the beacon
        string label = WorldMap.PingKindLabel(ping.Kind);
        string text = string.IsNullOrEmpty(ping.SenderName) ? label : label + " · " + ping.SenderName;
        float px = 11.5f * s;
        float padX = 9f * s, padY = 4f * s;
        float pillW = canvas.Renderer.MeasureText(text, px) + padX * 2f;
        float pillH = canvas.Renderer.LineHeight(px) + padY * 2f;
        var pillR = new UiRect(MathF.Round(pos.X - pillW * 0.5f), MathF.Round(pos.Y - beamH - pillH - 4f * s), MathF.Round(pillW),
            MathF.Round(pillH));

        canvas.Renderer.Rect(pillR, new Vector4(0.08f, 0.06f, 0.05f, 0.90f * fade), 4f * s, accent with { W = 0.85f * fade }, 1.25f);
        canvas.Renderer.DrawText(text, pillR.X + padX, pillR.Y + padY, px, canvas.Tokens.PaperLight with { W = fade });
    }

    /// <summary>
    /// Draws a compact screen-edge directional indicator when an active ping is off-screen.
    /// </summary>
    static void DrawMeitouEdgeIndicator(KitCanvas canvas, TacticalPingView ping, Vector4 accent, float fade, Vector2? projected, float viewportW,
        float viewportH, float margin, float s)
    {
        var center = new Vector2(viewportW * 0.5f, viewportH * 0.5f);
        var dir = projected is { } pt ? pt - center : new Vector2(0f, 1f);
        if (dir.LengthSquared() < 1e-4f) dir = new Vector2(0f, -1f);
        dir = Vector2.Normalize(dir);

        float rx = viewportW * 0.5f - margin;
        float ry = viewportH * 0.5f - margin;
        float tx = MathF.Abs(dir.X) > 1e-4f ? rx / MathF.Abs(dir.X) : float.MaxValue;
        float ty = MathF.Abs(dir.Y) > 1e-4f ? ry / MathF.Abs(dir.Y) : float.MaxValue;
        var edge = center + dir * MathF.Min(tx, ty);

        string label = WorldMap.PingKindLabel(ping.Kind);
        float px = 11f * s;
        float padX = 7f * s, padY = 3.5f * s;
        float pillW = canvas.Renderer.MeasureText(label, px) + padX * 2f;
        float pillH = canvas.Renderer.LineHeight(px) + padY * 2f;
        var pillR = new UiRect(MathF.Round(edge.X - pillW * 0.5f), MathF.Round(edge.Y - pillH * 0.5f), MathF.Round(pillW), MathF.Round(pillH));

        canvas.Renderer.Rect(pillR, new Vector4(0.08f, 0.06f, 0.05f, 0.88f * fade), 4f * s, accent with { W = 0.85f * fade }, 1.25f);
        canvas.Renderer.DrawText(label, pillR.X + padX, pillR.Y + padY, px, accent with { W = fade });
    }

    /// <summary>
    /// Draws the 4-way Alt + click-drag radial ping menu in Meitou UI style.
    /// </summary>
    static void DrawMeitouRadialMenu(KitCanvas canvas, DragState drag, float s)
    {
        var anchor = drag.AnchorScreen;
        var sel = SelectedKind(anchor, drag.CurrentScreen, s);

        // Soft center hub
        float hubR = DragDeadzone * s;
        var hubRect = new UiRect(anchor.X - hubR, anchor.Y - hubR, hubR * 2f, hubR * 2f);
        var hubRim = sel is null ? canvas.Tokens.BrassLight with { W = 0.78f } : canvas.Tokens.PlateRim with { W = 0.45f };
        canvas.Renderer.Rect(hubRect, UiTokens.Rgba(18, 14, 12, 0.90f), hubR, hubRim, 1.5f);
        canvas.DrawCenteredText(sel is null ? Loc.Tr("Cancel") : "·", hubRect, 10f * s,
            sel is null ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright);

        // Pointer direction guide line
        var guideEnd = drag.CurrentScreen;
        var delta = guideEnd - anchor;
        float maxLen = (MenuRadius - 12f) * s;
        if (delta.Length() > maxLen) guideEnd = anchor + Vector2.Normalize(delta) * maxLen;
        var lineCol = sel is { } sk ? WorldMap.PingColour(sk) with { W = 0.85f } : canvas.Tokens.BrassLight with { W = 0.45f };
        canvas.Renderer.Line(anchor, guideEnd, 2f * s, lineCol);

        // Four directional Meitou pill cards
        float pillW = 92f * s;
        float pillH = 28f * s;
        float dist = MenuRadius * s;
        for (int i = 0; i < RadialSlots.Length; i++)
        {
            var (kind, dir) = RadialSlots[i];
            var col = WorldMap.PingColour(kind);
            bool active = sel == kind;
            var center = anchor + dir * dist;
            var cardR = new UiRect(MathF.Round(center.X - pillW * 0.5f), MathF.Round(center.Y - pillH * 0.5f),
                MathF.Round(pillW), MathF.Round(pillH));

            var fill = active ? Vector4.Lerp(UiTokens.Rgba(52, 42, 32, 1f), col, 0.24f) with { W = 0.96f } : UiTokens.Rgba(24, 19, 17, 0.92f);
            var rim = active ? col with { W = 0.95f } : canvas.Tokens.PlateRim with { W = 0.45f };
            canvas.Renderer.Rect(cardR, fill, 4f * s, rim, active ? 1.8f : 1f);
            canvas.DrawCenteredText(WorldMap.PingKindLabel(kind), cardR, 11.5f * s,
                active ? canvas.Tokens.PaperLight : col);
        }
    }

    #endregion

    #region Faithful UI Rendering

    /// <summary>
    /// Queues the in-world ping effects on <paramref name="overlay"/> in Faithful UI style, before the interface so they draw under it
    /// (runs identically on Vulkan and Metal).
    /// </summary>
    public void DrawFaithfulWorld(DebugOverlay overlay, int width, int height)
    {
        if (player.TitleOpen || player.WorldMap.MapTabShown) return;

        var snap = player.Session.CurrentSnapshot;
        float s = MathF.Max(1f, player.UiScale);
        double nowSec = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var pings = snap.ActivePings;
        for (int i = 0; i < pings.Count; i++)
        {
            if (pings[i].ExpiresTick <= snap.Tick) continue;

            DrawFaithfulWorldPing(overlay, snap, pings[i], nowSec, width, height, s);
        }
    }

    /// <summary>
    /// Queues the Alt + click-drag radial ping menu on <paramref name="overlay"/> in Faithful UI style, after the interface so it draws over it.
    /// </summary>
    public void DrawFaithfulMenu(DebugOverlay overlay)
    {
        if (!Available)
        {
            _drag = null;
            return;
        }
        if (_drag is { MenuShown: true } drag) DrawFaithfulRadialMenu(overlay, drag, MathF.Max(1f, player.UiScale));
    }

    /// <summary>
    /// Draws one in-world pulsing beacon and label in Faithful Kenshi styling.
    /// </summary>
    void DrawFaithfulWorldPing(DebugOverlay overlay, WorldSnapshot snap, TacticalPingView ping, double nowSec, float width, float height, float s)
    {
        if (player.Project(new Vector3(ping.X, ping.Y, ping.Z)) is not { } pos) return;
        if (pos.X < 0f || pos.X > width || pos.Y < 0f || pos.Y > height) return;

        float fade = PingFade(snap.Tick, ping);
        var accent = WorldMap.PingColour(ping.Kind);

        // Two staggered pulsing polygonal rings on the ground
        for (int r = 0; r < 2; r++)
        {
            float phase = (float)((nowSec * 1.15 + r * 0.5) % 1.0);
            float rad = (10f + phase * 34f) * s;
            float alpha = (1f - phase) * 0.85f * fade;
            DrawRing(overlay, pos, rad, rad * 0.55f, 2f * s, accent with { W = alpha });
        }

        float beamH = 48f * s;
        overlay.Line(pos.X, pos.Y, pos.X, pos.Y - beamH, 2.2f * s, accent with { W = 0.85f * fade });

        string label = WorldMap.PingKindLabel(ping.Kind);
        string text = string.IsNullOrEmpty(ping.SenderName) ? label : label + " - " + ping.SenderName;
        float tw = overlay.MeasureText(text, 0.9f);
        float bx = pos.X - tw * 0.5f - 6f * s;
        float by = pos.Y - beamH - 22f * s;
        overlay.Rect(bx, by, bx + tw + 12f * s, by + 18f * s, new Vector4(0.11f, 0.09f, 0.08f, 0.88f * fade));
        overlay.Text(text, bx + 6f * s, by + 2f * s, new Vector4(0.85f, 0.81f, 0.72f, fade));
    }

    /// <summary>
    /// Draws the 4-way Alt + click-drag radial ping menu in Faithful Kenshi styling.
    /// </summary>
    static void DrawFaithfulRadialMenu(DebugOverlay overlay, DragState drag, float s)
    {
        var anchor = drag.AnchorScreen;
        var sel = SelectedKind(anchor, drag.CurrentScreen, s);
        DrawRing(overlay, anchor, DragDeadzone * s, DragDeadzone * s, 1.5f * s, new Vector4(0.81f, 0.77f, 0.68f, 0.75f));

        var guideEnd = drag.CurrentScreen;
        var delta = guideEnd - anchor;
        float maxLen = (MenuRadius - 10f) * s;
        if (delta.Length() > maxLen) guideEnd = anchor + Vector2.Normalize(delta) * maxLen;
        overlay.Line(anchor.X, anchor.Y, guideEnd.X, guideEnd.Y, 2f * s,
            sel is { } sk ? WorldMap.PingColour(sk) : new Vector4(0.81f, 0.77f, 0.68f, 0.65f));

        float pillW = 92f * s;
        float pillH = 26f * s;
        float dist = MenuRadius * s;
        for (int i = 0; i < RadialSlots.Length; i++)
        {
            var (kind, dir) = RadialSlots[i];
            var col = WorldMap.PingColour(kind);
            bool active = sel == kind;
            var c = anchor + dir * dist;
            float x0 = c.X - pillW * 0.5f;
            float y0 = c.Y - pillH * 0.5f;
            var bg = active ? new Vector4(0.24f, 0.19f, 0.14f, 0.95f) : new Vector4(0.11f, 0.09f, 0.08f, 0.90f);
            overlay.Rect(x0, y0, x0 + pillW, y0 + pillH, bg);
            DrawBoxOutline(overlay, x0, y0, x0 + pillW, y0 + pillH, active ? 2f : 1f, active ? col : new Vector4(0.60f, 0.55f, 0.45f, 0.65f));

            string lbl = WorldMap.PingKindLabel(kind);
            float tw = overlay.MeasureText(lbl);
            overlay.Text(lbl, c.X - tw * 0.5f, y0 + 5f * s, active ? new Vector4(0.95f, 0.92f, 0.85f, 1f) : col);
        }
    }

    /// <summary>
    /// Draws a 20-segment elliptical ring on <paramref name="overlay"/>.
    /// </summary>
    static void DrawRing(DebugOverlay overlay, Vector2 center, float rx, float ry, float thickness, Vector4 col)
    {
        const int segs = 20;
        for (int i = 0; i < segs; i++)
        {
            float a0 = i * (MathF.Tau / segs);
            float a1 = (i + 1) * (MathF.Tau / segs);
            overlay.Line(center.X + MathF.Cos(a0) * rx, center.Y + MathF.Sin(a0) * ry,
                center.X + MathF.Cos(a1) * rx, center.Y + MathF.Sin(a1) * ry, thickness, col);
        }
    }

    /// <summary>
    /// Draws a 4-line rectangular border on <paramref name="overlay"/>.
    /// </summary>
    static void DrawBoxOutline(DebugOverlay overlay, float x0, float y0, float x1, float y1, float thick, Vector4 col)
    {
        overlay.Line(x0, y0, x1, y0, thick, col);
        overlay.Line(x1, y0, x1, y1, thick, col);
        overlay.Line(x1, y1, x0, y1, thick, col);
        overlay.Line(x0, y1, x0, y0, thick, col);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Smooth alpha fade (1.0 until the last 20% of the ping's lifetime, then fading to 0.0).
    /// </summary>
    static float PingFade(long tick, TacticalPingView ping)
    {
        long span = Math.Max(1L, ping.ExpiresTick - ping.CreatedTick);
        float left = Math.Clamp((float)(ping.ExpiresTick - tick) / span, 0f, 1f);
        return left >= 0.2f ? 1f : left / 0.2f;
    }

    #endregion
}
