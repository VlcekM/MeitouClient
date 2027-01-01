using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Bottom-right native Meitou Command dock (<c>498 x 248</c> logical units, flush horizon with <see cref="InspectorDock"/>).
/// Top 38px utility strip: Floor stepper, 4-button Speed plate, Cats &amp; Clock parchment card, Build button (+ mod utility pills).
/// Bottom 204px rust body: Col 1 navigation (<c>INV</c>, <c>STA</c>, <c>MAP</c>, <c>TEC</c>, <c>SQD</c>, <c>WIKI</c>), Col 2 7 stances + run speed cycle,
/// Col 3 recessed Jobs Queue well (wheel-scrollable, drag-to-reorder, <c>^</c> raise priority, <c>x</c> remove, mod job buttons) + <c>RESCUE</c>/<c>MEDIC</c>/<c>PROSPECT</c>.
/// </summary>
internal sealed class CommandDock
{
    #region Constants & Fields

    /// <summary>
    /// Logical width of the command dock.
    /// </summary>
    public const float LogicalWidth = 498f;

    /// <summary>
    /// Logical height of the command dock (<c>38 + 6 + 204</c>).
    /// </summary>
    public const float LogicalHeight = 248f;

    /// <summary>
    /// Stance toggles displayed in Column 2 with their localized tooltip keys, rebindable hotkeys and the original HUD widget whose tooltip text
    /// says what the toggle does.
    /// </summary>
    static readonly (string Label, string Tip, CharacterOrders Order, InputAction Action, string Widget)[] Stances =
    [
        ("BLOCK", "Block", CharacterOrders.Block, InputAction.ToggleBlock, "OrdersBlockButton"),
        ("HOLD", "Hold", CharacterOrders.Hold, InputAction.ToggleHold, "OrdersHoldButton"),
        ("PASSIVE", "Passive", CharacterOrders.Passive, InputAction.TogglePassive, "OrdersPassiveButton"),
        ("JOBS", "Jobs", CharacterOrders.Jobs, InputAction.ToggleJobs, "OrdersChaseButton"),
        ("RANGED", "Ranged", CharacterOrders.Ranged, InputAction.ToggleRanged, "OrdersRangedButton"),
        ("TAUNT", "Taunt", CharacterOrders.Taunt, InputAction.ToggleTaunt, "OrdersTauntButton"),
        ("SNEAK", "Sneak", CharacterOrders.Sneak, InputAction.ToggleSneak, "OrdersSneakButton"),
    ];

    /// <summary>
    /// Simulation speed buttons with their localized tooltip keys and rebindable hotkeys; the fallback label is used for Pause only, the speed
    /// buttons show their live speed.
    /// </summary>
    static readonly (string Fallback, string Tip, InputAction Action)[] SpeedButtons =
    [
        ("||", "Pause Game", InputAction.Pause),
        ("1x", "Normal game speed", InputAction.Speed1),
        ("2x", "Faster game speed", InputAction.Speed2),
        ("5x", "Fastest game speed", InputAction.Speed3),
    ];

    /// <summary>
    /// Logical width of the Floor stepper at the strip's left.
    /// </summary>
    const float FloorPillWidth = 104f;

    /// <summary>
    /// Logical width of the Speed plate beside the Floor stepper.
    /// </summary>
    const float SpeedPlateWidth = 136f;

    /// <summary>
    /// Logical gap between the utility strip's plates.
    /// </summary>
    const float StripGap = 6f;

    /// <summary>
    /// The job queue's drag-to-reorder, its rows keyed by job (a job's record equals another of the same type and site).
    /// </summary>
    readonly QueueRowDrag<CharacterId, PermaJob> _jobDrag = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The tag naming a speed button's speed, drawn over the speed plate after the cached slice.
    /// </summary>
    readonly SpeedButtonTag _speedTag = new();

    /// <summary>
    /// Live screen-space bounding rectangle of the command dock.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// Stable retained-slice ID for the right command dock.
    /// </summary>
    const ulong DockCacheId = 0xD0C2_0001UL;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the right command dock at <paramref name="placement"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH,
        float baseScale, RunSpeedLabelMode runSpeedLabels = RunSpeedLabelMode.IconAndText,
        Action<UiRect>? drawModPills = null, DockButtons mods = default, bool cacheAllowed = false, ulong themeHash = 0)
    {
        if (!placement.Visible) return;

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        var bounds = placement.ResolveRect(viewportW, viewportH, LogicalWidth, LogicalHeight, baseScale);
        LastBounds = bounds;
        canvas.Input.RegisterHitArea(bounds);

        // Every frame, the replayed ones too, so a speed changed by a key also raises the tag.
        var sim = player.Session.Simulation;
        _speedTag.Track(sim.Speed, sim.StepOf(sim.Speed) + 1, canvas.Motion.Time);

        var ptr = canvas.Input.Pointer;
        bool canCache = cacheAllowed && !_jobDrag.Busy && !player.HasModJobButtons && drawModPills is null && !mods.Any
            && !bounds.Contains(ptr.X, ptr.Y);
        bool recording = false;
        if (canCache)
        {
            ulong hash = DockStateHash(canvas, player, bounds, s, runSpeedLabels, themeHash);
            if (canvas.Renderer.TryReplayOrBeginDock(DockCacheId, hash))
            {
                canvas.Scale = prevScale;
                return;
            }

            recording = true;
        }

        var stripR = StripRect(bounds, s);
        var bodyR = new UiRect(bounds.X, stripR.Y + stripR.Height + StripGap * s, bounds.Width, 204f * s);

        DrawUtilityStrip(canvas, player, _speedTag, stripR, s, drawModPills);
        DrawCommandBody(canvas, player, bodyR, s, runSpeedLabels, mods);

        if (recording) canvas.Renderer.EndDock();

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// The state the dock's cached slice is drawn from: while it matches the slice's, the slice is replayed instead of drawing the dock.
    /// </summary>
    static ulong DockStateHash(KitCanvas canvas, PlayerInterface player, UiRect bounds, float s, RunSpeedLabelMode runSpeedLabels,
        ulong themeHash)
    {
        var sim = player.Session.Simulation;
        int openFlags = (player.FaithfulScreens.IsOpen("inventory") ? 1 : 0)
            | (player.FaithfulScreens.IsOpen("stats") ? 2 : 0)
            | (player.FaithfulScreens.IsOpen("overview") ? 4 : 0)
            | (player.FaithfulScreens.IsOpen("prospect") ? 8 : 0)
            | (player.Build.Active ? 16 : 0)
            | (sim.IsPaused ? 32 : 0);
        var (minFloor, maxFloor) = player.Floor?.Bounds() ?? (0, 0);
        int h1 = HashCode.Combine(
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(player.Session.CurrentSnapshot),
            player.Lead()?.Id ?? CharacterId.None,
            player.Selected().Count,
            sim.Speed,
            player.Floor?.Get() ?? 0,
            minFloor,
            maxFloor,
            openFlags);
        return (uint)HashCode.Combine(h1, runSpeedLabels, bounds, s, themeHash, canvas.Input.ScrollOffset(KitMotion.Id(0x350u)));
    }

    #endregion

    #region Utility Strip (38px)

    /// <summary>
    /// Draws the 38px top utility strip: Floor stepper, 4-button Speed plate, Cats &amp; Clock parchment card, and Build button.
    /// </summary>
    static void DrawUtilityStrip(KitCanvas canvas, PlayerInterface player, SpeedButtonTag speedTag, UiRect r, float s,
        Action<UiRect>? drawModPills)
    {
        float gap = StripGap * s;

        // 1. Floor stepper (104px)
        var floorR = new UiRect(r.X, r.Y, FloorPillWidth * s, r.Height);
        DrawFloorPill(canvas, player, floorR, s);

        // 2. Speed plate (136px)
        var speedR = SpeedPlateRect(r, s);
        DrawSpeedPlate(canvas, player, speedTag, speedR, s);
        float x = speedR.X + speedR.Width + gap;

        // 4. Build button (50px, right-aligned)
        float buildW = 50f * s;
        var buildR = new UiRect(r.X + r.Width - buildW, r.Y, buildW, r.Height);
        DrawBuildButton(canvas, player, buildR, s);

        // 3. Cats & Clock parchment card (fills remaining width)
        float catsW = MathF.Max(90f * s, buildR.X - gap - x);
        var catsR = new UiRect(x, r.Y, catsW, r.Height);
        DrawCatsClockCard(canvas, player, catsR, s);

        // Optional mod utility pills anchored just above the utility strip
        if (drawModPills is not null)
        {
            var pillsR = new UiRect(r.X, r.Y - 32f * s, r.Width, 26f * s);
            drawModPills(pillsR);
        }
    }

    /// <summary>
    /// Draws the <c>Floor N</c> stepper plate: the arrows step the viewed floor, and so do clicks on the readout between them (left up, right down).
    /// </summary>
    static void DrawFloorPill(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Plate(r, tileOffset: new Vector2(40f, 110f));
        int floor = player.Floor?.Get() ?? 0;
        var (minFloor, maxFloor) = player.Floor?.Bounds() ?? (0, 0);
        float btnW = 22f * s, btnH = 24f * s;
        float by = r.Y + (r.Height - btnH) * 0.5f;
        var dnR = new UiRect(r.X + 5f * s, by, btnW, btnH);
        var upR = new UiRect(r.X + r.Width - 5f * s - btnW, by, btnW, btnH);
        var midR = new UiRect(dnR.X + dnR.Width, r.Y, upR.X - (dnR.X + dnR.Width), r.Height);

        DrawFloorArrows(canvas, player, r, dnR, upR, midR, floor, minFloor, maxFloor, s);
        DrawFloorReadout(canvas, player, midR, floor, minFloor, maxFloor, s);
    }

    /// <summary>
    /// Draws the floor stepper's down and up arrows in <paramref name="dnR"/> and <paramref name="upR"/>; each takes the plate's press beside
    /// <paramref name="midR"/> on its side.
    /// </summary>
    static void DrawFloorArrows(KitCanvas canvas, PlayerInterface player, UiRect r, UiRect dnR, UiRect upR, UiRect midR, int floor,
        int minFloor, int maxFloor, float s)
    {
        var dnHitR = new UiRect(r.X, r.Y, midR.X - r.X, r.Height);
        var upHitR = new UiRect(midR.X + midR.Width, r.Y, r.X + r.Width - (midR.X + midR.Width), r.Height);
        bool atMin = floor <= minFloor;
        bool atMax = floor >= maxFloor;

        var atlas = canvas.Renderer.Atlas;
        var (dnHov, _, dnClick, _, _) = canvas.Input.Interact(KitMotion.Id(0x301u), dnHitR,
            HudHotkeyTips.For(canvas, dnHitR, player, Loc.Tr("Floor down"), InputAction.FloorDown), focusable: !atMin, silent: true);
        if (atlas.HasAtlas && atlas.FloorDownNormal.Valid)
            canvas.Renderer.Sprite(!atMin && dnHov ? atlas.FloorDownHover : atlas.FloorDownNormal, dnR,
                new Vector4(1f, 1f, 1f, atMin ? 0.30f : 1f));
        else
            canvas.DrawCenteredText("v", dnR, 11f * s, atMin ? canvas.Tokens.Greyed : canvas.Tokens.PaperLight);
        if (dnClick) StepFloor(player, floor, minFloor, maxFloor, -1);

        var (upHov, _, upClick, _, _) = canvas.Input.Interact(KitMotion.Id(0x302u), upHitR,
            HudHotkeyTips.For(canvas, upHitR, player, Loc.Tr("Floor up"), InputAction.FloorUp), focusable: !atMax, silent: true);
        if (atlas.HasAtlas && atlas.FloorUpNormal.Valid)
            canvas.Renderer.Sprite(!atMax && upHov ? atlas.FloorUpHover : atlas.FloorUpNormal, upR,
                new Vector4(1f, 1f, 1f, atMax ? 0.30f : 1f));
        else
            canvas.DrawCenteredText("^", upR, 11f * s, atMax ? canvas.Tokens.Greyed : canvas.Tokens.PaperLight);
        if (upClick) StepFloor(player, floor, minFloor, maxFloor, 1);
    }

    /// <summary>
    /// Draws the floor stepper's <c>Floor N</c> readout in <paramref name="midR"/>: a left click on it steps the floor up, a right click down.
    /// </summary>
    static void DrawFloorReadout(KitCanvas canvas, PlayerInterface player, UiRect midR, int floor, int minFloor, int maxFloor, float s)
    {
        var (_, _, clicked, _, rightClicked) = canvas.Input.Interact(KitMotion.Id(0x303u), midR, silent: true);
        if (clicked) StepFloor(player, floor, minFloor, maxFloor, 1);
        if (rightClicked) StepFloor(player, floor, minFloor, maxFloor, -1);

        DrawFloorLabel(canvas, midR, floor, 12.5f * s, 2f * s, s, canvas.Tokens.PaperLight);
    }

    /// <summary>
    /// Draws a centered <c>Floor N</c> label inside <paramref name="midR"/>, scaling down before ellipsizing so negative or multi-digit floor
    /// numbers stay readable between the stepper buttons.
    /// </summary>
    internal static void DrawFloorLabel(KitCanvas canvas, UiRect midR, int floor, float pixelSize, float pad, float s, Vector4 colour)
    {
        string readout = Loc.Tr("Floor {1}", floor);
        float availW = MathF.Max(12f * s, midR.Width - pad);
        float minPx = 8f * s;
        float px = pixelSize;
        float measured = canvas.Renderer.MeasureText(readout, px);
        if (measured > availW)
        {
            px = MathF.Max(minPx, pixelSize * (availW / measured));
            while (px > minPx && canvas.Renderer.MeasureText(readout, px) > availW)
                px = MathF.Max(minPx, px - 1f);
        }
        string fitted = canvas.Renderer.FitText(readout, availW, px);
        canvas.DrawCenteredText(fitted, midR, px, colour);
    }

    /// <summary>
    /// Steps the viewed floor by <paramref name="step"/> from <paramref name="floor"/> within <c>[<paramref name="minFloor"/>,
    /// <paramref name="maxFloor"/>]</c> with the level sound.
    /// </summary>
    internal static bool StepFloor(PlayerInterface player, int floor, int minFloor, int maxFloor, int step)
    {
        if (player.Floor is not { } floorControl || !CanStepFloor(floor, minFloor, maxFloor, step)) return false;

        player.InterfaceSounds.Sound("Change_Level");
        floorControl.Step(step);
        return true;
    }

    /// <summary>
    /// Whether stepping <paramref name="floor"/> by <paramref name="step"/> stays within <c>[<paramref name="minFloor"/>,
    /// <paramref name="maxFloor"/>]</c>.
    /// </summary>
    internal static bool CanStepFloor(int floor, int minFloor, int maxFloor, int step) =>
        step != 0 && (step > 0 ? floor < maxFloor : floor > minFloor);

    /// <summary>
    /// Draws the 4-button simulation speed plate (<c>Pause</c>, <c>1x</c>, <c>2x</c>, <c>5x</c>); a hovered play-speed button gets
    /// <paramref name="speedTag"/>. In a shared game each button counts the players who ask for it (<see cref="ClockVotes"/>), the count red on the
    /// button an admin forces.
    /// </summary>
    static void DrawSpeedPlate(KitCanvas canvas, PlayerInterface player, SpeedButtonTag speedTag, UiRect r, float s)
    {
        canvas.Plate(r);
        var sim = player.Session.Simulation;
        int activeIdx = sim.IsPaused ? 0 : Math.Clamp(sim.StepOf(sim.Speed) + 1, 1, 3);
        var snapshot = player.Session.CurrentSnapshot;
        int forced = ClockVotes.ForcedButton(snapshot.Clock);

        for (int i = 0; i < 4; i++)
        {
            var votes = new SpeedVotes(ClockVotes.CountAt(snapshot.Clock, i), i == forced, ClockVotes.Tip(snapshot, i, player.MayForceSpeed));
            DrawSpeedButton(canvas, player, speedTag, SpeedButtonRect(r, i, s), i, i == activeIdx, votes, s);
        }
    }

    /// <summary>
    /// What a speed button shows of a shared game's clock votes: how many ask for it (the count on the button), whether an admin forces it, and the
    /// tooltip lines of both (<see cref="ClockVotes.Tip"/>).
    /// </summary>
    readonly record struct SpeedVotes(int Count, bool Forced, string? Tip);

    /// <summary>
    /// Draws speed button <paramref name="i"/> (0 pause, 1-3 the play speeds) and takes its click (an admin's Shift+click forces it,
    /// <see cref="PlayerInterface.ForceSpeedButton"/>); <paramref name="votes"/> are counted on the button and named in its tooltip.
    /// </summary>
    static void DrawSpeedButton(KitCanvas canvas, PlayerInterface player, SpeedButtonTag speedTag, UiRect btnR, int i, bool active,
        SpeedVotes votes, float s)
    {
        var atlas = canvas.Renderer.Atlas;
        var (fallback, tipKey, action) = SpeedButtons[i];
        string? tip = HudHotkeyTips.For(canvas, btnR, player, Loc.Tr(tipKey), action);
        if (votes.Tip is { } voteTip) tip = (tip is null ? "" : tip + "\n") + voteTip;

        var (hov, pressed, click, _, _) = canvas.Input.Interact(KitMotion.Id(0x310u, i), btnR, i == 0 ? tip : null, focusable: true);
        if (hov)
        {
            speedTag.Hover(i);
            if (i > 0 && !string.IsNullOrEmpty(tip)) canvas.Input.SetTooltip(SpeedButtonTag.TooltipAnchor(canvas, btnR, s), tip);
        }

        // MeitouAtlas.SpeedButtonStates: pushed while held, else highlighted under the pointer; the current speed's button in the selected
        // (lit) states, as the original's.
        int state = (active ? 3 : 0) + (pressed ? 2 : hov ? 1 : 0);

        if (atlas.HasAtlas && atlas.SpeedButtons[i, state].Valid)
        {
            canvas.Renderer.Sprite(atlas.SpeedButtons[i, state], btnR, Vector4.One, 4f * s);
        }
        else
        {
            string label = i == 0 ? fallback : SpeedText(player.ButtonSpeed(i));
            canvas.ForgedButton(KitMotion.Id(0x315u, i), btnR, label, selected: active, fontSize: 10.5f, uppercase: false, tooltip: i == 0 ? tip : null);
        }

        if (votes.Count > 0) DrawVoteCount(canvas, btnR, votes.Count, votes.Forced, s);

        if (!click || player.ForceSpeedButton(i, canvas.Input.ShiftHeld)) return;

        if (i == 0) player.Session.RequestTogglePause();
        else player.Session.RequestSpeed(player.ButtonSpeed(i));
    }

    /// <summary>
    /// The small chip in a speed button's top right corner with how many players ask for it: dark, or red when an admin <paramref name="forced"/>
    /// the button.
    /// </summary>
    static void DrawVoteCount(KitCanvas canvas, UiRect btnR, int count, bool forced, float s)
    {
        float size = 13f * s;
        var chipR = new UiRect(btnR.X + btnR.Width - size + 3f * s, btnR.Y - 3f * s, size, size);
        var fill = forced ? UiTokens.Rgba(115, 20, 15, 0.95f) : UiTokens.Rgba(20, 16, 12, 0.92f);
        canvas.Renderer.Rect(chipR, fill, size * 0.5f, canvas.Tokens.BrassLight with { W = 0.7f }, 1f);
        canvas.DrawCenteredText(count.ToString(CultureInfo.InvariantCulture), chipR, 9.5f * s, canvas.Tokens.PaperLight);
    }

    /// <summary>
    /// Draws <see cref="_speedTag"/> over the speed button it names, if it names one now, at the dock's scale <paramref name="s"/>. Called after
    /// <see cref="Draw"/> and what decorates the dock's rim (<see cref="ChristmasLights.DrawDock"/>), which would hide it; so the dock's cached
    /// slice never holds it either.
    /// </summary>
    public void DrawSpeedTag(KitCanvas canvas, PlayerInterface player, float s)
    {
        int button = _speedTag.Shown(canvas.Motion.Time, canvas.Motion.Instant, out float opacity);
        if (button <= 0) return;

        var buttonR = SpeedButtonRect(SpeedPlateRect(StripRect(LastBounds, s), s), button, s);
        string text = SpeedText(player.ButtonSpeed(button));
        (float prevScale, canvas.Scale) = (canvas.Scale, s);
        SpeedButtonTag.Draw(canvas, buttonR, text, opacity, s);
        canvas.Scale = prevScale;
    }

    /// <summary>
    /// The 38px utility strip at the top of the dock in <paramref name="bounds"/>.
    /// </summary>
    static UiRect StripRect(UiRect bounds, float s) => new(bounds.X, bounds.Y, bounds.Width, 38f * s);

    /// <summary>
    /// The Speed plate in the utility strip <paramref name="stripR"/>, right of the Floor stepper.
    /// </summary>
    static UiRect SpeedPlateRect(UiRect stripR, float s) =>
        new(stripR.X + (FloorPillWidth + StripGap) * s, stripR.Y, SpeedPlateWidth * s, stripR.Height);

    /// <summary>
    /// Speed button <paramref name="button"/> (0 pause, 1-3 the play speeds) in the Speed plate <paramref name="plateR"/>.
    /// </summary>
    static UiRect SpeedButtonRect(UiRect plateR, int button, float s)
    {
        float btnW = 30f * s, btnH = 32f * s;
        float padX = 4f * s;
        float gap = (plateR.Width - padX * 2f - btnW * 4f) / 3f;
        float by = plateR.Y + (plateR.Height - btnH) * 0.5f;
        return new UiRect(plateR.X + padX + button * (btnW + gap), by, btnW, btnH);
    }

    /// <summary>
    /// A speed as the tag shows it, compact and culture-free: <c>1x</c>, <c>2.5x</c>.
    /// </summary>
    static string SpeedText(double speed) => Loc.Tr("{1}x", speed.ToString("0.##", CultureInfo.InvariantCulture));

    /// <summary>
    /// Draws the worn parchment <c>Cats &amp; Clock</c> card (<c>c.58,807</c> above, <c>DAY N</c> and <c>HH:MM</c> below).
    /// </summary>
    static void DrawCatsClockCard(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.PaperCard(r);
        float padX = 10f * s;
        float catsPx = 14f * s;
        float clockPx = 11.5f * s;
        float clockGap = 8f * s;

        float catsH = canvas.Renderer.LineHeight(catsPx);
        float clockH = canvas.Renderer.LineHeight(clockPx);
        float rowStep = catsH * 0.86f;
        float topY = r.Y + MathF.Max(1.5f * s, (r.Height - rowStep - clockH) * 0.5f - 1f * s);
        float clockY = topY + rowStep;
        float innerW = MathF.Max(0f, r.Width - padX * 2f);

        string cats = canvas.Renderer.FitText("c." + player.Viewer.Money.ToString("N0", CultureInfo.InvariantCulture),
            innerW, catsPx);
        canvas.Renderer.DrawText(cats, r.X + padX, topY, catsPx, canvas.Tokens.Secondary);

        string dayText = Loc.Tr("Day {1}", player.Session.Clock.Day);
        string timeText = player.Session.Clock.TimeText;
        float timeW = canvas.Renderer.MeasureText(timeText, clockPx);
        float rightEdge = r.X + r.Width - padX;
        float timeX = rightEdge - timeW;
        float dayMaxW = MathF.Max(0f, timeX - (r.X + padX) - clockGap);
        string fittedDay = canvas.Renderer.FitText(dayText, dayMaxW, clockPx, 0.4f * s, uppercase: true);

        canvas.Renderer.DrawText(fittedDay, r.X + padX, clockY, clockPx, canvas.Tokens.Secondary, 0.4f * s, uppercase: true);
        canvas.Renderer.DrawText(timeText, timeX, clockY, clockPx, canvas.Tokens.Secondary);
    }

    /// <summary>
    /// Draws the Build mode button plate.
    /// </summary>
    static void DrawBuildButton(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        canvas.Plate(r);
        var btnR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        bool active = player.Build.Active;
        string? tip = HudHotkeyTips.For(canvas, btnR, player, Loc.Tr("Build"), InputAction.ToggleBuild, hudWidget: "BuildButton");
        var (hov, _, click, _, _) = canvas.Input.Interact(KitMotion.Id(0x320u), btnR, tip, focusable: true);
        var atlas = canvas.Renderer.Atlas;

        if (atlas.HasAtlas && atlas.BuildNormal.Valid)
        {
            var region = active ? atlas.BuildPressed : hov ? atlas.BuildHover : atlas.BuildNormal;
            canvas.Renderer.Sprite(region, btnR, Vector4.One, 5f * s);
        }
        else
        {
            canvas.ForgedButton(KitMotion.Id(0x321u), btnR, Loc.Tr("Bld"), selected: active, fontSize: 10.5f, tooltip: tip);
        }

        if (click) player.Build.ToggleBuildMode();
    }

    #endregion

    #region Command Body (204px)

    /// <summary>
    /// Draws the 3-column command plate: Col 1 nav buttons (58px), Col 2 stances &amp; run cycle (116px), Col 3 jobs queue &amp; field actions (flex).
    /// </summary>
    void DrawCommandBody(KitCanvas canvas, PlayerInterface player, UiRect r, float s, RunSpeedLabelMode runSpeedLabels,
        in DockButtons mods)
    {
        canvas.Plate(r, tileOffset: new Vector2(180f, 140f));
        float col1W = 58f * s;
        float col2W = 116f * s;
        float col3W = r.Width - col1W - col2W;

        var col1R = new UiRect(r.X, r.Y, col1W, r.Height);
        var col2R = new UiRect(r.X + col1W, r.Y, col2W, r.Height);
        var col3R = new UiRect(r.X + col1W + col2W, r.Y, col3W, r.Height);

        canvas.Renderer.Rect(new UiRect(col2R.X, r.Y + 1f, 1f, r.Height - 2f), canvas.Tokens.PlateRim);
        canvas.Renderer.Rect(new UiRect(col3R.X, r.Y + 1f, 1f, r.Height - 2f), canvas.Tokens.PlateRim);

        DrawNavColumn(canvas, player, col1R, s, mods);
        DrawStancesColumn(canvas, player, col2R, s, runSpeedLabels, mods);
        DrawJobsAndActionsColumn(canvas, player, col3R, s, mods);
    }

    /// <summary>
    /// Draws Column 1 (<c>INV</c>, <c>STA</c>, <c>MAP</c>, <c>TEC</c>, <c>SQD</c>, <c>WIKI</c>) synced to open window states, and
    /// the mods' buttons below them: all share the column's height.
    /// </summary>
    static void DrawNavColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s, in DockButtons mods)
    {
        float padX = 6f * s, padY = 8f * s, gap = 4f * s;
        float w = r.Width - padX * 2f;
        int rows = 6 + mods.Rows(DockColumn.Nav);
        float btnH = (r.Height - padY * 2f - gap * (rows - 1)) / rows;
        float y = r.Y + padY;

        bool overviewOpen = player.FaithfulScreens.IsOpen("overview");
        int overviewTab = overviewOpen ? player.FaithfulScreens.GetTab("overview", "TabsMain") : -1;

        var invR = new UiRect(r.X + padX, y, w, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x330u, 0), invR, Loc.Tr("INV"),
            selected: player.FaithfulScreens.IsOpen("inventory"), fontSize: 12f,
            tooltip: HudHotkeyTips.For(canvas, invR, player, Loc.Tr("Inventory"), InputAction.ToggleInventory)))
        {
            player.ToggleWindow("inventory");
        }
        y += btnH + gap;

        var staR = new UiRect(r.X + padX, y, w, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x330u, 1), staR, Loc.Tr("STA"),
            selected: player.FaithfulScreens.IsOpen("stats"), fontSize: 12f,
            tooltip: HudHotkeyTips.For(canvas, staR, player, Loc.Tr("Stats"), InputAction.ToggleCharacterStats)))
        {
            player.ToggleWindow("stats");
        }
        y += btnH + gap;

        var mapR = new UiRect(r.X + padX, y, w, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x330u, 2), mapR, Loc.Tr("MAP"),
            selected: overviewOpen && overviewTab == 0, fontSize: 12f,
            tooltip: HudHotkeyTips.For(canvas, mapR, player, Loc.Tr("Map"), InputAction.ToggleMap)))
        {
            ToggleOverviewTab(player, 0);
        }
        y += btnH + gap;

        var tecR = new UiRect(r.X + padX, y, w, btnH);
        if (canvas.ForgedButton(KitMotion.Id(0x330u, 3), tecR, Loc.Tr("TEC"),
            selected: overviewOpen && overviewTab == 2, fontSize: 12f,
            tooltip: HudHotkeyTips.For(canvas, tecR, player, Loc.Tr("Technology"), InputAction.ToggleResearch)))
        {
            ToggleOverviewTab(player, 2);
        }
        y += btnH + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x330u, 4), new UiRect(r.X + padX, y, w, btnH), Loc.Tr("SQD"),
            selected: overviewOpen && overviewTab == 4, fontSize: 12f, tooltip: Loc.Tr("Squads")))
        {
            ToggleOverviewTab(player, 4);
        }
        y += btnH + gap;

        if (canvas.ForgedButton(KitMotion.Id(0x330u, 5), new UiRect(r.X + padX, y, w, btnH), Loc.Tr("WIKI"),
            selected: false, fontSize: 12f, tooltip: Loc.Tr("Open Kenshi Wiki")))
        {
            OpenWiki();
        }

        y += btnH + gap;
        mods.Draw(canvas, DockColumn.Nav, r.X + padX, y, w, btnH, gap);
    }

    /// <summary>
    /// Draws Column 2: 7 per-character stance toggles, the mods' below them (the rows then share the height above the run speed control), and the
    /// 4-state run speed cycle control.
    /// </summary>
    static void DrawStancesColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s, RunSpeedLabelMode runSpeedLabels,
        in DockButtons mods)
    {
        var own = player.Selected().FirstOrDefault() ?? player.Lead();
        bool hasSelected = player.Selected().Count > 0;
        var orders = own?.Orders ?? CharacterOrders.None;

        float padX = 8f * s, padY = 8f * s, gap = 3f * s;
        float w = r.Width - padX * 2f;
        float runH = 25f * s;
        int rows = Stances.Length + mods.Rows(DockColumn.Stances);
        float rowH = MathF.Min(20f * s, (r.Height - padY * 2f - runH) / rows - gap);
        float y = r.Y + padY;

        for (int i = 0; i < Stances.Length; i++)
        {
            var (label, tipKey, order, action, widget) = Stances[i];
            var stanceR = new UiRect(r.X + padX, y, w, rowH);
            bool isOn = (orders & order) != 0;
            // JOBS also takes a right click, every job off (CharacterOrders.AllJobsOff, Meitou's), shown in a third look.
            bool stopped = order == CharacterOrders.Jobs && (orders & CharacterOrders.AllJobsOff) != 0;
            var (clicked, rightClicked) = canvas.StanceToggleWithStop(KitMotion.Id(0x340u, i), stanceR, Loc.Tr(label), isOn, stopped,
                disabled: !hasSelected, tooltip: HudHotkeyTips.For(canvas, stanceR, player, Loc.Tr(tipKey), action, hudWidget: widget));
            if (clicked) player.Say(new OrdersCommand(player.SelectedIds(), order) { Tick = player.Session.CommandTick });
            else if (rightClicked && order == CharacterOrders.Jobs) player.ExecuteUiAction(OrdersPanel.AllJobsOffAction, "");
            y += rowH + gap;
        }

        mods.Draw(canvas, DockColumn.Stances, r.X + padX, y, w, rowH, gap);

        var runR = new UiRect(r.X + padX, r.Y + r.Height - padY - runH, w, runH);
        DrawRunSpeedControl(canvas, player, runR, s, (int)(own?.RunSpeed ?? 0), hasSelected, runSpeedLabels);
    }

    /// <summary>
    /// Draws the run speed cycle control in <paramref name="runR"/>: the arrows step the selection's mode, the middle shows
    /// <paramref name="speed"/> (the shown character's) as <paramref name="runSpeedLabels"/> says.
    /// </summary>
    static void DrawRunSpeedControl(KitCanvas canvas, PlayerInterface player, UiRect runR, float s, int speed, bool hasSelected,
        RunSpeedLabelMode runSpeedLabels)
    {
        canvas.Renderer.Rect(runR, UiTokens.Rgba(10, 8, 7, 0.58f), 4f * s, canvas.Tokens.Main with { W = 0.15f }, 1f);
        string? runTip = HudHotkeyTips.For(canvas, runR, player, Loc.Tr("Cycle movement speed"), InputAction.CycleRunSpeed);
        canvas.Input.SetTooltip(runR, runTip);

        float arrowW = 19f * s;
        float ay = runR.Y + (runR.Height - arrowW) * 0.5f;
        var leftR = new UiRect(runR.X + 3f * s, ay, arrowW, arrowW);
        var rightR = new UiRect(runR.X + runR.Width - 3f * s - arrowW, ay, arrowW, arrowW);

        if (canvas.ForgedButton(KitMotion.Id(0x348u, 0), leftR, "<", disabled: !hasSelected, fontSize: 10f, uppercase: false, tooltip: runTip))
            player.Say(new RunSpeedCommand(player.SelectedIds(), -1) { Tick = player.Session.CommandTick });
        if (canvas.ForgedButton(KitMotion.Id(0x348u, 1), rightR, ">", disabled: !hasSelected, fontSize: 10f, uppercase: false, tooltip: runTip))
            player.Say(new RunSpeedCommand(player.SelectedIds(), 1) { Tick = player.Session.CommandTick });

        var midR = new UiRect(leftR.X + leftR.Width + 2f * s, runR.Y, rightR.X - (leftR.X + leftR.Width) - 4f * s, runR.Height);
        if (hasSelected) CycleRunSpeedOnLabel(canvas, player, midR, runTip);
        DrawRunSpeedLabel(canvas, midR, s, Math.Clamp(speed, 0, 3), runSpeedLabels);
    }

    /// <summary>
    /// Clicks on the run speed label in <paramref name="midR"/> step the selection's mode as the arrows do: a left click forward, a right click back.
    /// </summary>
    static void CycleRunSpeedOnLabel(KitCanvas canvas, PlayerInterface player, UiRect midR, string? runTip)
    {
        var (_, _, clicked, _, rightClicked) = canvas.Input.Interact(KitMotion.Id(0x348u, 2), midR, runTip, silent: true);
        if (!clicked && !rightClicked) return;

        player.InterfaceSounds.Sound("General_Click");
        player.Say(new RunSpeedCommand(player.SelectedIds(), clicked ? 1 : -1) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws the run speed mode <paramref name="speedIdx"/> in <paramref name="midR"/> as <paramref name="mode"/> says: the icon and the name
    /// beside it, the icon centred alone, or the name alone; without the icon (no atlas), the name.
    /// </summary>
    static void DrawRunSpeedLabel(KitCanvas canvas, UiRect midR, float s, int speedIdx, RunSpeedLabelMode mode)
    {
        string runLabel = RunLabel(speedIdx);
        var atlas = canvas.Renderer.Atlas;
        var strip = atlas.RunSpeedIconStrip;
        if (strip is null || mode == RunSpeedLabelMode.TextOnly)
        {
            canvas.DrawCenteredText(runLabel, midR, 11f * s, canvas.Tokens.PaperLight, 0.5f * s, uppercase: true);
            return;
        }

        float iconSz = (mode == RunSpeedLabelMode.IconOnly ? 19f : 16f) * s;
        float iconX = mode == RunSpeedLabelMode.IconOnly ? midR.X + (midR.Width - iconSz) * 0.5f : midR.X + 1f * s;
        var iconR = new UiRect(iconX, midR.Y + (midR.Height - iconSz) * 0.5f, iconSz, iconSz);
        canvas.Renderer.Texture(strip.Value, iconR, new Vector4(speedIdx * 0.25f, 0f, (speedIdx + 1) * 0.25f, 1f), canvas.Tokens.PaperLight);
        if (mode == RunSpeedLabelMode.IconOnly) return;

        var lblR = new UiRect(iconR.X + iconSz + 2f * s, midR.Y, midR.Width - iconSz - 3f * s, midR.Height);
        canvas.DrawCenteredText(runLabel, lblR, 10.5f * s, canvas.Tokens.PaperLight, 0.4f * s, uppercase: true);
    }

    /// <summary>
    /// Draws Column 3: recessed Jobs Queue well (wheel-scrollable, drag-to-reorder, raise-priority, remove, mod job buttons)
    /// and the bottom field actions (<c>RESCUE</c>, <c>MEDIC</c>, <c>PROSPECT</c>), the mods' in a row of their own below, taken from the well.
    /// </summary>
    void DrawJobsAndActionsColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s, in DockButtons mods)
    {
        float padX = 10f * s, padY = 8f * s, gap = 7f * s;
        float w = r.Width - padX * 2f;
        float actH = 28f * s;
        float wellH = r.Height - padY * 2f - (actH + gap) * (1 + mods.Rows(DockColumn.Actions));

        var wellR = new UiRect(r.X + padX, r.Y + padY, w, wellH);
        canvas.Well(wellR);

        var own = player.Selected().FirstOrDefault() ?? player.Lead();
        var jobs = own?.Jobs;
        var modButtons = own is not null && player.HasModJobButtons ? player.ModJobButtons(own) : [];

        float innerPad = 5f * s;
        var innerR = new UiRect(wellR.X + innerPad, wellR.Y + innerPad, wellR.Width - innerPad * 2f, wellR.Height - innerPad * 2f);
        float rowH = 24f * s;
        float rowGap = 4f * s;
        int jobCount = jobs?.Count ?? 0;
        float contentH = (jobCount + (modButtons.Count > 0 ? 1 : 0)) * (rowH + rowGap);
        ulong jobsScrollId = KitMotion.Id(0x350u);
        float scroll = canvas.Input.Scroll(jobsScrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 12f * s);
        float top = innerR.Y - scroll;
        if (own is not null) BeginJobDrag(player, own, top, rowH + rowGap, canvas);

        canvas.Renderer.PushClip(innerR);
        if (jobCount == 0 && modButtons.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("[No jobs assigned]"), innerR, 11.5f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float cy = DrawJobRows(canvas, player, own!, innerR, top, rowH, rowGap, s);
            DrawModJobButtons(canvas, modButtons, innerR, cy, rowH, s);
        }

        canvas.Renderer.PopClip();
        if (own is not null) DrawLiftedJob(canvas, player, own, innerR, top, rowH, s);
        canvas.Scrollbar(jobsScrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);

        // Bottom 3 field action buttons: RESCUE, MEDIC, PROSPECT
        float actY = wellR.Y + wellR.Height + gap;
        float actGap = 6f * s;
        float actW = (w - actGap * 2f) / 3f;
        bool hasSelected = player.Selected().Count > 0;

        var rescueR = new UiRect(r.X + padX, actY, actW, actH);
        if (canvas.ForgedButton(KitMotion.Id(0x3A0u, 0), rescueR, Loc.Tr("RESCUE"),
            selected: own?.Body?.RescueJob == true, disabled: !hasSelected, fontSize: 11f,
            tooltip: HudHotkeyTips.For(canvas, rescueR, player, Loc.Tr("Rescue"), InputAction.Rescue, hudWidget: "OrdersRescueButton")))
        {
            player.Say(new RescueJobCommand(player.SelectedIds(), canvas.Input.ShiftHeld) { Tick = player.Session.CommandTick });
        }

        var medicR = new UiRect(r.X + padX + actW + actGap, actY, actW, actH);
        if (canvas.ForgedButton(KitMotion.Id(0x3A0u, 1), medicR, Loc.Tr("MEDIC"),
            selected: own?.Body?.MedicJob == true, disabled: !hasSelected, fontSize: 11f,
            tooltip: HudHotkeyTips.For(canvas, medicR, player, Loc.Tr("Medic"), InputAction.Medic, hudWidget: "OrdersMedicButton")))
        {
            player.Say(new MedicJobCommand(player.SelectedIds(), canvas.Input.ShiftHeld) { Tick = player.Session.CommandTick });
        }

        var prospectR = new UiRect(r.X + padX + (actW + actGap) * 2f, actY, actW, actH);
        if (canvas.ForgedButton(KitMotion.Id(0x3A0u, 2), prospectR, Loc.Tr("PROSPECT"),
            selected: player.FaithfulScreens.IsOpen("prospect"), disabled: !hasSelected && !player.FaithfulScreens.IsOpen("prospect"), fontSize: 11f,
            tooltip: HudHotkeyTips.For(canvas, prospectR, player, Loc.Tr("Prospect"), InputAction.Prospect, hudWidget: "OrdersProspectButton")))
        {
            player.Prospecting.ProspectAction();
        }

        mods.Draw(canvas, DockColumn.Actions, r.X + padX, actY + actH + gap, w, actH, actGap);
    }

    /// <summary>
    /// Starts the job queue's drag frame (<see cref="QueueRowDrag{TOwner, TRow}.Begin"/>) and sends the move of a row let go somewhere new.
    /// </summary>
    void BeginJobDrag(PlayerInterface player, CharacterSnapshot own, float top, float pitch, KitCanvas canvas)
    {
        if (_jobDrag.Begin(canvas, own.Id, own.Jobs, top, pitch) is not { } move) return;

        player.Say(new MoveJob(own.Id, move.From, move.To) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws <paramref name="own"/>'s job rows from <paramref name="top"/>, each gliding to its slot, the lifted one left for
    /// <see cref="DrawLiftedJob"/> and its landing slot marked; returns the height under the last row.
    /// </summary>
    float DrawJobRows(KitCanvas canvas, PlayerInterface player, CharacterSnapshot own, UiRect innerR, float top, float rowH, float rowGap, float s)
    {
        var jobs = own.Jobs;
        float pitch = rowH + rowGap;
        _jobDrag.DrawTargetSlot(canvas, innerR, top, pitch, rowH, s);

        for (int i = 0; i < jobs.Count; i++)
        {
            if (i == _jobDrag.Lifted) continue;

            var rowR = new UiRect(innerR.X, _jobDrag.RowY(canvas.Motion, i, jobs[i], top, pitch), innerR.Width, rowH);
            DrawJobRow(canvas, player, own, i, rowR, s, lifted: false);
        }

        _jobDrag.End(jobs);
        return top + jobs.Count * pitch;
    }

    /// <summary>
    /// Draws the lifted job row under the pointer, over the well's clip: a little wider than the others and raised on a shadow.
    /// </summary>
    void DrawLiftedJob(KitCanvas canvas, PlayerInterface player, CharacterSnapshot own, UiRect innerR, float top, float rowH, float s)
    {
        int i = _jobDrag.Lifted;
        if (i < 0 || i >= own.Jobs.Count) return;

        var rowR = _jobDrag.LiftedBox(canvas, own.Jobs[i], innerR, top, rowH, s);
        DrawJobRow(canvas, player, own, i, rowR, s, lifted: true);
    }

    /// <summary>
    /// Draws the code mods' job panel buttons (<c>AddJobPanelButtons</c>) in one row at <paramref name="y"/>.
    /// </summary>
    static void DrawModJobButtons(KitCanvas canvas, IReadOnlyList<UiJobButton> modButtons, UiRect innerR, float y, float rowH, float s)
    {
        if (modButtons.Count == 0) return;

        float bw = (innerR.Width - (modButtons.Count - 1) * 4f * s) / modButtons.Count;
        for (int k = 0; k < modButtons.Count; k++)
        {
            var mb = modButtons[k];
            var mbR = new UiRect(innerR.X + k * (bw + 4f * s), y, bw, rowH - 2f * s);
            if (canvas.ForgedButton(KitMotion.Id(0x390u, k), mbR, mb.Caption, fontSize: 10.5f, tooltip: mb.Tooltip))
                mb.Press();
        }
    }

    /// <summary>
    /// Draws job row <paramref name="i"/> of <paramref name="own"/>'s queue in <paramref name="rowR"/>: every row alike (no mark on the top one),
    /// a job the switch turns off muted, a stuck one (<see cref="CharacterSnapshot.JobsStuck"/>) in a muted red with a "no" sign and its cause on
    /// hover; its grip and drag handle and its raise-priority and remove buttons. A <paramref name="lifted"/> row is brighter with a brass rim.
    /// </summary>
    void DrawJobRow(KitCanvas canvas, PlayerInterface player, CharacterSnapshot own, int i, UiRect rowR, float s, bool lifted)
    {
        var job = own.Jobs[i];
        bool muted = !PermaJobs.SwitchLets(own.Orders, job.Type, player.Session.CurrentSnapshot.Rules.AnimalStayCloseFix);
        var stuck = !muted && i < own.JobsStuck.Count ? own.JobsStuck[i] : default;
        bool showReach = SquadAiTab.ShowsHaulReach(player.Session.CurrentSnapshot) && PermaJobs.HasHaulReach(job.Type);
        float reachReserve = showReach ? 52f * s : 0f;
        DrawJobRowFill(canvas, rowR, s, muted, stuck.Shown, lifted);

        // Drag-to-reorder and double-click to focus a static workplace; hovering a stuck job shows its cause.
        var handleR = new UiRect(rowR.X, rowR.Y, rowR.Width - 40f * s - reachReserve, rowR.Height);
        var (hovered, pressed, _, doubleClicked, _) = canvas.Input.Interact(KitMotion.Id(0x360u, i), handleR, silent: true);
        _jobDrag.Hold(i, pressed, canvas.Input.Pointer.Y, rowR.Y);
        if (doubleClicked && !lifted && FocusJobWorkplace(player, job))
            player.InterfaceSounds.Sound("General_Click");
        if (hovered && stuck.Shown && _jobDrag.Lifted < 0)
            canvas.Input.SetTooltip(handleR, Loc.Tr("Unable to complete action: {1}", stuck.Text));

        DrawGrip(canvas, rowR, s, hovered || lifted);
        DrawJobLabel(canvas, player, job, _jobDrag.Slot(i), rowR, s, muted, stuck.Shown, reachReserve);
        if (stuck.Shown) DrawNoSign(canvas, rowR, s, reachReserve);
        DrawJobButtons(canvas, player, own.Id, job, i, _jobDrag.Slot(i) == 0, showReach, rowR, s);
    }

    /// <summary>
    /// Fills a job row: muted red when stuck, faint when the switch turns it off, lighter with a brass rim when lifted.
    /// </summary>
    static void DrawJobRowFill(KitCanvas canvas, UiRect rowR, float s, bool muted, bool stuck, bool lifted)
    {
        var fill = stuck ? canvas.Tokens.Bad with { W = lifted ? 0.85f : 0.55f }
            : lifted ? MeitouPanelHelpers.LiftedRowFill
            : UiTokens.Rgba(26, 21, 19, muted ? 0.35f : 0.62f);
        Vector4? rim = lifted ? MeitouPanelHelpers.LiftedRowRim(canvas.Tokens) : null;
        canvas.Renderer.Rect(rowR, fill, 3f * s, rim, 1f * s);
    }

    /// <summary>
    /// Draws the grip at a job row's left, two columns of three dots that say the row can be dragged; brighter while hovered or lifted.
    /// </summary>
    static void DrawGrip(KitCanvas canvas, UiRect rowR, float s, bool lit)
    {
        float dot = 2f * s;
        float step = 4f * s;
        float x0 = rowR.X + 5f * s;
        float y0 = rowR.Y + (rowR.Height - step * 2f - dot) * 0.5f;
        var colour = canvas.Tokens.Main with { W = lit ? 0.75f : 0.3f };

        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 2; col++)
                canvas.Renderer.Rect(new UiRect(x0 + col * step, y0 + row * step, dot, dot), colour, dot * 0.5f);
        }
    }

    /// <summary>
    /// Draws a job row's label, numbered by the slot it is shown in (<paramref name="slot"/>), fitted before the "no" sign of a stuck job and the
    /// row's buttons.
    /// </summary>
    static void DrawJobLabel(KitCanvas canvas, PlayerInterface player, PermaJob job, int slot, UiRect rowR, float s, bool muted, bool stuck,
        float reachReserve)
    {
        string label = string.Format(CultureInfo.InvariantCulture, "{0}: {1}", slot + 1, player.OrdersPanel.JobRowText(job));
        float textMaxW = rowR.Width - (stuck ? 72f : 54f) * s - reachReserve;
        string fitted = canvas.Renderer.FitText(label, textMaxW, 11.5f * s);
        var textCol = muted ? canvas.Tokens.GreyedBright with { W = 0.55f } : canvas.Tokens.Main;
        float textY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(11.5f * s)) * 0.5f;
        canvas.Renderer.DrawText(fitted, rowR.X + 15f * s, textY, 11.5f * s, textCol);
    }

    /// <summary>
    /// Draws the stuck sign, a ring crossed by a diagonal, at a fixed place before the raise-priority button (the top row, which has none, too).
    /// </summary>
    static void DrawNoSign(KitCanvas canvas, UiRect rowR, float s, float reachReserve)
    {
        float size = 12f * s;
        var signR = new UiRect(rowR.X + rowR.Width - 55f * s - reachReserve, rowR.Y + (rowR.Height - size) * 0.5f, size, size);
        var colour = canvas.Tokens.BadBright;
        canvas.Renderer.Rect(signR, Vector4.Zero, size * 0.5f, colour, 1.5f * s);

        // The bar runs from the upper left to the lower right inside the ring.
        float inset = size * 0.2f;
        var from = new Vector2(signR.X + inset, signR.Y + inset);
        var to = new Vector2(signR.X + size - inset, signR.Y + size - inset);
        canvas.Renderer.Line(from, to, 1.5f * s, colour);
    }

    /// <summary>
    /// Draws job row <paramref name="i"/>'s optional Haul to storage cycle button, quick raise-priority (^, not on the row shown on top) and
    /// remove (x) buttons.
    /// </summary>
    static void DrawJobButtons(KitCanvas canvas, PlayerInterface player, CharacterId own, PermaJob job, int i, bool shownOnTop, bool showReach,
        UiRect rowR, float s)
    {
        float miniW = 17f * s, miniH = 18f * s;
        float my = rowR.Y + (rowR.Height - miniH) * 0.5f;
        if (showReach)
        {
            float reachW = 48f * s;
            var reach = job.HaulReach ?? player.Session.CurrentSnapshot.HaulReach;
            var reachR = new UiRect(rowR.X + rowR.Width - miniW * 2f - reachW - 8f * s, my, reachW, miniH);
            string caption = canvas.Renderer.FitText(SquadAiTab.HaulReachCaption(reach), reachW - 6f * s, 9.5f * s);
            if (canvas.ForgedButton(KitMotion.Id(0x368u, i), reachR, caption, selected: reach != HaulReach.Private,
                fontSize: 9.5f, uppercase: false, tooltip: SquadAiTab.JobHaulReachTip(reach)))
            {
                player.Say(new SetJobHaulReach(own, i, SquadAiTab.NextHaulReach(reach)) { Tick = player.Session.CommandTick });
            }
        }

        if (i > 0 && !shownOnTop)
        {
            var upR = new UiRect(rowR.X + rowR.Width - miniW * 2f - 5f * s, my, miniW, miniH);
            if (canvas.ForgedButton(KitMotion.Id(0x370u, i), upR, "^", fontSize: 10f, uppercase: false, tooltip: Loc.Tr("Raise priority")))
                player.Say(new MoveJob(own, i, i - 1) { Tick = player.Session.CommandTick });
        }

        var delR = new UiRect(rowR.X + rowR.Width - miniW - 3f * s, my, miniW, miniH);
        if (canvas.ForgedButton(KitMotion.Id(0x380u, i), delR, "x", danger: true, fontSize: 10f, uppercase: false, tooltip: Loc.Tr("Remove job")))
            player.Say(new RemoveJob(own, i) { Tick = player.Session.CommandTick });
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Flies the camera to the static workplace targeted by <paramref name="job"/> when it resolves and lies within camera range.
    /// </summary>
    static bool FocusJobWorkplace(PlayerInterface player, PermaJob job)
    {
        if (JobWorkplacePosition(player.Session.CurrentSnapshot, job) is not { } position || !player.Session.Camera.InRange(position))
            return false;

        player.FocusPosition(position);
        return true;
    }

    /// <summary>
    /// The world position of the static workplace a job targets (player building, natural resource node, town machine, training dummy or seat);
    /// null for untargeted jobs, character jobs and Engineer (which works every site).
    /// </summary>
    static Vector3? JobWorkplacePosition(WorldSnapshot snapshot, PermaJob job)
    {
        if (job.Type == Data.Gameplay.Ai.TaskType.JobBuilder || job.Site is not { Length: > 0 } siteId) return null;

        if (snapshot.WorkSites.FirstOrDefault(s => s.Id == siteId) is { } workSite) return workSite.Position;
        if (snapshot.Buildings.FirstOrDefault(b => b.Id == siteId) is { } building) return building.Position;
        if (snapshot.Dummies.FirstOrDefault(d => d.Id == siteId) is { } dummy) return dummy.Position;
        if (snapshot.Seats.FirstOrDefault(s => s.Id == siteId) is { } seat) return seat.Position;
        if (ProductionSystem.TryParseNaturalPosition(siteId, out var rockPosition)) return rockPosition;

        if (!ProductionSystem.IsTownWork(siteId)) return null;

        string key = siteId[ProductionSystem.TownWorkPrefix.Length..];
        if (snapshot.NestBuildings.FirstOrDefault(b => b.Id == key) is { } camp) return camp.Position;
        if (snapshot.Containers.FirstOrDefault(c => c.Id == key) is { } container) return container.Position;

        return null;
    }

    /// <summary>
    /// The shown name of a run speed mode, in the order of <see cref="OrdersPanel.RunSpeedIcons"/>.
    /// </summary>
    static string RunLabel(int speedIdx) => speedIdx switch
    {
        0 => Loc.Tr("WALK"),
        1 => Loc.Tr("JOG"),
        2 => Loc.Tr("RUN"),
        _ => Loc.Tr("GROUP"),
    };

    /// <summary>
    /// Toggles the overview screen on <paramref name="tab"/> (closes if already on that tab, else opens and selects it).
    /// </summary>
    static void ToggleOverviewTab(PlayerInterface player, int tab)
    {
        if (player.FaithfulScreens.IsOpen("overview") && player.FaithfulScreens.GetTab("overview", "TabsMain") == tab)
        {
            player.FaithfulScreens.Close("overview");
            return;
        }

        OpenOverviewTab(player, tab);
    }

    /// <summary>
    /// Opens or switches to the requested Overview tab.
    /// </summary>
    internal static void OpenOverviewTab(PlayerInterface player, int tab)
    {
        player.FaithfulScreens.Open("overview");
        player.FaithfulScreens.SetTab("overview", "TabsMain", tab);
    }

    /// <summary>
    /// Opens <see cref="BrowserLink.KenshiWikiUrl"/> in the system browser, guarded safely on headless or sandboxed hosts.
    /// </summary>
    static void OpenWiki() => BrowserLink.Open(BrowserLink.KenshiWikiUrl);

    #endregion
}
