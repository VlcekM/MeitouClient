# Lost blueprint recovery and Learn in place

**Engine** (Meitou, not in the original). Code: `Trading/LootRecovery.cs`, `Trading/BlueprintCensus.cs`, `Trading/BlueprintReading.cs`,
`Data/Save/SaveLootRecovery.cs`.

## Recovery

A dedicated server's rule, off by default (`--blueprint-recovery <days>`, `blueprintRecovery` in
[`meitou.server.json`](../dedicated-server.md#server-config), 1 to 60 game days, 0 = off; `ServerScaling.BlueprintRecoveryDays`); without
`--server` nothing is recovered. An ordinary blueprint a one-time loot site placed comes back once in
the container it lay in, the delay after its last copy anywhere was destroyed. Taking, hiding or selling a copy never earns one.

- **Eligible.** The units of the first fill of a home whose template made no squad (`TradeSystem.StockEmptyHome`: the lost libraries, ghost
  bars and the like, [economy](economy.md)) that are blueprints, not unique, landed in a container and are listed by one of the site's vendor
  lists. Special items, shops, bodies, loose drops and player storage are never sites. Recorded even while the option is off.
- **Copies.** Each eligible copy gets an id, carried as the item mark `#loot` (`ItemTags`; no mod id starts with `#`), so it follows the item
  through every move, save and load (`CopyRegister`, `ItemsGone`). The site is noted
  per research: building key, container fixture, vendor list, the container's owner.
- **Destroyed.** A copy is destroyed when the item leaves the world for good: a ground item taken off with its zone or past the dropped-items
  limit, a corpse that decays, is eaten or is fed to a disposal, a despawned squad's carried items (in the world, stored, or in the save's record
  of a platoon not made since the load), a shop fill or a [loot respawn](../simulation.md#loot-respawn-meitou-only) refill clearing a container,
  or a squad shop's stock. Missing a path only costs a replacement.
- **Not destroyed.** Selling marks the copy sold: its later destruction (shop cleanup included) starts nothing. Reading it ends recovery of
  that research for good (outside Learn in place). Containers in unloaded towns stay registered, so unloading destroys nothing.
- **Counting copies.** A timer starts only when, after the tick's moves, no blueprint of the research is left anywhere: every character in the
  table (corpses too), stored squads, the save's NPC platoons not made yet (from their records), every registered container, machine storage,
  the ground and squad shops, bags included (`ItemCensus`). Any
  copy found later, tracked or not, cancels the timer when it falls due.
- **Restoring.** Checked on the simulation clock, last in the tick. The first recorded site whose container is registered in the same building
  with the same owner, and whose vendor list still lists the research, gets one new blueprint (`ItemFactory.Blueprint`), tracked as a copy in
  the same step; no room or the container not registered yet: it waits and is tried hourly, never displacing items or using another
  container. No usable site left (bought, rebuilt, loot changed by a mod): recovery of the research retires. One replacement per research and
  save, whatever happens after; missed cycles never pile up and stock is never rerolled.
- **Option.** A server started without it clears the pending timers; started with it again, it starts none for copies destroyed meanwhile. A
  new delay applies to timers started from then on.
- **Saves.** `meitou-loot-recovery.json` at the save root ([save](../formats/save.md)): the option and delay last applied, whether tracking ran since
  the world was made, the next copy id, the live copies (research, sold) and per research its sites, spent and retired flags and due hour. A
  save without it (older, or the original's) loads with tracking incomplete: nothing is ever restored in that game, and origins are never guessed.

## Learn in place

A multiplayer server rule, off by default (`--learn-in-place`, `learnInPlace` under `multiplayer.rules` in `meitou.user.json`, a clans rule;
[server rules](../replication.md#server-rules)), replicated in `WorldRules.LearnInPlace`.

- **Carried blueprints.** Right-clicking a blueprint in the reader's own inventory or backpack consumes one copy on success, even with Shift.
  If the faction already knows that research, the click clears one copy without another unlock. Unmet requirements for new research keep the
  copy. With the rule off, [normal learning](buildings-production.md#blueprints) keeps known copies.
- **Shared blueprints and maps.** A right click reads a blueprint in open loot, an open container, a machine's storage of the reader's side or
  trader stock, or a map in any window, for the reader's faction and leaves it there (`ReadBlueprint`, `ReadMapItem`).
  The host checks the window's access and reach, the theft rules (another faction's container: the steal roll as for a take, caught
  reads nothing) and the read's own checks: a blueprint's research checks ([blueprints](buildings-production.md#blueprints)), a map's towns
  not yet known to the faction, once per MAP_ITEM, every copy of it ([map items](ui-screens.md)). From a shop's stock one unit's price is paid
  on success only; a failed or repeated read costs nothing. Commands apply one after another, and research, known towns and maps read are per faction.
- **No moves.** A blueprint or a map item, or a bag holding one, never moves between holders: lifts, right-click moves, container and machine
  takes and puts, loot takes and puts, buying, selling and ground pick-ups refuse it ("Blueprints stay where they lie. Right-click one to learn
  it.", for a map or a bag of maps "Maps stay where they lie. Right-click one to read it."); take-all leaves it. Turning the rule off restores
  normal handling.
- **Recovery.** Reading never starts a timer and, under this rule, never retires recovery.
