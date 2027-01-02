using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// Carrying downed characters, rescue and looting (docs/game/carry-loot.md for the original's rules, docs/simulation.md "Carrying, rescue and
/// looting" for what is built).
/// <list type="bullet">
/// <item><b>The link</b>: <see cref="CharacterCold.Carrying"/> on the carrier and <see cref="CharacterCold.CarriedBy"/> on the body, set and cleared
/// together, in serial phases only. The body is always on the left shoulder (the original's side setter, <b>Verified</b>), so a carrier needs a
/// usable left arm. The body keeps the carrier's position (the renderer is told the bone, <see cref="AttachBone"/>), weighs <c>carry person
/// weight</c> in the carrier's load (<see cref="BodySystem"/>) and lifts an NPC carrier's speed mode from walk to jog
/// (<see cref="MovementSystem"/>).</item>
/// <item><b>Pick up</b> (<see cref="CharacterTask.PickUp"/>): the walk to the body (the first aid pattern), then the <c>shoulder lift left</c> clip:
/// attached at 0.4 of it, done at 0.95. <b>Put down</b> (<see cref="CharacterTask.PutDown"/>): the clip backwards, let go below 0.2; a body the
/// carrier does not regard as friendly is knocked out again.</item>
/// <item><b>Dropped</b> at once when the carrier is knocked out or dies or its left arm fails or is cut off. A body that comes round on an NPC
/// carrier rides on awake until a goal of the carrier's puts it down (169, <see cref="PutDownGoals"/>, or any goal that needs empty hands: the
/// plan's step 69); on a player's carrier, whose lists hold no 169, until the player puts it down. A squad mate lifted awake
/// (<see cref="CharacterCold.CarriedAwake"/>) rides until put down.</item>
/// <item><b>Rescue</b>: the rescue job, and the rescue goals 148 and 142 of anyone whose lists weigh them (<see cref="RescueGoals"/>).</item>
/// <item><b>Loot</b> (<see cref="CharacterTask.Loot"/>): the walk, then everything of the main inventory and the backpack that fits moves to the
/// looter (<see cref="LootOrder"/>), or the body's inventory opens in a window to take from (<see cref="OpenLootOrder"/>); a member of the victim's
/// faction who sees it makes it a theft. NPCs with goal 177 loot by the original's rules (<see cref="LootGoals"/>).</item>
/// </list>
/// Everything runs in the serial phases (<c>Inputs</c>, <c>Schedule</c>, <c>SlowWorld</c>), in slot order, so the result does not depend on threads
/// or partitions. Placed after the body system (its <c>SlowWorld</c> sees this tick's knock-outs and the corpses already removed) and before combat.
/// </summary>
public sealed partial class CarrySystem(GameConstants constants, BodyOptions options, float liftSeconds = 1, CarrySettings? settings = null)
    : ITickSystem, ITaskOwner, ITaskHandler, IOrderOwner, IDecisionOwner, IGoalSource, IStateHashed, IDutyGoalOwner
{
    #region State

    /// <summary>
    /// The bone of the carrier the body hangs from (the original's <c>Bip01 L UpperArm</c> for the left side, <b>Verified</b>).
    /// </summary>
    public const string AttachBone = "Bip01 L UpperArm";

    /// <summary>
    /// The clip of the carrier lifting (played forwards) and putting down (backwards), and the held pose of a carried body (<b>Observed</b> names).
    /// </summary>
    public const string LiftClip = "shoulder lift left", CarriedClip = "carry me";

    /// <summary>
    /// The reaches, timings and auto cadence of carrying and looting.
    /// </summary>
    public CarrySettings Settings { get; } = settings ?? new CarrySettings();
    /// <summary>
    /// The CONSTANTS the carry and loot rules read.
    /// </summary>
    public GameConstants Constants { get; } = constants;

    /// <summary>
    /// How long the lift takes in seconds: the <c>shoulder lift left</c> clip's length over its <see cref="LiftPlaySpeed"/> (1 when the clip lengths
    /// are not known).
    /// </summary>
    public float LiftSeconds { get; set; } = liftSeconds > 0 ? liftSeconds : 1;

    /// <summary>
    /// The record's <c>play speed</c> (2 in the base data): the lift clip plays at this many clip seconds per second, forwards to lift and backwards
    /// to put down (<b>Verified</b>, docs/game/carry-loot.md "Lift and put-down timing").
    /// </summary>
    public float LiftPlaySpeed { get; set; } = 1;

    /// <summary>
    /// The live relation table: with it an ally counts as friendly. Null: only the same faction does.
    /// </summary>
    public FactionRelations? Relations { get; set; }

    /// <summary>
    /// The crime system a player's looting is reported to (a pending Looting; null: no crimes).
    /// </summary>
    public Crime.CrimeSystem? Crimes { get; set; }

    /// <summary>
    /// Re-dresses a character whose worn gear the loot window moved (null: the looks and fighters stay).
    /// </summary>
    internal CharacterAssembly? Assembly { get; set; }

    /// <summary>
    /// The game data, to price money taken out of a loot (<see cref="PlayerSystem.Cash(World, PopulationData?, ItemInstance, int)"/>); null: money
    /// moves as an item.
    /// </summary>
    internal PopulationData? Data { get; set; }

    /// <summary>
    /// NPC looting (177) and arming (42) as chooser goals: the finders' picks and the act-outs.
    /// </summary>
    readonly LootGoals _lootGoals = new();

    /// <summary>
    /// The rescue goals 148 and 142 (<see cref="RescueGoals"/>).
    /// </summary>
    readonly RescueGoals _rescueGoals = new();

    /// <summary>
    /// The body options (the put-down knock-out reads them).
    /// </summary>
    readonly BodyOptions _bodyOptions = options;
    /// <summary>
    /// The loots done since the last <see cref="TakeLoots"/>.
    /// </summary>
    readonly List<LootEntry> _loots = [];

    /// <summary>
    /// The loots done since the last <see cref="TakeLoots"/> (tests read it, the host shows them).
    /// </summary>
    public IReadOnlyList<LootEntry> Loots => _loots;

    /// <summary>
    /// The loots done since the last call, emptied.
    /// </summary>
    public LootEntry[] TakeLoots()
    {
        LootEntry[] all = [.. _loots];
        _loots.Clear();
        return all;
    }
    #endregion

    #region Rules

    /// <summary>
    /// Whether the left arm can carry (the original's <c>isCarryingArmOK</c>, the medical object's left-arm byte,
    /// <see cref="MedicalState.ArmWorks"/>; <b>Verified</b>: the bit and the three writers, docs/game/carry-loot.md). The right arm does not matter.
    /// </summary>
    public static bool LeftArmUsable(MedicalState medical) => medical.ArmWorks(left: true);

    /// <summary>
    /// A character that can be given a pick-up: awake, with a body, not an animal, not fighting (but for an <paramref name="ordered"/> lift: the
    /// order's new task ends the fight), not carrying or carried, with a usable left arm, not crouching or lying (the lift rows' condition !26 is
    /// about the carrier: <see cref="CharacterFacts.CrouchingOrLying"/>). An animal never carries: every carry task (rescue, leader rescue, kidnap,
    /// capture, cage, arrest, foraging) is registered for the human repertoire only and an animal plans with its own, and its context menu has no
    /// Pick Up (docs/game/carry-loot.md "Who carries").
    /// </summary>
    public static bool CanCarry(World world, CharacterCold cold, TaskType row = TaskType.LiftPersonPlayerOrder, bool ordered = false) =>
        CanCarryStanding(world, cold, row, ordered) && !CharacterFacts.CrouchingOrLying(cold);

    /// <summary>
    /// <see cref="CanCarry"/> but for its crouching or lying test: whether the character could lift once standing.
    /// </summary>
    static bool CanCarryStanding(World world, CharacterCold cold, TaskType row, bool ordered) =>
        cold is { Medical: { Incapacitated: false } m, Race: not null }
            && (ordered || !cold.InCombat) && cold.Carrying.IsNone && cold.CarriedBy.IsNone && LeftArmUsable(m)
            && TaskStart.Eligible(world, cold, row);

    /// <summary>
    /// The carrier test of the player's lift orders (225, 246): <see cref="CanCarry"/> (ordered: the order's new task ends a fight), or one lying
    /// in a bed it can leave (<see cref="Locks.BedSystem.CanLeave"/>) that could lift once standing. The lift rows' list B <c>!26</c> fails in a bed,
    /// and the original's order plans 116 Getting out of bed (it gives <c>!83</c>, which 28 Standing needs to give <c>!26</c>) before the lift
    /// (docs/game/carry-loot.md "Who carries"); the order's start does that step first (<see cref="Combat.BodyOrders.OutOfBedFirst"/>). Refused, a
    /// sleeper ignored the order (#2785).
    /// </summary>
    static bool CanCarryOrdered(World world, CharacterCold cold, TaskType row) =>
        CanCarry(world, cold, row, ordered: true) || Locks.BedSystem.CanLeave(world, cold) && CanCarryStanding(world, cold, row, ordered: true);

    /// <summary>
    /// Whether <paramref name="cold"/> can carry for a pick-up offer (<see cref="CarryOffers"/>): <see cref="CanCarryOrdered"/> for row 225.
    /// </summary>
    internal static bool CanCarryForOffer(World world, CharacterCold cold) => CanCarryOrdered(world, cold, TaskType.LiftPersonPlayerOrder);

    /// <summary>
    /// A character that may be lifted: knocked out, dead or crawling (state 7 <c>isTargetDown</c>, <see cref="CharacterFacts.TargetDown"/>), of a
    /// <c>carriable</c> race (every base race but the Leviathan, <b>Verified</b>), not carried already, not in a cage.
    /// </summary>
    public static bool CanBeLifted(CharacterCold cold) =>
        cold is { Medical: { Incapacitated: true } or { Crawling: true }, Race.Carriable: true, IsImprisoned: false } && cold.CarriedBy.IsNone;

    /// <summary>
    /// <see cref="CanBeLifted(World, CharacterCold, CharacterCold)"/> by a carrier of <paramref name="cold"/>'s own side (kept for built mods).
    /// </summary>
    public static bool CanBeLifted(World world, CharacterCold cold) => CanBeLifted(world, cold, cold);

    /// <summary>
    /// <see cref="CanBeLifted(CharacterCold)"/>, or the occupant of a cage that is not effectively locked, of a <c>carriable</c> race, awake or not
    /// (the lift out of a cage, locks.md "Cages and beds"; <b>Observed</b> in the original: Pick Up on an awake caged slave of an unlocked cage), or
    /// a standing character of <paramref name="carrier"/>'s own human faction that carries no one (<see cref="AwakeMate"/>, the original's Pick Up on
    /// a squad mate, ui-input.md "Context menu verbs"). The player's lift; the rescue and the arrest lift only the downed and free.
    /// </summary>
    public static bool CanBeLifted(World world, CharacterCold cold, CharacterCold carrier) =>
        CanBeLifted(cold) || InOpenCage(world, cold, carrier) is not null || AwakeMate(world, cold, carrier);

    /// <summary>
    /// A body of a <c>carriable</c> race that someone else carries (down or conscious: being carried satisfies state 7 <c>isTargetDown</c>,
    /// <see cref="Bodies.CharacterFacts.TargetDown"/>): what a snatching lift (<see cref="CharacterCold.Snatching"/>) may take from its carrier.
    /// </summary>
    static bool Snatchable(CharacterCold cold) =>
        cold is { Race.Carriable: true, IsImprisoned: false } && !cold.CarriedBy.IsNone;

    /// <summary>
    /// A player character an admin's pick-up (<see cref="PickUpOrder.Admin"/>) may lift in any state (standing, hostile, carrying someone, in a
    /// locked cage, or carried by another), provided its race can be carried.
    /// </summary>
    static bool AdminLiftable(CharacterCold cold) => cold is { IsPlayer: true, Race.Carriable: true };

    /// <summary>
    /// Another human faction's character that <paramref name="carrier"/> may lift after an accepted pick-up offer (<see cref="CarryOffers"/>):
    /// the target must still qualify for the offer, including the lock check for a prisoner.
    /// </summary>
    internal static bool ConsentLiftable(World world, CharacterCold cold, CharacterCold carrier)
    {
        if (world.Players.OfCharacter(cold) is not { Exists: true, Dissolved: false } targetFaction) return false;
        if (world.Players.OfCharacter(carrier) is not { Exists: true, Dissolved: false } carrierFaction) return false;

        return targetFaction != carrierFaction && CarryOffers.OfferableTarget(world, cold, carrierFaction.Index);
    }

    /// <summary>
    /// Whether lifting <paramref name="body"/> by <paramref name="carrier"/> requires an accepted pick-up offer (<see cref="CarryOffers"/>):
    /// both belong to different started, undissolved human factions, <paramref name="body"/> is alive, the two factions are neither hostile/at war
    /// nor tactical allies (permanent allies or coalition mates), they are not both inside the server's PvP zone, and <paramref name="body"/> is
    /// not held in a cage owned by <paramref name="carrier"/>'s faction.
    /// </summary>
    internal static bool NeedsConsent(World world, int carrier, int body)
    {
        var table = world.Characters;
        if (table.Cold(carrier) is not { IsPlayer: true } c || table.Cold(body) is not { IsPlayer: true, Medical.Dead: false } b) return false;
        if (world.Players.OfCharacter(c) is not { Exists: true, Dissolved: false } cf) return false;
        if (world.Players.OfCharacter(b) is not { Exists: true, Dissolved: false } bf || cf == bf) return false;
        if (world.Players.Relations?.IsTacticalAlly(cf.Index, bf.Index) == true) return false;
        if (CarryOffers.HostileFactions(world, cf.Index, bf.Index)) return false;
        if (b.IsImprisoned && InOpenCage(world, b, c) is { } cage && Locks.FixtureRegistry.OwnedBy(cage, c.Faction)) return false;

        return !Factions.PvpZone.HoldsBoth(world, carrier, body);
    }

    /// <summary>
    /// Whether the lift of the carrier in <paramref name="carrier"/> may still take the body in <paramref name="body"/>:
    /// <see cref="CanBeLifted(World, CharacterCold, CharacterCold)"/> or <see cref="AwakeFriend"/> (a standing squad mate or friend only for one of the player's own
    /// carriers, carry-loot.md), a snatch from another carrier, a consented player lift (<see cref="ConsentLiftable"/>), an admin's lift of a
    /// player character (<see cref="AdminLiftable"/>), or an NPC that got up after a player's pick-up order on it (<see cref="AwakeNpc"/>).
    /// </summary>
    static bool Liftable(World world, int carrier, int body)
    {
        var table = world.Characters;
        var b = table.Cold(body)!;
        var c = table.Cold(carrier)!;
        if (c.AdminLift && AdminLiftable(b)) return true;
        if (c.ConsentedLift && ConsentLiftable(world, b, c)) return true;
        if (NeedsConsent(world, carrier, body)) return false;

        bool liftable = c.IsPlayer
            ? CanBeLifted(world, b, c) || AwakeFriend(world, carrier, body) || NpcInBed(b) || c.Snatching && AwakeNpc(b)
            : CanBeLifted(b) || InOpenCage(world, b, c) is not null;
        return liftable || c.Snatching && Snatchable(b) && b.CarriedBy != table.IdOf(carrier);
    }

    /// <summary>
    /// An awake NPC of a <c>carriable</c> race, free, carrying no one and not carried: a player's order 225 given while it was down goes on when it
    /// gets up, whatever it thinks of the carrier (row 225 has no need on its target; <b>Verified</b>, carry-loot.md "Who is lifted awake").
    /// </summary>
    static bool AwakeNpc(CharacterCold cold) =>
        cold is { IsPlayer: false, Medical.Incapacitated: false, Race.Carriable: true, IsImprisoned: false }
            && cold.Carrying.IsNone && cold.CarriedBy.IsNone;

    /// <summary>
    /// A conscious NPC lying in a bed that a player carrier may lift with order 225 (<c>Pick Up</c>, ui-input.md "Context menu verbs"):
    /// <c>carriable</c> race, free, not carried (an animal or robot spider placed in a player bed, or a bandit / <c>not real</c> sleeper where the
    /// menu offers Pick Up rather than Kidnap). Other human factions' players still go through kidnap or consented pick-up.
    /// </summary>
    static bool NpcInBed(CharacterCold cold) =>
        cold is { IsPlayer: false, InSomething: Locks.HeldState.Bed, Medical.Incapacitated: false, Race.Carriable: true, IsImprisoned: false }
            && cold.CarriedBy.IsNone;

    /// <summary>
    /// A player character of <paramref name="carrier"/>'s own human faction, awake, of a <c>carriable</c> race, free, carrying no one and not
    /// carried. Another clan's character is lifted only once down, as an NPC (Meitou: the original has one player faction).
    /// </summary>
    static bool AwakeMate(World world, CharacterCold cold, CharacterCold carrier) =>
        cold is { IsPlayer: true, Medical.Incapacitated: false, Race.Carriable: true, IsImprisoned: false }
            && cold.Carrying.IsNone && cold.CarriedBy.IsNone && world.Players.OfCharacter(cold) == world.Players.OfCharacter(carrier);

    /// <summary>
    /// Another faction's standing character the player's <paramref name="carrier"/> may lift with order 225: awake, of a <c>carriable</c> race,
    /// free, carrying no one and not carried, no Diplomat, and regarding the carrier as friendly (slot 126, a freed prisoner's TEMP_ALLY too): the
    /// menu's Pick Up on a peaceful character (<c>FUN_1407a6bc0</c>, ui-input.md "Context menu verbs"); row 225 has no need on its target and the
    /// attach none on consciousness (carry-loot.md), so the order carries it awake (#1012: a freed Espher was offered Pick Up and not lifted).
    /// </summary>
    static bool AwakeFriend(World world, int carrier, int body)
    {
        var table = world.Characters;
        if (table.Cold(body) is not { IsPlayer: false, Medical.Incapacitated: false, Race.Carriable: true, IsImprisoned: false } b) return false;
        if (!b.Carrying.IsNone || !b.CarriedBy.IsNone || b.NpcClass == FundamentalType.Diplomat) return false;

        return world.SystemOf<Dialogue.DialogueSystem>() is { } dialogue && CharacterFacts.RegardsFriendly(dialogue, world, body, carrier);
    }

    /// <summary>
    /// The cage a prisoner that may be lifted out sits in (null: not caged, or locked in, or not liftable).
    /// </summary>
    public static Locks.Fixture? InOpenCage(World world, CharacterCold cold) => InOpenCage(world, cold, null);

    /// <summary>
    /// The cage a prisoner that may be lifted out by <paramref name="carrier"/> sits in: unlocked, or owned by <paramref name="carrier"/>'s faction
    /// (lifting out of an own locked cage unlocks it, matching <see cref="Locks.FixtureRegistry.LiftOut"/>).
    /// </summary>
    internal static Locks.Fixture? InOpenCage(World world, CharacterCold cold, CharacterCold? carrier) =>
        cold is { IsImprisoned: true, Race.Carriable: true, InWhat: { } id } && cold.CarriedBy.IsNone
            && world.Fixtures.Find(id) is { } cage
            && (!Locks.FixtureRegistry.LocksIn(world, cage, cold) || carrier is not null && Locks.FixtureRegistry.OwnedBy(cage, carrier.Faction))
            ? cage
            : null;

    /// <summary>
    /// Whether the character sits in a cage whose lock keeps it in (<see cref="Locks.FixtureRegistry.LocksIn"/>) for a carrier of
    /// <paramref name="carrierFaction"/> (null: any faction): a faction can lift prisoners out of its own locked cages.
    /// </summary>
    static bool InLockedCage(World world, CharacterCold cold, int? carrierFaction = null) =>
        cold is { IsImprisoned: true, InWhat: { } id } && world.Fixtures.Find(id) is { } cage
            && !(carrierFaction is int faction && Locks.FixtureRegistry.OwnedBy(cage, faction))
            && Locks.FixtureRegistry.LocksIn(world, cage, cold);

    /// <summary>
    /// Whether one of <paramref name="carriers"/> may lift <paramref name="body"/> out of its locked cage: a carrier of the cage's own faction.
    /// </summary>
    static bool AnyOwnsLockedCage(World world, IReadOnlyList<CharacterId> carriers, CharacterCold body)
    {
        var table = world.Characters;
        foreach (var id in carriers)
        {
            if (table.TryResolveNext(id, out int s) && table.Cold(s) is { } c && !InLockedCage(world, body, c.Faction))
                return true;
        }

        return false;
    }

    /// <summary>
    /// How near a carrier or looter must come to a body, the lift and loot rows' <c>isAtLocation</c> on a character (AI slot 11
    /// <c>FUN_1405a2450</c> over <c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>, <b>Verified</b>, docs/game/buildings-production.md "Work
    /// distance"): the body's radius (<see cref="CombatSteering.Radius"/>) + <see cref="CarrySettings.Reach"/> (7 x 2) for one down or carried,
    /// else + <see cref="Dialogue.DialogueSystem.TalkReach"/> (7 x 3), that step doubled once the walker stops (<paramref name="stopped"/>). A big
    /// animal's body held the walker off past a flat reach from its centre. A caged one: the cage's <c>use range</c> +
    /// <see cref="Locks.LockSystem.Reach"/> (the cage is in the way), doubled once stopped.
    /// </summary>
    float ReachOf(World world, CharacterCold body, bool stopped)
    {
        float factor = stopped ? 2 : 1;
        if (body.IsImprisoned && body.InWhat is { } id && world.Fixtures.Find(id) is { } cage)
            return MathF.Max(Settings.Reach, cage.UseRange + Locks.LockSystem.Reach) * factor;

        float step = CharacterFacts.Down(body) ? Settings.Reach : Dialogue.DialogueSystem.TalkReach;

        return CombatSteering.Radius(body) + step * factor;
    }

    /// <summary>
    /// <see cref="ReachOf"/> for a lifter or looter at <paramref name="walker"/>, by whether it has stopped. A body in a bed lies over the hole the
    /// bed cuts in the floor, so the walk ends beside the bed, out of the moving reach (#1706).
    /// </summary>
    float ArrivalReach(World world, in CharacterHot walker, CharacterCold body) => ReachOf(world, body, Stopped(walker));

    /// <summary>
    /// Whether the walker at <paramref name="walker"/> is no longer on its way (the original's not moving of its arrival tests).
    /// </summary>
    static bool Stopped(in CharacterHot walker) => (walker.Flags & (ushort)MoveFlags.OnItsWay) == 0;

    /// <summary>
    /// How near a looter must come to the character it loots or opens: <see cref="ArrivalReach"/>; for one of the player's own standing in a cage, at
    /// least its radius + <see cref="Dialogue.DialogueSystem.TalkReach"/>, doubled once the looter stops. With a flat reach, a follower backing off
    /// from its approaching leader and body contact with a big animal kept the looter walking after its bag for seconds (#1247).
    /// </summary>
    float LootReach(World world, int looter, int target) => LootReach(world, looter, target, Stopped(world.Characters.Next[looter]));

    /// <summary>
    /// <see cref="LootReach(World, int, int)"/> for a looter that has stopped or not (<paramref name="stopped"/>).
    /// </summary>
    float LootReach(World world, int looter, int target, bool stopped)
    {
        var body = world.Characters.Cold(target)!;
        float reach = ReachOf(world, body, stopped);
        if (!OwnInventory(world, looter, target) || CanBeLooted(body)) return reach;

        float stride = stopped ? Dialogue.DialogueSystem.TalkReach * 2 : Dialogue.DialogueSystem.TalkReach;

        return MathF.Max(reach, CombatSteering.Radius(body) + stride);
    }

    /// <summary>
    /// A character that may be looted: knocked out, dead, playing dead or carried, with an inventory (the bedded and imprisoned that the original's
    /// <c>isItemLootable</c> also takes are opened as a pickpocket, <see cref="CanBePickpocketed"/>).
    /// </summary>
    /// <remarks>
    /// isItemLootable's down test (<c>FUN_14059dcc0</c> over <c>FUN_1405c9e10</c>, <b>Verified</b>): out, playing dead or carried;
    /// a crawler is not down.
    /// </remarks>
    public static bool CanBeLooted(CharacterCold cold) =>
        cold is { Inventory: not null } && (cold.Medical is { Incapacitated: true } or { PlayingDead: true } || !cold.CarriedBy.IsNone);

    /// <summary>
    /// A character whose inventory an <see cref="OpenLootOrder"/> may open: a lootable one, or one of the player's own standing (the original's
    /// Trade, verb 26, on a player character; engine choice: the walk and the window are the loot's).
    /// </summary>
    public static bool CanBeOpened(CharacterCold cold) => CanBeLooted(cold) || cold is { IsPlayer: true, Inventory: not null };

    /// <summary>
    /// Another faction's character that is not down but whose inventory Loot (26) opens as a pickpocket: in a bed (the original's state 1) or
    /// imprisoned (state 2), not carried (docs/game/ui-input.md "Context menu verbs"); what is taken from it rolls the steal check
    /// (<see cref="Crime.CrimeSystem.Pickpocket"/>). A sleeper on the ground, such as a sleeping animal, has state 0 and is not one.
    /// </summary>
    public static bool CanBePickpocketed(CharacterTable table, int slot) =>
        table.Cold(slot) is { IsPlayer: false, Inventory: not null, Medical.Incapacitated: false } c && c.CarriedBy.IsNone
            && (c.IsImprisoned || c.InSomething == Locks.HeldState.Bed);

    /// <summary>
    /// Whether an <see cref="OpenLootOrder"/> may open the inventory of slot <paramref name="slot"/>: lootable (down, playing dead, carried), the
    /// player's own, or a pickpocket target; the menu's test (<see cref="CharacterSnapshot.CanOpenInventory"/>).
    /// </summary>
    public static bool Openable(CharacterTable table, int slot) => CanBeOpened(table.Cold(slot)!) || CanBePickpocketed(table, slot);

    /// <summary>
    /// Whether <paramref name="opener"/> and <paramref name="target"/> belong to the same human faction.
    /// </summary>
    static bool SameHumanFaction(World world, CharacterCold? opener, CharacterCold? target) =>
        opener is { IsPlayer: true } && target is { IsPlayer: true }
        && world.Players.OfCharacter(opener) is { } a && a == world.Players.OfCharacter(target);

    /// <summary>
    /// Whether <paramref name="opener"/> may open slot <paramref name="slot"/>'s inventory and whether it counts as the opener's own.
    /// </summary>
    static bool OpenableBy(World world, CharacterId opener, int slot, out bool own)
    {
        var table = world.Characters;
        var target = table.Cold(slot)!;
        if (!opener.IsNone && table.TryResolveNext(opener, out int o) && table.Cold(o) is { } openerCold)
        {
            own = SameHumanFaction(world, openerCold, target);
            return CanBeLooted(target) || (own && target.Inventory is not null) || CanBePickpocketed(table, slot);
        }

        own = target.IsPlayer;
        return Openable(table, slot);
    }

    /// <summary>
    /// How <paramref name="opener"/> (<see cref="CharacterId.None"/>: whichever of the player's characters, the menu's ask) may handle slot
    /// <paramref name="slot"/>'s inventory: the game's verdict (<see cref="Openable(CharacterTable, int)"/>, the player's own) after the inventory
    /// access filters (<see cref="IInventoryAccessFilter"/>). Any thread.
    /// </summary>
    public static InventoryAccess AccessOf(World world, CharacterId opener, int slot)
    {
        bool open = OpenableBy(world, opener, slot, out bool own);
        return world.InventoryAccessFilters.Pass(world, opener, world.Characters.IdOf(slot), new InventoryAccess(open, own));
    }

    /// <summary>
    /// <see cref="Openable(CharacterTable, int)"/> after the inventory access filters, for <paramref name="opener"/> (<see cref="AccessOf"/>).
    /// </summary>
    public static bool Openable(World world, int slot, CharacterId opener) =>
        AsksFilters(world, opener) ? AccessOf(world, opener, slot).Open : OpenableBy(world, opener, slot, out _);

    /// <summary>
    /// Whether the inventory access filters are asked for <paramref name="opener"/>: some are registered and it is one of the player's characters
    /// or <see cref="CharacterId.None"/> (the menu's ask). An NPC's loot, a captive's or an animal's is the game's alone.
    /// </summary>
    static bool AsksFilters(World world, CharacterId opener)
    {
        if (!world.InventoryAccessFilters.Active) return false;
        if (opener.IsNone) return true;

        var table = world.Characters;
        return table.TryResolveNext(opener, out int o) && table.Cold(o) is { IsPlayer: true };
    }

    /// <summary>
    /// Whether slot <paramref name="target"/>'s belongings count as the player's own for <paramref name="opener"/>'s takes and gives: the player's
    /// own character, or one an inventory access filter makes own (<see cref="InventoryAccess.Own"/>). Any thread.
    /// </summary>
    internal static bool OwnInventory(World world, int opener, int target) =>
        world.InventoryAccessFilters.Active && world.Characters.Cold(opener) is { IsPlayer: true }
            ? AccessOf(world, world.Characters.IdOf(opener), target).Own
            : SameHumanFaction(world, world.Characters.Cold(opener), world.Characters.Cold(target));

    /// <summary>
    /// Whether a take-all loot of slot <paramref name="target"/> by <paramref name="looter"/> may go ahead: a lootable body
    /// (<see cref="CanBeLooted"/>) that no inventory access filter keeps shut.
    /// </summary>
    static bool Lootable(World world, int looter, int target) =>
        CanBeLooted(world.Characters.Cold(target)!)
        && (!AsksFilters(world, world.Characters.IdOf(looter)) || AccessOf(world, world.Characters.IdOf(looter), target).Open);

    /// <summary>
    /// The seat whose <see cref="OpenLootOrder"/> the loot task of slot <paramref name="i"/> acts out (it opens the window instead of taking all), or
    /// null for a task that is no such order's. The loot's own start says so (<see cref="LootStart.OpensWindow"/>), never the seat's
    /// <see cref="PlayerSeat.OpeningLoot"/>, which a second walker of the seat takes over: the first would take everything and butcher an animal
    /// nobody asked it to (#4495).
    /// </summary>
    static PlayerSeat? OpeningSeat(World world, int i)
    {
        var cold = world.Characters.Cold(i)!;
        return (cold.LootFlags & LootStart.OpensWindow) != 0 ? world.Players.Seat(cold.LootSeat) ?? world.Players.SeatOrFirst(cold) : null;
    }

    /// <summary>
    /// The seat whose open loot window slot <paramref name="i"/>'s loot task holds (<see cref="LootStart.WindowHeld"/>), or null for none.
    /// </summary>
    static PlayerSeat? HoldingSeat(World world, int i)
    {
        var id = world.Characters.IdOf(i);
        var target = world.Characters.Cold(i)!.CarryTarget;
        foreach (var seat in world.Players.Seats)
        {
            if (seat.OpenLoot == target && seat.LootOpener == id) return seat;
        }
        return null;
    }

    /// <summary>
    /// Whether the body is of a human faction that keeps NPCs from looting it (its option <see cref="PlayerFaction.BanditsLoot"/> is off).
    /// </summary>
    static bool KeptFromBandits(World world, CharacterCold body) => world.Players.OfCharacter(body) is { BanditsLoot: false };

    /// <summary>
    /// Whether slot <paramref name="i"/>'s loot is an <see cref="OpenLootOrder"/>'s, walking to the window or holding it open: its target stays
    /// valid while <see cref="Openable"/> (a standing own character or pickpocket target too), not only while lootable (#511).
    /// </summary>
    static bool OpensOrHolds(World world, int i, CharacterCold cold) =>
        OpeningSeat(world, i) is not null || (cold.LootFlags & LootStart.WindowHeld) != 0;

    /// <summary>
    /// Whether <paramref name="a"/> regards <paramref name="b"/> as friendly for the put-down KO: the same faction, or allied factions (relation 50
    /// or more) when a table is known (engine reading of <c>CharacterAnimal::vfunc_126</c>, whose last faction test is <b>Unknown</b>).
    /// </summary>
    public bool Friendly(CharacterCold a, CharacterCold b) =>
        a.Faction == b.Faction || Relations is { } r && r.Contains(a.Faction) && r.Contains(b.Faction) && r.IsAlly(a.Faction, b.Faction);

    /// <summary>
    /// Whether the carrier in slot <paramref name="carrier"/> regards its body in <paramref name="body"/> as friendly, as the put-down's release
    /// and end handler ask it (vfunc <c>0x3f0</c>, slot 126, carrier on body: <c>FUN_1403504f0</c>, <c>FUN_1403509f0</c>, <b>Verified</b>): the
    /// dialogue's reading with the squad memory (a freed prisoner's TEMP_ALLY on its liberator too, #1012), else <see cref="Friendly"/>.
    /// </summary>
    bool RegardsBody(World world, int carrier, int body) => world.SystemOf<Dialogue.DialogueSystem>() is { } dialogue
        ? CharacterFacts.RegardsFriendly(dialogue, world, carrier, body)
        : Friendly(world.Characters.Cold(carrier)!, world.Characters.Cold(body)!);

    /// <summary>
    /// The distance between two characters on the X/Z plane.
    /// </summary>
    static float Gap(in CharacterHot a, in CharacterHot b)
    {
        float dx = a.Position.X - b.Position.X, dz = a.Position.Z - b.Position.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>
    /// Whether <paramref name="a"/> is within <paramref name="reach"/> of <paramref name="b"/> (<see cref="Gap"/>) on its floor: no more than
    /// <see cref="MovementSystem.FloorSlack"/> apart in height, so a body on the floor below is walked down to, not reached through the floor (#292).
    /// Outdoors at this reach the height only parts a cliff's top from its foot. A body's height is its ragdoll root's, which a big body holds well
    /// off the ground: the floor under it counts too (<see cref="FloorUnder"/>).
    /// </summary>
    internal static bool InReach(World world, in CharacterHot a, in CharacterHot b, float reach) =>
        Gap(a, b) <= reach && (Level(a.Position.Y, b.Position.Y) || Level(a.Position.Y, FloorUnder(world, b.Position)));

    /// <summary>
    /// Whether two heights lie within <see cref="MovementSystem.FloorSlack"/> of each other: the same floor.
    /// </summary>
    static bool Level(float a, float b) => MathF.Abs(a - b) <= MovementSystem.FloorSlack;

    /// <summary>
    /// The floor a body at <paramref name="body"/> lies over: the walkable surface under its point
    /// (<see cref="IWalkability.GroundHeight(float, float, float)"/>), so a storey above stays apart. <b>Observed</b> (Gigachad save, a downed
    /// Cleanser Unit, Big-Bones, frozen on a slope): its root is 67 over the terrain under it, and a looter standing there never reached it.
    /// </summary>
    static float FloorUnder(World world, Vector3 body) => world.Walkability.GroundHeight(body.X, body.Z, body.Y);

    #endregion

    #region Orders

    /// <summary>
    /// The <see cref="OrderEntry.Detail"/> of the Open Inventory order (a loot that opens the window), the Rescue button's one-shot order (the job's
    /// look, then a lift), an admin's pick-up of another player's character (<see cref="PickUpOrder.Admin"/>), and a consented pick-up after an
    /// accepted offer (<see cref="AcceptPickUpOfferCommand"/>).
    /// </summary>
    static readonly object OpenInventory = new(), RescueButton = new(), AdminPickUp = new(), ConsentedPickUp = new();

    /// <summary>
    /// This tick's carry and loot commands (serial): lift, loot and open-loot orders to the nearest character that can run them, pick-up offers,
    /// loot window takes and puts, stealth knock-outs, put-downs and the rescue job.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        CarryOffers.Step(world);
        foreach (var command in commands)
        {
            switch (command)
            {
                case PickUpOrder order:
                    GivePickUp(world, order);
                    break;
                case OfferPickUpCommand offer:
                    CarryOffers.Offer(world, this, offer);
                    break;
                case AcceptPickUpOfferCommand accept:
                    CarryOffers.Accept(world, this, accept);
                    break;
                case DeclinePickUpOfferCommand decline:
                    CarryOffers.Decline(world, decline);
                    break;
                case LootOrder loot:
                    GiveLoot(world, loot);
                    break;
                case OpenLootOrder open:
                    GiveOpenLoot(world, open);
                    break;
                case TakeLootItem take when world.Players.SeatOf(command) is { } seat:
                    TakeLoot(world, seat, take);
                    break;
                case PutLootItem put when world.Players.SeatOf(command) is { } seat:
                    PutLoot(world, seat, put);
                    break;
                case CloseContainer when world.Players.SeatOf(command) is { } seat:
                    seat.OpenLoot = CharacterId.None;
                    break;
                case StealthKoOrder ko:
                    BeginKnockOut(world, ko);
                    break;
                case PutDownOrder put:
                    GivePutDown(world, put);
                    break;
                case RescueJobCommand job:
                    GiveRescueJob(world, job);
                    break;
            }
        }
    }

    /// <summary>
    /// <see cref="PickUpOrder"/>: the order's lift (225 Lifting/Snatching Order) may take a body another carries; a kidnap (246) may not. The
    /// nearest of the characters that can lift it gets it; when none can, the nearest one with a reason says it (<see cref="WaitsWithLine"/>), as "I
    /// can't carry anyone with this arm." (<see cref="OrderRefusal"/>). A prisoner in another faction's locked cage is not
    /// lifted, and the message says why (engine choice: the original's menu offers no pick-up then, docs/game/ui-input.md "Context menu verbs", but
    /// Meitou's Ctrl + right click does); out of the carriers' own locked cage it is (locks.md "Cages and beds").
    /// </summary>
    void GivePickUp(World world, PickUpOrder order)
    {
        var table = world.Characters;
        bool admin = order.Admin;
        var lift = new OrderEntry(!admin && order.Kidnap ? TaskType.KidnapOrder : TaskType.LiftPersonPlayerOrder, this)
        {
            Target = order.Target,
            Detail = admin ? AdminPickUp : null,
        };
        if (!table.TryResolveNext(order.Target, out int body)) return;

        var bodyCold = table.Cold(body)!;
        var ordered = world.Ordered(order, order.Carriers);
        if (!admin && InLockedCage(world, bodyCold) && !AnyOwnsLockedCage(world, ordered, bodyCold))
        {
            world.Post(order, Loc.Tr("The cage is locked."));
            return;
        }

        // The order's checks test the body against each carrier (a standing friend regards one carrier, not another).
        if ((Nearest(table, ordered, body, s => PlayerOrders.CanRun(world, s, lift).CanRun)
                ?? Nearest(table, ordered, body, s => WaitsWithLine(world, s, lift))) is int carrier)
            PlayerOrders.Give(world, carrier, lift, order.Queued);
    }

    /// <summary>
    /// Whether the order would wait blocked for an awake character with a line to say (<see cref="PlayerOrders.CanRun"/>). The original's giver of an
    /// order for one character (<c>FUN_1407fae70</c>, <b>Verified</b>) never asks whether it can run: the nearest selected one that is not
    /// unconscious gets it, and the order step says why it cannot. A pure read.
    /// </summary>
    static bool WaitsWithLine(World world, int slot, OrderEntry order) =>
        world.Characters.Cold(slot) is { Medical.Incapacitated: false }
            && PlayerOrders.CanRun(world, slot, order) is { Verdict: OrderVerdict.Blocked, Why: not null };

    /// <summary>
    /// Gives <paramref name="carrier"/> a consented pick-up order for <paramref name="target"/> (<see cref="AcceptPickUpOfferCommand"/>); false
    /// when the carrier cannot run it now.
    /// </summary>
    internal bool StartConsentedPickUp(World world, int carrier, CharacterId target)
    {
        var lift = new OrderEntry(TaskType.LiftPersonPlayerOrder, this) { Target = target, Detail = ConsentedPickUp };
        if (!PlayerOrders.CanRun(world, carrier, lift).CanRun) return false;

        PlayerOrders.Give(world, carrier, lift, queued: false);
        return true;
    }

    /// <summary>
    /// <see cref="LootOrder"/>: the nearest of the looters that can loot the body gets the loot.
    /// </summary>
    void GiveLoot(World world, LootOrder loot)
    {
        var table = world.Characters;
        var entry = new OrderEntry(TaskType.LootTarget, this) { Target = loot.Target };
        if (table.TryResolveNext(loot.Target, out int victim) && CanBeLooted(table.Cold(victim)!)
            && Nearest(table, world.Ordered(loot, loot.Looters), victim, s => PlayerOrders.CanRun(world, s, entry).CanRun) is int looter)
        {
            PlayerOrders.Give(world, looter, entry, loot.Queued);
        }
    }

    /// <summary>
    /// <see cref="OpenLootOrder"/>: the nearest of the looters gets the loot that opens the body's inventory in a window.
    /// </summary>
    void GiveOpenLoot(World world, OpenLootOrder open)
    {
        var table = world.Characters;
        var entry = new OrderEntry(TaskType.LootTarget, this) { Target = open.Target, Detail = OpenInventory, Seat = open.Seat };
        if (table.TryResolveNext(open.Target, out int body2) && Openable(world, body2, CharacterId.None)
            && Nearest(table, world.Ordered(open, open.Looters), body2, s => PlayerOrders.CanRun(world, s, entry).CanRun) is int opener)
        {
            InventoryPause.Told(world, opener);
            PlayerOrders.Give(world, opener, entry, open.Queued);
        }
    }

    /// <summary>
    /// <see cref="PutDownOrder"/>: each carrier of the order puts its body down.
    /// </summary>
    void GivePutDown(World world, PutDownOrder put)
    {
        var table = world.Characters;
        foreach (var id in world.Ordered(put, put.Carriers))
        {
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { Carrying.IsNone: false } c)
                PlayerOrders.Give(world, slot, new OrderEntry(TaskType.PutDownObject, this) { Target = c.Carrying }, put.Queued);
        }
    }

    /// <summary>
    /// <see cref="RescueJobCommand"/>: each of its characters (else the selection) gets the rescue job, or the Rescue button's one look for a body.
    /// </summary>
    void GiveRescueJob(World world, RescueJobCommand job)
    {
        var table = world.Characters;
        foreach (var id in world.Ordered(job, job.Characters))
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;

            if (job.Job)
            {
                Production.PermaJobs.Give(cold, TaskType.FindAndRescueIfTheresBeds,
                    Production.PermaJob.Untargeted(TaskType.FindAndRescueIfTheresBeds));
            }
            else
            {
                // the button: one look for a body
                var look = new OrderEntry(TaskType.None, this) { Detail = RescueButton, GivenAs = TaskType.FindAndRescueIfTheresBeds };
                if (!job.Queued && OrderRefusal.Line(cold, look.GivenAs) is null) EndRest(world, slot, cold);
                PlayerOrders.Give(world, slot, look, job.Queued);
            }
        }
    }

    /// <summary>
    /// The Rescue button's order takes the place of the bed order a sleeper lies on (the giver empties the queue first), so the sleeper's rest ends
    /// with it and it gets up (<see cref="Locks.BedSystem"/> takes a character off the Sleep task out of its bed), a body to rescue or not. Left
    /// lying, it could lift nobody (state 26, <see cref="CanCarry"/>), so the order waited blocked on the very bed it had replaced and the squad
    /// stayed in bed (#2526). One out cold stays in, and an animal has no row out of a bed (<see cref="Locks.BedSystem.CanLeave"/>).
    /// </summary>
    static void EndRest(World world, int slot, CharacterCold cold)
    {
        if (!Locks.BedSystem.CanLeave(world, cold)) return;

        if (world.Characters.Next[slot].Task == (byte)CharacterTask.Sleep) TaskStart.End(world, slot, TaskEnd.Stopped);
    }

    /// <summary>
    /// The save kind of an order: Saved: the Open Inventory loot is kind 1; the Rescue button's look (row None) is not saved.
    /// </summary>
    int IOrderOwner.SaveKind(OrderEntry order) => order.Detail is null ? 0 : order.Detail == OpenInventory ? 1 : -1;
    /// <inheritdoc/>
    object? IOrderOwner.LoadDetail(World world, CharacterId self, TaskType row, int kind, CharacterId target) => kind == 1 ? OpenInventory : null;

    /// <summary>
    /// Whether <paramref name="body"/> can be taken by <paramref name="carrier"/>'s lift order (a kidnap's sleeper too; a snatch from another
    /// carrier and a standing friend, <see cref="AwakeFriend"/>, only by the order 225). An order that has been tried goes on when an NPC gets up
    /// (<see cref="AwakeNpc"/>).
    /// </summary>
    static bool LiftOf(World world, OrderEntry lift, int carrier, int body)
    {
        var bc = world.Characters.Cold(body)!;
        if (lift.Detail == AdminPickUp && AdminLiftable(bc)) return true;
        if (lift.Detail == ConsentedPickUp && ConsentLiftable(world, bc, world.Characters.Cold(carrier)!)) return true;
        if (NeedsConsent(world, carrier, body)) return false;

        bool kidnap = lift.Row == TaskType.KidnapOrder;
        if (CanBeLifted(world, bc, world.Characters.Cold(carrier)!) || kidnap && CanBeKidnapped(world.Characters, body)) return true;

        return !kidnap && (Snatchable(bc) || world.Characters.Cold(carrier) is { IsPlayer: true }
            && (AwakeFriend(world, carrier, body) || NpcInBed(bc) || lift.Tried && AwakeNpc(bc)));
    }

    /// <summary>
    /// The carry orders' checks: the target must still fit the verb (else the order leaves the queue); the character must be able to lift
    /// (<see cref="CanCarry"/>, ordered: a fight ends with the order's task), loot (awake, an inventory, not carried), knock out
    /// (<see cref="CanKnockOut"/>) or put down (awake); the Rescue button needs a rescuer (not fleeing, able to lift, not on Hold) and a free bed.
    /// Opening an inventory opens the loot window for whoever runs it (<c>Task_Loot_Order</c>'s start, <c>FUN_140354dc0</c>, opens it with no
    /// faction test, <b>Verified</b>).
    /// </summary>
    OrderCheck IOrderOwner.CanRun(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (order.Detail == RescueButton)
        {
            if (cold.Fleeing || !CanCarry(world, cold, TaskType.FindAndRescueIfTheresBeds, ordered: true) || !Rescuing(cold))
                return OrderCheck.Blocked();

            // The one-shot order has no bed to take anyone to: said, not dropped silently (engine choice; the job just waits with desire 0).
            return !HasRescueBed(world, slot, out _)
                ? OrderCheck.Blocked(Loc.Tr("No free bed to take anyone to."))
                : OrderCheck.Run;
        }
        if (order.Row == TaskType.PutDownObject)
        {
            if (cold.Carrying.IsNone) return OrderCheck.Gone;
            return cold.Medical is { Incapacitated: false } ? OrderCheck.Run : OrderCheck.Blocked();
        }
        if (order.Row == TaskType.LootAnimalsJob) return ForageEntryCheck(world, slot, cold);
        if (order.Row == TaskType.FindWeapon) return FindWeaponCheck(world, slot, cold);
        if (!table.TryResolveNext(order.Target, out int target) || target == slot) return OrderCheck.Gone;
        var tc = table.Cold(target)!;
        switch (order.Row)
        {
            case TaskType.LiftPersonPlayerOrder or TaskType.KidnapOrder:
                if (!LiftOf(world, order, slot, target)) return OrderCheck.Gone;
                return CanCarryOrdered(world, cold, order.Row) && cold.Carrying != order.Target ? OrderCheck.Run : OrderCheck.Blocked();
            case TaskType.LootTarget:
                // Opening an inventory opens the loot window (OpenWindow).
                bool opens = order.Detail == OpenInventory ? Openable(world, target, table.IdOf(slot)) : Lootable(world, slot, target);
                if (!opens) return OrderCheck.Gone;
                return cold is { Medical.Incapacitated: false, Inventory: not null } && cold.CarriedBy.IsNone ? OrderCheck.Run : OrderCheck.Blocked();
            case TaskType.StealthKnockout:
                if (!CanBeKnockedOut(tc)) return OrderCheck.Gone;
                return CanRunKnockOut(cold) ? OrderCheck.Run : OrderCheck.Blocked();
        }
        return OrderCheck.Gone;
    }

    /// <inheritdoc/>
    void IOrderOwner.Start(World world, int slot, OrderEntry order)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (order.Detail == RescueButton)
        {
            if (HasRescueBed(world, slot, out int patient) && patient >= 0)
            {
                Start(world, slot, CharacterTask.PickUp, TaskType.FindAndRescueIfTheresBeds, TaskSource.Order, table.IdOf(patient),
                    TaskStart.Standing(cold, (CharacterTask)table.Next[slot].Task));
            }

            return;
        }
        switch (order.Row)
        {
            case TaskType.FindWeapon:
                StartFindWeapon(world, slot, cold);
                break;
            case TaskType.PutDownObject:
                BeginPutDown(world, slot, TaskSource.Order);
                break;
            case TaskType.LiftPersonPlayerOrder or TaskType.KidnapOrder when cold.InSomething == Locks.HeldState.Bed:
                world.SystemOf<CombatSystem>()?.BodyOrders.OutOfBedFirst(world, slot);
                break;
            case TaskType.LiftPersonPlayerOrder or TaskType.KidnapOrder:
                if (Start(world, slot, CharacterTask.PickUp, order.Row, TaskSource.Order, order.Target, CharacterTask.Idle))
                {
                    cold.Kidnapping = order.Row == TaskType.KidnapOrder;
                    cold.ConsentedLift = order.Detail == ConsentedPickUp;
                    cold.Snatching = !cold.Kidnapping && !cold.ConsentedLift;
                    cold.AdminLift = order.Detail == AdminPickUp;
                }
                break;
            case TaskType.LootTarget when order.Detail == OpenInventory:
                var walks = world.Players.Seat(order.Seat) ?? world.Players.SeatOrFirst(cold);
                if (Start(world, slot, CharacterTask.Loot, TaskType.LootTarget, TaskSource.Order, order.Target, CharacterTask.Idle))
                    (cold.LootFlags, cold.LootSeat) = (LootStart.OpensWindow, walks.Id);
                (walks.OpenLoot, walks.OpeningLoot, walks.LootWalker) = (CharacterId.None, order.Target, table.IdOf(slot));
                OpenAtBody(world, slot);
                break;
            case TaskType.LootTarget:
                ForgetLootWalk(world, table.IdOf(slot));
                Start(world, slot, CharacterTask.Loot, TaskType.LootTarget, TaskSource.Order, order.Target, CharacterTask.Idle);
                break;
            case TaskType.LootAnimalsJob:
                StartForageEntry(world, slot, cold);
                break;
            case TaskType.StealthKnockout:
                Start(world, slot, CharacterTask.StealthKo, TaskType.StealthKnockout, TaskSource.Order, order.Target, CharacterTask.Idle);
                if (table.Cold(slot) is { } sneaker)
                {
                    Orders.SneakOn(sneaker);   // not in stealth mode: set sneaking (FUN_140345eb0)
                    sneaker.PathFailed = false;   // a failure from before is not this walk's
                }
                break;
        }
    }

    /// <summary>
    /// The lift rows whose task carries the snatch byte (<c>FUN_14032ebd0</c>): 213 Lifting/Snatching and 240 Capture Target (225, the player's
    /// order, sets it where the order starts).
    /// </summary>
    static bool SnatchRow(TaskType? row) => row is TaskType.LiftPersonSnatchingAllowed or TaskType.LiftPersonSnatchingAllowedInTownOnly;
    #endregion

    #region Tasks

    /// <summary>
    /// Starts a pick-up of <paramref name="body"/> by the character in <paramref name="carrier"/> (serial phases; the arrest and kidnap systems'
    /// lift), going back to <paramref name="resume"/> afterwards: false when it cannot carry or the body cannot be lifted. A corpse in a cage the
    /// carrier may lift out of (<see cref="InOpenCage(World, CharacterCold, CharacterCold?)"/>) is taken too, so corpse disposal can empty a cage
    /// or peeler. With <paramref name="kidnap"/> a sleeper may be taken too (<see cref="CanBeKidnapped"/>): the lift is then a kidnap, which rolls
    /// on arrival. A job's lift (<paramref name="source"/> <see cref="TaskSource.Job"/>, a carrying errand) names its <paramref name="job"/> and
    /// <paramref name="row"/>.
    /// </summary>
    public bool BeginPickUp(World world, int carrier, CharacterId body, CharacterTask resume = CharacterTask.Idle, bool kidnap = false,
        TaskSource source = TaskSource.Npc, int job = -1, TaskType? row = null)
    {
        var table = world.Characters;
        var lift = kidnap ? TaskType.KidnapOrder : TaskType.LiftPersonPlayerOrder;
        if (!table.TryResolveNext(body, out int b) || b == carrier || table.Cold(carrier) is not { } c || table.Cold(b) is not { } bodyCold
            || !CanCarry(world, c, lift) || NeedsConsent(world, carrier, b))
            return false;

        bool snatch = SnatchRow(row);
        bool downOrSnatch = CanBeLifted(bodyCold) || snatch && Snatchable(bodyCold);
        bool fromCage = bodyCold.Medical is { Dead: true } && InOpenCage(world, bodyCold, c) is not null;
        if (!downOrSnatch && !fromCage && !(kidnap && CanBeKidnapped(table, b))) return false;
        if (!Start(world, carrier, CharacterTask.PickUp, row ?? lift, source, body, resume, job)) return false;

        c.Kidnapping = !downOrSnatch && !fromCage;
        c.Snatching = snatch;
        return true;
    }

    /// <summary>
    /// Starts the put-down (row 69) of the body the character in <paramref name="slot"/> carries (the order 'Put Down', the carrying jobs' and town
    /// duties' drop; serial phases): false when it carries nothing or cannot act, or is putting down already.
    /// </summary>
    public bool BeginPutDown(World world, int slot, TaskSource source = TaskSource.Npc)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { Carrying.IsNone: false, Medical.Incapacitated: false } cold
            || table.Next[slot].Task == (byte)CharacterTask.PutDown)
            return false;
        return Start(world, slot, CharacterTask.PutDown, TaskType.PutDownObject, source, cold.Carrying, CharacterTask.Idle);
    }

    /// <summary>
    /// The put-down's start: the carrier stands and plays the lift clip backwards.
    /// </summary>
    static void PutDownStart(CharacterTable table, int slot)
    {
        var cold = table.Cold(slot)!;
        TaskStart.Stand(table, slot);
        table.SetTask(slot, CharacterTask.PutDown);
        table.Next[slot].TaskTime = 0;
        cold.CarryTarget = cold.Carrying;
        cold.LiftTime = 0;
    }

    /// <summary>
    /// A hit outside a fight ended the character's task (<c>Character::_startStumble</c>, docs/game/combat.md "Stagger outside a fight"). The
    /// put-down's end handler (<c>FUN_1403509f0</c>, <b>Verified</b>) always releases the body (and knocks it out again when the carrier does not
    /// regard it as friendly), so a put-down cut off by a hit is finished at once, not started over; a lift already past its attach point (the link
    /// is made in the task's update at 0.4 of the clip) keeps the body. Serial phases.
    /// </summary>
    public void Interrupted(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } cold) return;
        byte task = table.Next[slot].Task;
        if (task == (byte)CharacterTask.PutDown && !cold.Carrying.IsNone && table.TryResolveNext(cold.Carrying, out int body))
        {
            Unlink(world, slot, body, drop: false);
            End(world, slot);
        }
        else if (task == (byte)CharacterTask.PickUp && !cold.Carrying.IsNone && cold.Carrying == cold.CarryTarget) End(world, slot);
    }

    /// <summary>
    /// Whether the lifter in <paramref name="slot"/>, still walking to its body, holds the answer that no path gets it there: none found, a walk
    /// given up blocked past the limit, or one whose navmesh part ends out of reach of the spot it walks to and goes on provisionally (the
    /// walkability's answer for a goal it cannot reach, docs/game/pathfinding.md "Own builder"). False while a request is on its way or the path is
    /// for an older spot.
    /// </summary>
    internal bool LiftWalkFails(World world, int slot)
    {
        var table = world.Characters;
        bool walks = table.Next[slot].Task == (byte)CharacterTask.PickUp && table.Cold(slot)!.LiftTime < 0;
        if (!walks || !table.TryResolveNext(table.Cold(slot)!.CarryTarget, out int t)) return false;

        // The walk ends stopped, where the reach is doubled (ArrivalReach).
        return WalkFails(world, slot, ReachOf(world, table.Cold(t)!, stopped: true));
    }

    /// <summary>
    /// Whether the looter in <paramref name="slot"/>, out of reach of its body, holds the answer that no path gets it there (as
    /// <see cref="LiftWalkFails"/>, with the loot's reach).
    /// </summary>
    internal bool LootWalkFails(World world, int slot)
    {
        var table = world.Characters;
        if (table.Next[slot].Task != (byte)CharacterTask.Loot || !table.TryResolveNext(table.Cold(slot)!.CarryTarget, out int t)) return false;

        float reach = LootReach(world, slot, t);
        return !InReach(world, table.Next[slot], table.Next[t], reach) && WalkFails(world, slot, LootReach(world, slot, t, stopped: true));
    }

    /// <summary>
    /// The walk to the body has no path for good: none found, or one whose navmesh part ends farther than <paramref name="reach"/> (the reach of a
    /// walker stopped there, <see cref="ArrivalReach"/>) from the spot it walks to; false while a request is on its way.
    /// </summary>
    bool WalkFails(World world, int slot, float reach)
    {
        ref readonly var n = ref world.Characters.Next[slot];
        var cold = world.Characters.Cold(slot)!;
        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0) return false;
        if (cold.PathFailed) return true;

        bool provisional = (n.Flags & (ushort)MoveFlags.HasPath) != 0 && cold.PathExact < cold.Path.Length;
        if (!provisional) return false;

        var end = MovementSystem.PathEnd(cold, n);
        return Vector2.Distance(new Vector2(end.X, end.Z), n.Goal) > reach;
    }

    /// <summary>
    /// Lets go of the carried body where the carrier stands, without the put-down knock-out (serial phases; the arrest system's put-in-cage, the
    /// carry-out's end). False when it carries nothing.
    /// </summary>
    public bool LetGo(World world, int carrier)
    {
        var table = world.Characters;
        if (table.Cold(carrier) is not { Carrying.IsNone: false } c || !table.TryResolveNext(c.Carrying, out int b)) return false;
        Unlink(world, carrier, b, drop: true);
        return true;
    }

    /// <summary>
    /// The slot among <paramref name="ids"/> that <paramref name="accept"/> takes and is nearest the target (ties: the first listed).
    /// </summary>
    static int? Nearest(CharacterTable table, IReadOnlyList<CharacterId> ids, int target, Func<int, bool> accept)
    {
        int? best = null;
        float bestD = float.MaxValue;
        foreach (var id in ids)
        {
            if (!table.TryResolveNext(id, out int s) || !accept(s)) continue;
            float d = Gap(table.Next[s], table.Next[target]);
            if (d < bestD)
            {
                best = s;
                bestD = d;
            }
        }
        return best;
    }

    /// <summary>
    /// Starts a pick-up, a loot or a stealth knock-out of <paramref name="target"/> as row <paramref name="row"/> through
    /// <see cref="TaskStart.Start"/>: false when the row is not the character's.
    /// </summary>
    internal static bool Start(World world, int slot, CharacterTask task, TaskType row, TaskSource source, CharacterId target, CharacterTask resume,
        int job = -1) =>
        TaskStart.Start(world, slot, new TaskRequest(task, row, source) { Target = target, Resume = resume, Job = job }) == StartResult.Started;

    /// <summary>
    /// Registers this system as the handler of the pick-up, put-down, loot and stealth knock-out tasks.
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        tasks.Register(CharacterTask.PickUp, this);
        tasks.Register(CharacterTask.PutDown, this);
        tasks.Register(CharacterTask.Loot, this);
        tasks.Register(CharacterTask.StealthKo, this);
    }

    /// <summary>
    /// Counts the starts and ends of pick-ups, put-downs, loots and knock-outs, which change the bodies being lifted or looted (<see cref="Lifting"/>):
    /// a server's decision look keeps its round answers only while it stands (<see cref="CarryJobs"/>, <see cref="Locks.BedSystem"/>'s put-in job).
    /// </summary>
    internal int ClaimChanges { get; private set; }

    /// <inheritdoc/>
    void ITaskHandler.Start(World world, int slot, in TaskRequest request)
    {
        ClaimChanges++;
        if (request.Task == CharacterTask.PutDown) PutDownStart(world.Characters, slot);
        else Approach(world, slot, request.Target, request.Task);
    }

    /// <summary>
    /// A pick-up, put-down, loot or knock-out that ends lets go of its target (a body already on the shoulder stays there; the task it goes back to
    /// is the new start's, or its provenance's when it ends by itself). One that another task replaces or the Stop order ends also drops its kidnap,
    /// snatch and foraging marks; one that ends by itself keeps them for its system.
    /// </summary>
    void ITaskHandler.End(World world, int slot, CharacterTask task, TaskEnd reason)
    {
        ClaimChanges++;
        var cold = world.Characters.Cold(slot)!;
        // the put-down's end handler always releases the body (FUN_1403509f0)
        if (task == CharacterTask.PutDown && world.Characters.TryResolveNext(cold.Carrying, out int body))
            Unlink(world, slot, body, drop: false);
        if (task == CharacterTask.Loot) CloseHeldWindow(world, slot, cold);
        cold.CarryTarget = CharacterId.None;
        cold.LiftTime = -1;
        cold.LootFlags = LootStart.None;
        cold.AdminLift = false;
        cold.ConsentedLift = false;
        if (reason == TaskEnd.Done) return;
        cold.Kidnapping = false;
        cold.Snatching = false;
        cold.Foraging = false;
    }

    /// <summary>
    /// The act-out's start of a pick-up, a loot or a stealth knock-out (serial phases): the character stands, then walks to the target. A lifter
    /// already in reach has no walk, so its plan has no row 67 Running and its mover keeps its mode (docs/game/pathfinding.md "Force speed").
    /// </summary>
    static void Approach(World world, int slot, CharacterId target, CharacterTask task)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        ref var n = ref table.Next[slot];
        TaskStart.Stand(table, slot);
        table.SetTask(slot, task);
        if (task != CharacterTask.PickUp) n.Mode = ApproachMode(cold, lifting: false);   // a lift's run begins with its walk (Schedule)
        n.TaskTime = 0;
        cold.CarryTarget = target;
        cold.LiftTime = -1;
        cold.PathFailed = false;   // a failure from before is not this walk's (LiftWalkFails, LootWalkFails)
        cold.Kidnapping = false;
        cold.Snatching = false;
        cold.AdminLift = false;
        cold.ConsentedLift = false;
        cold.Foraging = false;
        cold.LootFlags = LootStart.None;
    }

    /// <summary>
    /// The mode of the walk to the body: a lift's plan runs there (row 67 Running, the lift rows need state 46), a loot's moves there (row 1
    /// Moving, state 1; docs/game/pathfinding.md "Running after a moving target").
    /// </summary>
    static byte ApproachMode(CharacterCold cold, bool lifting) =>
        lifting ? MoveStart.Start(cold, MoveStart.Running) : MoveStart.Start(cold);

    /// <summary>
    /// Ends a pick-up, put-down, loot or knock-out by itself (serial phases; <see cref="TaskEnd.Done"/>): back to the task before it.
    /// </summary>
    static void End(World world, int slot)
    {
        if (world.Characters.Next[slot].Task is (byte)CharacterTask.PickUp or (byte)CharacterTask.PutDown
            or (byte)CharacterTask.Loot or (byte)CharacterTask.StealthKo)
        {
            TaskStart.End(world, slot, TaskEnd.Done);
            return;
        }
        var cold = world.Characters.Cold(slot)!;
        cold.CarryTarget = CharacterId.None;
        cold.LiftTime = -1;
        cold.LootFlags = LootStart.None;
    }
    #endregion

    #region Schedule

    /// <summary>
    /// The approach step of the lifts and loots (and the stealth knock-outs' start): a carrier or looter that can no longer do it ends its task, one
    /// in reach stops walking (a lift starts its clip), one out of reach asks for a path to the body's floor again when its goal is stale.
    /// </summary>
    public void Schedule(World world)
    {
        ScheduleKnockOuts(world);
        var table = world.Characters;
        var next = table.Next;
        float dt = world.TickSeconds;
        foreach (int i in table.TaskSlots(CharacterTask.PickUp, CharacterTask.Loot))
        {
            ref var n = ref next[i];
            if (!n.Alive || n.Task is not ((byte)CharacterTask.PickUp or (byte)CharacterTask.Loot)) continue;
            var cold = table.Cold(i)!;
            bool lifting = n.Task == (byte)CharacterTask.PickUp;
            if (cold.Medical is not { Incapacitated: false } || cold.InCombat || !table.TryResolveNext(cold.CarryTarget, out int t)
                || (lifting
                    ? cold.LiftTime < 0 && !(CanCarry(world, cold, cold.Kidnapping ? TaskType.KidnapOrder : TaskType.LiftPersonPlayerOrder)
                        && (Liftable(world, i, t) || cold.Kidnapping && CanBeKidnapped(table, t)))
                    : !(OpensOrHolds(world, i, cold) ? Openable(world, t, table.IdOf(i)) : Lootable(world, i, t))))
            {
                if (!(lifting && cold.LiftTime >= 0)) End(world, i);   // a lift under way is finished or broken off in SlowWorld
                continue;
            }
            const ushort path = (ushort)MoveFlags.AnyPath;
            if (InReach(world, next[i], next[t], lifting ? ArrivalReach(world, next[i], table.Cold(t)!) : LootReach(world, i, t)))
            {
                if ((n.Flags & path) != 0)
                {
                    n.Flags = (ushort)(n.Flags & ~path);
                    n.PathCursor = 0;
                    cold.PathRequest = 0;
                }
                n.TaskTime = 0;
                if (lifting && cold.LiftTime < 0) cold.LiftTime = 0;   // in reach: the lift clip starts
                continue;
            }
            if (lifting && cold.LiftTime >= 0) continue;   // lifting: it does not walk after the body
            n.TaskTime -= dt;
            bool asking = (n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0;
            if (asking || n.TaskTime > 0) continue;

            // The body's floor: one downstairs is walked to down the stairs, not to the floor above it; one on furniture from the floor beside it.
            var spot = MovementSystem.FloorApproach(world, next[t].Position);
            var goal = new Vector2(spot.X, spot.Z);
            bool stale = (n.Flags & (ushort)MoveFlags.HasPath) == 0
                || Vector2.DistanceSquared(goal, n.Goal) > PursuitSystem.RepathDistance * PursuitSystem.RepathDistance;
            if (!stale) continue;

            n.Goal = goal;
            (cold.GoalHeight, cold.GoalHeightAt) = (spot.Y, goal);
            n.Mode = ApproachMode(cold, lifting);
            n.Flags |= (ushort)MoveFlags.NeedPath;
            n.TaskTime = PursuitSystem.RepathSeconds;
        }
    }
    #endregion

    #region Lifting and links

    /// <summary>
    /// How often the saved carries still waiting for their partner are looked at (engine choice; the original checks its deferred link every
    /// frame, FUN_140797ec0).
    /// </summary>
    const int RestoreEveryTicks = 20;

    /// <summary>
    /// Reused buffer of the links <see cref="BreakCarryChains"/> drops to unchain a tangled carry graph, filled only when a chain or cycle is
    /// found so the per-tick pass allocates nothing on ordinary carries.
    /// </summary>
    readonly List<(int Carrier, int Body)> _carryBreaks = [];

    /// <summary>
    /// Reused buffer of the saved carry candidates <see cref="RestoreSavedLinks"/> gathered before linking them in handle order.
    /// </summary>
    readonly List<(int Carrier, int Body, Meitou.Data.Save.Hand CarrierHandle, Meitou.Data.Save.Hand BodyHandle)> _relinkCandidates = [];

    /// <summary>
    /// Order of saved carry candidates by save handles, never by slot (<see cref="CompareRelinkCandidates"/>).
    /// </summary>
    static readonly Comparison<(int Carrier, int Body, Meitou.Data.Save.Hand CarrierHandle, Meitou.Data.Save.Hand BodyHandle)> RelinkCandidateOrder =
        CompareRelinkCandidates;

    /// <summary>
    /// The serial carry step: each stepping character's lift, put-down, loot or stealth knock-out runs, then the saved links are restored every
    /// <see cref="RestoreEveryTicks"/> ticks, the loot window and the links are kept, the looting and arming goals' act-outs that ended are done, and
    /// the automatic rescue and the looting and arming finders' look run on their beat.
    /// </summary>
    public void SlowWorld(World world)
    {
        StepTasks(world);
        if (world.Beat(RestoreEveryTicks, TickPhases.CarryRestore)) RestoreLinks(world);
        LootWindow(world);
        KeepLinks(world);
        _lootGoals.Step(world, this);
        _rescueGoals.Step(world, this);
        if (Settings.AutoEveryTicks <= 0) return;

        int every = world.Every(Settings.AutoEveryTicks);
        if (world.Beat(every, TickPhases.RescueLook)) _rescueGoals.Look(world, this);
        _lootGoals.Look(world, this, every);   // each character on its slot's turn
    }

    /// <summary>
    /// PickUp through StealthKo are consecutive task bytes. Search the live column again after each action so a changed later task takes effect.
    /// </summary>
    void StepTasks(World world)
    {
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            int offset = table.NextTaskColumn[i..].IndexOfAnyInRange((byte)CharacterTask.PickUp, (byte)CharacterTask.StealthKo);
            if (offset < 0) break;

            i += offset;
            if (!world.Steps(i)) continue;

            float dt = world.StepSeconds(i);   // a far character's step covers the ticks since its last (the far cadence)
            switch ((CharacterTask)table.Next[i].Task)
            {
                case CharacterTask.PickUp:
                    Lift(world, table, i, dt);
                    break;
                case CharacterTask.PutDown:
                    PutDown(world, i, dt);
                    break;
                case CharacterTask.Loot:
                    Loot(world, table, i, dt);
                    break;
                case CharacterTask.StealthKo:
                    Swing(world, table, i, dt);
                    break;
            }
        }
    }

    /// <summary>
    /// The carries a save held (<see cref="Saving.SavedCharacterLink.CarryPartner"/>; docs/formats/save.md "Carry links"): a carrier whose partner is
    /// now in the world takes it up again at once, without the lift (the link needs a carrier that is not carried and carries nothing, and a body not
    /// carried; a body in a bed or cage is let go of). One waits while its partner is not loaded (the original's deferred link,
    /// <c>FUN_140797ec0</c>); either one dead or gone drops the link. Then the links of squads that left the world in a carry
    /// (<see cref="DropForUnload"/>).
    /// </summary>
    void RestoreLinks(World world)
    {
        RestoreSavedLinks(world);
        RestoreUnloadLinks(world);
    }

    /// <summary>
    /// The <see cref="CharacterTable.Spawns"/> and <see cref="OfflineProtection.Changes"/> at the last <see cref="RestoreSavedLinks"/>: a link opens
    /// and its partner arrives only with a spawn or with a player who comes back.
    /// </summary>
    (long Spawns, long Offline) _savedLinksChecked = (-1, -1);

    /// <summary>
    /// The characters whose saved carry link waited for its partner at the last <see cref="RestoreSavedLinks"/>, with their slots.
    /// </summary>
    readonly List<(int Slot, CharacterCold Cold)> _waitingLinks = [];

    /// <summary>
    /// The carries a save held (see <see cref="RestoreLinks"/>), linked from either side with the roles the side's <c>carrying</c> bool names (the
    /// reader <c>FUN_140627b30</c>, <b>Verified</b>): an NPC body whose carrier's record no longer holds the link (its squad unloaded first) is taken
    /// up again by it. Neither a player squad nor a squad carrying a player character unloads (<c>FUN_1404febd0</c>, <b>Verified</b>), so a link
    /// involving a player-faction character must be mutual; a one-sided link on a player character is stale and dropped instead of teleporting it
    /// (#1300).
    /// </summary>
    internal void RestoreSavedLinks(World world)
    {
        var table = world.Characters;
        var arrivals = (table.Spawns, world.Offline.Changes);
        if (_savedLinksChecked == arrivals)
        {
            DropCarriedLinks(table);
            return;
        }

        var next = table.Next;
        Dictionary<(int C, int I), int>? bySave = null;
        _waitingLinks.Clear();
        _relinkCandidates.Clear();
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!next[i].Alive || table.Cold(i) is not { Save: { CarryPartner.IsNull: false } link } cold) continue;

            if (DropIfCarried(cold)) continue;

            if (bySave is null)
            {
                bySave = [];
                for (int s = 0; s < table.HighWater; s++)
                    if (next[s].Alive && table.Cold(s)?.Save is { } other) bySave[(other.Source.Handle.C, other.Source.Handle.I)] = s;
            }

            var hand = link.CarryPartner;
            if (!bySave.TryGetValue((hand.C, hand.I), out int b) || b == i)
            {
                _waitingLinks.Add((i, cold));
                continue;
            }

            var partnerCold = table.Cold(b)!;
            var partnerSave = partnerCold.Save!;
            link.CarryPartner = Meitou.Data.Save.Hand.Null;
            if (!SameCharacterHandle(hand, partnerSave.Source.Handle)) continue;

            bool mutual = SameCharacterHandle(partnerSave.CarryPartner, link.Source.Handle) && partnerSave.CarryIsCarrier != link.CarryIsCarrier;
            var (carrier, body) = link.CarryIsCarrier ? (i, b) : (b, i);
            if (mutual) partnerSave.CarryPartner = Meitou.Data.Save.Hand.Null;
            else if (world.Players.Includes(cold) || world.Players.Includes(partnerCold)) continue;
            else if (SameCharacterHandle(partnerSave.CarryPartner, link.Source.Handle)) partnerSave.CarryPartner = Meitou.Data.Save.Hand.Null;

            var carrierHandle = link.CarryIsCarrier ? link.Source.Handle : partnerSave.Source.Handle;
            var bodyHandle = link.CarryIsCarrier ? partnerSave.Source.Handle : link.Source.Handle;
            _relinkCandidates.Add((carrier, body, carrierHandle, bodyHandle));
        }

        RelinkCandidates(world);
        _savedLinksChecked = arrivals;
    }

    /// <summary>
    /// The look between arrivals, when no waiting partner can have arrived: only the bodies carried meanwhile lose their link.
    /// </summary>
    void DropCarriedLinks(CharacterTable table)
    {
        foreach (var (slot, cold) in _waitingLinks)
        {
            if (table.Next[slot].Alive && table.Cold(slot) == cold && cold.Save is { CarryPartner.IsNull: false }) DropIfCarried(cold);
        }
    }

    /// <summary>
    /// Drops the saved link of a body already carried again (its carrier's side linked it): it is done. Whether it was.
    /// </summary>
    static bool DropIfCarried(CharacterCold cold)
    {
        if (cold.Save is not { CarryIsCarrier: false } link || cold.CarriedBy.IsNone) return false;

        link.CarryPartner = Meitou.Data.Save.Hand.Null;
        return true;
    }

    /// <summary>
    /// Whether two character save handles name the same saved character (both non-null, matching container, container serial, slot and serial).
    /// </summary>
    static bool SameCharacterHandle(Meitou.Data.Save.Hand a, Meitou.Data.Save.Hand b) =>
        !a.IsNull && !b.IsNull && a.C == b.C && a.Cs == b.Cs && a.I == b.I && a.S == b.S;

    /// <summary>
    /// The links a squad kept when it left the world carrying or carried (<see cref="CharacterCold.CarryRelink"/>): once the partner is in the
    /// world again the carrier takes it up, from either side (the reader <c>FUN_140627b30</c> links with the roles its <c>carrying</c> bool names,
    /// <b>Verified</b>); a partner not in the world is waited for (<c>FUN_140797ec0</c> has no give-up). A one-sided link involving a player-faction
    /// character is dropped (as in <see cref="RestoreSavedLinks"/>).
    /// </summary>
    void RestoreUnloadLinks(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        Dictionary<CharacterCold, int>? byCold = null;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!next[i].Alive || table.Cold(i) is not { CarryRelink: { } partner } cold) continue;

            if (byCold is null)
            {
                byCold = new(ReferenceEqualityComparer.Instance);
                for (int s = 0; s < table.HighWater; s++)
                    if (next[s].Alive && table.Cold(s) is { } other) byCold[other] = s;
            }

            if (!byCold.TryGetValue(partner, out int p) || p == i) continue;

            bool mutual = ReferenceEquals(partner.CarryRelink, cold) && partner.CarryRelinkIsCarrier != cold.CarryRelinkIsCarrier;
            var (carrier, body) = cold.CarryRelinkIsCarrier ? (i, p) : (p, i);
            cold.CarryRelink = null;
            if (mutual) partner.CarryRelink = null;
            else if (world.Players.Includes(cold) || world.Players.Includes(partner)) continue;
            else if (ReferenceEquals(partner.CarryRelink, cold)) partner.CarryRelink = null;

            Relink(world, carrier, body);
        }
    }

    /// <summary>
    /// A kept link made again (<c>FUN_1405cff90</c> / <c>FUN_1405ced90</c>, <b>Verified</b>): only for two different characters where the carrier
    /// is not itself carried and carries nothing, and the body is not carried and carries nothing; no medical test; a held body is let go.
    /// </summary>
    internal void Relink(World world, int carrier, int body)
    {
        var table = world.Characters;
        var cold = table.Cold(carrier)!;
        var bc = table.Cold(body)!;
        if (carrier == body || !cold.Carrying.IsNone || !cold.CarriedBy.IsNone || !bc.CarriedBy.IsNone || !bc.Carrying.IsNone) return;

        world.Fixtures.ReleaseHeld(world, table.IdOf(body));
        Link(world, carrier, body);
    }

    /// <summary>
    /// Links the saved carries gathered by <see cref="RestoreSavedLinks"/> in a canonical order rather than slot order: candidates whose
    /// carrier no other candidate carries (the roots of legacy saved carry chains) link first, so a saved chain never keeps its middle link
    /// instead of its root; each candidate still passes <see cref="Relink"/>'s checks.
    /// </summary>
    void RelinkCandidates(World world)
    {
        if (_relinkCandidates.Count == 0) return;

        _relinkCandidates.Sort(RelinkCandidateOrder);
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var (carrier, body, _, _) in _relinkCandidates)
            {
                bool root = true;
                for (int k = 0; k < _relinkCandidates.Count; k++)
                    if (_relinkCandidates[k].Body == carrier)
                    {
                        root = false;
                        break;
                    }

                if (root == (pass == 0)) Relink(world, carrier, body);
            }
        }

        _relinkCandidates.Clear();
    }

    /// <summary>
    /// Order of two saved-link candidates by carrier save handle, then body save handle (<see cref="RelinkCandidateOrder"/>).
    /// </summary>
    static int CompareRelinkCandidates(
        (int Carrier, int Body, Meitou.Data.Save.Hand CarrierHandle, Meitou.Data.Save.Hand BodyHandle) a,
        (int Carrier, int Body, Meitou.Data.Save.Hand CarrierHandle, Meitou.Data.Save.Hand BodyHandle) b)
    {
        int c = CompareHandle(a.CarrierHandle, b.CarrierHandle);
        return c != 0 ? c : CompareHandle(a.BodyHandle, b.BodyHandle);
    }

    /// <summary>
    /// Order of two save handles by their five fields (distinct non-null character handles never compare equal).
    /// </summary>
    static int CompareHandle(Meitou.Data.Save.Hand a, Meitou.Data.Save.Hand b) =>
        (a.Type, a.C, a.Cs, a.I, a.S).CompareTo((b.Type, b.C, b.Cs, b.I, b.S));

    /// <summary>
    /// A member of a squad that leaves the world lets its carry go (<c>FUN_1404feed0</c> destroys every member of the unloading platoon, and the
    /// destroy <c>FUN_140799af0</c> runs the put-down unlink <c>FUN_1405ce1e0</c> on it, <b>Verified</b>): the partner is dropped where it is, a
    /// kidnap victim's carrier taken for its kidnapper as a put-down does (<see cref="LetKidnapVictimGo"/>). The platoon's record, written just
    /// before, keeps the link (<c>FUN_1404ff410</c>), so it is noted on the leaving one (<see cref="CharacterCold.CarryRelink"/>). Serial phase.
    /// </summary>
    internal void DropForUnload(World world, int slot)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (table.TryResolveNext(cold.Carrying, out int body))
        {
            (cold.CarryRelink, cold.CarryRelinkIsCarrier) = (table.Cold(body), true);
            Unlink(world, slot, body, drop: true);
        }
        else if (table.TryResolveNext(cold.CarriedBy, out int carrier))
        {
            (cold.CarryRelink, cold.CarryRelinkIsCarrier) = (table.Cold(carrier), false);
            Unlink(world, carrier, slot, drop: true);
        }
    }

    /// <summary>
    /// One tick of a lift: a kidnap rolls on arrival, the clip advances (at once in deep water), the body is attached at
    /// <see cref="CarrySettings.AttachAt"/> of the clip (out of a cage or bed, from another carrier), and the lift finishes at the clip's end.
    /// </summary>
    void Lift(World world, CharacterTable table, int i, float dt)
    {
        var cold = table.Cold(i)!;
        if (cold.LiftTime < 0) return;   // still walking
        float before = cold.LiftTime;
        bool attached = !cold.Carrying.IsNone && cold.Carrying == cold.CarryTarget;

        // An unfit lifter stops before any kidnap roll or link change: no crime, alarm, roll or knock-out on an invalid lift, and no kidnap left
        // marked on the task that ends here (its own Done end keeps those marks for the system that asked).
        if (!attached && (cold.Medical is { Incapacitated: true } || cold.Medical is { } m && !LeftArmUsable(m)
            || !cold.CarriedBy.IsNone || !cold.Carrying.IsNone))
        {
            cold.Kidnapping = false;
            End(world, i);
            return;
        }

        // A kidnap rolls on arrival (Task_Kidnapping's override of the lift): a miss ends the task.
        if (before == 0 && cold.Kidnapping)
        {
            cold.Kidnapping = false;
            if (!Kidnap(world, table, i))
            {
                End(world, i);
                return;
            }
        }

        // In deep water (water state 3) the lift plays no clip and reads its position as 1.0: it links and finishes at once (FUN_14034f990,
        // FUN_140354ff0).
        cold.LiftTime = MovementSystem.WaterStateAt(world.Walkability, table.Next[i].Position, cold) == 3 ? LiftSeconds : cold.LiftTime + dt;
        if (!attached && cold.LiftTime > CarrySettings.AttachAt * LiftSeconds)
        {
            // The body is attached once, at 0.4 of the clip. Re-check the target and ensure it is not the lifter itself or carried by another
            // carrier (unless this is a snatch); reach and fight state were the start's tests (FUN_140354ff0).
            if (!table.TryResolveNext(cold.CarryTarget, out int b) || b == i
                || table.Cold(b)!.CarriedBy is { IsNone: false } other && other != table.IdOf(i) && !cold.Snatching)
            {
                End(world, i);
                return;
            }

            var body = table.Cold(b)!;
            if (!ReleaseForLift(world, i, cold, body))
            {
                End(world, i);
                return;
            }

            // A snatch: the body's carrier lets go of it first (FUN_14034fbe0's unlink, as a drop: no put-down knock-out). Drop anything the lifted
            // body was carrying and clear any stale handle nothing resolves (or a one-sided pointer), so the attached body carries no one when Link
            // returns without disturbing an unrelated live carry.
            var bodyId = table.IdOf(b);
            if (table.TryResolveNext(body.CarriedBy, out int holder) && holder != b && table.Cold(holder)!.Carrying == bodyId)
                Unlink(world, holder, b, drop: true);
            else
            {
                body.CarriedBy = CharacterId.None;
                body.CarriedAwake = false;
                body.CarriedByConsent = false;
            }
            if (table.TryResolveNext(body.Carrying, out int carried) && carried != b && table.Cold(carried)!.CarriedBy == bodyId)
                Unlink(world, b, carried, drop: true);
            else body.Carrying = CharacterId.None;
            if (cold.ConsentedLift) body.CarriedByConsent = true;
            Link(world, i, b);
        }
        else if (!attached && before > CarrySettings.AttachAt * LiftSeconds)
        {
            // dropped again mid-lift
            End(world, i);
            return;
        }
        if (cold.LiftTime >= CarrySettings.DoneAt * LiftSeconds) End(world, i);
    }

    /// <summary>
    /// Releases <paramref name="body"/> from its cage or bed before attaching it to <paramref name="carrier"/>: an admin's lift
    /// (<see cref="CharacterCold.AdminLift"/>) frees it from any cage (locked too, without raising escape crimes); a regular lift asks
    /// <see cref="Locks.FixtureRegistry.LiftOut"/>. False when a locked cage blocks the lift.
    /// </summary>
    bool ReleaseForLift(World world, int carrier, CharacterCold cold, CharacterCold body)
    {
        if (cold.AdminLift)
        {
            if (body.InSomething == Locks.HeldState.Bed) world.Fixtures.LeaveBed(world, cold.CarryTarget);
            else if (body.IsImprisoned)
            {
                world.Fixtures.ReleaseHeld(world, cold.CarryTarget);
                world.Fixtures.NoteHeld(world, cold.CarryTarget, Locks.HeldCause.Lifted, world.Characters.IdOf(carrier));
            }

            return true;
        }

        // Out of an unlocked cage: no longer held there (and the crimes of lifting someone out of another faction's cage).
        if (body.IsImprisoned && !world.Fixtures.LiftOut(world, cold.CarryTarget, carrier, Crimes)) return false;

        // Out of a bed: the attach clears the state (carry-loot.md, Character +0x2f8).
        if (body.InSomething == Locks.HeldState.Bed) world.Fixtures.LeaveBed(world, cold.CarryTarget);
        return true;
    }

    /// <summary>
    /// One tick of a put-down: the clip runs backwards from its end and the body is let go below 0.2 of the way.
    /// </summary>
    void PutDown(World world, int i, float dt)
    {
        var table = world.Characters;
        var cold = table.Cold(i)!;
        if (cold.Carrying.IsNone || !table.TryResolveNext(cold.Carrying, out int b))
        {
            End(world, i);
            return;
        }
        cold.LiftTime += dt;

        // The clip runs backwards from its end; the body is let go when it is below 0.2 of the way.
        if (LiftSeconds - cold.LiftTime >= CarrySettings.ReleaseBelow * LiftSeconds) return;
        Unlink(world, i, b, drop: false, released: true);
        End(world, i);
    }

    /// <summary>
    /// Links a carrier and a body (serial). The body stops whatever it did and takes the carrier's place; an awake one (a crawler, a squad mate or
    /// friend, a consented player, a prisoner out of a cage, or an enemy taken up again after a load, <see cref="Relink"/>) leaves its fight and task
    /// through their handlers, or it goes on swinging at its carrier (#3588).
    /// </summary>
    void Link(World world, int carrier, int body)
    {
        var table = world.Characters;
        var c = table.Cold(carrier)!;
        var b = table.Cold(body)!;
        if (b.Medical is { Incapacitated: false })
        {
            TaskStart.End(world, body, TaskEnd.Stopped);
            if (RegardsBody(world, carrier, body) || c.ConsentedLift) b.CarriedAwake = true;
        }

        c.Carrying = table.IdOf(body);
        b.CarriedBy = table.IdOf(carrier);
        TaskStart.Stand(table, body);
        ref var n = ref table.Next[body];
        n.Velocity = Vector3.Zero;
        n.Position = table.Next[carrier].Position;
        n.Yaw = table.Next[carrier].Yaw;
        if (b.Animation is { } anim) anim.Action = -1;   // no falling or getting up while held
        PlayerOrders.Wipe(b);   // the carry-mode change wipes the body's orders, plan and goal (FUN_1405ce9c0 -> FUN_1405074a0), not its jobs
    }

    /// <summary>
    /// Ends a link (serial). <paramref name="drop"/>: the body falls where the carrier stands (the carrier went down, lost its arm or turned to
    /// fight); else it is set down beside the carrier and, when the carrier does not regard it as friendly, knocked out again
    /// (<see cref="MedicalState.PutDownKoSeconds"/>). <paramref name="released"/>: the put-down ran its course (its update's release,
    /// <c>FUN_1403504f0</c>), which also spares a chained slave of the carrier's faction (<c>FUN_14032e2a0</c>); a put-down cut short (its end
    /// handler, <c>FUN_1403509f0</c>) has no such test.
    /// </summary>
    void Unlink(World world, int carrier, int body, bool drop, bool released = false)
    {
        var table = world.Characters;
        var c = table.Cold(carrier)!;
        var b = table.Cold(body)!;
        LetKidnapVictimGo(world, carrier, body);
        bool consented = b.CarriedByConsent;
        c.Carrying = CharacterId.None;
        b.CarriedBy = CharacterId.None;
        b.CarriedAwake = false;
        b.CarriedByConsent = false;
        ref var bn = ref table.Next[body];
        ref readonly var cn = ref table.Next[carrier];
        bn.Velocity = Vector3.Zero;
        bn.Position = cn.Position;
        if (!drop)
        {
            // Beside the carrier, on its left (engine choice), when that ground is walkable.
            var side = new Vector2(StrictMathF.Cos(cn.Yaw), -StrictMathF.Sin(cn.Yaw)) * Settings.PutDownSide;
            float x = cn.Position.X + side.X, z = cn.Position.Z + side.Y;
            if (world.Walkability.IsWalkable(x, z, cn.Position.Y))
                bn.Position = new Vector3(x, world.Walkability.GroundHeight(x, z, cn.Position.Y), z);
            if (!consented && !RegardsBody(world, carrier, body) && !(released && FirstAid.FirstAidSystem.OwnedChained(c, b)))
                KnockOutHeld(world, c, b);
        }
    }

    /// <summary>
    /// Goal 169's chained and enemy test (<c>FUN_1405a0710</c>, <b>Verified</b>: 1.0 when the body is chained, <c>+0x320</c>, or the carrier does not
    /// regard it as an enemy, its slot 125 with the disguise flag set; <see cref="PutDownGoals"/>): so only an unchained enemy stays on the shoulder.
    /// </summary>
    internal bool WakesIntoPutDown(World world, int c, CharacterCold carrier, int b, CharacterCold body)
    {
        if (Locks.LockSystem.WornShackles(body) is not null) return true;

        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        return Relations is null || !CharacterFacts.RegardsEnemy(world, memory, Relations, c, carrier, b, body, disguise: true);
    }

    /// <summary>
    /// The put-down KO of a body its carrier does not regard as friendly (nothing for the dead).
    /// </summary>
    void KnockOutHeld(World world, CharacterCold carrier, CharacterCold body)
    {
        if (body.Medical is not { Dead: false } medical || body.Race is not { } race) return;
        var ctx = new MedicalContext(Constants, _bodyOptions, race)
        {
            Toughness = body.Stats?.ScaledToughness ?? 0,
            Strength = body.Stats?.Strength ?? 50,
            HasStats = body.Stats is not null,
            MaxKoSeconds = world.MaxKoSeconds,
        };
        medical.KnockOut(medical.PutDownKoSeconds(ctx, MedicalState.PutDownKoFactor(carrier.Stats?[StatsEnumerated.Assassination] ?? 0)));
    }

    /// <summary>
    /// The links every tick (serial, after the body tick): broken and stale pointers cleared first, chains and cycles unchained when any exist,
    /// then ordinary carries dropped for a down or armless carrier, woken and held at their carrier.
    /// </summary>
    void KeepLinks(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int i in table.Slots(ColdColumn.Carried))
        {
            if (!next[i].Alive) continue;
            var cold = table.Cold(i)!;
            if (!cold.CarriedBy.IsNone && (!table.TryResolveNext(cold.CarriedBy, out int k) || table.Cold(k)!.Carrying != table.IdOf(i)))
                (cold.CarriedBy, cold.CarriedAwake, cold.CarriedByConsent) = (CharacterId.None, false, false);   // the carrier is gone: the body stays where it was
        }

        bool chained = false;
        foreach (int i in table.Slots(ColdColumn.Carrying))
        {
            if (!next[i].Alive) continue;
            var cold = table.Cold(i)!;
            if (cold.Carrying.IsNone) continue;
            if (!table.TryResolveNext(cold.Carrying, out int b) || table.Cold(b)!.CarriedBy != table.IdOf(i))
            {
                cold.Carrying = CharacterId.None;   // the body is gone (a corpse removed, a zone unloaded)
                continue;
            }
            if (!cold.CarriedBy.IsNone) chained = true;
        }

        if (chained) BreakCarryChains(world, table);

        foreach (int i in table.Slots(ColdColumn.Carrying))
        {
            if (!next[i].Alive) continue;
            var cold = table.Cold(i)!;
            if (cold.Carrying.IsNone || !table.TryResolveNext(cold.Carrying, out int b) || table.Cold(b)!.CarriedBy != table.IdOf(i)) continue;
            var body = table.Cold(b)!;

            // A carrier that is knocked out or dies, or whose left arm goes limp or is cut off, drops the body (the original's ragdoll switch and
            // limb removal).
            if (cold.Medical is not { Incapacitated: false } medical || !LeftArmUsable(medical))
            {
                Unlink(world, i, b, drop: true);
                continue;
            }
            // A body knocked out on the shoulder rides on awake once it comes round, the player's carrier's too: only goal 169
            // (PUT_DOWN_CARRIED_DUDE_IF_THEY_CAN_WALK, PutDownGoals; listed by AI packages alone) or a goal that needs empty hands (the plan's step 69)
            // puts it down. The put-down task knocks a body the carrier does not regard as friendly out again on the ground.
            if (body.Medical is { Incapacitated: true }) body.CarriedAwake = false;
            else if (body.Medical is not null) body.CarriedAwake = true;

            ref var bn = ref next[b];
            bn.Position = next[i].Position;
            bn.Yaw = next[i].Yaw;
            bn.Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// Drops every link held by a character who is itself carried (decided over the whole link set before any unlink runs, so no unlink changes
    /// another edge's decision, no link is unlinked twice, and the survivors do not depend on slot order). Once the carried carriers have let
    /// their own bodies go, no chain or cycle remains: every surviving carrier is carried by no one.
    /// </summary>
    void BreakCarryChains(World world, CharacterTable table)
    {
        var next = table.Next;
        _carryBreaks.Clear();
        foreach (int i in table.Slots(ColdColumn.Carrying))
        {
            if (!next[i].Alive) continue;
            var cold = table.Cold(i)!;
            if (cold.CarriedBy.IsNone || cold.Carrying.IsNone) continue;
            if (table.TryResolveNext(cold.Carrying, out int b)) _carryBreaks.Add((i, b));
        }

        foreach (var (carrier, body) in _carryBreaks) Unlink(world, carrier, body, drop: true);
        _carryBreaks.Clear();
    }
    #endregion

    #region Looting

    /// <summary>
    /// The open loot of each seat (by <see cref="PlayerSeat.Id"/>) whose looting was already seen (see <see cref="TakeLoot"/>).
    /// </summary>
    readonly Dictionary<int, CharacterId> _seenLoot = [];

    /// <summary>
    /// One tick of a loot once the looter is in reach: a held loot window is kept, a forager takes, an NPC loots over time, an open-loot order opens
    /// the window; else the take-all (money cashed for the player's faction, death items butchered, the theft marked and reported) ends the task.
    /// </summary>
    void Loot(World world, CharacterTable table, int i, float dt)
    {
        var cold = table.Cold(i)!;
        if ((cold.LootFlags & LootStart.WindowHeld) != 0)
        {
            HoldWindow(world, i, cold);
            return;
        }
        // still walking (Schedule ends a loot whose target went)
        if (!table.TryResolveNext(cold.CarryTarget, out int t) || !InReach(world, table.Next[i], table.Next[t], LootReach(world, i, t)))
            return;
        var victim = table.Cold(t)!;
        var opening = OpeningSeat(world, i);
        if (cold.Inventory is not { } bag || !(opening is not null ? Openable(world, t, table.IdOf(i)) : Lootable(world, i, t)))
        {
            End(world, i);
            return;
        }
        if (cold.Foraging)
        {
            ForageTake(world, table, i, t, dt);
            return;
        }
        // A goal's loot is Task_Loot_AI for anyone (a player animal's 259 on a body); the player's own loot is an order's take-all.
        if ((!cold.IsPlayer || cold.Running is { Source: Ai.TaskSource.Goal }) && opening is null)
        {
            NpcLoot(world, table, i, t, dt);
            return;
        }
        if (opening is not null)
        {
            OpenWindow(world, opening, i, cold);   // an open-loot order: the window opens instead of a take-all
            return;
        }
        int death = DeathUnits(victim.Inventory!);
        int cashed = CashMoney(world, cold, victim.Inventory!);
        var (taken, left) = TakeAll(bag, victim.Inventory!,
            Crime.CrimeSystem.MarksTheft(world, cold, victim) ? StolenMark.Of(victim, world.Characters.IdOf(t)) : null,
            item => Trading.BlueprintReading.Pinned(world, item), InventoryCommands.MainClosed(cold));
        taken += cashed;
        Butcher(world, i, t, death);
        bool seen = Looted(world, table, i, t, taken, left, crime: true);
        if (cold.IsPlayer)
        {
            string looter = world.ShownName(cold, ShownPlace.Notice), body = world.ShownName(victim, ShownPlace.Notice);
            string report = left > 0
                ? Loc.Tr("{1} took {2,num} items from {3}; {4,num} did not fit", looter, taken, body, left)
                : Loc.Tr("{1} took {2,num} items from {3}", looter, taken, body);
            world.PostAbout(cold, report);
            if (seen) world.PostAbout(cold, Loc.Tr("{1} was seen looting {2}", looter, body));
        }
        End(world, i);
    }

    /// <summary>
    /// The open-loot walker's window opens for <paramref name="seat"/>: <see cref="PlayerSeat.OpenLoot"/> is its body, the looter holds it
    /// (<see cref="LootStart.WindowHeld"/>) and, the player's, is selected (<see cref="InventoryPause.Focus"/>). Another looter's window of the seat
    /// closes for it, which ends that looter's hold (<see cref="HoldWindow"/>).
    /// </summary>
    static void OpenWindow(World world, PlayerSeat seat, int slot, CharacterCold cold)
    {
        var id = world.Characters.IdOf(slot);
        (seat.OpenLoot, seat.LootOpener) = (cold.CarryTarget, id);
        if (seat.LootWalker == id) seat.OpeningLoot = CharacterId.None;
        cold.LootFlags |= LootStart.WindowHeld;
        InventoryPause.Focus(world, seat, slot);
    }

    /// <summary>
    /// The walk to open a loot window that the character <paramref name="walker"/> was on ends: no seat waits for it any more.
    /// </summary>
    static void ForgetLootWalk(World world, CharacterId walker)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.LootWalker == walker) seat.OpeningLoot = CharacterId.None;
        }
    }

    /// <summary>
    /// The open-loot order's start beside its body: the window opens at once, as the original's task start opens it (<c>FUN_140354dc0</c>), so it
    /// also opens while paused (the order applies between ticks, <see cref="World.ApplyPausedInterfaceCommands"/>). Farther away the walk comes first
    /// and <see cref="Loot"/> opens it on arrival.
    /// </summary>
    void OpenAtBody(World world, int i)
    {
        var table = world.Characters;
        var cold = table.Cold(i)!;
        if (table.Next[i].Task != (byte)CharacterTask.Loot || OpeningSeat(world, i) is not { } seat || cold.Inventory is null) return;
        if (!table.TryResolveNext(cold.CarryTarget, out int t) || !Openable(world, t, table.IdOf(i))) return;
        if (InReach(world, table.Next[i], table.Next[t], LootReach(world, i, t))) OpenWindow(world, seat, i, cold);
    }

    /// <summary>
    /// The looter holding the open window (<c>Task_Loot_Order</c>'s update, <c>FUN_140354ef0</c>): it stays in the task, with no other task, while
    /// the window stays open, and ends it when the window closes. The original also ends it at a melee threat within 40 (Character <c>+0x2b0</c>);
    /// Meitou's pause ends it when the looter was out of combat when told and it or an ally near it fights now, and ignores combat otherwise
    /// (<see cref="InventoryPause.CombatEnds"/>, engine choice). Only this held phase tests combat, not the walk to the body (#372). The task's
    /// end closes the window (<see cref="CloseHeldWindow"/>).
    /// </summary>
    static void HoldWindow(World world, int i, CharacterCold cold)
    {
        bool open = HoldingSeat(world, i) is not null;
        if (open && !InventoryPause.CombatEnds(world, i, cold)) return;
        End(world, i);
    }

    /// <summary>
    /// A loot task that ends while its looter holds the open window closes it (the original's task end <c>FUN_1403466a0</c> has the interface close
    /// both windows): a threat, the Stop order or another task ends the looting and the window with it.
    /// </summary>
    static void CloseHeldWindow(World world, int slot, CharacterCold cold)
    {
        if ((cold.LootFlags & LootStart.WindowHeld) == 0) return;

        if (HoldingSeat(world, slot) is { } seat) seat.OpenLoot = CharacterId.None;
    }

    /// <summary>
    /// What a loot of <paramref name="taken"/> items sets off: being seen by the victim's faction (true), the pending Looting crime, the
    /// <see cref="Loots"/> entry. No relation event: none of the game's relation events comes from looting (docs/game/factions-squads-towns.md 3.5);
    /// the crime's witnesses do the rest.
    /// </summary>
    bool Looted(World world, CharacterTable table, int i, int t, int taken, int left, bool crime = true)
    {
        var cold = table.Cold(i)!;
        var victim = table.Cold(t)!;
        bool seen = taken > 0 && cold.IsPlayer && !OwnInventory(world, i, t) && cold.Faction != victim.Faction && Witnessed(world, table, i, t);
        if (crime && taken > 0) Crimes?.Loot(world, i, t);   // one item at a time: the take's own crime (Crime.CrimeSystem.Pickpocket)
        _loots.Add(new LootEntry(world.Tick, table.IdOf(i), table.IdOf(t), taken, left, seen));
        return seen;
    }

    /// <summary>
    /// The open loot window of every seat (<see cref="PlayerSeat.OpenLoot"/>, engine choices): a walk to open one is dropped when the walker gets
    /// another task; an open one closes when the body can no longer be opened (it came round, or is gone; a carried body stays lootable) or the
    /// looter is down, carried, gone or farther than 1.5 x <see cref="LootReach"/>.
    /// </summary>
    void LootWindow(World world)
    {
        foreach (var seat in world.Players.Seats)
        {
            KeepLootWindow(world, seat);
        }
    }

    /// <summary>
    /// <see cref="LootWindow"/> for one seat.
    /// </summary>
    void KeepLootWindow(World world, PlayerSeat seat)
    {
        var table = world.Characters;
        if (!seat.OpeningLoot.IsNone
            && (!table.TryResolveNext(seat.LootWalker, out int w) || table.Next[w].Task != (byte)CharacterTask.Loot
                || table.Cold(w)!.CarryTarget != seat.OpeningLoot))
            seat.OpeningLoot = CharacterId.None;
        if (!seat.OpenLoot.IsNone && OpenLootPair(world, seat) is null) seat.OpenLoot = CharacterId.None;
        if (seat.OpenLoot.IsNone) _seenLoot.Remove(seat.Id);
    }

    /// <summary>
    /// The open loot's looter and body slots for <paramref name="seat"/> while it may stay open (see <see cref="LootWindow"/>), else null.
    /// </summary>
    (int Looter, int Body)? OpenLootPair(World world, PlayerSeat seat)
    {
        var table = world.Characters;
        return table.TryResolveNext(seat.OpenLoot, out int t) && Openable(world, t, seat.LootOpener)
            && table.TryResolveNext(seat.LootOpener, out int o)
            && table.Cold(o) is { Medical.Incapacitated: false, Inventory: not null } looter && looter.CarriedBy.IsNone
            && InReach(world, table.Next[o], table.Next[t], LootReach(world, o, t) * 1.5f) ? (o, t) : null;
    }

    /// <summary>
    /// A right click on an item of the open loot (its grids, bag or worn gear): units into the looter's inventory, or the
    /// <see cref="TakeLootItem.Receiver"/>'s (<see cref="InventoryCommands.MoveInto"/>; what does not fit stays), marked stolen when the looter's
    /// take marks (<see cref="Crime.CrimeSystem.MarksTheft"/>, an unmarked item only). Gear changing hands re-dresses both.
    /// </summary>
    void TakeLoot(World world, PlayerSeat seat, TakeLootItem take)
    {
        if (OpenLootPair(world, seat) is not var (i, t) || LootPartner(world, take.Receiver, i, t) is not { } receiver) return;
        if (Factions.ClanShield.KeepsGoods(world, world.Characters.IdOf(i), Items.ItemOwner.Of(world.Characters.IdOf(t)))) return;
        var table = world.Characters;
        var cold = table.Cold(receiver)!;
        var looter = table.Cold(i)!;
        var victim = table.Cold(t)!;
        var from = victim.Inventory!;
        var token = take.Item;
        if (Player.HeldItems.Find(from.All(), token, checkQuality: false) is not { } item
            || !(InventoryCommands.IsMovableSection(item.Section) || InventoryCommands.IsLimbSection(item.Section)))
            return;
        if (item.LockedOn)
        {
            if (cold.IsPlayer)
                world.Post(seat.Faction, "This item is locked in place and cannot be removed. "
                    + "You can try to pick the lock, find a saw, or use brute strength.");
            return;
        }
        if (!LootNear(world, i, t, t, receiver)) return;
        if (Trading.BlueprintReading.Refuses(world, item, seat.Faction)) return;

        bool bagFirst = take.BagFirst || cold.IsPlayer && world.TakeIntoBackpack;
        var arriving = Crime.CrimeSystem.MarksTheft(world, looter, victim) && item.Mark == StolenMark.None
            ? StolenMark.Of(victim, table.IdOf(t))
            : item.Mark;
        int units = InventoryCommands.ClickCount(item, take.Count);
        if (RefusedTake(world, i, t, cold, item, units, LootRoom(world, cold, item, arriving, bagFirst))) return;
        int fitted = InventoryCommands.LimbSlotOf(item.Section);
        if (fitted >= 0 && (victim.Medical?.LimbPart(fitted) is not { Limb: LimbState.Replaced } limb || limb.ReplacementItem != item))
            return;

        bool worn = InventoryCommands.IsEquipmentSection(item.Section) || fitted >= 0;
        var mark = item.Mark;
        int death = DeathUnits(from);
        item.Mark = arriving;
        var owner = from.Items.Contains(item) ? from : from.Backpack?.Contents ?? from;

        if (TakeLootMoney(world, seat, i, t, owner, item, mark, death)) return;

        string record = item.Record, section = item.Section;
        int moved = InventoryCommands.MoveInto(owner, item, units, cold.Inventory!, bagFirst, out bool wear, cold);
        if (owner.Items.Contains(item)) item.Mark = mark;   // what stays keeps its mark
        if (moved == 0)
        {
            if (cold.IsPlayer) world.Post(seat.Faction, Loc.Tr("{1} has no room for {2}.", world.ShownName(cold, ShownPlace.Notice), item.ShownName()));
            return;
        }
        Crime.GoodsTakenObservers.Report(world, table.IdOf(i), victim.Faction, table.IdOf(t), "", record, moved, caught: false);
        if (fitted >= 0) victim.Medical!.RemoveReplacement(fitted);

        Butcher(world, i, t, death);
        Population.NpcRedress.Taken(world, looter, victim, section);
        if (worn) Assembly?.RefreshEquipment(victim);
        if (wear) Assembly?.RefreshEquipment(cold);
        Seen(world, seat, i, t, owner.Items.Contains(item) ? 1 : 0);
    }

    /// <summary>
    /// The crime side of a right-click take out of the open loot: the looter's crime and steal roll (the owner watching unless down), or, when the
    /// <paramref name="receiver"/> has no <paramref name="room"/>, the crime alone and "no room" (no roll, no thievery XP: the original asks for
    /// room first, <see cref="InventoryCommands.HasRoomFor(Inventory, ItemInstance, bool, CharacterCold?)"/>, #796). True: caught or no room, the
    /// item stays.
    /// </summary>
    bool RefusedTake(World world, int looter, int body, CharacterCold receiver, ItemInstance item, int units, bool room)
    {
        var table = world.Characters;
        var owner = table.Cold(body)!;
        bool npcOwner = !OwnInventory(world, looter, body);
        const Crime.CrimeSystem.TakeKind kind = Crime.CrimeSystem.TakeKind.RightClick;
        if (room)
        {
            bool caught = npcOwner && Crimes?.Pickpocket(world, looter, body, item, kind) == true;
            if (caught) Crime.GoodsTakenObservers.Report(world, table.IdOf(looter), owner.Faction, table.IdOf(body), "", item.Record, units, true);
            return caught;
        }

        if (npcOwner) Crimes?.PendPickpocket(world, looter, body, kind);
        if (receiver.IsPlayer) world.PostAbout(receiver, Loc.Tr("{1} has no room for {2}.", world.ShownName(receiver, ShownPlace.Notice), item.ShownName()));
        return true;
    }

    /// <summary>
    /// Whether the looter has room for a unit of <paramref name="item"/> as it arrives (with the stolen mark <paramref name="arriving"/>, which
    /// decides the stacks it joins); money the player's faction takes always (it becomes cats, <see cref="TakeLootMoney"/>).
    /// </summary>
    bool LootRoom(World world, CharacterCold cold, ItemInstance item, StolenMark arriving, bool bagFirst)
    {
        if (PlayerSystem.BecomesCats(world, cold, item) && Data is not null) return true;

        var mark = item.Mark;
        item.Mark = arriving;
        bool room = InventoryCommands.HasRoomFor(cold.Inventory!, item, bagFirst, cold);
        item.Mark = mark;
        return room;
    }

    /// <summary>
    /// Converts money taken by the player's faction to cats; false for an ordinary inventory transfer.
    /// </summary>
    bool TakeLootMoney(World world, PlayerSeat seat, int looter, int body, Inventory owner, ItemInstance item, StolenMark mark, int death)
    {
        // Money is never split (InventoryCommands.ClickCount): the whole stack goes.
        if (!PlayerSystem.CashTaken(world, Data, world.Characters.Cold(looter)!, owner, item)) return false;

        item.Mark = mark;
        Butcher(world, looter, body, death);
        Seen(world, seat, looter, body, 0);

        return true;
    }

    /// <summary>
    /// Seen taking from one open window: one message, as a take-all (engine choice).
    /// </summary>
    void Seen(World world, PlayerSeat seat, int looter, int body, int left)
    {
        var table = world.Characters;
        bool first = _seenLoot.GetValueOrDefault(seat.Id, CharacterId.None) != seat.OpenLoot;
        if (Looted(world, table, looter, body, 1, left, crime: false))
        {
            if (first && table.Cold(looter)!.IsPlayer)
            {
                string looterName = world.ShownName(table.Cold(looter)!, ShownPlace.Notice);
                string bodyName = world.ShownName(table.Cold(body)!, ShownPlace.Notice);
                world.Post(seat.Faction, Loc.Tr("{1} was seen looting {2}", looterName, bodyName));
            }
            _seenLoot[seat.Id] = seat.OpenLoot;
        }
    }

    /// <summary>
    /// The open loot's looter and body for <paramref name="seat"/> while it may stay open, for its held item (<see cref="PlayerSeat.Held"/>); null
    /// when none is open.
    /// </summary>
    internal (CharacterId Looter, CharacterId Body)? OpenLoot(World world, PlayerSeat seat) =>
        OpenLootPair(world, seat) is var (i, t) ? (world.Characters.IdOf(i), world.Characters.IdOf(t)) : null;

    /// <summary>
    /// A held item of <paramref name="seat"/> that <paramref name="looter"/> took out of the loot of <paramref name="body"/> went to someone else
    /// (placed in a window or given) or to the ground; its stolen mark is the held item's (<see cref="PlayerSeat.Held"/>): a death item butchers a
    /// live body (<paramref name="death"/>: it was one), and the looting may be seen (<see cref="Looted"/>), as a right click's take.
    /// </summary>
    internal void TookHeld(World world, PlayerSeat seat, CharacterId looter, CharacterId body, bool death)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(looter, out int i) || !table.TryResolveNext(body, out int t)) return;

        var victim = table.Cold(t)!;
        if (death && victim.Medical is { Dead: false } medical && CharacterFacts.Down(victim))
        {
            medical.Butcher();
            DeathObservers.Report(world, t, world.Characters.IdOf(i), DeathSite.Butchered);
            world.Post(seat.Faction, Loc.Tr("{1} has been butchered", world.ShownName(victim, ShownPlace.Notice)));
        }
        Seen(world, seat, i, t, 0);
    }

    /// <summary>
    /// The units of <paramref name="inventory"/>'s death items (<see cref="ItemInstance.Death"/>).
    /// </summary>
    static int DeathUnits(Inventory inventory)
    {
        int n = 0;
        foreach (var item in inventory.All()) if (item.Death) n += item.Quantity;
        return n;
    }

    /// <summary>
    /// A live, down body (<see cref="CharacterFacts.Down"/>: also a carried awake one) that had <paramref name="before"/> units of death items and
    /// now has fewer is butchered: it dies, "{name} has been butchered" (<c>FUN_14075e7e0</c>, docs/game/animals.md "Death items"; posted when the
    /// looter or the body is the player's, engine choice).
    /// </summary>
    void Butcher(World world, int looter, int body, int before)
    {
        var table = world.Characters;
        var victim = table.Cold(body)!;
        if (victim.Medical is not { Dead: false } medical || !CharacterFacts.Down(victim) || DeathUnits(victim.Inventory!) >= before) return;
        medical.Butcher();
        DeathObservers.Report(world, body, table.IdOf(looter), DeathSite.Butchered);
        if (table.Cold(looter)!.IsPlayer || victim.IsPlayer)
            world.PostAbout(world.Players.Includes(table.Cold(looter)) ? table.Cold(looter) : victim,
                Loc.Tr("{1} has been butchered", world.ShownName(victim, ShownPlace.Notice)));
    }

    /// <summary>
    /// Whether an item may move from slot <paramref name="source"/> to slot <paramref name="taker"/>, one of them the open loot's
    /// <paramref name="body"/>, else posts "Out of trading range.": the item move's reach (<see cref="ItemMoveReach.CharactersNear"/>), flagged as
    /// stealing for a body that is not the player's own (<see cref="Crime.CrimeSystem.IsStealing(World, CharacterCold)"/> of the source). The
    /// <paramref name="looter"/> itself always may: the loot closes when it leaves its own reach (<see cref="OpenLootPair"/>).
    /// </summary>
    bool LootNear(World world, int looter, int body, int source, int taker)
    {
        if (source == looter || taker == looter) return true;

        bool stealing = !OwnInventory(world, looter, body) && Crime.CrimeSystem.IsStealing(world, world.Characters.Cold(source)!);
        return ItemMoveReach.CharactersNear(Data, world, source, taker, stealing);
    }

    /// <summary>
    /// The reach of a drag from slot <paramref name="source"/> to slot <paramref name="taker"/> between the body of <paramref name="seat"/>'s open
    /// loot and a character other than its looter, as a right click there has it; null for any other pair.
    /// </summary>
    internal bool? DragNear(World world, PlayerSeat seat, int source, int taker) =>
        OpenLootPair(world, seat) is var (i, t) && (source == t || taker == t) && source != i && taker != i
            ? LootNear(world, i, t, source, taker)
            : null;

    /// <summary>
    /// The slot of the character on the inventory side of the open loot of slot <paramref name="body"/>: the looter (<paramref name="looter"/>) for
    /// <paramref name="who"/> none, else <paramref name="who"/> when it may work the loot (<see cref="MayWorkLoot"/>); null otherwise.
    /// </summary>
    static int? LootPartner(World world, CharacterId who, int looter, int body)
    {
        var table = world.Characters;
        if (who.IsNone) return looter;
        if (!MayWorkLoot(world, who, table.IdOf(looter), table.IdOf(body))) return null;

        return table.TryResolveNext(who, out int slot) ? slot : null;
    }

    /// <summary>
    /// Whether <paramref name="who"/> may take from and put into the open loot of <paramref name="body"/> that <paramref name="looter"/> opened: the
    /// looter, or (the original keeps the loot open when the selection changes, <b>Observed</b>) another character of the looter's faction with an
    /// inventory that is not the body and that may open it itself (<see cref="Openable(World, int, CharacterId)"/>, the inventory access filters
    /// asked for it). The one test of who works an open loot; the take and put commands and a held item's windows ask it.
    /// </summary>
    internal static bool MayWorkLoot(World world, CharacterId who, CharacterId looter, CharacterId body)
    {
        if (who == looter) return true;
        if (who == body) return false;

        var table = world.Characters;
        if (!table.TryResolveNext(who, out int slot) || table.Cold(slot) is not { IsPlayer: true, Inventory: not null } partner) return false;
        if (!SameSide(world, partner, table.TryResolveNext(looter, out int l) ? table.Cold(l) : null)) return false;

        return table.TryResolveNext(body, out int b) && Openable(world, b, who);
    }

    /// <summary>
    /// Whether the player character <paramref name="partner"/> is of the faction of the looter (a seat's windows are its own faction's): a looter of
    /// no human faction (an NPC at a window) counts as the first player's.
    /// </summary>
    static bool SameSide(World world, CharacterCold partner, CharacterCold? looter) =>
        world.Players.OfCharacter(partner) == world.Players.OfOrFirst(looter);

    /// <summary>
    /// A right click on one of the looter's items (or the shown character's, <see cref="LootPartner"/>): units into the open loot
    /// (<see cref="InventoryCommands.MoveInto"/>), money into the purse instead when the loot is a character of a played faction (one of the
    /// player's own standing, <see cref="PlayerSystem.CashTaken"/>); a worn bag with contents stays. With no room in the loot the player is told, as
    /// by <see cref="TakeLoot"/> (the original's result 2 of <c>FUN_140713d20</c>).
    /// </summary>
    void PutLoot(World world, PlayerSeat seat, PutLootItem put)
    {
        if (OpenLootPair(world, seat) is not var (i, t) || LootPartner(world, put.Character, i, t) is not { } giver) return;
        var table = world.Characters;
        var looter = table.Cold(giver)!;
        var body = table.Cold(t)!;
        var token = put.Item;
        var item = Player.HeldItems.Find(looter.Inventory!.All(), token, checkQuality: false);
        if (item is null || item.Contents is not null && item.Section == "backpack_attach") return;
        bool worn = InventoryCommands.IsEquipmentSection(item.Section);
        if (item.LockedOn || !InventoryCommands.IsMovableSection(item.Section))
            return;
        if (!LootNear(world, i, t, giver, t)) return;
        if (Trading.BlueprintReading.Refuses(world, item, seat.Faction)) return;
        var owner = looter.Inventory.Items.Contains(item) ? looter.Inventory : looter.Inventory.Backpack?.Contents;
        if (owner is not null && PlayerSystem.CashTaken(world, Data, body, owner, item)) return;
        if (owner is null) return;
        if (InventoryCommands.MoveInto(owner, item, InventoryCommands.ClickCount(item, put.Count), body.Inventory!, put.BagFirst,
                out bool wear, body) == 0)
        {
            world.Post(seat.Faction, Loc.Tr("{1} has no room for {2}.", world.ShownName(body, ShownPlace.Notice), item.ShownName()));
            return;
        }
        Population.NpcRedress.Given(world, body);
        if (worn) Assembly?.RefreshEquipment(looter);
        if (wear) Assembly?.RefreshEquipment(body);
    }

    /// <summary>
    /// The money items of a loot's grid and bag into the purse of <paramref name="taker"/>'s faction (a take-all by the player's own,
    /// <see cref="PlayerSystem.CashTaken"/>); the number of stacks taken.
    /// </summary>
    int CashMoney(World world, CharacterCold taker, Inventory from)
    {
        int n = 0;
        foreach (var holder in new[] { from, from.Backpack?.Contents })
        {
            if (holder is null) continue;
            foreach (var item in holder.Items.Where(x => holder != from || x.Section == "main").ToList())
                if (PlayerSystem.CashTaken(world, Data, taker, holder, item)) n++;
        }
        return n;
    }

    /// <summary>
    /// "Take all": every item of <paramref name="from"/>'s main inventory and of its worn backpack, in order, goes into <paramref name="into"/> where
    /// it fits (a stack joins a stack, else the first free cell of the main grid, then of the backpack: <see cref="Inventory.Add"/>); what does not
    /// fit stays. Worn clothing, armour, weapons and the backpack itself stay (engine choice: the fighter's gear is fixed at spawn). Returns the
    /// items moved and the ones left. With <paramref name="stolenFrom"/> at 0 or above (a theft) what moves is marked stolen from that faction; what
    /// stays keeps its mark.
    /// </summary>
    public static (int Taken, int Left) TakeAll(Inventory into, Inventory from, StolenMark? stolen = null) =>
        TakeAll(into, from, stolen, _ => false);

    /// <summary>
    /// <see cref="TakeAll(Inventory, Inventory, StolenMark?)"/> leaving out what <paramref name="stays"/> keeps in place (a blueprint read in place,
    /// <see cref="Trading.BlueprintReading.Pinned"/>), which counts as left.
    /// </summary>
    public static (int Taken, int Left) TakeAll(Inventory into, Inventory from, StolenMark? stolen, Func<ItemInstance, bool> stays) =>
        TakeAll(into, from, stolen, stays, mainShut: false);

    /// <summary>
    /// The take-all into a taker whose own grid may be shut (<paramref name="mainShut"/>: a live animal's, only its worn bag takes anything,
    /// <see cref="InventoryCommands.MainClosed"/>).
    /// </summary>
    static (int Taken, int Left) TakeAll(Inventory into, Inventory from, StolenMark? stolen, Func<ItemInstance, bool> stays, bool mainShut)
    {
        var items = new List<ItemInstance>();
        foreach (var item in from.Items)
        {
            if (item.Section == "main") items.Add(item);
            else if (item.Contents is { } pack) items.AddRange(pack.Items);
        }
        int taken = 0, left = 0;
        foreach (var item in items)
        {
            if (stays(item))
            {
                left++;
                continue;
            }

            var mark = item.Mark;
            bool death = item.Death;
            if (stolen is { } s && mark == StolenMark.None) item.Mark = s;
            item.Death = false;
            if (into.Add(item, mainShut))
            {
                from.Remove(item);
                taken++;
            }
            else
            {
                item.Mark = mark;
                item.Death = death;
                left++;
            }
        }
        return (taken, left);
    }

    /// <summary>
    /// Whether a member of the victim's faction sees the looter: awake, not carried, and the looter within its sight (<see cref="SightRay.Sees"/>,
    /// with the sight ray; outdoor range <see cref="CarrySettings.Sight"/> x its race's <c>vision range mult</c>). The original's witness rules are richer
    /// (docs/game/carry-loot.md "Witnesses"); this is the part the engine has.
    /// </summary>
    bool Witnessed(World world, CharacterTable table, int looter, int victim)
    {
        var next = table.Next;
        int faction = table.Cold(victim)!.Faction;
        var at = next[looter].Position;
        for (int w = 0; w < table.HighWater; w++)
        {
            if (w == looter || w == victim || !next[w].Alive) continue;
            if (table.Cold(w) is not { Medical.Incapacitated: false } c || c.Faction != faction || !c.CarriedBy.IsNone) continue;
            if (SightRay.Sees(world, w, looter, next[w].Position, at, AggroSystem.RangeOf(c, Settings.Sight)) > 0) return true;
        }
        return false;
    }
    #endregion

    #region Rescue

    /// <summary>
    /// Resolved on the first rescue beat: goal 148's bed search (<see cref="Locks.BedSystem.FindForCarrier"/>).
    /// </summary>
    Locks.BedSystem? _beds;

    /// <summary>
    /// The rescue (148) and foraging (238) jobs as the decision step's contributor (step 5): a character not fleeing and able to carry, with no fight
    /// in its squad, whose finder finds a body (<see cref="FindRescue"/>, which also needs <see cref="HasRescueBed"/>; <see cref="FindForage"/>) lifts
    /// or loots it. It runs while its lift or loot does.
    /// </summary>
    void IDecisionOwner.RegisterSources(DecisionSystem decisions)
    {
        var jobs = new CarryJobs(this);
        decisions.RegisterJob(TaskType.FindAndRescueIfTheresBeds, jobs);
        decisions.RegisterJob(TaskType.LootAnimalsJob, jobs);
    }

    /// <summary>
    /// The job source of the rescue and the forage jobs: finds a body for the job's character and starts the lift or the loot of it.
    /// </summary>
    sealed class CarryJobs(CarrySystem owner) : IJobSource, ILookRoundSource, IRoundLook<CarryJobs.Proposal>
    {
        /// <summary>
        /// Finder bit masks recorded in <see cref="Proposal.Found"/>.
        /// </summary>
        const int RescueBit = 1, ForageBit = 2;

        /// <summary>
        /// Precomputed rescue and forage finder answers for one character in a server decision look round.
        /// </summary>
        internal struct Proposal
        {
            /// <summary>
            /// Bitmask of finders evaluated (<see cref="RescueBit"/>, <see cref="ForageBit"/>).
            /// </summary>
            public int Found;

            /// <summary>
            /// Rescue body slot (-1 when no patient or no bed).
            /// </summary>
            public int RescueBody;

            /// <summary>
            /// Forage animal body slot (-1 when none).
            /// </summary>
            public int ForageBody;
        }

        /// <summary>
        /// The body <see cref="CanRun"/> found, with the tick, slot and job it was found for (-1: none); <see cref="Start"/> takes only that one.
        /// </summary>
        (long Tick, int Slot, int K, int Body) _found = (-1, -1, -1, -1);

        /// <summary>
        /// Parallel look round evaluating rescue and forage finders on servers.
        /// </summary>
        readonly LookRound<Proposal> _round = new(slotsPerJob: 2);

        /// <summary>
        /// Cached round answers by slot during an open server decision look.
        /// </summary>
        readonly Dictionary<int, Proposal> _answers = [];

        /// <summary>
        /// <see cref="ClaimChanges"/> and the bed trips (<see cref="Locks.BedSystem.TripChanges"/>) when <see cref="_answers"/> were made.
        /// </summary>
        (int Claims, int Trips) _answersAt;

        /// <summary>
        /// Reused set of bodies currently being lifted during a look round.
        /// </summary>
        readonly HashSet<int> _taken = [];

        /// <summary>
        /// Reused set of bodies currently being looted during a look round.
        /// </summary>
        readonly HashSet<int> _looting = [];

        /// <summary>
        /// Reused list of unconscious liftable bodies during a look round.
        /// </summary>
        readonly List<int> _downBodies = [];

        /// <summary>
        /// Reused list of lootable animal bodies during a look round.
        /// </summary>
        readonly List<int> _forageBodies = [];

        /// <summary>
        /// Runs the rescue and forage finders in parallel before a server decision look when no bed, storage or shared-furniture hooks are active.
        /// </summary>
        public void BeginLook(World world, IReadOnlyList<int> slots)
        {
            _answers.Clear();
            if (world.BedFilters.Active || world.StorageHooks.Active || world.Furniture.HasRegistered) return;

            _round.Begin();
            bool anyRescue = false, anyForage = false;
            var table = world.Characters;
            for (int k = 0; k < slots.Count; k++)
            {
                int s = slots[k];
                int wants = Wants(table.Cold(s)!);
                if (wants == 0) continue;

                anyRescue |= (wants & RescueBit) != 0;
                anyForage |= (wants & ForageBit) != 0;
                _round.Take(s);
            }

            if (!anyRescue && !anyForage) return;

            if (anyRescue)
            {
                owner.PrepareBedSearch(world);
                FillLifting(table, _taken);
                CollectDownBodies(table, _taken, _downBodies);
            }

            if (anyForage)
            {
                FillLooting(table, _looting);
                CollectForageBodies(table, _looting, _forageBodies);
            }

            _round.Run(world, this);
            _answersAt = Stamp();
        }

        /// <summary>
        /// What the round's answers depend on beyond their character: the lifts and loots, and the bed trips.
        /// </summary>
        (int Claims, int Trips) Stamp() => (owner.ClaimChanges, owner._beds?.TripChanges ?? 0);

        /// <summary>
        /// Drops cached round answers when the decision look ends.
        /// </summary>
        public void EndLook() => _answers.Clear();

        /// <summary>
        /// Returns which finders <paramref name="cold"/>'s job list may invoke.
        /// </summary>
        static int Wants(CharacterCold cold)
        {
            int wants = 0;
            for (int i = 0; i < cold.Jobs.Count; i++)
            {
                var type = cold.Jobs[i].Type;
                if (type == TaskType.FindAndRescueIfTheresBeds) wants |= RescueBit;
                else if (type == TaskType.LootAnimalsJob) wants |= ForageBit;
            }

            return wants;
        }

        /// <summary>
        /// Computes rescue and forage finder answers for <paramref name="slot"/> on a worker thread.
        /// </summary>
        void IRoundLook<Proposal>.Propose(World world, int slot, ref Proposal proposal)
        {
            var cold = world.Characters.Cold(slot)!;
            if (cold.Fleeing) return;

            int wants = Wants(cold);
            if ((wants & RescueBit) != 0 && CanCarry(world, cold, TaskType.FindAndRescueIfTheresBeds) && Rescuing(cold))
            {
                proposal.Found |= RescueBit;
                proposal.RescueBody = owner.RescueJobTarget(world, slot, _taken, _downBodies);
            }

            if ((wants & ForageBit) != 0 && CanCarry(world, cold, TaskType.LootAnimalsJob) && cold.Inventory is not null)
            {
                proposal.Found |= ForageBit;
                proposal.ForageBody = owner.FindForage(world, slot, _looting, _forageBodies);
            }
        }

        /// <summary>
        /// Records one character's round answers on the tick thread.
        /// </summary>
        void IRoundLook<Proposal>.Grant(World world, int slot, ref Proposal proposal)
        {
            if (proposal.Found != 0) _answers[slot] = proposal;
        }

        /// <summary>
        /// Whether the job runs: it is already running, or the character can carry and a body to rescue (or forage) is found.
        /// </summary>
        public DecisionCheck CanRun(World world, int slot, int k)
        {
            var table = world.Characters;
            var cold = table.Cold(slot)!;
            var type = cold.Jobs[k].Type;
            var task = type == TaskType.LootAnimalsJob ? CharacterTask.Loot : CharacterTask.PickUp;
            if (!world.Decisions.ExtraRuns(world, slot) && cold.Running is { Source: TaskSource.Job } run && run.Job == k && run.Task == task
                && run.Runs((CharacterTask)table.Next[slot].Task))
            {
                return DecisionCheck.Runs;
            }
            if (cold.Fleeing || !CanCarry(world, cold, type)) return DecisionCheck.No("cannot carry");

            // A lift, loot or bed trip started or given up in this look changes what the finders find: then they look again, as the serial look does.
            if (_answers.Count > 0 && _answersAt != Stamp()) _answers.Clear();

            int body;
            if (type == TaskType.LootAnimalsJob)
            {
                if (cold.Inventory is null) body = -1;
                else if (_answers.TryGetValue(slot, out var cached) && (cached.Found & ForageBit) != 0) body = cached.ForageBody;
                else body = owner.FindForage(world, slot, Looting(table));
            }
            else if (!Rescuing(cold))
            {
                return DecisionCheck.No("nobody found");
            }
            else if (_answers.TryGetValue(slot, out var cached) && (cached.Found & RescueBit) != 0)
            {
                body = cached.RescueBody;
            }
            else
            {
                body = owner.RescueJobTarget(world, slot, Lifting(table), null);
            }

            if (body < 0) return DecisionCheck.No("nobody found");
            _found = (world.Tick, slot, k, body);
            return DecisionCheck.Run;
        }

        /// <summary>
        /// Starts the lift or loot of the body <see cref="CanRun"/> found this tick for this slot and job; nothing when it found none.
        /// </summary>
        public void Start(World world, int slot, int k)
        {
            if (_found.Tick != world.Tick || _found.Slot != slot || _found.K != k) return;
            var table = world.Characters;
            var cold = table.Cold(slot)!;
            var type = cold.Jobs[k].Type;
            bool forage = type == TaskType.LootAnimalsJob;
            var row = forage ? CharacterTask.Loot : CharacterTask.PickUp;
            if (CarrySystem.Start(world, slot, row, type, TaskSource.Job, table.IdOf(_found.Body), CharacterTask.Idle, k) && forage)
                cold.Foraging = true;
        }
    }

    /// <summary>
    /// The bodies being picked up now (by slot).
    /// </summary>
    internal static HashSet<int> Lifting(CharacterTable table)
    {
        var taken = new HashSet<int>();
        FillLifting(table, taken);
        return taken;
    }

    /// <summary>
    /// Populates <paramref name="taken"/> with all body slots currently targeted by a <see cref="CharacterTask.PickUp"/>.
    /// </summary>
    static void FillLifting(CharacterTable table, HashSet<int> taken)
    {
        taken.Clear();
        foreach (int i in table.TaskSlots(CharacterTask.PickUp))
            if (table.Next[i].Alive && table.TryResolveNext(table.Cold(i)!.CarryTarget, out int busy))
                taken.Add(busy);
    }

    /// <summary>
    /// Populates <paramref name="taken"/> with all body slots currently targeted by a <see cref="CharacterTask.Loot"/>.
    /// </summary>
    static void FillLooting(CharacterTable table, HashSet<int> taken)
    {
        taken.Clear();
        foreach (int i in table.TaskSlots(CharacterTask.Loot))
            if (table.Next[i].Alive && table.TryResolveNext(table.Cold(i)!.CarryTarget, out int busy))
                taken.Add(busy);
    }

    /// <summary>
    /// Slots marked unconscious but not dead in the live medical columns, in slot order.
    /// </summary>
    static ColdBitSlots UnconsciousSlots(CharacterTable table) =>
        table.MaskSlots(ColdColumn.Posture, (byte)PostureBits.Incapacitated, (byte)PostureBits.Unconscious);

    /// <summary>
    /// Collects all alive, unconscious, liftable, non-animal body slots not in <paramref name="taken"/> in ascending slot order.
    /// </summary>
    internal static void CollectDownBodies(CharacterTable table, HashSet<int> taken, List<int> bodies)
    {
        bodies.Clear();
        var next = table.Next;
        var free = table.ColumnOf(ColdColumn.FreeBody);
        foreach (int s in UnconsciousSlots(table))
        {
            if (free[s] != (byte)BodyKind.Person || !next[s].Alive || taken.Contains(s)) continue;
            if (table.Cold(s) is { } other && RescueBody(other)) bodies.Add(s);
        }
    }

    /// <summary>
    /// The common rescue gates for a visible or remembered ally, independent of the rescuer.
    /// </summary>
    static bool RescueBody(CharacterCold other) =>
        other is { Medical: { Unconscious: true, Dead: false }, InSomething: Locks.HeldState.None }
        && !Bodies.CharacterFacts.Animal(other) && CanBeLifted(other);

    /// <summary>
    /// Which finder might take a body if it is down.
    /// </summary>
    internal enum BodyKind : byte
    {
        /// <summary>
        /// Already carried or in a fixture, including beds.
        /// </summary>
        Held,
        /// <summary>
        /// A rescue candidate.
        /// </summary>
        Person,
        /// <summary>
        /// A possible forage target. Looting checks the fighter's animal flag before falling back to appearance.
        /// </summary>
        Animal,
    }

    /// <summary>
    /// A held body enters neither finder. Appearance and fighter changes can change the matching job independently of posture.
    /// </summary>
    internal static BodyKind FreeBodyOf(CharacterCold cold)
    {
        if (!cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None) return BodyKind.Held;

        return Bodies.CharacterFacts.Animal(cold) ? BodyKind.Animal : BodyKind.Person;
    }

    /// <summary>
    /// Resolves <see cref="_beds"/> and warms <see cref="Locks.FixtureRegistry.PrepareBedSearches"/> on the tick thread before parallel rescue lookups.
    /// </summary>
    internal void PrepareBedSearch(World world)
    {
        _beds ??= world.SystemOf<Locks.BedSystem>();
        world.Fixtures.PrepareBedSearches();
    }

    /// <summary>
    /// The desire of 148 Find and rescue if there's beds (<c>FUN_1405994c0</c>, <b>Verified</b>) needs a bed for the rescuer.
    /// With only a repair bed available, the optional fix allows a robot to be rescued. Also gates the one-shot Rescue order.
    /// </summary>
    bool HasRescueBed(World world, int slot, out int patient) =>
        HasRescueBed(world, slot, Lifting(world.Characters), null, out patient, job: false);

    /// <summary>
    /// A rescue job needs both a bed and a patient. A one-shot order reports the bed check even when nobody needs rescuing.
    /// </summary>
    int RescueJobTarget(World world, int slot, HashSet<int> taken, List<int>? candidates) =>
        HasRescueBed(world, slot, taken, candidates, out int patient, job: true) ? patient : -1;

    /// <summary>
    /// A job without bed hooks can skip the bed search when there is nobody to lift. A repair bed can change the choice to a farther robot.
    /// </summary>
    bool HasRescueBed(World world, int slot, HashSet<int> taken, List<int>? candidates, out int patient, bool job)
    {
        bool patientFirst = job && !world.BedFilters.Active && !world.Furniture.HasRegistered;
        patient = patientFirst ? FindRescue(world, slot, taken, candidates, robotsOnly: false) : -1;
        if (patientFirst && patient < 0) return false;

        bool regular = world.Fixtures.FindBed(world, slot, Relations) is not null;
        if (!regular && !world.RepairBedsFix) return false;

        if (!patientFirst || !regular && world.Characters.Cold(patient)?.Race is not { IsRobot: true })
            patient = FindRescue(world, slot, taken, candidates, robotsOnly: !regular);

        return regular || patient >= 0 && RescueBed(world, slot, patient) is not null;
    }

    /// <summary>
    /// The bed-free part of rescue eligibility: not on Hold and not carrying.
    /// </summary>
    internal static bool Rescuing(CharacterCold cold) => (cold.Orders & CharacterOrders.Hold) == 0 && cold.Carrying.IsNone;

    /// <summary>
    /// The rescue finder (<c>FUN_1408cd2d0</c>, <b>Verified</b>; a pure read): with no fight in its squad, the nearest knocked-out member of the
    /// character's faction (<see cref="Rescues"/>) that nobody else lifts (<paramref name="taken"/>), not an animal, not in a bed or cage; -1 for
    /// none. The original walks the looker's sensed ALLY entries (seen, heard or remembered, at the place they were last sensed) with no range limit
    /// (<c>DAT_14169bc38</c> is the largest float); Meitou reads the same entries, and also every character within its sight, as the capped sense
    /// block may lack one the original's unbounded gather would hold. A crawling ally is left out by the call's mask 0x4010 (bit 14); a downed one
    /// that is not unconscious (the original's crippled byte) is not modelled.
    /// </summary>
    int FindRescue(World world, int i, HashSet<int> taken, bool robotsOnly = false) => FindRescue(world, i, taken, null, robotsOnly);

    /// <summary>
    /// <see cref="FindRescue(World, int, HashSet{int}, bool)"/> scanning pre-collected unconscious <paramref name="candidates"/> when supplied.
    /// </summary>
    int FindRescue(World world, int i, HashSet<int> taken, List<int>? candidates, bool robotsOnly)
    {
        var table = world.Characters;
        var next = table.Next;
        var cold = table.Cold(i)!;
        if (cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad && CharacterFacts.SquadFighting(table, squad)) return -1;
        var here = new Vector2(next[i].Position.X, next[i].Position.Z);
        float range = AggroSystem.RangeOf(cold, Settings.Sight), sight2 = range * range, best2 = float.MaxValue;
        int best = -1;

        void Consider(int s, Vector2 at, float maxDistance2)
        {
            float d2 = Vector2.DistanceSquared(here, at);
            if (!(d2 <= maxDistance2 && (d2 < best2 || d2 == best2 && best >= 0 && s < best))) return;

            if (s == i || !table.Next[s].Alive || taken.Contains(s)) return;
            if (table.Cold(s) is not { } other || !RescueBody(other) || robotsOnly && other.Race is not { IsRobot: true }) return;
            if (!Rescues(world, i, cold, s, other) || world.ResidentLeash.RefusesPatient(world, cold, s)) return;

            best = s;
            best2 = d2;
        }

        // A remembered ally is considered at its last sensed position, regardless of the rescuer's sight radius.
        if (CharacterFacts.Senses(world, i) is { } senses)
        {
            foreach (var e in senses.Entries)
            {
                if ((e.Tags & SenseTag.Ally) == 0 || (uint)e.Target >= (uint)table.HighWater) continue;
                if (table.Next[e.Target].Generation != e.Generation) continue;

                Consider(e.Target, new Vector2(e.Place.X, e.Place.Z), float.MaxValue);
            }
        }

        void Nearby(int s)
        {
            var position = table.Next[s].Position;
            Consider(s, new Vector2(position.X, position.Z), sight2);
        }

        if (candidates is not null)
        {
            foreach (int s in candidates) Nearby(s);
        }
        else
        {
            foreach (int s in UnconsciousSlots(table)) Nearby(s);
        }

        return best;
    }

    /// <summary>
    /// Goal 142's finder (<c>FUN_140598540</c>) with its list B state 101 (<c>isLeaderDown</c>) and the lift row's state 7: the slot of the
    /// character's squad leader when it is not the character itself, not dead, down and one the lift can take
    /// (<see cref="CanBeLifted(CharacterCold)"/>: out cold or crawling, a carriable race, free; engine cap: the original's state 101 also counts a
    /// carried leader), and the character carries nothing (the goal's done state
    /// 48); -1 for none.
    /// </summary>
    public static int LeaderToRescue(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { SquadId: >= 0, Carrying.IsNone: true } cold || world.Squads.Find(cold.SquadId) is not { } squad)
            return -1;

        if (!table.TryResolveNext(squad.Leader, out int l) || l == slot || !table.Next[l].Alive) return -1;
        if (world.ResidentLeash.RefusesPatient(world, cold, l)) return -1;

        return table.Cold(l) is { Medical.Dead: false, InSomething: Locks.HeldState.None } leader && CanBeLifted(leader) ? l : -1;
    }

    /// <summary>
    /// Whether the character carries its own squad's leader, still one goal 142 would lift (<see cref="LeaderToRescue"/>): alive and out cold or
    /// crawling, so not one goal 169 puts down.
    /// </summary>
    internal static bool CarriesLeader(World world, int slot, CharacterCold cold) =>
        cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad && squad.Leader == cold.Carrying
        && world.Characters.TryResolveNext(cold.Carrying, out int l) && l != slot
        && world.Characters.Cold(l) is { Medical: { Dead: false, Incapacitated: true } or { Dead: false, Crawling: true } };

    /// <summary>
    /// Goal 148's body for the rescuer in <paramref name="i"/>: the finder's when the rescuer could lift, someone is down (<paramref name="down"/>,
    /// asked once per beat), goal 106 would lay that body in a bed (<see cref="Locks.BedSystem.WouldPutIn"/>; engine choice, so no body is lifted
    /// only to be put down again) and the bed search finds it a bed; else -1, with why in <paramref name="note"/>.
    /// </summary>
    internal int RescueTarget(World world, int i, CharacterCold cold, HashSet<int> taken, bool anyDown, List<int> downBodies, out BedRescueNote note)
    {
        note = BedRescueNote.NotChosen;
        if (!Rescuing(cold) || !CouldLift(world, cold))
        {
            note = BedRescueNote.CannotLift;
            return -1;
        }

        if (!anyDown)
        {
            note = BedRescueNote.NobodyDown;
            return -1;
        }

        int body = FindRescue(world, i, taken, downBodies, robotsOnly: false);
        if (body < 0) note = BedRescueNote.NoBody;
        else if ((_beds ??= world.SystemOf<Locks.BedSystem>())?.WouldPutIn(world, i, body) == false) (body, note) = (-1, BedRescueNote.NoPutIn);
        else if (RescueBed(world, i, body) is null) (body, note) = (-1, BedRescueNote.NoBed);
        return body;
    }

    /// <summary>
    /// Goal 148's bed search for the rescuer in <paramref name="slot"/> carrying or about to rescue <paramref name="bodySlot"/>: the carrier's
    /// (<see cref="Locks.BedSystem.FindForCarrier(World, int, int)"/>), else, in a world without a bed system, the plain one.
    /// </summary>
    Locks.Fixture? RescueBed(World world, int slot, int bodySlot) =>
        (_beds ??= world.SystemOf<Locks.BedSystem>()) is { } beds
            ? beds.FindForCarrier(world, slot, bodySlot)
            : world.Fixtures.FindBedFor(world, slot, bodySlot, Relations);

    /// <summary>
    /// Whether anyone in the world is knocked out and alive (the rescue finder's first test), asked once per beat so a quiet world runs no finder.
    /// </summary>
    internal static bool AnyDown(CharacterTable table)
    {
        foreach (int s in UnconsciousSlots(table))
            if (table.Next[s].Alive) return true;

        return false;
    }

    /// <summary>
    /// Whether the character is able to lift at all (the lasting part of <see cref="CanCarry"/>): awake, of a race, with a usable left arm, carrying
    /// nothing and not carried, and the rescue row is in its repertoire. A fight, a crouch or lying down pass, so they do not change the rescue
    /// goals' picks; the lift itself waits for them (the chooser starts it, <see cref="RescueGoals"/>).
    /// </summary>
    internal static bool CouldLift(World world, CharacterCold cold) =>
        cold is { Medical: { Incapacitated: false } m, Race: not null } && cold.Carrying.IsNone && cold.CarriedBy.IsNone && LeftArmUsable(m)
        && TaskStart.Eligible(world, cold, TaskType.FindAndRescueIfTheresBeds);

    /// <summary>
    /// Registers the looting and arming goals 177 and 42, the rescue goals 148 and 142 and the put-down goal 169 with the chooser
    /// (<see cref="LootGoals"/>, <see cref="RescueGoals"/>, <see cref="PutDownGoals"/>).
    /// </summary>
    void IDutyGoalOwner.RegisterGoals(DutyGoals goals)
    {
        _lootGoals.Register(goals);
        _rescueGoals.Register(goals);
        new PutDownGoals(this).Register(goals);
    }

    /// <summary>
    /// Adds the looting, arming and rescue goals' picks and act-outs to the world's state hash, while there are any.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        _lootGoals.Hash(ref hasher);
        _rescueGoals.Hash(ref hasher);
    }

    #endregion

}