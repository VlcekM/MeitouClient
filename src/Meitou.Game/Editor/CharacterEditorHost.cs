using Meitou.Game.Rendering.Gpu;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Sky;
using Meitou.Simulation;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Movement;

using Meitou.Game.Host;

namespace Meitou.Game.Editor;

/// <summary>
/// The character editor's host side (docs/characters.md "Character editor"): its data and preview source, opening it for a new game's squad once the
/// world is shown, and its scene, which replaces the world while the editor is open.
/// </summary>
sealed class CharacterEditorHost(GameHost host)
{
    #region Session

    /// <summary>
    /// The Meitou UI's editor scene, The Hub's bar.
    /// </summary>
    internal EditorBarScene Bar => field ??= new(host, this);

    /// <summary>
    /// The new game's squad, waiting for the loading screen to lift before the editor opens on it.
    /// </summary>
    internal List<CharacterId>? PendingCreation;

    /// <summary>
    /// The world has not been warmed up yet: the new game's editor came first (see <see cref="SceneTransitions.CoveredFrame"/>).
    /// </summary>
    bool _creationWarmOwed;

    /// <summary>
    /// Whether the new game's editor opened before the world's warm-up (still waiting to warm the world once the editor closes).
    /// </summary>
    internal bool CreationWarmOwed => _creationWarmOwed;

    /// <summary>
    /// Gives a new interface's editor the game data, the install root and the preview hooks (the looks, their readiness, close-up prefetch
    /// and warming).
    /// </summary>
    internal void ConfigureEditor(PlayerInterface ui)
    {
        if (host.PopData is not { } data) return;
        ui.CharacterEditor.EditorData = (data.Db, host.Install.Root);
        ui.CharacterEditor.Previews.PreviewSource = (recordId, loadout, shaved) => data.Appearances?.Create(recordId, loadout, shaved);
        ui.CharacterEditor.Previews.PreviewReady = look => host.ActiveCharacters?.IsPrepared(look) ?? true;
        // The editor's looks are close-ups: their meshes without generated levels (CharacterContent.PrepareMesh), so a new hair or head shows at
        // once, as in the original.
        ui.CharacterEditor.Previews.PreviewFetch = look => host.ActiveCharacters?.PrefetchCloseUp(look);
        ui.CharacterEditor.Previews.PreviewWarm = (look, urgent) => host.ActiveCharacters?.Warm(look, urgent, close: true);
    }

    /// <summary>
    /// Opens the editor on the new game's squad once the scene load finishes and the squad is in the snapshot (while the loading cover is still up,
    /// so the bar scene can stream in behind it before the screen lifts).
    /// </summary>
    internal void OpenPendingEditor()
    {
        if (PendingCreation is not { } squad || host.Transitions.ActiveSceneLoad is not null) return;
        if (!squad.All(id => host.Session.CurrentSnapshot.Characters.Any(c => c.Id == id))) return;
        PendingCreation = null;
        _creationWarmOwed = true;
        if (!host.Player.CharacterEditor.OpenEditor(EditKind.Creation, squad))
            host.Session.Enqueue(new FinishCreation { Tick = host.Session.CommandTick });
    }

    /// <summary>
    /// Once the new game's editor has closed: the edits are applied by a tick, then the loading screen comes back while the world warms up, as a load
    /// without an editor does.
    /// </summary>
    internal void ResumeAfterCreation()
    {
        if (!_creationWarmOwed || PendingCreation is not null || host.Player.CharacterEditor.EditorOpen || host.Transitions.ActiveSceneLoad is not null) return;
        _creationWarmOwed = false;
        if (host.LocalWorld is not { } world) return;
        if (host.PlayerSquad is { Leader.IsNone: false } squad)
            host.Player.Follow = squad.Leader;   // a new game starts with the camera locked to the leader
        if (host.Gpu is null || host.MetalRenderer)
        {
            // Metal has no Vulkan loading/warm loop here: the world was loaded and drawn under the editor already. Apply the edits at once.
            world.RunTick();
            return;
        }
        if (host.Loader.Screen is null) return;
        world.RunTick();
        host.Loader.Screen.Restart();
        host.Loader.Steps = LoadingHost.SceneSteps;
        host.Transitions.BeginWarm();
    }

    /// <summary>
    /// While the editor is open the world camera stays on the edited character, so the world around it is there when the editor closes; what the
    /// editor shows is its own scene (<see cref="DrawEditorStage"/>).
    /// </summary>
    internal void EditorCamera()
    {
        if (host.Player.CharacterEditor.EditorFocus is not { } focus
                || host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == focus.Character) is not { } c)
            return;
        host.Camera.Target = host.Characters.DrawnPosition(c) + new Vector3(0, 10, 0);
    }

    #endregion

    #region Editor stage

    /// <summary>
    /// Where the character stands on the picture, in normalised device units: the middle of the space between the editor's two panels (the left one
    /// ends at 16 % of the width, the right one starts at 70 %), not of the window.
    /// </summary>
    internal const float EditorStageShift = (0.5f * (0.161458f + 0.7f)) * 2 - 1;

    /// <summary>
    /// The world epoch and character the stage's platform was placed for (placed once per character in a world, where the character stands when first
    /// shown).
    /// </summary>
    (long Epoch, CharacterId Character)? _editorPlatformFor;

    /// <summary>
    /// Whether the editor's stage was drawn since it last closed (<see cref="ClearEditorStage"/>).
    /// </summary>
    bool _editorStaged;

    /// <summary>
    /// The frame of the character editor, in place of the world's: the original draws the edited character alone, lit plainly, over the plain ground
    /// texture (compositor <c>Kenshi_Character_Editor</c>, docs/characters.md). The renderer draws the character into the stage picture from the
    /// editor's orbit; the interface puts <c>SandyGround.dds</c> and the picture behind its panels (<c>PlayerInterface.EditorBackdrop</c>). <paramref
    /// name="posed"/>: the world pass has just updated the characters this frame (the Meitou bar's), so they are not updated again.
    /// </summary>
    internal void DrawEditorStage(int width, int height, bool posed = false)
    {
        if (StudioSize is { } size) (width, height) = size;
        if (host.ActiveCharacters is not { } characters) return;
        _editorStaged = true;
        if (host.Player.CharacterEditor.EditorView() is not { } view
                || host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == view.Character) is not { } c)
        {
            characters.StageRequest = null;
            host.Player.ClearUiTexture(CharacterEditorPanel.StageTexture);
            return;
        }
        characters.StageRequest = new EditorStageRequest(host.Characters.DrawKey(view.Character), width, height, view.Yaw, view.Elevation, view.Distance,
            view.Head, host.Camera.FieldOfView, EditorStageShift);
        characters.SetView(width, height, host.Camera.FieldOfView);
        if (!posed) characters.Update(host.Characters.DrawnPosition(c));

        // The platform casts into the studio's maps (Meitou, previewsun), as the character does.
        characters.StageCasters = host.ActiveObjects is { } caster
            ? (viewProjection, eye) => caster.RecordStagePropDepth(viewProjection, eye)
            : null;
        characters.DrawStage();
        DrawEditorPlatform(view.Character, characters);
        characters.ResolveStage();
        if (characters.PortraitRequests.Count > 0) characters.DrawPortraits();
        if (characters.StageTexture is { } stage) host.Player.SetUiTexture(CharacterEditorPanel.StageTexture, stage.Texture, stage.Sampled);
    }

    /// <summary>
    /// The platform under the edited character (<see cref="Meitou.Data.World.WorldObjectLayout.EditorPlatformMesh"/>): its stage frame is the
    /// character's turned half round, as the original stands the characters on it turned so. The objects keep streaming meanwhile (the world's frame,
    /// which would, is not drawn), and the platform is drawn into the stage picture.
    /// </summary>
    void DrawEditorPlatform(CharacterId character, CharacterRenderer characters)
    {
        if (host.ActiveObjects is not { } objects || host.PopData is not { } data || characters.StageView is not { } stage
                || characters.StageDrawTarget is not { } target)
            return;
        long epoch = host.Session.Epoch;
        if (!PlatformMatches(_editorPlatformFor, epoch, character))
        {
            _editorPlatformFor = (epoch, character);
            objects.SetStageProp(WorldObjectLayout.EditorPlatformMesh(data.Db, Matrix4x4.CreateRotationY(MathF.PI) * stage.Feet));
        }
        objects.Update(stage.Eye);
        objects.DrawStageProp(target.Colour, target.Depth, stage.ViewProjection, stage.Eye, stage.Light, target.FogDistance, characters);
    }

    /// <summary>
    /// The editor has closed: the platform goes, and the close-up looks warmed for it and never shown are dropped.
    /// </summary>
    /// <summary>
    /// Debug (<c>studio size</c>): the stage picture's size in place of the window's.
    /// </summary>
    internal (int Width, int Height)? StudioSize { get; set; }

    /// <summary>
    /// Debug (<c>studio shot</c>): where the next frame's stage picture goes.
    /// </summary>
    internal string? StudioShot { get; set; }

    /// <summary>
    /// The stage picture and the file <c>studio shot</c> asked for, to be saved at the end of the frame (the ask is taken); null when none is due.
    /// </summary>
    internal (GpuTexture Picture, string Path)? TakeStudioShot()
    {
        if (StudioShot is not { } path || host.ActiveCharacters?.StageTexture is not { } stage) return null;
        StudioShot = null;
        return (stage.Texture, path);
    }

    /// <summary>
    /// Saves the stage picture <c>studio shot</c> asked for, at the end of the frame.
    /// </summary>
    internal void SaveStudioShot(GpuContext context)
    {
        if (TakeStudioShot() is not { } shot) return;
        FramebufferCapture.SavePng(context, shot.Picture, shot.Path, shot.Picture.Desc.Width, shot.Picture.Desc.Height);
    }

    /// <summary>
    /// Whether the cached stage platform (<paramref name="placed"/>) already matches <paramref name="character"/> in world
    /// <paramref name="epoch"/>.
    /// </summary>
    internal static bool PlatformMatches((long Epoch, CharacterId Character)? placed, long epoch, CharacterId character) =>
        placed is { } p && p.Epoch == epoch && p.Character == character;

    /// <summary>
    /// Drops the editor's stage and bar when a new world replaces the old one (for example New Game -> Esc -> New Game, where the editor stays open
    /// across the swap so the frame loop's closed-editor cleanup never runs; #3562).
    /// </summary>
    internal void ResetForNewWorld()
    {
        ClearEditorStage();
        Bar.ClearEditorBar();
    }

    internal void ClearEditorStage()
    {
        if (!_editorStaged) return;
        _editorStaged = false;
        host.Player.ClearUiTexture(CharacterEditorPanel.StageTexture);
        host.ActiveCharacters?.ReleaseCloseUps();
        if (_editorPlatformFor is null) return;
        _editorPlatformFor = null;
        host.ActiveObjects?.SetStageProp(null);
    }

    #endregion
}
