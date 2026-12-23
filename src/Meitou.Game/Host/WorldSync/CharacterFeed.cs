using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Characters;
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
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// The character draw list from the last two simulation snapshots, portrait requests, interpolated character places and debug markers for characters
/// whose look failed to build.
/// </summary>
sealed class CharacterFeed(GameHost host)
{
    #region Snapshot index and positions

    /// <summary>
    /// The previous snapshot's characters by id (<see cref="IndexPrevious"/>).
    /// </summary>
    internal readonly SnapshotIndex PreviousById = new();

    /// <summary>
    /// The current snapshot's characters by id, for the carriers (<see cref="CurrentOf"/>).
    /// </summary>
    readonly SnapshotIndex _currentById = new();

    /// <summary>
    /// Indexes the previous snapshot's characters by id (<see cref="PreviousById"/>), once per snapshot.
    /// </summary>
    internal void IndexPrevious() => PreviousById.Index(host.Session.PreviousSnapshot);

    /// <summary>
    /// The character of <paramref name="id"/> in <paramref name="now"/>, the current snapshot; null when it has none.
    /// </summary>
    internal CharacterSnapshot? CurrentOf(WorldSnapshot now, CharacterId id)
    {
        _currentById.Index(now);
        return _currentById.TryGetValue(id, out var found) ? found : null;
    }

    /// <summary>
    /// Drops all per-world snapshot index, floating buoyancy and carrier motion state when a new world replaces the current one.
    /// </summary>
    internal void ResetWorld()
    {
        PreviousById.Clear();
        _currentById.Clear();
        _bobs.Clear();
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
    (Vector3 Position, Quaternion? Turn) Afloat(CharacterSnapshot c, Vector3 at)
    {
        if (Motions.Of(host.Session.CurrentSnapshot, c, at) is { } motion) return (motion.Moved(at), motion.Turn);

        return (at with { Y = at.Y + WaveLift(c, at) }, null);
    }

    /// <summary>
    /// A character's whole rotation (<paramref name="leaning"/>, null: its yaw alone) turned further by its carrier's motion.
    /// </summary>
    static Quaternion? Turned(Quaternion? leaning, float yaw, Quaternion? turn) =>
        turn is { } by ? by * (leaning ?? Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw)) : leaning;

    /// <summary>
    /// How fast a floating body's height follows the surface (rad/s) and its damping ratio (near-critically damped so large waves don't overshoot
    /// into mid-air or sink the body deep underwater); the substep ceiling, the maximum lag from the surface (units), the gap in the waves'
    /// clock (game seconds) past which a body snaps to the surface at once, and the cap on tracked bodies.
    /// </summary>
    const float BobRate = 6.5f, BobDamping = 0.9f, BobStep = 0.02f, BobMaxLag = 2.5f, BobGap = 0.5f;
    const int BobKept = 256;

    /// <summary>
    /// Each floating body's drawn lift, its rate (units/s) and the waves' clock it was taken at (<see cref="WaveLift"/>).
    /// </summary>
    readonly Dictionary<CharacterId, (float Lift, float Rate, double Seconds)> _bobs = [];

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
        if (water is null || (surface == 0 && !_bobs.ContainsKey(c.Id))) return surface;

        double now = water.WaveSeconds;
        bool known = _bobs.TryGetValue(c.Id, out var bob);
        float elapsed = (float)(now - bob.Seconds);
        if (known && elapsed == 0) return bob.Lift;

        bob = known && elapsed > 0 && elapsed <= BobGap ? Bobbed(bob, surface, elapsed) : (surface, 0, now);
        bob.Seconds = now;
        if (surface == 0 && MathF.Abs(bob.Lift) < 0.05f && MathF.Abs(bob.Rate) < 0.5f)
        {
            _bobs.Remove(c.Id);
            return 0;
        }

        if (!known && _bobs.Count >= BobKept) ForgetBobs(now);
        _bobs[c.Id] = bob;
        return bob.Lift;
    }

    /// <summary>
    /// A body's lift and rate after <paramref name="elapsed"/> seconds of following <paramref name="surface"/> (substepped semi-implicit Euler,
    /// bounded within <see cref="BobMaxLag"/> of the surface so steep storm waves never dunk the swimmer deep under or launch them into the air).
    /// </summary>
    static (float Lift, float Rate, double Seconds) Bobbed((float Lift, float Rate, double Seconds) bob, float surface, float elapsed)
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

        return (lift, rate, bob.Seconds);
    }

    /// <summary>
    /// Drops the bodies not asked for within <see cref="BobGap"/> of <paramref name="now"/> (gone, or out of the water).
    /// </summary>
    void ForgetBobs(double now)
    {
        foreach (var (id, bob) in _bobs)
        {
            if (Math.Abs(now - bob.Seconds) > BobGap) _bobs.Remove(id);
        }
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
            if (CurrentOf(host.Session.CurrentSnapshot, c.CarriedBy) is not { } carrier) break;

            c = carrier;
        }

        return c;
    }

    /// <summary>
    /// Where the camera looks for <paramref name="c"/>: <see cref="Tracked"/>'s drawn position, with no carry offset (a carried body is looked at
    /// where its carrier stands).
    /// </summary>
    internal Vector3 TrackedPosition(CharacterSnapshot c) => DrawnPosition(Tracked(c));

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
        var (position, yaw, rotation, _) = DrawnPlace(host.Session.CurrentSnapshot, c, host.Session.SimulationAlpha);
        var turn = rotation is { } q ? Matrix4x4.CreateFromQuaternion(q) : Matrix4x4.CreateRotationY(yaw);

        return (position, turn);
    }

    /// <summary>
    /// The drawn facing of <paramref name="body"/>'s carrier between the last two snapshots (<paramref name="fallback"/> without it).
    /// </summary>
    float CarrierYaw(WorldSnapshot now, CharacterSnapshot body, float fallback, float alpha)
    {
        if (CurrentOf(now, body.CarriedBy) is not { } carrier) return fallback;

        return PreviousById.TryGetValue(carrier.Id, out var before)
            ? Interp.LerpAngle(CharacterPoseBlending.DrawnYaw(before), CharacterPoseBlending.DrawnYaw(carrier), alpha)
            : CharacterPoseBlending.DrawnYaw(carrier);
    }

    /// <summary>
    /// How procedural full-body IK treats <paramref name="c"/>: disabled in beds, cages, carried/held/anchored states and the editor; root slope
    /// alignment only while crawling or lying down; full leg and body IK otherwise.
    /// </summary>
    static CharacterIkMode IkModeOf(CharacterSnapshot c, CharacterAnchor? anchor, bool inEditor)
    {
        if (inEditor || c.InBed || c.Imprisoned || !c.CarriedBy.IsNone || c.Carry is not null || !c.HeldBy.IsNone || anchor is not null)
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
    /// The fill each slot's poses were blended ahead in (<see cref="BlendAhead"/>), by character slot.
    /// </summary>
    long[] _blendedAhead = [];

    /// <summary>
    /// The count of fills that blended poses ahead, which marks <see cref="_blendedAhead"/>.
    /// </summary>
    long _aheadFill;

    /// <summary>
    /// How many characters one render job blends the poses of, and from how many on it is done ahead at all.
    /// </summary>
    const int ChunkAhead = 32, AheadFrom = 256;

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
    internal HeldToolLooks HeldLooks => field ??= new(host);

    /// <summary>
    /// The looks without hats of the Hide hats setting.
    /// </summary>
    internal HiddenHatLooks HatLooks => field ??= new(host);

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
        float alpha = host.Session.SimulationAlpha;
        GatherPortraitKeys(host.ActiveCharacters);
        HatLooks.Begin();
        foreach (var c in current.Characters)
        {
            if (c.Appearance is null) continue;
            var (position, yaw, rotation, before) = DrawnPlace(current, c, alpha);
            var head = HeadPose(c, before, position, yaw, alpha);
            var poses = new CharacterPose[CharacterPoseBlending.DrawnLayerCount(before, c) + (head is null ? 0 : 1)];
            CharacterPoseBlending.BlendLayers(before, c, alpha, poses, SnapshotSeconds());
            if (head is { } turned) poses[^1] = turned;
            var bones = CharacterPoseBlending.BlendRagdoll(before is null || CharacterPoseBlending.Reanchored(before, c) ? null : before.Ragdoll,
                c.Ragdoll, alpha, ref CharacterPoseBlending.Slot(ref _ragdollsBySlot, c.Id.Slot),
                ref CharacterPoseBlending.Slot(ref _spareRagdollsBySlot, c.Id.Slot));
            var look = WorldLook(c, out var hatless);
            var anchor = AnchorOf(before, c, alpha);
            var instance = Drawn(c, look, position, yaw, poses, rotation, bones, host.Interiors.HiddenIndoors.Contains(c.Id), c.IsPlayer)
                with { Anchor = anchor, Ik = IkModeOf(c, anchor, inEditor: false) };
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
        if (christmas.Rider is { } rider && christmas.Has(ChristmasState.Sleigh) && CurrentOf(current, rider) is { } pilot)
            host.Gpu?.Markers?.Christmas?.AddGarru(list, pilot);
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
            Build = c.Build,
            Rotation = rotation,
            Blood = c.BloodAmounts,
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
            { Scale = c.Scale, Hidden = hidden, Build = c.Build, IsPlayer = c.IsPlayer };
        list.Distant.Add(instance);
        if (hatless is not null) HatLooks.ListHidden(list.Distant, in instance, hatless);
        if (heldPending is not null)
            list.Distant.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), heldPending, pos, CharacterPoseBlending.DrawnYaw(c), [])
                { Hidden = true, IsPlayer = c.IsPlayer });
    }

    /// <summary>
    /// Fills the list from the current and previous snapshots: in the editor only the character being edited, else every character in reach posed,
    /// interpolated by the simulation's alpha, and those beyond it in the distant list.
    /// </summary>
    void FillDrawListCore(CharacterDrawList list)
    {
        var current = host.Session.CurrentSnapshot;
        IndexPrevious();
        float alpha = host.Session.SimulationAlpha;
        // The character editor is a scene of its own (CharacterEditorHost): only the character being edited is posed and drawn.
        var editing = host.Player.CharacterEditor.EditorFocus?.Character;
        host.Player.PortraitBar.FullRateCharacters(_fullRate);
        // Beyond the renderer's reach a character needs its look and place only (to load it), not its poses or ragdoll; those go in the distant list,
        // made again only when the snapshot changes (CharacterDrawList.Distant). The editor's scene is listed whole every frame.
        var reachOf = editing is null && !host.Player.CharacterEditor.EditorOpen ? host.ActiveCharacters : null;
        var eye = host.Camera.Eye;
        bool distant = BeginDistant(list, current, reachOf);
        HatLooks.Begin();
        BlendAhead(current, reachOf, eye, alpha);
        foreach (var c in current.Characters)
        {
            (Vector3 Position, float Yaw, string? Clip)? inBar = null;
            if (c.Appearance is null || editing is { } edited && !EditorDraws(c.Id, edited, out inBar)) continue;
            // The snapshot's place: a tick's motion is well inside InReach's margin.
            if (reachOf is not null && !reachOf.InReach(EffectivePosition(c), eye, c.DrawDistanceScale) && !PortraitWanted(c.Id)
                    && c.Id != host.Sandbox.SandboxHero)
            {
                if (distant) AddDistant(list, c);
                continue;
            }
            AddCharacter(list, current, c, editing, reachOf, inBar, alpha);
        }
        if (editing is null)
        {
            AddGarru(list, current);
            host.Decapitation.AddHeads(list);
            host.CustomStartPreview.AddInstances(list, eye);
            if (host.Player.UiVisible && !host.Player.TitleOpen)
            {
                RecordLooks.AddInstances(list, eye);
                host.FactionDyePreview.AddInstances(list, eye);
            }
        }
        else if (host.Player.UiVisible && !host.Player.TitleOpen)
        {
            foreach (var slot in host.Player.CharacterEditor.Previews.GridPreviewSlots)
                list.Add(new CharacterInstance(slot.Key, slot.Look, eye, 0, []) { Hidden = true, IsPlayer = true });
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
    /// Lists character <paramref name="c"/> within reach: its place and poses between the ticks, the editor's and sandbox's overrides, its look,
    /// ragdoll and the hidden next looks.
    /// </summary>
    void AddCharacter(CharacterDrawList list, WorldSnapshot current, CharacterSnapshot c, CharacterId? editing, CharacterRenderer? reachOf,
        (Vector3 Position, float Yaw, string? Clip)? inBar, float alpha)
    {
        var (position, yaw, rotation, before) = DrawnPlace(current, c, alpha);
        // A character hidden indoors is not drawn (CharacterRenderer: as one out of reach) unless for its portrait: its poses are not read
        // either.
        bool posed = reachOf is null || !host.Interiors.HiddenIndoors.Contains(c.Id) || PortraitWanted(c.Id);
        var poses = LayerPoses(c, before, alpha, posed, posed ? HeadPose(c, before, position, yaw, alpha) : null);
        if (host.Player.CharacterEditor.EditorIdle(c.Id) is { } stance) poses = EditorStances.EditorStancePoses(c.Id, stance);
        // The animal the editor shows plays an idle drawn when it was shown, in real time (the world stands paused behind the editor).
        else if (host.Player.CharacterEditor.IsEditorAnimal(c.Id)) poses = EditorAnimalIdles.Poses(c.Id, c.RecordId, c.Appearance?.Race.StringId, poses);
        // The Meitou editor's bar (CharacterEditorHost): the shown character stands in it, the others sit on its seats.
        if (inBar is { } place)
        {
            (position, yaw, rotation) = (place.Position, place.Yaw, null);
            if (place.Clip is { } clip)
                poses = [new CharacterPose(clip, host.CharacterEditor.Bar.EditorClipTime(clip, (float)host.RealTime.Elapsed.TotalSeconds), 1)];
        }
        // The editor's stage stands the character upright, whatever it lies in or hangs from in the world (docs/characters.md "Preview").
        else if (editing is not null) rotation = null;
        if (c.Id == host.Sandbox.SandboxHero && host.Sandbox.SandboxPicker?.Pose() is { } forced)
            poses = forced;   // the sandbox drop-down loops a picked clip on the hero
        // Photo mode's Pose tab: drawn elsewhere, turned, in another pose or hidden (the simulation keeps it as it is).
        bool hidden = inBar is null && host.Interiors.HiddenIndoors.Contains(c.Id);
        PhotoPoses.PosedLook photoLook = default;
        bool photoPosed = inBar is null && posed && host.Photo is { Active: true } photo
            && photo.Poses.Drawn(c, ref position, ref yaw, ref poses, ref hidden, out photoLook);
        if (photoPosed && c.Carry is null) rotation = CharacterPoseBlending.Leaning(c, yaw);
        // The editor shows the character as it is dressed; elsewhere the Hide hats setting may leave its hat out.
        CharacterAppearance? hatless = null;
        var worn = editing is null ? WorldLook(c, out hatless) : c.DrawnLook()!;
        var held = HeldLooks.HeldLook(worn, c.HeldTool, out var heldPending);
        var look = host.Player.CharacterEditor.Previews.EditorPreview(c.Id, c.DrawnLook()) ?? held;
        if (editing is null) host.Decapitation.CutHead(c, look);
        var glide = host.Player.CharacterEditor.Previews.EditorBlend(c.Id);   // after the preview, which may just have swapped the look
        // A posed character plays its pose, not its ragdoll.
        var bones = !posed || photoPosed && host.Photo!.Poses.HasPose(c.Id) ? null
            : CharacterPoseBlending.BlendRagdoll(before is null || CharacterPoseBlending.Reanchored(before, c) ? null : before.Ragdoll,
                c.Ragdoll, alpha, ref CharacterPoseBlending.Slot(ref _ragdollsBySlot, c.Id.Slot),
                ref CharacterPoseBlending.Slot(ref _spareRagdollsBySlot, c.Id.Slot));
        bool fullRated = editing is not null || _fullRate.Contains(c.Id) || photoPosed && !hidden
            || c.Id == host.Sandbox.SandboxHero && host.Sandbox.SandboxPicker?.Current is not null;
        var anchor = AnchorOf(before, c, alpha);
        bool editorBarStanding = inBar is { Clip: null };
        var instance = Drawn(c, look, position, yaw, poses, rotation, bones, hidden, fullRated)
            with { Anchor = anchor, UnitMovement = c.InBed, Ik = IkModeOf(c, anchor, (editing is not null || inBar is not null) && !editorBarStanding) };
        if (photoLook.Weapon is { } weaponDrawn) instance = instance with { WeaponDrawn = weaponDrawn };
        if (photoLook.NoWeapon || photoLook.HeadPitch != 0)
            instance = instance with { WeaponsHidden = photoLook.NoWeapon, HeadPitch = photoLook.HeadPitch };
        if (glide is { } mixed) instance = instance with { BlendFrom = mixed.From, Blend = mixed.Blend };
        list.Add(instance);
        if (hatless is not null) HatLooks.ListHidden(list.Items, in instance, hatless);
        // The editor's next preview look, listed hidden so the renderer prepares it while the last one is still shown.
        if (host.Player.CharacterEditor.Previews.EditorPending(c.Id) is { } pending)
            list.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), pending, position, yaw, poses) { Hidden = true, IsPlayer = c.IsPlayer });
        else if (heldPending is not null)
            list.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), heldPending, position, yaw, poses) { Hidden = true, IsPlayer = c.IsPlayer });
    }

    /// <summary>
    /// Where character <paramref name="c"/> is drawn between the last tick and this one (on its carrier's shoulder when carried), and its last
    /// snapshot.
    /// </summary>
    (Vector3 Position, float Yaw, Quaternion? Rotation, CharacterSnapshot? Before) DrawnPlace(WorldSnapshot current, CharacterSnapshot c, float alpha)
    {
        PreviousById.TryGetValue(c.Id, out var before);
        if (c.Carry is null && c.DrawnPose is { } pose)
        {
            var (posePosition, poseRotation) = CharacterPoseBlending.MixDrawnPose(before?.DrawnPose, pose, alpha);
            return (posePosition, TownBuildings.YawOf(poseRotation), poseRotation, before);
        }

        var position = c.Position;
        float yaw = CharacterPoseBlending.DrawnYaw(c);
        if (before is not null && !CharacterPoseBlending.Reanchored(before, c))
        {
            position = Interp.Lerp(before.Position, c.Position, alpha);
            yaw = Interp.LerpAngle(CharacterPoseBlending.DrawnYaw(before), CharacterPoseBlending.DrawnYaw(c), alpha);
        }
        (position, var turn) = Afloat(c, position);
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
        return (position, yaw, rotation, before);
    }

    /// <summary>
    /// Blends a crowd's animation layers between the ticks on the render jobs before the list is filled one character after another
    /// (<see cref="LayerPoses"/> then takes them as they are). Only into an array kept from the last frame that still fits: the rest, few, are left
    /// to the fill.
    /// </summary>
    void BlendAhead(WorldSnapshot current, CharacterRenderer? reachOf, Vector3 eye, float alpha)
    {
        _aheadFill++;
        var characters = current.Characters;
        if (reachOf is null || characters.Count < AheadFrom) return;

        if (_blendedAhead.Length < _posesBySlot.Length) Array.Resize(ref _blendedAhead, _posesBySlot.Length);
        float seconds = SnapshotSeconds();
        RenderJobs.Each(characters.Count, ChunkAhead, AheadFrom, i =>
        {
            var c = characters[i];
            if (c.Appearance is not null && reachOf.InReach(EffectivePosition(c), eye, c.DrawDistanceScale)) BlendAhead(c, alpha, seconds);
        });
    }

    /// <summary>
    /// Blends one character's layers into its kept array when that fits, and marks it. A render job: writes the character's own slot alone.
    /// </summary>
    void BlendAhead(CharacterSnapshot c, float alpha, float seconds)
    {
        int slot = c.Id.Slot;
        if ((uint)slot >= (uint)_blendedAhead.Length || _posesBySlot[slot] is not { } kept) return;

        PreviousById.TryGetValue(c.Id, out var before);
        if (kept.Length != CharacterPoseBlending.DrawnLayerCount(before, c)) return;

        CharacterPoseBlending.BlendLayers(before, c, alpha, kept, seconds);
        _blendedAhead[slot] = _aheadFill;
    }

    /// <summary>
    /// The poses of <paramref name="c"/>'s animation layers between the ticks (none when it is not <paramref name="posed"/>), in its kept
    /// per-slot array.
    /// </summary>
    CharacterPose[] LayerPoses(CharacterSnapshot c, CharacterSnapshot? before, float alpha, bool posed, CharacterPose? head = null)
    {
        int slot = c.Id.Slot;
        if (posed && head is null && slot < _blendedAhead.Length && _blendedAhead[slot] == _aheadFill) return _posesBySlot[slot]!;

        int layers = !posed ? 0 : CharacterPoseBlending.DrawnLayerCount(before, c);
        int drawn = layers + (posed && head is not null ? 1 : 0);
        var poses = !posed
            ? []
            : CharacterPoseBlending.Slot(ref _posesBySlot, c.Id.Slot) is { } kept && kept.Length == drawn
                ? kept
                : _posesBySlot[c.Id.Slot] = new CharacterPose[drawn];

        // Between ticks the layers' clip times and weights move on from the last snapshot (BlendLayers).
        if (posed) CharacterPoseBlending.BlendLayers(before, c, alpha, poses, SnapshotSeconds());
        if (drawn > layers) poses[layers] = head!.Value;
        return poses;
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
