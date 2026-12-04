using System.Diagnostics;
using System.Numerics;
using Meitou.Game.Editor;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace Meitou.Game;

/// <summary>
/// The draw list from the snapshots, and markers for what has nothing to draw.
/// </summary>
sealed partial class GameHost
{
    #region Camera focus

    /// <summary>
    /// The free camera's eye this far above the ground under it keeps the last focus: the zones load again once it comes down.
    /// </summary>
    const float FocusCeiling = Data.World.KenshiCamera.FlightHeight;

    /// <summary>
    /// The window's aspect ratio, kept by the frame loop for <see cref="SendView"/>.
    /// </summary>
    internal float ViewAspect = 16f / 9;

    /// <summary>
    /// The settings' <c>npc range</c>, read once (reading settings.cfg every frame cost 0.09 ms), while no character renderer holds the slider's.
    /// </summary>
    float? _npcRange;

    /// <summary>
    /// The character draw distance: the renderer's slider, else the settings' <c>npc range</c> (read once).
    /// </summary>
    float NpcRange => ActiveCharacters?.DrawDistance ?? (_npcRange ??= GameplaySettings.NpcRange(Install));

    /// <summary>
    /// Tells the world the camera it is looked at through, every frame once the frame has placed the drawn camera (the update flag of
    /// <see cref="Meitou.Simulation.Bodies.MedicalTimeBudget"/>, the off-screen time and the sensing hooks,
    /// <see cref="Meitou.Simulation.Bodies.MedicalClock"/>): the follow camera's target on the character and the eye's ground clearance come after
    /// the rig's camera, whose pivot sits on the terrain, so a character on a bridge high above it fell outside the rig's view while drawn mid-screen
    /// and moved on twice the time (#1384).
    /// </summary>
    internal void SendView()
    {
        if (Battle.IsBattle || Duel.IsDuel) return;
        var (fieldOfView, aspect) = Camera.CullCone(ViewAspect);
        Session.World.Commands.Enqueue(new Simulation.Bodies.CameraViewCommand(Camera.Eye, Camera.Forward, fieldOfView, aspect,
            NpcRange) { Tick = Session.World.Tick });
    }

    /// <summary>
    /// Tells the world where the camera looks, when it has moved enough to matter (the zones follow it).
    /// </summary>
    internal void SendFocus(Vector3? at = null)
    {
        if (Duel.IsDuel) return;   // the duel's worlds keep the focus on its spot (DuelSetup), wherever the camera flies
        var current = Session.Camera.Current;
        if (at is null && _sentFocus && current.IsFree && current.Eye.Y - Session.Camera.EyeGroundAt(current.Eye.X, current.Eye.Z, current.Eye.Y) > FocusCeiling)
            return;
        var target = at ?? current.Target;   // the cinema's camera while it holds the view
        if (_sentFocus && Vector3.DistanceSquared(target, _lastFocus) < 50 * 50) return;
        Session.World.Commands.Enqueue(new FocusCommand(target) { Tick = Session.World.Tick });
        _lastFocus = target;
        _sentFocus = true;
    }

    /// <summary>
    /// Switches the loading pause for the frame (<see cref="WorldSession.LoadingPause"/>): on with its setting, except on the title and in the play
    /// benchmark, which have no original counterpart to hold.
    /// </summary>
    internal void UpdateLoadingPause() =>
        Session.LoadingPause = Config.LoadingPause && !TitleScreen.TitleVisible && GameOptions.PlayBench is null;

    #endregion

    #region Drawn pose

    /// <summary>
    /// A layer's clip time between two ticks: from the last tick's time towards this one's, by the shorter way round the clip, so a looping clip
    /// wrapping (forwards, or backwards for the combat footwork clips whose play speed is negative) keeps moving through its end instead of holding
    /// or sweeping the whole clip in one tick. Without the clip's length (0) a time that went back is shown as it is.
    /// </summary>
    internal static float LayerTime(in AnimationLayer old, in AnimationLayer layer, float alpha)
    {
        float delta = layer.Time - old.Time, length = layer.Length;
        if (length > 0)
        {
            if (delta > length * 0.5f) delta -= length;
            else if (delta < -length * 0.5f) delta += length;
        }
        else if (delta < 0) return layer.Time;
        return old.Time + delta * alpha;
    }

    /// <summary>
    /// How many layers <see cref="BlendLayers"/> draws between two ticks: the current ones and those of the last tick that are gone from this one.
    /// </summary>
    internal static int DrawnLayerCount(CharacterSnapshot? before, CharacterSnapshot c)
    {
        int count = c.Animations.Count;
        if (before is null || before.Animations.Count == 0) return count;

        ulong used = 0;
        for (int i = 0; i < count; i++) used |= MatchedBefore(before, c.Animations[i].Name, used, out int k) ? 1UL << k : 0;
        for (int k = 0; k < Math.Min(before.Animations.Count, 64); k++)
        {
            if ((used >> k & 1) == 0 && before.Animations[k].Weight > 0) count++;
        }

        return count;
    }

    /// <summary>
    /// Finds the first of the last tick's layers (of its first 64) named <paramref name="name"/> and not yet in <paramref name="used"/>; its index
    /// in <paramref name="index"/>, else the count searched.
    /// </summary>
    static bool MatchedBefore(CharacterSnapshot before, string name, ulong used, out int index)
    {
        for (index = 0; index < before.Animations.Count && index < 64; index++)
        {
            if ((used >> index & 1) == 0 && before.Animations[index].Name == name) return true;
        }

        return false;
    }

    /// <summary>
    /// The layers to draw between the last tick (<paramref name="before"/>) and this one (<paramref name="c"/>) at <paramref name="alpha"/>, into
    /// <paramref name="into"/> (<see cref="DrawnLayerCount"/> long). The simulation keeps each body half's weights at a total of 1, which the renderer
    /// relies on (it adds the layers up with no normalising, the rest of the weight being the binding pose), so the whole weight vector is interpolated:
    /// a layer that is new this tick fades in from 0 and one that is gone from this tick fades out to 0 (at its last tick's clip time), instead of the
    /// layer appearing for the whole span or vanishing at its start, which dropped the total for a frame and pulled the pose towards the binding one (a
    /// pop at each change of gait or action, plain in slow motion). A layer's clip time moves by the shorter way round its clip
    /// (<see cref="LayerTime"/>).
    /// </summary>
    internal static void BlendLayers(CharacterSnapshot? before, CharacterSnapshot c, float alpha, CharacterPose[] into)
    {
        int count = c.Animations.Count;
        if (before is null || before.Animations.Count == 0)
        {
            for (int i = 0; i < count; i++) into[i] = new CharacterPose(c.Animations[i].Name, c.Animations[i].Time, c.Animations[i].Weight);
            return;
        }

        int paired = Math.Min(before.Animations.Count, 64);
        Span<int> anchors = stackalloc int[paired];
        Span<int> current = stackalloc int[count];
        ulong used = PairLayers(before, c, current, anchors);

        int put = 0;
        PutGone(before, used, anchors, -1, alpha, into, ref put);
        for (int i = 0; i < count; i++)
        {
            var layer = c.Animations[i];
            if (current[i] >= 0)
            {
                var old = before.Animations[current[i]];
                into[put++] = new CharacterPose(layer.Name, LayerTime(old, layer, alpha), old.Weight + (layer.Weight - old.Weight) * alpha);
            }
            else
            {
                into[put++] = new CharacterPose(layer.Name, layer.Time, layer.Weight * alpha);
            }

            PutGone(before, used, anchors, i, alpha, into, ref put);
        }
    }

    /// <summary>
    /// Pairs each current layer with the last tick's layer of its name (<paramref name="current"/>: its index there, or -1) and gives each of the last
    /// tick's layers its anchor (<paramref name="anchors"/>: the current layer it follows, -1 before the first); returns the paired last-tick layers as
    /// bits.
    /// </summary>
    static ulong PairLayers(CharacterSnapshot before, CharacterSnapshot c, Span<int> current, Span<int> anchors)
    {
        ulong used = 0;
        int last = -1;
        anchors.Fill(-1);
        for (int i = 0; i < current.Length; i++)
        {
            current[i] = MatchedBefore(before, c.Animations[i].Name, used, out int k) ? k : -1;
            if (current[i] >= 0) used |= 1UL << k;
        }

        // The gone layers keep their place in the order (the renderer adds rotations in order): after the current layer paired with the last tick's
        // layer before them.
        for (int k = 0; k < anchors.Length; k++)
        {
            anchors[k] = last;
            if ((used >> k & 1) != 0) last = current.IndexOf(k);
        }

        return used;
    }

    /// <summary>
    /// The last tick's layers that are gone from this tick and whose place is after the current layer <paramref name="anchor"/> (-1: before the
    /// first), fading out.
    /// </summary>
    static void PutGone(CharacterSnapshot before, ulong used, ReadOnlySpan<int> anchors, int anchor, float alpha, CharacterPose[] into, ref int put)
    {
        for (int k = 0; k < anchors.Length && put < into.Length; k++)
        {
            var old = before.Animations[k];
            if ((used >> k & 1) != 0 || anchors[k] != anchor || old.Weight <= 0) continue;

            into[put++] = new CharacterPose(old.Name, old.Time, old.Weight * (1 - alpha));
        }
    }

    /// <summary>
    /// The facing a character is drawn at: its drawn body's, which follows the facing at a limited rate (<see cref="CharacterSnapshot.DrawYaw"/>).
    /// </summary>
    static float DrawnYaw(CharacterSnapshot c) => float.IsNaN(c.DrawYaw) ? c.Yaw : c.DrawYaw;

    /// <summary>
    /// Indexes the previous snapshot's characters by id (<see cref="PreviousById"/>), once per snapshot.
    /// </summary>
    internal void IndexPrevious()
    {
        var previous = Session.PreviousSnapshot;
        if (ReferenceEquals(IndexedFor, previous)) return;
        PreviousById.Clear();
        foreach (var c in previous.Characters) PreviousById[c.Id] = c;
        IndexedFor = previous;
    }

    /// <summary>
    /// Where a character is drawn: between the last two snapshots, by the simulation's alpha (a carried body on its carrier's left shoulder).
    /// </summary>
    internal Vector3 DrawnPosition(CharacterSnapshot c)
    {
        IndexPrevious();
        var at = PreviousById.TryGetValue(c.Id, out var before)
            ? Simulation.Session.Interp.Lerp(before.Position, c.Position, Session.SimulationAlpha)
            : c.Position;
        return at + (c.Carry is { } carry
            ? MixCarry(before?.Carry, carry, Session.SimulationAlpha).World(Vector3.Zero, c.Yaw).Position
            : Vector3.Zero);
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
            CharacterSnapshot? carrier = null;
            foreach (var k in Session.CurrentSnapshot.Characters)
            {
                if (k.Id != c.CarriedBy) continue;

                carrier = k;
                break;
            }

            if (carrier is null) break;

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
    /// Switches the camera leash for the frame: on with its setting, except while <paramref name="held"/> (a flight or the cinematic camera has
    /// the view), on the title, in photo mode and in the play benchmark (its script pans far from the squad).
    /// </summary>
    internal void UpdateCameraLeash(bool held)
    {
        var leash = Session.Camera.Leash;
        leash.Anchors ??= LeashAnchors;
        leash.Enabled = Config.CameraLeash && !held && !TitleScreen.TitleVisible && Session.Camera.Free.Photo is null
            && GameOptions.PlayBench is null;
    }

    /// <summary>
    /// The camera leash's anchors: every one of the player's characters where the camera would track it (a carried one at its carrier).
    /// </summary>
    IReadOnlyList<Vector3> LeashAnchors()
    {
        var anchors = new List<Vector3>();
        foreach (var c in Session.CurrentSnapshot.Characters)
            if (c.IsPlayer) anchors.Add(Tracked(c).Position);

        return anchors;
    }

    /// <summary>
    /// The drawn facing of <paramref name="body"/>'s carrier between the last two snapshots (<paramref name="fallback"/> without it).
    /// </summary>
    float CarrierYaw(WorldSnapshot now, CharacterSnapshot body, float fallback, float alpha)
    {
        foreach (var k in now.Characters)
        {
            if (k.Id != body.CarriedBy) continue;
            return PreviousById.TryGetValue(k.Id, out var before)
                ? Simulation.Session.Interp.LerpAngle(DrawnYaw(before), DrawnYaw(k), alpha) : DrawnYaw(k);
        }
        return fallback;
    }

    /// <summary>
    /// A carried body's attach between two ticks (the carrier's pose moves on between them): offset and turn interpolated, so the body does not step
    /// at the tick rate.
    /// </summary>
    static Simulation.Carrying.CarryAttach MixCarry(Simulation.Carrying.CarryAttach? before, Simulation.Carrying.CarryAttach now, float alpha) =>
        before is { } b
            ? new(Vector3.Lerp(b.Offset, now.Offset, alpha), Quaternion.Slerp(b.Rotation, now.Rotation, alpha)) { OnBone = MixOnBone(b, now, alpha) }
            : now;

    /// <summary>
    /// The same for the attach in the bone's frame; the newer one where the older has none.
    /// </summary>
    static Simulation.Carrying.CarryOnBone? MixOnBone(Simulation.Carrying.CarryAttach before, Simulation.Carrying.CarryAttach now, float alpha) =>
        before.OnBone is { } b && now.OnBone is { } n
            ? new(Vector3.Lerp(b.Offset, n.Offset, alpha), Quaternion.Slerp(b.Rotation, n.Rotation, alpha))
            : now.OnBone;

    /// <summary>
    /// The bone <paramref name="c"/> is drawn on (<see cref="CharacterInstance.Anchor"/>): a carried body's carrier's attach bone as the renderer
    /// poses it, so the body follows the drawn shoulder between the ticks (none when the simulation had no skeleton for the carrier); else the one a
    /// code mod gave it (<see cref="CharacterSnapshot.Anchor"/>). Null: none.
    /// </summary>
    CharacterAnchor? AnchorOf(CharacterSnapshot? before, CharacterSnapshot c, float alpha)
    {
        if (c.Carry is { } carry)
        {
            return MixCarry(before?.Carry, carry, alpha).OnBone is { } on
                ? new CharacterAnchor(DrawKey(c.CarriedBy), Simulation.Carrying.CarrySystem.AttachBone, on.Offset, on.Rotation)
                : null;
        }

        if (c.Anchor is not { } anchor || anchor.Carrier == c.Id || anchor.Carrier.IsNone) return null;

        return new CharacterAnchor(DrawKey(anchor.Carrier), anchor.Bone, anchor.Offset, anchor.Rotation);
    }

    /// <summary>
    /// A carried body has its carrier's position; it is drawn at <see cref="CharacterSnapshot.Carry"/> from it, where its ragdoll is posed too.
    /// </summary>
    internal static Vector3 CarriedOffset(CharacterSnapshot c, float yaw) => c.Carry is { } carry
        ? carry.World(Vector3.Zero, yaw).Position : Vector3.Zero;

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
    /// The snapshot the distant list was made from (<see cref="AddDistant"/>), its tick and the world.
    /// </summary>
    internal (WorldSnapshot?, long, int) DistantFor;

    // By character slot, what the draw list hands the renderer, refilled every frame instead of made anew (the renderer reads them only in that
    // frame's update): the poses, the stuck bolts and the ragdoll between ticks.
    /// <summary>
    /// The poses by character slot.
    /// </summary>
    CharacterPose[]?[] _posesBySlot = [];
    /// <summary>
    /// The stuck bolts by character slot (<see cref="_posesBySlot"/>).
    /// </summary>
    internal StuckBoltMesh[]?[] BoltsBySlot = [];
    /// <summary>
    /// The ragdoll between ticks by character slot, in two alternating arrays, so a blended one is a new object to the renderer each frame (it poses
    /// a ragdoll again only for other bones).
    /// </summary>
    Data.Characters.BonePose?[] _ragdollsBySlot = [], _spareRagdollsBySlot = [];

    /// <summary>
    /// The edited character's idle stances, cross-faded.
    /// </summary>
    EditorStances EditorStances => field ??= new(this);

    /// <summary>
    /// The idle of the animal the editor shows, drawn when it is shown.
    /// </summary>
    EditorAnimalIdles EditorAnimalIdles => field ??= new(this);

    /// <summary>
    /// The looks with the tool an operator holds.
    /// </summary>
    internal HeldToolLooks HeldLooks => field ??= new(this);

    /// <summary>
    /// The looks without hats of the Hide hats setting.
    /// </summary>
    internal HiddenHatLooks HatLooks => field ??= new(this);

    /// <summary>
    /// The looks of the CHARACTER records whose portraits code mods show.
    /// </summary>
    RecordPortraitLooks RecordLooks => field ??= new(this);

    /// <summary>
    /// Whether this frame's portrait requests name the character, so it is posed however far.
    /// </summary>
    internal bool PortraitWanted(CharacterId id) => _portraitKeys.Contains(DrawKey(id));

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
        var current = Session.CurrentSnapshot;
        IndexPrevious();
        float alpha = Session.SimulationAlpha;
        GatherPortraitKeys(Gpu.Characters);
        HatLooks.Begin();
        foreach (var c in current.Characters)
        {
            if (c.Appearance is null) continue;
            var position = c.Position;
            float yaw = DrawnYaw(c);
            CharacterSnapshot? before = null;
            if (PreviousById.TryGetValue(c.Id, out var found))
            {
                before = found;
                if (!Reanchored(found, c))
                {
                    position = Simulation.Session.Interp.Lerp(found.Position, c.Position, alpha);
                    yaw = Simulation.Session.Interp.LerpAngle(DrawnYaw(found), DrawnYaw(c), alpha);
                }
            }
            Quaternion? rotation = null;
            if (c.Carry is { } carry)
            {
                yaw = CarrierYaw(current, c, yaw, alpha);
                (position, rotation) = MixCarry(before?.Carry, carry, alpha).World(position, yaw);
            }
            else
            {
                rotation = Leaning(c, yaw);
            }
            var head = HeadPose(c, before, position, yaw, alpha);
            var poses = new CharacterPose[DrawnLayerCount(before, c) + (head is null ? 0 : 1)];
            BlendLayers(before, c, alpha, poses);
            if (head is { } turned) poses[^1] = turned;
            var bones = Blend(before is null || Reanchored(before, c) ? null : before.Ragdoll, c.Ragdoll, alpha,
                ref Slot(ref _ragdollsBySlot, c.Id.Slot), ref Slot(ref _spareRagdollsBySlot, c.Id.Slot));
            var look = HatLooks.WorldLook(c, out var hatless);
            var instance = Drawn(c, look, position, yaw, poses, rotation, bones, Interiors.HiddenIndoors.Contains(c.Id), c.IsPlayer)
                with { Anchor = AnchorOf(before, c, alpha) };
            list.Add(instance);
            if (hatless is not null) HatLooks.ListHidden(list.Items, in instance, hatless);
        }
    }


    /// <summary>
    /// A character as the renderer is handed it, by both draw-list sources (<see cref="FillDrawListCore"/>, the interface-less <see
    /// cref="FillWorldDrawList"/> of the Metal loop): everything the snapshot says of its look, so a field is added here once (the stuck bolts, the
    /// limb in an animal's mouth, the weapon stance, the build, the blood).
    /// </summary>
    CharacterInstance Drawn(CharacterSnapshot c, Data.Characters.CharacterAppearance look, Vector3 position, float yaw,
        IReadOnlyList<CharacterPose> poses, Quaternion? rotation, Data.Characters.BonePose? bones, bool hidden, bool fullRate) =>
        new(DrawKey(c.Id), look, position, yaw, poses)
        {
            WeaponDrawn = c.WeaponDrawn,
            RangedDrawn = c.RangedDrawn,
            BackDrawn = c.BackDrawn,
            Shots = c.CrossbowShots,
            Bolts = Debris.BoltsOf(c),
            Mouth = Debris.MouthOf(c),
            BoneMeshes = c.BoneMeshes,
            Scale = c.Scale,
            DrawDistanceScale = c.DrawDistanceScale,
            Hidden = hidden,
            FullRateAnimation = fullRate,
            Bones = bones,
            Build = c.Build,
            Rotation = rotation,
            Blood = c.BloodAmounts,
        };

    /// <summary>
    /// A character's key in the draw list: stable while it exists, new for every world (the renderer keeps its poses by it).
    /// </summary>
    internal long DrawKey(CharacterId id) => (((long)id.Slot << 32 | (uint)id.Generation) + 1) | (long)Saves.WorldEpoch << 56;

    /// <summary>
    /// The portraits for the renderer to draw this frame: the squad bar's and the squads screen's members, the character trading window's rows, the
    /// code mods' live portraits and the conversation's two in their cells (docs/character-renderer.md "Portraits").
    /// </summary>
    void FillPortraits()
    {
        if (Gpu.Characters is not { } characters) return;
        characters.PortraitRequests.Clear();
        if (Player.TitleOpen) return;

        // The serial turns each portrait's camera. Under the loading warm-up the interface is hidden, but the portraits are drawn all the same: their
        // pipelines (the studio's took 3 + 10 s with a cold driver cache, #1857) are made under the cover, and the bar shows them when it lifts.
        if (Player.UiVisible || Transitions.Warming)
        {
            var members = Player.PortraitBar.PortraitMembers();
            for (int i = 0; i < members.Count; i++)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(members[i].Id), i, members[i].PortraitSerial));
            foreach (var (id, cell) in Player.TradeWindows.CharacterTradePortraits())
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(id), cell, Player.PortraitBar.PortraitSerial(id)));
            foreach (var (id, cell) in Player.RecordPortraits.Live)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(id), cell, Player.PortraitBar.PortraitSerial(id)));
            RecordLooks.AddRequests(characters);
        }
        if (Player.PortraitBar.DialoguePortraitCharacters() is var (npc, talker))
        {
            if (!npc.IsNone)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(npc), PortraitBar.DialogueNpcCell,
                    Player.PortraitBar.PortraitSerial(npc)));
            if (!talker.IsNone)
                characters.PortraitRequests.Add(new PortraitRequest(PortraitKey(talker), PortraitBar.DialoguePlayerCell,
                    Player.PortraitBar.PortraitSerial(talker)));
        }
    }

    /// <summary>
    /// The draw key a character's portrait is drawn from: its own, or its hatless instance's (Hide hats, portraits only).
    /// </summary>
    internal long PortraitKey(CharacterId id) => HatLooks.PortraitKey(DrawKey(id));

    /// <summary>
    /// A character beyond reach into the distant list: its look (with its tool), its snapshot place, and what loading and the kept textures read.
    /// </summary>
    void AddDistant(CharacterDrawList list, CharacterSnapshot c)
    {
        var look = HeldLooks.HeldLook(HatLooks.WorldLook(c, out var hatless), c.HeldTool, out var heldPending);
        Decapitation.CutHead(c, look);
        bool hidden = Interiors.HiddenIndoors.Contains(c.Id);
        var instance = new CharacterInstance(DrawKey(c.Id), look, c.Position, DrawnYaw(c), []) { Scale = c.Scale, Hidden = hidden, Build = c.Build };
        list.Distant.Add(instance);
        if (hatless is not null) HatLooks.ListHidden(list.Distant, in instance, hatless);
        if (heldPending is not null)
            list.Distant.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), heldPending, c.Position, DrawnYaw(c), []) { Hidden = true });
    }

    /// <summary>
    /// <paramref name="slots"/>[<paramref name="slot"/>], the array grown to hold it.
    /// </summary>
    internal static ref T? Slot<T>(ref T?[] slots, int slot) where T : class
    {
        if (slot >= slots.Length) Array.Resize(ref slots, Math.Max(slot + 1, slots.Length * 2));
        return ref slots[slot];
    }

    /// <summary>
    /// Fills the list from the current and previous snapshots: in the editor only the character being edited, else every character in reach posed,
    /// interpolated by the simulation's alpha, and those beyond it in the distant list.
    /// </summary>
    void FillDrawListCore(CharacterDrawList list)
    {
        var current = Session.CurrentSnapshot;
        IndexPrevious();
        float alpha = Session.SimulationAlpha;
        // The character editor is a scene of its own (CharacterEditorHost): only the character being edited is posed and drawn.
        var editing = Player.CharacterEditor.EditorFocus?.Character;
        Player.PortraitBar.FullRateCharacters(_fullRate);
        // Beyond the renderer's reach a character needs its look and place only (to load it), not its poses or ragdoll; those go in the distant list,
        // made again only when the snapshot changes (CharacterDrawList.Distant). The editor's scene is listed whole every frame.
        var reachOf = editing is null && !Player.CharacterEditor.EditorOpen ? Gpu.Characters : null;
        var eye = Camera.Eye;
        bool distant = BeginDistant(list, current, reachOf);
        HatLooks.Begin();
        foreach (var c in current.Characters)
        {
            var inBar = editing is { } shown ? CharacterEditor.Bar.EditorBarPlace(c.Id, shown) : null;
            if (c.Appearance is null || editing is { } edited && c.Id != edited && inBar is null) continue;
            // The snapshot's place: a tick's motion is well inside InReach's margin.
            if (reachOf is not null && !reachOf.InReach(c.Position, eye, c.DrawDistanceScale) && !PortraitWanted(c.Id)
                    && c.Id != Sandbox.SandboxHero)
            {
                if (distant) AddDistant(list, c);
                continue;
            }
            AddCharacter(list, current, c, editing, reachOf, inBar, alpha);
        }
        if (editing is null)
        {
            Decapitation.AddHeads(list);
            if (Player.UiVisible && !Player.TitleOpen) RecordLooks.AddInstances(list, eye);
        }
        else
        {
            CharacterEditor.Bar.AddEditorCrowd(list);
        }
    }

    /// <summary>
    /// The portrait requests' keys, and the distant list begun again when the snapshot changed (or emptied when everything is posed); whether
    /// this frame lists the distant characters.
    /// </summary>
    bool BeginDistant(CharacterDrawList list, WorldSnapshot current, CharacterRenderer? reachOf)
    {
        GatherPortraitKeys(reachOf);
        var distantKey = (current, current.Tick, worldEpoch: Saves.WorldEpoch);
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
        bool posed = reachOf is null || !Interiors.HiddenIndoors.Contains(c.Id) || PortraitWanted(c.Id);
        var poses = LayerPoses(c, before, alpha, posed, posed ? HeadPose(c, before, position, yaw, alpha) : null);
        if (Player.CharacterEditor.EditorIdle(c.Id) is { } stance) poses = EditorStances.EditorStancePoses(c.Id, stance);
        // The animal the editor shows plays an idle drawn when it was shown, in real time (the world stands paused behind the editor).
        else if (Player.CharacterEditor.IsEditorAnimal(c.Id)) poses = EditorAnimalIdles.Poses(c.Id, c.RecordId, poses);
        // The Meitou editor's bar (CharacterEditorHost): the shown character stands in it, the others sit on its seats.
        if (inBar is { } place)
        {
            (position, yaw, rotation) = (place.Position, place.Yaw, null);
            if (place.Clip is { } clip)
                poses = [new CharacterPose(clip, CharacterEditor.Bar.EditorClipTime(clip, (float)RealTime.Elapsed.TotalSeconds), 1)];
        }
        if (c.Id == Sandbox.SandboxHero && Sandbox.SandboxPicker?.Pose() is { } forced)
            poses = forced;   // the sandbox drop-down loops a picked clip on the hero
        // Photo mode's Pose tab: drawn elsewhere, turned, in another pose or hidden (the simulation keeps it as it is).
        bool hidden = inBar is null && Interiors.HiddenIndoors.Contains(c.Id);
        Host.Photo.PhotoPoses.PosedLook photoLook = default;
        bool photoPosed = inBar is null && posed && Photo is { Active: true } photo
            && photo.Poses.Drawn(c, ref position, ref yaw, ref poses, ref hidden, out photoLook);
        if (photoPosed && c.Carry is null) rotation = Leaning(c, yaw);
        // The editor shows the character as it is dressed; elsewhere the Hide hats setting may leave its hat out.
        Data.Characters.CharacterAppearance? hatless = null;
        var worn = editing is null ? HatLooks.WorldLook(c, out hatless) : c.Appearance!;
        var held = HeldLooks.HeldLook(worn, c.HeldTool, out var heldPending);
        var look = Player.CharacterEditor.Previews.EditorPreview(c.Id, c.Appearance) ?? held;
        if (editing is null) Decapitation.CutHead(c, look);
        var glide = Player.CharacterEditor.Previews.EditorBlend(c.Id);   // after the preview, which may just have swapped the look
        // A posed character plays its pose, not its ragdoll.
        var bones = !posed || photoPosed && Photo!.Poses.HasPose(c.Id) ? null
            : Blend(before is null || Reanchored(before, c) ? null : before.Ragdoll, c.Ragdoll, alpha, ref Slot(ref _ragdollsBySlot, c.Id.Slot),
            ref Slot(ref _spareRagdollsBySlot, c.Id.Slot));
        bool fullRated = editing is not null || _fullRate.Contains(c.Id) || photoPosed && !hidden
            || c.Id == Sandbox.SandboxHero && Sandbox.SandboxPicker?.Current is not null;
        var instance = Drawn(c, look, position, yaw, poses, rotation, bones, hidden, fullRated)
            with { Anchor = AnchorOf(before, c, alpha), UnitMovement = c.InBed };
        if (photoLook.Weapon is { } weaponDrawn) instance = instance with { WeaponDrawn = weaponDrawn };
        if (photoLook.NoWeapon || photoLook.HeadPitch != 0) instance = instance with { WeaponsHidden = photoLook.NoWeapon, HeadPitch = photoLook.HeadPitch };
        if (glide is { } mixed) instance = instance with { BlendFrom = mixed.From, Blend = mixed.Blend };
        list.Add(instance);
        if (hatless is not null) HatLooks.ListHidden(list.Items, in instance, hatless);
        // The editor's next preview look, listed hidden so the renderer prepares it while the last one is still shown.
        if (Player.CharacterEditor.Previews.EditorPending(c.Id) is { } pending)
            list.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), pending, position, yaw, poses) { Hidden = true });
        else if (heldPending is not null)
            list.Add(new CharacterInstance(DrawKey(c.Id) ^ (1L << 55), heldPending, position, yaw, poses) { Hidden = true });
    }

    /// <summary>
    /// Where character <paramref name="c"/> is drawn between the last tick and this one (on its carrier's shoulder when carried), and its last
    /// snapshot.
    /// </summary>
    (Vector3 Position, float Yaw, Quaternion? Rotation, CharacterSnapshot? Before) DrawnPlace(WorldSnapshot current, CharacterSnapshot c, float alpha)
    {
        var position = c.Position;
        float yaw = DrawnYaw(c);
        CharacterSnapshot? before = null;
        if (PreviousById.TryGetValue(c.Id, out var found))
        {
            before = found;
            if (!Reanchored(found, c))
            {
                position = Simulation.Session.Interp.Lerp(found.Position, c.Position, alpha);
                yaw = Simulation.Session.Interp.LerpAngle(DrawnYaw(found), DrawnYaw(c), alpha);
            }
        }
        Quaternion? rotation = null;
        if (c.Carry is { } carry)
        {
            // The body hangs on its carrier's drawn shoulder: the carrier's drawn facing (it turns at a limited rate), not the simulation's.
            yaw = CarrierYaw(current, c, yaw, alpha);
            (position, rotation) = MixCarry(before?.Carry, carry, alpha).World(position, yaw);
        }
        else
        {
            rotation = Leaning(c, yaw);
        }
        return (position, yaw, rotation, before);
    }

    /// <summary>
    /// The whole rotation of a sleeper whose bed leans (<see cref="CharacterSnapshot.Lean"/>): its drawn yaw, then the bed's lean. Null: it is
    /// turned by the yaw only.
    /// </summary>
    static Quaternion? Leaning(CharacterSnapshot c, float yaw) =>
        c.Lean is { } lean ? lean * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) : null;

    /// <summary>
    /// The poses of <paramref name="c"/>'s animation layers between the ticks (none when it is not <paramref name="posed"/>), in its kept
    /// per-slot array.
    /// </summary>
    CharacterPose[] LayerPoses(CharacterSnapshot c, CharacterSnapshot? before, float alpha, bool posed, CharacterPose? head = null)
    {
        int layers = !posed ? 0 : DrawnLayerCount(before, c);
        int drawn = layers + (posed && head is not null ? 1 : 0);
        var poses = !posed
            ? []
            : Slot(ref _posesBySlot, c.Id.Slot) is { } kept && kept.Length == drawn
                ? kept
                : _posesBySlot[c.Id.Slot] = new CharacterPose[drawn];

        // Between ticks the layers' clip times and weights move on from the last snapshot (BlendLayers).
        if (posed) BlendLayers(before, c, alpha, poses);
        if (drawn > layers) poses[layers] = head!.Value;
        return poses;
    }

    /// <summary>
    /// The drawn head turning (<see cref="HeadTurning"/>), kept per character slot.
    /// </summary>
    readonly HeadTurning _headTurning = new();

    /// <summary>
    /// The head layer of a person drawn at <paramref name="position"/> facing <paramref name="yaw"/> between the ticks (docs/animation.md "Head
    /// turning"): toward the point its task looks at, between the last two snapshots' points; released (fading out) while it is down, carried or in a
    /// ragdoll, and, with the Fixes option, once nothing is looked at. Null when none.
    /// </summary>
    CharacterPose? HeadPose(CharacterSnapshot c, CharacterSnapshot? before, Vector3 position, float yaw, float alpha)
    {
        if (c.Appearance is not { Animal: null }) return null;
        Vector3? at = c.LookAt is { } now ? before?.LookAt is { } then ? Vector3.Lerp(then, now, alpha) : now : null;
        bool released = c.Down || !c.CarriedBy.IsNone || c.Ragdoll is not null || Config.FixHeadTurnBack && at is null;
        double clock = Session.Clock.GameSeconds + alpha * Session.Simulation.TickSeconds;
        return _headTurning.Pose(c, at, position, yaw, clock, PopData?.Bodies.Constants.AnimationBlendRate ?? 4, released);
    }

    #endregion

    #region Ragdoll poses

    /// <summary>
    /// Whether the character's place changed meaning between the two ticks: a whole ragdoll moves it to its root body the tick it starts and back
    /// onto the ground the tick it gets up (docs/game/ragdolls.md "Per frame"), and its pose is placed there. Such a tick is drawn where it ends, not
    /// between: from the last place, the body sank by its hip height into the ground for a frame (or hopped up as it rose).
    /// </summary>
    static bool Reanchored(CharacterSnapshot before, CharacterSnapshot now) =>
        (before.Ragdoll is null) != (now.Ragdoll is null) || before.Ragdoll is { Weight: >= 1 } && now.Ragdoll is { Weight: < 1 };

    /// <summary>
    /// A ragdoll's bones between the last two ticks: rotations by nlerp, root positions and the get-up weight linearly; a bone only in the newer one
    /// as it is. Written into <paramref name="kept"/> or <paramref name="spare"/>, the other than last time (made when missing or of another size). A
    /// frozen ragdoll's (the same bones in both) as it is.
    /// </summary>
    static Data.Characters.BonePose? Blend(Data.Characters.BonePose? from, Data.Characters.BonePose? to, float alpha,
        ref Data.Characters.BonePose? kept, ref Data.Characters.BonePose? spare)
    {
        if (to is null || from is null || ReferenceEquals(from, to) || from.Set.Length != to.Set.Length) return to;
        (kept, spare) = (spare, kept);
        if (kept is null || kept.Set.Length != to.Set.Length) kept = new Data.Characters.BonePose(to.Set.Length);
        var pose = kept;
        pose.Weight = from.Weight + (to.Weight - from.Weight) * alpha;
        for (int h = 0; h < to.Set.Length; h++)
        {
            pose.Set[h] = to.Set[h];
            if (!to.Set[h])
            {
                (pose.Rotation[h], pose.Position[h]) = (default, default);
                continue;
            }
            if (!from.Set[h])
            {
                (pose.Rotation[h], pose.Position[h]) = (to.Rotation[h], to.Position[h]);
                continue;
            }
            var b = to.Rotation[h];
            if (Quaternion.Dot(from.Rotation[h], b) < 0) b = -b;
            pose.Rotation[h] = Quaternion.Normalize(Quaternion.Lerp(from.Rotation[h], b, alpha));
            pose.Position[h] = Simulation.Session.Interp.Lerp(from.Position[h], to.Position[h], alpha);
        }
        return pose;
    }

    #endregion

    #region Markers

    /// <summary>
    /// Squares over the characters that have no drawing (a failed build, a world without looks), coloured by faction.
    /// </summary>
    internal void DrawMarkers(DebugOverlay overlay, int width, int height)
    {
        var view = Camera.View * Camera.Projection(width / (float)Math.Max(height, 1), Camera.Near, Camera.ViewDistance);
        var current = Session.CurrentSnapshot;
        foreach (var c in current.Characters)
        {
            // No look, or one the renderer could not build.
            if (c.Appearance is not null && Gpu.Characters?.AssetState(c.Appearance) != "FAILED") continue;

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
    #endregion

}