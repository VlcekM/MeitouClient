using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Set Free (110, Task_ReleasePrisoner): the nearest of the characters (the selection when empty) who may walks to <see cref="Prisoner"/>'s cage and
/// lets it out; refused while the cage is locked. Out of another faction's cage it is a crime like lifting the prisoner out.
/// </summary>
public sealed record SetFreeOrder(IReadOnlyList<CharacterId> Characters, CharacterId Prisoner) : OrderCommand;

/// <summary>
/// Get in (107, Task_UseCage): the nearest of the characters (the selection when empty) who may walks into the free, unlocked <see cref="Cage"/> and
/// is imprisoned there.
/// </summary>
public sealed record GetInCageOrder(IReadOnlyList<CharacterId> Characters, string Cage) : OrderCommand;

/// <summary>
/// The cage verbs of a clicked cage (docs/game/ui-input.md "Context menu verbs", cage rows): Set Free and Get in. Put in is
/// <see cref="Crime.PutInCageOrder.Cage"/>, Pick Lock of an empty cage <see cref="PickLockOrder.Cage"/>, Use Tools and Use Strength
/// <see cref="ForceLockOrder"/>.
/// </summary>
public sealed partial class LockSystem
{
    /// <summary>
    /// The Set Free order: a player character frees a conscious prisoner from its cage.
    /// </summary>
    void SetFreeInput(World world, SetFreeOrder order)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(order.Prisoner, out int p) || table.Cold(p) is not { IsImprisoned: true, InWhat: { } where } pc
                || world.Fixtures.Find(where) is not { } cage)
            return;

        if (!Conscious(pc)) return;
        int best = NearestWorker(world, order, order.Characters, cage, TaskType.ReleasePrisoner);
        if (best >= 0)
            StartWork(world, best, CharacterTask.GoTo, TaskType.ReleasePrisoner, cage.Id, order.Prisoner, queued: order.Queued);
    }

    /// <summary>
    /// Whether a character is conscious (Set Free's precondition 125).
    /// </summary>
    static bool Conscious(CharacterCold c) => CharacterFacts.Conscious(c);   // Set Free's precondition 125

    /// <summary>
    /// The Get In order: the nearest player character able to gets into the free cage.
    /// </summary>
    void GetInInput(World world, GetInCageOrder order)
    {
        var table = world.Characters;
        if (world.Fixtures.Find(order.Cage) is not { Kind: FixtureKind.Cage } cage || !FixtureRegistry.IsFree(table, cage))
            return;

        int best = NearestWorker(world, order, order.Characters, cage, TaskType.UseCage);
        if (best < 0 || !table.Cold(best)!.Carrying.IsNone) return;
        var point = OrderEntry.AtBuilding(world, order, cage.Position);
        StartWork(world, best, CharacterTask.GoTo, TaskType.UseCage, cage.Id, queued: order.Queued, point: point);
    }

    /// <summary>
    /// The slot of the player's free, awake, uncarried character whose repertoire has <paramref name="row"/> nearest <paramref name="where"/> among
    /// <paramref name="who"/> (the selection of <paramref name="order"/>'s seat when empty); -1 when none.
    /// </summary>
    static int NearestWorker(World world, SimCommand order, IReadOnlyList<CharacterId> who, Fixture where, TaskType row)
    {
        var table = world.Characters;
        int best = -1;
        float bestDistance = float.MaxValue;
        foreach (var id in world.Ordered(order, who))
        {
            if (!table.TryResolveNext(id, out int s) || table.Cold(s) is not { Medical.Incapacitated: false, IsImprisoned: false } c
                    || !c.CarriedBy.IsNone
                || !TaskStart.Eligible(world, c, row)) continue;
            float d = Vector2.Distance(Flat(table.Next[s].Position), Flat(where.Position));
            if (d < bestDistance) (best, bestDistance) = (s, d);
        }

        return best;
    }

    /// <summary>
    /// Whether a character walking to a fixture's spot <paramref name="at"/> was given another order (a new goal) or its path failed. Its goal may
    /// lie off the spot by the floor search of <see cref="MovementSystem.GoToFloor"/>.
    /// </summary>
    static bool Redirected(in CharacterHot n, Vector2 at, float reach) =>
        n.Task != (byte)CharacterTask.GoTo || Vector2.Distance(n.Goal, at) > MathF.Max(reach, IWalkability.FloorSearch);

    /// <summary>
    /// Clears a character's lock work.
    /// </summary>
    static void ClearWork(CharacterCold c)
    {
        c.PickingLock = null;
        c.Shackles = null;
        c.ForcingLock = null;
        c.DoorJob = null;
        c.Freeing = CharacterId.None;
        c.EnteringCage = null;
    }

    /// <summary>
    /// 219 Removing Shackles (<c>Task_TakeOffCuffs</c>, <b>Verified</b>: its update queues <c>Character::setChainedMode(self, false)</c>,
    /// <c>FUN_14032e590</c>): the worn locked-armour item, in the boots section else the body one, is destroyed whatever its lock state (the
    /// inventory's <c>removeItemAutoDestroy</c>, <b>Verified</b>), so a prisoner re-shackled and freeing itself again leaves no pile (#1716). The
    /// planner's chained flag (<c>+0x320</c>) is read as wearing such an item.
    /// </summary>
    internal void TakeOffCuffs(World world, CharacterCold c)
    {
        if (c.Inventory is not { } inv) return;

        var cuffs = inv.Items.FirstOrDefault(i => i.IsLocked && i.Section == "boots")
                ?? inv.Items.FirstOrDefault(i => i.IsLocked && i.Section == "armour");
        if (cuffs is null) return;

        inv.Items.Remove(cuffs);
        Assembly?.RefreshEquipment(c);
    }

    /// <summary>
    /// Worn shackles leave the equipment: into the wearer's inventory, else onto the ground at <paramref name="at"/> (engine choice for the
    /// player's drag out of the slot, <see cref="TakeOffShacklesOrder"/>).
    /// </summary>
    internal void TakeOff(World world, CharacterCold c, Items.ItemInstance cuffs, Vector3 at)
    {
        var inv = c.Inventory!;
        inv.Items.Remove(cuffs);
        cuffs.Section = "main";
        if (!inv.Add(cuffs)) world.GroundItems.Drop(cuffs, at, 0);
        Assembly?.RefreshEquipment(c);
    }

    /// <summary>
    /// Each tick: a character in reach of the cage it was sent to lets its prisoner out or gets in; one given another order, downed or gone gives up.
    /// </summary>
    void CageWorkers(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        foreach (int s in table.Slots(ColdColumn.CageWork))
        {
            if (!next[s].Alive || table.Cold(s) is not { } c || c.Freeing.IsNone && c.EnteringCage is null) continue;
            Fixture? cage = null;
            if (!c.Freeing.IsNone)
            {
                cage = table.TryResolveNext(c.Freeing, out int p) && table.Cold(p) is { IsImprisoned: true, InWhat: { } where }
                        ? world.Fixtures.Find(where) : null;
            }
            else if (world.Fixtures.Find(c.EnteringCage!) is { Kind: FixtureKind.Cage } entering && FixtureRegistry.IsFree(table, entering))
                cage = entering;
            if (cage is null || c.Medical is { Incapacitated: true } || !c.CarriedBy.IsNone || c.IsImprisoned || !c.Carrying.IsNone
                    && c.EnteringCage is not null)
            {
                c.Freeing = CharacterId.None;
                c.EnteringCage = null;
                continue;
            }

            if (!AtWorkSpot(world, cage, next[s], out var at, out float reach))
            {
                // Still walking; another order (a new goal) or a failed path ends it.
                if (Redirected(next[s], at, reach))
                {
                    c.Freeing = CharacterId.None;
                    c.EnteringCage = null;
                }

                continue;
            }

            if (next[s].Task == (byte)CharacterTask.GoTo) AtWork(world, s);
            if (c.Freeing.IsNone)
            {
                c.EnteringCage = null;
                if (cage.Lock is { EffectivelyLocked: true })
                {
                    if (c.IsPlayer) Say(world, c, "It's locked.");
                    continue;
                }

                world.Fixtures.GetIn(world, table.IdOf(s), cage);
                continue;
            }

            var prisoner = c.Freeing;
            c.Freeing = CharacterId.None;

            if (!table.TryResolveNext(prisoner, out int ps) || table.Cold(ps) is not { } pc) continue;

            // A locked cage of its own faction is opened by the release itself (Task_ReleasePrisoner clears the lock, Verified); another faction's
            // must be opened first, unless its lock does not keep this prisoner in (FixtureRegistry.LocksIn).
            if (cage.Owner != c.Faction && FixtureRegistry.LocksIn(world, cage, pc))
            {
                if (c.IsPlayer) Say(world, c, "It's locked.");
                continue;
            }

            if (!Conscious(pc)) continue;

            // Letting a prisoner out of another faction's cage is the crime of lifting it out (FixtureRegistry.LiftOut): a pending code 7 against the
            // cage's owner, unless it is a torture rack left unlocked for voluntary use.
            if (cage.Owner >= 0 && cage.Owner != c.Faction && !FixtureRegistry.VoluntaryRack(cage))
                Crimes?.SetPending(world, s, CrimeCode.Terrorism, cage.Owner, prisoner, CrimeSystem.MinTimer);

            if (FreeBy(world, table.IdOf(s), c.Faction, prisoner, Crimes))
                world.EmitSound(SoundKind.Unlocked, s, next[s].Position);
        }
    }

    /// <summary>
    /// How long the access pass of a released prisoner lasts, in game hours (<c>DAT_1416c18b0</c>, 60 minutes; <b>Verified</b>).
    /// </summary>
    internal const double AccessPassHours = 1;

    /// <summary>
    /// The start of Task_ReleasePrisoner (<c>FUN_1403570a0</c>, Verified): the prisoner is marked freed (status <c>+0xea</c>, set unconditionally;
    /// the status update drops it outside every town, <see cref="Crime.ArrestSystem"/>), released, then a releaser of a faction that books bounties
    /// tells it it may go (event 46 from the releaser), else a releaser of the player's faction is thanked (event 13 from the prisoner); in those two
    /// cases the prisoner gets order 133 (<see cref="FreedPrisoner"/>). With <see cref="World.FreedSlaveFix"/> (Meitou fix) an NPC slave a
    /// player-faction releaser frees stops obeying its owner and becomes an escaped slave (a player-faction slave has no thanks-and-escape dialogue and keeps its
    /// Obedient Slave job). The prisoner's squad drops its TEMP_ENEMY tags on everyone (<c>FUN_140671e70</c>), the
    /// releaser's squad drops every short-term tag on the prisoner (<c>FUN_1406787d0</c>), and every releaser gives the prisoner an access pass
    /// (<see cref="CharacterCold.AccessPassUntil"/>).
    /// </summary>
    internal static bool FreeBy(World world, CharacterId releaser, int faction, CharacterId prisoner, CrimeSystem? crimes) =>
        FreeBy(world, releaser, faction, prisoner, crimes, CrimeEndReason.Released);

    /// <summary>
    /// Frees a prisoner, carrying the cause through to any bounty clearing.
    /// </summary>
    internal static bool FreeBy(World world, CharacterId releaser, int faction, CharacterId prisoner, CrimeSystem? crimes, CrimeEndReason reason)
    {
        if (world.Characters.TryResolveNext(prisoner, out int p) && world.Characters.Cold(p) is { } pc) pc.Freed = true;
        if (!world.Fixtures.Release(world, prisoner, faction, crimes, jailer: true, reason)) return false;
        world.Fixtures.NoteHeld(world, prisoner, HeldCause.Released, releaser);

        if (world.Characters.Cold(p) is { } released) released.AccessPassUntil = world.GameHours + AccessPassHours;

        var talk = world.SystemOf<Dialogue.DialogueSystem>();
        StayFreeIfSlave(world, faction, prisoner, talk);

        // The release message goes with Create_Character on the interface, for a player-faction prisoner with no slave state.
        if (world.Characters.Cold(p) is { IsPlayer: true, SlaveState: 0 })
            world.EmitSound(SoundKind.ReleasedFromPrison, p, world.Characters.Next[p].Position);
        bool books = crimes?.Factions.Books(faction) == true;
        if (world.Characters.TryResolveNext(releaser, out int r) && talk is not null)
        {
            talk.Forgive(world, p, releaser);   // the prisoner forgives the releaser (FUN_14067aca0, both orders)
            if (world.Characters.Cold(p) is { SquadId: >= 0 } freed) talk.Memory.ClearShortOfAll(freed.SquadId, Dialogue.MemoryTag.TempEnemy);
            if (books) talk.Forgive(world, r, prisoner);
            if (world.Characters.Cold(r) is { SquadId: >= 0 } guard) talk.Memory.ClearShort(guard.SquadId, prisoner);
        }

        if (books)
            world.Defer(new Dialogue.DialogueEvent(releaser, prisoner, PrisonerFreeToGo) { Tick = world.Tick + 1 });
        else if (world.Players.IsPlayed(faction))
            world.Defer(new Dialogue.DialogueEvent(prisoner, releaser, UnlockMyCageOrShackles) { Tick = world.Tick + 1 });

        // In those two cases the prisoner is also ordered 133 (queue cleared); the hold is cleared already, so its leave finds no cage.
        if (books || world.Players.IsPlayed(faction)) FreedPrisoner.Give(world, p);

        return true;
    }

    /// <summary>
    /// Runs <see cref="StayFree"/> when a player faction frees an NPC slave under <see cref="World.FreedSlaveFix"/> (releasing it from a cage, or
    /// picking, cutting or breaking its cage's lock or its shackles), marking it freed so it leaves the slave squad and stays out of cages (#2693).
    /// Skipped while the slave is still held in a locked cage (its shackles undone before its cage). Still in an unlocked cage, it is not tagged an
    /// escaped slave here (<see cref="FixtureRegistry.TagEscaped"/>), so the owner's slavers near the cage do not take it up again at once; the
    /// escape rules of <see cref="Crime.ArrestSystem"/> tag it as any slave (seen escaping, out of its owner's reach, or with no owner out of an
    /// owned cage).
    /// </summary>
    static void StayFreeIfSlave(World world, int workerFaction, CharacterId prisoner, Dialogue.DialogueSystem? talk = null)
    {
        if (!world.FreedSlaveFix || !world.Players.IsPlayed(workerFaction)) return;
        if (!world.Characters.TryResolveNext(prisoner, out int p) || world.Characters.Cold(p) is not { IsPlayer: false, SlaveState: 1 } slave)
            return;
        if (slave.IsImprisoned && slave.InWhat is { } cageId && world.Fixtures.Find(cageId) is { } cage && FixtureRegistry.LocksIn(world, cage, slave))
            return;

        slave.Freed = true;
        StayFree(world, talk ?? world.SystemOf<Dialogue.DialogueSystem>(), prisoner, slave, tagEscaped: !slave.IsImprisoned);
    }

    /// <summary>
    /// <see cref="World.FreedSlaveFix"/>: the freed NPC slave stops obeying its owner and leaves its slave squad for one of its own, as DA 28's split
    /// does (<see cref="Dialogue.DialogueSystem.Separate"/>). Its thanks line's <c>change AI</c> (<c>Escaping slave- run away solo</c>) then runs it
    /// alone: left in the shop's slave squad, the package went to the squad, whose leader may still sit caged, so the freed slave stood (#2054). When
    /// <paramref name="tagEscaped"/> is true it also becomes an escaped slave (<see cref="FixtureRegistry.TagEscaped"/>, state 2, the owner kept), as
    /// the original makes it only once a looker of its owner's faction sees it run (#2144).
    /// </summary>
    static void StayFree(World world, Dialogue.DialogueSystem? talk, CharacterId prisoner, CharacterCold slave, bool tagEscaped = true)
    {
        Kidnap.ObedientSlave.Disobey(world, slave);
        talk?.Separate(world, prisoner);
        if (tagEscaped) FixtureRegistry.TagEscaped(world, slave);
    }
}
