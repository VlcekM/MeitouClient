using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Particles;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Post;
using Meitou.Simulation;

namespace Meitou.Game.Effects;

/// <summary>
/// Meitou decapitation's drawing (docs/game/character-stats.md "Decapitation (Meitou)"): the falling head and the neck's spurts of blood.
/// </summary>
sealed class Decapitation(GameHost host)
{
    #region Falling heads

    // Cut-off heads (Meitou decapitation, docs/game/character-stats.md "Decapitation (Meitou)"): drawn by the character renderer, not the
    // simulation's. When a character the renderer drew with its head last frame is listed headless, its head falls from where it was: the look's
    // CharacterAppearance.SeveredHead, holding the bones of that last frame (taken at once, Rendering.Characters.CharacterRenderer.HoldPose), placed
    // by the body's placement then and carried by a rigid body of the head's size (HeadBody) until that rests on the ground or on a body lying
    // under it. The fall's clock starts once the head's look is ready (so it is seen falling), timed by the shown tick as the severed limbs are
    // (still while paused). Not saved: a load or a new game clears them; past the dropped-items limit the oldest goes.
    /// <summary>
    /// One cut-off head: its draw key, look and pose, and the body that carries it.
    /// </summary>
    sealed class FallingHead
    {
        /// <summary>
        /// The head's own draw key (the body's with bit 54 flipped) and the body's draw key, whose held pose it keeps.
        /// </summary>
        public required long Key, From;
        /// <summary>
        /// The severed head's look (<see cref="CharacterAppearance.SeveredHead"/>).
        /// </summary>
        public required CharacterAppearance Look;
        /// <summary>
        /// The body's placement when it was cut.
        /// </summary>
        public required Matrix4x4 World;
        /// <summary>
        /// Where the head bone and the head's weight (<see cref="HeadBody.Centre"/>) were when it was cut.
        /// </summary>
        public required Vector3 Start, Centre;
        /// <summary>
        /// The head as a falling body.
        /// </summary>
        public required HeadBody Body;
        /// <summary>
        /// The body's blood amounts when it was cut, drawn on the head.
        /// </summary>
        public required ulong Blood;
        /// <summary>
        /// The shown tick its fall started (NaN until its look is drawn).
        /// </summary>
        public double Tick = double.NaN;
        /// <summary>
        /// The seconds of its fall stepped so far.
        /// </summary>
        public float Time;
    }

    /// <summary>
    /// The longest step of a head's motion, the most seconds caught up in one frame, and the seconds after which a head still moving (rolling down
    /// a long slope) is left where it is.
    /// </summary>
    const float StepSeconds = 1f / 120, CatchUp = 0.25f, LongestFall = 12;
    /// <summary>
    /// A head's ellipsoid in units of its height from the head bone to the crown (**Observed**: the extents of the human male body's head
    /// vertices about its head bone, 0.45 / 0.59 / 0.56 of that height from ear to ear, to the crown and to the face, taken a little in, their
    /// middle 0.35 up and 0.04 forward): its half sizes along the head's axes, and where its middle is from the head bone.
    /// </summary>
    static readonly Vector3 Half = new(0.42f, 0.55f, 0.52f), Middle = new(0, 0.35f, 0.04f);
    /// <summary>
    /// Where a head's weight is from its ellipsoid's middle, in the same units: toward the jaw and the face, and up to this much to a side
    /// (engine choice: no head is even, and an even one can balance on an end).
    /// </summary>
    static readonly Vector3 Weight = new(0.033f, -0.028f, 0.033f);
    /// <summary>
    /// The head height of a rig without a crown bone (a human's), and how far a head's tumble axis is off level and off square to its flight
    /// (the tangent of the most).
    /// </summary>
    const float HumanHead = 2.2f, Tilt = 0.45f;
    /// <summary>
    /// The ground's facing is taken from its heights this far to each side.
    /// </summary>
    const float SlopeSpan = 0.5f;

    /// <summary>
    /// The heads falling or lying, the oldest first; past the dropped-items limit the oldest goes.
    /// </summary>
    readonly List<FallingHead> _heads = [];
    /// <summary>
    /// The characters whose cut was looked at (a head spawned, or none to spawn: drawn headless already, or not drawn), for <see
    /// cref="_headsEpoch"/>.
    /// </summary>
    readonly HashSet<CharacterId> _headsSeen = [];
    /// <summary>
    /// The <see cref="GameSaves.WorldEpoch"/> the heads and spurts belong to: a load or a new world clears them.
    /// </summary>
    long _headsEpoch = -1;
    /// <summary>
    /// About a head's half height: a head cut this near the ground has no drop, and a body's bone counts as under a falling head only when
    /// it is this far below where the fall began.
    /// </summary>
    const float HeadRestHeight = 1.3f;
    /// <summary>
    /// A body's bones a falling head can land on (the torso thicker than the limbs), and how far from a bone it still lands on it.
    /// </summary>
    static readonly (string Bone, float Radius)[] BodyBones =
    [
        ("Bip01 Pelvis", 2.2f), ("Bip01 Spine1", 2.2f), ("Bip01 Spine2", 2.4f), ("Bip01 Neck", 1.2f), ("Bip01 Head", 1.4f),
        ("Bip01 L Thigh", 1.3f), ("Bip01 R Thigh", 1.3f), ("Bip01 L Calf", 1f), ("Bip01 R Calf", 1f),
        ("Bip01 L UpperArm", 1f), ("Bip01 R UpperArm", 1f), ("Bip01 L Forearm", 0.8f), ("Bip01 R Forearm", 0.8f),
    ];
    /// <summary>
    /// A bone this low over the ground is lying down (the head lands on it); a standing body's are higher and let it fall past.
    /// </summary>
    const float LyingBelow = 6;
    /// <summary>
    /// How far a head cut off a standing body drops (units). A head cut lower goes aside by the share of its reach that its own drop is of
    /// this: the same reach over the short fall from a kneeling body's neck flung it at up to 27 units/s.
    /// </summary>
    const float StandingDrop = 15;

    /// <summary>
    /// A headless character listed this frame: its head falls if the renderer drew it with one in its last update.
    /// </summary>
    internal void CutHead(CharacterSnapshot c, CharacterAppearance look)
    {
        if (!look.Headless || host.ActiveCharacters is not { } characters || !_headsSeen.Add(c.Id)) return;
        long from = host.Characters.DrawKey(c.Id), key = from ^ (1L << 54);
        if (characters.LastDrawn(from, "Bip01 Head") is not ({ } world, { Headless: false } before, var start) || !characters.HoldPose(key, from))
            return;

        // A look, not the simulation's: no world roll.
        ulong roll = unchecked((ulong)from * 0x9E3779B97F4A7C15UL ^ (ulong)host.Session.ShownTick * 0xBF58476D1CE4E5B9UL);
        roll ^= roll >> 31;
        var body = Thrown(characters, from, start, c.Knockdown, roll);
        var head = new FallingHead
        {
            Key = key,
            From = from,
            Look = before.SeveredHead(),
            World = world,
            Start = start,
            Centre = body.Centre,
            Body = body,
            Blood = c.BloodAmounts,
        };
        _heads.Add(head);
        characters.Prefetch(head.Look);
        Spurt(from, look, start);
        while (_heads.Count > Math.Max(host.Config.GroundItemLimit, 1)) _heads.RemoveAt(0);
    }

    /// <summary>
    /// The body of a head cut at <paramref name="start"/> (its head bone) by a blow that throws at <paramref name="thrown"/>: thrown with that
    /// speed and 3 to 7 units aside over its drop (the share of it a drop under <see cref="StandingDrop"/> is), tumbling over the way it flies,
    /// faster the faster it goes, about an axis a little off (<see cref="Tilt"/>).
    /// </summary>
    HeadBody Thrown(Rendering.Characters.CharacterRenderer characters, long from, Vector3 start, Vector3 thrown, ulong roll)
    {
        ulong more = unchecked(roll * 0xD6E8FEB86659FD93UL) ^ (roll >> 32);
        float Roll(ulong bits, int shift) => ((bits >> shift) & 0xFFFF) / 65536f;

        var (frame, height) = HeadFrame(characters, from, start);
        float drop = MathF.Max(start.Y - host.Session.Walkability.GroundHeight(start.X, start.Z, start.Y) - HeadRestHeight, 0);
        var flat = new Vector2(thrown.X, thrown.Z);
        float angle = flat.LengthSquared() > 1 ? MathF.Atan2(flat.Y, flat.X) : Roll(roll, 0) * MathF.Tau;
        var way = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
        float reach = (3 + Roll(roll, 16) * 4) * MathF.Min(drop / StandingDrop, 1);
        float flight = MathF.Max(MathF.Sqrt(2 * drop / Debris.FallGravity), 0.2f);

        var over = Vector3.Cross(Vector3.UnitY, way) + way * ((Roll(more, 0) * 2 - 1) * Tilt) + Vector3.UnitY * ((Roll(more, 16) * 2 - 1) * Tilt);
        float spin = 2.5f + Roll(roll, 32) * 3 + flat.Length() * 0.1f;
        var weight = Weight with { X = (Roll(more, 32) * 2 - 1) * Weight.X };
        var middle = start + Vector3.Transform(Middle * height, frame);

        return new HeadBody(middle, frame, Half * height, weight * height, thrown + way * (reach / flight), Vector3.Normalize(over) * spin);
    }

    /// <summary>
    /// A head's own axes as it was last drawn (x from ear to ear, y to the crown, z to the face) and its height from the head bone to the
    /// crown, from its crown bone and its jaw's end; a rig without them has the head upright, a human's height.
    /// </summary>
    static (Quaternion Frame, float Height) HeadFrame(Rendering.Characters.CharacterRenderer characters, long key, Vector3 head)
    {
        var up = characters.BonePosition(key, "Bip01 HeadNub") is { } nub && Vector3.DistanceSquared(nub, head) > 0.01f
            ? nub - head
            : Vector3.UnitY * HumanHead;
        var crown = Vector3.Normalize(up);
        var jaw = (characters.BonePosition(key, "Bip01 JawNub") ?? characters.BonePosition(key, "Bip01 Jaw") ?? head + Vector3.UnitZ) - head;
        var face = jaw - crown * Vector3.Dot(jaw, crown);
        if (face.LengthSquared() < 1e-4f) face = Vector3.Cross(crown, MathF.Abs(crown.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ);

        face = Vector3.Normalize(face);
        var side = Vector3.Cross(crown, face);
        var axes = new Matrix4x4(side.X, side.Y, side.Z, 0, crown.X, crown.Y, crown.Z, 0, face.X, face.Y, face.Z, 0, 0, 0, 0, 1);

        return (Quaternion.CreateFromRotationMatrix(axes), up.Length());
    }

    /// <summary>
    /// The heads, each placed where its body has it now: the held pose turned as the body is, its head bone carried along.
    /// </summary>
    internal void AddHeads(CharacterDrawList list)
    {
        if (_headsEpoch != host.Saves.WorldEpoch)
        {
            _heads.Clear();
            _headsSeen.Clear();
            _spurts.Clear();
            _headsEpoch = host.Saves.WorldEpoch;
        }

        UpdateSpurts();
        if (_heads.Count == 0 || host.ActiveCharacters is not { } characters) return;

        double clock = host.Session.ShownTick + host.Session.SimulationAlpha;
        float tick = (float)host.Session.Simulation.TickSeconds;
        foreach (var h in _heads)
        {
            // Its clock starts with the first frame its look is drawn; until then it is listed (so it gets ready) where it was cut.
            if (double.IsNaN(h.Tick) && characters.IsPrepared(h.Look)) h.Tick = clock;
            float t = double.IsNaN(h.Tick) ? 0 : MathF.Max(0, (float)((clock - h.Tick) * tick));
            MoveHead(h, characters, t);

            var at = h.Body.Carried(h.Start, h.Centre);
            var world = h.World * Matrix4x4.CreateTranslation(-h.Start) * Matrix4x4.CreateFromQuaternion(h.Body.Turn)
                * Matrix4x4.CreateTranslation(at);
            list.Add(new CharacterInstance(h.Key, h.Look, at, 0, []) { World = world, FreezeFrom = h.From, Blood = h.Blood });
        }
    }

    /// <summary>
    /// Moves a head's body on to <paramref name="t"/> seconds into its fall, in steps of at most <see cref="StepSeconds"/> and catching up at
    /// most <see cref="CatchUp"/>, over what lies under it at the frame's start. Engine choice (the decapitation is Meitou's): a body of its
    /// own over that one surface, not one in the physics scene.
    /// </summary>
    void MoveHead(FallingHead h, Rendering.Characters.CharacterRenderer characters, float t)
    {
        var body = h.Body;
        if (body.Resting || t <= h.Time) return;

        if (t > LongestFall)
        {
            body.Resting = true;
            return;
        }

        h.Time = MathF.Max(h.Time, t - CatchUp);
        var (floor, facing) = SurfaceUnder(characters, new Vector2(body.Centre.X, body.Centre.Z), h);
        while (h.Time < t && !body.Resting)
        {
            float dt = MathF.Min(StepSeconds, t - h.Time);
            body.Step(dt, floor, facing);
            h.Time += dt;
        }
    }

    /// <summary>
    /// The top of what lies at (x, z) under the falling head <paramref name="head"/> and the way it faces: the ground (the walkable surface
    /// below where it was cut: terrain, floor) with its slope, or the highest bone of a body lying there (one within <see cref="LyingBelow"/> of
    /// the ground, as the renderer drew it last frame) plus that bone's thickness, level. Only what is below where the fall began counts (a head
    /// cut from a body already down starts among its bones), and never its own corpse's neck and head, where it was cut. Engine choice: the
    /// bodies are spheres round their bones, not their meshes or ragdoll shapes.
    /// </summary>
    (float Height, Vector3 Facing) SurfaceUnder(Rendering.Characters.CharacterRenderer characters, Vector2 at, FallingHead head)
    {
        float ground = host.Session.Walkability.GroundHeight(at.X, at.Y, head.Start.Y), top = ground;
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            if (Vector2.DistanceSquared(new Vector2(c.Position.X, c.Position.Z), at) > 30 * 30) continue;
            long key = host.Characters.DrawKey(c.Id);
            foreach (var (bone, radius) in BodyBones)
            {
                if (key == head.From && bone is "Bip01 Neck" or "Bip01 Head") continue;
                if (characters.BonePosition(key, bone) is not { } p || p.Y >= ground + LyingBelow
                        || Vector2.DistanceSquared(new Vector2(p.X, p.Z), at) >= radius * radius)
                    continue;
                float surface = p.Y + radius * 0.6f;
                if (surface + HeadRestHeight < head.Start.Y) top = MathF.Max(top, surface);
            }
        }

        return top > ground ? (top, Vector3.UnitY) : (ground, Slope(at, head.Start.Y));
    }

    /// <summary>
    /// The way the ground faces at (x, z), from its heights <see cref="SlopeSpan"/> to each side; up where it steps by more than a slope
    /// does there (a floor's edge, a wall's foot).
    /// </summary>
    Vector3 Slope(Vector2 at, float from)
    {
        var walk = host.Session.Walkability;
        float east = walk.GroundHeight(at.X + SlopeSpan, at.Y, from) - walk.GroundHeight(at.X - SlopeSpan, at.Y, from);
        float north = walk.GroundHeight(at.X, at.Y + SlopeSpan, from) - walk.GroundHeight(at.X, at.Y - SlopeSpan, from);
        if (MathF.Abs(east) > 2 * SlopeSpan || MathF.Abs(north) > 2 * SlopeSpan) return Vector3.UnitY;

        return Vector3.Normalize(new Vector3(-east, 2 * SlopeSpan, -north));
    }

    #endregion

    #region Neck spurts

    // The blood a cut-off head leaves (Meitou decapitation, docs/game/character-stats.md "Decapitation (Meitou)"): with the <c>Blood</c> setting on
    // and a race that bleeds, the neck spurts SpurtPulses times, weaker each time, the luckyren burst's spray (Debris.BurstSpray) thrown out of the
    // neck along the spine (from <c>Bip01 Spine2</c> to <c>Bip01 Neck</c>, as the body is drawn then), each pulse leaving a splash on the ground
    // where it lands. While a pulse emits, its emitter is moved and turned with the neck every frame, so the spray follows the falling body; what it
    // threw stays in the air. Timed by the shown tick (still while paused). Display only, not saved.
    /// <summary>
    /// One neck's spurts of blood: the body it follows, the blood's colour, the neck's place and the pulses left.
    /// </summary>
    sealed class NeckSpurt
    {
        /// <summary>
        /// The draw key of the body whose neck spurts.
        /// </summary>
        public required long From;
        /// <summary>
        /// The blood decal colour (opaque ABGR).
        /// </summary>
        public required uint Colour;
        /// <summary>
        /// The spray's colour for a race whose blood is not red (<see cref="BloodDecals.BloodRecolour"/>).
        /// </summary>
        public Vector3? Recolour;
        /// <summary>
        /// Where the neck was and which way the stump pointed (spine to neck) when the body was last drawn.
        /// </summary>
        public required Vector3 Neck;
        /// <summary>
        /// The stump's unit direction, spine to neck (up until the body is drawn).
        /// </summary>
        public Vector3 Along = Vector3.UnitY;
        /// <summary>
        /// The shown tick of the next pulse, and how many are left.
        /// </summary>
        public double Next = double.NaN;
        /// <summary>
        /// The pulses left.
        /// </summary>
        public int Left = SpurtPulses;
        /// <summary>
        /// The pulse emitting now (null: none) and its spray's fixed offset from the stump's line.
        /// </summary>
        public EffectUnit? Emitting;
        /// <summary>
        /// The random offset of the emitting pulse's spray from the stump's line.
        /// </summary>
        public Vector3 Jitter;
    }

    /// <summary>
    /// The necks spurting.
    /// </summary>
    readonly List<NeckSpurt> _spurts = [];
    /// <summary>
    /// Each race's blood data by race id, read once (the bleed rate and the blood colour).
    /// </summary>
    readonly Dictionary<string, RaceData> _bloodRaces = new(StringComparer.Ordinal);
    /// <summary>
    /// The pulses a neck spurts, each weaker than the one before.
    /// </summary>
    const int SpurtPulses = 6;
    /// <summary>
    /// Seconds between pulses, and how far (units) the first pulse's blood lands from the neck.
    /// </summary>
    const float SpurtGap = 0.35f, SpurtReach = 18;

    /// <summary>
    /// Starts the neck's spurts for the character drawn as <paramref name="from"/>, whose head was at <paramref name="head"/>.
    /// </summary>
    void Spurt(long from, CharacterAppearance look, Vector3 head)
    {
        if (host.BloodDecals.DecalStore is null || host.Scene.Database is not { } db) return;
        if (!_bloodRaces.TryGetValue(look.Race.StringId, out var race)) _bloodRaces[look.Race.StringId] = race = RaceData.From(look.Race, db);
        if (race.BleedRate <= 0) return;
        var recolour = BloodDecals.BloodRecolour(race.BloodColour);
        _spurts.Add(new NeckSpurt { From = from, Colour = 0xFF000000 | BloodDecals.Abgr(race.BloodColour), Recolour = recolour,
            Neck = host.ActiveCharacters?.BonePosition(from, "Bip01 Neck") ?? head });
        host.Gpu?.Particles?.Burst(Debris.BurstSplash, head, Quaternion.Identity, 0.2f, 1.2f, 1.5f, recolour);
    }

    /// <summary>
    /// Follows the neck with the pulse emitting now and fires the pulses that are due.
    /// </summary>
    void UpdateSpurts()
    {
        if (_spurts.Count == 0) return;
        double clock = host.Session.ShownTick + host.Session.SimulationAlpha;
        float tick = (float)host.Session.Simulation.TickSeconds;
        for (int i = _spurts.Count - 1; i >= 0; i--)
        {
            var s = _spurts[i];
            if (double.IsNaN(s.Next)) s.Next = clock;
            TrackNeck(s);
            if (s.Left > 0 && clock >= s.Next)
            {
                Pulse(s);
                s.Next += SpurtGap / MathF.Max(tick, 1e-4f);
                s.Left--;
            }
            else if (s.Emitting is { Stopped: false } unit)
                host.Gpu?.Particles?.MoveBurst(unit, s.Neck, Debris.Turn(Vector3.UnitZ, SprayDirection(s)));
            // Done once the last pulse has emitted (or a gap after it: particles turned off stop the units' clock).
            if (s.Left <= 0 && (s.Emitting is null or { Stopped: true } || clock >= s.Next)) _spurts.RemoveAt(i);
        }
    }

    /// <summary>
    /// The neck and the stump's direction as the body was drawn last; kept from the last time while it is not drawn.
    /// </summary>
    void TrackNeck(NeckSpurt s)
    {
        if (host.ActiveCharacters is not { } characters || characters.BonePosition(s.From, "Bip01 Neck") is not { } neck) return;
        s.Neck = neck;
        if (characters.BonePosition(s.From, "Bip01 Spine2") is { } spine && Vector3.DistanceSquared(neck, spine) > 1e-4f)
            s.Along = Vector3.Normalize(neck - spine);
    }

    /// <summary>
    /// Thrown out of the neck, a little off the spine's line, and upward enough to arc.
    /// </summary>
    static Vector3 SprayDirection(NeckSpurt s) => Vector3.Normalize(s.Along + s.Jitter + new Vector3(0, 0.3f, 0));

    /// <summary>
    /// Fires one pulse: a spray out of the neck at its strength (the pulses left out of all) and its splash on the ground.
    /// </summary>
    void Pulse(NeckSpurt s)
    {
        float strength = s.Left / (float)SpurtPulses;
        s.Jitter = new Vector3(host.BloodDecals.BloodRandom.NextSingle() - 0.5f, host.BloodDecals.BloodRandom.NextSingle() * 0.5f,
            host.BloodDecals.BloodRandom.NextSingle() - 0.5f) * 0.6f;
        var dir = SprayDirection(s);
        s.Emitting = host.Gpu?.Particles?.Burst(Debris.BurstSpray, s.Neck, Debris.Turn(Vector3.UnitZ, dir), 0.15f + 0.25f * strength,
            0.8f + 0.6f * strength, 1.5f, s.Recolour);
        SpurtSplash(s, dir, strength);
    }

    /// <summary>
    /// The pulse's splash on the ground, out along the spray, nearer for a weaker pulse.
    /// </summary>
    void SpurtSplash(NeckSpurt s, Vector3 dir, float strength)
    {
        if (host.BloodDecals.DecalStore is not { } store) return;
        var flat = new Vector2(dir.X, dir.Z);
        flat = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : host.Debris.RandomDirection();
        float far = SpurtReach * strength * (0.5f + host.BloodDecals.BloodRandom.NextSingle() * 0.5f);
        var at = s.Neck + new Vector3(flat.X, 0, flat.Y) * far;
        at.Y = host.Session.Walkability.GroundHeight(at.X, at.Z, s.Neck.Y);
        float size = 0.15f + 0.25f * strength;
        if (host.Gpu?.Decals is { Surfaces: true } surfaces)
            surfaces.AddSurface(TerrainDecalType.Splash, at, flat, size, s.Colour, host.BloodDecals.BloodRandom);
        if (at.Y <= host.ActiveGround(at.X, at.Z) + BloodDecals.BloodAboveGround)
            store.Add(TerrainDecalType.Splash, at, flat, size, s.Colour, TerrainDecalStore.NewLife, host.BloodDecals.BloodRandom);
    }

    #endregion
}