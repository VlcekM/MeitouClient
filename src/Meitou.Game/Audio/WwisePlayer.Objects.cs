using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Audio;

namespace Meitou.Game.Audio;

/// <summary>
/// Game objects and the listener (docs/audio.md#3d-positioning). A game object is a number the host picks (the game uses 100 for the music and
/// ambience, 110 for the interface, a counter for emitters); sounds are posted <i>on</i> an object, take their position from it and die with it.
/// Object 0 is the default object: never placed, so its sounds are heard at the listener.
/// </summary>
public sealed partial class WwisePlayer
{
    /// <summary>
    /// The objects the host registered; positions are written from the host's threads and read by the mixer (a tiny lock), the rest is the
    /// audio thread's.
    /// </summary>
    readonly ConcurrentDictionary<ulong, GameObjectState> _gameObjects = new();
    /// <summary>
    /// Guards <see cref="_listener"/> (set from the host's threads, read by the mixer).
    /// </summary>
    readonly object _listenerGate = new();
    /// <summary>
    /// Where the ears are and the way they face (<see cref="SetListener"/>).
    /// </summary>
    Listener _listener = Listener.Default;

    /// <summary>
    /// The object an action's sounds are made on while <see cref="Run"/> plays it (instances take it from their parent otherwise).
    /// </summary>
    ulong _postingObject;

    /// <summary>
    /// The playback an action's sounds belong to while <see cref="Run"/> plays it (<see cref="NewPlaying"/>; 0 none).
    /// </summary>
    uint _postingPlay;

    /// <summary>
    /// The gain an action's sounds are made with while <see cref="Run"/> plays it (<see cref="PostWithGain"/>; 1: as the banks have it).
    /// </summary>
    float _postingGain = 1;

    /// <summary>
    /// The last playback id handed out (<see cref="NewPlaying"/>).
    /// </summary>
    int _lastPlaying;

    /// <summary>
    /// One game object: its place (behind a lock, written from the host's threads) and its own game parameters and switches (the audio thread's).
    /// </summary>
    sealed class GameObjectState
    {
        /// <summary>
        /// Guards the place.
        /// </summary>
        readonly object _gate = new();
        /// <summary>
        /// Where the object is and the way it faces (zero: no facing).
        /// </summary>
        Vector3 _position, _front;
        /// <summary>
        /// Whether the object was ever placed; an unplaced one's sounds are heard at the listener.
        /// </summary>
        bool _placed;

        /// <summary>
        /// Per-object game parameter values (override the global ones) and switch values: the audio thread's.
        /// </summary>
        public readonly Dictionary<uint, float> Parameters = [];
        /// <summary>
        /// The object's own switch values by group id (override the global states for the sounds playing on it).
        /// </summary>
        public readonly Dictionary<uint, uint> Switches = [];
        /// <summary>
        /// The host's gain on everything the object plays, dry and sent (<see cref="SetObjectGain"/>; 1: as the banks have it). Written by the host,
        /// read by the audio thread each block.
        /// </summary>
        public volatile float Gain = 1;

        /// <summary>
        /// Places the object (any thread).
        /// </summary>
        public void Place(Vector3 position, Vector3 front)
        {
            lock (_gate)
            {
                this._position = position;
                this._front = front;
                _placed = true;
            }
        }

        /// <summary>
        /// The object's place; false when it was never placed.
        /// </summary>
        public bool TryGetPlace(out Vector3 position, out Vector3 front)
        {
            lock (_gate)
            {
                position = this._position;
                front = this._front;
                return _placed;
            }
        }
    }

    /// <summary>
    /// The object's state, registering it on first use.
    /// </summary>
    GameObjectState ObjectState(ulong id) => _gameObjects.GetOrAdd(id, _ => new GameObjectState());

    /// <summary>
    /// Makes the object known (a game object exists from its first use anyway; this is for hosts that want to say so). Registering an object that
    /// exists does nothing.
    /// </summary>
    public void RegisterObject(ulong id) => ObjectState(id);

    /// <summary>
    /// Scales everything the object plays, dry and sent, from the next block on: Meitou's own control for a player setting (the Audio settings'
    /// Machine volume, <see cref="WorldEmitters.MachineGain"/>, the only caller), not a Wwise call. 0 silences, 1 (the default) leaves the banks'
    /// level; a value that is not finite counts as 1. Cheap: no command is queued.
    /// </summary>
    internal void SetObjectGain(ulong id, float gain) => ObjectState(id).Gain = float.IsFinite(gain) ? Math.Max(0, gain) : 1;

    /// <summary>
    /// Forgets the object and ends everything playing on it at once (what Wwise does when a game object is unregistered); its position, switches and
    /// parameters are gone, and so are its posts still waiting for a bank or a delay, which would otherwise play later on an object nobody placed
    /// (heard at the listener). A later use registers it afresh.
    /// </summary>
    public void UnregisterObject(ulong id)
    {
        _gameObjects.TryRemove(id, out _);
        _commands.Enqueue(() =>
        {
            foreach (var r in _roots)
                if (r.GameObject == id) r.End();
            DropWaiting((obj, _) => obj == id);
            _volumeOffsets.ForgetObject(id);
            _pitchOffsets.ForgetObject(id);
            _lowPassOffsets.ForgetObject(id);
            _busVolumes.ForgetObject(id);
        });
    }

    /// <summary>
    /// Places the object in the world (the units of the attenuation curves: the game's Ogre units). <paramref name="front"/> is the direction the
    /// object faces for attenuation cones; zero (the game's choice) means it has none. Cheap: no command is queued.
    /// </summary>
    public void SetPosition(ulong id, Vector3 position, Vector3 front = default) => ObjectState(id).Place(position, front);

    /// <summary>
    /// The listener: where the ears are and the way they face (<paramref name="front"/>, <paramref name="up"/> in the same world as the objects).
    /// </summary>
    public void SetListener(Vector3 position, Vector3 front, Vector3 up)
    {
        if (front.LengthSquared() < 1e-12f || up.LengthSquared() < 1e-12f) return;
        lock (_listenerGate) _listener = new Listener(position, front, up);
    }

    /// <summary>
    /// The listener as last set (under its lock).
    /// </summary>
    Listener CurrentListener()
    {
        lock (_listenerGate) return _listener;
    }

    /// <summary>
    /// Posts an event on a game object: its sounds are placed at the object and stopped by stop actions restricted to the object.
    /// </summary>
    public void Post(string eventName, ulong gameObject) => Post(WwiseHash.Id(eventName), gameObject);

    /// <summary>
    /// Posts an event by id on a game object (any thread; run at the next block, retried for 10 s while its bank loads).
    /// </summary>
    public void Post(uint eventId, ulong gameObject)
    {
        ObjectState(gameObject);
        _commands.Enqueue(() => PostNow(eventId, gameObject, expires: _time + 10));
    }

    /// <summary>
    /// Posts an event as <see cref="Post(uint, ulong)"/>, its sounds tagged with <paramref name="playing"/> (<see cref="NewPlaying"/>) so that
    /// <see cref="StopPlaying"/> ends them alone.
    /// </summary>
    public void Post(string eventName, ulong gameObject, uint playing)
    {
        uint eventId = WwiseHash.Id(eventName);
        ObjectState(gameObject);
        _commands.Enqueue(() => PostNow(eventId, gameObject, expires: _time + 10, playing));
    }

    /// <summary>
    /// Posts an event on a game object as <see cref="Post(string, ulong)"/>, scaling the sounds of this play alone (dry and sent) by
    /// <paramref name="gain"/> (0 silences, 1 leaves the banks' level; a value that is not finite counts as 1): Meitou's own control for a player
    /// setting that must not affect the object's other sounds (the Audio settings' Machine volume on a miner's sounds,
    /// <see cref="CharacterSounds.MachineGain"/>), not a Wwise call.
    /// </summary>
    internal void PostWithGain(string eventName, ulong gameObject, float gain)
    {
        uint eventId = WwiseHash.Id(eventName);
        float sanitized = float.IsFinite(gain) ? Math.Max(0, gain) : 1;
        ObjectState(gameObject);
        _commands.Enqueue(() => PostNow(eventId, gameObject, expires: _time + 10, playing: 0, sanitized));
    }

    /// <summary>
    /// A new playback id (never 0), as Wwise's playing ids: tags one post's sounds for <see cref="StopPlaying"/>. Any thread.
    /// </summary>
    public uint NewPlaying()
    {
        uint id = (uint)Interlocked.Increment(ref _lastPlaying);
        return id == 0 ? (uint)Interlocked.Increment(ref _lastPlaying) : id;
    }

    /// <summary>
    /// Stops the sounds of the playback <paramref name="playing"/>, fading out over <paramref name="seconds"/> (at once at 0), and drops its
    /// actions still waiting for a delay or a bank. Any thread; run at the next block.
    /// </summary>
    public void StopPlaying(uint playing, float seconds)
    {
        if (playing == 0) return;

        _commands.Enqueue(() =>
        {
            foreach (var r in _roots)
                if (r.Playing == playing) r.Stop(seconds);
            DropWaiting((_, play) => play == playing);
        });
    }

    /// <summary>
    /// The one way to drop posts still waiting for a bank or a delay: those whose object and playback <paramref name="match"/> takes. Audio thread.
    /// Never filter <c>_pending</c> or <c>_delayed</c> by object or playback directly.
    /// </summary>
    void DropWaiting(Func<ulong, uint, bool> match)
    {
        _pending.RemoveAll(p => match(p.Object, p.Playing));
        _delayed.RemoveAll(d => match(d.Object, d.Playing));
    }

    /// <summary>
    /// Sets a game parameter for one object (overriding the global value for the sounds playing on it).
    /// </summary>
    public void SetParameter(string name, float value, ulong gameObject) => SetParameter(WwiseHash.Id(name), value, gameObject);

    /// <summary>
    /// Sets a game parameter by id for one object; object 0 sets the global value.
    /// </summary>
    public void SetParameter(uint id, float value, ulong gameObject)
    {
        if (gameObject == 0)
        {
            SetParameter(id, value);
            return;
        }
        var state = ObjectState(gameObject);
        _commands.Enqueue(() => state.Parameters[id] = value);
    }

    /// <summary>
    /// Sets a switch group for one object (<c>Emitters</c> on an emitter, <c>Indoors</c>); object 0 sets the global value, as
    /// <see cref="SetState(string, string)"/>.
    /// </summary>
    public void SetSwitch(string group, string value, ulong gameObject) => SetSwitch(WwiseHash.Id(group), WwiseHash.Id(value), gameObject);

    /// <summary>
    /// Sets a switch group by id for one object (the object's instances hear of a change); object 0 sets the global state.
    /// </summary>
    public void SetSwitch(uint group, uint value, ulong gameObject)
    {
        if (gameObject == 0)
        {
            SetState(group, value);
            return;
        }
        var state = ObjectState(gameObject);
        _commands.Enqueue(() =>
        {
            if (state.Switches.TryGetValue(group, out var old) && old == value) return;
            state.Switches[group] = value;
            foreach (var r in _roots)
                if (r.GameObject == gameObject) r.StateChanged(group);
        });
    }

    /// <summary>
    /// A game parameter's value for an object: its own if the object has one, else the global one.
    /// </summary>
    float Parameter(uint id, ulong gameObject) =>
        gameObject != 0 && _gameObjects.TryGetValue(gameObject, out var state) && state.Parameters.TryGetValue(id, out var v) ? v : Parameter(id);

    /// <summary>
    /// A state or switch group's value for an object: its own switch if it has one, else the global value (0 when never set).
    /// </summary>
    bool TryGetGroupValue(uint group, ulong gameObject, out uint value)
    {
        if (gameObject != 0 && _gameObjects.TryGetValue(gameObject, out var state) && state.Switches.TryGetValue(group, out value)) return true;
        return _states.TryGetValue(group, out value);
    }
}