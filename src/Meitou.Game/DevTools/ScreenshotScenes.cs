using System.Globalization;
using System.Numerics;
using Meitou.Game.Host;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Game.DevTools;

/// <summary>
/// The <c>--screenshot</c> runs: the still pictures and showcases, and the staged scenes (<c>--scene</c>) saved frame by frame.
/// </summary>
sealed class ScreenshotScenes(GameHost host)
{
    /// <summary>
    /// The showcase's trade: the leader opens a trade with the nearest trader and walks up to it (false: no trader, or it never opened).
    /// </summary>
    internal bool ShowcaseTrade()
    {
        host.Player.ShowUiPanel(null);
        var characters = host.Session.CurrentSnapshot.Characters;
        if (host.PlayerSquad is null || characters.FirstOrDefault(c => c.Id == host.PlayerSquad.Leader) is not { } leader)
            return false;
        var trader = characters.Where(c => c.IsTrader && c.Body is not { Dead: true } and not { Unconscious: true })
            .OrderBy(c => Vector3.DistanceSquared(c.Position, leader.Position)).FirstOrDefault();
        if (trader is null)
        {
            Console.WriteLine("showcase  no trader in the world");
            return false;
        }

        host.Session.Enqueue(new Simulation.Trading.OpenTrade(leader.Id, trader.Id) { Tick = host.Session.CommandTick });
        for (int i = 0; i < 4000 && host.Session.CurrentSnapshot.Trade is null; i++)
        {
            // A long walk outlasts the approach time: ask again now and then.
            if (i > 0 && i % 400 == 0)
                host.Session.Enqueue(new Simulation.Trading.OpenTrade(leader.Id, trader.Id) { Tick = host.Session.CommandTick });
            host.Session.Tick();
            host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
            host.NavStreamer.UpdateNav(wait: true);
        }
        Console.WriteLine(host.Session.CurrentSnapshot.Trade is { } t
            ? $"showcase  trading with {t.TraderName}: {t.Stock.Count} stock items"
            : "showcase  the trade did not open");
        if (host.Session.CurrentSnapshot.Trade is null) return false;
        if (host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == leader.Id) is { } walker)
        {
            host.Session.Camera.MovePivot(new Vector2(walker.Position.X, walker.Position.Z));
            host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        }
        return true;
    }

    /// <summary>
    /// The showcase's conversation: the trade closes, the leader talks to the nearest shopkeeper (else the nearest NPC) that answers a Talk and walks
    /// up to it (false: none, or it never opened).
    /// </summary>
    internal bool ShowcaseTalk()
    {
        host.Session.Enqueue(new Simulation.Trading.CloseTrade { Tick = host.Session.CommandTick });
        host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
        var characters = host.Session.CurrentSnapshot.Characters;
        if (host.PlayerSquad is null || characters.FirstOrDefault(c => c.Id == host.PlayerSquad.Leader) is not { } leader)
            return false;
        // Most NPCs answer a Talk only in a special state (a guard while caged): try the nearest ones, shopkeepers first, until one talks.
        var candidates = characters.Where(c => !c.IsPlayer && c.Body is not { Dead: true } and not { Unconscious: true }
            && host.LocalSession.World.CanTalk(c.Id))
            .OrderBy(c => c.IsTrader ? 0 : 1).ThenBy(c => Vector3.DistanceSquared(c.Position, leader.Position)).Take(12).ToList();
        if (candidates.Count == 0)
        {
            Console.WriteLine("showcase  nobody to talk to");
            return false;
        }

        CharacterSnapshot? npc = null;
        foreach (var candidate in candidates)
        {
            bool silent = false;
            for (int i = 0; i < 3000 && host.Session.CurrentSnapshot.Conversation is null && !silent; i++)
            {
                if (i % 400 == 0)
                {
                    host.Session.Enqueue(new Simulation.Dialogue.TalkOrder(leader.Id,
                        candidate.Id) { Tick = host.Session.CommandTick });
                }
                host.Session.Tick();
                host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
                host.NavStreamer.UpdateNav(wait: true);
                foreach (string message in host.Session.Events.TakeMessages())
                {
                    Console.WriteLine($"message   {message}");
                    silent |= message.EndsWith("has nothing to say.", StringComparison.Ordinal);
                }
            }
            if (host.Session.CurrentSnapshot.Conversation is not null)
            {
                npc = candidate;
                break;
            }
        }
        if (npc is null || host.Session.CurrentSnapshot.Conversation is not { } talk)
        {
            Console.WriteLine("showcase  no conversation opened");
            return false;
        }

        Console.WriteLine($"showcase  talking to {npc.Name}: {talk.SpeakerName}: \"{talk.Text}\" choices: {string.Join(" | ", talk.Choices)}");
        if (host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == leader.Id) is { } walker)
        {
            host.Session.Camera.MovePivot(new Vector2(walker.Position.X, walker.Position.Z));
            host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        }
        return true;
    }

    /// <summary>
    /// The panels a still captures: the one named by <c>--ui-panel</c>, the showcase's set, or only the HUD.
    /// </summary>
    internal string?[] StillPanels() => host.GameOptions.UiPanel is { Length: > 0 } one ? [one == "hud" ? null : one]
        : host.GameOptions.UiShowcase
            ? [null, "hud-expanded", "inventory", "stats", "overview", "menu", "new-game", "save", "load", "title", "build", "editor", "editor-face",
            "editor-hair", "edited", "trade", "talk"]
            : [null];

    /// <summary>
    /// The file a still panel is written to: the requested picture, or one per panel for the showcase.
    /// </summary>
    internal string StillPicturePath(string? panelName) => host.GameOptions.UiShowcase
        ? Path.Combine(Path.GetDirectoryName(host.WorldOptions.Screenshot!) ?? "",
        $"{Path.GetFileNameWithoutExtension(host.WorldOptions.Screenshot!)}-{panelName ?? "hud"}.png")
        : host.WorldOptions.Screenshot!;

    /// <summary>
    /// The deterministic state before a still: the showcase's selection, a <c>--move-to</c> order, the requested control ticks
    /// and their simulation time, the duel/title per-tick work, the camera on where the leader got to, and the streamers settled.
    /// Vulkan and Metal both call this after their world and interface are up.
    /// </summary>
    internal void PrepareStill(IGpuContext context, bool finish = true)
    {
        if (host.WorldOptions.Screenshot is null) return;
        if (host.GameOptions.TitlePreview && host.Player is not null) host.TitleScreen.ApplyTitleCamera();
        if (host.GameOptions.UiShowcase && host.Player is not null && host.PlayerSquad is not null)
            host.Player.Select([host.PlayerSquad.Leader], additive: false);
        if (host.PlayerSquad is not null && host.GameOptions.MoveTo is { } to)
        {
            host.Session.Enqueue(new SelectCommand(host.PlayerSquad.Members.ToList()) { Tick = host.Session.CommandTick });
            host.Session.Enqueue(new MoveOrder([], new Vector3(to.X, 0, to.Z)) { Tick = host.Session.CommandTick });
        }
        for (int i = 0; i < Math.Max(host.GameOptions.Ticks, host.GameOptions.UiShowcase ? 1 : 0); i++)
        {
            host.Session.Tick();
            host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);   // one control tick of real time, at speed 1
            host.NavStreamer.UpdateNav(wait: true);
            host.Duel.DuelHoldClock();
            if (host.Player is not null) host.Duel.DuelFrame(false);   // the duel's laps run on in a long still too
            host.Battle.BattleFrame();
            if (host.GameOptions.TitlePreview) host.TitleScreen.TitleBattle?.Advance(host.Session.Ticks.TickSeconds);
        }
        host.Saves.PrintSavedLog();
        if (host.Population is not null)
            foreach (var line in host.Population.TakeTownLog()) Console.WriteLine($"town      {line}");
        host.Sandbox.SandboxFollowCamera();
        host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        if (host.GameOptions.TitlePreview && host.Player is not null) host.TitleScreen.ApplyTitleCamera();
        // After a walk (--move-to) the picture is of where the leader got to.
        if (host.GameOptions.MoveTo is not null && host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.IsPlayer) is { } walker)
        {
            host.Session.Camera.MovePivot(new Vector2(walker.Position.X, walker.Position.Z));
            host.Camera.Target = host.Characters.DrawnPosition(walker);
        }
        host.BuildingSync.UpdateBuildings();   // the sites of a loaded save or a started game, before the objects settle
        host.Gpu.Streamer?.SettleFacing(host.Camera.Eye, host.Camera.Target);
        host.Gpu.Objects?.Settle(host.Camera.Eye);
        host.Gpu.Foliage?.Settle(host.Camera.Eye);
        host.Gpu.Characters?.Settle(host.Camera.Eye);
        if (finish) WorldFrame.FinishLoading(context);
    }

    /// <summary>
    /// <c>--screenshot</c> headless: boots offscreen, warms the upscaler, then photographs the scene shots, or the panels and the settings showcase,
    /// prints the camera and returns the exit code.
    /// </summary>
    internal unsafe int Screenshot()
    {
        VulkanDisplay.RayTracing = host.WorldOptions.WantsRayTracing;
        using var display = new VulkanDisplay(null, vsync: false, dlss: true);
        host.Streamline = display.Streamline;
        host.Ngx = display.Ngx;
        host.BootHost.Boot(display, interactive: false);
        PrepareStill(display.Context);
        var context = display.Context;
        int w = host.WorldOptions.Width, h = host.WorldOptions.Height;
        using var target = context.CreateTexture(new TextureDesc(InternalFormat.Rgba8, w, h,
            Use: TextureUse.ColourTarget | TextureUse.TransferSrc | TextureUse.Sampled, Name: "offscreen picture"));
        host.Gpu.Post!.Target = target;
        host.Gpu.Post.InstantAdaptation = true;
        // A temporal upscaler converges first; the graphics studio also runs enough frames for DDGI room probes and hybrid GI to settle.
        bool animatedStudio = host.GameOptions.GraphicsStudio is "dynamic" or "stress";
        bool spinStudio = host.GameOptions.GraphicsStudio == "asset" && host.GameOptions.StudioSpin;
        if ((animatedStudio || spinStudio) && host.GameOptions.StudioTime is null)
        {
            if (spinStudio) CaptureTurntableSequence(display, context, target, w, h);
            else CaptureDynamicStudioSequence(display, context, target, w, h);
            host.Player.DisposeUi();
            host.TitleScreen.DisposeTitleScene();
            host.Gpu.Dispose();
            return 0;
        }
        int warmup = Math.Max(host.Gpu.Post.WarmupFrames, host.GameOptions.GraphicsStudio is not null ? 96 : 0);
        double? dynamicTarget = animatedStudio ? host.GameOptions.StudioTime : null;
        for (int i = 0; i < warmup; i++)
        {
            if (dynamicTarget is { } targetTime)
                Scenarios.GraphicsStudio.OverrideTime = Math.Max(0.0, targetTime - (warmup - 1 - i) / 60.0);
            host.FrameRunner.DrawWorld(w, h);
            display.EndFrame();
        }
        if (dynamicTarget is { } finalTime) Scenarios.GraphicsStudio.OverrideTime = finalTime;

        host.FrameRunner.DrawWorld(w, h);
        display.EndFrame();
        using var overlay = DebugOverlay.TryCreate(context, host.Assets.Find);
        if (overlay is not null)
        {
            host.Player.CreateUiPainter(overlay, host.Assets.Find);
            host.ItemIconFiles.ConnectItemIcons();
        }

        if (host.Gpu.Characters is { } portraits)
        {
            var (atlas, sampled) = portraits.PortraitAtlas;
            host.Player.SetUiTexture(PortraitBar.PortraitTexture, atlas, sampled);
        }

        if (host.GameOptions.Scene is { } sceneName)
        {
            SceneShots(sceneName, display, target, overlay, w, h);
            host.Player.DisposeUi();
            host.TitleScreen.DisposeTitleScene();
            host.Gpu.Dispose();
            return 0;
        }
        string?[] panels = ScreenshotPanels();
        foreach (string? panelName in panels)
            StillPanel(panelName, display, context, target, overlay, w, h);
        if (host.GameOptions.SettingsShowcase && overlay is not null) SettingsShowcase(overlay, display, target, w, h);
        host.Player.DisposeUi();
        var s = host.Session.Camera.Current;
        Console.WriteLine($"camera    {(host.Session.Camera.IsFree ? "free" : "strategy")}: pivot {s.Target.X:0}, {s.Target.Y:0}, {s.Target.Z:0}, "
            + $"eye {s.Eye.X:0}, {s.Eye.Y:0}, {s.Eye.Z:0}, yaw {s.Yaw * 180 / MathF.PI:0.#}, "
            + $"pitch {s.Pitch * 180 / MathF.PI:0.#}, boom {s.Distance:0.#}; "
            + $"{host.Session.Ticks.TotalTicks} control ticks, {host.Session.Simulation.TotalTicks} simulation ticks, "
            + $"game time {host.Session.Clock.TimeText} ({host.Session.Clock.DayText})");
        host.TitleScreen.DisposeTitleScene();
        host.Gpu.Dispose();
        return 0;
    }

    /// <summary>
    /// Runs the <c>--graphics-studio dynamic</c> scene continuously at 60 FPS and captures 4 key frames across moving geometry and sudden light
    /// transitions (motion, 3 frames after sudden ceiling cut, settled after cut, and right after sudden cyan/magenta colour flip).
    /// </summary>
    void CaptureDynamicStudioSequence(VulkanDisplay display, GpuContext context, GpuTexture target, int w, int h)
    {
        string baseOut = host.WorldOptions.Screenshot!;
        string dir = Path.GetDirectoryName(baseOut) ?? "";
        string stem = Path.GetFileNameWithoutExtension(baseOut);
        string ext = Path.GetExtension(baseOut);
        const double dt = 1.0 / 60.0;

        // When --scene-frames > 4 is passed, record a continuous 30 FPS frame sequence (2 × 60 FPS render steps per saved frame) for video analysis.
        if (host.GameOptions.SceneFrames > 4)
        {
            int total = host.GameOptions.SceneFrames;
            bool moveCamera = host.WorldOptions.OrbitStep != 0f;
            for (int f = 0; f < total; f++)
            {
                for (int sub = 0; sub < 2; sub++)
                {
                    double stepTime = (f * 2 + sub) * dt;
                    Scenarios.GraphicsStudio.OverrideTime = stepTime;
                    if (moveCamera) Scenarios.GraphicsStudio.ApplyDynamicCamera(host, stepTime);
                    host.FrameRunner.DrawWorld(w, h);
                    display.EndFrame();
                }
                context.Finish();
                string framePath = Path.Combine(dir, $"{stem}-{f:D4}{ext}");
                FramebufferCapture.SavePng(context, target, framePath, w, h);
            }
            Console.WriteLine($"saved     {total} frames ({total / 30.0:0.0}s @ 30 FPS) to {Path.GetFullPath(dir)}");
            Scenarios.GraphicsStudio.OverrideTime = null;
            return;
        }

        (double Time, string Suffix, bool Primary)[] shots =
        [
            (2.90, "-01-motion", false),
            (3.05, "-02-cut-3f", false),
            (3.75, "-03-cut-settled", false),
            (6.25, "-04-colorflip", true),
        ];

        double t = 0.0;
        foreach (var (targetTime, suffix, primary) in shots)
        {
            while (t < targetTime - dt * 0.5)
            {
                t += dt;
                Scenarios.GraphicsStudio.OverrideTime = t;
                host.FrameRunner.DrawWorld(w, h);
                display.EndFrame();
            }
            Scenarios.GraphicsStudio.OverrideTime = targetTime;
            host.FrameRunner.DrawWorld(w, h);
            display.EndFrame();
            context.Finish();
            string path = Path.Combine(dir, $"{stem}{suffix}{ext}");
            FramebufferCapture.SavePng(context, target, path, w, h);
            Console.WriteLine($"saved     {Path.GetFullPath(path)} (t={targetTime:0.00}s)");
            if (primary)
            {
                FramebufferCapture.SavePng(context, target, baseOut, w, h);
                Console.WriteLine($"saved     {Path.GetFullPath(baseOut)} (t={targetTime:0.00}s)");
            }
        }
        Scenarios.GraphicsStudio.OverrideTime = null;
    }

    /// <summary>
    /// Warms up GI/DLAA at <c>t = 0</c>, then captures a smooth 60 FPS turntable frame sequence of <c>--graphics-studio asset --studio-spin</c>.
    /// </summary>
    void CaptureTurntableSequence(VulkanDisplay display, GpuContext context, GpuTexture target, int w, int h)
    {
        string baseOut = host.WorldOptions.Screenshot!;
        string dir = Path.GetDirectoryName(baseOut) ?? "";
        string stem = Path.GetFileNameWithoutExtension(baseOut);
        string ext = Path.GetExtension(baseOut);
        const double dt = 1.0 / 60.0;

        int warmup = Math.Max(host.Gpu.Post!.WarmupFrames, 96);
        Scenarios.GraphicsStudio.OverrideTime = 0.0;
        for (int i = 0; i < warmup; i++)
        {
            host.FrameRunner.DrawWorld(w, h);
            display.EndFrame();
        }

        int total = host.GameOptions.SceneFrames == 8 ? 360 : host.GameOptions.SceneFrames;
        for (int f = 0; f < total; f++)
        {
            Scenarios.GraphicsStudio.OverrideTime = f * dt;
            host.FrameRunner.DrawWorld(w, h);
            display.EndFrame();
            context.Finish();
            string framePath = Path.Combine(dir, $"{stem}-{f:D4}{ext}");
            FramebufferCapture.SavePng(context, target, framePath, w, h);
        }
        Console.WriteLine($"saved     {total} turntable frames ({total / 60.0:0.0}s @ 60 FPS) to {Path.GetFullPath(dir)}");
        Scenarios.GraphicsStudio.OverrideTime = null;
    }

    /// <summary>
    /// The panels <see cref="Screenshot"/> photographs: the one <c>--ui-panel</c> names, every showcase panel, or only the HUD.
    /// </summary>
    string?[] ScreenshotPanels()
    {
        return host.GameOptions.UiPanel is { Length: > 0 } onePanel ? [onePanel == "hud" ? null : onePanel] : host.GameOptions.UiShowcase
            ? [null, "hud-expanded", "inventory", "limbs", "stats", "overview", "overview-faction", "building", "menu", "new-game", "save", "load",
            "title", "title-new-game", "title-load", "title-import", "title-credits", "title-exit", "build", "editor", "editor-face", "editor-hair",
            "edited", "trade", "talk"] : [null];
    }

    /// <summary>
    /// Photographs one panel (null: the HUD) over the world: opens it, waits until its icons and stage props are drawn, saves the picture.
    /// </summary>
    void StillPanel(string? panelName, VulkanDisplay display, GpuContext context, GpuTexture target, DebugOverlay? overlay, int w, int h)
    {
        if (panelName is not null && panelName.StartsWith("settings", StringComparison.OrdinalIgnoreCase) && overlay is not null)
        {
            StillSettings(panelName, overlay, display, target, w, h, StillPicturePath(panelName));
            return;
        }
        if (panelName == "trade" && !ShowcaseTrade()) return;
        if (panelName == "talk" && !ShowcaseTalk()) return;
        // The trade picture shows a stock item's tooltip: the pointer rests on the first item.
        if (panelName == "trade" && host.Player.UiFrame.FirstOrDefault(c => c.Name.StartsWith("trade-item-", StringComparison.Ordinal)
            && !c.Name.EndsWith("-background", StringComparison.Ordinal) && !c.Name.EndsWith("-icon", StringComparison.Ordinal)) is { } item)
            host.Player.MouseMove(new Vector2(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2));
        // the trade and the conversation open their own windows; closing them would end them
        bool showPanel = panelName is not ("trade" or "talk");
        if (panelName?.StartsWith("editor", StringComparison.Ordinal) == true)
        {
            host.Player.ShowUiPanel(panelName);
            host.CharacterEditor.EditorCamera();
        }

        if (panelName == "edited")
        {
            host.Player.CharacterEditor.ShowcaseEdit();
            host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
        }

        if (panelName == "building")
        {
            host.CameraSync.UpdateView(w, h);
            host.Player.ShowUiPanel("building");
            host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
        }

        // Item icons are drawn from the frame after a cell asks for them, and their textures stream in: show the panel until they are done.
        for (int frames = 0; panelName is not null && overlay is not null && frames < 400
            && (frames < 3 || host.Gpu.Characters is { PendingIcons: > 0 } || host.Gpu.Objects is { StagePropPending: true }
            || host.CharacterEditor.Bar.EditorBar is not null && !host.CharacterEditor.Bar.EditorBarReady
            || host.Gpu.Objects is { PendingBuildingIcons: > 0 } || host.Player.ItemCells.PendingIconFiles > 0); frames++)
        {
            host.FrameRunner.DrawWorld(w, h);
            overlay.Target = target;
            host.CameraSync.UpdateView(w, h);
            if (host.GameOptions.TitlePreview) host.Player.Frontend.ShowTitle();
            else if (showPanel)
                host.Player.ShowUiPanel(panelName is "hud-expanded" or "edited" ? null : panelName, panelName == "hud-expanded");
            if (host.GameOptions.GraphicsStudio is null) host.Player.Draw(overlay, w, h);
            display.EndFrame();
            Thread.Sleep(5);
        }
        host.FrameRunner.DrawWorld(w, h);
        if (overlay is not null)
        {
            overlay.Target = target;
            host.CameraSync.UpdateView(w, h);
            if (host.GameOptions.TitlePreview) host.Player.Frontend.ShowTitle();
            else if (showPanel)
                host.Player.ShowUiPanel(panelName is "hud-expanded" or "edited" ? null : panelName, panelName == "hud-expanded");
            if (host.GameOptions.GraphicsStudio is null) host.Player.Draw(overlay, w, h);
            if (host.Sandbox.IsSandbox && !host.GameOptions.UiShowcase) host.Sandbox.DrawSandbox(overlay, w, h);
            if (host.Battle.IsBattle && !host.GameOptions.UiShowcase) host.Battle.DrawBattleCounter(overlay, w, h);
            PickCheck();
        }
        display.EndFrame();
        context.Finish();
        string output = StillPicturePath(panelName);
        FramebufferCapture.SavePng(context, target, output, w, h);
        Console.WriteLine($"saved     {Path.GetFullPath(output)}");
    }

    /// <summary>
    /// Logs whether a click on the leader's screen point picks the leader, and what ground a point 60 px lower hits.
    /// </summary>
    void PickCheck()
    {
        if (host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.IsPlayer) is { } me
            && host.Player.Project(host.Characters.DrawnPosition(me) + new Vector3(0, 1, 0)) is { } px)
        {
            var picked = host.Player.Picking.Pick(px);
            var ray = host.Player.Ray(px + new Vector2(0, 60));
            var hit = ray is { } r ? host.Player.Picking.GroundHit(r.Origin, r.Direction) : null;
            Console.WriteLine($"pickcheck pixel {px.X:0}, {px.Y:0} picks {(picked is { } id && id == me.Id ? "the leader" : "NOTHING")}; "
                + $"ground 60 px lower: {(hit is { } gh ? $"{gh.X:0}, {gh.Z:0} (leader at {me.Position.X:0}, {me.Position.Z:0})" : "no hit")}");
        }
    }

    // Staged scenes to check behaviour offscreen (<c>--scene</c> with <c>--screenshot</c>, usually with <c>--load</c>): the scene gives its orders,
    // then every <c>--scene-every</c>
    // control ticks a frame with the interface is saved as <c>&lt;screenshot&gt;-scene-NN.png</c>, <c>--scene-frames</c> of them, and the log prints
    // the leader's state. The camera
    // follows the scene's focus. A test harness: nothing here is a game rule.
    /// <summary>
    /// The scenes <see cref="StageScene"/> knows.
    /// </summary>
    static readonly string[] SceneNames = ["fight", "turret", "bed", "acid", "menu"];

    /// <summary>
    /// The menu scene's targets, one frame each.
    /// </summary>
    static readonly string[] SceneMenus = ["character", "door", "container", "cage"];

    /// <summary>
    /// Gives the scene's orders and returns the point the camera watches (null: the leader). fight: two enemies of <c>--scene-npc</c> spawned 40
    /// units from the leader, which the squad attacks; turret: the nearest town turret within 5000, three enemies spawned 250 units before it; bed:
    /// the leader sleeps in the nearest bed; acid: acid rain on every point; menu: nothing (the menus open per frame).
    /// </summary>
    Vector3? StageScene(string scene)
    {
        var world = host.LocalSession.World;
        long tick = world.Tick;
        if (host.PlayerSquad is null
            || host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == host.PlayerSquad.Leader) is not { } leader)
        {
            Console.WriteLine("scene     no player squad");
            return null;
        }
        var members = host.PlayerSquad.Members.ToList();
        world.Commands.Enqueue(new SelectCommand(members) { Tick = tick });
        var at = leader.Position;
        switch (scene)
        {
            case "fight":
                return StageFight(world, tick, leader, members, at);
            case "turret":
                return StageTurret(world, tick, members, at);
            case "bed":
                return StageBed(world, tick, leader, at);
            case "acid":
                host.WeatherFeed.WeatherSource ??= new WeatherFeed.HostWeather(() => host.ActiveWeather);
                host.WeatherFeed.WeatherSource.Forced = new WeatherHere(Data.World.WeatherAffecting.Acid, 1, 0, 0);
                Console.WriteLine("scene     acid: acid rain of strength 1 forced on every point");
                return null;
            case "menu":
                return null;
            default:
                Console.WriteLine($"scene     unknown scene '{scene}' (known: {string.Join(", ", SceneNames)})");
                return null;
        }
    }

    /// <summary>
    /// The <c>fight</c> scene: two hostile characters spawned beside the leader, and the squad sent to attack the nearest enemy.
    /// </summary>
    Vector3? StageFight(Simulation.World world, long tick, CharacterSnapshot leader, List<CharacterId> members, Vector3 at)
    {
        if (host.DebugMenu.DebugRecord(host.GameOptions.SceneNpc, character: true) is not { } npc)
        {
            Console.WriteLine($"scene     no character record matches '{host.GameOptions.SceneNpc}'");
            return null;
        }

        world.Commands.Enqueue(new DebugSpawn(npc.Id, new Vector2(at.X + 40, at.Z)) { Tick = tick });
        world.Commands.Enqueue(new DebugSpawn(npc.Id, new Vector2(at.X + 40, at.Z + 25)) { Tick = tick });
        Console.WriteLine($"scene     fight: two {npc.Name} spawned beside {leader.Name}");
        AdvanceScene(2);
        if (host.Session.CurrentSnapshot.Characters.Where(c => !c.IsPlayer && Vector3.Distance(c.Position, at) < 120)
            .OrderBy(c => Vector3.DistanceSquared(c.Position, at))
            .FirstOrDefault() is { } enemy)
            world.Commands.Enqueue(new Simulation.Combat.AttackOrder(members, enemy.Id) { Tick = world.Tick });
        return null;
    }

    /// <summary>
    /// The <c>turret</c> scene: the squad at the town turret nearest the scene town (or the leader), enemies in front of it at war with the town;
    /// the turret's position, or null when there is none.
    /// </summary>
    Vector3? StageTurret(Simulation.World world, long tick, List<CharacterId> members, Vector3 at)
    {
        if (host.GameOptions.SceneTown is { } townName && host.PopData is { } towns)
        {
            var match = towns.Sites.Where(s => s.Town.Name.Contains(townName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.Town.Name.Length)
                .FirstOrDefault();
            if (match is null)
            {
                Console.WriteLine($"scene     no town matches '{townName}'");
                return null;
            }

            world.Commands.Enqueue(new DebugTeleport(members, match.Position) { Tick = tick });
            Console.WriteLine($"scene     turret: the squad goes to {match.Town.Name} at {match.Position.X:0}, {match.Position.Z:0}");
            host.Session.Camera.MovePivot(new Vector2(match.Position.X, match.Position.Z));
            // The town's residents spawn once its zones are loaded: wait until someone is there (at most 1200 ticks).
            for (int k = 0; k < 40 && !host.Session.CurrentSnapshot.Characters.Any(c => !c.IsPlayer
                && Vector3.Distance(c.Position, match.Position) < 1500); k++)
                AdvanceScene(30);
            AdvanceScene(60);
            if (host.Population is not null)
                foreach (var line in host.Population.TakeTownLog()) Console.WriteLine($"town      {line}");
            at = match.Position;
            tick = world.Tick;
        }
        Meitou.Data.World.TownBuilding? best = null;
        int bestSite = -1;
        float bestD = 5000 * 5000;
        foreach (var site in host.PopData?.Sites ?? [])
        {
            foreach (var b in site.Buildings)
            {
                if (b.Turret is not null && Vector3.DistanceSquared(b.Position, at) is var d && d < bestD)
                    (best, bestSite, bestD) = (b, site.Index, d);
            }
        }
        if (best?.Turret is not { } post)
        {
            Console.WriteLine("scene     no town turret within 5000");
            return null;
        }

        var forward = new Vector2(MathF.Sin(post.Yaw), MathF.Cos(post.Yaw));
        var spot = new Vector2(post.Position.X, post.Position.Z) + forward * 250;
        if (host.DebugMenu.DebugRecord(host.GameOptions.SceneNpc, character: true) is { } npc)
        {
            for (int k = 0; k < 3; k++)
                world.Commands.Enqueue(new DebugSpawn(npc.Id, spot + new Vector2(k * 20, 0)) { Tick = tick });
        }
        world.Commands.Enqueue(new DebugTeleport(members,
            new Vector3(post.Position.X - forward.X * 120, post.Position.Y, post.Position.Z - forward.Y * 120)) { Tick = tick });
        Console.WriteLine($"scene     turret: {best.Name} ({best.InstanceId}) at {post.Position.X:0}, {post.Position.Z:0}, "
            + $"gun {post.GunId}; enemies at {spot.X:0}, {spot.Y:0}");
        // The spawned enemies' faction (the first one hostile to the player) need not be the town's enemy: the scene sets them at war, so
        // its guards see enemies.
        AdvanceScene(2);
        int town = host.PopData is { } pd ? pd.FactionOfSite(bestSite) : -1;
        var spawned = host.Session.CurrentSnapshot.Characters.Where(c => !c.IsPlayer
            && Vector2.Distance(new Vector2(c.Position.X, c.Position.Z), spot) < 80).ToList();
        if (town >= 0 && spawned.Count > 0 && host.PopData is { } rel)
        {
            var war = rel.Relations.DeclareWar(spawned[0].Faction, town);
            Console.WriteLine($"scene     turret: faction {spawned[0].Faction} at war with the town's faction {town} "
                + $"(relation {war.Before:0} -> {war.After:0})");
        }
        return post.Position;
    }

    /// <summary>
    /// The <c>bed</c> scene: the leader goes to the player's nearest bed (else any nearest bed).
    /// </summary>
    Vector3? StageBed(Simulation.World world, long tick, CharacterSnapshot leader, Vector3 at)
    {
        // The player's own beds first (another faction's private bed answers "This isn't mine"), else the nearest.
        int own = world.Player.Faction;
        if (host.Session.CurrentSnapshot.Beds.OrderBy(b => b.Owner == own ? 0 : 1).ThenBy(b => Vector3.DistanceSquared(b.Position, at))
            .FirstOrDefault() is not { } bed)
        {
            Console.WriteLine("scene     no bed");
            return null;
        }

        world.Commands.Enqueue(new Simulation.Locks.UseBedOrder([leader.Id], bed.Id) { Tick = tick });
        Console.WriteLine($"scene     bed: {leader.Name} to {bed.Id} "
            + $"({bed.Record}, {(bed.Owner == own ? "the player's" : $"faction {bed.Owner}'s")}) "
            + $"at {bed.Position.X:0}, {bed.Position.Z:0}, {Vector3.Distance(bed.Position, at):0} away");
        return null;
    }

    /// <summary>
    /// Runs <paramref name="ticks"/> control ticks as the screenshot loop does (each with its real time of simulation at speed 1).
    /// </summary>
    void AdvanceScene(int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            host.Session.Tick();
            host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
            host.NavStreamer.UpdateNav(wait: true);
        }
    }

    /// <summary>
    /// The leader's state for the log: task, activity, weapon, turret, bed, weather notice, blood and the parts' flesh.
    /// </summary>
    string SceneState()
    {
        if (host.PlayerSquad is null || host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == host.PlayerSquad.Leader) is not { } me)
            return "no leader";
        string blood = me.Hud is { } hud ? $"blood {hud.Blood:0.0}/{hud.BloodCapacity:0}, bleeding {hud.Bleeding:0.000}" : "";
        string parts = me.HealthParts.Count > 0
            ? "parts flesh/stun "
                + string.Join(" ", me.HealthParts.Select(p =>
                    $"{p.Flesh.ToString("0", CultureInfo.InvariantCulture)}/{p.Stun.ToString("0.0", CultureInfo.InvariantCulture)}"))
            : "";
        var enemies = host.Session.CurrentSnapshot.Characters.Where(c => !c.IsPlayer && c.FightsPlayer).ToList();
        string turrets = string.Join(", ", host.Session.CurrentSnapshot.Characters.Where(c => c.Turret is not null)
            .Select(c => $"{c.Name} on {c.Turret!.BuildingId}"));
        var near = host.Session.CurrentSnapshot.Characters.Where(c => !c.IsPlayer && Vector3.Distance(c.Position, me.Position) < 200)
            .Select(SceneNearLine);
        return $"{me.Name} at {me.Position.X:0}, {me.Position.Z:0}: task {me.Task}, {me.Activity}, "
            + $"weapon {(me.WeaponDrawn ? me.BackDrawn ? "back" : "hip" : "none")}, "
            + $"in bed {me.InBed}, weather {me.WeatherNotice}, {blood}, {parts}; enemies fighting {enemies.Count}"
            + $"{(turrets.Length > 0 ? $"; gunners: {turrets}" : "")}; near: {string.Join(", ", near)}";
    }

    /// <summary>
    /// A character near the leader for <see cref="SceneState"/>: name, task, faction and whether it flees, fights or is down.
    /// </summary>
    string SceneNearLine(CharacterSnapshot c)
    {
        string faction = host.LocalSession.World.Characters.TryResolveNext(c.Id, out int cs) && host.LocalSession.World.Characters.Cold(cs) is { } cc
            ? $" faction {cc.Faction}{(cc.Fleeing ? ", fleeing" : "")}{(cc.Fighter is { CanAttack: false } ? ", no attack" : "")}"
            : "";
        return $"{c.Name} [{c.Task}{faction}{(c.InCombat ? ", fighting" : "")}{(c.FightsPlayer ? ", vs player" : "")}"
            + $"{(c.Body is { Unconscious: true } ? ", down" : c.Body is { Dead: true } ? ", dead" : "")}]";
    }

    /// <summary>
    /// The scene's frames: <see cref="StageScene"/>, then per frame the ticks, the camera on the focus (else the leader), the world and the interface
    /// drawn, the picture saved; the menu scene opens one menu per frame instead of running ticks.
    /// </summary>
    void SceneShots(string scene, VulkanDisplay display, GpuTexture target, DebugOverlay? overlay, int w, int h)
    {
        var focus = StageScene(scene);
        int frames = scene == "menu" ? SceneMenus.Length : host.GameOptions.SceneFrames;
        for (int f = 0; f < frames; f++)
        {
            if (scene != "menu") AdvanceScene(host.GameOptions.SceneEvery);
            var lead = host.PlayerSquad is null ? null : host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == host.PlayerSquad.Leader);
            var watch = focus ?? lead?.Position;
            if (watch is { } p)
            {
                host.Session.Camera.MovePivot(new Vector2(p.X, p.Z));
                host.Camera.Target = p;
            }
            host.CameraSync.ApplyCamera(host.Session.Camera.Current);
            host.BuildingSync.UpdateBuildings();
            host.Gpu.Characters?.Settle(host.Camera.Eye);
            host.Gpu.Objects?.Settle(host.Camera.Eye);
            host.FrameRunner.DrawWorld(w, h);
            if (overlay is not null)
            {
                overlay.Target = target;
                host.CameraSync.UpdateView(w, h);
                if (scene == "menu" && lead is not null && !host.Player.ContextMenuWindow.OpenSceneMenu(SceneMenus[f], lead.Position))
                    Console.WriteLine($"scene     menu {SceneMenus[f]}: none on screen");
                if (host.GameOptions.GraphicsStudio is null) host.Player.Draw(overlay, w, h);
            }
            display.EndFrame();
            display.Context.Finish();
            string output = Path.Combine(Path.GetDirectoryName(host.WorldOptions.Screenshot!) ?? "",
                $"{Path.GetFileNameWithoutExtension(host.WorldOptions.Screenshot!)}-{scene}-{f:00}.png");
            FramebufferCapture.SavePng(display.Context, target, output, w, h);
            Console.WriteLine($"scene     frame {f} tick {host.Session.CommandTick}: {SceneState()}");
            Console.WriteLine($"saved     {Path.GetFullPath(output)}");
        }
    }

    /// <summary>
    /// Captures settled screenshot(s) of the Meitou Settings window (<c>settings</c>, <c>settings:display</c>, <c>settings:faithful</c>, or
    /// <c>settings:all</c> for all three views in one boot) into <paramref name="output"/>.
    /// </summary>
    void StillSettings(string panelName, DebugOverlay overlay, VulkanDisplay display, GpuTexture target, int w, int h, string output)
    {
        var values = WorldFrame.CreateSettingsPanel(overlay, host.Gpu, host.Render,
            switches: WorldFrame.LiveSwitches(host.WorldOptions, () => host.Gpu, () => host.Camera, () => host.Render));
        var menu = new SettingsMenu(host.Player, values, host.Session.Bindings, () => { },
            new Slider("Frame limit", 0, 360, () => 150, _ => { }, "0"),
            new UserConfig())
        { NoDiskWrites = true, ModFolders = host.Modding.EnabledModFolders };

        void Capture(string path)
        {
            for (int f = 0; f < 35; f++)
            {
                host.FrameRunner.DrawWorld(w, h);
                overlay.Target = target;
                host.CameraSync.UpdateView(w, h);
                if (host.GameOptions.GraphicsStudio is null) host.Player.Draw(overlay, w, h);
                menu.Draw(w, h);
                display.EndFrame();
                Thread.Sleep(10);
            }

            display.Context.Finish();
            FramebufferCapture.SavePng(display.Context, target, path, w, h);
            Console.WriteLine($"saved     {Path.GetFullPath(path)}");
        }

        if (panelName.Equals("settings:all", StringComparison.OrdinalIgnoreCase))
        {
            string dir = Path.GetDirectoryName(output) ?? "";
            string stem = Path.GetFileNameWithoutExtension(output);

            menu.Visible = true;
            menu.Navigate(0);
            Capture(Path.Combine(dir, $"{stem}-display.png"));

            menu.ShowGraphicsTab(0);
            menu.Grouping.ShowcaseOpen("Shadows", "Ambient occlusion");
            Capture(Path.Combine(dir, $"{stem}-graphics-meitou.png"));

            menu.LookPresets.SetFaithful(true);
            menu.ShowGraphicsTab(0);
            menu.Grouping.ShowcaseOpen("Shadows");
            Capture(Path.Combine(dir, $"{stem}-graphics-faithful.png"));
            return;
        }

        if (panelName.Equals("settings:display", StringComparison.OrdinalIgnoreCase))
        {
            menu.Visible = true;
            menu.Navigate(0);
        }
        else if (panelName.Equals("settings:faithful", StringComparison.OrdinalIgnoreCase))
        {
            menu.LookPresets.SetFaithful(true);
            menu.ShowGraphicsTab(0);
            menu.Grouping.ShowcaseOpen("Shadows");
        }
        else
        {
            menu.ShowGraphicsTab(0);
            menu.Grouping.ShowcaseOpen("Shadows", "Ambient occlusion");
        }

        Capture(output);
    }

    /// <summary>
    /// <c>--settings-showcase</c> with <c>--screenshot</c>: the Graphics page of the settings menu (Meitou UI) over the world, saved as
    /// <c>&lt;screenshot&gt;-settings-&lt;n&gt;-&lt;state&gt;.png</c>. The menu reads and writes no preset file and changes no saved setting.
    /// </summary>
    void SettingsShowcase(DebugOverlay overlay, VulkanDisplay display, GpuTexture target, int w, int h)
    {
        var values = WorldFrame.CreateSettingsPanel(overlay, host.Gpu, host.Render,
            switches: WorldFrame.LiveSwitches(host.WorldOptions, () => host.Gpu, () => host.Camera, () => host.Render));
        var menu = new SettingsMenu(host.Player, values, host.Session.Bindings, () => { },
            new Slider("Frame limit", 0, 360, () => 150, _ => { }, "0"),
            new UserConfig())
        { NoDiskWrites = true, ModFolders = host.Modding.EnabledModFolders };
        host.Player.SetUiMode(Data.Ui.UiMode.Meitou);
        int n = 0;
        void Shot(string name, int tab, Action? setup = null)
        {
            menu.ShowGraphicsTab(tab);
            setup?.Invoke();
            for (int f = 0; f < 40; f++)   // the menu's open and tab animations settle
            {
                host.FrameRunner.DrawWorld(w, h);
                overlay.Target = target;
                host.CameraSync.UpdateView(w, h);
                if (host.GameOptions.GraphicsStudio is null) host.Player.Draw(overlay, w, h);
                menu.Draw(w, h);
                display.EndFrame();
                Thread.Sleep(10);
            }
            display.Context.Finish();
            string output = Path.Combine(Path.GetDirectoryName(host.WorldOptions.Screenshot!) ?? "",
                $"{Path.GetFileNameWithoutExtension(host.WorldOptions.Screenshot!)}-settings-{++n}-{name}.png");
            FramebufferCapture.SavePng(display.Context, target, output, w, h);
            Console.WriteLine($"saved     {Path.GetFullPath(output)}");
        }
        // The tabs by name (SettingsMenu.GraphicsPages): a new tab moves no shot.
        int Tab(string name) => Array.IndexOf(SettingsMenu.GraphicsPages, name);
        foreach (var page in SettingsMenu.GraphicsPages) Shot(page.ToLowerInvariant().Replace(" & ", "-").Replace(' ', '-'), Tab(page));
        menu.Grouping.ShowcaseOpen(
            "Shadows", "Indirect light", "Light shafts", "Ambient light", "Tone map and grade", "Draw distances", "Terrain relief", "Water");
        Shot("lighting-open", Tab("Lighting"));
        Shot("colour-open", Tab("Colour"));
        Shot("objects-open", Tab("Objects"));
        Shot("post-changed", Tab("Post FX"), () =>
        {
            menu.Grouping.ShowcaseOpen("Heat haze");
            menu.ShowcaseSet("Heat haze strength (1 = game)", 0.8f);
        });
        menu.ShowcaseSet("Heat haze strength (1 = game)", 0.5f);
        Shot("preset-changed", Tab("Colour"), () =>
        {
            // The showcase writes no file: the look with the heat haze set above is saved in the menu's list alone, then changed.
            menu.LookPresets.SaveLook("Dry heat");
            menu.ShowcaseSet("Night grading strength (0 = game)", 0.8f);
        });
        Shot("preset-list", Tab("Colour"), menu.LookBar.ShowcaseOpenLooks);
        Shot("save-as", Tab("Colour"), menu.LookBar.ShowcaseNaming);
        Shot("low-quality", Tab("Lighting"), () => menu.Tiers.ShowcaseTier(QualityTiers.LowPreset));
        Shot("faithful", Tab("Lighting"), () => { menu.Tiers.ShowcaseTier(QualityTiers.HighPreset); menu.LookPresets.ShowcaseFaithful(true); });
        Shot("faithful-objects", Tab("Objects"));
        Shot("faithful-changed", Tab("Lighting"), () => menu.ShowcaseSwitch("Ambient occlusion", true));
        Shot("faithful-preset", Tab("Lighting"), () => menu.LookPresets.SaveLook("Bare bones"));
        Shot("faithful-list", Tab("Lighting"), menu.LookBar.ShowcaseOpenLooks);
        menu.LookPresets.ShowcaseFaithful(false);
        // The world in every look, without the menu (the temporal upscaler's history settles first).
        for (int i = 0; i < menu.LookPresets.ShowcaseLookCount; i++)
        {
            string name = menu.LookPresets.ShowcaseLook(i);
            for (int f = 0; f < Math.Max(host.Gpu.Post!.WarmupFrames, 8); f++)
            {
                host.FrameRunner.DrawWorld(w, h);
                display.EndFrame();
            }

            host.FrameRunner.DrawWorld(w, h);
            display.EndFrame();
            display.Context.Finish();
            string output = Path.Combine(Path.GetDirectoryName(host.WorldOptions.Screenshot!) ?? "",
                $"{Path.GetFileNameWithoutExtension(host.WorldOptions.Screenshot!)}-look-{i}-{name.Replace(' ', '-').ToLowerInvariant()}.png");
            FramebufferCapture.SavePng(display.Context, target, output, w, h);
            Console.WriteLine($"saved     {Path.GetFullPath(output)}");
        }
    }
}