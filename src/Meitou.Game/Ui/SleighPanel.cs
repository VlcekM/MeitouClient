using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Ui.Kit;
using Meitou.Game.Rendering.Overlays;
using Meitou.Simulation;

namespace Meitou.Game.Ui;

/// <summary>
/// Compact flight instruments for the admin controlling the active sleigh.
/// </summary>
sealed class SleighPanel
{
    /// <summary>
    /// Width of the panel and origin of the speed track relative to its left edge.
    /// </summary>
    const int Width = 872, Track = 16, Length = 500;

    /// <summary>
    /// Trim shared by the speed indicator and selected height.
    /// </summary>
    static readonly Vector4 Brass = new(.83f, .66f, .39f, 1);

    /// <summary>
    /// Pending slider value during a drag, before the simulation acknowledges it.
    /// </summary>
    int? _drag;

    /// <summary>
    /// A drag stays on the track where the press began.
    /// </summary>
    bool _height;

    /// <summary>
    /// Bench and hull footprint relative to the runners.
    /// </summary>
    static readonly Vector2[] Hull = [new(-6.5f, -22), new(6.5f, -22), new(6.5f, 4), new(-6.5f, 4)];

    /// <summary>
    /// Right-clicking the sleigh offers the selected characters their available actions.
    /// </summary>
    internal static bool Menu(PlayerInterface ui, Vector2 pixel)
    {
        var session = ui.Session;
        if (!session.MayCheat || (session.ChristmasParts & ChristmasState.Sleigh) == 0) return false;

        var state = session.CurrentSnapshot.Rules.Christmas;
        if (!Hits(ui, state, pixel)) return false;

        List<(string, Action)> rows = [];
        if (state.HasPassengerSpace() && ui.Selected().FirstOrDefault(c => !c.Carrying.IsNone) is { } carrier)
        {
            var from = carrier.Id;
            var body = carrier.Carrying;
            rows.Add((Loc.Tr("Load passenger"), () => Transfer(ui, from, body)));
        }

        if (state.CanEmbark() && ui.Selected().Any(c => CanBoard(state, c)))
            rows.Add((Loc.Tr("Embark"), () => ChangeSeats(ui, true)));
        if (ui.SelectedIds().Any(state.Aboard)) rows.Add((Loc.Tr("Disembark"), () => ChangeSeats(ui, false)));
        if (state.Passengers.Count > 0 && !ui.SelectedIds().Contains(state.Passengers[0]))
            rows.Add((Loc.Tr("Unload passenger"), () => Transfer(ui, state.Passengers[0], null)));

        if (rows.Count == 0) return false;

        var menu = new ContextMenuWindow.ContextMenu(Loc.Tr("Santa's sleigh"), pixel, rows);
        return ui.ContextMenuWindow.ContextPressOn(pixel, _ => menu, () => ui.ContextMenuWindow.OpenMenu = menu);
    }

    /// <summary>
    /// Keep the exact identities from menu opening, including when a player changes their selection or puts someone down.
    /// </summary>
    static void Transfer(PlayerInterface ui, CharacterId id, CharacterId? carried)
    {
        var session = ui.Session;
        session.Enqueue(new DebugChristmas(carried.HasValue ? "load" : "unload", carried.HasValue, id)
        {
            Carried = carried,
            Tick = session.CommandTick,
        });
    }

    /// <summary>
    /// Test the tilted hull in local coordinates, respecting intervening terrain and buildings.
    /// </summary>
    static bool Hits(PlayerInterface ui, ChristmasState state, Vector2 pixel)
    {
        if (state.Rider is null && state.Parked is null || ui.Ray(pixel) is not { } ray) return false;

        var pilot = state.Rider is { } id ? ui.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) : null;
        if ((pilot?.DrawnPose ?? state.Parked) is not { } deck) return false;

        var inverse = Quaternion.Conjugate(deck.Rotation);
        var centre = pilot is null ? deck.Position : ui.Where(pilot);
        var origin = Vector3.Transform(ray.Origin - centre, inverse) + ChristmasScene.Bench(state);
        var direction = Vector3.Transform(ray.Direction, inverse);
        return BuildMode.RayPrism(origin, direction, Hull, 0, 13) is { } t && !ui.Obscured(ray, t);
    }

    /// <summary>
    /// The simulation checks eligibility and ownership again on arrival.
    /// </summary>
    static bool CanBoard(ChristmasState state, CharacterSnapshot c) =>
        c.IsPlayer && !c.Animal && !c.Down && c.CarriedBy.IsNone && c.Carrying.IsNone && !state.Aboard(c.Id);

    /// <summary>
    /// A group selection fills the remaining seats or releases the selected riders.
    /// </summary>
    static void ChangeSeats(PlayerInterface ui, bool board)
    {
        var session = ui.Session;
        var state = session.CurrentSnapshot.Rules.Christmas;
        foreach (var c in ui.Selected())
        {
            if (board ? !CanBoard(state, c) : !state.Aboard(c.Id)) continue;

            session.Enqueue(new DebugChristmas(board ? "embark" : "disembark", board, c.Id) { Tick = session.CommandTick });
        }
    }

    /// <summary>
    /// Panel-local coordinates for drawing and hit testing.
    /// </summary>
    static int Left(PlayerInterface ui) => (ui.Width - Width) / 2;

    /// <summary>
    /// Hide the controls when another screen owns the pointer.
    /// </summary>
    static bool Visible(PlayerInterface ui) =>
        ui.UiVisible && !ui.TitleOpen && !ui.ModalOpen && !ui.CharacterEditor.EditorOpen && !ui.WorldMap.MapTabShown
        && !ui.InventoryWindows.AnyInventoryWindowOpen()
        && (ui.Session.ChristmasParts & ChristmasState.Sleigh) != 0 && ui.Session.MayCheat && ui.Session.CurrentSnapshot.Rules.Christmas.Rider.HasValue;

    /// <summary>
    /// Keep clicks off the world.
    /// </summary>
    internal static bool Contains(PlayerInterface ui, Vector2 p) =>
        !ui.NativeMeitouHud && p.Y is >= 12 and < 88 && p.X - Left(ui) is >= 0 and < Width && Visible(ui);

    /// <summary>
    /// Send only discrete changes through the server's admin command path.
    /// </summary>
    static void Send(PlayerInterface ui, string part, int value)
    {
        var session = ui.Session;
        if (part == "laugh" && (session.ChristmasParts & ChristmasState.Calls) == 0) return;

        var rider = session.CurrentSnapshot.Rules.Christmas.Rider;
        session.Enqueue(new DebugChristmas(part, true, rider) { Value = value, Tick = session.CommandTick });
    }

    /// <summary>
    /// Draw native instruments through the same scaled canvas and pointer capture as other Meitou HUD panels.
    /// </summary>
    internal static bool DrawNative(PlayerInterface ui, KitCanvas canvas, float baseScale)
    {
        if (!Visible(ui)) return false;

        float saved = canvas.Scale;
        float s = Math.Min(baseScale, (ui.Width - 12) / 900f);
        canvas.Scale = s;
        var panel = new UiRect((ui.Width - 900 * s) / 2, 10 * s, 900 * s, 92 * s);
        canvas.Input.RegisterOverlayHitArea(panel);
        canvas.Plate(panel, canvas.Tokens.RadiusWindow);
        canvas.Rule(panel.X + 15 * s, panel.Y + 46 * s, 730 * s, soft: true);
        Instrument(ui, canvas, panel.X + 14 * s, panel.Y + 10 * s, false);
        Instrument(ui, canvas, panel.X + 14 * s, panel.Y + 51 * s, true);
        var seats = new UiRect(panel.X + 756 * s, panel.Y + 10 * s, 130 * s, 31 * s);
        var state = ui.Session.CurrentSnapshot.Rules.Christmas;
        canvas.DrawCenteredText(Occupancy(state), seats, 14 * s, canvas.Tokens.BrassLight, .6f * s);

        var exit = new UiRect(panel.X + 756 * s, panel.Y + 51 * s, 130 * s, 31 * s);
        if (ui.SelectedIds().Any(state.Aboard)
            && canvas.ForgedButton(KitMotion.Id(0xC254u), exit, Loc.Tr("Disembark"))) ChangeSeats(ui, false);

        canvas.Scale = saved;

        return true;
    }

    /// <summary>
    /// A named track with fine adjustment arrows, a recessed readout and a matching forged action button.
    /// </summary>
    static void Instrument(PlayerInterface ui, KitCanvas canvas, float x, float y, bool altitude)
    {
        var state = ui.Session.CurrentSnapshot.Rules.Christmas;
        float s = canvas.Scale;
        int value = altitude ? state.Altitude : state.SpeedKmh;
        int limit = altitude ? ChristmasState.MaxAltitude : ChristmasState.MaxSpeed;
        var label = new UiRect(x, y, 99 * s, 31 * s);
        var track = new UiRect(x + 105 * s, y, 499 * s, 31 * s);
        var button = new UiRect(x + 616 * s, y, 116 * s, 31 * s);
        string name = altitude ? Loc.Tr("Height") : Loc.Tr("Speed");
        string title = canvas.Renderer.FitText(name, label.Width, 12 * s, .6f * s, uppercase: true);
        canvas.DrawCenteredText(title, label, 12 * s, canvas.Tokens.BrassLight, .6f * s, uppercase: true);

        ulong id = KitMotion.Id(altitude ? 0xC251u : 0xC250u);
        int next = (int)canvas.SteppedSlider(id, track, value, 0, limit, 1, altitude ? Metres : Speed, valueWidth: 90);
        if (next != value) Send(ui, altitude ? "altitude" : "speed", next);

        if (!altitude && (ui.Session.ChristmasParts & ChristmasState.Calls) == 0) return;

        string action = altitude ? Loc.Tr("Land") : Loc.Tr("Ho ho ho!");
        if (canvas.ForgedButton(KitMotion.Id(altitude ? 0xC253u : 0xC252u), button, action, selected: altitude && value == 0))
            Send(ui, altitude ? "altitude" : "laugh", 0);
    }

    /// <summary>
    /// Occupied seats including the pilot, out of the total bench capacity.
    /// </summary>
    static string Occupancy(ChristmasState state) => string.Format("{0} / {1}", state.Passengers.Count + 1, ChristmasState.Capacity);

    /// <summary>
    /// Native altitude readout.
    /// </summary>
    static string Metres(float value) => Loc.Tr("{1} m", (int)value);

    /// <summary>
    /// Native speed readout.
    /// </summary>
    static string Speed(float value) => Loc.Tr("{1} km/h", (int)value);

    /// <summary>
    /// The lower track selects height, with a separate shortcut for landing.
    /// </summary>
    internal void Press(PlayerInterface ui, Vector2 p)
    {
        float x = p.X - Left(ui);
        _height = p.Y >= 50;
        if (x >= 736)
        {
            if (_height) ChangeSeats(ui, false);
            return;
        }

        if (x >= 614)
        {
            Send(ui, _height ? "altitude" : "laugh", 0);
            return;
        }

        if (x > Track + Length + 8) return;

        _drag = -1;
        Slide(ui, p, false);
    }

    /// <summary>
    /// Capture the pointer until release, even beyond the track ends.
    /// </summary>
    internal bool Slide(PlayerInterface ui, Vector2 p, bool release)
    {
        if (_drag is null) return false;

        float fraction = Math.Clamp((p.X - Left(ui) - Track) / Length, 0, 1);
        int limit = _height ? ChristmasState.MaxAltitude : ChristmasState.MaxSpeed;
        int value = (int)MathF.Round(fraction * limit);
        if (value != _drag && Visible(ui)) Send(ui, _height ? "altitude" : "speed", value);

        _drag = release ? null : value;
        return true;
    }

    /// <summary>
    /// Display the selected speed limit and altitude, including while stationary.
    /// </summary>
    internal void Draw(PlayerInterface ui, DebugOverlay o)
    {
        if (ui.NativeMeitouHud || !Visible(ui)) return;

        var state = ui.Session.CurrentSnapshot.Rules.Christmas;
        int x = Left(ui);
        int speed = !_height ? _drag ?? state.SpeedKmh : state.SpeedKmh;
        int height = _height ? _drag ?? state.Altitude : state.Altitude;

        o.Rect(x, 12, x + Width, 88, Brass);
        o.Rect(x + 1, 13, x + Width - 1, 87, new(.095f, .081f, .066f, .98f));
        Slider(o, x, 33, speed, ChristmasState.MaxSpeed, Loc.Tr("{1} km/h", speed));
        Slider(o, x, 67, height, ChristmasState.MaxAltitude, Loc.Tr("{1} m", height));
        if ((ui.Session.ChristmasParts & ChristmasState.Calls) != 0)
            Button(o, ui.Mouse, x + 614, 18, 113, 30, Loc.Tr("Ho ho ho!"), false, true);
        Button(o, ui.Mouse, x + 614, 52, 113, 30, Loc.Tr("Land"), height == 0);
        o.Text(Occupancy(state), x + 778, 33 - o.LineHeight / 2, Brass);
        if (ui.SelectedIds().Any(state.Aboard)) Button(o, ui.Mouse, x + 736, 52, 127, 30, Loc.Tr("Disembark"), false);
    }

    /// <summary>
    /// Both instruments use the same track geometry as the pointer.
    /// </summary>
    static void Slider(DebugOverlay o, int x, int y, int value, int limit, string label)
    {
        float knob = x + Track + Length * (float)value / limit;
        o.Rect(x + Track, y - 2, x + Track + Length, y + 2, new(.32f, .29f, .24f, 1));
        o.Rect(x + Track, y - 2, knob, y + 2, Brass);
        o.Rect(knob - 4, y - 9, knob + 4, y + 9, Vector4.One);
        o.Text(label, x + 530, y - o.LineHeight / 2, Brass);
    }

    /// <summary>
    /// Highlight the selected clearance and brighten hovered controls.
    /// </summary>
    static void Button(DebugOverlay o, Vector2 mouse, int x, int y, int w, int h, string label, bool active, bool red = false)
    {
        bool hot = mouse.X >= x && mouse.X < x + w && mouse.Y >= y && mouse.Y < y + h;
        var fill = red ? new Vector4(.46f, .105f, .08f, 1) : new Vector4(.24f, .21f, .17f, 1);
        if (active) fill = Brass;
        if (hot) fill = Vector4.Lerp(fill, Vector4.One, .18f);

        o.Rect(x, y, x + w, y + h, fill);
        float scale = Math.Min(1, (w - 4) / o.MeasureText(label));
        o.TextScaled(label, x + (w - o.MeasureText(label, scale)) / 2, y + (h - o.LineHeight * scale) / 2, active ? Vector4.UnitW : Vector4.One, scale);
    }
}
