using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using Meitou.Simulation.Ragdolls;

using Meitou.Game.Host.WorldSync;

namespace Meitou.Game.Title;

/// <summary>
/// A presentation-only road skirmish. Its world has no population streaming, needs, crimes or save connection.
/// </summary>
sealed class TitleBattle : IDisposable
{
    /// <summary>
    /// How much larger than life the fighters are drawn, and their spacing round each centre.
    /// </summary>
    internal const float DisplayScale = 2.5f;

    /// <summary>
    /// How much larger than the gameplay burst the title's parry sparks are: the fight is 1400-1800 units from the eye, where a
    /// gameplay spark (0.3 units) is under a pixel.
    /// </summary>
    internal const float SparkSize = 2f;

    /// <summary>
    /// The fighters' draw-distance multiple: the shortest NPC View Range times this is the longest, so the staged fight shows (and the title's
    /// loading, which waits for its looks, ends) whatever the range.
    /// </summary>
    const float DrawReach = CharacterRenderer.MaxDrawDistance / CharacterRenderer.MinDrawDistance;

    /// <summary>
    /// How much larger again the ambush's Beak Thing is drawn than the fighters: a giant even beside them.
    /// </summary>
    const float BeakSize = 1.6f;

    /// <summary>
    /// Every body part of a fighter the Beak Thing struck down shows the most blood.
    /// </summary>
    const ulong BloodSoaked = ulong.MaxValue;

    /// <summary>
    /// The fight's own world (combat, animation and the pairs' spacing only).
    /// </summary>
    readonly World _world;

    /// <summary>
    /// The fight's own world (the tests read it).
    /// </summary>
    internal World FightWorld => _world;

    /// <summary>
    /// Each side's character template and faction index.
    /// </summary>
    internal readonly record struct Side(string Record, int Faction);

    /// <summary>
    /// The seasonal cast, absent from the road fight.
    /// </summary>
    readonly AshlandsSwarm? _swarm;

    /// <summary>
    /// The clips the fighters' layers name.
    /// </summary>
    readonly AnimationLibrary _library;

    /// <summary>
    /// Number of fighters sharing a centre.
    /// </summary>
    readonly int _groupSize;

    /// <summary>
    /// Scale both bodies and their separation about the group centre.
    /// </summary>
    readonly float _scale;

    /// <summary>
    /// The fight centres on the ground, one per group.
    /// </summary>
    readonly IReadOnlyList<Vector3> _centres;

    /// <summary>
    /// Seconds left over after the last whole tick, for the drawing's interpolation.
    /// </summary>
    double _remainder;

    /// <summary>
    /// The blows landed since the last <see cref="Advance"/> (the world's display-only hit feed), for the easter egg.
    /// </summary>
    readonly ConcurrentQueue<CombatHit> _hits = new();

    /// <summary>
    /// The most parries kept waiting for a frame to throw their sparks on: a title that is not drawn, or has no particles, never takes them.
    /// </summary>
    const int MaxWaitingSparks = 32;

    /// <summary>
    /// The fighters that parried since the last drain (the world's display-only spark feed), the oldest dropped past
    /// <see cref="MaxWaitingSparks"/>.
    /// </summary>
    readonly ConcurrentQueue<CharacterId> _sparks = new();

    /// <summary>
    /// The easter egg: a rare blow throws its victim up in a twister.
    /// </summary>
    public TitleTornado Tornado { get; } = new();

    /// <summary>
    /// The other easter egg, a Beak Thing's ambush; null for a title without it. With it the fight is drawn to one scale round
    /// <see cref="TitleStage.Origin"/> rather than each pair round its centre, so the Beak Thing, the thrown and the fallen line up with
    /// the pairs.
    /// </summary>
    public TitleAmbush? Ambush { get; }

    /// <summary>
    /// The fight: its world with damage off and medical ticks off and each pair kept apart (<see cref="TitleSpacing"/>), a group of fighters at each
    /// centre, run 90 ticks in.
    /// </summary>
    TitleBattle(PopulationData data, Func<float, float, float> ground, IReadOnlyList<Vector3> centres,
        AnimationLengths lengths, AnimationLibrary library, Side defenders, Side attackers, AmbushCast? ambush, AshlandsSwarm? swarm)
    {
        _swarm = swarm;
        _library = library;
        _centres = swarm?.Centres ?? centres;
        _groupSize = swarm is null ? 2 : AshlandsSwarm.GroupSize;
        _scale = swarm is null ? DisplayScale : 2.85f;

        var options = data.BodyOptions with { GlobalDamageMultiplier = 0 };
        var rules = new CombatOptions { TickMedical = false, AttackSlots = swarm is null ? null : AshlandsSwarm.Thralls };
        var combat = new CombatSystem(data.Combat.Techniques, data.Combat.Constants, data.Bodies.Constants, options, lengths, rules);
        var animation = new AnimationSystem(library, lengths, data.Bodies.Constants.AnimationBlendRate, combat) { Rigs = ambush?.Rigs };
        Ambush = ambush is null ? null : new TitleAmbush(ambush.Stage, combat);

        _world = new(new WorldSettings { Seed = 173 }, new OpenGroundWalkability(ground), Systems(combat, animation, ambush, options));
        using var population = new PopulationSystem(data, new PopulationSettings { Background = false });
        try
        {
            if (swarm is not null) swarm.Spawn(_world, population, defenders, attackers);
            else
            {
                var fighters = SpawnPairs(population, defenders, attackers);
                if (Ambush is not null) Ambush.Cast(fighters, SpawnBeak(population, ambush!, attackers.Faction));
            }

            // Open on a fight already in progress, instead of all fighters drawing their weapons together.
            for (int i = 0; i < 90; i++) _world.RunTick();
            _world.CombatHitFeed = _hits;
            _world.BlockSparks = _sparks;
            Ambush?.Begin();
        }
        catch
        {
            _world.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The fight's systems: combat, animation and the pairs' spacing; with the ambush also the ambush first and the ragdolls after the animation.
    /// </summary>
    IEnumerable<ITickSystem> Systems(CombatSystem combat, AnimationSystem animation, AmbushCast? ambush, BodyOptions options)
    {
        if (Ambush is not null) yield return Ambush;

        yield return combat;
        yield return animation;

        if (ambush is not null)
        {
            var ragdolls = new RagdollSystem(ambush.Rigs, null, options);
            animation.Ragdolls = ragdolls;
            yield return ragdolls;
        }

        yield return new TitleSpacing(_centres.Count, _groupSize);
    }

    /// <summary>
    /// What the ambush needs of the title: its places, the rigs its fallen ragdoll with, and the Beak Thing's record.
    /// </summary>
    internal sealed record AmbushCast(TitleStage Stage, CharacterRigs Rigs, string Beak);

    /// <summary>
    /// A road fight or the seasonal swarm at <paramref name="centres"/>; null (said on stderr) when a character or faction record is missing.
    /// With <paramref name="ambush"/> (and <paramref name="rigs"/> and a Beak Thing record) a Beak Thing ambushes it (<see cref="TitleAmbush"/>).
    /// </summary>
    internal static TitleBattle? Create(PopulationData data, Func<float, float, float> ground, IReadOnlyList<Vector3> centres,
        AnimationLengths lengths, AnimationLibrary library, TitleStage? ambush, CharacterRigs? rigs, bool seasonal)
    {
        string? Record(string name) => data.Db.OfType(FcsRecordType.Character)
            .FirstOrDefault(r => r.BaseName == name)?.StringId;

        int Faction(string name) => data.Factions
            .Select((f, i) => (f, i))
            .FirstOrDefault(p => p.f.BaseName == name, (null!, -1))
            .i;

        var defender = seasonal ? "Tech Hunter" : "Paladin";
        var attacker = seasonal ? "Thrall" : "Dust Bandit";
        int allies = Faction(seasonal ? "Tech Hunters" : "The Holy Nation");
        int enemies = Faction(seasonal ? "Thrall Masters" : "Dust Bandits");
        if (Record(defender) is not { } first || Record(attacker) is not { } second || allies < 0 || enemies < 0 || data.PlayerFaction < 0)
        {
            Console.Error.WriteLine($"title     fight unavailable: missing {defender}, {attacker} or faction records");
            return null;
        }

        var cast = ambush is { } stage && rigs is not null && BeakRecord(data) is { } beak
            ? new AmbushCast(stage, rigs, beak)
            : null;
        var swarm = seasonal ? new AshlandsSwarm(data.Db, ground) : null;

        return new(data, ground, centres, lengths, library, new(first, allies), new(second, enemies), cast, swarm);
    }

    /// <summary>
    /// The base game's Beak Thing (an ANIMAL_CHARACTER record); null without one.
    /// </summary>
    static string? BeakRecord(PopulationData data) => data.Db.OfType(FcsRecordType.AnimalCharacter)
        .Where(r => r.Name == "Beak Thing" || r.BaseName == "Beak Thing")
        .Select(r => r.StringId)
        .FirstOrDefault();

    /// <summary>
    /// Real time, independent of the paused gameplay clock; bounded catch-up after a stalled frame. The blows landed meanwhile may throw their
    /// victims (<see cref="Tornado"/>).
    /// </summary>
    public void Advance(double seconds)
    {
        double step = Math.Clamp(seconds, 0, 0.25);
        _remainder += step;
        while (_remainder >= _world.TickSeconds)
        {
            _world.RunTick();
            _remainder -= _world.TickSeconds;
        }

        Tornado.Advance((float)step);
        while (_hits.TryDequeue(out var hit))
        {
            if (hit.Source == CombatHitSource.Melee && Ambush is null) Tornado.Hit(hit.Victim.Slot);
        }

        while (_sparks.Count > MaxWaitingSparks) _sparks.TryDequeue(out _);
    }

    /// <summary>
    /// Adds the fighters to <paramref name="list"/>: interpolated between the last two ticks, each group kept on its centre and drawn at the display
    /// scale, a fighter the twister threw lifted and spun (<see cref="Tornado"/>).
    /// </summary>
    internal void Fill(CharacterDrawList list, int parts)
    {
        if (_swarm is not null) _swarm.Hats = (parts & ChristmasState.Hats) != 0;

        var current = _world.Snapshot.Characters;
        var previous = _world.PreviousSnapshot.Characters;
        float alpha = (float)(_remainder / _world.TickSeconds);
        for (int i = 0; i < current.Count; i++) AddFighter(list, i, current, previous, alpha);
    }

    /// <summary>
    /// Adds fighter <paramref name="i"/> to <paramref name="list"/>, interpolated by <paramref name="alpha"/> between the last two ticks; the
    /// ambush's Beak Thing once gone is not drawn.
    /// </summary>
    void AddFighter(CharacterDrawList list, int i, IReadOnlyList<CharacterSnapshot> current, IReadOnlyList<CharacterSnapshot> previous,
        float alpha)
    {
        var c = current[i];
        if (c.Appearance is null || IsGoneBeak(c)) return;

        var before = previous.Count > i ? previous[i] : c;

        // A body thrown into its ragdoll, or getting up from it, is drawn where it is this tick (its place jumps to its root body and back).
        if ((before.Ragdoll is null) != (c.Ragdoll is null)) before = c;

        var position = Ambush is null ? DrawnPosition(i, current, previous, alpha) : StagedPosition(c, before, alpha);
        var (lift, spin) = Tornado.Place(i, position);
        position.Y += lift;

        float yaw = Simulation.Session.Interp.LerpAngle(before.Yaw, c.Yaw, alpha) + spin;
        var poses = new CharacterPose[CharacterPoseBlending.DrawnLayerCount(before, c)];
        CharacterPoseBlending.BlendLayers(before, c, alpha, poses, (float)_world.TickSeconds, _library);
        list.Add(Instance(i, c, position, yaw, poses));
    }

    /// <summary>
    /// Whether <paramref name="c"/> is the ambush's Beak Thing after it has gone.
    /// </summary>
    bool IsGoneBeak(CharacterSnapshot c) => Ambush is { Now: TitleAmbush.Step.Gone } gone && c.Id == gone.Beak;

    /// <summary>
    /// The draw key of fighter snapshot <paramref name="i"/> (the wanderer is <c>long.MinValue + 1</c>).
    /// </summary>
    internal static long DrawKey(int i) => long.MinValue + 2 + i;

    /// <summary>
    /// The draw key of <paramref name="id"/> in the current snapshot; false when that character is not in the fight.
    /// </summary>
    internal bool TryDrawKey(CharacterId id, out long key)
    {
        var current = _world.Snapshot.Characters;
        for (int i = 0; i < current.Count; i++)
        {
            if (current[i].Id != id) continue;
            key = DrawKey(i);
            return true;
        }

        key = 0;
        return false;
    }

    /// <summary>
    /// Takes one parry queued since the last drain; false when none remain.
    /// </summary>
    internal bool TryTakeBlockSpark(out CharacterId who) => _sparks.TryDequeue(out who);

    /// <summary>
    /// The draw instance of fighter <paramref name="i"/> (snapshot <paramref name="c"/>) at <paramref name="position"/> facing
    /// <paramref name="yaw"/>.
    /// </summary>
    CharacterInstance Instance(int i, CharacterSnapshot c, Vector3 position, float yaw, CharacterPose[] poses)
    {
        bool beak = Ambush is { } giant && c.Id == giant.Beak;
        bool bloodied = Ambush?.Bloodied(c.Id.Slot) == true;
        var look = _swarm?.Look(i, c) ?? c.Appearance!;

        return new CharacterInstance(DrawKey(i), look, position, yaw, poses)
        {
            WeaponDrawn = c.WeaponDrawn,
            RangedDrawn = c.RangedDrawn,
            BackDrawn = c.BackDrawn,
            Shots = c.CrossbowShots,
            Scale = c.Scale * _scale * (beak ? BeakSize : 1),
            DrawDistanceScale = DrawReach,
            FullRateAnimation = true,
            Ik = Rendering.Characters.CharacterIkMode.Full,
            Bones = c.Ragdoll,
            Blood = bloodied ? BloodSoaked : 0,
        };
    }

    /// <summary>
    /// Where character <paramref name="c"/> stands drawn in an ambushed fight: its place between the ticks moved to the one scale round the stage's
    /// origin (<see cref="TitleStage"/>), its height over the ground grown with it; the Beak Thing on its run climbs to the wanderer's plateau.
    /// </summary>
    Vector3 StagedPosition(CharacterSnapshot c, CharacterSnapshot before, float alpha)
    {
        var stage = Ambush!.Stage;
        var world = Vector3.Lerp(before.Position, c.Position, alpha);
        var across = stage.Drawn(world);

        float ground = _world.Walkability.GroundHeight(across.X, across.Y);
        float over = world.Y - _world.Walkability.GroundHeight(world.X, world.Z);
        float y = ground + MathF.Max(over, 0) * DisplayScale;
        if (c.Id == Ambush.Beak && Ambush.ChaseSeconds is not null) y = MathF.Max(y, HillHeight(world));

        return new Vector3(across.X, y, across.Y);
    }

    /// <summary>
    /// The height up the hill to the plateau the wanderer stood on that the Beak Thing at world point <paramref name="world"/> has climbed to, as
    /// its run goes on.
    /// </summary>
    float HillHeight(Vector3 world)
    {
        var stage = Ambush!.Stage;
        var from = stage.Drawn(new Vector3(Ambush.RunFrom.X, 0, Ambush.RunFrom.Y));
        float start = _world.Walkability.GroundHeight(from.X, from.Y);
        float share = Ambush.HillShare(world);
        share = share * share * (3 - 2 * share);
        return start + (stage.Wanderer.Y - start) * share;
    }

    /// <summary>
    /// Disposes the fight's world.
    /// </summary>
    public void Dispose() => _world.Dispose();

    /// <summary>
    /// Scale bodies and separation together about the group centre so swings still line up.
    /// </summary>
    Vector3 DrawnPosition(int i, IReadOnlyList<CharacterSnapshot> current, IReadOnlyList<CharacterSnapshot> previous, float alpha)
    {
        var before = previous.Count > i ? previous[i] : current[i];
        var position = Vector3.Lerp(before.Position, current[i].Position, alpha);
        int group = i / _groupSize;
        int first = group * _groupSize;
        var centre = Vector3.Zero;
        for (int j = first; j < first + _groupSize; j++)
            centre += Vector3.Lerp(previous[j].Position, current[j].Position, alpha);

        position = _centres[group] + (position - centre / _groupSize) * _scale;
        position.Y = _world.Walkability.GroundHeight(position.X, position.Z);
        return position;
    }

    /// <summary>
    /// Spawns a paladin and a bandit facing each other at every centre (in an ambushed fight, at the world point under it, <see cref="TitleStage"/>),
    /// and queues their attacks on each other. Returns them pair by pair.
    /// </summary>
    List<CharacterId> SpawnPairs(PopulationSystem population, Side paladin, Side bandit)
    {
        var fighters = new List<CharacterId>();
        for (int i = 0; i < _centres.Count; i++)
        {
            var at = Ambush?.Stage.World(_centres[i]) ?? new Vector2(_centres[i].X, _centres[i].Z);
            var a = population.SpawnSandbox(_world, paladin.Record, at - new Vector2(0, 16), false, 0, i + 1, paladin.Faction);
            var b = population.SpawnSandbox(_world, bandit.Record, at + new Vector2(0, 16), false, MathF.PI, i + 1, bandit.Faction);
            _world.Commands.Enqueue(new AttackOrder([a], b) { Tick = i * 7 });
            _world.Commands.Enqueue(new AttackOrder([b], a) { Tick = i * 7 });
            fighters.Add(a);
            fighters.Add(b);
        }

        return fighters;
    }

    /// <summary>
    /// Spawns the Beak Thing waiting off the right of the frame, facing the fight.
    /// </summary>
    CharacterId SpawnBeak(PopulationSystem population, AmbushCast ambush, int bandits)
    {
        var at = ambush.Stage.World(ambush.Stage.Entry);
        var toward = ambush.Stage.World(_centres[0]) - at;
        return population.SpawnSandbox(_world, ambush.Beak, at, false, MathF.Atan2(toward.X, toward.Y), _centres.Count + 1, bandits);
    }
}
