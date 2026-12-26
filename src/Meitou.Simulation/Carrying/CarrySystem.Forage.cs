using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// The foraging job and the Rescue Allies option (docs/game/ai-tasks.md "Perma-jobs" and "Squad AI options").
/// </summary>
public sealed partial class CarrySystem
{
    #region Foraging

    /// <summary>
    /// Seconds the forager works at the body before it takes (<b>Verified</b>, <c>Task_Loot_ResourcesWeHaveStorageFor</c> update
    /// <c>FUN_14034e2a0</c>: the timer must pass <c>DAT_14168a254</c> = 3).
    /// </summary>
    public const float ForageSeconds = 3;

    /// <summary>
    /// The foraging job's finder (238 "Foraging animals", <c>FUN_1408ce3a0</c>; a pure read; the decision step's <see cref="CarryJobs"/>): with no
    /// fight in the forager's squad, the nearest downed animal within its sight that is not carried, not looted by another (<paramref name="taken"/>)
    /// and holds an item one of the forager's faction's complete storages accepts (<see cref="Storable"/>), of a faction that is not real or that the
    /// forager regards as an enemy (<see cref="Forageable"/>); -1 for none. The forager loots it (<see cref="CharacterTask.Loot"/>: the walk, then
    /// <see cref="ForageTake"/>).
    /// </summary>
    int FindForage(World world, int i, HashSet<int> taken) => FindForage(world, i, taken, null);

    /// <summary>
    /// <see cref="FindForage(World, int, HashSet{int})"/> scanning a pre-collected list of lootable animal slots when supplied.
    /// </summary>
    int FindForage(World world, int i, HashSet<int> taken, List<int>? candidates)
    {
        var table = world.Characters;
        var next = table.Next;
        var cold = table.Cold(i)!;
        if (cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad && CharacterFacts.SquadFighting(table, squad)) return -1;
        float range = AggroSystem.RangeOf(cold, Settings.Sight), best2 = range * range;
        int best = -1;
        var at = new Vector2(next[i].Position.X, next[i].Position.Z);
        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        if (candidates is not null)
        {
            for (int k = 0; k < candidates.Count; k++)
            {
                int s = candidates[k];
                if (s == i || table.Cold(s) is not { } animal || !Forageable(world, memory, i, cold, s, animal)) continue;
                if (PursuitSystem.PathImpossible(cold, table.IdOf(s), world.Tick)) continue;
                float d2 = Vector2.DistanceSquared(at, new Vector2(next[s].Position.X, next[s].Position.Z));
                if (d2 <= best2 && (best < 0 || d2 < best2) && Storable(world, cold, next[i].Position, animal) is not null)
                {
                    best = s;
                    best2 = d2;
                }
            }

            return best;
        }

        for (int s = 0; s < table.HighWater; s++)
        {
            if (s == i || !next[s].Alive || taken.Contains(s) || table.Cold(s) is not { } animal) continue;
            if (!(animal.Fighter?.IsAnimal ?? animal.Appearance?.Animal is not null) || !CanBeLooted(animal) || !animal.CarriedBy.IsNone
                || animal.InSomething != Locks.HeldState.None || !animal.Inventory!.All().Any() || !Forageable(world, memory, i, cold, s, animal))
            {
                continue;
            }
            // the give-up list (AITaskSytem::isPathImpossible, FUN_1408ce3a0)
            if (PursuitSystem.PathImpossible(cold, table.IdOf(s), world.Tick)) continue;
            float d2 = Vector2.DistanceSquared(at, new Vector2(next[s].Position.X, next[s].Position.Z));
            if (d2 <= best2 && (best < 0 || d2 < best2) && Storable(world, cold, next[i].Position, animal) is not null)
            {
                best = s;
                best2 = d2;
            }
        }
        return best;
    }

    /// <summary>
    /// Collects all alive, uncarried, lootable animal slots with non-empty inventories not in <paramref name="taken"/> in ascending slot order.
    /// </summary>
    internal static void CollectForageBodies(CharacterTable table, HashSet<int> taken, List<int> bodies)
    {
        bodies.Clear();
        var next = table.Next;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!next[s].Alive || taken.Contains(s) || table.Cold(s) is not { } animal) continue;
            if (!(animal.Fighter?.IsAnimal ?? animal.Appearance?.Animal is not null) || !CanBeLooted(animal) || !animal.CarriedBy.IsNone
                || animal.InSomething != Locks.HeldState.None || !animal.Inventory!.All().Any())
                continue;

            bodies.Add(s);
        }
    }

    /// <summary>
    /// The finder's faction test (<c>FUN_1408ce3a0</c>, <b>Verified</b> by decompile): the forager regards the animal as an enemy (its slot 125 with
    /// the disguise flag clear), or the animal's faction is not real (faction <c>+0x1d0</c>).
    /// </summary>
    bool Forageable(World world, Dialogue.SquadMemory? memory, int i, CharacterCold cold, int s, CharacterCold animal) =>
        CharacterFacts.RegardsEnemy(world, memory, Relations, i, cold, s, animal, disguise: false)
        || Relations is { } r && r.Contains(animal.Faction) && r.Factions[animal.Faction] is { NotReal: true };

    /// <summary>
    /// The forager at its body (<c>Task_Loot_ResourcesWeHaveStorageFor</c> update, <c>FUN_14034e2a0</c>, docs/game/carry-loot.md "Foraging take"): it
    /// works (the medic clip) for <see cref="ForageSeconds"/>, then takes the units of the one item kind <see cref="Storable"/> finds, and the task
    /// ends; no crime, theft mark or money. Butchering follows from the death items leaving the body.
    /// </summary>
    void ForageTake(World world, CharacterTable table, int i, int t, float dt)
    {
        var cold = table.Cold(i)!;
        var victim = table.Cold(t)!;
        if (victim.InSomething != Locks.HeldState.None)
        {
            End(world, i);
            return;
        }
        if (cold.LiftTime < 0) cold.LiftTime = 0;
        cold.LiftTime += dt;
        if (cold.LiftTime <= ForageSeconds) return;
        int death = DeathUnits(victim.Inventory!);
        int moved = ForageMove(cold, table.Next[i].Position, victim, world);
        Butcher(world, i, t, death);
        Looted(world, table, i, t, moved, 0, crime: false);
        End(world, i);
    }

    /// <summary>
    /// Moves every unit of the first storable item's kind that fits from the animal's own inventory (not its backpack's: the original's pick by kind
    /// searches the inventory only) to the forager, one unit at a time: into its worn bag when that takes a unit, else its inventory, and stops when
    /// that place is full. Returns the units moved.
    /// </summary>
    int ForageMove(CharacterCold forager, Vector3 at, CharacterCold animal, World world)
    {
        if (Storable(world, forager, at, animal) is not { } first || forager.Inventory is not { } mine) return 0;
        var from = animal.Inventory!;
        bool? toBag = null;
        int moved = 0;
        foreach (var item in from.Items.Where(x => x.Record == first.Record && !x.LockedOn && InventoryCommands.IsMovableSection(x.Section)).ToList())
        {
            int units = 0;
            bool worn = false;
            if (toBag != false && (units = InventoryCommands.MoveInto(from, item, 0, mine, bagFirst: true, out _, forager, bagOnly: true)) > 0)
                toBag = true;
            if (toBag != true && from.Items.Contains(item)
                && (units = InventoryCommands.MoveInto(from, item, 0, mine, bagFirst: false, out worn, forager)) > 0)
                toBag = false;
            moved += units;
            if (worn) Assembly?.RefreshEquipment(forager);
            if (from.Items.Contains(item)) break;   // that place is full
        }
        return moved;
    }

    /// <summary>
    /// The first item of <paramref name="animal"/> (its inventory, then its backpack's) that has somewhere to go (<c>FUN_140998950</c> over
    /// <c>FUN_14059acd0</c>, <b>Verified</b> decompile): a complete function 2 storage building (its vfunc <c>0x2f8</c> cast) of the forager's
    /// faction within the AI's range (<see cref="Construction.ConstructionSystem.SourceRangeSquared"/>, 3D) that takes it
    /// (<see cref="Meitou.Data.Gameplay.Construction.MachineData.Accepts"/>, engine stand-in for its <c>canHaveSomeOfThese</c>: free room is not
    /// tested) and the storage filters let the forager put it in (<see cref="IStorageFilter"/>); null: none.
    /// </summary>
    static ItemInstance? Storable(World world, CharacterCold forager, Vector3 at, CharacterCold animal)
    {
        var inventory = animal.Inventory!;
        var stores = world.Machines.Stores;
        foreach (var item in inventory.Items.Concat(inventory.Backpack?.Contents?.Items ?? []))
            for (int k = 0; k < stores.Count; k++)
            {
                var m = stores[k];
                if (m.Data.IsStorageBuilding && m.Data.Accepts(item.Record, item.Type)
                    && Vector3.DistanceSquared(m.Position, at) <= Construction.ConstructionSystem.SourceRangeSquared
                    && world.Buildings.Find(m.Site) is { Complete: true } site && site.Owner == forager.Faction
                    && world.StorageAllows(forager, m.Site, StorageUse.Put, item.Record))
                    return item;
            }
        return null;
    }

    /// <summary>
    /// A loaded 238 Foraging animals entry's score in the second list (<c>FUN_14060fd80</c>, <b>Verified</b>): the row's desire (AI slot 62
    /// <c>FUN_140597ae0</c>: 1 while the posture is 0, else 0) times its finder's value (<c>FUN_1408ce3a0</c>: 1.0 with a body found, else 0;
    /// <see cref="FindForage"/>).
    /// </summary>
    internal float ForageEntryScore(World world, int slot)
    {
        var cold = world.Characters.Cold(slot)!;
        if (!CharacterFacts.PostureZero(cold)) return 0;

        return cold.Inventory is not null && FindForage(world, slot, Looting(world.Characters)) >= 0 ? 1 : 0;
    }

    /// <summary>
    /// Whether a loaded 238 Foraging animals entry can start: a forager that can carry, not fleeing, whose finder finds a body (<see cref="FindForage"/>),
    /// as row 238's plan loots the finder's pick (its effect 148), not the saved body.
    /// </summary>
    OrderCheck ForageEntryCheck(World world, int slot, CharacterCold cold)
    {
        if (cold.Fleeing || cold.Inventory is null || !CanCarry(world, cold, TaskType.LootAnimalsJob)) return OrderCheck.Blocked();

        return FindForage(world, slot, Looting(world.Characters)) >= 0 ? OrderCheck.Run : OrderCheck.Blocked();
    }

    /// <summary>
    /// Starts a loaded 238 Foraging animals entry: the forage loot of the body its finder picks now (serial).
    /// </summary>
    void StartForageEntry(World world, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        int body = cold.Inventory is null ? -1 : FindForage(world, slot, Looting(table));
        if (body < 0) return;

        var forage = Start(world, slot, CharacterTask.Loot, TaskType.LootAnimalsJob, Ai.TaskSource.Order, table.IdOf(body), CharacterTask.Idle);
        if (forage) cold.Foraging = true;
    }

    /// <summary>
    /// The bodies being looted now (by slot).
    /// </summary>
    internal static HashSet<int> Looting(CharacterTable table)
    {
        var taken = new HashSet<int>();
        foreach (int i in table.TaskSlots(CharacterTask.Loot))
            if (table.Next[i].Alive && table.TryResolveNext(table.Cold(i)!.CarryTarget, out int busy))
                taken.Add(busy);
        return taken;
    }

    /// <summary>
    /// Whom a rescuer's rescue job takes in (the character finder <c>FUN_1408cd2d0</c>, <b>Verified</b>): the sensed entries tagged ALLY (the looker
    /// does not regard them as enemies and <see cref="Friendly"/> holds: its own or an allied faction), and for a player character also, unless
    /// <see cref="SquadAi.Rescue"/> (the global +0x112; the rescuer's squad's own options when a mod set them,
    /// <see cref="SquadAiRules.For"/>) is on, its own faction only. A player character's rescue AI never automatically picks up another human
    /// faction's character (even when allied or in a coalition). An NPC rescuer has no faction test, so allied factions' bodies count for it without
    /// the option.
    /// </summary>
    bool Rescues(World world, CharacterCold rescuer, CharacterCold body) =>
        body.Faction == rescuer.Faction
        || (!rescuer.IsPlayer || !body.IsPlayer && (SquadAiRules.For(world, rescuer) & SquadAi.Rescue) != 0) && Friendly(rescuer, body);

    #endregion
}