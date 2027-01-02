# Character animation

Original AnimationClass/race records, Ogre skeletons and body-shape binary research. Tables and
expressions retain scopes; [skeleton](formats/ogre-skeleton.md), [characters](characters.md),
[stats](game/character-stats.md), [combat](game/combat.md) own related facts. Runtime AnimationLibrary/
AnimationMask/AnimationSystem and CharacterShape use data; renderer consumes named layers.

## Clips and layers

Race/animation-source skeleton links supply clips, definitions and masks; normalize names and
attach to the intended skeleton rather than choosing a clip from another race by name alone.
Startup preprocessing, priorities/selection flags, movement speed, combat footwork, root-motion,
turn/head-look, hit/KO/get-up and breathing/wound overlays have different consumers. Keep the
original lower/upper/whole-body layering and additive/average semantics; do not translate every
clip as a whole-body override. Advance one-shots through fades; loop durations and root tracks
must agree with movement. Missing clips/lengths use explicit fallback, not original-parity claims.

Hit reactions: the six ANIMATION records with `stumbles` all relocate; their `Bip01` track is the knockback
(**Observed**, root displacement of the base-game clips in world units): `mid blow light` 1.13 s ~10 back,
`mid blow` 4.63 s peak 18 back (~45%) ending 4 back, `back blow light` 0.67 s ~0, `back blow low` 1.47 s 17.7
forward, `mid blow drop` 6.57 s ~4 back, `back blow high` has no clip. When they play: [combat.md](game/combat.md#hit-reactions).

### Clips a body lacks

**Verified** (layer manager update `@ 1405b5c30`, with `FUN_1405b3090` / `FUN_14051caa0`): a layer whose animation the character's entity does not have (`hasAnimationState` false) is deleted before the weights are summed or scaled, so it takes no weight from the other layers. **Observed** (the base game plus a large mod list, rigs of the humanoid races): ~8 ANIMATION records resolve on no humanoid skeleton, e.g. `Block pole bottom` and `GROUNDED_BlowBack_Chest low`, whose clips only a mod's female animation file holds, and `stand 1 sword lefty`. Meitou: the renderer finds no layer for them, so before this a wanted one took the whole body half's weight (`Publish`) and the body stood in the binding pose until it ended. `AnimationSystem.Plays` (`CharacterRigs.Plays`, cached per appearance) drops such wanted layers, and a technique or hit reaction the body cannot play is not started (it stays in its stance; the combat system still holds it for the clip's length).

**Observed** (static reading of the swing update `FUN_14060a590`, not run in the original): an attack whose clip the entity lacks still lands. The technique layer's progress (`FUN_1405b4bb0`) reads 1.01 (`DAT_1416c114c`) once no layer of that name is left, so the blow count (`FUN_140666520`) passes every blow, the impact check runs on that update, and the clip-done test (`FUN_1405b4c00`: no layer is done) ends the swing: no motion and the blows at once. Meitou holds the swing for the clip's length (1 s for a clip no skeleton has, `AnimationLengths.Of`) and lands the blows inside it (engine difference).

### Clip times between ticks

Engine choice (`CharacterPoseBlending.LayerTime`): for looping clips (`AnimationLayer.Loops`), the host draws a layer's clip time from the last snapshot's towards this one's by the way round the clip (by the layer's
length) whose advance is nearest to what the clip plays in the game time between the two snapshots (at its record's `play speed`; a second a second for a movement clip, `AnimationDefinition.IsStrafe` among them, or one without a speed), so a loop that wraps keeps moving through its end, forwards or backwards (the combat shuffles and side step have negative play speeds, so their time falls
through 0 once per cycle); a time that did not move stands. Between two ticks that is the shorter way round. A replica's snapshots are a send apart, 10 ticks at 5x
([replication](replication.md#transport-and-fan-out)), where the shorter way round plays a clip backwards once it advances over half its length: **Observed** (a new game's start
character running, its layers read every 10 ticks with the control channel's `anim-layers`) the run clips are 0.567 s long and advance 0.261 s in 10 ticks, the jog clips 0.8 s and
0.368 s. Over such a span a clip with a negative play speed and a length under twice the span is drawn forwards; non-looping one-shots (`Loops = false`) never wrap across `Length`, and one that restarts near 0 is left unpaired (`MatchedBefore`) so its old pose cross-fades into the start instead of rewinding. Taking the new time at the wrap held the pose for a tick, or swept the whole clip in one tick when the time ran backwards.

Layer weights between ticks (`CharacterPoseBlending.BlendLayers`): the host interpolates the **whole** weight vector of the last two snapshots. The renderer adds layers up without normalising (the rest of
the weight is the binding pose) and the simulation keeps each body half's weights at a total of 1, so a layer that is only drawn while it exists in the current snapshot drops the total for the
span after it fades out (a gait change: `jog lower` leaving at weight ~0.25) and the pose lurches towards the binding pose for a frame; a new layer drawn at its full weight from the start of
the span has the same fault. A layer new this tick fades in from 0, one gone fades out to 0 at its last clip time, keeping its place in the layer order. **Verified** (probe of the drawn
bone palette of a running character at game speed 0.1, 560 moving frames): 6 such pops of up to 1.7 units a frame (hand, foot) before, none after; invisible at speed 1 only because one tick lasts 33 ms.

### Layer managers

**Verified** (decompilation; Meitou `AnimationSystem.BlendStep`, `Publish`). `AnimationClass` slot 6 (`@ 1405b68c0`) runs each frame: slot 7,
slot 8 (the drawn node turns toward the character's facing by at most 2 rad/s × dt, × 5 unless `+0x244` is 1, slerping when the gap is larger,
`@ 1405b24e0`), the phase (`+0xc8` += dt × `+0xcc`, wrapped to 0..1), then three of the five layer managers built at `@ 1406216b0`, whose
rate is CONSTANTS `animation blend rate` × 2, 1.25, 1, 0.5, 0.5 (`@ 140636dc0`). Manager 1 is normalised to 1, manager 0 to 1 minus the weights
of manager 1's flagged (`+0x5c`) layers, manager 2 not at all: lower (×2), upper and whole body (×1.25), overlay (×1); this mapping is
**Observed** (from that order); **Verified** for record clips (`FUN_1405ba280`, `FUN_1405b7540`): the ANIMATION record's `layer` picks the manager, `lower` 0, `overlay` 2, two other
names 4 and 3, `all` and anything else 1. A layer is flagged +0x5c when its record is `is action` or `layer` `all`, a technique's when it is not a plain block (**Observed**: `FUN_1405b5270`
computes that value; that it lands in +0x5c rests on a reading of the stack arguments, backed by manager 0 giving way only to manager 1's flagged, whole-body, layers). Per manager (`@ 1405b5c30`), with an active and a fading-out list:
- a fading layer's time advances only when it loops (+0x5d); a fading one-shot stands still, except a block replayed by `FUN_1405b7600` (+0x62), which plays backwards (**Verified**;
  Meitou: `AnimationSystem.RunsFading`, `FadingTime`, the block at its last forward rate, `Layer.Rate`). A defence start (`FUN_140609290`) first moves manager 1's flagged layers to the fading list (`FUN_1405b36f0`).
- a fading layer falls to 0 at the manager rate; an active one moves toward its target at the manager rate × its play rate (`+0x40`) clamped to 0.5..10
  (`@ 1405b1630`; instant on the first update). Techniques pass `playRate × animSpeedMult` (`FUN_1405b7800` / `FUN_1405b7600`; Meitou `CombatView.PlayRate`). The play rate of movement clips is signed (F × play speed × signed speed), so a clip with a negative play speed
  (the combat shuffles) takes the 0.5 floor going forward and its true rate backing off; Meitou `BlendStep`. What the play rate (`+0x40`) of a synched movement clip is was not traced: Meitou uses
  F × play speed × speed;
- before stepping, when active weights are positive and under `total - fading`, they scale up to `total - fading`; after stepping, active weights are clamped down to `total`, and when both active and fading layers exist on Manager 0 or 1, **fading weights** scale in-place to `total - active` (split evenly across fading layers if their stepped sum hit 0 while `active < total`, `@ 1405b5c30` lines 243-280, **Verified**; Meitou `AnimationSystem.NormaliseWeights`, `Fill`). Thus a newly started combat clip ramps smoothly from 0 instead of snapping to `total - fading`, and a cross-fade always sums to `total`.
- times: a synched layer's (`+0x5e`, checked alone without testing `move speed`, `@ 1405b173e`) is its clip length × frac(phase + `synch offset`), others advance by dt × play rate, wrapping or clamped (`@ 1405b1700`).
- the phase rate `+0xcc` is written only by the lower movement pick (`@ 14051d8e0` through `@ 14051d000`) as S × F × Σ(`play speed` × normalised weight) over **all** its candidates, synched or not
  (**Verified**), and kept otherwise: standing out of combat or under a whole-body technique nothing rewrites it, so a walk fading out goes on stepping at its last rate; the combat stance runs the pick every frame, so
  standing in it the rate is 0. F = `@ 14052bad0` = appearance `+0x188` divided by the race scale (vtable 0x390); `@ 14052e6c0` writes `+0x188` = 2 − H (H = Height × g + Leg length − 1, **Verified**), so a
  human's F is Meitou's 2 − H. Meitou: `CharacterAnimation.PhaseRate`, `AnimationSystem.Settle`. The planted foot of a clip moves at 0.4 to 0.73 of the ground speed by the data's `play speed` (measured against the
  skeleton clips, **Observed**), and the rate formula is the original's, so the original slides alike; no stride correction exists in the code read.
- layers: both managers' lists are vectors that double when full (`@ 1405b5270`): no cap was found (**Verified**); Meitou keeps up to `CharacterAnimation.MaxLayers` 16 (engine choice; a base-game fight needs 5).
- root motion (`LayerMgr::update` `0x1405b635d..0x1405b6375`, `AnimationClass::update` `0x1405b68c0`, **Verified** disassembly): extracts a single relocating layer unweighted (weight 1.0, active preferred over fading) and rotates by the drawn node orientation (`DrawYaw`), never scaling animal root motion by `ScaleK` (`AnimationSystem.AdvanceLayers`, `Relocate`, `UpdateAnimal`).

### Speed the animations see, and the drawn facing

**Verified** (`CharMovement` update `FUN_14065ffa0`, movement spec): the speed S an animation is chosen and played by is the **measured displacement** of the physics
step over dt (capped at the character's max speed, `+0x19c`), not the commanded velocity; in the fight steering it is rotated into the facing's frame
(forward signed, side = minus x). Meitou: `AnimationSystem.Act` takes the commanded velocity no faster than the character really moved this tick, so a walker held by a wall
or a crowd does not run on the spot (it is never taken faster than commanded; pushes by neighbours are not added).

**Verified** (`AnimationClass` slot 8 `@ 1405b24e0`; constants 2.0 at `1421682ad0` and 5.0 at `141685340` read from the binary): the drawn node does not take the facing
at once. Each frame it slerps towards it by at most a half-angle step of 2 × dt in the combat stance (flag `+0x244` = 1), 10 × dt otherwise, so the body turns at
most 4 rad/s (229 deg/s) in the stance and 20 rad/s out of it; an imprisoned character (`+0x2f8` = 1) takes it directly. Meitou: `CharacterAnimation.DrawYaw`
(`AnimationSystem.FollowFacing`, published as `CharacterSnapshot.DrawYaw`, used by the host for the drawn facing); a carried, held or down character takes the facing
directly (engine choice). The movement's own turn rate stays an engine choice (`MovementSystem.TurnRate`).

### A carrier

**Verified** records (rebirth.mod, by probe): `carrying left arm only` is an overlay clip with `override L arm` and every other bone deleted, `stand carrying left` an overlay with `override L arm`,
`walk/jog carrying left` upper clips with `override L arm`; `shoulder lift left/right` play speed 2.

**Verified** (`FUN_140520000`, `AnimationClassHuman` vtable `+0xf0`, run every frame right after the normal update `FUN_1405b4770` -> `FUN_140520500`): a character whose carrying-left state byte (`+0x21e`) is set plays the record
named **`carrying left arm only`** (`carrying right arm only` for `+0x21f`), looked up by name (vtable `+0x18`) and played on its own layer (`FUN_1405b7ac0`), and marks that arm busy (`+0x301` left, `+0x300` right). Nothing in the
function tests combat or a technique, so a carrier has the arm-only overlay on the body in the stance, walking, under an attack, and the overlay is the one the idle pool never needs to draw. Meitou: `AnimationSystem.CarryArmClip`, added for
every carrier that is not down. Meitou does not play it. The idle update `FUN_14051d3b0` returns at once while a technique runs. The
combat guard pick `FUN_14051da80` removes overlay candidates; its upper candidates must carry the carrying flags (`sword ready (carry)` in rebirth.mod). A carrier fights with the right hand (the carrying records need `has weapon L` NO).

### Injury holds

**Verified** (`FUN_14064da70` medical tick -> `FUN_14064a100`; `FUN_14051f9f0` stores the result at `AnimationClass +0x268`; `FUN_140520000` plays it; `FUN_14051fe60` filters). LOCATIONAL_DAMAGE `pain anim` is a
reference to an ANIMATION record (`hand2head`, `hand2chest`, `hand2stomach`, `hand2shoulder`, `hand2leftshoulder`: overlay layer, loop, `play speed` 0 so a still pose, not idle, `uses left arm` / `uses right arm`, `override` of that arm, `delete below waist`) whose first value is a
threshold in per cent (60; stomach 65). Each medical tick every part with the reference and a health fraction (`+0x60`, [stats](game/character-stats.md)) **below** threshold x 0.01 enters a set of (record name, fraction) ordered
by fraction ascending, one entry per distinct fraction. **Verified** (probe of the `LOCATIONAL_DAMAGE` records in the base game and in a 662-entry load order, 657 of its mods found): only Head, Chest, Stomach, Left Arm, Right Arm, the two animal forelegs and three robot parts (Ocular Sensor Array, Central Power Core, Engine) carry the reference; no leg part does, in the base data or in any mod, so no leg is ever held (the legs' `injury anims` list is the hit-reaction list, not this one).
Animals have no pain animations (`FUN_140646bb0` returns none when the slot `0x248` is set; the hit stores the part's name at character `+0x288`).

**Verified** (`FUN_140520000`, `AnimationClassHuman` vtable `+0xf0`, called every frame right after the normal update `FUN_140520500` by `FUN_1405b4770`, and before the combat upper pick `FUN_14051d660`, vtable `+0xe0`). For a character that carries nothing, whose category (`+0xf0`) is 0 and whose speed (`+0x180`, the measured speed) is 50 or less (constant `141683170`) it walks the set in order and plays the first record `FUN_14051fe60` accepts, on the overlay manager at weight 1: a record that uses the right arm needs it free and working; a record that uses the left plays as is when the left arm is free and working, else as its **`-R` mirror**
(record name + `-R`, e.g. `hand2head-R`) when the right is. Nothing else gates it: no test of sleeping, a bed, a cage, a pole, being carried (the carry action `carry me` uses no arm), being knocked out, or combat. The category is 4 (a swimming race in deep water) or 5 (prone, crawling) only when `FUN_140520500` reaches that point: it returns at once, category 0, in the combat stance (`+0x244` = 1), so a fighter in the stance passes the category test even crawling or swimming; a character running a named action (`+0x228`) keeps 0 too.
- **What makes an arm busy.** `+0x301` (left) and `+0x300` (right) are set from the hand holding a weapon (`+0x18d` / `+0x18e`, written by `FUN_14051c9c0` when a weapon is put in a hand: only the right hand is ever set) or from `FUN_1405b2e10` / `FUN_1405b2db0`: **any layer, fading ones included, of the upper manager** (entry 1 of the five at `+0xe0`, the one `FUN_1405b4770` and the layer play use for `upper`, `all` and unnamed layers) whose flag `+0x64` (left) / `+0x63` (right) is set. A layer takes the flags at creation (`FUN_1405b50f0`): from the record's `uses left arm` / `uses right arm` (`+0x9f` / `+0x9e`) for an ANIMATION (`FUN_1405b7540`, `FUN_1405b7ac0`), and **both set for every technique** (`FUN_1405b7800` passes 1 and 1 in the two stack arguments the wrapper `FUN_1405b6410` forwards as `FUN_1405b5270` parameters 10 and 11; checked in the disassembly at `1405b7924` / `1405b7929` and `1405b6481` / `1405b6489`). An attack, block or dodge therefore keeps both arms busy until its layer has faded out; every combat guard (the idle records with `is combat mode` 1: `guard 1`, `guard katana high`, `sword ready`, `MA idle1`, ...) has both flags too (**Verified**, probe of the base game and that load order), so a fighter in the stance holds nothing; the hold plays in a fight only through a clip with no flag, for example a hit reaction (`mid blow`, `layer all`, no flags) or the gap of a frame before the guard's layer exists. A weapon-in-hand clip (`jog upper sword`, `run upper katana`, `stand 1 sword`) uses the right arm only, so a hurt character running or standing with a weapon drawn holds with its left arm (`hand2chest`, ...) and one with the right arm hurt (`hand2leftshoulder`, uses right) holds nothing.
- The hold's own layer is on the overlay manager, so it never blocks itself; when the arms turn busy it is no longer requested and fades out like any layer ([layer managers](#layer-managers)).
- A prisoner: the prison pick (`FUN_140520500`) leaves the category at 0 and `stand pole` (layer `all`) uses neither arm, so a hurt prisoner holds its wounds over the cage or pole pose (**Observed**, decompile; #917 shows it in Meitou). The bed branch of `FUN_140520500` (`Character+0x2f8` = 1) plays the bed's clip (`sleepinbed`, layer `all`, no arm flag) and also leaves the category at 0, so a hurt sleeper holds too (**Observed**, decompile; no run of the original); Meitou plays it there as the game does. Fixes option **Prisoners hold still** (`World.PrisonPoseFix`, on by default) skips the hold while imprisoned.
Meitou: `AnimationSystem.AddArmOverlay` (the gate: not carried, not down unless in a bed or cage, category 0, speed), `AnimationSystem.PainHold` (the set and the arm test, a technique's layer counts as both arms), `BodyPartTemplate.PainAnim/PainThreshold`, `AnimationDefinition.UsesLeftArm/UsesRightArm`. **Verified** in the `--sandbox` (hero hurt on the chest to 55 %, `anim-layers` per tick, [agent playtest](agent-playtest.md)): in a fight the hold played at weight 1 through every swing before the technique rule (132 of 150 ticks), after it only on the one tick before the guard's layer exists.

### Head turning

**Verified** (decompile of `kenshi_x64.exe` 1.0.68). `Character::lookatPosition(point, fullBody)` (`@ 1405c9e70`, Character vtable `+0x3b0`) calls `AnimationClassHuman`
slot 23 (`+0xb8`, `@ 1405b8430`): it looks the record named **`head turning`** up by name (vtable `+0x18`) and takes the horizontal angle a between the body's facing and the way
to the point (Ogre `angleBetween`, negated when `(facing × way).y > 0`). Within ±90° (inclusive) it plays the record on its own layer (`FUN_1405b7ac0`, play rate 0, target
weight 1.0) and sets the layer's time to **(a + π/2) / π × 0.07** (`DAT_1416c0efc` = 0.07) and returns true; outside it removes the layer (`FUN_1405b3910`: to the fading list)
and returns false. With `fullBody`, a character that is not moving (`CharMovement +0x24` `currentlyMoving`) turns its body to the point (movement vtable `+0x38`) and then turns
its head; without, the body turns only when the head returned false. Animals: no `head turning` clip, so only the body turns.
- Data (**Verified**, probe): ANIMATION `head turning` (`12610-animation.mod`) is `layer` overlay in rebirth.mod (upper in gamedata.base), `play speed` 1, not looping, deletes
  below waist, both arms, root, tail and weapons, no override bones. Its clip (male and female skeletons) is 0.0667 s, 3 keys: 0 s Neck ~29° + Head ~33° to one side, 0.0333 s
  neutral, 0.0667 s Neck ~27° + Head ~43° to the other; posed on the female rig the head yaws +61.5° at 0 s and -69.2° at the end (**Verified**, `SkeletonRig` probe).
  So the head follows the angle continuously through ±90°; past 81° on the far side the time passes the clip's end (0.07 > 0.0667) and holds its last key.
- Blend (layer manager rules above): overlay manager, rate CONSTANTS `animation blend rate` (3 in gamedata.base) × 1; the held layer rises at × 0.5 (play rate 0 clamped to
  0.5), a removed one falls at × 1, its time held. The frame-end cleanup (`FUN_1405b3ae0`) drops a requested one-shot only once its progress reaches 1, so with no further call
  **the head stays turned** until a later look moves or removes it (**Verified**: the layer's time advances by dt × its own play rate, `FUN_1405b1700`, 0 for this layer, so its progress never reaches 1 below about 81°; **Observed** by the owner in play as a head "stuck" to one side, which the Fixes option `Head turns back` ends).
- Callers (**Verified**, every `call [reg+0x3b0]` site resolved to its task's vtable): `Task_TalktoPlayer` update `FUN_14034c7c0` (fullBody, every update: the walk-up to talk,
  shoos, a slaver's shout; `Task_PlayerTalkto` shares it), `Task_FollowAndTalk` `FUN_14034c240` and `Task_TownStalker` `FUN_14034c430` (→ `FUN_14033bd60` / `FUN_140340360`)
  only while not moving, `Task_InvestigateAlarms` `FUN_140354260` within 100 of the alarm (squared 10000, `DAT_14168dae4`), `Task_StandAtNode` `FUN_14034d7c0` (a node's
  look-at object), and the ranged target finder `FUN_1404374d0` (an unseen chosen target). **Observed**: no other caller of slot 23 than `@ 1405c9e70` among the `call [reg+0xb8]`
  sites; `hkbLookAtModifier` is only Havok Behavior class data, not used for this.

Meitou: the simulation publishes the point (`CharacterSnapshot.LookAt`, `LookTargets`: the Talk order's walk, NPC approaches, talk followers and stalkers standing, Shout and
Shoo jobs, investigators within 100; not hashed); the host adds the `head turning` pose per frame from the drawn place and facing (`HeadTurning`, `CharacterFeed.HeadPose`), so the
angle follows between ticks (the original sets it per task update). Engine choices: released (fading) while down, carried or in a ragdoll; not built: `Task_StandAtNode` (Meitou
has no node look objects) and the ranged finder's unseen target. With `FixHeadTurnBack` off, `HeadTurning` still drops the layer once nothing is looked at after a raw time at or past the clip's end (`2/30` s, ~81.4°, matching `SingleAnimation::update` `0x1405b17d3` + `FUN_1405b3ae0`). Fixes option **Head turns back** (`FixHeadTurnBack`, on by default, #3038) fades the head out once nothing is looked at at any angle.

### Combat upper body

**Verified** (`AnimationClassHuman` slot 28, `FUN_14051d660`): in the combat stance the upper body plays no movement clip; it holds one guard,
the idle candidate with the highest weight (speed weight × leg weight), the first in the record list's order on a tie (all guards tie at
standing speed; [boost-unordered](formats/boost-unordered.md)), chosen again every frame. A character counts as moving at any filtered
speed other than 0. Meitou: `AnimationLibrary.CombatGuard`.
A block (an upper-body clip with no lower-body tracks) played standing outside the stance (the running flag set, the fighter held at a distance) would leave the legs
unposed, as no idle plays under a technique: Meitou gives the legs the combat footwork's lower clip then (engine choice, `AnimationSystem.PickGait` `blockStanding`).

### Animation files

**Verified** (decompilation of `AppearanceBase::buildBody` `@ 140539020`, Kenshi's OgreMain): after building the body entity, the game
gathers the ANIMATION_FILE records of the race's `animation files`, then of the character's own record's, sorts them by the
`ushort` at GameData+0x2f8 (KenshiLib `createdIndex`: the load-order index of the file that created the record; **Observed** name),
highest first (`qsort`, comparator `@ 14052ba90`; ties are in no defined order), and for each takes `female animation` or
`male animation` by the appearance's sex, cuts it to the bare file name, and when the resource exists calls
`OldSkeletonInstance::addLinkedSkeletonAnimationSource(name, -1)` (a negative scale is Kenshi's per-instance link, at scale 1).
**Verified** (disassembly of `OgreMain_x64.dll`'s exports): `OldSkeletonInstance::_getAnimationImpl`, when the instance has links, runs
`Skeleton::_getAnimationImpl` on the instance itself first, whose own animation map stays empty (`createAnimation`, `addAnimation`,
`getNumAnimations` go to the shared skeleton), so the clip comes from the instance's linked sources in link order (first found wins);
only a name none of them has is asked of the shared skeleton (its own animations, then its links). A linked file's clip therefore
replaces the body skeleton's clip of the same name (Immersive non-combat animations: `sitting chair`, `sitting idle`, `sleepinbed`,
`sleeponfloor`). Tracks apply by bone handle, and a name already linked is not linked again.
The base game uses none (one ANIMATION_FILE, `base animations`, that no race names); mods add theirs to every race: in a
large modded install 355 of 573 ANIMATION clips exist only in linked files (**Observed**). Meitou: `AnimationFiles`,
`CharacterRigs.Rig(name, appearance)` (`SkeletonRig.Clip`: linked files, then the own skeleton's animations, then the skeletons its file's
animation links name, depth first: [animation links](formats/ogre-skeleton.md#animation-links)); `AnimationLengths.ForPerson` gives a
body's clip lengths and root tracks the same way (its race's and record's found files, then its sex's base skeleton, then the shared table; both
base skeletons and animal meshes/skeletons resolve by bare name through `find` first so mod-replaced files win, #3021), so
a synched clip wraps where the drawn clip ends; the name-only table (`Of` on the loaded table) keeps the base skeletons' clips and adds the
files' others. **Verified** (the install's `male_skeleton.skeleton` and `female_skeleton.skeleton` read with `OgreSkeletonReader`): of the clips
both have, only `guard5`, `stance3`, `ma 2strike` and `badpunch` differ in length (male 0.03 / 0.03 / 1.9 / 1.5 s, female 3.37 / 3.77 / 2.9 /
1.47 s).
Tie order: list order (engine choice). With `preprocess` set (default `true` in `fcs.def`, read at `@ 1408725d3`, **Verified**), the startup
preprocessing (below) also runs over the file's skeletons (`@ 140871f00`); the clips of a `preprocess = false` file keep their tracks and
override marks, and still take the runtime `relocates`. A mask is found by its record's exact string id when the layer names one
(`AnimationMask.Find`), and an enabled record wins over a `disabled` one of the same name, as the startup's handling of duplicate records
(`@ 140872120`, **Verified**).

**Observed** (workshop items 3148075501 `Many_Races_Animation_Patch.mod` and 3380056396 `CBT Many Animations to Multiple Species.mod`,
read with `FcsReader`): multi-race animation patches hold stub records under other mods' string ids, flagged new, every field at the
editor default: RACE stubs (1883 and 1267) with empty mesh, texture and ragdoll paths plus the `animation files` references, and in the
first 186 ANIMATION_FILE stubs with empty `male animation` / `female animation`. Their pages require them above the race and animation
mods: the later full records overwrite the defaults and the references stay ([merging](formats/fcs-mod.md#merging)). Loaded below, the
blank values win, in the original (an empty string or filename is stored like any other, `FUN_1406c9ce0`) and in Meitou: the packs'
files are no longer linked, so their techniques have no clip ([Clips a body lacks](#clips-a-body-lacks)), and the races draw
`human_male.mesh`. Measured in Meitou (the 102 files on hand of #650's 819, with More Combat Animation, Military Craft and Great Anims
added above the first patch): 268 of 446 enabled techniques resolve on a Greenlander's rig, 445 with both patches loaded first.

### Choosing candidates (`@ 14051d660`)

A weapon animates as its WEAPON `skill category animation override` unless that is 21 (the default), else its `skill category` (`Sword::Sword` `+0x238`, **Verified**;
9 base weapons override, e.g. cleavers, jittes, heavy polearms, the Topper); its skill stays its own. Meitou: `WeaponData.AnimationCategory` sets the weapon kind clips and
techniques match.

Verified (decompilation). Every selection (movement blend, idles, stumbles) runs the same filter over a list
of definitions and gives each a weight; zero-weight ones are dropped:

- `category` must equal the character's current category (CharacterAnimCategory: 0 ANIM_NORMAL,
  1 IMPRISONED, 2 SLEEPING, 3 CARRIED, 4 SWIMMING, 5 GROUNDED, 6 COMBAT, 7 ATTACKS, 8 RANGED, enum names
  from the FCS editor). Meitou plays category 4 in deep water ([water states](game/pathfinding.md#water-states)): `swim` (clip `swim2`), `swim carry`, `swim carry left`, `swim idle`;
  and category 5 while crawling ([forced crawl](game/ragdolls.md#forced-crawl)).
  The hit-reaction pick `FUN_14051f420` -> `FUN_14051d660` tests it too, against the class category `AC+0xf0` that `FUN_140520500` sets (4 in deep water for a swimming race, else 5 held down or crawling, else 0; **Verified**): a swimmer or crawler only gets stumbles of category 4 or 5, none if no record has them (Meitou: `AnimationStance.Category`). The stumble picker never reads `weather type` (`FUN_1405bbd40` files a weather record in the by-name and per-part stumble maps like any other, **Verified**), so such a record listing `stumbles` is a valid stumble (base data: the only weather-type record, a mod's `wind in face`, has none; Meitou appends them last as `WeatherCategory`, taken by no other selector).
- `is combat mode` and `stealth mode`: EITHER (2) or equal to the character's combat / stealth state (when the combat flag is set: [combat](game/combat.md#combat-stance)).
- `crouched` / `prone` (record byte +0x9c for crouched; `FUN_14051ec80`:110 compares it with `AnimationClass` +0x21c; the class's prone byte is +0x21d): both are written together by `FUN_14051dda0` (vtable slot 18); with both set crouched is cleared and "ANIM ERROR: crouched and proned" logged. Task_Crouch (27) sets crouched once its `squat T` clip has passed a progress threshold (`FUN_140346440`, threshold not read), Task_UnCrouch (28) and the end of many tasks clear it (**Verified**). The base data has no crouch task. Meitou: `CharacterCold.Crouched` feeds `AnimationStance.Crouched` (never with prone); nothing sets it yet, the task trigger is missing. The movement filter `FUN_14051d660` reads neither byte (**Verified**, decompile; no reader of `+0x21d` found in the animation class's functions): the category alone keeps the crawl clips to a crawler. So a character with a leg down swims in deep water: `FUN_140520500` sets category 4 before it looks at the crippled flag (#651; the reporter's original: limbless humans swim). Meitou: `FitsExceptLegs` still matches `prone`; the swim pick asks with the stance not prone (`AnimationSystem`), which gives a one-legged swimmer `swim` at its crawl speed 5 (**Observed**, scratch pick over the base data).
- Arms (`@ 14051d240`, **Verified**): for layer index 1 (upper **and** `all`, which keeps index 1) and 2 (overlay) the lower layer is exempt: `has weapon L` and `R` both YES mean exactly
  one hand holds a weapon; otherwise each hand's YES / NO must match what it holds, EITHER passes. For the same layers the weapon type held (5 = unarmed) must be a set bit of the record's weapon-kind
  mask, except that fists skip the test (`@ 14051ec80`). Meitou: `AnimationDefinition.ArmsFit`, `KindFits`, applied in `FitsExceptLegs`.
- **Speed weight** (`@ 14051d100`): with the current speed v (the character's forward speed, signed, below)
  and the definition's speeds times the race's scale g (vtable 0x390 on the character, 1 for humans):
  a ramp `r(v)` = 0 below `min speed`; rising linearly from 0 at `min speed` to 1 at `move speed` (just 1 when
  `min speed` < 1); falling linearly from 1 at `move speed` to 0 at `max speed`, 0 above; when `max speed` < 0.5 the
  falling line is followed past `max speed` too (`@ 14051cd10`): with a max of 0 it rises, so the fastest clip stays 1,
  and with a negative max (the backing-off `walk lower combat shuffle long BK`, −99/−10/−6) it is 0 at forward speeds. If both v and `min speed` are below −40 the weight
  is 1. A positive r is then sharpened: **w = 1 / (1 + e^(−10 (2r − 1)))** (so r = 0.5 → 0.5, r = 1 → 0.99995).
- **Leg weight**: the same ramp (without the sigmoid) over the health of the *more hurt* leg against
  `L/R leg damage min / ideal / max` of that side (left values if the left leg is worse). The loader forces
  min < 1 to −101 and max > 99 to 101, so a healthy-leg clip covers the whole range; a minimum under 1 makes the ramp flat 1 below the ideal (no rise), and a value and a minimum both under −40 give 1 outright (`FUN_14051cd10`, **Verified**). Idle picks (`@ 14051ec80`, `FUN_14051d180`) weigh each candidate `idle chance` x this ramp (a pass/fail range would not; the stance flag +0x9f gives 1 instead), keeping weights above 0. Meitou: `AnimationDefinition.LegWeight` and `AnimationLibrary.LegWeighted` (the idle caches hold the clips that fit apart from the legs).
  The idle draw `FUN_14051ec80` never comes back empty (**Verified**): with no record fitting it returns the first record of the idle list it was given (`+0x2c0`). The crawl idles' `-999` leg minimum is read as -101, so a leg past -101 % (a severed one; `HealthPart.Fraction` is unbounded) fits neither `crawl idle` and the pick was empty, leaving a stopped crawler in the bind pose (**Verified**: probe of the base data, no crawl idle fits a leg under -101 in any combat or stealth state). Meitou: `AnimationLibrary.CrawlIdles` then ignores the leg ranges and takes the first grounded idle that fits the rest, in data order.
- Only for idle picks (layer upper or overlay): `being carried` / `carrying left` / `carrying right` must
  match the character, and the weapon-type flags must include the equipped weapon's type; for unarmed (type 5)
  a clip that `has weapon L` or `R` YES gets weight 0.1 instead (hit reactions, `AnimationLibrary.Stumbles`, ignore `carrying left` / `carrying right` while keeping `being carried`, #4078).
- Finally the weights are **normalised per layer** (each layer's weights divided by that layer's sum,
  `@ 14051cde0`).

### Side steps

**Observed** (decompilation: `CombatMovementController::combatMovementUpdate` `@ 1402af1e0`, `combatMovementAnimationUpdate` `@ 1402ae1b0`,
`setupCombatMovementVariables` `@ 1402ae6d0`, `AnimationClass` slot 29 `@ 14051de70`, `@ 14051f3f0`; constants read from the binary).

- **Facing.** In the fight steering a fighter faces its target (`lookAtCharacter`) whichever way it moves, except in jog mode (body gap over 90,
  back under 70: [combat stance](game/combat.md#combat-stance)) or chase mode, where it faces its velocity.
- **State** `strafing` (+0x124): with the velocity in the facing's frame (z forward, x side), it starts when |x| / |z| > FORWARD_THRESHOLD
  (+0xf4 = 1.5 + 3r per character) and stops when |z| / |x| > STRAFE_THRESHOLD (+0xf0 = 1.5 + 2r), only when `strafeStateTimer` (+0x120) has run
  out; each flip sets it to 1 s. `canStrafe` (+0x126) is set to 1 at movement setup and never cleared (by the writes found); without it a strafing
  fighter would face its velocity. The steering also seems to keep only the velocity's side part while strafing and its forward part otherwise
  (decompile unclear; Meitou does not).
- **Animation.** Forward speed = z, side speed = −x (to the right) only while strafing, else 0; x is zeroed when |z| > 1 and |x| < 0.5. The side-step
  clip gets weight |side| / (|side| + |forward|) (the last value while the sum is ≤ 1, through a filter `@ AC+0x2b8`, times the movement layer's weight), the forward movement clips
  the rest; it plays at F × `play speed` × side speed (signed). Base data: `strafe lower` (layer lower, no `move speed`, rebirth.mod `play speed`
  −0.12, `strafe speed max` 999, combat only); `sidestep` is disabled and `strafe upper` removed. `strafe speed max` (999 on the blows, 99 on the guards, 0 on the walks) is only tested
  for > 0 when the lists are built (`FUN_1405bbd40`, **Observed**): such a clip goes to the strafe list instead of the by-name action list, and the value is never a speed.
  Only the base/animal class reads the strafe list (its first entry is the side step in a fight); humans fetch `strafe lower` by name. An animal's `strafe anim`
  is its side step only when none of its `animations` has `strafe speed max` > 0.
  Human side step (`FUN_14051fc60`, **Verified**): only in combat mode, the record named `strafe lower` from the race's by-name map (first lookup cached globally), weight 1 − the movement layer's, no stance fit test. Meitou: `AnimationLibrary.Strafe` looks it up by name.
- Meitou: `AnimationSystem.Strafe` and `AnimationLibrary.Strafe`; a fighter in its footwork (`CharacterCold.FaceSlot`) keeps facing its
  target while its path moves it (`MovementSystem`, the turn's speed cut skipped); the share is 0 below a total speed of 1 (standing; engine reading of the weight).

### Idle stance

Verified (decompilation). A human's animation object keeps its own idle: the `idle stance` of its appearance looked up by record name
(`@ 1405bd240` at creation, `@ 1405b9880` after an appearance change). Its idle pick (`AnimationClassHuman` slot 25, `@ 14051f230`;
animals' slot 25 is the plain draw) returns that stance when the character's category is normal (0), the record's `is combat mode`
and `stealth mode` are EITHER or equal to the character's, and the arm check `@ 14051d240` passes (a whole-body stance is index 1, so it is checked: a character with a weapon in hand does not
stand in the stances of the empty-handed, all `has weapon L/R` 0, but draws `stand 1 sword`); otherwise it draws from the idle list (`@ 14051ec80`, `@ 140523450`). The standing update
`@ 14051d3b0` re-picks when the timer (`idle time` seconds) runs out, so a fitting stance is held. Weapon kinds are not tested.
Base data (**Verified** by probe): the 8 stances are layer `all`, combat and stealth mode 0, `play speed` 0 (`squat` 0.01), clips 0.033 s:
the stance is a still pose, with [breathing](#breathing) over it. Meitou: `AnimationDefinition.FitsAsStance`,
`AnimationSystem.OwnStance`; a clip that never advances starts at its first frame (engine choice).

### Breathing

**Verified** (decompile and disassembly of `AnimationClassHuman` slot 32 `FUN_14051e150`, constants read from the binary): the out-of-combat pick
`FUN_140520500` calls it on its standing path (filtered speed exactly 0, no action, not in the combat stance, bed, cage or deep water; the combat pick
`FUN_14051d660` never calls it). It plays the record named `breathing noarms` (layer `overlay`, loop; `delete below waist`, `delete L/R arm`: spine,
neck, head, jaw and breasts only, clip 7.37 s) on the overlay manager at target weight 0.5 (a global initialised to 1.0, × 0.5) and play rate
0.35 + 0.1 × a random draw made once per process, not the record's `play speed`; `" noarms"` is appended unconditionally (`breathing` itself is
never played). The layer's `+0x58` is 0.95 where other callers pass 1.0. Further gates: animation
class byte `+0x191` clear (only ever cleared in the code found), character `FUN_1405c9750` false, character vfunc `0x360` (the leg-collapse test of
the cage pick) false, and vfunc `0x368` not 1. Meitou: `AnimationSystem.AddBreathing` on the standing idle path
out of the combat stance; the rate is drawn once per world from its seed (engine choice).

### In a bed or a cage

**Observed** (decompilation of the out-of-combat pick `@ 140520500`; `Character+0x2f8` 1 bed, 2 imprisoned, [carry-loot](game/carry-loot.md)). In a bed the sleeper's task (`Task_UseBed`: start
`FUN_140357d00`, every update `FUN_140347950`, **Verified** by decompile) plays the bed's clip as an action by name at rate 1.0 (`FUN_1405203b0` -> `FUN_14051eab0`: x the record's `play speed`), and the pick
leaves the bed alone while an action is set (`+0x210`). With no action running (nobody's task plays it: a body out cold in a bed) the pick plays the bed's functionality `animation` clip (field `+0x408`, `sleepinbed` in the base data) at weight 1 and a layer rate of exactly 0.1 (`@ 14033a1b0` hands the rate to the layer as is, it is not multiplied by the
record's `play speed`); an action in progress (`gotobed`) runs by the normal rules. In a cage the functionality supplies three clips, entry 0 of each list (`UseableStuff::UseableStuff` `FUN_1402a0900`, **Verified**): `+0x408` `animation`
(the Cage: `stand 1`), `+0x410` `animation KO` (`foetal`), `+0x418` `animation dazed` (`sitting dazed`). The pick: when character vfunc `0x30` (unconscious) is true, the KO clip at
rate 1.0; else `Character+0x51c` (`MedicalSystem::dazedOrAlert`, KenshiLib name **Observed**) at or under 0.05, or a leg-collapse state, gives `+0x418` at rate 0.025, at or under 0.2 `+0x418` at 0.5, else `+0x408` at 0.5; a running `stand 1` action is dropped first.
Meitou: any occupant held in a bed (`InSomething == HeldState.Bed`) plays `CharacterCold.OperateClip` as a held clip regardless of task (`PickBed` and `ResolveProxyHeld`, suppressing standing stumbles and combat techniques while held in a bed, #3692): an awake sleeper at the record's `play speed` (`sleepinbed` 0.01 in the base data, so only a mod's animated clip shows it: #3504), and one out cold or held awake on a non-`Sleep` task at that
flat 0.1 (`AnimationSystem.BedRate`); a prisoner (`CharacterCold.CageClips`) plays the KO clip while down, the dazed clip
with a leg down (engine reading of dazedOrAlert), else the idle clip, at the records' play speeds.
**Movement scale in a bed** (**Verified**, decompiled `FUN_14052bb10`, run on entering and leaving a bed `FUN_14032e2f0` / `FUN_140345620` and by the body shape `FUN_14052e6c0`):
the skeleton's movement scale (Kenshi's `OldSkeletonInstance::setMovementScale`, which `Skeleton::setAnimationState` passes to every track as the translations' scale) is 1.0 (`DAT_14167c308`)
while `Character+0x2f8` is 1 (a bed), else the body shape's H (`+0x184`) unless the character's vfunc `0x70` object has its byte `+0xb8` set (then 1.0 as well).
So the bed clip's `Bip01` side offset (`sleepinbed` and Cuddling.mod's `newsleep` about 11.7) is not stretched by a tall character's legs. Meitou: `CharacterInstance.UnitMovement` (set from `InBed`), `SkeletonRig.PoseDerived`.
**Translations kept** (**Verified**, Kenshi's OgreMain `OldNodeAnimationTrack::applyToNode` and `Animation::apply`): a layer whose definition has `relocates` (`+0x88`, layer `+0x68`) gets
`AnimationState::setDisableTranslation`, which zeroes X and Z of every track's translation (Y kept); the bed clips have `relocates` false, so their offset applies.

### Construction work

**Verified** (original executable, `Task_Build` update `FUN_14034a440`): a valid, unstalled target plays `medic` before pushing build work.
Delivery also plays `medic` ([material delivery](game/buildings-production.md#material-delivery)); dismantling plays `stonemine`
(`Task_Dismantle`, `FUN_1403518c0`). Meitou's construction tasks include the walk: `CharacterCold.BuildWorkTick` records only work in reach,
and `AnimationSystem` holds the work clip while that tick is current or the last (work follows animation). A stationary worker awaiting a path
or stopped short stays idle; the task alone does not play a work clip. Shared simulation state drives both rendering backends.

### At a machine or on a seat

**Verified** (decompilation, `Task_OperateMachine`'s update `FUN_14035bc90`, the named play `FUN_1405203b0` / `FUN_14051eab0`): every update the operator plays the
functionality's `animation` (`stonemine` when it names none) at rate R × the record's `play speed`, R = 0.55 + (2 − 0.55) × 0.01 × its level in the
functionality's `stat used` (the stat getter `FUN_140884ac0`, with its multipliers; 0 for stat 0), at most 1.5. Seats and training dummies run the same task; a chair has
no stat (**Verified** by probe: `chair`, `chair-fixed`, `sit on floor (no chair)` `stat used` 0), so a sitter plays its clip at 0.55 × `play speed`. Base data hides it on
chairs (`sitting chair` is two near-equal keys 0.033 s apart at `play speed` 0.01); mods that animate the seat clip show it (#634: Immersive non-combat animations sets
`sitting chair` to `play speed` 0.7 and links files with a `sitting chair` of 3.3 to 4.3 s, which replaces the base clip, [Animation files](#animation-files)).
Meitou: `AnimationSystem.OperateRateOf` (`CharacterCold.OperateStat`); a seated NPC's seat is taken as one without a stat (engine choice).
**Missing or crippled arms** (**Verified**, disassembly of `kenshi_x64.exe` 1.0.68 `FUN_14035b430` / `FUN_14035bc90`, `FUN_1405203b0` / `FUN_14051eab0`, and probe of the base data and `male_skeleton.skeleton`): neither `Task_OperateMachine` nor `playAction` reads the arm-working flags (`+0x5bd` right / `+0x5be` left), `special tool` always attaches to `hands` (`Bip01 Prop2`, child of `Bip01 R Hand`; `Bip01 Prop1` is never an attachment point in the exe), and the base data and skeletons have only the single `stonemine` clip (no one-handed or mirrored labouring variant; only the four pain-hold overlays have `-R` mirrors). A one-armed operator therefore plays the same clip with the tool on `Bip01 Prop2`.

### Head turning

**Verified** (decompile of `kenshi_x64.exe` 1.0.68, done on the `liveliness` branch: `Character::lookatPosition` `@ 1405c9e70` -> `AnimationClassHuman` slot 23
`@ 1405b8430`): the game turns a head by playing the ANIMATION **`head turning`** on its own layer, held (play rate 0) at time **(a + pi/2) / pi x 0.07**
(`DAT_1416c0efc`), a the horizontal angle between the body's facing (sin yaw, 0, cos yaw) and the way to the point, negated when (facing x way).y > 0; only within
+-90 degrees (outside, the layer is removed). The clip is 0.0667 s, 3 keys (one side, neutral, the other; about +61 / -69 degrees of head yaw on the female rig). Animals have no
such clip. Meitou draws it only in photo mode's Look at camera (`PhotoPoses.LookingAt`, any other head layer replaced, the time held just short of the clip's end); the clip has no vertical axis, so photo mode adds a pitch of `Bip01 Neck` / `Bip01 Head` about the model-space axis through the sides (`CharacterInstance.HeadPitch`); the
game's own callers (talk tasks, town stalkers, alarm investigation) are not drawn yet.

### Clips that stop movement

**Verified** (`AnimationClass::isCurrentlyIncapableOfWaypointMovemode` `@ 14051c870`, from `CharMovement::update`): while the current action clip has ANIMATION `disables movement`
(`AnimationData+0x89`; 11 base clips, **Verified** by a probe of the base data: the hit reactions `back blow high/light/low`, `mid blow`, `mid blow drop`, `mid blow light`,
`standing up 3`, `bowing`, `reload 1/2/3 phase`) the character cannot move along waypoints. Meitou: any wanted clip with the flag sets `CharacterAnimation.HoldsStill`, and
`MovementSystem` then stops a character with a path, keeping it, except in the Attack task (as a stagger in a fight, whose clip moves the character itself). not used.

## Shape notation and factors

**30 bones only** (**Verified**, disassembly of `@ 14052e6c0`): after `Entity::getSkeleton`, the function compares `Skeleton::getNumBones`
with 30 at `@ 14052e878`; any other count jumps to the epilogue (`@ 1405306b0`), so no bone is shaped. Every slider and stat value below
needs a skeleton with exactly 30 bones (the human one). Posture, neck set and shoulder set are clips ([Posture sliders](#posture-sliders))
and work on any skeleton (**Observed**, character editor with the 60-bone skeletons of
[`Guild Escort Contracts.mod`](formats/ogre-skeleton.md#animation-links)). Meitou has the same gate: `CharacterRigs.Shape` and `Reshape`
return no shape unless `SkeletonRig.BoneCount` is `CharacterShape.HumanBoneCount`.

**Verified formula body** from14052e6c0; stat-field identity matching remains **Observed**.
Sliders*0.01; lerp(a,t)=1+(a-1)*t, vector multiplication component-wise, bone-local XYZ.
M=(max(strength,weapon-smith,armour-smith)/100-0.2)/0.79, unclamped. Starvation
S=clamp((1-clamp(N-1,0,1))*1.5,0,1); original N identity was unresolved in this trace.
thin7/86/6/4=lerp(0.7/0.86/0.6/0.4,S); bulk=lerp(1.27 men/1.24 women,M),
broad=lerp(1.13 men/1.12 women,M). h=Height*g, Fr=Frame*g, L=Leg-length, H=h+L-1;
human g1, animal override unverified. LB=Legs-bulk*thin7*bulk, St=Stomach*thin6,
C=Chest*broad*thin86, c45=1+0.45*(C-1), c9=1+0.9*(C-1), A=Arm-bulk*thin7*bulk,
Sh=Shoulders*broad, F=Feet*h. Table retains every bone/positional vector and remaining local symbols.
Neutral vectors1 except thighY0.95 (CharacterShapeTests).

Limb factor0 only for a stump (limb state1; a prosthetic keeps1), else1; indices0 left-arm,1 right,2 left-leg,3 right-leg. Upper-arm
stump remains unless hide-stump bits1/2 remove it. Thigh n0.8 when that leg is a stump (limb state 1; **Observed**).
Calf k uses the signed leg ratio (`@ read_boot_height_n7`, **Observed**): b = worn boots' `boot height`, L/R = the `offset` of a fitted
left/right leg LIMB_REPLACEMENT (slot 52/53). Left only: (b+4)/(L+4); right only: x=R, y=b; both: x=R, y=L, then x<y gives
(x+4)/(y+4), else -(y+4)/(x+4), equal 0. Positive scales the left calf, negative the right, 0 neither (`CharacterShape.LegRatioOf`). Movement translation scaleH unless two unidentified states.

**Feet lift** (**Verified**, decompiled): the same pass (`FUN_140538630`) stores at `AnimationClass` +0x2cc the lower leg `offset` when both leg slots
(52, 53) hold a LIMB_REPLACEMENT, else the worn boots' `boot height` (0 without), which raises the body ("Ground offset" below). Meitou subtracts it
from the ground offset (`CharacterShape.FeetLiftOf`, `CharacterRigs`), so the ragdoll's placement takes it too. Base game: no boots have a `boot
height`; two Scout legs lift 0.5, two Stealth legs -0.2. Mods use it for heels (issue #126; **Observed**: the Animation Collection Pack's 2B Boots,
`boot height` 1 on the female sandal mesh, a geta whose teeth sank into the ground before).
Muscle normal blends, head poses and skinning follow their own data/shader rules, not bone scale.

**Ground offset** (**Verified**, decompiled): `FUN_1405f16a0` places the body mesh's node at Y = `AnimationClass` +0x2cc (the feet lift) − +0x2c8 over the
character's position, which is the ground (KenshiHarness `state`). `FUN_1405b6750` sets +0x2c8 = (1 − appearance +0x188) × −(`Bip01`'s position Y), and
`AppearanceHuman` (`FUN_1405338f0`) first writes +0x188 = 2 − g × `Height` / 100 (`FUN_1405334d0`), then on a 30-bone skeleton 2 − H, H = g × `Height` / 100 +
`Leg length` / 100 − 1 (`FUN_14052e6c0`), then calls `FUN_1405b6750`; g is slot 0x390, 1 for people. So a person is drawn (H − 1) × `Bip01` Y higher; lost limbs
and the stat-driven build do not change it. **Verified** (memory read with `kh peek`): a female Scorchlander standing on flat ground, H 1.04 and bind `Bip01` Y
9.9614 in Meitou, has +0x2c8 = −0.3985 in the original, (1.04 − 1) × 9.9614. Meitou: `CharacterRigs.GroundOffset`, also the ragdoll's and a carried body's
placement (in its own frame, as the node offset is); in a bed only the feet lift ([locks](game/locks.md) "Heights").

### Stat-driven body

Extras → **Body Morph Cap** optionally limits the contribution of Strength, both smithing skills, Swimming, Athletics, Dexterity and
Martial Arts to the drawn physique. The shared limit is 1–1000 (default 100). Players can be excluded. Cooking, Science and hunger
are unchanged. The renderer uses the original stats for gameplay and the drawn shape for mouse picking. For remote characters without
skill details, definition is bounded by the maximum possible at the chosen limit. The loaded `dxseba.bodymorphcap` port takes precedence
and hides the native controls.

**Verified** (decompilation): `FUN_14052bc70` sets three values on the human appearance (+0x1a0..+0x1a8) from the character's `CharStats`
(offsets: [character-stats](game/character-stats.md#the-stat-list)) and hunger (`+0x4b8`, [ui-screens](game/ui-screens.md)):

- **Bulk M** = map(max(strength, weapon smith, armour smith) × 0.01, 0.2 → 0, 0.99 → 1), not clamped. Strength is read through the stats object's slot-2
  accessor; Meitou takes the stat itself.
- **Definition D** = map((swimming + athletics + 3 × max(dexterity × x, martial arts) − cooking − science) × 0.01 / 5, 0.2 → 0, 0.9 men / 0.99 women → 1),
  clamped 0..1. x is the float at `CharStats +0x34` (Meitou 1).
- **Starvation S** = clamp((1 − clamp(hunger − 1, 0, 1)) × 1.5, 0, 1).

`FUN_140531820` (not for robot races) then sets the body material's `normalMap` and `bodyBlendNormal` and its `muscleBlend` (`character.hlsl`:
`bodyN = lerp(bodyN, blendNormalMap, muscleBlend)`, before the head's normal is added), and, for a character with stats, rebuilds the bone shape
(`FUN_14052e6c0`, M and S above). The maps: base `nm <g>` blended to `nm <g> strong` by D; when S > 0.25 or S > D, blended to `nm <g> skinny`
by S, the base being `nm <g> strong` when D > 0.33 (RACE fields; humans and Shek have their own `_muscular` / `_skinny` files, robots and hive
one file for all). **The bone shape is rebuilt only for the player's faction** (**Verified**, `FUN_140531820`: `FUN_14052e6c0` runs only when the character's faction has `+0x250` set, the test of `declareDead`); any other character keeps the shape made at its creation (`FUN_1405338f0` calls `FUN_14052bc70` then `FUN_14052e6c0`), while its normal maps and `muscleBlend` follow the live values. Meitou: `BodyBuild.ShapeMuscle`/`ShapeStarvation`, `WorldPublish.ShapedBuild` (the shape input is stored at the first publish, refreshed while the faction is the player's; not saved, so a load re-makes it from the saved stats, as the original does). Meitou (`CharacterShape.BuildFromStats`, `CharacterSnapshot.Build`, `CharacterRenderer.ApplyBuild`): published every tick from the live stats,Meitou (`CharacterShape.BuildFromStats`, `CharacterSnapshot.Build`, `CharacterRenderer.ApplyBuild`): published every tick from the live stats,
applied when a value moves by more than 0.01, the normal maps once both are resident (engine choices).

### Startup preprocessing

| Field | Override bones |
     | --- | --- |
     | `override L arm` | `Bip01 L UpperArm`, `Bip01 L Forearm`, `Bip01 L Hand`, `Bip01 L Clavicle`, `Bip01 Prop1` |
     | `override R arm` | `Bip01 R UpperArm`, `Bip01 R Forearm`, `Bip01 R Hand`, `Bip01 R Clavicle`, `Bip01 Prop2` |
     | `override head` | `Bip01 Neck`, `Bip01 Head` |

| Field | Tracks deleted |
     | --- | --- |
     | `delete root` | `Bip01` |
     | `delete L arm` | `Bip01 L Clavicle`, `Bip01 L UpperArm`, `Bip01 L Forearm`, `Bip01 L Hand` |
     | `delete R arm` | `Bip01 R Clavicle`, `Bip01 R UpperArm`, `Bip01 R Forearm`, `Bip01 R Hand` |
     | `delete below waist` | `Bip01`, `Bip01 Pelvis`, `Bip01 R/L Thigh`, `Bip01 R/L Calf`, `Bip01 R/L Foot`, `Bip01 R/L Toe0` |
     | `delete spine0` | `Bip01 Spine` |
     | `delete body head` | `Bip01 Spine`, `Bip01 Spine1`, `Bip01 Spine2`, `Bip01 Neck`, `Bip01 Head` |
     | `delete weapons` | `Bip01 Prop2`, `Bip01 Prop1` |
     | `delete tail` (default **true**) | `Bip01 Tail`, `Bip01 Tail1` ... `Bip01 Tail4` |

### Posing cost

Engine choice, the same poses (`ClipKeys`, `BoneLanes`): a clip's tracks are kept as one row of all bones per key time, so a layer finds its time once
and blends several bones at once with the vector units. **Verified** (every `.skeleton` of the base game): people's clips have one set of key times for
all tracks; most animals' have several, up to 36 in one clip, so a row holds every track at every time any of them has. Its in-between rotations stay
unnormalised, which leaves the interpolation what it was. **Observed** (6 skeletons, 3000 random blends each): within 0.0001 units of sampling each
track by itself, 4 to 5 times faster.

### Posture sliders

| Animation | Slider (appearance value) |
| --- | --- |
| `postures` | `Posture` |
| `neck set` | `Neck position` |
| `shoulder set` | `Shoulder set` |

**Observed** (`OgreSkeletonReader` inspection of `male_skeleton.skeleton` and `female_skeleton.skeleton`):
`postures` lasts about 0.166672 s; its 0.0333405 s key is neutral, corresponding to slider 20.
The renderer samples at `clip length × slider / 100`; generated NPC posture follows the
[appearance template](characters.md#random-appearance), rather than the editor range midpoint.
**Verified** (`@ 14052d000`): the three posture states are enabled at body creation, so they precede runtime gait and action layers in Ogre's enabled state list (Meitou `CharacterRenderer.LayersOf`, `RagdollSystem.PoseDerived`).

### The formulas (Verified, decompilation and disassembly of `@ 14052e6c0`; implemented in `CharacterShape`)

| Bone | Bone size | Positional size |
| --- | --- | --- |
| `Bip01 L/R Thigh` | (t, H × 0.95, t) × n, with t = (*Legs shape* × LB + (*Hips* − 1) / 3) × Fr, LB = *Legs bulk* × thin7 × bulk | (1, Fr × (2 − h) × *Hips*, 1) |
| `Bip01 L/R Calf` | ((2 − *Legs shape*) × LB × Fr, H, same) × leg factor × (1, k, 1) | – |
| `Bip01 Pelvis` | (*Hips* × Fr, h, *Hips* × Fr) | – |
| `Bip01 Spine` | (p × Fr, h, p × St × Fr), p = (*Hips* − 1) × 0.6 + 1, St = *Stomach* × thin6 | – |
| `Bip01 Spine1` | (*Waist* × thin7 × Fr, h, St × Fr) | – |
| `Bip01 Spine2` | (c45 × Fr, h, c9 × Fr), C = *Chest* × broad × thin86, c45 = (C − 1) × 0.45 + 1, c9 = (C − 1) × 0.9 + 1 | – |
| `L Boob`, `R Boob` (if the skeleton has `L Boob`) | (bx × Fr, by × h, B × Fr), B = *Breast size* × thin4; below 1: bx = (B − 1) × 0.75 + 1, by = (B − 1) × 0.5 + 1, else bx = by = B | (Bh, Bs × c9 × Fr × ((1 − h) × 0.5 + 1), (2 − h) × c9 × Fr); Bh, Bs = *Breast height*, *Breast spacing* for women, 1 for men |
| `Bip01 L/R UpperArm` | (A × Fr, h, ((A − 1) × 1.5 + 1) × Fr) × stump factor, A = *Arm bulk* × thin7 × bulk | (Sh × c45, 1, 1) |
| `Bip01 L/R Forearm` | (A × Fr, h, A × Fr) × arm factor | – |
| `Bip01 L/R Clavicle` | (Sh × Fr, ((Sh − 1) × 0.3 + 1) × Fr, Sh × Fr), Sh = *Shoulders* × broad | – |
| `Bip01 L/R Hand` | (A × Fr, h, A × Fr) × *Hands* × arm factor | – |
| `Bip01 L/R Foot` | (F, L, F) × leg factor, F = *Feet* × h | – |
| `Bip01 L/R Toe0` | (F, F, F) × leg factor | (1, 1, F) × leg factor |
| `Bip01 Neck` | (*Neck width* × thin6 × broad × Fr, *Neck length*, *Neck* × thin7 × Fr) | – |
| `Bip01 Head` | (f × *Head size* × *Head shape*, *Head size*, f × *Head size*), f = (Fr − 1) × 0.25 + 1 | – |
| `Bip01 Jaw` (if present) | (*Jaw* × head X, head Y, head Z) | – |

## Open questions

- ~~Which record field turns on root-motion extraction~~: `relocates` for ANIMATION records; combat techniques
  by their own rule ([Root motion](#clips-and-layers)). Still open: the time divisor of the root-motion velocity,
  and how combat footwork moves the body while combat sets animation-driven movement.
- How characters choose between candidate animations: largely answered ([Choosing candidates](#choosing-candidates--14051d660),
  [Movement](#clips-and-layers), [Hit reactions](#clips-and-layers)). Still open: the
  non-combat lower-body update (slot 28 runs only in combat; the out-of-combat path, probably the same
  movement blend, was not traced), how the idle timer's units work,
  the get-up clip's playback rate, how fast the movement direction turns, and which of `foetal` /
  `sitting dazed` / `knockout training` play when. Our engine's rules are in [simulation.md](simulation.md#animation).

## Expression reference

- Selection data used by the simulation: `clip seconds per second = speed x play speed`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Layer managers (`AnimationClass` vtable slot 6, `@ 1405b68c0`)
- Choosing candidates (`@ 14051d660`)
- Combat footwork and strafing (`AnimationClassHuman` slots 28 and 29, `@ 14051fc60`, `@ 14051de70`)
- The formulas (Verified, decompilation and disassembly of `@ 14052e6c0`; implemented in `CharacterShape`)
- Muscle definition and the body's normal maps (Verified, `@ 14052bc70`, `@ 140531820`)
