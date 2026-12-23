using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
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
    /// Stable character renderer keys outside the simulation and title actor ranges.
    /// </summary>
    const long GarruKey = long.MinValue + (9L << 40);

    /// <summary>
    /// Cache each skinned costume only as long as its base appearance remains in use.
    /// </summary>
    readonly ConditionalWeakTable<CharacterAppearance, CharacterAppearance> _bearded = new();

    /// <summary>
    /// Keep a stable appearance while the pilot wears the same equipment.
    /// </summary>
    (CharacterAppearance Base, CharacterAppearance Full)? _pilotLook;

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
        if (!snapshot.Rules.Christmas.Has(Gifts) || host.Gpu?.MarkersHidden == true) return;

        foreach (var item in snapshot.GroundItems)
            if (Wrapped(item, snapshot)) host.GroundItemSync.HiddenGroundKeys.Add(GroundItemSync.GroundId(item.Id));
    }

    /// <summary>
    /// Leave placed loot and severed limbs alone.
    /// </summary>
    internal static bool Wrapped(GroundItemSnapshot item, WorldSnapshot snapshot) =>
        snapshot.Rules.Christmas.Has(Gifts) && item.Dropped && item.Fall is null;

    /// <summary>
    /// A stable rotation shared by drawing and picking.
    /// </summary>
    internal static Quaternion GiftRotation(int id) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, id);

    /// <summary>
    /// The title uses local preferences even before a world is joined.
    /// </summary>
    internal void Prepare(WorldCamera camera)
    {
        Draws.Clear();
        if (host.TitleScreen.TitleVisible)
        {
            if (host.TitleScreen.ChristmasAnchor is { } anchor)
            {
                var toward = camera.Eye - anchor;
                float yaw = MathF.Atan2(toward.X, toward.Z);
                // The title ridge is a staged mesh above the terrain. Use its surface at the wanderer's feet.
                var offset = Vector3.Transform(new Vector3(12, -.3f, -3), Matrix4x4.CreateRotationY(yaw));
                Display(host.Config.ChristmasMask, anchor + offset, yaw, .33f, staged: true);
            }

            return;
        }

        var snapshot = host.Session.CurrentSnapshot;
        var state = snapshot.Rules.Christmas;
        if (state.Parts == 0) return;

        if (state.Has(Tree | Snowman) && host.PopData?.Sites.FirstOrDefault(t => t.Record.Id == "18919-Newwworld.mod") is { } hub
            && Vector3.DistanceSquared(camera.Eye, hub.Position) < 4000 * 4000)
        {
            // Keep the Wanderer start at the town centre clear.
            Display(state.Parts, hub.Position - new Vector3(45, 0, 27), 0, 1);
        }

        if (state.Has(Lights)) Roofs(camera.Eye);
        if (state.Has(Hats | Sleigh)) Costumes(snapshot, state);
        if (!state.Has(Gifts)) return;

        foreach (var item in snapshot.GroundItems)
        {
            if (!Wrapped(item, snapshot) || host.GroundItemSync.HiddenGround.Contains(item.Id)) continue;
            if (Vector3.DistanceSquared(camera.Eye, item.Position) > 1600 * 1600) continue;

            Draws.Add((models.Present, item.Position, Matrix4x4.CreateFromQuaternion(GiftRotation(item.Id))));
        }
    }

    /// <summary>
    /// Ground the two props independently on slopes.
    /// </summary>
    void Display(int parts, Vector3 at, float yaw, float size, bool staged = false)
    {
        var turn = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(yaw);
        if ((parts & Tree) != 0) Draws.Add((models.Tree, staged ? at : Ground(at), turn));

        var beside = at + Vector3.Transform(new Vector3(21, 0, 11), turn);
        if ((parts & Snowman) != 0) Draws.Add((models.Snowman, staged ? beside : Ground(beside), turn));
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
        if (!c.IsPlayer || c.Animal || state.Undressed.Contains(c.Faction) || host.Gpu?.MarkersHidden == true) return look;

        if (state.Has(Beards)) look = _bearded.GetValue(look, WhiteBeard);
        if (!Riding(c, state) || !state.Has(Belly)) return look;

        if (_pilotLook is { } cached && ReferenceEquals(cached.Base, look)) return cached.Full;

        var full = look.WithBulges([.. look.Bulges, ChristmasModels.BellyShape]);
        _pilotLook = (look, full);

        return full;
    }

    /// <summary>
    /// The base game's long Ark beard uses the wearer's skeleton even when their race has no facial hair options.
    /// </summary>
    CharacterAppearance WhiteBeard(CharacterAppearance look) =>
        host.PopData?.Db.Find("59450-Ark Haircuts.mod") is { } beard ? look.WithBeard(beard, Vector3.One) : look;

    /// <summary>
    /// The living rider wears the pilot costume while the ride is active.
    /// </summary>
    static bool Riding(CharacterSnapshot c, ChristmasState state) =>
        state.Rider == c.Id && state.Has(Sleigh) && c.Body is not { Dead: true };

    /// <summary>
    /// Draw on posed, visible humanoids only.
    /// </summary>
    void Costumes(WorldSnapshot snapshot, ChristmasState state)
    {
        if (host.ActiveCharacters is not { } characters) return;

        foreach (var c in snapshot.Characters)
        {
            if (!VisiblePlayer(c)) continue;

            long key = host.Characters.DrawKey(c.Id);
            bool rider = Riding(c, state);
            if (rider) Team(c);
            if (state.Undressed.Contains(c.Faction)) continue;

            if (state.Has(Hats) && characters.CostumeFrame(key, "Bip01 Head") is { } head)
                Draws.Add((models.Hat, head.Translation, head));

            if (rider && state.Has(Jacket)) Coat(key, state.Has(Belly));
        }
    }

    /// <summary>
    /// Stretch the six-unit jacket up the posed torso to keep the collar at the neck as the pilot leans.
    /// </summary>
    void Coat(long key, bool roomy)
    {
        if (host.ActiveCharacters is not { } characters || characters.CostumeFrame(key, ChristmasModels.BellyShape.Bone) is not { } spine) return;

        if (characters.BonePosition(key, "Bip01 Neck") is { } neck)
        {
            var axis = (neck - spine.Translation) / 6;
            spine.M21 = axis.X;
            spine.M22 = axis.Y;
            spine.M23 = axis.Z;
        }

        Draws.Add((roomy ? models.RoomyJacket : models.Jacket, spine.Translation, spine));
        Sleeve(key, "Bip01 L UpperArm", "Bip01 L Forearm", "Bip01 L Hand");
        Sleeve(key, "Bip01 R UpperArm", "Bip01 R Forearm", "Bip01 R Hand");
    }

    /// <summary>
    /// Fit two padded pieces to the pilot's actual pose.
    /// </summary>
    void Sleeve(long key, string upper, string lower, string hand)
    {
        if (host.ActiveCharacters is not { } characters || characters.BonePosition(key, upper) is not { } shoulder
            || characters.BonePosition(key, lower) is not { } elbow || characters.BonePosition(key, hand) is not { } wrist) return;

        Segment(models.Sleeve, shoulder, elbow);
        Segment(models.Cuff, elbow, wrist);
    }

    /// <summary>
    /// A three-unit sleeve points along positive Z in the bake, with its pivot at the proximal joint.
    /// </summary>
    void Segment(ChristmasModels.Surface[] mesh, Vector3 start, Vector3 end)
    {
        var axis = end - start;
        if (axis.LengthSquared() < .01f) return;

        var up = MathF.Abs(Vector3.Normalize(axis).Y) > .95f ? Vector3.UnitX : Vector3.UnitY;
        var turn = Matrix4x4.CreateWorld(Vector3.Zero, -axis, up);
        Draws.Add((mesh, start, Matrix4x4.CreateScale(1, 1, axis.Length() / 3) * turn));
    }

    /// <summary>
    /// Use the same interpolated pilot transform for the deck, traces and animals.
    /// </summary>
    (Vector3 Origin, Matrix4x4 Turn) Hitch(CharacterSnapshot pilot)
    {
        var (feet, turn) = host.Characters.HeldPose(pilot);

        return (feet - Vector3.TransformNormal(new Vector3(0, 2.45f, 0), turn), turn);
    }

    /// <summary>
    /// The pilot's feet rest on the deck.
    /// </summary>
    void Team(CharacterSnapshot pilot)
    {
        var (origin, turn) = Hitch(pilot);
        Draws.Add((models.Sleigh, origin, turn));
        Harness(origin, turn);

        if (host.Session.CurrentSnapshot.Rules.Christmas.Altitude > 0 && host.Characters.SleighMoving(pilot))
            Sparkles(origin, turn);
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
        var offset = new Vector3(index % 2 == 0 ? -9f : 9f, -3f, FirstPair + index / 2 * PairSpacing);
        var position = origin + Vector3.TransformNormal(offset, turn);
        float ground = host.ActiveGround(position.X, position.Z);
        float clearance = origin.Y - host.ActiveGround(origin.X, origin.Z);
        float height = float.Lerp(ground, Math.Max(position.Y, ground), Math.Clamp(clearance / 40, 0, 1));

        return (position with { Y = height }, height - position.Y);
    }

    /// <summary>
    /// Two streams of twinkling embers drift out from the runners and shrink away.
    /// </summary>
    void Sparkles(Vector3 origin, Matrix4x4 turn)
    {
        float time = (float)host.Session.ShownGameSeconds;
        for (int i = 0; i < 44; i++)
        {
            float age = (time * 1.4f + i * .618034f) % 1;
            float phase = i * 5 + age * 6;
            float side = i % 2 == 0 ? -1 : 1;
            var offset = new Vector3(side * (6 + age * 9 * MathF.Sin(phase)), 1 + age * 6 * MathF.Cos(phase), -12 - age * 65);
            float size = (1 - age) * (1.25f + .7f * MathF.Sin(phase + time * 8));
            var spin = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationZ(phase);

            Draws.Add((models.Spark, origin + Vector3.TransformNormal(offset, turn), spin * turn));
        }
    }

    /// <summary>
    /// Stage the installed pack beasts through the normal skinned character pass, without creating simulation characters.
    /// </summary>
    internal void AddGarru(CharacterDrawList list, CharacterSnapshot pilot)
    {
        if (host.Gpu?.MarkersHidden == true || host.TitleScreen.TitleVisible || !VisiblePlayer(pilot) || pilot.Body is { Dead: true }) return;
        if (host.PopData?.Appearances?.Create("42201-rebirth.mod", null, 0) is not { } look) return;

        var (origin, turn) = Hitch(pilot);
        bool running = host.Characters.SleighMoving(pilot);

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
    void Roofs(Vector3 eye)
    {
        if (host.ActiveObjects is not { } objects) return;

        foreach (var room in objects.LoadedInteriors())
        {
            var points = room.Footprint;
            if (points.Length < 3 || host.Interiors.InteriorFloors.ContainsKey(room.PlacementId)) continue;
            if (Vector2.DistanceSquared(points[0], new(eye.X, eye.Z)) > 650 * 650) continue;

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
                    Draws.Add((models.Garland, new(p.X, room.YMax + 2, p.Y), turn));
                }
            }
        }
    }
}
