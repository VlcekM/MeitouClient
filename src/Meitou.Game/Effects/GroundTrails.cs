using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Audio;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Terrain;
using Meitou.Simulation;
using Meitou.Simulation.Session;
using static Meitou.Modding.FiniteVectors;

namespace Meitou.Game.Effects;

/// <summary>
/// The ground trails and real body-contact imprints (docs/render-terrain.md "Ground trails"): with the <c>trails</c> switch on, characters near what
/// the camera looks at press marks into soft ground from their posed capsules and meshes, read from the shown snapshots and the posed bodies only,
/// and human footfalls are raised for the blood prints even while trails are off. The mods' marks (<see cref="PressGround"/>) go by the same rules.
/// Display only: the simulation is not affected and nothing is saved.
/// </summary>
sealed class GroundTrails(GameHost host)
{
    #region Ground trails

    /// <summary>
    /// How far above the terrain a mark is still left: an ankle's height; higher is a floor or a roof.
    /// </summary>
    const float MarkAboveGround = 2.5f;

    /// <summary>
    /// The furrow of a crawling or sliding body: one every this many units, its length and width.
    /// </summary>
    const float DragStep = 1.2f, DragLength = 3, DragWidth = 3;

    /// <summary>
    /// The most marks a frame takes from the mods, all of them together (<see cref="PressGround"/>); the characters' are not counted.
    /// </summary>
    const int MaxModMarks = 256;

    /// <summary>
    /// The longest and widest mark a mod makes (units), half the fine image's side: the image repeats, and a larger mark could lie over itself.
    /// </summary>
    const float MaxModMark = TerrainTrailRenderer.Side * TerrainTrailRenderer.FineTexel / 2;

    /// <summary>
    /// The marks the mods made since the last <see cref="UpdateTrails"/>.
    /// </summary>
    int _modMarks;

    /// <summary>
    /// The GPU context the trail renderer is made on once trails are first drawn; null before the GPU is up.
    /// </summary>
    IGpuContext? _trailContext;

    /// <summary>
    /// How soft each ground layer is, made on the first mark that needs it.
    /// </summary>
    GroundSoftness? _groundSoftness;

    /// <summary>
    /// The epoch of the world the trails were last pressed in; a new world clears them.
    /// </summary>
    long _trailsFor;

    /// <summary>
    /// The count of frames the trails were updated in, which tells a walker seen last frame from one that was not.
    /// </summary>
    int _trailFrame;

    /// <summary>
    /// The timestamp of the last trail update; 0 before the first.
    /// </summary>
    long _trailLast;

    /// <summary>
    /// The real seconds since the last frame the trails were updated (0 on the first), for the capsule speeds.
    /// </summary>
    float _trailDt;

    /// <summary>
    /// Each marking character's last frame, by draw key.
    /// </summary>
    readonly Dictionary<long, Walker> _walkers = [];

    /// <summary>
    /// The characters near the camera's target this frame, the first <see cref="_nearCount"/> of them; the rest are kept for their buffers.
    /// </summary>
    readonly List<NearWalker> _near = [];

    /// <summary>
    /// How many of <see cref="_near"/> are this frame's.
    /// </summary>
    int _nearCount;

    /// <summary>
    /// The ground's heights this frame, for the render jobs.
    /// </summary>
    HeightSnapshot _heights;

    /// <summary>
    /// <see cref="ReadWalker"/> as the jobs' delegate, made once.
    /// </summary>
    Action<int>? _readWalker;

    /// <summary>
    /// How many characters one render job reads, and from how many on the jobs are used at all.
    /// </summary>
    const int ChunkWalkers = 16, JobWalkers = 48;

    /// <summary>
    /// A mark a character makes this frame: where it is pressed, its shape, and, for a human's footfall, the limb.
    /// </summary>
    readonly record struct Mark(Vector3 At, TrailStamp Stamp, Limb Limb = default);

    /// <summary>
    /// A character near the camera's target, its posed capsules' contacts with the ground this frame and the marks they make.
    /// </summary>
    sealed class NearWalker
    {
        /// <summary>
        /// The character.
        /// </summary>
        public CharacterSnapshot Character = null!;

        /// <summary>
        /// Its draw key.
        /// </summary>
        public long Key;

        /// <summary>
        /// Where its body is shown.
        /// </summary>
        public Vector3 Body;

        /// <summary>
        /// Whether it stands or walks (an animal too): no part of it ploughs.
        /// </summary>
        public bool Upright;

        /// <summary>
        /// Its last frame.
        /// </summary>
        public Walker Last = null!;

        /// <summary>
        /// The marks it makes this frame, in order.
        /// </summary>
        public readonly List<Mark> Marks = [];

        /// <summary>
        /// Makes this the entry of <paramref name="character"/>, shown at <paramref name="body"/>, whose last frame is <paramref name="last"/>.
        /// </summary>
        public void Set(CharacterSnapshot character, long key, Vector3 body, Walker last)
        {
            (Character, Key, Body, Last) = (character, key, body, last);
            Marks.Clear();
            Upright = !(character.Down || character.StayingLow || character.Ragdoll is not null || character.Body is { Crawling: true });
        }
    }

    /// <summary>
    /// A character's last frame: where its body was, its capsules' contacts (<see cref="BodyContact"/>) and the way walked since the last fallback mark.
    /// </summary>
    sealed class Walker
    {
        /// <summary>
        /// Where its body was.
        /// </summary>
        public Vector3 Body;

        /// <summary>
        /// The way walked since the last furrow mark.
        /// </summary>
        public float Walked;

        /// <summary>
        /// The trail frame it was last seen in; -1 before the first.
        /// </summary>
        public int Frame = -1;

        /// <summary>
        /// Its capsules' contacts, by capsule index.
        /// </summary>
        public Contact[]? Contacts;

        /// <summary>
        /// Its limbs' footfalls, by limb.
        /// </summary>
        public Limb[]? Limbs;

        /// <summary>
        /// The last prints: x, z, length.
        /// </summary>
        public Vector3[]? Recent;

        /// <summary>
        /// The count of prints noted, whose remainder is the next slot of <see cref="Recent"/>.
        /// </summary>
        public int RecentNext;
    }

    /// <summary>
    /// The GPU the trail renderer is made on (either backend's setup, once the GPU is up).
    /// </summary>
    internal void SetUpTrails(IGpuContext context) => _trailContext = context;

    /// <summary>
    /// Once a frame, before the world is drawn: the footfalls and the marks of the characters near what the camera looks at (the renderer's window
    /// is centred there). The footfalls are found with the <c>trails</c> switch on or while the blood prints want them (<see cref="Footfall"/>);
    /// the marks are pressed only with the switch on. Also called by the Metal loop, which has no trail renderer.
    /// </summary>
    internal void UpdateTrails()
    {
        _modMarks = 0;
        bool marks = TerrainTrails.Enabled && _trailContext is not null;
        bool prints = host.BloodDecals.WantsFootfalls;
        if ((!marks && !prints) || host.Scene.Database is not { } db)
        {
            host.Gpu.Characters?.ContactsRound = null;
            _walkers.Clear();
            return;
        }

        var trails = marks ? host.Gpu.Trails ??= new TerrainTrailRenderer(_trailContext!) : null;
        var ground = host.Sound.GroundSurfacesOf(db);
        if (_trailsFor != host.Session.Epoch)
        {
            _trailsFor = host.Session.Epoch;
            trails?.Clear();
            _walkers.Clear();
        }

        AdvanceTrailClock();
        host.Characters.IndexPrevious();
        MarkNearCharacters(trails, ground, marks);

        if (_trailFrame % 256 == 0)
            foreach (var (key, w) in _walkers)
                if (w.Frame != _trailFrame) _walkers.Remove(key);
    }

    /// <summary>
    /// Clears pressed ground trails and walker tracking (e.g. on replay seek/rewind).
    /// </summary>
    internal void Reset()
    {
        host.Gpu?.Trails?.Clear();
        _walkers.Clear();
    }

    /// <summary>
    /// A mod's mark in the ground under <paramref name="at"/> (<see cref="Modding.ModContext.PressGround"/>), made as a character's is
    /// (<see cref="Press"/>); false when it was not. The mods' frame comes after <see cref="UpdateTrails"/> and before the marks are drawn.
    /// </summary>
    internal bool PressGround(Vector3 at, Vector2 along, float length, float width, float depth, TrailKind kind)
    {
        if (!TerrainTrails.Enabled || host.Gpu is not { Trails: { } trails } || host.Scene.Database is not { } db) return false;
        if (_modMarks == MaxModMarks || !Markable(at, along, length, width, depth, kind)) return false;

        var stamp = new TrailStamp(new Vector2(at.X, at.Z), Vector2.Normalize(along), length, width, MathF.Min(depth, 1), kind);
        if (!Press(trails, host.Sound.GroundSurfacesOf(db), at, stamp)) return false;

        _modMarks++;
        return true;
    }

    /// <summary>
    /// Whether a mod's mark can be made at all: of a kind with a shape of its own (an imprint is a character's mesh), its values finite, its size and
    /// depth above 0 and the size within <see cref="MaxModMark"/>, in the trail renderer's reach.
    /// </summary>
    bool Markable(Vector3 at, Vector2 along, float length, float width, float depth, TrailKind kind) =>
        kind is TrailKind.Drag or TrailKind.Press or TrailKind.Plough
        && length is > 0 and <= MaxModMark && width is > 0 and <= MaxModMark && depth is > 0 and <= 1
        && Finite(at) && Finite(along)
        && along.LengthSquared() is var lenSq && float.IsFinite(lenSq) && lenSq > 1e-8f
        && !OutOfReach(at);

    /// <summary>
    /// Counts the trail frame and measures <see cref="_trailDt"/>, clamped to 0.5 ms to 0.1 s.
    /// </summary>
    void AdvanceTrailClock()
    {
        _trailFrame++;
        long now = Stopwatch.GetTimestamp();
        _trailDt = _trailLast == 0 ? 0 : Math.Clamp((now - _trailLast) / (float)Stopwatch.Frequency, 0.0005f, 0.1f);
        _trailLast = now;
    }

    /// <summary>
    /// Marks the ground under each shown character near the camera's target (<see cref="GatherWalkers"/>): what each one does to it is worked out on
    /// the render jobs, then the marks are pressed one character after another, in the snapshot's order.
    /// </summary>
    void MarkNearCharacters(TerrainTrailRenderer? trails, GroundSurfaces ground, bool marks)
    {
        GatherWalkers(marks);
        if (host.Gpu.Characters is { } characters)
            characters.ContactsRound = marks && _nearCount > 0 ? new Vector4(host.Camera.Target, TerrainTrailRenderer.Reach) : null;
        if (_nearCount == 0) return;

        _heights = host.Gpu.Terrain.Snapshot();
        RenderJobs.Each(_nearCount, ChunkWalkers, JobWalkers, _readWalker ??= ReadWalker);

        for (int i = 0; i < _nearCount; i++) MakeMarks(trails, ground, _near[i]);
    }

    /// <summary>
    /// One character's contacts and the marks they make. A render job: writes the character's own entry and last frame alone.
    /// </summary>
    void ReadWalker(int index)
    {
        var near = _near[index];
        var capsules = host.Gpu.Characters is { } characters ? characters.ContactCapsules(near.Key) : default;
        var patches = ReadContacts(near, capsules);
        WalkTrail(near, capsules, patches);
    }

    /// <summary>
    /// Presses a character's marks of this frame and raises its footfalls for the blood prints (<see cref="RaiseFootfall"/>).
    /// </summary>
    void MakeMarks(TerrainTrailRenderer? trails, GroundSurfaces ground, NearWalker near)
    {
        foreach (ref readonly var mark in CollectionsMarshal.AsSpan(near.Marks))
        {
            Press(trails, ground, mark.At, mark.Stamp);
            if (mark.Limb.Right is { } right) RaiseFootfall(near.Character, mark.Limb, right);
        }
    }

    /// <summary>
    /// Lists each shown character within the trail renderer's reach of the camera's target (<see cref="_near"/>), at its interpolated position;
    /// carried, bedded and imprisoned characters leave no marks.
    /// </summary>
    void GatherWalkers(bool marks)
    {
        _nearCount = 0;
        float alpha = host.Session.SimulationAlpha;
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            if (OutOfReach(c.Position) || c.Appearance is null) continue;
            if (!c.CarriedBy.IsNone || c.InBed || c.Imprisoned) continue;
            if (!marks && !host.BloodDecals.WantsFootfallsOf(c)) continue;

            var shown = host.Characters.PreviousById.TryGetValue(c.Id, out var before)
                ? Interp.Lerp(before.Position, c.Position, alpha)
                : c.Position;
            if (_nearCount == _near.Count) _near.Add(new NearWalker());

            long key = host.Characters.DrawKey(c.Id);
            if (!_walkers.TryGetValue(key, out var last)) _walkers[key] = last = new Walker();
            _near[_nearCount++].Set(c, key, shown, last);
        }
    }

    /// <summary>
    /// Whether <paramref name="at"/> is, seen from above, further from the camera's target than the trail renderer keeps marks.
    /// </summary>
    bool OutOfReach(Vector3 at)
    {
        var focus = host.Camera.Target;
        return new Vector2(at.X - focus.X, at.Z - focus.Z).LengthSquared() > TerrainTrailRenderer.Reach * TerrainTrailRenderer.Reach;
    }

    /// <summary>
    /// One character's frame: its posed body against the ground, or, with no pose, a crawler's furrow (a foot's print needs the body that makes it).
    /// </summary>
    void WalkTrail(NearWalker near, ReadOnlySpan<BodyCapsule> capsules, ReadOnlySpan<ContactPatch> patches)
    {
        var (c, body, w) = (near.Character, near.Body, near.Last);
        bool continues = w.Frame == _trailFrame - 1;
        var moved = new Vector2(body.X - w.Body.X, body.Z - w.Body.Z);
        (w.Body, w.Frame) = (body, _trailFrame);
        float stepped = moved.Length();
        bool animal = c.Appearance!.Animal is not null;

        float speed = continues && _trailDt > 0 ? stepped / _trailDt : 0;
        if (BodyContact(near, w, capsules, patches, animal, speed, continues)) return;
        if (!continues || stepped < 1e-4f) return;

        var along = moved / stepped;
        if (c.Down || c.StayingLow || c.Body is { Crawling: true }) Drag(near, w, body, along, stepped);
    }

    /// <summary>
    /// A crawling or sliding body with no pose: a furrow every <see cref="DragStep"/> of the way it moved.
    /// </summary>
    static void Drag(NearWalker near, Walker w, Vector3 body, Vector2 along, float stepped)
    {
        w.Walked += stepped;
        if (w.Walked < DragStep) return;

        w.Walked = 0;
        near.Marks.Add(new Mark(body, new TrailStamp(new Vector2(body.X, body.Z), along, DragLength, DragWidth, 1, TrailKind.Drag)));
    }

    /// <summary>
    /// Queues a mark where the ground takes one: soft, above the water, and right under what pressed it (not from a floor or a roof). False when it
    /// takes none.
    /// </summary>
    bool Press(TerrainTrailRenderer? trails, GroundSurfaces ground, Vector3 at, in TrailStamp stamp)
    {
        if (trails is null || (stamp.Kind == TrailKind.Imprint && trails.ImprintsFull)) return false;

        float height = host.Gpu.Terrain.HeightAt(stamp.Centre.X, stamp.Centre.Y);
        if (at.Y - height > MarkAboveGround || height < WorldWater.Height || host.Session.InsideCutRoom(at))
            return false;

        var (type, texture) = ground.LayerAt(stamp.Centre.X, stamp.Centre.Y);
        float soft = type < 0 ? 0 : (_groundSoftness ??= new GroundSoftness(host.Install, host.Scene.Database!)).Of(type, texture);
        if (!(soft > 0)) return false;

        trails.Stamp(stamp with { Strength = stamp.Strength * soft });
        return true;
    }

    #endregion

    #region Body contact

    /// <summary>
    /// How far above the ground (units: 5 cm) a capsule's underside still presses a mark: the plane it is cut at to find its contact (a capsule resting
    /// on the ground sinks that far in); and the sink (of 1) under which it only hovers.
    /// </summary>
    const float ContactPlane = 0.5f, MinSink = 0.5f;

    /// <summary>
    /// A part's speed over the ground against its body's: over 1.2 times (+3 units/s) it swings through the air, over 0.4 times (+1 unit/s) it slides,
    /// else it is planted (the old rule for a foot: moving fast, then still). Per second, so the frame rate does not matter.
    /// </summary>
    const float SwingShare = 1.2f, SwingSlack = 3, SlideShare = 0.4f, SlideSlack = 1;

    /// <summary>
    /// How deep a slide ploughs against a press of the same sink.
    /// </summary>
    const float PloughShare = 0.9f;

    /// <summary>
    /// A body that moved further than this between two frames was placed, not moved: its contacts start again.
    /// </summary>
    const float Placed = 6;

    /// <summary>
    /// A capsule whose underside is this far (units) over the ground under the body's root is left out without a look at the terrain under it.
    /// </summary>
    const float NearRoot = 5;

    /// <summary>
    /// A part over a lower one of its own body that touches it (their stadia within this much, 0.6 of it across) is left out of an upright body's marks,
    /// and of two at one height the shorter: a shin over a foot, a toe in line with it.
    /// </summary>
    const float ShadowedBy = 0.15f, ShadowReach = 0.5f;

    /// <summary>
    /// An imprint's tile: how far it reaches past the contact's size (the mesh goes beyond its capsule), its least half side, and how far under the
    /// ground its band starts.
    /// </summary>
    const float ImprintMargin = 2, ImprintLeast = 3, ImprintBelow = 0.4f;

    /// <summary>
    /// A print's depth against a full mark's 12 cm: about 7 cm: visible from the game's camera, its slope spread enough to show no stairs.
    /// </summary>
    const float ImprintDepth = 0.6f;

    /// <summary>
    /// A part must be off the ground (swinging, sliding or hovering) this long (seconds) before it may print again: the animation's contact phase makes
    /// a foot bob a little, which is no new step.
    /// </summary>
    const float LiftTime = 0.15f;

    /// <summary>
    /// A new upright print within this share of its length of one of the body's last prints is not made: one footfall, one print (a toe or shin
    /// contact, a foot replanted, two feet close).
    /// </summary>
    const float PrintGap = 0.6f;

    /// <summary>
    /// How far (units) a heel or toe piece may lie from the edge of a sole of the same body and still belong to it, and how much of that sole's length
    /// it is at most.
    /// </summary>
    const float PieceReach = 0.5f, PieceShare = 0.8f;

    /// <summary>
    /// How many of a body's last prints are remembered for <see cref="PrintGap"/>.
    /// </summary>
    const int RecentPrints = 8;

    /// <summary>
    /// How long (game seconds) a limb stays planted before it prints, at most: a foot lands on its heel and rolls flat, and what presses is the foot
    /// once flat. A capsule lying whole on the ground prints at once.
    /// </summary>
    const float SettleTime = 0.12f;

    /// <summary>
    /// One capsule's state in the last frame: where its middle was, where it last touched the ground, how long it has been off it, and whether it is
    /// already printed for this planting.
    /// </summary>
    struct Contact
    {
        /// <summary>
        /// The capsule's middle on the ground plane last frame.
        /// </summary>
        public Vector2 Middle;

        /// <summary>
        /// Where its contact was when it last touched the ground.
        /// </summary>
        public Vector2 Last;

        /// <summary>
        /// How long (seconds) it has been off the ground.
        /// </summary>
        public float Air;

        /// <summary>
        /// Whether it touched the ground last frame.
        /// </summary>
        public bool Touched;

        /// <summary>
        /// Whether it already printed for this planting.
        /// </summary>
        public bool Printed;
    }

    /// <summary>
    /// Where a capsule's underside meets the ground: the centre, direction and whole size of the stadium it presses, how hard (0 to 1) and its lowest
    /// point.
    /// </summary>
    readonly record struct ContactPatch(Vector2 At, Vector2 Along, float Length, float Width, float Sink, float Bottom, bool Valid, bool Whole);

    /// <summary>
    /// One limb's footfall (<see cref="BodyCapsule.Limb"/>): one print from landing to lifting, however its heel and toes touch in turn.
    /// </summary>
    struct Limb
    {
        /// <summary>
        /// How long (game seconds) it has been planted.
        /// </summary>
        public float Planted;

        /// <summary>
        /// How long (game seconds) it has been off the ground.
        /// </summary>
        public float Air;

        /// <summary>
        /// Whether one of its capsules is planted this frame.
        /// </summary>
        public bool Down;

        /// <summary>
        /// Whether it already printed for this footfall.
        /// </summary>
        public bool Printed;

        /// <summary>
        /// Its longest planted contact this frame, which stands for the limb.
        /// </summary>
        public ContactPatch Patch;

        /// <summary>
        /// The depth of the mark that contact presses.
        /// </summary>
        public float Depth;

        /// <summary>
        /// The contact's lowest point, where the mark is pressed.
        /// </summary>
        public Vector3 At;

        /// <summary>
        /// The direction that contact's bone points in (heel to toe for a foot); zero for none.
        /// </summary>
        public Vector3 Forward;

        /// <summary>
        /// Which foot it is (<see cref="BodyCapsule.Right"/>).
        /// </summary>
        public bool? Right;
    }

    /// <summary>
    /// The job thread's contacts of the character it reads (<see cref="ReadContacts"/>), grown when a body has more capsules.
    /// </summary>
    [ThreadStatic]
    static ContactPatch[]? s_patches;

    /// <summary>
    /// Where a character's posed <paramref name="capsules"/> meet the ground, by index (<see cref="ReadWalker"/>): valid until this thread reads
    /// another one.
    /// </summary>
    ReadOnlySpan<ContactPatch> ReadContacts(NearWalker near, ReadOnlySpan<BodyCapsule> capsules)
    {
        if (s_patches is null || s_patches.Length < capsules.Length) s_patches = new ContactPatch[Math.Max(capsules.Length, 32)];

        var patches = s_patches.AsSpan(0, capsules.Length);
        float rootGround = _heights.HeightAt(near.Body.X, near.Body.Z);
        for (int i = 0; i < capsules.Length; i++) patches[i] = Contacting(in capsules[i], rootGround);
        if (near.Upright) Unshadowed(patches);

        return patches;
    }

    /// <summary>
    /// Marks from real body contact: each frame the posed body of a character is read as capsules, and where one plants on or slides over the soft
    /// ground it presses or ploughs a mark shaped by its contact: a planted foot, paw or hoof prints the shape of its own posed mesh
    /// (<see cref="CharacterRenderer.RenderImprints"/>), a body part of a lying body a stadium.
    /// A character's frame: its capsules' contacts (<see cref="ReadContacts"/>). False when it has no pose (it was not drawn), then its
    /// path's prints stand in.
    /// <paramref name="speed"/> is the body's own ground speed (units/s); upright bodies (standing, walking, animals) press where a
    /// foot or paw plants and never plough.
    /// </summary>
    bool BodyContact(NearWalker near, Walker w, ReadOnlySpan<BodyCapsule> capsules, ReadOnlySpan<ContactPatch> patches, bool animal, float speed,
        bool continues)
    {
        int count = capsules.Length;
        if (count == 0) return false;

        bool upright = near.Upright;
        if (w.Contacts is null || w.Contacts.Length != count) w.Contacts = new Contact[count];
        bool known = continues && speed * _trailDt < Placed;
        if (upright) ResetLimbs(w, capsules);

        for (int i = 0; i < count; i++)
            Touch(near, ref w.Contacts[i], in capsules[i], in patches[i], animal, speed, known);
        if (upright) Footfalls(near, w, animal);
        return true;
    }

    /// <summary>
    /// Sizes an upright body's limbs to its highest capsule limb and marks every limb as neither down nor seen for the new frame.
    /// </summary>
    static void ResetLimbs(Walker w, ReadOnlySpan<BodyCapsule> capsules)
    {
        int limbs = 0;
        foreach (ref readonly var c in capsules) limbs = Math.Max(limbs, c.Limb + 1);
        if (w.Limbs is null || w.Limbs.Length != limbs) w.Limbs = new Limb[limbs];
        foreach (ref var l in w.Limbs.AsSpan()) l.Down = false;
    }

    /// <summary>
    /// Drops the contacts of an upright body that have a lower one close beside them (a shin's end over the foot it stands on): the foot prints, not the
    /// leg.
    /// </summary>
    static void Unshadowed(Span<ContactPatch> patches)
    {
        for (int i = 0; i < patches.Length; i++)
        {
            if (!patches[i].Valid) continue;

            for (int j = 0; j < patches.Length; j++)
            {
                if (j == i || !patches[j].Valid) continue;
                if (!Adjacent(patches[i], patches[j])) continue;

                float lower = patches[i].Bottom - patches[j].Bottom;
                bool longer = patches[j].Length > patches[i].Length * 1.05f
                    || (patches[j].Length >= patches[i].Length * 0.95f && j < i);
                if (lower > ShadowedBy || (lower >= -ShadowedBy && longer))
                {
                    patches[i] = patches[i] with { Valid = false };
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Whether two contacts of one body touch or overlap, measured along the second one's axis and across it (a toe in line with its foot, a shin over
    /// it; not the two feet side by side).
    /// </summary>
    static bool Adjacent(in ContactPatch a, in ContactPatch b)
    {
        var d = a.At - b.At;
        float along = MathF.Abs(Vector2.Dot(d, b.Along)), across = MathF.Abs(d.X * b.Along.Y - d.Y * b.Along.X);
        return along < (a.Length + b.Length) / 2 + ShadowReach && across < (a.Width + b.Width) / 2 + ShadowReach * 0.6f;
    }

    /// <summary>
    /// One capsule: how fast it moves over the ground (swinging, sliding or planted); a part planting prints once (never again until it has lifted or
    /// slid), a lying body's part sliding ploughs.
    /// </summary>
    void Touch(NearWalker near, ref Contact st, in BodyCapsule cap, in ContactPatch patch, bool animal, float bodySpeed, bool known)
    {
        bool upright = near.Upright;
        var middle = new Vector2(cap.A.X + cap.B.X, cap.A.Z + cap.B.Z) / 2;
        var from = st.Middle;
        st.Middle = middle;
        bool contact = cap.Radius > 0 && patch.Valid;
        float speed = contact && known && _trailDt > 0 ? Vector2.Distance(middle, from) / _trailDt : 0;
        bool swinging = speed > bodySpeed * SwingShare + SwingSlack, sliding = speed > bodySpeed * SlideShare + SlideSlack;
        if (!contact || swinging)
        {
            st.Touched = false;
            Lifted(ref st);
            return;
        }

        float depth = (patch.Sink - MinSink) / (1 - MinSink)
            * (0.9f + 0.1f * Math.Clamp(cap.Radius / 2, 0, 1))
            * (animal ? 0.9f : 1);
        var at = new Vector3(patch.At.X, patch.Bottom, patch.At.Y);
        var before = st.Last;
        bool was = st.Touched;
        (st.Last, st.Touched) = (patch.At, true);

        if (sliding)
        {
            Lifted(ref st);
            float moved = Vector2.Distance(patch.At, before);
            if (!upright && was && moved > 0.02f)
            {
                var plough = new TrailStamp(
                    (patch.At + before) / 2, (patch.At - before) / moved, moved + patch.Width, patch.Width, depth * PloughShare, TrailKind.Plough);
                near.Marks.Add(new Mark(at, plough));
            }
            return;
        }

        st.Air = 0;
        if (upright)
        {
            // The limb's longest contact stands for it (a foot's sole, not a toe).
            ref var limb = ref near.Last.Limbs![cap.Limb];
            if (!limb.Down || patch.Length > limb.Patch.Length)
                (limb.Patch, limb.Depth, limb.At, limb.Forward, limb.Right) = (patch, depth, at, cap.Forward, cap.Right);
            limb.Down = true;
            return;
        }

        if (st.Printed) return;
        st.Printed = true;
        near.Marks.Add(new Mark(at, new TrailStamp(patch.At, patch.Along, patch.Length, patch.Width, depth, TrailKind.Press)));
    }

    /// <summary>
    /// The frame's limbs of an upright body: a limb that has landed prints once, when it has settled (or lies whole on the ground), or as it leaves if it
    /// never did; it may print again once it has been off the ground for <see cref="LiftTime"/> of game time.
    /// </summary>
    void Footfalls(NearWalker near, Walker w, bool animal)
    {
        float dt = _trailDt * (float)host.Session.Simulation.Speed;
        var limbs = w.Limbs!.AsSpan();
        foreach (ref var l in limbs)
        {
            if (l.Down)
            {
                l.Air = 0;
                if (l.Printed) continue;
                l.Planted += dt;
                if (l.Planted >= SettleTime || l.Patch.Whole) Print(near, w, ref l, animal);
                continue;
            }

            if (l.Planted > 0 && !l.Printed) Print(near, w, ref l, animal);
            l.Air += dt;
            if (l.Air >= LiftTime) (l.Printed, l.Planted) = (false, 0);
        }
    }

    /// <summary>
    /// Prints a limb's footfall: marks it printed and, unless one of the body's last prints already covers it, presses the mesh-shaped print and
    /// raises the footfall for the blood prints (<see cref="Footfall"/>).
    /// </summary>
    void Print(NearWalker near, Walker w, ref Limb limb, bool animal)
    {
        limb.Printed = true;
        var print = PrintOf(limb.Patch, limb.Depth, near.Key);
        if (!Remember(w, print, !animal)) return;

        near.Marks.Add(new Mark(limb.At, print, animal ? default : limb));
    }

    /// <summary>
    /// Hands a human footfall to the blood prints: which foot, where its sole lies and which way its toes point.
    /// </summary>
    void RaiseFootfall(CharacterSnapshot c, in Limb limb, bool right)
    {
        var along = new Vector2(limb.Forward.X, limb.Forward.Z);
        along = along.LengthSquared() > 1e-4f ? Vector2.Normalize(along) : limb.Patch.Along;
        var at = new Vector3(limb.Patch.At.X, limb.At.Y, limb.Patch.At.Y);
        host.BloodDecals.Footfall(new Footfall(c, right, at, along));
    }

    /// <summary>
    /// A part that is not planted this frame: once it has been off the ground for <see cref="LiftTime"/> it may print again.
    /// </summary>
    void Lifted(ref Contact st)
    {
        st.Air += _trailDt;
        if (st.Air >= LiftTime) st.Printed = false;
    }

    /// <summary>
    /// Notes a print among the body's last ones; false (nothing noted) when it is within <see cref="PrintGap"/> of its length of one of them: that
    /// footfall already printed. A <paramref name="foot"/> print under 0.8 of the length of one it touches (within <see cref="PieceReach"/>) is also
    /// left out: a heel or toe piece belongs to the sole beside it.
    /// </summary>
    static bool Remember(Walker w, in TrailStamp print, bool foot)
    {
        w.Recent ??= new Vector3[RecentPrints];
        foreach (var p in w.Recent)
        {
            if (p.Z <= 0) continue;

            float d = Vector2.Distance(new Vector2(p.X, p.Y), print.Centre);
            bool samePrint = d < PrintGap * MathF.Max(p.Z, print.Length);
            if (samePrint || (foot && print.Length < PieceShare * p.Z && d < (p.Z + print.Length) / 2 + PieceReach)) return false;
        }

        w.Recent[w.RecentNext++ % RecentPrints] = new Vector3(print.Centre, print.Length);
        return true;
    }

    /// <summary>
    /// The mark a planted limb leaves: the shape of the body's own mesh.
    /// </summary>
    TrailStamp PrintOf(in ContactPatch patch, float depth, long key)
    {
        float floor = MathF.Min(patch.Bottom, _heights.HeightAt(patch.At.X, patch.At.Y)) - ImprintBelow;
        return new TrailStamp(patch.At, Vector2.UnitY, patch.Length, patch.Width, depth * ImprintDepth, TrailKind.Imprint)
        {
            Body = key,
            Half = MathF.Max(MathF.Max(patch.Length, patch.Width) / 2 + ImprintMargin, ImprintLeast),
            Floor = floor,
        };
    }

    /// <summary>
    /// The contact of a capsule with the terrain: the part of its axis whose underside is within <see cref="ContactPlane"/> of the ground (a line
    /// between the ground under its ends), cut there, makes a stadium as wide as the capsule at that depth (at least 0.9 of its radius and 5 cm: flesh
    /// is soft); the sink is how far in it is, 1 resting on the ground.
    /// </summary>
    ContactPatch Contacting(in BodyCapsule cap, float rootGround)
    {
        float r = cap.Radius;
        if (r <= 0 || MathF.Min(cap.A.Y, cap.B.Y) - r > rootGround + NearRoot) return default;

        float ca = cap.A.Y - r - _heights.HeightAt(cap.A.X, cap.A.Z);
        float cb = cap.B.Y - r - _heights.HeightAt(cap.B.X, cap.B.Z);
        if (MathF.Min(ca, cb) > ContactPlane) return default;

        float t0 = ca > ContactPlane ? (ca - ContactPlane) / (ca - cb) : 0;
        float t1 = cb > ContactPlane ? (ContactPlane - ca) / (cb - ca) : 1;
        float pen = ContactPlane - MathF.Min(ca, cb);
        float cut = MathF.Sqrt(MathF.Max(2 * r * MathF.Min(pen, r) - pen * pen, 0));
        float half = MathF.Min(MathF.Max(cut, MathF.Max(0.9f * r, 0.5f)), MathF.Max(1.2f * r, 0.5f));
        var axis = new Vector2(cap.B.X - cap.A.X, cap.B.Z - cap.A.Z);
        float flatLength = axis.Length();
        var mid = Vector3.Lerp(cap.A, cap.B, (t0 + t1) / 2);
        float sink = Math.Clamp(pen / ContactPlane, 0, 1);

        var along = flatLength > 1e-3f ? axis / flatLength : Vector2.UnitX;
        float bottom = MathF.Min(cap.A.Y, cap.B.Y) - r;
        bool whole = flatLength > 2 * r && MathF.Max(ca, cb) <= ContactPlane;
        return new ContactPatch(new Vector2(mid.X, mid.Z), along, (t1 - t0) * flatLength + 2 * half, 2 * half, sink, bottom, sink >= MinSink, whole);
    }

    #endregion
}
