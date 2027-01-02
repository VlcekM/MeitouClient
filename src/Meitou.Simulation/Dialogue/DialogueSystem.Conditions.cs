using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Data.Gameplay.Economy;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The dialogue system's line conditions (DC), each tested on the speaker and the subject.
/// </summary>
public sealed partial class DialogueSystem
{
    /// <summary>
    /// One condition (<c>FUN_140676950</c>, docs/game/dialogue.md "Conditions"): <c>who</c> 0 tests the speaker, any other value the target. Yes/no
    /// conditions pass when the computed answer equals value &gt; 0; counts compare by <c>compare by</c> (Num3: 1 &lt;, 2 &gt;, else ==; Num2: 1
    /// &lt;, else &gt;=). DC 23 and 26 are folded into the line's tag masks at load; a code the game does not know passes, whatever its value.
    /// </summary>
    bool Condition(World world, Conversation c, DialogueCondition dc, CharacterId me, CharacterCold mc, CharacterId other)
    {
        var passedTarget = other;
        var subjectId = dc.Who == 0 ? me : other;
        var s = Cold(world, subjectId);
        if (dc.Condition == 76) return Bool(dc, s is not null);
        if (dc.Condition == 13) return Num3(dc, _counters.GetValueOrDefault((me, c.Event)).Count);

        // A missing target (who != 0) becomes the player's nearest selected character, else the active squad's first, for this and the later
        // conditions and as the conversation's target.
        if (s is null && dc.Who != 0 && SubjectFallback(world, c, me) is { } found)
        {
            if (!c.DryRun) c.Player = found;
            other = subjectId = found;
            s = Cold(world, found);
        }

        if (subjectId == me && AsksAboutAnother(dc.Condition))
        {
            subjectId = AnotherThanSpeaker(world, c, me, passedTarget);
            s = Cold(world, subjectId);
        }

        if (dc.Condition >= SimulationExtensions.FirstModCode) return ModCondition(world, me, s is null ? CharacterId.None : subjectId, dc);

        // the research manager's tech level (*(*(game + 0x38) + 8), FUN_140676950), whatever the subject: that of the conversation's player's faction
        if (dc.Condition == 12) return Num3(dc, world.Players.ResearchOf(Cold(world, c.Player)).TechLevel);
        if (s is null) return FactionLevelCondition(world, c, dc, mc);
        // the speaker's faction's rank, whatever `who` says, of the conversation's human faction
        if (dc.Condition == 10) return Num3(dc, _data.Relations.RankOf(PlayerSide(world, c).Index, mc.Faction));
        int meF = mc.Faction, sF = s.Faction;
        return dc.Condition switch
        {
            6 or 15 or 34 or 51 => true,
            1 or 2 or 3 or 24 or 25 or 36 => RelationCondition(world, c, dc, s, meF, sF),
            21 or 22 or 32 or 39 or 48 or 56 or 67 => FightCondition(world, dc, me, subjectId, s),
            4 or 5 or 7 or 8 or 14 or 33 or 40 or 46 or 47 or 63 or 66 => LawCondition(world, dc, me, other, subjectId, s, meF),
            69 => Num2(dc, HasIllegalItem(world, c, me, mc, subjectId) ? 1 : 0),
            9 or 19 or 35 or 37 or 38 or 43 or 72 => SquadCondition(world, dc, subjectId, s),
            18 or 20 or 50 or 52 or 53 or 54 or 55 or 78 => SpeakerSquadCondition(world, dc, me, mc, subjectId, s),
            27 or 28 or 29 or 30 or 41 or 42 or 44 or 45 or 71 or 79 => BodyCondition(dc, s),
            11 or 16 or 17 or 31 or 49 or 57 or 58 or 60 or 68 or 70 or 73 or 74 or 75 => PlaceCondition(world, c, dc, me, mc, other, subjectId, sF),
            59 or 61 or 62 or 64 or 65 => KindCondition(dc, mc, s, meF),
            77 => Bool(dc, IsRecruitable(world, PlayerSide(world, c), s)),
            _ => true,
        };
    }

    /// <summary>
    /// The conditions that never ask about the speaker itself (<c>FUN_140676950</c> runs <c>FUN_1406717c0</c> for them, <b>Verified</b>): near, last
    /// seen, met before, mission target, love, hate, screw over, help, slave of my faction, same race.
    /// </summary>
    static bool AsksAboutAnother(int condition) => condition is 16 or 18 or 20 or 50 or 52 or 53 or 54 or 55 or 61 or 65;

    /// <summary>
    /// The subject such a condition takes in place of the speaker (<c>FUN_1406717c0</c>): the target the line check was given (none: no subject),
    /// else, when that is the speaker too, the conversation's target, else the speaker's starter (<see cref="ConversationStarters"/>).
    /// </summary>
    CharacterId AnotherThanSpeaker(World world, Conversation c, CharacterId me, CharacterId passedTarget)
    {
        if (passedTarget != me) return passedTarget;

        // The target handle (+0x158) is the speaker's own state's: only the conversation's NPC has it here.
        if (c.Npc == me && c.Player != me && Cold(world, c.Player) is not null) return c.Player;
        if (_starters.Of(me) is { } starter && Cold(world, starter) is not null) return starter;
        return me;
    }

    /// <summary>
    /// A yes/no condition: passes when the computed answer equals value &gt; 0.
    /// </summary>
    static bool Bool(DialogueCondition dc, bool computed) => computed == (dc.Value > 0);

    /// <summary>
    /// A count compared by <c>compare by</c>: 1 &lt;, 2 &gt;, else ==.
    /// </summary>
    static bool Num3(DialogueCondition dc, double v) => dc.CompareBy switch { 1 => v < dc.Value, 2 => v > dc.Value, _ => v == dc.Value };

    /// <summary>
    /// A count compared by <c>compare by</c>: 1 &lt;, else &gt;=.
    /// </summary>
    static bool Num2(DialogueCondition dc, double v) => dc.CompareBy == 1 ? v < dc.Value : v >= dc.Value;

    /// <summary>
    /// A condition with no player character at all: the faction-level test (<c>FUN_140671530</c>) against the player's faction; everything else
    /// passes; DC 11 is the speaker's own squad's.
    /// </summary>
    bool FactionLevelCondition(World world, Conversation c, DialogueCondition dc, CharacterCold mc)
    {
        var relations = _data.Relations;
        var side = PlayerSide(world, c);
        int player = side.Index;
        return dc.Condition switch
        {
            1 => Num2(dc, player == mc.Faction ? 100
                : relations.Knows(mc.Faction) && relations.Knows(player) ? (int)relations.Get(mc.Faction, player) : 0),
            2 => Num2(dc, side.Money),
            3 => Num2(dc, (int)relations.GlobalTrust(player)),
            11 => Bool(dc, HouseLocked(world, mc)),
            _ => true,
        };
    }

    /// <summary>
    /// The faction conditions on S: relation, the player's money, global trust, allied, hostile, of the player's faction.
    /// </summary>
    bool RelationCondition(World world, Conversation c, DialogueCondition dc, CharacterCold s, int meF, int sF)
    {
        var relations = _data.Relations;
        switch (dc.Condition)
        {
            case 1: return Num2(dc, sF == meF ? 100 : relations.Knows(meF) && relations.Knows(sF) ? (int)relations.Get(meF, sF) : 0);
            case 2: return Num2(dc, PlayerSide(world, c).Money);
            case 3: return Num2(dc, (int)relations.GlobalTrust(sF));   // S's faction's global trust (FactionRelations +0x18, FUN_140671530)
            case 24: return Bool(dc, relations.Knows(meF) && relations.Knows(sF) && relations.IsAlly(meF, sF));
            case 25: return Bool(dc, CharacterFacts.FactionEnemy(relations, meF, sF));
            case 36: return Bool(dc, s.IsPlayer || world.Players.Of(sF) is not null);
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// The fighting conditions: strength ratings, running, outnumbered, unarmed, in combat, sneaking unseen.
    /// </summary>
    static bool FightCondition(World world, DialogueCondition dc, CharacterId me, CharacterId subjectId, CharacterCold s)
    {
        bool b = dc.Value > 0;
        switch (dc.Condition)
        {
            // WEAKER_THAN_ME / STRONGER_THAN_ME: the combat ratings, strictly more than 1.5 times (FUN_140676950).
            case 21 or 22 when world.Characters.TryResolveNext(me, out int ms) && world.Characters.TryResolveNext(subjectId, out int ss):
                {
                    float mine = Combat.CombatSystem.Rating(world, ms), theirs = Combat.CombatSystem.Rating(world, ss);
                    return Bool(dc, dc.Condition == 21 ? mine > theirs * 1.5f : theirs > mine * 1.5f);
                }
            case 32: return subjectId == me ? b : Bool(dc, Speed(world, subjectId)
                > (world.Characters.TryResolveNext(subjectId, out int rs) ? world.Characters.Next[rs].WalkSpeed * 1.2f : float.MaxValue));
            case 39:
                {
                    // IS_OUTNUMBERED: S's sensed enemies above 1.3 x its sensed conscious allies, strict (SensoryData +0x94 numEnemies, +0x4c
                    // numConsciousAllies; the same counts as playing dead).
                    if (world.SystemOf<Combat.CombatSystem>() is not { } combat || !world.Characters.TryResolveNext(subjectId, out int ss)) return !b;
                    var (enemies, _, allies) = BodySystem.Senses(world, combat, ss, s);
                    return Bool(dc, enemies > allies * 1.3f);
                }
            case 48: return Bool(dc, s.Fighter is { IsAnimal: false, Weapon: null });
            case 56: return Bool(dc, s.InCombat);
            case 67: return Bool(dc, (s.Orders & CharacterOrders.Sneak) != 0 && !s.InCombat);
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// The law conditions: carrying a wanted body or a person, caged and by whom, imprisoned, cops around, bounties, a locked cage, bail affordable.
    /// </summary>
    bool LawCondition(World world, DialogueCondition dc, CharacterId me, CharacterId other, CharacterId subjectId, CharacterCold s, int meF)
    {
        bool b = dc.Value > 0;
        switch (dc.Condition)
        {
            case 7 or 8:
                {
                    // Caged by the speaker's faction (7) or another (8); when S is the speaker, by the target's faction instead (FUN_140676950).
                    if (Cold(world, other) is not { } tcold || !s.IsImprisoned || s.InWhat is not { } cell
                        || world.Fixtures.Find(cell) is not { } cell2)
                    {
                        return !b;
                    }
                    int by = subjectId == me ? tcold.Faction : meF;
                    return Bool(dc, dc.Condition == 7 ? cell2.Owner == by : cell2.Owner != by);
                }
            case 4 or 5:
                return Bool(dc,
                    Cold(world, s.Carrying) is { } body && (body.Medical?.Dead ?? false) == (dc.Condition == 5)
                    && TurnsIn(world, s.Carrying, body, meF));
            case 14: return Bool(dc, s.IsImprisoned);
            case 33: return Bool(dc, CopsAround(world, me));
            // Perceived (FUN_140853fd0, never the null key's entry) and actual (FUN_140854080) bounty.
            case 40: return Num2(dc, s.RecentlyWanted > 0 || s.Recognition >= 1 ? PerceivedBounty(world, subjectId, meF) : 0);
            // Carrying nobody it is the value's negation (value 0 true); carrying someone only value 1 can pass (FUN_140676950 case 0x2e).
            case 46:
                return Cold(world, s.Carrying) is not { } carried ? !b
                : b && CanOfferBody(world, me, s.Carrying, carried);
            case 47: return Num2(dc, Bounty(world, subjectId, meF));
            case 63: return Bool(dc, s.IsImprisoned && s.InWhat is { } cage && world.Fixtures.Find(cage)?.Lock is { EffectivelyLocked: true });
            case 66: return Bool(dc, s.IsPlayer && world.Players.OfOrFirst(s).Money >= Bounty(world, subjectId, meF));
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// DC 4 / 5's carried body (<c>FUN_140676950</c>, <b>Verified</b>, disassembly): it has a bounty with the speaker's faction
    /// <paramref name="meF"/>, claimed or not, or it is a diplomat (<c>NPC class</c> 5) of a faction the speaker's own is hostile to
    /// (<see cref="CharacterFacts.FactionEnemy"/>).
    /// </summary>
    bool TurnsIn(World world, CharacterId carried, CharacterCold body, int meF)
    {
        if (Bounty(world, carried, meF) > 0) return true;

        return body.NpcClass == FundamentalType.Diplomat && CharacterFacts.FactionEnemy(_data.Relations, meF, body.Faction);
    }

    /// <summary>
    /// The bounty <paramref name="faction"/> has on <paramref name="subject"/> (<see cref="Crime.CrimeSystem.BountyWith"/>); 0 for one that does
    /// not resolve.
    /// </summary>
    static int Bounty(World world, CharacterId subject, int faction) =>
        world.Characters.TryResolveNext(subject, out int s) ? Crime.CrimeSystem.BountyWith(world, s, faction) : 0;

    /// <summary>
    /// The amount of the bounty <paramref name="faction"/> perceives on <paramref name="subject"/>
    /// (<see cref="Crime.CrimeSystem.PerceivedBountyWith"/>); 0 for one that does not resolve.
    /// </summary>
    static int PerceivedBounty(World world, CharacterId subject, int faction) =>
        world.Characters.TryResolveNext(subject, out int s) ? Crime.CrimeSystem.PerceivedBountyWith(world, s, faction) : 0;

    /// <summary>
    /// DC 46's carried body: a living eligible class that the buyer does not regard as friendly (slot 126, vfunc <c>0x3f0</c> with 1,
    /// <c>FUN_1405a0f10</c>, docs/game/dialogue.md "Conditions"), including temporary squad-memory tags and disguises. Meitou also refuses a body
    /// already awaiting this buyer's handover.
    /// </summary>
    bool CanOfferBody(World world, CharacterId buyer, CharacterId id, CharacterCold body)
    {
        bool eligible = body is { Medical.Dead: false,
            NpcClass: FundamentalType.Adventurer or FundamentalType.Bandit or FundamentalType.Slave or FundamentalType.Civilian };
        if (!eligible) return false;
        if (!world.Characters.TryResolveNext(buyer, out int slot) || world.Characters.Cold(slot) is not { } cold) return false;

        return !RegardsFriendly(world, buyer, cold, id, body, disguise: true) && !HandedTo(world, buyer, id);
    }

    /// <summary>
    /// Engine choice (#1784; the original has no such test): the body was handed to <paramref name="me"/> already, which holds the order to lift
    /// or cage it (DA 10 / 30 / 40, <see cref="Crime.ArrestSystem.TakeOver"/>), so DC 46 does not offer the same body to it again before its lift
    /// snatches it.
    /// </summary>
    static bool HandedTo(World world, CharacterId me, CharacterId body)
    {
        if (Cold(world, me) is not { } mc) return false;

        foreach (var order in mc.OrderQueue)
        {
            bool takes = order.Row is TaskType.LiftPersonSnatchingAllowed or TaskType.FindCageAndPutIn;
            if (takes && order.Target == body) return true;
        }

        return false;
    }

    /// <summary>
    /// The conditions on S's squad: a trader squad, S its leader, head counts, backpacks, all animals, all down, mixed sexes.
    /// </summary>
    bool SquadCondition(World world, DialogueCondition dc, CharacterId subjectId, CharacterCold s)
    {
        switch (dc.Condition)
        {
            // the template's flag, not its stock; a vendor the server's vendor respawn replaced is none (Meitou)
            case 9: return Bool(dc,
                !s.FormerVendor && s.SquadId >= 0 && world.Squads.Find(s.SquadId) is { } sq
                && _data.Db.Find(sq.TemplateId)?.GetBool("is trader") == true);
            case 19: return Bool(dc, s.SquadId < 0 || world.Squads.Find(s.SquadId)?.Leader == subjectId);
            case 35: return Num3(dc, SquadOf(world, subjectId).Count(m => world.Characters.IsAlive(m)));
            case 37: return Num3(dc, SquadOf(world, subjectId).Count(m => Cold(world, m)?.Inventory?.Backpack is not null));
            case 38: return Bool(dc, SquadOf(world, subjectId).All(m => Cold(world, m)?.Fighter?.IsAnimal == true));
            case 43: return Bool(dc, SquadOf(world, subjectId).All(m => Cold(world, m)?.Medical?.Incapacitated != false));
            case 72:
                {
                    var looks = SquadOf(world, subjectId).Select(m => Cold(world, m)?.Appearance?.Female).Where(f => f is not null).ToArray();
                    return Bool(dc, looks.Length == 0 || (looks.Contains(true) && looks.Contains(false)));
                }
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// The conditions on the speaker's squad and S: its memory of S, S its mission target, the personality tests, a contract.
    /// </summary>
    bool SpeakerSquadCondition(World world, DialogueCondition dc, CharacterId me, CharacterCold mc, CharacterId subjectId, CharacterCold s)
    {
        switch (dc.Condition)
        {
            case 18: return Num2(dc, (int)Memory.HoursSince(world, mc.SquadId, subjectId));
            case 20: return Bool(dc, Memory.Find(world, mc.SquadId, subjectId) is not null);
            case 50: return Bool(dc, world.Squads.Find(mc.SquadId)?.Ai is { } board && board.MissionTarget == subjectId);
            case 52: return Bool(dc, Loves(world, mc, subjectId));
            case 53: return Bool(dc, Hates(world, mc, subjectId));
            case 54: return Bool(dc, ScrewOver(world, me, mc, subjectId, s));
            case 55: return Bool(dc, Helps(world, me, mc, subjectId, s));
            case 78: return Bool(dc, world.Squads.Find(mc.SquadId)?.Ai?.Contract is not null);
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// The conditions on S's body: wounded legs, arms or head, a vital part near gone, unconscious, dead, female, fed, robotic.
    /// </summary>
    static bool BodyCondition(DialogueCondition dc, CharacterCold s)
    {
        switch (dc.Condition)
        {
            case 27: return Bool(dc, Parts(s, BodyPartType.Leg).Any(p => p.Flesh < 0));
            case 28: return Bool(dc, Parts(s, BodyPartType.Arm).Any(p => p.Flesh < 0));
            case 29: return Bool(dc, Parts(s, BodyPartType.Head).Any(p => Fraction(p) < 0.2f));
            case 30 or 42: return Bool(dc, s.Medical is { Unconscious: false } m && m.Parts.Any(p => p.Template.Vital && Fraction(p) < 0.1f));
            case 41: return Bool(dc, s.Medical is { Unconscious: true, Dead: false });
            case 44: return Bool(dc, s.Medical?.Dead == true);
            case 45: return Bool(dc, s.Appearance?.Female == true);
            case 71: return Bool(dc, s.Medical is { } fed && fed.Hunger < 1.7f);
            case 79: return Bool(dc, HasRobotLimbs(s));
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// Whether <paramref name="s"/> is a robot race or has at least one replaced robot limb (DC 79 <c>HAS_ROBOT_LIMBS</c>).
    /// </summary>
    internal static bool HasRobotLimbs(CharacterCold? s) =>
        s?.Race?.IsRobot == true || (s?.Medical?.Parts.Any(p => p.Limb == LimbState.Replaced) ?? false);

    /// <summary>
    /// The place conditions: the speaker's house locked, near, in its building, in a foreign town, a town with gates, within walls, a town locked
    /// up, near a town of S's faction, indoors, on the speaker's faction's training dummy, the player's town levels, in a player town (of any
    /// human faction).
    /// </summary>
    bool PlaceCondition(
        World world, Conversation c, DialogueCondition dc, CharacterId me, CharacterCold mc, CharacterId other, CharacterId subjectId, int sF)
    {
        switch (dc.Condition)
        {
            case 11: return Bool(dc, HouseLocked(world, mc));   // the speaker's squad, whatever `who` says
            case 16: return Bool(dc, InTalkingRange(world, subjectId, me));
            case 17: return Bool(dc, InMyBuilding(world, me, mc, subjectId));
            case 31: return Bool(dc, InNonPlayerTown(world, mc, subjectId));
            // TOWN_HAS_FORTIFICATIONS_WALLS: S's current town has a gate building (Town slot 97 FUN_140929910 finds one); S in no town reads false.
            case 49: return Bool(dc, HasGates(world, StatusTownOf(world, subjectId)));
            // WITHIN_TOWN_WALLS: S's gate code above 0 (Character slot 35, docs/game/pathfinding.md "Gate codes"); no gate pass yet reads as the open
            // world.
            case 57: return Bool(dc, Position(world, subjectId) is { } walled && world.SystemOf<Locks.LockSystem>()?.Regions?.CodeAt(walled) > 0);
            // TOWN_WALLS_LOCKED_UP: S's current town has gates and none of their doors is open (FUN_140929820 behind Town vfunc 0x300); S in no town
            // reads false.
            case 58: return Bool(dc, WallsLockedUp(world, StatusTownOf(world, subjectId)));
            case 60: return Bool(dc, Position(world, me) is { } here && NearestTownOf(sF, here) is { } d && d <= 23040);
            case 68: return Bool(dc, world.Characters.TryResolveNext(subjectId, out int indoors) && world.Sight.BuildingOf(indoors) is not null);
            // USING_MY_TRAINING_EQUIPMENT: S's Character +0x158 (the faction of the dummy it trains on, the same state event 59 reads) is Me's faction.
            case 70: return Bool(dc,
                world.Characters.TryResolveNext(subjectId, out int trainee) && TrainingDummyOwner(world, trainee) is >= 0 and var owner
                && owner == mc.Faction);
            case 73:
                // The speaker's current town when it is of the player's faction: that town's level (Town +0x388); false otherwise, whatever the
                // value. Engine reading of "current town": the placed town whose radius holds the speaker, else the player outpost whose centre is
                // within the player-town extent of the speaker.
                return Position(world, me) is { } standing && OwnTownLevel(world, PlayerSide(world, c), standing) is { } level && Num3(dc, level);
            case 74: return Num3(dc, PlayersBestTownLevel(world, PlayerSide(world, c)));
            case 75: return Bool(dc, InPlayerTown(world, subjectId));
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// The conditions on what S is: a slave (owned by the speaker's faction), shackled, of the speaker's race group.
    /// </summary>
    bool KindCondition(DialogueCondition dc, CharacterCold mc, CharacterCold s, int meF)
    {
        switch (dc.Condition)
        {
            case 59: return Bool(dc, s.SlaveState is 1 or 2);
            case 61: return Bool(dc, s.SlaveState is 1 or 2 && s.SlaveOwner >= 0 && s.SlaveOwner == meF);
            case 62: return Bool(dc, s.SlaveState > 1);
            case 64: return Bool(dc, Locks.LockSystem.WornShackles(s) is not null);
            // Same RACE_GROUP (two races in no group also count as the same).
            case 65: return Bool(dc,
                s.Race is not null && mc.Race is not null
                && _dialogue.RaceGroupOf(s.Race.StringId)?.Group == _dialogue.RaceGroupOf(mc.Race.StringId)?.Group);
            default: return Bool(dc, false);
        }
    }

    /// <summary>
    /// The combat level at which DC 77 calls a character not recruitable (<c>DAT_1416ad4b0</c>, 25.0).
    /// </summary>
    const float RecruitableLevelLimit = 25;

    /// <summary>
    /// DC 77 IS_RECRUITABLE (<c>FUN_140676950</c> case 0x4d, <b>Verified</b> decompile): no while the player's faction (the conversation's,
    /// <paramref name="recruiter"/>) holds CONSTANTS <c>max faction size</c> characters, for a subject of combat level 25 or more
    /// (<see cref="CombatLevel"/>) or of the law, military, trader or diplomat classes; yes otherwise.
    /// </summary>
    bool IsRecruitable(World world, PlayerFaction recruiter, CharacterCold s)
    {
        if (s.NpcClass is FundamentalType.LawEnforcement or FundamentalType.Military or FundamentalType.Trader or FundamentalType.Diplomat) return false;
        if (s.Stats is { } stats && CombatLevel(stats) >= RecruitableLevelLimit) return false;

        // Last: it counts the faction's characters.
        return !FactionIsFull(world, recruiter);
    }

    /// <summary>
    /// A character's combat level (<c>FUN_140885050</c>, <b>Verified</b> decompile): the mean of the better of martial arts and melee attack, of
    /// dodge and melee defence, and of dexterity and strength, as stored.
    /// </summary>
    static float CombatLevel(CharacterStats stats)
    {
        float attack = Math.Max(stats.Stored(StatsEnumerated.MartialArts), stats.Stored(StatsEnumerated.MeleeAttack));
        float defence = Math.Max(stats.Stored(StatsEnumerated.Dodge), stats.Stored(StatsEnumerated.MeleeDefence));
        float body = Math.Max(stats.Stored(StatsEnumerated.Dexterity), stats.Stored(StatsEnumerated.Strength));

        return (attack + defence + body) / 3;
    }

    /// <summary>
    /// DC 11 BUILDING_IS_CLOSED_AND_SECURED (<c>FUN_140676950</c> case 0xb): the speaker's squad's "house locked" flag (<c>homelok</c>,
    /// <c>FUN_140791ba0</c> +0xe8), which Meitou keeps per home building (<see cref="Locks.LockSystem.IsHouseLocked"/>); false for a squad with
    /// no home of its own (<see cref="Crime.CrimeSystem.HomeOf"/>).
    /// </summary>
    static bool HouseLocked(World world, CharacterCold mc) =>
        mc.SquadId >= 0 && world.Squads.Find(mc.SquadId) is { } squad && Crime.CrimeSystem.HomeKey(squad) is { } home
        && world.SystemOf<Locks.LockSystem>()?.IsHouseLocked(world, home) == true;

    /// <summary>
    /// The subject a condition about a missing target takes (<c>FUN_140676950</c>): the character the player has selected that is nearest to
    /// <paramref name="me"/> (<c>FUN_1407f4ba0</c>: squared distance, no cap, the first of equals), else the first member of the player's active
    /// squad (<c>FUN_1407f5710</c>, <see cref="ActiveSquad(World, PlayerSeat)"/>); none when the player has neither. With several players, the
    /// player is any that is there (<see cref="ClanMembership.IsPlayed"/>) of the conversation's faction (its player-side character's, else
    /// <see cref="Conversation.Side"/>, else every faction's), the nearest character of theirs deciding: a dedicated server's seat 0 is nobody's, and
    /// a raid on a clan's town asked about that seat's squad (#3519).
    /// </summary>
    CharacterId? SubjectFallback(World world, Conversation c, CharacterId me)
    {
        if (Position(world, me) is not { } at) return null;

        var table = world.Characters;
        var side = ConversationFaction(world, c);
        CharacterId? best = null;
        float bestD = float.MaxValue;
        bool any = false;
        foreach (var seat in world.Players.Seats)
        {
            if (!Asked(seat)) continue;

            any = true;
            foreach (var id in seat.Selection) Consider(id);
        }

        if (best is not null) return best;
        if (!any)
        {
            ConsiderSquad(world.Players.SeatOrFirst(PlayerSide(world, c)));
            return best;
        }

        foreach (var seat in world.Players.Seats)
        {
            if (Asked(seat)) ConsiderSquad(seat);
        }

        return best;

        bool Asked(PlayerSeat seat) => ClanMembership.IsPlayed(world, seat) && (side is null || seat.Faction == side);

        bool Consider(CharacterId id)
        {
            if (!table.TryResolveNext(id, out int s) || !table.Next[s].Alive) return false;

            float d = Vector3.DistanceSquared(table.Next[s].Position, at);
            if (d < bestD) (best, bestD) = (id, d);
            return true;
        }

        void ConsiderSquad(PlayerSeat seat)
        {
            foreach (var id in ActiveSquad(world, seat)?.Members ?? [])
            {
                if (Consider(id)) return;
            }
        }
    }

    /// <summary>
    /// DC_HAS_ILLEGAL_ITEM (<c>FUN_140676950</c>, docs/game/dialogue.md "Conditions"): a member of S's squad that Me perceives (<see cref="Known"/>)
    /// carries an item on the <c>illegal goods</c> of the culture of Me's town's faction, else of Me's faction. Each carrier found posts the
    /// smuggling message (not on the Talk menu's dry run, and once per carrier and item per game hour: engine choice). The search is the grid and the
    /// worn backpack, and with <see cref="World.BagSearchFix"/> also bags carried in the grid (<see cref="Items.Inventory.Searched"/>).
    /// </summary>
    bool HasIllegalItem(World world, Conversation c, CharacterId me, CharacterCold mc, CharacterId subject)
    {
        int faction =
            Position(world, me) is { } at && _data.FactionOfSite(TownAt(at)) is >= 0 and var owner ? owner : mc.Faction;
        if (_illegalGoods.BannedBy(faction) is not { } culture) return false;
        bool found = false;
        foreach (var m in Known(world, me, subject))
        {
            if (Cold(world, m) is not { Inventory: { } inventory } carrier
                || inventory.Searched(world.BagSearchFix).FirstOrDefault(i => culture.Illegal.Contains(i.Record)) is not { } item)
            {
                continue;
            }
            found = true;
            _illegalGoods.Report(world, m, carrier, item.Record, c.DryRun);
        }

        return found;
    }

    /// <summary>
    /// DC 16 TARGET_IN_TALKING_RANGE (<c>FUN_140676950</c> case 0x10, <b>Verified</b>): both on the same floor (<c>getFloor</c>, vfunc <c>+0x60</c>)
    /// and nearer than <see cref="TalkingRange"/>.
    /// </summary>
    static bool InTalkingRange(World world, CharacterId whom, CharacterId me)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(whom, out int w) || !table.TryResolveNext(me, out int m)) return false;
        if (world.Sight.FloorOf(w, table.Previous[w].Position) != world.Sight.FloorOf(m, table.Previous[m].Position)) return false;

        return Vector3.DistanceSquared(table.Next[w].Position, table.Next[m].Position) < TalkingRange * TalkingRange;
    }

    /// <summary>
    /// DC 31 IN_A_NON_PLAYER_TOWN (<c>FUN_140676950</c> case 0x1f): S's status town (<see cref="Ai.AiSystem.StatusTownAt"/>, kept out to 1.5 x
    /// its radius once entered, as S's next status update would write it) is set and not of the player's faction, and is no nest or nest marker;
    /// ruins count only when they are the speaker's squad's home town.
    /// </summary>
    bool InNonPlayerTown(World world, CharacterCold mc, CharacterId subject)
    {
        var town = StatusTownOf(world, subject);
        if (town.IsNone || PlayerOwned(world, town)) return false;
        if (town.Site < 0) return world.Buildings.FindTown(town.PlayerTown) is not null;

        var type = _data.Sites[town.Site].Town.Type;
        if (type is TownType.Nest or TownType.NestMarker) return false;
        if (type != TownType.Ruins) return true;

        return world.Squads.Find(mc.SquadId)?.Ai?.HomeTown == town;
    }

    /// <summary>
    /// DC 75 IN_A_PLAYER_TOWN (<c>FUN_140676950</c> case 0x4b, <b>Verified</b>): S's status town is set and of the player's faction (its faction's
    /// <c>+0x250</c>), whatever its type.
    /// </summary>
    bool InPlayerTown(World world, CharacterId subject) => StatusTownOf(world, subject) is { IsNone: false } town && PlayerOwned(world, town);

    /// <summary>
    /// S's status town (the original's status <c>+0x88</c>, through Character slot 14) as S's next status update would write it
    /// (<see cref="Ai.AiSystem.StatusTownAt"/>: kept out to 1.5 x its radius once entered); none for a character that does not resolve.
    /// </summary>
    CampaignTown StatusTownOf(World world, CharacterId subject)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(subject, out int s) || table.Cold(s) is not { } sc) return CampaignTown.None;

        return Ai.AiSystem.StatusTownNow(_data, world, s, sc);
    }

    /// <summary>
    /// Whether the town is a human faction's: an outpost one owns, or a placed town whose faction is one played.
    /// </summary>
    bool PlayerOwned(World world, CampaignTown town)
    {
        if (town.Site < 0) return world.Buildings.FindTown(town.PlayerTown) is { } built && world.Players.IsPlayed(built.Owner);

        return world.Players.Of(_data.FactionOfSite(town.Site)) is not null;
    }

    /// <summary>
    /// DC 49: <paramref name="town"/> (a placed town or a player outpost) has a building that is both in its
    /// gate set and a GatewayBuilding (Town slot 97 <c>FUN_140929910</c> finds one): built or not, damaged or not, no door tested.
    /// </summary>
    bool HasGates(World world, CampaignTown town)
    {
        if (town.Site >= 0) return _data.Sites[town.Site].Buildings.Any(b => IsGateway(b.BuildingId));

        return town.PlayerTown > 0 && world.Buildings.All.Any(s => s.Town == town.PlayerTown && IsGateway(s.Record));
    }

    /// <summary>
    /// DC 58: <paramref name="town"/> (as <see cref="HasGates"/>) has its walls locked up (Town slot 96,
    /// <see cref="Locks.LockSystem.GatesLockedUp"/>): a player outpost is a town like any other, over its buildings.
    /// </summary>
    bool WallsLockedUp(World world, CampaignTown town)
    {
        if (town.Site >= 0) return Locks.LockSystem.TownLockedUp(world, _data.Sites[town.Site]);

        return town.PlayerTown > 0 && Locks.LockSystem.PlayerTownLockedUp(world, town.PlayerTown);
    }

    /// <summary>
    /// Whether a building of the record counts for DC 49 (<see cref="Locks.LockSystem.InGateSet"/>).
    /// </summary>
    bool IsGateway(string record) => _data.Db.Find(record) is { } r && Locks.LockSystem.InGateSet(r);

    /// <summary>
    /// The nearest outpost of <paramref name="owner"/> whose radius holds <paramref name="at"/>, or null.
    /// </summary>
    Construction.PlayerTown? PlayerTownAt(World world, Vector3 at, PlayerFaction owner)
    {
        Construction.PlayerTown? best = null;
        float bestD = float.MaxValue;
        foreach (var town in world.Buildings.Towns)
        {
            if (town.Owner != owner.Index) continue;
            float d = Vector2.DistanceSquared(new(at.X, at.Z), new(town.Position.X, town.Position.Z));
            if (d <= town.Radius * town.Radius && d < bestD) (best, bestD) = (town, d);
        }
        return best;
    }

    /// <summary>
    /// DC 73's town level at <paramref name="at"/>: of the placed town there when it is of the player's faction, else of the player's outpost there
    /// (<see cref="PopulationSystem.LevelOf"/>); null in neither.
    /// </summary>
    int? OwnTownLevel(World world, PlayerFaction player, Vector3 at)
    {
        if (_population is null) return null;
        if (TownAt(at) is >= 0 and var site && SiteOwnedBy(player, site))
            return _population.LevelOf(world, CampaignTown.OfSite(site));

        return PlayerTownAt(world, at, player) is { } outpost ? _population.TownLevel(world, outpost.Number) : null;
    }

    /// <summary>
    /// Whether the placed town <paramref name="site"/> is of <paramref name="player"/>'s faction, as <see cref="PopulationSystem.OfPlayerFaction"/>
    /// answers for the first one (the faction the game data's player faction stands in for while no game has started).
    /// </summary>
    bool SiteOwnedBy(PlayerFaction player, int site)
    {
        int owner = player.Index >= 0 ? player.Index : _data.PlayerFaction;
        return owner >= 0 && _data.FactionOfSite(site) == owner;
    }

    /// <summary>
    /// The human faction "the player" means for the conversation <paramref name="c"/>'s conditions and effects: the one of its player-side
    /// character, else the one it is meant for (<see cref="Conversation.Side"/>), else the first (an NPC's bubble, no one at all).
    /// </summary>
    static PlayerFaction PlayerSide(World world, Conversation c) => ConversationFaction(world, c) ?? world.Players.Factions[0];

    /// <summary>
    /// The intended human audience, absent for untargeted ambient speech.
    /// </summary>
    static PlayerFaction? ConversationFaction(World world, Conversation c) => world.Players.OfCharacter(Cold(world, c.Player)) ?? c.Side;

    /// <summary>
    /// DC_PLAYERS_BEST_TOWN_LEVEL (<c>FUN_140676950</c>): the highest level over the player faction's towns, placed towns and outposts (Town +0x388,
    /// <see cref="PopulationSystem.LevelOf"/>; an outpost standing for a placed town is that town, <see cref="TownTwins"/>); -1
    /// with none.
    /// </summary>
    int PlayersBestTownLevel(World world, PlayerFaction player)
    {
        int best = -1;
        if (_population is null) return best;

        foreach (var town in world.Buildings.Towns)
        {
            if (town.Owner == player.Index && TownTwins.SiteOf(_data, town) < 0)
                best = Math.Max(best, _population.TownLevel(world, town.Number));
        }

        for (int site = 0; site < _data.Sites.Count; site++)
        {
            if (SiteOwnedBy(player, site)) best = Math.Max(best, _population.LevelOf(world, CampaignTown.OfSite(site)));
        }

        return best;
    }

    /// <summary>
    /// DC 17 <c>IN_MY_BUILDING</c> (<c>FUN_140676950</c> case <c>0x11</c>, <b>Verified</b> disassembly): the building is the speaker's squad's home
    /// building (<c>Ownerships::_homeBuilding</c>, falling back to the building the speaker currently stands inside, <c>Character::isIndoors</c>,
    /// when the squad has no home building — e.g. bar squads); true when that building is set and the subject is in it by <c>Character::isIndoors</c>.
    /// <c>isIndoors</c> is location slot 59, which keeps the building on top of a roof or in a roofless part (the on-top flag is slot 60, not checked
    /// here); <see cref="SightMap.LocationBuildingOf"/> is that location, while <see cref="SightMap.BuildingOf"/> excludes on-top/roofless characters.
    /// The building the AI picks for a squad without a home does not count as one (<see cref="Crime.CrimeSystem.HomeOf"/>, #4456).
    /// </summary>
    static bool InMyBuilding(World world, CharacterId me, CharacterCold mc, CharacterId subjectId)
    {
        var squad = mc.SquadId >= 0 ? world.Squads.Find(mc.SquadId) : null;

        // A Hub market stall extends its own shop for the vendor's dialogue. Customers are still outdoors.
        if (me == subjectId && squad?.Shop is not null && world.Characters.TryResolveNext(me, out int vendor)
            && world.Projects.AtCounter(squad.HomeBuilding, world.Characters.Next[vendor].Position)) return true;

        string? building = squad is null ? null : Crime.CrimeSystem.HomeKey(squad);
        if (building is null && world.Characters.TryResolveNext(me, out int meSlot))
            building = world.Sight.LocationBuildingOf(meSlot);

        return building is not null && world.Characters.TryResolveNext(subjectId, out int subjectSlot)
            && world.Sight.LocationBuildingOf(subjectSlot) == building;
    }

    /// <summary>
    /// The character's health parts of <paramref name="type"/> (none without medical state).
    /// </summary>
    static IEnumerable<HealthPart> Parts(CharacterCold c, BodyPartType type) => c.Medical?.Parts.Where(p => p.Template.Type == type) ?? [];

    /// <summary>
    /// The part's flesh as a fraction of its maximum.
    /// </summary>
    static float Fraction(HealthPart p) => p.Flesh / MathF.Max(1e-3f, p.MaxHp);

    /// <summary>
    /// The character's position; null when the id no longer resolves.
    /// </summary>
    internal static Vector3? Position(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int s) ? world.Characters.Next[s].Position : null;

    /// <summary>
    /// The character's horizontal speed; 0 when the id no longer resolves.
    /// </summary>
    static float Speed(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int s)
            ? new Vector2(world.Characters.Next[s].Velocity.X, world.Characters.Next[s].Velocity.Z).Length() : 0;

    /// <summary>
    /// DC_COPS_AROUND, engine reading of the speaker's sensed law enforcement: an awake law-enforcement NPC within the outdoor sight.
    /// </summary>
    static bool CopsAround(World world, CharacterId me)
    {
        if (Position(world, me) is not { } at) return false;
        var table = world.Characters;
        float r = AggroSystem.OutdoorSight;
        for (int i = 0; i < table.HighWater; i++)
            if (table.Next[i].Alive
                && table.Cold(i) is { NpcClass: FundamentalType.LawEnforcement, Medical.Incapacitated: false } && table.IdOf(i) != me
                && Vector3.DistanceSquared(table.Next[i].Position, at) <= r * r) return true;
        return false;
    }

    /// <summary>
    /// The ground distance from <paramref name="at"/> to the nearest placed town of <paramref name="faction"/>; null: none.
    /// </summary>
    float? NearestTownOf(int faction, Vector3 at)
    {
        float? best = null;
        for (int i = 0; i < _data.Sites.Count && i < _data.SiteFactions.Count; i++)
        {
            if (_data.FactionOfSite(i) != faction) continue;
            float d = Vector2.Distance(new(at.X, at.Z), new(_data.Sites[i].Position.X, _data.Sites[i].Position.Z));
            if (best is null || d < best) best = d;
        }
        return best;
    }
}