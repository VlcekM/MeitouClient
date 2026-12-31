using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// NPC looting: goal 177 "Looting the dead" and its step Task_Loot_AI (docs/game/carry-loot.md "NPC looting", docs/simulation.md "Carrying, rescue
/// and looting").
/// </summary>
public sealed partial class CarrySystem
{
    #region NPC looting

    /// <summary>
    /// How near a body must be for the finder (<b>Observed</b>: squared distance 10000, <c>FUN_14099ae10</c>).
    /// </summary>
    public const float ScavengeRange = 100;

    /// <summary>
    /// Seconds at the body before the take (<b>Observed</b>, <c>Task_Loot_AI</c> update): 8, an animal 20; a weapon grab at 0.8.
    /// </summary>
    public const float NpcLootSeconds = 8, NpcLootAnimalSeconds = 20, NpcWeaponGrabSeconds = 0.8f;

    /// <summary>
    /// A looter whose hunger floor is below this takes only food (<b>Observed</b>, the start's slot 0x348 test).
    /// </summary>
    public const float FoodOnlyFloor = 2.8f;

    /// <summary>
    /// Seconds at the body before a law-enforcement looter confiscates (<b>Observed</b>, <c>Task_Loot_AI</c> update: the 0.8 s branch).
    /// </summary>
    public const float ConfiscateSeconds = 0.8f;

    /// <summary>
    /// The sections a looted weapon can be worn in.
    /// </summary>
    static readonly string[] WeaponSections = ["back", "hip"];

    /// <summary>
    /// The finder of <see cref="LootableBodies"/>.
    /// </summary>
    readonly SlotFinder _lootable = new();

    /// <summary>
    /// Goal 177's finder (<c>FUN_14099ae10(ai, 0)</c>): within <see cref="ScavengeRange"/> in 3D (<c>FUN_14099ae10</c> :42, :88), not carried, not
    /// worked by a squad mate (the squad's goal list) and not tagged <see cref="MemoryTag.Looted"/> by the looter's squad; first the dead, then the
    /// downed living of factions neither its own nor allied (the kidnap finder's masks), not of a player's faction unless
    /// <see cref="PlayerFaction.BanditsLoot"/>, whom <see cref="ScrewsOver"/> allows. Engine choices: the nearest of each pass (the original takes
    /// its sensed-list order); the dead pass has no faction test, so a body of the looter's own faction is looted too (Verified). -1: none.
    /// </summary>
    internal int LootTarget(World world, CharacterTable table, int slot, CharacterCold cold, SquadGoals goals, List<int> bodies, SquadMemory? memory)
    {
        var next = table.Next;
        var at = next[slot].Position;
        int dead = -1, down = -1;
        float dead2 = ScavengeRange * ScavengeRange, down2 = dead2;
        foreach (int s in bodies)
        {
            if (s == slot || !next[s].Alive) continue;

            float d2 = Vector3.DistanceSquared(at, next[s].Position);   // Ogre squaredDistance: full 3D, strict bound
            if (d2 > down2 && d2 > dead2) continue;

            // no imprisoned test in either pass (FUN_14099ae10): a downed prisoner in a cage is scavenged
            if (table.Cold(s) is not { } body || !CanBeLooted(body) || !body.CarriedBy.IsNone) continue;

            // The squad's goal list is walked only for a body in range (the tests are reads, so their order does not change the pick).
            if (goals.Working(cold.SquadId, table.IdOf(slot), GoalTarget.Of(table.IdOf(s))) > 0) continue;
            if (memory is not null && memory.HasShort(world, cold.SquadId, table.IdOf(s), MemoryTag.Looted)) continue;
            if (body.Medical!.Dead)
            {
                if (d2 <= dead2 && Reachable(world, slot, s)) (dead, dead2) = (s, d2);
                continue;
            }
            if (d2 > down2 || KeptFromBandits(world, body) || !Reachable(world, slot, s)
                || !ScrewsOver(world, slot, cold, s, body, memory))
                continue;
            (down, down2) = (s, d2);
        }
        return dead >= 0 ? dead : down;
    }

    /// <summary>
    /// The bodies the characters are lifting or looting, in the squad's goal list (<see cref="SquadGoals"/>).
    /// </summary>
    void IGoalSource.Publish(World world, SquadGoals goals)
    {
        // A finder asks for the list per character, so the bodies' own column is walked, not every slot (the task column names no dead slot).
        var table = world.Characters;
        var tasks = table.NextTaskColumn;
        foreach (int i in table.Slots(ColdColumn.CarryTarget))
        {
            if (tasks[i] is (byte)CharacterTask.PickUp or (byte)CharacterTask.Loot && table.Cold(i) is { CarryTarget.IsNone: false } c)
                goals.Add(c.SquadId, table.IdOf(i), GoalTarget.Of(c.CarryTarget));
        }
    }

    /// <summary>
    /// The lootable characters (carried ones too: a looter that starts may drop its load), in slot order: what <see cref="LootTarget"/> tests,
    /// collected once a pass.
    /// </summary>
    internal List<int> LootableBodies(World world) =>
        [.. _lootable.Find(world, new SlotGate(PostureBits.Incapacitated, ColdColumn.Carried), IsLootable)];

    /// <summary>
    /// Whether the character at <paramref name="s"/> is alive in the table and lootable (<see cref="CanBeLooted"/>).
    /// </summary>
    static bool IsLootable(CharacterTable table, int s) => table.Next[s].Alive && table.Cold(s) is { } body && CanBeLooted(body);

    /// <summary>
    /// Whether the looter at <paramref name="slot"/> stands where its loot of the body at <paramref name="body"/> takes (the loot's reach,
    /// <see cref="ArrivalReach"/>), from the last tick's places: state 1 of goals 177's and 42's body for the parallel think (<see cref="LootGoals"/>).
    /// </summary>
    internal bool AtBody(World world, int slot, int body)
    {
        var previous = world.Characters.Previous;
        return InReach(world, previous[slot], previous[body], ArrivalReach(world, previous[slot], world.Characters.Cold(body)!));
    }

    /// <summary>
    /// The finder's two per-body tests, both passes (<c>FUN_14099ae10</c>, <b>Verified</b>): <c>FUN_140597160</c>
    /// (DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS: the gate codes of the two match, or the route between them is open,
    /// <see cref="Locks.LockSystem.NotBlocked"/>) and <c>FUN_140597030</c> (<c>AI::isDestinationAccessible</c>: a body in a building the looter is
    /// not in needs that building to have an open door, <c>Building::hasAnOpenDoor</c>; a human looter's "may use it" test, slot 0x328, is always
    /// true). Not modelled: the building-link branch of the first, the animal looter's slot 0x328, a body in a part building with a parent.
    /// </summary>
    internal static bool Reachable(World world, int looter, int body)
    {
        var next = world.Characters.Next;
        if (world.SystemOf<Locks.LockSystem>() is { } locks && !locks.NotBlocked(world, next[looter].Position, next[body].Position)) return false;
        return world.Sight.BuildingOf(body) is not { } building || world.Sight.BuildingOf(looter) == building || world.Fixtures.HasOpenDoor(building);
    }

    /// <summary>
    /// <c>Character::shouldIScrewThisGuyOver</c> (<c>FUN_14059a7b0</c>, <b>Verified</b>), the only test of a downed body in the loot finder (no
    /// friendliness filter before it): the dialogue system's DC 54 (personality, slave owner; docs/game/dialogue.md). Without it: yes when either is
    /// a bandit; no for the same class; no when friendly; yes when the looter's slave owner is the target's faction; no when its squad loves the
    /// target, yes when it hates it; yes when the target is dead.
    /// </summary>
    bool ScrewsOver(World world, int looterSlot, CharacterCold looter, int targetSlot, CharacterCold target, SquadMemory? memory)
    {
        if (world.SystemOf<DialogueSystem>() is { } dialogue) return dialogue.ScrewOver(world, looterSlot, targetSlot);
        var targetId = world.Characters.IdOf(targetSlot);
        bool yes = looter.NpcClass == FundamentalType.Bandit || target.NpcClass == FundamentalType.Bandit;
        if (looter.NpcClass == target.NpcClass) yes = false;
        if (Friendly(looter, target)) yes = false;
        if (looter.SlaveOwner >= 0 && looter.SlaveOwner == target.Faction) yes = true;
        if (memory?.Find(world, looter.SquadId, targetId) is { } known)
        {
            if ((known.Long & MemoryTag.LoveMask) != 0) yes = false;
            if ((known.Long & MemoryTag.HateMask) != 0) yes = true;
        }
        if (target.Medical is { Dead: true }) yes = true;
        return yes;
    }

    /// <summary>
    /// An NPC at the body it loots (<c>Task_Loot_AI</c>, <b>Observed</b>): kneels at the medic clip while <see cref="CharacterCold.LiftTime"/> counts
    /// (from its arrival). Past <see cref="NpcWeaponGrabSeconds"/>, a looter without a weapon that takes more than food from a living player-side
    /// body takes one weapon of its hip and back and is done; else past <see cref="NpcLootSeconds"/> (an animal: <see cref="NpcLootAnimalSeconds"/>)
    /// it takes (<see cref="NpcTake"/>). Then its squad tags the body <see cref="MemoryTag.Looted"/> and the task ends. What it takes follows
    /// <see cref="CharacterCold.LootFlags"/>, fixed when the task starts (the update only reads them, <b>Verified</b> <c>FUN_14034d930</c>).
    /// </summary>
    void NpcLoot(World world, CharacterTable table, int i, int t, float dt)
    {
        var cold = table.Cold(i)!;
        var victim = table.Cold(t)!;
        if (cold.LiftTime < 0)
        {
            cold.LiftTime = 0;
            var start = cold.LootFlags = LootStartFlags(world, cold, victim);
            Crimes?.NpcLooting(world, i, t, (start & (LootStart.NotPlayerSide | LootStart.FoodOnly)) != 0, (start & LootStart.WantsWeapon) != 0);
            if ((start & LootStart.Animal) != 0 && world.Players.Includes(victim))
                world.PostAbout(victim,
                    Loc.Tr("{1} is butchering {2} for meat!!", world.ShownName(cold, ShownPlace.Notice), world.ShownName(victim, ShownPlace.Notice)));
        }
        var flags = cold.LootFlags;
        bool animal = (flags & LootStart.Animal) != 0;
        bool police = (flags & LootStart.Police) != 0;
        bool notPlayerSide = (flags & LootStart.NotPlayerSide) != 0;
        bool foodOnly = (flags & LootStart.FoodOnly) != 0;
        cold.LiftTime += dt;
        int death = DeathUnits(victim.Inventory!);
        int moved;
        if (police && !animal)
        {
            if (cold.LiftTime <= ConfiscateSeconds) return;
            moved = Confiscate(cold, victim, world.BagSearchFix);
            Looted(world, table, i, t, moved, 0, crime: false);

            // Tagged only when it found nothing to take.
            if (moved == 0 && cold.SquadId >= 0) world.SystemOf<DialogueSystem>()?.Memory.Flag(world, cold.SquadId, table.IdOf(t), MemoryTag.Looted);
            End(world, i);
            return;
        }
        if (!foodOnly && !notPlayerSide && !animal && cold.LiftTime > NpcWeaponGrabSeconds && (flags & LootStart.WantsWeapon) != 0)
            moved = Take(cold, victim,
                victim.Inventory!.Items.Where(x => x.Type == FcsRecordType.Weapon && x.Section is "hip" or "back").Take(1).ToList());
        else if (cold.LiftTime > (animal ? NpcLootAnimalSeconds : NpcLootSeconds)) moved = NpcTake(cold, victim, notPlayerSide && !foodOnly, world.BagSearchFix);
        else return;
        Butcher(world, i, t, death);
        Looted(world, table, i, t, moved, 0, crime: false);   // the crime was set at the start (CrimeSystem.NpcLooting)

        // Food looted to eat (259's pass 2) is bitten at once, as a food run's take (FeedSystem.EatNow).
        if (moved > 0 && LootsToEat(cold)) FeedSystem.EatNow(world, i);
        if (!police && cold.SquadId >= 0) world.SystemOf<DialogueSystem>()?.Memory.Flag(world, cold.SquadId, table.IdOf(t), MemoryTag.Looted);
        End(world, i);
    }

    /// <summary>
    /// The flags the loot task fixes at its start (<c>FUN_140355ad0</c>): the victim an animal; not on the player's side or dead; a Bandit or
    /// malnourished looter (food only); a looter without a weapon facing a victim with one; a law-enforcement looter confiscates and then has neither
    /// of the middle two. The original also clears "not player side" from a value of the looter's senses (<b>Unknown</b>, not modelled).
    /// </summary>
    LootStart LootStartFlags(World world, CharacterCold looter, CharacterCold victim)
    {
        var flags = LootStart.None;
        if (victim.Fighter?.IsAnimal ?? victim.Appearance?.Animal is not null) flags |= LootStart.Animal;
        if (!HasWeapon(looter) && HasWeapon(victim)) flags |= LootStart.WantsWeapon;
        if (Crimes?.IsPoliceLike(world, looter) == true) return flags | LootStart.Police;
        if (!world.Players.Includes(victim) || victim.Medical!.Dead) flags |= LootStart.NotPlayerSide;
        if (looter.NpcClass == FundamentalType.Bandit
            || looter.Medical is { } own && world.SystemOf<BodySystem>() is { } bodies && bodies.HungerFloor(world, looter, own) < FoodOnlyFloor)
            flags |= LootStart.FoodOnly;
        return flags;
    }

    /// <summary>
    /// Whether <paramref name="looter"/> has room to confiscate at least one movable stolen item from <paramref name="victim"/> (#3771). Safe for
    /// parallel AI reads (no allocations, no mutation).
    /// </summary>
    public bool CanConfiscate(CharacterCold looter, CharacterCold victim, bool carriedBags)
    {
        if (looter.Inventory is not { } into || victim.Inventory is not { } from) return false;
        if (HasConfiscatableIn(into, looter, from, victim.Faction)) return true;
        if (!carriedBags) return false;
        if (from.Backpack?.Contents is { } wornBag && HasConfiscatableIn(into, looter, wornBag, victim.Faction)) return true;

        foreach (var item in from.Items)
            if (item.Section != "backpack" && item.Contents is { } bag && HasConfiscatableIn(into, looter, bag, victim.Faction)) return true;

        return false;
    }

    /// <summary>
    /// Whether <paramref name="source"/> holds any movable item stolen for <paramref name="victimFaction"/> that fits in <paramref name="into"/>.
    /// </summary>
    bool HasConfiscatableIn(Inventory into, CharacterCold looter, Inventory source, int victimFaction)
    {
        foreach (var item in source.Items)
        {
            if (item.LockedOn || !InventoryCommands.IsMovableSection(item.Section)) continue;
            if (!item.IsStolenFor(victimFaction, Data)) continue;
            if (InventoryCommands.HasRoomFor(into, item, bagFirst: false, looter)) return true;
        }

        return false;
    }

    /// <summary>
    /// A law-enforcement looter's take (<c>Task_Loot_AI</c> update with the confiscate flag, <c>Inventory::getAllStolenItems(inventory, false)</c>;
    /// <b>Observed</b>): one unit of each item of the victim's own inventory (worn gear included, not what is inside its backpack) that is stolen for
    /// it, in list order, into the looter's inventory, with <paramref name="carriedBags"/> then those inside its worn backpack and the bags carried in
    /// its grid (Meitou fix, <see cref="World.BagSearchFix"/>); items that do not fit are skipped so a wide weapon does not block smaller contraband
    /// (#3771). Returns the items moved.
    /// </summary>
    public int Confiscate(CharacterCold looter, CharacterCold victim, bool carriedBags)
    {
        var from = victim.Inventory!;
        var into = looter.Inventory!;
        int moved = 0;
        bool worn = false, wear = false;
        foreach (var (owner, item) in StolenOn(victim, carriedBags))
        {
            if (item.LockedOn || !InventoryCommands.IsMovableSection(item.Section)) continue;
            bool gear = InventoryCommands.IsEquipmentSection(item.Section);
            if (InventoryCommands.MoveInto(owner, item, 1, into, bagFirst: false, out bool equipped, looter) == 0) continue;
            moved++;
            worn |= gear;
            wear |= equipped;
        }
        if (worn) Assembly?.RefreshEquipment(victim);
        if (wear) Assembly?.RefreshEquipment(looter);
        return moved;
    }

    /// <summary>
    /// The items stolen for <paramref name="victim"/> that a confiscation takes, each with the inventory holding it: its own inventory's, then with
    /// <paramref name="carriedBags"/> those of its worn backpack and of the bags carried in its grid.
    /// </summary>
    List<(Inventory Owner, ItemInstance Item)> StolenOn(CharacterCold victim, bool carriedBags)
    {
        var from = victim.Inventory!;
        var worn = from.Backpack?.Contents is { } bag ? [bag] : Array.Empty<Inventory>();
        var bags = carriedBags ? worn.Concat(from.CarriedBags()) : [];
        return [.. new[] { from }.Concat(bags).SelectMany(b => b.Items.Where(x => x.IsStolenFor(victim.Faction, Data)).Select(x => (b, x)))];
    }

    /// <summary>
    /// The take (<c>FUN_14034d930</c> / <c>FUN_140342de0</c>): the body's weapons when the looter has none equipped, each only while a weapon section
    /// of the looter is empty (the original also from an imprisoned body, which the finder never picks here); its food (<c>item function</c> 3, then
    /// 15), then its backpack's food, with <paramref name="carriedBags"/> also the food in bags carried in its grid (Meitou fix,
    /// <see cref="World.BagSearchFix"/>); with <paramref name="everything"/> also every item and armour of it and every item of its backpack (and of
    /// its carried bags with the fix). Returns the items moved.
    /// </summary>
    int NpcTake(CharacterCold looter, CharacterCold victim, bool everything, bool carriedBags)
    {
        var from = victim.Inventory!;
        var bag = from.Backpack?.Contents;
        var items = new List<ItemInstance>();
        int moved = 0;

        // One weapon at a time, each only while one of the looter's weapon sections is still empty (FUN_140342de0 mode 2; its police and imprisoned
        // exceptions never reach here).
        if (!WeaponEquipped(looter))
            foreach (var weapon in from.Items.Where(x => x.Type == FcsRecordType.Weapon).ToList())
                if (WeaponSectionFree(looter)) moved += Take(looter, victim, [weapon]);
        foreach (int function in (ReadOnlySpan<int>)[FeedSystem.FoodFunction, FeedSystem.RawFoodFunction])
            items.AddRange(from.Items.Where(x => x.Type == FcsRecordType.Item && x.ItemFunction == function));
        if (bag is not null) items.AddRange(bag.Items.Where(IsBagFood));
        if (carriedBags) items.AddRange(from.CarriedBags().SelectMany(b => b.Items.Where(IsBagFood)));
        if (everything)
        {
            // a uniform piece is skipped outright (FUN_140342de0 mode 3)
            items.AddRange(from.Items.Where(x => x.Type is FcsRecordType.Item or FcsRecordType.Armour && !items.Contains(x)
                && !(x.Type == FcsRecordType.Armour && x.Uniform.Length > 0)));
            if (bag is not null) items.AddRange(bag.Items.Where(x => x.Type == FcsRecordType.Item && !items.Contains(x)));
            if (carriedBags) items.AddRange(from.CarriedBags().SelectMany(b => b.Items.Where(x => x.Type == FcsRecordType.Item && !items.Contains(x))));
        }
        moved += Take(looter, victim, items);
        if (everything) foreach (var piece in items.Where(x => x.Type == FcsRecordType.Armour)) WearIfBetter(looter, piece);
        return moved;
    }

    /// <summary>
    /// Whether an armour piece's record lists part coverage (the size of the original's coverage map, Armour <c>+0x2c8</c>).
    /// </summary>
    bool HasCoverage(ItemInstance piece) => Data?.Combat.Armour(piece.Record) is { Coverage.Count: > 0 };

    /// <summary>
    /// Food the take finds in a bag: items of <c>item function</c> 3 only (the original's backpack pass).
    /// </summary>
    static bool IsBagFood(ItemInstance x) => x.Type == FcsRecordType.Item && x.ItemFunction == FeedSystem.FoodFunction;

    /// <summary>
    /// A taken armour piece that lists part coverage and was not worn replaces a worn non-uniform piece of its section that has a lower level or
    /// lists no coverage (<c>FUN_140342de0</c> mode 3, :128-157): the old piece goes into the looter's inventory.
    /// </summary>
    void WearIfBetter(CharacterCold looter, ItemInstance piece)
    {
        var inv = looter.Inventory!;
        if (!inv.Items.Contains(piece) || InventoryCommands.IsEquipmentSection(piece.Section)
            || !InventoryCommands.IsEquipmentSection(piece.EquipmentSection) || !HasCoverage(piece))
            return;
        var worn = inv.Items.FirstOrDefault(i => i.Section == piece.EquipmentSection);
        if (worn is null || worn.Uniform.Length > 0 || worn.LockedOn || worn.Level >= piece.Level && HasCoverage(worn)) return;

        var ask = WearAsks.Of(looter, piece.Record, piece.EquipmentSection) with { Animal = false };
        if (!piece.WearableBy(ask)) return;

        inv.Remove(worn);
        inv.Remove(piece);
        if (InventoryCommands.TryEquip(inv, piece, looter) && inv.Add(worn))
        {
            Assembly?.RefreshEquipment(looter);
            return;
        }
        inv.Remove(piece);
        inv.Items.Remove(worn);
        worn.Section = piece.EquipmentSection;
        inv.Items.Add(worn);
        inv.Add(piece);
    }

    /// <summary>
    /// One of the looter's weapon sections (back, hip; not those its race closes) holds nothing.
    /// </summary>
    static bool WeaponSectionFree(CharacterCold looter) =>
        looter.Inventory is { } inv && WeaponSections.Any(s => !InventoryCommands.SectionClosed(looter, s) && !inv.Items.Any(i => i.Section == s));

    /// <summary>
    /// Moves <paramref name="items"/> of the body (its inventory or backpack) to the looter: its inventory (equipping where a slot is free), else its
    /// backpack; what fits nowhere stays.
    /// </summary>
    int Take(CharacterCold looter, CharacterCold victim, List<ItemInstance> items)
    {
        var from = victim.Inventory!;
        var into = looter.Inventory!;
        int moved = 0;
        bool worn = false, wear = false;
        foreach (var item in items)
        {
            if (item.LockedOn || !InventoryCommands.IsMovableSection(item.Section)) continue;
            if (OwnerOf(from, item) is not { } owner) continue;
            bool gear = InventoryCommands.IsEquipmentSection(item.Section);
            var wearer = LootsToEat(looter) && FeedSystem.IsFood(item) ? null : looter;
            int units = InventoryCommands.MoveInto(owner, item, 0, into, bagFirst: false, out bool equipped, wearer);
            bool alsoWorn = false;
            if (owner.Items.Contains(item)) units += InventoryCommands.MoveInto(owner, item, 0, into, bagFirst: true, out alsoWorn, wearer);
            if (units == 0) continue;
            moved++;
            worn |= gear;
            wear |= equipped || alsoWorn;
        }
        if (worn) Assembly?.RefreshEquipment(victim);
        if (wear) Assembly?.RefreshEquipment(looter);
        return moved;
    }

    /// <summary>
    /// The looter loots a body for food to eat (259 Picking up food's pass 2): its food goes into an animal's shut grid too, as fetched food does
    /// (<see cref="CharacterCold.FetchingFood"/>), so the body is not picked again for food it kept.
    /// </summary>
    static bool LootsToEat(CharacterCold looter) => looter.Running is { Row: TaskType.EatFoodOnGround };

    /// <summary>
    /// The inventory that holds <paramref name="item"/>: the victim's own, its worn backpack's or a carried bag's; null when none does any more.
    /// </summary>
    static Inventory? OwnerOf(Inventory from, ItemInstance item)
    {
        if (from.Items.Contains(item)) return from;
        if (from.Backpack?.Contents is { } bag && bag.Items.Contains(item)) return bag;
        return from.CarriedBags().FirstOrDefault(b => b.Items.Contains(item));
    }

    /// <summary>
    /// <c>AI::hasWeapon</c> (engine reading): an animal (its natural weapon), or any weapon in the inventory or backpack.
    /// </summary>
    internal static bool HasWeapon(CharacterCold c) =>
        c.Fighter is { IsAnimal: true } || c.Inventory?.ContainsType(FcsRecordType.Weapon) == true;

    /// <summary>
    /// <c>Inventory::hasWeaponEquipped</c>: a weapon in a worn section (hip or back).
    /// </summary>
    static bool WeaponEquipped(CharacterCold c) =>
        c.Inventory?.Items.Any(x => x.Type == FcsRecordType.Weapon && InventoryCommands.IsEquipmentSection(x.Section)) == true;

    #endregion
}