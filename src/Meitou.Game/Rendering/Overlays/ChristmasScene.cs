using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Game.Host;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using static Meitou.Simulation.ChristmasState;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Collect the seasonal meshes after character posing, in the same camera and depth buffer as the world.
/// </summary>
sealed class ChristmasScene(GameHost host, ChristmasModels models)
{
    /// <summary>
    /// Sitting chair root relative to the runners, shared by drawing and picking.
    /// </summary>
    internal static Vector3 Bench(ChristmasState state) => new(state.PilotOffset(), DeckHeight, -4.4f);

    /// <summary>
    /// Stable character renderer keys outside the simulation and title actor ranges.
    /// </summary>
    const long GarruKey = long.MinValue + (9L << 40);

    /// <summary>
    /// Draw reach for small seasonal decorations in world units.
    /// </summary>
    const float DecorationReach = 1600;

    /// <summary>
    /// Cache each skinned costume only as long as its base appearance remains in use.
    /// </summary>
    readonly KenshmasOutfits _outfits = new();

    /// <summary>
    /// The two runners' paths in world space, sampled from the interpolated sleigh pose.
    /// </summary>
    readonly SleighTrail _trail = new(models.Spark);

    /// <summary>
    /// Visible prop instances for this frame.
    /// </summary>
    internal readonly List<(ChristmasModels.Surface[] Mesh, Vector3 At, Matrix4x4 Turn)> Draws = [];

    /// <summary>
    /// Drop meshes have a runtime key. Leave the item and its label in place while replacing the drawing.
    /// </summary>
    internal void HideWrappedItems()
    {
        var snapshot = host.Session.CurrentSnapshot;
        if ((host.Session.ChristmasParts & Gifts) == 0 || host.Gpu?.MarkersHidden == true) return;

        foreach (var item in snapshot.GroundItems)
            if (Wrapped(item, host.Session)) host.GroundItemSync.HiddenGroundKeys.Add(GroundItemSync.GroundId(item.Id));
    }

    /// <summary>
    /// Leave placed loot and severed limbs alone.
    /// </summary>
    internal static bool Wrapped(GroundItemSnapshot item, ClientSession session) =>
        (session.ChristmasParts & Gifts) != 0 && item.Dropped && item.Fall is null;

    /// <summary>
    /// A stable rotation shared by drawing and picking.
    /// </summary>
    internal static Quaternion GiftRotation(int id) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, id);

    /// <summary>
    /// Local weather preferences during the active seasonal window, independent of the current region.
    /// </summary>
    internal int LocalEffects => host.TitleScreen.TitleVisible || host.Session.CurrentSnapshot.Rules.Christmas.Parts == 0
        ? 0
        : host.Config.ChristmasMask;

    /// <summary>
    /// A paused world holds flakes still. Null skips the draw entirely.
    /// </summary>
    internal float? SnowTime { get; private set; }

    /// <summary>
    /// The title uses local preferences even before a world is joined.
    /// </summary>
    internal void Prepare(WorldCamera camera, float aspect, bool outdoors)
    {
        Draws.Clear();
        SnowTime = outdoors && (LocalEffects & Snow) != 0 ? (float)host.Session.ShownGameSeconds : null;
        if (host.TitleScreen.TitleVisible)
        {
            DecorateTitle(camera, host.Config.ChristmasMask);
            return;
        }

        var snapshot = host.Session.CurrentSnapshot;
        var state = snapshot.Rules.Christmas;
        int parts = host.Session.ChristmasParts;
        if (parts == 0) return;

        if ((parts & (Tree | Snowman)) != 0 && host.PopData?.Sites.FirstOrDefault(t => t.Record.Id == "18919-Newwworld.mod") is { } hub
            && Vector3.DistanceSquared(camera.Eye, hub.Position) < 4000 * 4000)
        {
            // Keep the Wanderer start at the town centre clear.
            Display(parts, hub.Position - new Vector3(45, 0, 27), 0, 1);
        }

        if ((parts & Lights) != 0) Roofs(camera, aspect);
        if ((parts & Sleigh) != 0 && state.Rider is { } rider)
        {
            foreach (var c in snapshot.Characters)
                if (c.Id == rider && VisiblePlayer(c) && c.Body is not { Dead: true }) Team(c);
        }

        if ((parts & Sleigh) != 0 && state.Parked.HasValue) Team(null);

        if ((parts & Gifts) == 0) return;

        foreach (var item in snapshot.GroundItems)
        {
            if (!Wrapped(item, host.Session) || host.GroundItemSync.HiddenGround.Contains(item.Id)) continue;
            if (Vector3.DistanceSquared(camera.Eye, item.Position) > DecorationReach * DecorationReach) continue;

            Draws.Add((models.Present, item.Position, Matrix4x4.CreateFromQuaternion(GiftRotation(item.Id))));
        }
    }

    /// <summary>
    /// The Ashlands display sits in the clearing beyond the ridge. Other scenes keep the small display beside the wanderer.
    /// </summary>
    void DecorateTitle(WorldCamera camera, int parts)
    {
        if ((parts & (Tree | Snowman)) == 0) return;
        if (host.TitleScreen.ChristmasTreeSite is { } site)
        {
            var toward = camera.Eye - site;
            float depth = -Vector3.Dot(toward, camera.Forward);
            float height = 2 * depth * MathF.Tan(camera.FieldOfView / 2);
            float yaw = MathF.Atan2(toward.X, toward.Z);

            // The tree is 65 units tall. Frame it against the skyline at about two fifths of the view height.
            Display(parts, site, yaw, height * .4f / 65, group: true);
            return;
        }

        if (host.TitleScreen.ChristmasAnchor is not { } anchor) return;

        // The title ridge is a staged mesh above the terrain. Use its surface at the wanderer's feet.
        var eye = camera.Eye - anchor;
        float angle = MathF.Atan2(eye.X, eye.Z);
        var offset = Vector3.Transform(new Vector3(12, -.3f, -3), Matrix4x4.CreateRotationY(angle));
        Display(parts, anchor + offset, angle, .33f, staged: true);
    }

    /// <summary>
    /// Ground each prop independently on slopes, keeping the ridge display on its staged surface.
    /// </summary>
    void Display(int parts, Vector3 at, float yaw, float size, bool staged = false, bool group = false)
    {
        var turn = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw);
        if ((parts & Tree) != 0) Draws.Add((models.Tree, staged ? at : Ground(at), turn));

        if ((parts & Snowman) == 0) return;

        void SnowFigure(float x, float z, float facing, float scale)
        {
            var feet = at + Vector3.Transform(new Vector3(x, 0, z), turn);
            var pose = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(facing) * turn;
            Draws.Add((models.Snowman, staged ? feet : Ground(feet), pose));
        }

        SnowFigure(21, 11, 0, 1);
        if (!group) return;

        SnowFigure(-17, 12, .35f, 1.05f);
        SnowFigure(-4, 23, -.22f, .8f);
    }

    /// <summary>
    /// Rendered terrain height at the prop's centre.
    /// </summary>
    Vector3 Ground(Vector3 at) => new(at.X, host.ActiveGround(at.X, at.Z), at.Z);

    /// <summary>
    /// Dress player humanoids without changing saved sliders, facial hair or equipment.
    /// </summary>
    internal CharacterAppearance Dress(CharacterSnapshot c, CharacterAppearance look)
    {
        var state = host.Session.CurrentSnapshot.Rules.Christmas;
        if (!c.IsPlayer || c.Animal || host.Config.ChristmasMask == 0 || host.Gpu?.MarkersHidden == true) return look;

        return _outfits.Dress(look, state, c.Id, host.PopData?.Db, host.Session.ChristmasParts);
    }

    /// <summary>
    /// Use the same interpolated pilot transform for the deck, traces and animals, or the parked transform after disembarking.
    /// </summary>
    (Vector3 Origin, Matrix4x4 Turn) Hitch(CharacterSnapshot? pilot)
    {
        var state = host.Session.CurrentSnapshot.Rules.Christmas;
        if (pilot is not null)
        {
            var (feet, turn) = host.Characters.HeldPose(pilot);
            return (feet - Vector3.TransformNormal(Bench(state), turn), turn);
        }

        var parked = state.Parked!.Value;
        var rotation = Matrix4x4.CreateFromQuaternion(parked.Rotation);
        return (parked.Position - Vector3.TransformNormal(Bench(state), rotation), rotation);
    }

    /// <summary>
    /// Keep a parked sleigh available for boarding.
    /// </summary>
    void Team(CharacterSnapshot? pilot)
    {
        var (origin, turn) = Hitch(pilot);
        Draws.Add((models.Sleigh, origin, turn));
        if ((host.Session.ChristmasParts & Garru) != 0) Harness(origin, turn);

        if (pilot is null) _trail.Clear();
        else Sparkles(pilot, origin, turn);
    }

    /// <summary>
    /// Shear each span vertically between the two grounded pairs. The baked traces run from the first pair to the second.
    /// </summary>
    void Harness(Vector3 origin, Matrix4x4 turn)
    {
        float previous = 0;
        for (int row = 0; row < Rows; row++)
        {
            var left = Feet(origin, turn, row * 2);
            var right = Feet(origin, turn, row * 2 + 1);
            float lift = (left.Lift + right.Lift) / 2;
            float gradient = (lift - previous) / (row == 0 ? FirstPair : PairSpacing);
            var span = turn;
            span.M32 += gradient;

            var start = origin;
            if (row > 0)
            {
                start += Vector3.TransformNormal(Vector3.UnitZ * ((row - 1) * PairSpacing), turn);
                start.Y += previous - FirstPair * gradient;
            }

            Draws.Add((row == 0 ? models.Reins : models.Traces, start, span));
            previous = lift;
        }
    }

    /// <summary>
    /// Blend the team's rigid flight pose into individual terrain contacts as the runners touch down.
    /// </summary>
    (Vector3 Position, float Lift) Feet(Vector3 origin, Matrix4x4 turn, int index)
    {
        var offset = new Vector3(index % 2 == 0 ? -PairOffset : PairOffset, -3f, FirstPair + index / 2 * PairSpacing);
        var position = origin + Vector3.TransformNormal(offset, turn);
        float ground = host.ActiveGround(position.X, position.Z);
        float clearance = origin.Y - host.ActiveGround(origin.X, origin.Z);
        float height = float.Lerp(ground, Math.Max(position.Y, ground), Math.Clamp(clearance / 40, 0, 1));

        return (position with { Y = height }, height - position.Y);
    }

    /// <summary>
    /// Let old sparks fade in a hover. Landing or disabling the effect clears both streams immediately.
    /// </summary>
    void Sparkles(CharacterSnapshot pilot, Vector3 origin, Matrix4x4 turn)
    {
        if ((host.Session.ChristmasParts & Trails) == 0 || host.Session.CurrentSnapshot.Rules.Christmas.Altitude == 0)
        {
            _trail.Clear();
            return;
        }

        _trail.Draw(this, pilot.Id, origin, turn, host.Session.ShownGameSeconds, host.Characters.SleighMoving(pilot));
    }

    /// <summary>
    /// Stage the installed pack beasts through the normal skinned character pass, without creating simulation characters.
    /// </summary>
    internal void AddGarru(CharacterDrawList list, CharacterSnapshot? pilot)
    {
        if ((host.Session.ChristmasParts & (Sleigh | Garru)) != (Sleigh | Garru) || host.Gpu?.MarkersHidden == true || host.TitleScreen.TitleVisible
            || pilot is not null && (!VisiblePlayer(pilot) || pilot.Body is { Dead: true })) return;
        if (host.PopData?.Appearances?.Create("42201-rebirth.mod", null, 0) is not { } look) return;

        var (origin, turn) = Hitch(pilot);
        bool running = pilot is not null && host.Characters.SleighMoving(pilot);

        for (int i = 0; i < Rows * 2; i++)
        {
            var (position, _) = Feet(origin, turn, i);
            float time = (float)host.Session.ShownGameSeconds + i * .13f;
            var pose = new CharacterPose(running ? "run" : "idle1", time, 1);

            list.Add(new CharacterInstance(GarruKey + i, look, position, 0, [pose])
            {
                Rotation = Quaternion.CreateFromRotationMatrix(turn),
                Scale = .65f,
                FullRateAnimation = true,
            });
        }
    }

    /// <summary>
    /// A player humanoid visible outside the interior cutaway.
    /// </summary>
    bool VisiblePlayer(CharacterSnapshot c) => c.IsPlayer && !c.Animal && !host.Interiors.HiddenIndoors.Contains(c.Id);

    /// <summary>
    /// Run one or more scallops along each loaded exterior edge near the camera.
    /// </summary>
    void Roofs(WorldCamera camera, float aspect)
    {
        if (host.ActiveObjects is not { } objects) return;

        var eye = new Vector2(camera.Eye.X, camera.Eye.Z);
        var planes = WorldCamera.FrustumPlanes(camera.View * camera.Projection(aspect, camera.ClipNear, camera.ViewDistance));
        foreach (var room in objects.LoadedInteriors())
        {
            var points = room.Footprint;
            if (points.Length < 3 || host.Interiors.InteriorFloors.ContainsKey(room.PlacementId)) continue;
            if (Vector2.DistanceSquared(points[0], eye) > DecorationReach * DecorationReach) continue;

            for (int i = 0; i < points.Length; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Length];
                float length = Vector2.Distance(a, b);
                if (length < 10) continue;

                int count = Math.Clamp((int)MathF.Round(length / 40), 1, 8);
                var turn = Matrix4x4.CreateScale(length / (40 * count), 1, 1) * Matrix4x4.CreateRotationY(MathF.Atan2(a.Y - b.Y, b.X - a.X));
                for (int j = 0; j < count; j++)
                {
                    var p = Vector2.Lerp(a, b, (j + .5f) / count);
                    var centre = new Vector3(p.X, room.YMax + 2, p.Y);
                    if (FrustumTests.SphereVisible(planes, centre, length / (2 * count) + 10))
                        Draws.Add((models.Garland, centre, turn));
                }
            }
        }
    }
}
