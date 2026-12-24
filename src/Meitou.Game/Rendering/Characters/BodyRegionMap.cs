using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Which <see cref="BodyRegion"/> each body vertex is in (Meitou's, docs/characters.md "Hidden body regions"), by its heaviest bone: the head is the
/// race's head part's bones; an arm or a leg (its LOCATIONAL_DAMAGE side, as the limb map gives it) is cut at its hand or foot, forearm or shin and
/// upper arm or thigh by the bone's name or its nearest named ancestor's; the trunk's bones are the neck, the pelvis (the root too) and the rest
/// (the spine, clavicles, breasts), whose vertices are the chest from the height of <c>Spine2</c>'s joint up and the belly below it, each split into
/// front (+Z) and back by the spine: the line through the joints of the pelvis, spine and neck in the bind pose, at the vertex's height.
/// </summary>
internal sealed class BodyRegionMap
{
    #region Map

    /// <summary>
    /// A bone's code: a <see cref="BodyRegion"/> (0 and up), <see cref="Trunk"/> (chest or belly, front or back, by where the vertex is) or
    /// <see cref="None"/>.
    /// </summary>
    const int None = -1, Trunk = -2;

    /// <summary>
    /// Each bone handle's code.
    /// </summary>
    readonly int[] _codes;

    /// <summary>
    /// The spine in the bind pose: the joints' heights (Y, rising) and how far forward each lies (Z).
    /// </summary>
    readonly (float Y, float Z)[] _spine;

    /// <summary>
    /// The height from which a trunk vertex is the chest's.
    /// </summary>
    readonly float _chestFrom;

    /// <summary>
    /// The map of the given codes, spine and chest height.
    /// </summary>
    BodyRegionMap(int[] codes, (float Y, float Z)[] spine, float chestFrom)
    {
        _codes = codes;
        _spine = spine;
        _chestFrom = chestFrom;
    }

    /// <summary>
    /// The map of <paramref name="rig"/>'s skeleton: <paramref name="limbOfBone"/> is each handle's limb slot (0 left arm, 1 right arm, 2 left leg, 3
    /// right leg, <paramref name="headLimb"/> the head, -1 none); the joints are where the rig binds them (<see cref="SkeletonRig.BindPosition"/>).
    /// </summary>
    public static BodyRegionMap Of(SkeletonRig rig, int[] limbOfBone, int headLimb)
    {
        var bones = rig.Skeleton.Bones;
        var byHandle = bones.ToDictionary(b => (int)b.Handle);
        var codes = new int[limbOfBone.Length];
        Array.Fill(codes, None);
        foreach (var b in bones)
        {
            if (b.Handle >= codes.Length) continue;

            int limb = limbOfBone[b.Handle];
            codes[b.Handle] = limb == headLimb ? (int)BodyRegion.Head : CodeOf(Chain(b, byHandle), limb);
        }

        var spine = Spine(rig);
        return new BodyRegionMap(codes, spine, ChestFrom(rig, spine));
    }

    /// <summary>
    /// The region of a vertex at <paramref name="position"/> (bind pose, the model's space) whose heaviest bone is <paramref name="bone"/>; null for
    /// none.
    /// </summary>
    public BodyRegion? At(int bone, Vector3 position)
    {
        if ((uint)bone >= (uint)_codes.Length) return null;

        int code = _codes[bone];
        if (code == None) return null;
        if (code != Trunk) return (BodyRegion)code;

        bool front = position.Z >= SpineZ(position.Y);
        return position.Y >= _chestFrom
            ? front ? BodyRegion.ChestFront : BodyRegion.ChestBack
            : front ? BodyRegion.BellyFront : BodyRegion.LowerBack;
    }

    /// <summary>
    /// How far forward the spine lies at height <paramref name="y"/>: between the joints around it, else the nearest end's.
    /// </summary>
    float SpineZ(float y)
    {
        if (_spine.Length == 0) return 0;
        if (y <= _spine[0].Y) return _spine[0].Z;

        for (int i = 1; i < _spine.Length; i++)
        {
            var (low, high) = (_spine[i - 1], _spine[i]);
            if (y <= high.Y) return float.Lerp(low.Z, high.Z, (y - low.Y) / MathF.Max(high.Y - low.Y, 1e-6f));
        }

        return _spine[^1].Z;
    }

    /// <summary>
    /// The joints of the pelvis, spine and neck bones (by name), by height.
    /// </summary>
    static (float Y, float Z)[] Spine(SkeletonRig rig)
    {
        return
        [
            .. rig.Skeleton.Bones
                .Where(b => b.Handle < rig.BindPosition.Length && (Has(b.Name, "Pelvis") || Has(b.Name, "Spine") || Has(b.Name, "Neck")))
                .Select(b => (rig.BindPosition[b.Handle].Y, rig.BindPosition[b.Handle].Z))
                .OrderBy(j => j.Y),
        ];
    }

    /// <summary>
    /// The height of the lowest chest spine bone's joint (<c>Spine2</c>, <c>Spine3</c>); halfway up the spine without one.
    /// </summary>
    static float ChestFrom(SkeletonRig rig, (float Y, float Z)[] spine)
    {
        var chest = rig.Skeleton.Bones
            .Where(b => b.Handle < rig.BindPosition.Length && (Has(b.Name, "Spine2") || Has(b.Name, "Spine3")))
            .Select(b => rig.BindPosition[b.Handle].Y)
            .DefaultIfEmpty(float.NaN)
            .Min();
        if (!float.IsNaN(chest)) return chest;

        return spine.Length == 0 ? 0 : (spine[0].Y + spine[^1].Y) / 2;
    }

    #endregion

    #region Naming

    /// <summary>
    /// The code of a bone whose name and ancestors' names are <paramref name="chain"/> (itself first), on limb <paramref name="limb"/>.
    /// </summary>
    static int CodeOf(List<string> chain, int limb)
    {
        return limb switch
        {
            0 => (int)Arm(chain, BodyRegion.LeftUpperArm, BodyRegion.LeftForearm, BodyRegion.LeftHand),
            1 => (int)Arm(chain, BodyRegion.RightUpperArm, BodyRegion.RightForearm, BodyRegion.RightHand),
            2 => (int)Arm(chain, BodyRegion.LeftThigh, BodyRegion.LeftShin, BodyRegion.LeftFoot),
            3 => (int)Arm(chain, BodyRegion.RightThigh, BodyRegion.RightShin, BodyRegion.RightFoot),
            _ => TrunkCode(chain),
        };
    }

    /// <summary>
    /// A limb's three regions by the first name of <paramref name="chain"/> that tells: a hand or a foot (<c>Hand</c>, <c>Finger</c>, <c>Foot</c>,
    /// <c>Toe</c>), a forearm or a shin (<c>Forearm</c>, <c>Calf</c>, <c>Shin</c>); else the upper arm or thigh.
    /// </summary>
    static BodyRegion Arm(List<string> chain, BodyRegion upper, BodyRegion lower, BodyRegion end)
    {
        foreach (var name in chain)
        {
            if (Has(name, "Hand") || Has(name, "Finger") || Has(name, "Foot") || Has(name, "Toe")) return end;
            if (Has(name, "Forearm") || Has(name, "Calf") || Has(name, "Shin")) return lower;
            if (Has(name, "UpperArm") || Has(name, "Thigh")) return upper;
        }

        return upper;
    }

    /// <summary>
    /// A trunk bone's code by the first name of <paramref name="chain"/> that tells: the neck, the chest and belly (<c>Spine</c>, <c>Clavicle</c>),
    /// the pelvis; the skeleton's root is the pelvis.
    /// </summary>
    static int TrunkCode(List<string> chain)
    {
        foreach (var name in chain)
        {
            if (Has(name, "Neck")) return (int)BodyRegion.Neck;
            if (Has(name, "Clavicle") || Has(name, "Spine")) return Trunk;
            if (Has(name, "Pelvis")) return (int)BodyRegion.Pelvis;
        }

        return (int)BodyRegion.Pelvis;
    }

    /// <summary>
    /// Whether <paramref name="name"/> holds <paramref name="word"/>, any case.
    /// </summary>
    static bool Has(string name, string word) => name.Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The names of <paramref name="bone"/> and its ancestors, itself first.
    /// </summary>
    static List<string> Chain(OgreBone bone, Dictionary<int, OgreBone> byHandle)
    {
        var names = new List<string>();
        for (var x = bone; x is not null; x = x.Parent is { } p && byHandle.TryGetValue(p, out var parent) ? parent : null) names.Add(x.Name);
        return names;
    }

    #endregion
}
