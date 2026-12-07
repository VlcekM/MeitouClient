using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Interactive In-Game HUD Edit Mode overlay.
/// Renders brass snap guides (16px margins, screen center, flush horizon alignment), draggable dock frames for every built-in and mod-registered dock,
/// per-dock Show/Hide and Scale (<c>75%..150%</c>) controls, and a top floating action bar (<c>Snap</c>, <c>Preset</c>, <c>Reset all</c>, <c>Cancel</c>, <c>Save</c>).
/// </summary>
internal sealed class HudEditOverlay
{
    #region Types & Fields

    /// <summary>
    /// Live dock entry registered for editing during the current frame.
    /// </summary>
    public readonly record struct EditableDock(string Id, string Label, UiRect Bounds, HudDockPlacement Placement);

    /// <summary>
    /// Built-in preset names cycled by the Preset button.
    /// </summary>
    static readonly string[] Presets = ["Default", "Compact", "Ultrawide Centered"];

    /// <summary>
    /// Whether HUD Edit Mode is currently open.
    /// </summary>
    public bool Active { get; private set; }

    /// <summary>
    /// Whether magnetic snapping to margins/center/horizon is enabled.
    /// </summary>
    public bool SnapEnabled { get; set; } = true;

    /// <summary>
    /// Snapshot of the layout before editing started (restored on Cancel).
    /// </summary>
    HudLayoutConfig? _backup;

    /// <summary>
    /// Dock currently being dragged (null if none).
    /// </summary>
    string? _draggingDockId;

    /// <summary>
    /// Pointer position and dock offset at drag start.
    /// </summary>
    Vector2 _dragStartMouse;

    /// <summary>
    /// Initial dock offset at drag start.
    /// </summary>
    Vector2 _dragStartOffset;

    /// <summary>
    /// Currently selected dock ID in edit mode.
    /// </summary>
    string? _selectedDockId;

    /// <summary>
    /// Callback invoked when the user clicks Save.
    /// </summary>
    Action? _onSave;

    /// <summary>
    /// Callback invoked when the user clicks Cancel or presses Escape.
    /// </summary>
    Action? _onCancel;

    #endregion

    #region Lifecycle

    /// <summary>
    /// Enters HUD Edit Mode, backing up <paramref name="layout"/> for cancellation.
    /// </summary>
    public void Open(HudLayoutConfig layout, Action onSave, Action onCancel)
    {
        _backup = layout.Clone();
        _onSave = onSave;
        _onCancel = onCancel;
        _draggingDockId = null;
        _selectedDockId = HudLayoutConfig.LeftInspectorId;
        Active = true;
    }

    /// <summary>
    /// Closes HUD Edit Mode without saving, restoring the backup into <paramref name="layout"/>.
    /// </summary>
    public void Cancel(HudLayoutConfig layout)
    {
        if (!Active) return;
        if (_backup is not null)
        {
            layout.Preset = _backup.Preset;
            layout.Docks.Clear();
            foreach (var (k, v) in _backup.Docks) layout.Docks[k] = v.Clone();
        }

        Active = false;
        _draggingDockId = null;
        _onCancel?.Invoke();
    }

    /// <summary>
    /// Commits changes and exits HUD Edit Mode.
    /// </summary>
    public void Save()
    {
        if (!Active) return;
        Active = false;
        _draggingDockId = null;
        _backup = null;
        _onSave?.Invoke();
    }

    #endregion

    #region Drawing & Interaction

    /// <summary>
    /// Draws the interactive HUD Edit Mode overlay, guides, dock frames, and top control bar.
    /// </summary>
    public void Draw(KitCanvas canvas, HudLayoutConfig layout, IReadOnlyList<EditableDock> docks,
        float viewportW, float viewportH, float baseScale)
    {
        if (!Active) return;

        float prevScale = canvas.Scale;
        canvas.Scale = baseScale;

        // Subtle dim wash over the world
        canvas.Renderer.Rect(new UiRect(0, 0, viewportW, viewportH), UiTokens.Rgba(6, 5, 4, 0.36f));

        // Brass snap guides (16px margins, screen center, flush bottom horizon)
        if (SnapEnabled) DrawSnapGuides(canvas, docks, viewportW, viewportH, baseScale);

        // Per-dock frames, drag handles, visibility and scale controls
        for (int i = 0; i < docks.Count; i++)
            DrawDockHandle(canvas, docks[i], viewportW, viewportH, baseScale, i);

        // Top floating control bar
        DrawControlBar(canvas, layout, viewportW, baseScale);

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws 16px margin guides, vertical center guide, and flush horizon guide between left/right docks.
    /// </summary>
    static void DrawSnapGuides(KitCanvas canvas, IReadOnlyList<EditableDock> docks, float viewportW, float viewportH, float s)
    {
        var guideCol = canvas.Tokens.BrassLight with { W = 0.28f };
        float m = 16f * s;
        canvas.Renderer.Rect(new UiRect(m, 0, 1f, viewportH), guideCol);
        canvas.Renderer.Rect(new UiRect(viewportW - m, 0, 1f, viewportH), guideCol);
        canvas.Renderer.Rect(new UiRect(0, m, viewportW, 1f), guideCol);
        canvas.Renderer.Rect(new UiRect(0, viewportH - m, viewportW, 1f), guideCol);
        canvas.Renderer.Rect(new UiRect(viewportW * 0.5f, 0, 1f, viewportH), canvas.Tokens.BrassLight with { W = 0.20f });

        // Flush horizon guide aligned to left inspector top
        for (int i = 0; i < docks.Count; i++)
        {
            if (docks[i].Id == HudLayoutConfig.LeftInspectorId && docks[i].Bounds.Height > 0)
            {
                canvas.Renderer.Rect(new UiRect(0, docks[i].Bounds.Y, viewportW, 1f), canvas.Tokens.BrassLight with { W = 0.24f });
                break;
            }
        }
    }

    /// <summary>
    /// Draws a draggable bounding frame and mini toolbar (Show/Hide, Scale -/+) for one dock.
    /// </summary>
    void DrawDockHandle(KitCanvas canvas, EditableDock dock, float viewportW, float viewportH, float baseScale, int idx)
    {
        var r = dock.Bounds.Width > 0 && dock.Bounds.Height > 0
            ? dock.Bounds
            : dock.Placement.ResolveRect(viewportW, viewportH, 200f, 60f, baseScale);

        canvas.Input.RegisterHitArea(r);
        bool selected = _selectedDockId == dock.Id;
        var rim = selected ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight with { W = 0.72f };
        var fill = dock.Placement.Visible ? UiTokens.Rgba(24, 19, 15, 0.22f) : UiTokens.Rgba(60, 18, 14, 0.32f);
        canvas.Renderer.Rect(r, fill, 6f * baseScale, rim, selected ? 2f * baseScale : 1.5f * baseScale);

        ulong dragId = KitMotion.Id(0x610u, idx);
        var (_, pressed, _, _, _) = canvas.Input.Interact(dragId, r);
        if (pressed && _draggingDockId is null)
        {
            _draggingDockId = dock.Id;
            _selectedDockId = dock.Id;
            _dragStartMouse = canvas.Input.Pointer;
            _dragStartOffset = new Vector2(dock.Placement.OffsetX, dock.Placement.OffsetY);
        }

        if (_draggingDockId == dock.Id)
        {
            if (canvas.Input.LeftDown)
            {
                var delta = (canvas.Input.Pointer - _dragStartMouse) / MathF.Max(baseScale, 0.1f);
                float nx = _dragStartOffset.X + delta.X;
                float ny = _dragStartOffset.Y + delta.Y;
                if (SnapEnabled)
                {
                    if (MathF.Abs(nx - 16f) < 10f) nx = 16f;
                    if (MathF.Abs(nx + 16f) < 10f) nx = -16f;
                    if (MathF.Abs(nx) < 10f) nx = 0f;
                    if (MathF.Abs(ny - 16f) < 10f) ny = 16f;
                    if (MathF.Abs(ny + 16f) < 10f) ny = -16f;
                }

                dock.Placement.OffsetX = MathF.Round(nx);
                dock.Placement.OffsetY = MathF.Round(ny);
                dock.Placement.Normalize();
            }
            else
            {
                _draggingDockId = null;
            }
        }

        // Dock header pill with label, visibility toggle, and scale stepper
        float pillH = 24f * baseScale;
        float pillW = MathF.Max(188f * baseScale, MathF.Min(r.Width, 240f * baseScale));
        var pillR = new UiRect(r.X, MathF.Max(56f * baseScale, r.Y - pillH - 4f * baseScale), pillW, pillH);
        canvas.Input.RegisterHitArea(pillR);
        canvas.Plate(pillR, 4f, dropShadow: true);

        float x = pillR.X + 7f * baseScale;
        float fontPx = 10.5f * baseScale;
        string lbl = canvas.Renderer.FitText(dock.Label, pillW - 110f * baseScale, fontPx);
        canvas.Renderer.DrawText(lbl, x, pillR.Y + (pillH - canvas.Renderer.LineHeight(fontPx)) * 0.5f, fontPx, canvas.Tokens.PaperLight);

        float btnH = 18f * baseScale;
        float by = pillR.Y + (pillH - btnH) * 0.5f;
        float rx = pillR.X + pillR.Width - 5f * baseScale;

        // Scale +
        var plusR = new UiRect(rx - 18f * baseScale, by, 18f * baseScale, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x620u, idx, 1), plusR, "+", fontSize: 10f, uppercase: false))
        {
            dock.Placement.Scale = Math.Clamp(MathF.Round((dock.Placement.Scale + 0.05f) * 20f) / 20f, 0.75f, 1.50f);
        }
        rx -= 20f * baseScale;

        // Scale readout
        string pct = string.Format(CultureInfo.InvariantCulture, "{0}%", (int)MathF.Round(dock.Placement.Scale * 100f));
        var pctR = new UiRect(rx - 32f * baseScale, by, 32f * baseScale, btnH);
        canvas.DrawCenteredText(pct, pctR, 10f * baseScale, canvas.Tokens.BrassLight);
        rx -= 34f * baseScale;

        // Scale -
        var minusR = new UiRect(rx - 18f * baseScale, by, 18f * baseScale, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x620u, idx, 2), minusR, "-", fontSize: 10f, uppercase: false))
        {
            dock.Placement.Scale = Math.Clamp(MathF.Round((dock.Placement.Scale - 0.05f) * 20f) / 20f, 0.75f, 1.50f);
        }
        rx -= 22f * baseScale;

        // Show / Hide toggle
        var visR = new UiRect(rx - 34f * baseScale, by, 34f * baseScale, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x620u, idx, 3), visR, dock.Placement.Visible ? Loc.Tr("On") : Loc.Tr("Off"),
            selected: dock.Placement.Visible, fontSize: 9.5f))
        {
            dock.Placement.Visible = !dock.Placement.Visible;
        }
    }

    /// <summary>
    /// Draws the top floating HUD Edit Mode control bar (<c>Snap</c>, <c>Preset</c>, <c>Reset all</c>, <c>Cancel</c>, paper <c>Save</c>).
    /// </summary>
    void DrawControlBar(KitCanvas canvas, HudLayoutConfig layout, float viewportW, float s)
    {
        float barW = 520f * s;
        float barH = 40f * s;
        var barR = new UiRect((viewportW - barW) * 0.5f, 14f * s, barW, barH);
        canvas.Input.RegisterHitArea(barR);
        canvas.Plate(barR);

        float pad = 8f * s, gap = 6f * s;
        float btnH = barH - pad * 2f;
        float x = barR.X + pad;
        float y = barR.Y + pad;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 0), new UiRect(x, y, 76f * s, btnH),
            SnapEnabled ? Loc.Tr("Snap: On") : Loc.Tr("Snap: Off"), selected: SnapEnabled, fontSize: 10.5f))
        {
            SnapEnabled = !SnapEnabled;
        }
        x += 76f * s + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 1), new UiRect(x, y, 134f * s, btnH), layout.Preset, fontSize: 10.5f))
        {
            int cur = Array.FindIndex(Presets, p => p.Equals(layout.Preset, StringComparison.OrdinalIgnoreCase));
            string next = Presets[(cur + 1) % Presets.Length];
            layout.ApplyBuiltInPreset(next);
        }
        x += 134f * s + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 2), new UiRect(x, y, 88f * s, btnH), Loc.Tr("Reset all"), danger: true, fontSize: 10.5f))
            layout.ApplyBuiltInPreset("Default");
        x += 88f * s + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x640u, 3), new UiRect(x, y, 82f * s, btnH), Loc.Tr("Cancel"), fontSize: 10.5f))
            Cancel(layout);
        x += 82f * s + gap;

        float saveW = MathF.Max(78f * s, barR.X + barR.Width - pad - x);
        if (canvas.PaperButton(KitMotion.Id(0x640u, 4), new UiRect(x, y, saveW, btnH), Loc.Tr("Save"), fontSize: 11f))
            Save();
    }

    #endregion
}
