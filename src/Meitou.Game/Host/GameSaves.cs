using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Settings;
using Meitou.Game.Title;
using Meitou.Game.Tutorials;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Host;

/// <summary>
/// Quicksave (F5) and quickload (F9), docs/simulation.md "Saves". The key only sets a request (a control tick runs inside
/// <c>WorldSession.Advance</c>). The frame loop takes the request right after <c>Advance</c> returns, when no world tick is in flight. A save
/// captures the world on the frame thread and finalizes and writes the detached records on a worker. A load reads on a worker and swaps in the
/// new world between ticks. Meitou's quicksave slot is <c>%LOCALAPPDATA%\Meitou\save\quicksave</c> (<see cref="QuickSave"/>).
/// </summary>
sealed class GameSaves(GameHost host)
{
    #region Requests

    /// <summary>
    /// Requests for a quicksave and a quickload (F5, F9), taken by <see cref="HandleSaves"/> on the next frame.
    /// </summary>
    internal bool QuickSaveRequested, QuickLoadRequested;
    /// <summary>
    /// The autosave (docs/formats/save.md "Autosave"): real seconds run unpaused since the last one.
    /// </summary>
    double _autosaveSeconds;
    /// <summary>
    /// An autosave announced this frame, written the next.
    /// </summary>
    bool _autosaveDue;
    /// <summary>
    /// A request to save into a chosen save folder, taken by <see cref="HandleSaves"/>; ReadingFolder is the folder a load or an import reads.
    /// </summary>
    internal string? SaveRequestedFolder, ReadingFolder;
    /// <summary>
    /// A feedback save a server's player asked for (<see cref="Multiplayer.ServerHostActions.FeedbackSave"/>), taken by <see cref="HandleSaves"/>:
    /// written into Folder as the form's own feedback save is; Written gets the write, or null when the world could not be saved.
    /// </summary>
    internal (string Folder, Action<Task?> Written)? FeedbackSaveRequested;
    /// <summary>
    /// A save a server's host asked for from its host menu (<see cref="Multiplayer.ServerHostActions"/>), taken by <see cref="HandleSaves"/>: written
    /// into Folder as any save is; Written gets the write (true once the save is on disk), or null when nothing was written.
    /// </summary>
    internal (string Folder, Action<Task<bool>?> Written)? HostSaveRequested;
    /// <summary>
    /// A request to load a chosen save folder, taken by <see cref="HandleSaves"/>, with the load window's "Reset squad positions" tick.
    /// </summary>
    internal (string Folder, bool ResetSquads)? LoadRequested;
    /// <summary>
    /// A request to import a save folder into a new world with the given options, taken by <see cref="HandleSaves"/>.
    /// </summary>
    internal (string Folder, ImportOptions Options)? ImportRequested;

    /// <summary>
    /// How many seconds before a scheduled autosave a dedicated server begins preparing <see cref="PreparedBase"/> on a worker rather than holding a
    /// duplicate save tree in Gen2 between saves.
    /// </summary>
    const double ServerPrepareLeadSeconds = 15;

    /// <summary>
    /// Once per frame, between ticks: the notices of the write worker, the requests of the keys, the autosave, a finished read. <paramref
    /// name="realDt"/>: the frame's real seconds. The feedback form's send is stepped by the loops themselves, a replica's too.
    /// </summary>
    internal void HandleSaves(double realDt)
    {
        TakeSaveNotices();
        PrintSavedLog();
        PlayTime.Advance(realDt);
        Autosave(realDt);
        if (!Busy() && QuickSaveRequested && !WaitForServerBase())
        {
            QuickSaveRequested = false;
            QuickSaveNow();
        }
        if (QuickLoadRequested)
        {
            QuickLoadRequested = false;
            BeginQuickLoad();
        }
        if (!Busy() && SaveRequestedFolder is { } to && !WaitForServerBase())
        {
            SaveRequestedFolder = null;
            QuickSaveNow(to);
        }
        if (!Busy() && FeedbackSaveRequested is { } feedback && !WaitForServerBase())
        {
            FeedbackSaveRequested = null;
            feedback.Written(QuickSaveNow(feedback.Folder, feedback: true));
        }
        if (!Busy() && HostSaveRequested is { } hosted && !WaitForServerBase())
        {
            HostSaveRequested = null;
            hosted.Written(QuickSaveNow(hosted.Folder));
        }
        if (LoadRequested is { } load)
        {
            LoadRequested = null;
            BeginQuickLoad(load.Folder, load.ResetSquads);
        }
        if (ImportRequested is { } import)
        {
            ImportRequested = null;
            BeginImport(import.Folder, import.Options);
        }

        // Once the loading screen is gone: a large save's copy is seconds of a worker, which the warm-up wants (nothing saves under the screen). Not
        // while a save is written either (no save starts then): the copy and the write would hold their memory and the cores at once.
        if (PreparedBase is null && ShouldPrepareBase())
            StartPreparedBase();
    }

    /// <summary>
    /// On dedicated servers, ensures <see cref="PreparedBase"/> is built asynchronously on a worker before running a save capture on the tick thread;
    /// returns true while the request should stay queued waiting for the worker to finish.
    /// </summary>
    bool WaitForServerBase()
    {
        if (!host.GameOptions.Server || Busy() || !SavesAvailable(out _) || !host.LocalSession.World.Player.Exists) return false;

        if (PreparedBase is not null && !ReferenceEquals(_preparedFor, LoadedSave)) PreparedBase = null;
        if (PreparedBase is null) StartPreparedBase();

        return !PreparedBase!.IsCompleted;
    }

    /// <summary>
    /// Whether <see cref="PreparedBase"/> should be started ahead of time now. Dedicated servers only pre-clone shortly before a scheduled autosave
    /// (or on demand when a save is requested) so a second full save tree is not retained in Gen2 continuously.
    /// </summary>
    bool ShouldPrepareBase()
    {
        if (Busy() || host.Transitions.Warming || host.Transitions.ActiveSceneLoad is not null || !SavesAvailable(out _)
            || !host.LocalSession.World.Player.Exists)
            return false;

        if (!host.GameOptions.Server) return true;

        return Gameplay.AutoSave && !host.Session.Simulation.IsPaused
            && _autosaveSeconds >= Math.Max(0, Gameplay.AutoSaveMinutes * 60 - ServerPrepareLeadSeconds);
    }

    /// <summary>
    /// Starts cloning the loaded save and pre-building visited zone files on a background worker into <see cref="PreparedBase"/>.
    /// </summary>
    void StartPreparedBase()
    {
        var (data, from, options) = (host.PopData!, LoadedSave, CaptureOptions());
        var visited = host.LocalSession.World.VisitedZones.ToArray();
        (PreparedBase, _preparedFor) = (Task.Run(() => SaveCapture.PrepareBase(data, from, options, visited)), from);
    }

    /// <summary>
    /// The original's autosave (<c>FUN_14047be70</c>, docs/formats/save.md "Autosave"): while <c>Auto save</c> is on and nothing loads, real time run
    /// unpaused adds up; past <c>Auto save time (minutes)</c> it shows "Autosaving..." and the next frame writes the slot after the last one,
    /// <c>autosave0</c> to <c>autosave2</c> in turn.
    /// </summary>
    void Autosave(double realDt)
    {
        if (host.GameOptions.Benchmark is not null) return;   // the launcher benchmark: none during the run

        if (_autosaveDue)
        {
            if (Busy() || WaitForServerBase()) return;

            _autosaveDue = false;
            host.Config.AutosaveIndex = (host.Config.AutosaveIndex + 1) % QuickSave.AutosaveSlots;
            KeepSaveMarks();
            QuickSaveNow(QuickSave.AutosaveFolder(host.Config.AutosaveIndex));
            return;
        }
        if (!Gameplay.AutoSave || host.Transitions.Covered || host.Session.Simulation.IsPaused || !SavesAvailable(out _) || !host.LocalSession.World.Player.Exists)
            return;
        _autosaveSeconds += realDt;
        if (_autosaveSeconds < Gameplay.AutoSaveMinutes * 60 || Busy() || RequestPending) return;
        _autosaveSeconds = 0;
        _autosaveDue = true;
        host.Player.Notice("Autosaving...");
    }

    /// <summary>
    /// Whether this run has a game to save and load: the population (so not <c>--no-population</c> or the sandbox).
    /// </summary>
    internal bool SavesAvailable(out string reason)
    {
        if (host.Replays.InReplay)
        {
            reason = Loc.Tr("Exit Replay Mode first to save or load.");
            return false;
        }

        if (host.Replica is not null)
        {
            reason = Replica.ReplicaRefusals.HostOnly();
            return false;
        }

        reason = host.PopData is null || host.Population is null || host.Battle.IsFlat
            ? "No game to save or load here (needs the town population)" : "";
        return reason.Length == 0;
    }

    /// <summary>
    /// Whether a save's write is still running or the host is covered (<see cref="SceneTransitions.Covered"/>).
    /// </summary>
    internal bool Busy() => SaveWrite is { IsCompleted: false } || host.Transitions.Covered;

    /// <summary>
    /// Whether a save, a load or an import is asked for and not yet taken by <see cref="HandleSaves"/>, which runs only the first of a frame's (the
    /// others find it <see cref="Busy"/>): a request is refused while one is pending rather than accepted and then dropped.
    /// </summary>
    internal bool RequestPending => QuickSaveRequested || QuickLoadRequested || _autosaveDue || SaveRequestedFolder is not null
        || FeedbackSaveRequested is not null || HostSaveRequested is not null || LoadRequested is not null || ImportRequested is not null;

    #endregion

    #region Saving

    /// <summary>
    /// The save the game in play came from or was last written to: the load window cannot delete it.
    /// </summary>
    internal string? SaveInUse;
    /// <summary>
    /// The real time played in the world in play, written into every save.
    /// </summary>
    internal readonly PlayTimeClock PlayTime = new(host);
    /// <summary>
    /// The write worker of the last save: a save or a load waits while it runs (<see cref="Busy"/>).
    /// </summary>
    internal Task? SaveWrite;
    /// <summary>
    /// Results of the write worker, shown on the next frame (the HUD is drawn by the main thread only); a written save names its folder.
    /// </summary>
    readonly ConcurrentQueue<(string Text, bool Error, string? Written)> _saveNotices = [];
    /// <summary>
    /// The names of the load order's data files a capture records, read from the install once.
    /// </summary>
    IReadOnlyList<string>? _saveDataFiles;
    /// <summary>
    /// The save a capture starts from (a copy of the loaded one, or a new one from the data). It is made ahead on a worker because it holds no live
    /// state. Stale after loading a different save.
    /// </summary>
    internal Task<SaveBuilder>? PreparedBase;
    /// <summary>
    /// The loaded save <see cref="PreparedBase"/> was made for: a base made for another is stale.
    /// </summary>
    LoadedSave? _preparedFor;
    /// <summary>
    /// The captures made so far, mixed into each capture's seed.
    /// </summary>
    int _captures;

    /// <summary>
    /// True while a live GPU frame loop can satisfy <see cref="SaveScreenshotRequested"/>; false in headless runs without a renderer.
    /// </summary>
    internal bool ScreenshotCaptureAvailable { get; set; }

    /// <summary>
    /// True when a newly started save wants the current rendered frame as its preview screenshot (<see cref="SaveFolder.ScreenshotName"/>).
    /// </summary>
    internal bool SaveScreenshotRequested { get; private set; }

    /// <summary>
    /// Pending PNG screenshot encoding for the save currently awaiting a frame readback; null when none is pending.
    /// </summary>
    TaskCompletionSource<byte[]?>? _pendingScreenshot;

    /// <summary>
    /// The options of a capture: the load order's data files, the town placements and levels, a seed new for each capture, the strategy
    /// camera's view.
    /// </summary>
    SaveCaptureOptions CaptureOptions()
    {
        _saveDataFiles ??= [.. LoadOrder.FromInstall(host.Install).Entries.Select(e => e.Name)];
        // The strategy camera's view (in free flight: where it was left), as the original saves its camera rig.
        var view = host.Session.Camera.Strategy;
        return new SaveCaptureOptions
        {
            DataFiles = _saveDataFiles,
            Placements = host.TownPlacements,
            Levels = host.SaveLevels,
            Seed = host.LocalSession.World.Seed ^ (ulong)++_captures << 20,
            View = new SavedView(view.Pivot, view.Yaw, view.Pitch, view.Distance),
            HandlesWritten = host.BloodDecals.NoteHandles,
            GroundPoses = host.GroundItemSync.DrawnPose,
        };
    }

    /// <summary>
    /// Saves the world: the write (<see cref="SaveWrite"/>; true once the save is on disk), or null when nothing is written (the notice says why). A
    /// <paramref name="feedback"/> save (into a temporary folder for the feedback report) leaves the save in use alone, shows no notice, hides the
    /// players' identities (<see cref="SaveIdentities.Hide"/>) and fails its write task.
    /// </summary>
    internal Task<bool>? QuickSaveNow(string? destination = null, bool feedback = false)
    {
        if (!SavesAvailable(out string reason))
        {
            host.Player.Notice(reason, true);
            return null;
        }
        host.LocalSession.SettleAhead();   // a tick run ahead counts as run: the saved world and its clock agree
        var world = host.LocalSession.World;
        if (!world.Player.Exists)
        {
            host.Player.Notice("Nothing to save: no player squad (start a new game)", true);
            return null;
        }
        if (Busy())
        {
            host.Player.Notice("Save or load still in progress", true);
            return null;
        }
        var watch = Stopwatch.StartNew();
        PendingCapture pending;
        bool ahead = PreparedBaseReady();
        try
        {
            pending = CaptureSave(world, ahead);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"save      capture failed: {e}");
            host.Player.Notice(Loc.Tr("Save failed: {1}", e.Message), true);
            return null;
        }
        double captureMs = watch.Elapsed.TotalMilliseconds;
        string folder = destination ?? QuickSave.Folder();
        if (!feedback) SaveInUse = folder;

        Task<byte[]?>? screenshotTask = null;
        if (!feedback && ScreenshotCaptureAvailable)
        {
            _pendingScreenshot?.TrySetResult(null);
            _pendingScreenshot = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            SaveScreenshotRequested = true;
            screenshotTask = _pendingScreenshot.Task;
        }

        var write = Task.Run(() => WriteSave(pending, folder, captureMs, ahead, feedback, screenshotTask));
        SaveWrite = write;
        return write;
    }

    /// <summary>
    /// Whether the capture can start from <see cref="PreparedBase"/>: one made for the loaded save, made without error. One still being made is
    /// waited for: it has the head start over a base made on the spot, which would copy the same save again on this thread.
    /// </summary>
    bool PreparedBaseReady()
    {
        if (PreparedBase is not { } prepared || !ReferenceEquals(_preparedFor, LoadedSave)) return false;

        try
        {
            prepared.Wait();
        }
        catch (AggregateException)
        {
            /* a failed base is made on the spot */
        }

        return prepared.IsCompletedSuccessfully;
    }

    /// <summary>
    /// Receives the captured framebuffer pixels for a pending save preview screenshot, downscales to a compact 16:9 thumbnail, and encodes as PNG
    /// on a background worker.
    /// </summary>
    internal void CompleteSaveScreenshot(byte[]? rgba, int width, int height)
    {
        SaveScreenshotRequested = false;
        var tcs = _pendingScreenshot;
        _pendingScreenshot = null;
        if (tcs is null) return;

        if (rgba is null || width <= 0 || height <= 0)
        {
            tcs.TrySetResult(null);
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                tcs.TrySetResult(EncodePreviewPng(rgba, width, height));
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        });
    }

    /// <summary>
    /// Downscales <paramref name="rgba"/> (top-down RGBA8) to fit within 640×360 preserving aspect ratio and encodes it as an opaque PNG.
    /// </summary>
    internal static byte[] EncodePreviewPng(byte[] rgba, int width, int height)
    {
        const int maxWidth = 640, maxHeight = 360;
        float scale = MathF.Min(1f, MathF.Min((float)maxWidth / width, (float)maxHeight / height));
        int outW = Math.Max(1, (int)MathF.Round(width * scale));
        int outH = Math.Max(1, (int)MathF.Round(height * scale));
        var dst = new byte[outW * outH * 4];

        float stepX = (float)width / outW;
        float stepY = (float)height / outH;
        for (int y = 0; y < outH; y++)
        {
            int sy0 = Math.Clamp((int)(y * stepY), 0, height - 1);
            int sy1 = Math.Clamp((int)MathF.Ceiling((y + 1) * stepY), sy0 + 1, height);
            for (int x = 0; x < outW; x++)
            {
                int sx0 = Math.Clamp((int)(x * stepX), 0, width - 1);
                int sx1 = Math.Clamp((int)MathF.Ceiling((x + 1) * stepX), sx0 + 1, width);
                long r = 0, g = 0, b = 0;
                int count = 0;
                for (int sy = sy0; sy < sy1; sy++)
                {
                    int row = sy * width * 4;
                    for (int sx = sx0; sx < sx1; sx++)
                    {
                        int p = row + sx * 4;
                        r += rgba[p];
                        g += rgba[p + 1];
                        b += rgba[p + 2];
                        count++;
                    }
                }

                int o = (y * outW + x) * 4;
                dst[o] = (byte)(r / Math.Max(1, count));
                dst[o + 1] = (byte)(g / Math.Max(1, count));
                dst[o + 2] = (byte)(b / Math.Max(1, count));
                dst[o + 3] = 255;
            }
        }

        using var ms = new MemoryStream();
        Data.Textures.PngWriter.Write(ms, outW, outH, dst);
        return ms.ToArray();
    }

    /// <summary>
    /// Captures the live world and the host state on the frame thread, leaving file finalization to the worker. A server's capture is only begun
    /// here: what its last part reads of the world is frozen, and the worker finishes it (<see cref="PendingCapture"/>), so the tick thread
    /// pauses for the first part alone; any other capture is finished here, as it always was.
    /// </summary>
    PendingCapture CaptureSave(World world, bool ahead)
    {
        var clock = host.Session.Clock;
        var prepared = ahead ? PreparedBase!.Result : null;
        PreparedBase = null;   // used, or stale
        var pending = SaveCapture.BeginState(world, host.PopData!, new SaveClock((int)clock.Day, clock.Hour, clock.Minute),
            LoadedSave, CaptureOptions(), prepared);
        var game = pending.Game;
        if (world.Settings.Server is null) pending.Finish();

        Difficulty.Write(game.Camera);
        game.Camera.MeitouVersion = BuildVersion.Tag;
        game.Camera.PlaySeconds = PlayTime.Seconds;
        WriteWeather(game, (int)clock.Day, clock.HourOfDay);
        host.BloodDecals.WriteDecals(game);
        host.BloodDecals.WriteWeaponBlood(game);
        host.Player.BiomeBanner.WriteBiome(game.Camera);
        host.Modding.CaptureModData(world, game);
        host.LevelEditorHost.WriteLevelEdits(game);
        return pending;
    }

    /// <summary>
    /// Finalizes the captured records, attaches the preview screenshot when ready, writes the save and queues its result for the frame thread; whether
    /// the save was written.
    /// </summary>
    bool WriteSave(PendingCapture pending, string folder, double captureMs, bool ahead, bool feedback, Task<byte[]?>? screenshotTask)
    {
        try
        {
            var written = Stopwatch.StartNew();
            var game = pending.IsFinished ? pending.Game : pending.Finish();
            game.UpdateDerived();
            if (screenshotTask is not null && screenshotTask.Wait(1500) && screenshotTask.Result is { Length: > 0 } png)
                game.Screenshot = png;
            if (feedback) SaveIdentities.Hide(game);   // a report is public: who plays is the host's and the admins' to know
            game.Write(folder);
            Console.WriteLine($"save      {folder}: captured in {captureMs:0.0} ms{(ahead ? "" : " (the base made on the spot)")}, "
                + $"written in {written.ElapsedMilliseconds} ms");
            if (!feedback) _saveNotices.Enqueue(("Saved", false, folder));
            return true;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"save      write failed: {e}");
            if (feedback) throw;

            _saveNotices.Enqueue((Loc.Tr("Save failed: {1}", e.Message), true, null));
            return false;
        }
    }

    /// <summary>
    /// Shows the write worker's notices; a save written becomes the one Continue loads, as every save request that succeeds writes <c>continue=</c>
    /// (<c>FUN_14047c310</c>: the Save window, the quicksave and the autosave alike).
    /// </summary>
    void TakeSaveNotices()
    {
        while (_saveNotices.TryDequeue(out var notice))
        {
            host.Player.Notice(notice.Text, notice.Error);
            if (notice.Written is not { } folder) continue;

            host.Config.ContinueSave = folder;
            KeepSaveMarks();
            host.Modding.TellSaveWritten(folder);
        }
    }

    /// <summary>
    /// Writes which save was written last to the settings file; a hosted server writes nothing else there (<see cref="UserConfig.SaveHostedMarks"/>).
    /// </summary>
    void KeepSaveMarks()
    {
        if (host.GameOptions.StopWithHost) host.Config.SaveHostedMarks();
        else host.Config.Save();
    }

    /// <summary>
    /// The save's NPC platoons made since the last call (one line each), to the log.
    /// </summary>
    internal void PrintSavedLog()
    {
        if (host.LocalSession.World.Saved is { } saved)
            foreach (var line in saved.TakeLog()) Console.WriteLine($"saved     {line}");
    }

    /// <summary>
    /// The regions' weather into the save's BIOMES record, and the CAMERA's sky transition as finished at the current sky (docs/formats/save.md
    /// "BIOMES", "CAMERA"): the loader snaps the sky to the camera region's weather, so a transition in progress is not carried.
    /// </summary>
    void WriteWeather(SaveGame game, int day, double hour)
    {
        if (host.ActiveWeather is not { } weather || game.Biomes is not { } biomes || weather.World.ForcedWeather is not null) return;
        SaveWeather.Write(biomes, weather.World.Snapshot(), new WeatherTime(day, hour), host.PopData?.Db);
        var camera = game.Camera;
        var state = weather.State;
        camera.SkyUpdating = false;
        camera.SkyUpdateTotalTime = WeatherWorld.SkyTransitionSeconds;
        camera.SkyUpdateCurrentTime = WeatherWorld.SkyTransitionSeconds;
        camera.SkyAmbientColorMult = state.SkyColourMultiplier;
        camera.SkyCloudsDensity = state.CloudDensity;
    }

    #endregion

    #region Loading

    /// <summary>
    /// What the world was loaded from: the next capture carries the save's records the world does not model through (null for a world that
    /// started new).
    /// </summary>
    internal LoadedSave? LoadedSave;
    /// <summary>
    /// The save folder the world in play was loaded from (null for a world that started new): a hosted server saves its game there when its host
    /// leaves (<see cref="Multiplayer.HostedServerStop"/>).
    /// </summary>
    internal string? LoadedFolder;
    /// <summary>
    /// Counts the worlds the host has had: part of a character's key in the draw list, so a new world's characters never take over the renderer's
    /// per-character state of the old one's.
    /// </summary>
    internal int WorldEpoch;

    /// <summary>
    /// A world that came from no save took the place of the one in play (a new game, the title's world, a server's replica): what was loaded and
    /// saved is forgotten and the world counted.
    /// </summary>
    internal void StartedNew()
    {
        LoadedSave = null;
        LoadedFolder = null;
        PreparedBase = null;
        _autosaveDue = false;
        SaveInUse = null;
        WorldEpoch++;
    }

    /// <summary>
    /// Starts loading a save under the loading screen (<see cref="SceneTransitions"/>): the files are read on a worker, the new world is made, the navmesh
    /// round the player waits. With <paramref name="resetSquads"/> the player's squads start at the saved camera's pivot (<see cref="SquadReset"/>).
    /// </summary>
    void BeginQuickLoad(string? source = null, bool resetSquads = false)
    {
        if (!SavesAvailable(out string reason))
        {
            host.Player.Notice(reason, true);
            return;
        }
        if (Busy())
        {
            host.Player.Notice("Save or load still in progress", true);
            return;
        }
        string folder = source ?? QuickSave.Folder();
        if (!File.Exists(Path.Combine(folder, SaveFolder.QuickSaveName)))
        {
            host.Player.Notice(source is null ? "No quicksave yet (F5 saves)" : "Save is no longer available", true);
            return;
        }
        ReadingFolder = folder;
        Task<SaveGame>? read = null;
        Vector3? resetAt = null;
        string summary = "";
        host.Sound.AudioGameStarts();
        PreparedSystems? prepared = null;
        NavRollback? rollback = null;
        host.Transitions.StartSceneLoad(host.Player.TitleOpen, null,
            SceneTransitions.Stage("read", () => read = Task.Run(() =>
            {
                var save = SaveGame.Load(SaveFolder.Open(folder), ReadArrivalHour);
                if (resetSquads) resetAt = ResetSquads(save);
                return save;
            })),
            SceneTransitions.Stage("systems", () =>
            {
                prepared = PrepareSystems(read!, interactive: true);
                return null;
            }, duringAscent: true),
            // Seed the save's runtime buildings, player towns, ruins, bought houses and terrain patches before loading zones so the initial load hits
            // the on-disk cache with the final BuildingHash and seats characters on the real mesh.
            SceneTransitions.Stage("navmesh", () =>
            {
                var target = resetAt ?? FirstPlayerPosition(read!);
                var task = PrepareSaveNavmesh(read!, prepared!.Data, target, out rollback);
                if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = () => RestoreNavmesh(rollback);
                return task;
            }),
            SceneTransitions.Stage("build", () =>
            {
                if (resetAt is { } at) GroundResetSquads(read!.Result, at);
                return SwapInSave(read!, interactive: true, out summary, prepared: prepared, rollback: rollback);
            }),
            SceneTransitions.Stage("finishing", () =>
            {
                host.Transitions.SettleNewWorld();
                host.Player.FollowSelected();
                FinishLoadNotice(summary);
                PauseAfterLoad();
                SaveInUse = folder;
                return null;
            }));
    }

    /// <summary>
    /// A load's "Reset squad positions" (docs/formats/save.md "Reset squad positions"): the player's squads of <paramref name="save"/> moved to the
    /// saved camera's pivot. Returns the point, or null when the save has no squad to move.
    /// </summary>
    static Vector3? ResetSquads(SaveGame save)
    {
        var squads = SquadReset.PlayerSquads(save);
        if (SquadReset.LoadPoint(save.Camera, squads) is not { } at) return null;

        SquadReset.Move(squads, at);
        return at;
    }

    /// <summary>
    /// Stands the squads a load's reset moved to <paramref name="at"/> on the navmesh layer within reach of its height (the ground, or the floor the
    /// camera looked at), else the lowest.
    /// </summary>
    void GroundResetSquads(SaveGame save, Vector3 at)
    {
        if (host.Nav is not { } nav) return;

        SquadReset.PlaceOnGround(SquadReset.PlayerSquads(save), (x, z) => nav.Walkability.GroundHeight(x, z, at.Y));
    }

    /// <summary>
    /// Imports a save into a new world (docs/formats/save.md "Importing a game"): the save is read on a worker and cut down to what the ticks keep
    /// (<see cref="SaveImport"/>), then loaded as any save is. The difficulty is what the advanced options hold, not the save's.
    /// </summary>
    void BeginImport(string folder, ImportOptions options)
    {
        if (!SavesAvailable(out string reason))
        {
            host.Player.Notice(reason, true);
            return;
        }
        if (Busy())
        {
            host.Player.Notice("Save or load still in progress", true);
            return;
        }
        if (!File.Exists(Path.Combine(folder, SaveFolder.QuickSaveName)))
        {
            host.Player.Notice("Failed to import game: the save is no longer available", true);
            return;
        }
        ReadingFolder = folder;
        var settings = host.Player.AdvancedOptions.NewGameOptions;
        var data = host.LevelEditorHost.ForNextWorld(host.PopData!, save: null);
        Task<SaveGame>? read = null;
        PreparedSystems? prepared = null;
        NavRollback? rollback = null;
        string summary = "";
        host.Sound.AudioGameStarts();
        host.Transitions.StartSceneLoad(host.Player.TitleOpen, null,
            SceneTransitions.Stage("read", () => read = Task.Run(() =>
            {
                var save = SaveGame.Load(SaveFolder.Open(folder), ReadArrivalHour);
                // A save older than 0.90.0 imports without the reset, buildings, research and dead-NPC ticks (the window's rule).
                options = SaveImport.AllowedFor(options, save.Camera.Version);
                var game = SaveImport.Filter(save, options, data, [.. data.Placements], host.SaveLevels);
                if (!host.GameOptions.Server) settings.Write(game.Camera);
                return game;
            })),
            SceneTransitions.Stage("systems", () =>
            {
                prepared = PrepareSystems(read!, interactive: true);
                return null;
            }, duringAscent: true),
            // Seed the imported save's runtime buildings, player towns, ruins, bought houses and terrain patches before loading zones.
            SceneTransitions.Stage("navmesh", () =>
            {
                var target = ImportTarget(read!, options);
                var task = PrepareSaveNavmesh(read!, prepared!.Data, target, out rollback);
                if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = () => RestoreNavmesh(rollback);
                return task;
            }),
            SceneTransitions.Stage("build", () =>
            {
                if ((options & ImportOptions.ResetPositions) != 0 && host.Nav is not null && read!.IsCompletedSuccessfully)
                    SaveImport.PlaceOnGround(read.Result, host.Nav.Walkability.GroundHeight);
                return SwapInSave(read!, interactive: true, out summary,
                    new SaveLoadOptions
                    {
                        Appearances = data.Appearances,
                        ResetRelations = (options & ImportOptions.Relations) == 0,
                        Placements = [.. data.Placements],
                        Levels = host.SaveLevels,
                    },
                    prepared,
                    WorldStartKind.Import, rollback);
            }),
            SceneTransitions.Stage("finishing", () =>
            {
                host.Transitions.SettleNewWorld();
                host.Player.FollowSelected();
                FinishLoadNotice(summary, imported: true);
                PauseAfterLoad();
                return null;
            }));
    }

    /// <summary>
    /// The systems made ahead for the world a save loads into, with its population data and difficulty (<see cref="PrepareSystems"/>).
    /// </summary>
    internal sealed record PreparedSystems(StandardSystemSet Built, PopulationData Data, NewGameSettings Difficulty);

    /// <summary>
    /// Starts the weather of the world just loaded (<see cref="Rendering.Sky.WorldWeather.ForNewWorld"/>) with the regions the save holds
    /// (docs/formats/save.md "BIOMES"), less those written with a weather that had not started yet
    /// (<see cref="Rendering.Sky.WorldWeather.FilterFutureStartTimes"/>); a save without (an old Meitou one, an import) has the schedule rolled from
    /// day 0.
    /// </summary>
    static void StartWeather(Rendering.Sky.WorldWeather weather, SaveGame save, SaveClock clock)
    {
        List<WeatherRegionSnapshot> savedRegions = save.Biomes is { } biomes ? SaveWeather.Read(biomes) : [];
        var regions = Rendering.Sky.WorldWeather.FilterFutureStartTimes(savedRegions, clock.Day, clock.HourOfDay);
        weather.ForNewWorld(regions, clock.Day, clock.HourOfDay);

        if (regions.Count > 0) Console.WriteLine($"load      weather of {regions.Count} region(s) from the save");
        if (savedRegions.Count <= regions.Count) return;

        Console.WriteLine($"load      weather of {savedRegions.Count - regions.Count} region(s) started after the save's time: rolled again");
    }

    /// <summary>
    /// The worker's hand-off of the save's hour to the sky arrival (<see cref="SceneTransitions"/>).
    /// </summary>
    void ReadArrivalHour(SaveCamera saved)
    {
        Volatile.Write(ref host.Transitions.ReadHour, saved.Hour + saved.Minute / 60f);
        if (saved.HasView) Volatile.Write(ref host.Transitions.ReadView, new System.Runtime.CompilerServices.StrongBox<Vector3>(saved.Position));
    }

    /// <summary>
    /// The systems of the world the save will be loaded into, with its difficulty: made apart from the swap, so a load builds them while the old
    /// world still shows. Throws <see cref="SceneTransitions.SceneLoadFailed"/> when the save was not read.
    /// </summary>
    PreparedSystems PrepareSystems(Task<SaveGame> read, bool interactive)
    {
        if (read.IsFaulted || read.IsCanceled)
        {
            Console.Error.WriteLine($"load      read failed: {read.Exception?.GetBaseException()}");
            throw new SceneTransitions.SceneLoadFailed($"Load failed: {read.Exception?.GetBaseException().Message ?? "cancelled"}");
        }
        var nextDifficulty = NewGameSettings.Read(read.Result.Camera);
        var nextData = nextDifficulty.Apply(host.LevelEditorHost.ForNextWorld(host.PopData!, read.Result), Gameplay.Dismemberment);
        try
        {
            return new(BuildSystems(interactive, nextData, nextDifficulty), nextData, nextDifficulty);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"load      failed: {e}");
            throw new SceneTransitions.SceneLoadFailed($"Load failed: {e.Message}");
        }
    }

    /// <summary>
    /// A plain load's options: the data's looks, and the town placements and levels a town the save lacks takes a fresh state from.
    /// </summary>
    SaveLoadOptions DefaultLoadOptions(PopulationData data) =>
        new() { Appearances = data.Appearances, Placements = [.. data.Placements], Levels = host.SaveLevels };

    /// <summary>
    /// The full path of the folder a load reads (<see cref="ReadingFolder"/>) for <see cref="World.Start"/>; null when none is known.
    /// </summary>
    static string? SaveFolderPath(string? folder) => string.IsNullOrEmpty(folder) ? null : Path.GetFullPath(folder);

    /// <summary>
    /// Swaps in a world made from the save (at a tick boundary, the frame loop's) and hooks the host to it: the game clock, the camera on the
    /// player's squad. Returns the navmesh of the zones round the player to wait for before the first tick (<see cref="SceneTransitions.SettleNewWorld"/>);
    /// throws <see cref="SceneTransitions.SceneLoadFailed"/> when the save does not load (the old world stays).
    /// </summary>
    internal Task SwapInSave(Task<SaveGame> read, bool interactive, out string summary, SaveLoadOptions? loadOptions = null,
        PreparedSystems? prepared = null, WorldStartKind start = WorldStartKind.Load, NavRollback? rollback = null)
    {
        var watch = Stopwatch.StartNew();
        LoadedSave? loaded = null;
        var (built, nextData, nextDifficulty) = prepared ?? PrepareSystems(read, interactive);
        try
        {
            var data = nextData;
            // A world that fails to load leaves the old one running (ReplaceWorld drops the half-made one).
            host.LocalSession.ReplaceWorld(built.Systems, world =>
            {
                loaded = SaveLoader.Load(world, read.Result, data, loadOptions ?? DefaultLoadOptions(data));
                // Not with --seed or in a benchmark, whose runs are compared.
                if (host.GameOptions is { SeedGiven: false, PlayBench: null }) world.FreshRolls((ulong)Random.Shared.NextInt64(1, long.MaxValue));
                host.Player.MessageRoller.Clear();   // before the notices this load itself gives
                host.Modding.RestoreModData(world, read.Result);
                host.Modding.DropUnownedAutonomy(world);
                if (world.Squads.Find(world.Player.Squad) is { } squad && FirstSelectable(world, squad) is { IsNone: false } first)
                {
                    world.Player.Selection.Clear();
                    world.Player.Selection.Add(first);
                }
            });
        }
        catch (Exception e) when (e is not SceneTransitions.SceneLoadFailed)
        {
            // The old world runs on: restore its navmesh runtime overlay and ground patches (PrepareSaveNavmesh).
            RestoreNavmesh(rollback);
            if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;
            Console.Error.WriteLine($"load      failed: {e}");
            throw new SceneTransitions.SceneLoadFailed($"Load failed: {e.Message}");
        }

        if (host.Transitions.ActiveSceneLoad is { } activeLoad) activeLoad.Rollback = null;
        if (rollback is not null) host.BuildingSync.AdoptPreparedNav(host.LocalSession.World);

        // After the swap, so a mod's Ready that queues a command or reads the tick reaches this world, not the one it replaced.
        host.LocalSession.World.TellReady(new WorldStart(start, SaveFolderPath(ReadingFolder)));

        host.PopData = nextData;
        Difficulty = nextDifficulty;
        // The New game window then shows the loaded save's options (the original loads them into its globals).
        host.Player.AdvancedOptions.NewGameOptions = nextDifficulty;
        host.Population = built.Population;
        if (host.Nav is not null) host.Population!.ZoneGate = zone => host.Nav.Walkability.World.Contains(zone);
        SnapshotPlayerTowns();
        LoadedSave = loaded;
        LoadedFolder = ReadingFolder;
        PreparedBase = null;
        _autosaveDue = false;
        WorldEpoch++;
        host.Modding.NoticeModChanges(read.Result);
        if (Rendering.Display.SoftwareRendererNotice.Text is { } software) host.Player.Notice(software, true);
        host.LevelEditorHost.PendingLevelEdits = read.Result.LevelEdits;   // replayed once the host has met the new world (UpdateBuildings)
        host.LevelEditorHost.PendingEditorFiles = read.Result.LevelEditorFiles;
        var world = host.LocalSession.World;
        host.BloodDecals.BloodForNewWorld(read.Result.Decals);
        host.BloodDecals.ReadWeaponBlood(read.Result);
        host.Session.Clock.SetTime(loaded!.Clock.Day, loaded.Clock.HourOfDay);
        // KenshiLua's load event follows PlayerInterface::loadFromSerialise, which loadGame alone calls: not a new game, not an import.
        if (start == WorldStartKind.Load) host.Modding.RestoreLuaData(world, read.Result);

        if (host.ActiveWeather is { } weather) StartWeather(weather, read.Result, loaded.Clock);

        host.PlayerSquad = world.Squads.Find(world.Player.Squad);
        foreach (var note in loaded.Notes) Console.WriteLine($"load      {note}");
        foreach (var problem in read.Result.Problems) Console.WriteLine($"load      save: {problem}");

        // The saved camera (FUN_1407ade60, docs/formats/camera.md "Saved camera"): pivot, orientation and boom, a pivot out of bounds moved to the
        // loader's fallback. A save without a view (an older Meitou one) puts the camera on the leader, keeping the view's heading, pitch and boom.
        // The zones round the leader get their navmesh before the first tick (like a new game's start).
        Task navmesh = Task.CompletedTask;
        var saved = read.Result.Camera;
        host.Player.BiomeBanner.ReadBiome(saved);
        if (saved.HasView)
        {
            var (yaw, pitch, distance) = KenshiCamera.FromSaved(saved.Rotation, saved.Zoom);
            bool inBounds = KenshiCamera.SavedPivotInBounds(saved.Position);
            var pivot = inBounds ? new Vector2(saved.Position.X, saved.Position.Z) : KenshiCamera.SavedPivotFallback;
            host.Session.Camera.Place(pivot, yaw, pitch, distance, inBounds ? saved.Position.Y : null);
        }
        if (host.PlayerSquad is { } squad && !squad.Leader.IsNone)
        {
            var at = world.Characters.Previous[squad.Leader.Slot].Position;
            if (!saved.HasView)
            {
                var view = host.Session.Camera.Current;
                host.Session.Camera.Place(new Vector2(at.X, at.Z), view.Yaw, view.Pitch, view.Distance, at.Y);
            }
            navmesh = NavmeshAround(at);
        }
        summary = $"{ReadingFolder}: {loaded.PlayerPlatoons.Sum(p => p.Squad.Members.Count)} player character(s), "
            + $"{loaded.RoamingPlatoons.Count} roaming, "
            + $"{loaded.TownBoundPlatoons} town and {loaded.WildPlatoons} wild platoon(s) kept as saved, "
            + $"day {loaded.Clock.Day} {loaded.Clock.Hour:00}:{loaded.Clock.Minute:00}, made in {watch.ElapsedMilliseconds} ms";
        return navmesh;
    }

    /// <summary>
    /// The first member of <paramref name="squad"/> the select gate admits (<see cref="PlayerState.SelectGateAdmits"/>), or none: a save's dead
    /// lie in their squad as corpses.
    /// </summary>
    static CharacterId FirstSelectable(World world, Squad squad)
    {
        foreach (var m in squad.Members)
            if (PlayerState.SelectGateAdmits(world.Characters, m)) return m;

        return CharacterId.None;
    }

    /// <summary>
    /// Logs a finished load and shows its notice; a save made with mods not loaded now says so, the message log naming them.
    /// </summary>
    internal void FinishLoadNotice(string summary, bool imported = false)
    {
        Console.WriteLine($"load      {summary}");
        var missing = LoadedSave?.MissingMods ?? [];
        // The message panel fits a line or two: it gives the count, the message log the names.
        if (missing.Count == 0)
        {
            host.Player.Notice(imported ? "Imported" : Loc.TrIn("save notice", "Loaded"));
            return;
        }
        string panel = Loc.Tr("Loaded; the save was made with {1} mod(s) not loaded now (listed in the messages)", missing.Count);
        host.Player.Notice(panel, true, Loc.Tr("Loaded; the save was made with mods not loaded now: {1}", string.Join(", ", missing)));
    }

    /// <summary>
    /// A save loaded from the menus, <c>--load</c> or <c>--continue</c> starts paused with <see cref="UserConfig.PauseOnLoad"/> (a player pause:
    /// the speed buttons resume it). A server's world does not (its clock is the connected players', <see cref="ServerClockPolicy"/>), nor do
    /// automated benchmark, sweep or screenshot runs.
    /// </summary>
    internal void PauseAfterLoad()
    {
        if (!host.Config.PauseOnLoad || host.GameOptions.Server) return;
        if (host.GameOptions.Benchmark is not null || host.GameOptions.PlayBench is not null || host.GameOptions.Sweep is not null) return;
        if (host.WorldOptions.Screenshot is not null) return;

        host.Session.Simulation.Pause();
    }

    /// <summary>
    /// Snapshot of the running world's navmesh runtime state, terrain patches and map patches, kept until a load's world swap commits so a failure can
    /// restore it.
    /// </summary>
    internal sealed record NavRollback(Simulation.Navigation.NavRuntimeSnapshot? Runtime, TerrainPatches Terrain, GroundMaps Maps);

    /// <summary>
    /// Seeds <see cref="GameHost.Nav"/> and <see cref="TerrainEditLayer.Shared"/> with the runtime buildings, player foliage towns, town overlays and
    /// terrain patches of <paramref name="read"/> before loading the zones round <paramref name="target"/>, so the initial zone load computes the
    /// final <c>BuildingHash</c> and hits the on-disk cache without rebuilding twice. Loaded zones whose runtime state changed are unloaded first so
    /// switching worlds never rebuilds or overwrites the old world's cached zones on disk.
    /// </summary>
    internal Task PrepareSaveNavmesh(Task<SaveGame> read, PopulationData data, Vector3? target, out NavRollback? rollback)
    {
        rollback = null;
        if (!read.IsCompletedSuccessfully) return Task.CompletedTask;

        var save = read.Result;
        var terrain = SaveTerrainPatches.Read(save.TerrainPatches) ?? TerrainPatches.Empty;
        var maps = SaveMapPatches.Read(save.MapPatches) ?? GroundMaps.Empty;
        var seed = SaveNavSeed.Extract(save, data, host.Scene.Objects?.Levels);
        var aroundTarget = ApplyPreparedNavmesh(seed.Buildings, [.. seed.Towns, .. RocksBuiltOver(seed, target)], terrain, maps, target, out rollback);

        // A server's world starts with every human faction's characters standing in their zones, not only the first player's.
        return host.GameOptions.Server ? Task.WhenAll(aroundTarget, NavmeshAround(HumanPositions(save))) : aroundTarget;
    }

    /// <summary>
    /// The rocks the save's buildings round <paramref name="target"/> stand in, so the zones loaded first are built without them at once. The rest of
    /// the world's follow on a worker once it runs (<see cref="WorldSync.BuiltRockSync"/>).
    /// </summary>
    IReadOnlyList<FoliageTown> RocksBuiltOver(SaveNavState seed, Vector3? target)
    {
        if (host.Nav is not { } nav || target is not { } at || !WorldSwitch.BuiltRocks.Setting(host.Config)) return [];

        const float reach = WorldLayout.ZoneSize * 2;
        return nav.BuiltOver.Of(seed.Built.Where(b => Vector3.DistanceSquared(b.Position, at) < reach * reach));
    }

    /// <summary>
    /// Where the characters of every human faction of <paramref name="save"/> stand: the player faction's and the clans' (docs/formats/save.md "Clans").
    /// </summary>
    static IEnumerable<Vector3> HumanPositions(SaveGame save)
    {
        var clans = save.Clans?.Platoons.SelectMany(platoon => platoon.Characters) ?? [];
        var players = save.PlayerFaction is { } player ? save.Characters.Where(c => c.Platoon.FactionId == player.Id) : [];
        return players.Concat(clans).Select(c => c.Position);
    }

    /// <summary>
    /// Clears <see cref="GameHost.Nav"/> and <see cref="TerrainEditLayer.Shared"/> for a new game or the main menu (no player buildings, towns, shapes
    /// or terrain patches) before loading the zones round <paramref name="target"/>, unloading any previously loaded zones whose runtime state changed
    /// so their cached base files on disk are not overwritten.
    /// </summary>
    internal Task PrepareEmptyNavmesh(Vector3? target, out NavRollback? rollback) =>
        ApplyPreparedNavmesh([], [], TerrainPatches.Empty, GroundMaps.Empty, target, out rollback);

    /// <summary>
    /// Atomically transitions <see cref="GameHost.Nav"/> and <see cref="TerrainEditLayer.Shared"/> to the given runtime state, unloading changed
    /// loaded zones first, then loads any needed zones round <paramref name="target"/>.
    /// </summary>
    Task ApplyPreparedNavmesh(
        IReadOnlyCollection<BuildingPlacement> buildings,
        IReadOnlyList<FoliageTown> towns,
        TerrainPatches terrain,
        GroundMaps maps,
        Vector3? target,
        out NavRollback? rollback)
    {
        var layer = TerrainEditLayer.Shared;
        if (host.Nav is not { } nav)
        {
            rollback = new NavRollback(null, layer.Current, layer.Maps);
            layer.Publish(terrain);
            layer.PublishMaps(maps);
            return Task.CompletedTask;
        }

        host.NavStreamer.FinishNavUnload();
        rollback = new NavRollback(nav.CaptureRuntime(), layer.Current, layer.Maps);
        try
        {
            var changed = nav.ChangedRuntimeZones(buildings, towns, [], terrain, maps);
            UnloadChangedZones(nav, changed);

            layer.Publish(terrain);
            layer.PublishMaps(maps);
            nav.ReplaceRuntime(buildings, towns, [], rebuildLoaded: true);
            return target is { } at ? NavmeshAround(at) : Task.CompletedTask;
        }
        catch
        {
            RestoreNavmesh(rollback);
            rollback = null;
            throw;
        }
    }

    /// <summary>
    /// Restores the running world's navmesh runtime state, terrain patches and map patches after a load fails before replacing <c>Session.World</c>.
    /// </summary>
    internal void RestoreNavmesh(NavRollback? rollback)
    {
        if (rollback is null)
        {
            TerrainEditLayer.Shared.Publish(host.LocalSession.World.Terrain.Patches);
            TerrainEditLayer.Shared.PublishMaps(host.LocalSession.World.Maps.Patches);
            host.Nav?.FollowTerrain();
            return;
        }

        if (host.Nav is not { } nav || rollback.Runtime is not { } runtime)
        {
            TerrainEditLayer.Shared.Publish(rollback.Terrain);
            TerrainEditLayer.Shared.PublishMaps(rollback.Maps);
            host.Nav?.FollowTerrain();
            return;
        }

        host.NavStreamer.FinishNavUnload();
        var changed = nav.ChangedRuntimeZones(runtime.Buildings, runtime.FoliageTowns, runtime.Shapes, rollback.Terrain, rollback.Maps);
        UnloadChangedZones(nav, changed);

        TerrainEditLayer.Shared.Publish(rollback.Terrain);
        TerrainEditLayer.Shared.PublishMaps(rollback.Maps);
        nav.ReplaceRuntime(runtime.Buildings, runtime.FoliageTowns, runtime.Shapes, rebuildLoaded: true);
    }

    /// <summary>
    /// Drops any zone in <paramref name="changed"/> that is currently loaded or tracked in <see cref="WorldSync.NavStreamer.NavZones"/> so it is never rebuilt
    /// under another world's runtime state (preserving its on-disk cache file) and any stale pending build of it is cancelled before the new load.
    /// </summary>
    void UnloadChangedZones(Simulation.Navigation.NavSystem nav, HashSet<ZoneCoordinate> changed)
    {
        if (changed.Count == 0) return;

        var loaded = new List<ZoneCoordinate>();
        foreach (var zone in changed)
        {
            if (host.NavStreamer.NavZones.Remove(zone) || nav.Walkability.World.Contains(zone)) loaded.Add(zone);
        }

        if (loaded.Count > 0) nav.UnloadZones(loaded);
    }

    /// <summary>
    /// The target position an import waits for its navmesh round: the reset place when the squads are moved there, else the save's first player
    /// character.
    /// </summary>
    static Vector3? ImportTarget(Task<SaveGame> read, ImportOptions options)
    {
        bool reset = (options & ImportOptions.ResetPositions) != 0 && read.IsCompletedSuccessfully;
        return reset ? SaveImport.ResetPosition : FirstPlayerPosition(read);
    }

    /// <summary>
    /// Position of the save's first player character, or null when the save was not read or has none.
    /// </summary>
    internal static Vector3? FirstPlayerPosition(Task<SaveGame> read) =>
        read.IsCompletedSuccessfully ? FirstPlayerPosition(read.Result) : null;

    /// <summary>
    /// Position of <paramref name="save"/>'s first player character, or null when it has none.
    /// </summary>
    internal static Vector3? FirstPlayerPosition(SaveGame save)
    {
        if (save.PlayerFaction is not { } player) return null;

        return save.Characters.FirstOrDefault(c => c.Platoon.FactionId == player.Id)?.Position
            ?? save.Clans?.Platoons.SelectMany(p => p.Characters).FirstOrDefault()?.Position;
    }

    /// <summary>
    /// The navmesh round the save's first player character, waited for before the save's world is made: a character made on a loaded mesh is
    /// seated on it, as the original loads the mesh before its characters (docs/game/pathfinding.md "Made on the mesh"). Done at once for a save
    /// that was not read or has no player character.
    /// </summary>
    internal Task NavmeshOfPlayer(Task<SaveGame> read) =>
        FirstPlayerPosition(read) is { } at ? NavmeshAround(at) : Task.CompletedTask;

    /// <summary>
    /// The navmesh of the zones round <paramref name="at"/> (the ones already loaded cost nothing): done when they are, or after 15 s (loading goes
    /// on without them).
    /// </summary>
    internal Task NavmeshAround(Vector3 at) => NavmeshAround([at]);

    /// <summary>
    /// <see cref="NavmeshAround(Vector3)"/> for the zones round each of <paramref name="places"/>, each zone once.
    /// </summary>
    internal Task NavmeshAround(IEnumerable<Vector3> places)
    {
        if (host.Nav is null) return Task.CompletedTask;
        host.NavStreamer.FinishNavUnload();
        long now = Stopwatch.GetTimestamp();
        var pending = new List<Task>();
        var zones = new HashSet<ZoneCoordinate>();
        foreach (var at in places) ZoneActivation.AddZonesAround(at, 0, zones);

        foreach (var z in zones)
        {
            if (!host.NavStreamer.NavZones.ContainsKey(z)) pending.Add(host.Nav.LoadZone(z));
            host.NavStreamer.NavZones[z] = now;
        }
        if (pending.Count == 0) return Task.CompletedTask;
        var all = Task.WhenAll(pending);
        return Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(15))).ContinueWith(t =>
        {
            if (t.Result != all) Console.Error.WriteLine("load      the navmesh round the player was not ready after 15 s; loading goes on");
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// The towns the player's faction owns now, for the foliage placer (<see cref="Meitou.Data.World.FoliageWorld.PlayerTowns"/>, a snapshot taken
    /// when a world is made or loaded).
    /// </summary>
    internal void SnapshotPlayerTowns()
    {
        var owned = new HashSet<(int, int)>();
        if (host.PopData is { PlayerFaction: >= 0 } d)
            foreach (var site in d.Sites)
                if (d.FactionOfSite(site.Index) == d.PlayerFaction)
                    owned.Add(FoliageWorld.TownKey(site.Position.X, site.Position.Z));
        FoliageWorld.PlayerTowns = owned;
    }

    #endregion

    #region Settings and systems

    /// <summary>
    /// The tutorial manager (docs/game/ui-screens.md "Tutorials"), made with the interface; its file is in the working directory, as the game's.
    /// </summary>
    internal TutorialManager? Tutorials;
    /// <summary>
    /// The difficulty (the New game options) of the world in play: written into each save, replaced by a loaded save's.
    /// </summary>
    internal NewGameSettings Difficulty = new();
    /// <summary>
    /// The footprints a worker's reach of a building is measured to (docs/game/buildings-production.md "Work distance").
    /// </summary>
    internal Simulation.Navigation.BuildingFootprints? SiteFootprints;

    /// <summary>
    /// The X/Z gap from a point to a site's footprint hull (its collision, else for a building without it the hull of its parts' bounds); null while
    /// the record is being read, or without a database.
    /// </summary>
    float? SiteEdgeGap(Simulation.Construction.BuildSite site, Vector2 point)
    {
        if (host.Scene.Database is not { } db) return null;
        var footprints = SiteFootprints ??= new Simulation.Navigation.BuildingFootprints(host.Install, db, null);
        if (!footprints.Ready(site.Record)) return null;
        return (footprints.Of(site.Record) ?? footprints.Plot(site.Record))?.Gap(site.Position, site.Rotation, point);
    }

    /// <summary>
    /// The Gameplay settings, first taken from the install's settings.cfg.
    /// </summary>
    internal GameplaySettings Gameplay => host.Config.Gameplay ??= GameplaySettings.FromInstall(host.Install);

    /// <summary>
    /// Hands the Gameplay settings to the running world's systems. Dismemberment goes into the world's body options, which every system holds and
    /// reads when a part is damaged, as the original reads its global.
    /// </summary>
    internal void ApplyGameplay()
    {
        var gameplay = Gameplay;
        if (host.PopData is { } data)
        {
            (data.BodyOptions.Dismemberment, data.BodyOptions.Decapitation, data.BodyOptions.AdvancedRagdolls) =
                (gameplay.Dismemberment, host.Config.Decapitation, host.Config.AdvancedRagdolls);
            BodyRates.Apply(host.Config, data.BodyOptions, includeLimits: !host.GameOptions.Server);
        }

        if (host.LocalWorld is not { } world) return;   // a replica's server has the world's settings

        foreach (var population in world.Systems.OfType<PopulationSystem>())
        {
            (population.Settings.SquadSizeMultiplier, population.Settings.PopulationMultiplier, population.Settings.RaidSizeMult,
                population.Settings.RaidFrequencyMult) = (gameplay.SquadSize, gameplay.Population, gameplay.RaidSize, gameplay.RaidFrequency);
        }
        foreach (var population in world.Systems.OfType<PopulationSystem>())
            population.Settings.FastZoneHopping = gameplay.FastZoneHopping;
        foreach (var ai in world.Systems.OfType<Simulation.Ai.AiSystem>()) ai.Settings.TownAttacks = gameplay.TownAttacks;
        foreach (var combat in world.Systems.OfType<Simulation.Combat.CombatSystem>()) combat.StuckLimit = gameplay.HarpoonLimit;
        foreach (var captives in world.Systems.OfType<Simulation.Kidnap.CaptiveSystem>())
            captives.Settings.SpareOwnFaction = host.Config.CagesSpareOwn;
    }

    /// <summary>
    /// The system list and its order are <see cref="StandardSystems"/>'(docs/simulation.md "Threading"); built again for each world.
    /// </summary>
    internal StandardSystemSet BuildSystems(bool interactive, PopulationData? data = null, NewGameSettings? settings = null) =>
        StandardSystems.Build(data ?? host.PopData!, host.SimWalkability!, new StandardSystemOptions
        {
            // The sandbox compares motion with the original on characters standing still: a hostile foe there must not start a fight by itself. The
            // duel and the battle script their fights. --battle-no-fear: no flee system, so nobody runs away.
            Parts = (host.Sandbox.IsSandbox || host.Duel.IsDuel || host.Battle.IsBattle ? StandardParts.All & ~StandardParts.Aggro : StandardParts.All)
                & ~(host.Battle.IsBattle && host.GameOptions.BattleNoFear ? StandardParts.Flee : StandardParts.None),
            // NPCs that see a player character say a line as a speech bubble (docs/game/dialogue.md "Ambient conversations"); the sandbox, the duel
            // and the battle stay silent.
            Dialogue = new Simulation.Dialogue.DialogueSettings { AmbientEvents = !host.Sandbox.IsSandbox && !host.Duel.IsDuel
                && !host.Battle.IsBattle, Censored = () => host.Config.Censorship },
            Population = new PopulationSettings
            {
                Background = interactive && !host.Duel.IsDuel && !host.Battle.IsBattle,
                KeepRoamers = host.Config.KeepRoamers,
                OffscreenFights = host.Config.OffscreenFights,
                OffscreenHealing = host.Config.OffscreenHealing,
                CampaignAncestorsOnce = host.Config.CampaignAncestorsOnce,
                KeepCampaignClocks = host.Config.FixRaidClocks,
                KeepWild = host.Config.KeepWild,
                ResidentSchedule = host.Config.ResidentSchedule,
                KeepDowned = host.Config.KeepDowned,
                OffscreenOverrides = host.Config.OffscreenOverrides,
                NestsMultiplier = (settings ?? Difficulty)[6],
                SquadSizeMultiplier = Gameplay.SquadSize,
                PopulationMultiplier = Gameplay.Population,
                RaidSizeMult = Gameplay.RaidSize,
                RaidFrequencyMult = Gameplay.RaidFrequency,
                FastZoneHopping = Gameplay.FastZoneHopping,
            },
            Ai = new Simulation.Ai.AiSettings { TownAttacks = Gameplay.TownAttacks },
            Captives = new Simulation.Kidnap.CaptiveSettings { SpareOwnFaction = host.Config.CagesSpareOwn },
            Arrest = new Simulation.Crime.ArrestSettings
            {
                LiftFix = host.Config.FixArrestLifts,
                LostFix = host.Config.FixArrestChases,
                ReleaseOutsideFix = host.Config.FixJailExit
            },
            Construction = new Simulation.Construction.ConstructionSettings { BuildingSpeed = (settings ?? Difficulty)[5], EdgeGap = SiteEdgeGap },
            Production = new Simulation.Production.ProductionSettings { ProductionOption = (settings ?? Difficulty)[3],
                ResearchOption = (settings ?? Difficulty)[4], EdgeGap = SiteEdgeGap, UnloadedProduction = host.Config.UnloadedProduction },
            // The duel replays exactly: its paths are answered inside the tick, never on a thread whose timing differs from lap to lap.
            SynchronousPaths = !interactive || host.Duel.IsDuel,
            // The duel prints what its measured lap holds (MeasureLap).
            Combat = new Simulation.Combat.CombatOptions { SelfApproach = false, TickMedical = false, RecordLog = host.Duel.IsDuel,
                AttackSlots = host.Config.AttackSlotsOption, StuckLimit = Gameplay.HarpoonLimit,
                GunnerFacesBarrel = host.Config.FixGunnerFacing, PunchReachFix = host.Config.FixPunchReach,
                AnimalMovesFix = host.Config.FixAnimalMoves, TurretAssault = host.Config.FixTurretAssault,
                IndoorTargetsNeedSight = host.Config.FixIndoorShots, GatesStopShots = host.Config.FixGateShots,
                ArmOutKickFix = host.Config.FixArmOutKick },
            AnimalsPickUp = host.Config.AnimalsPickUp,
            AnimationLengths = host.AnimationLengths,
            AnimationLibrary = host.AnimationLibrary,
            AnimationBlendRate = host.PopData!.Bodies.Constants.AnimationBlendRate,
            Ragdolls = host.CharacterRigs,
            RagdollEnvironment = host.RagdollGeometry,
            GroundTypes = new HostGroundTypes(host, (data ?? host.PopData!).Db),
            Extensions = host.Modding.WorldExtensions,
        });

    #endregion
}
