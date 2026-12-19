using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation.Population;

namespace Meitou.Game.Host;

/// <summary>
/// Meitou: the live preview of the custom start's selected character (<see cref="Meitou.Game.Title.CustomStartPreview"/>): the character's rolled
/// look dressed in its picked race and gear (<see cref="StartKitDressing.Look"/>), drawn alone by the character editor's stage
/// (<see cref="CharacterRenderer.StageRequest"/>) and handed to the UI as a texture. Works on the title and in a running game, on Vulkan and Metal.
/// </summary>
internal sealed class CustomStartPreviewHost(GameHost host)
{
    #region Request

    /// <summary>
    /// External UI texture name of the preview (<see cref="PlayerInterface.SetUiTexture"/>).
    /// </summary>
    public const string TextureName = "meitou:custom-start-character";

    /// <summary>
    /// High draw-key bit reserved for the preview character (distinct from grid picker 51, record portraits 52, hatless 53, faction dye 54, prefetch
    /// 55).
    /// </summary>
    const long DrawKeyBit = 1L << 50;

    /// <summary>
    /// The preview's vertical field of view: 34 degrees, in radians as <see cref="EditorStageRequest.FieldOfView"/> takes it.
    /// </summary>
    const float FieldOfView = 34 * MathF.PI / 180;

    /// <summary>
    /// What the shown look is made of: the record, seed and kit of the last request (<see cref="KeyOf"/>).
    /// </summary>
    string _key = "";

    /// <summary>
    /// The background build of the requested look; a newer request replaces it.
    /// </summary>
    Task<CharacterAppearance?>? _building;

    /// <summary>
    /// The look on show; null before the first is ready.
    /// </summary>
    CharacterAppearance? _look;

    /// <summary>
    /// The newest built look, listed hidden while the renderer prepares it; it replaces <see cref="_look"/> once prepared, so the preview never
    /// blinks out.
    /// </summary>
    CharacterAppearance? _pending;

    /// <summary>
    /// Bumped with each look taken on show, so its draw key is new; the pending look is listed under the next one.
    /// </summary>
    uint _generation;

    /// <summary>
    /// The appearance source the looks are made by, and the database it reads.
    /// </summary>
    (GeneratedAppearances Source, GameDatabase Db)? _appearances;

    /// <summary>
    /// The camera's turn round the character (radians), as last requested.
    /// </summary>
    float _yaw;

    /// <summary>
    /// The picture's size in pixels, as last requested.
    /// </summary>
    int _width, _height;

    /// <summary>
    /// Whether the UI asked for the preview on the latest frame, and whether it was shown on the frame before.
    /// </summary>
    bool _requestedThisFrame, _wasActive;

    /// <summary>
    /// Asks for this frame's preview of CHARACTER (or ANIMAL_CHARACTER) <paramref name="recordId"/> rolled from <paramref name="seed"/> and dressed
    /// in <paramref name="kit"/>, turned by <paramref name="yaw"/>, at <paramref name="width"/> x <paramref name="height"/> pixels; a new kit starts
    /// building its look in the background.
    /// </summary>
    public void Request(string recordId, StartKit kit, int seed, float yaw, int width, int height)
    {
        _yaw = yaw;
        _width = Math.Clamp(width, 64, 1024);
        _height = Math.Clamp(height, 64, 1024);
        _requestedThisFrame = true;

        string key = KeyOf(recordId, kit, seed);
        if (key == _key) return;

        _key = key;
        StartBuild(recordId, kit, seed);
    }

    /// <summary>
    /// The identity of a look: its record, seed, grade, race and every gear pick.
    /// </summary>
    static string KeyOf(string recordId, StartKit kit, int seed) =>
        string.Join('|', recordId, seed, kit.Grade, kit.Race, kit.Animal, kit.Weapon, kit.Sidearm, kit.Crossbow, kit.Backpack,
            string.Join(',', kit.Clothing));

    /// <summary>
    /// Starts building the requested look in the background.
    /// </summary>
    void StartBuild(string recordId, StartKit kit, int seed)
    {
        if (Appearances() is not { } made) return;

        var (source, db) = made;
        _building = Task.Run(() => BuildLook(source, db, recordId, kit, seed));
    }

    /// <summary>
    /// The appearance source over the front end's game data and the install, made again when the data changes; null without either.
    /// </summary>
    (GeneratedAppearances Source, GameDatabase Db)? Appearances()
    {
        if (host.Player.Frontend.GameData is not { } db || host.Install is not { } install) return null;
        if (_appearances is { } made && ReferenceEquals(made.Db, db)) return made;

        _appearances = (new GeneratedAppearances(db, install.Root), db);
        return _appearances;
    }

    /// <summary>
    /// An animal's look wearing the kit's bag, or a person's rolled look dressed in the kit, as the start makes them.
    /// </summary>
    static CharacterAppearance? BuildLook(GeneratedAppearances source, GameDatabase db, string recordId, StartKit kit, int seed)
    {
        if (kit.Animal is { } animal) return source.CreateAnimal(animal, kit.Backpack);

        return StartKitDressing.Look(source, db, recordId, null, seed, kit);
    }

    #endregion

    #region Frame

    /// <summary>
    /// Lists the preview character, hidden from the world, while the preview is shown.
    /// </summary>
    internal void AddInstances(CharacterDrawList list, Vector3 eye)
    {
        if (!_wasActive || host.Player.CharacterEditor.EditorOpen) return;

        if (_look is not null) list.Add(Instance(DrawKeyBit | _generation, _look, eye));
        if (_pending is not null) list.Add(Instance(DrawKeyBit | (_generation + 1), _pending, eye));
    }

    /// <summary>
    /// A hidden, fully animated player-lit instance of <paramref name="look"/> under <paramref name="key"/>.
    /// </summary>
    static CharacterInstance Instance(long key, CharacterAppearance look, Vector3 eye) =>
        new(key, look, eye, 0f, [])
        {
            Hidden = true,
            FullRateAnimation = true,
            IsPlayer = true,
        };

    /// <summary>
    /// Once per frame before the draw (the title's and the world's, on both backends): asks the renderer for the stage while the UI requested the
    /// preview this frame, and hands the UI its picture; lets both go once it stops asking.
    /// </summary>
    internal void SyncFrame()
    {
        bool active = _requestedThisFrame && host.Player.UiVisible && !host.Player.CharacterEditor.EditorOpen;
        _requestedThisFrame = false;

        if (host.ActiveCharacters is not { } characters)
        {
            if (_wasActive) Release(null);
            return;
        }

        if (!active)
        {
            if (_wasActive) Release(characters);
            return;
        }

        _wasActive = true;
        PollBuild(characters);
        PromotePending(characters);
        bool resized = RequestStage(characters);
        Publish(characters, resized);
    }

    /// <summary>
    /// The preview alone, for a frame that draws none of the world (the Faithful title, <see cref="SceneTransitions.TitleHidesWorld"/>): only the
    /// preview character is listed and posed, from <paramref name="width"/> x <paramref name="height"/> at <paramref name="fieldOfView"/> as the
    /// original stage's editor sets the view (<see cref="Meitou.Game.Editor.CharacterEditorHost.DrawEditorStage"/>), and drawn into the stage picture.
    /// </summary>
    internal void DrawAlone(int width, int height, float fieldOfView)
    {
        if (!_wasActive || host.ActiveCharacters is not { StageRequest: { } request } characters || (request.Key & DrawKeyBit) == 0) return;

        PoseAlone(characters, width, height, fieldOfView);
        characters.DrawStage();
        characters.ResolveStage();
    }

    /// <summary>
    /// Updates the renderer over the preview character alone: the world's characters, which this frame does not draw, are left out of its list.
    /// </summary>
    void PoseAlone(CharacterRenderer characters, int width, int height, float fieldOfView)
    {
        var eye = host.Camera.Eye;
        var gameplay = characters.Source;
        characters.Source = list => AddInstances(list, eye);
        try
        {
            characters.SetView(width, height, fieldOfView);
            characters.Update(eye);
        }
        finally
        {
            characters.Source = gameplay;
        }
    }

    /// <summary>
    /// Takes the finished build of the latest request as the pending look and has the renderer prepare it at once, as the character editor's.
    /// </summary>
    void PollBuild(CharacterRenderer characters)
    {
        if (_building is not { IsCompleted: true } done) return;

        _building = null;
        if (!done.IsCompletedSuccessfully || done.Result is not { } built) return;

        _pending = built;
        characters.PrefetchCloseUp(built);
    }

    /// <summary>
    /// Puts the pending look on show once the renderer has prepared it (the first one at once, so the preview shows while it loads).
    /// </summary>
    void PromotePending(CharacterRenderer characters)
    {
        if (_pending is not { } pending) return;
        if (_look is not null && !characters.IsPrepared(pending)) return;

        _look = pending;
        _pending = null;
        _generation++;
    }

    /// <summary>
    /// Asks the renderer for the preview's stage; whether the stage it holds is of another size (the renderer replaces it this frame).
    /// </summary>
    bool RequestStage(CharacterRenderer characters)
    {
        if (_look is null) return false;

        bool resized = characters.StageTexture is { } current
            && (current.Texture.Desc.Width != _width || current.Texture.Desc.Height != _height);
        characters.StageRequest = new EditorStageRequest(DrawKeyBit | _generation, _width, _height, _yaw, Elevation: 0.08f, Distance: 25f,
            Head: false, FieldOfView: FieldOfView, ShiftX: 0f);
        return resized;
    }

    /// <summary>
    /// Hands the UI the stage picture, or takes it out while there is no look or the renderer is replacing it.
    /// </summary>
    void Publish(CharacterRenderer characters, bool resized)
    {
        if (_look is not null && !resized && characters.StageTexture is { } stage)
            host.Player.SetUiTexture(TextureName, stage.Texture, stage.Sampled);
        else
            host.Player.ClearUiTexture(TextureName);
    }

    /// <summary>
    /// Stops the preview: drops its stage request (when it is still the preview's) and takes its picture out of the UI before the renderer may
    /// dispose it.
    /// </summary>
    void Release(CharacterRenderer? characters)
    {
        if (characters?.StageRequest is { } request && (request.Key & DrawKeyBit) != 0) characters.StageRequest = null;

        host.Player.ClearUiTexture(TextureName);
        _wasActive = false;

        // The next opening builds its look afresh (the game data may have changed meanwhile).
        _key = "";
    }

    #endregion
}
