using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The Apply step (serial, in the commit's order): a blow's outcome (blocked, dodged or hit) and, for a hit, the damage, part, armour, medical hit,
/// stagger and XP of both sides.
/// </summary>
public sealed partial class CombatSystem
{
    /// <summary>
    /// The chance a landed blow knocks a shackled defender out (<c>Character::_startStumble</c>, Verified literal).
    /// </summary>
    public const float ShackledKnockout = 0.25f;

    #region Blow

    /// <summary>
    /// Whether a blocked blow rings as a parry and throws sparks (the take-hit <c>FUN_1404394f0</c>, outcome 5, <b>Verified</b>): not when the
    /// attacker fights with fists (weapon category 5) and <c>FUN_140436980</c> is false. That test is true when the attacker's race is a robot (race
    /// byte +0x7c), or when the <i>defender's</i> own limb of the number the blow strikes with (technique <c>limb N</c>: 0 left arm, 1 right arm, 2
    /// left leg, 3 right leg, 4 weapon: never) is a fitted prosthetic (limb state 2): the original reads its own medical object there, not the
    /// attacker's.
    /// </summary>
    static bool IsParry(CharacterCold attacker, CharacterCold defender, CombatTechnique tech, int blow)
    {
        if (!attacker.Fighter!.Unarmed || attacker.Race!.IsRobot) return true;

        int limb = tech.LimbOf(blow);
        if (limb is < 0 or > 3) return false;

        foreach (var p in defender.Medical!.Parts)
            if (p.Template.LimbSlot == limb && p.Limb == LimbState.Replaced) return true;

        return false;
    }

    /// <summary>
    /// Applies one combat effect: a shot, a finished reload, mass-combat XP, an attack slot granted or given back, or a blow (<see cref="ApplyBlow"/>).
    /// </summary>
    public void Apply(World world, in Effect e)
    {
        if (e.Kind == FireEffect) ApplyFire(world, e);
        else if (e.Kind == ReloadEffect) ApplyReload(world, e);
        else if (e.Kind == MassCombatEffect) ApplyMassCombat(world, e);
        else if (e.Kind == DodgeXpEffect) ApplyDodgeXp(world, e);
        else if (e.Kind == SlotGrantEffect) ApplySlotGrant(world, e);
        else if (e.Kind == SlotReleaseEffect) ApplySlotRelease(world, e);
        else if (e.Kind == BlowEffect) ApplyBlow(world, e);
    }

    /// <summary>
    /// The mass-combat XP of the character the effect names (<see cref="MassCombatEffect"/>).
    /// </summary>
    void ApplyMassCombat(World world, in Effect e)
    {
        if (world.Characters.Cold(e.Target) is { Stats: { } asked })
            _xp.MassCombat(asked, world.Players.Sparring.XpFactor(world, e.Source, e.Target));
    }

    /// <summary>
    /// The dodge experience of a defence start or a failed break-out (<see cref="DodgeXpEffect"/>).
    /// </summary>
    void ApplyDodgeXp(World world, in Effect e)
    {
        if (world.Characters.Cold(e.Target) is not { Stats: not null, Race: not null, Fighter: not null, Medical: not null } dc) return;

        int attacker = e.Arg - 1;
        float xpScale = attacker >= 0 ? world.Players.Sparring.XpFactor(world, e.Target, attacker) : 1;
        DodgeXp(world, e.Target, dc, e.Position.X, dodged: e.Position.Y > 0, xpScale);
    }

    /// <summary>
    /// Dodge experience (<c>FUN_1408c6360</c>, <b>Verified</b>, docs/game/character-stats.md "Combat XP"): against <paramref name="attackerRating"/>
    /// with the defender's effective dodge (<c>FUN_140885190</c> with its guard flag) and its encumbrance factor.
    /// </summary>
    void DodgeXp(World world, int d, CharacterCold dc, float attackerRating, bool dodged, float xpScale = 1)
    {
        _xp.Dodge(dc.Stats!, dc.Race!, DodgeRating(dc, guard: true, trained: true), attackerRating, dc.Fighter!.EncumbranceFactor, dodged,
            FightersAt(world, d), xpScale);
    }

    /// <summary>
    /// Applies one blow (<see cref="BlowEffect"/>): the outcome against the defender's reaction (a miss, a block or a dodge ends there), else the
    /// hit (<see cref="LandBlow"/>).
    /// </summary>
    void ApplyBlow(World world, in Effect e)
    {
        var table = world.Characters;
        int a = e.Source, d = e.Target, blow = e.Arg, seq = (int)e.Amount, now = (int)world.Tick;
        ref var aSlot = ref _write[a];
        ref var dSlot = ref _write[d];

        // A blow thrown in Act lands even when Act then ended or restarted the swing on the same tick (the original resolves it inside the swing
        // update); only a hit, knock-out or kill applied earlier this tick takes the swing away from its attacker. It carries its technique, and
        // touches the attacker's swing only while that is still the one.
        if (aSlot.CancelTick == now) return;
        if (world.Players.Sparring.Opponent(a) is { } opponent && (opponent != d || table.Cold(d)?.Medical?.Incapacitated == true)) return;

        bool live = aSlot.AttackSeq == seq && aSlot.AttackTech >= 0;
        var ac = table.Cold(a);
        var dc = table.Cold(d);
        if (ac is null || dc is null || ac.Fighter is null || dc.Fighter is null || ac.Stats is null || dc.Stats is null || ac.Medical is null
            || dc.Medical is null || ac.Race is null || dc.Race is null)
            return;

        var tech = _techniques[(int)e.Position.X];
        var prev = table.Previous;
        int direction = HitOutcomes.Facing(tech.DirectionOf(blow),
            HitOutcomes.Behind(prev[a].Position, prev[d].Position, table.Next[d].Yaw));

        // The defender was in the attack zone when the blow arrived (Strike); its active block/dodge decides the outcome, or its held plain block
        // (+0x150, never cleared on stumble or post-block pause; FUN_140665fa0 / FUN_1406082f0 / FUN_1405b4bb0).
        CombatTechnique? reaction = dSlot.ReactTech >= 0 && !dSlot.Down && now >= dSlot.StunUntil ? _techniques[dSlot.ReactTech] : null;
        float progress = reaction is not null ? Math.Clamp((now - dSlot.ReactStart) / dSlot.ReactLength, 0, 1) : 0;
        if (reaction is null && !dSlot.Down && dSlot.HeldBlockTech >= 0 && dc.Fighter.CanBlock && !CharacterFacts.GettingUp(dc, now))
        {
            reaction = _techniques[dSlot.HeldBlockTech];
            progress = dSlot.HeldBlockEnded
                ? 1.01f
                : Math.Clamp((now - dSlot.HeldBlockStart) / MathF.Max(1, dSlot.HeldBlockLength), 0, 1);
        }

        var outcome = HitOutcomes.Decide(reaction, progress, direction);

        // A hit's packet, which a code mod's filter may change, or cancel the hit, which makes it a miss (CombatHitFilters).
        var packet = outcome == BlowOutcome.Hit ? BlowPacket(world, a, ac, dc, ac.Fighter, dc.Fighter, tech, blow) : default;
        if (outcome == BlowOutcome.Hit && !FiltersPass(world, a, d, seq, blow, aSlot, ref packet)) outcome = BlowOutcome.Missed;

        if (live) aSlot.LastOutcome = outcome;
        else if (aSlot.AttackSeq == seq) Pause(world, ref aSlot, outcome, now);

        // Any blow at a character ends its attack slot at the attacker, whatever the outcome (FUN_14060a2f0).
        _attackSlots.Release(table.IdOf(a), TimedSlots(world, a), table.IdOf(d), by: a);

        // A blow that lands or is blocked takes the defender off the attacker's list of fighters it lets close in (attackImpactCheck →
        // CombatClass::removeAttackerH on the attacker's own list, docs/game/combat.md "Attack slots and circling"): a defender fighting the attacker
        // asks again before its next swing.
        if (outcome is BlowOutcome.Hit or BlowOutcome.Blocked && dSlot.TargetSlot == a && dSlot.TargetGeneration == prev[a].Generation)
            dSlot.Engaged = false;
        if (outcome is BlowOutcome.Hit or BlowOutcome.Blocked) _alerted.Remove(a, table.IdOf(d));

        // Every blow that reaches a character, blocked and dodged ones too, makes its squad take the attacker for an enemy, also a blow aimed at
        // another (FUN_1404394f0 calls FUN_1406744a0 with 4 before it looks at the outcome). One a mod's filter cancelled does not (engine choice).
        if (outcome != BlowOutcome.Missed && world.Players.Sparring.Opponent(a) != d)
            world.SystemOf<Dialogue.DialogueSystem>()?.TagEnemy(world, d, a);

        switch (outcome)
        {
            case BlowOutcome.Missed:
                Record(now, a, d, blow, outcome, -1, default, false, false);
                return;
            case BlowOutcome.Blocked:
                ApplyBlocked(world, a, d, blow, ac, dc, tech, now);
                ReportDefence(world, a, d, seq, blow, CombatDefenceKind.Blocked, ac, dc, tech);
                return;
            case BlowOutcome.Dodged:
                float dodgeXpScale = world.Players.Sparring.XpFactor(world, a, d);
                aSlot.Evaded++;
                dSlot.Dodges++;
                GainCombatXp(world, a, d, ac, dc, XpEvent.Event6, null, xpScale: dodgeXpScale);
                Punch(world, a, ac, dc, tech, blow, 0, dodgeXpScale);
                Record(now, a, d, blow, outcome, -1, default, false, false);
                ReportDefence(world, a, d, seq, blow, CombatDefenceKind.Dodged, ac, dc, tech);
                return;
        }

        LandBlow(world, e, ref aSlot, ref dSlot, ac, dc, tech, direction, packet);
    }

    /// <summary>
    /// Asks the code mods' hit filters about a melee blow about to land (<see cref="ICombatHitFilter"/>); false when one cancels it.
    /// </summary>
    static bool FiltersPass(World world, int a, int d, int seq, int blow, in CombatSlot aSlot, ref DamagePacket packet)
    {
        if (!world.CombatHitFilters.Active) return true;

        var table = world.Characters;
        bool intended = d == aSlot.TargetSlot && table.Previous[d].Generation == aSlot.TargetGeneration;
        return world.CombatHitFilters.Pass(world, CombatHitSource.Melee, table.IdOf(a), table.IdOf(d), seq, blow, intended, ref packet);
    }

    /// <summary>
    /// Tells the code mods' defence observers of a blocked or dodged blow (<see cref="ICombatDefenceObserver"/>); nothing without one. Serial
    /// (Commit), after the block's or dodge's own consequences.
    /// </summary>
    void ReportDefence(World world, int a, int d, int seq, int blow, CombatDefenceKind kind, CharacterCold ac, CharacterCold dc, CombatTechnique tech)
    {
        if (!world.CombatDefenceObservers.Active) return;

        bool parry = kind == CombatDefenceKind.Blocked && Parried(ac, dc, tech, blow, d);
        var table = world.Characters;
        ref readonly var aSlot = ref _write[a];
        bool intended = d == aSlot.TargetSlot && table.Previous[d].Generation == aSlot.TargetGeneration;
        var defence = new CombatDefence(world.Tick, table.IdOf(a), table.IdOf(d), seq, blow, kind, parry, intended);
        world.CombatDefenceObservers.Observe(world, defence);
    }

    /// <summary>
    /// Whether a block was a weapon's parry (<see cref="IsParry"/>) and not a dodge technique counted as a block.
    /// </summary>
    bool Parried(CharacterCold ac, CharacterCold dc, CombatTechnique tech, int blow, int d) =>
        (_write[d].ReactTech < 0 || !_techniques[_write[d].ReactTech].IsDodge) && IsParry(ac, dc, tech, blow);

    /// <summary>
    /// A blocked blow (<c>FUN_1404394f0</c> / <c>FUN_140665540</c>, <b>Verified</b>): the parry and block counts and XP, the block's sound and sparks
    /// (a dodge that counts as a block is silent), the defender's 0.01 s side-recheck timer (+0x274), and the puncher's own limb. A blocked blow does
    /// not cut the attacker's swing or multi-hit combo.
    /// </summary>
    void ApplyBlocked(World world, int a, int d, int blow, CharacterCold ac, CharacterCold dc, CombatTechnique tech, int now)
    {
        var prev = world.Characters.Previous;
        ref var aSlot = ref _write[a];
        ref var dSlot = ref _write[d];
        aSlot.Parried++;
        dSlot.Blocks++;
        dSlot.ReactCheckTick = now + 1;
        float xpScale = world.Players.Sparring.XpFactor(world, a, d);
        GainCombatXp(world, a, d, ac, dc, XpEvent.GlancingHit, XpEvent.Defended, xpScale: xpScale);

        // A dodge technique that counts as a block (the base game's "Dodge back" rows are flagged both) is silent: it looks like a dodge, and
        // the block impact sounds like a hit. A held plain block (ReactTech < 0) is never a dodge.
        bool isDodge = dSlot.ReactTech >= 0 && _techniques[dSlot.ReactTech].IsDodge;
        bool parry = IsParry(ac, dc, tech, blow);
        if (!isDodge) Sound(world, SoundKind.Blocked, d, a, prev[d].Position, unarmed: !parry, robot: false);

        // A parry throws sparks at the parrying weapon (FUN_1404394f0, IsParry); a fist blow of a plain hand-to-hand impact does not.
        if (!isDodge && parry) world.BlockSparks?.Enqueue(Id(world, d));

        Punch(world, a, ac, dc, tech, blow, 5, xpScale);
        Record(now, a, d, blow, BlowOutcome.Blocked, -1, default, false, false);
    }

    /// <summary>
    /// A blow that hits (<see cref="ApplyBlow"/> checked both fighters, their stats, bodies and races): its packet (<see cref="BlowPacket"/>, as the
    /// hit filters left it) through armour and the body, the medical events, the defender down or staggered, XP, sounds, blood, the knock-down,
    /// crimes and relations, the record, the hit observers and a death's report (<see cref="DeathObservers"/>).
    /// </summary>
    void LandBlow(World world, in Effect e, ref CombatSlot aSlot, ref CombatSlot dSlot, CharacterCold ac, CharacterCold dc, CombatTechnique tech,
        int direction, DamagePacket packet)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int a = e.Source, d = e.Target, blow = e.Arg, seq = (int)e.Amount, now = (int)world.Tick;
        var fighter = ac.Fighter!;
        var target = dc.Fighter!;
        float toughness = dc.Stats!.ScaledToughness;
        var sparring = world.Players.Sparring;
        var ring = sparring.Ring;
        var ctx = MakeContext(world, d, dc) with { PullBlow = sparring.Opponent(a) == d, Arena = ring?.Opponent(a) == d };
        if (!ctx.Arena && ring?.Opponent(d) != null) ring.Interrupted = true;

        var events = _hitEvents;   // Apply is serial, so one list serves every hit
        events.Clear();
        var cover = new CoverRoll(world.Seed, Rng.Key(table.IdOf(d)), a, seq, blow);
        var medical = dc.Medical!;
        bool defenderWasDown = Bodies.CharacterFacts.Down(dc);
        bool observe = world.WantsCombatHits;
        bool wasAlive = observe && !medical.Dead, wasIncapacitated = observe && medical.Incapacitated;
        bool intended = observe && d == aSlot.TargetSlot && prev[d].Generation == aSlot.TargetGeneration;
        Bodies.HealthObservers.Before(world, d);
        var (part, damage, absorbed, struck) = !ctx.PullBlow && ac.IsPlayer && world.Players.OfCharacter(ac) is { OnePunch: true }
            ? HitResolver.LandLethal(medical, ctx, DebugCheats.OnePunchDamage, tech.LowStrike, direction == 6, events)
            : HitResolver.LandDetailed(medical, ctx, packet, world.ArmourFilters.Pieces(world, CombatHitSource.Melee, table.IdOf(d), target), cover,
                toughness, tech.LowStrike, direction == 6, _combat, events);
        Bodies.HealthObservers.After(world, d, Bodies.HealthChangeKind.Hit);
        FloatHit(world, d, dc, ac.IsPlayer, ac.Faction, part, damage, absorbed);
        aSlot.Landed++;
        dSlot.Taken++;
        dSlot.HitTick = now;
        dSlot.HitPart = part;
        dSlot.HitFrom = a;
        dSlot.HitHeavy = false;

        // From behind (docs/animation.md "Hit reactions"): the attacker is more than 90 degrees off the defender's heading (yaw 0 along +Z,
        // towards +X), using Next[d].Yaw to match ApplyBlow's direction check after a synchronous block turn.
        var toAttacker = new Vector2(prev[a].Position.X - prev[d].Position.X, prev[a].Position.Z - prev[d].Position.Z);
        float defenderYaw = table.Next[d].Yaw;
        dSlot.HitBehind = toAttacker.X * StrictMathF.Sin(defenderYaw) + toAttacker.Y * StrictMathF.Cos(defenderYaw) < 0;

        if (ctx.Arena)
        {
            ring!.Hit(d, damage);
            Sound(world, SoundKind.Hit, d, a, prev[d].Position, heavy: false, unarmed: fighter.Unarmed, robot: ac.Race!.IsRobot);
            return;
        }

        float xpScale = sparring.XpFactor(world, a, d);
        var (knockout, death) = HitEvents(world, d, dc, medical, dc.Race!, part, events, table.IdOf(a), xpScale);
        if (ShackledKnockOut(world, a, seq, blow, d, dc, medical, ctx)) knockout = true;

        bool outsideGettingUp = dSlot.TargetSlot < 0 && !dc.InCombat && CharacterFacts.GettingUp(dc, now);
        BlowReaction(world, ref dSlot, d, dc, medical, damage, toughness, now, table.IdOf(a), seq, blow);
        GainCombatXp(world, a, d, ac, dc, XpEvent.HitDealt, XpEvent.HitTaken, packet.Cut + packet.Blunt + packet.Pierce + packet.Stun, xpScale);

        // An unarmed one (stat-set kind 5) hit trains dodge in place of melee defence (FUN_1408c6980 event 4 -> FUN_1408c6360), against the
        // attacker's rating.
        if (target.Unarmed) DodgeXp(world, d, dc, aSlot.AttackSkill, dodged: false, xpScale);
        Punch(world, a, ac, dc, tech, blow, PunchMaterial(struck), xpScale);
        Sound(world, SoundKind.Hit, d, a, prev[d].Position, heavy: dSlot.HitHeavy, unarmed: fighter.Unarmed, robot: ac.Race!.IsRobot);
        Splash(world, d, dc, -new Vector2(toAttacker.X, toAttacker.Y), damage.Cut + damage.Blunt + damage.Pierce, fighter.Unarmed ? -1 : a);
        if (knockout || death) Knockdown(world, d, dc, -toAttacker, damage.Cut + damage.Blunt + damage.Pierce, part);
        if (death && world.Luckyren) dc.Burst = -new Vector2(toAttacker.X, toAttacker.Y);
        if (medical.Incapacitated) Sound(world, SoundKind.Down, d, a, prev[d].Position, fatal: death);

        BlowConsequences(world, a, d, ac, dc, medical, death, defenderWasDown);
        float dealt = damage.Cut + damage.Blunt + damage.Pierce + damage.ExtraStun;
        bool newlyDown = (!wasIncapacitated && medical.Incapacitated) || (wasAlive && death);
        world.Players.BossClaims.RecordHit(world, ac.Faction, table.IdOf(d), dealt, newlyDown);
        if (newlyDown && ac.IsPlayer && dc.IsPlayer) world.Players.Wars.RecordCasualty(world, ac.Faction, dc.Faction);

        // FUN_140439836 -> FUN_14099a0c7: a hit on a character getting up outside a fight runs the 10% knock-down roll after BlowConsequences so
        // alarms, speech interrupts, and casualty checks see the pre-knock-down state.
        if (outsideGettingUp && !medical.Incapacitated)
            UnderAttackGettingUp(world, d, dc, ((ulong)(uint)a << 32) ^ ((ulong)(uint)seq << 4) ^ (ulong)(uint)blow);
        Record(now, a, d, blow, BlowOutcome.Hit, part, damage, knockout, death);
        if (observe && part >= 0)
        {
            world.ObserveCombatHit(new CombatHit(world.Tick, CombatHitSource.Melee, table.IdOf(a), table.IdOf(d), seq, blow, part,
                damage, absorbed, prev[d].Position, new(-toAttacker.X, 0, -toAttacker.Y), defenderYaw,
                direction, tech.LowStrike, intended, wasAlive, wasIncapacitated));
        }

        if (death) DeathObservers.Report(world, d, table.IdOf(a), DeathSite.Melee);
    }

    /// <summary>
    /// A blow's damage packet: the fist packet of one fighting unarmed or the weapon's, against the defender's kind (robot, animal or human) and
    /// race, times the impact point's power (<see cref="Powered"/>).
    /// </summary>
    DamagePacket BlowPacket(World world, int a, CharacterCold ac, CharacterCold dc, Fighter fighter, Fighter target, CombatTechnique tech, int blow)
    {
        var race = dc.Race!;
        TargetKind kind = race.IsRobot ? TargetKind.Robot : target.IsAnimal ? TargetKind.Animal : TargetKind.Human;
        float skill = WeaponSkillLevel(ac, fighter);
        float dex = Eff(ac, StatsEnumerated.Dexterity);
        float str = Eff(ac, StatsEnumerated.Strength);
        var packet = fighter.Unarmed
            ? DamageFormulas.UnarmedPacket(UnarmedRating(world, a, ac, fighter), ac.Stats!.ScaledToughness, str, fighter.FistsItem, kind,
                race.StringId, fighter.DamageOutput, _combat, LimbUnarmedBonus(world, ac.Medical!))
            : DamageFormulas.Packet(skill, dex, str, fighter.Weapon!, kind, race.StringId, fighter.DamageOutput, _combat);

        return Powered(packet, tech, blow);
    }

    /// <summary>
    /// Names <paramref name="by"/> as the attacker of a part a hit cut off, for the limb notice (<see cref="LimbChange.By"/>).
    /// </summary>
    static void NoteSeveredBy(MedicalState medical, int part, CharacterId by)
    {
        if (part < 0 || part >= medical.Parts.Count) return;

        medical.Parts[part].LossBy = by;
    }

    /// <summary>
    /// The medical events of a blow or bolt that landed on <paramref name="part"/>: the toughness XP of a vital part down
    /// (<see cref="XpService.ToughnessFromKnockOut"/>) and of a lost limb, the look's lost head or limb and the victim's lost-limb line. Returns
    /// whether it was knocked out and whether it died.
    /// </summary>
    (bool Knockout, bool Death) HitEvents(World world, int v, CharacterCold dc, MedicalState medical, RaceData race, int part,
        List<MedicalEvent> events, CharacterId by, float xpScale = 1)
    {
        var table = world.Characters;
        bool vitalDown = part >= 0 && medical.Parts[part] is { IsVital: true, IsDown: true };
        if (vitalDown && dc.Stats is { } hurt) _xp.ToughnessFromKnockOut(hurt, race, xpScale);

        bool knockout = false, death = false;
        foreach (var ev in events)
        {
            switch (ev.Kind)
            {
                case MedicalEventKind.KnockedOut:
                    knockout = true;
                    break;
                case MedicalEventKind.Died:
                    death = true;
                    break;
                case MedicalEventKind.Decapitated:
                    // the look loses its head (nothing drops)
                    table.LimbsChanged.Enqueue((v, -1, false));
                    break;
                case MedicalEventKind.PartSevered:
                    NoteSeveredBy(medical, ev.Part, by);
                    LimbCut.Apply(world, v, dc, medical, ev, _xp, limbDrops: true);
                    break;
            }
        }

        return (knockout, death);
    }

    /// <summary>
    /// A shackled defender is knocked out instead of staggered a quarter of the time (<c>Character::_startStumble</c>: <c>MedicalSystem::knockout</c>
    /// with factor 0.002, the floor of 3 s). True when it was.
    /// </summary>
    static bool ShackledKnockOut(World world, int a, int seq, int blow, int d, CharacterCold dc, MedicalState medical, in MedicalContext ctx)
    {
        var table = world.Characters;
        bool knockedOut = !medical.Incapacitated && Meitou.Simulation.Locks.LockSystem.WornShackles(dc) is not null
            && CombatRolls.Float(world.Seed, Rng.Key(table.IdOf(d)), CombatRoll.Shackled,
                CombatRolls.BlowCounter(a, seq, blow, 0)) < ShackledKnockout;
        if (!knockedOut) return false;

        medical.KnockOut(medical.PutDownKoSeconds(ctx, 0.002f));
        return true;
    }

    /// <summary>
    /// The defender's reaction to a hit: down (its swing and reaction cut off), else a stagger, heavy past the stumble threshold, as the reaction
    /// filters leave it (<see cref="ReactionOf"/>).
    /// </summary>
    void BlowReaction(World world, ref CombatSlot dSlot, int d, CharacterCold dc, MedicalState medical, in HitDamage damage, float toughness, int now,
        CharacterId attacker, int seq, int blow)
    {
        if (medical.Incapacitated)
        {
            dSlot.Down = true;
            dSlot.AttackTech = -1;
            dSlot.CancelTick = now;
            dSlot.NextBlow = 0;
            dSlot.ReactTech = -1;
            dSlot.ClearHeldBlock();
            return;
        }

        float stagger = damage.Cut + damage.Blunt + damage.Pierce + damage.ExtraStun;
        float threshold = DamageFormulas.StumbleThreshold(toughness, _combat);
        var kind = stagger > threshold ? BlowReactionKind.Heavy : BlowReactionKind.Light;
        var victim = world.Characters.IdOf(d);
        var ask = new BlowReactionAsk(world.Tick, CombatHitSource.Melee, attacker, victim, seq, blow, damage, stagger, threshold, kind);
        kind = ReactionOf(world, ask);
        if (kind != BlowReactionKind.None)
            Stagger(world, ref dSlot, d, dc, kind == BlowReactionKind.Heavy, now, CombatRolls.BlowCounter(attacker.Slot, seq, blow, 0));
    }

    /// <summary>
    /// A hit's reaction after the reaction filters (<see cref="IBlowReactionFilter"/>); the game's without one.
    /// </summary>
    static BlowReactionKind ReactionOf(World world, in BlowReactionAsk ask) =>
        world.BlowReactionFilters.Active ? world.BlowReactionFilters.Pass(world, ask) : ask.Kind;

    /// <summary>
    /// What a hit means beyond the fighters: the police-hit rule first (the game's hit outcome runs before the damage), then the victim's alarm,
    /// replan and broken-off conversation and its faction's relation events (docs/game/factions-squads-towns.md 3.5), and a unique's death.
    /// <paramref name="defenderWasDown"/>: the defender was down before the blow landed.
    /// </summary>
    void BlowConsequences(World world, int a, int d, CharacterCold ac, CharacterCold dc, MedicalState medical, bool death, bool defenderWasDown)
    {
        var table = world.Characters;
        if (death) medical.DeathCharged = true;
        if (world.Players.Sparring.Opponent(a) == d) return;

        Crimes?.Hit(world, a, d, defenderWasDown);
        if (!medical.Incapacitated)
        {
            // the victim senses its attacker, with the alarm flag (FUN_140999f00)
            var victimId = table.IdOf(d);
            bool fightOff = FightOff(table, victimId, dc, ranged: false);
            world.SystemOf<AggroSystem>()?.Alarm(world, victimId, table.IdOf(a));
            HitReplan(dc, world.Tick, fightOff);
            BasherReplans(world, d, dc);

            // With its fight off the call also ends the victim's sneaking (FUN_140999f00 from FUN_1404394f0, Verified): a staggered knock-out's
            // attacker stands up, until the order's restart sneaks again (#1792).
            // It puts the attacker on the victim's engaged list too (FUN_140666e20), whomever the blow was aimed at.
            if (fightOff)
            {
                dc.Orders &= ~Player.CharacterOrders.Sneak;
                PushAlerted(world, d, a);
                RetaliationSystem.FightOffAttacked(world, d, a);
            }
        }

        Deeds?.Blow(world, a, d, medical.Incapacitated, death);
        if (medical.Incapacitated) SquadDefeat.After(world, Memory, a, d);

        // A blow that leaves the victim out cold or dead names the striker its defeater (FUN_1404394f0, Character +0x2c0)
        if (medical.Incapacitated) dc.DefeatedBy = table.IdOf(a);

        // A unique killed: dead in the registry, with the player flag when the killer is the player's (the body pass would mark it dead without).
        if (death && world.Uniques.RecordOf(world.Characters.IdOf(d)) is { } unique)
            world.Uniques.Died(unique, ac.IsPlayer, dc.Faction, ac.Faction);
    }

    /// <summary>
    /// A death no striker was charged with (bleeding out, hunger, a wound worsening, a death item taken, an execution, a bolt whose shooter is gone)
    /// is charged to the character that beat the dead one down last (<see cref="CharacterCold.DefeatedBy"/>), as the death function reads it
    /// (<c>FUN_1407a6200</c>, <b>Verified</b>): the relation event and memory of <see cref="FactionDeeds.Died"/>, and a unique's player flag when
    /// that character is the player's. A striker's own kill is <see cref="FactionDeeds.Blow"/>'s (<see cref="MedicalState.DeathCharged"/>).
    /// </summary>
    public void Died(World world, in CharacterDeath death)
    {
        var table = world.Characters;
        if (Deeds is not { } deeds || death.OffScreen || !table.TryResolveNext(death.Victim, out int d)) return;
        if (table.Cold(d) is not { Medical.DeathCharged: false } dc) return;
        if (!table.TryResolveNext(dc.DefeatedBy, out int a) || a == d || table.Cold(a) is not { } ac) return;

        deeds.Died(world, a, d);
        if (ac.IsPlayer && world.Uniques.RecordOf(death.Victim) is { } unique)
            world.Uniques.Died(unique, true, dc.Faction, ac.Faction);
    }

    /// <summary>
    /// Meitou (docs/modding.md "Carriers"): a blow a mod dealt in <paramref name="attacker"/>'s name landed on <paramref name="victim"/> (it was
    /// up; a carrier its driver ran into it), the mod having dealt the damage. An engine choice, as the original has no such blow: it is the
    /// attacker's unprovoked attack and landed blow, so the victim's crime, relation, defeat and alarm rules all run as for a punch
    /// (<see cref="BlowConsequences"/>; a player's attacker gets the Assault an attack order's start gives), and it is the victim's melee alert
    /// (<see cref="RetaliationSystem.ModBlow"/>: its squad takes the attacker for an enemy). Slots of the character table; serial phases.
    /// </summary>
    public void ModBlow(World world, int attacker, int victim, bool death)
    {
        var table = world.Characters;
        if (table.Cold(attacker) is not { } ac || table.Cold(victim) is not { Medical: { } medical } dc) return;

        if (ac.IsPlayer) Crimes?.Assault(world, attacker, victim);
        BlowConsequences(world, attacker, victim, ac, dc, medical, death, defenderWasDown: false);
        world.SystemOf<RetaliationSystem>()?.ModBlow(world, attacker, victim);
    }

    /// <summary>
    /// The martial artist's own limb takes its blow (<c>MedicalSystem::punchSomething</c> <c>FUN_140666780</c>, <b>Verified</b>, docs/game/combat.md
    /// "Punch self-damage"), at the end of every take-hit: <paramref name="material"/> is the hit material, 5 blocked, 0 dodged, a hit's from what it
    /// struck (<see cref="PunchMaterial"/>), and 1 (metal) against a robot race. Only a person fighting with fists whose race is not a robot, on the
    /// limb of the blow's impact point (<c>limb N</c>; 4, the weapon, takes none) unless a prosthetic is fitted there. Packet: cut 2 and blunt 2 on
    /// metal, cut 5 and blunt 1 blocked, cut 1 and blunt 1 on chain, else blunt 1; times (1 - 0.5 x (fist rating + toughness x scale) / 100),
    /// unclamped, x the Global damage multiplier x the gear's <c>fist injury mult</c>. The punch then pays the puncher's toughness XP
    /// (<see cref="XpService.ToughnessFromDamage"/>).
    /// </summary>
    void Punch(World world, int a, CharacterCold ac, CharacterCold dc, CombatTechnique tech, int blow, int material, float xpScale = 1)
    {
        var f = ac.Fighter!;
        if (!f.Unarmed || f.IsAnimal || ac.Race!.IsRobot || world.Players.Sparring.Ring?.Opponent(a) != null) return;

        int limb = tech.LimbOf(blow);
        if (limb is < 0 or > 3) return;

        if (dc.Race!.IsRobot) material = 1;
        var (cut, blunt) = material switch { 1 => (2f, 2f), 5 => (5f, 1f), 6 => (1f, 1f), _ => (0f, 1f) };
        var stats = ac.Stats!;
        float k = (1 - 0.5f * (UnarmedRating(world, a, ac, f) + stats.ScaledToughness) * 0.01f) * _options.GlobalDamageMultiplier * f.FistInjury;
        Bodies.HealthObservers.Before(world, a);
        bool hurt = ac.Medical!.PunchDamage(limb, cut * k, blunt * k, _constants);
        Bodies.HealthObservers.After(world, a, Bodies.HealthChangeKind.Hit);
        if (hurt) _xp.ToughnessFromDamage(stats, ac.Race, material, xpScale);
    }

    /// <summary>
    /// A landed blow's hit material (the take-hit <c>FUN_1404394f0</c> maps the medical hit's out value through the table {2, 2, 6, 1}, <b>Verified</b>
    /// disassembly): flesh (2) for bare skin, cloth or leather, chain (6) for chain, metal (1) for metal plate or a fitted prosthetic.
    /// </summary>
    static int PunchMaterial(ArmourType? struck) => struck switch
    {
        ArmourType.Chain => 6,
        ArmourType.MetalPlate => 1,
        _ => 2,
    };

    /// <summary>
    /// A blow's packet times its impact point's <c>power N</c> (stored x0.01): cut, blunt, pierce and extra stun (<b>Verified</b>,
    /// <c>attackImpactCheck</c> FUN_14060a2f0 scales the first four <c>Damages</c> fields; base data: 60 / 40 on <c>Downward combo</c>, 180 on <c>ma
    /// mega kick</c>).
    /// </summary>
    internal static DamagePacket Powered(in DamagePacket p, CombatTechnique tech, int blow)
    {
        float k = tech.PowerOf(blow) * 0.01f;
        return p with { Cut = p.Cut * k, Blunt = p.Blunt * k, Pierce = p.Pierce * k, Stun = p.Stun * k };
    }

    /// <summary>
    /// The cover roll of one blow: a function of the defender, the blow and the armour piece.
    /// </summary>
    readonly struct CoverRoll(ulong seed, ulong defenderKey, int attacker, int attackSeq, int blow) : ICoverRoll
    {
        /// <summary>
        /// The roll for armour <paramref name="piece"/> covering the blow.
        /// </summary>
        public float Roll(int piece) =>
            CombatRolls.Float(seed, defenderKey, CombatRoll.Cover, CombatRolls.BlowCounter(attacker, attackSeq, blow, piece));
    }

    /// <summary>
    /// Queues the damage floater of a landed hit when the host shows them (<see cref="World.Floaters"/>). On a server also records each present
    /// remote seat whose active squad holds temporary enemy or ally tags on the target, so each viewer receives its own tints.
    /// </summary>
    void FloatHit(World world, int d, CharacterCold dc, bool sourceIsPlayer, int sourceFaction, int part, in HitDamage damage,
        in ArmourAbsorbed absorbed)
    {
        if (world.Floaters is not { } queue || part < 0) return;

        var id = world.Characters.IdOf(d);
        bool tagged = Memory is not null && world.Player.Squad >= 0;
        int[]? tempEnemySeats = null;
        int[]? tempAllySeats = null;
        if (world.Settings.Server is not null && Memory is { IsEmpty: false } memory)
            CollectTempSeats(world, memory, id, out tempEnemySeats, out tempAllySeats);

        queue.Enqueue(Floater.Hit(id, world.Characters.Previous[d].Position, dc.IsPlayer, sourceIsPlayer,
            dc.Medical!.Parts[part].Template.Name, damage, absorbed)
            with
        {
            TargetTempEnemy = tagged && Memory!.HasShort(world, world.Player.Squad, id, Dialogue.MemoryTag.TempEnemy),
            TargetTempAlly = tagged && Memory!.HasShort(world, world.Player.Squad, id, Dialogue.MemoryTag.TempAlly),
            TargetFaction = dc.Faction,
            SourceFaction = sourceFaction,
            TempEnemySeats = tempEnemySeats,
            TempAllySeats = tempAllySeats,
        });
    }

    /// <summary>
    /// Finds present remote seats whose active squad holds <see cref="Dialogue.MemoryTag.TempEnemy"/> or <see cref="Dialogue.MemoryTag.TempAlly"/>
    /// on <paramref name="target"/>.
    /// </summary>
    static void CollectTempSeats(World world, Dialogue.SquadMemory memory, CharacterId target, out int[]? enemySeats, out int[]? allySeats)
    {
        List<int>? enemies = null;
        List<int>? allies = null;
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Id == 0 || seat.Away || seat.Squad < 0) continue;

            uint tags = memory.Read(world, seat.Squad, target).Short;
            if ((tags >> Dialogue.MemoryTag.TempEnemy & 1) != 0) (enemies ??= []).Add(seat.Id);
            if ((tags >> Dialogue.MemoryTag.TempAlly & 1) != 0) (allies ??= []).Add(seat.Id);
        }

        enemySeats = enemies?.ToArray();
        allySeats = allies?.ToArray();
    }

    /// <summary>
    /// Adds the blow to the combat log while <see cref="CombatOptions.RecordLog"/> is on.
    /// </summary>
    void Record(int now, int a, int d, int blow, BlowOutcome outcome, int part, in HitDamage damage, bool knockout, bool death)
    {
        if (Settings.RecordLog)
            _log.Add(new CombatLogEntry(now, a, d, blow, outcome, part, damage.Cut, damage.Blunt, damage.Pierce, damage.ExtraStun, knockout, death));
    }

    #endregion

    #region Reactions

    /// <summary>
    /// A hit's reaction (<b>Verified</b>, FUN_1404391f0 / FUN_140665490, docs/game/combat.md "Hit reactions"): a stumble clip is picked unless the
    /// hit is light and one is already playing; it is big when heavy and none was playing. A picked clip cancels the defender's own swing (that blow
    /// never lands) and its reaction, and holds it helpless until the clip ends (the knockback is the clip's root motion). With no clip to play the
    /// swing is still cancelled, with a short pause. Takes effect at the next Act. A <paramref name="bolt"/> leaves one getting up alone with no
    /// knock-down roll (its shot handler <c>FUN_140999d50</c> has none).
    /// </summary>
    void Stagger(World world, ref CombatSlot dSlot, int d, CharacterCold dc, bool heavy, int now, ulong counter, bool bolt = false)
    {
        // The debug "No stumbling": a player character keeps its swing, reaction and task, whatever the hit.
        if (dc.IsPlayer && world.Players.OfCharacter(dc) is { NoStumble: true }) return;

        // Outside a fight (docs/game/combat.md "Stagger outside a fight"): one getting up is left alone here (its 10% knock-down roll runs after
        // BlowConsequences in LandBlow); any other drops its task behind Stumbling order 147, including turret gunners (0x14043944e..0x1404394b4).
        bool outsideFight = dSlot.TargetSlot < 0 && !dc.InCombat;
        if (outsideFight && CharacterFacts.GettingUp(dc, now)) return;

        if (outsideFight && dc.Gunning is null)
        {
            // a put-down is finished by the hit, a lift past its attach keeps the body
            world.SystemOf<Carrying.CarrySystem>()?.Interrupted(world, d);
            Restart(world.Characters, d, dc);
        }

        HitReaction(world, ref dSlot, d, dc, heavy, now, counter);

        // forceOrderInsert pushes 147 to the front and replans, after the clip set the stumble's hold (its task ends with it)
        if (outsideFight) BodyOrders.Stumble(world, d);
    }

    /// <summary>
    /// The clip of a hit's reaction (<see cref="Stagger"/>, <c>FUN_1404391f0</c> / <c>FUN_140665490</c>): a light hit while a stumble plays changes
    /// nothing; a picked stumble clip cancels the swing and reaction and holds the character until the clip ends; without a clip (every animal, or
    /// when no clip fits) the swing and reaction continue and only an active state-6 wait is overwritten with <see cref="CombatTuning.InterruptPause"/>.
    /// </summary>
    void HitReaction(World world, ref CombatSlot dSlot, int d, CharacterCold dc, bool heavy, int now, ulong counter)
    {
        bool stumbling = dSlot.StumbleClip >= 0 && now < dSlot.StunUntil;
        dSlot.HitHeavy = heavy && !stumbling;
        if (stumbling && !heavy) return;

        string? part = dSlot.HitPart >= 0 && dSlot.HitPart < dc.Medical!.Parts.Count ? dc.Medical.Parts[dSlot.HitPart].Template.StringId : null;
        float roll = CombatRolls.Float(world.Seed, Rng.Key(world.Characters.IdOf(d)), CombatRoll.Stumble, counter);
        if (part is not null && StumbleChooser?.Invoke(dc, part, dSlot.HitHeavy, dSlot.HitBehind ? 1 : 0, roll) is { } clip)
        {
            dSlot.AttackTech = -1;
            dSlot.CancelTick = now;
            dSlot.NextBlow = 0;
            dSlot.ReactTech = -1;
            dSlot.StumbleClip = clip.Clip;
            dSlot.StumbleStart = now;
            dSlot.BreakOutTick = now + Math.Max(1, (int)MathF.Round(CombatTuning.BreakOutSeconds / world.TickSeconds));
            dSlot.StunUntil = now + Math.Max(1, (int)MathF.Ceiling(clip.Seconds / world.TickSeconds));

            // the stumble state (8) ends the pause (FUN_14060cf60 clears +0x144)
            dSlot.PauseUntil = 0;
            dSlot.AskTick = 0;
            dc.StaggeredUntil = dSlot.StunUntil;
            dSlot.ReadyTick = Math.Max(dSlot.ReadyTick, dSlot.StunUntil);
        }
        else if (dSlot.AttackTech < 0 && dSlot.ReactTech < 0 && now < dSlot.PauseUntil)
        {
            // FUN_140665490 writes deadTimer = calculateDeadTime(4) (0.2 s) without arming +0x144, so it only overwrites an active state-6 wait.
            int until = now + PauseTicks(CombatTuning.InterruptPause, world.TickSeconds);
            dSlot.ReadyTick = until;
            dSlot.PauseUntil = until;
        }

        // or the wait of one told to defend, the same timer (FUN_14060d0b0)
        else if (now < dSlot.AskTick) dSlot.AskTick = now + PauseTicks(CombatTuning.InterruptPause, world.TickSeconds);
    }

    /// <summary>
    /// A task cut off by a hit is planned again from its start (the original ends it and queues it behind Stumbling): its timer and any lift or
    /// knock-out swing start over, and a walk asks for a new path from where the hit left it. What each task keeps of its progress (a lock's pick
    /// time, a site's or a machine's work) stays with its object.
    /// </summary>
    internal static void Restart(CharacterTable table, int slot, CharacterCold cold)
    {
        ref var n = ref table.Next[slot];
        n.TaskTime = 0;
        cold.LiftTime = -1;
        if ((n.Flags & (ushort)MoveFlags.AnyPath) == 0) return;

        Movement.MovementSystem.FreezeRoadProgress(in n, cold);
        n.Flags = (ushort)((n.Flags & ~(ushort)MoveFlags.AnyPath) | (ushort)MoveFlags.NeedPath);
        n.PathCursor = 0;
        cold.PathRequest = 0;
    }

    /// <summary>
    /// The pause after a swing whose last blow was resolved after Act ended the swing (on the same tick): Act chose it from the blow before, so it is
    /// chosen again from this outcome.
    /// </summary>
    void Pause(World world, ref CombatSlot attacker, BlowOutcome outcome, int now)
    {
        // the swing ended with no pause of its own
        if (attacker.ReadyTick <= now) return;

        bool held = attacker.PauseUntil == attacker.ReadyTick;
        attacker.ReadyTick = now + PauseTicks(OutcomePause(outcome), world.TickSeconds);
        if (held) attacker.PauseUntil = attacker.ReadyTick;

        attacker.LastOutcome = outcome;
    }

    #endregion

    #region Experience

    /// <summary>
    /// The XP of a blow for both sides: the attacker's weapon skill (or unarmed) and strength, the defender's defence and toughness by the damage
    /// it took. Both sides' own and opponent skills are effective ratings (<c>FUN_1408c6980</c>, <b>Verified</b>): attack uses
    /// <c>FUN_140884ee0</c> and defence uses <c>FUN_140886290(x, 0)</c> without the guard term; the weapon skill compares with the opponent's defence
    /// on both sides. A blocker with its fists trains martial arts as its weapon skill (CharStats +0x1f8 points at it with no weapon in hand,
    /// <c>FUN_140897f30</c>, <b>Verified</b>); an unarmed attacker trains it as its attack stat alone.
    /// </summary>
    void GainCombatXp(World world, int a, int d, CharacterCold attacker, CharacterCold defender, XpEvent attackerEvent, XpEvent? defenderEvent,
        float damageTaken = 0, float xpScale = 1)
    {
        var af = attacker.Fighter!;
        var df = defender.Fighter!;
        float aAttack = AttackRating(world, a, attacker, af);
        float dDefence = DefenceRating(world, d, defender, df, guard: false);
        var attackerWeapon = af.Unarmed ? StatsEnumerated.None : af.Weapon!.Skill;
        _xp.Combat(attacker.Stats!, attacker.Race!, new CombatXp(attackerEvent, af.Unarmed, attackerWeapon, dDefence, StrengthFactor(attacker, af))
        {
            OwnSkill = aAttack,
            DexterityShare = af.Unarmed ? 1 : af.Weapon!.CuttingShare,
            Opponents = FightersAt(world, a),
            Multiplier = xpScale,
        });
        if (defenderEvent is not { } ev) return;

        var defenderWeapon = df.Unarmed ? StatsEnumerated.MartialArts : df.Weapon!.Skill;
        _xp.Combat(defender.Stats!, defender.Race!, new CombatXp(ev, df.Unarmed, defenderWeapon, aAttack, StrengthFactor(defender, df))
        {
            OwnSkill = dDefence,
            OpponentDefence = DefenceRating(world, a, attacker, af, guard: false),
            DamageTaken = damageTaken,
            Opponents = FightersAt(world, d),
            Multiplier = xpScale,
        });
    }

    /// <summary>
    /// The strength XP factor of a fighter: 1 - encumbrance unarmed, else its weapon's combat weight (<see cref="WeaponStats.CombatWeight"/>)
    /// against its strength.
    /// </summary>
    float StrengthFactor(CharacterCold c, Fighter f) => f.Unarmed
        ? 1 - f.EncumbranceFactor
        : _xp.WeaponWeightStrengthFactor(f.Weapon!.Stats.CombatWeight, c.Stats![StatsEnumerated.Strength] * c.Stats.Scale,
            c.Medical!.StatMultiplier(StatsEnumerated.Strength));

    #endregion
}
