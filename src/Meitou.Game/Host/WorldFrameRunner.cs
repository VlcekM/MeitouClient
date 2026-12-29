using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Profiling;

namespace Meitou.Game.Host;

/// <summary>
/// Drives each world frame (mod graphics overrides, clocks, per-frame effects, tick-ahead overlap), the host's steps between the world's ticks, and
/// decides dynamic tick-ahead.
/// </summary>
sealed class WorldFrameRunner(GameHost host)
{
    #region Frame

    /// <summary>
    /// Draws one frame of the world with the mods' overrides of the look settings laid over the options for the time of the draw alone
    /// (docs/modding.md "Graphics overrides").
    /// </summary>
    internal void DrawWorld(int width, int height)
    {
        host.Modding.ApplyGraphicsOverrides();
        try
        {
            DrawWorldFrame(width, height);
        }
        finally
        {
            host.Modding.RestoreGraphicsOverrides();
        }
    }

    /// <summary>
    /// The frame behind the Faithful title (<see cref="SceneTransitions.TitleHidesWorld"/>), which draws none of the world: only the custom start's
    /// preview character on its stage, finished as a world frame's, with the mods' overrides of the look settings laid over the options.
    /// </summary>
    internal void DrawTitleStage(int width, int height)
    {
        host.Modding.ApplyGraphicsOverrides();
        try
        {
            SyncPreviewLook();
            host.CustomStartPreview.SyncFrame();

            // A load started from the title draws nothing until its world is in.
            if (host.Transitions.ActiveSceneLoad is null) host.CustomStartPreview.DrawAlone(width, height, host.Camera.FieldOfView);
        }
        finally
        {
            host.Modding.RestoreGraphicsOverrides();
        }
    }

    /// <summary>
    /// The world frame's animation time (particles, water, wet surfaces) in <see cref="WorldFrame.Draw"/>'s 1/600 s units, and the wet surfaces'
    /// seconds set from it: game time, so still while paused and faster at higher speeds, as the original's effect clock (dt × speed, 0 paused).
    /// Reads <see cref="ClientSession.ShownGameSeconds"/> so motion stays smooth at display frame rate on both local worlds and replicas. Both hosts'
    /// world frames read it.
    /// </summary>
    internal float ShownGameTime()
    {
        double shownSeconds = host.Session.ShownGameSeconds;

        if (host.Gpu?.Surfaces is { } wetSurfaces) wetSurfaces.Seconds = (float)(shownSeconds % 4096);

        return (float)(shownSeconds / 600 % 1e4);
    }

    /// <summary>
    /// The time of day at the shown game time (<see cref="ClientSession.ShownHourOfDay"/>): keeps the sun and its traced shadows advancing smoothly at
    /// display frame rate on both local worlds and replicas. Both hosts read it.
    /// </summary>
    internal float ShownHourOfDay() => (float)host.Session.ShownHourOfDay;

    /// <summary>
    /// Draws one frame of the world: the title's, the character editor's scene, or the world with its clocks and per-frame effects.
    /// </summary>
    void DrawWorldFrame(int width, int height)
    {
        SyncPreviewLook();
        if (!host.Player.CharacterEditor.EditorOpen) host.CharacterEditor.Bar.ClearEditorBar();

        // The custom start preview: the title's and the editor's frames here, the world's in PrepareWorldFrame (after its stage is let go).
        if (host.TitleScreen.TitleVisible || host.Player.CharacterEditor.EditorOpen) host.CustomStartPreview.SyncFrame();

        if (host.TitleScreen.TitleVisible)
        {
            host.Interiors.ClearSurfaceHide();
            host.TitleScreen.DrawTitleWorld(width, height);
            return;
        }
        if (host.Player.CharacterEditor.EditorOpen)
        {
            host.Modding.UpdateModsEditorFrame();
            host.Interiors.ClearSurfaceHide();
            host.CharacterEditor.Bar.DrawEditorScene(width, height);
            return;
        }

        if (host.Gpu.Characters is { StageRequest: not null } staged) staged.StageRequest = null;
        host.CharacterEditor.ClearEditorStage();

        PrepareWorldFrame(width / (float)Math.Max(height, 1));
        host.Interiors.UpdateInteriorView();
        DrawFrame(width, height);
    }

    /// <summary>
    /// A world frame's clocks and per-frame effects, before its draw; the Metal loop, which draws the world itself, calls it too (it updates the
    /// interior view earlier in its frame).
    /// </summary>
    internal void PrepareWorldFrame(float aspect)
    {
        host.SyncReplicaEpoch();
        SyncAutoSlowshift();
        FeedFrameClocks();
        UpdateFrameEffects(aspect);
        Scenarios.GraphicsStudio.UpdateFrame(host);
        host.FactionDyePreview.SyncFrame();
        host.CustomStartPreview.SyncFrame();
    }

    /// <summary>
    /// Syncs <see cref="WorldSession.AutoSlowshift"/> with <see cref="UserConfig.Downshift"/> for local interactive play (never on dedicated
    /// servers, benches or duels).
    /// </summary>
    internal void SyncAutoSlowshift()
    {
        if (host.Session is WorldSession local)
        {
            local.AutoSlowshift = host.Config.Downshift && host.GameOptions.Listen is null && host.GameOptions.PlayBench is null
                && !host.Duel.IsDuel;
        }
    }

    /// <summary>
    /// The stage and the portraits finished as the world is (a change of the options redraws the portraits). Shared by Vulkan and Metal.
    /// </summary>
    internal void SyncPreviewLook()
    {
        if (host.Gpu.Characters is not { } previews) return;

        previews.Look = PreviewLook.Of(host.WorldOptions.Post);
        if (host.Player is null) return;

        previews.SquadPortraitDistanceScale = host.Player.NativeMeitouHud
            && string.Equals(host.Player.HudComposer?.Config?.HudSquadPortraitEdge, "overflow", StringComparison.OrdinalIgnoreCase)
            ? 1.28f : 1f;
        host.Player.PortraitBar.PortraitSize = CharacterRenderer.PortraitSizeFor(previews.Look);
        host.ItemIconFiles.SyncIconLook();
    }

    /// <summary>
    /// Hands the renderers and the sim's sight this frame's times: the foliage sway, the heat haze, the interior lamps and the weather's time bases
    /// (a <c>--no-gpu</c> run's weather too).
    /// </summary>
    internal void FeedFrameClocks()
    {
        double seconds = host.EffectSeconds;
        if (host.Gpu?.Foliage is { } foliage && host.WorldOptions.Screenshot is null) foliage.SwaySeconds = seconds;

        // Smooth visual game hours since the start (WaveWorks wind waves, shore breakers, underwater waves, water ripples, laid foam, buoyancy,
        // heat haze, stars): stops while paused, decoupled from both local and server ticks.
        if (host.Gpu is { } gpu) gpu.GameHours = host.Session.ShownHoursSinceStart;

        // The sim's sight counts the interior lamps the renderer shows (the interiorlamps switch), and pulsing lamps follow the visual game clock.
        if (host.ActiveLamps is { } lamps)
        {
            host.Session.InteriorLampsAllDay = lamps.InteriorAllDay;
            lamps.EffectSeconds = host.Session.ShownGameSeconds;
        }
        else
        {
            host.Session.InteriorLampsAllDay = host.WorldOptions.InteriorLamps;
        }

        // The weather's three time bases: the game day and time of day (both from ShownTotalHours so midnight never jumps back), the game speed (the
        // last non-zero one while paused) and the paused flag.
        if (host.ActiveWeather is { } weather)
        {
            var sim = host.Session.Simulation;
            weather.Day = (int)host.Session.ShownDay;
            weather.Paused = sim.IsPaused || host.Transitions.SkyArrival is not null;
            weather.GameSpeed = (float)(sim.Speed > 0 ? sim.Speed : sim.LastNonZeroSpeed);
        }
    }

    /// <summary>
    /// The per-frame effects before the draw, each lapped on the profiler: blood marks, the mods' hits, birds, then the weather source.
    /// </summary>
    void UpdateFrameEffects(float aspect)
    {
        // The profiler: the host's frame so far, then the blood marks apart from the terrain's update.
        StageClock.Lap(StageClock.Host);
        host.BloodDecals.UpdateBlood();
        host.Trails.UpdateTrails();
        host.Wakes.UpdateWakes();
        host.GrassBenders.UpdateGrassBenders();
        host.Splashes.UpdateSplashes(aspect);
        host.Modding.UpdateModsFrame();
        StageClock.Lap(StageClock.Blood, "blood marks");

        host.Birds.UpdateBirds(aspect);
        StageClock.Lap(StageClock.Birds, "birds");

        host.WeatherFeed.UpdateWeatherSource();
    }

    /// <summary>
    /// Draws the world at the shown game time, overlapping the next world tick when <see cref="TickAhead"/>.
    /// </summary>
    void DrawFrame(int width, int height)
    {
        float gameTime = ShownGameTime();
        float hour = ShownHourOfDay();

        // The next world tick runs on its own thread while the world is drawn from the shown snapshots (docs/simulation.md "Tick ahead"): from here
        // to the join nothing the renderer calls back may touch the world, only the session's snapshots.
        if (TickAhead) host.Session.BeginTickAhead();
        try
        {
            WorldFrame.Draw(
                host.Gpu, host.Scene, host.Camera, host.Render, width, height, host.PhotoHour ?? host.Transitions.PresentationHour ?? hour, gameTime,
                host.WorldOptions.FogDistance, weatherHour: hour);
        }
        finally
        {
            JoinTickAhead();
        }

        if (TickAhead) host.News.NoteAheadTick();
    }

    /// <summary>
    /// Waits for the ticks run ahead, counting the wait as the simulation's time: left to the next lap it would show as the interface's.
    /// </summary>
    internal void JoinTickAhead()
    {
        StageClock.Lap(StageClock.Ui, "world end", gpuTimestamp: false);
        host.Session.EndTickAhead();
        StageClock.Lap(StageClock.Sim, "tick wait", gpuTimestamp: false);
    }

    #endregion

    #region Between ticks

    /// <summary>
    /// After the frame's ticks, what the host does between them (the Vulkan and <c>--no-gpu</c> loops): the world's notices, the saves and loads,
    /// a new game or the main menu, the next stage of a scene load, the navmesh streaming and the player's buildings.
    /// </summary>
    internal void StepBetweenTicks(double frameDt)
    {
        StepSessionRequests(frameDt);
        host.Transitions.StepSceneLoad();   // a server joined or left in this process swaps its session under a scene load
        host.Replays.StepFrame();

        host.AnimSeconds += frameDt;
        host.AnimClock = true;
        host.NavStreamer.UpdateNav();
    }

    /// <summary>
    /// Process notices and session requests between ticks on every backend. A replica can send feedback and leave the server.
    /// </summary>
    internal void StepSessionRequests(double frameDt)
    {
        if (host.Servers.LeavesServerMods()) return;   // before a save the player picked could load with a server's mods

        host.SyncReplicaEpoch();
        host.SyncGearDyeMode();
        host.News.Pump();
        host.FeedbackCapture.HandleFeedback();   // a replica sends feedback too, the server's save with it

        // Saves, loads and new games are the host's: a replica or replay has no world of its own to save or swap; its main menu leaves it.
        if (host.Session.HasWorld && host.Replica is null)
        {
            host.Saves.HandleSaves(frameDt);   // a quicksave or quickload asked for by a key, the autosave: between ticks, none in flight
            host.NewGame.HandleNewGame();
        }

        host.NewGame.HandleMainMenu();
        host.Servers.Step();
    }

    #endregion

    #region Tick ahead

    /// <summary>
    /// Meitou's dynamic tick ahead (engine choice): on once a world tick takes <see cref="AheadOnMs"/> (smoothed, times the game speed when above
    /// 1x: a frame at 5x runs that many more ticks), off again under <see cref="AheadOffMs"/>, so a quiet world keeps the game's input delay and a
    /// big fight or crowd overlaps; a tick run ahead is slower (it shares the cores with the draw), hence the gap.
    /// </summary>
    const double AheadOnMs = 4, AheadOffMs = 2;

    /// <summary>
    /// A world tick took long enough for the dynamic tick ahead (<see cref="AheadOnMs"/>, off again under <see cref="AheadOffMs"/>).
    /// </summary>
    bool _worldBusy;

    /// <summary>
    /// This frame's world draw overlaps the next world tick (set by the interactive loop; never in stills, the duel, recorded flights or the
    /// play benchmark).
    /// </summary>
    internal bool TickAhead;

    /// <summary>
    /// Whether the next frame's draw should overlap a world tick, by <see cref="UserConfig.TickAhead"/>.
    /// </summary>
    internal bool TickAheadWanted() => host.Config.TickAhead switch
    {
        TickAheadMode.Always => true,
        TickAheadMode.Dynamic => _worldBusy = SpeedTickMs() >= (_worldBusy ? AheadOffMs : AheadOnMs),
        _ => false,
    };

    /// <summary>
    /// The smoothed world tick's ms times the game speed (at least 1x), what the dynamic tick ahead weighs: the ticks a frame runs grow with the
    /// speed.
    /// </summary>
    double SpeedTickMs() => host.Session.TickMs * Math.Max(1.0, host.Session.Simulation.Speed);

    #endregion
}
