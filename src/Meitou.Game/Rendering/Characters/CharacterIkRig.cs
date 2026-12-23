using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// How procedural terrain IK (<see cref="CharacterIk"/>) treats a character instance. None is the default: an instance gets the IK only from a
/// producer that sets it (the world's characters, the title's fighters), never a preview or a staged scene posed over ground it was not captured for.
/// </summary>
internal enum CharacterIkMode : byte
{
    /// <summary>
    /// Disabled (beds, cages, carried, anchored, character editor, portraits, frozen heads, previews).
    /// </summary>
    None = 0,

    /// <summary>
    /// Full procedural leg IK, pelvis adjustment, spine balance and terrain slope alignment.
    /// </summary>
    Full = 1,

    /// <summary>
    /// Root slope alignment only (crawling or grounded lying characters without a ragdoll).
    /// </summary>
    GroundAlign = 2,
}

/// <summary>
/// One procedurally discovered leg chain of a skeleton (<see cref="CharacterIkRig"/>): 2 or 3 segments from hip/shoulder down to the foot/paw bone,
/// its optional toe child, bind-pose measurements and precomputed descendant lists for fast subtree propagation.
/// </summary>
internal sealed class IkLeg
{
    /// <summary>
    /// Bone handles from upper joint down to the foot/ankle (length 3 for a 2-segment leg, 4 for a 3-segment digitigrade/spider leg).
    /// </summary>
    public required int[] Chain;

    /// <summary>
    /// The foot/ankle handle (<c>Chain[^1]</c>).
    /// </summary>
    public int Foot => Chain[^1];

    /// <summary>
    /// Optional toe/claw child handle (-1 when absent).
    /// </summary>
    public int Toe = -1;

    /// <summary>
    /// Descendant handles in topological order for each bone in <see cref="Chain"/> (excluding the bone itself), for allocation-free propagation.
    /// </summary>
    public required int[][] Descendants;

    /// <summary>
    /// Unit knee/joint bend hint in the upper bone's local bind space, used smoothly when the animated leg is nearly straight.
    /// </summary>
    public Vector3 LocalPoleHint;

    /// <summary>
    /// Unit bend hint for the second interior joint of a 3-segment leg in the upper bone's local bind space (used when breaking straight-leg
    /// singularities without flipping a digitigrade Z-leg).
    /// </summary>
    public Vector3 LocalPoleHint2;

    /// <summary>
    /// Neutral bind-pose Y of <see cref="Foot"/> in model space.
    /// </summary>
    public float BindFootY;

    /// <summary>
    /// Neutral bind-pose total segment length of the leg.
    /// </summary>
    public float BindLength;

    /// <summary>
    /// Lateral side sign in bind pose (+1 left / +X, -1 right / -X, 0 centre).
    /// </summary>
    public float Side;
}

/// <summary>
/// Procedural IK structure discovered once per <see cref="SkeletonRig"/> (cached via <see cref="For"/>): identifies root/pelvis, spine/neck/head
/// compensation bones, leg chains (humanoid bipeds, digitigrade bipeds, quadrupeds, spiders, modded rigs) and topological descendant lists.
/// </summary>
internal sealed class CharacterIkRig
{
    /// <summary>
    /// Cached IK rigs per <see cref="SkeletonRig"/>.
    /// </summary>
    static readonly ConditionalWeakTable<SkeletonRig, CharacterIkRig> Cache = [];

    /// <summary>
    /// Substrings identifying non-leg appendages excluded from procedural animal leg discovery.
    /// </summary>
    static readonly string[] ExcludedBoneTokens =
    [
        "tail", "head", "jaw", "ear", "horn", "mouth", "prop", "weapon", "wing", "eye", "hair",
        "boob", "beak", "mandible", "antenna", "pincer", "probe", "griparm", "ponytail", "chin_drape", "jowl", "shell",
    ];

    /// <summary>
    /// Substrings identifying trunk/body bones where upward leg chain discovery stops.
    /// </summary>
    static readonly string[] TrunkBoneTokens =
    [
        "pelvis", "spine", "torso", "body", "chest", "root", "waist", "hip_root", "neck", "clavicle",
    ];

    /// <summary>
    /// Maximum number of legs discovered on any creature (covers bipeds, quadrupeds, hexapods and spiders/crabs).
    /// </summary>
    const int MaxLegs = 8;

    /// <summary>
    /// Top-level root bone handles (no parent) whose translation shifts the entire skeleton.
    /// </summary>
    public readonly int[] Roots;

    /// <summary>
    /// The pelvis or primary body-root bone handle (-1 when the skeleton cannot run IK).
    /// </summary>
    public readonly int Pelvis;

    /// <summary>
    /// Topological descendants of <see cref="Pelvis"/> (excluding <see cref="Pelvis"/>).
    /// </summary>
    public readonly int[] PelvisDescendants;

    /// <summary>
    /// Spine compensation chain handles from lower to upper spine (empty for rigs without a biped spine).
    /// </summary>
    public readonly int[] Spine;

    /// <summary>
    /// Topological descendants of each spine bone in <see cref="Spine"/>.
    /// </summary>
    public readonly int[][] SpineDescendants;

    /// <summary>
    /// Neck and head bone handles for horizon-leveling counter-compensation (-1 when absent).
    /// </summary>
    public readonly int Neck, Head;

    /// <summary>
    /// Topological descendants of <see cref="Neck"/> and <see cref="Head"/>.
    /// </summary>
    public readonly int[] NeckDescendants, HeadDescendants;

    /// <summary>
    /// Neck and head bone handles that are NOT ancestors of any discovered leg, for multi-legged creature gravity counter-compensation (e.g. a
    /// Beak Thing's long neck above its shoulders).
    /// </summary>
    public readonly int[] NeckChain;

    /// <summary>
    /// Topological descendants of each bone in <see cref="NeckChain"/>.
    /// </summary>
    public readonly int[][] NeckChainDescendants;

    /// <summary>
    /// Share of the macro terrain slope (0.18..1) that a multi-legged creature's body adopts before per-leg IK absorbs the rest, derived purely from
    /// bind-pose footprint span vs. body/leg height (low wide crawlers: ~1.0; tall long-legged creatures like Beak Things and Leviathans: ~0.18..0.42).
    /// </summary>
    public readonly float BodyTiltShare;

    /// <summary>
    /// Discovered leg chains (empty when the rig has no suitable legs).
    /// </summary>
    public readonly IkLeg[] Legs;

    /// <summary>
    /// True for a 2-legged side-by-side rig (humans, Shek, Hivers, Skeletons, Beak Things, Raptors); false for quadrupeds/multi-legged creatures
    /// whose body pitches and rolls with the macro terrain plane.
    /// </summary>
    public readonly bool IsBiped;

    /// <summary>
    /// Neutral bind-pose minimum Y of the skeleton in model space.
    /// </summary>
    public readonly float BindMinY;

    /// <summary>
    /// Neutral bind-pose height of the skeleton (max Y - min Y), in model units.
    /// </summary>
    public readonly float BindHeight;

    /// <summary>
    /// True when this rig matched an upright humanoid <c>Bip01</c> skeleton (as opposed to a procedurally discovered creature rig).
    /// </summary>
    public readonly bool IsHumanoid;

    /// <summary>
    /// Neutral bind-pose horizontal distance between the hips (for biped lateral hip roll scaling).
    /// </summary>
    public readonly float HipWidth;

    /// <summary>
    /// Neutral bind-pose pelvis Y (model space).
    /// </summary>
    public readonly float BindPelvisY;

    /// <summary>
    /// Whether this rig has usable leg chains for full IK.
    /// </summary>
    public bool CanRunLegIk => Pelvis >= 0 && Legs.Length > 0 && BindHeight > 1f;

    /// <summary>
    /// Returns the cached procedural IK rig for <paramref name="rig"/>.
    /// </summary>
    public static CharacterIkRig For(SkeletonRig rig) => Cache.GetValue(rig, static r => new CharacterIkRig(r));

    /// <summary>
    /// Analyses <paramref name="rig"/>'s bone hierarchy and bind pose to build its procedural IK structure.
    /// </summary>
    CharacterIkRig(SkeletonRig rig)
    {
        Roots = [.. rig.Order.Where(h => rig.Parent[h] < 0)];
        (Neck, Head) = (rig.NeckBone, rig.HeadBone);
        NeckDescendants = Neck >= 0 ? DescendantsOf(rig, Neck) : [];
        HeadDescendants = Head >= 0 ? DescendantsOf(rig, Head) : [];

        ComputeBounds(rig, out float minY, out float maxY);
        BindMinY = minY;
        BindHeight = MathF.Max(maxY - minY, 0);

        if (TryBuildBip01(rig, minY, BindHeight, out int pelvis, out int[] spine, out IkLeg[] legs))
        {
            Pelvis = pelvis;
            Spine = spine;
            Legs = legs;
            IsBiped = true;
            IsHumanoid = true;
        }
        else
        {
            BuildProcedural(rig, Roots, minY, BindHeight, out Pelvis, out Spine, out Legs, out IsBiped);
        }

        PelvisDescendants = Pelvis >= 0 ? DescendantsOf(rig, Pelvis) : [];
        SpineDescendants = [.. Spine.Select(h => DescendantsOf(rig, h))];
        NeckChain = BuildNeckChain(rig, Legs, Head);
        NeckChainDescendants = [.. NeckChain.Select(h => DescendantsOf(rig, h))];
        BodyTiltShare = ComputeBodyTiltShare(rig, Legs, BindHeight);
        BindPelvisY = Pelvis >= 0 ? rig.BindPosition[Pelvis].Y : 0;
        HipWidth = ComputeHipWidth(rig, Legs);
    }

    /// <summary>
    /// Computes the vertical bounds of the skeleton's bind-pose bone positions.
    /// </summary>
    static void ComputeBounds(SkeletonRig rig, out float minY, out float maxY)
    {
        minY = float.MaxValue;
        maxY = float.MinValue;
        foreach (int h in rig.Order)
        {
            float y = rig.BindPosition[h].Y;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        if (minY > maxY) (minY, maxY) = (0, 0);
    }

    /// <summary>
    /// Attempts to build the standard Kenshi upright humanoid <c>Bip01</c> rig (also matches modded finger/extended humanoid skeletons). Rejects
    /// quadruped/animal skeletons built on 3ds Max Biped (where front hands/fingers reach the ground or <c>Foot</c> is an elevated digitigrade hock).
    /// </summary>
    static bool TryBuildBip01(SkeletonRig rig, float minY, float height, out int pelvis, out int[] spine, out IkLeg[] legs)
    {
        pelvis = rig.Handle("Bip01 Pelvis") ?? -1;
        spine = [];
        legs = [];
        if (pelvis < 0 || height < 1f) return false;

        int lThigh = rig.Handle("Bip01 L Thigh") ?? -1;
        int lCalf = rig.Handle("Bip01 L Calf") ?? -1;
        int lFoot = rig.Handle("Bip01 L Foot") ?? -1;
        int rThigh = rig.Handle("Bip01 R Thigh") ?? -1;
        int rCalf = rig.Handle("Bip01 R Calf") ?? -1;
        int rFoot = rig.Handle("Bip01 R Foot") ?? -1;
        if (lThigh < 0 || lCalf < 0 || lFoot < 0 || rThigh < 0 || rCalf < 0 || rFoot < 0) return false;

        // Quadruped/digitigrade animals built on Bip01 have elevated hocks (Foot) or ground-contact front limbs (Hand/Finger).
        float footBand = minY + 0.14f * height;
        if (rig.BindPosition[lFoot].Y > footBand || rig.BindPosition[rFoot].Y > footBand) return false;

        float handGroundBand = minY + 0.22f * height;
        if (SubtreeReachesBelow(rig, rig.Handle("Bip01 L Hand") ?? -1, handGroundBand)
            || SubtreeReachesBelow(rig, rig.Handle("Bip01 R Hand") ?? -1, handGroundBand))
            return false;

        int lToe = rig.Handle("Bip01 L Toe0") ?? FirstChild(rig, lFoot);
        int rToe = rig.Handle("Bip01 R Toe0") ?? FirstChild(rig, rFoot);

        var spineList = new List<int>(3);
        foreach (string name in (ReadOnlySpan<string>)["Bip01 Spine", "Bip01 Spine1", "Bip01 Spine2"])
            if (rig.Handle(name) is { } h) spineList.Add(h);
        spine = [.. spineList];

        legs =
        [
            CreateLeg(rig, [lThigh, lCalf, lFoot], lToe, Vector3.UnitZ, 1f),
            CreateLeg(rig, [rThigh, rCalf, rFoot], rToe, Vector3.UnitZ, -1f),
        ];
        return true;
    }

    /// <summary>
    /// True when <paramref name="root"/> or any of its descendants has a bind-pose Y at or below <paramref name="threshold"/>.
    /// </summary>
    static bool SubtreeReachesBelow(SkeletonRig rig, int root, float threshold)
    {
        if (root < 0) return false;
        if (rig.BindPosition[root].Y <= threshold) return true;
        foreach (int d in DescendantsOf(rig, root))
            if (rig.BindPosition[d].Y <= threshold) return true;
        return false;
    }

    /// <summary>
    /// Procedurally discovers root, spine and leg chains for animals and custom skeletons from bind-pose geometry.
    /// </summary>
    static void BuildProcedural(SkeletonRig rig, int[] roots, float minY, float height, out int pelvis, out int[] spine, out IkLeg[] legs,
        out bool isBiped)
    {
        pelvis = roots.Length > 0 ? roots[0] : (rig.Order.Length > 0 ? rig.Order[0] : -1);
        spine = [];
        legs = [];
        isBiped = false;
        if (rig.BoneCount < 5 || height < 1f) return;

        var children = BuildChildren(rig);
        var tips = FindGroundTips(rig, children, minY, height);
        if (tips.Count < 2) return;

        var footGroups = GroupFootTips(rig, tips, minY, height);
        var discovered = new List<IkLeg>(MaxLegs);
        var usedUpper = new HashSet<int>();

        foreach (int tip in footGroups)
        {
            int foot = AscendToAnkle(rig, tip, minY, height);
            int toe = foot != tip ? tip : -1;
            var chain = BuildLegChain(rig, foot, tip, footGroups, height);
            if (chain is null || !usedUpper.Add(chain[0])) continue;

            float side = MathF.Abs(rig.BindPosition[foot].X) < 0.05f * height ? 0 : MathF.Sign(rig.BindPosition[foot].X);
            var fallbackPole = EstimateProceduralPole(rig, chain);
            discovered.Add(CreateLeg(rig, chain, toe, fallbackPole, side));
            if (discovered.Count >= MaxLegs) break;
        }

        if (discovered.Count > 2)
        {
            float maxLen = 0;
            foreach (var leg in discovered) maxLen = MathF.Max(maxLen, leg.BindLength);
            discovered.RemoveAll(leg => leg.BindLength < 0.30f * maxLen);
        }

        if (discovered.Count < 2) return;

        pelvis = FindCommonTrunk(rig, discovered) is var common and >= 0 ? common : pelvis;
        legs = [.. discovered];
        isBiped = discovered.Count == 2
            && MathF.Abs(rig.BindPosition[discovered[0].Foot].Z - rig.BindPosition[discovered[1].Foot].Z) < 0.35f * height;
    }

    /// <summary>
    /// Builds child handle lists per bone.
    /// </summary>
    static List<int>[] BuildChildren(SkeletonRig rig)
    {
        var list = new List<int>[rig.BoneCount];
        for (int i = 0; i < list.Length; i++) list[i] = [];
        foreach (int h in rig.Order)
            if (rig.Parent[h] >= 0) list[rig.Parent[h]].Add(h);
        return list;
    }

    /// <summary>
    /// Finds ground-level leaf/tip bones that are plausible foot/paw/claw endpoints.
    /// </summary>
    static List<int> FindGroundTips(SkeletonRig rig, List<int>[] children, float minY, float height)
    {
        float groundBand = minY + 0.16f * height;
        var tips = new List<int>();

        foreach (int h in rig.Order)
        {
            if (children[h].Count != 0) continue;
            if (rig.BindPosition[h].Y > groundBand) continue;
            if (IsExcludedBranch(rig, h)) continue;
            tips.Add(h);
        }

        // Prefer true leaves first, sorted lowest first.
        tips.Sort((a, b) => rig.BindPosition[a].Y.CompareTo(rig.BindPosition[b].Y));
        return tips;
    }

    /// <summary>
    /// Merges ground tips belonging to the same foot/paw (within 14% of body height or sharing a low foot/hand ancestor within 3 hops).
    /// </summary>
    static List<int> GroupFootTips(SkeletonRig rig, List<int> tips, float minY, float height)
    {
        float mergeDistSq = (0.14f * height) * (0.14f * height);
        float footBand = minY + 0.28f * height;
        var kept = new List<int>();
        foreach (int tip in tips)
        {
            var p = rig.BindPosition[tip];
            bool duplicate = false;
            foreach (int existing in kept)
            {
                if (Vector3.DistanceSquared(p, rig.BindPosition[existing]) < mergeDistSq || ShareLowFootAncestor(rig, tip, existing, footBand))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate) kept.Add(tip);
        }
        return kept;
    }

    /// <summary>
    /// True when two ground tips share a non-trunk ancestor within 3 hops whose bind-pose Y is within the foot/hand band (multi-toe/multi-finger
    /// feet such as Swamp Raptors and Gorillos).
    /// </summary>
    static bool ShareLowFootAncestor(SkeletonRig rig, int a, int b, float footBand)
    {
        int ca = a;
        for (int i = 0; i < 4 && ca >= 0; i++, ca = rig.Parent[ca])
        {
            if (IsTrunkName(rig.ByHandle[ca]?.Name) || rig.BindPosition[ca].Y > footBand) break;
            int cb = b;
            for (int j = 0; j < 4 && cb >= 0; j++, cb = rig.Parent[cb])
            {
                if (IsTrunkName(rig.ByHandle[cb]?.Name) || rig.BindPosition[cb].Y > footBand) break;
                if (ca == cb) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Walks up from a toe/claw tip to the ankle/foot joint (skips <c>Nub</c> end-effectors and stops once the parent rises steeply or leaves the
    /// ground band).
    /// </summary>
    static int AscendToAnkle(SkeletonRig rig, int tip, float minY, float height)
    {
        float ankleBand = minY + 0.18f * height;
        int cur = tip;
        for (int step = 0; step < 3; step++)
        {
            int p = rig.Parent[cur];
            if (p < 0 || rig.BindPosition[p].Y > ankleBand || IsTrunkName(rig.ByHandle[p]?.Name)) break;

            bool isNub = rig.ByHandle[cur]?.Name.EndsWith("Nub", StringComparison.OrdinalIgnoreCase) == true;
            var seg = rig.BindPosition[cur] - rig.BindPosition[p];
            float len = seg.Length();
            if (!isNub && len > 1e-4f && MathF.Abs(seg.Y) > 0.78f * len) break;

            cur = p;
        }
        return cur;
    }

    /// <summary>
    /// Walks up from <paramref name="foot"/> to build a 2- or 3-segment leg chain, stopping before shared trunk/pelvis bones.
    /// </summary>
    static int[]? BuildLegChain(SkeletonRig rig, int foot, int selfTip, List<int> allTips, float height)
    {
        var chain = new List<int>(4) { foot };
        int cur = foot;
        while (chain.Count < 4)
        {
            int p = rig.Parent[cur];
            if (p < 0 || IsTrunkName(rig.ByHandle[p]?.Name) || IsSharedAncestor(rig, p, allTips, selfTip)) break;
            chain.Add(p);
            cur = p;
        }

        if (chain.Count < 3) return null;

        chain.Reverse();

        // Trim a 4-bone chain down to 3 bones when the top segment is tiny or nearly horizontal (clavicle/hip mount).
        if (chain.Count == 4)
        {
            float topLen = Vector3.Distance(rig.BindPosition[chain[0]], rig.BindPosition[chain[1]]);
            float restLen = Vector3.Distance(rig.BindPosition[chain[1]], rig.BindPosition[chain[2]])
                + Vector3.Distance(rig.BindPosition[chain[2]], rig.BindPosition[chain[3]]);
            if (topLen < 0.2f * restLen) chain.RemoveAt(0);
        }

        float totalLen = 0;
        for (int i = 0; i + 1 < chain.Count; i++)
            totalLen += Vector3.Distance(rig.BindPosition[chain[i]], rig.BindPosition[chain[i + 1]]);
        float rise = rig.BindPosition[chain[0]].Y - rig.BindPosition[foot].Y;
        if (totalLen < 0.20f * height || rise < 0.14f * height) return null;

        return [.. chain];
    }

    /// <summary>
    /// True if <paramref name="bone"/> is an ancestor of another discovered foot tip besides <paramref name="selfTip"/>.
    /// </summary>
    static bool IsSharedAncestor(SkeletonRig rig, int bone, List<int> allTips, int selfTip)
    {
        foreach (int other in allTips)
        {
            if (other == selfTip) continue;
            for (int cur = rig.Parent[other]; cur >= 0; cur = rig.Parent[cur])
                if (cur == bone) return true;
        }
        return false;
    }

    /// <summary>
    /// Lowest common ancestor of all discovered legs' upper joints (the trunk/pelvis).
    /// </summary>
    static int FindCommonTrunk(SkeletonRig rig, List<IkLeg> legs)
    {
        var shared = new HashSet<int>();
        for (int cur = rig.Parent[legs[0].Chain[0]]; cur >= 0; cur = rig.Parent[cur]) shared.Add(cur);

        for (int i = 1; i < legs.Count && shared.Count > 0; i++)
        {
            var next = new HashSet<int>();
            for (int cur = rig.Parent[legs[i].Chain[0]]; cur >= 0; cur = rig.Parent[cur])
                if (shared.Contains(cur)) next.Add(cur);
            shared = next;
        }

        for (int cur = rig.Parent[legs[0].Chain[0]]; cur >= 0; cur = rig.Parent[cur])
            if (shared.Contains(cur)) return cur;

        return -1;
    }

    /// <summary>
    /// Largest perpendicular bind-pose bend vector from the hip-to-foot chord across all intermediate joints of <paramref name="chain"/>
    /// (on arched spider legs, the outer knee bends much further from the chord than the first joint).
    /// </summary>
    static Vector3 FindDominantBindBend(SkeletonRig rig, int[] chain, out float chordLenSq)
    {
        var a = rig.BindPosition[chain[0]];
        var c = rig.BindPosition[chain[^1]];
        var ac = c - a;
        chordLenSq = ac.LengthSquared();
        if (chordLenSq <= 1e-6f) return Vector3.Zero;

        var best = Vector3.Zero;
        float bestSq = 0;
        for (int i = 1; i < chain.Length - 1; i++)
        {
            var b = rig.BindPosition[chain[i]];
            var bend = b - (a + ac * (Vector3.Dot(b - a, ac) / chordLenSq));
            float sq = bend.LengthSquared();
            if (sq > bestSq)
            {
                bestSq = sq;
                best = bend;
            }
        }
        return best;
    }

    /// <summary>
    /// Estimates the anatomical bend direction of a procedural leg chain from its bind pose (falling back to outward/forward).
    /// </summary>
    static Vector3 EstimateProceduralPole(SkeletonRig rig, int[] chain)
    {
        var bend = FindDominantBindBend(rig, chain, out _);
        if (bend.LengthSquared() > 1e-4f) return Vector3.Normalize(bend);

        // Fallback: outward for wide spider legs, forward for upright legs.
        var a = rig.BindPosition[chain[0]];
        var outward = new Vector3(a.X, 0, a.Z);
        return outward.LengthSquared() > 1f ? Vector3.Normalize(outward) : Vector3.UnitZ;
    }

    /// <summary>
    /// Constructs an <see cref="IkLeg"/> with precomputed descendants and bind-pose knee pole hint in the upper bone's local space.
    /// </summary>
    static IkLeg CreateLeg(SkeletonRig rig, int[] chain, int toe, Vector3 fallbackModelPole, float side)
    {
        var poleModel = fallbackModelPole;

        // If the bind pose itself has a clear bend, use it; otherwise keep the anatomical fallback.
        var bend = FindDominantBindBend(rig, chain, out float acLenSq);
        if (acLenSq > 1e-6f && bend.LengthSquared() > 0.04f * acLenSq) poleModel = Vector3.Normalize(bend);

        var localPole = Vector3.Transform(poleModel, rig.BindRotationInverse[chain[0]]);
        localPole = localPole.LengthSquared() > 1e-8f ? Vector3.Normalize(localPole) : Vector3.UnitZ;

        var localPole2 = -localPole;
        if (chain.Length >= 4 && acLenSq > 1e-6f)
        {
            var a = rig.BindPosition[chain[0]];
            var ac = rig.BindPosition[chain[^1]] - a;
            var d = rig.BindPosition[chain[2]];
            var bend2 = d - (a + ac * (Vector3.Dot(d - a, ac) / acLenSq));
            if (bend2.LengthSquared() > 0.04f * acLenSq)
            {
                var lp2 = Vector3.Transform(Vector3.Normalize(bend2), rig.BindRotationInverse[chain[0]]);
                if (lp2.LengthSquared() > 1e-8f) localPole2 = Vector3.Normalize(lp2);
            }
        }

        float totalLen = 0;
        for (int i = 0; i + 1 < chain.Length; i++)
            totalLen += Vector3.Distance(rig.BindPosition[chain[i]], rig.BindPosition[chain[i + 1]]);

        return new IkLeg
        {
            Chain = chain,
            Toe = toe,
            Descendants = [.. chain.Select(h => DescendantsOf(rig, h))],
            LocalPoleHint = localPole,
            LocalPoleHint2 = localPole2,
            BindFootY = rig.BindPosition[chain[^1]].Y,
            BindLength = totalLen,
            Side = side,
        };
    }

    /// <summary>
    /// Horizontal distance between the outermost legs' hip joints in bind pose (at least 1 unit).
    /// </summary>
    static float ComputeHipWidth(SkeletonRig rig, IkLeg[] legs)
    {
        if (legs.Length < 2) return 2f;
        var a = rig.BindPosition[legs[0].Chain[0]];
        var b = rig.BindPosition[legs[1].Chain[0]];
        return MathF.Max(MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z)), 1f);
    }

    /// <summary>
    /// Computes how much of the macro terrain slope a multi-legged creature's body should adopt (0.18..1) from its bind-pose footprint wheelbase
    /// relative to its height and leg length: low wide crawlers hug the slope (~1), tall upright/long-legged giants stay upright and let their legs
    /// absorb the slope (~0.18..0.42).
    /// </summary>
    static float ComputeBodyTiltShare(SkeletonRig rig, IkLeg[] legs, float bindHeight)
    {
        if (legs.Length < 2 || bindHeight < 1f) return 1f;

        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;
        float avgLen = 0;
        foreach (var leg in legs)
        {
            var p = rig.BindPosition[leg.Foot];
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;
            avgLen += leg.BindLength;
        }
        avgLen /= legs.Length;

        // Fore-aft wheelbase governs pitching stability on slopes; fall back to lateral span for wide side-walking creatures.
        float spanZ = maxZ - minZ;
        float spanX = maxX - minX;
        float span = spanZ > 0.25f * spanX ? spanZ : MathF.Max(spanZ, spanX);
        float aspect = span / MathF.Max(bindHeight, avgLen * 1.15f);
        return Math.Clamp((aspect - 0.10f) / 0.95f, 0.18f, 1.0f);
    }

    /// <summary>
    /// Collects neck and head bones that are not ancestors of any discovered leg (on 3ds Max Biped quadrupeds, front clavicles parent to
    /// <c>Bip01 Neck</c>, so counter-tilting starts at <c>Neck1</c>..head to keep tall necks vertical without moving the shoulders).
    /// </summary>
    static int[] BuildNeckChain(SkeletonRig rig, IkLeg[] legs, int head)
    {
        if (head < 0 || legs.Length < 2) return [];

        var legAncestors = new HashSet<int>();
        foreach (var leg in legs)
            for (int cur = leg.Chain[0]; cur >= 0; cur = rig.Parent[cur])
                legAncestors.Add(cur);

        var chain = new List<int>(8);
        for (int cur = head; cur >= 0 && !legAncestors.Contains(cur); cur = rig.Parent[cur])
        {
            string? name = rig.ByHandle[cur]?.Name;
            if (cur == head || (name is not null && ContainsWord(name, "neck")))
                chain.Add(cur);
        }
        chain.Reverse();
        return [.. chain];
    }

    /// <summary>
    /// First child bone handle of <paramref name="parent"/>, or -1.
    /// </summary>
    static int FirstChild(SkeletonRig rig, int parent)
    {
        foreach (int h in rig.Order)
            if (rig.Parent[h] == parent) return h;
        return -1;
    }

    /// <summary>
    /// All descendant bone handles of <paramref name="root"/> in topological order (<see cref="SkeletonRig.Order"/>), excluding <paramref name="root"/>.
    /// </summary>
    static int[] DescendantsOf(SkeletonRig rig, int root)
    {
        var set = new bool[rig.BoneCount];
        set[root] = true;
        var list = new List<int>();
        foreach (int h in rig.Order)
        {
            int p = rig.Parent[h];
            if (p >= 0 && set[p])
            {
                set[h] = true;
                list.Add(h);
            }
        }
        return [.. list];
    }

    /// <summary>
    /// Whether <paramref name="bone"/> or one of its ancestors carries a non-leg appendage token (tail, head, weapon, etc.).
    /// </summary>
    static bool IsExcludedBranch(SkeletonRig rig, int bone)
    {
        for (int cur = bone; cur >= 0; cur = rig.Parent[cur])
        {
            string? name = rig.ByHandle[cur]?.Name;
            if (string.IsNullOrEmpty(name)) continue;
            foreach (string token in ExcludedBoneTokens)
                if (ContainsWord(name, token)) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a bone name denotes a trunk/pelvis/root bone where leg discovery should stop.
    /// </summary>
    static bool IsTrunkName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (string token in TrunkBoneTokens)
            if (ContainsWord(name, token)) return true;
        return false;
    }

    /// <summary>
    /// Case-insensitive word-boundary token match on a bone name (splits on non-letters and camelCase, so <c>"ear"</c> matches <c>"Bip01 L Ear"</c>
    /// and <c>"ear_left1"</c> without falsely matching <c>"Forearm"</c>).
    /// </summary>
    static bool ContainsWord(string name, string token)
    {
        int start = 0;
        while ((start = name.IndexOf(token, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool leftOk = start == 0 || !char.IsLetter(name[start - 1]) || (char.IsLower(name[start - 1]) && char.IsUpper(name[start]));
            int end = start + token.Length;
            bool rightOk = end == name.Length || !char.IsLetter(name[end]) || char.IsUpper(name[end]);
            if (leftOk && rightOk) return true;
            start++;
        }
        return false;
    }
}
