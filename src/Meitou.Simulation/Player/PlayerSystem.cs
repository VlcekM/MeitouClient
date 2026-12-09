using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Player;

/// <summary>
/// The faction tab's rename (<c>FUN_1404923d0</c>, docs/game/ui-screens.md "Faction tab"): a name no faction has yet becomes the player faction's
/// name; a taken one is refused with "This faction name already exists" (an empty name is refused too, <b>engine choice</b>: the original's
/// empty-name rule is <b>Unknown</b>).
/// </summary>
public sealed record RenameFactionCommand(string Name) : SimCommand;

/// <summary>
/// Applies the player's selection and stop commands (step 1 of the tick). Move orders are the movement system's. The item on the mouse is
/// <see cref="HeldItems"/>, a right click in an own window <see cref="ItemUses"/> (a mod's item) or <see cref="QuickMoves"/>.
/// </summary>
public sealed class PlayerSystem(PopulationData? data = null) : ITickSystem, ITaskOwner
{
    /// <summary>
    /// Dresses the characters the debug cheats and the character creation change (null without game data).
    /// </summary>
    readonly CharacterAssembly? _assembly = data is null ? null : new(data);

    /// <summary>
    /// The item on the mouse.
    /// </summary>
    readonly HeldItems _held = new(data);

    /// <summary>
    /// The right clicks on items of the player's own windows.
    /// </summary>
    readonly QuickMoves _quickMoves = new(data);

    /// <summary>
    /// The right clicks on items a code mod handles, tried before <see cref="_quickMoves"/>.
    /// </summary>
    readonly ItemUses _itemUses = new();

    /// <summary>
    /// The pick-ups of loose items (row 3 "Collecting item") and the walks to containers (26 "Looting" on a site).
    /// </summary>
    readonly PickUps _pickUps = new();

    /// <summary>
    /// The game data the system was made with (null in data-free tests).
    /// </summary>
    internal PopulationData? Data => data;

    /// <summary>
    /// The owner of the pick-up (row 3) and container (26, 76) orders and their act-outs.
    /// </summary>
    internal PickUps PickUps => _pickUps;

    /// <summary>
    /// The code mods' additions, for their item uses (null: no mods).
    /// </summary>
    public SimulationExtensions? Extensions
    {
        get => _itemUses.Extensions;
        set => _itemUses.Extensions = value;
    }

    /// <summary>
    /// The player's animals take a pick-up order on a loose item into their bags (<see cref="PickUps.AnimalsPickUp"/>).
    /// </summary>
    public bool AnimalsPickUp
    {
        get => _pickUps.AnimalsPickUp;
        set => _pickUps.AnimalsPickUp = value;
    }

    #region Faction name

    /// <summary>
    /// The longest faction name taken (engine choice: the original's box limit is <b>Unknown</b>).
    /// </summary>
    public const int FactionNameLength = 64;

    /// <summary>
    /// The name the player faction goes by: the rename, else the data's.
    /// </summary>
    public string? PlayerFactionName(World world) =>
        world.Player.FactionName ?? (data is not null && world.Player.Faction >= 0
                && world.Player.Faction < data.Factions.Count ? data.Factions[world.Player.Faction].Name : null);

    /// <summary>
    /// Renames the player faction (<see cref="RenameFactionCommand"/>), cut to <see cref="FactionNameLength"/>.
    /// </summary>
    void RenameFaction(World world, string text)
    {
        var player = world.Player;
        string name = text;   // FUN_1404923d0 keeps the text as typed (no trim)
        if (name.Length > FactionNameLength) name = name[..FactionNameLength];
        if (!player.Exists || name == PlayerFactionName(world)) return;
        // FUN_1402e7950: any other faction already named so. (The data's names; the player's own old name is free again.)
        if (data is not null && data.Factions.Where((f, i) => i != player.Faction).Any(f => f.Name == name))
        {
            world.Post("This faction name already exists");
            return;
        }
        player.FactionName = name == data?.Factions[player.Faction].Name ? null : name;
    }

    #endregion

    #region Commands

    /// <summary>
    /// <c>playerWantsMeToGetUp</c> (Character <c>+0xec</c>, docs/game/ragdolls.md "Staying low"): the order dispatch sets it on each selected
    /// character it reaches, which is none getting up (<see cref="OrderGiver"/> skips them); one playing dead gets up (staying low when sneaking).
    /// Internal orders (an empty selection, or none of it) leave it.
    /// </summary>
    static void WantsToGetUp(World world, SimCommand command, IReadOnlyList<CharacterId> ordered)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        var table = world.Characters;
        foreach (var id in world.Ordered(command, ordered))
        {
            if (!seat.Selection.Contains(id) || !table.TryResolveNext(id, out int slot)
                    || table.Cold(slot) is not { IsPlayer: true, Medical: { } medical } cold)
                continue;
            if (!medical.PlayingDead) continue;

            bool low = Orders.Has(cold, CharacterOrders.Sneak);
            medical.StandUp(low);
            // Standing up (not staying low) on the order trains toughness when enemies are about.
            if (!low) world.SystemOf<BodySystem>()?.GotUpByOrder(world, slot, cold);
        }
    }

    /// <summary>
    /// Applies the player's commands of this tick in order; a right-click order first gets its characters up (<see cref="WantsToGetUp"/>) and
    /// regroups their speed groups (<see cref="OrderGiver.AssignSpeedGroup(World, SimCommand, IReadOnlyList{CharacterId})"/>, Bodyguard excepted).
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (OrderGiver.Ordered(command) is { } ordered)
            {
                WantsToGetUp(world, command, ordered);
                if (command is not FollowOrder { Guard: true }) OrderGiver.AssignSpeedGroup(world, command, ordered);
            }
            if (!ApplyViewCommand(world, command)) ApplyActionCommand(world, command);
        }
    }

    /// <summary>
    /// Applies a command of the selection, the squads, the discoveries, the inspected character or building, or the inventory and container
    /// windows; false for any other.
    /// </summary>
    bool ApplyViewCommand(World world, SimCommand command)
    {
        var table = world.Characters;
        var player = world.Player;
        switch (command)
        {
            case SelectCommand select:
                Select(world, select);
                break;
            case SquadCommand squadCommand:
                SquadManagement.Apply(world, data, squadCommand);
                break;
            case SeenDiscoveriesCommand:
                player.SeeDiscoveries();
                break;
            case InspectCommand inspect:
                player.Inspected = inspect.Target;
                if (table.TryResolveNext(inspect.Target, out int inspected))
                    player.Meet(table.Cold(inspected)!.Faction);
                break;
            case ShowInventoryCommand show:
                player.InventoryShown.Clear();
                player.InventoryShown.AddRange(show.Targets);
                break;
            case Items.ShowContainers show:
                player.ShownContainers.Clear();
                player.ShownContainers.AddRange(show.Sites);
                break;
            case Items.OpenContainerOrder open:
                ContainerAccess.OpenContainerInput(world, open, _pickUps);
                break;
            case Items.CloseContainer:
                if (player.OpenContainer is not null) InventoryPause.Closed(world, player.ContainerOpener);
                if (!player.OpenLoot.IsNone) InventoryPause.Closed(world, player.LootOpener);
                player.OpenContainer = player.OpeningContainer = null;
                player.OpenLoot = player.OpeningLoot = CharacterId.None;
                break;
            case InspectBuildingCommand building:
                player.InspectedBuilding = building.Instance;

                // The original selects a building with a door as that door; Meitou keeps a building's owner on its doors and other fixtures.
                if (building.Instance is { } instance && world.Fixtures.OfBuilding(instance) is var fixtures)
                    player.Meet((fixtures.FirstOrDefault(f => f.Kind == Locks.FixtureKind.Door) ?? fixtures.FirstOrDefault())?.Owner ?? -1);
                break;
            default:
                return false;
        }
        return true;
    }

    /// <summary>
    /// Turns a grid item of any character a quarter in place (<see cref="Items.RotateItem"/>), as the GetRotatedIdiot mod does: no check of whose
    /// inventory it is.
    /// </summary>
    static void RotateItem(World world, Items.RotateItem rotate)
    {
        if (!world.Characters.TryResolveNext(rotate.Character, out int slot)) return;
        if (world.Characters.Cold(slot) is not { Inventory: { } inventory }) return;

        Items.InventoryCommands.Rotate(inventory, rotate.Item);
    }

    /// <summary>
    /// Applies an order, item, faction, squad, editing, debug or script command.
    /// </summary>
    void ApplyActionCommand(World world, SimCommand command)
    {
        var table = world.Characters;
        var player = world.Player;
        switch (command)
        {
            case StopCommand stop:
                Stop(world, stop);
                break;
            case Items.ReadMapItem read:
                ReadMap(world, read);
                break;
            case Items.HeldCommand held:
                _held.Input(world, held);
                break;
            case Items.QuickMoveItem quick:
                if (!_itemUses.Use(world, quick)) _quickMoves.QuickMove(world, quick);
                break;
            case Items.RotateItem rotate:
                RotateItem(world, rotate);
                break;
            case RenameFactionCommand rename:
                RenameFaction(world, rename.Name);
                break;
            case SquadAiCommand option:
                player.SquadAi = option.On ? player.SquadAi | option.Option : player.SquadAi & ~option.Option;
                break;
            case SquadFormationCommand formation:
                SquadAiKeys.SetFormation(world, player.Faction, (int)formation.Formation, data?.Factions);
                break;
            case OrdersCommand or RunSpeedCommand or StandUpCommand or ManoeuvreCommand:
                Orders.Apply(world, command);
                break;
            case Editing.EditCharacter edit:
                if (data is not null) Editing.CharacterEditing.Apply(world, data, edit);
                break;
            case DebugCommand debug:
                DebugCheats.Apply(world, data, _assembly, debug);
                break;
            case Scripting.ScriptCommand script:
                Scripting.ScriptCommandRules.Apply(world, data, script);
                break;
            case Editing.FinishCreation:
                if (player.InCreation) Editing.CharacterEditing.EndCreation(world, _assembly);
                player.InCreation = false;
                break;
            case Editing.InPlayEditorOpened opened:
                Editing.CharacterEditing.GrowHair(world, _assembly, opened);
                break;
            case Items.PickUpItemOrder pick:
                _pickUps.PickUpInput(world, pick);
                break;
            case Items.ArrangeInventory arrange:
                if (table.TryResolveNext(arrange.Character, out int character)
                    && table.Cold(character) is { IsPlayer: true, Inventory: { } carried }
                    && !Items.InventoryCommands.Arrange(world, carried, Items.ItemOwner.Of(arrange.Character), Items.InventoryArrangeReason.Button,
                        arrange.Bag))
                {
                    world.Post("Cannot arrange inventory: the items do not fit.");
                }
                break;
        }
    }

    /// <summary>
    /// Selects player characters (<see cref="SelectCommand"/>) into the selection of the seat that gave it: alone, added or toggled; the dead are
    /// never selected.
    /// </summary>
    void Select(World world, SelectCommand select)
    {
        if (world.Players.SeatOf(select) is not { } seat) return;

        var table = world.Characters;
        var candidates = select.Characters.Where(id => Selectable(world, seat, id)).ToArray();
        if (candidates.Length == 0)
        {
            if (select.Clear && !select.Additive && select.Characters.Count == 0) seat.Selection.Clear();
            return;
        }
        // A non-additive select with any candidate clears the selection first; the gate then keeps out the dead (FUN_1407f3b50,
        // FUN_1407f7f20).
        if (!select.Additive && !(select.Toggle && candidates.Length == 1 && seat.Selection.Contains(candidates[0])))
            seat.Selection.Clear();
        var selectable = candidates.Where(id => !(table.TryResolveNext(id, out int living)
                && table.Cold(living)!.Medical is { Dead: true })).ToArray();
        if (selectable.Length == 0) return;
        // A shift-click on a selected character takes it out, never emptying the selection (it stays when it is the only one).
        if (select.Toggle && selectable.Length == 1 && seat.Selection.Contains(selectable[0]))
        {
            if (seat.Selection.Count >= 2) seat.Selection.Remove(selectable[0]);
            return;
        }
        // Selecting meets the owner's faction (FUN_1407f7f20), here the seat's.
        seat.Faction.Meet(seat.Faction.Index);
        // Picking one of your own shows them: the inspected character of another faction no longer takes the HUD.
        seat.Inspected = CharacterId.None;
        if (!select.Additive) seat.Selection.Clear();
        foreach (var id in selectable)
            if (!seat.Selection.Contains(id)) seat.Selection.Add(id);
        // Selecting someone of another squad shows that squad (engine reading of the original's cached squad).
        if (!select.Additive && table.TryResolveNext(selectable[0], out int first)
                && world.Squads.Find(table.Cold(first)!.SquadId) is { } theirs
            && theirs.Faction == seat.Faction.Index) seat.Squad = theirs.Id;
    }

    /// <summary>
    /// Whether <paramref name="seat"/> may select <paramref name="id"/>: a player character of a squad the player leads (not
    /// <see cref="Squad.Independent"/>), and for a seat other than 0 one of its faction's (<see cref="PlayerSeat.MayOrder"/>).
    /// </summary>
    static bool Selectable(World world, PlayerSeat seat, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true } c) return false;
        if (world.Squads.IsIndependent(c.SquadId)) return false;

        return seat.Id == 0 || seat.MayOrder(table, id);
    }

    /// <summary>
    /// Stops player characters (the selection when none named), as the original's stop key (<c>FUN_1407f6470</c>, which gives no order): their
    /// order queue, second list and goal go (<c>FUN_1405074a0</c>, <see cref="PlayerOrders.Wipe"/>), their task ends, and they no longer follow.
    /// </summary>
    void Stop(World world, StopCommand stop)
    {
        var table = world.Characters;
        foreach (var id in world.Ordered(stop, stop.Characters))
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true } cold) continue;
            PlayerOrders.Stop(world, slot, cold);
        }
    }

    #endregion

    #region Upkeep

    /// <summary>
    /// Registers the act-outs of row 3 "Collecting item" and of 26 "Looting" on a site (<see cref="PickUps"/>; 26 on a character is the carry
    /// system's loot).
    /// </summary>
    public void RegisterTasks(TaskHandlers tasks)
    {
        tasks.Register(Meitou.Data.Gameplay.Ai.TaskType.Pickup, _pickUps);
        tasks.RegisterOnSite(Meitou.Data.Gameplay.Ai.TaskType.LootTarget, _pickUps);
    }

    /// <summary>
    /// The serial upkeep: the debug cheats, burying the dead, the selection's and the active squad's upkeep, the pick-up and container walks and the
    /// held item's check.
    /// </summary>
    public void SlowWorld(World world)
    {
        DebugCheats.StatsTick(world);
        DebugCheats.HealTick(world, data, _assembly);
        DebugCheats.GuardTick(world, data, _assembly);
        SquadManagement.BuryDead(world, data?.Db);
        world.Players.Prune(world.Characters, world.Squads);
        SquadManagement.KeepActive(world);
        PickUps.PickUpWorkers(world, _assembly);
        ContainerAccess.ContainerWorkers(world);
        _held.KeepHeld(world);
    }

    #endregion

    #region Items and money

    /// <summary>
    /// The ITEM <c>item function</c> of money (the "Cats" item): a right click or a move into the player's window turns it into cats
    /// (<c>FUN_140714a20</c>).
    /// </summary>
    public const int MoneyFunction = 14;

    /// <summary>
    /// <paramref name="units"/> of the money item <paramref name="item"/> into the player's purse, "{N} cats added.", priced at the record's
    /// <c>value</c>.
    /// </summary>
    internal static void Cash(World world, PopulationData? data, ItemInstance item, int units)
    {
        long cats = (long)(data?.Items.Info(item.Record)?.Value ?? 0) * units;
        world.Player.Money += cats;
        world.Post($"{cats} cats added.");
    }

    /// <summary>
    /// Puts the item on the mouse back (<see cref="HeldItems.ReturnHeldItem"/>).
    /// </summary>
    internal void ReturnHeldItem(World world) => _held.ReturnHeldItem(world);

    /// <summary>
    /// A map item of a player character's inventory: its towns become discovered and recently discovered, and it is used up; with nothing new it
    /// stays.
    /// </summary>
    void ReadMap(World world, Items.ReadMapItem read)
    {
        var table = world.Characters;
        if (data is null || !table.TryResolveNext(read.Character, out int owner)
                || table.Cold(owner) is not { IsPlayer: true, Inventory: { } inventory })
            return;
        var t = read.Item;
        var item = inventory.All().ElementAtOrDefault(t.Index);
        if (item is null || item.Record != t.Record || item.Section != t.Section || item.X != t.X || item.Y != t.Y
                || item.Type != Meitou.Data.Fcs.FcsRecordType.MapItem
            || data.Db.Find(item.Record) is not { } record) return;
        var sites = Items.MapItems.Reveals(data, record, world.Player.Towns, world.Seed);
        if (sites.Count == 0)
        {
            world.Post("You already know all these locations, no new information can be learned.");
            return;
        }
        foreach (int site in sites) world.Player.Know(site, TownKnowledge.Discovered | TownKnowledge.Recent);
        inventory.RemoveOne(item);
        ItemUseObservers.Report(world, ItemUseKind.Map, item.Record, table.IdOf(owner), null, 1, true);
        world.Post($"{sites.Count} location(s) added to the map.");
    }

    #endregion
}
