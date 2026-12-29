using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// Arming: Goal 42 "Don't be unarmed" and its step 8 FIND_WEAPON (docs/game/ai-tasks.md "Finders of the jobs", docs/simulation.md "Carrying, rescue
/// and looting").
/// </summary>
public sealed partial class CarrySystem
{
    #region Arming

    /// <summary>
    /// How near a weapon must be for <c>AI::findWeapon</c> (<b>Verified</b>: squared distance 10000 in each pass).
    /// </summary>
    public const float FindWeaponRange = 100;

    /// <summary>
    /// The finder of the characters walking to a ground item (<see cref="IsPickingUp"/>).
    /// </summary>
    readonly SlotFinder _picking = new();

    /// <summary>
    /// The ground items characters are walking to pick up.
    /// </summary>
    internal static HashSet<int> Claimed(CharacterTable table)
    {
        var claimed = new HashSet<int>();
        foreach (int i in table.Slots(ColdColumn.PickingUpItem))
            if (IsPickingUp(table, i)) claimed.Add(table.Cold(i)!.PickingUpItem!.Value);
        return claimed;
    }

    /// <summary>
    /// <see cref="Claimed(CharacterTable)"/> with the characters found by a finder on the workers: a world of thousands is asked at every pick-up
    /// that starts.
    /// </summary>
    internal HashSet<int> Claimed(World world)
    {
        var table = world.Characters;
        var claimed = new HashSet<int>();
        foreach (int i in _picking.Find(world, ColdColumn.PickingUpItem, IsPickingUp)) claimed.Add(table.Cold(i)!.PickingUpItem!.Value);
        return claimed;
    }

    /// <summary>
    /// Whether the character at <paramref name="i"/> is alive and walking to a ground item to pick up.
    /// </summary>
    static bool IsPickingUp(CharacterTable table, int i) => table.Next[i].Alive && table.Cold(i)?.PickingUpItem is not null;

    /// <summary>
    /// <c>AI::findWeapon</c> (<c>FUN_14099b1d0</c>, docs/game/ai-tasks.md), first pass with a match wins, each within <see cref="FindWeaponRange"/>:
    /// the nearest free weapon on the ground (in a town only one nobody owns or an enemy of the looter does); else a dead body with a weapon; else a
    /// downed living one not of an allied faction, not of the player's side unless <see cref="PlayerFaction.BanditsLoot"/>, that it does not love.
    /// Engine choices: the nearest of the body passes (the original takes its sensed-list order); the accessibility tests are left to the walk. (-1,
    /// -1): none. A pass that asks for many characters while nothing changes between them hands in what the passes test, collected once
    /// (<paramref name="ground"/>: <see cref="FreeGroundWeapons"/>, <paramref name="bodies"/>: <see cref="LootableBodies"/>); with null a pass reads
    /// every ground item or every slot, with the same answer.
    /// </summary>
    internal (int Item, int Body) FindWeapon(World world, PopulationData data, CharacterTable table, int slot, CharacterCold cold,
        HashSet<int> taken, HashSet<int> claimed, IReadOnlyList<Items.GroundItem>? ground = null, IReadOnlyList<int>? bodies = null)
    {
        int item = GroundWeapon(world, data, slot, cold, claimed, ground ?? world.GroundItems.All);
        if (item >= 0) return (item, -1);

        return (-1, BodyWithWeapon(world, table, slot, cold, taken, bodies));
    }

    /// <summary>
    /// The weapons lying on the ground in no item slot, in the registry's order: what <see cref="FindWeapon"/>'s ground pass takes of
    /// <see cref="Items.GroundItems.All"/>, collected once a pass into <paramref name="into"/> (or a new list when null).
    /// </summary>
    internal static List<Items.GroundItem> FreeGroundWeapons(World world, List<Items.GroundItem>? into = null)
    {
        var all = world.GroundItems.All;
        var weapons = into ?? [];
        weapons.Clear();
        for (int k = 0; k < all.Count; k++)
        {
            if (all[k].Item.Type == FcsRecordType.Weapon && all[k].Slot is null) weapons.Add(all[k]);
        }

        return weapons;
    }

    /// <summary>
    /// <see cref="FindWeapon"/>'s ground pass over <paramref name="ground"/> (in the registry's order): the id of the nearest free weapon within
    /// <see cref="FindWeaponRange"/> that nobody walks to; -1: none.
    /// </summary>
    static int GroundWeapon(World world, PopulationData data, int slot, CharacterCold cold, HashSet<int> claimed,
        IReadOnlyList<Items.GroundItem> ground)
    {
        if (ground.Count == 0) return -1;

        var position = world.Characters.Next[slot].Position;
        var at = new Vector2(position.X, position.Z);
        bool inTown = !AiSystem.TownAt(data, world, position).IsNone;
        var sight = world.Sight;
        int item = -1;
        float best = FindWeaponRange * FindWeaponRange;
        for (int k = 0; k < ground.Count; k++)
        {
            var g = ground[k];
            if (g.Item.Type != FcsRecordType.Weapon || g.Slot is not null || claimed.Contains(g.Id)) continue;

            float d2 = Vector2.DistanceSquared(at, new Vector2(g.Position.X, g.Position.Z));
            if (d2 > best) continue;

            // In a town it must lie where the character is (inside the same building, or both outdoors), and be nobody's or an enemy's
            // (FUN_14099b1d0).
            if (inTown && (sight.PlaceAt(g.Position) != sight.PlaceOf(slot)
                || g.OwnedBy >= 0
                    && !(data.Relations.Knows(cold.Faction) && AggroSystem.IsEnemy(data.Relations, cold.Faction, g.OwnedBy))))
                continue;

            (item, best) = (g.Id, d2);
        }

        return item;
    }

    /// <summary>
    /// <see cref="FindWeapon"/>'s body passes over <paramref name="bodies"/> (lootable characters in slot order; null: every slot): the nearest
    /// dead body with a weapon within <see cref="FindWeaponRange"/>, else the nearest downed living one the looter may take from; -1: none.
    /// </summary>
    int BodyWithWeapon(World world, CharacterTable table, int slot, CharacterCold cold, HashSet<int> taken, IReadOnlyList<int>? bodies)
    {
        var next = table.Next;
        var at = new Vector2(next[slot].Position.X, next[slot].Position.Z);
        var memory = world.SystemOf<Dialogue.DialogueSystem>()?.Memory;
        int dead = -1, down = -1;
        float dead2 = FindWeaponRange * FindWeaponRange, down2 = dead2;
        int count = bodies?.Count ?? table.HighWater;
        for (int k = 0; k < count; k++)
        {
            // A slot the list leaves out is not alive or not lootable, which this test passes over too.
            int s = bodies is null ? k : bodies[k];
            if (s == slot || !next[s].Alive) continue;

            // Only a body in reach can win either pass. Leave its inventory untouched until then.
            float d2 = Vector2.DistanceSquared(at, new Vector2(next[s].Position.X, next[s].Position.Z));
            if (d2 > dead2 && d2 > down2) continue;
            if (taken.Contains(s) || table.Cold(s) is not { } body || !CanBeLooted(body)
                || !body.CarriedBy.IsNone || body.IsImprisoned || !HasWeapon(body) || body.Fighter is { IsAnimal: true })
            {
                continue;
            }

            if (body.Medical!.Dead)
            {
                if (d2 <= dead2) (dead, dead2) = (s, d2);
                continue;
            }

            if (d2 > down2 || Friendly(cold, body) || KeptFromBandits(world, body)) continue;
            if (memory?.Find(world, cold.SquadId, table.IdOf(s)) is { } known && (known.Long & Dialogue.MemoryTag.LoveMask) != 0) continue;

            (down, down2) = (s, d2);
        }

        return dead >= 0 ? dead : down;
    }

    /// <summary>
    /// The weapon an 8 FIND_WEAPON order goes for (<see cref="FindWeapon"/> from the character): a ground weapon, or for a character that is not
    /// the player's a body with one; a player character's order takes only the ground pass (engine choice: the player's loot of a body is a
    /// take-all). (-1, -1): none.
    /// </summary>
    (int Item, int Body) OrderedWeapon(World world, int slot, CharacterCold cold)
    {
        if (world.SystemOf<PopulationSystem>() is not { } population) return (-1, -1);

        var table = world.Characters;
        var (item, body) = FindWeapon(world, population.Data, table, slot, cold, Looting(table), Claimed(world));
        return cold.IsPlayer ? (item, -1) : (item, body);
    }

    /// <summary>
    /// The 8 FIND_WEAPON order's check (docs/modding.md "Ordering characters"): gone once the character carries a weapon (or is an animal) or the
    /// finder finds none; waits while it cannot pick up (down, caged, carried, carrying, no inventory).
    /// </summary>
    OrderCheck FindWeaponCheck(World world, int slot, CharacterCold cold)
    {
        if (HasWeapon(cold) || OrderedWeapon(world, slot, cold) is (< 0, < 0)) return OrderCheck.Gone;

        bool free = cold.CarriedBy.IsNone && cold.Carrying.IsNone;
        bool able = cold is { Medical.Incapacitated: false, Inventory: not null, IsImprisoned: false } && free;
        return able ? OrderCheck.Run : OrderCheck.Blocked();
    }

    /// <summary>
    /// Starts the 8 FIND_WEAPON order's step: the pick-up (row 3, <see cref="Items.PickUps"/>, which wears a weapon into a free slot) of the ground
    /// weapon the finder picks, a walk to it or the take within reach; else the loot of the body it picks (row 8, the AI's loot).
    /// </summary>
    void StartFindWeapon(World world, int slot, CharacterCold cold)
    {
        var (item, body) = OrderedWeapon(world, slot, cold);
        var table = world.Characters;
        if (item >= 0)
        {
            var at = world.GroundItems.Find(item)!.Position;
            var task = Items.PickUps.InReach(table.Next[slot].Position, at) ? CharacterTask.Idle : CharacterTask.GoTo;
            TaskStart.Start(world, slot, new TaskRequest(task, TaskType.Pickup, TaskSource.Order) { Point = at, Detail = item });
            return;
        }

        if (body >= 0)
            Start(world, slot, CharacterTask.Loot, TaskType.FindWeapon, TaskSource.Order, table.IdOf(body), CharacterTask.Idle);
    }

    #endregion
}