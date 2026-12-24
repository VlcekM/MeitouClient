using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// Character-specific holiday switches attached to an inventory caption, including pinned inventories.
/// </summary>
sealed class ChristmasWardrobe
{
    /// <summary>
    /// Only one inventory owns the open flyout.
    /// </summary>
    CharacterId? _open;

    /// <summary>
    /// Parts in display order.
    /// </summary>
    static readonly int[] Parts = [ChristmasState.Belly, ChristmasState.Hats, ChristmasState.Beards, ChristmasState.Jacket, ChristmasState.Trousers];

    /// <summary>
    /// Button beside the pin and side panel anchored to the window.
    /// </summary>
    readonly record struct Layout(CharacterId Id, UiRect Button, UiRect Panel, float Scale);

    /// <summary>
    /// Fit beside the inventory, using the left when the window is against the right edge.
    /// </summary>
    static Layout? Arrange(PlayerInterface ui, string screen, UiRect window, IReadOnlyList<UiControl> controls, float scale)
    {
        if (InventoryWindows.ScreenKind(screen) != "inventory" || (ui.Session.ChristmasParts & ChristmasState.Wardrobe) == 0) return null;
        if (ui.InventoryWindows.WindowCharacter(screen) is not { IsPlayer: true, Animal: false } c) return null;
        if (c.Faction != ui.Session.CurrentSnapshot.Viewer.Faction) return null;

        var pin = controls.FirstOrDefault(b => b.Action.StartsWith("mygui:pin", StringComparison.Ordinal));
        if (pin is null) return null;

        var r = pin.Bounds;
        float width = Math.Min(128 * scale, (r.X - window.X) * .54f);
        var button = new UiRect(r.X - width - 5 * scale, r.Y, width, r.Height);
        float x = window.X + window.Width + 5 * scale;
        if (x + 184 * scale > ui.Width) x = Math.Max(0, window.X - 189 * scale);
        int count = BitOperations.PopCount((uint)(ui.Session.ChristmasParts & ChristmasState.Wardrobe));
        float height = (51 + count * 31) * scale;
        var panel = new UiRect(x, Math.Clamp(window.Y, 0, Math.Max(0, ui.Height - height)), 184 * scale, height);

        return new Layout(c.Id, button, panel, scale);
    }

    /// <summary>
    /// Send only the changed preference to the player's seat.
    /// </summary>
    static void Toggle(PlayerInterface ui, CharacterId id, int part)
    {
        var session = ui.Session;
        bool on = session.CurrentSnapshot.Rules.Christmas.Wears(id, part);
        session.Enqueue(new ChristmasCostume(!on) { Character = id, Part = part, Tick = session.CommandTick });
    }

    /// <summary>
    /// Extras controls which per-character options are available in both inventory styles.
    /// </summary>
    static IEnumerable<int> VisibleRows(PlayerInterface ui)
    {
        int enabled = ui.Session.ChristmasParts;
        for (int i = 0; i < Parts.Length; i++)
            if ((enabled & Parts[i]) != 0) yield return i;
    }

    /// <summary>
    /// Checkbox captions.
    /// </summary>
    static string Label(int index) => Parts[index] switch
    {
        ChristmasState.Belly => Loc.Tr("Belly"),
        ChristmasState.Hats => Loc.Tr("Hat"),
        ChristmasState.Beards => Loc.Tr("Beard"),
        ChristmasState.Jacket => Loc.Tr("Santa gi"),
        ChristmasState.Trousers => Loc.Tr("Santa trousers"),
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    /// <summary>
    /// Toggle the current window's panel.
    /// </summary>
    void Open(CharacterId id) => _open = _open == id ? null : id;

    /// <summary>
    /// Reserve caption space and give the button priority over a title-bar drag.
    /// </summary>
    internal float DrawNative(PlayerInterface ui, KitCanvas canvas, string screen, UiRect window, IReadOnlyList<UiControl> controls)
    {
        float s = canvas.Scale;
        if (Arrange(ui, screen, window, controls, s) is not { } layout) return float.MaxValue;

        var r = layout.Button;
        canvas.Input.RegisterOverlayHitArea(r);
        string label = canvas.Renderer.FitText(Loc.Tr("Christmas"), r.Width - 26 * s, 11 * s, .4f * s, uppercase: true);
        if (canvas.ForgedButton(KitMotion.Id(0xC260u, screen), r, "", selected: _open == layout.Id)) Open(layout.Id);

        var text = new UiRect(r.X + 19 * s, r.Y, r.Width - 22 * s, r.Height);
        canvas.DrawCenteredText(label, text, 11 * s, canvas.Tokens.PaperLight, .4f * s, uppercase: true);
        Tree(canvas, r, s);
        if (_open == layout.Id) Panel(ui, canvas, screen, layout);

        return r.X - 5 * s;
    }

    /// <summary>
    /// Draw a small evergreen without relying on emoji font coverage.
    /// </summary>
    static void Tree(KitCanvas canvas, UiRect r, float scale)
    {
        float s = Math.Min(scale, r.Height / 19);
        float x = r.X + 12 * scale;
        float y = r.Y + r.Height / 2;
        canvas.Renderer.Rect(new UiRect(x - s, y + 4 * s, 2 * s, 4 * s), canvas.Tokens.BrassLight);
        for (int i = 0; i < 3; i++)
        {
            float w = (4 + i) * s;
            float top = y + (i * 3 - 8) * s;
            canvas.Renderer.Triangle(new(x, top), new(x - w, top + 7 * s), new(x + w, top + 7 * s), new(.38f, .72f, .43f, 1));
        }
    }

    /// <summary>
    /// Native panel and inventory tick boxes.
    /// </summary>
    static void Panel(PlayerInterface ui, KitCanvas canvas, string screen, Layout layout)
    {
        var r = layout.Panel;
        float s = layout.Scale;
        canvas.Input.RegisterOverlayHitArea(r);
        canvas.Plate(r);
        canvas.DrawCenteredText(Loc.Tr("Christmas"), r with { Height = 36 * s }, 13 * s, canvas.Tokens.BrassLight, .5f * s, uppercase: true);
        canvas.Rule(r.X + 12 * s, r.Y + 36 * s, r.Width - 24 * s);

        int row = 0;
        foreach (int i in VisibleRows(ui))
        {
            float y = r.Y + (46 + row++ * 31) * s;
            bool on = ui.Session.CurrentSnapshot.Rules.Christmas.Wears(layout.Id, Parts[i]);
            var box = new UiRect(r.X + 16 * s, y, 20 * s, 20 * s);
            var label = new UiRect(r.X + 43 * s, y, r.Width - 52 * s, 20 * s);
            var (_, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0xC270u + (uint)i, screen), label);
            canvas.Renderer.DrawText(Label(i), label.X, y, 14 * s, canvas.Tokens.Main);
            if (canvas.TickBox(KitMotion.Id(0xC261u + (uint)i, screen), box, on) || clicked) Toggle(ui, layout.Id, Parts[i]);
        }
    }

    /// <summary>
    /// The original UI uses the same caption and flyout geometry.
    /// </summary>
    static IEnumerable<Layout> Windows(PlayerInterface ui)
    {
        foreach (var frame in ui.FaithfulScreens.LastFrame)
        {
            if (frame.Controls.FirstOrDefault(c => c.Type == "Window") is not { } window) continue;
            if (Arrange(ui, frame.Id, window.Bounds, frame.Controls, 1) is { } layout) yield return layout;
        }
    }

    /// <summary>
    /// Consume Faithful presses before the underlying inventory starts dragging.
    /// </summary>
    internal bool Press(PlayerInterface ui, Vector2 p, bool left)
    {
        if (ui.NativeMeitouHud || !ui.UiVisible || ui.ModalOpen) return false;

        foreach (var layout in Windows(ui).Reverse())
        {
            if (layout.Button.Contains(p.X, p.Y))
            {
                if (left) Open(layout.Id);
                return true;
            }

            if (_open != layout.Id || !layout.Panel.Contains(p.X, p.Y)) continue;

            int row = (int)MathF.Floor((p.Y - layout.Panel.Y - 40) / 31);
            int index = row < 0 ? -1 : VisibleRows(ui).Skip(row).FirstOrDefault(-1);
            if (left && index >= 0) Toggle(ui, layout.Id, Parts[index]);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The Faithful HUD has no kit canvas. Its caption uses the same evergreen silhouette.
    /// </summary>
    internal void DrawFaithful(PlayerInterface ui, DebugOverlay o)
    {
        if (ui.NativeMeitouHud || !ui.UiVisible || ui.ModalOpen) return;

        foreach (var layout in Windows(ui))
        {
            var button = layout.Button;
            var fill = new Vector4(.13f, .11f, .09f, 1);
            o.Rect(button.X, button.Y, button.X + button.Width, button.Y + button.Height, fill);
            o.Text(Loc.Tr("Christmas"), button.X + 22, button.Y + (button.Height - o.LineHeight) / 2, Vector4.One);
            for (int i = 0; i < 7; i++)
            {
                float y = button.Y + button.Height / 2 - 7 + i * 2;
                o.Rect(button.X + 11 - i, y, button.X + 13 + i, y + 2, new(.38f, .72f, .43f, 1));
            }

            if (_open != layout.Id) continue;

            var r = layout.Panel;
            o.Rect(r.X, r.Y, r.X + r.Width, r.Y + r.Height, fill);
            o.Text(Loc.Tr("Christmas"), r.X + 14, r.Y + 10, Vector4.One);
            int row = 0;
            foreach (int i in VisibleRows(ui))
            {
                bool on = ui.Session.CurrentSnapshot.Rules.Christmas.Wears(layout.Id, Parts[i]);
                float y = r.Y + 46 + row++ * 31;
                o.Text(on ? "[x]" : "[ ]", r.X + 14, y, Vector4.One);
                o.Text(Label(i), r.X + 54, y, Vector4.One);
            }
        }
    }
}
