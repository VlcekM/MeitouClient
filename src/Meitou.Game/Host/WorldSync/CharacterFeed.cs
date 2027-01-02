using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Game.Editor;
using Meitou.Game.Host.Photo;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The character draw list from the last two simulation snapshots, portrait requests, interpolated character places and debug markers for characters
/// whose look failed to build.
/// </summary>
sealed class CharacterFeed(GameHost host)
{
    /// <summary>Cap only the render instance. Bulk uses the largest contributor, so a shared cap also bounds the maximum.</summary>
    BodyBuild? DrawnBuild(CharacterSnapshot c)
    {
        if (host.Config.VisualLimit(c.IsPlayer) is not { } cap || c.Build is not { } build
            || c.Appearance is not { Animal: null } look) return c.Build;

        float bulk = CharacterShape.MuscleFromStats(cap, cap, cap);
        var inputs = c.DefinitionInputs;
        if (inputs is null && c.StoredSkills is { Count: >= StatsInfo.Count } skills)
            inputs = (skills[(int)StatsEnumerated.Swimming], skills[(int)StatsEnumerated.Athletics],
                Math.Max(skills[(int)StatsEnumerated.Dexterity], skills[(int)StatsEnumerated.MartialArts]),
                skills[(int)StatsEnumerated.Cooking] + skills[(int)StatsEnumerated.Science]);

        // Public remote snapshots only carry the finished build. Bound it by the strongest possible capped definition.
        var (swim, run, dex, penalty) = inputs ?? (cap, cap, cap, 0f);
        float definition = CharacterShape.MuscleDefinitionFromStats(look.Female,
            Math.Min(swim, cap), Math.Min(run, cap), Math.Min(dex, cap), Math.Min(dex, cap), penalty, 0);
        return build with
        {
            Muscle = Math.Min(build.Muscle, bulk),
            ShapeMuscle = Math.Min(build.ShapeMuscle, bulk),
            Definition = Math.Min(build.Definition, definition),
        };
    }

    #region Snapshot index and positions

    /// <summary>
    /// The previous snapshot's characters by id (<see cref="IndexPrevious"/>).
    /// </summary>
    internal readonly SnapshotIndex PreviousById = new();

    /// <summary>
    /// Indexes the previous snapshot's characters by id (<see cref="PreviousById"/>), once per snapshot.
    /// </summary>
    internal void IndexPrevious() => PreviousById.Index(host.Session.PreviousSnapshot);

    /// <summary>
    /// Drops all per-world snapshot index, floating buoyancy and carrier motion state when a new world replaces the current one.
    /// </summary>
    internal void ResetWorld()
    {
        PreviousById.Clear();
        host.Session.ClearCharacterIndex();
        Array.Clear(_bobs);
        Motions.Clear();
    }

    /// <summary>
    /// The game seconds between the previous snapshot and the current one, which a looping clip's time is carried across
    /// (<see cref="CharacterPoseBlending.LayerTime"/>): a tick in a world of its own, a send's ticks on a replica (docs/replication.md "Transport
    /// and fan-out"; a loaded server's are longer, <see cref="ClockView.TickSeconds"/>), none while the world stands.
    /// </summary>
    float SnapshotSeconds()
    {
        long ticks = host.Session.CurrentSnapshot.Tick - host.Session.PreviousSnapshot.Tick;

        return Math.Max(0, ticks) * host.Session.CurrentSnapshot.Clock.TickSeconds;
    }

    /// <summary>
    /// The visual start-of-walk offset for <paramref name="c"/> while it stands free on its feet; zero while down, carried or in bed.
    /// </summary>
    Vector3 VisualOffset(CharacterSnapshot c) =>
        !c.Down && c.CarriedBy.IsNone && !c.InBed ? host.Session.VisualOffset(c.Id) : Vector3.Zero;

    /// <summary>
    /// Snapshot position used for draw reach and distant placement: <see cref="CharacterSnapshot.DrawnPose"/> when active (and not carried), else
    /// <see cref="CharacterSnapshot.Position"/>.
    /// </summary>
    static Vector3 EffectivePosition(CharacterSnapshot c) =>
        c.Carry is null && c.DrawnPose is { } pose ? pose.Position : c.Position;

    /// <summary>
    /// Where a character is drawn: between the last two snapshots, by the simulation's alpha (a carried body on its carrier's left shoulder, or at
    /// its display-only <see cref="CharacterSnapshot.DrawnPose"/> when active).
    /// </summary>
    internal Vector3 DrawnPosition(CharacterSnapshot c)
    {
        IndexPrevious();
        PreviousById.TryGetValue(c.Id, out var before);
        if (c.Carry is null && c.DrawnPose is { } pose)
            return before?.DrawnPose is { } prev ? Interp.Lerp(prev.Position, pose.Position, host.Session.SimulationAlpha) : pose.Position;

        var at = before is not null && !CharacterPoseBlending.Reanchored(before, c)
            ? Interp.Lerp(before.Position, c.Position, host.Session.SimulationAlpha)
            : c.Position;
        at = Afloat(c, at).Position;
        return at + VisualOffset(c) + (c.Carry is { } carry
            ? CharacterPoseBlending.MixCarry(before?.Carry, carry, host.Session.SimulationAlpha).World(Vector3.Zero, c.Yaw).Position
            : Vector3.Zero);
    }

    /// <summary>
    /// The drawn motions of the mods' carriers this frame, which those on them are drawn with.
    /// </summary>
    internal readonly CarrierMotions Motions = new();

    /// <summary>
    /// Where a character interpolated to <paramref name="at"/> is drawn on what moves under it, and the turn it takes from it (null: none): on
    /// a carrier a mod draws in motion, moved and turned with it (<see cref="CarrierMotions"/>); in the water, lifted by the open waves
    /// (<see cref="WaveLift"/>).
    /// </summary>
    (Vector3 Position, Quaternion? Turn, float WaveLift) Afloat(CharacterSnapshot c, Vector3 at)
    {
        if (Motions.Of(host.Session.CurrentSnapshot, c, at) is { } motion) return (motion.Moved(at), motion.Turn, 0);

        float lift = WaveLift(c, at);
        return (at with { Y = at.Y + lift }, null, lift);
    }

    /// <summary>
    /// A character's whole rotation (<paramref name="leaning"/>, null: its yaw alone) turned further by its carrier's motion.
    /// </summary>
    static Quaternion? Turned(Quaternion? leaning, float yaw, Quaternion? turn) =>
        turn is { } by ? by * (leaning ?? Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)) : leaning;

    /// <summary>
    /// How fast a floating body's height follows the surface (rad/s) and its damping ratio (near-critically damped so large waves don't overshoot
    /// into mid-air or sink the body deep underwater); the substep ceiling, the maximum lag from the surface (units), the gap in the waves'
    /// clock (game seconds) past which a body snaps to the surface at once.
    /// </summary>
    const float BobRate = 6.5f, BobDamping = 0.9f, BobStep = 0.02f, BobMaxLag = 2.5f, BobGap = 0.5f;

    /// <summary>
    /// A floating body (<see cref="WaveLift"/>): whose it is, its drawn lift, its rate (units/s) and the waves' clock it was taken at.
    /// </summary>
    readonly record struct Bob(CharacterId Id, float Lift, float Rate, double Seconds);

    /// <summary>
    /// The floating bodies by character slot; null for one out of the water.
    /// </summary>
    Bob?[] _bobs = [];

    /// <summary>
    /// How far the water's open waves lift <paramref name="c"/>'s body at <paramref name="at"/>: the surface's height there
    /// (<see cref="Rendering.Water.WaterRenderer.WaveLift"/>) for one as deep in the water as a swimmer is drawn, none down to waist-deep. A
    /// downed body or a ragdoll is not lowered into the water (it lies at the water's level and floats by its bones): it takes the depth of
    /// the water under it instead. The body has its inertia: it follows the surface as a damped spring (<see cref="BobRate"/>) on the waves'
    /// clock, so it lags a wave slightly without taking the short chop; asked again in the same frame it answers the same.
    /// Drawing only: the simulation's water is flat.
    /// </summary>
    float WaveLift(CharacterSnapshot c, Vector3 at)
    {
        float surface = SurfaceLift(c, at, out var water);
        int slot = c.Id.Slot;
        var kept = slot < _bobs.Length && _bobs[slot] is { } last && last.Id == c.Id ? last : (Bob?)null;
        if (water is null || surface == 0 && kept is null) return surface;

        double now = water.WaveSeconds;
        var bob = new Bob(c.Id, surface, 0, now);
        if (kept is { } before)
        {
            float elapsed = (float)(now - before.Seconds);
            if (elapsed == 0) return before.Lift;
            if (elapsed is > 0 and <= BobGap) bob = Bobbed(before, surface, elapsed) with { Seconds = now };
        }

        bool settled = surface == 0 && MathF.Abs(bob.Lift) < 0.05f && MathF.Abs(bob.Rate) < 0.5f;
        CharacterPoseBlending.Grow(ref _bobs, slot + 1);
        _bobs[slot] = settled ? null : bob;
        return settled ? 0 : bob.Lift;
    }

    /// <summary>
    /// A body's lift and rate after <paramref name="elapsed"/> seconds of following <paramref name="surface"/> (substepped semi-implicit Euler,
    /// bounded within <see cref="BobMaxLag"/> of the surface so steep storm waves never dunk the swimmer deep under or launch them into the air).
    /// </summary>
    static Bob Bobbed(in Bob bob, float surface, float elapsed)
    {
        float lift = bob.Lift, rate = bob.Rate;
        for (float left = elapsed; left > 0;)
        {
            float dt = MathF.Min(left, BobStep);
            rate += (BobRate * BobRate * (surface - lift) - 2 * BobDamping * BobRate * rate) * dt;
            lift += rate * dt;
            left -= dt;
        }

        float lag = lift - surface;
        if (MathF.Abs(lag) > BobMaxLag)
        {
            lift = surface + MathF.CopySign(BobMaxLag, lag);
            if (rate * lag > 0) rate = 0;
        }

        return bob with { Lift = lift, Rate = rate };
    }

    /// <summary>
    /// The surface's lift at <paramref name="at"/> for <paramref name="c"/> (see <see cref="WaveLift"/>), without the body's inertia;
    /// <paramref name="water"/> is null with no water drawn.
    /// </summary>
    float SurfaceLift(CharacterSnapshot c, Vector3 at, out Rendering.Water.WaterRenderer? water)
    {
        water = host.Gpu?.Water;
        if (water is null || host.SimWalkability is not { } ground) return 0;

        bool adrift = c.Down || c.Ragdoll is not null;
        float under = WorldWater.Height - at.Y;
        if (adrift ? under < -Speed.WaterSlack : under <= Speed.WaistWaterDepth) return 0;

        float bed = ground.TerrainHeight(at.X, at.Z), deep = adrift ? WorldWater.Height - bed : under;
        float share = Math.Clamp((deep - Speed.WaistWaterDepth) / (Speed.DeepWaterDepth - Speed.WaistWaterDepth), 0, 1);
        return share > 0 ? water.WaveLift(at.X, at.Z, bed) * share : 0;
    }

    /// <summary>
    /// The character the camera tracks for <paramref name="c"/>: a carried body is tracked by its carrier's place, however deep the chain (the
    /// original's position getter <c>FUN_1405ce680</c> answers the carrier's position for a carried character, docs/formats/camera.md "Focus and
    /// tracking"); anyone else is tracked as itself.
    /// </summary>
    internal CharacterSnapshot Tracked(CharacterSnapshot c)
    {
        for (int depth = 0; depth < 8 && !c.CarriedBy.IsNone; depth++)
        {
            if (host.Session.CharacterOf(c.CarriedBy) is not { } carrier) break;

            c = carrier;
        }

        return c;
    }

    /// <summary>
    /// Where the camera looks for <paramref name="c"/>: <see cref="Tracked"/>'s bed position while lying in a bed (matching the original's
    /// <c>FUN_1405ce680</c> instead of the side use-node position, #3731), else its drawn position with no carry offset (a carried body is looked at
    /// where its carrier stands).
    /// </summary>
    internal Vector3 TrackedPosition(CharacterSnapshot c)
    {
        var tracked = Tracked(c);
        return tracked.BedPosition ?? DrawnPosition(tracked);
    }

    /// <summary>
    /// Resolve world cosmetics before tool variants so loading readiness and the draw list request the same appearance.
    /// </summary>
    internal CharacterAppearance WorldLook(CharacterSnapshot c, out CharacterAppearance? hatless)
    {
        var look = HatLooks.WorldLook(c, out hatless);

        return host.Gpu?.Markers?.Christmas?.Dress(c, look) ?? look;
    }

    /// <summary>
    /// The tow team's gait, particles and bells follow actual horizontal movement.
    /// </summary>
    internal bool SleighMoving(CharacterSnapshot pilot) =>
        PreviousById.TryGetValue(pilot.Id, out var before)
        && (before.Position.X != pilot.Position.X || before.Position.Z != pilot.Position.Z);

    /// <summary>
    /// Interpolated held pose for a carrier drawn from its pilot's replicated transform.
    /// </summary>
    internal (Vector3 At, Matrix4x4 Turn) HeldPose(CharacterSnapshot c)
    {
        IndexPrevious();
        var (position, yaw, rotation, _, _, _) = DrawnPlace(host.Session.CurrentSnapshot, c, host.Session.SimulationAlpha);
        var turn = rotation is { } q ? Matrix4x4.CreateFromQuaternion(q) : Matrix4x4.CreateRotationY(yaw);

        return (position, turn);
    }

    /// <summary>
    /// The drawn facing of <paramref name="body"/>'s carrier between the last two snapshots (<paramref name="fallback"/> without it).
    /// </summary>
    float CarrierYaw(WorldSnapshot now, CharacterSnapshot body, float fallback, float alpha)
    {
        if (host.Session.CharacterOf(body.CarriedBy, now) is not { } carrier) return fallback;

        return PreviousById.TryGetValue(carrier.Id, out var before)
            ? Interp.LerpAngle(CharacterPoseBlending.DrawnYaw(before), CharacterPoseBlending.DrawnYaw(carrier), alpha)
            : CharacterPoseBlending.DrawnYaw(carrier);
    }

    /// <summary>
    /// The clips people sit on a chair or throne with (the functionalities' <c>animation</c>), without the one they rest on the ground with;
    /// null until first asked for.
    /// </summary>
    HashSet<string>? _seatClips;

    /// <summary>
    /// Whether <paramref name="c"/> sits on a chair or throne: its task plays one of <see cref="_seatClips"/>. A clip a code mod sets for its own
    /// seat is not among them, nor is the one people rest on the ground with, which pillows use too.
    /// </summary>
    bool OnSeat(CharacterSnapshot c)
    {
        if (c.Task is not (CharacterTask.Rest or CharacterTask.Operate)) return false;

        var clips = _seatClips ??= host.Scene.Database is { } db ? SeatClipsOf(db) : [];
        var layers = c.Animations;
        for (int i = 0; i < layers.Count; i++)
            if (clips.Contains(layers[i].Name)) return true;

        return false;
    }

    /// <summary>
    /// See <see cref="_seatClips"/>.
    /// </summary>
    static HashSet<string> SeatClipsOf(GameDatabase db)
    {
        var clips = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in db.OfType(FcsRecordType.BuildingFunctionality))
        {
            if (function.GetInt("function") is not (TownBuildings.ChairFunction or TownBuildings.ThroneFunction)) continue;

            foreach (var clip in function.GetReferences("animation"))
                if (db.Find(clip.TargetStringId) is { BaseName: not AnimationSystem.RestingClipName and var name }) clips.Add(name);
        }
        return clips;
    }

    /// <summary>
    /// How procedural full-body IK treats <paramref name="c"/>: disabled in beds, on chairs and thrones (the seat holds the body, whatever ground
    /// lies under its feet: they sank into a throne, #3511), in cages, carried/held/anchored states and the editor; root slope alignment only while
    /// crawling or lying down; full leg and body IK otherwise.
    /// </summary>
    CharacterIkMode IkModeOf(CharacterSnapshot c, CharacterAnchor? anchor, bool inEditor)
    {
        if (inEditor || c.InBed || c.Imprisoned || !c.CarriedBy.IsNone || c.Carry is not null || !c.HeldBy.IsNone || anchor is not null || OnSeat(c))
            return CharacterIkMode.None;
        if (c.Down || c.Asleep || c.StayingLow || c.Body is { Crawling: true }) return CharacterIkMode.GroundAlign;
        return CharacterIkMode.Full;
    }

    /// <summary>
    /// The bone <paramref name="c"/> is drawn on (<see cref="CharacterInstance.Anchor"/>): a carried body's carrier's attach bone as the renderer
    /// poses it, so the body follows the drawn shoulder between the ticks (none when the simulation had no skeleton for the carrier); else the one a
    /// code mod gave it (<see cref="CharacterSnapshot.Anchor"/>). Null: none.
    /// </summary>
    CharacterAnchor? AnchorOf(CharacterSnapshot? before, CharacterSnapshot c, float alpha)
    {
        if (c.Carry is { } carry)
        {
            return CharacterPoseBlending.MixCarry(before?.Carry, carry, alpha).OnBone is { } on
                ? new CharacterAnchor(DrawKey(c.CarriedBy), CarrySystem.AttachBone, on.Offset, on.Rotation)
                : null;
        }

        if (c.DrawnPose is not null) return null;
        if (c.Anchor is not { } anchor || anchor.Carrier == c.Id || anchor.Carrier.IsNone) return null;

        return new CharacterAnchor(DrawKey(anchor.Carrier), anchor.Bone, anchor.Offset, anchor.Rotation);
    }

    #endregion

    #region Draw list

    /// <summary>
    /// The characters the portrait bar draws at the full animation rate, filled every frame.
    /// </summary>
    readonly HashSet<CharacterId> _fullRate = [];

    /// <summary>
    /// The draw keys of the characters the portraits ask for: posed however far or hidden.
    /// </summary>
    readonly HashSet<long> _portraitKeys = [];

    /// <summary>
    /// The drawn head turning (<see cref="HeadTurning"/>), kept per character slot.
    /// </summary>
    readonly HeadTurning _headTurning = new();

    /// <summary>
    /// The poses by character slot, refilled every frame instead of made anew.
    /// </summary>
    CharacterPose[]?[] _posesBySlot = [];

    /// <summary>
    /// How many character slots there is room for in everything the fill keeps by slot (<see cref="Reserve"/>).
    /// </summary>
    int _slots;

    /// <summary>
    /// Where each of the snapshot's characters went in <see cref="ListCrowd"/>, by its index in the snapshot.
    /// </summary>
    Listing[] _listing = [];

    /// <summary>
    /// How many characters one render job lists, and from how many on the jobs list any.
    /// </summary>
    const int ListedAJob = 64, JobsFrom = 256;

    /// <summary>
    /// The ragdoll between ticks by character slot, in two alternating arrays, so a blended one is a new object to the renderer each frame (it poses
    /// a ragdoll again only for other bones).
    /// </summary>
    BonePose?[] _ragdollsBySlot = [], _spareRagdollsBySlot = [];

    /// <summary>
    /// The snapshot the distant list was made from (<see cref="AddDistant"/>), its tick and the world.
    /// </summary>
    internal (WorldSnapshot?, long, int) DistantFor;

    /// <summary>
    /// The stuck bolts by character slot (<see cref="_posesBySlot"/>).
    /// </summary>
    internal StuckBoltMesh[]?[] BoltsBySlot = [];

    /// <summary>
    /// The draw list's fill time summed (ms), for the interactive run profile (<c>--quit-after</c>).
    /// </summary>
    internal double FillTotal;

    /// <summary>
    /// The count of draw-list fills, for the interactive run profile (<c>--quit-after</c>).
    /// </summary>
    internal long FillCalls;

    /// <summary>
    /// The edited character's idle stances, cross-faded.
    /// </summary>
    EditorStances EditorStances => field ??= new(host);

    /// <summary>
    /// The idle of the animal the editor shows, drawn when it is shown.
    /// </summary>
    EditorAnimalIdles EditorAnimalIdles => field ??= new(host);

    /// <summary>
    /// The looks with the tool an operator holds.
    /// </summary>
    internal HeldToolLooks HeldLooks { get; } = new(host);

    /// <summary>
    /// The looks without hats of the Hide hats setting.
    /// </summary>
    internal HiddenHatLooks HatLooks { get; } = new(host);

    /// <summary>
    /// Whether the character editor's scene draws <paramref name="id"/> while <paramref name="shown"/> is shown: the shown character, and in the
    /// Meitou editor's bar the others it seats; no other character is drawn while the editor is open. <paramref name="inBar"/>: its place in the
    /// bar (<see cref="EditorBarScene.EditorBarPlace"/>), null without the bar. The one test of who the editor's scene holds (the draw list and the
    /// new game's loading cover); never list the editor's characters for it.
    /// </summary>
    internal bool EditorDraws(CharacterId id, CharacterId shown, out (Vector3 Position, float Yaw, string? Clip)? inBar)
    {
        inBar = host.CharacterEditor.Bar.EditorBarPlace(id, shown);
        return id == shown || inBar is not null;
    }

    /// <summary>
    /// The looks of the CHARACTER records whose portraits code mods show.
    /// </summary>
    RecordPortraitLooks RecordLooks => field ??= new(host);

    /// <summary>
    /// Whether this frame's portrait requests name the character, so it is posed however far.
    /// </summary>
    internal bool PortraitWanted(CharacterId id) => _portraitKeys.Contains(DrawKey(id));

    /// <summary>
    /// A character's key in the draw list: stable while it exists, new for every world (the renderer keeps its poses by it).
    /// </summary>
    internal long DrawKey(CharacterId id) => (((long)id.Slot << 32 | (uint)id.Generation) + 1) | (long)host.Saves.WorldEpoch << 56;

    /// <summary>
    /// The sparring banner takes priority over ordinary world hover and the area highlight on both renderers.
    /// </summary>
    internal IReadOnlyList<(long Key, Vector4 Colour)> HoverKeys(PlayerInterface player, bool highlighting, bool pointerWorld)
    {
        if (player.UiVisible && !player.ModalOpen && player.CarryOffers.HoveredSpar is { } pair)
            return [(DrawKey(pair.Carrier), new(1f, 0.82f, 0.4f, 1)), (DrawKey(pair.Target), new(0.45f, 0.75f, 1f, 1))];

        if (highlighting)
        {
            return [.. player.PointerPanel.HighlightTargets(host.Camera.Target, host.Session.HighlightReach)
                .Select(t => (DrawKey(t.Id), t.Colour))];
        }

        return pointerWorld && player.PointerPanel.HoverTarget is { } hover ? [(DrawKey(hover.Id), hover.Colour)] : [];
    }

    /// <summary>
    /// The draw key a character's portrait is drawn from: its own, or its hatless instance's (Hide hats, portraits only).
    /// </summary>
    internal long PortraitKey(CharacterId id) => HatLooks.PortraitKey(DrawKey(id));

    /// <summary>
    /// Fills the renderer's list from the last two snapshots, interpolated by the simulation's alpha.
    /// </summary>
    internal void FillDrawList(CharacterDrawList list)
    {
        long f0 = Stopwatch.GetTimestamp();
        // The portraits first: their characters are posed however far (FillDrawListCore).
        try
        {
            FillPortraits();
            FillDrawListCore(list);
        }
        finally
        {
            FillTotal += Stopwatch.GetElapsedTime(f0).TotalMilliseconds;
            FillCalls++;
        }
    }

    /// <summary>
    /// The world's characters for a host without the player interface (the Metal loop): the same interpolation and ragdoll
    /// blending as <see cref="FillDrawListCore"/>, without the editor previews; the loop fills the portrait requests itself.
    /// </summary>
    internal void FillWorldDrawList(CharacterDrawList list)
    {
        var current = host.Session.CurrentSnapshot;
        IndexPrevious();
        float alpha = host.Session.SimulationAlpha, seconds = SnapshotSeconds();
        GatherPortraitKeys(host.ActiveCharacters);
        HatLooks.Begin();
        foreach (var c in current.Characters)
        {
            if (c.Appearance is null) continue;
            var (position, yaw, rotation, before, onCarrier, waveLift) = DrawnPlace(current, c, alpha);
            var head = HeadPose(c, before, position, yaw, alpha);
            var poses = LayerPoses(c, before, alpha, seconds, head);
            var bones = RagdollOf(c, before, alpha);
            var look = WorldLook(c, out var hatless);
            var anchor = AnchorOf(before, c, alpha);
            var swim = !onCarrier ? SwimOf(c, look, position, waveLift, poses, anchor) : null;
            var instance = Drawn(c, look, position, yaw, poses, rotation, bones, host.Interiors.HiddenIndoors.Contains(c.Id), c.IsPlayer)
                with { Anchor = anchor, Ik = IkModeOf(c, anchor, inEditor: false), Swim = swim };
            list.Add(instance);
            if (hatless is not null) HatLooks.ListHidden(list.Items, in instance, hatless);
        }

        AddGarru(list, current);
    }

    /// <summary>
    /// Include the tow team in both world draw paths.
    /// </summary>
    void AddGarru(CharacterDrawList list, WorldSnapshot current)
    {
        var christmas = current.Rules.Christmas;
        if (christmas.Rider is { } rider && christmas.Has(ChristmasState.Sleigh) && host.Session.CharacterOf(rider, current) is { } pilot)
            host.Gpu?.Markers?.Christmas?.AddGarru(list, pilot);
        else if (christmas.Parked.HasValue) host.Gpu?.Markers?.Christmas?.AddGarru(list, null);
    }

    /// <summary>
    /// Squares over the characters that have no drawing (a failed build, a world without looks), coloured by faction.
    /// </summary>
    internal void DrawMarkers(DebugOverlay overlay, int width, int height)
    {
        var view = host.Camera.View * host.Camera.Projection(width / (float)Math.Max(height, 1), host.Camera.Near, host.Camera.ViewDistance);
        var current = host.Session.CurrentSnapshot;
        foreach (var c in current.Characters)
        {
            // No look, or one the renderer could not build.
            if (c.DrawnLook() is { } drawn && host.ActiveCharacters?.AssetState(drawn) != "FAILED") continue;

            var clip = Vector4.Transform(new Vector4(c.Position + new Vector3(0, 10, 0), 1), view);
            if (clip.W <= 0.1f) continue;
            float x = (clip.X / clip.W * 0.5f + 0.5f) * width, y = (0.5f - clip.Y / clip.W * 0.5f) * height;
            if (x < -10 || y < -10 || x > width + 10 || y > height + 10) continue;
            float hue = c.Faction < 0 ? 0 : (c.Faction * 0.618034f) % 1f;
            var colour = new Vector4(0.5f + 0.5f * MathF.Sin(hue * MathF.Tau), 0.5f + 0.5f * MathF.Sin(hue * MathF.Tau + 2.1f),
                0.5f + 0.5f * MathF.Sin(hue * MathF.Tau + 4.2f), 1);
            overlay.Rect(x - 3, y - 3, x + 3, y + 3, colour);
        }
        overlay.Flush(width, height);
    }

    /// <summary>
    /// A character as the renderer is handed it, by both draw-list sources (<see cref="FillDrawListCore"/>, the interface-less <see
    /// cref="FillWorldDrawList"/> of the Metal loop): everything the snapshot says of its look, so a field is added here once (the stuck bolts, the
    /// limb in an animal's mouth, the weapon stance, the build, the blood).
    /// </summary>
    CharacterInstance Drawn(CharacterSnapshot c, CharacterAppearance look, Vector3 position, float yaw,
        IReadOnlyList<CharacterPose> poses, Quaternion? rotation, BonePose? bones, bool hidden, bool fullRate) =>
        new(DrawKey(c.Id), look, position, yaw, poses)
        {
            WeaponDrawn = c.WeaponDrawn,
            RangedDrawn = c.RangedDrawn,
            BackDrawn = c.BackDrawn,
            Shots = c.CrossbowShots,
            Bolts = host.Debris.BoltsOf(c),
            Mouth = host.Debris.MouthOf(c),
            BoneMeshes = c.BoneMeshes,
            Scale = c.Scale,
            DrawDistanceScale = c.DrawDistanceScale,
            Hidden = hidden,
            FullRateAnimation = fullRate,
            IsPlayer = c.IsPlayer,
            Bones = bones,
            Build = DrawnBuild(c),
            Rotation = rotation,
            Blood = c.BloodAmounts,
            HiddenRegions = c.HiddenRegions,
            ShownRegions = c.ShownRegions,
        };

    /// <summary>
    /// The portraits for the renderer to draw this frame: the squad bar's and the squads screen's members, the character trading window's rows, the
    /// code mods' live portraits and the conversation's two in their cells (docs/character-renderer.md "Portraits").
    /// </summary>
    void FillPortraits()
    {
        if (host.ActiveCharacters is not { } characters) return;
        characters.PortraitRequests.Clear();
        if (host.Player.TitleOpen) return;

        // The serial turns each portrait's camera. Under the loading warm-up the interface is hidden, but the portraits are drawn all the same: their
        // pipelines (the studio's took 3 + 10 s with a cold driver cache, #1857) are made under the cover, and the bar shows them when it lifts.
        if (host.Player.UiVisible || host.Transitions.Warming)
        {
            foreach (var (member, cell) in host.Player.PortraitBar.MemberCells())
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(member.Id), cell, member.PortraitSerial));
            foreach (var (id, cell) in host.Player.TradeWindows.CharacterTradePortraits())
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(id), cell, host.Player.PortraitBar.PortraitSerial(id)));
            foreach (var (id, cell) in host.Player.RecordPortraits.Live)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(id), cell, host.Player.PortraitBar.PortraitSerial(id)));
            RecordLooks.AddRequests(characters);
            host.ItemIconFiles.CraftPreviews.AddRequest(characters);
            if (host.Player.CharacterEditor.EditorOpen)
            {
                foreach (var slot in host.Player.CharacterEditor.Previews.GridPreviewSlots)
                    characters.PortraitRequests.Add(new PortraitRequest(slot.Key, slot.Cell, slot.Serial) { VerticalOffset = slot.VerticalOffset });
            }
        }
        if (host.Player.PortraitBar.DialoguePortraitCharacters() is var (npc, talker))
        {
            if (!npc.IsNone)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(npc), PortraitBar.DialogueNpcCell,
                    host.Player.PortraitBar.PortraitSerial(npc)));
            if (!talker.IsNone)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(talker), PortraitBar.DialoguePlayerCell,
                    host.Player.PortraitBar.PortraitSerial(talker)));
        }
    }

    /// <summary>
    /// A character beyond reach into the distant list: its look (with its tool), its snapshot place, and what loading and the kept textures read.
    /// </summary>
    void AddDistant(CharacterDrawList list, CharacterSnapshot c)
    {
        var look = HeldLooks.HeldLook(WorldLook(c, out var hatless), c.HeldTool, out var heldPending);
        host.Decapitation.CutHead(c, look);
        bool hidden = host.Interiors.HiddenIndoors.Contains(c.Id);
        var pos = EffectivePosition(c);
        var instance = new CharacterInstance(DrawKey(c.Id), look, pos, CharacterPoseBlending.DrawnYaw(c), [])
            { Scale = c.Scale, Hidden = hidden, Build = DrawnBuild(c), IsPlayer = c.IsPlayer, Character = c.Id };
        list.Distant.Add(instance);
        if (hatless is not null) HatLooks.ListHidden(list.Distant, in instance, hatless);
        if (heldPending is not null)
            list.Distant.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), heldPending, pos, CharacterPoseBlending.DrawnYaw(c), [])
                { Hidden = true, IsPlayer = c.IsPlayer, Character = c.Id });
    }

    /// <summary>
    /// Fills the list from the current and previous snapshots: in the editor only the character being edited, else every character in reach posed,
    /// interpolated by the simulation's alpha, and those beyond it in the distant list.
    /// </summary>
    void FillDrawListCore(CharacterDrawList list)
    {
        var current = host.Session.CurrentSnapshot;
        IndexPrevious();

        // The character editor is a scene of its own (CharacterEditorHost): only the character being edited is posed and drawn.
        var editor = host.Player.CharacterEditor;
        var editing = editor.EditorFocus?.Character;
        host.Player.PortraitBar.FullRateCharacters(_fullRate);

        // Beyond the renderer's reach a character needs its look and place only (to load it), not its poses or ragdoll; those go in the distant list,
        // made again only when the snapshot changes (CharacterDrawList.Distant). The editor's scene is listed whole every frame.
        var reachOf = editing is null && !editor.EditorOpen ? host.ActiveCharacters : null;
        bool distant = BeginDistant(list, current, reachOf);
        var fill = new Fill(current, host.Session.SimulationAlpha, SnapshotSeconds(), editing, reachOf, host.Camera.Eye, distant, editor.Previews);
        HatLooks.Begin();

        ListCrowd(list.Items, fill);
        for (int i = 0; i < current.Characters.Count; i++)
            if (_listing[i] == Listing.Left) ListOne(list, in fill, current.Characters[i]);

        ListOthers(list, in fill);
    }

    /// <summary>
    /// What a fill reads for every character: the snapshot, how far the frame is from the one before it (0..1) and the game seconds between the two,
    /// the character being edited, the renderer whose reach ends the posed list (null: everyone is posed) and the eye that reach is taken from,
    /// whether the distant list is filled as well, and the editor's previews.
    /// </summary>
    readonly record struct Fill(WorldSnapshot Current, float Alpha, float Seconds, CharacterId? Editing, CharacterRenderer? ReachOf, Vector3 Eye,
        bool Distant, EditorPreviews Previews);

    /// <summary>
    /// Where <see cref="ListCrowd"/> put a character: nowhere yet (<see cref="ListOne"/> does), in the list, or in none (it has no look, or is beyond
    /// reach while the distant list stands).
    /// </summary>
    enum Listing : byte
    {
        Left,
        Listed,
        None,
    }

    /// <summary>
    /// Lists a crowd's characters on the render jobs, straight into the still empty <paramref name="items"/>: one after another 5,000 took 6 ms of the
    /// render thread. Notes in <see cref="_listing"/> whom <see cref="ListOne"/> still has to see to: everyone while they are few.
    /// </summary>
    void ListCrowd(List<CharacterInstance> items, Fill fill)
    {
        int count = fill.Current.Characters.Count;
        CharacterPoseBlending.Grow(ref _listing, count);
        Array.Clear(_listing, 0, count);
        if (fill.ReachOf is null || count < JobsFrom) return;

        CollectionsMarshal.SetCount(items, count);
        RenderJobs.Each(count, ListedAJob, JobsFrom, i => _listing[i] = ListAhead(CollectionsMarshal.AsSpan(items), i, in fill));
        CollectionsMarshal.SetCount(items, CloseGaps(CollectionsMarshal.AsSpan(items), _listing));
    }

    /// <summary>
    /// Lists the snapshot's character <paramref name="i"/> at its own index when it can be done beside the others (<see cref="Alone"/>). A render job:
    /// writes that place and the character's slot.
    /// </summary>
    Listing ListAhead(Span<CharacterInstance> items, int i, in Fill fill)
    {
        var c = fill.Current.Characters[i];
        if (c.Appearance is null) return Listing.None;
        if (!InReach(in fill, c)) return fill.Distant ? Listing.Left : Listing.None;
        if (!Alone(in fill, c)) return Listing.Left;

        items[i] = Shown(in fill, c, null, out _, out _);
        return Listing.Listed;
    }

    /// <summary>
    /// Moves listed characters from the end of <paramref name="items"/> to the places of those not listed; returns how many are listed.
    /// </summary>
    static int CloseGaps(Span<CharacterInstance> items, ReadOnlySpan<Listing> listing)
    {
        int end = items.Length;
        for (int i = 0; i < end; i++)
        {
            if (listing[i] == Listing.Listed) continue;

            do end--;
            while (end > i && listing[end] != Listing.Listed);
            if (end > i) items[i] = items[end];
        }

        return end;
    }

    /// <summary>
    /// Lists character <paramref name="c"/>: posed while within reach, else in the distant list when this fill makes it. In the editor's scene only
    /// those it draws.
    /// </summary>
    void ListOne(CharacterDrawList list, in Fill fill, CharacterSnapshot c)
    {
        (Vector3 Position, float Yaw, string? Clip)? inBar = null;
        if (c.Appearance is null || fill.Editing is { } edited && !EditorDraws(c.Id, edited, out inBar)) return;

        if (InReach(in fill, c)) AddCharacter(list, in fill, c, inBar);
        else if (fill.Distant) AddDistant(list, c);
    }

    /// <summary>
    /// Whether <paramref name="c"/> is listed posed: within the renderer's reach, wanted for a portrait, or the sandbox's hero. By the snapshot's
    /// place: a tick's motion is well inside the margin of <see cref="CharacterRenderer.InReach"/>.
    /// </summary>
    bool InReach(in Fill fill, CharacterSnapshot c) =>
        fill.ReachOf is not { } renderer || renderer.InReach(EffectivePosition(c), fill.Eye, c.DrawDistanceScale) || PortraitWanted(c.Id)
        || c.Id == host.Sandbox.SandboxHero;

    /// <summary>
    /// Whether <see cref="Shown"/> may run for <paramref name="c"/> while it runs for others: all it changes then is in the character's own slot, and
    /// there is room for that. Not one whose look is made on the way (a held tool, a hat to hide, a head just cut, a limb in the mouth, a Christmas
    /// costume), one that is carried (its carrier is looked up), or one the sandbox or photo mode poses.
    /// </summary>
    bool Alone(in Fill fill, CharacterSnapshot c) =>
        c.Id.Slot < _slots && c.HeldTool is null && c.Mouth is null && c.Carry is null && c.DrawnLook() is { Headless: false } && HatLooks.Plain(c)
        && (!c.IsPlayer || host.Config.ChristmasMask == 0) && c.Id != host.Sandbox.SandboxHero
        && (host.Photo is not { Active: true } photo || !photo.Poses.Changes(c.Id));

    /// <summary>
    /// Makes room for character slot <paramref name="slot"/> in everything the fill keeps by slot. Render thread, outside the jobs.
    /// </summary>
    void Reserve(int slot)
    {
        if (slot < _slots) return;

        _slots = Math.Max(slot + 1, _slots * 2);
        CharacterPoseBlending.Grow(ref _posesBySlot, _slots);
        CharacterPoseBlending.Grow(ref _ragdollsBySlot, _slots);
        CharacterPoseBlending.Grow(ref _spareRagdollsBySlot, _slots);
        CharacterPoseBlending.Grow(ref BoltsBySlot, _slots);
        CharacterPoseBlending.Grow(ref _bobs, _slots);
        _headTurning.Reserve(_slots);
    }

    /// <summary>
    /// Lists what is drawn as a character besides the snapshot's: the tow team, cut-off heads and the interface's previews; in the editor its bar's
    /// crowd or the looks of its preview grid.
    /// </summary>
    void ListOthers(CharacterDrawList list, in Fill fill)
    {
        if (fill.Editing is null)
        {
            AddGarru(list, fill.Current);
            host.Decapitation.AddHeads(list);
            host.CustomStartPreview.AddInstances(list, fill.Eye);
            if (host.Player.UiVisible && !host.Player.TitleOpen)
            {
                RecordLooks.AddInstances(list, fill.Eye);
                host.FactionDyePreview.AddInstances(list, fill.Eye);
                host.ItemIconFiles.CraftPreviews.AddInstance(list, fill.Eye);
            }
        }
        else if (host.Player.UiVisible && !host.Player.TitleOpen)
        {
            foreach (var slot in fill.Previews.GridPreviewSlots)
                list.Add(new CharacterInstance(slot.Key, slot.Look, fill.Eye, 0, []) { Hidden = true, IsPlayer = true });
        }
        else
        {
            host.CharacterEditor.Bar.AddEditorCrowd(list);
        }
    }

    /// <summary>
    /// The portrait requests' keys, and the distant list begun again when the snapshot changed (or emptied when everything is posed); whether
    /// this frame lists the distant characters.
    /// </summary>
    bool BeginDistant(CharacterDrawList list, WorldSnapshot current, CharacterRenderer? reachOf)
    {
        GatherPortraitKeys(reachOf);
        var distantKey = (current, current.Tick, worldEpoch: host.Saves.WorldEpoch);
        bool distant = reachOf is not null && distantKey != DistantFor;
        if (reachOf is null ? list.Distant.Count > 0 : distant) list.BeginDistant();
        DistantFor = reachOf is null ? default : distantKey;
        return distant;
    }

    /// <summary>
    /// The keys of the characters <paramref name="characters"/>' portrait requests name (none without it); a portrait drawn from the character's
    /// hatless instance (<see cref="HiddenHatLooks"/>) counts as the character's.
    /// </summary>
    void GatherPortraitKeys(CharacterRenderer? characters)
    {
        _portraitKeys.Clear();
        if (characters is null) return;

        foreach (var r in characters.PortraitRequests) _portraitKeys.Add(r.Key & ~HiddenHatLooks.KeyBit);
    }

    /// <summary>
    /// Lists character <paramref name="c"/> within reach (<see cref="Shown"/>), and hidden beside it the looks its portrait is drawn with or the
    /// renderer has yet to prepare.
    /// </summary>
    void AddCharacter(CharacterDrawList list, in Fill fill, CharacterSnapshot c, (Vector3 Position, float Yaw, string? Clip)? inBar)
    {
        Reserve(c.Id.Slot);
        var instance = Shown(in fill, c, inBar, out var hatless, out var pending);
        list.Add(in instance);
        if (hatless is not null) HatLooks.ListHidden(list.Items, in instance, hatless);
        if (pending is null) return;

        list.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), pending, instance.Position, instance.Yaw, instance.Poses)
            { Hidden = true, IsPlayer = c.IsPlayer, Character = c.Id });
    }

    /// <summary>
    /// Character <paramref name="c"/> within reach as it is drawn: its place, poses and ragdoll between the ticks and its look, with what the editor,
    /// the sandbox and photo mode make of them. <paramref name="hatless"/> and <paramref name="pending"/>: the looks to list hidden beside it. Runs on
    /// the render jobs for a character that is <see cref="Alone"/>.
    /// </summary>
    CharacterInstance Shown(in Fill fill, CharacterSnapshot c, (Vector3 Position, float Yaw, string? Clip)? inBar,
        out CharacterAppearance? hatless, out CharacterAppearance? pending)
    {
        var (position, yaw, rotation, before, onCarrier, waveLift) = DrawnPlace(fill.Current, c, fill.Alpha);

        // A character hidden indoors is not drawn (CharacterRenderer: as one out of reach) unless for its portrait: its poses are not read
        // either.
        bool indoors = host.Interiors.HiddenIndoors.Contains(c.Id);
        bool posed = fill.ReachOf is null || !indoors || PortraitWanted(c.Id);
        var poses = posed ? PosesOf(in fill, c, before, position, yaw) : [];

        // The Meitou editor's bar (CharacterEditorHost): the shown character stands in it, the others sit on its seats.
        if (inBar is { } place)
        {
            (position, yaw, rotation) = (place.Position, place.Yaw, null);
            if (place.Clip is { } clip)
                poses = [new CharacterPose(clip, host.CharacterEditor.Bar.EditorClipTime(clip, (float)host.RealTime.Elapsed.TotalSeconds), 1)];
        }
        // The editor's stage stands the character upright, whatever it lies in or hangs from in the world (docs/characters.md "Preview").
        else if (fill.Editing is not null) rotation = null;

        // The sandbox drop-down loops a picked clip on the hero.
        var picker = c.Id == host.Sandbox.SandboxHero ? host.Sandbox.SandboxPicker : null;
        if (picker?.Pose() is { } forced) poses = forced;

        // Photo mode's Pose tab: drawn elsewhere, turned, in another pose or hidden (the simulation keeps it as it is).
        bool hidden = inBar is null && indoors;
        PhotoPoses.PosedLook photoLook = default;
        bool photoPosed = inBar is null && posed && host.Photo is { Active: true } photo
            && photo.Poses.Drawn(c, ref position, ref yaw, ref poses, ref hidden, out photoLook);
        if (photoPosed && c.Carry is null) rotation = CharacterPoseBlending.Leaning(c, yaw);

        var look = LookOf(in fill, c, out hatless, out pending);

        // A posed character plays its pose, not its ragdoll.
        var bones = !posed || photoPosed && host.Photo!.Poses.HasPose(c.Id) ? null : RagdollOf(c, before, fill.Alpha);
        bool fullRated = fill.Editing is not null || _fullRate.Contains(c.Id) || photoPosed && !hidden || picker?.Current is not null;
        var anchor = AnchorOf(before, c, fill.Alpha);
        bool staged = inBar is null ? fill.Editing is not null : inBar is { Clip: not null };
        bool swimmingAllowed = !staged && !photoPosed && !onCarrier && picker?.Current is null;
        var swim = swimmingAllowed ? SwimOf(c, look, position, waveLift, poses, anchor) : null;
        var instance = Drawn(c, look, position, yaw, poses, rotation, bones, hidden, fullRated)
            with { Anchor = anchor, UnitMovement = c.InBed, Ik = IkModeOf(c, anchor, staged), Character = c.Id, Swim = swim };

        if (photoLook.Weapon is { } weaponDrawn) instance = instance with { WeaponDrawn = weaponDrawn };
        if (photoLook.NoWeapon || photoLook.HeadPitch != 0)
            instance = instance with { WeaponsHidden = photoLook.NoWeapon, HeadPitch = photoLook.HeadPitch };

        // After the preview, which may just have swapped the look.
        return fill.Previews.EditorBlend(c.Id) is { } mixed ? instance with { BlendFrom = mixed.From, Blend = mixed.Blend } : instance;
    }

    /// <summary>
    /// The look <paramref name="c"/> is drawn with: the editor's preview, else the tool it holds with it and, as the Hide hats setting says, without
    /// its hat (the editor shows it as it is dressed). <paramref name="hatless"/>: the look its portrait is drawn with; <paramref name="pending"/>: the
    /// next look, shown once the renderer has prepared it.
    /// </summary>
    CharacterAppearance LookOf(in Fill fill, CharacterSnapshot c, out CharacterAppearance? hatless, out CharacterAppearance? pending)
    {
        hatless = null;
        var worn = fill.Editing is null ? WorldLook(c, out hatless) : c.DrawnLook()!;
        var held = HeldLooks.HeldLook(worn, c.HeldTool, out pending);

        if (fill.Editing is null && c.IsPlayer && !c.Animal && host.Config.ChristmasMask != 0 && pending is null
            && host.ActiveCharacters is { } renderer && !renderer.IsFinished(held)
            && renderer.LastDrawn(DrawKey(c.Id), "Bip01 Head") is { } previous && !ReferenceEquals(previous.Look, held)
            && previous.Look.Race == held.Race
            && previous.Look.Female == held.Female && previous.Look.Headless == held.Headless)
        {
            // Keep the last pose visible while a newly selected costume streams in through the hidden draw list.
            pending = held;
            held = previous.Look;
        }

        var look = fill.Previews.EditorPreview(c.Id, c.DrawnLook()) ?? held;
        pending = fill.Previews.EditorPending(c.Id) ?? pending;
        if (fill.Editing is null) host.Decapitation.CutHead(c, look);
        return look;
    }

    /// <summary>
    /// Where character <paramref name="c"/> is drawn between the last tick and this one (on its carrier's shoulder when carried), its last
    /// snapshot, whether a mod's carrier motion moved it, and its wave lift above the flat water level.
    /// </summary>
    (Vector3 Position, float Yaw, Quaternion? Rotation, CharacterSnapshot? Before, bool OnCarrier, float WaveLift) DrawnPlace(
        WorldSnapshot current, CharacterSnapshot c, float alpha)
    {
        PreviousById.TryGetValue(c.Id, out var before);
        if (c.Carry is null && c.DrawnPose is { } pose)
        {
            var (posePosition, poseRotation) = CharacterPoseBlending.MixDrawnPose(before?.DrawnPose, pose, alpha);
            return (posePosition, TownBuildings.YawOf(poseRotation), poseRotation, before, false, 0);
        }

        var position = c.Position;
        float yaw = CharacterPoseBlending.DrawnYaw(c);
        if (before is not null && !CharacterPoseBlending.Reanchored(before, c))
        {
            position = Interp.Lerp(before.Position, c.Position, alpha);
            yaw = Interp.LerpAngle(CharacterPoseBlending.DrawnYaw(before), CharacterPoseBlending.DrawnYaw(c), alpha);
        }
        (position, var turn, float waveLift) = Afloat(c, position);
        Quaternion? rotation = null;
        if (c.Carry is { } carry)
        {
            // The body hangs on its carrier's drawn shoulder: the carrier's drawn facing (it turns at a limited rate), not the simulation's.
            yaw = CarrierYaw(current, c, yaw, alpha);
            (position, rotation) = CharacterPoseBlending.MixCarry(before?.Carry, carry, alpha).World(position, yaw);
        }
        else
        {
            position += VisualOffset(c);
            rotation = Turned(CharacterPoseBlending.Leaning(c, yaw), yaw, turn);
        }
        return (position, yaw, rotation, before, turn is not null, waveLift);
    }

    /// <summary>
    /// Deep-water surface placement for a swimming human (<c>FUN_1405b5590</c>, <c>AnimationClassHuman</c> slot <c>0x38</c>): null when dry,
    /// shallow/waist-deep, non-swimming, carried, down, in a bed/cage or ragdolled.
    /// </summary>
    SwimFloat? SwimOf(CharacterSnapshot c, CharacterAppearance look, Vector3 position, float waveLift,
        IReadOnlyList<CharacterPose> poses, CharacterAnchor? anchor)
    {
        if (c.Animal || c.InBed || c.Imprisoned || c.Down || !c.CarriedBy.IsNone || c.Ragdoll is not null || anchor is not null)
            return null;
        if (look.Race is not { } race || !(race.Bools.TryGetValue("swims", out bool swims) ? swims : race.GetInt("swims") != 0))
            return null;
        if (host.SimWalkability is not { } ground) return null;

        float baseY = position.Y - waveLift;
        if (baseY > WorldWater.Height + Speed.WaterSlack) return null;

        float bed = ground.WaterBed(position.X, position.Z, WorldWater.Height);
        if (Speed.WaterState(bed, 1, swims: true) != 3) return null;

        float weight = 0;
        if (host.AnimationLibrary is { } library)
        {
            for (int i = 0; i < poses.Count; i++)
            {
                var pose = poses[i];
                if (pose.Weight > 0 && library.IsSwimmingClip(pose.RecordId, pose.Animation)) weight += pose.Weight;
            }
        }

        return new SwimFloat(WorldWater.Height + waveLift, bed, Math.Clamp(weight, 0, 1));
    }

    /// <summary>
    /// The clips <paramref name="c"/> plays, drawn at <paramref name="position"/> facing <paramref name="yaw"/>: its own layers and the head's
    /// (<see cref="HeadPose"/>), or what the editor has the character it shows do.
    /// </summary>
    CharacterPose[] PosesOf(in Fill fill, CharacterSnapshot c, CharacterSnapshot? before, Vector3 position, float yaw)
    {
        var editor = host.Player.CharacterEditor;
        var poses = LayerPoses(c, before, fill.Alpha, fill.Seconds, HeadPose(c, before, position, yaw, fill.Alpha));
        if (editor.EditorIdle(c.Id) is { } stance) return EditorStances.EditorStancePoses(c.Id, stance);

        // The animal the editor shows plays an idle drawn when it was shown, in real time (the world stands paused behind the editor).
        return editor.IsEditorAnimal(c.Id) ? EditorAnimalIdles.Poses(c.Id, c.RecordId, c.Appearance?.Race.StringId, poses) : poses;
    }

    /// <summary>
    /// The poses of <paramref name="c"/>'s animation layers between the ticks (<see cref="CharacterPoseBlending.BlendLayers"/>), then
    /// <paramref name="head"/>, in the array kept for its slot.
    /// </summary>
    CharacterPose[] LayerPoses(CharacterSnapshot c, CharacterSnapshot? before, float alpha, float seconds, CharacterPose? head)
    {
        int layers = CharacterPoseBlending.DrawnLayerCount(before, c), drawn = layers + (head is null ? 0 : 1);
        ref var kept = ref CharacterPoseBlending.Slot(ref _posesBySlot, c.Id.Slot);
        if (kept is null || kept.Length != drawn) kept = new CharacterPose[drawn];

        CharacterPoseBlending.BlendLayers(before, c, alpha, kept, seconds, host.AnimationLibrary);
        if (head is { } turned) kept[layers] = turned;
        return kept;
    }

    /// <summary>
    /// The bones of <paramref name="c"/>'s ragdoll between the ticks (<see cref="CharacterPoseBlending.BlendRagdoll"/>), in those kept for its slot;
    /// null without one.
    /// </summary>
    BonePose? RagdollOf(CharacterSnapshot c, CharacterSnapshot? before, float alpha)
    {
        var from = before is null || CharacterPoseBlending.Reanchored(before, c) ? null : before.Ragdoll;
        return CharacterPoseBlending.BlendRagdoll(from, c.Ragdoll, alpha, ref CharacterPoseBlending.Slot(ref _ragdollsBySlot, c.Id.Slot),
            ref CharacterPoseBlending.Slot(ref _spareRagdollsBySlot, c.Id.Slot));
    }

    /// <summary>
    /// The head layer of a person drawn at <paramref name="position"/> facing <paramref name="yaw"/> between the ticks (docs/animation.md "Head
    /// turning"): toward the point its task looks at, between the last two snapshots' points; released (fading out) while it is down, carried or in a
    /// ragdoll, and, with the Fixes option, once nothing is looked at. Null when none.
    /// </summary>
    CharacterPose? HeadPose(CharacterSnapshot c, CharacterSnapshot? before, Vector3 position, float yaw, float alpha)
    {
        if (c.Appearance is not { Animal: null }) return null;
        Vector3? at = c.LookAt is { } now ? before?.LookAt is { } then ? Vector3.Lerp(then, now, alpha) : now : null;
        bool released = c.Down || !c.CarriedBy.IsNone || c.Ragdoll is not null || host.Config.FixHeadTurnBack && at is null;
        double clock = host.Session.ShownGameSeconds;
        return _headTurning.Pose(c, at, position, yaw, clock, host.PopData?.Bodies.Constants.AnimationBlendRate ?? 4, released);
    }

    #endregion
}
