using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What a replica knows of the characters of the frame it derives from: the snapshot's characters and what it remembers of them.
/// </summary>
sealed class DerivedFrame
{
    /// <summary>
    /// The step to this frame.
    /// </summary>
    public FrameStep Step;

    /// <summary>
    /// The characters of the frame, by id.
    /// </summary>
    public readonly Dictionary<CharacterId, CharacterSnapshot> Now = [];

    /// <summary>
    /// What is remembered of the characters of the frame before (and of the new ones, once they are noted).
    /// </summary>
    public readonly Dictionary<CharacterId, SeenCharacter> Seen = [];
}

/// <summary>
/// A blow that arrived in a frame, waiting for what the characters it may have been swung at show.
/// </summary>
sealed class PendingBlow(CharacterSnapshot attacker, CombatTechnique technique, List<CharacterId> victims, long since)
{
    /// <summary>
    /// The attacker.
    /// </summary>
    public CharacterSnapshot Attacker { get; } = attacker;

    /// <summary>
    /// The technique swung.
    /// </summary>
    public CombatTechnique Technique { get; } = technique;

    /// <summary>
    /// The characters in front of the attacker within reach, nearest first: the one it was swung at is the first that shows a hit, else the first
    /// when it blocks.
    /// </summary>
    public List<CharacterId> Victims { get; } = victims;

    /// <summary>
    /// The tick of the frame before the one the blow arrived in: what the victim showed after it counts.
    /// </summary>
    public long Since { get; } = since;

    /// <summary>
    /// The frames the outcome may still take to show (the damage can come a tick after the swing's progress).
    /// </summary>
    public int FramesLeft { get; set; } = 3;
}

/// <summary>
/// The melee of a fight, read off the replicated animation layers (docs/replication.md "Derived effects"): a swing that passes the strike progress of
/// its technique is a blow arriving; what the character it was swung at shows decides what it was. A hit shows as damage on a part or a hit reaction
/// clip starting, and sounds <see cref="SoundKind.Hit"/> with a splash of blood; a block clip being played makes <see cref="SoundKind.Blocked"/> and,
/// for a weapon's parry, sparks; anything else (a dodge, a miss) is silent, as in the simulation.
/// </summary>
sealed class DerivedCombat(CombatClips clips, DerivedRaces races, DerivedBlood blood, Action<WorldEvent> emit, Action<string> saw)
{
    #region Evidence

    /// <summary>
    /// How far the clip's progress must fall for the clip to count as started again (a clip played once more from its start).
    /// </summary>
    const float RestartDrop = 0.02f;

    /// <summary>
    /// Notes what this frame shows of a character's body: a part with more damage, a hit reaction clip that started.
    /// </summary>
    public void NoteEvidence(CharacterSnapshot c, SeenCharacter seen, in FrameStep step)
    {
        if (seen.ShowsMoreDamage(c.BloodAmounts)) seen.RoseTick = step.Tick;
        if (c.StuckBolts.Count > seen.StuckBolts) seen.BoltTick = step.Tick;
        seen.StuckBolts = c.StuckBolts.Count;

        for (int k = 0; k < c.Animations.Count; k++)
        {
            var layer = c.Animations[k];
            if (clips.KindOf(layer.Definition) != ClipKind.Stumble || !Started(layer, seen)) continue;

            seen.StumbleTick = step.Tick;
            seen.StumbleBig = clips.IsBig(layer.Definition);
        }
    }

    /// <summary>
    /// Whether the layer's clip started since the frame before (it was not playing, or has begun again).
    /// </summary>
    static bool Started(AnimationLayer layer, SeenCharacter seen)
    {
        float before = seen.ProgressOf(layer.Definition);
        return before < 0 || Progress(layer) + RestartDrop < before;
    }

    /// <summary>
    /// How far through its clip a layer is, 0 to 1.
    /// </summary>
    public static float Progress(AnimationLayer layer) => layer.Length > 0 ? Math.Clamp(layer.Time / layer.Length, 0, 1) : 0;

    #endregion

    #region Blows

    /// <summary>
    /// The blows waiting for their outcome.
    /// </summary>
    readonly List<PendingBlow> _blows = [];

    /// <summary>
    /// The reach of a swing: its technique's attack distance (at least <see cref="MinReach"/>, as most give none: the weapon's length decides in the
    /// simulation, which the replica does not know) and this margin past it.
    /// </summary>
    const float ReachMargin = 7;

    /// <summary>
    /// The attack distance taken for a technique that gives none.
    /// </summary>
    const float MinReach = 3;

    /// <summary>
    /// How many characters a blow may have been swung at.
    /// </summary>
    const int MaxCandidates = 3;

    /// <summary>
    /// How far off the attacker's heading, as the cosine, a character may stand to be swung at.
    /// </summary>
    const float FrontCosine = 0.2f;

    /// <summary>
    /// Forgets the blows (a new world).
    /// </summary>
    public void Reset() => _blows.Clear();

    /// <summary>
    /// Finds the blows that arrived in this frame: swings whose progress passed a blow's strike progress since the frame before, each aimed at the
    /// nearest character in front of its attacker.
    /// </summary>
    public void FindBlows(DerivedFrame f, long previousTick)
    {
        foreach (var attacker in f.Now.Values)
        {
            if (!f.Seen.TryGetValue(attacker.Id, out var seen)) continue;

            for (int k = 0; k < attacker.Animations.Count; k++)
            {
                var layer = attacker.Animations[k];
                if (clips.KindOf(layer.Definition) != ClipKind.Attack || layer.Loops) continue;

                AddBlows(attacker, layer, seen, f, previousTick);
            }
        }
    }

    /// <summary>
    /// The blows of one swing that arrived since the frame before.
    /// </summary>
    void AddBlows(CharacterSnapshot attacker, AnimationLayer layer, SeenCharacter seen, DerivedFrame f, long previousTick)
    {
        var technique = clips.TechniqueOf(layer.Definition)!;
        float before = seen.ProgressOf(layer.Definition), now = Progress(layer);
        if (before < 0 || now + RestartDrop < before) before = -1;

        for (int blow = 1; blow <= technique.Blows; blow++)
        {
            float strike = technique.StrikeProgress(blow);
            if (before >= strike || now < strike) continue;

            var victims = Victims(attacker, technique, f);
            saw(victims.Count > 0 ? "blow" : "blow-no-victim");
            if (victims.Count > 0) _blows.Add(new PendingBlow(attacker, technique, victims, previousTick));
        }
    }

    /// <summary>
    /// The characters a blow of <paramref name="technique"/> can have been swung at: the nearest ones in front of the attacker within its reach.
    /// </summary>
    List<CharacterId> Victims(CharacterSnapshot attacker, CombatTechnique technique, DerivedFrame f)
    {
        float reach = MathF.Max(technique.AttackDistance, MinReach) + ReachMargin;
        var forward = new Vector2(MathF.Sin(attacker.Yaw), MathF.Cos(attacker.Yaw));
        var found = new List<(float Distance, CharacterId Who)>();
        foreach (var other in f.Now.Values)
        {
            var offset = new Vector2(other.Position.X - attacker.Position.X, other.Position.Z - attacker.Position.Z);
            float distance = offset.Length();
            if (other.Id == attacker.Id || distance > reach) continue;
            if (distance > 0.5f && Vector2.Dot(offset / distance, forward) < FrontCosine) continue;

            found.Add((distance, other.Id));
        }

        return [.. found.OrderBy(x => x.Distance).Take(MaxCandidates).Select(x => x.Who)];
    }

    /// <summary>
    /// Settles the waiting blows against what their victims show now: damage or a hit reaction is a hit, a block clip a block; a blow that shows
    /// neither is given a few more frames, then dropped as missed or dodged.
    /// </summary>
    public void Settle(DerivedFrame f)
    {
        for (int i = _blows.Count - 1; i >= 0; i--)
        {
            var blow = _blows[i];
            bool settled = Outcome(blow, f);
            if (!settled && --blow.FramesLeft > 0) continue;

            if (!settled) saw("blow-missed");
            _blows.RemoveAt(i);
        }
    }

    /// <summary>
    /// Makes the events of a blow when one of the characters it may have been swung at shows its outcome: the first that shows damage or a hit
    /// reaction was hit, else the first blocks; false when none does yet.
    /// </summary>
    bool Outcome(PendingBlow blow, DerivedFrame f)
    {
        foreach (var id in blow.Victims)
        {
            if (!f.Now.TryGetValue(id, out var victim) || !f.Seen.TryGetValue(id, out var seen)) continue;
            if (seen.RoseTick < blow.Since && seen.StumbleTick < blow.Since) continue;

            Hit(blow, victim, seen, f.Step);
            (seen.RoseTick, seen.StumbleTick) = (long.MinValue, long.MinValue);
            return true;
        }

        if (!f.Now.TryGetValue(blow.Victims[0], out var first) || !Blocks(first)) return false;

        Blocked(blow, first, f.Step);
        return true;
    }

    /// <summary>
    /// A hit reaction this frame showed that no blow was found for (its attacker's swing was not seen: cut short, out of the snapshot, a clip the
    /// library does not know) is still a hit, unless a bolt stuck in the character (its sound is the server's): heard as a light or heavy blow of an
    /// unknown attacker, with its splash. Damage alone shows no blow (a bandage wearing off or a stun fading raises it too) and makes nothing.
    /// </summary>
    public void SettleUnexplained(DerivedFrame f)
    {
        foreach (var (id, seen) in f.Seen)
        {
            if (seen.RoseTick == f.Step.Tick) saw("damage-without-blow");
            if (seen.StumbleTick != f.Step.Tick || !f.Now.TryGetValue(id, out var victim)) continue;

            seen.StumbleTick = long.MinValue;
            if (seen.BoltTick >= f.Step.Tick - 1) continue;

            saw("hit-from-stumble");
            var sound = new SoundEvent(SoundKind.Hit, id, CharacterId.None, victim.Position, seen.StumbleBig);
            emit(new SoundWorldEvent(f.Step.Tick, EventAudience.Public, victim.Position, in sound, 0));
            blood.Splash(victim, victim.Position - new Vector3(MathF.Sin(victim.Yaw), 0, MathF.Cos(victim.Yaw)), seen.StumbleBig, null, f.Step);
        }
    }

    /// <summary>
    /// Whether the character plays a block clip.
    /// </summary>
    bool Blocks(CharacterSnapshot c)
    {
        for (int k = 0; k < c.Animations.Count; k++)
            if (clips.KindOf(c.Animations[k].Definition) == ClipKind.Block) return true;

        return false;
    }

    /// <summary>
    /// A blow that landed: the impact on the victim (heavy when it started the big stumble) and the splash.
    /// </summary>
    void Hit(PendingBlow blow, CharacterSnapshot victim, SeenCharacter seen, in FrameStep step)
    {
        bool heavy = seen.StumbleTick >= blow.Since && seen.StumbleBig;
        bool unarmed = Unarmed(blow.Technique), robot = blow.Attacker.Appearance is { } look && races.Of(look).Robot;
        var sound = new SoundEvent(SoundKind.Hit, victim.Id, blow.Attacker.Id, victim.Position, heavy, unarmed, robot);
        emit(new SoundWorldEvent(step.Tick, EventAudience.Public, victim.Position, in sound, 0));
        blood.Splash(victim, blow.Attacker.Position, heavy, unarmed ? null : blow.Attacker.Id, in step);
    }

    /// <summary>
    /// A blow that was blocked: the impact on the defender, and sparks off its weapon when it was a parry (the attacker is armed or a robot,
    /// <c>CombatSystem.IsParry</c>).
    /// </summary>
    void Blocked(PendingBlow blow, CharacterSnapshot victim, in FrameStep step)
    {
        bool robot = blow.Attacker.Appearance is { } look && races.Of(look).Robot;
        bool parry = !Unarmed(blow.Technique) || robot;
        var sound = new SoundEvent(SoundKind.Blocked, victim.Id, blow.Attacker.Id, victim.Position, AttackerUnarmed: !parry);
        emit(new SoundWorldEvent(step.Tick, EventAudience.Public, victim.Position, in sound, 0));
        if (parry) emit(new SparkWorldEvent(step.Tick, victim.Id, victim.Position));
    }

    /// <summary>
    /// Whether a technique is a fist or foot technique of a person (the sound's <c>HtH</c> impacts); an animal's bite is armed.
    /// </summary>
    static bool Unarmed(CombatTechnique technique) => technique is { Kinds: WeaponKinds.Unarmed, Animal: 0 };

    #endregion
}
