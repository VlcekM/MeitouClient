using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Host.Replays;

/// <summary>
/// Compact playback control bar drawn along the top-center of the screen in Replay Mode (both standalone <c>.mrep</c> viewing and live rewind) so the
/// full Kenshi HUD remains unobstructed at the bottom for selecting and inspecting characters. Hidden when Photo Mode is active or when toggled with
/// <c>H</c> / <c>F7</c>. Also draws the corner <c>REC</c> indicator pill during live manual recording and transient replay notices.
/// </summary>
sealed class ReplayBar
{
    #region State

    /// <summary>
    /// Clickable/draggable UI region recorded during <see cref="Draw"/>.
    /// </summary>
    readonly record struct Hit(UiRect Area, Action Press, float TrackLeft = 0, float TrackRight = 0, Action<float>? Scrub = null,
        Action<int>? Step = null, Action? Back = null);

    /// <summary>
    /// Hit regions from the last drawn frame.
    /// </summary>
    readonly List<Hit> _hits = [];

    /// <summary>
    /// Controls submitted to the interface painter this frame.
    /// </summary>
    readonly List<UiControl> _controls = [];

    /// <summary>
    /// Shared settings-window surfaces (Meitou rust/paper or Faithful skins).
    /// </summary>
    readonly SettingsMenuArt _art = new();

    /// <summary>
    /// Drawn bar bounds including window margin (empty when hidden).
    /// </summary>
    UiRect _panel;

    /// <summary>
    /// Last pointer position.
    /// </summary>
    Vector2 _pointer;

    /// <summary>
    /// Active scrubber or slider drag hit, if any.
    /// </summary>
    Hit? _drag;

    /// <summary>
    /// Replay session currently being scrubbed via <see cref="_drag"/> so <see cref="ReplaySession.IsScrubbing"/> clears on mouse release.
    /// </summary>
    ReplaySession? _scrubSession;

    /// <summary>
    /// Button press awaiting matching release (<c>Back</c>: right mouse button).
    /// </summary>
    (UiRect Area, bool Back)? _pressed;

    /// <summary>
    /// Left mouse button state.
    /// </summary>
    bool _down;

    /// <summary>
    /// Current UI scale factor.
    /// </summary>
    float _scale = 1f;

    /// <summary>
    /// Whether the Meitou UI art mode is active.
    /// </summary>
    bool _meitou;

    /// <summary>
    /// Ink used for text on paper primary buttons in Meitou UI.
    /// </summary>
    Vector4 _onPaperInk;

    /// <summary>
    /// Whether the playback bar is visible during standalone replay viewing.
    /// </summary>
    public bool Visible { get; set; } = true;

    #endregion

    #region Mouse and keys

    /// <summary>
    /// Whether <paramref name="p"/> lies over the visible playback bar.
    /// </summary>
    public bool Contains(Vector2 p) => Visible && _panel.Width > 0 && _panel.Contains(p.X, p.Y);

    /// <summary>
    /// Handles a mouse press at <paramref name="p"/> (<paramref name="back"/>: right button); returns true if consumed by the bar.
    /// </summary>
    public bool MouseDown(Vector2 p, bool back = false)
    {
        _pointer = p;
        _pressed = null;
        if (!Contains(p)) return false;

        _down = !back;
        foreach (var hit in _hits)
        {
            if (!hit.Area.Contains(p.X, p.Y)) continue;

            if (back)
            {
                if (hit.Back is not null) _pressed = (hit.Area, true);
                return true;
            }

            if (hit.Scrub is not null)
            {
                _drag = hit;
                Slide(hit, p.X);
                return true;
            }

            _pressed = (hit.Area, false);
            return true;
        }

        return true;
    }

    /// <summary>
    /// Handles pointer motion; drags the scrubber or speed slider while held.
    /// </summary>
    public bool MouseMove(Vector2 p)
    {
        _pointer = p;
        if (_drag is { } hit)
        {
            Slide(hit, p.X);
            return true;
        }

        return Contains(p);
    }

    /// <summary>
    /// Handles mouse release; fires a pressed button when released over its bounds.
    /// </summary>
    public void MouseUp(Vector2 p, MouseButton? button)
    {
        _pointer = p;
        var pressed = _pressed;
        if (_scrubSession is { } session)
        {
            session.IsScrubbing = false;
            _scrubSession = null;
        }

        (_drag, _down, _pressed) = (null, false, null);
        if (pressed is not { } b || button != (b.Back ? MouseButton.Right : MouseButton.Left) || !Contains(p)) return;

        foreach (var hit in _hits)
        {
            if (hit.Area == b.Area && hit.Area.Contains(p.X, p.Y))
            {
                if (b.Back) hit.Back?.Invoke();
                else hit.Press();
                return;
            }
        }
    }

    /// <summary>
    /// Handles mouse wheel over the bar (steps timeline or speed).
    /// </summary>
    public bool Wheel(Vector2 p, float notches)
    {
        _pointer = p;
        if (!Contains(p)) return false;

        int delta = notches > 0 ? 1 : -1;
        foreach (var hit in _hits)
        {
            if (hit.Area.Contains(p.X, p.Y) && hit.Step is { } step)
            {
                step(delta);
                break;
            }
        }

        return true;
    }

    /// <summary>
    /// Handles Replay Mode shortcut keys (Comma/Period single-tick step, H hide bar, L loop).
    /// </summary>
    public bool KeyDown(GameHost host, Key key)
    {
        if (host.Replays.ActiveSession is not { } replay) return false;

        switch (key)
        {
            case Key.Comma:
                replay.StepFrames(-1);
                return true;
            case Key.Period:
                replay.StepFrames(1);
                return true;
            case Key.H:
                Visible = !Visible;
                return true;
            case Key.L:
                replay.Loop = !replay.Loop;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Updates scrubber position during a drag.
    /// </summary>
    static void Slide(Hit hit, float x)
    {
        float t = Math.Clamp((x - hit.TrackLeft) / Math.Max(hit.TrackRight - hit.TrackLeft, 1), 0, 1);
        hit.Scrub?.Invoke(t);
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the corner <c>REC</c> indicator, transient replay notices, and (in Replay Mode outside Photo Mode) the top-center playback bar.
    /// </summary>
    public void Draw(GameHost host, DebugOverlay o, int width, int height, bool clean, DebugOverlay.OverlayPass? pass = null)
    {
        _hits.Clear();
        _panel = default;
        if (clean || host.Player.UiTextures is not { } textures) return;

        bool drawBar = Visible && host.Replays.InReplay
            && (host.Photo is { Active: true } photo ? photo.PanelShown : !host.AgentChannel.InterfaceHidden);
        string? rec = host.Replays.RecordingIndicator;
        string notice = host.Replays.Notice;
        if (!drawBar && rec is null && notice.Length == 0) return;

        _meitou = host.Player.UiMode == UiMode.Meitou;
        _onPaperInk = PaperInk.On(host.Player);
        _art.Ensure(textures, _meitou, host.Player.UiAtlas);
        _scale = Math.Max(0.6f, Math.Min(height / 900f, width / 1280f));
        _controls.Clear();

        if (rec is not null) DrawRecPill(width, rec);
        if (drawBar && host.Replays.ActiveSession is { } replay) DrawBar(host, replay, width);
        if (notice.Length > 0) DrawNotice(width, notice, belowBar: drawBar);

        if (_controls.Count == 0) return;

        if (host.Player.NativeMeitouHud)
        {
            pass?.Flush();
            host.Player.HudComposer!.DrawControlSlice(host.Player, o.Target, width, height, _controls, _pointer, null, 0f,
                beginFrame: true, resetEditBoxes: true);
        }
        else
        {
            host.Player.SettingsPainter?.Draw(_controls, width, height, _pointer, null, pass: pass);
        }
    }

    /// <summary>
    /// Draws the replay playback bar along the top-center of the screen, keeping Kenshi's bottom HUD clear for inspecting characters.
    /// </summary>
    void DrawBar(GameHost host, ReplaySession replay, int width)
    {
        const float barWidth = 1160f, barHeight = 100f, topGap = 14f, pad = 14f;
        float w = Math.Min(barWidth, width / _scale - 48);
        float left = (width / _scale - w) / 2;
        float top = topGap;
        var window = R(left, top, w, barHeight);
        Surface(window, "window");
        float margin = _meitou ? 16 * _scale : 0;
        _panel = new(window.X - margin, window.Y - margin, window.Width + 2 * margin, window.Height + 2 * margin);

        float x = left + pad;
        float inner = w - 2 * pad;
        DrawTimeline(replay, x, top + 8f, inner);

        // Bottom row: playback + fine speed slider + clip/loop range + camera on the left, actions on the right.
        float by = top + 60f;
        float bx = x;
        Button(replay.Playing ? "Pause" : "Play", R(bx, by, 64, 28), replay.TogglePlaying, selected: replay.Playing);
        bx += 70;
        Button("< 1f", R(bx, by, 42, 28), () => replay.StepFrames(-1), step: d => replay.StepFrames(d), translate: false);
        bx += 46;
        Button("1f >", R(bx, by, 42, 28), () => replay.StepFrames(1), step: d => replay.StepFrames(d), translate: false);
        bx += 54;

        DrawSpeedSlider(replay, bx, top + 52f, 152f);
        bx += 164;
        Fill(R(bx, by + 2, 1, 24), SettingsCanvas.MainInk with { W = 0.14f });
        bx += 11;

        bool hasRange = replay.LoopInFrame is not null || replay.LoopOutFrame is not null;
        Button("Set start", R(bx, by, 76, 28), () => replay.SetLoopIn(), selected: replay.LoopInFrame is not null,
            back: replay.ClearLoopIn);
        bx += 80;
        Button("Set end", R(bx, by, 68, 28), () => replay.SetLoopOut(), selected: replay.LoopOutFrame is not null,
            back: replay.ClearLoopOut);
        bx += 72;
        if (hasRange)
        {
            Button("Clear", R(bx, by, 52, 28), replay.ClearLoopRange);
            bx += 56;
        }

        Button("Loop", R(bx, by, 54, 28), () => replay.Loop = !replay.Loop, selected: replay.Loop);
        bx += 64;
        Fill(R(bx, by + 2, 1, 24), SettingsCanvas.MainInk with { W = 0.14f });
        bx += 11;
        Button(host.Session.Camera.IsFree ? "Free cam" : "Strategy", R(bx, by, 80, 28), () => host.Session.Camera.Toggle());

        // Right-aligned actions: Gallery, Save clip, Photo mode, Back to live / Exit.
        float rx = x + inner;
        if (replay.IsLiveRewind)
        {
            rx -= 100;
            Button("Back to live", R(rx, by - 1, 100, 30), host.Replays.ExitLiveRewind, primary: true);
        }
        else
        {
            rx -= 64;
            Button("Exit", R(rx, by, 64, 28), host.Replays.Leave);
        }

        rx -= 6 + 100;
        Button("Photo mode", R(rx, by, 100, 28), () => host.Photo?.Toggle(), selected: host.Photo?.Active == true);
        rx -= 6 + 84;
        Button("Save clip", R(rx, by, 84, 28), () => host.Replays.SaveInstantReplay());
        rx -= 6 + 74;
        Button("Gallery", R(rx, by, 74, 28), () => host.ReplaysDialog.Open());
    }

    /// <summary>
    /// Draws the top header (title, active clip range, timestamp) and interactive timeline track with draggable start/end trim brackets.
    /// </summary>
    void DrawTimeline(ReplaySession replay, float x, float y, float inner)
    {
        string title = replay.IsLiveRewind
            ? Loc.Tr("Live rewind")
            : string.IsNullOrWhiteSpace(replay.Metadata.Name) ? Loc.Tr("Replay") : replay.Metadata.Name;
        string timeText = $"{ReplayHost.FormatTime(replay.PlayheadSeconds, tenths: true)} / {ReplayHost.FormatTime(replay.DurationSeconds, tenths: true)}"
            + $"   ({replay.CurrentFrame + 1}/{replay.FrameCount})";
        Text(title, R(x, y, inner * 0.34f, 20), 13, SettingsCanvas.LightInk, translate: false);

        bool hasRange = replay.FrameCount > 1 && (replay.LoopInFrame is not null || replay.LoopOutFrame is not null);
        if (hasRange)
        {
            int inFrame = replay.LoopInFrame ?? 0;
            int outFrame = replay.LoopOutFrame ?? (replay.FrameCount - 1);
            double startSec = replay.FrameSeconds(inFrame);
            double endSec = replay.FrameSeconds(outFrame);
            double spanSec = Math.Max(0, endSec - startSec);
            string clipText = $"{Loc.Tr("Clip")}  {ReplayHost.FormatTime(startSec, tenths: true)} - {ReplayHost.FormatTime(endSec, tenths: true)}"
                + $"  ({ReplayHost.FormatTime(spanSec, tenths: true)})";
            Text(clipText, R(x + inner * 0.32f, y, inner * 0.36f, 20), 12, SettingsCanvas.Brass, "Center", translate: false);
        }

        Text(timeText, R(x + inner * 0.66f, y, inner * 0.34f, 20), 13, SettingsCanvas.MainInk, "Right VCenter", translate: false);

        var track = R(x, y + 25f, inner, SliderLook.GrooveHeight);
        var hitArea = R(x, y + 17f, inner, 24f);
        SliderControls.Groove(_controls, track, replay.Progress, false, _scale);

        if (hasRange)
        {
            int inFrame = replay.LoopInFrame ?? 0;
            int outFrame = replay.LoopOutFrame ?? (replay.FrameCount - 1);
            float a = (float)inFrame / (replay.FrameCount - 1);
            float b = (float)outFrame / (replay.FrameCount - 1);
            float lx = track.X + a * track.Width;
            float rx = track.X + b * track.Width;
            Fill(new UiRect(lx, track.Y - 2 * _scale, MathF.Max(2 * _scale, rx - lx), track.Height + 4 * _scale),
                SettingsCanvas.Brass with { W = 0.45f });

            bool hovered = hitArea.Contains(_pointer.X, _pointer.Y);
            SliderControls.Knob(_controls, track, replay.Progress, false, hovered, _meitou, _scale);

            // Draggable start '[' and end ']' trim handles are hit-tested before the main scrubber so grabbing a handle takes priority.
            DrawTrimHandle(replay, track, lx, isStart: true);
            DrawTrimHandle(replay, track, rx, isStart: false);
        }
        else
        {
            bool hovered = hitArea.Contains(_pointer.X, _pointer.Y);
            SliderControls.Knob(_controls, track, replay.Progress, false, hovered, _meitou, _scale);
        }

        _hits.Add(new Hit(hitArea, () => { }, track.X, track.X + track.Width, t =>
        {
            _scrubSession = replay;
            replay.IsScrubbing = true;
            replay.ScrubToFraction(t);
        }, d => replay.StepFrames(d)));
    }

    /// <summary>
    /// Draws a draggable vertical trim bracket (<c>[</c> for start, <c>]</c> for end) on the timeline track.
    /// </summary>
    void DrawTrimHandle(ReplaySession replay, UiRect track, float edgeX, bool isStart)
    {
        float grabW = MathF.Round(14 * _scale);
        float grabH = MathF.Round(track.Height + 16 * _scale);
        float grabX = isStart ? MathF.Round(edgeX - 11 * _scale) : MathF.Round(edgeX - 3 * _scale);
        var grab = new UiRect(grabX, MathF.Round(track.Y - 8 * _scale), grabW, grabH);
        bool hovered = grab.Contains(_pointer.X, _pointer.Y);

        float barW = MathF.Max(2f, MathF.Round(3 * _scale));
        float capW = MathF.Max(4f, MathF.Round(6 * _scale));
        float capH = MathF.Max(2f, MathF.Round(2 * _scale));
        float topY = MathF.Round(track.Y - 6 * _scale);
        float h = MathF.Round(track.Height + 12 * _scale);
        float bx = MathF.Round(edgeX - barW / 2);
        float capX = isStart ? bx : bx - capW + barW;

        var ink = hovered ? SettingsCanvas.LightInk : SettingsCanvas.Brass with { W = 0.95f };
        Fill(new UiRect(bx - 1, topY - 1, barW + 2, h + 2), new(0f, 0f, 0f, 0.55f));
        Fill(new UiRect(bx, topY, barW, h), ink);
        Fill(new UiRect(capX, topY, capW, capH), ink);
        Fill(new UiRect(capX, topY + h - capH, capW, capH), ink);

        _hits.Add(new Hit(grab, () => { }, track.X, track.X + track.Width, t =>
        {
            if (replay.FrameCount <= 1) return;

            int raw = (int)MathF.Round(t * (replay.FrameCount - 1));
            int target;
            if (isStart)
            {
                int maxIn = Math.Max(0, (replay.LoopOutFrame ?? (replay.FrameCount - 1)) - 1);
                target = Math.Clamp(raw, 0, maxIn);
                replay.SetLoopIn(target);
            }
            else
            {
                int minOut = Math.Min(replay.FrameCount - 1, (replay.LoopInFrame ?? 0) + 1);
                target = Math.Clamp(raw, minOut, replay.FrameCount - 1);
                replay.SetLoopOut(target);
            }

            _scrubSession = replay;
            replay.IsScrubbing = true;
            replay.ScrubToFraction((float)target / (replay.FrameCount - 1));
        }, d =>
        {
            if (replay.FrameCount <= 1) return;

            if (isStart)
            {
                int maxIn = Math.Max(0, (replay.LoopOutFrame ?? (replay.FrameCount - 1)) - 1);
                replay.SetLoopIn(Math.Clamp((replay.LoopInFrame ?? 0) + d, 0, maxIn));
            }
            else
            {
                int minOut = Math.Min(replay.FrameCount - 1, (replay.LoopInFrame ?? 0) + 1);
                replay.SetLoopOut(Math.Clamp((replay.LoopOutFrame ?? (replay.FrameCount - 1)) + d, minOut, replay.FrameCount - 1));
            }
        }, Back: isStart ? replay.ClearLoopIn : replay.ClearLoopOut));
    }

    /// <summary>
    /// Draws a fine log-scale playback speed slider (<c>0.05x .. 5x</c>, synchronized with Photo Mode's <c>Game speed</c>); clicking the value or
    /// right-clicking the slider resets speed to <c>1x</c>.
    /// </summary>
    void DrawSpeedSlider(ReplaySession replay, float x, float y, float width)
    {
        Text("Speed", R(x, y, width * 0.52f, 16), 12, SettingsCanvas.MainInk);
        string valueText = string.Create(CultureInfo.InvariantCulture, $"x{replay.Speed:0.##}");
        var valueArea = R(x + width * 0.5f, y, width * 0.5f, 16);
        bool resettable = Math.Abs(replay.Speed - 1.0) > 1e-3;
        bool valHover = valueArea.Contains(_pointer.X, _pointer.Y);
        if (valHover && resettable)
            Fill(new UiRect(valueArea.X + valueArea.Width - 44 * _scale, valueArea.Y, 44 * _scale, valueArea.Height),
                SettingsCanvas.Brass with { W = 0.22f });

        Text(valueText, valueArea, 12, valHover && resettable ? SettingsCanvas.LightInk : SettingsCanvas.LightInk with { W = 0.9f },
            "Right VCenter", translate: false);
        _hits.Add(new Hit(valueArea, () => replay.Speed = 1.0,
            Step: d => SetSpeedFraction(replay, SpeedFraction(replay.Speed) + d * 0.025f), Back: () => replay.Speed = 1.0));

        var track = R(x, y + 20f, width, SliderLook.GrooveHeight);
        var hitArea = R(x, y + 14f, width, 24f);
        float t = SpeedFraction(replay.Speed);
        bool hovered = hitArea.Contains(_pointer.X, _pointer.Y);
        SliderControls.Groove(_controls, track, t, false, _scale);
        SliderControls.Knob(_controls, track, t, false, hovered, _meitou, _scale);
        _hits.Add(new Hit(hitArea, () => { }, track.X, track.X + track.Width,
            f => SetSpeedFraction(replay, f),
            d => SetSpeedFraction(replay, SpeedFraction(replay.Speed) + d * 0.025f),
            Back: () => replay.Speed = 1.0));
    }

    /// <summary>
    /// Normalized log-scale position of <paramref name="speed"/> along the speed slider track.
    /// </summary>
    static float SpeedFraction(double speed)
    {
        double v = Math.Clamp(speed, ReplaySession.MinSpeed, ReplaySession.MaxSpeed);
        return Math.Clamp((float)(Math.Log(v / ReplaySession.MinSpeed) / Math.Log(ReplaySession.MaxSpeed / ReplaySession.MinSpeed)), 0f, 1f);
    }

    /// <summary>
    /// Updates <paramref name="replay"/> playback speed from a normalized log-scale fraction <paramref name="t"/>.
    /// </summary>
    static void SetSpeedFraction(ReplaySession replay, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        replay.Speed = ReplaySession.MinSpeed * Math.Pow(ReplaySession.MaxSpeed / ReplaySession.MinSpeed, t);
    }

    /// <summary>
    /// Draws a compact top-right <c>REC</c> pill while manual replay recording is active.
    /// </summary>
    void DrawRecPill(int width, string text)
    {
        float w = 128 * _scale, h = 28 * _scale;
        var pill = new UiRect(MathF.Round(width - w - 18 * _scale), MathF.Round(18 * _scale), MathF.Round(w), MathF.Round(h));
        Fill(pill, new(14 / 255f, 10 / 255f, 9 / 255f, 0.84f));
        float dot = 8 * _scale;
        bool pulse = Environment.TickCount64 / 500 % 2 == 0;
        Fill(new(pill.X + 12 * _scale, pill.Y + (pill.Height - dot) / 2, dot, dot),
            new(0.92f, 0.22f, 0.18f, pulse ? 1f : 0.45f));
        Text(text, new(pill.X + 26 * _scale, pill.Y, pill.Width - 32 * _scale, pill.Height), 13, SettingsCanvas.LightInk, translate: false);
    }

    /// <summary>
    /// Draws a transient top-center status toast (placed beneath the playback bar when visible).
    /// </summary>
    void DrawNotice(int width, string text, bool belowBar)
    {
        float w = Math.Min(width - 40 * _scale, 560 * _scale);
        float h = 36 * _scale;
        float topY = (belowBar ? 128f : 24f) * _scale;
        var at = new UiRect(MathF.Round((width - w) / 2), MathF.Round(topY), MathF.Round(w), MathF.Round(h));
        Fill(at, new(8 / 255f, 6 / 255f, 5 / 255f, 0.82f));
        float line = MathF.Max(1, MathF.Round(_scale));
        Fill(at with { Y = at.Y + at.Height - line, Height = line }, SettingsCanvas.Brass with { W = 0.55f });
        Text(text, new(at.X + 12 * _scale, at.Y, at.Width - 24 * _scale, at.Height), 13, SettingsCanvas.LightInk, "Center", translate: false);
    }

    /// <summary>
    /// Scales a rectangle from logical units into rounded pixel coordinates.
    /// </summary>
    UiRect R(float x, float y, float w, float h) =>
        new(MathF.Round(x * _scale), MathF.Round(y * _scale), MathF.Round(w * _scale), MathF.Round(h * _scale));

    /// <summary>
    /// Emits a clickable button control and records its hit area.
    /// </summary>
    void Button(string label, UiRect at, Action action, bool primary = false, bool selected = false, Action<int>? step = null, bool translate = true,
        Action? back = null)
    {
        bool hovered = at.Contains(_pointer.X, _pointer.Y);
        bool pressed = hovered && _down;
        var drawn = at with { Y = at.Y + (pressed ? _scale : 0) };
        Surface(drawn, primary ? "primary" : "button", selected || pressed, hovered && !selected);

        var ink = primary && _meitou ? _onPaperInk
            : hovered || selected ? SettingsCanvas.LightInk
            : SettingsCanvas.MainInk;
        Text(label, new(drawn.X + 6 * _scale, drawn.Y, drawn.Width - 12 * _scale, drawn.Height), primary ? 14 : 13, ink, "Center", translate);
        _hits.Add(new Hit(at, action, Step: step, Back: back));
    }

    /// <summary>
    /// Emits a surface control matching the active UI mode.
    /// </summary>
    void Surface(UiRect at, string kind, bool selected = false, bool hover = false)
    {
        bool window = kind == "window";
        if (_meitou)
        {
            string texture = kind switch
            {
                "window" => "window",
                "primary" => hover ? "paper-hover" : "paper",
                _ => selected ? "button-selected" : hover ? "button-hover" : "button",
            };
            float margin = window ? 16 * _scale : 0;
            var properties = new Dictionary<string, string>
            {
                ["ImageTexture"] = SettingsMenuArt.SurfacePrefix + texture,
                ["ImageBorder"] = window ? SettingsMenuArt.WindowBorder.ToString(CultureInfo.InvariantCulture) : "12",
                ["ImageBorderScale"] = (window ? _scale / SettingsMenuArt.WindowDensity : _scale).ToString(CultureInfo.InvariantCulture),
            };
            var area = new UiRect(at.X - margin, at.Y - margin, at.Width + margin * 2, at.Height + margin * 2);
            _controls.Add(new("replay-surface", "ImageBox", area, "", "", "", true, properties, Vector4.Zero, Pickable: false));
        }
        else
        {
            string skin = window ? "Kenshi_GenericWindowSkin"
                : kind == "primary" ? "Kenshi_GenericTextBoxSkin"
                : "Kenshi_Button1Skin";
            string state = selected ? "pushed" : hover ? "highlighted" : "normal";
            _controls.Add(new("replay-surface", "Panel", at, "", "", skin, true, new Dictionary<string, string> { ["State"] = state },
                window ? new(0.12f, 0.11f, 0.09f, 1) : Vector4.Zero, Pickable: false));
        }
    }

    /// <summary>
    /// Emits a flat colored rectangle.
    /// </summary>
    void Fill(UiRect at, Vector4 colour) => ControlShapes.Fill(_controls, at, colour);

    /// <summary>
    /// Emits a text label.
    /// </summary>
    void Text(string caption, UiRect at, float size, Vector4 colour, string align = "Left VCenter", bool translate = true)
    {
        var properties = new Dictionary<string, string>
        {
            ["TextAlign"] = align,
            ["FontName"] = "Kenshi_StandardFont",
            ["FontPixels"] = ((int)MathF.Round(size * _scale)).ToString(CultureInfo.InvariantCulture),
        };
        _controls.Add(new("replay-text", "TextBox", at, translate ? Loc.Tr(caption) : caption, "", "", true, properties, Vector4.Zero, colour,
            Pickable: false, TextScale: size * _scale / 16));
    }

    #endregion
}
