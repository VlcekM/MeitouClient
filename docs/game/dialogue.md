# Dialogue

How the original picks, says and acts on dialogue. Sources: the FCS editor's enums (decompile, outside the repo), the install's
`fcs.def` / `fcs_enums.def` / `data/gui/layout`, the kenshi_x64.exe decompile (functions cited), and a probe over the merged base
load order (`gamedata.base`, `Newwworld.mod`, `Dialogue.mod`, `rebirth.mod`; 2026-10-17). Claims are **Observed** (decompile reading)
unless marked. Engine: [Meitou design](#meitou-design).

## Data

**Verified** by probe: 293 DIALOGUE_PACKAGE, 1890 DIALOGUE, 22783 DIALOGUE_LINE, 21135 DIALOG_ACTION, 289 WORD_SWAPS records.

### Who has which dialogue

`FUN_14062b210` (character setup) and `FUN_1407ff8b0` (player characters):

| Character | Packages |
|---|---|
| any | CHARACTER `dialogue` (161 uses): each DIALOGUE goes straight to event 1 (fcs.def says the same, **Verified** text) |
| NPC squad leader (member 0) | SQUAD_TEMPLATE `dialog leader` (157), else CHARACTER `dialogue package` (793), else `dialog squad` (**Observed**, decompile) |
| other NPC members (and a leader with neither) | SQUAD_TEMPLATE `dialog squad` (216), else CHARACTER `dialogue package` |
| animal | SQUAD_TEMPLATE `dialog animal` (4) |
| player character, not an animal | CHARACTER `dialogue package player` (179), else the player faction's FACTION `dialog default` (25 records have one), else the package `5369-gamedata.base` ("player character default", **Verified** by probe) |

No NPC faction or race package is read. Other users of DIALOGUE (**Verified** counts): BIOME_GROUP `arrival dialog` 194,
FACTION_CAMPAIGN `dialog announcement` 121, AI_PACKAGE `contract end talk passive` 26, SINGLE_DIPLOMATIC_ASSAULT 13.

### DIALOGUE_PACKAGE

- `inheritsFrom` (457 refs) merges first, recursively (`FUN_14067fab0`, **Verified**: no visited check, so a loop would never end; Meitou keeps one).
- `dialogs`: each of the reference's val0, val1, val2 that is non-zero and not 100 is an `EventTriggerEnum` the dialogue answers
  (**Verified** by probe: 2586 refs, 127 with val1 and 30 with val2 set, all valid event numbers; 17 have val0 0).
- A package or DIALOGUE whose name contains `Unfinished` is skipped (`FUN_14067e220`; 9 packages, 24 dialogues). An Unfinished package is also not in the
  character's package set (what `has package` tests) and its parents are not followed (**Verified**, `FUN_14067fab0`: the name test comes before the insert and the recursion).

### DIALOGUE and DIALOGUE_LINE

**Observed** in the English `Dialogue.mod` raw `text0` field, the slaver line already misspells "possessions" as "posessions" (#3041).

One shared runtime object per DIALOGUE / DIALOGUE_LINE / WORD_SWAPS record (`FUN_14067ddd0`, reader `FUN_14067b070`, tree
`FUN_14067d260`), used by every character. A DIALOGUE is a root; `lines` are DIALOGUE_LINE children, recursively; the tree may
link back to earlier lines (loops; **Verified** in the data).

| Field | Meaning |
|---|---|
| `speaker` (`TalkerEnum`) | who says the node ([Speakers](#speakers)). Lines: T_ME 15365, T_TARGET 4976, T_TARGET_IF_PLAYER 329, interjectors 1471/485/145, whole squad 7, with race 5 (**Verified**) |
| `text0`..`textN` | alternatives (up to 43 in the data); the non-empty ones are kept and one is picked uniformly each time the line is said (`FUN_140675320`) |
| `repetition limit` (`DialogRepetitionEnum`) | cooldown hours: 0 none, 1 → 2, 2 → 6, 3 → 48, 4 → 168, 5 once only (5000), 6 → 0.33 |
| `chance permanent`, `chance temporary` | percent; below 99 the line rolls ([Line check](#line-check)) |
| `target is type` (`CharacterTypeEnum`) | the target's NPC class must match |
| `score bonus` | added to the [score](#score) |
| `locked`, `one at a time`, `monologue` | DIALOGUE only. `monologue` is set on 1888 of 1890 roots (**Verified**), including event-1 talk dialogues, so it does not mean "no player replies" |
| `interjection` | interjection node ([Speakers](#speakers)) |
| `conditions` | DIALOG_ACTION {`condition name` (DC), `compare by`, `who`}, value = the reference's val0 |
| `effects` | DIALOG_ACTION {`action name` (DA)}, value = val0; DA_NONE entries are skipped |
| `in town of`, `my faction`, `target faction`, `my race`, `my subrace`, `target race`, `is character`, `has package`, `target carrying character`, `target has item`, `target has item type`, `world state` | extra checks ([Line check](#line-check)) |
| `give item` (val0 = count), `change relations` (val0), `unlocks`, `unlock but keep me`, `locks`, `interrupt`, `crowd trigger`, `trigger campaign` (val0..val1 hours, val2 %), `change AI`, `AI contract` (val0 hours) | effects ([Effects](#effects)) |

Never read by the exe (strings absent): DIALOGUE `for enemies`, `no target race`, CHARACTER `announcement dialogue`.

### WORD_SWAPS

A record named after a token (`OUTLANDER`, `RACENAME`, ...; 289) whose `lines` are DIALOGUE_LINEs with texts and conditions. See
[Tokens](#tokens).

## Enums

**Verified**: the FCS editor's enums, value = position. `fcs_enums.def` has only `EventTriggerEnum`, as a commented subset in another
order (no EV_NONE, the two blank names, EV_ESCAPING_SLAVE_SPOTTED, EV_MAX), so the editor's numbering is authoritative.

- **EventTriggerEnum**: 0 NONE, 1 PLAYER_TALK_TO_ME, 2 ANNOUNCEMENT, 3 I_SEE_NEUTRAL_SQUAD, 4 I_SEE_RAGDOLL, 5 `EV_______`,
  6 SOUND_THE_ALARM, 7 `EV_I_________`, 8 THIEF_CAUGHT_STEALING_FROM_ME, 9 SHOO_FROM_MY_BUILDING, 10 MARKED_FOR_DEATH,
  11 SCREAMING_TORTURE, 12 BAR_TALK, 13 UNLOCK_MY_CAGE_OR_SHACKLES, 14 UNLOCK_MY_CAGE_ATTEMPT, 15 I_DEFEATED_SQUAD, 16 LAUNCH_ATTACK,
  17 INTRUDER_FOUND, 18 HEALING_OTHER_START, 19 BEING_HEALED_START, 20 HEALING_OTHER_FINISHED, 21 BEING_HEALED_FINISHED,
  22 FIRSTAID_KIT_EMPTY, 23 GET_UP_PEACE, 24 GET_UP_FIGHT, 25 GET_UP_UNNECCESSARY_FIGHT, 26 HARRASSMENT_SHOUTS, 27 I_SEE_ANIMAL_SQUAD,
  28 SPEECH_INTERRUPTED_ATTACKED_BY_TARGET, 29 SPEECH_INTERRUPTED_ATTACKED_BY_STRANGERS, 30 CONTRACT_JOB_ENDED, 31 BETRAYAL,
  32 LOOTING_WEAPON_ONLY, 33 LOOTING_EVERYTHING, 34 I_SEE_UNIFORM_IMPOSTER, 35 INTRODUCING_NEW_SLAVE, 36 ESCAPING_SLAVE_SPOTTED,
  37 RECAPTURED_A_SLAVE, 38 SHOUT_AT_SLAVE_WORKER, 39 SLAVE_DELIVERY, 40 ESCAPED_EX_SLAVE_SPOTTED, 41 WITNESS_GENERIC_ASSAULT,
  42 WITNESS_LOOTING_ALLY, 43 WITNESS_THIEF_OR_LOCKPICK, 44 BOUNTY_SPOTTED, 45 ESCAPED_PRISONER_SPOTTED, 46 PRISONER_FREE_TO_GO,
  47 ALMOST_WOKE_UP, 48 ENTER_BIOME, 49 ENTER_TOWN, 50 SQUAD_BROKEN, 51 BOUGHT_ME_FROM_SLAVERY, 52 EATING_SOMETHING_SOUNDS,
  53 WORSHIPING_SOMETHING, 54 SLAVE_ESCAPE_OPPORTUNITY_SAVIOR, 55 SLAVE_ESCAPE_OPPORTUNITY_ALONE, 56 ASSASSINATION_FAILED,
  57 EATING_MY_CROPS, 58 KIDNAPPING_MY_ALLY, 59 USING_MY_TRAINING_EQUIPMENT, 60 GIVE_UP_CHASE, 61 ACID_FEET, 62 ACID_RAIN,
  63 ACID_WATER, 64 WINDY, 65 POISON_GAS, 66 I_SEE_ENEMY_PLAYER, 67 I_SEE_ALLY_PLAYER, 68 I_SEE_ILLEGAL_PLAYER_BUILDING, 69 BURNING,
  70 LOST_LEG, 71 LOST_ARM, 72 I_SEE_PLAYER_NICE_BUILDING, 73 TAKEN_OVER_PLAYER_TOWN, 74 CROWD_TRIGGERED, 75 MAX (all `EV_`-prefixed).
- **DialogActionEnum**: 0 DA_NONE, 1 TRADE, 2 TALK_TO_LEADER, 3 JOIN_SQUAD_WITH_EDIT, 4 AFFECT_RELATIONS, 5 AFFECT_REPUTATION,
  6 ATTACK_CHASE_FOREVER, 7 GO_HOME, 8 TAKE_MONEY, 9 GIVE_MONEY, 10 PAY_BOUNTY, 11 CHARACTER_EDITOR, 12 FORCE_SPEECH_TIMER,
  13 DECLARE_WAR, 14 END_WAR, 15 CLEAR_AI, 16 FOLLOW_WHILE_TALKING, 17 THUG_HUNTER, 18 JOIN_SQUAD_FAST, 19 REMEMBER_CHARACTER,
  20 FLAG_TEMP_ALLY, 21 FLAG_TEMP_ENEMY, 22 MATES_KILL_ME, 23 MAKE_TARGET_RUN_FASTER, 24 GIVE_TARGET_MY_SLAVES, 25 TAG_ESCAPED_SLAVE,
  26 FREE_TARGET_SLAVE, 27 MERGE_WITH_SIMILAR_SQUADS, 28 SEPARATE_TO_MY_OWN_SQUAD, 29 ARREST_TARGET, 30 ARREST_TARGETS_CARRIED_PERSON,
  31 ATTACK_TOWN, 32 ASSIGN_BOUNTY, 33 CRIME_ALARM, 34 RUN_AWAY, 35 INCREASE_FACTION_RANK, 36 LOCK_THIS_DIALOG, 37 ASSAULT_PHASE,
  38 RETREAT_PHASE, 39 VICTORY_PHASE, 40 ENSLAVE_TARGETS_CARRIED_PERSON (all `DA_`-prefixed), 41 CHOOSE_SLAVES_SELLING,
  42 CHOOSE_SLAVES_BUYING, 43 CHOOSE_PRISONER_BAIL, 44 CHOOSE_CONSCRIPTION, 45 CHOOSE_RECRUITING, 46 CHOOSE_HIRING_CONTRACT,
  47 SURRENDER_NON_HUMANS, 48 CHOOSE_ANIMALS_BUYING, 49 DA_CLEAR_BOUNTY, 50 DA_PLAYER_SELL_PRISONERS,
  51 DA_PLAYER_SURRENDER_MEMBER_DIFFERENT_RACE, 52 DA_SUMMON_MY_SQUAD, 53 DA_REMOVE_SLAVE_STATUS, 54 DA_OPEN_NEAREST_GATE,
  55 DA_ATTACK_STAY_NEAR_HOME, 56 DA_MASSIVE_ALARM, 57 DA_ATTACK_IF_NO_COEXIST, 58 DA_KNOCKOUT, 59 DA_END.
- **DialogConditionEnum**: 0 DC_NONE, 1 RELATIONS, 2 PLAYERMONEY, 3 REPUTATION, 4 CARRYING_BOUNTY_ALIVE, 5 CARRYING_BOUNTY_DEAD,
  6 FACTION_VARIABLE, 7 IMPRISONED_BY_TARGET, 8 IMPRISONED_BY_OTHER, 9 IS_A_TRADER, 10 FACTION_RANK, 11 BUILDING_IS_CLOSED_AND_SECURED,
  12 PLAYER_TECH_LEVEL, 13 NUM_DIALOG_EVENT_REPEATS, 14 IS_IMPRISONED, 15 IMPRISONMENT_IS_DEATHROW, 16 TARGET_IN_TALKING_RANGE,
  17 IN_MY_BUILDING, 18 TARGET_LAST_SEEN_X_HOURS_AGO, 19 IS_LEADER, 20 MET_TARGET_BEFORE, 21 WEAKER_THAN_ME, 22 STRONGER_THAN_ME,
  23 HAS_TAG, 24 IS_ALLY, 25 IS_ENEMY, 26 PERSONALITY_TAG, 27 BROKEN_LEG, 28 BROKEN_ARM, 29 DAMAGED_HEAD, 30 NEARLY_KO,
  31 IN_A_NON_PLAYER_TOWN, 32 IS_RUNNING, 33 COPS_AROUND, 34 `NULL_NULL_____DC_TARGET_SQUAD_SIZE`, 35 SQUAD_SIZE, 36 IS_PLAYER,
  37 NUM_BACKPACKS, 38 SQUAD_ONLY_ANIMALS, 39 IS_OUTNUMBERED, 40 BOUNTY_AMOUNT_PERCEIVED, 41 IS_KO, 42 IS_NEARLY_KO, 43 SQUAD_IS_DOWN,
  44 IS_DEAD, 45 IS_FEMALE, 46 CARRYING_SOMEONE_TO_ENSLAVE, 47 BOUNTY_AMOUNT_ACTUAL, 48 IM_UNARMED, 49 TOWN_HAS_FORTIFICATIONS_WALLS,
  50 TARGET_IS_MY_MISSION_TARGET, 51 MY_MISSION_IS_FRIENDLY, 52 I_LOVE_THIS_GUY, 53 I_HATE_THIS_GUY, 54 I_SHOULD_SCREW_THIS_GUY_OVER,
  55 I_SHOULD_HELP_THIS_GUY, 56 IN_COMBAT, 57 WITHIN_TOWN_WALLS, 58 TOWN_WALLS_LOCKED_UP (town slot 96, [table](#conditions)), 59 IS_SLAVE, 60 HAS_A_BASE_NEARBY,
  61 TARGET_IS_SLAVE_OF_MY_FACTION, 62 IS_ESCAPED_SLAVE, 63 IS_IN_LOCKED_CAGE, 64 WEARING_LOCKED_SHACKLES, 65 IS_SAME_RACE_AS_ME,
  66 CAN_AFFORD_BOUNTY, 67 IS_SNEAKING, 68 IS_INDOORS, 69 HAS_ILLEGAL_ITEM, 70 USING_MY_TRAINING_EQUIPMENT, 71 STARVING,
  72 MIXED_GENDER_GROUP, 73 TOWN_LEVEL_CURRENT_LOCATION, 74 PLAYERS_BEST_TOWN_LEVEL, 75 IN_A_PLAYER_TOWN, 76 TARGET_CHARACTER_EXISTS,
  77 IS_RECRUITABLE, 78 HAS_AI_CONTRACT, 79 HAS_ROBOT_LIMBS, 80 DC_END (all `DC_`-prefixed).
- **DialogRepetitionEnum**: 0 DR_NO_LIMIT, 1 DR_SHORT_2, 2 DR_MEDIUM_6, 3 DR_LONG_48, 4 DR_LONG_1WEEK, 5 DR_ONCE_ONLY, 6 DR_VSHORT_020.
- **TalkerEnum**: 0 T_ME, 1 T_TARGET, 2 T_TARGET_IF_PLAYER, 3 T_INTERJECTOR1, 4 T_INTERJECTOR2, 5 T_INTERJECTOR3, 6 T_WHOLE_SQUAD,
  7 T_TARGET_WITH_RACE.
- **CharacterTypeEnum**: 0 OT_NONE, 1 OT_LAW_ENFORCEMENT, 2 OT_MILITARY, 3 OT_TRADER, 4 OT_CIVILIAN, 5 OT_DIPLOMAT, 6 OT_SLAVE,
  7 OT_SLAVER, 8 OT_BANDIT, 9 OT_ADVENTURER, 10 OT_END.
- **PersonalityTags** (DC 26 `tag`): 0 PT_NONE, 1 HONORABLE, 2 TRAITOROUS, 3 `PT___`, 4 `PT__`, 5 SMART, 6 DUMB, 7 `PT____`,
  8 `PT_____`, 9 BRAVE, 10 FEARFUL, 11 WARM_KIND, 12 COLD_CRUEL, 13 NORMAL, 14 MANIACAL, 15 PT_END.
  **Personality roll** (**Verified**, `FUN_14062b210` at character setup, `FUN_140624b70`; weights read from the exe, `DAT_141685340` 5.0, `DAT_14168a254` 3.0,
  `DAT_1416885d8` 0.2, `DAT_14167c308` 1.0; saved per character, so only new rolls follow it): the PERSONALITY record is the first `personality` reference of the
  CHARACTER if it resolves, else the first of its FACTION (12 base FACTION records list one), else the `blank personality` record (all tags 0). Each key family
  `tags always<i>`, `common<i>`, `rare<i>`, `never<i>` runs from i = 0 to the first missing key (values of 0 are skipped but do not stop it). Any `always` tag: one is
  picked uniformly (a repeated tag counts each time) and nothing else is read. Else a weighted map: `common` tags weigh 3, `rare` 0.2, a tag already in the map
  is skipped (the first listing wins), `never` tags strike none of these; then each default tag 1 HONORABLE, 2 TRAITOROUS, 5 SMART, 6 DUMB, 9 BRAVE, 10 FEARFUL
  weighs 1 unless listed or in the `never` set (`never` applies only here); the pick is a float in [0, total) against the running sums (`FUN_14063cea0`). PT_NONE only
  when the map ends empty (the record struck all six and listed nothing), never for a blank record. Meitou: `Personality.Roll` with its own random draw.
- **CharacterPerceptionTags_LongTerm** (DC 23 `tag`): 0 LT_NONE, 1 MY_INTRUDER, 2 MY_LIFESAVER, 3 FREED_ME, 4 STOLE_FROM_ME,
  5 MY_CAPTOR, 6 FRIENDLY_AQUAINTANCE, 7 DEFEATED_MY_SQUAD_ONCE, 8 SQUAD_LOST_TO_ME_ONCE, 9 KILLED_MY_FRIEND, 10 I_SCREWED_THIS_GUY,
  11 LT_MAX.

**Use in the data** (**Verified** by probe, references counted; a recount on 2026-10-23 over the install's load order: DA 5 ×22, 13 ×7, 14 ×3,
15 ×2, 17 ×27, 19 ×3, 23 ×7, 52 ×26, 54 ×4, 56 ×5, 58 ×1, 27 and 39 none; DC 3 ×51, 7 ×6, 8 ×13, 11 ×40, 12 ×2, 21 ×21, 22 ×44, 37 ×25,
39 ×68, 49 none, 52 ×77, 53 ×84, 55 ×5, 57 ×27, 58 ×10, 68 ×32, 69 ×34, 70 ×33, 73 ×21, 74 ×7, 75 ×54, 78 ×2).
- Events (`dialogs` val0): 3 ×294, 1 ×220, 13 ×147, 15 ×87, 24 ×82, 10 ×79, 18 ×79, 8 ×69, 11 ×68, 21 ×63, 42 ×63, 19 ×62, 14 ×61,
  29 ×59, 66 ×59, 9 ×57, 28 ×56, 67 ×55, 22 ×53, 43 ×53; every other event fewer than 50.
- Effects: DA 6 ×1192, 33 ×417, 16 ×415, 12 ×389, 8 ×352, 36 ×244, 34 ×186, 29 ×176, 37 ×160, 4 ×154, 3 ×138, 7 ×128, 20 ×115,
  18 ×112, 0 ×102, 28 ×85, 1 ×80, 38 ×79, 2 ×72, 32 ×64, 21 ×63, 9 ×44; the rest fewer than 35.
- Conditions: DC 26 ×2125, 56 ×958, 14 ×892, 2 ×537, 35 ×417, 36 ×395, 17 ×367, 59 ×362, 16 ×357, 45 ×315, 65 ×310, 23 ×276, 32 ×243,
  31 ×237, 1 ×189, 27 ×188, 43 ×177, 38 ×167, 28 ×162, 41 ×158, 24 ×134, 77 ×133, 19 ×122, 18 ×117, 20 ×116, 79 ×103; the rest
  fewer than 100. `who`: 0 ×5311, 1 ×5550, 2 ×70, 3 ×7.

## Runtime

Each character has one `Dialogue` state (Character+0x280): owner (+0x150), target handle (+0x158), current event, root and current line, interjectors 1-3,
bubble and timers, choice list, per-event cooldowns and last target, per-event repetition counter, lock map, permanent-chance map,
package set.

### Firing an event

`FUN_140684990(dialogue, target, event)` (**Verified**, 1.0.68 decompile) refuses, in order: when the event's cooldown is above 0 or the owner is
dead; the **starter test**: for an owner that runs no conversation of its own (`+0x190` null), when the character in its `+0x2a0`
([speakers](#speakers)) is still talking (`FUN_140671c60` false), unless the event is in the **interrupting set** (2, 6, 11, 13, 17, 26, 30, 31,
34, 36, 40, 45, 46, 48, 51, 54, 74, `FUN_1406712f0`) or is 1 with a pending interrupt (`+0xc8`); passing, `+0x2a0` becomes the owner itself. A
queued end (a 1 in the `+0x80` list, written by `FUN_140674830` off the main thread) is popped and forces the start. Then it refuses an owner KO
or asleep (unless the event is in the mask `DAT_141eeaecc` = 0x03800800, events 11, 23, 24, 25; **Verified**, the exe's data), an owner talking
already (`FUN_140671c60` false: not ended (`+0x148` 0), a bubble or window object (`+0x228`) or a chained speaker (`+0x2c0`); the interrupting set
does not lift this, only event 1 or the force does; a bubble holds it for its line's time, `FUN_14067fd80`, so a prisoner freed then misses its
event-13 thanks, [optional fixes](../optional-fixes.md#freed-prisoners-talked-to-just-before-stay-silent-2060)) and an owner in a building whose interior is not shown (skipped for 6, 11, 39 and an owner
in no building: its location, vfunc `0x1d8`, must be a building with `myInterior` (`+0x1f0`) whose `+0x10` is set, which it is only while the
interior is shown). **Verified** in the Kenshi harness (#930's save, Hub bar): with the roof on, the barman greets no NPC customer; with Yosuke
inside, he does, and for about 10 game seconds after Yosuke leaves (the interior's keep-open time). Meitou: `World.ShownInteriors`, which the host
sets from its interior view; null (headless, tests) lifts the test. No refusal tests a cage (`+0x2f8`): `Task_PickLock` (`FUN_140359160`) fires
13 (through the cut-in `FUN_140685660`, force set) and 14 at the captive still in its cage, so a picked prisoner thanks from inside it (**Verified**,
decompile). Meitou (`DialogueSystem.AwakeFor`): 11, 13 and 14 pass a caged owner; every other event still refuses one; the pick's 13 goes through
the cut-in (`LockSystem.Picked`). Event 1 without a pending interrupt is refused when its **target** (the
talker) is in a campaign (`FUN_1409c4b90` of the target, any phase; **Verified** by disassembly, the target in `rcx`); the owner's campaign is
not tested, so a campaign member without one talks as any NPC. The owner's campaign has two other readers, neither refusing (**Verified** by
disassembly): `FUN_14067aa50`, the test for the context menu's Talk entry (order 12, `FUN_1407a6bc0`), reads it only after it has returned for a
pending interrupt, and `FUN_140672920`'s answer only gates creating the event-1 root set (`FUN_1406726c0`), whose result its callers drop. Meitou: `DialogueSystem.TalkerInCampaign`. After a successful 3, 4,
27, 66 or 67 that event has a 1.0 cooldown: the timer (Dialogue `+0xd0`, one per event) is set to 1.0 there and the dialogue update
`FUN_140685090` takes its time step off every timer above 0, the step the bubble timers lose (**Verified**). It is the speaker's own, keyed by
event alone: no squad, target or time of day is remembered for these events (the per-event counter and last target written at the end,
`FUN_140674830`, are read by DC 13 only).
The asleep test shifts the mask by the event's low five bits, so 43, 55, 56 and 57 pass too (**Verified**, same function). Meitou
(`DialogueSystem.SleepsThrough`, asleep as `CarrySystem.Asleep`): a sleeper fires no other event, is offered no Talk and opens no trade, so a
shopkeeper in bed neither greets a customer nor trades (#582).

**Attacked while talking** (`FUN_1406855c0`, **Verified**, decompile): `AI::underMeleeAttack` (`FUN_140999f00`, the target's fight off, getting up
or not) and the shot handler (`FUN_140999d50`, fight off and not getting up) call it on the victim's dialogue with the attacker. When that runs a
conversation (`+0x148` 0) whose event (`+0x188`) is none of 15, 16, 17, 24 and 66, it ends it (`FUN_140674830`) and fires 28
SPEECH_INTERRUPTED_ATTACKED_BY_TARGET at the attacker when the attacker is the conversation's target (`+0x158`), else 29.
Meitou: `DialogueSystem.SpeechInterrupted`, from `RetaliationSystem`'s alert (a shooter's first shot since its pick) and the landed blow and bolt
hit; the running conversation is the open player conversation of its NPC or a bubble chain of its owner or of the speaker of its later lines. So
Meitou's town stalker (order 165, `TownStalkers`, done once both are free of conversation) stops at its victim's first blow or bolt and its Self
preservation answers. **Observed** in a headless probe of #1638's save: the United Heroes League's Hero Boss, given `patriot see neutral` (42268) at
the reporter's skeleton and stalking it, said "What are you doing!?" at the skeleton's first bolt and attacked it; before, he stalked on until the
bolts knocked him out.

Event 1 starts a [player conversation](#player-conversation), using a stored `interrupt` DIALOGUE instead of the event-1 list when one
is pending. Every other event starts an [ambient conversation](#ambient-conversations).

Sources (call sites): 1 the player's Talk order (task 12, after reaching the NPC; also tasks 102/159/161 when the plan's event is
0); 3, 27, 34, 59, 66, 67 perception (`FUN_140859680`); 10 `FUN_1408d0d90`; 11 torture; 15 `CharacterAnimal::vfunc_62`; 18-21 first
aid (start: the medic 18 at the patient, the patient 19 back unless down; finish: 20 / 21 likewise; none when treating oneself);
22 empty kit (`Task_FirstAidRig`, the medic at the patient); 23-25 getting up (`Task_GetUp`, no target: 24, or 23 when the character's two
enemy counters (+0x94, +0x98) sum below 1); 26 harassment; 30 contract end (target = employer); 32/33 AI looting; 37 recapture; 47 almost
woke; 49 entering a town (no target); 50 squad broken (`FUN_1407a5be0`, on the platoon's intact to not-intact change, each member vs its attack target: [perception](perception.md#retreat-and-memory)); 51 slave bought; 52 eating a prisoner; 53 worship; 60 giving up a chase ([attack](combat.md#leaving-a-fight))
(move, follow, attack, talk tasks); 61-63 acid; 66 also from DA 56; 68 illegal player building; 73 town taken over; others from
lock and prison code: 13 from `Task_PickLock`, `Task_CutShackles` and `Task_BruteForceShackles` (the freed character at the
worker, when they differ); 31 `Contract_HiredAlly::vfunc_8` (betrayal); 36 the witness function and perception; 44 `FUN_140856f00`;
70 / 71 losing a leg (limb slots 2, 3) / an arm (`FUN_14064edc0`, no target): fired inside the sever through the cut-in
(`FUN_140685730`), before a leg's collapse knocks a standing character out, so the line is said (**Verified** by decompile). Meitou: `LimbCut`
queues it for the next tick as a cut-in that takes the character as conscious when it was so at the cut.

**Witnesses** (`FUN_140854d10`, **Observed**): a witness reacting to a crime fires an event at the criminal by the crime code
(economy.md 11.2): Burglary 2 and Terrorism 7 → 43; Theft 3, Looting 10, Fencing 13 → 42, or 8 when the victim is in the witness's
platoon; Trespassing 11 → 17 (also fired by perception when it sets the crime, economy.md 11.2); Crop theft 14 → 57; Enslaving 1, Kidnapping 15 → 58; Uniform theft 16 → 34; the rest 41. Each case has
further tests that return without firing (partly read). **Verified** for the rest (jump table at `0x1408556c8`, indexed by code - 1): codes 4, 8, 9 (the diplomat
assault) and 12 go to the switch's default, with no case tests, firing 41 (`r13d` = 0x29 set before the switch); Meitou `CrimeSystem.WitnessEvent`.
Event 17's guard dialogue `intruder law` (64870-rebirth.mod: monologue, no conditions, repetition limit 0; "Intruder!", "Infiltration!",...
) has one line whose effect is DA 6 ATTACK_CHASE_FOREVER; packages `Npc MILITARY Law 3` and `Empire Noble Bodyguard` (inherited) and the
Samurai Sergeant / Elite, Traders Guard and Fark Guard characters carry it (**Verified** by probe against the base data).
Event 44's guard root for a bounty under 1050 (44146-Dialogue.mod; DA 2 on "I knew it, you're a convict!") goes on, while the target runs
(DC 32), to "/SEIZE/ /HIM/!" with DA 29 and DA 6 on the one line, so a runner with a small bounty is chased with no leash (#666;
**Verified** by `probe talk <name> 44` on a Samurai Gate Sergeant).
Shek warriors hunt Holy Nation allies (**Verified**, record dump of the base `Dialogue.mod`): `Shek warrior sees enemy ally` (64503, event 3, the
speaker in a non-player town, target the player, in talking range, neither imprisoned nor a slave, the speaker not in combat) has lines only under world state
`Player is ally of HN` (`player ally` The Holy Nation), each with DA 17 ("Came for a wander in Shek city, Okranite?"). The stalker's event 26
root `Shek thug hunter` (64176) answers such an ally with "Even if you are an Okranite coward..." then a DA 6 line, with no town condition; its
other branch's "Fight!" (DA 6) needs the speaker outside a non-player town (DC 31 = 0). So every Shek or Mongrel warrior that sees an HN ally
challenges it once it leaves town, and the gate guards there join on 15 / 288 (no leash, [combat goals](ai-tasks.md#combat-goals)).
**Observed** (#2048): the chain repeated in three fights outside Mongrel's gate; the guards' landed blows booked Assault on the player's
characters ([police hits](economy.md#116-booking-factions-and-police-hits-observed)), so the town turned on the squad.

### Choosing a line

`FUN_14067a0c0` (**Verified**). Candidate lists are sorted by [score](#score), highest first, without duplicates. Each node's score here is its
static score plus 2 when the target's race is in its `target race` (`FUN_140671bb0`); the walk stops at the first entry whose score is below the best so
far (roots excepted; an interjection node always stops it). For each node the [speaker](#speakers) is resolved and the
[line check](#line-check) runs with that speaker as "me"; a passing root descends into its children, its total being its score plus the chosen leaf's
(also with the leaf's race bonus). An interjection node first finds and stores an interjector, then descends the same way. A passing leaf, or a root or
interjection total at least the best so far, is appended to the candidate list and becomes the best; **the list is never cleared**, so earlier lower
candidates stay in it and the final pick is **uniform over every appended candidate**. The checks and bonuses use the target the walk started with
([retargeting](#retargeting)). The root test is virtual (`FUN_1406a6050`): true for a DIALOGUE, for an interjection node and for a line with no text
(**Observed**; Meitou treats only a DIALOGUE as a root, and says a textless line itself, which 884 of the 22,783 base lines are).

### Score

Computed at load: +1 speaker not T_ME, + `score bonus`, +2 `locked`, +2 for each non-empty `in town of` / `my faction` /
`target faction` / `target race`, +2 when the first `target has item type` reference resolves (**Verified**, `FUN_14067b070`: only that one is read), +2 each `target has item` and each `world state` entry, +1 each condition
(+1 more only for a required tag condition, DC 23 / 26 with val0 1; a forbidden one scores 1, **Verified**, `FUN_14067b070`), +1 `chance permanent` below 99, +1 `target is type` above 0, +2 interjection node, +1 speaker 3-6. At
choice time +2 when the target's race is in `target race` (`FUN_140671bb0`). A root's effective score is its own plus its best
child's (`FUN_1406ad9d0`).

### Line check

**Observed** in the base files: Crab raider package `63598-Dialogue.mod` lists `1532662-rebirth.mod` for events 3 and 66. Its `in town of`
requires the player faction. Line `1532665-rebirth.mod` triggers Crab tournament 1 (`1532664-rebirth.mod`). Meitou also matches clan outposts
against the player faction for this check.

`FUN_140678f30`, all must pass, in order:
1. Tag masks (DC 23 / 26 are folded at load into required and forbidden bitmasks by the DIALOG_ACTION's `tag`, val0 1 = required).
   PERSONALITY_TAG tests the speaker's personality (status `+0xd8`); HAS_TAG (`FUN_140674c50`) tests the speaker squad's long-term
   [memory](#squad-memory) tags on the target: all required set, no forbidden; never noted: passes only when nothing is required; no
   target: not tested.
2. A squad test for flagged lines and a per-character line flag.
3. `unique` (no current field sets it). **Verified** meaning (`FUN_1400cd0b0` is the hand's `operator!=`): a node with `unique` set and a stored speaker hand (`+0x248`, type not none) fails the line when the current speaker's hand differs from the stored one; the hand is filled from the speaker after the chance-permanent roll succeeds, for unique nodes only. So a unique line sticks to the first speaker that used it. No base DIALOGUE_LINE sets it (the field exists only on CHARACTER and ANIMAL_CHARACTER records), so there is no vanilla effect; Meitou's `DialogueNode` has no such rule.
4. `chance temporary` below 99: a fresh 0-100 roll every check.
5. `in town of` (the faction of the speaker's [status town](carry-loot.md#the-status-town), including player outposts,
   **Verified** by tracing `FUN_140678f30` to `FUN_140795050`, status +0x88 then the town's faction), `my faction`, `target faction`, `has package` (any of the speaker's
   packages), `is character` (the speaker's record), `target carrying character` (for each listed character in turn, the first
   member of the target's squad, the target or one the speaker perceives, that carries it becomes the target, [retargeting](#retargeting);
   any hit passes), `world state` (all equal their bool), `target has item type` / `target has item` (one ordered
   pass over the target's squad, see below; retargets), `target race` (**Verified**, `FUN_140678f30`: the target alone first, passing with no side effect; else per listed race in turn the first eligible squad member of that race becomes the target, [retargeting](#retargeting), so the last race with a hit decides; any hit passes; the one caller with the flag set, `FUN_14067a530` (the [token](#tokens) expansion), does not retarget), `my race`,
   `my subrace`. Each list is OR within itself. The race tests (`my race`, `target race`, the +2 below, T_TARGET_WITH_RACE, DA 47) match
   a race when the listed RACE is that race or any race of its RACE_GROUP (`FUN_14042ecd0`; the group's `races` set race +0x120, a race in
   two groups keeps the last loaded, `FUN_140430070`); `my subrace` is an exact RACE compare (**Verified**, decompile). The four squad tests count only the target and members the speaker perceives
   (**Verified**, `FUN_140678f30` and `FUN_140676950` call `FUN_140855960` on the speaker's senses with its flag clear: the speaker itself, a member its sensed map holds an entry of, seen now or not; else its dialogue partner's hand). Meitou: `CharacterFacts.Knows`. So a hiver squad mate the Hive Trader has sensed makes its `target race` Hive Prince line (43366-rebirth.mod, Hive group race) pass for any talker of the squad, the talk staying with the talker (#1428).
   **Item tests** (**Verified**, `FUN_140678f30`): `target has item type` is one `item function` (0 = no test; the node reads only its first reference) and
   `target has item` a list; both are one pass over the eligible squad members in squad order. Flags: the list flag starts true when the list is empty, the
   function flag when no function is set. Per member the function is tested first (`FUN_14004b84e`: the member's own inventory list, any section, flat; the
   flag stays set), then the list (`FUN_140745f70`: the member's own list, else the worn backpack's own list; a container deeper is not searched). The first member
   that leaves the list flag set becomes the target ([retargeting](#retargeting)) and ends the pass. The line fails unless both flags are set, so a
   function-only line is decided by the first eligible member (which becomes the target even when it lacks the function), and with both the function holder
   must come at or before the first listed-item holder.
6. `repetition limit`: fails while now − last use is below the cooldown.
7. `target is type`: no target fails; otherwise the target's NPC class must equal the value. OT_SLAVE (6) instead accepts slave
   state 1/2 (slave, escaped) or class 6, and an accepted OT_SLAVE line returns at once, **skipping steps 8-9** (**Verified**:
   `FUN_140678f30`, slave state from `FUN_1405c8aa0`).
8. `chance permanent` below 99: a roll made once per character and line, then cached.
9. The DC list in order ([Conditions](#conditions)).

#### Variables

BFrizz's Extra Extensions (RE_Kenshi plugin, workshop 3625832102; source: github.com/BFrizzleFoShizzle/BFrizz_Extra_Extensions; the workshop DLL
matches its first commit but for the world-state comparisons) adds VARIABLE records (type 1000, one int `value`) and, on DIALOGUE /
DIALOGUE_LINE / WORD_SWAPS, three condition lists and two [effects](#effects), besides its own [conditions](#extra-extensions-conditions) and
[item actions](#extra-extensions-item-actions). **Observed** (its `fcs.def`, source and disassembly). Meitou builds the plugin in: code mods may not
claim its type 1000 or DCs 1000-1006 ([registration surface](../modding.md#registration-surface)).
- `variable equals`, `variable less than`, `variable greater than`: each passes when the referenced variable's `value` is `==`, `<` or `>` the
  reference's val0; all references must pass, and one whose record has no `value` is skipped. They are ANDed onto `DialogLineData::checkTags`
  (`FUN_140674c50`), which the line check calls first, so a failing variable fails the line before any other test; they add no score.
- `set variable` (`value` = val0) and `add to variable` (`value` += val0, an int sum): every reference whose record has a `value`, all sets
  then all adds, run by its `Dialogue::_doActions` hook (`FUN_140680560`) before the line's own effects, after its
  [item actions](#extra-extensions-item-actions).
- The values live in the shared game data, so a change is seen at once by every check, and WORLD_EVENT_STATEs test them too
  ([world states](factions-squads-towns.md#relations-and-world-states)). They are [saved](../formats/save.md#variables) in `quick.save`.

Quests & Contracts (workshop 3797459646) gates its barman and trader replies with them, on variables its own `Ledger.dll` writes; without them
every such reply passes, 254 replies under a Tech Hunter trader's `trader1` (#1442). Better Banking (workshop 3651996394) keeps an account balance
in one VARIABLE (`BankBalance`) with 18 `add to variable` lines and 125 conditions. Meitou (`DialogueSystem.VariablesHold`,
`WorldVariables`, per world) runs the lists and effects whether or not the plugin's mod is enabled, as it does the conditions and item actions.

#### Extra Extensions conditions

The plugin's `DialogConditionEnum` adds DCs 1000-1006, tested by its hooks ahead of the game's line check; the check's own pass over the
conditions then passes them, as it passes every [unknown code](#conditions), so the plugin decides alone. Without the plugin they always pass. Its
comparison, for yes/no answers (0 or 1) too: compare by 0 `==`, 1 `<`, 2 `>` val0, any other value fails. `who` 0 (T_ME) and 6 (T_WHOLE_SQUAD)
check the speaker, any other the target, the other side being the other character. T_WHOLE_SQUAD tests each member of the speaker's squad nearer
than 900 to it (`ActivePlatoon::getCharactersInArea`: 3D, strict, down members included); any member passing passes, none near fails.
- On `DialogLineData::checkConditions` (`FUN_140678f30`, the whole line check), before any of its tests, in list order: `DC_IS_SLEEPING` (1000,
  in a bed: `+0x2f8` 1), `DC_IS_ALLY_BECAUSE_OF_DISGUISE` (1002: `isAlly(other, true)` and not `isAlly(other, false)`, the second argument
  reading the other's working disguise, [regards as friendly](#squad-memory)), `DC_WEAPON_LEVEL` (1005: the drawn weapon, else the preferred one
  (`getThePreferredWeapon`), its level; with neither the highest of every weapon or crossbow in the weapon sections `back` and `hip`; -1 with
  none), `DC_ARMOUR_LEVEL` (1006: passes when any worn piece of `armour`, `legs`, `head`, `boots`, `shirt` passes, `getEquippedArmour`; with none
  -1 is compared). Levels are the gear level (`Gear+0x224`, [economy](economy.md)). The first condition of the list whose checked side is
  missing (any code, the game's too, on a line with no target) ends the pass and leaves the rest untested.
- On `checkTags` (`FUN_140674c50`), before the variables, when the line has one of them: `DC_HAS_SHORT_TERM_TAG` (1001: the checked character's
  squad holds short-term tag `tag` on the other, `FUN_140678960`), `DC_STAT_LEVEL_UNMODIFIED` / `DC_STAT_LEVEL_MODIFIED` (1003 / 1004: stat number
  `tag`, raw / modified, [stat getter](character-stats.md#the-stat-getter), truncated to an int). `tag` is the DIALOG_ACTION's field.

**Observed** (disassembly of the workshop DLL, which matches source commit e7ece81 here, and of the callees in the 1.0.68 exe). Meitou
(`ExtraExtensionChecks`, `StatGetter`), engine choices: the weapon in hand is the crossbow in ranged mode, else the one `Fighter.Weapon`
holds (no drawn weapon); a `checkTags` condition on a missing target is skipped (the original's hook reads through it); a speaker without a
squad is tested alone for T_WHOLE_SQUAD.

#### Extra Extensions item actions

Four lists of ITEM-like references, val0 the count, run by the plugin's `_doActions` hook in this order, each in data order, before its
[variable effects](#variables). The giver or victim is the conversation's target, the taker the dialogue's owner; a take needs both, a
destroy the target. Each pass looks up the first item of the record in the target's own item list (`Inventory::getItem`: every section, worn gear included,
not the backpack's contents).
- `take item`: from the first stack on, a stack bigger than what is left gives a split-off part, a smaller one moves whole, until the count or
  the target's stock runs out. Each part goes to the taker (`giveItem(item, true, false)`: its inventory, else its backpack, else the ground at
  its feet).
- `destroy item`: the same order, a bigger stack losing what is left, a smaller one destroyed whole. The count is not checked: a negative one
  adds to the first stack.
- `take item from squad` / `destroy item from squad`: the plain action once per member of the target's squad nearer than 900 (to the taker /
  to the target), on the **target's own** inventory each time (the member is never read), its return taken off what is left until nothing is.
  `takeItems` returns the units taken; `destroyItems` returns what was left to destroy when the target ran out, else the part taken off the
  last stack. So a take from squad takes what a plain take does, while a destroy from squad, when the stock spans several stacks, can run
  again and destroy more than the count.

**Observed** (DLL and exe disassembly). Meitou (`ExtraExtensionActions`): as the plugin; the giver's fighter is made again when a worn piece
leaves; no squad: nothing (the original reads through it).

#### Retargeting

`FUN_140671930` (**Verified**): a matching squad member that is not the checked state's owner and not its target already is copied into the state's target
handle (`+0x158`) the moment its test matches, even if a later test of the line fails, and while probing candidate lines. It does not write the interjector slots
(`+0x1c8`, `+0x1e8`, `+0x208`; only interjection nodes do, `FUN_14067a0c0`). T_TARGET speakers, tokens, effects and later checks use the new target, but the
checking call keeps the target it was given (`FUN_140678f30` param 3) and `FUN_14067a0c0` passes the walk's own to every check and race bonus, so a retarget
shows from the next speaker resolution, walk or click (`FUN_140683c00` re-reads the handle). Callers: the `target carrying character`, `target has item (type)` and
`target race` tests above, and two conditions in `FUN_140676950` (IS_FEMALE's branch and HAS_ILLEGAL_ITEM's). Meitou: `SetTarget` writes `Conversation.Player` when the
check's `me` is the conversation's NPC (an interjector candidate's own state is not the conversation's); `Pick` tests the target it started with.
With the dialogue window up, the same function repaints the window's player side to the new target: portrait, name and the window's player character
(`FUN_140722ef0(window, member, 1)`, **Verified**; not the money label). A [player conversation](#player-conversation)'s start undoes a search made
during it; a search in a line reached by a reply click keeps its move (`FUN_140683c00` writes nothing back), and from there the window, the replies
and Trade go to the member found (**Observed**, 1.0.68: a pack
animal carrying the searched item took the window and the trade one reply deep, whether the searching line passed or failed).

### Speakers

`FUN_140672bf0`: T_ME and T_WHOLE_SQUAD the owner (how WHOLE_SQUAD fans out is **Unknown**); T_TARGET the target; T_TARGET_IF_PLAYER
the target if it is a player-faction character, else the line is skipped; T_INTERJECTOR1-3 the stored interjectors; T_TARGET_WITH_RACE
for each listed `target race` in turn, the first member of the target's squad (squad order, no perception test) whose race matches it
(**Verified**, `FUN_140672bf0`). The token walk's flag (**Verified**, `FUN_140672bf0`, `FUN_14067a0c0` :55-60) only drops overrides through the
dialogue's `+0x2a0` handle: unflagged, T_ME and T_WHOLE_SQUAD resolve to it while the current event (`+0x188`) is NONE, and a T_TARGET speaker
that is the walk's target becomes it; flagged, T_TARGET becomes it only when the target is the owner (event NONE), else the owner / target as above.
`+0x2a0` is the **starter** of the state's last conversation (**Verified**, 1.0.68 decompile): a start (`FUN_140683f90`, the player conversation's
`FUN_140684320`) writes the owner's hand into the owner's and the target's state; the [starter test](#firing-an-event) of `FUN_140684990` writes the
owner's own once it passes; the end (`FUN_140674830`) clears the owner's when it has no chained speaker (`+0x2c0`); construction
(`FUN_140673d30`) clears it. It is also `FUN_1406717c0`'s fallback when the target is the owner. `FUN_14067aa50` (`Dialogue::canTalk`, which gates
the UI's Talk entry and cursor; **Verified**, decompile of `FUN_14067aa50`) never checks `+0x2a0`, whereas `FUN_140684990` refuses event 1 without a
pending interrupt while `+0x2a0` still talks (`FUN_140671c60`). So even an ambient monologue targeting an NPC blocks talking to them while Talk
remains offered. Meitou (`ConversationStarters`, hashed) keeps `+0x2a0` for the starter test; with `World.TalkOverStarterFix` on (default), event 1
checks only whether `+0x2a0` is in an open player conversation (`DialogueSystem.StarterRefuses`), and the [never-the-speaker](#conditions)
conditions read it (`ConversationStarters.Of`); the token walk's override through it is not
modelled, so speakers are the flagged path in every walk.

Interjectors (`FUN_140679bc0`): members of the **owner's own squad**, awake, not the owner, not an animal, not talking, not already an
interjector, passing the node's check as speaker. A `dumb` character qualifies only when the node's `is character` lists it, an empty list failing (fcs.def
`dumb` "prevents them becoming interjectors or talking to NPCs", **Verified** text; `FUN_140679bc0`, **Verified**: the other members need no list test of their own, the line check applies a non-empty list to them). The line check itself (`FUN_140678f30`) has no dumb rule, so a dumb
NPC answers an event's lines like any other; the rule is also in [Arrival banter](#arrival-banter) and in the Talk To order, which a dumb player character refuses ([ui-input](ui-input.md)). Weight = clamp((d² − 202800) / (900 − 202800), 0,
1): 1 within 30 units, 0 beyond about 450; ×0.1 for a different race (inferred).

### Player conversation

`FUN_140684320`:
- Dropped unless the player character is within 9216 units of the camera node (inferred as the camera).
- Plays Wwise `Initiate_Conversation` and says the opening line. For a Talk the line is picked before it is called (`FUN_140684990` walks the
  event's roots with `FUN_14067a0c0`, which descends into a passing root's children, and hands it the line); a pending interrupt root is handed
  whole and its children are picked inside (**Verified**): the root's own lock, conditions, chance and repetition limit are never read, so a talk
  asked for hours ago still opens when the root's condition has stopped holding (Meitou: `DialogueSystem.Start`).
- **The target during the start** (**Verified**, `FUN_140684320`): it sets the talker as the target, picks a pending interrupt's line, says the
  line (tokens, effects, then the replies, `FUN_1406839a0`), checks the replies (`FUN_140679b00`), asks for the window, and **writes the talker
  back as the target at its end**. So a [retargeting](#retargeting) search during a Talk's pick changes nothing; one while the opening line's
  replies are checked, or in an interrupt's pick, lasts until the write-back. **Observed** (1.0.68): the window, the replies and Trade stay with
  the talker when the opening line's search finds a pack animal or another person carrying the item. Meitou: `Start` sets
  `Conversation.Player` to the talker after the pick (without a pending interrupt) and again after `Say` / `Offer` unless the conversation ended.
- Opens the DialogueWindow when the said line has passing children; **the window pauses the game** (clock speed 0, the previous speed
  restored on close, `FUN_140787fb0`).
- **What holds the two** (**Verified**, `FUN_140684320`, `FUN_1406746a0`, `FUN_140788100`, `FUN_140674830`): the pause alone; the window's open calls the pause
  (`FUN_140727820` → `FUN_140787fb0(world, 1)`) when `DAT_142133970` is 0, its close (`FUN_140721f20`) resumes, and while the world is paused no AI, mover or chooser
  runs ([held characters](ai-tasks.md#held-characters)). At the start the dialogue owner is turned once to face the other party (its mover, Dialogue `+0x180`), unless it is
  ragdolled or carried (`FUN_1407d1440`) or talks to itself; its mover is not stopped and its AI is not touched, and the other party is never turned by the dialogue code.
  While the window is visible the key handler ignores the pause key and the speed keys. The end resets nobody's AI.
- **A caged target** (**Observed**: neither the order check `FUN_1405d1940` nor `FUN_140684320` tests the target's imprisonment; the caged-occupant
  menu offers Talk To, order 12; mods such as Recruitable Prisoners hold their dialogue on DC 14 / 63 and recruit from the cage, #737): a prisoner
  is talked to, hostile or not.
- The talking player character is the one given the Talk order; walking there is that task's precondition. AI-to-AI talk range is
  260 units (DC 16).
- **Talk distance** (**Observed**, task 12's `isAtLocation` → `AI::isWithinChoppingRange` `FUN_14059c6d0`, character branch; constant
  `DAT_141e3c5d0` = 7.0 read from the exe): X/Z distance < the target's radius (`Character::getRadius`: its movement's footprint
  radius +0x364 x a scale) + 7 x 3 (7 x 2 when the target is a ragdoll), that reach **doubled when the talker is not moving**, and
  |dy| < 10 (< 35 on the same floor); else within 7 x 1.6 = 11.2 on the same floor or |dy| < 35. Meitou (`DialogueSystem.InTalkRange`):
  the target's scaled radius (`CombatSteering.Radius`: footprint x body scale) + 21, doubled once stopped, |dy| < 35; also for an NPC walking up to talk (task 102, engine choice). The same test is row 26's arrival at a character ([loot order window](carry-loot.md)).
- **Counter reach** (Meitou only, Gameplay setting "Talk across shop counters", `World.CounterTalk`, on): a target standing (not walking) whose AI
  goal is row 20 (standing at a shopkeeper node) is reached with 31 instead of 21 while walking (stopped reach stays 21 x 2 = 42), so the customer
  talks and trades from the counter's front. **Observed** (measured) from the base game's `interiors.level` layouts (gamedata.base, Newwworld,
  rebirth) and the counters' PhysX
  boxes: 107 distinct shopkeeper nodes within the length of a `Shop Counter` (box half extents 15.8 long x 5.74 deep, centred) stand a median
  12.4 behind its centre line (75% within 15.3, 90% within 20.0). A walker of footprint 4 against the counter's front then needs a reach beyond
  the target's radius of median 18.1 (75%: 21.0, 90%: 25.7); one that passes only the front corner while rounding the counter's end median 22.2
  (75%: 26.0, 90%: 28.9). 31 covers 99% of the nodes from the front and 94% from the corner (21: 75% and 41%). **Observed** in play:
  26 stopped about two paces short of a typical counter.
- **Order 12** (**Verified**, `Task_PlayerTalkto` slots 1 and 2, `FUN_14034be70`, `FUN_14034bfc0`): the start stops the talker's mover and, when the target handle resolves,
  fires event 1 at the target's dialogue with the talker (`FUN_140684990`); the update then empties the talker's order queue and second list (`FUN_1405074a0`) and sets
  the task-ended flag `+0x26c`; with a null target handle it sets `+0x26d` instead. It is a deque entry like any order and is saved with the queue
  ([save](../formats/save.md#order-queue)). Meitou: `DialogueOrders` / `PlayerTalks` ([order queue](../simulation.md#order-queue)); a target dead or out cold drops the order.
- **Walking to a moving NPC** (**Observed**: the player-reported vanilla behaviour of issue #136, the chase of a moving pick-up target; the task-12 walk's own re-aim code is not read): the talker follows the NPC's current position until in range. Meitou (`PlayerTalks`, the Talk and Trade orders): the walk on the Talk task is aimed anew when the NPC is more than `TalkReach` from its goal (`DialogueOrders.WalkTo`, as order 102's); no NPC is kept still (the original holds none), so a walking NPC is chased; a walk with no way there ends the order. Once the conversation opens the NPC is turned once to face the talker and goes on with its task.

**Saying a line** (`FUN_1406839a0`): in a player conversation (event `+0x188` 1, which `FUN_140684320` always sets) a line with **no
children ends the conversation at once** (`FUN_140674830`) and is then said as a bubble (`FUN_140683910`: text picked and stamped, bubble,
effects), never in the window (**Verified**, decompile). So a Talk whose opening line is childless shows no window, only the NPC's bubble
(#1428). Meitou: `DialogueSystem.SayAsBubble`. Otherwise: pick a text and mark the line and its parent chain
used, expand [tokens](#tokens), **run its effects at once**, log the text and put it in the NPC panel, then build the choices.

**Last use** (**Verified**, `FUN_140671770`; said line `FUN_140675320`, clicked reply `FUN_140683c00`): the stamp is each node's `repetition limit` clock.
A line's parent (`+0x230`) is set by the builder (`FUN_14067d260` via `FUN_1406ad9d0`) only when the line's owner is root-like (a DIALOGUE, an interjection
node or a textless line, see [Choosing a line](#choosing-a-line)), so a line under a text line has none, and a line shared by several roots keeps the last
one built. The stamp walks the parent chain, so the first line under an interjection node stamps that node too (the root test reads the node's
`interjection` flag, `+0x318`, **Verified** `FUN_14067b070`, `FUN_1406a6050`); of the base data's 687 interjection nodes 21 have a limit, most once-only
gates such as the bar patrons' Twomoon story (96353 under "Bar patrons random faction comment on world state", whose own limit is 48 h). Meitou stamps
the line, the interjection nodes its pick went through and the conversation's root (`MarkUsed`): the same except for a shared line, or a deep line
restamping its root, which costs no game time while the window pauses the game. No parent link is kept, since the original's depends on load order.
Without the interjection nodes a once-only story was told again each time its root's limit ran out (#1695).

**Choices** (`FUN_140680130`, `FUN_140683c00`): the said line's children are checked in list order (me = NPC, target = the player
character). If a passing child has speaker T_ME, a single `[...]` button continues to it and the scan stops; otherwise every passing
child is a button with a random text. Clicking one logs "<name>: <text>", plays `Dialogue_Choice` / `Continue_Conversation`, marks the
reply used, **runs its effects**, then chooses and says the reply's best child.

### Ambient conversations

`FUN_140683f90(dialogue, target, line, event, force)`: a monologue root outside event 1 shows a **speech bubble**, no window; a root
says its best child (as in [Choosing a line](#choosing-a-line)), any other line is said as given. Large font for events 2, 11, 17, 26,
31, 34, 36, 40, 45, 74 (`FUN_1406713a0`, **Verified**), medium for the others. The owner faces the target once (as in a [player conversation](#player-conversation)); chained speakers (`FUN_140684720`) are not turned; there is
no stop, pause or AI call, so both sides keep running their AI and walking (**Verified**, `FUN_140683f90`, the update `FUN_140685090`, which has no distance or fight test).

**Chain** (`FUN_140684720`, **Observed**): when a bubble ends, the owner's state picks the best child of the said line with full
speaker resolution (owner, target, interjector), copies its target to that speaker's state, and that speaker says it; a line said by
someone else hands back to the owner's state, so the tree stays rooted at the owner. This is how two NPCs talk: the target says the
T_TARGET lines. The pick, a handover and the end of a chain all come once the said line's timers (**Timing** below) have run out (`FUN_140685090`
reaches `FUN_140684720` only then, **Verified** by decompile), so the next line's conditions are read at the end of the wait: one that stopped
holding meanwhile ends the chain (Meitou `DialogueSystem.MoveOnAfterWait`; the speaker of the said line keeps the conversation through the wait).
A non-monologue root in bubble mode (an event-1 Talk's closing line) ends after that line (root flag `+0x1e1`, `FUN_140685090`). **Verified** (base
data probe): every root used for events 2, 3, 13, 18 and 66, every campaign announcement and every crowd trigger is a monologue.
**Non-monologue root outside event 1** (**Verified**, 1.0.68 decompile): `FUN_1406839a0` gives the bubble (`FUN_140683910`) only to a monologue
root (`+0x1e1`, the DIALOGUE's `monologue`, `FUN_14067b070`) outside event 1. Any other line is said as a window line: its text into the dialogue log
and the window's NPC text (`FUN_140674170`), its effects, then its choices (`FUN_140680130`: the passing children, a T_ME one as `[...]`, a reply only
with text; none ends the conversation at once). The window opens only through `FUN_1406746a0(state, 1)`, called by the player conversation's start
`FUN_140684320`, and by the close and its own deferred queue, so nothing shows those choices (`FUN_1406e2030` only destroys the old buttons). With no
bubble the update never ends it, so the owner stays talking: `FUN_140684990` refuses its other events and a DA 16 follower keeps following. It ends
on a Talk (event 1), a crime cut-in, an attack (`FUN_1406855c0`) or the owner going down (`FUN_1407a6200`) (**Observed**: some other callers of the end
`FUN_140674830` are not identified). In the base data the only non-monologue roots are `trader1` (event 1) and one no one uses (**Verified**, probe), so this is mods' data: Kaizo Expanded's
Wandering Assassin event-67 root "Can I talk with you?" (#2019). Meitou: `DialogueSystem.Hold`.
**Effects of a chained line run on its speaker** (**Verified**): the chain calls `FUN_1406839a0(speaker's state, line)` → `FUN_140680560`
with that state, and the lock/unlock/interrupt writes go to the state passed in (`+0x30` lock map, `+0xc8` interrupt); the first line of
a bubble runs on the owner's (`FUN_140683f90` → `FUN_1406839a0(owner's state)`). Meitou: `Bubble.Chained`. **Observed**: the first line is
not given a speaker of its own in `FUN_140683f90`; Meitou says it as its resolved speaker.
**Announcement camera cut** (`FUN_140683f90`, **Verified**): a start with event 2 (ANNOUNCEMENT) and a line, before the function's other
tests, moves the camera to the owner (`PlayerInterface::focusCamera` -> `CameraClass::teleport`: the pivot put there and on the ground, tracking
stopped, yaw, pitch and zoom kept), unless the owner is the one that last got here (a process-wide hand, compared with `hand::operator!=`) and the
game day is the same (the clock object `DAT_1421303d0`, its int at `+8`: its minutes are (hour + day x 24) x 60 + minute); either way the owner
and the day are stored. A campaign leader repeating its announcement (task 129) thus cuts once a day, another campaign's leader at once; the
leader announces only within 2500 of the camera centre ([campaigns](factions-squads-towns.md), task 129). Meitou: `AnnouncementCuts` (per world,
not saved, so a loaded world's first announcement cuts), published as `WorldSnapshot.CameraCut`; the host (`DialogueWindow.CutToAnnouncer`)
centres on the speaker without following.

**Sight** (`FUN_14085a5f0`, `FUN_140859680`, **Verified**, 1.0.68 decompile; constants from the data dump). **Cadence**: on each of a character's
update-budget turns ([game loop](game-loop.md#the-character-update-budget)), `FUN_1405c7d40` (Character slot 0x278; a living character with a
platoon) hands its sight pass the next entry of its sensed list through a cursor (`+0x100`); past the list's end the cursor goes back to 0 and that
turn reacts to nobody. So every sensed character is asked again and again, one a turn. **Tests**, in order: no target, or the looker itself,
nothing; an animal looker without event-3 lines, nothing; a target without a platoon (slot 72, `+0x658` null), nothing; a looker in a bed or cage
(`+0x2f8`), down (slot 6) or a slave (state 1, `FUN_1408529c0`), nothing; a looker out of view (`+0x1a9`, written by `FUN_1405c9f60` with the
update flag: within the camera's range and frustum tests, always set for the player's faction) reacts only to a target in view or with the player
(`FUN_140856bc0`: of the player's faction, or under an AI contract of a character of it); a down target (slot 6), nothing; an animal, event 27
(I_SEE_ANIMAL_SQUAD) whether seen now or not. The rest needs Dialogue `+0x28` (below) and the entry seen or heard at the last look (`+0x38` /
`+0x39`, `FUN_140855710`). **Friend** (slot 126 regards the target friendly, its disguise read: flag 1, so a working uniform of the looker's side lands here,
**Verified**, `FUN_140859680` passes 1; Meitou `SightSystem`): 67 only while the looker's platoon is in no campaign
(`FUN_1409c4540`: its faction's war manager holds it) and the target is no slave (state 1), of the player's faction and allied (`FUN_1406b2630`;
the same faction counts). **Others**: only a looker in slave state 0, not an escaped prisoner (status `+0xe8`) and without a pending crime
(`+0x148`); first the crime events, 45 for an escaped prisoner and, at a target not regarded as an enemy (slot 125), 36 / 40 for escaping slaves
([escaping slave spotted](ai-tasks.md#slave-work-shout-and-capture)), 17 and 9. Then, while neither side is in combat mode and the target has no
pending crime, unless the looker's squad loves it (`FUN_140599590`) or regards it friendly by its real faction (slot 126 with 0, disguise unread): 34
I_SEE_UNIFORM_IMPOSTER when the target's disguise level (status `+0x100`, [disguise](perception.md#disguise)) is above 0.25 for a target wearing a
uniform piece of the looker's faction outside the shirt and boots slots (Character vfunc `0x408`), else above 0.5 when its uniform's faction
(`+0x108`) is allied to the looker's, else never (99), and the looker has a line for it and senses no enemy (before the line, `FUN_140852e10`
with timer 20 and code 16: unless the looker's faction is not real, the target is marked recently wanted (`+0x110` 250) and a pending Uniform
theft against the looker's faction is set through the crime setter's wrapper,
[the setter](economy.md#116-booking-factions-and-police-hits-observed)); else 59 USING_MY_TRAINING_EQUIPMENT when the target's Character `+0x158`
is the looker's faction and the looker senses no enemy (`+0x158`: the faction of the training dummy the target is using, written by the update of `Task_UseTrainingDummy`
(`FUN_14035c1e0`, the dummy building's faction), cleared by its end (`FUN_140345570`) and at the start of every character tick (`FUN_1405d00b0`));
else, with the looker's platoon in no campaign and a target that is no slave, 66 at a target of the player's faction whose faction the looker's is
hostile to (`FUN_1406b26d0`), 3 at any other while the looker senses no enemy (numEnemies `+0x94` 0). In combat mode (or with a target's pending
crime) the branch instead ends in `FUN_1406744a0(looker, target, 4)`, the squad-memory tag TEMP_ENEMY (not a dialogue event), when the target has
no status town (its status `+0x88` null, read through vfunc 0x70: the [status town](carry-loot.md#the-status-town), which keeps a town out to 1.5
x its radius once entered, not the town radius itself) and the looker or the target is a bandit (NPC class 8): Meitou `DialogueSystem.TagBandit`,
on the sight pass's turns, which also skips a target inside a town's radius (its status town is set there, and the radius covers the arrest
system's first pass after a load or spawn). Last, in a fight too, 66 again at a target of the player's faction without a pending crime that the looker's faction
is hostile to, its platoon in no campaign and the looker in no conversation (`FUN_140671c60`). What holds a line back is the speaker's 1.0 event
cooldown, its being in a conversation, the lines' own conditions, `chance temporary`, `one at a time` and `repetition limit` (the last global per
line). The sight pass's senders (**Verified**, 1.0.68 decompile): 3, 27, 34, 59, 66 and 67 go through `FUN_140685070` -> `FUN_140684990`; 45, 36, 40, 17
and 9 through `FUN_140685730` -> `FUN_140685660`, which, for a speaker still in a conversation (`FUN_140671c60` false), ends that conversation
(`FUN_140674830`) and says the new event when it has a line for it and the event is not the running conversation's own (`+0x188`); a free speaker
fires it as any event (`FUN_140685660`'s last argument is 0 at every call site, **Verified** disassembly). The starter test of
[firing an event](#firing-an-event) applies to every sender. **Crime events**, in order (`FUN_140859680`, **Verified**): 45 at an escaped prisoner
(the reaction goes on); then, at a target the looker does not regard as an enemy (slot 125): for a looker that is no animal, of a faction that is
neither the player's nor `anti slavery` (faction `+8`), at a target not caged, 36 at a slave escaping (tagged escaping, the reaction ends) or still
escaping (re-tagged when of the looker's faction or none, ends) and 40 at an ex-slave still blown (goes on), all with the spot value above 0.05
([escaping slave spotted](ai-tasks.md#slave-work-shout-and-capture)); 17 at a player-faction trespasser (the pending crime and MY_INTRUDER first,
ends) or at a stranger inside a closed town (`FUN_140852240`, MY_INTRUDER, ends), 9 at a player character in the looker's closed home
(`FUN_1408525c0`, ends); the tests are in [trespassing](economy.md#112-how-a-bounty-is-gained). The state each writes does not wait for a
line. In the base data 46 of the 329 roots on events 3, 27, 66 and 67 have neither a repetition limit nor a chance below 100 (**Verified**,
gamedata dump). The event-67 roots 6862 and 6899 "You saved my life!" (Dialogue.mod; 6862 in the sets of 29 of the 36 Hub residents of a new
game) say nothing to a fresh player character: both need the squad's long-term tag 2 lifesaver or 3 freed me on it (6862's children by HAS_TAG,
6899 by DC 52, and only while it is in combat); the root of the Hub's Hungry bandit (Holy Nation Outlaws), "Good Relations - bandit gang"
(8764-Dialogue.mod), does fire (**Observed**, the Hub's residents spawned from the base data, their sets read through Meitou's dialogue loader).
The flag: `FUN_14067e220` sets it when a line for 3, 4, 17, 27, 34, 36, 40, 66 or 67 is added whose name does not contain `Unfinished`
(**Verified**, 1.0.68 disassembly: the flag is the sight pass's third argument, read from the looker's Dialogue by `FUN_1405c7d40`,
and `FUN_140859680` returns before every reaction past the animal one, the TEMP_ENEMY tag included, while it is clear). The package loader
`FUN_14067fab0` is the only caller that adds those events, and no clear was found outside the Dialogue constructor (**Observed**, a scan of direct
writes), so a character seems to keep it after a package swap. Meitou: `Perception.SightSystem` (its own system, run while the dialogue's event
lines are on) on the turns of `BodySystem.UpdateTurn` over the senses of `AggroSystem`, the in-view flag `MedicalClock.InView`,
`DialogueSystem.HasSightLines` (the character's dialogue set for its current role has a root for one of those events, also read by the bandit fight
tag); the crime events in `SightCrimes`, cut in by `DialogueSystem.CutIn`. In `FreeClans` mode, `SightSystem` also treats a human target tagged
`TEMP_ENEMY` by the looker's squad as eligible for event 66 and ignores sensed enemies belonging only to other human factions when gating event 3,
so neutral-faction bosses such as Cat-Lon still fire their encounter speech when provoked or visited by another clan (#2683). Without a sight pass (no dialogue system, or its event lines off) the
arrest and crime systems keep engine fallbacks: the escapee's arrest, slave catching's escape tag and event 36, the witnesses' trespass. A fired
event is refused while its 1.0 cooldown runs ([firing an event](#firing-an-event)). No start-of-game delay was found. **Observed** (user, vanilla): a new
game in the Hub, the barman greets the player character only after it walks into the bar. Meitou (`SightSystem` quiet pairs): the pairs an NPC senses
at the world's first look (one aggro look round after a new game or a load) get no sight line until the NPC no longer senses that player
character. **Observed** (Kenshi harness on #930's save, the Hub bar): while the bar's interior is shown, the barman's `shop welcome customer`
(event 3, repetition limit 1) greets NPC customers in the bar as well as the player's characters, at most once per 2 game hours across all targets: Yosuke greeted on walking in at
10:05, the next line at 12:06, then two more after Yosuke's conversation with him had made him "met" (16:10, 18:06, as patrons walked in).
Whom he can see depends on where he faces ([watching from a node](ai-tasks.md#town-goals)).

**Camera range** (`FUN_140684990` routes event 1 to `FUN_140684320`, **Verified**): a player conversation starts only when the talking player character is within 9216 of the camera object's scene node (constant at 0x141700514); other events take the bubble path with no such test. Meitou: `DialogueSystem.TooFarFromCamera`, distance to the camera focus (`FocusCommand`) of the seat whose window the conversation opens in (on a server each seat's own camera; an NPC's walk-up opens in the window of the talker's faction's seat whose camera is nearest the talker, of the seats a player plays: never a server's seat 0, which has nobody at its window; with none it does not open, #3001), no test without one. **Verified** 2026-12-11 (`--server --listen` on a shared-coop mid-game save, two characters at a town bar, the host's camera about 16,000 away; a `--connect` replica's `look talk` to the barman): the joiner's conversation opens in its window, where the host's camera refused it. **Verified** 2026-12-19 (`--server --listen` coop on #3001's save at the Squin gate, the server's camera there, the joiner's 1,800 away): a guard's bag check walk-up opened in seat 0's window, unseen, and the world paused; it now opens in the joiner's.
**Censorship** (settings.cfg `censorship`, bool, default off: `DAT_142133575`, written `FUN_1403eca90`; **Verified**, decompile and the exe's data): `FUN_14067e8b0` (run after `FUN_14067e660`, called from the line builders `FUN_14062b210`, `FUN_14067fd80`, `FUN_140680130`, `FUN_1406839a0`) replaces every occurrence, case-sensitively and in this order: shitting to crapping, Shitting to Crapping, shitty to crappy, Shitty to Crappy, shit/Shit/SHIT to crap/Crap/CRAP, fuck/FUCK/Fuck to bugger/BUGGER/Bugger, Bollocks/bollocks/BOLLOCKS to Damn/damn/DAMN, asshole/Asshole/ASSHOLE to idiot/Idiot/IDIOT, asswipe to idiot (no UPPER entries for shitting, shitty, asswipe). Meitou: `Censorship.Apply` on every dialogue line, choice and bubble text built by `DialogueSystem` (Interface setting; other text paths, journal and log lines, are not routed through it).
**Overlap** (`FUN_140671f50`, once a frame after the GUI update when 2 or more bubbles exist; **Verified**): for every pair with non-zero alpha whose absolute rectangles intersect (edges included) the axis of the smaller overlap is pushed (horizontal when the width overlap is smaller), each bubble by overlap / 2 + 1 integer pixels in opposite directions, the smaller coordinate toward smaller; passes repeat while any pair moved, at most 10; positions are recomputed from the heads each frame so nothing persists. Meitou: `PlayerInterface.SeparateBubbles`.
**Timing** (`FUN_140685090`, `FUN_14067fd80`): showing a bubble sets timer `+0x230` = 2.0 + 0.12 × text length (both constants **Verified**,
read from the exe); DA 12 sets the second timer `+0x234` (val0). Both lose the frame dt each update, only while the pause flag
`DAT_1421349c9` is clear, and the next line starts once both are below 0 (**Verified**). Updates do nothing
while a state test on the owner (`FUN_1407d1440`) holds, unless the event is in the `DAT_141eeaecc` mask (11, 23, 24, 25; **Observed**; Meitou drops a
bubble whose speaker is not awake). No test of whether the speaker is drawn: a bubble shows over a character hidden inside a building (**Observed**, `FUN_140672320`). The `repetition limit` check passes when the cooldown is 0, the line was never used (stored time
−99.0, **Verified** constant) or now − last use ≥ the cooldown (`FUN_140678f30`).

**End** (`FUN_140674830`): bubble and window closed, the per-event counter +1 with its time (read by DC 13), the event's last target
stored, the squad blackboard notified for player conversations.

**Chain and conversation**: a bubble chain the NPC was saying does not go on after a player conversation with it (**Observed**, 1.0.68
with Universal Wasteland Expansion: a Shek gate guard's `Bag check (Shek)` chain, whose first line stores the `Bag search (Shek)`
interrupt, says nothing more once that search ends; inferred: both run on the NPC's one dialogue state, and the end step closes bubble and
window together). Meitou drops the chain and its shown bubble when the conversation opens, without the end step. Left running, the chain
went on after the window closed: its later lines walked the guard back to the player (DA 2), each walk ending in an empty event 1, until
its last line started an attack (#707).

**AI tasks 102/159/161** (`Task_TalktoPlayer`, **Verified** decompile): fire `AITaskSytem+0x264` at the target (0 means 1), which the planner sets from the TaskData event of any
row on the chosen plan (188: 38, 194 / 218: 39, 158 / 283: 9). The start (`FUN_14034c5a0`) stops the speaker's mover, stamps the start time and fires; with event 1
the task is done at once (the window's pause holds from there). The update (`FUN_14034c7c0`) does not walk: each update it faces the target (Character vfunc `0x3b0`,
`FUN_1405c9e70`: mover slot `0x38` unless the mover's byte `+0x24`); event 9 repeats every update (17 at an enemy, or with blackboard `+0xe8` at a non-ally);
after 25 game minutes, once the target is getting away (`FUN_140331ee0`: its task is 35 or 127, or a move order (29) to a non-zero spot farther
from the NPC than the target stands), empties its order queue (`FUN_1405074a0`), ends the task and fires event 60; done, emptying its order queue, once its dialogue is
free (`FUN_140671c60`). The walk to the target is the plan's walk row before it (159 has a walk provider, 102 `isAtLocation`); the rows have `+0x16`, so the plan step does
not end them by hours or list B, and only a replan replaces one. 159 provides
state 109 (with a walk first) for 188 / 194 / 218, 161 provides 110 (no walk) for 158 / 283.
DA 2 gives the squad leader task 102 for a player-faction target and writes `+0x264` = 1 on the speaker's own receiver, not the leader's (**Verified**, `FUN_140680560`). **Verified** (probe, 124 AI_TASK records):
no base-data task uses the enums 102, 159 or 161. `isDialogDelivered` (109 / 110, evaluator `140792140`, **Verified**): true without a Dialogue object, else whether
the event was delivered in the speaker's current town (the per-event map the conversation end increments).

### Arrival banter

**Verified** (`PlayerInterface::triggerAreaArrivalDialogue` `FUN_1407ffe40`, called when the biome banner hides, [ui-screens](ui-screens.md)): the active squad needs 2 members;
candidates are members not unconscious, not carried, not in a bed or prison, not animals, not in combat mode, on screen and, for a BIOME_GROUP, not in a town. A member
sensing an enemy (`numEnemies` > 0) stops it, tested only for members that are up, free, not animals and not in melee combat mode (`FUN_1407ffe40` :100-117; the in-town and on-screen filters come after it, so an in-town member still aborts). With 2 or more candidates every candidate x every `arrival dialog` DIALOGUE is scored (`Dialogue::scoreCustomDialog`) and the best
runs (`runCustomDialog`). The conversation has no partner (**Verified**, `FUN_140684d70`): its event is 48 and its target and starter the speaker itself (Dialogue `+0x150` written to `+0x158` and `+0x2a8`), so nobody is turned to and every other squad member may be an [interjector](#speakers). Scoring a DIALOGUE first runs the [line check](#line-check) on the DIALOGUE itself, so its `repetition limit` (the root is stamped used with each said line) and `locked` apply, without a target, then chooses its line with the speaker as the target (`FUN_14067a0c0`); a failing DIALOGUE scores -1 (**Verified**, `FUN_14067e060` disassembly: `FUN_140678f30` on the node before `FUN_14067a0c0`). Meitou: `DialogueSystem.ArrivalScore`; without it a once-only banter such as "Biome entries Longen world state" repeated every retry (#1121). A `dumb` speaker (CHARACTER record flag, `FUN_1405e89c0`; Agnu and Ray in the base data) scores only when the DIALOGUE's `is character`
lists it, an empty list failing; any other speaker needs the list only when it is non-empty (**Verified**, `FUN_14067e060`, `FUN_140684d70`). Meitou: `DialogueSystem.ListsSpeaker` for interjections and the arrival banter; the line check tests only a non-empty list. The score (**Verified**, `FUN_14067e060`): -1 for a speaker not free, else the DIALOGUE's score + the chosen line's + the best score among that line's children (0 without any); the loop runs candidates (squad order) outside, dialogues (data order) inside, from -1 and strictly greater wins, and `runCustomDialog` walks for its line again. So in the Grey Desert and Flats Lagoon Beep's "biome- beep random 1" (lines scoring up to 13 in the base data) can beat "Misc biome entry" (up to 9) listed before it, which a first-with-a-line pick always ran (#2028). Meitou (`AreaArrivalDialogue.Best`, `DialogueSystem.ArrivalScore`): "on screen" is the camera view test (`MedicalClock.OnScreen`), so a member
travelling alone far from its squad gets no banter (#430: without it the mate was out of sight and the speaker seemed to talk to itself).

**Retry** (**Verified**, `FUN_140801540` called every frame from `FUN_140787940`, `FUN_1408015d0`, `FUN_140800eb0`): hiding the banner stores the group and the real-time stamp (`FUN_14025b3b0` x 1e-6 seconds) and runs the first try; each frame the stored record is cleared when the group under the camera pivot (`FUN_1408f5770`) differs, else more than 10 s (`DAT_14167fad4`) after the stamp the stamp is renewed and the banter run again; the record is cleared only when the banter returns non-zero: a squad of under 2 members or a line started (zero: an enemy sensed, under 2 candidates or no pair with a line). Meitou: `AreaArrival` carries a serial, `AreaArrivalDialogue.Arrive` publishes (serial, forget) and the Biome UI (`PlayerInterface.RetryArrival`) keeps the group and the wall-clock stamp.

### Tokens

`/NAME/` pairs are expanded until none is left (`FUN_14067a530`). Built in: `COST` (val0 of the line's first DA 8 or 9, else of its
first DC 2), `MYNAME` (speaker), `YOURNAME` (target, else "you"), `TARGETFACTION` (target's faction, else "you"), `PLAYERFACTION`. Any
other name: the WORD_SWAPS record of that trimmed name, its lines chosen on the line speaker's own `Dialogue` state (**Observed**, 1.0.68 decompile `FUN_140680130` :166 for player choices, `FUN_140684720` :71 -> `FUN_14067fd80` :84 for chained bubbles: `T_ME` and interjections inside a swap resolve against that speaker, not the conversation starter; Meitou `DialogueSystem.SwapConversation`, #2101) by the full line walk `FUN_14067a0c0` in token mode (**Verified**, `FUN_14067a530` :168-220: each line's speaker resolved, race bonus, interjections and roots as usual; walk target = the conversation target, or the passed one when that is the owner); run a second time when the first finds nothing; the picked line, its parents (the swap, a root it came through) are stamped used (`FUN_140675630`), so the repetition limit applies later; one text; no match → empty. **Observed** (1.0.68, Hive Trader): the walk retargets nobody, but a race hit in the squad still passes; a Shek squad member talking to the trader keeps the conversation with a Greenlander member beside her or outside the shop, and with him beside her RACENAME gave "Shek" 4 and "Human" 4 times in 8 tries. The flag (**Verified**, `FUN_14067a530` :212-213 passes 1 to `FUN_14067a0c0`, which hands it to every line check :61, nested walk :120 and [speaker](#speakers) :52) gates only `target race`'s retarget in the line check; Meitou passes it through `Pick`. Meitou: `DialogueSystem.Token`.
A token at the start or after ". ", "! ", "? " is capitalised. Every DA 8 effect of a line appends one " [c.N]" (N its own val0, `c.{1,num}`; DA 9 none), in effect order, to the text of a said line and of a choice button alike (`FUN_140675320`, called with flag 1 by `FUN_1406839a0` and flag 0 by `FUN_140680130`; the loop is not gated by the flag; the literals " [" and "]" **Verified** from `DAT_141686eec`, `DAT_14168d3f0`); **Observed**: the text is built before the tokens are expanded (Meitou appends after, the same result). Meitou: `MoneySuffix` on said lines (windows and bubbles) and choices. The `censorship` setting swaps a
fixed list of swear words. **Verified** by probe: 289 token names in the data, `HIM`, `OUTLANDER`, `FLATSKIN`, `BROTHER`, `YOURNAME`
the most used.

### Memory and saves

- `repetition limit` last-use time lives on the shared line, so **the cooldown is global across characters**. It is **saved** on the CAMERA record,
  one float per used node with a limit, keyed by its string id ([save](../formats/save.md#camera-type-56-id-1051-the-world-record)), so a once-only
  line stays said across a save and a load; an import resets them ([import](../formats/save.md#importing-a-game-savemanagerimportgame-fun_140378a30)).
  Meitou: `Saving/LineUseSave`; in `FreeClans` mode, line uses for clans after the first are scoped per clan (`DialogueSystem._clanLastUse`, saved
  under `lineUses` in [Clans](../formats/save.md#clans)) so one clan cannot put boss or encounter lines on cooldown for other clans.
- `chance permanent` rolls are per character; not written by `Character::serialise` (fcs.def's "saved forever" was not found).
- **Locks** are per character (default the DIALOGUE's `locked`) and **saved** in the character's save record as pairs `lok0`, `lok1`, ...:
  the string is the DIALOGUE string id, the bool of the same key "locked" (writer `FUN_140679900`, reader `FUN_14067f780`). In `FreeClans` mode,
  locks for clans after the first are scoped per clan (`CharacterCold.ClanDialogueLocks`, saved under `dialogueLocks` in
  [Clans](../formats/save.md#clans)).
- `one at a time` (**Verified**, `FUN_140678f30`): fails while any member of the conversation owner's squad (owner included) has a live conversation, open window or bubble chain rooted at this node (`DialogueSystem.RootLive`).
- Per-event counters and last targets are memory only.
- The [squad memory](#squad-memory) is saved on the platoon (`FUN_140678cb0` reads `taglong`, `tagshort`, `tagtime` per index).

### Squad memory

**Observed** (`FUN_140673930`, `FUN_140674300`, `FUN_140673a90`, `FUN_140671840`, `FUN_1405e8410`, `FUN_140678830`; tag names from the
debug dump `FUN_140675680`). Each platoon (`+0x98`) maps a character key to an entry: a time (refreshed by every tag write; nothing
else, not sight, refreshes it), long-term tags (`CharacterPerceptionTags_LongTerm`: 1 intruder, 2 lifesaver, 3 freed me, 4 stole from
me, 5 captor, 6 friendly, 7 defeated my squad, 8 I beat his squad, 9 killed my friend, 10 I screwed him) and short-term tags
(`CharacterPerceptionTags_ShortTerm`: 2 aggressor, 3 TEMP ALLY, 4 TEMP ENEMY, 7 criminal). Bit = 1 << tag (**Verified**, `FUN_1405e20e0`).
- **Keys**: an NPC's key is its **squad**: `FUN_140671840` builds it from the character's own handle (`+0x58`) as type 1 with the
  handle's container and container serial (its platoon) and slot and serial 0, so every write and lookup about one member of a squad
  is about all of them (**Verified**: decompile of `FUN_140671840`, read by `FUN_140673a90` and written by `FUN_140674300`; in an
  original-written save the `tags<i>` handles are such squad keys, full handles of player characters, or the player entry's). So a squad
  that tags one attacker TEMP ENEMY regards the attacker's whole squad as enemies (**Observed** with the harness on the original 1.0.65,
  #2890's save, where the wolves had fought the player character at load: the moment the pack's leader took it as its target again, its
  sensed enemies went from 0 to all 6 wolves, while the wolves' own stayed 0). All player-faction characters share **one** "player" entry for long-term tags, time and lookups
  (`FUN_140671840`), while short-term tags are written per character (`FUN_140674300`); the squad's TEMP ALLY on any player character
  is one bool (`memory +0x28`), which is also what a TEMP ALLY query about a player character returns. Meitou (`SquadMemory`) keys an
  NPC per character, so a tag on one member covers only that member (in #2890's scene its sleeping pack stays down while the leader
  fights); a squad key of an original save is given to every member of that squad when the squad is made ([save](../formats/save.md#squad-memory)).
- **Long-term write** (`FUN_140673930`, via `FUN_140673a20(self, other, tag)`): DA 19 and the end of an event-1 conversation (tag 0, so
  "met"; other events do not remember), DA 29 (5), the witness and relation deeds ([factions 3.5](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile)),
  event 13 (3 freed me, with short TEMP ALLY, unless the speaker squad holds captor: `FUN_140684990`, run before a line is chosen, only for a speaker that is awake), a cage put-in (`Task_PutInSomething`
  `FUN_140358670`: the prisoner's squad tags the putter 5 captor), and the slave windows (selling: the sold one's squad tags the customer 5; buying: the freed one's squad tags the buyer 3,
  [economy 12](economy.md#12-slaves-prisoners-animals)). Meitou writes these (`DialogueSystem.Freed` / `Captured`, `FactionDeeds.CagedHook`, `CharacterTrade`); the blow tags 9 (`FactionDeeds.Remember`) and 7 / 8 ([squad defeat](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile), `Combat.SquadDefeat`) too; the witness tags of
  [factions 3.5](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile) are not written yet.
- **Event 15 I_DEFEATED_SQUAD** (**Verified**, decompile): fired by the melee hit `FUN_1404394f0` (the only call with a literal 15), from the striker at the victim, after
  tags 7 / 8, when the blow downs or kills the last standing member of the victim's squad ([squad defeat](factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile));
  no squad comparison, the [firing](#firing-an-event) refusals only. Meitou: `Combat.SquadDefeat`, a `DialogueEvent` deferred a tick.
- **Short-term write** (`FUN_140674300`): never TEMP ENEMY on the squad's own faction; a TEMP ALLY on a player character sets the bool;
  for a player character the squad's player entry takes the time. The character-level wrapper `FUN_1406744a0` also skips TEMP ENEMY on
  an allied faction or one the character regards as friendly. Cleared by `FUN_1406788d0` (contract code clears 4, 7, 2).
- **Attack effects 6, 55, 57** (`FUN_140680560`, **Verified**): forced sense of the target, the speaker's queue cleared, the squad TEMP ENEMY tag, then only for a speaker whose faction is not the player's (or whose AI's `+0x20` object `+0x60` is 0) `FUN_1405d20d0(speaker, 0, 0x65 | 0xf8, target)`: an Assault order, goal 101 (248 for 55: list B `!159`, a 0.3 + 2r h commitment). Its finder `FUN_140793eb0` takes the best known, in-area, standing, not imprisoned member of the target's squad. Meitou: the order through `PlayerOrders.Give` (`Ai.EngineOrders`; its fight `CombatSystem.EngageOrder` on the member `AiSystem.AssaultTargetFor` picks, picked again after each fight until none is left; a target in deep water is not fought, [melee row gates](ai-tasks.md#combat-goals)); a player-faction speaker holding an order gets none (`PlayerOrders.Holds`) and is not stopped, its front planned again as after the original's stop.
- **Attacks write TEMP ENEMY** (**Observed**, decompile; names KenshiLib 1ce4a16): the attacked character's squad tags its attacker 4
  through the wrapper in `AI::underMeleeAttack` (also reached from being targeted, [combat](combat.md#fight-lifecycle-and-orders)),
  `AI::underRangedAttack`, `Character::hitByMeleeAttack`, `CombatClass::_iHitYouAreYouHit` and `Character::iShotYou`. So an assault on one
  member makes the attacker an enemy of the whole squad (slot 125 below) at any relation, and its attack-on-sight members (goal 16) join.
  `Character::attackTarget(self, target)` (`FUN_1405cb0a0`, **Verified**: adds the target to self's threats list, AI `+0x78` = SensoryData
  `+0x50`, add-unique; forces its sense; tags it 4 on self's squad; queues an immediate update, no replan request) is called only by:
  a missed stealth KO (`Task_StealthKO`: both squads tag each other 4, then the victim goes for the attacker), a failed kidnap
  (`Task_Kidnapping`: the victim tags the kidnapper 4 and long-term 1, then goes for it), alarm investigators (`Task_InvestigateAlarms`:
  sensed characters of a faction hostile to theirs), DA 56 MASSIVE_ALARM, and the witness function `SensoryData::assessCrimes`: every
  reacting crime case ends by tagging the culprit short-term 7 criminal, setting its crime timer to 20 and, when the witness is the crime's
  victim (a trespass's victim is the witness that called it), `attackTarget` on the culprit. The player's attack orders do not call it.
  The list's readers (**Verified**): the character tick's immediate-threat latch `FUN_1404378f0` (Character `+0x2b0` for a listed character
  within 40, run before the AI update in `FUN_1405d00b0`), 32's desire `FUN_140599d20` (0.7 for a listed character within 181.7 whose running
  task's aggression, status `+0xa0`, is above 0), row 13's candidates `FUN_1405cb150` (the engaged list, then this list, then its own target
  while fighting) and the danger score `FUN_1405a0b50`. The sense pass `FUN_14085a070` empties the list at its start (count `+0x58` = 0) and
  re-adds only characters whose fight targets the looker, so an entry of a character not attacking it lasts to the looker's next sense pass.
  So the chooser sees only the immediate flag (32's desire 1 within 40) and tag 4, which the attack-on-sight finders read (Meitou
  `AggroSystem.Threaten`).
  Short tags fade (**Verified**, `FUN_1406724e0` from the platoon slow step `FUN_1404ff060`, threshold 6.0 read from the exe): an entry
  whose game hours since its last write, truncated, exceed 6 (so 7 h) loses all its short tags; the entry stays unless the memory holds more than 40 entries and it is older than 48 h and its character is not a resolving player-faction one (then it is erased, `SquadMemory.Forget`, **Verified**); long tags, time and the player TEMP ALLY bool
  stay (Meitou: `SquadMemory.Age`). Besides that, the perception update (`SensoryData::add`, `FUN_1408580d0`) clears it (`FUN_1406788d0`, bit 4 of the looker's platoon memory) when slot 125
  calls the target an enemy and it is imprisoned (`+0x2f8` 2) or a slave in state 1 owned by the looker's faction (`FUN_14032e2a0`: owner hand set, chained
  flag `+0x320`, owner faction status `+0xe0` = the looker's), tagging it NEUTRAL instead (**Verified**, decompile). Meitou (`AggroSystem.EnemyUnlessHeld`):
  both arms, the slave's with its chained test (`LockSystem.Chained`), also for one fighting the looker, and a cached ENEMY on such a character is worked out again at once (#904, #3838).
  So an own slave out of its shackles keeps a TEMP_ENEMY tag (DA 6 of `Slaver witness slave lockpicking`, the crime victim's) and stays ENEMY: the guards' fight finds it (#1660). Meitou (`DialogueSystem.TagEnemy`): the alert in `RetaliationSystem`, the stealth-KO
  miss, the crime victim (`CrimeSystem.Witnesses`: `AttackTarget`, threats list and tag, and the criminal tag 7), DA 56, the
  failed kidnap ([carry-loot](carry-loot.md#kidnapping)) and the alarm investigators ([economy](economy.md#town-alarms)).
- **Readers**: DC 18 (`FUN_140673290`: hours since the time, **9999.99** when never noted), DC 20 (an entry exists), DC 23, DC 52
  (long & 0xc), DC 53 (long & 0x2b0), "regards as friendly" (`FUN_1407923d0`, Character slot 126: same faction; not with TEMP ENEMY;
  yes with TEMP ALLY or love; else faction ally, with its flag set the faction a working disguise gives, `FUN_1407c0520`) and "regards as
  enemy" (`FUN_14079c950`, slot 125): TEMP ENEMY makes, and TEMP ALLY unmakes, an enemy across faction relations; `FUN_140599390` (a grudge: long & 0x7b2 or short & 0xb6).
- **"Regards as enemy" in order** (`FUN_14079c950(A, B)`, **Observed**): the same faction: no. Otherwise: A's squad holds TEMP ENEMY on B, or A's
  faction is the player's and B's squad holds TEMP ENEMY on A: yes; A's squad holds TEMP ALLY on B: no; else the faction relation test (hostile
  A -> B plus extra gates for disguise, coexistence and a flag at faction `+0x1d0`).
- **Save** (platoon, **Observed**: writer `FUN_1406789e0`, reader `FUN_140678cb0`): per entry `i` from 0 the entry's character handle under
  `tags<i>`, ints `taglong<i>` and `tagshort<i>`, float `tagtime<i>` (the double time cast to float); the reader stops at the first missing
  `taglong<i>`. Meitou's own keys:
  [save](../formats/save.md#squad-memory).

## Conditions

Meitou with several players (`DialogueSystem.SubjectFallback`, engine choice): "the player" of a missing target is every played seat of the
conversation's faction (its player character's, else a campaign's target for its announcement, else any), the nearest selected character deciding.

`FUN_140676950`. `who` 0 = the speaker, **any other value = the target** (`FUN_140678f30`). `B` = value > 0. DC 13 and DC 76 are answered
first from what was passed. With no target (`who` ≠ 0) every other DC, 11 and 12 included, first takes **the player's selected object
nearest the speaker** (`FUN_1407f4ba0`: squared distance, no radius cap, the limit constant reads FLT_MAX; the first of equals; the list is
the one `FUN_1407f5520` reads "the first selected object" from, **Observed**), else the **first member of the active squad**
(`FUN_1407f5710`), as the subject for this and every later condition, and **stores it as the dialogue's target** (`+0x160`). Only when
the player has neither does the faction-level test `FUN_140671530` run, returned as is (no comparison with B): DC 1 = Me's faction's
relation to the player's faction, DC 2 = the player's money, DC 3 = the player faction's global trust (all Num2), every other DC
true (DC 10 included; DC 11 and 12 never get here). DC 1, 2, 3 reach the same function even with a subject (DC 1/3 then read the subject's
faction), and DC 2 and 12 never read it. **Verified** (decompile). Meitou: `Condition` / `SubjectFallback`; the target is stored unless the
Talk menu's dry run is picking.
- **Never the speaker** (`FUN_1406717c0`, **Verified**, decompile): for DC 16, 18, 20, 50, 52-55, 61 and 65 a subject that is the speaker
  (`who` 0, or a target that is the speaker) becomes the target the line check was given (none: no subject, so the faction-level test, true),
  else, when that is the speaker too, the state's target (`+0x158`), else its starter (`+0x2a0`). So DC 65 with `who` 0 compares the target's race
  group with the speaker's (Playable Eyegore's Lesser Eyegore recruit asks it as "not the same race", #2199). Meitou: `AnotherThanSpeaker`.
- A code the switch does not handle (0, 80 and up: mod and plugin codes too) passes whatever its value: it ends in `FUN_140671530`, which
  answers true for any code but 1-3 (**Verified**, the disassembly's paths traced for codes 0-1009, with and without a subject). The loader
  (`FUN_14067b070`) keeps every code but 23 and 26 in the list, and the check (`FUN_140678f30`) tests all of them.
- **Bool** conditions return computed == B (compare-by ignored; value 1 must hold, 0 must not).
- **Num3**: compare-by 1 `<`, 2 `>`, else `==`. **Num2**: compare-by 1 `<`, else `>=`.

| DC | Computes (S = subject, Me = speaker) | Style |
|---|---|---|
| 1 RELATIONS | Me's faction's relation to S's faction (−100..100) | Num2 |
| 2 PLAYERMONEY | the player faction's money, any `who` | Num2 |
| 3 REPUTATION | S's faction's global trust (FactionRelations `+0x18`), as an int (`FUN_140671530`: the faction object `+0x78`, then `+0x18`). **Verified** by reading both functions: DA 5 adds to the **speaker's** faction, DC 3 reads the **subject's**, so they meet only for `who` 0 | Num2 |
| 4 / 5 CARRYING_BOUNTY_ALIVE / DEAD | S carries a living / dead body with a bounty for Me's faction, claimed or not, or a diplomat (NPC class 5) of a faction Me's own is hostile to (`FUN_1406b26d0`: another faction, relation at or below -30) (**Verified**, disassembly). Meitou `DialogueSystem.TurnsIn` | Bool |
| 6, 15, 34, 51 | not evaluated, always pass | - |
| 7 / 8 IMPRISONED_BY_TARGET / OTHER | S caged (in-something state 2) by Me's faction (7) or another (8); when S is Me, by the target's faction; no target: !B | Bool |
| 9 IS_A_TRADER | S's SQUAD_TEMPLATE has `is trader`, whatever the squad stocks (`FUN_1405cff70`, [who trades](economy.md#who-trades)) | Bool |
| 10 FACTION_RANK | the player's rank in Me's faction ([faction rank](factions-squads-towns.md#32-faction-rank)), any `who` | Num3 |
| 11 BUILDING_IS_CLOSED_AND_SECURED | Me's squad's "house locked" flag (`homelok`, platoon AI object `+0xe8` via `FUN_140791ba0`: Character `+0x658` -> `+0x78` -> `+0xf8`), the byte state 87 reads and Task_LockDoor sets ([locks](locks.md#doors); **Verified**: case 0xb of `FUN_140676950`, setter `FUN_1407933a0`), whatever `who` says; Meitou reads its home's flag, `LockSystem.IsHouseLocked` | Bool |
| 12 PLAYER_TECH_LEVEL | the research manager's tech level, `*(*(game + 0x38) + 8)` (**Observed**; the manager's level is the one [research](buildings-production.md#research) raises, 1 at the start), any `who` | Num3 |
| 13 NUM_DIALOG_EVENT_REPEATS | Me's counter for the current event | Num3 |
| 14 IS_IMPRISONED | S is caged | Bool |
| 16 TARGET_IN_TALKING_RANGE | S on Me's floor (`getFloor`, vfunc `+0x60`, the RootObject's `floorNum` `+0xA4`; outdoors 0) and nearer than 260 (squared distance below 67600, `DAT_1416fdfec`); another floor reads false at any distance (**Verified**, case 0x10 of `FUN_140676950`). Meitou `DialogueSystem.InTalkingRange` (floors `SightMap.FloorOf`) | Bool |
| 17 IN_MY_BUILDING | Me's squad's home building (`Ownerships::_homeBuilding` at `+0x40` via `FUN_1407956a0`), falling back to the building Me stands inside (`Character::isIndoors` slot 59) when the squad has none (e.g. bar squads); true when set and `S->isIndoors()` equals it (**Verified**, disassembly of `FUN_140676950` case `0x11`). Meitou `DialogueSystem.InMyBuilding`: the building its AI picks for a squad without a home (`AiSystem.AssignHome`, engine choice) does not count as its home here or in DC 11 (`CrimeSystem.HomeOf`, #4456) | Bool |
| 18 TARGET_LAST_SEEN_X_HOURS_AGO | hours since Me's squad last noted S ([memory](#squad-memory)), 9999.99 never | Num2 |
| 19 IS_LEADER | S leads its squad | Bool |
| 20 MET_TARGET_BEFORE | Me's squad memory has an entry for S | Bool |
| 21 / 22 WEAKER / STRONGER_THAN_ME | status float `+0x90` (Character `+0x1a0`): 21 is Me's > S's × 1.5, 22 is S's > Me's × 1.5, strict (**Observed**, re-read in `FUN_140676950`). The float is written every update by `FUN_140852a30`: (strength x stat scale + melee attack rating `FUN_140884ee0` + defence rating `FUN_140886290`) / 3, x 0.1 for a non-animal with no weapon equipped (**Observed**; Meitou `CombatSystem.Rating`, computed when asked) | Bool |
| 24 IS_ALLY / 25 IS_ENEMY | relation ≥ 50 (or allied, or own) / ≤ −30 and not own | Bool |
| 27 BROKEN_LEG, 28 BROKEN_ARM, 29 DAMAGED_HEAD (< 0.2), 30/42 NEARLY_KO (< 0.1), 41 IS_KO, 44 IS_DEAD | S's body | Bool |
| 31 IN_A_NON_PLAYER_TOWN | S's [status town](carry-loot.md#the-status-town) (`+0x88`, through Character slot 14), not the town radius: so a character that has been in a town still reads as in it out to 1.5 x the radius. True when that town is set, its faction is not the player's, its type is neither 0 (nest) nor 8 (nest marker), and, for type 4 (ruins), it is the speaker's platoon's ownership town (`FUN_1407956a0` `+0x30`); false otherwise (**Verified**, case 0x1f of `FUN_140676950`). The `noble hunter` leader's hunt root (63289-Dialogue.mod, event 3, DA 6 on "Begin the hunt!") needs DC 31 false for the speaker, so the hunt never starts inside a town or within that 1.5 x band on the way out; the captain's make-way root (56048-rebirth.mod) needs it true for the target and ends in DA 6 on a target that stays within DC 16 range without running (**Verified** by `probe talk` on both). Meitou `DialogueSystem.InNonPlayerTown`, the status town as `AiSystem.StatusTownAt` would next write it | Bool |
| 32 IS_RUNNING | S runs (Me: always B) | Bool |
| 33 COPS_AROUND | Me senses law enforcement | Bool |
| 35 SQUAD_SIZE, 37 NUM_BACKPACKS | S's squad: members / members with a backpack in the backpack slot (`FUN_1405cb320`) | Num3 |
| 36 IS_PLAYER | S's faction is the player's | Bool |
| 38 SQUAD_ONLY_ANIMALS, 43 SQUAD_IS_DOWN, 72 MIXED_GENDER_GROUP | S's squad | Bool |
| 39 IS_OUTNUMBERED | S's counters (the object at S's `+0x650` + 0x28, Character slot 13 `FUN_1405c8700`): `+0x94` > `+0x4c` × 1.3, strict (**Observed**; the counts are `SensoryData` numEnemies and numConsciousAllies, [ragdolls](ragdolls.md); Meitou: `BodySystem.Senses`) | Bool |
| 40 / 47 BOUNTY_AMOUNT_PERCEIVED / ACTUAL | S's bounty with Me's faction (perceived: only while recognised) | Num2 |
| 45 IS_FEMALE | S's race is female | Bool |
| 46 CARRYING_SOMEONE_TO_ENSLAVE | S carries a living adventurer, bandit, slave or civilian. Carrying nobody, the result is `!(value > 0)`; carrying anyone, value 0 is always false (**Verified**, `FUN_140676950` case 0x2e; the slavers' "A new slave?" line needs the speaker at value 0, carrying nobody). Carrying, it also needs `FUN_1405a0f10` above 0, which is 0 when Me regards the body as friendly (vfunc `0x3f0` with 1, slot 126; **Verified**, disassembly; Meitou uses `DialogueSystem.RegardsFriendly(..., disguise: true)`, checked by `DialogueTests`); nothing tests a sale already made, so a body still carried after DA 40 is offered again (Meitou: [engine choices](#meitou-design)) | asymmetric |
| 48 IM_UNARMED | S has no weapon | Bool |
| 49 TOWN_HAS_FORTIFICATIONS_WALLS, 58 TOWN_WALLS_LOCKED_UP | S's current town (Character slot 14 `FUN_1405e1ed0` -> `+0x88`) has a building of the gate class near Me: town slot 97 `FUN_140929910` returns the nearest member of the town's gate set with a non-null Building slot 123 (49 is true when any exists, wherever it is). The gate set (Town `+0x390`, a boost unordered set of handles, **Verified** by the Town constructor `FUN_140934ae0`; slot 94 `hasGates` is its size > 0) is only added to through Town slot 95, by Building slot 138: the base `FUN_140551b20` adds a building whose record has `is gateway` (it runs from the Building constructor `FUN_14055ca90`, before the subclass exists), GatewayBuilding's `FUN_1405531d0` adds itself unconditionally, but slot 138 is otherwise called only when a building is upgraded or downgraded in place (slots 75 / 76). No Town function removes from it. Slot 96/97's per-entry test (`+0x18` == 0) is the stored handle's type (handle `+8`, the node's handle starts at `+0x10`) being BUILDING (0), as `FUN_140792310` tests a handle. Slot 123 is non-null only for GatewayBuilding (`FUN_14057be90` returns itself), which the factory `FUN_14057cc70` makes for a record with `is wall gate`. So a building counts when its record has both flags (or it is a wall gate upgraded or downgraded since it was made), built or not, damaged or not, while its handle resolves (**Verified**, the functions named). Base data: 13 records have `is gateway`, 11 `is wall gate`; all 11 but Ancient Lab Ramp (rebirth, no upgrade chain) have both; Wall B Gate has `is gateway` only (a WallBuilding: in the set, not counted) (**Verified**, gamedata dump) / town slot 96 `FUN_140929820` (also the campaign assault's breach test, [campaigns](factions-squads-towns.md#campaigns)) scans the same set with the same per-entry and slot 123 tests and keeps a gate only when it has a first door (Building slot 124, `FUN_1400f7080`: the first entry of its door list; a destroyed building has no doors, [locks](locks.md#doors)) and `FUN_140547930` holds: that door's gate code (`+0x378`, a word) differs from the building's own code (slot 35 `FUN_1405947b0`: the code of the object its `+0x80` handle names, else its own RootObject `+0xA0`). These are the gate-code pass's first and second codes of the gate ([gate codes](pathfinding.md#gate-codes)): a gate is kept when they differ. The result is true when at least one gate is kept and no kept gate's first door is in state `+0x380` 1 (open); closed, opening and closing count as locked; no lock, broken flag or damage is read (**Verified**, the functions named). No town, or no kept gate, reads `!B` for both. 49 has no use in the data (**Observed**). Meitou: S's status town (`DialogueSystem.StatusTownOf`), a placed one or a player outpost (slot 138 adds to whatever town the building's town handle `+0x1d0` resolves to, `FUN_1400f6c20`, so an outpost's own gates fill its set the same way); 49 `DialogueSystem.HasGates` (a building or outpost site, complete or not, whose record has both flags; an in-place upgrade into a wall gate without `is gateway` is not tracked, and the base data has none), 58 and the campaign breach test `LockSystem.GatesLockedUp` over the town's buildings (door fixtures carry `InGateSet`; door 0's `Fixture.GateCode` against the code the last gate-code pass gave the building, -1 before one: so before the first labelling every gate is kept, [gate codes](pathfinding.md#gate-codes)) | Bool |
| 57 WITHIN_TOWN_WALLS | S's gate code > 0 (Character slot 35 `FUN_140792200`, `amInsideTownWalls`, [gate codes](pathfinding.md#gate-codes)): refreshed from S's building (a gateway gives the code of the side S stands on) and cached at `+0xA0`, else the code the gate pass gave S (**Verified**, decompile `FUN_140676950`). Meitou reads the gate code of an object at S's position (in an interior its building's, [gate codes](pathfinding.md#gate-codes)); no gate pass yet counts as outside | Bool |
| 50 TARGET_IS_MY_MISSION_TARGET | S is Me's squad's mission target (`FUN_140792e00`) | Bool |
| 52 / 53 I_LOVE / I_HATE_THIS_GUY | Me's squad's long-term tags on S & 0xc / & 0x2b0 (`FUN_140599590`, `FUN_1405995d0`) | Bool |
| 54 I_SHOULD_SCREW_THIS_GUY_OVER | `FUN_14059a7b0`, each rule overriding the earlier: either is a bandit; no if both share an NPC class; yes if Me is traitorous (personality 2); no if Me regards S as friendly; no if Me is honourable (1); yes if S's faction owns Me as a slave (status `+0xe0`); no if Me loves S; yes if it hates S; yes if S is dead | Bool |
| 55 I_SHOULD_HELP_THIS_GUY | `FUN_14059a670`: the same NPC class; no if Me is traitorous or a bandit; yes if Me regards S as friendly; yes if both are honourable; yes if it loves S; no if it hates S | Bool |
| 56 IN_COMBAT, 67 IS_SNEAKING (not in combat), 71 STARVING (nutrition < 1.7), 79 HAS_ROBOT_LIMBS | S | Bool |
| 59 IS_SLAVE (state 1/2), 62 IS_ESCAPED_SLAVE (state > 1), 61 TARGET_IS_SLAVE_OF_MY_FACTION | S's slave state | Bool |
| 60 HAS_A_BASE_NEARBY | a town of S's faction within 23040 of Me | Bool |
| 63 IS_IN_LOCKED_CAGE, 64 WEARING_LOCKED_SHACKLES | S's lock | Bool |
| 65 IS_SAME_RACE_AS_ME | S's RACE_GROUP = Me's (race +0x120; two races in no group compare equal, **Verified** `FUN_140676950`) | Bool |
| 66 CAN_AFFORD_BOUNTY | S is a player character and the player's money ≥ its bounty | Bool |
| 68 IS_INDOORS | S's building handle is set (slot 59 `FUN_1405ce020`: its carrier's, its bed's or cage's building, else the one it stands in) | Bool |
| 69 HAS_ILLEGAL_ITEM | members of S's squad that are S or that Me perceives (`FUN_140855960`) carry an item of the set at `+0x100` of Me's town's faction (else Me's faction) (`FUN_140745f70`, any quantity, one scan of the item list of the carrier's inventory `+0x2e8`; **Observed** by a player report 2026-11-15: the worn backpack's contents are found, a bag carried in the grid is not, so contraband in one is never found; Meitou fix "Bags in the inventory", on by default, also searches carried bags, `World.BagSearchFix`); each carrier found (its first such item) posts "{1} has been discovered smuggling {2}" and becomes the dialogue's target (`FUN_140671930`, [retargeting](#retargeting); Meitou: not yet); the result is the 0/1 found. **Observed** (KenshiLib 1ce4a16: Faction +0x90 `tradeCulture`, its `illegalItems` set at +0x68, the tree head 8 further): the set is the faction culture's `illegal goods`; base data: Holy Nation lists Hashish and the forbidden books its gate guards' lines name (DIALOGUE 52700, event 1; Shek gate guard 9553, event 1; Empire gate guard 9521, event 3) | Num2 on 0/1 |
| 70 USING_MY_TRAINING_EQUIPMENT | S's `+0x158` is Me's faction (**Verified**, `FUN_140676950` case 0x46): the faction of the training dummy S is using, the field event 59 reads ([ambient conversations](#ambient-conversations)); Meitou `DialogueSystem.TrainingDummyOwner` | Bool |
| 73 TOWN_LEVEL_CURRENT_LOCATION / 74 PLAYERS_BEST_TOWN_LEVEL | Me's current building (Character slot 15 `+0x78`) has a town (Building slot 77) whose faction is the player's: its `+0x388` ([plevel](factions-squads-towns.md)); otherwise false whatever the value (73) / the highest `+0x388` over the player faction's towns (`FUN_140928cc0`), −1 with none (74). Meitou: placed towns of the player's faction count with their kept level (`PopulationSystem.LevelOf`) | Num3 |
| 75 IN_A_PLAYER_TOWN | S's [status town](carry-loot.md#the-status-town) (`+0x88`, through Character slot 14) is set and its faction is the player's (`+0x250`), whatever the town's type: so a player outpost counts, and so does a town out to 1.5 x its radius once entered (**Verified**, case 0x4b of `FUN_140676950`). Meitou `DialogueSystem.InPlayerTown`, the status town as for DC 31 | Bool |
| 76 TARGET_CHARACTER_EXISTS | there is a subject | Bool |
| 77 IS_RECRUITABLE | no while the player faction holds CONSTANTS `max faction size` characters (`DAT_142133f50`, summed over its squads), for S of combat level ≥ 25 (`FUN_140885050`: the mean of max(martial arts, melee attack), max(dodge, melee defence), max(dexterity, strength), the stored CharStats values) or of class law, military, trader or diplomat; yes otherwise (**Verified**, decompile of case 0x4d) | Bool |
| 78 HAS_AI_CONTRACT | Me's AI's contract slot (`FUN_140507070` `+0x210`) is set | Bool |

## Effects

`FUN_140680560(dialogue, line)`, run when a line is said or a reply clicked, in this order:
0. With BFrizz's Extra Extensions, its [item actions](#extra-extensions-item-actions) and [variable effects](#variables) (its hook runs ahead
   of the function).
1. `unlocks` (listed unlocked, **and the current dialogue locked**), `unlock but keep me` (listed unlocked), `locks`: the speaker's own
   lock map (the state `FUN_140680560` runs on: the owner's, or for a chained bubble line its speaker's, [chain](#ambient-conversations)).
2. `interrupt` stored as the pending event-1 dialogue.
3. `change relations`: each listed faction's relation **toward the player faction** += val0 ("Relations with {1} improved by {2}" /
   "decreased by {2}").
4. `crowd trigger`: runs when the line has one and not (event 74 and the line's parent has no parent of its own: the line `+0x230` is
   its parent, **Verified** disassembly 0x140681166-0x14068121b; so only a direct child of a root is skipped in event 74). The loader
   (`FUN_14067d260`) keeps the first reference that resolves; its val0 is never read (**Verified**). Every member of the squad of the state's
   owner (`FUN_140791b10`: the speaker, [chain](#ambient-conversations)), the owner and the speaker included (the loop over the list `+0x58` /
   `+0x60` skips nobody, **Verified**), is started with `FUN_140683f90(member's state, target, root, 74, force 1)` unless it is down (vfunc `0x30`, `FUN_1405c9e10`: dead,
   unconscious, playing dead, ragdolled or carried), an animal (vfunc `0x248`) or in a bed (`+0x2f8` 1); **Verified** in `FUN_140680560`.
   No test for combat, being held, or a cage (`+0x2f8` 2): those members are started too. `force` (`FUN_140683f90`) skips the refusal for
   a member whose dialogue state is busy (idle byte `+0x148` 0): the state is reset without `FUN_140674830` (no counter) and the new
   root's first line replaces what it was saying. So the line that sets the crowd off is shown (text and bubble come before the effects,
   `FUN_140683910`) and at once replaced by its speaker's crowd line, and the rest of its chain is lost: **Verified** (probe of the install's
   data) 4 of the 93 lines with a crowd trigger have child lines. Meitou (`DialogueSystem.CrowdTrigger`, `StartBubbles(force)`): as the original;
   a crowd member in the open player conversation is still refused (engine choice); a caged speaker's bubble goes on.
5. `give item` to the target (val0 2..49 = stack count; "Received" + the item's name). **Verified** (probe): 45 uses, food, kits, notes.
6. `trigger campaign` (if the speaker's squad is not in one) at the target's home town or the player town nearest the speaker
   ([campaigns](factions-squads-towns.md#campaigns)).
7. The DA effects in data order (below).
8. Non-player speaker squads only (`FUN_140273330`): `change AI` (`FUN_140272430`: the squad's packages replaced by that AI_PACKAGE,
   every member's AI reset, the package built with no target), then `AI contract` (`FUN_140272740`: that package run as the contract,
   val0 hours, aimed at the dialogue target). **Verified** (probe): `change AI` 190 uses (168 "Escaping slave- run away solo"),
   `AI contract` 169 (Bodyguard 1-72 h, escaping slaves 1 h, "contract Mercenary outpost guard" 48-192 h). Bodyguard's goals
   "Bodyguard mission target" (enum 45) and "follow mission target" (44) target SQUAD_MISSION; its `contract end talk passive` is said
   on contract end (event 30).

A recruit into a full player squad ends the conversation with "It looks like your squad is a little full." and skips the rest.

Every order a DA gives goes through `FUN_1405d20d0` with permanent 0 and the zero point but DA 56's, so it lands in the order queue (**Verified**, disassembly of
the 16 calls; [order givers](ai-tasks.md#order-givers)); each has the clear flag but the 112 queued behind a 213 or 240 and DA 56's 29. The check `FUN_1405d1940` can
refuse only the 4 (an arm) and the 213 (the carrying arm); a refused 213 still lets its 112 through. None of these tests the receiver's faction but DA 6, 55 and 57.

### Recruiting

DA 3 / 18 with a player-faction target (**Observed**, `FUN_140680560` → `FUN_140692820` → `FUN_1407ff8b0`; a non-player target's
squad simply takes the speaker in, unless a target flag at +0x1d0 is set):
- **Cap**: refused (the "little full" line) when the player faction already has CONSTANTS `max faction size` characters (30 in the base
  data). The three CONSTANTS limits sit side by side: `max squad size` (20), `max squads` (10), `max faction size`; the HUD's
  "{1,num}/{2,num}" counters show the faction and squad counts against the first and last.
- **Which squad**: the character leaves its platoon and the player faction's member add (`Faction::vfunc_5` → `FUN_1406b9c60`) puts it
  into the player's active squad (`FUN_1407f5520`, **Verified**: the cached squad `+0x2a8`, else the platoon of the first selected object,
  else the faction's first platoon `+0x218` (**Observed**; Meitou: first by squad index, then id), or its second when the first is the squad of the dead, the handle at `+0x2c8` that
  `FUN_1407f4960` fills with `__DEAD_SQUAD__` (**Observed**: the handle compare is vfunc 8); none when there is only the dead one. The
  talker's own squad is never a fallback. Meitou: `DialogueSystem.ActiveSquad`, the dead squad is never in `SquadManagement.PlayerSquads`), or, when that squad
  already holds `max squad size` members, into a new platoon of the SQUAD_TEMPLATE "blank squad" (`FUN_1407f4420`: made, added to the
  faction's platoon list at +0x210/+0x218). No `max squads` check there.
- **Meitou, multiplayer**: the recruit joins through the talker's player (the conversation window's seat, else a played seat that controls
  the talker's squad) and into the talker's squad while it has room and that player controls it, else their active squad; a squad they may
  not control is never used, a new blank one takes the recruit instead (`DialogueSystem.RecruitSquad`). Bought animals follow the same rule.
  A paid reply is checked once more when it is chosen, so that two players never pay for one recruit ([simulation](../simulation.md)).
- **Before the loop**, when the active squad's count plus the recruits exceeds `max squad size` and the faction already has `max squads`
  platoons, `FUN_1407f4420` also makes one platoon of the active squad's template (disassembly `1407ff928`-`1407ff978`); the recruits
  still go through the rule above, so that platoon stays empty (**Observed**, static). Meitou: `DialogueSystem.ExtraSquadAtTheCap` (also with the faction under its head cap, as `FUN_1407ff8b0` tests; **Verified** by the decompile).
- **Each recruit**: speed mode set to 2 (RUN; the same field DA 23 writes), NPC class (`+0x1a0 -> +0xdc`) set to 9 ADVENTURER (the
  value every player-faction character gets when made, `FUN_14062b210`); a character without its own dialogue package (+0x248) gets
  its record's `dialogue package player` (none: the player faction's `dialog default`) as its dialogue; every armour piece it carries
  loses its `uniform` faction (Armour+0x1e8, [economy](economy.md#5-runtime-unit-price-item-virtual-slots-81-and-82) prices uniforms at 0.3x).
- DA 3 then opens the character editor on the recruits (mode 1, [characters](../characters.md#character-editor)) and selects the first.
- **Verified** (base data scan, 2026-10-18): 332 DIALOG_ACTION records of DA 3 / 18, used by 250 lines in 125 dialogues (hire offers
  such as "hire me 2500", freed prisoners and escaped slaves asking to join, unique recruits such as Crumblejon), reached from mercenary
  and unique CHARACTER records and dialogue packages (drifters, beggars, bandits).
- **Through a contract's end**: Espher (Tengu's Vault, package `Vault Prisoner 1`) has no recruit line on talk. His cage opened (event 13,
  `Vault break`, the speaker in a United Cities town), he splits off (DA 28) and runs `change AI` `Escaping slave- run away solo` and `AI contract`
  `Escaping slave- work together Vault` (4 h, aimed at the opener), both of whose goal lists hold `get out of cage - escape` (207); at the
  contract's end, event 30 `Vault escapees` ends on "... But around you I feel safe." (DC 77, DA 18). That end talk fires once (`FUN_14026a110`),
  so a refused 30 ([firing](#firing-an-event)) loses him; a refused 13 leaves him in the opened cage until another release fires it (**Verified**,
  record dump of `Dialogue.mod` and decompile).

| DA | Effect |
|---|---|
| 1 TRADE | ends the conversation, opens trade with the speaker whatever its squad stocks (**Verified**, `FUN_140680560` case 1 → `FUN_1409524f0`: it tests only that the speaker, the target and the speaker's purse holder (its platoon, else its faction's, `FUN_140791b10`) exist; [who trades](economy.md#who-trades)) |
| 2 TALK_TO_LEADER | a player target: the speaker's squad leader (`FUN_140792b90`, may be the speaker) gets order 102 on the target ([above](#ambient-conversations)) |
| 3 / 18 JOIN_SQUAD_WITH_EDIT / FAST | the speaker joins the target's squad (player: recruited, its package becomes `dialogue package player`; 3 opens the editor, [characters](../characters.md)) |
| 4 AFFECT_RELATIONS, 5 AFFECT_REPUTATION | speaker's faction toward the target's: relation += val0 (clamp ±100) / the speaker's faction's global trust += val0, no clamp, whoever the target is (slot 9, `FUN_1406b2530`) |
| 6 ATTACK_CHASE_FOREVER, 55 ATTACK_STAY_NEAR_HOME, 57 ATTACK_IF_NO_COEXIST | the speaker notices a character target (`FUN_140858f40`), is stopped (`FUN_1405c8330`, which keeps the order queue, [what clears the queue](ai-tasks.md#what-clears-the-queue)), its squad tags the target TEMP ENEMY (`FUN_1406744a0`); task 101 (55: 248) goes to the speaker alone, but not to a player-faction speaker with an order queued (the tag is set anyway) (`FUN_1405d20d0` without its squad fan-out): mates join only through the tag and their own enemy scan (**Verified**, `FUN_140680560`); 57 only without coexistence |
| 7 GO_HOME | stopped (`FUN_1405c8330`), order 19 with the target (its clear empties the queue), the squad tags the target AGGRESSOR; said on a chase's give-up (event 60), the reset that follows wipes the order ([leaving a fight](combat.md#leaving-a-fight)). Row 19's finder (`FUN_14099f370`, **Verified**): the home building, else the home town; a squad with neither takes the nearer of two faction town searches as its home town (`FUN_1407ec8d0`, refused when its faction's player flag differs from the town's) and walks there |
| 8 TAKE_MONEY | the target's faction pays val0, no balance check ("Paid c.{1}") |
| 9 GIVE_MONEY | the target's faction gets val0 |
| 10 PAY_BOUNTY, 30 ARREST_TARGETS_CARRIED_PERSON, 49 CLEAR_BOUNTY | [economy 11.4-11.7](economy.md#114-claiming); 30 only when the speaker stands in its own ownership town (no test of where the target is, **Verified** disassembly `1406828d3`-`14068290e`); 30, 40 and 10 give the speaker order 213 on the carried body (clear), then 112 queued behind it (Meitou: `ArrestSystem.TakeOver`, after the line's other effects); 49 erases two ledger entries (the speaker's and the target's town's or jailer's booking faction) |
| 29 ARREST_TARGET | speaker in its own town and the target not an animal: the speaker gets orders 240 (capture, clear) and 112 (find a cage, queued behind it), the target squad remembers the speaker (flag 5); else the speaker squad's memory flag 4 and task 4 (attack) on the target. One predicate picks both (the speaker's ownership town is set and equals the town he stands in, and the target's vfunc `0x248` is 0), so an animal in town is attacked, **Verified** (`FUN_140680560` case 0x1d). Meitou: `ArrestSystem.CapturesInTown` (`InOwnTown` and no animal; engine reading of the town test) is asked once by `DialogueSystem` and drives the memory and `ArrestFromDialogue`'s orders alike (`ArrestSystem.OrderArrest`). **Verified** (probe): 176 uses ("You're under arrest!", "Thief!") |
| 11 CHARACTER_EDITOR | ends the conversation, opens the editor on the target |
| 12 FORCE_SPEECH_TIMER | the second speech timer (`+0x234`) = val0 ([Timing](#ambient-conversations)) |
| 13 DECLARE_WAR, 14 END_WAR | the speaker's faction's table, slots 8 / 7, about the target's ([factions 3.4](factions-squads-towns.md#34-changing-relations-observed-the-event-table-cross-checked-with-the-dialogue-action-numbers)) |
| 15 CLEAR_AI | the speaker platoon's AI object: `+0x130` = 1 and four lists emptied  |
| 16 FOLLOW_WHILE_TALKING, 17 THUG_HUNTER | orders 164 ("Following and talking": `Task_FollowAndTalk` only changes the vtable of the shared follow task `FUN_140333400`, so it follows with the stand-off 20 to 40 on the follower's side and the follow speed profile, [pathfinding](pathfinding.md#following), **Verified**; done once it and its target are both free of conversation or it is threatened, `+0x2b0`, slot 4 `FUN_14033bc90`, **Verified**; Meitou: the order's task is the movement follow (`Dialogue.DialogueOrders`), done through `TalkFollowers` once both are free of conversation or the target is gone), 165 ("Stalking", `Task_TownStalker`) given to the speaker on the target. 165 (**Verified**, `FUN_14034c430`, `FUN_140340360`, `FUN_14033bd60`): while the speaker has a [status town](carry-loot.md#the-status-town) it waits 300 outside that town's first gate (gateway or wall with gate, outside gate code not > 0) on the line from the centre, facing the target, while the target has a status town and is no farther from that town's centre; in a town with no such gate it follows the target without sending anything. Otherwise (the target out of its town or farther out, or the speaker in none) it follows the target and once sends event 26; done when both dialogues are free after that. Meitou: `TownStalkers.StepStalkers`; the outside code is the gate building's from the last labelling ([gate codes](pathfinding.md#gate-codes)), so before one no gate is skipped |
| 34 RUN_AWAY | its own goal lists emptied and rebuilt (`FUN_140621f80`), stopped (`FUN_1405c8330`), order 280 from the target (clear), the squad tags the target AGGRESSOR |
| 52 SUMMON_MY_SQUAD | every other member of the speaker's squad gets order 67 on the speaker (clear; no target, faction, distance or state test) |
| 19 REMEMBER_CHARACTER, 20 FLAG_TEMP_ALLY, 21 FLAG_TEMP_ENEMY | [squad memory](#squad-memory): long-term tag 0 / short-term 3 / 4 on the target |
| 23 MAKE_TARGET_RUN_FASTER | the target's speed mode = 2 |
| 25 TAG_ESCAPED_SLAVE | the target's slave state 2, its AI reset (9 uses) |
| 53 REMOVE_SLAVE_STATUS | a target in shackles or slave state: "Free!" floated in green over it and `Character_Unlock_Success`; then any target: slave state 0 through the setter (the owner handle kept), its perma-jobs destroyed (`FUN_140507280`), its worn shackles' lock broken (`FUN_140297db0`: lock `+0x21`) (**Verified**, `FUN_140680560` case 0x35; 2 uses) |
| 24 GIVE_TARGET_MY_SLAVES | each character on the speaker platoon's slave list is put down by its carrier if carried (`FUN_1405ce1e0`), then goes from that list to the target's platoon's list with the target's faction as owner (`FUN_14032e430`: no squad change, no cage release, slave state kept); the speaker's list is cleared (**Verified**, `FUN_140680560` case 0x18). All 5 uses are under event-39 roots |
| 47 SURRENDER_NON_HUMANS | members of the target's faction within 100 of the speaker whose race does not match the speaker's (`FUN_14042ecd0`: the same race or one of the member's RACE_GROUP) become slaves (`FUN_14032e590`: slave state 1, the owner handle stored) and remembered by its squad; the tests are only partly read (8 uses, Holy Nation) |
| 40 ENSLAVE_TARGETS_CARRIED_PERSON | slavery ([carry-loot](carry-loot.md)) |
| 28 SEPARATE_TO_MY_OWN_SQUAD | the speaker (the target when the speaker is of the player's faction), unless alone, gets a new platoon of its faction (`FUN_1407f4420`, the old one's template field `+0x108`) where it stands; first its member type (`+0x25c`, 4 a slave) is set to 0 and its perma-jobs destroyed (`FUN_140507280`, **Verified** `FUN_1405ce4e0`), so a slave loses job 187 and stops obeying its master while keeping its state and owner ([Obedient Slave](ai-tasks.md#slave-work-shout-and-capture)); the new squad copies the old one's memory (`FUN_1405e85e0`). Meitou, **Observed** (probe, a Rebirth slave released from its cage with its shackles off): its event 13 "I'm free..." lines carry DA 20 and DA 28, and it then plans with its new squad's escape goals |
| 32 ASSIGN_BOUNTY | with an amount, at a target with no pending crime (code `+0x148` 0): bounty += val0 for the speaker's faction. Without an amount, or at a target with a pending crime whatever the amount, a speaker whose CHARACTER has `assigns bounties` (59 base records) books that crime (`Character::canAssignBounties` `FUN_1405a4470`, **Verified**); others do nothing |
| 33 CRIME_ALARM | the speaker notices the target (the forced sense `FUN_140858f40` with its alarm flag: seen, alert 5 s; **Verified** `FUN_140680560`: no attack order and no squad tag; after the town alarm, when byte `+0x70` of the speaker's `+0x648` object is set, order 67 to the target with the target's building (clear); that byte is written only by the AI object's slot 1 `FUN_1405c6d20`, which Character slot 27 `FUN_1405c7c30` calls each frame: 1 while no task is installed at `+0x68`, 0 while one is, left as it was while ragdolled or carried (`FUN_1407d1440`), so the order goes to a speaker that ran no task at its last update (**Verified**, decompile; Meitou `DialogueSystem.NoTask`: an idle task), so the Hub's Holy Citizen crying "SKELETONS!" (DA 33 + 34) only runs, #648; Meitou `CrimeSystem.Alarm` → `AggroSystem.Alarm`); the target's crime timer 30 s and "recently wanted"; with a town (speaker not hostile to its faction): Trespassing on a target with no crime pending inside the speaker's non-public home, then the [town alarm](economy.md#town-alarms) at the target for its pending crime ("Alarm raised", at most every 30 s), [economy 11.2](economy.md#112-how-a-bounty-is-gained) |
| 35 INCREASE_FACTION_RANK | the speaker's faction's rank +1 while below val0 (0: no cap) (**Verified** by code) |
| 36 LOCK_THIS_DIALOG | locks the current dialogue |
| 37 / 38 / 39 ASSAULT / RETREAT / VICTORY_PHASE | the speaker's campaign phase: 1 (2 without a pt2 leader package), 2, 3 ([campaigns](factions-squads-towns.md#campaigns); 39 has no use in the data) |
| 41, 42, 43, 48 CHOOSE_* | the character trading window (slaves sold / bought, bail, animals; val0 price override), the speaker as the slaver; 41 / 42 do nothing when the target is the speaker ([economy 12](economy.md#12-slaves-prisoners-animals)). Base data: "trade slaves" (slaver bosses) and "Wandering slave trader" carry 41 and 42, Rebirth's boss 41, "Empire pro-slave" 42 with val0 1000 (**Verified** by probe) |
| 54 OPEN_NEAREST_GATE | the speaker's current town's gate nearest it (town slot 97) has its door opened (`FUN_140297040`) |
| 56 MASSIVE_ALARM | in a town: every member of every active squad of the speaker's faction perceives the target, tags it TEMP ENEMY (`FUN_1405cb0a0`), fires event 66 at it and gets order 29 to its position, appended behind its queued orders (clear 0); the speaker is among them |
| 58 KNOCKOUT | speaker `+0x4f8` = val0 (1 use) |
| 22 (empty), 26, 27, 31, 44, 45, 46, 50, 51, 59 | nothing in this executor |

## UI

**Verified** (layout files).
- `Kenshi_ConversationPanel.layout` (layer Middle, full-screen root, `position_real`): `NpcPanel` (Kenshi_FloatingPanelSkin, 0.25,
  0.6019, 0.4844 x 0.1389) with `NpcPortrait`, `NpcName` and the `NpcDialog` EditBox in a Kenshi_GenericTextBox frame;
  `PlayerPanel` (0.3542, 0.75, 0.2891 x 0.2519) with `PlayerPortrait`, `PlayerName`, the `PlayerDialog` ScrollView (choices),
  `MoneyLabelText` / `MoneyAmountText` ("c. {1,num}"); eight Kenshi_ConnectBarSkin bars.
- `Kenshi_SpeechPanel.layout` (layer Dialog, no input): Kenshi_SpeechPanelSkin (0.2344 x 0.0222) with `SpeechText` (Kenshi_WordWrapEmpty,
  centred, black shadow).

Code (**Observed**): the window (`FUN_140725740`, opened by `FUN_140727820`) names the speaker and the player character and renders
both portraits; choices use the MyGUI colours `DialogueTextOption` / `DialogueTextOptionHover`; the NPC frame grows to its text (Meitou keeps the layout's frame and scrolls a longer line under the EditBox's bar).
**Choices** (**Verified**, 1.0.68 decompile `FUN_1407239e0`, `FUN_140721fe0`, `FUN_140725740`; 0.05 = `DAT_141696c74`, `re/data_values.txt`):
each choice is a `Kenshi_WordWrapEmpty` EditBox (word-wrapped, Kenshi_StandardFont_Medium) in `PlayerDialog` captioned "N. text", 0.05 x the
canvas width in from each side, as high as its wrapped text, followed by a gap of 0.05 x the canvas height. The canvas is the view's size: the
layout's at the window's creation, after each layout the grown view's, so the next set's gaps use it. `PlayerPanel` becomes max(the rows'
total, the layout's `PlayerDialog` height) plus its other chrome, its children following their MyGUI align (frame, `PlayerDialog` and money
box Stretch), and is re-placed with its bottom margin to the screen kept, so it grows upward; `NpcPanel` keeps its gap above it. No choice
is cut. Meitou: `DialogueChoiceLayout` (issue #775: long choices were one clipped line). The
bubble (`FUN_140725f30`) uses Kenshi_StandardFont_Large or _Medium, sits 4 units above the "Bip01 Head" bone, and fades from opaque at
1000 to gone at 2500 units from the camera, the distance ×0.5 for large-font events, ×0.75 for the rest of the
[interrupting set](#firing-an-event), ×1 for the others; an interrupting bubble is clamped inside the screen, left and top edges winning (`FUN_140672320`,
`FUN_1407221c0`, flags `+0x149` / `+0x14a` set by `FUN_140683f90`; constants **Verified** from the exe). Meitou draws it as that layout
(`PlayerInterface.AddSpeech`): the skin and `DialogueBubbleText` #e6e6e6 with a black 1 px shadow, fitted to the wrapped text.

## Unknowns

T_WHOLE_SQUAD fan-out; how a childless closing line is shown in a player conversation; `isDialogDelivered`; DA 44-46; the KO event mask; the interjector pick rule; DA 15's lists, 58's field; the speech timer's unit; the unnamed short-term tags 1 and 5 (in the grudge mask).

## Meitou design

As built: [simulation](../simulation.md#dialogue). Speech bubbles (`DialogueSystem.Ambient`, `SpeechBubbles`): ambient lines are said as bubbles over the speaker's head, 2 + 0.12 x length seconds apart, the chain passing between speakers as in the original (the target's lines said by the target, interjectors by interjectors; a non-monologue root's first line goes to the log with no bubble and holds its speaker, [above](#ambient-conversations)). Started by the campaign announcement (event 2), crowd triggers (event 74), a contract's end talk (event 30), `DialogueEvent` commands from other systems, and the sight pass ([sight](#ambient-conversations), `DialogueSettings.AmbientEvents`, on in the game, which also gates the commands' event lines): one sensed character per update turn, so a squad notices the player at its sensing range (1500 in daylight by sight) and a leader holding the hold-up lines speaks once its own senses hold them. As in the original, nothing remembers a squad or target: a speaker's event is refused for 1.0 s after one of its lines (`DialogueSystem.CoolingDown`), so a guard's insult does not hold back its captain's warning, and a failed `chance temporary` roll is tried again on the next turn that reaches the target (the Red Sabres' attack root is 20%). Headless (no camera) only the player's characters are in view, so an NPC there gets only the unflagged budget's turns.

Engine choices: items that do not fit are dropped at the target's feet; contracts and `change AI` start on the next tick, and a contract's goals aimed at the squad mission follow the employer as squadmates follow a leader (row 44 needs a target and has no finder: its target is the goal's own, so the planner takes the goal as its own plan while the mission target lives); DA 29 is an arrest without a fine in the speaker's town and an attack elsewhere (`ArrestSystem`); DA 53's "Free!" is a bark, not a green float. DC 46 is false for a body the speaker already holds an order to lift or cage (213 / 112 from DA 10 / 30 / 40, `DialogueSystem.HandedTo`), so a body sold and still carried until the slaver's lift snatches it is not offered again (#1784). Events fired from other systems: 18-22 (first aid), 13 (shackles freed, a cage's lock picked), 41-43, 8, 17, 34, 57, 58 (each witness of a pending crime, once per crime at a player's character, `CrimeSystem`), 70 / 71 (a severed limb), 23 / 24 (seen every tick: a character down at the last look and up now; 24 when fighting or a hostile awake character is within sight), 60 (an NPC gives up a chase, at its target, [combat](combat.md#leaving-a-fight)), 46 (a jailer's release round), 44 (the police's spotting; the fine, the bail list and the surgeon's editor are the data's lines, [simulation](../simulation.md#arrest-and-jail)); DA 33 CRIME_ALARM raises the town alarm, which the investigators answer ([economy](economy.md#town-alarms)). DA 2: the leader's order 102 walks it up and stands it facing the target (`CharacterTask.Talk`, `ApproachQueue`), opening the event-1 conversation within talk range, quietly when it has nothing to say; a walk with no way there ends the order. DA 47 compares RACE records only (sub-races not read). DA 24's slave list is the slaves whose master is the speaker's squad (`CaptiveSystem.SlavesOf`); the target's squad becomes their master. DA 41 / 42 end the conversation and open the slave window as it closes ([simulation](../simulation.md#arrest-and-jail), which also fires event 51); DA 48 opens the animal-buying window ([animals](animals.md#buying-animals)). Contracts and `change AI` are saved on the PLATOON (`AiSave`, [save](../formats/save.md#npc-platoons-meitou-mapping)); a wild platoon's are not. Squad memory (`SquadMemory`, hashed, saved on the platoon, kept by a platoon whose squad leaves the world; [Squad memory](#squad-memory)): written by event-1 ends, DA 19-21, 6/55/57, 7, 29, 34, 47
(each enslaved one's squad remembers the speaker, tag 0: the decompile hides the tag), read by DC 18, 20, 23, 52-55; `AggroSystem` reads TEMP ENEMY / ALLY as `FUN_14079c950` does (a squad with a TEMP ENEMY tag scans even when its faction has no enemy present, so a tagged character of a friendly or neutral faction is attacked, and a TEMP ALLY one is spared),
and the deeds and witnesses of factions 3.5 do not write tags yet. Their orders are one-shot ([simulation](../simulation.md#dialogue)): 280 (DA 34) is one run of 2000 + 400 x random units from the target at full speed, 19 (DA 7) a walk to the
squad's home building, else its town, else its home centre, 67 (DA 33, 52) a run to the target's position when given; then the AI takes over (engine readings of the act-outs
of 280, 19, 67). DA 28: a new NPC squad keeps the old one's template and home radius, no town, and gets a
fresh AI mind. DA 56: loaded squads only; order 29 is the move order. DA 54 opens every door of the nearest gate
building. DA 13 / 14 use `PlayerRelations.DeclareWar` / `EndWar`. "Regards as friendly" leaves out the uniform disguise. DA 5 / DC 3 use the faction global trust (`FactionRelations.GlobalTrust`, saved as `meitou global trust`); DC 12 reads `ResearchState.TechLevel`, DC 74 the highest `PopulationSystem.TownLevel` over the player's outposts, DC 73 that of the outpost within the player-town extent of the speaker (engine reading of "current town"). Not built: DA 15,
39, 58;
event 25, 36 from the witness function, the witness cases' extra tests.
