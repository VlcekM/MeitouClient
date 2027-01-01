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
/// name; a taken one is refused with "This faction name already exists".
/// Meitou also applies <see cref="PlayerNames"/>.
/// </summary>
public sealed record RenameFactionCommand(string Name) : SimCommand;

/// <summary>
/// Sets or clears the player faction's custom 3-letter tag shown before player names in multiplayer: <paramref name="Tag"/> is trimmed and cut to
/// <see cref="PlayerSystem.FactionTagLength"/> letters or digits, or null/empty to revert to the first three letters of the faction's name.
/// </summary>
public sealed record SetFactionTagCommand(string? Tag) : SimCommand;

/// <summary>
/// Sets or clears the player faction's custom uniform dye colour (Meitou UI faction colour picker): <paramref name="ColourId"/> is a
/// <c>COLOR_DATA</c> id (including synthetic <see cref="Meitou.Data.Gameplay.ItemColours.CustomPrefix"/> ids), or null/empty to clear.
/// </summary>
public sealed record SetFactionColourCommand(string? ColourId) : SimCommand;

/// <summary>
/// Applies the player's selection and stop commands (step 1 of the tick). Move orders are the movement system's. The item on the mouse is
/// <see cref="HeldItems"/>, a right click in an own window <see cref="ItemUses"/> (a mod's item) or <see cref="QuickMoves"/>.
/// </summary>
public sealed class PlayerSystem(PopulationData? data = null) : ITickSystem, ITaskOwner, IStateHashed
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
    /// Relocates stuck player characters in multiplayer after a wind-up or on operator request.
    /// </summary>
    readonly CharacterUnstuck _unstuck = new();

    /// <summary>
    /// Queued <see cref="DebugClearCorpses"/> commands received in <see cref="Inputs"/> and run in <see cref="SlowWorld"/> (commit phase).
    /// </summary>
    readonly List<DebugClearCorpses> _pendingCorpseClears = [];

    /// <summary>
    /// The game data the system was made with (null in data-free tests).
    /// </summary>
    internal PopulationData? Data => data;

    /// <summary>
    /// The owner of the pick-up (row 3) and container (26, 76) orders and their act-outs.
    /// </summary>
    internal PickUps PickUps => _pickUps;

    /// <summary>
    /// The multiplayer character unstuck handler.
    /// </summary>
    public CharacterUnstuck Unstuck => _unstuck;

    /// <summary>
    /// Immediately relocates <paramref name="ids"/> to the nearest safe walkable spot on behalf of a server operator (RCON / web console).
    /// </summary>
    public IReadOnlyList<UnstuckResult> UnstuckNow(World world, IReadOnlyList<CharacterId> ids) => _unstuck.ForceNow(world, data, ids);

    /// <summary>
    /// Immediately relocates <paramref name="ids"/> to the nearest safe walkable spot on behalf of a server operator (RCON / web console),
    /// releasing imprisoned characters too when <paramref name="release"/> is set.
    /// </summary>
    public IReadOnlyList<UnstuckResult> UnstuckNow(World world, IReadOnlyList<CharacterId> ids, bool release) =>
        _unstuck.ForceNow(world, data, ids, release);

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
    /// The maximum number of letters or digits in a faction's multiplayer tag (<see cref="PlayerFaction.FactionTag"/>).
    /// </summary>
    public const int FactionTagLength = 3;

    /// <summary>
    /// The default 3-letter faction tag derived from <paramref name="factionName"/>: up to <see cref="FactionTagLength"/> leading letters or
    /// digits in uppercase, skipping spaces and punctuation (empty when none exist).
    /// </summary>
    public static string DefaultFactionTag(string? factionName) => NormalizeFactionTag(factionName) ?? "";

    /// <summary>
    /// Extracts up to <see cref="FactionTagLength"/> letters or digits from <paramref name="text"/> in uppercase; null when none remain.
    /// </summary>
    public static string? NormalizeFactionTag(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var sb = new System.Text.StringBuilder(FactionTagLength);
        int count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!System.Text.Rune.IsLetterOrDigit(rune)) continue;

            sb.Append(System.Text.Rune.ToUpperInvariant(rune));
            if (++count >= FactionTagLength) break;
        }

        return count == 0 ? null : sb.ToString();
    }

    /// <summary>
    /// The name the first player's faction goes by: the rename, else the data's.
    /// </summary>
    public string? PlayerFactionName(World world) => PlayerFactionName(world.Players.Factions[0]);

    /// <summary>
    /// The name <paramref name="faction"/> goes by: its rename, else the data's.
    /// </summary>
    string? PlayerFactionName(PlayerFaction faction) =>
        faction.FactionName ?? (data is not null && faction.Index >= 0
                && faction.Index < data.Factions.Count ? data.FactionRecord(faction.Index).Name : null);

    /// <summary>
    /// Renames <paramref name="faction"/> (<see cref="RenameFactionCommand"/>, <see cref="OperatorRenameCommand"/>), cut to
    /// <see cref="FactionNameLength"/>.
    /// </summary>
    internal void RenameFaction(World world, PlayerFaction faction, string text)
    {
        string name = text;   // FUN_1404923d0 keeps the text as typed (no trim)
        if (name.Length > FactionNameLength) name = name[..FactionNameLength];
        if (!faction.Exists || name == PlayerFactionName(faction)) return;

        if (PlayerNames.FactionError(world, name) is { } error)
        {
            world.Post(faction, error);
            return;
        }

        // FUN_1402e7950: any other faction already named so. (The faction's own old name is free again.)
        if (ClanMembership.NameTaken(world, data?.Relations, name, faction))
        {
            world.Post(faction, "This faction name already exists");
            return;
        }
        faction.FactionName = name == data?.FactionRecord(faction.Index).Name ? null : name;
    }

    /// <summary>
    /// Sets or clears <paramref name="faction"/>'s 3-letter multiplayer tag (<see cref="SetFactionTagCommand"/>).
    /// </summary>
    internal void SetFactionTag(World world, PlayerFaction faction, string? text)
    {
        if (!faction.Exists) return;

        string? normalized = NormalizeFactionTag(text);
        if (normalized is not null && PlayerNames.ScriptError(world, normalized) is { } error)
        {
            world.Post(faction, error);
            return;
        }

        faction.FactionTag = normalized;
    }

    /// <summary>
    /// Sets or clears <paramref name="seat"/>'s faction custom uniform dye (<see cref="SetFactionColourCommand"/>), updating every faction
    /// member's undyed or previously faction-dyed worn items and refreshing their looks.
    /// </summary>
    void SetFactionColour(World world, PlayerSeat seat, string? colourId)
    {
        var faction = seat.Faction;
        if (!faction.Exists || data is null) return;

        data.FactionColourOf ??= index => world.Players.Of(index)?.FactionColour;
        string? next = string.IsNullOrWhiteSpace(colourId) ? null : colourId;
        if (next is not null && Meitou.Data.Gameplay.ItemColours.Find(data.Db, next) is null) return;

        string? oldCustom = faction.FactionColour;
        if (string.Equals(oldCustom, next, StringComparison.Ordinal)) return;

        var factionRecord = (uint)faction.Index < (uint)data.Factions.Count ? data.Db.Find(data.FactionRecord(faction.Index).Id) : null;
        string fallback = Meitou.Data.Gameplay.ItemColours.Of(data.Db, factionRecord)?.StringId ?? "";
        string oldEffective = oldCustom ?? fallback;
        string newEffective = next ?? fallback;
        faction.FactionColour = next;

        RedyeFactionMembers(world, faction, oldEffective, newEffective, reset: next is null);
    }

    /// <summary>
    /// Applies a choice only while the same gear is still worn by a member of the issuing faction.
    /// </summary>
    void ApplyItemDye(World world, PlayerSeat seat, SetItemDye dye)
    {
        if (data is null || !world.Characters.TryResolveNext(dye.Character, out int slot)) return;
        if (world.Characters.Cold(slot) is not { IsPlayer: true, Animal: null, Inventory: { } inventory } target) return;
        if (!seat.Faction.Includes(target) || !InventoryCommands.IsHideableSlot(dye.Section)) return;

        // The inventory window counts bag contents in its indices.
        var item = inventory.Shown().FirstOrDefault(entry => entry.Index == dye.Index).Item;
        if (item is null || !inventory.Items.Contains(item)) return;
        if (item.Section != dye.Section || item.Record != dye.Record || item.DyeEnabled == dye.Enabled) return;
        if (data.Db.Find(item.Record) is not { } record || !Meitou.Data.Gameplay.ItemColours.CanDye(data.Db, record, item.MaterialId)) return;
        if (world.ServerDyeAllGear == Meitou.Data.Gameplay.GearDyeMode.Off && dye.Enabled && Meitou.Data.Gameplay.ItemColours.HasDontColorise(record))
            return;

        item.DyeEnabled = dye.Enabled;
        if (dye.Enabled && seat.Faction.FactionColour is { Length: > 0 } colour) item.ColourId = colour;
        else if (!dye.Enabled && !Meitou.Data.Gameplay.ItemColours.HasDontColorise(record)
            && Meitou.Data.Gameplay.ItemColours.Of(data.Db, record)?.StringId is { Length: > 0 } ownColour)
            item.ColourId = ownColour;

        _assembly?.RefreshLook(target);
    }

    /// <summary>
    /// Re-dyes worn items of every non-animal member of <paramref name="faction"/> whose colour is empty or matches <paramref name="oldColour"/>,
    /// or that a player set to the faction's colour (<see cref="ItemInstance.DyeEnabled"/>), whichever colour they were put on with, then
    /// refreshes each changed character's look. When <paramref name="reset"/> is true, items whose own record defines a <c>color</c> (such as the
    /// Thieves' Backpack) revert to that record colour rather than clearing to undyed.
    /// </summary>
    void RedyeFactionMembers(World world, PlayerFaction faction, string oldColour, string newColour, bool reset)
    {
        if (_assembly is null) return;

        var table = world.Characters;
        for (int slot = 0; slot < table.Count; slot++)
        {
            if (table.Cold(slot) is not { Animal: null, Inventory: { } inv } cold || !faction.Includes(cold)) continue;

            bool changed = false;
            foreach (var item in inv.Items)
            {
                if (item.Section == "main") continue;
                if (item.DyeEnabled != true && item.ColourId.Length != 0
                    && (oldColour.Length == 0 || !string.Equals(item.ColourId, oldColour, StringComparison.Ordinal)))
                {
                    continue;
                }

                string target = newColour;
                if (reset && data is not null
                    && Meitou.Data.Gameplay.ItemColours.Of(data.Db, data.Db.Find(item.Record))?.StringId is { Length: > 0 } recordColour)
                    target = recordColour;
                if (string.Equals(item.ColourId, target, StringComparison.Ordinal)) continue;

                item.ColourId = target;
                changed = true;
            }

            if (changed) _assembly.RefreshLook(cold);
        }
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
            if (world.Players.SeatOf(command) is not { } seat) continue;

            if (OrderGiver.Ordered(command) is { } ordered)
            {
                WantsToGetUp(world, command, ordered);
                if (command is not FollowOrder { Guard: true }) OrderGiver.AssignSpeedGroup(world, command, ordered);
            }
            if (!ApplyViewCommand(world, seat, command)) ApplyActionCommand(world, seat, command);
        }
    }

    /// <summary>
    /// Applies a command of the selection, the squads, the discoveries, the map pins, the inspected character or building, or the inventory and
    /// container windows; false for any other.
    /// </summary>
    bool ApplyViewCommand(World world, PlayerSeat seat, SimCommand command)
    {
        var table = world.Characters;
        var faction = seat.Faction;
        switch (command)
        {
            case SelectCommand select:
                Select(world, select);
                break;
            case SetTimeScale time:
                AskForTime(world, seat, time);
                break;
            case SquadCommand squadCommand:
                SquadManagement.Apply(world, data, squadCommand);
                break;
            case SeenDiscoveriesCommand:
                faction.SeeDiscoveries();
                break;
            case AddMapPinCommand or RemoveMapPinCommand or UpdateMapPinCommand:
                world.Players.Pins.Apply(world, command);
                break;
            case InspectCommand inspect:
                seat.Inspected = inspect.Target;
                if (table.TryResolveNext(inspect.Target, out int inspected))
                    faction.Meet(table.Cold(inspected)!.Faction);
                break;
            case ShowInventoryCommand show:
                seat.InventoryShown.Clear();
                seat.InventoryShown.AddRange(show.Targets);
                break;
            case Items.ShowContainers show:
                seat.ShownContainers.Clear();
                seat.ShownContainers.AddRange(show.Sites);
                break;
            case Items.OpenContainerOrder open:
                ContainerAccess.OpenContainerInput(world, seat, open, _pickUps);
                break;
            case Items.CloseContainer:
                CloseWindows(world, seat);
                break;
            case InspectBuildingCommand building:
                seat.InspectedBuilding = building.Instance;

                // The original selects a building with a door as that door; Meitou keeps a building's owner on its doors and other fixtures.
                if (building.Instance is { } instance && world.Fixtures.OfBuilding(instance) is var fixtures)
                    faction.Meet((fixtures.FirstOrDefault(f => f.Kind == Locks.FixtureKind.Door) ?? fixtures.FirstOrDefault())?.Owner ?? -1);
                break;
            default:
                return false;
        }
        return true;
    }

    /// <summary>
    /// Closes the container, machine and loot windows of <paramref name="seat"/> (<see cref="Items.CloseContainer"/>): the openers' jobs wait a
    /// moment. A character still walking to open one walks on: its window is not open yet.
    /// </summary>
    static void CloseWindows(World world, PlayerSeat seat)
    {
        if (seat.OpenContainer is not null) InventoryPause.Closed(world, seat.ContainerOpener);
        if (!seat.OpenLoot.IsNone) InventoryPause.Closed(world, seat.LootOpener);

        seat.OpenContainer = null;
        seat.OpenLoot = CharacterId.None;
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
    void ApplyActionCommand(World world, PlayerSeat seat, SimCommand command)
    {
        var table = world.Characters;
        var faction = seat.Faction;
        switch (command)
        {
            case StopCommand stop:
                Stop(world, stop);
                break;
            case UnstuckCommand unstuck:
                _unstuck.Request(world, seat, unstuck);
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
                RenameFaction(world, seat.Faction, rename.Name);
                break;
            case SetFactionTagCommand tag:
                SetFactionTag(world, seat.Faction, tag.Tag);
                break;
            case ChristmasCostume costume:
                costume.Apply(world, seat);
                break;
            case SetFactionColourCommand colour:
                SetFactionColour(world, seat, colour.ColourId);
                break;
            case SquadAiCommand option:
                faction.SquadAi = option.On ? faction.SquadAi | option.Option : faction.SquadAi & ~option.Option;
                break;
            case SquadFormationCommand formation:
                SquadAiKeys.SetFormation(world, faction.Index, (int)formation.Formation, data?.Factions);
                break;
            case HaulReachCommand reach:
                if (Enum.IsDefined(reach.Reach)) faction.HaulReach = reach.Reach;
                break;
            case OrdersCommand or RunSpeedCommand or StandUpCommand or ManoeuvreCommand:
                Orders.Apply(world, command);
                break;
            case Editing.EditCharacter edit:
                if (data is not null) Editing.CharacterEditing.Apply(world, data, edit);
                break;
            case DebugClearCorpses clear:
                _pendingCorpseClears.Add(clear);
                break;
            case DebugCommand debug:
                DebugCheats.Apply(world, data, _assembly, debug);
                break;
            case Scripting.ScriptCommand script:
                Scripting.ScriptCommandRules.Apply(world, data, script);
                break;
            case Editing.FinishCreation finish:
                FinishCreation(world, seat, finish.SpawnTown);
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
                    world.Post(seat.Faction, "Cannot arrange inventory: the items do not fit.");
                }
                break;
            case SetItemDye dye:
                ApplyItemDye(world, seat, dye);
                break;
            case Items.SetSlotHidden toggle:
                if (table.TryResolveNext(toggle.Character, out int targetSlot)
                    && table.Cold(targetSlot) is { IsPlayer: true } target
                    && seat.Faction.Includes(target)
                    && Items.InventoryCommands.IsHideableSlot(toggle.Section))
                {
                    if (target.SetSlotHidden(toggle.Section, toggle.Hidden))
                        _assembly?.RefreshLook(target);
                }
                break;
            case Items.SetHeadgearHair hair:
                if (Enum.IsDefined(hair.Mode)
                    && table.TryResolveNext(hair.Character, out int hairSlot)
                    && table.Cold(hairSlot) is { IsPlayer: true } hairTarget
                    && seat.Faction.Includes(hairTarget)
                    && hairTarget.HeadgearHair != hair.Mode)
                {
                    hairTarget.HeadgearHair = hair.Mode;
                    _assembly?.RefreshLook(hairTarget);
                }
                break;
        }
    }

    /// <summary>
    /// Applies a starting town while the server still owns the creation roster, then consumes this seat's offer.
    /// </summary>
    void FinishCreation(World world, PlayerSeat seat, int town)
    {
        var faction = seat.Faction;
        if (!seat.Starter.IsNone && seat.CreationMembers is { Length: > 0 } starters)
            seat.SpawnTowns?.Place(world, seat, starters, town);

        if (seat.Id == 0 || seat.OwnsFactionCreation && !seat.Starter.IsNone && faction.InCreation)
        {
            FinishInitialCreation(world, faction);
            return;
        }

        if (seat.CreationMembers is not { Length: > 0 } members) return;

        Editing.CharacterEditing.EndCreation(world, _assembly, members);
        seat.Starter = CharacterId.None;
        seat.CreationMembers = null;

        if (faction.InCreation) Population.SessionCommands.EnsureCoopCreator(world);
    }

    /// <summary>
    /// Ends the initial faction editor without closing a cooperative joiner's independent squad editor.
    /// </summary>
    void FinishInitialCreation(World world, PlayerFaction faction)
    {
        if (faction.InCreation)
        {
            if (faction.InitialCreationMembers is { Length: > 0 } initial)
                Editing.CharacterEditing.EndCreation(world, _assembly, initial);
            else
                Editing.CharacterEditing.EndCreation(world, _assembly);
        }

        faction.InCreation = false;
        faction.InitialCreationMembers = null;

        foreach (var creator in world.Players.Seats)
        {
            if (creator.Faction != faction || !creator.OwnsFactionCreation) continue;

            creator.OwnsFactionCreation = false;
            creator.Starter = CharacterId.None;
            creator.CreationMembers = null;
        }
    }

    /// <summary>
    /// Keeps a seat's clock request (<see cref="SetTimeScale"/>) for the server's host to apply, or forgets it when the seat withdraws it: refused for
    /// a speed that is not a number; the speed is held within the clock's range.
    /// </summary>
    static void AskForTime(World world, PlayerSeat seat, SetTimeScale time)
    {
        if (time.Withdraw)
        {
            seat.TimeRequest = null;
            return;
        }

        if (!double.IsFinite(time.Speed)) return;

        double speed = Math.Clamp(time.Speed, MinRequestedSpeed, Session.SimulationClock.MaxFastestSpeed);
        seat.TimeRequest = new PlayerSeat.ClockRequest(time.Paused, speed) { Forced = time.Forced };
    }

    /// <summary>
    /// The slowest speed a seat may ask the clock for (slow motion).
    /// </summary>
    const double MinRequestedSpeed = 0.1;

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
        var selectable = candidates.Where(id => PlayerState.SelectGateAdmits(table, id)).ToArray();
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
    /// <see cref="Squad.Independent"/>) and may control, and for a seat other than 0 one of its faction's (<see cref="PlayerSeat.MayOrder"/>); or any
    /// non-player character when <see cref="PlayerSeat.ControlNpcs"/> is on.
    /// </summary>
    static bool Selectable(World world, PlayerSeat seat, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } c) return false;
        if (!c.IsPlayer) return seat.ControlNpcs;
        if (world.Squads.IsIndependent(c.SquadId)) return false;

        return seat.Id == 0 ? seat.MayControl(c.SquadId) : seat.MayOrder(table, id);
    }

    /// <summary>
    /// Stops player characters (or controlled NPCs when <see cref="PlayerSeat.ControlNpcs"/> is on; the selection when none named), as the
    /// original's stop key (<c>FUN_1407f6470</c>, which gives no order): their order queue, second list and goal go (<c>FUN_1405074a0</c>,
    /// <see cref="PlayerOrders.Wipe"/>), their task ends, and they no longer follow.
    /// </summary>
    void Stop(World world, StopCommand stop)
    {
        bool npcs = world.Players.SeatOf(stop)?.ControlNpcs == true;
        var table = world.Characters;
        foreach (var id in world.Ordered(stop, stop.Characters))
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (!cold.IsPlayer && !npcs) continue;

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
        if (_pendingCorpseClears.Count > 0)
        {
            foreach (var clear in _pendingCorpseClears) DebugCheats.ClearCorpses(world, clear);
            _pendingCorpseClears.Clear();
        }
        SquadManagement.BuryDead(world, data?.Db, announce: true);
        world.Players.Prune(world.Characters, world.Squads);
        SquadManagement.KeepActive(world);
        PickUps.PickUpWorkers(world, _assembly);
        ContainerAccess.ContainerWorkers(world);
        foreach (var seat in world.Players.Seats)
        {
            _held.KeepHeld(world, seat);
        }

        _unstuck.Step(world, data);
    }

    /// <summary>
    /// Hashes pending unstuck state for determinism (adds nothing when empty).
    /// </summary>
    public void Hash(ref StateHasher hasher) => _unstuck.Hash(ref hasher);

    #endregion

    #region Items and money

    /// <summary>
    /// The ITEM <c>item function</c> of money (the "Cats" item): a right click or a move into the player's window turns it into cats
    /// (<c>FUN_140714a20</c>).
    /// </summary>
    public const int MoneyFunction = 14;

    /// <summary>
    /// <paramref name="units"/> of the money item <paramref name="item"/> into the purse of <paramref name="faction"/>, "{N} cats added.", priced at
    /// the record's <c>value</c>.
    /// </summary>
    internal static void Cash(World world, PopulationData? data, PlayerFaction faction, ItemInstance item, int units)
    {
        long cats = (long)(data?.Items.Info(item.Record)?.Value ?? 0) * units;
        faction.Money += cats;
        if (cats > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Inflow, Trading.EconomySource.CatsItem,
                cats, -1, faction.Index, units));
        world.Post(faction, $"{cats} cats added.");
    }

    /// <summary>
    /// Whether <paramref name="item"/> taken by <paramref name="taker"/> becomes cats instead of an item: money (<see cref="MoneyFunction"/>) going
    /// to a character of a played faction, as a right click's move into a window of the player's faction consumes it (<c>FUN_140713d20</c> calls
    /// <c>MoneyItem::consume</c> <c>FUN_14075f700</c>, <b>Verified</b>). Such a take needs no room.
    /// </summary>
    internal static bool BecomesCats(World world, CharacterCold taker, ItemInstance item) =>
        item.ItemFunction == MoneyFunction && world.Players.IsPlayed(taker.Faction);

    /// <summary>
    /// The one way money a character takes out of <paramref name="from"/> turns into cats (<see cref="BecomesCats"/>): the whole stack into the purse
    /// of the taker's faction (<see cref="Cash"/>) and out of <paramref name="from"/>. False, with nothing done, for any other take and in a world
    /// without item data (no price to pay). Never test <see cref="MoneyFunction"/> and call <see cref="Cash"/> inline for a take.
    /// </summary>
    internal static bool CashTaken(World world, PopulationData? data, CharacterCold taker, Inventory from, ItemInstance item)
    {
        if (data is null || !BecomesCats(world, taker, item) || world.Players.Played(taker.Faction) is not { } faction) return false;

        Cash(world, data, faction, item, item.Quantity);
        from.Remove(item);
        return true;
    }

    /// <summary>
    /// Puts the item on <paramref name="seat"/>'s mouse back (<see cref="HeldItems.ReturnHeldItem"/>).
    /// </summary>
    internal void ReturnHeldItem(World world, PlayerSeat seat) => _held.ReturnHeldItem(world, seat);

    /// <summary>
    /// Puts every seat's item on the mouse back.
    /// </summary>
    internal void ReturnHeldItems(World world)
    {
        foreach (var seat in world.Players.Seats)
        {
            _held.ReturnHeldItem(world, seat);
        }
    }

    /// <summary>
    /// A map item of a player character's inventory: its towns become discovered and recently discovered for the character's faction
    /// (<see cref="Items.MapItems.Read"/>), and it is used up but under Learn in place (<see cref="World.LearnInPlace"/>), where it stays for the
    /// next reader; with nothing new it stays.
    /// </summary>
    void ReadMap(World world, Items.ReadMapItem read)
    {
        var table = world.Characters;
        if (data is null || !table.TryResolveNext(read.Character, out int owner)
                || table.Cold(owner) is not { IsPlayer: true, Inventory: { } inventory } reader
                || world.Players.OfCharacter(reader) is not { } faction)
            return;
        var t = read.Item;
        var item = inventory.All().ElementAtOrDefault(t.Index);
        if (item is null || item.Record != t.Record || item.Section != t.Section || item.X != t.X || item.Y != t.Y) return;
        if (!Items.MapItems.Read(world, data, faction, item)) return;

        if (!world.LearnInPlace) inventory.RemoveOne(item);
        ItemUseObservers.Report(world, ItemUseKind.Map, item.Record, table.IdOf(owner), null, 1, true);
    }

    #endregion
}
