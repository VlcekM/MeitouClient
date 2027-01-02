using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A replica's own ragdolls (docs/replication.md "Ragdolls on a replica"; <b>Engine</b>): a dedicated server simulates only the root of a whole-body
/// ragdoll (<see cref="RootProxies"/>), so the articulated bodies, the limbs' dangling and a carried body's swing are run here. A small world of
/// shadow characters, one for each character that wants a ragdoll or still blends out of one, runs a <see cref="RagdollSystem"/> on what the snapshots
/// say (<see cref="CharacterSnapshot.RagdollInfo"/>, the held animation, <see cref="CharacterSnapshot.Carry"/>); its published bones are set on the
/// snapshot the interface and the renderer read, and each whole body is tethered to the server's position (<see cref="RagdollSystem.TetherSlack"/>).
/// </summary>
public sealed class ReplicaRagdolls : IDisposable
{
    #region Shadow world

    /// <summary>
    /// The most ticks one frame steps at speed 1, times the speed at the others, as a send's ticks are (<see cref="ServerScaling.SendRate"/>): the
    /// ticks of 0.4 s, which a frame after a stall or a paced client's sixth send is about (docs/replication.md "Pacing").
    /// </summary>
    const int MaxTicks = 12;

    /// <summary>
    /// The shadow characters' world: the ragdoll system alone, no population, on the replica's ground.
    /// </summary>
    readonly World _world;

    /// <summary>
    /// The ragdoll system the world runs.
    /// </summary>
    readonly RagdollSystem _ragdolls;

    /// <summary>
    /// The tick of the last frame taken (-1: none).
    /// </summary>
    long _tick = -1;

    /// <summary>
    /// The part of a tick the server's time is ahead of the shadow world's (<see cref="StepTo"/>).
    /// </summary>
    double _owed;

    /// <summary>
    /// Ragdolls for <paramref name="rigs"/>' characters on <paramref name="environment"/>'s ground and buildings (null: the walkable ground alone),
    /// with the replica's own <paramref name="options"/> (advanced ragdolls) over <paramref name="walkability"/>.
    /// </summary>
    public ReplicaRagdolls(CharacterRigs rigs, IRagdollEnvironment? environment, BodyOptions options, IWalkability walkability)
    {
        _ragdolls = new RagdollSystem(rigs, environment, options);
        _world = new World(new WorldSettings { Seed = 1, Threads = 1, PublishSnapshots = false }, walkability, [_ragdolls]);
    }

    /// <summary>
    /// Ragdolls in play in the shadow world.
    /// </summary>
    public int Count => _ragdolls.Count;

    /// <summary>
    /// Debug (the console's <c>ragdoll-dump</c> on a replica): where the character's local ragdoll has its root against the server's position, then
    /// its bodies (<see cref="RagdollSystem.Describe"/>); null when the replica runs no ragdoll for it.
    /// </summary>
    public string? Describe(CharacterId id)
    {
        if (!_shadows.TryGetValue(id, out var shadow) || _ragdolls.Describe(shadow.Id) is not { } bodies) return null;

        var server = shadow.Remote.Position;
        string error = _ragdolls.RootOf(shadow.Id) is { } root ? $"{Vector3.Distance(root, server):0.0}" : "none (not a whole body)";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var at = string.Create(culture, $"server position ({server.X:0.0},{server.Y:0.0},{server.Z:0.0}), root error {error}");

        return at + Environment.NewLine + bodies;
    }

    /// <summary>
    /// Forgets every character: the frames that follow are another world's (a new epoch of the session).
    /// </summary>
    public void Reset() => Clear();

    /// <summary>
    /// Frees the shadow world and its physics.
    /// </summary>
    public void Dispose() => _world.Dispose();

    #endregion

    #region Frame

    /// <summary>
    /// The shadow characters by the server's id.
    /// </summary>
    readonly Dictionary<CharacterId, Shadow> _shadows = [];

    /// <summary>
    /// The frame being taken: a shadow is seen in it when its stamp is this.
    /// </summary>
    int _stamp;

    /// <summary>
    /// One character's shadow: its id in the shadow world, what the ragdoll system asks of it, and the frame it was last in.
    /// </summary>
    sealed class Shadow
    {
        /// <summary>
        /// The character in the shadow world.
        /// </summary>
        public required CharacterId Id;
        /// <summary>
        /// What the ragdoll system takes in place of the character's own state.
        /// </summary>
        public required RagdollRemote Remote;
        /// <summary>
        /// The shadow's character.
        /// </summary>
        public required CharacterCold Cold;
        /// <summary>
        /// The <see cref="_stamp"/> of the last frame the character was in.
        /// </summary>
        public int Seen;
    }

    /// <summary>
    /// Steps the shadow world to the server tick of <paramref name="current"/> and returns it with the bones of the ragdolls set (the snapshot itself
    /// when there is none). <paramref name="previous"/> is the frame before, which tells a character that has just gone down from one that was down
    /// already; <paramref name="eye"/> is the camera, which the limbs' dangle is culled by.
    /// </summary>
    public WorldSnapshot Take(WorldSnapshot current, WorldSnapshot previous, Vector3? eye)
    {
        if (current.Tick < _tick) Clear();

        _stamp++;
        _world.ViewPosition = eye;
        _world.PhysicsSpeed = MathF.Max(1, (float)current.Clock.Mode.Speed);
        var indexes = SyncShadows(current, previous);
        StepTo(current.Tick, current.Clock.TickSeconds);

        return indexes.Count == 0 && _shadows.Count == 0 ? current : WithBones(current, indexes);
    }

    /// <summary>
    /// Runs the game time the server made since the last frame, in the shadow world's own ticks (at most <see cref="MaxTicks"/> times the speed;
    /// none while it is paused at the same tick). A loaded server's ticks are <paramref name="tickSeconds"/> long. Under Slowshift one server
    /// tick spans two or three shadow ticks, so counting ticks alone would slow the ragdolls.
    /// </summary>
    void StepTo(long tick, float tickSeconds)
    {
        int most = (int)MathF.Ceiling(MaxTicks * _world.PhysicsSpeed);
        double due = _tick < 0 ? 1 : _owed + (tick - _tick) * (double)(tickSeconds / _world.TickSeconds);
        int ticks = (int)Math.Clamp(due + 1e-3, 0, most);

        (_tick, _owed) = (tick, Math.Clamp(due - ticks, 0, 1));
        for (int k = 0; k < ticks; k++) _world.RunTick();
    }

    /// <summary>
    /// Drops every shadow (a new world, or the same one rewound).
    /// </summary>
    void Clear()
    {
        foreach (var shadow in _shadows.Values) _world.Characters.Remove(shadow.Id);

        _shadows.Clear();
        (_tick, _owed) = (-1, 0);
    }

    #endregion

    #region Shadows

    /// <summary>
    /// Makes, updates and removes the shadows for the frame: one for each character that wants a ragdoll now, or has one in the shadow world still
    /// (getting up). Returns the position in <paramref name="current"/>'s character list of each character that has a shadow.
    /// </summary>
    Dictionary<CharacterId, int> SyncShadows(WorldSnapshot current, WorldSnapshot previous)
    {
        var indexes = new Dictionary<CharacterId, int>();
        Dictionary<CharacterId, CharacterSnapshot>? before = null;
        var characters = current.Characters;
        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            bool wants = c.RagdollInfo is { Parts: not RagdollPart.None } && c.Appearance is not null;
            if (!_shadows.TryGetValue(c.Id, out var shadow))
            {
                if (!wants) continue;

                before ??= previous.Characters.ToDictionary(p => p.Id);
                shadow = Add(c, before.GetValueOrDefault(c.Id));
            }

            Update(shadow, c);
            indexes[c.Id] = i;
        }

        RemoveUnused();
        return indexes;
    }

    /// <summary>
    /// A shadow of <paramref name="c"/>. A character that was in the last frame standing (<paramref name="was"/>) and was knocked down since starts
    /// from the place and animation it stood in with the blow's speed (<see cref="RagdollView"/>); any other, a character first seen down, starts
    /// with its root at the server's position and settles there.
    /// </summary>
    Shadow Add(CharacterSnapshot c, CharacterSnapshot? was)
    {
        bool fresh = was is not null && (was.RagdollInfo?.Parts ?? RagdollPart.None) == RagdollPart.None;
        var remote = new RagdollRemote { StartAtRoot = !fresh };
        var cold = new CharacterCold { Appearance = c.Appearance, Remote = remote };
        if (fresh && c.RagdollInfo is { } view && view.KnockSerial > (was!.RagdollInfo?.KnockSerial ?? 0))
            cold.Blow = new RagdollBlow(view.Velocity, view.Push, view.Bone);

        var at = fresh ? was!.Position : c.Position;
        var id = _world.Characters.Spawn(new CharacterHot { Position = at, Yaw = DrawnYaw(c) }, cold, _world.Tick);
        var shadow = new Shadow { Id = id, Remote = remote, Cold = cold };
        _shadows[c.Id] = shadow;

        return shadow;
    }

    /// <summary>
    /// Gives the shadow what the frame says of its character.
    /// </summary>
    void Update(Shadow shadow, CharacterSnapshot c)
    {
        var remote = shadow.Remote;
        remote.Parts = c.RagdollInfo?.Parts ?? RagdollPart.None;
        (remote.Position, remote.Yaw, remote.Layers, remote.Carry) = (c.Position, DrawnYaw(c), c.Animations, c.Carry);
        remote.Scale = c.Animal ? c.Scale : 1;
        remote.Dead = c.Body is { Dead: true };
        remote.Swims = c.Appearance is { } look && Swims(look);
        shadow.Cold.CarriedBy = c.CarriedBy;
        shadow.Seen = _stamp;

        // A whole body's place is its root's, the ragdoll system's to write; any other character stands where the server has it.
        if (!_ragdolls.WasWhole(shadow.Id)) _world.Characters.Place(shadow.Id.Slot, c.Position, remote.Yaw);
    }

    /// <summary>
    /// Takes the shadows of characters that are gone from the frame, and those that want no ragdoll and have none left in play.
    /// </summary>
    void RemoveUnused()
    {
        List<CharacterId>? gone = null;
        foreach (var (id, shadow) in _shadows)
        {
            bool unseen = shadow.Seen != _stamp;
            if (unseen || shadow.Remote.Parts == RagdollPart.None && !_ragdolls.InPlay(shadow.Id)) (gone ??= []).Add(id);
        }

        if (gone is null) return;

        foreach (var id in gone)
        {
            _world.Characters.Remove(_shadows[id].Id);
            _shadows.Remove(id);
        }
    }

    /// <summary>
    /// Whether the look's race swims (its record's <c>swims</c>, as <see cref="RaceData.Swims"/> reads it).
    /// </summary>
    static bool Swims(CharacterAppearance look) =>
        look.Race.Bools.TryGetValue("swims", out bool swims) ? swims : look.Race.Ints.TryGetValue("swims", out int number) && number != 0;

    /// <summary>
    /// The facing the renderer draws a character at (<see cref="CharacterSnapshot.DrawYaw"/>, else its yaw).
    /// </summary>
    static float DrawnYaw(CharacterSnapshot c) => float.IsNaN(c.DrawYaw) ? c.Yaw : c.DrawYaw;

    #endregion

    #region Bones

    /// <summary>
    /// <paramref name="snapshot"/> with the bones of the shadows' ragdolls set on their characters (copies; the snapshot's own objects are never
    /// changed once shown); the snapshot itself when no shadow has bones.
    /// </summary>
    WorldSnapshot WithBones(WorldSnapshot snapshot, Dictionary<CharacterId, int> indexes)
    {
        CharacterSnapshot[]? shown = null;
        foreach (var (id, index) in indexes)
        {
            // A shadow removed in this frame's sync (its character got up) has no bones.
            if (!_shadows.TryGetValue(id, out var shadow) || _ragdolls.Publish(shadow.Id) is not { } bones) continue;

            shown ??= [.. snapshot.Characters];
            var copy = shown[index].Copy();
            copy.Ragdoll = bones;
            shown[index] = copy;
        }

        return shown is null ? snapshot : snapshot with { Characters = shown };
    }

    #endregion
}
