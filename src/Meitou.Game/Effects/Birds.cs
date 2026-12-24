using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Terrain;
using Meitou.Simulation;

namespace Meitou.Game.Effects;

/// <summary>
/// The birds (docs/game/birds.md): they fly on the display's real time (the original's <c>BirdManager</c> thread is kicked with the real dt), and the
/// flocks are those the camera's BIOME_GROUP lists.
/// </summary>
sealed class Birds(GameHost host)
{
    #region Flight

    /// <summary>
    /// Largest time step handed to the birds per frame (seconds): prevents a load hitch or alt-tab stall from warping flocks across the map or
    /// overshooting turns (#3056).
    /// </summary>
    const float MaxFrameDt = 0.5f;

    /// <summary>
    /// The flocks, made on the first frame with game data (<see cref="CreateFlocks"/>).
    /// </summary>
    BirdFlocks? _flocks;

    /// <summary>
    /// The flocks, once made (the agent channel's <c>birds</c>).
    /// </summary>
    internal BirdFlocks? Flocks => _flocks;

    /// <summary>
    /// The weather areas' BIOME_GROUPs by cell; null when their file is missing or broken (no cell lists a kind, so no birds spawn).
    /// </summary>
    Data.Gameplay.BiomeMap? _areas;
    /// <summary>
    /// The thread the step runs on.
    /// </summary>
    BirdThread? _step;
    /// <summary>
    /// Whether a step has been started, so there are flocks to show.
    /// </summary>
    bool _started;
    /// <summary>
    /// The real time (seconds) of the last step's inputs; NaN before the first, whose dt is 0.
    /// </summary>
    double _clock = double.NaN;
    /// <summary>
    /// The terrain heights the birds fly over, refreshed from the terrain renderer each step.
    /// </summary>
    readonly TerrainHeights _heights = new();

    /// <summary>
    /// The inputs of the step running beside the frame. Real seconds since the last step.
    /// </summary>
    float _dt;
    /// <summary>
    /// The camera's eye and the camera controller's target (where new flocks look).
    /// </summary>
    Vector3 _eye, _focus;
    /// <summary>
    /// The view's six planes, normals inwards and normalised.
    /// </summary>
    Vector4[]? _planes;

    /// <summary>
    /// Once a frame: shows the flocks of the last step and starts the next one beside the frame. Its flocks are shown one frame late (the original's
    /// thread is as loose), and a step still running when the next frame starts is left to finish. Stills and the duel step in the frame.
    /// </summary>
    internal void UpdateBirds(float aspect)
    {
        if (host.Scene.Database is not { } db)
        {
            host.Gpu.BirdPieces.Clear();
            return;
        }

        var flocks = _flocks ?? CreateFlocks(db);
        bool async = host.WorldOptions.Screenshot is null && !host.Duel.IsDuel;
        if (_step!.Busy) return;
        if (_started && async) ShowFlocks(flocks);

        FollowAreas(flocks);
        UpdateAttractors(db);
        SetStepInputs(aspect);
        _started = true;

        if (async)
        {
            _step.Start();
        }
        else
        {
            flocks.Update(_dt, _eye, _focus, _planes);
            ShowFlocks(flocks);
        }
    }

    /// <summary>
    /// Reads the flock kinds and the weather areas (none when their file is missing or broken), and makes the step's thread.
    /// </summary>
    BirdFlocks CreateFlocks(Data.GameDatabase db)
    {
        var kinds = Data.Gameplay.BirdFlockData.LoadAll(db);
        try
        {
            _areas = Data.Gameplay.BiomeMap.Create(Data.Gameplay.BiomeGroupData.LoadAll(db), Data.World.WeatherAreas.Load(host.Install));
        }
        catch (Exception e) when (e is IOException or FormatException)
        {
            _areas = null;
        }

        var flocks = _flocks = new BirdFlocks(kinds, _heights.HeightAt, GroupIdOfCell);
        _step = new BirdThread(() => flocks.Update(_dt, _eye, _focus, _planes));
        return flocks;
    }

    /// <summary>
    /// Hands the flocks' pieces to the renderer; a mesh is loaded when first asked for.
    /// </summary>
    void ShowFlocks(BirdFlocks flocks)
    {
        var gpu = host.Gpu;
        gpu.BirdPieces.Clear();
        flocks.AddPieces(gpu.BirdPieces, mesh => gpu.Debris?.Centre(mesh));
    }

    /// <summary>
    /// Sets the step's inputs: the real seconds since the last, the camera's eye and target, the view's planes and the terrain heights.
    /// </summary>
    void SetStepInputs(float aspect)
    {
        double now = host.EffectSeconds;   // still in a paused photo
        _dt = double.IsNaN(_clock) ? 0 : MathF.Min((float)Math.Max(now - _clock, 0), MaxFrameDt);
        _clock = now;

        _eye = host.Camera.Eye;
        _focus = host.Camera.Target;
        _planes = Frustum(aspect);
        _heights.Refresh(host.Gpu.Terrain);
    }

    /// <summary>
    /// Puts the area patches the world in play published in force over the birds' map (docs/game/map-patches.md) and, when they changed, makes the
    /// flocks' amounts per cell again. While no step runs; one reference check while they stay the same.
    /// </summary>
    void FollowAreas(BirdFlocks flocks)
    {
        if (_areas is not { } areas) return;

        var before = areas.Patches;
        areas.Use(Data.World.TerrainEditLayer.Shared.Maps.Area);
        if (!ReferenceEquals(areas.Patches, before)) flocks.Repaint(GroupIdOfCell);
    }

    /// <summary>
    /// The BIOME_GROUP id of weather cell (<paramref name="cx"/>, <paramref name="cz"/>); null without areas or a group.
    /// </summary>
    string? GroupIdOfCell(int cx, int cz) => _areas is { } areas && areas.GroupOf(cx, cz) is >= 0 and var g ? areas.Groups[g].Id : null;

    /// <summary>
    /// The view's six planes, normals inwards and normalised (Ogre's cached frustum planes, as the birds' distance test takes them).
    /// </summary>
    Vector4[] Frustum(float aspect)
    {
        var camera = host.Camera;
        var planes = WorldCamera.FrustumPlanes(camera.View * camera.Projection(aspect, camera.Near, camera.ViewDistance));
        for (int i = 0; i < planes.Length; i++)
            planes[i] /= new Vector3(planes[i].X, planes[i].Y, planes[i].Z).Length();

        return planes;
    }

    #endregion

    #region Attractors

    /// <summary>
    /// The snapshot's buildings revision the building attractors were read at; -1 to read them again.
    /// </summary>
    long _buildingsRevision = -1;
    /// <summary>
    /// The epoch of the world the attractors were read for; a new one starts over.
    /// </summary>
    long _attractorsFor;
    /// <summary>
    /// The level's attractor sources being read off the main thread; null once taken or without world objects.
    /// </summary>
    Task<List<(string Key, Data.GameRecord Record, Vector3 Position)>>? _levelSources;
    /// <summary>
    /// The attractors of the player's completed buildings, and those of the level's buildings and map features.
    /// </summary>
    readonly List<BirdAttractor> _buildingAttractors = [], _levelAttractors = [];
    /// <summary>
    /// The animals' attractors and all of the frame's, handed to the flocks (scratch, filled again each frame).
    /// </summary>
    readonly List<BirdAttractor> _animalAttractors = [], _allAttractors = [];
    /// <summary>
    /// Whether the last frame had animal attractors, so their going away is handed on too.
    /// </summary>
    bool _hadAnimals;

    /// <summary>
    /// The <c>bird attractor</c> references of the objects the original registers them for (<c>FUN_140263700</c>, on a building's, map feature's or
    /// animal's creation): the player's standing buildings, the level's buildings and map features (read once off the main thread) and every animal,
    /// which carries its own as it moves.
    /// </summary>
    void UpdateAttractors(Data.GameDatabase db)
    {
        var snapshot = host.Session.CurrentSnapshot;
        bool changed = ResetForNewWorld();
        changed |= TakeLevelAttractors();
        changed |= UpdateBuildingAttractors(db, snapshot);

        _animalAttractors.Clear();
        foreach (var c in snapshot.Characters)
        {
            if (c.Animal && db.Find(c.RecordId) is { } animal) AddAttractors(_animalAttractors, c.Id, animal, c.Position);
        }

        if (changed || _animalAttractors.Count > 0 || _hadAnimals) HandAttractors();

        _hadAnimals = _animalAttractors.Count > 0;
    }

    /// <summary>
    /// Hands the buildings', the level's and the animals' attractors to the flocks, in that order.
    /// </summary>
    void HandAttractors()
    {
        _allAttractors.Clear();
        _allAttractors.AddRange(_buildingAttractors);
        _allAttractors.AddRange(_levelAttractors);
        _allAttractors.AddRange(_animalAttractors);
        _flocks!.SetAttractors(_allAttractors);
    }

    /// <summary>
    /// A new world starts reading its level's attractors and lists its buildings again.
    /// </summary>
    bool ResetForNewWorld()
    {
        if (_attractorsFor == host.Session.Epoch) return false;

        _attractorsFor = host.Session.Epoch;
        _levelAttractors.Clear();
        _levelSources = host.Scene.Objects is { } objects ? Task.Run(objects.BirdAttractorSources) : null;
        _buildingsRevision = -1;
        return true;
    }

    /// <summary>
    /// Takes the level's attractors once their read has finished; true when it did.
    /// </summary>
    bool TakeLevelAttractors()
    {
        if (_levelSources is not { IsCompletedSuccessfully: true } read) return false;

        foreach (var (key, record, at) in read.Result)
            AddAttractors(_levelAttractors, key, record, at);

        _levelSources = null;
        return true;
    }

    /// <summary>
    /// Reads the player's completed buildings' attractors again when the buildings changed; true when it did.
    /// </summary>
    bool UpdateBuildingAttractors(Data.GameDatabase db, WorldSnapshot snapshot)
    {
        if (snapshot.VisibleBuildingsRevision == _buildingsRevision) return false;

        _buildingsRevision = snapshot.VisibleBuildingsRevision;
        _buildingAttractors.Clear();
        foreach (var building in snapshot.Buildings)
        {
            if (building.Complete && db.Find(building.Record) is { } record)
                AddAttractors(_buildingAttractors, building.Id, record, building.Position);
        }

        return true;
    }

    /// <summary>
    /// Adds the record's <c>bird attractor</c> references at <paramref name="at"/>, keyed by owner and kind.
    /// </summary>
    static void AddAttractors(List<BirdAttractor> into, object owner, Data.GameRecord record, Vector3 at)
    {
        foreach (var link in record.GetReferences("bird attractor"))
            into.Add(new BirdAttractor((owner, link.TargetStringId), link.TargetStringId, at, link.Values.Value0, link.Values.Value1));
    }

    #endregion
}
