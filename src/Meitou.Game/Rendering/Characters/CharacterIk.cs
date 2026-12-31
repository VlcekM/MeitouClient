using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Procedural full-body IK and terrain alignment for characters (the <c>ik</c> Meitou switch, on by default; visual only, never affects simulation):
/// adapts feet, legs, pelvis, spine and head (or quadruped/multi-legged creature bodies and limbs) to terrain slopes, building floors, stairs and
/// map-feature surfaces for any animation without clip metadata or slope lag.
/// </summary>
internal static class CharacterIk
{
    #region Settings and state

    /// <summary>
    /// Whether procedural full-body IK and terrain alignment is enabled (Meitou: on; Faithful: off).
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// Projected screen height (pixels) below which IK is skipped, and where it reaches full strength (smooth fade, no popping).
    /// </summary>
    public const float MinPixels = 18f, FadePixels = 32f;

    /// <summary>
    /// Projected screen height (pixels) over which fine IK details (terrain normals, ankle slope tilt, biped spine/head balance and quadruped neck
    /// counter-tilt) fade in smoothly; below the lower bound, fast pelvis/body and leg position IK still keeps feet planted on slopes.
    /// </summary>
    public const float DetailMinPixels = 36f, DetailFadePixels = 56f;

    /// <summary>
    /// Maximum distance from the eye (world units) for capturing nearby building/feature collision surfaces into <see cref="IkGround"/>.
    /// </summary>
    public const float GroundCaptureRadius = 1400f;

    /// <summary>
    /// Maximum terrain tilt angles (radians): 40 deg for feet/ankles, 35 deg for upright quadruped body alignment, 45 deg for crawling/lying bodies.
    /// </summary>
    const float MaxFootTilt = 0.698f, MaxBodyTilt = 0.611f, MaxCrawlTilt = 0.785f;

    /// <summary>
    /// Fast local-frame smoothing rates (1/s): zero lag on continuous slopes, smooth transitions across discrete stair risers and ledges.
    /// </summary>
    const float FootDownRate = 35f, FootNormalRate = 25f, PelvisRate = 28f, BodyTiltRate = 18f, BodyHeightRate = 22f;

    /// <summary>
    /// How fast (1/s) a leg takes up ground it finds and lets go of ground it loses (a ledge, a drop past its reach): taken or dropped at once, the
    /// foot jumped by the ground's whole height in one frame.
    /// </summary>
    const float GroundEaseRate = 8f;

    /// <summary>
    /// How far (share of the leg's length, about 1 cm on a person) a biped's foot may stay off its ground before the leg starts to follow, and where
    /// it follows fully: a nearly straight leg 0.8 % shorter bends its knee by 15 degrees, so floors a few degrees off level had people crouching.
    /// </summary>
    const float FootSlack = 0.010f, FootSlackEnd = 0.030f;

    /// <summary>
    /// Sole clearance above the ground (share of the leg's length, ~0.7–4.5 cm on a person) over which ankle/foot slope alignment fades out, so feet
    /// swinging in mid-air or dangling over a downhill side slope keep their natural animated orientation.
    /// </summary>
    const float FootAlignStart = 0.008f, FootAlignEnd = 0.050f;

    /// <summary>
    /// How far down and up (share of the leg's length) a biped's whole body follows the ground both feet share.
    /// </summary>
    const float MaxSharedDrop = 0.40f, MaxSharedLift = 0.35f;

    /// <summary>
    /// Smoothing rate (1/s) of the ground both feet share: slower than a stride, so a run over rough ground does not bob the body.
    /// </summary>
    const float SharedRate = 6f;

    /// <summary>
    /// Maximum game-time step before snapping state (returning on screen, load, long pause jump).
    /// </summary>
    const float LongGap = 0.25f;

    /// <summary>
    /// Per-character persistent IK state kept in <c>CharacterRenderer.CharState</c> (reused across frames, zero per-frame allocations).
    /// </summary>
    public sealed class State
    {
        /// <summary>
        /// Motion clock timestamp of the last IK solve (NaN: uninitialised).
        /// </summary>
        public double At = double.NaN;

        /// <summary>
        /// Character world root position and forward direction at the last solve (detects teleports and paused photo-mode adjustments).
        /// </summary>
        public Vector3 LastRootPos, LastForward;

        /// <summary>
        /// Smoothed model-space vertical pelvis/root offset.
        /// </summary>
        public float PelvisOffsetY;

        /// <summary>
        /// Smoothed ground height both of a biped's feet share, over the character's (world units).
        /// </summary>
        public float SharedGroundY;

        /// <summary>
        /// Smoothed model-space lateral pelvis weight-shift offset.
        /// </summary>
        public float PelvisShiftX;

        /// <summary>
        /// How a biped's hips trail its turns and how it leans into them.
        /// </summary>
        public CharacterIkTurn Turn;

        /// <summary>
        /// Smoothed world-space macro ground normal for quadruped/crawler body alignment.
        /// </summary>
        public Vector3 BodyNormal = Vector3.UnitY;

        /// <summary>
        /// Per-leg smoothed ground-relative height delta (<c>groundY - rootWorld.Y</c>).
        /// </summary>
        public float[] LegDeltaY = [];

        /// <summary>
        /// Per-leg smoothed world-space ground normal.
        /// </summary>
        public Vector3[] LegNormals = [];

        /// <summary>
        /// Whether per-leg smoothed state has been initialised.
        /// </summary>
        public bool[] LegValid = [];

        /// <summary>
        /// How much of its ground each leg follows, 0 to 1 (<see cref="GroundEaseRate"/>).
        /// </summary>
        public float[] LegShare = [];

        /// <summary>
        /// Cached shaped bind-pose foot Y per leg, refreshed only when <see cref="ShapedFor"/> changes.
        /// </summary>
        public float[] ShapedFootY = [];

        /// <summary>
        /// Cached model-space distance from each leg's foot bone down to its lowest rendered sole vertex in bind pose.
        /// </summary>
        public float[] SoleBelowFoot = [];

        /// <summary>
        /// Whether <see cref="SoleBelowFoot"/> was measured from rendered mesh boxes for each leg.
        /// </summary>
        public bool[] HasSole = [];

        /// <summary>
        /// Cached shaped bind-pose pelvis Y.
        /// </summary>
        public float ShapedPelvisY;

        /// <summary>
        /// The <see cref="SkeletonRig"/> and <see cref="BodyShapeData"/> that <see cref="ShapedFootY"/> was measured on.
        /// </summary>
        public SkeletonRig? ShapedRig;

        /// <summary>
        /// The body shape that <see cref="ShapedFootY"/> was measured on (null: neutral/unshaped).
        /// </summary>
        public BodyShapeData? ShapedFor;

        /// <summary>
        /// The character asset whose part boxes <see cref="SoleBelowFoot"/> was measured on (null when none).
        /// </summary>
        public CharacterAsset? ShapedAsset;

        /// <summary>
        /// Resets temporal smoothing so the next active solve snaps cleanly.
        /// </summary>
        public void Reset()
        {
            At = double.NaN;
            PelvisOffsetY = 0;
            PelvisShiftX = 0;
            SharedGroundY = 0;
            Turn = default;
            BodyNormal = Vector3.UnitY;
            Array.Clear(LegValid);
        }
    }

    /// <summary>
    /// Per-leg ground probe and weighting result for the current frame (kept on the stack).
    /// </summary>
    struct LegProbe
    {
        public bool Active, Hit;
        public Vector3 ProbeWorld, AnimFootWorld, GroundNormal;
        public float GroundY, GroundShift, StandGapWorld, GroundTargetY, TargetFootWorldY, OwnDeltaY, PlantWeight, UpStrideWeight,
            DownStrideWeight, FloorGuard, LegLength, SoleClearance, Share;
    }

    #endregion

    #region Entry point

    /// <summary>
    /// Applies procedural full-body IK and terrain alignment directly onto <paramref name="scratch"/>'s derived bone transforms in model space,
    /// before skinning matrices and attachment transforms are written. Safe to run in parallel across characters.
    /// </summary>
    public static void Solve(
        PoseScratch scratch, SkeletonRig rig, BodyShapeData? shape, in Matrix4x4 world, float scale, float lowering, float bodyHeight,
        float pixels, CharacterIkMode mode, BonePose? ragdoll, bool snap, double clock, IkGround ground, State state) =>
        Solve(scratch, rig, shape, asset: null, in world, scale, lowering, bodyHeight, pixels, mode, ragdoll, snap, clock, ground, state);

    /// <summary>
    /// Applies procedural full-body IK and terrain alignment directly onto <paramref name="scratch"/>'s derived bone transforms in model space,
    /// using <paramref name="asset"/>'s rendered part boxes (when provided) to anchor actual barefoot/boot/prosthetic soles to the ground.
    /// <paramref name="inCutRoom"/>: the character is in a room whose interior mask cuts the terrain, where one on a building's floor takes no
    /// other ground (<see cref="IkGround.OnRoomFloor"/>).
    /// </summary>
    public static void Solve(
        PoseScratch scratch, SkeletonRig rig, BodyShapeData? shape, CharacterAsset? asset, in Matrix4x4 world, float scale, float lowering,
        float bodyHeight, float pixels, CharacterIkMode mode, BonePose? ragdoll, bool snap, double clock, IkGround ground, State state,
        bool inCutRoom = false)
    {
        if (!Enabled || mode == CharacterIkMode.None || !ground.Ready || pixels < MinPixels)
        {
            state.Reset();
            return;
        }

        var ikRig = CharacterIkRig.For(rig);
        if (ikRig.Roots.Length == 0 || ikRig.BindHeight < 1f) return;

        float weight = ComputeOverallWeight(bodyHeight, scale, world, lowering, pixels, IsBodyRagdolled(ikRig, ragdoll) ? ragdoll : null);
        if (weight <= 1e-3f || !Matrix4x4.Invert(world, out var invWorld))
        {
            state.Reset();
            return;
        }

        float safeScale = scale > 1e-4f ? scale : 1f;
        float modelGroundY = lowering / safeScale;
        var rootWorld = Vector3.Transform(new Vector3(0, modelGroundY, 0), world);
        var forwardWorld = NormalizeOr(Vector3.TransformNormal(Vector3.UnitZ, world), Vector3.UnitZ);

        var (lastAt, lastRoot, lastForward) = (state.At, state.LastRootPos, state.LastForward);
        float dt = StepClock(state, rootWorld, forwardWorld, safeScale, snap, clock, out bool snapNow);
        if (ikRig.IsBiped && mode == CharacterIkMode.Full)
            StepTurn(state, rootWorld - lastRoot, lastForward, forwardWorld, safeScale, dt, snapNow, held: clock == lastAt && !snap);
        else
            state.Turn = default;
        bool roomFloor = inCutRoom && ground.OnRoomFloor(rootWorld);
        if (mode == CharacterIkMode.GroundAlign)
        {
            SolveGroundAlign(
                scratch, rig, ikRig, world, invWorld, rootWorld, safeScale, modelGroundY, weight, dt, snapNow, ragdoll, ground, roomFloor, state);
            return;
        }

        if (!ikRig.CanRunLegIk) return;

        EnsureState(state, rig, ikRig, shape, asset);
        float detailWeight = SmoothStep(DetailMinPixels, DetailFadePixels, pixels);
        if (ikRig.IsBiped)
            SolveBiped(
                scratch, rig, ikRig, world, invWorld, rootWorld, safeScale, modelGroundY, weight, detailWeight, dt, snapNow, ragdoll, ground,
                roomFloor, state);
        else
            SolveMultiLeg(
                scratch, ikRig, world, invWorld, rootWorld, safeScale, modelGroundY, weight, detailWeight, dt, snapNow, ragdoll, ground,
                roomFloor, state);
    }

    /// <summary>
    /// True when <paramref name="ragdoll"/> places the character's whole body, by its root or pelvis (whole-body ragdoll or get-up blend). A pose of
    /// other bones leaves the hips, and so the legs, to the animation: a crippled limb, or a spine bent by a code mod's hit reaction.
    /// </summary>
    static bool IsBodyRagdolled(CharacterIkRig ikRig, BonePose? ragdoll)
    {
        if (ragdoll is null) return false;

        var set = ragdoll.Set;
        if (ikRig.Pelvis >= 0 && ikRig.Pelvis < set.Length && set[ikRig.Pelvis]) return true;
        foreach (int r in ikRig.Roots)
            if (r >= 0 && r < set.Length && set[r]) return true;

        return false;
    }

    /// <summary>
    /// True when <paramref name="ragdoll"/> drives any bone of <paramref name="leg"/> (e.g. a crippled limb on a partial ragdoll).
    /// </summary>
    static bool IsLegRagdolled(IkLeg leg, BonePose? ragdoll)
    {
        if (ragdoll is null) return false;

        var set = ragdoll.Set;
        foreach (int b in leg.Chain)
            if (b >= 0 && b < set.Length && set[b]) return true;

        return false;
    }

    /// <summary>
    /// Combines screen-size fade, ragdoll get-up blend and deep-water swim fade into a single 0..1 IK weight.
    /// </summary>
    static float ComputeOverallWeight(float bodyHeight, float scale, in Matrix4x4 world, float lowering, float pixels, BonePose? ragdoll)
    {
        float weight = SmoothStep(MinPixels, FadePixels, pixels);
        if (ragdoll is not null)
        {
            float ragdollFade = 1f - Math.Clamp(ragdoll.Weight, 0f, 1f);
            weight *= ragdollFade;
            if (weight <= 1e-3f) return 0;
        }

        float rootY = world.Translation.Y + lowering;
        float worldHeight = MathF.Max(bodyHeight * MathF.Max(scale, 0.1f), 4f);
        float waterDepth = WorldWater.Height - rootY;
        if (waterDepth > 0.45f * worldHeight)
            weight *= 1f - SmoothStep(0.45f * worldHeight, 0.65f * worldHeight, waterDepth);

        return weight;
    }

    /// <summary>
    /// Computes the game-time step and detects snaps (first frame, off-screen return, teleport, or paused photo-mode relocation).
    /// </summary>
    static float StepClock(State state, Vector3 rootWorld, Vector3 forwardWorld, float scale, bool snap, double clock, out bool snapNow)
    {
        float dt = double.IsNaN(state.At) || snap ? -1f : (float)(clock - state.At);
        if (dt is < 0 and > -0.05f) dt = 0;

        float jumpLimit = 15f * scale;
        bool jumped = !double.IsNaN(state.At) && Vector3.DistanceSquared(rootWorld, state.LastRootPos) > jumpLimit * jumpLimit;
        bool paused = dt == 0 && !double.IsNaN(state.At);
        snapNow = dt < 0 || dt > LongGap || jumped || paused;
        state.At = clock;
        state.LastRootPos = rootWorld;
        state.LastForward = forwardWorld;
        return snapNow ? 0f : dt;
    }

    /// <summary>
    /// Advances the hips' trail behind a turn (<see cref="CharacterIkTurn"/>); <paramref name="held"/>: the motion clock stands still (a pause), and
    /// the hips keep where they are.
    /// </summary>
    static void StepTurn(State state, Vector3 moved, Vector3 lastForward, Vector3 forward, float scale, float dt, bool snapNow, bool held)
    {
        if (!snapNow)
        {
            float speed = new Vector2(moved.X, moved.Z).Length() / (scale * MathF.Max(dt, 1e-4f));
            state.Turn.Step(CharacterIkTurn.YawBetween(lastForward, forward), speed, dt);
        }
        else if (!held) state.Turn = default;
    }

    /// <summary>
    /// Sizes per-leg arrays and caches shaped bind-pose foot/pelvis heights and actual sole clearances whenever the rig, shape or asset changes.
    /// </summary>
    static void EnsureState(State state, SkeletonRig rig, CharacterIkRig ikRig, BodyShapeData? shape, CharacterAsset? asset)
    {
        int n = ikRig.Legs.Length;
        if (state.LegDeltaY.Length != n)
        {
            state.LegDeltaY = new float[n];
            state.LegNormals = new Vector3[n];
            state.LegValid = new bool[n];
            state.LegShare = new float[n];
            Array.Fill(state.LegNormals, Vector3.UnitY);
        }

        if (ReferenceEquals(state.ShapedRig, rig) && ReferenceEquals(state.ShapedFor, shape)
            && ReferenceEquals(state.ShapedAsset, asset) && state.ShapedFootY.Length == n)
            return;

        state.ShapedRig = rig;
        state.ShapedFor = shape;
        state.ShapedAsset = asset;
        if (state.ShapedFootY.Length != n)
        {
            state.ShapedFootY = new float[n];
            state.SoleBelowFoot = new float[n];
            state.HasSole = new bool[n];
        }

        if (shape is null)
        {
            for (int k = 0; k < n; k++) state.ShapedFootY[k] = ikRig.Legs[k].BindFootY;
            state.ShapedPelvisY = ikRig.BindPelvisY;
            MeasureSoles(rig, ikRig, asset, rig.BindPosition, rig.BindScale, state.SoleBelowFoot, state.HasSole);
            return;
        }

        var bind = rig.Rent();
        try
        {
            bind.PoseDerived(shape, []);
            for (int k = 0; k < n; k++) state.ShapedFootY[k] = bind.DerivedPosition[ikRig.Legs[k].Foot].Y;
            state.ShapedPelvisY = ikRig.Pelvis >= 0 ? bind.DerivedPosition[ikRig.Pelvis].Y : 0;
            MeasureSoles(rig, ikRig, asset, bind.DerivedPosition, bind.DerivedScale, state.SoleBelowFoot, state.HasSole);
        }
        finally
        {
            rig.Return(bind);
        }
    }

    /// <summary>
    /// Measures each biped leg's bind-pose sole clearance below its foot bone from <paramref name="asset"/>'s skinned part boxes (body, boots,
    /// sandals and leg replacements), matching <see cref="PoseScratch.WriteSkin"/>'s bind-pose scaling exactly. Includes calf boxes (peg-legged
    /// races like Hive/Skeleton and Economy prosthetics) and all descendants of the foot bone (modded multi-toe/claw rigs); skips races whose
    /// neutral bind mesh hovers more than 1 unit above Y = 0 so intentionally levitating modded races keep their height.
    /// </summary>
    static void MeasureSoles(
        SkeletonRig rig, CharacterIkRig ikRig, CharacterAsset? asset, Vector3[] derivedPos, Vector3[] derivedScale, float[] soleBelowFoot,
        bool[] hasSole)
    {
        if (!ikRig.IsBiped || asset is null || asset.Parts.Count == 0)
        {
            Array.Clear(hasSole);
            return;
        }

        int hiddenLimbs = asset.Appearance?.HiddenLimbs ?? 0;
        for (int k = 0; k < ikRig.Legs.Length; k++)
        {
            var leg = ikRig.Legs[k];
            bool hideBody = (leg.Side > 0 && (hiddenLimbs & (1 << 2)) != 0) || (leg.Side < 0 && (hiddenLimbs & (1 << 3)) != 0);
            float minSoleY = LowestFootVertexY(rig, asset, leg, hideBody, derivedPos, derivedScale, out float rawMinBindY);
            if (float.IsPositiveInfinity(minSoleY) || rawMinBindY > 1f)
            {
                hasSole[k] = false;
                continue;
            }

            float footY = derivedPos[leg.Foot].Y;
            float maxSole = MathF.Max(0.40f * leg.BindLength * MathF.Max(derivedScale[leg.Foot].Y, 0.5f), 2.5f);
            soleBelowFoot[k] = Math.Clamp(footY - minSoleY, 0f, maxSole);
            hasSole[k] = true;
        }
    }

    /// <summary>
    /// Lowest bind-pose skinned Y (and unshaped bind-pose minimum Y <paramref name="rawMinBindY"/>) among <paramref name="asset"/>'s active parts
    /// for <paramref name="leg"/>'s calf, foot and all foot-descendant bones.
    /// </summary>
    static float LowestFootVertexY(
        SkeletonRig rig, CharacterAsset asset, IkLeg leg, bool hideBody, Vector3[] derivedPos, Vector3[] derivedScale, out float rawMinBindY)
    {
        int foot = leg.Foot, calf = leg.Chain.Length >= 2 ? leg.Chain[^2] : -1;
        ReadOnlySpan<int> footKids = leg.Descendants.Length > 0 ? leg.Descendants[^1] : default;
        float minY = float.PositiveInfinity;
        rawMinBindY = float.PositiveInfinity;

        foreach (var part in asset.Parts)
        {
            if (!part.Shared || part.Showing.IsWeapon || part.PickBoxes.Length == 0) continue;
            if (part.IsBody && hideBody) continue;
            if ((part.HideSide == 1 && leg.Side > 0) || (part.HideSide == 2 && leg.Side < 0)) continue;

            foreach (ref readonly var box in part.PickBoxes.AsSpan())
            {
                int bone = box.Bone;
                if (!MatchesFootBone(bone, foot, calf, footKids) || (uint)bone >= (uint)derivedPos.Length) continue;

                if (box.Min.Y < rawMinBindY) rawMinBindY = box.Min.Y;
                float bindScaleY = MathF.Abs(rig.BindScale[bone].Y) > 1e-4f ? rig.BindScale[bone].Y : 1f;
                float y = derivedPos[bone].Y + (box.Min.Y - rig.BindPosition[bone].Y) * (derivedScale[bone].Y / bindScaleY);
                if (y < minY) minY = y;
            }
        }

        return minY;
    }

    /// <summary>
    /// Whether <paramref name="bone"/> is a leg's foot, calf, or any descendant of its foot (toes, claws, modded foot tips).
    /// </summary>
    static bool MatchesFootBone(int bone, int foot, int calf, ReadOnlySpan<int> footKids)
    {
        if (bone == foot || (calf >= 0 && bone == calf)) return true;
        for (int i = 0; i < footKids.Length; i++)
            if (footKids[i] == bone) return true;
        return false;
    }

    #endregion

    #region Ground alignment (crawlers and grounded sleepers)

    /// <summary>
    /// Aligns a crawling or grounded lying character's root orientation and ground clearance to the macro terrain slope across its posed footprint,
    /// preserving any partial-ragdoll limbs' world-space ground contact and flexing propped-up crawling torsos into steep uphill slopes.
    /// </summary>
    static void SolveGroundAlign(
        PoseScratch scratch, SkeletonRig rig, CharacterIkRig ikRig, in Matrix4x4 world, in Matrix4x4 invWorld, Vector3 rootWorld, float scale,
        float modelGroundY, float weight, float dt, bool snapNow, BonePose? ragdoll, IkGround ground, bool roomFloor, State state)
    {
        var targetNormal = SampleProneGroundPlane(scratch, ikRig, world, rootWorld, scale, ground, roomFloor, out float targetGroundY);
        float targetOffsetY = Math.Clamp((targetGroundY - rootWorld.Y) / scale, -0.15f * ikRig.BindHeight, 0.25f * ikRig.BindHeight);

        if (snapNow)
        {
            state.BodyNormal = targetNormal;
            state.PelvisOffsetY = targetOffsetY;
        }
        else if (dt > 0)
        {
            state.BodyNormal = NormalizeOr(Vector3.Lerp(state.BodyNormal, targetNormal, ExpBlend(dt, BodyTiltRate)), Vector3.UnitY);
            state.PelvisOffsetY += (targetOffsetY - state.PelvisOffsetY) * ExpBlend(dt, BodyHeightRate);
        }

        var upModel = NormalizeOr(Vector3.TransformNormal(Vector3.UnitY, invWorld), Vector3.UnitY);
        var normalModel = NormalizeOr(Vector3.TransformNormal(state.BodyNormal, invWorld), upModel);
        var tilt = Nlerp(Quaternion.Identity, FromTo(upModel, normalModel), weight);

        // Measure pre-tilt spine rise so propped-up crawling poses hug steep uphill slopes without bending flat sleeping bodies into the ground.
        float preSpineRise = ikRig.Pelvis >= 0 && ikRig.Spine.Length > 0
            ? scratch.DerivedPosition[ikRig.Spine[^1]].Y - scratch.DerivedPosition[ikRig.Pelvis].Y
            : 0;

        // Snapshot any partial-ragdoll limbs (already simulated in world space on the sloped terrain) so rotating the animated trunk does not
        // double-tilt them underground uphill or kick them skyward downhill.
        int boneCount = rig.BoneCount;
        bool saveRagdoll = ragdoll is not null && boneCount <= 256;
        Span<int> ragOwnerParent = saveRagdoll ? stackalloc int[boneCount] : default;
        Span<Vector3> prePos = saveRagdoll ? stackalloc Vector3[boneCount] : default;
        Span<Quaternion> preRot = saveRagdoll ? stackalloc Quaternion[boneCount] : default;
        if (saveRagdoll) saveRagdoll = SnapshotRagdollLimbs(scratch, rig, ragdoll!, ragOwnerParent, prePos, preRot);

        if (!tilt.IsIdentity)
        {
            var pivot = new Vector3(0, modelGroundY, 0);
            RotateWholeSkeleton(scratch, pivot, tilt);
        }

        float offsetY = state.PelvisOffsetY * weight;
        if (MathF.Abs(offsetY) > 1e-4f) TranslateWholeSkeleton(scratch, new Vector3(0, offsetY, 0));

        // When crawling uphill with a propped-up torso, flex the spine forward toward the slope so the chest and reaching hands hug the ground
        // instead of rearing skyward (30 deg crawl pitch + 32 deg hill = 62 deg without this), while keeping the head looking up the slope.
        ApplyCrawlUphillHug(scratch, ikRig, normalModel, tilt, preSpineRise, weight);

        if (saveRagdoll) RestoreRagdollLimbs(scratch, ragOwnerParent, prePos, preRot);
    }

    /// <summary>
    /// Samples the ground at the prone character's center and four posed-footprint extents, fitting a clamped ground normal and returning the
    /// higher of the center ground and fitted plane height at <paramref name="rootWorld"/> so bodies neither sink on crests nor bury ends in dips.
    /// </summary>
    static Vector3 SampleProneGroundPlane(
        PoseScratch scratch, CharacterIkRig ikRig, in Matrix4x4 world, Vector3 rootWorld, float scale, IkGround ground, bool roomFloor,
        out float targetGroundY)
    {
        MeasureProneFootprint(scratch, ikRig, scale, out float frontSpan, out float backSpan, out float sideSpan);
        float maxStep = MathF.Max(MathF.Max(frontSpan, backSpan), sideSpan) * 1.5f;
        var fwd = NormalizeOr(new Vector3(world.M31, 0, world.M33), Vector3.UnitZ);
        var right = new Vector3(-fwd.Z, 0, fwd.X);

        Span<Vector3> pts = stackalloc Vector3[5];
        int count = 0;
        var avgNormal = Vector3.Zero;
        bool hasCenter = ground.Sample(rootWorld.X, rootWorld.Z, rootWorld.Y, maxStep, maxStep, roomFloor, out float centerH, out var centerN);
        if (hasCenter)
        {
            pts[count++] = new Vector3(rootWorld.X, centerH, rootWorld.Z);
            avgNormal += centerN;
        }

        ReadOnlySpan<Vector3> offsets = [fwd * frontSpan, -fwd * backSpan, right * sideSpan, -right * sideSpan];
        for (int i = 0; i < 4; i++)
        {
            var p = rootWorld + offsets[i];
            if (!ground.Sample(p.X, p.Z, rootWorld.Y, maxStep, maxStep, roomFloor, out float h, out var n)) continue;

            pts[count++] = new Vector3(p.X, h, p.Z);
            avgNormal += n;
        }

        float planeY = hasCenter ? centerH : rootWorld.Y;
        var targetNormal = count >= 3
            ? FitGroundPlaneAt(pts[..count], avgNormal, rootWorld.X, rootWorld.Z, out planeY)
            : count > 0
                ? NormalizeOr(avgNormal, Vector3.UnitY)
                : Vector3.UnitY;

        targetGroundY = hasCenter ? MathF.Max(centerH, planeY) : planeY;
        return ClampNormal(targetNormal, MaxCrawlTilt);
    }

    /// <summary>
    /// Marks every bone owned by a partial-limb <paramref name="ragdoll"/> (and its descendants) with the animated parent bone of its ragdoll root
    /// (-1 for animated bones) and snapshots pre-tilt poses so <see cref="RestoreRagdollLimbs"/> can preserve world-space slope contact.
    /// </summary>
    static bool SnapshotRagdollLimbs(
        PoseScratch scratch, SkeletonRig rig, BonePose ragdoll, Span<int> ragOwnerParent, Span<Vector3> prePos, Span<Quaternion> preRot)
    {
        ragOwnerParent.Fill(-1);
        var set = ragdoll.Set;
        bool any = false;
        int count = rig.BoneCount;

        for (int i = 0; i < count; i++)
        {
            int h = rig.Order[i];
            int p = rig.Parent[h];
            if (p >= 0 && ragOwnerParent[p] >= 0)
            {
                ragOwnerParent[h] = ragOwnerParent[p];
                any = true;
            }
            else if (h < set.Length && set[h] && p >= 0)
            {
                ragOwnerParent[h] = p;
                any = true;
            }
        }

        if (!any) return false;

        scratch.DerivedPosition.AsSpan(0, count).CopyTo(prePos);
        scratch.DerivedRotation.AsSpan(0, count).CopyTo(preRot);
        return true;
    }

    /// <summary>
    /// Restores partial-ragdoll limb orientations from before the slope tilt and shifts each limb by its animated parent socket's displacement so
    /// the limb stays seamlessly attached at the hip/shoulder while keeping its physics-simulated terrain contact.
    /// </summary>
    static void RestoreRagdollLimbs(PoseScratch scratch, ReadOnlySpan<int> ragOwnerParent, ReadOnlySpan<Vector3> prePos,
        ReadOnlySpan<Quaternion> preRot)
    {
        var pos = scratch.DerivedPosition;
        var rot = scratch.DerivedRotation;
        for (int h = 0; h < ragOwnerParent.Length; h++)
        {
            int parent = ragOwnerParent[h];
            if (parent < 0) continue;

            var socketShift = pos[parent] - prePos[parent];
            pos[h] = prePos[h] + socketShift;
            rot[h] = preRot[h];
        }
    }

    /// <summary>
    /// Flexes a propped-up crawling character's spine gently toward an uphill slope (and counter-pitches neck/head so gaze stays forward) so the
    /// upper body and hands hug the hill rather than rearing back.
    /// </summary>
    static void ApplyCrawlUphillHug(PoseScratch scratch, CharacterIkRig ikRig, Vector3 normalModel, Quaternion tilt, float preSpineRise, float weight)
    {
        int spineCount = ikRig.Spine.Length;
        if (spineCount == 0 || preSpineRise <= 0.5f) return;

        float uphillSin = -normalModel.Z;
        if (uphillSin <= 0.05f) return;

        float propWeight = SmoothStep(0.5f, 1.4f, preSpineRise);
        float uphillAngle = MathF.Asin(Math.Clamp(uphillSin, 0f, 0.72f));
        float hug = MathF.Min(uphillAngle * 0.32f, 0.21f) * propWeight * weight;
        if (hug <= 1e-3f) return;

        var pitchAxis = NormalizeOr(Vector3.Transform(Vector3.UnitX, tilt), Vector3.UnitX);
        var spineDelta = Quaternion.CreateFromAxisAngle(pitchAxis, hug / spineCount);
        for (int i = 0; i < spineCount; i++)
            RotateSubtree(scratch, ikRig.Spine[i], ikRig.SpineDescendants[i], spineDelta);

        float headLift = -hug * 0.45f;
        if (ikRig.Neck >= 0)
            RotateSubtree(scratch, ikRig.Neck, ikRig.NeckDescendants, Quaternion.CreateFromAxisAngle(pitchAxis, headLift * 0.45f));
        if (ikRig.Head >= 0)
            RotateSubtree(scratch, ikRig.Head, ikRig.HeadDescendants, Quaternion.CreateFromAxisAngle(pitchAxis, headLift * 0.55f));
    }

    /// <summary>
    /// Measures a crawling or lying pose's forward, backward and lateral extents in world units, clamped to body-height bounds so outstretched
    /// extremities do not over-stretch the ground sample patch.
    /// </summary>
    static void MeasureProneFootprint(PoseScratch scratch, CharacterIkRig ikRig, float scale, out float frontSpan, out float backSpan,
        out float sideSpan)
    {
        float minZ = 0, maxZ = 0, maxAbsX = 0;
        var pos = scratch.DerivedPosition;
        for (int i = 0; i < pos.Length; i++)
        {
            var p = pos[i];
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;
            float ax = MathF.Abs(p.X);
            if (ax > maxAbsX) maxAbsX = ax;
        }

        float minLong = MathF.Max(ikRig.BindHeight * 0.20f, 2.5f);
        float maxLong = MathF.Max(ikRig.BindHeight * 0.45f, 4.0f);
        float minSide = MathF.Max(ikRig.BindHeight * 0.14f, 2.0f);
        float maxSide = MathF.Max(ikRig.BindHeight * 0.28f, 3.0f);

        frontSpan = Math.Clamp(maxZ, minLong, maxLong) * scale;
        backSpan = Math.Clamp(-minZ, minLong, maxLong) * scale;
        sideSpan = Math.Clamp(maxAbsX, minSide, maxSide) * scale;
    }

    #endregion

    #region Biped full-body IK

    /// <summary>
    /// Full-body procedural IK for bipeds: ground probes, pelvis drop and lateral weight shift, hip roll, uphill/downhill torso lean, distributed
    /// spine and head counter-compensation, twist-free leg IK and terrain-aligned foot orientation.
    /// </summary>
    static void SolveBiped(
        PoseScratch scratch, SkeletonRig rig, CharacterIkRig ikRig, in Matrix4x4 world, in Matrix4x4 invWorld, Vector3 rootWorld, float scale,
        float modelGroundY, float weight, float detailWeight, float dt, bool snapNow, BonePose? ragdoll, IkGround ground, bool roomFloor,
        State state)
    {
        int legCount = ikRig.Legs.Length;
        bool needDetail = detailWeight > 1e-3f;
        Span<LegProbe> probes = stackalloc LegProbe[legCount];
        ProbeLegs(scratch, ikRig, world, rootWorld, scale, modelGroundY, dt, snapNow, needDetail, ragdoll, ground, roomFloor, state, probes);

        float avgLegLen = 0;
        int activeCount = 0;
        for (int k = 0; k < legCount; k++)
        {
            if (!probes[k].Active) continue;
            avgLegLen += probes[k].LegLength;
            activeCount++;
        }
        if (activeCount == 0) return;
        avgLegLen /= activeCount;
        float sharedY = ShareGround(probes, avgLegLen * scale, dt, snapNow, state) / scale;

        // 1. Measure each leg's pre-balance animated hip-to-foot extension so upright straight-legged stances are never forced to crouch.
        Span<float> animReaches = stackalloc float[legCount];
        for (int k = 0; k < legCount; k++)
            animReaches[k] = Vector3.Distance(scratch.DerivedPosition[ikRig.Legs[k].Chain[0]], scratch.DerivedPosition[ikRig.Legs[k].Foot]);

        // 2. Save pre-balance animated foot rotations so foot slope alignment never double-counts pelvis roll/pitch.
        Span<Quaternion> animFootRots = stackalloc Quaternion[legCount];
        if (needDetail)
            for (int k = 0; k < legCount; k++) animFootRots[k] = scratch.DerivedRotation[ikRig.Legs[k].Foot];

        // 3. Full-body balance first: natural hip roll raises the uphill socket and lowers the downhill socket while the spine counter-rolls to
        //    keep the upper torso and shoulders upright (no slouching).
        var turnedHips = Quaternion.Identity;
        if (needDetail) turnedHips = ApplyBipedBalance(scratch, rig, ikRig, probes, state.Turn, invWorld, scale, weight * detailWeight);

        // 4. Reach-based pelvis height (drops only for genuine reach deficit beyond the leg's straight standing extension, or lifts gently within
        //    spare reach to minimise uphill knee bend) + subtle lateral weight shift.
        ComputeBipedPelvisTargets(scratch, ikRig, probes, animReaches, invWorld, scale, sharedY, avgLegLen, weight, state, out float targetPelvisY,
            out float targetShiftX);
        if (snapNow)
        {
            state.PelvisOffsetY = targetPelvisY;
            state.PelvisShiftX = targetShiftX;
        }
        else if (dt > 0)
        {
            float f = ExpBlend(dt, PelvisRate);
            state.PelvisOffsetY += (targetPelvisY - state.PelvisOffsetY) * f;
            state.PelvisShiftX += (targetShiftX - state.PelvisShiftX) * f;
        }

        if (MathF.Abs(state.PelvisOffsetY) > 1e-4f || MathF.Abs(state.PelvisShiftX) > 1e-4f)
            TranslateWholeSkeleton(scratch, new Vector3(state.PelvisShiftX, state.PelvisOffsetY, 0));

        // 5. Per-leg IK and ankle/foot slope matching (solved from the adjusted hip sockets so feet stay locked to ground).
        var upModel = needDetail ? NormalizeOr(Vector3.TransformNormal(Vector3.UnitY, invWorld), Vector3.UnitY) : Vector3.UnitY;
        for (int k = 0; k < legCount; k++)
        {
            ref readonly var probe = ref probes[k];
            if (!probe.Active || !probe.Hit) continue;

            // The hips turned the whole leg: the foot keeps the animation's direction.
            if (!turnedHips.IsIdentity)
                RotateSubtree(scratch, ikRig.Legs[k].Foot, ikRig.Legs[k].Descendants[^1], Quaternion.Inverse(turnedHips));
            SolveOneLeg(scratch, ikRig.Legs[k], probe, animFootRots[k], world, invWorld, scale, upModel, upModel, pinHorizontal: true, weight,
                detailWeight);
        }
    }

    /// <summary>
    /// Splits the feet's ground shifts into what both share, which the whole body follows with the animation's pose kept (removing both ground-height
    /// differences and body-shape / standing-idle sole hover), and each foot's own difference, left out while small (<see cref="FootSlack"/>).
    /// Returns the shared vertical shift (world units).
    /// </summary>
    static float ShareGround(Span<LegProbe> probes, float legLength, float dt, bool snapNow, State state)
    {
        float sharedStandGap = float.MaxValue;
        foreach (ref readonly var p in probes)
        {
            if (!p.Active) continue;
            if (!p.Hit)
            {
                sharedStandGap = 0;
                break;
            }
            sharedStandGap = MathF.Min(sharedStandGap, p.StandGapWorld);
        }
        if (sharedStandGap == float.MaxValue) sharedStandGap = 0;

        if (sharedStandGap > 1e-4f)
        {
            foreach (ref var p in probes)
            {
                if (!p.Active || !p.Hit) continue;
                p.GroundShift -= sharedStandGap;
                p.GroundTargetY -= sharedStandGap;
            }
        }

        float target = Math.Clamp(SharedHeight(probes), -MaxSharedDrop * legLength, MaxSharedLift * legLength);
        state.SharedGroundY = snapNow ? target : state.SharedGroundY + (target - state.SharedGroundY) * ExpBlend(dt, SharedRate);

        foreach (ref var p in probes)
        {
            if (!p.Active || !p.Hit) continue;
            float fullDelta = p.GroundTargetY - p.AnimFootWorld.Y;
            float own = fullDelta - state.SharedGroundY;
            p.OwnDeltaY = own * SmoothStep(FootSlack * legLength, FootSlackEnd * legLength, MathF.Abs(own));
            p.GroundTargetY = p.AnimFootWorld.Y + state.SharedGroundY + p.OwnDeltaY;
            p.TargetFootWorldY = p.AnimFootWorld.Y + state.SharedGroundY + StrideBlend(p.OwnDeltaY, p);
        }
        return state.SharedGroundY;
    }

    /// <summary>
    /// The ground shift that every active foot shares: the smallest of them on the same side, 0 for one above and one below or a foot without ground.
    /// </summary>
    static float SharedHeight(ReadOnlySpan<LegProbe> probes)
    {
        float low = float.MaxValue, high = float.MinValue;
        foreach (ref readonly var p in probes)
        {
            if (!p.Active) continue;
            if (!p.Hit) return 0;
            low = MathF.Min(low, p.GroundShift);
            high = MathF.Max(high, p.GroundShift);
        }
        return low > 0 ? low : high < 0 ? high : 0;
    }

    /// <summary>
    /// Computes desired biped pelvis vertical offset and lateral weight shift from post-roll hip sockets and active foot probes: preserves straight
    /// supporting legs without forcing a crouch, following the ground both feet share (<paramref name="sharedY"/>), dropping further only for genuine
    /// reach deficit and lifting gently within spare reach when an uphill foot rises.
    /// </summary>
    static void ComputeBipedPelvisTargets(
        PoseScratch scratch, CharacterIkRig ikRig, ReadOnlySpan<LegProbe> probes, ReadOnlySpan<float> animReaches, in Matrix4x4 invWorld,
        float scale, float sharedY, float avgLegLen, float weight, State state, out float pelvisY, out float shiftX)
    {
        float maxDropNeeded = 0;
        float minSpareReach = float.MaxValue;
        float maxDelta = float.MinValue;
        float sumDelta = 0;
        float minPlant = 1f, maxPlant = 0;
        int hitCount = 0;

        for (int k = 0; k < probes.Length; k++)
        {
            ref readonly var p = ref probes[k];
            if (!p.Active || !p.Hit) continue;
            hitCount++;

            var hip = scratch.DerivedPosition[ikRig.Legs[k].Chain[0]];
            var targetWorld = new Vector3(p.AnimFootWorld.X, p.TargetFootWorldY, p.AnimFootWorld.Z);
            var targetModel = Vector3.Transform(targetWorld, invWorld);

            float dx = targetModel.X - hip.X;
            float dz = targetModel.Z - hip.Z;
            // Allow the animation's own extension however straight: the standing idles hold the leg at 99.99%.
            float comfortReach = MathF.Max(animReaches[k], 0.988f * p.LegLength);
            float maxVert = MathF.Sqrt(MathF.Max(comfortReach * comfortReach - (dx * dx + dz * dz), 0));
            float neededVert = hip.Y + sharedY - targetModel.Y;

            // Only drop the pelvis when the leg genuinely cannot reach its target at natural straight-leg extension.
            float dropNeeded = MathF.Max(neededVert - maxVert, 0) * p.PlantWeight;
            if (dropNeeded > maxDropNeeded) maxDropNeeded = dropNeeded;

            float spare = MathF.Max(maxVert - neededVert, 0);
            if (p.PlantWeight > 0.25f && spare < minSpareReach) minSpareReach = spare;

            if (p.OwnDeltaY > maxDelta) maxDelta = p.OwnDeltaY;
            sumDelta += p.OwnDeltaY;
            if (p.PlantWeight < minPlant) minPlant = p.PlantWeight;
            if (p.PlantWeight > maxPlant) maxPlant = p.PlantWeight;
        }

        if (hitCount == 0 || maxPlant <= 1e-3f)
        {
            pelvisY = 0;
            shiftX = 0;
            return;
        }

        float raw = -maxDropNeeded;
        if (maxDropNeeded <= 1e-4f && hitCount >= 2 && minPlant > 0.25f && minSpareReach < float.MaxValue)
        {
            // When both feet are planted and the downhill leg still has spare straight-leg reach, lift the hips slightly so the character stands
            // tall and avoids deep uphill knee bending.
            float desiredLift = MathF.Max(maxDelta / scale * 0.45f, sumDelta / (hitCount * scale));
            if (desiredLift > 0) raw = MathF.Min(MathF.Min(desiredLift * minPlant, minSpareReach), 0.16f * avgLegLen);
        }

        float upright = Upright(scratch, ikRig, state);
        if (sharedY < 0) sharedY *= upright;
        float maxDrop = MaxPelvisDrop(avgLegLen, maxDelta / scale) * upright;

        pelvisY = (sharedY + Math.Clamp(raw, -maxDrop, 0.16f * avgLegLen)) * weight;
        shiftX = LateralShift(ikRig, probes, scale) * weight;
    }

    /// <summary>
    /// How far the pose stands up (1) rather than sits or crouches deeply (0), from the pelvis's height: a seated one must not drop into its seat.
    /// </summary>
    static float Upright(PoseScratch scratch, CharacterIkRig ikRig, State state) =>
        state.ShapedPelvisY > 1f ? SmoothStep(0.45f, 0.72f, scratch.DerivedPosition[ikRig.Pelvis].Y / state.ShapedPelvisY) : 1f;

    /// <summary>
    /// The most the hips may drop (model units): less when the other foot is <paramref name="highest"/> over its place, against an impossible crouch.
    /// </summary>
    static float MaxPelvisDrop(float legLength, float highest)
    {
        float maxDrop = 0.40f * legLength;
        if (highest <= 0) return maxDrop;

        float headRoom = MathF.Max(0.26f * legLength - highest, 0);
        return MathF.Min(maxDrop, MathF.Max(headRoom, 0.20f * legLength));
    }

    /// <summary>
    /// A subtle hip shift (model units) toward the lower supporting leg when both feet are planted on ground of different heights.
    /// </summary>
    static float LateralShift(CharacterIkRig ikRig, ReadOnlySpan<LegProbe> probes, float scale)
    {
        if (probes.Length < 2 || !probes[0].Hit || !probes[1].Hit) return 0;

        float hDiff = (probes[0].OwnDeltaY - probes[1].OwnDeltaY) / scale;
        float bothPlanted = MathF.Min(probes[0].PlantWeight, probes[1].PlantWeight);
        float sideSign = ikRig.Legs[0].Side != 0 ? ikRig.Legs[0].Side : 1f;
        return Math.Clamp(-hDiff * sideSign * 0.05f * bothPlanted, -0.18f, 0.18f);
    }

    /// <summary>
    /// Applies natural biped hip roll (raising the uphill hip socket and lowering the downhill socket to minimise knee crouch), with full spine
    /// counter-roll so the shoulders and upper body stay tall and level (no slouching). In a turn the hips also trail by <paramref name="turn"/>, the
    /// spine turning back so the chest keeps the animation's facing, and the body leans into it. Returns the turn's part of the hips' rotation.
    /// </summary>
    static Quaternion ApplyBipedBalance(
        PoseScratch scratch, SkeletonRig rig, CharacterIkRig ikRig, ReadOnlySpan<LegProbe> probes, in CharacterIkTurn turn, in Matrix4x4 invWorld,
        float scale, float weight)
    {
        if (ikRig.Pelvis < 0 || probes.Length < 2) return Quaternion.Identity;

        float bothPlanted = probes[0].Hit && probes[1].Hit ? MathF.Min(probes[0].PlantWeight, probes[1].PlantWeight) : 0;
        float anyPlanted = MathF.Max(probes[0].Hit ? probes[0].PlantWeight : 0, probes[1].Hit ? probes[1].PlantWeight : 0);

        // The hips turn only over two legs that can keep their feet in place.
        float turnWeight = probes[0].Hit && probes[1].Hit ? MathF.Min(probes[0].Share, probes[1].Share) * weight : 0;
        bool turning = turnWeight > 1e-3f && turn.Visible;
        if (anyPlanted <= 1e-3f && !turning) return Quaternion.Identity;

        // Lateral hip roll (+Z axis in model space lifts +X left hip and lowers -X right hip; kept subtle so skirts and belts never skew).
        float hipRoll = 0;
        if (bothPlanted > 1e-3f)
        {
            float sideSign = ikRig.Legs[0].Side != 0 ? ikRig.Legs[0].Side : 1f;
            float hDiff = (probes[0].OwnDeltaY - probes[1].OwnDeltaY) * sideSign / scale;
            hipRoll = Math.Clamp(MathF.Atan2(hDiff, ikRig.HipWidth) * 0.16f, -0.09f, 0.09f) * bothPlanted * weight;
        }

        // Subtle uphill/downhill balance pitch (kept gentle so standing poses stay tall and confident rather than slouched).
        var avgWorldNormal = Vector3.Zero;
        if (probes[0].Hit) avgWorldNormal += probes[0].GroundNormal * (0.2f + probes[0].PlantWeight);
        if (probes[1].Hit) avgWorldNormal += probes[1].GroundNormal * (0.2f + probes[1].PlantWeight);
        var slopeModel = NormalizeOr(Vector3.TransformNormal(NormalizeOr(avgWorldNormal, Vector3.UnitY), invWorld), Vector3.UnitY);
        float slopePitch = Math.Clamp(-slopeModel.Z * 0.09f, -0.05f, 0.07f) * anyPlanted * weight;

        if (MathF.Abs(hipRoll) < 1e-4f && MathF.Abs(slopePitch) < 1e-4f && !turning) return Quaternion.Identity;

        var pelvisDelta = Quaternion.Normalize(
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, hipRoll)
            * Quaternion.CreateFromAxisAngle(Vector3.UnitX, slopePitch * 0.35f));

        int spineCount = ikRig.Spine.Length;
        var spineDelta = spineCount > 0
            ? Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -hipRoll / spineCount)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, slopePitch * 0.65f / spineCount))
            : Quaternion.Identity;

        float headPitch = -slopePitch * 0.65f;
        var neckDelta = ikRig.Neck >= 0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, headPitch * 0.45f) : Quaternion.Identity;
        var headDelta = ikRig.Head >= 0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, headPitch * 0.55f) : Quaternion.Identity;

        var turnedHips = Quaternion.Identity;
        if (turning)
        {
            // Without a spine to turn back, the hips would take the chest with them: such a body only leans.
            float lag = spineCount > 0 ? turn.HipLag * turnWeight : 0, lean = turn.Lean * turnWeight;
            turnedHips = Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, lag) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, lean));
            pelvisDelta = Quaternion.Normalize(turnedHips * pelvisDelta);
            if (spineCount > 0)
                spineDelta = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -lag / spineCount) * spineDelta);
            headDelta = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.6f * lean) * headDelta);
        }

        // Propagate pelvis, spine, neck and head deltas in a single topological pass (exact equivalent of sequential RotateSubtree calls, visiting
        // each bone once instead of re-transforming upper-body descendants up to 6 times).
        int boneCount = rig.BoneCount;
        if (boneCount <= 128)
        {
            ApplyBipedBalanceSinglePass(scratch, rig, ikRig, pelvisDelta, spineDelta, neckDelta, headDelta);
            return turnedHips;
        }

        RotateSubtree(scratch, ikRig.Pelvis, ikRig.PelvisDescendants, pelvisDelta);
        for (int i = 0; i < spineCount; i++) RotateSubtree(scratch, ikRig.Spine[i], ikRig.SpineDescendants[i], spineDelta);
        if (ikRig.Neck >= 0) RotateSubtree(scratch, ikRig.Neck, ikRig.NeckDescendants, neckDelta);
        if (ikRig.Head >= 0) RotateSubtree(scratch, ikRig.Head, ikRig.HeadDescendants, headDelta);
        return turnedHips;
    }

    /// <summary>
    /// Single topological forward pass applying pelvis, spine, neck and head balance rotations to <see cref="CharacterIkRig.Pelvis"/> and all its
    /// descendants in one sweep without heap allocation.
    /// </summary>
    static void ApplyBipedBalanceSinglePass(
        PoseScratch scratch, SkeletonRig rig, CharacterIkRig ikRig, Quaternion pelvisDelta, Quaternion spineDelta, Quaternion neckDelta,
        Quaternion headDelta)
    {
        int boneCount = rig.BoneCount;
        Span<byte> tags = stackalloc byte[boneCount];
        for (int i = 0; i < ikRig.Spine.Length; i++) tags[ikRig.Spine[i]] = 1;
        if (ikRig.Neck >= 0) tags[ikRig.Neck] = 2;
        if (ikRig.Head >= 0) tags[ikRig.Head] = 3;

        Span<Quaternion> accum = stackalloc Quaternion[boneCount];
        Span<Vector3> oldPos = stackalloc Vector3[boneCount];
        var pos = scratch.DerivedPosition;
        var rot = scratch.DerivedRotation;
        var parent = rig.Parent;

        int pelvis = ikRig.Pelvis;
        oldPos[pelvis] = pos[pelvis];
        accum[pelvis] = pelvisDelta;
        rot[pelvis] = Quaternion.Normalize(pelvisDelta * rot[pelvis]);

        var desc = ikRig.PelvisDescendants;
        for (int i = 0; i < desc.Length; i++)
        {
            int h = desc[i];
            int p = parent[h];
            var qParent = accum[p];
            oldPos[h] = pos[h];
            pos[h] = pos[p] + Vector3.Transform(oldPos[h] - oldPos[p], qParent);

            var q = tags[h] switch
            {
                1 => Quaternion.Normalize(spineDelta * qParent),
                2 => Quaternion.Normalize(neckDelta * qParent),
                3 => Quaternion.Normalize(headDelta * qParent),
                _ => qParent,
            };
            accum[h] = q;
            rot[h] = Quaternion.Normalize(q * rot[h]);
        }
    }

    #endregion

    #region Quadruped and multi-legged full-body IK

    /// <summary>
    /// Full-body procedural IK for quadrupeds, spiders, crabs and other multi-legged creatures: fits a macro terrain plane across all active feet to
    /// pitch and roll the body naturally, then runs per-leg 2- or 3-bone IK and paw/hoof slope alignment for local terrain bumps.
    /// </summary>
    static void SolveMultiLeg(
        PoseScratch scratch, CharacterIkRig ikRig, in Matrix4x4 world, in Matrix4x4 invWorld, Vector3 rootWorld, float scale, float modelGroundY,
        float weight, float detailWeight, float dt, bool snapNow, BonePose? ragdoll, IkGround ground, bool roomFloor, State state)
    {
        int legCount = ikRig.Legs.Length;
        Span<LegProbe> probes = stackalloc LegProbe[legCount];
        ProbeLegs(scratch, ikRig, world, rootWorld, scale, modelGroundY, dt, snapNow, needNormal: true, ragdoll, ground, roomFloor, state, probes);

        Span<Vector3> footGroundPts = stackalloc Vector3[legCount];
        Span<float> animReaches = stackalloc float[legCount];
        int hitCount = 0;
        var avgNormal = Vector3.Zero;
        var avgProbeXZ = Vector2.Zero;
        var avgFootModelXZ = Vector2.Zero;
        float avgGroundShift = 0;
        float avgLegLen = 0;

        for (int k = 0; k < legCount; k++)
        {
            var leg = ikRig.Legs[k];
            animReaches[k] = Vector3.Distance(scratch.DerivedPosition[leg.Chain[0]], scratch.DerivedPosition[leg.Foot]);
            ref readonly var p = ref probes[k];
            if (!p.Active || !p.Hit) continue;
            footGroundPts[hitCount++] = new Vector3(p.ProbeWorld.X, p.GroundY, p.ProbeWorld.Z);
            avgNormal += p.GroundNormal;
            avgProbeXZ += new Vector2(p.ProbeWorld.X, p.ProbeWorld.Z);
            var fm = scratch.DerivedPosition[leg.Foot];
            avgFootModelXZ += new Vector2(fm.X, fm.Z);
            avgGroundShift += p.GroundShift;
            avgLegLen += p.LegLength;
        }
        if (hitCount < 2) return;

        avgProbeXZ /= hitCount;
        avgFootModelXZ /= hitCount;
        avgGroundShift /= hitCount;
        avgLegLen /= hitCount;

        // 1. Best-fit macro slope plane across all active paws/hooves/claws.
        var planeNormal = hitCount >= 3 ? FitGroundPlane(footGroundPts[..hitCount], avgNormal) : NormalizeOr(avgNormal, Vector3.UnitY);
        planeNormal = ClampNormal(planeNormal, MaxBodyTilt);
        state.BodyNormal = snapNow
            ? planeNormal
            : NormalizeOr(Vector3.Lerp(state.BodyNormal, planeNormal, ExpBlend(dt, BodyTiltRate)), Vector3.UnitY);

        // 2. Apply stability-scaled body tilt around the support centroid: low wide crawlers hug the slope (~1), tall long-legged giants
        //    (Beak Things, Leviathans, Cleanser Units) tilt gently (~0.18..0.42) so their bodies stay heavy and upright while their legs absorb slope.
        var upModel = NormalizeOr(Vector3.TransformNormal(Vector3.UnitY, invWorld), Vector3.UnitY);
        var bodyNormalModel = NormalizeOr(Vector3.TransformNormal(state.BodyNormal, invWorld), upModel);
        var bodyTilt = Nlerp(Quaternion.Identity, FromTo(upModel, bodyNormalModel), weight * ikRig.BodyTiltShare);

        var pivotModel = new Vector3(avgFootModelXZ.X, modelGroundY, avgFootModelXZ.Y);
        if (!bodyTilt.IsIdentity)
        {
            RotateWholeSkeleton(scratch, pivotModel, bodyTilt);

            // Counter-tilt neck and head bones (above the shoulders) gently back toward vertical so tall necks stay upright against gravity.
            int neckCount = ikRig.NeckChain.Length;
            if (neckCount > 0 && detailWeight > 1e-3f)
            {
                var neckCounter = Nlerp(Quaternion.Identity, Quaternion.Inverse(bodyTilt), 0.75f * detailWeight / neckCount);
                for (int i = 0; i < neckCount; i++)
                    RotateSubtree(scratch, ikRig.NeckChain[i], ikRig.NeckChainDescendants[i], neckCounter);
            }
        }

        // 3. Vertical body placement: match the ground height at the support centroid, then drop only as much as needed so downhill legs on tall
        //    creatures (where bodyTilt is damped) reach comfortably without floating.
        bool pinHorizontal = ikRig.BodyTiltShare < 0.70f;
        float baseDeltaY = avgGroundShift / scale;
        float maxReachDrop = 0;
        for (int k = 0; k < legCount; k++)
        {
            ref readonly var p = ref probes[k];
            if (!p.Active || !p.Hit || p.PlantWeight <= 1e-3f) continue;

            var leg = ikRig.Legs[k];
            var hip = scratch.DerivedPosition[leg.Chain[0]] + new Vector3(0, baseDeltaY, 0);
            var curFootWorld = Vector3.Transform(scratch.DerivedPosition[leg.Foot] + new Vector3(0, baseDeltaY, 0), world);
            var anchorWorld = pinHorizontal ? p.AnimFootWorld : curFootWorld;
            float targetY = curFootWorld.Y + StrideBlend(p.GroundTargetY - curFootWorld.Y, p);
            var targetModel = Vector3.Transform(new Vector3(anchorWorld.X, targetY, anchorWorld.Z), invWorld);

            float dx = targetModel.X - hip.X;
            float dz = targetModel.Z - hip.Z;
            float comfortReach = MathF.Max(animReaches[k], 0.96f * p.LegLength);
            float maxVert = MathF.Sqrt(MathF.Max(comfortReach * comfortReach - (dx * dx + dz * dz), 0));
            float neededVert = hip.Y - targetModel.Y;
            float drop = MathF.Max(neededVert - maxVert, 0) * p.PlantWeight;
            if (drop > maxReachDrop) maxReachDrop = drop;
        }

        float targetBodyY = Math.Clamp(baseDeltaY - maxReachDrop, -0.38f * avgLegLen, 0.35f * avgLegLen) * weight;
        state.PelvisOffsetY = snapNow ? targetBodyY : state.PelvisOffsetY + (targetBodyY - state.PelvisOffsetY) * ExpBlend(dt, BodyHeightRate);
        if (MathF.Abs(state.PelvisOffsetY) > 1e-4f) TranslateWholeSkeleton(scratch, new Vector3(0, state.PelvisOffsetY, 0));

        // 4. Per-leg IK on top of the tilted body to absorb local terrain bumps, stairs and rocks.
        // Pass the actual post-bodyTilt up vector so feet take the exact remaining slope delta (no double- or under-rotation).
        var bodyUpModel = detailWeight > 1e-3f ? NormalizeOr(Vector3.Transform(upModel, bodyTilt), upModel) : upModel;
        for (int k = 0; k < legCount; k++)
        {
            ref readonly var p = ref probes[k];
            if (!p.Active || !p.Hit) continue;
            var tiltedFootRot = scratch.DerivedRotation[ikRig.Legs[k].Foot];
            SolveOneLeg(scratch, ikRig.Legs[k], p, tiltedFootRot, world, invWorld, scale, bodyUpModel, upModel, pinHorizontal, weight, detailWeight);
        }
    }

    #endregion

    #region Foot probing and per-leg solving

    /// <summary>
    /// Probes the ground under every active (non-amputated) leg, computes height-above-ground animation weights and applies zero-lag upward /
    /// fast-release downward step tracking.
    /// </summary>
    static void ProbeLegs(
        PoseScratch scratch, CharacterIkRig ikRig, in Matrix4x4 world, Vector3 rootWorld, float scale, float modelGroundY, float dt, bool snapNow,
        bool needNormal, BonePose? ragdoll, IkGround ground, bool roomFloor, State state, Span<LegProbe> probes)
    {
        for (int k = 0; k < ikRig.Legs.Length; k++)
        {
            var leg = ikRig.Legs[k];
            ref var probe = ref probes[k];
            probe = default;

            // Skip amputated/collapsed limbs and any leg driven by a partial-limb ragdoll.
            if (IsLegRagdolled(leg, ragdoll) || !MeasureActiveLeg(scratch, leg, out float legLen))
            {
                state.LegValid[k] = false;
                continue;
            }

            probe.Active = true;
            probe.LegLength = legLen;

            var footModel = scratch.DerivedPosition[leg.Foot];
            var footWorld = Vector3.Transform(footModel, world);
            probe.AnimFootWorld = footWorld;

            // Sample slightly toward the toe (ball/arch of the foot) when a toe exists for natural stair/bump contact.
            var probeWorld = footWorld;
            if (leg.Toe >= 0 && scratch.DerivedScale[leg.Toe].LengthSquared() > 1e-3f)
                probeWorld = Vector3.Lerp(footWorld, Vector3.Transform(scratch.DerivedPosition[leg.Toe], world), 0.35f);
            probe.ProbeWorld = probeWorld;

            float bindFootY = state.ShapedFootY[k];
            bool hasSole = state.HasSole[k];
            float soleBelowFoot = hasSole ? state.SoleBelowFoot[k] : MathF.Max(bindFootY - modelGroundY, 0);
            float bindSoleY = bindFootY - soleBelowFoot;
            float bindSoleWorldY = rootWorld.Y + (bindSoleY - modelGroundY) * scale;
            float animLift = footModel.Y - bindFootY;

            // Height-above-ground weights: planted feet support the pelvis smoothly, upward strides clear uphill slopes, downward shifts release
            // gently from lift-off so airborne running legs are not pulled straight in mid-air.
            probe.PlantWeight = 1f - SmoothStep(0.08f * legLen, 0.36f * legLen, animLift);
            float upStrideWeight = 1f - SmoothStep(0.25f * legLen, 0.50f * legLen, animLift);
            float downStrideWeight = 1f - SmoothStep(0.02f * legLen, 0.32f * legLen, animLift);

            float maxUp = MathF.Max(0.85f * legLen * scale, 3.5f);
            float maxDown = MathF.Max(0.95f * legLen * scale, 4.0f);
            bool found = ground.Sample(
                probeWorld.X, probeWorld.Z, rootWorld.Y, maxUp, maxDown, needNormal, roomFloor, out float groundY, out var groundNormal);
            if (!EaseGround(state, k, found, snapNow, dt)) continue;

            if (!found)
            {
                groundY = bindSoleWorldY + state.LegDeltaY[k];
                groundNormal = state.LegNormals[k];
            }

            groundNormal = needNormal ? ClampNormal(groundNormal, MaxFootTilt) : Vector3.UnitY;
            float rawDelta = Math.Clamp(groundY - bindSoleWorldY, -0.65f * legLen * scale, 0.55f * legLen * scale);

            // Zero-lag upward tracking (never clip into uphill slopes/stairs) + fast downward release on step-offs.
            if (snapNow || !state.LegValid[k])
            {
                state.LegDeltaY[k] = rawDelta;
                state.LegNormals[k] = groundNormal;
                state.LegValid[k] = true;
            }
            else if (dt > 0)
            {
                state.LegDeltaY[k] = rawDelta >= state.LegDeltaY[k]
                    ? rawDelta
                    : state.LegDeltaY[k] + (rawDelta - state.LegDeltaY[k]) * ExpBlend(dt, FootDownRate);
                state.LegNormals[k] = needNormal
                    ? NormalizeOr(Vector3.Lerp(state.LegNormals[k], groundNormal, ExpBlend(dt, FootNormalRate)), Vector3.UnitY)
                    : Vector3.UnitY;
            }

            float smoothGroundY = bindSoleWorldY + state.LegDeltaY[k];
            var smoothNormal = state.LegNormals[k];

            // Full ground-adapted foot height (actual rendered sole meeting smoothGroundY plus geometric sole-tilt lift while near ground);
            // SolveOneLeg blends smoothly between the post-body-transform foot and this target by StrideWeight so airborne limbs never fight body tilt.
            float effAnkle = hasSole ? soleBelowFoot : MathF.Min(soleBelowFoot, MathF.Max(footModel.Y - modelGroundY, 0));
            float invCos = 1f / MathF.Max(smoothNormal.Y, 0.72f);
            float soleClearance = effAnkle * scale * invCos;
            float tiltLift = effAnkle * scale * (invCos - 1f);
            float groundShift = state.LegDeltaY[k];
            float tiltContact = 1f - SmoothStep(FootAlignStart * legLen, FootAlignEnd * legLen, animLift);
            float groundTargetY = footWorld.Y + groundShift + tiltLift * tiltContact;
            float floorGuard = 1f - SmoothStep(0.35f * legLen, 0.55f * legLen, animLift);

            probe.Hit = true;
            probe.Share = state.LegShare[k];
            probe.UpStrideWeight = upStrideWeight;
            probe.DownStrideWeight = downStrideWeight;
            probe.FloorGuard = floorGuard;
            probe.GroundY = smoothGroundY;
            probe.GroundNormal = smoothNormal;
            probe.SoleClearance = soleClearance;
            probe.GroundShift = groundShift;
            probe.StandGapWorld = ikRig.IsBiped && hasSole
                ? Math.Clamp(animLift, 0f, 0.04f * legLen) * (1f - SmoothStep(0.03f * legLen, 0.07f * legLen, animLift)) * scale
                : 0f;
            probe.GroundTargetY = groundTargetY;
            probe.TargetFootWorldY = footWorld.Y + StrideBlend(groundTargetY - footWorld.Y, probe);
        }
    }

    /// <summary>
    /// Moves leg <paramref name="k"/>'s share of its ground toward all of it while the ground is <paramref name="found"/> and toward none while it is
    /// not, the last ground kept meanwhile; false when the leg has no ground to follow.
    /// </summary>
    static bool EaseGround(State state, int k, bool found, bool snapNow, float dt)
    {
        ref float share = ref state.LegShare[k];
        if (snapNow)
            share = found ? 1f : 0f;
        else
        {
            if (!state.LegValid[k]) share = 0f;
            share = Math.Clamp(share + (found ? dt : -dt) * GroundEaseRate, 0f, 1f);
        }

        if (found || share > 0f) return true;

        state.LegValid[k] = false;
        return false;
    }

    /// <summary>
    /// Scales a vertical foot-target delta by the upward or downward stride weight according to its sign (continuous across zero).
    /// </summary>
    static float StrideBlend(float deltaY, in LegProbe probe) => deltaY * (deltaY >= 0 ? probe.UpStrideWeight : probe.DownStrideWeight);

    /// <summary>
    /// Verifies that a leg is not amputated/collapsed and returns its live posed total segment length in model space.
    /// </summary>
    static bool MeasureActiveLeg(PoseScratch scratch, IkLeg leg, out float totalLen)
    {
        totalLen = 0;
        if (scratch.DerivedScale[leg.Foot].LengthSquared() < 1e-3f) return false;

        for (int i = 0; i + 1 < leg.Chain.Length; i++)
        {
            float seg = Vector3.Distance(scratch.DerivedPosition[leg.Chain[i]], scratch.DerivedPosition[leg.Chain[i + 1]]);
            if (seg < 0.35f) return false;
            totalLen += seg;
        }
        return totalLen > 1f;
    }

    /// <summary>
    /// Solves one leg's chain (2 bones analytically, 3 by folding the animated pose) and aligns its foot/ankle orientation to the terrain slope while its sole is near
    /// the ground.
    /// </summary>
    static void SolveOneLeg(
        PoseScratch scratch, IkLeg leg, in LegProbe probe, Quaternion baseFootRot, in Matrix4x4 world, in Matrix4x4 invWorld, float scale,
        Vector3 refUpModel, Vector3 worldUpModel, bool pinHorizontal, float weight, float detailWeight)
    {
        weight *= probe.Share;
        var curFootModel = scratch.DerivedPosition[leg.Foot];
        var curFootWorld = Vector3.Transform(curFootModel, world);
        var anchorWorld = pinHorizontal ? probe.AnimFootWorld : curFootWorld;
        float targetY = curFootWorld.Y + StrideBlend(probe.GroundTargetY - curFootWorld.Y, probe);

        // Smooth terrain penetration guard: a low swinging foot never clips through an uphill slope or stair riser, fading out smoothly for high
        // kicks/rearing animations and respecting FootSlack on gentle floors.
        float plantedFloor = MathF.Min(probe.GroundY + probe.SoleClearance, probe.GroundTargetY);
        if (probe.FloorGuard > 1e-3f && targetY < plantedFloor) targetY += (plantedFloor - targetY) * probe.FloorGuard;

        var targetWorld = new Vector3(anchorWorld.X, targetY, anchorWorld.Z);
        var targetModel = Vector3.Transform(targetWorld, invWorld);
        var blendedTarget = Vector3.Lerp(curFootModel, targetModel, weight);

        if (Vector3.DistanceSquared(curFootModel, blendedTarget) > 1e-6f)
        {
            if (leg.Chain.Length == 3) SolveTwoBone(scratch, leg, blendedTarget);
            else SolveMultiBone(scratch, leg, blendedTarget);
        }

        // Align foot orientation to terrain slope only while the solved sole is actually touching (or just leaving/meeting) the ground, so feet
        // swinging in mid-air or dangling over a downhill side slope keep their natural animated orientation.
        var solvedFootWorld = Vector3.Transform(scratch.DerivedPosition[leg.Foot], world);
        float groundGap = (solvedFootWorld.Y - probe.SoleClearance) - probe.GroundY;
        float legWorldLen = MathF.Max(probe.LegLength * scale, 1e-3f);
        float contactWeight = 1f - SmoothStep(FootAlignStart * legWorldLen, FootAlignEnd * legWorldLen, groundGap);
        float rotWeight = contactWeight * probe.PlantWeight * weight * detailWeight;
        if (rotWeight <= 1e-3f) return;

        var normalModel = NormalizeOr(Vector3.TransformNormal(probe.GroundNormal, invWorld), worldUpModel);
        var slopeRot = FromTo(refUpModel, normalModel);
        var desiredFootRot = Quaternion.Normalize(slopeRot * baseFootRot);
        var currentFootRot = scratch.DerivedRotation[leg.Foot];
        var finalFootRot = Nlerp(currentFootRot, desiredFootRot, rotWeight);
        var footDelta = Quaternion.Normalize(finalFootRot * Quaternion.Inverse(currentFootRot));
        RotateSubtree(scratch, leg.Foot, leg.Descendants[^1], footDelta);
    }

    #endregion

    #region IK solvers and math

    /// <summary>
    /// Twist-free 2-bone analytic IK with a smooth C1 soft-extension knee cushion (prevents knee popping/hyperextension) and animation-faithful
    /// bend-plane preservation (with smooth bind-pose fallback when the animated leg is nearly straight).
    /// </summary>
    static void SolveTwoBone(PoseScratch scratch, IkLeg leg, Vector3 target)
    {
        int upper = leg.Chain[0], mid = leg.Chain[1], foot = leg.Chain[2];
        var a = scratch.DerivedPosition[upper];
        var b = scratch.DerivedPosition[mid];
        var c = scratch.DerivedPosition[foot];

        var v1 = b - a;
        var v2 = c - b;
        float len1 = v1.Length();
        float len2 = v2.Length();
        if (len1 < 1e-3f || len2 < 1e-3f) return;

        var toTarget = target - a;
        float rawDist = toTarget.Length();
        if (rawDist < 1e-4f) return;

        float dist = SoftClampReach(rawDist, len1 + len2, 0.986f, 0.998f, Vector3.Distance(a, c));
        dist = MathF.Max(dist, MathF.Abs(len1 - len2) + 0.02f * (len1 + len2));
        var uAT = toTarget / rawDist;

        // Bend direction: follow the animated knee plane when bent, smoothly blending to the anatomical local pole hint when nearly straight.
        var bendDir = ResolveBendDirection(a, b, c, uAT, scratch.DerivedRotation[upper], leg.LocalPoleHint);

        // Law of cosines for the hip angle between A->T and A->B_new.
        float cosAlpha = Math.Clamp((len1 * len1 + dist * dist - len2 * len2) / (2f * len1 * dist), -1f, 1f);
        float sinAlpha = MathF.Sqrt(MathF.Max(1f - cosAlpha * cosAlpha, 0));

        var bNew = a + (uAT * cosAlpha + bendDir * sinAlpha) * len1;
        var cNew = a + uAT * dist;

        // Apply minimal-twist swing delta to upper bone (moves mid to bNew), then pure hinge delta to mid bone (moves foot to cNew).
        var qUpper = FromTo(v1 / len1, (bNew - a) / len1);
        RotateSubtree(scratch, upper, leg.Descendants[0], qUpper);

        var v2After = scratch.DerivedPosition[foot] - scratch.DerivedPosition[mid];
        float len2After = v2After.Length();
        if (len2After < 1e-4f) return;

        var qMid = FromTo(v2After / len2After, NormalizeOr(cNew - scratch.DerivedPosition[mid], v2After / len2After));
        RotateSubtree(scratch, mid, leg.Descendants[1], qMid);
    }

    /// <summary>
    /// The widest angle the fold may open between two segments of a leg, radians: short of folding one back onto the other.
    /// </summary>
    const float MaxFold = 2.88f;

    /// <summary>
    /// Solves a leg of 3 segments (animals, machines, spiders) by folding or unfolding the animated pose as a whole: every segment's angle from the
    /// hip-to-foot line is scaled by one factor, the one that gives the leg the asked length, then the leg swings onto the target. The length falls
    /// steadily as the factor grows, so there is one answer and it moves with the target. An iterative solve (FABRIK) has several and hopped between
    /// them: a Beak Thing's knee turned over in one frame on a slope.
    /// </summary>
    static void SolveMultiBone(PoseScratch scratch, IkLeg leg, Vector3 target)
    {
        int segments = leg.Chain.Length - 1;
        Span<Vector3> dirs = stackalloc Vector3[segments];
        Span<float> lens = stackalloc float[segments];
        if (!ReadSegments(scratch, leg, dirs, lens, out float totalLen)) return;

        var origin = scratch.DerivedPosition[leg.Chain[0]];
        var toFoot = scratch.DerivedPosition[leg.Foot] - origin;
        var toTarget = target - origin;
        float curDist = toFoot.Length(), rawDist = toTarget.Length();
        if (rawDist < 1e-4f || curDist < 1e-4f) return;

        float dist = MathF.Max(SoftClampReach(rawDist, totalLen, 0.975f, 0.996f, curDist), 0.08f * totalLen);
        var along = toFoot / curDist;

        Span<Vector3> turns = stackalloc Vector3[segments];
        for (int i = 0; i < segments; i++) turns[i] = TurnFrom(along, dirs[i]);
        SeedStraightLeg(turns, leg, scratch.DerivedRotation[leg.Chain[0]], along, curDist, dist, totalLen);

        FoldToLength(turns, lens, along, dist, dirs);
        SwingOnto(dirs, lens, toTarget / rawDist);

        for (int i = 0; i < segments; i++)
        {
            int bone = leg.Chain[i];
            var current = scratch.DerivedPosition[leg.Chain[i + 1]] - scratch.DerivedPosition[bone];
            RotateSubtree(scratch, bone, leg.Descendants[i], FromTo(Vector3.Normalize(current), dirs[i]));
        }
    }

    /// <summary>
    /// The unit directions and lengths of a leg's segments as posed; false when one has no length.
    /// </summary>
    static bool ReadSegments(PoseScratch scratch, IkLeg leg, Span<Vector3> dirs, Span<float> lens, out float totalLen)
    {
        totalLen = 0;
        for (int i = 0; i < dirs.Length; i++)
        {
            var segment = scratch.DerivedPosition[leg.Chain[i + 1]] - scratch.DerivedPosition[leg.Chain[i]];
            lens[i] = segment.Length();
            if (lens[i] < 1e-4f) return false;

            dirs[i] = segment / lens[i];
            totalLen += lens[i];
        }
        return true;
    }

    /// <summary>
    /// The turn from unit vector <paramref name="axis"/> to unit vector <paramref name="dir"/>: perpendicular to the axis, on the side it leans to, as
    /// long as the angle.
    /// </summary>
    static Vector3 TurnFrom(Vector3 axis, Vector3 dir)
    {
        float cos = Vector3.Dot(axis, dir);
        var side = dir - axis * cos;
        float sin = side.Length();
        return sin < 1e-6f ? Vector3.Zero : side * (MathF.Atan2(sin, cos) / sin);
    }

    /// <summary>
    /// The unit vector a <paramref name="turn"/> (<see cref="TurnFrom"/>) away from <paramref name="axis"/>.
    /// </summary>
    static Vector3 Turned(Vector3 axis, Vector3 turn)
    {
        float angle = turn.Length();
        return angle < 1e-6f ? axis : axis * MathF.Cos(angle) + turn * (MathF.Sin(angle) / angle);
    }

    /// <summary>
    /// Gives a straight, columnar leg (Leviathans, Cleanser Units) a bend to fold by when it has to shorten, along the bind pose's joints: more the
    /// straighter it is and the more it shortens. A bent leg keeps its own.
    /// </summary>
    static void SeedStraightLeg(Span<Vector3> turns, IkLeg leg, Quaternion upperRot, Vector3 along, float curDist, float dist, float totalLen)
    {
        float straight = SmoothStep(0.95f, 0.995f, curDist / totalLen);
        float compress = MathF.Max(curDist - dist, 0f) / totalLen;
        float seed = straight * MathF.Min(0.03f, 0.10f * MathF.Sqrt(compress));
        if (seed <= 1e-5f) return;

        var first = ProjectPerp(Vector3.Transform(leg.LocalPoleHint, upperRot), along);
        var second = ProjectPerp(Vector3.Transform(leg.LocalPoleHint2, upperRot), along);
        float perSegment = seed * turns.Length;
        turns[0] += first * perSegment;
        turns[1] += (second - first) * perSegment;
        turns[2] -= second * perSegment;
    }

    /// <summary>
    /// Scales the segments' <paramref name="turns"/> from <paramref name="along"/> by the one factor that makes the leg <paramref name="dist"/> long
    /// (as near as <see cref="MaxFold"/> allows) and writes their directions into <paramref name="dirs"/>.
    /// </summary>
    static void FoldToLength(ReadOnlySpan<Vector3> turns, ReadOnlySpan<float> lens, Vector3 along, float dist, Span<Vector3> dirs)
    {
        float widest = 1e-4f;
        for (int i = 0; i < turns.Length; i++)
        {
            for (int j = 0; j < i; j++) widest = MathF.Max(widest, Vector3.Distance(turns[i], turns[j]));
        }

        float low = 0, high = MathF.Max(MaxFold / widest, 1f);
        for (int step = 0; step < 24; step++)
        {
            float middle = 0.5f * (low + high);
            var end = Vector3.Zero;
            for (int i = 0; i < turns.Length; i++) end += Turned(along, turns[i] * middle) * lens[i];

            if (end.LengthSquared() > dist * dist)
                low = middle;
            else
                high = middle;
        }

        for (int i = 0; i < turns.Length; i++) dirs[i] = Turned(along, turns[i] * low);
    }

    /// <summary>
    /// Turns the leg made of <paramref name="dirs"/> as a whole, the shortest way, so its foot lies along <paramref name="toTarget"/>.
    /// </summary>
    static void SwingOnto(Span<Vector3> dirs, ReadOnlySpan<float> lens, Vector3 toTarget)
    {
        var end = Vector3.Zero;
        for (int i = 0; i < dirs.Length; i++) end += dirs[i] * lens[i];

        var swing = FromTo(NormalizeOr(end, toTarget), toTarget);
        for (int i = 0; i < dirs.Length; i++) dirs[i] = Vector3.Normalize(Vector3.Transform(dirs[i], swing));
    }

    /// <summary>
    /// Unit vector perpendicular to unit vector <paramref name="axis"/> in the direction of <paramref name="v"/> (falling back to any orthogonal
    /// direction if collinear).
    /// </summary>
    static Vector3 ProjectPerp(Vector3 v, Vector3 axis)
    {
        var perp = v - axis * Vector3.Dot(v, axis);
        return perp.LengthSquared() > 1e-6f ? Vector3.Normalize(perp) : OrthogonalTo(axis);
    }

    /// <summary>
    /// Smooth C1 reach clamp for a leg of length <paramref name="length"/>: exact up to <paramref name="softStart"/> of it and up to the animation's
    /// own extension <paramref name="animated"/> (never bending a leg the animation holds straighter), then nearing <paramref name="max"/> of it so
    /// knees never pop or hyperextend.
    /// </summary>
    static float SoftClampReach(float dist, float length, float softStart, float max, float animated)
    {
        float start = MathF.Max(softStart * length, animated);
        if (dist <= start) return dist;

        float room = max * length - start;
        return room <= 1e-5f ? start : start + room * (1f - MathF.Exp(-(dist - start) / room));
    }

    /// <summary>
    /// Unit vector perpendicular to <paramref name="uAT"/> pointing toward the knee/joint bend side: follows the live animated bend when clear,
    /// blending smoothly to the anatomical local pole hint when the animated leg is nearly straight.
    /// </summary>
    static Vector3 ResolveBendDirection(Vector3 a, Vector3 b, Vector3 c, Vector3 uAT, Quaternion upperRot, Vector3 localPoleHint)
    {
        var fallback = Vector3.Transform(localPoleHint, upperRot);
        fallback -= uAT * Vector3.Dot(fallback, uAT);
        fallback = fallback.LengthSquared() > 1e-6f ? Vector3.Normalize(fallback) : OrthogonalTo(uAT);

        var ac = c - a;
        float acLenSq = ac.LengthSquared();
        if (acLenSq < 1e-6f) return fallback;

        var rawBend = b - (a + ac * (Vector3.Dot(b - a, ac) / acLenSq));
        float bendRatio = rawBend.Length() / MathF.Sqrt(acLenSq);
        float animBlend = SmoothStep(0.02f, 0.12f, bendRatio);
        if (animBlend <= 1e-4f) return fallback;

        var animBend = rawBend - uAT * Vector3.Dot(rawBend, uAT);
        if (animBend.LengthSquared() < 1e-6f) return fallback;

        animBend = Vector3.Normalize(animBend);
        var mixed = Vector3.Lerp(fallback, animBend, animBlend);
        mixed -= uAT * Vector3.Dot(mixed, uAT);
        return mixed.LengthSquared() > 1e-6f ? Vector3.Normalize(mixed) : fallback;
    }

    /// <summary>
    /// Rotates <paramref name="bone"/> and all its precomputed <paramref name="descendants"/> by <paramref name="delta"/> around
    /// <paramref name="bone"/>'s current derived position (exact even with Kenshi's non-inherited bone scales).
    /// </summary>
    static void RotateSubtree(PoseScratch scratch, int bone, int[] descendants, Quaternion delta)
    {
        if (delta.IsIdentity) return;

        var pivot = scratch.DerivedPosition[bone];
        scratch.DerivedRotation[bone] = Quaternion.Normalize(delta * scratch.DerivedRotation[bone]);
        for (int i = 0; i < descendants.Length; i++)
        {
            int d = descendants[i];
            scratch.DerivedPosition[d] = pivot + Vector3.Transform(scratch.DerivedPosition[d] - pivot, delta);
            scratch.DerivedRotation[d] = Quaternion.Normalize(delta * scratch.DerivedRotation[d]);
        }
    }

    /// <summary>
    /// Translates every bone in <paramref name="scratch"/> by <paramref name="offset"/> in model space.
    /// </summary>
    static void TranslateWholeSkeleton(PoseScratch scratch, Vector3 offset)
    {
        var pos = scratch.DerivedPosition;
        for (int h = 0; h < pos.Length; h++) pos[h] += offset;
    }

    /// <summary>
    /// Rotates every bone in <paramref name="scratch"/> around <paramref name="pivot"/> by <paramref name="delta"/> in model space.
    /// </summary>
    static void RotateWholeSkeleton(PoseScratch scratch, Vector3 pivot, Quaternion delta)
    {
        var pos = scratch.DerivedPosition;
        var rot = scratch.DerivedRotation;
        for (int h = 0; h < pos.Length; h++)
        {
            pos[h] = pivot + Vector3.Transform(pos[h] - pivot, delta);
            rot[h] = Quaternion.Normalize(delta * rot[h]);
        }
    }

    /// <summary>
    /// Fits a height plane <c>y = a*x + b*z + c</c> through 3+ world ground points by 2x2 least squares and returns its upward unit normal (falling
    /// back to <paramref name="fallbackNormal"/> if points are collinear).
    /// </summary>
    static Vector3 FitGroundPlane(ReadOnlySpan<Vector3> pts, Vector3 fallbackNormal) =>
        FitGroundPlaneAt(pts, fallbackNormal, 0, 0, out _);

    /// <summary>
    /// Fits a height plane <c>y = a*x + b*z + c</c> through 3+ world ground points by 2x2 least squares, returning its upward unit normal and the
    /// plane's height at (<paramref name="atX"/>, <paramref name="atZ"/>).
    /// </summary>
    static Vector3 FitGroundPlaneAt(ReadOnlySpan<Vector3> pts, Vector3 fallbackNormal, float atX, float atZ, out float heightAt)
    {
        var mean = Vector3.Zero;
        for (int i = 0; i < pts.Length; i++) mean += pts[i];
        mean /= pts.Length;
        heightAt = mean.Y;

        float sXX = 0, sXZ = 0, sZZ = 0, sXY = 0, sZY = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            float dx = pts[i].X - mean.X, dy = pts[i].Y - mean.Y, dz = pts[i].Z - mean.Z;
            sXX += dx * dx;
            sXZ += dx * dz;
            sZZ += dz * dz;
            sXY += dx * dy;
            sZY += dz * dy;
        }

        float det = sXX * sZZ - sXZ * sXZ;
        if (det < 1e-2f) return NormalizeOr(fallbackNormal, Vector3.UnitY);

        float a = (sZZ * sXY - sXZ * sZY) / det;
        float b = (sXX * sZY - sXZ * sXY) / det;
        heightAt = mean.Y + a * (atX - mean.X) + b * (atZ - mean.Z);
        return NormalizeOr(new Vector3(-a, 1f, -b), Vector3.UnitY);
    }

    /// <summary>
    /// Clamps an upward unit normal so its angle from <see cref="Vector3.UnitY"/> never exceeds <paramref name="maxAngle"/> radians.
    /// </summary>
    static Vector3 ClampNormal(Vector3 normal, float maxAngle)
    {
        if (normal.Y < 0) normal = -normal;
        float minCos = MathF.Cos(maxAngle);
        if (normal.Y >= minCos) return normal;

        var horiz = new Vector3(normal.X, 0, normal.Z);
        float hLenSq = horiz.LengthSquared();
        if (hLenSq < 1e-8f) return Vector3.UnitY;

        return horiz * (MathF.Sin(maxAngle) / MathF.Sqrt(hLenSq)) + new Vector3(0, minCos, 0);
    }

    /// <summary>
    /// Shortest-arc quaternion rotating unit vector <paramref name="from"/> onto unit vector <paramref name="to"/>.
    /// </summary>
    static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float d = Vector3.Dot(from, to);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f) return Quaternion.CreateFromAxisAngle(OrthogonalTo(from), MathF.PI);

        var axis = Vector3.Cross(from, to);
        if (axis.LengthSquared() < 1e-12f) return Quaternion.Identity;
        return Quaternion.Normalize(new Quaternion(axis, 1f + d));
    }

    /// <summary>
    /// Normalised linear interpolation on the shorter arc.
    /// </summary>
    static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
    {
        if (Quaternion.Dot(a, b) < 0) b = -b;
        return Quaternion.Normalize(new Quaternion(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t));
    }

    /// <summary>
    /// Any unit vector orthogonal to unit vector <paramref name="v"/>.
    /// </summary>
    static Vector3 OrthogonalTo(Vector3 v) =>
        Vector3.Normalize(Vector3.Cross(v, MathF.Abs(v.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY));

    /// <summary>
    /// Normalises <paramref name="v"/> when non-zero, else returns <paramref name="fallback"/>.
    /// </summary>
    static Vector3 NormalizeOr(Vector3 v, Vector3 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-10f ? v / MathF.Sqrt(lenSq) : fallback;
    }

    /// <summary>
    /// Frame-rate-independent exponential smoothing factor <c>1 - exp(-dt * rate)</c>.
    /// </summary>
    static float ExpBlend(float dt, float rate) => 1f - MathF.Exp(-MathF.Max(dt, 0) * rate);

    /// <summary>
    /// Hermite smoothstep 0..1 over [<paramref name="edge0"/>, <paramref name="edge1"/>].
    /// </summary>
    static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-5f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    #endregion
}
