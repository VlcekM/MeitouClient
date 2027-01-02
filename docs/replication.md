# Replication

**Engine** (not in the original): how a server and replica clients exchange the world. Code: `src/Meitou.Simulation/Replication/` (no Game reference).

## Snapshot members

A server publishes one world and shows each seat its own view of it. Every member of `CharacterSnapshot` and `WorldSnapshot` is in exactly one
bucket (`SnapshotBucket`, carried by each member as `SnapshotBucketAttribute`), by the widest viewer its value depends on:

- **Public**: the same for every viewer; goes into the zone chunk.
- **Faction**: depends on the viewer's faction only; the faction overlay.
- **Seat**: depends on the viewer's seat (selection, inspected, pointed, open windows, held item, sessions); the seat overlay. The panels of a selected or inspected
  character (skills, HUD, health, bounties, disguise, status, path, ranged line, bed) depend on the character and the viewer's faction only, so they travel as the
  faction overlay's **details** and the seat overlay carries only which characters its seat selects or inspects.
- **Derived**: the replica computes it exactly from the public, faction and seat data it receives (`SnapshotDerive`); not sent.
- **Host**: meaningless on a replica; not sent.

A Faction or Seat member has a **neutral value**: what a viewer with no faction and an empty seat gets (null, empty, false, 0, -1 or `None`,
as the member's default). An overlay lists only the characters (and the views) whose value differs from neutral. Where the neutral value is not
the default, the note says so (`Activity`, `IsTrader`). `CharacterSnapshot.CloneNeutral` is the one place that resets a snapshot's non-public
members to neutral; the fills that follow write every non-public member again.

Counts: `CharacterSnapshot` 133 members (Public 88, Faction 4, Seat 37, Derived 3, Host 1); `WorldSnapshot` 132 (Public 71, Faction 27, Seat 33, Derived 0, Host 1), `Tick` and `Characters` included. Every member is
classified: one without a bucket, or a public character member without its unit in `PublicUnits`, stops the lists of what is sent from being made
(`SnapshotBucketAttribute.Of`), so it can't go missing on clients unnoticed.

**Verified** by a headless server world loaded from a mid-game save with 7 seats (the host's and 6 clan seats; a selection on every seat, a pointed NPC,
and on some seats an inspected NPC, an open loot, a pinned window or shown machines; one unconscious NPC inside a building of the first player's
faction), every property of every character and every world member compared by value every 100 ticks over 200 ticks with the far cadence's tiers off:
a seat's snapshot composed from the parts (`ComposeFor`) equals the one with every character filled for the seat (`FullFor`) and the one made by the
single fill (`ReferenceCharactersFor`); `FullFor` of seat 0 equals `World.Snapshot`; the public members of every character are the same for
every seat; the faction part's building owners agree with `InPlayerBuilding` at 6,400 points round 427 buildings. **Observed** with the tiers on
(300 ticks): `ComposeFor` equals `FullFor` still; the single fill differs from them only in `Task` and `Prison` of the few characters the far
cadence skipped, which are published as the last publish had them (so a seat's snapshot holds that older value for them too).
**Verified** again with the clock, rules, faction, talk, terrain, level, weather and viewer members below (a server world of the same
shape: 7 seats, checks at ticks 100, 200 and 300, tiers off): 0 mismatches over every world member and every character member, and every member
has a bucket.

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
  whose Faction members differ from neutral: a faction shop's human trader, an NPC asleep or unconscious in the faction's building, an NPC
  fighting one of the faction's characters, or a wearer with a viewer-dependent look) and `HostileRow`, the faction's relation row that
  `HostileToPlayer` derives from. Within one publish factions can share a read-only copy of the same source when all faction values match,
  including hostility and the visible look;
- `SeatOf(seat)` a `SeatPart`, per seat: `Views` (the Seat world members), `Characters` (only the characters its selection, inspected, pointed,
  open loot, pinned windows and trade customer single out, each filled for the seat), `ShownMachines` and `KoAttacker`, the member
  `CanStealthKo` derives from;
- `DetailsOf(faction)`: the characters any made seat part of the faction selects or inspects (slot order, one object each): the members of `OverlayUnits.Details` are the
  same in every seat's copy of them;
- `FullFor(seat)` and `ComposeFor(seat)`, two O(characters) snapshots of what the seat sees (the reference and what a replica rebuilds from the
  parts); `ReferenceCharactersFor(seat)`, the single fill for the seat's viewer, for checks.

`ViewerFactsOf`, which `Publish` and `SeatOf` both call, asks the dialogue system the talk facts of the seat's pointed and inspected NPCs fresh,
pre-publishes talkable NPCs near the seat's view (within 2000, clamped to draw reach) and `HighlightReach` of `HighlightCentre` through the per-seat
`TalkCache`, and asks the world the pointed NPC's verb facts (`TalkViews`; a dry run of a dialogue pick), so `SeatOf` is made on the world's thread
between ticks, never beside a tick.
**Observed** in `TalkCache` and `InspectedPanels`. A server can reuse nearby talk facts for four ticks and a seat's building panels
for five. A seat command other than view updates or a repeated publish bypasses those lists. Nearby talkability checks can reuse
answers for 6–11 ticks across dialogue or money changes. Seats without a target reuse the sorted view of those nearby facts.
Pointed and inspected NPCs still get fresh checks.

**Faction parts**. **Observed** in `ReplicationCapture.Take` and `FactionCensus.Batch`. A send prepares its seats together. The census
groups player slots by faction until membership or the roster changes. It reads each faction's squads from the registry index, recounts
living and capped heads and collects slots present in either state for tutorials and allies' map pins. Shopkeepers and sleepers
are grouped once per publish. `FactionViewCache` shares a faction's visible seat selections until their values change.
**Observed** in `OverlayMembers`. Each faction and seat part carries only its bucket's fields. The encoder reads those fields directly,
reusing equal boxed scalars. The public `Views` accessor materializes a full snapshot on demand with the capture's tick and neutral defaults.
**Observed** in `ReplicationParts.PrepareFactions` and `SquadViewCache`. Census scratch stays with the world.
Unchanged squad lists share the preceding arrays after checking membership, formation and control rights.
`FactionViewCache` checks the roster's dissolution revision for known factions and refreshes hostility and standings per affected row.
Each array stays shared until its values change. Relation edits invalidate the source and mirrored human row, treaties both sides,
coalition changes the affected members, and a reset or faction roster change all rows.
**Observed** in `ReplicationParts.PrepareFactions`. The tick thread opens a `FactionViewBatch` and prepares craft stations, market settlements,
research benches and plot outposts. Workers build the faction views, one worker per faction. `FactionPropertyCache` keeps a faction's
property list while its buildings, outposts and shared inputs match. On servers, lease and reclaim timers refresh every 15 ticks or
sooner on an edit. The tick thread then prepares shared inputs for `FinishFaction`, which runs the squad, tutorial and selection
scans, character fills and machine selection on workers. Results are
collected in faction order. Below `World.ParallelFromJobs` the tick thread does the work.

**Observed** in `ProductionSystem.GroupBenches` and `CraftStationViews`. Research benches stay grouped by owner across sends while
machines, building layout and roster match. Focus zones and stock are checked separately. Crafting groups also track names, use tiers,
towns and tenants. Both recheck sites outside the registry, including unresolved sites. Crafting also rechecks town ruins and modded names.
`MachineOwnershipCache` keeps groups while owners and use tiers match. With stable machine order and registry, it reads changed building ids
from the journal and rechecks sites outside it. Missing history requires a full comparison. Unresolved sites are checked even without edits.
`ShopCounterSites` shares distinct counter sites in building order between shop listings and signs until either registry changes.
A faction reuses its choices until the groups or its relevant standings, treaties or coalitions change. Consecutive `MachinePicks`
with the same positions tell the encoder which views changed. A skipped list falls back to comparing the whole selection.
**Observed** in `FactionPartCache`. Shared machine snapshot blocks skip comparison. A zone crossing invalidates the zone index
and marks the machine for publication in the next update.
`MarketListingCache` refreshes settlements every 30 server ticks or on a shop or tracked funds change. A repeated tick also refreshes.
`ShopStockIndex` checks only owners with an eligible counter, in building registry order. Research reuse follows
[`RecordResearchInputs`](simulation.md#threading).

**Seat parts**: the seats' facts, trades and views are made in parallel on the world's workers (`PrepareSeats`), so what they read must be safe on any
thread: the talk facts' dialogue dry run has dice of its own for each thread, a shown storage's view is made under its machine's lock, the map pins
and the shops' squad templates are kept in concurrent tables, and the views of a seat that selects a building are made under one lock
(`World.SeatViewsOf`), since the building's panel fills caches the production system keeps (a rock's yield, a town's power, the one level machine)
and a corrupted table can stop the server. Then the fills of
every character any seat singles out run together on the world's workers (`World.ParallelFor`; the fills of one character, one per seat that singles it
out, on one worker, as the publish's own fills of one character are). A character's fill is split in what the viewers of one faction who look at it alike
(selected, inspected, shown, windowed) have in common (`FillShared`: the panels, the shackle, kit and activity lines, the closed sections) and what is the viewer's own
(`FillOwn`: selection flags, the inventory window's grid, the knock-out, kidnap and talk facts). `World.ForViewers` builds the common part once per faction and view.
Consecutive matching viewers also share the finished character when their lead, knock-out attacker and talk facts match and no inventory grid is shown.
**Observed** in `ReplicationParts.FillSlot`. Workers write directly into the requesting seats' slots. They finish shared copies before
applying private fields and clear the grouping tables before reuse.
**Observed** in `World.NearbyView`. A talk target without a pointer, selection, inspection or window can share a finished copy across factions
in the same publish when faction values, talk facts, lead status and the presence of a distinct knock-out attacker match.
`FullFor` still fills each seat from scratch
(`ForViewer`), so the shared fill is checked against it. **Observed** (a local probe on the fixture save with 20 seats, 300 ticks, comparing against
`ReferenceCharactersFor` and the per-faction functions): the one-pass census, the singled-out faction characters and every singled-out seat character equal
the one-at-a-time results, in 1,365 comparisons, and a deliberately flipped `Selected` flag in the batch is reported.

A server's world keeps the machines' view cache for the neutral views and puts each seat's shown storages on top, from a second cache per machine
(`Machine.ShownView`): the seats that show one storage, and the sends that find it unchanged, get the same view. `World.Snapshot` is still the
first player's view. `IDialogueSource` and `ITradeSource` gained seat-taking members (default: seat 0's only; `DialogueSystem` and `TradeSystem`
answer for any seat); `ISnapshotSource.Publish(world)` keeps its signature (its views are Host).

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
| `TradesWithoutTalk` | Public | `IsTrader` of an NPC and no Trade line in its dialogue (`DialogueSystem.Trades`) | false for a human character |
| `IsDiplomat` | Public | cold NPC class |  |
| `WantsToTalk` | Public | `IDialogueSource.HasInterrupt`: the NPC holds a line for the player (its `s_talk` pointer) | one dictionary lookup per character |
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
| `Bounties` | Seat | `BountyBook.Lines` of a selected or inspected character. Protocol 167 adds `BountyLine.Claim` for NPCs per booking faction (unclaimed, paid to this or another player faction, or paid to an unknown recipient). No recipient ID travels. | neutral empty |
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
| `CarriedByConsent` | Public | cold row (`CharacterCold.CarriedByConsent`): carried after an accepted pick-up offer |  |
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
| `CanTalk` | Seat | `World.CanTalk(npc, lead)` fresh for the pointed and inspected NPCs, and pre-published (cached per seat in `TalkCache`, staggered refresh) for talkable NPCs within hover reach (2000, clamped to draw reach) of the seat's view or `HighlightReach` of `HighlightCentre`; lead: the selected character nearest to it, else the seat's faction's nearest | neutral false for every other NPC (non-talkable nearby NPCs are omitted from `TalkViews` so they add no seat overlay). A dry run of the dialogue pick with line chances above 0 held, asked once in `ViewerFactsOf` (`TalkViews`), before the parallel fills, which only read the answer |
| `CanTalkAsCustomer` | Seat | `World.CanTalk(npc, customer)`; customer: the selected character nearest to it that stands and is no animal (the menu's Talk To) | fresh for pointed/inspected; also filled alongside nearby `CanTalk` when the lead is that customer |
| `RegardsLeadFriendly` | Seat | `World.RegardsFriendly(npc, lead)` (the green pointer) | pointed and inspected NPCs |
| `LockpickSkill` | Public | cold stats of a human character |  |
| `Asleep` | Public | cold row and table |  |
| `Down` | Public | cold row and table |  |
| `Conscious` | Public | cold row and table |  |
| `Standing` | Public | cold row and table |  |
| `Animal` | Public | cold row and table |  |
| `HostileToPlayer` | Derived | the character fights one of the viewer's faction's characters, or its faction is hostile to the viewer's faction (`CharacterFacts.HostileToPlayer`) | `SnapshotDerive.HostileToPlayer` from the faction's `FightsPlayer`, public `Faction` and the faction part's `HostileRow` |
| `CanOpenInventory` | Public | `CarrySystem.Openable`, with no opener |  |
| `ModOpensInventory` | Public | mod inventory access filters |  |
| `Prison` | Public | cold prison state and its cage fixture |  |
| `Turret` | Public | combat system or the squad's turret claim |  |
| `RangedLine` | Seat | combat system, selected or inspected character | neutral null |
| `BedRecoveryRate` | Seat | body system, selected or inspected character in a bed | neutral null |
| `InPlayerBuilding` | Faction | an NPC asleep or unconscious inside a complete building with doors owned by the viewer's faction | neutral false; `FactionPart.Characters` lists the few that differ |
| `FightsPlayer` | Faction | an NPC in combat whose target is a character of the viewer's faction (`World.FoughtFaction`, `CombatSystem.FoughtFaction`; an ally's fight is not the viewer's) | neutral false; `FactionPart.Characters` lists the NPCs fighting the faction (`ReplicationParts.Fighters`) |
| `Watchers` | Public | aggro system, watchers of a sneaking human character | masking as `Stealth` |
| `Ragdoll` | Public | ragdoll system pose |  |

`WorldSnapshot`:

| Member | Bucket | Source | Note |
| --- | --- | --- | --- |
| `Tick` | Public | the world's tick |  |
| `Characters` | Public | the living characters in slot order | the list and its membership are public; each member has its own bucket above |
| `Projectiles` | Public | projectile source |  |
| `Extras` | Host | code mods' `ISnapshotSource.Publish(world)` | built by a mod from the world as it sees it (its signature is the mods', left as it is), not typed: not split by seat; crosses the wire as `ModExtras` |
| `Trade` | Seat | the seat's trade window (`ITradeSource.PublishTrade(world, seat)`) | neutral null |
| `Conversation` | Seat | the seat's open conversation (`IDialogueSource.PublishConversation(world, seat)`) | neutral null |
| `CharacterTrade` | Seat | the seat's open character trading window (`IDialogueSource.PublishCharacterTrade(seat)`) | neutral null |
| `Speech` | Public | speech bubbles and barks |  |
| `DialogueRequest` | Seat | the last request to the host for the seat (`IDialogueSource.PublishRequest(seat)`) | neutral null |
| `CameraCut` | Faction | announcement camera cut of the dialogue system (`IDialogueSource.PublishCut(faction)`) | neutral null; carries a monotonic `Id` so replica keyframes do not re-trigger the jump (protocol 121) |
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
| `Buildings` | Public | construction registry, streamed by zone | looked at again when `BuildingRegistry.Version` moves; a site showing the same keeps its snapshot, and the list is the same while every site kept its own (`SiteSnapshots`) |
| `CarrierFloors` | Public | carrier spaces |  |
| `BuildingsRevision` | Public | construction registry | World-wide. Host caches use the replica's visible revision. |
| `NestBuildings` | Public | nest buildings |  |
| `NestMeshes` | Public | nest buildings |  |
| `NestBuildingsRevision` | Public | nest buildings | World-wide. Clients track the visible building and debris lists independently as zones change. |
| `Ruins` | Public | fixtures |  |
| `RuinsRevision` | Public | fixtures |  |
| `EmptiedHouses` | Public | fixtures |  |
| `EmptiedHousesRevision` | Public | fixtures |  |
| `Outposts` | Public | every player town (`OutpostView`), with its owner |  |
| `OwnedTowns` | Faction | level towns where the faction owns a house (`OwnedTownsView`) |  |
| `WorkSites` | Public | the sites named by every human character's jobs |  |
| `MapSquads` | Public | platoons and contract squads involving any human faction |  |
| `MapPlacePopulations` | Public | town, camp and outpost population, resident factions and occupiers for map tooltips |  |
| `GroundItems` | Public | ground items |  |
| `Containers` | Public | fixtures |  |
| `TheftContainers` | Public | containers whose owner is no human faction's: a take by a human faction steals from them | the containers that may steal are picked again when the fixture lists, a container's owner, the roster or the faction table move; their buildings' residents are asked every publish; the same set while each building answers as before (`TheftContainerView`) |
| `Beds` | Public | fixtures |  |
| `Dummies` | Public | fixtures |  |
| `Seats` | Public | fixtures |  |
| `Cages` | Public | fixtures and the character table |  |
| `DoorPicks` | Public | fixtures |  |
| `GroundItemsRevision` | Public | ground items |  |
| `UnlockedBuildings` | Faction | `faction.Research.Unlocked` |  |
| `Doors` | Public | fixtures |  |
| `OwnedTownBuildings` | Faction | `FixtureRegistry.OwnedProperties` of the faction |  |
| `FactionProperties` | Faction | `FactionProperties.ForFaction` | Includes daily finances and current return terms for owned houses. |
| `PropertyLedger` | Faction | `PropertyLedger.For` | Recent settlements for the viewing faction only. |
| `ShopSigns` | Public | `ShopSigns`: each shop building's sign spot and the sign its owner chose (`ShopSignPlacement`: key, sign record or "", a position and rotation per sign family) | the same list until the buildings, roster or ruins change |
| `PlayerShops` | Public | `PlayerShopListings`: every building with a shop counter its human owner built inside (`PlayerShopListing`: key, shown name, owner, position, town) | the same list until the buildings, town building names or roster change; empty with `--no-player-shops` |
| `PlayedTownBuildings` | Public | `FixtureRegistry.PlayedProperties`: the town houses any human faction owns (a ghost refuses another's) | the same set while unchanged |
| `InspectedBuilding` | Seat | the seat's inspected building: bed or fixture detail for the viewer's faction | neutral null |
| `InspectedRichness` | Seat | the seat's inspected building | neutral null |
| `InspectedProperty` | Seat | `PropertyTransfers.ListingOf`: the property the seat's inspected building belongs to as its faction may give it, with the preview (docs/simulation.md "Property transfer") | neutral null; null while the world has one human faction |
| `InspectedReclaim` | Seat | `HouseReclaims.ViewOf`: eminent domain over the seat's inspected house, for its holder and the town's faction (anyone, for a town no human faction owns) (docs/simulation.md "Eminent domain") | neutral null |
| `InspectedLease` | Seat | `HouseLeases.ViewOf`: the lease of the seat's inspected house, for its landlord and its tenant (docs/simulation.md "Renting") | neutral null |
| `InspectedInnRental` | Seat | `InnRentals.ViewOf`: inn rental state of the seat's inspected player-built bed or storage chest (docs/simulation.md "Inn rentals") | neutral null |
| `InspectedSale` | Seat | `PropertyTransfers.SaleListingOf`: the house of an outpost the inspected building is or stands in, as the viewer's faction may sell it while it owns the whole outpost (docs/simulation.md "Eminent domain") | neutral null |
| `InspectedGateOpens` | Seat | whether the inspected building is a gate of an outpost the viewer's faction holds a house in (`TownLookup.HeldGateTown`) | neutral false |
| `InspectedLevelPower` | Seat | the seat's inspected building | neutral null |
| `InspectedTownMachine` | Seat | the seat's inspected building | neutral null |
| `InspectedOwnMachine` | Seat | the inspected town building's machine when the viewer's faction owns it | neutral null |
| `InspectedTurret` | Seat | the seat's inspected building | neutral null |
| `Machines` | Seat | every machine's view; the storage of a machine whose window the seat shows, and the seat's open container as a last machine | neutral: every machine unshown (`ReplicationParts.PublicMachines`); `SeatPart.ShownMachines` and the container are the overlay |
| `MachinesVersion` | Public | the machines' view list, which changes only when a neutral view does |  |
| `ContainerSections` | Seat | `ContainerSections.Published(world, seat)`: the sections of the containers the seat shows | neutral empty |
| `Research` | Faction | `ProductionSystem.ResearchView(world, faction)` | on a server, the cost counts use the benches near every present seat of `faction` that sent a focus (`FactionFocusZones`) |
| `CraftStations` | Faction | crafting machines the faction may order crafts at: its own, an NPC ally's and another clan's whose [access](simulation.md#public-use) is open to it |  |
| `Crafts` | Faction | options of the stations in `CraftStations`, unlocked by the faction's research |  |
| `Smiths` | Public | each crafting bench's smith |  |
| `Epoch` | Public | `World.Epoch`: a counter of the worlds the process made | another value after a new game or a load |
| `Clock` | Public | `ClockView`: the world's `GameHours` and tick length with the host's `ClockMode` (speed, last speed, requested pause, loading hold, what holds a server's clock, speed buttons, sunrise, sunset, days a year, and `TickMs`: the host's smoothed world tick time, rounded to 0.5 ms, which F11 shows first); `ToGameClock()` and `ToSimulationClock()` make a replica session's clocks | `World.ClockMode` is an input like `GameHours` (not hashed or saved) that `WorldSession` sets with each tick and each paused step (the paused step publishes again when it changes). Made each publish; a world with no host clock shows 1x running |
| `Rules` | Public | `WorldRules`: the seed, the `WorldSwitch` flags (the Fixes and gameplay pages), `Luckyren`, `StorageLevelsApply`, `GroundItems.Limit` and a copy of the population's `BodyOptions` (size limits, damage multiplier, experience rates) | the same object while unchanged |
| `RulesRevision` | Public | counts the changes of `Rules` |  |
| `HumanFactions` | Public | every human faction (`PlayerRoster.Factions`): index, string id, the name its players gave it, whether it is a clan | compared with the last list without building one; the same list while unchanged |
| `Players` | Public | the session's seats: seat number, faction index, the player's name, whether nobody holds it (`SeatListing`; no identity: "Moderation"); the overview's Clan tab lists them | compared with the last list without building one; the same list while unchanged |
| `Treaties` | Public | `FactionRelations.Treaties` |  |
| `FactionDirectory` | Public | every faction of the world's faction list by its place: record id, name, whether it is a pseudo faction (`FactionEntry`); what a replica, which has no `PopData`, names factions by | cached by the relations instance and `FactionRelations.Total`; the same list while unchanged |
| `Sites` | Public | the placed towns by site index: id, name, position, secret, and the TOWN that took the town's place with its faction (`SiteView`); with `Towns` (the viewer's knowledge by the same index) what a replica's `towns` and map name towns by, and the town block its build ghosts are tested against. A client's own placed towns take that version (`BuildingSync.ShownTowns`), so the map shows a town that changed hands | made with `LevelViews`, again with the level data or when a town changes version |
| `FactionsRevision` | Public | counts the changes of `HumanFactions` and `Treaties` |  |
| `WeatherRegions` | Public | `IWeatherSource.Regions` (the host's `WeatherWorld.Snapshot()`), asked once a game minute | the same list while unchanged; empty without a weather source |
| `WeatherRegionsRevision` | Public | counts the changes of `WeatherRegions` |  |
| `HazardZones` | Public | `IWeatherSource.Zones`: the live effect zones that act on characters | a copy, made when the host's list differs |
| `HazardZonesRevision` | Public | counts the changes of `HazardZones` |  |
| `TerrainPatches` | Public | `WorldTerrain.Patches.All`: what a replica publishes to `TerrainEditLayer.Shared` | the same list until a patch is set, removed or a save loaded |
| `TerrainPatchesRevision` | Public | `WorldTerrain.Revision` |  |
| `MapPatches` | Public | `WorldMaps.Patches`: paint, biome, then area patches in one list (each patch has its `Kind`) | made again when the maps change |
| `MapPatchesRevision` | Public | `WorldMaps.Revision` |  |
| `LevelBuildings` | Public | every town building of the level data (`LevelBuildingState`): key, town, live owner (`FixtureRegistry.OwnerNow`: property/fixture owner, else saved or housing owner), saved destroyed flag (`FixtureRegistry.SavedDestroyed`), the custom name or name and squad template a town override or the save gave it | made again when `PopulationData.BuildingsRevision`, the loaded save's states, the towns' factions, `FixtureRegistry.CustomNamesRevision` or `FixtureRegistry.OwnersRevision` change |
| `LevelBuildingsRevision` | Public | counts the changes of `LevelBuildings` |  |
| `NavShapes` | Public | `World.NavShapes`: the mods' navmesh shapes (`ModNavigationHost`, set by the host with the mod registry) | empty without mods that place shapes |
| `NavShapesRevision` | Public | `INavShapeSource.Revision` |  |
| `ModExtras` | Public | `Extras` as bytes through the codecs the mods registered (`ModSnapshotExtras.Encode`, docs/modding.md "Networked snapshot extras") | made by a server's world only (`WorldSettings.Server`); empty in a single player's |
| `Viewer` | Seat | `SeatView`: seat id, faction index, id and shown name, `Exists`, money, creation state and races, `InstantMove` and the other debug switches, `Mode` (`PlayerMode`), `PropertyOffers` (the property offers the seat's faction made or was made, `PropertyOffer`, docs/simulation.md "Property transfer"), `Invites` (the clan invitations the seat gave or holds, `ClanInvite`), `PeaceOffers` and `CarryOffers` (pick-up offers involving the faction, `CarryOffer`) | neutral `SeatView.None` (faction -1, no game). The faction's money and switches travel with the seat's overlay; the same object while unchanged |
| `ArrivalResult` | Seat | `DialogueSystem.ArrivalResult`: the serial of the arrival banter's last try and whether the host forgets the group | the system keeps one result for the world; neutral null (`ArrivalForget(serial)` answers as `World.ArrivalForget`) |
| `Prospected` | Seat | `World.ProspectedOf` of the viewer's seat: the last [prospecting](simulation.md#prospecting) that seat ordered. **Observed** in protocol 174, `ProspectReport.MapScience` carries unrounded science and `Map` is null on a server | neutral null |
| `PointedVerbs` | Seat | `World.VerbFactsOf(selection's last member by slot, pointed NPC)`, asked once in `ViewerFactsOf` | neutral null; `VerbFactsOf(target)` answers for the pointed character only |
| `Standings` | Faction | the faction's `FactionRelations` row to every faction of the table: value, ally, hostile | neutral empty; checked when the row's `StandingVersion` changes |
| `StandingsRevision` | Faction | counts the changes of the faction's row |  |
| `FactionFormation` | Faction | `SquadAiKeys.FormationOf` of the faction | neutral 0 (RANDOM, which is also the fallback) |
| `HaulReach` | Faction | `PlayerFaction.HaulReach`: the faction's Haul to storage | neutral Private |
| `TutorialFacts` | Faction | the faction's own characters (`PublishTutorialFacts`, `PlayerFaction.Includes`) | neutral all false |
| `SeatSelections` | Faction | `SeatSelection` (seat, the player's name, a copy of `Selection`) of each present seat of the faction that selects characters, a server's seat 0 (no client's) left out | neutral empty, and empty in a game of one seat |

Types the tables reach that gained a member with them: `SquadView.Leader` (the squad's leader, in `PlayerSquads` and `IndependentSquads`) and
`BountyLine.FactionIndex` (the faction's place in the faction list, -1 when not known; the faction name string stays), `ProspectReport.Faction`, `ProspectReport.Seat`.

## Wire format

`WireWriter` writes into a buffer rented from `ArrayPool` (grown by renting again; no allocation per call, **Observed**: 0 bytes allocated by 100,000
writes of a `CharacterSnapshot`); `WireReader` reads a byte array and is reset for each packet. Both are plain sealed classes (compiled delegates cannot take
ref structs). One stream mixes whole bytes and bits: bits fill a byte from its low end, and a whole-byte write (or asking the writer's `Length`) pads the byte
the bits are in; the reader drops the padding the same way.

| Value | Written as |
|---|---|
| bool | 1 bit |
| byte, sbyte | 1 byte |
| short, int, long (and ushort, uint, ulong, char) | LEB128 varint, 7 bits a byte, 1 to 10 bytes; signed ones zigzag (0, -1, 1, -2 as 0, 1, 2, 3), so small numbers of either sign are 1 byte |
| fixed ints | 2, 4 or 8 bytes little-endian (`WriteFixed32` and the like; used for lengths patched afterwards: `ReserveFixed32`, `PatchFixed32`) |
| float, double, half | 4, 8, 2 bytes, the bits as they are (NaN kept) |
| Vector2/3/4, Quaternion, Matrix4x4 | their floats (8, 12, 16, 16, 64 bytes) |
| enum | its number as a varint of its underlying type |
| `CharacterId` | slot + 1 as a varint (none is 0), then the generation zigzag: none 2 bytes, slot 1500 gen 2 is 3 (**Observed**) |
| string | `WriteString`: UTF-8 byte count + 1 as a varint (0: null), the bytes. `WriteInterned`: see below |
| collection | the count as a varint, then the elements; a dictionary's element is its key then its value |
| absent value | a presence bit (`Nullable<T>`, a class that may be null); a string says null in its own code |

**Quantised values** (`WireQuantisation`, a value is clamped to its range, NaN is the minimum, and rounded to one of 2^bits - 1 steps, so an in-range value is at
most half a step off). The measured errors are over 2 million random values (**Observed**):

| Value | Bits | Step | Max error |
|---|---|---|---|
| `WriteQuantised(v, min, max, bits)` | 1 to 32 | (max - min) / (2^bits - 1) | half a step (a float over -3..7 in 12 bits: 0.00122) |
| world position X and Z (`WritePosition`; the world is 294912 wide, `WorldLayout`) | 24 each | 0.0176 | 0.0088, plus the rounding of the float it is read into (half its spacing: 0.0078 at the world's far edge; measured 0.0156 in all) |
| world position Y (-1024 to 11264) | 20 | 0.0117 | 0.0059 |
| a position | 68 bits = 8.5 bytes (12 as floats) | | |
| yaw (`WriteYaw`, radians, any turn; read back in [-Ï€, Ï€)) | 12 by default | 0.088Â° | 0.044Â° (8 bits: 0.70Â°, 10: 0.176Â°) |
| rotation (`WriteRotation`, smallest-three: 2 bits for the dropped largest component, 3 components over Â±1/âˆš2) | 10 each by default, 8 to 16 | | 32 bits; at most 0.25Â° of angle (measured 0.244Â°) |

Quantisation is opt-in per member (`[WireQuantised(min, max, bits)]`, `[WirePosition]`, `[WireYaw(bits)]`, `[WireRotation(bits)]`, also on a collection of them for each
element); a member without one is written whole. No view type has one yet (each is a tier of its own measurement).

**Strings.** `WriteInterned` keeps a table of the strings written since the last `Reset` or `ClearStrings`: a new string costs what `WriteString` does (code =
(bytes + 1) Ã- 2, even) and enters the table when it has at least 2 UTF-8 bytes (at most 65,536 entries); a repeat is a back-reference (code = index Ã- 2 + 1), 1
byte up to index 63 (**Observed**: a 9-character id costs 10 bytes the first time and 1 after). The table belongs to one buffer: a chunk that is read on its own
starts with an empty table on both sides (`ClearStrings`). `WireStringPool` makes strings read twice one object across packets (bounded: 65,536 strings of at most
256 bytes; one pool for each reader). The generic codec writes every string interned.

**Hostile input.** Every read checks what is left; a count is checked against the bits left (`ReadCount(minBitsPerElement)`, so a lying count never allocates more than the
bytes are worth, and a collection whose elements write nothing cannot be built); a varint over 10 bytes, a string longer than the rest, a back-reference to an entry
the table does not have and nesting deeper than 64 records throw `WireException`. A `WireReader` with `Strict` set (what `CommandWire.TryDecode` does) also refuses a null
where the type says there is none (a string, or a member a presence bit says is absent) and an enum value the enum does not have (a flags enum: bits it does not have), except a `TaskType` from `SimulationExtensions.FirstModCode` up: a code mod's
job or goal type, such as a building's offered job a joined player picks (modding.md "Mod jobs"), which the applying system tests.
**Observed**: no prefix of any command's bytes decodes (5,149 prefixes of the 191 samples), and 300,000 random and mutated inputs gave 0 escaped exceptions and
about 800 bytes of allocation each.

### Generic record codec

`WireCodecs.For<T>()` gives the `WireCodec<T>` (`Write`, `Read`) of any type, built once by reflection into expression trees compiled to delegates and kept (thread-safe,
built under a lock, published only when the whole build worked). A type it cannot handle throws `WireException` when the codec is built, naming the member
(`Outer.Items[].F: a delegate (Func`1) cannot be written.`), never when a value is sent.

Members of a record, class or struct (`RecordShape`):
- The constructor with the most parameters that are all members (same name ignoring case, same type; the record copy constructor does not count) is called, the other
  members that have a setter of any kind (`init`, `internal set`, `private set`) or are non-readonly public fields are set after, and a get-only array or collection
  (`List<T>`, `Dictionary`, `OrderedDictionary`, `HashSet`, or `ICollection`/`IList`/`ISet`/`IDictionary`) is filled in place. Public properties with a public getter and
  public fields only; wire order is the constructor's parameters, then the settable members (base class first, then by name), then the filled ones: reflection order is not a contract.
- Computed properties (no setter, no backing field) are skipped. The build **fails** for state the codec cannot reach: a get-only automatic property no constructor
  parameter sets, a non-public field no member stands for (a member whose name is the field's without the underscore stands for it), `object`, an interface or abstract
  type without registered derived types, a delegate, a ref struct. `[WireIgnore]` on a member or field says the receiver derives it; so does
  `[NonSerialized]` on a field, for a cache in `Meitou.Data`, which cannot see `[WireIgnore]`.
- Layout of a record: first its flags, one bit for each `bool` member and for each member that may be absent (a nullable value, or a reference other than a string:
  its presence), in member order; then the other members in order, an absent one nothing. A struct is a record without the null check.
- Supported types: the primitives above, enums, `string`, vectors, `CharacterId` and every id struct (as records), `Nullable<T>`, arrays, `IReadOnlyList`, `IReadOnlyCollection`,
  `IEnumerable`, `IList`, `ICollection` (read as arrays), `List<T>`, `IReadOnlySet`, `ISet`, `HashSet<T>`, `IReadOnlyDictionary`, `IDictionary`, `Dictionary` (read as such), BCL collection
  classes with a parameterless constructor (read by adding), value tuples (a record of their items), nested records, positional records, and a registered abstract
  type (`RegisterPolymorphic(base, [(key, derived)])`: the derived type's key as a varint, then its record). Elements of a collection that may be null (by the C# nullability
  annotations) get a presence bit; a null in a member the type says is never null is written as it is (a strict reader refuses it).
- Hand-written codecs (`WireCodecs.Register<T>`): `FcsRecord` (lazy tables and caches), `GameRecord` (written as its string id; the reader finds it through
  `WireReader.Records`, an `IWireRecords` over the replica's own game data, and throws for an id it does not have), `BonePose`, `ModifierTarget`, `InventoryItemToken` (a token made without `Tags` is told from
  one made with them, which `MarksOf` checks differently) and `TerrainPatch` and `MapPatch` (validated immutable grids, read through their constructor).
- A codec depends on its type, the quantisation and the nullability annotations inside its use (`CodecKey`), never on which use was built first.
- `WireSchema` describes every named codec as a line (its members in wire order) and hashes them; `CommandWire.SchemaHash` is that of every command, for the handshake.

**Snapshot view types.** The types `WorldSnapshot` reaches (163 classes, records and structs with their Data types) all have a generic codec, and each round-trips with every
member set to a distinct value and again with collections empty, nullables absent and strings empty, compared member by member by reflection independent of the codec's
member list (**Observed**; includes `WorldSnapshot` and `CharacterSnapshot`). What it took: `[WireIgnore]` on `WorldSnapshot.Extras` (the mods' objects are not
replicated), on `CharacterSnapshot.Layers` (the buffer `Animations` points into) and on `CarrierFloor.Radius` (a cache); `ModifierTarget` got two internal accessors for its
codec. No view holds a `GameRecord` made by `GameRecord.Synthetic` (only the Game's mod-mesh drawing makes them): one that is not in the reader's game data cannot be read. The one difference
from the source is `BuildingPlacement`'s lazy key, which is made again on the reader's side. `TerrainPatch` and `MapPatch` round-trip with their owned marks (**Observed**: `WireReader.BitsLeft` counts the bits of the byte being read too).
**Observed** generic cost of `CharacterSnapshot` with its default members and two animations: 161 bytes, about 4 Âµs to write and 5 Âµs to read; with every member filled
(appearance, health, inventory) 4,120 bytes; 300 character ids 859 bytes. The hand-written hot-path codec of `CharacterSnapshot` replaces it where that matters.

## Commands

`CommandWire` is the one entry point: `Encode(writer, command)` writes the key (a varint) and the command's record (its `Tick` included, its `Seat` never: `SimCommand.Seat`
is `[WireIgnore]`); `TryDecode(reader, seat, out command, out error)` reads one back with `Seat` set to the seat of the connection it came over, made strict, and returns false with
the reason for anything that is not a command (no exception escapes). A key of 0 is a mod's command: a length and the bytes `ModCommands.Encode` makes, read by `ModCommands.TryDecode`
with the same seat rule. Every built-in codec, and the codecs the hand-written ones use, is built when `CommandWire` first loads (a type that cannot be built fails there, naming the member), so none is built on an I/O thread. A command goes through `CommandWire`, not `WireCodecs.For<SimCommand>()` (the base is not registered).

**Keys** (`CommandTable`, written out so a key never moves): built-in command keys are append-only (through key 271, including coalition, N-to-N war, tactical ping, and 4-tier site access commands on keys 252-267 and the coalition invite withdrawal on 271). The hot commands are 1 to 8 (`MoveOrder`, `AttackOrder`,
`SelectCommand`, `StopCommand`, `FocusCommand`, `FollowOrder`, `InspectCommand`, `DialogueChoice`); the other commands a seat sends are 9 to 127 (1 byte), the rest 128 on (2 bytes).

**Who may send what** (`CommandAccess`; a remote seat is only taken for `Seat`; every type is encodable whatever its access):

| Access | Types | Why not from a remote seat |
|---|---|---|
| `Seat` (127) | orders, selection, inspection, squads, inventory, trade, dialogue, building, production, the character editor (including `FinishCreation`, guarded to the creating seat) | sent from a player's interface |
| `Host` (5) | `SeatJoinCommand`, `PlayerModeCommand`, `MutualWarCommand` (209), `TreatyCommand`, `FoundClanCommand` | the host's session commands: `SessionCommands` refuses another seat's; `FoundClanCommand` names its clan id (no id or count limits), a seat founds its own with `ClanFoundCommand` |
| `Debug` (39) | every `Debug*` command (also the ones that are `HeldCommand` or plain `SimCommand`) | cheats; their handlers check no seat. Taken from an admin's connection ("Host and join"), unguarded; a server's RCON applies them itself ([dedicated server](dedicated-server.md#rcon)) |
| `Server` (13) | `DialogueEvent`, `OpenTradeNow`, `ChangeAi`, `StartContract`, `EndContract`, `VisitTown`, `SetSquadPackages`, `RepathCommand`, the five `Script*` | deferred by the simulation's own systems; no interface sends them; their handlers check no seat |
| `Mod` (14) | `SetSquad*` (autonomy, conduct, home, work, uncounted, options, purse, dormant, shop), `SquadFormationSlots`, the four map and terrain patch commands | the code-mod API, sent from the world's own process |
| `Tool` (1) | `SandboxMovement` | the sandbox's fixed speed |
| `World` (1) | `CameraViewCommand` | writes the world's one camera view; a server derives it from its seats (`FocusCommand` is the seat's view) |

`GateRegionsCommand` carries the host's live navmesh object, and the Lua assembly's `LuaUiCommand`s (`LuaKeyDown`, `LuaHudClick`; outside this assembly, so declared by their base type's
name) hand keys and clicks to scripts that run in the world's own process: neither is encodable (`CommandTable.LocalOnly`, with why). `CommandWire.Undeclared(assemblies)` lists the
concrete command types that are in none of the table, a mod's registered types and `LocalOnly`; a server logs it at startup. **Observed**: empty for the simulation, the Lua and the
Game assemblies.

**The gate** (`CommandGate.Admit(world, command, out admitted)`, between ticks or in the inputs phase, after `TryDecode`):
1. The seat must be 1 or more and at the world (seat 0 is the host's and orders anybody: a connection never holds it) - else `NoSeat`.
2. The type must be a `Seat` command, a mod's whose own check (`ModCommands.Allows`) passes, or a `Debug` command over an admin's connection (`HubClient.IsAdmin`; it skips step 3) -
   else `NotAllowed`.
3. The guards (`CommandGuards`), which scope what the handlers act on by whatever is named - else `Refused`. A character the seat does not own (`PlayerSeat.MayOrder`) is dropped from a
   list, and refuses the command when the list names some and none is the seat's or the command names one. This is for the commands whose handlers do not scope by the seat (found by reading each
   handler): `AttackOrder` (also reset: `Source`, `Row`, `Job`, `Cause`, `Resumes`, the engine's own fields), `StopCommand`, `StandUpCommand`, `InPlayEditorOpened`, `ShowInventoryCommand`,
   `ProspectOrder`, `DismissCommand`, `TakeOffShacklesOrder`, `ReadMapItem`, `ArrangeInventory`, `RotateItem`, `QuickMoveItem` (and its `Into`), `PutInMachine`, `TakeFromMachine`, `LiftItem`, `MoveJob`,
   `RemoveJob`, `EditCharacter` (also `AnyCharacter` cleared). With Item rotation off the server refuses both `RotateItem` and `RotateHeld`.
   A site the seat's faction does not own (`world.Buildings`) refuses `CancelSite`, `PauseSite` and
   `SetMachinePower`; `QueueCraft`, `CancelCraft`, `MoveCraft` and `RepeatCrafts` pass on every bench the faction's crafting stations list
   (`ProductionSystem.MayCraftAt`), `ArrangeMachine` also on a site marked for [public use](simulation.md#public-use), and `ArrangeMachine` on the seat's open container. Positions and rotations must be finite and within 1,000,000 (`MoveOrder` and its points, `FocusCommand`, `NewSquadCommand`,
   `MoveBuilding`, each plan of `PlaceBuildings`); `PlaceBuildings` has at most 64 plans, `ShowContainers` 16 sites, `MoveCraft.Expected` is not null.
4. **Tick clamp**: the command's tick is clamped to the world's current tick and `MaxTicksAhead` = 10 ticks (a third of a second at 30 ticks a second) after it. A tick at or before the world's is
   due at the next tick (`CommandQueue.TakeDue` takes every command at or before it), and in the paused interface step at once (it takes those at or before the world's tick: clamping up
   to the next tick would hold a paused world's commands back), so the world's tick is the earliest that changes nothing about when it applies and records it truthfully.

**Clan commands** (`ClanFoundCommand` 119, `ClanInviteCommand` 120, `ClanAcceptCommand` 121, `ClanDeclineCommand` 122, `ClanLeaveCommand` 123, all `Seat`; applied by
`ClanMembership` in the population's inputs, docs/simulation.md "Players"): the guards drop characters the seat does not own from `Characters` and refuse a list that names some and none is
the seat's, a list over 64, and a name or player id over 64 characters. The mode and the seat are not guards, since a refusal there has to tell the player why: in `SharedCoop` every one of them is
taken and answered with a message posted to the seat's faction ("Clans are only available while every player has a faction of their own."), the host's seat (0) cannot found, accept or leave
("The host's seat keeps its faction.": it may invite), and Accept without an invitation, a name another faction has, no character to found with and Leave alone in a faction are answered likewise.
A seat that moves is put on a faction the hub's `Refresh` notices (the client's overlays start over: `NeedsResync`).

**Gear visibility** (protocol 71). With [viewer-dependent visibility](launch-options.md), the public look shows all gear.
The faction overlay supplies the cosmetic look when allowed, evaluated each publish against the wearer's position and hostility to the viewer.

**Sparring** (Clans, seat command 275, protocol 171). Offer to spar sends a challenge immediately. Acceptance must match the fighters and expiry.
Both HUDs show the fighters’ melee levels and physical attributes at challenge time. Hover the banner to outline the pair or Stats to compare levels.
Either side can cancel an active match (expiry 0). Moving or stopping only interrupts the focused melee attacks. Idle fighters re-engage until
knockout, invalidation or cancellation. The pair bypasses mutual war without changing treaties or alerting allies.
A sparring hit that would destroy a part or kill by immediate blood loss becomes capped stun. Ordinary wounds can still bleed and deteriorate.
Combat XP uses `--sparring-xp` (default 0.5).

**Property commands** (`PropertyOfferCommand` 124, `PropertyAcceptCommand` 125, `PropertyDeclineCommand` 126, `PropertyCancelCommand` 127, `PropertyClaimCommand` 214 (protocol 26), all `Seat`; applied by `PropertyTransfers`
in the population's inputs, docs/simulation.md "Property transfer" and "Dissolved clans"). The guard refuses a building key over 256 characters.
The faction owner or a leader can offer property and any member can withdraw the offer. Only the recipient faction accepts or declines.
Acceptance rechecks the property and the giver's authority. A claim needs a dissolved clan's property and a character of the claiming faction near it.

**Eminent domain commands** (`HouseReclaimCommand` 229, `HouseReclaimCancelCommand` 230, both `Seat`, protocol 35; applied by `HouseReclaims` in the
population's inputs, docs/simulation.md "Eminent domain"): the guard refuses a building key over 256 characters and a negative compensation;
`CommandGate` clears `Admin` on a non-admin's. The handler checks the giving seat leads the town's faction, or is an admin's for a town no human
faction owns, and answers a refusal with a message.

**Renting commands** (`ListHouseForRentCommand` 231, `RentListedHouseCommand` 232, `EndLeaseCommand` 233, all `Seat`, protocol 36; applied by
`HouseMarket` and `HouseLeases` in the population's inputs, docs/simulation.md "Renting"): the guard refuses a building key over 256 characters and a
rent above the market's highest price (a rent of 0 or less unlists); the handlers act for the giving seat's faction and answer a refusal with a message.

**Public use command** (`SetSitePublicUse` 235, `Seat`; applied by `ConstructionSystem`, docs/simulation.md "Public use"): the handler acts only on a
site of the giving seat's faction with a machine; the flag reaches every seat as `BuildingSnapshot.PublicUse`.

**Haul to storage commands** (`HaulReachCommand` 245, `Seat`, protocol 53; applied by `PlayerSystem`; and `SetJobHaulReach` 251, `Seat`, protocol 63,
guarded to the seat's own character; applied by `ProductionSystem`, docs/simulation.md "Public use"): any seat sets its faction's default
`HaulReach` or a production/hauling job's per-job `PermaJob.HaulReach`; undefined values are dropped, and a client's echo shows both before the
server does.

**Shop sign command** (`SetShopSign` 240, `Seat`, protocol 40; applied by `PopulationSystem`, docs/simulation.md "Shop
signs"): the guard refuses a counter the seat's faction does not own and a sign id over 256 characters; the handler takes only a complete shop counter
of the faction and a BUILDING with `is sign` whose family the building has a spot for.

**War and peace commands** (`DeclareWarCommand` 204, `OfferPeaceCommand` 205, `WithdrawPeaceCommand` 206, `DeclinePeaceCommand` 207, all `Seat`, each naming the other
faction's place; applied by `Diplomacy` in the population's inputs, docs/simulation.md "War and peace"): unguarded, the handler acts for the giving seat's faction only.
`ReleaseCarriedCommand` 210 (`Seat`, a character id; `ClanShield`, docs/simulation.md "Mutual war") acts only on a character of the giving seat's faction.

**Leadership commands** (`FactionRoleCommand` 212, `SquadControlCommand` 213, both `Seat`, each naming a seat of the faction, or
`SquadControlCommand.OfflineMembers` (-1) with `Allowed = false` to clear unseated offline controllers; applied by `Leadership` in the
population's inputs, docs/simulation.md "Ownership and leadership"; protocol 20, offline controllers protocol 90): unguarded; `FactionRoleCommand`
and `TransferOwnershipCommand` are accepted only from the faction's owner (or seat 0), while `SquadControlCommand` is accepted from the owner or
any leader (only the owner may toggle the owner's own step-back). The snapshot shows each seat's role (`SeatListing.Role`), each squad's seated list as seat numbers (`SquadView.Controllers`,
null: open to every player), and the count of unseated offline members on that list (`SquadView.OfflineControllers`),
and whether the owner stepped back from the squad (`SquadView.OwnerSteppedBack`, protocol 157).

Remaining trust, as the handlers stand (the gate does not cover it): `EditCharacter.Paid` is taken as sent (a surgeon's dialogue takes the money before the editor opens, and the server has no record of it);
`Kind = Recruit` remakes a character of the seat's with no cost; a site that `ProductionSystem.Site` finds somewhere other than `world.Buildings` (a seat, a natural resource, a town's dummy or work site) is
refused by the site-keyed production commands;
`PlaceBuildings.Parent` and `MoveBuilding.Parent` are checked only against another human faction's buildings (`ConstructionSystem.ForeignParent`); `InspectCommand` and `ShowContainers` can name anything (they show, they do not change).

**Observed** on the fixture save with a second seat on the player's faction: an attack naming one own and one foreign character is admitted with only the own one and its engine fields reset, one by a foreign
character, a quick move into a foreign character and a craft at no owned site are refused, and Stop, Select, Buy, an edit of an own character, a craft, an arrange and a pause at an own site, an arrange of the seat's open
container, and an encoded `MoveOrder` run through `TryDecode` and `Admit` into a world that ran 3 ticks on it are admitted.

**Sizes** (**Observed**, a tick near 123,000, character ids with slots 120 to 141, a world position): `MoveOrder` with 8 characters 39 bytes (queued or not: 1 flag byte); `AttackOrder` 8 attackers 33,
1 attacker 14; `SelectCommand` 8 characters 27, 1 character 8; `StopCommand` 8 characters 27; `FocusCommand` 16. The tick is 3 bytes at that height. Of the 382 round trips (every built-in command
in two fillings) none lost a member.

## Client session seam

The game side reaches the simulation through `ISessionView` (`src/Meitou.Game/Host/ISessionView.cs`) and `ISeatInterest`
(`ISeatInterest.cs`). `WorldSession` implements both over its own `World`, with the timing it always had; a replica session (packets, no `World`)
implements the same two. **Verified**: the build (also `-p:MeitouMetal=true`), the quick test suite, empty probe diffs (default and clan), and a
headless run (`--no-gpu`) of a mid-game save driving select, a move order, a pointer right click, the inventory button and the speed buttons.

| member | meaning | `WorldSession` |
|---|---|---|
| `CurrentSnapshot`, `PreviousSnapshot`, `ShownTick`, `SimulationAlpha` | the shown pair, its tick, the frame's place between them | the held pair while ticks run ahead, else the world's |
| `Epoch` | identifies the simulation shown: another value after a new game or a load, never repeated in the process, never 0 | `Interlocked.Increment` of a static counter in the constructor and in `ReplaceWorld` |
| `CommandTick` | the tick a command is stamped with and a once-per-tick throttle compares against | `World.Tick` (live: ahead of `ShownTick` while ticks run ahead) |
| `Enqueue(SimCommand)` | the one command sink | `World.Commands.Enqueue` |
| `Simulation`, `Clock` | the clock view: `SimulationClock` (speed, pause, loading hold, steps) and `GameClock` (day, hour); read only | the session's own instances |
| `RequestSpeed`, `RequestPause`, `RequestTogglePause`, `MenuPauseRequested` | pause and speed requests | `Simulation.SetSpeed`, `Pause`, `TogglePause`, `RequestedPause` |
| `ISeatInterest`: `Pointed`, `ShownMachines`, `AllSelectedGrids`, `FormationDrag`, `SquadFormations` | the seat's inputs written by the UI | straight into `World.Player` / `World` |
| `ISeatInterest`: `ViewEye`, `ShownInteriors`, `StorageLevelsApply`, `NearReach` | the inputs the host sets | held by the session, handed to the world at each tick's start (`TakeViewInputs`) |

Call-site rules: a command is stamped `Tick = Session.CommandTick` and sent with `Session.Enqueue` (`PlayerInterface.Say` is the UI's sink); a
cache of per-world state keeps `Session.Epoch` (a `long`, 0 = none), never the `World`; the UI changes the clocks only through the `Request`
members and the seat's inputs only through `ISeatInterest`. `ModContext.Tick` and `Enqueue` use `ModHostOptions.Session` when it answers and
`ModHostOptions.World` otherwise (the headless server has no session). `Camera`, `Input`, `Bindings`, `Ticks`, `Focus`, `Region` and
`ZonesLoading` of `WorldSession` are client-only and not on the interface.

`PlayerInterface.Session` and `GameHost.Session` are typed `ClientSession`, the abstract base of `WorldSession` and `ReplicaSession` (it restates both
interfaces and holds the camera, input and clock plumbing), so the compiler keeps `World` out of the game side. What only a session with a world may
do is asked of `GameHost.LocalSession` / `PlayerInterface.LocalSession` (throws on a replica) or `LocalWorld` (null on a replica).
`ISessionView.PausesForWindows` is true for a game of one's own and false for a shared one (build mode's pause and the character editor's resume skip).

### On the seam

- `Tick = Session.World.Tick` stamps and per-tick throttles (315 sites) and `Session.World.Commands.Enqueue` (52 sites), DevTools and scenarios
  included; `PlayerInterface`, `FormationInput`, `ModObjectPicks`, `ModWindowSlots`, the `GameMods` console, key and debug contexts, the Lua key and
  click sender (`LuaMods`), `ModContext`, the debug windows' commands and the battle and duel frames take tick and sink from the session.
- Identity caches on `Epoch`: `TurretAudio`, `WorldAudio`, `GroundSplashes`, `GroundTrails`, `Birds`, `BuildingSync` (shown sites, turret poses),
  `NavStreamer` (gate regions), `LevelEditorHost`, `InterfaceSounds`, `BiomeBanner`, `ProspectingPanel`, `ModWindowSlots`, `BloodDecals`,
  `ModEffectPlayer`, `InteriorView.Surface`, `GameMods` (hit feed, bolts, effects, trails, glows), `SceneTransitions` (the world a load started
  from), `BattleScenario`, `AgentKillCounter`, `DebugMenu` (explode on click).
- Interest writes: `PointerView` (`Pointed`), `ProductionWindows.ShareShownMachines`, `PlayerInterface.FormationDrag` / `SquadFormations`,
  `AgentChannel` (`AllSelectedGrids`); `ModFrame.Hovered` reads `Pointed`. `ViewEye`, `ShownInteriors`, `StorageLevelsApply`, `NearReach` were
  already `WorldSession` properties set by the host. The menu auto-pause, the speed buttons, build mode's pause and the character editor's
  confirm use the `Request` members. Clock reads (`Session.Simulation`, `Session.Clock`) were already seam members.
- A replica sends the interest inputs to the server as one seat-interest message ("Replica session"); a `WorldSession` writes them locally.

### Direct `World` uses on the game side

Categories: T tick, C command enqueue, S already in the snapshot, N needs a new snapshot member, G static or client-local data, W direct write that
needs a command, H host only, Q request/response. After the retype every use below is either behind a `ClientSession` member, a `LocalSession` /
`LocalWorld` guard, or in code a replica never reaches; what a replica does for each is in "Replica session".

- **N**: the faction window's contracts and events are a **Q** (`QueryKind.FactionInfo`). `PlayerFactionId` and the level buildings' owners in
  `BuildingSync` read `PopData` on a host; a replica, which builds none, reads the snapshot's `LevelBuildings`, `FactionDirectory` and `Sites`.
  The mod job offers come from `PlayerInterface.ModExtensions` (the host's mod registry). The Alt-key highlight and the talk facts need the seat's
  `HighlightCentre`, `HighlightReach` and `Pointed`, which the interest message carries; they arrive one publish late.
- **Q**: `FactionInfo` is answered by the hub (`HubQueries`); `PreparePopulation` is skipped (`LocalWorld` null).
- **W**: server-side settings pushes (`SettingsLink`, `GameSaves.ApplyGameplay`, `WorldSwitch`) return on a replica; `GroundItemLimit`,
  `InteriorLampsAllDay`, `Luckyren`, `Walkability`, `InsideCutRoom` and `FactionInfo` are `ClientSession` members (the replica reads or ignores them);
  `WeatherFeed` takes the scheduler's regions from `snapshot.WeatherRegions` (Ground, below).
- **T**: `TickSeconds` is `Session.Simulation.TickSeconds`. `RunTick` sites are host-only.
- **H**: saves, loads, the level editor, the debug menu's world-only rows and tools, scenarios, `NewGameLaunch`, `SimProfileWindow`, `WorldNews` spike logs. On a replica the control
  commands `observe`, `money`, `seats`, `towns`, `doors` and `ground-items` answer from the snapshot; the world-only ones (`building-info`, `spawn*`, `step`,
  ...) answer "this session has no world: it is a replica's".

## Replica session

`--connect <host:port>` without `--bots` starts the game as a player of a server (`--server --listen <port>`): the install, mods, terrain and level
data load as for any game. A direct join skips the title and local world. The display name comes from `--player-id` or the saved multiplayer
name. Without either, an interactive launch opens the title to ask for a name before joining. Headless joins require a name up front. Code: `src/Meitou.Game/Host/Replica/`.

- **`ReplicaConnection`**: client over `ReplicaLink` (UDP or TCP, `--transport`, "UDP transport") (the hub's protocol; receive thread `Meitou.Replica`, keep-alive every 5 s). It applies frames
  with `ReplicaAssembler` and publishes the newest pair `ReplicaFrame` (previous, current, epoch, arrival time, smoothed interval) whole; the process
  epoch stays the same through a paused world's interface changes. `ReplicaStart` connects before the scene
  loads (waits up to 60 s, names a reject reason) and places the camera on the leader of the seat's active squad; `ReplicaSession` does so again, keeping the heading, pitch and distance, when a frame of another epoch comes (the server loaded a game or
  started one; `ReplicaRagdolls`, `ReplicaGround`, the derived effects and the other caches keyed on the epoch start over), and when the seat plays
  another faction in the same world (a clan restart, a faction the host gave) once one of its characters is in a frame. A `Welcome` after the first replaces the seat and the assembler.
  To resolve record ids in frames, `WorldRecords` checks the database, then an index of local records in zone order. The first zone wins and misses allocate no entries.
- **`ReplicaSession`**: the shown pair is two consecutive frames of the last sixteen and `SimulationAlpha` the place of the shown tick between them (the picture is a send interval and a jitter
  margin behind the server, [Responsiveness](#responsiveness)). `CommandTick` is the server's newest tick. `Enqueue` encodes with `CommandWire` and sends; a command the
  server would not take from a seat (`CommandTable` access not `Seat`) is dropped and named once in the log. Menu and build-mode pauses never hold a
  shared game. `Events` is a `ReplicaSessionEvents`, fed by the Events segments (`ReplicaLink.FrameApplied` -> `ReplicaConnection` -> `Feed`) and by the events the replica derives
  itself ([Derived effects](#derived-effects-replica)).
- **Seat inputs up**: one `SeatInterest` client message (at most every 50 ms, only on change): view position, pointed character, shown machines and
  containers, all-selected-grids, highlight centre and reach, formation drag and per-squad shapes, shown interiors, near reach and wanted event streams. The hub
  writes it into `PlayerSeat` (`ViewPosition`, `Reach`, `ShownInteriors`, `FormationDrag`, `SquadFormations`, ...) and `HubClient.WantedStreams`;
  the world reads them only on a server (`World.HasInteriorView`, `RemoteInteriorViews`, `FormationDragFor`, `SquadFormationsFor`; seat 0's reads are
  unchanged). A seat gets the zones round its view and round its faction's squad members ("Transport and fan-out", `ReplicationSend.OwnZones`), so a
  squad sent elsewhere stays in its snapshot.
- **Clock**: the `SetTimeScale` seat command (`CommandTable` key 118, interface command, applied while paused) stores `PlayerSeat.TimeRequest`;
  `ServerClockPolicy` (run before each server frame's ticks) sets the world's clock from the present (not `Away`) seats' requests; a seat still
  making its character (`OfflineProtection.Held`, e.g. after a clan restart) asks for nothing. An admin's plain click votes like anyone's;
  an admin's Shift+click on a speed button forces it (`SetTimeScale.Forced`, which `CommandGate` clears from a connection that is no admin's): the clock follows it over every
  other vote, in either mode, until the admin Shift+clicks it again, clicks another speed plainly, logs out of admin, or leaves. Otherwise, in `SharedCoop` the
  slowest requested speed, paused while any seat holds pause (a seat that leaves stops asking); in `FreeClans` the voters must agree: the
  slowest vote wins. Abstentions and withdrawn votes do not count. No voters or no players means 1x. Only an admin pauses
  (`CommandGate` strips pause from other requests and keeps the speed). With `--release-normal-speed on` (default `off`), a seat's
  non-forced 1x vote expires after 30 unpaused seconds by default (`--release-normal-seconds`, 1-3600). **Observed** in
  `ServerClockPolicy`. Only factions with such a voter need combat checks. A living member in combat or under immediate melee threat
  resets the faction's timers. Pausing freezes elapsed time.
  **Observed** in `LoadSpeedLimit`. The server steps down even a forced vote when the next lower speed already fills the tick budget.
  At 30 Hz, 2x falls to 1x at 33.3 ms per step and 5x falls to 2x at 16.7 ms. These thresholds double at 15 Hz and triple at 10 Hz.
  A new vote or a cadence change reevaluates the requested speed immediately. Otherwise a change must hold for three unpaused seconds,
  with recovery below 80% of the threshold. The votes stay as cast (the buttons count them; the lit one is the speed that runs), and a player with no vote who pauses asks for the speed the votes set, not the held one. The operator's `speed` is not stepped down. With `--pause-when-empty` the clock stops (speed 0, so the paused interface step still seats a joiner) while no remote seat is present
  (`PlayerRoster.AnyPresent`) and runs again at its last speed when one is, in either mode. The replica reads speed and pause from `snapshot.Clock`. `ClockView.Votes` lists each present seat's request (seat, the player's name, paused,
  speed, forced): the speed buttons of both HUDs count the players asking for each and name them in the tooltip (the forced button's count on a
  red chip, every button's tooltip naming the forcing admin, an admin's telling the Shift+click, and saying that the slowest vote counts when they
  differ, and from `ClockMode.Hold` that the operator's `speed` runs the clock or that the server is too busy when `LoadSpeedLimit` holds it, #4234), and the PAUSED banner (the original HUD's
  `LoadingPanel` under `PausedPanel`) names who holds the pause (`ClockVotes`). With `--hide-speed-voters` a clans server (`PlayerRoster.ClockVotersHidden`)
  sends those votes without seat or name (`ClockVote.HiddenSeat`) and by speed instead of by seat, except an admin's forced speed or pause, and tells each seat apart in
  `SeatView.ClockVotes` (protocol 166) the votes it may know by voter: an admin's seat all of them, any other its own. A login or logout of an admin
  republishes a paused world. A replica's pause key and buttons change only its own vote: the pause
  toggles its own hold and keeps its speed (a player with no vote has none again after it; in free clans only an admin's pause is sent), a speed button drops its hold, and the button of its own running speed takes its vote back (`SetTimeScale.Withdraw`:
  the seat asks for nothing). A paused world publishes again at the same tick when its interface changes (selection, windows, remote seat interest, clock, the votes); `HubSender`
  sends deltas against each client's last send at most every 33 ms. It sends a stopped clock's tick even when the send interval would skip it
  (**Verified**: pause and resume from the replica reach the snapshot). **Observed** on a mid-game save with four co-op bots (`--bot-order 1`),
  26 KB across the isolated UDP loopback in 10 s paused, both directions combined (18.2 MB with a keyframe on each republish).
- **Requests**: the faction window's contracts and events (`Query` / `Reply` messages, `QueryKind.FactionInfo`; answered by `HubQueries`, asked at most
  once a second).
- **Ground**: `ReplicaGround` puts `snapshot.TerrainPatches` and `MapPatches` in `TerrainEditLayer.Shared`; `NavStreamer.UpdateReplicaNav` streams the
  navmesh zones round the camera and up to 12 own characters for picking, placement, formations and move proposals; `BuildingSync` builds the
  snapshot's sites and doors; `WeatherFeed` restores the scheduler from the snapshot's regions once per world, then takes each
  `WeatherRegionsRevision` (`WeatherRegion.Follow`): the regions' random sources are not sent, so a replica rolls no weather, season or wind of its own.
- **Host only** (refused with the `Loc.Tr` notice "Only the server's host can do this."): saving, loading (`SavesAvailable`), the level editor. The
  debug menu (F10) is an admin's ("Host and join"). The title screen is skipped; world switches and gameplay settings are the server's (their pushes do nothing).
  The Esc menu's Main menu leaves the server for the title in the same process ("Host and join", "Same process"). Picking,
  box selection and portraits take the viewer's characters (`PlayerInterface.IsViewers`). Click another clan's character to inspect it while keeping
  your selection. [Name tags](simulation.md#players) show nearby clans.

**Verified** (`--server --no-gpu --listen`, fixture mid-game save in SharedCoop; replica `--connect --no-gpu` and once `--headless`, both driven through
the control channel, results read back from the server's channel): select and move, attack (a hostile spawned on the server), inventory moves
(`unequip` / `equip`), trade (`trade open` / `buy`: the purse changed on the server), a build site placed in build mode (judged on the replica,
present on the server), speed 2 and pause and resume (server clock and the replica's `state` follow), `seat-mode clans` refuses the speed request;
the headless picture shows the terrain, the squad, buildings, the HUD with the squad panel and the town panel.
**Verified** (the same setup, 2026-12): the Events segment reaches the replica and its events play through the same queues the host drains (`world-events stats` on the replica counts
them by origin); a **dialogue** on a replica end to end: a `look talk` Talk order to the Barman at The Hub opened the conversation in the replica's snapshot (`dialogue` shows
the line and the choices), `dialogue choose 0` ("Let's do business.") closed it and opened the trade window (`trade` lists the stock and the shop's money); a clan founded at runtime
(`seat-mode clans`, `clan-found`) appears in the replica's `HumanFactions` at once and its name in `FactionDirectory`; the faction list is built from `FactionDirectory`, `KnownFactions` and the
standings when there is no `PopData` (`PlayerInterfaceServices.ReplicaFactionRows`); `BuildingSync` takes a level building's owner and name from `LevelBuildings`, `FactionDirectory` and `Sites`.
**Control channel on a replica**: `observe` (also `--brief`), `money` (read; a delta is refused: the cheat is the host's), `seats` (the own seat, `humanFactions`, `treaties`), `towns`
(outposts and sites with the viewer's knowledge), `doors` (the snapshot's door states), `ground-items` (the snapshot's loose items) and `dialogue` answer from the snapshot; a command that needs the
world answers "this session has no world: it is a replica's".
**Verified** (2026-12, server `--server --listen` on the fixture mid-game save, replicas `--connect` for players `alice` and `bob`, driven through their channels so the commands go over the wire and the gate; read back on the
server's `seats`): in `SharedCoop` `clan-found` is refused (no seat moved); after `seat-mode clans` alice founds a clan with two characters (her seat is on the new faction, her selection and active squad
are its), invites bob by player id, bob accepts bringing one character and plays alice's clan, then leaves with that character for a clan of his own; the bindings follow each move. A save, a restart of the
server on that save and a rejoin of both ids seats each on the faction it was bound to. A headless replica's Clan tab shows its faction and players, the name box, the invitations with Accept,
Decline and the tick, the players to invite, and pressing Accept moves the seat.
The faction window lists the factions in the viewer's `KnownFactions`, as a single player's lists the factions it has met, and with several players every
human faction too (`FactionWindow.WithPlayerFactions`).

### Derived effects (replica)

What a replica can see happen it makes itself, from the snapshots it receives, and the server stops sending those kinds (the seat-interest `EventStreams.Derived` bit; `Admits` drops an event whose
`Derivable` is true for such a client; `EventStreams.Collected` collects only the streams nothing derived covers, plus `Bursts`). Code: `src/Meitou.Game/Host/Replica/` (`ReplicaDerivedEvents`,
`DerivedCombat`, `DerivedBlood`, `DerivedMemory`, `CombatClips`, `ReplicaEventStats`). Each newly shown frame is diffed against the replica's own per-character memory (`SeenCharacter`) and the
events are fed to `ReplicaSessionEvents` stamped with the frame's tick (`FeedDerived`); single player and a listen server's own seat keep the full path unchanged.

| Kind | Where it comes from on the replica | Kept from the server? |
|---|---|---|
| `Sound` Blocked, `BlockSpark` | `CombatSystem.ApplyBlocked` on the server. A visible block only ends the replica's wait for hit evidence. | yes |
| `Sound` Hit | a blow's strike frame within reach (`max(AttackDistance, 3) + 7`, up to 3 candidate victims) followed by a hit reaction: a stumble clip layer (a definition with `Stumbles`), a rise of `BloodAmounts`, or damage; each piece of evidence is used once; a stumble with no blow seen is `hit-from-stumble` | no |
| `Sound` Down | `Body.Unconscious` or `Dead` turning on | no |
| `Blood` pool, smear, drip | a bleeding character (`BodyStatus.Bleeding`, new, from `Medical.Bleeding`; 0 while submerged and once dead: the medical update that draws the blood skips the dead, `FUN_1405c7d40`, **Verified**) with the race's blood colour (`DerivedRaces`, per `CharacterAppearance`); pools and smears only from one down or low, drips from the others; smears only while it moves (a staggering or down character counts as still: root motion moves it with a velocity of 0) | no |
| `Blood` splash | a hit reaction | no |
| `Blood` explosion marks | a bomb's burst cannot be told from the state | yes (`Bursts` stream) |
| `Floater` (damage, XP, `Ate {1}`...), `CombatHit` | the exact numbers are the server's | yes |
| `Sound` Alert, WallBroken, Shot, BoltStuck | animal `Threatened` rising, building `Destroyed` rising, `CrossbowShots` dropping, projectile `Stuck` rising | no |
| `Sound` Victory, TurretShot, BoltHit, Eat, FedToMachine, PickedUp, Unlocked, Locked, mods' `PostSound` | AI, armour/actor states, or posted by code | yes |
| `Message`, `Said`, `Knockout`, `ModFault` | factions' news, dialogue lines, mod faults (out of view or faction level) | yes |

**Observed** (a search of the simulation and the interface): no popup is posted when a character goes unconscious or dies; the `Knockout` notice is the stealth knock-out try's result, which the server alone knows (kept), so no popup is derived.
`BodyStatus.Bleeding` also rises with a bandage wearing off or a stun fading, so `BloodAmounts` alone is weak hit evidence and only confirms a blow seen.

**Observed** in about 75 s of fighting with six aggressive Dust Bandits spawned 35 m around the squad leader (`--no-gpu`, `world-events compare on`).
Matching strikes to block animations caught 7 of 8 blocks. A block can fall between snapshots or involve someone other than the nearest candidate.
The replica derived 44 hits (server 43, 36 paired by character and tick, mean gap -0.3 ticks), 19 downs (22), 20,090 pools (18,322, 17,932 paired),
44 splashes (57) and 551 smears (876, 536 paired). All event streams used 440,373 bytes in about 70 s (6.3 KB/s of 83-98 KB/s per client).
With derived effects and excluding block sounds and sparks, events used 8,969 bytes in 75 s (about 0.12 KB/s).

## World events

**Engine.** What a single player's host drains from the world each frame (`World.Sounds`, `BloodMarks`, `BlockSparks`, `Floaters`, `CombatHitFeed`, the faction
messages, `TakeSaid`, the stealth knock-outs, the mod fault notices) cannot ride the snapshot (only a frame's last two ticks publish). On a server they become one
ordered, lossless stream of immutable `WorldEvent`s, each stamped with its tick, placed and addressed; a replica feeds the same consumers from it. Code:
`src/Meitou.Simulation/Replication/` (`WorldEvents`, `WorldEventCollector`, `WorldEventLog`, `WorldEventSend`, `EventViewer`, `WorldEventEncoder`,
`WorldEventDecoder`) and `src/Meitou.Game/Host/` (`ISessionEvents`, `WorldSessionEvents`, `Replica/ReplicaSessionEvents`).

| Kind (wire key) | From | Audience | Place | Stream |
|---|---|---|---|---|
| `Sound` (1) | `World.Sounds`: combat, jobs, mods' `PostSound` | the interface kinds (shackles on/off, bounty paid, dismantle done, released from prison) the subject's human faction (public when it has none); the mods' interface sound public; the rest public | none for the interface kinds and `PostedInterface`; else the sound's point, or the subject's place for a mod's sound on a character | `Sounds` |
| `SoundStop` (2) | a mod's `SoundHandle.Stop` | public | none | `Sounds` |
| `Blood` (3) | `World.BloodMarks` | public | the mark's | `Blood` |
| `BlockSpark` (4) | `World.BlockSparks` (a character id) | public | the character's place at the tick's end | `Sparks` |
| `Floater` (5) | `World.Floaters` | public | the floater's | `Floaters` |
| `CombatHit` (6) | `World.CombatHitFeed` | public | the victim's | `Hits` |
| `Message` (7) | every human faction's `Messages` | that faction | none | `Notices` |
| `Said` (8) | `World.TakeSaid` | a conversation's line the player character's faction (`SaidLine.Viewer`); an ambient one public | the speaker's place for an ambient line | `Notices` |
| `Knockout` (9) | the player characters' stealth knock-out tries | the attacker's faction | none | `Notices` |
| `ModFault` (10) | `World.TryTakeModFaultNotice` | public | none | `Notices` |

Keys are append-only. A client that sends `Derived` (a replica) receives only the [events it cannot derive](#derived-effects-replica).
An event goes to every addressed client unless its position falls outside that client's zones in view.

### Collecting (server)

`new WorldEventCollector(world)` makes the world's `EventCollector` (null in a single player's world, where nothing changes). It plugs its own queues into the world for
`Wanted | LocalWanted` (the hub sets `Wanted` to the or of its clients' streams; a stream nobody wants records nothing, as a queue left null does) and always takes the
notices. `World.RunTick` calls `EventCollector?.EndTick` after the table's end: the queues are emptied into one immutable list stamped **`world.Tick + 1`**, the tick of
the first snapshot that shows the outcome, with each event placed and addressed at that moment (a spark or a mod's sound on a character takes the character's place; one whose
character is gone is dropped). What is posted between ticks (a mod's sound, a message of a paused game) is swept by every paused step (`WorldSession.RunPausedStep`) and by `Seal()`, and stamped with the tick the world shows. `Log`
keeps the newest 1024 tick lists, numbered and never reused. **Nothing else may drain those queues of a world that has a collector**: `WorldSessionEvents` reads the log instead.

A mod's posted sound gets a playback number: the collector binds a stopper to its `SoundHandle` (as the host's audio does), so a later `Stop` becomes a `SoundStop` event; a sound
already stopped is dropped (it would play nothing). A loose sound file travels as the id `IModSoundAssets.IdOf` gives it (`Meitou.Modding.ModSoundAssets`: `mod id/path under the
mod's folder`); without an id it is dropped, and a replica without that mod drops it on `PathOf`. A path never crosses the wire.

### Sends and segments

`WorldEventCollector.Seal()` (serial, after the publish a send is made from) returns a `WorldEventSend`: every event since the previous `Seal`, tick lists in order, immutable.
`WorldEventSend.Segment(EventViewer)` makes one client's bytes (empty: add no segment): the events its `Wanted` streams include, addressed to its faction or seat (or public) and,
when placed, in its `Zones` (`EventViewer.Around(zone, faction, seat, wanted)`: the 3x3 of the replica's view; `null` zones: everywhere). Each event is encoded once (cached, any
thread); a segment is the admitted events' bytes put together after a header, so the cost per client is a filter and a copy. The hub's `Events` segment kind carries these bytes as
they are; the client passes them to `WorldEventDecoder.Decode(segment)`. Reliable ordered transport keeps a client's events lossless and in order: the sends a client is not sent a
frame of ([Pacing](#pacing)) keep their segments for its next frame, one `Events` segment per send in order; they are lost (display only) when a frame is refused or past 128 held sends.

Segment: `count` (varint), `send tick` (zigzag varint), then per event `kind` (byte), `send tick - event tick` (zigzag varint), a place bit and, if set, the position (`WritePosition`:
17 mm), then the payload; the audience is not written. Payloads: sounds carry the kind, 11 flag bits, the ids, the item, the armour or turret sound for the kinds that use it, the posted
event (a bank event's name, a loose file's id and volume) and the playback number; blood a kind, id, direction and amount as halves (about 3 decimal digits), a 24-bit colour, the race
of an explosion and the attacker of a weapon's splash; floaters below; hits and everything else as the types' own members (`CombatHit` through the generic codec).

**Floaters.** The words of a fixed phrase (`Ate {1}` with its item, `*Thunk*`, `Failed!` with ` (No XP)`, `Pick success!`, `Pick failed`, a harvest's `Failed`) never travel: the wire has the kind,
`Floater.TextArg` and `Floater.NoXp`, and `Floater.Phrase` (the one place that translates them, which the simulation's producers call too, so a single player's text is unchanged) makes
them again in the receiver's language; a floater whose words are not the stock phrase (a mod's `Floater.Text`, or a factory given a text) is sent with its words. A damage floater carries its part name and the seven damage numbers as floats (the floater shows them cut to whole numbers), a machine label its
text, a price and a building's damage their number. Item and part names are the server's data text. The tints that depend on who looks (`TargetIsPlayer`, `SourceIsPlayer`,
`TargetTempEnemy`, `TargetTempAlly`) are resolved per viewer when building each client's event segment (`FloaterWorldEvent.ForViewer`): target and source ownership compare against the viewer's faction, and temporary enemy/ally tags are checked against each present remote seat's active squad (`CombatSystem.CollectTempSeats`). Messages, dialogue lines and notices are the server's text.

**Verified** by a probe over the same server world: the segments decode to the events sent (the viewer's 3x3: nothing lost, in order, ticks and kinds equal); a viewer six zones away, of
another faction and without `Blood`, gets no placed event, no faction message or dialogue line and no blood, but the interface sound and the stop; every floater kind, the knock-out
and fault notices, shackle, fed-body and turret sounds and an explosion round-trip, and the bytes of a phrase floater hold none of its words; a `ReplicaSessionEvents` behind the shown
tick releases nothing, releases up to it when it moves, and the rest at the end; a `WorldSession` over a server world with and without a collector takes the same 91 sounds, 18 floaters,
1,072 blood marks, the message and the mod sound's handle in 240 ticks of a brawl.

**Observed** (the fixture save loaded into a server world with a collector wanting every stream, 16 nearby NPCs gathered and set on each other in pairs and the squad on one of
them, 600 ticks, a send every 3 ticks, the viewer's 3x3 around the squad leader): 7,460 events, all sent and all decoded equal to what was sent (position within 0.02, blood
halves within 0.01), 9.3 KB/s, of which blood 8.4 KB/s (7,002 marks of 24 bytes: pool, smear and drip marks are made every tick for every bleeding character), floaters 90
(50.6 bytes), hits 90 (83 bytes, only when a mod wants them), sounds 251 (17.4), sparks 24 (13), stops 8 bytes. 40 fighters gathered: 11.3 KB/s.

### Game side

`ISessionView.Events` (`ISessionEvents`) is what the consumers read instead of the world's queues: `Want(stream, bool)` (a consumer says it wants a stream, as plugging a queue did),
`Clear`, and per-stream `TryTakeSound`, `TryTakeBloodMark`, `TryTakeBlockSpark`, `TryTakeFloater`, `TryTakeCombatHit`, `TakeMessages`, `TakeSaid`, `TakeKnockouts`
(`KnockoutNotice` with the attacker's record, name and lasting id, so no world is needed to name it) and `TryTakeModFaultNotice`. Consumers: `CharacterAudio` (sounds),
`BloodDecals` (blood and sparks), `DamageFloaters`, `GameMods` (hit feed and fault notices), `WorldNews.Pump` (messages, dialogue lines, knock-outs).

- `WorldSessionEvents` (the local session): plugs queues into the session's world for the wanted streams and the consumers empty them in the frame as before (same timing, the new-world
  behaviour of each consumer kept: sounds and sparks cleared, floaters carried across `ReplaceWorld`, a new hit feed that skips a frame); the notices come from the world as before. When the world has a
  collector (a listen server) it reads the collector's log for seat 0's faction instead, through a `ReplicaSessionEvents`, and tells the collector what it wants (`LocalWanted`).
- `ReplicaSessionEvents(Func<long> shownTick)` (a replica's): `Feed(decoded events)` from any thread, per-stream queues, and an event is released only when `shownTick()` has reached its tick, so a
  sound lines up with the interpolated motion drawn. A mod's sound gets a new `SoundHandle` when released; a `SoundStop` stops it. `Wanted` and `WantedChanged` are what the replica session sends the
  server as its interest (`ServerWanted`), always with `Notices`: the queues take the notices whether a consumer asked or not, and the server sends a client only the
  streams it names, so without it no faction message, dialogue line or knock-out notice reached a replica (**Verified** 2026-12-11: on a coop server a `--connect --no-gpu` client
  logged the admin's `Research unlocked` message, which it did not before). `Clear(Sounds)` forgets the handles.
  Each stream keeps at most 4,096 events and 2 MiB of encoded payload, dropping the oldest first. Events over 1,800 ticks ahead
  of playback or larger than the stream budget are discarded. The decoder rejects segments over 65,536 events.
- `world-events [on|off|reset]` (control channel) takes the streams itself and prints the counts (`docs/agent-playtest.md`): **Verified** on the fixture save loaded with `--no-gpu`, four hostile
  bandits spawned beside the squad: 1,346 blood marks, 76 sounds, 13 floaters, 13 hits and 3 parries taken in about 20 s, and the game's messages still printed by `WorldNews.Pump`. Under `--no-gpu` there is no audio or decal
  consumer, so `CharacterAudio`, `BloodDecals` and `DamageFloaters` are checked by the build and by what the command and the probe take through the same sink.
## Zone chunks and overlays

**Engine.** What a server encodes once per publish and what a replica rebuilds (`ReplicationSend`, `ReplicaAssembler`, `ReplicationFrame`, `ZoneKeys`; the units in
`PublicUnits` and `OverlayUnits`). Transport is reliable and ordered: a delta applies on top of the stream's last keyframe and every delta since, so a client that newly sees a
stream gets its keyframe and the hub tracks which streams a client has a baseline of.

**Streams.** A send holds, each as a delta from the send before (empty bytes when nothing changed) and a keyframe written when first asked for:
a **zone** stream per zone with public characters or spatial elements (key `ZoneKeys.KeyOf`: X in the high 16 bits, Y in the low 16); the **global** stream; a **faction** overlay per faction a
seat plays; a **seat** overlay per seat (`Encode(world, previous)` makes them for every seat but the host's, `Encode(world, previous, seats, newEpoch)` for the ones asked). A
zone that had content in the send before and none now stays in `Zones` for one send, its delta saying it emptied. The send owns its bytes: it holds no snapshot object of
the publish but as an identity token (below), and not the send before (only its number, `Sequence`). `Epoch` starts at 1. In the same world a later tick or a newer `PublishSerial` at
the same tick continues the epoch unless `newEpoch` is set. Otherwise the epoch advances and the client drops its state.

**Deltas from an older send** (`ReplicationSend.ZoneDeltaPacked(zone, held)`, `GlobalPacked(held)`, `FactionPacked(faction, held)`,
`SeatPacked(seat, held)`): for a client whose last send `held` is not the one this send was encoded after, each stream's delta is made again from `held`'s state of it (`ZoneStream.DeltaFrom`,
`StreamState.DeltaFrom`; the global stream's table entries from `held`'s counts), made and packed once per older send and stream and shared by the clients behind by the same sends. Such a
delta compares the units' bytes (`CharSetCodec.WriteDelta(..., rebased: true)`): the same snapshot object in both is no proof of no change, as the ring refills objects. A stream `held` lacks
is sent as its keyframe (a zone) or as the keyframe-flagged payload (an overlay).

**Frame** (`ReplicationFrame`; the hub owns framing, this is the layout the assembler reads and the tests write): `0xA7`, version 4, a flags byte, the epoch and the tick (varints),
then segments: a kind byte (`Zone`, `Global`, `Faction`, `Seat`, `ZoneLeave`, `Events`; bit 7 set for a keyframe, bit 6 for a packed payload), the key (a zone key, a faction index, a seat
id or 0; varint), the length (varint) and the payload. **Packing** (`SegmentPacking`) uses Zstandard level 1 from 512 bytes for keyframes and
256 bytes for deltas (including rebased ones). When the result including the length is under 90 % of the original, bit 6 is set and the payload
is the unpacked length (varint, at most 8 MiB) followed by a Zstandard frame. Each worker reuses its own codec contexts.
`ReplicationStream` serializes first use per stream so fan-out workers share the keyframe and packed payloads.

`ReplicationFrame.Read` unpacks the segments once. The assembler applies global segments first (the tables the others name things by), then faction,
seat, zones and zone leaves. `ReplicaLink` takes the applied tick and epoch from the assembler and copies only event payloads for subscribers, in wire
order, so they survive reuse of the frame buffer.

**Characters** (`CharSet`, `CharSetCodec`). A character is its units (`CharacterUnit`, at most 64 in a table): each a member or a few members, written as whole bytes with a
string table of its own, so any unit's bytes splice next to any other's. The public table has 50: position (68 bits), yaw (12 bits), draw yaw (a bit and 12 bits), animations (a
count; each layer a clip id, its time in 16 bits over 0-256 s, its weight in 10 bits over 0-2), 30 flag bits (every public boolean and an NPC's `IsTrader`), name, record id (a
string table id), the appearance, and one unit for each other public member by its type's generic codec (a reference that may be null behind a presence bit); a human
character's `Activity` is a unit too. These two non-public values are the ones `CharacterSnapshot.CloneNeutral` keeps, so the public chunk must carry them. The appearance
(about 2.8 KB by the generic codec, all 2,182 of the fixture's distinct, **Observed**) is encoded once per appearance object and its bytes are shared by every send that holds it; it is
most of a keyframe, which is why keyframes are packed. A zone's delta is the characters that
left (slot gap and generation), then the records: slot gap with an enter bit, generation, the mask of the units that follow and their bytes. An entering character's mask lists the
units that differ from a default `CharacterSnapshot`, a changed character's the units whose bytes differ from the send before, so a quiet crowd is empty and a moving character
costs its changed units. A character that changes zone leaves the old zone's chunk and enters the new one's. A keyframe is the zone with every character entering.
**Observed** in protocol 118. On an existing character, `PositionUnit` sends a mode bit and three signed 12-bit offsets in the original
quantisation steps, or the absolute 68 bits when an offset is out of range. `RecordDeltaUnits` marks a literal with 0 and a fixed-length
byte patch against the held Body, Build or Prison with 1. In a present appearance, `AppearanceWire` sets a bit when Body and Loadout.Appearance
share an object and carries the body only in the loadout. Entries and keyframes never depend on a held character.

**Observed** in `CharSetEncoder` and `UnitTable`. A set keeps immutable blocks of four characters. Public and detail blocks store frequent
changes such as movement and HUD updates separately from slower fields. Each group shares identical bytes with the previous send.
The groups keep the same wire order. Only consecutive zone publishes
can skip encoding on snapshot identity (the far cadence skipped the character). A whole zone unchanged this way shares its arrays
(`CharSet.Again`), and every empty zone shares one empty set per table. A collection unit is written from the
collection itself (`ElementShape.WriteWhole`), without boxing its elements.

**Observed** in `CosmeticWearers` and `SharedCharSets`. With PvP equipment visibility, factions that see the same default
appearance list share one encoding per send. Ownership, hostility, fighting, squad grudges, sensed enemies and faction-specific
views can require a separate fill. Stealth filtering precedes encoding.

**Overlays** (`StreamState`, `StreamEncoders`). A payload is a flag byte (1 for a keyframe, 2 for a compact global clock), the mask of the members that follow (varint) and their bytes (a member equal to the send
before's is left out; a keyframe has them all), then the stream's character sets and lists. The **faction** overlay: the 14 faction members of `FactionPart.Views` (a list or a
dictionary of them, such as the crafts, is an element list: only the changed elements travel), the relation row (`HostileToAll` and `HostileRow`, what `SnapshotDerive` reads), the
characters it singles out (units `IsTrader`, `InPlayerBuilding` and `FightsPlayer`), the sneakers it may see (public records) and the machines of its own, its allies' and public use sites
(`FactionPart.Machines`, an element list; `ProductionSystem.OwnerOfSite`, `IsFriendlyOwner`). The faction overlay also carries the **details** (`ReplicationParts.DetailsOf`, `OverlayUnits.Details`): a third character set of the characters
any seat of the faction selects or inspects, with the panels of the Seat bucket that the character and the faction decide, as 26 units: one flag unit (`KidnapVictim`), 14
members through the generic codec, and the HUD in 11 units (`HudUnits`: the view's scalars, the stats lines, the extended figures, the tips' scalars and their four row lists, the current
skill, the stat readouts, the effective skills), so that a changed hunger figure is not the whole stats window again. The collections among them (`ElementUnits`: the stats lines, readouts,
effective skills, tips rows, all skills, bounties, health parts) are sent element by element: a record that enters a character carries the unit whole (a count, then each element's
length and bytes), a record that changes one carries the count, and the index, length and bytes of the places whose bytes changed, applied to the collection the replica holds (the
elements are compared by their bytes, `ElementShape` splits and reads them). The **seat** overlay: the 20 seat members of `SeatPart.Views` but the machines, the seat's
changes to the machines list (the machines whose view differs from the neutral one, whole and named by site, then the extra machines past the neutral ones, the open container's),
`KoAttacker`, and the characters it singles out (its selection, the inspected, pointed and looted ones, those whose inventory it shows, the trade's customer and the NPCs its
held Highlight key outlines) as 8 absolute units (the faction's flags, the seat's flags: selection, shackle and kit lines, talk facts, and the shackle level, closed
sections, inventory grid, knock-out and kidnap chances and activity line). The composed character takes all of them from the seat's record, and the details from the faction's
when the seat's record says `Selected` or `Inspected` (as `ComposeFor` does). A faction's seats thus share one set of detail bytes in each send, packed once and sent to each of them; a seat
of the faction that does not select a character gets its details in the stream but never composes them (nothing in `FullFor` differs).

**Element lists** (`ElementList`, `ElementShape`). A collection member (a list, a set or a dictionary; a dictionary's element is a key and a value) of any stream is sent element by
element: each element's bytes are kept from the send before when it is the same object (or its bytes are equal, for a value, compared in the encoder's scratch before any copy),
so a list that did not change costs nothing to encode or send. A delta is the list's length (varint), the number of places that follow and, for each place, its index, a source (varint: 0, the element's bytes follow; n up to the previous count, the bytes of place n - 1 of
the list before: an element that moved) and the element; a keyframe is the same with every place. A reader holds the elements it has and applies a delta to them (`ElementList.Apply`:
the length may not exceed the held count plus the places). A list that shrank sends the new length and no places. **Observed** (the fixture, 20 seats, 100 sends): the global stream's
delta is 163 bytes a send, the machines' 42 bytes, and a farm view 134 bytes.

**Observed** in protocol 118. `ClockDelta` sends only GameHours (f64) and TickMs (f32) when the rest of the global clock matches
the held send. Other clock updates and keyframes use the full member. `ElementList.EncodeStableSet` preserves surviving theft container
IDs in slots within the new length, then fills holes with additions and displaced survivors. The set remains global.

**Byte patches** (`ByteRunPatch`, **Observed**). Zone and faction machines use source *previous count + 1*, and changed HealthParts and HudStats
rows use length zero, to patch the same held slot. A run starts with a varint (8 times the gap from the preceding end plus the run length,
1 to 8), followed by replacement bytes. Zero ends the runs. For a resized machine or panel row, a leading zero instead introduces three
varints (shared prefix length, shared suffix length, literal middle length) and the literal middle. Both records must fit in 2048 bytes
and the patch including its marker must beat a literal. Moves preserve the machine's baseline bytes.

**Spatial members** (`SpatialMembers`, `SpatialLists`, `ZoneItems`). The public lists of elements that stand somewhere (`GroundItems`, `Containers`, `Seats`, `Beds`, `Dummies`, `Cages`,
`DoorPicks`, `Doors`, `Ruins`, `EmptiedHouses`, `NestBuildings`, `NestMeshes`, `CarrierFloors`, `Projectiles`, `LevelBuildings`, and the neutral `Machines`) travel in the zone chunk of
the zone each element stands in (its position's zone; a door with no position and a level building the zone its key names; a machine the zone of its building), so a client holds what
is in the zones it sees. An element whose zone cannot be told (a key that names none, a machine of no site) is in the chunk of zone (0, 0): **Observed** none of the fixture's 27,000 elements is. A zone payload is the characters' section, a mask over the spatial members (a bit for each by `SpatialMember.Ordinal`) and for each set bit the member's element
list (a keyframe has every non-empty member); a zone that had elements and has none sends an empty list once. A member whose object or revision gate (`WorldMembers.Gates`: the machines'
version, the ruins', the ground items') did not move keeps the lists of the send before without being split again. The replica composes each member from the held zones in zone-key order, so
its order within the list is not the server's (equality is compared as a multiset, filtered by the view: `ReplicaEqualityTests`); the machines are the exception, kept in the server's order by
the **global** stream's list of machine sites (`IReadOnlyList<string>`, an element list) and composed as the union of the zones' machines and the faction's friendly ones, the seat's replaced
ones and its extras. **Global**: the public world members that are not spatial (`SpatialMembers.Global`), the tables' new entries (strings and animation clips: name, length, definition, looping and record id; appended in id order by any encoder
thread; a keyframe has them all and a reader starts its tables again) and the machine sites. The members are compared by their encoded bytes; a member that is the same object as in the send
before, or whose revision did not move (`NestBuildings`, `NestMeshes`, `Ruins`, `EmptiedHouses`, `GroundItems`, `Machines`), is not encoded again (`MemberEncoder.TrustReferences` turns the
shortcuts off). A character object is trusted unchanged when it is the same object in two sends at most `TrustedPublishGap` (2) publishes apart.
**Observed** in `SeatFillIndex` and `SeatSnapshotBuffer`. Seat copies use a six-publish ring, the public ring's four plus the two-publish gap.
This keeps both copies available for seat and detail comparisons while the capture is intact. Longer gaps require encoding from current
values. Each publish reuses up to 2,048 destinations and allocates extra copies for overflow.
**Observed** in `SpatialLists.SplitMachines`. Send workers collect only changed zones from a frozen index of machine positions
in registry order. A zone losing its last machine still gets an empty list.

**Player buildings** (protocol 115, **Observed** in `SpatialMembers`, `FanOut` and `ReplicaAssembler`). Each zone has a separate `Buildings`
stream keyed by the zone key XOR `0x40000000`. It covers a 5 x 5 square around the camera plus the usual 3 x 3 squares around faction squad members.
Only buildings use the wider range. A `BuildingView` segment lists the covered stream keys (varint count and keys) on join, reset and coverage
changes, including empty zones so [mod events](modding.md#building-event-feed) can distinguish unloading from removal. Sites are grouped by
zone on replicas. The server keeps the complete registry. Outpost metadata, faction properties and friendly machines keep their existing scopes.
**Verified** over local TCP with a Wanderer start and player campfires in zones 21.32, 22.32 and 23.32. From 20.32 the replica's
`world` query found the first two. Moving the view east one zone included the third and returning dropped it. The server held all three.

**Town interiors.** `TownChanges` tracks the composed `EmptiedHouses` and `Ruins` lists by reference. `Ruins` also has the buildings of replaced towns
(protocol 143: `Swapped`, `Gone`, and the placement's `FurnitureOwner`). Entering a zone can bring a purchased or
remodelled house into view while the global revisions stay unchanged. The renderer must then remove the old layout's furniture, including beds
that have no matching fixture on the server.

**Level-local records.** A zone, level or interior database holds records defined by the level itself (the placements of ruins and emptied houses, level building states), which exist in no
base or mod database a replica loads (`GameRecord.IsLocal`, `GameDatabase.LocalRecords`). A `GameRecord` on the wire is the string id behind a bit; a local one is sent whole instead (the
bit, the file that defines it, its modified-by name and its `FcsRecord` through the record codec) and a replica makes it with `GameRecord.Local`, so a replica resolves every record it is sent
(`FarmData` goes as its id and is found through `IWireRecords.FindFarm`). **Verified**: the replica of the fixture world resolves every `Ruins` element (such as the level placement `14-Newwworld-INGAME-S23`), and the probe's comparison of every send with
`FullFor` shows 0 mismatches with the real record database and no stand-in records.

**Stealth masking** (`StealthMasks`, **Engine**). A sneaking character (public `Stealth` set: a human character with the Sneak order), and any character it carries, is in no zone chunk. It is a full public record in
the faction overlay of each faction that may see it: the sneaker's side (its own faction and the human factions allied to it by treaty: `AggroSystem` keeps no spot meter
between a side's members, `SameSide`), and a faction with a looker that has it spotted: the sneaker's watcher list (`CharacterCold.Watchers`, entries of the last
`AggroSystem.WatcherSeconds`, a carried looker left out) names a looker of that faction at `StealthExposure.Detected`, the spot meter full (a looker that only `Noticed` it has not
seen it; the raw meter `AggroSystem.Spotted` stays full for minutes out of view, so it is not read). That entry is the looker's own verdict: a human clan's looker spots
another clan's sneaker through the meter as an NPC does, its squad's shared sightings left out, and is on the list at `Detected` exactly while it sees it, plus the list's 4 s
([perception](game/perception.md#spotting-a-sneaker)); a clan that saw the character before it sneaked does not keep it. A carried player character stays visible to its own side even while carried by a hidden rival sneaker. A faction off the sneaker's side gets the sneaker's record without `Stealth`, `Light` and
`Watchers`, which are its own side's to know. NPC lookers do not count: only human factions have overlays. The overlay is not limited to the client's zones: a faction's sneakers
travel wherever they are. The same visibility check excludes hidden characters from faction, inspection and seat overlays, even when an
inspection or window stays open after detection lapses (`StealthMasks.VisibleTo`).

**Replica** (`ReplicaAssembler`, `ReplicaCharacters`). Single consumer thread; `Apply(frame)` makes a new `WorldSnapshot` per frame. It keeps apart the public characters of each held zone,
the revealed sneakers, the faction's, the faction's details' and the seat's holders, and composes them in slot order the way `ReplicationParts.ComposeFor` does (the seat's holder if the
seat singles the character out, with the details' holder when the seat selected or inspected it, else the faction's, else `CloneNeutral`, then `SnapshotDerive`). Deltas update private
holders in place and invalidate any composition that used them. Published characters are separate immutable copies, reused while their inputs stay
unchanged. Each spatial list is rebuilt only when its own zone contributions change, including removals and replacement keyframes. Machines also
depend on the global ordering, faction and seat overlays. A character's look keeps its object while its bytes stay the same
(`ReplicaLooks`, across keyframes and epochs): the renderer finds a look's meshes by the object, so a keyframe's new decode left every character undrawn until its look was built
again, a flash of all of them at each pause and resume (**Observed** in a playtest; the cause read from the code). A zone's position comes from the segment's key, never from the
quantised position. A frame that is not valid throws `WireException` and leaves the assembler half-updated: drop the connection and start again with keyframes.

**Sizes and cost** (**Observed**: the fixture save run 80 ticks with 20 players, 2,190 characters, 21 factions and seats, six worker threads, on a machine with a load of 17;
the probe's ENCODE mode, frames as built without packing). `Encode` costs 3.3 ms per send (best of two runs) over 358 zones (a zone is one with a character or a spatial element), every overlay
and the global stream, allocating 505 KB. A keyframe is 3,945 bytes per character in 23.6 KB zones (the appearance is 2.8 KB of it), 8.4 MB for the whole world. A delta is 42 bytes per character per send; per send the zone deltas are 90 KB for all zones (with the
spatial lists), the global stream 166 bytes and the overlays of all factions and seats 3.3 KB. A client with a 3x3 view is sent 10.9 KB per frame averaged over the run, its first frame 539 KB raw. With 10,000 more characters in the seats' squads (12,200 characters): encode 114 ms per send, zone deltas 593 KB, overlays 749 KB, a client's frame 757 KB; the characters'
own units dominate there. With the parts of every seat made fresh in each send (`Encode(world, previous, seats)`, the capture included, the probe's ENCODE mode on a machine with a load of under 10): 4.7 ms and 989 KB per send
at 20 players, 11-33 ms and 3.0-3.2 MB at 100 players (2,841 characters, 358 zones; the load moves the time, not the allocation).

**Under the hub** (**Observed**: `--server --listen --player-mode clans` on the fixture save, `--no-gpu --low-end --texture-quality 4`, bots `--connect --bots n` in another process on the same machine, 120 s runs,
the figures after 60 s; bytes as sent, packed; the wall times swing with the machine's load, 5 in the figures given and 15-28 in the slower runs noted). The tick thread pays the capture: 1.1 ms a send
at 20 bots and 3.8 ms at 100 bots (6-13 ms with the machine busy), the world tick 4.2 and 6.4 ms; the encode with its fan-out runs on a worker in 1.4 ms (20 bots) and 2.9 ms (100 bots; up to
14 ms busy), with at most 4 sends in 700-1,100 skipped (a send still encoding when the next is due) and none abandoned. A client receives 22 KB/s at 20 bots and 43 KB/s at 100 (the bots subscribe
to a 3x3 view of their squad's zone; fights add events). The same run without `--player-mode clans` (the fixture is a shared-coop world) seats every bot on the one player faction, whose 27 characters each bot selects: every seat then
singles out 27 characters with their HUD panels, which are built once for all the seats (`World.ForViewers`) and sent once for the faction (the overlay's details, each panel in
parts, the lists element by element). **Observed** (20 and 100 bots, 90 s runs, the figures of the last 50 s, the head before this change and after it run one after the other on one
machine with a load of 5-12; clans in brackets): 20 bots, a client receives 99 KB/s (head: 179; clans: 21), the capture is 0.9 ms (9.5; 1.1), the encode 2.1 ms (7.0; 1.5), the fan-out
1.1 ms (6.6; 0.3); 100 bots, 106 KB/s (head: 91 with 568 of 664 sends skipped; clans: 43), the capture 2.2 ms (74; 3.4), the encode 3.2 ms (32; 3.0), the fan-out 1.9 ms (38; 1.0), 13 sends
skipped of 1,302 and 1 abandoned (head: 568 of 664, 33 abandoned). In a coop world a client's 3x3 view holds all 27 characters, so its zone chunks (about 2.5 KB packed a send of the
probe's 20-seat run) are most of what it is sent beyond the clans' figure; the faction overlay's details are 1.8 KB packed a send (the HUD's changing figures: the stats lines, the
current skill, blood and hunger, the bounties' countdown, the health parts), a seat's own overlay 0.1 KB. The capture's remaining cost is the seats' views, the per-seat inventory grid
and the faction views, mostly the research view each faction rebuilds once a second
(its first build is staggered across ticks on a server world). Events: with the bots asking for sounds, blood, sparks, floaters and notices, 100 bots decoded 328,000 events with 0 frames failed.

**Tests** (**Verified**: each fails when the code it guards is broken). `SnapshotCodecTests` reads the zones, overlays and global stream through a keyframe and through deltas for
two seats across 90 ticks, and `ReplicaEqualityTests` compares each seat's replica with `FullFor` member by member (with the quantisation's tolerances) across a zone change and a
sneaker spotted and not. Switching the masking off (`StealthMasks.IsMasked`) and leaving a unit's changes out of a record's mask fail both; skipping the seat's units in the
replica's composition fails the second.

## Transport and fan-out

**Engine** (not in the original). Code: `Replication/Transport` (links), `Replication/Protocol` (messages, the client end), `Replication/Hub` (the server's hub), `Replication/Bots`.

**Transport** (`IConnection`, `IListener`): a link carries whole messages (at most 8 MiB), reliable and in order, and never blocks a caller: `TrySend` copies the message into a queue
bounded by bytes (`false` when the link is closed or the queue is full), `TryReceive` takes the oldest. `QueuedBytes` and `StalledFor` (how long queued bytes have waited with none taken)
tell a backed-up peer. An empty queue takes any single message, so one larger than the bound can pass. Three implementations: `LoopbackConnection` (in process, two bounded queues, no threads),
`UdpConnection` / `UdpServerListener` ("UDP transport") and `TcpConnection` / `TcpServerListener` (BCL sockets, Nagle off, IPv4 and IPv6; each message is a 4-byte little-endian length and its bytes; a reader task and a writer task per link; the writer
joins the queued messages into one socket write; a reader whose inbound queue is over `MaxInboundBytes` stops reading, so TCP's own flow control slows the sender; a closing link writes what it
holds within `CloseGrace`, then drops the socket). **Verified** (an ad hoc run over loopback TCP): a peer that never reads gets 44 of 200 64 KiB messages queued (the 1 MiB bound), the rest
refused, `StalledFor` grows, and once it reads the queue drains with the byte counts matching; a peer that closes is seen as closed; the loopback queue refuses past its bound.

**Messages** (`HubProtocol`; the first byte is the kind; fields are `WireWriter` values). Client to server: `Hello` (a magic, the protocol version, `CommandWire.SchemaHash`, the player's name: at
most 64 UTF-8 bytes, no control characters, the client's mod manifest hash or null, and its public key; "Identity"), `Proof` (10: the signed challenge), `Command` (`CommandWire.Encode`), `Interest` (a position, three floats), `SeatInterest` (the seat's inputs,
"Replica session"), `Query` (a question with a kind), `Ping` (a token and the client's round trip; "Responsiveness"), `KeepAlive`, `Resync`, `Bye`, from kind 33 the host's: `HostAuth`, `HostRequest`, `AdminAuth` (35) and `AdminLogout` (36; "Host and join"). Server to client: `Welcome` (seat, epoch, tick, `SendRate`), `Frame` (the frame of
"Wire format" and the zone sections, after the kind byte), `Reject` (a reason; the link closes after it), `Reply` (an answer to a `Query`), `Pong` (the ping's token and the world's tick), `Challenge`
(6: 32 random bytes; "Identity"), `ModManifest`
(kind 16: the server's mod manifest, before the `Reject` of a client whose mods differ: "Mod parity"), from kind 33 `HostGrant`, `HostResult`, and `AdminGrant` (35; "Host and join"). The protocol is version 97
(version 4's frames; `Ping`, `Pong`, `ModManifest`, the host's messages, the admin login and a character's `StoredSkills` detail added; `TutorialFacts`
a faction member; the faction member `SeatSelections` and optional move routes; the identity: the hello's name and key, `Challenge`, `Proof`, host and admin proofs, the seats' names, no identity in the seat views; moderation: `Ban`, `Unban`, `Mute`, `Unmute`, `HostBans`; version 13: the chat messages and the seats' property offers; version 14: the war and peace commands and the seats' peace offers).
Version 15 adds the forced camera leash to `WorldRules`. Version 16 adds `SeatView.Starter` for [first-join creation](simulation.md#players).
Version 17 adds the speaker to Local chat deliveries and the admin byte to every one. Version 18 adds mutual war (`WorldRules.MutualWar`, `PeaceOffer.War`,
`MutualWarCommand`, `ReleaseCarriedCommand`, `HostRequestKind.SetMutualWar`). Version 38 sends the speaker with every chat delivery, not only Local. Version 40 publishes
the towns' player shops and their signs (`PlayerShops`, `ShopSigns`, `SetShopSign`). Version 41 adds the faction owning a shop's town
(`PlayerShopListing.TownOwner`). Version 42 adds the floor of a shop sign's spot (`ShopSignSpot.Floor`). Version 44 adds a cooperative joiner's own creation squad
(`SeatView.CreationMembers`): every new player of a shared-faction server after the first gets the start's squad of its own and the character editor on it.
Version 46 adds a player's feedback save (`HostRequestKind.FeedbackSave`; `HostResult.Failed`, `Off`, `TooLarge`; `WorldRules.NoFeedbackSaves`; "Host and join").
Version 52 adds `CharacterSnapshot.AnimationIntent` (`ServerScaling.AnimationProxy`), moves `CharacterSnapshot.Skills` to `SnapshotBucket.Derived`, and allows `MoveRoutes` trailers on any `OrderCommand`.
Version 53 drops `WorldRules.CarryUnstoredOutput`.
Version 53 moves `CharacterSnapshot.FightsPlayer` from the public flags to the faction overlay's (`SnapshotBucket.Faction`).
Version 53 adds a faction's Haul to storage (`WorldSnapshot.HaulReach`, `HaulReachCommand`).
Version 55 adds the server's character and squad limits to `WorldRules` (`CharactersPerPlayer`, `CoopMaxFactionSize`, `CoopMaxSquadSize`, `CoopMaxSquads`).
Version 60 adds a storage's shop stock toggle (`MachineSnapshot.ShopStock`, `SetStorageShopStock` 247).
Version 63 adds per-job Haul to storage reach (`PermaJob.HaulReach`, `SetJobHaulReach` 251).
Version 64 adds coalitions, N-to-N wars, four-tier access, coalition chat, live ally/coalition map pins, and tactical pings.
Version 65 adds display-only mod clip drawn poses (`CharacterSnapshot.DrawnPose`).
Version 66 adds `WorldRules.CarryUnstoredOutput` back.
Version 67 adds a coalition's sent invitations (`SeatView.CoalitionInvitesSent`) and `CoalitionWithdrawInviteCommand` (271).
Version 68 adds the seat flag of a boss kept from assassination (`CharacterSnapshot.BossImmune`).
Version 72 adds host save import (`HostRequestKind.Import`).
Version 73 moves the last prospecting result (`WorldSnapshot.Prospected`) from the faction overlay to the ordering seat's, and adds `ProspectReport.Seat` and the order bit `CharacterOrders.AllJobsOff`.
Version 74 adds the host's tick time to the clock (`ClockMode.TickMs`).
Version 77 adds moderators' warnings (`HostRequestKind.Warn`, `QueryKind.HostWarnings`, `ServerMessage.Warning` 11, `ClientMessage.WarningSeen` 13; "Moderation").
Version 78 adds the Thieves Guild membership byte after the `FactionInfo` answer's lists.
Version 79 adds the host's Item rotation setting (`WorldRules.RotateItems`).
Version 80 adds the server's equipment dye mode (`WorldRules.DyeAllGear`).
Version 82 carries the host's Advanced combat speed setting (`WorldRules.KeepGroupSpeedInCombat`).
Version 83 adds faction ownership recovery (`HostRequestKind.RecoverOwnership`, host command 281).
Version 86 adds the [admin pause shortcut](dedicated-server.md#server-config) setting (`WorldRules.AdminPauseKey`).
Version 87 adds `SquadView.JoinedWithSeats` for the [clan leave picker](simulation.md#players). Only seat numbers travel, zero for
unclaimed characters and -1 for a member without a seat. The list is null for a squad without claims. `SeatView.DepartedJoined` counts the viewer's
departed characters that will also return.
Version 88 adds `BaseBulgeCount` and `HideableBulges` to character appearances so the editor can hide selected simulation layers.
Version 91 sends [block sounds and sparks](#derived-effects-replica) to replicas.
Version 92 adds `CharacterSnapshot.TradesWithoutTalk`.
Version 93 adds `ServerMessage.ServerRules` and `ClientMessage.RulesAccepted`.
Version 94 adds per-outpost ally build access (`OutpostSnapshot.AllyBuildAccess`, `BuildingSnapshot.Town`, `SetTownAllyBuildAccess` 286).
Version 97 adds `SetMapOrigin` (command 289), `WorldSnapshot` map origin fields (`MapOrigin`, `MapOriginShiftSeq`, `MapOriginCameraOffset`),
`BuildingSnapshot.Hibernated`, and `MapKind.Clear` replication for streaming and floating-origin mods.
Version 127 adds the server's [world settings](#world-settings) (`ServerMessage.WorldSettings` 15, `HostRequestKind.WorldSettings` 16).
Version 128 drops `SeatView.CharactersStayOnLeave` (protocol 96) and adds `WorldRules.LogoutSeconds`: the client works out
[the leave warning](simulation.md#server-scaling) itself.
Version 129 adds the [Clans raid size rule](#server-rules) to `WorldRules`.
Version 130 adds `FactionPropertyEntry.UpkeepValue` for the [daily upkeep breakdown](simulation.md#property-upkeep).
Version 133 sends the server's [daily outpost prices](simulation.md#property-upkeep) in `WorldRules.OutpostUpkeep`.
Version 135 adds `ServerMessage.QueueStatus` (kind 17: 1-based position, total queued, `QueueReason`) for the server's login queue.
Version 136 adds `DebugClearItems` for admin removal of dropped ground items.
Version 137 adds `ChatItemLink` payloads on chat messages (`ChatLine.Items`) and `HeldItemView.Tooltip`.
Version 138 adds [chat translation](#chat-translation): `ChatLine.Id`, `ChatLine.MayTranslate`, `ClientMessage.ChatTranslation` (17),
`ServerMessage.ChatTranslated` (18) and `ChatServerFlags.Translation`.
The version is the hello's first field after the magic, so a hub reads it from a hello of any version and rejects another with which side is older ("the game is older than the server's
(protocol 11, the server's 12): update the game to the server's version"). A hello of another schema, or with no valid name, or (where the hub checks mods) with another mod hash, or with
no key, is rejected. The frame header's flags byte (`FrameFlags`) has one bit, `Reset`: the frame is made of
keyframes for a client that holds no baseline (its first, after a resync, after a
world load); `ReplicaLink` drops frames after one it could not apply until the next `Reset` frame.

**Joining** (`SeatJoiner`, on the tick thread in `ReplicationHub.Frame`). A proven non-host, non-admin connection enters `ClientPhase.Queued` when
`HubSettings.JoinRate` (`--join-rate`, default 6/s on dedicated servers) or `HubSettings.MaxQueue` (`--max-queue`, default 500 on dedicated servers
and player-hosted servers with `MaxPlayers > 0`) is above 0. Remembered admins and the host bypass the login queue and `HubSettings.MaxPlayers`; a queued client that proves `AdminAuth` is admitted immediately on the next step without consuming the join-rate slot. Queued clients are admitted in FIFO order at the configured rate (capped at 2/s while `ServerWorkload` is over budget, slowshift or
`ReduceBackgroundWork` is active) while capacity allows, receiving periodic `ServerMessage.QueueStatus` updates (holding `JoinTimeout` and the
client's 60 s wait while keep-alives keep the link open). If `Admit` finds the server full while `MaxQueue > 0` and queue space remains, the client is returned to `ClientPhase.Queued` rather than rejected. On the client, waiting in a login queue or receiving a `"the server is full"` or `"the login queue is full"` refusal (too many players logging in at once, with or without a player limit) opens the join queue UI (`MeitouJoinQueueWindow` in Meitou UI, a live message box in Faithful UI) with position/retry countdown, elapsed time and Cancel; interactive startup `--connect` / invite joins hand off to the title screen when full, queued or refused for the server's password instead of failing with an error box. Once admitted, a proven connection resolves its saved member ("Identity"). A remote seat (1 and up) that holds the member
is reused on reconnect, closing the old connection and taking the new name. After the [dedicated name check](#identity), remaining clashes with a
connected player (case variants, and exact matches in player-hosted games) are numbered,
"Name (2)" and so on, for as long as the player stays connected (engine choice, `SeatJoiner.FreeName`, #4672): whispers, channel invites, ignores and the
server's console find a player by the name shown. A guest cannot replace a connected host. Otherwise the hub enqueues the host's own `SeatJoinCommand` with that
`PlayerId` and `PlayerName` (clan id a free `clan_<n>`, clan name the name cut to 32 characters, the start the game was begun with) as seat 0 (docs/simulation.md "Players": in `SharedCoop` the seat plays the player faction, in `FreeClans` a clan is founded and started for it), and seats the client once the roster has it,
except that the host's connection ("Host and join") on a world loaded from a save names the player faction as its clan id, so in `FreeClans` too the host plays the save's own party
as it stands, with no creation (a binding from an earlier session still wins);
replying with the `Welcome`. A client not seated within `JoinTimeout` (15 s outside recovery) of its proof is rejected. With a positive
[player limit](dedicated-server.md#server-config) (`HubSettings.MaxPlayers`), a client other than the host or an admin is rejected
("the server is full") when that many other players (members seated, waiting for recovery or with a seat requested) are already in, its own identity left out: a reconnect
takes its seat back while its dropped connection still holds it, and two new players in one pump cannot both take the last place. The replica shows the refusal and does not
retry. With a player limit the hub caps all connections at that limit plus the queue limit and 16 handshake slots.
With no player limit the hub allows up to 200 unseated connections plus the queue limit and 16 handshake slots.
UDP and Steam omit their total connection caps in that mode.
TCP, UDP and Steam each hold at most 128 pending accepts. Each hub pump takes at most 128. Message queues hold at most
8,192 messages even when empty messages cost no byte budget. TCP starts a reader only when accepted by the hub and gives
a partially received message 60 seconds to finish. Steam allows 16 MiB of queued incoming messages and, on capped servers, at most 716 links.
`HubSettings.Mode` (`--player-mode`) puts the roster in a mode before the first join while the host holds
the only seat. A new world (a load, a new game) keeps every connection and sends each client back to joining with its join timeout restarted (`HubClient.JoiningSince`; the
timeout counts from the proof otherwise, which for a long-lived client has long passed): the identity finds the faction it is bound to in the loaded save's `meitou-factions` sidecar (the
bound faction as it stands, its active squad's leader selected: `SquadManagement.SelectLeader`; in a faction with other members, a squad holding a living character of the
member's own first, else the first it may control), an identity with no binding joins as a new seat as on a first join, a new `Welcome` follows (the seat numbers are
given again in the order the hellos are taken) and the epoch of the next send starts the replica over. The world a server loads is not paused (`PauseOnLoad` is a single player's setting): the
clock is the players'. A paused server seats a joiner too: the paused interface step applies the host's session commands (`SeatJoinCommand`, `PlayerModeCommand`,
`TreatyCommand`; `PopulationSystem.ApplySessionCommands`, none of the population's other inputs). **Verified** (2026-12, `--server --listen --player-mode clans` on the fixture mid-game save, replicas `alice`, `bob`, later `carol`, driven through their
channels): alice founds a clan, `quicksave`, `quickload` on the server: every client stays, alice and bob are seated on the factions they were bound to (Foxes and bob's clan, each with its leader selected,
the replicas' `state` shows them), carol, bound in no save, joins a new clan; a replica restarted after the load gets its seat again; a quicksave with replicas connected disturbs none (0 frames dropped).

**Inbound.** The hub takes at most `MaxMessagesPerPump` (64) messages per client in each loop frame. A command is read with the connection's seat (`CommandWire.TryDecode`, never the payload's), passed
through `CommandGate.Admit` and enqueued in the world's queue; an interest message sets `PlayerSeat.ViewPosition` (finite, within the world's size); a client that sends `MaxBadMessages` (16)
unreadable messages, nothing for `IdleTimeout` (60 s), or whose queued bytes stall for `StallTimeout` (20 s) is dropped. **Disconnect:** the seat stays; the hub sets `PlayerSeat.Away`
and clears its `ViewPosition` unless another connection holds the seat. A faction whose seats are all away (or that has none) goes to sleep like an unplayed one
(`OfflineSleepers`, `PlayerRoster.PresentSeatsOf`), and a reconnect clears `Away`, which wakes it at the next population check.

**Send** (`HubSender`, `FanOut`). The host calls `ReplicationHub.Frame(world)` once per loop frame after the world's ticks, on the thread that ticks the world. The hub sends
at most once per new published tick, targeting `ServerScaling.SendRate` updates per real second (default 15, `--send-rate`) independently of game speed.
`HubSender` uses monotonic deadlines, carries fractional lateness into the next interval and drops missed intervals after a stall.
It starts the schedule up to half a tick early to tolerate scheduler jitter around a tick boundary.
With [adaptive sending](dedicated-server.md#server-config), `SendCadence` measures tick progress over intervals of at least one real second.
**Observed** in `SendCadence`. A dedicated loop estimates full-rate work per step from measured work plus the mean publish and capture
cost for each skipped tick. It reserves a third of that mean, capped at 6.67 ms. At 66.67 ms including reserve it skips every third tick
following a send if that would lower the configured rate. Three consecutive samples at or below 60 ms restore normal sends.
Without loop timings the threshold is below 15 actual ticks per second.
A frame covering multiple ticks needs no extra skip. Pauses, loading holds, an empty hub and world changes reset the measurement.
A manually stepped world without a host clock uses simulation seconds. Under [sustained load](simulation.md#server-scaling) the dedicated host
services the hub after each 1x tick. For a due send the hub takes the capture of the publish on the tick thread
(`ReplicationCapture.Take`, "Capture and encode" below; the seats in play only) and hands its encode and fan-out to a worker as one job; a send that falls due while the last job still runs is
skipped (the next send is made against the last one that was). The tick thread takes the finished send over at its next frame (`HubSender.Collect`), so the hub's `Epoch` and the last send it
resends are the last finished one's.
The collector's streams are set here too: `HubSender` sets `WorldEventCollector.Wanted` to the or of the active clients' `WantedStreams` (their seat interest messages; none with no client), and after a send's capture
`Seal()`s the collector's events (on the tick thread, once per send made, not for a resend) and hands them to the fan-out; `ReplicationHub.Frame` makes the world's collector when it has none
(a load makes a new world) and sets its `Assets` from `ReplicationHub.SoundAssets` (the game gives it `Meitou.Modding.ModSoundAssets` over the loaded code mods).
A worker (`FanOutThreads`, 1 to 4 threads) builds each client's frame from the send's segments and queues it:
- **Global**: its keyframe the first frame, its delta (when not empty) after. **Faction** and **seat** overlays: a keyframe when the client holds none of that faction or seat, else the delta when not empty.
- **Zones** (except [player buildings](#zone-chunks-and-overlays)): the zones in the 3 x 3 block round the seat's `ViewPosition` (its first character until it sends one) and the 3 x 3 block round each zone one of its faction's squad members stands in
  (`ReplicationSend.OwnZones`, made at the encode from the faction's `PlayerSquads`; a squad sent elsewhere stays in the replica's snapshot) that the send lists: a keyframe for a zone the client does not hold, a delta (when not
  empty) for one it does, and a `ZoneLeave` for one it holds that left the block or that the send no longer lists. Zone keys are `ZoneKeys` (X in the high 16 bits, Y in the low 16, signed).
- **Events**: when the client's `WantedStreams` is not empty, an `Events` segment (key 0) of `WorldEventSend.Segment(EventViewer)` for each send since its last frame (`HubClient.HeldEvents`)
  when it is not empty (the zones it sees, as below).
- **Packing**: keyframes and deltas go through `SegmentPacking` (see "Frame"); the events are not packed.
- **Deltas**: every delta is made from the last send the client was sent (`HubClient.Base`): this send's own when that is the send it was encoded after, else one made from the older send
  (see "Streams"). A send the client is not sent so breaks nothing ([Pacing](#pacing)).
- **Restart**: a frame that restarts every stream (the first, after a `Resync` message, a refused `TrySend`, a new faction, a last send of another epoch, or the pacing's last resort) sends every
  held zone still wanted whole again, the global part and the overlays too, the others leave, and carries `Reset`. It waits until the queue has drained to a quarter of `MaxQueuedBytes`. While the
  world's tick has not moved (paused), the clients that lack the last send get it: as keyframes when they need a restart, as deltas when the pacing held them.
  A client seated after that send waits for the next.
The send must not touch the world once `Encode` returns: its lazy keyframes are built by the workers while the world ticks on, and `Resend` asks an older send again.

**Observed** in `MemberEncoder`, `CharSetEncoder` and `StreamState`. Unchanged member columns and character blocks can span sends.
Changing an entry first copies its shared array. Keyframes and deltas write their sections into scratch storage and keep the finished bytes.

**Capture and encode** (**Engine**; `ReplicationCapture`, `ReplicationSend.Encode(capture, previous, newEpoch, parallelFor)`). What the tick thread does for a send is its capture: the
`ReplicationParts` of the last publish with the public machines, their sites and zones frozen, the parts of the factions and seats in play,
seat membership and the watcher lists for sneakers. The encoder builds the visibility index and groups seat details by faction. The world's workers fill the characters the seats
and factions single out ([Per-seat publish](#per-seat-publish)). The encoder groups published characters by zone on demand and calculates each faction's
visible sneakers, details and nearby zones from captured data. It reads no live world state for these calculations. All the zone, spatial, global and overlay streams, their deltas against the send before and the tables are made from the capture by the job on a worker, through the thread pool on at most
`HubSettings.EncodeThreads` threads (default half the processors, 1 to 8), the hub's own (`meitou-send`, shared with the fan-out) and not the thread pool's, beside the next ticks. What the encode reads that a tick changes is the snapshot ring's character objects: a buffer of the ring
is refilled by the fourth publish after its own (docs/simulation.md "Snapshots"), while `World.PublishSerial` still counts the third, so the job checks `ReplicationCapture.IsIntact` (the counter at
most 2 past the capture's) before it starts and after its last read, and abandons the send otherwise (`HubStats.Abandoned`; the next send is made against the last good one and carries the abandoned send's events too: `WorldEventCollector.Reopen`
rewinds the seal, within the log's 1024 ticks). The capture holds its faction and seat parts, including the ring-backed seat copies.
The lists the snapshot's world members hold are replaced when
they change, never changed in place, as the render thread's reading of the same snapshot needs. One job is in flight at a time (capture to fan-out): the encode shares the string and clip tables and
the streams' state with the send before. `ReplicationSend.Encode(world, previous, seats, newEpoch)` is the capture and the encode on the calling thread (the world's workers share the encode);
the tests and the probe use it, so they run the hub's code. **Observed** (a local probe: capture on the tick thread after every second tick, the encode on another thread while the next ticks
run, seats changing their pointed, inspected and selected characters, 8 replicas compared with `FullFor` taken at the capture; 20 and 100 seats, 200 ticks): 736 and 744 comparisons, 0 mismatches,
one send abandoned in each run.
**Verified** (a headless world loaded from a mid-game save, an in-process client): a disconnect set `Away` and cleared the view and a reconnect with the same player id got the same seat; a second
player got seat 2; a command of its own faction went through the gate and a `DebugSpawn` was refused.

**Stats** (`HubStats`): the capture's time on the tick thread, the encode's wall time on its worker, the fan-out's wall and work (frame building summed over the threads), and the pump's time on the tick thread; sends, skipped sends, abandoned sends, frames, held frames (the pacing), dropped frames (a forced restart), each
client's stride (`strides 3/1/1`, slowest first); commands taken and refused; the event bytes queued and the largest frame queued since the last line (a client's first frame); for each client its
seat, KB/s the socket took, queued bytes, restarts and stride. The game logs one line every 10 s with the world's tick time.

**Bots** (`BotClient`, `BotSwarm`; `--connect <host:port> --bots <n>`): n links in one process, no world; each decodes frames with `ReplicaAssembler`, looks at its first character (an interest message
when it moved over 400 units), asks for the sounds, blood, sparks, floaters and notices streams (a seat interest message) once seated and counts the events it decodes (`EventsSeen`), and every few seconds (`--bot-order`, default 6) selects its characters and orders them to a random place 80 to 500 units from the first. Bots are named `bot-0000`
and on. Each link has a key of its own, so a restarted run takes new seats. Bots confirm character creation, rotating through the
offered spawn towns. The [local server benchmark](server-bench.md) waits for every bot to send a movement order. A bot needs the game data (the records frames name), so the install and its mods load.

### Pacing

**Engine** (`SendPacer`, `QueueDelay`, `FanOut.MayServe`). A client whose link carries less than the stream is sent a frame of every 2nd, 3rd, ... send (its stride, at most 6), its deltas made
from the last send it got, instead of having its frames dropped and the whole view sent again. **Observed** 2026-12-11 (the playtest's `hub` lines, UDP): 3 clients took 240-375 KB/s each, frames
up to 390 KB, 8,962 of 103,907 frames dropped; a player at about 400 ms saw characters for about a second, then gone, over and over. UDP's reliable window of 64 datagrams carries about
64 x 1.4 KB per round trip, about 220 KB/s at 400 ms.

Why a delta from the client's last send (figures from "Sizes and cost", not measured for this choice): a keyframe is about 3.9 KB a character against a delta's 42 bytes, so keyframes for the
streams that changed (every zone with a moving character) come close to the 390 KB whole view each time; merging the skipped sends' deltas gives the same bytes as a delta from the last send but
needs a merge for character sets, element lists and the tables. A delta from the last send carries each changed unit once, however many sends it spans.

- **Signal** (`QueueDelay`): the queue's bytes over the rate the other end acknowledges (`IConnection.BytesSent`, averaged over
  1 s, at least 4 KB/s), averaged over 0.5 s. A healthy link shows a delay of its own (UDP holds a round trip of bytes in flight, TCP next to none): the least delay of the last 5-10 s, at most the
  client's round trip (`HubClient.PingMs`) when it reports one. The excess over it is the signal.
- **Pace**: at its stride's send, a client whose queue is over 32 KB and whose excess is over 0.2 s is held (no frame, its events kept) and its stride goes up by one, at most once per link delay +
  0.25 s. After the excess has stayed under 0.08 s (or the queue under 32 KB) for 2 s, its stride goes down by one; a step down taken back within twice that wait doubles the wait (up to 32 s,
  back to 2 s after 32 s without a step up). The stride is kept across a restart. A queue over `MaxQueuedBytes` (256 KiB) is held too. While the world stands, a
  held client is sent the last send when its queue is not backed up (`Stopped`: paused, or held while zones load).
- **Last resort**: a client held for `MaxHeld` (5 s) and more than 6 sends restarts from keyframes once its queue has drained to a quarter of `MaxQueuedBytes`, which lets go of the old send (each holds its streams'
  bytes, let go at once); a `TrySend` that refuses restarts too. Both count as dropped frames.
- **Behind a large frame**: while the last frame over a quarter of `MaxQueuedBytes` (the whole view, zones newly in range, the changes of a long wait) is on its way (`HubClient.LargeFrameQueued`
  over 0) the client is sent frames at its stride only until 32 KB wait behind it, the next frame then carrying the rest as one delta. A message counts as taken only when all of it is, so until
  then neither the stride nor the last resort's 5 s apply (`SendPacer.TakeSendBehindLarge`): a view that takes longer than that on a slow link would be sent again for ever.
- **Replica**: frames come further apart, so `ReplicaTimeline.Interval` rises at once to a longer gap and falls back by a tenth a frame ("Responsiveness").

## UDP transport

**Engine** (LiteNetLib 2.1.5, MIT, [THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md)). Code: `Replication/Transport` (`UdpConnection`, `UdpServerListener`, `UdpHost`, `UdpOptions`, `ByteBudget`, `Transports`). The default
link of `--listen` and `--connect`; `--transport tcp` keeps the TCP one ([launch options](launch-options.md)). A server listens on one kind; `Transports.Listen` and `Transports.ConnectAsync` map a
`TransportKind` (`Udp`, `Tcp`) to the links, and `TransportAddress.TryParse` reads `host:port` (the `--transport` kind), `udp://host:port` and `tcp://host:port`.

**Binding.** A listener binds every address unless `--listen-bind` names one (`Transports.SpecificBind`: `0.0.0.0` and `::` are every address,
an IPv4-mapped one its IPv4 address); the listening line then shows it (`udp:127.0.0.1:27015`). TCP binds that address alone; UDP takes only an
IPv4 one and leaves IPv6 closed (`UdpHost.Listen`: the library always opens an IPv4 socket and keeps a failed IPv6 bind silent). A UDP client of a
server on this machine (`127.0.0.1`, `::1`) binds that loopback address, any other client every address.

**Channel.** Every message (hello, frames, commands, interest, queries, replies, keep-alives) is one send on channel 0, `DeliveryMethod.ReliableOrdered`, so the delta scheme of "Zone chunks and overlays" gets what
it assumes: no message lost, none repeated, in the order sent. The library cuts a message larger than the path's MTU into fragments and joins them (up to 8 MiB: `MaxFragmentsCount` is set from the smallest
MTU); small messages sent together share a datagram. A message that arrives on another channel or method is ignored. The reliable window is 64 datagrams (a constant of the library), so a link carries at
most about 64 x MTU per round trip plus `UpdateInterval` (**Observed**: 7.5 MB/s on loopback); a client's steady 20 KB/s is far under it.

**Bounds.** `TrySend` hands the message to the library at once and counts its bytes in a `ByteBudget`; the library's delivery event (the peer acknowledged the message) releases them. `QueuedBytes` is so what was sent and not yet
acknowledged, bounded by `MaxOutboundBytes` (`IConnection.DefaultOutboundBytes`, the same on TCP and Steam: 1 MiB beside a message of the largest size, 8 MiB, so a whole view in the queue never has the frame after it refused); the hub's pacing reads it as it reads TCP's queue. A client that stops
acknowledging for `DisconnectTimeout` (10 s) is disconnected before its queue reaches `MaxQueuedBytes` at a steady 20 KB/s (the TCP link waits for the hub's `StallTimeout`, 20 s). `StalledFor` is the time since the last
acknowledged message or datagram left the queue while bytes are held, `BytesSent` the acknowledged bytes. UDP has no flow control to slow the peer, so a connection whose received messages wait over `MaxInboundBytes` (16 MiB) or that gets one over 8 MiB
closes. `ByteBudget` is also the count of `MessageQueue` (the TCP and loopback queues).

**Lifecycle.** A request carries the key `Meitou.Replication` (another program is refused) and is refused over `MaxConnections` when above 0.
Capped servers raise the default of 716 to fit the configured seats, queue and 16 handshake slots when needed (up to 1,016).
`UdpConnection.ConnectAsync` tries for `ConnectTimeout` (5 s) and throws
`TimeoutException` (no answer), `IOException` (refused) or `SocketException` (unknown name); `Transports.IsConnectFailure` names these. The library pings every `PingInterval` (1 s) and drops a peer silent for
`DisconnectTimeout` (10 s): `CloseReason` "timed out" (the hub's own `IdleTimeout`, 60 s, counts messages, and the replica's keep-alive every 5 s feeds it). `Close(reason)` stops sends, waits up to `CloseGrace` (2 s)
for what is queued to be acknowledged (a `Reject` reaches its client), then disconnects with the reason (64 characters at most), which the other end's `CloseReason` is. `IConnection.ClosedByPeer` says the other end
closed on purpose: UDP the library's `RemoteConnectionClose` (a timeout is not), TCP the end of the stream (an error is not), Steam the state "closed by the peer" (4,
not "problem detected locally", 5). A client's manager runs 0.7 s past
the end of its link, so a lost disconnect datagram is repeated. MTU: a link starts at 1024 bytes and probes up to 1432 (`MtuDiscovery`). Each manager has the library's receive thread and logic thread
(`UpdateInterval` 10 ms); events are raised on them, and the handlers only use thread-safe state. A listener is one manager on one port for IPv4 and IPv6. Datagrams not acknowledged within
`ResendRttMultiplier` (1.0, the library's own 2.1) round trips after 25 ms are sent again.

**Reconnect.** The hub does not know the link: a connection proving an identity that holds a seat takes the seat and closes the other connection on it, as for TCP. A client that vanished without a disconnect
datagram (killed, cable pulled) is dropped by the timeout after 10 s, its seat stays `Away`, and a reconnect, from a new port, takes the seat.

**Verified** (a test of two endpoints on 127.0.0.1, ephemeral port, removed since for waiting on wall-clock timeouts): a hello, 40 commands, frames of 60 B to 600 KB (1431, 1432, 1433 and 5000 B among them, across the MTU) arrive whole and in order both ways; a
client that sends a message and closes is seen closed by the server with its reason after the message; a server that closes is seen closed by the client with its reason; through a `ReplicationHub` on a UDP
listener over the synthetic server world, a client that dropped and said hello again as the same id gets the seat it had and another id gets another. Breaking the code made it fail: a received message cut short,
the close without waiting for acknowledgement, the close reason left out. **Verified** (ad hoc test over a hub on a UDP listener with mod parity on): a hello with a wrong mods hash is answered with the server's `ModManifest` (about 40 KB, many datagrams) and then the `Reject`, both read by the client in
that order before the link closes. **Verified** (ad hoc, two processes over loopback): a sender of 64 KiB messages to a client process stopped for 6 s (`SIGSTOP`) is
refused at 1 MiB queued while `StalledFor` grows to 5.1 s, and after `SIGCONT` it drains and carries on (the receiver's count of messages resumes).

**Observed** (2026-12-11, Release build, `--server --no-gpu --low-end --texture-quality 4 --listen --player-mode clans` on the mid-game fixture save and `--connect --bots 20` on the same machine, other games running
on it, so figures vary by about 15%): per client the hub counts 19 to 23 KB/s over either link; the bots apply 288 frames/s over UDP and 256 over TCP (of 300) with none failed; the worst gap between two frames of a bot, a
median over 5 s windows of the worst of 20, is 136 ms over UDP and 167 ms over TCP (the frame interval is 66 ms and a bot looks every 33 ms). The library's two threads took 0.4% and 0.4% of a core for 20 clients on the server and 2.7% for the 20 managers of the bot process (30 s; TCP's socket work runs on the thread pool with the
encode, so it cannot be told apart, and the whole server process varied between 101% and 184% of a core from run to run with other games on the machine). The server's
manager counted 424 KB/s sent in 390 datagrams/s (1.1 KB each) and 4.3 KB/s received in 345 datagrams/s (acknowledgements): the datagrams' own overhead is within the spread of the hub's message figure. With
`tc netem` on the loopback device inside an unprivileged user and network namespace (`unshare -rn`; the same server and bots, delay each way), the same figure of the gap is:

| netem | UDP | TCP |
| --- | --- | --- |
| none | 136 ms | 167 ms |
| delay 20 ms, jitter 3 ms | 133 ms | 168 ms |
| delay 50 ms, jitter 5 ms, loss 1% | 262 ms | 332 ms |
| delay 50 ms, jitter 5 ms, loss 5% | 792 ms | 532 ms |

Every run kept 256 to 297 frames/s with no failed frame, no closed link and no dropped send. A lost datagram holds back the ordered stream until it is sent again; with the library's own 2.1 round trips the
1% and 5% rows were 767 and 1326 ms (1.3: 529 and 1064 ms; 1.0 in two runs: 262 to 427 and 792 to 827 ms), hence the default of 1.0. A killed bot process (`kill -9`, no disconnect datagram): the hub's next log line, 19 s later, showed 0 clients (the 10 s timeout plus the log's 10 s step), and the 20 bots started again took the
20 seats they had.

## Animations on a replica

**Engine.** With `ServerScaling.AnimationProxy` (on by default; `--animation-proxy off` disables it), a `--server` runs only gameplay-coupled animation steps (`DrawYaw` for `SightMap`, `Strafing` for fight footwork, relocating root motion, `HoldsStill` and posture end timers `FinishStandUp`/`FinishCrouch`/`FinishBedExit`) and publishes compact `CharacterSnapshot.AnimationIntent` (`Public`) with `Animations` empty. `ReplicaAnimations` (`ReplicaSession.Animations`) runs `AnimationSystem.StepRemote` locally per character before `ReplicaRagdolls` and `ReplicaDerivedEvents`, populating `Animations` from the snapshot and intent.
A humanoid get-up sets intent bit 14 and uses the inactive technique's progress field for clip seconds (negative during ragdoll blending).
The replica follows that clock even if the entire knockout fell between snapshots (#3083).

## Ragdolls on a replica

**Engine.** A `--server` simulates a whole-body ragdoll as its root alone ([simulation](simulation.md#ragdolls), "Server root proxy": gravity, ground, buildings,
water, carriers' decks; limbs and carried bodies not at all), so no `Ragdoll` bone pose is ever sent (`CharacterSnapshot.Ragdoll` is null on a proxy server; a
server with `--ragdoll-proxy off` still sends the poses, which the replica replaces by its own). The replica draws an articulated ragdoll from what the snapshots say.
Code: `Meitou.Simulation.Replication.ReplicaRagdolls` (`ReplicaSession.Ragdolls`), `Ragdolls/RagdollRemote`, `Ragdolls/RagdollView`, a shadow region in `RagdollSystem`.

- **Knockdown event** (`RagdollView`, the Public member `CharacterSnapshot.RagdollInfo`): the parts the character wants as a ragdoll (`RagdollPart`, as the
  server's `RagdollSystem` decides them, with the proxy's whole-body parts) and, per knockdown, a serial that rises once for each (`CombatSystem.Knockdown`),
  the blow's velocity, its push and the bone struck. Null for a character never knocked down with no ragdoll. It is one generic unit in `PublicUnits` after `Ragdoll`
  (the only change to the encoder: a `CharacterUnit.Reference("RagdollInfo", ...)` line; the wire format, the codec and the other units are unchanged).
- **The runner**: `ReplicaRagdolls.Take(current, previous, eye)` is called by the session's frame pipeline (`ReplicaSession.WithRagdolls`: the pair shown is the
  last shown frame and the newest with bones set on copies of the characters whose ragdoll runs; the snapshots themselves are never changed). It keeps a
  small shadow `World` (no systems but one `RagdollSystem`, the replica's ground and building collision, the replica's rigs and advanced-ragdoll option) with a shadow
  character for each one that wants parts or still blends out of a ragdoll, and runs it the game time the server made since the last frame, in ticks of 1/30 s whatever the server's tick length (at most 12 times the game speed: 0.4 s). A shadow
  gets the frame's parts, position, drawn yaw, held animation layers, carried-by and `Carry` attach, animal scale, death (the tone) and swimming from the character's
  snapshot (`CharacterCold.Remote`): the limbs' dangle and a carried body's swing run here with the same rules as a single player's.
- **A knockdown seen** starts the articulated ragdoll from where and in the animation the character stood in the frame before, with the blow's speed and bone (a
  `RagdollBlow` from the `RagdollView`); a character first seen down (a late joiner, a character entering the view) starts with its root at the server's position and
  the animation's pose and settles in place (`StartAtRoot`). That pose is the standing one it went down in, so over a building's floor it is moved up until no
  body is under the floor (`AtRoot`): floors hold from both sides, and the legs stayed under them. The tether does not pull it down that height (`Ragdoll.Lift`): a
  Beak Thing's or a garru's root starts more than the slack over the server's, and the pull put its legs through the floor.
- **Tether** (`RagdollSystem.TetherSlack` 10 units = 1 m, `TetherPull` 0.25, at most 8 units a tick): the body is not driven to the server's root; only when its root is more
  than the slack from the server's position, every body moves a quarter of the excess towards it each tick (also while frozen), speeds kept, so the body slides in. The
  model is drawn at the server's position with the bones placed relative to it (`RemotePlacement`), so what the player sees of the body's offset is the pose, and the
  position the interface uses (selection, names) is the server's. A click tests the drawn body: its bounding sphere is about the ragdoll's root (`CharacterRenderer.AroundRagdoll`),
  as one about the server's position missed a corpse 29 units under it (#3657). A whole body's position follows the root locally only in the shadow; carried and limb ragdolls are never
  tethered (the carrier's and the animation's). The get-up is the server's (`Parts` back to `None`); the shadow blends out and goes.
- **Cut off** (`RagdollSystem.CutOff`; #3604): the local body can fall where the server's does not, past the edge of an upper floor, and the tether then pressed it
  against the floor's underside for ever, out of sight from above. A body kept from the server's position for 1 s by building collision (past the slack: anything
  solid between the two roots; within it: a floor over a root more than 3 units lower) starts again at the server's position as one first seen down, at most 3
  times a knockdown (engine choices).
- **`ragdoll-dump`** on a replica prints the local ragdoll's root against the server's position and its bodies (`ReplicaRagdolls.Describe`).

**Observed** (a Release probe, a server world with the proxy and `ReplicaRagdolls` taking each second tick's snapshot, 12 dust bandits knocked down at blows of 0 to 100 units/s;
a mid-game save's ground): the largest distance between the local root and the server's position while falling 9.5-18.3 units (10-14 at blows up to 50 units/s, 18 at 100), and
at rest 3.3-8.6 units; a client joining after the fall started 12 bodies at the roots and had them settled within 3.3-8.6 units, in 2 s, with the bones set on all 12;
`Take` cost 2.1 ms a frame over the 10 s with 12 ragdolls, the shadow world's own ragdoll step included.
**Verified** (`--server --no-gpu --listen` on a copy of the fixture mid-game save; replica `--connect --headless --low-end --texture-quality 4`, both systemd user units, driven through the
control channel): hostile bandits spawned next to the squad and fought; each downed bandit's server proxy froze at 2.17 s of age (`ragdoll-dump` on the server: `proxy frozen True`,
the position on the ground) while the replica's `ragdoll-dump` showed an articulated ragdoll (13 bodies) for it with a root error of 3.5-10 units, and the headless
picture showed the bodies lying drawn with their limbs articulated at the server's places; an `explode` threw them 60-80 units, each proxy thawed, flew, froze again, and the replica's bodies
followed (root error 10.0, the slack, at the end of the pull).
**Bandwidth and cost saved** (probe, 60 dust bandits knocked down at once, the encoder's sends every second tick over 300 ticks): the bytes of the sends 3,634 -> 2,014 KB, the first
40 sends 2,134 -> 550 KB, the largest send 89 -> 37 KB, no character with bones in any send (8,914 character-sends carried bones before); the server's ticks with a ragdoll moving
141 -> 65 and the ragdoll step per active tick 2.9 -> 0.14 ms ([simulation](simulation.md#ragdolls)). `CharacterSnapshot.RagdollInfo` is Public.

## Steam

**Engine** (not in the original). Code: `src/Meitou.Game/Host/Steamworks/` (the connection to the Steam client, the peer-to-peer transport, lobbies, Rich Presence),
`src/Meitou.Core/Steam/SteamClientFile.cs`, `src/Meitou.Core/Join/` (join targets and their parsers), `launcher/Meitou.Launcher/JoinLinkHandler.cs`.

**Finding the networking API** (`SteamClientFile`, `SteamRuntime`). **Verified** (`strings` on Kenshi 1.0.68's `steam_api64.dll`): it exports lobby, Rich Presence and callback
functions but nothing of `ISteamNetworkingSockets` (2016). **Verified** (`nm -D` on the Linux client's `steamclient.so`): the Steam client's own library exports no flat `SteamAPI_*`
functions; it exports `CreateInterface` and the `Steam_*` pipe calls, and holds every interface version (`SteamNetworkingSockets` 002-013, `SteamMatchMaking`, `SteamFriends` 001-018, ...).
Meitou ships none of it: `SteamRuntime` loads the client library from the user's Steam folder (`GameInstall.SteamFolders`: `steamclient64.dll` on Windows, `linux64/steamclient.so` on
Linux, `Steam.AppBundle/Steam/Contents/MacOS/steamclient.dylib` on macOS, beside the client's `steam_osx`; `MEITOU_STEAM_CLIENT_PATH` names a file or Steam folder by hand), calls `CreateInterface("SteamClient023")` (022, 021 as fallbacks), makes a pipe and the global user
(`CreateSteamPipe`, `ConnectToGlobalUser`) as `SteamAPI_Init` does, and asks `ISteamClient::GetISteamGenericInterface` for `SteamNetworkingSockets013`,
`SteamMatchMaking009`, `SteamFriends018` and `SteamUtils011` (`CreateListenSocketP2P` and `ConnectP2P` initialize Steam Datagram Relay access on their own; **Verified** on Windows: `SteamNetworkingUtils004` slot 1 is `GetRelayNetworkStatus`, not `InitRelayNetworkAccess`). The methods are the pointers in each interface's virtual table, by the slot numbers of the SDK headers (`SteamInterface`,
beside each call). It starts only when the process is set up as Kenshi on Steam (`SteamAppId` 233860 in the environment or `steam_appid.txt`, which the launcher's "Launch as Kenshi on
Steam" writes: `SteamAppId.TryUseKenshi`). With no client, no user, no App ID or a client without `SteamNetworkingSockets013`, `SteamSession` logs `Steam online: not used (<reason>)` and
the game uses TCP. A `--no-gpu` server or replica has no launcher to set the App ID: it needs `SteamAppId=233860` in its environment or `steam_appid.txt` in its working directory. The connection starts for every windowed run (so Steam's Join Game and invites reach the title and single player) and for headless multiplayer runs (`--listen`, `--connect`, `+connect`, `--transport steam`; `--no-steam-online` stops it); a
run without it starts it when it first plays on a server joined from the title (`SteamSession.StartOnlineLate`, a session of its own when there was none, disposed at the
end of the run). **Verified** (Linux and Windows, a running Steam client, a signed-in user): all interfaces come back, the user's Steam id is read with `ISteamNetworkingSockets::GetIdentity`, `CreateListenSocketP2P` opens a P2P listen socket and triggers `SteamRelayNetworkStatus_t` (1281), `CreateLobby` / `SetLobbyData` / `GetLobbyData` / `LeaveLobby` succeed, and `SetRichPresence` / `ClearRichPresence` succeed.

**Callbacks.** One thread (`Meitou.Steam`) takes the callbacks of the runtime's own pipe (`Steam_BGetCallback`, `Steam_FreeLastCallback`: what `SteamAPI_RunCallbacks` calls) and the received
messages every millisecond; handlers subscribe by callback id (`SteamCallbackPump`). It does not use `SteamAPI_RunCallbacks` of Kenshi's library, which belongs to another pipe.
`SteamSession.Frame` runs on the game's thread each frame in the windowed, Metal and `--no-gpu` loops and only hands the join requests the Steam thread took to the game
(`SteamSession.JoinHandler`, else `JoinRelaunch`). The callbacks' structs are packed to 4 bytes on Linux and macOS and to 8 on Windows (`SteamPacking`): the connection callback is read only for its handle, the rest from
`GetConnectionInfo`; the lobby results are read at the offsets of the platform (`LobbyCreated_t` 12 or 16 bytes, `LobbyEnter_t` 20 or 24). Shutdown calls `ReleaseUser` before
`BReleaseSteamPipe`: **Observed** (Linux) without it the client asserts at process exit ("still have sockets open") and uploads a mini dump; with it, none.

**`--transport steam`** (`SteamTransports`, `SteamNetwork`, `SteamP2PConnection`, `SteamP2PListener`; `--no-gpu`, `--headless` and windowed runs; the default is `tcp`). The links are
`ISteamNetworkingSockets` connections between Steam ids, over Steam Datagram Relay or a direct path: a hub listens with `--listen <virtual port>` (`CreateListenSocketP2P`), a client uses
`--connect <steamid64>[:<port>]` (`ConnectP2P`, port 0 when left out; it waits 30 s for the host). `IConnection` is kept: reliable ordered whole messages up to 8 MiB, sending never
blocks (`TrySend` is refused when the bytes sent and unacknowledged, from `GetConnectionRealTimeStatus` every 25 ms, pass 1 MiB, or the library queues no more). The library's messages are at
most 512 KiB, so a message is cut into chunks of 480 KiB, each led by a byte that says whether more follow (`SteamMessageFraming`); a refusal in the middle of a message closes the link.
All connections are read through one poll group; each message is given back through the release function in its own struct (offset 184). The connections get a 16 MiB send buffer and a
2 MiB/s send rate (`SteamNetwork.WriteOptions`). **Verified** (Linux, Steam client, a loopback UDP listen socket and connection made through the same classes by an ad hoc check;
no relay and no account state): messages of 0, 1, 100, 479 KiB, 480 KiB, 480 KiB + 1, 3 MiB and 8 MiB arrive byte for byte in both directions, 2000 small messages arrive in order, the peer
sees the close with its reason, the status callback (id 1221) delivers the incoming connection and `AcceptConnection` accepts it. The library's default send rate is 256 KiB/s: a 490 KB message
took 1.93 s before the rate was set and 0.24 s after (3 MiB 1.5 s, 8 MiB 4.1 s at 2 MiB/s).

**Lobbies and Rich Presence** (`SteamHosting`, `SteamLobbies`, `SteamPresence`, `SteamSession.Share`). A hub that listens over Steam makes a friends-only lobby (`CreateLobby`) with the
data `meitou_version` (`SteamLobbyData.Version`: the build's tag, else its commit), `meitou_mods_hash` (`SteamLobbyData.ModsHash`, empty until the mod parity manifest fills it in),
`meitou_host` (its Steam id) and `meitou_vport`, sets the Rich Presence `connect` key to `+connect lobby:<id>`, and writes the invite link to `current-invite.txt` in the data folder
(`InviteFile`; the launcher's Copy Invite Link reads it). A replica shares its join the same way once it plays on the server (the lobby, or `+connect ip:<host>:<port>` for an address that is not this machine; a
join given up shares nothing), and the title takes it back. Friends' Join Game
(`GameRichPresenceJoinRequested_t`, id 337) and accepted invites (`GameLobbyJoinRequested_t`, id 333) become `JoinTarget`s; `SteamSession.Frame` hands each to the game
(`SteamSession.JoinHandler`, `ServerSessions.JoinFriend`; two requests for the same target within 5 s are one click): at the title the join starts in the Multiplayer window;
in a game "Join a friend's game" asks to leave it (the hosting wording when the game hosts its server), then the join starts once the title is back (dropped after 2
minutes without it). A server, which has no handler, starts another Meitou with `+connect <target>` (`JoinRelaunch`). `--no-steam-online` turns the
connection to the Steam client off.

**Joining** (`JoinTarget`, `JoinParser`; `GameOptions`). A join is `lobby:<id>` (a Steam lobby id: the public universe and the chat account type) or `ip:<host>:<port>` (a host name
or address; an IPv6 one in brackets; port 1-65535). The command line takes `+connect <value>`, `+connect_lobby <id>` (what Steam starts a game with for an accepted invite) and a
`meitou://join/lobby/<id>` or `meitou://join/ip/<host>:<port>` link as an argument; the Rich Presence value is `+connect <value>`. Anything else is refused with a message and exit
code 2: unknown kinds, non-digit or zero ids, ids that are not lobbies, ports out of range, hosts with characters beyond letters, digits, `.` and `-`, unbracketed IPv6, a second join, a join
with `--connect`. An address join sets `--connect host:port`; a lobby join enters the lobby (20 s), reads the host's id, port and version (a different version is refused), leaves the
lobby and connects with `--transport steam`. When it cannot, the title opens with the reason; a run without a window or for a picture ends with exit code 3 (`GameRelaunch.ReturnsToTitle`). `--connect`, `--transport` and the join options are in [launch options](launch-options.md).

**Launcher** (`JoinLinkHandler`). Settings â†’ **Join links** registers the launcher as the handler of `meitou://` for the user, on request only: Windows under
`HKEY_CURRENT_USER\Software\Classes\meitou`; Linux as `wiki.kenshi.meitou.join.desktop` in the user's applications folder with `MimeType=x-scheme-handler/meitou;` and `xdg-mime default`
(Unregister removes the file and its `mimeapps.list` line). The launcher is started with the link as its argument and starts the game with `+connect` and the target's canonical text
(`JoinTarget.ConnectValue`), never the link's own text; a malformed link starts nothing. **Verified** (Linux, a script as the handler): after Register, `xdg-open meitou://join/ip/example.org:27015`
ran the handler with exactly that argument; Unregister left `mimeapps.list` as it was. Settings â†’ **Copy invite link** copies the link in `current-invite.txt`. macOS is not registered: the
scheme comes from the app bundle's `Info.plist`, which the packaging makes.

## Mod parity

**Engine** (not in the original). A server and its clients must run the same game data, scripts and code mods, or the replica draws and picks what the server did
not do. Code: `src/Meitou.Data/Parity` (manifest, builder, diff, plan, verifier, session list), the handshake in `Replication/Protocol/HubProtocol.cs` and
`Replication/Hub/HubInbound.cs`, the client side in `Meitou.Game/Host/Replica/ModParity*.cs`, `ModSyncRun.cs` and `Host/Relaunch.cs`,
`Meitou.Core/Steam/WorkshopSubscribeProcess.cs`.

- **Manifest** (`ModParityManifest`): the game's build (`BuildVersion` tag and commit); the settings the replica's own data depends on (`fix-ground`, `on` or `off`;
  the server's other simulation options are not compared, since a replica computes with none of them, and nor is the name encoding: a name read differently shows as a
  missing, extra or changed mod); the data files of the load order (the core files, then the mods: `ModParityEntry`), then the enabled mods whose data did not load (their
  Lua scripts and code run all the same: both are found from `mods.cfg`) and the fingerprints of what code mods changed in the game data (`GameDatabase.CodeEdits`). An entry
  holds the name, the Workshop item (a `<id>` folder, or the `id` of a local mod's `.info`), whether the mod is a code mod, the SHA-256 of its `.mod` file, a digest and a count
  of the files under its `leveldata` folder and of its `.xml` collision files elsewhere, each Lua script (`*.lua` anywhere in its folder) by path and digest and,
  for a code mod, its `meitou.json` and its root-level programs (`.dll`, `.dylib`, `.so`, `.so.<n>`: where `ModLoadContext` looks) by path and digest. Textures, meshes and
  sounds do not change the simulation and are not read; links are not followed. `Hash` is the SHA-256 (lower-case hex) of the encoding without the Workshop ids, so a Workshop
  copy and a copy in `mods/` with the same bytes are the same mod. It is built once per process (`ModParity.Ensure`, through `ModParityLocal.Of`) when a server starts listening,
  a client connects or bots connect, after the game data is loaded (it needs `GameDatabase.Files` and `CodeEdits`); a single-player run never builds it. `ModParity.Hash` (null
  before) is the value a lobby publishes as `meitou_mods_hash`.
- **Handshake**: the hello's last field is the client's `Hash`: `ReplicaLink` takes `ModParity.Hash` when it is made, so a process that connects (client, bot, a lobby join) must
  have made its manifest first (`ModParityLocal.Of`, which needs the loaded game data); there is no constructor argument. A `--listen` server sets `HubSettings.ModParity`; a
  hello without a hash or with another is answered with a `ModManifest` message (the server's manifest) and a `Reject`, before the seat is made (a refused client costs no seat
  or clan). An equal hash proceeds unless a mounted package changed. `ClientMessage.ModList` in the hello's place asks for the manifest alone and carries no version: the launcher, released
  apart from the game, reads the list of servers of other builds with it, so its key, `ModManifest`'s and the manifest's encoding must keep their meaning. A hub made without `ModParity` (tests) checks nothing.
- **Client** (`ModParityRefusal`): the manifest is read with limits (at most 4 MiB, 2048 files, 8192 files in a list, 1 KiB a text) and a mod name that is a path, starts with
  `#`, `/`, `;` or `.` or holds a control character is refused, since names end up in a `mods.cfg` line. `ModParityDiff.Compare` names what differs: **missing** (the server
  loads it, the client does not), **extra**, **changed** (with which parts: mod file, level data, collision files, `script <path>`, `code <path>`), **load order**, the game's
  build, a setting, the code mods' data edits (with the differing mod id(s) logged); a code mod, either side's, is flagged. The log gets one `mods` line each and the Workshop items to fetch; under `--no-gpu` the run
  exits with 3; otherwise the game starts on the title (no server world is shown; a join from the title stays on it, its window closed) and `ModParityPrompt` opens a box
  listing at most 10 differences, code mods marked as running programs on the computer, and what cannot be fetched.
- **Sync** (`ModSyncPlan`, `ModSyncRun`): reuse matching installed or cached copies first. Otherwise ask to sync from Workshop.
  `WorkshopFetch` asks Steam for data items by id without subscribing, waits for the item's completion callback and checks the installed folder.
  Mods with scripts or code keep the explicit Steam subscription path and digest check. A missing build, setting, core file or unavailable
  mod blocks automatic joining. Both UIs show progress and Cancel. A failed or cancelled sync never schedules a restart.
- **Direct downloads** (`ModPublisher`, `ServerModDownload`): [opt in per mod](dedicated-server.md#server-config). On these servers a mismatched
  join proves identity and password and passes moderation before receiving the version 2 game manifest. Its per-entry suffix gives the size
  (zero for unavailable) and SHA-256 of each published snapshot. The launcher's public `ModList` and the parity hash retain the version 1 encoding.
  A mod without a Workshop id, an unavailable item or a different Workshop revision requires a separate malware warning and affirmative
  confirmation before any server file transfer. The warning lists the host, total and names. Each transfer uses another authenticated connection
  to the same endpoint, a `download:<digest>` hello in place of the mod hash and reliable 64 KiB blocks tagged 254, without taking a seat.
  Four transfers at once, paced at one block per 16 ms each. A digest checks integrity, not the publisher's trustworthiness.
- **Cache** (`ModPackage`, `ModCache`): uncompressed sorted paths, sizes and bytes, including supported meshes, textures and sounds.
  Allowlisted data formats only, no executable mods, Lua, locale overrides, links or base files. At most 65,536 files and 8 GiB per package, 16 GiB cache.
  Only after the complete package and parity digests match does staging become `mp-mod-cache/<digest>` in the data folder. The session's
  `packages.json` selects those copies by name and digest before discovery. Cached digests follow the key in the hello to catch asset-only updates.
  Settings → Advanced → Multiplayer mod cache or launcher Settings → Multiplayer mod cache clears unused downloads without affecting installed mods.
  **Observed** on local password-protected TCP and UDP connections with a synthetic data mod and texture: both produced the same digest. A wrong password yielded
  no offer. Cancelling during transfer left the cache empty. A repeat join needed zero downloads, changing just the cached texture required one,
  and clearing after unmount removed the cached files.
- **Re-exec**: `ModSession.WriteModsCfg` writes `<data folder>/mp-session/mods.cfg` (the server's mods in its order, CRLF) and `Relaunch` starts the game again with this run's
  arguments, its `--mods-cfg`, join and `--player-id` replaced (`--mods-cfg <that file> <join> --player-id <id>`; the join is made as the refused one was: `+connect <target>`
  again, so a Steam lobby is looked up again and its host joined over the Steam transport, else `--connect <address>` with its `--transport`), once this run has ended and its window is
  closed: on Linux and macOS `execve` replaces the process with .NET's view of the environment (same process id, so a unit that runs the game stays up; nothing of the old
  memory is kept), on Windows the log is closed, the memory collected and the new process started and waited for. A refusal to a join from the title restarts with
  `MEITOU_RETURN_TO_TITLE=1` ("Host and join"), so a failed join goes back to the title, on the player's own mods; a `--connect` run's restart that cannot connect keeps exit code 3. In a run with a window
  a full or queued server, one that wants its password and one that refuses the mods again open the title in the restarted game instead, on the server's mods, to wait,
  ask or tell there; when that join is given up or fails for good (Cancel, Esc, the closed Multiplayer window, another refusal, no server), the game starts its title
  again on the player's own mods, with the reason of a failure (`ServerSessions.LeavesServerMods`). A wrong password only asks again. Leaving a server that was
  entered, or losing its link, stays in the same process on the server's mods ("Same process"). The player's own `data/mods.cfg` is never written. A run already on
  the session list is not offered the same selection again. The restarted game joins when the manifests now match, else shows the prompt again. A server password typed
  before the refusal goes with it in the environment (`Relaunch.LeaveJoinPassword`, taken out again when the join starts), never on the command line; a server that wants one nobody typed
  yet (it checks the mods first) is asked for on the title ("Server join password").
- **Translations**: the prompt's texts are in every built-in catalog (`Loc.Tr`).

**Verified** (2026-12, `--server --no-gpu --listen` on a copy of the fixture mid-game save, replicas on the control channel, all as systemd user units; a Steam install with 5
Workshop items and the local mods folder): the same vanilla setup on both sides: manifest of 4 core files in 16 ms (server) and 34 to 95 ms (clients), equal hash, `replica seat 1`; a
client with `--mods-cfg` naming an installed Workshop mod against a vanilla server: `the server refused: the mods are not the server's`, log `not on the server: <mod>`, exit 3, no seat
made on the server; a vanilla `--headless --low-end` client against a server running that mod, on an install copy (symlinks) without it: the title with the box "Missing: <mod>" and the
button "Sync from Steam Workshop and join" (picture through the control channel); its click ended in the box "Could not sync: Steam's library was not found" (no Linux Steam API library
beside the executable), nothing restarted. The same client on the real install (the mod on disk, not enabled): the button "Use the server's mods and join"; its click wrote
`mp-session/mods.cfg` (`<mod>.mod`), replaced the process with the game started again with `--mods-cfg` of it (same process id, one process), which built the server's hash and took seat 1.
**Verified** by `ModParityManifestTests` over synthetic mod folders: the same content under two roots gives equal manifests that survive the wire; one changed `.mod` byte, the load
order, one Lua script and one code mod DLL each give one difference naming it (the DLL's flagged as code); an enabled mod whose data did not load is still in the manifest; a missing
code mod without a Workshop item is unobtainable and the plan holds only Workshop ids; the post-download check reports a changed item; a mod name that is a path is refused.

## Responsiveness

**Engine** (not in the original). A replica waits a round trip for everything the server decides: it sends a command, the server applies it in its next tick, the next send (15 Hz) carries the result, and
the picture shows it a frame later. This layer works on the replica alone: single player, a listen host's own seat and the server are unchanged (the one server-side addition is the answer to a ping).
Code: `src/Meitou.Game/Host/Replica/` (`SeatEcho`, `ReplicaTimeline`, `ReplicaSession`), `Replication/Protocol/ReplicaPings.cs`, `Replication/Transport/DelayedConnection.cs`.

- **Ping** (`ClientMessage.Ping` 9: a token and the round trip measured so far, milliseconds plus one, 0 before the first; `ServerMessage.Pong` 5: the token and the world's tick when the hub read it, after the commands sent before it). `ReplicaConnection`
  sends one every 0.5 s and the session one after each echoed command; `ReplicaPings` keeps the smoothed round trip (weight 1/8, spread 1/4) and each ping's answered tick. The round trip is what a command pays,
  the hub's loop (one frame of a 30 fps server) included.
- **Local echo of the selection** (`SeatEcho`): `ReplicaSession.Enqueue` keeps each sent `SelectCommand` / `InspectCommand`, and the frame the interface and the effects read (`CurrentSnapshot`) is the server's with the
  pending commands played over its selection by the rules `PlayerSystem.Select` applies (alone, additive, toggle, the dead and other factions' characters left out; selecting clears the inspected character): copies of
  the characters whose `Selected`, `FirstSelected` or `Inspected` differ, the others shared, the snapshot itself when nothing differs. All 60-odd readers of `c.Selected` (the squad bar, the dock, the map, the
  rings, the agent commands) follow without change. A command ends when a fast-tracked snapshot of a tick more than 1 past its ping's answered tick has come (3 ticks for async `MovePrediction`; from then on the server's own state shows, whatever it says: a
  prediction the server refused is corrected there) or after `clamp(3 x round trip + 4 x send interval + 0.5, 0.75, 5)` seconds (scaling with `_timeline.Interval` so slow ticks and sends do not prematurely revert clicks). Relative and toggle commands (`ActiveSquadCommand` with `-1`, toggle `SelectCommand` and `OrdersCommand`, and `RunSpeedCommand`) are resolved to their concrete target against the current echoed snapshot when queued so replaying them over a snapshot that already includes them stays idempotent until they settle. A character selected or inspected ahead of the server has none of the details the server sends
  such a character (`Hud`, `ItemGrid`, `Skills`...) until its snapshot comes, so the echo gives its copy the ones it last came with (`SeatDetailMemory`: all own characters and up to 256 recently inspected non-own NPCs/other-clan characters, keeping the `OverlayUnits.Details` members but the world-drawn `Path`, `PathExact` and `RangedLine`,
  the grid for own characters, closed/hidden slots, shackle/kit/ko/kidnap/activity lines), and the
  panels show those (as they were when it was last selected or inspected) until the server's come, instead of drawing blank; the inspector's bars then take the server's figures at once (`ClientSession.PanelsAreCurrent`, #4227). `ReplicaSession.FastTrackUi` also promotes arrived character UI/selection/inspection/detail state (`Hud`, `HealthParts`, `Skills`, `Bounties`, `Status`, `ItemGrid`, `Orders`, `Jobs`, `Selected`, `Inspected`, ...) and world UI/inspector state (`InspectedBuilding`, `Machines`, `Trade`, `Conversation`, `CharacterTrade`, `DialogueRequest`, `Research`, `Crafts`, `PlayerSquads`, `Outposts`, `MapPins`, `Viewer`, ...) directly from `_connection.Latest` past `ReplicaTimeline` while keeping 3D world positions, poses, and animations smoothly interpolated. `ISessionView`'s `ServerSnapshot` (`ClientSession`, the newest frame without the echo) is what
  `seats` and the `latency` command judge the server by.
- **Held item, inventory and trade echo** (`InventoryEcho`, `InventoryGridHelper`): drag lifts/placements/swaps/stack combines/returns/drops/gives,
  right-click quick moves and auto-equip (weapons, armour, crossbows, bags, prosthetics), machine input/output/craft-output/storage transfers,
  looting, in-place rotation, arrange buttons (`ArrangeInventory`, `ArrangeMachine`, `ArrangeStock`), shop buys/sells (skipping fence-roll and
  blocked illegal items), trade and container closes, item dye toggles, and blueprint/map reads update the shown snapshot on the next frame as
  absolute overrides per owner (settling on `HeldSerial`, fast-tracked ping tick + 1, or timeout). Swaps and stack-limit remainders update
  `InventoryWindows.Held` immediately via `ClientSession.EchoedHeldItem`; non-echoed placements fall back to `InventoryWindows.Placed`
  (`placed-item`). `ReplicaSession` sends `ShownMachines`/`AllSelectedGrids` interest changes immediately and fills cached pinned grids
  and non-empty storage grids from `SeatDetailMemory` while the server's fresh copy is in flight. The pinned characters (`ShowInventoryCommand`)
  are sent when they change and again when the seat's faction or the world does, which the server's seat forgets them at
  (`InventoryWindows.SyncPinnedInventories`). `HeldItems.Find` falls back from token index to
  cell/record identity so back-to-back moves do not drop on index shift. The wait for a held-item answer is `ClientSession.HeldWaitSeconds`: 1 s for
  a world, `max(1, clamp(3 x round trip + 4 x send interval + 0.5, 0.75, 5))` for a replica.
- **Production and management echo** (`ProductionEcho`, `ManagementEcho`): research (`QueueResearch`, `CancelResearch`, `MoveResearch`, updating
  the queue, available list and tech tree nodes so chained clicks work immediately), crafting (`QueueCraft`, `CancelCraft`, `MoveCraft` with
  `QueueRevision` tracking, `RepeatCrafts`, `IncinerateFurnace`), character perma-jobs (`AddJob`, `AddOrderJob`, `RemoveJob`, `MoveJob`,
  `SetJobHaulReach`), squads (`NewSquadCommand` with a guarded synthetic negative id until confirmed, `RenameSquadCommand`, `SquadShapeCommand`,
  `RemoveSquadCommand`, `MoveToSquadCommand`, `ReorderSquadCommand`, `DismissCommand`), faction rename (`RenameFactionCommand`), building and
  outpost controls (`PauseSite`, `RenameSite`, `SetBuildingPublic`, `SetSitePublicUse`, `SetSiteAccessTier`, `RenameTown`, `SetTownPublic`,
  `SetTownTradeVisibility`, `SetTownAllyBuildAccess`), and map pins (`AddMapPinCommand` with a guarded synthetic negative id, `RemoveMapPinCommand`, `UpdateMapPinCommand`)
  apply as absolute overrides on the next frame, preserving live progress on active research and legacy crafts. Crafting bills keep server
  progress and remaining quantities by GUID across queue edits, even for identical recipes. Fast-tracked UI overrides settle against the newest
  tick. 3D building overrides settle against the interpolated shown tick.
- **Dialogue and trade interaction echo** (`InteractionEcho`): unqueued `TalkOrder` and `OpenTrade` commands already within conservative talk
  range (`DialogueSystem.TalkReach`, doubled when stopped, without target radius) open the dialogue or trade window on the next frame (using
  cached trader grid dimensions from `SeatDetailMemory` when visited before, and leaving stock/lines empty until the server's fast-tracked
  `ConversationView` or `TradeView` arrives, yielding immediately on arrival or settling after ping tick + 3 / timeout); out-of-range `TalkOrder`
  and `OpenTrade` preview the approach path via `MovePrediction`. `EndConversation` and `CloseCharacterTrade` close their windows immediately.
- **Orders** keep the immediate sound and marker. On loaded meshes `MovePrediction` shares a four millisecond search budget across an immediate move
  or formation. The client previews the path immediately and interpolates positions between server samples. Server displacement, acknowledgement, timeout,
  a replacement order, stop or world change ends the preview. The server snapshot stays untouched.
  `WalkPrediction` adds a visual lead at walk start. As the server moves, the lead decays by at most the interpolated distance
  travelled along it. Repeated steering orders hold the existing lead until server movement or the original 1.5 s timeout.
  An explicit stop starts blending it out immediately.
- **Move routes** follow the hub's `MoveOrder` payload only. `MoveRoutes` bounds the count at 32 characters, each ID followed by a length and up to
  48 one-byte polygon exits (1536 exits total). Command admission and character ownership still apply. The first path request resolves both ends
  on the server and checks adjacency, clearance, doors, cycles and terrain cost before pulling its own waypoints. Routes costing over twice the
  direct distance plus one door cost fall back to search. Missing and rejected routes, queued moves, retries, jobs and NPCs use server search.
  Hub totals count validated and rejected proposals on path workers.
  **Observed** on a mid-game SharedCoop save in the South Wetlands, 22 characters given 20 alternating moves about a second apart.
  A Release server and replica ran without a GPU. Timing validation then ordinary search on the same worker for each proposal with Linux thread CPU time
  gave 11.72 ms for validation plus the 11 fallbacks and 15.30 ms for 341 fresh searches. This excludes unproposed requests, networking and client work.
- **NPC movement** (`NpcMotion`). A [busy server](simulation.md#server-scaling) steps an NPC every few ticks and sends do not line up with the steps, so the
  positions stand still and leap by turns. The drawn position follows them at the mean speed of the last steps, about half a step behind and never past the
  server's position, and `ReplicaAnimations` takes the walking speed from the drawn movement. Players, downed or carried characters and special poses are shown
  where the server has them; an NPC that starts fighting catches up within a few ticks. A step over 20 ticks after the last starts a new walk, its
  first step drawn at a run at most; one over 150 units is a teleport; a pause, a backwards jump or a world change clears the history.
  **Observed** (both classes fed an NPC walking at 60 units/s, stepped every 3 to 15 ticks, sends 2 or 3 ticks apart): drawn speed 60 with a standard
  deviation of 3 to 4, against 26 to 84 when each step was spread over the gap before it.
- **Picture timeline** (`ReplicaTimeline`): the session keeps the newest 16 frames (`ReplicaConnection.Recent`) and slews the shown tick towards `Delay` behind the newest (bounded playback adjustment of `-20%` to `+25%`, snapping past 0.5 s) instead of freezing or jumping when the buffer depth changes. The timeline holds an
  anchor at the fastest arrivals, following earlier frames at once and later ones by 5% of their lateness. The shown tick never goes backwards or past the newest tick.
  `ReplicaRate` fits arrival time against tick number over at least one second and four intervals. Correcting anchor drift leaves that measurement intact.
  An interruption over 0.5 s beyond the expected gap restarts the fit and re-anchors without wiping the buffer. A pause or repeated tick starts over at the requested rate; a nonzero speed change or rate correction over 12% re-anchors while preserving the accumulated jitter margin and interval.
  Playback advances by the full elapsed time even below 10 FPS. The correction never overshoots the target.
  `Delay` is the send interval plus the margin. The interval starts at one send of the welcome's `SendRate` and never falls below it.
  It tracks the larger of the wall and tick-rate gaps, capped at 0.25 s or one send if longer. It rises at once and falls by a tenth of the difference
  per frame to cover alternating gaps of two and three sends ([Pacing](#pacing)).
  The margin follows the jitter, the lateness of frames against the anchor (a peak that fades by a
  fifth a second), above a 20 ms dead band, up to 0.3 s (independent of round trip so low-ping clients still buffer server-side jitter), rising at once and falling slowly. With no jitter it is the one send interval the picture was behind before. Each frame is taken as the
  shown one once and in order (ragdolls, ground, derived effects, clocks), including the ones the picture skips; a world's epoch change starts the timeline again; a same-tick republish (a paused world's
  interface change) is shown at once. `ReplicaSession.Take` makes a frame the shown one only when the picture moves to it: **Observed** before this change, with the replica's ragdolls on, `AdvanceSimulation` took
  the newest frame again every game frame (the pair it made was never the connection's own object), so `Previous` was the frame just shown, the picture was not interpolated and a character moved in 15 Hz
  steps (in the walk probe below: 540-560 of 720 frames with no movement, a step of 6 units in the others).
- **Visual clock** (`ReplicaVisualClock`, `ClientSession.ShownGameSeconds` / `ShownTotalHours` / `ShownTickPosition`): advances smoothly every display frame by `realDt x speed` (0 while paused) and slews gently (±25 % cap, snapping past 5 game s or on epoch change) towards the interpolated server snapshot pair, decoupling water (WaveWorks wind waves, shore breakers, underwater waves, ripples, laid foam, floating buoyancy, UV scroll), particles, wet surfaces, gear sway, character IK, head turning, heat haze, stars, sun/weather, lamp flicker, mod glows and debris from the server's send rate and network jitter. Camera leash anchors (`CameraSync.LeashAnchors`) and follow pivots read the interpolated drawn character position (`TrackedPosition` / `DrawnPosition`) after the replica timeline advances, and `StrategyCamera.Leash` keeps smoothed height following instead of snapping `_pivotY`. `GameHost.SyncReplicaEpoch` bumps `WorldEpoch` on server world reloads so character draw keys, buoyancy springs and traced caches reset.
- **Debug**: Shift+F9's counter shows `FPS: <n>` and, on a replica, `Ping: <ms> ms` (the round trip) on a second line; F11's first line is the server's tick time (`ClockMode.TickMs`) beside the 33.3 ms a tick has at 1x; the control channel's `latency net` replies the round trip, the jitter and the buffer.

### Automatic stall reports

**Verified** on a local UDP server with `--send-rate 1` and a no-GPU replica. Match `netlag` in both logs by UTC, seat, wire epoch and tick.
Gaps of at least 500 ms between successful server enqueues, decoded frames or play frames log the current second and ten prior seconds
(oldest first, empty seconds omitted). A `stall` gets a `resumed` line on recovery. A `gap` was over when sampled. Detailed reports are limited
to one per connection every ten seconds. A paused snapshot or new world clears history. Deliberately low send rates can cross the same threshold.

- Client peaks in ms include `arrivalMs` between complete frame messages entering the queue, `queueMs` waiting to decode, `decodeMs` through publication,
  `gapMs` between decoded frames or age of the latest, `frameMs` between play frames and `udpAgeMs` since any UDP packet including control traffic.
  `missed` counts frames overwritten locally before sampling. `gcMs` sums GC pauses. Compare `shown` and `leftTicks` with `targetMs` (desired delay)
  and `serverMs` (smoothed tick cost / budget at 1x).
- Server rows count successful and withheld or refused enqueues and peak queue bytes, stride and ping. The regular `hub` line samples each seat
  even during client-only stalls. `loss` counts cumulative outbound UDP packet loss on that side. Unavailable transport counters read -1.

### Testing under latency

`--net-delay <ms>`, `--net-jitter <ms>` and `--net-loss <percent>` ([launch options](launch-options.md)) wrap the replica's connection in a `DelayedConnection` (`IConnection` unchanged): each message sent or received is held
for half the round trip, moved by up to the jitter, and a lost one (the share the loss names) is held a retransmission timeout longer (the larger of 200 ms and 1.5 round trips); release times never go backwards, so the
link stays reliable and ordered, and a delayed message holds the ones behind it, as TCP does. A test aid: no other part of the game reads these options.

The `latency` control command (`docs/agent-playtest.md`) gives the interface's own commands over and over inside the game, per frame, and replies with the milliseconds from each command until this client
shows its effect (`shownMs`) and until the newest frame of the server shows it (`confirmedMs`): `select` (the selection between two characters, `Player.Select`), `walk` (a move order of 12 units, shown when the character
is drawn 0.3 units away: its place between the shown snapshots by the alpha, as the renderer draws it), `place` (a lifted item dropped on a free cell of the lead's main grid by pointer steps through the interface; shown
when an item is drawn at the cell), `motion` (a character walks and its drawn place is sampled every frame).

**Observed** (the fixture mid-game save in `SharedCoop`, a Release server `--no-gpu --listen` at its default 30 fps loop and a replica `--connect --no-gpu --fps-limit 120`, both systemd units on one loaded machine, the
`latency` command, 10-14 repetitions each, medians in milliseconds; the round trip the pings measured was 16-20, 120-125 and 220-225 for `--net-delay` 0, 100 and 200). Before = this tree without the echo, the timeline and the
held-item drawing (the same `DelayedConnection` and probe); after = with them.

| command | `--net-delay` | before: shown | after: shown | after: newest server frame shows it |
|---|---|---|---|---|
| select (two characters by turns) | 0 / 100 / 200 | 63 / 195 / 268 | 8 / 9 / 8 | 58 / 191 / 265 |
| item dropped on a free cell | 0 / 100 / 200 | 77 / 151 / 295 | 8 / 8 / 8 | 83 / 150 / 283 |
| move order, character drawn 0.3 units away | 0 / 100 / 200 | 132 / 225 / 327 | 125 / 258 / 338 | 101 / 230 / 321 |

The selection and the dropped item are shown in the frame after the click (8 ms is one frame at 120 fps); the server's own frame follows a round trip, up to a send interval (66 ms) and a loop frame later, as before.
The movement measurements predate client path proposals and cover the server-driven first step.

**Observed** (`latency motion 6`: a character walks 800 units, its drawn place sampled every frame at 120 fps, the mean step 0.83 units; frames that moved it less than a fifth of the mean ("stood") or more than twice it ("jumped")
of 720; `--net-delay 0 / 100 / 100`, `--net-jitter 0 / 40 / 80`): before 542 / 563 / 539 stood and 90 / 87 / 77 jumped (the retaken frame above); after 1 / 6 / 18 stood and 1 / 9 / 17 jumped, with the picture held back 77 / 68-137 / 118-190 ms behind the newest frame
(one send interval is 66 ms; the frames' jitter 11-24 / 58-65 / 87-132 ms).

## Identity

**Engine** (not in the original). Code: `Replication/Protocol/PlayerKey.cs`, `JoinProof.cs`, `PlayerKeyAlgorithm.cs`, `BCryptP256.cs`, `Replication/Hub/HubInbound.cs`
(`Hello`, `PasswordAuth`, `Proof`), `src/Meitou.Game/Multiplayer/PlayerKeyFile.cs`.

- **Name, identity, seat, faction.** A player keeps their seat and faction under another display name. The
  login governs moderation. The seat (`PlayerSeat.PlayerId`) and saved roles use the original member id. A seat's number is
  given again on a load; the identity finds its faction again. Only the host and the admins see identities ("Moderation"): the seat views every client gets leave
  them out and a clan's id is a free `clan_<n>`, never the identity (a Steam player's is their SteamID64). A clan founded on joining is named `<player>'s Faction`,
  numbered when another faction has the name.
- **Dedicated names.** **Verified** on a local TCP server with separate client keys. Another player cannot join under the exact name
  of a current or offline player. Case matters. The same player can reconnect or change names. The latest name in
  [server history](dedicated-server.md#server-database) stays reserved across restarts. **Observed** in `HubModeration.CheckName` and
  `SeatJoiner.Admit`. The hub checks before queueing and again at admission, when it records the display name. A queued client reserves nothing.
- **Key.** Each game has an ECDSA P-256 key pair (`PlayerKey`), made on its first join and kept as PKCS#8 in `<data folder>/multiplayer/player.key` (mode 600 where there
  are file modes; never sent, logged or put in feedback). The game logs its identity at the first join. A new file is a new direct login. A file that cannot be read
  gives the run a key of its own and is left as it is. Bots and tests give each link a key of its own.
- **Key on Wine.** .NET's ECDSA on Windows is CNG's ncrypt only; Proton's Wine has ncrypt for RSA alone, so there it can neither make, read nor verify a
  P-256 key (0x80090029, NTE_NOT_SUPPORTED, on the first join). `PlayerKeyAlgorithm` checks once whether the system's ECDSA makes, writes, reads, signs
  and verifies a P-256 key; where it cannot on Windows, the key, the hub's `JoinProof.Verify` included, goes through bcrypt.dll (`BCryptP256`), which
  Wine has for ECDSA P-256. **Verified**: Wine's side by reading `dlls/ncrypt/main.c` and `dlls/bcrypt` of ValveSoftware/wine `proton_9.0`,
  `proton_10.0`, `experimental_10.0` and `bleeding-edge` (2026-12-18); on Windows, keys of either kind (and an OpenSSL-written PKCS#8 file) read
  back to the same SubjectPublicKeyInfo in both, and each verifies the other's signatures.
- **Proof.** The hello carries the public key (SubjectPublicKeyInfo). A hello the hub takes is answered with a `Challenge` (32 random bytes, a new one per connection);
  the client signs `Meitou join proof\0` and the challenge with SHA-256 and sends the signature in `Proof`. A signature that does not verify against the hello's key is
  rejected ("the player key's proof is wrong"), so a proof recorded on one connection is no good on another. Then the identity is `steam_<id>` when the transport
  vouches for the peer (`IConnection.PeerIdentity`: the Steam user Steam's networking authenticated, "Steam") or the local host proves the host token
  on a Steam game’s loopback listener (server’s own Steam id). Otherwise it is `key_` and the first 16 bytes of the key's SHA-256
  in hex. A kicked or banned identity is refused ("Moderation"), then the server join password is checked (if configured), then the client joins ("Joining"). A client not proven within `JoinTimeout` is rejected.
- **Server join password** (`HubSettings.ServerPassword`, `ClientMessage.PasswordAuth`): set via `serverPassword` in `meitou.server.json`, `MEITOU_SERVER_PASSWORD`, or the Host game window. Before `Proof`, the client answers the connection's challenge with `HMAC-SHA256(password, "Meitou server password\0" || nonce)` (`JoinProof.PasswordAnswer`) so the password is never sent in plaintext. The host's connection always bypasses it. Wrong passwords are rate-limited per IP via `LoginLockout`. `ServerQuery` advertises `PasswordRequired` (bit 0 of the trailing flags byte) so the server browsers show a lock indicator and prompt before connecting; every other join prompts on refusal: Join IP and an invite at the title, and an interactive start on the server (`--connect`, `+connect`, the restart of a mod switch), which goes to the title in the same process, on the mods it runs with, and joins again from there (`ReplicaStart.DeferToTitle`). A wrong password asks again; giving up at the question after a mod switch starts the title again on the player's own mods ("Mod parity").
- **Host transfers** (**Observed** in `HubInbound.Proof`, `SeatJoiner` and `MemberLogins`). A Steam join proves both the account and the local key.
  A lone direct binding in an older save keeps its member id. Otherwise Steam is the member for a new pair. Both logins then take the same seat,
  roles and faction on this world. Distinct existing members and existing pairs stay separate. A direct join alone cannot establish a link.
- **Recovery** (**Observed** in `PlayersWindow`, `HubHost` and `SessionCommands.Give`). In **Esc → Players**, the host can select themselves or a
  guest, choose a faction nobody present plays, then confirm **Give**. Other bindings and the previous faction’s characters stay intact. RCON does the same without a host ([RCON](dedicated-server.md#rcon)).
  **Make owner** in the same window lets the host select a connected member (including themselves) and confirm ownership of their current faction.
  **Observed** in `HubHost` and `Leadership`: the server resolves the login to its seated member and checks the confirmed faction again at execution.
  The previous owner becomes a leader even while offline. No bindings, squads or characters move.
  In Clans, open Players before an unrecognized guest connects. With a vacant clan, the guest appears as **Waiting** for up to 30 seconds.
  Giving a faction now binds them before creation. Otherwise normal joining resumes three seconds after the last roster poll or at the limit.
  Bound players and servers without a watching host join immediately.
  **Verified** (2026-12-12,
  Windows, a `--server --no-gpu` clans game, a host client drawn `--headless` in the Meitou UI, a `--connect` player): the player's key file deleted, they rejoined as a
  new seat on a new clan; Give put that seat on their old clan with its binding; their next connection took the seat on it again.
- **Transport.** UDP and TCP carry everything in the clear: an eavesdropper reads the game and an on-path attacker can change it or take over a connection after its
  proof. The proofs keep the key, the host token and the admin password off the wire, and a recorded answer is no good for another challenge, but a recorded admin
  answer can be guessed against offline, so an admin password should be long. A server a player joins can pass its challenges to another server on which it then plays
  as that player while the player is connected. Steam's transport is Steam's (encrypted by Steam Datagram Relay).

**Verified** by `PlayerIdentityTests` (on a non-dedicated hub two players of one name get two seats and neither closes the other; the first back under another name with its key gets its seat,
renamed; a signature of another connection's challenge, or by another key, is refused), `AdminLoginTests` (the keyed admin answer) and `ClanSaveExtrasTests` (a bound
identity seats its clan after a load under its new name). **Verified** (2026-12-12, Windows, `--server --no-gpu --new-game --listen --player-mode clans` with an admin
password, `--connect --no-gpu` clients each with its own data folder, driven through the control channels): two clients got seats 1 and 2 with two identities
and two clans; one, restarted as carol, took seat 1 and its clan again; its admin login refused a wrong password and took the right one (neither in the server's log);
after a server quicksave and quickload both were seated on their own clans again under new seat numbers; with an allowlist naming carol, a new player was refused with
its identity in the reason. A second server with a host token and the allowlist: the host's client joined as host past the list; with the list removed, the host menu's
Allow (both UI styles drawn `--headless`) wrote the joined player's identity and name to a new list, which let that player back in under another name and refused the
stranger. The first server stopped and started again with `--load` of its quicksave seated both players on their own clans again from the saved bindings; a
title `join` lost to a killed server joined it again with its key once it was back. A game of protocol 11 joining this server was refused with "the game is older than
the server's (protocol 11, the server's 12): update the game to the server's version"; this game joining a protocol 11 server is refused with that server's own
"protocol 12 is not 11". Steam identities (`steam_<id>`) are untested.

## Admin tickets

**Verified** with three local loopback clients, role changes and a hub restart. Protocol 144 adds `ClientMessage.Ticket` (18,
action, number, text) and `ServerMessage.Ticket` (19, one page). Protocol 162 adds `TicketPage.Items` (up to 200 browser rows
with id, player name, request preview and resolved state) for admins. `HubTickets` takes only seated connections. A player sees
their own login's history, newest first. An admin sees open requests oldest first, followed by resolved tickets newest first, and
can browse and filter them in-game. Navigation numbers are filtered with the page. The join, login and logout refresh that view.
No ticket goes through chat, translation or world snapshots.

**Observed** in `TicketPage`, `HubTickets` and `TicketStore`. Protocol 172 adds submission context, server name, assignment,
waiting state and a private thread. Each login can have one open request. Requests, messages and final answers allow 1,000
characters each. The server keeps the latest 32 messages plus the request and resolution. Owners may reply and acknowledge.
Admins may reply, request details, assign, resolve, reopen, group duplicates and link issues. Reopening retains the answer
and requires no other open ticket for that owner. Merging closes a duplicate under an open incident, keeping messages
separate. Only admins see diagnostics, assignment and incident links. Writes commit before notification. See
[dedicated server](dedicated-server.md#admin-tickets-and-discord) for storage and optional Discord alerts.

## Moderation

**Engine** (not in the original). Code: `Replication/Hub/HubModeration.cs`, `ModerationFile.cs`, `HubHost.cs` (the gate), `src/Meitou.Game/Multiplayer/PlayersWindow.cs`,
`MeitouPlayersWindow.cs`, `WarningPrompt.cs`, `MeitouWarningWindow.cs`, `DevTools/Agents/AgentModeration.cs`.

- **Who.** The host's connection and an admin's (F10 login, "Host and join") may moderate; the host's alone may save, load, set the mode, Allow, give a faction and recover ownership.
  The hub checks each `HostRequest`: `Kick`, `Ban`, `Unban`, `Mute`, `Unmute` and `Warn` need `HubClient.IsAdmin` (the host's connection is an admin's) or are answered
  `NotAdmin`; any other kind needs `IsHost` or is answered `NotHost`. The target is an identity (`key_` and 32 hex digits, or `steam_` and a number; else `BadText`);
  the host's (its connection's, or one that proved the host token this run) and the one asking are `Protected`. The host's connection is never refused at join.
- **Public roster** (both UIs, **Observed** in `PlayersWindow` and `ChatBox`): **Esc > Players**, `/players` or `TogglePlayers` (Meitou's own input action,
  default O, rebindable; on a server with no text box focused and no other modal window open; it closes the window too) lists the session's players by name and faction,
  connected first, disconnected marked away and greyed. It reads `WorldSnapshot.Players` without requesting moderation data. Seat zero runs the server and is omitted.
  Public and moderator rosters filter as you type by part of a name or faction, ignoring case. Counts still cover the whole roster.
- **Moderation** (`PlayersWindow`, the same window for admins, **Host menu > Players** for the host; the Meitou UI draws it as
  `MeitouPlayersWindow`; the original look draws the same two columns in its widgets): on the left the remote seats (name, the host marked, faction, ping or `away`
  with the row greyed, muted) from the `Query` `HostPlayers`; on the right, split in half, the bans in force from `HostBans` (name, until when in local time or "for
  good", reason, by whom) over the warnings from `HostWarnings` (name, when, reason, by whom, when confirmed or "not confirmed yet"), all answered to admins and the
  host and asked every second while it is open; the bans are searched by name, identity, reason or banner (`HostBan.Matches`). The warnings are the selected player's,
  or everyone's while none is selected; a click anywhere but on a player row or the actions on the selected player (the right column, the list's empty part, the
  backdrop) leaves the player selected. For the player selected: Kick (10 min), Mute or Unmute, a reason (one line, at most 200 characters) with Warn (live once a
  reason is typed) and with Ban and a length (1 hour, 1 day, 1 week, 30 days, for good), and the host's Allow and "Give a faction" ("Identity"); Unban for the ban
  selected. Kick, Warn, Ban, Unban, Allow and Give ask first.
- **Kick**: every connection of the identity is closed with "kicked by <name> for 10 minutes", and its joins are refused for 10 minutes ("kicked: you can rejoin in
  <n> minutes"); kicks are kept in memory only.
- **Ban** (text: identity, minutes with 0 for good, reason, and an optional 4th line `noip` or `ip:<address>`; line breaks between): bans by identity and
  routable IP by default (using the player's connected, last-seen this run, or stored `players_seen`/prior-ban IP, normalized with IPv4-mapped IPv6 mapped to IPv4; loopback, non-IP remotes such as
  Steam peers, and IPs shared with the host or banning actor are skipped unless an explicit `ip:<address>` is given, where an invalid/loopback IP is `BadText` and
  a host/actor IP is `Protected`). Offline moderation records and alerts resolve display names from connected clients and active seats first, then `players_seen`
  and prior rules acceptances, tickets, warnings, mutes or bans. Written to the moderation file first (a write that fails is `NoModerationFile` and closes nothing), then every connection of the
  identity and every non-protected connection from the banned IP is closed with the refusal a banned join gets: "banned by <name> until <yyyy-MM-dd HH:mm> UTC:
  <reason>" ("for good" in place of the date, "no reason given" for none). Joins matching either the banned identity or the banned IP are refused (the host is never
  refused). A ban of an identity replaces its earlier one; lifting it (`Unban`) removes both the identity and IP ban; one that ended is dropped at the next write.
  `HostBan.Ip` is populated server-side (for RCON and the web dashboard) and not sent over the game protocol. In Free Clans, when a permanent ban
  leaves every member of the banned player's faction permanently banned, the hub immediately reclaims the faction's NPC-town houses by eminent domain
  (`HouseReclaims.ReclaimBannedFactionNow`) and removes its player-built buildings (`ConstructionSystem.OperatorDismantleBulk`), leaving shared clans
  with unbanned members untouched.
- **Mute** (text: identity, or identity, a line break and minutes with 0 for good): kept by identity in the moderation file with an optional `until` expiry, shown in the players list and asked with `ReplicationHub.IsMuted`; blocks both text chat ([Chat](#chat)) and proximity voice chat ([Proximity voice chat](#proximity-voice-chat)). Expired mutes stop applying immediately and are dropped on the next write.
- **Warn** (text: identity, reason; a line break between; an empty reason is `BadText`): written to the moderation file under the next number (one more than the
  highest), then sent (`ServerMessage.Warning`: number, reason, who, when) to every seated connection of the identity; a seat that joins is sent each of its warnings
  not confirmed yet, the oldest first, after the greeting. The client queues them (`ReplicaConnection.TryTakeWarning`) and shows one at a time, before the greeting,
  once no other modal window or confirmation is open (`WarningPrompt`): "You have been warned" large in the stamp face (`MailartRubberstamp`; the Faithful window
  uses `Kenshi_UI_Messages`, the painted font where the upper-cased title has letters other than A to Z), the reason, "Warned by <name> on <local time>", and a box
  where the player types "I understand" (the catalog's phrase or the English one, any case, a full stop allowed); Close (or Enter) is live only then, Esc does not
  close it. Close sends `ClientMessage.WarningSeen` with the number, and the hub marks the identity's warning seen (`seenAt`) when it is theirs and was not before; a
  warning left unconfirmed (the player left or the window was closed by leaving) is shown again on the next join. Warnings are never dropped.
- **Moderation storage** (`ModerationFile`). Dedicated servers use the [server database](dedicated-server.md#server-database).
  A hosted game uses the same database if present, otherwise `multiplayer/moderation.json` and `multiplayer/channels.json`.
  Moderation survives renames, reconnects and world loads. The hub refreshes its lists when SQLite's `data_version` or the JSON
  modification time changes. Unreadable moderation blocks changes and non-host joins until it can be read again.
- **Operator**. Dedicated servers use [web administration](dedicated-server.md#web-administration) or [RCON](dedicated-server.md#rcon).
  The host-game playtest channel (`AgentModeration`) supports `server-status`, `server-players`, `server-bans [search]`, `server-kick`, `server-ban <identity>
  <minutes|0> [reason]`, `server-unban`, `server-mute`, `server-unmute`, `server-grantadmin`, `server-revokeadmin`, carried out as the server (`ModerationActor.Server`, "the server") through the same checks;
  `server-say <text>` announces to every player ([Chat](#chat), "The server's line").
- **Private identifiers.** Identities reach the host and the admins only (the players list, the bans list): the seat views every client gets carry names alone
  (`SeatListing`, `SeatSelection`, `ClockVote`), and a clan founded on joining is `clan_<n>`.

**Verified** by `ModerationTests` (a ban read back by a new store until it ends and gone once lifted; an unreadable file refuses changes and is left as it was; over a
loopback hub an admin's Ban works while its Save and SetMode are `NotHost`, a plain player's Ban is `NotAdmin`, the host and oneself are `Protected`, the banned player
is refused under another name and by a new hub on the same file, and joins once unbanned). **Verified** (2026-12-12, Windows, a `--server --no-gpu --new-game` clans
server on UDP with a host token and an admin password, a host client drawn `--headless` in both UI styles, `--connect --no-gpu` clients driven through the control channels):
the players' `seats` listed no identity and clans `clan_1` to `clan_3`; after the F10 login the admin's game menu offered Players, whose list showed the three players
with Kick, Mute and Ban for the player and none for the host, no Allow or Give; the admin's Ban (1 hour) wrote the file, then closed the player, who was told "banned by
ada until <time> UTC: no reason given" and was refused again as carol; the operator's `server-ban` of the host was `Protected` and of `nonsense` `BadText`; a 1-minute ban
refused the player with its reason and let them in after it ended; the host's Mute marked the player muted in both looks; the host's Ban for good (Meitou UI) listed the
ban; after the host loaded an earlier autosave, a restart of the server and a rejoin the player was refused, and `server-unban` let them in. Steam is untested.

## Server rules

**Engine**. [Launch options](launch-options.md) or [`meitou.server.json`](dedicated-server.md#server-config); for a game hosted from the title, the
Multiplayer window's Server rules page ("Hosted rules" below).
The server checks presence at tick start. A faction is offline when no connected player holds a seat in it.
Seat 0 belongs to the server and never counts. One connected teammate keeps a shared faction active.
Whatever the rules, the characters of players who are not there leave the world (docs/simulation.md "Logging off").

- `freezeOffline` suspends characters except for [knockout timers](simulation.md#server-scaling), restoring them before publication. Construction,
  door damage, machine work, farm growth and power consumption pause even with another player nearby. Natural deposits outside a player town remain
  mineable when the last miner's faction goes offline. A player who orders work at a frozen machine or moves items in or out of one is told
  "{1} is offline." (`ProductionSystem.OwnerOffline`), and a job there is passed over with the same line in the job queue. What an inn tenant
  rents follows the tenant's presence instead of the landlord's.
- `adaptivePatrolSpawns` (default on) lets new wild patrols use [closer positions](simulation.md#off-screen-tier) on crowded servers.
- `localPatrols` (default on) keeps [wild patrols](dedicated-server.md#server-config) closer to their spawn across connected player areas.
- `raidBudget` limits simultaneous hostile campaigns against players across the server (default 20). Queued and returning raids cost no slots.
  See [raid administration](dedicated-server.md#rcon).
- `noOfflineRaids` (default on) independently prevents hostile campaigns from targeting offline factions. Active raids retreat on their next manager update.
  One its faction does not roll by itself (`territorial triggers` off: a dialogue's or a chained raid, such as a crab tournament round) is queued again after
  40-96 game hours, the delay of a raid that failed on its way. A raid that comes due meanwhile waits as for a town the player has left
  ([requests](game/factions-squads-towns.md#campaigns)): up to 10 delays of 5-10 game hours, then it is dropped.
- `noOfflineBreakIns` (`--no-offline-break-ins [on|off]`, default on) stops NPCs from bashing doors, gates or walls, or picking or cutting locks, to enter an offline faction's buildings or outposts. It also stops goal `270` from targeting an offline outpost's fortifications. Players are not blocked by this rule; `freezeOffline` still blocks both.
- `localRaidSpawns` (default Clans only, overridable in both modes) places hostile raids just outside the targeted player outpost when the countdown ends.
  They gather on the side facing their home, or at the next walkable spot round the outpost that keeps them out of every other town and outpost.
  The spot is always outside the outpost's walls, which its radius does not count, so nobody appears inside a closed ring of walls.
  Upcoming Events names the target outpost. Scheduled delays stand.
  Territorial rolls and immediate requests count down the straight-line trip from home at the campaign leader's unloaded speed.
  The final approach, gate fights and retreat run normally. Friendly visits and raids already marching are unchanged.
- Doors and gates of a base frozen by `freezeOffline` do not open for others, inn tenants excepted, and no button or open order works on them.
  Whoever stands in a house of it may still walk out: the door opens for them, after 3.3 game seconds of unlocking if it is locked when they plan
  their way (`LockSystem.PassesFrozen`, `WayOut`).
  Such a door shuts again, and locks if it was locked, once nobody is on the way out through it, whoever else stands there; it waits up to
  60 game seconds for the opener's animals still inside. The owner's own lock
  setting stays as it was. What it still has to do is kept until it is shut, in a save too (`Fixture.ShutBehind`, `CloseBehindDoors`). Known
  limits: a gate lets nobody but tenants out of a walled yard, an animal alone in a house opens no door, and somebody waiting right outside can
  slip in while the door is open for another.
- `raidScaling` (Clans only) raises the number of fighters a hostile raid tries to gather at launch. `outposts` (default) adds 50% of the
  usual force per additional player-built outpost the defending clan owns, up to 3x at five. An unattended shack counts. Hibernated outposts
  and pre-existing towns do not. `tier` adds 50% per [town level](game/factions-squads-towns.md#campaigns) of the target (1x to 2.5x).
  `off` keeps the usual size. Whole squads join as available. The minimum needed to launch, target eligibility and raid frequency stay the same.
  Plots shows the clan's outpost count and multiplier relative to the server's base raid size. The summary uses all outposts before filtering
  and spans their lowest to highest multiplier. Selecting an outpost shows its own multiplier. Both use the same rule as recruitment.
- `noOfflineWar` (`--no-offline-war`): prevents declaring war on (or starting unprovoked fights against) offline human factions and excludes offline allies from auto-joining as defenders ([war and peace](simulation.md#war-and-peace)).
- `offlineCagesOpen` (`--offline-cages-open`): an offline faction's locked cages, poles and peelers do not hold other factions' player characters
  ([offline cages](simulation.md#server-scaling)); server only: clients see the cage unlocked.
- In Clans, the camera leash is forced by default: a client that is not an admin (the host is one) keeps the leash with its own faction's
  characters as anchors, overriding the local switch; an admin follows its own setting. In Co-op, free camera is on by default (no leash).
  `noCameraLeash` (`--no-camera-leash`) frees every client's camera; `forceCameraLeash` (`--force-camera-leash`) forces the leash on.
- A dedicated server limits building moves: every client's build gizmo moves a building at most half its size, as the *Limit building move
  distance* setting does, which the client shows on and greyed (`WorldRules.LimitBuildingMoves`, protocol 43; the client clamps its drags,
  the server checks [town limits](game/buildings-production.md#placement) in Clans but leaves move distance to the client).
  `freeBuildingMoves` (`--free-building-moves`) leaves each client to its own setting; a server the
  Host game window starts (`--stop-with-host`) never limits them.
- `dyeAllGear` (`--dye-all-gear <off|per-item|on>`, default `per-item` in Clans, `off` in Co-op) sets how extra player gear marked `dont colorise` handles dyes for
  every client (`WorldRules.DyeAllGear`, protocol 80; *Dye all colourable player gear* is shown greyed and tagged "Overridden by host", for the
  host "Set when hosting starts"):
  `per-item` lets players enable dye per item while leaving extra gear undyed by default, `on` dyes it by default, and `off` honours
  `dont colorise` (and the server rejects enabling dye on exempt gear).
- `mutualWar` (`--mutual-war`) turns [mutual war](simulation.md#mutual-war) on at each world the server starts (`HubSettings.MutualWar`, a
  `MutualWarCommand` once per world); the host menu's Mutual war (`HostRequestKind.SetMutualWar`, `on` or `off`) switches it while playing.
- `pvpZone` (`--pvp-zone <names>`, needs `--listen`, Clans only; default Bast, `off` for none; inactive in Co-op) names the biome groups of the [PvP zone](simulation.md#pvp-zone)
  (`ServerScaling.PvpZone`), where human factions harm each other without a war and start none.
- `learnInPlace` reads blueprints and map items where they lie and keeps them from moving (`ReadBlueprint`, key 211; protocol 19;
  [Learn in place](game/loot-recovery.md#learn-in-place)).
- `vendorLeash` (`--vendor-leash <metres>`, 0-500, default 30 in Clans, 0 in Co-op) limits [shop squad pursuit and aid](simulation.md#shop-pursuit-meitou-only).
- `vendorRespawn` (`--vendor-respawn [hours]`, 0-2400, default 0 = off; bare flag or `true` = 12) gives a town shop a new vendor that many game hours after its own went ([vendor respawn](simulation.md#vendor-respawn-meitou-only));
  server only: clients see the new character.
- `dailyRestock` (`--daily-restock`) restocks NPC traders at midnight each game day
  ([daily restock](simulation.md#daily-restock-meitou-only)); server only: clients get the time left in the trade view (protocol 30).
- `perPlayerVendorCats` (`--per-player-vendor-cats`) gives each player faction its own share of a trader's purse; off, all share one, as in the game
  ([per-player vendor cats](simulation.md#per-player-vendor-cats-meitou-only)); server only: the trade view carries the seat's amount.
- `bossRespawn` (`--boss-respawn <hours>`, 0-2400, default 0 = never) makes a unique character again once it has been dead, imprisoned or unconscious that
  many game hours ([boss respawn](simulation.md#boss-respawn-meitou-only)); server only, not in `WorldRules`: clients see the new character.
- `bossLeash` (`--boss-leash <metres>`, 0-500, default 500 in Clans, 0 in Co-op) limits [boss and guard pursuit](simulation.md#boss-pursuit-meitou-only).
  The server alone decides pursuit and replicates the resulting movement.
- `maxKoMinutes` (`--max-ko-minutes <minutes>`, 0-1440, default 15 in Clans, 0 in Co-op) caps the knock-out timer for all characters in minutes at 1x speed (`0`: uncapped); recovery coma and blood-loss KO follow normal healing rules. Server only, not in `WorldRules`.
- `bossGuards` (`--boss-guards <factor>`, 1-10, default 1) multiplies the guards of a living unique character at home, and
  `bossGuardRespawn` (`--boss-guard-respawn <hours>`, 0-2400, default 0 = never) makes them again once they have been short that long
  ([boss guards](simulation.md#boss-guards-meitou-only)); server only, not in `WorldRules`: clients see the new characters.
- `nestRespawn` (`--nest-respawn <hours>`, 0-2400, default 0 = never) makes a wiped-out nest stand again as a new one after that many game
  hours ([nest respawn](simulation.md#nest-respawn-meitou-only)); server only, not in `WorldRules`: clients see its squads.
- `lootRespawn` (`--loot-respawn <hours>`, 0-2400, default 0 = never) lays a camp's missing items again and fills a town building's containers
  again, that many game hours after an item was first missed or a container first opened ([loot respawn](simulation.md#loot-respawn-meitou-only));
  server only, not in `WorldRules`: clients get the hour of a container's refill with its spot (protocol 31).
- `uniqueRespawn` (`--unique-respawn <hours>`, 0-2400, default 0 = never) puts a town's artifacts and its homes' special items back into its
  containers that many game hours after one was first missed ([unique respawn](simulation.md#unique-respawn-meitou-only)); server only, not in
  `WorldRules`.
- `barRecruitRespawn` (`--bar-recruit-respawn <hours>`, 0-2400, default 24 in Clans, 0 in Co-op) replenishes depleted non-unique bar recruit squads in living
  non-player towns that many game hours after first found short ([bar recruit respawn](simulation.md#bar-recruit-respawn-meitou-only)); server only,
  not in `WorldRules`.
- `barRecruitDespawn` (`--bar-recruit-despawn <hours>`, 0-2400, default 48 in Clans, 0 in Co-op) despawns unhired non-unique bar recruits in living
  non-player towns after that many game hours to free their slot ([bar recruit respawn](simulation.md#bar-recruit-respawn-meitou-only)); server only,
  not in `WorldRules`.
- `npcRedress` (`--npc-redress <hours>`, 0-2400, default 24 in Clans, 0 in Co-op) gives an NPC whose worn gear a player took new gear that many game hours
  later ([NPC redress](simulation.md#npc-redress-meitou-only)); server only, not in `WorldRules`.
- `bossRegear` (`--boss-regear <hours>`, 0-2400, default 72 in Clans, 0 in Co-op) re-gears emptied slots of a looted or partially looted unique boss that many
  game hours later unless kidnapped ([NPC redress](simulation.md#npc-redress-meitou-only)); server only, not in `WorldRules`.
- `blueprintRecovery` (`--blueprint-recovery <days>`, 0 or 1-60, default 0 = never) brings a lost one-time-loot blueprint back once that many
  game days after its last copy went ([recovery](game/loot-recovery.md#recovery)); server only, not in `WorldRules`.
- `noMeitouChatHighlight` (`--no-meitou-chat-highlight`) turns off the yellow chat name highlight and hover tooltip for players carrying a
  Meitou-grade weapon ([chat](#chat); on by default); server only, not in `WorldRules`.
- `noTakeovers` (`--no-takeovers`) keeps every town the version it is, whatever the world states say
  ([no takeovers](simulation.md#no-takeovers-meitou-only)); server only, not in `WorldRules`.
- `npcRelationsChange` (`--npc-relations-change`, Clans only) lets the relations between NPC factions change as in the original; without it they stay as
  they are in Clans ([fixed NPC relations](simulation.md#fixed-npc-relations-meitou-only)). In Co-op they always change normally; server only, not in `WorldRules`.
- `npcAllyTownFights` (`--npc-ally-town-fights`, Clans only) lets resident NPCs (such as Shinobi Thieves) defend allied players against the host town's
  guards as in the original; off by default in Clans so one player's crime in a city does not trigger a prolonged brawl between resident NPCs and town
  guards ([resident NPCs stay out of town guard fights](simulation.md#resident-npcs-stay-out-of-town-guard-fights-meitou-only)). In Co-op it is always on;
  server only, not in `WorldRules`.
- `noBossAssassination` (`--no-boss-assassination`) leaves the stealth knock-out and the kidnap of a sleeper no chance against a unique
  character ([no boss assassination](simulation.md#no-boss-assassination-meitou-only)); not in `WorldRules`: a seat is told per character
  (`CharacterSnapshot.BossImmune`, protocol 68).
- `reclaimNotice` (`--reclaim-notice <hours>`, 0-2400, default 24) is the notice a reclaim by [eminent domain](simulation.md#eminent-domain)
  gives a house's holder, and a landlord's notice to a tenant; server only, not in `WorldRules`: clients get it with the reclaim and lease views
  (`NoticeHours`).
- `noLandlords` (`--no-landlords`, Clans only; landlords are inactive in Co-op and single player) turns the landlord system off: no house of an outpost is a property of its own, nobody reclaims a house
  ([eminent domain](simulation.md#eminent-domain)) and nothing is rented out ([renting](simulation.md#renting)); `WorldRules.Landlords` tells clients,
  whose panels then offer no Rent out.
- `noRoadBuilding` (`--no-road-building`) blocks placing or moving exterior buildings within 25 m (`PlacementRules.RoadBlockMargin` = 250 world
  units) beyond any road's half-width (`WorldRules.NoRoadBuilding`, protocol 89); interior placements and non-obstacle camp items stay allowed. When
  active, build mode draws nearby roads and their no-build boundary strips alongside `TownRangeRing`, and the world map's Roads layer shades the
  clearance corridors.
- `maxHousesPerTown` (`--max-houses-per-town <n>`, 0-1000, default 1, 0 = no cap; Clans only) is the most houses one human faction may own or rent in one
  town ([house cap](simulation.md#house-cap)); disabled in Co-op and single player; server only, not in `WorldRules`: a refused purchase posts why.
- `charactersPerPlayer` (`--characters-per-player <n>`, 1-2048, default 10) is the character cap each human player adds to their faction in
  Clans mode (`ServerScaling.CharactersPerPlayer`, `WorldRules.CharactersPerPlayer`, protocol 55; also on the Host game page).
- `coopFactionSize` (`--coop-faction-size <n>`, 1-2048, default 30) is the shared faction's total character cap in Co-op mode
  (`ServerScaling.CoopMaxFactionSize`, `WorldRules.CoopMaxFactionSize`, protocol 55; on the Host game page in Co-op mode).
- `coopSquadSize`, `coopMaxSquads` (`--coop-squad-size`, `--coop-max-squads`, 1-2048, defaults 20 / 10) are the maximum members in one squad and
  the maximum squads a human faction may create in both Clans and Co-op modes (`ServerScaling.CoopMaxSquadSize` / `CoopMaxSquads`, replicated in
  `WorldRules`, protocol 55; the names are kept for compatibility; also on the Host game page in both modes).
- `interactionTime` (`--interaction-time <x>`, 0.01-100, default 1) scales how long picking a lock and cutting a lock or shackles with a tool take:
  each update works the lock for its time over x (`ServerScaling.InteractionTime`, `Lockpicking.Worked`). The bar fills at the new pace; a pick
  still rolls and trains once per roll, so a faster pick also trains faster. Server only: clients see the published bar.
- `motd` sends the new seat the greeting after its welcome on every join (`ServerMessage.Motd`, at most 4000 characters, protocol 22; optional verified
  `--discord-url` / `discordUrl` and `--kofi-url` / `kofiUrl` community link buttons added in protocol 165). On a
  Co-op server the client shows it in an Ok message box (with clickable link cards when Discord or Ko-fi links are set) once the world shows and no other box is open; a lost link joined again shows it only
  when its text or links changed (`MotdPrompt`). On a Clans server (`PlayerMode.FreeClans`) it opens a larger two-column modal (`"motd"`,
  `MeitouMotdWindow` in Meitou UI, `MultiplayerLayouts.Motd` in Faithful UI) with the MOTD and active server rules on the left, optional Discord and Ko-fi buttons (in the titlebar in Meitou UI, below the MOTD in Faithful UI), and a 12-slide
  Clans onboarding guide (`ClansGuideSlides`, embedded screenshots with forward/backward navigation and arrow keys) on the right; on the player's
  first join to a Clans server (`MultiplayerSettings.ClansGuideSeen` false) it opens even when the server set no MOTD, and `/motd` in chat
  reopens it on demand.

### World settings

**Engine** (not in the original). Code: `src/Meitou.Game/Multiplayer/ServerWorldSettings.cs` (the client), `ServerHostActions.cs`, `Host/SettingsLink.cs`,
`UserConfig.WorldSettings`, `HubHost.SendWorldSettings`.

The settings menu's rows that set the world (`UserConfig` properties marked `WorldSettingAttribute`) are the server's while the game plays on one, and
the host or an admin changes them while it runs.

- **To the clients**: `ServerMessage.WorldSettings`, a JSON object of all of them keyed as in `meitou.user.json`, once a client is seated and again to
  everyone after each change. The settings menu shows these values.
- **Mods' settings**: the mods' [server-wide settings](modding.md#registration-surface) go in the same object under `serverModSettings`, by mod id
  and key, each value its invariant text (`ServerModSettings`); a client sets them on its own mods and keeps the player's values aside
  (`RuledModSettings`). A mod or setting a client lacks is left out. **Verified** by `ServerWideSettingsTests` and
  `ModerationTests` (an admin passes, a player gets `NotAdmin`).
- **From the host or an admin**: `HostRequestKind.WorldSettings` (`NotAdmin` for anyone else), a JSON object of the changed settings, sent once
  the menu was left alone for 0.3 s, so a dragged slider is one request. The server takes all of them, the mods' included, or, when one cannot be
  read, none (`BadText`). `Busy` while a save or load runs: the client asks again a second later. A change the server had not
  taken when the link was lost is sent once the game joined it again.
- **Applied** between ticks through the table the settings menu uses in a game of one's own (`SettingsLink.WorldSettingActions`, `WorldSwitch.All`), only for
  the settings that changed, so a value a mod set on the world stays; the Gameplay page's and the offscreen world's settings each go as a group.
- **Kept**: a dedicated server saves its `meitou.user.json` (one on its host's computer needs a `MEITOU_DATA_DIR` of its own: the game writes the
  same file when it closes). A server started from the Host page shares its host's file, so there the host's game keeps
  the change, the host's or an admin's, in its own settings too, for the next game.
- **Not among them**: what a server is given when it starts (the faction limits, the dye mode and the other [server rules](#server-rules)).

### Server join rules

**Engine** (not in the original). Code: `Replication/Hub/HubRules.cs`, `ModerationFile.cs`, `src/Meitou.Game/Multiplayer/ServerRulesPrompt.cs`,
`MeitouServerRulesWindow.cs`, `MultiplayerLayouts.ServerRules`.

When `<data folder>/multiplayer/rules.txt` exists on the server and contains at least one rule (one rule per non-empty line, lines starting with
`#` ignored as comments, up to 50 rules of 400 characters; re-read whenever the file changes), the server sends `ServerMessage.ServerRules`
(protocol 93: SHA-256 hex hash of the rules, whether this identity already accepted that hash, and the rule lines) after the welcome. On a
player's first join (or whenever the file changes its hash), the client opens the rules modal (`"server-rules"`, after any moderator warning and
before the MOTD): rules appear sequentially with a 5-second reading pause before each next rule releases (and 5 seconds after the final rule),
each rule must be individually checked, and once all reading intervals finish the player must type "I understand" (in their language or English)
to enable Accept (or click Leave server to disconnect; Esc does not dismiss). Accepting sends `ClientMessage.RulesAccepted` with the hash, recorded per identity alongside moderation. While a joining
player has not yet accepted the current rules, their seat stays away (`PlayerSeat.AwaitingRules`), departed characters do not return to the world,
unattended non-departed characters stay held (`JoinHold` without the 2-minute timeout), and gameplay commands, chat, quick commands and voice
from the seat are ignored until acceptance. Returning
players see a note that their characters are frozen and safe until they accept. `/rules` in chat reopens the server's rules read-only. Metal runtime
is untested beyond compilation (`-p:MeitouMetal=true`).

### Hosted rules

**Engine.** Code: `src/Meitou.Game/Multiplayer/ServerRules.cs` (the table), `ServerRulesPage.cs`.

`ServerRules.All` is the one table of the rules a game hosted from the title can set: each with its launch flag, kind (switch, number, text),
range, the server's default and its scope. The Server rules page lists it, `ServerRules.Invalid` checks the numbers, `outpostUpkeep` prices and `hubCosts` JSON when Host is pressed (the
page opens on the first bad one) and `ServerRules.Arguments` turns the set rules into the server's launch flags. Values are kept by the rule's
`meitou.server.json` key under `multiplayer.rules` in `meitou.user.json` (a switch `"true"`, a number or text as typed; unset: the server's
default). The keys older builds kept directly under `multiplayer` (`freezeOffline`, `noOfflineRaids`, `freeCamera`, `mutualWar`, `learnInPlace`,
`interactionTime`, `motd`) are moved there the first time the window opens (`ServerRules.AdoptOlderSettings`).

- **Both modes**: [`spawnTowns`](dedicated-server.md#server-config), `motd`, `noCameraLeash` ("Free camera"), `interactionTime`, `vendorRespawn`, `vendorLeash`, `dailyRestock`,
  `bossRespawn`, `bossLeash`, `bossGuards`, `bossGuardRespawn`, `nestRespawn`, `lootRespawn`, `uniqueRespawn`, `barRecruitRespawn`, `barRecruitDespawn`, `npcRedress`, `blueprintRecovery`, `noTakeovers`, `npcRelationsChange`, `noBossAssassination`, `noRoadBuilding`, `releaseNormalSpeed`, `releaseNormalSeconds`, `noVoice`, `voiceRadius`,
  `noMeitouChatHighlight`, `noFeedbackSaves`, `localRaidSpawns`, `outpostUpkeep` (0 by default in Co-op), [`logoutNearEnemies`](simulation.md#logging-off).
- **Clans only** (they act between factions of different players, of which co-op has one): `freezeOffline`, `noOfflineRaids`, `noOfflineBreakIns`, `raidScaling`, `noOfflineWar`, `offlineCagesOpen`,
  `mutualWar`, `pvpZone`, `noSparring`, `sparringXp`, `warOpenReinforcements`, `maxCoalitionFactions`, `bossLootClaimSeconds`, `perPlayerVendorCats`, `noLandlords`,
  `reclaimNotice`, `maxHousesPerTown`, `offlineUpkeep`, `noPlayerShops`, `hideSpeedVoters`, `localHiddenSlots`, `sharedHiddenSlots`, `chatLocalRadius`, `learnInPlace`, `clanProgression`, `hubRestoration`, `adminHubTier`, `chatTitles`, `hubCosts`. While the Host page's mode is
  Co-op these are greyed, read "Clans only", keep their values and are not passed to the server. With a clans game's save selected (its clans
  file's mode, `MultiplayerDialog.SaveIsClans`) the Host page's mode is Clans and Co-op is greyed, as the game stays in clans.
- **Not on the page**: the port, transport, mode, admin password and the character caps (the Host page has them), `pauseWhenEmpty`,
  [`startStats`](dedicated-server.md#server-config), `freeBuildingMoves` and `forceCameraLeash` (a hosted server stops with its host, never limits building moves and forces the leash unless
  Free camera is on), and the network and prebake options.

## Chat

**Engine** (not in the original). Code: `Replication/Hub/HubChat.cs`, `Replication/Protocol/HubProtocol.cs` (`ChatChannel`, `ChatRefusal`, `ChatLine`),
`ReplicaLink.SendChat`, `src/Meitou.Game/Multiplayer/ChatBox.cs`, `ChatLog.cs`, `ChatPings.cs`, `ChatLocation.cs`, `ChatHelp.cs`, `FaithfulChatPanel.cs`,
`MeitouChatPanel.cs`.

- **Wire.** `ClientMessage.Chat` (11): a `ChatChannel` byte (0 Global, 1 Local, 2 Faction, 3 Coalition, 4 Custom, 6 Whisper; protocol 64, Whisper in 142, Trade removed in 146) and the text (plus custom channel id for `Custom`, recipient name for `Whisper`, and optional item links). The hub sends `ServerMessage.Chat` (7: channel,
  sender's name, sender's tag, text, a flags byte with bit 0 admin, bit 1 Meitou carrier, bit 2 HUD announcement and bit 3 the sender allows translation (protocol 138), then the speaker's `CharacterId`, none when the sender has no character selected or on whispers, custom id/name or whisper recipient, item links (protocol 137), last the line's number, protocol 138,
  [chat translation](#chat-translation)) to the audience, or `ServerMessage.ChatRefused` (8: a `ChatRefusal`, 1 muted, 2 no speaker, 3 too fast, 4 bad text, 5 no coalition, 6 not in channel, 7 player not found, 8 cannot whisper self) to
  the sender alone. Read and answered in the hub's message pump, apart from the frames and the world events and not a command (no `CommandTable` key), so it
  works while the world is paused.
- **Sender.** Taken from the connection, never the message: the seat's name (`PlayerSeat.Name`) and the identity (mute, rate). The identity never goes on the
  wire: the line's tag is the first 8 bytes of an HMAC-SHA256 of it under a key the hub draws at start, in hex, so a player keeps one tag for the server's run
  through renames and reconnects. Bit 0 of the flags byte is set when the sender's connection is an admin's at send time (`HubClient.IsAdmin`; the host's
  always is). Bit 1 is set when `HubSettings.MeitouChatHighlight` is on (default; `--no-meitou-chat-highlight` turns it off) and any living controllable
  character of the sender's faction has a Meitou-grade weapon in its inventory (equipped, grid or bags) or the seat holds one on the mouse.
- **Checks**, in order: an unknown channel, more than `HubProtocol.MaxChatChars` (300) UTF-16 characters, or nothing left once control characters are made
  spaces and the ends trimmed (`HubModeration.OneLine`) is `BadText`; a muted identity (`HubModeration.IsMuted`) `Muted`; Local without a speaker `NoSpeaker`;
  the rate `TooFast`: per identity `HubSettings.ChatBurst` (5) messages at once, one back each `ChatRefill` (2 s), kept by identity so a reconnect does not
  refill it. A refused message spends no rate.
- **Count.** Each delivered line adds one to `HubStats.ChatLines` and its Unicode code points to `ChatCharacters` (the dashboard's Server load
  and the `hub` log line, [dedicated server](dedicated-server.md#web-administration)); a refused line and the server's own lines add nothing.
- **Audience**: the seated clients (`ClientPhase.Active`), the sender among them on every channel. Global: all (respects opt-out when allowed). Faction: those whose seat plays the sender's
  faction (`PlayerFaction.Index`, at send time). Coalition: seated clients whose faction is in the sender's active coalition (refused with `NoCoalition` if not in one). Local: the speaker is the first character of the sender's `PlayerSeat.Selection` that lives
  (`CharacterTable.IsAlive` and not `MedicalState.Dead`) and is of the seat's faction; each client whose seat's faction has a living player character within `HubSettings.ChatLocalRadius`
  (`--chat-local-radius`, default 2250 world units, the camera leash's `KenshiCamera.LeashRadius`; X/Z distance, from the last publish) of the speaker gets the line once. The camera (`ViewPosition`) never counts; a client out of range
  gets no payload. In `SharedCoop` every seat plays the player faction and the speaker is one of its characters, so Local reaches every seated player and
  differs from Global only in needing a speaker; it separates players in `FreeClans`.
- **Bubbles** (**Observed** in `HubChat`, `ChatLog` and `SpeechBubbles`): every line carries its speaker, the sender's first living selected character
  (`HubChat.Speaker`; none without one, and a Local line is then refused), which on Local is also the range's centre. Each recipient sees the sender's
  latest line, whatever its channel, above that character (while it is drawn for them, or even when hidden indoors on Local), full for 12 s, then fading over 3 s; its text is drawn literally
  (`#` doubled, never a colour tag) in the channel's colour as the chat tags it, its mentions and shared places in theirs, an admin's like anyone's.
  Ignoring the sender or loading a world clears the bubble.
- **Kept**: nothing on the server; a player sees what was said while seated. The server's log prints each delivered message with its channel, sender and
  audience size.
- **Typing** (`ChatBox`, `PlayerInterface.Chat`): shown while the game plays on a server (`HostMenu.Connection`) and the HUD is up
  (`HudComposer.HardHidden`: not hidden, on the title, in the character editor, in a conversation or in settings over the HUD), and in the Meitou UI only
  while the HUD's docks are (`HudComposer.DocksHidden`: not in build mode). `OpenChat` (Meitou's
  own input action, default Enter, rebindable) starts typing while shown and seated, with no modal window open and no text box focused, after the windows'
  own keys (`PlayerInterface.UiKey`: a window's focused or default button still takes Enter); the open key's own character is dropped. While typing every key is the chat's and `UiEditing` is true, so the game's shortcuts, camera keys and mods' chords wait: Enter
  sends (empty: just closes), Esc cancels, Tab / Shift+Tab cycles the available channels (Global, Local, plus Faction when another human belongs to
  the viewer's faction, plus Coalition while in a coalition; kept between messages, falling back to Global if a channel becomes unavailable), except with the caret at the end of a word that starts with `@` (the `@` opening the draft or after a space): then it completes the word to the first held seat's name (`ChatCompletion`: the latest snapshot's seats but the server's and the own, alphabetical, any case) that starts with what was typed, plus a space, and each further Tab (Shift+Tab back; Down and Up the same) swaps in the next match until another key is pressed; no match, nothing happens. While the caret ends such a word, or a cycle runs among several names, a drop-down under the panel (in the Meitou UI over the typing line when its dock is anchored to the bottom) lists up to six matches (the Meitou UI marks each `[online]` in the monospace font), the one Tab puts next (or put last) highlighted; the wheel scrolls three lines per step and Page Up / Page Down seven (the Faithful panel's page, with one line of overlap). New messages keep the current page in place. Left,
  Right, Home, End, Backspace and Delete edit (a surrogate pair is one character), Ctrl+V pastes on one line. Typing ends when a modal window opens or the link
  goes. Any Unicode text, at most 300 characters; characters beyond the BMP (emoji from Win+.) arrive whole, as their surrogate pair
  (`TypedCharacters`: GLFW's character callback, as Silk.NET's `KeyChar` cuts them to one UTF-16 unit, 😎 U+1F60E to U+F60E).
- **`@location`** (`ChatLocation`, client side): on sending, each `@location` (any case, the next character no letter or digit) becomes the sender's
  camera pivot as the world map's cursor readout writes a position (`WorldMap.FormatCoords`: `X: <x>, Z: <z>`, whole world units); the message is then cut
  to 300 characters. A received line's positions written so (on the map) are shared places (`ChatLocation.FindAll`, kept with its mentions as
  `ChatMention.Place`): drawn in the other mentions' teal, in the Meitou UI underlined as a link that opens the Overview's map centred on the place
  (`ChatBox.ShowPlace`; the chat panel and the Overview's chat history). The world map of both styles marks the newest 8 different ones in the log
  (`WorldMap.AddChatPlaces`), labelled with the sender; on the Meitou map a click on one opens the pin editor with it as a new pin named
  "<sender>'s location". They go with their line, fade out over 10 s once it is 5 minutes old, and go at once when their sender leaves the server; a
  place opened from a chat link stays marked at full strength until the Map tab closes.
- **Item links** (`ChatItemLink`, `ChatBox.TryDropHeldAt`): dragging and dropping a held item onto the chat panel returns the item to its slot,
  opens typing if closed, and inserts a bracketed link with the item's quality in front of its name (e.g. `[Edge Type 2 Falling Sun]`,
  `[Masterwork Samurai Armour]`, or `[Foodcube]` for ungraded items; up to `HubProtocol.MaxChatItemLinks` = 4 per message). The wire protocol carries
  the item fields alongside the chat text (`ChatLine.Items`, validated by `HubChat`), drawn in the mention teal (`ChatInk.OtherMention`) and
  underlined in the Meitou UI; hovering over an item link in the Meitou chat panel or Overview chat history shows the full item tooltip and pauses
  chat scrolling so incoming lines do not scroll the link away.
- **Lines** (`ChatLog`): arrivals cross from the receive thread through a queue (`ReplicaConnection.TryTakeChat`); the newest 200 are kept. The log and the
  ignores start over when the game leaves its server or plays another (a reconnect to the same address keeps them). A refusal shows as a notice.
  A message reads `[G] [hh:mm:ss] Name: text`: the first letter of its channel's name in brackets in the channel's colour (`ChatInk.Letter`; the Meitou
  UI names the channel in a tooltip on it), the time it arrived on this computer's clock on the 24-hour clock in a muted colour (`ChatEntry.Time`,
  `ChatInk.TimePrefix`; the wire carries no time), the sender's name (the server's orange, an admin's blue, a Meitou carrier's yellow,
  `ChatInk.NameOf`; the Meitou UI says why in a hover tooltip, `ChatInk.NameTooltip`) and the text; a notice has no letter. Prefixing a player message with `#` shouts it
  (`ChatLog.TryShout`, client-side): the `#` is stripped, the text uppercased, and in the Meitou UI drawn at 1.1x font size and bold (and the overhead
  speech bubble uses the large font, 1.2x). The
  Meitou UI draws the letter and the time in a monospace system font (`DebugOverlay.SystemMonoFont`: Consolas, DejaVu or Liberation Mono; the UI
  font when none is installed); the Faithful UI in its own. The tip and `/help`'s lines have no time.
- **Joins and leaves** show as notices ("Host and join", "Join and leave"). When this game's seat first joins a server (not again on a reconnect to it),
  a tip follows its join notice: `@name`, `@location` and `/help` (`ChatHelp.Tip`). The tip and `/help`'s lines are drawn in the names' colour.
- **The server's line** (`HubChat.Announce`, `ReplicationHub.Announce`): the web console, `server-say <text>` ([Moderation](#moderation)), RCON `say <text>` ([RCON](dedicated-server.md#rcon)), or an F10-authenticated admin's `/announce <text>` or `/say <text>` in chat sends the text, one
  line of at most 300 characters, to every seated client as a Global line with the sender `Server`, an empty tag and the admin and HUD announcement flags.
  Both HUDs show it for 10 seconds before fading, even with chat hidden. It has no rate. No player's line has an empty tag: a client names
  such a line itself ("Server", translated), shows it whatever the player ignores, and `/ignore` does not collect it.
- **Player quicksaves** (`ServerScaling.PlayerQuicksaves`, `--player-quicksaves`): while the server turns it on, a line that is only
  `/quickload` or `/quicksave` (any case, any channel) is not delivered: it runs as that kind's quick command ("Host and join") for the seated
  sender, at the tick's end, in the players' own slot (`QuickSave.PlayerQuicksaveName`, never the host's quicksave) and in Clans only for an
  admin's. It spends the chat's rate, and a muted player's is answered `Muted` or `TooFast` as its chat would be
  (`HubChat.QuickCommandChecked`); the gate and the carrying out are the host's, under "Host and join". The endings worth hearing reach the
  player as chat notices (`ChatLog.TakeQuickAnswer`, the notices' colour): a save written, failed, found busy or refused in Clans, a load found
  busy, refused in Clans or with no player quicksave to load; a load that ran says nothing, the world visibly rewinds. While the server keeps it
  off, the line is chat text like a `/say` from one who may not announce.
- **Channel shortcuts and whispers** (protocol 142): `/g` (`/a`, `/all`, `/global`), `/l` (`/local`), `/f` (`/faction`), and
  `/c` (`/coalition`) switch the active sending channel immediately when followed by a space while typing, or on Enter (sending any following text
  directly to that channel). `/w <player> <message>` (`/whisper`, `/tell`) sends a private whisper (`ChatChannel.Whisper`) delivered only to the
  sender and the uniquely matched online recipient (supporting quoted names, multi-word online names, Tab completion of recipient names, `@location`,
  and item links; never shown as an overhead speech bubble and not published to `AdminChat`). `/r <message>` (`/reply`) replies to the last player
  who whispered you (typing `/r ` expands to `/w <player> `). Whispers show in every channel view as `[W] [hh:mm:ss] From/To Name: text` in
  lavender-pink, respect `/ignore`, and ring a ping chime on incoming messages; in the Meitou UI, an incoming whisper's `From Name` is underlined
  and clicking it opens chat prefilled with `/w <sender> `. The Channels popup can show or hide a dedicated Whisper tab in both HUD styles;
  its visibility is remembered locally without changing private delivery or existing views. It is read-only: plain text there is not broadcast;
  private commands and reply actions still work.
- **Ignores and local commands** (this player's own, never sent as chat): `/help` lists the `@` words and commands (`ChatHelp`; `/announce` and `/say`
  only for an admin, `ReplicaConnection.IsAdmin`), `/players` opens the roster, `/motd` reopens the server's MOTD (and Clans guide on a Clans
  server), `/rules` reopens the server's join rules read-only, `/unstuck` triggers [Unstuck](#unstuck) for the
  selected character(s), `/ignore <name>` ignores the senders of that name (any case) among the lines kept, by tag, and drops their
  lines; `/unignore <name>`; `/ignored` lists them. Any other text starting with `/` is sent as a message. A server restart gives new tags.
- **Drawing**: in the screen's top-left corner by default, with compact channel filter buttons along the top (`All` by default, plus `Global`, `Local`,
  `Faction` only when another human belongs to the viewer's faction, and `Coalition` only while in an active coalition; clicking a channel also switches
  the active sending channel, leaving a faction or coalition resets a hidden view back to `All`, and non-presence system notices stay visible in filtered views) over the newest
  lines, which never fade (Faithful 8, Meitou as many as fit the box); while
  typing it shows the scrollback over the typing line (the channel, the draft and its caret, or a hint). Faithful: `MultiplayerLayouts.Chat`
  (default `0.22 x 0.18` of the screen, `Kenshi_FloatingPanelSkin`, `Kenshi_TextboxStandardText`, `Kenshi_Button1` tabs packed left when optional
  tabs are hidden) added to the frame's controls; the top-right `-` button collapses it to a compact `Chat` pill (pulsing gold on unread messages
  and starred on pings) and the bottom-right `//` grip drags to resize it (`UserConfig.FaithfulChatWidth` / `FaithfulChatHeight`, clamped to
  `220x96` px up to `65% x 60%` of the screen); the voice HUD, `@name` drop-down and channels popup follow the panel's bounds; `#` doubled
  (`MyGuiColours.Literal`). Both UIs share `UserConfig.ChatCollapsed` and the rebindable `ToggleChat` hotkey (unbound by default), and temporarily
  expand while typing or with the channels popup open. Meitou: `MeitouChatPanel` in
  the HUD's dock pass (hidden with the docks, so also in build mode), the text drawn as it is, in the `chat` dock's box that HUD Edit Mode places, scales,
  resizes, fades (its opacity, 20-100%, whole while typing) and hides (a hidden chat still shows while typing); the same code on Metal. While typing, the Meitou panel holds the whole scrollback
  (as far back as puts the oldest line at its top), glides to each scroll (Kit's scroll easing, `ChatScrollback`) and shows Kit's scrollbar in its right padding when the
  lines overflow; only the channel buttons and the shared places' links take the mouse. The Faithful panel pages the 8 lines without a bar.
- **Mentions and pings** (`ChatPings`, **Observed**): every `@` followed by a held seat's name (the latest snapshot's seats but the server's; any case,
  the longest name that fits, the next character no letter or digit) is a mention, drawn soft teal (`ChatInk.OtherMention`) for every player. One of
  this player's seat name (`Welcome.Seat`) in a player's or the server's line is drawn gold (`ChatInk.Mention`), in the Meitou panel and history also
  bold and underlined, and plays `Notifications`/`Thing_Complete` once per frame and flashes the chat for 1.5 s (Meitou: the plate warms toward paper
  in three pulses; Faithful: the panel is tinted gold). A ping in a channel the panel's view hides marks that channel's tab unread (Meitou: a gold
  dot in its corner; Faithful: the caption gold and starred) until that tab or All is picked or the game leaves the server; the history window's tabs
  keep no mark. Any incoming message from another sender (or the server) on an unopened tab pulses that tab (and the `+` overflow button when
  hidden) warm gold in real time (continuing while paused, without sound or panel flash) until that tab or All is opened, the channel is left, or
  the game disconnects; `All` never flashes. The player's own lines never ping (their mentions stay teal). Interface settings' Chat pings
  (`UserConfig.ChatPings`, default on) mutes them; an admin's line (`ChatLine.IsAdmin`, so also the server's) pings anyway. Client-side only.
- **Custom chat channels and Global opt-out** (protocol 103): admins and (when `--player-chat-channels` / `playerChatChannels` is on) players
  create persistent channels (`ChatChannelsFile`, `HubChatChannels`). The hub loads the roster at startup and
  on RCON `channels reload`; message delivery never touches disk, and mutations write atomically (refusing to overwrite an unreadable file).
  - **Access and flags**: `ChatChannel.Custom` (4) carries a server-assigned channel id (`VarUInt`) and display name (`String`). Channels support
    public access, optional salted SHA-256 passwords, and invite-only access; admin-created channels may set `defaultJoined` (enrolling players
    without listing every identity) and `allowOptOut: false`. Server admins always see every channel, bypass password/invite/kick checks, and can
    invite, kick, change settings, or delete any channel; non-admins can never kick the host or an admin.
  - **Global opt-out**: when `--global-chat-opt-out` (`globalChatOptOut`) is enabled, players may leave and rejoin Global chat; leaving excludes
    regular player Global lines (`ChatRefusal.NotInChannel` on send) while server announcements (`Announce`, `server-say`, RCON `say`, `/announce`)
    still reach every seated client.
  - **Membership, bubbles and opt-outs**: custom messages carry `ChatLine.Speaker` and are sent only to seated members, matching the existing
    Faction and Coalition speech bubble precedent (only members see overhead bubbles). Leaving or opting out of a channel removes its lines from
    the `All` view (in both the chat panel and Overview chat history), prunes its active overhead bubbles, and remembers the opt-out per server in
    `meitou.user.json` (`MultiplayerSettings.ChannelOptOuts`).
  - **UI and commands**: both `MeitouChatPanel` and `FaithfulChatPanel` pack joined tabs cleanly with a `+` button (showing overflow count and
    unread ping mark) that opens the popup list of public, joined, invited, and opt-outable channels (password-protected and invite-only channels
    stay hidden from non-members and non-admins until invited or joined via slash command; owners still see channels they manage) with `Join`,
    `Leave`, and `Hide` buttons. When the player can create channels (admin or `--player-chat-channels`), the popup also exposes channel creation
    (`MeitouChatPanel`: inline name, optional password, and invite-only toggle; `FaithfulChatPanel`: `Create` button opening a prompt for public or
    invite-only creation; created channels never set `defaultJoined`). Custom speech bubbles use the channel's tab color. When `--player-chat-channels` is enabled, a non-admin running
    `/join` on an unknown channel creates it as a personal channel. Slash
    commands handle `/channels [list]`, `/join` (`/j`), `/leave` (`/part`, `/hide`, `/optout`), `/create` (`/ccreate`), `/delete` (`/cdelete`),
    `/invite` (`/cinvite`), `/kick` (`/ckick`), `/password` (`/cpass`), and `/channel <invite|default|optout> <name> <on|off>`. RCON `channels`
    supports listing (`--json`), `add`, `set`, `delete`, `allow-players`, `global-opt-out`, and `reload`.
- **History** (Meitou UI, `MeitouChatHistory`): while the game plays on a server the Overview's DIALOGUE tab has a Dialogue / Chat switch; Chat lists
  every line kept, laid out as in the panel (`ChatRows`), under a search box (keeping lines whose sender or text holds the query, any case) and the same
  channel filter buttons (`All` by default), with the match count. It follows the newest line while scrolled to the end. The Faithful UI's DIALOGUE tab has no chat view.

**Verified** for the server's line (2026-12-13, a `--server --no-gpu --new-game` run and a `--connect --headless` client, Faithful UI): `server-say`
with a text was delivered to the one seated client, whose chat showed the line from `Server` in Global and whose message box showed the text; with
no text it was refused as `BadText`. **Observed** (2026-12-14, the same setup with four `--bots` and a `--headless` client in the Meitou UI, typed into
by a local control command; and a `--low-end` client for the Faithful UI): the `@name` drop-down in both styles, the `[G]`/`[F]` letters and time
(in Consolas in the Meitou UI) and the mentions drew as described; an `@location` line's link opened the map zoomed in on the place, marked with the
sender's name, and a click on the mark opened the pin editor prefilled. The rest is only built (Release, and the `MeitouMetal` build): an admin's blue
name, the channel tooltip and Metal have not run against a live server; the control channel's only chat command is `server-say`.

### Chat badges

**Engine** (Meitou only). [Clans progression](dedicated-server.md#clans-progression) uses protocol 155. Debug command 310 selects a Hub tier on admin connections when `adminHubTier` is enabled. Published sites carry the live town radius multiplier for build limits.
**Observed** in `CommandTable` and `ProgressionView`. Protocol 173 publishes the [arena](dedicated-server.md#hub-arena) board,
personal NPC rewards and cooldown. Key 311 takes a player's arena order. Key 312 requires admin access.
Only the server keeps account keys, clan IDs and persistent fighter serials.
Seat command 309 requests a delivery,
charter or style change. Only the current seat receives its `ProgressionView`. One byte after chat flags carries the server's emblem (low three bits)
and color index. The HUD draws the icon before the unmodified name. Orange server, blue admin and yellow Meitou names retain priority.

Admins grant or revoke any built-in title (**Inquisitor**, **Noble**, **Unbroken**, **Veteran**, **Distinguished Veteran**) from
F10 → Tools → `/titles...`, or grant/revoke built-in and custom titles with `/granttitle <title> <player> [#RRGGBB]` and
`/revoketitle <title> <player>` (and matching RCON commands).
Commands accept `inquisitor`, `noble`, `unbroken`, `veteran`, `distinguished-veteran`, or any quoted/unquoted custom title (prefix with `custom` to
disambiguate a custom title matching a built-in key; optional `#RRGGBB` hex color on grant; up to 40 characters and 32 custom titles per identity)
with a unique connected name or explicit player identity.
Custom titles have no chat icon, apply their optional hex color to the sender's name (below server/admin/Meitou priority), and appear in the name
hover tooltip and `/titles` picker. Protocol 177 carries custom title metadata on `ChatLine` (when badge ID is `ChatBadge.Custom = 6`) and
`ProgressionView.CustomTitles`.
The server checks admin rights, the Clans mode and `chatTitles`.
Awards are free, bound to the identity in this world's save and independent of clan membership. Granting leaves the current
selection alone; revoking clears any active lease or selection of that badge. `/titles` (or `/title`), or the compact insignia button on the chat
panel's top bar (in both `MeitouChatPanel` and `FaithfulChatPanel` when `chatTitles` is enabled), opens a cancellable modal dialog
(`TitlesWindow` / `MeitouTitlesWindow`) listing only currently available titles and active-badge controls above the faction unlock requirements
(distinguishing finished steps from remaining ones). Hovering the badge or name explains the title and name color in either HUD.

`/titles` rents each faction badge for 1 real day (24 real hours) per member and clan. Leaders spend clan funds. Switch freely between paid badges.
Switching or hiding cancels renewal without losing paid time. Only the selected badge can renew, by opt-in, one real day at a time
while present, with no arrears. Badges give no gameplay privileges.

- Inquisitor (flame, 25,000 cats / real day) requires +50 Holy Nation relations, Humans only (Human race group `42900-rebirth.mod`: Greenlander / Scorchlander)
  with no living clan member matching `DialogueSystem.HasRobotLimbs` (robot race or fitted prosthetic), one CPU Unit once (unlocked in the selected
  character's main inventory or worn backpack grid when confirming the rental), and delivering an unclaimed Holy Nation bounty paying over 50,000
  cats to High Lord Phoenix (`17225-Dialogue.mod`). Losing eligibility suppresses the icon and cancels renewal.
- Noble (wing, 50,000 cats / real day) requires ten distinct unpaid recruit transfers (select the recruit near a Slaver Boss `54572-rebirth.mod` or
  Slave Trader `5288-gamedata.base` with another free clan member present; lasting IDs prevent reuse), delivering an unclaimed United Cities bounty
  paying over 50,000 cats to Emperor Tengu (`51751-Dialogue.mod`), and a one-time 250,000 cats charter. Each transfer needs confirmation.
- Unbroken (Shek circle, 25,000 cats / real day) requires a hostile raid reaching the clan outpost, fighting players and ending in defeat (a surviving controlled
  character must be in the outpost and fighting or within two simulation minutes of combat), delivering an unclaimed Shek Kingdom bounty paying over
  50,000 cats to Esata the Stone Golem (`43159-Dialogue.mod`), and delivering both High Lord Phoenix and Emperor Tengu alive to Esata (tracked
  individually in `ProgressionView.Proofs`). Delivering High Lord Phoenix alive also pays and satisfies his >50,000 cats Shek bounty.

`ClanProjects.Maintain` refreshes seat views once per UTC second for server performance; `TitlesWindow` overlays optimistic state for free toggles
(wearing awarded/leased titles, hide, ink color, turning off renewal) until the server snapshot catches up, keeping other live fields fresh and
sending sequential `Selection`/`Quote` values for back-to-back clicks. Each requirement step
shows an `(i)` hover tooltip explaining exact mechanics and live leader-delivery state. **Verified** faction, race group, leader and bounty records
against the base install (`gamedata.base`, `Newwworld.mod`, `Dialogue.mod`, `rebirth.mod`).

**Verified** in the base game by following the holy, empire and Shek banner swaps through the building parts to the material
texture maps and inspecting their decoded DDS channels. The marks in `data/buildings/materials/banners_{holy,empire,bone}_diffuse.dds`
are painted into the color channels. The first two are light on dark fabric and the Shek mark is dark on light fabric.
**Engine**. The client embeds the three banner designs and two service awards as SVGs in `assets/badges`. `BadgeGlyphs` rasterizes them at the current
font size for both UI styles. They use the same color as the player's name.

### Chat translation

Meitou's own, off by default; the server's admin picks a service and pays for it ([machine translation](formats/localisation.md#machine-translation)).

- **Server** (`HubChatTranslation`): `--chat-translation libretranslate|google|azure` with `--chat-translation-url` (LibreTranslate's server,
  or Azure's endpoint), `--chat-translation-region` (Azure) and the key in `chatTranslationKey` (file-only) or `MEITOU_CHAT_TRANSLATION_KEY`;
  without a key Google and Azure stay off. A line goes out at once as it was said, numbered (`ChatLine.Id`, 0 when the server does not
  translate). If its channel is one of `--chat-translation-channels` (default `global,local`) and its sender allows it, it is translated off the
  tick once into each language its readers told (not the sender's) and sent to each of them who shows translations and still reads that
  language (`ChatTranslated`: the line's number, the text, the service). Mentions (`@name`), links and a shout's `#` stay as they are. A text
  said again is not sent again (the last 2,000 kept); at most 32 lines are under way. `--chat-translation-daily-chars` (default 16,000, a month
  within Google's free 500,000; 0 no limit) caps the characters sent a UTC day, each language counting the line again; past it lines go
  untranslated and the log says so once a day. The hub's log line counts the characters sent (`ChatTranslatedCharacters`).
- **Client** (Interface settings): *Translate my chat messages* (off: the server never sends the player's lines to the service) and *Show chat
  translations*; both on by default and sent with the game's language (`ChatTranslation`) on joining and on every change. The roster's
  `ChatServerFlags.Translation` makes the chat say once that the server translates and how to opt out (with Google's attribution when it is
  Google's, `TranslationByGoogle`). A translated line replaces the shown one (and its speech bubble), its sender shown as "name (translated)";
  the name's tooltip holds the original.
- **The player's own service** (Interface settings, *My translation service*, the same rows as [machine translation](formats/localisation.md#machine-translation),
  with a *How to set it up* link to the wiki's guide, kenshiwiki.com/meitouclient/translation): for a server that does not translate, or in
  place of one that does. `ChatLineTranslation` translates each other player's line whose sender allows it (`ChatLine.MayTranslate`, set by the
  hub from the sender's *Translate my chat messages* whatever the server's service) into the player's language, one request at a time, a text
  said again answered from memory, within the shared daily limit. The server's `ChatTranslated` lines are then ignored, and the server is told
  the player does not show translations, so it spends nothing on them. While the player's service does not translate (it needs a key it was
  not given, gave up after six failures in a row, or used up the day's limit: `ChatLineTranslation.Working`), the server is told again and
  its translations stand in.

## Proximity voice chat

**Engine** (not in the original). Code: `Replication/Hub/HubVoice.cs`, `Replication/Protocol/HubProtocol.cs` (version 62: `ClientMessage.Voice` 12,
`ServerMessage.Voice` 10, `VoicePacket`), `src/Meitou.Game/Audio/AudioCapture.cs`, `VoiceMixer.cs`, `src/Meitou.Game/Multiplayer/VoiceChat.cs`,
`MeitouVoiceHud.cs`, `FaithfulVoiceHud.cs`.

- **Codec and capture**: 24 kHz mono, 20 ms frames (480 samples) captured via OpenAL Soft (`ALC_EXT_CAPTURE`, loaded only when audio is active)
  and encoded with Opus (`Concentus` 2.2.3, VOIP mode, 24 kbps, up to 512 bytes per frame; 0-byte payload marks end of speech).
  Concentus writes no FEC copies at these settings even with `UseInbandFEC` on (**Observed**: same packet sizes at any expected loss, and an FEC
  decode equals PLC).
- **Transport**: sent through `IConnection.TrySendUnreliable` (`DeliveryMethod.Unreliable` on UDP without consuming the reliable ACK window;
  `k_nSteamNetworkingSend_Unreliable | k_nSteamNetworkingSend_NoDelay` on Steam P2P with a single-chunk `Unreliable` framing byte; queue-capped
  fallback on TCP).
- **Server routing (`HubVoice`)**: while a player speaks, the tick thread renews who hears it every 50 ms (`VoiceRoute`; works while paused) and
  the transport's thread relays each frame by it on arrival (`IConnection.UnreliableReceived`), so a tick's length adds no delay or bursts. The
  first frame, and every frame on TCP and loopback, goes through the tick thread. Server-muted identities (`HubModeration.IsMuted`)
  are dropped, and a per-identity token bucket (75 burst, 60/s refill) caps floods. Speaker is the sender's first living selected character (falling
  back to the faction's first living character). Relayed to seated clients (excluding sender) whose camera view (within 1.5x radius) or active speaker
  is within `--voice-radius` (default: same as `--chat-local-radius`, 2250 world units, `WorldRules.VoiceRadius`); under `ForceCameraLeash` in Clans mode, non-admins also require a
  living faction character within `--voice-radius`. `--no-voice` disables voice (`WorldRules.VoiceChat`).
- **Playback and spatialisation (`VoiceMixer`)**: per-seat jitter buffer (`VoiceJitterBuffer`: 60 to 240 ms gathered first, one frame longer for each
  late frame waited for, shorter again by playing 3% faster while frames stay spare; Opus PLC fills in lost and late frames), resampled to the
  output rate and mixed into `AudioOutput` after `WwisePlayer.Mix` (before the peak limiter), or onto a dedicated secondary `AudioOutput` when
  `UserConfig.VoiceOutputDevice` is set, so voice is unaffected by Wwise pause ducking or
  voice caps. Stereo panning follows the audio listener (`Spatial.Locate`); quadratic distance rolloff runs from `min(150, radius * 0.15)` to
  `VoiceRadius` from the camera pivot (with gentle high-zoom attenuation) or the selected character's ears when `HearFromSelected` is on. When the
  speaker and listener are separated by building walls (inside vs outside, or in different buildings via `IObjectSpace.InteriorAt` / `InteriorUnder`),
  a smoothed one-pole low-pass filter (4500 to 400 Hz) and slight gain reduction (up to 35%) muffle the voice according to `UserConfig.VoiceInteriorMuffle`
  (0..1, default 30%).
- **Controls, settings and UI**: Audio settings configure enablement, input mode (`Push to talk`, default `V` / `InputAction.PushToTalk` with 200 ms
  holdover, or `Voice activation` with threshold and 350 ms holdover), input device, optional voice output device (`Same as game` or an OpenAL Soft
  output), voice volume, indoor voice muffling, microphone gain, and `InputAction.ToggleVoiceMute`.
  `/ignore <name>` mutes both text and voice via the shared `SenderTag`, the Players window (Meitou and Faithful) offers per-player local
  `Mute voice` / `Unmute voice` to all players (with an inline speaker toggle per row in Meitou UI), persisted per server in
  `MultiplayerSettings.VoiceMutes`, and the chat panel's top bar (`MeitouChatPanel` and `FaithfulChatPanel`) includes a `Mute voice`
  checkbox that toggles and persists `VoiceChatEnabled` while on a voice-enabled server. `HubProtocol` version 110 replicates each player's
  self-muted / voice-disabled state (`SeatInterestMessage.VoiceMuted`, `PlayerSeat.VoiceMuted`, `SeatListing.VoiceMuted`). Only unmuted viewers
  see mute icons on other players' overhead tags (red for locally muted, slate for self-muted or voice disabled). `StealthView` uses
  `UiPainter.SpeakerIconType` on Vulkan and Metal. HUD overlays show speakers and local mic status (`MeitouVoiceHud` on Vulkan and Metal, `FaithfulVoiceHud` in
  Faithful UI). Metal runtime is untested beyond compilation (`-p:MeitouMetal=true`).

## Unstuck

**Engine** (not in the original). Code: `src/Meitou.Simulation/Player/Unstuck.cs`, `CommandTable` key 224 (`UnstuckCommand`), `ChatBox.cs`, `FrontendScreens.cs`, `MeitouPauseMenu.cs`, `SettingsMenu.cs`, `RconCommands.cs`.

- **Trigger**: `/unstuck` in chat or **Esc > Unstuck** (both UI styles, and the integrated Esc-menu sidebar; shown only on a server) sends `UnstuckCommand` for the seat's selected character(s).
- **Safeguards**: refuses dead, imprisoned, carried, or in-combat characters. Starting stops the character's orders and runs a 10-game-second wind-up (`CharacterSnapshot.Bar` shows `"Unstucking"`), cancelled with no cooldown spent if the character enters combat, takes a hit (`CombatSlot.HitTick`), dies, is imprisoned, or is picked up. Completing a relocation sets a 5-minute per-character cooldown. On a dedicated server at most 3 finished characters move per tick, the rest on the next ticks.
- **Destination**: nudges the character to the nearest walkable, non-water, non-door navmesh polygon (preferring the same floor and ground that goes
  on into a zone that is not loaded, `NavFrontier.LeadsOut`: never ground closed inside the loaded zones, such as a pocket among rock arches; the
  original's tiles have such pockets too, **Verified** in `tile28.30.hkt` by joining its faces on shared edges: a 27-face region at about -16100,-6800
  shares no edge with the rest and has no tile-border edge; inset from polygon edges, nudged at least 6 units when already on a surface). Never lands
  inside another non-allied human faction's outpost (`PlayerTown` + 20-unit buffer or its enclosed gate code), inside another non-allied human
  faction's building, inside a locked building the character did not start in, or across a closed gate into an enclosed region; a character trapped
  inside a foreign player outpost is moved to the nearest open-world spot outside it. Releases beds, chairs, turrets and active ragdolls/proxies on
  relocation.
- **Operator**: RCON / web console `unstuck <player|identity> [character|--all]` relocates immediately without wind-up, combat check or cooldown ([RCON](dedicated-server.md#rcon)).

## Host and join

**Engine** (not in the original). Code: `src/Meitou.Game/Multiplayer/` (the window, the launcher, the host menu), `Replication/Hub/HubHost.cs`, `Replication/Protocol/HostAnswers.cs`.

- **Window** (`MultiplayerDialog`, title â†’ Multiplayer (experimental); the Meitou UI draws it as `MeitouMultiplayerWindow`): until its Ok is pressed once
  (`Multiplayer.DisclaimerAccepted`), a large message box warning that multiplayer is in development opens instead. A valid name is required before the window opens or an invite connects.
  Cancel leaves multiplayer closed. A saved custom name skips the prompt. Older automatic names require a new choice.
  Then two pages: a Join page (default: the public server browser with favorites, last-joined time and sortable headers,
  "Server list", plus a *Join IP* button that opens a direct-connect prompt for an address, invite link or `+connect` text) and a Host page
  (the saves and **New game**, inline server rules with the selected rule's hint and switch or box: "Hosted rules" under "Server rules", the
  port, default 27015, the players' mode, `coop` or `clans`, the transport, UDP by default, TCP, or Steam, the admin password, typed as
  stars and not kept, and *List publicly* with the server's name: "Server list"), with the player's name on both, which the other players
  see (the player's key, not the name, decides the seat: "Identity"). The choices, favorites and recent join times are kept in
  `meitou.user.json` (`Multiplayer`). Both pages play in this process ("Same process"):
  the status line says "Connecting to <server>..." and then why a join failed; Cancel or closing the window gives the attempt up. A lobby join starts the
  connection to the Steam client first (`SteamSession.StartOnlineLate`) and resolves the lobby on the worker (`ReplicaStart.ResolveLobby`, as a cold `+connect` does).
  `GameRelaunch` starts the game's executable for the hosted server (`StartServer`: this run's options a server needs; it keeps `log.txt`, the server writing
  `server.log`) and for the title a `+connect` game with a window, or a `--connect` one with `MEITOU_RETURN_TO_TITLE` (the restart of a mod switch from the title), opens with the reason in a message box
  when it cannot connect or its link ends (`StartTitle`: this run's options without the ones that choose a world, a script or a join; it closes `log.txt` first so the
  new run can open it on Windows, reopening it if starting fails).
- **Join**: the box takes an invite link, a `+connect` text or a connect value (`JoinParser`: a Steam lobby or `ip:host:port`), or an address: `host`, `host:port`, `[ipv6]:port`,
  a bare IPv6 address, each with an optional `udp://` or `tcp://` (the default port 27015 and UDP where none is given). Every join connects in this process.
- **Host** (`HostLauncher`): starts the game's own executable as a server (`--server --no-gpu --listen <port> --player-mode <mode> --stop-with-host`,
  `--transport tcp` for TCP or `--transport steam` for Steam, `--load <save>` or `--new-game` with any non-default `--world-setting <key>=<value>`
  entries from the shared advanced options panel, `--public` and `--server-name` from the Host page, the Server rules page's flags, and this run's
  `--low-end`, `--utf8-names`, `--texture-quality` and `--mods-cfg`), with a host token (24 random bytes, hex) in
  `MEITOU_HOST_TOKEN`, the Host page's admin password in `MEITOU_ADMIN_PASSWORD` (left empty: the server inherits this game's), and its log in `server.log` next to the
  executable (`MEITOU_LOG_NAME`). It waits up to 15 minutes for the server to log `hub       listening on` (a server that exits first fails with its exit code), then
  hands the server over (`HandOver`): this game joins `127.0.0.1:<port>` (`tcp://` for TCP and Steam) with the name and the same token, and the server is this game's ("Same
  process"). Cancel while it starts ends it. With `--transport steam --stop-with-host`, the server listens on both Steam P2P (creating a FriendsOnly lobby and publishing Rich Presence `connect`) and loopback TCP (`127.0.0.1:<port>`, `CompositeListener`) for the host's own client. Server and host client load the same install, `mods.cfg` and settings, so their mod hashes are equal ("Mod parity").
- **Host token**: a client that has one answers the hub's challenge with `HostAuth` before its `Proof` ("Identity"): HMAC-SHA256 keyed by the token over
  `Meitou host proof\0` and the challenge, never the token. A `--connect` run proves the token in its environment (`MEITOU_HOST_TOKEN`), a join in the same process only the token
  of the server it started for that join (any other join proves none). The hub answers `HostGrant` after the token check.
  Host privileges and `HostRequest` handling require the subsequent player proof. Host, admin and join failures have separate
  five-minute lockouts after five failures per address. Each table holds 1,024 addresses, replacing the lock nearest expiry
  only when all entries are locked. The host's connection joins past a kick and the allowlist. A server without a token has no host.
  The flag is the connection's, not the seat's. A dedicated server
  gets a host by setting the same token on the server and on one client. A Steam join's relaunch (`JoinRelaunch`) leaves `MEITOU_HOST_TOKEN` and `MEITOU_ADMIN_PASSWORD` out.
- **Admin** (`HubAdmins`, `DebugAdminLogin`): a server started with `MEITOU_ADMIN_PASSWORD` set (the Host page's admin password) has an admin password. On a server's
  client F10 opens a login instead of the debug menu: the password, typed as stars, is proven in `AdminAuth` as the host token is (HMAC-SHA256 over `Meitou admin proof\0`
  and the connection's challenge, after its `Proof`); the hub makes the connection an admin's when the answer is right and answers `AdminGrant` with an `AdminAnswer` (`Granted`,
  `Wrong`, `NoPassword`, `LockedOut`); the server logs each login's name, short identity, address and answer. Five wrong passwords from one address (the remote end without
  its port, so a new connection or key does not start over) lock it out for 5 minutes. The host's connection is an admin's too. Dedicated servers remember successful logins in
  `server.sqlite3` by proven login and signing key. Restoration follows the join password and moderation checks. Changing or removing the
  configured admin password on restart invalidates remembered access. Existing admins (and the host, RCON, web console and
  `server-grantadmin`/`server-revokeadmin`) can also grant or remove admin access without entering the password via **Players → Make admin / Remove admin**
  (`HostRequestKind.GrantAdmin` / `RevokeAdmin`, protocol 163; `HostPlayer.IsAdmin`). Revoking protects the host and the asking admin, clears all
  remembered signing keys for the login before dropping live access, and withdraws admin-only seat flags (`HideName`, `ControlNpcs`, forced clock).
  Explicit logout revokes the remembered login before confirming.
  **Observed** in `HubAdmins` and `ChatInk`. F10 → Tools → Blue admin name in chat toggles the sender's colour on future lines.
  Protocol 149 uses `ToggleAdminColour` (38), `AdminColour` (36) and chat flag bit 4 for a plain name. Admin status and pings stay unchanged.
  The admin menu's Tools > Log out of admin (offered to a logged-in admin, not the host) sends `AdminLogout`: the hub clears the flag (the host's stays), withdraws the seat's
  clock request when only an admin could make it (a forced speed, a pause on a clans server), logs the logout and answers `AdminGrant` `LoggedOut`, after which F10 shows the login again with "Logged out of admin.".
- **Cheats on a server** (`DebugMenu`, `ReplicaSession.Enqueue`): an admin's client sends the debug menu's `Debug` commands with its seat; a non-admin's are not sent. The menu
  reads its switches from the seat's view (`SeatView`), and leaves out what needs the world in hand: Force hits and the body part list (Damage cuts as a blow
  does), the bounties' faction list (Clear bounties clears all), Faction relations, the mods' rows and the tools; Recruit opens no editor, and its answer, as the others' results, is
  posted to the seat's faction. A seat that is not an admin's walks on a right click while its faction's Move instantly is on (`ClientSession.MayCheat`), and its console cheats
  fail with the reason. A paused server applies them once it runs again (they are not interface commands). The cheats act for the giving seat's faction (docs/simulation.md
  "Players"), so an admin in a clan cheats for that clan. The Characters window (`DebugCharactersWindow`) reads a picked character's trained levels from its
  snapshot detail (`StoredSkills`, `ModSkills`: picking one of the seat's own characters selects it, an inspected one has them already) and does not pause the
  shared game; its Edit appearance on another faction's character is an admin's `EditCharacter` with `AnyCharacter`, which the gate lets through unguarded.
  An admin's context menu on another player's character (and on a cage holding one without occupant selection) also offers a blue-highlighted `Pick Up (Admin only)` row
  (`PickUpOrder.Admin`, protocol 32; stripped by `CommandGate` for non-admins) that lifts the character in any state (standing, hostile, carrying someone, in a locked cage, or carried by another) without kidnap rolls, escape crimes, or mutual-war blocks.
  **Verified** (2026-12-11, `--server --no-gpu --listen --player-mode clans --new-game` with `MEITOU_ADMIN_PASSWORD` set, one `--connect --no-gpu` client driven through
  `debug-menu`): F10 showed the login; a wrong password was answered "Wrong password.", the right one opened the cheats, and the server logged both
  with the client's address; Money +777 raised the client's clan from 1000 to 1777 and left the host's faction at 1000; Gigachad mode raised the clan's character's skills to 1000
  and left the host's at 1. In coop, with a second client that was not an admin: the admin's Auto heal read back on, then off; with the admin's Move instantly on, the admin's move
  teleported and the other client's walked; the other client's console `give` failed with the reason, the admin's arrived. Single player (paused): a switch toggled on, off and on, Money
  and the console's heal, give, guard and maxstats worked as before. `AdminLoginTests` (a wrong password, none set, the lockout reaching a new connection, the address) and `SeatStateTests` (the gate refuses a seat's
  debug command unless admin; money and stats land on the seat's faction).
- **`--stop-with-host`** (`HostWatchdog`, needs `--listen` and a token): the server ends at once when the host's connection said `Bye` (`HubHost.Left`, an orderly leave:
  Main menu, Exit), when it has been gone 8 seconds (a lost link, a killed game), or when no host came within 3 minutes of listening. First it saves its game
  (`HostedServerStop`) to the hosted save: the save it was last loaded from when that lies in Meitou's save folder (`GameSaves.LoadedFolder`, `SaveCatalog.IsUnder`), else
  (a new game, an original Kenshi save, which is never written, an autosave or quicksave, which the next game writes over) a new save there, "Hosted game <date time>"; it
  stops when the write ended, after 60 s without it, and at once when there is nothing to save. The Exit and Main menu confirmations of a hosting game say so
  (`PlayerInterface.HostsServer`). Once the server has stopped, the host's game takes its newest save as Continue's and as the Host page's selected row, also after a new
  game (`ServerSessions.TakeHostedSave`), and a message box on the title says when the server wrote none in the minute before it stopped (not when the host quit the game
  outright). Of `meitou.user.json` the server writes only which save was written last, for Continue and for the Host page, and the autosave slot
  (`UserConfig.SaveHostedMarks`): the rest is the host's game's.
- **A clans game on the title**: the save lists and Continue show the faction, money and members of the clan the player has in the save (its binding to the player's key,
  `SaveClans.ClanOfPlayer`), else the save's first faction's. Loading such a save without a server plays the first faction, so Load, Import, Continue and the quickload key ask first, unless
  such a game is already being played that way, and on the title offer to host it (`FrontendScreens.AskToHost`).
- **Host menu** (`HostMenuWindow`; the game menu's **Host menu**, shown to the host only; the Meitou UI draws it as `MeitouHostMenuWindow`): the mode, the server's saves
  with Save (a name or the quicksave), Load and Import (opening the five carry-over checkboxes), Mutual war, and Players (the players window, "Moderation"). Each button is a `HostRequest` (`Save`, `Load`, `Import`, `SetMode`, `SetMutualWar` and a text; `Import` sends `<name>\n<ImportOptions flags>` via `HubProtocol.ImportRequestText`)
  answered by a `HostResult` (`Ok`, `NotHost`, `BadText`, `NoSuchSave`, `Busy`, `ModeKept`); the saves are the `Query` kind `HostSaves`, answered to the host only. A save name is a
  save folder's name under Meitou's save folder, never a path (`SaveCatalog.SlotFolder`). The server queues saves, loads and imports for its next loop frame. A save is
  answered once its write ended (`Ok`, `Failed`; `IHubHostActions.Save` with its callback), as a feedback save is, so the status line says "Saving the game."
  from the click until then and "Saved" after; a refusal is answered at once. A load or import is answered when queued and keeps the clients ("Joining").
  The host's quicksave binding (F5 by default) sends the menu's Quick save request and shows the result during play. Local Save and Load and the quickload
  binding (F9 by default) work only in single player. `SetMode` is the host's seat-0 mode command.
  A clans game never goes back to co-op (docs/simulation.md "Players", `PlayerModes.MayBecome`): the hub answers `ModeKept`, and the menu greys Co-op
  while the game is in clans, and Mutual war (a clans rule) while it is in co-op.
- **Player quicksaves** (`ServerScaling.PlayerQuicksaves`, `--player-quicksaves`): a chat line that is only `/quicksave` or `/quickload` runs the
  quicksave and quickload of the players' own slot (`QuickSave.PlayerQuicksaveName`), for the seated sender, at the tick's end (under "Chat"), in
  Clans only for an admin's. A connection that is not the host's `Save` or `Load` request is never carried out this way, of empty text or named:
  the hub answers `Off` while the server rule is off and `Failed` while it is on, the chat command being the only way in. The hub carries one
  command of each kind at most a minute (`HubHost.QuickGap`: a load rewinds the world and numbers every seat again, a save overwrites what that
  load would return to), the minute belonging to the command carried out; a command the hub takes up is answered `Soon` and answered again once
  it has ended: `Busy` for the minute or another save or load at work, `NoSuchPlayer` for one not seated, `NotAdmin` in Clans for one who is no
  admin's, a load `Ok` when the server queued it, a quicksave `Ok` or `Failed` once its write has ended (as the host's own save is).
- **Feedback save** (`HostRequestKind.FeedbackSave`, [feedback](feedback.md)): any seated player's game asks it with its report's upload token; the server
  writes a feedback save with the players' identities hidden, uploads it to that report itself and answers only then (`Ok`, `Failed`, `TooLarge`); `Off`
  with `--no-feedback-saves` (`ServerScaling.NoFeedbackSaves`, sent in the world rules) or on a server with no world to save, `Busy` within a minute of
  the player's last one or while a save or load is under way or asked for, `BadText` for a text that is no upload token. The answer goes only to the
  form's wait (`ReplicaConnection.AskHost`), never to a server window's status line. The host's Save and Load are refused as `Busy` too while any save
  or load is asked for and not yet taken, rather than accepted and dropped.
- **Host's map** (`HostPlayerMap`, `HostMapAnswer`): while the world map of the host or an admin (F10 login) is drawn (both UI styles) it asks the `Query` kind
  `HostMap` once a second, answered to the host's and the admins' connections only: per human faction some seat (1 or more) plays, the asker's own left out (so coop shows nothing new), the faction index and name, its
  seats' names and its living characters' X and Z from the last tick (at most 2048 over all clans). Each is a `Character` marker (`map-clan-<faction>-<n>`, kind
  `OtherClan` to the map marker filters) under the asker's own characters, coloured by the asker's standing to the faction, with the seats' names, faction and
  relation as its tooltip; hidden at the least zoom, as squads are. No identities. A server without the kind leaves it unanswered and the map shows none.
- **Ping**: the player's ping in the players list is the smoothed round trip its client reports in each `Ping` ("Responsiveness"; every 0.5 s), as the client measured it; `-` until the first.
  A client that sends no pings (the bots) shows `-`.
- **Login protection** (#3167, engine rule). From seating until the first view update or accepted simulation command, the server suspends
  returning characters for up to 120 real seconds. The client sends its first seat interest after loading and retries a busy send queue.
  Keepalives, pings and queries do not release the hold. A disconnect clears it. Re-seating after a server load does not start it.
  Characters already fighting, targeted in combat, carried, carrying another player, imprisoned or controlled by a ready teammate stay active. The loading player
  still receives the suspended characters in snapshots. A starter uses the existing creation hold.
- **Join and leave** (`SeatAnnouncer`, **Engine**): a seated client whose seat no other connection held writes a `players` joined line to the server's log;
  when that client's connection is culled (closed, stalled, idle, kicked) and no other holds its seat, it writes a `players` left line.
  A load re-seats the clients without logging them again; a connection that replaces another on its seat logs neither. No top-center HUD notice banner is
  posted, because the chat already shows "<name> joined the game." / "<name> left the game." as notices (`SeatPresence`, client side): each snapshot's `Players` against the last, a seat newly held (new, or back from away) joined, one no longer
  held (away, or gone) left; the first snapshot of a server or of a loaded world only sets the comparison, and seat zero is not told. The player's own seat
  joined when it first shows held on a connection (a load does not tell it again) and left when that connection closes or a reconnect replaces it.
  These notices are yellow (`ChatInk.Notice`; other notices are the palette's BadBright). When the last held seat of a faction leaves, its living characters
  are given Rest in that seat's name (`AwayRest`): they sit where they can, as the order allows, and stay sat until a player orders them again.
  Squads the player does not lead (`Squad.Independent`) get no such order, nor does anyone one of their members carries (an order to a carried character
  goes to its carrier): nobody could select them to end it.
  Characters whose squad no present player commands then leave the world (docs/simulation.md "Logging off").
- **Link lost**: a replica whose link ends while it plays (a kick, the server stopped, the network lost) logs `replica   <reason>` (`GameHost.RunStopping`, every loop). A
  server joined from the title, or by a player's start on it (`GameRelaunch.ReturnsToTitle`: `+connect`, which the launcher's Continue and Steam give, or an invite link, each in a run with
  a window; or `MEITOU_RETURN_TO_TITLE`), first joins again when the link was lost ("Same process", reconnect), else goes back to the title in the same process with "The connection to
  the server ended: <reason>" in a message box; a plain `--connect` run, and a `+connect` one with `--headless`, `--no-gpu` or `--screenshot`, ends with exit code 3.

**Verified** (2026-12-11, `--no-gpu --low-end --texture-quality 4` as systemd user units on a separate data folder holding a copy of the fixture mid-game save, vanilla, over
loopback; driven through the control channel): Host on the title's Multiplayer window with the save started the server (`hub       listening on udp:27015, host token set`), the
game joined as a client and took seat 1, server and client with the same mod hash; the game menu showed **Host menu**; its list showed the host (`(host)`, about 30 ms) and a second
`--connect` client; Clans set the server's mode to `FreeClans` (the server's `seats`); Quick save wrote the server's `quicksave`, which the list then showed; Kick made the second client
log `the server refused: kicked by the host` and exit with 3, and the same id was refused again; quitting the host stopped the server (`--stop-with-host`). A dedicated server with
`MEITOU_HOST_TOKEN` set by hand and a client with the same token: the client got the host menu; a kicked client started with `MEITOU_RETURN_TO_TITLE=1` opened the title with the
notice.

### Same process

**Engine.** Code: `Multiplayer/ServerSessions.cs` (`GameHost.Servers`), `Host/Replica/ReplicaStart.cs`, `Title/NewGameLaunch.LoadTitleWorld`.

- **One attempt at a time** (`ServerSessions`, the window's `IServerJoin`): only while the title is shown, no attempt runs and no load runs. `ReplicaStart.Open` connects
  and waits for the seat on a worker (as a `--connect` run does: the same address rules, mod manifest, 60 s seat wait); Cancel ends the wait, and a connection made after
  it is closed (the server announces the seat joining and leaving at once). A failure goes to the window's status line; a mod refusal closes the window and opens
  `ModParityPrompt` on the title ("Mod parity"; its fixes still start the game again).
- **Entering** (a scene load, `SceneTransitions`): `navmesh` clears the title world's navmesh runtime state and ground patches round the seat's leader
  (`GameSaves.PrepareEmptyNavmesh`; a failure before the swap restores them and closes the connection), then `build` makes the `ReplicaSession` on the boot's ground and
  walkability (`GameBoot.SessionBase`) with the old session's bindings, swaps it in and disposes the world session, whose world stops publishing its ground patches. The
  interface (`PlayerInterface.UseSession`), the control tick's handlers (`ClientSession.HandTo`) and the camera's settings follow; the population, squad and save in use
  are dropped; the camera goes to the leader of the seat's active squad with the old heading, pitch and distance. When the first frame does
  not hold that squad's characters yet, it goes to the first of the faction's it does hold and on to the active squad once those arrive. From the Meitou title the sky flight climbs at once, as a new game's.
- **Leaving** (the Main menu, a lost link): the main menu's title load (`LoadTitleWorld`) with a new `WorldSession` of freshly built systems in place of the replica's,
  whose disposal closes the connection. Leaving a server this game hosts keeps the loading screen up until that server has saved and stopped (`--stop-with-host`),
  ending it after 75 s, so its port is free on the title. Exit and a closed window wait the same way once the session said goodbye
  (`ServerSessions.AwaitHostedServerAtExit`): a UDP goodbye needs the process alive to be sent. A `--connect` run's Main menu leaves the same way.
- **Epochs**: every world of every session takes the next number of one process-wide counter (`SessionEpochs`), so the caches keyed on `ClientSession.Epoch` start
  over at each swap.
- **Reconnect** (a server joined from the title or by a player's start on it): a link that was lost (`ReplicaConnection.Lost`: neither refused, a kick, a ban, the mods, nor closed by the
  server, `ClosedByPeer`: its stop, a cull, another connection of the same id taking the seat, so two games of one name never evict each other in turn) is joined
  again with the same address, name and, for the server this game hosts while it still runs, host token. The world stays shown under a box with the reason, the
  attempt and Cancel; attempts start 1, 2, 4, 8 and 15 s after the loss or the last failure (five). An attempt that seats enters as a join does, the camera where
  it looked (its heading, pitch, distance), the seat's selection the server kept; a server or login queue that is full counts as a failed attempt; any other refusal,
  the hosted server gone or the fifth failure, Cancel and Main menu leave for the title with the reason (a mod refusal with the mod prompt). The control channel's `join` shows `reconnecting`, `join --cancel` stops it.
- **Per server**: the F10 admin login's field, status and answer numbers start over with each connection; a join whose title world another world
  replaced while it connected (a new game, a load) is given up; a join that cannot start says why in the window's status line.
- **What stays** for the process: the window, the device, the game data, the mods, Steamworks, the log. What still starts the game again: a mod switch or sync (`Relaunch`). A title
  that restart's failed or given up join starts (`GameRelaunch.StartTitle`) drops the session's `--mods-cfg` (`ModSession.IsSessionList`) and plays the player's own
  list (the `--mods-cfg` noted in `mp-session/player-mods-cfg.txt` when the switch was made, `ModSession.RememberPlayerList`, else the default); its Main menu or a lost link, in
  the same process, keeps the server's mods until the game is started again.

**Verified** (2026-12-12, two `--server --no-gpu --new-game --listen` servers and one client from the title, `--no-gpu --low-end --texture-quality 4`, systemd user units,
loopback UDP, driven through the control channel's `join` and `leave`): the window's Join seated the client in about 2 s; ten rounds of server A, title, server B, title
kept one process (same id and start time in `/proc`), 60 threads, no `Meitou.Replica` thread at the title, 191 open files, resident memory between 1.83 and 1.98 GB; each
server logged every join and leave; a single player's new game then started. A join to a port with no server failed in about 6 s ("no answer from the server") into the
window's status line; the window's Cancel while connecting and a `join --cancel` right after a join started both left the title shown, the late connection closed. Stopping
the played server brought the title with the message box; a join after it worked. A `--connect` run's Main menu brought its title, and it joined again. A client with a mod
the server lacks was refused on the title with the mod prompt. Host from the window: the server listened and the game played on it as its host in about 10 s; leaving
showed the title once the server had stopped; hosting again on the same port worked, and a join to another server afterwards had no host rights; Cancel while the server
started ended it. `--connect` runs still exit with 2 for a bad address and 3 for no server. With `--headless`, the Faithful and (without `--low-end`) the Meitou UI each
drew the server's world with the HUD and the title after leaving. Windows (2026-12-12, the same setup as hidden processes): twenty rounds kept one process, 54-57
threads and 541-738 handles, the live managed heap after a full collection 1086 MB at round 10 and 878 MB at round 20, private memory 1932 and 1931 MB; a wrong admin
password on A, then on B, each showed "Wrong password." on a fresh status line; a join pending to an address that never answers was given up when the title's New game
loaded its world. Hosting (same setup, a separate data folder): a new game's leave reached the title in about 2 s with the server's save "Hosted game <time>" written
and the server gone; hosting that save again and leaving rewrote it in place; hosting an original Kenshi save wrote a new save and left the Kenshi one unchanged; a
killed host game left the save written and no server running after about 20 s (the 8 s grace), an Exit after about 4 s. The mod prompt's "Use the
server's mods and join" with the server stopped meanwhile restarted the game, whose join failed into the title's message box (exit code 0). A server killed as
the seat arrived: the game entered, then left for the title with the message box; one killed 0.3 s after a join began: the failure in the status line.
Reconnect (a server on a save, the client joined from the title): the server killed and started again on the same port and save, the client joined again about 23 s
after the kill on its seat with its selection and the camera where it was, the box closed; a server `quit` ("closed by the peer") and a second process taking the
same id ("replaced by a new connection") each went to the title without an attempt; `join --cancel` during the waits went to the title and no attempt followed; with
the server gone for good, the fifth failed attempt went to the title 70 s after the kill. Over TCP (Windows) a killed server ended the link with a reset
("forcibly closed by the remote host"), which is a loss: the client joined again; a `quit` server ended it with the end of the stream: no attempt. The box's Cancel
during the waits went to the title. The hosted server killed while its host played: the title, no attempt, no server left. The Meitou UI (`--headless`) drew the
box with its CANCEL button. Window Join, leave, Host, leave and a new game then ran in one process. A lobby join from the title without a Steam App ID failed in the status
line ("Steam lobbies are not available") with no restart. Not tried: a windowed client, closing the window while hosting, macOS (the Metal build compiles; the client library's path and lobbies there are untried), a Steam lobby join and a friend's invite
against a real lobby, Rich Presence, the Linux `execve` restart, a loss
during the seat wait itself, the hosted Exit and Main menu confirmations on screen.

## Server list

**Engine** (not in the original). Code: `src/Meitou.Core/Online/` (the question and its answer, the pinger, the list's client, the browsers'
worker), `Replication/Transport/UdpHost.cs` and `QueryBudget.cs`, `Meitou.Game/Host/ServerIdentity.cs` and `ServerListing.cs`,
`Multiplayer/ServerBrowserPage.cs`, `launcher/Meitou.Launcher/ServersPage.cs`, `services/Meitou.Services/Servers.cs`.

- **Question** (`ServerQuery`): anyone may ask a UDP server what it is on its game port, without connecting. Question and answer are LiteNetLib
  unconnected messages: one header byte, 9 (**Verified**: LiteNetLib 2.1.5's `PacketProperty.UnconnectedMessage`, sent from a plain socket and
  received by a `NetManager`, and its answer read back), then the payload. A question is `MTQ1`, an 8-byte nonce and zeros up to 256 bytes;
  a shorter one is not answered. The answer is `MTA1`, the nonce, four 16-bit numbers (hub protocol version, players connected, most players
  or 0, mod count) and four texts, each a length byte and UTF-8: the name (96 bytes at most), the build's tag or commit (32), the mode,
  `coop` or `clans` (16), the mods hash (64; "Mod parity"). An answer is at most 256 bytes, never longer than its question, so a forged
  sender gains nothing. A listener answers 8 questions a second per address and 256 over all (`QueryBudget`). TCP and Steam listeners have
  no question. No hub message is involved: the protocol version is unchanged.
- **Identity** (`ServerIdentity`): every `--listen` UDP server answers, listed or not: its `--server-name` (cleaned, `Meitou server` without
  one), `--max-players`, and the players and mode the frame thread reads once a second. Until a world's first tick after the server took it,
  the mode is the one `--player-mode` asks for where the world may change to it: the hub's mode command lands with that tick, and the list
  service asks in that first second.
- **Reader** (`ServerPing`): a plain UDP socket per question; the answer must come from the asked address with the nonce; the round trip is
  the ping. Texts are cleaned as they are read (`ServerText`): a name loses control, format, private-use and unassigned characters, runs of
  white space become one space, and it is cut to 48 characters; the Faithful list writes its `#` as `##`.
- **Service** (`Servers`, in memory): `POST /servers {port, publicHost?}` asks to list the server at the request's address (never a body's) and that UDP
  port. The service asks the server itself (twice, 1.5 s each) and lists only servers that answer.
  Answer `{listed, address, reason}`, reason
  `unreachable`, `ipv6` (the request came over IPv6; a UDP listener is IPv4), `blocked` or `full` (8 servers per address,
  2,000 total, 64 simultaneous probes). Both service and browser exclude special-use, private, multicast and reserved IPv4
  destinations from public listings. See [client IP trust](feedback.md#reports-service). A server asks
  again every 60 s and is dropped 3 minutes after its last answered request; `DELETE /servers/{port}` from the same address removes it.
  `GET /servers` is `{servers: [{host, publicHost, port, name, version, protocol, mode, players, maxPlayers, modsHash, modCount}]}`, most players first,
  built at most every 2 s. 120 requests per address per 10 minutes. Admin: `POST` and `DELETE /admin/servers/block/{ip}` keep an address off
  the list (table `server_block`) and let it back.
- **DNS** (`--public-host`). After the UDP probe, the service checks the fully qualified ASCII name on each announcement.
  Only A answers matching the source IPv4 qualify. Otherwise the listing uses the IP alone. The wire `host` stays numeric for older clients.
  Both browsers show and search the optional `publicHost` and remember the name with port for favorites
  and recent joins across IP changes. Existing IP entries still match the current endpoint.
  The launcher and both game UIs show the official community shield only for the verified `play.cmp.martinvlcek.sk:27015`, regardless of server name.
- **Gateways** (`ServerGateways`). A name whose DNS answers by region leads some players to another address than the verified one. Both
  browsers resolve it themselves, ask its first address with the listed port beside the verified IP, and join there once it answered; without
  an answer in 3 s they join the verified IP. Only its operator decides where a name leads, so an address counts only when it is public, is no
  listed server's own and answers with the name, build and mods hash the directory lists. A gateway is asked once a run for all listings
  that lead there, on 8 ports at most, and the official server always keeps its verified IP. The lists the game keeps per server (ignored
  players, voice mutes, channels) stay under the server's stable address (`ServerEntry.Address`: `publicHost:port` when listed with DNS, else
  the verified `host:port`, via `MultiplayerSettings.Gateways`), so browser joins and Continue/Recent joins share one key.
- **Reading the list** (`ServerList.NewReadClient`). Several Russian providers cut a connection to Cloudflare off after about 16 KB
  ([Cloudflare](https://blog.cloudflare.com/russian-internet-users-are-unable-to-access-the-open-internet/)). The browsers ask for the list
  compressed and never reuse a connection. **Observed** (2026-12-29, 24 servers): the TLS handshake is 4.8 KB, the headers 0.7 KB, the list
  6.4 KB plain and 1.9 KB compressed, so a second plain read on one connection passed the limit.
- **Listing** (`ServerListing`, `--public`): a worker asks the service over IPv4 at the start and every 60 s with `--public-port`, else the
  `--listen` port, logs `listing   listed as <address>` or `listing   not listed: <why>` when the answer changes, and removes the server
  from the list when it stops. A hosted game's server (`--stop-with-host`) also tells its host alone in the chat, once seated and once per
  outcome (`ReplicationHub.TellHost`), that it is listed and where, or that its port is not open to the internet. Turning *List publicly* on
  puts "Your address becomes public" in the window's status line (the Meitou toggle's tooltip too).
- **Browsers** (`ServerScan`): the game's Join page and the launcher's Servers page read the list, then ask every server themselves, 24 at
  once, so players and ping are the server's own and a server that does not answer shows a dash. Favorites stay at the top; both browsers open sorted by players descending (name ascending on ties), and clicking
  any column header sorts by that column (reversing direction on repeat click). Both browsers show favorite toggles, a *Favorites* filter and relative last-joined time (all
  shared in `meitou.user.json`). The game compares the protocol version and the build, greys other builds, and shows *Same as yours* where
  the mods hash equals its own (its manifest is made once on a worker when the page first opens); the launcher compares the version Play
  starts ([launcher](launcher.md#servers)).

**Verified** (2026-12-19, Windows, the service run locally on PostgreSQL, a build pointed at it, vanilla, loopback): a `--server --no-gpu
--new-game --listen 27116 --public --server-name "Test #1   server" --max-players 8` run logged `listing   listed as 127.0.0.1:27116` and
`GET /servers` held it as `Test #1 server`, 0 of 8, `coop`; a port with no server was answered `unreachable`, port 0 refused, the admin block
answered `blocked` and removed the entry, the unblock let it back. A `--no-gpu` client's Servers page (control channel) showed the row with
*Same as yours* and a ping of 2 ms; selecting it and Join seated the client (`replica   seat 1`). `--headless` pictures of both UI styles
showed the page and the Host page's *List publicly*. Hosting a new game from the window with *List publicly* on listed
`player-Admin's game` on 27015 and told the host so in its chat (the status line had shown the address warning); quitting removed it from
the list. `ServerQueryTests`: an answer survives the
wire, a short question, a wrong nonce, a cut or oversized answer and a text longer than its room are refused, a name is cleaned.

**Observed** (2026-12-19, the deployed service): `POST /servers` from a host on the internet with a closed UDP port was answered `unreachable`,
and a packet capture on that host showed the service's two 257-byte questions arrive on the port 1.5 s apart, sent to the address the
request came from.
