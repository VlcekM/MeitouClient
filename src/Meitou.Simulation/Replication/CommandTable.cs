namespace Meitou.Simulation.Replication;

/// <summary>
/// Who may send a command over the wire (docs/replication.md "Commands"): only <see cref="Seat"/> commands are taken from a remote seat. Every group
/// below has its reason; a command in another group is still encodable (a tool, a host console or a test may send it to a world it owns).
/// </summary>
public enum CommandAccess
{
    /// <summary>
    /// What a player's interface sends: orders, selection, inventory, trade, building, production and the like. Taken from a remote seat, after
    /// <see cref="CommandGate"/>'s checks of what it names.
    /// </summary>
    Seat,
    /// <summary>
    /// The host's session commands (seat 0 alone: <c>SessionCommands</c> refuses another seat's): seats joining, the mode, treaties,
    /// founding a clan, ending the new game's character creation.
    /// </summary>
    Host,
    /// <summary>
    /// Cheats and developer tools: damage, spawning, teleporting, instant move, editing the world. From a remote seat only over an admin's connection.
    /// </summary>
    Debug,
    /// <summary>
    /// The simulation's own commands, deferred by its systems or its navmesh (dialogue events and effects, AI contracts, script mods' changes, repaths).
    /// A client has no business sending them and their handlers do not check a seat.
    /// </summary>
    Server,
    /// <summary>
    /// The code-mod API (squad options, formation slots, terrain and map patches): sent by mods running in the world's own process, which no interface
    /// of a remote seat sends.
    /// </summary>
    Mod,
    /// <summary>
    /// Tools of a world's owner: the sandbox's fixed speed.
    /// </summary>
    Tool,
    /// <summary>
    /// World-wide state that a server derives from its seats instead: the one camera of the world, the build-mode flag.
    /// </summary>
    World
}

/// <summary>
/// One built-in command type: its key on the wire (a number the wire format keeps for good: never changed or reused), its type and who may send it.
/// </summary>
/// <param name="Key">The key on the wire (1 and up; 0 is a mod's command).</param>
/// <param name="Type">The command type.</param>
/// <param name="Access">Who may send it.</param>
public sealed record CommandEntry(int Key, Type Type, CommandAccess Access);

/// <summary>
/// The built-in commands' keys and access, written out so that a key never moves when a type is added or renamed. A new command type takes the next
/// unused key (212 and up; the seat commands' one-byte keys 9 to 127 are all taken) and <see cref="CommandWire.Undeclared"/> names a type that has none.
/// </summary>
public static class CommandTable
{
    /// <summary>
    /// The built-in commands.
    /// </summary>
    public static readonly IReadOnlyList<CommandEntry> Entries =
    [
        // The commands sent most often have the lowest keys
        new(1, typeof(MoveOrder), CommandAccess.Seat),
        new(2, typeof(Combat.AttackOrder), CommandAccess.Seat),
        new(3, typeof(SelectCommand), CommandAccess.Seat),
        new(4, typeof(StopCommand), CommandAccess.Seat),
        new(5, typeof(FocusCommand), CommandAccess.Seat),
        new(6, typeof(FollowOrder), CommandAccess.Seat),
        new(7, typeof(InspectCommand), CommandAccess.Seat),
        new(8, typeof(Dialogue.DialogueChoice), CommandAccess.Seat),

        // Orders: the characters named (the selection when none) take the order into their queues
        new(9, typeof(Combat.ShootAtOrder), CommandAccess.Seat),
        new(10, typeof(Carrying.StealthKoOrder), CommandAccess.Seat),
        new(11, typeof(Carrying.LootOrder), CommandAccess.Seat),
        new(12, typeof(Carrying.OpenLootOrder), CommandAccess.Seat),
        new(13, typeof(Carrying.PickUpOrder), CommandAccess.Seat),
        new(14, typeof(Carrying.PutDownOrder), CommandAccess.Seat),
        new(15, typeof(Crime.PutInCageOrder), CommandAccess.Seat),
        new(16, typeof(Crime.PayBailOrder), CommandAccess.Seat),
        new(17, typeof(Dialogue.TalkOrder), CommandAccess.Seat),
        new(18, typeof(Trading.OpenTrade), CommandAccess.Seat),
        new(19, typeof(Carrying.RescueJobCommand), CommandAccess.Seat),
        new(20, typeof(FirstAid.MedicJobCommand), CommandAccess.Seat),
        new(21, typeof(FirstAid.RestOrder), CommandAccess.Seat),
        new(22, typeof(FirstAid.SplintOrder), CommandAccess.Seat),
        new(23, typeof(FirstAid.TreatOrder), CommandAccess.Seat),
        new(24, typeof(Construction.BuildOrder), CommandAccess.Seat),
        new(25, typeof(Construction.DismantleOrder), CommandAccess.Seat),
        new(26, typeof(Production.DisposeCorpseOrder), CommandAccess.Seat),
        new(27, typeof(Production.OperateOrder), CommandAccess.Seat),
        new(28, typeof(Production.ProspectOrder), CommandAccess.Seat),
        new(29, typeof(Production.UseTurretOrder), CommandAccess.Seat),
        new(30, typeof(Locks.CageClickOrder), CommandAccess.Seat),
        new(31, typeof(Locks.DoorOrder), CommandAccess.Seat),
        new(32, typeof(Locks.DoorLockOrder), CommandAccess.Seat),
        new(33, typeof(Locks.ForceLockOrder), CommandAccess.Seat),
        new(34, typeof(Locks.GetInCageOrder), CommandAccess.Seat),
        new(35, typeof(Locks.GetOutOrder), CommandAccess.Seat),
        new(36, typeof(Locks.PickLockOrder), CommandAccess.Seat),
        new(37, typeof(Locks.PutInBedOrder), CommandAccess.Seat),
        new(38, typeof(Locks.PutShacklesOrder), CommandAccess.Seat),
        new(39, typeof(Locks.SetFreeOrder), CommandAccess.Seat),
        new(40, typeof(Locks.ShackleOrder), CommandAccess.Seat),
        new(41, typeof(Locks.TakeOffShacklesOrder), CommandAccess.Seat),
        new(42, typeof(Locks.UseBedOrder), CommandAccess.Seat),
        new(43, typeof(Items.OpenContainerOrder), CommandAccess.Seat),
        new(44, typeof(Items.PickUpItemOrder), CommandAccess.Seat),
        new(45, typeof(Player.ManoeuvreCommand), CommandAccess.Seat),
        new(46, typeof(Player.OrdersCommand), CommandAccess.Seat),
        new(47, typeof(Player.RunSpeedCommand), CommandAccess.Seat),
        new(48, typeof(Player.StandUpCommand), CommandAccess.Seat),

        // Selection, inspection and the view of the seat
        new(49, typeof(ShowInventoryCommand), CommandAccess.Seat),
        new(50, typeof(InspectBuildingCommand), CommandAccess.Seat),
        new(51, typeof(SeenDiscoveriesCommand), CommandAccess.Seat),
        new(52, typeof(Items.ShowContainers), CommandAccess.Seat),
        new(53, typeof(Items.CloseContainer), CommandAccess.Seat),

        // Squads and the faction
        new(54, typeof(Factions.NewSquadCommand), CommandAccess.Seat),
        new(55, typeof(Factions.RenameSquadCommand), CommandAccess.Seat),
        new(56, typeof(Factions.SquadShapeCommand), CommandAccess.Seat),
        new(57, typeof(Factions.RemoveSquadCommand), CommandAccess.Seat),
        new(58, typeof(Factions.MoveToSquadCommand), CommandAccess.Seat),
        new(59, typeof(Factions.ReorderSquadCommand), CommandAccess.Seat),
        new(60, typeof(Factions.ActiveSquadCommand), CommandAccess.Seat),
        new(61, typeof(Factions.DismissCommand), CommandAccess.Seat),
        new(62, typeof(Player.SquadAiCommand), CommandAccess.Seat),
        new(63, typeof(Player.SquadFormationCommand), CommandAccess.Seat),
        new(64, typeof(Player.RenameFactionCommand), CommandAccess.Seat),
        new(299, typeof(Player.SetFactionTagCommand), CommandAccess.Seat),
        new(216, typeof(Player.SetFactionColourCommand), CommandAccess.Seat),

        // Items, inventories, trade and conversations
        new(65, typeof(Items.DropHeld), CommandAccess.Seat),
        new(66, typeof(Items.GiveHeld), CommandAccess.Seat),
        new(67, typeof(Items.LiftItem), CommandAccess.Seat),
        new(68, typeof(Items.PlaceHeld), CommandAccess.Seat),
        new(69, typeof(Items.ReturnHeld), CommandAccess.Seat),
        new(70, typeof(Items.RotateHeld), CommandAccess.Seat),
        new(71, typeof(Items.QuickMoveItem), CommandAccess.Seat),
        new(72, typeof(Items.ReadMapItem), CommandAccess.Seat),
        new(73, typeof(Items.ArrangeInventory), CommandAccess.Seat),
        new(74, typeof(Items.RotateItem), CommandAccess.Seat),
        new(75, typeof(Carrying.TakeLootItem), CommandAccess.Seat),
        new(76, typeof(Carrying.PutLootItem), CommandAccess.Seat),
        new(77, typeof(Trading.BuyItem), CommandAccess.Seat),
        new(211, typeof(Trading.ReadBlueprint), CommandAccess.Seat),
        new(78, typeof(Trading.SellItem), CommandAccess.Seat),
        new(79, typeof(Trading.ArrangeStock), CommandAccess.Seat),
        new(80, typeof(Trading.CloseTrade), CommandAccess.Seat),
        new(81, typeof(Dialogue.ConfirmCharacterTrade), CommandAccess.Seat),
        new(82, typeof(Dialogue.CloseCharacterTrade), CommandAccess.Seat),
        new(83, typeof(Dialogue.EndConversation), CommandAccess.Seat),
        new(84, typeof(Dialogue.AreaArrival), CommandAccess.Seat),

        // Buildings, towns and doors
        new(85, typeof(Construction.PlaceBuildings), CommandAccess.Seat),
        new(86, typeof(Construction.MoveBuilding), CommandAccess.Seat),
        new(87, typeof(Construction.CancelSite), CommandAccess.Seat),
        new(88, typeof(Construction.ConfirmDismantle), CommandAccess.Seat),
        new(89, typeof(Construction.PauseSite), CommandAccess.Seat),
        new(90, typeof(Construction.RenameSite), CommandAccess.Seat),
        new(91, typeof(Construction.RenameTown), CommandAccess.Seat),
        new(92, typeof(Construction.SetBuildingPublic), CommandAccess.Seat),
        new(93, typeof(Construction.SetTownPublic), CommandAccess.Seat),
        new(94, typeof(Construction.UpgradeSite), CommandAccess.Seat),
        new(95, typeof(Construction.DowngradeSite), CommandAccess.Seat),
        new(96, typeof(Locks.BuyBuilding), CommandAccess.Seat),
        new(97, typeof(Locks.ToggleDoorsOrder), CommandAccess.Seat),
        new(98, typeof(Locks.ToggleDoorLocksOrder), CommandAccess.Seat),

        // Jobs, crafting, research and machines
        new(99, typeof(Production.AddJob), CommandAccess.Seat),
        new(100, typeof(Production.AddOrderJob), CommandAccess.Seat),
        new(101, typeof(Production.MoveJob), CommandAccess.Seat),
        new(102, typeof(Production.RemoveJob), CommandAccess.Seat),
        new(103, typeof(Production.ArrangeMachine), CommandAccess.Seat),
        new(104, typeof(Production.CancelCraft), CommandAccess.Seat),
        new(105, typeof(Production.QueueCraft), CommandAccess.Seat),
        new(106, typeof(Production.MoveCraft), CommandAccess.Seat),
        new(107, typeof(Production.RepeatCrafts), CommandAccess.Seat),
        new(108, typeof(Production.QueueResearch), CommandAccess.Seat),
        new(109, typeof(Production.CancelResearch), CommandAccess.Seat),
        new(110, typeof(Production.MoveResearch), CommandAccess.Seat),
        new(111, typeof(Production.IncinerateFurnace), CommandAccess.Seat),
        new(112, typeof(Production.SetMachinePower), CommandAccess.Seat),
        new(113, typeof(Production.SetStoragePriority), CommandAccess.Seat),
        new(114, typeof(Production.PutInMachine), CommandAccess.Seat),
        new(115, typeof(Production.TakeFromMachine), CommandAccess.Seat),

        // The character editor
        new(116, typeof(Editing.EditCharacter), CommandAccess.Seat),
        new(117, typeof(Editing.InPlayEditorOpened), CommandAccess.Seat),

        // The seat's clock request (a replica's speed and pause buttons)
        new(118, typeof(SetTimeScale), CommandAccess.Seat),

        // A seat moving between human factions in the free clans mode
        new(119, typeof(Factions.ClanFoundCommand), CommandAccess.Seat),
        new(120, typeof(Factions.ClanInviteCommand), CommandAccess.Seat),
        new(121, typeof(Factions.ClanAcceptCommand), CommandAccess.Seat),
        new(122, typeof(Factions.ClanDeclineCommand), CommandAccess.Seat),
        new(123, typeof(Factions.ClanLeaveCommand), CommandAccess.Seat),
        new(208, typeof(RestartClanCommand), CommandAccess.Seat),

        // Giving a property to another human faction, and claiming an abandoned one
        new(124, typeof(Construction.PropertyOfferCommand), CommandAccess.Seat),
        new(125, typeof(Construction.PropertyAcceptCommand), CommandAccess.Seat),
        new(126, typeof(Construction.PropertyDeclineCommand), CommandAccess.Seat),
        new(127, typeof(Construction.PropertyCancelCommand), CommandAccess.Seat),
        new(214, typeof(Construction.PropertyClaimCommand), CommandAccess.Seat),

        // Session commands of the host (seat 0)
        new(128, typeof(SeatJoinCommand), CommandAccess.Host),
        new(129, typeof(PlayerModeCommand), CommandAccess.Host),
        new(209, typeof(MutualWarCommand), CommandAccess.Host),
        new(130, typeof(TreatyCommand), CommandAccess.Host),
        new(131, typeof(Factions.FoundClanCommand), CommandAccess.Host),
        new(132, typeof(Editing.FinishCreation), CommandAccess.Seat),
        new(203, typeof(SeatFactionCommand), CommandAccess.Host),
        new(281, typeof(RecoverOwnershipCommand), CommandAccess.Host),
        new(295, typeof(Factions.OperatorKickCommand), CommandAccess.Host),
        new(296, typeof(Factions.OperatorRenameCommand), CommandAccess.Host),
        new(297, typeof(Factions.OperatorCoalitionCommand), CommandAccess.Host),
        new(304, typeof(Factions.OperatorRebindCommand), CommandAccess.Host),
        new(305, typeof(Factions.OperatorAddMemberCommand), CommandAccess.Host),

        // War and peace between human factions
        new(204, typeof(Factions.DeclareWarCommand), CommandAccess.Seat),
        new(205, typeof(Factions.OfferPeaceCommand), CommandAccess.Seat),
        new(206, typeof(Factions.WithdrawPeaceCommand), CommandAccess.Seat),
        new(207, typeof(Factions.DeclinePeaceCommand), CommandAccess.Seat),
        new(210, typeof(Factions.ReleaseCarriedCommand), CommandAccess.Seat),

        // Who runs a human faction (its owner's)
        new(212, typeof(Factions.FactionRoleCommand), CommandAccess.Seat),
        new(215, typeof(Trading.ExchangeCommand), CommandAccess.Seat),
        new(213, typeof(Factions.SquadControlCommand), CommandAccess.Seat),

        // World-wide state a server derives from its seats
        new(133, typeof(Bodies.CameraViewCommand), CommandAccess.World),
        new(134, typeof(Construction.BuildModeClosed), CommandAccess.Seat),

        // The simulation's own commands (deferred by its systems, the navmesh, dialogue effects)
        new(135, typeof(Dialogue.DialogueEvent), CommandAccess.Server),
        new(136, typeof(Trading.OpenTradeNow), CommandAccess.Server),
        new(137, typeof(Ai.ChangeAi), CommandAccess.Server),
        new(138, typeof(Ai.StartContract), CommandAccess.Server),
        new(139, typeof(Ai.EndContract), CommandAccess.Server),
        new(140, typeof(Ai.VisitTown), CommandAccess.Server),
        new(141, typeof(Ai.SetSquadPackages), CommandAccess.Server),
        new(142, typeof(RepathCommand), CommandAccess.Server),
        new(143, typeof(Scripting.ScriptAddFed), CommandAccess.Server),
        new(144, typeof(Scripting.ScriptAmputate), CommandAccess.Server),
        new(145, typeof(Scripting.ScriptGiveItems), CommandAccess.Server),
        new(146, typeof(Scripting.ScriptRemoveItems), CommandAccess.Server),
        new(147, typeof(Scripting.ScriptSetBlood), CommandAccess.Server),
        new(276, typeof(Scripting.ScriptSetAppearance), CommandAccess.Server),
        new(277, typeof(Scripting.ScriptSetRace), CommandAccess.Server),
        new(278, typeof(Scripting.ScriptSetStat), CommandAccess.Server),
        new(279, typeof(Scripting.ScriptSetPartHealth), CommandAccess.Server),
        new(283, typeof(Scripting.ScriptRename), CommandAccess.Server),
        new(284, typeof(Scripting.ScriptSetKnockoutTimer), CommandAccess.Server),
        new(285, typeof(Scripting.ScriptSpawnCharacter), CommandAccess.Server),

        // The code-mod API (no interface sends them)
        new(148, typeof(Ai.SetSquadAutonomy), CommandAccess.Mod),
        new(149, typeof(Ai.SetSquadConduct), CommandAccess.Mod),
        new(150, typeof(Ai.SetSquadHome), CommandAccess.Mod),
        new(151, typeof(Ai.SetSquadWork), CommandAccess.Mod),
        new(152, typeof(Factions.SetSquadUncounted), CommandAccess.Mod),
        new(153, typeof(Factions.SetSquadOptions), CommandAccess.Mod),
        new(154, typeof(Factions.SetSquadPurse), CommandAccess.Mod),
        new(155, typeof(Factions.SetSquadDormant), CommandAccess.Mod),
        new(156, typeof(Trading.SetSquadShop), CommandAccess.Mod),
        new(157, typeof(SquadFormationSlots), CommandAccess.Mod),
        new(158, typeof(Ground.SetMapPatch), CommandAccess.Mod),
        new(159, typeof(Ground.RemoveMapPatch), CommandAccess.Mod),
        new(160, typeof(Ground.SetTerrainPatch), CommandAccess.Mod),
        new(161, typeof(Ground.RemoveTerrainPatch), CommandAccess.Mod),

        // Tools (the sandbox, the level editor)
        new(162, typeof(SandboxMovement), CommandAccess.Tool),

        // Debug and developer commands
        new(163, typeof(DebugAnimalAge), CommandAccess.Debug),
        new(164, typeof(DebugAutoHeal), CommandAccess.Debug),
        new(165, typeof(DebugClearBounties), CommandAccess.Debug),
        new(166, typeof(DebugClearBuilding), CommandAccess.Debug),
        new(167, typeof(DebugDamage), CommandAccess.Debug),
        new(168, typeof(DebugDamageMultiplier), CommandAccess.Debug),
        new(169, typeof(DebugDestroyHeld), CommandAccess.Debug),
        new(170, typeof(DebugExplode), CommandAccess.Debug),
        new(171, typeof(DebugForceHits), CommandAccess.Debug),
        new(172, typeof(DebugGigachadmode), CommandAccess.Debug),
        new(173, typeof(DebugGiveItem), CommandAccess.Debug),
        new(174, typeof(DebugGuard), CommandAccess.Debug),
        new(175, typeof(DebugHeal), CommandAccess.Debug),
        new(313, typeof(DebugHealArea), CommandAccess.Debug),
        new(176, typeof(DebugHoldItem), CommandAccess.Debug),
        new(177, typeof(DebugInstantMove), CommandAccess.Debug),
        new(178, typeof(DebugKill), CommandAccess.Debug),
        new(179, typeof(DebugKnockOut), CommandAccess.Debug),
        new(180, typeof(DebugMaxSkills), CommandAccess.Debug),
        new(181, typeof(DebugMoney), CommandAccess.Debug),
        new(182, typeof(DebugNoStumble), CommandAccess.Debug),
        new(183, typeof(DebugOnePunch), CommandAccess.Debug),
        new(184, typeof(DebugPlaceBuilding), CommandAccess.Debug),
        new(185, typeof(DebugPlaceItem), CommandAccess.Debug),
        new(186, typeof(Construction.DebugPlacePlayerBuildings), CommandAccess.Debug),
        new(306, typeof(Construction.DebugMoveBuilding), CommandAccess.Debug),
        new(187, typeof(DebugPutItem), CommandAccess.Debug),
        new(188, typeof(DebugRecruit), CommandAccess.Debug),
        new(189, typeof(Construction.DebugRemovePlayerBuilding), CommandAccess.Debug),
        new(190, typeof(DebugSay), CommandAccess.Debug),
        new(191, typeof(DebugSetHunger), CommandAccess.Debug),
        new(192, typeof(DebugSetModSkills), CommandAccess.Debug),
        new(193, typeof(DebugSetRelation), CommandAccess.Debug),
        new(194, typeof(DebugSetStatValues), CommandAccess.Debug),
        new(195, typeof(DebugSetStats), CommandAccess.Debug),
        new(196, typeof(DebugSpawn), CommandAccess.Debug),
        new(197, typeof(DebugStats1000), CommandAccess.Debug),
        new(198, typeof(DebugStripItems), CommandAccess.Debug),
        new(199, typeof(DebugTeleport), CommandAccess.Debug),
        new(200, typeof(DebugUnlockResearch), CommandAccess.Debug),
        new(201, typeof(DebugWake), CommandAccess.Debug),
        new(202, typeof(DebugSpawnSquad), CommandAccess.Debug),
        new(225, typeof(DebugRemoveLimb), CommandAccess.Debug),
        new(226, typeof(DebugResuscitate), CommandAccess.Debug),
        new(234, typeof(DebugResearch), CommandAccess.Debug),
        new(242, typeof(DebugFastBuild), CommandAccess.Debug),
        new(243, typeof(DebugFastCraft), CommandAccess.Debug),
        new(244, typeof(DebugDiscoverTowns), CommandAccess.Debug),
        new(246, typeof(DebugFreeBuild), CommandAccess.Debug),
        new(268, typeof(DebugClearCorpses), CommandAccess.Debug),
        new(301, typeof(DebugClearItems), CommandAccess.Debug),
        new(269, typeof(DebugHideName), CommandAccess.Debug),
        new(270, typeof(DebugControlNpcs), CommandAccess.Debug),
        new(282, typeof(DebugSetWeather), CommandAccess.Debug),
        new(293, typeof(DebugResetPopulation), CommandAccess.Debug),
        new(291, typeof(DebugPutTown), CommandAccess.Debug),
        new(292, typeof(DebugRemoveTown), CommandAccess.Debug),
        new(294, typeof(DebugSetRoads), CommandAccess.Debug),
        new(307, typeof(Ground.DebugSetMapFeatureZones), CommandAccess.Debug),
        new(308, typeof(Ground.DebugSetFogVolumes), CommandAccess.Debug),

        // Alliances, outpost trade visibility, shop orders, and map pins
        new(217, typeof(Factions.OfferAllianceCommand), CommandAccess.Seat),
        new(218, typeof(Factions.BreakAllianceCommand), CommandAccess.Seat),
        new(219, typeof(Construction.SetTownTradeVisibility), CommandAccess.Seat),
        new(220, typeof(Trading.ShopOrderCommand), CommandAccess.Seat),
        new(221, typeof(Player.AddMapPinCommand), CommandAccess.Seat),
        new(222, typeof(Player.RemoveMapPinCommand), CommandAccess.Seat),
        new(223, typeof(Player.UpdateMapPinCommand), CommandAccess.Seat),
        new(224, typeof(Player.UnstuckCommand), CommandAccess.Seat),
        new(227, typeof(Construction.ListHouseForSaleCommand), CommandAccess.Seat),
        new(298, typeof(Construction.ReturnHouseCommand), CommandAccess.Seat),
        new(228, typeof(Construction.BuyListedHouseCommand), CommandAccess.Seat),
        new(229, typeof(Construction.HouseReclaimCommand), CommandAccess.Seat),
        new(230, typeof(Construction.HouseReclaimCancelCommand), CommandAccess.Seat),
        new(231, typeof(Construction.ListHouseForRentCommand), CommandAccess.Seat),
        new(232, typeof(Construction.RentListedHouseCommand), CommandAccess.Seat),
        new(233, typeof(Construction.EndLeaseCommand), CommandAccess.Seat),
        new(235, typeof(Construction.SetSitePublicUse), CommandAccess.Seat),
        new(236, typeof(Construction.SetInnRentCommand), CommandAccess.Seat),
        new(237, typeof(Construction.LinkInnChestCommand), CommandAccess.Seat),
        new(238, typeof(Construction.RentInnUnitCommand), CommandAccess.Seat),
        new(239, typeof(Construction.EndInnLeaseCommand), CommandAccess.Seat),
        new(240, typeof(Trading.SetShopSign), CommandAccess.Seat),
        new(241, typeof(Items.SetSlotHidden), CommandAccess.Seat),
        new(245, typeof(Player.HaulReachCommand), CommandAccess.Seat),
        new(247, typeof(Production.SetStorageShopStock), CommandAccess.Seat),
        new(248, typeof(Carrying.OfferPickUpCommand), CommandAccess.Seat),
        new(249, typeof(Carrying.AcceptPickUpOfferCommand), CommandAccess.Seat),
        new(250, typeof(Carrying.DeclinePickUpOfferCommand), CommandAccess.Seat),
        new(251, typeof(Production.SetJobHaulReach), CommandAccess.Seat),
        new(252, typeof(Construction.SetSiteAccessTier), CommandAccess.Seat),
        new(253, typeof(Factions.CoalitionCreateCommand), CommandAccess.Seat),
        new(254, typeof(Factions.CoalitionInviteCommand), CommandAccess.Seat),
        new(255, typeof(Factions.CoalitionRespondCommand), CommandAccess.Seat),
        new(256, typeof(Factions.CoalitionLeaveCommand), CommandAccess.Seat),
        new(257, typeof(Factions.CoalitionKickCommand), CommandAccess.Seat),
        new(258, typeof(Factions.CoalitionTransferLeadCommand), CommandAccess.Seat),
        new(259, typeof(Factions.CoalitionDisbandCommand), CommandAccess.Seat),
        new(260, typeof(Factions.TacticalPingCommand), CommandAccess.Seat),
        new(261, typeof(Factions.WarDeclareBlocCommand), CommandAccess.Seat),
        new(262, typeof(Factions.WarRespondProposalCommand), CommandAccess.Seat),
        new(263, typeof(Factions.WarWithdrawProposalCommand), CommandAccess.Seat),
        new(264, typeof(Factions.WarRequestJoinCommand), CommandAccess.Seat),
        new(265, typeof(Factions.WarRespondJoinCommand), CommandAccess.Seat),
        new(266, typeof(Factions.WarOfferPeaceCommand), CommandAccess.Seat),
        new(267, typeof(Factions.WarRespondPeaceCommand), CommandAccess.Seat),
        new(271, typeof(Factions.CoalitionWithdrawInviteCommand), CommandAccess.Seat),
        new(272, typeof(Factions.TransferOwnershipCommand), CommandAccess.Seat),
        new(273, typeof(Factions.ClanKickCommand), CommandAccess.Seat),
        new(274, typeof(Factions.ClanWithdrawInviteCommand), CommandAccess.Seat),
        new(275, typeof(Combat.SparCommand), CommandAccess.Seat),
        new(280, typeof(Items.SetItemDye), CommandAccess.Seat),
        new(286, typeof(Construction.SetTownAllyBuildAccess), CommandAccess.Seat),
        new(287, typeof(DebugChristmas), CommandAccess.Debug),
        new(288, typeof(ChristmasCostume), CommandAccess.Seat),
        new(289, typeof(Ground.SetMapOrigin), CommandAccess.Mod),
        new(290, typeof(Items.SetHeadgearHair), CommandAccess.Seat),
        new(312, typeof(Progression.ArenaAdmin), CommandAccess.Debug),
        new(311, typeof(Progression.ArenaOrder), CommandAccess.Seat),
        new(310, typeof(Progression.DebugHubTier), CommandAccess.Debug),
        new(309, typeof(Progression.ProjectOrder), CommandAccess.Seat),
        new(300, typeof(Construction.DismantleStashCommand), CommandAccess.Seat),
        new(302, typeof(Production.AdjustCraftBill), CommandAccess.Seat),
        new(303, typeof(Production.EditCraftBill), CommandAccess.Seat),
    ];

    /// <summary>
    /// The command types (and the base types of command types, by full name, for those in assemblies this one cannot reference) that never cross the
    /// wire, with why.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> LocalOnly = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [typeof(Locks.GateRegionsCommand).FullName!] = "Carries the host's live navmesh object (IGateRegions), made by its nav streamer.",
        ["Meitou.Lua.LuaUiCommand"] = "A key or a click handed to the Lua scripts, which run in the process of the world they mod."
    };
}
