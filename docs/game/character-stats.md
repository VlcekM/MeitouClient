# Character stats and medical state

Kenshi1.0.68 research: CharStats/MedicalSystem binary functions, fcs.def and merged base records.
Evidence scopes, stat IDs, race/part constants and activity tables are retained below.
Implementation: `Meitou.Data.Gameplay.Bodies`, `Meitou.Simulation.Bodies`, FirstAid and Items.
Movement/combat formulas belong to [pathfinding](pathfinding.md) and [combat](combat.md).

## Stats and XP

**Verified** (base records, `BodyInstallTests.Shek_guards_roll_their_stats_from_the_records_integer_randomisation`):
CHARACTER `stats randomise` is an int (Hundred Guardian and Shek Warrior: 10, no float entry); `fcs.def` types it
int, default 3, "+/- this amount". Meitou reads the int, falling back to a float for mods.

**Observed** (base records): CHARACTER `stats` is a list of STATS records, one record plus three numbers per entry.
Those numbers are the list slot, not a filter: of the 80 characters in `gamedata.base` that name one, 72 carry
`(0, 100, 0)` and 8 `(0, 0, 0)` (`Dialogue.mod` 60/43, `rebirth.mod` 10/7, `Newwworld.mod` 2/0), and every character names
exactly one. A character naming none uses the five group fields (`combat stats`...). Meitou takes the first that resolves.

**Observed:** skills are floats, not discrete levels plus XP counters. Factory combines record
values/randomness, race modifiers and derived stats. Core gain: `f=((cap-stat)/cap)^2`, cap101;
add amount*f only for 0<amount<=20, 0<f<=20, reject new NaN; old NaN becomes20 (exe).
**Verified** in game (1.0.68, scripted harness, issue #3): both limits; the 20 cap is on the
already-scaled amount (event input >148 or general >444 at f=1 adds nothing, not clamped); gain
resumes above101 until f>20 (stat >552 or < -350). A NaN stat stays NaN through
`xpStat_eventBased` and `xpGeneral`: they skip the core's reset. Activity/scaling table defines
continuous/event gains, race factors, skill difference and moving/carrying gains. Global XP3
is stored as0.75; continuous base0.02*dt, event base0.075. Caller clamps are not assumed.

Effective-stat multiplier (`FUN_1406457e0`): H=lerp(h0,1,clamp(hunger-1,0,1)),
L=lerp(l0,1,limb), m=H*L; optional light factor lerp(p0,1,clamp(2.5*P,0,1)); output
clamp(lerp(f0,1,m),0,1), then requested limb-item/gear factors. **Verified** (disassembly of `FUN_1406457e0`, `FUN_140644b90`, `FUN_140644e60`,
`FUN_140649320`, `FUN_1409b0f40`): P is the character's light level (Character +0xd8, [perception](perception.md#sight); the multiplier also sets
+0xdc, the resample request), so crafting, science, perception and crossbows suffer in the dark and a
light of 0.4 or more costs nothing. Building and dismantling read the raw Engineering instead (no multiplier, `FUN_14034a440`, `FUN_1403518c0`).
Limb aggregates (`FUN_140644e60`): A best arm (starts at -1, forced to 1 for animals via vfunc 0x248), Hd head, T lowest torso health fraction
(starts at 100); each reads unclamped `part + 0x60` (`(h - s + rig) / M`, negative below 0 HP) and `lerp` (`FUN_1409b0f40`) does not clamp `t`, so
negative part HP can push the result below `f0` down to 0 before the final `[0, 1]` clamp. Perception/friendly-fire add the dust storm factor
([gear factors](#gear-factors)). Table preserves each stat row; fall-through matters. Limb-item product (`FUN_140644b90`, jump table at
`0x140644cf8`/`0x140644ce8`) applies leg prosthetics only to Stealth (16) and Athletics (17), arms + legs to Swimming (21), and arm prosthetics + 0.66 if either arm is disabled (`+0x165`/`+0x166`, set by `FUN_140649320` -> `FUN_140644450` for stumps,
crushed limbs, arms below 0, and `flesh - stun < -maxHealth`; never disabled on animals) for stats 1, 2, 6, 9, 10, 11, 18, 19, 22, 23, 30, 35 and 37 (`StatMultiplier.LimbItemFactor`).
**Verified** in game (#46: `CharStats::getStat` with and without the multiplier, new games, hunger 3 to 1.0,
head 0.75, arms 0.5, torso 0.5): H, L, m=H*L, the output lerp, the aggregates and every row's h0/l0/f0 and
`limb` column except stealth; the stored value never changes. The general stat getter `FUN_140884ac0` asks for every term (but sends stealth
[elsewhere](#effective-stealth)); dexterity and strength readers (`FUN_140883a80`, `FUN_140883ba0`, ...) for all
but light and dust. Meitou: `MedicalState.Light` from `SightMap.Light` each tick.

### Effective stealth

**Verified** (decompile; in game "no hunger or arm term", #46): the getter sends stat 16 not to the table but
to `FUN_140884850`: s = clamp(stored x 0.75 if carrying (Character +0x348) x 2 while the posture is not 0
(vfunc 0x368 = `FUN_1405c7e10`, Character +0xe0: crawling or ragdolled, [ragdolls](ragdolls.md#forced-crawl)) x encumbrance (CharStats +0x190) x the body term (medical +0xb4) x the gear's stealth
(CharStats +0x3c) x the fitted limbs' factor `FUN_140644b90(16)` x 0.01, 0, 1), the stored stat without the scale (no `+0x34` read); the getter returns s x 100 and
the sneak speed `FUN_140884920` reads s. Body term (`FUN_140644da0`): clamp(lowest health fraction over TORSO and
LEG parts, 1 with none, + toughness x scale x 0.01, 0, 1). Its only caller is the sense update `FUN_1408586d0`,
past an early return on a Character +0xd4 byte (stealth on), so otherwise it keeps its last value (1 at start; **Observed**,
fits #46's torso at 0.5 leaving stealth at 1). That update is skipped while the character is down (`FUN_1405cf130`, vfunc 0x30
`FUN_1405c9e10`: unconscious, dead, carried, ragdolled or posture >= 3), not for the posture-2 crippled crawl, so a crippled sneaker's
term follows its downed leg: crawling does not cancel the injury (**Verified**, decompile, and in the original via kh: right leg -81/145, toughness 49, stealth 59 crawls at "0 (-59)", Total 0; #785). The Stealth tooltip (`FUN_14088f9a0`)
ends its rows at "Crawling: +100%" and skips the Encumbrance, Injuries, gear and Robotics rows, but its Total is the full getter.
The table's stealth case (A; 0.9, 0.9, 0.8) exists, but no caller found reaches it. Meitou: `Orders.Stealth` (its x2 reads
`MedicalState.Prone`, both crawls).

### The stat getter

`CharStats::getStat(stat, unmodified)` (`FUN_140884ac0`, **Verified** disassembly of its jump table at `0x140884d5c`): stats 0, 20, 33 and above
38 give 0; 14 and 15 read the medic value ([stat list](#the-stat-list)). Raw (`unmodified` true): the stored value; strength (`FUN_140641480`)
and dexterity times the stats' scale (CharStats `+0x34`: 1 for people, the age for animals). Modified: stealth the [effective
stealth](#effective-stealth) x 100; strength and dexterity (`FUN_140338090`) the scaled value x `FUN_1406457e0` with the hunger, limb,
fitted-limb and gear terms (no light, no dust); perception (the worn gear's `perception bonus`, CharStats `+0x30`, + stored) x the multiplier
with every term; every other stat stored x the multiplier with every term (no scale). The multiplier's six flags, in argument order: hunger,
limbs, light, fitted limbs, dust, gear factor. Meitou: `StatGetter.Get` (stealth through `Orders.Stealth`).

Combat's readers (**Verified**, disassembly and decompile, 1.0.68). The modified getter (third argument 0) serves the ranged and turret code: the deviation
`FUN_140435160` (skill and perception), the gunner's skill `FUN_140437ce0`, the shot `FUN_14043a730` (skill, perception, friendly fire, which so
takes the gear's `ranged skill mult`), the friendly-fire avoidance `FUN_140440300` and the skill blend `FUN_140885ce0`. The damage packet and the
play rates inline the strength and dexterity branches (`FUN_140338090`, `FUN_140883a80`, `FUN_140883ba0`, `FUN_140883c60`, `FUN_140883d10`).
Their weapon skill is vslot 0x18: `CharStats` (vtable `0x141724288`, `FUN_1408a8bb0`) the float at `+0x1f8`, the bound weapon's skill, raw;
`CharStatsAnimal` (vtable `0x1416f9e68`, `FUN_1406414a0`) martial arts x scale; both share slot 0x10 = strength x scale (`FUN_140641480`). The
ratings take no multiplier: attack (`FUN_140884ee0`, `FUN_140884e80`) (`+0x120` + its int bonus) x the owner's slot 0x398 (1 for a person, an
animal's age); fists (`FUN_140884e00`) the same with raw martial arts (`+0x10c`) and encumbrance `lerp(e, 0.2, 1)`; defence (`FUN_140884f50`, the
block contest `FUN_1408862d0`) the stored `+0x124`, no scale; dodge (`FUN_140885190`) the stored `+0xf0`, encumbrance, leg injury and the gear's
`+0x38`, no scale; toughness `+0x90` x `+0x34`. **Verified** (binary xrefs of `FUN_1406457e0` and `FUN_140884ac0` in 1.0.68): the `FUN_1406457e0`
rows for MeleeAttack (2), MeleeDefence (19) and MartialArts (30) are never called by combat ratings or the HUD (`FUN_140892120`): MartialArts (30)
is only multiplied in carrying-escape (`FUN_1408858c0`) and `reCalculateNaturalWeapon` (`FUN_14062acf0`, whose fists damage multipliers unarmed
damage `FUN_1408868b0` overwrites); MeleeDefence (19) only as target resistance in stealth KO (`FUN_1408852f0`) and kidnapping (`FUN_140885600`);
MeleeAttack (2) nowhere in gameplay. Meitou: `CombatSystem.Eff` is `StatGetter.Get`, `CombatSystem.WeaponSkillLevel` vslot 0x18, `AttackRating`,
`DefenceRating`, `UnarmedRating`, `DodgeRating`, `CharacterStats.ScaledToughness`.

### Gear factors

**Verified** (decompile of `FUN_140887030`, the worn-gear refresh, its call to `FUN_140884370`, and the ARMOUR
loader `FUN_140898e90`). Over the worn armour list (Character +0x4a8/+0x4b0, insertion-sorted by ascending `slot` in `MedicalSystem::addArmour` `FUN_140645d30` so Body 5 mitigates before Shirt 8 and Legs 6 before Boots 9, **Verified** disassembly; Meitou `CharacterAssembly.MakeFighter`) it multiplies the pieces' floats
into CharStats: +0x40 `asassination mult` (assassination row), +0x44 `dexterity mult` (dexterity row), +0x48
`damage output mult` (katana, sabres, hackers, heavy, blunt rows; used only when not 1 and above 0), +0x50
`ranged skill mult` (crossbows and friendly fire rows), +0x38 `dodge mult`, +0x3c stealth, +0x4c `fist injury
mult`; sums `perception bonus` (+0x30), `unarmed bonus` (+0x2c) and the attack/defence bonuses. Stealth and dodge
both start from the worn backpack's `stealth mult` (CONTAINER +0x248, `FUN_140763810`; negative becomes 1), 1
without one. With no armour and no backpack (inventory section 12) dodge and dexterity are 1.1 and stealth 1.2
(literals at `14169bb44`, `1416852f0`). A piece's stealth (ARMOUR +0x25c, disassembly of `FUN_140898e90`), with
t = quality + `level bonus` x 0.01: lerp(t, material lo, hi) x lerp(t, class lo, hi) x `stealth mult`; 1 if
`stealth mult` is negative; a hat (`slot` 3) that lists coverage is raised to 1. The tables (constructor
`FUN_1408a8f90`, material +0x1c, class +0x18 of the [economy](economy.md#42-armour-and-clothing-type-3) tables):
CLOTH and LEATHER 1..1, CHAIN 0.3..0.7, METAL_PLATE 0.1..0.8; GEAR_CLOTH and LIGHT 1..1, MEDIUM 0.9..0.9,
HEAVY 0..0.4. **Verified** (same disassembly, 2026-10-26): CharStats +0x18, the run speed factor (`Speed.Run`,
the Athletics tooltip's gear row), is max(1, largest piece factor) x min(backpack, smallest piece factor), the
backpack's raw `athletics mult` (CONTAINER +0x238; +0x240 `combat speed mult`, +0x244 `combat skill bonus`,
+0x248 `stealth mult`, all from `FUN_140763810`) or 1 without one. The backpack (back slot, type CONTAINER, `FUN_1405cb320`) also seeds the
gear totals (`FUN_140887030`, **Verified**): its `combat skill bonus` starts both the attack and the defence bonus sums (CharStats +0x20 / +0x24;
0 without one) and its `combat speed mult` the combat speed product (+0x1c; 1 without one); each armour piece adds or multiplies on top
(vanilla: Large Backpack -10 / x0.8, Medium -5 / x0.9, Small -2 / x0.95). Meitou: the `Fighter` constructor. A piece's factor (ARMOUR +0x248): lerp(t,
class column +0x10) x `athletics mult`, 1 for `slot` 3, 5 and 8; column +0x10 is GEAR_CLOTH and LIGHT 1..1,
MEDIUM 0.85..1, HEAVY 0.8..0.95. `perception bonus` is an int (ARMOUR +0x254); the effective perception
`FUN_140884ac0(0x18, 0)` is (trained + CharStats +0x30) x the stat multiplier. Meitou: `Fighter.AthleticsFactor`,
`Fighter.PerceptionBonus` (added in `StatGetter.Get`), `ArmourPiece.AthleticsOf`. A piece's combat speed factor (ARMOUR +0x258,
**Verified**: `FUN_140898e90` stores it next to +0x248 and `FUN_140887030` multiplies it into the product above) is lerp(t, class column) x
`combat speed mult`, forced to 1 for a hat (`slot` 3, whatever its mult); the class column is **Observed** by elimination (the one column the
athletics and stealth blocks leave unused): heavy 0.9..1, else 1 (the tooltip's "Combat speed effect"). Meitou: `ArmourPiece.CombatSpeed`,
the `Fighter` product. The stun row factor `FUN_1406439f0`
is the dust storm: lerp(1, 0.5, v) while medical +0x148 = 1, v = medical +0x14c = the storm strength x (1 -
the gear's protection), clamped 0..1 (`FUN_140648ef0`, which also posts "You are in a dust storm, it affects
your accuracy in combat."). Meitou: `Fighter.Factors` / `Naked` / `StealthMult`, `ArmourPiece.Stealth` (the dust value is `MedicalState.DustStatFactor`,
[weather](../formats/weather.md#effects-on-characters)); combat reads the assassination, dexterity and ranged factors through the getter
(`CombatSystem.Eff`, [the stat getter](#the-stat-getter)); the damage output scales the packet (`DamageOutput`; **Verified** `FUN_1408868b0`: the whole
packet once, only when above 0 and not 1, and the weapon skill is read raw).

## Hunger, blood and parts

**Verified** hunger thresholds: starts3, >=2 unpenalized, <2 penalized, <1 starving, <0 death ([Blood and KO](#blood-and-ko)).
**Observed** (1.0.68 `FUN_140581770`, fresh-character factory): a squad template's `malnourished` flag sets an organic member's initial hunger to
1.7 (170 on the HUD, constant `0x3fd9999a`), separately from its later free-food floor. `startoff- rebirth` (`1532935-rebirth.mod`) has the flag;
The Slaves starts at 170. Changing between organic races in the creator keeps hunger; robots are reset to 3 (`FUN_14064e410`, `FUN_1405e9f40`).
**Observed** tick: T=starvation-time*HungerTime (base60 hours per level). Empty stomach drains
dt/T*rate; fed stomach converts buffer into hunger, capped3. Rate includes race, rest/KO/dead
bed factor0.33, active encumbrance factor and situation terms. Zero hunger-rate races do not
starve; robot flag alone does not imply zero rate. Eating: [Eating](#eating); NPCs' free food:
[Free food](#free-food). Starvation knock-out: [Starvation knock-outs](#starvation-knock-outs) (the threshold is
`MedicalState.StarvationKoThreshold`, published as `HudView.StarvationKoPoint`).

The medical update gets dt twice in the original (every frame, plus again for each character with a budgeted visit: about x(1 + visits / frames), x2 while the budget covers everyone); Meitou ticks exact game time ([engine choices](../simulation.md#engine-choices-against-the-originals-frame-loop)).

Medical parts retain flesh h, bandage b, stun s, wear w, maximum M and hit/rig/replacement state.
Effective part health, coverage/hit choice and body aggregates are distinct. Apply blunt/cut,
bandaging and stun to the correct quantities; do not heal untreated flesh directly.

### Time

**Verified** (decompile): `FUN_1405c7d40` (Character slot 0x278) hands Character +0xc8 to the medical update `FUN_140652000` and clears it,
so part, blood, clot and KO-timer rates are per second of that sum. Hunger instead reads the game clock's elapsed time (`FUN_14064da70` via `FUN_140791ca0`).

**Verified** (decompile of the character loop `FUN_140786e30` and the job runner `FUN_140787940`): +0xc8 (KenshiLib `frameTIMEfour`) gets `DAT_142133794`
(real seconds x game speed, [game-loop](game-loop.md#the-three-time-values)) twice. `FUN_1405c7ae0` adds it for every listed character every frame;
`FUN_1405cfd90` adds it again only on a frame where the character has a turn in its update budget, and exactly those frames queue its slot 0x278
(`threadedUpdate4`, list `+0x1c0` of the back thread's job; that job runs it is **Observed**, [game-loop](game-loop.md#the-character-update-budget)). So the medical time is dt x (1 + s), s the character's share of frames with a turn: 1 to 2 x dt.
The budgets and the shares they give: [game-loop](game-loop.md#the-character-update-budget). A player's character is always in the flagged budget, so with
fewer than 4 flagged characters its medical time is 2 x dt, and in a list with many unflagged characters (a town) 1.5 x dt with 4 to 7 flagged, 1.33 x dt
with 8 to 11 (**Observed**, by simulating the decoded rule; characters near the list's head can get more).
**Verified** in game for the KO timer (1.0.65, issue #134, 25 knock-outs over nine runs): it fell 1.44 to 2.0 x dt, steady within a knock-out,
1.44 to 1.5 in 15 of them, which fits those steps (the readings between, 1.59 to 1.83, fit a flagged count that changed during the knock-out or a frame
time that differs between the frames with and without a turn; not checked). The part and blood rates share the factor (same sum; not measured). Hunger
is not on it (game clock). Meitou (`MedicalTimeBudget`, run by `BodySystem.Schedule`): one `World.FrameTick` stands for one frame of the loop (every
tick at 1x, one of each 2 or 5 at speed), the occupied slots in slot order for its list (the original's is a hash map's order); a turn adds the frame's
time (`TickSeconds` x `World.SpeedSteps`) to `CharacterCold.MedicalBudgetSeconds`, which the body step
adds to its own time (`MedicalContext.BudgetSeconds`) for the part, blood and KO-timer rates. A character no time passes for (its zone not loaded, or a sleeping
squad's member without turns: `World.StandsStill`) gathers none, as the original's loop walks active characters only. The share depends only on the counts and the order, not on how long
a frame is, so the mapping keeps the factor at any frame rate or speed. Flagged: `MedicalClock.InView`, the in-view flag with the original's immunity to off-screen mode (the player's characters, an NPC whose fight
targets one of them, a campaign leader; [game-loop](game-loop.md#the-character-update-budget)), else on screen by `MedicalClock.OnScreen` (the
host's camera, `CameraViewCommand` -> `World.View`), else within `npc range` (3250) of
`World.ViewPosition`; without either, only the immune.

### Part tick (`FUN_14064f5c0`, **Verified** decompile)

In order, per part: the hit multiplier, only while above 1, falls 0.01 a second while h >= 0 (no floor at 1) and is reset to 1 below; a part a blow left at 0 keeps 0 (**Verified**, `FUN_14064f5c0`). Self healing (RACE `self healing`: in the base data only animal races and the robot spiders, no playable race, **Verified** merged data probe; conscious, alive,
h - s < M - b) adds 0.05 dt `heal rate mult` R 0.4 to b and skips degeneration that tick; otherwise, while h < M and h > -3M,
h -= 0.05 dt `bodypart degeneration rate` ChanceOfDeath degMult D 1.2 with D = clamp(((M-h-b)100/M - 20)/70, 0, 1), quartered
when h + b > 0; degMult lerps 1.7..0.03 by toughness and is 0 for a non-vital robotic part (robot race or limb replacement)
and in any bed. While h < M, b > 0 and the limb is not crushed (state 3), healing moves min(b, 0.05 dt `heal rate mult` R x K)
from b to h. K is 250 on a robotic part, 1 otherwise. R = M/100 x the organic rate (robotic for a robot race or a replacement); a stump
(state 1) has base HP 5 and R = 2 x the organic rate without M/100.

**Verified** (Steam 1.0.68 disassembly, `14064f9a8`..`14064fa58`; `PartRecoveryTests`): after that transfer, h > M - 0.01
(double comparison) sets h to M. Repair then adds A = 0.05 dt `resting heal rate mult` x repair rate to b on every part,
limiting h + b to the unworn maximum less (w - A) **before** flooring w - A at zero. Thus a full part can keep one step of
treatment, and b can be negative when blunt wear has lowered M below h. The next tick can heal the new treatment.

**Verified** (four base files, `BodyInstallTests`, `FUN_140652000` and `FUN_14064f5c0`): the intact, powered Skeleton Repair Bed
(output 8, production multiplier 1) supplies 0.8 treatment per medical second to both a Greenlander's Skeleton Arm and a Skeleton.
**Observed** in a Skeleton Repair Bed: a Skeleton's parts with wear only, untreated damage only and both gained HP at the same rate.
The last kept its untreated gap until the wear was gone.

Rig is held under 50 - (h - s); s falls 0.05 dt `stun recovery rate` `heal rate mult` R.
In practice (**Observed**, original 1.0.65 via the harness, #904: a Re_Dev `vagrant bandits` squad beaten down by a `Slaver caravan`, untreated,
camera on the caravan): the worst part's stun fell about 1.5 a game hour (90 to 77 in 8.6 h), so captives woke one by one over hours; Meitou's
probe of the same fight gives 1.4 a game hour.
Meitou ("Healing rate", Advanced settings, 1x; not the original's, `meitou.user.json` `healingRate`, 0.25-10): the race's `heal rate` is
multiplied by it wherever the medical step reads it (`MedicalState.HealRate`): the organic and robotic rates above, so self healing, healing and
stun recovery, and blood recovery, on screen and in the off-screen catch-up. Degeneration, bleeding and repair beds keep their rates.

### Beds (`FUN_140652000`, **Verified** decompile)

Character state 1 (in something): degeneration 0 for every part. A BF_BED (6) scales the organic rate by the Building's
+0x3c0 = `output rate` x the functionality's `production mult` x the research production multiplier (`FUN_140297b30`; base
data: Bed 8, Camp Bed 4, Fish Bed 2, Old Bed 1); a BF_SKELETON_BED (25) the robotic rate and the repair rate by that value
times slot 0x368 of its slot-0x300 object: the factory (`FUN_14057cc70`) makes function 25 a `UseableStuff`, whose slot 0x300 is itself and 0x368
`FUN_140296e00`, condition x power share ([buildings](buildings-production.md#construction-state)), so a damaged bed repairs slower and an unpowered
one not at all (UWE's Prototype Skeleton Repair Bed has `output rate` 0.13, `power output` -3, #1997). Its draw is |`power output`| x occupants /
`max operators` (`FUN_140299630`, +0x3e0 the occupant set's count), so only while someone lies in it. Blood recovers x `resting heal rate mult` only in
state 1; hunger takes `bed hunger rate` in state 1 or KO or dead. State 2 (held in a cage) doubles the organic rate; a
third x2 (both rates, `0x14065258a..0x1406525ca`, **Verified** disassembly) sets organic and robotic heal multipliers to 2 for incapacitated or carried player-faction animals (`CharacterAnimal::asAnimal` slot 0x248 non-null; Meitou `BodySystem`, `MedicalContext.AnimalDownHeal`).
Meitou: `BodySystem.BedOf`, the bed fixture a character is held in (`BedSystem`) or an AI sleeps at; `RepairShare` the bed machine's
`Health` x `Power` (1 for a town's placed bed, which has no machine). A BF_BED's value is multiplied by `World.BedHealRate` (Advanced settings
"Bedroll healing" when its clip is `sleeponfloor`, else "Bed healing"; `meitou.user.json` `bedrollHealRate` / `bedHealRate`, both 1 by default,
0.25-10, live world settings in multiplayer too), scaling the organic rate and the "Recovery rate" tooltip and stacking with the Healing rate
setting. Repair beds and blood recovery keep their rates.

### Blood and KO

**Verified** (decompile): wounds lose `bleeding clot rate` x0.1 a second (`FUN_140646140`); a hit opens one of strength
max(cut, pierce) x `bleed rate` x0.1 x scale (`FUN_1406508d0`). Bleeding = (`extra blood loss from bodyparts` x stumps
(-(h+b) 0.002 each) + wounds) x ChanceOfDeath x 1.2 x race `bleed rate`, floored at 0; blood falls by it a second, then is
clamped to capacity every tick, and with no bleeding recovers `blood recovery rate` x0.1 x race `heal rate` a second
(`FUN_140652000`). The wound is opened whatever the race's `bleed rate` (no race read in `FUN_1406508d0`; a bloodless race
gets wounds that drain nothing). Bleeding has no per-part term but a stump's: a bandage never closes a wound (first aid closes
the newest one first, see [First aid update](#first-aid-update)); a bandaged stump stops bleeding once h + b is back at 0.
The KO timer +0xa0 falls by the medical update's time ([Time](#time): 1 to 2 x dt).

**worstDamage** (medical `+0xa4`, KenshiLib 1ce4a16; **Verified** decompile of the aggregates `FUN_140644e60`): the minimum over the organic parts
(no `robotLimb`, and a byte `+0x7c` clear on an object the part returns, by offset the race's `robot`, **Observed**) of (`flesh` + `bandaging`) / M (M = `_maxHealth` x `age` x `HPMult` - `wearDamage`), computed as a percentage and scaled back, set to 1 above 0.999;
starts at 1.0 (constructor `FUN_1406409f0`). So it is at most 1 and under 0 only while a part is below zero. Read by the HUD's health word, the hunger
word and the Toughness XP multiplier ([ui-screens.md](ui-screens.md#4-hud-mainbargui)). Meitou: no single field; `HealthPart.Fraction` is per part.

**Verified** coma point = -lerp(10, 85, toughness x stats multiplier / 100) (`FUN_140643ae0`: CharStats `+0x90` x `+0x34`, 1 for people and the age for animals, through the plain unclamped lerp `FUN_140015b63`, so toughness past 100 goes past 85). Every toughness read of the medical code uses the same stat x multiplier x 0.01 (**Verified**: `FUN_1406447d0`, `FUN_140644980`, `FUN_140652000` degeneration, `FUN_140657620` starvation point; the leg-loss factor `FUN_14064edc0` and `FUN_1406508d0` clamp it to 0..1, the lerps do not). Meitou: `CharacterStats.ScaledToughness` is stat x multiplier and every `MedicalContext` is built from it; `MedicalState.KoPoint`, `KoTerms`, `DegenerationMult`, `StarvationKoThreshold` use the unclamped lerp. **Verified** KO time of a blood or vital knock-out (`FUN_1406447d0`, KenshiLib
`startKnockoutTimer`): `knockout time base` (20, not scaled) + k x (per vital part 25 (M - h - s)/M + per part with h - s < 0 its
`KO mult` x 100 |h - s|/M + 50 x missing blood / capacity), k as in the [expression reference](#expression-reference). So a part n % below 0 adds
k x (25 + 2.25 n) for the head, k x (25 + 1.25 n) for the chest or stomach, k x 0.5 n for a limb. In game (1.0.65, issue #134: whole body 20 at
toughness 0/50/100; head, chest, stomach, arm, leg rows, two parts at once and missing blood, toughness 0/50/100) every reading fits within 0.02
(0.2 for a part still sinking). Meitou: `MedicalState.KoTime`. The blood term is not guarded (`divss` at `14064493f`): at capacity 0 it is 0 / 0, the
timer NaN, and the next update's `timer > 0` test fails and writes 0 (`140652453`..`140652470`), so such a knock-out ends on that update (**Verified**,
disassembly; Meitou: `KoTime` 0 at capacity 0).

**Blood capacity** (`FUN_1406440a0`, **Verified** disassembly): `min blood` + (`max blood` - `min blood`) x strength x 0.01 x k x z (strength through
stats slot 0x10, strength x scale, [stat getter](#the-stat-getter)), not clamped. The STATS reader `FUN_14064b6a0` copies each record float into
CharStats unclamped (`strength` straight into `+0x80`; the function has no float compare, min or max), so a negative stat lowers the capacity below
`min blood`: at strength -100 the 75 / 150 races (Greenlander, Flayed) have 0, Scorchlander (x0.9 strength) 7.5, Shek (x1.1) -7.5, and races of equal
min and max (Hive 50) keep theirs. Meitou: `MedicalState.BloodCapacity`.

**Death** (`FUN_140652000` after the bleeding step, **Verified** disassembly at `14065247e`..`140652490`): blood < -capacity or hunger < 0, both
strict; a vital part with h-s<-M also kills. So at capacity 0 a body lives on at blood 0 (the bleeding step holds blood at the capacity, and a blood
KO needs blood below 0), and any blood lost then kills on the next update; at a negative capacity the clamp itself puts blood below -capacity and the
first update kills. The death message (`FUN_1407a6200`) tests blood <= -capacity, then hunger <= 0. Meitou: `CheckBlood` (also run after a blow,
so a blow's blood loss kills there a tick before the original's next update), `Tick`, `SquadManagement.DeathMessage`. Preserve KO/coma/death distinctions.
**Observed** in Meitou: the start "Inside Peeler Machine" (Workshop 3796118486: STATS -100 but toughness 0, -200 `starting health` on the left arm and
both legs) makes a character of a 75 / 150 race with strength -100: capacity 0, blood 0, no bleeding; he lives until the start town's Skin Bandits draw
blood.

**Blood KO** (**Verified** disassembly): the bleeding step `FUN_140646140` knocks out (`FUN_1406447d0`, sets `+0x163`) when blood, after the clamp, is
below the threshold (0, -25 with `+0x163`) and was not below it before this step's bleeding, unless `FUN_1407d1440` holds for the character; a blow
(`FUN_14064f300` at `14064f56d`) knocks out whenever blood is below that threshold. Both strict. Meitou: `CheckBlood` with the threshold
`MedicalState.BloodKoBelow`; `BloodDownBelow` is it while conscious and the wake floor while out (the Meitou UI's Blood line).
`+0x163` is no save key: after a load it is set for a body with blood below 0, conscious or not, and clear for any other (**Verified**, 1.0.65 live, the
byte read after loads: set at blood -0.5, -5, -30 and -118; clear at 10, 40 and 50, knocked out or not). So a character saved on its feet with blood
between -25 and 0 loads on its feet; with the byte cleared by hand it falls at once. Meitou: `MedicalState.ReadSave`.

**Observed** (decompile; names KenshiLib 1ce4a16). The KO point (`pointOfNoReturn`, `140643ae0`) is read only by
`getCollapseStage` (`140644450`), the GUI and `AI::myLegsAreMessedUpButCouldBeFixed`. Knock-out:
- A combat blow (`applyDamage` `14064f300`, from `addWound`) that leaves a vital (`fatal`, part `+0x32`) part at h - s + rig < 0
  restarts the KO timer `+0xa0` (`startKnockoutTimer` overwrites it, it does not take the longer) and sets unconscious
  `+0x161`, on every such blow. Damage through the same function with its 4th argument set (load, weather) skips it for a
  conscious character. A part going under 0 in the tick starts nothing.
- `reassessCollapseMode` (`140649320`) rebuilds `+0x161` each update: set by a hunger KO, a KO timer > 0, a vital part at
  collapse stage 2, or blood: for a character unconscious before the update, blood < 0 (and it sets `+0x163`); for a
  conscious one (or with a fresh stump, below), blood < 0, or < -25 once `+0x163`.
  `+0x163` (`bloodlossTrauma`, KenshiLib 1ce4a16; medical bytes `+0x160 crippled`, `+0x161 unconcious`, `+0x162 sub50KO`, `+0x165 rightArmOk`,
  `+0x166 leftArmOk`) clears in `medicalUpdate` only on an update that finds blood below capacity and then above 25 (**Verified**, decompile of
  `FUN_140652000`: the test sits inside the recovery branch). Natural recovery passes through that window; blood written straight to capacity does not,
  which is why issue #82 saw the HUD's "Blood loss trauma" term 142 s after the blood was back; the test runs while bleeding too. So the knockout ends once all of those are clear, and the character gets up on its next periodic update ([staying low](ragdolls.md#staying-low)).
  Meitou: the same, in `TickBlood` (and the off-screen `Recover`).
- Fresh limb loss (**Verified**, decompile of `FUN_14064da70`, `FUN_140645350`): each medical update first checks the four limb slots for a stump
  (limb state 1) whose h - s is under -M (M from the stump's base HP 5, so the cut part until it heals past that). If one is, it sets `+0x163` and
  passes the flag to `reassessCollapseMode`, which then applies the conscious blood rule to an unconscious character: blood holds it down only under -25.
- Stage of a torso/head part, v = h - s + rig: 0 when v >= 0; under the KO point 2, and a vital part sets the coma flag
  `+0x162`; between the KO point and 0, 2 for a non-vital part, and for a vital one 2 only while `+0x162` is set. `+0x162`
  clears on an update where no vital part is at stage 2. So a vital part between the KO point and 0 does not keep a
  character down; one under it does ("Recovery coma") until every vital part is back to 0. Legs use h - s + bandage
  against the KO point ([ragdolls](ragdolls.md)).
- Save keys: `coma` = `+0x162`, `unconcious` = `+0x161`, `incapacitated` = `+0x160`, the [crippled flag](combat.md#crippled-flag), not a knock-out
  (**Verified**, disassembly of `FUN_140649320`, `FUN_140644450` and the save's `FUN_14064ea50` / `FUN_14064fb40`): each medical update clears it and sets it again for a leg at stage > 0, conscious or not.
  An animal's arms and legs always have stage 0, a hunger KO skips the parts (the flag stays clear), and the dead are not updated, so they keep their last one.
  In saves only the original wrote, the key was the legs' answer for every person, awake, knocked out or dead, and false for every animal.
- A character loads at posture 0, so one saved with `incapacitated` gets a KO timer of 3 from its first update, over the saved `KO` ([leg loss](#cut-off-and-leg-loss)).
  **Observed** live (1.0.65) in a save of its own: 2892 s became 3 for somebody with a leg off and stayed for two with sound legs.
  Meitou: `MedicalState.SavedCrippled` writes the key; `ReadSave` does not read it, the legs are saved.
- Meitou: `MedicalState.VitalPartsKeepDown`, `RestartKo`, the wake test `Blood >= 0` (-25 with `HasFreshStump`).

### Cut-off and leg loss

**Verified** (decompile: `FUN_14064f300` blow, `FUN_14064f5c0` tick, `FUN_14064edc0` sever, `FUN_140644980` leg KO, `FUN_1409b1c10` roll):
- A destroyed part that is not vital is cut off: a blow needs h-s+rig < -M, a tick h-s < -M (a worsening wound). A vital part kills instead.
- Blow: Dismemberment >= Rare, a stats object, limb original or crushed. Tick: Frequent only, limb original only. A prosthetic is never cut off.
  Meitou: the blow's test is `MedicalState.BlowSevers` (also `HealthPartView.Severable`).
- Sever: the part becomes a stump; blood -= (5 + 25 x U) after the KO below (the roll `FUN_1409b1c80(5, 30)`); toughness XP 300; LOST_LEG / LOST_ARM dialogue
  (0x46 / 0x47 through the cut-in `FUN_140685730`, before the KO below: [dialogue](dialogue.md)). All of it is the sever's own, so every way a limb comes off
  gets it: the blow `FUN_14064f300`, the wound tick `FUN_14064f5c0` and the rack `FUN_14029af90` (the limb item drops), the bite `FUN_140650370` (it does not).
  Meitou: `LimbCut`, called on each path's `PartSevered` event.
- **A leg going down in posture 0** (`PS_NORMAL`: conscious, not staying low, not crawling) knocks the character out for **3 s** of medical time,
  whether it is cut off, crushed, worn through or under the KO point. The collapse check `FUN_140649320` sets the crippled flag for a part at stage > 0 whose
  `collapse part` has a leg bit (stage of a leg, `FUN_140644450`: a stump 1, crushed or h - s under -M 2, h - s + b under the KO point 2), and when
  `getProneState` (slot 0x368) is 0 calls `setProneState(2)` (slot 0x370); the setter `FUN_1405c7e20` writes 3.0 to Character +0x4f8 on a change from 0 to 2,
  which is the KO timer (KenshiLib 1ce4a16: `MedicalSystem` at Character +0x458, `knockoutTimer` at +0xa0), over whatever it held; the same check then sets
  unconscious for a timer > 0. The character update `FUN_1405d00b0` makes the same 0 -> 2 change for a crippled character (**Verified**, decompile).
  So a cut leg's rolled time (the sever's max(3, (2 x knockout time base + |capacity - blood| x k x 0.5) x (1 - toughness/100) x 4) x U, `FUN_140644980`,
  then the roll) is always overwritten. **Verified** in game for a cut (1.0.65, issue #134): five leg cuts (KenshiLib `amputate`, which is `FUN_14064edc0`, then
  `reassessCollapseMode`), three of them standing (two with the posture not read), at toughness 0 and 50, full or low blood, all wrote exactly 3; an arm cut wrote nothing.
  The posture follows the down state (4 for a knock-out) only in `FUN_1405d00b0`, which then runs the collapse check (medical slot 0x10, `FUN_14064da70`), so a
  knock-out leaves it at 0 until that update: a vital or blood knock-out and a leg going down before it gets its timer overwritten to 3 too (**Verified**, decompile). Another posture
  (staying low, crawling, knocked out (4), playing dead (3)): no KO; waking with a leg down goes from 4 to 2.
- A destroyed limb not cut off (setting too low; a crushed limb met by a tick) is down like any other leg: in posture 0 the 3 s KO above, then the crawl (posture 2).
- The put-down, stealth and shackle knock-outs call the same function with a factor and no roll (the blood term only, **Verified**).
  Meitou: `MedicalState.KoBlood`, used by `PutDownKoSeconds` ([carry-loot](carry-loot.md)).
- The KO toughness XP (`FUN_1408c6720`) is paid by every blow that leaves a vital part under 0, on one already out too, and not for a leg or blood KO
  (**Verified**, decompile of `FUN_14064f300`). Meitou: `CombatSystem.HitEvents`.
- **Unknown**: vtable slot 0x410 that `FUN_14064edc0` calls after a leg's line.
- Every combat blow takes the sever test (**Verified**, disassembly of `FUN_1406508d0`: its call of `FUN_14064f300` passes 1 as the fifth
  argument), a blunt one too. Blunt damage lands in stun (`blunt permanent organ damage` 0), so a limb cut off by stun keeps its flesh
  ([stumps](#first-aid-update)).
- Meitou: `MedicalState.ApplyHit`, `CheckPart`, `Sever`, `LegCollapse` (after a blow, the tick's part loop and a bite; `LegLossKoSeconds`), the posture of the last
  tick's end (`Standing` then; not saved, the live `Standing` before the first tick). With Fixes "Removing a prosthetic leg doesn't knock you out"
  (`World.ProstheticLegKoFix`, on by default, [optional fixes](../optional-fixes.md#removing-a-prosthetic-leg-knocks-the-character-out)),
  `RemoveReplacement` suppresses the 3 s knock-out on that transition so removing or swapping a prosthetic leg drops straight to crawling.

### Decapitation (Meitou)

Engine feature, not the original's: a vital part kills before the cut-off rule is read, so the game never cuts a head off, although the Head record has
`severance` (table below). Meitou's switch "Decapitation" (Advanced settings, on; Faithful off; `BodyOptions.Decapitation`): when a **blow** destroys the
Head (`body part type` 3) and the blow's rule above holds (Dismemberment >= Rare, a stats object, head original or crushed, `severance`), the character dies
as before and `MedicalState.Decapitated` is set (event `Decapitated`, after `Died`). Ranged hits and executions take the same path; ticks and being eaten do not.
No blood loss, XP, dialogue or item: the look loses the head's body vertices (its `bone name` `Bip01 Head`; the neck is the chest's), hair, beard and hat
(the hat stays in the inventory) ([characters](../characters.md#hidden-body-parts-verified--140075600--140071f90--140531cc0-hlsl-skinhlsl)). No race has a
neck stump, so the hole is closed by a cap made from the body (`NeckCap`: the rim between visible and head triangles, fanned to its centre, skinned as the rim). The head's own cap carries the head mark (a cut-off head draws its head vertices only). The cap keeps its own metal and gloss: the held items' metal estimate (Advanced materials) took the pale bone for bare metal.
Its look comes from race data, so a mod's race works the same: `blood colour` tints it; `is robot` (skeletons, robots) makes it a metal socket under that fluid,
else flesh with a bone at the centre. **Observed** (headless probe of the base bodies): `human_male`, `human_female`, `bone_male` and hive `Stick_person` get one 18 to 22 triangle cap at
neck height, `robot.mesh` a 5 triangle one; Skeleton MkII and Log Head none (their head is a separate shell, the body stays closed). A race without a Head part (No-Head MkII) is never decapitated.

The head falls (`Decapitation`, drawing only): when the renderer last drew the character with its head and it is now listed headless, the old look's
`SeveredHead` (the body's head vertices only, instance flag 29, with hair, beard, hat and its own cap over the rim of its all-head triangles) keeps that frame's bones,
taken at the cut (`CharacterRenderer.HoldPose`), and is carried by a rigid body of its own (`HeadBody`, steps of 1/120 s, gravity 98.1 as the limbs), its clock starting once its look
is drawn. The body is an ellipsoid of the head's size, set on the head's bones as last drawn (crown bone, jaw's end): half sizes 0.42 / 0.55 / 0.52 of the height from the head bone to the crown, from ear to
ear, to the crown and to the face, its middle 0.35 up and 0.04 forward of the head bone (**Observed**: the human male body's head vertices span 0.45 / 0.59 / 0.56 of that height about that middle), its weight a
little off the middle toward the jaw and the face and up to 0.033 to a side (engine choice: an even ellipsoid can balance on an end). It starts with the downing blow's ragdoll speed (with "Advanced ragdolls";
`CharacterSnapshot.Knockdown`, [ragdolls](ragdolls.md#initial-state)) plus 3 to 7 units aside over its drop when cut off a standing body (a drop of 15 units, `StandingDrop`; the share of that reach its own drop
is of 15 when cut lower, so a head cut on a block drops by it), tumbling over the way it flies at 2.5 to 5.5 rad/s (0.1 more per unit/s) about an axis up to 24 degrees off. Where it touches, the speed into the surface
is taken (a landing faster than 12 units/s gives 0.12 of it back), friction 0.7 takes the slide at the contact point, and it loses spin at 4 and speed at 3 per second, a lying head 0.3 of gravity off both each second besides (it holds on a slope up to about 15 degrees); a slow head perched on an end or on its face (its weight more than 1.1 times as far from the surface as it can be) is turned
the way that lets it down at 25 rad/s2, and it rests once it is under 0.5 units/s and 0.9 rad/s for 0.25 s lying (its weight within 1.1 times
its lowest: on a side, or tipped toward a cheek), after 1 s slow without lying (wedged), after 2 s under twice those (a head rocking down a gentle
slope), or after 12 s. **Verified** (`HeadBodyTests`, heads thrown as `Decapitation` throws them from a standing body): on level ground none of
120 rests on an end or its face or bounces half a unit; on 10 degrees all 20 rest. **Observed** (the same throws, 20 heads per slope): all rest on
0 to 15 degrees, the slowest 4.3 s after landing; 7 of 20 on 22 degrees and none on 30, which roll on; without the 2 s rule 1 or 2 of 20 crept on
at 0.2 to 0.6 units/s on 5 and 10 degrees until the 12 s limit stopped them. Its surface is the walkable ground (sandbox floor, terrain with its slope from the heights 0.5 to each side, building floor) or a body lying there (spheres round its bones, as last drawn; not its own
neck and head, nothing above where it fell from). It is no item and not saved: a load or new game clears the heads (a corpse loaded headless drops none); past the
dropped-items limit the oldest goes. Both caps are made with each person's body mesh on the loading worker (`CharacterContent.CapMesh`) and uploaded on first use.
Saved as `meitou decapitated` ([save](../formats/save.md#limbs-medical_state-limbs)).
The neck spurts (`Decapitation`, drawing only; with the `Blood` setting on and `bleed rate` > 0): a mist at the cut, then 6 pulses 0.35 s apart, weaker
each time, of the `HackBlood-system` spray (and the `Bloodsplash01` mist; both in the race's `blood colour` when it is not the default 0x800000: the particles take that hue at their texture's brightness, `ParticleRenderer.Burst` recolour, also for luckyren bursts) along the spine (`Bip01 Spine2` to `Bip01 Neck` as drawn; while a pulse emits, its emitter is moved and turned with the neck each frame, `ParticleRenderer.MoveBurst`, so it follows the falling body), each leaving a splash decal in
the race's `blood colour` up to 18 units off along it. Timed by the shown tick; not saved.

## Aid, limbs and load

First aid fills bandage; healing consumes it. Medkits, robot repair and beds apply separate
skills/charges/rates. Limb replacements modify part health and stat factors; missing limbs,
stumps and robot wear are not interchangeable. Race tables own HP/blood/hunger/heal/XP inputs.

### First aid update

**Verified** (decompile of `FUN_14033c5a0` (task), `FUN_14064d800`, `FUN_140649a00`, drain `FUN_140644250`). Each update, with
skill x 0.8 when treating oneself and q = min(skill, kit quality):
- **Wounds first.** While the patient has open wounds, the newest one's strength falls by `medic speed mult` x 2 x lerp(0.0005, 0.03,
  q x 0.01) x dt and it closes below 0; the kit drains once; nothing is bandaged that update. The kit must match the patient (robot
  kit for a robot race).
- **Bandaging.** The first part in part order of the kit's kind with h + b < M takes rate x dt (rate below); only if that fills it
  (clamped to M) does the next part also take the full rate x dt. The kit drains once per part bandaged. So a patient with n injured
  parts takes about n times as long, and n times the charges, as one with a single part of the same damage.
  Meitou (engine choice, `FirstAidSystem.RoomLeft`): a part counts as bandaged up within 1e-4 of its M. A growing animal's parts gain HP every
  tick (its size, [animals](animals.md)), about 2.5e-6 of M for a Skin Spider, so a fully bandaged animal otherwise always had a new sliver
  to bandage and its medic treated it for ever, a kit drained each update.
  A part whose bandaged pool is at 100000 or more takes nothing (**Verified**, `FUN_140649a00`; never reached in play).
- **Stumps** (**Verified**, decompile of the sever `FUN_14064edc0`, the limb table setter `FUN_1400cfdd0`, `FUN_14064f5c0`, `FUN_140649a00`,
  `FUN_140644e60`): cutting a limb off writes neither its flesh nor its wear, and the part tick forces its base HP to 5, so its M is 5 x multiplier
  x scale - wear: zero or less on a robotic limb with wear 5 or more. Bandaging and healing stop at M and nothing lowers a flesh above it, so a
  limb cut off by stun keeps its old flesh, and the row's number (h - s) climbs back to it as the stun wears off. With M <= 0 and h + b > 0 the
  [need score](#first-aid-need-score)'s 100 / M x (h + b) is negative, so the patient keeps a need that no bandaging can meet: each treatment
  ends at once and the medic's job picks the patient again, with no kit drained (**Observed** in Meitou: a skeleton's robotics medic on a worn
  leg stump cut off by stun).
- **Drain** = lerp(`medkit drain 99`, `medkit drain 1`, (100 - skill) / 100) x dt (skill, not q), x `robot medic speed mult` for a
  robot kit (function 12).
- **Reach.** **Observed** (one run, an original save with a prisoner caged upstairs in the Rebirth
  Slave Shop): its two treating guards stood 17 and 23 units from the patient, on the patient's floor. Meitou (engine choice,
  `FirstAidSettings`): within `Reach` 14 on X/Z (28 once the medic stops, as the original's arrival at a character, [work distance](buildings-production.md#work-distance); #1706: a patient in a bed lies about 15 from where the walk ends) and `ReachHeight` 35 in height of the treatment spot, walked to on its floor (`GoalHeight`).
  The spot is the patient, or for a caged one its cage's use node in front of the door (`FixtureRegistry.ExitSpot`). With X/Z alone and the
  patient as the spot, a medic stopped on the floor below (8 across, 65 down) and treated through it; with the patient's height but no
  use node, it found no way into the cage and stayed below.
- **Player only.** The bandaging step drains only when the medic's faction is the player's (Faction +0x250); NPC medics use up kits
  only on wounds.
- **Kitless.** `Task_FirstAid` (`FUN_1403563a0`) skips the kit search when the medic is not the player's and the patient is
  imprisoned (+0x2f8 == 2) or a chained slave of the medic's faction (`FUN_14032e2a0`: +0x320 chained, +0x330 != 11, slave owner
  +0x1a0 → +0xe0). Without a kit, wounds close with quality 5, parts (organic or robotic) are bandaged 1 HP a second in part order as with a kit, the next only
  once one is full (no `medic speed mult`, no skill; **Verified** `FUN_140649a00`), nothing drains. Other NPCs still need a kit. Who goes to a prisoner: [Medic jobs](ai-tasks.md#medic-jobs). Meitou: both cases (`FirstAidSystem.Apply`, `OwnedChained`), ended
  as with a kit once the room left is under `Done` (healing turns bandage into flesh, so float dust otherwise reopened a sliver every update and a guard treated a fully
  bandaged prisoner for ever: **Observed**, Rebirth Slave Shop prisoner, original save).
- **Letting a friend out** (**Verified**, decompile of `FUN_1403563a0`, `FUN_14033c5a0`, `FUN_140330600`, `FUN_1407923d0`; vtable of `Task_FirstAid` at
  `1416bfa38` read from `kenshi_x64.exe`): the treatment step (slot +0x30 `FUN_14033c5a0`) reports done on the second update since the task's start (flag `+0x78`, cleared only by
  the start `FUN_14034ecf0`) on which no wound is open (`FUN_14064d800` 1) and the bandaging pass leaves no part short of full (`FUN_140649a00` 1). Then the update ends the task and, when the patient is not the medic, the medic's faction has no player flag (`+0x250`), the
  patient is imprisoned (`+0x2f8` 2, a cage or a restraint) whose held building (`+0x300`) resolves and the medic regards it as friendly with the disguise read
  (slot 126 `FUN_1407923d0` with 1), clears the hold (`FUN_140330600` with 0): the patient stands at the exit spot; the lock, escaped flag, slave state and
  crimes are not touched. Then the medic fires event 20 at the patient and the patient fires 21 back only when no longer imprisoned. Meitou:
  `FirstAidSystem.Finish` (on the first such update), `FixtureRegistry.LetOut`.
- **Skill.** `Task_FirstAid` (`FUN_1403563a0`) runs a first aid kit phase, then (no organic part left, or no first aid kit found) a
  robot repair kit phase; the skill is CharStats +0x98 (`medic`) in the first, +0xdc (`robotics`) in the second, and the trained stat 9
  or 6 likewise; the race's `heal stat` is not read here. The task reads the raw field, no injury/hunger stat multiplier (**Verified**,
  `FUN_14033c5a0`, x0.8 for self; the splint passes the raw field too, `FUN_14034ef20`); Meitou matches (`FirstAidSystem.SkillOf`).
  The step pays the medic XP (`FUN_1408c6130`) on every update, also one that closes no wound and bandages nothing (**Verified**,
  `FUN_14033c5a0`); Meitou pays it only on an update that closes a wound or bandages: a gap.
- **Kit search** (**Verified**): vtable +0x38 of `Task_FirstAid` and `Task_FirstAidRig` is `FUN_14033c740` (the rig task passes
  function 2). It searches the medic's main grid, else its worn backpack's contents (`FUN_1405cb320`: the item with slot id 12 at +0xb8,
  type 46 CONTAINER; Meitou's `Backpack` is the `backpack_attach` section). `FUN_140746480`
  takes the item of that function with 0 < charges < 99999 and the fewest charges (the first of equals). No squad mates, no buildings.
  The task keeps the kit it found (task `+0x80`, **Verified**: `FUN_14033c7e0`, called from `FUN_1403563a0`): it searches again only when the stored kit is null or of another
  function (`+0x124`); a found kit that `FUN_14032dff0` calls invalid (not an item, or no charges: it is then removed from its holder) is dropped and the search runs once more, firing event 0x16 (EV_FIRSTAID_KIT_EMPTY)
  when that finds none. A search finds only items with charges above zero, which that check passes, so the event is not said in play: a search that finds none (null passes the check too) is left to `FUN_1403563a0`, the robot phase, else the task ends with no line (**Verified**, `FUN_14033c7e0`, `FUN_14032dff0`, `FUN_140746480`); `FUN_14033c5a0` clears the kit when it is used up. Meitou never says it (#2006). Meitou: `CharacterCold.TreatKit` (`FirstAidSystem.KitOf`; runtime, derived), also dropped when no longer held. A used-up kit leaves its stack and the next unit starts with full charges (`FirstAidSystem.Drain`), as an eaten stack's does; a save holding a stack at no charges (older Meitou) loads with that unit gone and the next full (`SavedKit.DropSpentUnit`).
- **Stuck bolts.** The same function sets the patient's bolt-clear flag whenever it runs with no open wound (see [Bolt visuals](combat.md#bolt-visuals)).
- **Unknown**: while no wound is open but bleeding (medical +0x78) is positive, `FUN_14064d800` bandages an extra time and lowers it
  by q x 0.01 x dt; it is recomputed every medical tick, so Meitou leaves it out.
- **dt** (**Verified**, `FUN_1405cf130`): the task update gets the character's update time `+0xc4` = the scaled frame time `DAT_142133794` (0.01 when not positive) plus the time summed while the character was not visited (`+0xc0`, cleared), passed on by `FUN_1403563a0`; so its long run is the scaled frame time once, without the medical clock's extra visits ([Time](#time)). Meitou: `FirstAidSystem.Apply`, `MedicalState.CloseWound` / `Treat`, `dt = TickSeconds`.

**Observed** (a save's player character, its MEDICAL_STATE): injured parts have flesh + bandage ≈100,
stun0 and bleeding0; the wounds are already treated. First Aid has nothing left to bandage;
the HUD's yellow layer shows the treated damage awaiting passive recovery.

**Observed** (play, 2026-10-21): a first-aid order (self included) given to a character without a medkit is refused before
any movement or animation, with the bubble "I don't have a medkit." Whether a squad mate's kit nearby or a robot repair kit
avoids the refusal: the kit search ([below](#first-aid-update)) reads only the medic's own inventory and backpack, so a squad
mate's kit should not (**Observed**: the same vtable slot). Meitou: the order's check (`FirstAidSystem.CanRun`) and the running treatment (`KitOf`) use this search alone (`OwnKit`), so a medic whose kit runs out stops, with no line, even when the patient or a mate carries one (#1407).

**Verified** carried person adds CONSTANTS weight30, independent of body/race/inventory.
**Verified** in game (1.0.65, scripted harness, issue #45; strength -20..45, W 15/16.4/46.4 kg, torso wounds, hunger):
capacity C=1.2*s+15, unrounded, s = strength through its whole stat multiplier (hunger too, floor 0.1); encumbrance
clamp((C-0.05W)/(0.95W),0,1), both clamps seen, W includes a carried person. Stored at CharStats+0x190, the return of
`FUN_1408838b0`. **Observed**: it affects speed, hunger, XP/dodge (consumers not checked in game).
Weapon inventory weight multiplier0.5; backpack effect scales contents.
**Verified** ITEM `stackable` is integer capacity,1 means one per cell; bolt items use charges
for shots. Gear/container/map/crossbow/limb item types cap1. Other stacks use
trunc(max(base,section-min)*section-mult); a section flag forces base1 (flag scope unknown).

### First aid need score

**Verified** (decompile of the aggregates `FUN_140644e60`, read through `scoreFirstAidNeed` `FUN_140643ca0`; constants read from the exe). Medical `+0xac` (organic) and `+0xa8` (robot) are recomputed with the other aggregates;
a dead patient reads -0.1 (`DAT_1416bc158`). Per part pct = 100 / M x (flesh + bandage) (M as [part state](#per-part-state-medicalsystemhealthpartstatus)). Organic parts (no robot race, no fitted limb) and robotic ones are taken apart,
each with the least pct over its vital parts (`+0x32`) and over all of them (the organic minimum is `worstDamage` +0xa4); each x 0.01, 1 above 0.999. need = max(0.5 x (1 - worst), 1 - worst vital). The blood term
(1 - blood / max blood) x max(0, bleeding `+0x78` - 1.5 x extra blood loss from bodyparts) x 10 replaces it, for a robot race in the robot score and otherwise in the organic one, when larger and above 0.2. Here `extra blood loss from bodyparts` is the character's per-tick stump blood-loss sum (`MedicalState.ExtraBloodLoss`, 0 with no bleeding stump — not the global `CONSTANTS` value `1.0`). Everything bandaged
is 0. The player's quick right click and the medic finders treat above 0.01 (`DAT_141682ad8`) as needing aid. Meitou: `MedicalState.FirstAidNeed`; the snapshot's `NeedsAid` / `NeedsRobotAid` are these tests, for every character.

### Splints

**Verified** (disassembly of `FUN_140646400`, `FUN_140649d50`, `FUN_1405988e0`; Splint Kit records in gamedata.base). A splint kit is an
ITEM with `item function` 2 (Splint Kit q20, rebirth.mod q25; Advanced Splint Kit q50; 100 charges). A splint raises a part's rig, which
counts as health in the fraction, the down (h-s+rig<0) and sever tests, so a splinted broken leg walks again (leg speed reads the fraction).
- `needsSplint`(X): patient not dead, race not `is robot`, some non-vital part with rig<b, (h-s+rig)*1.05<50 and rig+1<trunc(X). The
  menu asks with X=50 (verb "Splint Injuries", task 249 "Splinting"), a medic with min(medic, kit quality). Robotic limbs are not excluded.
- Update: t=min(medic skill, kit quality)*0.01, cap=1-trunc(t*-100), t in float and the product rounded to float, so quality 20 caps at 20 (**Verified**, `MULSS`/`CVTSD2SS` at 0x140649ddb..e1b). The first non-vital part in part order with h-s+rig<50, rig<s+b,
  rig<cap gets rig+=lerp(1,15,t)*medic speed mult*dt, clamped to s+b and cap; so only bandaged or stunned damage can be splinted.
  The kit drains like a medkit only when rig was added (`FUN_140644250`, once per update, no faction test); medic XP (stat 9) each update
  that a kit is held (`FUN_14034ef20`, **Verified**). Ends when no part qualifies.
- No time decay and hits do not touch rig. **Observed** (`FUN_14064f5c0`): once h-s+rig>50, rig=max(0, 50-(h-s)).
- Kit: the rig task takes a splint kit (function 2) from the medic's own inventory or backpack by the [kit search](#first-aid-update),
  keeps it until empty, removes it then and searches again; with none left the task ends with no line (event 22 only for an invalid found kit, as
  in [Kit search](#first-aid-update)) (**Verified**, `FUN_14034ef20`, `FUN_14032dff0`).
- Order 249 refuses without such a kit ("I don't have a splint kit."). The job 250 "Splint Rigging" (finder `FUN_14099e240`, may pick the medic
  itself): [perma-jobs](ai-tasks.md#perma-jobs); Meitou runs it as a splint treatment (`FirstAidSystem.FindSplint`, the decision step's job).
- Meitou: `SplintOrder` (the Treat task with `TreatSplint`), `MedicalState.NeedsSplint` / `Splint`, `FirstAidSystem.OwnKit` (own kit,
  fewest charges); dt as for first aid. Both `Splint` and `SplintOrderDesire` pass the raw Medic stat (`FUN_14034ef20`, `FUN_14099e240`, **Verified**);
  XP only when rig is added.

### The stat list

**Verified.** Three independent places agree on the numbering: the editor's `StatsEnumerated` enum (names), the
per-stat accessor `FUN_140884190` (stat number to `CharStats` byte offset, a switch), and the stats save writer
`FUN_14064a8f0` (offset to saved field name; read back by the loader `FUN_14064b6a0`, which stores at the same
offsets). **Verified** (`FUN_14064b6a0`): a saved character without a `lockpicking` key loads it as `thievery` x 0.5, and one without `toughness2` loads toughness as its `defence` (+0x90 = +0x124); with the key the stored value is used. Meitou: `CharacterStats.ReadSave`.
Stats are `float`s inside `CharStats`. The number is what RACE `heal stat`, `stats good<N>`,
`stats bad<N>`, BUILDING `stat used` and all XP code pass around.

| # | `StatsEnumerated` | STATS field / save name | `CharStats` offset |
| --- | --- | --- | --- |
| 1 | STAT_STRENGTH | `strength` | +0x80 |
| 2 | STAT_MELEE_ATTACK | `attack` | +0x120 |
| 3 | STAT_LABOURING | `labouring` | +0xe4 |
| 4 | STAT_SCIENCE | `science` | +0xe0 |
| 5 | STAT_ENGINEERING | `engineer` | +0xcc |
| 6 | STAT_ROBOTICS | `robotics` | +0xdc |
| 7 | STAT_SMITHING_WEAPON | `weapon smith` | +0xd0 |
| 8 | STAT_SMITHING_ARMOUR | `armour smith` | +0xd4 |
| 9 | STAT_MEDIC | `medic` | +0x98 |
| 10 | STAT_THIEVING | `thievery` | +0xac |
| 11 | STAT_TURRETS | `turrets` | +0x114 |
| 12 | STAT_FARMING | `farming` | +0xe8 |
| 13 | STAT_COOKING | `cooking` | +0xec |
| 14 | STAT_HIVEMEDIC | shares `medic` | +0x98 |
| 15 | STAT_VET | shares `medic` | +0x98 |
| 16 | STAT_STEALTH | `stealth` | +0xa4 |
| 17 | STAT_ATHLETICS | `athletics` | +0x94 |
| 18 | STAT_DEXTERITY | `dexterity` | +0x88 |
| 19 | STAT_MELEE_DEFENCE | `defence` | +0x124 |
| 20 | STAT_WEAPONS | no storage (the accessor returns a dummy slot) | n/a |
| 21 | STAT_TOUGHNESS | `toughness2` | +0x90 |
| 22 | STAT_ASSASSINATION | `assassin` | +0xb8 |
| 23 | STAT_SWIMMING | `swimming` | +0xa8 |
| 24 | STAT_PERCEPTION | `perception` | +0x8c |
| 25 | STAT_KATANAS | `katana` | +0xf8 |
| 26 | STAT_SABRES | `sabres` | +0xfc |
| 27 | STAT_HACKERS | `hackers` | +0x100 |
| 28 | STAT_HEAVYWEAPONS | `heavy weapons` | +0x108 |
| 29 | STAT_BLUNT | `blunt` | +0x104 |
| 30 | STAT_MARTIALARTS | `unarmed` | +0x10c |
| 31 | STAT_MASSCOMBAT | `mass combat` (save only) | +0x9c |
| 32 | STAT_DODGE | `dodge` | +0xf0 |
| 33 | STAT_SURVIVAL | no storage (dummy) | n/a |
| 34 | STAT_POLEARMS | `poles` | +0x118 |
| 35 | STAT_CROSSBOWS | `bow` | +0x110 |
| 36 | STAT_FRIENDLY_FIRE | `ff` | +0xf4 |
| 37 | STAT_LOCKPICKING | `lockpicking` | +0xb0 |
| 38 | STAT_SMITHING_BOW | `bow smith` | +0xd8 |

### Levelling (XP)

| Activity | Function | Effect (**Observed**) |
| --- | --- | --- |
| Hit landed (events 0 and 1) | `FUN_1408c6980` | **Verified** (decompile): `attack` (or `unarmed` when the stat-set kind at +0x1f0 is 5, still with the race's `map[2]`) gets 0.075 x skill-diff(own attack rating `FUN_140884ee0` vs the opponent's defence rating `FUN_140886290(x, 0)`) x `map[2]`; the current weapon skill (not for unarmed) gets 0.075 x skill-diff(skill x `map[20]` vs opponent defence), with no race factor in the gain; `dexterity` gets 0.075 x the attack's skill-diff x `map[18]` (unarmed too). Event 1 uses 0.5 (attack, dexterity) and 0.4 (weapon skill). Event 0 is a hit, event 1 a blocked blow (`FUN_14060a2f0`). Dexterity is also scaled by the weapon's (cut + pierce) / (cut + blunt + pierce) multipliers (CharStats +0x19c, +0x1a8, +0x1a0, set by `FUN_140897f30`), 1 when the sum is 0 and for fists; Meitou: `WeaponInstance.CuttingShare` |
| Attack defended (event 2) | same | **Verified**: `defence` at 0.25 of base with skill-diff(own defence rating `FUN_140886290(x, 0)` x `map[19]` vs the opponent's attack rating `FUN_140884ee0`) and no race factor in the gain; weapon skill at 0.1, skill x `map[20]` against the opponent's **defence** rating; with no weapon in hand the skill pointer (+0x1f8) is martial arts (`FUN_140897f30`), so a blocker with its fists trains that. No attack or dexterity gain |
| Being hit (event 4) | same | `defence` 2.0 of base (**Verified**: the stat written is the CharStats slot +0x124, the same slot event 2 uses for `defence`, and [combat.md](character-stats.md#stats-and-xp) lists the same); for stat-set kind 5 (fists: unarmed, or the right arm out) `dodge` instead, through `FUN_1408c6360` with k 0.8 (row below), and `toughness` = 0.075 x `xp rate toughness` (1.33) x skill-diff(own, other) x `map[21]`, own = toughness x CharStats `+0x34` (the stat scale), other = cut + blunt + pierce + stun of the packet the hit carries (**Verified** `FUN_1408c6980`; callers the melee hit `FUN_1404394f0`, its copy of the blow's packet, and the bolt hit `FUN_140439c90`, pierce only; that the melee packet is the powered one is **Observed**). Meitou: `XpService.Combat` `damageTaken`; the hit also pays the per-damage gain below |
| Dodge | `FUN_1408c6360` | **Verified** (decompile; its only callers): `dodge` (CharStats +0xf0) rises by 0.075 x k x the encumbrance factor (+0x190) x `map[32]` x skill-diff(effective dodge `FUN_140885190` with its guard flag, the attacker's rating `FUN_140884ee0`); k 0.4 when the defence start (`FUN_140609290`) picks a dodge technique, 0.8 when it picks none (a failed roll), when a stumble break-out roll fails (`FUN_1406085e0`) and when a kind-5 fighter is hit (event 4). A dodged blow itself gives the defender nothing. Meitou: `XpService.Dodge`, `CombatSystem.DodgeXp` (`DodgeXpEffect` from the defence start and the break-out) |
| Blow dodged (event 6, the attacker's: `FUN_14060a2f0` for outcome 0) | same | **Verified**: `attack`/`unarmed` 0.25 with skill-diff(own attack rating `FUN_140884ee0` x `map[2]` vs the opponent's defence rating `FUN_140886290(x, 0)`) and weapon skill 0.1 against the opponent defence; no defence or dexterity gain |
| Strength tail of every event | same | `strength` rises by `core(0.075 * 0.55 * 2*xp rate strength * map[1])` scaled x0.4 for event 2, x0.1 for event 4 (1 for events 0, 1 and 6, **Verified**), and by the weapon-weight factor below; for unarmed (kind 5) the weapon-weight factor is replaced by (1 - encumbrance factor) |
| Own punch (attacker) | `FUN_1408c68e0`, called only from `MedicalSystem::punchSomething` `FUN_140666780` | **Verified**: 0.075 x k x `xp rate toughness` x `map[21]` x Global damage multiplier; k by hit material: 0.25 for 1 (metal), 0.5 for 5 (blocked), else 0.05. A hit taken does not call it ([punch self-damage](combat.md#punch-self-damage)) |
| Skill-diff(own, other), every row above | `FUN_1408c5fa0` (callers `FUN_1408c6980`, `FUN_1408c6360`) | **Verified** (disassembly; the decompile loses the ending): 1 + (other - own) x 0.01 x 100 / K, K `skill diff xp 2x bonus` (10) when own <= other, else `0x penalty` (25), held to 0.1..6 (NaN gives 0.1); x (1 + (n - 1) / 10) for n > 1, n the XP owner's own engaged list plus last frame's refusals (CombatClass +0x200, +0x210/+0x214); held to 0.01..10. Meitou: `XpService.SkillDifferenceFactor`, n `CombatSystem.FightersAt` |
| Toughness when a hit leaves a vital part under 0 | `FUN_1408c6720` (from the part damage `FUN_14064f300`, unless its fourth argument is set) | **Verified**: core(0.075 x `map[21]`) (`DAT_142134edc` = exp gain multiplier x 0.1, set in `FUN_1408c6980`) |
| Toughness on an ordered get-up (`Task_GetUp` start `FUN_14033ca10`) | `FUN_1408c6780` | **Verified**: core(f x (n + 10) x 0.075 x `map[21]`), f the HUD's Toughness XP multiplier ([ui-screens.md](ui-screens.md#4-hud-mainbargui): 1, +1 left arm crippled, +2 right arm, +2 `bloodlossTrauma`, +2 always since `worstDamage` < 15), n the sensed `numEnemies` (SensoryData +0x94), only when the player ordered the get-up, something is sensed and no conscious ally ([ragdolls](ragdolls.md#playing-dead)); dialogue events 0x17 to 0x19. Meitou: `XpService.ToughnessFromGettingUp` (events not sent) |
| Toughness from losing a limb | `FUN_14064edc0` via `FUN_1408c7310` | generic entry with dt 1, amount 300 into stat 21 (a large one-off gain) |
| Weapon-weight strength factor | `FUN_1408838e0` / `FUN_1408839a0` | `min strength xp mult` (0.1) + clamp((weapon combat weight - strength x injury multiplier) / `weight strength diff 1x` (20), 0, `weight strength diff max` (1)); stored at +0x184. `FUN_1408866b0` passes `CharStats +0x228` (`Sword +0x230`, without `weapon inventory weight mult` or `weight mult`); `FUN_1408839a0` divides by `weight strength diff max` before clamping to `[0, 1]` for combat speed |
| Strength from carrying | `FUN_1408c60c0` (from the movement tick `FUN_1408c6660`) | (1 - encumbrance factor)^2 capped at 0.5, x2 while carrying something (Character +0x388, the `carryingObject` handle's type, is not 11 NULL_ITEM; KenshiLib 1ce4a16, **Observed**; Meitou: carrying a character), x `xp rate strength from walking` (0.5) |
| Athletics (moving) | `FUN_1408c6660` | **Verified** gate (`FUN_140660dc0`): player faction only, not fight steering (movement mode 1) or swinging (+0x37c), moving faster than 2 (walking trains too). The mover runs only for a character not carried or ragdolled and not in a bed or cage (`FUN_1405d00b0`, Character update vtable slot 80: `FUN_1407d1440` false and `+0x2f8` 0; [medic jobs](ai-tasks.md#medic-jobs)), so a body on a carrier's shoulder trains nothing, awake or not. `FUN_1408c5ec0` (the encumbrance factor, x1.5 when the speed is over 80% of the run value V, not the current maximum) x `xp rate athletics` (stored 0.5) via the generic entry, with strength from carrying; in deep water only swimming (stat 23): 5, or 10 when carrying. Cadence (**Verified**, `FUN_140786e30`, `FUN_1405d00b0`): the mover trains once per periodic update (8 characters a frame, round robin over the list) over Character `+0xcc`, the frame time summed since the last one, so with N listed characters a gain covers about N/8 frames. One frame's gain of a high stat is under half a float step and rounds away: per tick at 30 Hz strength from carrying stalls near 82.5 (issue #1968, Verified on its save: 85.55 stood still, with turns of 14 ticks for 105 characters it rose 7.8e-5/s). The original stalls likewise where few characters are listed. Meitou: `BodySystem.MovementXp` on `MedicalTimeBudget`'s periodic turns (the Attack task stands for steering and swings; `RagdollSystem.IsRagdoll`, `InSomething`) |
| Stealth (sneaking) | `FUN_1408c65a0` (from the sense update `FUN_1408586d0`) | continuous entry into stat 16 with amount 0.2; 1.5 when observed and a watcher is noticing or detecting, 0.9 when observed but none is; observed (**Verified**, disassembly of `FUN_1408586d0`) is an enemy sensed (`SensoryData` `+0x94` above 0), slave state 1, a pending crime (`+0x148`) or standing in a building of an allied faction (relation 50 or more) that is not public (vfunc `0x290`), so a neutral's look leaves the rate at 0.2 (**Verified** in 1.0.65 with the Kenshi harness, the stored rate read while sneaking: 0.2 near seven neutral Drifters and among the guards of Stack, 0.9 and 1.5 beside Fogmen, 5 runs each); x0.1 when not moving (the 5th argument is the moving flag); 0 when down (KO, dead, carried) or in a bed or cage. Gates (`FUN_1408586d0`, **Verified**): the player's faction only, sneaking, someone sensed (enemies + neutrals, or a valid watcher of the last 4 s, `DAT_14168bf24`), and moving, a hostile targeting it, or Character +0x148 (the pending crime code, [ui-screens](ui-screens.md); **Observed** reading of field [0x29]); a pending crime also forces the 'observed' argument. Time (**Verified**, `FUN_1405cf130`, `FUN_140786e30`, `FUN_1405c7d40`): the sense update passes Character `+0xc8`, the medical clock's sum, which the medical turn (`FUN_1405c7d40`) clears after the frame's update has read it (the job runs after the loop, **Observed**, [game loop](game-loop.md#the-character-update-budget)); a frame pays the time since the last turn, its own included, and a turn's frame its extra time too, so with a turn every P frames the mean is ((P + 1) / 2 + 1 / P) x dt: 2 for P 1 and 2, 2.33 for 3, 2.75 for 4. Meitou: `BodySystem.SneakXp` on `BodySystem.SenseTime` (sensed = `SenseBlock.Enemies + SenseBlock.Neutrals > 0` or a watcher, checked before anything resets `StealthFactor`; the rate `BodySystem.PaidExposureOf`; a sneaker standing still gets XP only with a pending crime and someone sensed/watching, at x0.1; the building case, which also pays one standing still, is not modelled; held, carried, down, bed and cage already pay nothing). Resets the exposure factor +0x174 to 1 (**Verified** literals). The rate is stored in +0x170, which is the Stealth tooltip's `XP rate:` (`FUN_1408c73e0`, **Verified**); Meitou shows the exposure's rate from `BodySystem.PaidExposureOf`, the one its XP pays at (no x0.1 for standing still, which the original's stored rate carries) |
| Stealth (heard check) | `FUN_1408c7330` (from hearing `FUN_140857500`) | generic entry (stat 16), dt 1 (`DAT_14167c308`), amount (2 if a + 2 if b), x20 (`DAT_141683188`) if heard, times the exposure factor `+0x174` (**Verified** `FUN_1408c7330`), then the factor x0.7 (`DAT_1416ae650`); amount 0 when the character is down, carried or in a bed or cage (the factor still falls). `FUN_1408c65a0` resets the factor to 1 (the sneak update, player faction only: any other character's factor only falls). Reached by a check of `canHear` `FUN_140857500` (**Verified**, its end): not by a pair that both belong to the player, a cooldown replay, a building-rule refusal or the sure hearing of a fighter in the listener's place; the heard character must be in stealth mode (`Character::isStealthMode` `FUN_1405c9750`: sneaking and not in combat mode), or in posture 1 or 2, staying low or crippled (`FUN_1406643d0`, **Verified**, disassembly; Meitou `MedicalState.Prone`), and its noise range above 0; a miss reaches it too (heard 0), at any distance the listener gathers. Walking or running trains nothing (**Observed**, 1.0.65 through the harness, the factor `+0x174` read about 9 times a second: walking to and fro near seven Drifters it stayed 1 in 6 runs of 20 s, near seven Fogmen in 3 of 3; the same people sneaking there took it below 1 in 10 of 10 and 4 of 5 runs of 30 s). a = the listener regards the heard as an enemy (slot 125 `FUN_14079c950`). b (**Observed**): the heard stands in the building of the listener's home handle unless that building is public and a squad byte `+0xe8`  is clear, or the heard is in a bed or cage; else b = the heard is a slave (status 1, `FUN_1405c8aa0`). Not gated to the player's side. Meitou: `AggroSystem.Roll` emits the check, `AggroSystem.HearingXp` sums it into `CharacterCold.HearingXp` (factor `StealthFactor`), `BodySystem` pays it; the factor and the pending XP are not saved (no loader writes `+0x174`, **Observed**); every look's sense of an unseen character makes the check; a is `AggroSystem.Regards` or a fight between the two, and the byte `+0xe8` is read as clear |
| Lockpicking | `FUN_1408c62e0` | stat 37 gains 1.2 x `map[37]` on success, 0.24 x on failure |
| Engineering | `FUN_1408c6250` | stat 5 gains `0.02 * dt * 0.75 * map[5] * 0.75`, dt the update time `+0xc4` (building `FUN_14034a440`, dismantling `FUN_1403518c0`, **Verified**) |
| Medic | `FUN_1408c6130` | **Verified**: `dt / T * 0.75 * map[patient race's heal stat]` added straight to the stat (no core curve, no cap); T = lerp(`XP rate medic 1`, `XP rate medic 99`, skill x 0.01) (the ends' order from the field names; editor text "seconds of usage per point"); nothing when T <= 0 |
| Mass combat | `FUN_1408c5e80` | **Verified**: +0x9c rises by 0.75 x 0.05 per call, straight; one caller, the answer to a slot ask `FUN_140666a30` ([combat](combat.md#attack-slots-and-circling): the asked character's, while stumbling or fighting; nothing reads the stat; not called in Meitou) |
| Other crafting and machine skills | callers of `FUN_1408c7250` / `FUN_1408c7310` | `FUN_1408c7250(stat)` picks a per-stat base `amount` and calls the generic entry with a global float as `dt` (`DAT_142133794`, the game-speed-scaled frame time, the third time value of [game-loop.md](game-loop.md#the-three-time-values)): 0.5 by default, thievery and lockpicking 0.1, turrets 1.0, perception 3.0, farming 0.75, crossbows 1.2 (**Observed**; the farming and crossbows values come from a switch fall-through, 0.5 x 1.5 and 0.8 x 1.5). Callers (**Verified**, a scan of the decompile): operating a machine or seat (`FUN_14035bc90`), the ranged reload (`FUN_140437ce0`: the weapon's stat, crossbows or turrets, and dexterity) and aim (`FUN_140438c70`: perception and the weapon's stat). `FUN_1408c7310(stat, amount)` is the same with dt 1 |

Meitou ("Squad XP" and "Others' XP", Advanced settings, 1x; not the original's): `BodySystem` sets `CharacterStats.XpRate` on each body step, the squad rate for the player's characters and faction, the other for everyone else. `CharacterStats.Gain` multiplies an amount the core would take by it, held to 20 so a multiplied gain is never dropped, and gives no raise to a stat at or past the gain's cap (a training dummy's level stands); Medic multiplies its time (a raise only below 100), Mass combat its step. A rate below 1 always applies; 0 stops XP. Squad XP opens to a slider per skill (the 33 of the skills window, `SkillXp`, saved by STATS field name in `meitou.user.json` `squadSkillXp`): a skill given its own rate takes it in place of Squad XP (`CharacterStats.SkillXpRates`, by storage, so hive medic and vet follow Field medic); one at the slider's left end (a quarter below 0, so the arrow keys step to 0) follows Squad XP; Mass combat and a code mod's skill always take Squad XP.

#### XP below a float step

**Verified** (`FUN_1408c5df0`): the core adds amount x ((cap - stat) / cap)^2 to the stat in float, so a gain under half a float step of the stat
(2^-18 from 64 to 128) rounds away and each continuous source stops rising where one call's gain gets that small. What one call pays (**Verified**, decompile):
- one frame's scaled time `DAT_142133794` (real dt x speed, the dt at most 0.05): operating (`FUN_1408c7250`), the training dummy (`FUN_140297530` ->
  `FUN_1408c64f0`), a meal's toughness (`FUN_1404356f0`);
- the update time `+0xc4`, one frame's time plus what gathered unvisited ([game loop](game-loop.md#update-time-off-screen)): engineering;
- the medical clock's sum `+0xc8`: sneaking; the periodic update's sum `+0xcc`: athletics, strength from carrying, swimming (their rows above).

Meitou pays the original's frame at 30 fps: at 1x each tick (1/30 s), at 2x and 5x once every 2 or 5 ticks with their time (`World.FrameSeconds`
on `World.FrameTick`; the update budgets run on that tick too, so movement and sneak XP follow, [speed steps](../simulation.md#speed-steps)). So its
stops are the original's at 30 fps at every speed; at 60 fps the original stops lower. A 15 Hz step ([Slowshift](../dedicated-server.md#server-config))
pays 2/30 s at 1x, so there the stops are the 2/30 s column's. The stops at race multiplier 1 and the cap 101 (float32
arithmetic of the core, **Verified** by computing every float; a multiplier under 1 lowers them, one over 1 raises them: operating at 2 stops at
92.17 at 1x):

| Source (amount) | 1/60 s | 1/30 s (Meitou 1x) | 2/30 s (Meitou 2x) | 5/60 s | 5/30 s (Meitou 5x) |
| --- | --- | --- | --- | --- | --- |
| sneaking unobserved (0.2) | 73.1 | 81.3; 87.1 on 2 ticks (a medical turn every tick) | 87.1 | 88.5 | 92.2 |
| sneaking near / seen (0.9 / 1.5) | 87.8 / 90.8 | 91.7 / 93.8 | 94.4 / 95.9 | 95.1 / 96.4 | 96.8 / 97.8 |
| thievery, lockpicking (0.1) | 64.0 | 73.1 | 81.3 | 83.4 | 88.5 |
| operating, reload dexterity (0.5) | 83.4 | 88.5 | 92.2 | 93.1 | 95.4 |
| engineering (0.5625) | 84.4 | 89.2 | 92.7 | 93.6 | 95.7 |
| farming (0.75) | 86.6 | 90.8 | 93.8 | 94.6 | 96.4 |
| turrets / crossbows (1.0 / 1.2) | 88.5 / 89.6 | 92.2 / 92.9 | 94.8 / 95.3 | 95.4 / 95.9 | 97.1 / 97.4 |
| perception (3.0) | 93.8 | 95.9 | 97.4 | 97.8 | 98.7 |
| a meal's toughness (10) | 97.1 | 98.2 | 99.0 | 99.2 | 99.8 |
| training dummy (2; cap 6 / 11 / 16) | 5.9 / 10.7 / 15.5 | 5.9 / 10.8 / 15.7 | 5.9 / 10.8 / 15.8 | 5.9 / 10.8 / 15.8 | 6.0 / 10.9 / 15.8 |

Medic (added straight, no curve) does not stop this way; a per-event gain (0.075 x its factors) only near 100.3 at factor 1.

### Effective stats: injuries and hunger

**Verified** (disassembly of `FUN_1406457e0` jump table at `0x140645cf8`/`0x140645cb4` and `FUN_140644b90` at `0x140644cf8`/`0x140644ce8`, plus
in-game check #46 [above](#stats-and-xp)):

| Stats | `limb` | h0 | l0 | f0 | p0 | extra |
| --- | --- | --- | --- | --- | --- | --- |
| strength (1) | A x T | 0 | 0.75 | 0.1 | none | |
| melee attack (2), unarmed (30) | A x T | 0.75 | 0 | 0.7 | none | |
| labouring, engineer, weapon smith, armour smith, farming, bow smith (3,5,7,8,12,38) | A x T, x0.01 if both arms disabled | 0.5 | 0 | 0.25 | 0.25 | |
| science, robotics, cooking (4,6,13) | Hd (falls through into the medic row) | 0.6 | 0.4 | 0.25 | 0.25 | |
| medic, turrets, hive medic, vet (9,11,14,15) | Hd | 0.6 | 0.4 | 0.25 | none | |
| thievery, lockpicking (10,37) | A, x0.01 if both arms disabled | 0.75 | 0.4 | 0.25 | none | |
| stealth (16) | A (unreached: [effective stealth](#effective-stealth)) | 0.9 | 0.9 | 0.8 | none | |
| athletics (17) | 1 | 0.7 | 1 | 0.5 | none | |
| dexterity (18) | A x T | 0.7 | 0 | 0.4 | none | x CharStats+0x44 if requested |
| defence (19) | A x Hd | 0.75 | 0 | 0.8 | none | |
| assassin (22) | 1, or A x0.01 if both arms disabled | 1 | 0 | 0.5 | none | x CharStats+0x40 |
| swimming (23) | A x T | 0.5 | 0 | 0.01 | none | |
| perception (24) | Hd | 0.6 | 0.5 | 0.33 | 0.25 | x `FUN_1406439f0` |
| crossbows (35) | Hd | 0.6 | 0.4 | 0.25 | 0.5 | x CharStats+0x50 |
| friendly fire (36) | Hd (falls through into the perception row) | 0.6 | 0.5 | 0.33 | 0.25 | x CharStats+0x50, x `FUN_1406439f0` |
| katana, sabres, hackers, heavy, blunt (25 to 29) | | | | | | x CharStats+0x48 only |
| all others (toughness, ...) | | | | | | 1.0 |

### Hunger and starvation

The medical object holds a **hunger level** (`+0x60`, 0 to 3, the UI shows level x 100 as "Hunger") and a
**stomach buffer** (`+0x64`, food waiting to be digested). A new character starts at 3.0 (constructor
`FUN_1406409f0` and `FUN_1406464c0`). **Verified** thresholds (the comparisons against 2.0 and 1.0 in the status
panel `FUN_14088a8f0`, the hunger term of the stat multiplier `FUN_1406457e0` and the speed factor
`FUN_140644d30`, and `../animation.md`'s starvation shape reading the same float):

| Hunger level | State |
| --- | --- |
| 2 or above | well fed, no problem |
| below 2, at or above 1 | stat penalty (`MedicalState.StatPenaltyBelow`) and up to half movement speed; the panel says "Hungry" when the stomach buffer is empty and "Malnourished" ("fed and slowly recovering") when there is food in it (**Observed**; the panel also needs `worstDamage` of at least 0.7) |
| below 1 | "Starving": the character passes out below a toughness-dependent point; dies at 0 |

**Verified** (decompile of `FUN_14088a8f0` and `FUN_14064da70`): the HUD word reads the live hunger with a strict `< 1`, no margin or
hysteresis, and a slave's [free food](#free-food) floor is the same 1, so a slave starving and wounded hovers across it: the word alternates
"Starving" / "Wounded" as in Meitou (#756). **Verified** in game (1.0.65, harness, vanilla Slaves start at hunger 100, unwounded):
the word read "Starving" in 63 of 120 frames and "Hungry" in 57, alternating frame to frame at 1x and 5x. With Fixes "Steady slave hunger"
(`World.HungerFloorFix`, on by default, [optional-fixes](../optional-fixes.md#slave-hunger-flickers-at-the-floor-756-1931)), positive hunger drain
stops at the free-food floor instead of dipping below it on every other tick.

### Starvation knock-outs

**Observed** (decompile of `reassessCollapseMode` `FUN_140649320`, `isHungerKO` `FUN_140644320`, read by a PC session on 1.0.68; not
tested in game). The periodic medical update (`FUN_14064da70`, a few characters a frame) rebuilds the knock-out state each visit; one source is
`isHungerKO`:
- Hunger below 0.1: true on every visit, so the character stays down until fed (and dies below 0).
- Hunger from 0.1 up to the starvation point (`FUN_140657620`, (100 - lerp(10, 85, T) x f) / 100, T = toughness x stats multiplier / 100
  unclamped, f 2 with food in the stomach, else 1): true only once the limiter has run out (game hours since the stamp `+0x150` x 60 above the
  length `+0x158`, game minutes), which re-arms it: stamp = now, length uniform 1 to 40 game minutes. Neither field is saved (zeroed on
  construction), so the first test after a load passes. Pulses fire while the character lies down too.
- While true the character is knocked out, and a KO timer (`+0xa0`) under 1 is set to lerp(60, 10, T) x uniform(0.25, 2) seconds of medical
  time (15 to 120 s at toughness 0, 2.5 to 20 s at 100), written directly, not through `startKnockoutTimer`.
- Every caller of `isHungerKO` can re-arm the limiter, the status panel (`getMedicalGUIData` `FUN_14088a8f0`, twice) and `applyDamage` among
  them. Meitou does not copy that side effect.

Meitou (`MedicalState.StarvationKo`, `HungerKo`, `StarvationKoSeconds`): tested on every medical tick (the original's periodic cadence is not
modelled); the limiter is a countdown in game minutes, not saved; waking (`TickUnconscious`, `Recover`) also needs hunger at or above 0.1.

### Eating

**Verified** (decompile of `FUN_1405d29c0`, `FUN_1405d0780`, `FUN_140748d70`, `FUN_1405c7f70`, `FUN_1405c9d90`,
`FUN_14042ee50`). The character update (`FUN_1405dc650`, vtable +0x2b0) runs the auto-eat each update; there is no
eat task, animation or player command (a right click on food does nothing, [ui-screens](ui-screens.md)).
- **Wants food** (slot 0x340): a character of the player's faction or a slave (status +0x1a0 = 1) always,
  anyone else below hunger 2.1. **Hungry**: wants food, stomach (+0x64) empty, hunger < 2.5.
- **Order**: an animal (slot 0x248) eats nothing while the squad option Feed Animals (+0x114) is off. Hungry:
  own inventory, then the worn backpack's. Else, for a character of the player's side (`FUN_140856bc0`) with
  an empty stomach, hunger < 2.25 and Share Food (+0x115) on: the backpack of each squad member (squad order)
  within 200 units. Knocked-out characters eat too (the status text "You have passed out from starvation. You
  have food though...").
- **Choice** (`FUN_140748d70`): first `item function` 15 ("Possibly Edible": raw meat) the race eats (RACE
  `special food` lists it, or any for an animal), then 3 (food). Score: opened (charges +0x118 below full
  +0x114) (2 - charges/full) x 1000, else full / 100; the highest wins. Death items of a living owner skipped.
- **Bite** (`FUN_1405d0780`): n = min(charges, 300 - hunger, 50) (a limb, function 17: 30, eaten whole); the item
  loses n and goes at 0; stomach = n / 100; "Ate {1}" floats 15 up (white, alpha 0.9); Wwise switch
  Consume=Eat and `Character_Consume` within 200 units of the camera. The stomach then digests (hunger tick).
- Food records do not stack (`stackable` 1 on all 15 base food items, **Verified** by probe). `vampiric`
  (spiders, land bats, skimmers) is read only by the loader here; it concerns eating downed bodies.
- AI slot 25 (`FUN_140597d30`, the AI's eat desire): 0 unless hungry (`FUN_1405c7f70`, above) with hunger <= 2.4; then 0 while AI +0xb0
  (threat to it) is above 0; else 0.1 when +0xb4 (threat to its allies) > 0 and hunger < 1.2, 0 above; else 1 with no food (types 15, 3) in the
  inventory's own list (`FUN_1403344c0`, the bag not read), else 0. It reads no Feed Animals option.
- Meitou (`FeedSystem`): the look runs every 30 ticks (engine choice), and at once for a character a food run hands food to (244's take,
  259's fetched or looted food; `FeedSystem.EatNow`), as the original, which looks on every update, bites it before a job can move it. **Observed**
  (#2876): with a "Hauling to" job on the store it took from, a hungry character put the food back the next tick, unbitten.
- **Mouth** (**Verified**, decompile of `FUN_14034f340`, `FUN_1405d0b50`, `FUN_1405c8240`, `FUN_1405d0d20`, `FUN_1405dc650`; the attach point is the string `mouth`,
  `FUN_141534950`). Only a **limb** (item function 17, item `+0x124`) picked up by an animal (vfunc 0x248 non-null) goes to the mouth; any other item, and a limb picked up
  by a person, goes into the inventory (the pickup task, below). Taking it: the limb held before is let go (`FUN_1405c8240`), the new one is flagged held (`+0xd8` = 1), attached to the
  `mouth` point and the time is stamped (`+0x6e0`). With no `mouth` point (looked up by name in the character's attachment points) nothing happens: the other branch bites only what
  `FUN_14042ee50` calls edible (function 3, or 15), never a limb, so the limb stays on the ground and the pick-up task (`Task_Pickup`, row 3, which registers animals: category 0x20) ends
  without a sound or message (**Verified**, decompile of `FUN_1405d0b50`, `FUN_14042ee50`, `FUN_14034f340`). In base data only a player's pick-up order reaches it (goal 277 is on
  the two races with the point); a mod race with 277 and no point would walk to the limb again and again.
  The attach (**Verified**, decompile of `FUN_140535d50`, `FUN_14052d850`, `FUN_140537690`, `FUN_14052d480`, `FUN_140536210`): the race's attachment point named `mouth` gives the bone and
  offset, the item's `mesh` (`mesh female` on a female look) is attached to that bone (`attachObjectToBone`, as a weapon), and an attached ITEM gets its item's slot 0x360, which for `SeveredLimbItem` is the
  `SeveredLimb` material (`FUN_1400cf490`, [blood-decals](blood-decals.md#on-the-body-and-on-severed-limbs)): it looks as on the ground. Only Bonedog and Boneyard Wolf have the point
  ([phs](../formats/phs.md#how-kenshi-uses-attachment-points-verified-decompiled)). While the mouth is full, the character update (`FUN_1405dc650`) does nothing else about food (no auto-eat, no Feed Animals check), and t = game minutes since the stamp, f = slot 0x398
  (the age, [animals](animals.md#ageing)): an animal with f > 0.9 of the player's faction (`FACTION +0x250`) eats when the stomach (+0x4bc) is empty and hunger (+0x4b8) below 2.6, or at t > 15;
  any other eats when the stomach is empty and t > 45, or at t > 60 + 120 x (1 - f). Eating clears the mouth, the flag, and bites the limb (whole, 30).
  The goal that sends an animal to a ground limb is 277 (`AI::findLimbOnGround`, [ai-tasks](ai-tasks.md#prisoner-fate-and-slave-rows)); Meitou runs it, and the player's pickup order also fills the mouth.
  Meitou (`FeedSystem.HoldInMouth`, `MouthDue`; `CharacterCold.Mouth`): as above. Drawn (`CharacterSnapshot.Mouth`, `GameHost.MouthOf`, `CharacterRenderer.AddMouth`) with the debris
  renderer's limb look and the cut character's skin tone (`CharacterCold.MouthTone`) at the posed `mouth` point. An animal without the point
  (`FeedSystem.HasMouth`: its look's attachment points; none without a look) leaves the limb (`PlayerSystem.TakeInMouth`). Engine choices: a held limb is neither saved nor carried
  across a load; it goes with the animal if the animal dies or is removed.
- **Food on the ground** (**Verified**, decompile): `Character::setupAI` gives every animal of a player squad goal 259 EAT_FOOD_ON_GROUND (priority 3, weight 0.5; it drops race goal 230)
  and every player character 243. 259's desire is AI slot 25 (above; the registration's stub jumps to it). Finder `FUN_14099a930`: pass 1 the nearest food it may eat (function 3, 15 for an animal or a race that lists it) on
  the ground strictly within 100 (3D) in its own location (building or outdoors), not behind a closed gate (`FUN_140597160`), accessible (`FUN_140597030`) and passing `FUN_140997d80`:
  an owned item must be of its faction, except for a looker whose status town (status `+0x88`) is a player faction's (its faction's `+0x250`), on an item outdoors or in a player-faction building. Pass 2, with none: the first sensed dead body (mask 0x10)
  not carried, not in a bed or cage, within 100, worked by no squad mate (`FUN_1402690e0`), reachable (both tests) and holding such food (`FUN_1407465d0`: function 15 the looker eats, plus 3);
  row 3 on that body is `Task_Loot_AI` ([NPC looting](carry-loot.md#33-npc-looting)). Meitou: 259 is a [captive goal](../simulation.md#captives) on the chooser's rung (`CaptiveGoals`:
  desire `FeedSystem.EatDesire`, finder `FeedSystem.GroundFood` then `FoodBody` over the sense entries in slot order; act-out row 3's pick-up, or the NPC loot of the body,
  `CaptiveJobKind.LootFood`, a goal's loot taking the NPC loot's path for a player-side looter too). Both passes skip food with no room for even one unit
  in the main grid or backpack, so it cannot block a limb that needs no space (`FeedSystem.CanFetchFood`, #3074).
  Meitou (Gameplay setting "Animals eat severed limbs", `World.AnimalsEatLimbs`; off in the Faithful look): with no food found by pass 1, a player-side animal with an empty mouth
  and Feed Animals on is also given the nearest loose limb (function 17) by the same tests (`FeedSystem.EatsLimbs`); one with a `mouth` point holds it as above, any other eats it
  where it lies on arrival, whole for 30 (`FeedSystem.EatOffGround`). The original's 259 takes no limb, so only the two mouth races (goal 277) ever take one.
  The player's bonedog with no bag picks up Raw Meat dropped beside it and eats it (**Observed** in the original, 2026-11-14). Meitou: fetched food (`CharacterCold.FetchingFood`), and the food 259's body loot takes (`CarrySystem.LootsToEat`), may go into the animal's
  [shut](animals.md#pack-animals) grid and is eaten from there (engine choice); with Feed Animals off it still fetches (slot 25 reads no option) but does not eat, so
  the carried food ends the want. It checks the food again on arrival (`FeedSystem.FreeFood`): after a load a shop slot claims its loose items only once its building is set up, so food that looked free
  can turn out to be the shop's.
- **Food from storage** (**Verified**, decompile; registration of 243 in `FUN_140319a60`, desire `AI` slot 26 → 24 → 25): 243's desire is 0 for an animal while a global
  byte (`DAT_142134690+0x114`) is clear, the byte the eating rule `FUN_1405d29c0` tests for animals, so the squad option Feed Animals (**Observed**: writer not traced); 0 outside a town (status `+0x88`); 0 in a town of another faction unless town slot
  88 (`+0x2c0`) holds for the player faction: the town's owner (`+0x10`) or a member of its `factionsResidentHere` set (`+0xe8`, KenshiLib 1ce4a16). Slot 24 itself adds the player
  faction to that set when a player-faction character stands indoors (`isIndoors` hand) in a building owned by a player faction in a town that is not one. In a town with occupiers
  (`+0x128`, the size of the `occupiers` set) while the character senses an enemy (`SensoryData::numEnemies` > 0): 0.2 inside the walls (`amInsideTownWalls` > 0), whatever its
  hunger; else 0 when the town has gates (`Town::hasGates`, `+0x3b0` set; always false for TownBase); else 259's desire (slot 25, above). **Verified**, decompile of `AI::vfunc_24`
  `FUN_14059bbd0` and the Town slots. The finder and the take (244, one item): [ai-tasks](ai-tasks.md#arrest-and-prison-rows).
  Meitou: a player-faction character's 243 is its own list's goal on the chooser's priority-3 rung ([decision step](../simulation.md#decision-step); weight 0.5 against
  Self preservation's 1), acted out as an NPC's (`TownGoals`' food run); the store is one owned by its faction in its own town or one where the player owns a house, its storages too
  (`TownDutySystem.FoodStore`; engine reading of the resident set, not tied to having stood in it; #762); the occupied branch as above (`TownExit.HasGates`: the gate set's rule,
  [condition 49](dialogue.md)). Without room for the item the take picks ([state 82](ai-tasks.md#statetype-ids)) its plan ditches first (114, 93); a take that moves nothing at the
  store fails and replans, with no ignore (`Task_grabOneFood` `FUN_140340850` sets the failed flag, whose handler `FUN_14050d080` clears the target, **Verified**). Food in the worn bag counts as carried, so one meal takes one item ([244](ai-tasks.md#perma-jobs)).
  With Fixes "Eat from a food store with a full bag" (`World.FullBagStoreEatFix`, on by default) a store that holds a meal counts as room for a hungry character, and a take that still moves nothing bites from the store (`FeedSystem.EatFromStore`); off keeps the room test ([optional-fixes](../optional-fixes.md#full-bags-cannot-eat-from-a-food-store)).
- Meitou: `FeedSystem` (checks every 30 ticks, engine choice), squad options `SquadAi.Feed` / `Share` (CAMERA
  bools `feed`, `share`, **Verified** reader `FUN_1403ebf50`; default on). `FeedSystem.CanEat` gates eating and food fetching on `!race.IsRobot`, or
  `race.HungerRate > 0` under Fixes "Hive Queens can eat" (`World.HungryRobotsEatFix`, on by default,
  [optional-fixes](../optional-fixes.md#hungry-robots-never-eat)).

### Free food

**Verified** (decompile of the hunger tick `FUN_14064da70` and slot 0x348 `FUN_1405c9ca0`). Each hunger tick,
before the drain: if the character's floor (slot 0x348) is above its hunger and its stomach is empty, the
stomach gets min(floor - hunger, 0.04). Nobody but the player has to feed anyone; NPCs hover at their floor.

| Character | Floor |
| --- | --- |
| animal (slot 0x248), only while the byte `142133599` (`GameplayOptions` +0x21, KenshiLib `animalsEat`) is 0: never, it is 1 in every game ([options](#new-game-advanced-options-that-change-these-mechanics)), so animals take the other rows and the player's animals get hungry. Meitou: no animal row | 3 |
| slave (status 1) | 1 |
| imprisoned (+0x2f8 = 2): held by the player's faction / free / escaped slave | -10 / 2 / 1.15 |
| player's faction | -10 (never) |
| anyone else | its platoon's +0x110: 3, or for a SQUAD_TEMPLATE with `malnourished` 1 + 1.2 x rand (`FUN_1407ee2d0`) |

Drain and digestion (same function): stomach empty: hunger -= dt/T x race rate x situation (`FUN_1408837a0`:
bed/KO/dead `bed hunger rate`; else in combat or moving (movement +0x24) 1 + (1 - e) `encumbrance hunger
rate`; else `CharBody::amIdle` (Character +0x650 AI -> +0x300 CharBody -> +0x70, KenshiLib 1ce4a16; set by `CharBody::update` `FUN_1405c6d20`
while the character has no current action) 0.8 (**Verified** in game, 1.0.65, issue #134: 0.8 read for a leader standing still with no job, the
drain 0.8/T a game hour, the HUD row `Idle: 0.80x`; knocked out 0.33); else CharStats +0x178 `currentOperatingMachineHungerRate`, the used BUILDING_FUNCTIONALITY `hunger rate` (chairs 0.66,
sit on floor 0.75, mines and sword training 1.2; **Verified** reader; written by `Task_OperateMachine`'s set-up `FUN_14035b430` from the building's `+0x3b0`
for every operator, real (87) or pretend (221), and set back to 1 by the task's `endAction` (Tasker slot 3, `FUN_140347350`), the only other writer of 1 found; **Verified**
decompile)); with food: moved = min(stomach,
dt/T x slot 0x390 x `fed recovery rate mult` x race rate). Hunger is capped at 3 before the update. The tick
is skipped while `DAT_142134690` +0x2f0 is set. Meitou: `MedicalContext.HungerFloor`
(`BodySystem.HungerFloor`; no floor in a world without data); Meitou: a character standing still out of combat on a machine it works, a chair, or (an NPC worker, goals 189 / 190) at its town building's work clip takes the functionality's rate (the original keeps it until the operate task ends, so also between strokes; Meitou's tasks end with the work); standing still out of combat with no task (`CharacterTask.Idle`, `BodySystem.AmIdle`) or sitting on Meitou's rest order (`L`, which the original lacks: engine choice) 0.8; standing still with
another task 1, the +0x178 default.
`amIdle` is written only by `CharBody::update` (`FUN_1405c6d20`, **Verified** decompile): cleared, then set when `currentAction` (CharBody +0x68, the running
task) is null, and left alone while the character is down (`FUN_1407d1440`: dead, or the animation state's +0x59 / +0x5a), so a knock-out keeps the value from
before it. A get-up is a task (65, queued by `FUN_1405d00b0` on waking and by the posture setter), so `amIdle` is clear during it: the factor is then the
+0x178 default 1 for a character standing still, which fits the 1.0 of the issue's first sample after waking (**Observed**; that the get-up animation does not
count as down is not checked). Meitou: `CharacterCold.AmIdle`, refreshed only while not knocked out or dead, and false while getting up.

### Corpses

**Verified** (decompile of `CharacterHuman::vfunc_29` `FUN_1405ccd90`, game clock `FUN_14066cc00` in hours). The
death time is set on the first update as a corpse. A corpse neither carried (+0x3d4) nor in a bed or cage
(+0x2f8 = 0) is destroyed ("corpse decayed") once more than 12 hours have passed; while held, the death time is
kept at least now - 6, so it lies 6 more hours once let go. Flies (**Verified**, same function): 4 game hours after death, while the area's weather has `affectCharactersType` 0 (none), the corpse of a non-robot race gets the effect
`Fly-Particle` (`55393-Newwworld.mod`) and the ambient sound `Corpse Flies` (`95425-sfx.mod`) and posts blood smell type 1 each pass ([perception](perception.md#blood-smell));
under a weather that affects characters it loses them (a weather record's `affect type`: dust storm and acid rain do, so a corpse in a storm has none and gets them when it clears). **Verified** (strings in the exe, `FindStrRefs`): the two record ids appear only in this function, which is slot 0xe8 of both the `Character` and the `CharacterHuman` vftables, so every kind of character gets flies (animals included), and nothing else does (no limbs, heads, meat or items). The effect is [`Fly-particle`](../formats/particle-universe.md) at the corpse's node. A corpse whose zone is not loaded is
destroyed at once ("corpse unloaded"), carried or not: the zone is the 64 x 64 grid cell of the corpse's x/z (`FUN_140a08b20`, `FUN_140a08ae0`: ZoneMap record 0x168 bytes from `+200`
of the zone manager) and "loaded" is its byte `+0xb1` (`FUN_140a090b0`; `+0xb0` = requested, `FUN_140a090d0`; `FUN_140a09360` = either). A position outside the grid is never removed.
Meitou (**engine choice**, `World.RequestedZones`): a corpse is unloaded once its zone is no longer requested or loaded, as [loose items](carry-loot.md#ground-items-and-zone-unload) go, not while the zone
is still loading: Meitou runs ticks while zones load, where the original runs none behind its loading screen, so the corpses a save makes (the player's dead, a body carried at the save) would go in the first tick.
No other test: nothing in the original ties a corpse to its squad, so a platoon unloading or despawning does not delete its dead.

**Which zones are loaded (Verified**, decompile of the zone manager, `DAT_1421349c0`): `+0xb1` is cleared by the unload `FUN_140a0a4f0` and set to 1 (with `+0xb0` = 0) for every zone of the load list
when the manager's state machine (`+0x1681d8`, `FUN_140a0f820`) goes from 4 (loading) to 5 (done). The list is filled by `FUN_140a0f080` (activate zone map, radius r, timer index, timer):
the zone and every neighbour within r. The camera feeds it: `FUN_140a0f590` asks for r = 1 (the 3 x 3 block) round the **centre zone** `+0x1681d0`, which is the zone of the
camera focus (`DAT_142134690`, the camera object's node at `+0x30`/`+0x58`) and moves only when the focus is more than 4147.2 (0.9 x 4608) from the centre zone's middle (record `+0xf8`/`+0x100`,
set by `FUN_140a0b950` as origin + half of 4608) on x or z (`FUN_140a0f820`). Each request (`FUN_140a0e570`) re-arms one of three per-zone timers (`+0xc0`, `+0xc4`, `+0xc8`, indexed by the caller; defaults
4, 6 and 5 s of real time, table `0x141748740`; a caller may pass its own); `FUN_140a0b830` counts them down by the real dt and unloads the zone (`FUN_140a0a4f0`) once all are 0, so a zone left by the
camera stays 4 s. A Town (not Nest, NestMarker or Null) also asks for its own zone set (r = 0, timer index 2; the requester is the town, not buildings, and there is no fixed 1 s): the zone of its position plus the zone being loaded when that is within one zone on both axes, asked once at load with the 5 s default (`FUN_14092dbb0`), then every frame while its loaded flag `+0x1ac` is set (`FUN_140929b20` from the town update `FUN_140929cf0`): while any zone of the set is requested or loaded (`FUN_140a09360`: flag `+0xb0` or `+0xb1`), every zone of the set is asked again with timer index 2 *set* (not maximised, `FUN_140a0e570`) to the largest of the **index 0 and 1** timers (`+0xc0`, `+0xc4`; `FUN_140a09380` never reads `+0xc8`) among the loaded zones of the set, or to the 5 s default when that is not positive. **Verified** (decompile of `FUN_140929b20`, `FUN_140a09380`, `FUN_140a0e570`, `FUN_140a0b830`): the town only copies the camera's / player's remaining timers onto the other zones of its set, so its zones lapse together with the last of them (the zone update counts all three down and unloads at the first frame all are spent; the town's slot, a copy of that maximum, is spent in the same frame); nothing extends a zone. The 5 s default is written every frame only when no loaded zone of the set has a live index 0 or 1 timer (zones asked by the town alone), which would hold them for good; every load trigger found also covers the town's zone by the camera block or the player box (**Observed**, not provable from the code). With the last zone gone the town clears `+0x1ac` and releases its registrations (`FUN_140929b20`); `+0x1ac` is otherwise written only by the load `FUN_14092dbb0` and the null town's constructor `FUN_140934fe0`. Zones are unloaded by `FUN_140a0b830` alone, and in bulk by the world teardown (`FUN_14036c320`, `FUN_140a0c580`). So the original does **not** keep a visited town loaded until a reload (the earlier reading was wrong): it unloads about 4 s (camera) or 6 s (player box) after the last request, and the town's platoons unload with it ([persistent platoons](factions-squads-towns.md#1-object-model)). While a zone is loaded every character in it is active and updated by the world's tiers ([update budget](game-loop.md#the-character-update-budget): 8 logic ticks and 6 full updates a frame, round robin, for the unflagged, so a far character is visited every N/6 frames with its accumulated time), the original's only LOD. The town list's update (`FUN_14092d850`) runs the town step for every town each frame, and the production step for one loaded town a frame, only while `+0x1ac` is set. Meitou's town sites unload with their zones, no grace of their own (`TownUnloadGraceSeconds` 0, [population](../simulation.md#population)); `AskTownZones` copies the same maximum. A camera jump (`FUN_140872e00`) asks for the new place at once.
**The box (Verified**, decompile of `FUN_140a0f640`; constant `DAT_14174a100` = 340.0): every zone overlapping the box of +-340 round a point is asked for with radius r = the `Fast zone hopping` setting (`DAT_142133518`, the storage of that name registered by `FUN_1403eca90`; 1 when on, else 0) and timer index 1 (6 s). Its callers are the character frame update `FUN_1405cfd90` and the character update `FUN_1405c7b20`, each for a living character whose faction is the player's (`FUN_1407916d0`: the character's vtable `0x58` object, its faction (**Observed**), has `+0x250` set), so NPC characters ask for nothing. The unloaded platoon's activation check `FUN_1407ebf30` asks for the platoon's position every time it runs when the platoon's faction is the player's (**Verified**; Meitou `RefreshLoaded`), and the platoon step `FUN_1404ffad0` calls it too (**Observed**); Meitou asks for every platoon of that faction, loaded or not. Timer defaults (**Verified**, the floats of `0x141748740`, `...744`, `...748`): 4, 6, 5 s.
A corpse is removed when no request holds its zone: the camera's block 4 s after it last covered the zone, the player's box 6 s after. Corpses are not written to a zone file.
A dead player character asks for nothing in Meitou either (`PopulationSystem.GatherPlayers`), so its body goes with its gear once the camera and the living have left. On a server (**engine choice**, `SeatCameras.Looked`) it
asks for its box until a seat of its faction has sent a camera focus since the world was made or loaded: after a restart no camera is there yet to keep the body.

**Corpses in saves**: an NPC platoon keeps its dead in its character list (the death handler `FUN_1407a6200` moves only the player's dead out, into `__DEAD_SQUAD__`). Unloading a platoon
(`FUN_1407ef4b0`) serialises the whole list with `FUN_1404ff410` (`char count` = the list's size, dead included, **Verified**), then destroys the characters (`FUN_1404feed0`); a save writes the same
(`FUN_140372ef0`), so a save holds the dead with the medical `dead` flag (census: 8 dead of 49 wild characters). The platoon decides its own relevance (`FUN_1404febd0`): it stays active while the zone of its
position (`FUN_1404fed50`, **Verified**: its effective leader's ([squad leader](factions-squads-towns.md#squad-leader)) while that is not down, else the mean of its members that are not dead, a knocked-out one counting (divided by the number summed, not the member count), else the last place; Meitou `PlatoonPosition`) is loaded or requested, and goes after 4-5 s without. A platoon whose members are all dead is declared dead (Meitou `Platoon.Dead`)
(`FUN_140797090`, `persistent` off, destroyed at its next unload). The character reader restores the `dead` flag and the death clock: `Character::serialise` (`FUN_1406280a0`) writes the corpse timer `+0xd0` raw as the
GAMESTATE_CHARACTER float `decay`, `FUN_140626f50` reads it back, and the dead branch of `FUN_1405ccd90` stamps it with the game time only while it is 0, so a
restored corpse goes on from its death (one saved 11 hours dead goes about an hour after the load) and a living character writes 0 (**Verified**, decompile;
the value is the game hour of the death, day x 24 + hour, **Observed**: the study's reading of the clock function `FUN_14066cc00`). A corpse that decays or is unloaded is destroyed and so leaves its platoon's list.
**Loader (partly traced)**: `FUN_140795b30` (ActivePlatoon vtable `0x1416e2e08` slot 9) reads the platoon file (`platoon/<name>`) into the record, then calls slot 6 `FUN_14036d7e0` to make the characters from it and places them (`FUN_1405ca680`). `FUN_1404ffad0` (slot 4 step) makes characters from a template only when the platoon has none (`FUN_140583a10`, "createRandomSquad"). Platoon relevance: `FUN_1404febd0` keeps it while its zone is loaded or requested and inside the zone bounds trimmed by 170 on unloaded sides (`FUN_140a09770`); timer 4 s while relevant, 5 s with no zone record, counts down by game dt otherwise; an unloaded one activates once its dwell runs out inside a ready zone's trimmed box ([platoons](factions-squads-towns.md), `FUN_1407ebf30`). A member carrying a player-faction character holds it too (`PopulationSystem.SquadCarriesPlayer`). Meitou's squads use the same loaded zones as the corpses (below) and must stand in the zone's trimmed box (`ZoneActivation.InLoadedBox`, `PopulationSystem.Wanted`), then `UnloadGraceSeconds` (the original's 4 s / 5 s countdown is an engine choice); the activation box (trim 170) and the stand-in stop test's box (~178.5, `PopulationSystem.StandIn`) are built (`ZoneActivation.TrimmedBox`).
Meitou: `SaveCapture` writes the dead members of the squads it writes (a squad with only its dead by the saver's declared-dead test, [save](../formats/save.md#npc-platoons-meitou-mapping)), `SavedPopulation.Spawn` makes a save's dead members as corpses where they lay, and `SaveLoader.LoadPlayerPlatoon` the player's (its `__DEAD_SQUAD__` too, as the original's `ActivePlatoon::loadInstance` makes every saved character). An unloading squad's dead go to `StoredSquad.Dead` (a saved platoon's member keeps its `Dead` mark and medical state) and every body is removed with the squad (`PopulationSystem.RemoveMember`); `SpawnKept` / `SavedPopulation.Spawn` make them again as corpses where they lay, not counted as living members. The corpse timer is the character's `DiedTick`, a `World.ClockTick` (age `CharacterCold.DeadTicks`), saved and read as `decay` (`Saving/CorpseSave`).
Meitou: `BodySystem.SlowWorld` removes by `World.LoadedZones` (`PopulationSystem.RefreshLoaded`: the camera's 3 x 3 block with the 0.9-zone recentre rule and the 4 s linger, plus the box of the
player's characters with the 6 s linger and the Fast zone hopping ring; null before the population's first look: nothing is removed). `World.ActiveZones` is that same set, which the population's
squads, loose items and navmesh use (Meitou's choice to use it for all three). Squad exits (`PopulationRoaming.Despawn`, a town or wild site unloading, `Store`) leave the dead lying (`RemoveMember`); before, they deleted them wherever they lay.
The tick count of 12 hours follows `World.TickSeconds` (`BodySystem.CorpseTicksOf`).

### What a body part is

A character's parts come from its RACE `combat anatomy` reference list (**Verified** reader `FUN_14064dd10`; every one of the 53 base-load races lists 7 LOCATIONAL_DAMAGE references,
except the No-Head MkII skeleton with 6; there are 9 LOCATIONAL_DAMAGE records in all, the two extra ones being
the forelegs). Each reference carries two integers. **Observed**: value 1 is the part's **base
HP** (100 for humans, 250 Garru, 75 hive workers, 2500 to 5000 Leviathan) and value 0 its **hit weight** (a
relative chance to be struck; the hit resolver `FUN_1406508d0` builds a cumulative-weight map from it and draws a
random number). The assignment of the two integers to the two constructor arguments is inferred, not visible in
the decompile. Base-game anatomies (value 0 / value 1, probe over RACE `combat anatomy`):

LOCATIONAL_DAMAGE records (**Verified**: all 9 base records by probe; loader `FUN_14064d0e0`; Head, Chest,
Stomach, two arms, two legs, two forelegs):

| Record | type | collapses | death (vital) | severance | collapse part | affects move speed | affects skills | KO mult |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Head | 3 HEAD | yes | yes | yes | 1 | 0 | 0.6 | 2 |
| Chest | 0 TORSO | yes | yes | no | 1 | 0 | 0 | 1 |
| Stomach | 0 TORSO | yes | yes | yes | 1 | 0.3 | 0 | 1 |
| Left Arm | 2 ARM | yes | no | yes | 4 | 0 | 0.25 | 0.5 |
| Right Arm | 2 ARM | yes | no | yes | 2 | 0 | 1 | 0.5 |
| Left / Right Leg | 1 LEG | yes | no | yes | 32 / 16 | 0 | 0 | 0.5 |
| Left / Right Foreleg | 2 ARM | no | no | yes | 4 / 2 | 0 | 0.25 / 1 | 0.5 |

#### Part order

**Verified** (decompilation, `MedicalSystem` setup `FUN_14064e410`): the parts are gathered from a map keyed by their LOCATIONAL_DAMAGE record, each with a
byte key = table[`body part type`] (`0x1416fc42c`: torso 10, leg 30, arm 20, head 0) + 1 when `collapse part` is 2 or 0x10 (right), sorted ascending
(`FUN_14065d8e0`) into the part array. That array is the medical panel's row order, `parts[0]` the editor's "Hit Points", and the order saves write: head, torso,
left then right arm (forelegs too), left then right leg. Parts with one key (chest, stomach) keep the map's order, which is keyed by pointer, so it differs per character: **Verified** by the `sid1` of every
character in an original-written save (many towns): chest 1221, stomach 1067, both orders within one squad file. Meitou: `MedicalState.Create` and
`ReadSave` put the parts in `BodyPartTemplate.PartOrder` (the `MedicalState` constructor sorts them): this key, then, among the torso's parts, those
with no `affects move speed` first, so the chest always comes before the stomach (engine choice: one of the original's two orders, kept for every
character); other ties keep `combat anatomy` (or saved) order, so each limb slot's first part stays the one the race lists first. Everything that
walks the parts uses that list (bandaging, splinting's "first part", the hit table, the medical tick, being eaten from the last part, the blood on the
body, saves), and the medical panel (`WorldPublish.HealthPartsOf`) shows it as it is, so its rows read in the order bandaging treats them (#2080,
#2401).

The same setup keeps a LEG and an ARM part per side; when one of the four is missing it logs (level fatal) `Mod Error: Race <name> from mod
<mod> is missing body parts` and goes on (**Verified** `FUN_14064e410`); `MedicalSystem::updateStats` (`FUN_1406452d0`) then reads both leg
slots unchecked. **Observed** (harness 1.0.65, #2773): a test mod whose only RACE is a change with no defining file (no fields but `description`),
listed alone in a CHARACTER's `race`: each Re_Dev spawn of a squad with that character logged the line, then faulted on a bad pointer in
`updateStats` (1.0.65 RVA 0x644872, caught by the harness's fault guard); the squad's other member spawned, that character did not. A squad
without it spawned normally in the same session.

#### Bodies of other shapes (Meitou)

A race's body is its `combat anatomy` list, read whole (`RaceData.From`), so a data mod shapes it with no code:

- Any number of parts, of the nine base records or its own LOCATIONAL_DAMAGE records, each with its hit weight and base HP; the parts are hit,
  armoured (by `part coverage`, which names parts by record), healed and saved one by one (`sid<k>`, [save](../formats/save.md)). The medical panel
  shows every part, scrolling when they outnumber its bars ([ui-screens](ui-screens.md)); blood shows on the body for the first eight parts only
  ([blood-decals](blood-decals.md)).
- Fewer parts work as the No-Head MkII skeleton's six do: with no arm part the stat multipliers' arm term is 1, with no torso part the torso term,
  with no head the head term (`MedicalState.ComputeAggregates`).
- Animals list their own anatomy: 15 of the 53 base races, all animals, list Left and Right Foreleg (ARM parts) in place of arms; other animals
  (Goat, Swamp Turtle, Leviathan, Gorillo, Black Gorillo, Crimper, Land Bat, Big-Bones) list Left and Right Arm. **Observed** (2026-11-17, every
  RACE's `combat anatomy` of the base load order read through `GameDatabase.Load`).
- Extra parts of the four types count where their type counts: speed follows the worst leg, the arm term the best arm, the stealth term the torso and
  legs, dialogue conditions 27 to 29 any leg, arm or head. Any part whose `collapse part` names a leg being down makes the character crawl, and any
  part with an arm's bit (4 left, 2 right) that is cut off or crushed, or collapses and is down, stops that arm working (`ArmWorks`). An arm or leg
  part with a side shares that side's limb slot ([limb replacements](#limb-replacements-and-robots)). Extra arms never hold a weapon or strike: a
  technique's blow names limbs 0 to 4 (`RobotLimb` in `fcs_enums.def`).

A `body part type` other than 0 to 3 (a tail or a wing) is Meitou-only: the original's part-order table (`0x1416fc42c`, [part order](#part-order)) has
entries for the four types only. It is written as the record's int (the construction set's `BodyPartType` list names only 0 to 3; Meitou's `FcsWriter`
writes any value). Meitou gives such a part none of the four types' roles (`BodyPartTemplate.HasBaseType`): it is hit by its hit weight (low strikes
too), covered by armour that lists it in `part coverage`, bleeds and heals, knocks out or kills when `death` is set, sorts after the legs and is saved
with its health like any part. With `severance` and without `death`, a blow (Dismemberment Rare or more) or a worsening wound (Frequent) cuts it off,
and the rack cuts off any part with a side whatever its `severance` (`MedicalState.StretchLimbs`): it becomes a stump, is no longer hit, stays a stump
through a save ([save](../formats/save.md#limbs-medical_state-limbs)) and the character cries no lost-limb line (`DialogueEvents.LostLimb`); no item
drops and the part stays drawn. **Observed** (2026-11-17, scratch run of a Greenlander body with a type 4 tail of hit weight 60: picked by 168 of
2,000 hit rolls whole, 0 after a 400 cut severed it; the stump loaded back).

### Per-part state (`MedicalSystem::HealthPartStatus`)

**Observed**, from `FUN_14064d0e0` (constructor), `FUN_14064f5c0` (update), `FUN_14064f300` / `FUN_140644a70`
(damage), `FUN_140644e60` (aggregates).

| Offset | Meaning |
| --- | --- |
| +0x00 | LOCATIONAL_DAMAGE record |
| +0x08 | body part type 0 to 3 |
| +0x10 / +0x18 | medical system / character |
| +0x20 | side (0 none, 1 left, 2 right) |
| +0x28 | fitted replacement limb (non-null: robotic) |
| +0x30 / +0x31 / +0x32 | `self healing` (RACE) / `collapses` / vital (`death`) |
| +0x34 | `KO mult` |
| +0x38 / +0x3c | hit weight (ref value 0) / transient hit-focus multiplier (starts 1) |
| +0x40 | flesh HP **h** (may go negative, down to -3 M) |
| +0x44 | **stun** s (blunt damage lands here) |
| +0x48 | **bandaged pool** b: damage that has been treated and is waiting to be healed |
| +0x4c | **rig** (save key `rig`): the splint, added to h - s by the fraction, the collapse and the sever tests ([Splints](#splints)); not in the medical row's arrows, number or tooltips, only its white layer, rig x 0.01 (**Verified** `FUN_14088a8f0`, [ui-screens](ui-screens.md#4-hud-mainbargui)) |
| +0x50 | **wear** w (permanent loss of maximum, robots) |
| +0x54 / +0x58 / +0x5c | base HP (ref value 1; forced to 5 for a stump) / multiplier (set by the constructor and rewritten each tick from the character slot-0x390 factor) / body scale (character slot 0x238) |
| +0x60 | health fraction `((h - s) + extra) / M` |

### Medical tests

**Verified** (decompile, 1.0.68; offsets from the medical system's start, Character `+0x458`):
- `isProbablyDying` (`FUN_140884a70`): some part with the vital byte (`+0x32`) has flesh + bandaged pool (`+0x40` + `+0x48`) below 0.
- `canGetUpWakeUp` (`FUN_140596460`): KO byte `+0x161` and dead byte `+0x164` clear and `isHungerKO` (`FUN_140644320`) false. `isHungerKO` is
  true below hunger 0.1 (`DAT_14167fad0`), or below the starvation point once its refractory timer (`+0x150`, `+0x158`) has run, which it
  then re-arms (a side effect). `canGetUpWakeUp` itself has no caller but its own stub (**Observed**). Meitou: `MedicalState.CanGetUpWakeUp`
  reads the first branch; the second is its [starvation knock-out](#starvation-knock-outs).
- `isReallyHungry` (`FUN_1404120e0`): hunger (`+0x60`) below 1.25 (`DAT_14168ba14`).
- `canIkick` (`FUN_140883fa0`): crippled byte `+0x160` clear and both leg parts (`+0x80`, `+0x88`) at flesh - stun + rig (`+0x40` - `+0x44` +
  `+0x4c`) of at least 0. `isCrippled` (`FUN_14051c790`) returns `+0x160`; `isInBloodlossTrauma` (`FUN_1408836e0`) returns `+0x163`.
- `pointOfCollapseBloodloss` (`FUN_140643980`): -25 (`DAT_1416fb68c`) while `+0x163` is set, else 0.
- `+0x74` (extra blood loss) and `+0x78` (bleeding): the bleeding step `FUN_140646140` zeroes both, sums each part's stump term into `+0x74`, then
  stores the bleeding in `+0x78` (**Verified**, disassembly).

### Limb replacements and robots

A LIMB_REPLACEMENT record (`slot` 50 left arm, 51 right arm, 52 left leg, 53 right leg; **Verified**) becomes a
`RobotLimbItem` with a `StatsEnumerated -> float` multiplier map. Each value is stored as two fields, `X` at the
lowest quality and `X 1` at the highest, scaled by the item's `level` (Gear +0x224 int, +0x220 = level x 0.01), not
the save's `quality` float. Constructor `read_athletics_mult_1_n17` (`0x1400ce2d0`; **Verified**, disassembly and
constant bytes):
- `HP` (+0x268), `unarmed damage bonus` (+0x278, truncated to int) and `swimming mult` (stat 23, every slot):
  lerp(level x 0.01, X, X 1), unclamped.
- Skill multipliers (arms 50/51: strength, dexterity, thievery for 10 and 37, ranged; legs 52/53: athletics,
  stealth) via `FUN_1400cd500(level, X, X 1)`: if X < 1 <= X 1, level >= 40 gives lerp(clamp((level-40)/55,0,1), 1, X 1)
  and level < 40 gives lerp(clamp((level-5)/35,0,1), X, 1), so the grade bands 5/40/95 hit X, 1, X 1; otherwise
  lerp(level x 0.01, X, X 1).
- `overall mult` is looked up and discarded.

**Observed**: a save's Scout Legs (`level` 0, `quality` 95) give legs of 50 HP, the low end of 50/150. Crafted limbs
take the bench's grade roll ([buildings-production](buildings-production.md)), shop limbs the template's `robotics levels`
spread ([economy](economy.md) 9.1).

Per limb slot k (0 L arm, 1 R arm, 2 L leg, 3 R leg) the character holds a state (0 original, 1 stump, 2
replaced, 3 crushed) and the fitted item (holder `FUN_1400cd3f0`; **Verified** by the save code below).
- Fit (`FUN_1406445b0`): part base HP = item HP, wear = item `wear`, stun = item `stun`, flesh =
  min(base - wear - item `dam`, base - wear). Remove: the item takes `dam` = base - wear - flesh, `wear`,
  `stun`; the part becomes base 5, flesh 5, wear/stun 0. On load the item is fitted keeping the saved part floats.
- Sever (`FUN_14064edc0`) returns for a replaced slot; from state 0 or 3 it makes a stump, awards toughness,
  drops the RACE `severed limbs` item of the slot at `bone name 2` (the first entry of that slot whose target resolved; a reference to a
  missing record is skipped, and with no entry nothing drops: no default item) and opens a wound. The item takes that bone's pose and falls from it ([collision](../formats/collision.md#item-physics)).
- CHARACTER `starting health` (LOCATIONAL_DAMAGE, val0), applied to a new (not loaded) character (`FUN_140645ef0`): with
  M the part's maximum, val0 < -M makes the limb a stump (flesh 0, bandaged pool 5); else flesh = clamp(val0, -M, M) and the
  bandaged pool M - flesh. **Verified** (disassembly): the stump is written directly (limb table `0x1400cfdd0`, base HP 5), not through the sever:
  no blood loss, wound, XP, line or dropped limb, and with h + b = 5 it does not bleed. **Verified** by probe: Rock Bottom's `Naked dude` has Left Arm -150, a left-arm stump. Meitou ignores it on non-limbs. **Verified** (decompile): an arm or leg entry with val0 >= -M also becomes a stump when that limb is already not original (an earlier entry or fit changed it); a non-limb entry below -M is a stump in the original too (it writes past its 4-slot limb table, not copied; the base game has none: all 8 entries are arms or legs).
- CHARACTER `robot limbs` (LIMB_REPLACEMENT, `fcs.def` default (50, 100)), rolled for a new character after the backpack and before
  `clothing` (`CharacterHuman::setupInventorySections` `FUN_14062c4e0`, **Verified** by decompile and disassembly): an entry whose record
  resolves joins the option list of limb `slot` - 50 with weight v1 (weight <= 0 dropped). v0 < 0 is a "natural limb" option; v0 >= 0 counts
  only when the record has a `material` reference (prosthetics do, stumps do not) and `RaceLimiter::canEquip` (`races`, `races exclude`)
  passes. Each limb with options picks one by weight (one option: no roll); a pick with v0 >= 0 is made by the item factory with level
  override v0 and fitted (`setRobotLimbItem`, `FUN_140645690`); **Verified** in the disassembly: the call at `14062d87d` loads v0 (`14062d855`, tested for its sign) into the factory's level argument, so the item is not made at its default level. No base CHARACTER uses the list (**Verified** by probe). Meitou: rolled in
  `CharacterGenerator.RollRobotLimbs`, fitted in `CharacterAssembly.Attach` after `starting health`, so the prosthetic wins.
  With both legs fitted the boots slot is not rolled: the `clothing` list builder (`FUN_1405815a0`, its fifth argument set at `14062d8ef` when
  both leg parts' fitted-item pointer, part `+0x28`, is set; **Verified** by decompile and disassembly) skips slot 9 then, so no boots are made,
  worn or carried, and no roll is drawn for them; a leg stump does not count. Meitou: `CharacterGenerator.RollClothing` (#1749).
- A stump shows the RACE `limb replacement` record whose `slot` is 50 + k (`uses_limb_replacement`); a crushed
  limb attaches no mesh. Hidden body vertices: [characters.md](../characters.md#hidden-body-parts-verified--140075600--140071f90--140531cc0-hlsl-skinhlsl).
- More than one part in a slot (Meitou, a mod's race; none in the base game): the slot's prosthetic, `severed limbs` item and
  limbs-window state belong to its first part in [part order](#part-order); a later part of the slot can still be cut off (it drops
  the slot's `severed limbs` item, posed on the first part's `bone name 2`) or crushed, and its state is saved apart
  ([save](../formats/save.md#limbs-medical_state-limbs)).
- Meitou in play: fitted items sit in the inventory's `*_replace` sections (the limbs window), weigh nothing, are not traded and
  are saved only through MEDICAL_STATE `limbs`. Dropping a LIMB_REPLACEMENT whose `slot` is 50 + k on slot k fits it when limb k is a
  stump; lifting it out removes it (a right click puts a carried one on its stump or takes a fitted one off). The original cannot fit over a crushed limb: its slot is disabled
  ([limbs window](ui-screens.md#limbs-window)); fitting and removing are instant, with no medic or timer (`FUN_140645690`, `FUN_1400d5a30`, **Verified** in the decompile).

| Slot | Fields | Stat numbers |
| --- | --- | --- |
| all | `swimming mult`, `HP` (/`HP 1`), `unarmed damage bonus` (/`... 1`), `overall mult` | 23, part HP |
| arms | `strength mult`, `dexterity mult`, `thievery mult` (applied to both 10 and 37), `ranged mult` | 1, 18, 10 and 37, 35 |
| legs | `athletics mult`, `stealth mult` | 17, 16 |

The limb's setup (`FUN_1400ce2d0`, **Verified**) reads only its own slot's row, so a field of the other row does nothing and gets no tooltip row: the
Economy Arm's `athletics mult 1` 1.4 is a value the record keeps from its defaults. Meitou: `LimbReplacement.Multiplier` (#3490).
With Fixes "Prosthetic unarmed damage bonus" (`World.LimbUnarmedDamageFix`, on by default), Meitou sums `unarmed damage bonus` across fitted arms and
legs into unarmed blow damage; off ignores it as the original does ([optional-fixes](../optional-fixes.md#prosthetic-unarmed-damage-bonus-does-nothing)).

Part HP is `HP` to `HP 1` by quality (level x 0.01), rounded to the nearest 5, half up (**Verified**, `FUN_1400ce2d0` -> `FUN_1409b2310` with 5; 70..200 at level 95 gives 195).
A race switched in the character creator (`setRace` -> `FUN_14064dd10`, **Verified** by decompile) rebuilds the parts fresh from the new race's
`combat anatomy` and keeps the 4-slot limb table: a stump or crushed limb stays so, a fitted prosthetic is fitted again; `starting health` is not
applied again. The limb table setter (`FUN_1400cfdd0`, **Verified** by disassembly) writes the state only, so the carried stump has its new part's
full flesh and does not bleed. Meitou: `MedicalState.CarryLimbs`, the stump's flesh at its M of 5 (#360, #1491: Rock Bottom's left-arm stump had
come back as a healing arm on a skeleton).
The stats are left as they were: `setRace` (`FUN_1405c93d0`, Character vtable +0x3b8, the editor's only call on a race change) sets the race and
rebuilds the anatomy, and neither touches the stats object, so no new roll and no new race multipliers (**Verified** by decompile). Meitou keeps
`cold.Stats` in `CharacterEditing.Remake`, so a custom start's levels survive a race change (#2969).

### Races

RACE fields for this subsystem (loader `FUN_14042efa0`; **Verified** field by field: the reader's store offset
and a consumer that reads the same offset):

| Field | Meaning | `RaceData` offset | Consumer |
| --- | --- | --- | --- |
| `heal rate` | multiplier of part healing and blood recovery | +0x58 | `FUN_140652000` |
| `bleed rate` | multiplier of blood loss (0 = bloodless) | +0x5c | `FUN_14064f300`, `FUN_140646140` |
| `heal stat` | `StatsEnumerated` of the first-aid skill | +0x88 | `FUN_140649a00`, `FUN_1408c6130` |
| `hunger rate` | multiplier of starvation speed | +0x70 | `FUN_1408837a0`, `FUN_14064da70` |
| `min blood`, `max blood` | blood at weakest / strongest | +0x50 / +0x54 | `FUN_1406440a0` |
| `speed min skill`, `speed max skill` | run speed at athletics 0 / 100 | +0x4c / +0x48 | `FUN_140883db0` |
| `walk speed`, `swim speed mult`, `swim offset`, `water avoidance` | movement; `swim offset` used by `AnimationClassAnimal` `FUN_1405b57d0` (humans use `FUN_1405b5590`, [pathfinding](pathfinding.md#water-states)); water avoidance a becomes a + 1 if a >= 0 else 1 / (1 - a) | +0x64, +0x60, +0x68, +0x6c | `FUN_140886460`, pathfinding |
| `vision range mult` | detection range: outdoor vision range = 1500 x this ([perception.md](perception.md#sight)) | +0x74 | AI |
| `is robot`, `swims`, `carriable`, `single gender`, `gigantic`, `vampiric`, `no hats`, `no shirts`, `no shoes`, `cant enter buildings` (stored inverted) | flags | +0x7c, +0x79, +0x7a, +0x7b, +0x78, +0x7d, +0x7e, +0x7f, +0x80, +0x9c | many |

`gigantic` (race +0x78) raises the Ogre rendering distance of the character to D x 7 (`FUN_140539020` :225-228, constant 7.0, **Verified**), and the per-frame visibility pass `FUN_1405c9f60` :44-52 skips the beyond-D clear for it (see [combat](combat.md)). D is the `npc range` setting ([settings](../formats/settings.md)). Other races are also hidden when the position (feet) is farther than D from the eye (`FUN_1405c9f60`); Ogre's own test uses the bounding sphere (centre minus radius), as Meitou does. Meitou: `RaceData.GiganticDrawScale`, `CharacterInstance.DrawDistanceScale`, the far test in `CharacterRenderer`.
| `extra attack slots` | added to CONSTANTS `max num attack slots` (1) | +0x84 | combat (`FUN_1406658c0`, ...) |
| `self healing` | slow healing without bandaging (read per part) | per part | `FUN_14064dd10` |
| `strength`, `dexterity` | stat multipliers (starting value and XP rate) | map entries 1, 18 | all XP code |
| `stats good<N>`, `stats bad<N>` | x1.2 / x0.8 for the listed stat numbers | map at +0xa0 | all XP code |
| `weather immunity<N>` | WeatherAffecting kinds ignored | set at +0xe0 | weather |
| `special food` | extra ITEMs the race can eat | set at +0x00 | eating |
| `vampiric` | "when eating, sucks nutrition instead of eating limbs" (editor text). **Verified** (`FUN_1404356f0` passes the EATER's flag to `FUN_140650370`): no part is eaten; each update d = rate x dt x 0.5 (rate as for limbs), the victim's hunger level (+0x60) loses d x 0.01 and its blood (+0x70) d x 0.07; at hunger -0.5 the eaten-pass count (death past 5) starts. Robots are untouched. **Verified** by a harness replay of #2169 (a Blood Spider over a knocked-out character): the victim's hunger falls about 1.4 points a game minute, its parts stay as they were; Meitou's probe of the same scene matches. Meitou: `MedicalState.BeingEaten` (no starvation death while being eaten) | +0x7d | eating |
| `combat anatomy`, `severed limbs`, `limb replacement` | body parts, dropped limbs per slot, default prosthetics | references | see above |

### New-game advanced options that change these mechanics

**Observed**, UI constructor `FUN_1409151d0` and writer `FUN_140912f80` (nine floats copied to the globals at
`142133578..142133598` when options are applied). The block is `GameplayOptions` (**KenshiLib 1ce4a16**: `+0x4 easyProspecting`,
`+0x20 banditsLootPlayer`, `+0x21 animalsEat`, `+0x22 difficultHealing`).

Saved per world only, in the save's CAMERA record (the "Key" column), never in `settings.cfg` (**Verified**, decompile: `saveGame`
`FUN_140375360` calls the saver `FUN_1403ee910` on the globals, `loadGame` `FUN_140373f00` calls the loader `FUN_1403eef20` on them; the save list's
preview `FUN_14047e390` reads a copy; key strings read from the exe at `1416ce7f0..1416ce810`; 6 original saves carry all ten keys, one with `ht` 8):
- Defaults (`FUN_1403e75d0`, the struct's default setter) and loader start: every float 1, +0x4 0, +0x20 and +0x21 1, +0x22 0. **Verified** (callers of `FUN_1403e75d0`): the
  globals get the defaults once, from the start-up initialiser `FUN_14037dce0`; the other callers (`FUN_14047b480`, `FUN_140914c40` Continue, `FUN_14047f4a0`) run it on a local copy
  and `FUN_1403829c0` on an embedded one, and a new game (`FUN_14047c310` kind 4) does not touch the globals. So the New game window (`FUN_1409151d0` binds its sliders to the globals)
  keeps the last edit, the import window's pick or the last loaded save's values; Meitou: `PlayerInterface.NewGameOptions`, set from the save in `SwapInSave`.
- Without float `cod` the loader keeps those defaults and reads nothing. With it: `cod gdm ps rs bs` and bool `ep` are read
  unconditionally (a missing one would read 0 / false), `ht`, `nnm`, `bl` and bool `heal` (into +0x22) only when present. No clamping.
- The saver writes the seven floats and `ep`, `bl`; not `heal` (also a squad-toggle key) nor +0x21. Nothing reads +0x22.

| Option label | Key | Global | Slider range | Effect found |
| --- | --- | --- | --- | --- |
| Hunger time | `ht` | 142133594 | 0.25 to 8 | multiplies `starvation time` |
| Chance of death | `cod` | 142133578 | 0.5 to 4 | multiplies the bleed rate (`FUN_140646140`) and the wound degeneration (`FUN_14064f5c0`); it does **not** touch starvation: the starvation time reads the *Hunger time* float, which is at +0x1c of this block (**Verified**: addresses of the slider bindings in `FUN_1409151d0` and the writer `FUN_140912f80`) |
| Global damage multiplier | `gdm` | 142133580 | 0.5 to 4 | multiplies damage and combat XP ([combat.md](combat.md#global-tuning-the-constants-record)) |
| Building speed / Research speed / Production speed | `bs` / `rs` / `ps` | 142133584 / 14213358c / 142133590 | 0.5 to 2 | construction, research and production rates, [buildings-production.md](buildings-production.md#construction-tick) |
| Bandits loot the player ("Makes life unfair"; default on) | bool `bl` | 142133598 (byte) | checkbox | NPCs may loot the player's downed characters ([NPC looting](carry-loot.md#33-npc-looting)) |
| Easy prospecting (no help text; default off) | bool `ep` | 14213357c (byte) | checkbox | none: **Verified** that nothing reads it in 1.0.68 (the only RIP-relative references, by a scan of the exe's `.text`, are the writer `FUN_140912f80` and this UI; the struct's own methods load/save/reset `FUN_1403eef20`/`FUN_1403ee910`/`FUN_1403e75d0` and `getStarvationTimeInHours` `FUN_1403e7620` only copy it or read `+0x1c`). A dead option |
| Number of nests multiplier | `nnm` | 142133588 | 0.5 to 4 | scales the nest count of the area spawner, [factions-squads-towns.md](factions-squads-towns.md#population-and-contents) (**Observed**: that doc's "global density float" `DAT_142133588` is this slider; [combat.md](combat.md#global-tuning-the-constants-record) lists the binding) |

### CONSTANTS used by this subsystem

One loader (`FUN_14086b2b0`) reads the "GLOBAL CONSTANTS" record (`110-gamedata.quack` in `gamedata.base`) into the
block at `142133dd0` (`field address = 0x142133dd0 + 4 * index`). **Verified**: for every row below the loader's
read and at least one consumer found through the data cross-references; base values from a probe over CONSTANTS
(editor defaults in brackets). "Stored" is the scaling the loader applies.

| FCS field | Base | [Editor] | Stored | Used by |
| --- | --- | --- | --- | --- |
| `damage multiplier` | 0.65 | [8.0] | multiplies the damage values below | combat |
| `bleed rate` | 0.01 | [0.01] | x0.1 | `FUN_14064edc0`, `FUN_1406508d0` |
| `immediate blood loss` | 0.2 | | x1 | `FUN_14064f300` |
| `bleeding clot rate` | 0.0085 | [0.0005] | x0.1 | `FUN_140646140`, `FUN_1406464c0` |
| `extra blood loss from bodyparts` | 1 | [1] | x1 | `FUN_140646140` |
| `blood recovery rate` | 0.4 | [0.3] | x0.1 | `FUN_140652000` |
| `bodypart degeneration rate` | 1.5 | [1.0] | x1 | `FUN_14064f5c0` |
| `degeneration mult 1` / `99` | 1.7 / 0.03 | [3 / 0.5] | x1 | `FUN_140652000` |
| `knockout mult 1` / `99` | 3 / 0.75 | [3 / 3] | x1 | `FUN_1406447d0`, `FUN_140644980` |
| `knockout time base` | 20 | [30] | x1 | same |
| `min` / `max toughness ko point` | 10 / 85 | [10 / 99] | x1 | `FUN_140643ae0`, `FUN_140644320` |
| `stun recovery rate` | 1 | [1] | x1 | `FUN_14064f5c0` |
| `blunt permanent organ damage` | 0 | | x1 | `FUN_14064f300`, `FUN_140644a70` |
| `heal rate mult` | 0.25 | [1.0] | x1 | `FUN_14064f5c0` |
| `resting heal rate mult` | 2 | [1.0] | x1 | `FUN_14064f5c0`, `FUN_140652000` |
| `medic speed mult` | 3 | [1.0] | x1 | `FUN_140649a00`, `FUN_140649d50`, `FUN_14064d800` |
| `medkit drain 1` / `99` | 20 / 1 | [1.0 / 0.05] | x0.1 | `FUN_140644250` |
| `robot medic speed mult` | 0.33 | [1.0] | x1 | `FUN_140644250`, `FUN_140649a00` |
| `robot wear rate` | 1 | [1.0] | x1 | `FUN_14064f300` |
| `XP rate medic 1` / `99` | 15 / 150 | [10 / 300] | x1 | `FUN_1408c6130` |
| `starvation time` | 60 | [24] | x1 | `FUN_1403e7620` |
| `fed recovery rate mult` | 3 | [4.0] | x1 | `FUN_14064da70` |
| `bed hunger rate` | 0.33 | [0.4] | x1 | `FUN_1408837a0` |
| `encumbrance hunger rate` | 0.7 | [0.7] | x1 | `FUN_1408837a0` |
| `food quality mult` | 0.5 | [1.0] | x1 (stored as is; it scales the `charges` of an ITEM of function 3 or 15 above 1 charge, raw meat included, **Verified** `FUN_14075faf0`. It is `food price mult`, not this field, that is multiplied by `global price mult`: [economy.md](economy.md#3-constants-price-block)) | item constructor `FUN_14075faf0` |
| `exp gain multiplier` | 3 | [3.0] | x0.25 | all XP |
| `skill diff xp 2x bonus` / `0x penalty` | 10 / 25 | [10 / 20] | x1 | `FUN_1408c5fa0` |
| `min strength xp mult` | 0.1 | [0.05] | x1 | `FUN_1408838e0` |
| `weight strength diff 1x` / `max` | 20 / 1 | [20 / 1.5] | x1 | `FUN_1408838e0`, `FUN_1408839a0` |
| `xp rate strength` | 0.5 | [1.0] | x1 | `FUN_1408c6980` |
| `xp rate strength from walking` | 0.5 | [1.0] | x1 | `FUN_1408c60c0` |
| `xp rate athletics` | 1 | [1.0] | x0.5 | `FUN_1408c6660` |
| `xp rate toughness` | 1.33 | [1.33] | x1 | `FUN_1408c68e0`, `FUN_1408c6980` |
| `encumbrance base` | 15 | [10] | x1 | `FUN_140884780` |
| `carry weight mult` | 1.2 | [1.2] | x1 | `FUN_140884780` |
| `carry person weight` | 30 | [40] | x1 | `FUN_1405c89d0` |
| `weapon inventory weight mult` | 0.5 | [0.5] | x1 | `FUN_140889cd0`, `FUN_140898830` |
| `max num attack slots` | 1 | | x1 | combat |
| `unarmed damage mult` | 0.8 | [1.5] | x1 | `FUN_1408868b0` |
| `damage resistance min` / `max` | -0.65 / 0.65 | | x1 | `FUN_140644770`, `FUN_1406508d0` |
| `base block chance`, `block chance increase` / `reduction per 10levels` | 70, 12, 15 | | x1, x0.1, x0.1 | `FUN_140885d80`, `FUN_1408862d0` (blocking, not decoded) |
| `attack chance factor` | 0.05 | | x1 | `FUN_140665370` |
| `minimum lockpick chance` | 5 | | x0.01 | lockpicking |
| `appearance random deviation percentage` | 0.4 | | x0.5 | [../characters.md](../characters.md) |

## Unknowns

- What the `dt * 0.05` factor and the small `0.04` / `0.002` / `1.2` constants in the medical update stand for.
- Which callers feed `FUN_1408c7250` / `FUN_1408c7310` for which activity (`DAT_142133794` is the scaled frame time, [game-loop.md](game-loop.md#the-three-time-values)).
- Which of the two ints of a `combat anatomy` reference is HP and which the hit weight (the part constructor
  `FUN_14064d0e0` takes the weight into +0x38, the HP into +0x54 and a scale into +0x58, but the call arguments
  are hidden in the decompile, so the assignment is inferred from consumers and data), and the meaning of the
  character slot +0x248.
- Why the leader of issue #134 run 20261024-172646 was down before any KO with the stomach at -20 or -40 (toughness 100, KO point -85) and stayed down after
  the timer ran out, when the chest or head at the same depth left it up: the stage (`FUN_140644450`), collapse (`FUN_140649320`) and KO-time (`FUN_1406447d0`)
  code read the same vital byte (part +0x32) and the same fields for both torso parts, so the decompile predicts no difference. A coma flag (+0x162) set
  earlier in the run would do it (it stays set while any vital part is below 0, [Blood and KO](#blood-and-ko)); the run's history does not show it.

## Expression reference

- Levelling: `0.1 * 0.75 = 0.075`
- Hunger and starvation: `T = starvation time * HungerTime`; `moved = min(buffer, dt / T * k * fed recovery rate mult * race hunger rate)`
- Sleep, beds and resting: `Character+0x2f8 == 1`
- Blood and bleeding: `blood_max = min blood + (max blood - min blood) * s * k * z`
- Per-part state: `M = base * mult * scale - w`; `== 1`; `== 2`
- Damage into a part: `Dismemberment=1`
- Degeneration, healing, stun: `D = clamp(((M - h - b) * 100 / M - 20) / (90 - 20), 0, 1)`; `degMult = lerp(degeneration mult 1 (1.7), degeneration mult 99 (0.03), toughness / 100)`; `heal = min(b, dt * 0.05 * heal rate mult (0.25) * R)`; `h <= M`; `R = (M / 100) * A`
- Knock-out, coma, death: `k = lerp(knockout mult 1 (3.0), knockout mult 99 (0.75), toughness / 100)`
- First aid, medkits and robot repair: `h + b <= M`; `rate = lerp(1, 15, min(skill, kit quality) * 0.01) * medic speed mult (3)`, one part per update ([First aid update](#first-aid-update))
- Encumbrance and carrying: `C = carry weight mult * strength * strengthInjuryMultiplier + encumbrance base` (strength's whole stat multiplier); `e = clamp((C - 0.05 W) / (0.95 W), 0, 1)`; `W <= C`
- CONSTANTS used by this subsystem: `field address = 0x142133dd0 + 4 * index`

**Saved `warrior spirit`** (**Verified**, decompile; no gameplay reader found): the CharStats constructor `FUN_14064cb30` reads the STATS record's float `warrior spirit` into CharStats +0x13c (a missing key reads 0; 13 base STATS records carry it: 1, 10 or 20) and `FUN_14064a8f0` writes it back under that key. Meitou's save writer gives a new character the template's value, a loaded one keeps its saved value.
