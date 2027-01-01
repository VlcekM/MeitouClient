using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

using Meitou.Game.Host;

namespace Meitou.Game.Title;

/// <summary>
/// Leaving the game for the main menu, and starting a new game of the chosen start, both under the loading screen.
/// </summary>
sealed class NewGameLaunch(GameHost host)
{
    /// <summary>
    /// The new game start asked for (handled under the loading screen); null for none.
    /// </summary>
    internal string? NewGameRequested;

    /// <summary>
    /// Leaving for the main menu was asked for (<see cref="HandleMainMenu"/>).
    /// </summary>
    internal bool MainMenuRequested;

    /// <summary>
    /// Leaves the game for the main menu: a new world with the town population and no player squad (what a run without a start has behind the title),
    /// the camera where it is; the faithful mode then shows the title screen, the Meitou mode its game menu. Under the loading screen
    /// (<see cref="Host.SceneTransitions"/>).
    /// </summary>
    internal void HandleMainMenu()
    {
        if (!MainMenuRequested) return;

        MainMenuRequested = false;
        if (host.Replays.InLiveRewind) host.Replays.ExitLiveRewind();
        if (host.Replays.InStandaloneReplay)
        {
            host.Replays.Leave();
            return;
        }
        if (host.Replica is not null)
        {
            host.Servers.Leave(notice: null);
            return;
        }

        if (!host.Saves.SavesAvailable(out string why) || host.Saves.Busy())
        {
            host.Player.Notice(why.Length > 0 ? why : "Save or load still in progress", true);
            return;
        }

        LeaveForMainMenu(failure: null);
    }

    /// <summary>
    /// The main menu's load: the new world of <see cref="HandleMainMenu"/>, the title or game menu shown. Also where a load whose world was already
    /// swapped in fails (SceneTransitions.StepSceneLoad, #1198): that world is left half-ticked and must not run, and <paramref name="failure"/>,
    /// why it failed, shows in a message box over the menu.
    /// </summary>
    internal void LeaveForMainMenu(string? failure) =>
        LoadTitleWorld(built => host.LocalSession.ReplaceWorld(built.Systems), failure, then: () => null, heading: "LOAD GAME");

    /// <summary>
    /// Loads the world behind the title under the loading screen: the systems built, the navmesh's runtime state cleared, then
    /// <paramref name="installWorld"/> puts a world of them in the session (the session's own world replaced, or a new session in place of a
    /// server's), and the title or game menu opens with <paramref name="notice"/> in a message box under
    /// <paramref name="heading"/> when given. The screen stays until the task <paramref name="then"/> gives has ended (a hosted server stopping).
    /// </summary>
    internal void LoadTitleWorld(Action<StandardSystemSet> installWorld, string? notice, Func<Task?> then, string heading = "MULTIPLAYER")
    {
        host.TitleScreen.PrepareReturn();

        host.Transitions.StartSceneLoad(mainMenuTransition: true, host.TitleScreen.TitleHour, SceneTransitions.Stage("build", () =>
        {
            host.PopData = host.LevelEditorHost.ForNextWorld(host.PopData!, save: null);
            var built = host.Saves.BuildSystems(interactive: true);
            // Unload any loaded zones that held the old world's base before clearing Nav.Runtime so their on-disk cache files stay intact.
            host.Saves.PrepareEmptyNavmesh(null, out _);
            installWorld(built);
            AdoptTitleWorld(built);
            ShowTitleMenus(heading, notice);
            return null;
        }), SceneTransitions.Stage("finishing", then));
        host.Transitions.ActiveSceneLoad!.ToMainMenu = true;
    }

    /// <summary>
    /// The host's side of the title's new world: its population, no player squad, no save in use, the world settled.
    /// </summary>
    void AdoptTitleWorld(StandardSystemSet built)
    {
        host.BuildingSync.AdoptPreparedNav(host.LocalSession.World);
        host.Player.MessageRoller.Clear();
        host.Population = built.Population;
        host.PlayerSquad = null;
        if (host.Nav is not null) host.Population!.ZoneGate = zone => host.Nav.Walkability.World.Contains(zone);

        host.Saves.SnapshotPlayerTowns();
        host.Saves.StartedNew();
        host.Transitions.SettleNewWorld();
    }

    /// <summary>
    /// The title or game menu over the new world, with its music, and <paramref name="notice"/> in a message box under
    /// <paramref name="heading"/> when given.
    /// </summary>
    void ShowTitleMenus(string heading, string? notice)
    {
        // re-read the latest Continue save after the campaign or its character appearances changed
        host.TitleScreen.DisposeTitleScene();
        host.Player.Frontend.ShowMainMenu();
        host.Sound.AudioMainMenu();
        if (notice is not null) host.Player.MessageBox(heading, notice);
    }

    /// <summary>
    /// A new game of the chosen start, under the loading screen: the systems and the navmesh round the start first, then the world with the player's
    /// squad.
    /// </summary>
    internal void HandleNewGame()
    {
        if (NewGameRequested is not { } id) return;

        if (!host.Saves.SavesAvailable(out string why))
        {
            NewGameRequested = null;
            host.Player.Notice(why, true);
            return;
        }

        // the original's dispatcher leaves the request queued while a save or load runs (FUN_14047c310): it starts when that ends
        if (host.Saves.Busy()) return;

        NewGameRequested = null;
        if (host.Scene.Database is not { } database || FindStart(database, id) is not { } chosen) return;

        StandardSystemSet? built = null;
        Host.GameSaves.NavRollback? rollback = null;
        var nextDifficulty = host.Player.AdvancedOptions.NewGameOptions;
        var nextData = nextDifficulty.Apply(host.LevelEditorHost.ForNextWorld(host.PopData!, save: null), host.Saves.Gameplay.Dismemberment);

        // A fresh seed per game, as the original rolls its names and squads anew each time (docs/characters.md "Names"); --seed keeps one.
        ulong seed = host.GameOptions.SeedGiven ? host.GameOptions.Seed : (ulong)Random.Shared.NextInt64(1, long.MaxValue);
        host.Sound.AudioGameStarts();
        host.Transitions.StartSceneLoad(host.Player.TitleOpen, null,
            SceneTransitions.Stage("build", () =>
            {
                built = host.Saves.BuildSystems(interactive: true, nextData, nextDifficulty);

                // Clear the old world's navmesh overlay before loading the start's mesh, drawn with the same seed as StartPlayer.
                var at = PopulationSystem.StartPlace(nextData, seed, chosen).Centre;
                var task = host.Saves.PrepareEmptyNavmesh(new(at.X, 0, at.Y), out rollback);
                if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = () => host.Saves.RestoreNavmesh(rollback);
                return task;
            }, duringAscent: true),
            SceneTransitions.Stage("people", () =>
            {
                Squad? spawned = null;
                try
                {
                    host.LocalSession.ReplaceWorld(built!.Systems, world =>
                    {
                        world.RestoreSeed(seed);
                        world.Player.BanditsLoot = nextDifficulty.BanditsLoot;
                        spawned = built.Population!.StartPlayer(world, chosen);
                    });
                }
                catch (Exception e)
                {
                    host.Saves.RestoreNavmesh(rollback);
                    if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;
                    Console.Error.WriteLine($"new game  {e}");
                    throw new SceneTransitions.SceneLoadFailed($"New game failed: {e.Message}");
                }

                if (host.Transitions.ActiveSceneLoad is { } activeLoad) activeLoad.Rollback = null;
                host.BuildingSync.AdoptPreparedNav(host.LocalSession.World);
                host.Player.MessageRoller.Clear();

                host.LocalSession.World.TellReady(new Simulation.WorldStart(Simulation.WorldStartKind.NewGame));   // after the swap, as a load's (GameSaves.SwapInSave)

                host.PopData = nextData;
                host.Saves.Difficulty = nextDifficulty;
                host.Population = built.Population;
                host.PlayerSquad = spawned;
                if (host.Nav is not null) host.Population!.ZoneGate = zone => host.Nav.Walkability.World.Contains(zone);

                host.Saves.SnapshotPlayerTowns();
                host.Saves.StartedNew();
                host.Session.Clock.SetTime(Simulation.Session.GameClock.DefaultStartDay, Simulation.Session.GameClock.DefaultStartHour);

                // The weather starts over for this world (WorldWeather.ForNewWorld): nothing of the world played before carries over.
                host.ActiveWeather?.ForNewWorld([], (int)Simulation.Session.GameClock.DefaultStartDay, Simulation.Session.GameClock.DefaultStartHour);

                var lead = host.LocalSession.World.Characters.Previous[spawned!.Leader.Slot].Position;
                var view = host.Session.Camera.Current;
                host.Session.Camera.Place(new Vector2(lead.X, lead.Z), view.Yaw, view.Pitch, view.Distance, lead.Y);
                host.Transitions.SettleNewWorld();
                host.Player.Notice(Loc.Tr("Started {1}", ShownText.Record(chosen.Id, chosen.Name)));
                if (Rendering.Display.SoftwareRendererNotice.Text is { } software) host.Player.Notice(software, true);
                ShowStartHints();
                // The start's characters, of every start squad, are made in the editor first (docs/characters.md "Character editor").
                host.CharacterEditor.PendingCreation = [.. SquadManagement.PlayerSquads(host.LocalSession.World).SelectMany(s => s.Members)];
                return null;
            }));
        host.Transitions.SkyArrival?.ClimbAtOnce();
    }

    /// <summary>
    /// The start a new game's request names: the custom start the Meitou dialog began (<see cref="FrontendScreens.PendingCustomStart"/>), else the
    /// data's start of that name or id.
    /// </summary>
    NewGameStart? FindStart(Data.GameDatabase database, string id) =>
        id == CustomStart.Id
            ? host.Player.Frontend.PendingCustomStart
            : NewGameStart.Find(NewGameStart.LoadAll(database), id);

    /// <summary>
    /// No tutorial file was read at start: the camera hints, queued (FUN_140872e00).
    /// </summary>
    void ShowStartHints()
    {
        if (host.Saves.Tutorials is not { Fresh: true }) return;

        string[] hints =
        [
            "Hold middle mouse button to rotate the camera",
            "Use mouse wheel to zoom",
            "Now create your first character. Use the 'Confirm' button when finished.",
        ];
        foreach (string hint in hints)
        {
            host.Player.Notice(hint);
        }
    }
}
