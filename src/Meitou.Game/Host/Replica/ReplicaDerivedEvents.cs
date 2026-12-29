using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The effects a replica makes itself from the snapshots instead of receiving them (docs/replication.md "Derived effects"): what the client can see
/// happen it produces, so the server sends only what no snapshot shows. Fed every newly shown frame (<see cref="Derive"/>), it compares each
/// character with what it remembers of it from the frame before and makes the events the server's own kinds stand for: the impact sounds of a blow
/// that landed, the sound of a character going down, the pools, smears and drops of a bleeding one and the
/// splash of a hit. They are handed to the session's event queues like the server's, stamped with the tick of the frame, so the consumers
/// (<c>CharacterAudio</c>, <c>BloodDecals</c>) cannot tell them apart.
/// </summary>
public sealed class ReplicaDerivedEvents
{
    #region Frames

    /// <summary>
    /// The most ticks one step covers (a longer gap is a hiccup, not that much time of bleeding).
    /// </summary>
    const int MaxStepTicks = 1000;

    /// <summary>
    /// The game data, once loaded (null before).
    /// </summary>
    readonly Func<GameDatabase?> _database;

    /// <summary>
    /// The animation library, once loaded (null before).
    /// </summary>
    readonly Func<AnimationLibrary?> _library;

    /// <summary>
    /// Takes each event made.
    /// </summary>
    readonly Action<WorldEvent> _emit;

    /// <summary>
    /// Counts what was seen that made no event, for the control channel.
    /// </summary>
    readonly Action<string> _saw;

    /// <summary>
    /// What the characters of the last frame and the frame in hand are.
    /// </summary>
    readonly DerivedFrame _frame = new();

    /// <summary>
    /// Whether each known building (player-built or nest) was destroyed on the last frame, by building id.
    /// </summary>
    readonly Dictionary<string, bool> _buildingDestroyed = new(StringComparer.Ordinal);

    /// <summary>
    /// Building ids present in the current frame, used to prune <see cref="_buildingDestroyed"/>.
    /// </summary>
    readonly HashSet<string> _buildingsNow = new(StringComparer.Ordinal);

    /// <summary>
    /// Building ids that left the snapshot since the last frame, reused to prune <see cref="_buildingDestroyed"/>.
    /// </summary>
    readonly List<string> _goneBuildings = [];

    /// <summary>
    /// Whether each live projectile was stuck in the ground on the last frame, by projectile id.
    /// </summary>
    readonly Dictionary<int, bool> _projectileStuck = [];

    /// <summary>
    /// Projectile ids present in the current frame, used to prune <see cref="_projectileStuck"/>.
    /// </summary>
    readonly HashSet<int> _projectilesNow = [];

    /// <summary>
    /// Projectile ids that left the snapshot since the last frame, reused to prune <see cref="_projectileStuck"/>.
    /// </summary>
    readonly List<int> _goneProjectiles = [];

    /// <summary>
    /// Whether at least one frame has been stepped since <see cref="Forget"/> (the first frame only seeds memory).
    /// </summary>
    bool _hasSeenWorld;

    /// <summary>
    /// The world and the tick of the last frame derived from (0: none), and how many frames were.
    /// </summary>
    long _epoch, _tick, _frames;

    /// <summary>
    /// The rules, made once the game data and the animation library are there.
    /// </summary>
    DerivedRules? _rules;

    /// <summary>
    /// A deriver that makes its events with <paramref name="emit"/>; the game data and the animation library are asked for until they are there.
    /// </summary>
    public ReplicaDerivedEvents(Func<GameDatabase?> database, Func<AnimationLibrary?> library, Action<WorldEvent> emit, Action<string> saw)
    {
        (_database, _library, _emit, _saw) = (database, library, emit, saw);
    }

    /// <summary>
    /// Drops remembered per-character history so the next frame starts fresh (used when seeking backward in a replay).
    /// </summary>
    public void Reset() => _epoch = 0;

    /// <summary>
    /// Derives the events of a newly shown frame: <paramref name="snapshot"/> of the world <paramref name="epoch"/>. A frame of another world, one
    /// back in time or a world published again at the same tick (a paused one) makes none.
    /// </summary>
    public void Derive(WorldSnapshot snapshot, long epoch)
    {
        if ((_rules ??= MakeRules()) is not { } rules) return;

        bool first = epoch != _epoch || snapshot.Tick < _tick;
        if (first) Forget(rules, epoch);
        if (snapshot.Tick == _tick) return;

        int ticks = first ? 0 : (int)Math.Clamp(snapshot.Tick - _tick, 0, MaxStepTicks);
        long previous = first ? snapshot.Tick : _tick;
        _frame.Step = new FrameStep(snapshot.Tick, ticks, ticks * snapshot.Clock.TickSeconds);
        (_tick, _frames) = (snapshot.Tick, _frames + 1);
        Step(rules, snapshot, previous);
    }

    /// <summary>
    /// The tick the character <paramref name="id"/> was last seen fighting at; <see cref="long.MinValue"/> for never.
    /// </summary>
    internal long FoughtTick(CharacterId id) => _frame.Seen.TryGetValue(id, out var seen) ? seen.FoughtTick : long.MinValue;

    /// <summary>
    /// The rules, or null while the game data or the animation library is not loaded.
    /// </summary>
    DerivedRules? MakeRules() => _database() is { } db && _library() is { } library ? new DerivedRules(db, library, _emit, _saw) : null;

    /// <summary>
    /// A world to begin with: nothing is remembered.
    /// </summary>
    void Forget(DerivedRules rules, long epoch)
    {
        (_epoch, _tick) = (epoch, 0);
        _frame.Seen.Clear();
        _buildingDestroyed.Clear();
        _projectileStuck.Clear();
        _hasSeenWorld = false;
        rules.Combat.Reset();
    }

    /// <summary>
    /// One frame: the characters are indexed, what each shows is noted, the blows are found and settled, and then every character is remembered as it
    /// is now.
    /// </summary>
    void Step(DerivedRules rules, WorldSnapshot snapshot, long previousTick)
    {
        _frame.Now.Clear();
        foreach (var c in snapshot.Characters) _frame.Now[c.Id] = c;

        var step = _frame.Step;
        foreach (var (id, c) in _frame.Now)
        {
            if (!_frame.Seen.TryGetValue(id, out var seen)) continue;

            seen.Velocity = step.Ticks > 0 ? new Vector2(c.Position.X - seen.Position.X, c.Position.Z - seen.Position.Z) / step.Ticks : default;
            rules.Combat.NoteEvidence(c, seen, in step);
        }

        rules.Combat.FindBlows(_frame, previousTick);
        rules.Combat.Settle(_frame);
        rules.Combat.SettleUnexplained(_frame);
        foreach (var (id, c) in _frame.Now) Remember(rules, id, c);

        NoteBuildings(snapshot, in step);
        NoteProjectiles(snapshot, in step);
        _hasSeenWorld = true;
        Prune();
    }

    /// <summary>
    /// Makes what a character's change since the frame before shows (it going down, alerting, firing a bolt, the blood it leaves) and remembers it as
    /// it is. A character not seen before is only remembered: nothing happened to it that anyone saw.
    /// </summary>
    void Remember(DerivedRules rules, CharacterId id, CharacterSnapshot c)
    {
        bool known = _frame.Seen.TryGetValue(id, out var seen);
        seen ??= _frame.Seen[id] = new SeenCharacter { Position = c.Position, BloodAt = c.Position, BloodAmounts = c.BloodAmounts };
        var step = _frame.Step;
        if (known && step.Ticks > 0)
        {
            Downed(c, seen, in step);
            Alerted(c, seen, in step);
            Shot(c, seen, in step);
        }

        seen.Frame = _frames;
        seen.Position = c.Position;
        seen.BloodAmounts = c.BloodAmounts;
        seen.Down = c.Body is { Unconscious: true } or { Dead: true };
        seen.Dead = c.Body is { Dead: true };
        seen.Threatened = c.Threatened;
        if (c.InCombat) seen.FoughtTick = step.Tick;
        seen.CrossbowShots = c.CrossbowShots;
        RememberLayers(rules, c, seen);
        if (known && step.Ticks > 0) rules.Blood.Trail(c, seen, in step, CarrierVelocity(c), !c.CarriedBy.IsNone);
    }

    /// <summary>
    /// The sound of a character that went down since the frame before (<see cref="SoundKind.Down"/>: an animal's dying cry).
    /// </summary>
    void Downed(CharacterSnapshot c, SeenCharacter seen, in FrameStep step)
    {
        bool down = c.Body is { Unconscious: true } or { Dead: true }, dead = c.Body is { Dead: true };
        if (!down || seen.Down && (seen.Dead || !dead)) return;

        var sound = new SoundEvent(SoundKind.Down, c.Id, CharacterId.None, c.Position, Fatal: dead);
        _emit(new SoundWorldEvent(step.Tick, EventAudience.Public, c.Position, in sound, 0));
    }

    /// <summary>
    /// The sound of an animal that became threatened since the frame before (<see cref="SoundKind.Alert"/>).
    /// </summary>
    void Alerted(CharacterSnapshot c, SeenCharacter seen, in FrameStep step)
    {
        if (!c.Animal || !c.Threatened || seen.Threatened) return;

        var sound = new SoundEvent(SoundKind.Alert, c.Id, CharacterId.None, c.Position);
        _emit(new SoundWorldEvent(step.Tick, EventAudience.Public, c.Position, in sound, 0));
    }

    /// <summary>
    /// The sound of a character that fired a crossbow bolt since the frame before (<see cref="SoundKind.Shot"/>), naming the crossbow: a record's own
    /// shot sound and the mods' shot sound filters go by it (#4408).
    /// </summary>
    void Shot(CharacterSnapshot c, SeenCharacter seen, in FrameStep step)
    {
        if (c.CrossbowShots >= seen.CrossbowShots) return;

        var sound = new SoundEvent(SoundKind.Shot, c.Id, CharacterId.None, c.Position, Item: CrossbowOf(c));
        _emit(new SoundWorldEvent(step.Tick, EventAudience.Public, c.Position, in sound, 0));
    }

    /// <summary>
    /// The CROSSBOW record the character wears; null for none.
    /// </summary>
    static string? CrossbowOf(CharacterSnapshot c)
    {
        if (c.Appearance is not { } look) return null;

        foreach (var part in look.Parts)
            if (part.Record.Type == FcsRecordType.Crossbow) return part.Record.StringId;

        return null;
    }

    /// <summary>
    /// Scans player-built and nest buildings for newly destroyed structures (<see cref="SoundKind.WallBroken"/>) and prunes gone ids.
    /// </summary>
    void NoteBuildings(WorldSnapshot snapshot, in FrameStep step)
    {
        _buildingsNow.Clear();
        NoteBuildingList(snapshot.Buildings, in step);
        NoteBuildingList(snapshot.NestBuildings, in step);
        if (_buildingDestroyed.Count <= _buildingsNow.Count) return;

        _goneBuildings.Clear();
        foreach (var id in _buildingDestroyed.Keys)
            if (!_buildingsNow.Contains(id)) _goneBuildings.Add(id);

        foreach (var id in _goneBuildings) _buildingDestroyed.Remove(id);
    }

    /// <summary>
    /// Records each building's destroyed state and emits <see cref="SoundKind.WallBroken"/> on an intact-to-destroyed transition.
    /// </summary>
    void NoteBuildingList(IReadOnlyList<Simulation.Construction.BuildingSnapshot> buildings, in FrameStep step)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            _buildingsNow.Add(b.Id);
            if (_hasSeenWorld && b.Destroyed && _buildingDestroyed.TryGetValue(b.Id, out bool wasDestroyed) && !wasDestroyed)
            {
                var sound = new SoundEvent(SoundKind.WallBroken, CharacterId.None, CharacterId.None, b.Position);
                _emit(new SoundWorldEvent(step.Tick, EventAudience.Public, b.Position, in sound, 0));
            }

            _buildingDestroyed[b.Id] = b.Destroyed;
        }
    }

    /// <summary>
    /// Scans live projectiles for newly stuck bolts (<see cref="SoundKind.BoltStuck"/>) and prunes gone ids.
    /// </summary>
    void NoteProjectiles(WorldSnapshot snapshot, in FrameStep step)
    {
        _projectilesNow.Clear();
        for (int i = 0; i < snapshot.Projectiles.Count; i++)
        {
            var p = snapshot.Projectiles[i];
            _projectilesNow.Add(p.Id);
            if (_hasSeenWorld && p.Stuck && (!_projectileStuck.TryGetValue(p.Id, out bool wasStuck) || !wasStuck))
            {
                var sound = new SoundEvent(SoundKind.BoltStuck, CharacterId.None, p.Shooter, p.Position);
                _emit(new SoundWorldEvent(step.Tick, EventAudience.Public, p.Position, in sound, 0));
            }

            _projectileStuck[p.Id] = p.Stuck;
        }

        if (_projectileStuck.Count <= _projectilesNow.Count) return;

        _goneProjectiles.Clear();
        foreach (var id in _projectileStuck.Keys)
            if (!_projectilesNow.Contains(id)) _goneProjectiles.Add(id);

        foreach (var id in _goneProjectiles) _projectileStuck.Remove(id);
    }

    /// <summary>
    /// How its carrier moves, for the blood a carried character drips; none when it is not carried or its carrier is not known.
    /// </summary>
    Vector2 CarrierVelocity(CharacterSnapshot c) => !c.CarriedBy.IsNone && _frame.Seen.TryGetValue(c.CarriedBy, out var carrier) ? carrier.Velocity : default;

    /// <summary>
    /// Remembers the character's fight clips with how far through them they are.
    /// </summary>
    static void RememberLayers(DerivedRules rules, CharacterSnapshot c, SeenCharacter seen)
    {
        seen.Layers.Clear();
        seen.Staggering = false;
        for (int k = 0; k < c.Animations.Count; k++)
        {
            var layer = c.Animations[k];
            var kind = rules.Clips.KindOf(layer.Definition);
            if (kind == ClipKind.None) continue;

            seen.Layers.Add(new LayerMark(layer.Definition, DerivedCombat.Progress(layer)));
            seen.Staggering |= kind == ClipKind.Stumble;
        }
    }

    /// <summary>
    /// Forgets the characters that were not in this frame.
    /// </summary>
    void Prune()
    {
        if (_frame.Seen.Count <= _frame.Now.Count) return;

        foreach (var (id, seen) in _frame.Seen.Where(s => s.Value.Frame != _frames).ToArray()) _frame.Seen.Remove(id);
    }

    #endregion
}

/// <summary>
/// The rules a deriver works with, made together once the game data and the animation library are loaded.
/// </summary>
sealed class DerivedRules
{
    /// <summary>
    /// Sorts the animation library's clips.
    /// </summary>
    public CombatClips Clips { get; }

    /// <summary>
    /// The melee.
    /// </summary>
    public DerivedCombat Combat { get; }

    /// <summary>
    /// The blood on the ground.
    /// </summary>
    public DerivedBlood Blood { get; }

    /// <summary>
    /// Makes the rules over <paramref name="db"/> and <paramref name="library"/>; they make their events with <paramref name="emit"/> and count what they saw that made none with <paramref name="saw"/>.
    /// </summary>
    public DerivedRules(GameDatabase db, AnimationLibrary library, Action<WorldEvent> emit, Action<string> saw)
    {
        var races = new DerivedRaces(db);
        Clips = new CombatClips(db, library);
        Blood = new DerivedBlood(emit, races);
        Combat = new DerivedCombat(Clips, races, Blood, emit, saw);
    }
}
