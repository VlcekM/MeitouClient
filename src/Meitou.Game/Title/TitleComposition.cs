using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Title;

/// <summary>
/// The Meitou title's view: a spot of the real world in the Okran's Pride region, drawn by the world's own renderers, with a wanderer
/// and a road fight staged in it, and the sun turned to the right of the frame (<see cref="SkyClock.SunTurn"/>).
/// </summary>
sealed class TitleComposition
{
    /// <summary>
    /// Okran's Pride, the title's own view, as a viewer camera code (Ctrl+C in the viewer): target, yaw, pitch and distance.
    /// </summary>
    internal const string OkransPride = "01D8183CC7662DD3442850C8C60D2BA740BE448EBDEE49D345";

    /// <summary>
    /// The view the title shows: <see cref="OkransPride"/>, or the one "Main menu scene: Where you left off" chose (<see cref="TitleSpots"/>).
    /// </summary>
    internal static string Spot { get; set; } = OkransPride;

    /// <summary>
    /// Whether the active title view is the default Okran's Pride scene (<see cref="OkransPride"/>).
    /// </summary>
    internal static bool IsDefaultSpot => string.Equals(Spot, OkransPride, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the active title view is staged indoors (no outdoor ridge plateau).
    /// </summary>
    internal static bool IsInteriorSpot => TitleSpots.Find(Spot)?.InteriorBuilding is not null;

    /// <summary>
    /// The title's lens: the game's.
    /// </summary>
    internal const float FieldOfView = Data.World.KenshiCamera.FieldOfView;

    /// <summary>
    /// The near plane's cap: the eye is ~350 units over the ground, which would put the near plane past the wanderer.
    /// </summary>
    const float NearPlane = 20;

    /// <summary>
    /// How far right of the view's centre the sun stands.
    /// </summary>
    const float SunBearing = 26 * MathF.PI / 180;

    /// <summary>
    /// Where the wanderer looks: this far right of the view's heading (negative: left).
    /// </summary>
    const float WandererBearing = -10 * MathF.PI / 180;

    /// <summary>
    /// Where the wanderer stands: on the plateau under this point of a 16:9 frame (0..1 across, 0..1 down), else the ground under it.
    /// </summary>
    static readonly Vector2 WandererOnScreen = new(0.337f, 0.93f);

    /// <summary>
    /// Where the Beak Thing easter egg's Beak Thing waits on a 16:9 frame (<see cref="TitleAmbush"/>): on the ground under this point, off the right
    /// edge.
    /// </summary>
    static readonly Vector2 AmbushEntryOnScreen = new(1.1f, 0.84f);

    /// <summary>
    /// Where the Beak Thing easter egg throws the far pair on a 16:9 frame (<see cref="TitleAmbush"/>): onto the ground under this point.
    /// </summary>
    static readonly Vector2 AmbushLandingOnScreen = new(0.16f, 0.8f);

    /// <summary>
    /// The map feature whose terrain texturing the staged rocks borrow.
    /// </summary>
    const string RidgeLook = "CLiff_Curved.mesh";

    /// <summary>
    /// A level patch on the crown of FLatTop_Pillar01, in mesh space. Its height comes from the rendered triangles.
    /// </summary>
    static readonly Vector2 Footing = new(-30, -42);

    /// <summary>
    /// How far the moons are nudged from where the game puts them: left by about 15% of the big moon's size, up by a tenth.
    /// </summary>
    const float MoonsLeft = 2.4f * MathF.PI / 180, MoonsUp = 1.6f * MathF.PI / 180;

    /// <summary>
    /// The clouds' drift on the title (world units per second, right to left across the view): several times a windy day's.
    /// </summary>
    const float CloudSpeed = 125;

    /// <summary>
    /// The ghost-town ruin under the logo (houses and scrap piles the foliage system places round this x, z), and how far left across the view it is
    /// moved.
    /// </summary>
    static readonly Vector3 RuinCentre = new(-52860, 0, -22715);

    /// <summary>
    /// The ruin's radius round <see cref="RuinCentre"/>, and how far left it is moved.
    /// </summary>
    const float RuinRadius = 350, RuinMove = 400;

    /// <summary>
    /// Rocks and shrubs on the plateau, with their screen positions, yaw in degrees, scale and fraction sunk into the rock.
    /// </summary>
    static readonly (string Mesh, Vector2 Screen, float Yaw, float Scale, float Sink)[] RidgePieces =
    [
        ("Mesa_Zone_ScreeStones01.mesh", new(0.16f, 0.97f), 140, 0.03f, 0.5f),
        ("Rock_MenhirStone_01.mesh", new(0.24f, 0.88f), 40, 0.09f, 0.25f),

        // shrubs on the cliff top at the left, a tiny one by its edge on the right, and a few on the far edge at the left
        ("bush01.mesh", new(-0.04f, 0.8f), 40, 1.1f, 0.05f),
        ("shrub.mesh", new(0.09f, 0.79f), 160, 0.3f, 0.05f),
        ("shrubs&grass.mesh", new(0.15f, 0.86f), 90, 1.2f, 0.1f),
        ("bush01.mesh", new(0.43f, 0.87f), 220, 0.45f, 0.05f),
        ("bush01.mesh", new(0.03f, 0.715f), 0, 1.5f, 0.05f),
        ("shrub.mesh", new(0.2f, 0.715f), 30, 0.45f, 0.05f),
        ("shrubs&grass.mesh", new(0.12f, 0.72f), 60, 1.6f, 0.1f),
    ];

    /// <summary>
    /// The title view's camera pose (<see cref="Spot"/> decoded).
    /// </summary>
    internal static WorldCameraCode.Pose Pose =>
        WorldCameraCode.Decode(Spot) ?? throw new InvalidOperationException("TitleComposition.Spot is not a camera code");

    /// <summary>
    /// The view's target on the ground: the world is loaded round it when the game boots to the title.
    /// </summary>
    internal static (float X, float Z) Focus => (Pose.Target.X, Pose.Target.Z);

    /// <summary>
    /// The wanderer on the bar floor, the plateau or the ground under his screen point.
    /// </summary>
    public Vector3 Wanderer { get; }

    /// <summary>
    /// The wanderer's yaw: his back to the camera, looking out over the valley.
    /// </summary>
    public float WandererYaw { get; }

    /// <summary>
    /// The wanderer's look: the saved character's, else the sandbox character with the title's gear.
    /// </summary>
    public CharacterAppearance Appearance { get; }

    /// <summary>
    /// The saved character's body from its stats and hunger (null: the staged wanderer's own shape).
    /// </summary>
    public BodyBuild? SavedBuild { get; init; }

    /// <summary>
    /// Ashlands clearing to the right of the foreground ridge, above the bottom of the frame.
    /// </summary>
    internal Vector3? ChristmasClearing { get; }

    /// <summary>
    /// The road's three fight centres, projected onto the actual valley floor.
    /// </summary>
    public IReadOnlyList<Vector3> Fights { get; }

    /// <summary>
    /// The ruin moved left of the logo, for the title only (<see cref="FoliageRenderer.Shift"/>).
    /// </summary>
    public FoliageShift Ruins { get; }

    /// <summary>
    /// The staged ridge (<see cref="WorldObjectRenderer.Staged"/>), empty when the cliff feature or the outcrop mesh is missing.
    /// </summary>
    public IReadOnlyList<PlacedMesh> Staged { get; }

    /// <summary>
    /// Where the Beak Thing easter egg's Beak Thing waits as drawn (<see cref="TitleAmbush"/>): off the right of the frame.
    /// </summary>
    readonly Vector3 _ambushEntry;

    /// <summary>
    /// Where the Beak Thing easter egg throws the far pair as drawn (<see cref="TitleAmbush"/>): on the left of the frame.
    /// </summary>
    readonly Vector3 _ambushLanding;

    /// <summary>
    /// The title camera's eye.
    /// </summary>
    readonly Vector3 _eye;

    /// <summary>
    /// The wanderer's clips for his flight from the Beak Thing (<see cref="Fill"/>, <see cref="TitleFlight"/>).
    /// </summary>
    public FlightClips FlightClips { get; init; } = FlightClips.None;

    /// <summary>
    /// Stages the title: the ridge, the wanderer and his look, the fight centres and the moved ruin.
    /// </summary>
    public TitleComposition(
        GameInstall install, GameDatabase database, Func<float, float, float> ground, string character,
        CharacterAppearance? savedCharacter = null)
        : this(install, database, ground, character, savedCharacter, null)
    {
    }

    /// <summary>
    /// Stage the scene with the world's visual floor surfaces available for the bar.
    /// </summary>
    internal TitleComposition(GameInstall install, GameDatabase database, Func<float, float, float> ground, string character,
        CharacterAppearance? savedCharacter, WorldObjects? objects, bool christmasMenu = false)
    {
        var view = new WorldCamera();
        Place(view);
        (Staged, Wanderer) = IsInteriorSpot ? ([], BarPosition(view, objects)) : Ridge(install, database, view, ground);

        if (christmasMenu && TitleSpots.Find(Spot)?.Region == "Ashlands")
            ChristmasClearing = GroundUnder(view, new(.82f, .81f), ground);

        Fights =
        [GroundUnder(view, new(0.70f, 0.85f), ground), GroundUnder(view, new(0.755f, 0.89f), ground), GroundUnder(view, new(0.81f, 0.93f), ground),];

        _ambushEntry = GroundUnder(view, AmbushEntryOnScreen, ground);
        _ambushLanding = GroundUnder(view, AmbushLandingOnScreen, ground);
        _eye = view.Eye;

        // His back to the camera, looking out over the valley.
        var toward = Vector3.Normalize(view.Forward with { Y = 0 }) * MathF.Cos(WandererBearing);
        var side = Vector3.Normalize(Vector3.Cross(view.Forward, Vector3.UnitY)) * MathF.Sin(WandererBearing);
        var facing = toward + side;
        WandererYaw = MathF.Atan2(facing.X, facing.Z);   // the characters' yaw: 0 faces +Z (MovementSystem)
        var left = -Vector3.Normalize(Vector3.Cross(view.Forward, Vector3.UnitY) with { Y = 0 });
        Ruins = new(RuinCentre, RuinRadius, left * RuinMove, name => name.StartsWith("Ghost", StringComparison.Ordinal), ground);
        var gear = new[] { "Iron Hat", "Dustcoat", "Drifter's Leather Pants", "Drifter's Boots", "Katana", "Small Backpack" }
            .Where(n => database.Records.Values.Any(r => r.BaseName == n)).ToArray();
        Appearance = savedCharacter
            ?? CharacterAppearance.Build(database, install.Root, character, new CharacterOptions { Female = false, Naked = true, Equip = gear });

        // A strongish build that reads from behind: more muscle, broader shoulders and back, thicker arms and neck.
        if (savedCharacter is null)
        {
            var shape = CharacterShape.InputFor(database, Appearance);
            var sliders = new Dictionary<string, float>(shape.Sliders, StringComparer.Ordinal)
            {
                ["Shoulders"] = 111,
                ["Frame"] = 105,
                ["Chest"] = 106,
                ["Arm bulk"] = 110,
                ["Neck width"] = 106,
                ["Waist"] = 99,
            };
            Appearance.Shape = shape with { Muscle = 0.6f, Sliders = sliders };
        }

        if (ChristmasClearing.HasValue) Appearance = KenshmasOutfits.SantaHat(Appearance);
    }

    /// <summary>
    /// Put a level patch of the plateau under the wanderer's screen point, then dress the actual surface.
    /// </summary>
    static (IReadOnlyList<PlacedMesh>, Vector3) Ridge(GameInstall install, GameDatabase database, WorldCamera view, Func<float, float, float> ground)
    {
        const string pillar = "FLatTop_Pillar01.mesh";
        var fallback = RidgeRecord(database) ?? FeatureRecord(database, pillar)
            ?? database.Records.Values.FirstOrDefault(r => r.Type == Data.Fcs.FcsRecordType.MapFeatures);
        var placed = new List<PlacedMesh>();

        var rock = RidgeMesh(install, database, fallback, pillar);
        if (rock is null) return (placed, GroundUnder(view, WandererOnScreen, ground));

        var (path, look, shape) = rock.Value;
        var footing = TitleSpots.Find(Spot)?.RidgeFooting ?? Footing;
        var above = new Vector3(footing.X, shape.Max.Y + 1, footing.Y);
        if (shape.Hit(above, -Vector3.UnitY) is not { } drop)
            return (placed, GroundUnder(view, WandererOnScreen, ground));

        var anchor = above - Vector3.UnitY * drop;
        var foot = Ahead(view, WandererOnScreen, 44);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, view.Yaw + MathF.PI);
        var transform = WorldObjectLayout.InstanceTransform(Vector3.Zero, turn, new Vector3(0.35f));
        transform.Translation = foot - Vector3.Transform(anchor, transform);
        placed.Add(new PlacedMesh(path, transform, look, look, $"meitou title ridge {placed.Count}", PlacedKind.MapFeature));

        var plateau = new ResourceNode(transform.Translation, 0, 0, Shape: shape, Transform: transform);
        AddRidgePieces(placed, install, database, view, fallback, plateau);
        if (IsDefaultSpot) AddWatchtower(placed, database, view, ground);

        return (placed, foot);
    }

    /// <summary>
    /// A mesh with its own feature material when available, otherwise the ridge's.
    /// </summary>
    static (string Path, GameRecord Look, RockShape Shape)? RidgeMesh(GameInstall install, GameDatabase database, GameRecord? fallback, string name)
    {
        var own = FeatureRecord(database, name);
        if ((own ?? fallback) is not { } look) return null;

        string path = own?.GetPath("mesh") ?? FolderOf(fallback) + name;
        try
        {
            if (Data.Physics.CollisionPaths.Resolve(install, path) is not { } file) return null;
            var shape = RockShape.Of(Data.Ogre.OgreMeshReader.ReadFile(file));
            return shape is null ? null : (path, look, shape);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Place each prop on the triangle under its screen point. A ray past the edge leaves the spot empty.
    /// </summary>
    static void AddRidgePieces(List<PlacedMesh> placed, GameInstall install, GameDatabase database, WorldCamera view,
        GameRecord? fallback, ResourceNode plateau)
    {
        foreach (var (name, screen, yaw, scale, sink) in RidgePieces)
        {
            var ray = RayThrough(view, screen);
            if (plateau.RayHit(view.Eye, ray) is not { } distance) continue;
            if (RidgeMesh(install, database, fallback, name) is not { } piece) continue;

            var at = view.Eye + ray * distance;
            float lowest = piece.Shape.Min.Y;
            at.Y -= (lowest + (piece.Shape.Max.Y - lowest) * sink) * scale;
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, view.Yaw + yaw * MathF.PI / 180);
            var transform = WorldObjectLayout.InstanceTransform(at, rotation, new Vector3(scale));
            placed.Add(new PlacedMesh(piece.Path, transform, piece.Look, piece.Look, $"meitou title ridge {placed.Count}", PlacedKind.MapFeature));
        }
    }

    /// <summary>
    /// The default scene's watchtower on the valley floor, turned toward the view.
    /// </summary>
    static void AddWatchtower(List<PlacedMesh> placed, GameDatabase database, WorldCamera view, Func<float, float, float> ground)
    {
        const string name = "Watchtower";
        var tower = database.Records.Values.FirstOrDefault(r => r.Type == Data.Fcs.FcsRecordType.Building && r.BaseName == name);
        if (tower is null) return;

        var foot = Ahead(view, new(0.88f, 0.5f), 2600);
        foot.Y = ground(foot.X, foot.Z);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, view.Yaw + 145 * MathF.PI / 180);
        placed.AddRange(WorldObjectLayout.Building(database, tower, $"meitou title {name}", foot, turn));
    }

    /// <summary>
    /// A point on a screen ray at the given horizontal distance.
    /// </summary>
    static Vector3 Ahead(WorldCamera view, Vector2 screen, float distance)
    {
        var ray = RayThrough(view, screen);
        return view.Eye + ray * (distance / MathF.Max(new Vector2(ray.X, ray.Z).Length(), 1e-3f));
    }

    /// The map feature whose terrain texturing the staged rocks borrow (<see cref="RidgeLook"/>), null when the data has none.
    /// </summary>
    static GameRecord? RidgeRecord(GameDatabase database) => FeatureRecord(database, RidgeLook);

    /// <summary>
    /// The folder of <paramref name="record"/>'s mesh path (trailing slash included), or empty when unavailable.
    /// </summary>
    static string FolderOf(GameRecord? record)
    {
        if (record is null) return "";
        string path = record.GetPath("mesh").Replace('\\', '/');
        int slash = path.LastIndexOf('/');
        return slash >= 0 ? path[..(slash + 1)] : "";
    }

    /// <summary>
    /// The map feature, else the foliage mesh, drawing the mesh file named <paramref name="mesh"/>; null when the data has none.
    /// </summary>
    internal static GameRecord? FeatureRecord(GameDatabase database, string mesh)
    {
        GameRecord? Of(Data.Fcs.FcsRecordType type) => database.Records.Values.FirstOrDefault(r => r.Type == type &&
            string.Equals(Path.GetFileName(r.GetPath("mesh").Replace('\\', '/')), mesh, StringComparison.OrdinalIgnoreCase));
        return Of(Data.Fcs.FcsRecordType.MapFeatures) ?? Of(Data.Fcs.FcsRecordType.FoliageMesh);
    }

    /// <summary>
    /// Put the wanderer's boots on the drawn floorboards. The layout nodes and collision slab can sit below or above them.
    /// </summary>
    static Vector3 BarPosition(WorldCamera view, WorldObjects? objects)
    {
        var zone = WorldLayout.ZoneOf(view.Target.X, view.Target.Z);
        string? key = TitleSpots.Find(Spot)?.InteriorBuilding;
        var building = objects?.FloorsOf(zone).FirstOrDefault(f => f.Key == key);
        var floors = building?.MakeVisual?.Invoke();
        var ray = RayThrough(view, WandererOnScreen);

        return floors?.MoveHit(view.Eye, ray, FloorSurfaces.AllFloors, view.Distance)?.Position ?? view.Target;
    }

    /// <summary>
    /// The view ray through <paramref name="screen"/> of a 16:9 frame (0..1 across, 0..1 down).
    /// </summary>
    static Vector3 RayThrough(WorldCamera camera, Vector2 screen)
    {
        var forward = camera.Forward;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        float half = MathF.Tan(camera.FieldOfView / 2);
        return Vector3.Normalize(forward + right * ((screen.X * 2 - 1) * half * 16 / 9) + up * ((1 - screen.Y * 2) * half));
    }

    /// <summary>
    /// The title's camera: the spot exactly as the camera code gives it, with the game's lens.
    /// </summary>
    public static void Place(WorldCamera camera)
    {
        WorldCameraCode.Apply(Pose, camera);
        camera.FieldOfView = FieldOfView;
        camera.MaxNear = NearPlane;
    }

    /// <summary>
    /// Where the ray through <paramref name="screen"/> (16:9) first meets the ground, marching in 2-unit steps out to 20000 units.
    /// </summary>
    internal static Vector3 GroundUnder(WorldCamera camera, Vector2 screen, Func<float, float, float> ground)
    {
        var ray = RayThrough(camera, screen);
        var eye = camera.Eye;
        for (float t = 2; t < 20000; t += 2)
        {
            var p = eye + ray * t;
            float y = ground(p.X, p.Z);
            if (p.Y <= y) return p with { Y = y };
        }

        return eye + camera.Forward * 1000;
    }

    #region Sky

    /// <summary>
    /// The turn that moves the planets <see cref="MoonsLeft"/> and <see cref="MoonsUp"/> in <paramref name="camera"/>'s view
    /// (<see cref="SkyRenderer.PlanetTurn"/>).
    /// </summary>
    public static Quaternion MoonTurn(WorldCamera camera)
    {
        var right = Vector3.Normalize(Vector3.Cross(camera.Forward, Vector3.UnitY));
        return Quaternion.CreateFromAxisAngle(Vector3.UnitY, MoonsLeft) * Quaternion.CreateFromAxisAngle(right, MoonsUp);
    }

    /// <summary>
    /// The clouds' drift velocity (x, z) for <paramref name="camera"/>'s view: <see cref="CloudSpeed"/> towards the left.
    /// </summary>
    public static Vector2 CloudWind(WorldCamera camera)
    {
        var left = -Vector3.Normalize(Vector3.Cross(camera.Forward, Vector3.UnitY));
        return new Vector2(left.X, left.Z) * CloudSpeed;
    }

    /// <summary>
    /// The <see cref="SkyClock.SunTurn"/> that puts the sun of <paramref name="hour"/> <see cref="SunBearing"/> right of <paramref name="camera"/>'s
    /// heading.
    /// </summary>
    public static float SunTurn(SkyClock clock, float hour, WorldCamera camera)
    {
        var sun = (clock with { SunTurn = 0 }).SunDirection(hour);
        var ahead = camera.Forward;

        // Right of the heading is the positive sense of SunTurn (counter-clockwise in X/Z, which is clockwise on screen from above).
        return MathF.Atan2(ahead.Z, ahead.X) + SunBearing - MathF.Atan2(sun.Z, sun.X);
    }

    #endregion

    /// <summary>
    /// The Beak Thing easter egg's places, as drawn, for a fight drawn <paramref name="scale"/> times life size round the middle fight's centre.
    /// </summary>
    public TitleStage Stage(float scale) => new(Fights[1], scale, _ambushEntry, _ambushLanding, Wanderer, _eye);

    /// <summary>
    /// The wanderer, held in one frame of the relaxed idle: a still figure, as on the poster. <paramref name="fleeing"/> seconds after the Beak Thing
    /// turned for the hill (null: it has not) he staggers back, turns and runs at the camera, out of the frame (<see cref="Flight"/>).
    /// </summary>
    public void Fill(CharacterDrawList list, float? fleeing = null)
    {
        var (at, yaw, poses) = fleeing is { } seconds
            ? Flight(seconds)
            : (Wanderer, WandererYaw, [new("idle_stand_confident", 0.5f, 1)]);
        list.Add(new CharacterInstance(long.MinValue + 1, Appearance, at, yaw, poses)
        {
            Build = SavedBuild,
            FullRateAnimation = fleeing is not null,
            Ik = Rendering.Characters.CharacterIkMode.None,
        });
    }

    /// <summary>
    /// The wanderer <paramref name="seconds"/> into his flight (<see cref="TitleFlight"/>): a startled step back, a small walking turn, then a run at
    /// the camera.
    /// </summary>
    internal (Vector3 At, float Yaw, CharacterPose[] Poses) Flight(float seconds) => NewFlight().At(seconds);

    /// <summary>
    /// How long the wanderer's startled stagger lasts (<see cref="TitleFlight.StaggerSeconds"/>): the Beak Thing walks at him for as long.
    /// </summary>
    internal float StaggerSeconds => NewFlight().StaggerSeconds;

    /// <summary>
    /// The wanderer's flight from where he stands, with his clips.
    /// </summary>
    TitleFlight NewFlight() => new(Wanderer, WandererYaw, _eye, FlightClips);
}