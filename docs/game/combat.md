# Combat

Original research: CharStats/CombatClass/MedicalSystem/ranged controller, FCS records and binary
constants. Tables/formulas/evidence scopes retained below; [stats](character-stats.md) owns medical
state/XP, [animation](../animation.md) owns layers/root motion. Implementation: Gameplay.Combat,
Simulation.Combat and Animation; approximate engine scheduling is not original parity.

## Weapons and damage

**Verified** (packet `FUN_1408868b0` from `FUN_140883ba0`/`FUN_140883c60`/`FUN_140883d10`, disassembled; item stats `FUN_140897f30`, `FUN_140889cd0`;
`FUN_14060a2f0` scales it by the impact point's `power`). Inputs: skill = the raw stat of the weapon's category (vslot 0x18: no injury multiplier, no gear
factor, no scale; an animal's is martial arts x m, [the stat getter](character-stats.md#the-stat-getter)); dex = `FUN_1406457e0` multiplier (hunger, limbs, limb items incl. the gear's `dexterity mult`, no light/dust) x stat x read-time scale m; str = the same
multiplier x stat x m. cut=lerp((skill+dex)*cutMult/200,cutBase,cut99); blunt=lerp((0.5*skill+1.5*str)*bluntMult/200,bluntBase,blunt99), both unclamped;
pierce=0.78*(skill+dex)*pierceMult+10*pierceMult (no /200). Stored cut/blunt endpoints 13/52; cutBase 13 and bluntBase 0, but a weapon whose cut multiplier is
below its blunt one (club, mace) has bluntBase 13 and cutBase 0.4*13. The weapon item's `min cut damage` (mult x manufacturer, item +0x248) is read by **no**
hit code (whole-.text scan of reads at +0x248: only the armour and UI users): there is no cut floor. No random spread anywhere in the packet. The packet
(cut, blunt, pierce, stun 0) is then x the weapon's `human`/`animal`/`robot damage mult` (target robot race flag first, then the animal slot, then the human slot; 1 for a non-character
target), x its `race damage` percent x 0.01 for the target's race, and, last, x the wearer's gear `damage output mult` (the whole packet, only when it is above 0 and not 1;
the weapon skill itself is not scaled by it). Bleed multiplier (item `bleed mult`) and `armour penetration` ride along unscaled.
Quality q = item level x 0.01 (`FUN_1400d3090`). **Verified** (`FUN_140889cd0`, `FUN_140897f30`, `FUN_1408866b0`): a weapon computes two weights: combat weight (`Sword +0x230`, copied to `CharStats +0x228` and passed to `FUN_1408839a0` on periodic stat refreshes for attack/block speed and strength XP) = `max(weight kg * weight mod, 40 * blunt)`, and inventory weight (`Item +0x120`) = `max(weight kg * weight mod, 40 * blunt * weapon inventory weight mult * weight mult)`. `FUN_1408839a0` divides `FUN_1408838e0` by `weight strength diff max` before clamping to `[0, 1]` (**Verified**, disassembly at `140883a02`). Meitou: `WeaponStats.CombatWeight`, `WeaponStats.Weight`. Meitou: a WEAPON's `meitou skill` (not an editor field) names a code mod's skill that
takes the category's skill's place in all of the above and in the weapon's experience ([modding](../modding.md), "Weapon types").

Unarmed (stat-set category 5, the FISTS item for a person): rating R = lerp(e,0.2,1) x (martial arts raw + (int)(`unarmed bonus` with the [indoors](#indoors) modifier - dust penalty)) x slot 0x398
(`FUN_140884e00` with its flag set, e the encumbrance factor; slot 0x398 is 1 for a person, `FUN_1405e5990`). Every combat caller sets the flag (the packet, the attack rating
`FUN_140884ee0` sets `dl` = 1 before its jump, the defence rating `FUN_140886290` goes through it), so an unarmed fighter's attack, defence and damage rating are this one number (**Verified**, disassembly);
total = max(1, lerp(R/100,0.25,1) x (`unarmed damage mult` x toughness x scale + str + 10)) with no halving of any term; blunt share lerp(R/100,1,0.4), the rest cut; no pierce.
The kind/race/general multipliers, bleed and penetration are the FISTS item's. Stumble threshold toughness*m*0.52 plus state eligibility.
With Fixes "Prosthetic unarmed damage bonus" (`World.LimbUnarmedDamageFix`, on by default), Meitou adds `MedicalState.UnarmedDamageBonus` to the total before clamping and splitting cut/blunt ([optional-fixes](../optional-fixes.md#prosthetic-unarmed-damage-bonus-does-nothing)).

## Techniques, block and dodge

Technique direction/category/weapon/state/reach/animation flags gate selection. The attack rating (`FUN_140884ee0`) and the
defence ratings (`FUN_140884f50`, the block contest `FUN_1408862d0`) read the trained melee attack / defence (CharStats `+0x120` / `+0x124`) with
no injury or hunger multiplier (the attack's sum x the owner's slot 0x398, the defence unscaled), plus the gear and weapon bonuses, the [indoors](#indoors) modifier, less the dust penalty (attack), +20 guarding
(defence, when the caller's flag is set: not for the dialogue combat rating `FUN_140852a30`); with fists both are the fist rating (**Verified**, disassembly;
Meitou `CombatSystem.AttackRating` / `DefenceRating`). The attack and block play rates (`FUN_1408866b0` → `FUN_140883a80`) take those ratings and are x 0.8
while swimming (water state 3). Only the dodge (`FUN_140885190`, which the dodge chance `FUN_140885d80` calls with its flag set) has an injury (leg) term: the stored dodge (`+0xf0`, no scale)
x (e + l - 1), e the encumbrance factor in [0.4, 1], l the leg factor in [0.5, 1], + dodge x (`dodge mult` - 1), + 20 when guarding with fists (category 5)
(**Verified**, disassembly; Meitou `CombatSystem.DodgeRating`). The initiative roll (`FUN_140666a30`) contests both attack ratings (`FUN_140885e40`, the same sum as `FUN_140884ee0`; **Observed**, decompile). **Observed** outcome: block5 if matching block
past50% animation; dodge0 within progress0.1..0.98; otherwise hit2. Skill roll r1*A<r2*B,
A=1+0.05*max(0,s2-s1), B=1+0.05*max(0,s1-s2). Derived chance with k=B/A is1-1/(2k) ifk>=1,
elsek/2. The skill blend `FUN_140885ce0` (0.01 x (0.6 x the getter's stat + 0.4 x dexterity as the packet reads it)) feeds the crossbow and turret
reloads ([the stat getter](character-stats.md#the-stat-getter)).

### Indoors

**Verified** (decompile): inside a building the weapon's `indoors mod` (CharStats `+0x28`) joins the equipment bonuses. The attack
skill (`FUN_140884ee0` → `FUN_1408844c0`; fists `FUN_140884e00` → `FUN_140884580`) takes bonus `+0x20` (fists `+0x2c`), drops it to 0
when it is positive and the modifier negative, adds the modifier, then subtracts the dust penalty; the block contest's defence
(`FUN_1408862d0`) adds the modifier to `+0x24`. Inside means the character's location type is not 0xb (outdoors), it is not on a roof (vfunc
`0x1e0`) and the building is not `cavernous` (`+0xc2`; `FUN_140334250`). The modifier is refreshed with the weapon (`FUN_140884370`, **Verified**): the bound
weapon's `indoors mod` (weapon `+0x250`), looked up in the held item, then the `back` and `hip` sections; with none it is 8. A person's fists are the `FISTS` item
(18 long, `indoors mod` 8 in the base data, as the robots' `FISTS- robo`), so an unarmed fighter has +8 inside. Meitou: `CombatSystem.IndoorsMod`, inside = in the
indoor volume of a building that is not cavernous (`SightMap.InCloseQuarters`), or where a code mod closes the place in (`CombatSystem.CloseQuarters`); the weapon's mod, the fists item's (`Fighter.Fists`) with none, 8 with no item. The fist rating (`CombatSystem.UnarmedRating`) takes it
in the damage packet, the attack rating and the defence rating alike; a door bash (`LockSystem`) does not (its packet's flag is not traced).

**Verified** (decompile and vtables): the melee task picks the weapon again on every run (`Task_MeleeAttack::runAction` `FUN_14034ca40`, its vfunc
`0x28` = `FUN_140345c10`). With both arms working and a melee weapon in the `back` and in the `hip` section, inside a building the hip one replaces
the back one in hand when its `indoors mod` is the higher (Item vfunc `0x378`: a Sword's returns `+0x250`, `FUN_1408aa070`; a Crossbow's 0). It
stays in hand until the fighter is outside, where the back one is drawn again. A new fight draws the back one first (`FUN_140346c30`). Meitou:
`Fighter.Weapon` through `CombatSystem.FollowArms`, in a melee only; it waits for a swing or a block under way to end (engine choice), and the
weapon stays in hand after the fight until it is put away, except at a door bash or a training dummy.

**Verified** (loader `FUN_140888ca0`, record reader `FUN_1406684c0`): techniques not `disabled` go to an attack
list unless `is block` or `is dodge` (then the defence list), in data order. Each keeps a per-category table:
`katanas` 0, `sabre` 1, `blunt` 2, `heavy weapons` 3, `hackers` 4, `unarmed` 5, `bow` 6, `polearm` 8; with
`animal` > 8 only that category. `1 handed` is not read here (only by `FUN_1405ba280`). `power N` is stored ×0.01.
Meitou: a technique and the weapons with the same `meitou class` (not editor fields) form a class with a category number of its own, which the
technique takes in place of `animal` ([modding](../modding.md), "Weapon types").

### Attack technique choice

**Observed** (`FUN_1402b4570` → `FUN_140888030` → `FUN_1408876d0`, limbs `FUN_140886030`):

- Gap = |aim − attacker| − 1.5·r·k − lerp(k, 0.45, 1)·r_t, at least 0. r, r_t: `pathfind footprint radius`; k: slot
  0x390 (1 for people). Aim: target + velocity × 1.2 s when its movement is plain mode 0, else its position.
- Pass: category = weapon's (5 for fists), skill = stored category level. If empty and not an animal: category 5 at
  `FUN_140884e00` = lerp(e, 0.2, 1) × (martial arts + CharStats +0x2c bonus − injury term) × slot 0x398. If still The injury term is the dust-storm attack penalty `FUN_140643a30` (int(`+0x14c` x K) while `+0x148` is 1); the attack chooser's unarmed passes (`FUN_140888030`:69, :78) ask with the flag set too, so its unarmed skill loses it (Meitou `CombatSystem.Act` `UnarmedSkill`).
  empty: that again, accepting hurt limbs. e = encumbrance factor (CharStats +0x190, 1 unburdened).
- **Verified** (disassembly of `FUN_140888030`): the first pass takes the current weapon type (CharStats `+0x1f0`);
  each unarmed pass runs only when the pass before found no technique and the character's vfunc `0x248` answers null
  (the not-an-animal test), so an armed person throws martial-arts moves whenever no weapon attack fits. In the base
  data that never comes from distance: each of the six classes has "heavy downcut v2" (`attack distance` 25), beyond
  every unarmed attack ("ma jump knee", 13, at most), its attacks have no skill or burden limit, its standing ones
  strike with the weapon (`limb` 4), and "ground attack L" and "R" serve the prone (**Observed**, a scan of the four
  files).
- Filter: category table; `min skill` ≤ skill ≤ `max skill`; (1 − e)·100 ≤ `max encumbrance`; `is prone` = posture ≠ 0 (always, **Verified** in the disassembly of
  `FUN_1408876d0`: the decompile prints the burden test and the prone test as `<` or `==` and prone, but the code rejects on burden above the maximum, then on a prone mismatch);
  limb factor f > 0, and f ≥ 1 except in the last pass.
- The reader `FUN_1406684c0` stores one 0x14-byte blow (direction, power, blocked frame, limb, stop frame) per index 1..`num techniques` with no upper bound (**Verified**); 0 stores none, so f is 0 and the technique is never chosen (Meitou: `CombatTechnique.Blows`, `MoreBlows`). An absent field reads 0 too (**Observed**, static reading: the reader takes it with the int table's `operator[]`, `FUN_14006cf30`): a partial record, made from a change whose base is not loaded or again after REMOVED, is never an attack. Base data and More Combat Animation + Military Craft have no such record; Great Anims after Military Craft leaves 3 (`Cut left`, `Downward combo`, `heavy swing`: removed by one, changed by the other).
- f = product over blows. `limb` 4 (weapon) 1; 0 left arm, 1 right arm: 0.001 if not working (+0x5be / +0x5bd).
  Legs 2/3: prone → technique out; flag +0x5b8 or a leg part down → ×0.25. A missing limb
  (`MedicalSystem::getLimbState` `FUN_140643b30` = 1 STUMP, **Verified**; 0 original, 2 replaced, 3 crushed) → 0.001. No blow above 0.01 → 0.
- Reach R = `attack distance` + L/2, L = weapon `length` (CharStats +0x200). The max R of
  filtered techniques, at least 1, is CharStats +0x150. A technique needs gap ≤ R.
- **Fists' L** (**Observed**, decompile): a person's fists are a WEAPON item (`FUN_14062acf0`: its race's `fists lv1`
  reference, else the `FISTS` record), made the current weapon with nothing in hand (`FUN_1405e58d0`); the weapon bind
  (`FUN_140897f30`, which has a category 5 branch) writes +0x200 from the bound weapon's `length`. Base data: `FISTS` and
  the robots' fists (`53668-rebirth.mod`) are 18 long; no other race has `fists lv1`.
- Weight: c = min(a, b)/max(a, b), a = gap + 3, b = k·(`attack distance` + L/4) + 3. Multiply by f, by 0.02 under
  `attack distance min vs static`, by 0.2 for the previous technique unless the target is in state 8, and by `chance`.
  Pick by cumulative weight (`FUN_1408a8c80`, `FUN_1409b1c80`): a map keyed by the running total, a draw of `rand()`/32768 × total, the
  first key above it; weights of 0 or less are left out (**Verified**, decompile).
- The category (CharStats +0x1f0) is the bound weapon's `skill category` (weapon +0x234, `FUN_140897f30`, `FUN_140898ae0`), not its
  `skill category animation override` (+0x238): a cleaver takes the hackers' techniques (**Verified**).
- The previous technique is CombatClass +0x150 unless it is a block (+0x2c). Writers (**Verified**, every write in the combat functions): the
  attack start; every defence start that finds a swing (`FUN_140609290`: the defence picked, or none when it is too early, the roll fails or
  the defender is an animal); cleared at the task start and the fight's end (`FUN_1406659b0`). So the ×0.2 applies only to a second attack
  with no incoming swing noticed in between. Meitou: `CombatSlot.LastTech`; it also clears on the in-fight re-pick of a target.
- The clip is the technique's `anim name` plus a suffix (none, or " override" for a defence started over a running one), found by name
  (`FUN_1405b7800`, `FUN_1400f4aa0`; the lookups `FUN_1405c5660` and `FUN_1405b5270` take the name alone and draw nothing): no second
  choice by weapon or chance (**Verified**).
- Meitou, base data, 12 headless duels per weapon at skill 40 (**Measured**): katana 63 % Cut left, 33 % Downward combo, 4 % heavy downcut v2; sabre 81 % / 19 % Cut left / heavy downcut v2;
  blunt, hackers and heavy weapons about half heavy swing, half heavy downcut v2.

Consequences (base data): "Cut left static" (−999) is never an attack. Fists reach `attack distance` + 9, so
"ma badpunch" (−4, the only punch up to martial arts 20) needs a gap of 5 or less. An armed fighter beyond every weapon reach may kick or punch.
With L = 0 the attack zone (below) falls 2r short of the start gap, and a fist swing begun where the steering parks
the fighter hits nobody (**Measured**, Meitou headless, base data: martial arts 100 against 5 Dust Bandits, 5 of 39
swings landed with L = 0; with L = 18, 7 hits from 6 swings put all 5 down in 7.4 s).

Meitou: `TechniqueChooser.ChooseAttack`. Engine readings: CharStats +0x2c is the gear's unarmed bonus; the injury
term, +0x5b8 and part kind 1 are not modelled. Leg down means a leg part's flesh − stun + rig < 0. Plain mode means
a target that is not fighting. Fists: `Fighter.Fists` (its length here, its multipliers in the packet). The gap is 3D.
Meitou fix (Fixes page `Weak punch reach`, on by default; `CombatSystem.PunchReachFix`): a fist attack whose `attack distance` is
below 0 and above −100 reads it as positive, so "ma badpunch" reaches a gap of 13 like the other basic punches; off is the game.

With the left arm out and fists (no hip weapon, [Arms](#arms)), a person under martial arts 5 has no attack: "ma badpunch" and "ma shotei L"
strike with the left arm (f 0), "ma kicklow" needs 5. The failed attack start (`FUN_1402b4570`) only walks it closer, so two such fighters
face each other and never swing (**Observed**, #2189's save with the base load order, Meitou headless: a player character with a left stump
and a Dust Bandit whose left arm is stunned below 0, both under martial arts 2). Meitou fix (Fixes page `Kick with an arm out`, on by default;
`CombatSystem.ArmOutKickFix`): when no pass lets any technique through, a person takes the unarmed attacks it passes but for `min skill`,
whose blows need no arm that is out, those of the lowest `min skill` ("ma kicklow" in the base data); off is the game.

## Hit reactions

**Verified** (`FUN_1404391f0` from `FUN_1404394f0` on a hit): damage = cut+blunt+pierce+stun against the
stumble threshold. A stumble clip is picked unless the hit is light and one is already playing; it is big
only when heavy and none was playing; front/rear by a dot test (`FUN_140435600`). Humanoids only. "Heavy_Hit"
/ "Light_Hit" are only the Wwise "Impacts" switch (Heavy = a big clip). A picked clip cancels the defender's
own technique (its blow never lands) and holds it in the stumble state until the clip ends (`FUN_140665490`,
`FUN_14060cf60`, `FUN_140435570`); with no clip (`param_5 == 0`, including every animal) the swing and reaction continue untouched and `FUN_140665490` only clears stealth and writes `deadTimer = 0.2 s` (`calculateDeadTime(4)`) without arming `+0x144` (**Verified**, decompile). The break-out timer (`+0x124`, 1.2 s from the stumble's start, `FUN_14060cf60`)
counts down each tick; once due, the first tick a swing at 10-99% progress is incoming (`+0x120`, the incoming list is non-empty) rolls the stumble break-out (`FUN_1406085e0`, chance `FUN_140885d80`);
a failed roll sets the timer to 1.2 s again, a tick with no such swing leaves it due (**Verified**, decompile). Meitou: `CombatSlot.BreakOutTick`.
A won roll plans a defence (+0x1f4 = 1), leaves the stumble for state 3 and clears +0x14c; state 3 (`FUN_14060d0b0`) starts it through `FUN_140609290`, whose chooser, the fighter still
stumbling (`FUN_140435570`), takes only `is stumble dodge` rows; with none it gets no technique and 1.2 s, but the stumble state has ended either way (**Verified**).
The stumble clip is faded out, not cut, either way (**Verified**, decompile and base data): `FUN_140609290` (called with 0 from state 3) first moves every layer of manager 1 flagged +0x5c
to the fading list (`FUN_1405b36f0`), and a stumble dodge then clears manager 1 too (`FUN_1405b7800` -> `FUN_1405b35c0`). +0x5c is the ANIMATION record's `is action` or `layer` "all"
(`FUN_1405ba280`; `layer` "all" and any name but lower / overlay / two others puts the layer in manager 1), and every stumble record of the base game is `layer all`, `is action`. The fade
needs a swing still incoming on that tick (the start's `FUN_140665e00` pick); without one the clip plays on (**Observed**). Meitou: `Act`, step 2 (`StumbleClip` dropped only with such a
swing), `AnimationSystem` (a stumble action whose `StumbleClip` is gone fades out; a fading one-shot layer then freezes, [animation](../animation.md#layer-managers)).
Knockback is the clips' root motion only (**Observed**: no impulse in these functions; [animation](../animation.md); ragdolls: [ragdolls](ragdolls.md)).
A blocked blow neither staggers nor pushes (`FUN_140665540`). A shackled defender is knocked out instead 25% of the time; a defender whose fight is off: [stagger outside a fight](#fight-lifecycle-and-orders).
**Verified** (`FUN_140520490` → `FUN_14051eab0`; `FUN_140435570` → `FUN_1405b3a40`): the clip plays at its record's play speed
(no stat or CONSTANTS factor) and the stumble state (8) lasts until the clip is past 0.98 of its length (`DAT_14168db34`), so
`mid blow` holds about 4.5 s; nothing else times it. The clip pick weighs a record ×0.25 when it is the one playing (`FUN_14051f420`).
Blocks: the defence update (`FUN_140609c70`) plays `<anim name> override` (the clone with right-arm override bones, `FUN_14086dfe0`)
when `param_2` is set (`CombatClassAI::blockState` `FUN_14060a190` sets `param_2 = 1` when the current technique has `is dodge`, `0` for a plain block;
the stumble break-out passes `0`).

## Pacing

**Verified** (`re_spec` decompilation of the fight tick `14060d6a0`): there is no wait before the first swing; a fight decides on its first tick.
Defence pools (`FUN_140887970`): the table is the fighter's weapon category (CharStats +0x1f0), **forced to 5 (fists) when the right arm does not work**
(the byte at `*(CharStats+8)+0x165`: CharStats +8 is the medical object, +0x165 its right-arm-ok byte, **Verified**: the same byte `FUN_1408c5f40`, `FUN_140885eb0`
and the arm gate `FUN_1409991d0` read, and `FUN_140649320` clears it for a `collapse part` bit 2 part that is a stump, crushed or down; the left arm, +0x166, is not read here).
An armed fighter only ever blocks (block rows need `is dodge` 0, so the "Dodge back" rows flagged as blocks
are not blocks); a fighter on the fists table dodges on its dodge-chance roll (and then finds no block row: every unarmed block row in the base and the common mods is `is dodge` or disabled, **Verified**
from the COMBAT_TECHNIQUE rows), so **a character whose right arm is out cannot block, only dodge**, and both arms out is the same;
a left arm out alone keeps the hip weapon and its blocks, but a weapon in the back section is not drawn then ([Arms](#arms)).
Against a fist blow (the attacker not an animal, its CharStats +0x1f0 5) the block chance is x min(max((the defender's raw martial arts - 0.75) / 0.35, 0.5), 1.1)
before the roll: 1.1 from level 2, 0.71 at 1 (`FUN_140887970`, **Verified** disassembly; the dodge chance is not scaled). Meitou: `DefenceFormulas.FistBlockFactor`. Meitou: `Fighter.Weapon` (null without the right arm) gives `TechniqueCategory` 5 and `CanBlock` false;
a stumbling one breaks out only into the `is stumble dodge`
rows, after a roll of `FUN_140885d80` against the strongest attacker whose swing is at 10-99 % (`FUN_1406085e0`). A blow from behind is met as
direction 7 (from 1) or 9 (from 2/3) (`FUN_1404356c0`). A target playing a hit reaction grants 1 attack slot (`FUN_1406661d0`).
**Verified**: after an attack the fighter waits 0.6 s after a hit, 0.3 s blocked, 0.2 s dodged
(`FUN_14060a2f0`, `FUN_14060d6a0`; flat, no stats). The wait starts at the later of two points: the clip past 0.98 and `+0x14c <= 0` (`FUN_14060a590` `0x14060a8cb..0x14060a90b`: when `+0x14c > 0`, a full swing stays in state 0 until `+0x14c` clears and then always arms `+0x144`; a stop-frame cut calls `setState(4)` immediately, arming `+0x144` when `+0x14c <= 0` and skipping it only while `+0x14c > 0`, **Verified** disassembly; live, 1.0.65, every frame of melee fights between people and against Beak Things: 879 of 923 cut swings went into the wait, with no defence inside it and a median 0.6 s to the next swing) and the clip's end marker, the technique's `acceptable end time` (`FUN_1405b34b0`: a clip is
busy while its progress is under the marker, and the wait counts only while none is busy; a record that stores 0, as most mods' do, is never busy). While +0x144 is set the
fighter is forced into state 6 every tick (`FUN_14060d6a0`, the pause block before the decide step), so it neither decides nor starts a defence: a blow at it in its wait is
met only by a plain block still held in `+0x150` (state 6's "attacked" test, `FUN_1402b3800`, sets state 4 and the pause block puts it back). Only a hit reaction (`FUN_14060cf60` clears +0x144)
or the wait's end releases it. Meitou: `CombatSlot.PauseUntil`, `CombatTuning.SwingFinished`.
**Verified** (`FUN_14060d6a0`, technique +0x40 = `acceptable end time` / `num frames` from `FUN_1406684c0`): a target that goes down, dies or is caged mid-swing is dropped
only once the clip's own progress reaches that marker; then the clip fades (`FUN_1405b3c60`), the fighter re-decides on the same tick and the chooser, its opponent pointer
just cleared, picks a new target at once. The drop comes before 0.98 arms +0x144, so a kill has no post-swing wait: the clip's tail is the pause, and a later blow of the
combo still resolves against the zone (the swing update runs on in state 0). Base martial-arts tails after the last blow (frames): Double strike 31→40 of 57, Double punch 23→33 of 52, kicklow 22→35 of 40,
shotei 18→36 of 45, badpunch 24→38 of 45, mega kick 32→54 of 63, jump knee 40→75 of 80; a row with marker 0 drops at once. Meitou: `CombatSystem.FinishingSwing` (before, the
swing was cut on the killing blow's tick and the next one started at once). Before swinging, an attacker in reach asks its target
(`FUN_14060c670` → `FUN_140666a30`): target swinging at it → the attacker blocks; target stumbling, actively defending against someone else (state 1, `+0x144` clear: `FUN_140609290` never sets `+0x144`) or told to (state 3 with plan 1), or with another incoming attack already queued (`+0x240 != 0`) while free of its own swing or fighting the asker →
attack with no initiative roll; otherwise an initiative roll on both attack skills (`FUN_140665370`, the skill roll above). If the asker wins,
the target blocks. If the target wins while swinging at someone else, the asker gets state 5 (circle, re-asking next tick with no lockout); if the target is free and targets the asker, the asker is told to defend (plan 1): it stays in state 3 until a defence starts or its 0.5 s wait runs out, and only then asks again (`FUN_14060d0b0`, below); with no free slot it is refused too, and waits
(see [Attack slots and circling](#attack-slots-and-circling)). `max simultaneous hits` caps one blow's targets ([attack zone](#attack-zone));
`power N` multiplies hit N's packet; `limb N` picks the punch/kick sound.

**Verified** (defence timing and multiple attackers; `FUN_140665cf0`, `FUN_140665e00`, `FUN_140667b40`, `FUN_1406083d0`, `FUN_140609c70`, `FUN_140665fa0`). A swing's *progress* (CombatClass +0x140) is the
attack clip's progress divided by the `anim blocked frame` fraction of the blow to come (idx = blows passed), so it reaches 1 at the blow's impact, not at the clip's end; 1 once every blow has passed;
-1 stumbling, -100 down. Every progress test of the defence reads it: an incoming blow counts when 0 < v < 1; the stumble break-out window is 0.1 <= v < 0.99; a swing is cut short for a defence
when the swinger's own v is under 0.5 and an incoming blow's v is 0.5 or more (so for a katana whose blow is at 0.4 of the clip, a defender aborts at 0.2 of the attacker's clip); a target "swinging
at the asker" (the ask's refusal) is 0 < v < 1, so the asker may swing once the target's blow has landed. **Who is incoming**: the defender's list (+0x220) is rebuilt each tick (`FUN_140667b40`) from its engaged
list (attackers that asked it, i.e. that target it) and its declaration list (an attacker pushes itself on its own target's list every tick of a swing, `FUN_14060bcf0`), keeping those with 0 < v < 1 that have it in
their hit candidates or target it. So a defender reacts only to attackers that target it (a blow from one that targets someone else is met only with a defence already playing), and to the
one whose blow is most advanced (largest v). **One technique at a time** (+0x150): the outcome (`FUN_140665fa0`) compares the current block's direction with the blow's, whoever swings, and needs the clip past 0.5, so
one block covers every later blow of its direction while it plays. The blow's side is worked out **at the impact** (`FUN_140436520`): the swing's own direction, turned to the rear one (1 -> 7, 2/3 -> 9)
when the front/rear test `FUN_140435600` (the attacker's current position against the defender's and a heading vector it holds now, +0x640 -> +0xd0) says behind; nothing is stored at the pick. So a
defender that turns between the pick and the blow is judged on the new side (Meitou matches: `Apply` reads `HitOutcomes.Facing`/`Behind` again); the defence update re-picks (`FUN_140609290`) when the most advanced incoming swing changes, its blow index changes or the 1 s timer
(+0x274) runs out, only for a non-dodge technique whose direction differs from the new blow's; a failed new start ends the defence (state 4, no defence for 1.2 s). Dodges are never re-picked. There is no
limit on blocks other than this: a fighter blocks one blow at a time, its swing or wait excluding it. Meitou: `CombatSystem.SwingProgress` (before this the clip's own progress was used, so
a swing was never cut short for a blow before its impact: a skilled fighter alone against four blocked 17 % of the blows at it in a sandbox battle, 34 % with it), `Reconsider`. The swing's update stores its progress and, past the blow, resolves the
blow in the same call (`FUN_14060d6a0` → `FUN_14060ce30` → `FUN_14060a590`, **Verified**), so a defence never turns to the next swing before the blow it met is resolved; Meitou's strikes apply after
every fighter's step, so `Reconsider` changes nothing on a tick a blow lands.
**Verified** (defence start and hold; `FUN_140609290`, `FUN_140609c70`, `FUN_140665e00`, `FUN_140887970`, `FUN_1405b7600`/`7800`). The incoming pick takes the largest v with `<=`, so on a tie the
later one in the +0x220 list wins and stays picked (no flip-flop). The pick takes only 0 < v < 1 (a blow landing now starts nothing). A defence starts only once that v is 0.1 or more
and the defender is in that attacker's attack zone list (`FUN_140608460` over +0x1e0, the list `FUN_1406087a0` builds at the attack start `FUN_1402b4570` and at each blow's impact
`FUN_14060a590`); else no technique, retry in 0.1 s, +0x274 = 0.25 (a started one sets +0x14c to 0.2). The break-out's start goes the same way. Its clip
starts **at once**: nothing times it so its blocked frame meets the impact; speed = CombatClass+400 +0x18c x technique +0x28. The chooser pools, on a passed roll, only rows of the blow's
direction, on a failed one only rows of another direction in the same group (`FUN_140665630`); an empty pool returns none and the caller sets 1.2 s (+0x14c) either way, so "no row for that
side" is the same as a failed roll. Each defence tick replays the technique through `FUN_1405b7600`, which finds the playing layer by name and continues it; a re-pick to the same technique
continues it too, a different one clears the layers and starts fresh (`FUN_1405b7800`). **Verified** (`FUN_14060a190`, `FUN_140609c70`, `FUN_140665fa0`, `FUN_1406082f0`, `FUN_1405b4bb0`, `FUN_140665490`, `FUN_14060cf60`): `CombatClassAI::blockState` passes `param_2 = 1` when the current technique has `is dodge`, gating off both early-exit branches (`param_2 == 0`), so a dodge never ends when incoming blows pass and always plays until clip progress > 0.98 (`DAT_14168db34`, entering state 4 with no wait); a plain block (`param_2 = 0`) is held while any incoming swing has 0 < v < 1, then ends setting both `+0x148 = 0.2 s` (`calculateDeadTime(2)`) and `+0x144 = 1` (`CombatSlot.PauseUntil`). Neither `_getHit` (`FUN_140665490`), `startupState` (`FUN_14060cf60`), nor plain-block end (`FUN_140609c70`) clears `+0x150`: `stopActionAnimations` ignores `isAction = 0` plain blocks (so a plain block keeps playing through a stumble, and `initialiseBlock` `FUN_140609290` reuses a matching active plain block via `runCombatAnim` `FUN_1405b7600` preserving its progress), while removing a finished plain block from `addList` makes `getAnimationProgress` (`FUN_1405b4bb0`) return `1.01f > 0.5f`; since `canBlock` (`FUN_1406082f0`) checks only `asAnimal() == NULL`, `_iHitYouAreYouHit` (`FUN_140665fa0`) still blocks matching-direction blows during both stumble and the 0.2 s post-block pause until `+0x150` is overwritten (attack start, failed or different defence start, or fight end). Meitou: `CombatSlot.HeldBlockTech` / `HeldBlockEnded`. A held block stays on its last frame (**Observed**, static reading of `FUN_1405b7600`'s stack arguments: its replay passes the loop flag
+0x5d off, so the layer's time clamps at the clip's end and its progress +0x54 stays 1). When a start from deciding fails on its outer path (no swing under 1, or the attacker
itself blocking) with a plain block current, `FUN_140609200` replays that block at -0.3 x its speed (`DAT_1416f6648`), lowering it slowly (**Observed**, rarely reached; Meitou: not modelled).
The front/rear heading is the movement object's current unit heading (+0x640 +0xd0, [fight steering](#fight-steering)).
**Verified** (`FUN_140666400`, `FUN_140609c70`, `FUN_140609290`, `FUN_140665580`, `FUN_14060a190`): `CombatClass::blockState` (`FUN_140609c70`) calls `setAttackTarget` (`FUN_140665580`, updating `+0x290` without touching a focused target `+0x2c8`) and `lookatTarget` (`FUN_140666400`) **before** `convertCutDirection` (`FUN_140436520`); `initialiseBlock` (`FUN_140609290`) also calls `setAttackTarget` when a defence starts. Thus each defence tick turns the defender at once towards the followed attacker when it is over 5 away (3D, 25 = 5²) and sets the movement's look-at to it — before judging front/rear for re-pick or impact — except while the current technique is a block (+0x2c) of direction 7, 8 or 9, which is met turned away (Meitou: `Reconsider` writes `Next[i].Yaw` before `BlowSide`/`ChooseDefence`, `ApplyBlow` reads `table.Next[d].Yaw`, `RetargetOnBlock` updates non-focused `TargetSlot`). The defending band (slot 12) is kept to the followed attacker (limit 16), or, with a
focused target (+0x2c8, orders 5 and 61), to that one (powerThrough, limit 18). There is no conflict for a focused defender: the fight steering (`FUN_1402af1e0`) holds the band target (+0x150 of its
struct) and the look-at (+0x130, the hand `FUN_1402ae2e0` writes) apart and faces the **look-at** (the flat unit vector to it, the band target only when no look-at is set; its velocity while
running), so a focused defender keeps its band to the pick and faces the followed attacker (**Verified**, decompile). The look-at is written by `FUN_140666400` (attack start, defence, and state 6 `WaitingStateAI::update` `FUN_1402b3800`, skipping the turn whenever `+0x150` holds a rear block 7/8/9),
the swing update `FUN_14060a590` and state 5 `FUN_1402b3180` (both from +0x290, the current opponent `FUN_140665580` sets: the target in state 5/6, the followed attacker in a defence); state 3 (`startupState` `FUN_14060d0b0`) and stumble (`FUN_14060cf60`) write none, and nothing
clears it, so during a rear block (or while `+0x150` still holds one in state 6), which skips the turn, it keeps the last one. The seek and the power-through cone run along the line to the band target, the side-step snap and the speed
caps along the facing. Meitou: `SteerState.Face` (set by `PursuitSystem.LookAt`; a look-at that is gone falls back to the band target, an engine reading), `CombatSteering.Velocity`. Meitou: `PursuitSystem.BandTarget` (the band; the player's pick is the focused target), `CombatSystem.DefenceAim` (the turn, also when
not steering, e.g. on Hold). Animals never defend: for a defender whose `asAnimal` (vfunc 0x248) is set the start takes no technique, sets +0x14c to 2 s and succeeds, and the defending state (`FUN_14060a190`)
goes back to deciding at once for want of a technique (`FUN_140609290`, **Verified**). Meitou: `React`, `CombatTuning.AnimalNoDefenceSeconds`. An animal never reaches the stumble break-out: the take-hit (`FUN_1404391f0`) picks a stumble clip only when `asAnimal` is null and
the stumble state (8) is planned only with a clip (`FUN_140665490`) (**Verified**); Meitou matches (`AnimationSystem.ChooseStumble` returns none for an animal).
Meitou: `CombatSystem.MostAdvanced` (the followed swing; an exact tie keeps the followed one, else the lower slot, since the grid's order is not stable), `React` (start),
`Reconsider` (the update; it follows the furthest swing during a dodge too, as `FUN_140609c70` updates +0x1a8 before its technique checks), `ReactionEnds` (a blow counts as on its way until the attacker's state shows it struck: strikes apply after every Act, a far attacker's at its own step), `CombatTuning.DefenceStartProgress`. A held block's progress
is clamped at 1, so it keeps blocking. A blow decided again draws afresh (`ChooseDefence` salts the blow's roll counter with the tick). The zone list: `AttackZoneLists.Contains`, double-buffered,
so a defender sees the list an attacker built last tick (the original reads it in its own update order).

**Verified** (decompile of `FUN_140666a30`, `FUN_140665650`): a target answering a request is asked by anyone, not only its own target. It
turns to attack the asker (`FUN_140665650` sets its opponent +0x290/+0x298 to the asker) only on the path taken without a current opponent, in
the wait after its swing (+0x144), or in a state other than attacking (0) or defending (1); while it swings at or defends against its opponent
the asker gets the plain answer (defending, or told to: the asker may swing; attacking: the initiative roll, a lost one refuses the asker) and the target
keeps its opponent. One whose fight task does not run (+0x130) is not turned at all. So a fighter in a crowd finishes its combo on the one it started
it on. Meitou: `CombatSystem.TurnOnYielder` (without the +0x130 test a body lifted out of its fight swung at its carrier, #3588; before, a
fighter mobbed by a squad switched target between the blows of a combo, 46 times in 30 s on the save of #1248, and the later blows went to
the new target's place with the heading still on the old one: 4 of 16 blows found nobody; after, every blow at a standing target landed).

**Observed** (decompiled, not measured in game), with several attackers: Deciding
(`FUN_14060c8b0`) tries attacking first and defends only when that fails; a waiting fighter that is attacked goes
to deciding, except in the wait after its own swing (above). During its own swing a non-animal fighter aborts to defend (`state = 3, plan = 1`, ignoring `+0x14c`; `startupState` `FUN_14060d0b0` immediately stops the swing and either starts a defence when `+0x14c <= 0` or holds the defence plan on `+0x148` until `+0x14c` clears) while under 50% of it with an incoming blow past
50% (`FUN_14060a970` -> `FUN_1406083d0(0.5, 0.5)`, **Verified**). **Verified** (`FUN_14060a970`, `FUN_14060a590`, `FUN_1404394f0`, `FUN_140665540`; base `COMBAT_TECHNIQUE` rows): blocked blows do not stop the attacker's swing or multi-hit combo (`_blockHit` `FUN_140665540` sets `+0x274 = 0.01 s` and `+0x148 = 0.2 s` on the defender); while anyone attacks the swinger (`+0x120 != 0`), `FUN_14060a590` checks `anim stop frame` (`+0xc` of the blow struct) every tick against `clamp(blowsPassed, 0, numBlows - 1)` after `FUN_140666520` updates `blowsPassed` (`+0x268`), calling `setCombatState(4)` once reached, then the `+0x144` wait (Pacing above). Thus 2-hit combos (`ma Double punch mid` stop frames 15/32 of 52, `ma Double strike` 19/38 of 57, `ma jump knee` 29/75 of 80, `Downward combo`) cut only at their final blow's stop frame, whereas `ground attack L/R` (stop frame 1 < strike frame 27 of 50) abort before striking (`CombatSystem.SwingOn`, `ApplyBlocked`). The defence covers the most advanced incoming blow from anyone; a failed defence roll means
no defence for 1.2 s (+0x14c). A dodge ends past 0.98 of its clip and decides at once; a plain block with no swing left at it
ends with the 0.2 s `+0x144` wait (Pacing above).

**Verified** (decompile; the waits are `deadTimer` +0x148): there is no wait before the first swing (`startupState`, state 3, enters the
planned state at once). Deciding sets the wait to 0.5 s before it asks; the impact check overwrites it by outcome, so a swing that finds
nobody in its [attack zone](#attack-zone) waits 0.5 s, and the loser of the initiative roll (plan 1) decides again after at most 0.5 s.
So does an asker told to defend against its target's swing, and one whose ask fails outright (`FUN_14060c670` returns 0: not let in by its
target, no body room, out of asking range) with a blow coming at it (`FUN_14060c8b0`); one that finds no free slot goes on circling. On the
asked defender's side (`FUN_140666a30`), an attacker winning an ask writes `deadTimer = 0.2 s` (`calculateDeadTime(2)`, only if `<= 0`) and
sets state 3 / plan 1 only when the defender is neither stumbling nor blocking nor swinging; fighting someone else with `+0x144` clear while
already defending (`state == 1` or `state == 3 && plan == 1`) returns 0 without touching the defender's state or timer, and while attacking
sets only `plan = 1` / `+0x120 = 1` without setting state 3 or `deadTimer`. While it waits, a blow that lands without a stumble clip sets the wait to 0.2 s
(`FUN_140665490`), an animal meeting a swing decides again at once (`FUN_140609290`, `FUN_14060a190`), and winning its
opponent's ask starts its attack. Meitou: `CombatSlot.AskTick`, `CombatTuning.YieldSeconds` (0.5 s asker), `CombatTuning.AfterBlockPause` (0.2 s defender).
**Verified** (`SingleAnimation::update` `FUN_1405b1700`): combat clip progress advances in continuous floating-point time (`time += dt * speed`,
`progress = time / length`) rather than rounding total clip duration up to whole ticks, so blocks cross 0.5 on the exact tick `elapsed * speed / clip > 0.5`. Meitou: `CombatSlot.AttackExactTicks`, `ReactExactTicks`, `HeldBlockExactTicks`.

### Attack zone

**Verified** (`calculateTargetsInAttackZone` `FUN_1406087a0`, `attackImpactCheck` `FUN_14060a2f0`; field names KenshiLib). At a blow's impact
frame the blow resolves against every character in a box ahead of the attacker, at most the technique's `max simultaneous hits` (+0x54), in
the list's order; each outcome sets the wait (the last wins) and each one's own block or dodge decides it (`Character::hitByMeleeAttack`,
HitMaterialType: `HIT_MISSED` dodged 0.2 s, `HIT_SWORD` blocked 0.3 s, flesh or metal hit 0.6 s).

- **Box**: heading f = the movement direction (`AbstractMovementBase` +0xd0, horizontal); k = the size (Character vfunc 0x390), s =
  lerp(k, 0.45, 1), r = `myRadiusX` (+0x1a0, the race's `pathfind footprint radius`), L = the weapon's length (CharStats +0x200). Centre
  (L/4 + r + max(0, attack distance − |pos − attack start|)) s ahead; half-extents (width, height, depth) (r + 0.5, 25, L/2) s, or
  (13, 8, L/2) s when the impact point's direction is `CUT_LEFT` or `CUT_RIGHT` (a horizontal cut sweeps wide and low). Then
  h = max(0, (offset − `getRadius`) / 2), `getRadius` = k × footprint: the centre moves back by h and the depth grows by h. The height
  follows the ground (a down ray, clamped to ±15 of the feet, +9). Physics overlap query, at most 20 bodies.
- **In it**: a character that is not an ally (`isAlly`), not unconscious (`isLiterallyUnconciousNotPretending`), and an enemy (`isEnemy`)
  or the current target; also a slave (slave state 1) that is not the attacker's ally, when the attacker's faction is not the player's (+0x250
  `isPlayer` null) and not anti-slavery (faction +8). Although `calculateTargetsInAttackZone` contains a type-0 building branch, it calls
  `FUN_1407862e0` with `type = 1` (characters only, dynamic shapes, mask 3), which rejects every object whose `vfunc_0x20` is not 1 (**Verified**,
  decompile of `FUN_1406087a0` and `FUN_1407862e0`);
  stray melee blows therefore never hit doors or walls in the original game. Only `Task_BashDoor` invokes `hitByMeleeAttack` on `DoorStuff` (losing
  clamp(f, 20, 60) × 0.015 of its construction progress, a broken door nothing) and `WallBuilding` (clamp(f / 2, 10, 60) × 0.003, destroyed at 0;
  a gate building's slot 62 is a no-op, [damage](buildings-production.md)).
- Per target the attacker frees that one's attack slot (`AttackSlotManager::freeSlotH`), and after a hit or block takes it off its own engaged
  list (`removeAttackerH`, [attack slots](#attack-slots-and-circling)).

### Enemy test

**Verified** (decompile of `FUN_14079c950`, Character vtable slot 125 (+0x3e8) of `Character`, `CharacterHuman` and `CharacterAnimal`; `FUN_140678960`,
`FUN_140678830`). `isEnemy(A, B)`: never when B is of A's faction. When their squads differ, A's squad memory decides first: B tagged TEMP_ENEMY
(bit 4 of the entry's short-term tags) in A's squad's memory, or, when A is the player's faction (+0x250), A tagged TEMP_ENEMY in B's squad's
memory, makes an enemy; B tagged TEMP_ALLY (bit 3) in A's squad's memory makes none. Only then the disguise, slave-owner and faction relation
tests run. So a squad that remembers the player as a temporary enemy is the enemy of every member of the
player's faction whatever the faction relation, and a sweep takes all of its members in the attack zone. Meitou:
`CharacterFacts.RegardsEnemy(World, SquadMemory?, FactionRelations?, a, ac, b, bc, disguise)` is the whole test (the squad memory part
`SquadMemoryEnemy`, then the faction part as [perception](perception.md#sense-tags-who-is-an-enemy) "Slot 125" gives it, with no coexistence
test), and every caller of the original's slot 125 asks it with the caller's disguise flag: the look's sense tags and through them the attack
finders, the master's enemies (goal 41), the threat test's innocent victim, the attack zone, the line of fire, the steering's repulsion and
the circling's friend scan, the turrets, the medics' finders, the sight crimes and the premises trespass, the witnesses of an assault, a
treason and a kidnapping, the shoo, goal 204's finder and perceived bounty (`ArrestSystem.Enemy`), the bail offers and the forager (flag
clear), the warden, goal 169's put-down, the liberators, the test of a protected character's own target when a mate joins its fight
(`CombatSystem.BestAttackerOf`, #2235: a squad that picked the fight, such as Hungry Bandits at relation -10, is joined whatever the
relation), the context menu's medic verbs (`World.RegardsEnemy`, the lead's), the interface's Hostile and Lua's
`Character:isEnemy`. Checked on the save of #1239 (a maxed fighter against a squad of Hungry Bandits, 30 s windows):
before, 23 blows thrown and 18 landed, never two victims to a blow; after, 11 thrown and 18 landed.

**Verified** (disassembly of `FUN_1406087a0`): "attack start" is `CombatClass` +0x15c, written at each attack's start by `FUN_1402b4570` (the fight start's write is only the initial
value), so `moved` is the 3D distance from where this swing began, in any direction: the attacker's own drift, backing or circling counts, not just a lunge. The clamp is max(−1, attack distance − moved)
(the constant at `0x141684fcc` is −1.0, not 0). The list is built at the attack start and again at each blow frame (`FUN_14060a590`); the one-shot flag +0x1d4 is cleared every fight tick (`FUN_14060ce30`),
so each blow resolves against the heading and positions of its own impact tick. The start gap and the zone agree for a body that has not moved: the zone's far end is (0.75 L + r + attack distance) s,
the start allows gap ≤ attack distance + L/2, i.e. a centre distance of attack distance + L/2 + 1.5 r k + r_t, which is under it when L ≥ 2r. A swing whose attacker has drifted `moved` ≥ attack
distance loses the term and reaches (0.75 L + r) s only. See [Facing and movement in a swing](#facing-and-movement-in-a-swing).

**Verified** (decompile of `FUN_1402b4570`, `FUN_140666400`): the attack start turns the attacker to its target's place (when over 5 away) before it
builds the list, so a target that stood behind it is on the list from the start and may defend. Meitou: the fighters act after the tick's move
step, so the turn itself is written by the next one, and `CombatSystem.StartAttack` passes the heading it takes (`TurnsTo`, shared with `SwingAim`
and `DefenceAim`) to `RecordZone`; with the heading of before the turn, such a target stays off the list until the blow and never defends against it.

Meitou (`CombatSystem.Strike`): the box above in 2D, a body counting when its size-scaled footprint circle meets it and its feet are within the
half-height + 9 of the attacker's; the order is the target first, then by distance (the physics order is arbitrary). Stray blows do not hit doors
or walls (only `LockSystem` door bashing and wall smashing do, [locks](locks.md#cutting-and-breaking-285--185-cut-286--186-break)). A defender that is not the attacker's target defends only with a block or dodge it is already playing.

**Verified** (`FUN_14060a590`, `FUN_14060a2f0`): the zone and the impact check run inside the swing update itself, on the tick the blow index (+0x268) passes the previous tick's (+0x26c), and the hits apply at once. A blow therefore lands even when that same tick also ends the swing (a stop frame, a blocked frame at or past the end) or starts the next one. Meitou (`CombatSystem.Apply`): the blow effect carries its technique; only a hit, knock-out or kill applied earlier on that tick (`CombatSlot.CancelTick`) takes the swing from its attacker, and the attacker's swing state (stop, last outcome) is touched only while the effect's swing is still current; one that ended on that tick gets its pause from this outcome. Before, such blows were dropped (about 1 to 4 per cent of blows in battles of Shek vs bandits, more in the duel scenarios); measured in `--battle` runs.

**Observed** (`FUN_1407862e0`, the one caller `FUN_1406087a0`): the overlap query is asked for objects of type 1 (characters) only, at most 20, in the physics scene's order.

### Facing and movement in a swing

**Verified** (`FUN_14060a590` the swing update, `FUN_1402b4570` the attack start, `FUN_14065ffa0` the movement update, `FUN_14065e240`, `FUN_140665250`, `FUN_1406084e0`; constants read from the binary).
Whether a swing connects is settled by these four rules, none of which the engine had before:

- **No facing test to start**: the start (`FUN_1402b4570`) tests only the gap (above); it never checks the angle to the target.
- **A swing or dodge has no steering.** The attack start and every swing tick set the movement's animation-driven flag (+0x37c = 1, `FUN_14065e240`), and the animation layer manager sets it while any relocating layer (which includes every dodge) plays (`FUN_1405b5c30`); in the movement update (`FUN_14065ffa0`) that selects the
  branch that moves the body only by the last animation root-motion displacement (+0x380, written by the animation update `FUN_1405b68c0` from the relocating clips) divided by the frame time. The fight
  steering (bands, repulsion, footwork speed) does not run until a state with its own update clears the flag again (`FUN_1402ae900` and the states 5 and 6 updates do, `FUN_14060cf60`/`FUN_14060d6a0` too).
  `AttackState` has no update, and `CombatClassAI::blockState` (`FUN_14060a190`) returns immediately after `FUN_140609c70` when the current technique has `is dodge` (`+0x2d`), never calling `FUN_1402ae900`; the band the older notes gave a swing is `AttackState.Enter`'s walk when no technique is in reach. So during a swing or dodge the fighter neither closes in nor drifts: it moves
  by the clip's root motion (the technique's `Bip01` track) and the push of the bodies round it.
- **The heading is set at once, not turned.** `FUN_140665250` (CharMovement vfunc 0x30) writes the normalised direction into +0xd0; vfunc 0x38 (`FUN_14065dc90`) points it at a position. The attack start
  calls vfunc 0x38 with the target's place when it is over 5 away (`FUN_140666400`; the constant at `0x1416ad4b0` is 25 = 5²). Each swing tick, while no blow has passed (+0x268 = 0), the swing's progress (+0x140)
  is under X and the aim point (target's place, plus its velocity × 1.2 s when the target's movement mode +0x378 is 0, i.e. not in fight steering) is over 8 away (`0x1416ad81c`), it sets the movement's
  look-at to the target and faces the aim point (over 5; always when over 8). X = `FUN_1406084e0` = max(0.6 (20 − D) / 20, max(0.1, (4 − n) / 3)); D = the target's defence rating (`FUN_140886290`: the fist
  attack rating for fists, else melee defence + weapon block bonus + the +0x124 term + 20 when guarding) less the attacker's attack rating (`FUN_140884ee0`); n = the target's CombatClass +0x200 + its
  overflow counter (the engaged list's size, [slots](#attack-slots-and-circling)); constants 0.6 (double `0x14168a248`), 20 (`0x141683188`), 4, 0.1 (`0x14167fad0`). One attacker alone: X = 1, so the heading
  follows the target through the whole windup; at three, X = 1/3 at equal skill. After that the heading stays where it was for the rest of the swing (the later blows, the zone is computed
  with that heading).
- **The zone uses the heading at the blow's impact tick** (+0xd0, a logical value; the drawn node turns at ≤ 4 rad/s in the stance, [animation](../animation.md#speed-the-animations-see-and-the-drawn-facing),
  so the body can look turned away while the zone is already on target).

Out of a swing, steering sets the heading to the target every tick ([Fight steering](#fight-steering)), so a fighter that is not running always starts its swing facing the target.

Meitou: `Fighting.Steer` returns false while `AttackTech >= 0` or `combat.IsDodge(st.ReactTech)` (no band, no path: the fighter stands and moves by root motion only), `CombatSystem.FaceTechnique` (`SwingAim`, `DefenceAim`) sets the heading as above, and `MovementSystem`'s steering and
path-facing branches set the heading at once (before, `Turn` at 4π rad/s, which left an attacker whose target slipped past it 100° and more off for the blow).
In a swing, a defence or a stumble `CombatSystem.Move` writes no other heading, so a target that goes round the attacker once the window X has
closed can get out of the zone; a heading that follows the target there leaves it no way round. **Verified** for the stumble: its start
sets the animation-driven flag too, and neither its state's update (`FUN_14060ce30`, `FUN_14060d6a0`, state 8) nor that branch of `FUN_14065ffa0`
writes the heading. Not read for a ranged fighter's stumble: Meitou keeps it facing its target.

### Attack slots and circling

**Observed** (decompiled). CombatClass state +0x1f0: 0 attacking, 1 defending, 3 deciding, 4 re-decide, 5 and 6 below,
8 stumbling, 9 no target, 10/11 chase. The planned next state is +0x1f4.

- **Engaged list** (+0x1f8, `FUN_140666e20`): an asker joins its target's list while the list holds at most 4,
  so 5 fighters at most. A refused asker adds to a two-frame overflow counter (+0x210/+0x214, swapped by
  `FUN_14060cc50`). `FUN_14060c670` joins before it checks reach. A blow that lands or is blocked takes its
  defender off the *attacker's* list (`FUN_14060a2f0` → `removeAttackerH` `FUN_1406657d0` on its own +0x1f8; not after a dodge, **Verified**). The fight task's end (`FUN_1406659b0` mode 2, **Verified**) zeroes the leaver's own list count (+0x200) and +0x228 at once; the attackers keep their target and ask again. The melee alert `FUN_140999f00` and the shot handler `FUN_140999d50` push the attacker too (`FUN_140666e20`, cap included), and
take it off when called with their flag clear: the shooter's aim setter `FUN_1404371f0` and the melee target setter `FUN_140665580` (+0x290) do so for the old target when they turn elsewhere or to nothing; `FUN_140665e00` drops a
ragdolled or carried entry as it scans (**Verified**). Readers: the collector `FUN_1405cb150` (engaged list, then the threats list, then the own target while in combat mode,
all appended) and the target choice `FUN_140666ee0`. Meitou: the alert's entries are `AlertedAttackers` (melee only: a shooter is on the list while it targets the character,
as the fighters whose target it is stand for it), stamped with the owner's `ListEpoch`, taken off by a blow the owner lands or that is blocked, by going down, and by turning from the owner when it fought the owner as pushed (`LeftList`), counted in the cap
(`MayJoin`) and read after the fighters by `BestAttackerOf` and `ChooseTarget`. `Engaged` is a flag on the attacker, so a fight's end raises the leaver's `CombatSlot.ListEpoch` (`EndFight`), a fighter stores the target's epoch when it joins (`JoinedEpoch`), and `CombatSystem.Listed` counts it only while they match; the attacker drops `Engaged` in its own Act and asks again in the same step when it is free to decide.
- **Slots** (Meitou's Faithful setting, saved as 0, passes null, so the loaded `max num attack slots` is used and shown on the slider (a mod may raise it); a number chosen other than the loaded one holds over it: `UserConfig.AttackSlotsOption`, `CombatSystem.UseAttackSlots`; `FUN_1406661d0`, **Verified**) (+0x8, `FUN_140666310`): count = clamp(`max num attack slots` + RACE `extra attack slots`, 1, 5),
  `FUN_1406661d0`. It is 1 while the target is attacking (state 0) or stumbling (its AnimationClass +0x448 has a current stumble clip +0x228; **Verified**).
  The CombatClass constructor also clamps the CONSTANTS value to 1..5.
- A slot is granted by `FUN_140666a30` before its contest, and one that loses the contest keeps it (**Verified**, decompile): with one slot,
  nobody else may ask while the loser defends. It is given back by the last blow of the holder's swing (`FUN_14060a590` → `FUN_140665910`), by any
  blow of the owner resolved at the holder, blocked and dodged ones too (`FUN_14060a2f0`), by the Block timer below, by the slot timers and by the
  start of the owner's next fight (`FUN_1406659b0` mode 0). A swing given up to defend does not give it back (no other caller).
- **Slot timers** (`AttackSlotManager::periodicUpdate` `FUN_140668000`, **Verified**; dt from the AI update, seconds, game or real **Observed** only): each held slot's timer
  grows; past 5 s the holder keeps it only while it resolves and `isAttacking` the owner, past 20 s never.
- **Extra slots are never given back** (**Verified**, decompile: the timer loop `FUN_140668000`, the release `FUN_140665910`, the clear `FUN_1406658c0` and the fight's start `FUN_1406659b0` mode 0 all run
  to `max num attack slots`, only the grant `FUN_140666310` to the sum with `extra attack slots`). With the base value 1, slot 0 goes round and every further one belongs to the first fighter granted it, dead or
  gone too, for as long as the owner's combat class lives. Base races with extra slots (**Verified**, the mods' RACE records): 1 Garru, both Bulls, Swamp Turtle, Crab, Spider, River Raptor, Swamp Raptor, Skimmer;
  2 Beak Thing, Gorillo, Black Gorillo, Cage Beast, Crimper, Boneyard Wolf, Robot Spider Worker, Robot Guard Spider; 3 Leviathan, Big-Bones.
  With a constant above 1 (a mod) the timer's release always empties slot 0's hand instead of slot i's; Meitou frees slot i.
- **The answer to an ask** (`FUN_140666a30`, CombatClass vtable +0x28). `FUN_14060c670` calls it on the *target's* CombatClass with the asker, the
  asker's fighting stat (`FUN_140885e40`) and its +0x14c timer; the return value is the asker's planned next state (+0x1f4): 0 attack, 1 defend,
  5 circle. **Observed**, in order: target's fight task not running (+0x130) → 0; target attacking (state 0, or deciding with plan 0) while
  `FUN_140665420` is strictly between 0 and 1 → 1. **Verified** (decompile of `FUN_140666a30`, `FUN_140665420`, `FUN_140608460`):
  the target gives its swing progress (+0x140) when the asker is in its attack zone (+0x1e0) or is its direct target (+0x298).
  Either case forces defence before the slot check, including a second attacker caught in a sweep. Otherwise, no free slot
  (`FUN_140666310`) → 5; target stumbling (state 8, or deciding with plan 8) or `Character::stumbleState` `FUN_140435570` true (a stumble clip still playing) →
  **mass combat XP** to the target, take the slot again, +0x120 = 1 → 0; target without a target (+0x2a0 = 0xb) → plan 2, slot → 0 / 5;
  the target fighting someone other than the asker (its target handle +0x298 `operator!=` the asker, **Verified**) with +0x144 (`inDeadTime`) clear
  (see [Pacing](#pacing); one fighting the asker goes to the other cases, whatever it does): target defending → XP, slot → 0 / 5; target attacking → XP, then
  a random contest `FUN_140665370` of the two fighting stats (each side's factor 1 + |difference| × a constant for the lower one, two uniform
  draws; true → 5), else slot → +0x120 = 1, plan 1, → 0. Other cases: +0x240 set → target plans defence, → 0; target in Block mode
  (`CharStats::isDefensiveMode` `FUN_1402b2b50`) → 0; else the same contest: asker wins with a free slot → target plans defence, → 0; target wins → it plans to attack
  and turns on the asker (`CombatClass::setAttackTargetHandle` `FUN_140665650`, state 3 unless `FUN_1405b34b0`: an unfinished, non-looping whole-body action clip still plays, then at its next decision), → 1 when the asker is its target, else 5.
  `setAttackTargetHandle` does nothing when the asker already is its target (hand vfunc +8 is "equal"), else stores the asker's handle in +0x2a0..+0x2b0
  and notifies both characters ([being targeted](#fight-lifecycle-and-orders)). A focused fighter is turned this way (and on defence start/switch via `setAttackTarget`) too, while keeping `+0x2c8` (`Picked` / `TaskSlot`) intact so its next pick, at most 1 s later (0.3 s on Hold), returns to the focused target and its blocking/circling band stays anchored to it (Meitou: `RetargetOnBlock`, `TurnOnYielder`, `ChooseTarget`, `Fighting.BandTarget`).
- **Mass combat XP** (`FUN_1408c5e80`) therefore fires on the *target's* stats, once per ask answered in those three cases: being hit at while
  stumbling or already fighting someone. It adds exp gain multiplier × 0.05 to the save-only stat (no consumer found), so it changes nothing
  visible. Meitou: `CombatSystem.MassCombatAnswer` uses the same active defence check as initiative. `ApplyMassCombat` awards XP to stat 31.
- **Target selection** (`CombatClassAI::chooseAttackTarget` `FUN_140666ee0`, from the deciding state; **Verified** decompile). The current target is kept
  while the pick timer (+0x2f0, s) is under 1 (0.3 on Hold). Then a focused target (CombatClassAI +0x2c8, set by orders 5 and 61,
  [lifecycle](#fight-lifecycle-and-orders)) is returned without scoring, unless its path is in the task system's impossible list
  (`AITaskSytem::isPathImpossible`) or refocus mode (+0x2e8) is set. Otherwise three lists are scored: the attackers (engaged list +0x1f8) of
  the AI task's target when the chooser senses it (any entry), the chooser's own attackers, and its threats (SensoryData +0x50). The AI task's target is `AITaskSytem` +0x10, which the
  chooser's end (`FUN_14050ca70`, from `chooseGoal` `FUN_140510ef0`, **Verified**) sets to the chosen goal's target only for goals 45 Bodyguard, 17 Protection, 87, 152 and 124 (operating
  machinery or storage), and clears otherwise: a self-defender (32) or a joiner (15, 143) has none, so only a bodyguard scores its protectee's attackers, and only it gets the +10 term below. A
  candidate must not be crippled (vfunc 0x360), and when a task target (protectee, `AITaskSytem` +0x10) is present must be sensed by the chooser or by the task's target (`FUN_140855960` flag 0: an entry, the character itself, or its conversation partner); without a protectee (`r15 == NULL` at `0x140667511`), every non-crippled candidate on the chooser's engaged and threat lists is kept regardless of awareness (**Verified** disassembly).
  Each list is scored on its own (`FUN_14059e300`) and the best over the lists wins when above -100 (`DAT_1416abef4`, **Verified**); none →
  the sensed-enemy finder `FUN_14059fa70` when the task system's aggro mode (OrdersReceiver +0x30, KenshiLib `AggroType`, 0 aggressive by
  the constructor; no other writer traced) is 0, else no target. The finder (**Verified** decompile) walks the SENSE_ENEMY entries (mask 4, 0x208) that are seen or
  heard now (entry +0x38 / +0x39), not left alone (`FUN_1408569a0`), passing the Hold post test `FUN_140598630` and the area test `FUN_140599f30`
  ([perception](perception.md)) and not friendly (character vfunc 0x3f0), and returns the best by `FUN_14059e300`. So the current target is kept only as a list
  member (an attacker, a threat) or, through the finder, while it is seen or heard and tagged an enemy: one that runs out of sight on open ground is lost at the next pick (a path
  chase does not pick, below). Meitou (`CombatSystem.ChooseTarget` over `CharacterFacts.Senses`, [perception](perception.md#senses)): the lists and the finder as above (the area test left
  out; the leave-alone test is the target score's, below), the aggro mode taken as 0. A melee fighter keeps a valid target during a path chase
  unless its path fails. **Observed** (headless probe on the #1507 save): periodic picks dropped the Shop Guard's target behind the bar's upstairs
  divider, leaving the guard in the attack stance after it reached the bed.
  A pick of a goal's finder that these lists do not hold is the fight's target for its first second only; the [no-choice end](#leaving-a-fight) then ends the
  fight and the goal starts it again.
- **Target score** (`AI::chooseBestAttackTarget` `FUN_14059e300`). Skips ragdolls (`Character::isRagdoll`), candidates the leave-alone test
  `FUN_1408569a0` passes, allies by faction (`FUN_1406b2630`: the same faction or a relation of at least 50, `DAT_141683170`; unless the
  candidate is a slave, state 1; **Verified**, decompile, and in the running game: Hub Ninja Guards whose faction held a player character's at 100
  took 210 and 38, never 34, while he attacked their barman, though their senses held him as an aggressive enemy in their town; Meitou
  `TargetScore.SparesAlly` in the look and its finders, the fight's own choice (a focused target, orders 5 and 61, is not scored and is kept)
  and the assault finder; `BestAttackerOf`'s own ally test leaves allies out before it scores), impossible-path candidates and an obedient slave of the
  chooser's faction (slave state 1, chained with that faction its owner, `FUN_14032e2a0`, and holding job 187; **Verified**, the test gates the
  candidate's whole score; Meitou `TargetScore.SparesSlave` in the fight, look and assault choosers). Leave alone: for
  an NPC chooser, a candidate it does not remember as an attacker and whose faction is not an enemy, when the candidate has diplomatic status
  (`Character::isDiplomaticStatus`: NPC class Diplomat, [ui-screens](ui-screens.md#4-hud-mainbargui)) or is in a war campaign whose +0xc0 is 0; for a player chooser, a candidate not aware of it, conscious,
  of another faction, while the chooser mans no turret, whose intended target is nobody, or who has no aggression towards it, or whose target
  is not the chooser's ally (and an obedient slave leaves alone its master's allies). So player characters never pick an unaware bystander. **Verified** (decompile of
  `FUN_1408569a0`): "conscious" is not down (vfunc 0x30), "not aware" is the candidate's senses lacking the chooser (`FUN_140855960` flag 0), "mans no turret" is the
  chooser's turret handle `+0x260` being null (type 0xb), the candidate's target is its AI's target hand (`FUN_1404357a0`) and its aggression the running task's (status
  `+0xa0`, above 0 `DAT_141681b38`). Meitou `LeaveAlone.Spares`, in every chooser that scores (the fight's own choice, the attack-on-sight look and its finders, the
  assault finder); the AI's target is the candidate's fight target, else its running task's target. Weights are CharStats fields that `CharStats::init` sets
  to the same constants for every character (**Verified** literals; not saved, no other writer found; names KenshiLib 1ce4a16): `STUBBOURNESS`
  +0x154 = 5, `PROFESSIONALNESS` +0x158 = 1, `HOLDING_POSITION` +0x15c = 2, `IMMEDIACY` +0x160 = 2, `IMMEDIACY_MAX_RANGE` +0x164 = 200,
  `MANLINESS` +0x168 = 1, `MURDEROUS` +0x16c = −2. Terms, in order:
  - + stubbornness (×4 when the chooser's prone state, vfunc 0x368, is not 0) for the current target; − professionalness while the candidate
    staggers (its animation's current stumble clip, AnimationClass +0x228, the one `Character::stumbleState` plays);
  - − manliness × (candidate's engaged count `+0x200` + waiting/overflow count `+0x210`/`+0x214`, less 1 when the chooser is its current target; Meitou: `CombatSystem.FightersAt`); a Taunt candidate gets +2 and this term ×0.35; a
    Passive one −1;
  - +10 when the candidate's intended target (state broadcast +0x68) is the chooser's AI-task target, that target is not fighting it back, and
    the candidate has under 2 attackers;
  - with param_6 set (named LawEnforcer by the original TauntExpansion mod) a term from the candidate's state broadcast `+0xa0` and the chooser's
    faction is added first (**Observed**, decompile; which callers set it **Unknown**; Meitou scores none);
  - a player-faction chooser drops candidates beyond a limit only when its caller sets the clamp flag (`FUN_14059e300` param_7, **Verified**): the in-fight chooser `CombatClassAI::chooseAttackTarget` does, every goal finder and the sight look pass 0 (no clamp, so the attack-on-sight look reaches the sight range). The limit is 400 (`DAT_1416abf04`) while the shooting gate `FUN_1407f2840` is false; with a ranged weapon ready (gate true) it is `FUN_140436910`: 800 (`DAT_1416d4750`) without aim data, else the aim object's range x a height factor (1 within a height difference of 20, down to 0.6 when the target is higher, up to 1.5 when lower). `FUN_140436910` compares the linear distance with range x factor, while the controller's own in-range test `FUN_140436860` multiplies the squared range. Meitou: the in-fight chooser only, `TargetScore.PlayerRange` 400, or with `CombatSystem.CanShoot` the crossbow's range (its loaded ammunition's multiplier included) x `RangedFormulas.HeightFactor` from the barrel (`CombatSystem.PlayerLimit`; without it a shooter on Hold dropped a target 700 away at every 0.3 s re-pick, before its aim steadied, #2042); on Hold ×0.01 beyond 40;
  - when the Hold test `FUN_140598630` passes: + range term (×20 for a crippled chooser), + murderous (−2) for a candidate whose fight is off
    (`Character::isInCombatMode`, including ranged combat mode; then the whole score ×0.5 when its intended aggression, vfunc 0x1e8 `getIntendedAggression`, is ≤ 0), the whole score ×0.1 while it gets up
    (+0x278), ×3 when in ranged combat mode (`Character::isInRangedCombatMode` `FUN_1404366b0`, **Verified** disassembly: either turret gunner or crossbowman with `combatMode +0x36` set and a live, conscious target; Meitou: `CombatSystem.IsRangedCombat`) and the chooser is not an animal, −10 when crippled or limbless (`MedicalSystem::isUselessNoLimbGuy`); The "limbless" test `FUN_140644170` is true for a stump in either leg or in both arms (limb states 0 left arm, 1 right arm, 2 left leg, 3 right leg; 1 = stump; **Verified**), shared with the medic finder. Meitou: crippled = crawling or cannot attack (vfunc 0x360 stand-in) or `MedicalState.Maimed`.
    otherwise the candidate is dropped. A candidate whose path has failed (`AITaskSytem::isPathImpossible` `FUN_1405b0290`: the chooser's
    `pathFailures` map, AITaskSytem +0x218, where `notifyPathImpossible` `FUN_140796ed0` stores 20 when a path to it fails) skips these last
    terms and is never picked. (**Verified** order and factors in the decompile of `FUN_14059e300`.) Meitou: `PursuitSystem.PathImpossible`, a
    failed pursuit path leaves its target out of the choice (a player's pick too) for 20 s. **Observed**: the 20 counts down in the AI's 4-frame update and, at 0, is re-armed to 20 while no path exists, else dropped. Meitou reads seconds and, with synchronous paths (headless runs, tests), asks the walkability for a path on the spot when one lapses (`PursuitSystem.PathExists`, while the fighter pursues); with path threads (the interactive game) the lapsed entry is dropped, since that search inside the tick froze 5x play for 200-335 ms, and a renewed chase notes the failure again from the threads' answer.
    **Verified** (decompile): the path chase is where the failure is reported, for NPCs and the player alike: `CombatClassAI` update `FUN_14060d6a0`, in states 10/11, sets the movement's destination to the target each tick and, when the movement then reports no path (its vfunc 0x48 false), calls `notifyPathImpossible` on the target and picks again (`FUN_140666ee0`); `AITaskSytem::update` `FUN_14050d970` does the same for a task target the movement cannot reach, and ends the task. Meitou: the walkability answers an unreachable goal with the way to the reachable point nearest it (a steep slope, a roof, a closed building, an island), which always "exists"; before, the fighter walked to that point and stood there on the attack task for good (**Observed**, scripted box and the Hub's real navmesh, NPC and player's pick: 14 of 21 steep-slope runs stood so, 40 s). The swing starts at a 3D gap (`CombatTuning.Gap`) of at most the technique's reach (`CombatSlot.Reach`, 20.5 for the test katana), while `PursuitSystem.Pursue` stood "in reach" on the horizontal gap alone, so a fighter at the foot of a slope or ledge stood in horizontal reach with no swing. Now `PursuitSystem.Chase` stands only when the 3D gap is within the reach too, and a path whose end leaves a 3D gap over the reach (`PursuitSystem.EndsShort`, measured to the target's place when the path was asked, `CharacterCold.PursuitGoal`) or stops with no unbroken line (`IWalkability.LineOfSight`) across a wall or shut door/gate the fighter will not open or bash (`PursuitSystem.Unreached`) counts as no path (before the fighter's first choice of a technique the reach is the longest of its weapon's, `CombatSystem.SwingReach`): the failure is noted at once (the fighter does not walk to the nearest point), the choice leaves the target out and the fight ends or turns elsewhere (under a second on the slope); the 20 s re-check (`PathExists`) uses the same test. The original tests neither where the path ends nor a line from its end: any answered path is a path (**Verified**, decompile: `FUN_14065e800` is false only in the agent's no-path state 3). So a path to a sleeper over the hole its bed cuts in the mesh, which ends where the walker's radius lets it at the hole's edge, has reached it when a swing from there does and the end is in the sleeper's place (`CombatSystem.ClearLine`, [Combat stance](#combat-stance)): the end need not be the mesh's point nearest the sleeper, and a corner of the hole or a screen beside the bed can lie between. Counted as no path, the attacker left the sleeper out for 20 s, and hit by it could only run (row 35), as its own attacker was left out too (**Observed**, headless run of report #3354's save, a bandit woken in the bed beside). The path request also takes the target's height as its floor (`CharacterCold.GoalHeight`), so a target upstairs is walked to up the stairs, not to the ground under it. Neither the stand nor the swing holds across floors (`CombatSystem.OtherFloor`: either in or on a building and over 20 apart in height): a fighter right above its target is in 3D reach through the floor, and stood there swinging at the air; the original runs down the stairs to it (**Observed**, report #292). Measured on the Hub (zones 20.32/21.32, 25 reachable goals each on the street level, upstairs and ahead of a running target, plus the Storm House floor): none dropped.
    The attack-on-sight look (`AggroSystem`) and every order that is not the player's pick (`CombatSystem.Engage`: mates called in by a sighting, retaliation)
    leave it out too, since each finder scores with this function; the player's pick is dropped at the next pick. Without that, a guard shut in with its enemy
    (a cage, a locked room) was called in again at every look and never turned on anyone it could reach (**Observed**, Meitou: a cage shack in United Cities,
    one fighter stood 7 s at the nearest spot; 0.5 s of that after the change).
  - Range term (`AI::scoreTargetRange`) = (1 − d/R) × w by the chooser's manoeuvre mode ([area](perception.md#the-attack-on-sight-tests)):
    HOLD_GROUND R = 2 (meiDistance + tolerance) = 46, STAY_CLOSE R = meiDistance + 200 + tolerance = 223, ROAM_FAR (the default) R = 200;
    w = immediacy in ROAM_FAR, else holding position (both 2).
  - So a person prefers, in order of size: the attacker of its protectee left unopposed (+10), its current target (+5, +20 crouched or
    crawling), one already fighting (+2 over an idle one), the nearest (up to +2), the least crowded (−1 per attacker). Meitou: `Combat.TargetScore`
    for the aggro look and the fighters' re-pick, candidates and omissions in [simulation](../simulation.md#combat).
- **Deciding** (`FUN_14060c8b0`): pick a target, set +0x148 = 0.5, then ask (`FUN_14060c670`). The ask requires
  centre distance − r_t ≤ +0x150 + (1.5r + L)·k and no other body nearer than r + 2.5 (`FUN_1402e9620`). That test
  (`FlockingTools::getDistanceToClosestCharacter`, called to count non-enemies only) takes the least `range` of the flocking list, 99 when empty;
  r is the race's raw `pathfind footprint radius` (CombatClass +0x280 = r + 2.5, ctor `FUN_14060a9e0`). The list (`FUN_14085a070`) holds every
  other character not down or dead (`FUN_1407d1440`), in a bed or cage (+0x2f8) or sitting on a chair or throne (StateBroadcast +0xb8 `isSitting`, **Verified**; a sitting looker builds none) whose centre is within getRadius_self + getRadius_other + 40
  horizontally and 20 in height; `range` = the 3D centre distance, `isEnemy` = the looker's slot 125 (vfunc 1000) on the other character with the disguise flag
  set (**Verified**, decompile of `FUN_14085a070`; Meitou: `CombatSystem.NearestFriend`).
  If the ask fails: being attacked → defend; engaged → state 5; else state 6.
- **Walking in to swing** (**Verified**, `FUN_14060d0b0` → `FUN_1402b4af0`, state 3 with plan 0): the ask's range is about a weapon's length farther out than any technique starts at (both from the longest
  reach +0x150; the ask adds L·k), so its winner often has no technique in reach yet. It walks in on half the engaged band with `powerThrough` and swings on the first tick one reaches. Meanwhile it asks no more,
  picks no other target and its wait does not run. It gives up when a blow at it is at 0.05 or more (`FUN_1406083d0`; an animal never does), when its line is blocked (state 10), or when someone wins an ask at it, which
  writes its plan to 1 (defend). To other askers it counts as attacking, but with its full number of slots. The winner of a contest it did not ask for (`FUN_140666a30` writes its plan 0) starts the same way,
  with no place, slot, room or range test. Meitou: `CombatSlot.Approaching`, `CombatSystem.StartAttack` / `Asks` / `LosesApproach`, `CombatTuning.InAskRange`; the original's one update order is replaced by the
  last tick's state, so the loser of an approach sees it a tick later (`WonAskTick`).
- **State 5** (`CircleStateAI`, update `FUN_1402b3180`): walk to the target until the body gap reaches max'
  (`FUN_14060cd20` = +0x150 + 1.5rk − L/4, +12 while running without a focused target, minus the [margin](#fight-steering), 1.5rk after the first fight; at least 6; near = m = 1.5rk; `powerThrough` off unless focused). Face the target and ask each
  tick. An ask is no leave to swing: once it was answered, whatever the answer, and no other body is within 1.2 × (r + 2.5) (`FUN_1402e9620`), it re-picks its target (`FUN_140666ee0`,
  re-deciding on a new one) and, with a free slot, re-decides (**Verified**, `CircleStateAI` `FUN_1402b3180`). It takes the slot (`addToSlotH`
  `FUN_140666310`) whatever the target is doing, so a fighter circling in waits for a slot even at a target that is not fighting (**Observed**,
  decompile). One deciding in reach is answered by `FUN_140666a30`, whose first test lets it swing with no slot at a target out of a melee
  fight (+0x130 is set only by a melee fight's `initCombatMode`; the crossbow's shooting task never sets it).
  The attack start (`FUN_1402b4570`) passes `(m, FUN_14060cd20)` with `powerThrough` on when no technique is in reach.
- **State 6** (`WaitingStateAI`, `FUN_1402b3760` / `FUN_1402b3800`): not engaged. Keep the body gap in
  [n/4 + 15, 3n + 25], each end minus the [margin](#fight-steering). n = engaged count + last frame's refusals. Its side speed s goes to
  steering +0x114, which nothing reads ([steering](#fight-steering)). Try to join each tick; re-decide once engaged or attacked.
- **Side-step speed** (unused): drawn on entry as s = 50u − 25. If |s| is below the steering's least speed c (+0x108,
  `FUN_1402ae6d0`), s becomes ±12. c = 30 + 3b + 12u′ with b = 3 + 3u″. For a humanoid, c′ = 3(1 − e)c + 1 and
  b′ = 2(1 − e)b + 1. b′ is kept in 0..20; c′ is at most 90 and at least b′ + 10. So c′ = 11 for an unburdened
  person, 39 or more for an animal.
- Both states also start a 1.5–4.5 s timer. State 6 does not use it; state 5 uses it only in Block mode
  (CharStats +0x128, standing), clearing its own slots each time it runs out.
- **Whose turn it is** (**Observed**, read live on 1.0.65 every frame, one fighter against seven with melee weapons only, 30 fights): the turn goes round. A blow gives the slot back inside the striker's own
  update, and in the same frame the next ready fighter after the striker takes it, in one order that stays the same for the whole fight and differs from load to load (the update order). One circle explains every turn
  with two or more ready ones in 27 fights (445 turns) and 89 to 93 % of them in the other three; a random taker 74 %. A place among the five let close in is given the same way, counted from the target,
  whose blow makes the room (19 of 20 cases with one place and two or more left out).

Meitou (`CombatSystem.HasSlot` / `MayJoin`, `Fighting.Steer`):

- **Round**: `AttackSlotTable.AsksFirst`, in the order of the character table, from the one in whose update the slot was given back (`GivenBackBy`), which for a join is the target. When the lowest table slot always asked
  first, one of the seven on average never attacked (0.96; the original 0.13, the round 0.13) and the busiest began 28 % of the attacks (22 %, 22 %) (**Observed**, headless, 72 fights each).
- **Slots**: `AttackSlotTable` keeps each owner's five holders as the original does (granted and given back in the serial commit, `ExpireSlots` before the tick's asks), the extra ones for good. A server
  boss's own limit is all timed. Before #3406 only a swing held a slot, so after a lost contest the other fighters round the target asked too, each with a roll of its own, and
  a skilled fighter alone in a mob gave most swings up to defend (**Observed**, eight Hungry Bandits on a fighter with attack 48, healed for 60 s,
  eight starts: 16.5 swings thrown a minute before, 20.6 after). On the same tick the fighters
  ask in the round above. Fighters are counted within 300 units. The earlier asks are foreseen from the last tick's state (threads run the fighters apart), counting only those that pass
  the pre-slot gates (`HasBodyRoom` body room, same floor, `CanAttack` / not on Block, within the asking range,
  engaged or joining, not on a path chase; not one in its post-swing wait), so crowded or blocked fighters
  never lock the later ones out and the count is never exceeded. **Verified** by `DuelTests` (5 attackers, target fighting back, 1-3 slots).
- **Circling in** (`CombatSystem.CirclesIn`, `CombatSlot.CircleState`): a circling fighter's ask only takes it back to deciding, where it asks again on the next tick, so it
  has to win the contest there to swing. The first answer still tells on the target (`FUN_140666a30` writes the target's plan): one that loses the contest defends
  (`CombatSystem.AskedAndLost`), one that wins it has the turn, unless it is in the wait after its swing. **Observed** (the original's fighters read tick by tick, one fighter with
  attack 54 against five skimmers with 20 to 36, three fights): the skimmers threw 16 to 24 swings per 1000 ticks together, the fighter 18 to 19.
- **Target out of a melee fight** (`CombatSystem.InMeleeFight`: no fight task, or shooting): a fighter that walked in (a failed ask, out of
  reach included, leaves it circling in, `CombatSlot.CircleState`) still needs a free slot to come in, as in the original. Once in reach
  and deciding, it swings at once with no slot and no initiative roll (nor mass combat experience, which the original's
  answer gives only after this test), so up to five (the engaged list) hit a worker, an idle character or a shooter together; such a swing holds
  no slot (`CombatSlot.SlotFree`). Before, every swing waited for a slot, one at a time in the Faithful setting.
- **Ask while defending** (`CombatSystem.Open`, `ReactionEnds`): only a defence still active this tick grants a free attack, and only to another than the
  target's opponent: that one gets it only while a blow is coming at the target (+0x240), so not against a dodge played out after its own swing.
  When the last blow frees a slot and the block ends, the next attacker contests initiative even during the defender's 0.2 s wait.
- **Attack All** (menu verb 16): the order 16 Attacking enemies in the queue (`FUN_1407fa650` gives the menu's verb with its target, **Verified**), scored by its desire times its
  finder ([ai-tasks](ai-tasks.md#combat-goals)); it fights the finder's pick, not the clicked character, and stays until the finder takes nobody. Meitou: `AttackOrder.All`,
  the entry kept by `IOrderOwner.Repeats`. Given in a fight it ends that fight and picks anew, as any order's replan plans the front from its start
  (`FUN_1405d20d0`, `FUN_140511130`, **Verified**). When the melee row cannot fight the pick (deep water, [melee row gates](ai-tasks.md#combat-goals)), the plan fails and the
  order waits queued, though a lower scored enemy stands on land: the finder has no water test (`FUN_14059f3a0`, **Verified**); `AggroSystem.AttackEntryCheck`.
  A fighter that is in deep water itself goes on under any order (`CombatSystem.FightSwimBarred`): engine choice, as the original's row 4 is read to end the fight of a
  swimming fighter (state 139), which was not seen in the game, and an army sent across a river would stop in the middle of it. An animal fights the pick with
  its own melee row 227.
  As a goal's fight, which it was before, the character's own mind ended it at once when it had no combat goal of its own (#4097).
- **Player's pick**: a target the player picked (right click, Attack Target, Attack Unprovoked; not Attack All) is kept: the winner of a
  roll does not turn on the asker while that target stands (engine choice; without it a losing old foe re-yields every exchange and the
  order never sticks). The original lets the swap happen and returns to the focused target at the next pick (above).
- **Engaged list**: a landed or blocked blow takes a defender fighting the attacker off its list (`CombatSlot.Engaged`): it asks again.
- **Approach**: the [fight steering](#fight-steering) band of its state (max' = max(6, reach − L/4) when engaged, half the band while walking in to swing).
- **First path**: a fight's pursuit path is asked for at once, and again at once on a new target (`CombatSystem.Engage`, the re-pick). The repath wait
  in `TaskTime` (`PursuitSystem`) is not the idle or wander wait (3 to 10 s) a character was in, nor the 2 s wait after a failed path to the old target; left in it a
  fighter stood still for that long before its first step (**Observed**, Meitou: 25 to 79 ticks at 30 per second at the start of a fight, 3 ticks after the change).
- **Joining**: in the round after the target; one not yet in is counted ahead only when it may decide this tick (not staggered,
  defending, or swinging past its abort point), so nobody is left out for a fighter that does not ask (engine choice).
  A path chaser (`CombatSystem.PathChasing`, the original's states 10/11) neither joins nor counts ahead for a list place or an attack slot
  (**Verified**, `FUN_14060c8b0`: with the blocked-line flag set it takes state 10 and returns before the ask `FUN_14060c670`). Its line is tested running too (`Fighting.OnPathChase`): before, a runner never took the chase, so guards running in from
  outdoors or the floor below filled the list and the slots while one beside the target waited on the ring, 25 away, for 17 s (**Observed**,
  `probe escape` on Sho-Battai's prison, #776).
- **Waiting**: fighters left out, and engaged ones in the wait after their own swing (state 6, [Pacing](#pacing)), keep the state-6 band by the [fight steering](#fight-steering); none orbits.
  n (`CombatSystem.FightersAt`) is the target's engaged list plus the askers it refused on the last tick (`CombatSlot.RefusedTick`; a path chaser does not ask, as state 11).
- **Block-mode timer**: an engaged fighter on the Block order (standing) frees the slots on itself every 1.5–4.5 s (`CombatSlot.SlotsCleared`:
  a slot granted before is lost). The +12 while running is in `CombatTuning.StandGap`.
- **Body room** (`CombatSystem.NearestFriend`, `BodyRoom`): the ask fails while a non-enemy's centre is nearer than footprint + 2.5, ×1.2 in
  state 5 (`CombatSlot.CircleState`: engaged, its last ask failed with no blow coming at it). An AI rule, not collision: Meitou bodies are solid
  only to `BodyShare` × footprint (2.4 for a human), and the separation push (within the two radii, footprint × size, 8 for two humans) spreads crowded allies until they have room. Engine
  readings: an enemy is one of a hostile faction, the target, or one fighting the asker; carried bodies do not count. Out of the list (`CombatSteering.OutOfFlock`): the down,
  caged, in a bed, carried, and those resting on a seat (Meitou's chair or throne sitting).

## Fight lifecycle and orders

**Observed** (decompile of kenshi_x64 1.0.68; class/method/field names KenshiLib 1ce4a16, **Observed**; literals **Verified** in the decompile).

- **Who has fight goals.** `Character::setupAI` gives every character goals 14 Idleness (priority 1) and 32 Self preservation (priority 3,
  urgent, target itself); player-faction characters also 243 Getting food (animals also their race's goals and 259), others their race's goals ([precedence](ai-tasks.md#precedence)). Attack on sight is goal 16 ([combat goals](ai-tasks.md#combat-goals)):
  NPCs get it from packages, a player character only while on Hold. Its desire (`AI::scoreAttackEnemies`) is 1, but 0 while sneaking outside a
  fight (`Character::isStealthMode`), Passive, or not standing (prone state ≠ 0); `scoreProtectAllies` (`FUN_140599b90`, **Verified**) is 0 when sneaking and not in combat mode, when Passive (in a fight
  too), and for a slave (state 1) whose AI holds a job of type 187 Obedient Slave (`FUN_140597380` scans the job list); otherwise the finder's score, x0.5 while carrying.
  Rows 15, 13 and the attack 4 are in the crippled repertoire (0x40) and nothing in that chain tests posture but row 4's desire (`FUN_1405a4260`, **Verified**): a crippled character gives 0.1 with a threat within 40 or when it is of the player's faction, an NPC without one 0; so a player-faction crawler joins through 15, and a turret gunner's 15 competes with its turret goal on score (`AiSystem.ProtectsCrawling`); a follow row's 13 takes the same test (`FollowDefence`).
  Meitou: `AiSystem.FightDesire` for every character; job 187 is a player character's list entry, an NPC's `SlaveMaster` with `ObedienceLost` clear (`HoldsJob187`).
- **Joining a fight** (**Observed**: fights are plan rows of priority-3 goals, `chooseGoal` `FUN_140510ef0`). No rule outside the goals adds an NPC to a fight: it joins only by a combat
  goal of its lists in their hours, each with its own finder ([combat goals](ai-tasks.md#combat-goals)): 16 / 21 / 144 attack on sight, 143 for a squad mate in a fight (while a sensed ally is under threat: its desire is 15's, AI slot 14 `FUN_140599b90`, so
  143 never covers its holder alone, **Verified**), 15 / 288 for a
  sensed ally in one (valued by its fight threat, through row 13 on an attacker within 150 of the one protected, a shooter within its gun's range), 34 against an aggressive enemy, or a neutral attacking an ally, in the looker's town. A squad
  shares sightings ([perception](perception.md), `FUN_140857b10`), not attacks. So a vanilla shopkeeper (143 only) follows its guards (143 and 34) into a fight only once one of them is in it,
  against that guard's foe within 150 of it. **Verified** with the harness on the original 1.0.65 (5 runs): a Sho-Battai Samurai Gate Guard on Static guard that a player crossbowman shot at from 300 to 340 took 34 Attacking trouble makers within 1 s of the shooter's aim, before a bolt landed (the shooter on its threats list), and came for it; 144 and 32 followed at close range. **Observed** (1 run): an Empire Peasant shot at from 400 kept Relaxing with the shooter on its threats list and took 32 only at about 135, in Self preservation's 0.7 band.
- **Being targeted.** Choosing a fight target (`CombatClass::setAttackTarget`, `setAttackTargetHandle`) calls `AI::underMeleeAttack` on the
  target at once (through `Character::attackingYou`), before any blow; dropping it sends "stop", which only removes the attacker from the
  target's engaged list. A landed blow (not blocked or dodged) on a defender whose fight is off sends it too (`FUN_1404394f0`). The call ends the
  target's sneaking (`Character::setStealthMode(false)` `FUN_1405ca9a0`, which leaves posture 1 staying low alone, **Verified**), adds the attacker to its engaged list, to its senses (seen, alert timer 5) and to its squad memory as TEMP ENEMY (kind 4,
  not for allies; the whole squad then takes it for an enemy, [squad memory](dialogue.md#squad-memory)), and when the target's fight is off: unless it is getting up, or is player-side and moving (CharMovement
  +0x24, `Character::isWithThePlayer`), its current goal is cleared and it replans (`AITaskSytem` vfunc 3), and either way its conversation
  breaks off ([attacked while talking](dialogue.md#firing-an-event)) and a campaign it marches in may start ([attacked on the march](factions-squads-towns.md#campaigns)); a target getting up instead has a 10% chance of its knockout timer (+0x4f8 = MedicalSystem +0xa0) being set to 10.0: knocked down again for 10 s (**Verified**). The roll is one per attacker per target taken, with no limit on the attackers: the setters call only when the target changes (`FUN_140665580` compares the held pointer, `FUN_140665650` returns for the same hand) and the roll has no other test than fight off and getting up (`FUN_140999f00`). One getting up can be taken from the get-up's start: `Task_GetUp`'s start queues the whole-body ragdoll off (`FUN_1405c69f0` calls `FUN_1405cbd60` with off and WHOLE) and the request setter `FUN_1405d0db0` holds only an "on" request while the get-up blend runs, so `isRagdoll` (`FUN_1407d1440`, which the chooser skips) is false through the blend and the clip; the chooser's best starts at -9999 and the goal finders `FUN_14059ee50`, `FUN_14059f3a0`, `FUN_14059f720`, `FUN_14059fa70`, `FUN_14059fd70`, `FUN_140794160` take any candidate it returns, so the x0.1 leaves a lone candidate in (**Verified**, decompile). So one getting up stays up with 0.9^n for the n attackers that take it: a player character ordered up from playing dead in a crowd is all but surely down again for 10 s, without a blow. **Observed** in Meitou (#1024's save, 77 hostile thralls in one room; headless `probe`, whose get-up lasts 25 ticks: 5 of 6 ordered get-ups ended by a roll within 2 ticks; the report's action log shows the same 10 s cycle). The targeting path sets the call's last flag (r9b = 1 in the disassembly), the hit path
  clears it. With the flag, when the target is the player's, or the attacker is the player's and the target is not yet aware of it, the call
  is ignored unless both are in the same building and on the same floor and the target has a clear line to the attacker. So targeting a
  player's character through a wall, or an unaware NPC from another floor, alerts nobody until a blow lands. The line test (`FUN_1408533a0`) is a ray between
  the eyes with no length limit, so distance never matters. The melee callers are the CombatClass target setters (`FUN_140665580`, `FUN_140665650`,
  `FUN_1406681e0`; the deciding state `FUN_14060c8b0` sets the target at the pick, before any chase), the swing start (`FUN_1402b4570`, flag clear)
  and the stealth knock-out (`FUN_14034cd80`). A shooter never comes here: the ranged controller's target setter (`FUN_1404371f0`) only sends "stop"
  to the old target (the shot handler with its flag clear, `FUN_1406657d0` only; its one other call, `FUN_1405c68a0`, drives the shooter's own movement object), so the
  new target learns nothing at the pick. Each shot fired (`FUN_14043a730`) and each bolt that strikes the one it was shot at (`FUN_140439c90`) calls the shot handler `FUN_140999d50` on the target with
  the flag set: the forced sense of the shooter with the alarm flag (`FUN_140858f40`, 1), sneaking off (`FUN_1405ca9a0`, 0), the squad's TEMP_ENEMY tag
  (`FUN_1406744a0`, 4), the shooter on the target's engaged list (`FUN_140666e20`), and with its fight off (+0x130) and not getting up (+0x278) a replan, the speech interrupt (`FUN_1406855c0`) and the campaign start (`FUN_140999c30`); no knock-down roll and no stand from staying low (**Verified**, decompile; the only writer of 10.0 to +0x4f8 is
  `FUN_140999f00`). The setter's clear branch and the turret task's end (`FUN_140437470`) take the shooter off again. A turret's harpoon is the same shot (a `GunClassTurret`), so a gunner is on its target's list from its first harpoon until it aims elsewhere or leaves. So crossbowmen picking or shooting a character that gets up never knock it down, and a target learns of a shooter at its first shot. A stray bolt gives its victim
  no attacker: the flight (`FUN_1404380e0`) notes at `Harpoon +0x80` whether the body struck is the target, and without it the hit makes no tag, sense or replan, only the minor knock-out event when the victim is down (**Verified**, decompile). Meitou:
  `CombatSystem.Alerts` for a melee attacker (tested once per target change, matching `setAttackTarget`: a failed place/floor/line test does not retry on later ticks), the first shot since the pick for a shooter (`RetaliationSystem.AlertsNow`; the bowman's alert adds `AggroSystem.Alarm`; its fight target stands for the list entry), every harpoon for a turret's gunner (`RetaliationSystem.TurretShot`; the entry `CombatSystem.TurretShotAlert`, kept on `TurretState.PushedOn` and taken off by `TurretAimMoved`), taken by
  `RetaliationSystem` the same tick (it ends sneaking, makes the attacker a threat of the target at once, `AggroSystem.Force`, and asks an NPC's AI to think at the next tick; `CombatSystem.FightOff` tests `MeleeCombatMode` alone for ranged alerts and bolt hits so a crossbowman under fire replans and breaks off speech, and `IsInCombatMode(1, 1)` for melee alerts and blows so a shooter with a live target counts as in combat); same place by `SightMap.PlaceOf`, same floor as within 20 units of height inside, a terrain and
  building line between the eyes; aware = fighting the attacker or hit by it (engine readings). The 10% knock-down: `CombatSystem.UnderAttackGettingUp`, from the alert of
  an attacker not in ranged mode (`CombatSlot.Ranged`) and from a landed melee blow outside a fight; a bolt's stagger skips it. A landed blow on an NPC outside combat, or a bolt on an NPC outside melee combat, not getting up, asks its AI to think again (`CombatSystem.HitReplan`); one on its fight's way through a door or wall chooses its target again (`CombatSystem.BasherReplans`).
- **Threats.** The perception pass (`SensoryData::addToThreatsAndFlockingList`) looks at each sensed live character of another faction: its
  state broadcast's intended aggression adds to +0x90; when its intended target (+0x68) passes `AITaskSytem::intendsToAttackTarget` (prone
  state < 3 and its fight on; on Hold with the fight off, only within 40), a target that is the looker puts it on the threats list
  (SensoryData +0x50) and adds its aggression towards the target to +0x88; another target of the looker's faction adds that to +0x8c.
  `iAmBeingMeleeAttacked general` (state 159) is "threats list not empty"; `immediate` (158) is Character +0x2b0, set in the periodic update
  (`FUN_1404378f0`, **Verified**) while a threat within 40 (Ogre `squaredDistance`, full 3D, strictly under 1600, `DAT_1416d4a28`) stands (prone state < 3: staying low and crawling count),
  is not in a bed or cage, not getting up (+0x278), not carried and fails `AI::isTargetOutsideTheGates` (`FUN_140598450`: both places' gate codes
  known and different and the route between them not open). Meitou: `CombatSystem.ImmediateThreat` over the senses' threats list (`SenseBlock.Threats`, as of the last look;
  the gate test is `LockSystem.NotBlocked`; getting up not modelled).
- **Self-defence.** Self preservation's desire (AI slot 17): 1 with a threat within 40, 0.7 with a threat of positive aggression within 181.7
  (squared 33000), else 0. It wants `!isAggressionTowardsMe`, given by 13 "Attacking attackers of" (desire 1; finder `AI::findAttackerOf`:
  the subject's attackers and threats that are enemies or target it, never allies, within 150 of a subject other than the chooser (a shooter: the subject within its gun's range); best by the
  target score) or 35 Running away (slot 55 `FUN_1405a34e0`, **Verified** by decompile: for a character whose faction object is set at `+0x250` (a player
  faction, `FUN_1407916d0`) 0 when it has an arm to fight with (either arm usable, medical `+0x165` / `+0x166`, `FUN_140644150`), when `FUN_1404366b0` holds
  (the character's `+0x2f0` object, read as ranged mode, has its flag `+0x36` set and the hand it names resolves to something not down), or when an
  item of its `hip` section (`FUN_140747ff0` with the section name "hip") is a weapon whose `skill category` (Weapon `+0x234`, which the weapon
  constructor `FUN_140898830` reads from "skill category"; Weapon vfunc `0x2e8` returns the weapon itself) is not 3 Heavy, 6 crossbow or 8 polearm
  (Meitou: `AiSystem.PlayerSideRunDesire`, a player-faction slave's goal 35, [ai-tasks](ai-tasks.md#slave-work-shout-and-capture)); then, for every character, 1.0 when Character vslot `0x360` (byte `+0x5b8`, `FUN_1405e1ef0`) is set; else
  0.001 when it can get out (`AI::isLocationAccessible` `FUN_1405a2710`: a null location hand, i.e. outdoors, or a building with no doors, a door open or
  one opening, `Building::hasAnOpenDoor` `FUN_1405499a0`) unless it stands inside town walls (its [gate code](pathfinding.md#gate-codes) above 0) whose gate state to code 0 (`FUN_1402eb070`; the states 1 a gate open or broken, 2 closed, 3 locked, a route as bad as its worst gate and the best route kept, **Observed**) is 3, i.e. every way out passes a locked gate; else 0).
  <a id="crippled-flag"></a>Byte `+0x5b8` is the **crippled flag** (**Verified**): `Character` embeds its `MedicalSystem` at `+0x458` (KenshiLib 1ce4a16 layout), so `+0x5b8` is medical `+0x160`, which the medical
  tick `FUN_140649320` clears at its start and sets when a part whose `collapse part` has bit 0x10 or 0x20 tests down (the forced crawl, [ragdolls](ragdolls.md#forced-crawl)); vslot `0x360` is
  `Character::isCrippled` (KenshiLib). Its neighbours are the same medical bytes: `+0x5b9` (`+0x161`) knocked out, `+0x5bc` (`+0x164`) dead, `+0x5bd` / `+0x5be` (`+0x165` / `+0x166`) the arms. The character tick
  `FUN_1405d00b0` sets posture 2 exactly while it is set. Readers: the leg-technique penalty ([above](#attack-technique-choice)), the idle stance, state 26 (false for a crippled character, `FUN_140599e90`)
  and the down finder of `FUN_1408cd2d0`. Meitou: `MedicalState.Crawling`.
  Rows 13 and 35 both carry the crippled-repertoire bit (flags `0x61`). The planner takes 35 when 13's chain is worth less: 35 is worth 1 to a crippled character and 4 only 0.1 under a threat within 40, so a
  crippled NPC runs; with no working arm 4 is 0 and 35 (0.001) is all that is left; anyone else fights back, 35 being worth 0.001 (details: [Self preservation](ai-tasks.md#combat-goals)).
  An attacker beyond 181.7 (a shooter) leaves the desire at 0: only another goal answers it ([shot from afar](ai-tasks.md#combat-goals)).
  Meitou: `SelfPreservation`, goal 32 in the AI's chooser (both plans; `FleeSystem` runs); a follower's or bodyguard's fight for its charge is its follow row's plan ([precedence](ai-tasks.md#precedence)); Passive does not touch this path (exe tooltip: "Passive
  focuses on non-combat unless attacked first"). Meitou: [order toggles](../simulation.md#order-toggles).
- **Melee or shooting.** Row 4 Attacking (`AI::scoreMeleeAttack`, slot 53): 1, ×0.1 with Ranged on, ×0.5 when its squad is not intact (`Platoon::isIntact`);
  0 against a caged target; a crippled fighter 0.1 (0.0001 in Block or Hold with no threat within 40; 0 for a non-player non-unique); on Hold
  only for a target its range tests accept. Shooting 262/263/266 (slot 54): only with Ranged on, a crossbow at back or hip and its bolts carried:
  1 (0.5), 0.1 with a threat within 40, which their list B forbids anyway. So Ranged on shoots until dry or rushed, Ranged off never shoots.
- **Fight task.** Rows 4 and 227 build `Task_MeleeAttack`; orders 5 Attack Target and 61 Attack Unprovoked build `Task_FocusedMeleeAttack`.
  The planner first needs 37 `isReadyForAction`, given by 59 Get ready after 6 Equipping weapon draws (at once: its task swaps the
  weapon in one call, **Observed**; Meitou draws when the fight starts). Task start → `initCombatMode` (mode 0):
  CombatClass +0x130 on, state 4, attack start position, the technique cleared; the focused task also stores the target as CombatClassAI
  +0x2c8 and (with its +0x98 flag) marks the broadcast as aggressor (+0x114). **Verified** (`FUN_14032ebd0` builds the task through `FUN_14033c160` with flag 0 for row 5 and 1 for row 61; `FUN_14033c250` start runs the Assault booking `FUN_140334070` only with the flag; rows 4, 13, 16 and 227 build `Task_MeleeAttack`, whose flag is 0): only Attack Unprovoked (61) books an Assault and sets +0x114; Attack Target (5) and every AI fight do not. Row 61's intended aggression is 1, row 5's 0. The booking runs again on every update of the task (`FUN_14033c250` calls `FUN_140334070` each time; the victim's byte +0x114, the bounty, class 8, +0xdc and combat-mode gates apply each time), so the pending crime's timer is refreshed while the victim stays passive. Meitou: `AttackOrder.Unprovoked`, `CombatSystem.Assaulted` at the start and `CombatSystem.RepeatAssaults` each tick. Task end → `Character::endCombatMode` → mode 2: +0x130 off,
  the target released, state 4, `+0x144 = 1`, dead timer `+0x148` kept when > 0 else `calculateDeadTime(2)` = 0.2 s, Manager 1's active combat clip moved to the fading list (`endCombatAnimation` `FUN_1405b3c60`, both attacks and dodges), the animation combat flag off, movement mode MOVE_NORMAL (`CharMovement::setMovementMode`), root-motion lock cleared, engaged and
  threat counts zeroed, focus cleared (`FUN_1406659b0`, **Verified**). Mode 0 (`initCombatMode`) sets `+0x144 = 1` and keeps `+0x148 > 0` (zeroing negatives; the rest of a wait to ask again is the same timer, so it carries over as a pause), and `CombatClass::go` does not tick while out of combat, so cancelling a swing or dodge with Move, Stop (`R`) or a target switch skips the clip's tail and root-motion lock while still waiting out `+0x148` (0.6 s hit, 0.5 s unlanded/missed, 0.3 s blocked, 0.2 s dodged or defence) in state 6 upon re-engaging; `CharBody::setCurrentAction` (`FUN_1405c6ec0` -> `FUN_140506b10`, **Verified**) leaves an identical running task and target untouched (`CombatSlot.DeadTicks`, `CombatSystem.Disengage`, `StartSlot`). `getTimeSinceLastCombatModeInHours` reads +0x138, stamped at start.
- **Weapon away.** The fight's end sheathes nothing. Idleness (14), first aid, splinting, repair, lockpicking and patrols need
  `!hasWeaponEquipped`, so the planner puts 7 Sheathing weapon before them: a character stays armed while urgent goals run and sheathes when it
  drops to Idleness or is ordered to such a job. `Task_OperateMachine`'s start puts it away (vfunc 0x2d0, `FUN_14035b430`); a training dummy's start draws or sheathes
  by the dummy's stat ([97](ai-tasks.md#perma-jobs)).
- **Orders beat goals.** `AITaskSytem::chooseGoal` tries, in order: the player's order queue (`checkOrders`, OrdersReceiver +0x38), jobs, urgent
  perma-jobs, priority-3 goals (Self preservation, Hold's goal 16, package goals), the other perma-jobs, priority 2 then 1 goals, the hold-position
  task. So a character with an order does not defend itself: a hit staggers it (below) and the queue's first order then runs again, unless its row needs no melee threat
  (146 Turret gunner's `!158`: that plan fails, the order stays queued and Self preservation runs; [precedence](ai-tasks.md#precedence)); one on a job
  (not urgent) does ([precedence](ai-tasks.md#precedence)).
  `Character::addOrder` without Shift clears the order queue and the second list (the job list stays, [order givers](ai-tasks.md#order-givers)), sets the AI's centre of movement to the order
  point ([area](perception.md#the-attack-on-sight-tests)), queues the order at priority 3 and replans at once.
- **Right click elsewhere mid-fight.** Ground: `PlayerInterface::playerMove` gives each selected character order 29 Move order. At the replan
  its fight task ends (above): it no longer blocks or dodges, since a target whose fight is off always answers an ask with "attack"
  ([ask](#attack-slots-and-circling)). It also stops being its attackers' threat and leaves their engaged lists, so once their 1 s pick timer
  runs out they keep it only through the sensed-enemy fallback or a focused order, then chase it ([leaving](#leaving-a-fight)). Each blow
  that lands on it on the way staggers it (below). `Task_Move` start resets the clip and turns off root-motion tracking
  (`CharMovement::trackAnimationMovement`); it zeroes the Hold point (CharStats +0x130), which its update (`FUN_140354600`, **Verified**) sets to the
  move's destination on every step while the move runs, for tasks 29 and 40 only (flag `+0x95`), Hold on and not sneaking (`FUN_1402b2b90`) and a ground-point target,
  so Hold follows the last ground move, a queued one from its start (Meitou `CharacterCold.OrderMove`). Once the order is done the goals run again: with a
  threat left, Self preservation restarts a fight on `findAttackerOf`'s pick; without one, Idleness sheathes. A right click on an enemy is
  order 5 (focused); on anything else, that target's quick verb.
- **Stagger outside a fight** (`Character::_startStumble` `FUN_1404391f0`, from every landed blow). A shackled defender is knocked out
  instead 25% of the time (`FUN_140644980` with factor 0.002, the leg-loss KO shape, so its 3 s floor). Otherwise the movement stops, and when the defender's fight is off: one
  getting up is left alone; else, unless it is shooting at a live target, its current task ends (`FUN_1400522c0`), and task 147
  `STUMBLE_TASK_FORCED` ("Stumbling") is pushed to the front of its order queue (`AI::forceOrderInsert`, which also replans), after an [immediate update](ai-tasks.md#immediate-update)
  request, queued at the back of the immediate-update queue whatever the faction (**Verified**, `FUN_1404391f0`, `FUN_140507cd0`): a second 147 becomes the current goal at priority 3 and the body task
  (CharBody slot 3 `FUN_1405c6ec0`), which ends the running one. There is no "already queued" test: a hit during a stumble pushes another 147, while the body task keeps the
  running stumble (same type and hand) and deletes the new one. `Task_Stumble` locks the mover at its start (`FUN_14065e240`); its end, however it comes (the clip done, a clearing order, a task replacing it), unlocks it and clears the stumble clip (`FUN_140335040`, **Verified**); the per-frame character update re-locks the mover only while that clip plays (`FUN_1405cfd90` → `FUN_140435570`), so the hold is the task's.
  `Task_Stumble` tracks the clip's root motion until `Character::stumbleState` reports the clip done (`AnimationClass::isLinearAnimationDone`),
  then ends and is popped (`AITaskSytem::bodyTaskComplete` pops the front order when it is the finished task). But the front insert asked a replan,
  and an AI update with one pending stops the running task before its chooser (`FUN_140511130` → CharBody slot 12 `FUN_1405c6770`, which ends and
  deletes the current action whatever it is, **Verified**): so the stumble lasts only until the character's next AI update, however long the clip,
  and the order step then starts the interrupted order, which stays queued behind it and is planned again from its start. Only a character no AI
  update runs for (no platoon, `FUN_1405112b0`) keeps the stumble for the clip (**Verified**, decompile). The clip itself is picked only for a
  humanoid that is not a ragdoll, not KO'd or dead and standing (prone state 0), and only when none is playing or the blow is heavy ([hit
  reactions](#hit-reactions)); without one the Stumbling task ends on its first update. A fighting defender stays in its fight's stumble state
  instead. **Observed** (harness, the original 1.0.65, a player character on a walk order through a mob of starving bandits, every
  frame of the order queue, task, stumble clip pointer (AnimationClass `+0x228`) and speed against the game clock; 19 blows): 147 was at the
  front for 1 frame (once 2, ~10 ms of game time at ~100 fps, 1x), with a clip picked in 18 of them (`mid blow`, `mid blow drop`, `mid blow
  light`, `back blow low`, `back blow light`) and gone from `+0x228` the next frame; the move order was its task again 2 frames after the blow,
  the character moving again within 1 to 7 frames, walking on to its point without fighting back. The same with every clip, the big ones
  included, and every blow (23 to 59 damage): the time is the next update's, not the clip's or the blow's. An idle player character attacked by
  the same mob (28 blows) was in its fight (32) before the first blow landed and never got 147. Meitou: the stagger gives order 147 at the front of the queue (`BodyOrders.Stumble`, `PlayerOrders.GiveFront`, [simulation](../simulation.md#order-queue)); its act-out stands in place while the combat timers hold the character (`StunUntil`, `StaggeredUntil`, the clip, honoured by the movement system); the character's next look ends the running stumble before the order step (`BodyOrders.UpdateEnds`, the tick after the blow for a character whose chooser runs), which cuts the hold and drops the clip (`BodyOrders`, `CombatSystem.EndStumble`) as any earlier end of its task does, and the interrupted order starts again; only a character whose chooser does not run is held for the clip's length; the HUD's goal text is Stumbling meanwhile (`AiSystem.ActivityText`).
- **Actions mid-fight.** Any order runs during a fight. First aid 25, splint 249, repair 60 and pick lock 76/201 test no threat in their rows
  or task updates, so they run while their character is attacked (after sheathing), but every landed blow cuts them off with a stagger and
  the order is planned again afterwards (walk, sheathe, act; what the action keeps of its progress is per task, not traced). A new order stops
  the fight task before the order step weighs it, which clears the fight flag (CombatClass `+0x130`, `FUN_1406659b0` mode 2), so a fighter told
  to treat himself has a need; another patient who is still fighting has none (`FUN_140998200`) and the order leaves (**Verified**, decompile;
  Meitou: `FirstAidSystem.FightsOn`, #4941). Meitou: move, follow, First Aid, Splint, Rest, the Medic and
  Rescue buttons, Pick up, Kidnap, Loot, Stealth KO, Put down, Operate, Prospect, Build, Repair, Dismantle, the bed, lock, shackle, cage, door and force orders, item pick-up,
  containers and Put in cage end the fight (`TaskStart.Start`,
  [simulation](../simulation.md#task-starts)) and act. The Loot order (26, `Task_Loot_Order` update) ends when a
  threat is within 40 (+0x2b0), once at the body; the walk to it does not ([carry-loot](carry-loot.md)). Rows refused while a threat is within 40: Shooting, 146 Turret gunner,
  123/290 Bashing gate, 272 Smashing, 164 Following and talking; 248 Attacking Squad needs no threat at all. There is no pickpocket verb on a
  standing character: stealing from a person is Loot on one that is down or asleep ([verbs](ui-input.md#context-menu-verbs)), after a Stealth KO
  ([below](#stealth-knock-out)) or a knockout.

**Standing orders** (`Character::setStandingOrder`, player faction only; ids are KenshiLib's `StandingOrder`, `M_SET_ORDER_*`):

| Id | Order | Effect |
|---|---|---|
| 0, 1, 2, 16 | run, jog, walk, group speed | movement speed mode; a crouching (prone state 1), uncrippled character stands up instead |
| 3, 4 | stealth on / off | Character +0xd4; Task_Follow rewrites a follower's every update (`FUN_14033b350`, **Verified**): on while its leader sneaks out of a fight and is its ally, else off; its setter `FUN_1405ca9a0` writes no posture (off resets the mover), so a follower staying low stays low (Meitou: `MovementSystem` follow step, ally = same faction) |
| 5, 6, 7 | aggressive / defensive / evasive | AI +0x2b8 (no reader found) |
| 8, 9 | far / near | manoeuvre mode: 8 ROAM_FAR (centre target cleared), 9 STAY_CLOSE (centre at its position). **Verified** (decompile sweep of every call of the Character slot 0x308 and of `FUN_1407f3880`, the HUD's sender): no HUD button, hotkey, saved-state replay (`FUN_140626f50`) or AI package sends 9; 8 is sent once, to a spawned character (`FUN_1405836e0`, a no-op: ROAM_FAR is the default); Hold (12) leaves the mode alone, and HOLD_GROUND (0) is never set. The orders panel's buttons send only 3/4, 11, 12, 13, 14, 15, 17 and the speed ids 0-2, 16. Meitou has the commands and no UI for them, as the original |
| 11 | Block (`DEFENSIVE_COMBAT`) | CharStats +0x128 (set only with vfunc 0x250, KenshiLib `isHuman`) |
| 12 | Hold | +0x12b; on: hold point +0x130 = position (a running order move's update overwrites it with its destination, `Task_Follow`'s update `FUN_14033b350` with its follow aim whether holding or not, at the followed character's height for a person (its position plus a flat formation offset, `FUN_1403335c0`, or a flat drawn distance, `FUN_140333500`; the formation branch's door aim is an animal's, [following](pathfinding.md#squads-travelling-together)), except on its early returns: no target (a dead one still resolves, `FUN_14034b9a0`), a target that is not a character (type 0x22 is walked to directly), and the lost-target end `FUN_14033a800` (only for a follower outside the player's faction, faction `+0x250` null, `FUN_14033a700`, of a non-ally: once a timer has run, it ends when the follower's sense entry of the target is gone, or neither seen nor heard and either stale or its last known point within 60 of the follower); a get-up's start sets it to where it wakes) and goal 16 added (priority 3); off: goal 16 removed. It gates no job: the job pass `FUN_14050e5b0` reads it only for the implicit jobs; the desires of 45 Bodyguard (AI slot 44 `FUN_1405991c0`) and 31 Staying close (slot 15 `FUN_1405a33f0`), the evaluators of 31's list B (59 `FUN_140597030`, 60 `FUN_1405a2710`, 90 `FUN_140597160`), `isMovementAllowed` and `Task_Follow` read no +0x12b, so a bodyguard on Hold follows (**Verified**, decompile). Meitou: the goal is derived from the toggle, last in the own list (`AiSystem.HoldGoalOf`) |
| 13 | Passive | +0x12c |
| 14 | Taunt | +0x12a |
| 15 | Jobs (`CHASE`) | `OrdersReceiver::setJobsEnabled` |
| 17 | Ranged | +0x129 |

Readers: Block (`isDefensiveMode`: +0x128 and prone state 0) feeds the block chance, melee defence and dodge (exe tooltip: never attacks,
+20 defence), makes the ask answer 0, runs the state-5 timer and takes the seek from the [fight steering](#fight-steering), so with a clear line it never walks to its target. Hold (`holdPositionMode`: +0x12b, not sneaking) feeds the post test
`AI::isTargetInRangeForHOLDMode_hostiles` ([perception](perception.md#the-attack-on-sight-tests)), the score's ×0.01, the 0.3 s re-pick and
the melee desire; the toggle itself (sneaking or not) keeps a fighter from walking to a target over 40 away ([fight steering](#fight-steering)). Passive and Taunt act through the desires and the target score above; Ranged through the shooting desire and the shooting
gate ([ranged](#unknowns-of-the-ranged-path)). Neither reads Block, so a Block character with Ranged on still shoots (**Verified**: no +0x128 read in the
shooting desire `FUN_140598260` or the gate `FUN_1407f2840`; no ranged routine found among the other readers, **Observed**).

## Combat stance

**Observed** (static reading; the animation's combat flag is `AnimationClass +0x244`, the value a clip's `is combat mode` is compared with, [animation](../animation.md#choosing-candidates--14051d660)). One setter, `FUN_14051cc30`, writes it. Set on: every tick of the fight's attack update (`CombatClass::vfunc_11`), and by the combat footwork (`FUN_1402ae1b0`, from a movement flag, not from the target). Cleared by: any new movement goal (`CharMovement::vfunc_18`), the end of the fight task (`CombatClass::vfunc_2`, mode 2), and the chase branch of `CombatClassAI::vfunc_9` (fight states 10 and 11, which also put the movement back to its plain mode 0; every other state sets movement mode 1). When a movement stops (`CharMovement::vfunc_19`) the flag is set to whether the fight task is active (`FUN_140436610`, `CombatClass +0x130`, set at task start). So the stance follows the fight's own steering and is off while the character walks a path to a goal, including a chase of its target along a path (states 10/11). `CombatClassAI::vfunc_9` sets `+0x58` each tick when the navmesh line query between the two (`FUN_1403a56e0`, 1 clear, 0 blocked, −1 failed) returns 0; that, or the two being in different places (a vtable `0x60` id of each differs), or the 2 s chase timer `+0x14c` still running, keeps a fighter already in the chase states 10/11 on the chase (**Verified**: the update skips this test in every other state, so a fighter in its footwork meets a blocked line only when it decides again, `FUN_14060c8b0` in state 4, about every 0.5 s; that step, after the target choice, arms the timer to 2.0 and enters the chase (state 10) when the line is blocked, unless the hold test `FUN_1402b2b90` (CharStats `+0x12b` on and not sneaking) holds and the int at `+0x2d0` is 11, in which case it goes on to the approach as for a clear line (**Verified**, decompile); so Hold only gates the path chase there, it never stands the fighter still); otherwise the AI picks its target and approach (`FUN_14060c8b0`, state 3) and steers with mode 1. The chase gives the movement a goal at the target's own position (CharMovement vfunc 0x80 `FUN_14065e480`, **Verified** decompile; moved back along the line when either side is the player's faction, by an amount not decoded), whatever the fight state: a waiting fighter on a chase walks into the crowd at the target too. The line query is Havok AI's navmesh line of sight between the two agents' positions and faces (**Verified** decompile: `FUN_1403a56e0` fills the input, constructor `FUN_140d045f0`, agent diameter 0, no search radius, 100000 iterations, the world's edge filter at nav world +0x288; `FUN_140d08210` is clear only when its walk `FUN_140d065c0` returns 9, reached goal, and not reached for an invalid start or goal face key; the caller counts only 0 as blocked, so a query that cannot run, −1, is clear, as is one with a character on no face: `FUN_1403a56e0` tests both face keys first, `FUN_1403a2050`, and answers −1 for an invalid one, and a moving agent's key is the face in its own column within 4 Havok units, 40, of height, else invalid, `FUN_140147fd0`; a sleeper's key was not read in a running game): it follows the surface, with no height test of its own.
A fighter on that chase starts no attack: the attack decision `FUN_14060c8b0` runs only in state 4, which the chase states leave only through the clear-line branch (**Verified**, `FUN_14060d6a0`), so it walks round bars or a wall to its target, or drops it when the path fails. Meitou: `CombatSystem.PathChasing` (the fighter's `SteerState.ChaseTarget` is its target) and `CombatSystem.BlockedMelee` (covering `PathChasing`, `PursuitSystem.BashesFirst`, active gate bashing `CharacterCold.Bashing`, and a per-target `SteerState.LineClear` / `SteersAt` check on target switches and swing starts, with `SteersAt` also treating `OtherFloor` as blocked) keep `PursuitSystem` from standing in reach and `CombatSystem` from joining or swinging, while `MovementSystem` and `AnimationSystem.Approaching` clear the combat stance, target facing and 18 u/s footwork cap during a path chase (`ChaseTarget >= 0`, matching states 10/11); before, a fighter in reach across a cell's bars swung at its target through them (**Observed**, report #439, United Cities), and a fighter switching targets onto an enemy across a closed gate swung before `PursuitSystem` set `ChaseTarget`. The exit when a pause after a swing (`+0x144`) runs out during the chase also reaches state 4 (**Observed**; Meitou: not modelled).

**Observed** (static reading, the fight steering `FUN_1402af1e0`; gap thresholds and 3D distance `Ogre::Vector3::length()` at `0x1402af51b` **Verified** by disassembly `0x1402af512..0x1402af7db`): the footwork flag `FUN_1402ae1b0` reads is a "running" flag. With gap = 3D distance − (own radius + target's radius), it is set when gap > 90 (> 160 in fight state 6, waiting; Meitou: `CombatTuning.RunGap` / `WaitRunGap`) and cleared when gap < 70; then forced on while the target is fleeing (`FUN_1402ae0e0`: target's movement in plain mode 0 (+0x378), speed > 9, for 1.5 s on end; the chaser then aims at a lead point, below). A target in a melee fight of its own is never fleeing, however fast it runs at its enemy: the fight's update `FUN_14060d6a0` sets movement mode 1 every tick (`0x14060d981`) in every state but the path chase (10/11, mode 0 at `0x14060dacd`), the running flag being a separate byte (+0xe4) (**Verified**, disassembly; Meitou: `CombatSystem.InFightMode`, also what the swing's aim point asks). The anim combat flag is `!running`. Speed: up to `min(cap, own max speed)` (the AI's cap is 200, so the max speed), ramping 15 units/s per second; not running it is capped at 18 (16 backing off). So a fighter runs normally from afar and drops into the shuffle within 70 units of its target, distance-driven, unless it is on a path chase (states 10/11).

**Observed** (static reading, `FUN_1402af1e0` → `FUN_1404354d0`; the stat from `FUN_1408866b0` → `FUN_140883a80`): the lead point is the target's position + its velocity (Character vfuncs 9 speed × 10 heading, movement +0xb8 and +0xd0) × `(1 − r) × 2 + 1.2` seconds, recomputed every tick, with r the chaser's CharStats +0x188: its attack play rate (lerp(0.01 (0.6 dex + 0.4 attack), 0.8, 1.2) × G, capped at 1.2, the rate attack clips play at; × 0.8 when `FUN_1405c7fd0(character) == 3`, swimming). So 0.8 s ahead at r = 1.2, 1.6 s at 0.8, more for a slowed attacker; a faster chaser aims past the runner, and since the lead follows the velocity it swings to the new side when the runner turns, and drops as soon as the runner slows under 9 or leaves plain movement (the 1.5 s timer restarts). The steering faces its movement while leading. A second override (`CharMovement::vfunc_28` sets movement +0x168 and a point at +0x16c, the steering's +0x50/+0x54): the chaser heads for that point instead at most 55 u/s, the lead is off, and it clears within 10 units; `CombatClassAI::vfunc_9` skips its chase while it is set.

**Verified** (disassembly of `FUN_1402af1e0`, constants read from the binary): while it leads, the seek is m(max) × 2 × speed mult, signed (inside max it backs off from the lead point; the min end is not used), with d the distance to the lead point, and the fleeing target adds a push of its own when the fight state is not 0: `getRepulsionVector` away from the target with radius R + 40 (`0x141685344`) and d, × speed mult × 3 (`0x14168a254`), its length at most 0.8 × the seek (double `0x141693ea8`), then turned by `FUN_1402e9530` against the target's heading (vfunc 0x50): one pointing behind it is turned to the side of the heading it is on, its length kept. It acts only within R + 40 of the lead point, where it holds the chaser off the runner: the chaser settles a little behind the lead point, ahead of the runner, where the aim point (1.2 s ahead) comes within reach.

Meitou (`PursuitSystem.Steer`, `CombatSteering`): a chaser leading a fleeing target on a clear line steers so (`SteerState.LeadSeconds`), running: the lead point from the target's last place and velocity, put `PassWidth` 1.25 × the two footprints beside the runner's track on the chaser's side (by slot when dead behind) while the chaser is behind the runner (`CombatSteering.LeadPoint`, engine rule: bodies are solid here, the original's chaser runs through its runner; without it a chaser dead behind pushed the runner along and never swung), the runner's push (`PassPush`), facing its velocity (no side-step snap), its speed capped by the ramp (`CharacterCold.SteerSpeed`, the path walk's too, +15/s up to min(limit, top speed)) instead of the footwork's 18; the swing is started from there as anywhere (`StartAttack`'s gap to the aim point). Before, it walked paths to a point past the runner; each path ends in a stop, so it braked from about 160 to 115 beside the runner, never got far enough ahead to reach the aim point and swung about once in 30 s (**Observed**, headless probe, #1419: a Beak Thing after a runner at 90 on flat ground, 1 bite in 30 s before, 15 after; three on the Hub's navmesh, 1 bite in 40 s before, 15 in 10 s after). Other runners (gap over 90, target not fleeing) and a path chase (blocked line) still walk paths: there the lead is a path goal, re-pathed when it moves over 12 units (at most every 0.5 s), put a further 0.5 s of the runner's way ahead and `PassWidth` 1.25 × the two footprints beside the runner's track on the chaser's side, used only while the chaser is behind the nearer of the lead point and the swing's aim point (target + velocity × `AimLeadSeconds` 1.2); level with it, it goes for the target and stands once the aim point is within reach (standing is measured to that aim point, as the swing is). A fighter at its path's end asks for the next one after `RepathSeconds` 0.5. The point past the runner is tested by walking the ground to it from the runner in 4-unit steps, each step's height carried on (`PursuitSystem.GroundAlong`), and the path is asked at the height found there; a lead whose ground breaks (a wall, a cliff, off the navmesh) falls back to the target (#1394: tested at the runner's own height, a point ahead up a slope was out of reach and the chaser trailed the runner). The +0x168 override is not modelled.

### Fight steering

**Observed** (`CombatMovementController::combatMovementUpdate` `FUN_1402af1e0`, disassembly read for the vector maths; constants read from the binary;
called from `CharMovement::vfunc_11` in movement mode 1 with the frame time, the fight state +0x1f0 and the race's `combat move speed mult`).
Each frame it builds a velocity from forces, not a path:

- **Band** (`combatMovementOffensive` `FUN_1402ae320`, via `CharMovement` `FUN_1402ae900`): each fight state gives a target, near n, far f, a
  "circling speed", `powerThrough` and a speed limit. min = clamp(n − m, 1, f′), max = max(f′, min + 5) with f′ = clamp(f − m, 0, 9999), m =
  +0x110, the mover's own copy of CombatClass +0x278, taken once as the fight starts (`FUN_1402ae6d0`, its only caller `initCombatMode` `FUN_1406659b0` mode 0, **Verified**). +0x278 is
  1.4 × the raw footprint from the constructor (`FUN_14060a9e0`, literal `0x14169bb48`, no size) and 1.5 × the raw footprint × the size k from the first fight tick on (`FUN_14060ce30`:
  `myRadiusX` × the double at `0x1416b3be0`, then × Character vfunc 0x390). So m is 1.4 r in a character's first fight and 1.5 r k in every later one, while the m that `FUN_14060cd20` and
  `FUN_1402b4af0` add to their ends is always the live 1.5 r k: a Skimmer (r 22) of size 0.66 keeps 9 units nearer to its target in its first fight. **Observed** (one fighter
  against five of them, read tick by tick, two fights): they stand 18 to 28 from it, centre to centre, so one sweeping blow often hits two or three. Meitou: `SteerState.Margin`, `SteerState.Begin`. Calls (**Verified** constants/decompile): attack start (`FUN_1402b4570`: n = m, f = `FUN_14060cd20` = `+0x150 + m − L/4`, `powerThrough` on);
  state 5 (`FUN_1402b3180`: n = m, f = `FUN_14060cd20` (+ 12 while running when unfocused), `powerThrough` off unless focused);
  state 5 escorting (+0x178 → +0x20 set: n = `FUN_14060cd20` (+ 12 while running), f = 50); state 6 (n = N/4 + 15, f = 3N + 25, the drawn side speed); the walk
  of `AttackState.Enter` when no technique is in reach (slot 1 `1402b4af0` → `FUN_1402b4570`: n = 0.5m, f = 0.5 × `FUN_14060cd20`, `powerThrough` on; **a swing itself has no band**, see
  [Facing and movement in a swing](#facing-and-movement-in-a-swing)); defending plain block (slot 12 `FUN_14060a190`, skipped when `is dodge` is set: n = r + 7.5, f = r + 19, kept to the followed attacker +0x1a8 with limit 16, or to a designated
  target +0x2c8 with `powerThrough` and limit 18); the defaults are 10, 20, limit 200. The **circling speed +0x114 is written but never read** (no read of +0x114 or
  CharMovement +0x22c anywhere): state 6 does not orbit. Note `FUN_14060cd20` adds `+m` so subtracting `m` in `FUN_1402ae320` yields (from the second fight on) `f′ = +0x150 − L/4` (`CombatTuning.StandGap`); passing `StandGap` directly to `Band` without `+m` subtracted `m` twice and collapsed large creatures' bands to `[1, 6]`.
- **Seek** along the facing (the unit vector to the target, or the lead point while chasing): with d = centre distance and R = own radius
  `+0xe0` + target radius (`getRadius`, footprint × size), m(X) = (d / (R + X) − 1) × 100; outside max the seek is m(max) × 2 × speed mult
  (walk in), inside it min(m(min), 0) (back off only inside min; not while chasing). A forced point (+0x50) adds 750 × the unit vector to it.
  Meitou engine rule (`CombatSteering.SeekPoint`, #2678): not leading, after a target out of a fight whose aim point (place + velocity ×
  `AimLeadSeconds`, where `StartAttack` measures the swing's gap) is farther than the target, it seeks that aim point and still faces the target;
  seeking the target itself, an unarmed fighter paced just outside its reach behind a crawling or limping enemy.
- **Repulsion** (`FlockingTools::calculateCurrentRepulsionVector` `FUN_1402e9740` over the [flocking list](#attack-slots-and-circling)): each
  other character c except the target, enemies (c's `isEnemy` of the mover) with radius R + ENEMY_DIST (+0xfc = 15 + 30u) and non-enemies with
  R + ALLY_DIST (+0x100 = m + 30u), pushes along the flat unit vector away from c by (1 − d / (r_c + radius)) × 100 when positive
  (`getRepulsionVector` `FUN_1402e9420`), at most 26 contributions; with `powerThrough` one pointing behind the facing is turned to the
  perpendicular of the facing on its own side, its length kept (`FUN_1402e9530`). Velocity = (enemies + 2 × allies) × 0.105 + seek.
- **No seek on Hold and Block** (**Verified**, decompile and disassembly of the caller `FUN_14065ffa0`, movement mode 1, and of `FUN_1402af1e0`): the caller passes a flag that is set on Block (`isDefensiveMode`
  `FUN_1402b2b50`) at any distance, and on Hold (CharStats `+0x12b` itself, sneaking or not) while the band target is over 40 away (`DAT_141685344`, 3D between the centres), unless that target is the fight's
  focused one (CombatClassAI `+0x2c8`, the player's pick). Both tests are of posture 0 (vfunc `0x368`): one that crawls or stays low is steered by `FUN_1402aefe0` with no flag, so on Hold it goes on to its target. With the flag the seek is 0, neither walking in nor backing off, and what is left, the repulsion, is halved. So a fighter on Hold
  stands until its target is within 40 and then walks in as any other; the 80 and 140 of the post test ([perception](perception.md#the-attack-on-sight-tests)) only choose whom it fights. A blocked line starts no path chase on Hold without a focused target
  (`FUN_14060c8b0` and `FUN_14060d0b0` by `FUN_1402b2b90`, Hold while not sneaking; state 5 `FUN_1402b3180` by the flag itself), on Block it does. Meitou: `PursuitSystem.Steer`, `CombatSteering.HoldWalkIn`, one test for all (the flag itself: a sneaking holder's path chase from those first two is **not modelled**, it stands); such a fighter stands, the halved repulsion left out (engine reading: the dead zone nearly always swallows it). On Block the steering stays on with no seek and half the repulsion (`SteerState.NoSeek`, `Orders.Defending`). **Verified** with the harness on the original 1.0.65 (3 runs each, open desert, a new character with Block on given order 5):
  on a wanderer about 295 away it entered the fight and never moved, Hold or not; on a Dust Bandit that came to it, it moved only under blows and body contact; with a locked Longhouse between them it walked round it until the line cleared and, with its target still far, stood there.
- **Dead zone** (unless `powerThrough`): under STOP (+0x104) while moving, or START (+0x108) while standing, the velocity is 0. STOP = 3 + 3u,
  START = 30 + 3 STOP + 12u; for a humanoid both × (1 − `encumbranceMult`) × 2 / × 3, + 1; STOP is kept in 0..20, START ≤ 90 and ≥ STOP + 10.
- **Facing** (**Verified**, disassembly of `FUN_1402af1e0`'s tail `1402afc..`): the heading it writes into the movement's +0xd0 starts as last tick's. Not running (+0xe4 clear) and the
  target not being led (not fleeing): the horizontal unit vector to the look-at character (+0x130, else the target) **at once, no turn rate**; target fleeing (lead point): the velocity's
  direction; running: unchanged. A final override to the velocity direction needs +0x126, which only `FUN_1406628e0` sets. The drawn node alone turns at a rate
  ([animation](../animation.md#speed-the-animations-see-and-the-drawn-facing)); the heading is what the attack zone reads. Path movement (mode 0) takes the nav agent's facing, also at once.
- **Side steps** ([animation](../animation.md#side-steps)): in the facing's frame (x = facing × −Y), not strafing the side part is ×0.105,
  strafing the forward part is (STRAFE_STATE_DAMPING +0xec = 0.105): movement snaps to forward/back or sideways.
- **Speed**: cap = min(limit, or 55 at a forced point; own max speed); the ramp +0x12c (from 20, the constructor's) rises 15/s up to it on every steered frame, footwork and standing included, and never restarts (`CombatSteering.RampSpeed`), so a fighter whose foe breaks away sets off at pace; facing-forward
  (dot > 0.5) the ramp, backing (dot < −0.5) 16, sideways 18; not running at most 18. Over the cap the velocity is cut to it.
- **Smoothing**: x and z each through a `MotionFilter` (10 samples, newest first, weights 0.8^k, normalised; per frame).
- The caller then ×speed mult (×0.75 / 0.5 / 0.4 in movement levels 1–3), caps at the animation's max speed and hands it to the nav agent.
  **Verified** (decompile of `FUN_14065ffa0`): the multiplier `FUN_14065dba0` is CharMovement `+0x35c` (the race's `combat move speed mult`,
  read in `FUN_1406628e0`) × that water factor, and the length is then cut to the animation's `+0x19c` (S, [speed](pathfinding.md#speed-and-orders))
  in both steering branches, so a race with a mult over 1 fights and chases no faster than its run speed. Meitou: `MovementSystem.SteerFight`
  cuts it to the mover's top speed; before, a Skimmer chased a runner at over its run speed (#1584).

Meitou (`CombatSteering`, `Fighting.Steer`, `MovementSystem`): melee fighters in the footwork (not running, not stunned, not standing on Hold; on Block, without a seek, at any distance), and runners leading a fleeing target ([Combat stance](#combat-stance)), steer
this way while in the same place as the target with a clear navmesh line of sight to it (`CombatSystem.SteersAt` → `IWalkability.LineOfSight`, `NavLineOfSight`: the original's face walk, [Combat stance](#combat-stance): a line of no width from the face nearest each character, within 4, walked across edges into the face behind, a neighbour or a tile or zone link as the path search's portals, near-miss seams and interior joins included; blocked across an edge with nothing behind, on any closed door's face it starts on, crosses or ends on (face data 5: the walk `FUN_140d065c0` asks the world's `EdgeFilter` `FUN_1403b58e0` of its current face at every step, the start and the goal included, and the line query's mode ends the walk on a refusal, **Verified** decompile; Meitou takes the face under each character, so one lying in a closed gate's door area is out of every fighter's line, #1691) or when it ends in a face other than the target's; a target with no face near on its own floor, asleep in a bed over the hole the bed cuts, is taken at the mesh's point nearest it when that lies within a swing's reach of it, `NavLineOfSight.TryFindGoal`, and from the same place within a swing of a target with no mesh under it the line counts as clear whatever lies between, `CombatSystem.ClearLine` (whoever is in or on its building is in the place of one in a bed or cage, as a bed may stand on a roof terrace, `CombatSystem.InPlaceOf`); any other character with no face near blocks the line. The original counts the line of a character without a face as clear at any distance and in any place; the two limits are an engine choice, as the path chase a blocked line keeps is what gives up a target on a slope too steep to climb or in a locked house; no height test; outside the loaded zones it is clear. **Observed** on 3000 random outdoor point pairs 10-100 apart round Heft and the Hub: about 99% clear, within 0.5% of the step-and-sweep test it replaced); rechecked
every 0.5 s in the footwork, every tick on a path chase, which a blocked line met at a new pick or in the footwork starts for 2 s at least: `SteerState.PathUntil`, not for a Hold order; engine reading: a different place counts as a blocked line there, the original arms the timer on the line query only; outdoors against inside a building with a door open or broken, `CombatSystem.AcrossOpenDoor`, the line test alone decides, #632: a fighter on a bar's broken-door step and its foe inside path-chased each other on paths that ended where they stood and never swung); otherwise they walk paths. Engine readings: one band per Meitou fight state (swing, defence, engaged, waiting); the forced
point and leading offsets are not modelled; the separation push and body contact stay on while steering (the repulsion alone, damped to 0.105 and capped at 18, let a packed crowd walk into each other and contact shove them back each tick: they shook); the 26 contributions are one cap for enemies and the rest together, the nearest that push, looked for only within the nearer of the flocking reach and the push reach, in a 20-unit circle first, doubled until it holds them (the same bodies as a scan of the whole reach, at a crowd's cost); the smoothing runs per
tick (fewer samples at 0.8^(60 dt) when a tick is longer than a frame) and forgets when steering starts.

Data (**Verified**, the base ANIMATION records through `AnimationLibrary`): with the flag on, the lower clips are the `walk lower combat shuffle` trio (speeds −99 to 50) and `jog lower combat fallback` (50 and up); `walk`/`jog`/`run lower` are combat NO.

When an idle character starts fighting back: [lifecycle](#fight-lifecycle-and-orders). Meitou: its Self preservation engages it two ticks after the alert ([timing](ai-tasks.md#combat-goals)), and `PursuitSystem` keeps the running flag by the rule above ([simulation](../simulation.md#animation)).

## Leaving a fight

How an attacker stops when its target runs. **Observed** (static reading of `Task_MeleeAttack` update `14034ca40`
(thunk `14001681f`), `ChaseMode` vfuncs 0/1 via thunks `140016243`/`140020d1a`, `CombatClassAI::vfunc_9`); literals
**Verified** (decompile). There is no distance leash: the exits are the target going down, nothing left to fight,
and the give-up test of a path chase. Ending the task means `FUN_1400522c0`: it sets the AI task system's `+0x26c`,
which its next update (`FUN_14050d920` → `FUN_14050d7d0`) consumes by dropping the current task and clearing its targets.

- **Target down or held** (`FUN_14060d6a0`, **Verified**): each update, a fight target that is carried, dead or ragdolled (`FUN_1407d1440`: carried flag `+0x3d4`, or the
  body state's `+0x59`/`+0x5a`), or imprisoned (`+0x2f8` 2) while the *fighter's own* fight state is not 8 (stumbling), is dropped, provided the fight state is not 0 (swinging) or
  the attack clip has reached its end point; the fight goes to state 4 (re-decide, kept at 8); when it was also the focused target and refocus is clear the task ends.
  A focused (ordered) target is dropped too. **Verified** who has a focused target and who has refocus (decompile): the start of `Task_MeleeAttack` (rows 4, 13, 16, 227; `FUN_1403341f0`) calls the combat class's
  mode function `FUN_1406681e0` with its target hand, mode 0 and flag 0: the focused hand at CombatClassAI `+0x2c8` is cleared and refocus `+0x2e8` set to "the AI task has a target"; the start of `Task_FocusedMeleeAttack`
  (rows 5 and 61; `FUN_14033c1e0`) passes flag 1: the hand is the target and refocus is cleared. The update `FUN_14060d6a0` runs the target chooser `FUN_140666ee0` while refocus is set and the hand empty, and
  ends the task on a dropped target only when it is the stored hand and refocus is clear. So a fight started by a goal or a reaction goes on to the next target when its target falls (only the nothing-left test below ends it);
  the player's picked attack ends with its target. Meitou: `CombatSystem.Act`'s target test drops a target down this tick (after every body step, `BeforeAct`), caged or carried (the
  stumbling fighter skips that step; the swing clause is not modelled, as for a fallen target), and `Consider` leaves a carried one out. The task target is the fight's start target
  (`CombatSlot.TaskSlot`, set by the attack order or goal, kept through retargets); dropping it ends the fight at once, without a new choice, only while it is the player's pick (`CombatSlot.Picked`, rows 5 and 61).
- **Nothing left** (`Task_MeleeAttack` update): the task ends when the fight task stopped (`FUN_1405c9750`), or when all hold:
  the senses (Character vfunc `0x68`) count no enemies (`numEnemies` +0x94 = 0) and no threat to allies (`totalThreatLevelAllies` +0x8c ≤ 0,
  [threats](#fight-lifecycle-and-orders)), nobody is engaged on the character (engaged list + overflow 0),
  the fight has no target (`+0x2a0` none), and the task's own target is gone or down (its vfunc `0x30` true; **Verified** decompile of `FUN_14034ca40`).
  The immediate end above is `CombatClassAI` update `FUN_14060d6a0` (**Verified**: the dropped target equals the stored focused hand and refocus `+0x2e8` is clear, i.e. a picked attack).
  **No choice**: a fight whose choice finds no one ends its task. The deciding step `FUN_14060c8b0` and the approach step `FUN_14060d0b0` take state 9 on a null
  choice; `FUN_14060ce30`, run by every update, then sets the AI task system's task-ended flag `+0x26c` (`FUN_14060cd80`: state 9 with no attack animation `+0x150`, or
  its time past 0.99 `DAT_141696c78`; the setter `FUN_14050c730` on `CombatClassAI +0x178` → `+0x20`), which drops the task and clears the goal (`FUN_14050d7d0`), so the
  next choice plans afresh (**Verified**, decompile; the 1.0.65 exe has the same instructions).
  An ally's attacker beyond a player character's choice: the senses sum `+0x8c` at the whole sight range, while the in-fight chooser returns no one beyond 400 for a
  player-faction fighter (the clamp at the end of `FUN_140666ee0`, **Verified**). The fight ends by the no-choice rule and 15 Protect allies is planned again on its own
  pick, which has no clamp: row 4 needs its target within 50 m (list B state 41) and row 1 Moving gives 41 (list A), so the plan is Moving, then the fight (**Verified**, the
  rows' lists). A fight keeps its start target as its choice while the chooser's timer `+0x2f0`, zeroed at the start (`FUN_1406681e0`), is under 1 s (the double
  `DAT_14167bd00`, **Verified**), so one started inside 500 keeps that target for its first second and, by the clamp, ends again if it is still beyond 400 then (the two rules together; in the runs below
  the approach from 500 was a path chase, states 10/11, in which no choice is made). A fighter whose goal
  scores 0 (32 with no threat left) has 15 planned at once, and the plan's first task starts over the running fight ([lifecycle](ai-tasks.md#precedence), **Verified**).
  **Observed** (original 1.0.65, harness: a player squad of two on open ground, day 22 around noon, hostile squads of the Starving Bandits' aggressive mob spawned
  with the dev tools): an idle character 900 from its attacked mate took goal 15, Equipping weapon, then Moving at its run speed, and Attacking on the frame its target
  came within 500 on the ground (502.8, then 492.9), still running; with water on the way Attacking began as it left the water (row 4's swim states). A character
  fighting its own attackers under 32 while its mate was attacked 777 away took 15 with Moving within 15 frames of its last threat going, and Attacking about 526 from
  the mate. Meitou: a fight the AI's own goal started (`AiSystem.OwnsFight`: an attack goal's, a protect goal's or 32's, a player character's or an NPC's), or any fight of a player character but a follow row's step, ends as soon
  as its choice finds no one (`CombatSystem.OwnFight`) and the AI chooses at the next tick; the act-out of a combat goal moves a person that would not shoot to a pick 500
  or more away on the ground instead of asking the fight (`AiSystem.ClosesIn`, `BeyondAttackRow`; the mode by `MoveMode`,
  [pathfinding](pathfinding.md#running-after-a-moving-target)), except an NPC person whose way there a gate or wall blocks (row 1's list B holds 90 as row 4's
  does, [gates](locks.md#cutting-and-breaking-285--185-cut-286--186-break)): its fight starts at once and the gate check bashes or gives the pick up
  (`AiSystem.Fortified`; before, Hungry Bandits walked at a player outpost's locked gate after its turret gunner for game hours, #2135; **Observed**
  headless on that report's save: they bash the outer gate, then the inner one), walks on when the pick comes in reach until the fight's start takes the
  walk over, and a goal chosen
  over the AI's own fight starts its fight over it, or ends the fight for that move (`AiSystem.FightOver`; `SendFights` starts the fight unless its pick is the running
  fight's task target). Over a task that is not the AI's (a job's, an engine system's) a pick within 500 is fought from where the character stands, and for one
  500 or more away the task ends first where the AI may end it (a job's, a treatment: `AiSystem.AskFightOverTask`, `Leaves`) and the next tick's think starts that move;
  over an order's or an engine system's other task the fight is asked from the stand (engine choice: the think starts no walk over such a task). A fight that ended so and is asked again on the same target by the think
  its end asked for, the character on no other task since, starts as the same fight going on: no aggro log entry, event or mates' think (`SendFights`, `AttackOrder.Resumes`;
  engine choice: the original's task ends and its plan starts it again within its update). **Observed** (Meitou, scripted scenes on open ground): a town squad member
  on 16 with a bandit 800 away ran to it and its fight started at 497; a player character operating a well on its job whose mate was attacked 900 away left the job on the tick of its
  think, started the move on the next and its fight at 491, the job not started again meanwhile; its mate on 143 followed the same way once the bandit fought back; a guard on 34 kept a neutral
  that attacked a drifter in its town as its target until it fell (`AggroSystem.TagOf` tags the one a looker fights ENEMY, so the in-fight choice holds it while it is
  sensed); a squad leader on 143 whose mate's attacker stood outside its sight (range 200, the attacker 215 away) ended its fight after 1 s, started it again two
  ticks later with no second log entry, still moving, and fought on once it sensed the attacker; in `AggroTests.GoalFightHashes` the four fighters on 16, 144
  and 15 leave their fights on the tick their last enemy falls.
  Meitou (`CombatSystem.NothingLeft`): an arrest's fight (`CombatSystem.ArrestFight`: order 240/213 or goal 204) also ends on no-choice so `ArrestSystem.StepFight` or `ArrestGoals` resumes it or gives up on a lost target, and `AggroSystem.MarkFighting` tags an existing sense entry of a fighter's new target ENEMY at fight start (unless in a cage or an own chained slave, matching `AggroSystem.TagOf`) so a look stretched past `PickSeconds` at high game speed does not drop a non-hostile target that does not fight back (#1957). An NPC's Assault order's fight (rows 101/248, the dialogue's attack, `CombatSystem.AssaultOrderFight`) ends on no-choice too: its order (`EngineOrders`) plans it again on the member its finder picks, or leaves the queue; before, a speaker whose target ran out of its sight stood on the attack task with no target until the sense entry decayed (**Observed**, `probe meet` on #1970's save, 36 s and on). For every other fight of an NPC (the engine's own: a reaction's, a joiner's, a job's or another order's; engine choice: the no-choice
  end is not modelled for them, nothing would ask them again): a fighter that loses another target, or whose
  periodic choice finds nobody, fights on without a target, choosing again every pick interval and still defending, until the test passes over its senses ([perception](perception.md#senses): `Enemies`, `ThreatToAllies`), `AttackerCount` and the task target (gone, dead,
  knocked out; carried too, engine reading). Engine choice: a task target with no sense entry counts as gone, so the entry's decay (30 / 60 / 120 units of 2 s) ends the wait on a live
  target the fighter lost; a world without senses ends the fight at once. **Observed** (original 1.0.65,
  harness, #695): after a fight with a spawned Dust Bandit squad the character went Aimless with a crawling, conscious bandit 45 away, which
  `numEnemies` counts (`FUN_1408593d0` skips only down, dead `+0x5bc` or carried). The fight a follow job or order runs as its step (31 / 45 / 289,
  [precedence](ai-tasks.md#precedence)) skips `Enemies` the same way: without a target it ends on its task target alone (down, gone or no longer sensed),
  and the job pass or order step resumes the follow and plans the row again, which fights the charge's next attacker or follows
  (`CombatSystem.FollowStep`; engine choice - for a 45 Bodyguard job the original leaves the fight through the job pass skipping 45 once `!16 !39` holds
  and taking up companion 31, [finished tests](ai-tasks.md#finished-tests)). **Observed** (Meitou, headless, a Dust bandit raid on a squad on Bodyguard
  jobs): without it three followers stood without a target in combat mode for over a minute, neither following nor helping, while a Dust King unseen
  170-200 away still counted (its entry not decayed). Engine choice: an enemy in a cage whose entry is from before it was put in is not counted (`SenseBlock.CagedEnemies`)
  and a task target in a cage counts as gone. The original ends such a fight through its goal ([arrest chain](ai-tasks.md): effect 129 holds once the target is
  imprisoned), which the engine's own fights (an arrest's, a joiner's) lack. **Observed** (Meitou, headless The Slaves start, a player slave put in a cage
  mid-arrest): without it the guards stayed in combat mode while they sensed the prisoner and turned on it when it was let out (#629).
  An NPC's attack goal (16, 21, 144, 34) ends such a targetless fight sooner. **Observed** (decompile): the scorer `FUN_14050df10` scores the current goal like any other, desire x
  finder (`FUN_14060fd80` → `FUN_14060f460` → `FUN_14060f1d0`, which calls the finder once per finder and target hand and then answers from the character's map at `+0x208`), puts
  only scores above 0 among the candidates, and the pick (`FUN_140510650`) walks them from the best down, keeping the current goal when it comes to it and else planning the
  candidate over the fight; `numEnemies` still counts enemies no longer seen or heard (entries not yet decayed), which the finders skip. Meitou: the goal's own fight ends by the no-choice rule above; in the ticks before
  that end (a swing or a reaction running) `AiSystem.FightFactor` keeps a running attack goal by the enemy count only while its fight has a target, else by its finder.
  The goals bound to a place, 144 (1.3 x the home town's radius) and 34 (the looker's current town), go by their finder alone (`AiSystem.BoundToPlace`): their finders
  need no enemy seen or heard now, and an enemy that has left the place scores 0, so the chooser's next goal takes the guard back. A 144 without a home town has no such
  place, and its finder `FUN_14059fa70` takes only an enemy seen or heard now. **Observed** (Meitou, headless, Heng, a
  thief running east): with the enemy count its gate guards on 144 ran after the thief to 7500 from the town's centre (1.3 x the radius is 3250), its crime timer long out (#3985).
- **Path chase give-up** (`ChaseMode`, a base of `Task_MeleeAttack` at task `+0x78`): checked only while the fight is in
  state 11, the path chase that `CombatClassAI::vfunc_9` enters from state 10 when the navmesh line to the target is
  blocked, the two are in different places, or the 2 s chase timer runs ([Combat stance](#combat-stance)). Any other
  state clears the test's cached gate, so it restarts with each path chase. The gate (`vfunc_0`, computed once on entry,
  which also stamps the start time) passes when the chaser's faction is **not the player's** (Faction `+0x250` null),
  the target is alive (vfunc `0x30`), not in a bed or cage (`+0x2f8` 0), the chaser is not in a conversation (`Dialogue::conversationHasEnded` `FUN_140671c60`), and either the target flees (its current task is 35 Running away or 127 Retreating fast, or 29 Move order
  to a point farther from the chaser than the target is: `FUN_140331ee0`), or the chaser counts it an enemy (Character
  slot 125), or two floats of the chaser's status object (`+0x1a0`: `+0xa0` + `+0xac` > 0) or the target's `+0x148` are set.
  Then each tick (`vfunc_1`, never when Character slot 126 calls the target friendly):
  - nothing before 5 game minutes since the chase began; after 1.1 game hours (sense-age unit > 60, below) the AI's plan is
    reset (`FUN_1405074a0`) each tick, the chase continues;
  - the chaser has no sense entry for the target → give up;
  - the target is neither seen nor heard (entry `+0x38`/`+0x39`) and its last sighting is older than 12 units, or the chaser
    stands within 60 of where it was last sensed (squared 3600) → give up.
  - Giving up ends the task, fires dialogue event 60 GIVE_UP_CHASE from the chaser at the target and resets the AI task system (`FUN_1405074a0`, both resets, **Verified** decompile of `FUN_14034ca40` and `FUN_14033a800`: it empties the order queue `+0x38` and the second list `+0x70`/`+0x78` and force-clears the current goal `+0x1c0`, so an ordered chase, an arrest's, leaves with its order). The event's first line is said, and its effects run, inside the fire (`FUN_140684990` → `FUN_140683f90` → `FUN_1406839a0`), before the reset, so the orders that line gives are wiped too: the Band of Bones' "Hmph. Cowardice." (`Shek give up chase`, DA 7) leaves no walk home (**Verified**, decompile). Meitou (`AggroSystem.ResetPlan` → `PlayerOrders.Wipe`): both resets clear the chaser's orders, second list, plan, commitment and goal and ask for a new think; the deferred event 60 resets again once fired (`DialogueEvent.ResetsPlan`, #1709); `vfunc_1` is `FUN_14033a800`, called from the `Task_MeleeAttack` update `FUN_14034ca40` (not `FUN_14034c7c0`, `Task_PlayerTalkto`).
- Time: the world clock is in game hours; the sense-age unit is hours × 3600 / 33 × 0.5 (`FUN_140852150`, `FUN_14033a170`),
  so 12 = 13.2 game minutes, about 24 s real at 1x ([game loop](game-loop.md#the-three-time-values)).
- So a player's character never gives up a path chase by this rule, and an NPC on open ground (no path chase) keeps
  running at the target with the footwork lead while it has a fight target. The attack goal's finder (seen/heard only, [Combat goals](ai-tasks.md#combat-goals)) lets go at once; the pick (`FUN_140666ee0`) keeps
  a runner only while it is seen or heard, or while it still attacks or threatens the chaser (its entry then lasts, [decay](perception.md#senses)). The runner's side: [perception](perception.md#retreat-and-memory).

Meitou (`AggroSystem.Chase`, reading the chaser's sense entry of its target, [perception](perception.md#senses)): this give-up (9.1 s gate, 24 s unsensed, 60 units of the entry's place;
NPCs only, event 60), tested in every running chase, not only a path chase (engine choice), but never while a target not sneaking is within 60 of the chaser itself (engine choice: one
running past its runner has it at its back); its own fight target sneaking is seen in view without the spot meter (engine choice).
An NPC's fight that its own combat goal started also ends when the goal is done or its chooser takes a goal that is no fight (`AiSystem.InFight`, [combat goals](ai-tasks.md#combat-goals)); it is the AI's plan step, as the original's.

## Armour and medical hit

**Verified** (take-hit `FUN_1404394f0` -> outcome `FUN_140665fa0` -> `FUN_1406508d0` -> `FUN_14064f300`; armour `FUN_140898e90`, tables `FUN_1408a8f90`).
A blocked blow does no damage; a dodged one none. On a hit: (1) part pick: parts with flesh above -M (M = base x multiplier x scale - wear; stun and rig do not count) that
are not a limb stump, weight = hit weight x `hitMult` (weight alone for impact direction 6), a low strike drops arms and head, rand in [0, total); with none the last part
is hit. The picked part's `hitMult` is updated before the damage: 0 if its flesh is gone, else +1 while < 4, but with a negative fraction held to at most 2 and +1 only while < 1.
(2) each worn piece rolls its own coverage (rand in [0,1) < the part's `part coverage` percent x 0.01; unlisted part = not covered). Covering pieces, in worn order:
cutRed += cutDef(1-cutRed), bluntRed likewise, flat pierce += pierceDef, stunFrac += cutDef x cutIntoStun x (1-cutRed before). A non-zero penetration p: both reductions x(1-p),
capped 0.9 (only then). (3) cut' = cut(1-cutRed), blunt' = blunt(1-bluntRed), pierce' = max(0, pierce - flat), stun = (cut + pierce absorbed) x stunFrac (the packet's own
stun is discarded). (4) toughness: r = lerp(clamp(tough x scale x 0.01, 0, 1), `damage resistance min`, `max`); all four x (1-r), cut and blunt floored at 0, then x the
global damage multiplier option. (5) `FUN_14064f300`: flesh -= cut + pierce + blunt x `blunt permanent organ damage`; stun += the rest of the blunt + stun; blood -=
(cut + pierce) x `immediate blood loss` x bleed mult x race `bleed rate`; wear on robots/prosthetics (cut+pierce+blunt) x 0.04 x `robot wear rate`, never on an animal's parts, a robot one's included (Character slot 0x248 `asAnimal` skips it, `14064f4a3`, **Verified**). Armour build
(`ArmourPiece.Create`): class and material tables (cloth 0/0.1..., chain 0.05..0.65, plate 0.1..0.85; class cut 0.4/0.8/0.9/1, blunt 0.1/0.7/0.9/1) **Verified**
against `FUN_1408a8f90`'s constants; caps 0.9 cut and 0.8 blunt; shirts (slot 8) cut/blunt x0.8, pierce x0.5. Quality = level x 0.01, not clamped; a piece with level 0 or less, or
with no `part coverage`, has quality 1 and skips the slot rules (shirt factors, the hat's stealth floor) (**Verified**, `FUN_140898e90` disassembly; `ArmourPiece.QualityOf`/`Graded`). Health, bandage, stun, blood and
KO/coma/death thresholds use [character-stats](character-stats.md). Never tick medicine twice.

### Punch self-damage

**Verified** (`MedicalSystem::punchSomething` `FUN_140666780`, called on the attacker's medical at the end of the take-hit `FUN_1404394f0`; arguments material, target,
technique, combo index per KenshiLib 1ce4a16; constants from `re/data_values.txt`). Every blow that reaches a defender hurts a martial artist's own limb:
- Material (`HitMaterialType`: 0 missed, 1 metal, 2 flesh, 3 sand, 4 wood, 5 sword, 6 chain): 5 blocked, 0 dodged; 1 when the target's race `is robot`.
  A hit's comes from the medical hit `FUN_1406508d0`'s out value: the ARMOUR `material type` (piece `+0x23c`, set by `FUN_140898e90`) of the last
  piece in worn order that covered the struck part, -1 for none, 3 when the struck part is a limb with a fitted prosthetic (limb state 2) or the race is
  a robot; the take-hit maps it through {2, 2, 6, 1} (-1 stays 2): bare, cloth and leather are flesh, chain is chain, metal plate is metal (**Verified**,
  disassembly at `140439888`; the decompile drops this lookup). A swing that reaches nobody never calls it.
- None unless the attacker's stat-set kind is 5 (fists), its race is not `is robot`, the blow's impact point `limb` (clamped combo index) is not 4, and
  that limb (0 left arm, 1 right arm, 2 left leg, 3 right leg) has no fitted robot limb (part `+0x28`).
- Packet: material 1 cut 2 blunt 2; 5 cut 5 blunt 1; 6 cut 1 blunt 1; else blunt 1. Times f = (1 - 0.5 x (fist rating + toughness x scale) / 100)
  x Global damage multiplier x the gear's `fist injury mult` product (CharStats `+0x4c`); fist rating = `FUN_140884e00` with its flag, toughness the raw stat
  (`+0x90`) x `+0x34`. No clamp: above 200 together f is negative and the blow heals the limb.
- Written as `FUN_140644a70`: flesh -= cut + `blunt permanent organ damage` x blunt, stun += the rest of the blunt (no armour, wound, bleed or toughness
  resistance). With the base organ damage 0 a punch landed on flesh or dodged only stuns the limb (about 1 stun a blow for a beginner, so a long
  beating greys out the arm's bar, as in the original); blocked blows, chain, metal plate, prosthetics and robot targets cut it.
- Then the part-down test asks for the collapse (`FUN_140649870`) and the attacker gains toughness ([character-stats](character-stats.md), `FUN_1408c68e0`).

Meitou: `CombatSystem.Punch` and `PunchMaterial`, `HitResolver.StruckMaterial`, `MedicalState.PunchDamage`, `Fighter.FistInjury`; the medical tick sees
the down part.

### Block sparks

**Verified** (decompile of the take-hit `FUN_1404394f0`, outcome 5; test `FUN_140436980`; visibility `FUN_1405c9f60`; entity setter `FUN_1405b93a0`): a blocked blow plays the impact sound
`Impacts`/`HtH_Impacts` when the attacker fights with fists (its CharStats +0x1f0 is 5) **and** `FUN_140436980(defender, attacker, technique, blow)` is false, else `Impacts`/`Parry`.
`FUN_140436980` is true when the attacker's race has the robot byte (RACE `is robot`, +0x7c), or when the *defender's* own limb of the number the blow's `limb N` names (0 left arm, 1 right arm,
2 left leg, 3 right leg; 4 or none: false) has limb state 2, a fitted prosthetic (`FUN_14002a6e9` on the defender's medical object, Character +0x458; the original passes the defender there, not the
attacker). In the Parry case, when the defender's AnimationClass (Character +0x448) byte +0x88 is set and Character +0x1a9 is set, it spawns the EFFECT `5463-nodes_furniture1_otto.mod` (`small- sparks1`,
particle system `kenshi_sparks`: 40 sparks at once, 0.05-0.2 s life, falling) on the defender's `Bip01 Prop2` bone, offset (0, `FUN_1409b3b40(2)`, 0) (a random 0 or 1). **AnimationClass +0x88** is "a body
entity is attached" (1 when `FUN_1405b93a0` binds the Ogre entity and skeleton, 0 when it is cleared). **Character +0x1a9** is "in view": the per-frame visibility pass `FUN_1405c9f60` sets it, then clears it
beyond a squared view distance (`DAT_1421334c8` against `FUN_1407f2a20`, skipped when the race byte +0x78 is set) and, **Observed**, when the position fails the visible-area queries (`FUN_1406ae7b0`, `FUN_1406ae710`) and then a camera frustum test (`Ogre::Frustum` planes, bounding radius `FUN_14065e1e0`); `FUN_1405c87f0` sets it to the visibility just set on the entity. So the flag is "the character is in view";
`FUN_1405c87f0` is only the setter used when a character is hidden or shown (indoors), which also sets the entity's visibility.
on screen with a body. Meitou: `CombatSystem.IsParry` decides (armed attacker, robot attacker, or the defender's prosthetic at the blow's limb) and sets both the sound and `World.BlockSparks`;
`GameHost.UpdateBlockSparks` bursts the system at the posed `Bip01 Prop2` of a character drawn this frame (`CharacterRenderer.BonePosition`: attached and in the world), which is both flags.

## Ranged and turrets

**Shoot At** (context-menu order 235, offered when the lead mans a turret; [ui-input](ui-input.md#context-menu-verbs)). **Verified** givers: the original gives 235 through
`FUN_1407f9e20` to every selected character, the menu's clearing the queue and the quick click on a character (`FUN_1407fb410`) appending it; row 235 is a `Task_UseTurret`
row as 146 is: with a target that is no building, `FUN_1403474f0` mans the turret of Character `+0x258`, which the turret's operator slot 150 (`FUN_140434d20`) writes on every
update, and list B 145 `using any turret` (`FUN_140997d60`, **Verified** by disassembly) holds while that hand names something. Its end (slot 3 `FUN_140347800`) clears the controller
(`FUN_140437470`) and the turret's in-use flag. Row 146 is never done (+0x15), so an appended 235 waits behind a running 146 order. Meitou: `ShootAtOrder` gives 235 through the queue
(`Combat.ShootAt`); it runs only on a manned turret (blocked otherwise: 146 plans no turret on a character target, Meitou's reading), takes over the operate task as row 235,
and the turret's target choice returns its target while it lives and is free (not down: row 235's list A is state 7 `isTargetDown`, so a knocked-out, dead, carried, caged or crawling target
ends the order, **Verified** row table), instead of scoring candidates (`FUN_140437f40` `0x140437f8e..0x140437ff6`, **Verified** disassembly: an explicit `Shoot At` order does not reject friendly targets), and waits while it is out of range or blocked. The order ends when the target is down or the gunner stops manning, and the operate task with it.

Controller phases reload → steady aim → fire; target motion/range, skill/injury, equipment and
line of sight determine timing/spread. Bolts retain launch/direction/velocity/impact/friendly-hit
state and consume ammo charges; do not model hitscan. Turret objects and mounted ammo/reload
branches differ from carried crossbows. Player/NPC targeting and friendly-fire training have
separate eligibility. The retained field/constant tables and expression list specify decoded
values; trajectory, aim timing and obstruction uncertainties remain labelled.

## Turrets

**Observed** (decompile of `kenshi_x64.exe`; functions cited) unless marked. A turret is fired through its gunner's ranged controller (`Character +0x2f0`), the same one a crossbow uses.

- **Building and gun.** `TurretBuilding` constructor `FUN_14043cdb0` builds a `GunClassTurret` from the BUILDING's `gun turret` GUN_DATA ("Error: turret … has no gun data"
  without one). The shared loader `FUN_14043baa0` reads `range`, `accuracy perfect skill`, `accuracy deviation at 0 skill`, `aim speed`, `shot speed` (≤ 0 → 1), `num shots`,
  `reload time min/max`, `barrel pos Y/Z`, `live ammo`, `reload anim`. `accuracy perfect skill` goes to gun `+0xc` (`accuracySkillRequired`, KenshiLib 1ce4a16) and is
  never read (**Observed**, 2026-10-26: no read of `+0xc` in any GunClass/GunClassPersonal/GunClassTurret method, the ranged controller or the HUD's accuracy lines;
  the shot, the HUD and the turret tooltip all use `+0x10`, the deviation; the tooltip's skill term differs, [ui-screens](ui-screens.md#selected-building) turret gun lines): dead data, so Meitou ignores it. Loaded shots start at 0 (saved as `current shots`, slots 20/21). GUN_DATA has no damage and no `ammo`
  field (fcs.def `[CROSSBOW,GUN_DATA]` vs `[CROSSBOW]`), so a turret never runs dry.
- **Damage D** = the building's output value `+0x1a4` (**Verified**: loader `FUN_14029e460` = BUILDING `output rate` × functionality `production mult`, ÷ `max operators`
  when > 1; tooltip `FUN_14030d620` "Default damage:" shows Building slot 120 `FUN_140297b30` = `+0x1a4` × the research multiplier of a player-owned building (`FUN_14082ec70`,
  owner test `FUN_140546dd0`)). Base data: harpoon turrets 75, auto/multi 50 (`output rate`, **Verified** probe); walls 10–30.
- **Gun slots of `GunClassTurret`** (vtable `1416d5258`): 6 target weight `FUN_1404348e0`: 1 when dot(turret facing `+0x458`, target − turret) > 0, else 0.1 for a target outdoors,
  for one inside a building 0.1 only in the turret's own building on its floor, else 0 (**Observed**); 12 aim direction = the barrel node's +Z (`FUN_140434f40`); 13 aim error = building `+0x448`;
  18 mount factor M = 1 + 0.01 × the output value of the building in `+0x478` (the `mounted` handle: a wall's turret bonus; any mounted building, a placed turret's too, **Verified** by decompile; Meitou `TurretManning.MountOf`) (`FUN_1404353b0`); 19 power factor P = 0.8 e + 0.2 (`FUN_140435380`),
  e = building slot 109 `FUN_140296e00` = 0 when not operational, else hp ratio × power grant; 22/23 pierce ends trunc(0.75 D), trunc(1.25 D).
- **Manning** (`Task_UseTurret`, update `FUN_1403474f0`): the building of the order's target or the character's `+0x258`; it must be a turret (slot 107 = 8) with a free
  operator place (slot 159); the gunner faces it and holds clip `combatstance`; unless broken (`+0x3b6`) the controller gets the building and stat 11 Turrets
  (`FUN_140434570`, also sets it active), the controller ticks, and slot 150 `FUN_140434d20` registers the operator and sets the turning speed `+0x464` = e × `aim speed` × (1 + 0.01 D).
  Broken, the update calls `AITaskSytem::taskImpossible` (`FUN_14050c890`) and the task ends (Meitou: `Machine.Broken` ends a player gunner's manning of its own turret, a town turret's saved `broken` any gunner's; [what damages a building](buildings-production.md#power)).
  Start/end (slots 1/3) set the building's in-use flag; the end clears the controller (`FUN_140437470`), not the turret hand `+0x258`, which slot 150 writes and only a run faster than 6 clears: the gunner's sight ray starts 40 in front of it while it holds one ([sight](perception.md#sight)). Crossbows use the same controller with stat 35 (`Task_RangedAttack` `FUN_14033bfb0`).
- **Gunner's place** (**Observed**, KenshiHarness: a player outpost with two Mounted Crossbows on a two-storey house's roof terrace, their gunners
  walking up from the ground floor): the walk heads for the turret's position marker, its usage node, and ends once within `use range` (10) of it
  ([work distance](buildings-production.md#work-distance)): the gunners stood 9.8 and 10.2 from their nodes, on the node's back (-Z) side, 14.2
  and 15.5 from the guns, on the terrace (floor 1); each node hangs over the drop beside the terrace. Every vanilla turret holds exactly one usage
  node, at local (-0.26, -1.11, -11.85), behind the gun (**Verified**, probe of `gamedata.base`). Meitou: `TurretPost.UseNode`; the gunner spot
  (`AiSystem.TurretSpot`) is the walkable point at the node's height farthest inside 0.9 x `use range` of it, tried from the node's back round
  to its front (engine choice: the original's gunner stops wherever its walk enters the range). The reach is the original's (`TurretReach`, one rule for
  `TurretManning`'s NPC gunners, `ProductionSystem.AtSite`'s operators and the AI's arrival, `AiSystem.StandsAtTurret`): within `use range` of the
  node on X/Z, twice that once stopped, and either on the turret's floor number (`TurretPost.Floor`: its state's `floornum`, a placed one's site
  floor, a town turret's also for the player's operator, `ProductionSystem.TurretPostOf`; against `SightMap.FloorAt`) at any height, or within 15 of the node's height for a turret in or mounted on a building
  (`TurretPost.Contained`), else 45. A gunner standing within it is not walked to its spot again, so one whose walk ended on the wall top under
  its embrasure mans the turret from there.
- **Controller tick** (`FUN_140438c70`): sets the trigger flag `+0x34` every tick (so the fire gate `FUN_14043aee0`, run from the character update `FUN_1405cf130`, works every
  frame); chooses the target; none → state 3. Empty gun → state 2. In range (`FUN_140436860`: squared distance gunner→target < h × range², h the height factor from the gunner):
  XP perception and the stat (`FUN_1408c7250`: turrets 1.0, perception 3.0 per second), then the fire decision. With a turret it never walks to the target (blocked or out of range: wait).
  A crossbowman out of range or blocked walks to the target (state 1, `FUN_1405c68a0` → `CharMovement::setDestination(Character)`, slot 0x80) unless Hold position (CharStats `+0x12b`) or the target is off its navmesh island (`FUN_140597160`);
  entering state 1 sets the closing timer `+0x7c` to 0. In state 1 (**Observed**): in range, the closing ray ([line of fire](#line-of-fire-and-the-hit-shape)) passing adds the frame
  time to `+0x7c`, and past 0.3 (`DAT_14168955c`) the walk halts and the state is 0 (the fire decision runs from the next tick); a ray that does not pass sets it to 0;
  then `CharMovement::pathFailed` (slot 0x50) halts and sets state 3, else a walker that stopped (`+0x24` clear) is sent to the target again. A new target (`FUN_1404371f0`) sets
  `+0x7c` to 5.0 and, in state 1, re-sends the walk. A held shot (2) does not walk.
- **Fire decision** (`FUN_140437ad0`, **Observed**): aim error ≤ 1 (a crossbow's is the constant 1, `GunClassPersonal` slot 13); then, while the gun's ready flag holds (slot 7, a
  crossbow's `+0x120`), the steady timer `+0x70` (0.4 s, reset after a shot or a reload) counts down, and without the flag it is set to 0.4 and the shot holds. A crossbow's flag
  is written each controller tick by `FUN_14051e4e0`: cleared, then (target set, not walking, not reloading, the character's near-camera flag `+0x1a9` set) the shooter turns to the
  target and the flag is the aim clip's weight > 0.9. With the timer out, the line of fire ([below](#line-of-fire-and-the-hit-shape)) decides: 1 fire, 2 hold, 0 blocked (walk).
- **Fire gate** each frame: the reload `FUN_140437ce0` (an empty gun reloads clamp(lerp(s, max, min)), s = 0.01 (0.6 skill + 0.4 dex); XP stat and dexterity while it runs;
  ammo is consumed only when the gun has an ammo record **and** the shooter is of the player's faction (`0x140437da8`: NPC crossbowmen never run dry once carrying >=1 bolt, **Verified** disassembly)); while loaded the aim point (target `Bip01 Spine2` + lead, `FUN_140436d10`) goes to the building (slot 5 → `+0x4a8`); with the fire flag, the shot. Bolt hits (`FUN_140439c90`) call full `Character::_startStumble` (`FUN_1404391f0`, light staggers on sub-threshold hits and 25% shackled KO included, and turret gunners stumble in place), award toughness XP on post-mitigation damage, and pass the shooter's melee attack rating (`FUN_140884ee0`) to defence/dodge XP (**Verified** disassembly).
  **Observed** (decompile, Ghidra field writes): the controller's reload timer `+0x78` and reloading flag `+0x80` are written only by the reload step and the constructor
  `FUN_140439f20`; the task-end clear `FUN_140437470` leaves them, so a reload cut off by a lost target or a switch to melee resumes where it stopped the next time the controller runs.
  The fire gate needs only the active flag `+0x36` and the trigger `+0x34`, which the controller tick sets before it looks for a target, so the reload runs on in state 3 (no
  target). Starting a reload sets the current target to the finder's pick (`FUN_1404374d0` with no current); finishing one halts the movement (`CharMovement::halt`).
- **Turning** (`TurretBuilding::vfunc_28` `140434b70`, `RotatingEnt::vfunc_2`, **Verified**): `+0x448` = −99, then while `+0x464` > 0 and someone operates, each `rotation function` 5
  part turns toward `+0x4a8` by its error (yaw about Y or pitch) limited to ± `+0x464` × frame time, down the part chain; `+0x448` = the largest error (degrees,
  `FUN_1404cc0d0`). So an unpowered turret does not turn and its error −99 passes the 1° test: it fires where it points. The error is taken in the part
  node's derived orientation (`FUN_1409b2fc0` yaw, `FUN_1409b3090` pitch, **Verified**), which holds the building's whole turn, so a turret that leans
  (45 degrees on a [Watchtower's roof node](buildings-production.md#snapping-to-a-building), or on a pitched wall) points at its target all the same.
  Meitou: `TurretRig` works from the placed rotation (`TurretPost.Rotation`, a site's `Rotation`), not its yaw alone. Sounds: [audio.md](../audio.md#other-world-side-events).
- **Shot** (`FUN_14043a730`): muzzle = barrel node + orientation × (0, `barrel pos Y`, `barrel pos Z`), past the mount when the line of fire met it
  ([turret's mount](#line-of-fire-and-the-hit-shape)); direction = barrel +Z tilted by `randomDeviant(rand × max(0, lerp(0.005 (skill +
  perception), deviation, 0)))`; harpoon damage = U[min, max] × P × hM, range = P × range × hM, speed = shot speed × (0.8 P hM + 0.2), h = height factor from the muzzle; friendly
  avoidance min(1, 0.015 FF); `Attack` on the building's object; the target is told it is attacked (`FUN_140999d50`). The harpoon is a bolt of the gunner (hit `FUN_140439c90`, [Bolt visuals](#bolt-visuals)).
- **Target choice** (`FUN_140437f40`, `FUN_1404374d0`, score `FUN_140435d70`): the preferred/current target is kept if it still scores and equals the order's; else every
  sense entry tagged ENEMY and neither dead nor imprisoned (`FUN_140853960(4, 0x210)`, **Verified**; so a slave is a candidate only when the gunner is hostile to its owner too, [sense tags](perception.md#sense-tags-who-is-an-enemy)) scores s = (f·g)² with g = 1 − d/(k × range) (k 1), f 1 (0.1 for slot 0x360, ×0.1 for slot 0x368; slot 0x368 > 0 is 0 for a gunner not of
  the player's faction); down for any gunner (slot 0x30: out, dead, ragdolled, carried, posture ≥ 3), `+0x2f8` ≠ 0 or `+0x3d4` (carried) → 0, and an ordered target that scores 0 is dropped (**Verified**; Meitou `CombatSystem.ScoresZero`); out of range → 0.001; then × weight (slot 6), × 1.5 when `FUN_1405ca6f0`, + 0.1 when it is the
  current target; × 0.1 when its sense entry is not seen, × 1.5 for the current; best above 1e-6. A candidate with diplomatic status (`FUN_140796240`, the biome factored in
  for a gunner not with the player, `FUN_140856bc0`) scores 0 unless its intended aggression (vfunc 0x1e8, the current goal's) is above 0 (**Verified**, decompile of
  `FUN_140435d70`; Meitou `CombatSystem.SparedDiplomat`). None (**Verified**, `FUN_1404374d0`): with the player's **Shoot first** option (`DAT_142134690 +0x11a`) a player gunner takes
  the entries tagged NEUTRAL (mask 2, 0x210) of fundamental type 0 or 8 or a default-hostile faction (k 0.6); an NPC gunner takes the NEUTRAL entries of a default-hostile faction
  (default relation below -30) or whose target has the gunner's Ownerships town (`FUN_1407956a0` `+0x30`) and is no enemy of the gunner (slot 125), either only when it passes
  `FUN_14099b820`, the threat test of [34 ATTACK_TROUBLE_MAKERS](ai-tasks.md#combat-goals)'s pass 2 (no slaver; intends aggression, AGGRESSOR, or a bandit or animal whose task
  intends it; attacking one the gunner protects). So a slave led past a town's turrets is never shot (#1359). Meitou: `CombatSystem.TurretSenses`, `AggroSystem.Threatens`; the
  gunner's faction stands in for the victim's Ownerships town. An unseen chosen target is looked at (slot 0x3b0).
- **NPC turret goals** 149/222/234 have list A `isNoEnemiesInVicinity` (with the `*` flag): done, so not chosen, while the gunner senses no enemy (state 6 is AI `+0xbc`
  `numEnemies` == 0, `FUN_140597630`, **Verified**; no radius of its own: the senses' reach, [perception](perception.md#senses); [ai-tasks](ai-tasks.md#perma-jobs)).
  So in peace a town's turrets stand empty and its guards keep their other goals.
- **Unknown:** the meaning of target slots 0x360/0x368 and `FUN_1405ca6f0`; the facing `+0x458`'s writer; whether `+0x464` resets when the gunner leaves.

- **Save** (**Verified**, decompile): a turret saves its building and machine keys, the `mounted` handle and its gun's int `current shots` (loaded harpoons, capped at the gun's shots on load); the aim error, rotation and reload timer are not saved ([save](../formats/save.md#faction-trust-war-flags-bed-rent-and-turrets)).

Meitou ([simulation](../simulation.md#ranged)): `CombatSystem.Turrets.cs` (firing), `TurretManning` (gunners, gun state), `TurretGun`, `TurretFormulas`. The indoor weight takes the gunner's building and floor for the turret's (engine reading).

## Stealth knock-out

Order 228 "Stealth KO" (verb list `FUN_14079b2d0`), `Task_StealthKO` (vtable slots `FUN_140345eb0` start,
`FUN_14034cd80` update). **Verified** literals, flow **Observed**:

- Start (`FUN_140345eb0`, **Verified**): phase 0 (-1 when the `knockout` clip already plays), then the attacker is set sneaking (`FUN_1405ca9a0(attacker, 1)`) unless it is already in stealth mode, for the whole task, also for a queued order whose character stopped sneaking meanwhile (Meitou: `CarrySystem.Start` sets `Sneak`; `CanRunKnockOut` does not ask for it, only the offer does).

- Offered (order list `FUN_1407a6bc0` and the quick right click `PlayerInterface::characterSelected` `FUN_1407fb410`, **Verified**): only while the attacker `Character::isStealthMode` (`FUN_1405c9750`: sneaking, not
  in combat) and the target is not an animal (vfunc +0x248 `isAnimal`, non-zero only on `CharacterAnimal`); no faction or race test.
  So no animal can be KO'd, cleansers included ("Cleanser Unit" is an `ANIMAL_CHARACTER`, Newwworld.mod). Meitou: `CarrySystem.CanBeKnockedOut`.

- The attacker walks to the target's position minus the target's heading, a unit vector (+0xd0 of its movement object `+0x640`,
  written normalised by `FUN_140665250`; **Verified**), so to a point 1 behind it; the goal is re-issued every update, also while it walks.
  Within 14 of it the swing starts and the attacker turns to face the target. The task ends at once, silently, only when the target
  senses the attacker (`FUN_140855830` = its sense entry's +0x38 flag) or is down (vfunc 0x30 `isDown`, [carry-loot](carry-loot.md); tested every
  update before the state logic, **Verified**), so the verb offered on an unconscious target walks nowhere, rolls nothing and trains nothing; a fighting target does not end it, and the swing has no
  distance end (the roll is made however far the target has walked; **Verified**, no distance test in `FUN_14034cd80`). A
  sleeping or caged target (+0x2f8 ≠ 0 with a bed/cage handle at +0x300) is walked to at the building's `getPositionMarker(attacker position)` (slot 0x470: the nearest use node with two or more, else the marker `+0x26c`; **Verified**). `FUN_1405c68a0` (the move helper, mode 0) runs every update before the state logic in states 0 to 3, so the attacker keeps walking toward the goal through the swing; the `knockout` ANIMATION has `disables movement` false (base data), so only reaching the point stops it. Meitou: `CarrySystem.ScheduleKnockOuts` re-aims through the swing. A caged target's goal is `FixtureRegistry.FloorMarker` (engine choice): of the use nodes with a floor within 20 of their height, the one nearest the attacker, moved onto that floor. A cage cuts a hole in the floor mesh, and the node nearest an attacker on the storey below can stand over the floor's edge, so the walk went under the cage and never up the stairs (**Observed**, #649's save, Rebirth Storm House `21.20:3226-rebirth-INGAME`, cage 25 upstairs: 3 of its 6 nodes have no floor near them; with the rule the attacker climbs and the KO lands). A walk that cannot get to the target (no path, or one ending over 14 from the goal or 20 off its floor) ends the task silently, as `AITaskSytem::update` ends a task whose target the movement cannot reach (above); before, the attacker stood on the task for good.
- Swing: clip `knockout` at x1.2 (record `knockout`, anim `stealthKO` in rebirth.mod); at 0.5 of it the roll, at 0.85
  the end.
- Chance (`FUN_1408852f0`): X = attacker assassination x injury mult minus the target's max of assassination, 0.5 x
  thievery, 0.5 x stealth term x 100, 0.5 x melee defence, toughness (each x its injury mult); chance =
  100 x (X + K) / 2K, K = 30 for X >= 0 else 15 (disassembly: the hidden third argument is +K). Unclamped. 0 when the
  target's sense entry of the attacker has its +0x38 flag (it sees the attacker at its current pass, [senses](perception.md#senses); not the spot meter, which stays full long after the attacker left its view, [spotting](perception.md#spotting-a-sneaker)); x0.5 when it only hears the attacker (+0x39 heard, **Verified**). Also 0 when the target is fighting, has an entry for the attacker and the attacker is not unseen (Character +0xe8 ≠ 1).
- Roll uniform 0..100; lands when chance > roll. Hit: floating "*Thunk*", target KO time `FUN_140644980` with
  assassination x 0.01 (the put-down KO formula, [carry-loot](carry-loot.md)); nothing else of the target changes, so a sleeper stays in its bed (+0x2f8), knocked out, to be looted or kidnapped there (**Verified**, `FUN_14034cd80`; Meitou keeps its Sleep task, #994). Both set the pending Assault crime (code 5, `FUN_140852c80`, against
  the target's faction, no other condition, first in the roll's step, before the outcome; timer 3 s, so a sneaking attacker goes free unless some looker's spot meter on it is full (red) within those 3 s: yellow arrows witness nothing; **Observed** with probe `ko`, a Stack gate sentinel KO'd under yellow arrows) and float the text in a ScreenLabel over the attacker ([floaters](ui-screens.md#8-damage-floaters), font index 1, shown
  whatever the floaters option says): "*Thunk*" colour (0.4, 0.8, 0.4, 0.9), "Failed!" (0.7, 0.4, 0.4, 0.7); **Verified**.
  Miss, in order (**Verified**): the target says event 56 ASSASSINATION_FAILED at the attacker (`FUN_140685660` over `FUN_140684990`); it notices the attacker
  (`FUN_140858f40` with the alarm flag: sense entry +0x38 set, its hearing of the attacker alarmed 5 s); each squad tags the other TEMP ENEMY (`FUN_1406744a0`, 4);
  the target goes for the attacker (`FUN_1405c9290` → `FUN_140999f00`, `Character::attackTarget`) and perceives and tags it again (`FUN_1405cb0a0`). `underMeleeAttack(attacker, 1, 0)` (`FUN_140999f00`, **Verified** in the decompile) ends sneaking,
  tags TEMP ENEMY, forces the sense, puts the attacker on the victim's engaged list (`FUN_140666e20`, cap 5) and asks for a replan while the victim's fight is off and it is
  not getting up; `FUN_1405cb0a0` (**Verified**) puts the attacker on the victim's threats list (AI `+0x78`, SensoryData `+0x50`), forces the sense, tags it and queues an
  immediate update. No fight is pushed: the victim's chooser answers; its sense pass clears the list before the chooser, so 32 is no candidate unless the attacker fights it (then
  the look lists it) or the victim witnesses the Assault (set before the roll; the forced sense of a target with no entry for the attacker runs the witness function at once, `FUN_140858f40` → `FUN_1408580d0`, which sets the crime's timer to 20, and every later pass that senses the attacker pushes it again, [Self preservation](ai-tasks.md#combat-goals); **Verified**), and 32's find-attacker reads the engaged list first ([Self preservation](ai-tasks.md#combat-goals)). Assassination XP via the generic entry, dt 1: 100 x f on a hit, 300 x f on a miss; f = 0.5 for a
  sleeping target (+0x2f8 == 1), 0.07 in prison (+0x2f8 == 2), else 1; " (No XP)": a miss on a target that is fighting and aware of the attacker gives no XP.

Meitou: the point is 1 behind the target's facing, falling back to the nearest walkable spot behind the target on the same floor and building when that point is blocked (e.g. a seated target on a throne, `BlockedBehindGoal`, #3719). Re-clicking the order on the same target while already running `CharacterTask.StealthKo` keeps the running task untouched (clearing any trailing queued orders, matching `FUN_1405c6ec0`, #3719) instead of restarting the swing. "senses" (`CarrySystem.Senses`, and the chance's 0, `CarrySystem.TargetSees`) = the target's sense entry of the attacker has its seen flag (`SenseBlock.Sees`), which its every look rewrites (a full block with no entry of the attacker may have refused it at Meitou's 40-entry cap, so there the spot meter answers), or the attacker fights the target (for the looks between: the sight test `FUN_140857b10` sees at once a sensed character whose fight is on and aimed at the looker, and puts a sneaking enemy through the spot meter `FUN_140856cb0` whatever the looker's own fight, **Verified**), tested every tick of the walk and of the swing, a hit ending the task silently (a target fighting someone else, or the attacker's own combat state, does not: **Verified**, `FUN_14034cd80` has neither test; Meitou's `CombatSystem.Engage` still replaces an attacker's task by Attack); heard = the target's sneaking hearing roll on the attacker's last step before the swing (`CharacterCold.KnockoutHeard`, engine reading of the pass cadence);
the fight zero: the target fighting and aware of the attacker (an entry for it in its senses, `SenseBlock.Knows`, seen or heard now or not; or fighting it, or having heard it on the last step, for an entry the look has not written yet), and some looker's meter on the attacker filling (`AggroSystem.Unseen`); the 0.07 and No XP rules as above (the 0.5 uses `CarrySystem.Asleep`: in a bed, or the Rest task with the Sleep behaviour as stand-in; a Rest order alone gives 1; aware: the same test; **Verified** `FUN_14034cd80`: No XP is a miss on a fighting target whose entry for the attacker exists, `FUN_140855960` with its seen/heard check off); the Assault is `CrimeSystem.SetPending` at the roll, before the outcome, so the miss's forced sense (`AggroSystem.Force` making a new entry) lets an NPC target witness it (`CrimeSystem.Sensed`). A miss defers
`DialogueEvent` 56, `AggroSystem.Alarm` (the hearing alarm only: the spot meter is not forced), the two TEMP ENEMY tags, `RetaliationSystem.UnderMeleeAttack` and, for a target of any faction, `CarrySystem.Threaten` (the attacker on its
`SenseBlock.Pushed`, a replan); its chooser decides at the next tick ([decision step](../simulation.md#decision-step)). The melee alert puts the attacker on the victim's
engaged list (`CombatSystem.PushAlerted`, `AlertedAttackers`), where `CombatSystem.BestAttackerOf` finds it first and the victim's fight threat counts it (`CombatSystem.AlertedNotFighting`, the list count `+0x200` that `FUN_14099a190` reads). For its own choice the push counts only for the immediate-threat flag at that
think (`CombatSystem.ImmediateThreat`, `ThreatLevel`), as the original's logic tick takes the flag from the list (`FUN_1404378f0`) before its AI update's sense pass clears it
and the chooser runs (`FUN_1405d00b0`, **Verified**); no list a chooser reads holds it, unless the target witnesses the Assault (`SenseBlock.Witnessed`: a look that senses the attacker lists it). So a failed kidnap's sleeper wants 32 but its row 13 finds no kidnapper. **Verified** with the harness on the original 1.0.65 (the attacker's stats set to record `1` with stealth 100, `order 228` and `track`): a Samurai Gate Guard (5 misses) and a Dust Bandit of a spawned `Dust Bandit squad` (5 misses) had order 101 Assault at their queue's front in the frame of the miss and fought at once (their event-56 line's DA 6; Meitou's gate guard says its line and fights at the miss, probe `ko`); a Baker (no attacking line) fought only once it witnessed the Assault, 2 to 3 s later ([Self preservation](ai-tasks.md#combat-goals)). After a miss on a target that fought at once the attacker's 228 order stayed at the queue's front and its task restarted (**Observed**, every run). The task's own ends both pop the order (the seen flag through the failed flag's handler `FUN_14050d080`, the swing's end at 0.85 or a downed target through `FUN_14050d7d0`, each when the front is the running task, **Verified**); a target's blow that staggers the attacker in between puts 147 in front of it (`FUN_1404391f0`, stagger outside a fight above), so the order starts again behind the stumble, sneaking again (`FUN_140345eb0`), and its next roll is 0 ("Failed! (No XP)") while the target fights it. Meitou: the same through `BodyOrders.Stumble`; the target fighting back is not the seen flag, so it does not end the task, but the fighting target keeps its spot meter on the sneaking attacker ([perception](perception.md#spotting-a-sneaker)), so once that fills a restarted task ends silently and the order leaves; the staggering blow also ends the attacker's sneaking (its fight is off; `CombatSystem.BlowConsequences`) until the restart sneaks again (**Observed**, #1792's save, headless probe: the player's character woken behind the Samurai Gate Guard with assassination 1 and the order given again after each miss; with no meter on a fighting looker every order a blow staggered rolled again, and once the guard's meter filled the next order ended before its swing and the attacker fought back).
The result floats as `FloaterKind.StealthHit` / `StealthMiss` (shown whatever the floaters option, as the original) and, for a player attacker, is also a notice with the chance. The verb shows the chance, and so does the label over the `knockout` pointer ([pointer chance label](ui-input.md#pointer-chance-label)); a quick right click on an NPC while sneaking gives it.
Order 229 "Stealth Kill" shares the task but nothing issues it (no row, no use of 229; **Observed**).

## Validation

Game record/enumeration/constant checks are scoped separately from hand-decoded runtime formulas.
Synthetic determinism tests verify our implementation/order, not original-game equivalence.
Use researched endpoint/coverage/KO/ranged cases and preserve unknown terms rather than assigning
unverified constants. [Simulation](../simulation.md#combat) describes current wiring.

### Class map

| Class (RTTI) | Role |
|---|---|
| `Gear` | item base; `+0x220` quality fraction (level·0.01), `+0x224` level int. **Verified** (ctor `1400d3090`, and `1400ce2d0` lerping by `+0x220`) |
| `Weapon`, `Sword`, `Crossbow` | weapon items; `Sword` is the melee class, `Crossbow` creates the gun data |
| `Armour` | worn armour; loader `140898e90` |
| `CharStats` / `CharStatsAnimal` | stats, skills, per-hit damage maths |
| `MedicalSystem` | body parts, blood, KO, death; per-part `HealthPartStatus` |
| `CombatClass`, `CombatClassAI`, `CombatState`, `AttackState` | per-character combat state |
| `GunClassPersonal`, `GunClassTurret`, `TurretBuilding` | ranged weapons |
| `Task_MeleeAttack`, `Task_FocusedMeleeAttack`, `Task_RangedAttack`, `Task_UseTurret`, `Task_EquipBestWeapon`, `Task_SheatheWeapon`, `Task_StripWeapons`, `Task_CuffTarget`, `Task_MakeTargetStandStill` | AI tasks ([ai-tasks.md](ai-tasks.md#tasktype-to-task-class), [ai.md](ai.md)) |

### Global tuning: the CONSTANTS record

Loaded by `14086b2b0` (from "Initialising GameData", `140870ae0`) into one struct at `142133dd0`, field n at
`+4n`. **Verified** (field names read by the loader against the CONSTANTS record dumped from `gamedata.base`
through a probe, every value in the table below re-read; the "stored" rescalings re-read in the loader; consumers
by data xrefs and by the offsets used in the consuming functions). The loader rescales some values; "stored"
below is what the engine uses.

| Field | File value | Stored / use |
|---|---|---|
| damage multiplier | 0.65 | multiplied into the stored blunt/cut 1/99, pierce multiplier and stumble max |
| blunt damage 1 / 99 | 20 / 80 | blunt base at skill 1 and 99 |
| cut damage 1 / 99 | 20 / 80 | cut base likewise |
| pierce damage multiplier | 1.2 | |
| bow damage 1 / 99 | 1.1 / 1.3 | stored unscaled at fields 8 and 9; `14043c180` scales a crossbow's level-0 pierce ends by `bow damage 1` and its level-1 ends by `bow damage 99` before the quality lerp ([Ranged and turrets](#ranged-and-turrets), **Observed** in the disassembly) |
| stumble damage max | 80 | stumble threshold |
| unarmed damage mult | 0.8 | |
| attack chance factor | 0.05 | hit roll skew |
| base block chance | 70 | |
| block chance increase / reduction per 10 levels | 12 / 15 | stored ×0.1, i.e. 1.2 and 1.5 per level |
| max num attack slots | 1 | clamped to 1..5 (CombatClass constructor `FUN_14060a9e0`); enemies that may swing at one target (+ RACE `extra attack slots`, [slots](#attack-slots-and-circling)) |
| damage resistance min / max | -0.65 / 0.65 | toughness resistance range |
| damage resistance randomised | False | present in the file only: the loader never reads it (no such string in the executable) |
| knockout mult 1 / 99 | 3 / 0.75 | KO time scale by toughness |
| knockout time base | 20 | |
| min / max toughness ko point | 10 / 85 | |
| degeneration mult 1 / 99 | 1.7 / 0.03 | wound deterioration by toughness |
| bodypart degeneration rate | 1.5 | |
| immediate blood loss, extra blood loss from bodyparts | 0.2, 1 | |
| bleed rate, bleeding clot rate, blood recovery rate | 0.01, 0.0085, 0.4 | stored ×0.1 |
| stun recovery rate | 1 | |
| blunt permanent organ damage | 0 | fraction of blunt that becomes lasting flesh damage |
| exp gain multiplier | 3 | stored ×0.25 = 0.75 |
| skill diff xp 2x bonus / 0x penalty | 10 / 25 | |
| xp rate toughness, strength, from walking, athletics | 1.33, 0.5, 0.5, 1 | athletics stored ×0.5 |
| XP rate medic 1 / 99 | 15 / 150 | |
| weight strength diff 1x / max, min strength xp mult | 20 / 1, 0.1 | strength XP from carrying |

### Objects

| Object | What | Where |
|---|---|---|
| `GunClass` | the firing data of any gun (29 virtual slots); base of the next two | loader `FUN_14043baa0` |
| `GunClassPersonal` | a crossbow's gun, owned by the `Crossbow` item | loader `FUN_14043c180`, made by the item constructor `FUN_140898c90` |
| `GunClassTurret` | a turret building's gun (GUN_DATA; source file `rangedCombat.cpp`) | `FUN_14043cdb0` |
| ranged controller | one per character (`Character +0x2f0`): skill, target, aim point, reload timer, fire flags | tick `FUN_140438c70`, fire gate `FUN_14043aee0`, reload `FUN_140437ce0`, target choice `FUN_140437f40` / `FUN_1404374d0` |
| `Harpoon` | one bolt or harpoon in flight or stuck: a plain struct, pooled by `HarpoonManager` | spawn `FUN_14043a2f0`, per-frame update `FUN_14043afe0`, flight `FUN_1404380e0`, hit `FUN_140439c90`, landed `FUN_14043acf0`, recycle `FUN_140436c10` |

### Record fields

**Base-game data** (**Verified** by reading `gamedata.base`, `Newwworld.mod`, `Dialogue.mod` and `rebirth.mod`; the counts agree with "Data facts" below): 7 CROSSBOW,
6 GUN_DATA. Every crossbow has `num shots` 1, `aim speed` 1 and the three target multipliers 1. A crossbow's shot speed is the quality lerp of `shot speed` and `shot speed 1` with no clamp
(**Verified**, `FUN_14043c180` overwrites the loader's ≤ 0 → 1 value at gun `+0x18`; every shipped crossbow is positive). Meitou: `CrossbowData.At`.

| Crossbow | pierce min 0/1 | pierce max 0/1 | range 0/1 | reload min 0/1 | reload max 0/1 | deviation 0/1 | perfect skill | shot speed 0/1 | ammo (charges) |
|---|---|---|---|---|---|---|---|---|---|
| Ranger | 20/30 | 30/45 | 600/800 | 3/2 | 4.5/4 | 5/3 | 60 | 400/500 | Bolts [Regulars] (30) |
| Eagle's Cross | 50/60 | 70/100 | 1500/1900 | 5/4 | 10/8 | 2.5/1.5 | 80 | 700/800 | Bolts [Longs] (10) |
| Tooth Pick | 10/15 | 20/25 | 375/500 | 2/1.25 | 3/3 | 11/6 | 90 | 350/450 | Bolts [Toothpicks] (40) |
| Junkbow | 10/15 | 20/24 | 300/400 | 3/2 | 4/3 | 12/6 | 90 | 350/450 | Bolts [Toothpicks] (40) |
| Oldworld Bow MkI | 20/35 | 35/50 | 800/1100 | 3.5/2.5 | 4.5/4 | 4/2.5 | 70 | 500/600 | Bolts [Regulars] (30) |
| Oldworld Bow MkII | 35/45 | 45/60 | 800/1200 | 4/2.2 | 8/6.5 | 4/2.2 | 80 | 500/600 | Bolts [Regulars] (30) |
| Spring Bat | 30/50 | 40/80 | 400/550 | 4.5/3.5 | 6/8 | 8/4 | 70 | 500/600 | Bolts [Heavies] (20) |

### Bolt visuals

**Observed** (decompile; `Harpoon` +0x70 state 0 recycle, 1 flying, 2 hit a character, 3 landed): each bolt is one hardware-instanced entity of the
CROSSBOW `live ammo` mesh (one `HarpoonManager_<mesh>` per mesh) with the gun's material (Meitou: the debris renderer's material resolver; the flat sandbox, with no object renderer, makes its own, else every bolt drew untextured), its local +z along the flight (`setDirection(dir, TS_WORLD,
UNIT_Z)`), scaled (1, 1, max(1, speed x 0.005)) in flight as a fake motion blur and 1 once it hits; no trail. A bolt past its range pitches down 8°
a second about world x and is recycled at range -5000. Landed (`FUN_14043acf0`): exactly at the hit point, flight orientation kept, a world node;
terrain hits under |dot(normal, dir)| 0.1 vanish; objects and buildings land with the "Stone" impact switch; above `harpoonLimit` (setting, default 60; **Verified**, `FUN_14043acf0`: the list is per bolt mesh, the test is count > limit, the new bolt included)
the landed bolt with the longest flight time (`Harpoon +0x60`, summed per flight frame in `FUN_1404380e0`; the first of equals) goes. In a character (`FUN_1406508d0` -> wound record -> `FUN_14052bfa0`): every hitting bolt sticks, attached to the
struck part's `bone name` (or `bone name 2` half the time, `FUN_140649fd0`; the root without the bone) at 0.6 x a random vertex of the body on the
bolt's side (back when it flew the way the character faces), keeping its world orientation in the bone's frame; no timer, cap or `harpoonLimit`;
all go at once on the first first-aid update that finds no open wound record (**Verified**, decompile: `FUN_14064d800` sets the character's clear flag `+0x68` whenever its wound list `+0x178` is empty, the patient alive and the kit null or of the patient's kind; the per-frame character update `FUN_140538d30` then calls `FUN_14052bc10`, which recycles every bolt in the list `+0x50`) so not at the end of bandaging, and not while wounds are being closed (bolts hit open a wound, so they stay until the last one closes), or when the appearance reloads (**Observed**: other callers of `FUN_14052bc10` are vtable slots, not checked); not recoverable. Meitou: the debris
renderer draws them (in flight interpolated between ticks); a stuck bolt sits 2 units back along its flight from its bone's origin (engine choice for
the random vertex), not saved.
Meitou `tracers` switch (default; Faithful: none, as the game): a semi-transparent streak behind each drawn bolt in flight (`GameHost.AddTracers`, drawn by
`ParticleRenderer.Tracers` with the particles), white and unlit, 0.2 s of its flight long (at most 500 units; a mod's bolt can set its own
length, `ModBolt.TracerLength`), never back past the muzzle; when the bolt sticks or goes, its tail
flies on into the stop point within 0.15 s. Needs the particle renderer: nothing shows with `--no-particles`. Not a base-game behaviour!

### Shot origin and flight collision

**Observed** (decompile and disassembly). Origin: the fire gate (`FUN_14043aee0`) refreshes the gun (slot 2 `FUN_1404351f0`) from the crossbow's scene
node in the shooter's `hands` (`Bip01 Prop2` with the attach offset; without built meshes the character's position + (0, 10, 0)); the muzzle (slot 9
`FUN_140434fc0`) is that node's world position + its orientation x (`barrel pos Y`, `barrel pos Z`, 0), the place of loaded bolt 0 (base game: (-1, 5.9, 0),
Spring Bat (-1, 1.75, 0)). The direction is normalise(aim point - muzzle) (slot 12), the aim point the target's `Bip01 Spine2` (`Bip01 Spine1` for animals, **Verified** `FUN_140436d10`)
plus a lead of target velocity x distance / `shot speed` (first order, **Verified**; Meitou: `RangedTuning.AimHeight` 13 scaled by hull height relative to a 17-unit human hull for upright people, and the click hull's vertical middle for animals and lying bodies), tilted by `randomDeviant(random x deviation)`. Flight: each frame a ray from the bolt along its z on the physics
thread (raycastClosestShape, group mask `0x087fde47`, read one frame late); a hit counts within 2 x the step. Groups tested: 0 and 1 (0: the characters' click hulls, below),
2 terrain, 6 and 14 foliage, 9-12 building floors, 15-18 stairs, 19-22 furniture, 27 unwalkable roofs; not ragdolls, items, doors, interior hulls or
passable parts. The shooter is skipped (`FUN_1400cd0b0`). The flight tests only what the physics scene holds: `FUN_1404380e0` has no case for
collision not there yet, and a zone's buildings are in the scene before the zone loads ([zone loading](game-loop.md#zone-loading-and-collision)).
Meitou: the simulation fires from a fixed point 15 up and 8 ahead (`RangedTuning.Barrel*`, measured
from the posed muzzle) and tests the click hulls, the terrain, the buildings' and map features' collision and, as the flight mask, the
foliage's own collision (`SolidHits` with `foliage`: rocks and trunks with a collision file and walkable foliage, groups 6 and 14, not the posts a
mod's bodies get for cutter-only trees; a bolt that meets it lands as on a building), passing collision still
being read ([ranged](../simulation.md#ranged)); the renderer draws a new bolt from the shooter's posed
muzzle and closes the gap to its simulated flight over 150 units (`GameHost.LaunchBlend`).

### Line of fire and the hit shape

**Observed** (decompile; functions cited). **Hit shape**: every character has a click hull, `CharMovement +0x3b0` (`clickHull`, KenshiLib 1ce4a16), a `PhysicsHullT` built by
`FUN_140661a70` → `FUN_1404ccb50`, whose physics side (`PhysicsHullT` slot 6 → `FUN_1407e32d0`) is a kinematic PhysX actor (body flag `0x80`) with one box shape of default flags and
collision group 0. Half size = (`hull size X`, `Y`, `Z`) of the RACE × 0.5 × slot 0x390 (1 for people, an animal's size), Y also × the appearance's `characterHeight` (`+0x184`);
while the prone state (slot 0x368) is not 0 and `+0x2f8` is not 2, Y = max(X, Z) first. The box sits on the feet (shape offset +Y half) and only its position follows the
character (slot 5: `moveGlobalPosition`), so it is not turned. The posture setter (`CharacterAnimal` slot 110) rebuilds it on a change to or from upright; a whole-body or carry
ragdoll request removes it (`FUN_1405d0db0` → `FUN_14065fe40`) and the end rebuilds it. Base data (**Verified**, probe of the merged RACE records): people 5 × 17 × 5 (fishmen 5 × 20 × 5),
bonedogs 10 × 15 × 10, spiders 25 × 22 × 25, Leviathan and Big-Bones 75 × 90 × 75; fcs.def's default 5 × 20 × 5 ("size of the click hull"). `characterHeight` is set by
`FUN_14052e6c0` (age × `Height` / 100 + `Leg length` / 100 − 1) and `FUN_1405334d0` (`Height` / 100).
**Rays** are queued (`FUN_1404ccd00`, two buffers) and run on the physics thread (`FUN_1404cc460`): `raycastClosestShape` over all shapes in the mask, unbounded (`FLT_MAX`); a request
still running answers "pending". **Line of fire** (`FUN_140437ad0`): from the muzzle along the aim direction, mask `0x87f9e07` (groups 0–2, 9–12, 15–22, 27). Pending: hold. The first shape met names its object by
the shape's handle: a character that is not the shooter and not an enemy (`Character::isEnemy` slot 0x3e8, disguises counted) holds (2); any enemy, the target or another, fires (1);
another object (a building) blocks (0) unless the shooter is nearer the target than the hit point (feet to feet, `FUN_1404346d0`); a shape without an object and no hit at all
fire. The terrain is such a shape (`FUN_1407eaf90`: heightfield, group 2, no user data and no handle set), so a hill in the way fires into the hill. So packed ranks hold: a rear rank's line runs into the front rank's hulls (5 wide, 6 apart in Meitou's battle) unless they stand aside.
Door parts (group 5, [collision](../formats/collision.md#collision-groups-observed-fun_14055f6e0-and-the-loaders)) are in neither this mask nor the flight's, so a shut gate
stops no shot: **Verified** with the harness on 1.0.65 (#2949's save: a crossbowman inside a player outpost's closed, locked Defensive Gate IV, ordered
to attack a slaver outside it, shot through the gate, hit for 79 and gained Crossbows XP). Meitou: the same (door parts are not in `SolidHits`);
the Fixes option "Gates stop shots" (off by default) makes a shut gate's leaf stop them ([optional fixes](../optional-fixes.md#shots-through-a-closed-gate-2949)).
**Turret's mount** (**Verified** by decompile; names from KenshiLib's exports): the ray request (`FUN_140435b40`) asks the gun whether the first shape met is a building
(object kind 0) whose handle equals its turret's mounted building (gun slot 11 `GunClassTurret::didThisTraceHitOurMountedBuilding` `FUN_140438050`; the turret is gun `+0x128`,
`TurretBuilding::getMountedBuilding` returns `+0x478`, the saved `mounted` handle). Then a second ray (`FUN_140434750`, same mask and direction) starts from gun slot 10
(`FUN_140435040`): barrel node + orientation × unit(gun `+0x90` = (0, `barrel pos Y`, `barrel pos Z`), `FUN_14043baa0`) × 50 (`DAT_141683170`), and what it meets decides
as above. The shot (`FUN_14043a730`, **Observed**, decompile) asks slot 11 again of the gun's first ray (`+0x80`) and, when that met the mount, starts the
harpoon at the same slot 10 point instead of the muzzle, the height factor taken from there; so a turret on a wall or roof shoots over its own parapet, its
bolt skipping whatever lies between the muzzle and that point. Meitou: `CombatSystem.TurretLineOfFire` (the line and the shot's start), `TurretRig.RecastFrom`;
the mount's collision (`IRagdollEnvironment.BuildingTriangles`) tells it apart from other buildings at the hit point.
**Walls without collision above the knee** (**Observed**, headless probe of #1557's save): the base game's Metal Wallhouse has wall collision only in
`Metal_Wall-House_BASE-COL.xml` (boxes reaching about 15-17 over the base); its exterior and fill wall parts have no `xml collision`, so a line of fire
at chest height from outside passes in most directions. Collision comes only from `xml collision` ([collision](../formats/collision.md)), so the
original shares the gap. Meitou fix (Fixes page `Shots into buildings`, on by default; `CombatSystem.IndoorTargetsNeedSight`): a turret scores 0, and
does not fire at, a target inside another building or on another floor of its own (`Indoors`) that the gunner's senses did not see at the last look;
a crossbowman treats such a target as blocked (it closes in). Off: the line of fire alone decides, as the game does.
**Closing ray** (`FUN_140438c70`, state 1): from the muzzle along (target feet + 5 up) − (own feet + 5 up) (read through the decompiler's garbled Ogre operators: the feet-to-feet
line), mask `0x87f9e04` (no characters); it passes when it meets something
farther from the shooter than the target is. Meeting nothing does not pass, so on open ground a walker goes on until its path fails or the planner turns it to melee.
The terrain is met wherever a zone is loaded, so far hills behind the target count too: Meitou looks two zones on (#4533; at 2000 units 19% of modelled
walks to a target 600 off on the Leviathan Coast came within 100 of it, two zones on 14%).
Meitou: `CombatSystem.HullHalf`, `HitHull`, `LineOfFire`, `ClosingRayPasses`; a down character (knocked out or dead) keeps a lying hull, height max(X, Z) as the prone rule, standing in for the ragdoll bodies the original's bolts would strike (how they do is **Unknown**); a carried one has none, awake too (every pick-up requests CARRY_MODE, [ragdolls](ragdolls.md)).

### Arms

**Observed** (decompile and disassembly). The medical object (Character +0x458) holds two arm-usable bytes, right +0x5bd and left +0x5be, set every tick
(`FUN_140649320`): an arm is out when a part whose `collapse part` has its bit (2 right, 4 left) is a stump or crushed, or is down (flesh - stun + rig < 0;
`FUN_140644450`); an original or fitted prosthetic limb passes. Planner conditions 38 `hasOneWorkingArm` (either) and 161 `hasTwoWorkingArm` (both;
`FUN_140998470`, `FUN_1409984d0`). Weapon categories 3 Heavy, 6 Bow (every crossbow, `FUN_140898c90`) and 8 Polearms need both arms; the rest only the right
(`FUN_1409991d0`, weapon choice `FUN_1405c97a0`). Without both, the shooting gate (`FUN_1407f2840`) fails: attack orders stay melee (`FUN_1407f9e20`) and the
Shooting tasks 262/263/266 (condition 161) are not planned; an arm's change puts the held weapon away (`FUN_1405cc230`): a two-arm one on either arm, another
when an arm it needs is out. The melee weapon drawn (`FUN_140345c10`; hip and back are the first item of the `hip` and `back` sections, `FUN_140747c30`,
`FUN_140747e00`): right arm out, none (fists); right only, the back one unless its `skill category` is 3 (Heavy), 6 (Bow) or 8 (Polearms),
else the hip one (`Fighter.NeedsBothArms`); both, the back one unless it is a crossbow, else the hip one, and [indoors](#indoors) the hip one with
the better `indoors mod`. Meitou adds one exception for its worn unarmed weapons ([characters](../characters.md#worn-unarmed-weapons)). **Observed**, not
built: in a melee with the left arm out the original draws the hip weapon even when the back one needs one arm only. Meitou: `MedicalState.ArmWorks` (also carrying and swimming); `Fighter.Weapon` takes back or hip by the arms each tick
(`Fighter.SetArms` in the combat Act, a change redraws), the appearance gives the first hip and back weapons both mesh sets (`WeaponShown.Back*`, snapshot
`BackDrawn`); the crossbow needs both arms (`CombatSystem` ranged switch) and the planner conditions read them.
A two-arm category at the hip with one arm: **Verified** (`FUN_140345c10`, `FUN_1405cc230`, `FUN_1405c97a0`) the drawn-weapon choice never tests the hip weapon's category (only the *back* weapon of
category 3, 6 or 8 is dropped for the hip one in `FUN_1405c97a0` when an arm is out), so a hip heavy weapon or polearm is drawn again after an arm is lost; `FUN_1405cc230` only sheathes a held category 3/6/8
weapon at the moment an arm changes (the change's mask bit 2 with the left byte clear, bit 4 with the right byte clear). Meitou: the hip weapon with the left arm out (`Fighter.Weapon`), and on an arm's change a block
in progress ends when the weapon goes (`CombatSystem.Act`, step 1). **Drawing is not timed**: equipping (`FUN_140346c30`, the Equipping weapon task 6 / 264, planned before Attacking 227, whose list needs
`hasWeaponEquipped`) sets the weapon in hand at once through Character vfunc 0x3d8 (the hip/back mesh refresh `FUN_1405cbf90`) with no wait for a clip, so a fighter never swings sheathed. Meitou: `Engage`
and `StartAttack` set `DrawnWeapon` to the weapon of the hand before a swing, and `CharacterAssembly.RefreshEquipment` and the arms' change update a weapon already drawn (a weapon picked up or lost in a fight left it stale).
`DrawnWeapon` holds the animation kind the clips are matched with: a crossbow is `1 handed`, and so is a melee weapon animating as no skill class
(category 6, 7, 9 and up, or an override to one). **Verified** (disassembly): the original asks the item in hand (Character `+0x2f8` vfunc `0x3c0`)
whether it is a crossbow, through Item vfunc `0x2d8`, which returns null for a WEAPON (`FUN_1408a52c0`) and the item itself for a CROSSBOW
(`FUN_1408aa180`); planner conditions 5 and 156 (`FUN_140596a30`, `FUN_140596a70`) and the HUD's display mode (`FUN_1408840d0`, mode 2) read it so,
and the display mode's fists test reads the category (CharStats `+0x1f0` = 5). So a WEAPON of any category, 6 and 7 included, is never the drawn
crossbow, while its current weapon type is its `skill category`. Meitou marks a person's such weapon apart (`WeaponKinds.MeleeMark`,
`CombatSystem.MeleeDrawn`): the crossbow tests (those three, the in-hand crossbow meshes, the Hold exemption) answer as for a melee weapon, and
`CombatSystem.HandCategory` answers the weapon's `skill category` (no Current Skill label for 6 or 7). No base weapon a person can hold animates as
no skill class: of the 48 WEAPON records of the base data and its three bundled mods only the 12 creature weapons (categories 9 to 20) do, and
nothing but ANIMAL_CHARACTER `weapon` and one unreferenced manufacturer names them (**Observed**, a scan of the four files). An animal's natural
weapon of a creature category keeps the plain kind, so those tests read it as a crossbow; the Swamp Turtle's, drawn from a manufacturer,
is a person's weapon of a skill class, whose kind is not the crossbow's.

### Unknowns of the ranged path

**The ranged-or-melee switch** (**Observed**; no single function decides it). The Ranged order button sets a per-character flag (Character `+0x450` object `+0x129`,
`FUN_1405caa50` id 0x11, from the panel's click `FUN_140721550` through `FUN_1407f3880`). The shooting gate `FUN_1407f2840` needs it, then both arms working, a ranged weapon in the
hands or at the back, and `vfunc 0x368` of the character zero (the player-side test `FUN_1405caa50` also uses). Where the gate holds, the player's attack orders (5, 0x10, 0x3d) become
the shoot orders 0x106 / 0x107 / 0x10a (`FUN_1407f9e20`), i.e. the Shooting tasks 262 / 263 / 266 ([ai-tasks](ai-tasks.md)), whose list A needs `!iAmBeingMeleeAttacked immediate`,
`hasTwoWorkingArm` and `hasWeaponEquipped`; where it does not, attack orders stay melee. The attack-on-sight post and area test `FUN_140598630` skips its 80 / 140 unit melee
reach limits when the gate holds, so a Ranged-on crossbowman engages from afar (Meitou: `Orders.RangedExempt` in `AggroSystem`; a crossbow on the hip, a crouching or one-armed holder does not skip it). Nothing switches back by the target's distance: melee comes from the planner
dropping the Shooting task when a threat is within 40 (`immediate`, [lifecycle](#fight-lifecycle-and-orders), which also has the shooting desire). Meitou: `CombatSystem.ChooseMode` follows that (crossbow unless dry, crawling (the gate's prone test) or a threat
is within 40; never with the flag off; NPCs always on). The Shooting rows' desire reads the flag too; the `CharStats` constructor sets it on for every character (the +0x128 dword = 0x100), and only the player's standing order and the save change it, so NPCs are always Ranged. **Reload survives a fight flip** (**Observed**, decompile: the task end `FUN_140437470` and the target setter `FUN_1404371f0` do not touch the controller's reload flag/timer `+0x74..+0x80`, only `FUN_140437ce0` does): a target lost and found again, or a switch to melee and back, resumes the reload where it stood. Meitou resets only the aim state (#193). A shooter whose line has a friend in it holds fire for ever (`FUN_140437ad0` result 2, **Observed**): a 100-strong block mostly stands loaded and blocked, as vanilla. Other unknowns: the reload animation against the timer (the timer paces the shots, so only the clip's look is open); whether the crossbow's bleed and target multipliers and the armour's `ranged skill mult` do anything; how NPC crossbowmen get their bolts.
(The trigger flag `+0x34` is set by the controller tick itself every tick, so a shot leaves in the frame of its decision: [Turrets](#turrets), **Observed**.)

## Unknowns

- The roles of hunger and "fed" in recovery (the `+0x60`/`+0x64` pair is the hunger level and stomach buffer, [character-stats.md](character-stats.md#hunger-and-starvation)). KO wake-up and the KO point: [character-stats.md](character-stats.md#blood-and-ko).
- Whether the decompiled maths matches in-game numbers: nothing has been compared in play.

## Expression reference

- Combat: `lerp(t, a, b) = a + (b - a)·t`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Turrets (**Observed** from `GunClassTurret`, `TurretBuilding`, `Task_UseTurret` and the ranged controller; damage loader **Verified**; GUN_DATA and turret BUILDING fields **Verified** by a probe of the install)
- AI (**Observed**)
