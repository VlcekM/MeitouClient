# Economy

Kenshi1.0.68 research from ItemValue/trade/shops/town/crime binary functions, schema and merged
records. Tables retain constants, price classes and surveyed fields. `Meitou.Data.Gameplay.Economy`
and Simulation Trading/Crime implement researched rules; [carry-loot](carry-loot.md) owns theft.
No skill/reputation/time-of-day price factor was observed in the decoded trader-factor path.

## Item value

**Verified** arithmetic: gear truncates after each multiplication; plain/ingredient prices round
floor(x+0.5). Quality fraction s=quality/100. Engine lerp arguments are (t,a,b).
Weapon: truncate value*manufacturer-price-mod, then truncate lerp(logistic,15,160)*value,
logistic=1/(1+exp(-4*(2s-1))); apply combined sword/global factor with truncation.
Armour: quality>0 and coverage uses s² interpolation of classLo*matLo to classHi*matHi;
otherwise own value. Apply armour/clothing category, relative-price and slot factors separately:
hat3=0.3, legs6=0.5, shirt8=1.5, boots9=0.2, others1. Quality0 uses own value, not low endpoint.
Crossbow107/limb111: s² between value/value1, category multipliers are swapped (robotics for107,
crossbow for111). Container46 uses own integer value without multipliers.
The runtime price passes the item's level (vfunc 0x2b8, called first in `FUN_1407a8f90`) as the quality, never the saved `quality`
(**Verified**, vtables): Weapon, Armour, Crossbow and RobotLimbItem share `FUN_1400d31c0` (the Gear level int `+0x224`); Item, MapItem,
NestItem, MoneyItem, BlueprintItem, SeveredLimbItem and ContainerItem return 0. So armour at level 0 is worth its own `value`.

Ingredients recursively price same quality with category flag1; sum rounded
ingredientValue*(v0/100)*(1+profitability). **Observed** v0 interpretation; other steps verified
in disassembly. Plain artifact skips multiplier; food-crop uses food/global, other items use
trade/global, including non-trade items. Gear stores value at construction; generic value can
recompute. Runtime tables below retain class-specific sale/player-crafted/armour reductions.

## Units, stacks and traders

**Verified** sell1 means player selling to shop; sell0 buying. Generic unit: base value, town
market factor with truncation, loot fraction on sale unless unstolen trade item, charge fraction
when count1, finally trader factor. Stack total: p*n-trunc(p-p*charges/maxCharges), except count1
uses unit directly. The trade-window's split of exchanged-stock units remains **Observed/Unknown**.

**Observed** trader T=buyMult*culturePrice, halved for the decoded stolen-to-player-faction case.
**Verified** buyMult comes from trader squad template and applies both directions. **Observed** (`FUN_14079e6d0` -> `FUN_14092bec0`): the culture comes from the
trader's town (its `isTown`, vtable 0x268): the town's culture (`Town+0x4a8`) if it names the item, else the culture of the
**town's** faction (`getFaction`, vtable 0x58; `Faction+0x90`), never the trader's own faction; no town: 1. Duplicate culture entries
last-win. Trade-price percentage=v0/100, zero means100%. Culture also defines illegal/forbidden goods and buildings.
**Verified** (probe of the merged base data, 2026-10-24): no UC town has a culture, so UC towns price by FACTION United Cities'
`empire` (also the culture of Traders Guild, Empire Peasants), for every trader there, thieves included: Hashish 1200%, Bloodrum/Hemp 400%, Sake 150%, the first three illegal. Hashish elsewhere:
holy 400, slavers 600, shek 350, `empire SW override` towns 500, swamper 100.
**Observed** town market factor starts uniform[1-m,1+m), m0.3, then clamps against global-town
factors/default1 within distance/1e6*m*10. Actual setup-list membership/order remains unknown;
save factors span0.7..1.3. Only generic items use market factors; save v0=trunc(factor*10000),
load /10000, accepting legacy goods-key layout (**Verified**). A town's saved factors stand over a load, and a town state without a list gets rolled
ones (**Observed**, 1.0.65 with the harness: the trade goods shop of Stack asks the same for all its 22 kinds of goods after a save, a restart and a
load). Meitou: `MarketFactors.Load` / `Write`; a loaded list is saved again as it is, and a town or item without a saved factor keeps the one rolled
from the world seed (the item is an engine choice). An import drops the lists.

**Item construction** (**Verified**, `FUN_14075faf0`; container `FUN_140763810`; `ItemInfo.From`, `ItemFactory.Make`): max charges = record `charges`, lifted to 1 when below 1 (K = 1.0f,
`.rdata`). Current charges start at 1 and are set to the max for an ITEM only. Item function (saved, `FUN_1407609e0`): WEAPON 5, ARMOUR 6, CONTAINER 4 (set after the base
constructor), ITEM its record value, others 0; 7 reads as 0. An ITEM of function 3 or 15 with max charges above 1 has max and current multiplied by `food quality mult` (0.5; raw
meat included) and its `trade item` flag cleared (so it always sells at the loot fraction, no "Avg. Price"); function 3 with a single charge becomes 0 (no food), 15 stays.
Base data: 17 of the 18 food and raw-meat ITEMs lose their `trade item` flag (Human Teeth, 15 with one charge, keeps it). **Starting items** (**Verified**, `CharacterHuman::setupInventorySections` `FUN_14062c4e0`, `FUN_14075d570`): a
single unit (v0 = 1) of a CHARACTER `inventory` entry with current charges above 1 starts with a random whole number in [1, trunc(max)]; stacks, blueprints, loadout gear and death items stay
full; an ANIMAL_CHARACTER's `inventory` names vendor lists instead ([pack animals](animals.md#pack-animals)). Meitou: `ItemFactory.Build` with the spawn seed, key and entry index (`Rng` Spawn).

## Shops and transactions

Stock derives vendor/item lists and template count/money/restock fields, with culture-forbidden
items excluded. Squad and building shops have distinct setup paths. Keep stock/purse/refresh
state and inventories separate from displayed trade UI. Buy/sell checks availability, quantity,
charges, both parties' funds and inventory fit. Stolen goods require fence/catch logic; selling
success alone does not prove legal transfer. Restock, blueprints/research money, artifact and
money-item branches are scoped in the expressions/field tables and undecoded questions.

- **Stock grid** (**Observed**): the trader window shows its trader's `backpack_content` section ([ui-screens](ui-screens.md#6-inventory-trade-dialogue-build)).
  The base game's CONTAINER `Shopkeepers Backpack` (`910-gamedata.base`) has storage 20 x 20 (raw read of `gamedata.base`); which characters wear it is not traced.
  The window's grid is 18 x 18 for a squad trader and the building containers' merged size for a building shop (**Observed**, `FUN_140953850`; details in ui-screens).
  Meitou's squad shops hold one 18 x 18 stock (`Shop`). The 2026-10-17 reference screenshot's trader (Ronin Construction Trader) shows about 28 columns.
- **Stock stacks** (**Observed**, `ShopTraderInventory::vfunc_1` = `FUN_140955f50`, the stock section's constructor): stack bonus minimum 1, mult 50, so a stock cell holds
  50 x the item's `stackable` (Building Material, `stackable` 1: 50). Meitou: `Shop.StockStackMult` on both shop kinds.

### Trading range

(**Observed**, `FUN_14070d290`; its five callers are the one-unit move `FUN_140713d20`, the trade window `FUN_140715560` and `FUN_140712250`, `FUN_140712490`, `FUN_1407139a0`.)
An item may move between two inventories of different owners only within an X/Z distance of the owners' positions; a failure is result 1, "Out of trading range.",
with the sound `gui_notrade` (`FUN_14070f7e0`). The limit is 1000 unless a flag is set: the caller's flag (`FUN_140713d20` and `FUN_140715560` pass the stealing test
`FUN_140711740`, **Verified**; [carry-loot](carry-loot.md#stolen-ownership)), or an owner of type 1 whose +0x2f8 is 2, or of type 0x5b whose +0xc0 object has +0x2f8 = 2, or the source owner's +0x78 object passing
its slot +0x260 (the source's current town, Town slot 0x260 `FUN_140926fc0`, **Verified**: false when the town's faction is the player's or an ally,
relation 50 or more (`FUN_1406b2630`); else, for a public town (slot 0x298, Town `+0x380`) not hostile (relation above -30, `FUN_1406b26d0`), true only
for a prison (Town `+0xd8` 7); any other town true). Flagged: the owners must not be enemies (faction test) and must be on the same floor, and the limit is 60, or the source owner's bounds radius + 40
when the source is a building (class 0). The limits are stored squared (1e6, 3600). A move between the player's own windows is not stealing (`FUN_140711740`), so between a player character and a storage
of the player's the limit is 1000 unless the character is imprisoned or the source stands in such a town. Meitou (`ProductionSystem.Near`, #1361): 1000
X/Z then; flagged, 40 from the footprint or 60 from the position, an engine reading of the same place, floor and 60 / bounds radius + 40. Between two player
characters' windows, by right click (`QuickMoves`) or drag (`HeldItems.Reached`), `ItemMoveReach.CharactersNear`: 1000 X/Z, 60 when either is imprisoned or the
source stands in such a town (#1378). Between an open loot and a character other than the one who opened it, by right click (`CarrySystem.LootNear`) or drag
(`CarrySystem.DragNear`): the same, and 60 when the move is stealing, as for another faction's body (#3626). Same owner: always allowed. A carried, unconscious squad member trades through its own window (**Observed** in the original 1.0.68, plain game, 2026-11-13: Zepp carries the unconscious Beep into a
bar and trades with the barman; Beep's portrait clicked during the trade shows Beep's window beside the trader's, an item dragged from it to the trader sells for 27 and
dragged back buys for 27). Meitou: an open trade passes to a knocked-out player character within 1000 whose window is used and stays with them, so stock dragged
or right-clicked into that window is bought and their goods sell (`TradeSystem.Trades`, `Parties`; `HeldItems.KeepHeld` keeps a stock lift for them); opening a trade
needs a conscious one, and a dead one does not trade. A container's window (`ContainerAccess.ContainerFor`) likewise serves a
knocked-out, imprisoned or carried character in reach of it.

Which windows trade (**Observed**, `FUN_14070ff10`, asked by the drop `FUN_140715560` and the right click `FUN_140714a20`): a move is a sale or a purchase when one
of its two windows was opened by the trade (`FUN_1407918a0` flags the customer's and the trader's, `FUN_14070f2a0`) and not both are the player's. So the window of a
building of the player's (a storage, a bench, a mine) that is open beside a trade sells straight to the trader and buys straight from it, with no character in
between; the drop treats every section of the building's window alike but the output ("out"), which takes nothing, so stock dropped on a bench's input is bought into
it. The reach is the one above between the building and the trader: 1000, or the flagged one when the building stands in a town that restricts, wherever the player's
characters are (the lift `FUN_1407139a0` asks `FUN_14070d290` with the building as both owners, so it never refuses). The money is the building's faction's
(`UseableStuff` slots 0x1b0 / 0x1b8: `FUN_14054e560`, `FUN_14054e5d0`). A building has no character behind its window (`FUN_14070cfe0`), so a stolen item out of it
is neither asked about (`FUN_140715290`) nor caught (`FUN_140793770`, `FUN_140793490`); only the smuggling check is left. Meitou: `ProductionSystem.TradesAt` for the
drag (`HeldItems.Reached`, `HeldItems.PlaceInSlot`) and the right click (`SellItem.Site`, `TradeSystem.SellFromMachine`), for a machine of the customer's own faction
(#3601); an item lifted out of a machine its character does not reach (`HeldItem.ForTrade`) can only be sold, put back or dropped at the machine. A right click on
the stock still buys into the customer's window only.

Opening a trade from dialogue (**Observed**, read): the Trade effect (`FUN_1409524f0`, the speaker's squad must have stock) only queues a pending open (kind 1, both
characters) on the player interface (`FUN_140791830`; kind 3 is loot/inspect, `FUN_140354dc0`); its per-frame update (`FUN_1406ea070`) opens both inventory windows
(`FUN_1407918a0`) with no distance test and no walk, so the trade opens where the conversation stands. The two queued characters are the conversation's
target (the player's talker, whose own character window opens) and the speaker (the trader's window), not the selection's. Only item moves are range-checked (above).

Closing a trade (**Observed**, decompile: every caller of the window close `FUN_1406e53d0`, the close-all `FUN_1406e5740`, the deferred trade close `FUN_140791890`
and every poster of GameWorld's system messages, list `+0x5c8`): no caller closes the trade's windows for distance, either party moving, a fight or a knock-out
(distance **Verified** in the original 1.0.65 with the Kenshi harness, 2026-11-17: a trade opened with the Construction Trader by "Let's trade." kept the
trader's, character's and bag windows open with the customer 1600 X/Z away, where a right-click sale posted "Out of trading range."). They
close when the player closes them (close button, Esc `FUN_140917120`), when another trade or loot opens (`FUN_1407918a0` closes all first), when a window's owner is
destroyed (`FUN_140622a80`), and when every inventory window closes (`FUN_1406e5740`): after an item move with result 8 "Got caught stealing.", 9 "Got caught selling
stolen item." or 15 "Attempted smuggling!" (`FUN_140713d20`, `FUN_140715560`, `FUN_140712490`), and with a town alarm against the player's (system message 9,
[town alarms](#town-alarms)). The deferred trade close (ForgottenGUI `+0x5c`) is set only by the loot order's end (`FUN_1403466a0`). A paid trade's item moves are
unflagged, so 1000: the flag the trade window passes is the stealing test `FUN_140711740` (`FUN_140715560`, `FUN_140712490`). No trader is held for a trade: the Trade
effect only queues the windows. Meitou: an open trade lasts while both characters are in the world and the customer is the player's with an inventory
(`TradeSystem.Parties`); beyond 1000 of the trader its items stay put with "Out of trading range." (`TradeWith`, `HeldItems.PassTrade`); no trader is held, the
customer's Trade order (a 12 that opens the trade on arrival, [order queue](../simulation.md#order-queue)) chasing a moving one; the close-all is `World.CloseInventories` (the open trade, container and loot at once, `PlayerState.InventoriesClosed` for the interface's windows).

Meitou (engine choices): window moves to and from a machine or storage need the character within `ProductionSettings.TransferReach` 40 of the building's footprint hull (for the
bounds radius + 40) or within 60 of its position (so a small storage is never stricter than the original; a General Storage Chest's hull is about 14 x 9, **Observed** with the probe, #505), to and from a container within `ContainerAccess.TradingRange` 60; both post "Out of trading range.". The loot window closes beyond 1.5 x the carry reach, or over 20 units apart in height (Meitou: the reach is on the body's floor, and the looter walks to that floor, #292; the height is the body's root or the floor under it, as a big ragdoll's root rests well off the ground: a downed Cleanser Unit 67 over the terrain, **Observed** on a player save). A held item given to a
character: within `HeldItems.GiveRange` 1000 of its window's owner, `StealRange` 60 out of a non-player window. No faction or floor test, no sound (`gui_notrade` is in no bank, [audio](../audio.md)).

### Who trades

- `IS_A_TRADER` (dialogue condition 9, `FUN_1405cff70`) and the stock are the squad's: they read the SQUAD_TEMPLATE `is trader` through the character's platoon (**Observed**, `uses_is_trader`).
  The CHARACTER field `is trader` (fcs.def) is read by no function through its string (**Observed**: string xrefs list only the three platoon readers).
- A trade is opened by a dialogue line with effect 1 (DA_TRADE). It ends the conversation (the game resumes) and queues the window's open on the player interface (`FUN_140791830`);
  neither the opener (`FUN_1407918a0`) nor the trade windows make a mover, order, AI or pause call, so the trader runs its own AI while the window is open (**Verified**, `FUN_1409524f0`). In the data only the shopkeeper's dialogue has one (**Observed**, walk of the dialogue references): Thieves Guild, Shinobi
  Trader 3 lines, Thief Boss, Thief, Ninja Guard and the squad's `dialog squad` (TOUGH 1234) none; Skeleton Barman, Smuggler Barman, Stone Camp Trader yes; Shop Guard, Traders Guard, Slaver,
  Samurai no. Of 125 trader templates with vendors in the probe load order, 89 mark a member CHARACTER `is trader`.
- DA_TRADE needs no stock: the window shows the trader's squad stock, for a squad with no home building its members' worn bags merged ([trader window](ui-screens.md#6-inventory-trade-dialogue-build)),
  so a squad that was never filled trades what those bags hold and buys with its purse. `Caravan` (1161, Traders Guild) and `Caravan NW` (43970) have `vendors` (`caravan (survival
  items)`) but no `is trader`, and their boss's Trade line (48150) has no condition: in the unmodded game the squad stock is never filled (**Verified**: the factory and the restock reach the
  squad filler only through `FUN_1404ff5e0`, which refuses a homeless squad without `is trader`; the filler without that test, `FUN_1404fe970`, has no caller: no call, jump or pointer
  to it or its thunk in the exe). What they sell is their pack animals' loads: a new animal's bag is filled from its squad template's `vendors` whether or not the squad trades
  ([pack animals](animals.md#pack-animals), **Verified**), so a Caravan's 1 to 3 Pack Beasts carry up to 40 survival items each, once, with no restock. The boss and the `Caravan trader`s
  wear their `Trader's Wooden Backpack`, empty: a CHARACTER `backpack` entry counts with val0 above 0 and weighs its val1, a val1 of 0 weighing 100 (`CharacterHuman::setupInventorySections`
  `FUN_14062c4e0`, **Verified** by disassembly at `14062d12b`: the zero weight is replaced by 100.0 before the entry is added; 33 of the base data's 66 CHARACTER entries are (1, 0), the Hive
  Caravan Boss's among them), and one is drawn when a roll in [0, 100) is below the sum. `weapons` do the same with val2; `crossbows` do not (a val1 of 0 never draws). **Observed**: the owner's
  saves with ~100 mods (1.0.65, 1.0.68) hold Caravans with an `inventory refresh time`, which the saver writes only for `is trader` (`FUN_140372ef0`), so a mod sets it. Meitou (#657, #3150): `PackLoad` fills every new pack animal's bag; a homeless squad whose members wear backpacks trades directly from those worn backpacks (`Shop.UsesBags`, `ShopView`, dropped when the trade ends for a non-trader squad so the goods stay in the bags to be looted if killed), while a homeless squad with no worn bags falls back to a virtual squad stock. A
  housed squad without a shop trades from its home's stock containers through a building shop's window for that trade (none without containers).
- Meitou (the right-click Trade verb, engine; it starts a conversation on arrival if the selected opening line has no path to a Trade effect; direct trade opens if there are no Trade lines or the opening line leads to a Trade effect, conditions of the lines below it not checked. This preserves refusals such as the base `trader1`'s "I ain't trading with no thief!" needs DC 23 STOLE_FROM_ME on the talker, **Verified** in the base data, `DialogueSystem.OpensTrade`, #1506; the tag sits on the squad's one entry for the whole player faction, so once any player character is caught stealing the shop refuses all of them, as the original does, [squad memory](dialogue.md#squad-memory), #1963): a member of a shop squad, or of a homeless squad whose template has `vendors` (a Caravan), whose record sets `is trader` or whose
  dialogue reaches a Trade line (`DialogueSet.Trades`, conditions not checked); and every member of an independent squad of the player's
  faction that a code mod gave a shop ([shopkeepers of the player's faction](../simulation.md#shopkeepers-of-the-players-faction-meitou-only), Meitou only). A trader held in a cage or on a pole offers no Trade (engine choice, #641), nor does a vendor the server's [vendor respawn](../simulation.md#vendor-respawn-meitou-only) replaced; an open trade stays open when its trader is caged, as the original's ([closing a trade](#trading-range)).
- A character with nothing to say to the lead does not trade, whatever Trade lines it has behind failing conditions (**Verified**, decompile):
  `FUN_14067aa50`, which gates the quick right click's talk (`FUN_1407fb410`) and the menu's Talk entry, ends in the line pick (`FUN_14067a0c0`) for
  the nearest selected character and answers false when no line passes, and the trade window's open (`FUN_140791830`) has two callers, the loot
  order's start and the line effect's `FUN_1409524f0`. So a bar guard to whom a mod gives a Trade line for player towns sells nothing elsewhere
  (#3277). Meitou: such a trader gets no order and no Trade verb, and a Trade order that still reaches one opens nothing
  (`DialogueSystem.OpensTrade`). Two kinds trade with no line to say (engine choice, nothing in the original opens their trade): a trader with no
  Trade line at all (`is trader` only, `CharacterSnapshot.TradesWithoutTalk`), and a shopkeeper of the player's faction whose Trade lines all fail
  (a code mod's shop, Meitou only).
- The Trade verb is offered to a trader with Trade lines when any line passes, and its direct trade checks the conditions of the opening line only,
  not those of the lines below, which that line's effects and the replies chosen can change (engine choice, `DialogueSystem.LeadsToTrade`). So a
  Trade line that fails under an opening line that passes still opens the trade from the menu; the quick right click always goes through the talk.
- A shop squad can have several traders: Flotsam Village's armoury (50348-rebirth.mod, 3 Flotsam Ninja + 3 Flotsam Refugee) has three same-named Flotsam Refugee traders, since the
  refugee's dialogue package reaches Trade under `IS_A_TRADER` and `IN_MY_BUILDING` only (**Verified**: a save of the original holds the same 6 members, and the dialogue data; #180).
- The context menu's pick-up verb tests "not a trader" with `FUN_1405cff70` itself (`FUN_140796f80`, **Verified**), so any member of a trader squad counts, guards included. Meitou: `World.VerbFactsOf` reads the squad template's `is trader`.
- Shop squads with no such member (8 in the probe load order: bank, armory UC, holy Armoury, holy General storage, farm shop UC, Crab Man Shop, Shop bar black desert, Cannibal
  hunter hq) cannot be bought from in the original either (**Observed**, owner's play); their stock is only in their home's containers.
- **Wages** (CHARACTER `wages`, 108 non-zero; `Character::giveBirth`; `GameWorld::dailyUpdates` `0x140786900` is an empty `ret` and `Character::dailyUpdate` `0x1405d2790` has no callers in 1.0.68): a character not of the player's faction *sets* its squad's money to them
  when made, to 0 too, so the last one made (leader, squad, squad2, then animals) decides (**Verified**, 1.0.65 live, the squad's money read from memory: `Caravan` and `Caravan NW`, whose Pack Beasts come last, 0; `Bounty hunters
  wandering between towns` 0 in the 4 that rolled a Bonedog, 2000 in the 4 without; `Police small` and `Holy Army Patrol`, a waged leader and unwaged men, 0; `Slaver caravan`, waged guards last, 2500; The Hub's own mercenaries, an unwaged
  Mercenary Heavy last, 0). "Made" is a character born without saved state: `giveBirth` (`FUN_14062b210`) skips the wages, like the bounty
  roll and `slave`, when it is given one (**Observed**, decompile), so a character coming back from a save or from out of the world keeps its squad's purse. Meitou
  (`SquadWages.Pay`, run by `TradeSystem`): once for a squad first seen after the system's first pass unless it is `Squad.Restored`; the pass runs before the shop fills, as `giveBirth` precedes a new shop's first fill, whose purse replaces the wages (`FUN_14095b210` sets the platoon's money `+0x88`, **Verified**: a "Shop Guard" (wages 2000) does not leave its trader with 2000, and day rollovers do not overwrite shop purses, #2574).
- **Spawn money** (CHARACTER `money item prob` / `min` / `max`; `RootObjectFactory::process`, **Verified**): a newly made non-player character gets money items worth U[min, max]
  when a [0, 1) roll is at most prob (so 80-100 always pass); what does not fit is lost. Meitou: one stack of the `Cats` item (`ItemFactory.AddSpawnMoney`).

### NPC purchases

Goal 118/119 shoppers: the sale is `FUN_14074a630`, called by [`FUN_1409a14b0`](ai-tasks.md#town-goals). One unit per sale; the buyer is the shopper's character, the seller the inventory of a shop counter in the shop building (function 9 BF_SHOP only, `FUN_14054add0`: the barrels, baskets and boxes of functions 2 and 13 a shop restocks are never sold from, nor a trader's carried stock; **Observed**, decompile of 1.0.68). Meitou: `TownFixture.SellsToShoppers` (`NpcTrade`, and `TownPlaceIndex` for what a shop stocks).
- **Price** (**Verified**): the item's slot 82 `FUN_1407915b0` (stack price) of the single unit, called with the sell flag = "buyer's faction has `+0x250`" (the player's faction), so an NPC pays the buying
  price. The trader factor `FUN_14079e6d0` takes its culture price and `buy mult` from an open trade window only (`FUN_14070e2d0` / `FUN_140710e10` read the trade-window set `DAT_142132be8` and answer
  null/1.0 with fewer than 2 entries), so with none open it is 1, and the market factor needs a town from `FUN_14070d170` (**Observed**: none outside a trade, the tooltip prices of ui-screens.md; the context
  that function reads, `DAT_142133f90` + type descriptor `141f396a0`). A window the player has open at that instant would price the NPC's unit by the player's trader (**Observed**, not modelled).
  The stolen x0.5 of `FUN_14079e6d0` (stolen from the player's faction) applies in any case; not modelled.
- **Money** (**Verified**): the buyer's purse is `Character` slot 55 `FUN_140791660` (player's faction: the player's purse; else the squad's `Ownerships` at platoon `+0x88`, no squad: 0); it must be at least
  the price ("I can't afford that.", nothing moves). Spending is slot 54 `FUN_1407965f0` -> `Ownerships` slot 0 `FUN_1407cbaa0`. The seller's is the building's (`FUN_14054e560`: the squad registered on the
  building, else the owner faction's); the price is added there. Meitou: `Squad.Money` of the buyer's squad, of the squad living in the building (none: lost). **Observed** (disassembly): the building that
  takes the money is the shop counter itself (a UseableStuff, whose `FUN_14054e560` pays the target of its own handle, else its owner faction), so a counter the player built pays the player; Meitou:
  `PlayerState.Money`.
- **The item** (**Verified** flow, **Observed** names): the stack of 2+ is split (a clone of quantity 1, the original -1), a single item is removed from its section. When the seller inventory's owner is not of
  the player's faction **and** `rand()/32768 > 0.2` (`DAT_1416885d8`), the add-to-buyer call is skipped: the unit is paid for and gone, the buyer gets nothing (80 %). Otherwise `Character` slot 45 `FUN_1405cb400`
  puts it into the buyer's inventory; it is never equipped or used here; without room: "No room for that item.", the unit goes back to the stock and nothing is paid.
- After a unit is bought for more than 0 (kept or not), with the GUI global `DAT_142133ae0` set, the price floats over the shopper and `Sell_Item` posts on it (**Verified**, `FUN_1409a14b0`; the sound in Meitou:
  [audio](../audio.md#characters-footsteps-combat-voices); the floater's look: [ui-screens](ui-screens.md#8-damage-floaters)); the flag is the one the hide-interface action flips, so
  neither happens with the interface hidden. Meitou: `Floater.Price` and `SoundKind.NpcBought`. Not modelled: the speech text on failure (slot 56 `FUN_1405c9950`). Engine choices: unique items are never sold; a house's
  shop counters filled by `FillHome` are sellers too.

### Building shops (**Observed**, decompile)

- **Which** (squad factory `FUN_140583a10`): a squad whose template has vendor lists (`FUN_140959420`, **Verified**: its `vendors`, else by its building designation the owner
  FACTION's 2/5 `item spawns armoury`, 3 `bar`, 6 `treasure`, 8 `HQ`, 9 `resident`, 11 `resident small` (`FUN_140958560`; the designation lists only for a building fill: the squad filler's `FUN_140959a90` passes no building, so a squad stock reads `vendors` alone); `is trader` is not tested; Meitou `ShopFiller.VendorLinks`) with a home building is filled by
  `FUN_14095b210` into its home; one that also made prisoner or slave squads goes through `FUN_1404ff5e0(squad, 1)` instead, whose branch is chosen by the home handle's type (**Verified**): no home (0xb) fills a squad
  stock only for `is trader`; a home building (0) never makes a squad stock, it fills the home's containers (`FUN_14095b9d0`) and returns, retried next update, when the building or its interior is missing. So a housed
  trader with prisoners stocks its home like one without (Meitou `TradeSystem.Stock`). **Verified** (`FUN_14095b210`): it gathers the building's containers (`FUN_1409562f0`) and returns when there are none, so a home without stock containers gets nothing and Meitou makes no squad shop for it either (the base and mod data in the install: 268 shop templates with a level-data home, all with containers).
  A faction test (`+0x250 == 0`) gates both. `FUN_14095b210` also refuses a child object (door, mounted turret; [squad factory](factions-squads-towns.md)). So a resident without `is trader` (e.g. `flotsam refuge`, vendors `house contents`) gets its home's containers stocked. A trader template with no `vendors` but a designation list is filled the same way (`TradeSystem.HomeTemplateOf` accepts a trader whose vendors are empty; one with vendors goes through the shop path); in the merged base and mod data one template is affected (Ninja Gang of rebirth.mod: `is trader`, designation list, no `vendors`), none of the base game.
- **Restock** (`ActivePlatoon::vfunc_4` calls `FUN_1404ff5e0(platoon, 0)` once `inventory refresh time` passes): the home branch skips a building whose interior object's `+0x10` is set,
  returning before the next refresh time is set (`+0x1f8`, `vendors refresh time` hours on), so it retries every update; the first fill passes 1 and never skips. Every fill clears: `FUN_14095b9d0` and the squad factory's two direct calls pass the clear flag as 1, the factory's
  calls the specials flag too (**Verified** by disassembly, `1405840bc` and `14058648d`). **Verified** (decompile): `+0x10` is
  the interior's parts (`BuildingInterior`, made in `Building::setup` `FUN_140551b20` / `FUN_1405774d0`; built by `FUN_140561bb0` from the record's `interior` list when the interior is
  turned on, `FUN_140561d10`; freed by `FUN_14054b130`). The interior view (`FUN_1407f7230`, every frame over `PlayerInterface` `+0x2b0`, the player's characters) turns
  on (`FUN_140562540`) every standing building with an interior that one of them is in or on (location, slot 59) and resets its keep-open timer (`BuildingInterior +0x28`) to 10.0 s.
  Once no player character is in or on the building, `Building::threadedUpdate` (`FUN_14054b110`) -> `FUN_14054a790` counts `+0x28` down by the game-time step (while not paused, not in the interior editor and complete),
  and `Building::update` (`FUN_1405626a0`) -> `FUN_14054b690` frees `+0x10` via `FUN_14054b130` once `+0x28` falls below 0 ([closed interiors](../render-objects.md#closed-interiors), also **Verified** in the harness for #930).
  So a shop skips restock while a player character stands in or on it (or for 10 game seconds after leaving) and restocks once that timer expires or on load (**Verified** with the Kenshi harness, 1.0.65, #833: the
  Wanderer standing in the Hub's bar (`Bar blackmarket`, 24 h) through 26 game hours left all its containers unchanged; a quicksave and its load then gave every container new
  stock at once). Meitou (`Squad.HomeInteriorShown`, `Squad.HomeInteriorUntilTick`, `TradeSystem.MarkShownHomes`): set each
  tick for a squad whose standing home a living player character is in or on and kept for `World.InteriorKeepOpenSeconds` (10 game seconds) after leaving; while set, a building shop's restock
  waits, its time unmoved (#833). It is set only once a stock pass has looked at the squad (`Squad.StockChecked`), so a restock a loaded save has
  due happens at once with a player character inside, as the original's load above (#1719).
- **Production** (**Observed**, a search of the decompile for production-building calls and keys): no filler reads a production building (`FUN_14095b210`, `FUN_14095b9d0`, `FUN_14095a5b0`, `FUN_1409562f0`, `FUN_140958740`, `FUN_140959800`);
  town production reaches a shop only as a worker's ditch into one of its stock containers ([ditching](ai-tasks.md#ditching)), which then sells it until a restock clears it.
- **Homes are filled once** (**Observed**, decompile of 1.0.68): only a trader's platoon restocks on its `inventory refresh time`; a resident without `is trader` gets its
  home filled by the squad factory when the platoon is made, and again only when it is remade (the [remake mark](factions-squads-towns.md#off-screen-world)), each fill clearing the containers it uses.
  An emptied home stays empty through days and loads (but under a server's [loot respawn](../simulation.md#loot-respawn-meitou-only)). Meitou (`TradeSystem.FillHome`, `Squad.HomeFilled`): one fill with the specials when the squad is made or remade, the used containers cleared
  but their unique items; a squad a save gives back, or one coming back into the world after its fill, is not filled again. `StockEmptyHome` (a template that made no squad) runs once, when the town is made ([`started`](factions-squads-towns.md#off-screen-world)), and fills only containers
  holding nothing but unique items ([artifacts](#artifacts)), engine choice. The stock rolls as a building shop's and is placed as below (`PlaceFill`, `HomeStock`); the purse is untouched.
- **Observed** in the original (KH 1.0.65, a new "The Slaves" start, `kh containers` after 50 s of play): in Rebirth only the four garrison towers' containers (`rebirth garrison`, `vendors`) hold items, 6 to 12 each; the workmaster / cage guard houses (designation 0 and 10, no lists) and the slave processing HQ (8, the Holy Nation has no `item spawns HQ`) stay empty, as in Meitou (#768).
- Meitou, traders (`TradeSystem.RefillBuilding`, `PlaceFill`): each fill of a building shop unlocks its stock containers, clears only the usable ones but their unique items and spreads the same way over them; the others keep what they hold, unlocked (with Fixes "Shop restock clears all containers", `World.ShopRestockClearFix`, on by default, [optional-fixes](../optional-fixes.md#sold-items-survive-a-shop-restock-2262), non-unique items are cleared from every stock container in the shop). With none usable nothing is made, the purse and the specials untouched, and the restock time moves on (`FUN_1404ff5e0` sets it after the filler returns).
- **Containers** (`FUN_1409562f0`): the home's interior objects whose functionality is 2 BF_RESOURCE_STORAGE, 9 BF_SHOP or 13 BF_GENERAL_STORAGE and that have an inventory. Each
  has a type (the `StorageBuilding` field `+0x440`, read as a function 2 building's `itemtype limit`; ITEM for any other building, **Observed**), its section's `limit inventory`
  list (function 2 only, [storage](buildings-production.md)) and its lock's level (0 without a lock).
- **Spread** (**Verified** by decompile, `FUN_14095b210`, `FUN_14095a5b0`, `FUN_1409565e0`, score `FUN_140952df0`; **Observed** in the original, #685's video of the Flotsam Safehouse:
  bread, dried meat, kits and clothes over every barrel and basket; read, not traced: the item's `+0x13c` as its record type). The unit value below is the item's vfunc `0x288` (slot 81, the unit price, with
  `sell` false; **Verified**, decompile): its trader and town factors come from the open trade window (`FUN_14070e2d0`, `FUN_14070d170`), none while
  shops fill, so T is 1 (`DAT_14167c308`) and a blueprint is worth its research `money`, not the `BLUEPRINT_ITEM` record's 600 (Meitou `Market.UnitValue`). The filler unlocks every container, then drops those that cannot hold what the template's vendor lists make: one of
  another type than ITEM with no entry of that record type, one with a list holding none of the entries. With none left nothing is made. The rest are ordered by lock level,
  highest first, optionally cleared (unique items stay), and each special item goes into the first container that takes it of a `random_shuffle` of them. The vendor items, each a
  stack as the draw made it (the money stacks too), are ordered by unit value, highest first (`FUN_140969ff0` over reversed bounds; equal values keep no defined order, Meitou breaks the
  tie by record id). The first half of them (trunc(count x 0.5), at least one): the containers at least half full (used cells / cells; a one-item storage:
  quantity / capacity) are dropped from a working copy for good, each other gets score + U(0, 1) x 0.01, and the item goes into the first that takes it, highest score first.
  Score: 0 when the lock level is above 0 and the item's value is below 10 x the level (not for a money item); else level + 1, for an ITEM container as it is without a
  list, + 150 for a listed item, 0 for an unlisted one; for a container of another type x 1.5 for an item of that record type, else 0; x 100 for a money item (`item function` 14).
  Each later item: the whole list is shuffled again and the item goes into the first that takes it. "Takes" (`FUN_140954480`) is the section's own test
  ([by hand](buildings-production.md): a WEAPON-limited container only weapons, an ARMOUR-limited one only armour, a listed one only its list), topping up stacks first, then the first free cell row by row. What fits
  nowhere is destroyed; a stack a container took only part of goes on with the rest to the next one (the placing loops stop only once the item itself is in an
  inventory, its `+0xd8`); then each container holding something is locked. So cheap goods never score
  for a locked container and a Weapon Cabinet ends up with the weapons only. Meitou `HomeStock.Spread` returns what went in, the purse's value.
- **Bag copies** (**Observed**, `FUN_14057c030`, `FUN_140763810`, split `FUN_14074a950`, spread `FUN_140954480`): splitting a stack or spreading stock
  constructs each new bag from its template, with its own inner inventory sized by `storage size width/height`; the source bag's items are not copied.
- **Special items** (`FUN_140958740`, **Verified**): on a refresh with specials, the template's `special items` (ITEM, 34 templates) and then its `special map items` (MAP_ITEM, 10), both when both exist: v0 of each,
  in stacks of at most the record's raw `stackable` (a map item too; the stack limit of 1 for map items is not used here), flagged unique with their quantity, offered to the building inventories first; what fits nowhere is destroyed. Meitou (`ShopFiller.Specials`,
  flagged `Unique`): a squad's into the stock before the vendor items, a building's each into the first usable container of a fresh shuffle (`TradeSystem.PlaceFill`).
- **Count**: n = round(U(0.8, 1.2) x `vendors fill total amount` x wealth), at least 1. Items: the vendor lists share n by weight as for squads (`FUN_140959800`, **Verified**: each list's share is (v / sum) x n in floats rounded half away from zero, and the last list takes max(what is left, its own share), so the total can exceed n; Meitou `ShopFiller.Shares`). The weight v is the link's raw v0: **Verified** by disassembly (`1409598b4`, a `cvtdq2ps` of the int with no test), so a list linked with v0 0 gets an own share of 0 (unlike a list entry's 0, which counts 100), the last list still taking what is left (template `vendors` in the merged base and mod data of the install: 629 links, none 0 or below). The rounding (`FUN_1409b32b0`, **Verified** by disassembly) truncates with `cvttss2si`, so when every v0 is 0 (0 / 0) each share is int.MinValue, and a negative share makes the draw take the list's own `items count` (40 when below 0): every list then draws its `items count`. Each list's money roll (`FUN_140956060`, **Verified**, decompile) pays nothing when `money item prob` is below U(0, 1), else `money item min` + an int in [0, max - min] clamped to [min, max] (`FUN_1409b3b40`; min when max is below it); all lists roll before the first draw and the rolls are summed
  and made into money items at the head of the fill (the item manager's `FUN_1401641d0`, **Verified**, decompile): its denominations (`FUN_140165c10`) are every ITEM of
  `item function` 14 with a `value` above 0, dearest first, at equal value the larger `stackable` first (comparator `FUN_1401640a0` under a sort over reversed bounds);
  each takes amount / value of what is left, in full stacks of its `stackable` and then the rest (base data: String of Cats 10, then Cats 1, both `stackable` 100).
  Meitou `ItemFactory.MoneyStacks`; a `stackable` of 0, which would divide by zero in the original, counts 1.
- **List entries** (`FUN_140956ba0`, **Verified**): `items` ITEM, `weapons` WEAPON (with `weapon manufacturers`), `armours` / `clothing` ARMOUR, `containers`
  CONTAINER, `blueprints` RESEARCH (a blueprint item), `crossbows` CROSSBOW, `robotics` LIMB_REPLACEMENT, `maps` MAP_ITEM; `armour blueprints` / `crossbow blueprints` /
  `backpack blueprints` name gear and give its `<id>.TECH.1` research's blueprint (skipped when missing), never the gear. The builder reads `weapon manufacturers` first,
  then the lists in the order `weapons`, `items`, `armours`, `clothing`, `containers`, `blueprints`, `crossbows`, `robotics`, the three gear blueprint lists, `maps`, each
  taking only records of its type (Meitou `VendorList.From`, the table's order). Merged base data: `armour blueprints` 318,
  `blueprints` 141, `crossbow blueprints` 20, `backpack blueprints` 0 entries. A `weapons` entry is stocked only when it is a `weapon types` entry of one of the list's
  `weapon manufacturers` (the types of every listed manufacturer form a set, a weapon outside it logs "No valid manufacturer found for weapon" and is dropped, an empty
  set skips the whole weapons branch); other lists are not gated. Every entry goes into one weighted table of the list with its v0 as the weight, a v0 of 0 counting
  100 and a negative v0 left out; v1 and v2 are never read (the thirteen weight loads, the manufacturers' and the twelve branches', take each reference's first int, and
  the builder loads nothing at +4 or +8) (**Verified** by disassembly: every list branch, `items` and the twelve inserts, compares the weight with 0.0 and replaces a 0
  by 100.0, `DAT_141683250`, before the insert `FUN_1405778d0`, which skips a weight not above 0). Meitou `VendorList.From`; a shop fill leaves out the entries of
  weight 0 or less (`ShopFiller.DrawLists`). Only the `items` branch tests a forbidden set (**Verified**, decompile): the FACTION record's own `forbidden items` and those
  of each of its `trade culture` records (`FUN_1407fe270`, `FUN_1407fd9a0`); the other branches and the town's culture play no part (`ShopFiller.Forbidden`).
- **Draw** (`FUN_1409555d0`, **Verified** by disassembly; the building filler reaches it through `FUN_140959800`, the squad filler `FUN_14095ab10` through
  `FUN_140959a90`; the two marked **Observed** are decompile readings): a list's share is drawn one unit at a time from its table; a table of one entry is taken with no roll (`1409557dd`), else a float roll
  in [0, total weight) against the running sums. The draw ends when the table is empty. A weapon (`1409558b3`): a manufacturer from the list's own table
  (one with no roll; none ends the draw), then the factory; no item ends the draw; a weapon is always a new item. Anything else first rolls a grade (a
  crossbow `FUN_140955210`, a limb `FUN_140955370`, everything else the faction's armour table, **Observed**), then tops up the first item of the whole fill (every list's,
  `140955aa6`) of its record whose quantity is below the record's raw `stackable` (a missing field reads 0, so gear, RESEARCH and records without it never
  stack here), else is made anew by the factory, whose result is read with no null test (`140955afc`: a failed make would fault). A blueprint (item type
  90) or map (102) made anew leaves the table (`FUN_140969100`, which drops every entry of that record) until the list is next fetched, so a fill stocks
  each blueprint and map at most once per list. Meitou `ShopFiller.Draw`; engine choice: an item other than a weapon that cannot be made ends the draw too (the
  install's data has none: 157 lists checked).
- **List cache** (`FUN_1409592a0`, **Verified**, decompile): one table per (list, faction), built once (`FUN_140956ba0`, so its forbidden items are left out for
  every user of that key) and kept for the game session: the "Reset game" step `FUN_14036cb80`, which a load, an import and a new game start run
  (`FUN_14047c310` actions 2, 3 and 4), deletes every table (`FUN_1409543a0`). A blueprint or map made anew is noted in the table with its weight map's weight
  (the last insert's) as it leaves (`FUN_1409540d0`, `FUN_1409555d0`); each fetch first puts the noted ones back (`FUN_140953250`): each once, at the end of the
  table, so a record listed twice comes back once. The users: the shop draws and the usable-container test (`FUN_140959800`, `FUN_140959a90`, `FUN_140959d30`)
  fetch per list each fill; an item slot fetches once and keeps the table (`FUN_140547e10`, so what its later picks take comes back only on another user's
  fetch); a camp's `loot spawn` fetches per entry (`FUN_140938440`); a pack animal's load fetches per list and then picks its `items count` (`FUN_14074a3d0`).
  Meitou `World.VendorTables` (`Items.VendorTables`: new with each world, as the original's is reset with each session; not saved), used by `ShopFiller`,
  `TradeSystem.VendorEntries`, `ItemSlots`, `PopulationCamps` and `PackLoad`.
- **Weapon level** (**Verified**, decompile): the draw hands the weapon factory `FUN_140580750` the manufacturer and a quality of 0; the factory picks the model and
  sets the level from it (its v0, or the fallback 1057 / 1058 level plus `overall level`, [loose items](factions-squads-towns.md#loose-items-in-buildings)). Meitou `ShopFiller.Weapon`, `Maker`.
- **Squad stock** (`FUN_14095ab10`, **Verified**, decompile): `FUN_140952f70` gathers the worn backpacks' `backpack_content` sections of every standing (not down, vfunc `0x30`) member of the platoon, returning early without rolling or touching the purse if none wears a bag; `FUN_14096a190` (`FUN_1409652d0`) sorts pack animals' bags first (owner vfunc `0x248`), then humanoids'; each bag is cleared of non-unique items (`FUN_14074a5b0`), and the drawn units are placed dearest first by unit price (`FUN_140969ff0`, `FUN_140954480`; ties by record id in Meitou), splitting partial stacks across bags and destroying what fits nowhere.
  Its trader window is a copy as a building's is (**Verified**, decompile: `FUN_140953f90` makes the same wrapper `FUN_140953850` for a homeless trader,
  gathering its members' worn backpacks' `backpack_content` sections, and `FUN_1409528d0` auto-adds every item but those of `item function` 14), so the money and its cells stay out of it.
  Meitou (#3150): a homeless NPC squad whose members wear backpacks (`Shop.UsesBags`) stocks and trades directly over those worn backpacks (`TradeSystem.SquadBags`, `RefillSquadBags`, `ShopFiller.StockBoxes`, `ShopView`, saved in the characters' inventories with `meitou shop` as `[]` and `meitou shop bags` set), so killing or knocking out a caravan lets the player loot its stock from its pack animals and traders; a code mod's faction shop or a homeless squad without worn backpacks keeps its goods in `Shop.Stock`.
- **Purse** (the platoon's money): `vendor money` < 1: trunc(clamp(0.25 x value of the placed items, money stacks included, special items not, 3000, 25000) x wealth); else trunc((`vendor money` + r) x wealth) with r an int in
  [-trunc(0.4 x `vendor money`), +trunc(0.4 x `vendor money`)] (**Verified** by disassembly, `14095b8b8`: the bounds passed to `FUN_1409b3b40`). Both fillers
  leave the purse as it was when the fill made no item, money stack included (`FUN_14095b210`, `FUN_14095ab10`). A Meitou server can give each player
  faction its own share of it ([per-player vendor cats](../simulation.md#per-player-vendor-cats-meitou-only)).
- **Wealth** = clamp(faction wealth, 0.2, 1), but the faction wealth function (`FUN_1402dd530`) is a stub returning 1.0, so wealth is always 1
  (**Verified**, kenshi_x64.exe decompile: 9-byte function, constant return). It scales only shop stock count, purse and nest spawn weight; no price reads it.
- **Trader window** (**Observed**, decompile): a copy of the containers. Each time it opens (`FUN_1406e6af0` makes the shop wrapper `FUN_140953850` anew) the merged section ([ui-screens](ui-screens.md#6-inventory-trade-dialogue-build)) takes a copy of every item of the containers but money (item `+0x124` function 14) by auto-add (`FUN_1409528d0`; an item with no room grows it by twice its `inventory footprint height`, `FUN_140954ba0`), then is arranged (`FUN_140749d30`, ARRANGE's per-section sort). Each copied item goes through `ShopTraderInventory::_addItem` (`FUN_140952730`, **Verified** by decompile), which calls `Item::resetAfterCopy` (`FUN_14075d6b0`, vfunc `+0x240`: resets quantity to 1 and refills charges `+0x118` to max charges `+0x114`) and `setOwnerHandle(NULL_HAND)` (vfunc `+0x2b0` with `0x141e3a5f8`: `FUN_1400d2160` on plain items, `ContainerItem::setOwnerHandle` `FUN_14076be80` on bags, which also clears contained items whose owner matches the bag's owner or faction), clearing the stolen mark on every item shown when a trade window opens or reopens (including at a fence). **Verified** by decompile: `FUN_1409528d0` passes the source stack quantity (`+0x12c`) separately to `FUN_140952730`, which forwards it to the section after resetting the copy. Its callbacks write the trade back: an item put in is copied to the first container whose section takes it (`FUN_140952c70`, `FUN_1409529e0`), the copy destroyed (`FUN_140799af0`) when none does while the item stays in the window; a quantity change adds or removes the difference (`FUN_140952cf0`); a removal takes the units from the containers' items alike to it, first container first (`FUN_140952da0`, `FUN_140952a70`): likeness (`FUN_14075d510`, **Verified** by decompile) is the same record, company (`Item+0xc0`, the save's `company sid`) and material (`+0xc8`, `material sid`), so a blueprint matches by its research; quality, condition and marks are not compared. ARRANGE arranges only the copy (`DAT_142135548` turns the callbacks off).
- Meitou (`Shop`, `ShopView`; a squad shop's window works the same way over its worn backpacks or stock): the goods stay in the containers (or worn backpacks), saved and hashed with their building (or members); a fill is rolled (`ShopFiller.Roll`) and placed in them (`PlaceFill` / `RefillSquadBags`), and a building shop waits while none is registered. The window is built when the trade opens and again after a restock while open, refilling charges and clearing the stolen mark on each displayed stack while keeping its unit count (#3162), and grows by twice an item's height when full on both building and selling (`ShopView.Put`, `ShopView.FindCell`); each tick what the trade changed in it is written back by comparing it with what it last matched (engine choice: the original reacts to each change); the units that left are taken from the containers' or bags' items alike to them, as the original's. The window is not state: unhashed, unsaved (`meitou shop` is `[]` for a building or bag-backed shop; an older Meitou save's stock under it goes to the containers or worn backpacks). Money items stay in the containers/bags and out of the window, as in the original. A save of the original holds a building shop's goods in its containers (the furniture entries' inventories, [save](../formats/save.md#zone-files)), a homeless trader's in its members' worn backpacks, and its next restock as the platoon's `inventory refresh time` (**Observed**, two saves), and no `meitou shop`: Meitou loads such a building shop or bag-backed homeless trader as filled (`Fills` 1, so no specials again), housed traders that make prisoner or slave squads too, and restocks it at that time, at most one `vendors refresh time` away, as for its own saves (`ShopSave.Read`). A bagless squad shop there gets a fresh fill (its stock is not read). A resident squad a save gives back was made, and its home filled, before that save, so its home is not filled again (`SavedPopulation` sets `Squad.HomeFilled`).

## Artifacts

**Verified** by decompile (`FUN_1400b90a0`, `FUN_140931a90` and the functions named below); the base data by probe.

**The towns' lists** (`FUN_1400b90a0`, run once the towns exist in a new game and in an [import](../formats/save.md#importing-a-game-savemanagerimportgame-fun_140378a30)).
From the first ARTIFACTS record in the original's list order ([boost containers](../formats/boost-unordered.md); base game: one, `44877-rebirth.mod`):
- `items` (ITEM): v0 units each, level 0. These are the item artifacts; the rest are gear.
- `armours` (ARMOUR): v0 units at level 80; `armours hq`: at level 95.
- `crossbows`, `robotics`: v0 units at level 95 and v1 units at level 80, each when above 0.
- `weapons` (MATERIAL_SPECS_WEAPON, a model): the WEAPON_MANUFACTURER other than `PLAYER_WEAPONS` whose `weapon models` lists it (the last one in the same list order, not in load order: a mod's own makers may list the models too, #3834); one artifact per
  WEAPON of its `weapon types`, each with the entry's v0 units, the model as material, the manufacturer as maker and the manufacturer's v0 for the model as level.
- In `items`, `armours`, `armours hq` and `weapons` the units are read by the entry's position among the entries whose record exists.

Base data: `items` Ancient Science Book 160, Engineering Research 30, AI Core 37; 29 + 24 armours, 6 crossbows, 16 limbs, 7 models (Catun No.1-3, Mk I-III, Edge Type 1) giving
223 weapons of 1 unit. An artifact's value is the [item value](#item-value) at its level without the sale multipliers (a weapon with its maker's `price mod`).

A town takes item artifacts when its TOWN `item artifacts max value` is not 0, those whose value lies in [`item artifacts min value`, max]; gear likewise by `gear artifacts min` /
`max value`. Types 0 (nest), 8 (nest marker) and 10 take none. Base data: 32 TOWN records (37 placed towns) with an item range, 71 TOWN records (64 placed towns) with a gear range
(37 of the 106 ruins have one or both; 77 placed towns take artifacts in all). Both towns and artifacts are sorted descending (`std::sort` over `rbegin..rend` in `FUN_1400b90a0`,
**Verified** in disassembly and against all 77 artifact towns of a fresh unmodded game): towns (`FUN_1400b8980` reversed) by max, min, TOWN string id, position x and z, then town
handle, highest first; artifacts (`FUN_1400b8830` reversed) by value, then the item, part 1 and part 2 string ids (after reversal, one without the part before one with it; two
without it compare equal), then level, highest first.

- **Gear** (a boost 1.60 `mt19937` seeded 11667085): first each gear town in order takes one unit of the first gear artifact in order that its range holds. Then every gear artifact,
  in order, gives each remaining unit to one of the towns whose range holds it, picked by `uniform_int` over them. One no town holds is dropped.
- **Items** (no randomness): an item artifact's units are spread over its towns in order by their max: with average = (sum of the maxima) / units and a balance starting at -1,
  before each unit a negative balance moves on to the next town (adding its max), and each unit takes the average off the balance. One no town holds is logged
  ("Can't find any towns for artifact: <name>") and dropped. A weighted pick of leftover units follows but is reached only by an entry of fewer than 0 units, which never ends (as does a gear entry of 0).

A town's list holds (item, part 1, part 2, level, units), its gear first, an artifact given to it again added to the same entry. It is saved in its GAMESTATE_TOWN (`FUN_1403709d0`,
read by `FUN_14036fc30`): int `artifacts count`, then per entry k the strings `artifact_<k>_itm`, `artifact_<k>_mat` (part 1), `artifact_<k>_man` (part 2) and the ints
`artifact_<k>_lvl`, `artifact_<k>_qty`; a load adds the entries whose item exists. An import keeps the states of the player's towns only (with Buildings), so the others start empty
and the player's keep their entries and get more.

**Distribution** (`FUN_140931a90`), the last step of the resident chooser (`FUN_1409370d0`). `FUN_140a0e760` runs that, once every newly active zone has loaded, for each
town not owned by the player that has a building in a zone made for the first time; a town with an empty list does nothing.
1. Its candidates (`FUN_1408cba20` over the town's loaded zones, `FUN_1408d10f0`): its buildings with an interior holding at least one object, not the player's, whose resident template
   has a non-zero SQUAD_TEMPLATE `item artifacts base value` (for items) or `gear artifacts base value` (gear), ordered by that value, highest first. With none at all the list
   is kept.
2. Each unit of each entry is made as an item at the entry's level (a weapon of the entry's maker and model) and flagged unique (`FUN_1400b8710` sets `+0x12a`, the
   tooltip's `[Unique]` on a general item: plain AI Cores show it too, #344; a Catun No.1 weapon holds the flag and shows nothing); the list is emptied. Items are ordered by value,
   highest first.
3. A new `mt19937(11667085)`: each item, items then gear, goes to a building picked by `uniform_int` among the first ones whose base value is at least the item's; with none it is
   destroyed (debug log "[Town] Artifact '<name>' has no building to be put in. Value: <v>").
4. In each building given items, its containers are its interior objects of function 2, 9 or 13 with an inventory: each one's first section is emptied (items destroyed, unique ones
   too), and they are ordered by their lock's level, highest first. The building's items, highest value first, go one by one into a container picked by `uniform_int` among the
   first 1, 2, 4, ... (doubling per item, at most all); one its list or type refuses ([Storage](buildings-production.md)) or that does not fit tries the others in an order shuffled (MSVC 2010 `random_shuffle`) by a copy of the generator taken
   after step 3. Then each container holding something is locked. What is placed nowhere is destroyed.

Ties (equal base values, item values or lock levels) and the order in which the buildings draw follow memory addresses.

**Afterwards.** The resident chooser only records each building's squads (`FUN_14057f4c0` makes no characters); a squad is built when it first loads (`FUN_1404ffad0`), and only
then does a shop stock its home ([building shops](#building-shops-observed-decompile)), on top of the artifacts. That fill and every restock (`FUN_14095b9d0`) clear their containers with
`FUN_14074a5b0`, which spares unique items, so artifacts stay until taken (a server's [unique respawn](../simulation.md#unique-respawn-meitou-only) puts taken ones back); the distribution's clear (`FUN_140749c20`) spares nothing. The trade window lists the first section of every
interior object with an inventory of the trader's home (`FUN_140953850`, `FUN_1409528d0`), unique items included: a shop sells its artifacts. An item's flag is saved as the bool
`unique`, written only when set (`FUN_1407609e0` / `FUN_140761550`).

**Meitou** (`Artifacts`, `PopulationSystem.Artifacts.cs`): the lists are made for a new game and an import (`SaveImport.Filter` writes them into the town states), kept per town,
saved and read back with the keys above, and given out when a town makes its residents, before any home is stocked (the fill spares them; **Verified**, decompile: `FUN_14095b210` unlocks every container it gathers and `FUN_1409565e0` relocks only the filled ones it could use, so an artifact in a Lost Armoury Weapon Cabinet lies unlocked, #758). Engine choices: the candidates are all the town's standing buildings with `interior` parts whose named interior layout (their residents', [layouts](factions-squads-towns.md#town-residents))
places an object, and whose template Meitou housed there ([town residents](factions-squads-towns.md#town-residents)); ties keep the buildings' placement order, the entries' order and the containers' layout order, and the buildings
draw in placement order; an entry of 0 or fewer units is skipped. A building with no interior objects is no candidate, as in the original; what goes to a building in another town's centre zone is placed, but a save made before
that zone is visited writes no file for it, so loses it. Items flagged unique (`ItemInstance.Unique`) stack with ordinary ones of
their kind, as in the original (**Verified**, decompile: the stack test `FUN_14075d510` (Item vfunc 0x2a0) compares the record, maker and
material, and the stack join `FUN_14075e220` moves only units and charges), so a stack keeps its own flag whatever joins it; a shop
fill and `FillHome` keep them, and a building shop takes its containers' items into its stock when it is made and gives its unique items back to them when its squad is
dropped or made afresh; once nobody of its squad is alive the shop closes and its whole stock goes back into the containers, which a save keeps with the building. Not modelled: the shop fill's container choice; after a fill each
stock container holding something is locked (`FUN_1409565e0`: lock byte `+0x20` set when the inventory is not empty, **Observed**, #328). An import gives a placed town the save has no state of a fresh one, so it takes its share (docs/formats/save.md, "Importing a game").
A plain load gives such a town none in the original too (**Verified**, decompile: the
list builder `FUN_1400b90a0` is called only by the new game `FUN_14047c310` and the import `FUN_140378a30`; a load fills the lists from the states,
`FUN_14036fc30`). **Observed** (#1720, a save begun under a mod list with Kenshi Aftermath, which replaced towns, then loaded without it): 104 placed towns,
among them an Ancient Labs, had no state, 98 of them with one of a no longer loaded mod's town in their zone; their labs' safes stayed empty and unlocked;
imported (headless, under that mod list), the save's 105 placements without a state got one, and the lab's Ancient Safe and a Metal Box then held Ancient
Science Books, locked.
Tests: `ArtifactTests`, `TownArtifactTests`.

## Crimes, bounties and prisoners

Ledgers are per wanted faction; crimes pending at deed time and witness booking are distinct.
The per-character crime tick `FUN_1405cbb80` (bounty expiry, skipped while imprisoned; then the pending timer at ledger `+0x90`: at or below 0.0 clears the code and victim, else it is reduced by the tick delta; the setter `FUN_140852c80` raises a timer below 3 to 3, `DAT_14168a254` = 3.0, **Verified**, so a crime set with no witness lapses after 3 s unless a witness refreshes it to 20) is jumped over by the character tick `FUN_1405d00b0` for a dead character (`+0x5bc`): **Verified**. A dead body's bounties never expire and its pending crime stays frozen.
Nothing else clears it on death (decompile: no other writer of Character `+0x148`; the ragdoll path `FUN_1405d0db0` zeroes `+0x58` of
slot 0x68's object `+0x650 + 0x28`, not the ledger), and neither the HUD's `BountyPanel` test nor the status entry checks for death: a corpse
killed mid-crime keeps "Committing Crime!" with its frozen timer. **Verified** in the original 1.0.65 with the kh harness (an unprovoked
attack, KO, Re_Dev Squish to death: "(18)" stayed on the dead character while the game ran; #696).
CONSTANTS categories define theft/assault/murder/looting values. Expiry is0.04 hours/cat and
permanent from10000; capture, claiming, bail and prison sentences use separate paths.
Witness/innocence details remain partly unknown; a killing is no crime (11.6), only relation events.
Slavery/prisoner/animal transactions and loot generation are not equivalent to ordinary shop
trades. Consult [factions](factions-squads-towns.md), [carry-loot](carry-loot.md) and the retained
unknowns before implementing unsupported branches.

### 3. CONSTANTS price block

The loader `FUN_14086b2b0` reads the GLOBAL CONSTANTS record into the block at `142133dd0` (field address =
`142133dd0 + 4 * index`; the same loader as in [character-stats.md](character-stats.md#constants-used-by-this-subsystem)).
The consumer column is where the value is read. **Verified** for each row: the loader's read and a consumer found through the
data cross-references, and the base values from a probe over CONSTANTS; "[Editor]" is the `fcs.def` default.

| Index / address | FCS field | Base | [Editor] | Stored as | Consumer |
| --- | --- | --- | --- | --- | --- |
| 0x37 `142133eac` | `global price mult` | 1.0 | [1.0] | as is | only the seven rows marked "x global" below |
| 0x34 `142133ea0` | `armor price mult` | 0.6 | [1.0] | x global | `ItemValue` (armour with part coverage) |
| 0x38 `142133eb0` | `clothing price mult` | 1.0 | [1.0] | x global | `ItemValue` (armour without part coverage) |
| 0x35 `142133ea4` | `sword price mult` | 0.4 | [1.0] | x global | `ItemValue` (WEAPON) |
| 0x36 `142133ea8` | `trade price mult` | 0.6 | [1.0] | x global | `ItemValue` (plain items that are not `food crop`) |
| 0x28 `142133e70` | `food price mult` | 0.5 | [1.0] | x global | `ItemValue` (plain items with `food crop`) |
| 0x33 `142133e9c` | `robotics price mult` | 1.0 | [1.0] | x global | `ItemValue` (**CROSSBOW** records, see the swap below) |
| 0x32 `142133e98` | `crossbow price mult` | 1.0 | [1.0] | x global | `ItemValue` (**LIMB_REPLACEMENT** records) |
| 0x39 `142133eb4` | `trade profit margins` | 0.3 | [0.5] | as is | `Zones_TownSetup` (market factor spread, section 7) |
| 0x3a `142133eb8` | `loot price mult GEAR` | 0.25 | [0.15] | as is | sell fraction of weapons, armour, blueprints (slot 81) |
| 0x3b `142133ebc` | `loot price mult` | 0.5 | [0.4] | as is | sell fraction of maps, items, limbs (slot 81) |
| 0x3c `142133ec0` | `loot price mult player armour` | 0.25 | [1.0] | as is | sell fraction of armour the player crafted (`Armour::vfunc_81`) |
| 0x3d `142133ec4` | `loot price mult player weapons` | 0.25 | [0.5] | as is | same for weapons (`Weapon::vfunc_81`) |
| 0x3e `142133ec8` | `blueprint price mult` | 1.5 | [1.5] | as is | money of a generated blueprint research ([blueprints](buildings-production.md#blueprints)) |
| 0x3f `142133ecc` | (none: the loader writes the constant 0.3 itself) | 0.3 | n/a | hard-coded | `Armour::vfunc_81` (see section 5) |

### 4.2 ARMOUR and clothing (type 3)

The class and material tables are the same two tables [combat.md](combat.md#armour-and-medical-hit) uses for defence, built by the
constructor `FUN_1408a8f90`; the price uses the **first value column** of each entry (offset +4), combat uses the later
columns. **Verified** (constructor stores and `ItemValue` loads read from the same four hash tables `142134ce0`,
`142134d20` (class, `ArmourClass`) and `142134d60`, `142134da0` (material, `ArmourType`)):

| `class` | name | `classLo` (quality 0) | `classHi` (quality 100) |
| --- | --- | --- | --- |
| 0 | GEAR_CLOTH | 100 | 5000 |
| 1 | LIGHT | 400 | 30000 |
| 2 | MEDIUM | 800 | 35000 |
| 3 | HEAVY | 400 | 40000 |

| `material type` | name | `matLo` | `matHi` |
| --- | --- | --- | --- |
| 0 | CLOTH | 0.2 | 0.8 |
| 1 | LEATHER | 0.5 | 1.0 |
| 2 | CHAIN | 1.0 | 1.5 |
| 3 | METAL_PLATE | 1.5 | 1.5 |

### 5. Runtime unit price: Item virtual slots 81 and 82

Every inventory item class has slot 81 ("value of one unit, with a sell flag") and slot 82 ("value of the whole stack").
RTTI gives the implementations (`rtti.tsv`; the slots 81 and 82 are at `+0x288` and `+0x290` of the vtable); **Verified** by reading each (also the slot 82 `FUN_1407915b0`, which calls slot 81 through `+0x288`). The byte `sell` is **1 when the item is being
sold to a shop** and 0 when it is being bought from one (**Verified** in the trade window `FUN_140715560`: the error
code is `(sell != 0) + 3`, i.e. 3 "You can't afford that." for a purchase and 4 "The shopkeeper can't afford that." for a
sale, and the same flag selects which price is computed).

| Class | Slot 81 (`sell` = 0) | With `sell` = 1 |
| --- | --- | --- |
| `Weapon::vfunc_81` `FUN_1408a52f0` | `trunc( T * stored )` | `trunc( T * stored * f )`, `f` = `loot price mult player weapons` if `Weapon+0x208` is set, else `loot price mult GEAR` |
| `Armour::vfunc_81` `FUN_1408a9c20` | `stored`, then if `Armour+0x1e8` is set `* 0.3` (the hard-coded 0.3 of section 3), then `trunc( T * . )` | the `stored` first gets `loot price mult player armour` if `Armour+0x208` is set, else `loot price mult GEAR`, and then the same 0.3 and `T` steps |
| `BlueprintItem::vfunc_81` `FUN_1402d30f0` | `trunc( T * value )` (`value` = the research `money` stored at `+0x1e8`, [blueprints](buildings-production.md#blueprints)) | `trunc( T * value * loot price mult GEAR )` |
| `MapItem::vfunc_81` `FUN_14075d950` | `trunc( T * value )` (the int at `MapItem+0x1e8`; where it is set was not traced) | `* loot price mult` |
| `MoneyItem::vfunc_81` `FUN_14001352a` (thunk to `FUN_14075f660`) | the record `value`, nothing else | same |
| everything else (`Item`, `InventoryItemBase`, `Gear`, `NestItem`, `ContainerItem`, `SeveredLimbItem`, `RobotLimbItem`) `FUN_1407a8f90` | see below | see below |

### 9.1 SQUAD_TEMPLATE fields (data = **Verified** by probe over 959 templates)

| Field | Meaning | Data |
| --- | --- | --- |
| `is trader` | the squad is a trading squad | needs a vendor list |
| `vendors` | list of VENDOR_LIST (val0 = weight of the list) | |
| `vendors fill total amount` | how many items the vendor holds (default 15 in the editor; 0 or below means 100 in the code) | 0 x279, 15 x397, 10 x14, 100 x19, 20-40 common, 1000 x1 |
| `vendor money` | the building-shop vendor's purse (building fillers only, see 9.2); 0 = derive from the stock | 0 x954, 1000 x4, 250 x1 (the five non-zero templates all come from mods of the probe load order, none from `gamedata.base`) |
| `vendors refresh time` | game hours between stock refreshes (<= 0 means 24000) | 24 x874, 12 x15, 48 x13, 72 x13, 70 x10, 99 x10, some 99999 |
| `buy mult`, `buys stolen`, `buys illegal` | section 6 and 8 | |
| `robotics levels`, `crossbow levels` | average grade g (ArmourRarity 0..5, editor default 1) of stocked limbs / crossbows. Limbs (`FUN_140955370`, **Verified**): weights g 100, g-2 22 (g > 1), g-1 44 (g > 0), g+1 44 (g < 5), g+2 22 (g < 4), an int roll against the running sums; the grade's 5/20/40/60/80/95 (`FUN_140952320`) is the limb's `level` (the factory's grade argument). Crossbows (`FUN_140955210`, **Verified**) likewise with g-2 20, g-1 33, g+1 33, g+2 5, only g when g is 5; a shop crossbow gets no manufacturer (the factory call passes none). The squad's members' rolled crossbows take their grade from the same weights ([characters](../characters.md#crossbows)); Meitou `SquadTemplate.CrossbowGradeWeights` | values not surveyed |
| `special items`, `special map items` | extra guaranteed stock (`read_special_items_n3` `FUN_140958740`) | not decoded |

### 11.1 Ledger

Per-character hash map keyed by faction (`Character+0xf0`). Entry (`FUN_1405e7ee0`): `+8` amount int, `+0xc` crime bitmask
(`1 << code`), `+0x10` claimed byte, `+0x18` double game-hour timestamp of the last raise (**Verified**: crime add, claim marker
`FUN_140854170`, save loader `FUN_140625e60` / writer `FUN_1406262b0` agree). Save keys: [save.md](../formats/save.md).
A bounty whose faction books none (below) is kept under a null key (**Verified**, decompile): `getActualBounty` (`FUN_140854080`) keys every lookup through
`FUN_140852010`, so a lookup by a faction that books none, or with no faction where the local key is null (outside a town, in a town whose faction books none), reads it;
so does the largest bounty (`getTotalBounty` `FUN_140853740`, a max over every entry, read only by the bounty panel's builders). The perceived bounty (`FUN_140853fd0`, with or
without a looker) returns 0 for a null key, and the panel's faction rows (`FUN_1405d2da0`) and the save writer `FUN_1406262b0` skip it. So such a character shows `Bounty:`
with the amount and no faction row, and has the entry until it expires or the game is saved and loaded. Meitou: `BountyLedger.NoFaction` (`BookedFor` reads it,
`CrimeSystem.PerceivedBountyWith` does not), the key rule `CrimeSystem.KeyOf`.

### 11.2 How a bounty is gained

- **Crime**: `FUN_140853ec0(crimeEvent, faction)`: if the crime code is nonzero and has not been processed yet (`+0xa4` flag), and the
  character's **`NPC class`** (`+0x1a0 -> +0xdc`, the same read as the police test, carry-loot.md 4.3) is not 8 (BANDIT),
  5 (DIPLOMAT) or 1 (LAW_ENFORCEMENT), then the crime's amount is **added** to a ledger entry chosen by `FUN_140852010` from the given faction: a caged character's prison
  owner's, else the given faction's **`legal system`** (`+0x38`, the first FACTION `legal system` reference; **Observed**, its only reader `FUN_1407f4f40`
  stores it there; e.g. Bounty Hunters and Medics Guild -> United Cities) when it has one, else the given faction itself when its `+0x40` flag is set (else the null key of
  [11.1](#111-ledger); no faction has booked it). `FUN_140851fb0(faction)` is the same choice without the cage rule ("booking
  faction" below). **Verified** (decompile of `FUN_140853ec0`, `FUN_140852010`, `FUN_140851fb0`, `FUN_140853e20`): every ledger read, claim and erase by a faction goes through the
  same key. Meitou: `CrimeSystem.Book` (`BountyBook.Book`; cage owner while imprisoned, `CrimeFactions.BookingOf`), every rule's lookup through `CrimeSystem.BountyWith` / `PerceivedBountyWith` (the same key), the payments through `BountyLedger.BookedFor`, the release's erase of the releaser's and the jail's entries too (`FUN_1408539f0`).
  The given faction is the **booking police witness's** (or the police in the hit rule of 11.6), not the victim's (**Observed**: both callers pass their own faction); the crime bit is set, the timestamp is reset to now, and the "wanted" UI is refreshed. The very first crime
  code (1, Enslaving) sets the flag but adds nothing (**Observed**; the code returns before the add). The same function also sets the status float `Character+0x1a0 -> +0x110` to 250.0: the **"recently wanted" marker** that makes a bounty
  visible at once (11.8); setting or witnessing a pending crime (`FUN_140852e10`, `FUN_140851f40`) sets it too. Its decrement was not traced.
- **Crime amounts** (`FUN_140851e40`; **Verified**: a switch with no other inputs; names from the game's own name table `FUN_140856530`). The editor's
  `CrimeEnum` (FCS decompile) names the codes differently: 2 `CRIME_LOCKPICKING`, 6 `CRIME_ASSAULT_VIP`, 7 `CRIME_SLAVE_FREEING`, 9 `CRIME_TERRORISM`,
  14 `CRIME_FARM_EATING`; the rest match the game's labels:

| Code | Crime | Amount |
| --- | --- | --- |
| 1 | Enslaving | 100 (but see above: nothing is added) |
| 0xb (11) | Trespassing | 100 |
| 2 | Burglary | 1000 |
| 0xd (13) | Fencing | 1000 |
| 3 | Theft | 2500 |
| 0xc (12) | Escaping Prison | 2500 |
| 0x10 (16) | Uniform Theft | 2500 |
| 4 | Murder | 5000 |
| 7 | "Terrorism" label; editor `CRIME_SLAVE_FREEING` (given for lifting a prisoner out of a cage, [locks](locks.md), and by a slave's owner faction seeing it carried, [carry-loot](carry-loot.md#the-kidnap-victim-flag)) | 5000 |
| 8 | Smuggling | 5000 |
| 9 | Terrorism | 5000 |
| 0xf (15) | Kidnapping | 5000 |
| 6 | Treason | 50000 |
| 5, 10 (Looting), 0xe (14, Crop Theft), others | Assault, Looting, Crop Theft, default | 500 |

- **Crime names are catalogue messages** (**Verified**: the zh_CN `main.po` source references cite the name table, `sensoryData.cpp` 145-177, for each name).
  Each name is a plain `msgid`, so the player's language shows it (zh_CN: Burglary 入室偷窃, Escaping Prison 越狱). **Observed**: `Assault`, `Looting` and `Kidnapping` share their
  `msgid` with the AI task names (zh_CN 攻击, 抢劫中, 绑架中), and the zh_CN catalogue renders `Fencing` as 剑术 (the sword skill; the translator note says "selling stolen goods"), so the
  original shows those as well. Meitou: `CrimeTable.Name` translates at the point a message or the HUD is built;
  the ledger and saves keep the code (the bit mask `crimes<n>`), the world hash never sees the text.

- **Trespassing** (perception `FUN_140859680` -> test `FUN_140852350`, **Verified**, 1.0.68 decompile): an NPC seeing a player character inside a
  building sets a pending Trespassing (code 11) against **its own** faction (victim: itself), cuts in dialogue event 17 and gives its
  faction's memory of the player (`FUN_140673a20` -> `FUN_140673930`: one entry for the whole player faction, a `SubjectiveTags`
  stamped with the time) the long-term tag 1 MY_INTRUDER ([dialogue](dialogue.md#enums), DC 23); no base-game line reads that tag
  (**Verified** by probe). Not tested when the witness regards the target as an enemy (Character `vfunc 125`, in the caller) or as friendly
  (`vfunc 126`), when the target is in a code-0xb place (outdoors), is an animal, or holds a live access pass. The **access pass** (BountyManager
  at Character `+0xf0`: `+0x138` the faction, `+0x140` the expiry; names from KenshiLib, **Observed**) comes from a release only: `Task_ReleasePrisoner`
  `FUN_1403570a0` writes both for every prisoner it lets out, the releaser's faction and now + 1.0 game hour (`giveAccessPass`
  `FUN_140337c20` built into it; the function itself has no caller), and the test (`hasAccessPass`, `FUN_140851ae0`) does not read the faction, so
  for that hour nobody calls the freed prisoner a trespasser or an intruder (the two routines below test it too; **Verified**, decompile). The ledger's savers do not write it; Meitou keeps it over a
  save (`meitou access pass`, engine choice). Meitou `CharacterCold.AccessPassUntil`, `CrimeSystem.Trespasses`. Two cases:
  the **resident** case (the target is in the witness's own home, ownerships `+0x38`): never a target chained to the witness
  (`FUN_14032e1e0`: target `+0x320` "chained mode" and the chain's hand id = the witness's), nor one of the witness's ownership town (`+0x30`;
  none for both counts as the same) of NPC class 1, 2 or 5; else the residents' **"house locked"** flag (the witness's platoon AI `+0xe8`,
  saved as `homelok`, [locks](locks.md#doors)) and the home neither a shop (designation `+0xc4` 1, BD_SHOP) nor public (Building vfunc `0x290`, `public day`), or no home, or the hour
  outside 7..22 (game clock `DAT_1421303d0`+0, the hour int). The **police** case (a police-like witness, someone else's building): the
  building's faction does not regard the target's as an ally and, when it has an owner platoon, that platoon's leader does not regard the
  target as friendly; then the owner platoon's flag set, or the building not public and the target with a slave state. No hour test; a
  locked-up house is trespassed in even when public. The witness function then books it as any crime (amount 100). `FUN_140852240` cuts in
  event 17 and MY_INTRUDER without a crime at any target (not only the player's) standing in the witness's ownership town (status `+0x88`)
  inside its walls (`amInsideTownWalls` not 0), when that town is not public (Town vfunc `0x298` `isPublic`: a Town's `+0x380`, from TOWN
  `is public`, player towns 0; TownBase, Nest and TownNull 1), the target is no slave (state 1), does not look like one (`FUN_1405a6bb0`) and
  is not caged and holds no live access pass. `FUN_1408525c0` cuts in event 9 at a player character standing in the witness's home that is not public, not chained to it,
  not friendly, no animal, in no bed or cage and without a live access pass. Each ends the reaction ([sight](dialogue.md#ambient-conversations)). **Verified** (probe of
  the base data): 36 TOWN records have `is public` false (Black Dog HQ, Cannibal Village, Tengu's Vault, Watchtower, Fort Mirage, ...), 310 true.
  Meitou: `SightCrimes`, `CrimeSystem.Trespasses` (the designation from the building record). What follows is the
  event-17 lines' data (**Verified** by probe: "Intruder!" with DA 6, "Leave my abode" with DA 12 then DA 33/34, "/GUARDS/!" with DA 33).
- **Spawn bounties** (`FUN_14062b210`, **Observed**): every freshly made character, the player's start characters included (gated only on there being no saved state, the gate of the record's `slave`, **Verified**, [simulation](../simulation.md)): Freedom Seekers' Old Soldier (`bounty chance` 100, 20000, The Holy Nation) starts wanted. CHARACTER `bounty chance` vs an inclusive roll 0..100 (`roll < chance`);
  amount `trunc(bounty amount + 0.5*k)`, `k` an integer in `[0, 2*bounty amount fuzz]` (the fuzz only adds), for each
  `bounty factions` entry (else the faction whose string id is the literal `defaultEmpireFactionSID`, looked up by `FUN_1402e7a20`; in gamedata.base that is United Cities, **Verified** by the install's bytes), added without a crime bit (`FUN_140853e20`), under that faction's booking key
  (`FUN_140852010`: its legal system, else itself when it books, else the null key of [11.1](#111-ledger), **Verified**: a mod's faction with neither, such as a
  military faction with `offers bounties` false, gives its listed characters a bounty the panel shows with no faction row, #2754). fcs.def: "Defaults to the
  empire"; 117 base CHARACTER records have a chance, 64 of them no `bounty factions` (**Verified** by probe). An amount of 0 or less is booked too (`FUN_140853e20` adds and stamps the time unconditionally): the entry stays at 0, since the expiry sweep
  `FUN_1405cbb80` and "has a bounty" only consider amounts above 0 (**Verified**, decompile).

### 11.3 Lifetime

`FUN_140851f10`: `0.04 * amount` hours below 10000, else never ("Notorious"). The character tick `FUN_1405cbb80` removes at most
one expired entry per tick and is skipped while `Character+0x2f8 == 2` (imprisoned); each crime resets the timestamp (**Verified**, `FUN_1405cbb80`). Meitou: `BountyBook.Expire`, at most one per tick of its sweep period.

### 11.4 Claiming

Two paths pay the player a captive's bounty (**Observed**). Both read the captive's entry for a booking faction, pay only when it is
nonzero and unclaimed, halve it (truncated) when the captive is **dead** (`+0x5bc`, [carry-loot](carry-loot.md)), add it to the player's
money, mark the entry claimed (it never pays twice) and show "Received c.{1} reward.". Later crimes add to the amount and leave the mark.

- **Caging** (`FUN_140330d50`, called by `Task_PutInSomething` after a successful put-in): the *cage* is the first argument (its
  building function, vtable slot 94 = `Building+0x158`, must be 8 `BF_CAGE`; the editor's `BuildingFunction`), the carrier the second,
  the captive the third. Pays when the carrier is of the player faction, the captive is not, the cage owner's faction is not the
  player's, not `not real` and not BANDIT (`fundamental type` 8, `CharacterTypeEnum`), neither carrier nor captive has the escaped flag
  (status `+0xe8`), and not (cage faction SLAVER 7 or `FarmBuilding::vfunc_15(cage) +0xd8 == 5`, read as a town of type 5 `TOWN_SLAVE_CAMP`: the function walks the
  cage's parent chain to its root, not verified as the town) unless the carrier's status type (`FUN_1405c8aa0`: status `+0`, 1 slave, 2 escaped) is 0.
  The amount is the captive's bounty for the cage owner's faction; plays `Bounty_Fulfilled`. The same put-in also sets the sentence (11.5). The "carrier of the player faction" test reads the carrier's FACTION object (`+0x250`), not whether
  the carrier is player-controlled; every cage put-in by the task also has the captive's squad remember the carrier as captor (`FUN_140673a20(captive, carrier, 5)`) and sends a kind-12 relation event. Meitou: `ArrestSystem.Claim` tests the carrier's faction;
  `TownDutySystem` raises `FactionDeeds.Caged` and calls `Claim` after its cage put-in.
- **Dialogue** `DA_PAY_BOUNTY` (10) (`FUN_140680560` case 10): pays for the body the talking player carries, with the speaker's
  booking faction (tests neither the carried body's player flag nor its escaped flag, **Verified**, 1.0.68 decompile: turning in a wanted
  player character at a bounty desk pays once; lookup is `FUN_140854080`); then the speaker takes the body (tasks 213 `LIFT_PERSON_SNATCHING_ALLOWED`
  and 112 `FIND_CAGE_AND_PUT_IN`, memory flag 5 on both),
  **whether or not a bounty was paid and in any town** (**Verified**, `FUN_140680560` case 10: the tail runs once the carried body resolves; Meitou hands the body over for DA 10 alone too).
  Base data uses it in `EV_PLAYER_TALK_TO_ME` dialogues gated by `DC_CARRYING_BOUNTY_ALIVE` / `_DEAD` (e.g. "shek bounty desk"),
  together with `DA_ARREST_TARGETS_CARRIED_PERSON` (30) and +relations (**Verified** by probe of the merged data). The two effects come in either
  order (shek desk: alive 10, 30, 4; dead 30, 10, 4; **Verified** same probe), so the body is still carried when 10 runs. Meitou: [simulation](../simulation.md#arrest-and-jail).

Besides the save, nothing but these two payments reads the mark: they are the only callers of its test `FUN_140854270` and its setter
`FUN_140854170`. The spotting (`FUN_140856f00`, [11.8](#118-bounty-spotting-and-bounty-hunters)), the Assault booking (`FUN_140334070`) and dialogue
conditions 4 and 5 (`FUN_140676950`) take the plain amount (`FUN_140854080`), so somebody turned in once who gets away is still recognised and
arrested, attacking them is still no crime, and the turn-in line is still offered, without a reward (**Verified**, disassembly). Meitou:
`CrimeSystem.BountyOf`, `CrimeSystem.IsWantedBy`.

### 11.5 Bail and sentence

- **Sentence** (`FUN_140854950`, the only reader of CONSTANTS `prison time` 1.0; reader **Verified**, formula **Observed**): set by
  `Task_PutInSomething` (`PUT_IN_CAGE` 108) only when the captive has a bounty with the cage owner's faction. It stores the start
  (now, double game hours) at ledger `+0x98` and the length at ledger `+0xa0` (float): `trunc(bounty * 0.02 * prison time)` hours,
  999999 above 25000, 16 when the bounty lookup returns 0. Saved as character keys `sentence` (start, truncated int) and `psts` (length,
  float) by `FUN_1406262b0` / `FUN_140625e60`. Its one caller is the cage mode (0x6b) of `FUN_140358670`, so every carry-a-body-into-a-cage flow uses the constant (**Verified**; Meitou: arrest, bounty hunters and the town goals' cage act-out `TownDutySystem` pass `prison time`; a slave's own entry and the delivery handover are not that task). The squad factory's spawn-time caging (`FUN_140583a10` calling `FUN_140330600` / `FUN_14032e2f0` directly) never reaches `FUN_140854950` (it is the only function that does, **Verified** by a search of the whole decompile), but it writes the length itself: 9999999.0 to Character `+0x190` for every `prisoners` member it cages (the ledger is Character `+0xf0`, so `+0x188` / `+0x190` are the start and length above; the start is not written). A spawned prisoner's sentence is thus never served and shows FOREVER (**Verified**); it is no kidnap victim, so getting out is Escaping Prison. Meitou `PopulationSystem.SpawnSentence`.
- **Kept out of the cage** (**Verified** by decompile: none of these writes ledger `+0x98` / `+0xa0`): getting in by oneself (Task_UseCage 107,
  `FUN_140358040`, which calls the hold setter `FUN_140330600` directly), getting out (`FUN_1403554b0`), the hold clear (`FUN_140330600` with 0)
  and the release (`FUN_1403570a0`), nor a put-in of a captive without a bounty there. So a sentence's deadline keeps running while its
  prisoner is out, and walking from one cage into another neither restarts nor clears it; only a put-in with a bounty writes a new one.
  Meitou: `FixtureRegistry.GetIn` (the player's Get in, a slave's own entry) sets no sentence, and no hold clear touches it.
- **Served** when `start + length <= now` (`FUN_1405c9f00`, also false for a character with a nonzero status type, e.g. a slave);
  nothing counts down. Meitou should treat it as served. The status panel (`FUN_1405d2da0`) shows "Imprisoned, sentence time remaining: ceil(length - elapsed) hrs",
  "FOREVER" for a length >= 2000, else "Waiting to be released" (**Observed**). Bounty expiry is paused meanwhile (11.3).
- **Release** (`Task_ReleasePrisoner` 110, `FUN_1403570a0`; **Observed**): the jailer goal is AI_TASK "police free prisoners" (enum 211,
  only in AI_PACKAGE "addon- law enforcement"; the "- no freeing prisoners" variant lacks it; **Verified** by probe). Its finder
  `FUN_1408cf3c0` picks an occupied `BF_CAGE` whose occupant is not down, served and not an enemy of the jailer (**Verified**: vfunc `0x3e8` = `isEnemy`, `FUN_14079c950`, called with the occupant and 1; Meitou `WardenGoals.Served` asks the jailer's `CharacterFacts.RegardsEnemy` and frees no enemy prisoner; `FUN_14079c950` has no exemption for a caged target, and its leave-alone test `FUN_1408569a0` needs a faction that is not hostile, so a prisoner of a faction the jail's is hostile to is not released while that lasts, its sentence served, **Verified** by decompile; **Observed** on #1064's save: a Tech Hunter in a Shek cage, the Shek at -71 towards the Tech Hunters after NPC fights, [relation events](factions-squads-towns.md)), among the buildings of the jailer's own town (status `+0x88`) and faction in the 3 x 3 zone cells round the jailer (`FUN_1409fc450`, `FUN_1409fb880`, **Verified**; the faction argument is the jailer's AI object's vfunc 8, read as its faction, **Observed**), the first in list order that no squad mate already frees (`FUN_1402690e0`, **Verified**): no radius, no nearest-jailer choice. For every releaser the
  cage is unlocked and status `+0xea = 1`; then, if the releaser's faction has `+0x40`, the prisoner's entries for the releaser's booking faction and for the
  jail's booking faction are **erased** (`FUN_1408539f0`), the releaser says `EV_PRISONER_FREE_TO_GO`; if the releaser is a player
  (non-`+0x40` player faction), the prisoner says `EV_UNLOCK_MY_CAGE_OR_SHACKLES`. In those two cases the prisoner gets 133
  `GET_OUT_OF_CAGE_LEGIT` (queue cleared; **Verified**, disassembly of the call), which finds the hold cleared by the release that follows and does nothing ([locks](locks.md#cages-and-beds); so the release writes
  no escaped flag, **Verified**). Meitou `LockSystem.FreeBy` does the mark and both events for the Set Free walk and the goal-211 rounds alike (the mark is set for every prisoner, a kidnapped one included, **Verified** `FUN_1403570a0`: byte `+0xea` set with no test; the status update clears it outside towns). Always: the restraint is freed; "{1} has been released from prison." for a player-faction prisoner of status type 0 (not a slave, `FUN_1405c8aa0`; **Verified**). Only this task posts it: bail, trade, recruiting and liberators do not (Meitou `FixtureRegistry.Release` with `jailer`).
  The prisoner's squad drops its TEMP_ENEMY tags on everyone (`FUN_140671e70`), the releaser's squad every short-term tag on the prisoner
  (`FUN_1406787d0`), and the prisoner gets an access pass of one game hour, so a jail
  whose residents have locked up does not charge it with Trespassing on its way out ([11.2](#112-how-a-bounty-is-gained)) (**Verified**, `FUN_1403570a0`).
  Meitou **Release outside locked jails** (`FixJailExit`, on by default): on release by the jail's booking faction or bail,
  a non-slave player character steps outside the first door of an NPC jail if the residents consider it locked or all doors block paths.
  The ordinary cage exit applies if the door has no geometry or no landing is found. Locks and access rules are unchanged.
- **Caged by oneself** (**Verified**, `FUN_140358040`, `FUN_1408cf3c0`, `FUN_140854d10`): a wanted character that gets into a cage itself has no
  sentence, so it counts as served and the jailer lets it out, erasing its bounty; the crime it did is still pending until its timer runs out, and
  a witness that sees it before then has it arrested again (#4206).
- **Bail** (dialogue action 43 `CHOOSE_PRISONER_BAIL` opens `CharacterTrading_PrisonerBailout` `FUN_1406ab890`, "Pay Bounty", **Observed**): the list
  is the living occupants of `BF_CAGE` furniture in the speaker's home town's buildings that are player-faction, or not hostile to
  the speaker under further tests (`FUN_1405995d0`, `FUN_140599590`, `FUN_14059a920 < 36`; Meitou `ArrestSystem.BailOffers` matches the cage building's town site, no radius: Rebirth's police station is ~1300 from the town centre, #1966). Price `2 * bounty` with a zero faction,
  which through the cage rule of 11.2 is the jail's booking faction; at least 2000 when the prisoner is not of the player's faction.
  **Observed** (`FUN_1406ab890`, 1.0.68 decompile, confirm caption at `1416ffcd8`): the [character trading window](ui-screens.md#6-inventory-trade-dialogue-build)
  has a "Pay" button. Each portrait row has the two [slave buying](#12-slaves-prisoners-animals) stat panels with Faction above Strength.
  The handler appends the lines five times. Meitou shows each once.
  Paying (`FUN_1406ae170`) leaves the cage locked (unlike the buy it writes no cage lock, and neither 133's leave `FUN_1403554b0` nor the hold clear `FUN_140330600` touches one; **Verified** by decompile), erases the jail's entry (`FUN_1408539f0(ledger, 0)`), sets `+0xea = 1` (freed: [perception](perception.md#sense-tags-who-is-an-enemy), Meitou `Freed`), splits it from a squad of more than one into a new squad of the old one's template, a player's character too (`FUN_1405ce4e0`, as the buy in [12](#12-slaves-prisoners-animals); **Verified**), the prisoner says
  `EV_BOUGHT_ME_FROM_SLAVERY` (event 51, `FUN_140684990` with the payer, the conversation's player character, as target; **Verified**), its worn locked shackles are unlocked, still worn (`FUN_1405c8a10`, lock byte `+0x20` = 0, as the buy; **Verified**), and it gets 133 `GET_OUT_OF_CAGE_LEGIT` (**Verified**, `FUN_1405d20d0(prisoner, 0, 0x85, 0)` unconditionally; one whose event call returned 0, who could not speak, first gets 128 `RETREAT_HOMETOWN`);
  its squad's memory also takes the payer as FREED_ME (long tag 3, `FUN_140673930`; **Verified**), for every freed prisoner whose character resolved. Meitou: `ArrestSystem.Bail`
  writes both. Both gives clear the order queue first (**Verified** by disassembly: `FUN_1405d20d0` with its clear argument 1), so 133 replaces 128; the bail does not
  clear the hold, and 133's leave takes the prisoner out at its exit spot, an escape only for a `not real` or bandit cage owner ([locks](locks.md#cages-and-beds)). Meitou
  gives 133 (`Locks.FreedPrisoner`, its act-out `FixtureRegistry.GetOutLegit`) before event 51, as Meitou's events need a speaker out of its cage; so 128, which 133
  wipes unrun, is not given (**engine order**). Three base dialogues carry DA 43 (**Verified** by probe of the base data): "police chief bounty"
  (`1826-gamedata.base`, United Cities police chief, reply "I'm here to bail out a friend."), "Shek law bounty" (`59330-Dialogue.mod`, Shek bounty desk,
  reply "I'm here to bail out a friend.") and "Inquisitor heretic bounty" (`49639-Dialogue.mod`, Holy Nation Inquisitor, NPC line).
- **Escape**: leaving by 207/256 gives a pending Escaping Prison (0xc) and the escaped flag; being lifted out gives the flag only (the crime call is refused while still held, [locks](locks.md#cages-and-beds)) ([locks](locks.md#cages-and-beds));
  a pending crime becomes a bounty only when a booking witness sees it (11.2). Spotting the flag: 11.8.
- `FUN_140851d10` (a lerp of 350/600 and 450/80-based values by a health fraction) is a different, undecoded function.

### 11.6 Booking factions and police hits (**Observed**)

- **Faction `+0x40`** (FACTION loader `FUN_1407fe270`): `fundamental type` 1 (LAW_ENFORCEMENT), else `offers bounties`. Base data:
  Police, Mercenary Police, United Cities, The Holy Nation, Shek Kingdom, Republic of Tertius (**Verified** by `CrimeInstallTests`).
  The loader also stores `fundamental type` at `+0x34` and `not real` at `+0x1d0` (the setter's "lawless" tests). The setter `FUN_140852c80` also refuses a culprit that is law enforcement, in state `+0x2f8` 2, or whose faction is the victim's, and one whose apparent faction (`FUN_140852c20`: the disguise faction while its level is above 0.6 and the recently-wanted marker is zero, else the slave owner for status type 1, else its own) is the victim's unless its slave state is nonzero (**Verified**; Meitou keeps only the own-faction test, the disguise term is **not modelled**).
- **Hitting the police** (`FUN_140665fa0`, **Verified**): a landed blow between a police-like and a non-police character gives the non-police one, the player's or an NPC, a
  pending Assault (timer 30) against the police faction through the wrapper `FUN_140852e10` (which refuses a culprit that is down, vfunc `0x30`, or an animal, vfunc `0x248`), booked with it
  at once, whichever struck. The outcome runs before the blow's damage, so a culprit the blow knocks out is still charged. A slave is no exception (**Verified**, `FUN_140852c80`: its apparent faction is
  its owner's only in slave state 1, and a nonzero slave state passes that test), so a guard's landed blow on an escaping slave books Assault (500) with the guard's faction. A bolt hit never comes here: the bolt
  hit `FUN_140439c90` does not call this outcome (its only caller is the melee take-hit `FUN_1404394f0`), the crime setter, its wrapper
  `FUN_140852e10` or the booking directly (**Verified**, 1.0.68 disassembly, direct calls only). The crimes its callees can reach are on the
  wound routes it shares with melee (the carry route's code 10; the lost-limb dialogue events 70 and 71 of `FUN_14064edc0`, whose lines' effects
  can call the setter), so a guard's stray bolt does not make the one it hits a culprit.
- **Turret fire** (**Observed**, 1.0.68 decompile): no crime. `Task_UseTurret`'s slots (Shoot At 235's start `FUN_1403474f0`, its end `FUN_140347800`),
  the turret controller (`FUN_140437f40`, `FUN_140434d20`, the shot `FUN_14043a730`) and the bolt hit call neither the attack order `FUN_140334070`
  nor any caller of the setter; the victim's faction only takes the blow's relation loss. Meitou fix (Fixes page `Turret fire is a crime`, on by
  default; `CombatSystem.TurretAssault`): a player gunner's harpoon that hits its intended victim books the attack order's Assault, with its gates.
- **Attack order** (`FUN_140334070`): a pending Assault against the victim's faction unless the victim has a bounty with the attacker's
  faction, its status flag `+0x114` is set, it is a BANDIT, it has a pending crime, or the victim is fighting (`Character::isInCombatMode` `FUN_140436610(victim, 1)`: CombatClass +0x130), tested in that order (**Verified**); the attacker's own +0x114 is then set (before the setter, whether or not it accepts). No faction-hostility test. **`+0x114` ("ordered")** lifecycle: set by the ordered attack task starts, by this booking, and for every member of the active squad by each update of the war assault packages (`FUN_14028a4e0`, the update of `Package_WarAssault`, signal 20, which the cannibal kind's update `FUN_14028fdf0`, signal 32, calls first; Meitou `AiSystem.StepWar` sets `CharacterCold.Ordered` on the package cadence and clears it on the squad's members at the first step after the package stops running, the engine's stand-in for the task-end clear below); cleared when the character's task target is cleared (`FUN_1405c91c0`, at task end); read only here, on the victim (`FUN_140795b30` and `FUN_1404ffad0` read a platoon object's own `+0x114`). The caller is the attack task's start with its flag set, which only row 61 Attack Unprovoked has (and the +0x114 mark is then also set unconditionally, `FUN_14033c1e0`; [fight task](combat.md)). Meitou: `CrimeSystem.Assault` (run only for `AttackOrder.Unprovoked`) and `CharacterCold.Ordered` (set by the booking, cleared in `CombatSystem.EndFight` as the stand-in for the task end; the task-start setter is not modelled); a hostile victim faction is skipped as well (engine choice).
- **Murder**: no caller of the setter `FUN_140852c80` (26 callers, plus the 7 of its wrapper `FUN_140852e10`) passes code 4, and no
  variable-code caller can yield 4 (task finders pass 2/7, 3/10; dialogue DA 49 passes 0 to clear). A killing therefore sets **no
  crime**: its consequences are the relation events of [factions 3.5](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile)
  (kinds 5, 3 and 4) and an Assault pending from the attack order. Code 4 only names a ledger bit (**Observed**).
- **Assault to code 9** (**Verified**, `FUN_140852c80` and the disassembly of `FUN_140796240`): the setter turns a code 5 into 9 (the second Terrorism, 5000) when its victim
  resolves to a character with diplomatic status in its own biomes (`isDiplomaticStatus(victim, 1)`: NPC class 5 Diplomat standing in a BIOME_GROUP of its faction's `biomes`,
  [perception](perception.md#sense-tags-who-is-an-enemy)); the code 9 is set even over another pending crime, which holds off a plain Assault. Meitou `CrimeSystem.SetPending` (`DiplomatVictim`). Its witnesses say event 41,
  the generic assault line, with no tests of their own ([dialogue](dialogue.md#firing-an-event), **Verified** by the witness switch's jump table).
- **Witness timing** (`FUN_1408580d0`, the perception's per-sensed-character update, **Verified**): the sense pass calls it for an entry seen or
  heard at that pass (`FUN_1408593d0`, its two flag arguments), and the forced sense `FUN_140858f40` calls it as seen when the looker has no entry yet; the witness function `FUN_140854d10` runs when either flag is set, or while the character has a pending crime whose timer
  (`+0x180`) is above 5; every run that reacts sets that timer back to 20 (`FUN_140851f40`), so a watched crime stays fresh, except while the culprit is down: the refresh tests vfunc `0x30` first and then sets neither the timer nor the recently-wanted marker (250), so a knocked-out culprit's crime runs out in its witnesses' sight (**Verified**, decompile; Meitou `CrimeSystem.Witnesses`). The witness function returns at once when the seen character or the witness is imprisoned (`+0x2f8 == 2`, **Verified**, decompile), or the witness is in slave state 1 or 2 (both `FUN_1405c8aa0` calls take the witness, **Verified** by disassembly; a culprit in slave state 1 is not skipped), so a caged culprit's timer runs out and its status line gives way to the bounty. A witness
  that regards the culprit as friendly and sees it wrong the witness's own faction costs the culprit's faction 20 relation each time
  ([factions 3.5](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile)). A reacting witness that is the crime's
  victim (for a trespass, the witness itself) takes the culprit as its threat (`Character::attackTarget`), which its whole squad then takes
  for an enemy ([squad memory](dialogue.md#squad-memory)); being pushed from inside the victim's sense pass, the culprit is on the threats list its chooser reads
  ([Self preservation](ai-tasks.md#combat-goals)); its own chooser answers it (Meitou `CrimeSystem.AttackTarget` with `AggroSystem.Witness`, no attack order;
  a forced sense making a new entry reacts at once, `CrimeSystem.Sensed`).
  Burglary / lockpicking (`FUN_140854d10` case 2, **Verified**): a witness that regards the culprit as friendly returns at once; a player-faction witness that cares about the victim tags a Bandit or lawless culprit TEMP_ENEMY; for a culprit with a nonzero slave state, a witness of the player faction or an `anti slavery` faction (faction `+8`) returns without reacting; for a culprit in slave state 1 whose slave owner (`+0xe0`) is unset or an ally of the witness's faction (`FUN_1406b2630`), the witness cuts in event 36 (`EV_ESCAPED_SLAVE`) while the culprit is up, sets slave state 2 (`FUN_1405a4940`) and returns without refreshing or booking Burglary (Meitou `CrimeSystem.Reacts` / `SlaveBurglary`).
  Player-faction witnesses (`FUN_140854d10`, **Verified**): no player exclusion exists in the witness function. Before the per-crime switch, a player-faction witness that does not regard a standing culprit (`getProneState() < 3`) as friendly pushes a culprit committing any pending crime against the player's own faction onto its threats list (`SensoryData::notifyCriminalThreat`, `FUN_1405e4590`; Meitou `CrimeSystem.CriminalThreat`, with no Passive check). Enslaving (case 1) requires a player or `anti slavery` witness that cares about the victim; Slave freeing (case 7) is ignored by player and `anti slavery` witnesses; Trespassing (case 11) skips witnesses that regard the culprit as friendly; Uniform Theft (case 16) requires a witness that cares about the victim and does not regard the culprit as friendly. Crop Theft (case 14, `0xe`, **Verified**): requires a witness that cares about the victim and does not regard the culprit as friendly; tags the culprit TEMP_ENEMY for any witness; for a player-faction witness, returns early while Passive (`CharStats::passiveCombatMode`, skipping the allied-farm threat push and common tail) and otherwise calls `notifyCriminalThreat`; continues to the common tail (CRIMINAL tag, timer refresh, event 57) only while the culprit is running `Task_EatingCrops` (231). Player witnesses take no relation drop in the betrayal branch (`PlayerFactionRelations::affectRelations` slot 4 is empty).
- `FUN_140673a20` in the trespass path is the squad-memory tag MY_INTRUDER, not a witness function (factions 3.5).

### Town alarms

**Observed** (decompile; `Task_InvestigateAlarms` names KenshiLib 1ce4a16; literals **Verified**).
- **Raising** (`FUN_1409335e0(town, code, position, culprit, faction, raiser)`): nothing for code 0. Called only by DA 33 CRIME_ALARM (the
  target's pending crime code and victim faction, at the target) and a failed kidnap ([carry-loot](carry-loot.md#kidnapping): code 15, the
  victim's faction, at the kidnapper). The town is the one the speaker (for a kidnap the victim) stands in, a player's outpost too, not its
  squad's home town: its status town `+0x88` (**Observed**, 1.0.68 decompile: DA 33 in `Dialogue::_doActions` `FUN_140680560` reads the
  speaker's, after a `FactionRelations::isEnemy` test of the speaker's faction against the town's that raises nothing between enemies; the
  kidnap arrival `FUN_14034ffa0` reads the victim's, with no faction test; Meitou `CrimeSystem.StandingTown`,
  [carry-loot](carry-loot.md#the-status-town)). The first argument is that town's alarm manager (`Town +0x348`); a nest has none
  (`TownBase::getAlarmMgr` `FUN_140951170` returns null), so nothing is raised in a nest. The town keeps its alarms per code; one of the same code and faction is moved (position, building,
  floor), else a new one is made; only the new one sets `+0x24` = 8.0 (the merge path leaves it alone), a life in game seconds that the town update counts down (`FUN_14092bfe0`, `Town::periodicUpdate` dt), the alarm being
  deleted below 0 whether answered or not (**Verified**). So an alarm dies 8 game s after it was created, however often it is raised again; the next raise then makes a new one. "Alarm raised" when the culprit is the player's, at most every 30 s (Meitou: per human faction, so one clan's alarm does not hold back another's), queued with system message 9, which closes every inventory window (`FUN_1406e5740`, **Verified**: the literal 9 in the same 30 s branch, KenshiLib 1ce4a16 `SYS_CLOSE_ALL_INVENTORIES`; [closing a trade](#trading-range)).
- **Investigators**: goals 209 INVESTIGATE_ALARMS and 210 (the task's flag: only alarms of its own faction), Urgent, weight 0.1, 0-24 h, in 51
  packages of the merged load order (town and gate guards, police, shops, residents, throne rooms; **Verified** by probe). Row 209: effect
  !130 ALARMS_IN_THE_VICINITY, needs 86 atATown. Finder `FUN_14092a810(town, 0, 375, me, faction or 0)`: the nearest alarm of the
  town the investigator stands in (not its squad's town; **Observed**, as above) within 375 (**Verified**: the reach is halved to 187.5 when the alarm's location handle `+0x48` is not type 0xb, i.e. it was raised in a building, whatever the crime code, which the finder never reads; the location is the culprit's own `vfunc 0x1d8`, set on create and overwritten on merge with the floor `+0x60`); halved again when that building resolves, has no open door (`FUN_1405499a0`) and the investigator is not at the same location (otherwise skipped); skipped across floors (alarm floor differs and the building byte `+0xc2` is set, or more than one floor apart). An alarm raised in a building whose every entrance is closed (`FUN_1405499a0` false: doors present and none open or passable) is skipped for an investigator in the same building and halves the reach a second time otherwise (`FUN_14092a810`:52-62, **Verified**; Meitou `CrimeSystem.AlarmFor`, `FixtureRegistry.HasOpenDoor`).
- **Update** (`FUN_140354260`): no town or no alarm ends the task. Within 100 of it: faces it and counts down (15 s at the start, 10
  after any walk); at 0 the alarm is deleted and the task ends (the only remover found). Farther: runs (mode 2) to 30 short of it on its
  own side, the count set to 10, and every sensed character (neutral or enemy, not down: `SenseItr(6, 8)`) with a pending crime whose
  victim faction is an ally of the investigator's (`FactionRelations::isAlly`: same, or 50+) is tagged TEMP ENEMY and taken as a threat
  (`Character::attackTarget`). **Verified** (decompile; `FUN_140354260`): the whole sense list is walked with no early exit and no can-attack test (the goal system decides who is offered the task), on every update while it walks; each qualifying entry is tagged and added to the threats list (Meitou `CrimeSystem.LookForSuspects`: all of them, the sight scan standing in for the sense list; the investigator's chooser then fights through 32 or an attack-on-sight goal, [squad memory](dialogue.md#squad-memory)).

Meitou (`CrimeSystem.TownAlarm` / `AlarmFor` / `Investigate`, `AiBehaviour.Investigate`): as above (reach by `TownAlarm.Place`, the culprit's `SightMap.LocationOf`, on top of a building too, and the more-than-one-floor skip by `Floor`); alarms are not saved; the `+0xc2` floor skip
is not modelled; a sleeper's alarm danger and an investigator read the alarms of the town they stand in (`AiSystem.AlarmOf`; the original's
`AI::scoreGetOutOfBed` `FUN_1405a0b50` and `Task_InvestigateAlarms` `FUN_140354260` both read the character's status town, **Observed**, 1.0.68
decompile); "sensed" is the witnesses' sight test.

### 11.7 Arrest

Arrests are started by **dialogue**, not by a crime test in code (**Verified** by probe of the merged data; enum numbers from the FCS
decompile's `DialogActionEnum` / `DialogConditionEnum` / `EventTriggerEnum`, compare-by 0 `==`, 1 `<`, 2 `>`).

- **Triggers**: law dialogue packages ("police", "Npc MILITARY Law 3", "... Holy Nation Law 3", "Npc TOUGH Vigilante Law 3", gate and city
  guards) answer events 8 `THIEF_CAUGHT_STEALING_FROM_ME`, 41 `WITNESS_GENERIC_ASSAULT`, 43 `WITNESS_THIEF_OR_LOCKPICK`, 44 `BOUNTY_SPOTTED`,
  45 `ESCAPED_PRISONER_SPOTTED`, 40 `ESCAPED_EX_SLAVE_SPOTTED`, 15 `I_DEFEATED_SQUAD` ("Law enforcement defeats squad (arrest them)",
  gated by `DC_CARRYING_BOUNTY_ALIVE` false, and by the speaker being in a non-player town (31) and its squad's leader (19), a target squad not
  only animals (38), chance permanent and temporary 50, **Verified** by `meitou-tools record` / `probe talk` on record 13613-Escapes.mod; fired by the melee
  striker that downs a squad's last standing member,
  [squad defeat](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile)) and 1 `PLAYER_TALK_TO_ME` with lines carrying `DA_ARREST_TARGET` (29). Bounty dialogues
  branch on `DC_BOUNTY_AMOUNT_ACTUAL`: "Small bounty" (0 < b < 1050) offers a fine; refusing or lacking money runs `DA_ARREST_TARGET`;
  "small fry" (1050 < b < 25000) and "super high" (> 25000) arrest at once. "Surrender" exists only as these dialogue choices; there is no
  surrender state.
- **How the fine is reached** (**Verified** by probe of the base load order, 2026-10-21): "Small bounty" is an event-44 monologue (bubbles)
  for a *leader* (`DC_IS_LEADER` on the speaker); its "I knew it, you're a convict!" line runs `DA_TALK_TO_LEADER` (2: the speaker squad's
  leader, here itself, gets task 102 and walks up to fire event 1, `FUN_140680560` case 2, **Observed**) and sets `interrupt` "Bounty
  extortion pay", so that talk opens the fine window. No law package answers event 1 with bounty lines. The other event-44 law roots
  ("police bounty spotted" b > 500 within talking range, "small fry", "super high", Shek "Shek law spots bounty") say a bubble whose lines
  run DA 29 (police add DA 33); event 45 roots ("police escaping prisoner", "Law enforcement spots prisoner escaping") likewise.
- **Fine** (DIALOGUE "Bounty extortion pay", `Npc MILITARY Law 3`; **Verified** by probe of the base load order): one line per bracket,
  `250 < b < 351` -> 400, then +100 per 100 up to `950 < b < 1051` -> 1100; the 300 line (`0 < b < 251`) tests the *speaker's* bounty
  (`who` 0, a data slip: it never shows for a guard without a bounty). Paying needs `DC_PLAYERMONEY > fine` (strict) and runs
  `DA_TAKE_MONEY` (8, the fine) + `DA_CLEAR_BOUNTY` (49); the 1100 line also runs `DA_PAY_BOUNTY` (10). 49 erases two entries, the speaker's booking faction's and the target's town's (or jailer's) ([dialogue](dialogue.md#effects));
  As built: [simulation](../simulation.md#arrest-and-jail).
- **`DA_ARREST_TARGET`** (`FUN_140680560` case 0x1d, **Verified**, the calls' flags by disassembly): when the speaker's ownership town (`Character+0x658 -> +0x30`) is set
  and equals the speaker's status `+0x88` by pointer (**Verified**: `+0x88` is the character's current town, `vfunc 0x78` = `FUN_1405c89b0`, written as "the town the status stands in"; "he is standing in his own town", no distance; event 45 in `FUN_140859680` makes the same compare, plus further tests not modelled), and the target is not an animal (slot `0x248` is `asAnimal`): the speaker gets orders 240 `LIFT_PERSON_SNATCHING_ALLOWED_IN_TOWN_ONLY` (clearing its queue)
  ("Capture Target", needs `isTargetDown`) and 112 `FIND_CAGE_AND_PUT_IN` (queued behind) on the target, and the target's squad marks the speaker
  (flag 5). Otherwise the speaker's squad marks the target (flag 4) and the speaker attacks it (task 4 `MELEE_ATTACK`). Either way the
  guard fights until the target is down, then carries it. `DA_ARREST_TARGETS_CARRIED_PERSON` (30, case 0x1e) gives the speaker orders 213 `LIFT_PERSON_SNATCHING_ALLOWED` (clearing its queue) and then 112 on the body
  the target carries, the body first split into a squad of its own (`FUN_1405ce4e0`), but only when the speaker's ownership town is set and equals the town it stands in (cases 0x1d and 0x1e share the test; **Verified**), else nothing happens;
  `DA_ENSLAVE_TARGETS_CARRIED_PERSON` (40, case 0x28) takes the same tail with no town test (**Verified**). **Observed** (Kenshi harness, 1.0.65, Sho-Battai's Slaver Boss): a player character carrying an awake chained slave of the Slave Traders' own faction, lifted out of the shop's cage, was offered "A new slave? Give you 400 'cats for 'im." (DC 46 passes, the body is not the boss's enemy) and Deal paid 400; the carrier is a criminal all the while ([witness arm](carry-loot.md#the-kidnap-victim-flag): code 7, timer 20, the slavers' guards beat it down). The tail (also DA 10's) unlinks no carry: the target holds the body until the speaker's 213 snatches it (**Verified**, decompile). Meitou: the town test is `ArrestSystem.InOwnTown`. `DA_ASSIGN_BOUNTY` (32) adds its value as a bounty with the speaker's booking
  faction, or books the pending crime when the value is 0.
- **Arrest goal** (AI_TASK "Arrest bounties", enum 204 `HUNT_BOUNTIES`, in "addon- law enforcement" and the "Gate guard ... -arrests"
  packages; **Verified** by probe): desire 1 when the cage finder finds a free cage, else 0 (AI slot 33 `FUN_140598a90`); target finder
  `FUN_14099bfc0`: the first sensed character (mask 0x400e/0x221) not carried, not of a `not real` faction, not an animal (slot `0x248`), not
  imprisoned, that has a perceived bounty with the guard (`FUN_140853fd0`: the entry for the guard's booking faction, visible while
  `+0x110 > 0`, or when the target is down and an enemy), or that the guard's squad marks with flag 7, or regards as an enemy. Both enemy tests
  are the guard's vfunc `0x3e8` (`isEnemy`, `FUN_14079c950`) with 1, squad memory first ([combat](combat.md#enemy-test), **Verified**, decompile of both), so a
  body the guard's squad tagged TEMP_ENEMY (DA 29's fight outside his town) is taken whatever the faction relation. Its effect
  129 leads the planner to 203 Arresting (list B: target down, unarmed, carried) and then the cage goals. 203's desire (AI slot 32
  `FUN_140598a40`) is 0 when the status town is unset and the ownership town is set, else 1; the fights' are 4's (AI slot 53, [combat](combat.md))
  and 262's (slot 54 `FUN_140598260`: 0 unless ranged mode is on, an arm works, not crippled and a crossbow sits at back or hip; 0.1 while meleed;
  0 at a caged target or without bolts; else 1, 0.5 while the squad is not intact), 181's 1 and 68's the lift desire (**Verified**, the registration's
  stubs). 203 does not act, so the plan is over after each of the fight, the strip and the lift, and the chooser plans afresh; once the target is
  carried 129 holds. Meitou (`ArrestGoals`, [arrest and jail](../simulation.md#arrest-and-jail)): the finder takes the nearest such character the guard
  sees (the witnesses' sight test: the ray where it applies, and for a sneaker a full spot meter), standing for the sense list; flag 7 is the squad's
  short-term memory tag 7 (`MemoryTag.Criminal`, `FUN_140678960`); the mask's slave bit (0x20, slave state 1) leaves slaves out. A guard whose left
  arm cannot carry gets no lift (68 needs state 80, [ai-tasks](ai-tasks.md) "Arrest chain").
- **Caging** (goals 112 / 281 "Find and put in cage", subtask 108 `PUT_IN_CAGE`): desire `FUN_1405a1140` (0 unless carrying;
  0.1 / 0.5 / 1.4 / 2.0 by status, death and bounty tests in `FUN_1405a0f10`); cage finder `FUN_1408d0770(ai, wantFree 1, function 8)`
  over the candidates `FUN_1408cbea0` gathers (interiors included): the town in the character's status (`+0x88`), else its faction's nearest town (`FUN_140927f10`, nest markers left out) when within squared `DAT_14172dd88` = 1.5625e7, the top-level buildings within that town's radius x `DAT_1416b1640` = 1.1 of its position (`FUN_140a00690`, each passing `canIUseThisBuilding` with no character and no parent, so the `isPublic` branch does not fire on the host house: only own faction, occupied town, squad's home town or ally passes, before `FUN_1408d0770` unpacks `interior` `+0x1f0`; only complete ones), plus those of the home building's town when it differs; with no town at all every zone is searched, i.e. every building (**Verified**): usable (`FUN_140621230`, `Ownerships::canIUseThisBuilding`, full rule in [locks](locks.md#beds); **Verified** by decompile), not reserved, free; weight
  `clamp(1 - d^2 / 4608^2, 1e-5, 1)`, x100 if the cage is of the carrier's faction (any other must be usable or is skipped), x100 if in the
  carrier's home (the squad's Ownerships home), x1e-5 for a law-enforcement carrier when the cage stands inside a building that is not public (`isPublic`); the **highest** weight wins (**Verified**, `FUN_1408d0770`). A cage of another faction that passes the usable test thus weighs a hundredth of the carrier's own, so a town's guards fill their faction's cages first and a slave shop's, which are its residents' ([building owner](factions-squads-towns.md#town-residents)), only after. **Observed** (Kenshi harness, Sho-Battai, the Slave Shop not United Cities'): of two rebel squads spawned within 300 of the Slave Shop and downed by the town, five rebels ended in cages of the Police Station Tower, about 1100 away, and none in the shop's; a gate guard was seen carrying one beside the shop (#1026).
  Meitou: `FixtureRegistry.FindCage` with `CanUseGathered` (the host house test of `FUN_140a00690` plus `CanUse` on the cage itself, #1923: roaming Manhunters in Sho-Battai skip the neutral United Cities Police Station and use the allied Slave Traders' Slave Shop; all callers: arrests, bounty cagings, kidnapping, town duty; a player character's automatic pick skips `CanUseGathered`, as it is the AI's Ownerships test: engine reading) and, for guard arrests, kidnapping and town duty, `CageCandidates` (the gatherer's town rule over the held status town, `AiSystem.HeldStatusTown`, a standing nest included at radius 625: a Fog Prince in its nest eats only on its poles, #2642; the player's put-in-cage order keeps its own range); every caller passes the squad's home (`FixtureRegistry.HomeOf`) for the x100; a building's public flag is its state's `is public day`, public when absent.
  No free cage: the finder returns nothing.

### 11.8 Bounty spotting and bounty hunters

- **Spotting** (`FUN_140856f00`, **Observed**): it returns at entry for a looker that is an animal (vfunc `0x248`) or in combat mode, melee or ranged
  (`FUN_140436610(looker, 1, 1)`, **Verified** disassembly at `140856f3a`), so such a looker fills no meter, a disguise's included, and fires nothing. A non-player looker within 400 units (160000 squared) recognises a player-faction
  character whose bounty with the looker's faction is at least a class threshold (`FUN_1408520c0`: LAW_ENFORCEMENT 1, MILITARY 4000
  or 2000, ADVENTURER 1000, SLAVE never, others 10000), immediately while `+0x110 > 0`, else through a recognition meter
  (`FUN_140856cb0`, the looker's per-target map, fires above 1.0): fill time T = lerp(v, 5a, a) x lerp(f, 4, 1) seconds, v the looker's view
  factor of the target (v <= 0 drops the entry), f 0.5 (a float of the looker's at `+0x648 -> +0x68 -> +0x70 -> +0x3c` when that is set; 0
  while the looker is held, down or a slave), a = 5 + 40 k, k = (1 + clamp(`stealth` / 100, 0, 1)) x d x 0.5 when the target is in the
  looker's give-up list (`FUN_1405995d0`) x 0.6 when its `+0x108` faction is the looker's x 0.5 when its slave owner (`+0xe0`) is x 0.75
  inside the walls (vfunc 0x118) of a town whose vfunc 0x298 is false x 2 unless the looker stands in a town of a non-player faction not
  hostile to it (town `+0xd8` set, faction `+0x1d0` clear); d is 1 (the disguise level `+0x100` with a disguise; for an owned slave of state 2 or
  3 with `+0xf4 > 0` (`StateBroadcastData::isHiddenIdentitySlave` `0x140851a60`) seen by a non-player, non-`anti slavery` looker holding `Dialogue::hasDialogueEvent` 36 for state 2 or 40 in a friendly town for state 3, `1 - +0xf4`, and 1 instead of 5 in a; **Verified** 1.0.68 disassembly), 0 caged (`FUN_140856f00`; `FUN_140884850` reads stat `+0xa4` STAT_STEALTH;
  literals 5, 40, 4, 0.6, 0.75 `data_values.txt`, **Verified**; the meter's own step, `FUN_140855e80`, **Observed** as for a sneaker,
  [perception](perception.md)). So a stealth-0 target in full view of an awake guard in his town takes 45 x 2.5 = 112.5 s. Meitou
  (`ArrestSettings.RecognitionSeconds` 45): one meter per suspect filling in 45 s while any looker sees it (engine); not while the target is
  carried or imprisoned, while a down or dead one counts (`ArrestSystem.Spottable`; the function tests nothing else of the target, nor does its
  caller `FUN_1408580d0`, which runs it for every sensed character and only then tags a dead one; the sense gather holds the dead, and the event
  fire `FUN_140685660` / `FUN_140684990` refuses a dead speaker only, **Verified**, decompile). Recognition fires `EV_BOUNTY_SPOTTED` (44) at every call, with no
  timer, while the looker is not in combat mode (`FUN_140436610`), its squad does not love the target (`FUN_140599590`: long tags & 0xc) and it does not regard it as
  friendly (vfunc `0x3f0` = `FUN_1407923d0` with 0: real factions, its own test includes the love); a bounty below 1 sets the target's `+0x110` to 250 instead, under the same gates (**Verified**, decompile). The
  bounty branch itself (no uniform piece, `+0x100` <= 0) is taken only while the looker does not regard the target as friendly with the disguise read
  (`0x3f0` with 1), so a friendly looker fills no meter on a bounty (**Verified**, decompile). A partial disguise (0 < level <= 0.6) or a
  blown one with any uniform piece takes neither branch and the function returns: no meter, no event 44, no blow, so any uniform piece hides a
  bounty from guards and hunters alike unless a working disguise is seen through (**Verified**, decompile: the bounty test is `+0x100 <= 0`,
  the disguise branch `FUN_1407c0520`). Meitou: `ArrestSystem.Spot` skips a target whose level is above 0. Repeats are the lines' own
  `repetition limit`. The fire gate's combat test is again `(1, 1)` (disassembly at `140857424`). Meitou: `ArrestSystem.InCombatMode` skips such a looker in `Spot` and the disguise pass;
  both friendly gates are `CrimeSystem.RegardsFriendly` (the disguise read changes nothing where the bounty branch runs), in
  `ArrestSystem.Spot` (no meter, no event 44) and `SeeThrough` (no event 44, no blow). The escaping-slave
  events (36 / 40) are the sight pass's ([sight](dialogue.md#ambient-conversations)). `EV_ESCAPED_PRISONER_SPOTTED` (45) is cut in by
  `FUN_140859680` (**Verified**) at a target with the escaped flag, while its disguise level (`+0x100`) is 0 or its blown cooldown (`+0x110`)
  runs (any uniform piece hides an escapee, not only a working disguise) and it is not imprisoned, by a looker standing in its own ownership
  town (`+0x30` against its current town) while the target stands in a town: when that town's faction is a bandit one (type 8), a looker of that
  faction, else a police-like one (`FUN_140599600`). Meitou: `SightCrimes`, `ArrestSystem.EscapeShows`.
- **Bounty hunters** (**Verified** by probe): squads "Bounty hunters wandering between towns", "Bounty hunters low", "Bounty Hunter
  Solo Shek", rebirth "Bounty hunters" (faction Bounty Hunters, `legal system` United Cities) run "hang out in a bar" / "Wandering
  from town to town" / "Patrol map (short range) LOOTING", none of which has goal 204 or a cage goal. Their dialogue answers
  event 44 for bounties > 4000 (two dialogues, split at 35000) with `DA_ATTACK_CHASE_FOREVER` (6), never `DA_ARREST_TARGET`.
  "Bounty Hunter" is NPC class 9 (ADVENTURER), "Bounty Hunter Low" class 1 (police-like). Bounty Hunters is the only base FACTION of `fundamental type` ADVENTURER with a
  `legal system` (**Verified** by probe; the others with one: Medics Guild, Traders Guild, Slave Traders, Free Traders, Tech Hunters,
  Empire Peasants, Machinists -> United Cities; the empires point at themselves).
- **Animals never spot** (**Verified**, decompile of `FUN_140856f00`): its first test is the looker's vfunc `0x248` (the animal test, also used by DA 29); an animal looker, one in combat mode, or a target that is carried or imprisoned makes it return at once, so an animal never recognises a bounty, fires event 44 or starts a hunt. The base "Bounty hunters" squads (wandering between towns, rebirth "Bounty hunters", "Empire Bounty hunters") carry a Bonedog in `animals`, in the squad's faction, so they pass the faction test of `CrimeFactions.Hunts`. They fight the target only as squad mates: DA 6 tags the target as the squad's temporary enemy and mates join through their enemy scan. Meitou: the spotting and disguise loops (`ArrestSystem.Spot`, `Disguise`) skip animal lookers. In-combat lookers are **not modelled** (unchanged).

### 12. Slaves, prisoners, animals

The slave value `buyValue` (`FUN_1406751f0`, **Observed**; [expression reference](#expression-reference)): `S` = `CharStatsAnimal::vfunc_2`'s value (the strength stat
`+0x80` times `k`), `attack` = the melee-attack stat (`+0x120`), `D` = the dexterity stat (`+0x88`), `k` = `CharStats+0x34` (1 for people, an animal's age), stat offsets
from [character-stats.md](character-stats.md). RACE `buy value` is 100 for most races (27 of 53 records); other values in the data: 400 x8, 10 x4, 50 x3, 75 x2, 200 x2,
250 x2, 1000 x2, 0 x2, 300 x1 (**Verified** by probe). fcs.def gives it default 100, "percentage of normal value when bought or sold as a slave" (**Verified**).

| Window | Class | Price (**Observed**) |
| --- | --- | --- |
| Selling a slave to a slaver | `CharacterTrading_SlaveSelling` `FUN_1406a6f50` | an explicit override if the caller gave one, else `clamp(buyValue / 2, 200, 2500)` |
| Buying a slave | `CharacterTrading_SlaveBuying` `FUN_1406a7970` | override or `buyValue`; **doubled** when the character is of the player's faction |
| Buying an animal | `CharacterTrading_AnimalBuying` `FUN_1406a9440` | override or 14000, times `(age + 0.1)`, the age the animal's `vfunc 0x398`; list and confirm in [animals](animals.md#buying-animals) |
| Paying bail | `CharacterTrading_PrisonerBailout` | section 11.5 |

The override is the dialogue effect's val0 when it is 1 or more. **Slave windows** (DA 41 `CHOOSE_SLAVES_SELLING` / 42 `CHOOSE_SLAVES_BUYING`, `FUN_140680560`,
**Observed**): the slaver is the dialogue's speaker, the customer its target (the player character); nothing happens when they are the same. Both open the
`CharacterTradingWindow` (`FUN_14072a880`, one at a time: opening one closes the previous; layout in [ui-screens 6](ui-screens.md#6-inventory-trade-dialogue-build)) with a handler
holding the slaver, the customer, the character list and val0.
- **Selling** (41, title "Selling Slaves", confirm "Sell"): the members of the customer's squad that are not dead and within 300 units (3D) of the slaver, the customer
  included; no slave or prisoner test. A row's first panel is ("Name:", name) and ("WARNING: Character will become a slave!", ""), the pair added 5 times in a loop (a quirk;
  Meitou shows it once); the second is empty. Confirm (`FUN_1406a7740`), each ticked character: made the slaver's slave (slave state 1, "{1} has been enslaved" for a free
  player-faction character, the owner set, AI order 187 obedient slave toward the owner, SHACKLES made and worn when it wears no locked armour); its faction and squad are
  kept (it stays in the player's squad, uncaged); its squad remembers the customer with long-term tag 5 MY_CAPTOR; relations toward the player's faction: the slaver's +4,
  its own -4. Then the total is **added** to the player faction's money; the slaver's money is not reduced.
- **Buying** (42, title "Buying Slaves", confirm "Buy"): every character in the slaver's ownership set that is a slave (state 1) and not dead (`+0x5bc`); no radius, cage or count
  limit. The set (`FUN_1407956a0`, **Verified**) is the player's for a speaker of the player's faction, else the speaker's platoon's (Character `+0x658` -> `+0x78`, Platoon vfunc
  0x98 = `+0x148`); the owner setter `FUN_14032e430` moves a slave's handle from the old owner's platoon's set to the new one's, so it holds the slaves owned by a member
  of the slaver's platoon (a cage gives the caged slave its building's owner hand, `FUN_140330600`). Panels: Strength, Dexterity, Toughness, Melee Attack, Melee Defence | Labouring, Farming, Cooking, Engineering, Medic (stat
  values). Confirm (`FUN_1406add20`), each ticked character not dead: its price added to the total; no longer owned (the null owner hand; the setter's tail turns member type 4, slave, into 0, **Verified**); split from a squad of more than one into a new squad of
  the old platoon's template (`FUN_1405ce4e0` -> `FUN_1407f4420` with the platoon's `+0x108`, **Verified** decompile; as DA 28) with a copy of its memory (it does not join the player); event 51 BOUGHT_ME_FROM_SLAVERY at it with the customer as target; its cage unlocked; slave state 0; it leaves its cage or
  restraint; AI reset; its locked shackles unlocked (still worn); its squad remembers the customer with tag 3 FREED_ME; task 133 GET_OUT_OF_CAGE_LEGIT (queue cleared; the
  hold is already cleared, so it does nothing: [locks](locks.md#cages-and-beds)); relations toward the
  player's faction: the slaver's +1, its own +4. Event 51 is the data's: a bought Scorchlander gets Dialogue.mod's `Bought from slavery sundemon`, whose
  DC 77 line ("You're freeing me?... Thanks!") joins it to the player at once (DA 18) when it is recruitable, else it runs off or stays free (**Observed**,
  line walk over the base data, issue #1015). The other races' root (`Tough bought from slavery`, Dialogue.mod 54741) needs the buyer within talking range
  (DC 16, 260), so a slave bought from a pen far from the slaver says nothing and its new squad's AI goes on: for the base pens' "slaves 3-7" template, package
  "Slave only squad" (172 finds no cage without an owner; rebirth.mod's 127 Go Home (Run away)) (**Observed**, issue #1017). The split's platoon has no home town (its Ownerships
  `+0x30` stays null: `FUN_1407cb9d0`, no save record, **Verified**), so 127 is wanted wherever it stands and runs it to the gate of the nearest town its faction owns or lives
  in ([127](ai-tasks.md#town-goals)), not the pen's town for its slaves (a slaver's slaves are no residents, [state 95](ai-tasks.md#statetype-ids)); the last slave of a pen is not split (`FUN_1405ce4e0` returns for a
  platoon of one, **Verified** by decompile) and stays in the pen's squad (issue #1386). Then the total is taken from the player faction's money (refused without deduction when it has less; the result is ignored);
  nothing is paid to the slaver.
- The window's gate (`FUN_1407281c0`) makes such a shortfall unreachable: confirm is enabled only with a row ticked and the total within the buyer's money (the slaver's when
  selling, the player's when buying).

Meitou's reading: [simulation, slave trading](../simulation.md#arrest-and-jail).

## Unknowns

- **The stolen predicate** `FUN_14079e550(item, 1)`: it reads two owner handles (`+0x140`, `+0x160`), a flag byte, and a type
  check against the type list `{2, 3, 4, 0x2e, 0x56, 0x66, 0x6b, 0x6f}`. What exactly makes an item "stolen" (the thief, the
  owning faction vs. the holder's, expiry) is not decoded. The `0.5`
  stolen factor in `T` is therefore only roughly defined (the fence chance's own halvings are in [Fencing, stealing and smuggling](#fencing-stealing-and-smuggling)). *Partly resolved 2026-10-13* ([carry-loot.md 4.4](carry-loot.md#stolen-ownership)):
  `+0x140` is the owner the item was taken from, `+0x160` its current holder (a backpack's owner for a backpack); stolen = the from-owner is set,
  differs from the holder and is of another faction, unless the holder's faction is lawless (**Verified**, `FUN_14079e550`: the holder's faction (an item in a CONTAINER, type 0x2e, takes the container owner's) has `fundamental type` 8 or `not real` set; Meitou `ItemInstance.IsStolenFor` takes `PopulationData.IsLawless`, false for no valid faction, as the original skips the test with no holder faction); the type list is the lootable item kinds. Expiry and
  the halving condition remain open.
- **Uniform and crafter** (`Armour::vfunc_81` `FUN_1408a9c20`, `Weapon::vfunc_81` `FUN_1408a52f0`, **Verified**): `+0x1e8` is the faction a uniform piece belongs to (the item state's
  `uniform` key, a FACTION id resolved through the faction manager; an unresolved id leaves it null), `+0x208` the length of the `crafter` string at `+0x1f8` (the item writer `FUN_140761c00` writes
  `crafter` only when it is set). A uniform costs and sells at 0.3x (both directions, after the sale factor); a crafted piece takes `loot price mult player armour` / `player weapons` instead of GEAR
  when sold. In one save 3250 of 14448 item states (the commonest are armour) carry a `uniform` that resolves to a faction record (e.g. `defaultEmpireFactionSID`, the Hive, the Tech Hunters). Meitou: `ItemInstance.Uniform`
  (read and written with the save key, `Market.UnitPrice`); a recruit join clears it ([recruiting](dialogue.md#recruiting), read from the decompile; Meitou: `DialogueSystem` recruit).
  Where it comes from: CHARACTER `wears uniform` (88 true; read by `CharacterHuman::setupInventorySections` `FUN_14062c4e0`, which then takes the faction for the clothing setup,
  **Verified** read, use **Observed**). Meitou (`CharacterAssembly.Attach`): the worn armour of a new character with it is its faction's uniform.
- **Whether the town being set up is already in the global town list `DAT_142134100` when its own market factors are rolled.**
  If it were, its distance to itself is 0, the spread `w` is 0 and its own `p` is 1.0, which would force every factor to 1.0 and
  make the feature inert; so either the town is added after setup or something not yet seen intervenes. The order of the list
  decides which neighbours have factors already.
- **Arrest and jail gaps** (11.5, 11.7, 11.8): what a guard carrying a captive does when no cage is free (`CAGES_ARE_ALL_FULL` 97 is
  registered but no TaskData row uses it); how `+0x110` decays;
  whether NPC bounty hunters ever cage or hand in a captive.
- **Research cost** beyond the bench queue cost, crafting costs, building purchase price, bed cost.

## Expression reference

- Item base value: `ItemValue` (`FUN_140896e20`): `lerp(t, a, b) = a + (b - a) * t`; `ItemValue` (`FUN_140896e20`): `s = quality / 100`
- WEAPON: `v = value`; `v = trunc(v * price mod)`; `L(s) = 1 / (1 + e^(-(2s - 1) * 5 * 0.8))`; `raw = trunc( lerp(L(s), 15, 160) * v )`; `result = trunc( raw * sword price mult * global price mult )`
- ARMOUR and clothing: `t = s * s`; `lo = classLo[class] * matLo[material type]`; `hi = classHi[class] * matHi[material type]`; `v = trunc( lerp(t, lo, hi) )`; `v = trunc( v * armor price mult )`; `v = trunc( v * relative price mult )`
- CROSSBOW and LIMB_REPLACEMENT: `raw = trunc( lerp(s*s, value, value 1) )`
- Runtime unit price: Item virtual slots 81 and 82: `(sell != 0) + 3`; `u = ItemValue(record, item quality, 1)`; `u = trunc( u * marketFactor )`; `u = trunc( u * loot price mult )`; `u = trunc( u * charges / max charges )`; `n == 1`
- Trader factor `T` and the stolen test: `T = buyMult * (0.5 if stolen-to-the-player-faction) * culturePrice(item)`; `+0x250 == 0`
- Market factor: `f = uniform in [1 - m, 1 + m)`; `m = trade profit margins`; `w = d / 1,000,000 * m * 10`; `m = 0.3`; `p = 1.0`; `v0 = trunc(factor * 10000)`
- Buying, selling, fencing: `{1} = 100 - round(100 * p)`; `p = lerp(thievery / 100, 0.4, 1.25)`
- Stock size and money (`FUN_14095ab10`, squad shops; `FUN_14095b210`, building shops; **Observed**, decompile and: `fill = vendors fill total amount`; `wealth = clamp(FUN_1402dd530(faction), 0.2, 1.0)`; `n = round( uniform(0.8, 1.2) * fill * wealth )`; `money = trunc( clamp(0.25 * placedValue, 3000, 25000) * wealth )`; `money = trunc( (vendor money + r) * wealth )`
- Restock: `+0x58 == 0`
- Pending crimes, witnesses and the cage sentence: `+0x34 == 8`
- Slaves, prisoners, animals: `buyValue = clamp( trunc( S + attack + D * k ) * RACE buy value, 1000, 20000 )`

## Fencing, stealing and smuggling

Character virtual slots (CharacterAnimal/CharacterHuman vtables, **Verified** by slot lookup): `0x190` fence attempt `FUN_140793770`, `0x290` loot permission `FUN_140793940`
([carry-loot](carry-loot.md#theft-and-witnesses)), `0x298` steal attempt `FUN_140794810`, `0x2a8` smuggling check `FUN_140794e80`. Constants read from the exe: 1.0, 1.1, 0.4, 1.25, 0.5, 0.3, 2.25, 0.75, 1.5, 2.0, 0.98, 20, 80, 200.
Roll convention: a `rand()` draw in [0, 1) against the chance p; the thief gets away when p >= the draw, so p >= 1 never fails.

- **Owner tests** (**Observed**, decompile and the handle layout): the item's owner handle (`ownedby`, item vfunc 0x2a8 = item+0x140) is compared by its `C` (+0xc) and `CS` (+0x10) with an
  object's own handle (+0x64, +0x68). A character's `C`/`CS` are its platoon's container ([save.md](../formats/save.md#object-handles-and-slot-lists)), so each test asks whether the owner is in
  that platoon. `FUN_140792830(squad, item)` ("does not fence it"): false when the squad does not buy stolen goods (`+0xec`), else false only when the owner is in that squad (`C` and `CS`).
- **Fence chance** (`FUN_140793490(trader, item, thief)`, **Observed**). 1.0 (never caught) when the trader's faction is the player's (faction +0x250), the item has no owner, the owner is in
  the thief's platoon (`C` only), or the owner is not a character (type 1 or 0x22) that still resolves. When the owner's faction is not the trader's: 1.0 when the trader's squad does not fence
  it (`FUN_140792830`) or the owner's faction `fundamental type` is 8 (Bandit) or 9 (Adventurer); 1.1 when the trader's faction is not allied to the owner's (`FUN_1406b2630`) and the owner's
  home town (vfunc 0x98, `Ownerships::_homeTown` +0x30) is not the town the trader is in (vfunc 0x78, `getCurrentTownLocation`). Otherwise p = lerp(thievery/100, 0.4, 1.25), x0.5 when the
  owner's faction is the trader's, x0.5 again when the owner is in the trader's platoon (`C` only).
  Meitou (`TradeSystem.FenceOdds`, the trader of a code mod's [faction shop](../simulation.md#shopkeepers-of-the-players-faction-meitou-only) included): the owner is `ItemInstance.Owner` with the squad it was in when robbed (`OwnerSquad`, standing for `C`/`CS`), set where taking from a character is a
  theft (`CarrySystem`, `HeldItems`). A theft of a building's goods (an item of its container, a loose item of its slot) names the building's owner too: the original's
  `ownedby` is the bar's barman, the first member of the squad living there (**Observed**, plain game, The Hub's bar: the barrel's item had a null `ownedby` before the theft and the barman's
  handle after it, "Stolen from: Barman"; the bar's loose items name him before any theft). The hand is the residents hand of the building the goods
  stand in, so goods out of a building nobody lives in (**Observed**: a town mine) stay ownerless and are never fenced ([carry-loot](carry-loot.md#stolen-ownership)). Meitou
  (`CrimeSystem.GoodsMark`) names the leader of that building's resident squad, unmarked with none; a loose item of a building's slot (`CrimeSystem.OwnerMark`) the leader of its
  resident squad of the owning faction, else the faction alone, which no owner early-out applies to and the home-town test reads as another town. The trader's town is its status town (`AiSystem.HeldStatusTown`: a trader in a bar past its town's radius is in the town), the owner's home
  town its squad's `Town`, for a homeless squad the home the population gave it (`PopulationSystem.KeptHomeTown`). Saved as the robbed character's handle in
  `ownedby` (the null handle when that character is not saved) and the robbed faction's id in Meitou's `meitou stolen from` (any mark; the only trace of a faction-only one or of
  a robbed character the save does not hold). Loading marks an item whose `ownedby` names a character of another faction than its holder's as stolen from that faction, and from
  the character once it is in the world (`SavedPopulation.NoteOwners`); else one whose `meitou stolen from` names another faction, from that faction.
- **Prompt and roll** (`FUN_140715290`, `FUN_140793770`, **Observed**): both skip an item whose owner is in the seller's platoon, that the trader's squad does not fence, or whose owner does
  not resolve to a character; so a shop that buys stolen goods asks and rolls only for goods stolen from its own squad. Meitou: `TradeSystem.Fences`; the prompt and the hover box
  ([ui-screens](ui-screens.md)) show the same p the roll uses.
- **Fence attempt** (`FUN_140793770`, **Observed**): caught when p < the draw: dialogue event 8 on the trader and a pending Fencing (0xd) against the trader's faction with timer 30 (`FUN_140852e10`).
  Thievery XP whenever p < 0.98 (and the trader is not imprisoned): the generic entry (dt 1) with 5 x 2 when the fence works, 20 x 2 when caught (`CrimeSystem.FenceXp`). The draw is a fresh `rand()` (`FUN_1409b1c10`, **Verified** decompile), as the steal roll's ([carry-loot](carry-loot.md#theft-and-witnesses)). Meitou: `TradeSystem.Caught`.
- **Steal chance** (`FUN_1407944d0(thief, victim, item)`, **Observed**): 1.0 for a dead or knocked-out thief (`+0x5b9`, `+0x5bc`) or one in posture 3. A victim that is a character: p = 1.1 x thievery/100. A victim that is a
  building's container: the watcher is the nearest conscious member (not dead, `+0x5bc` clear, posture below 3, on the thief's floor first) of the building owner's platoon (`FUN_140792ce0`; none: 1.0); p = lerp(thievery/100 x t, 0.3, 2.25); a watcher that is dead, down, carried or imprisoned gives 1.0. A character victim: x0.75 for
  an item whose byte `+0x129` is set and x0.75 again when its slot `0x2e0` answers true; a watcher other than the victim: x2 when in posture 3 (the finder never returns one), x1.5 on another floor. The inventory window prints it as `Stealing chance:` ([ui-screens](ui-screens.md)).
- **Steal attempt** (`FUN_140794810`, **Observed**): caught when p < the draw, which stops the move ("Got caught stealing.", code 8 of `FUN_14070f7e0`; the item stays). A caught thief wakes a victim lying down (posture 1 or 3), the
  watcher fires event 8 (event 0x2f instead, and no crime, on a coin flip when the watcher's status is 1), a pending Theft (3) against the watcher's faction with timer 30 is set (`FUN_140852e10`) and the squad tags the thief
  (kind 4). Thievery XP: 20 x 2 for a success and 80 x 2 for a catch, only when p < 0.98 and the thief's own pending timer (`+0x180`) is below 10 (so a catch gives none). Meitou: `CrimeSystem.Steal` (waking, event 8 or the in-bed 0x2f, the Theft, the squad memory, the XP).
- **Where a Theft is set** (`FUN_140852c80`, before the roll): taking from a container of another faction's building against the faction of its owner character, the resident of the building it stands in (none out of a building that is no interior furniture, a well, out of interior furniture standing outdoors, nor out of an unoccupied building: [carry-loot](carry-loot.md#theft-and-witnesses)), code 3 on a right-click take
  (`FUN_140713d20`, none while that resident is down) or a give (`FUN_140712490`) and code 10 on a drag out of the window (`FUN_140715560`); out of a character's window the right click sets Looting 10 instead when the owner is down and the loot permission fails, and the drag 3 then; and picking an item up from the ground (`FUN_14034f340`, **Observed**) while standing inside a building when the item's owner (a character, `ownedby`) is of another, real faction: against the faction of the
  building the picker stands in, its victim that building's resident leader (`FUN_140547ba0`: the residents hand `+0xd0`, a CHARACTER or PLATOON, gives `FUN_140792b90`'s
  effective leader; **Verified** decompile), so the leader witnessing it takes the thief as its threat and its squad mates say event 8; no roll, thievery XP 20 (generic entry with amount 20) once the item is in the bag. Meitou: the steal roll (`CrimeSystem.Steal`) and `StolePickUp`; a building of no owner faction books nothing
  (the original sets the crime with a null faction, which no witness cares about). Meitou fix "Pick-up thefts from the owner" (on by default,
  `World.PickUpTheftFix`): the Theft is against the item's owner faction with its owner character (the stolen mark's) as the victim; off, as above.
  **Meitou** (`PickUps`, either setting): picking up goods already marked stolen from that faction still incurs the theft but grants no further XP.
- **Smuggling check** (`FUN_140794e80(trader, out, item)`, **Observed**; Meitou builds the refusal and event 8, `TradeSystem.Smuggling`, and the held item's prompt in `TradeWindows.AddFencePrompt`, not the smuggler's answer): for a trader of a non-player faction with a town, the item is illegal when the culture of the **town's faction**
  (`Faction+0x90`, not the town's own culture) lists it (Meitou: `TradeSystem.IsIllegal`, so never at a code mod's faction shop). A trader that does not buy illegal goods (`+0xed` clear) refuses an illegal item: result 0, shown as "Attempted smuggling!" (code 0xf), with event 8 when the squad
  does not buy stolen goods or the owner belongs to that squad (`FUN_140792830`). Neither sale path sets a pending crime on this refusal
  (**Observed**, 1.0.68 `FUN_140713d20`, `FUN_140715560` and `FUN_140794e80`). A legal item passes (1). A smuggler (`+0xed` set) answers 2 for a legal item and 1 for an illegal one (the answer 2 is read by no caller seen; "Smugglers only buy illegal goods." is code 0xe).
  "What is that a uniform? I don't want that!" (code 0x10) is posted by a function not found.

## Buyback during an open trade

**Observed** (reported by the PR #41 contributor from the original game; not checked by the owner): an item bought and returned before the trade closes refunds its
purchase price; one sold and bought back costs what the sale paid; closing the trade ends this. The original's item rows have a `Buyback` row right after the name
(**Observed**, decompile, [item rows](ui-screens.md#tooltips)).
The original keeps the buy-back as a unit count per item in a map (read by `FUN_14070e3b0`; `FUN_14070f0d0` moves up to n of the count from one item to another), not as a
mark that keeps stacks apart: the trade window's buy (`FUN_140712490`) adds the item through the inventory's add (`FUN_14074bd20`, each section's auto-add `FUN_14074c8b0`),
which tops up held stacks of its kind with no buy-back test and moves the count with the units, so a stack can be partly a buy-back; the `Buyback` row then adds ` ({1,num})`
with the count when it differs from the stack's quantity (`FUN_1407a13a0`) (**Observed**, decompile).
Meitou: [simulation](../simulation.md#trade).

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- 4. Item base value: `ItemValue` (`FUN_140896e20`)
- 4.4 CONTAINER (type 0x2e = 46)
- 4.7 WEAPON_MANUFACTURER `price mod` (data, Verified by probe)
- 6. Trader factor `T` (`FUN_14079e6d0`) and the stolen test
- 7. Towns: culture and the market factor (`Zones_TownSetup` `FUN_1409353c0`, `read_forbidden_items_n5` `FUN_1407fd9a0`)
- 9.1 SQUAD_TEMPLATE fields (data = **Verified** by probe over 959 templates)
- 9.2 Stock size and money (`FUN_14095ab10`, squad shops; `FUN_14095b210`, building shops; **Observed**, decompile and
- 9.3 Restock (**Observed**)
- 11.4-11.8 Claiming, sentence, release, bail, arrest, spotting: code **Observed** (decompile); dialogue, AI_PACKAGE and squad facts **Verified** by a probe over the merged base-game data (DIALOG_ACTION `action name`, DIALOGUE_PACKAGE `dialogs` event value, AI_TASK `enum`)
