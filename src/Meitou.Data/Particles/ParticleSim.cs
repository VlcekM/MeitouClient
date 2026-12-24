using System.Numerics;

namespace Meitou.Data.Particles;

/// <summary>
/// One particle ready to draw (docs/formats/particle-universe.md "Drawing"): where, how big, which way a self- or common-oriented billboard points,
/// the texture rotation in radians and the colour (rgb premultiplication is the material's business; alpha is the particle's). 64 bytes, laid out for
/// a vertex buffer: four vec4.
/// </summary>
public struct ParticleInstance
{
    /// <summary>
    /// The particle's position in the caller's world frame.
    /// </summary>
    public Vector3 Position;
    /// <summary>
    /// The texture rotation in radians.
    /// </summary>
    public float Rotation;
    /// <summary>
    /// The unit direction of travel (oriented_self / perpendicular_self); zero when the particle does not move.
    /// </summary>
    public Vector3 Direction;
    /// <summary>
    /// The billboard's width.
    /// </summary>
    public float Width;
    /// <summary>
    /// The colour, tinted by the caller; alpha is the particle's.
    /// </summary>
    public Vector4 Colour;
    /// <summary>
    /// The billboard's height.
    /// </summary>
    public float Height;
    /// <summary>
    /// The particle's depth size.
    /// </summary>
    public float Depth;
    /// <summary>
    /// Unused; they make the struct four vec4 long.
    /// </summary>
    public float Pad0, Pad1;
}

/// <summary>
/// What a simulation reads from outside, per update: the wind velocity and its unit direction (x and z), whether this update pushes the wind onto
/// the system, and a multiplier on every emission rate.
/// </summary>
public readonly record struct ParticleEnvironment(
    Vector2 Wind, Vector2 WindDirection, float WindSpeedMultiplier, float EmissionScale, bool WindAffected, bool WindDirectionEmission,
    bool ApplyWind)
{
    /// <summary>
    /// The signature before the wind direction and the push flag: the direction is taken from <paramref name="wind"/> when it has a length, and
    /// the wind is not pushed.
    /// </summary>
    public ParticleEnvironment(Vector2 wind, float windSpeedMultiplier, float emissionScale, bool windAffected, bool windDirectionEmission)
        : this(wind, UnitDirection(wind), windSpeedMultiplier, emissionScale, windAffected, windDirectionEmission, false)
    {
    }

    /// <summary>
    /// The deconstruction before the wind direction and the push flag.
    /// </summary>
    public void Deconstruct(out Vector2 wind, out float windSpeedMultiplier, out float emissionScale, out bool windAffected,
        out bool windDirectionEmission)
    {
        wind = Wind;
        windSpeedMultiplier = WindSpeedMultiplier;
        emissionScale = EmissionScale;
        windAffected = WindAffected;
        windDirectionEmission = WindDirectionEmission;
    }

    /// <summary>
    /// The one way to make a wind vector a unit direction: <paramref name="wind"/> normalised, +x when it has no length (the weather's wind state
    /// keeps a direction at speed 0).
    /// </summary>
    public static Vector2 UnitDirection(Vector2 wind) => wind.LengthSquared() > 1e-12f ? Vector2.Normalize(wind) : Vector2.UnitX;

    /// <summary>
    /// No wind and every emission at its script rate.
    /// </summary>
    public static readonly ParticleEnvironment None = new(Vector2.Zero, Vector2.UnitX, 1, 1, false, false, false);
}

/// <summary>
/// The CPU simulation of one ParticleUniverse system (docs/formats/particle-universe.md "Simulation"): each technique has its own particle pool in
/// struct-of-arrays form, its emitters feed it, its affectors and observers change and end particles. Deterministic: the only random sources are the
/// seeded <see cref="System.Random"/> of the emissions and a hash of each particle's own seed (so the affector passes can run in parallel and give
/// the same result). Time advances only through <see cref="Advance"/>.
/// </summary>
public sealed class ParticleSimulation
{
    /// <summary>
    /// Particles above which an affector pass splits over the thread pool. Observed (2026-10-10): at 4000 particles (Heavy_Rain) the split gains
    /// nothing (0.47 ms a frame serial, 0.51 parallel) and, with the pool busy, makes the simulation wait for a helper that has not been scheduled;
    /// it pays from some 16000.
    /// </summary>
    const int ParallelThreshold = 16384;
    /// <summary>
    /// Slots a technique's pool starts with.
    /// </summary>
    const int InitialPool = 128;
    /// <summary>
    /// The longest step a single <see cref="Advance"/> takes; a longer interval is split.
    /// </summary>
    public const float MaxStep = 1f / 20;

    /// <summary>
    /// The seeded random source of the emissions.
    /// </summary>
    readonly Random _random;
    /// <summary>
    /// Each technique's particles and emitter state, in the system's technique order.
    /// </summary>
    readonly TechniqueState[] _techniques;

    /// <summary>
    /// The system being simulated.
    /// </summary>
    public PuSystemDef Definition { get; }
    /// <summary>
    /// The system's place in the world: the emitters' origin and the frame the observers compare positions in. Set it before <see cref="Advance"/>.
    /// </summary>
    public Vector3 Origin { get; set; }
    /// <summary>
    /// Where the coordinates of the simulation are in the world (added to a particle's position for the observers, which compare world positions).
    /// Zero when the simulation is in world coordinates itself.
    /// </summary>
    public Vector3 WorldOffset { get; set; }
    /// <summary>
    /// The system node's turn: the emitters' offsets and directions are rotated by it (identity for every effect but the host's one-shot bursts).
    /// </summary>
    public Quaternion Orientation { get; set; } = Quaternion.Identity;
    /// <summary>
    /// Multiplies the particles' sizes and the scale affectors' growth, and their lives (1 for every effect but the host's one-shot bursts).
    /// </summary>
    public float Size { get; set; } = 1;
    /// <summary>
    /// See <see cref="Size"/>.
    /// </summary>
    public float LifeScale { get; set; } = 1;
    /// <summary>
    /// The system node's uniform scale, as Particle Universe's system scale: it multiplies the system's <c>scale</c> and <c>scale_velocity</c>, so
    /// every place, shape, particle size and speed, and the technique's position (1 for every effect but a code mod's anchored one,
    /// docs/modding.md "Visual effects").
    /// </summary>
    public float Stretch { get; set; } = 1;

    /// <summary>
    /// The system's <c>scale</c> with the node's (<see cref="Stretch"/>).
    /// </summary>
    Vector3 Scale => Definition.Scale * Stretch;

    /// <summary>
    /// The system's <c>scale_velocity</c> with the node's (<see cref="Stretch"/>).
    /// </summary>
    float ScaleVelocity => Definition.ScaleVelocity * Stretch;
    /// <summary>
    /// The whole system keeps its particles in its node's frame, its place and its turn (as every technique's <c>keep_local</c>, and turned
    /// too): they move and turn with the node and are placed in the world when read (<see cref="Collect"/>). Off for every effect but a code
    /// mod's on a bone or weapon (docs/modding.md "Visual effects").
    /// </summary>
    public bool KeepLocal { get; set; }

    /// <summary>
    /// The technique's particles are in the node's frame (its own <c>keep_local</c>, or <see cref="KeepLocal"/>).
    /// </summary>
    bool Local(TechniqueState t) => KeepLocal || t.Def.KeepLocal;
    /// <summary>
    /// The system was stopped (an effect whose life is over): the emitters make nothing more and the particles live out.
    /// </summary>
    public bool EmissionStopped { get; set; }
    /// <summary>
    /// Seconds since the system started.
    /// </summary>
    public float Time { get; private set; }
    /// <summary>
    /// Whether <see cref="ApplyWind"/> has run once. The effect registers with the weather when it starts and is pushed the current wind then.
    /// </summary>
    bool _windApplied;
    /// <summary>
    /// How many particles all techniques hold now.
    /// </summary>
    public int ParticleCount => _techniques.Sum(t => t.Count);
    /// <summary>
    /// The system's techniques, as <see cref="TechniqueParticleCount"/> numbers them.
    /// </summary>
    public IReadOnlyList<PuTechniqueDef> Techniques => Definition.Techniques;

    /// <summary>
    /// A simulation of <paramref name="definition"/> at time 0 with no particles, its emissions drawn from <paramref name="seed"/>.
    /// </summary>
    public ParticleSimulation(PuSystemDef definition, int seed)
    {
        Definition = definition;
        _random = new Random(seed);
        _techniques = [.. definition.Techniques.Select(t => new TechniqueState(t))];
    }

    /// <summary>
    /// One emitter's running state.
    /// </summary>
    sealed class EmitterState
    {
        /// <summary>
        /// The emission carried over to the next step: the fraction of a particle, less 65536 for each burst a negative rate asked for
        /// (<see cref="Whole"/>).
        /// </summary>
        public float Accumulator;
        /// <summary>
        /// Whether the emitter's <c>duration</c> has been read for the first time (it starts switched on).
        /// </summary>
        public bool Started;
        /// <summary>
        /// Whether the emitter is switched off: its <c>duration</c> ran out and its <c>repeat_delay</c>, if it has one, is running.
        /// </summary>
        public bool Resting;
        /// <summary>
        /// Seconds left of the working part (it ends at 0 or below) or, while <see cref="Resting"/>, of the delay.
        /// </summary>
        public float Left;
        /// <summary>
        /// The <c>duration</c> the current working part was switched on with, in seconds (0 or less: it emits nothing).
        /// </summary>
        public float Cycle;
        /// <summary>
        /// Seconds since the emitter started; its rate is read at this time.
        /// </summary>
        public float Age;
        /// <summary>
        /// A <c>force_emission</c> emitter has thrown its one burst.
        /// </summary>
        public bool Forced;
        /// <summary>
        /// Whether at least one particle was emitted in the current <c>duration</c> cycle.
        /// </summary>
        public bool CycleEmitted;
        /// <summary>
        /// The direction a wind push reads: the script <c>direction</c> until the first push, then the unit direction that push stored
        /// (ParticleUniverse <c>setParticleDirection</c> writes the vector it is given back as the original).
        /// </summary>
        public Vector3 OriginalDirection;
        /// <summary>
        /// The unit direction particles leave along, before the cone.
        /// </summary>
        public Vector3 EmissionDirection;
    }

    /// <summary>
    /// One technique's particle pool, struct of arrays, with its emitters' and observers' state.
    /// </summary>
    sealed class TechniqueState
    {
        /// <summary>
        /// The technique.
        /// </summary>
        public readonly PuTechniqueDef Def;
        /// <summary>
        /// Each emitter's state, in the technique's emitter order.
        /// </summary>
        public readonly EmitterState[] Emitters;
        /// <summary>
        /// Each affector's live force, starting at the script <c>force_vector</c>. A wind push replaces the force of a <c>LinearForce</c> whose name
        /// contains <c>Wind</c>.
        /// </summary>
        public readonly Vector3[] Forces;
        /// <summary>
        /// The most particles the pool holds: the technique's visual quota.
        /// </summary>
        public int Capacity;
        /// <summary>
        /// How many particles are alive; they fill the arrays from index 0.
        /// </summary>
        public int Count;
        /// <summary>
        /// Per particle: position and velocity.
        /// </summary>
        public float[] X = [], Y = [], Z = [], Vx = [], Vy = [], Vz = [];
        /// <summary>
        /// Per particle: age and life in seconds, sizes, texture rotation and its speed.
        /// </summary>
        public float[] Age = [], Life = [], Width = [], Height = [], Depth = [], Rotation = [], RotationSpeed = [];
        /// <summary>
        /// Per particle: the colour, and the colour it was emitted with (for a multiplying colour affector).
        /// </summary>
        public float[] R = [], G = [], B = [], A = [], Er = [], Eg = [], Eb = [], Ea = [];
        /// <summary>
        /// Per particle: its random seed, which the parallel affector passes hash.
        /// </summary>
        public uint[] Seed = [];
        /// <summary>
        /// Per particle: its mass, read by a gravity affector (only drawn when the technique has one).
        /// </summary>
        public float[] Mass = [];
        /// <summary>
        /// Whether the technique has a gravity affector.
        /// </summary>
        public readonly bool HasGravity;
        /// <summary>
        /// Per particle: the index of the emitter that made it.
        /// </summary>
        public byte[] Emitter = [];
        /// <summary>
        /// Seconds since the observers last checked.
        /// </summary>
        public float ObserverClock;
        /// <summary>
        /// Per affector: the randomiser's time since it last moved the particles.
        /// </summary>
        public readonly float[] RandomiserClock;
        /// <summary>
        /// The technique's step count, mixed into the per-step hashes.
        /// </summary>
        public uint Step;
        /// <summary>
        /// Last step's vortex axis and centre (for <see cref="Collect"/> draw-ahead extrapolation on throttled units).
        /// </summary>
        public Vector3 VortexAxis, VortexCentre;
        /// <summary>
        /// Last step's vortex angular speed in radians per second (0 when no vortex ran).
        /// </summary>
        public float VortexOmega;
        /// <summary>
        /// Emitter exclusion mask of the last vortex affector (null when none are excluded).
        /// </summary>
        public bool[]? VortexExcluded;

        /// <summary>
        /// An empty pool for <paramref name="def"/>, sized for its first particles.
        /// </summary>
        public TechniqueState(PuTechniqueDef def)
        {
            Def = def;
            Emitters = [.. def.Emitters.Select(e => new EmitterState
            {
                OriginalDirection = e.Direction,
                EmissionDirection = e.Direction.LengthSquared() > 1e-12f ? Vector3.Normalize(e.Direction) : Vector3.UnitY,
            })];
            Forces = [.. def.Affectors.Select(a => a.Force)];
            RandomiserClock = new float[def.Affectors.Count];
            HasGravity = def.Affectors.Any(a => a.Type == PuAffectorType.Gravity);
            Capacity = Math.Max(def.VisualQuota, 0);
            Resize(Math.Min(Capacity, InitialPool));
        }

        /// <summary>
        /// The pool grows with the particles that exist (a quota of 3000 for a system that holds a few hundred costs a few hundred slots), up to the
        /// quota.
        /// </summary>
        public void Resize(int n)
        {
            Array.Resize(ref X, n);
            Array.Resize(ref Y, n);
            Array.Resize(ref Z, n);
            Array.Resize(ref Vx, n);
            Array.Resize(ref Vy, n);
            Array.Resize(ref Vz, n);
            Array.Resize(ref Age, n);
            Array.Resize(ref Life, n);
            Array.Resize(ref Width, n);
            Array.Resize(ref Height, n);
            Array.Resize(ref Depth, n);
            Array.Resize(ref Rotation, n);
            Array.Resize(ref RotationSpeed, n);
            Array.Resize(ref R, n);
            Array.Resize(ref G, n);
            Array.Resize(ref B, n);
            Array.Resize(ref A, n);
            Array.Resize(ref Er, n);
            Array.Resize(ref Eg, n);
            Array.Resize(ref Eb, n);
            Array.Resize(ref Ea, n);
            Array.Resize(ref Seed, n);
            Array.Resize(ref Emitter, n);
            Array.Resize(ref Mass, n);
        }

        /// <summary>
        /// Makes room for one more particle (the caller checked the quota).
        /// </summary>
        public void Grow()
        {
            if (Count < X.Length) return;
            Resize(Math.Min(Capacity, Math.Max(X.Length * 2, InitialPool)));
        }

        /// <summary>
        /// Removes particle <paramref name="i"/> by moving the last one into its place (the order is not kept).
        /// </summary>
        public void Remove(int i)
        {
            int last = --Count;
            if (i == last) return;
            X[i] = X[last];
            Y[i] = Y[last];
            Z[i] = Z[last];
            Vx[i] = Vx[last];
            Vy[i] = Vy[last];
            Vz[i] = Vz[last];
            Age[i] = Age[last];
            Life[i] = Life[last];
            Width[i] = Width[last];
            Height[i] = Height[last];
            Depth[i] = Depth[last];
            Rotation[i] = Rotation[last];
            RotationSpeed[i] = RotationSpeed[last];
            R[i] = R[last];
            G[i] = G[last];
            B[i] = B[last];
            A[i] = A[last];
            Er[i] = Er[last];
            Eg[i] = Eg[last];
            Eb[i] = Eb[last];
            Ea[i] = Ea[last];
            Seed[i] = Seed[last];
            Emitter[i] = Emitter[last];
            Mass[i] = Mass[last];
        }
    }

    #region Stepping

    /// <summary>
    /// Steps the system by <paramref name="dt"/> seconds (split into steps of at most <see cref="MaxStep"/>).
    /// </summary>
    public void Advance(float dt, in ParticleEnvironment environment)
    {
        while (dt > 1e-6f)
        {
            float step = Math.Min(dt, MaxStep);
            Step(step, environment);
            dt -= step;
        }
    }

    /// <summary>
    /// Pushes the wind onto the emitters and the <c>Wind</c> linear forces when the weather asks, and once when the system starts
    /// (docs/formats/weather.md "Wind on effects").
    /// </summary>
    public void PushWind(in ParticleEnvironment env)
    {
        if (!env.WindAffected) return;
        if (_windApplied && !env.ApplyWind) return;

        _windApplied = true;
        ApplyWind(env);
    }

    /// <summary>
    /// The system's fast-forward (<c>fast_forward time interval</c>) or <paramref name="seconds"/> when given: steps in the interval's size so a
    /// system starts with its particles in place.
    /// </summary>
    public void Prewarm(float seconds, in ParticleEnvironment environment, float interval = 1f / 30)
    {
        PushWind(environment);
        for (float t = 0; t < seconds; t += interval) Advance(Math.Min(interval, seconds - t), environment);
    }

    /// <summary>
    /// The longest a particle of this system lives (the largest end of an emitter's <c>time_to_live</c>), the natural time to prewarm.
    /// </summary>
    public static float LongestLife(PuSystemDef def) =>
        def.Techniques.SelectMany(t => t.Emitters).Select(e => e.Life.Range.Max).DefaultIfEmpty(0).Max();

    /// <summary>
    /// One step of <paramref name="dt"/> seconds: each enabled technique emits (unless stopped), ages, runs its affectors, moves and runs
    /// its observers.
    /// </summary>
    void Step(float dt, in ParticleEnvironment env)
    {
        Time += dt;
        foreach (var t in _techniques)
        {
            if (!t.Def.Enabled) continue;
            t.Step++;
            if (!EmissionStopped) Emit(t, dt, env);
            Age(t, dt);
            Affect(t, dt, env);
            Move(t, dt);
            Observe(t, dt);
        }
    }

    #endregion

    #region Emission

    /// <summary>
    /// Emits each working emitter's particles for <paramref name="dt"/>: its rate at its age times the emission scale, the fraction carried over, up
    /// to the quota. An emitter whose <c>duration</c> runs out in this step is switched off before it emits, so what it asked for is lost (the
    /// plugin's <c>ParticleTechnique::_emitParticles</c>, <b>Verified</b>, disassembly).
    /// </summary>
    void Emit(TechniqueState t, float dt, in ParticleEnvironment env)
    {
        var emitters = t.Def.Emitters;
        for (int e = 0; e < emitters.Count; e++)
        {
            var def = emitters[e];
            var st = t.Emitters[e];
            if (!def.Enabled || def.Type is PuEmitterType.Slave or PuEmitterType.Unknown) continue;
            st.Age += dt;
            if (!Working(def, st, dt)) continue;

            // A negative rate is kept: Requested turns it into bursts.
            float unscaled = def.Rate.Evaluate(st.Age, _random);
            float rate = unscaled * env.EmissionScale;
            int n = Requested(def, st, rate, unscaled, dt);
            if (Expired(def, st, dt)) continue;

            for (; n > 0 && t.Count < t.Capacity; n--) Spawn(t, e, def);
        }
    }

    /// <summary>
    /// The particles an emitter asks for this step (the plugin's <c>ParticleEmitter::_calculateRequestedParticles</c>, <b>Verified</b>, decompile):
    /// the rate times the step with the fraction carried over, as <see cref="Whole"/> counts it; a <c>force_emission</c> emitter throws the rate
    /// as a count once, at its first working step, then nothing (docs/formats/particle-universe.md). When a positive
    /// <see cref="ParticleEnvironment.EmissionScale"/> (particle density) would reduce a finite-duration or forced emitter below one particle even
    /// though the unscaled emitter would emit one, one particle is kept so low-rate effects such as Venge's sky beams do not vanish at low
    /// particle density.
    /// </summary>
    static int Requested(PuEmitterDef def, EmitterState st, float rate, float unscaled, float dt)
    {
        if (def.ForceEmission)
        {
            int burst = st.Forced ? 0 : Whole(rate);
            if (!st.Forced && burst == 0 && rate > 0 && unscaled >= 1) burst = 1;
            st.Forced = true;
            return burst;
        }

        if (!st.CycleEmitted && def.Duration is not null && rate > 0 && unscaled * st.Cycle >= 1 && rate * st.Cycle < 1.05f)
        {
            st.CycleEmitted = true;
            st.Accumulator = 0;
            return 1;
        }

        st.Accumulator += rate * dt;
        int n = Whole(st.Accumulator);
        st.Accumulator -= n;
        if (n > 0) st.CycleEmitted = true;
        return n;
    }

    /// <summary>
    /// The count the plugin takes from an emission <paramref name="amount"/> (<b>Verified</b>, disassembly): cut towards zero, then its low 16
    /// bits as an unsigned number. So -1 and below ask for 65535 particles (the quota caps them) where a positive amount asks for its whole
    /// part: an emitter whose rate swings below zero (FlameStarter's flames, <c>14 + 30 sin</c>) throws a burst each time its carried amount
    /// passes a whole number downwards instead of resting.
    /// </summary>
    static int Whole(float amount) => (int)((long)amount & 0xFFFF);

    /// <summary>
    /// The emitter's switch (the plugin's <c>ParticleEmitter::_initTimeBased</c> and the delay branch of
    /// <c>_calculateRequestedParticles</c>, <b>Verified</b>, disassembly): whether it is on this step. It starts on with its <c>duration</c>
    /// read at the system's age; once off, its <c>repeat_delay</c> (read at the system's age when it went off) runs, and the step that ends
    /// the delay switches it on with a new duration but emits nothing. An emitter without a duration is always on, one without a delay
    /// stays off.
    /// </summary>
    bool Working(PuEmitterDef def, EmitterState st, float dt)
    {
        if (def.Duration is not { } duration) return true;
        if (!st.Started)
        {
            st.Started = true;
            SwitchOn(duration, st, Time - dt);
        }
        if (!st.Resting) return true;
        if (def.RepeatDelay is null) return false;

        st.Left -= dt;
        if (st.Left <= 0) SwitchOn(duration, st, Time);
        return false;
    }

    /// <summary>
    /// Switches the emitter on with its <paramref name="duration"/> read at the system's age <paramref name="age"/>. A duration of 0 or less
    /// is kept: such a working part ends in its first step, before it emits (<see cref="Expired"/>).
    /// </summary>
    void SwitchOn(PuDynamic duration, EmitterState st, float age)
    {
        st.Resting = false;
        st.Cycle = duration.Evaluate(age, _random);
        st.Left = st.Cycle;
        st.CycleEmitted = false;
    }

    /// <summary>
    /// Takes the step off a working emitter's <c>duration</c> and, when none is left, switches it off: its <c>repeat_delay</c> starts, read at
    /// the system's age. Whether it went off, which loses what it asked for this step.
    /// </summary>
    bool Expired(PuEmitterDef def, EmitterState st, float dt)
    {
        if (def.Duration is null) return false;

        st.Left -= dt;
        if (st.Left > 0) return false;

        st.Resting = true;
        st.Left = def.RepeatDelay?.Evaluate(Time, _random) ?? 0;
        return true;
    }

    /// <summary>
    /// Makes one particle of emitter <paramref name="e"/>: its place, direction, speed, life, size, colour and seed.
    /// </summary>
    void Spawn(TechniqueState t, int emitterIndex, PuEmitterDef e)
    {
        var scale = Scale;
        Vector3 offset = SpawnOffset(e, scale);
        var direction = e.AutoDirection && offset.LengthSquared() > 1e-12f ? Vector3.Normalize(offset)
            : Cone(t.Emitters[emitterIndex].EmissionDirection, e.Angle.Evaluate(0, _random));
        if (!Orientation.IsIdentity && !KeepLocal) direction = Vector3.Transform(direction, Orientation);

        // The emitter's attributes are read at the system's age (Verified, the plugin's _initParticleVelocity / TimeToLive / Dimensions).
        float speed = e.Velocity.Evaluate(Time, _random) * ScaleVelocity;
        float life = Math.Max(e.Life.Evaluate(Time, _random) * LifeScale, 1e-3f);
        var (width, height, depth) = SpawnDimensions(t, e);
        var colour = SpawnColour(e);

        t.Grow();
        int i = t.Count++;
        var local = Placed(t.Def.Position * Stretch + e.Position * scale + offset);
        var p = Local(t) ? local : Origin + local;
        t.X[i] = p.X;
        t.Y[i] = p.Y;
        t.Z[i] = p.Z;
        t.Vx[i] = direction.X * speed;
        t.Vy[i] = direction.Y * speed;
        t.Vz[i] = direction.Z * speed;
        t.Age[i] = 0;
        t.Life[i] = life;
        t.Width[i] = width * scale.X * Size;
        t.Height[i] = height * scale.Y * Size;
        t.Depth[i] = depth * scale.Z * Size;
        t.R[i] = t.Er[i] = colour.X;
        t.G[i] = t.Eg[i] = colour.Y;
        t.B[i] = t.Eb[i] = colour.Z;
        t.A[i] = t.Ea[i] = colour.W;
        t.Seed[i] = (uint)_random.Next();
        t.Emitter[i] = (byte)emitterIndex;
        // Only a Gravity affector reads the mass; a draw for any other would change the random stream.
        t.Mass[i] = t.HasGravity ? e.Mass.Evaluate(Time, _random) : 1;
        t.Rotation[i] = 0;
        t.RotationSpeed[i] = 0;
        InitTextureRotation(t, i, e);
    }

    /// <summary>
    /// A new particle's place in the system node's frame (the technique's and emitter's positions plus the shape's offset, all scaled) turned
    /// by <see cref="Orientation"/>, unless the whole system keeps its particles in the node's frame (<see cref="KeepLocal"/>: turned when read).
    /// </summary>
    Vector3 Placed(Vector3 local) => Orientation.IsIdentity || KeepLocal ? local : Vector3.Transform(local, Orientation);

    /// <summary>
    /// The offset of a new particle from the emitter's centre, by the emitter's shape (one random draw or more, in the shape's order).
    /// </summary>
    Vector3 SpawnOffset(PuEmitterDef e, Vector3 scale)
    {
        Vector3 offset = Vector3.Zero;
        switch (e.Type)
        {
            case PuEmitterType.Box:
                offset = new Vector3(Centered() * e.BoxSize.X, Centered() * e.BoxSize.Y, Centered() * e.BoxSize.Z) * scale;
                break;
            case PuEmitterType.Circle:
                {
                    float angle = e.EmitRandom ? _random.NextSingle() * MathF.Tau : (Time / Math.Max(e.Step, 1e-3f)) % MathF.Tau;
                    offset = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (e.Radius * scale.X);
                    break;
                }

            case PuEmitterType.SphereSurface:
                {
                    float z = _random.NextSingle() * 2 - 1, a = _random.NextSingle() * MathF.Tau, r = MathF.Sqrt(Math.Max(1 - z * z, 0));
                    offset = new Vector3(r * MathF.Cos(a), z, r * MathF.Sin(a)) * (e.Radius * scale.X);
                    break;
                }

            case PuEmitterType.Line:
                offset = (e.End * _random.NextSingle()) * scale;
                break;
        }

        return offset;
    }

    /// <summary>
    /// The width, height and depth of a new particle: <c>all_particle_dimensions</c> is one draw for the three and wins over the per-axis sizes; each
    /// per-axis one draws its own. A size of 0 is not set (the plugin's setOwnDimensions): the game's pooled particle then keeps its last one, here
    /// the technique's default.
    /// </summary>
    (float Width, float Height, float Depth) SpawnDimensions(TechniqueState t, PuEmitterDef e)
    {
        float width, height, depth;
        if (e.AllDimensions is not null) width = height = depth = e.AllDimensions.Evaluate(Time, _random);
        else if (e.Width is null && e.Height is null && e.Depth is null)
            (width, height, depth) = (t.Def.DefaultWidth, t.Def.DefaultHeight, t.Def.DefaultDepth);
        else
            (width, height, depth) = (
                e.Width?.Evaluate(Time, _random) ?? 0,
                e.Height?.Evaluate(Time, _random) ?? 0,
                e.Depth?.Evaluate(Time, _random) ?? 0);

        if (width == 0) width = t.Def.DefaultWidth;
        if (height == 0) height = t.Def.DefaultHeight;
        if (depth == 0) depth = t.Def.DefaultDepth;
        return (width, height, depth);
    }

    /// <summary>
    /// The colour of a new particle: the emitter's colour, or a random blend of its start and end colours when it has both.
    /// </summary>
    Vector4 SpawnColour(PuEmitterDef e)
    {
        var colour = e.Colour;
        if (e.ColourStart is not null || e.ColourEnd is not null)
        {
            var a = e.ColourStart ?? e.Colour;
            var b = e.ColourEnd ?? e.Colour;
            colour = Vector4.Lerp(a, b, _random.NextSingle());
        }

        return colour;
    }

    /// <summary>
    /// Starts the particle's texture rotation from the first enabled texture-rotator affector that excludes no emitter of <paramref name="e"/>.
    /// </summary>
    void InitTextureRotation(TechniqueState t, int i, PuEmitterDef e)
    {
        foreach (var a in t.Def.Affectors)
        {
            if (a.Type != PuAffectorType.TextureRotator || !a.Enabled || a.ExcludedEmitters.Contains(e.Name)) continue;

            t.Rotation[i] = a.Rotation?.Evaluate(Time, _random) ?? 0;
            t.RotationSpeed[i] = TextureRotationSpeed(a, 0);
            break;
        }
    }

    /// <summary>
    /// A random value in -0.5..0.5.
    /// </summary>
    float Centered() => _random.NextSingle() - 0.5f;

    /// <summary>
    /// A random direction within <paramref name="halfAngle"/> degrees of <paramref name="axis"/> (uniform over the cap).
    /// </summary>
    Vector3 Cone(Vector3 axis, float halfAngle)
    {
        if (halfAngle <= 0) return axis;
        float cos = MathF.Cos(Math.Min(halfAngle, 180) * (MathF.PI / 180));
        float c = 1 + (cos - 1) * _random.NextSingle();
        float s = MathF.Sqrt(Math.Max(1 - c * c, 0)), phi = _random.NextSingle() * MathF.Tau;
        var helper = MathF.Abs(axis.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(axis, helper));
        var v = Vector3.Cross(axis, u);
        return axis * c + (u * MathF.Cos(phi) + v * MathF.Sin(phi)) * s;
    }

    #endregion

    #region Ageing, affectors and motion

    /// <summary>
    /// Ages every particle by <paramref name="dt"/> and removes those past their life.
    /// </summary>
    static void Age(TechniqueState t, float dt)
    {
        for (int i = t.Count - 1; i >= 0; i--)
        {
            t.Age[i] += dt;
            if (t.Age[i] >= t.Life[i]) t.Remove(i);
        }
    }

    /// <summary>
    /// Delegate invoked for a particle index slice <c>[lo, hi)</c> with caller-provided value state to avoid per-frame closure allocations.
    /// </summary>
    delegate void RangeBody<TState>(int lo, int hi, in TState state);

    /// <summary>
    /// Runs <paramref name="body"/> over 0..<paramref name="count"/>: at once below <see cref="ParallelThreshold"/>, else in 1024-particle chunks on
    /// the thread pool.
    /// </summary>
    static void ForRange<TState>(int count, in TState state, RangeBody<TState> body)
    {
        if (count < ParallelThreshold)
        {
            body(0, count, in state);
            return;
        }
        const int chunk = 1024;
        var captured = state;
        Parallel.For(0, (count + chunk - 1) / chunk, c => body(c * chunk, Math.Min((c + 1) * chunk, count), in captured));
    }

    /// <summary>
    /// Runs every enabled affector of the technique over its particles, in the technique's order: one pass per affector, skipping the particles of
    /// the emitters it excludes.
    /// </summary>
    void Affect(TechniqueState t, float dt, in ParticleEnvironment env)
    {
        t.VortexOmega = 0;
        t.VortexExcluded = null;
        var affectors = t.Def.Affectors;
        var emitters = t.Def.Emitters;
        for (int k = 0; k < affectors.Count; k++)
        {
            var a = affectors[k];
            if (!a.Enabled) continue;
            bool[]? excluded = null;
            if (a.ExcludedEmitters.Count > 0)
            {
                excluded = new bool[emitters.Count];
                for (int e = 0; e < emitters.Count; e++) excluded[e] = a.ExcludedEmitters.Contains(emitters[e].Name);
            }
            int n = t.Count;
            switch (a.Type)
            {
                case PuAffectorType.Colour when a.TimeColours.Count > 0:
                    AffectColour(t, a, excluded, n);
                    break;
                case PuAffectorType.Scale:
                    AffectScale(t, a, excluded, n, dt);
                    break;
                case PuAffectorType.TextureRotator:
                    AffectTextureRotator(t, a, excluded, n, dt);
                    break;
                case PuAffectorType.LinearForce:
                    AffectLinearForce(t, a, t.Forces[k], excluded, n, dt);
                    break;
                case PuAffectorType.Vortex:
                    AffectVortex(t, a, excluded, n, dt);
                    break;
                case PuAffectorType.Gravity:
                    AffectGravity(t, a, excluded, n, dt);
                    break;
                case PuAffectorType.Jet:
                    AffectJet(t, a, excluded, n, dt);
                    break;
                case PuAffectorType.SineForce:
                    AffectSineForce(t, a, excluded, n, dt);
                    break;
                case PuAffectorType.Randomiser:
                    AffectRandomiser(t, k, a, excluded, n, dt);
                    break;
            }
        }
    }

    /// <summary>
    /// The colour affector: the particle's colour from the time ramp at its life fraction, times its emitted colour with <c>multiply</c>.
    /// </summary>
    static void AffectColour(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n)
    {
        ForRange(n, (t, a, excluded), static (int lo, int hi, in (TechniqueState t, PuAffectorDef a, bool[]? excluded) s) =>
        {
            var t = s.t;
            var a = s.a;
            var excluded = s.excluded;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;
                var c = Ramp(a.TimeColours, t.Age[i] / t.Life[i]);
                if (a.MultiplyColour) c *= new Vector4(t.Er[i], t.Eg[i], t.Eb[i], t.Ea[i]);
                t.R[i] = c.X;
                t.G[i] = c.Y;
                t.B[i] = c.Z;
                t.A[i] = c.W;
            }
        });
    }

    /// <summary>
    /// The scale affector: grows (or shrinks) the particle's dimensions by its rates.
    /// </summary>
    void AffectScale(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        var scaleStep = Scale * (dt * Size);
        ForRange(n, (t, a, excluded, scaleStep, Time), static (int lo, int hi, in (TechniqueState t, PuAffectorDef a, bool[]? excluded, Vector3 s, float time) st) =>
        {
            var t = st.t;
            var a = st.a;
            var excluded = st.excluded;
            var s = st.s;
            float time = st.time;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;
                // The scale is a rate: units per second, times the system scale, added to the size; xyz_scale alone when it is
                // given, else x / y / z; read at the life fraction or the system's age. A size that would not stay above 0 is
                // left as it was (Verified, the plugin's ScaleAffector::_affect and setOwnDimensions).
                float f = a.SinceStartSystem ? time : t.Age[i] / t.Life[i];
                float rx, ry, rz;
                if (a.ScaleXyz is not null) rx = ry = rz = a.ScaleXyz.Evaluate(f);
                else
                    (rx, ry, rz) = (a.ScaleX?.Evaluate(f) ?? 0, a.ScaleY?.Evaluate(f) ?? 0, a.ScaleZ?.Evaluate(f) ?? 0);
                float w = t.Width[i] + rx * s.X, h = t.Height[i] + ry * s.Y, d = t.Depth[i] + rz * s.Z;
                if (w > 0) t.Width[i] = w;
                if (h > 0) t.Height[i] = h;
                if (d > 0) t.Depth[i] = d;
            }
        });
    }

    /// <summary>
    /// The plugin samples angular velocity in radians per second at the particle's life fraction.
    /// </summary>
    float TextureRotationSpeed(PuAffectorDef a, float fraction) => a.RotationSpeed?.Evaluate(fraction, _random) ?? 10;

    /// <summary>
    /// Only use_own_rotation keeps the speed sampled on emission. Sample in particle order for the simulation's seeded random stream.
    /// </summary>
    void AffectTextureRotator(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        for (int i = 0; i < n; i++)
        {
            if (excluded?[t.Emitter[i]] == true) continue;

            if (!a.UseOwnRotation) t.RotationSpeed[i] = TextureRotationSpeed(a, t.Age[i] / t.Life[i]);

            t.Rotation[i] += t.RotationSpeed[i] * dt;
            if (t.Rotation[i] > MathF.Tau) t.Rotation[i] -= MathF.Tau;
        }
    }

    /// <summary>
    /// The linear force: adds the force to the velocity, or with <c>average</c> moves the velocity halfway to it.
    /// </summary>
    static void AffectLinearForce(TechniqueState t, PuAffectorDef a, Vector3 force, bool[]? excluded, int n, float dt)
    {
        var f = force * dt;
        bool average = a.AverageForce;
        ForRange(n, (t, force, f, excluded, average), static (int lo, int hi, in (TechniqueState t, Vector3 force, Vector3 f, bool[]? excluded, bool average) s) =>
        {
            var t = s.t;
            var force = s.force;
            var f = s.f;
            var excluded = s.excluded;
            bool average = s.average;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;
                if (average)
                {
                    // "average": the velocity moves halfway towards the force vector's direction at its strength
                    t.Vx[i] = (t.Vx[i] + force.X) * 0.5f;
                    t.Vy[i] = (t.Vy[i] + force.Y) * 0.5f;
                    t.Vz[i] = (t.Vz[i] + force.Z) * 0.5f;
                }
                else
                {
                    t.Vx[i] += f.X;
                    t.Vy[i] += f.Y;
                    t.Vz[i] += f.Z;
                }
            }
        });
    }

    /// <summary>
    /// One weather wind push (<c>FUN_1404077c0</c>, <c>FUN_140407610</c>): with <c>wind direction emission</c>, each emitter keeps its original Y and
    /// takes the unit wind's X and Z, then that vector is normalised and stored as the new original; each <c>LinearForce</c> whose name contains
    /// <c>Wind</c> gets the wind direction times the speed times <c>wind speed mult</c>.
    /// </summary>
    void ApplyWind(in ParticleEnvironment env)
    {
        var wind = ParticleEnvironment.UnitDirection(env.WindDirection);
        var force = new Vector3(wind.X, 0, wind.Y) * (env.Wind.Length() * env.WindSpeedMultiplier);
        foreach (var t in _techniques)
        {
            if (env.WindDirectionEmission)
            {
                for (int e = 0; e < t.Emitters.Length; e++)
                {
                    var st = t.Emitters[e];
                    var rewritten = new Vector3(wind.X, st.OriginalDirection.Y, wind.Y);
                    if (rewritten.LengthSquared() > 1e-12f) rewritten = Vector3.Normalize(rewritten);
                    st.OriginalDirection = rewritten;
                    st.EmissionDirection = rewritten;
                }
            }

            var affectors = t.Def.Affectors;
            for (int k = 0; k < affectors.Count; k++)
            {
                var a = affectors[k];
                if (a.Type == PuAffectorType.LinearForce && a.Name.Contains("Wind", StringComparison.Ordinal)) t.Forces[k] = force;
            }
        }
    }

    /// <summary>
    /// The vortex: turns the particle's position and velocity about the affector's axis.
    /// </summary>
    void AffectVortex(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        float axisLen = a.Axis.Length();
        if (axisLen <= 1e-6f) return;
        var axis = a.Axis / axisLen;
        var centre = Origin + a.Position * Scale;
        if (Local(t)) centre = a.Position * Scale;
        // The plugin's VortexAffector::setRotationVector / _preProcessParticles (Verified, Plugin_ParticleUniverse_x64.dll) keeps rotation_axis
        // unnormalised and passes it to Ogre::Quaternion::FromAngleAxis (OgreMain_x64.dll, also unnormalised), so the effective angular rate scales
        // by |axis| (Permanent-dust-storm and DesertCloudStorm use rotation_axis 0 0.004 0 with rotation_speed up to 2.99 -> ~0.012 rad/s).
        // Multiplying omega by |axis| on the unit axis matches that rate while keeping rigid unit-quaternion steps during catch-up.
        float omega = (a.RotationSpeed?.Evaluate(Time, _random) ?? 0) * axisLen;
        t.VortexAxis = axis;
        t.VortexCentre = centre;
        t.VortexOmega = omega;
        t.VortexExcluded = excluded;
        var q = Quaternion.CreateFromAxisAngle(axis, omega * dt);
        ForRange(n, (t, excluded, centre, q), static (int lo, int hi, in (TechniqueState t, bool[]? excluded, Vector3 centre, Quaternion q) s) =>
        {
            var t = s.t;
            var excluded = s.excluded;
            var centre = s.centre;
            var q = s.q;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;
                var p = Vector3.Transform(new Vector3(t.X[i], t.Y[i], t.Z[i]) - centre, q) + centre;
                t.X[i] = p.X;
                t.Y[i] = p.Y;
                t.Z[i] = p.Z;
                var v = Vector3.Transform(new Vector3(t.Vx[i], t.Vy[i], t.Vz[i]), q);
                t.Vx[i] = v.X;
                t.Vy[i] = v.Y;
                t.Vz[i] = v.Z;
            }
        });
    }

    /// <summary>
    /// The gravity affector: pulls the particle towards the affector's position.
    /// </summary>
    void AffectGravity(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        // The plugin's GravityAffector::_affect (Verified): the direction gains d * (scale velocity * gravity * the particle's
        // mass * the affector's mass / |d|^2) * dt, d the vector to the affector's place (nothing at d = 0). The motion step then
        // multiplies the direction by the scale velocity again, and the velocities here are those moved distances, so the pull is
        // scale velocity squared in all.
        var centre = (Local(t) ? Vector3.Zero : Origin) + a.Position * Scale;
        float g = a.Strength?.Evaluate(0) ?? 0;
        float pull = ScaleVelocity * ScaleVelocity * g * a.MassAffector * dt;
        ForRange(n, (t, excluded, centre, pull), static (int lo, int hi, in (TechniqueState t, bool[]? excluded, Vector3 centre, float pull) s) =>
        {
            var t = s.t;
            var excluded = s.excluded;
            var centre = s.centre;
            float pull = s.pull;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;

                var d = centre - new Vector3(t.X[i], t.Y[i], t.Z[i]);
                float r2 = d.LengthSquared();
                if (!(r2 > 0)) continue;

                var dv = d * (pull * t.Mass[i] / r2);
                t.Vx[i] += dv.X;
                t.Vy[i] += dv.Y;
                t.Vz[i] += dv.Z;
            }
        });
    }

    /// <summary>
    /// The jet: speeds the particle up along its direction of travel.
    /// </summary>
    static void AffectJet(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        float acc = a.Strength?.Evaluate(0) ?? 0;
        ForRange(n, (t, excluded, acc * dt), static (int lo, int hi, in (TechniqueState t, bool[]? excluded, float step) s) =>
        {
            var t = s.t;
            var excluded = s.excluded;
            float step = s.step;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;
                var v = new Vector3(t.Vx[i], t.Vy[i], t.Vz[i]);
                float len = v.Length();
                if (len < 1e-4f) continue;
                v += v / len * step;
                t.Vx[i] = v.X;
                t.Vy[i] = v.Y;
                t.Vz[i] = v.Z;
            }
        });
    }

    /// <summary>
    /// The sine force: adds the force vector times a sine of the system's age at the particle's own frequency.
    /// </summary>
    void AffectSineForce(TechniqueState t, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        // force_vector · sin(2π f t) with f between min and max frequency by the particle's own seed (Unknown: the exact form).
        float tt = Time;
        ForRange(n, (t, a, excluded, tt, dt), static (int lo, int hi, in (TechniqueState t, PuAffectorDef a, bool[]? excluded, float tt, float dt) s) =>
        {
            var t = s.t;
            var a = s.a;
            var excluded = s.excluded;
            float tt = s.tt;
            float dt = s.dt;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;
                float f = a.MinFrequency + (a.MaxFrequency - a.MinFrequency) * Hash01(t.Seed[i]);
                var dv = a.Force * (MathF.Sin(MathF.Tau * f * tt) * dt);
                t.Vx[i] += dv.X;
                t.Vy[i] += dv.Y;
                t.Vz[i] += dv.Z;
            }
        });
    }

    /// <summary>
    /// The randomiser (affector <paramref name="k"/> of the technique, whose clock it keeps): nudges the particle's position by a random amount.
    /// </summary>
    void AffectRandomiser(TechniqueState t, int k, PuAffectorDef a, bool[]? excluded, int n, float dt)
    {
        // The plugin's Randomiser (Verified, _preProcessParticles / _affect / constructor): once the time passed since the last
        // kick exceeds time_step (every update when 0), each particle gets a uniform random value of up to max_deviation per axis
        // added to its DIRECTION (random_direction, true by default and set by no script), not scaled by anything; with
        // random_direction false its position moves by it, times the system scale. The direction is what the motion step
        // multiplies by the scale velocity, so as a velocity here the kick takes that factor. One kick per update, so the walk
        // depends on the update rate as the original does; a step off 1/60 s keeps the variance of a 60 Hz run (Engine choice).
        float stepTime = a.TimeStep;
        float rate = 1;
        if (stepTime > 0)
        {
            t.RandomiserClock[k] += dt;
            if (t.RandomiserClock[k] <= stepTime) return;

            t.RandomiserClock[k] -= stepTime;
        }
        else
        {
            rate = MathF.Sqrt(Math.Min(dt * 60, 4));
        }

        uint step = t.Step * 2654435761u + (uint)k * 40503u;
        bool kick = a.RandomDirection;
        var dev = a.MaxDeviation * (kick ? ScaleVelocity * rate : rate);
        var place = kick ? Vector3.One : Scale;
        ForRange(n, (t, excluded, step, kick, dev, place), static (int lo, int hi, in (TechniqueState t, bool[]? excluded, uint step, bool kick, Vector3 dev, Vector3 place) st) =>
        {
            var t = st.t;
            var excluded = st.excluded;
            uint step = st.step;
            bool kick = st.kick;
            var dev = st.dev;
            var place = st.place;
            for (int i = lo; i < hi; i++)
            {
                if (excluded?[t.Emitter[i]] == true) continue;

                uint s = t.Seed[i] ^ step;
                float x = (Hash01(s * 3 + 1) * 2 - 1) * dev.X * place.X;
                float y = (Hash01(s * 3 + 2) * 2 - 1) * dev.Y * place.Y;
                float z = (Hash01(s * 3 + 3) * 2 - 1) * dev.Z * place.Z;
                if (kick)
                {
                    t.Vx[i] += x;
                    t.Vy[i] += y;
                    t.Vz[i] += z;
                }
                else
                {
                    t.X[i] += x;
                    t.Y[i] += y;
                    t.Z[i] += z;
                }
            }
        });
    }

    /// <summary>
    /// The colour at life fraction <paramref name="f"/> between the sorted keys, linearly; the end keys hold outside them.
    /// </summary>
    static Vector4 Ramp(IReadOnlyList<(float Time, Vector4 Colour)> points, float f)
    {
        if (f <= points[0].Time) return points[0].Colour;
        for (int i = 1; i < points.Count; i++)
            if (f <= points[i].Time)
            {
                float span = points[i].Time - points[i - 1].Time;
                return span <= 1e-9f ? points[i].Colour : Vector4.Lerp(points[i - 1].Colour, points[i].Colour, (f - points[i - 1].Time) / span);
            }
        return points[^1].Colour;
    }

    /// <summary>
    /// Moves every particle by its velocity for <paramref name="dt"/>. Wind reaches a wind-affected system through its emitters and its
    /// <c>Wind</c> linear forces, not by sliding live particles.
    /// </summary>
    static void Move(TechniqueState t, float dt)
    {
        ForRange(t.Count, (t, dt), static (int lo, int hi, in (TechniqueState t, float dt) s) =>
        {
            var t = s.t;
            float dt = s.dt;
            for (int i = lo; i < hi; i++)
            {
                t.X[i] += t.Vx[i] * dt;
                t.Y[i] += t.Vy[i] * dt;
                t.Z[i] += t.Vz[i] * dt;
            }
        });
    }

    #endregion

    #region Observers

    /// <summary>
    /// Runs the observers with a DoExpire handler: an OnPosition or OnTime condition that holds removes the particle.
    /// </summary>
    void Observe(TechniqueState t, float dt)
    {
        t.ObserverClock += dt;
        foreach (var o in t.Def.Observers)
        {
            if (!o.Enabled || !o.Handlers.Contains("DoExpire")) continue;
            if (o.Interval > 0 && t.ObserverClock < o.Interval) continue;
            if (o.Type == PuObserverType.OnPosition && o.Axis >= 0)
            {
                // The particle's own position: world space unless the technique keeps its particles local (Observed: the plugin compares the position
                // attribute).
                float shift = Local(t) ? 0 : o.Axis switch { 0 => WorldOffset.X, 1 => WorldOffset.Y, _ => WorldOffset.Z };
                var axis = o.Axis switch { 0 => t.X, 1 => t.Y, _ => t.Z };
                for (int i = t.Count - 1; i >= 0; i--)
                {
                    float v = axis[i] + shift;
                    bool hit = o.Compare == PuCompare.LessThan ? v < o.Value
                        : o.Compare == PuCompare.GreaterThan ? v > o.Value
                        : Math.Abs(v - o.Value) < 1e-3f;
                    if (hit)
                        t.Remove(i);
                }
            }
            else if (o.Type == PuObserverType.OnTime)
            {
                // Expires particles by age (or the system's age with since_start_system).
                for (int i = t.Count - 1; i >= 0; i--)
                {
                    float v = o.SinceStartSystem ? Time : t.Age[i];
                    if (o.Compare == PuCompare.GreaterThan ? v > o.Value : o.Compare == PuCompare.LessThan && v < o.Value)
                        t.Remove(i);
                }
            }
        }
        if (t.Def.Observers.Count > 0 && t.ObserverClock >= Math.Max(t.Def.Observers.Max(o => o.Interval), 0))
            t.ObserverClock = 0;
    }

    #endregion

    #region Re-basing and wrapping (camera groups)

    /// <summary>
    /// Moves every world-space particle by <paramref name="delta"/> (re-basing the simulation's coordinates; the caller shifts <see cref="Origin"/>
    /// alike).
    /// </summary>
    public void Translate(Vector3 delta)
    {
        foreach (var t in _techniques)
        {
            if (Local(t)) continue;
            for (int i = 0; i < t.Count; i++)
            {
                t.X[i] += delta.X;
                t.Y[i] += delta.Y;
                t.Z[i] += delta.Z;
            }
        }
    }

    /// <summary>
    /// Keeps the world-space particles of every technique in the cube of half-extent <paramref name="halfExtent"/> round <paramref name="centre"/> by
    /// wrapping them modulo its edge (docs/formats/weather.md "Spawning": the camera group's cube); local particles are left alone.
    /// </summary>
    public void Wrap(Vector3 centre, float halfExtent)
    {
        float edge = halfExtent * 2;
        foreach (var t in _techniques)
        {
            if (Local(t)) continue;
            for (int i = 0; i < t.Count; i++)
            {
                t.X[i] = WrapAxis(t.X[i] - centre.X, halfExtent, edge) + centre.X;
                t.Y[i] = WrapAxis(t.Y[i] - centre.Y, halfExtent, edge) + centre.Y;
                t.Z[i] = WrapAxis(t.Z[i] - centre.Z, halfExtent, edge) + centre.Z;
            }
        }
    }

    /// <summary>
    /// The global effect's wrap (docs/formats/weather.md "GLOBAL"; Verified (decompiled), the game's ParticleWrapExtern): a particle farther than
    /// <paramref name="radius"/> from <paramref name="centre"/> is first moved 1.5 radius along <paramref name="ahead"/> (the camera's direction of
    /// movement, zero when it stands still), so a moving camera meets it again ahead; if it is then still √1.5 radius or more from the centre it is
    /// put at a random place within ±<paramref name="radius"/> of the centre in x and z, at the centre's height. No particle stays above
    /// <paramref name="maxHeight"/> (infinity: no limit).
    /// </summary>
    public void WrapSphere(Vector3 centre, float radius, float maxHeight, Vector3 ahead, int salt)
    {
        float r2 = radius * radius, far2 = r2 * 1.5f;
        var shift = ahead * (radius * 1.5f);
        foreach (var t in _techniques)
        {
            if (Local(t)) continue;
            for (int i = 0; i < t.Count; i++)
            {
                float dx = t.X[i] - centre.X, dy = t.Y[i] - centre.Y, dz = t.Z[i] - centre.Z;
                if (dx * dx + dy * dy + dz * dz > r2)
                {
                    t.X[i] += shift.X;
                    t.Y[i] += shift.Y;
                    t.Z[i] += shift.Z;
                    dx += shift.X;
                    dy += shift.Y;
                    dz += shift.Z;
                    if (dx * dx + dy * dy + dz * dz >= far2)
                    {
                        uint s = t.Seed[i] ^ (uint)salt * 2246822519u ^ t.Step * 3266489917u;
                        t.X[i] = centre.X + (Hash01(s * 3 + 1) * 2 - 1) * radius;
                        t.Y[i] = centre.Y;
                        t.Z[i] = centre.Z + (Hash01(s * 3 + 2) * 2 - 1) * radius;
                    }
                }
                if (t.Y[i] > maxHeight) t.Y[i] = maxHeight;
            }
        }
    }

    /// <summary>
    /// <paramref name="v"/> wrapped into -<paramref name="half"/>..<paramref name="half"/> modulo <paramref name="edge"/>.
    /// </summary>
    static float WrapAxis(float v, float half, float edge)
    {
        if (v >= -half && v < half) return v;
        float m = (v + half) % edge;
        if (m < 0) m += edge;
        return m - half;
    }

    #endregion

    #region Reading

    /// <summary>
    /// <paramref name="v"/> turned by <paramref name="turn"/> (untouched by the identity, so a world-space system reads as it did).
    /// </summary>
    static Vector3 Turned(Vector3 v, Quaternion turn) => turn.IsIdentity ? v : Vector3.Transform(v, turn);

    /// <summary>
    /// Technique <paramref name="index"/>'s particles into <paramref name="destination"/> (at least its <see cref="TechniqueParticleCount"/>
    /// long); returns how many were written. The colour is multiplied by <paramref name="tint"/> (rgb) and <paramref name="alpha"/>;
    /// <paramref name="worldOffset"/> is added to every position (the sim keeps small numbers near its own origin; the caller adds where that origin
    /// is).
    /// </summary>
    /// <param name="ahead">Seconds the particles are drawn ahead along their velocity, vortex orbit and texture rotation (time queued but not
    /// yet simulated, so a unit stepped at a lower rate still moves smoothly every frame).</param>
    public int Collect(int index, Span<ParticleInstance> destination, Vector3 tint, float alpha, Vector3 worldOffset = default, float ahead = 0)
    {
        var t = _techniques[index];
        int n = Math.Min(t.Count, destination.Length);
        var offset = (Local(t) ? Origin : Vector3.Zero) + worldOffset;
        var turn = KeepLocal ? Orientation : Quaternion.Identity;
        bool hasAhead = ahead > 1e-6f;
        bool hasVortex = hasAhead && MathF.Abs(t.VortexOmega) > 1e-6f;
        var vortexQ = hasVortex ? Quaternion.CreateFromAxisAngle(t.VortexAxis, t.VortexOmega * ahead) : Quaternion.Identity;
        for (int i = 0; i < n; i++)
        {
            var p = new Vector3(t.X[i], t.Y[i], t.Z[i]);
            var v = new Vector3(t.Vx[i], t.Vy[i], t.Vz[i]);
            if (hasVortex && t.VortexExcluded?[t.Emitter[i]] != true)
            {
                p = Vector3.Transform(p - t.VortexCentre, vortexQ) + t.VortexCentre;
                v = Vector3.Transform(v, vortexQ);
            }
            if (hasAhead) p += v * ahead;
            var turnedV = Turned(v, turn);
            float len = turnedV.Length();
            destination[i] = new ParticleInstance
            {
                Position = Turned(p, turn) + offset,
                Rotation = t.Rotation[i] + t.RotationSpeed[i] * ahead,
                Direction = len > 1e-4f ? turnedV / len : Vector3.Zero,
                Width = t.Width[i],
                Height = t.Height[i],
                Depth = t.Depth[i],
                Colour = new Vector4(t.R[i] * tint.X, t.G[i] * tint.Y, t.B[i] * tint.Z, t.A[i] * alpha),
            };
        }
        return n;
    }

    /// <summary>
    /// How many particles technique <paramref name="index"/> holds now.
    /// </summary>
    public int TechniqueParticleCount(int index) => _techniques[index].Count;

    /// <summary>
    /// The time technique <paramref name="index"/>'s particles take to travel their own larger side, in seconds: the sum of the larger sides over
    /// the sum of the speeds (infinity when none moves). A spark leaves its own place within a frame or two; a flame's sprite stays in it.
    /// </summary>
    public float CrossingTime(int index)
    {
        var t = _techniques[index];
        double sides = 0, speeds = 0;
        for (int i = 0; i < t.Count; i++)
        {
            sides += Math.Max(t.Width[i], t.Height[i]);
            speeds += new Vector3(t.Vx[i], t.Vy[i], t.Vz[i]).Length();
        }

        return speeds > 0 ? (float)(sides / speeds) : float.PositiveInfinity;
    }

    /// <summary>
    /// Particle positions of a technique (for tests): copies of x, y, z.
    /// </summary>
    public (float[] X, float[] Y, float[] Z) Positions(int index)
    {
        var t = _techniques[index];
        return (t.X[..t.Count], t.Y[..t.Count], t.Z[..t.Count]);
    }

    /// <summary>
    /// Copies of technique <paramref name="index"/>'s particle ages and lives (for tests).
    /// </summary>
    public (float[] Age, float[] Life) Ages(int index)
    {
        var t = _techniques[index];
        return (t.Age[..t.Count], t.Life[..t.Count]);
    }

    #endregion

    /// <summary>
    /// A hash of <paramref name="x"/> in [0, 1) (the particles' own random numbers, so parallel passes stay deterministic).
    /// </summary>
    static float Hash01(uint x)
    {
        x ^= x >> 16;
        x *= 0x7feb352d;
        x ^= x >> 15;
        x *= 0x846ca68b;
        x ^= x >> 16;
        return (x >> 8) * (1f / (1 << 24));
    }
}