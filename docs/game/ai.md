# AI

Original AI_PACKAGE/AI_TASK/Blackboard/Tasker/GOAP research from binary, enum/schema and merged
records. [ai-tasks](ai-tasks.md) is the authoritative task/class/condition registry; [simulation](../simulation.md#ai)
describes engine approximations. Preserve squad requests versus per-character decisions.

## Packages and goals

Package slot/class/signal, tiers, target/ending, time windows, weights and world-state rules are
record data, not hard-coded task names. Blackboard maintains squad/home/targets/requests; loading
packages and choosing goals are separate operations. Default character tasks/jobs/player orders,
urgent reactions, unloaded-platoon jobs and dialogue event eligibility have distinct branches.
Do not assume every factory Task_Blank goal has no behaviour outside that factory.

**Observed** scoring FUN_14050df10: filter hour (start<end half-open, overnight otherwise), missing
dialogue event and already-satisfied A. score=desire*weight*crowdFactor^n*m, n same type/target
mates, m1.25 for current type/target/second hand. Effect-state evaluation can scale positive
desire. Sticky current task floors0.4 before commitment expiry, caps0.05 after; while the
running task's own finished test (slot 4) fails, x1.25 again when score<1 ([finished tests](ai-tasks.md#finished-tests)). Drop nonpositive candidates; a candidate that is not current has its finder hand reset (its target stays, [commitment](ai-tasks.md#desire-and-commitment)), and is dropped when its fresh slot 4 and list A hold or
when it can run but neither acts nor has an effect (**Verified**). Candidates are keyed by score in an ordered map; while a key is taken the score gets +0.0001 (**Verified**, `FUN_14050df10`), so of equal scores the later-listed goal ranks first (tried highest first, `FUN_140510650`). The default task (IDLE, desire key 0.1, hours 0-100; set by `FUN_14050c030`) is no candidate: `FUN_140510ef0` tries it, at key 1.0, only after priorities 3, 2 and 1 all failed, and it is null until a setter wrote it ([precedence](ai-tasks.md#precedence) source 6). Desire, commitment and crowd factor per
type: [ai-tasks](ai-tasks.md#desire-and-commitment); exact A/B meanings remain unresolved.

The planner (`TaskPathfinder`, [ai-tasks](ai-tasks.md#planner), Observed) chains rows from a goal's effect and unmet B states to the
rows whose list A achieves them, best-first by desire, and queues the chain leaf first. The plan is kept and run task by task: a running
task ends by its own finished test and list A, a walk once the next task can run, or its hours and list B, and the next starts or the AI
plans again at once; the current goal with a task running is kept by the pick without a new plan (**Verified**,
[precedence](ai-tasks.md#precedence)).
Squad toggles inject sleep/ditch/sit goals; slave obedience uses role4. Player commands and job
queues must coexist without erasing urgent state. Squad-shared sensing, retreat and off-screen
routing use [perception](perception.md), [population](factions-squads-towns.md), [pathfinding](pathfinding.md).

### AI_TASK

| Field | Values | Label |
|---|---|---|
| `enum` | `taskType` 0..288 (289 names in `fcs_enums.def`); 108 distinct types are used | **Verified**: probe over all 124 records, every value is a valid index. The record `Name` is free text (101 of the 124 are descriptive phrases, not the enum name) that reads as matching its enum, except rebirth record 1532845 "Find and kidnap (raider) urgent" (255 SIT_ON_THRONE) and "eating food on the ground" (14 IDLE), which are **Observed** mod quirks |
| `classification` | TP_FLUFF 5 records, TP_NON_URGENT 82, TP_URGENT 37. The priority is the record's, not the type's: 112 has an urgent record (`Find and put in cage - urgent`, rebirth 1531905) and a non-urgent one (2620), 58 `Medic` / `Medic non-urgent` and 143 `Protect squad` / `non-urgent` likewise. Urgent records of goals a town or captive squad acts out: 224 `take intruder outside`, 131 `Looting food from base(desperate)`, the urgent 112, 204, 254, 202, 58 `Medic`, 269, 277-279, 35, 41, 143 `Protect squad`, 209, 210 | **Verified** (base data) |
| `targeting` | SPECIFIC 99, SELF 11, LEADER 4, SQUAD_MISSION 9, HOME_GATE 1 | **Verified** (counts). Behaviour **Observed** (goal reader `FUN_1402704e0`): LEADER takes the squad leader's hand (`FUN_14079aea0`), SQUAD_MISSION the Blackboard's mission target (`FUN_140269b60`), HOME_GATE a Blackboard lookup (`FUN_14026b410`); SPECIFIC and SELF set nothing at load time (SELF is filled with the character's own hand where the task is created) |
| `ending` (TaskEndEvent) | NOTHING 115, REMOVE_MINE_ONLY 8, REMOVE_WHOLE_SQUADS 1 | **Verified** (counts; stored at role-list entry +0x80 by `FUN_140268e10`, not passed to the goal factory `FUN_140330530`), behaviour **Unknown** |

### Other records that touch the AI

| Record / field | Role | Label |
|---|---|---|
| SQUAD_TEMPLATE `AI packages` (also 1 of 11 SINGLE_DIPLOMATIC_ASSAULT records, entry (0,100,0)) | 838 of 959 templates; each entry (slot, ...) with slot 0..4 (838 at 0, of which 777 are (0,0,0) and 61 are (0,100,0); 98 at 1, 55 at 2, 8 at 3, 2 at 4), at most 5 packages per template. The slot is a priority: the Blackboard walks slots from the highest to 0. The reader (`FUN_140271620`) passes the entry's first int as the slot to the add-package function `FUN_14026c160` (which returns when the slot's list already holds the record, **Verified**), then resolves every package's `Leads to` among the packages it just loaded (a `Leads to` target that is not one of the squad's own packages stays unlinked) | **Verified** (counts), **Observed** (priority role, `Leads to` resolution) |
| RACE `AI Goals` | 47 of 53 races; entries (SELF_PRESERVATION x30, HEAL_MY_LEGS x16, IDLE x9, EAT_A_RANDOM_DEAD_BODY x7, ...). Read by `FUN_1405094f0`: only val1 x 0.01 is used (no zero default; the data is mostly val1 = 100, i.e. 1.0), val0 is **not** read (the entries are mostly (4,100,0) or (0,100,0)), the hour window is fixed 0..100, and the target comes only from the legacy bool fields `target leader` / `target self` / `squad mission target`, which no current AI_TASK record has (AI_TASK has only `enum`, `classification`, `targeting`, `ending`), so the `targeting` int is ignored on this path | **Verified** (reader and data), **Observed** (data) |
| FACTION / FACTION_TEMPLATE `AI fallback` | Packages added at slot 0 (`FUN_140271fd0`, through the add-package function, which skips a record its slot already holds) by the Platoon constructor (`FUN_1407ee2d0`) to every platoon of the faction: a new platoon gets them before its factory reads the template, so they come first in slot 0; one rebuilt from its saved or kept record reads the template (or its saved `replacementAI` alone) inside the constructor first and gets them after. A later `change AI` clears every slot, the fallback too (`FUN_140272430`). Used by 1 FACTION record (`generation template`, `Go home everybody`), which no squad or character names, and 0 FACTION_TEMPLATE records. Meitou: `AiDatabase.Packages(template, faction, restored)` | **Verified** (decompile; counts on the base data) |
| The player's faction's `AI fallback` | The constructor adds it to the player's platoons too (no player test in `FUN_1407ee2d0` or `FUN_140271fd0`), and the chooser's tiers read the running package's role lists with no player test (`FUN_140510d60`), so a player's character weighs that package's goals beside its faction's `AI Goals`. Genesis (Workshop 2228579107) moves 15 Protect allies (AI_TASK 957) from the Nameless `AI Goals` into such a package, `Player Actions` (957 in its Leader, Squad and Squad2 lists). Meitou: `AiSystem.StepFallbackBoard` gives a player's squad that is not autonomous a board of its faction's fallback (`Squad.FallbackAi`, stepped without the class rules: a lone slot-0 package runs, of several a plain one; only its role lists are acted on), which `AiSystem.PlayerSideBoard` hands its members' chooser; none for the base data's player faction (#2827) | **Verified** (decompile; harness 1.0.65 on a save of the original with a test mod holding Genesis's two records: tier 3 of the lone player character listed goal 15, and with only the `AI Goals` removal it listed none) |
| DIALOGUE_LINE `AI contract` (169 uses; val0 = hours), `change AI` (190 uses), `has package` (751 uses) | `change AI` replaces the squad's packages, `AI contract` runs one aimed at the dialogue target: [dialogue Effects](dialogue.md#effects) | **Observed** |
| AI_SCHEDULE | Empty in the base game set (0 records in the merged database); fcs.def says its `packages` list switches packages by hour (val0), but no runtime use was found | **Verified** (count) |

AI contract start (**Verified**, `FUN_140272240`, called by `FUN_140272740` and `FUN_140272570`, `FUN_140272c20`): does nothing when the platoon's running contract (+0x210) already has the same package record (+0x68), so a repeated identical contract keeps its end time and target. Otherwise it ends the old contract with `FUN_14026a110` (event 30 on the leader's dialogue state, the old package's end text, notice to the old target; also what a natural end runs), then builds the new one (end = now + hours; under 1 hour is the constant 10 minutes). Meitou: `Blackboard.StartContract`; the event 30 fires only with a `ContractEndTalk` (a small difference). Event 30 is said, effects and all, before the old contract is cleared (`FUN_14026a110`: the fire `FUN_140684990` → `FUN_140683f90` → `FUN_1406839a0` → `FUN_140683910`, then +0x210 = 0), so an `AI contract` on the line said at once that names the ended package starts nothing: the Anti-Slavers' "..." (60805-Dialogue.mod) does not renew their Bodyguard, while a line later in the chain does (5114-gamedata.base). Meitou, whose event comes a tick later: `DialogueEvent.EndedContract`.

### Enums

| Enum | Values | Source, label |
|---|---|---|
| `taskPriority` | TP_JUST_ACTION 0, TP_FLUFF 1, TP_NON_URGENT 2, TP_URGENT 3, TP_OBEDIENCE 4, TP_MAX_SIZE 5 | **Verified**: the FCS editor's enum (decompiled, outside the repo; it is not in `fcs_enums.def`); `OrdersReceiver` holds two arrays of five lists (constructor `FUN_140507d20`, indexed at +0xa0 and +0x118 plus tier x 0x18 in `FUN_140510d60`); data uses only 1, 2, 3 |
| `taskType` | 289 names | `fcs_enums.def`; see [ai-tasks.md](ai-tasks.md) |
| `TaskTargetType` | SPECIFIC, SELF, LEADER, SQUAD_MISSION, HOME_GATE | `fcs_enums.def` |
| `TaskEndEvent` | NOTHING, REMOVE_MINE_ONLY, REMOVE_WHOLE_SQUADS | `fcs_enums.def` |
| `UnloadedPlatoonJob` | NONE 0, PATROL_TOWN 1, PATROL_SHORTRANGE 2, PATROL_LONGRANGE 3, GOHOME 4, TRAVEL_TARGET 5, TRAVEL_TARGET_FAST 6 | The FCS editor's enum (not in `fcs_enums.def`). The numbering of 2, 4, 5 and 6 agrees with the unloaded update's behaviour per value; 1 and 3 have no branch there (**Verified** by code, [off-screen world](factions-squads-towns.md#off-screen-world)) |
| `BlackboardSignalFunctions` | see the table below | **Verified**: the FCS editor's enum (not in `fcs_enums.def`) and the RTTI package classes built by the factory agree value by value |
| `EventTriggerEnum` | 0 EV_NONE, 1 PLAYER_TALK_TO_ME, 3 I_SEE_NEUTRAL_SQUAD, 13 UNLOCK_MY_CAGE_OR_SHACKLES, 15 I_DEFEATED_SQUAD, 30 CONTRACT_JOB_ENDED, 44 BOUNTY_SPOTTED, 45 ESCAPED_PRISONER_SPOTTED, 46 PRISONER_FREE_TO_GO, 51 BOUGHT_ME_FROM_SLAVERY, ... | The editor exe's numbering is authoritative. `fcs_enums.def` is a commented subset in another order (it starts with EV_PLAYER_TALK_TO_ME, no EV_NONE). Cross-check: the dialogue `dialogs` val0 histogram (event 3 x294, event 1 x220, 13 x147, 15 x87) and the binary firing 30 on contract end (`FUN_14026a110`) and 13/44/45/46/51 at the prison sites of [economy 11.5-11.8](economy.md#115-bail-and-sentence). Full list in [dialogue](dialogue.md#enums) (**Verified**) |
| `DialogActionEnum` (DA_*), `DialogConditionEnum` (DC_*), `DialogRepetitionEnum`, `CharacterTypeEnum`, `TalkerEnum`, `PersonalityTags` | Names and numbers. `DialogActionEnum` has unprefixed entries 41-48 (`CHOOSE_SLAVES_SELLING` .. `CHOOSE_ANIMALS_BUYING`, 43 `CHOOSE_PRISONER_BAIL`), so 49 is `DA_CLEAR_BOUNTY`; arrest-related: 6 ATTACK_CHASE_FOREVER, 8 TAKE_MONEY, 10 PAY_BOUNTY, 29 ARREST_TARGET, 30 ARREST_TARGETS_CARRIED_PERSON, 32 ASSIGN_BOUNTY (matched to the action switch `FUN_140680560`, **Observed**). DC compare-by: 0 `==`, 1 `<`, 2 `>` | Full lists in [dialogue](dialogue.md#enums). From the FCS exe decompile (`probes\characters-fcs-decomp`), enum names and values only |

### Signal functions and the package classes

**Verified** (factory `FUN_140285ba0` builds the subclass from the signal value with one switch case per value; each constructor's
vtable is the RTTI class named here; the editor's enum names are matched to the classes by meaning).

| Signal | FCS name | Package class | Signal | FCS name | Package class |
|---|---|---|---|---|---|
| 1 | SIG_RETREAT_CANNIBAL_RAID | CannibalRetreatFromRaid | 20 | WAR_ASSAULT_TOWN | Package_WarAssault |
| 4 | SIG_CANNIBAL_START_PATROL | GoOutOnPatrol_Cannibal | 22 | SIG_REFUGEE_DISBAND | Package_Refugee |
| 5 | SIG_SQUAD_NOT_INTACT | RetreatAndRefresh | 23 | SIG_START_PATROL_RUNNING | GoOutOnPatrol_Running |
| 6 | SIG_START_PATROL | GoOutOnPatrol | 24 | SIG_GATHER_UP_ALL_LOCAL_PRISONERS_UNHOLY | PrisonerGathering_unholy |
| 10 | SIG_GATHER_UP_ALL_LOCAL_PRISONERS | PrisonerGathering | 25 | SIG_RETREAT_CANNIBAL_RAID_TO_NEAREST_NEST | CannibalRetreatFromRaid_nearestNest |
| 11 | SIG_SLAVER_SHIP_TO_WORKCAMPS | SlaverPrisonerShipping_Camps | 27 | SIG_CANNIBALS_AT_HOME | Package_CannibalsAtHome |
| 12 | SIG_BODYGUARD | Contract_HiredAlly | 28 | SIG_SLAVER_SHIP_TO_ANYWHERE_CLOSE | SlaverPrisonerShipping_AnywhereTownsIncluded |
| 13 | SIG_BECOME_EX_SLAVE | Contract_UntilExSlave | 29 | SIG_PASSING_BY_TOWN_ASSAULT | Package_PassingByTownAssault |
| 14 | SIG_OUT_OF_DANGER | Contract_UntilOutOfDanger | 30 | SIG_OCCUPY_CONQUERED_TOWN | Package_OccupyTown |
| 15 | SIG_DEFEND_PLAYER_TOWN_TIMED | Contract_DefendPlayerBase | 31 | SIG_DEFEND_PLAYER_TOWN_CAMPAIGN | Campaign_DefendPlayerBase |
| 16 | SIG_WANDERING_TOWN_TO_TOWN | Package_WanderingTrader | 32 | WAR_ASSAULT_TOWN_CANNIBAL | Package_WarAssault_Cannibal |
| 17, 26 | SIG_HANG_OUT_AT_BAR, SIG_HANG_OUT_OUTDOORS_ONLY | Package_HangAroundBar (constructor argument 0 / 1) | 33 | SIG_TIMED_CONTRACT | Contract_Timed |
| 19 | WAR_GATHER_FORCES | Package_WarBase | 0, 2, 3, 7, 8, 9, 18, 21 | SIGNAL_NONE, SIG_AT_SAFE_TOWN, SIG_AT_HOME_TOWN, SIG_DIPLOMAT_MISSION, SIG_DEFEAT_SQUAD, SIG_HOME_OWNER_KEEP_LOCKED, SIG_RAIDING_WEAK_VILLAGES, WAR_BATTLE_MEETING | plain `AIPackage` |

### Prisoner and slaver packages

**Observed** (each class's vtable decompiled: slot 6 activate, 12 can start, 13 finished, 19 the class's own finder; the base `AIPackage` slot 12 is 1, slot 13 is 0).
Meitou: [simulation, captives](../simulation.md#captives).

| Class (signal) | Can start | Finished | Activate |
| --- | --- | --- | --- |
| `CannibalRetreatFromRaid` (1) | the platoon has a squad, the leader is not in a town of its faction (status `+0x88` town's faction), and a member carries someone (`+0x348`) | the squad leader exists and its current town's faction (Town vfunc 0x58) is the platoon's: any town of its faction, no distance, home or time test; false with no leader or no town (its scan of the members for a carrier jumps back to the leader's own town and cannot change the answer); **Verified** by disassembly, `FUN_140288740`. The leader is the platoon's effective leader: `FUN_14079aea0` jumps to `getSquadLeader` `FUN_140792b90` for a loaded platoon (**Verified** by disassembly), the leader while it stands, else a member that does, else the leader itself, so a wiped squad (all down or dead) keeps the retreat. Meitou (`AiSystem.LeaderInOwnTown`, for the start test too): that leader (`PopulationSystem.EffectiveLeader`) and its status town (`AiSystem.StatusTownAt`, the original's status `+0x88`, the town goal 128 reads) | mission town = the base package's (`FUN_1402856c0`: the platoon's Ownerships home town, a nest platoon's nest), else the nearest town of its faction (`FUN_140927bb0`); **Verified**, `FUN_140288580` decompile. Meitou `AiSystem.RetreatTown` (`SquadTown.Home`, #1107) |
| `..._nearestNest` (25) | as 1 | as 1 | always the nearest town of its faction |
| `GoOutOnPatrol_Cannibal` (4) | not while the cages its first able member knows are all full (`FUN_1405a1ab0`); else as `GoOutOnPatrol` | as `GoOutOnPatrol` | as `GoOutOnPatrol` |
| `Package_CannibalsAtHome` (27, a `Package_HangAroundBar` subclass) | the platoon's current town is its home town; or a town of a faction not hostile to it whose town vfunc `0x2d0(3, leader)` list (its BD_BAR buildings) is not empty (**Verified**, `FUN_140291ef0`: it asks no town kind, so a nest squad in its nest runs it, #3489) | a player-owned town with town vfunc `0x298` false, else not can-start | the bar package's table pick |
| `PrisonerGathering` (10), `_unholy` (24) | the squad is intact and slot 19 finds a prisoner: the leader's town, else the nearest town of its faction within 3062 (squared 9.375e6), not a slave camp or prison; a cage (function flag 0x100) of a faction allied to it (`FUN_1406b2630`), not player-owned, with an occupant that is not down, a player character too (only the cage owner's player flag is read, **Verified** `FUN_140290b70`) (24: a woman or another race than the leader) | the platoon's slave list holds more than 3 x its members, or no prisoner is left | base |
| `SlaverPrisonerShipping_Camps` (11) | the platoon's slave list is not empty | it is empty | mission town = slot 19: the nearest slave camp (type 5) of a faction not hostile to it (`FUN_140927f10`) |
| `..._AnywhereTownsIncluded` (28) | as 11 | as 11 | the nearest TOWN (type 2) of a faction not hostile to it within 0.7 x the camp's squared distance (anywhere with no camp) that houses slave pens, else the camp (`FUN_140939090`). The test is bit 10 (BD 10, slave pen) of the town's `TagsClass<BuildingDesignation>` (`+0x498`; slot 0 `FUN_14093e000` sets bit n), which `FUN_140936e60` fills once through `FUN_140935d10` with the `building designation` of every template in the faction's `residents` (unless `residents override`) and the town's, whatever the entry's count; a town with no faction gets none (**Verified**, decompile). Meitou: `AiSystem.ShippingTown` |

Slot 3 returns 4 in the base class, 1 for signals 1 and 25, 2 for `RetreatAndRefresh`, 0 for 11 and 28.

The goals these packages list (capture 167, carry 168, work the slaves 188, the slaves' own worker 189 / 190 and obedience 187) are in [ai-tasks, slave work, shout and capture](ai-tasks.md#slave-work-shout-and-capture).
A slave's Slave role list runs through the Obedient Slave job (187): [role lists](#goal-loading).

### Package classes

**Verified** by code (the blackboard update `FUN_1402732b0` → slot walk `FUN_140272570`, activation `FUN_1402721a0`, the class vtables) unless marked.
- Vtable: +0x30 start (called on activation after the old package's +0x38 end), +0x48 update (the running package, after the choice), +0x50 sees a character,
  +0x60 can start, +0x68 finished, +0x90 may hand over to `Leads to` (base: yes; a finished package whose `Leads to` is refused fails its slot), +0x18 speed
  mode (base 4, PassingByTownAssault 2, Refugee and DefendPlayerBase 1). Package fields: +0x8 `mission town`, +0x28 `mission target`, +0x48 `mission employer` (saved under these keys).
- Blackboard current town (+0x138, `FUN_1402688d0`, before the choice): the effective leader's [status town](carry-loot.md#the-status-town)
  when it is not down (vfunc `0x30`), so a nest it stands in counts and a town is kept out to 1.5 x its radius (**Verified**; Meitou
  `AiSystem.UpdateInTown`, `Blackboard.InTown`), else the nearest town (any type but nest markers) whose radius
  (`FUN_140926d50` × 1) holds the platoon; entering one sets the arrival hour (+0x140) and fires the leader's ENTER_TOWN (49); both are saved
  ([platoon blackboard](../formats/save.md#platoon-blackboard)). The leader's own town is the `+0x88` of the
  object at Character `+0x1a0`; Character slot 15 (`FUN_1405c89b0`) reads that field for any member (Town slot 70 compares it, [campaigns](factions-squads-towns.md#campaigns)).
- **GoOutOnPatrol** (6), **_Running** (23), **_Cannibal** (4) (**Verified**, decompile): can start (`FUN_140288890`; 4 first refuses while its
  cages are full, `FUN_140289d80`, [table](#prisoner-and-slaver-packages)): never the running package once it is finished; the platoon has a loaded
  squad with members, is intact (`FUN_1407ac7b0`), no member carries someone (`+0x348`) and it has an effective leader (`FUN_14079aea0`); then
  that leader's status town (`+0x88`) is none, or the blackboard's time in its current town (`FUN_140268890`, hours since `+0x140`) is over 8
  (`DAT_1416ad81c`). No home town is asked for, so a homeless platoon's patrol starts where it stands. Activate (`FUN_140287060`) stamps the hour at
  `+0xb0`; finished (`FUN_1402870a0`): not intact, or over 12 h (`DAT_1416adc00`) since the stamp. The slot walk asks the running package only
  whether it is finished, so a patrol that walks into a town runs on. Speed mode 4, Running 2 = run (`FUN_140289cb0`). The package lays no route:
  its PATROL goal (22) is [Task_Patrol](factions-squads-towns.md#off-screen-world)'s sector walk. Data (base files, record dump): the patrol
  package is the lone slot-0 package of 94 templates, which starts whatever its test says and is never started again once finished; it sits in
  slot 1 over an at-home or refugee package in `skin bandit patrol`, `Cannibal raid 1`, `Cannibal scrawny`, `Fog raid` and `Bandit Raiders`, where a
  finished patrol falls to slot 0 and starts again at the next update while its leader is out of every town. A nest is a town here (the
  status town's second list), so a nest's squad waits its 8 h in the nest. Meitou: `AiSystem.PatrolCanStart`,
  `PatrolFinished`, `Blackboard.PatrolStart` (not saved: a loaded patrol counts its 12 h from the load, engine choice). **Observed** (headless,
  #1030 save): a homeless `skin bandit patrol` platoon beside the player runs `Cannibal patrol map (short range)` and walks to a sector point.
- **Package_HangAroundBar** (17/26; can start `FUN_140291ef0`, finished `FUN_140291810`, **Verified**; both kinds alike, the outdoors flag `+0x151` is not
  read): can start while the blackboard's current town (`+0x138`) is set and is its home town (Ownerships `+0x30`), or a town not hostile to it that has bars
  (`vfunc 0x2d0` kind 3); finished in a player town that is not `is public` (the squad not the player's) or when it can no longer start. So a bar package runs
  where the squad is, and in no town it ends: Bandit Raiders (`At home nest -human` at slot 2) away from their nest fall to slot 1's patrol, whose Follow
  leader has their crawlers crawl after the group (#1697, harness on 1.0.65). With nothing below it, a finished slot 0 package stays the running one
  (`FUN_140272570`, **Verified**) and keeps its mission town, so a homeless caravan in the wild walks to a town (#3583; "Hang-around-bar package" in
  [AI tasks](ai-tasks.md)). Meitou: `AiSystem.Rules.BarHere` (a player town that is not home: never,
  engine choice: their bars are not read).
- **Package_WanderingTrader** (16): start draws the stay W = uniform[5, 8) h, state 0 and the next town with the chooser `FUN_14092c5e0` (faction = own, from the
  platoon's position, excluding the current town, mask 0x6c: towns of type town, village, slave camp or military, or any player town; kept only when `is public`
  (Town +0x380) or of its own faction, the town's faction not hostile to it, not `not real`, a bandit one (type 8) only for a bandit trader and one with a default relation
  below -30 only when its ally (**Verified**; Meitou `PopulationData.TakesTrader`), not in its `no-go zones` (FactionWarMgr +0xa0); the 4 nearest by X/Z, one uniformly). Update (`FUN_140288c30`,
  **Verified**): no town → start again; in any town other than the one it last left (+0xb0), not only the one it set out for, state 0 → 1 → 2, so
  any town it passes through is a stop (a private outpost only for a moment, as it is ready there at once); when ready (`FUN_1402868c0`: in a player
  town that is not public at once, else W h after arriving and between 06:00 and 20:59) it drops its town (`FUN_140288bd0`: that town becomes the last
  left) to draw another. Can start while state < 2 or when ready; finished at state 2. So templates with a slot-0 bar package hop town to town, sitting
  in each town's bar 5-8 h. **Verified** (Kenshi harness, 1.0.65; a Meitou save loaded at 00:40 with a Merchant Nomads squad standing in a Rebel Farmers
  `Raider Camp` nest, a `Nest` object whose `is public` is 1): a nest is a stop like any town. When the package ran its first update before the squad's
  town was resolved, it reached state 2 there, the squad milled within ~400 units of the camp, and at 06:00 the package dropped the nest (new
  stay and destination drawn; at half-hour samples the squad was still there at 08:06 and gone by 09:57). In 3 of 4 loads the squad's town was already
  set at that first update and +0xb0 already held the nest after it with the state at 0, so the squad walked off within minutes: a squad loaded in a
  town often skips the stop. A squad that walked into its destination town stopped there (it stood still for the 2.5 h watched). Unread: a leader flag (Character +0x648 → +0x70) that also lets it leave 0.2 h after being set.
  Meitou (`PopulationData.TraderTown`): placed towns and the player's outposts (`PlayerTown.Public`, the [town panel](ui-screens.md#town-panel)'s tick) in one nearest-4 draw, placed towns first in a tie;
  a placed town of the player's faction is drawn once, with its twin's tick ([player-faction towns](factions-squads-towns.md#player-faction-towns)).
  Meitou (`AiSystem.StepTrader`, `Blackboard.TraderLeft`): the same stop rule; "a player town" is any town of the player's faction (`InPrivatePlayerTown`).
- **Package_PassingByTownAssault** (29): can start when `attacks` (settings.cfg) is not 5, it is not spent (+0xb4), its leader's town is a player town (its faction's +0x250, any kind
  of town, **Verified** by disassembly, GOG 1.0.68) whose faction it is not allied with (`FUN_1406b2630`: same or relation ≥ 50), the platoon is intact, the faction's wait has passed (global map by faction `DAT_14212dde0` of
  {last end, running}: free while one runs; a faction that never ended one is free; else more than this squad's own wait since the last end) and the town has gates (Town slot 94
  `hasGates` `FUN_140952050`, so no passing squad assaults an outpost without any) and that town's faction has someone within 2500 of it. The wait is the package's own (+0xb0), rolled as the package is made
  and again as it starts (**Verified**, the constructor `FUN_14028dc60` and the start `FUN_1402900c0`), by `attacks` (`FUN_140286a70`, uniform, game hours **Observed**: 0 none, 1 [6, 48),
  2 [32, 96), 3 [72, 144), 4 [130, 188); 5 keeps the constructor's 6). Start: the town as mission town and target, its faction the enemy (+0x100), start hour, and the enemy's people within 2500 as targets;
  each one seen later (and every enemy-tagged, awake, posture-0 character in a town in the members' sensed lists, `FUN_140294980`) is added, never removed, and tagged squad memory 4 (the tag has no expiry and the end does not clear it, **Verified** `FUN_140296150` never calls the clearer; Meitou: `AggroSystem.Refresh` emits it for every sensed character of `Squad.War`, the hook's in-view gate `+0x1a9` taken as always true, engine choice). End: the faction's running count drops, at 0 the last-end hour is set. Finished: not intact (spent); else not
  before 0.25 h, not while a target stands (**Verified**, `FUN_14028eca0` and the hand-over `FUN_14028ea90`: its current town is the mission town — the hand compare vfunc `0x10`, `FUN_1400cd0b0`, returns "differs", the test wants it false — with the inside-town-walls value `0x118` non-zero, not unconscious or dead, `+0x2f8` not 2 caged, posture 0; Meitou `AiSystem.DefenderStanding`), then (spent) with at least 2 members, up or not, whose own `0x118` is above 0: inside the walls. May lead
  (to the occupation): intact, no target standing, at least 2 inside. Engine choice: an assault on a town without gates is over (#4648: a squad stood idle at an outpost of one pole). Data (rebirth.mod): 33 bandit/raider templates have it at slot 1-3 with `hostile occupy town` above it.
- **Sensing hooks** (package slots 10 `assessNeutral` and 11 `assessEnemy`, **Verified**; called from `FUN_140859680`, which `FUN_14085a5f0` feeds one sensed-list entry per Character update
  (`FUN_1405c7d40`, vfunc 79) through a cursor at `+0x100` that wraps at the list's end, so every entry is visited in turn; the hook runs only when the listener or the target is on
  screen (`+0x1a9`, the camera frustum test of `FUN_1405c9f60`) or the target is with the player (`FUN_140856bc0`). Meitou: `AggroSystem.HookRuns` applies the gate from the host's camera (`World.View`, `MedicalClock.InView`; a world never told a camera runs the hooks), and each look takes every accepted sensed character at once instead of one per update (the cursor only spreads the visits over updates; a look every 15 ticks stands for the walk
  through the list, **Observed**)): base: TEMP ENEMY on a target of the squad faction's current campaign; `Contract_HiredAlly` (12): the employer's
  faction TEMP ALLY; one the member regards as an enemy (slot 125) but the employer as friendly (slot 126, so anyone of its own faction too) is
  cleared of TEMP ENEMY / criminal / aggressor, tagged TEMP ALLY and not sensed as an enemy (slot 11, `FUN_140291230`, shared by 15 and 31, the
  employer being the character that hired the squad; no in-view gate; **Verified**). So the hired squad's own tags of a fight before the
  hire end when it first senses its employer's people, who then no longer take it for an enemy over those tags ([enemy test](combat.md#enemy-test)).
  The TEMP ENEMY the employer's squad put on the hired squad's members when they hit back stays until it fades, as that squad runs no contract: with
  it the employer's swings can still hit them. Hit by the employer's people, a member does not pick them in self-defence while its squad holds TEMP
  ALLY on them (13's finder leaves out whom slot 126 calls friendly). Once the employer turned on the squad (+0xa8), the culprit keeps its tags: the
  original clears them in the hook and sets them again in the witness function of the same perception update; Meitou, whose looks and witness sweeps
  run on different ticks, leaves them on (engine choice, `CrimeSystem.HoldsBetrayal`).
  Meitou: `AggroSystem.HirerSpares`, `CombatSystem.BestAttackerOf`. `Contract_DefendPlayerBase` (15): the mission
  town's faction TEMP ALLY; `Contract_UntilOutOfDanger` none; `Package_WarAssault` / `_Cannibal` (`FUN_14028a3f0`, **Verified**): TEMP ENEMY on anyone not an animal (Character vfunc 0x248 null), of a faction whose `not real` flag (`+0x1d0`) is clear and whose
  `fundamental type` (`+0x34`) is not 8 (the faction's, not the character's class), and whose current town is none or the package's mission town (a hand comparison that returns true on a
  difference, so another town is skipped; there is no distance test). Meitou (`AggroSystem.WarEnemy`, `WarTargets.Town`): a hired squad
  never takes its hirer's faction, or whom the hirer regards as friendly, as an enemy, 15 takes the
  hirer's faction for the town's; an Everyone war target follows the rules above and each one the looker sees or hears this look is tagged TEMP ENEMY in its squad's memory (`FUN_140674300` tag 4, the time refreshed each look; same-faction refused;
  `AggroSystem.TagEffect`, applied serially), which makes it an enemy of every member until the tag fades (6 h, `SquadMemory.Age`). `Contract_HiredAlly`'s hook (`FUN_140289570`, **Verified**: the employer handle, a character or platoon, resolves and its faction equals the sensed
  character's) tags TEMP ALLY (3) the same way, setting the squad's player TEMP ALLY flag for a player-faction character; Meitou writes it for each such character the looker sees or hears (a look that picks no fights
  does not run the scan, so tags the hook would write there are missed); the base hook's tag (CampaignInstance slot 7 `FUN_1402857d0`, **Verified**: a hostile campaign in phase 1 and the target faction) is written with `Squad.War`'s target faction (`AggroSystem.SenseHooks`); the other hooks write none. `Contract_DefendPlayerBase` (hook `FUN_14028a290`, ctor `FUN_14028a0c0`, start `FUN_14028a170`; **Verified**): the exempt faction is the owner of the player town nearest the platoon leader (the mission town, set at the start; none when there is no player town), not a stored hirer, and seeing it tags the character TEMP ALLY (`FUN_140674300` kind 3); slot 11 does ask the stored hirer, as above. Meitou: `AggroSystem.EmployerOf` (signal 15), `Scan.Employer` in `AggroSystem.SenseHooks`, `Scan.Hirer` for slot 11; signal 12 keeps the hirer's faction. The package **update** (vtable +0x48; `Contract_HiredAlly` `FUN_1402910e0`, `Contract_UntilOutOfDanger` `FUN_140290f90`, both defend classes `FUN_140291410`, **Verified**) also tags the mission target itself (+0x28, a character or squad) TEMP ALLY in the platoon's memory every update; the defend classes only with a mission town set, else they run the start. Meitou `AiSystem.TagMissionTarget` (characters; signals 12 and 14; 15 tags nobody, its mission target being its town, and without a mission town runs `ContractStart` again; 31 runs `CampaignDefendStart` again, `AiSystem.StepWar`).
- **Contract_UntilExSlave** (13) and **Contract_UntilOutOfDanger** (14) end by the squad's members (**Verified**, slot 13 of both vtables). 13 (`FUN_140288b20`) reads no hours: it
  is finished once no member is a slave or an escaped one (slave states 1 and 2, `FUN_1405c8aa0`) or in combat mode (`FUN_140436610`, both flags). 14 (`FUN_140289870`) is not finished
  before its hours have passed (+0x218). Then, in a current town (blackboard +0x138) of the player's faction, it is at once; in any other town only when that town's faction is an ally of
  the squad's (`FUN_1406b2630`). Last, no member may be in combat mode, sense an enemy (`numEnemies` +0x94) or a threat to its allies (+0x8c), or, in a town, be a slave of any state of
  the town's faction or a kept slave (1) of nobody. So a freed slave that follows its rescuer (the base data's `Escaping slave- work together` packages, all signal 14) says its end talk,
  such as the offer to join, only away from its old masters. `Contract_Timed` (33, `FUN_140286e10`) reads the hours alone. Meitou: `AiSystem.SlavesAreFree`, `AiSystem.OutOfDanger`.
- **Contract_DefendPlayerBase** (15) start (`FUN_14028a170`, **Verified**): the mission town is the town of the player's faction nearest the platoon (X/Z, any
  type but a nest, `FUN_140927f10`), not one the dialogue names; none while the player has none (the update retries); the start also makes it the
  blackboard's target town (+0xf0, which `Contract_HiredAlly`'s start `FUN_140289490` clears instead). The base data's
  package `contract Mercenary outpost guard` (dialogue `AI contract` on the mercenaries' "2 / 4 / 6 / 8 days" lines) lists the leader goals 44 follow
  mission target, 130 travel to target town fast and 36 Patrol hometown, so the squad runs to that outpost and patrols it (36 strolls round the mission
  town: while a contract runs, `FUN_140269cd0` gives the contract's mission town as the squad's town); **Verified** by record dump (base data,
  rebirth.mod loaded). **Verified** by decompile: the contract's factory
  (`FUN_140285ba0`) writes the dialogue target into both the mission target (+0x28) and the mission employer (+0x48); this start then copies the
  town hand over the mission target, so the update's TEMP ALLY tag skips it (kinds 1 and 0x5b only), goal 44 has no one to follow (`Task_Follow`'s
  target, `FUN_14034b9a0`, also takes kinds 1 and 0x5b only), the Faction tab's "-Protecting:" names the town (`FUN_1402953f0` reads +0x8), and the
  end talk still goes to the employer (`FUN_14026a110` aims event 30 at +0x48). The package registers with the Faction tab and the map when any of
  its three hands is of the player's faction (`FUN_140285ac0`). A load starts the saved contract (its start runs) and then reads the saved hands
  over it (`FUN_140272c20` → package +0x28 `FUN_140269790`). **Observed** in the `bench-bases-2026-10-27` save: town-mission contracts carry the same
  town handle under `mission target` and `mission town`; contracts on a character carry it under `mission target` and `mission employer`. Meitou:
  `AiSystem.ContractStart` (both contracts' starts: `Blackboard.ContractTown` the mission town, `Destination` the target town),
  `Blackboard.AimMissionAtTown` and `MissionEmployer`, `MapSquads.InvolvesPlayer`, `AiSave` (the three hands and `target town`).
- **Package_OccupyTown** (30): never starts on its own (only by `Leads to`). Start: the leader's town as mission town, its faction the enemy (+0xb8, memory 4 on sight),
  each member fires TAKEN_OVER_PLAYER_TOWN (73), the platoon made persistent if it was not (undone at the end). Update: the platoon joins the town's occupier set
  (Town +0x118; its count +0x128 is "Hostile Occupiers:" in the town panel, `FUN_140922e60`). End: removed from the set, "{1} squad has been removed from {2}"
  (faction, town). Finished (`FUN_140289290`, **Verified**): the town has no gates (vfunc 0x2f0, slot 94 `hasGates` as in the passing assault, so the hold on an outpost of a house or two ends at once, #4610), or no member alive and up in it (`FUN_140289180`) for more than 4 of its timer (`DAT_142133794` per
  call, read as seconds, **Observed**). No ownership change: the town stays the player's. Meitou (`AiSystem.Occupy`, `OccupiablePlace`): an occupation and its
  resume after a load take the town the leader is in, of any faction (an outpost or a placed town, not a nest); the passing assault's start and resume take a
  town of the player's faction (`PlayerFactionPlace`); an occupier in a placed town walks to and sleeps in its standing level buildings. `campaign victory occupy town` sits only in an unread `victory AI leader`.
- **Package_Refugee** (22, 4 templates: the Bandit Raiders roamers, Black Dragon and the two White Eyebrow camp squads; all list it beside patrol/bar/assault/occupy packages, at slot 0 or 2; goals
  215 TRAVEL_TO_TARGET_PACKAGE to the mission, 15, 22, 127 RUN_AWAY_HOMETOWN, 36). **Verified** by decompile (vtable `Package_Refugee` 0x1416adf38; the package's +0x88 is its platoon):
  - Can start (`FUN_140288ed0`): the home town's vfunc 0x288 (`TownBase +0xe0 → +8`, read as destroyed), or the platoon's leader is a slave
    (the status object at Character +0x1a0, its first int = `slavestate` 1 slave / 2 escaped, `FUN_1405c8aa0`; [carry-loot](carry-loot.md#unknowns)) and its squad (platoon +0x1d8 → +0x58) has fewer than 3 members.
  - Start (`FUN_140287760`): platoon +0x115 cleared (not persistent), flag `broken` (+0xb0) = the platoon is not intact (`FUN_1407ac7b0`), mission target cleared, mission town = the nearest nest of the platoon's
    faction other than its home (`FUN_140927ad0`, X/Z: the town manager's second list only, `+0x88`/`+0x90`; **Verified**; Meitou `TownTravel.NearestNest`), none without one, and with the home destroyed the platoon is re-homed there (`FUN_1407ec8d0`).
  - Update (`FUN_14028d190`; only for a broken one): with no target it takes the nearest other platoon of its faction in its 4608-wide grid cell (`FUN_1408f56b0`/`FUN_1408f60f0`) that is intact and
    has more than 2 members (`FUN_1407ec0c0`: `FUN_1407ac7b0` and platoon +0xa4 > 2) as mission target (type 1 handle); the travel goal walks there; within 1000 (squared 1e6 `<`) of the target
    every member of its squad is added to the target's squad (squad vfunc 0x10), a target running the same package id forgets its own mission target, and the platoon is removed from its faction
    (`FUN_1406ba9d0`). A target that no longer resolves is cleared.
  - Finished (`FUN_140288f80`): the leader's current town (`+0x1a0 → +0x88`) is the mission town (**Observed**: the second argument of the handle compare `FUN_140594440` is not in the decompile).
  Meitou (`AiSystem.Packages.cs`, exercised by a throwaway test, not kept): as decoded for AI-run squads, counting living members for both counts, searching the AI-run squads of the
  faction in the same grid cell; the merge is `SquadManagement.Merge`. Not built: the destroyed-home half (Meitou towns are never destroyed), persistence.
- **Campaign_DefendPlayerBase** (31, vtable `0x1416ae8c8`): `Contract_DefendPlayerBase` (15) slot for slot but for the destructor and the finished test (**Verified**, both
  vtables compared): the same start (`FUN_14028a170`: the player town nearest its platoon as mission town and target town), update (`FUN_140291410`), sensing hook (the town
  faction as allies, memory 3), can start (always) and speed mode 1; its end posts "Contract with {faction} has ended." / "has been terminated." when its employer is the
  player's. Finished (`FUN_14028a760`): its employer turned on it (+0xa8, set by slot +0x40 `FUN_140289620` when a member
  witnesses one of the employer's faction, regarded as friendly, commit a crime against its own faction (`FUN_140854d10`); the member then says
  event 0x1f at it); else false until the contract time (+0x218, 24 h after install), then true only while no faction's war manager reports a hostile campaign
  (`FUN_1407f2e80` asks each faction's manager `FUN_140793340(…, 1)`, the call the DEFEND_TOWN phase-1 victory makes). `Contract_DefendPlayerBase`'s own test
  (`FUN_140289720`) is turned or past the time. Only a campaign's `pt2` package in the data. Meitou (`PackageClass.CampaignDefend`, `AiSystem.CampaignDefendFinished`,
  `CampaignDefendStart`, `Blackboard.EmployerTurned`): as decoded but the can-start (only as a campaign's override); its start sets the mission town, the target town (+0xf0, which its 130
  travels to) and the mission.
- **Package_WarBase** (19, vtable `0x1416ade78`) / **Package_WarAssault** (20, `0x1416ae738`) / **Package_WarAssault_Cannibal** (32, `0x1416ae7f8`), **Verified** slot by slot:
  can start always (`FUN_140287690`); finished when the platoon is in no campaign (`FUN_14028fdb0`); start (`FUN_14028fc80`, shared): with a campaign, the unloaded job
  from CampaignInstance slot 12 (5 TRAVEL_TARGET for the leader platoon, 6 TRAVEL_TARGET_FAST for the others), the mission town from slot 20 (the campaign's target, none
  for a character target) and the mission target from slot 17 (the target for the leader platoon or a campaign with no leader yet, else the leader platoon with a zero
  point), then the register call; without one, the mission town is the platoon's home town. Its mission-target slot (+0x8, `FUN_14028fb10`) pairs the hand with the
  campaign's point for the platoon (slot 21). WarBase's update (`FUN_140287670`) and sensing hook (`FUN_140287680`) are empty, so the base class's phase-1 TEMP ENEMY
  tag is not run for it; speed mode the base's 4. WarAssault: update `FUN_14028a4e0` sets the "ordered" status byte (+0x114, [economy](economy.md)) on every member of
  its squad on each update, no other condition; the sensing hook `FUN_14028a3f0` above; speed mode 2 (`FUN_14028a3e0`). The cannibal kind's update (`FUN_14028fdf0`)
  runs WarAssault's first, then the carrier rule ([campaigns](factions-squads-towns.md#campaigns)). Meitou (`PackageClass.WarBase` / `WarAssault` /
  `WarAssaultCannibal`, `AiSystem.OutOfCampaign`, `AiSystem.StepWar`): the finished test and the ordered marks on the package cadence, cleared on the
  members at the first step after the package stops running (engine stand-in for the clear at each task end); the start as decoded
  (`AiSystem.WarStart`: the copied lead platoon `Blackboard.WarLead`, the jobs `PlatoonJobs.WarJob`; 215: [campaigns](factions-squads-towns.md#campaigns)); like 31 they start only as a campaign's override, never from a template slot (engine
  choice; no template lists one in the data).

### Goal loading

1. A package is activated (`FUN_1402721a0`), which clears the Blackboard's role lists 0, 1, 2 and 4 (list 3 is not cleared), marks the
   package as just activated, then calls the goal loader (`FUN_140270850`).
2. `inherits from` is processed first, recursively, so a parent's entries are added first. Adding goes through `FUN_140268e10`, which
   calls `FUN_14027b3a0`; that skips an entry whose task type and target hand equal one already in the list, so **the parent's
   entry wins**. The hand (`FUN_1400cd060`) is equal when both are null or kind and all four id words match; at load (`FUN_1402704e0`) only `targeting` 2 LEADER, 3 SQUAD_MISSION and 4 HOME_GATE fill it, so two same-type entries with `targeting` SPECIFIC and/or SELF (hands null; SELF's is filled at goal sync, after) count as duplicates (**Verified**; Meitou `AiData.SameHand`; a LEADER or SQUAD_MISSION hand that is null at activation would also match them in the original, not modelled).
   One base-game record has two parents (`warrior guild`: `Guard building, residents` and `Shop-24hr`, which share an ancestor; **Observed** in the data 2026-10-14); Meitou
   loads them in the listed order and counts only a true cycle as a problem.
3. Entries go into five role lists on the Blackboard (index to offset is identical in `FUN_140268e10` and the sync `FUN_14026b790`,
   and the constructor lays the lists out at that stride):

| Index | Role | Blackboard offset | Filled from |
|---|---|---|---|
| 0 | Squad | +0x1b0 | `Squad AI Goals`, else `Leader AI Goals` |
| 1 | Squad2 | +0x1c8 | `Squad2 AI Goals`, else Squad, else Leader |
| 2 | Leader | +0x198 | `Leader AI Goals` |
| 3 | (unused) | +0x1e0 | never filled by this loader |
| 4 | Slave | +0x1f8 | `Slave AI Goals` only |

### Requests

A Blackboard also holds requests one character makes of another (map at +0x158, keyed by the asker's hand). **Verified** (`FUN_140269ff0` add, `FUN_14026a320`
countdown, `FUN_140269240` reader): an entry has the asker, a task type, a subject hand, a target hand, a tier, a float and a time to live of 3.0 s; the asker
asking itself adds nothing, asking again renews the entry, and the Blackboard update counts the time down by its dt and erases it below 0. The tier pass
(`FUN_140510d60`, [precedence](ai-tasks.md#precedence) step 4) adds the entries of its tier whose subject is none or the character itself as candidates.
The float (1.4 in both callers) is read as the candidate's weight (**Observed**). The add has two callers (**Verified**, caller scan): `FUN_1403346d0` (every update of `Task_MakeTargetStandStill` and of
the first aid tasks, [medic jobs](ai-tasks.md#medic-jobs)) asks 62 Standing still of the target at tier 3 on the target's platoon Blackboard (`FUN_140791ba0`); the splint
update `FUN_14034ef20` posts the same entry on the medic's own platoon's Blackboard, which the patient reads only when it shares that platoon (then it is the
same asker's entry). The scorer runs the requests with its request flag, whose delete of a done request (`FUN_140268860`) is an empty function in 1.0.68
(**Verified**). Every tier pass reads its tier's requests; only tier-3 ones are ever filed.
Meitou (`Ai.BoardRequests`, held on the `Squad` as Meitou's player squads have no `Blackboard`; filed and lapsed serially, hashed while any): first aid files 62 from
its update ([medic jobs](ai-tasks.md#medic-jobs)); `TierRungs.Tier` scores the tier's requests after the second list's leftovers and before the role list, with the
normal scorer (desire 1 x 1.4, x1.25 while current), for NPCs and player-faction minds alike; 62 is acted out by standing (`AiBehaviour.Mill`).

### Update cadence and scope (engine choices)

**Verified** (original; `FUN_140787940` -> `FUN_1402e7590` -> `FUN_1406b98d0`, `FUN_140786e30`): every faction keeps a cursor over its loaded platoons and steps exactly one platoon per kick (count x accumulated dt, then the platoon's update slot), one kick per rendered frame, so a platoon updates every N kicks (N = its faction's loaded platoon count); the unloaded list (`+0x230`, cursor `+0x23c`, `FUN_1406b9970`) runs on its own elapsed game time. The logic tick (character slot 29, where the AI update runs) goes to at most 8 characters per frame in round-robin over the active set, so a character thinks every ceil(N/8) frames.
**Meitou (engine choice, deliberate):** `AiSystem.SlowWorld` updates every AI-run squad on a fixed 30-tick cadence (`AiSettings.PackageEveryTicks`) and `AiSystem.Think` runs a character when `(tick + slot) % ThinkEveryTicks (15) == 0` or its mind version changed. The simulated time per platoon agrees; only the granularity and the dependence on faction size and frame rate differ. A faithful port needs a defined kick-per-tick mapping and would make the simulation frame-rate dependent and non-deterministic. A package change thinks at once.

Scope: of the 143 task types with a real `Task_*` class (147 of 290 fall to `Task_Blank`, [taskType to Task class](ai-tasks.md#tasktype-to-task-class)) `TaskBehaviours.Table` maps 57 types to an `AiBehaviour` (21 of them among those 143, the rest are goal markers with no class of their own); `AiSystem.Desire` is 0 for the rest but a type an engine system registered ([engine goals](../simulation.md#engine-goals), 176) (and for an `enum` past the game's, from 1000 up, unless a code mod registered that type: [engine goals](../simulation.md#engine-goals)), so those are never chosen as goals by the decision ladder. The 122 with a class and no behaviour, many acted by other systems (player orders, door and lock work, carrying, first aid, combat), by `TaskType` id: 1, 2, 3, 4, 5, 6, 7, 12, 25, 26, 29, 31, 40, 51, 52, 60, 61, 62, 64, 65, 67, 68, 69, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83, 87, 92, 93, 95, 96, 97, 98, 99, 100, 102, 103, 107, 108, 110, 116, 119, 121, 123, 124, 129, 133, 134, 136, 140, 147, 150, 156, 159, 161, 162, 163, 164, 165, 166, 170, 174, 176, 181, 182, 185, 186, 196, 198, 199, 200, 201, 207, 208, 213, 219, 220, 221, 224, 225, 226, 227, 228, 229, 231, 235, 236, 240, 241, 244, 246, 247, 249, 256, 257, 258, 261, 262, 263, 264, 266, 267, 272, 274, 278, 280, 284, 285, 286, 287, 289, 290.

## Unknowns

- Which of the six category registries (flag bits 1, 2, 4, 0x10, 0x20, 0x40; [planner](ai-tasks.md#planner)) a character plans with; the meaning of the TaskData flag +0x14.
- Which AI packages use which `unloaded func` value, beyond the shipping ones (signals 11 and 28: all four have 5 TRAVEL_TARGET, **Verified**
  by a base-data dump of the AI_PACKAGE records) and the contracts ([off-screen world](factions-squads-towns.md#off-screen-world)). The unloaded update itself, the keep test `FUN_1407ec570`
  and the 60 s orphan timer are in [off-screen world](factions-squads-towns.md#off-screen-world).
- The meaning of `squad mem type` value 3, and Blackboard role list 3. Tiers 0 (JUST_ACTION) and 4 (OBEDIENCE) are never scored by the
  chooser: the normal passes sync role lists with the mask `1 << tier` for tiers 3, 2, 1, and the slave special case in `FUN_14050e5b0`
  syncs role list 4 with mask 0xe (tiers 1..3); what tier 0 and 4 are for is **Unknown**.
