using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Host;

/// <summary>
/// Drives the Meitou UI Faction tab's live previews: a randomly rolled humanoid NPC wearing colourisable armour in the chosen faction dye
/// (rendered via <see cref="CharacterRenderer.StageRequest"/>) and a live-dyed inventory item icon (rendered via
/// <see cref="CharacterRenderer.LiveIcon"/>). Works identically on Vulkan and Metal.
/// </summary>
internal sealed class FactionDyePreviewHost(GameHost host)
{
    #region Constants & State

    /// <summary>
    /// External UI texture name for the live 3D NPC preview (<see cref="PlayerInterface.SetUiTexture"/>).
    /// </summary>
    public const string NpcTextureName = "meitou:faction-npc";

    /// <summary>
    /// External UI texture name for the live-dyed inventory item preview (<see cref="PlayerInterface.SetUiTexture"/>).
    /// </summary>
    public const string ItemTextureName = "meitou:faction-item";

    /// <summary>
    /// High draw-key bit reserved for the faction dye preview NPC (distinct from grid picker 51, record portraits 52, hatless 53, prefetch 55).
    /// </summary>
    internal const long DrawKeyBit = 1L << 54;

    /// <summary>
    /// The NPC preview's vertical field of view: 38 degrees, in radians as <see cref="EditorStageRequest.FieldOfView"/> takes it.
    /// </summary>
    const float NpcFieldOfView = 38 * MathF.PI / 180;

    /// <summary>
    /// Database the cached colourisable item and NPC pools were built from.
    /// </summary>
    GameDatabase? _database;

    /// <summary>
    /// Value of <see cref="ItemColours.ColouriseAll"/> when the cached pools were built.
    /// </summary>
    bool _colouriseAll;

    /// <summary>
    /// Humanoid CHARACTER records eligible for random NPC preview rolls.
    /// </summary>
    readonly List<GameRecord> _characters = [];

    /// <summary>
    /// Colourisable ARMOUR records grouped by slot for dressing the preview NPC.
    /// </summary>
    readonly List<GameRecord> _bodyArmours = [];

    /// <summary>
    /// Colourisable leg ARMOUR records.
    /// </summary>
    readonly List<GameRecord> _legArmours = [];

    /// <summary>
    /// Colourisable hat ARMOUR records.
    /// </summary>
    readonly List<GameRecord> _hatArmours = [];

    /// <summary>
    /// Colourisable boot ARMOUR records.
    /// </summary>
    readonly List<GameRecord> _bootArmours = [];

    /// <summary>
    /// Colourisable shirt ARMOUR records.
    /// </summary>
    readonly List<GameRecord> _shirtArmours = [];

    /// <summary>
    /// Colourisable ARMOUR records whose 3D mesh renders as an inventory icon.
    /// </summary>
    readonly List<GameRecord> _iconArmours = [];

    /// <summary>
    /// Monotonic generation bumped each time a new random NPC is rolled so its draw key is unique.
    /// </summary>
    uint _generation;

    /// <summary>
    /// Background build task for the current preview NPC look.
    /// </summary>
    Task<CharacterAppearance?>? _lookTask;

    /// <summary>
    /// Latest ready preview NPC appearance.
    /// </summary>
    CharacterAppearance? _look;

    /// <summary>
    /// Current index in <see cref="_iconArmours"/> shown in the inventory item preview.
    /// </summary>
    int _itemIndex;

    /// <summary>
    /// Latest requested preview primary RGB colour (<c>0xRRGGBB</c>).
    /// </summary>
    int _color1 = 0x9E2B25;

    /// <summary>
    /// Latest requested preview secondary RGB colour (<c>0xRRGGBB</c>).
    /// </summary>
    int _color2 = 0x3B3028;

    /// <summary>
    /// Current orbit yaw of the preview NPC camera (radians).
    /// </summary>
    float _yaw = 0.28f;

    /// <summary>
    /// Requested pixel dimensions of the 3D NPC preview target.
    /// </summary>
    int _width, _height;

    /// <summary>
    /// Whether the Meitou UI Faction tab requested the preview on the most recent UI frame.
    /// </summary>
    bool _requestedThisFrame;

    /// <summary>
    /// Whether the preview was active on the previous frame (used to release renderer requests cleanly on close).
    /// </summary>
    bool _wasActive;

    #endregion

    #region UI Entry Points

    /// <summary>
    /// Updates the desired live preview colours, NPC orbit yaw, and NPC viewport pixel size for the current UI frame.
    /// </summary>
    public void RequestPreview(int color1, int color2, float yaw, int width, int height)
    {
        _color1 = color1 & 0xFFFFFF;
        _color2 = color2 & 0xFFFFFF;
        _yaw = yaw;
        _width = Math.Clamp(width, 64, 1024);
        _height = Math.Clamp(height, 64, 1024);
        _requestedThisFrame = true;

        EnsurePools();
        if (_look is null && _lookTask is null) RandomizeNpc();
    }

    /// <summary>
    /// Rolls a fresh random humanoid NPC wearing colourisable armour in the current preview colours.
    /// </summary>
    public void RandomizeNpc()
    {
        EnsurePools();
        if (_characters.Count == 0 || host.Install is not { } install || _database is not { } db) return;

        var rng = Random.Shared;
        var dye = ItemColours.CustomRecord(_color1, _color2);
        var body = Pick(_bodyArmours, rng);
        var legs = Pick(_legArmours, rng);
        var boots = Pick(_bootArmours, rng);
        var shirt = Pick(_shirtArmours, rng);
        var hat = rng.Next(2) == 0 ? Pick(_hatArmours, rng) : null;

        if (body is not null)
        {
            int idx = _iconArmours.IndexOf(body);
            if (idx >= 0) _itemIndex = idx;
        }

        // Try up to 8 character records in case a mod record has missing meshes.
        var candidates = new GameRecord[Math.Min(8, _characters.Count)];
        for (int i = 0; i < candidates.Length; i++) candidates[i] = _characters[rng.Next(_characters.Count)];
        int seed = rng.Next();
        string installRoot = install.Root;

        _generation++;
        _lookTask = Task.Run(() => BuildRandomNpc(db, installRoot, candidates, seed, dye, body, legs, boots, shirt, hat));
    }

    /// <summary>
    /// Advances the inventory item preview to the next colourisable armour item.
    /// </summary>
    public void NextPreviewItem()
    {
        EnsurePools();
        if (_iconArmours.Count == 0) return;
        _itemIndex = (_itemIndex + 1) % _iconArmours.Count;
    }

    /// <summary>
    /// Returns the display name and inventory cell footprint (<c>Width</c> x <c>Height</c>) of the currently previewed armour item.
    /// </summary>
    public (string Name, int Width, int Height) CurrentPreviewItem()
    {
        EnsurePools();
        if (_iconArmours.Count == 0) return ("", 2, 3);

        var item = _iconArmours[_itemIndex % _iconArmours.Count];
        int w = Math.Max(1, item.GetInt("inventory footprint width", 2));
        int h = Math.Max(1, item.GetInt("inventory footprint height", 3));
        return (item.Name, w, h);
    }

    #endregion

    #region Frame Sync & Draw List

    /// <summary>
    /// Submits the preview NPC as a hidden character instance when the Faction tab preview is active.
    /// </summary>
    internal void AddInstances(CharacterDrawList list, Vector3 eye)
    {
        PollLookTask();
        if (!_wasActive || _look is null || host.Player.CharacterEditor.EditorOpen) return;

        list.Add(new CharacterInstance(DrawKeyBit | _generation, _look, eye, 0f, [])
        {
            Hidden = true,
            FullRateAnimation = true,
            IsPlayer = true,
        });
    }

    /// <summary>
    /// Synchronizes renderer requests and external UI textures once per world frame (both Vulkan and Metal).
    /// </summary>
    internal void SyncFrame()
    {
        PollLookTask();
        bool active = _requestedThisFrame && host.Player.NativeMeitouHud && !host.Player.CharacterEditor.EditorOpen
            && !host.Player.TitleOpen && host.Player.UiVisible;
        _requestedThisFrame = false;

        var characters = host.ActiveCharacters;
        if (characters is null)
        {
            if (_wasActive) ClearTextures();
            return;
        }

        if (!active)
        {
            if (_wasActive)
            {
                if (characters.StageRequest is { } sr && (sr.Key & DrawKeyBit) != 0) characters.StageRequest = null;
                characters.StageDyeOverride = null;
                characters.LiveIcon = null;
                ClearTextures();
            }
            return;
        }

        _wasActive = true;
        bool stageResized = RequestStage(characters);
        bool iconReplaced = RequestIcon(characters);
        PublishTextures(characters, stageResized, iconReplaced);
    }

    /// <summary>
    /// Takes the preview's textures out of the UI, so no pass samples them once the renderer disposes them, and marks the preview inactive.
    /// </summary>
    void ClearTextures()
    {
        host.Player.ClearUiTexture(NpcTextureName);
        host.Player.ClearUiTexture(ItemTextureName);
        _wasActive = false;
    }

    /// <summary>
    /// Asks the renderer for the preview NPC's stage; whether the stage it holds is of another size (the renderer replaces it this frame).
    /// </summary>
    bool RequestStage(CharacterRenderer characters)
    {
        if (_look is null || _width <= 0 || _height <= 0) return false;

        long key = DrawKeyBit | _generation;
        bool resized = characters.StageTexture is { } current
            && (current.Texture.Desc.Width != _width || current.Texture.Desc.Height != _height);
        characters.StageRequest = new EditorStageRequest(key, _width, _height, _yaw, Elevation: 0.08f, Distance: 25f,
            Head: false, FieldOfView: NpcFieldOfView, ShiftX: 0f);
        characters.StageDyeOverride = (key, _color1, _color2);
        return resized;
    }

    /// <summary>
    /// Asks the renderer for the shown armour's live icon; whether it held another item's or material's icon (replaced this frame).
    /// </summary>
    bool RequestIcon(CharacterRenderer characters)
    {
        if (_iconArmours.Count == 0) return false;

        var item = _iconArmours[_itemIndex % _iconArmours.Count];
        var next = new LiveIconRequest(item.StringId, "", _color1, _color2);
        bool replaced = characters.LiveIcon is { } prev && (prev.Record != next.Record || prev.Material != next.Material);
        characters.LiveIcon = next;
        return replaced;
    }

    /// <summary>
    /// Hands the UI the stage and icon textures, or takes them out while the renderer is replacing them.
    /// </summary>
    void PublishTextures(CharacterRenderer characters, bool stageResized, bool iconReplaced)
    {
        if (_look is not null && !stageResized && characters.StageTexture is { } stage)
            host.Player.SetUiTexture(NpcTextureName, stage.Texture, stage.Sampled);
        else
            host.Player.ClearUiTexture(NpcTextureName);

        if (!iconReplaced && characters.LiveIconTexture is { } icon) host.Player.SetUiTexture(ItemTextureName, icon.Texture, icon.Sampled);
        else host.Player.ClearUiTexture(ItemTextureName);
    }

    #endregion

    #region Pool Building & NPC Construction

    /// <summary>
    /// Polls the background NPC build task and publishes the finished look when ready.
    /// </summary>
    void PollLookTask()
    {
        if (_lookTask is not { IsCompleted: true }) return;

        if (_lookTask.IsCompletedSuccessfully && _lookTask.Result is { } built) _look = built;
        _lookTask = null;
    }

    /// <summary>
    /// Lazily scans the active <see cref="GameDatabase"/> for humanoid NPC records and colourisable armour items.
    /// </summary>
    void EnsurePools()
    {
        var db = host.Scene.Database;
        if (db is null || (ReferenceEquals(_database, db) && _colouriseAll == ItemColours.ColouriseAll)) return;

        _database = db;
        _colouriseAll = ItemColours.ColouriseAll;
        _characters.Clear();
        _bodyArmours.Clear();
        _legArmours.Clear();
        _hatArmours.Clear();
        _bootArmours.Clear();
        _shirtArmours.Clear();
        _iconArmours.Clear();
        _look = null;
        _lookTask = null;
        _itemIndex = 0;

        foreach (var r in db.OfType(FcsRecordType.Character))
        {
            if (CharacterGenerator.RaceCandidates(r).Count > 0) _characters.Add(r);
        }

        var otherIcons = new List<GameRecord>();
        foreach (var r in db.OfType(FcsRecordType.Armour))
        {
            if (ItemColours.IsExempt(r, playerFaction: true)) continue;
            var spec = ItemIcons.MaterialOf(db, r, "");
            if (spec?.GetPath("color map") is not { Length: > 0 }) continue;
            if (r.GetPath("mesh").Length == 0 && r.GetPath("vest texture").Length == 0) continue;

            var slot = r.Ints.ContainsKey("slot") ? (AttachSlot)r.GetInt("slot") : AttachSlot.Body;
            switch (slot)
            {
                case AttachSlot.Body: _bodyArmours.Add(r); break;
                case AttachSlot.Legs: _legArmours.Add(r); break;
                case AttachSlot.Hat: _hatArmours.Add(r); break;
                case AttachSlot.Boots: _bootArmours.Add(r); break;
                case AttachSlot.Shirt: _shirtArmours.Add(r); break;
            }

            if (ItemIcons.Renders(r) && ItemIconStyle.MeshOf(r).Length > 0)
            {
                if (slot == AttachSlot.Body) _iconArmours.Add(r);
                else otherIcons.Add(r);
            }
        }

        _iconArmours.AddRange(otherIcons);
    }

    /// <summary>
    /// Builds a random humanoid NPC appearance dressed in the supplied colourisable armour pieces.
    /// </summary>
    static CharacterAppearance? BuildRandomNpc(GameDatabase db, string installRoot, GameRecord[] candidates, int seed,
        GameRecord dye, GameRecord? body, GameRecord? legs, GameRecord? boots, GameRecord? shirt, GameRecord? hat)
    {
        foreach (var character in candidates)
        {
            try
            {
                var rolled = CharacterGenerator.Generate(db, installRoot, character, seed);
                var loadout = new Loadout
                {
                    Seed = seed,
                    Race = rolled.Race,
                    Female = rolled.Female,
                    Appearance = rolled.Appearance,
                };
                if (body is not null) loadout.Clothing.Add(new LoadoutItem(body) { Colour = dye });
                if (legs is not null) loadout.Clothing.Add(new LoadoutItem(legs) { Colour = dye });
                if (boots is not null) loadout.Clothing.Add(new LoadoutItem(boots) { Colour = dye });
                if (shirt is not null) loadout.Clothing.Add(new LoadoutItem(shirt) { Colour = dye });
                if (hat is not null) loadout.Clothing.Add(new LoadoutItem(hat) { Colour = dye });

                var built = CharacterAppearance.Build(db, installRoot, character.StringId, new CharacterOptions { Loadout = loadout });
                if (built is { Parts.Count: > 0 }) return built;
            }
            catch
            {
                // Skip any malformed mod character record and try the next candidate.
            }
        }

        return null;
    }

    /// <summary>
    /// Picks a random record from <paramref name="list"/>, or null when empty.
    /// </summary>
    static GameRecord? Pick(List<GameRecord> list, Random rng) =>
        list.Count > 0 ? list[rng.Next(list.Count)] : null;

    #endregion
}
