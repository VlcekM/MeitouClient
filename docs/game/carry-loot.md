# Carrying, rescue and looting

Original Task_Lift/PutDown/PutIn, carrying/medical flags, inventory transfer and witness research.
Fields/source addresses and unresolved cases retained below. Runtime: [simulation](../simulation.md#carrying-rescue-and-looting).
Crime prices/ledger: [economy](economy.md); body/load: [stats](character-stats.md).

## Carry and release

**Verified** carriable race gate (53-race probe), left-arm usable medical+0x166, left shoulder/
Bip01 L UpperArm attachment. A collapsed, missing or crushed left arm prevents carrying ([arms](combat.md#arms)); right arm irrelevant.
**Observed** target must resolve character and differ from carrier. An already-carried target ends the lift (start `FUN_14034f990`, update `FUN_140354ff0`
when the carrier is someone else) unless the task's snatch byte `+0x79` is set: the task factory `FUN_14032ebd0` sets it for task types 213 Lifting/Snatching,
225 Lifting/Snatching Order and 240 Capture Target, not for 68 and 170; the link `FUN_14034fbe0` then unlinks the old carrier (`FUN_1405ce1e0`) before attaching
(**Verified** decompile). Meitou `CharacterCold.Snatching`: the player's pick-up order (not a kidnap) and a lift started with row 213 or 240 (`CarrySystem.BeginPickUp`; a dialogue capture, DA 29 in its own town, passes 240 and so takes a target another carries, `ArrestSystem` `Arrest.Capture`); a carried target may be snatched whether down or conscious (state 7 `isTargetDown` holds while carried), and the old carrier lets go as a drop (no put-down knock-out). The lift orders' desire (225, 246, 213, 240: AI slot 59 `FUN_14059e1a0`, **Verified**) is 0 while a member of the lifter's own squad carries the target (the carrier hand's container id and serial, `+0xc` / `+0x10` as the hand maker `FUN_1400d1c20` writes them, are the lifter's platoon's), so such an order leaves the queue instead and only another squad's carrier is snatched from (Meitou `OrderDesire.LiftDesire`). AI down-state gate and player context-menu eligibility
are different: the menu offers Pick Up on a standing own character ([ui-input](ui-input.md#context-menu-verbs), **Observed**) and on a standing friend of another faction, never on a carried body (**Verified**, `FUN_1407a6bc0`): so a player snatch can only follow a body picked up by another after the order was given (**Observed**, inferred). Meitou's Ctrl + right click also snatches (engine choice). Race carry-bone affects attachment; secondary character type unknown.

**Observed** placement each frame (`CharacterAnimal::vfunc_77` `FUN_1405cda20`, `FUN_1405b5980`, `FUN_1405b1a30`): the body's
*node* (not its root bone) gets position `carrierPos + carrierRot·boneModelPos + boneWorldRot·O` and rotation
`boneWorldRot · q(w .70710677, x .70710677) · q(w .99254614, z .121869296)` (90° about x, ~14° about z); the `carry me` clip plays inside
it. Bone = `AnimationClass+0x1b0` (`attachRootToMastersBone`, KenshiLib 1ce4a16), set by the attach `FUN_1405ced90`. `O` lerps by
`t = 2·characterHeight_0to1` from (-1.4,0,1) to (-1.9,-1,2.6) (t<1), then to (-3,-0.4,5); `characterHeight_0to1 = (Height − 80)·0.025`,
0.5 by default (Appearance+0x18c, `FUN_1405334d0`). Gated by `Character+0x1a9`, `AnimationClass+0x1c0` and vfunc 0x248
(`asAnimal`) = 0 (**Verified**: `CharacterAnimal` `FUN_1405e1f50` returns `this`, `Character`/`CharacterHuman` `FUN_1405e5950` 0); otherwise the body is just put at the
carrier's position. So a carried **animal** gets neither the offset, the twist nor `carry me` here: its ragdoll's pinned carry bone holds it on the shoulder
([ragdolls](ragdolls.md#bodies-kinematic-or-simulated), issue #307: the human rule stood a carried dog upright above its carrier's head).

Lift sequence/clip/approach, reciprocal partner handles, weapon/ragdoll/state changes and unlink
must stay ordered. **Verified** carry load is CONSTANTS30, not target's weight/race/inventory;
mode0 raises to1 without a separate speed-product carry factor. Dropping on arm loss/KO/death,
put-down and bed/cage placement are different state transitions. Bed/cage occupancy and release
must maintain both character and object links. Rescue target finders differ for squad/player/
NPC/leader and available safe beds; do not turn every pickup into kidnapping.

### Who carries

An animal never carries (**Verified**, decompile): `FUN_14060e840` picks the AI's task registry from its mode flags, whose start value is Character vslot `0x3f8`:
`CharacterAnimal` `FUN_1405e2020` returns 0x20 (the 'animal' registry), `CharacterHuman` `FUN_1405e59b0` 1 ('human'). Every carry row (105/148 rescue, 142 leader rescue, 132 kidnap,
254, 108 prison, 112/281 cage, 167/168 slaves, 182, 203/204 arrest and bounty, 238 foraging) is registered with flag 0x1 only (`FUN_140319a60`), so an animal cannot plan one
whatever its race `AI Goals` or package list (a mod's included); the context menu of an animals-only selection offers no Pick Up ([ui-input](ui-input.md)).
Meitou: every lift, put-down (69, 0x1) and loot (26, 177, 42: 0x45, no animal) tests its row against the repertoire (`TaskStart`, [simulation](../simulation.md#task-eligibility)); `CarrySystem.CanCarry`
is that test for every lift (the rescue and leader rescue passes, kidnap, town duty, capture and slave carry, foraging, errands and the player's order).

The lift rows (68, 213, 225, 240, 246, 170) carry condition `!26` on the carrier itself (**Verified**, `FUN_140599e90`: [state 26](ai-tasks.md)): a carrier staying low, playing dead or in a bed cannot start a lift (`CanCarry` tests `CharacterFacts.CrouchingOrLying`); a crawler (crippled) can.
For a carrier in a bed the order's plan provides it (**Verified**, the rows' TaskData and the [planner](ai-tasks.md#planner)): 116 Getting out of
bed gives `!83`, which 28 Standing needs to give `!26`. Meitou: the player's lift orders (225, 246) take a carrier lying in a bed it can leave
(`BedSystem.CanLeave`) that could lift standing, and their start puts 116 ahead of the lift (`BodyOrders.OutOfBedFirst`).
### A carried body's position

**Verified** (`FUN_1405cf130`, the per-frame position sync, slot 28 `0xe0`, the same function for `Character`, `CharacterHuman` and `CharacterAnimal`; `FUN_1407d1440`, `FUN_1407d16f0`): for a carried character (`+0x3d4`) the position `+0x48` is not the carrier's but the ragdoll root body's position when the ragdoll controller is valid and either its whole-ragdoll flag (`+0x59`) is set, or the character is an animal (vfunc `0x248` `asAnimal` non-zero) and its carry flag (`+0x5a`) is set (a carried animal); otherwise the movement position. `FUN_1405d00b0` then pushes `+0x48` into the movement. Meitou (engine choice): a carried body stays at its carrier's place with the `carry me` pose; the body's own simulated root is not followed. It is drawn at its carrier's drawn height: a carrier drawn swimming under the surface (Meitou's drawn water height, [water states](pathfinding.md#water-states)) takes the body down with it (#1617, `WorldPublish.DrawnPosition`).

### A carried body's animation

**Verified** (`FUN_1405ced90`, `FUN_140520500`, `FUN_14051fc60`, `FUN_1405203b0`; writers of the animation category `+0xf0` found: 0, 4 swimming, 5 grounded, never 3): the body's side of the attach is made for every carried
body, **awake or not** (no consciousness test): it sets `+0x3d4`, clears the bed/restraint state, stops the layers (`FUN_14051c8d0`), and plays the record named `carry me` by name (`FUN_14051d510`, the character's
special action `AnimationClass +0x228`). The per-frame update `FUN_140520500` with that action set plays it alone (`FUN_1405203b0` by name each frame) and skips the movement, idle and combat picks, so
a conscious carried character holds the same `carry me` pose as a knocked-out one; category 3 (CARRIED) is only the record's own tag (the only record with `being carried`). Meitou: `AnimationSystem.Update` plays
`carry me` for any carried body (it did so only for a downed one before, so an awake carried mate fell through to the standing picks, none of which fits `being carried`, and showed the binding pose), and
a carried body plays no technique, stumble, lift or knock-out clip. Awake carrying exists for the player's standing squad mates (`CarrySystem.AwakeMate`; Meitou: of the carrier's own human faction only, so another clan's character is lifted only once down, as an NPC) and for another faction's standing character that regards
the carrier as friendly (a freed prisoner's TEMP_ALLY too; `CarrySystem.AwakeFriend`, #1012), lifted only by one of the player's own characters:
the lift task's start (`FUN_14034f990`, **Verified**) tests only that the target is not the carrier, a flag of its race and, unless snatching, that
it is not carried, and row 225 has no need on its target. Whether an awake body rides on and whether the put-down knocks it out read the carrier's
full regard (slot 126 with the squad memory, as `FUN_1403504f0` and `FUN_1403509f0` call vfunc `0x3f0`; `CarrySystem.RegardsBody`). An NPC still walking up to lift a player character gives the lift up once that character is up again
(`CarrySystem.Liftable`).

**Observed** (other carrier / body pairs; a Shek body on the human leader, the squad's carried mates): the placement formula above takes only the body's `Height` slider
(0.5 where the race has no body file) and the carrier's attach bone, so a body of another race hangs by the same rule; no difference from it was found. The upper-body movement pick enforces the carrying flags on its
candidates (`FUN_14051d660` flag argument 1 from `FUN_14051d8e0` for the upper list), so a carrier never plays the `limp L/R upper` clips (no `carrying left`): only `limp * lower` (lower picks skip the test) and
`walk/jog carrying left` blend. The `hand2*` records of `gamedata.quack` (`hand2shoulder`, `hand2leftshoulder`, `hand2chest`, `hand2ribs`, `hand2stomach`, `hand2head`; layer overlay, not idle, `uses left/right arm`,
`override L arm`, left leg 0..100) hold a hand to a body part; they are the injury holds ([animation](../animation.md#injury-holds)); a carrier plays only its carrying arm overlay, never a hold.

### Who is lifted awake

**Verified** in 1.0.65 with the Kenshi harness (held right click and order 225, open desert; 5 runs each on a neutral, 7 on a bandit whose squad had fought the carrier): Pick Up is offered on a knocked-out
character of another faction, not on a standing neutral. One that wakes while the carrier is on the way is lifted all the same, getting up or standing, and rides on awake. Meitou:
`CarrySystem.AwakeNpc`, for a player's order given while the target was down; a kidnap (246) of a target that wakes still ends.

### Lift and put-down timing

**Verified** (decompile; constants read from the binary). The lift task starts (`FUN_14034f990`) by playing the whole-body clip `shoulder lift <side>` on the carrier at
rate +1.0 (`FUN_1405203b0`; a clip plays at its record's `play speed`, which is **2** for `shoulder lift left/right`: the lift takes length / 2). Its update (`FUN_140354ff0`)
reads the clip position as a fraction (`FUN_1405b4460`, state `+0x54`): once past **0.4** and not yet linked it makes the link (`FUN_14034fbe0`: `FUN_1405cff90` links and calls the attach A carrier in deep water (water state 3, `FUN_1405c7fd0`) plays no clip and the update reads the position as 1.0, so the link is made and the task finishes on the first update (`FUN_14034f990` returns before the clip, `FUN_140354ff0`; `CarrySystem.Lift`).
`FUN_1405ced90`, the body plays `shoulder lift B` and the pick-up sound); the task is done at **0.95**. A link made at 0.4 persists whatever happens to the task. The update re-checks nothing about the carrier or the reach: it ends the task only when the target no longer resolves or another carrier holds it (and the task is not a snatch); arm, fight, down state and distance are the start's tests (`CarrySystem.Lift`).
The put-down starts (`FUN_14034a230`) by playing the same clip at rate **-1.0** and its update (`FUN_1403504f0`) releases the body when the position falls below **0.2**.
The put-down's **end handler** (`FUN_1403509f0`) always releases the body (`FUN_1405ce1e0`, ragdoll argument 1), stops both lift clips, and when the carrier does not regard the body as friendly
applies the put-down KO (`FUN_140644980`, 0.01 x the carrier's assassination clamped 0.1..0.4): so a put-down ended early (a hit outside a fight ends the current task, [combat](combat.md))
is finished at once, never restarted; a lift cut off before 0.4 plans again from its start. The update's own release (below 0.2, **Verified** `FUN_1403504f0`) applies that KO only when
the carrier does not regard the body as friendly **and** `FUN_14032e2a0` is false (the body is a chained slave, handle at `+0x330` set and byte `+0x320`, whose owner faction `+0x1a0 -> +0xe0`
is the carrier's; no slave-state test), so a chained slave of the carrier's faction is set down awake; the end handler has no such test. Meitou: `CarrySystem.LiftPlaySpeed` (the record's play speed), `CarrySystem.Interrupted` (a hit) and the task handler's end (any other task replacing the put-down, or the Stop order) release the body the same way.

**Verified** placement (decompile `FUN_1405cda20`, `FUN_1405b5980`, `FUN_1405b1a30`, constants read): node position = carrier node position + carrier rotation x the attach bone's model-space position
(`FUN_1405b1ec0`) + the bone's world rotation x O; rotation = bone world rotation x 90 degrees about x x 14 degrees about z; O lerps by t = 2 x (Height - 80) x 0.025 from (-1.4, 0, 1) through (-1.9, -1, 2.6)
to (-3, -0.4, 5), not clamped (Meitou `CarryPose` matches). The body's node is its feet origin, so a carried body's head hangs down in front of the carrier and its hips ride on the shoulder.
Meitou draws the body on the carrier's attach bone as the renderer poses it that frame ([bone anchors](../character-renderer.md#bone-anchors-meitou-engine-choice): the simulation publishes the node in the bone's frame, `CarryAttach.OnBone`, for a person the offset O and the two fixed turns, for an animal what its pinned carry body gives). The simulation's own placement, on the carrier's **drawn** facing with the attach interpolated between ticks (`CharacterFeed.CarrierYaw`, `MixCarry`), poses the ragdoll and draws the body while its carrier is not drawn. Measured (carry scene, a standing carrier): shoulder bone y 14.5, node y 17 to 20,
carried pelvis 8 to 16, head 14 to 16 above the carrier's feet; a crawling carrier's shoulder is at 3 to 5 and so is its body.

### A carrier in a fight

**Verified** in `kenshi_x64.exe`: no attack goal's conditions test carrying (goals 4, 5, 16, 61, 227 in the task table; only Assault 101, Attacking Squad 248 and the static guards test `!IS_CARRYING_SOMETHING`),
and the only combat-side read of the carrying flag (`+0x348`) is the steering update `FUN_140660dc0`, which lists the carried body with its carrier. The protect-allies desire
(`FUN_140599b90`, goals 15 / 288) is x0.5 while carrying and 0 in stealth. So a carrier retaliates and fights on its own with the body on its shoulder; weapon choice reads only the
medical arm bytes (not the carrying flag), and the carrying arm stays on the body because the carrying arm overlay plays every frame ([animation](../animation.md#a-carrier)). Other `+0x348` readers found in the
exe: squad-level "someone carries" tests (`FUN_140288630`, `FUN_14028fdf0`, a crowd-control count), the walk-to-jog rule (`FUN_140342a30`, `FUN_140332390`: an NPC carrier walking jogs, a player's keeps its mode, [force speed](pathfinding.md#force-speed); Meitou `MovementSystem`), the lift and
put-down tasks, the FIND_BED desire and the Watching-slaves desire. **Verified** records: `carrying left arm only` (overlay, `override L arm`, every other bone deleted), `stand carrying left` (overlay, `override L arm`),
`walk/jog carrying left` (upper, `override L arm`), `sword ready (carry)` (upper idle, carrying left, one weapon in hand).

### A carrier at work

**Verified** in `kenshi_x64.exe` (decompile and disassembly): a carrier keeps its jobs. The job pass `FUN_14050e5b0` reads `+0x348` only after the
ditch entry, to skip the implicit sleep and sit jobs ([implicit jobs](ai-tasks.md)); 87 Operating machine's list B has no `!47`, its desire stub
`LAB_1400215ee` jumps to `FUN_140318320`, AI vtable `+0x98` (slot 19, constant 1), and `Task_OperateMachine` (`FUN_14035b430`, `FUN_14035bc90`) reads
neither `+0x348` nor the state-47 evaluator. No production or construction row but 146 Turret gunner has `!47` (234 Turret guard plans through 146).
A carrier also sits: 43 Staying home and 255 Reigning (desire AI slot 48, a random constant) and their provider 221 Pretend operating have no `!47`
in list B, and neither 43's finder (`FUN_1408cbc00`, `FUN_1408cbad0`) nor `Task_OperateMachine`'s chair seating reads `+0x348` or the state-47
evaluator, so a carrier staying home is seated on its chair with the body on its shoulder; 275 Sitting around and the sleep rows 98, 258, 175 do list
`!47` (**Verified**, the [TaskData registry](ai-tasks.md#taskdata-registry) and decompile). Meitou plans these rows as listed.
Meitou: `ProductionSystem.Able` (#915), `ConstructionSystem.Able` (#361); a carrier takes no job while its lift or put-down clip plays on past the
order, or while it delivers on an errand (engine choice).

## Dropped item placement

**Verified** (decompile, `Item::createItemEntityCallback` `FUN_1407626e0`, run when an item's entity is made; an item put in the world with the pose-kept flag `+0x1d9` false, as every drop: the character's drop calls `FUN_1405ca4a0` / `FUN_1405ca740` pass the identity orientation and flag 0, whatever the caller's pose): the item's position and orientation are **set again there** by its record type (`+0x13c`), the dropper's orientation is not used. The position is raised 25, a ray goes down 99 (`FUN_1409b6a90`) and the hit height is the ground; no hit uses the terrain height (`FUN_1409b1f80`), else the unraised point. The up-to-ground-normal turn `Q` is `Vector3.UnitY.getRotationTo(normal)` (no yaw).

| Record type | Orientation | Height above the ground |
|---|---|---|
| WEAPON (2) | **planted**: the mesh turned about its own Z by `U(0.9, 1.1)` x pi (its +Y, the blade end, then points down, at most 18 degrees off vertical), then by `U(0, 2 pi)` about Y; the ground normal is not used | origin raised `U(0.5, 0.7)` x the mesh bounds' Y size |
| ARMOUR (3), CONTAINER (46) | a quarter turn about -X (mesh Z up), then `Q` | half the bounds' Z size |
| any other | `Q` | 0 |

`U(a, b)` is `FUN_1409b1c80`, a uniform random float. Their body is static (the 4th argument of the body builder is `+0x1da == 0`), a weapon's from its `physics file` `.xml` when it names one, else a box of the mesh bounds; the weapon's ray mask leaves out groups 28 to 31 (`0x7f9e04`), the others' includes them (`0xf07f9e04`). Severed limbs set `+0x1d9` and `+0x1da` and keep the bone's pose with a dynamic body ([collision](../formats/collision.md#item-physics)). Why a weapon sticks in the ground (**Verified**, probe over the base game's records and their meshes): weapon meshes run along +Y with the grip near the origin (e.g. Mercenary Club Y -2.5 to 8.6, Polearm -5.9 to 14.8), so the turned mesh's blade end lies about 0.7 to 0.8 of its length below the origin, which the raise of 0.5 to 0.7 leaves 0 to 0.3 of the length below the ground; 283 of 309 ITEM meshes are thinnest in Y with the origin on their base, 120 of 142 ARMOUR and 14 of 16 CONTAINER meshes thinnest in Z.
The placement writes the item's own position `+0x48` and orientation `+0xb0`, which the save writes. A loaded item keeps them: the zone load
`FUN_14036f950` puts each `1-itemlist` item in the world through vfunc `+0x228` with the pose-kept flag 1 (`FUN_14075d9b0` -> `FUN_14075d660`
sets `+0x1d9`), so it is not placed again (**Verified**, decompile).
Meitou: `GroundItemSync.PlacedPose` (a limb keeps `GroundItemSync.LaidFlat`, engine choice); the random draws come from the item's id. A save
writes a drop where it is drawn (`GroundItemSave.PoseOf`). A loaded WEAPON, ARMOUR or CONTAINER turned about Y only, a pose the placement never
leaves, is placed again as a drop (`GroundItems.Load`).

## Ground items and zone unload

**Verified** (decompile of `ZoneMapContent::deactivate` `FUN_1409fe980`, its item list writer `FUN_14036b850`, the placement step `FUN_14075e5d0`, Item
slot 68 of the `Item` and `SeveredLimbItem` vftables, and the setter `FUN_140336d10`): a zone that unloads writes its loose items to the zone file and
then destroys every one of them. Only items whose `persist` handle (item `+0x198`, type `+0x1a0`) is not null are written (the full save,
`FUN_14036e450`, writes them all), so every other item is gone for good. An item held by a building's item slot (`+0x188`) is neither written nor
destroyed here.

The handle is set when an item is put in the world, by its record's int `persistent`:
- 3: the item's own handle (saved as `persistant` true);
- 1: its own while it lies in a building (`insideBuilding` set), else null;
- 2: its own while a town (not a nest; `FUN_140928890` answering a `Town`, player towns too) holds its position, else null;
- any other value leaves the handle as it is: null for a drop. A handle naming another object (a nest's or town's debris and loot) is never changed.

The merged base-game data has the key only on ITEM records: 307 with 0, the two rugs with 1. So a drop or severed limb vanishes when its zone
unloads, wherever it lies, and a save's item does once its zone is loaded and unloaded again. Meitou: `GroundItemUnload` weighs each item once its
zone is loaded and takes those not kept off the ground when their zone is no longer requested; slot and camp items stay.

## Theft and witnesses

**Observed** pending crime stores code, victim faction/handle, timer and booked state. Own/lawless
factions and police/prisoner exemptions gate creation. Loot permission for downed targets checks
slave/prisoner/bounty/bandit/police/diplomat/own-property branches, not just consciousness.
**Verified** transfer callsites disagree: right-click conscious→Theft3, unpermitted down→Looting10;
drag-drop unpermitted down-character→Theft3, other source→Looting10. Ordinary loot UI path unknown.
Ground pickup can raise Theft inside another faction's building, and taking from another faction's container does (Theft by right-click, Looting by drag).

**Verified** (decompile of the right click `FUN_140713d20`, the drag `FUN_140715560` and the give `FUN_140712490`): the three set the crime and roll
only when the source window has an owner character (`InventoryGUI` slot 15, `FUN_14070cfe0` -> `FUN_14070cef0`), and book it against that
character's faction with it as the victim (the setter `FUN_140852c80` gets its handle), none when it is the player's (faction `+0x250`,
`FUN_1407916d0`). The owner character is the window's character; a CONTAINER's character parent (`+0x230`); for a BUILDING, Building slot 59
(`isIndoors`, `FUN_140547530`: the null handle for a door or unless the record is `is interior furniture`, [lights](../formats/lights.md)) gives the
building it stands in: its `isInsideBuilding` hand (`+0x80`), else its interior layout's building; a building of no layout with a null hand has
none (Building slot 122 returns 0 for every class but doors). That building's resident squad (`+0xD0`, a CHARACTER or PLATOON hand; its active
platoon `+0x1d8`; [whose](factions-squads-towns.md#whose-template-a-home-carries)) gives its effective leader (`FUN_140792b90`,
[squad leader](factions-squads-towns.md#squad-leader)), which keeps the member it falls back on as the backup. So a take out of a building that is no interior furniture (the wells, the outdoor farms, mines, refineries
and wind generators: `is interior furniture` False in gamedata.base; the indoor farms, rain collectors and generators are True), out of interior
furniture standing outdoors or out of furniture in a building nobody lives in is never a crime and has no roll; `isStealing` alone still marks the
item when the building it stands in has residents ([stolen ownership](#stolen-ownership)). A building window's codes: the right click sets Theft 3 unless the owner character is down, when the loot permission decides
(`FUN_140793940`, which allows any subject that is no character, so no crime, but the roll follows); the drag sets Looting 10 (its downed-owner
branch needs a character subject, vfunc `0x20` = 1); the give Theft 3. The roll's object is the window's subject (right click: the GUI's `+0x50`;
drag: slot 16 `FUN_14070d010`), but the give passes the owner character, so a give out of a building's window rolls as a take out of that
character (the pickpocket chance below) and a caught thief's Theft is against it; out of the right click and the drag a caught Theft has the
window's building as its victim, which the witness function (`FUN_140854d10`, resolving only a CHARACTER or type 0x5b victim) reads as none. The window's "Stealing chance:" (`FUN_140712920`) asks only the
subject's faction (not the player's) and `isStealing`, so it is shown with no owner character too.
Meitou (`CrimeSystem.PendSteal`, `OwnerCharacter`, #808): the same rule, the building it stands in being an interior piece's house or a town
building's `isInsideBuilding` parent (`TownBuilding.InsideOf`). The resident squad is the squad living there of the template the building carries
(the handle and the template are written together), the last made when several are, none when none is; it alone gives the owner character
(`PopulationSystem.EffectiveLeader`, its `Squad.Backup` kept) and the watcher. A caught Theft names the holder in `PendingCrime.VictimHolder`. **Observed**
(scratch harness, `PendSteal` on the #808 save): a Rebirth bar's barrels book against its Barman, not its guard housemates; a Hub bar the town's
faction owns books against its blackmarket residents' faction; an empty Hub house's chest, Rebirth's wells and farms and Farming Village's
outdoor Biofuel Distillery (interior furniture) book nothing.
`WorldSnapshot.TheftContainers` publishes the containers whose take by the player's faction passes these gates (`CrimeSystem.TakeIsTheft`; display only, for mods).

**Observed** steal roll (`FUN_140794810`, chance `FUN_1407944d0`; virtual names KenshiLib 1ce4a16): both inventory transfers above and the give
set their pending crime, then roll; caught refuses the move. **Verified** (`FUN_140713d20` decompile): the right click asks the taker's
inventory for room (`Inventory` slot 4 `FUN_14074afa0`), else its backpack, after setting the crime and before the roll (`Character` slot 83);
no room refuses the take with no roll and so no thievery XP. The give (`FUN_140712490`) rolls before its room test.
Character owner (Loot, 26, on a sleeper in a bed, a playing-dead or a caged
character, never a ground sleeper: the menu tests special state `+0x2f8` != 0, `FUN_1407a6bc0`, **Observed**; [ui-input](ui-input.md#context-menu-verbs)): the owner watches, p = 1.1 x thievery/100, an equipped item (`Item::isEquipped` +0x129)
x0.75, x0.75 again when it is armour (`isArmour`); the drag passes no item. Container: the container's parent building (`isFurnitureOf` -> its
building) must have a resident squad (`Building::residentSquad` +0xD0, a CHARACTER or PLATOON hand), else no watcher; the watcher is the nearest
to the thief of that platoon's active members (`Platoon::activePlatoon` +0x1D8) not down and posture < 3, those on the thief's floor (`getFloor`)
first (`FUN_140792ce0`); t = lerp(0.5, 1, clamp(d/200)), d watcher to container; when the
watcher's `isIndoors` building differs from the container's (`hand::operator!=`), t x0.5 and, if that building has no open door
(`Building::hasAnOpenDoor`), the steal always succeeds; p = 0.3 + 1.95 x thievery/100 x t; posture-3 watcher x2, another floor x1.5.
The floors are each object's `getFloor` (vtable `+0x60`, the RootObject's `floorNum` `+0xA4`): **Verified** with the Kenshi harness on the #796
save, Rebirth's raised barrels read floor 1, the guards below floor 0, and a thief on the deck beside the barrels floor 1 while `_isOnARoof`
(`+0xD5`) is set; the roof flag is only set for a character whose `isIndoors` building is set (`FUN_1405d00b0`). Each movement step
sets the floor from the surface under the character, roof or not (`FUN_1405c7c30`: `setFloor(CharMovement::getCurrentFloor())`, no roof test):
that thief loaded with no saved `floor` key (read by `FUN_140626f50`; the original's saves write one per character) and read 1 on the roof. No watcher, or one unconscious, dead, carried or imprisoned (or a down thief): p = 1, the
pending crime (set only with an owner character, above) stays. Caught (`rand > p`): a watcher in bed says event 47 instead half the time (`rand > 0.5`); else it stands up, says event 8, the
thief gets Theft timer 30 against the owner's faction and the watcher's squad a long-term STOLE_FROM_ME tag (4, `FUN_140673a20`); no faction
relation event (none of the slot-5 callers in [factions 3.5](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile) is a theft
or loot path). Thievery XP 2 x 20, caught 2 x 80, none when p >= 0.98, the thief is imprisoned or its `+0x180` is 10 or more after the roll.
`+0x180` is the pending crime's timer (ledger at `+0xF0`, timer `+0x90`, the setter `FUN_140852e10(this + 0xF0, ...)`), so a caught thief
(Theft, 30) gets none unless the setter refused. A playing-dead owner (posture 3) is down for the codes (`isDown`) but not for the roll
(only `+0x5b9`, dead, carried, imprisoned skip it), and a caught one stands up.
The draw (`FUN_1409b1c10`, `rand()`, **Verified** decompile) is fresh for each roll, so a retry is a new chance; Meitou keys it on the tick
and a count of the theft rolls drawn (`CrimeSystem.DrawCounter`, shared with the fence roll), since the paused interface's commands all run on
one tick.
Meitou uses `CharacterFacts.Down` for the owner in `TakeCode` and the thief in both roll chances: being carried counts even while conscious.
**Verified** by `CrimeTests` (carried civilian / bandit, right click / drag / give) and `TheftContainersTests` (carried / knocked-out thief,
container / character, pending crime preserved without a caught result).

What a caught thief meets is the watcher's event-8 dialogue, not the roll. **Verified** (`meitou-tools record` / `probe talk` on the base load
order): the skeletons' root `Steal from skeleton` (41882-Dialogue.mod, monologue, `repetition limit` 6 = 0.33 h, global per line) needs the thief
not of an animals-only squad, not in combat, not running, not knocked out and in talking range (same floor, 260); its line "Thief." runs DA 6 and
DA 33. So a thief caught again within 0.33 h of the last "Thief.", or out of those conditions, is told nothing and not attacked. A crawling thief
(a leg down or a stump) is talked to but not fought: DA 6's Assault row ends on state 7 `isTargetDown`, true for a crawler, and the chooser leaves
crippled candidates out ([combat](combat.md#crippled-flag)), so the watcher only runs to it (DA 33's order 67) and stands (**Observed** with a
probe on #2121's save: the same watcher fights the thief once its leg is restored; **Verified** in the original 1.0.65 with the kh harness on that
save, in Black Desert City: a crawling thief (right leg a stump) putting an item into a Skeleton-owned container and taking it out again was caught, its
watcher said "Thieves deserve no mercy." (a variant of the line) and the town raised an alarm, but no one took Assault (goal 101) or attacked, and the
watchers went back to Static guard; a healthy thief doing the same was attacked at once by the watchers (goal 101 Assault, knocked out in seconds)).

Witnesses must be eligible and care about victim for theft/fencing/looting/kidnapping;
assault/murder have separate branches. Ordinary witness reacts; only police-like witness with
faction+0x40 books bounty. Kind7 is a squad-level suspect tag, not a faction relation event.
Friendly/hostile/slave-owner/lawless/bandit faction gates matter. Carrying past witnesses has
its own victim/captor ownership checks.

Meitou: the open loot body's limbs window uses the looter, or the character the inventory window shows, for drag and right-click transfers.
Taking a fitted prosthetic leaves a stump and keeps its damage, wear and stun on the item; a refused right-click move leaves it fitted.

## Stolen ownership

**Observed** item+0x140=from-owner, +0x160=current holder. Backpack uses its owning character's
faction. Same faction/lawless holder (faction `fundamental type` 8 or `not real`) is not stolen (**Verified**, `FUN_14079e550`; it is tested before the state checks, whatever the strictness). Both factions are asked of the owners at that moment, so
the goods taken from someone stop being stolen for the squad once that character joins it (**Verified**, the same routine; Meitou `StolenMark.Faction`, `GroundItem.OwnedBy`); strict1 can use set/nonmatching original-owner
handle even if unresolved, strict0 also requires resolution. Dropping ownerless items can set
dropper as owner. The save's `ownedby` is item+0x140 (**Observed**, `Item` vfunc 75/76); preserve handles, not a boolean only. A mark naming only a faction (a loose item of a building
nobody lives in) or a robbed character the save does not hold has no handle; Meitou keeps the faction in `meitou stolen from` ([save.md](../formats/save.md#zone-files)). On load a storage's, machine's or container's saved items are marked for that holder as a character's carried ones are: the player's machines at once, a town machine or container when its building registers (`SaveLoader`, `HookTownMachines`, `HookContainerOwners`); an untouched one is still not written back. While the robbed character is not in the world, the item keeps its handle only as long as its mark is that character's (`ItemInstance.OwnerReplaced`), so a mark a storage cleared stays cleared. A loose item with no mark whose `ownedby` names a character is that character's faction's (`GroundItem.Owner`).

A take from the inventory window (right click `RClickAutoTrade` `FUN_140713d20`, drag `FUN_140715560`) books its Theft/Looting, rolls
`ImStealingDoYouNotice` and marks an ownerless item (`Item::notifyTheftFrom`, vfunc 0x348: owner = the source, unless the source window is the
player's) only when `InventoryGUI::isStealing(source window, other window)` (`FUN_140711740`, **Verified**) holds. It is false when:

- both windows are the player's (a per-window byte, copied to child windows by `ForgottenGUI::toggleInventory`; meaning **Observed**);
- the source character is an animal (`isAnimal`, vfunc 0x248) without a backpack on (`Character::hasABackpackOn` `FUN_1405cb320`), unless the
  window is the one open on a CONTAINER: a carcass (cleansers included) is never stolen from, a pack beast's load is;
- the source owner's faction is `not real` (+0x1d0), e.g. Wildlife;
- source and other window are the same;
- the source owner is a BUILDING whose `building category` is exactly `CAMPING` (Camp Bed, Campfire, tents);
- the two windows trade for money (`isTradingForMoney`).

The mark does not ask `isItOkForMeToLoot` (that only picks the crime), so a bandit's or bounty holder's gear is stolen from its faction too.
The hand `notifyTheftFrom` writes (`FUN_140792780`, `FUN_140792680`, **Verified** by decompile and disassembly): a character source's own hand, so each robbed
body gives its own owner; for a BUILDING source a hand kept on the building (`+0xd0`, of the building it is mounted on or inside when it has one,
`FUN_1400d5fa0`), the null hand when that one's type is 0; a `ShopTraderClass` (0x5b) hand gives the null hand. With a null hand the item stays ownerless
(`FUN_140792800` writes only onto an ownerless item): goods out of a building nobody lives in are not stolen and no shop asks to fence them
(**Observed**, plain game: a town mine's ore has no fencing chance). Meitou: `CrimeSystem.GoodsMark` (the resident squad's leader, whatever its faction; none without residents). **Verified** (harness, 1.0.65, Stack): the building's hand names a character (item `+0x148` type 1 after
the take): a clothes shop's goods read "Stolen from: Clothing trader holy", a home's chest "Stolen from: Holy Citizen", a knocked-out guard's kit
"Stolen from: Holy Sentinel"; the player's own clean item put into such a container shows no owner there and is marked the same way when taken back.
How the marks stack: [stack test](ui-screens.md#6-inventory-trade-dialogue-build). Meitou's mark (`StolenMark.Of`) names the robbed character by its
state, which it keeps while its squad is out of the world and comes back under a new id, so goods taken from the same shopkeeper before and after
the town unloads still stack (#2037), and a save writes the owner's handle even while its squad is away.
Right click and drag mark only an item with no owner yet; a give to a portrait (`FUN_140712490`) calls `notifyTheftFrom` whatever the owner (**Verified** call sites).
`isStealing` also holds for a move out of the player's window into another faction's (a container, #851); the crime and roll are skipped for a source of
the player's faction (`FUN_1407916d0`), an ownerless item stays unmarked, and a marked one put into the window of its from-owner, or of an owner of the
from-owner's faction, loses its mark (owner set to the null handle, vfunc 0x2b0; **Observed**, both paths). Meitou: `HeldItemTheft.PutMark`, for a container or storage machine whose
owner is the mark's faction (the drag through `MarkFor`, the right click in `ProductionSystem.PutInGrid`), before the units stack; units left behind keep the mark.
A drag out of a window not the player's into a container or storage machine (another faction's or the player's) marks an ownerless item from the source's owner and leaves a marked one
as it is, whatever its owner (**Observed**, `FUN_140715560`: the mark needs the source window not the player's, the clearing the player's); Meitou
`HeldItemTheft.MarkFor` / `TheftMark`.
An item added to the inventory of a player-faction building the original makes a `ProductionBuilding` (its vfunc 0x2f8 cast non-null: functions 1, 2, 4,
10, 14, 26, so a resource storage such as the Weapon Cabinet, a crafting bench or a furnace, not a function 13 general storage) loses its mark, whoever
puts it in: the section auto-add `FUN_14074c8b0` and a drag's drop `FUN_140715560` set the null owner (**Verified**, decompile; the classes from the
factory `FUN_14057cc70` and the vtables). Meitou: `HeldItemTheft.ClearsMarks` (drag, right click `StoreMark`, a hauler's `Deposit`), #2066, in clans for the building of any human faction, so a load put into an ally's storage joins the stack there.
The two manual transfers use the issuing seat's faction; hauling uses the character's human faction, even without a connected seat.

Meitou: `CrimeSystem.IsStealing` (character and container overloads) gates `Pickpocket`, `Steal` and the marks (`MarksTheft`, container takes);
the player's-windows and trade terms are the callers' own-faction tests and the separate trade window.

### Character fields used here

Offsets on the `Character` object; all **Observed** unless the row says otherwise. The names are ours.

| Offset | Meaning | Evidence |
| --- | --- | --- |
| `+0x348` byte | carries someone (`isCarrying`) | set by the attach `FUN_1405cff90`, cleared by the unlink `FUN_1405ce1e0`, read by the carried-weight function `FUN_1405c89d0`: **Verified**, three functions agree |
| `+0x3d4` byte | is being carried | set by `FUN_1405ced90` (the body's side of the attach), cleared by `FUN_1405ce1e0` / `FUN_1405ccba0`; makes "ragdolled or carried" (`FUN_1407d1440`) true: **Verified** |
| `+0x380` handle (type `+0x388`, ids `+0x38c..+0x398`) | the carry partner: the body for the carrier, the carrier for the body | written on both sides by `FUN_1405cff90` / `FUN_1405ced90`, reset to the null handle (type 0xb) by the unlinks: **Verified** |
| `+0x378` byte | carry side, 0 right shoulder, 1 left | picks the bone `Bip01 R UpperArm` or `Bip01 L UpperArm` in `FUN_1405ced90` |
| `+0x350` string | side suffix of the lift clip name (`shoulder lift left` / `right`) | `Task_LiftSomething` slots 1 to 3 |
| `+0x2e0` | the RACE object; RACE `carriable` is its byte `+0x7a` | the RACE loader `FUN_14042efa0` stores it there and the lift task reads it: **Verified** |
| `+0x2e8` | the inventory | `FUN_1405c89d0` |
| `+0x2f8` int | special state: 0 normal, 1 in a bed (bed handle at `+0x300`, type `+0x308`), 2 imprisoned (cage or restraint) | `FUN_14032e2f0` sets and clears 1; the attach clears it and releases a restraint (`uses_restrains_movement_unique` `FUN_140330600`) when it was 2 |
| `+0x650` -> `+0x318` | the medical object; its byte `+0x165` = right arm usable, `+0x166` = left arm usable | section 1.2 |
| `+0x5bc` byte | dead | set by the death function `FUN_1407a6200` ("{1} is dead.", "{1} has died from blood loss.") |
| `+0x5b9` byte | unconscious (inferred) | no writer found; every reader pairs it with dead as "cannot act" (`FUN_1407944d0`, `FUN_140997c70`, `FUN_1408cdf50`, `isReadyForAction` `FUN_140998550`) |
| vtable slot 6 (`+0x30`), `CharacterAnimal::vfunc_6` `FUN_1405c9e10` | `isDown`: dead, `+0x5b9`, ragdolled or carried, or posture (slot 109, `+0xe0`, [ragdolls](ragdolls.md#forced-crawl): 3 playing dead, 4 KO) of 3 or more | Meitou: the stealth KO's `CarrySystem.CanBeSwungAt` (dead or unconscious, carried) |

### 3.2 Goals and their target finders

TaskData (`FUN_140319a60`) holds a **target finder** at `+0x160` and the player job pair at `+0xc` / `+0x10` (the job type and its companion,
[row fields](ai-tasks.md); finders resolved from the thunks in the exe's bytes, **Observed**):

| Goal | Desire | Finder | Follow-up |
| --- | --- | --- | --- |
| `FIND_AND_RESCUE` 105 | `140599480` (exe bytes): 0 if CharStats `+0x12b` is set or the character carries, else 1 | `FUN_1408cd550` | - |
| `FIND_AND_RESCUE_IF_THERES_BEDS` 148 | `FUN_1405994c0`: 0 if CharStats `+0x12b` (Hold) or carrying, else the bed search `FUN_1408cfe00(..., 1)` (Meitou `CarrySystem.MayRescue`: all three, the bed one as `FindBed` for the rescuer, also for the one-shot Rescue order, which says "No free bed to take anyone to." over the rescuer when the search finds none, engine choice, the original is silent; given without Shift it ends the rest of a rescuer lying in a bed, which gets up for it, a body to rescue or not, `CarrySystem.EndRest`, #2526; a body already in a bed is not lifted again; anyone whose goal lists weigh 148 weighs it as an engine goal, plan `[1, 68, 148]`, and lifts the finder's body as row 148 once it chose the goal, `RescueGoals`) | `FUN_1408cd550` | job 148 + companion **106** `FIND_BED_AND_PUT_IN` (the Rescue button's pair). The goal's effect is state 48 (carrying its target, **Verified** `FUN_140319a60`), so it ends with the body lifted; the only base package listing 148, worker fighter indie resident, lists 106 too (weight 1.1), which lays it in a bed; with no bed the body stays on the shoulder (no goal of that package puts it down, **Verified** base data) |
| `FIND_AND_RESCUE_LEADER` 142 | - | `FUN_140598540`: the squad leader (`platoon +0xa0`) when it is not the character itself and not dead, at any distance (**Verified**; Meitou: goal 142 is an engine goal (`RescueGoals`, plan `[1, 68, 142]`, list B 101; only the packages that list it: raid retreat, Go home everybody, ex slave, Retreat and refresh, campaign victory occupy town, addon wandering slaver base): its start lifts the leader as row 142, no range; the goal is not wanted by a member not able to lift at all (no usable left arm, or the row not in its repertoire; a fight or a crouch only delays the lift), a walk whose leader died ends, and one no path reaches is a lost walk (20 s ignore, replan; the plan step `FUN_14050d970`, **Verified**; the finder reads no ignore map, so the same leader is taken again), as for 148; an engine cap: only a knocked-out leader the lift can take, the original also counts a crippled or crawling one). The desire is 0 while carrying, so in the original a goal of the same tier with `!47` in list B (36 Patrolling town at desire 0.25) puts the leader down again (`[69, 36]`) and 142 lifts it afresh, without end: base data `Normal Raid Retreat [passive]` lists both, and mods add 142 to packages with 36. Meitou, engine choice (#3605, `TierRungs.KeepsBody`, Fixes option **Guards stop passing bodies**): a goal ranking below 142 (tier, then score with the 1.25 of the current goal) whose plan begins with 69 plans nothing while the carried body is the squad's leader, still down, so the member holds the leader until 106 finds a bed, 169 puts it down awake, or a higher goal needs the hands | - |
| `FIND_BED_AND_PUT_IN` 106 | `FUN_1405a0d50`: 2 while carrying a body the carrier regards as friendly, whose slot `0x248` is null, that (for a police carrier, `FUN_140599600`) has no bounty with the carrier's faction, whose faction is not hostile to the carrier's (`FUN_1406b26d0`) and that the carrier's squad memory holds no grudge tag on (`FUN_140599390`: long-term tags 1, 4, 5, 7-10, short-term 1, 2, 4, 5, 7; **Verified**, Meitou `BedSystem.WantsToPutIn`); else 0. The function itself tests neither death nor power (**Verified**, decompile of `FUN_1405a0d50`: it reads only the above). Its friendly test, Character vfunc `0x3f0` (`FUN_1407923d0`, the same thunk `0x140016892` at slot 126 of the `Character`, `CharacterHuman` and `CharacterAnimal` vtables, **Observed** from the RTTI vtables), returns true at once for a body of the carrier's own faction; for another faction it reads the squad memory tags (`FUN_140678960`, `FUN_140599590`) and the faction relation (`FUN_1406b27b0`, ally at or above `DAT_141683170`); none of these four functions tests death in its own code (**Verified** by decompile). So by these tests 106 wants a dead comrade as much as a living one. Row 99 Put in bed, its plan's step, has no `isCarriedDudeDead` in list B (row table, [ai-tasks](ai-tasks.md)). Its finder's place test tests no power (**Observed**, [locks](locks.md#beds)). Meitou: an NPC carrier weighs it with all its other goals in the one chooser (`TownGoals`, `BedSystem.PutInDesire`; a corpse lifted for the disposal is weighed again with it on the shoulder, so a friendly one may be laid in a bed, as the decompiled desire allows) and walks the body to the bed its finder gives, where it is laid in as by the player's put-in (`BedSystem.PutIn`) | the bed search `FUN_1408cfe00` (its registration stores it at +0x160, **Verified** `FUN_140319a60`; [locks](locks.md#beds)) | - |
| `CARRY_WOUNDED_SLAVES` 168 | the rescue desire of 105 (registration `FUN_140319a60` gives 105, 138 and 168 the same function pointer; **Observed**: 0 on Hold or carrying; Meitou: Hold only, `CaptiveSystem.TryStartSlaveWork`) | `FUN_1408cdf50` | - |
| `FIND_AND_KIDNAP` 132 | - | `FUN_1408cd5c0` (the character finder below, masks 0x4008 / 0x811, beds allowed) | - |
| `FIND_A_DEAD_GUY` 138 / 230 | - | `FUN_1408cfb00` / `FUN_1408ce170` (the nearest dead, ragdolled, uncarried body; `carriable` when asked) | - |
| `LOOT_THE_DEAD` 177 | AI slot 62 `FUN_140597ae0`: 1, 0 while character vfunc `0x368` (posture not 0) | `FUN_14099e680` (`FUN_14099ae10(ai, 0)`, [NPC looting](#33-npc-looting)): factor 1.0 (`DAT_14167c308`) with the body as target, else 0 (**Verified**) | - |
| `LOOT_FOOD_AND_STUFF` 131, `AQUIRE_FOOD_AT_HOMEBASE` 243 | - | `FUN_1408cb650`: a building, `BuildingFinder_LootFoodAndStuff` over a town (from the AI's +0xf0, else +0x18 → +0x88; no characters): buildings with an inventory holding food (filter partly read, **Observed**) | 243's effect `gotAFoodItem` comes from 244 `Task_grabOneFood`, which takes one food item of the building's inventory |
| `LOOT_STOLEN_GOODS` 212 | - | `FUN_1408cf6a0` (calls the stolen predicate) | - |
| `PICKUP_INTRUDERS` 223 / 273 | - | `FUN_14099c110` / `FUN_14099c250` | - |

**Character finder** (`FUN_1408cd2d0(task, out, include, exclude, allowBed)`, **Verified** by decompile; rescue 105/148 call it with masks 1 / 0x4010 and `allowBed` 0,
kidnap 132 with 0x4008 / 0x811 and `allowBed` 1): walks the owner's sensed list, keeping entries whose category word has a bit of `include` and none of `exclude`
(bit 0 = SENSE_ALLY = not the owner's enemy and slot 126 `FUN_1407923d0` friendly, bit 3 down, bit 4 dead, bit 11 robot race, bit 14 crawling; so kidnap never takes a skeleton, [sense tags](perception.md#sense-tags-who-is-an-enemy)); the nearest (squared XZ distance) passing all of these wins: the target is down (ragdolled or carried, `FUN_1407d1440`, or the byte
`+0x5b8`) or, only when `allowBed`, in a bed (`+0x2f8 == 1`); not carried (`+0x3d4`), not dead, special state 0 (not caged; bed 1 when allowed), not an animal
(slot `0x248` is `asAnimal`), and not worked by a squad mate (`FUN_1402690e0`, `Blackboard::howManyGuysWorkingOnThisSubTarget`: the squad blackboard's entries whose worker is neither the asker nor the target and whose sub-target is the target; **Verified**, a count every finder tests, not a give-up list). Rescue (`include` 1) also requires
the target to share the owner's faction (vfunc `0x58`), tested only when the global `+0x112` (Rescue Allies, [squad AI options](ai-tasks.md#squad-ai-options)) is clear **and** the owner's
faction has `+0x250` set (the player's; **Verified** `FUN_1408cd2d0`). An NPC rescuer is never faction-tested: it takes any sensed ALLY body, allied factions included. Rescue (`allowBed` 0)
therefore skips bed and cage occupants and animals; there is no range limit (the bound is `DAT_14169bc38`, the largest float), the distance is to the place the entry was last sensed at (Meitou: `CarrySystem.FindRescue` reads the ALLY entries of the sense block, and every character in sight as well, since the block is capped); leader finder 142 (`FUN_140598540`) has neither test. Kidnap's `allowBed` 1 also takes sleepers out of beds. 132 is a
planner goal (A: 153 got a victim, B: not carrying, effect 48 carrying); 254 has no finder and no effect, its list B is 153 and 154. **Verified** (exe bytes and
decompile): 153 (`FUN_1405a3980`) holds when the put-in-cage desire of the carried body (`FUN_1405a1140`) is above 0, so only while carrying; 154 (`140598d00`, the carried hand's
`hand` slot 0 `FUN_1400cd100` asked with 0) holds while the carried hand is empty; 254's desire (`FUN_1405a1280`) and 132's (`FUN_14059a600`) are 0 while the character carries
(`+0x348`) or two squad mates do, else 132's is 1.0. So 254 plans only for an empty-handed member, as `[1, 68, 132, 254]` on 132's victim, and its plan never reaches 154's providers
112/281: it ends once the victim is on the shoulder, and the carrier's own goals 112 / 281 then find a cage (`FUN_1408d0770`) and 108 puts the carried one in (the candidate cages are
the current town's, else the faction's nearest, plus the home's: [economy 11.7](economy.md#117-arrest)). Of the base packages that list 254 (`gamedata_base.txt`), all list a cage goal too (112; 281 for `fish resident lab`) but
`Assault and kidnap` (Squad and Squad2 roles) and the campaign assault `Cannibal raid assault town`. `Assault and kidnap` never runs: its only referrer is a DIALOGUE_LINE's
`delivery AI package`, a field the exe does not read (the string is not in `kenshi_x64.exe`, ASCII or UTF-16; **Verified** by byte search). The assault's carriers
carry for at most 15 clock minutes: the package update moves the campaign to phase 2 at 3 carriers or 15 minutes after the first (`FUN_14028fdf0`), whose retreat
leader package `Cannibal Raid Retreat` lists 112 and 130, so they walk home and cage there (112's cage desire is 0 while the mission town is elsewhere; **Verified**,
`FUN_14028fdf0`, `FUN_1405a0f10`, `gamedata_base.txt`). 281 applies to **any** carried body, whoever lifted it: its desire `FUN_1405a1140` reads only the carry flag and the carried handle (no dead test) and 281 has no list B (**Verified**, `FUN_1405a1140`, `FUN_140319a60`). Meitou: any carrier with a full mind weighs its carried-body goals with all its others and acts the winner out (`AiSystem.Holds`, `TownGoals`), so whoever lifted the body cages it with 281 (or 112 for a living one) listed or throws it out with 274, whichever the chooser puts first (an animal's cage desire is 0); a kidnapper or arrester whose victim dies keeps it on the shoulder for that. `Status+0xe9` is the [kidnap victim flag](#the-kidnap-victim-flag); it is not part of target eligibility.

### 3.3 NPC looting

**Observed** (decompile of `FUN_14099ae10`, `FUN_14059a7b0`, `Task_Loot_AI` start `FUN_140355ad0` and update `FUN_14034d930`, the take `FUN_140342de0`; registrations in
`FUN_140319a60`). The goal that loots downed characters is **177** "Looting the dead": the data's goal "Looting corpses and food" (`5196-gamedata.base`, enum 177) in
"Patrol map (short range) LOOTING" and the Starving Bandits' packages that inherit it. 131 "Looting food" and 243 "Getting food" find buildings, not bodies. 177's effect is
`isSubjectInInventory` (3), provided by row 3 `PICKUP` "Collecting item" (`Task_Loot_AI`, B list `isItemLootable`, `isAtLocation`): the plan walks to the target, then loots it.

- **Finder** (`FUN_14099ae10(ai, animalsOnly)`; 177 passes 0). Two passes over the sensed list, each target within 100 units (Ogre squaredDistance, full 3D, <= 10000; **Verified**; Meitou `LootTarget` measures it in 3D), not carried (`+0x3d4`), Neither pass tests imprisoned (**Verified**, `FUN_14099ae10`; `FUN_140597030` is true for a caged occupant), so a downed prisoner in a cage is a target.
  reachable (both passes, **Verified**: `FUN_140597160` = DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS, [locks](locks.md): the gate codes match, either is -1, or the route between is open; and
  `FUN_140597030` = `AI::isDestinationAccessible`: true with no building around the body, when the looter is in it, or for a caged occupant; for a plain building (no parent) the
  looter may use (`CharacterHuman` slot `0x328` is always true) it needs `Building::hasAnOpenDoor` `FUN_1405499a0`: no doors, or one open, opening or broken; Meitou `CarrySystem.Reachable`), not in the squad's give-up list, and not short-term tagged 6 by the looter's squad
  (`FUN_140678960(c, target, 6)`, [squad memory](dialogue.md#squad-memory)); the first match wins (sensed-list order). Pass 1: mask 0x10 / 0 (read as the dead). Pass 2: masks 0x4008 / 0x11 (the kidnap finder's,
  read as other factions' downed) and also: the target's faction is not the player's (`FACTION +0x250`) unless the global **Bandits loot the player** (`142133598`) is set, and
  `shouldIScrewThisGuyOver(looter, target)` (`FUN_14059a7b0`), with no friendliness filter before it (**Verified**, `FUN_14099ae10`). Pass 1 has no faction test either (**Verified**): the dead of the looter's own faction are looted too (Meitou `CarrySystem.LootTarget`).
- **shouldIScrewThisGuyOver** (= dialogue condition 54, [dialogue](dialogue.md#conditions); **Verified**), in order (later lines override): true when either is of NPC class 8
  (Bandit; status `+0xdc`); false when both have the same class; true when the looter's personality (status `+0xd8`, not the class) is 2 traitorous; false when looter vfunc
  `0x3f0`(target, 1), "regards as friendly", holds; false when the personality is 1 honourable; true when the looter's status
  `+0xe0` (a slave's owner faction) is the target's faction; false when the looter's squad has a love tag on it (long & 0xc), true with a hate tag (& 0x2b0); true when the target is dead.
- **Start**: flags `animal` (target vfunc `0x248`), `notPlayerSide` (target's faction is not the player's, or the target is dead; cleared when looter vfunc `0x68` `+0x90` > 0), `foodOnly` (looter of NPC class 8, or its hunger floor, slot 0x348 ([free food](character-stats.md#free-food)), below 2.8), `wantsWeapon` (the looter has no weapon,
  `AI::hasWeapon`, and the target has one). A law-enforcement looter (`Character::isLawEnforcement` `FUN_140599600`: not of a bandit faction, and NPC class 1, or class 2 whose
  status `+0x88` is set and equals `Character::getOwnerships` `+0x30`; Meitou: `CrimeSystem.IsPoliceLike`) sets a confiscate flag (`+0x82`) and clears `notPlayerSide` and `foodOnly` instead, then skips the crime part (**Confiscation** below). An animal target posts
  "{1} is butchering {2} for meat!!" when the target's faction is the player's. The flags (task `+0x80..+0x84`) are written only here and only read by the update (**Verified**,
  `FUN_14034d930` has no write to them), so they hold for the whole task: a victim dying or a looter turning hungry mid-loot changes nothing. Meitou: `CharacterCold.LootFlags`
  (`LootStart`, set at the start, runtime only, hashed with the task; the senses `+0x90` clearing is not modelled).
- **Looting crime** (same start, every other looter; `BountyManager::setCrime` `FUN_140852c80`, **Observed**): code 10 Looting against the target's faction (victim the target)
  when the looter has any bounty (`getActualBounty(ledger, 0)` > 0) or is NPC class 8. Then with `notPlayerSide` or `foodOnly` the looter says event 33 LOOTING_EVERYTHING at the
  target and gets the same Looting unless `Character::isItOkForMeToLoot(looter, target, no item)` (vfunc `0x290`, `FUN_140793940`) allows it; else with `wantsWeapon` it says
  event 32 LOOTING_WEAPON_ONLY, and its Looting test sits behind `AI::hasWeapon(looter)`, which `wantsWeapon` rules out, so it never fires. The setter's own refusals apply
  (**Verified**, `FUN_140852c80`: a police-like culprit, one held in a cage (`+0x2f8` = 2), a victim of the culprit's own faction, for a culprit of status type 0 a victim of the faction it is seen as (`FUN_140852c20`: the uniform faction `+0x108` while the disguise level `+0x100` > 0.6 and the wanted timer `+0x110` is not above 0, else its own; the wrapper `FUN_140852e10` sets `+0x110` = 250 first, so its callers never meet this test), and a victim faction that is not real (`+0x1d0`) or of type 8; Meitou `CrimeSystem.SetPending`). **isItOkForMeToLoot** with no item: yes for a non-character, a slave or escaped slave (`isSlave` 1 / 2), the looter's
  own slave (`isMySlave`), a target with any bounty or of NPC class 8, a looter of NPC class 1, 2 or 5; otherwise no (the item branch, own-faction property, needs an item).
- **Update**: plays `medic` (start: `squat T`, `medic`); a timer adds the frame time. With neither `foodOnly` nor `notPlayerSide`, past 0.8 s: a `wantsWeapon` looter takes one
  weapon of the target's hip and back sections and is done. Otherwise the take comes past 8 s (an animal target: 20 s):
  1. Weapons (item type 2) of the target's inventory, when the looter has no weapon equipped (`Inventory::hasWeaponEquipped`) or the target is imprisoned; a weapon whose
     slot-type sections of the looter all hold something (none counts as all) is left, unless the looter is police or the target imprisoned; checked
     per weapon after each move (**Verified**, `FUN_140342de0` mode 2; Meitou: back and hip).
  2. Food: items of type 4 with `item function` 3, then 15, repeated until none moves; then the same from the target's worn backpack (function 3).
     A bag carried in the grid is not searched (**Observed**, player report 2026-11-15); Meitou fix "Bags in the inventory" (on by default,
     `World.BagSearchFix`) also takes the function 3 food of carried bags, and in step 3 their items.
  3. With `notPlayerSide` and not `foodOnly`: every item (type 4) and armour (type 3), and every item of the backpack. An armour piece with the uniform field set (`+0x1e8`) is skipped outright; one taken and not worn that lists `part coverage` replaces a worn non-uniform piece of its section whose level is lower or that lists no coverage (Armour `+0x2c8`, the size of the piece's coverage map, filled from `part coverage` by the loader `FUN_140898e90`), the old one going into the inventory (**Verified** `FUN_140342de0`:128-157; Meitou `CarrySystem.WearIfBetter`).
  An item goes into the looter's inventory, else its worn backpack, else back. Then the looter's squad tags the target short-term 6 (`FUN_1406744a0`) and the task ends.
- **Confiscation** (the update with the confiscate flag, **Observed**): an animal target waits the 20 s and gets the take above (weapons, food); otherwise past 0.8 s
  `Inventory::getAllStolenItems(target's inventory, includeUnknown 0)` (`FUN_140748bc0`: the inventory's whole item list, then its equipped weapons and armour, each passing
  `InventoryItemBase::isStolen(item, 0)`; the target's own inventory, `Character::getInventory` slot 44 = `+0x2e8`, so not its backpack's contents; Meitou fix "Bags in the inventory", `World.BagSearchFix`: also the stolen items inside the worn backpack and the bags carried in the grid) and each in turn:
  `removeItemDontDestroy_returnsItem(item, 1, true)` (Inventory slot 5: one unit split off a stack, the whole item when it is the last), `addItem` into the looter's
  inventory; a unit that does not fit goes back and ends the loop. Taken items get `Item::notifyTheftFrom(target)` (slot 106, `FUN_140792800`: calls slot `0x2b0` only when the
  item's owner handle `+0x140` is of type 11 NULL_ITEM, read as "no owner"; a stolen item has one, so nothing changes). Nothing found: the short-term tag 6; something found: no tag. It acts out goal 212 Confiscating goods ([ai-tasks](ai-tasks.md#arrest-and-prison-rows)) and goal 177 for a
  law-enforcement looter. Base data (**Verified**, probe): 212 is listed only by "addon- law enforcement" (and its "- no freeing prisoners" variant), inherited by the police,
  guard-town and police-station packages. Illegal (culture-listed) goods are not part of it: no confiscation of them was found.
- **Bandits loot the player** is the new-game option at block `+0x20`, saved as CAMERA bool `bl` (**Verified**: the reader `FUN_1403eef20` reads key `bl` into `+0x20`, the writer
  `FUN_140912f80` copies `+0x20` to `142133598`; the reader's default is 1, and `bl` is true in the owner's three readable original saves).

### 3.4 Foraging take (row 241)

**Verified** (decompile of `Task_Loot_ResourcesWeHaveStorageFor`, vtable `1416be550`: start `FUN_14034e140`, update `FUN_14034e2a0`, pick `FUN_140998950` over `FUN_14059acd0`). The task
is row 241 "Looting resources", the effect 148 (`LOOTED_STORABLE_ITEMS`) of goal 238 Foraging animals ([ai-tasks](ai-tasks.md#perma-jobs)). It does not take everything:
- **Start**: timer 0, plays `squat T`, `medic`; the target handle must be a character (type 1) or a squad (the 238 finder returns characters only), else the task fails.
- **Update**: plays `medic`; past **3.0 s** (`DAT_14168a254`) it takes once and ends. The pick (`FUN_140998950`): the first item of the target's inventory list, then of its backpack's, for which a
  storage of the looter's faction exists (`FUN_14059acd0`, the same test as the 238 finder: a function 2 one, never a function 13 store). Then, one unit at a time (`FUN_14074ab30` splits a unit off the first stack of that item
  kind in the target's **own** inventory list, not its backpack's; a death item leaving butchers the body), each goes to the looter's worn backpack if that inventory takes the kind
  (checked once, before the loop), else the looter's inventory; it stops when that place has no room for the kind or none is left. No crime, theft mark or money is touched in the update.
  Nothing storable: nothing moves and the task ends.
- Meitou (`CarrySystem.ForageTake`, `CharacterCold.Foraging` marks a loot begun by the job): the same, after the walk and 3 s at the body, with the medic clip; stacks of the kind in the body's
  inventory list (not the body's bag contents, not locked or unmovable sections). Engine stand-ins: the pick does not test free room of the storage; "the place takes the kind" is tried with a unit.

## Kidnapping

**Observed** (decompile; names KenshiLib 1ce4a16; literals **Verified**). Verb 246 (the pick-up verb on another faction's character that is
not standing: down, asleep, imprisoned, [ui-input](ui-input.md#context-menu-verbs)) runs `Task_Kidnapping`, a `Task_LiftSomething` whose
arrival (vfunc 1, `FUN_14034ffa0`) first rolls:
- The victim's squad tags the kidnapper TEMP ENEMY and the kidnapper gets a pending Kidnapping (code 15) against the victim's faction.
- **Chance** (`Character::getKidnappingChance` `FUN_140885600`, also the verb's column): 100 for a down victim (`isDown`: dead, out, ragdolled or carried, posture 3+) that is not getting up (+0x278; Meitou `GettingUpUntil`); else
  the stealth KO's formula ([combat](combat.md#stealth-knock-out)) with the victim's effective strength in place of its toughness and no
  sense terms. Roll uniform 0..100; taken when roll <= chance.
- **Taken**: a victim neither dead nor unconscious is knocked out for lerp(2, 300, kidnapper assassination x 0.01) s (raw stat); assassination
  XP 100 is given only in that case (**Verified**, `FUN_14034ffa0`: the same `+0x5b9`/`+0x5bc` test guards both; a hit on a down victim gives none); then the lift.
- **Failed**: the victim perceives the kidnapper (the kidnapper's status `+0x110` = 250, the recently-wanted marker); the alarm of the town it stands in is raised at the
  kidnapper (code 15, [town alarms](economy.md#town-alarms)); a sleeper (state 1) gets order 116 Getting out of bed; its squad tags the
  kidnapper TEMP ENEMY and long-term 1 (intruder) and says event 8 to it; assassination XP 300; the task ends; a sleeper wakes (state 0).
- **What the victim does** (**Verified**, `FUN_14034ffa0`): every victim gets the forced sense of the kidnapper (`FUN_140858f40`, seen). A sleeper gets order 116 through `FUN_1405d20d0` with
  its clear flag set (`FUN_1405074a0` empties the order queue and the second list, a replan follows), then `FUN_1405cb0a0` (the kidnapper onto its threats list AI `+0x78`, forced sense, TEMP ENEMY,
  an immediate update): no `Character::attackTarget` and no task push. The fight is the chooser's (**Observed**): no order can win, the queue is gone; an awake victim gets the forced sense and tags only.

### The kidnap victim flag

Status `+0xe9`, saved as `kidn` ([save](../formats/save.md)). **Verified** by decompile (every `+0xe9` access in the status range):
- **Set** only by `Task_Kidnapping` vfunc 2 (`FUN_1403552d0`), on the victim, when the roll was not failed (task `+0x80` clear, set by the failed
  branch of vfunc 1) and the target resolves and is not the kidnapper: the kidnapper gets the pending Kidnapping (code 15) against the victim's
  faction, the victim the flag, then the lift (`Task_LiftSomething` vfunc 2). So every 246 lift flags its victim, whoever the kidnapper is, before any cage.
- **An NPC kidnapping is no crime** (**Verified**): goal 254's step 132 needs state 48 carrying, whose only provider is 68 Lifting (`Task_LiftSomething`): 246 is
  registered not-a-provider (TaskData `+0x40` = 1, `FUN_140319a60`), and only the task factory `FUN_14032ebd0` builds `Task_Kidnapping` (`FUN_140334d70`). The code-15
  setters are `Task_Kidnapping`'s two slots, the witness function below and the put-down, the last two only for a load with the flag; so an NPC kidnapper's victim is
  never flagged and its carrier is booked for nothing, by the lift or by those who see it carry the victim off. Meitou: `KidnapSystem` books nothing for a downed
  victim; a sleeper it takes from a bed it lifts through the kidnap roll (`CarrySystem.BeginPickUp` with `kidnap`, engine choice), which books the Kidnapping
  but does not flag the victim. **Verified** in the original (Kenshi harness, 1.0.65, METARU in open desert: a Re_Dev "reaver patrol" spawned 200 from two
  player characters, its leader given `Cannibal Raid Retreat`, one character knocked out by blunt hits): the leader took 254 within a second, lifted the
  knocked-out character and walked off with it; the awake squad mate beside it never targeted the carrier (it fought only a Reaver that attacked it, #2057).
  Meitou fix (Fixes page `Kidnappers are fought`, on by default, `World.KidnapRescueFix`, `Kidnap.KidnapRescue`): a kidnapper (an NPC whose lists
  weigh 254) carrying off a player character is witnessed, as a crime's culprit by its victim, by every awake, free, non-Passive player character
  that senses it, refreshed each kidnap look; it stays on their threats list, counted in the 0.7 band, while it carries a living body of their
  faction, so Self preservation fights it. Arrest and rescue carriers are not included. **Observed** (headless, #2057's save, the carrier already
  holding the victim): the player's characters near it took Self preservation and knocked it out inside the base; without the fix it walked off.
- **Cleared** by the per-update `FUN_140852a30`: not carried (`+0x3d4` clear) and in a bed (`+0x2f8` = 1) while its status town (`+0x88`) is its
  home town (`FUN_1407956a0` `+0x30`); or carried by someone it regards as friendly (vfunc `0x3f0`) or loves (`FUN_140599590`), else it tags its
  carrier TEMP ENEMY (4) each update. Also by the separated-squad merge ([locks](locks.md#cages-and-beds)). Caging, release and escape do not touch it.
- **Read**: `Character` slot `0x350` (`FUN_140791d50`, the "Kidnapped" status line and the witnesses' test below): the flag only while carried, slave
  state 0, no bounty (`FUN_140854080` below 1) and NPC type (status `+0xdc`) not 8 (Bandit). The put-down (`FUN_1405ce1e0`): a flagged victim that does not regard
  its carrier as friendly tags it TEMP ENEMY, and when not unconscious (`+0x5b9`, `+0x5bc`) gives it a new pending Kidnapping (**Observed**:
  timer argument 10) and the forced sense. `MainBarGUI` `FUN_1407211b0` (the bounty panel's visibility, [ui-screens](ui-screens.md)) reads the bare flag.
- **Witnesses** (`FUN_1408549f0`, a looker seeing a carrier whose load passes slot `0x350`): nothing when the looker is the victim's enemy
  (vfunc `0x3e8`); a looker that does not regard the victim as friendly (`0x3f0`) acts only while the carrier's status town is set, the
  victim's faction is real and the victim has no bounty with the looker's faction. Then, for a carrier that is not down, no animal, and a real
  victim faction: the carrier's `+0x110` = 250 and a wrapper-set pending Kidnapping (timer 20, freed flag cleared).
  The same function has a **slave arm** for a body whose kidnap flag reads false and whose slave state (`FUN_1405c8aa0`) is 1 or 2 (**Verified**, decompile;
  **Observed**, Kenshi harness, 1.0.65, a Slave Traders slave lifted out of its opened cage at Sho-Battai and carried towards the Slaver Boss): a looker
  of the slave's owner faction (`FUN_14032e2a0`: chained, owner handle set, owner faction the looker's; no slave-state test) gives the carrier a wrapper-set
  pending code 7 (the "Committing Crime!" line) against the looker's own faction and hand, timer 20, so the looker is the crime's victim and its guards
  beat the carrier down, the sale of the body ([economy](economy.md#117-arrest), DA 40) untouched. Another faction's slave gives a pending Kidnapping against the slave's faction when the
  looker's faction is the player's or `anti slavery` (faction `+0x250` / `+8`), the looker regards the slave as friendly and, standing in a town, its
  faction is allied to that town's (`FUN_1406b2630`). In the harness the 3 s crime of the lift lapsed unwitnessed (code 0, timer below 0) and was set
  again at timer 20 as the carrier came into the slavers' sight; with no sale and no talk the guards beat it to unconsciousness all the same.
  Meitou: `CrimeSystem.MindCarried` (the player's carriers, as the kidnap arm), both arms; the own-slave test is `FirstAidSystem.OwnedChained`.
- No sentence, bail or escape rule reads it.

Meitou: `CharacterCold.KidnapVictim`, set by `CarrySystem.Kidnap` on a roll of order 246 (the player's) that took, kept up by `ArrestSystem.UpdateKidnapVictims` (the bed
test reads "its home town" as `InOwnTown`) and `PopulationSystem.RejoinSeparated`, read by `CarrySystem.LetKidnapVictimGo`, the status line and
the witnesses (`CharacterFacts.Kidnapped`, `CrimeSystem.MindsKidnapping`; a witness friendly to the carrier's faction is still skipped, engine
choice) and the bounty panel (`TooltipRuntime.ShowsBountyPanel`). Meitou's own
`CharacterCold.Kidnapped` ("held by a kidnapper: no sentence, no bail, leaving is no escape"; set when a 254 victim is caged in its kidnapper's faction's cage, `KidnapGoals.Caged`, and on
spawned cage prisoners, cleared with the hold) is a separate flag, saved as `meitou kidnapped`.

The kidnap itself in Meitou (`CarrySystem.Kidnap.cs`, `PickUpOrder.Kidnap`): as [Kidnapping](#kidnapping) describes; asleep is lying in a bed or resting with the sleep behaviour; the
perception mark is not modelled; `+0x110` is `CharacterCold.RecentlyWanted`. A woken sleeper gets no fight from the kidnap (**Verified**: `FUN_14034ffa0` pushes no attack order, it tags the
kidnapper TEMP_ENEMY and forces the sense, gives 116 and, under the same in-bed test, `FUN_1405cb0a0`: the kidnapper on the sleeper's threats list, no faction test); Meitou
`CarrySystem.Threaten`, and its chooser decides at the next tick ([decision step](../simulation.md#decision-step)). An awake victim is only forced-sensed and tagged.
The push raises the sleeper's immediate-threat flag at its next update and its sense pass clears the list before the chooser, so 32 is no candidate (its threats list is empty,
[Self preservation](ai-tasks.md#combat-goals)) and nothing answers the kidnapper (`SenseBlock.Pushed`, [stealth knock-out](combat.md#stealth-knock-out)).

- **Goal 169 PUT_DOWN_CARRIED_DUDE_IF_THEY_CAN_WALK** (desire `FUN_1405a0710`, **Verified** by decompile; registered with a `Task_Blank` row, B `!47`, whose plan is `Task_PutDownObject` 69, the only provider of `!47`; tier 3 in the data, listed by 9 base packages): desire 0 unless the character carries; then 1.0 when the carried body is not knocked out (`+0x5b9`), not dead (`+0x5bc`), not crippled (vfunc `0x360`, the crippled flag `+0x5b8`) and either chained (`+0x320`, state 134's byte) or not regarded by the carrier as an enemy (vfunc `0x3e8` `FUN_14079c950`), else 0. So a woken body is put down by an NPC carrier whose lists hold 169 unless it is an unchained enemy; the put-down task knocks a body that is no friend out again on the ground. Meitou: the goal of the one chooser (`Carrying/PutDownGoals.cs`, the chained / enemy part `CarrySystem.WakesIntoPutDown` with the faction part of `FUN_14079c950`), its plan `[69, 169]` with 69 the planner's put-down step; any other woken body rides on awake (`CharacterCold.CarriedAwake`) until a goal of the carrier's that needs empty hands puts it down. Only AI packages list 169 (**Verified**: every record's reference lists under the base game's load order searched for the AI_TASK of enum 169: the Squad or Leader lists of 9 packages, no race or faction), so a player's carrier (no package) keeps a body that comes round on its shoulder, awake, until the player puts it down (#1427). **Verified** in the original (Kenshi harness, 1.0.65: a five-member Tech Hunters squad spawned in the Great Desert and given "Retreat and refresh", whose lists read Squad 141, 106, 142, 128, 58, 143 and Leader 128, 106, 58, so 142 without 169; its leader knocked out by a blunt hit to the stomach, treated, lifted by a mate's 142 and carried off by 106; the squad then given "Military Assemble leader"): the leader came round on the shoulder (state Normal, no limb down) and was still carried 6.4 game hours later, the carrier on 141 the whole time. Meitou fix (Fixes page `Carried squad mates are put down`, on by default; `World.WokenCarryFix`, `PutDownGoals.OwnGoalOf`): an NPC carrier outside the player's faction whose lists weigh no 169 weighs one of its own (priority 3, weight 1, all hours, the same desire) while the body it carries is of its own squad, so a mate that comes round and can walk is put down under any package (a captive or a body of another squad rides on); off gives the original's. **Observed** (headless, a save of a raid waiting at a player town's gate with its leader awake on a squad mate under the pt1 package): put down within 60 ticks, the leader then announces and the assault starts (#1702).

### Escaped slaves lie low

The status object's `+0x8` is a double of game hours (day x 24 + hour), saved as the float `ssct`. The slave state setter stamps it with the world clock on any change to a state above 1.

A per-character status update lets a state above 1 run down from that stamp. With `elapsed` = now - `+0x8` in game hours:
- **elapsed below 0:** the state becomes 0 at once, with the owner kept.
- **State 3 and elapsed / 24 above 4.0:** the state becomes 0 and the owner is cleared.
- **State 2 and elapsed above 12.0:** the state becomes 3 and `+0x8` is stamped again.

These writes are direct, not through the setter. State 1 never takes this path. The status tooltip's "Time remaining:" counts down to these thresholds
([status rows](ui-screens.md)).

**Verified** by disassembly of a Kenshi 1.0.65 `kenshi_x64.exe`, sha256 `504b362c…cd3e`. In that build, the setter is `FUN_1405a3eb0`, the rule is `FUN_1405a44c0`, and its only caller is the vtable-reached `FUN_1405a4750`. Its constants are 24.0, 4.0 and 12.0. The other addresses in this file come from another build.

### A slave far from its owner escapes

The same update (1.0.68 `FUN_1405a4f50`, **Verified** by decompile) makes a slave (state 1) an escaped slave (2) through the setter when all of these hold:
- the status object's current town (`+0x88`, [below](#the-status-town)) is none, i.e. the slave is out of every town;
- its owner handle (character `+0x328`) names a character that resolves, and the squared distance between them is above 12 500 000 (`DAT_1416f016c`, about 3 536).

When the handle's character does not resolve, its platoon is looked up and the slave is measured to it the same way. A squad handle (0x5b) is resolved to its platoon.
**Observed** (1.0.68 `FUN_1405a4f50` and `FUN_1404fe6e0`): with neither found, the slave escapes unless the handle still names a registered object.
A null handle (type 11) fails that check, so an ownerless slave becomes escaped even inside town; only the resolved-owner distance branch checks the town.
A cage or a carry is not tested. Meitou measures a pending saved owner to its platoon's ground-plane position: the authoritative slave list,
else the `slaver` handle or job 187's target (**Verified**, `SlaveMasterLoadTests`, with an unloaded owner and in-town / nearby controls).
An unloaded master with no known position waits to resolve, and a slave whose Meitou save lost its owner
([save](../formats/save.md) "Slave state") waits to find one. A saved handle (or job 187's) whose platoon is not in the world, the owner's squad gone before the save,
names no registered object: it is dropped and the slave escapes (`CaptiveSystem.OwnerGone`; **Observed** on #1073's save, whose Reaver owner platoon was no longer saved).

A master squad that left the world is no longer kept by the next rule: 45 s on, the slave escapes ([below](#a-slave-whose-masters-are-beaten-escapes)).

Since the setter removes job 187 Obedient Slave, the slave then plans with its own lists. In the Rebirth hold (**Observed**, one slave), a slave sent to a workplace about 4 000 from its owner became an escaped slave and took its own 172 Getting in my cage, whose finder (`FUN_1408caaf0`) has no slave state test.

### A slave whose masters are beaten escapes

AI vfunc `0x30` (1.0.68 `FUN_1405a4ae0`, **Verified** by decompile; it takes the frame time and also counts down status `+0x110`) acts on a slave (state 1)
that is not held in a cage (Character `+0x2f8` not 2) and not down (vfunc `0x30`). Its owner platoon is the platoon (`+0x1d8`) of the character the owner handle
(`+0x330`) names (`FUN_1407928c0`: handle types 1 and 0x22 only; a cage's building handle gives none, but a caged slave is skipped first).
- **No owner platoon**: the first update stamps AI `+0x2f0` with the clock; a later one more than 45 s (`DAT_1416a1b84`) after the stamp makes it escaped
  alone. The clock is the wall-clock stopwatch (`FUN_14025b3b0` on `DAT_1421349b0` x 1e-6 s), so game speed does not scale it. The stamp is cleared only
  when an owner platoon is found, not by the escape.
- **An owner platoon not active** (`+0xf0` clear: `ActivePlatoon::destroyCharacters` `FUN_1404feed0` clears it, its update `FUN_1405003c0` sets it): nothing.
- **Every member beaten** (`FUN_140793160(platoon, 0)`: no member both not down and of posture 0, vfunc `0x368`; member type is not tested): escaped. The savior is
  the owner's defeater (Character `+0x2c0`, written only by the melee take-hit `FUN_1404394f0` when its victim ends knocked out or dead; the bolt hit
  `FUN_140439c90` does not write it), dropped when its faction is not real (`+0x1d0`) or the slave does not know it (`FUN_140855960` on its senses, flag 0).
  Event 54 SLAVE_ESCAPE_OPPORTUNITY_SAVIOR at the savior, else 55 SLAVE_ESCAPE_OPPORTUNITY_ALONE at nobody.
- **Otherwise**: nothing while the owner is not down. A downed owner whose platoon's effective leader (`FUN_140792b90`) is not down hands the slave to that
  member (the owner setter `FUN_14032e430`), nothing more. With neither, escaped alone (55).

Escaped means the setter with state 2 (`FUN_1405a4940`: status `+0x110` = 250, the hour stamp, job 187 removed by `FUN_14032e0d0`); the events go through the
cut-in sender `FUN_140685660` ([dialogue](dialogue.md)). The base lines (**Verified**, `re/gamedata_base.txt`): `Escape opportunity civ` (54) and
`Escape opp alone civ` (55), listed by the civilian, tough, military, ninja, noble, priest, Reaver, Valamon and Tengu's Vault Guard dialogue packages,
and Rebirth's `slave escape opportunity` / `... alone` (package `base slave`); lines of them ("I'm free!", "Run for it!") carry `AI contract` or `change AI`
`Escaping slave- run away solo` (signal 23,
inheriting `Escaping slave- base`, whose leader goals are Don't be unarmed, Protect squad, Looting corpses and food, Escape 202 and get out of cage - escape).

Meitou: `Kidnap.SlaveEscape`, serially on the arrest system's spotting cadence. The owner is the master squad's leader ([above](#a-slave-far-from-its-owner-escapes)),
so the hand-over changes nothing and the savior is the leader's defeater (`CharacterCold.DefeatedBy`, set in `CombatSystem.BlowConsequences`); a master squad
not found runs the 45 s stamp in simulation seconds (`CharacterCold.MasterLostTick`), and a leader gone from a squad still here counts as a downed owner
(the original had handed the slave on when it went down). A master squad with a member held out of the world for the tick
(`CharacterTable.Suspend`: a joining player still making their characters, a frozen offline clan) is the original's platoon not active: nothing.
A slave without a master squad is left to the far rule. A stored squad that comes back gets a
new id, and the slaves obeying the old one are pointed to it (`PopulationSystem.RepointSlaves`), as the original's owner handle survives the unload.

### The status town

The status object's current town (`+0x88`) is written by 1.0.68 `FUN_1405a51e0` just before it calls the status update above (**Verified** by decompile; the only
writer in that code range). Distances are on the ground plane from the town's centre; a town's reach is its radius (Town vfunc `0x2a0`, Meitou `TownData.Radius`)
times a factor, and a nest marker never holds anyone (`FUN_140926d50`). In order, the first that holds:
1. the nearest town of the player's faction, within 1.25 x radius (`DAT_14168ba14`);
2. the current town when there is one, within **1.5 x** radius (`DAT_14168ad18`), else the nearest town, within 1 x (`DAT_14167c308`): entering takes the radius,
   leaving takes half again;
3. for that same town when it has a loaded zone (`Town` vfunc `0x230` `FUN_140929eb0`) and gates (vfunc `0x2f0` `FUN_140952050`, gate set `+0x390` non-empty): the nearest `GatewayBuilding` (Building slot 123, vfunc `0x3d8`) in the gate set by 3D squared distance to its position (`Town` vfunc `0x308` `FUN_140929910`), whose waypoint (`GatewayBuilding` vfunc `0x38` `FUN_140596990`: `outer + (outer - inner) * 6` when it has a door, else its position) has 3D squared distance under `90000` (300 units) to the character (**Verified**, disassembly of 1.0.68);
4. the nearest entry of the town list's second list (`FUN_140927ad0`), with step 2's factor: the nests. The town factory (`FUN_140581770`) makes a
   `Nest` object for a TOWN record of `type` 0 and a `Town` for any other, and the list's add (`FUN_14092d690`) puts an object whose vfunc `0x268`
   is null (`TownBase`, `Nest`) into the second list (`+0x88` / `+0x90`) and a `Town` (player towns too) into the first (`+0x58` / `+0x60`), the
   one steps 1 and 2 search. A nest's radius is a flat 625 (`Nest` vfunc `0x2a0`, `FUN_140926e90`, `DAT_141733c14`), a nest marker's 0. A wiped-out
   nest stays in the list (`FUN_14092f010` only posts the message and stamps the hour). **Verified**, decompile;
5. the town of the building the character is in (Character vfunc `0x1d8`, `FUN_140792910`, `FUN_1400f6c20`: its root building's town handle, else the nearest town to
   the building, however far; **Verified**, decompile). So a character in an outpost's house past the outpost's radius is in the outpost.

**Observed** (Rebirth hold, radius 2 875): slaves working 2 350-2 590 from the centre and 3 600-3 950 from their
owners stayed slaves all hour; one that walked past about 4 100 escaped. Meitou: `CharacterCold.StatusTown`, `AiSystem.StatusTownAt`, kept up by `ArrestSystem` on the
spotting cadence; step 5 (`AiSystem.BuildingTownAt`) reads the room holding the character's position, step 1 reads the placed towns of the player's faction, steps 2 and 3 (`TownExit.NearGate`) read the placed towns and then the player
towns, step 4 the nests whose centre is decided (`PopulationSystem.PlacedNests`: a nest gets its centre when it first loads, engine choice) as
`CampaignTown.Nest` with `AiSystem.NestTownRadius`. A nest status town is its faction's home town (state 95, `AiSystem.AtFactionTown`) and a
bandit nest's own faction answers event 45 there (`SightCrimes`); it is no town for DC 31 and nobody shops in it.

Loading can free an escaped slave at once, because the clock is restored to the minute while the stamp is not. **Observed** with a "The Slaves" save written right after New Game:
- the save holds `ssct` 34.00063 and the clock day 1 10:00, which is 34.0 h;
- both escaped player characters were free within 120 calendar seconds of the load, in 5 runs out of 5, read with a local probe.

What state 3 does elsewhere (**Observed**, the 64 callers of the getter `FUN_1405c8aa0` in 1.0.68): most tests are `== 1`, `== 2` or `!= 0`, so an ex-slave counts as unfree wherever the
test is `!= 0` / `> 0` (a police carrier's cage desire 1.4 `FUN_1405a0f10`, the refugee package `FUN_140288ed0`, slave processing `FUN_1408cd630`, prison hunger 1.15 `FUN_1405c9ca0`) and as
neither slave nor escapee elsewhere. Its own branches: the looks-like-slave level is kept at least 0.01 (`FUN_1405a51e0`, [UI](ui-screens.md)); the status panel shows "Ex-slave"
(`FUN_1405d4260`); a looker that recognises one while the status `+0x110` is above 0 fires event 40 ESCAPED_EX_SLAVE_SPOTTED (`FUN_140859680`) and then sees through it as through an escapee
(`FUN_140856f00`, with `Dialogue::hasDialogueEvent(40)` in place of `36`, and only while the looker stands in a friendly non-player real town; **Verified**, 1.0.68 disassembly). Meitou fires event 40 from its sight pass (`SightCrimes.Slaves`) and runs the escaped/ex-slave see-through branch in `ArrestSystem.Disguise`.

Meitou: `FixtureRegistry.LayLow` runs from the crime sweep (engine choice) and also clears the owner on the first path. The stamp is `CharacterCold.SlaveSince`, and `SlaveSave` reads and writes `ssct`.

## Unknowns

1. The bed search (`FUN_1408cfe00`) is decoded for player-faction characters and, in outline, for others ([locks](locks.md#beds)); the meaning of the designated-building kinds is not.
2. The **sensed-list category bits** (`FUN_140853960` masks 1, 0x4010, 0x20, 0x210, 0x4008, 0x811, 0x10): which bit is ally, enemy, dead, slave;
   and the size of the sensed list, which is the search range of every finder.
6. **Witness timing**: how often `FUN_1408580d0` runs per sensed character, with what range and line of sight, and how the pending timer `+0x90`
   counts down (`FUN_140851f40` sets it; the decrement was not found).
13. The put-down KO time: `FUN_140644980` has no roll and only the blood term (**Verified**, [character-stats](character-stats.md#cut-off-and-leg-loss)); Meitou's `PutDownKoSeconds` follows it (`MedicalState.KoBlood`). The relation test `FUN_1406b27b0` of "friendly".

## Expression reference

- The attach: `+0x2f8 == 2`; `+0x2f8 = 0`
- Weight and speed: `platoon +0x78 -> +0xb0 != 4`
- Dropping: `RagdollPart { WHOLE=1, RIGHT_ARM=2, LEFT_ARM=4, ..., CARRY_MODE=2048 }`
- The unlink `FUN_1405ce1e0`: `+0x240 = -1`; `+0x3d4 = 0`
- `Task_PutInSomething`: `+0x2f8 = 2`; `+0x20 = 1`; `+0x2f8 = 1`; `+0x2f8 == 1`
- Crimes for taking items: `+0x34 == 8`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- 1.3 Sequence and clips (**Observed**, one function each)
- 1.4 The attach (`FUN_14034fbe0` -> `FUN_1405cff90` -> `FUN_1405ced90`, **Observed**)
- 2.1 The unlink `FUN_1405ce1e0(character, ragdollArg, keepInPlace)` (**Observed**)
- 2.2 `Task_PutDownObject` (`PUT_DOWN_OBJECT` 69, also goal 169) (**Observed**: `FUN_14034a230` start, `FUN_1403504f0` update, `FUN_1403509f0` end)
- 2.3 `Task_PutInSomething` (`PUT_SOMEONE_IN_BED` 99, `PUT_IN_CAGE` 108) (**Observed**: `FUN_140358170`, `FUN_140358670`, `FUN_140358cc0`)
- 4.1 What may be looted (`isItemLootable`, state 0xf, `FUN_14059dcc0`, **Observed**)
- 4.4 The stolen flag (`FUN_14079e550(item, strict)`, **Observed**; answers part of the economy.md Unknown)
- 4.6 Carrying people past witnesses (`FUN_1408549f0`, **Observed**)

**Loot order window** (26, `Task_Loot_Order`, **Verified**, decompile): the start `FUN_140354dc0` opens the loot window (`FUN_140791830`, mode 3) and plays Character_Loot (Character_Inspect for a non-character); the update `FUN_140354ef0` counts updates and, after 5, ends the task once the window is closed (`FUN_1406e2df0` == 0); every update (from the first) aborts it while the looter's `+0x2b0` is set (a melee threat within 40, [combat](combat.md#fight-lifecycle-and-orders)); the end `FUN_1403466a0` plays 'squat T', sets the Hold point (CharStats +0x130) and has the interface close both windows (`FUN_140791890` sets interface `+0x5c`, on which the per-frame `FUN_1406ea070` closes the pair with `FUN_1406e53d0`). So the looter stays in the task, with no other task, while the window is open, and any end of the task closes it. Row 26 needs `isAtLocation` and lists no threat state, and the abort is in the task's update, which starts only at the body (**Verified**, row lists and the update); that the looter walks to the body through a fight is **Observed** (reporter, #372). That a character beside the body opens the window while paused (the task start runs from the order at once) is **Observed** only (reporter, #372). Meitou: the order's start beside the body opens the window at once, paused too (`CarrySystem.OpenAtBody`); farther away `CarrySystem.Loot` opens it on arrival; the looter then holds it (`LootStart.WindowHeld`, `CarrySystem.HoldWindow`) and ends the task when the window closes or, in place of the original's threat abort, when Meitou's [inventory pause](../simulation.md#inventory-pause) lets combat end it (ticks only, so never while paused); the task's end closes the window (`CloseHeldWindow`). The 5-update minimum and the squat clip are not modelled. Reach: row 26's `isAtLocation` on a character, as the lift rows', is the talk distance's test (`FUN_1405a2450` over `FUN_14059c6d0`, [dialogue](dialogue.md), **Verified**, [work distance](buildings-production.md)): the target's radius + 7 x 3 (7 x 2 for a ragdoll), the step doubled once the looter stops. Meitou (`CarrySystem.ReachOf`, `LootReach`, and the lift's `ArrivalReach`): the target's radius + 21 (14 down or carried), the step doubled once stopped, so a follower of the looter that backs off, or a big animal whose body holds the looter or lifter off, is reached at once (#1247); a caged one the cage's reach, doubled once stopped (one of the player's own at least its radius + 21); an open window closes beyond 1.5 x that reach (engine choice; **Observed**: the per-frame close `FUN_1406ea070` and the close callers read, `FUN_1406e63a0`, `FUN_1406e67f0`, `FUN_1406e6820`, `FUN_1406e8ff0`, test no distance).
