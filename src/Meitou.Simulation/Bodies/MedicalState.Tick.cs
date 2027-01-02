using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The medical tick and what feeds it: food, first aid, splints, the parts' healing and degeneration, blood, hunger and the knock-out timer.
/// </summary>
public sealed partial class MedicalState
{
    #region Food

    /// <summary>
    /// Puts food into the stomach buffer, in hunger levels (a bite of n nutrition is n / 100, <see cref="Items.FeedSystem"/>). The buffer digests
    /// into the hunger level in <see cref="Tick"/>. The original sets the buffer (it eats only with an empty stomach); adding is the same there.
    /// </summary>
    public void Feed(float amount) => Fed += MathF.Max(0, amount);

    #endregion

    #region First aid

    /// <summary>
    /// The bandaging rate of a treatment (<c>FUN_140649a00</c>): lerp(1, 15, min(skill, kit quality) x 0.01) x <c>medic speed mult</c>, x <c>robot
    /// medic speed mult</c> for a robot kit.
    /// </summary>
    public static float TreatmentRate(GameConstants c, float skill, float kitQuality, bool robotKit)
    {
        float t = Math.Clamp(MathF.Min(skill, kitQuality) * 0.01f, 0, 1);
        return (1 + 14 * t) * c.MedicSpeedMult * (robotKit ? c.RobotMedicSpeedMult : 1);
    }

    /// <summary>
    /// One update of bandaging (<c>FUN_140649a00</c>): the first part in part order that the kit type treats and that has room (h + b &lt; M) gets
    /// the rate x dt on its bandaged pool; only when that fills it (clamped to h + b = M) does the next such part get the full rate x dt too, and so
    /// on. An ordinary kit treats only organic parts, a robot kit only robotic ones. <paramref name="touched"/> is how many parts took some (the kit
    /// drains once for each). The unit of <c>dt</c> is <b>Unknown</b> in the original; Meitou passes <b>game seconds</b> (an engine choice: with
    /// hours a 100 HP part would take 2 to 33 game hours to bandage; the medic XP function takes seconds too). Returns the total bandaged.
    /// </summary>
    public float Treat(float dt, float skill, float kitQuality, bool robotKit, in MedicalContext ctx, out int touched) =>
        Bandage(TreatmentRate(ctx.Constants, skill, kitQuality, robotKit) * dt, robotKit, ctx.Race, out touched);

    /// <summary>
    /// Gives <paramref name="amount"/> to the bandaged pool of the first part with room that the kit type treats (null: no kit, any part), moving on
    /// only when a part fills (see <see cref="Treat"/>), and reassesses the collapse (<see cref="_reassessed"/>). A dead patient takes nothing.
    /// </summary>
    public float Bandage(float amount, bool? robotKit, RaceData race, out int touched)
    {
        touched = 0;
        if (Dead || amount <= 0) return 0;

        _reassessed = true;
        float total = 0;
        foreach (var p in _parts)
        {
            if (robotKit is { } robot && p.IsRobotic(race) != robot) continue;
            float room = p.MaxHp - p.Flesh - p.Bandage;
            if (room <= 0) continue;
            float add = MathF.Min(amount, room);
            p.Bandage += add;
            total += add;
            touched++;
            if (amount < room) break;   // not filled: one part per update
        }
        return total;
    }

    /// <summary>
    /// One update of closing a wound (<c>FUN_14064d800</c>), which first aid does before any bandaging: the newest wound's strength falls by <c>medic
    /// speed mult</c> x 2 x lerp(0.0005, 0.03, min(skill, kit quality) x 0.01) x dt, and it closes below 0. Returns false when there is no wound.
    /// </summary>
    public bool CloseWound(float dt, float skill, float kitQuality, GameConstants c)
    {
        if (_wounds.Count == 0) return false;
        float t = Math.Clamp(MathF.Min(skill, kitQuality) * 0.01f, 0, 1);
        int last = _wounds.Count - 1;
        _wounds[last] -= c.MedicSpeedMult * 2 * (0.0005f + (0.03f - 0.0005f) * t) * dt;
        if (_wounds[last] < 0) _wounds.RemoveAt(last);
        return true;
    }

    /// <summary>
    /// The untreated damage a kit of this type could still bandage: the sum over the parts it treats of max(0, M - h - b). Read-only.
    /// </summary>
    public float BandageRoom(RaceData race, bool robotKit)
    {
        float total = 0;
        foreach (var p in _parts)
        {
            if (p.IsRobotic(race) != robotKit) continue;
            total += MathF.Max(0, p.MaxHp - p.Flesh - p.Bandage);
        }
        return total;
    }

    /// <summary>
    /// Below this much untreated damage (HP summed over the parts) a patient counts as treated (an engine choice that keeps float dust from starting
    /// treatments).
    /// </summary>
    public const float FirstAidThreshold = 0.5f;

    /// <summary>
    /// Whether first aid with a kit of this type has something to do: <see cref="BandageRoom"/> above <see cref="FirstAidThreshold"/>. A dead patient
    /// needs none.
    /// </summary>
    public bool NeedsAid(RaceData race, bool robotKit) => !Dead && BandageRoom(race, robotKit) > FirstAidThreshold;

    /// <summary>
    /// The first aid need score the medic finders and the quick right click read (medical <c>+0xac</c> organic / <c>+0xa8</c> robot, KenshiLib
    /// <c>needsFirstAidScoreTotal_fleshy</c> / <c>_robot</c>; the aggregates function <c>FUN_140644e60</c>, <b>Verified</b> by decompile; read
    /// through <c>scoreFirstAidNeed</c> <c>FUN_140643ca0</c>): -0.1 for a dead patient. Per part pct = 100 / M x (flesh + bandage); the organic parts
    /// (no robot race, no fitted limb) and the robotic ones are taken apart, each with the minimum over its vital parts and over all of them, scaled
    /// by 0.01 and set to 1 above 0.999. need = max(0.5 x (1 - worst), 1 - worst vital); the blood term (1 - blood / capacity) x max(0, bleeding -
    /// 1.5 x <paramref name="extraBloodLoss"/>) x 10 replaces it for the race's own kind of kit when larger and above 0.2. So 0 for a patient with
    /// everything bandaged.
    /// </summary>
    public float FirstAidNeed(RaceData race, bool robotKit, float capacity, float extraBloodLoss) =>
        FirstAidNeeds(race, capacity, extraBloodLoss) is var (organic, robot) && robotKit ? robot : organic;

    /// <summary>
    /// Both of <see cref="FirstAidNeed"/>'s scores from one walk of the parts: the organic kit's and the robot kit's.
    /// </summary>
    public (float Organic, float Robot) FirstAidNeeds(RaceData race, float capacity, float extraBloodLoss)
    {
        if (Dead) return (-0.1f, -0.1f);

        var (organic, robot) = PartAidBase(race);
        if (Bleeding > extraBloodLoss * 1.5f)
        {
            float blood = (2f - (Blood / capacity + 1f)) * (Bleeding - extraBloodLoss * 1.5f) * 10f;
            if (!race.IsRobot && organic < blood && blood > 0.2) organic = blood;
            if (race.IsRobot && robot < blood && blood > 0.2) robot = blood;
        }

        return (organic, robot);
    }

    /// <summary>
    /// The parts-only organic and robot aid need for <paramref name="race"/>, cached while no part's version changes.
    /// </summary>
    (float Organic, float Robot) PartAidBase(RaceData race)
    {
        int version = PartVersion();
        lock (_summaryLock)
        {
            if (_aidBaseKnown && _aidBaseCache.Version == version && ReferenceEquals(_aidBaseCache.Race, race))
                return (_aidBaseCache.Organic, _aidBaseCache.Robot);

            float vitalOrganic = 100, anyOrganic = 100, vitalRobot = 100, anyRobot = 100;
            foreach (var p in _parts)
            {
                float pct = 100f / p.MaxHp * (p.Flesh + p.Bandage);
                if (!p.IsRobotic(race))
                {
                    if (pct < vitalOrganic && p.IsVital) vitalOrganic = pct;
                    if (pct < anyOrganic) anyOrganic = pct;
                }
                else
                {
                    if (pct < vitalRobot && p.IsVital) vitalRobot = pct;
                    if (pct < anyRobot) anyRobot = pct;
                }
            }

            static float Scaled(float v)
            {
                float x = (float)((double)v * 0.01);
                return x > 0.999f ? 1 : x;
            }

            float organic = MathF.Max((2f - (Scaled(anyOrganic) + 1f)) * 0.5f, 2f - (Scaled(vitalOrganic) + 1f));
            float robot = MathF.Max((2f - (Scaled(anyRobot) + 1f)) * 0.5f, 2f - (Scaled(vitalRobot) + 1f));
            _aidBaseCache = (version, race, organic, robot);
            _aidBaseKnown = true;
            return (organic, robot);
        }
    }

    /// <summary>
    /// The need above which a patient counts as needing first aid (<c>0.01</c>, the quick right click's and the medic finders' floor,
    /// <b>Verified</b>: <c>DAT_141682ad8</c>).
    /// </summary>
    public const float AidNeedFloor = 0.01f;

    /// <summary>
    /// How much of a kit a treatment uses (<c>FUN_140644250</c>): lerp(<c>medkit drain 99</c>, <c>medkit drain 1</c>, (100 - skill) / 100) x dt, x
    /// <c>robot medic speed mult</c> for robot kits. An expert uses a kit 20 times slower than a beginner.
    /// </summary>
    public static float KitDrain(GameConstants c, float skill, float dt, bool robotKit)
    {
        float t = Math.Clamp((100 - skill) / 100, 0, 1);
        return (c.MedkitDrain99 + (c.MedkitDrain1 - c.MedkitDrain99) * t) * dt * (robotKit ? c.RobotMedicSpeedMult : 1);
    }

    #endregion

    #region Rest

    /// <summary>
    /// Medical <c>+0xb0</c>, which state 72 <c>isFullyRested</c> reads (the aggregates function <c>FUN_140644e60</c>, <b>Verified</b> by its
    /// disassembly): from 100, each organic part (no robot race, no fitted limb) whose 100 / M x (flesh - stun) is below the running value stores its
    /// raw flesh - stun (the compare is on the percentage, the store is not: the store at <c>0x140644f9b</c> takes the unscaled register); the result
    /// x 0.01, set to 1 above 0.999. So a part at 190 of 200 stores 190, which reads 1. With a <paramref name="fullSlack"/> (Meitou's, for the
    /// injured-sleep job), a part within it of its maximum is left out as full.
    /// </summary>
    public float RestedLevel(RaceData race, float fullSlack = 0)
    {
        float level = 100;
        foreach (var p in _parts)
        {
            if (p.IsRobotic(race)) continue;

            float rest = p.Flesh - p.Stun;
            if (fullSlack > 0 && rest > p.MaxHp - fullSlack) continue;

            if (100f / p.MaxHp * rest < level) level = rest;
        }

        float scaled = (float)((double)level * 0.01);
        return scaled > 0.999f ? 1 : scaled;
    }

    /// <summary>
    /// The signature before <c>fullSlack</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public float RestedLevel(RaceData race) => RestedLevel(race, 0);

    #endregion

    #region Splints

    /// <summary>
    /// Effective HP (h - s + rig, absolute) under which a part can take a splint, and to which healing wears the splint down (<c>FUN_140649d50</c>,
    /// <c>FUN_14064f5c0</c>).
    /// </summary>
    public const float SplintLimit = 50;

    /// <summary>
    /// Whether a splint would help (<c>needsSplint</c>, <c>FUN_140646400</c>): some non-vital part has rig &lt; b, (h - s + rig) x 1.05 &lt; 50 and
    /// rig + 1 &lt; trunc(<paramref name="skill"/>). The menu asks with skill 50, a medic with min(medic, kit quality). Robot races never need one; a
    /// dead patient neither.
    /// </summary>
    public bool NeedsSplint(RaceData race, float skill)
    {
        if (Dead || race.IsRobot) return false;
        float cap = MathF.Truncate(skill);
        foreach (var p in _parts)
            if (!p.IsVital && p.Rig < p.Bandage && (p.Flesh - p.Stun + p.Rig) * 1.05f < SplintLimit && p.Rig + 1 < cap) return true;
        return false;
    }

    /// <summary>
    /// One update of splinting (<c>FUN_140649d50</c>): with t = min(skill, kit quality) x 0.01, the first non-vital part (in part order) with h - s +
    /// rig &lt; 50, rig &lt; s + b and rig &lt; cap = 1 - trunc(t x -100) (float rounding: quality 20 caps at 20, 50 at 51) gets rig += the first aid
    /// rate x dt, clamped to s + b and the cap. Returns the rig added (0: nothing left to splint). Every update reassesses the collapse
    /// (<see cref="_reassessed"/>).
    /// </summary>
    public float Splint(float dt, float skill, float kitQuality, in MedicalContext ctx)
    {
        if (Dead || ctx.Race.IsRobot) return 0;

        _reassessed = true;
        float t = MathF.Min(skill, kitQuality) * 0.01f;
        // t in float, x -100 in double, back to float, truncated: quality 20 gives 20 (0.2f is just under 0.2)
        float cap = 1 - (int)(float)(t * -100.0);
        foreach (var p in _parts)
        {
            if (p.IsVital || p.Flesh - p.Stun + p.Rig >= SplintLimit || p.Rig >= p.Stun + p.Bandage || p.Rig >= cap) continue;
            float before = p.Rig;
            p.Rig = MathF.Min(p.Rig + TreatmentRate(ctx.Constants, skill, kitQuality, false) * dt, MathF.Min(p.Stun + p.Bandage, cap));
            return p.Rig - before;
        }
        return 0;
    }

    #endregion

    #region The tick

    /// <summary>
    /// Game hours in one second of character time (the Verified 1200/11 s per game hour, <c>GameClock</c>).
    /// </summary>
    public const float GameHoursPerSecond = 11f / 1200;

    /// <summary>
    /// A treatment, a bite or the rack ran the collapse reassessment since the last <see cref="Tick"/> (first aid <c>FUN_140649a00</c>, splint
    /// <c>FUN_140649d50</c>, bite <c>FUN_140650370</c>, rack <c>FUN_14029af90</c> call <c>FUN_140649320</c>, <b>Verified</b>): a knockout may end
    /// off the periodic turn. Not saved.
    /// </summary>
    bool _reassessed;

    /// <summary>
    /// Steps the character by <paramref name="dt"/> seconds of character time (real seconds x game speed, <c>FUN_140652000</c> and what it calls;
    /// docs/game/character-stats.md "Time"): every part degenerates or heals itself, heals, is repaired and recovers from stun; wounds clot and blood
    /// runs out or recovers; hunger falls or is refilled from the stomach (by the game clock, in hours); the KO timer counts down; blood loss,
    /// starvation and destroyed vital parts kill. The part, blood and KO-timer rates run on dt + <see cref="MedicalContext.BudgetSeconds"/> (the
    /// medical time), hunger on dt. Events go to <paramref name="events"/> if given. A dead character is not stepped.
    /// </summary>
    public void Tick(float dt, in MedicalContext ctx, List<MedicalEvent>? events = null)
    {
        if (Dead || dt <= 0) return;
        if (EatenCountdown > 0) EatenCountdown--;
        bool reassessed = _reassessed;
        _reassessed = false;
        var c = ctx.Constants;
        float hours = dt * GameHoursPerSecond;
        float medicalTime = dt + MathF.Max(0, ctx.BudgetSeconds);
        LegKoPoint = KoPoint(c, ctx.Toughness);

        if (ctx.RepairRate <= 0 && _wounds.Count == 0 && !Unconscious && !BloodKo && !Coma && !reassessed && PartsPristineAbove(LegKoPoint))
        {
            _prostheticLegRemoved = false;
            TickBloodPristine(medicalTime * ctx.BodyTimeScale, ctx);
            TickHunger(hours, ctx);
            CheckBlood(ctx, events);
            if (Dead) return;

            if (Hunger < 0 && EatenCountdown <= 0)
            {
                Die(DeathCause.Starvation, events);
                return;
            }

            StarvationKo(hours, ctx, events);
            if (Unconscious) TickUnconscious(medicalTime, vitalDown: false, freshStump: false, reassessed: false, ctx, events);
            _legsWereDown = 0;
            _posture = Standing ? PostureState.Normal : PostureState.Other;
            return;
        }

        var rates = PartTickRates(ctx, medicalTime);
        for (int i = 0; i < Parts.Count && !Dead; i++) TickPart(i, rates, ctx, events);
        if (Dead) return;

        TickBlood(rates.Dtb, ctx);
        TickHunger(hours, ctx);
        bool freshStump = HasFreshStump;
        if (freshStump) BloodKo = true;
        CheckBlood(ctx, events);
        if (Dead) return;
        LegCollapse(events, suppressKo: ctx.NoProstheticLegKo && _prostheticLegRemoved, maxKoSeconds: ctx.MaxKoSeconds);   // after the blood rule, as after a blow: the posture's 3 s is the timer a leg going down leaves
        _prostheticLegRemoved = false;

        // Hunger below 0 kills, a strict test as the blood one (FUN_140652000 at 140652490, Verified disassembly). Not while being eaten: a vampiric
        // meal drains the hunger level to -0.5 before it kills (whether the original's own update lets it pass 0 is Unknown).
        if (Hunger < 0 && EatenCountdown <= 0)
        {
            Die(DeathCause.Starvation, events);
            return;
        }

        StarvationKo(hours, ctx, events);

        // A vital part under the KO point puts the character into a coma at once, without a KO timer.
        bool vitalDown = VitalPartsKeepDown(LegKoPoint);
        if (vitalDown && !Unconscious) ApplyKo(0, events);

        if (Unconscious) TickUnconscious(medicalTime, vitalDown, freshStump, reassessed, ctx, events);
        bool legsDown = LegsDown;
        if (legsDown && _legsWereDown == 0) CollapseOnset = true;
        _legsWereDown = legsDown ? 1 : 0;
        _posture = Standing ? PostureState.Normal : PostureState.Other;
    }

    /// <summary>
    /// The race's heal rate times the Healing rate setting (<see cref="BodyOptions.HealingRate"/>): the base of part healing, stun recovery and
    /// blood recovery.
    /// </summary>
    static float HealRate(in MedicalContext ctx) => ctx.Race.HealRate * ctx.Options.HealingRate;

    /// <summary>
    /// The part rates of one <see cref="Tick"/>.
    /// </summary>
    PartRates PartTickRates(in MedicalContext ctx, float medicalTime)
    {
        var c = ctx.Constants;
        float heal = HealRate(ctx);
        float chance = ctx.Options.ChanceOfDeath;

        // Part healing rates. In a bed (kinds 6 and 0x19) degeneration is 0 and the bed scales the organic or the robotic rate; state 2 doubles the
        // organic rate (HealMult); downed/carried player animals set both rates to 2x (0x14065258a..0x1406525ca, Verified).
        float degMult = ctx.Bed != BedKind.None ? 0 : DegenerationMult(c, ctx.Toughness);
        float organic = heal * (ctx.AnimalDownHeal ? 2 : (ctx.Bed == BedKind.Bed ? ctx.BedFactor : 1) * ctx.HealMult);
        float robotic = heal * (ctx.AnimalDownHeal ? 2 : ctx.Bed == BedKind.RepairBed ? ctx.BedFactor : 1);
        bool conscious = !Unconscious;
        float dtb = medicalTime * ctx.BodyTimeScale;
        return new PartRates(dtb, degMult, organic, robotic, conscious, chance);
    }

    /// <summary>
    /// One part's step of <see cref="Tick"/>: hit focus, self healing or degeneration, healing, repair, the rig and stun, then its checks.
    /// </summary>
    void TickPart(int i, in PartRates rates, in MedicalContext ctx, List<MedicalEvent>? events)
    {
        var c = ctx.Constants;
        float dtb = rates.Dtb;
        var p = Parts[i];
        float m = p.MaxHp;
        if (m <= 0.01f) m = 0.01f;
        bool isRobotic = p.IsRobotic(ctx.Race);

        // R: M / 100 x the organic or robotic rate; a stump's is twice the organic rate, without M / 100.
        float r = p.Limb == LimbState.Stump ? rates.Organic * 2 : m / 100 * (isRobotic ? rates.Robotic : rates.Organic);
        float recovery = dtb * 0.05f * c.HealRateMult * r;

        // The hit-focus multiplier (FUN_14064f5c0, Verified decompile): only while above 1, it falls 0.01 a second (no floor) while the flesh is not
        // negative, and is reset to 1 once it is. A part a blow left at 0 (flesh gone) stays out of the hit roll even after it heals.
        if (p.HitMult > 1) p.HitMult = p.Flesh < 0 ? 1 : p.HitMult - 0.01f * dtb;

        // Self healing (the race's): untreated damage becomes treated at 0.4 of the heal speed, in place of degenerating.
        if (p.SelfHealing && rates.Conscious && p.Flesh - p.Stun < m - p.Bandage) p.Bandage += recovery * 0.4f;

        // Degeneration of untreated damage; none for non-vital robotic parts.
        else if (p.Flesh < m && p.Flesh > -3 * m)
        {
            float dm = isRobotic && !p.IsVital ? 0 : rates.DegMult;
            p.Flesh -= dtb * 0.05f * c.BodypartDegenerationRate * rates.Chance * dm * UntreatedDamage(m, p.Flesh, p.Bandage) * 1.2f;
        }

        // A crushed limb does not heal. A repair bed supplies treatment only after this tick's healing.
        if (p.Bandage > 0 && p.Flesh < m && p.Limb != LimbState.Crushed)
        {
            // FUN_14064f5c0 compares the remaining gap in double precision after the transfer.
            float flesh = p.Flesh + ConsumeTreatment(p, recovery, isRobotic);
            p.Flesh = flesh > m - 0.01 ? m : flesh;
        }

        if (ctx.RepairRate > 0) RepairPart(p, dtb * 0.05f * c.RestingHealRateMult * ctx.RepairRate);

        // The extra buffer is held under 50 - (h - s); stun recovers.
        if (p.Rig > 0) p.Rig = MathF.Max(0, MathF.Min(p.Rig, 50 - (p.Flesh - p.Stun)));
        if (p.Stun > 0) p.Stun = MathF.Max(0, p.Stun - dtb * 0.05f * c.StunRecoveryRate * c.HealRateMult * r);

        CheckPart(i, ctx, events, inHitPath: false, LimbCause.Wound);
    }

    /// <summary>
    /// Takes the HP to heal from the treated pool, 250 times faster on robotic parts (character-stats.md "Part tick").
    /// </summary>
    static float ConsumeTreatment(HealthPart part, float recovery, bool robotic)
    {
        float healed = MathF.Min(part.Bandage, recovery * (robotic ? 250 : 1));
        part.Bandage -= healed;

        return healed;
    }

    /// <summary>
    /// A repair bed treats damage even after wear runs out. The cap uses the wear before it is floored at zero, so a full part can retain
    /// one step of treatment and flesh above the worn maximum can leave a negative balance (<c>FUN_14064f5c0</c>).
    /// </summary>
    static void RepairPart(HealthPart part, float amount)
    {
        float wear = part.Wear - amount;
        float limit = part.MaxHp + part.Wear - wear;
        float treated = part.Bandage + amount;

        part.Bandage = part.Flesh + treated > limit ? limit - part.Flesh : treated;
        part.Wear = MathF.Max(0, wear);
    }

    /// <summary>
    /// The starvation knock-out (<c>reassessCollapseMode</c> <c>FUN_140649320</c>, from the periodic medical update; Meitou tests every tick): while
    /// <see cref="HungerKo"/> holds the character is knocked out, and a KO timer under 1 s is set to <see cref="StarvationKoSeconds"/>. Below
    /// <see cref="StarvedBelow"/> that holds on every tick, so the character stays down until fed; above it, in pulses.
    /// </summary>
    void StarvationKo(float hours, in MedicalContext ctx, List<MedicalEvent>? events)
    {
        _starveLimiter = MathF.Max(-1, _starveLimiter - hours * 60);
        if (!HungerKo(ctx)) return;

        // Written straight to the timer, as the original does: a character already down (playing dead included) only has a spent timer reset.
        float ko = CapKoSeconds(KoTimer < 1 ? StarvationKoSeconds(ctx) : KoTimer, ctx.MaxKoSeconds);
        if (!Unconscious) ApplyKo(ko, events);
        else if (KoTimer < 1) KoTimer = ko;
    }

    /// <summary>
    /// <c>MedicalSystem::isHungerKO</c> (<c>FUN_140644320</c>): hunger under <see cref="StarvedBelow"/>, or under the starvation point
    /// (<see cref="StarvationKoThreshold"/>) once the limiter has run out, which re-arms it to a uniform 1 to 40 game minutes. Only the medical
    /// tick asks it here: the original's other callers (the status panel among them) re-arm the limiter as a side effect, which is not copied.
    /// </summary>
    bool HungerKo(in MedicalContext ctx)
    {
        if (Hunger < StarvedBelow) return true;
        if (_starveLimiter >= 0 || Hunger >= StarvationKoThreshold(ctx.Constants, ctx.Toughness, Fed > 0)) return false;

        _starveLimiter = 1 + 39 * NextRoll(ctx);
        return true;
    }

    /// <summary>
    /// The length of a starvation knock-out in seconds of medical time (<c>FUN_140649320</c>): lerp(60, 10, toughness / 100) x a uniform 0.25 to 2,
    /// at least 0; 15 to 120 s at toughness 0, 2.5 to 20 s at 100. Wounds and blood play no part.
    /// </summary>
    float StarvationKoSeconds(in MedicalContext ctx)
    {
        float t = ctx.Toughness * 0.01f;
        return MathF.Max(0, (60 - 50 * t) * (0.25f + 1.75f * NextRoll(ctx)));
    }

    /// <summary>
    /// An unconscious character's KO timer counts down; once out and allowed, the knockout ends on its periodic turn (or a treatment's
    /// reassessment), and on a later periodic turn it lies on playing dead or gets up (docs/game/ragdolls.md "Staying low").
    /// </summary>
    void TickUnconscious(
        float medicalTime, bool vitalDown, bool freshStump, bool reassessed, in MedicalContext ctx, List<MedicalEvent>? events)
    {
        if (ctx.MaxKoSeconds > 0 && KoTimer > ctx.MaxKoSeconds) KoTimer = ctx.MaxKoSeconds;
        KoTimer -= medicalTime;

        // Blood under 0 keeps an unconscious character out (reassessCollapseMode), under -25 with a fresh stump; the blood-KO flag otherwise only
        // lowers the conscious threshold to -25 (CheckBlood). Hunger under StarvedBelow keeps it out too (the same rebuild's isHungerKO).
        bool mayWake = Blood >= (freshStump ? -25 : 0) && Hunger >= StarvedBelow;
        if (KoTimer > 0 || vitalDown || !mayWake)
        {
            // Out again before it got up: the knocked-out byte is set again.
            KnockoutOver = false;
            return;
        }

        if (KnockoutOver) KoTimer = 0;
        else if (!EndKnockout(reassessed, ctx)) return;

        if (ctx.PeriodicTurn == false) return;

        GetUpOrLieOn(ctx, events);
    }

    /// <summary>
    /// The knockout ends (<see cref="KnockoutOver"/>) in the character's periodic turn, whose medical step clears the knocked-out byte, or in a
    /// treatment's, a bite's or the rack's reassessment (<c>FUN_140649320</c>, <b>Verified</b>). True when the character may get up in this same
    /// step: only for a caller that keeps no periodic round; with one the get-up waits for the next periodic turn, whose posture block runs before
    /// its medical step (<c>FUN_1405d00b0</c>, <b>Verified</b>).
    /// </summary>
    bool EndKnockout(bool reassessed, in MedicalContext ctx)
    {
        if (ctx.PeriodicTurn == false && !reassessed) return false;

        KnockoutOver = true;
        KoTimer = 0;
        return ctx.PeriodicTurn is null;
    }

    /// <summary>
    /// The get-up turn of a character whose knockout is over: not safe to get up, it lies on, playing dead (posture 3), until it is
    /// (docs/game/ragdolls.md "Playing dead"); not asked yet, it stays out until its look; else it gets up.
    /// </summary>
    void GetUpOrLieOn(in MedicalContext ctx, List<MedicalEvent>? events)
    {
        if (ctx.PlayDead || ctx.GetUpUnasked)
        {
            PlayingDead = ctx.PlayDead;
            return;
        }

        Unconscious = false;
        PlayingDead = false;
        KnockoutOver = false;
        events?.Add(new MedicalEvent(MedicalEventKind.WokeUp));
    }

    /// <summary>
    /// Counts down a knockout outside the active simulation, applying <paramref name="maxKoSeconds"/> first when positive. The next medical
    /// assessment decides whether the character can wake.
    /// </summary>
    internal void AdvanceKnockoutTimer(float seconds, float maxKoSeconds = 0) =>
        KoTimer = MathF.Max(0, CapKoSeconds(KoTimer, maxKoSeconds) - seconds);

    /// <summary>
    /// Catches up <paramref name="hours"/> game hours spent off screen in one step (Meitou; the original changes nothing off screen,
    /// docs/simulation.md "Off-screen tier"): the squad is taken to have tended itself, so every wound is treated, clotted and healing at the part's
    /// heal rate; stun is gone, blood recovers at the resting rate and a character whose vital parts, blood and hunger allow it wakes. The knockout
    /// timer counts down even while a coma or blood loss keeps the character down. Hunger, degeneration and death are not stepped. A dead character
    /// is left as it is.
    /// </summary>
    public void Recover(float hours, in MedicalContext ctx)
    {
        if (Dead || hours <= 0) return;
        var c = ctx.Constants;
        float seconds = hours / GameHoursPerSecond;
        AdvanceKnockoutTimer(seconds, ctx.MaxKoSeconds);

        foreach (var p in _parts)
        {
            float m = MathF.Max(p.MaxHp, 0.01f);
            p.Bandage = MathF.Max(p.Bandage, MathF.Max(m - p.Flesh, 0));
            float r = p.Limb == LimbState.Stump ? HealRate(ctx) * 2 : m / 100 * HealRate(ctx);
            float healed = ConsumeTreatment(p, seconds * 0.05f * c.HealRateMult * r, p.IsRobotic(ctx.Race));
            p.Flesh = MathF.Min(p.Flesh + healed, m);

            p.Stun = 0;
            p.Rig = 0;
            p.HitMult = 1;
        }
        _wounds.Clear();
        ExtraBloodLoss = 0;
        Bleeding = 0;
        float cap = Capacity(ctx);
        if (Blood < cap)
        {
            Blood = MathF.Min(cap, Blood + c.BloodRecoveryRate * seconds * HealRate(ctx) * c.RestingHealRateMult);
            if (Blood > 25) BloodKo = false;
        }
        if (Unconscious && !VitalPartsKeepDown(KoPoint(c, ctx.Toughness)) && Blood >= WakeBloodFloor && Hunger >= StarvedBelow)
        {
            Unconscious = false;
            PlayingDead = false;
            KnockoutOver = false;
            KoTimer = 0;
        }
    }

    /// <summary>
    /// Fast path of <see cref="TickBlood"/> when the character has no wounds and no stumps: skips wound and part loops while keeping blood cap and
    /// recovery bit-identical.
    /// </summary>
    void TickBloodPristine(float dt, in MedicalContext ctx)
    {
        ExtraBloodLoss = 0;
        Bleeding = 0;
        float cap = Capacity(ctx);
        Blood = MathF.Min(Blood, cap);
        if (Blood >= cap) return;

        Blood = MathF.Min(cap, Blood + ctx.Constants.BloodRecoveryRate * dt * HealRate(ctx) * (ctx.Resting ? ctx.Constants.RestingHealRateMult : 1));
    }

    /// <summary>
    /// One tick of blood: the wounds clot, the wounds and damaged stumps bleed, blood is held to capacity and, while nothing bleeds, recovers; the
    /// blood-loss trauma flag clears above 25.
    /// </summary>
    void TickBlood(float dt, in MedicalContext ctx)
    {
        var c = ctx.Constants;
        var race = ctx.Race;

        // Wounds clot: their strength falls by `bleeding clot rate` (already x0.1) per second and they close at 0.
        float decay = c.BleedingClotRate * dt;
        float woundSum = 0;
        int keep = 0;
        for (int i = 0; i < _wounds.Count; i++)
        {
            float w = _wounds[i] - decay;
            if (w <= 0) continue;
            _wounds[keep++] = w;
            woundSum += w;
        }
        _wounds.RemoveRange(keep, _wounds.Count - keep);

        // A damaged stump keeps bleeding: -(h + b) x 0.002 while h + b is negative.
        float stump = 0;
        foreach (var p in _parts)
            if (p.Limb == LimbState.Stump && p.Flesh + p.Bandage < 0) stump += -(p.Flesh + p.Bandage) * 0.002f;

        // Floored at 0 (a negative race `bleed rate` gains no blood); blood is then held to capacity every tick.
        ExtraBloodLoss = stump;
        Bleeding = MathF.Max(0, (c.ExtraBloodLossFromBodyparts * stump + woundSum) * ctx.Options.ChanceOfDeath * 1.2f * race.BleedRate);
        Blood -= Bleeding * dt;
        float cap = Capacity(ctx);
        Blood = MathF.Min(Blood, cap);
        if (Blood >= cap) return;
        if (Bleeding <= 0) Blood = MathF.Min(cap, Blood + c.BloodRecoveryRate * dt * HealRate(ctx) * (ctx.Resting ? c.RestingHealRateMult : 1));

        // The blood-loss trauma flag clears only here, on a tick that found blood below capacity, even while bleeding (medicalUpdate FUN_140652000).
        if (Blood > 25) BloodKo = false;
    }

    /// <summary>
    /// Hunger by the game clock: <paramref name="hours"/> game hours (<c>FUN_14064da70</c> reads the clock's elapsed time, not the character time).
    /// First the free food: below the <see cref="MedicalContext.HungerFloor"/> with an empty stomach, the stomach gets min(floor - hunger, 0.04).
    /// Then with an empty stomach hunger falls by hours / T x race <c>hunger rate</c> x the situation factor (after the code mods' need rate
    /// filters, <see cref="INeedRateFilter"/>); with food it rises by what the stomach
    /// gives, at most hours / T x <c>fed recovery rate mult</c> x race rate x the slot-0x390 factor.
    /// </summary>
    void TickHunger(float hours, in MedicalContext ctx)
    {
        if (ctx.HungerStopped) return;

        var c = ctx.Constants;
        if (ctx.HungerFloor > Hunger && Fed <= 0) Fed = Math.Clamp(ctx.HungerFloor - Hunger, 0, 0.04f);
        if (Hunger > MaxHunger) Hunger = MaxHunger;
        float t = c.StarvationTime * ctx.Options.HungerTime;
        if (t <= 0) return;
        if (Fed <= 0)
        {
            float situation = HungerSituationFactor(c, ctx.Resting || Unconscious, ctx.Still, ctx.Idle, ctx.EncumbranceFactor, ctx.UseHungerRate);
            float drain = hours / t * NeedRateFilters.Hunger(ctx, ctx.Race.HungerRate * situation);

            if (ctx.HoldHungerFloor && ctx.HungerFloor > MedicalContext.NoHungerFloor && Hunger >= ctx.HungerFloor && drain > 0)
            {
                if (Hunger > ctx.HungerFloor)
                {
                    ApplyHungerDrain(drain);
                    if (Hunger < ctx.HungerFloor) Hunger = ctx.HungerFloor;
                }
            }
            else
            {
                ApplyHungerDrain(drain);
            }
        }
        else
        {
            float moved = MathF.Min(Fed, hours / t * c.FedRecoveryRateMult * ctx.Race.HungerRate * ScaleK);
            Fed -= moved;
            Hunger += moved;
        }
    }

    /// <summary>
    /// Subtracts one tick's hunger <paramref name="drain"/> without stalling when <paramref name="drain"/> is smaller than half a float32 ULP at the
    /// current <see cref="Hunger"/> (e.g. <see cref="BodyOptions.HungerTime"/> at 8 with a resting Hive character): sub-ULP steps accumulate in
    /// <see cref="_hungerDrain"/> and carry the rounding residual forward once a step crosses a ULP, while normal steps stay identical to a plain
    /// float32 subtraction.
    /// </summary>
    void ApplyHungerDrain(float drain)
    {
        if (drain <= 0)
        {
            if (drain < 0) Hunger -= drain;
            return;
        }

        float total = _hungerDrain + drain;
        float next = _hunger - total;
        if (next == _hunger)
        {
            _hungerDrain = total;
            return;
        }

        if (_hungerDrain != 0) _hungerDrain = total - (_hunger - next);
        _hunger = next;
    }

    /// <summary>
    /// The rates every part of one <see cref="Tick"/> steps with.
    /// </summary>
    /// <param name="Dtb">The medical time times the body time scale.</param>
    /// <param name="DegMult">The degeneration multiplier, 0 in a bed.</param>
    /// <param name="Organic">The organic heal rate.</param>
    /// <param name="Robotic">The robotic heal rate.</param>
    /// <param name="Conscious">Whether the character was conscious when the tick began.</param>
    /// <param name="Chance">The chance of death option.</param>
    readonly record struct PartRates(float Dtb, float DegMult, float Organic, float Robotic, bool Conscious, float Chance);

    #endregion
}