using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Audio;
using Meitou.Simulation;

namespace Meitou.Game.Effects;

/// <summary>
/// Corpse flies (docs/game/character-stats.md "Corpses"; <c>Character::periodicUpdate</c>, <b>Verified</b>): a corpse the simulation gave flies shows
/// the EFFECT <c>55393-Newwworld.mod</c> "Fly-Particle" and plays the AMBIENT_SOUND <c>95425-sfx.mod</c> "Corpse Flies" at its place, both following
/// it, until it loses them.
/// </summary>
sealed class CorpseFlies(GameHost host)
{
    /// <summary>
    /// The EFFECT record of the flies ("Fly-Particle") and the AMBIENT_SOUND record of their sound ("Corpse Flies").
    /// </summary>
    const string FlyEffectId = "55393-Newwworld.mod", FlySoundId = "95425-sfx.mod";
    /// <summary>
    /// A carried corpse's flies are placed again once it moved this far (units).
    /// </summary>
    const float FlyMove = 5;

    /// <summary>
    /// The key shared by a corpse's particles and emitter, and the place their last update used.
    /// </summary>
    readonly record struct Flies(string Key, Vector3 Position);

    /// <summary>
    /// The corpses with flies shown. The key stays with each effect while it follows a body.
    /// </summary>
    readonly Dictionary<CharacterId, Flies> _flyCorpses = [];
    /// <summary>
    /// This frame's corpses with flies.
    /// </summary>
    readonly HashSet<CharacterId> _flyCorpsesSeen = [];
    /// <summary>
    /// The corpses that lost their flies this frame, kept to avoid allocating.
    /// </summary>
    readonly List<CharacterId> _flyCorpsesGone = [];
    /// <summary>
    /// The database the records were resolved for.
    /// </summary>
    object? _flyRecordsFor;
    /// <summary>
    /// The flies' EFFECT record; null when the data has none.
    /// </summary>
    Data.GameRecord? _flyEffect;
    /// <summary>
    /// The flies' sound; null when the data has no such record.
    /// </summary>
    AmbientSound? _flySound;
    /// <summary>
    /// The sound the emitters were made with: <see cref="_flySound"/>, its range scaled while Quiet corpse flies is on; null before the first.
    /// </summary>
    AmbientSound? _playedSound;

    /// <summary>
    /// Whether the flies of this corpse are shown (the console's <c>flies</c>).
    /// </summary>
    internal bool IsShown(CharacterId id) => _flyCorpses.ContainsKey(id);

    /// <summary>
    /// Once a frame with the buildings: the effect at each corpse with flies, gone with them.
    /// </summary>
    internal void UpdateCorpseFlies()
    {
        if (!ReferenceEquals(_flyRecordsFor, host.Scene.Database))
        {
            _flyRecordsFor = host.Scene.Database;
            _flyEffect = host.Scene.Database?.Find(FlyEffectId);
            _flySound = host.Scene.Database?.Find(FlySoundId) is { } sound ? AmbientSound.From(sound) : null;
        }
        var particles = host.Gpu?.Particles;
        _flyCorpsesSeen.Clear();
        foreach (var c in host.Session.CurrentSnapshot.Characters)
        {
            if (!c.HasFlies) continue;
            _flyCorpsesSeen.Add(c.Id);
            bool known = _flyCorpses.TryGetValue(c.Id, out var flies);
            if (known && Vector3.DistanceSquared(flies.Position, c.Position) < FlyMove * FlyMove) continue;

            string key = known ? flies.Key : $"flies/{c.Id}";
            _flyCorpses[c.Id] = new Flies(key, c.Position);
            if (particles is not null && _flyEffect is { } effect)
                particles.SetBuildingEffects(key, [new PlacedEffect(effect, effect, effect, key, c.Position, Quaternion.Identity)]);
        }
        if (_flyCorpses.Count == _flyCorpsesSeen.Count) return;
        _flyCorpsesGone.Clear();
        foreach (var id in _flyCorpses.Keys)
            if (!_flyCorpsesSeen.Contains(id)) _flyCorpsesGone.Add(id);
        foreach (var id in _flyCorpsesGone)
        {
            _flyCorpses.Remove(id, out var flies);
            particles?.RemoveBuildingEffects(flies.Key);
            host.Sound.World.Emitters?.Remove(flies.Key);
        }
    }

    /// <summary>
    /// With the world audio: the Corpse Flies emitter at each corpse that has its effect; none while Mute corpse flies is on. A changed range
    /// (Quiet corpse flies) makes them again.
    /// </summary>
    internal void UpdateCorpseFlyEmitters(WorldEmitters emitters)
    {
        if (_flySound is null) return;

        if (host.Config.MuteCorpseFlies)
        {
            RemoveFlyEmitters(emitters);
            return;
        }

        var sound = PlayedSound(_flySound);
        if (!Equals(sound, _playedSound))
        {
            RemoveFlyEmitters(emitters);
            _playedSound = sound;
        }

        foreach (var (key, at) in _flyCorpses.Values)
        {
            if (!emitters.Contains(key)) emitters.Add(new PlacedEmitter(key, sound, at));
            else emitters.Move(key, at);
        }
    }

    /// <summary>
    /// <paramref name="sound"/> as the Audio settings play it: its range times Corpse flies range while Quiet corpse flies is on (Meitou only;
    /// the Immersive Flies mod's feature); the same record when it does not change.
    /// </summary>
    AmbientSound PlayedSound(AmbientSound sound)
    {
        if (!host.Config.QuietCorpseFlies) return sound;

        float cutoff = sound.Cutoff * host.Config.CorpseFlyRange;
        return _playedSound is { } played && played.Cutoff == cutoff && played.Id == sound.Id ? played : sound with { Cutoff = cutoff };
    }

    /// <summary>
    /// Removes the emitter of every corpse with flies.
    /// </summary>
    void RemoveFlyEmitters(WorldEmitters emitters)
    {
        foreach (var flies in _flyCorpses.Values) emitters.Remove(flies.Key);
    }
}
