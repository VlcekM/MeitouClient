# Replication

Wave 4's design notes for zone-chunked replication; each section is written by the part that owns it.

## Snapshot members

A server publishes one world and shows each seat its own view of it. Every member of `CharacterSnapshot` and `WorldSnapshot` is in exactly one
bucket (`SnapshotBucket`, carried by each member as `SnapshotBucketAttribute`), by the widest viewer its value depends on:

- **Public**: the same for every viewer; goes into the zone chunk.
- **Faction**: depends on the viewer's faction only; the faction overlay.
- **Seat**: depends on the viewer's seat (selection, inspected, pointed, open windows, held item, sessions); the seat overlay.
- **Derived**: the replica computes it exactly from the public, faction and seat data it receives (`SnapshotDerive`); not sent.
- **Host**: meaningless on a replica; not sent.

A Faction or Seat member has a **neutral value**: what a viewer with no faction and an empty seat gets (null, empty, false, 0, -1 or `None`,
as the member's default). An overlay lists only the characters (and the views) whose value differs from neutral. Where the neutral value is not
the default, the note says so (`Activity`, `IsTrader`). `CharacterSnapshot.CloneNeutral` is the one place that resets a snapshot's non-public
members to neutral; the fills that follow write every non-public member again.

Counts: `CharacterSnapshot` 112 members (Public 76, Faction 2, Seat 31, Derived 2, Host 1); `WorldSnapshot` 67 (Public 31, Faction 14, Seat 21, Derived 0, Host 1), `Tick` and `Characters` included. Every member is
classified.

**Verified** by a headless server world loaded from a mid-game save with 7 seats (the host's and 6 clan seats; a selection on every seat, a pointed NPC,
and on some seats an inspected NPC, an open loot, a pinned window or shown machines; one unconscious NPC inside a building of the first player's
faction), every property of every character and every world member compared by value every 100 ticks over 200 ticks with the far cadence's tiers off:
a seat's snapshot composed from the parts (`ComposeFor`) equals the one with every character filled for the seat (`FullFor`) and the one made by the
single fill (`ReferenceCharactersFor`); `FullFor` of seat 0 equals `World.Snapshot`; the public members of every character are the same for
every seat; the faction part's building owners agree with `InPlayerBuilding` at 6,400 points round 427 buildings. **Observed** with the tiers on
(300 ticks): `ComposeFor` equals `FullFor` still; the single fill differs from them only in `Task` and `Prison` of the few characters the far
cadence skipped, which are published as the last publish had them (so a seat's snapshot holds that older value for them too).

**Observed** cost (Release, shared machine, a server world of about 2,300 characters with 20 clan seats and the host's, each with its squad
selected, two runs of 600 ticks): the public part 0.19-0.27 ms a tick (77 KB allocated); a faction part 0.12-0.17 ms (8 KB), 21 factions; a seat
part 0.13-0.18 ms (75 KB) with 3.3 characters singled out each, 21 seats. The host's own publish, a single player's world, before and after: 4.1 and
4.5 against 4.3 and 4.5 ms a tick, 2.02 against 2.01 MB allocated a tick.

### Per-seat publish

`World.Publish` builds the snapshot for a viewer (`PlayerState`; `World.Player` for the host's own publish, `PlayerRoster.ViewOf(seat)` for any
seat): every read of the player in the publish reads the viewer. The characters are filled public members first, then the viewer's faction's
(`FillFaction`), then its seat's (`FillSeat`); the world views are `PublicViewsOf`, `FactionViewsOf(faction)` and `SeatViewsOf(viewer)`, which
`WorldSnapshot.WithViewer` puts together. A single player's snapshot is the same members in the same values as before the split.

With `WorldSettings.Server` set (or on request in any world) `World.PublishedParts` hands out a `ReplicationParts` for the last publish:

- the public part, made once: `Characters` (one public `CharacterSnapshot` per living slot; read only its Public members), `Character(slot)`,
  `ZoneOf(character)` (`WorldLayout.ZoneOf` of its position), `ByZone` (the public characters grouped by zone), `PublicMachines` and `Snapshot`
  (its Public members);
- `FactionOf(faction)` a `FactionPart`, once per human faction: `Views` (a snapshot carrying the Faction world members), `Characters` (only those
  whose Faction members differ from neutral: a faction shop's human trader, an NPC asleep or unconscious in the faction's building) and
  `HostileRow`, the faction's relation row that `HostileToPlayer` derives from;
- `SeatOf(seat)` a `SeatPart`, per seat: `Views` (the Seat world members), `Characters` (only the characters its selection, inspected, pointed,
  open loot, pinned windows and trade customer single out, each filled for the seat), `ShownMachines` and `KoAttacker`, the member
  `CanStealthKo` derives from;
- `FullFor(seat)` and `ComposeFor(seat)`, two O(characters) snapshots of what the seat sees (the reference and what a replica rebuilds from the
  parts); `ReferenceCharactersFor(seat)`, the single fill for the seat's viewer, for checks.

A server's world keeps the machines' view cache for the neutral views and puts each seat's shown storages on top; `World.Snapshot` is still the
first player's view. `IDialogueSource` and `ITradeSource` gained seat-taking members (default: seat 0's only; `DialogueSystem` and `TradeSystem`
answer for any seat); `ISnapshotSource.Publish(world)` keeps its signature (its views are Host). The character trading window and the dialogue
request are seat 0's only.

### Member tables

`CharacterSnapshot`:

| Member | Bucket | Source | Note |
| --- | --- | --- | --- |
| `Id` | Public | the table slot and generation |  |
| `Appearance` | Public | cold row |  |
| `Position` | Public | tick state; a character on water is lowered (`DrawnPosition`) | zone of the chunk it goes in: `ReplicationParts.ZoneOf` |
| `Yaw` | Public | tick state |  |
| `Animations` | Public | animation system (`Publish`) or the state's clip |  |
| `DrawYaw` | Public | cold animation |  |
| `Faction` | Public | cold row |  |
| `WeaponDrawn` | Public | cold row |  |
| `RangedDrawn` | Public | cold row |  |
| `BackDrawn` | Public | cold row |  |
| `HasFlies` | Public | cold row |  |
| `CrossbowShots` | Public | cold row |  |
| `StuckBolts` | Public | cold row |  |
| `Name` | Public | cold row |  |
| `RecordId` | Public | cold row |  |
| `SquadId` | Public | cold row |  |
| `IsPlayer` | Public | cold row | of any human faction |
| `IsTrader` | Faction | NPC: dialogue `Trades`, else the squad's shop; human character: `TradeSystem.KeepsFactionShop` for the viewer's faction | neutral: the NPC value, false for a human character; only a human character of a squad whose faction shop is open to the viewer's faction differs |
| `IsDiplomat` | Public | cold NPC class |  |
| `Selected` | Seat | `seat.Selection` holds the id (human characters only) | neutral false |
| `FirstSelected` | Seat | the seat's selection lead (`ViewerFacts.LeadSlot`) | neutral false; depends on selection order, not on `Selected` |
| `Inspected` | Seat | `seat.Inspected` is the id, not selected | neutral false |
| `Orders` | Public | cold row |  |
| `RunSpeed` | Public | cold row |  |
| `Jobs` | Public | cold perma-jobs, one array per slot while unchanged |  |
| `Path` | Seat | cold path from the cursor, selected or inspected character walking | neutral empty |
| `PathExact` | Seat | cold path, as `Path` | neutral `int.MaxValue` |
| `Body` | Public | `BodyOf`: medical state and race (null without either) |  |
| `Build` | Public | stats-driven body build; its bone shape is kept once per character (`ShapedBuild`) | the shape is rebuilt only for the player's faction: the first player's in a single player's world, any human faction's on a server, so no viewer's value differs |
| `Bounties` | Seat | `CrimeSystem.Lines` of a selected or inspected character | neutral empty |
| `Slave` | Public | cold slave state, owner faction name, looks, hours left |  |
| `Disguise` | Seat | selected or inspected character of the viewer's faction with a disguise or wanted time | neutral null; the faction compare makes it the seat's |
| `Status` | Seat | `StatusOf` of a selected or inspected character | neutral null |
| `KidnapVictim` | Seat | cold flag, selected or inspected only | neutral false |
| `Skills` | Seat | cold stats, selected or inspected only | neutral null |
| `AllSkills` | Seat | cold stats, race or medical state, selected or inspected only | neutral empty |
| `SkillXpMultipliers` | Seat | cold stats, race or medical state, selected or inspected only | neutral empty |
| `HealthParts` | Seat | cold stats, race or medical state, selected or inspected only | neutral empty |
| `Meters` | Seat | cold stats, race or medical state, selected or inspected only | neutral empty |
| `ModSkills` | Seat | cold stats, race or medical state, selected or inspected only | neutral empty |
| `Effects` | Seat | cold stats, race or medical state, selected or inspected only | neutral empty |
| `LimbBits` | Public | medical state |  |
| `BloodAmounts` | Public | medical state |  |
| `Knockdown` | Public | cold row |  |
| `ClosedSlots` | Seat | selected or inspected character, or one an inventory window shows | neutral empty |
| `Hud` | Seat | `HudOf` of a selected or inspected character | neutral null |
| `ItemGrid` | Seat | `InventoryViewOf` of a character an inventory window shows: the first, lead or opener of the selection (every selected one with `AllSelectedGrids`), the open loot, a pinned window's, the trade's held customer | neutral null; weight counts the seat's held item, item stealing chances the seat's loot opener |
| `CarriedBy` | Public | cold row |  |
| `HeldBy` | Public | cold mod hold |  |
| `Carry` | Public | cold carry pose, while carried |  |
| `Lean` | Public | bed fixture or cold mod hold |  |
| `Anchor` | Public | cold draw anchor |  |
| `BoneMeshes` | Public | cold row |  |
| `HeldTool` | Public | work events and the task |  |
| `Mouth` | Public | cold row |  |
| `MouthTone` | Public | cold row |  |
| `WorkEvents` | Public | the task and cold row |  |
| `Scale` | Public | cold animal scale |  |
| `TagHeight` | Public | combat system name tag height |  |
| `DrawDistanceScale` | Public | cold race |  |
| `Task` | Public | tick state |  |
| `LookAt` | Public | `LookTargets.Gather`, once a publish |  |
| `PickingLock` | Public | cold row and fixtures |  |
| `WorkingShackles` | Public | cold row and fixtures |  |
| `Engineering` | Public | cold row and fixtures |  |
| `InBed` | Public | cold row and fixtures |  |
| `Imprisoned` | Public | cold row and fixtures |  |
| `CageOpen` | Public | cold row and fixtures |  |
| `StayingLow` | Public | cold row and fixtures |  |
| `InCombat` | Public | cold row |  |
| `Threatened` | Public | aggro system senses |  |
| `Attacking` | Public | combat system |  |
| `CombatMode` | Public | combat system |  |
| `FightsPlayer` | Public | an NPC in combat whose target is a character of any human faction | public: the target is a human character for every viewer |
| `NoLootGuilt` | Public | cold NPC class and faction record |  |
| `Shackled` | Public | worn shackles in the inventory |  |
| `ShacklesLocked` | Seat | worn shackles of a character shown (selected, inspected or pointed at) | neutral false |
| `ShackleLevel` | Seat | as `ShacklesLocked` | neutral 0 |
| `ShacklesOpen` | Seat | shown human character with open shackles | neutral false |
| `CanBeShackled` | Seat | shown NPC | neutral false |
| `CarriesShackles` | Seat | selected character | neutral false |
| `HasMedkit` | Seat | selected character | neutral false |
| `HasSplintKit` | Seat | selected character | neutral false |
| `PortraitSerial` | Public | cold row |  |
| `LastingId` | Public | cold row |  |
| `Carrying` | Public | cold row |  |
| `Activity` | Seat | `AiSystem.ActivityText`: a human character's line for every viewer, a shown NPC's for the seat that shows it | neutral: the line of a human character, null for an NPC |
| `Decision` | Host | the decision trace, filled only while a decision trace is being taken (a developer aid of the host) | not sent: a replica takes no decisions |
| `WeatherNotice` | Public | cold row |  |
| `WeatherNoticeProtection` | Public | cold row |  |
| `Stealth` | Public | watchers of a sneaking human character | masking against other factions is the encoder's, not the publish's |
| `Light` | Public | sight system, sneaking human character |  |
| `Bar` | Public | lock, cut, deliver, prospect and train bars of a human character, or a mod's bar |  |
| `StealthKoChance` | Seat | `CarrySystem.StealthKoChance` of a shown NPC against the selection's knock-out member | neutral null |
| `CanStealthKo` | Derived | the seat's knock-out member (`SeatPart.KoAttacker`) is another character than this NPC, which `CanBeKnockedOut`: alive with a body, not carried, not an animal | `SnapshotDerive.CanStealthKo` from public `IsPlayer`, `Body`, `CarriedBy`, `Animal` and the seat's `KoAttacker` |
| `KidnapChance` | Seat | `CarrySystem.KidnapChance` of a shown NPC against the selection's lead | neutral null |
| `LockpickSkill` | Public | cold stats of a human character |  |
| `Asleep` | Public | cold row and table |  |
| `Down` | Public | cold row and table |  |
| `Conscious` | Public | cold row and table |  |
| `Standing` | Public | cold row and table |  |
| `Animal` | Public | cold row and table |  |
| `HostileToPlayer` | Derived | the character fights a human player's character, or its faction is hostile to the viewer's faction (`CharacterFacts.HostileToPlayer`) | `SnapshotDerive.HostileToPlayer` from public `FightsPlayer` and `Faction` and the faction part's `HostileRow` |
| `CanOpenInventory` | Public | `CarrySystem.Openable`, with no opener |  |
| `ModOpensInventory` | Public | mod inventory access filters |  |
| `Prison` | Public | cold prison state and its cage fixture |  |
| `Turret` | Public | combat system or the squad's turret claim |  |
| `RangedLine` | Seat | combat system, selected or inspected character | neutral null |
| `BedRecoveryRate` | Seat | body system, selected or inspected character in a bed | neutral null |
| `InPlayerBuilding` | Faction | an NPC asleep or unconscious inside a complete building with doors owned by the viewer's faction | neutral false; `FactionPart.Characters` lists the few that differ |
| `Watchers` | Public | aggro system, watchers of a sneaking human character | masking as `Stealth` |
| `Ragdoll` | Public | ragdoll system pose |  |

`WorldSnapshot`:

| Member | Bucket | Source | Note |
| --- | --- | --- | --- |
| `Tick` | Public | the world's tick |  |
| `Characters` | Public | the living characters in slot order | the list and its membership are public; each member has its own bucket above |
| `TutorialFacts` | Public | every human faction's characters (`PublishTutorialFacts`) | a single player's tutorial facts; on a server they span every human faction |
| `Projectiles` | Public | projectile source |  |
| `Extras` | Host | code mods' `ISnapshotSource.Publish(world)` | built by a mod from the world as it sees it (its signature is the mods', left as it is), not typed: not split by seat and not sent |
| `Trade` | Seat | the seat's trade window (`ITradeSource.PublishTrade(world, seat)`) | neutral null |
| `Conversation` | Seat | the seat's open conversation (`IDialogueSource.PublishConversation(world, seat)`) | neutral null |
| `CharacterTrade` | Seat | the character trading window: seat 0's only | neutral null |
| `Speech` | Public | speech bubbles and barks |  |
| `DialogueRequest` | Seat | the last request to the host: seat 0's only | neutral null |
| `CameraCut` | Public | announcement camera cut of the dialogue system | the one cut the host shows: not per seat |
| `Towns` | Faction | `PlayerFaction.Towns` |  |
| `Camps` | Faction | `PlayerFaction.Camps` |  |
| `KnownFactions` | Faction | `PlayerFaction.KnownFactions` |  |
| `SquadAi` | Faction | `PlayerFaction.SquadAi` |  |
| `PlayerSquads` | Faction | squads the faction leads (`SquadManagement.LedSquads`) |  |
| `IndependentSquads` | Faction | the faction's squads it does not lead |  |
| `FactionHeads` | Faction | `SquadManagement.FactionHeads` of the faction |  |
| `CappedHeads` | Faction | `SquadManagement.CappedHeads` of the faction |  |
| `ActiveSquad` | Seat | `seat.Squad` | neutral -1 |
| `OpenLoot` | Seat | seat window state | neutral `CharacterId.None` |
| `LootOpener` | Seat | seat window state | neutral `CharacterId.None` |
| `ContainerOpener` | Seat | seat window state | neutral `CharacterId.None` |
| `OpenContainer` | Seat | seat window state | neutral null |
| `ContainerOpenings` | Seat | seat window state | neutral 0 |
| `Held` | Seat | `seat.Held` | neutral null |
| `HeldSerial` | Seat | `seat.HeldSerial` | neutral 0 |
| `InventoriesClosed` | Seat | `seat.InventoriesClosed` | neutral 0 |
| `Buildings` | Public | construction registry |  |
| `CarrierFloors` | Public | carrier spaces |  |
| `BuildingsRevision` | Public | construction registry |  |
| `NestBuildings` | Public | nest buildings |  |
| `NestMeshes` | Public | nest buildings |  |
| `NestBuildingsRevision` | Public | nest buildings |  |
| `Ruins` | Public | fixtures |  |
| `RuinsRevision` | Public | fixtures |  |
| `EmptiedHouses` | Public | fixtures |  |
| `EmptiedHousesRevision` | Public | fixtures |  |
| `Outposts` | Public | every player town (`OutpostView`), with its owner |  |
| `OwnedTowns` | Faction | level towns where the faction owns a house (`OwnedTownsView`) |  |
| `WorkSites` | Public | the sites named by every human character's jobs |  |
| `MapSquads` | Public | platoons and contract squads involving any human faction |  |
| `GroundItems` | Public | ground items |  |
| `Containers` | Public | fixtures |  |
| `TheftContainers` | Public | containers whose owner is no human faction's: a take by a human faction steals from them |  |
| `Beds` | Public | fixtures |  |
| `Dummies` | Public | fixtures |  |
| `Seats` | Public | fixtures |  |
| `Cages` | Public | fixtures and the character table |  |
| `DoorPicks` | Public | fixtures |  |
| `GroundItemsRevision` | Public | ground items |  |
| `UnlockedBuildings` | Faction | `faction.Research.Unlocked` |  |
| `Doors` | Public | fixtures |  |
| `OwnedTownBuildings` | Faction | `FixtureRegistry.OwnedProperties` of the faction |  |
| `InspectedBuilding` | Seat | the seat's inspected building: bed or fixture detail for the viewer's faction | neutral null |
| `InspectedRichness` | Seat | the seat's inspected building | neutral null |
| `InspectedLevelPower` | Seat | the seat's inspected building | neutral null |
| `InspectedTownMachine` | Seat | the seat's inspected building | neutral null |
| `InspectedOwnMachine` | Seat | the inspected town building's machine when the viewer's faction owns it | neutral null |
| `InspectedTurret` | Seat | the seat's inspected building | neutral null |
| `Machines` | Seat | every machine's view; the storage of a machine whose window the seat shows, and the seat's open container as a last machine | neutral: every machine unshown (`ReplicationParts.PublicMachines`); `SeatPart.ShownMachines` and the container are the overlay |
| `MachinesVersion` | Public | the machines' view list, which changes only when a neutral view does |  |
| `ContainerSections` | Seat | `ContainerSections.Published(world, seat)`: the sections of the containers the seat shows | neutral empty |
| `Research` | Faction | `ProductionSystem.ResearchView(world, faction)` | the cost counts use the benches near the camera focus the simulation keeps (seat 0's on a server too) |
| `CraftStations` | Faction | crafting machines of the faction and its allies |  |
| `Crafts` | Faction | bench options unlocked by the faction's research |  |
| `Smiths` | Public | each crafting bench's smith |  |
