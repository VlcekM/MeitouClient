using Meitou.Game.Rendering.Water;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// One bone of a posed body as a capsule in world space, for the ground trails: its ends, its radius, the direction its bone points in (zero:
/// none) and its limb (<see cref="CharacterRenderer"/>'s <c>LimbOf</c>: the capsules of one foot, heel and toes, share it).
/// </summary>
public readonly record struct BodyCapsule(Vector3 A, Vector3 B, float Radius, Vector3 Forward, int Limb)
{
    /// <summary>
    /// The side of the body its limb is on: true right, false left, null neither.
    /// </summary>
    public bool? Right { get; init; }
}

internal sealed partial class CharacterRenderer
{
    /// <summary>
    /// A bone's capsule in the binding pose's model space: round the vertices it moves most (its <see cref="PickBox"/>es, all the skinned parts'
    /// together).
    /// </summary>
    readonly record struct BoneCapsule(int Bone, Vector3 A, Vector3 B, float Radius, int Child, int Limb, bool? Right);

    /// <summary>
    /// A bone's limb reaches up its chain this share of the body's size in the binding pose: a foot takes in its toes, but not the knee, and never
    /// the other leg.
    /// </summary>
    const float LimbShare = 0.17f;

    /// <summary>
    /// A part's bone boxes thinner than this (units) are left out: fingers, toes and the like make no wave of their own.
    /// </summary>
    const float SmallestCapsule = 0.5f;

    /// <summary>
    /// Each asset's bone capsules (<see cref="CapsulesOf"/>), made at the first ask.
    /// </summary>
    readonly ConditionalWeakTable<CharacterAsset, BoneCapsule[]> _boneCapsules = [];

    /// <summary>
    /// The posed body of the character <paramref name="key"/> as capsules (one per skinned bone, round its vertices), those reaching from
    /// <paramref name="below"/> units under <paramref name="water"/> to its surface added to <paramref name="into"/>. Nothing when it was not
    /// drawn in the world in the last update. Render thread, after <see cref="Update"/>.
    /// </summary>
    public void WaterCapsules(long key, float water, float below, List<WaterBody> into)
    {
        if (!_states.TryGetValue(key, out var s) || s.Seen != _updateStamp || !s.InWorld) return;
        if (s.Asset is not { IsIcon: false } asset || s.Posed < 0) return;

        foreach (var c in _boneCapsules.GetValue(asset, CapsulesOf))
        {
            if (c.Bone >= s.Bones.Length) continue;

            var m = s.Bones[c.Bone] * s.World;
            var a = Vector3.Transform(c.A, m);
            var b = Vector3.Transform(c.B, m);
            float r = c.Radius * Vector3.TransformNormal(Vector3.UnitY, m).Length();
            if (MathF.Min(a.Y, b.Y) - r < water && MathF.Max(a.Y, b.Y) + r > water - below) into.Add(new WaterBody(a, b, r));
        }
    }

    /// <summary>
    /// Where the ground trails read contacts (xyz the centre, w the reach over X and Z; null: nowhere). The pose jobs take the capsules of the
    /// characters there (<see cref="TakeContacts"/>) for the next frame's <see cref="ContactCapsules"/>.
    /// </summary>
    public Vector4? ContactsRound { get; set; }

    /// <summary>
    /// The posed body of the character <paramref name="key"/> as capsules for the ground trails (docs/render-terrain.md "Ground trails"): every
    /// capsule of <see cref="WaterCapsules"/>, in the asset's fixed order (so a capsule keeps its place from frame to frame; one whose bone is not
    /// posed has radius 0), each with the direction its bone points in the skeleton (<see cref="PointingOf"/>). Empty when it was not drawn in the
    /// world in the last update. Render thread or its jobs, a character at a time, after <see cref="Update"/>.
    /// </summary>
    public ReadOnlySpan<BodyCapsule> ContactCapsules(long key)
    {
        if (!_states.TryGetValue(key, out var s) || s.Seen != _updateStamp || !s.InWorld) return default;
        if (s.Asset is not { IsIcon: false } asset || s.Posed < 0) return default;

        if (s.ContactsAt != _updateStamp) TakeContacts(asset, s);
        return s.Contacts;
    }

    /// <summary>
    /// Takes a character's contact capsules in its pose job when it stands where they are read: its bones are in the processor's cache there, and
    /// fetching a crowd's back from memory a frame later took most of the trails' time.
    /// </summary>
    void TakeContactsNear(in Live l, CharState s)
    {
        if (ContactsRound is not { } round || l.PortraitOnly || l.Anchor is not null || s.Posed < 0) return;

        float x = l.Centre.X - round.X, z = l.Centre.Z - round.Z;
        if (x * x + z * z <= round.W * round.W) TakeContacts(l.Asset, s);
    }

    /// <summary>
    /// Fills <see cref="CharState.Contacts"/> from the bones the character is drawn with.
    /// </summary>
    void TakeContacts(CharacterAsset asset, CharState s)
    {
        var capsules = _boneCapsules.GetValue(asset, CapsulesOf);
        if (s.Contacts.Length != capsules.Length) s.Contacts = new BodyCapsule[capsules.Length];
        var world = s.World;
        for (int i = 0; i < capsules.Length; i++)
        {
            ref readonly var c = ref capsules[i];
            if (c.Bone >= s.Bones.Length)
            {
                s.Contacts[i] = default;
                continue;
            }

            // Each point through the bone, then the world: cheaper than the product of the two matrices for every bone.
            ref readonly var bone = ref s.Bones[c.Bone];
            var a = Vector3.Transform(Vector3.Transform(c.A, bone), world);
            var b = Vector3.Transform(Vector3.Transform(c.B, bone), world);
            float r = c.Radius * Vector3.TransformNormal(new Vector3(bone.M21, bone.M22, bone.M23), world).Length();
            s.Contacts[i] = new BodyCapsule(a, b, r, PointingOf(asset, s, in c), c.Limb) { Right = c.Right };
        }

        s.ContactsAt = _updateStamp;
    }

    /// <summary>
    /// The direction a capsule's bone points in, in the world: to its toe for a foot (heel to toe), else to its first child bone; zero for a bone
    /// with no child.
    /// </summary>
    static Vector3 PointingOf(CharacterAsset asset, CharState s, in BoneCapsule c)
    {
        if (c.Child < 0 || c.Child >= s.Bones.Length) return Vector3.Zero;

        var tip = Vector3.Transform(asset.Rig.BindPosition[c.Child], s.Bones[c.Child]);
        return Vector3.TransformNormal(tip - Vector3.Transform(asset.Rig.BindPosition[c.Bone], s.Bones[c.Bone]), s.World);
    }

    /// <summary>
    /// Which side a limb's bone is on, from the first of it and its ancestors named for a side (<c>Bip01 R Foot</c>): true right, false left; null
    /// for a bone on neither.
    /// </summary>
    static bool? SideOf(CharacterAsset asset, int bone)
    {
        var rig = asset.Rig;
        for (int b = bone; b >= 0 && b < rig.BoneCount; b = rig.Parent[b])
        {
            string name = rig.ByHandle[b]?.Name ?? "";
            if (name.Contains(" R ", StringComparison.Ordinal)) return true;
            if (name.Contains(" L ", StringComparison.Ordinal)) return false;
        }

        return null;
    }

    /// <summary>
    /// Each bone's capsule: along its box's longest side, as thick as the mean of the other two.
    /// </summary>
    static BoneCapsule[] CapsulesOf(CharacterAsset asset)
    {
        var boxes = CapsuleBoneBoxes(asset);
        var capsules = new List<BoneCapsule>();
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var at in asset.Rig.BindPosition) (low, high) = (Vector3.Min(low, at), Vector3.Max(high, at));
        var extent = high - low;
        float bodySize = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));

        // The limbs numbered from 0, so what a body keeps per limb stays small.
        var limbs = new Dictionary<int, int>();
        foreach (var (bone, (min, max)) in boxes)
        {
            var size = max - min;
            if (MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < SmallestCapsule) continue;

            int axis = size.X >= size.Y && size.X >= size.Z ? 0
                : size.Y >= size.Z ? 1
                : 2;
            float length = size[axis], radius = (size.X + size.Y + size.Z - length) / 4;
            var along = axis == 0 ? Vector3.UnitX
                : axis == 1 ? Vector3.UnitY
                : Vector3.UnitZ;
            var centre = (min + max) / 2;
            var half = along * MathF.Max(length / 2 - radius, 0);
            int limbBone = LimbOf(asset, bone, bodySize);
            if (!limbs.TryGetValue(limbBone, out int limb)) limbs[limbBone] = limb = limbs.Count;
            capsules.Add(new BoneCapsule(bone, centre - half, centre + half, radius, ChildOf(asset, bone), limb, SideOf(asset, limbBone)));
        }

        return [.. capsules];
    }

    /// <summary>
    /// The bounds of each bone's pick boxes over the asset's skinned parts.
    /// </summary>
    static Dictionary<int, (Vector3 Min, Vector3 Max)> CapsuleBoneBoxes(CharacterAsset asset)
    {
        var boxes = new Dictionary<int, (Vector3 Min, Vector3 Max)>();
        foreach (var part in asset.Parts)
        {
            if (!part.Shared) continue;

            foreach (var box in part.PickBoxes)
            {
                if (box.Bone < 0) continue;

                boxes[box.Bone] = boxes.TryGetValue(box.Bone, out var b)
                    ? (Vector3.Min(b.Min, box.Min), Vector3.Max(b.Max, box.Max))
                    : (box.Min, box.Max);
            }
        }

        return boxes;
    }

    /// <summary>
    /// The bone a bone points to: its child named for a toe, else its first child; -1 for a bone with none.
    /// </summary>
    static int ChildOf(CharacterAsset asset, int bone)
    {
        int first = -1;
        foreach (var b in asset.Rig.Skeleton.Bones)
        {
            if (asset.Rig.Parent[b.Handle] != bone) continue;
            if (b.Name.Contains("toe", StringComparison.OrdinalIgnoreCase)) return b.Handle;
            if (first < 0) first = b.Handle;
        }

        return first;
    }

    /// <summary>
    /// The bone a capsule's limb goes by: its furthest ancestor within <see cref="LimbShare"/> of the body's size. From the skeleton alone, for
    /// any body: a foot, a paw, a stick leg.
    /// </summary>
    static int LimbOf(CharacterAsset asset, int bone, float size)
    {
        var rig = asset.Rig;
        int limb = bone;
        for (int up = rig.Parent[bone]; up >= 0 && Vector3.Distance(rig.BindPosition[up], rig.BindPosition[bone]) < LimbShare * size;
            up = rig.Parent[up])
        {
            limb = up;
        }

        return limb;
    }
}
